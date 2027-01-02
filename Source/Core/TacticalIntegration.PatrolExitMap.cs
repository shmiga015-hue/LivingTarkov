#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;

namespace LivingTarkov.Core;

public static partial class TacticalIntegration
{
    private const int PatrolExitLimit = 32;
    private static double _nextPatrolExitRead;
    private static int _patrolExitAttempts, _patrolExitComplete, _patrolExitCount = -1;
    private static int _patrolExitLinked, _patrolExitNamedMatches, _patrolExitWithoutCore;
    private static int _patrolExitNull, _patrolExitDuplicateIds, _patrolExitPhysicalCount;
    private static bool _patrolExitFault;
    private static readonly HashSet<string> PhysicalExitNames = new(StringComparer.Ordinal);
    private static readonly HashSet<int> PatrolExitIds = new();

    // AIPatrolsData exposes a direct native collection, independent of the
    // voxel index. A name match is diagnostic only, never a runtime link.
    private static void SamplePatrolExitMap(BotOwner bot, double now)
    {
        if (!PerformanceDiagnostics || _patrolExitFault || now < _nextPatrolExitRead)
            return;
        _nextPatrolExitRead = now + (LowImpact ? 20 : 10);
        _patrolExitAttempts++;
        try
        {
            var data = bot.BotsController?.CoversData?.Patrols?.ExfiltrationPoints;
            var physical = _world?.ExfiltrationController?.ExfiltrationPoints;
            if (data == null || physical == null || data.Count > PatrolExitLimit ||
                physical.Length > PatrolExitLimit)
                return;
            long start = Stopwatch.GetTimestamp();
            PhysicalExitNames.Clear();
            PatrolExitIds.Clear();
            for (int i = 0; i < physical.Length; i++)
            {
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > .7) return;
                string? name = physical[i]?.Settings?.Name;
                if (!string.IsNullOrEmpty(name) && name.Length <= 128) PhysicalExitNames.Add(name);
            }
            int linked = 0, named = 0, noCore = 0, missing = 0, duplicates = 0;
            int count = data.Count;
            for (int i = 0; i < count; i++)
            {
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > .9) return;
                var point = data[i];
                if (point == null) { missing++; continue; }
                if (!PatrolExitIds.Add(point.Id)) duplicates++;
                if (point.ExfiltrationPoint != null) linked++;
                if (point.CorePointInGame == null) noCore++;
                string? name = point.Name;
                if (!string.IsNullOrEmpty(name) && name.Length <= 128 && PhysicalExitNames.Contains(name))
                    named++;
            }
            // Commit only complete snapshots, not partial time-budget yields.
            _patrolExitComplete++;
            _patrolExitCount = count;
            _patrolExitPhysicalCount = physical.Length;
            _patrolExitLinked = linked;
            _patrolExitNamedMatches = named;
            _patrolExitWithoutCore = noCore;
            _patrolExitNull = missing;
            _patrolExitDuplicateIds = duplicates;
        }
        catch (Exception ex)
        {
            _patrolExitFault = true;
            Warn("Patrol exit map observation disabled this raid: " + ex.GetType().Name);
        }
    }

    private static void ResetPatrolExitMap()
    {
        _nextPatrolExitRead = 0;
        _patrolExitAttempts = _patrolExitComplete = 0;
        _patrolExitCount = -1;
        _patrolExitLinked = _patrolExitNamedMatches = _patrolExitWithoutCore = 0;
        _patrolExitNull = _patrolExitDuplicateIds = _patrolExitPhysicalCount = 0;
        _patrolExitFault = false;
        PhysicalExitNames.Clear();
        PatrolExitIds.Clear();
    }

    private static void ReportPatrolExitMap()
    {
        Info($"[PatrolExitMap250P17] attempts={_patrolExitAttempts}; complete samples={_patrolExitComplete}; last direct AI point count={_patrolExitCount}; linked={_patrolExitLinked}; exact physical name matches={_patrolExitNamedMatches}; no core={_patrolExitWithoutCore}; null={_patrolExitNull}; duplicate IDs={_patrolExitDuplicateIds}; physical PMC exits={_patrolExitPhysicalCount}; fault={_patrolExitFault}");
    }
}
