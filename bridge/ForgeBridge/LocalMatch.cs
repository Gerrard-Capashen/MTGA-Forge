using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Core.Code.AssetLookupTree.AssetLookup;
using Newtonsoft.Json.Linq;
using Wizards.Mtga;
using Wizards.Mtga.FrontDoorModels;

namespace ForgeBridge
{
    /// <summary>Builds the match description the Front Door would normally push, pointing at the local Match Door.</summary>
    public static class LocalMatch
    {
        public static string Host = Environment.GetEnvironmentVariable("FORGEBRIDGE_HOST") ?? "127.0.0.1";
        public static int Port = int.TryParse(Environment.GetEnvironmentVariable("FORGEBRIDGE_PORT"), out var p) ? p : 30003;
        internal static int CommanderSeatCount { get; private set; }
        internal static bool CommanderOverview => CommanderSeatCount > 2;
        private static bool[] commanderAiSeats = Array.Empty<bool>();
        internal static bool CommanderAi(uint seat) => seat > 0 && seat <= commanderAiSeats.Length && commanderAiSeats[seat - 1];
        private static int[] commanderLogicalSeats = Array.Empty<int>();
        internal static bool CommanderHost { get; private set; } = Environment.GetEnvironmentVariable("FORGEBRIDGE_COMMANDER_HOST") == "1";
        internal static void SetCommanderHost(bool host) => CommanderHost = host;
        internal static void ResetCommander()
        {
            CommanderSeatCount = 0;
            commanderAiSeats = Array.Empty<bool>();
            commanderLogicalSeats = Array.Empty<int>();
            CommanderHost = false;
        }

        internal static int CommanderLogicalSeat(uint protocolSeat) =>
            protocolSeat > 0 && protocolSeat <= commanderLogicalSeats.Length
                ? commanderLogicalSeats[protocolSeat - 1] : 0;

        public static void InstallCertificateTrust()
        {
            // Only our self-signed local certificate (subject == issuer == CN=localhost) is accepted; everything else
            // keeps the normal validation result.
            ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                var c = cert as X509Certificate2 ?? (cert == null ? null : new X509Certificate2(cert));
                bool ours = c != null && c.Subject == "CN=localhost" && c.Issuer == c.Subject;
                Log.Info("TLS validation errors=" + errors + " subject=" + c?.Subject + " -> " + (ours ? "ACCEPT (local cert)" : "REJECT"));
                return ours;
            };
        }

        private static MatchPlayerConfig Player(uint seat, string name, bool dev = false) => new MatchPlayerConfig
        {
            SeatId = seat,
            TeamId = seat,
            ScreenName = name,
            IsWotc = dev,
            RankClass = "None",
            RankTier = 0,
            Commanders = new ClientCommanderInfo[0],
            VanitySelections = new Wizards.Mtga.Inventory.ClientVanitySelectionsV3
            {
                avatarSelection = null,
                cardBackSelection = null,
                titleSelection = null,
                emoteSelections = new List<string>(),
                petSelection = null,
            },
        };

        public static NewMatchCreatedConfig BuildConfig()
        {
            var roster = Environment.GetEnvironmentVariable("FORGEBRIDGE_COMMANDER_ROSTER");
            return Config(Host, Port, string.IsNullOrEmpty(roster)
                ? new[] { Player(1, LocalAccountClient.DisplayName, LocalProfile.IsDev), Player(2, "Forge AI") }
                : CommanderPlayers(JArray.Parse(roster)));
        }

        internal static NewMatchCreatedConfig BuildCommanderConfig(int port, JArray roster)
        {
            if (Host != "127.0.0.1" || port < 1 || port > 65535)
                throw new InvalidOperationException("Private Commander requires a loopback match connection.");
            return Config("127.0.0.1", port, CommanderPlayers(roster));
        }

        private static NewMatchCreatedConfig Config(string host, int port, MatchPlayerConfig[] players)
        {
            return new NewMatchCreatedConfig
            {
                controllerFabricUri = "fabric:/forge/local-match-1",
                matchEndpointHost = host,
                matchEndpointPort = port,
                eventId = "ForgeLocal",
                matchId = "local-match-1",
                matchType = MatchType.Queue,
                battlefield = "",
                clientMetadata = new Dictionary<string, string>(),
                PlayerInfos = players,
                YourSeatId = 1,
            };
        }

        private static MatchPlayerConfig[] CommanderPlayers(JArray entries)
        {
            if (Host != "127.0.0.1")
                throw new InvalidOperationException("Private Commander requires a loopback match connection.");
            if (entries.Count < 2 || entries.Count > 4)
                throw new InvalidOperationException("Commander requires two to four occupied seats.");
            var players = new MatchPlayerConfig[entries.Count];
            var logicalSeats = new int[players.Length];
            var aiSeats = new bool[players.Length];
            var seen = new HashSet<int>();
            bool solo = entries.Skip(1).All(entry => (bool?)entry["ai"] == true);
            var assets = Pantry.Get<AssetLookupManager>()?.AssetLookupSystem;
            for (int index = 0; index < players.Length; index++)
            {
                int logical = (int?)entries[index]["logicalSeat"] ?? 0;
                if (logical > 0 && logical <= players.Length && seen.Add(logical))
                    logicalSeats[index] = logical;
                var player = Player((uint)index + 1, (string)entries[index]["name"]);
                string avatar = (string)entries[index]["avatar"];
                if (string.IsNullOrWhiteSpace(avatar) && entries.Count > 2 && solo && index == 0)
                    avatar = LocalProfile.Avatar;
                if (!string.IsNullOrWhiteSpace(avatar) && (assets == null ||
                    !string.IsNullOrEmpty(ProfileUtilities.GetAvatarBustImagePath(assets.Value, avatar))))
                    player.VanitySelections.avatarSelection = avatar;
                else if (entries.Count > 2)
                    player.VanitySelections.avatarSelection = CommanderVersus.DefaultForSeat(logical);
                string sleeve = (string)entries[index]["sleeve"];
                if (!string.IsNullOrWhiteSpace(sleeve)) player.VanitySelections.cardBackSelection = sleeve;
                aiSeats[index] = (bool?)entries[index]["ai"] ?? false;
                var ids = (Newtonsoft.Json.Linq.JArray)entries[index]["commanders"];
                if (ids.Count < 1 || ids.Count > 2)
                    throw new InvalidOperationException("Each player requires one or two commanders.");
                player.Commanders = new ClientCommanderInfo[ids.Count];
                for (int i = 0; i < ids.Count; i++)
                {
                    var id = (uint)ids[i];
                    if (id == 0) throw new InvalidOperationException("Commander group ID is missing.");
                    player.Commanders[i] = new ClientCommanderInfo { GrpId = id };
                }
                players[index] = player;
            }
            CommanderSeatCount = entries.Count;
            commanderAiSeats = aiSeats;
            // Older launch data has no shared identity for decorative colours.
            commanderLogicalSeats = seen.Count == players.Length ? logicalSeats : Array.Empty<int>();
            return players;
        }
    }
}
