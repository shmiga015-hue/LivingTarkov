#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using Il2CppInterop.Runtime;
using BotCurrentTactic = global::BotsGroup.BotCurrentTactic;

namespace LivingTarkov.Core;
// Deterministic per-profile traits and personality bookkeeping.
public static partial class TacticalIntegration
{

    private static PersonalityMetrics Personality(BotState state) => Personalities[state.Character];
    // Local, deterministic state per profile; does not depend on other NPCs' updates.
    private static uint ProfileSeed(string profileId) => ProfileRandom.Seed(profileId);

    private static int Roll(BotState state, int maximum) => ProfileRandom.Next(ref state.RandomState, maximum);

    private static int RoleIndex(WildSpawnType r) => r == WildSpawnType.pmcUSEC ? 1 : r == WildSpawnType.pmcBEAR ? 2 : 0;
    private static RoleMetrics Metrics(BotState state) => RoleCounters[state.RoleIndex];
    private static Traits TraitsFor(BotState state)
    {
        var t = TemperamentTraits[state.Character];
        // Ordinary Scavs and PMCs use distinct pacing, independent of aim/damage.
        t = state.RoleIndex == 0 ? new Traits(t.ThinkDelay + 1.5, Math.Max(8, t.IdleDelay - 2), t.RestDelay + 4, Math.Max(4, t.PreferredStep - 1)) : new Traits(Math.Max(5, t.ThinkDelay - 0.5), t.IdleDelay + 2, t.RestDelay, Math.Min(14, t.PreferredStep + 1));
        if (!AiPersona)
            return t;
        var p = Policy(state);
        return new Traits(Math.Clamp(t.ThinkDelay * p.Think, 5, 18), Math.Clamp(t.IdleDelay * p.Idle, 8, 28), Math.Clamp(t.RestDelay * p.Rest, 15, 65), Math.Clamp(t.PreferredStep * p.Step, 4f, 14f));
    }
    private static Archetype ArchetypeFor(string profile) => (Archetype)ProfileRandom.PersonaIndex(profile, AiPolicies.Length);

    private static PersonaPolicy Policy(BotState state) => AiPolicies[(int)state.AiArchetype];
    private static AiPersonaCounts AC(BotState state) => AiCounts[(int)state.AiArchetype];

    // Stable variation for a profile, with no background computation or RNG state.
    internal static int Temperament(string profileId) => ProfileRandom.Temperament(profileId);

    private static void Adapt(BotState state, double now)
    {
        state.Adaptation = Math.Min(3, state.Adaptation + 1);
        state.NextAdaptationDecay = now + 90;
        Personality(state).Adapted++;
    }
    private static SquadStyle StyleFor(string profile) => AiPersona ? ArchetypeFor(profile) switch
    {
        Archetype.Cautious or Archetype.Rookie => SquadStyle.Guarded,
        Archetype.Aggressor or Archetype.Veteran => SquadStyle.Mobile,
        _ => SquadStyle.Balanced
    } : Temperament(profile) switch
    {
        0 => SquadStyle.Guarded,
        3 => SquadStyle.Mobile,
        _ => SquadStyle.Balanced
    };
}
