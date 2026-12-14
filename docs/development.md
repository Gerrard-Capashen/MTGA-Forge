# Development notes

The things that are hard to learn from the code alone: how the client consumes game state, how the card database is extended, what breaks when MTGA updates, and how to test. Read [architecture.md](architecture.md) first for how the pieces fit.

## What exists

| Area | Where | State |
|---|---|---|
| Patching a copy of the install | `tools/forge-patch.ps1`, `bridge/Patcher` | Ordered, idempotent steps recorded in `<target>\forge-patch\state.json`; the install is only read |
| Client-side code | `bridge/ForgeBridge` | Local login and Front Door, social features, UI tweaks (formats, decks, queues, mastery, tooltips) |
| Lobby (Front Door) | `forge.mtga.fd` | Decks, deck import, Bot Play, Casual and Ranked queues, quick and premier drafts, events, challenges, profile and cosmetics |
| Games (Match Door) | `forge.mtga.net`, `forge.mtga.forge` | Forge game state as GRE messages, client prompts as Forge decisions, best of three with sideboarding |
| Card database | `forge.mtga.CardDbBuilder` | Adds Forge cards the client lacks; art for them from Scryfall |
| Online play | `forge.mtga.peer`, `coordinator/` | Pairing, relay, draft tables, results, rank, mastery, quests, friends |
| Formats | queues and deck formats | Standard, Pioneer, Modern, Legacy, Vintage, Pauper, Premodern, Brawl, Commander, Momir Basic, the Archenemy event |

## How the client consumes game state

The client is thin: it renders `GameStateMessage`s and answers prompts. The server does all the rules. What it needs from us:

- **Diffs, not snapshots.** A diff is merged into the last full state. The client derives events by itself only for zone membership, power/toughness, damage, attack and block state, summoning sickness, grpId and visibility. Everything else animates only through annotations:
  - turn change: `NewTurnStarted` (affector = active seat); phase ladder: `PhaseOrStepModified`
  - tap/untap: `TappedUntappedPermanent`; life: `ModifiedLife` (the delta; for combat damage the affector must equal the `DamageDealt` source, or the client zeroes the damage)
  - counters: `CounterAdded`/`CounterRemoved` plus a persistent `Counter`
