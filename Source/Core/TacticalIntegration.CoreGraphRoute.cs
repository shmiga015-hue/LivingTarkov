#nullable enable
using System;
using System.Diagnostics;
using System.Collections.Generic;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace LivingTarkov.Core;

// Our own incremental A* over the game's authored AI graph, read only. A
// graph chain and a sequence of verified mesh segments are distinct results;
// neither confers a native exit permission or sends a movement command.
public static partial class TacticalIntegration
{
    private const int GraphJobCap = 6;
    private const int GraphValidationCap = 24;
    private const int GraphSegmentPerJobCap = 16;
    private enum GraphPhase { Search, ProjectFrom, ProjectTo, Validate }
    private sealed class GraphJob
    {
        public int Group, RoleIndex, NeighborCursor, NeighborCount = -1, NeighborKind, Segment, BotId;
        public string Profile = "";
        public bool Scav;
        public GeometryLocator Physical;
        public readonly List<Vector3> VerifiedWaypoints = new(17);
        public IntPtr Holder;
        public double Created;
        public bool AnchorOnly, Conditional, Intent, Priority;
        public CoreRouteSearch Search = null!;
        public CoreRouteNode? Active;
        public CoreRouteNode[] Chain = Array.Empty<CoreRouteNode>();
        public Vector3 From, To, ProjectedFrom, ProjectedTo;
        public GraphPhase Phase;
    }
    private static GraphJob? _coreGraph;
    private static bool _graphTurn, _graphFault;
    private static int _graphQueued, _graphBusy, _graphExpired, _graphMissing, _graphBudget, _graphNoPath,
        _graphFound, _graphFoundWithIntent, _graphTotalNodes, _graphMaxNodes, _graphExpanded, _graphEdges,
        _graphValidated, _graphFullyValidated, _graphTriggerValidated, _graphConditionalValidated,
        _graphValidationBudget, _graphProjectionFailure, _graphPartialSegment, _graphInvalidSegment, _graphSlow, _graphAuthoredIdNodes;
    private static double _graphMaxMs;
    private static int _graphPriorityJobs, _graphDiagnosticJobs, _graphPriorityQueries, _graphDiagnosticQueries,
        _graphFilteredEdges, _graphFilteredResults, _graphLongProjected, _graphLongCorner, _graphQuotaBlocked, _graphStalePriority, _graphTargetChanged;

    private static Vector3 AsVector(CoreRouteNode p) => new(p.X, p.Y, p.Z);
    private static CoreRouteNode AsCoreNode(AICorePoint core)
    {
        var p = core.Position;
        return new CoreRouteNode(core.Id, p.x, p.y, p.z);
    }

    private static bool EnqueueCoreGraph(BotOwner bot, int role, int group, CoreRouteNode fromCore, CoreRouteNode toCore,
        Vector3 from, Vector3 to, bool anchorOnly, bool conditional, bool intent, bool personalEligible, bool scav, GeometryLocator physical, double now)
    {
        if (_graphFault || _graphSlow >= 3 || _graphQueued >= GraphJobCap || !fromCore.Valid || !toCore.Valid ||
            !Finite(from) || !Finite(to) || group < 0) return false;
        if (_coreGraph != null) { _graphBusy++; return false; }
        bool priority = intent && personalEligible && !conditional && !anchorOnly;
        if (!ExitDiagnosticBudget.MayQueue(priority, _graphPriorityJobs, _graphDiagnosticJobs))
        { _graphQuotaBlocked++; return false; }
        var holder = bot.BotsController?.CoversData?.AICorePointsHolder;
        if (holder == null || holder.Pointer == IntPtr.Zero) { _graphMissing++; return false; }
        _coreGraph = new GraphJob
        {
            Group = group, RoleIndex = role, Holder = holder.Pointer, Created = now, AnchorOnly = anchorOnly,
            BotId = bot.Id, Profile = bot.ProfileId, Scav = scav, Physical = physical,
            Conditional = conditional, Intent = intent, Priority = priority, From = from, To = to,
            Search = new CoreRouteSearch(fromCore, toCore, maxEdgeLength: 80, segmentFirst: true), Phase = GraphPhase.Search
        };
        _graphQueued++;
        if (priority) _graphPriorityJobs++; else _graphDiagnosticJobs++;
        return true;
    }

