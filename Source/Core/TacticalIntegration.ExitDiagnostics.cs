#nullable enable
using System;
using EFT;

namespace LivingTarkov.Core;

// Observe the game's exit layer and native lookup outcomes separately from
// selected intentions. No native return value, timer or task is overwritten.
public static partial class TacticalIntegration
{
    private static int _exitLayerChecks, _exitLayerYes, _exitLeaderChecks, _exitLeaderYes;
    private static int _exitNativeSearches, _exitCachedAfterSearch;
    private static int _exitNodeUpdates, _exitQualifiedGroup, _exitQualifiedSolo, _exitQualifiedCached;
    private static int _exitQualifiedLoot, _exitQualifiedMoving, _exitQualifiedUnavailable;
    private static int _exitQualifiedOther, _exitLookupOffered, _exitLookupInvoked;
    private static bool _exitDiagnosticFault;
    private static int _exitSearchTimerChanged, _exitSearchTimerSame, _exitSearchTimerUnknown;

    private static bool ObserveExits => ReleaseFeatures.ExperimentalExitDiagnostics && JourneysEnabled && PerformanceDiagnostics &&
        _world != null && !_exitDiagnosticFault && Environment.CurrentManagedThreadId == _populationThread;

    internal static void ObserveExitLayer(bool permitted)
    {
        if (!ObserveExits) return;
        _exitLayerChecks++;
        if (permitted) _exitLayerYes++;
    }

    internal static void ObserveExitLeader(bool wantsExit)
    {
        if (!ObserveExits) return;
        _exitLeaderChecks++;
        if (wantsExit) _exitLeaderYes++;
    }

    internal static float ObserveExitSearchStart(PatrolExfiltrationPointsData instance)
    {
        System.Threading.Interlocked.Increment(ref _contractSearchHookHits);
        if (!ObserveExits) { System.Threading.Interlocked.Increment(ref _contractSearchIgnored); return float.NaN; }
        try { return instance._nextCheck; }
        catch { _exitDiagnosticFault = true; return float.NaN; }
    }

    internal static void ObserveExitSearch(PatrolExfiltrationPointsData instance, float timerBefore)
    {
        if (!ObserveExits) return;
        try
        {
            _exitNativeSearches++;
            float after = instance._nextCheck;
            if (!float.IsFinite(timerBefore) || !float.IsFinite(after)) _exitSearchTimerUnknown++;
            else if (after == timerBefore) _exitSearchTimerSame++;
            else _exitSearchTimerChanged++;
            if (instance.CachedExfiltrationPoint != null) _exitCachedAfterSearch++;
        }
        catch { _exitDiagnosticFault = true; }
    }

    internal static void ObserveExitNode()
    {
        System.Threading.Interlocked.Increment(ref _contractNodeHookHits);
        if (ObserveExits) _exitNodeUpdates++;
        else System.Threading.Interlocked.Increment(ref _contractNodeIgnored);
    }

    private static void ObserveQualifiedExit(BotOwner bot, BotState state, double now)
    {
        // A native WannaLeave result and policy qualification were both
        // observed. Record why it is not yet an actionable lookup.
        try
        {
            ObserveExitAvailability(bot);
            if (bot.BotsGroup?.MembersCount != 1)
            {
                _exitQualifiedGroup++;
                return; // Native group departures remain entirely native.
            }
            _exitQualifiedSolo++;
            var patrol = bot.PatrollingData;
            var loot = patrol?.LootData;
            if (patrol?.ExfiltrationData?.CachedExfiltrationPoint != null) { _exitQualifiedCached++; return; }
            if (loot == null || loot.IsAtLootPoint || loot.CachedLootPoint != null ||
                ((loot.ClusterLootingNow() || loot.TargetLootCluster != null) &&
                 !HasCompletedReservation(bot, loot, state, now)))
            {
                _exitQualifiedLoot++;
                return;
            }
            if (bot.Mover == null || bot.Mover.IsMoving || bot.Mover.HasPathAndNoComplete)
            {
                _exitQualifiedMoving++;
                return;
            }
            if (bot.Memory == null || bot.Memory.GoalEnemy != null || bot.Memory.IsUnderFire ||
                bot.Medecine == null || bot.Medecine.Using || !state.HealthKnown || state.TrackingOwnMove)
            {
                _exitQualifiedUnavailable++;
                return;
            }
            if (!TryNativeDecision(bot, out var decision) || !PeaceDecision(decision))
            {
                _exitQualifiedOther++;
                return;
            }
            // Only ask the same native search method that the existing idle
            // objective adapter uses. Its full safety gate still applies.
            // This sparse offer does not require an additional 30s idle timer.
            _exitLookupOffered++;
            if (AiTryObjective(bot, state, now, false, exitOnly: true)) _exitLookupInvoked++;
        }
        catch { _exitDiagnosticFault = true; }
    }

    private static void ResetExitDiagnostics()
    {
        _exitLayerChecks = _exitLayerYes = _exitLeaderChecks = _exitLeaderYes = 0;
        _exitNativeSearches = _exitCachedAfterSearch = 0;
        _exitNodeUpdates = _exitQualifiedGroup = _exitQualifiedSolo = _exitQualifiedCached = 0;
        _exitQualifiedLoot = _exitQualifiedMoving = _exitQualifiedUnavailable = _exitQualifiedOther =
            _exitLookupOffered = _exitLookupInvoked = 0;
        _exitSearchTimerChanged = _exitSearchTimerSame = _exitSearchTimerUnknown = 0;
        _exitDiagnosticFault = false;
        ResetExitAvailability();
        ResetNativeContract();
    }

    private static void ReportExitDiagnostics()
    {
        ReportExitAvailability();
        ReportNativeContract();
        Info($"[NativeExit250P17] layer checks={_exitLayerChecks}; layer allowed={_exitLayerYes}; leader checks={_exitLeaderChecks}; leader wants exit={_exitLeaderYes}; native search calls={_exitNativeSearches}; cached after search={_exitCachedAfterSearch}; native exit node updates={_exitNodeUpdates}; fault={_exitDiagnosticFault}");
        Info($"[ExitSearchOutcome250P17] native timer changed={_exitSearchTimerChanged}; native timer unchanged={_exitSearchTimerSame}; unknown timer={_exitSearchTimerUnknown}");
        Info($"[QualifiedExit250P17] group samples={_exitQualifiedGroup}; solo samples={_exitQualifiedSolo}; cached exit={_exitQualifiedCached}; active or unknown loot={_exitQualifiedLoot}; moving={_exitQualifiedMoving}; unavailable={_exitQualifiedUnavailable}; other decision={_exitQualifiedOther}; lookup offers={_exitLookupOffered}; adapter invoked={_exitLookupInvoked}");
    }
}
