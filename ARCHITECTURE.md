# Architecture and maintainership

## Boundaries

- **Plugin entry:** `LivingTarkovPlugin.cs` registers the game-start hook and forwards the world lifecycle to the adapter. There is one Unity-thread update path; no new background services or dependencies.
- **Pure modules:** `HumanState.cs` contains the bounded fictional state model, `WorldBudget.cs` contains the scheduling budget and bounded roster, `GoalSchedule.cs` contains timing and diagnostic gates. `ProfileRandom.cs` and `HistogramStatistics.cs` are isolated from the game API and tested independently.
- **Game integration:** the `TacticalIntegration` partial class owns existing native observations and requests. Partial files organize related methods without changing the state ownership or initialization semantics. The adapter is intentionally not replaced wholesale in this compatibility refactor.

| File suffix | Responsibility |
| --- | --- |
| *(base)* | Shared fields, properties, and plugin entry points |
| Configuration | Existing BepInEx section/key binding |
| Models | Existing raid-local state types and policy records |
| RaidLifecycle | Initialization flow, world scheduler, pruning, teardown and reset |
| Personality | Stable profile variation and existing role/personality bookkeeping |
| Observations / NativeActivity | Read-only native state and activity observations |
| GroupState | Existing in-game group bookkeeping |
| NativeObjectives / LocalGoals | Optional supplementary objectives and local goal scheduling |
| NativeMovement / CoverRecovery / CoverRequests | Existing game-native movement integration |
| MoveTracking / RouteCompletion / RouteRequests / DestinationQueries | Existing native route lifecycle and bounded destination lookup |
| Diagnostics / RouteDiagnostics / WorldDiagnostics | Optional bounded frame, route and roster reports |
| HumanBehavior | Existing optional fictional human-state observation and ambient behavior |

## Compatibility invariants

Keep configuration names/defaults and the plugin identifier stable. Keep the existing game-native API contracts, state caps, scheduling time budgets, safety gates and overload behavior intact. All additional state is raid-local and lives in RAM. Diagnostics remain optional and no additional network, file writes or background threads are introduced.

## Review checklist

1. Clarify the requested behavior and isolate the change to a small module.
2. Prefer descriptive names, explicit state ownership, one responsibility per method, and testable pure logic. Document *why* safety gates exist.
3. Avoid growing the game integration coordinator unnecessarily. Prefer small pure helpers first; extract a stateful service only when lifetime and native dependencies are understood and verified.
4. Run the existing tests, whitespace verification, and clean release build. Do not add a package dependency or enable a diagnostic by default without documenting it.
5. Test the actual plugin on fresh target SPT. Separately test modded SPT and compare timing/CPU under comparable conditions. Avoid causal FPS claims based on one raid.
6. Publish only the exact reviewed binary and source; confirm checksum, source tag, dependency/installation notes, and new VirusTotal report. Claim only verified features and outcomes.
