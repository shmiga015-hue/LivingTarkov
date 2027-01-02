namespace LivingTarkov.Core;

// Scope 1.3: retired experiments are archived in source, not active.
// Optional peaceful loot evidence is opt-in; stock game behavior is untouched.
// Published 2.5.0 is separate.
internal static class ReleaseFeatures
{
    internal static bool ExperimentalJourneys => true;
    internal static bool ExperimentalExitDiagnostics => false;
    internal static bool ExperimentalActionAudio => false;
    internal static bool IndividualGroupConversation => true;
    internal static bool AllowLootEvidence(bool optIn, bool raidSummary) =>
        ExperimentalJourneys && optIn && raidSummary;
    internal static bool ExperimentalIndependentPoi => false;
    internal static bool ExperimentalPopulation => false;
    internal static bool ExperimentalExitMovement => false;
    internal static bool ExperimentalVirtualCueResponse => false;
    internal static bool SupplementalObjectives => false;
    internal static bool SupplementalHearingQueries => false;
    internal static bool AudioAttentionDefault => false;
    internal static bool LegacyExitGridDiagnostics => false;
}
