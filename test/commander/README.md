# Commander integration checks

Prepare a matching Forge checkout and a disposable Arena client with the [developer setup](../../docs/development.md#commander-development). The smoke runner uses the reactor's test and production classes, synthetic fixture decks and its own temporary Forge profile. Run from the MTGA Forge root in Windows PowerShell.

```powershell
.\test\commander\smoke.ps1 -Client .\client
.\test\commander\smoke.ps1 -Client .\client -Only Rules,Lobby,Hosted,Invites,Pacing
```

The default run checks private and public serialization, seat stability and ordinary queue metadata. The other recipes cover Commander rules, deck validation, hosted lifecycles, private invitations and pacing. For relay cases, start only a local Worker in a separate terminal.

```powershell
npm --prefix coordinator run db:migrate:local
npm --prefix coordinator run dev
npm --prefix coordinator run typecheck
npm --prefix coordinator test
.\test\commander\smoke.ps1 -Client .\client -Only Relay -RelayAddress ws://127.0.0.1:8787
.\test\commander\smoke.ps1 -Client .\client -Only Lobby,Invites -RelayAddress ws://127.0.0.1:8787
```

Run normal game-mode automation with an explicit recipe filter. The unrestricted upstream runner also includes live coordinator tests.

```powershell
.\tools\verify.ps1 -Client .\client -SkipClient -Only sp-default,sp-Standard,sp-Pioneer,sp-Modern,sp-Brawl,sp-Legacy,sp-Vintage,sp-Pauper,sp-Premodern,sp-pvp,sp-pvp-concede,sp-peer,sp-profile,sp-queues
.\tools\verify.ps1 -Client .\client -SkipClient -Only sp-ranked
```


Keep real credentials and captures out of this tree. Use a disposable Arena copy for native tests and distinguish headless assertions, simulated transport, synthetic native controls and physical play in the evidence.
