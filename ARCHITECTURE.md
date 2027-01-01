# Architecture and maintainership

- Plugin entry registers the native local raid and optional native audio observers, not experimental wave or exit hooks.
- TacticalIntegration partial classes separate configuration, raid lifecycle, world budget, fictional psychology, group state, native events, movement and aggregate diagnostics.
- GameSoundPolicy classifies explicit game audio labels, bounds correlation and computes individual attention/reply variation. TacticalIntegration.GameSound observes native playback plus successful native hearing receipts; no new native hearing verdict or synthetic event. Audio records are short-lived in RAM, not recorded microphone audio.
- ReleaseFeatures is the release boundary. Native objective suggestions, independent POI approaches, population replenishment and supplemental hearing probes remain inactive even if old preview preferences survive. No native game loot/exit/spawn permission is changed.
- Source code for ongoing journey development is retained for transparency and the 2.6.0 branch. It is not a shipped active feature. Documentation and flags distinguish confirmed behavior from development.

Review each future change against the project philosophy: original readable code, bounded scheduler, native ownership, no external services, no profile edits, verified runtime behavior and exact reproducible source-to-DLL/archive correspondence. Test each changed game-facing behavior before publication.
