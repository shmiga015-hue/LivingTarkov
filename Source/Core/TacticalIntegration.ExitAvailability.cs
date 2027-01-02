#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;

namespace LivingTarkov.Core;

// The native lookup can fail even when the NPC wants to leave. Distinguish
// map data, link availability, connection-group proximity and exit status.
// Observations never populate the game's exit cache or change exit rules.
public static partial class TacticalIntegration
{
    private const int ExitPointLimit = 128;
    private const int ExitVoxelsPerSlice = 48;
    private static readonly Dictionary<int, AIExfiltrationPoint> ExitPoints = new();
    private static readonly Dictionary<string, int> ExitStatuses = new();
    private static readonly Dictionary<string, int> PhysicalExitStatuses = new();
    private static readonly HashSet<IntPtr> LinkedPhysicalPoints = new();
    private static double _nextIndependentExitSample;
    private static int _exitIndependentSamples, _exitQualifiedSamples, _exitIndependentWants;
    private static int _exitIndependentPolicyReady, _exitUnknownConnection, _physicalLinkedSamples;
    private static int _physicalUnlinkedSamples, _physicalRequirementSamples, _physicalIncomplete;
    private static int _physicalLinkedCompleteScan, _physicalUnlinkedCompleteScan;
    private static double _minNativeLeaveTime, _maxNativeLeaveTime;
    private static int _exitUnavailableLeaveTime;
    private static IntPtr _exitVoxelsIdentity;
    private static int _exitVoxelCount, _exitVoxelCursor, _exitPointCursor, _exitGridPasses, _physicalExitCount;
    private static int _exitAvailabilitySamples, _exitNoKnownPoints, _exitNoLinkedPoints;
    private static int _exitNoConnectedPoints, _exitWithConnectedPoints, _exitPartialScans;
    private static int _exitUnlinkedSamples, _exitMissingCoreSamples, _exitRequirementSamples;
    private static double _nextExitGrid, _nextExitGridRestart, _nearestConnectedExit;
    private static bool _exitGridFault, _exitGridCapped;

