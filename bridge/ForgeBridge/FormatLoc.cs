using System.Collections.Generic;
using Core.Code.Localization;
using Wizards.Mtga;
using Wotc.Mtga.Loc;

namespace ForgeBridge
{
    /// <summary>
    /// Labels for the deck formats the local Front Door defines from Forge's format list. The client shows a format as
    /// loc key MainNav/DeckFormat/&lt;Name&gt; ("LOCME: Name" without one); Modern, Legacy, Vintage, Premodern and Commander have no
    /// key in the client's localization DB, and some keys carry Arena wording ("Arena Pioneer").
    /// Inserted first into the client's CompositeLocProvider, so these win over the SQL localization DB.
    /// </summary>
    public sealed class FormatLoc : IClientLocProvider
    {
        private static readonly Dictionary<string, string> Text = new Dictionary<string, string>
        {
            // the direct challenge screen's deck types are rebuilt by ChallengeSlots: Standard / Pioneer / Modern / Legacy / Vintage / Pauper / Premodern / Brawl / Historic / Timeless
            { "MainNav/PrivateGame/DeckType_60_Card", "Standard" },
            { "MainNav/PrivateGame/DeckType_Brawl", "Pioneer" },
            { "MainNav/PrivateGame/DeckType_60_Card_Alchemy", "Modern" },
            { "Forge/Challenge/DeckType_Legacy", "Legacy" },
            { "Forge/Challenge/DeckType_Vintage", "Vintage" },
            { "Forge/Challenge/DeckType_Pauper", "Pauper" },
            { "Forge/Challenge/DeckType_Premodern", "Premodern" },
            { "Forge/Challenge/DeckType_Brawl", "Brawl" },
            { "Forge/Challenge/DeckType_Historic", "Historic" },
            { "Forge/Challenge/DeckType_Timeless", "Timeless (All Cards)" },
            { "Forge/Challenge/DeckType_Forty", "40-Card Deck" },
            { "Forge/Challenge/DeckType_Commander", "Commander" },
            { "MainNav/DeckFormat/Timeless", "Timeless (All Cards)" },
            { "MainNav/DeckFormat/Pioneer", "Pioneer" },
            { "MainNav/DeckFormat/Modern", "Modern" },
            { "MainNav/DeckFormat/Legacy", "Legacy" },
            { "MainNav/DeckFormat/Vintage", "Vintage" },
            { "MainNav/DeckFormat/Premodern", "Premodern" },
            { "MainNav/DeckFormat/Commander", "Commander" },
            { "MainNav/DeckFormat/Brawl", "Brawl" },
            { "MainNav/DeckFormat/Archenemy", "Brawl or Commander" },
            { "MainNav/DeckFormat/Momir", "Momir Basic" },
            { "MainNav/DeckFormat/Draft", "Draft" },
            { "MainNav/DeckFormat/Ambiguous", "All cards" },
            { "MainNav/Settings/ReportABug/Support_URL", "https://mtgaforge.com" },
            { "MainNav/Profile/Tabs/OverviewTab", "Overview" },
            { "MainNav/Profile/Tabs/CustomizationTab", "Customization" },
            { "MainNav/Profile/Tabs/FavoriteStores", "Favorite Stores" },
            { "MainNav/DeckFormatInfo/Standard", "Standard as Forge defines it." },
            { "MainNav/DeckFormatInfo/Pioneer", "Cards from Return to Ravnica onward, with Forge's Pioneer ban list." },
            { "MainNav/DeckFormatInfo/Modern", "Cards from Eighth Edition onward, with Forge's Modern ban list." },
            { "MainNav/DeckFormatInfo/Legacy", "Every card, with Forge's Legacy ban list." },
            { "MainNav/DeckFormatInfo/Vintage", "Every card, with Forge's Vintage restricted list (one copy)." },
            { "MainNav/DeckFormatInfo/Premodern", "Cards from Fourth Edition to Scourge (the 1995-2003 card frame), with Forge's Premodern ban list." },
            { "MainNav/DeckFormatInfo/Brawl", "Arena's Brawl: a legendary creature or planeswalker plus 99 other cards of its colors, one copy of each (basic lands excepted), no sideboard. 25 life, free first mulligan. Every card on Arena, with Arena's Brawl ban list." },
            { "MainNav/DeckFormatInfo/Archenemy", "Archenemy: Sparky takes a Brawl deck or a Commander deck: any card legal in either, led by a commander either allows." },
            { "MainNav/DeckFormatInfo/Momir", "Momir Basic: 60 basic lands, nothing else. Momir Vig's avatar turns lands into creatures." },
            { "MainNav/DeckFormatInfo/Pauper", "Cards printed at common, with Forge's Pauper ban list." },
            { "MainNav/DeckFormatInfo/Commander", "Commander (EDH): a legendary creature plus 99 other cards of its colors, one copy of each (basic lands excepted). 40 life, 21 commander damage. Every card Forge implements, with the Commander ban list." },
            // the play blade's Brawl tab holds the Brawl and Commander queues
            { "PlayBlade/FindMatch/PlayBlade_FindMatch_Title_Brawl", "EDH" },
            { "Forge/Commander/NextTurn", "Next Turn" },
            { "MainNav/DeckFormatInfo/Historic", "Historic as Forge defines it." },
            { "MainNav/DeckFormatInfo/Alchemy", "Every card Forge implements, rebalanced versions included." },
            { "MainNav/DeckFormatInfo/Ambiguous", "No format chosen yet: every card is shown." },
            { "MainNav/DeckFormatInfo/Draft", "A drafted deck kept in your decks: 40 cards, any card allowed." },
            { "MainNav/DeckFormatInfo/Timeless", "Every card Forge implements, with no ban or restricted list: play any decks against each other. Bot matches accept decks of any format." },
            // the draft events' prize for winning out (FrontDoor StartHook token definition Forge_EventChampion)
            { "Forge/Token/EventChampionSingular", "Event Champion" },
            { "Forge/Token/EventChampionPlural", "Event Champion" },
            { "Forge/Token/EventChampion_Desc", "Congratulations on winning the event!" },
            // home carousel banners (FrontDoor CarouselGetCarouselItems)
            { "Forge/Carousel/ForgeWelcome_Title", "Welcome to MTGA Forge!" },
            { "Forge/Carousel/ForgeWelcome_Desc", "Enjoy all your favorite formats" },
            { "Forge/Carousel/ForgeDiscord_Title", "Join the MTGA Forge Discord" },
            { "Forge/Carousel/ForgeDiscord_Desc", "Find opponents, get help and report bugs" },
            // daily quests (coordinator quests.ts POOL, server DailyQuests): "<kind>_Text" with {quantity} = the goal, the reward {number} XP
            { "Forge/Quest/PlayVintage_Text", "Play {quantity} Vintage match" },
            { "Forge/Quest/PlayLegacy_Text", "Play {quantity} Legacy match" },
            { "Forge/Quest/PlayPauper_Text", "Play {quantity} Pauper matches" },
            { "Forge/Quest/PlayPremodern_Text", "Play {quantity} Premodern matches" },
            { "Forge/Quest/PlayModern_Text", "Play {quantity} Modern matches" },
            { "Forge/Quest/PlayPioneer_Text", "Play {quantity} Pioneer matches" },
            { "Forge/Quest/WinStandard_Text", "Win {quantity} Standard match" },
            { "Forge/Quest/PlayMomir_Text", "Play {quantity} Momir Basic matches" },
            { "Forge/Quest/PlayRanked_Text", "Play {quantity} Ranked matches" },
            { "Forge/Quest/PlayDraft_Text", "Play {quantity} draft matches" },
            { "Forge/Quest/AttackCreatures_Text", "Attack with {quantity} creatures" },
            { "Forge/Quest/CastWhiteSpells_Text", "Cast {quantity} white spells" },
            { "Forge/Quest/CastBlueSpells_Text", "Cast {quantity} blue spells" },
            { "Forge/Quest/CastBlackSpells_Text", "Cast {quantity} black spells" },
            { "Forge/Quest/CastRedSpells_Text", "Cast {quantity} red spells" },
            { "Forge/Quest/CastGreenSpells_Text", "Cast {quantity} green spells" },
            { "Forge/Quest/CastInstantsSorceries_Text", "Cast {quantity} instants or sorceries" },
            { "Forge/Quest/CastCreatures_Text", "Cast {quantity} creature spells" },
            { "Forge/Quest/PlayLands_Text", "Play {quantity} lands" },
            { "Forge/Quest/DealDamage_Text", "Deal {quantity} damage to your opponents" },
            { "Forge/Quest/KillCreatures_Text", "{quantity} of your opponents' creatures die" },
            { "Forge/Quest/CastArtifactsEnchantments_Text", "Cast {quantity} artifact or enchantment spells" },
            { "Forge/Quest/Reward_XP", "{number} Mastery XP" },
            { "Forge/Quest/Reward_XP_Desc", "Mastery XP" },
        };

