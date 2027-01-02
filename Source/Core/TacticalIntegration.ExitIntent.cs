#nullable enable
using System;
using EFT;

namespace LivingTarkov.Core;

// Fictional NPC planning state distinct from the original game's exit
// permission and movement. Form a voluntary intention after real loot
// evidence and native quiet-state checks. No timers/leave flags changed.
public static partial class TacticalIntegration
{
    private static int _intentConsidered, _intentDeferred, _intentCreated, _intentStillActive, _intentExpired, _intentNativeCompletePath, _intentPlanningWindow, _intentAmbientDefers;
    private static bool _intentFault;

    private static bool IsExitIntentReady(BotOwner bot, BotState state, double now)
    {
        if (state.JourneyEvidenceOverflow || state.LastCompleteInventory <= 0 ||
            now - state.LastCompleteInventory > 60) return false;
        var traits = GetJourneyTraits(state);
        return MapExitPolicy.LootReady(state.Journey.Acquisitions, state.Journey.RewardingLocations,
            (state.LastFullness > 0 && now - state.LastFullness <= 45) ? state.JourneyFullness : 0, state.Journey.CollectedValue, traits.Greed, now - _started, RemainingRaidSeconds(bot));
    }

    private static void ObserveExitIntent(BotOwner bot, BotState state, double now, bool ready)
    {
        if (_intentFault || !JourneysEnabled) return;
        try
        {
            if (state.ExitIntentUntil > 0 && state.ExitIntentUntil <= now)
            { state.ExitIntentUntil = 0; _intentExpired++; }
            if (!ready) { state.ExitIntentUntil = 0; return; }
            _intentConsidered++;
            var memory = bot.Memory;
            var requests = bot.BotRequestController;
            var weapon = bot.WeaponManager;
            var loot = bot.PatrollingData?.LootData;
            var mover = bot.Mover;
            bool quiet = memory != null && memory.GoalEnemy == null && !memory.IsUnderFire && !memory.IsHit(10f);
            bool known = TryNativeDecision(bot, out var decision);
            bool medicineOrReload = bot.Medecine == null || bot.Medecine.Using || weapon?.Reload == null || weapon.Reload.Reloading || weapon.IsChangingWeapon;
            bool busy = state.TrackingOwnMove || requests == null || requests.CurRequest != null || requests.HaveActivatedRequests() ||
                loot == null || loot.IsAtLootPoint || loot.CachedLootPoint != null || loot.ClusterLootingNow() ||
                mover == null || mover.IsMoving || mover.HasPathAndNoComplete || bot.ShootData == null || bot.ShootData.Shooting;
            if (!ExitPathEvidencePolicy.CanFormExitIntent(ready, OrdinaryRole(bot.Role), quiet, known))
            { _intentDeferred++; return; }
            // An ordinary character can decide to leave while finishing a
            // native task. Only the optional intent is stored; never interrupt it.
            if (state.ExitIntentUntil > now) _intentStillActive++;
            else _intentCreated++;
            state.ExitIntentUntil = now + 180; // Renew only after fresh qualifying evidence.
            if (ExitPathEvidencePolicy.CanOfferExitPlanning(true, known && PeaceDecision(decision), medicineOrReload, busy))
                _intentPlanningWindow++;
            else _intentDeferred++;
        }
        catch (Exception ex) { _intentFault = true; Warn("Optional exit intention disabled: " + ex.GetType().Name); }
    }

    private static void ObserveExitIntentNativePath(BotState state, double now)
    {
        if (state.ExitIntentUntil > now) _intentNativeCompletePath++;
        // A path/candidate does not authorize removal or prove a native exit.
        // Until that mechanism is verified, no movement/leave request issued.
    }

    private static bool DeferAmbientForExitIntent(BotState state, double now)
    {
        if (_intentFault || !JourneysEnabled || state.JourneyEvidenceOverflow || state.ExitIntentUntil <= now ||
            state.LastCompleteInventory <= 0 || now - state.LastCompleteInventory > 60) return false;
        // A character with an intention to depart need not accept our extra
        // wandering goal. The game's own patrol/loot/other goals are untouched.
        _intentAmbientDefers++;
        return true;
    }

    private static void ResetExitIntent()
    {
        _intentFault = false;
        _intentConsidered = _intentDeferred = _intentCreated = _intentStillActive = _intentExpired = _intentNativeCompletePath = _intentPlanningWindow = _intentAmbientDefers = 0;
    }
    private static void ReportExitIntent() => Info($"[ExitIntent260P5] sufficient loot samples={_intentConsidered}; native busy or unknown={_intentDeferred}; calm planning windows={_intentPlanningWindow}; supplemental wandering deferred={_intentAmbientDefers}; individual intentions created={_intentCreated}; still active={_intentStillActive}; expired={_intentExpired}; eligible complete paths with intent={_intentNativeCompletePath}; direct intent-module movement requests=0; departure commands=0; fault={_intentFault}");
}
