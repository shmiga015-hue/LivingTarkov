#nullable enable
using System;
using System.Diagnostics;
using EFT;
using UnityEngine;
using NativePoints = Il2CppSystem.Collections.Generic.List<AILootPoint>;

namespace LivingTarkov.Core;

public static partial class TacticalIntegration
{
    private static readonly AssignedPoiIndex MapPoiIndex = new();
    private const int MapPoiReadLimit = 8192;
    private static IntPtr _mapSimplePointer, _mapContainerPointer;
    private static int _mapSimpleCount, _mapContainerCount, _mapSimpleCursor, _mapContainerCursor;
    private static bool _mapIdentityKnown, _mapIndexFault, _mapAlternate;
    private static int _mapIndexSamples, _mapIndexReads, _mapIndexResets, _mapIndexYield;
    private static int _mapIndexQueries, _mapIndexMatches, _mapIndexPoints, _mapIndexStale, _mapIndexSelected;
    private static int _assignedCenterQueries, _assignedCenterRead, _assignedCenterSelected;

    private static bool MapIdentityMatches(NativePoints? simple, NativePoints? containers) =>
        _mapIdentityKnown && (simple?.Pointer ?? IntPtr.Zero) == _mapSimplePointer &&
        (containers?.Pointer ?? IntPtr.Zero) == _mapContainerPointer &&
        (simple?.Count ?? 0) == _mapSimpleCount && (containers?.Count ?? 0) == _mapContainerCount;

