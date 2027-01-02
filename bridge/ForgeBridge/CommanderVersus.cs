using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AssetLookupTree;
using GreClient.CardData;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wotc.Mtga.Cards.Database;

namespace ForgeBridge
{
    /// <summary>Fits the native versus portraits and names to the projected Commander roster.</summary>
    public sealed class CommanderVersus : MonoBehaviour
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly MethodInfo BindDeckColors = typeof(VSScreen).GetMethod("SetDeckBoxColors", Fields);
        private const string DefaultAvatar = "Avatar_Basic_AjaniGoldmane";
        internal static Sprite CommanderBadgeSprite { get; private set; }
        private static readonly string[] SeatAvatars =
        {
            DefaultAvatar, "Avatar_Basic_ChandraNalaar", "Avatar_Basic_LilianaVess", "Avatar_Basic_JaceBeleren"
        };

        private sealed class Template
        {
            internal Image Avatar;
            internal TextMeshProUGUI Name;
            internal CanvasGroup[] Groups;
            internal GameObject DeckBox;
            internal TextMeshProUGUI DeckColors;
            internal TextMeshProUGUI CommanderName;
            internal Image CommanderBadge;
            internal GameObject GoldSymbol;
        }

        private sealed class Portrait
        {
            internal RectTransform Root;
            internal Template Source;
            internal CanvasGroup Group;
            internal Vector2 Slot;
            internal bool FromRight;
            internal GameObject DeckBox;
            internal Vector3 DeckCenter;
            internal readonly AssetLoader.AssetTracker<Sprite> AvatarAsset =
                new AssetLoader.AssetTracker<Sprite>("Commander versus portrait");
        }

        private readonly List<Portrait> portraits = new List<Portrait>(4);
        private readonly List<Graphic> stockFaces = new List<Graphic>(4);
        private readonly List<Renderer> stockDecks = new List<Renderer>();
        private readonly RendererSuppression hiddenDecks = new RendererSuppression();
        private readonly List<MeshRendererReferenceLoader> deckArt = new List<MeshRendererReferenceLoader>();
        private readonly List<GameObject> stockDetails = new List<GameObject>();
        private static CommanderVersus active;
        internal static bool IsShowing => active && active.gameObject.activeInHierarchy;
        private RectTransform screen;
        private RectTransform layout;

        internal static string DefaultForSeat(int seat) => seat > 0 && seat <= SeatAvatars.Length
            ? SeatAvatars[seat - 1] : DefaultAvatar;

        public static void Prepare(VSScreen native)
        {
            if (!CommanderTable.HasMultiplayerRoster || !native || native.GetComponent<CommanderVersus>() ||
                native.transform is not RectTransform root || Read(native, "_matchManager") is not MatchManager match ||
                match.HasReconnected || match.Players.Count is not (3 or 4) ||
                Read(native, "_assetLookupSystem") is not AssetLookupSystem assets) return;

            var intro = native.gameObject.AddComponent<CommanderVersus>();
            try
            {
                if (intro.Build(native, root, match, assets)) active = intro;
                else Destroy(intro);
            }
            catch (Exception failure)
            {
                if (intro.layout) intro.layout.gameObject.SetActive(false);
                Destroy(intro);
                Log.Info("Commander versus layout unavailable: " + failure.GetType().Name);
            }
        }

        private bool Build(VSScreen native, RectTransform root, MatchManager match, AssetLookupSystem assets)
        {
            screen = root;
            var leftData = Read(native, "_localPlayerElements");
            var rightData = Read(native, "_opponentElements");
            var leftBrawl = Read(native, "_localPlayerBrawl");
            var rightBrawl = Read(native, "_opponentBrawl");
            var left = GetTemplate(leftData, leftBrawl);
            var right = GetTemplate(rightData, rightBrawl);
            if (left == null || right == null) return false;

            var seen = new HashSet<uint>();
            int count = match.Players.Count;
            foreach (var player in match.Players)
                if (player == null || player.SeatId == 0 || player.SeatId > count || !seen.Add(player.SeatId)) return false;

            layout = NewRect(screen, "Commander versus roster");
            SetRect(layout, Vector2.zero, Vector2.one);
            foreach (var player in match.Players)
            {
                uint seat = player.SeatId;
                bool rightSide = seat is 3 or 4;
                var template = rightSide ? right : left;
                var slot = count == 3 && seat == 1 ? new Vector2(.5f, .265f)
                    : new Vector2(rightSide ? .75f : .25f, seat is 2 or 3 ? .70f : .29f);
                AddPortrait(native, player, slot, rightSide, template, assets,
                    Read(native, "_cardDatabase") as ICardDatabaseAdapter,
                    Read(native, "_cardMaterialBuilder") as CardMaterialBuilder);
            }

            CollectDetails(leftData, leftBrawl);
            CollectDetails(rightData, rightBrawl);
            foreach (var template in new[] { left, right })
                if (template.DeckBox) stockDecks.AddRange(template.DeckBox.GetComponentsInChildren<MeshRenderer>(true));
            stockFaces.Add(left.Avatar);
            stockFaces.Add(left.Name);
            stockFaces.Add(right.Avatar);
            stockFaces.Add(right.Name);
            Log.Info("Commander versus: prepared " + count + " occupied seats.");
            return true;
        }

