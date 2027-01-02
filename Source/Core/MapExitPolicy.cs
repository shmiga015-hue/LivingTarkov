using System;

namespace LivingTarkov.Core;

public enum NpcExitSide { Scav, Usec, Bear, Unsupported }
public enum ExitEntryEvidence { Missing, Profile, Spawn, Conflict, Owner, CapturedSpawn }

/// <summary>Pure selection policy for virtual characters. A candidate is not
/// extraction permission or a command to move.</summary>
public static class MapExitPolicy
{
    private static bool ValidEntry(string? entry) =>
        !string.IsNullOrWhiteSpace(entry) && entry.Length <= 128;

    public static bool SideMatches(NpcExitSide role, NpcExitSide profile) =>
        role != NpcExitSide.Unsupported && role == profile;

    public static ExitEntryEvidence EntryEvidence(string? profileEntry, string? actualSpawnEntry)
    {
        bool profileKnown = ValidEntry(profileEntry);
        bool spawnKnown = ValidEntry(actualSpawnEntry);
        if (profileKnown && spawnKnown && !string.Equals(profileEntry, actualSpawnEntry, StringComparison.Ordinal))
            return ExitEntryEvidence.Conflict;
        return profileKnown ? ExitEntryEvidence.Profile :
            spawnKnown ? ExitEntryEvidence.Spawn : ExitEntryEvidence.Missing;
    }

    // Four native evidence sources. A nonempty disagreement cannot be
    // repaired by guessing. Preserve the chosen value without changing a profile.
    public static ExitEntryEvidence ResolveEntry(string? profile, string? spawn, string? owner,
        string? captured, out string? value)
    {
        value = null;
        ExitEntryEvidence evidence = ExitEntryEvidence.Missing;
        foreach (var item in new (string? Value, ExitEntryEvidence Kind)[]
        {
            (profile, ExitEntryEvidence.Profile), (spawn, ExitEntryEvidence.Spawn),
            (owner, ExitEntryEvidence.Owner), (captured, ExitEntryEvidence.CapturedSpawn)
        })
        {
            if (!ValidEntry(item.Value)) continue;
            if (value != null && !string.Equals(value, item.Value, StringComparison.Ordinal))
            { value = null; return ExitEntryEvidence.Conflict; }
            if (value == null) { value = item.Value; evidence = item.Kind; }
        }
        return evidence;
    }

    public static bool ExactSpawnGeometry(int recordedCore, int pointCore, float squaredDistance) =>
        recordedCore >= 0 && recordedCore == pointCore && float.IsFinite(squaredDistance) &&
        squaredDistance >= 0 && squaredDistance <= .0625f;

    public static bool ExactSpawnCandidate(int recordedCore, int pointCore, float squaredDistance, string? label) =>
        ExactSpawnGeometry(recordedCore, pointCore, squaredDistance) && ValidEntry(label);

    // Only the optional loot-based plan is gated. Native departures remain
    // untouched, including emergency and late-raid behavior.
    public static bool LootReady(int acquisitions, int rewardingPlaces, float fullness,
        double collectedValue, float greed, double elapsed, double remaining)
    {
        if (acquisitions < 3 || rewardingPlaces < 2 || !double.IsFinite(elapsed) ||
            elapsed < 360 || !double.IsFinite(remaining) || remaining < 300 ||
            !float.IsFinite(fullness) || !float.IsFinite(greed) ||
            !double.IsFinite(collectedValue) || collectedValue < 0)
            return false;
        double target = 100000 + Math.Clamp(greed, 0, 1) * 250000;
        return fullness >= .7f || acquisitions >= 6 || collectedValue >= target;
    }

    // No radius cutoff. Distance is a soft preference; stable per-character
    // variety lets eligible farther exits compete. The game's own path and
    // eligibility checks remain separate.
    public static double Score(float distance, JourneyTraits traits, double variation)
    {
        if (!float.IsFinite(distance) || distance < 0 ||
            !float.IsFinite(traits.Curiosity) || !float.IsFinite(traits.Caution) ||
            !float.IsFinite(traits.Fatigue) || !double.IsFinite(variation))
            return double.NegativeInfinity;
        double cost = .2 + .75 * Math.Clamp(traits.Caution, 0, 1) +
            .45 * Math.Clamp(traits.Fatigue, 0, 1);
        double variety = 20 + 110 * Math.Clamp(traits.Curiosity, 0, 1);
        return -distance * cost + variety * Math.Clamp(variation, 0, 1);
    }

    public static bool RoleBudgetAvailable(NpcExitSide role, int scav, int usec, int bear)
    {
        int count = role switch
        {
            NpcExitSide.Scav => scav,
            NpcExitSide.Usec => usec,
            NpcExitSide.Bear => bear,
            _ => -1
        };
        return count >= 0 && count < 8;
    }

    public static int RankedIndex(int cursor, int count) =>
        cursor < 0 || count < 1 || count > 32 ? -1 : cursor % count;
}