        /// <summary>Call after the localization DB is loaded (it is only loaded while the composite has fewer than 2 providers).</summary>
        public static void Install()
        {
            if (Pantry.Get<IClientLocProvider>() is CompositeLocProvider composite)
            {
                composite.InsertProvider(new FormatLoc());
                Log.Info("format labels installed (" + Text.Count + " keys)");
            }
            else Log.Error("format labels: no CompositeLocProvider");
        }

        private const string DraftTitle = "Events/Event_Title_QuickDraft_";
        private const string DraftDesc = "Events/Event_Desc_QuickDraft_";

        private const string PremierTitle = "Events/Event_Title_PremierDraft_";
        private const string PremierDesc = "Events/Event_Desc_PremierDraft_";

        /// <summary>
        /// Quick draft events are one per Forge set (QuickDraft_&lt;SET&gt;), premier drafts PremierDraft_&lt;SET&gt; or
        /// PremierDraft_VCUBE: their labels are derived from the set code.
        /// </summary>
        private static bool TryDraft(string key, out string loc)
        {
            loc = null;
            if (key == null) return false;
            if (key.StartsWith(DraftTitle)) loc = SetBlurbs.Title(key.Substring(DraftTitle.Length));
            else if (key.StartsWith(DraftDesc)) loc = SetBlurbs.Of(key.Substring(DraftDesc.Length));
            else if (key.StartsWith(PremierTitle)) loc = SetBlurbs.PremierTitle(key.Substring(PremierTitle.Length));
            else if (key.StartsWith(PremierDesc)) loc = SetBlurbs.PremierOf(key.Substring(PremierDesc.Length));
            return loc != null;
        }

