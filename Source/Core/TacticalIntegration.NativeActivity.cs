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
// Read and classify the native in-game activity state.
public static partial class TacticalIntegration
{

    private static Activity ReadNativeActivity(BotOwner bot, BotState? state = null, bool countCached = false, bool sample = false)
    {
        double previousQuiet = state?.QuietFallbackSince ?? 0;
        double previousSample = state?.QuietFallbackLast ?? 0;
        if (state != null)
        {
            state.QuietFallbackSince = 0;
            state.QuietFallbackLast = 0;
            state.ClusterEligible = false;
        }

        // Every early return invalidates the quiet-cluster proof, except the
        // explicitly verified stationary cluster branch. Real tasks always win.
        Activity Other(Activity activity)
        {
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return activity;
        }

        var mem = bot.Memory;
        var mover = bot.Mover;
        if (mem == null || mover == null)
            return Other(Activity.Unknown);
        if (mem.GoalEnemy != null || mem.IsUnderFire)
            return Other(Activity.Alert);
        var medicine = bot.Medecine;
        if (medicine == null)
            return Other(Activity.Unknown);
        if (medicine.Using)
            return Other(Activity.Healing);
        var patrol = bot.PatrollingData;
        if (patrol == null || patrol.LootData == null || patrol.ExfiltrationData == null)
            return Other(Activity.Unknown);
        var loot = patrol.LootData;
        bool known = TryNativeDecision(bot, out var decision);
        if (!known && sample)
            _unknownDecision++;
        bool quiet = known && QuietDecision(decision);
        if (known)
        {
            if (decision == BotLogicDecision.goToLootPointNode || decision == BotLogicDecision.deadBody
                || decision == BotLogicDecision.botTakeItem || decision == BotLogicDecision.botDropItem)
            {
                if (sample)
                    _realLootDecision++;
                return Other(Activity.Loot);
            }

            if (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap)
                return Other(Activity.Extract);
            if (decision == BotLogicDecision.heal || decision == BotLogicDecision.healStimulators
                || decision == BotLogicDecision.healAnotherTarget || decision == BotLogicDecision.eatDrink
                || decision == BotLogicDecision.repairMalfunction)
                return Other(Activity.Healing);
        }

        if (loot.IsAtLootPoint)
        {
            if (sample)
                _realLootPoint++;
            return Other(Activity.Loot);
        }

        bool clusterFlag;
        try
        {
            if (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse)
            {
                if (sample)
                    _realDeadBody++;
                return Other(Activity.Loot);
            }

            clusterFlag = loot.ClusterLootingNow();
        }
        catch
        {
            return Other(Activity.Unknown);
        }

        if (clusterFlag && sample)
            _clusterFlagSamples++;
        var point = loot.CachedLootPoint;
        var cluster = loot.TargetLootCluster;
        bool cached = point != null || (cluster != null && !cluster.Looted);
        if (patrol.ExfiltrationData.CachedExfiltrationPoint != null)
            return Other(Activity.Extract);
        var requests = bot.BotRequestController;
        // A cluster reservation is distinct from an active loot node. Even
        // without the cluster flag, a cached cluster can outlive a native task.
        // Never reinterpret a cached individual point as empty.
        if (clusterFlag || cluster != null)
        {
            ClearPeaceQuiet(state);
            if (sample)
            {
                _reservationSamples++;
                if (!clusterFlag)
                    _reservationNoFlag++;
            }

            // A native completed cluster is a stronger signal than a long
            // lived reservation flag; it is not permission to stop a task.
            bool completed = cluster != null && cluster.Looted && point == null;
            bool patrolQuiet = patrol.IsActivated && (patrol.Status == global::PatrolStatus.stay || patrol.Status == global::PatrolStatus.pause);
            // An explicit peaceful brain decision can establish a quiet
            // reservation even when the patrol flag is inactive or still says
            // go. Require longer stable evidence if the cluster is unfinished.
            // A hold outside stopped patrol requires extended stable proof.
            bool knownPeace = known && PeaceDecision(decision);
            // Some peaceful hold nodes keep patrol status "go" even when
            // there is no individual loot point or active route. Require
            // stricter evidence than ordinary quiet patrol and exclude script anchors.
            bool extendedHold = known && decision == BotLogicDecision.holdPosition && !patrolQuiet;
            bool scripted = known && decision == BotLogicDecision.holdPosition && patrol.CurPatrolPoint?.TargetPoint?.ActionData != null;
            bool patrolEligible = quiet && !scripted && (patrolQuiet || knownPeace || extendedHold);
            if (sample && scripted)
                _scriptedReservations++;
            if (sample && completed)
                _completedLootSamples++;
            // A cluster flag is often long lived. Never discard an actual loot
            // node, active point, extraction, healing, movement or queued request.
            // Own movement is classified separately from passive reservations.
            if (state != null && state.TrackingOwnMove && state.MovePurpose != MoveKind.Combat && LocalTaskVeto(bot, state, false) == LocalVeto.None)
                return Other(Activity.Moving);
            // Prioritize one blocking reason per periodic sample. This avoids
            // guessing from an aggregate cluster flag which guard is dominant.
            bool candidate = false;
            if (state == null || !quiet)
            {
                if (sample)
                    _reservationDecision++;
            }
            else if (point != null)
            {
                if (sample)
                    _reservationPoint++;
            }
            else if (requests == null || requests.CurRequest != null || requests.HaveActivatedRequests())
            {
                if (sample)
                    _reservationRequest++;
            }
            else if (state.TrackingOwnMove || mover.IsMoving || mover.HasPathAndNoComplete)
            {
                if (sample)
                    _reservationMoving++;
            }
            else if (mover.Blocked || mover.Pause || mover.CurrentState != global::EBotMoverState.Default)
            {
                if (sample)
                    _reservationMover++;
            }
            else if (!patrolEligible)
            {
                if (sample)
                    _reservationPatrol++;
            }
            else if (bot.ShootData == null || bot.ShootData.Shooting || mem.IsHit(10f))
            {
                if (sample)
                    _reservationShooting++;
            }
            else
                candidate = true;
            if (candidate && state != null)
            {
                double now = Now, stamp = mover.LastPathSetTime, begin = loot.BeginLootClusterTime;
                var position = bot.Position;
                int id = cluster == null ? -1 : cluster.ClusterId;
                if (Finite(position) && double.IsFinite(stamp) && double.IsFinite(begin))
                {
                    if (state.ClusterQuietSince == 0 || now - state.ClusterQuietLast > (LowImpact ? 25 : 18)
                        || state.ClusterId != id || (state.ClusterQuietDecision != decision
                        && !(PeaceDecision(state.ClusterQuietDecision) && knownPeace))
                        || state.ClusterCompletedSnapshot != completed || Math.Abs(stamp - state.ClusterQuietStamp) > 0.001
                        || Math.Abs(begin - state.ClusterBegin) > 0.001
                        || (position - state.ClusterQuietPosition).sqrMagnitude > 0.25f)
                    {
                        state.ClusterQuietSince = now;
                        state.ClusterQuietPosition = position;
                        state.ClusterQuietStamp = stamp;
                        state.ClusterBegin = begin;
                        state.ClusterId = id;
                        state.ClusterQuietDecision = decision;
                        state.ClusterCompletedSnapshot = completed;
                    }

                    state.ClusterQuietLast = now;
                    if (sample)
                        _clusterQuietSamples++;
                    // Do not label an unevidenced hold as idle. Only a
                    // stable hold without an active point or scripted anchor qualifies.
                    double minimum = extendedHold ? 30 : (completed ? 12 : ClusterQuietSeconds);
                    if (now - state.ClusterQuietSince >= minimum)
                    {
                        state.ClusterEligible = true;
                        if (sample)
                        {
                            _clusterEligibleSamples++;
                            _reservationReady++;
                            if (completed)
                                _completedLootEligible++;
                            if (extendedHold)
                                _holdReservations++;
                        }

                        return Activity.Idle;
                    }

                    if (sample)
                    {
                        _passiveReservations++;
                        _reservationStabilizing++;
                    }

                    return Activity.Patrol; // pending proof, not proven active looting
                }
            }

            if (sample)
                _realLootCluster++;
            return Other(Activity.Loot);
        }

        ClearClusterQuiet(state);
        if (requests != null && requests.CurRequest != null)
        {
            if (state != null && state.TrackingOwnMove && SameRequest(requests.CurRequest, state.RequestedDestination))
            {
                ClearPeaceQuiet(state);
                return Activity.Moving;
            }

            ClearPeaceQuiet(state);
            return Activity.Patrol;
        }

        if (mover.IsMoving)
        {
            if (state != null)
                ClearDormantPath(state);
            ClearPeaceQuiet(state);
            return Activity.Moving;
        }

        bool stoppedPatrol = patrol.IsActivated && (patrol.Status == global::PatrolStatus.stay || patrol.Status == global::PatrolStatus.pause);
        if (mover.HasPathAndNoComplete)
        {
            ClearPeaceQuiet(state);
            if (state == null || state.TrackingOwnMove || !quiet || !stoppedPatrol)
            {
                if (state != null)
                    ClearDormantPath(state);
                return Activity.Moving;
            }

            if (!ObserveDormantPath(bot, mover, state, Now))
                return Activity.Moving;
        }
        else if (state != null)
            ClearDormantPath(state);
        // Never take a new local goal while an actual loot point or unfinished
        // cluster is cached outside the verified cluster-reservation branch.
        if (cached)
        {
            if (sample)
                _cachedLootUncertain++;
            ClearPeaceQuiet(state);
            return Activity.Loot;
        }

        if (state != null && known && (PeaceDecision(decision) || (decision == BotLogicDecision.holdPosition
            && patrol.CurPatrolPoint?.TargetPoint?.ActionData == null)) && !mover.HasPathAndNoComplete && !mover.Pause
            && !mover.Blocked && mover.CurrentState == global::EBotMoverState.Default && requests != null
            && requests.CurRequest == null && !requests.HaveActivatedRequests() && bot.ShootData != null
            && !bot.ShootData.Shooting && !state.TrackingOwnMove)
            return ObservePeaceQuiet(bot, mover, state, decision, Now, sample, !patrol.IsActivated) ? Activity.Idle : Activity.Patrol;
        ClearPeaceQuiet(state);
        if (!quiet)
        {
            if (known || _decisionSensorFailed || state == null || !patrol.IsActivated
                || patrol.Status != global::PatrolStatus.stay || cached || mover.HasPathAndNoComplete || requests == null
                || requests.CurRequest != null || requests.HaveActivatedRequests())
                return known ? Activity.Patrol : Activity.Unknown;
            double stamp = Now;
            state.QuietFallbackSince = previousQuiet > 0 && stamp - previousSample <= 25 ? previousQuiet : stamp;
            state.QuietFallbackLast = stamp;
            if (stamp - state.QuietFallbackSince < 20)
                return Activity.Unknown;
            if (sample)
                _stableQuietWithoutDecision++;
            return Activity.Idle;
        }

        if (!stoppedPatrol || (known && decision == BotLogicDecision.holdPosition && patrol.CurPatrolPoint?.TargetPoint?.ActionData != null))
            return Activity.Patrol;
        if (countCached && cached)
            _cachedLootIdle++;
        if (sample)
            _quietPatrol++;
        return Activity.Idle;
    }
}
