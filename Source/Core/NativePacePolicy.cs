namespace LivingTarkov.Core;

// Video-game locomotion policy. Only assist a run already selected by the
// original game; never raise speed limits or select a different destination.
public static class NativePacePolicy
{
    public static bool MayRequestRun(bool explicitNativeRun, bool stableEpisode, bool movingOnPath,
        bool nativeAllowsSprint, bool nativeBusy, bool healthKnownAndReady, bool budgetAvailable,
        bool alreadyAttempted, bool alreadySprinting) =>
        explicitNativeRun && stableEpisode && movingOnPath && nativeAllowsSprint && !nativeBusy &&
        healthKnownAndReady && budgetAvailable && !alreadyAttempted && !alreadySprinting;
}
