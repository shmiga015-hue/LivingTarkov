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
// Existing game-native route requests and tracking setup.
public static partial class TacticalIntegration
{

    private static void InsertCandidate(ref int size, CustomNavigationPoint point, Vector3 position, float score)
    {
        int i = Math.Min(size, CoverShortlistSize - 1);
        if (size == CoverShortlistSize && score <= CoverShortlist[i].Score)
            return;
        if (size < CoverShortlistSize)
            size++;
        while (i > 0 && score > CoverShortlist[i - 1].Score)
        {
            CoverShortlist[i] = CoverShortlist[i - 1];
            i--;
        }

        CoverShortlist[i] = new(point, position, score);
    }

    private static void RejectDestination(BotState state, Vector3 position, double until)
    {
        if ((position - state.RejectedDestination).sqrMagnitude >= 0.25f || state.RejectedUntil == 0)
        {
            state.PreviousRejectedDestination = state.RejectedDestination;
            state.PreviousRejectedUntil = state.RejectedUntil;
        }

        state.RejectedDestination = position;
        state.RejectedUntil = until;
    }

    private static bool RecentlyRejected(BotState state, Vector3 position, double now) => (now < state.RejectedUntil && (position - state.RejectedDestination).sqrMagnitude < 4f) || (now < state.PreviousRejectedUntil && (position - state.PreviousRejectedDestination).sqrMagnitude < 4f);
    private static bool StartMove(BotOwner bot, BotMover mover, Vector3 origin, Vector3 destination, BotState state, double now, MoveKind kind, bool requireDirect = false, bool resumePatrol = false, bool poiJourney = false, bool graphApproach = false)
    {
        if (kind == MoveKind.Combat || _requestSensorFailed || _routeSensorFailed || !Finite(origin) || !Finite(destination)
            || (origin - destination).sqrMagnitude < 2.25f)
            return false;
        var controller = bot.BotRequestController;
        if (controller == null)
        {
            _requestUnavailable++;
            return false;
        }

        if (mover.IsMoving || controller.CurRequest != null || mover.HasPathAndNoComplete)
        {
            _nativeBusyMoves++;
            _requestBusy++;
            return false;
        }

        if (ReadNativeActivity(bot, state) != Activity.Idle || bot.Memory == null || bot.Memory.GoalEnemy != null
            || bot.Memory.IsUnderFire || bot.Memory.IsHit(10f) || mover.CurrentState != global::EBotMoverState.Default
            || mover.Blocked || mover.Pause || bot.ShootData == null || bot.ShootData.Shooting)
        {
            _requestBusy++;
            return false;
        }

        // Prune stale entries for this NPC (at most four); one watch per live move.
        for (int i = LocalWatches.Count - 1; i >= 0; i--)
            if (!LocalWatches[i].State.TrackingOwnMove || ReferenceEquals(LocalWatches[i].State, state))
                LocalWatches.RemoveAt(i);
        if (LocalWatches.Count >= MaxLocalWatches)
        {
            _directDeferred++;
            _requestBusy++;
            return false;
        }

        // The arbiter cannot safely own a route with an unknown decision.
        if (!TryNativeDecision(bot, out var finalDecision) || !QuietDecision(finalDecision))
        {
            _requestBusy++;
            return false;
        }

        if (HumanGoals && ((!PeaceDecision(finalDecision) && !(poiJourney && finalDecision == BotLogicDecision.holdPosition)) || finalDecision == BotLogicDecision.followerPatrol))
        {
            _deferFollower++;
            _requestBusy++;
            return false;
        }

        bool hold = (HoldRecovery || poiJourney) && finalDecision == BotLogicDecision.holdPosition;
        if (resumePatrol && !hold)
        {
            _requestBusy++;
            return false;
        }

        if (hold)
        {
            _holdEligible++;
            try
            {
                if (bot.PatrollingData?.CurPatrolPoint?.ActionData != null)
                {
                    _holdSkipped++;
                    _requestBusy++;
                    return false;
                }
            }
            catch (Exception ex)
            {
                HoldFault(ex);
                _requestBusy++;
                return false;
            }

            var patrolData = bot.PatrollingData;
            if (!StableHold(state, now) || patrolData == null || patrolData.Status == global::PatrolStatus.pause
                || patrolData.CurPatrolPoint?.TargetPoint?.ActionData != null || mover.IsImpostorWorks
                || controller.HaveActivatedRequests() || bot.Medecine == null || bot.Medecine.Using || now < state.NextHoldReview)
            {
                _holdSkipped++;
                _requestBusy++;
                return false;
            }
        }

        bool fromCluster = state.ClusterEligible;
        int clusterId = state.ClusterId;
        bool clusterCompleted = state.ClusterCompletedSnapshot;
        // Capture task identity before issuing anything. A new individual
        // point, cluster, extraction or request must still preempt our route.
        var loot = bot.PatrollingData?.LootData;
        if (loot == null)
        {
            _requestUnavailable++;
            return false;
        }

        var issuedCluster = loot.TargetLootCluster;
        int issuedClusterId = issuedCluster == null ? -1 : issuedCluster.ClusterId;
        bool issuedClusterCompleted = issuedCluster != null && issuedCluster.Looted;
        bool issuedClusterFlag = loot.ClusterLootingNow();
        double issuedClusterBegin = loot.BeginLootClusterTime;
        if (!double.IsFinite(issuedClusterBegin))
        {
            _requestBusy++;
            return false;
        }

        void Snapshot()
        {
            state.IssuedClusterId = issuedClusterId;
            state.IssuedClusterCompleted = issuedClusterCompleted;
            state.IssuedClusterFlag = issuedClusterFlag;
            state.IssuedClusterBegin = issuedClusterBegin;
        }

        if (resumePatrol)
        {
            // Resume only the native waypoint already owned by this patrol. Never replace its target.
            MiRoute? trace = null;
            long startedPatrol = Stopwatch.GetTimestamp();
            try
            {
                var patrol = bot.PatrollingData;
                var point = patrol?.CurPatrolPoint;
                var control = patrol?.PatrolPathControl;
                if (!DirectNavigation || point == null || control == null || patrol == null || !patrol.IsActivated
                    || patrol.Status != global::PatrolStatus.go || point.ActionData != null || point.TargetPoint == null
                    || point.TargetPoint.ActionData != null || !Finite(point.Position)
                    || (point.Position - destination).sqrMagnitude > 0.01f || !TryNativeDecision(bot, out var last)
                    || last != BotLogicDecision.holdPosition)
                {
                    _holdSkipped++;
                    _requestBusy++;
                    return false;
                }

                state.NextHoldPatrol = now + 120;
                trace = MiBegin(bot, mover, state, origin, destination, now, 3);
                _holdPatrolCalls++;
                var result = control.GoToPoint(point);
                bool complete = result == UnityEngine.AI.NavMeshPathStatus.PathComplete;
                MiResult(trace, mover, complete ? 1 : result == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (!complete)
                {
                    RejectDestination(state, destination, now + 90);
                    return false;
                }

                _holdPatrolPaths++;
                BeginMoveTracking(state, origin, destination, now, kind);
                state.HoldRoute = state.HoldPatrol = true;
                state.ClusterOwnMove = fromCluster;
                Snapshot();
                state.ClusterMoveId = clusterId;
                state.ClusterMoveCompleted = clusterCompleted;
                if (fromCluster)
                    _clusterRequests++;
                state.AiDirectTrialUntil = 0;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
                LocalWatches.Add((bot, state));
                try
                {
                    if (PathMatches(mover, destination))
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }
                }
                catch (Exception ex)
                {
                    HoldFault(ex);
                }

                ReconsiderHold(bot, state, now);
                return true;
            }
            catch (Exception ex)
            {
                HoldFault(ex);
                _requestBusy++;
                return false;
            }
            finally
            {
                MiResult(trace, mover, 5);
                _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(startedPatrol).TotalMilliseconds);
            }
        }