        private const string EventTitle = "Events/Event_Title_";
        private const string EventDesc = "Events/Event_Desc_";

        private static readonly string[] QueueFormats = { "Standard", "Pioneer", "Modern", "Legacy", "Vintage", "Pauper", "Premodern", "Brawl", "Commander", "Momir" };

        /// <summary>
        /// Play blade queues are events named BotPlay_&lt;Format&gt; / CasualPlay_&lt;Format&gt; / RankedPlay_&lt;Format&gt; (formats: <see cref="QueueFormats"/>, the server's PlayQueues.FORMATS):
        /// Bot Play is against the Forge AI, Casual Play and Ranked against another player.
        /// </summary>
        private static bool TryQueue(string key, out string loc)
        {
            loc = null;
            if (key == null) return false;
            bool title = key.StartsWith(EventTitle), desc = key.StartsWith(EventDesc);
            if (!title && !desc) return false;
            string name = key.Substring(title ? EventTitle.Length : EventDesc.Length);
            if (name == CommanderMenu.CustomEvent)
            {
                loc = title ? "Custom Play: Commander" : "Play against AI or host or join a private Commander table.";
                return true;
            }
            int us = name.IndexOf('_');
            if (us < 0) return false;
            string mode = name.Substring(0, us), format = name.Substring(us + 1);
            // Bot Play also has a best-of-three event, BotPlay_<Format>_BO3
            bool bo3 = format.EndsWith("_BO3");
            if (bo3) format = format.Substring(0, format.Length - 4);
            if (System.Array.IndexOf(QueueFormats, format) < 0) return false;
            if ((format == "Momir") != (mode == "MomirPlay")) return false;       // Momir Basic has its own queue and no other
            if (mode == "MomirPlay")
            {
                if (bo3) return false;
                loc = title ? "Momir Basic" : "Play Momir Basic against another player (or, if nobody is queueing, the Forge AI): a deck of 60 basic lands and Momir Vig's avatar. "
                    + "Pay X mana and discard a card to create a copy of a random creature with mana value X, once each turn. Casual: Mastery XP only, no rank.";
                return true;
            }
            bool edh = format == "Brawl" || format == "Commander";
            if (bo3 && (mode != "BotPlay" && mode != "RankedPlay" || edh)) return false;       // Brawl and Commander are best of one
            if (mode == "RankedPlay" && edh) return false;
            if (mode == "BotPlay" && bo3)
                loc = title ? "Bot Play: " + format + " (Best of 3)" : "Play a best-of-three " + format + " match against the Forge AI, with sideboarding between games. Only decks legal in " + format + " can be chosen.";
            else if (mode == "RankedPlay" && bo3)
                loc = title ? "Ranked: " + format + " (Best of 3)" : "Climb the Constructed ladder in " + format + " with a best-of-three match against another player, with sideboarding between games. Every ranked format shares one rank. Only decks legal in " + format + " can be chosen.";
            else if (mode == "BotPlay")
                loc = title ? "Bot Play: " + format : "Play a " + format + " deck against the Forge AI. Only decks legal in " + format + " can be chosen.";
            else if (mode == "CasualPlay")
                loc = title ? "Casual Play: " + format : "Play a casual " + format + " match against another player. Only decks legal in " + format + " can be chosen.";
            else if (mode == "RankedPlay")
                loc = title ? "Ranked: " + format : "Climb the Constructed ladder in " + format + " against another player. Every ranked format shares one rank. Only decks legal in " + format + " can be chosen.";
            return loc != null;
        }

