# Living Tarkov 2.5.0 — Individual Attention

Read the root README.md and VALIDATION.md. Build with locked dependencies and the pinned SDK.

`dotnet restore --locked-mode --configfile NuGet.Config`, then `dotnet build -c Release --no-restore -p:IncludeSourceRevisionInInformationalVersion=false`.

Output: `bin/Release/net10.0/LivingTarkov.dll`. The 2.5.0 milestone enables native sound attention by default and hard-disables unverified independent routes, supplementary exit/loot requests and replacement spawning. No third-party game binaries included.
