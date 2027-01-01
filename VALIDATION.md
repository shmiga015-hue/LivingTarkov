# Validation — Living Tarkov 2.5.0 release candidate

## Preview 17 evidence (not final DLL)

SPT 5.0.1, Customs, existing modded client, report timestamp 2027-01-01 06:31:53 UTC. CRC, three file hashes and reported installed DLL hash verified. Mean 74.23 FPS, mean mod tick 0.123 ms, p99 tick 0.6 ms, peak 33 states. No Living Tarkov errors and no server errors in the report interval; one Unity item-node lookup error not attributable to this mod. No controlled FPS comparison.

56 medical and 17 reload playback events observed; four native non-shot hearing correlations produced four attention events, all brief, all four priority offers processed; 12 individual peer selections. The engine does not have medical/reload-specific AI hearing types, so exact semantic hearing and separate responses for both categories are not proven. There were no supplemental hearing queries. Native game loot observations: 33 arrivals, 123 correlated gains, 22 rewarding locations. No supplementary route or verified exit/replacement. None of those latter mechanics is advertised as a 2.5.0 enhancement.

## Final scope and checks

The candidate disables experimental independent routes, supplementary loot and departure searches, replacement waves and the unobserved auxiliary hearing query by release gate, even with old preview configs. Native SPT behavior and established personality/group scheduling continue. Diagnostics are opt-in, and audio attention defaults on under a public configuration key. Wave/exit diagnostic patches are not installed. No added dependency or network operation.

257 pure checks including five release-scope assertions; 25 test-manager checks on a simulated SPT folder. Clean locked build, whitespace verification, and independent byte-identical DLL rebuild. The pure checks are not a Unity integration or performance test.

**Exact archive VirusTotal:** [0/67 completed detectors flagged it](https://www.virustotal.com/gui/file/d574e9220ee8f713c2625c61424fd61a60e551148219e481bd9298c878297144/detection); six did not support the file type and one failed. SHA-256 verified; not a guarantee of absolute safety.

**Pending for Forge release:** actual raid with this exact candidate DLL on SPT 5.0.1. Preview 17 evidence alone does not establish final candidate runtime behavior. The moderator clarified that testing with other mods is permitted if they cannot introduce hidden dependencies or conflicts. Check declared SPT core dependency and explicitly document the environment. No claim of fresh installation unless performed.
