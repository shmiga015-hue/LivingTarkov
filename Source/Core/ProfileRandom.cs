using System;

namespace LivingTarkov.Core;

/// <summary>
/// Deterministic identity-based variation for simulated NPCs. Neither shared
/// random state nor game services are needed, so this logic is unit-testable.
/// </summary>
internal static class ProfileRandom
{
    private static uint Hash(string profileId)
    {
        uint hash = 2166136261;
        foreach (char character in profileId)
            hash = unchecked((hash ^ character) * 16777619);
        return hash;
    }

    public static uint Seed(string profileId)
    {
        uint hash = Hash(profileId);
        return hash == 0 ? 1u : hash;
    }

    public static int Temperament(string profileId) => (int)(Hash(profileId) % 4);

    public static int PersonaIndex(string profileId, int count)
    {
        uint hash = Seed(profileId) ^ 0x9E3779B9u;
        hash ^= hash >> 16;
        hash = unchecked(hash * 0x7FEB352Du);
        hash ^= hash >> 15;
        hash = unchecked(hash * 0x846CA68Bu);
        hash ^= hash >> 16;
        return (int)(hash % (uint)count);
    }

    // Callers supply a positive maximum. Zero state is normalized to one,
    // preserving the existing sequence for every initialized profile.
    public static int Next(ref uint state, int maximum)
    {
        uint value = state == 0 ? 1u : state;
        value ^= value << 13;
        value ^= value >> 17;
        value ^= value << 5;
        state = value;
        return (int)(value % (uint)maximum);
    }
}
