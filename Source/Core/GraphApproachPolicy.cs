using System;

namespace LivingTarkov.Core;

public enum ExitPermission { Unknown, Denied, Eligible }

public static class GraphApproachPolicy
{
    public static bool MayUsePersonalExit(ExitPermission permission, bool liveRegular, bool freshIntent) =>
        permission == ExitPermission.Eligible && liveRegular && freshIntent;

    public static bool CanBindImmediate(bool accepted, bool preflightEmpty, bool nonzeroIdentity, float squaredTargetDifference) =>
        accepted && preflightEmpty && nonzeroIdentity && float.IsFinite(squaredTargetDifference) &&
        squaredTargetDifference >= 0 && squaredTargetDifference <= .01f;

    public static bool FreshIntent(double now, double expires, double inventoryAt, bool enabled, bool overflow, double remaining) =>
        enabled && !overflow && double.IsFinite(now) && double.IsFinite(expires) && expires > now &&
        double.IsFinite(inventoryAt) && inventoryAt > 0 && now >= inventoryAt && now - inventoryAt <= 60 &&
        double.IsFinite(remaining) && remaining >= 300;

    public static bool CanRevalidateSegment(float squaredAnchorDifference, float anchorVerticalDifference,
        float squaredTargetDistance, float targetVerticalDifference) =>
        CanRejoin(squaredAnchorDifference, anchorVerticalDifference) &&
        float.IsFinite(squaredTargetDistance) && squaredTargetDistance > 2.25f && squaredTargetDistance <= 6400 &&
        float.IsFinite(targetVerticalDifference) && Math.Abs(targetVerticalDifference) <= 1.5f;

    public static bool ConfirmRequestArrival(int pendingGeneration, int reachedGeneration, bool observedRequestIdentity,
        bool validArrival, float squaredDistance) =>
        pendingGeneration > 0 && pendingGeneration == reachedGeneration && observedRequestIdentity && validArrival &&
        float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 2.25f;

    public static bool MayCache(bool allSegmentsVerified, bool regularPhysicalExit,
        bool verifiedIdentity, bool permittedBudget) =>
        allSegmentsVerified && regularPhysicalExit && verifiedIdentity && permittedBudget;

    public static bool CanRejoin(float squaredDistance, float verticalDifference) =>
        float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 4 &&
        float.IsFinite(verticalDifference) && Math.Abs(verticalDifference) <= 1.2f;

    public static bool CanProbeConnector(float squaredDistance, float verticalDifference) =>
        float.IsFinite(squaredDistance) && squaredDistance >= 2.25f && squaredDistance <= 400 &&
        float.IsFinite(verticalDifference) && Math.Abs(verticalDifference) <= 1.5f;

    // Prefer bounded graph segments over a long blocking direct mesh probe.
    public static bool AllowDirectProbe(float squaredDistance) =>
        float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 6400;

    public static bool MayArm(bool allSegmentsVerified, bool regularPhysicalExit, bool activeIntent,
        bool verifiedIdentity, bool permittedBudget) =>
        allSegmentsVerified && regularPhysicalExit && activeIntent && verifiedIdentity && permittedBudget;

    public static bool MayRequestConnectedWaypoint(bool activeIntent, bool nativeFree,
        bool notRejected, bool freshlyVerifiedConnector, float squaredOriginDifference) =>
        activeIntent && nativeFree && notRejected && (freshlyVerifiedConnector ||
            (float.IsFinite(squaredOriginDifference) && squaredOriginDifference >= 0 && squaredOriginDifference <= 4));

    public static bool MayRequestWaypoint(bool quietNativeState, bool solo, bool nativeFree, bool activeIntent,
        bool notRejected, float squaredOriginDifference) => quietNativeState && solo && nativeFree && activeIntent &&
        notRejected && float.IsFinite(squaredOriginDifference) && squaredOriginDifference >= 0 && squaredOriginDifference <= 4;
}
