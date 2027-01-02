using System;

namespace LivingTarkov.Core;

// Native map navigation evidence. These are geometric measurements only,
// never game permission, an extraction command or proof of departure.
public static class ExitPathEvidencePolicy
{
    public static bool PhysicalPresent(bool regular, bool requirementsPending) => regular || requirementsPending;
    public static bool IsInside(float squaredDistanceToTrigger) => float.IsFinite(squaredDistanceToTrigger) &&
        squaredDistanceToTrigger >= 0 && squaredDistanceToTrigger <= .01f;
    public static bool DistinctProjection(float squaredSeparation) => float.IsFinite(squaredSeparation) && squaredSeparation >= .25f;
    public static bool RetryAvailable(int retries) => retries >= 0 && retries < 6;
    public static bool VerifiedCore(float squaredDistance, float heightDifference, int group) =>
        float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 16 &&
        float.IsFinite(heightDifference) && Math.Abs(heightDifference) <= 1.8f && group >= 0;
    public static bool CanFormExitIntent(bool ready, bool ordinary, bool quiet, bool knownNativeState) =>
        ready && ordinary && quiet && knownNativeState;
    public static bool CanOfferExitPlanning(bool activeIntent, bool safeNativeWindow, bool medicineOrReload, bool busy) =>
        activeIntent && safeNativeWindow && !medicineOrReload && !busy;
}
