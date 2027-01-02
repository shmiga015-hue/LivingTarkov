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
// Optional local goal scheduling and native priority safeguards.
public static partial class TacticalIntegration
{

    private static void CancelAmbientTracking(BotState state)
    {
        if (state.MovePurpose != MoveKind.Explore && state.MovePurpose != MoveKind.Observe)
            return;
        if (state.TrackingOwnMove)
        {
            _ambientInterrupted++;
            if (state.DirectAmbientMove)
                _directInterrupted++;
        }

        EndPoiApproach(state);
        state.TrackingOwnMove = false;
        state.MovePurpose = MoveKind.None;
        state.FollowGoal = false;
        state.GroupLocal = false;
    // Do not stop a native mover: only stop tracking our request.
    }

    private static void BackOffLocal(BotState state, double now)
    {
        state.LocalFailures = Math.Min(3, state.LocalFailures + 1);
        // Keep native activities running; only our extra requests are deferred.
        double delay = state.LocalFailures == 1 ? 60 : state.LocalFailures == 2 ? 120 : 240;
        state.LocalRetryAfter = now + delay;
        state.NextGoal = Math.Max(state.NextGoal, state.LocalRetryAfter);
        state.QuietSince = 0;
        _localBackoffs++;
        if (state.LocalFailures == 3)
            _localLongPauses++;
    }

    private static void TryLocalGoal(BotOwner bot, BotState state, double now, GroupState? squad)
    {
        CountGoalGate(GoalGate.Entered);
        var mem = bot.Memory;
        var group = bot.BotsGroup;
        var mover = bot.Mover;
        if (_requestSensorFailed || _routeSensorFailed || mem == null || mover == null || mem.GoalEnemy != null || mem.IsUnderFire || state.TrackingOwnMove)
        {
            CountGoalGate(GoalGate.SafetyUnavailable);
            state.QuietSince = 0;
            return;
        }

        bool inGroup = group != null && group.MembersCount > 1;
        bool nativeMoving = mover.IsMoving;
        if (nativeMoving || mover.HasPathAndNoComplete)
        {
            CountGoalGate(GoalGate.NativeMoving);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(nativeMoving ? QuietProbeKind.NativeMoving : state.DormantPath ? QuietProbeKind.DocumentedDormantPath : QuietProbeKind.NativePathOnly);
            }

            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return;
        }

        if (now < state.NextGoal || now < state.LocalRetryAfter)
        {
            CountGoalGate(GoalGate.LocalCooldown);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(now < state.LocalRetryAfter ? QuietProbeKind.CooldownBackoff : QuietProbeKind.CooldownNextGoal);
                _quietProbe.Add(QuietProbeCounts.CooldownSample(now, state.QuietProbeSampleAt, state.QuietProbeSampled, state.QuietProbeIdle));
            }

