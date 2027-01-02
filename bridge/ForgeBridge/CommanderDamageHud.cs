using System;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ForgeBridge
{
    /// <summary>Public commander damage, in the same orientation as the viewer's table.</summary>
    internal sealed class CommanderDamageHud
    {
        private static readonly uint[] Quadrants = { 2, 3, 1, 4 };
        private static readonly Color Amber = new Color32(255, 199, 112, 255);
        private static readonly Color Red = new Color32(255, 133, 126, 255);
        private static Sprite fallbackCrown;
        private readonly RectTransform root;
        private readonly Canvas canvas;
        private readonly Badge[] badges = new Badge[5];
        private readonly Vector3[] corners = new Vector3[4];
        private readonly int seats;
        private readonly string[] names = new string[5];
        private RectTransform tooltip;
        private TextMeshProUGUI tooltipText;
        private Badge hovered;
        private uint hoveredOrigin;
        private CommanderDamageState.Entry[] hoveredEntries;

        private sealed class Badge
        {
            internal RectTransform Rect;
            internal Image Background;
            internal Image OwnIcon;
            internal TextMeshProUGUI[] Cells = new TextMeshProUGUI[4];
            internal CommanderDamageState.Entry[] Entries;
        }

        internal CommanderDamageHud(Transform parent, int seats)
        {
            this.seats = seats;
            root = NewRect(parent, "Commander damage trackers");
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.anchoredPosition = Vector2.zero;
            canvas = root.GetComponentInParent<Canvas>()?.rootCanvas;
        }

        private Camera UiCamera => canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;

        private Vector2 ToLocal(Vector2 pixels)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(root, pixels, UiCamera, out var local);
            return local;
        }

        internal void Destroy()
        {
            if (root) UnityEngine.Object.Destroy(root.gameObject);
        }

        internal void SetName(uint seat, string name) => names[seat] = name;

        internal void Place(uint seat, RectTransform panel, Vector2 panelCenter, Rect mat, Rect viewport,
            CommanderDamageState.Entry[] entries, bool show)
        {
            var badge = badges[seat];
            if (!show || entries == null)
            {
                if (badge != null && badge.Rect) badge.Rect.gameObject.SetActive(false);
                return;
            }
            badge ??= badges[seat] = MakeBadge(seat, panel);
            badge.Rect.gameObject.SetActive(true);

            // Arena may remove the native zone badge on elimination. Preserve its table anchor for the history.
            var halfPanel = new Vector2(.0765f, .034f) * viewport.height;
            var min = panelCenter - halfPanel;
            var max = panelCenter + halfPanel;
            if (panel)
            {
                var canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas;
                var camera = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                panel.GetWorldCorners(corners);
                min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            }
            float height = Mathf.Clamp(Mathf.Abs(max.y - min.y), viewport.height * .051f, viewport.height * .073f);
            float width = height * 1.67f;
            float gap = height * .16f;
            float x = seat is 3 or 4 ? min.x - gap - width : max.x + gap;
            float left = Mathf.Max(viewport.xMin + gap, mat.xMin + gap);
            float right = Mathf.Min(viewport.xMax - width - gap, mat.xMax - width - gap);
            var originPixels = new Vector2(Mathf.Clamp(x, left, Mathf.Max(left, right)),
                Mathf.Clamp((min.y + max.y - height) * .5f, viewport.yMin + gap, viewport.yMax - height - gap));
            var originLocal = ToLocal(originPixels);
            var size = ToLocal(originPixels + new Vector2(width, height)) - originLocal;
            badge.Rect.anchoredPosition = originLocal;
            badge.Rect.sizeDelta = size;
            foreach (var cell in badge.Cells) cell.fontSize = size.y * .36f;

            var sprite = CommanderVersus.CommanderBadgeSprite;
            if (!sprite) sprite = fallbackCrown ? fallbackCrown : fallbackCrown = CreateCrown();
            if (badge.OwnIcon.sprite != sprite)
            {
                badge.OwnIcon.sprite = sprite;
                badge.OwnIcon.enabled = true;
                badge.Entries = null;
            }
            if (ReferenceEquals(badge.Entries, entries)) return;
            badge.Entries = entries;
            for (int i = 0; i < Quadrants.Length; i++)
            {
                uint origin = Quadrants[i];
                uint highest = 0;
                foreach (var entry in entries)
                    if (entry.Owner == origin) highest = Math.Max(highest, entry.Damage);

                var cell = badge.Cells[i];
                cell.color = highest >= 15 ? Red : highest >= 10 ? Amber : Color.white;
                cell.text = origin > seats ? "·" : origin == seat && highest == 0 ? "" : highest.ToString();
                if (origin > seats) cell.color = new Color(1f, 1f, 1f, .35f);
                if (origin == seat)
                {
                    badge.OwnIcon.rectTransform.anchorMin = new Vector2(highest == 0 ? .29f : .04f, .13f);
                    badge.OwnIcon.rectTransform.anchorMax = new Vector2(highest == 0 ? .71f : .39f, .87f);
                    cell.margin = highest == 0 ? Vector4.zero : new Vector4(size.x * .17f, 0f, 0f, 0f);
                }
            }
        }

        internal void SetVisible(bool visible)
        {
            root.gameObject.SetActive(visible);
            if (visible && Mouse.current != null)
            {
                Vector2 pointer = Mouse.current.position.ReadValue();
                foreach (var badge in badges)
                {
                    if (badge == null || !badge.Rect.gameObject.activeInHierarchy || badge.Entries == null) continue;
                    for (int i = 0; i < Quadrants.Length; i++)
                    {
                        uint origin = Quadrants[i];
                        if (origin > seats || !RectTransformUtility.RectangleContainsScreenPoint(badge.Cells[i].rectTransform, pointer, UiCamera))
                            continue;
                        ShowTooltip(badge, origin, pointer);
                        return;
                    }
                }
            }
            if (tooltip) tooltip.gameObject.SetActive(false);
            hovered = null;
        }

        private void ShowTooltip(Badge badge, uint origin, Vector2 pointer)
        {
            if (!tooltip)
            {
                tooltip = NewRect(root, "Commander damage tooltip");
                tooltip.anchorMin = tooltip.anchorMax = root.pivot;
                tooltip.pivot = Vector2.zero;
                var image = AddFrame(tooltip, badge.Background);
                image.color = new Color(.12f, .12f, .12f, .98f);
                tooltipText = AddText(tooltip, badge.Cells[0]);
                tooltipText.alignment = TextAlignmentOptions.TopLeft;
            }
            tooltip.gameObject.SetActive(true);
            tooltip.SetAsLastSibling();
            var viewport = UiCamera ? UiCamera.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
            var min = ToLocal(viewport.min);
            var max = ToLocal(viewport.max);
            float scale = (max.y - min.y) / viewport.height;
            tooltipText.fontSize = Mathf.Clamp(viewport.height * .021f, 13f, 24f) * scale;
            tooltipText.margin = new Vector4(10f, 6f, 10f, 6f) * scale;
            if (hovered != badge || hoveredOrigin != origin || !ReferenceEquals(hoveredEntries, badge.Entries))
            {
                hovered = badge;
                hoveredOrigin = origin;
                hoveredEntries = badge.Entries;
                var text = new StringBuilder(names[origin] ?? $"Seat {origin}");
                foreach (var entry in badge.Entries)
                    if (entry.Owner == origin) text.Append('\n').Append(entry.Name).Append("  ·  ").Append(entry.Damage);
                tooltipText.text = text.ToString();
            }
            float width = Mathf.Min(tooltipText.preferredWidth + 20f * scale, (max.x - min.x) * .45f);
            float height = tooltipText.GetPreferredValues(tooltipText.text, width - 20f * scale, 0f).y + 12f * scale;
            tooltip.sizeDelta = new Vector2(width, height);
            var position = ToLocal(pointer + new Vector2(12f, -10f));
            float inset = 4f * scale;
            tooltip.anchoredPosition = new Vector2(
                Mathf.Clamp(position.x, min.x + inset, max.x - width - inset),
                Mathf.Clamp(position.y - height, min.y + inset, max.y - height - inset));
        }

        private Badge MakeBadge(uint seat, RectTransform panel)
        {
            var rect = NewRect(root, $"Commander damage seat {seat}");
            rect.anchorMin = rect.anchorMax = root.pivot;
            rect.pivot = Vector2.zero;
            var background = panel ? panel.GetComponent<Image>() ?? panel.GetComponentsInChildren<Image>(true)
                .FirstOrDefault(image => image.type == Image.Type.Sliced) : null;
            var badge = new Badge { Rect = rect, Background = AddFrame(rect, background) };
            var sample = panel ? panel.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            for (int i = 0; i < Quadrants.Length; i++)
            {
                var cell = AddText(rect, sample);
                var cellRect = cell.rectTransform;
                float x = i % 2 * .5f, y = i < 2 ? .5f : 0f;
                cellRect.anchorMin = new Vector2(x, y);
                cellRect.anchorMax = new Vector2(x + .5f, y + .5f);
                badge.Cells[i] = cell;
                if (Quadrants[i] != seat) continue;
                var icon = NewRect(cellRect, "Own commander").gameObject.AddComponent<Image>();
                icon.preserveAspect = true;
                icon.raycastTarget = false;
                icon.enabled = false;
                badge.OwnIcon = icon;
            }
            return badge;
        }

        private static Image AddFrame(RectTransform rect, Image sample)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = sample ? sample.sprite : CommanderControlSkin.TableFrame;
            image.type = image.sprite ? Image.Type.Sliced : Image.Type.Simple;
            image.color = sample ? sample.color : new Color(.12f, .12f, .12f, .88f);
            image.raycastTarget = false;
            return image;
        }

        private static TextMeshProUGUI AddText(RectTransform parent, TextMeshProUGUI sample)
        {
            var rect = NewRect(parent, "Damage text");
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (sample)
            {
                text.font = sample.font;
                text.fontSharedMaterial = sample.fontSharedMaterial;
            }
            text.alignment = TextAlignmentOptions.Center;
            text.richText = false;
            text.raycastTarget = false;
            return text;
        }

        // A fresh-process reconnect can enter the battlefield without building the versus badge.
        private static Sprite CreateCrown()
        {
            const int size = 24;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Commander tracker crown",
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int x = 2; x < size - 2; x++)
            {
                int fromCenter = Mathf.Abs(2 * x - (size - 1));
                int top = Mathf.Max(20 - fromCenter, 16 - (size - 1 - fromCenter));
                for (int y = 5; y < top; y++)
                    if (y != 7) pixels[y * size + x] = new Color32(247, 180, 83, 255);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f));
        }

        private static RectTransform NewRect(Transform parent, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = Vector2.zero;
            return rect;
        }
    }
}
