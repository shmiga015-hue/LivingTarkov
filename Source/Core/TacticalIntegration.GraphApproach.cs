#nullable enable
using System;
using System.Diagnostics;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace LivingTarkov.Core;

// Private optional movement toward a regular physical exit zone. Even a
// confirmed arrival here is NOT extraction permission or departure. Only an
// entire verified graph chain, current independent intent and quiet native
// state can arm the existing non-force game-native movement request.
public static partial class TacticalIntegration
{
    private sealed class GraphApproachPlan
    {
        public GeometryLocator Target;
        public Vector3[] Points = Array.Empty<Vector3>();
        public int Index = 1, PendingIndex, PendingGeneration;
        public bool Scav, Pending, ConfirmedMovement;
        public double Expires, NextAttempt;
        public Vector3 PendingTarget;
    }
    private static int _gaArmed, _gaRequests, _gaAccepted, _gaWaypointArrivals,
        _gaAlreadyNear, _gaInterrupted, _gaPhysicalArrivals, _gaBlocked, _gaUnconfirmed, _gaWaitIntent, _gaRejoins, _gaOriginWait, _gaArrivalsWithMovement, _gaConsidered, _gaVetoed, _gaUnknownPermission, _gaDeniedPermission, _gaStaleIntent, _gaUnbound, _gaNearUnverified;
    private static double _nextGraphApproach, _nextGraphConnector;
    private static int _gaConnectorQueries, _gaConnectors, _gaConnectorSlow;
    private static bool _graphApproachFault;

    private static void ArmGraphApproach(GraphJob job, double now)
    {
        if (_graphApproachFault || !States.TryGetValue(job.BotId, out var state) || state.GraphApproach != null) return;
        if (!GraphApproachPolicy.MayCache(job.Segment > job.Chain.Length && job.VerifiedWaypoints.Count >= 2,
            !job.Conditional && !job.AnchorOnly, state.ProfileId == job.Profile, _gaArmed < 6)) return;
        StoreGraphApproach(state, job.Scav, job.Physical, job.VerifiedWaypoints.ToArray(), now);
    }

    private static void StoreGraphApproach(BotState state, bool scav, GeometryLocator target, Vector3[] points, double now)
    {
        if (!ReleaseFeatures.ExperimentalExitMovement || _graphApproachFault || state.GraphApproach != null || _gaArmed >= 6 || target.Conditional ||
            points.Length < 2 || points.Length > 17) return;
        // A verified route can wait for a future quiet window; intent
        // must still be active before any request. No native state modified.
        state.GraphApproach = new GraphApproachPlan
        {
            Target = target, Points = points, Scav = scav, Expires = now + 180, NextAttempt = now
        };
        _gaArmed++;
    }

    private static void AbandonGraphApproach(BotState state)
    {
        if (state.GraphApproach == null) return;
        state.GraphApproach = null; _gaInterrupted++;
    }

