using System;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFT;
using HarmonyLib;
using LivingTarkov.Core;
using UnityEngine;
using SPTushonka.Reflection.Patching;

namespace LivingTarkov;

[BepInPlugin("com.livingtarkov.localai", "DenMil-LivingTarkov", "2.6.0")]
[BepInDependency("com.sptushonka.core")]
public sealed class LivingTarkovPlugin : BasePlugin
{
    public override void Load()
    {
        TacticalIntegration.Bind(Config);
        new RaidStartPatch().Enable();
        if (ReleaseFeatures.ExperimentalPopulation)
        {
            try { new NativeWaveObservationPatch().Enable(); }
            catch (Exception ex) { Log.LogWarning("Optional wave observation unavailable: " + ex.GetType().Name); }
        }
        if (TacticalIntegration.LegacyLootPreferenceEnabled)
        {
            try { new NativeSimpleLootSearchPatch().Enable(); }
            catch (Exception ex) { Log.LogWarning("Native simple loot observation unavailable: " + ex.GetType().Name); }
            try { new NativePositionLootSearchPatch().Enable(); }
            catch (Exception ex) { Log.LogWarning("Native loot preference unavailable: " + ex.GetType().Name); }
        }
        if (ReleaseFeatures.ExperimentalExitDiagnostics) EnableExitDiagnostics();
        if (TacticalIntegration.GameSoundHooksEnabled)
        {
            ModulePatch[] soundPatches = { new GameAudioScopePatch(), new GamePlaybackPatch(), new NativeHearingReceiptPatch(), new PlayerPointClipPatch(), new PlayerPointBankPatch(), new PlayerInteractionAudioPatch(), new SoundAtPointScopePatch() };
            foreach (var patch in soundPatches)
                try { patch.Enable(); }
                catch (Exception ex) { Log.LogWarning("Optional sound observation unavailable: " + patch.GetType().Name + " " + ex.GetType().Name); }
        }
        TacticalIntegration.Initialize(Log);
    }

    private void EnableExitDiagnostics()
    {
        // Historic per-frame observation hooks are disabled in this preview.
        if (ReleaseFeatures.LegacyExitGridDiagnostics)
        {
            new NativeExitLayerPatch().Enable();
            new NativeExitLeaderPatch().Enable();
        }
        ModulePatch[] patches = { new NativeExitSearchPatch(), new NativeExitNodePatch(), new NativeBotSpawnEntryPatch(),
            new NativeBotBirthPatch(), new NativeBotPreActivatePatch() };
        foreach (var patch in patches)
        {
            try
            {
                patch.Enable();
                if (patch is NativeExitSearchPatch) TacticalIntegration.RecordExitHookInstalled(true);
                if (patch is NativeExitNodePatch) TacticalIntegration.RecordExitHookInstalled(false);
            }
            catch (Exception ex) { Log.LogWarning("Optional exit observation unavailable: " + patch.GetType().Name + " " + ex.GetType().Name); }
        }
    }

}

public sealed class RaidStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted)) ?? throw new MissingMethodException(nameof(GameWorld), nameof(GameWorld.OnGameStarted));
    }

    [PatchPostfix]
    public static void Postfix(GameWorld __instance)
    {
        try
        {
            TacticalIntegration.ProcessWorld(__instance);
        }
        catch (Exception exception)
        {
            BepInEx.Logging.Logger.CreateLogSource("LivingTarkov").LogError(exception);
        }
    }
}

// Observe original wave metadata without modifying the game's arguments.
public sealed class NativeWaveObservationPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BotSpawner), nameof(BotSpawner.ActivateBotsByWave), new[] { typeof(SpawnWave) })
            ?? throw new MissingMethodException(nameof(BotSpawner), nameof(BotSpawner.ActivateBotsByWave));
    }

    [PatchPrefix]
    public static void Prefix(BotSpawner __instance, SpawnWave __0)
    {
        TacticalIntegration.RecordNativeWave(__instance, __0);
    }
}

// Observe the native overload; it retains full ownership of the call.
public sealed class NativeSimpleLootSearchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(PatrolLootPointsData), nameof(PatrolLootPointsData.UpdateFindNextLootPoint),
            new[] { typeof(float), typeof(int) }) ?? throw new MissingMethodException("Native simple loot search");

    [PatchPrefix]
    public static void Prefix() => TacticalIntegration.ObserveSimpleNativeSearch();
}

