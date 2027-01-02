#nullable enable
using System;
using System.Diagnostics;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace LivingTarkov.Core;

// Geometry-only observation in small independent stages. Only numeric map
// locators and positions are retained, never Unity collider or player handles.
// This does not authorize or direct an exit; no state is written to the game.
public static partial class TacticalIntegration
{
    private const int GeometryMapLimit = 32;
    private const double GeometryLifetime = 36;
    private readonly record struct GeometryLocator(int Index, IntPtr Identity, Vector3 Center, bool Conditional);
    private sealed class GeometryMap
    {
        public readonly GeometryLocator?[] Points = new GeometryLocator?[GeometryMapLimit];
        public int Count, Cursor, SelectCursor;
        public IntPtr Identity;
        public double RefreshAfter;
        public void Clear() { Array.Clear(Points); Count = Cursor = SelectCursor = 0; Identity = IntPtr.Zero; RefreshAfter = 0; }
    }
    private enum GeometryPhase { Origin, Target, AiAnchor, CoreOrigin, CoreTarget, Path, RetryTarget }
    private sealed class GeometryJob
    {
        public int BotId, RoleIndex, AiCursor;
        public int FromCoreGroup = -1;
        public CoreRouteNode FromCore;
        public string Profile = "";
        public bool Scav, Ready, AnchorOnly, Retried, HasPartialEnd;
        public Vector3 PartialEnd;
        public double Created;
        public GeometryLocator Target;
        public GeometryPhase Phase;
        public Vector3 From, To;
    }
    private static readonly GeometryMap[] GeometryMaps = { new(), new() };
    private static readonly int[] GeometryRoleJobs = new int[3];
    private static GeometryJob? _geometryJob;
    private static bool _geometryFault;
    private static int _geometrySide, _geomDiscovery, _geomUsable, _geomUnavailable, _geomQueue,
        _geomNoCandidate, _geomBusy, _geomTimeout, _geomInvalidated, _geomOrigin, _geomTarget,
        _geomNoProjection, _geomAiPoints, _geomAiNear, _geomAnchorQueries, _geomAnchorComplete,
        _geomPathQueries, _geomComplete, _geomPartial, _geomInvalid, _geomReadyComplete,
        _geomSlow, _geomSlowPaths;
    private static double _nextGeometryStage, _geometryMaxMs;
    private static int _geomGraphFirst, _geomLongDirectSkipped, _geomIntentNoRegular, _geomDirectQuotaBlocked;
    private static int _geomConditionalCached, _geomConditionalPaths, _geomConditionalComplete,
        _geomClosed, _geomBadTrigger, _geomRetries, _geomRetryProjected, _geomRetryComplete,
        _geomEndpointInside, _geomEndpointNear, _geomEndpointFar, _geomEndpointUnknown,
        _geomCoreBoth, _geomCoreSame, _geomCoreDifferent, _geomCoreMissing, _geomIntentComplete, _geomIntentQueued;
    private static float _geomMinimumGap = float.PositiveInfinity, _geomMaximumGap;
    private static double _geomTotalGap;
    private static int _geomGapSamples;


    private static ExfiltrationPoint? GeometryPoint(bool scav, int index, out int count, out IntPtr listIdentity)
    {
        count = 0;
        listIdentity = IntPtr.Zero;
        var controller = _world?.ExfiltrationController;
        if (controller == null) return null;
        if (scav)
        {
            var points = controller.ScavExfiltrationPoints;
            if (points == null) return null;
            count = points.Length; listIdentity = points.Pointer;
            return index >= 0 && index < count ? points[index] : null;
        }
        var pmc = controller.ExfiltrationPoints;
        if (pmc == null) return null;
        count = pmc.Length; listIdentity = pmc.Pointer;
        return index >= 0 && index < count ? pmc[index] : null;
    }

