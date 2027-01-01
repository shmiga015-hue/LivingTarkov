using System;
using System.Collections.Generic;

namespace LivingTarkov.Core;

// Pure, bounded policy for fictional NPC scavenging and map exploration.
// No native API access. All actual game actions remain in the adapter.
public enum PoiChoice { Visit, Bypass, Avoid }
public enum JourneyIntent { Explore, Rest, ConsiderExit }

public readonly record struct JourneyTraits(float Curiosity, float Caution, float Greed, float Fatigue);

public static class JourneyPolicy
{
    private static float Unit(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    public static double PoiScore(JourneyTraits traits, float value, float distance, bool visited)
    {
        if (!float.IsFinite(distance) || distance < 0 || !float.IsFinite(value))
            return double.NegativeInfinity;
        return Unit(traits.Curiosity) * .65 + Unit(traits.Greed) * Unit(value) * 1.15
            - Unit(traits.Caution) * distance * .008 - Unit(traits.Fatigue) * distance * .010
            - (visited ? .85 : 0) - distance * .004;
    }

    public static PoiChoice Classify(JourneyTraits traits, float value, float distance, bool visited)
    {
        double score = PoiScore(traits, value, distance, visited);
        return score >= .35 ? PoiChoice.Visit : score >= -.1 ? PoiChoice.Bypass : PoiChoice.Avoid;
    }

    // A location is not an individual container or loose-item point. A
    // familiar cluster has a small novelty cost, not a full repeat penalty.
    // Within the current native assignment, an unobserved point is distinct.
    public static double PointScore(JourneyTraits traits, float value, float distance,
        bool pointObserved, bool familiarCluster, bool assignedCluster)
    {
        double score = PoiScore(traits, value, distance, pointObserved);
        return score - (!pointObserved && familiarCluster && !assignedCluster ? .06 : 0);
    }

    public static PoiChoice ClassifyPoint(JourneyTraits traits, float value, float distance,
        bool pointObserved, bool familiarCluster, bool assignedCluster)
    {
        double score = PointScore(traits, value, distance, pointObserved, familiarCluster, assignedCluster);
        return score >= .35 ? PoiChoice.Visit : score >= -.1 ? PoiChoice.Bypass : PoiChoice.Avoid;
    }

    // A native leader takes precedence over the advisory project leader.
    // A follower, unverified roster, or oversized group is never admitted.
    public static bool CanLeadJourney(int members, bool follower, bool nativeLeaderKnown,
        bool nativeLeaderMatches, bool advisoryRosterValid, bool advisoryLeaderMatches)
    {
        if (members < 1 || members > 8 || follower)
            return false;
        if (members == 1)
            return true;
        return nativeLeaderKnown ? nativeLeaderMatches :
            advisoryRosterValid && advisoryLeaderMatches;
    }

    // Reservations and actual interactions are different. Only a native
    // completion plus recent quiet evidence can relax a stale cluster flag.
    public static bool CompletedReservation(bool hasCluster, bool completed, bool hasPoint,
        bool atPoint, bool quietProof, double quietAge, double sampleAge) =>
        hasCluster && completed && !hasPoint && !atPoint && quietProof &&
        double.IsFinite(quietAge) && quietAge >= 12 &&
        double.IsFinite(sampleAge) && sampleAge >= 0 && sampleAge <= 18;

    // Native requests for another point within the current assignment can
    // prefer one point without abandoning it. Never choose another cluster.
    public static bool CanPreferAssignedPoint(int assignedCluster, int candidateCluster) =>
        assignedCluster >= 0 && assignedCluster == candidateCluster;

    // A native assignment's authored collection may be inspected only
    // when the identity and current list size are consistent.
    public static bool CanReadAssignedPoints(int expected, int actual, bool initialized,
        bool completed, int declaredCount, int actualCount) =>
        CanPreferAssignedPoint(expected, actual) && initialized && !completed &&
        declaredCount > 0 && declaredCount == actualCount;

    // Consecutive bounded slices eventually sample every authored point.
    public static int RotatingPointIndex(int cursor, int offset, int count) =>
        count > 0 && offset >= 0 ? (int)(((long)(cursor & int.MaxValue) + offset) % count) : -1;

    // Native point IDs are in a distinct namespace from cluster IDs.
    public static bool TryPointKey(int id, out int key)
    {
        key = -1;
        if (id < 0 || id > 500000) return false;
        key = 1000000 + id;
        return true;
    }

    public static bool IsLocalPoint(float distance, float verticalDifference, float radius) =>
        float.IsFinite(distance) && float.IsFinite(verticalDifference) && float.IsFinite(radius) &&
        radius >= .5f && radius <= 8 && distance >= .5f && distance <= radius &&
        Math.Abs(verticalDifference) <= 2;

    // A route approach is a different native mechanism from biasing a
    // search sphere. Groups remain close, solo routes are still local.
    public static bool IsApproachPoint(float distance, float verticalDifference, bool grouped) =>
        float.IsFinite(distance) && float.IsFinite(verticalDifference) &&
        distance >= 3 && distance <= (grouped ? 8 : 16) && Math.Abs(verticalDifference) <= 1.8f;

    public static bool GroupApproachDistance(float squaredFromLeader, float squaredFromTarget) =>
        float.IsFinite(squaredFromLeader) && float.IsFinite(squaredFromTarget) &&
        squaredFromLeader >= 0 && squaredFromLeader <= 100 &&
        squaredFromTarget >= 0 && squaredFromTarget <= 196;

    // A shifted search must fit entirely inside the original search sphere.
    public static bool TryNarrowSearch(float radiusSquared, float shift, out float narrowed)
    {
        narrowed = radiusSquared;
        if (!float.IsFinite(radiusSquared) || !float.IsFinite(shift) || radiusSquared < 16 || shift < .5f)
            return false;
        float radius = MathF.Sqrt(radiusSquared);
        if (shift > Math.Min(8, radius * .5f))
            return false;
        float residual = radius - shift;
        narrowed = residual * residual;
        return narrowed >= 4;
    }

    // Only the mod's supplementary exit suggestion is gated. A native exit,
    // a short remaining raid or a wounded NPC is never prevented from leaving.
    public static JourneyIntent Intent(int acquisitions, int destinations, float fullness,
        float fatigue, double elapsed, double remaining, bool nativeWantsExit, bool wounded,
        double collectedValue = 0, double valueTarget = 200000)
    {
        if (nativeWantsExit && (wounded || remaining < 300 ||
                (elapsed >= 360 && acquisitions >= 3 && destinations >= 2 &&
                 (fullness >= .7f || fatigue >= .7f || acquisitions >= 6 ||
                  (double.IsFinite(collectedValue) && double.IsFinite(valueTarget) && valueTarget > 0 && collectedValue >= valueTarget)))))
            return JourneyIntent.ConsiderExit;
        if (wounded || fatigue >= .92f)
            return JourneyIntent.Rest;
        return JourneyIntent.Explore;
    }
}

public sealed class JourneyMemory
{
    private const int Capacity = 16;
    private readonly Queue<int> _visitOrder = new();
    private readonly HashSet<int> _visited = new();
    private readonly HashSet<int> _rewardingLocations = new();
    private const int PointCapacity = 32;
    private readonly Queue<int> _pointOrder = new();
    private readonly HashSet<int> _observedPoints = new();
    private readonly Dictionary<int, double> _retryAfter = new();
    public int RewardingLocations => _rewardingLocations.Count;