    private static void SampleExitGrid(BotOwner bot, double now)
    {
        SamplePatrolExitMap(bot, now);
        if (!ReleaseFeatures.LegacyExitGridDiagnostics || !PerformanceDiagnostics || _exitGridFault || now < _nextExitGrid)
            return;
        _nextExitGrid = now + (LowImpact ? 1 : .5);
        try
        {
            _physicalExitCount = _world?.ExfiltrationController?.ExfiltrationPoints?.Length ?? -1;
            var voxels = bot.BotsController?.CoversData?.VoxelsList;
            if (voxels == null || voxels.Count == 0)
                return;
            int count = voxels.Count;
            if (voxels.Pointer != _exitVoxelsIdentity || count != _exitVoxelCount)
            {
                _exitVoxelCount = count;
                _exitVoxelsIdentity = voxels.Pointer;
                _exitVoxelCursor = _exitPointCursor = _exitGridPasses = 0;
                ExitPoints.Clear();
                _exitGridCapped = false;
            }
            if (_exitVoxelCursor >= count)
            {
                if (_exitGridPasses >= 2)
                {
                    // Recheck for list changes infrequently after the second scan.
                    _nextExitGrid = now + 10;
                    return;
                }
                if (now < _nextExitGridRestart) return;
                _exitVoxelCursor = _exitPointCursor = 0;
                // Keep the prior observed native points during a rescan.
                // Links/status are always read live when sampled.
            }

            long started = Stopwatch.GetTimestamp();
            for (int i = 0; i < ExitVoxelsPerSlice && _exitVoxelCursor < count; i++)
            {
                if (i > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds > .4)
                    break;
                var points = voxels[_exitVoxelCursor]?.ExfiltrationPoints;
                if (points == null)
                {
                    _exitVoxelCursor++;
                    _exitPointCursor = 0;
                    continue;
                }
                int pointCount = points.Count;
                if (pointCount > ExitPointLimit) _exitGridCapped = true;
                while (_exitPointCursor < Math.Min(pointCount, ExitPointLimit))
                {
                    if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > .6)
                    {
                        // Resume within this voxel on the next slice.
                        return;
                    }
                    var point = points[_exitPointCursor++];
                    if (point == null || point.Id < 0) continue;
                    if (ExitPoints.Count >= ExitPointLimit && !ExitPoints.ContainsKey(point.Id))
                    {
                        _exitGridCapped = true;
                        continue;
                    }
                    ExitPoints[point.Id] = point;
                }
                _exitVoxelCursor++;
                _exitPointCursor = 0;
            }
            if (_exitVoxelCursor >= count)
            {
                _exitGridPasses++;
                _nextExitGridRestart = now + 90;
            }
        }
        catch (Exception ex)
        {
            _exitGridFault = true;
            Warn("Exit map observation disabled this raid: " + ex.GetType().Name);
        }
    }

    private static void ObserveIndependentExitSample(BotOwner bot, BotState state, double now, bool wantsExit)
    {
        // Independent of native desire: only diagnostics. Do not call the
        // native target search, change the timer or create an objective.
        if (!PerformanceDiagnostics || _exitGridFault || now < _nextIndependentExitSample ||
            now < state.NextExitAvailabilitySample || !OrdinaryRole(bot.Role))
            return;
        _nextIndependentExitSample = now + (LowImpact ? 12 : 8);
        state.NextExitAvailabilitySample = now + 45;
        try
        {
            _exitIndependentSamples++;
            if (wantsExit) _exitIndependentWants++;
            if (SuggestJourneyExit(bot, state, now, true)) _exitIndependentPolicyReady++;
            float? leaveTime = bot.Exfiltration?.LeaveTime;
            if (!leaveTime.HasValue || SearchEvidence.LeaveTimeIsUnavailable(leaveTime.Value))
                _exitUnavailableLeaveTime++;
            else
            {
                // Raw native value only. Its clock/time origin is not assumed.
                _minNativeLeaveTime = Math.Min(_minNativeLeaveTime, leaveTime.Value);
                _maxNativeLeaveTime = Math.Max(_maxNativeLeaveTime, leaveTime.Value);
            }
            if (ReleaseFeatures.LegacyExitGridDiagnostics) ObserveExitAvailability(bot, qualified: false);
        }
        catch (Exception ex)
        {
            _exitGridFault = true;
            Warn("Independent exit observation disabled this raid: " + ex.GetType().Name);
        }
    }

    private static void CountExitStatus(Dictionary<string, int> counts, string status)
    {
        if (counts.TryGetValue(status, out int occurrences))
            counts[status] = occurrences + 1;
        else if (counts.Count < 16)
            counts.Add(status, 1);
    }

    private static void ObserveExitAvailability(BotOwner bot, bool qualified = true)
    {
        if (_exitGridFault || !PerformanceDiagnostics) return;
        try
        {
            _exitAvailabilitySamples++;
            if (qualified) _exitQualifiedSamples++;
            LinkedPhysicalPoints.Clear();
            var exits = _world?.ExfiltrationController?.ExfiltrationPoints;
            _physicalExitCount = exits?.Length ?? -1;
            if (_exitGridPasses == 0 || _exitGridCapped) _exitPartialScans++;
            if (ExitPoints.Count == 0) _exitNoKnownPoints++;
            bool linked = false, connected = false;
            int connection = bot.Covers?.ConnectionGroupId ?? -1;
            if (connection < 0) _exitUnknownConnection++;
            var origin = bot.Position;
            long started = Stopwatch.GetTimestamp();
            foreach (var point in ExitPoints.Values)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > .7)
                {
                    // Incomplete samples are not evidence of absence.
                    _exitPartialScans++;
                    return;
                }
                var exit = point.ExfiltrationPoint;
                if (exit == null) { _exitUnlinkedSamples++; continue; }
                linked = true;
                LinkedPhysicalPoints.Add(exit.Pointer);
                CountExitStatus(ExitStatuses, exit.Status.ToString());
                if (exit.HasRequirements) _exitRequirementSamples++;
                var core = point.CorePointInGame;
                if (core == null) { _exitMissingCoreSamples++; continue; }
                if (connection < 0 || core.ConnectionGroupId != connection ||
                    !Finite(origin) || !Finite(point.Position))
                    continue;
                connected = true;
                // Same graph group and straight-line distance are not proof
                // that the path or entry requirements of this NPC are valid.
                _nearestConnectedExit = Math.Min(_nearestConnectedExit, (point.Position - origin).magnitude);
            }
            if (!linked) _exitNoLinkedPoints++;
            else if (!connected) _exitNoConnectedPoints++;
            else _exitWithConnectedPoints++;

            // Compare native AI point links with the physical PMC exit list.
            // Absence of a link in a partial scan is not proof of no link.
            if (exits == null) { _physicalIncomplete++; return; }
            if (exits.Length > 32) _physicalIncomplete++;
            for (int i = 0; i < Math.Min(exits.Length, 32); i++)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > .9)
                {
                    _physicalIncomplete++;
                    return;
                }
                var physical = exits[i];
                if (physical == null) continue;
                bool hasObservedLink = LinkedPhysicalPoints.Contains(physical.Pointer);
                if (hasObservedLink) _physicalLinkedSamples++;
                else _physicalUnlinkedSamples++;
                if (_exitGridPasses > 0 && !_exitGridCapped)
                {
                    if (hasObservedLink) _physicalLinkedCompleteScan++;
                    else _physicalUnlinkedCompleteScan++;
                }
                CountExitStatus(PhysicalExitStatuses, physical.Status.ToString());
                if (physical.HasRequirements) _physicalRequirementSamples++;
            }
        }
        catch (Exception ex)
        {
            _exitGridFault = true;
            Warn("Exit availability observation disabled this raid: " + ex.GetType().Name);
        }
    }

    private static void ResetExitAvailability()
    {
        ResetPatrolExitMap();
        ResetPhysicalExitProbe();
        _exitUnavailableLeaveTime = 0;
        ExitPoints.Clear();
        ExitStatuses.Clear();
        PhysicalExitStatuses.Clear();
        LinkedPhysicalPoints.Clear();
        _nextIndependentExitSample = 0;
        _exitIndependentSamples = _exitQualifiedSamples = _exitIndependentWants = 0;
        _exitIndependentPolicyReady = _exitUnknownConnection = _physicalLinkedSamples = 0;
        _physicalUnlinkedSamples = _physicalRequirementSamples = _physicalIncomplete = 0;
        _physicalLinkedCompleteScan = _physicalUnlinkedCompleteScan = 0;
        _minNativeLeaveTime = double.PositiveInfinity;
        _maxNativeLeaveTime = double.NegativeInfinity;
        _exitVoxelsIdentity = IntPtr.Zero;
        _exitVoxelCount = _exitVoxelCursor = _exitPointCursor = _exitGridPasses = 0;
        _physicalExitCount = -1;
        _exitAvailabilitySamples = _exitNoKnownPoints = _exitNoLinkedPoints = 0;
        _exitNoConnectedPoints = _exitWithConnectedPoints = _exitPartialScans = 0;
        _exitUnlinkedSamples = _exitMissingCoreSamples = _exitRequirementSamples = 0;
        _nextExitGrid = _nextExitGridRestart = 0;
        _nearestConnectedExit = double.PositiveInfinity;
        _exitGridFault = _exitGridCapped = false;
    }

    private static void ReportExitAvailability()
    {
        string nearest = double.IsFinite(_nearestConnectedExit) ? _nearestConnectedExit.ToString("F1") : "unknown";
        string leaveTime = double.IsFinite(_minNativeLeaveTime) && double.IsFinite(_maxNativeLeaveTime)
            ? $"{_minNativeLeaveTime:F1}..{_maxNativeLeaveTime:F1}" : "unknown";
        Info($"[ExitIndependent250P17] independent PMC samples={_exitIndependentSamples}; policy-qualified samples={_exitQualifiedSamples}; independent native wants={_exitIndependentWants}; hypothetical policy ready={_exitIndependentPolicyReady}; raw native leave time range={leaveTime}; unavailable or maximum float samples={_exitUnavailableLeaveTime}; unknown graph connection={_exitUnknownConnection}");
        ReportPatrolExitMap();
        ReportPhysicalExitProbe();
        Info($"[PhysicalExitLinks250P17] linked physical samples={_physicalLinkedSamples}; no observed link samples={_physicalUnlinkedSamples}; full-scan linked={_physicalLinkedCompleteScan}; full-scan no observed link={_physicalUnlinkedCompleteScan}; requirements samples={_physicalRequirementSamples}; incomplete physical samples={_physicalIncomplete}; physical statuses={string.Join(", ", PhysicalExitStatuses)}");
        Info($"[ExitMap250P17] voxels={_exitVoxelCount}; cursor={_exitVoxelCursor}; scan passes={_exitGridPasses}; AI points observed={ExitPoints.Count}; physical PMC exits={_physicalExitCount}; capped={_exitGridCapped}; fault={_exitGridFault}");
        Info($"[ExitAvailability250P17] samples={_exitAvailabilitySamples}; no observed points={_exitNoKnownPoints}; no linked points={_exitNoLinkedPoints}; no same graph group={_exitNoConnectedPoints}; same graph group={_exitWithConnectedPoints}; partial scans or samples={_exitPartialScans}; unlinked point samples={_exitUnlinkedSamples}; missing core samples={_exitMissingCoreSamples}; requirements samples={_exitRequirementSamples}; nearest connected straight-line metres={nearest}; statuses={string.Join(", ", ExitStatuses)}");
    }
}
