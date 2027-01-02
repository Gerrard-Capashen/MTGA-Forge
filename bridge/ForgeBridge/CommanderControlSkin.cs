using UnityEngine;
using UnityEngine.UI;

namespace ForgeBridge
{
    /// <summary>Shared materials and input states for Commander-specific controls.</summary>
    internal static class CommanderControlSkin
    {
        internal static readonly Color Surface = new Color32(41, 49, 64, 248);
        internal static readonly Color Accent = new Color32(139, 83, 48, 255);
        internal static readonly Color Exit = new Color32(102, 52, 49, 255);
        private static readonly Color TableSurface = new Color32(42, 39, 35, 218);
        private static readonly Color TableSelected = new Color32(106, 73, 43, 240);
        private static Sprite tableFrame;
        internal static Sprite TableFrame => tableFrame ? tableFrame : tableFrame = CreateTableFrame();

        internal static void Apply(Button button, Color face)
        {
            ApplyTint(button, face);
            var border = button.gameObject.AddComponent<Outline>();
            border.effectColor = new Color(.04f, .07f, .11f, .85f);
            border.effectDistance = new Vector2(1f, -1f);
        }

        internal static void ApplyTable(Button button, bool destructive)
        {
            button.image.sprite = TableFrame;
            button.image.type = Image.Type.Sliced;
            ApplyTint(button, destructive ? Exit : TableSurface);
        }

        private static void ApplyTint(Button button, Color face)
        {
            button.image.color = face;
            button.transition = Selectable.Transition.ColorTint;
            button.colors = new ColorBlock
            {
                normalColor = new Color(.88f, .88f, .88f),
                highlightedColor = Color.white,
                selectedColor = Color.white,
                pressedColor = new Color(.65f, .65f, .65f),
                disabledColor = new Color(.70f, .70f, .70f, .54f),
                colorMultiplier = 1,
                fadeDuration = .08f
            };
        }

        internal static void SetTableSelected(Button button, bool selected)
        {
            var face = selected ? TableSelected : TableSurface;
            if (button.image.color != face) button.image.color = face;
        }

        // One shared, sliced HUD frame. The bevel retains its thickness at different widths.
        private static Sprite CreateTableFrame()
        {
            const int size = 16;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Commander HUD frame",
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int edgeX = Mathf.Min(x, size - 1 - x);
                int edgeY = Mathf.Min(y, size - 1 - y);
                if (edgeX + edgeY < 3) continue;
                int edge = Mathf.Min(Mathf.Min(edgeX, edgeY), edgeX + edgeY - 3);
                pixels[y * size + x] = edge == 0 ? new Color32(245, 213, 165, 147)
                    : edge == 1 ? new Color32(95, 85, 76, 235) : new Color32(213, 211, 207, 255);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), 100f, 0,
                SpriteMeshType.FullRect, new Vector4(5, 5, 5, 5));
        }
    }
}
