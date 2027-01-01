namespace LivingTarkov.Core;

// The published milestone includes native audio attention and group chatter.
// Unconfirmed journey, exit, replenishment and extra hearing-query paths stay
// in the development source, never enabled by old preview configuration.
internal static class ReleaseFeatures
{
    internal static bool ExperimentalJourneys => false;
    internal static bool ExperimentalPopulation => false;
    internal static bool SupplementalObjectives => false;
    internal static bool SupplementalHearingQueries => false;
    internal static bool AudioAttentionDefault => true;
}
