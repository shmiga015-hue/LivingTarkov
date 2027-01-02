#nullable enable
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using Il2CppInterop.Runtime;

namespace LivingTarkov.Core;

// Experimental, opt-in replenishment for ordinary NPCs in local raids.
// Requests only the original native wave API using an observed native wave
// template. No custom spawn location, cap changes, forced spawns or bot removal.
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _populationEnabled;
    private static bool PopulationEnabled => ReleaseFeatures.ExperimentalPopulation && Adaptive && (IntegratedJourneyTest || (_populationEnabled?.Value ?? false)) && !_populationFault;
    private static bool PopulationMonitoring => (ReleaseFeatures.ExperimentalExitDiagnostics && JourneysEnabled) || PopulationEnabled;
    private static bool _populationFault;
    private static BotSpawner? _populationSpawner;
    private static BotsController? _populationController;
    private static Il2CppSystem.Threading.Tasks.Task? _replacementTask;
    private static double _populationNext, _replacementStarted, _populationAttachAfter;
    private static int _populationThread, _confirmedExitRemovals, _uncertainRemovals, _populationCreated;
    private static int _approachNativeArea, _approachNativeRemoved, _nativeExitDecisionSamples, _nativeExitCachedSamples, _nativeExitAreaUnknown, _nativeLeaveCompleteSeen;
    private static int _journeyCycleEvidence, _populationMatchObserved, _nativeAreaPassiveSkips;
    private static WildSpawnType? _replacementRole;
    private static int _populationRequests, _populationCompletedTasks, _populationRefused, _populationExpired;
    private static ReplacementBudget _replacementBudget = new();
    private static readonly Queue<ExitCredit> Credits = new();
    private static readonly HashSet<string> ExitProfiles = new(StringComparer.Ordinal);
    private static readonly Dictionary<WildSpawnType, WaveTemplate> WaveTemplates = new();
    private readonly record struct ExitCredit(WildSpawnType Role, double Expires);
    private readonly record struct WaveTemplate(EPlayerSide Side, string Area, bool IsPlayers, BotDifficulty Difficulty, bool KeepZone);

    private static void BindPopulation(ConfigFile cfg)
    {
        _populationEnabled = cfg.Bind("NPC Journeys 2.5", "Bounded replacement waves (experimental)", false,
            "Opt-in one native replacement request per verified eligible exit, preserving native population caps and raid time. Disable to stop extra requests. No forced spawn.");
    }

    // Called by a read-only patch on the native wave entry point.
    internal static void RecordNativeWave(BotSpawner spawner, SpawnWave wave)
    {
        if (!PopulationMonitoring || _populationFault || _world == null || wave == null || spawner == null)
            return;
        try
        {
            if (Environment.CurrentManagedThreadId != _populationThread)
                return;
            if (spawner.BotGame?.TryCast<LocalGame>() == null || !OrdinaryRole(wave.WildSpawnType))
                return;
            if (_populationSpawner != null && _populationSpawner.Pointer != spawner.Pointer)
                return;
            if (string.IsNullOrEmpty(wave.SpawnAreaName))
                return;
            WaveTemplates[wave.WildSpawnType] = new WaveTemplate(wave.Side, wave.SpawnAreaName, wave.IsPlayers,
                wave.Difficulty, wave.KeepZoneOnSpawn);
        }
        catch { _populationFault = true; }
    }

    private static void ObservePopulation(BotOwner bot, BotState state, double now)
    {
        if (!PopulationMonitoring || _populationFault || Environment.CurrentManagedThreadId != _populationThread)
            return;
        try
        {
            if (_populationSpawner == null)
            {
                if (now < _populationAttachAfter)
                    return;
                _populationAttachAfter = now + 5;
                var controller = bot.BotsController;
                var spawner = controller?.GetSpawner();
                if (controller?.BotGame?.TryCast<LocalGame>() == null || spawner == null)
                    return;
                _populationController = controller;
                _populationSpawner = spawner;
                spawner.OnBotRemoved += PopulationRemoved;
                spawner.OnBotCreated += PopulationCreated;
            }
            if (now < state.NextExitAreaSample)
                return;
            state.NextExitAreaSample = now + 5;
            var cached = bot.PatrollingData?.ExfiltrationData?.CachedExfiltrationPoint;
            bool nativeExitDecision = TryNativeDecision(bot, out var decision) &&
                (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap);
            if (cached != null) _nativeExitCachedSamples++;
            if (!nativeExitDecision) return;
            _nativeExitDecisionSamples++;
            state.NextExitAreaSample = now + 1.5;
            if (bot.LeaveData?.LeaveComplete == true) _nativeLeaveCompleteSeen++;
            // Its signature alone does not establish a side-effect-free read.
            // Keep raw decisions/cache/completion observations, but do not
            // invoke it in the diagnostic-only build.
            if (!ReleaseFeatures.ExperimentalPopulation) { _nativeAreaPassiveSkips++; return; }
            if (bot.Exfiltration?.BotInExfiltrationArea() != true) return;
            if (cached == null || cached.Pointer == IntPtr.Zero)
            { _nativeExitAreaUnknown++; return; }
            state.LastNativeExitArea = now;
            state.LastNativeExitPoint = cached.Pointer;
            _exitAreaSamples++;
            if (state.LastPhysicalApproachArrival > 0 && now - state.LastPhysicalApproachArrival <= 60) _approachNativeArea++;
        }
        catch (Exception ex)
        {
            PopulationFault(ex);
        }
    }

    private static void PopulationCreated(BotOwner bot)
    {
        if (!PopulationMonitoring || _populationFault || Environment.CurrentManagedThreadId != _populationThread)
            return;
        try
        {
            _populationCreated++;
            if (bot != null && _replacementRole == bot.Role && Now - _replacementStarted <= 90)
            {
                _populationMatchObserved++;
                _replacementRole = null; // correlation only, native waves may overlap
            }
        }
        catch (Exception ex)
        {
            PopulationFault(ex);
        }
    }

    private static void PopulationRemoved(BotOwner bot)
    {
        if (!PopulationMonitoring || _populationFault || Environment.CurrentManagedThreadId != _populationThread)
            return;
        try
        {
            if (_world == null || _disabled || bot == null || bot.IsDead || !OrdinaryRole(bot.Role))
                return;
            double now = Now;
            if (States.TryGetValue(bot.Id, out var observed) && observed.ProfileId == bot.ProfileId && observed.NativeOwnerIdentity == bot.Pointer)
                ObserveRemovalAfterNativeNotification(bot, observed, now);
            // A disappearance alone is not extraction. Require a recent
            // native exit-area observation AND native leave completion.
            if (!States.TryGetValue(bot.Id, out var state) || state.ProfileId != bot.ProfileId || state.NativeOwnerIdentity != bot.Pointer ||
                state.LastNativeExitArea <= 0 || now - state.LastNativeExitArea > 25 || bot.LeaveData?.LeaveComplete != true ||
                state.LastNativeExitPoint == IntPtr.Zero ||
                bot.PatrollingData?.ExfiltrationData?.CachedExfiltrationPoint?.Pointer != state.LastNativeExitPoint)
            {
                _uncertainRemovals++;
                return;
            }
            if (string.IsNullOrEmpty(state.ProfileId) || ExitProfiles.Count >= 128 ||
                !ExitProfiles.Add(state.ProfileId)) return;
            _confirmedExitRemovals++;
            if (state.LastPhysicalApproachArrival > 0 && now - state.LastPhysicalApproachArrival <= 60) _approachNativeRemoved++;
            if (state.Journey.Acquisitions >= 3 && state.Journey.RewardingLocations >= 2)
                _journeyCycleEvidence++;
            if (!PopulationEnabled || Credits.Count >= 4)
                return;
            Credits.Enqueue(new ExitCredit(bot.Role, now + 240));
        }
        catch (Exception ex)
        {
            PopulationFault(ex);
        }
        finally
        {
            try { if (bot != null) DetachNativeLeaveWatch(bot.Id, bot.ProfileId, bot.Pointer); }
            catch { }
        }
    }

    private static double PopulationRemaining()
    {
        var game = _populationController?.BotGame?.TryCast<AbstractGame>();
        var timer = game?.GameTimer;
        if (game == null || game.Status != GameStatus.Started || timer == null || !timer.SessionTime.HasValue)
            return -1;
        return Math.Max(0, timer.SessionTime.Value.TotalSeconds - timer.GetPastTime().TotalSeconds);
    }

    private static void TickPopulation(double now)
    {
        if (!PopulationEnabled)
        {
            Credits.Clear();
            return;
        }
        if (_populationSpawner == null || _populationController == null ||
            Environment.CurrentManagedThreadId != _populationThread || now < _populationNext) return;
        _populationNext = now + 5;
        try
        {
            if (_replacementTask != null)
            {
                if (!_replacementTask.IsCompleted)
                {
                    if (now - _replacementStarted > 120)
                        throw new InvalidOperationException("Native wave completion uncertain");
                    return;
                }
                if (_replacementTask.IsFaulted || _replacementTask.IsCanceled)
                    throw new InvalidOperationException("Native wave task did not complete successfully");
                _replacementTask = null;
                _populationCompletedTasks++;
            }
            while (Credits.Count > 0 && Credits.Peek().Expires < now)
            {
                Credits.Dequeue();
                _populationExpired++;
            }
            if (Credits.Count == 0)
                return;
            var spawner = _populationSpawner;
            var controller = _populationController;
            if (!_replacementBudget.CanRequest(now, PopulationRemaining(), controller.AliveLoadingDelayedBotsCount,
                spawner.MaxBots, controller.CanSpawn, spawner.BotsDelayed > 0 || !spawner.IsProfilesLoaded)) return;
            var credit = Credits.Dequeue();
            if (!WaveTemplates.TryGetValue(credit.Role, out var template))
            {
                _populationRefused++;
                return;
            }
            // Native zone validation and native role, side, difficulty. No
            // fabricated map identifiers or changes to native wave parameters.
            var zone = spawner.GetZoneByName(template.Area);
            if (zone == null || !zone.IsValid() || !zone.HaveFreeSpace(1))
            {
                _populationRefused++;
                return;
            }
            var wave = new SpawnWave
            {
                BotsCount = 1,
                WildSpawnType = credit.Role,
                Side = template.Side,
                SpawnAreaName = template.Area,
                IsPlayers = template.IsPlayers,
                Difficulty = template.Difficulty,
                ChanceGroup = 0f,
                WithCheckMinMax = true,
                KeepZoneOnSpawn = template.KeepZone
            };
            _replacementBudget.RecordRequest(now); // consume before native call; never duplicate on uncertainty
            _replacementStarted = now;
            _replacementRole = credit.Role;
            _populationRequests++;
            _replacementTask = spawner.ActivateBotsByWave(wave);
            if (_replacementTask == null)
                throw new InvalidOperationException("Native wave returned no task");
        }
        catch (Exception ex)
        {
            PopulationFault(ex);
        }
    }

    private static void PopulationFault(Exception ex)
    {
        if (_populationFault)
            return;
        _populationFault = true;
        Warn("NPC replenishment disabled this raid: " + ex.GetType().Name);
    }

    private static void ReportPopulation()
    {
        Info($"[NativeExitHandoff260P8] observed native exit decisions={_nativeExitDecisionSamples}; cached native point samples={_nativeExitCachedSamples}; native area without point={_nativeExitAreaUnknown}; native LeaveComplete samples={_nativeLeaveCompleteSeen}; native area method passively skipped={_nativeAreaPassiveSkips}; exit commands=0; replacement requests=0");
        Info($"[Population250] approach followed by native area samples={_approachNativeArea}; confirmed native removals after approach={_approachNativeRemoved}; native exits with removal evidence={_confirmedExitRemovals} (correlation only); multi-location inventory gain and exit evidence={_journeyCycleEvidence}; uncertain removals={_uncertainRemovals}; native created events (all sources)={_populationCreated}; replacement requests={_populationRequests}; native tasks completed={_populationCompletedTasks}; matching new NPC observations (not causal proof)={_populationMatchObserved}; template/zone unavailable or full={_populationRefused}; expired credits={_populationExpired}; fault={_populationFault}");
    }

    private static void ResetPopulation()
    {
        var spawner = _populationSpawner;
        _populationSpawner = null;
        _populationController = null;
        _populationThread = 0;
        if (spawner != null)
        {
            try { spawner.OnBotRemoved -= PopulationRemoved; } catch { }
            try { spawner.OnBotCreated -= PopulationCreated; } catch { }
        }
        _replacementTask = null;
        Credits.Clear();
        ExitProfiles.Clear();
        WaveTemplates.Clear();
        _replacementBudget = new ReplacementBudget();
        _populationNext = _replacementStarted = _populationAttachAfter = 0;
        _confirmedExitRemovals = _uncertainRemovals = _populationCreated = 0;
        _approachNativeArea = _approachNativeRemoved = _nativeExitDecisionSamples = _nativeExitCachedSamples = _nativeExitAreaUnknown = _nativeLeaveCompleteSeen = 0;
        _populationRequests = _populationCompletedTasks = _populationRefused = _populationExpired = 0;
        _journeyCycleEvidence = _populationMatchObserved = _nativeAreaPassiveSkips = 0;
        _replacementRole = null;
        _populationFault = false;
    }
}
