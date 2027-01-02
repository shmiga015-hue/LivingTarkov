#nullable enable
using System;
using System.Diagnostics;
using EFT;
using UnityEngine;

namespace LivingTarkov.Core;

// Read the game's live local navigation voxel rather than indexing map
// cluster definitions before they have been initialized. No native state
// is changed; the original game's search is still the authority.
public static partial class TacticalIntegration
{
    private static double _nextLootGridSample;
    private static bool _gridSampleFault;
    private static int _gridSamples, _gridMissing, _gridWithPoints, _gridPointsSeen;
    private static int _liveQuerySamples, _liveQueryMissing, _livePointsRead, _livePointsEligible;
    private static int _livePointsSelected, _liveCachedMatches;
    private static int _pointVisits, _newInFamiliarCluster, _knownPointCandidates, _otherNewPointCandidates;

    private static NavGraphVoxelSimple? GetLiveLootVoxel(BotOwner bot, Vector3 origin)
    {
        if (!Finite(origin))
            return null;
        return bot.BotsController?.CoversData?.GetVoxelSafe(origin, false);
    }

    // Independent sparse observation: distinguish data availability from
    // eligibility of a native search. Never scan the entire map.
    private static void SampleLiveLootGrid(BotOwner bot, double now)
    {
        if (_gridSampleFault || now < _nextLootGridSample)
            return;
        _nextLootGridSample = now + (LowImpact ? 4 : 3);
        _gridSamples++;
        SampleAssignedPoiIndex(bot);
        try
        {
            var points = GetLiveLootVoxel(bot, bot.Position)?.LootPoints;
            if (points == null)
            {
                _gridMissing++;
                return;
            }
            int count = points.Count;
            if (count > 0) _gridWithPoints++;
            _gridPointsSeen += Math.Min(count, 4096);
        }
        catch (Exception ex)
        {
            _gridSampleFault = true;
            Warn("Live loot grid observation disabled this raid: " + ex.GetType().Name);
        }
    }

    private static bool TrySelectLivePoi(BotOwner bot, BotState state, Vector3 origin, float radius,
        out Vector3 target, out int pointKey, int assignedCluster = -1)
    {
        target = default;
        pointKey = -1;
        if (!Finite(origin) || !float.IsFinite(radius) || radius < .5f || radius > 8)
            return false;
        _liveQuerySamples++;
        var voxel = GetLiveLootVoxel(bot, origin);
        var points = voxel?.LootPoints;
        if (points == null || points.Count == 0)
        {
            _liveQueryMissing++;
            return false;
        }

        int count = points.Count;
        var traits = GetJourneyTraits(state);
        long began = Stopwatch.GetTimestamp();
        double best = double.NegativeInfinity;
        for (int i = 0; i < Math.Min(16, count); i++)
        {
            if (i > 0 && Stopwatch.GetElapsedTime(began).TotalMilliseconds > (LowImpact ? .5 : .9))
                break;
            if (state.JourneyPoiCursor >= count) state.JourneyPoiCursor = 0;
            var point = points[state.JourneyPoiCursor++];
            _livePointsRead++;
            if (point == null || !JourneyPolicy.TryPointKey(point.Id, out int key))
                continue;
            if (assignedCluster >= 0 && !JourneyPolicy.CanPreferAssignedPoint(assignedCluster, point.ClusterId))
                continue;
            var position = point.Position;
            if (!Finite(position))
                continue;
            float distance = (position - origin).magnitude;
            if (!JourneyPolicy.IsLocalPoint(distance, position.y - origin.y, radius))
                continue;
            // Keep the search inside the caller's own native voxel. The
            // original voxel neighbourhood and native selection rules remain.
            var destinationVoxel = GetLiveLootVoxel(bot, position);
            if (destinationVoxel == null || destinationVoxel.Pointer != voxel!.Pointer)
                continue;
            var looseItem = point.SpawnedItem;
            if (looseItem == null && point.LootableContainer == null)
                continue;
            if (!point.IsFree(bot.Id))
                continue;

            _livePointsEligible++;
            float value = .4f; // neutral interest for an unopened container
            if (looseItem != null)
            {
                double price = BotLootingData.GetLootPrice(looseItem);
                if (double.IsFinite(price) && price >= 0)
                    value = (float)(price / (price + 50000));
            }
            bool pointObserved = state.Journey.PointObserved(key);
            bool familiarCluster = point.ClusterId >= 0 && state.Journey.Visited(point.ClusterId);
            if (pointObserved) _knownPointCandidates++;
            else if (familiarCluster) _newInFamiliarCluster++;
            else _otherNewPointCandidates++;
            _poiConsidered++;
            if (state.Journey.IsDeferred(key, Now))
            {
                _journeyDeferred++;
                continue;
            }
            switch (JourneyPolicy.ClassifyPoint(traits, value, distance, pointObserved, familiarCluster, assignedCluster >= 0))
            {
                case PoiChoice.Avoid: _poiAvoided++; continue;
                case PoiChoice.Bypass: _poiBypasses++; continue;
            }

            _poiVisits++;
            double score = JourneyPolicy.PointScore(traits, value, distance, pointObserved, familiarCluster, assignedCluster >= 0);
            if (score <= best)
                continue;
            best = score;
            target = position;
            pointKey = key;
        }

        if (pointKey < 0)
            return false;
        _livePointsSelected++;
        return true;
    }

    private static void ResetLiveLootGrid()
    {
        _nextLootGridSample = 0;
        _gridSampleFault = false;
        _gridSamples = _gridMissing = _gridWithPoints = _gridPointsSeen = 0;
        _liveQuerySamples = _liveQueryMissing = _livePointsRead = _livePointsEligible = 0;
        _livePointsSelected = _liveCachedMatches = 0;
        _pointVisits = _newInFamiliarCluster = _knownPointCandidates = _otherNewPointCandidates = 0;
    }

    private static void ReportLiveLootGrid()
    {
        Info($"[LiveLoot250P17] grid samples={_gridSamples}; grid missing={_gridMissing}; grids with points={_gridWithPoints}; points in sampled grids={_gridPointsSeen}; candidate queries={_liveQuerySamples}; empty queries={_liveQueryMissing}; points read={_livePointsRead}; eligible points={_livePointsEligible}; selected points={_livePointsSelected}; native cached point matches={_liveCachedMatches}; sample fault={_gridSampleFault}");
        Info($"[PointMemory250P17] observed point visits={_pointVisits}; unobserved points in familiar cluster={_newInFamiliarCluster}; already observed points={_knownPointCandidates}; other unobserved points={_otherNewPointCandidates}");
    }
}
