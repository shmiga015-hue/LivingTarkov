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
// Bounded game-native destination lookup and validation.
public static partial class TacticalIntegration
{

    // Scan a bounded rotating subset of the bot's current route and local
    // spawn-zone patrol ways. Only ordinary unoccupied points without scripted
    // reserve actions are allowed. The game still owns navigation and requests.
    private static bool TryFindPatrolDestination(BotOwner bot, BotState state, double now, Vector3 origin, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out Vector3 destination)
    {
        destination = default;
        if (_patrolPointSensorFailed)
            return false;
        long started = Stopwatch.GetTimestamp();
        try
        {
            _patrolQueries++;
            var current = bot.PatrollingData?.Way;
            var ways = bot.SpawnBotZone?.PatrolWays;
            int waysCount = ways?.Length ?? 0;
            int wayBudget = Math.Min(waysCount, LowImpact ? 1 : 2);
            int pointBudget = LowImpact ? 12 : 24, subBudget = LowImpact ? 4 : 8;
            int cursor = state.PatrolCursor++ & int.MaxValue;
            float bestScore = float.NegativeInfinity;
            bool found = false, bestSub = false;
            Vector3 best = default;
            bool TimeLeft() => Stopwatch.GetElapsedTime(started).TotalMilliseconds < (LowImpact ? 0.6 : 1.0);
            void ExaminePoint(PatrolPoint? point, bool sub)
            {
                if (point == null || point.ActionData != null)
                {
                    _patrolPointAction++;
                    return;
                }

                var owner = point.Owner;
                if (owner != null && owner.Id != bot.Id)
                {
                    _patrolPointOwner++;
                    return;
                }

                if (sub && !point.IsFreeFor(bot))
                {
                    _patrolPointOwner++;
                    return;
                }

                var pos = point.Position;
                if (!LocalCandidate(state, now, origin, pos, preferred, friendlyTarget, groupAnchor, out float score))
                    return;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = pos;
                    found = true;
                    bestSub = sub;
                }
            }

            void Examine(PatrolWay? way)
            {
                if (pointBudget <= 0)
                    return;
                if (way == null || !way.CanBeUsedByRole(bot.Role))
                {
                    _patrolNoWay++;
                    return;
                }

                var points = way.Points;
                if (points == null || points.Count == 0)
                {
                    _patrolNoWay++;
                    return;
                }

                int total = points.Count, count = Math.Min(total, Math.Min(pointBudget, LowImpact ? 8 : 12));
                for (int i = 0; i < count && pointBudget > 0; i++)
                {
                    if (i > 0 && !TimeLeft())
                        break;
                    pointBudget--;
                    _patrolCandidates++;
                    var point = points[(cursor % total + (int)((long)i * total / count)) % total];
                    ExaminePoint(point, false);
                    // Scripted parent is still forbidden. Only independently
                    // free actionless subpoints may be used, and never its
                    // exact anchor coordinate.
                    if (point == null || ((HumanGoals || Native22) && point.ActionData != null) || _subPointSensorFailed || subBudget <= 0 || !TimeLeft())
                        continue;
                    if (point.Owner != null && point.Owner.Id != bot.Id)
                        continue;
                    try
                    {
                        int n = point.SubPointsCount;
                        if (n <= 0)
                            continue;
                        var anchor = point.Position;
                        for (int j = 0; j < Math.Min(2, n) && subBudget > 0 && TimeLeft(); j++)
                        {
                            subBudget--;
                            _subPointSamples++;
                            var sub = point.GetSubPoint((cursor % n + j) % n);
                            if (sub == null || (sub.Position - anchor).sqrMagnitude < 4f)
                                continue;
                            ExaminePoint(sub, true);
                        }
                    }
                    catch
                    {
                        _subPointSensorFailed = true;
                    }
                }
            }

            Examine(current);
            if (ways != null)
                for (int i = 0; i < wayBudget && pointBudget > 0; i++)
                {
                    if (!TimeLeft())
                        break;
                    Examine(ways[(cursor % waysCount + i) % waysCount]);
                }

            if (found)
            {
                destination = best;
                _patrolPointSelected++;
                if (bestSub)
                    _subPointSelected++;
            }

            return found;
        }
        catch (Exception ex)
        {
            _patrolPointSensorFailed = true;
            _patrolFaults++;
            Warn("[AdvancedAI] Patrol point lookup disabled for raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static bool LocalCandidate(BotState state, double now, Vector3 origin, Vector3 pos, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out float score)
    {
        score = float.NegativeInfinity;
        if (!Finite(pos) || RecentlyRejected(state, pos, now) || (state.HasLastVisit && (pos - state.LastVisit).sqrMagnitude < 9f)
            || (state.HasPreviousVisit && (pos - state.PreviousVisit).sqrMagnitude < 9f))
        {
            _patrolPointRepeat++;
            return false;
        }

        var delta = pos - origin;
        float length = delta.magnitude;
        float maxDistance = (LowImpact ? 16f : 20f) + Math.Min(2, state.LocalFailures) * 3f;
        if (Math.Abs(delta.y) > 1.8f)
        {
            _floorDiff++;
            _patrolPointRange++;
            return false;
        }

        if (length < 3f)
        {
            _tooNear++;
            _patrolPointRange++;
            return false;
        }

        float limit = Native22 && !groupAnchor.HasValue && !friendlyTarget.HasValue ? (LowImpact ? 24f : 32f) : maxDistance;
        if (length > limit)
        {
            _tooFar++;
            _patrolPointRange++;
            return false;
        }

        if (length > maxDistance)
            _extraPoints++;
        if (groupAnchor.HasValue && (pos - groupAnchor.Value).sqrMagnitude > 14f * 14f)
        {
            _patrolPointGroup++;
            return false;
        }

        score = -Math.Abs(length - preferred);
        if (friendlyTarget.HasValue)
        {
            float oldDistance = (origin - friendlyTarget.Value).magnitude;
            float newDistance = (pos - friendlyTarget.Value).magnitude;
            if (newDistance < 5f || newDistance >= oldDistance - 1f)
            {
                _patrolPointGroup++;
                return false;
            }

            score += (oldDistance - newDistance) * 0.8f;
        }

        return true;
    }

    // One hop of the authored navigation graph, not a map-wide search.
    // These are coordinates only: never invoke reserve/script actions or
    // change graph nodes. The same native path validation is mandatory.
    private static bool TryFindCoreDestination(BotOwner bot, BotState state, double now, Vector3 origin, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out Vector3 destination)
    {
        destination = default;
        if (_corePointSensorFailed || _routeSensorFailed || !(state.ClusterEligible || state.PeaceQuietSince > 0)
            || (!AiQueueFirst && (!DirectNavigation || now < state.PreferQueueUntil || _directSensorFailed)))
            return false;
        long start = Stopwatch.GetTimestamp();
        try
        {
            _coreQueries++;
            var seed = bot.PatrollingData?.CurPatrolPoint?.TargetPoint?.CorePointInGame;
            if (seed == null || !Finite(seed.Position) || (seed.Position - origin).sqrMagnitude > 30f * 30f)
                seed = bot.StartCorePoint;
            if (seed == null || !Finite(seed.Position) || (seed.Position - origin).sqrMagnitude > 30f * 30f)
                return false;
            var links = seed.ConnectionsAtNet;
            if (links == null || links.Count == 0)
                return false;
            int total = links.Count, limit = Math.Min(total, LowImpact ? 4 : 8);
            int first = (state.PatrolCursor & int.MaxValue) % total;
            float best = float.NegativeInfinity;
            bool found = false;
            for (int i = 0; i < limit; i++)
            {
                if (i > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > (LowImpact ? 0.4 : 0.7))
                    break;
                var node = links[(first + (int)((long)i * total / limit)) % total];
                _coreCandidates++;
                if (node == null || node.Id == seed.Id)
                    continue;
                var pos = node.Position;
                if (!LocalCandidate(state, now, origin, pos, preferred, friendlyTarget, groupAnchor, out float score))
                    continue;
                bool taken = false;
                foreach (var active in LocalWatches)
                    if (active.State.TrackingOwnMove && (active.State.RequestedDestination - pos).sqrMagnitude < 4f)
                    {
                        taken = true;
                        break;
                    }

                if (taken)
                    continue;
                if (score > best)
                {
                    best = score;
                    destination = pos;
                    found = true;
                }
            }

            if (found)
                _coreSelected++;
            return found;
        }
        catch (Exception ex)
        {
            _corePointSensorFailed = true;
            Warn("[AdvancedAI] Navigation graph lookup disabled for raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    private static bool TryLocalDestination(BotOwner bot, BotMover mover, BotState state, double now, MoveKind kind, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor)
    {
        var origin = bot.Position;
        var covers = bot.Covers;
        if (!Finite(origin))
        {
            _ambientNoDestination++;
            return false;
        }

        if ((friendlyTarget.HasValue || groupAnchor.HasValue) && HoldRecovery && TryNativeDecision(bot, out var groupHold)
            && groupHold == BotLogicDecision.holdPosition)
        {
            _patrolChecked++;
            _patrolGroup++;
        }

        if (!friendlyTarget.HasValue && !groupAnchor.HasValue && TryPatrolResumeTarget(bot, state, now, origin, out var resumeTarget))
        {
            if (!StartMove(bot, mover, origin, resumeTarget, state, now, kind, resumePatrol: true))
            {
                _ambientPathRejected++;
                return false;
            }

            state.PatrolOwnMove = true;
            _patrolQueued++;
            return true;
        }

        // First prefer genuine authored patrol points for peaceful exploration.
        // Fall back to local core graph, then the native cover pool if no point
        // passed the search. Never perform two movement calls in one slot.
        if (!_patrolPointSensorFailed && TryFindPatrolDestination(bot, state, now, origin, preferred, friendlyTarget, groupAnchor, out var patrolDestination))
        {
            if (!StartMove(bot, mover, origin, patrolDestination, state, now, kind))
            {
                _ambientPathRejected++;
                return false;
            }

            state.PatrolOwnMove = true;
            _patrolQueued++;
            return true;
        }

        if (TryFindCoreDestination(bot, state, now, origin, preferred, friendlyTarget, groupAnchor, out var coreDestination))
        {
            if (!StartMove(bot, mover, origin, coreDestination, state, now, kind, !AiQueueFirst))
            {
                _ambientPathRejected++;
                return false;
            }

            state.CoreOwnMove = true;
            _coreAccepted++;
            return true;
        }

        if (covers == null)
        {
            _ambientNoDestination++;
            return false;
        }

        long coverStart = Stopwatch.GetTimestamp();
        var points = covers.GetClosePoints(origin, 15f + Math.Min(2, state.LocalFailures) * 2f);
        _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(coverStart).TotalMilliseconds);
        if (points == null || points.Count == 0)
        {
            _ambientNoDestination++;
            return false;
        }

        int total = points.Count, count = Math.Min(total, LowImpact ? 24 : 32);
        CustomNavigationPoint? best = null;
        Vector3 destination = default;
        float bestScore = float.NegativeInfinity;
        int first = state.CoverCursor++ % total;
        for (int i = 0; i < count; i++)
        {
            var point = points[(first + (int)((long)i * total / count)) % total];
            if (point == null || point.IsSpotted || !point.IsFreeById(bot.Id))
                continue;
            var pos = point.Position;
            if (!Finite(pos) || (state.HasLastVisit && (pos - state.LastVisit).sqrMagnitude < 9f) || (state.HasPreviousVisit
                && (pos - state.PreviousVisit).sqrMagnitude < 9f) || RecentlyRejected(state, pos, now))
                continue;
            var offset = pos - origin;
            if (Math.Abs(offset.y) > 1.8f)
                continue;
            float length = offset.magnitude;
            if (length < 3 || length > 15f + Math.Min(2, state.LocalFailures) * 2f)
                continue;
            // Prefer a distinct nearby native point; never use a player's
            // position, a map-wide target, teleportation or generated coordinates.
            float score = -Math.Abs(length - preferred);
            if (groupAnchor.HasValue && (pos - groupAnchor.Value).sqrMagnitude > 14f * 14f)
                continue;
            if (friendlyTarget.HasValue)
            {
                float oldDistance = (origin - friendlyTarget.Value).magnitude;
                float newDistance = (pos - friendlyTarget.Value).magnitude;
                if (newDistance < 5f || newDistance >= oldDistance - 1f)
                    continue;
                score += (oldDistance - newDistance) * 0.8f;
            }

            if (score > bestScore)
            {
                best = point;
                destination = pos;
                bestScore = score;
            }
        }

        if (best == null)
        {
            _ambientNoDestination++;
            return false;
        }

        if (!StartMove(bot, mover, origin, destination, state, now, kind))
        {
            _ambientPathRejected++;
            return false;
        }

        return true;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}
