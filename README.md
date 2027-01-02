# Living Tarkov 2.6.0 — Individuality & Stability

**Smarter NPCs. Different personalities. A living raid.**

### What's new
- 🧠 Refined individual NPC state and personality-driven decisions.
- 👥 More individual group interactions, partner selection and native reply timing.
- ⚡ Streamlined processing by retiring experimental diagnostics and hooks.
- 🛡️ Preserves the game's native AI and movement without artificial speed, damage or accuracy boosts.

**Important:** The additional medical/reload sound attention feature from 2.5.0 is disabled in this release. Native hearing is unchanged. Autonomous loot routes, extraction and NPC replacement are not included. No new grenade behavior is included. The previous 2.5.0 remains available.

### Installation
1. Close SPT, launcher and server. Back up your previous DLL outside the plugins folder.
2. Extract the archive into the SPT root. Correct path: `BepInEx/plugins/LivingTarkov/LivingTarkov.dll`.
3. Launch SPT 5.0.1. Use Balanced mode in F12. Adaptive NPC behavior must be enabled.

Compatibility: SPT 5.0.1 with standard SPT core. Third-party AI/perception mod combinations and Fika are not verified. No external AI or voice service. To revert, restore your previous backed-up DLL while SPT is closed.

## Source build
SDK 10.0.405, target net10.0. Run from repository root:

```sh
cd Source
dotnet restore --locked-mode --configfile NuGet.Config
dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false
cd ..
dotnet run --project Tests/SchedulerTests.csproj -c Release
```

See VALIDATION.md for the exact build and test evidence. The startup banner identifies the tested Scope 1.3 cleanup build. Original readable source, MIT license. Created by DenMil with AI assistance.
