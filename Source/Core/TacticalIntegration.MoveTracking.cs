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
// Native route arbitration and observation of existing movement.
public static partial class TacticalIntegration
{

    private static bool SameRequest(BotRequest? request, Vector3 position)
    {
        if (request == null || request.BotRequestType != BotRequestType.goToPoint)
            return false;
        var go = request.TryCast<GoToPointRequest>();
        return go != null && Finite(go.Position) && (go.Position - position).sqrMagnitude <= 2.25f;
    }

    private static bool NativeCoverDecision(BotLogicDecision decision) => decision == BotLogicDecision.goToCoverPoint || decision == BotLogicDecision.goToCoverPointTactical || decision == BotLogicDecision.runToCover || decision == BotLogicDecision.runToCoverZigZag;
    private static void WatchOneCoverMove(double now)
    {
        if (CoverWatches.Count == 0)
            return;
        if (_watchCursor >= CoverWatches.Count)
            _watchCursor = 0;
        var item = CoverWatches[_watchCursor];
        var state = item.State;
        bool remove = !state.TrackingOwnMove || !state.NativeCoverMove;
        try
        {
            if (!remove)
            {
                var bot = item.Bot;
                if (bot == null || bot.IsDead || bot.BotState != EBotState.Active || !States.TryGetValue(bot.Id, out var current)
                    || !ReferenceEquals(current, state) || bot.ProfileId != state.ProfileId)
                {
                    if (state.TrackingOwnMove)
                    {
                        _combatInterrupted++;
                        _coverInterrupted++;
                    }

                    state.TrackingOwnMove = false;
                    state.MovePurpose = MoveKind.None;
                    remove = true;
                }
                else
                {
                    _watchSamples++;
                    TrackOwnMove(bot, state, now);
                    remove = !state.TrackingOwnMove;
                }
            }
        }
        catch (Exception ex)
        {
            // Fail closed only for this feature, not the original AI or quiet goals.
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            if (state.TrackingOwnMove)
            {
                _combatInterrupted++;
                _coverInterrupted++;
            }

            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            remove = true;
            Warn("[AdvancedAI] Tactical cover recovery disabled: " + ex.GetType().Name);
        }

        if (remove)
        {
            CoverWatches.RemoveAt(_watchCursor);
            _coverWatchRemoved++;
        }
        else
            _watchCursor++;
    }

    // A slowly rotating bounded watcher observes ambient routes earlier than
    // the full bot rotation without issuing commands or running path searches.
    private static void WatchOneLocalMove(double now)
    {
        if (LocalWatches.Count == 0)
            return;
        if (_localWatchCursor >= LocalWatches.Count)
            _localWatchCursor = 0;
        var item = LocalWatches[_localWatchCursor];
        var state = item.State;
        bool remove = !state.TrackingOwnMove || state.MovePurpose == MoveKind.Combat;
        try
        {
            if (!remove)
            {
                var bot = item.Bot;
                if (bot == null || bot.IsDead || bot.BotState != EBotState.Active || !States.TryGetValue(bot.Id, out var current)
                    || !ReferenceEquals(current, state) || bot.ProfileId != state.ProfileId || !IdleGoals)
                {
                    CancelAmbientTracking(state);
                    remove = true;
                }
                else
                {
                    _localWatchSamples++;
                    TrackOwnMove(bot, state, now);
                    remove = !state.TrackingOwnMove;
                }
            }
        }
        catch (Exception ex)
        {
            _localWatchFaults++;
            CancelAmbientTracking(state);
            remove = true;
            _directSensorFailed = true;
            if (_localWatchFaults == 1)
                Warn("[AdvancedAI] Local route watch skipped: " + ex.GetType().Name);
        }

        if (remove)
            LocalWatches.RemoveAt(_localWatchCursor);
        else
            _localWatchCursor++;
    }

    private static LocalVeto LocalTaskVeto(BotOwner bot, BotState state, bool count)
    {
        if (_localGoalFailed)
            return LocalVeto.Unknown;
        try
        {
            return ReadLocalTaskVeto(bot, state, count);
        }
        catch (Exception ex)
        {
            _localGoalFailed = true;
            Warn("[AdvancedAI] Local arbitration disabled for this raid: " + ex.GetType().Name);
            return LocalVeto.Unknown;
        }
    }