        private const string WinsTitle = "Events/Forge_Wins_";
        private const string WinsDesc = "Events/Forge_Wins_Desc_";
        private const string WinsFinal = "Events/Forge_Wins_Final_";   // the last bubble, the one with the prize

        /// <summary>Win track bubbles of the draft events (no rewards offline): "3 Wins" / "Win 3 matches in this event."</summary>
        private static bool TryWins(string key, out string loc)
        {
            loc = null;
            if (key == null) return false;
            int n;
            if (key.StartsWith(WinsFinal) && int.TryParse(key.Substring(WinsFinal.Length), out n))
                loc = "Win " + n + " matches to complete the event and earn the Event Champion token.";
            else if (key.StartsWith(WinsDesc) && int.TryParse(key.Substring(WinsDesc.Length), out n))
                loc = n == 0 ? "Your record starts here." : "Win " + n + (n == 1 ? " match" : " matches") + " in this event.";
            else if (key.StartsWith(WinsTitle) && int.TryParse(key.Substring(WinsTitle.Length), out n))
                loc = n + (n == 1 ? " Win" : " Wins");
            return loc != null;
        }

        private const string ArchTitle = "Events/Event_Title_Archenemy_Sparky";
        private const string ArchDesc = "Events/Event_Desc_Archenemy_Sparky";
        private const string ArchWins = "Events/Forge_Arch_Wins_";           // + n: the bubble of n cleared stages; Desc_ and Final_ variants
        private static readonly string[] ArchStages = { "Sparky", "Enraged Sparky", "Sparky Unleashed" };

        /// <summary>Archenemy: Sparky (server ArchenemyEvent): the event's title and text, and its win track of three stages.</summary>
        private static bool TryArchenemy(string key, out string loc)
        {
            loc = null;
            if (key == null) return false;
            if (key == ArchTitle) loc = "Archenemy: Sparky";
            else if (key == ArchDesc)
                loc = "Three Brawl/Commander matches against Sparky, the Archenemy: Sparky, Enraged Sparky and Sparky Unleashed. He plays first, starts with more life, brings the power nine and sets a scheme in motion every turn. Each stage you beat for the first time pays 10,000 Mastery XP. Lose as often as you like.";
            else if (key.StartsWith(ArchWins))
            {
                string rest = key.Substring(ArchWins.Length);
                bool desc = rest.StartsWith("Desc_"), fin = rest.StartsWith("Final_");
                string num = desc ? rest.Substring(5) : fin ? rest.Substring(6) : rest;
                int n;
                if (!int.TryParse(num, out n) || n < 0 || n > 3) return false;
                if (desc || fin) loc = n == 0 ? "Your record starts here: face Sparky." : "Beat " + ArchStages[n - 1] + " for the first time to earn 10,000 Mastery XP (once)." + (n == 3 ? " You can keep playing him." : "");
                else loc = ArchStages[0];
            }
            return loc != null;
        }

        private static bool TryGet(string key, out string loc) => Text.TryGetValue(key, out loc) || TryDraft(key, out loc) || TryQueue(key, out loc) || TryWins(key, out loc) || TryArchenemy(key, out loc)
            || TryMastery(key, out loc);

        private const string TrackTitle = "MainNav/BattlePass/BattlePass_";
        private const string MasteryKind = "Forge/Mastery/Kind_";
        private const string MasteryItem = "Forge/Mastery/Item/";

