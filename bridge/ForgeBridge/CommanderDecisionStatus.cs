using System.Runtime.CompilerServices;
using Google.Protobuf;
using GreClient.Rules;
using Wotc.Mtga.DuelScene;
using Wotc.Mtgo.Gre.External.Messaging;

namespace ForgeBridge
{
    public sealed class CommanderDecisionStatus
    {
        private const uint StatusTag = 51095 << 3;
        private const uint AnyChoice = 2u | (2u << 3) | (2u << 6) | (2u << 9);
        private static readonly ConditionalWeakTable<GreInterface, CommanderDecisionStatus> Sessions =
            new ConditionalWeakTable<GreInterface, CommanderDecisionStatus>();
        private volatile uint seats;
        private volatile uint prioritySeat;

        internal static CommanderDecisionStatus For(GameManager game) =>
            game.MatchManager?.GreInterface is GreInterface gre ? Sessions.GetOrCreateValue(gre) : null;

        internal string Marker(uint seat)
        {
            if (seat < 1 || seat > 4) return "";
            var value = (seats >> (3 * (int)(seat - 1))) & 7;
            if ((value & 4) != 0) return "Reconnecting";
            if ((value & 2) != 0) return "Choosing";
            return (value & 1) != 0 || (seats & AnyChoice) == 0 && seat == prioritySeat ? "Priority" : "";
        }

        // Intercept only the Forge envelope before it enters the native GRE update queue.
        public static bool Observe(MatchManager match, GREToClientMessage message)
        {
            if (CommanderTable.HasMultiplayerRoster) CommanderDamageState.Observe(match, message.GameStateMessage);
            if (!LocalMatch.CommanderOverview || match.GreInterface is not GreInterface gre) return false;
            var status = Sessions.GetOrCreateValue(gre);
            var turn = message.GameStateMessage?.TurnInfo;
            if (turn != null) status.prioritySeat = turn.PriorityPlayer;
            if (message.UiMessage?.CalculateSize() != 0) return false;
            var input = new CodedInputStream(message.ToByteArray());
            for (uint tag; (tag = input.ReadTag()) != 0;)
            {
                if (tag == StatusTag)
                {
                    status.seats = input.ReadUInt32();
                    return true;
                }
                input.SkipLastField();
            }
            return false;
        }
    }
}
