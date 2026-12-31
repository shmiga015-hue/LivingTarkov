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
// Execute bounded existing game-native cover requests.
public static partial class TacticalIntegration
{

    private static bool PathMatches(BotMover mover, Vector3 destination)
    {
        if (!mover.HasPathAndNoComplete)
            return false;
        var target = mover.TargetPoint;
        Vector3 real = mover.RealDestPoint;
        bool haveTarget = target.HasValue && Finite(target.Value);
        bool haveReal = Finite(real);
        if (haveTarget)
            return (target.Value - destination).sqrMagnitude <= 2.25f;
        if (haveReal)
            return (real - destination).sqrMagnitude <= 2.25f;
        // LastDestination is historical; only consult it when neither live
        // destination is available, not when either points somewhere else.
        Vector3 last = mover.LastDestination();
        return Finite(last) && (last - destination).sqrMagnitude <= 2.25f;
    }

    private static bool StartCoverMove(BotOwner bot, BotMover mover, CustomNavigationPoint point, BotState state, double now, bool newTarget, bool autonomous = false, CoverAnchor? expectedPrior = null, bool independent = false)
    {
        if (_coverMoveFailed || _routeSensorFailed || CoverWatches.Count >= MaxCoverWatches || state.TrackingOwnMove
            || !TryNativeDecision(bot, out var decision) || !CoverDecisionAllowed(bot, state, now, decision, autonomous)
            || !StableCoverWindow(bot, mover, state, decision, now, false) || (independent && (!NewRouteSelection || !newTarget)))
            return false;
        var memory = bot.Memory;
        var controller = bot.BotRequestController;
        Vector3 origin = bot.Position, destination = point.Position;
        if (memory == null || memory.IsInCover || controller == null || controller.CurRequest != null
            || controller.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked
            || mover.CurrentState != global::EBotMoverState.Default || bot.Medecine == null || bot.Medecine.Using
            || bot.ShootData == null || bot.ShootData.Shooting || !Finite(origin) || !Finite(destination)
            || (origin - destination).sqrMagnitude <= 2.25f || point.IsSpotted || !point.IsFreeById(bot.Id))
            return false;
        bool wasImpostor = mover.IsImpostorWorks;
        long started = Stopwatch.GetTimestamp();
        MiRoute? coverTrace = null;
        try
        {
            // The chosen point is handed to the native memory API BEFORE
            // directing the mover. Unlike U13, the brain and mover target
            // are aligned. U14's general request queue is not used for combat.
            if (newTarget)
            {
                var old = memory.CurCustomCoverPoint;
                bool priorMatches = expectedPrior.HasValue ? independent && SameCover(old, expectedPrior.Value.Position, expectedPrior.Value.Id) : old == null;
                if (!priorMatches || (expectedPrior.HasValue && (expectedPrior.Value.Id == point.Id
                    || (expectedPrior.Value.Position - destination).sqrMagnitude < 2.25f)))
                {
                    if (independent)
                        _planRefused++;
                    return false;
                }

                // Compare exact previous goal immediately before the public
                // native API. All previous busy/motion/ownership guards remain.
                if (independent)
                    _planHandoffCalls++;
                memory.SetCoverPoints(point, "LivingTarkov.Update18");
                if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
                {
                    _coverHandoffRefused++;
                    if (independent)
                        _planRefused++;
                    return false;
                }

                _coverAssigned++;
                if (independent)
                {
                    _planAssigned++;
                    if (expectedPrior.HasValue)
                        _planReplaced++;
                    if (state.PreparedCover)
                    {
                        ClearPreparedCover(state, true);
                        _preparedAbandoned++;
                    }

                    state.PreparedCover = true;
                    state.PreparedIndependent = true;
                    state.PreparedOrigin = origin;
                    state.PreparedDestination = destination;
                    state.PreparedId = point.Id;
                    state.PreparedUntil = now + 18;
                    _preparedCover++;
                }
            }
            else if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
                return false;
            bool planned = state.PreparedCover && state.PreparedIndependent && now <= state.PreparedUntil && SameCover(memory.CurCustomCoverPoint, state.PreparedDestination, state.PreparedId);
            if (mover.IsMoving || mover.HasPathAndNoComplete)
            {
                if (!PathMatches(mover, destination))
                {
                    _coverHandoffRefused++;
                    return false;
                }

                _coverNativeInitiated++;
            }
            else
            {
                // No force flag, no direct position or velocity modification.
                if (memory.IsInCover || !SameCover(memory.CurCustomCoverPoint, destination, point.Id) || point.IsSpotted
                    || !point.IsFreeById(bot.Id) || controller.CurRequest != null || controller.HaveActivatedRequests()
                    || mover.Pause || mover.Blocked || bot.Medecine.Using || bot.ShootData.Shooting
                    || !TryNativeDecision(bot, out decision) || !CoverDecisionAllowed(bot, state, now, decision, autonomous)
                    || !StableCoverWindow(bot, mover, state, decision, now, false))
                    return false;
                _coverMoveCalls++;
                if (autonomous)
                    _ownCoverCalls++;
                if (mover.IsImpostorWorks)
                    _impostorCalls++;
                coverTrace = MiBegin(bot, mover, state, origin, destination, now, 2);
                var result = mover.GoToPoint(point, true, true);
                MiResult(coverTrace, mover, result == UnityEngine.AI.NavMeshPathStatus.PathComplete ? 1 : result == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (result != UnityEngine.AI.NavMeshPathStatus.PathComplete)
                {
                    if (result == UnityEngine.AI.NavMeshPathStatus.PathPartial)
                        _coverPartial++;
                    else
                        _coverInvalid++;
                    RejectDestination(state, destination, now + 35);
                    if (planned)
                    {
                        ClearPreparedCover(state, true);
                        _preparedAbandoned++;
                    }

                    return false;
                }

                _coverComplete++;
            }

            BeginMoveTracking(state, origin, destination, now, MoveKind.Combat);
            state.NativeCoverMove = true;
            state.CoverTargetId = point.Id;
            state.OwnCoverMove = autonomous;
            state.ImpostorCoverMove = wasImpostor;
            state.PlannedCoverMove = planned;
            if (planned)
                _planAccepted++;
            if (autonomous)
                _ownCoverAccepted++;
            state.CoverInitialDistance = (destination - origin).magnitude;
            CoverWatches.Add((bot, state));
            // Immediate observation is important: the regular rotation may
            // next visit the NPC several seconds after the engine sets a path.
            if (PathMatches(mover, destination))
            {
                state.RouteMatched = true;
                _nativeRouteConfirmed++;
            }

            return true;
        }
        finally
        {
            MiResult(coverTrace, mover, 5);
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
