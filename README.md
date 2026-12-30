# Living Tarkov 2.2.0

Client plugin for SPT 5.0.1 local raids. Plugin GUID is `com.livingtarkov.localai`.

## Build from the published sources

Use a Windows machine with a .NET SDK capable of targeting net10.0 and the SPT 5 development NuGet feeds for BepInEx.Unity.IL2CPP, EscapeFromTushonka.GameLibs and SPTushonka.Modules. The lockfile records the versions used for this release. Run from this directory.

    dotnet restore LivingTarkov.csproj --locked-mode
    dotnet build LivingTarkov.csproj -c Release --no-restore

Place bin/Release/net10.0/LivingTarkov.dll and LICENSE.txt in BepInEx/plugins/LivingTarkov under SPT. The game and SPT libraries are external dependencies. Do not copy dependency DLLs from the build directory.

## Scope

Local combat decisions use existing game tactics, group information and movement checks. The plugin can assist a stationary NPC with an existing cover destination. The game controls final movement. Autonomous roaming, voluntary alliances, voice and persistent NPC memory are disabled. Configuration is available under Advanced AI. Close the game and remove the LivingTarkov plugin folder to uninstall.
