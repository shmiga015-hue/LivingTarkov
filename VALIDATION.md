# Runtime validation — 2.4.0 preview

| Test | Configuration | Mean FPS (engine log) | Mean mod tick | Peak NPC states | Mod errors |
| --- | --- | ---: | ---: | ---: | ---: |
| Reserve | Existing modded install | 80.60 | 0.047 ms | 29 | 0 |
| Interchange | Existing install, all other client/server mods removed | 87.27 | 0.054 ms | 34 | 0 |

Client version: SPT 5.0.1 / EFT 1.3.5.1-48982. In the isolated test, the server startup log explicitly stated `ModLoader: loading: 0 server mods...`; the client loaded Configuration Manager, SPTushonka Core, Custom, Debugging, SinglePlayer, and Living Tarkov 2.4.0 only. The server recorded no errors in that launch. The client logged one Unity item lookup error and no Living Tarkov errors. The peak and mean do not measure actual CPU usage or prove a speedup over another version. The frame time p95/p99 was 15/16 ms. The isolated raid's supplemental state diagnostics contained 2,365 observations; habituation did not cross its logged threshold, and additional peaceful exploration, loot or exit adoption was not observed.

The tutorial was a smoke test only, not an ordinary-raid comparison. No fresh SPT installation test was performed. These results belong to the preview executable, SHA-256 `ca5f3199fc243e482c39949108388205e94e2647bd7315c0f14d200b78b49036`. The final candidate corrects only a stale startup log string; the final executable has not been rerun in the game. A new exact-package security scan is required before distribution. No private raw logs, player saves or account data are included.
