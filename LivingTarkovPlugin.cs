using System;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFT;
using HarmonyLib;
using LivingTarkov.Core;
using SPTushonka.Reflection.Patching;

namespace LivingTarkov;

[BepInPlugin("com.livingtarkov.localai", "DenMil-LivingTarkov", "2.2.0")]
[BepInDependency("com.sptushonka.core")]
public sealed class LivingTarkovPlugin : BasePlugin
{
    public override void Load()
    {
        TacticalIntegration.Bind(Config);
        new RaidStartPatch().Enable();
        TacticalIntegration.Initialize(Log);
    }
}

public sealed class RaidStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted))
            ?? throw new MissingMethodException(nameof(GameWorld), nameof(GameWorld.OnGameStarted));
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
