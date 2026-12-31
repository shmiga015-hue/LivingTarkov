# Living Tarkov 2.4.0 — Foundations

Compilation sources for Living Tarkov 2.4.0 on SPT 5.0.1. See the [root README](../README.md) for installation, build and test commands, and [architecture notes](../ARCHITECTURE.md) for module responsibilities. No new gameplay features are claimed. Preserve the existing configuration and default behavior.

Build with the pinned SDK and dependencies:

```sh
dotnet restore --locked-mode --configfile NuGet.Config
dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false
```

Output: `bin/Release/net10.0/LivingTarkov.dll`. MIT license; only distribute this authored DLL with the required documentation and license, not third-party reference assemblies.
