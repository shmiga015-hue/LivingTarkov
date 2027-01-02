#nullable enable
using System.Collections.Generic;

namespace LivingTarkov.Core;

// Only numeric locators are retained. The live point must be read and
// revalidated before use; no game object or inventory data is retained.
public readonly record struct PoiLocator(bool Container, int Index, int PointId);

public sealed class AssignedPoiIndex
{
    private readonly Dictionary<int, List<PoiLocator>> _clusters = new();
    public const int MaximumPoints = 8192;
    public const int MaximumPerCluster = 64;
    public int Count { get; private set; }
    public int ClusterCount => _clusters.Count;

    public bool TryAdd(int clusterId, PoiLocator locator)
    {
        if (clusterId < 0 || locator.Index < 0 ||
            !JourneyPolicy.TryPointKey(locator.PointId, out _) || Count >= MaximumPoints)
            return false;
        if (!_clusters.TryGetValue(clusterId, out var list))
        {
            list = new List<PoiLocator>(4);
            _clusters.Add(clusterId, list);
        }
        if (list.Count >= MaximumPerCluster) return false;
        foreach (var existing in list)
            if (existing.PointId == locator.PointId) return false;
        list.Add(locator);
        Count++;
        return true;
    }

    public IReadOnlyList<PoiLocator>? ForCluster(int id) =>
        _clusters.TryGetValue(id, out var list) ? list : null;

    public void Clear()
    {
        _clusters.Clear();
        Count = 0;
    }
}
