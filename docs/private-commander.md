# Private Commander

Use [standard installation](../README.md#install) with a build that includes Private Commander. The host and guests need compatible builds. Launch MTGA Forge and choose **Play → EDH → Custom Play: Commander**. The menu also keeps the ordinary Bot Play and Casual Play Brawl and Commander queues where available.

## Play against AI

1. Choose **Play against AI** and configure one to three AI seats.
2. Select your deck and each AI's deck. The AI seats can mix saved decks, imports, specific Forge presets and **Random Commander Deck**.
3. Optional settings include per-seat AI behaviour and the table's **AI speed**. The host sets the pace for visible AI actions. **Instant** has no added wait. **Relaxed** starts with a 2.5-second pause for a visible stack entry. Repeated untargeted triggers from the same AI permanent get progressively shorter pauses, and the sixth and later copies in that run have no added pause. Trigger order and response windows stay the same.
4. Choose **Start match**, then **Enter match**. Solo requires no coordinator.

## Host or join a private match

Private Commander has no public matchmaking queue. Internet play requires a configured relay. Set `FORGE_COMMANDER_RELAY` to your group's WSS coordinator before launching, or pass `-CommanderRelay` to `tools/launcher.ps1`. Offline mode disables the Internet relay. The host starts with one guest seat and two AI seats. Choose AI for any vacant seats you want filled before gathering. The coordinator never replaces missing guests with bots.

1. The host chooses **Host private Commander** and sets each open seat to **Human**, **AI** or **Empty**.
2. For in-game invitations, choose **Invite friend** on a human row and select an online MTGA Forge friend. They accept in the client. An invitation can wait until the recipient returns to Home. **Accepted** means they agreed to join.
3. The host chooses **Gather invited players**. Wait for human seats to report **Connected**. For manual invitations, share each guest's **Copy invitation** privately after gathering starts. Guests select **Join private Commander**, paste their own invitation and join.
4. Each human chooses a deck. Guests select **Ready**. The host starts the game once every occupied seat is valid and ready. Each human chooses **Enter match** when offered.

An updated coordinator forms the relay room when all invited humans arrive. An older coordinator still uses timed gathering, typically 90–150 seconds. The three-hour room lifetime includes time spent in the lobby. The human relay cohort is fixed after formation. If somebody misses the room, reset gathering and send fresh invitations. **Close lobby** cancels the setup. Use only a coordinator endpoint authorized for your group. See the [architecture](architecture.md#private-commander) for the trust model.

The diagnostic **Private Commander** launcher can also use **Direct LAN** over a reachable private IPv4 address. Use the same host endpoint and ports on each machine. Copy the seat-specific invite to the guest privately. The invite pins the host certificate. LAN reachability depends on the network and VM adapter. The Internet relay needs no router, VPN or firewall configuration.

## Decks

**Saved Commander decks** uses the active MTGA Forge profile. Save or edit decks on the regular **Decks** page. The picker offers **Refresh** and **List view**. **Import Arena text** accepts a Commander section followed by a Deck section, with quantities and optional printing information. **Import Forge .dck** accepts Forge deck text. Forge validates the deck, commander lineup, colour identity and card availability. The native editor still follows its existing constraints.

Changing a deck clears the affected readiness state as applicable. Ordinary guests see deck status. The host's Forge process receives submitted lists so it can play the game.

## Battlefield and leaving

Click a player's navigation button to focus that region, and **Table overview** to return. You can switch views during targeting and combat. Native card examination, public piles and **Inspect permanents** remain available. Hover a commander damage cell to see the individual totals when a player has multiple commanders.

**Concede** gives up your seat. If the game continues, you automatically spectate. An eliminated guest can leave while the table continues. The host can spectate after elimination, but leaving the hosted match can end it for everyone. An unexpected guest disconnect normally allows 120 seconds to rejoin using the same invitation in a fresh client process. Some complex decisions can still cause the match to end. At the final result, choose **Continue**.

See [known limitations](architecture.md#compatibility-and-limitations) and [developer troubleshooting](development.md#commander-development). Report the build, role, action and time with a redacted excerpt. Keep raw traffic, invitations and private decks local.