// Bias a naturally initiated local search, never suppress its original method.
public sealed class NativePositionLootSearchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(PatrolLootPointsData), nameof(PatrolLootPointsData.UpdateFindNextLootPoint),
            new[] { typeof(Vector3), typeof(float), typeof(int) }) ?? throw new MissingMethodException("Native positioned loot search");

    [PatchPrefix]
    public static void Prefix(PatrolLootPointsData __instance, ref Vector3 __0, ref float __1, out int __state) =>
        __state = TacticalIntegration.PreferNativeSearch(__instance, ref __0, ref __1);

    [PatchPostfix]
    public static void Postfix(PatrolLootPointsData __instance, int __state) =>
        TacticalIntegration.ObservePreferredSearchResult(__instance, __state);
}

// All exit hooks are observation-only; the original game result remains intact.
public sealed class NativeExitLayerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ExfiltrationLayer), nameof(ExfiltrationLayer.ShallUseNow), Type.EmptyTypes)
        ?? throw new MissingMethodException("Native exit layer");
    [PatchPostfix]
    public static void Postfix(bool __result) => TacticalIntegration.ObserveExitLayer(__result);
}

public sealed class NativeExitLeaderPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ExfiltrationLayer), nameof(ExfiltrationLayer.GroupLeaderWannaLeave), Type.EmptyTypes)
        ?? throw new MissingMethodException("Native group exit decision");
    [PatchPostfix]
    public static void Postfix(bool __result) => TacticalIntegration.ObserveExitLeader(__result);
}

public sealed class NativeExitSearchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(PatrolExfiltrationPointsData), nameof(PatrolExfiltrationPointsData.UpdateFindNextExfiltrationPoint), Type.EmptyTypes)
        ?? throw new MissingMethodException("Native exit search");
    [PatchPrefix]
    public static void Prefix(PatrolExfiltrationPointsData __instance, out float __state) =>
        __state = TacticalIntegration.ObserveExitSearchStart(__instance);
    [PatchPostfix]
    public static void Postfix(PatrolExfiltrationPointsData __instance, float __state) =>
        TacticalIntegration.ObserveExitSearch(__instance, __state);
}

public sealed class NativeExitNodePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(GoToExfiltrationPointNode), nameof(GoToExfiltrationPointNode.UpdateNodeByBrain),
            new[] { typeof(CoreActionResultParams) }) ?? throw new MissingMethodException("Native exit node update");
    [PatchPostfix]
    public static void Postfix() => TacticalIntegration.ObserveExitNode();
}

// Observe actual native playback and the native hearing verdict; never
// suppress or change original calls.
public sealed class GameAudioScopePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.PlayRandomClip),
            new[] { typeof(BaseSoundPlayer.SoundElement) }) ?? throw new MissingMethodException("Game sound element");
    [PatchPrefix]
    public static void Prefix(BaseSoundPlayer __instance, BaseSoundPlayer.SoundElement __0,
        out TacticalIntegration.SoundScope __state) => __state = TacticalIntegration.OpenAudioScope(__instance, __0);
    [PatchPostfix]
    public static void Postfix(TacticalIntegration.SoundScope __state) => TacticalIntegration.CloseAudioScope(__state);
}
public sealed class GamePlaybackPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.PlayClipInternal),
            new[] { typeof(AudioClip), typeof(int), typeof(float), typeof(int), typeof(bool), typeof(float) })
        ?? throw new MissingMethodException("Game playback");
    [PatchPostfix]
    public static void Postfix(BaseSoundPlayer __instance, AudioClip __0, int __1, float __2, float __5) =>
        TacticalIntegration.RecordGamePlayback(__instance, __0, __1, __2, __5);
}
public sealed class NativeHearingReceiptPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.SoundHeared),
            new[] { typeof(IPlayer), typeof(Vector3), typeof(float), typeof(bool), typeof(AISoundType) })
        ?? throw new MissingMethodException("Native hearing receipt");
    [PatchPostfix]
    public static void Postfix(BotHearingSensor __instance, IPlayer __0, Vector3 __1, bool __3, AISoundType __4) =>
        TacticalIntegration.RecordNativeHearing(__instance, __0, __1, __3, __4);
}

