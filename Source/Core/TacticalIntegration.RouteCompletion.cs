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
// Track the lifecycle of the existing native movement request.
public static partial class TacticalIntegration
{

    private static void TrackOwnMove(BotOwner bot, BotState state, double now)
    {
        if (!state.TrackingOwnMove)
            return;
        if (state.MovePurpose != MoveKind.Combat && (!IdleGoals || ((state.DirectAmbientMove || state.HoldPatrol) && !DirectNavigation)))
        {
            CancelAmbientTracking(state);
            return;
        }

        Vector3 position = bot.Position;
        var metrics = Metrics(state);
        bool combat = state.MovePurpose == MoveKind.Combat;
        // Cheap early preemption for all local routes, before position/arrival.
        if (!combat)
        {
            var mem = bot.Memory;
            if (mem == null || bot.Medecine == null || bot.ShootData == null)
            {
                DeferLocalRoute(state, now, LocalVeto.Unknown);
                return;
            }

            if (mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f))
            {
                DeferLocalRoute(state, now, LocalVeto.Contact);
                return;
            }

            if (bot.Medecine.Using)
            {
                DeferLocalRoute(state, now, LocalVeto.Medicine);
                return;
            }

            if (bot.ShootData.Shooting)
            {
                DeferLocalRoute(state, now, LocalVeto.Shooting);
                return;
            }
        }

        if (combat && state.NativeCoverMove && (!CoverRecovery || _coverMoveFailed))
        {
            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            _combatInterrupted++;
            _coverInterrupted++;
            return;
        }

        if (!Finite(position))
        {
            _positionUnavailable++;
            EndPoiApproach(state);
            state.TrackingOwnMove = false;
            if (combat)
            {
                _combatInterrupted++;
                if (state.NativeCoverMove)
                    _coverInterrupted++;
            }
            else
            {
                _ambientInterrupted++;
                if (state.DirectAmbientMove)
                    _directInterrupted++;
            }

            state.MovePurpose = MoveKind.None;
            return;
        }