            return;
        }

        if (DeferAmbientForExitIntent(state, now))
        {
            // Leave all original game movement and native tasks in charge.
            state.NextGoal = now + (LowImpact ? 15 : 10);
            return;
        }

        // Observe the existing idle eligibility even while another NPC is
        // using the global route-search budget. Native loot/exit lookup has
        // its own throttle; no local route is searched until RouteReady.
        var controller = bot.BotRequestController;
        if (mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || controller == null
            || controller.CurRequest != null || controller.HaveActivatedRequests())
        {
            CountGoalGate(GoalGate.NativeRequestOrMover);
            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            state.NextGoal = now + 8;
            return;
        }

        if (mem.IsHit(10f) || bot.ShootData == null || bot.ShootData.Shooting)
        {
            CountGoalGate(GoalGate.RecentPressure);
            state.QuietSince = 0;
            state.NextGoal = now + 10;
            return;
        }

        Activity current = ReadNativeActivity(bot, state, true);
        if (current != Activity.Idle)
        {
            CountGoalGate(GoalGate.NativeActivity);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(current switch
                {
                    Activity.Loot => QuietProbeKind.BusyLoot,
                    Activity.Patrol => QuietProbeKind.BusyPatrol,
                    Activity.Moving => QuietProbeKind.BusyMoving,
                    Activity.Alert => QuietProbeKind.BusyAlert,
                    Activity.Healing => QuietProbeKind.BusyHealing,
                    Activity.Extract => QuietProbeKind.BusyExtract,
                    _ => QuietProbeKind.BusyOther
                });
            }

            _ambientBusy++;
            switch (current)
            {
                case Activity.Loot:
                    _ambientBusyLoot++;
                    break;
                case Activity.Extract:
                    _ambientBusyExtract++;
                    break;
                case Activity.Healing:
                    _ambientBusyMedicine++;
                    break;
                case Activity.Unknown:
                    _ambientUnknown++;
                    break;
                default:
                    _ambientBusyPatrol++;
                    break;
            }

            state.QuietSince = 0;
            // If already observing a quiet candidate, check around the next
            // regular activity sample, not the full loot cooldown.
            bool observingQuiet = state.ClusterQuietSince > 0 || state.PeaceQuietSince > 0;
            state.NextGoal = now + (observingQuiet ? (LowImpact ? 12 : 8) : current == Activity.Loot || current == Activity.Extract ? (LowImpact ? 25 : 18) : (LowImpact ? 15 : 10));
            return;
        }

        if (HoldRecovery && TryNativeDecision(bot, out var quietState) && quietState == BotLogicDecision.holdPosition)
        {
            double since = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
            var p = bot.PatrollingData;
            if (since <= 0 || now - since < 30 || p == null || p.Status == global::PatrolStatus.pause
                || p.CurPatrolPoint?.TargetPoint?.ActionData != null || mover.IsImpostorWorks || now < state.NextHoldReview)
            {
                CountGoalGate(GoalGate.HoldReview);
                _holdSkipped++;
                state.NextGoal = now + 8;
                return;
            }
        }

        bool requirePeace = HumanGoals || HumanObjectives;
        BotLogicDecision groupDecision = default;
        bool decisionKnown = !requirePeace || TryNativeDecision(bot, out groupDecision);
        if (requirePeace && (!decisionKnown || !PeaceDecision(groupDecision) || groupDecision == BotLogicDecision.followerPatrol))
        {
            // The engine owns formation movement even if our advisory roster selected this bot as leader.
            CountGoalGate(GoalGate.FormationOrUnknownDecision);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(!decisionKnown ? QuietProbeKind.DecisionUnknown : groupDecision == BotLogicDecision.followerPatrol ? QuietProbeKind.DecisionFollower : groupDecision == BotLogicDecision.holdPosition ? QuietProbeKind.DecisionHold : QuietProbeKind.DecisionOther);
            }

            _deferFollower++;
            state.NextGoal = now + (LowImpact ? 20 : 12);
            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return;
        }

        _ambientIdleWindows++;
        var traits = TraitsFor(state);
        double proof = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        if (state.QuietSince == 0)
            state.QuietSince = proof > 0 ? proof : now;
        else if (proof > state.QuietSince)
            state.QuietSince = proof;
        if (now - state.QuietSince < traits.IdleDelay * ActivityPaceFactor)
        {
            CountGoalGate(GoalGate.QuietDwell);
            _ambientDwell++;
            state.NextGoal = now + (LowImpact ? 6 : 4);
            return;
        }

        if (inGroup)
        {
            if (squad == null || !squad.RosterValid || squad.Leader == null || (squad.LocalMoverId >= 0
                && States.TryGetValue(squad.LocalMoverId, out var previous) && previous.TrackingOwnMove
                && now - previous.LastSeen < 20) || now < squad.NextLocalMove)
            {
                CountGoalGate(GoalGate.GroupWait);
                _ambientGroupWait++;
                state.NextGoal = now + 8;
                return;
            }

            var leader = squad.Leader;
            if (leader == null || leader.IsDead || leader.BotState != EBotState.Active || leader.Memory == null
                || leader.Memory.GoalEnemy != null || leader.Memory.IsUnderFire || leader.Mover == null || leader.Mover.IsMoving
                || leader.Mover.HasPathAndNoComplete || leader.BotRequestController == null
                || leader.BotRequestController.CurRequest != null || leader.BotRequestController.HaveActivatedRequests()
                || group?.CurrentEnemies == null || group.CurrentEnemies.ActiveEnemies > 0)
            {
                CountGoalGate(GoalGate.GroupBusy);
                _groupLocalBlocked++;
                _groupLocalLeaderBusy++;
                state.NextGoal = now + 15;
                state.QuietSince = 0;
                return;
            }

            // Only our optional quiet activity is deferred. Do not pause,
            // stop or replace a native move, request or group decision.
            if (DeferTeamOptionalGoal(state, squad, now))
            {
                state.NextGoal = now + (LowImpact ? 15 : 10);
                CountGoalGate(GoalGate.GroupWait);
                return;
            }

            if (squad.LocalMoverId == bot.Id && now < squad.NextLocalMove + 6)
            {
                CountGoalGate(GoalGate.GroupRotation);
                _groupLocalRotation++;
                state.NextGoal = now + 6;
                return;
            }
        }

        state.NextGoal = now + traits.RestDelay * ActivityPaceFactor;
        ObserveHealth(bot, state, now);
        if (AiTryObjective(bot, state, now, inGroup))
        {
            CountGoalGate(GoalGate.ObjectiveInvoked);
            return;
        }

        if (!HumanGoals)
        {
            CountGoalGate(GoalGate.GoalsDisabled);
            return;
        }

        if (state.AiPendingObjective != NativeObjective.None && AiNativeObjectives && now < state.AiObjectiveUntil)
        {
            CountGoalGate(GoalGate.ObjectivePending);
            state.NextGoal = now + 12;
            return;
        }

        if (!GoalSchedule.RouteReady(now, _nextAmbientGoal, _nextCoverQuery, _lastCombatCover, LowImpact))
        {
            CountGoalGate(GoalGate.RouteBudget);
            state.NextGoal = now + GoalSchedule.RouteRetryDelay(LowImpact);
            return;
        }

        int restChance = AiPersona ? Policy(state).RestChance : state.Character switch
        {
            0 => 60,
            1 => 25,
            2 => 12,
            _ => 10
        };
        restChance = Math.Min(90, restChance + state.Adaptation * 15 + (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.RestBias : 0) + (HumanMemory && state.Human.RecentRouteFailure(now) ? 10 : 0));
        if (!state.HealthKnown || state.Wounded)
        {
            _ambientInjuryRest++;
            _ambientRest++;
            Personality(state).Rest++;
            AC(state).Rest++;
            if (AiPersona)
            {
                _aiRestHealth++;
                state.NextGoal = now + Math.Max(12, traits.RestDelay * 0.65);
            }

            state.QuietSince = 0;
            return;
        }

        if (AiPersona && state.AiRestStreak >= 2)
        {
            restChance = Math.Max(8, restChance - 25);
            _aiRestVariety++;
        }

        if (Roll(state, 100) < restChance)
        {
            if (AiPersona)
                state.AiRestStreak = Math.Min(3, state.AiRestStreak + 1);
            _ambientPersonalityRest++;
            _ambientRest++;
            Personality(state).Rest++;
            AC(state).Rest++;
            state.QuietSince = 0;
            return;
        }

        _nextAmbientGoal = now + (LowImpact ? 15 : AmbientGlobalInterval);
        _nextCoverQuery = now + (LowImpact ? 4 : CoverQueryInterval);
        state.QuietSince = 0;
        int exploreChance = AiPersona ? Policy(state).ExploreChance : state.Character switch
        {
            0 => 20,
            1 => 42,
            2 => 70,
            _ => 82
        };
        exploreChance = Math.Clamp(exploreChance - state.Adaptation * 15 - (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.ExplorePenalty : 0), 8, 95);
        var purpose = Roll(state, 100) < exploreChance ? MoveKind.Explore : MoveKind.Observe;
        float preferred = purpose == MoveKind.Explore ? traits.PreferredStep : Math.Min(6f, traits.PreferredStep);
        if (state.LocalFailures > 0 || state.Adaptation > 0)
            preferred = Math.Min(6f, preferred);
        Vector3? friendlyTarget = null, groupAnchor = null;
        if (inGroup && squad?.Leader != null)
        {
            if (squad.Leader.IsDead || !Finite(squad.Leader.Position))
                return;
            groupAnchor = squad.Leader.Position;
            if ((bot.Position - groupAnchor.Value).sqrMagnitude > 10f * 10f)
                friendlyTarget = groupAnchor;
            else
                preferred = Math.Min(preferred, 6f);
        }

        if (!inGroup && state.AlliedGroupId >= 0 && squad?.Leader != null)
        {
            try
            {
                bool allied = MutualAlly(bot, squad, now);
                if (!allied)
                    LeaveAssociation(state);
                else if (squad.Leader.Memory == null || squad.Leader.Memory.GoalEnemy != null || squad.Leader.Memory.IsUnderFire)
                {
                    LeaveAssociation(state);
                    return;
                }
                else
                {
                    groupAnchor = squad.Leader.Position;
                    if ((bot.Position - groupAnchor.Value).sqrMagnitude > 8f * 8f)
                        friendlyTarget = groupAnchor;
                    else
                        preferred = Math.Min(preferred, 6f);
                }
            }
            catch
            {
                _groupSensorFailed = true;
                LeaveAssociation(state);
            }
        }

        _ambientAttempts++;
        Metrics(state).Local++;
        if (friendlyTarget.HasValue)
        {
            Personality(state).Regroup++;
            AC(state).Regroup++;
        }
        else if (purpose == MoveKind.Explore)
        {
            Personality(state).Explore++;
            AC(state).Explore++;
        }
        else
        {
            Personality(state).Observe++;
            AC(state).Observe++;
        }

        int missingBefore = _ambientNoDestination;
        int busyBefore = _requestBusy + _requestTimeBlocked + _requestUnavailable;
        if (TryLocalDestination(bot, mover, state, now, purpose, preferred, friendlyTarget, groupAnchor))
        {
            _ambientAccepted++;
            state.AiRestStreak = 0;
            state.FollowGoal = !inGroup && friendlyTarget.HasValue;
            state.GroupLocal = inGroup;
            if (state.FollowGoal)
                _alliedFollowGoals++;
            if (inGroup && squad != null)
            {
                _groupLocal++;
                if (bot.Id == squad.LeaderId)
                    _groupLocalLeader++;
                else
                    _groupLocalMember++;
                squad.LocalMoverId = bot.Id;
                squad.NextLocalMove = now + 45;
            }

            if (purpose == MoveKind.Explore)
                _ambientExplore++;
            else
                _ambientObserve++;
            FirstAction("Native local goal accepted (arrival not yet verified)");
        }
        else
        {
            if (!inGroup && !friendlyTarget.HasValue && _ambientNoDestination != missingBefore && HoldRecovery
                && StableHold(state, now) && TryNativeDecision(bot, out var held) && held == BotLogicDecision.holdPosition
                && bot.PatrollingData != null && bot.PatrollingData.Status == global::PatrolStatus.go
                && bot.PatrollingData.CurPatrolPoint?.TargetPoint?.ActionData == null && !mover.IsImpostorWorks)
            {
                _holdNoTarget++;
                ReconsiderHold(bot, state, now);
            }

            if (_requestBusy + _requestTimeBlocked + _requestUnavailable != busyBefore || _requestSensorFailed)
                state.NextGoal = now + 25;
            else
            {
                Metrics(state).LocalFailed++;
                Adapt(state, now);
                HumanNote(state, HumanEvent.RouteFailed, now);
                BackOffLocal(state, now);
            }
        }
    }
}