    // Incremental indexing of the game's two direct authored collections.
    // Called only on the existing sparse loot-grid sample, not every frame.
    private static void SampleAssignedPoiIndex(BotOwner bot)
    {
        if (_mapIndexFault || !JourneysEnabled) return;
        try
        {
            var patrols = bot.BotsController?.CoversData?.Patrols;
            if (patrols == null) return;
            var simple = patrols.SimpleLootPoints;
            var containers = patrols.ContainerLootPoints;
            if (!MapIdentityMatches(simple, containers))
            {
                MapPoiIndex.Clear();
                _mapSimpleCursor = _mapContainerCursor = 0;
                _mapSimplePointer = simple?.Pointer ?? IntPtr.Zero;
                _mapContainerPointer = containers?.Pointer ?? IntPtr.Zero;
                _mapSimpleCount = simple?.Count ?? 0;
                _mapContainerCount = containers?.Count ?? 0;
                _mapIdentityKnown = true;
                _mapIndexResets++;
            }
            int simpleLimit = Math.Min(MapPoiReadLimit / 2, _mapSimpleCount);
            int containerLimit = Math.Min(MapPoiReadLimit / 2, _mapContainerCount);
            if (_mapSimpleCursor >= simpleLimit && _mapContainerCursor >= containerLimit) return;

            _mapIndexSamples++;
            long started = Stopwatch.GetTimestamp();
            int limit = LowImpact ? 32 : 64;
            for (int i = 0; i < limit; i++)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > (LowImpact ? .4 : .65))
                {
                    _mapIndexYield++;
                    break;
                }
                bool canSimple = simple != null && _mapSimpleCursor < simpleLimit;
                bool canContainer = containers != null && _mapContainerCursor < containerLimit;
                if (!canSimple && !canContainer) break;
                bool useContainer = canContainer && (!canSimple || _mapAlternate);
                _mapAlternate = !_mapAlternate;
                int index = useContainer ? _mapContainerCursor++ : _mapSimpleCursor++;
                var point = useContainer ? containers![index] : simple![index];
                _mapIndexReads++;
                if (point != null)
                    MapPoiIndex.TryAdd(point.ClusterId, new PoiLocator(useContainer, index, point.Id));
            }
        }
        catch (Exception ex)
        {
            _mapIndexFault = true;
            MapPoiIndex.Clear();
            Warn("Optional map POI index disabled this raid: " + ex.GetType().Name);
        }
    }

    // A verified current assignment remains mandatory. This alternative
    // collection is useful even if the cluster's own list isn't restored.
    // It does not relax identity, item availability, or native ownership.
    private static void ConsiderIndexedAssignedPoints(BotOwner bot, BotState state, Vector3 origin,
        int assignedCluster, bool grouped, JourneyTraits traits, long started, ref int pointBudget,
        ref double best, ref Vector3 destination, ref int key)
    {
        _mapIndexQueries++;
        if (_mapIndexFault || pointBudget <= 0) return;
        var patrols = bot.BotsController?.CoversData?.Patrols;
        var simple = patrols?.SimpleLootPoints;
        var containers = patrols?.ContainerLootPoints;
        if (!MapIdentityMatches(simple, containers)) return;
        var entries = MapPoiIndex.ForCluster(assignedCluster);
        if (entries == null || entries.Count == 0) return;
        _mapIndexMatches++;
        int cursor = state.JourneyPoiCursor;
        int count = Math.Min(pointBudget, entries.Count);
        for (int i = 0; i < count; i++)
        {
            if (ApproachBudgetExpired(started))
            {
                _approachBudgetYield++;
                break;
            }
            var locator = entries[JourneyPolicy.RotatingPointIndex(cursor, i, entries.Count)];
            state.JourneyPoiCursor++;
            pointBudget--;
            _mapIndexPoints++;
            _approachPointsRead++;
            var list = locator.Container ? containers : simple;
            if (list == null || locator.Index < 0 || locator.Index >= list.Count)
            {
                _mapIndexStale++;
                continue;
            }
            var point = list[locator.Index];
            if (point == null || point.Id != locator.PointId || point.ClusterId != assignedCluster)
            {
                _mapIndexStale++;
                continue;
            }
            ConsiderApproachPoint(bot, state, origin, assignedCluster, grouped, traits,
                point, ref best, ref destination, ref key);
        }
        if (key >= 0) _mapIndexSelected++;
    }

    // When the direct collections aren't restored, the native assignment
    // center locates a voxel already known to the game. It is never itself
    // used as a destination. Only matching actual authored points qualify.
    private static void ConsiderAssignedCenter(BotOwner bot, BotState state, Vector3 origin,
        AILootPointsCluster assigned, bool grouped, JourneyTraits traits, long started,
        ref int pointBudget, ref double best, ref Vector3 destination, ref int key)
    {
        if (ApproachBudgetExpired(started)) return;
        var center = assigned.CenterPosition;
        if (!Finite(center) || (center - origin).sqrMagnitude > 1024f ||
            Math.Abs(center.y - origin.y) > 3f) return;
        _assignedCenterQueries++;
        var points = GetLiveLootVoxel(bot, center)?.LootPoints;
        if (points == null || points.Count == 0) return;
        int cursor = state.JourneyPoiCursor;
        int total = points.Count;
        int count = Math.Min(Math.Min(8, pointBudget), total);
        for (int i = 0; i < count; i++)
        {
            if (ApproachBudgetExpired(started))
            {
                _approachBudgetYield++;
                break;
            }
            int index = JourneyPolicy.RotatingPointIndex(cursor, i, total);
            state.JourneyPoiCursor++;
            pointBudget--;
            _assignedCenterRead++;
            _approachPointsRead++;
            ConsiderApproachPoint(bot, state, origin, assigned.ClusterId, grouped, traits,
                points[index], ref best, ref destination, ref key);
        }
        if (key >= 0) _assignedCenterSelected++;
    }

    private static void ResetAssignedPoiIndex()
    {
        MapPoiIndex.Clear();
        _mapSimplePointer = _mapContainerPointer = IntPtr.Zero;
        _mapSimpleCount = _mapContainerCount = _mapSimpleCursor = _mapContainerCursor = 0;
        _mapIdentityKnown = _mapIndexFault = _mapAlternate = false;
        _mapIndexSamples = _mapIndexReads = _mapIndexResets = _mapIndexYield = 0;
        _mapIndexQueries = _mapIndexMatches = _mapIndexPoints = _mapIndexStale = _mapIndexSelected = 0;
        _assignedCenterQueries = _assignedCenterRead = _assignedCenterSelected = 0;
    }

    private static void ReportAssignedPoiIndex()
    {
        Info($"[AssignedCenter250P17] queries={_assignedCenterQueries}; points read={_assignedCenterRead}; selected={_assignedCenterSelected}");
        Info($"[MapPoiIndex250P17] samples={_mapIndexSamples}; simple loaded={_mapSimpleCount}; containers loaded={_mapContainerCount}; points inspected={_mapIndexReads}; indexed={MapPoiIndex.Count}; clusters={MapPoiIndex.ClusterCount}; resets={_mapIndexResets}; budget yields={_mapIndexYield}; queries={_mapIndexQueries}; matching lists={_mapIndexMatches}; points read={_mapIndexPoints}; stale locators={_mapIndexStale}; selected={_mapIndexSelected}; fault={_mapIndexFault}");
    }
}