- **Zone moves.** Every zone change gets a new instance id. `ObjectIdChanged(orig, new)` must be followed immediately by the `ZoneTransfer` of the new id, with the transfer reason as its category. An object the client has never seen needs a `ZoneTransfer`, `TokenCreated` or `AbilityInstanceCreated`, or the client refuses actions on it. Only a mass move into a graveyard or exile may skip the transfer after its first 6 cards (`StateSync.MASS_MOVE_ANIMATED`). A mulligan redraws 7 cards from the library, so library to hand never skips. Tokens, spell copies (Forge's `COPIED_SPELL`) and emblems that appear out of nowhere get `TokenCreated`.
- **Phasing.** Arena keeps a phased-out permanent as the same object in the shared `PhasedOut` zone (23). The client still draws it on the battlefield, faded. The change is announced with `PhasedOut` / `PhasedIn` (affected = the object). Forge hides phased-out cards from `getCardsIn(Battlefield)`, so `StateSync.addPhasedOut` reads them with `getCards(false)` and keeps their battlefield id. Rig `phasing`.
- **Abilities.** Rules text, activation buttons and the loyalty UI come only from `GameObjectInfo.uniqueAbilities`. `AbilityMap` maps a Forge `SpellAbility` to the client's ability id.
- **Playable highlight.** A Cast or Activate action with a mana cost counts as affordable only if it carries `autoTapSolution.autoTapActions`.
- **Prompts.** `OptionalActionMessage` gives "Take action"/"Decline". Prompt text comes from the Prompts table of the card database (`CardDb.promptId` looks up the exact text). A question whose wording has no prompt must carry Forge's text (`PROMPT_FORGE_TEXT` + a `Text` parameter, shown by `ForgeBridge.PromptText`): prompt id 0 is shown blank. A choice among words Forge names itself (Butcher of the Horde's keyword, Bloodthorn Flail's cost) is `askTextChoice`: a `SelectNReq` over a Dynamic list of `PromptParameterIndex` ids whose parameters are `NonLocalizedString`s, which the client shows as choice buttons. The client doesn't convert mana symbols in those strings (`DynamicListTranslation` uses them as they are), but they are TextMeshPro rich text, so `textParam` turns `{3}`, `{W/U}` or `{T}` into the `<sprite="SpriteSheet_ManaIcons" name="x3">` tag `ManaUtilities.ConvertManaSymbols` would make. Modal choices are `SelectNReq` over ability ids, scry is `GroupReq`, ordering is `OrderReq`, X is `NumericInputReq`.
- **Target arrows.** While targets are chosen the client draws the arrow from `SelectTargetsReq.sourceId` (the spell on the stack). Once the spell or ability is on the stack, the arrow comes only from a persistent `TargetSpec` annotation: affector = the stack object, affected = its targets, details `index` (1-based) and `abilityGrpId` (the client's parser throws without them). `StateSync.addTargetSpecs` sends one per targeting part. The arc is a Dreamteck `SplineRenderer` ribbon turned towards `Camera.main` (under URP `Camera.current` is null). Any other camera tagged `MainCamera`, such as AssetPrep's when a duel is reached without the home page, makes it edge-on, so only the 3D arrowhead shows. `ForgeBridge.DuelCamera` unloads AssetPrep when a duel scene loads. The debug click `arrows` (FORGEBRIDGE_CLICKS) dumps cameras, scenes, splines and renderers.
- **Outside the game.** The deck's sideboard is Forge's Sideboard zone (`ForgeMatch.addSideboard`). The client draws a sideboard card only when it is a companion, so a card Wish lets you play is published as an exiled card (kept next to the hand while it has an action), and the cards Burning Wish or learn may fetch are published in the owner's Sideboard zone only while the browser asks. A sideboard card that stops being shown loses its id binding, so showing it again makes a new object. Rig `wish`.
- **Top of a library.** A card on top of any library is offered while Forge lets this player play it (Xanathar: the opponent's; Future Sight: your own). It is shown when the rules let you look at it (`StateSync.keptRevealed`) and kept next to the library's actions until it leaves the top or the permission ends. "Spend mana as though it were mana of any type" (`MayPlayIgnoreType` / `MayPlayIgnoreColor` on the play permission) makes every pip generic in the auto-tap plan. Rig `xanathar`.
- **Mulligan.** Forge's tuck is deferred: after keeping on N mulligans, the client gets the "Return N cards" `GroupReq`.
- **Trigger order.** Simultaneous triggers of one player go on the stack first, then the server asks their order with a `SelectNReq` (OptionContext `Stacking`, context `TriggeredAbility`, ids = the ability objects; the client's `TriggeredAbilityWorkflow`). The answer lists them bottom first with `OrderAsIndicated`; with the client's Auto Order Triggers setting on it answers `UseArbitrary` itself. `MagicStack.reorderTop` puts them in the chosen order. Rig `trigorder`.
- **Face-down cards in exile.** A foretold (or otherwise face-down exiled) card goes to its owner as the real card, `Private` with the owner as viewer and `isFacedown`, plus a persistent `FaceDown` annotation (`REASON` = `ReasonFaceDown`, 5 for Foretell; `abilityGrpId` = its Foretell ability). The client draws a card its viewer may see face-up. The opponent gets a hidden object. Counters on exiled cards (suspend's time counters) are published like a permanent's. A foretold card is listed with a Cast in the state's actions from the turn it is foretold (not in the request until Forge allows the cast), so the client keeps it by the hand (`AltCardHolderCalculator`: an exiled card with a state action goes by its hand). A suspended card gets a persistent `SuspendLike` annotation (affector = affected = the card, `abilityGrpid` = its Suspend ability, or 63, the bare keyword, for our generated rows): the client draws a small card with its time counters by the owner's avatar (`SuspendLikeController`; counters are copied only for an ability whose base is 63). Rigs `foretell`, `suspend`.
- **Mutate.** The over/under question is an `OptionalActionMessage` with the Mutate mechanic, the mutating card as source and both cards as recipients, prompt 143 (yes = over). The merged permanent keeps its own card as `grpId` with the top card as `overlayGrpId`; each other merged card is an object with the battlefield's zoneId (28) that the battlefield zone does not list, and a persistent `LayeredEffect` annotation (affector = that card, affected = the permanent, `abilityGrpId` 203, `isTop`, `effect_id`). From that the client builds `MutationChildren`: the "Mutations: ..." line, the merged abilities, the count badge. The mutating spell keeps its stack id and leaves the stack listing without a `ZoneTransfer`: the client reads that as a deletion of a mutation child and plays the merge onto the permanent (`MutationMergeUXEvent.IsZoneTransferDueToMutate`). With zoneId 0 the object still counts as present (`ObjectIds`), no merge runs and the card stays drawn on the stack. Rig `mutate`.
- **Hands revealed.** An opponent's hand card the player may look at (`Card.mayPlayerLook`: Telepathy's `MayLookAt`) is a known card, shown face-up in their hand like a revealed one. Rig `telepathy`.
- **Known cards in the opponent's hand.** A RevealedCard object in the opponent's hand zone is not tied to a hand card: `OpponentHandCardHolder` stamps it on any face-down card of that hand, and when the stamped card leaves, the stamp moves to another face-down card (often a fresh draw). Only stamps the face-up cards of that grpId don't cover are applied (`MayApplyBankedStamp`), so a known card is also sent as itself (`Private`, the human as viewer): then nothing is stamped on hidden cards. Rig `duress`.
- **Combat damage assignment.** `AssignDamageReq` holds one `DamageAssigner` per creature (instance, `totalDamage`); each assignment is a recipient with `minDamage` = lethal damage (the client marks it and auto-assigns by it), `maxDamage` (0 = the total) and the suggested `assignedDamage`. The attacked player or planeswalker is one more assignment when the damage may go there (trample); the client reads it as the attack quarry from the attacker's `attackTargetId` and then wants lethal on every blocker first. The answer is `AssignDamageResp` with the same assigners and the chosen amounts. The NPE uses `AutoAssignDamageWorkflow` (echoes the request). Rig `dmgassign`.
- **Unless costs.** A cost paid to prevent an effect ("unless that player sacrifices a nonland permanent") goes through `payCostToPreventEffect`; pay it with `MtgaCostDecision`, not `AiCostDecision`, or the AI picks what is sacrificed or discarded. Rig `unlesssac`.
- **Dungeons.** The client tracks a player's dungeon only through a persistent `DungeonStatus` annotation (affector = seat, details `CurrentDungeon` grpId, `CurrentDungeonZCID` instance, `CurrentRoom` room ability id). Choosing a dungeon is a `SelectNReq` of dungeon card grpIds (`DungeonSelectWorkflow`). Choosing a room is a `SelectNReq` of room ability ids. For the three AFR dungeons it opens the map picker (`DungeonRoomSelectWorkflow`, from a hardcoded id list in `SelectNRequest`), which throws without `DungeonStatus`. Undercity is our generated row, so its rooms open the generic ability browser. As an experiment, its row carries the AFR dungeon frame with only its 9 room abilities.

The direct challenge screen's first ten deck types reuse Arena's ten `ChallengeMatchTypes` (`ForgeBridge.ChallengeSlots`). The client sends a match type as `matchType.ToString()` and reads it back with `Enum.Parse`, which takes a number too, so an eleventh slot uses the undefined value 10: it travels as "10" (the 40-card slot, `ChallengeService.FORMAT_OF`). Arena's `UnifiedChallengeBladeWidget.SetChallengeOption_ChallengeType` forces the deck type spinner to position 0 for `DirectGameTournamentHistoric` and 3 for `DirectGameTournamentAlchemy` (Premodern and Timeless here). The Patcher turns those two stores into nops, or the spinner snaps back to Standard / Legacy. That also made Brawl (position 8, between them) unreachable: stepping right stopped at Premodern and jumped to Standard, stepping left from Standard landed on Timeless and jumped to Legacy.

Every Forge decision that should be the player's goes through the `MtgaController` overrides in `ForgeBackend`. A decision left to Forge's default falls back to the AI, which shows up as "the game chose for me". Check the decompiled client (`tools/decompile.ps1`) for what it expects before guessing.

## The card database

`CardDbBuilder` copies the client's own card database (snapshot in `<target>\forge-patch\carddb\pristine`) and adds every Forge card the client lacks that is legal in the configured formats:

- New rows clone a template card. Ids start at 9,000,000 (GrpId, ArtId, ability ids) and localization ids at 900,000,000, so they never clash with the client's.
- Oracle text becomes one ability per line. A line equal to an existing client ability reuses it (icons, server mapping); otherwise a new ability row is made.
- **Gotcha:** id-list columns (`ModalChildIds`, `HiddenByAbilityIds`, ...) must be NULL, never an empty string. The client parses every comma-separated part, and the deck builder crashes otherwise.
- **Flavor text.** Forge's scripts have none, and the client draws it (`FlavorTextId` on the Cards row) only in the empty text box of a card without rules text. `FlavorText` fetches it from Scryfall for those cards only (batched, cached by name in `<carddata>\flavor.json`; offline builds just leave the box empty). Scryfall's `*italic*` marks are stripped.
- The result is installed as a new `Raw_CardDatabase_<md5>.mtga` with a new main manifest listing it. The server reads the same file, so collections, formats, deck import and games pick the cards up.
- Art for generated cards (ArtId 9,000,000+) is served by the local art server from Scryfall. Split cards and Rooms get one art id per half.
- The database file name is the **card DB fingerprint** used for online pairing: two players only meet with the same MTGA build and the same builder.

## When MTGA updates

The patcher's hooks name methods in `Core.dll`. After an MTGA update:

1. `forge-patch.ps1 -Check` notices the new build, and the launcher re-patches.
2. `Patcher check-bridge` verifies that every client member ForgeBridge references still exists. A missing one stops patching with a clear error and nothing is started.
3. Typical breakages and fixes, from past updates:
   - a client class lost a constructor or method we call: replace the dependency with our own subclass (for example `OpenPromise<T>` instead of `SimplePromise<T>`)
   - promoted-set art was renamed: the patcher finds boot logo and loading textures by name pattern
   - new cosmetics appeared: the mastery track inserts them (it stays append-only for what players already earned)
   - a Front Door call moved from JSON to protobuf: the request arrives as a protobuf payload and the client only parses a protobuf answer ("Deserialization function failed for ..." in Player.log). December 2026: `MercGetSkusAndListings` (`FrontDoor.skusAndListings`; the client validates the answer's contract, one result per requested listing type). Diff the `SendMessage<T>(CmdType.X)` call sites of the old and new `SharedClientCore` to find them; new `CmdType` values that no call site uses (the December `*V2` event commands) need nothing yet
   - promo art changed shape: December 2026 the boot logo promo texture (`AssetLoad_Logo_W26`) became 4x the size with a full mip chain and the loading art lost its `_handheld` twin. `Patcher textures <MTGA_Data> [regex]` lists the textures of `resources.assets` with size and format
4. Run `tools\gen-protos.ps1` against the new client and rebuild: new enum values appear, and placeholder names sometimes get real names.
5. A new set brings new booster collations. `CollationIds` is kept by hand from the client's `CollationMapping` enum (`tools\decompile.ps1 -Assemblies SharedClientCore -Force`). Without the set's entries the event page shows no pack art.

**UI text comes from one raw file.** Every label (Play, Decks, Profile, the deck builder's buttons) is looked up in `Raw_ClientLocalization_*.mtga`, which `LoadLocDatabaseUniTask` adds only if `AssetLoader.GetRawFilePath("ClientLocalization", ...)` names a file that exists. That call takes the first matching name from the active manifests. An install can hold an old `Manifest_Localization_*` next to the current one (Steam puts back what its depot shipped), and the old one's file may be gone: the game then runs with empty labels, while numbers and mana symbols still show. `LocalDoorbell` therefore offers one manifest per category, the one with the fewest missing files, and `LocalStartup` logs `localization DB NOT loaded` when the text database is missing. The sounds work the same way: `AssetBundleAssetLoader.PrepareAssets` hands Wwise only the Audio files of the available bundles, so a missing `Manifest_Audio_*` or its files means a silent game with no error. MTGA fetches both after sign-in, so `forge-patch.ps1` refuses (exit 6, the launcher's "MTGA has not finished downloading") until the main manifest, the Localization manifest and the Audio manifest are complete, and it copies again when a copy lacks UI text or sounds that the install has downloaded since. Complete sounds can still be the wrong ones: every Wwise bank records the SDK version that built it (the uint32 after `BKHD` and its chunk size), and the client's sound engine rejects any other with `AK_WrongBankVersion` for every bank, a silent game. An install whose program files were updated before MTGA fetched the new sounds holds a complete Audio manifest of another client version. `StreamingAssets\Audio\GeneratedSoundBanks\Windows\Init.bnk` ships with the program files, so its version is the one the engine wants: `forge-patch.ps1` only counts an Audio manifest whose packages carry it (exit 7 names the install, Steam or standalone, when none does, and the copy is made again when the copy's sounds don't fit), and `LocalDoorbell` prefers such a manifest and logs an error when there is none.

## Merging upstream Forge

`forge/` tracks Card-Forge/forge as the `upstream` remote; merge `upstream/master` into `mtga` with a merge commit (the clone is shallow, so commit counts against upstream are meaningless; use `git merge-tree --write-tree mtga upstream/master` for a dry run).

- Our engine changes are a few hooks (`ComputerUtil`, `GameRules`, `CopyPermanentEffect`, `MakeCardEffect`, `Card`, `Cost`). They usually merge cleanly; the real risk is API drift in what `forge-gui-mtga` uses, which only the compile shows (for example `getUserAgent()` moving from `BuildInfo` to `IGuiBase`).
- `MtgaController` extends `PlayerControllerAi`, so upstream AI changes reach the human seat: check new `PlayerController` hooks against what it overrides.
- A new set in Forge's editions (with a booster template, in Standard) becomes `QuickDraft_<SET>` and the premier set on its own once the client has its cards. Add its name and blurb to `SetBlurbs.cs`.
- In a dev tree `forge-patch.ps1` rebuilds the card DB only when `CardDbBuilder.java` changes, not when Forge's card data does: after a merge run it with `-BuildServer -Only bridge,patch,carddb,manifest`. The new DB changes the card DB fingerprint used for online pairing.

## Testing

- **Headless self-play** (`forge.mtga.SelfPlay`): a fake client answers every request at random and checks each diff the way the real client merges it (diff chaining, zone and id consistency, annotations present, request ids valid). It runs through `tools\verify.ps1 -SkipClient`, with recipes for every queue and format.
- **Rigs** ([rigs.md](rigs.md)): deterministic test matches with fixed hands and boards, for reproducing a card interaction in the real client (`tools\play.ps1 -Rig <name>`).
- **Real client:** `tools\play.ps1` for one player against the AI. For online play, two instances on one PC:
  ```powershell
  tools\launcher.ps1 -Folder D:\MTGA-P1 -Instance 1 -Name Alice -FriendCode test
  tools\launcher.ps1 -Folder D:\MTGA-P2 -Instance 2 -Name Bob -FriendCode test
  ```
  Each folder is a full patched copy (about 14 GB). `-Instance N` shifts the ports by 100·N.
- **Coordinator:** `npm run dev`, then `npm test` (smoke, accounts, friends, challenges, results, rank, mastery, quests, tables, names). Test accounts are named `zztest...`; `npm run db:clean` removes them.
- **Logs:** the server log is in `<folder>\logs`, the client's in `%USERPROFILE%\AppData\LocalLow\Forge Bridge Project\<product>\Player.log`. Dev runs can capture every Front Door and GRE message to `tools\capture\` (`play.ps1`).

## Known gaps

- Some Forge decisions still fall back to the AI where the client has no matching prompt. Report the card; the fix is usually a new `MtgaController` override.
- Animations for a few rare state changes (some emblems, tokens moving to exile) can be missing even though the game state is right. Self-play reports them as sync findings.
- Display-only data from an online opponent is self-reported: their rank badge, cosmetics, and the names in a premier draft pod ([architecture.md](architecture.md#fair-play-and-identity-what-is-and-isnt-protected)).
- A premier draft table runs on its first player's PC: if that player quits, the others' draft ends (the client asks before quitting).

### Brawl and Commander

Brawl is Arena's format: its pool is every collectible Arena card, meaning a card in the main `[cards]` section of a set on Forge's Historic or Brawl set list, or on their `Additional` lists, minus the ban list of Forge's `Brawl` format, tabletop versions only (no "A-" cards). "Every card the client has" is wrong: the client also has cube-only cards, and Alchemy Dominaria (YDMU) lists the Power Nine under `[conjured]` (spellbook cards, never collectible). Forge's own Brawl set list lags behind Arena (Historic's is kept current), so only its ban list is used. Commander is Forge's `Commander` format (every card Forge implements, its ban list) and plays as `GameType.Commander` (40 life, commander damage) through `ForgeMatch.setCommanderGame`; any other deck with a commander plays Brawl (25 life, free mulligan). Archenemy: Sparky takes either: the client checks an event's deck against the single `DeckSelectFormat`, so its format `Archenemy` is the union of the two pools (Brawl's commander rule, the wider one). Both have Bot Play and Casual Play queues in the play blade's Brawl tab (`QueueType` "Brawl"), which `FormatLoc` names "EDH".

## Commander development

Follow [CONTRIBUTING.md](../CONTRIBUTING.md) to prepare your own Arena installation and set up Windows PowerShell, .NET SDK 8+, JDK 21, Maven and Python with protobuf. Check out the matching Commander-enabled Forge `mtga` revision under `forge/` before generating schemas. The two repositories share the contract described in [architecture](architecture.md#private-commander).

```powershell
.\tools\gen-protos.ps1 -ManagedDir '<Arena install>\MTGA_Data\Managed'
Push-Location .\forge
..\tools\apache-maven-3.9.9\bin\mvn.cmd -B -DskipTests -pl forge-gui-mtga -am test-compile dependency:build-classpath "-Dmdep.outputFile=$($PWD.Path)\..\tools\cp.txt"
Pop-Location
.\tools\forge-patch.ps1 -Target client -Source '<Arena install>'
.\test\commander\smoke.ps1 -Client .\client
```

Run Maven from the Forge root so it finds Forge's settings. The source launcher prefers the built reactor classes over cached dependencies, so engine and adapter come from the same checkout. Schemas, generated bindings and the patched Arena copy stay local. For the reviewed Arena build `2026.66.0.15036.1347143` (Unity `6000.3.14f1`), the bridge was compiled and checked against the locally installed Managed assemblies. Repeat `check-bridge` and smoke-test Play, table initialization and match exit after an Arena update. Reflection fields and native object layout need an actual client test even when the patcher accepts the signatures.

Use the standard launcher with `-Offline` and no relay environment settings to test solo. For a local Worker, pass both `-Coordinator ws://127.0.0.1:8787` and `-CommanderRelay ws://127.0.0.1:8787`. A separately authorized WSS origin can be configured through `FORGE_COMMANDER_RELAY` before starting the launcher. The standalone `-Commander` option also exposes Direct LAN and uses the same built server and decks.

For bugs, reproduce in an isolated profile with Instant AI pacing and a local Worker. Record the viewer, logical seat, approximate time and native prompt or motion. Report redacted excerpts only. Raw traffic can contain short-lived credentials and private card information. See [Commander smoke tests](../test/commander/README.md).
