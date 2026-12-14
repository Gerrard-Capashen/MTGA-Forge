# AI coding-agent guidance

Read [CONTRIBUTING.md](CONTRIBUTING.md) for setup, [architecture](docs/architecture.md) for authority and transport, and the [regression guide](test/commander/README.md) for test entry points.

- `bridge/Patcher` modifies a local Arena copy with Mono.Cecil. `bridge/ForgeBridge` owns native presentation and input adaptation. `bridge/Launcher` and `tools` own installation and process lifetime.
- The separate Forge `mtga` branch contains `forge-gui-mtga` for Front Door, Match Door, lobby, peer and projection. General rules or controller semantics belong in `forge-game`.
- `coordinator/` supplies social and relay services. Private Commander uses the existing Worker interfaces. Keep automated tests on a local Worker.
- One Forge game owns decisions. Freeze occupied logical seats at start. Project each viewer as Arena seat 1, translate replies back to the owner, and filter hidden state before writing each connection.
- Keep Commander behaviour scoped. Preserve ordinary two-player, Friends, Direct Challenge and Draft flows. Keep mock state, input queues and generated harness data in test fixtures.
- Work from a patched copy. Do not copy client implementation bodies, Arena binaries, artwork, generated schemas or descriptors into Git. Keep credentials, private decks and raw logs local. Use synthetic profiles and redact evidence before sharing.
- Keep game-source changes independently reviewable. Follow the [distribution policy](docs/DISTRIBUTION.md) and repository permissions. PowerShell automation targets Windows PowerShell 5.1. Do not add AI co-author trailers.

```powershell
.\tools\forge-patch.ps1 -Target client -BuildServer
.\tools\verify.ps1 -SkipClient -Only sp-queues
.\test\commander\smoke.ps1 -Client .\client
```