    private static LocalVeto ReadLocalTaskVeto(BotOwner bot, BotState state, bool count)
    {
        var mem = bot.Memory;
        if (mem == null || bot.Medecine == null || bot.ShootData == null)
            return LocalVeto.Unknown;
        if (mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f))
            return LocalVeto.Contact;
        if (bot.Medecine.Using)
            return LocalVeto.Medicine;
        if (bot.ShootData.Shooting)
            return LocalVeto.Shooting;
        var controller = bot.BotRequestController;
        if (controller == null)
            return LocalVeto.Unknown;
        var request = controller.CurRequest;
        bool ownRequest = !state.HoldPatrol && !state.DirectAmbientMove && SameRequest(request, state.RequestedDestination);
        if (request != null && !ownRequest)
            return LocalVeto.Request;
        if ((state.HoldPatrol || state.DirectAmbientMove) && controller.HaveActivatedRequests())
            return LocalVeto.Request;
        if (!TryNativeDecision(bot, out var decision))
            return LocalVeto.Unknown;
        if (decision == BotLogicDecision.goToLootPointNode || decision == BotLogicDecision.deadBody
            || decision == BotLogicDecision.botTakeItem || decision == BotLogicDecision.botDropItem)
            return LocalVeto.Loot;
        if (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap)
            return LocalVeto.Extract;
        if (decision == BotLogicDecision.heal || decision == BotLogicDecision.healStimulators
            || decision == BotLogicDecision.healAnotherTarget || decision == BotLogicDecision.eatDrink
            || decision == BotLogicDecision.repairMalfunction)
            return LocalVeto.Medicine;
        var patrol = bot.PatrollingData;
        var loot = patrol?.LootData;
        if (loot == null || patrol?.ExfiltrationData == null)
            return LocalVeto.Unknown;
        if (patrol.ExfiltrationData.CachedExfiltrationPoint != null)
            return LocalVeto.Extract;
        if (loot.IsAtLootPoint || loot.CachedLootPoint != null || (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse))
            return LocalVeto.Loot;
        var cluster = loot.TargetLootCluster;
        bool flag = loot.ClusterLootingNow();
        if (cluster != null || flag)
        {
            int id = cluster == null ? -1 : cluster.ClusterId;
            double begin = loot.BeginLootClusterTime;
            if (!double.IsFinite(begin))
                return LocalVeto.Unknown;
            // A disappearing or completed reservation is not new work.
            // A new identity/start, new flag, or regression to uncompleted is.
            if (id != state.IssuedClusterId || (flag && !state.IssuedClusterFlag && id < 0)
                || Math.Abs(begin - state.IssuedClusterBegin) > 0.001 || (state.IssuedClusterCompleted && cluster != null
                && !cluster.Looted))
                return LocalVeto.NewReservation;
            if (count)
                _unchangedReservations++;
        }

        // The native AI may adopt a generic goToPoint node. Accept this
        // only with our queued request or an actual matching/previously
        // started route, never simply because the decision name matches.
        bool ourGenericNode = decision == BotLogicDecision.goToPoint && (ownRequest || (state.RouteMatched && state.RouteMismatchSince == 0 && bot.Mover != null && (PathMatches(bot.Mover, state.RequestedDestination) || (!bot.Mover.HasPathAndNoComplete && !bot.Mover.IsMoving && (state.LocalStarted || state.PathLostSince > 0)))));
        if (!QuietDecision(decision) && !ourGenericNode)
            return LocalVeto.Decision;
        return LocalVeto.None;
    }

    private static void DeferLocalRoute(BotState state, double now, LocalVeto reason)
    {
        if (!state.TrackingOwnMove || state.MovePurpose == MoveKind.Combat)
            return;
        ArbitrationVetoes[(int)reason]++;
        _localNativeResumed++;
        if (reason == LocalVeto.PathReplaced && state.DirectAmbientMove && !state.LocalStarted)
        {
            state.PreferQueueUntil = now + 180;
            _channelSwitches++;
        }

        CancelAmbientTracking(state);
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        state.QuietSince = 0;
        state.NextGoal = Math.Max(state.NextGoal, now + 30);
    }
}