        double remaining = (position - state.RequestedDestination).magnitude;
        if ((position - state.MoveOrigin).sqrMagnitude > 0.75f * 0.75f)
            state.MoveObserved = true;
        var mover = bot.Mover;
        if (!_routeSensorFailed && mover != null)
        {
            try
            {
                var activeRequest = bot.BotRequestController?.CurRequest;
                bool own = !state.HoldPatrol && !state.NativeCoverMove && !state.DirectAmbientMove && SameRequest(activeRequest, state.RequestedDestination);
                // A new native request takes precedence over our direct route,
                // even if its destination looks similar.
                if (!combat && activeRequest != null && !own)
                {
                    DeferLocalRoute(state, now, LocalVeto.Request);
                    return;
                }

                if (own && state.GraphApproach?.Pending == true && activeRequest != null)
                {
                    if (state.ObservedMoveRequest == IntPtr.Zero || activeRequest.Pointer != state.ObservedMoveRequest)
                    { DeferLocalRoute(state, now, LocalVeto.Request); return; }
                }

                if (own && !state.RequestObserved)
                {
                    state.RequestObserved = true;
                    _requestObserved++;
                }

                bool active = mover.HasPathAndNoComplete || mover.IsMoving;
                bool same = PathMatches(mover, state.RequestedDestination);
                if (state.GraphApproach?.Pending == true && active && !same &&
                    (state.RouteMatched || now - state.MoveIssued >= 2))
                { DeferLocalRoute(state, now, LocalVeto.PathReplaced); return; }
                if (active && same)
                {
                    if (!state.RouteMatched)
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }

                    state.RouteMismatchSince = 0;
                    state.PathLostSince = 0;
                    if (state.NativeCoverMove && !state.CoverStarted && state.MoveObserved && remaining <= state.CoverInitialDistance - 0.60)
                    {
                        state.CoverStarted = true;
                        _coverStarted++;
                        if (state.PlannedCoverMove)
                            _planStarted++;
                    }
                }
                else if ((state.NativeCoverMove && (activeRequest != null || (active && !SameCover(bot.Memory?.CurCustomCoverPoint, state.RequestedDestination, state.CoverTargetId)))) || (activeRequest != null && !own && state.RequestObserved) || (active && !same && !own && (state.RouteMatched || now - state.MoveIssued >= (state.DirectAmbientMove ? 2 : 8))))
                {
                    if (state.RouteMismatchSince == 0)
                        state.RouteMismatchSince = now;
                    if (now - state.RouteMismatchSince >= 3)
                    {
                        _nativeOverrides++;
                        metrics.Override++;
                        if (!state.HoldPatrol && !state.NativeCoverMove && !state.DirectAmbientMove)
                            _requestDisplaced++;
                        if (combat)
                        {
                            _combatInterrupted++;
                            if (state.NativeCoverMove)
                                _coverInterrupted++;
                            state.NextDecision = Math.Max(state.NextDecision, now + 12);
                        }
                        else
                        {
                            DeferLocalRoute(state, now, LocalVeto.PathReplaced);
                            return;
                        }

                        state.TrackingOwnMove = false;
                        state.MovePurpose = MoveKind.None;
                        state.QuietSince = 0;
                        state.FollowGoal = false;
                        state.GroupLocal = false;
                        return;
                    }
                }
                else
                {
                    state.RouteMismatchSince = 0;
                    // A vanished or temporarily suspended path is not a new
                    // loot task. Observe its progress/grace period without a write.
                    if (!combat && state.RouteMatched && !active && state.PathLostSince == 0)
                    {
                        state.PathLostSince = now;
                        _pathLostObservations++;
                    }
                }
            }
            catch (Exception ex)
            {
                _routeSensorFailed = true;
                if (state.NativeCoverMove)
                {
                    _coverMoveFailed = true;
                    _coverMoveExceptions++;
                    Warn("[AdvancedAI] Tactical cover route verification disabled: " + ex.GetType().Name);
                }
            }
        }

        if (!combat && state.HoldRoute && !state.HoldChanged && now - state.MoveIssued >= 0.2
            && TryNativeDecision(bot, out var updated) && updated != BotLogicDecision.holdPosition)
        {
            state.HoldChanged = true;
            _holdChanged++;
        }

        bool localEvidence = !state.HoldRoute || state.LocalStarted || state.PathLostSince == 0 || (now - state.PathLostSince <= 1.5 && remaining <= 1.5);
        if (!combat && localEvidence && !state.LocalStarted && !_routeSensorFailed && state.RouteMatched
            && state.RouteMismatchSince == 0 && state.MoveObserved
            && remaining <= (state.MoveOrigin - state.RequestedDestination).magnitude - 0.60)
        {
            state.LocalStarted = true;
            _localStarted++;
            if (state.HoldPatrol)
                _holdPatrolStarts++;
            else if (state.HoldRoute)
                _holdQueueStarted++;
            if (state.DirectAmbientMove)
                _directStarted++;
        }

        // For combat, a request or path status alone is not evidence.
        // Confirm matched route and actual movement toward its target. If the
        // engine completed between polls, immediate path capture still counts.
        bool validArrival = state.NativeCoverMove ? state.RouteMatched && !_routeSensorFailed && state.RouteMismatchSince == 0 && state.MoveObserved && remaining <= state.CoverInitialDistance - 0.60 : localEvidence && state.MoveObserved && state.RouteMatched && !_routeSensorFailed && state.RouteMismatchSince == 0 && remaining <= (state.MoveOrigin - state.RequestedDestination).magnitude - 0.60;
        if (!combat && (now >= state.NextMoveActivityCheck || (remaining <= 1.5 && validArrival)))
        {
            state.NextMoveActivityCheck = now + (LowImpact ? 6 : 3);
            var veto = LocalTaskVeto(bot, state, true);
            if (veto != LocalVeto.None)
            {
                DeferLocalRoute(state, now, veto);
                return;
            }
        }

        if (remaining <= 1.5 && validArrival)
        {
            // Only the explicit verified completion branch sets this generation.
            // Preemption, invalidation and timeout never mark it reached.
            if (!combat && state.GraphApproach?.Pending == true && state.RequestObserved &&
                state.ObservedMoveRequest != IntPtr.Zero)
                state.ReachedMoveGeneration = state.MoveGeneration;
            state.TrackingOwnMove = false;
            Personality(state).Arrived++;
            AC(state).Arrived++;
            state.Adaptation = Math.Max(0, state.Adaptation - 1);
            if (combat)
            {
                if (state.NativeCoverMove)
                {
                    if (!state.CoverStarted)
                    {
                        state.CoverStarted = true;
                        _coverStarted++;
                        if (state.PlannedCoverMove)
                            _planStarted++;
                    }

                    _coverReached++;
                    if (state.PlannedCoverMove)
                        _planArrived++;
                    state.LastCombatCover = state.RequestedDestination;
                    state.LastCombatCoverUntil = now + 45;
                    if (state.OwnCoverMove)
                        _ownCoverArrived++;
                    if (state.ImpostorCoverMove)
                        _impostorArrived++;
                }

                state.FailStreak = 0;
                state.CoverSearchTier = 0;
                _arrivedMoves++;
                metrics.Arrived++;
            }
            else
            {
                if (state.DirectAmbientMove)
                    _directArrived++;
                if (state.CoreOwnMove)
                    _coreArrived++;
                _ambientArrived++;
                RecordPoiApproachArrival(state, now);
                metrics.LocalArrived++;
                state.LocalFailures = 0;
                state.LocalRetryAfter = 0;
                HumanNote(state, HumanEvent.RouteArrived, now);
                if (state.ClusterOwnMove)
                    _clusterArrivals++;
                if (state.HoldPatrol)
                    _holdPatrolArrivals++;
                else if (state.HoldRoute)
                    _holdQueueArrived++;
                if (state.PatrolOwnMove)
                    _patrolArrived++;
                if (state.FollowGoal)
                    _alliedFollowArrived++;
                if (state.GroupLocal)
                    _groupLocalArrived++;
                state.PreferQueueUntil = 0;
                state.AiDirectTrialUntil = 0;
                state.AiRestStreak = 0;
                state.PreviousVisit = state.LastVisit;
                state.HasPreviousVisit = state.HasLastVisit;
                state.LastVisit = state.RequestedDestination;
                state.HasLastVisit = true;
            }

            state.FollowGoal = false;
            state.GroupLocal = false;
            state.MovePurpose = MoveKind.None;
            return;
        }

        if (remaining < state.BestDistance - 0.4)
        {
            state.BestDistance = remaining;
            state.LastProgress = now;
        }

        if ((position - state.ProgressPosition).sqrMagnitude > 0.75f * 0.75f)
        {
            state.ProgressPosition = position;
            if (mover != null && mover.IsMoving && remaining < state.BestDistance + 4)
                state.LastProgress = now;
        }

        // A recovered combat path has a shorter no-progress limit; quiet requests keep their grace period.
        double noProgress = state.NativeCoverMove ? (state.CoverStarted ? 10.0 : 7.0) : state.DirectAmbientMove ? (state.LocalStarted ? 12.0 : 9.0) : state.MoveObserved ? 12.0 : 18.0;
        if (now - state.LastProgress <= noProgress && now <= state.MoveExpires)
            return;
        state.TrackingOwnMove = false;
        RejectDestination(state, state.RequestedDestination, now + 35);
        Adapt(state, now);
        if (combat)
        {
            state.FailStreak = Math.Min(4, state.FailStreak + 1);
            // Only a genuinely expired/stalled tracked route changes the
            // next search tier. Never clear a live native path.
            if (state.NativeCoverMove)
            {
                state.CoverSearchTier = Math.Min(2, state.CoverSearchTier + 1);
                _routeRetry++;
            }

            state.NextDecision = Math.Max(state.NextDecision, now + Math.Min(30, 8 + state.FailStreak * 5));
            _stalledMoves++;
            metrics.Failed++;
            if (state.NativeCoverMove ? !state.CoverStarted : !state.MoveObserved)
                _combatNoObservedStart++;
            else if (now - state.LastProgress > noProgress)
                _combatStopped++;
            else
                _combatExpired++;
        }
        else
        {
            _ambientStalled++;
            EndPoiApproach(state, stalled: true);
            metrics.LocalFailed++;
            HumanNote(state, HumanEvent.RouteFailed, now);
            if (state.DirectAmbientMove)
                _directStalled++;
            if (!state.MoveObserved)
            {
                _localNoObservedStart++;
                if (state.HoldRoute)
                    _holdNoStart++;
            }
            else if (now - state.LastProgress > noProgress)
                _localStopped++;
            else
                _localExpired++;
            BackOffLocal(state, now);
            if (state.DirectAmbientMove && !state.LocalStarted && !_requestSensorFailed)
            {
                // Yield completely, then let the next verified quiet goal
                // use the native scheduler rather than repeating the command.
                state.PreferQueueUntil = now + Math.Max(180, state.LocalRetryAfter - now + 120);
                _channelSwitches++;
                if (AiQueueFirst)
                {
                    _aiDirectFallbacks++;
                    state.AiDirectTrialUntil = 0;
                }
            }

            // A failed accepted queue is not retried immediately. Permit
            // one direct trial only on a later proven idle slot.
            if ((AiQueueFirst || state.HoldRoute) && !state.DirectAmbientMove && !state.MoveObserved && !state.HoldPatrol)
            {
                _aiQueueStalls++;
                if (!state.HoldRoute && DirectNavigation && !_directSensorFailed && !_routeSensorFailed)
                    state.AiDirectTrialUntil = state.LocalRetryAfter + 120;
            }

            RejectDestination(state, state.RequestedDestination, state.LocalRetryAfter + 20);
        }

        state.FollowGoal = false;
        state.GroupLocal = false;
        state.MovePurpose = MoveKind.None;
    }
}
