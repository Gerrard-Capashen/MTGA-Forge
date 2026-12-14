using System.Reflection;
using Google.Protobuf;
using GreClient.Rules;
using Wotc.Mtga.DuelScene;
using Wotc.Mtgo.Gre.External.Messaging;

namespace ForgeBridge
{
    public static class CommanderTurnLabel
    {
        private const string MyTurn = "DuelScene/ClientPrompt/PhaseStep/PhaseStep_MyTurn";
        private const string EndTurn = "DuelScene/ClientPrompt/PhaseStep/PhaseStep_EndTurn";
        private const string NextTurn = "Forge/Commander/NextTurn";
        private const string Pass = "DuelScene/ClientPrompt/PhaseStep/PhaseStep_Pass";
        private const uint TurnSeatTag = 51094 << 3;
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Gre = typeof(GameManager).GetField("_gre", Fields);
        private static readonly FieldInfo LastState = typeof(GreInterface).GetField("_lastGameStateMessage", Fields);
        private static GameManager game;
        private static TurnInfo cachedTurn;
        private static uint nextSeat;

        internal static void Attach(GameManager manager)
        {
            game = manager;
            cachedTurn = null;
            nextSeat = 0;
        }

        public static string Relabel(string nativeKey)
        {
            if (!game || !CommanderTable.HasTurnLabels || (nativeKey != MyTurn && nativeKey != EndTurn && nativeKey != Pass))
                return nativeKey;
            object gre = Gre?.GetValue(game);
            var turn = gre == null ? null : (LastState?.GetValue(gre) as GameStateMessage)?.TurnInfo;
            if (turn == null) return Pass;
            if (nativeKey == Pass)
            {
                // Arena can use generic Pass for the non-active player at the final end-step stop.
                // Leave it alone when passing would resolve a stack object or advance to another step.
                MtgGameState state = game.Context.Get<IGameStateProvider>()?.CurrentGameState;
                if (turn.Phase != Phase.Ending || turn.Step != Step.End || turn.NextStep != Step.Cleanup ||
                    state?.Stack?.CardIds.Count != 0)
                    return Pass;
            }
            if (!ReferenceEquals(turn, cachedTurn))
            {
                cachedTurn = turn;
                nextSeat = 0;
                var input = new CodedInputStream(turn.ToByteArray());
                for (uint tag; (tag = input.ReadTag()) != 0; )
                {
                    if (tag == TurnSeatTag) nextSeat = input.ReadUInt32();
                    else input.SkipLastField();
                }
            }
            // The key belongs to the ordinary priority pass, not the separate auto-pass toggle.
            // The host sends projected seat IDs, so our own seat is always 1.
            return nextSeat == 0 ? Pass : nextSeat == 1 ? MyTurn : NextTurn;
        }
    }
}