        /// <summary>
        /// The mastery track (server MasteryTrack): it borrows the art of one of the client's set tracks (BattlePass_&lt;SET&gt;), whose
        /// name becomes "Forge" ("Forge Mastery"); its rewards are "Forge/Mastery/Kind_&lt;kind&gt;" and "Forge/Mastery/Item/&lt;cosmetic id&gt;".
        /// </summary>
        private static bool TryMastery(string key, out string loc)
        {
            loc = null;
            if (key == null) return false;
            if (key.StartsWith(TrackTitle)) loc = "Forge";
            else if (key.StartsWith(MasteryKind))
            {
                switch (key.Substring(MasteryKind.Length))
                {
                    case "avatar": loc = "Avatar"; break;
                    case "sleeve": loc = "Card Sleeve"; break;
                    case "pet": loc = "Companion"; break;
                    case "sticker": loc = "Sticker"; break;
                    case "phrase": loc = "Emote"; break;
                    case "title": loc = "Title"; break;
                }
            }
            else if (key.StartsWith(MasteryItem)) loc = CosmeticName(key.Substring(MasteryItem.Length));
            return loc != null;
        }

        /// <summary>A readable name from a cosmetic id: Avatar_Basic_JaceBeleren -> "Jace Beleren", AFR_Dragon.Level2 -> "AFR Dragon (Level 2)".</summary>
        internal static string CosmeticName(string id)
        {
            // the client's own names first: sleeves and avatars have them
            string own = id.StartsWith("CardBack_") ? "MainNav/DeckBuilder/Sleeves/" + id : id.StartsWith("Avatar_") ? "MainNav/Profile/Avatars/" + id + "_Name" : null;
            if (own != null)
            {
                string text = Pantry.Get<IClientLocProvider>()?.GetLocalizedText(own);
                if (!string.IsNullOrEmpty(text) && !text.StartsWith("LOCME")) return text;
            }
            if (id.StartsWith("Title_"))
            {
                // Title_<group>_<name> was built from the client's key Titles/<group>/<name> (server CosmeticCatalog)
                int us = id.IndexOf('_', 6);
                string titleKey = us > 0 ? "Titles/" + id.Substring(6, us - 6) + "/" + id.Substring(us + 1) : null;
                string text = titleKey == null ? null : (Pantry.Get<IClientLocProvider>()?.GetLocalizedText(titleKey));
                if (!string.IsNullOrEmpty(text)) return text;
            }
            string variant = null;
            int dot = id.IndexOf('.');
            if (dot > 0) { variant = id.Substring(dot + 1); id = id.Substring(0, dot); }
            foreach (var prefix in new[] { "Avatar_Basic_", "Avatar_", "CardBack_", "Phrase_", "Sticker_", "Title_" })
                if (id.StartsWith(prefix)) { id = id.Substring(prefix.Length); break; }
            string name = Words(id.Replace('_', ' '));
            return variant == null ? name : name + " (" + Words(variant) + ")";
        }

        /// <summary>"JaceBeleren" -> "Jace Beleren", "Level2" -> "Level 2".</summary>
        private static string Words(string s)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (i > 0 && s[i - 1] != ' ' && ((char.IsUpper(c) && char.IsLower(s[i - 1])) || (char.IsDigit(c) && char.IsLetter(s[i - 1])))) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        public string GetLocalizedText(string key, params (string, string)[] locParams)
        {
            return TryGet(key, out var s) ? Fill(s, locParams) : null;
        }

        public bool TryGetLocalizedTextForLanguage(string key, string overrideLangCode, (string, string)[] locParams, out string loc)
        {
            if (!TryGet(key, out loc)) return false;
            loc = Fill(loc, locParams);
            return true;
        }

        /// <summary>"{quantity}" -> the parameter's value (the client's own providers substitute their parameters the same way).</summary>
        private static string Fill(string text, (string, string)[] locParams)
        {
            if (locParams == null || text == null || text.IndexOf('{') < 0) return text;
            foreach (var (name, value) in locParams) text = text.Replace("{" + name + "}", value);
            return text;
        }

        public string GetLocalizedTextForLanguage(string key, string overrideLangCode, params (string, string)[] locParams)
        {
            return GetLocalizedText(key, locParams);
        }

        public bool DoesContainTranslation(string key) => TryGet(key, out _);

        public bool IsDisposed() => false;

        public IEnumerable<string> GetKeys() => Text.Keys;

        public void OpenConnection() { }

        public void CloseConnection() { }
    }
}
