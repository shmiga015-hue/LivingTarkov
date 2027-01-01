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
// Optional supplementary native objective bookkeeping and idle-state observation.
public static partial class TacticalIntegration
{

    // Only public APIs from the supplied Assembly-CSharp.dll are used.
    // These are native TARGET SEARCH calls, not forced pickup or extraction.
    // Native extraction eligibility stays with WannaLeave(); never change
    // timers, inventory, cache fields or the NPC's position here.
    // Baseline native suggestions are retained; 2.5 POI preferences are opt-in.
    private static bool AiTryObjective(BotOwner bot, BotState state, double now, bool inGroup, bool exitOnly = false)
    {
        if (state.AiPendingObjective != NativeObjective.None && (!AiNativeObjectives || now >= state.AiObjectiveUntil))
        {
            state.AiPendingObjective = NativeObjective.None;
            _aiObjectiveExpired++;
        }

        if (!AiNativeObjectives || _aiObjectiveFailed || _healthSensorFailed || inGroup || state.AlliedGroupId >= 0
            || now < _aiNextObjective || now < state.AiNextObjective || state.AiPendingObjective != NativeObjective.None)
        {
            CountGoalGate(GoalGate.ObjectivePrecheck);
            return false;
        }

        long started = Stopwatch.GetTimestamp();
        bool invoked = false;
        try
        {
            var mem = bot.Memory;
            var mover = bot.Mover;
            var patrol = bot.PatrollingData;
            var loot = patrol?.LootData;
            var exits = patrol?.ExfiltrationData;
            var request = bot.BotRequestController;
            var group = bot.BotsGroup;
            if (group == null || group.MembersCount != 1 || mem == null || mover == null || patrol == null || loot == null
                || exits == null || request == null || !state.HealthKnown || state.TrackingOwnMove
                || !TryNativeDecision(bot, out var decision) || !PeaceDecision(decision) || mem.GoalEnemy != null
                || mem.IsUnderFire || mem.IsHit(10f) || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause
                || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || request.CurRequest != null
                || request.HaveActivatedRequests() || bot.ShootData == null || bot.ShootData.Shooting || bot.Medecine == null
                || bot.Medecine.Using || patrol.CurPatrolPoint?.TargetPoint?.ActionData != null || loot.IsAtLootPoint
                || loot.CachedLootPoint != null
                || ((loot.ClusterLootingNow() || loot.TargetLootCluster != null) &&
                    (!JourneysEnabled || !HasCompletedReservation(bot, loot, state, now)))
                || exits.CachedExfiltrationPoint != null || (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse))
            {
                CountGoalGate(GoalGate.ObjectiveNativeBusy);
                state.AiNextObjective = now + 25;
                return false;
            }

            // One lookup opportunity globally per 15s (25s low budget), and
            // at most one per NPC per 90s, even if the native policy declines.
            state.AiNextObjective = now + 90;
            _aiNextObjective = now + (LowImpact ? 25 : 15);
            // Do not assume LeaveTime uses Unity time or elapsed raid time.
            // Ask the native extraction policy, only for ordinary PMCs.
            bool wantsExit = state.RoleIndex != 0 && bot.Exfiltration != null && bot.Exfiltration.WannaLeave();
            if (wantsExit && (!JourneysEnabled || SuggestJourneyExit(bot, state, now, true)))
            {
                if (JourneysEnabled) _journeyExitRequests++;
                invoked = true;
                _aiExitSearch++;
                exits.UpdateFindNextExfiltrationPoint();
                if (exits.CachedExfiltrationPoint != null)
                {
                    _aiExitCached++;
                    state.AiPendingObjective = NativeObjective.Extract;
                }
            }
            else if (!exitOnly && !wantsExit && (!JourneysEnabled || LegacyLootPreferenceEnabled) && !state.Wounded && Roll(state, 100) < Math.Max(5, (AiPersona ? Policy(state).LootChance : 40) - (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.LootPenalty : 0)))
            {
                invoked = true;
                _aiLootSearch++;
                // The verified overload parameters are maxFarSDist and
                // voxelsRadius. Use conservative inputs, not map-wide scans.
                if (!JourneysEnabled) loot.UpdateFindNextLootPoint(144f, 1);
                else if (!TryPoiSearch(bot, state, loot))
                {
                    invoked = false;
                    _aiLootSearch--;
                }
                if (invoked && (loot.CachedLootPoint != null || (loot.TargetLootCluster != null && (!JourneysEnabled || !loot.TargetLootCluster.Looted))))
                {
                    _aiLootCached++;
                    state.AiPendingObjective = NativeObjective.Loot;
                }
            }

            if (invoked)
            {
                state.AiObjectiveUntil = now + 60;
                state.NextGoal = Math.Max(state.NextGoal, now + 25);
                state.QuietSince = 0;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
            }

            if (!invoked)
                CountGoalGate(GoalGate.ObjectiveNoLookup);
            return invoked;
        }
        catch
        {
            _aiObjectiveFaults++;
            _aiObjectiveFailed = true;
            state.AiPendingObjective = NativeObjective.None;
            state.NextGoal = Math.Max(state.NextGoal, now + 30);
            // An exception may have occurred after partial native work.
            // Yield this slot instead of issuing a second command.
            return true;
        }
        finally
        {
            _aiMaxObjectiveMs = Math.Max(_aiMaxObjectiveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void AiObserveObjective(BotOwner bot, BotState state, double now)
    {
        if (state.AiPendingObjective == NativeObjective.None)
            return;
        if (!AiNativeObjectives || now >= state.AiObjectiveUntil)
        {
            state.AiPendingObjective = NativeObjective.None;
            _aiObjectiveExpired++;
            return;
        }

        if (!TryNativeDecision(bot, out var d))
            return;
        bool adopted = state.AiPendingObjective == NativeObjective.Loot ? d == BotLogicDecision.goToLootPointNode || d == BotLogicDecision.botTakeItem || d == BotLogicDecision.deadBody : d == BotLogicDecision.goToExfiltrationPointNode || d == BotLogicDecision.leaveMap;
        if (!adopted)
            return;
        if (state.AiPendingObjective == NativeObjective.Loot)
            _aiLootAdopted++;
        else
            _aiExitAdopted++;
        state.AiPendingObjective = NativeObjective.None;
    }
    private static void HoldFault(Exception ex)
    {
        if (_holdFault)
            return;
        _holdFault = true;
        _holdFaults++;
        Warn("[AutonomousAI] Hold recovery disabled until raid close: " + ex.GetType().Name);
    }

    private static bool StableHold(BotState state, double now)
    {
        double since = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        return since > 0 && now - since >= 30 && state.HealthKnown && !state.Wounded;
    }

    private static void ReconsiderHold(BotOwner bot, BotState state, double now)
    {
        if (!HoldRecovery || now < state.NextHoldReview)
            return;
        try
        {
            var brain = bot.Brain?.BaseBrain;
            var mem = bot.Memory;
            if (brain == null || bot.PatrollingData?.CurPatrolPoint?.ActionData != null || mem == null || mem.GoalEnemy != null
                || mem.IsUnderFire || mem.IsHit(10f) || !TryNativeDecision(bot, out var d) || d != BotLogicDecision.holdPosition)
                return;
            state.NextHoldReview = now + 45;
            brain.CalcActionNextFrame();
            _holdReplans++;
        }
        catch (Exception ex)
        {
            HoldFault(ex);
        }
    }
    private static bool TryPatrolResumeTarget(BotOwner bot, BotState state, double now, Vector3 origin, out Vector3 destination)
    {
        destination = default;
        if (!HoldRecovery || !DirectNavigation || !TryNativeDecision(bot, out var d) || d != BotLogicDecision.holdPosition)
            return false;
        _patrolChecked++;
        if (now < state.NextHoldPatrol || !StableHold(state, now))
        {
            _patrolCooldown++;
            return false;
        }

        try
        {
            var patrol = bot.PatrollingData;
            var point = patrol?.CurPatrolPoint;
            var target = point?.TargetPoint;
            if (patrol == null || !patrol.IsActivated || patrol.Status != global::PatrolStatus.go)
            {
                _patrolActivity++;
                return false;
            }

            if (bot.BotsGroup != null && bot.BotsGroup.MembersCount > 1)
            {
                _patrolGroup++;
                return false;
            }

            if (patrol.PatrolPathControl == null || point == null || target == null || bot.Brain?.BaseBrain == null)
            {
                _patrolMissing++;
                return false;
            }

            if (point.ActionData != null || target.ActionData != null)
            {
                _patrolScript++;
                return false;
            }

            if (target.Owner != null && target.Owner.Id != bot.Id)
            {
                _patrolOwner++;
                return false;
            }

            var pos = point.Position;
            var delta = pos - origin;
            float radius = Native22 && !LowImpact ? 36f : 30f;
            if (!Finite(pos) || delta.sqrMagnitude < 9f || delta.sqrMagnitude > radius * radius)
            {
                _patrolRange++;
                return false;
            }

            if (Math.Abs(delta.y) > 1.8f)
            {
                _patrolFloor++;
                return false;
            }

            if (RecentlyRejected(state, pos, now))
            {
                _patrolRepeat++;
                return false;
            }

            foreach (var entry in LocalWatches)
                if (entry.State.TrackingOwnMove && (entry.State.RequestedDestination - pos).sqrMagnitude < 4f)
                {
                    _patrolConflict++;
                    return false;
                }

            _patrolChosen++;
            destination = pos;
            return true;
        }
        catch (Exception ex)
        {
            HoldFault(ex);
            return false;
        }
    }

    private static void AiReset()
    {
        foreach (var p in AiCounts)
            p.Clear();
        _deferFollower = 0;
        _patrolChecked = _patrolCooldown = _patrolActivity = _patrolGroup = _patrolMissing = _patrolScript = _patrolOwner = 0;
        _patrolRange = _patrolFloor = _patrolRepeat = _patrolConflict = _patrolChosen = _tooNear = _tooFar = _floorDiff = _extraPoints = 0;
        _holdFault = false;
        _holdEligible = _holdPatrolCalls = _holdPatrolPaths = _holdPatrolStarts = _holdPatrolArrivals = 0;
        _holdQueueCalls = _holdReplans = _holdChanged = _holdNoStart = _holdFaults = _holdSkipped = _holdNoTarget = _holdQueueStarted = _holdQueueArrived = 0;
        _aiThrottled = _aiObjectiveFailed = false;
        _aiWindowSeconds = _aiThrottleSeconds = _aiNextObjective = _aiMaxObjectiveMs = 0;
        _aiWindowFrames = _aiBadWindows = _aiGoodWindows = _aiDownshifts = _aiUpshifts = _aiBudgetWindows = _aiPeaceSkips = 0;
        _aiQueueCalls = _aiDirectTrials = _aiQueueStalls = _aiDirectFallbacks = _aiFairDeferred = 0;
        _aiSurvivalProtect = _aiRestHealth = _aiRestVariety = _aiLootSearch = _aiLootCached = _aiLootAdopted = 0;
        _aiExitSearch = _aiExitCached = _aiExitAdopted = _aiObjectiveFaults = _aiObjectiveExpired = 0;
    }
}
