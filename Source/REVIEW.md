# Living Tarkov 2.3.3 | Source review

- Plugin identity: DenMil-LivingTarkov; GUID com.livingtarkov.localai; version 2.3.3.
- Target: SPT 5.0.1 / EFT 1.3.5.1-48982. Client-side, BepInEx IL2CPP; SPTushonka Core dependency from the base installation.
- Author: DenMil; AI-assisted development; MIT license.
- Reproducible build: .NET SDK 10.0.405, `dotnet restore --locked-mode --configfile NuGet.Config`, `dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false` in the folder containing LivingTarkov.csproj. Dependencies are locked and not shipped with the player archive.
- Readable C# source in Core/ and LivingTarkovPlugin.cs. No source obfuscation or minification step. The compiled DLL SHA-256 is `15f9ac06b4917ff2a06e3cf6e4ce9852064a21a3465b648c8d19de413668606e`. Rebuilding with the locked dependencies reproduces the tested DLL byte-for-byte.
- The player ZIP contains the project's compiled DLL, MIT license and documentation, entirely under the plugin folder; no external executables, game assets, or other mod DLLs.
- The emotional model is a bounded raid-local value state. It reuses existing observations and processing cadence; no new native API calls, additional runtime external services, persistent player-state records or background logging. Its weights apply to additional peaceful preferences only. The existing native checks remain authoritative.
- Modded Reserve test: 2.3.3 loaded; one short raid and one approximately 21-minute raid; no Living Tarkov errors. The longer raid had 96.37 FPS average and 0.033 ms average mod tick, 1,159 state samples, eight observed state/trait categories. Habituation did not reach report threshold. Supplementary peaceful-route completion and extra loot/exit adoption not confirmed.
- 82 pure automated checks passed. Source contains the exact state and scheduler tests in the source ZIP. These are not a clean SPT runtime test, a universal compatibility assessment or an antivirus scan.
- Before submission: fresh SPT 5.0.1 test and scan of the exact downloadable archive or of its one DLL on VirusTotal. No scan result for 2.3.3 is asserted here.
