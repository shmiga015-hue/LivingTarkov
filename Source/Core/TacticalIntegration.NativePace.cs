#nullable enable
using System;
using BepInEx.Configuration;
using EFT;

namespace LivingTarkov.Core;

// Private preview: help the stock game resume its own explicit run state.
// This does not plan flanking paths or change movement parameters, animation
// speed, stamina, or the native decision. A single native request is observed
// afterwards, never sustained by rewriting sprint every tick.
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _nativePace;
    private static bool _paceFault;
    private static int _paceEpisodes, _paceAlreadyRunning, _paceRequests, _paceObserved, _paceUnconfirmed;
    private static double _nextPaceRequest;
    private static readonly int[] PaceGateCounts = new int[6];

    private static void BindNativePace(ConfigFile cfg) =>
        _nativePace = cfg.Bind("Advanced AI", "Preview 2 native run assistance", true,
            "Private preview: one native sprint request for an already active stock run decision if the game permits sprint. No speed multiplier.");

    private static void ObserveNativePace(BotOwner bot, BotState state, double now, bool known, BotLogicDecision decision)
    {
        if (_nativePace?.Value != true || _paceFault || !Adaptive) return;
        try
        {
            var mover = bot.Mover;
            // No run will be introduced into an unrelated game animation or
            // route. If the stock brain stops selecting run, the episode ends.
            bool nativeRun = known && (decision == BotLogicDecision.runToCover || decision == BotLogicDecision.runToCoverZigZag);
            if (state.PaceWatchUntil > 0)
            {
                if (nativeRun && mover != null && mover.IsMoving && mover.Sprinting)
                { _paceObserved++; state.PaceWatchUntil = 0; }
                else if (!nativeRun || now >= state.PaceWatchUntil)
                { _paceUnconfirmed++; state.PaceWatchUntil = 0; }
            }
            if (!nativeRun || mover == null)
            { state.PaceEpisodeAt = 0; state.PaceAttempted = false; return; }
            if (state.PaceEpisodeAt == 0)
            {
                state.PaceEpisodeAt = now;
                state.PaceAttempted = false;
                state.PaceGateMask = 0;
                _paceEpisodes++;
                if (mover.Sprinting) { state.PaceAttempted = true; _paceAlreadyRunning++; }
                return;
            }
            if (state.PaceAttempted) return;
            if (mover.Sprinting)
            { state.PaceAttempted = true; _paceAlreadyRunning++; return; }
            var requests = bot.BotRequestController;
            var weapon = bot.WeaponManager;
            bool free = requests != null && requests.CurRequest == null && !requests.HaveActivatedRequests() &&
                !state.TrackingOwnMove && !state.PreparedCover && bot.Medecine != null && !bot.Medecine.Using &&
                bot.ShootData != null && !bot.ShootData.Shooting && weapon != null && weapon.Reload != null &&
                !weapon.Reload.Reloading && !weapon.IsChangingWeapon && weapon.IsWeaponReady;
            bool moving = mover.IsMoving && mover.HasPathAndNoComplete && !mover.Pause && !mover.Blocked &&
                mover.CurrentState == global::EBotMoverState.Default;
            bool nativePermit = bot.CanSprintPlayer && !mover.NoSprint;
            bool stable = now - state.PaceEpisodeAt >= .5;
            bool healthy = state.HealthKnown && !state.Wounded;
            bool budget = now >= _nextPaceRequest && now >= state.NextPaceRequest;
            CountPaceGate(state, 0, !stable);
            CountPaceGate(state, 1, !moving);
            CountPaceGate(state, 2, !nativePermit);
            CountPaceGate(state, 3, !free);
            CountPaceGate(state, 4, !healthy);
            CountPaceGate(state, 5, !budget);
            if (!NativePacePolicy.MayRequestRun(nativeRun, stable, moving, nativePermit,
                !free, healthy, budget, state.PaceAttempted, mover.Sprinting)) return;

            state.PaceAttempted = true;
            state.NextPaceRequest = now + 12;
            _nextPaceRequest = now + (LowImpact ? 2 : 1);
            // The public native method takes (value, withDebugCallback).
            // No MaxSprintSpeed, SetSprintSpeed or direct velocity writes.
            mover.Sprint(true, false);
            _paceRequests++;
            state.PaceWatchUntil = now + 2.5;
        }
        catch (Exception ex)
        {
            _paceFault = true;
            Warn("Optional native run assistance disabled: " + ex.GetType().Name);
        }
    }

    private static void CountPaceGate(BotState state, int index, bool blocked)
    {
        if (!blocked || (state.PaceGateMask & (1 << index)) != 0) return;
        state.PaceGateMask |= 1 << index;
        PaceGateCounts[index]++;
    }

    private static void ResetNativePace()
    {
        _paceFault = false;
        Array.Clear(PaceGateCounts);
        _nextPaceRequest = 0;
        _paceEpisodes = _paceAlreadyRunning = _paceRequests = _paceObserved = _paceUnconfirmed = 0;
    }

    private static void ReportNativePace()
    {
        Info($"[PaceGates260P3] distinct run episodes with gates: unstable={PaceGateCounts[0]}; no active path={PaceGateCounts[1]}; native disallows sprint={PaceGateCounts[2]}; busy={PaceGateCounts[3]}; health unknown or wounded={PaceGateCounts[4]}; budget={PaceGateCounts[5]}");
        Info($"[NativePace260P2] native run episodes={_paceEpisodes}; already sprinting={_paceAlreadyRunning}; assistance requests={_paceRequests}; subsequent native sprint observed={_paceObserved}; unconfirmed={_paceUnconfirmed}; fault={_paceFault}");
    }
}