        if (!AiQueueFirst || hold)
            state.AiDirectTrialUntil = 0;
        bool directTrial = AiQueueFirst && DirectNavigation && now < state.AiDirectTrialUntil && !_directSensorFailed && !_routeSensorFailed && now >= state.PreferQueueUntil && (fromCluster || state.PeaceQuietSince > 0);
        bool preferQueue = now < state.PreferQueueUntil || (AiQueueFirst && !directTrial) || hold;
        // Direct movement is allowed only after the same stable quiet proof,
        // known decision, and all native activity vetoes. Otherwise keep the
        // legacy queued route. Never issue both methods in one scheduling slot.
        if (DirectNavigation && !preferQueue && !_directSensorFailed && !_routeSensorFailed && (fromCluster
            || state.PeaceQuietSince > 0) && TryNativeDecision(bot, out var quietDecision) && QuietDecision(quietDecision))
        {
            if (controller.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete
                || controller.CurRequest != null || bot.Medecine == null || bot.Medecine.Using || mover.Pause || mover.Blocked
                || mover.CurrentState != global::EBotMoverState.Default)
            {
                _requestBusy++;
                return false;
            }

            long directStart = Stopwatch.GetTimestamp();
            MiRoute? directTrace = null;
            try
            {
                _directCalls++;
                if (directTrial)
                {
                    _aiDirectTrials++;
                    state.AiDirectTrialUntil = 0;
                }

                // Positional overload from the supplied Assembly-CSharp.
                // mustHaveWay=true, onlyShortTrie=true, force=false.
                directTrace = MiBegin(bot, mover, state, origin, destination, now, 0);
                var status = mover.GoToPoint(destination, true, 0.8f, true, true, true, false);
                MiResult(directTrace, mover, status == UnityEngine.AI.NavMeshPathStatus.PathComplete ? 1 : status == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (status != UnityEngine.AI.NavMeshPathStatus.PathComplete)
                {
                    if (status == UnityEngine.AI.NavMeshPathStatus.PathPartial)
                        _directPartial++;
                    else
                        _directInvalid++;
                    RejectDestination(state, destination, now + 90);
                    return false;
                }

                _directAccepted++;
                BeginMoveTracking(state, origin, destination, now, kind);
                state.DirectAmbientMove = true;
                state.ClusterOwnMove = fromCluster;
                Snapshot();
                state.ClusterMoveId = clusterId;
                state.ClusterMoveCompleted = clusterCompleted;
                if (fromCluster)
                    _clusterRequests++;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
                // Add watcher before any optional route inspection so accepted
                // commands cannot disappear after a sensor exception.
                LocalWatches.Add((bot, state));
                try
                {
                    if (PathMatches(mover, destination))
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }
                }
                catch
                {
                    _routeSensorFailed = true;
                }

                return true;
            }
            catch (Exception ex)
            {
                _directFaults++;
                _directSensorFailed = true;
                Warn("[AdvancedAI] Direct local navigation disabled for this raid: " + ex.GetType().Name);
                return false;
            }
            finally
            {
                MiResult(directTrace, mover, 5);
                _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(directStart).TotalMilliseconds);
            }
        }

        if (requireDirect && !hold)
        {
            _directDeferred++;
            _requestBusy++;
            return false;
        }

        if (preferQueue)
            _queuePreferred++;
        // Native request scheduling: no force, cancellation or manual request writes.
        long started = Stopwatch.GetTimestamp();
        bool accepted;
        IntPtr immediateRequestIdentity = IntPtr.Zero;
        MiRoute? queueTrace = null;
        try
        {
            if (mover.IsMoving || mover.HasPathAndNoComplete || controller.CurRequest != null
                || controller.HaveActivatedRequests() || !controller.CanActivateRequest())
            {
                _requestBusy++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                }

                return false;
            }

            if (!controller.IsAvailableByTime(BotRequestType.goToPoint))
            {
                _requestTimeBlocked++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                }

                return false;
            }

            _requestNoop ??= DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(RequestNoop);
            if (_requestNoop == null)
            {
                _requestSensorFailed = true;
                return false;
            }

            if (AiQueueFirst || hold)
                _aiQueueCalls++;
            if (hold)
                _holdQueueCalls++;
            queueTrace = MiBegin(bot, mover, state, origin, destination, now, 1);
            _requestCalls++;
            accepted = controller.TryActivateGoToPointRequest(destination, _requestNoop, _requestNoop);
            // The preflight proved no existing request. Capture the immediately
            // available exact target reference in this same native call window.
            // If queued asynchronously, later similarity is never identity.
            if (accepted && graphApproach)
            {
                var immediate = controller.CurRequest;
                var go = immediate?.TryCast<GoToPointRequest>();
                if (go != null && immediate!.BotRequestType == BotRequestType.goToPoint &&
                    GraphApproachPolicy.CanBindImmediate(true, true, immediate.Pointer != IntPtr.Zero,
                        (go.Position - destination).sqrMagnitude))
                    immediateRequestIdentity = immediate.Pointer;
            }
            MiResult(queueTrace, mover, accepted ? 1 : 4);
            if (!accepted)
            {
                _requestRefused++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                    _requestBusy++;
                }

                return false;
            }
        }
        catch (Exception ex)
        {
            _requestExceptions++;
            _requestSensorFailed = true;
            Warn("[AdvancedAI] Native destination requests disabled for this raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            MiResult(queueTrace, mover, 5);
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        _requestQueued++;
        BeginMoveTracking(state, origin, destination, now, kind);
        state.ObservedMoveRequest = immediateRequestIdentity;
        state.HoldRoute = hold;
        Snapshot();
        state.PreferQueueUntil = 0;
        state.ClusterOwnMove = fromCluster;
        state.ClusterMoveId = clusterId;
        state.ClusterMoveCompleted = clusterCompleted;
        if (fromCluster)
            _clusterRequests++;
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        LocalWatches.Add((bot, state));
        if (hold)
            ReconsiderHold(bot, state, now);
        // Capture immediate activation when visible; never infer arrival from the result.
        try
        {
            if (SameRequest(controller.CurRequest, destination))
            {
                state.RequestObserved = true;
                _requestObserved++;
            }

            if (PathMatches(mover, destination))
            {
                state.RouteMatched = true;
                _nativeRouteConfirmed++;
            }
        }
        catch
        {
            _routeSensorFailed = true;
        }

        return true;
    }

    private static void BeginMoveTracking(BotState state, Vector3 origin, Vector3 destination, double now, MoveKind kind)
    {
        EndPoiApproach(state);
        ClearDormantPath(state);
        state.HoldRoute = state.HoldPatrol = state.HoldChanged = false;
        state.TrackingOwnMove = true;
        state.MoveGeneration++;
        state.ReachedMoveGeneration = 0;
        state.ObservedMoveRequest = IntPtr.Zero;
        state.RequestObserved = false;
        state.NativeCoverMove = false;
        state.CoverStarted = false;
        state.DirectAmbientMove = state.LocalStarted = state.CoreOwnMove = false;
        state.OwnCoverMove = state.ImpostorCoverMove = state.ClusterOwnMove = state.PlannedCoverMove = state.PatrolOwnMove = false;
        state.FollowGoal = false;
        state.GroupLocal = false;
        state.MovePurpose = kind;
        state.RequestedDestination = destination;
        state.ProgressPosition = origin;
        state.LastProgress = now;
        state.MoveExpires = now + (kind == MoveKind.Combat ? 30 : 45);
        state.MoveOrigin = origin;
        state.BestDistance = (destination - origin).magnitude;
        state.RouteStamp = 0;
        state.RouteMatched = false;
        state.RouteMismatchSince = 0;
        state.MoveIssued = now;
        state.MoveObserved = false;
        state.NextMoveActivityCheck = now + 2;
        state.PathLostSince = 0;
    }
}