    private static bool TryGraphApproach(BotOwner bot, BotState state, double now)
    {
        var plan = state.GraphApproach;
        if (!ReleaseFeatures.ExperimentalExitMovement)
        { if (plan != null) AbandonGraphApproach(state); return false; }
        if (plan == null) return false;
        if (_graphApproachFault || _intentFault || !JourneysEnabled || !IdleGoals || state.JourneyEvidenceOverflow ||
            now > plan.Expires || !OrdinaryRole(bot.Role))
        { AbandonGraphApproach(state); return false; }
        if (state.ExitIntentUntil <= now)
        {
            if (now >= plan.NextAttempt) { _gaWaitIntent++; plan.NextAttempt = now + 5; }
            return false;
        }
        try
        {
            if (plan.Pending && state.TrackingOwnMove) return true;
            if (!Finite(bot.Position)) { AbandonGraphApproach(state); return false; }
            var physical = GeometryPoint(plan.Scav, plan.Target.Index, out _, out _);
            if (physical == null || physical.Pointer != plan.Target.Identity ||
                !GeometryTrigger(physical, out var trigger, out bool conditional) || conditional)
            { AbandonGraphApproach(state); return false; }
            if (plan.Pending)
            {
                if (state.TrackingOwnMove) return true;
                if (!GraphApproachPolicy.ConfirmRequestArrival(plan.PendingGeneration, state.ReachedMoveGeneration,
                    state.ObservedMoveRequest != IntPtr.Zero, state.MoveObserved && state.RouteMatched,
                    (bot.Position - plan.PendingTarget).sqrMagnitude))
                { _gaUnconfirmed++; AbandonGraphApproach(state); return false; }
                _gaWaypointArrivals++; plan.ConfirmedMovement = true; plan.Pending = false; plan.Index = plan.PendingIndex + 1;
            }
            if (ExitPathEvidencePolicy.IsInside((trigger!.ClosestPoint(bot.Position) - bot.Position).sqrMagnitude))
            {
                _gaPhysicalArrivals++;
                if (plan.ConfirmedMovement) _gaArrivalsWithMovement++;
                if (plan.ConfirmedMovement) state.LastPhysicalApproachArrival = now;
                state.GraphApproach = null;
                // No forced removal, timer or exfiltration flag. Native game
                // remains responsible for exit completion and removal evidence.
                return false;
            }
            if (plan.Index >= plan.Points.Length)
            { _gaUnconfirmed++; AbandonGraphApproach(state); return false; }
            if (_gaRequests >= 12 || _gaConsidered >= 24)
            { AbandonGraphApproach(state); return false; }
            if (now < plan.NextAttempt || now < _nextGraphApproach) return false;
            plan.NextAttempt = now + 8;
            if (!GraphApproachPolicy.FreshIntent(now, state.ExitIntentUntil, state.LastCompleteInventory,
                JourneysEnabled && !_intentFault, state.JourneyEvidenceOverflow, RemainingRaidSeconds(bot)) ||
                !IsExitIntentReady(bot, state, now))
            { _gaStaleIntent++; return false; }
            var permission = ReadExitPermission(bot, state, physical, now);
            if (!GraphApproachPolicy.MayUsePersonalExit(permission, true, state.ExitIntentUntil > now))
            {
                if (permission == ExitPermission.Denied) { _gaDeniedPermission++; AbandonGraphApproach(state); }
                else _gaUnknownPermission++;
                return false;
            }
            var group = bot.BotsGroup;
            var mover = bot.Mover;
            if (group == null || group.MembersCount != 1 || mover == null || mover.IsMoving || mover.HasPathAndNoComplete ||
                state.TrackingOwnMove || SoundAware(state, now) || bot.Memory?.GoalEnemy != null ||
                bot.Medecine == null || bot.Medecine.Using || bot.WeaponManager?.Reload == null || bot.WeaponManager.Reload.Reloading ||
                bot.BotRequestController == null || bot.BotRequestController.CurRequest != null ||
                bot.BotRequestController.HaveActivatedRequests() || ReadNativeActivity(bot, state) != Activity.Idle)
            { _gaBlocked++; return false; }
            // The original native patrol may have progressed while the
            // graph was being verified. Rejoin only at a genuinely nearby
            // verified waypoint, not a random point or a distant teleport.
            int candidateIndex = plan.Index;
            // Do not skip unobserved segments just because a waypoint is nearby.
            // Geometry-only position evidence at the exact previous waypoint
            // allows reuse; otherwise require an independently checked connector.
            bool connector = false;
            float previousDistance = (bot.Position - plan.Points[plan.Index - 1]).sqrMagnitude;
            float nextDistance = (bot.Position - plan.Points[plan.Index]).sqrMagnitude;
            if (previousDistance > .0625f || (nextDistance > .0625f && nextDistance <= 2.25f))
            {
                if (!TryGraphConnector(bot.Position, plan, now, out candidateIndex))
                {
                    if (nextDistance > .0625f && nextDistance <= 2.25f) _gaNearUnverified++;
                    else _gaOriginWait++;
                    return false;
                }
                connector = true;
            }
            Vector3 next = plan.Points[candidateIndex];
            if ((bot.Position - next).sqrMagnitude <= 2.25f)
            {
                // Near is separate evidence, not completion of a request.
                _gaAlreadyNear++;
                if ((bot.Position - next).sqrMagnitude <= .0625f)
                    plan.Index = candidateIndex + 1;
                return false;
            }
            if (!GraphApproachPolicy.MayRequestConnectedWaypoint(state.ExitIntentUntil > now, true,
                !RecentlyRejected(state, next, now), connector, (bot.Position - plan.Points[plan.Index - 1]).sqrMagnitude))
            { AbandonGraphApproach(state); return false; }
            // Reuse the existing non-force quiet observation request channel;
            // independently track the exit waypoint, not a pickup or departure.
            _gaConsidered++; _nextGraphApproach = now + 10;
            int nativeCallsBefore = _requestCalls;
            // Revalidate the cheap freshness conditions before the native call.
            if (!GraphApproachPolicy.FreshIntent(now, state.ExitIntentUntil, state.LastCompleteInventory,
                JourneysEnabled && !_intentFault, state.JourneyEvidenceOverflow, RemainingRaidSeconds(bot)))
            { _gaStaleIntent++; return false; }
            bool accepted = StartMove(bot, mover, bot.Position, next, state, now, MoveKind.Observe, graphApproach: true);
            if (_requestCalls != nativeCallsBefore) _gaRequests++;
            if (!accepted) { _gaVetoed++; return false; }
            plan.Pending = true; plan.PendingTarget = next; plan.PendingIndex = candidateIndex;
            plan.PendingGeneration = state.MoveGeneration;
            if (state.ObservedMoveRequest == IntPtr.Zero) _gaUnbound++;
            if (connector) _gaRejoins++;
            _gaAccepted++;
            return true;
        }
        catch (Exception ex)
        {
            _graphApproachFault = true; AbandonGraphApproach(state);
            Warn("Optional verified graph approach disabled: " + ex.GetType().Name);
            return false;
        }
    }

