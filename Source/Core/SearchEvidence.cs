#nullable enable
using System;

namespace LivingTarkov.Core;

// Distinguish a native skipped call from the outcome of a real search.
// A cached target is not evidence of arrival or inventory acquisition.
public enum NativeLootOutcome { Skipped, NoCache, DifferentCache, PreferredCache }

public static class SearchEvidence
{
    public static NativeLootOutcome Classify(bool skipped, int expected, int actual)
    {
        if (expected >= 0 && actual == expected)
            return NativeLootOutcome.PreferredCache;
        if (skipped)
            return NativeLootOutcome.Skipped;
        return actual >= 0 ? NativeLootOutcome.DifferentCache : NativeLootOutcome.NoCache;
    }

    public static bool WithinWindow(double now, double expires) =>
        double.IsFinite(now) && double.IsFinite(expires) && now >= 0 && now < expires;

    public static bool HasQuietApproachWindow(double since, double last, double now) =>
        double.IsFinite(since) && double.IsFinite(last) && double.IsFinite(now) &&
        since > 0 && last >= since && now >= last && now - last <= 18 && now - since >= 30;

    public static bool CanApproachReservation(bool hasCluster, int clusterId, bool activeFlag, bool quietProof) =>
        hasCluster ? clusterId >= 0 && quietProof : !activeFlag;

    public static bool CanProbeExit(double now, double next, int attempts, int limit) =>
        double.IsFinite(now) && double.IsFinite(next) && next >= 0 && now >= next &&
        attempts >= 0 && limit > 0 && attempts < limit;

    public static bool LeaveTimeIsUnavailable(float value) =>
        !float.IsFinite(value) || value == float.MaxValue;
}