        private Template GetTemplate(object data, object brawl)
        {
            if (Read(data, "Avatar") is not Image avatar || Read(data, "PlayerName") is not TextMeshProUGUI name)
                return null;
            var groups = new List<CanvasGroup>();
            for (var parent = avatar.transform; parent && parent != screen; parent = parent.parent)
            {
                if (parent.TryGetComponent<CanvasGroup>(out var group))
                {
                    groups.Add(group);
                    if (group.ignoreParentGroups) break;
                }
            }
            var commanderName = (Read(brawl, "CommanderFields") as TextMeshProUGUI[])?.FirstOrDefault();
            var badge = commanderName ? commanderName.transform.parent.GetComponentsInChildren<Image>(true)
                .FirstOrDefault(image => image.sprite != null) : null;
            if (badge) CommanderBadgeSprite = badge.sprite;
            return new Template
            {
                Avatar = avatar, Name = name, Groups = groups.ToArray(), DeckBox = Read(brawl, "DeckBox") as GameObject,
                DeckColors = Read(brawl, "DeckBoxColors") as TextMeshProUGUI,
                GoldSymbol = Read(brawl, "GoldManaSymbol") as GameObject,
                CommanderName = commanderName, CommanderBadge = badge
            };
        }

        private void AddPortrait(VSScreen native, MatchManager.PlayerInfo player, Vector2 slot, bool fromRight, Template source,
            AssetLookupSystem assets, ICardDatabaseAdapter database, CardMaterialBuilder materials)
        {
            var panel = NewRect(layout, "Commander versus seat " + player.SeatId);
            var group = panel.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = group.interactable = false;
            var image = NewRect(panel, "Avatar").gameObject.AddComponent<Image>();
            var portrait = new Portrait { Root = panel, Source = source, Slot = slot, FromRight = fromRight, Group = group };
            portraits.Add(portrait);
            AddDeckBox(native, portrait, player, database, materials);
            var commanders = CommanderNames(player, database);
            float nameBottom = commanders.Count * .071f;
            float nameTop = nameBottom + .115f;
            SetRect(image.rectTransform, new Vector2(.02f, nameTop), new Vector2(portrait.DeckBox ? .78f : .98f, 1f));
            image.preserveAspect = true;
            image.raycastTarget = false;
            var avatarSelection = player.AvatarSelection;
            // Direct fixture configs do not carry the production deterministic avatar defaults.
            if (!LocalMatch.CommanderOverview) avatarSelection = DefaultForSeat(CommanderTable.LogicalSeat(player.SeatId));
            var path = ProfileUtilities.GetAvatarFullImagePath(assets, avatarSelection);
            if (!string.IsNullOrEmpty(path)) image.sprite = portrait.AvatarAsset.Acquire(path);
            if (!image.sprite)
            {
                path = ProfileUtilities.GetAvatarFullImagePath(assets, DefaultAvatar);
                if (!string.IsNullOrEmpty(path)) image.sprite = portrait.AvatarAsset.Acquire(path);
            }
            image.enabled = image.sprite != null;

            string playerName = LocalMatch.CommanderAi(player.SeatId) ? player.ScreenName + " · AI" : player.ScreenName;
            AddLabel(panel, "Player name", playerName, source.Name, nameBottom, nameTop, .67f, Color.white);
            for (int index = 0; index < commanders.Count; index++)
                AddCommanderLabel(panel, commanders[index], source, (commanders.Count - index - 1) * .071f);
        }