    private static int PendingGraphQueryReservation(bool priority)
    {
        var job = _coreGraph;
        if (job == null || job.Priority != priority || job.Phase == GraphPhase.Search) return 0;
        return Math.Max(0, job.Chain.Length + 1 - job.Segment);
    }

    private static void TickCoreGraph(BotOwner bot, double now)
    {
        var job = _coreGraph;
        if (job == null || _graphFault) return;
        if (job.Priority && (!States.TryGetValue(job.BotId, out var ownerState) ||
            ownerState.ProfileId != job.Profile || !GraphApproachPolicy.FreshIntent(now,
                ownerState.ExitIntentUntil, ownerState.LastCompleteInventory, JourneysEnabled && !_intentFault,
                ownerState.JourneyEvidenceOverflow, RemainingRaidSeconds(bot))))
        { _graphStalePriority++; _coreGraph = null; return; }
        if (now - job.Created > 220) { _graphExpired++; _coreGraph = null; return; }
        long started = Stopwatch.GetTimestamp();
        try
        {
            var holder = bot.BotsController?.CoversData?.AICorePointsHolder;
            if (holder == null || holder.Pointer != job.Holder) { _graphMissing++; _coreGraph = null; return; }
            switch (job.Phase)
            {
                case GraphPhase.Search:
                    AdvanceCoreSearch(job, holder, started);
                    if (job.Search.Result == CoreRouteResult.Searching) return;
                    _graphExpanded += job.Search.Expansions;
                    _graphEdges += job.Search.Edges;
                    _graphFilteredEdges += job.Search.FilteredLongEdges;
                    if (job.Search.Result != CoreRouteResult.Found)
                    {
                        if (job.Search.Result == CoreRouteResult.Budget) _graphBudget++;
                        else if (job.Search.Result == CoreRouteResult.NoPath) _graphNoPath++;
                        else if (job.Search.Result == CoreRouteResult.PolicyFiltered) _graphFilteredResults++;
                        else _graphMissing++;
                        _coreGraph = null; return;
                    }
                    job.Chain = job.Search.Route;
                    _graphFound++;
                    if (job.Intent) _graphFoundWithIntent++;
                    _graphTotalNodes += job.Chain.Length;
                    _graphMaxNodes = Math.Max(_graphMaxNodes, job.Chain.Length);
                    if (job.Chain.Length + 1 > GraphSegmentPerJobCap ||
                        !CanReserveExitQueries(job.Priority, job.Chain.Length + 1))
                    { _graphValidationBudget++; _coreGraph = null; return; }
                    job.Phase = GraphPhase.ProjectFrom;
                    break;
                case GraphPhase.ProjectFrom:
                    var first = job.Segment == 0 ? job.From : AsVector(job.Chain[job.Segment - 1]);
                    if (!NavMesh.SamplePosition(first, out var from, 1.5f, -1) || !Finite(from.position))
                    { _graphProjectionFailure++; _coreGraph = null; return; }
                    if (job.Segment > 0 && (job.VerifiedWaypoints[^1] - from.position).sqrMagnitude > .01f)
                    { _graphProjectionFailure++; _coreGraph = null; return; }
                    job.ProjectedFrom = from.position;
                    job.Phase = GraphPhase.ProjectTo;
                    break;
                case GraphPhase.ProjectTo:
                    var second = job.Segment == job.Chain.Length ? job.To : AsVector(job.Chain[job.Segment]);
                    if (!NavMesh.SamplePosition(second, out var to, 1.5f, -1) || !Finite(to.position))
                    { _graphProjectionFailure++; _coreGraph = null; return; }
                    // For final connector use the original actual projected
                    // destination exactly, not a new unrelated polygon.
                    if (job.Segment == job.Chain.Length && (to.position - job.To).sqrMagnitude > .01f)
                    { _graphProjectionFailure++; _coreGraph = null; return; }
                    job.ProjectedTo = to.position;
                    job.Phase = GraphPhase.Validate;
                    break;
                case GraphPhase.Validate:
                    if (_graphValidated >= GraphValidationCap ||
                        !CanReserveExitQueries(job.Priority, 1))
                    { _graphValidationBudget++; _coreGraph = null; return; }
                    if (!GraphApproachPolicy.AllowDirectProbe((job.ProjectedFrom - job.ProjectedTo).sqrMagnitude))
                    { _graphLongProjected++; _coreGraph = null; return; }
                    var live = GeometryPoint(job.Scav, job.Physical.Index, out _, out _);
                    if (live == null || live.Pointer != job.Physical.Identity ||
                        !GeometryTrigger(live, out var currentTrigger, out bool currentConditional) ||
                        currentConditional != job.Conditional ||
                        (!job.AnchorOnly && job.Segment == job.Chain.Length &&
                         !ExitPathEvidencePolicy.IsInside((currentTrigger!.ClosestPoint(job.ProjectedTo) - job.ProjectedTo).sqrMagnitude)))
                    { _graphTargetChanged++; _coreGraph = null; return; }
                    if (!ReserveExitPathQuery(now, job.Priority, graphSegment: true)) return;
                    _graphValidated++;
                    if (job.Priority) _graphPriorityQueries++; else _graphDiagnosticQueries++;
                    var path = new NavMeshPath();
                    bool found = NavMesh.CalculatePath(job.ProjectedFrom, job.ProjectedTo, -1, path);
                    if (!found || path.status != NavMeshPathStatus.PathComplete)
                    {
                        if (found && path.status == NavMeshPathStatus.PathPartial) _graphPartialSegment++;
                        else _graphInvalidSegment++;
                        _coreGraph = null; return;
                    }
                    var corners = path.corners;
                    if (corners == null || corners.Length < 1 || corners.Length > 128 ||
                        !Finite(corners[0]) || !Finite(corners[corners.Length - 1]) ||
                        (corners[0] - job.ProjectedFrom).sqrMagnitude > .01f ||
                        (corners[corners.Length - 1] - job.ProjectedTo).sqrMagnitude > .01f)
                    { _graphInvalidSegment++; _coreGraph = null; return; }
                    float length = 0;
                    for (int i = 1; i < corners.Length; i++)
                    {
                        if (!Finite(corners[i])) { _graphInvalidSegment++; _coreGraph = null; return; }
                        length += (corners[i] - corners[i - 1]).magnitude;
                        if (!float.IsFinite(length) || length > 80)
                        { _graphLongCorner++; _coreGraph = null; return; }
                    }
                    if (job.Segment == 0) job.VerifiedWaypoints.Add(job.ProjectedFrom);
                    job.VerifiedWaypoints.Add(job.ProjectedTo);
                    job.Segment++;
                    if (job.Segment > job.Chain.Length)
                    {
                        _graphFullyValidated++;
                        if (job.Conditional) _graphConditionalValidated++;
                        if (!job.AnchorOnly && !job.Conditional)
                        {
                            _graphTriggerValidated++;
                            if (job.Priority) ArmGraphApproach(job, now);
                        }
                        _coreGraph = null;
                    }
                    else job.Phase = GraphPhase.ProjectFrom;
                    break;
            }
        }
        catch (Exception ex)
        { _graphFault = true; _coreGraph = null; Warn("Optional independent core graph disabled: " + ex.GetType().Name); }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _graphMaxMs = Math.Max(_graphMaxMs, ms);
            if (GeometryStagePolicy.IsSlow(ms))
            {
                _graphSlow++;
                _nextGeometryStage = now + 15;
                if (_graphSlow >= 3) { _graphFault = true; _coreGraph = null; }
            }
        }
    }

    private static void AdvanceCoreSearch(GraphJob job, AICorePointHolder holder, long started)
    {
        if (!job.Active.HasValue)
        {
            if (!job.Search.BeginNext(out var next)) return;
            job.Active = next; job.NeighborCursor = 0; job.NeighborCount = -1; job.NeighborKind = 0;
        }
        var expected = job.Active.Value;
        var core = holder.GetCorePoint(expected.Id);
        if (core == null || core.Id != expected.Id || core.ConnectionGroupId != job.Group ||
            !AsCoreNode(core).Valid || AsCoreNode(core).Distance(expected) > .25)
        { job.Search.MissingEdge(); job.Search.EndNode(); job.Active = null; return; }
        var neighbors = core.ConnectionsAtNet;
        var ids = core._connectionsAtNetId;
        // If runtime references are absent, original authored directed IDs
        // are an independent graph evidence source, not a game-state write.
        int kind = neighbors != null && neighbors.Count > 0 ? 1 : ids != null && ids.Count > 0 ? 2 : 0;
        if (kind == 0) { job.Search.MissingEdge(); job.Search.EndNode(); job.Active = null; return; }
        int count = kind == 1 ? neighbors!.Count : ids!.Count;
        if (count < 0 || count > 64 || (job.NeighborCount >= 0 && (count != job.NeighborCount || kind != job.NeighborKind)))
        { job.Search.MissingEdge(); job.Search.EndNode(); job.Active = null; return; }
        if (job.NeighborCount < 0 && kind == 2) _graphAuthoredIdNodes++;
        job.NeighborKind = kind;
        job.NeighborCount = count;
        int perSlice = kind == 1 ? 6 : 2;
        for (int i = 0; i < perSlice && job.NeighborCursor < count; i++)
        {
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > .8) return;
            int index = job.NeighborCursor++;
            var next = kind == 1 ? neighbors![index] : holder.GetCorePoint(ids![index]);
            if (next == null || next.ConnectionGroupId != job.Group || (kind == 2 && next.Id != ids![index]))
            { job.Search.MissingEdge(); continue; }
            job.Search.AddNeighbor(AsCoreNode(next));
            if (job.Search.Result != CoreRouteResult.Searching) return;
        }
        if (job.NeighborCursor >= count) { job.Search.EndNode(); job.Active = null; }
    }

    private static void ResetCoreGraph()
    {
        _coreGraph = null; _graphTurn = true; _graphFault = false; _graphMaxMs = 0;
        ResetGraphApproach();
        _graphPriorityJobs = _graphDiagnosticJobs = _graphPriorityQueries = _graphDiagnosticQueries =
            _graphFilteredEdges = _graphFilteredResults = _graphLongProjected = _graphLongCorner =
            _graphQuotaBlocked = _graphStalePriority = _graphTargetChanged = 0;
        _graphQueued = _graphBusy = _graphExpired = _graphMissing = _graphBudget = _graphNoPath = _graphFound =
            _graphFoundWithIntent = _graphTotalNodes = _graphMaxNodes = _graphExpanded = _graphEdges = _graphValidated =
            _graphFullyValidated = _graphTriggerValidated = _graphConditionalValidated = _graphValidationBudget =
            _graphProjectionFailure = _graphPartialSegment = _graphInvalidSegment = _graphSlow = 0;
    }
    private static void ReportCoreGraph()
    {
        ReportGraphApproach();
        Info($"[GraphPolicy260P10] priority jobs={_graphPriorityJobs}; diagnostic jobs={_graphDiagnosticJobs}; priority queries={_graphPriorityQueries}; diagnostic queries={_graphDiagnosticQueries}; filtered authored edges={_graphFilteredEdges}; policy-filtered searches={_graphFilteredResults}; long projected segment={_graphLongProjected}; long actual corner length={_graphLongCorner}; quota blocked={_graphQuotaBlocked}; stale priority job={_graphStalePriority}; changed live target={_graphTargetChanged}");
        Info($"[CoreGraph260P6] queued={_graphQueued}; busy={_graphBusy}; expired={_graphExpired}; incomplete={_graphMissing}; budget={_graphBudget}; graph no path={_graphNoPath}; own graph chains found={_graphFound}; with own intent={_graphFoundWithIntent}; total chain nodes={_graphTotalNodes}; max chain nodes={_graphMaxNodes}; expanded={_graphExpanded}; edges considered={_graphEdges}; authored ID fallback nodes={_graphAuthoredIdNodes}; segment queries={_graphValidated}; full chains verified={_graphFullyValidated}; regular trigger chains verified={_graphTriggerValidated}; conditional chains verified={_graphConditionalValidated}; validation budget={_graphValidationBudget}; projection failures={_graphProjectionFailure}; partial segments={_graphPartialSegment}; invalid segments={_graphInvalidSegment}; slow slices={_graphSlow}; max ms={_graphMaxMs:F3}; fault={_graphFault}; no permission inferred=True");
    }
}