    private static bool TryGraphConnector(Vector3 position, GraphApproachPlan plan, double now, out int index)
    {
        index = -1;
        if (_gaConnectorQueries >= 8 || _gaConnectorSlow > 0 || now < _nextGraphConnector ||
            now < _nextGeometryStage) return false;
        // If the previous verified anchor is still genuinely nearby, a
        // fresh complete revalidation of the next existing segment may use
        // the SAME 80-unit ceiling as the graph's direct segment probes.
        // This is not a radius extension or a new arbitrary target.
        var anchorDelta = position - plan.Points[plan.Index - 1];
        bool revalidatedSegment = false;
        for (int i = plan.Index; i < plan.Points.Length; i++)
        {
            var delta = position - plan.Points[i];
            if (GraphApproachPolicy.CanRevalidateSegment(anchorDelta.sqrMagnitude, anchorDelta.y,
                delta.sqrMagnitude, delta.y))
            { index = i; revalidatedSegment = true; break; }
            if (GraphApproachPolicy.CanProbeConnector(delta.sqrMagnitude, delta.y) && delta.sqrMagnitude > 2.25f)
            { index = i; break; }
        }
        if (index < 0) return false;
        if (!ReserveExitPathQuery(now)) return false;
        _gaConnectorQueries++;
        _nextGraphConnector = now + 20;
        _nextGeometryStage = now + 2;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (!NavMesh.SamplePosition(position, out var from, 1.5f, -1) ||
                !Finite(from.position) || (from.position - position).sqrMagnitude > 2.25f) return false;
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(from.position, plan.Points[index], -1, path) ||
                path.status != NavMeshPathStatus.PathComplete) return false;
            var corners = path.corners;
            if (corners == null || corners.Length < 2 || corners.Length > 64 ||
                (corners[corners.Length - 1] - plan.Points[index]).sqrMagnitude > .01f) return false;
            float length = 0;
            for (int i = 1; i < corners.Length; i++)
            {
                if (!Finite(corners[i]) || !Finite(corners[i - 1])) return false;
                length += (corners[i] - corners[i - 1]).magnitude;
                if (!float.IsFinite(length) || length > (revalidatedSegment ? 80 : 25)) return false;
            }
            _gaConnectors++;
            return true;
        }
        finally
        {
            if (GeometryStagePolicy.IsSlow(Stopwatch.GetElapsedTime(started).TotalMilliseconds))
            { _gaConnectorSlow++; _nextGeometryStage = now + 60; }
        }
    }

    private static void ResetGraphApproach()
    {
        _graphApproachFault = false; _nextGraphApproach = _nextGraphConnector = 0;
        _gaConnectorQueries = _gaConnectors = _gaConnectorSlow = 0;
        _gaArmed = _gaRequests = _gaAccepted = _gaWaypointArrivals = _gaAlreadyNear =
            _gaInterrupted = _gaPhysicalArrivals = _gaBlocked = _gaUnconfirmed = _gaWaitIntent = _gaRejoins = _gaOriginWait = _gaArrivalsWithMovement = _gaConsidered = _gaVetoed = _gaUnknownPermission = _gaDeniedPermission = _gaStaleIntent = _gaUnbound = _gaNearUnverified = 0;
    }
    private static void ReportGraphApproach() => Info($"[GraphApproach260P9] verified approaches cached={_gaArmed}; attempts considered={_gaConsidered}; native waypoint calls={_gaRequests}; rejected or vetoed={_gaVetoed}; permission unknown={_gaUnknownPermission}; permission denied={_gaDeniedPermission}; stale intent={_gaStaleIntent}; accepted identity unknown={_gaUnbound}; near but unverified={_gaNearUnverified}; accepted={_gaAccepted}; observed waypoint arrivals={_gaWaypointArrivals}; already near={_gaAlreadyNear}; interrupted={_gaInterrupted}; geometric trigger proximity={_gaPhysicalArrivals}; arrivals after observed waypoint movement={_gaArrivalsWithMovement}; blocked={_gaBlocked}; waiting intent={_gaWaitIntent}; rejoined verified waypoint={_gaRejoins}; waiting near path={_gaOriginWait}; connector queries={_gaConnectorQueries}; complete short connectors={_gaConnectors}; slow connectors={_gaConnectorSlow}; unconfirmed={_gaUnconfirmed}; departure commands=0; fault={_graphApproachFault}");
}
