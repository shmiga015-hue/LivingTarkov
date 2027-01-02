#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using Il2CppInterop.Runtime;
using BotCurrentTactic = global::BotsGroup.BotCurrentTactic;

namespace LivingTarkov.Core;
// Observe and recover existing game-native cover movement.
public static partial class TacticalIntegration
{

    private static bool SameCover(CustomNavigationPoint? point, Vector3 position, int id) => point != null && point.Id == id && Finite(point.Position) && (point.Position - position).sqrMagnitude <= 0.25f;
    private static bool PrepareCoverPoint(BotOwner bot, BotMover mover, CustomNavigationPoint point, BotState state, double now)
    {
        if (_coverMoveFailed || state.PreparedCover || state.TrackingOwnMove || !TryNativeDecision(bot, out var decision)
            || (decision != BotLogicDecision.holdPosition && decision != BotLogicDecision.shootFromPlace))
            return false;
        var memory = bot.Memory;
        var request = bot.BotRequestController;
        Vector3 origin = bot.Position, destination = point.Position;
        if (memory == null || memory.IsInCover || memory.CurCustomCoverPoint != null || memory.IsUnderFire
            || memory.GoalEnemy == null || memory.GoalEnemy.IsVisible || memory.GoalEnemy.CanShoot || request == null
            || request.CurRequest != null || request.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete
            || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || bot.Medecine == null
            || bot.Medecine.Using || bot.ShootData == null || bot.ShootData.Shooting || !Finite(origin) || !Finite(destination)
            || (origin - destination).sqrMagnitude <= 2.25f || point.IsSpotted || !point.IsFreeById(bot.Id))
            return false;
        long started = Stopwatch.GetTimestamp();
        try
        {
            memory.SetCoverPoints(point, "LivingTarkov.Update18.prepare");
            if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
            {
                _coverHandoffRefused++;
                return false;
            }

            _preparedCover++;
            _coverAssigned++;
            state.PreparedCover = true;
            state.PreparedIndependent = false;
            state.PreparedOrigin = origin;
            state.PreparedDestination = destination;
            state.PreparedId = point.Id;
            state.PreparedUntil = now + 16;
            return true;
        }
        finally
        {
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void ClearPreparedCover(BotState state, bool lost)
    {
        if (lost && state.PreparedCover && state.PreparedIndependent)
            _planPendingLost++;
        state.PreparedCover = false;
        state.PreparedIndependent = false;
    }

    private static void ObservePreparedCover(BotOwner bot, BotState state, double now, GroupState? squad)
    {
        if (!state.PreparedCover)
            return;
        try
        {
            if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || state.TrackingOwnMove || (state.PreparedIndependent
                && !NewRouteSelection)
                || !SameCover(bot.Memory?.CurCustomCoverPoint, state.PreparedDestination, state.PreparedId))
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
                return;
            }

            if (now > state.PreparedUntil)
            {
                ClearPreparedCover(state, true);
                _preparedExpired++;
                return;
            }

            var mover = bot.Mover;
            if (mover == null)
                return;
            if (bot.BotRequestController?.CurRequest != null || bot.Medecine == null || bot.Medecine.Using)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
                return;
            }

            if (!PathMatches(mover, state.PreparedDestination))
            {
                if (mover.IsMoving || mover.HasPathAndNoComplete)
                {
                    ClearPreparedCover(state, true);
                    _preparedAbandoned++;
                }

                return;
            }

            for (int i = CoverWatches.Count - 1; i >= 0; i--)
                if (!CoverWatches[i].State.TrackingOwnMove || ReferenceEquals(CoverWatches[i].State, state))
                {
                    CoverWatches.RemoveAt(i);
                    _coverWatchRemoved++;
                }

            if (CoverWatches.Count >= MaxCoverWatches)
            {
                _watchLimit++;
                return;
            }

            Vector3 origin = state.PreparedOrigin, destination = state.PreparedDestination;
            BeginMoveTracking(state, origin, destination, now, MoveKind.Combat);
            state.NativeCoverMove = true;
            state.CoverTargetId = state.PreparedId;
            state.PlannedCoverMove = state.PreparedIndependent;
            if (state.PlannedCoverMove)
            {
                _planAccepted++;
                _planPendingAdopted++;
            }

            state.CoverInitialDistance = (destination - origin).magnitude;
            state.RouteMatched = true;
            _nativeRouteConfirmed++;
            ClearPreparedCover(state, false);
            _preparedAdopted++;
            _coverNativeInitiated++;
            CoverWatches.Add((bot, state));
            RegisterCoverMove(bot, state, now, squad);
            TrackOwnMove(bot, state, now);
        }
        catch (Exception ex)
        {
            ClearPreparedCover(state, true);
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            Warn("[AdvancedAI] Tactical cover observation disabled for raid: " + ex.GetType().Name);
        }
    }

    private static void RegisterCoverMove(BotOwner bot, BotState state, double now, GroupState? groupState)
    {
        Metrics(state).Accepted++;
        Personality(state).Reposition++;
        if (groupState != null)
        {
            groupState.NextMove = now + (groupState.Style == SquadStyle.Guarded ? 17 : groupState.Style == SquadStyle.Mobile ? 9 : GroupInterval);
            groupState.MovingBot = bot.Id;
            groupState.CommandPending = false;
            groupState.EnemyId = state.EnemyId;
            groupState.SupportUntil = now + 12;
            if (bot.Id == groupState.LeaderId)
                _leaderMoves++;
            else
                _subordinateMoves++;
            _groupMoves++;
            Metrics(state).Group++;
        }
        else
            _soloMoves++;
        FirstAction("Native tactical cover path recovered");
    }

    private static bool AutonomousCoverEligible(BotOwner bot, BotState state, double now)
    {
        var mem = bot.Memory;
        var enemy = mem?.GoalEnemy;
        return mem != null && enemy != null && !mem.IsInCover && !mem.IsUnderFire && enemy.HaveSeenPersonal && !enemy.IsVisible && !enemy.CanShoot && now - state.LastVisible <= RecentContact && !state.TrackingOwnMove;
    }

    private static void QueueCoverOpportunity(BotOwner bot, BotState state, double now)
    {
        if (_coverWaitFailed || now < state.NextCoverProbe)
            return;
        foreach (var item in CoverWaits)
            if (ReferenceEquals(item.State, state))
                return;
        for (int i = CoverWaits.Count - 1; i >= 0; i--)
        {
            var item = CoverWaits[i];
            if (item.State.CoverProbeUntil <= now || item.State.TrackingOwnMove)
                CoverWaits.RemoveAt(i);
        }

        if (CoverWaits.Count >= MaxCoverWaits)
        {
            _coverWaitFull++;
            return;
        }

        state.CoverProbeUntil = now + 12;
        state.NextCoverProbe = now + 15;
        CoverWaits.Add((bot, state));
        _coverWaitAdded++;
    }

    // Only existing stationary candidates are sampled more frequently.
    // The usual recovery method still rechecks all task/path/cover gates.
    private static void WatchOneCoverOpportunity(double now)
    {
        if (CoverWaits.Count == 0 || _coverMoveFailed || _routeSensorFailed)
            return;
        if (_coverWaitCursor >= CoverWaits.Count)
            _coverWaitCursor = 0;
        var item = CoverWaits[_coverWaitCursor];
        var bot = item.Bot;
        var state = item.State;
        bool keep = false;
        try
        {
            if (bot != null && !bot.IsDead && bot.BotState == EBotState.Active && States.TryGetValue(bot.Id, out var current)
                && ReferenceEquals(current, state) && bot.ProfileId == state.ProfileId && now < state.CoverProbeUntil
                && !state.TrackingOwnMove && Ordinary(bot) && bot.Memory?.GoalEnemy != null
                && TryNativeDecision(bot, out var decision))
            {
                var enemy = bot.Memory.GoalEnemy;
                bool native = NativeCoverDecision(decision);
                bool autonomous = !native && OwnCoverDecision(decision) && AutonomousCoverEligible(bot, state, now);
                if ((native || autonomous) && enemy != null)
                {
                    _coverWaitSamples++;
                    bool visible = enemy.IsVisible;
                    if (visible && enemy.HaveSeenPersonal)
                        state.LastVisible = now;
                    if (state.EnemyId == enemy.ProfileId)
                    {
                        if (bot.Mover != null && StableCoverWindow(bot, bot.Mover, state, decision, now, false)
                            && now >= state.NextCoverRecovery && now >= _nextCoverQuery)
                        {
                            _coverWaitReady++;
                            var squad = ObserveSquad(bot, state, now);
                            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, enemy.HaveSeenPersonal, visible, state.HealthKnown && state.Wounded, decision, autonomous);
                        }
                        else if (bot.Mover != null && !bot.Mover.IsMoving && !bot.Mover.HasPathAndNoComplete)
                        {
                            // Refresh only the already verified stationary sample.
                            // No new path lookup is performed here.
                            if (!bot.Mover.Pause && !bot.Mover.Blocked && bot.Mover.CurrentState == global::EBotMoverState.Default
                                && bot.BotRequestController != null && bot.BotRequestController.CurRequest == null
                                && !bot.BotRequestController.HaveActivatedRequests() && bot.Medecine != null
                                && !bot.Medecine.Using && bot.ShootData != null && !bot.ShootData.Shooting)
                                StableCoverWindow(bot, bot.Mover, state, decision, now, true);
                            else
                                state.CoverIdleSince = state.CoverIdleLast = 0;
                        }
                        else
                            state.CoverIdleSince = state.CoverIdleLast = 0;
                        // A moving native cover action may become stationary
                        // before the next full round. Observe, never interrupt it.
                        keep = !state.TrackingOwnMove && !bot.Memory.IsInCover && now < state.CoverProbeUntil && bot.Mover != null && (state.CoverIdleSince > 0 || bot.Mover.IsMoving || bot.Mover.HasPathAndNoComplete);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _coverWaitFaults++;
            _coverWaitFailed = true;
            Warn("[AdvancedAI] Extra cover observation disabled for raid: " + ex.GetType().Name);
        }

        if (!keep)
        {
            state.CoverIdleSince = state.CoverIdleLast = 0;
            CoverWaits.RemoveAt(_coverWaitCursor);
        }
        else
            _coverWaitCursor++;
    }

    private static bool StableCoverWindow(BotOwner bot, BotMover mover, BotState state, BotLogicDecision decision, double now, bool observe)
    {
        if (mover.CurrentState != global::EBotMoverState.Default || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked)
            return false;
        Vector3 position = bot.Position;
        double stamp = mover.LastPathSetTime;
        bool impostor = mover.IsImpostorWorks;
        if (!Finite(position) || !double.IsFinite(stamp))
        {
            if (observe)
                state.CoverIdleSince = state.CoverIdleLast = 0;
            return false;
        }

        bool same = state.CoverIdleSince > 0 && now - state.CoverIdleLast <= (LowImpact ? 25 : 15) && state.CoverIdleDecision == decision && state.CoverIdleImpostor == impostor && Math.Abs(stamp - state.CoverIdleStamp) <= 0.001 && (position - state.CoverIdlePosition).sqrMagnitude <= 0.16f;
        if (!same && observe)
        {
            state.CoverIdleSince = now;
            state.CoverIdlePosition = position;
            state.CoverIdleStamp = stamp;
            state.CoverIdleDecision = decision;
            state.CoverIdleImpostor = impostor;
        }

        if (observe)
            state.CoverIdleLast = now;
        // The impostor property alone is not proof of motion. A stationary
        // default-state mover needs a longer verified idle window. Never
        // change its impostor/LOD state or force the mover API.
        return same && now - state.CoverIdleSince >= (impostor ? 4.0 : 2.0);
    }

    private static bool OwnCoverDecision(BotLogicDecision decision) => decision == BotLogicDecision.holdPosition || decision == BotLogicDecision.shootFromPlace;
    private static bool CoverDecisionAllowed(BotOwner bot, BotState state, double now, BotLogicDecision decision, bool autonomous) => autonomous ? OwnCoverDecision(decision) && AutonomousCoverEligible(bot, state, now) : NativeCoverDecision(decision);
    private static void TryRecoverCoverAction(BotOwner bot, BotState state, double now, GroupState? groupState, Vector3 threat, bool personallySeen, bool visible, bool wounded, BotLogicDecision decision, bool autonomous)
    {
        if (autonomous)
            _ownCoverSamples++;
        else
            _coverDecisionSamples++;
        if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || state.TrackingOwnMove)
        {
            state.CoverIdleSince = state.CoverIdleLast = 0;
            return;
        }

        try
        {
            var mover = bot.Mover;
            var memory = bot.Memory;
            var request = bot.BotRequestController;
            if (AiFair && !personallySeen && memory != null && !memory.IsUnderFire && !memory.IsHit(6f))
            {
                _aiFairDeferred++;
                state.CoverIdleSince = state.CoverIdleLast = 0;
                return;
            }

            bool busy = true;
            if (mover == null || memory == null || request == null || bot.Medecine == null || bot.ShootData == null)
                _coverMissingApi++;
            else if (bot.Medecine.Using)
                _coverMedicineBusy++;
            else if (bot.ShootData.Shooting)
                _coverShootingBusy++;
            else if (request.CurRequest != null || request.HaveActivatedRequests())
                _coverRequestBusy++;
            else if (mover.Pause)
                _coverMoverPaused++;
            else if (mover.Blocked)
                _coverMoverBlocked++;
            else if (mover.CurrentState != global::EBotMoverState.Default)
                _moverStateBusy++;
            else
                busy = false;
            if (busy || mover == null || memory == null)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverBusy++;
                return;
            }

            if (mover.IsMoving || mover.HasPathAndNoComplete)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverNativeMoving++;
                if (!autonomous && !memory.IsInCover)
                    QueueCoverOpportunity(bot, state, now);
                return;
            }

            if (memory.IsInCover)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverInCover++;
                return;
            }

            bool impostor = mover.IsImpostorWorks;
            if (impostor)
                _impostorSamples++;
            if (!StableCoverWindow(bot, mover, state, decision, now, true))
            {
                if (impostor)
                    _coverImpostor++;
                QueueCoverOpportunity(bot, state, now);
                return;
            }

            if (impostor)
                _impostorStable++;
            if (now < state.NextCoverRecovery || now < _nextCoverQuery)
                return;
            // A completed watch may await its slot; remove it before reuse.
            for (int i = CoverWatches.Count - 1; i >= 0; i--)
                if (!CoverWatches[i].State.TrackingOwnMove || ReferenceEquals(CoverWatches[i].State, state))
                {
                    CoverWatches.RemoveAt(i);
                    _coverWatchRemoved++;
                }

            if (CoverWatches.Count >= MaxCoverWatches)
            {
                _watchLimit++;
                return;
            }

            if (groupState != null && (groupState.NextMove > now || (groupState.MovingBot != bot.Id
                && States.TryGetValue(groupState.MovingBot, out var previous) && previous.TrackingOwnMove
                && previous.NativeCoverMove)))
            {
                _coverGroupBusy++;
                state.NextCoverRecovery = Math.Max(state.NextCoverRecovery, now + 3);
                return;
            }

            state.NextCoverRecovery = now + Math.Max(12, TraitsFor(state).ThinkDelay);
            _coverIdleWindows++;
            _nextCoverQuery = now + (LowImpact ? 4.0 : CoverQueryInterval);
            _lastCombatCover = now;
            var selected = memory.CurCustomCoverPoint;
            Vector3 priorPosition = selected == null ? default : selected.Position;
            bool pending = state.PreparedCover && SameCover(selected, state.PreparedDestination, state.PreparedId);
            float maxCurrent = pending && state.PreparedIndependent ? 28f : 22f;
            bool usable = false;
            if (selected != null && Finite(priorPosition))
            {
                float length = (priorPosition - bot.Position).magnitude;
                usable = length > 1.5f && length <= maxCurrent && Math.Abs(priorPosition.y - bot.Position.y) <= 3f && !selected.IsSpotted && selected.IsFreeById(bot.Id) && !RecentlyRejected(state, priorPosition, now);
                if (usable && autonomous)
                    usable = Finite(threat) && selected.CanIHideFromPos(16f, true, true, threat);
            }

            if (selected != null && !usable)
                _coverTargetRejected++;
            if (!usable || selected == null)
                return;
            _coverAttempts++;
            Metrics(state).Attempts++;
            _coverCurrent++;
            bool accepted = StartCoverMove(bot, mover, selected, state, now, false, autonomous);
            state.CoverIdleSince = state.CoverIdleLast = 0;
            if (!accepted)
                return;
            ClearPreparedCover(state, false);
            RegisterCoverMove(bot, state, now, groupState);
        }
        catch (Exception ex)
        {
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            Warn("[AdvancedAI] Tactical cover recovery disabled for raid: " + ex.GetType().Name);
        }
    }
}
