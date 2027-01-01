# How MTGA Forge works

For private tables, see [Private Commander](#private-commander).

A map for contributors: the pieces, how a game flows through them, how online play works, and what is and isn't protected. Details live in the code and in `docs/development.md`, `docs/protocol.md` and `docs/profile.md`.

## The pieces

```mermaid
flowchart TB
    subgraph pc["A player's PC"]
        direction TB
        launcher["Launcher<br/>MTGA-Forge.exe (WPF)"]
        install[("MTG Arena install<br/>read only")]
        subgraph copy["Patched copy"]
            client["MTGA client<br/>Core.dll patched by bridge/Patcher"]
            bridge["ForgeBridge.dll<br/>our code inside the client"]
        end
        subgraph server["Forge server: Java, forge-gui-mtga"]
            fd["Front Door :30010<br/>lobby: decks, events, drafts,<br/>inventory, cosmetics"]
            md["Match Door :30003<br/>GRE game protocol"]
            art["Art server :30011"]
            engine["Forge engine<br/>rules, AI, draft bots"]
        end
        data[("data folder<br/>decks, identity key, card DB")]
    end
    subgraph cf["Cloudflare: coordinator Worker"]
        coord["queues, relay rooms, draft tables,<br/>accounts, friends, ranks, mastery, quests"]
        d1[("D1 database")]
    end
    scry["Scryfall"]

    install -- "1: launcher copies it, then patches the copy" --> copy
    launcher -- "2: start" --> server
    launcher -- "3: start" --> client
    client <-- "TLS on localhost" --> fd
    client <-- "TLS on localhost" --> md
    client -- "card art" --> art
    art -- "cards the client lacks" --> scry
    fd --- engine
    md --- engine
    server --- data
    server <-- "HTTPS / WebSocket" --> coord
    coord --- d1
```

- **Patcher** (`bridge/Patcher`, Mono.Cecil): copies the install (`tools/forge-patch.ps1` runs the steps) and rewrites methods in the copy's `Core.dll`. The client then trusts a self-signed `CN=localhost` certificate, uses the local Front Door instead of Wizards' servers, and has telemetry, analytics and the store switched off.
- **ForgeBridge** (`bridge/ForgeBridge`): C# loaded into the client. It provides the local login and account, the UI tweaks (formats, decks, mastery, queues, tooltips), and routes social features (friends, presence, challenges) to the coordinator.
- **Forge server** (`forge/forge-gui-mtga`): one Java process per player. The **Front Door** answers the client's lobby calls. The **Match Door** turns Forge's game state into the GRE messages the client renders, and the client's answers into Forge decisions. Each player's server keeps that player's decks and profile locally and signs in to the coordinator with the player's identity key.
- **Coordinator** (`coordinator/`): a Cloudflare Worker with Durable Objects and a D1 database. It never runs a game. It introduces players, relays their bytes, and keeps the shared records: accounts, friends, rank, mastery XP, quests.

## One game against the AI (offline)

Nothing leaves the PC except card art requests:

```mermaid
sequenceDiagram
    participant C as Client (patched)
    participant FD as Front Door
    participant MD as Match Door
    participant F as Forge engine
    C->>FD: Bot Play, deck id
    FD->>MD: start a match (deck, AI deck)
    FD-->>C: match created (localhost:30003)
    C->>MD: connect, ConnectReq
    MD->>F: new game
    loop every priority / choice
        F-->>MD: game state changed
        MD-->>C: GameStateMessage (diff), prompt (e.g. DeclareAttackersReq)
        C->>MD: answer (e.g. DeclareAttackersResp)
        MD->>F: the player's decision
    end
    F-->>MD: game over
    MD-->>C: IntermissionReq (result screen)
```

## Accounts and identity

There are no passwords. On first start the server creates a **device key** (ECDSA P-256) and stores it in `data/identity.json`. The coordinator only ever sees the public half.

```mermaid
sequenceDiagram
    participant S as Player's Forge server
    participant K as Coordinator
    S->>K: POST /auth/challenge
    K-->>S: nonce (HMAC-signed, valid 2 min)
    Note over S: sign "login|playerId|nonce"<br/>with the private key
    S->>K: POST /auth/login {playerId, nonce, sig}
    K->>K: verify sig with the stored public key
    K-->>S: session token (HMAC, 24 h)
    S->>K: WS /session (presence, friend pushes)
```

Names are `Name#12345`: many players may share a name, and the tag makes each one unique. Ranked queues, results, friends, mastery and quests all key on the account from the session token, never on anything the client claims.

## An online match (peer to peer)

Each player runs their own Forge server, and one of them, the **host**, runs the actual game. The coordinator pairs the two and relays the bytes. It doesn't see inside the game and stores nothing about it apart from the reported result.

```mermaid
sequenceDiagram
    participant HC as Host client
    participant HS as Host server<br/>(runs the game)
    participant K as Coordinator
    participant GS as Guest server<br/>(relays)
    participant GC as Guest client
    HS->>K: WS /queue (format, card DB fingerprint, protocol)
    GS->>K: WS /queue (same)
    K-->>HS: paired: role host, match id, match token
    K-->>GS: paired: role guest, match id, match token
    HS->>K: WS /match/id (host token)
    GS->>K: WS /match/id (guest token)
    GS->>HS: guest's deck (through the relay)
    Note over HS: Forge game with both seats
    loop the game
        HS-->>HC: host's view (local Match Door)
        HS-->>GS: guest's view (peer frames via relay)
        GS-->>GC: guest's view (its own Match Door)
        GC->>GS: guest's decisions
        GS->>HS: decisions (via relay)
    end
    HS->>K: POST /matches/id/result (win/loss)
    GS->>K: POST /matches/id/result (loss/win)
    K->>K: both agree = verified, then rank + mastery XP
```

- Pairing needs the same queue, the same **card DB fingerprint** (same MTGA version and MTGA Forge release) and the same peer protocol version.
  Queues only pair matching players. Direct challenges pair friends whatever they run, so each server sends its fingerprint and protocol with "ready": the coordinator pushes `versions` to both players when they differ and refuses the launch, and the server turns that into a popup in the game (`SocialClient.notice`, shown by the bridge's `CoordinatorSocialManager`) telling both players to update.
- The player who waited longest hosts. Draft tables work the same way: the first player at the table hosts the draft and the bots.
- **Results are two-sided.** Each seat reports its own outcome with its match token and session token, and a match counts only when both agree. With one report only: a reported loss is taken at its word, and a reported win counts only if the relay saw the opponent drop for good after 90 seconds of play. Contradicting reports are `disputed` and pay nothing (`coordinator/src/results.ts`). Closing the game mid-match counts as conceding: that player's own server reports the loss (`ForgeBackend.concedeByLeaving`, `RemoteSeatBackend.onDisconnect`), and the launcher waits for reports still on their way (`/results/pending`) before it stops the server.

### Why peer to peer, and not a hosted game server

A hosted game server would mean running a Java Forge process per live match: hundreds of MB of memory each, plus CPU for the rules engine and the AI. Cloudflare Workers can't run a JVM, so that would need a fleet of servers paid for every month. MTGA Forge sells nothing, by design, so there's no revenue to pay for it.

The relay costs a fraction of that: it only forwards bytes between two Durable Object WebSockets. **A hosted Forge server is out of the question for now; peer to peer remains the best option.** The door stays open for later, for example volunteer-run referee servers for ranked play. Nothing in the peer protocol prevents a third, neutral host.

## Fair play and identity: what is and isn't protected

The code is open, so anyone can build a modified client or server. Plan on that.

```mermaid
flowchart LR
    subgraph trusted["Enforced by the coordinator"]
        a1["Who you are<br/>(device key signature)"]
        a2["Rank changes<br/>(two-sided results)"]
        a3["Match XP<br/>(two-sided results)"]
        a4["Seats in ranked matches<br/>(recorded at pairing)"]
    end
    subgraph host["Trusted to the host's PC"]
        b1["The game itself:<br/>shuffles, hidden cards, rules"]
        b2["What the guest sees"]
    end
    subgraph self["The player's own word"]
        c1["Bot-match XP<br/>(once per 2 min)"]
        c2["Quest progress<br/>(once per match id)"]
        c3["Their local collection,<br/>decks, cosmetics shown"]
    end
```

### Cheating

| Risk | Today | What can be done |
|---|---|---|
| **A modified host** sees the guest's hand and library, or rigs shuffles | Possible. The host's engine is the referee and sees everything. | No technical fix short of a neutral server. Commit-reveal seeds (each side commits a random value before the game; the shuffle uses both) would stop rigged shuffles but not peeking. Pick the host randomly at pairing instead of "longest wait" so a cheater can't choose to host. Rely on reports and reputation for ranked. |
| **Fake results** | Hard: both seats must agree. A lone win needs the opponent to really drop after 90 s. | Count disputes per account and flag or pause repeat offenders; add a report button (the client already has a report-player screen, `ReportPlayerReq`). |
| **XP farming** | Bot-match XP is the client's word, capped at one award per 2 minutes. Quest progress is the client's own counters, once per match id. | Low stakes: mastery only unlocks cosmetics, and every card is free. If it matters, add a daily cap on bot XP and count quest progress only for online matches the coordinator verified. |
| **Win trading** between two accounts of one person | Limited: only 3 ranked results a day between the same two accounts move rank; the rest are recorded with no change (`rank.ts`, `pair-cap`). Ranked rewards nothing beyond the leaderboard. | Watch the Mythic leaderboard by hand; lower the cap if trading shows up. |

The honest summary for players: **ranked is a friendly ladder, not a tournament.** It's protected against fake results, not against a determined cheater who hosts the game.

### Identity theft

- **Without the key file, nobody can act as you.** Logging in needs a signature from the private key, and the coordinator only has the public key. Session tokens are HMAC-signed, last 24 hours and are sent in headers, not URLs.
- **The key file is the account.** Anyone who copies `data/identity.json` (malware, a shared backup, a screenshot of its contents) becomes you. Planned hardening: encrypt the key at rest with Windows DPAPI (bound to the Windows user), protect backups with a passphrase, and add a "this key was stolen" flow that registers a new key using a recovery code shown once at registration.
- **Opponent names in online matches come from the coordinator.** Every queue (casual, ranked, Premier Draft matches) sends the session token. The coordinator then tells each side the other's account name, id and tag (`oppVerified`), whatever name the queue URL or the peer handshake claims (`coordinator/src/index.ts` `Queue`, `FrontDoor.vouched`). Challenges use the coordinator's friend record the same way. An opponent nobody vouches for, such as an older release that doesn't sign in for casual queues, is shown as `Name (unverified)` with no player id.
- **Developer accounts** (orange names) are set by hand in the database. The badge is looked up by the vouched player id, so a client can't claim it.
- **Still self-reported:** the opponent's rank badge and cosmetics shown on the versus screen come from their handshake. Names inside a Premier Draft pod come from the table's host (`coordinator/src/tables.ts` doesn't sign tickets in yet). Both only affect what's displayed; results and rank are unaffected.

## How releases and updates reach players

A release is a GitHub release of this repository. It carries the full zip (the first download for new players) and, for the launchers already out there, a signed update list with one zip per part of the package:

| Part | What | Changes |
|---|---|---|
| `app` | the launcher and the top-level files | most releases |
| `tools`, `patcher` | patch and start scripts, the patcher and ForgeBridge | most releases |
| `server` | our jars (`server\lib`) | most releases |
| `libs` | third-party jars (`server\ext`) | rarely |
| `res` | Forge's rules data and card scripts | when Forge adds cards |
| `runtime` | the Java runtime | rarely |

```mermaid
sequenceDiagram
    participant L as Launcher (player's PC)
    participant G as GitHub release
    L->>G: update.json + update.json.sig
    Note over L: signature valid for the key built into the launcher?<br/>newer than this package?
    L->>L: compare each part's hash with components.json
    L->>G: download only the changed parts
    Note over L: zip SHA-256 and unpacked content hash<br/>match the signed list?
    L->>L: swap the parts in (roll back on any failure),<br/>restart if the launcher itself changed
```

- **Signed.** The launcher installs nothing whose update list wasn't signed with the project's release key, and it re-hashes every part it unpacks. A changed list, a damaged download or a swapped file is refused, and the installed copy stays as it was (`bridge/Launcher/Updater.cs`, `tools/update-manifest.ps1`).
- **Before playing, never during.** The launcher checks on start and holds Prepare and Start until the update is installed. A running game is never touched.
- **Only what changed.** A part that didn't change keeps the zip of an earlier release, so a typical update is a few MB. Old releases therefore stay on GitHub.
- **Versions split the queues.** Players only meet with the same card database and peer protocol, so a release separates updated players from the rest until they restart the launcher. Coordinator changes stay compatible with the previous release and are deployed before it.
- **Forks** that publish their own builds make their own key (`tools/update-key.ps1` writes its public half into `bridge/Launcher/UpdateKey.cs`) and point `Updater.DefaultManifestUrl` at their own releases.

## Where to look

| To change... | Start in |
|---|---|
| What the client is patched to do | `bridge/Patcher`, then `bridge/ForgeBridge` |
| Lobby behaviour (decks, events, drafts, rewards) | `forge-gui-mtga`: `forge.mtga.fd` |
| How a game looks in the client | `forge-gui-mtga`: Match Door and state sync (`forge.mtga.net`, `forge.mtga.forge`) |
| Online play | `forge-gui-mtga`: `forge.mtga.peer`; `coordinator/src/index.ts` and `tables.ts` |
| Accounts, ranks, XP, quests | `coordinator/src/*.ts`, migrations in `coordinator/migrations` |

## Private Commander

The launcher's local Front Door offers **Custom Play: Commander** when its Commander adapter is enabled. `ForgeBridge.CommanderMenu` composes the existing Play blade, deck picker and Friends controls. `forge.mtga.peer.CommanderMenu` adapts its authenticated loopback commands to `CommanderLobby`, the shared lobby used by the standalone diagnostic window as well. Forge validates the chosen decks and freezes two to four occupied seats before one `ForgeMatch` starts. The host chooses AI decks, behaviour and action pacing. Empty slots create no players.

| Boundary | Ownership and invariants |
|---|---|
| Authoritative rules and input | `ForgeMatch`, `ForgeBackend` and the Forge engine own rules, controller decisions, current requests and results. `HostedSeat` checks connection generation and request identity before a reply reaches the game. Pacing waits after a visible action has been published and outside input and transport locks. |
| Roster and projection | The frozen roster separates logical seat, Forge player, native seat, connection and display name. `StateSync` cyclically projects each human as native seat 1 and translates seat-aware zones, viewers, owners, controllers and combat references. Elimination leaves positions stable. Each socket gets its own filtered serialization. The host's process can read submitted decks and the full authoritative game. |
| Native battlefield | `CommanderOverviewPatch` binds to the original Arena holders, camera, target input and versus scene. `CommanderTable`, `CommanderNavigation`, `CommanderTransfers` and `CommanderDamageHud` present the fixed quadrant table, public counts, focus and native animations. Ordinary two-player layout uses stock paths. Authoritative public decision, turn and commander damage information travels in optional message extensions. |
| Cosmetics | Selected avatar and sleeve IDs come from the existing profile and deck cosmetics, freeze with the roster and are projected to each viewer. The client resolves its installed assets and uses fallbacks for unavailable IDs. No cosmetic asset transfer is required. |

### Invitations and transport

- Solo stays local. Direct LAN uses pinned host TLS and seat-specific credentials. Internet tables use outbound WebSockets to the existing coordinator `TableQueue` and `TableRoom`. `CommanderRelay` adapts the ordered relay bytes to distinct TLS connections for each guest. The host enters the queue first and uses relay slot 0. Relay slots are transport addresses independent of Forge seats. The namespace, protocol and database fingerprint keep Commander rooms apart from ordinary draft and incompatible builds. New private Commander room keys carry the expected human count. The Worker seats those rooms on the final arrival and keeps the existing deadline for incomplete rooms. Legacy keys and Draft use the existing table capacity and timer.
- Manual invitations carry room and seat material and pin the host certificate. Keep them private. `CommanderFriendInvites` uses namespaced authenticated friend messages to exchange ephemeral keys. `CommanderInviteCrypto` uses X25519 and AES-GCM for the grant and Ed25519 for proof that admission uses the intended recipient's key. Invitation acceptance, actual roster admission and readiness are separate states. The coordinator handles social metadata and opaque relay bytes. Plaintext decks and private game state stay inside guest-to-host TLS.
- The room boundary and Forge game are distinct. Relay gathering is timed, the human cohort is fixed after formation, and the room expires after three hours. Guests normally have a 120-second detachable seat and can rejoin with their existing grant using a fresh Arena process. Explicit departure or expiry concedes the guest where Forge can safely continue. Host elimination keeps the match live. Host departure can close it.
- Eliminated players keep public spectator views and lose action admission. Final results or terminal transport failures clear the room and return to the menu or launcher. The bridge never broadens private visibility for a reconnect or spectator.

### Compatibility and limitations

Build the client with the matching Forge `mtga` adapter and engine revision. The relay checks its Commander protocol and Arena database fingerprint. The native patcher depends on the installed Arena assemblies. Use the same supported build on both sides and rerun the [compatibility checks](development.md#commander-development) after an Arena update. The Worker uses the existing social and table relay contract.

An interrupted complex rules decision can require graceful termination. Rejoin uses a fresh client process when the existing process cannot resume. The native deck editor retains its existing format and card availability constraints. The picker offers an alternate list view. Match-owned cosmetics are asset identifiers resolved by each local installation. See [distribution](DISTRIBUTION.md) for source and asset boundaries.