// Actual native player-attributed playback return value, original calls unchanged.
public sealed class PlayerPointClipPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BetterAudio), nameof(BetterAudio.PlayAtPointForPlayer),
            new[] { typeof(IPlayer), typeof(Vector3), typeof(AudioClip), typeof(BetterAudio.AudioSourceGroupType),
                typeof(int), typeof(PlayOptions).MakeByRefType() }) ?? throw new MissingMethodException("Player point clip");
    [PatchPostfix]
    public static void Postfix(IPlayer __0, Vector3 __1, AudioClip __2, BetterSource __result) =>
        TacticalIntegration.RecordPlayerPointClip(__0, __1, __2, __result);
}
public sealed class PlayerPointBankPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BetterAudio), nameof(BetterAudio.PlayAtPointForPlayer),
            new[] { typeof(IPlayer), typeof(Vector3), typeof(SoundBank), typeof(PlayOptions).MakeByRefType() })
        ?? throw new MissingMethodException("Player point bank");
    [PatchPostfix]
    public static void Postfix(IPlayer __0, Vector3 __1, BetterSource __result) =>
        TacticalIntegration.RecordPlayerPointBank(__0, __1, __result);
}
public sealed class PlayerInteractionAudioPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player), nameof(Player.PlayInteractionSound),
            new[] { typeof(AudioClip), typeof(float), typeof(bool), typeof(bool) }) ?? throw new MissingMethodException("Player interaction audio");
    [PatchPostfix]
    public static void Postfix(Player __instance, AudioClip __0, bool __3) =>
        TacticalIntegration.RecordPlayerInteraction(__instance, __0, __3);
}

// Exact native overload: capture the real profile and authored birth position,
// no callback wrapping, spawn control, task awaiting or altered arguments.
public sealed class NativeBotSpawnEntryPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotCreatorClient), nameof(BotCreatorClient.ActivateBot),
        new[] { typeof(Profile), typeof(PositionNote), typeof(BotZone), typeof(BotSpawnBossAndGroupParams),
            typeof(Il2CppSystem.Func<BotOwner, BotZone, BotSpawnBossAndGroupParams, BotsGroup>),
            typeof(Il2CppSystem.Action<BotOwner>), typeof(Il2CppSystem.Threading.CancellationToken) })
        ?? throw new MissingMethodException("Native bot spawn entry");
    [PatchPrefix]
    public static void Prefix(Profile __0, PositionNote __1, BotZone __2) => TacticalIntegration.CaptureBotSpawnEntry(__0, __1, __2);
}

// Actual native creation parameters, with no mutation or callback replacement.
public sealed class NativeBotBirthPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotCreatorClient), nameof(BotCreatorClient.CreateBot),
        new[] { typeof(Profile), typeof(PositionNote), typeof(Il2CppSystem.Action<BotOwner>), typeof(bool),
            typeof(Il2CppSystem.Threading.CancellationToken) }) ?? throw new MissingMethodException("Native bot birth");
    [PatchPrefix]
    public static void Prefix(Profile __0, PositionNote __1, bool __3) => TacticalIntegration.CaptureBotBirth(__0, __1, __3);
}
public sealed class NativeBotPreActivatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotOwner), nameof(BotOwner.PreActivate),
        new[] { typeof(BotZone), typeof(GameDateTime), typeof(BotsGroup), typeof(AICoversData), typeof(bool) })
        ?? throw new MissingMethodException("Native bot preactivate");
    [PatchPostfix]
    public static void Postfix(BotOwner __instance, BotZone __0) => TacticalIntegration.ObserveBotPreActivate(__instance, __0);
}
public sealed class SoundAtPointScopePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.SoundAtPointEventHandler),
        new[] { typeof(string) }) ?? throw new MissingMethodException("Native point event context");
    [PatchPrefix]
    public static void Prefix(BaseSoundPlayer __instance, string __0, out TacticalIntegration.PointSoundScope __state) =>
        __state = TacticalIntegration.OpenPointSoundScope(__instance, __0);
    [PatchPostfix]
    public static void Postfix(TacticalIntegration.PointSoundScope __state) => TacticalIntegration.ClosePointSoundScope(__state);
}
