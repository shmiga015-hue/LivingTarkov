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
// BepInEx configuration binding; existing section/key names retained.
public static partial class TacticalIntegration
{

    internal static void Bind(ConfigFile config)
    {
        try
        {
            _adaptiveEnabled = config.Bind("Advanced AI", "Adaptive NPC behavior", true, "Bounded native cover, protection, group coordination and adaptive retries. Off restores original AI decisions.");
            _groupLeadership = config.Bind("Advanced AI", "Squad leadership", true, "Elect an advisory leader of existing ordinary NPC groups; preserve native membership and hostility.");
            _coverRecoveryEnabled = config.Bind("Advanced AI", "Tactical movement recovery", true, "Help stationary NPCs move to cover already selected by the game.");
            _aiPersonaEnabled = config.Bind("Advanced AI", "Autonomous personalities", true, "Use individual NPC archetypes for advisory squad leadership.");
            _aiFairEnabled = config.Bind("Advanced AI", "Personal contact guard", true, "Supplementary combat decisions require personal contact or native immediate pressure. Native perception and damage are unchanged.");
            _aiBudgetEnabled = config.Bind("Advanced AI", "Adaptive frame budget", true, "Balanced mode temporarily uses the existing LowImpact tick budget when sustained frame time is high. No bot sleeping.");
            _processingBudget = config.Bind("Advanced AI", "Processing budget", ProcessingBudget.Balanced, "Balanced: up to 3 NPCs per 0.25 sec. LowImpact: up to 2 per 0.35 sec, longer intervals for navigation and fewer hiding tests.");
            _targetFps = config.Bind("Performance", "Target FPS", 60, new ConfigDescription("Adaptive load shedding target; no change to the game's FPS cap.", new AcceptableValueRange<int>(30, 120)));
            _priorityScheduling = config.Bind("Performance", "World activity priority", true, "Prioritize NPCs with native activity anywhere on the map; preserve round-robin discovery. No distance-to-player culling.");
            BindHuman(config);
            if (ReleaseFeatures.ExperimentalJourneys) BindJourneys(config);
            if (ReleaseFeatures.ExperimentalActionAudio) BindGameSounds(config);
            BindNativePace(config);
            _performanceDiagnostics = config.Bind("Performance", "Raid performance summary", false, "One aggregate timing summary at raid close. No extra files, no continuous logging.");
        }
        catch (Exception ex)
        {
            Warn("Advanced AI config skipped: " + ex.GetType().Name);
        }
    }
}
