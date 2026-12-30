# Living Tarkov 2.2.0 — readability revision

An MIT-licensed, client-side plugin for **SPT 5.0.1 / EFT 1.3.5.1-48982**, by DenMil. This is the same 2.2.0 gameplay release, with formatted, human-readable source and reproducible-build documentation. There are no gameplay changes in this revision.

## Build and verify

Install the official .NET SDK **10.0.405** and run these commands from the repository root:

```sh
dotnet restore LivingTarkov.csproj --locked-mode
dotnet build LivingTarkov.csproj -c Release --no-restore
```

The included NuGet.Config maps SPT/BepInEx/IL2CPP packages to the [SP-Tushonka package feed](https://nuget.sp-tushonka.com/v3/index.json) and other packages to NuGet.org. The included `packages.lock.json` pins the exact dependency versions and content hashes. Direct package versions: BepInEx.Unity.IL2CPP 6.0.0-be.106, EscapeFromTushonka.GameLibs 1.3.5.1-48982.8, SPTushonka.Modules 5.0.0.

The compiled file is `bin/Release/net10.0/LivingTarkov.dll`. Install only this plugin DLL and its license; do not copy any game or framework DLLs from the build directory.

**Verified SHA-256 of the rebuilt DLL:**

```
da3f4e02eff0a3ff7bde1181c6647a73dc4b1eee3055c6ea6ae6e0550e7df227
```

This digest is byte-for-byte identical to the originally submitted 2.2.0 DLL. The review build uses the ordinary .NET SDK compiler with no post-build processing, packing or obfuscation. `AllowUnsafeBlocks` preserves the original compiler setting; there are no `unsafe` keyword occurrences in the hand-written C# source. See [REVIEW.md](REVIEW.md) for proof details. Compiler- and SPT SDK-generated helper types are normal compilation artifacts, not concealed code.

## Scope and code map

The plugin supplements existing local game NPC behavior; the game's native AI retains control of movement, targeting, equipment, damage and tasks. No online raid support, no network requests, telemetry, external executable processes, voice system, persistent NPC memory, or file editing outside normal BepInEx config/logging.

- `LivingTarkovPlugin.cs`: plugin metadata, configuration binding and one game-world start patch.
- `Core/TacticalIntegration.cs`: `ProcessWorld` checks the local game-world type; `OnFrame` uses a bounded round-robin budget; `ApplyNativeTactics` makes supplemental NPC decisions; group observation and cover recovery use the game's native APIs; `Reset` releases the raid-local state and removes event handlers.
- Disabled experimental sections remain visible in their original form, including the movement and spawn inspectors (`Mi*`, `Si*`), local exploration and voluntary alliances. They are not active features in this public release.

## Install and configure

1. Close the game. Back up any other Living Tarkov preview and remove duplicate plugin copies from BepInEx/plugins.
2. Extract the player archive into the SPT root. Verify `BepInEx/plugins/LivingTarkov/LivingTarkov.dll` is present.
3. Launch SPT 5.0.1. Open the BepInEx configuration manager (F12, if installed), select DenMil-LivingTarkov, and adjust the Advanced AI settings. Start with Balanced; choose LowImpact if necessary.
4. Test separately from other AI overhauls. They may change the same NPC decisions; compatibility is not guaranteed.

To uninstall, close the game and move the LivingTarkov plugin folder out of BepInEx/plugins. The plugin does not migrate or replace profiles. To reset its own configuration, remove the `com.livingtarkov.localai.cfg` file (after backup).

The original release was built with AI assistance. This revision was compiled and verified independently. It has not been run in a fresh Windows/SPT game installation during the formatting review; in-game verification and moderation remain required.
