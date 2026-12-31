# Living Tarkov 2.4.0 — Foundations

**Different personalities. Different reactions. A cleaner foundation.**

Living Tarkov is a local, client-side NPC behavior enhancement for **SPT 5.0.1** (EFT **1.3.5.1-48982**, Windows, BepInEx IL2CPP). Version 2.4.0 reorganizes the 2.3.3 codebase for human review and maintenance while preserving its gameplay logic.

## What is new in 2.4.0

- The original 5,622-line game integration file is separated into 20 focused partial-class files with documented responsibilities. This is a source-organization refactor, not a fully decoupled rewrite of the game adapter.
- Deterministic identity-based variation and histogram percentile calculations are independent, pure, unit-tested helpers.
- Shared fields are individually declared, their surviving initialization order is preserved, and 29 write-only counters are removed.
- Configuration keys, defaults, native API calls, time budgets and game-facing entry points are retained. The final package corrects the inherited startup banner; historical diagnostic labels are kept for log compatibility.
- Source formatting and project conventions are checked with `.editorconfig` and `dotnet format whitespace --folder`.

## Behavior and limitations

The existing experimental fictional NPC states (adrenaline, fear/panic, stress, fatigue, injury-shock proxy, morale, curiosity, habituation and temperament) are retained. They affect supplementary peaceful preferences, not aim, damage, health or movement speed. State is bounded, raid-local and held in memory. Native game behavior remains authoritative. No new gameplay capability is introduced. Automatic additional exploration, loot and exit adoption remain experimental and were not observed in the isolated runtime test. Voice conversation and persistent memory are not included.

## Installation

1. Close SPT. Back up your existing `LivingTarkov.dll` outside `BepInEx/plugins` and ensure there is no duplicate copy in that folder.
2. Extract the player ZIP into the SPT root. Correct path: `BepInEx/plugins/LivingTarkov/LivingTarkov.dll`.
3. Launch SPT and check F12 → `DenMil-LivingTarkov` version 2.4.0. Start with Balanced mode. Optional performance diagnostics remain off by default.
4. For rollback, close SPT and restore the backed-up DLL. Do not mix multiple plugin versions.

## Build and tests

.NET SDK **10.0.405**, locked NuGet dependencies. From the repository root:

```sh
cd Source
dotnet restore --locked-mode --configfile NuGet.Config
dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false
cd ..
dotnet run --project Tests/SchedulerTests.csproj -c Release
dotnet format whitespace --folder --include Source/Core Source/LivingTarkovPlugin.cs Tests/Program.cs --exclude Source/obj Source/bin Tests/obj Tests/bin --verify-no-changes
```

The DLL is at `Source/bin/Release/net10.0/LivingTarkov.dll`. The player package includes only the authored plugin DLL, MIT license, and documentation; dependencies are not redistributed. The base SPT installation provides BepInEx IL2CPP and SPTushonka Core. No extra server plugin or external AI service is required. Compatibility with other AI overhauls and Fika is not guaranteed.

## Validation

The preview was tested on SPT 5.0.1 in two normal raids. In the isolated Interchange raid, server startup reported zero server mods and only stock client plugins plus Living Tarkov were loaded. The game log recorded 87.27 average FPS, a mean mod tick of 0.054 ms, 35 NPC state records (34 peak), 2,365 fictional-state observations and no Living Tarkov errors. The server reported no errors; a pre-existing Unity item lookup error was recorded separately. A modded Reserve raid recorded 80.60 average FPS and no Living Tarkov errors. These runs differ in map and NPC load; they do not establish an FPS improvement. The isolated test was performed on an existing SPT installation with other mods temporarily removed, not a fresh installation. The tested preview and final executable differ only by a corrected informational startup string; the final binary itself was not rerun in-game. See [source review](Source/REVIEW.md) for precise evidence and [architecture notes](ARCHITECTURE.md) for maintainership.

Created by DenMil with AI assistance. MIT license.
