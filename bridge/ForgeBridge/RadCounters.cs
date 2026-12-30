using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Core.DuelScene;
using Google.Protobuf;
using UnityEngine;
using Wotc.Mtga.DuelScene;
using Wotc.Mtgo.Gre.External.Messaging;
using Color = UnityEngine.Color;
using CounterType = Wotc.Mtgo.Gre.External.Messaging.CounterType;

namespace ForgeBridge
{
    /// <summary>Displays Forge's public rad count in the native avatar counter row.</summary>
    public static class RadCounters
    {
        private const uint RadCountTag = 51097 << 3;
        // Used only in the local layout dictionary. Never enters the GRE model or message stream.
        private const CounterType RadSlot = (CounterType)int.MaxValue;
        private static readonly FieldInfo CounterPool = typeof(DuelScene_AvatarView)
            .GetField("_counterPool", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly ConditionalWeakTable<DuelScene_CounterPool, Count> Counts =
            new ConditionalWeakTable<DuelScene_CounterPool, Count>();
        private static readonly Dictionary<Sprite, Sprite> Icons = new Dictionary<Sprite, Sprite>();
        private static readonly ConditionalWeakTable<MatchManager, MatchCounts> Matches =
            new ConditionalWeakTable<MatchManager, MatchCounts>();

        private sealed class MatchCounts
        {
            internal volatile Dictionary<uint, uint> Seats = new Dictionary<uint, uint>();
        }

        private sealed class Count
        {
            internal int Value;
        }

        public static void Observe(MatchManager manager, GREToClientMessage message)
        {
            var state = message.GameStateMessage;
            if (state == null || state.Players.Count == 0 && state.Type != GameStateType.Full) return;
            Matches.TryGetValue(manager, out var match);
            var next = state.Type != GameStateType.Full && match != null
                ? new Dictionary<uint, uint>(match.Seats) : new Dictionary<uint, uint>();
            foreach (var player in state.Players)
            {
                uint count = ReadCount(player);
                if (count > 0) next[player.SystemSeatNumber] = count;
                else next.Remove(player.SystemSeatNumber);
            }
            if (match == null)
            {
                if (next.Count == 0) return;
                match = Matches.GetValue(manager, _ => new MatchCounts());
            }
            match.Seats = next;
        }

        private static uint ReadCount(PlayerInfo player)
        {
            var input = new CodedInputStream(player.ToByteArray());
            for (uint tag; (tag = input.ReadTag()) != 0;)
            {
                if (tag == RadCountTag) return input.ReadUInt32();
                input.SkipLastField();
            }
            return 0;
        }

        public static void Refresh(GameManager game)
        {
            var manager = game.MatchManager;
            var views = game.ViewManager;
            if (manager == null || views == null || !Matches.TryGetValue(manager, out var match)) return;
            var counters = match.Seats;
            foreach (var player in manager.Players)
            {
                var avatar = views.GetAvatarById(player.SeatId);
                if (!avatar) continue;
                counters.TryGetValue(player.SeatId, out uint count);
                Update(avatar, avatar.Model?.Status == PlayerStatus.InGame ? count : 0);
            }
        }

        private static void Update(DuelScene_AvatarView avatar, uint count)
        {
            if (!(CounterPool?.GetValue(avatar) is DuelScene_CounterPool pool) || !pool) return;
            if (!Counts.TryGetValue(pool, out var current))
            {
                if (count == 0) return;
                current = Counts.GetValue(pool, _ => new Count());
            }
            if (current.Value == count) return;
            current.Value = (int)count;
            // The native setter requests a layout rebuild without changing the native counts.
            pool.Counters = pool.Counters;
        }

        public static Dictionary<CounterType, int> LayoutCounts(DuelScene_CounterPool pool)
        {
            var native = pool.Counters;
            if (!Counts.TryGetValue(pool, out var count) || count.Value == 0) return native;
            return new Dictionary<CounterType, int>(native) { [RadSlot] = count.Value };
        }

        public static CounterType SpriteReference(CounterType type) =>
            type == RadSlot ? CounterType.Poison : type;

        public static void SetVisuals(ManaPoolButton button, Sprite normal, Sprite hover, int count, CounterType type)
        {
            if (type == RadSlot)
            {
                normal = IconFor(normal);
                hover = IconFor(hover);
            }
            button.SetVisuals(normal, hover, count);
        }

        private static Sprite IconFor(Sprite reference)
        {
            if (!reference) return null;
            if (Icons.TryGetValue(reference, out var icon)) return icon;

            // Keep the native sprite's layout bounds and pivot. Leave padding around the artwork
            // so the radiation badge does not fill the whole sprite rectangle.
            int width = Mathf.Max(1, Mathf.RoundToInt(reference.rect.width));
            int height = Mathf.Max(1, Mathf.RoundToInt(reference.rect.height));
            float diameter = Mathf.Min(width, height) * .76f;
            const float sector = 2f * Mathf.PI / 3f;
            var pixels = new Color32[width * height];
            var rim = new Color32(180, 160, 78, 255);
            var face = new Color32(46, 43, 24, 255);
            var symbol = new Color32(232, 219, 113, 255);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var point = (new Vector2(x + .5f, y + .5f) - new Vector2(width, height) * .5f) * (2f / diameter);
                float radius = point.magnitude;
                float angle = Mathf.Atan2(point.y, point.x) - Mathf.PI / 2f;
                float bladeEdge = Mathf.Abs(angle - Mathf.Round(angle / sector) * sector);
                float blade = Mathf.Min(Mathf.Min(radius - .23f, .68f - radius), (.49f - bladeEdge) * radius);
                float glyph = Mathf.SmoothStep(0f, 1f, .5f + Mathf.Max(.129f - radius, blade) * diameter * .5f);
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.80f, .85f, radius));
                Color pixel = Color.Lerp(face, rim, edge);
                pixel = Color.Lerp(pixel, symbol, glyph);
                pixel.a = Mathf.Clamp01((.94f - radius) * diameter * .5f + .5f);
                pixels[y * width + x] = pixel;
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true);
            texture.name = "Rad counter symbol";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Trilinear;
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            var pivot = new Vector2(reference.pivot.x / width, reference.pivot.y / height);
            icon = Sprite.Create(texture, new Rect(0, 0, width, height), pivot, reference.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            Icons.Add(reference, icon);
            return icon;
        }
    }
}