    private static bool GeometryTrigger(ExfiltrationPoint? point, out Collider? trigger, out bool conditional)
    {
        trigger = null;
        conditional = false;
        if (point == null || point.Settings == null) return false;
        var status = point.Status;
        if (!ExitPathEvidencePolicy.PhysicalPresent(status == EExfiltrationStatus.RegularMode,
            status == EExfiltrationStatus.UncompleteRequirements)) return false;
        conditional = status != EExfiltrationStatus.RegularMode || point.HasRequirements;
        trigger = point._collider;
        return trigger != null && trigger.enabled && trigger.gameObject != null && trigger.gameObject.activeInHierarchy;
    }

    private static bool LiveGeometry(GeometryJob job, ExfiltrationPoint? point, out Collider? trigger)
    {
        trigger = null;
        return point != null && point.Pointer == job.Target.Identity &&
            GeometryTrigger(point, out trigger, out bool conditional) && conditional == job.Target.Conditional;
    }

    // At most one map element on each discovery opportunity; no loop through
    // the map or all colliders in a single scheduler visit.
    private static void DiscoverGeometryOne(double now)
    {
        int side = _geometrySide++ & 1;
        var map = GeometryMaps[side];
        if (map.Count > 0 && map.Cursor >= map.Count && now < map.RefreshAfter) return;
        bool scav = side == 0;
        var point = GeometryPoint(scav, map.Cursor, out int count, out var identity);
        if (count < 1 || count > GeometryMapLimit || identity == IntPtr.Zero) { map.Clear(); return; }
        if (map.Identity != identity || map.Count != count)
        {
            map.Clear(); map.Count = count; map.Identity = identity;
            // No second native lookup this stage; first index next visit.
            return;
        }
        if (map.Cursor >= count)
        {
            if (now < map.RefreshAfter) return;
            map.Cursor = 0;
            return;
        }
        int i = map.Cursor++;
        _geomDiscovery++;
        map.Points[i] = null;
        if (GeometryTrigger(point, out var trigger, out bool conditional))
        {
            var center = trigger!.bounds.center;
            string? name = point!.Settings?.Name;
            if (Finite(center) && !string.IsNullOrWhiteSpace(name) && name.Length <= 128)
            { map.Points[i] = new GeometryLocator(i, point.Pointer, center, conditional); _geomUsable++; if (conditional) _geomConditionalCached++; }
            else _geomUnavailable++;
        }
        else
        {
            _geomUnavailable++;
            if (point == null || point.Settings == null || !ExitPathEvidencePolicy.PhysicalPresent(
                point.Status == EExfiltrationStatus.RegularMode, point.Status == EExfiltrationStatus.UncompleteRequirements)) _geomClosed++;
            else _geomBadTrigger++;
        }
        if (map.Cursor >= count) map.RefreshAfter = now + 90;
    }

