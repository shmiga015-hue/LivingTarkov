#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// Private 2.6.0 preview. Observe native state; experimental requests are gated.
// Never teleport, transfer inventory, alter the native exit timer or force a task.
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _journeysEnabled;
    private static ConfigEntry<bool>? _legacyLootPreference;
    internal static bool LegacyLootPreferenceEnabled => ReleaseFeatures.ExperimentalJourneys && ReleaseFeatures.ExperimentalIndependentPoi && (_legacyLootPreference?.Value ?? false);
    // Historical key no longer bound and cannot implicitly enable diagnostics.
    private static bool IntegratedJourneyTest => false;
    private static bool JourneysEnabled => ReleaseFeatures.AllowLootEvidence(_journeysEnabled?.Value ?? false, PerformanceDiagnostics) &&
        Adaptive && !_journeyFault;
    private static bool _journeyFault;
    private static double _nextInventorySample;
    private static int _journeyVisits, _journeyInventoryGains, _journeySnapshots, _journeyIncomplete;
    private static int _poiConsidered, _poiVisits, _poiBypasses, _poiAvoided, _poiRequests;
    private static int _exitAreaSamples, _journeyExitRequests, _journeyOpportunities;
    private static int _journeyDeferred, _journeyRewardingLocations;
    private static readonly EquipmentSlot[] JourneyStorage = { EquipmentSlot.Backpack, EquipmentSlot.TacticalVest, EquipmentSlot.Pockets };

    private static void BeginJourneys() => _populationThread = Environment.CurrentManagedThreadId;

    private static void BindJourneys(ConfigFile cfg)
    {
        _journeysEnabled = cfg.Bind("NPC Journeys 2.6", "Observe native loot evidence", false,
            "Private read-only inventory and arrival observations; also requires Raid performance summary. No new objectives.");
        if (ReleaseFeatures.ExperimentalIndependentPoi)
            _legacyLootPreference = cfg.Bind("NPC Journeys 2.6", "Legacy native loot search preference (disabled)", false,
                "Historical experimental query bias; not enabled in scope 1.3.");
        if (ReleaseFeatures.ExperimentalPopulation) BindPopulation(cfg);
    }

    private static JourneyTraits GetJourneyTraits(BotState state)
    {
        float curiosity = state.Human.Initialized ? state.Human.Curiosity : .5f;
        float tired = state.Human.Initialized ? state.Human.Fatigue : .1f;
        float caution = state.AiArchetype == Archetype.Cautious ? .9f : state.Human.Initialized ? Math.Clamp((state.Human.Sensitivity - .8f) / .4f, .1f, .9f) : .5f;
        float greed = state.AiArchetype == Archetype.Scavenger ? .95f : Math.Clamp(Policy(state).LootChance / 100f, .15f, .8f);
        return new JourneyTraits(curiosity, caution, greed, tired);
    }

    private static float ReadFullness(Inventory inventory, long started)
    {
        // Estimate occupied grid area from native top-level items, not the
        // number of equipment attachments. Unknown/oversized grids return 0.
        int capacity = 0, occupied = 0, inspected = 0;
        var equipment = inventory.Equipment;
        if (equipment == null)
            return 0;
        foreach (var slot in JourneyStorage)
        {
            var container = equipment.GetSlot(slot)?.ContainedItem?.TryCast<CompoundItem>();
            if (container?.Grids == null)
                continue;
            foreach (var grid in container.Grids)
            {
                if (grid == null || grid.GridWidth <= 0 || grid.GridHeight <= 0 || grid.GridWidth > 32 || grid.GridHeight > 32)
                    return 0;
                capacity += grid.GridWidth * grid.GridHeight;
                foreach (var item in grid.Items)
                {
                    if (++inspected > 96 || Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2.0)
                        return 0;
                    if (item != null) occupied += Math.Clamp(item.Width, 0, 32) * Math.Clamp(item.Height, 0, 32);
                }
            }
        }
        return capacity > 0 ? Math.Clamp((float)occupied / capacity, 0, 1) : 0;
    }

    private static void SampleJourney(BotOwner bot, BotState state, double now)
    {
        if (!JourneysEnabled)
            return;
        try
        {
            var loot = bot.PatrollingData?.LootData;
            if (loot != null && LegacyLootPreferenceEnabled)
            {
                RememberNativeSearchOwner(bot, state, loot);
                ObservePreferredPointProgress(loot, state, now);
            }
            if (ReleaseFeatures.ExperimentalIndependentPoi) SampleLiveLootGrid(bot, now);
            if (ReleaseFeatures.ExperimentalExitDiagnostics)
            {
                SampleExitGrid(bot, now);
                TickIncrementalGeometry(bot, state, now);
            }
            if (loot != null && loot.IsAtLootPoint)
            {
                state.JourneyLootSeenAt = now;
                var point = loot.CachedLootPoint;
                if (point != null && JourneyPolicy.TryPointKey(point.Id, out int key))
                {
                    if (state.Journey.ObservePoint(key)) _pointVisits++;
                    if (ReleaseFeatures.ExperimentalIndependentPoi) ObservePoiApproachNative(state, key, now);
                }
                int id = loot.TargetLootCluster?.ClusterId ?? (point == null || point.Id < 0 || point.Id > 500000 ? -1 : 1000000 + point.Id);
                if (id >= 0)
                {
                    if (state.JourneyIntervalLocation >= 0 && state.JourneyIntervalLocation != id)
                        state.JourneyIntervalAmbiguous = true;
                    state.JourneyIntervalLocation = id;
                }
                if (id >= 0 && !state.Journey.Visited(id))
                {
                    state.Journey.Visit(id);
                    _journeyVisits++;
                }
            }

            // Global and per-bot sparse snapshots, with strict item count.
            if (now < state.JourneyNextSample || now < _nextInventorySample)
                return;
            state.JourneyNextSample = now + 22;
            _nextInventorySample = now + (LowImpact ? 3 : 2);
            // Archived exit diagnostics must never run in the current scope.
            if (ReleaseFeatures.ExperimentalExitDiagnostics && OrdinaryRole(bot.Role))
            {
                ProbePhysicalExit(bot, state, now);
            }
            var inventory = bot.Profile?.Inventory;
            if (inventory == null)
                return;
            if (ReleaseFeatures.ExperimentalExitDiagnostics && OrdinaryRole(bot.Role))
            {
                // Passive diagnostics only: false here represents no positive observation, not native denial.
                bool wantsExit = ObserveNpcNativeDesire(bot, state);
                ObserveIndependentExitSample(bot, state, now, wantsExit);
                if (wantsExit)
                {
                    _nativeWantsExitSamples++;
                    if (SuggestJourneyExit(bot, state, now, true))
                    {
                        _journeyExitQualified++;
                        if (!_exitDiagnosticFault) ObserveQualifiedExit(bot, state, now);
                    }
                }
            }
            if (state.JourneyEvidenceOverflow) return;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool recentLoot = state.JourneyInventory != null && now - state.JourneyLootSeenAt <= 30;
            int inspected = 0;
            long started = Stopwatch.GetTimestamp();
            foreach (var item in inventory.GetPlayerItems(EPlayerItems.Equipment))
            {
                if (++inspected > 160 || Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2.0)
                {
                    _journeyIncomplete++;
                    return; // partial snapshots never become loot evidence
                }
                if (item == null || string.IsNullOrEmpty(item.Id))
                    continue;
                ids.Add(item.Id);
            }
            if (ids.Count == 0)
                return;
            _journeySnapshots++;
            if (recentLoot && state.JourneyInventory != null)
            {
                int added = 0;
                foreach (string id in ids)
                    if (!state.JourneyInventory.Contains(id) && state.JourneySeenIds.Add(id))
                        added++;
                // Count positive inventory changes correlated with a native loot
                // visit, not objective intention. No claim of exact item transfer.
                // Item identity count is sufficient for the retained evidence.
                // Do not call native pricing for a retired exit-value policy.
                state.Journey.Acquire(added, 0);
                _journeyInventoryGains += added;
                // Correlation, not proof of transfer. Require a recent
                // observed location rather than crediting every visit.
                if (added > 0 && !state.JourneyIntervalAmbiguous && state.JourneyIntervalLocation >= 0)
                {
                    int prior = state.Journey.RewardingLocations;
                    state.Journey.RecordRewardingLocation(state.JourneyIntervalLocation);
                    _journeyRewardingLocations += state.Journey.RewardingLocations - prior;
                }
            }
            // Only completed snapshots advance the evidence interval.
            state.JourneyIntervalLocation = -1;
            state.JourneyIntervalAmbiguous = false;
            state.JourneySeenIds.UnionWith(ids);
            if (state.JourneySeenIds.Count > 320)
            {
                // Keep bounded memory and permanently mark this NPC's cumulative evidence
                // incomplete; later snapshots cannot double-credit forgotten values.
                state.JourneyEvidenceOverflow = true;
                if (ReleaseFeatures.ExperimentalExitDiagnostics)
                {
                    state.ExitIntentUntil = 0;
                    AbandonGraphApproach(state);
                }
                state.JourneyInventory = null;
                state.JourneySeenIds.Clear();
                return;
            }
            state.JourneyInventory = ids;
            state.LastCompleteInventory = now;
            if ((ReleaseFeatures.ExperimentalIndependentPoi || ReleaseFeatures.ExperimentalExitDiagnostics) &&
                Stopwatch.GetElapsedTime(started).TotalMilliseconds <= 1.0)
            {
                state.JourneyFullness = ReadFullness(inventory, started);
                state.LastFullness = state.JourneyFullness > 0 ? now : 0;
            }
            if (ReleaseFeatures.ExperimentalExitDiagnostics && OrdinaryRole(bot.Role))
            {
                bool intentReady = IsExitIntentReady(bot, state, now);
                ObserveExitIntent(bot, state, now, intentReady);
                if (state.ExitIntentUntil > now && state.GraphApproach == null && now >= state.NextIntentGeometry &&
                    QueueGeometryProbe(bot, state, RoleExitSide(bot.Role), intentReady, now))
                    state.NextIntentGeometry = now + 30;
            }
        }
        catch (Exception ex)
        {
            _journeyFault = true;
            Warn("NPC journey sensor disabled this raid: " + ex.GetType().Name);
        }
    }

    // Independent of the optional local-route cooldown. The native activity
    // observer must first confirm sustained idle state; every objective veto
    // in AiTryObjective remains active. Completed reservations are not cleared.
    private static void ObserveJourneyOpportunity(BotOwner bot, BotState state, Activity activity, double now)
    {
        if ((!ReleaseFeatures.ExperimentalIndependentPoi && !ReleaseFeatures.SupplementalObjectives) ||
            !JourneysEnabled || activity != Activity.Idle || SoundAware(state, now))
            return;
        if (ReleaseFeatures.ExperimentalIndependentPoi && TryIndependentPoiRoute(bot, state, now)) return;
        if (now < state.AiNextObjective || now < _aiNextObjective) return;
        double quiet = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        if (quiet <= 0 || now - quiet < 30 || state.TrackingOwnMove)
            return;
        _journeyOpportunities++;
        try
        {
            ObserveHealth(bot, state, now);
            AiTryObjective(bot, state, now, bot.BotsGroup == null || bot.BotsGroup.MembersCount != 1);
        }
        catch (Exception ex)
        {
            _journeyFault = true;
            Warn("NPC journey opportunity sensor disabled: " + ex.GetType().Name);
        }
    }

    private static bool TryPoiSearch(BotOwner bot, BotState state, PatrolLootPointsData loot)
    {
        if (!TrySelectLivePoi(bot, state, bot.Position, 6, out var target, out int pointKey) ||
            !JourneyPolicy.TryNarrowSearch(144f, (target - bot.Position).magnitude, out float narrowed))
            return false;
        _poiRequests++;
        state.Journey.DeferPreference(pointKey, Now);
        _supplementalSearch = true;
        try { loot.UpdateFindNextLootPoint(target, narrowed, 1); }
        finally { _supplementalSearch = false; }
        return true;
    }

    private static double RemainingRaidSeconds(BotOwner bot)
    {
        try
        {
            var game = bot.BotsController?.BotGame?.TryCast<AbstractGame>();
            var timer = game?.GameTimer;
            if (game == null || game.Status != GameStatus.Started || timer == null || !timer.SessionTime.HasValue)
                return -1;
            return Math.Max(0, timer.SessionTime.Value.TotalSeconds - timer.GetPastTime().TotalSeconds);
        }
        catch { return -1; }
    }

    private static bool SuggestJourneyExit(BotOwner bot, BotState state, double now, bool nativeWantsExit)
    {
        if (!nativeWantsExit)
            return false;
        double remaining = RemainingRaidSeconds(bot);
        if (remaining < 0)
            return false;
        return JourneyPolicy.Intent(state.Journey.Acquisitions, state.Journey.RewardingLocations,
            state.JourneyFullness, GetJourneyTraits(state).Fatigue, now - _started, remaining, true, state.Wounded,
            state.Journey.CollectedValue, 100000 + GetJourneyTraits(state).Greed * 250000)
            == JourneyIntent.ConsiderExit;
    }

    private static void ReportJourneys()
    {
        if (!PerformanceDiagnostics)
            return;
        Info($"[Journeys250] arrival observations={_journeyVisits}; inventory snapshots={_journeySnapshots}; incomplete snapshots={_journeyIncomplete}; correlated inventory gains={_journeyInventoryGains}; poi evaluated={_poiConsidered}; visit preferences={_poiVisits}; bypass={_poiBypasses}; avoid={_poiAvoided}; native poi requests={_poiRequests}; stable idle opportunities={_journeyOpportunities}; optional exit requests={_journeyExitRequests}; native exit area samples={_exitAreaSamples}; rewarding locations={_journeyRewardingLocations}; deferred preferences={_journeyDeferred}; sensor fault={_journeyFault}");
        if (ReleaseFeatures.ExperimentalIndependentPoi) ReportPoiApproaches();
        if (LegacyLootPreferenceEnabled) ReportNativeSearches();
        if (ReleaseFeatures.ExperimentalExitDiagnostics) ReportExitDiagnostics();
        if (ReleaseFeatures.ExperimentalExitDiagnostics || ReleaseFeatures.ExperimentalPopulation) ReportPopulation();
    }

    private static void ResetJourneys()
    {
        ResetPoiApproaches();
        ResetNativeSearches();
        ResetPopulation();
        ResetExitDiagnostics();
        _journeyFault = false;
        _nextInventorySample = 0;
        _journeyVisits = _journeyInventoryGains = _journeySnapshots = _journeyIncomplete = 0;
        _poiConsidered = _poiVisits = _poiBypasses = _poiAvoided = _poiRequests = 0;
        _exitAreaSamples = _journeyExitRequests = _journeyOpportunities = 0;
        _journeyDeferred = _journeyRewardingLocations = 0;
    }
}