        private static List<string> CommanderNames(MatchManager.PlayerInfo player, ICardDatabaseAdapter database)
        {
            var names = new List<string>(2);
            if (database == null || player.Commanders == null) return names;
            foreach (var commander in player.Commanders)
            {
                var card = database.CardDataProvider.GetCardPrintingById(commander.GrpId, commander.StyleCode);
                if (card == null) continue;
                uint title = card.AltTitleId == 0 ? card.TitleId : card.AltTitleId;
                var name = database.GreLocProvider.GetLocalizedText(title);
                // The versus labels render plain text. Localized hyphenated names can contain TMP tags.
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Replace("<nobr>", "").Replace("</nobr>", ""));
            }
            return names;
        }

        private static void AddCommanderLabel(RectTransform panel, string name, Template source, float bottom)
        {
            var row = NewRect(panel, "Public commander");
            SetRect(row, new Vector2(.07f, bottom), new Vector2(.93f, bottom + .071f));
            var group = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            group.spacing = 4f;
            group.childAlignment = TextAnchor.MiddleCenter;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = group.childForceExpandHeight = false;
            if (source.CommanderBadge)
            {
                var badge = NewRect(row, "Commander badge").gameObject.AddComponent<Image>();
                badge.sprite = source.CommanderBadge.sprite;
                badge.material = source.CommanderBadge.material;
                var color = source.CommanderBadge.color;
                color.a = 1f;
                badge.color = color;
                badge.raycastTarget = false;
                badge.preserveAspect = true;
                var size = badge.gameObject.AddComponent<LayoutElement>();
                size.minWidth = size.preferredWidth = 15f;
                size.minHeight = size.preferredHeight = 15f;
            }
            var style = source.CommanderName ? source.CommanderName : source.Name;
            var text = AddLabel(row, "Commander name", name, style, 0f, 1f,
                source.CommanderName ? .80f : .46f, new Color32(240, 225, 206, 255));
            var textSize = text.gameObject.AddComponent<LayoutElement>();
            textSize.minWidth = 0f;
            textSize.preferredWidth = text.GetPreferredValues(name).x;
        }

        private static TextMeshProUGUI AddLabel(RectTransform panel, string role, string text, TextMeshProUGUI style,
            float bottom, float top, float fontScale, Color color)
        {
            var label = NewRect(panel, role).gameObject.AddComponent<TextMeshProUGUI>();
            SetRect(label.rectTransform, new Vector2(0f, bottom), new Vector2(1f, top));
            label.font = style.font;
            label.fontSharedMaterial = style.fontSharedMaterial;
            label.fontStyle = style.fontStyle;
            label.fontSize = style.fontSize * fontScale;
            label.fontSizeMin = label.fontSize * .68f;
            label.fontSizeMax = label.fontSize;
            label.enableAutoSizing = true;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.alignment = TextAlignmentOptions.Center;
            label.color = color;
            label.richText = false;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        private void AddDeckBox(VSScreen native, Portrait portrait, MatchManager.PlayerInfo player, ICardDatabaseAdapter database,
            CardMaterialBuilder materials)
        {
            var template = portrait.Source.DeckBox;
            if (!template || player.Commanders?.Count is not > 0 || database == null || materials == null) return;
            var deck = Instantiate(template, template.transform.parent, false);
            deck.name = "Commander versus deck " + player.SeatId;
            var meshes = deck.GetComponentsInChildren<MeshRenderer>(true);
            if (meshes.Length == 0)
            {
                Destroy(deck);
                return;
            }
            portrait.DeckBox = deck;
            var bounds = meshes[0].bounds;
            var loaders = new MeshRendererReferenceLoader[meshes.Length];
            for (int index = 0; index < meshes.Length; index++)
            {
                bounds.Encapsulate(meshes[index].bounds);
                loaders[index] = new MeshRendererReferenceLoader(meshes[index]);
                deckArt.Add(loaders[index]);
            }
            portrait.DeckCenter = deck.transform.InverseTransformPoint(bounds.center);
            // MatchConfig already carries the public command zone. The splash never reads a deck list.
            var commander = player.Commanders[0];
            var printing = database.CardDataProvider.GetCardPrintingById(commander.GrpId, commander.StyleCode);
            if (printing != null)
                DeckBoxUtil.SetDeckBoxTexture(printing.ImageAssetPath, materials.TextureLoader, materials.CropDatabase, loaders);
            var colors = CloneChild(template.transform, deck.transform, portrait.Source.DeckColors?.transform);
            var gold = CloneChild(template.transform, deck.transform, portrait.Source.GoldSymbol?.transform);
            if (colors && gold && BindDeckColors != null && colors.TryGetComponent<TextMeshProUGUI>(out var text))
                BindDeckColors.Invoke(native, new object[] { player.Commanders.Select(card => card.GrpId).ToList(), text, gold.gameObject });
            else
            {
                if (colors) colors.gameObject.SetActive(false);
                if (gold) gold.gameObject.SetActive(false);
            }
            deck.SetActive(false);
        }

        private static Transform CloneChild(Transform source, Transform clone, Transform child)
        {
            if (!child || !child.IsChildOf(source)) return null;
            if (child == source) return clone;
            return CloneChild(source, clone, child.parent)?.GetChild(child.GetSiblingIndex());
        }

        private void CollectDetails(object player, object brawl)
        {
            foreach (var field in new[] { "PlayerTitle", "PlayerDetails", "RankDisplayObject" })
                if (Read(player, field) is Component detail && detail) stockDetails.Add(detail.gameObject);
            if (Read(player, "WinPips") is Image[] pips)
                foreach (var pip in pips)
                    if (pip) stockDetails.Add(pip.gameObject);
            if (Read(brawl, "GoldManaSymbol") is GameObject gold && gold) stockDetails.Add(gold);
            if (Read(brawl, "DeckBoxColors") is Component colors && colors) stockDetails.Add(colors.gameObject);
            if (Read(brawl, "CommanderFields") is TextMeshProUGUI[] commanders)
                foreach (var commander in commanders)
                    if (commander) stockDetails.Add(commander.transform.parent.gameObject);
        }

        private void LateUpdate()
        {
            if (!layout || portraits.Count == 0) return;
            foreach (var face in stockFaces)
                if (face && face.enabled) face.enabled = false;
            foreach (var renderer in stockDecks)
                hiddenDecks.Hide(renderer);
            foreach (var detail in stockDetails)
                if (detail && detail.activeSelf) detail.SetActive(false);

            var rect = screen.rect;
            if (rect.width <= 1f || rect.height <= 1f) return;
            foreach (var portrait in portraits)
            {
                var source = portrait.Source;
                var avatarRect = source.Avatar.rectTransform;
                var nativeCenter = screen.InverseTransformPoint(avatarRect.TransformPoint(avatarRect.rect.center));
                float nativeX = (nativeCenter.x - rect.xMin) / rect.width;
                float nativeY = (nativeCenter.y - rect.yMin) / rect.height;
                // Map the stock left/right slide into each slot instead of starting a separate clock.
                var motion = new Vector2(Mathf.Clamp((nativeX - (portrait.FromRight ? .75f : .25f)) * .55f, -.09f, .09f),
                    Mathf.Clamp((nativeY - .52f) * .36f, -.035f, .035f));
                var center = portrait.Slot + motion;
                var half = new Vector2(.195f, portraits.Count == 3 && portrait.Slot.x == .5f ? .155f : .174f);
                SetRect(portrait.Root, center - half, center + half);
                float alpha = source.Avatar.gameObject.activeInHierarchy ? source.Avatar.color.a : 0f;
                foreach (var fader in source.Groups)
                    if (fader) alpha *= fader.alpha;
                portrait.Group.alpha = alpha;
                if (portrait.DeckBox) PositionDeckBox(portrait, center, rect, alpha);
            }
        }

        private void PositionDeckBox(Portrait portrait, Vector2 center, Rect rect, float alpha)
        {
            var deck = portrait.DeckBox;
            var nativeDeck = portrait.Source.DeckBox.transform;
            var transform = deck.transform;
            var point = screen.InverseTransformPoint(nativeDeck.position);
            point.x = rect.xMin + rect.width * (center.x + .126f);
            point.y = rect.yMin + rect.height * (center.y - .043f);
            transform.rotation = nativeDeck.rotation;
            transform.localScale = nativeDeck.localScale * .60f;
            transform.position += screen.TransformPoint(point) - transform.TransformPoint(portrait.DeckCenter);
            bool show = alpha > .08f && nativeDeck.gameObject.activeInHierarchy;
            if (deck.activeSelf != show) deck.SetActive(show);
        }

        private void OnDisable() => hiddenDecks.Release();

        private void OnDestroy()
        {
            if (active == this) active = null;
            foreach (var loader in deckArt) loader.Cleanup();
            foreach (var portrait in portraits)
            {
                portrait.AvatarAsset.Cleanup();
                if (portrait.DeckBox) Destroy(portrait.DeckBox);
            }
        }

        private static object Read(object instance, string field) => instance?.GetType().GetField(field, Fields)?.GetValue(instance);

        private static RectTransform NewRect(Transform parent, string name)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void SetRect(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
