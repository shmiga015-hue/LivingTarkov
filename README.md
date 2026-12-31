# Living Tarkov 2.3.3 | Psychophysiology

**Different personalities. Different reactions. More dynamic encounters.**

Experimental client-side AI enhancement for SPT 5.0.1 / EFT 1.3.5.1-48982. Seven individual archetypes, advisory squad leadership, native movement assistance, and nine fictional emotional state/trait categories. These categories affect additional peaceful preferences (rest, exploration, optional native loot searches, ambient chatter) only. Native decisions remain authoritative. No voice conversation, persistent profile memory, spawned content, game asset modifications or changes to weapon damage, aim, movement speed, or health are provided by this update.

## Installation

Download the player ZIP from the release, close SPT, keep a copy of the previous DLL outside BepInEx/plugins, remove duplicates, and extract into the SPT root. The installed file is `BepInEx/plugins/LivingTarkov/LivingTarkov.dll`. The plugin identifies as `DenMil-LivingTarkov 2.3.3`, GUID `com.livingtarkov.localai`.

F12 opens BepInEx settings; use Balanced initially. Human Behavior / Psychology controls the model's supplementary preferences. Performance / Raid performance summary is off by default. To uninstall, delete the plugin folder; optionally delete its config to reset preferences.

## Reproducible build

Use .NET SDK 10.0.405 (see global.json). Run from `Source/` (the directory containing LivingTarkov.csproj):

```sh
dotnet restore --locked-mode --configfile NuGet.Config
dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false
```

Project packages are resolved using packages.lock.json. Output: `bin/Release/net10.0/LivingTarkov.dll`. Only distribute the authored DLL and its license; do not distribute reference assemblies. Dependency: SPTushonka Core and BepInEx IL2CPP shipped with target SPT.

The repository and the complete release source ZIP place compilation sources in Source/ and test sources in Tests/. Run this command from the root:

```sh
dotnet run --project Tests/SchedulerTests.csproj -c Release
```

82 pure automated checks passed, including 262,144 randomized model samples and 10,000 allocation-free pure state observations; these are not tests of Unity or actual FPS. Tested DLL SHA-256: `15f9ac06b4917ff2a06e3cf6e4ce9852064a21a3465b648c8d19de413668606e`.

## Validation and limitations

A ~21-minute modded Reserve raid recorded 96.37 FPS, 0.033 ms average mod tick, and no Living Tarkov errors. The logs show state sampling, not unique NPCs or confirmation of every gameplay effect. Habituation did not reach its reporting threshold; additional peaceful route completion and extra loot/exit adoption remain experimental. No universal cross-mod or Fika support is asserted. Fresh SPT testing and exact-file security screening are required before Forge publication.

Created by DenMil with AI assistance. MIT license.

## Security scan

[Exact release archive on VirusTotal](https://www.virustotal.com/gui/file/10b31a7086dd9e61c40ca7cdcb53adf4a6855955c48619b8ebaf2d116e7e54c8/detection): 0 detections among 50 completed engine checks. Other engines timed out or could not process the archive. This is not a guarantee of safety.
