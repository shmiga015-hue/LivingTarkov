using System;
using System.Collections.Generic;

namespace LivingTarkov.Core;
// World-wide scheduling: independent of the human player and any coordinates.
internal static class WorldBudget
{
    internal static int Slots(bool low) => low ? 2 : 3;
    internal static int SweepSlots(bool low) => Slots(low) - 1;
    internal static double Tick(bool low) => low ? 0.35 : 0.25;
    internal static double QuietInterval(bool low) => low ? 10 : 6;
    internal static double PriorityInterval(bool low) => low ? 1.5 : 0.9;
    internal static double StaleAfter(int population) => Math.Max(90, Math.Clamp(population, 0, 2048) * 1.25);
    internal static double BadFrameMs(int target) => 1000.0 / Math.Clamp(target, 30, 120) * 1.25;
    internal static double GoodFrameMs(int target) => 1000.0 / Math.Clamp(target, 30, 120) * 1.10;
    internal static bool IsPriority(bool hasNativeContact, bool nativePressure, bool pendingLocalTask) => hasNativeContact || nativePressure || pendingLocalTask;
}

// Fixed bound; deduplicate by native bot id. No new entries or LINQ during probing.
internal sealed class BoundedRoster<T>
{
    readonly int max;
    readonly Queue<(int id, T item)> queue;
    readonly HashSet<int> ids;
    internal BoundedRoster(int max)
    {
        this.max = max;
        queue = new(max);
        ids = new(max);
    }

    internal int Count => queue.Count;

    internal bool Offer(int id, T item)
    {
        if (ids.Contains(id))
            return true;
        if (queue.Count >= max)
            return false;
        ids.Add(id);
        queue.Enqueue((id, item));
        return true;
    }

    internal bool Take(out int id, out T item)
    {
        if (queue.TryDequeue(out var pair))
        {
            id = pair.id;
            item = pair.item;
            ids.Remove(id);
            return true;
        }

        id = default;
        item = default!;
        return false;
    }

    internal void Clear()
    {
        queue.Clear();
        ids.Clear();
    }
}
