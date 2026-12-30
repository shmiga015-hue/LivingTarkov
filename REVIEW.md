# Source readability and binary verification — version 2.2.0

The originally published source commit was `3628f8b304664fa2a0ad68dc13befd212f021969`. The archived `Core/TacticalIntegration.cs` was byte-identical to that public commit. The revised source is a syntax-only whitespace revision: standard indentation, one statement per line, and readable line breaks for long conditions and declaration lists. Long diagnostic string literals remain intact, because changing them would alter source tokens.

Verification used the pinned .NET SDK 10.0.405 and locked NuGet dependencies:

| Check | Result |
|---|---|
| `LivingTarkovPlugin.cs` syntax tokens | 192 exactly identical |
| `TacticalIntegration.cs` syntax tokens | 32,800 exactly identical |
| Comments in hand-written source | 213 unchanged |
| Parsed syntax-node/token kinds | Identical; no syntax errors |
| `TacticalIntegration.cs` readable lines | 3,554 → 5,680 |
| Original source independently rebuilt | Byte-identical to original submitted DLL |
| Reformatted source independently rebuilt | Byte-identical to original submitted DLL |
| Metadata types / fields | 35 / 780 identical |
| Metadata method definitions and IL bodies | 267 / 267 identical, including exception regions |
| Direct P/Invoke methods defined by the plugin | 0 |
| Compiler warnings | 3 inherited unused-field warnings, 0 errors |

SHA-256 of both the submitted DLL and the rebuild:
`da3f4e02eff0a3ff7bde1181c6647a73dc4b1eee3055c6ea6ae6e0550e7df227`

SHA-256 of the original player ZIP (unchanged):
`3b183c617ecb5ac785b764eeaab965eae7b8311174cb9310c491b5e9bd5e7b4d`

This is evidence of exact source/binary correspondence; it is not a substitute for the Forge's independent security review or in-game testing. The original published archive is unchanged, so the existing VirusTotal link for that exact archive hash remains the matching scan reference (this review did not upload a new VirusTotal scan).