    public bool PointObserved(int key) => _observedPoints.Contains(key);

    // Record only an actual native loot-point observation, never a chosen
    // preference. It does not add a distinct destination or rewarding area.
    public bool ObservePoint(int key)
    {
        if (key < 1000000 || key > 1500000 || !_observedPoints.Add(key))
            return false;
        _pointOrder.Enqueue(key);
        if (_pointOrder.Count > PointCapacity)
            _observedPoints.Remove(_pointOrder.Dequeue());
        return true;
    }

    // A preference is not success. A deferred candidate remains a personal
    // memory only; it never alters the game's reservations or native searches.
    public void DeferPreference(int location, double now)
    {
        if (location < 0 || !double.IsFinite(now))
            return;
        if (_retryAfter.Count >= Capacity && !_retryAfter.ContainsKey(location))
        {
            int oldest = -1;
            double earliest = double.PositiveInfinity;
            foreach (var entry in _retryAfter)
                if (entry.Value < earliest)
                {
                    oldest = entry.Key;
                    earliest = entry.Value;
                }
            if (oldest >= 0) _retryAfter.Remove(oldest);
        }
        _retryAfter[location] = now + 90;
    }

    public bool IsDeferred(int location, double now) =>
        double.IsFinite(now) && _retryAfter.TryGetValue(location, out double until) && now < until;

    public void RecordRewardingLocation(int location)
    {
        if (location >= 0 && _rewardingLocations.Count < Capacity && _visited.Contains(location))
            _rewardingLocations.Add(location);
    }
    public int Acquisitions { get; private set; }
    public int DistinctDestinations { get; private set; }
    public double CollectedValue { get; private set; }
    public bool Visited(int id) => _visited.Contains(id);

    public void Visit(int id)
    {
        if (id < 0 || !_visited.Add(id))
            return;
        _visitOrder.Enqueue(id);
        DistinctDestinations = Math.Min(DistinctDestinations + 1, Capacity);
        if (_visitOrder.Count > Capacity) _visited.Remove(_visitOrder.Dequeue());
    }

    public void Acquire(int count, double value = 0)
    {
        if (count <= 0)
            return;
        Acquisitions = Math.Min(10000, Acquisitions + Math.Min(count, 256));
        if (double.IsFinite(value) && value > 0) CollectedValue = Math.Min(1e9, CollectedValue + value);
    }
}

// One credit per verified exit; expiry and attempt caps prevent accumulation.
public sealed class ReplacementBudget
{
    public const int Limit = 16;
    private int _attempts;
    private double _next;
    public int Attempts => _attempts;

    public bool CanRequest(double now, double remaining, int aliveLoadingDelayed, int max,
        bool nativeAllowed, bool busy) =>
        double.IsFinite(now) && double.IsFinite(remaining) && remaining >= 300 &&
        nativeAllowed && !busy && max > 0 && aliveLoadingDelayed >= 0 &&
        aliveLoadingDelayed < max && _attempts < Limit && now >= _next;

    public void RecordRequest(double now)
    {
        _attempts++;
        _next = now + 90;
    }
}