    private static bool QueueGeometryProbe(BotOwner bot, BotState state, NpcExitSide role, bool ready, double now)
    {
        if (_geometryFault || GeometryStagePolicy.StopPathProbes(_geomSlowPaths) || GeometryStagePolicy.StopGeometry(_geomSlow)) return false;
        if (_geometryJob != null) { _geomBusy++; return false; }
        int roleIndex = role == NpcExitSide.Scav ? 0 : role == NpcExitSide.Usec ? 1 : role == NpcExitSide.Bear ? 2 : -1;
        bool intent = GraphApproachPolicy.FreshIntent(now, state.ExitIntentUntil, state.LastCompleteInventory,
            JourneysEnabled && !_intentFault, state.JourneyEvidenceOverflow, RemainingRaidSeconds(bot)) &&
            IsExitIntentReady(bot, state, now);
        if (roleIndex < 0 || !GeometryStagePolicy.RoleBudgetForIntent(GeometryRoleJobs[roleIndex], intent)) return false;
        var map = GeometryMaps[roleIndex == 0 ? 0 : 1];
        // Inspect only the bounded numeric map cache. Prioritize a regular
        // physical destination for a ready NPC; conditional destinations are
        // still diagnostic and never eligible for an approach.
        GeometryLocator? selected = null;
        if (intent && state.GraphApproach == null)
        {
            var position = bot.Position;
            var traits = GetJourneyTraits(state);
            double best = double.NegativeInfinity;
            if (Finite(position))
            {
                foreach (var candidate in map.Points)
                {
                    if (!candidate.HasValue || candidate.Value.Conditional ||
                        candidate.Value.Index == state.LastIntentExitIndex) continue;
                    var point = candidate.Value;
                    double variation = ((state.RandomState ^ ((uint)point.Index * 2654435761u)) & 1023u) / 1023d;
                    double score = MapExitPolicy.Score((point.Center - position).magnitude, traits, variation);
                    if (score > best) { best = score; selected = point; }
                }
            }
        }
        if (!selected.HasValue && intent)
        { _geomIntentNoRegular++; return false; }
        if (!selected.HasValue)
        {
            for (int i = 0; i < map.Count; i++)
            {
                int index = GeometryStagePolicy.NextIndex(map.SelectCursor++, map.Count);
                if (index >= 0 && map.Points[index].HasValue) { selected = map.Points[index]; break; }
            }
        }
        if (selected.HasValue)
        {
            if (intent) state.LastIntentExitIndex = selected.Value.Index;
            _geometryJob = new GeometryJob { BotId = bot.Id, Profile = state.ProfileId, RoleIndex = roleIndex,
                Scav = roleIndex == 0, Target = selected.Value, Ready = ready, Created = now, Phase = GeometryPhase.Origin };
            GeometryRoleJobs[roleIndex]++; _geomQueue++; if (intent) _geomIntentQueued++;
            return true;
        }
        _geomNoCandidate++;
        return false;
    }

    private static bool QueueExactRosterGeometry(BotOwner bot, BotState state, NpcExitSide role, IntPtr identity, double now)
    {
        if (identity == IntPtr.Zero || _geometryJob != null || _geometryFault ||
            GeometryStagePolicy.StopPathProbes(_geomSlowPaths) || GeometryStagePolicy.StopGeometry(_geomSlow)) return false;
        int roleIndex = role == NpcExitSide.Scav ? 0 : role == NpcExitSide.Usec ? 1 : role == NpcExitSide.Bear ? 2 : -1;
        if (roleIndex < 0 || !GeometryStagePolicy.RoleBudgetForIntent(GeometryRoleJobs[roleIndex], true)) return false;
        foreach (var candidate in GeometryMaps[roleIndex == 0 ? 0 : 1].Points)
        {
            if (!candidate.HasValue || candidate.Value.Identity != identity || candidate.Value.Conditional) continue;
            _geometryJob = new GeometryJob { BotId = bot.Id, Profile = state.ProfileId, RoleIndex = roleIndex,
                Scav = roleIndex == 0, Target = candidate.Value, Ready = true, Created = now, Phase = GeometryPhase.Origin };
            state.LastIntentExitIndex = candidate.Value.Index;
            GeometryRoleJobs[roleIndex]++; _geomQueue++; _geomIntentQueued++;
            return true;
        }
        return false;
    }

