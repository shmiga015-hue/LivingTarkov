# Living Tarkov 2.5.0 — Individual Attention

**Different personalities. Different reactions. A living raid.**

A client-side NPC behavior update for SPT **5.0.1** / EFT 1.3.5.1-48982 (Windows, BepInEx IL2CPP).

## What's new

- Game sound attention: recognized medical and reload playback can briefly influence a nearby NPC's individual attention when correlated with the game's own successful hearing event. This is a conservative correlation, not an independent hearing system or a guarantee of reaction to every sound.
- More individual group conversations: choose a known nearby eligible group member and vary native reply timing based on individual state. Existing native speech and group constraints still apply.
- Responsive processing: reuse bounded activity-priority scheduling for a brief personal attention response, without changing damage, aiming accuracy, movement speed, spawn caps or native hearing permissions.
- Stability: prior experimental independent POI routes, supplementary loot/exit searches, replacement waves and additional hearing queries are disabled for this milestone. SPT controls its own loot, movement, exits and spawning. The next development milestone is 2.6.0.

## Installation

1. Close the game, launcher and server. Back up the previous LivingTarkov.dll outside BepInEx/plugins. Remove any duplicate plugin copies.
2. Extract `DenMil-LivingTarkov-2.5.0.zip` into the SPT root. Correct path: `BepInEx/plugins/LivingTarkov/LivingTarkov.dll`.
3. In F12, keep Adaptive NPC behavior enabled and use Balanced processing. NPC sounds → Native action audio attention defaults to ON, restart required for changes. No microphone, voice service, new server mod or external network service.
4. To uninstall, close SPT and remove this plugin folder, or restore your previous backed-up DLL. Do not remove profiles or reinstall the game.

Compatibility: SPT 5.0.1 with the standard SPT core. Third-party AI/voice/perception/spawn mod combinations are not guaranteed. Fika compatibility is unverified. No game files or proprietary third-party code distributed. Diagnostics are opt-in, aggregate once at raid close.

## Build and verification

Pinned .NET SDK 10.0.405, target net10.0. From this repository's root:

```sh
cd Source
dotnet restore --locked-mode --configfile NuGet.Config
dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false
cd ..
dotnet run --project Tests/SchedulerTests.csproj -c Release
dotnet format whitespace --folder --include Source/Core Source/LivingTarkovPlugin.cs Tests/Program.cs --exclude Source/obj Source/bin Tests/obj Tests/bin --verify-no-changes
```

See VALIDATION.md for evidence and pending checks. Source contains readable inactive development methods; ReleaseFeatures.cs permanently gates them off in 2.5.0. No preview setting can turn them on. Created by DenMil with AI assistance. MIT license.
