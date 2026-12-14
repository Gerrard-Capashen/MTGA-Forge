using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Google.Protobuf;
using Wotc.Mtgo.Gre.External.Messaging;

namespace ForgeBridge
{
    internal sealed class CommanderDamageState
    {
        private const uint RowTag = (51096 << 3) | 2;
        private static readonly ConditionalWeakTable<MatchManager, CommanderDamageState> Matches =
            new ConditionalWeakTable<MatchManager, CommanderDamageState>();

        internal sealed class Entry
        {
            internal uint Owner;
            internal string Name = "";
            internal uint Damage;
        }

        private volatile Entry[][] rows = new Entry[5][];

        internal static Entry[] Read(MatchManager manager, uint seat) =>
            seat is >= 1 and <= 4 && Matches.TryGetValue(manager, out var match) ? match.rows[seat] : null;

        internal static void Observe(MatchManager manager, GameStateMessage message)
        {
            if (message == null || message.Players.Count == 0) return;
            // Arena may replace its GreInterface while handling the opening state itself.
            var match = Matches.GetValue(manager, _ => new CommanderDamageState());
            var rows = message.Type == GameStateType.Full ? new Entry[5][] : (Entry[][])match.rows.Clone();
            foreach (var player in message.Players)
            {
                uint seat = player.SystemSeatNumber;
                if (seat is >= 1 and <= 4) rows[seat] = ReadRow(player);
            }
            match.rows = rows;
        }

        private static Entry[] ReadRow(PlayerInfo player)
        {
            var input = new CodedInputStream(player.ToByteArray());
            for (uint tag; (tag = input.ReadTag()) != 0; )
            {
                if (tag == RowTag) return ReadEntries(input.ReadBytes().ToByteArray());
                input.SkipLastField();
            }
            return null;
        }

        private static Entry[] ReadEntries(byte[] payload)
        {
            var input = new CodedInputStream(payload);
            var entries = new List<Entry>();
            for (uint tag; (tag = input.ReadTag()) != 0; )
            {
                if (tag != 10)
                {
                    input.SkipLastField();
                    continue;
                }
                var fields = new CodedInputStream(input.ReadBytes().ToByteArray());
                var entry = new Entry();
                for (uint field; (field = fields.ReadTag()) != 0; )
                {
                    switch (field)
                    {
                        case 8: entry.Owner = fields.ReadUInt32(); break;
                        case 26: entry.Name = fields.ReadString(); break;
                        case 32: entry.Damage = fields.ReadUInt32(); break;
                        default: fields.SkipLastField(); break;
                    }
                }
                if (entry.Owner is >= 1 and <= 4) entries.Add(entry);
            }
            return entries.ToArray();
        }
    }
}