    private static void TickIncrementalGeometry(BotOwner bot, BotState state, double now)
    {
        if (!PerformanceDiagnostics || _geometryFault || GeometryStagePolicy.StopGeometry(_geomSlow) || now < _nextGeometryStage) return;
        if (_geometryJob != null && !GeometryStagePolicy.CanAdvance(now, _nextGeometryStage, _geometryJob.Created, GeometryLifetime))
        { _geometryJob = null; _geomTimeout++; }
        // Alternate graph and geometry operations under the same global
        // cadence. A graph expansion never runs in the same visit as a
        // geometry projection or path calculation.
        bool geometryOwnerHere = _geometryJob == null ||
            (_geometryJob.BotId == bot.Id && _geometryJob.Profile == state.ProfileId);
        if (_coreGraph != null && (_graphTurn || !geometryOwnerHere) && !_graphFault)
        {
            _graphTurn = false;
            _nextGeometryStage = now + (LowImpact ? 1.5 : .75);
            TickCoreGraph(bot, now);
            return;
        }
        if (!geometryOwnerHere) return;
        _graphTurn = true;
        bool pathStage = _geometryJob?.Phase == GeometryPhase.Path;
        _nextGeometryStage = now + (LowImpact ? 1.5 : .75);
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (_geometryJob == null) { DiscoverGeometryOne(now); return; }
            var job = _geometryJob;
            switch (job.Phase)
            {
                case GeometryPhase.Origin:
                    var pos = bot.Position;
                    if (!Finite(pos) || !NavMesh.SamplePosition(pos, out var origin, 1.5f, -1) || !Finite(origin.position))
                    { _geomNoProjection++; _geometryJob = null; break; }
                    job.From = origin.position; _geomOrigin++; job.Phase = GeometryPhase.Target; break;
                case GeometryPhase.Target:
                    var point = GeometryPoint(job.Scav, job.Target.Index, out _, out _);
                    if (!LiveGeometry(job, point, out var trigger))
                    { _geomInvalidated++; _geometryJob = null; break; }
                    if (NavMesh.SamplePosition(job.Target.Center, out var target, 3f, -1) && Finite(target.position) &&
                        ExitPathEvidencePolicy.IsInside((trigger!.ClosestPoint(target.position) - target.position).sqrMagnitude))
                    { job.To = target.position; _geomTarget++; job.Phase = GeometryPhase.CoreOrigin; }
                    else { _geomNoProjection++; job.Phase = GeometryPhase.AiAnchor; }
                    break;
                case GeometryPhase.AiAnchor:
                    var ai = bot.BotsController?.CoversData?.Patrols?.ExfiltrationPoints;
                    if (ai == null || ai.Count > GeometryMapLimit || job.AiCursor >= ai.Count)
                    { _geometryJob = null; break; }
                    var authored = ai[job.AiCursor++];
                    _geomAiPoints++;
                    if (authored == null || !Finite(authored.Position) || authored.Position.sqrMagnitude < .01f) break;
                    var current = GeometryPoint(job.Scav, job.Target.Index, out _, out _);
                    if (!LiveGeometry(job, current, out var linkedTrigger))
                    { _geomInvalidated++; _geometryJob = null; break; }
                    if ((linkedTrigger!.ClosestPoint(authored.Position) - authored.Position).sqrMagnitude > 4f) break;
                    _geomAiNear++;
                    if (NavMesh.SamplePosition(authored.Position, out var anchor, 1.5f, -1) && Finite(anchor.position) &&
                        (linkedTrigger.ClosestPoint(anchor.position) - anchor.position).sqrMagnitude <= 4f)
                    { job.AnchorOnly = true; job.To = anchor.position; job.Phase = GeometryPhase.CoreOrigin; }
                    break;
                case GeometryPhase.CoreOrigin:
                    // One bounded authored voxel lookup per stage; no native
                    // pathfinder call or movement command.
                    job.FromCoreGroup = ReadGeometryCoreGroup(bot, job.From, out job.FromCore);
                    job.Phase = GeometryPhase.CoreTarget;
                    break;
                case GeometryPhase.CoreTarget:
                    int targetGroup = ReadGeometryCoreGroup(bot, job.To, out var toCore);
                    if (job.FromCoreGroup < 0 || targetGroup < 0) _geomCoreMissing++;
                    else
                    {
                        _geomCoreBoth++;
                        if (job.FromCoreGroup == targetGroup)
                        {
                            _geomCoreSame++;
                            bool currentIntent = GraphApproachPolicy.FreshIntent(now, state.ExitIntentUntil,
                                state.LastCompleteInventory, JourneysEnabled && !_intentFault,
                                state.JourneyEvidenceOverflow, RemainingRaidSeconds(bot)) && IsExitIntentReady(bot, state, now);
                            var liveTarget = GeometryPoint(job.Scav, job.Target.Index, out _, out _);
                            bool personal = currentIntent && !job.Target.Conditional && !job.AnchorOnly &&
                                LiveGeometry(job, liveTarget, out _) &&
                                ReadExitPermission(bot, state, liveTarget!, now) == ExitPermission.Eligible;
                            if (EnqueueCoreGraph(bot, job.RoleIndex, targetGroup, job.FromCore, toCore, job.From, job.To,
                                job.AnchorOnly, job.Target.Conditional, currentIntent, personal, job.Scav, job.Target, now))
                            {
                                // A validated directed chain replaces the redundant long
                                // one-shot mesh query. Last report contained a 72 ms spike.
                                _geomGraphFirst++;
                                _geometryJob = null;
                                break;
                            }
                        }
                        else _geomCoreDifferent++;
                    }
                    job.Phase = GeometryPhase.Path;
                    break;
                case GeometryPhase.RetryTarget:
                    var retryPoint = GeometryPoint(job.Scav, job.Target.Index, out _, out _);
                    if (!LiveGeometry(job, retryPoint, out var retryTrigger))
                    { _geomInvalidated++; _geometryJob = null; break; }
                    if (!job.HasPartialEnd) { _geometryJob = null; break; }
                    // If the partial path already ended inside the real volume,
                    // ask for a complete path to that exact endpoint. Otherwise
                    // choose the actual nearest face of the trigger, interpolated
                    // toward its center, never a random surrounding point.
                    var edge = retryTrigger!.ClosestPoint(job.PartialEnd);
                    if (!Finite(edge)) { _geometryJob = null; break; }
                    var anchorPoint = ExitPathEvidencePolicy.IsInside((edge - job.PartialEnd).sqrMagnitude)
                        ? job.PartialEnd : Vector3.Lerp(edge, job.Target.Center, .15f);
                    if (!Finite(anchorPoint) || !NavMesh.SamplePosition(anchorPoint, out var retry, 1.5f, -1) ||
                        !Finite(retry.position) || !ExitPathEvidencePolicy.IsInside((retryTrigger.ClosestPoint(retry.position) - retry.position).sqrMagnitude) ||
                        !ExitPathEvidencePolicy.DistinctProjection((retry.position - job.To).sqrMagnitude))
                    { _geometryJob = null; break; }
                    job.To = retry.position; _geomRetryProjected++; job.Phase = GeometryPhase.Path;
                    break;
                case GeometryPhase.Path:
                    var live = GeometryPoint(job.Scav, job.Target.Index, out _, out _);
                    if (!LiveGeometry(job, live, out var liveTrigger))
                    { _geomInvalidated++; _geometryJob = null; break; }
                    if (!GraphApproachPolicy.AllowDirectProbe((job.From - job.To).sqrMagnitude))
                    { _geomLongDirectSkipped++; _geometryJob = null; break; }
                    if (!CanReserveExitQueries(false, 1)) { _geometryJob = null; _geomDirectQuotaBlocked++; break; }
                    if (!ReserveExitPathQuery(now)) break;
                    var path = new NavMeshPath();
                    bool found = NavMesh.CalculatePath(job.From, job.To, -1, path);
                    if (job.AnchorOnly) { _geomAnchorQueries++; if (found && path.status == NavMeshPathStatus.PathComplete) _geomAnchorComplete++; }
                    else
                    {
                        _geomPathQueries++;
                        if (job.Target.Conditional) _geomConditionalPaths++;
                        if (!found || path.status == NavMeshPathStatus.PathInvalid) _geomInvalid++;
                        else if (path.status == NavMeshPathStatus.PathPartial)
                        {
                            _geomPartial++;
                            ObservePartialEndpoint(path, job, liveTrigger!);
                            if (!job.Retried && job.HasPartialEnd && ExitPathEvidencePolicy.RetryAvailable(_geomRetries))
                            {
                                job.Retried = true; _geomRetries++; job.Phase = GeometryPhase.RetryTarget;
                                break;
                            }
                        }
                        else if (path.status == NavMeshPathStatus.PathComplete)
                        {
                            _geomComplete++;
                            if (job.Target.Conditional) _geomConditionalComplete++;
                            else if (job.Ready) _geomReadyComplete++;
                            if (!job.Target.Conditional && state.ExitIntentUntil > now)
                            {
                                _geomIntentComplete++;
                                // The exact personal eligibility probe owns any active approach. This
                                // geometry-only branch must never imply individual authorization.
                            }
                            if (job.Retried) _geomRetryComplete++;
                        }
                    }
                    _geometryJob = null;
                    break;
            }
        }
        catch (Exception ex)
        { _geometryFault = true; _geometryJob = null; Warn("Optional staged exit geometry disabled: " + ex.GetType().Name); }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _geometryMaxMs = Math.Max(_geometryMaxMs, ms);
            if (GeometryStagePolicy.IsSlow(ms))
            {
                _geomSlow++;
                if (pathStage) _geomSlowPaths++;
                _nextGeometryStage = now + (pathStage ? 60 : 8);
            }
        }
    }

    private static int ReadGeometryCoreGroup(BotOwner bot, Vector3 position, out CoreRouteNode routeNode)
    {
        routeNode = default;
        var point = bot.BotsController?.CoversData?.GetVoxelSafe(position, false)?.PointStartSearch;
        var core = point?.CorePointInGame;
        if (point == null || core == null || !Finite(point.Position) ||
            !ExitPathEvidencePolicy.VerifiedCore((point.Position - position).sqrMagnitude, point.Position.y - position.y, core.ConnectionGroupId))
            return -1;
        routeNode = AsCoreNode(core);
        return routeNode.Valid ? core.ConnectionGroupId : -1;
    }

    private static void ObservePartialEndpoint(NavMeshPath path, GeometryJob job, Collider trigger)
    {
        job.HasPartialEnd = false;
        var corners = path.corners;
        if (corners == null || corners.Length < 2 || corners.Length > 256)
        { _geomEndpointUnknown++; return; }
        var end = corners[corners.Length - 1];
        if (!Finite(end)) { _geomEndpointUnknown++; return; }
        var closest = trigger.ClosestPoint(end);
        if (!Finite(closest)) { _geomEndpointUnknown++; return; }
        float squared = (closest - end).sqrMagnitude;
        if (!float.IsFinite(squared) || squared < 0) { _geomEndpointUnknown++; return; }
        float gap = MathF.Sqrt(squared);
        _geomGapSamples++; _geomTotalGap += gap;
        _geomMinimumGap = Math.Min(_geomMinimumGap, gap); _geomMaximumGap = Math.Max(_geomMaximumGap, gap);
        if (ExitPathEvidencePolicy.IsInside(squared)) _geomEndpointInside++;
        else if (gap <= 2) _geomEndpointNear++;
        else _geomEndpointFar++;
        job.PartialEnd = end; job.HasPartialEnd = true;
    }

    private static void ResetIncrementalGeometry()
    {
        ResetCoreGraph();
        ResetExitPermission();
        _geomGraphFirst = _geomLongDirectSkipped = _geomIntentNoRegular = _geomDirectQuotaBlocked = 0;
        foreach (var map in GeometryMaps) map.Clear(); Array.Clear(GeometryRoleJobs);
        _geometryJob = null; _geometryFault = false; _nextGeometryStage = _geometryMaxMs = 0;
        _geomConditionalCached = _geomConditionalPaths = _geomConditionalComplete = _geomClosed = _geomBadTrigger =
            _geomRetries = _geomRetryProjected = _geomRetryComplete = _geomEndpointInside = _geomEndpointNear = _geomEndpointFar =
            _geomEndpointUnknown = _geomCoreBoth = _geomCoreSame = _geomCoreDifferent = _geomCoreMissing = _geomGapSamples = _geomIntentComplete = _geomIntentQueued = 0;
        _geomMinimumGap = float.PositiveInfinity; _geomMaximumGap = 0; _geomTotalGap = 0;
        _geometrySide = _geomDiscovery = _geomUsable = _geomUnavailable = _geomQueue = _geomNoCandidate = _geomBusy =
            _geomTimeout = _geomInvalidated = _geomOrigin = _geomTarget = _geomNoProjection = _geomAiPoints = _geomAiNear =
            _geomAnchorQueries = _geomAnchorComplete = _geomPathQueries = _geomComplete = _geomPartial = _geomInvalid =
            _geomReadyComplete = _geomSlow = _geomSlowPaths = 0;
    }

    private static int CachedGeometryCount(GeometryMap map, bool conditionalOnly = false)
    {
        int found = 0;
        foreach (var point in map.Points) if (point.HasValue && (!conditionalOnly || point.Value.Conditional)) found++;
        return found;
    }

    private static void ReportIncrementalGeometry()
    {
        ReportCoreGraph();
        ReportExitPermission();
        Info($"[ExitGeometry260P7] graph-first jobs={_geomGraphFirst}; long direct probes avoided={_geomLongDirectSkipped}; direct shared quota blocked={_geomDirectQuotaBlocked}; intent no regular target={_geomIntentNoRegular}");
        Info($"[ExitPathDetail260P5] Scav conditional cached={CachedGeometryCount(GeometryMaps[0], true)}; PMC conditional cached={CachedGeometryCount(GeometryMaps[1], true)}; conditional geometry observations={_geomConditionalCached}; conditional path queries={_geomConditionalPaths}; conditional complete={_geomConditionalComplete}; closed or unknown={_geomClosed}; trigger missing={_geomBadTrigger}; retries reserved={_geomRetries}; alternative points projected={_geomRetryProjected}; retry complete={_geomRetryComplete}; partial ends inside trigger={_geomEndpointInside}; gap <=2 game units={_geomEndpointNear}; gap >2={_geomEndpointFar}; unknown end={_geomEndpointUnknown}; gap samples={_geomGapSamples}; min gap={(_geomGapSamples > 0 ? _geomMinimumGap : -1):F2}; mean gap={(_geomGapSamples > 0 ? _geomTotalGap / _geomGapSamples : -1):F2}; max gap={_geomMaximumGap:F2}; native core pairs={_geomCoreBoth}; same connection group={_geomCoreSame}; different group={_geomCoreDifferent}; missing core evidence={_geomCoreMissing}; intent jobs queued={_geomIntentQueued}; geometry complete with intent={_geomIntentComplete}; no permission inferred=True");
        Info($"[ExitGeometry260P4] Scav cached={CachedGeometryCount(GeometryMaps[0])}; PMC cached={CachedGeometryCount(GeometryMaps[1])}; one-point discovery={_geomDiscovery}; usable observations={_geomUsable}; unavailable={_geomUnavailable}; queued={_geomQueue}; no cached candidate={_geomNoCandidate}; busy={_geomBusy}; expired={_geomTimeout}; invalidated={_geomInvalidated}; origins projected={_geomOrigin}; triggers projected={_geomTarget}; projection unavailable={_geomNoProjection}; authored AI point checks={_geomAiPoints}; near AI points={_geomAiNear}; trigger path queries={_geomPathQueries}; complete={_geomComplete}; partial={_geomPartial}; invalid={_geomInvalid}; loot ready and complete={_geomReadyComplete}; anchor-only queries={_geomAnchorQueries}; anchor-only complete={_geomAnchorComplete}; slow stages={_geomSlow}; slow paths={_geomSlowPaths}; maximum stage ms={_geometryMaxMs:F3}; stop geometry={GeometryStagePolicy.StopGeometry(_geomSlow)}; stop paths={GeometryStagePolicy.StopPathProbes(_geomSlowPaths)}; fault={_geometryFault}; no permission inferred=True");
    }
}
