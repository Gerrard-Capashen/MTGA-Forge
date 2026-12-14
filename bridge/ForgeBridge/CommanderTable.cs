using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Wotc.Mtga.DuelScene;
using Wotc.Mtga.DuelScene.ZoneCounts;
using PlayerStatus = Wotc.Mtgo.Gre.External.Messaging.PlayerStatus;

namespace ForgeBridge
{
    /// <summary>Presentation for the occupied native Commander quadrants.</summary>
    public sealed class CommanderTable : MonoBehaviour
    {
        private sealed class HolderRotation
        {
            internal readonly Quaternion Value;
            internal HolderRotation(Quaternion value) => Value = value;
        }

        private static readonly ConditionalWeakTable<CardHolderBase, HolderRotation> OriginalZoneRotations =
            new ConditionalWeakTable<CardHolderBase, HolderRotation>();
        private static readonly Color Backdrop = new Color(0.12f, 0.17f, 0.18f);
        private static readonly bool UseNativeLayout =
            Environment.GetEnvironmentVariable("FORGEBRIDGE_NATIVE_TABLE") == "1" || ProfileFlag("commander-native-table.flag");
        private static readonly bool UseNeutralBackdrop = ProfileFlag("commander-neutral-table.flag");
        private const float NearRightDepth = 0.5f;
        private static readonly Vector3 NearRightPileShelf = new Vector3(35f, 0f, 26f);
        private const float ReferenceAspect = 16f / 9f;
        private static bool inOverview;
        private static readonly FieldInfo NameText = typeof(Wotc.Mtga.DuelScene.UI.PlayerName)
            .GetField("_text", BindingFlags.Instance | BindingFlags.NonPublic);
        private static CommanderTable current;
        private GameManager game;
        private CommanderPlaymats playmats;
        private CommanderDamageHud damageHud;
        private Camera camera;
        private IPlayerTimerProvider timers;
        private IZoneCountProvider zoneCounts;
        private CardHolderReference<StackCardHolder> stack;
        private SettingsMenuHost settings;
        private CameraClearFlags savedFlags;
        private Color savedColor;
        private float savedFov;
        private float fittedFov;
        private float checkedAspect;
        private bool checkedOverview;
        private bool environmentChecked;
        private readonly List<Renderer> hiddenRenderers = new List<Renderer>();
        private readonly HashSet<DuelScene_AvatarView> checkedAvatars = new HashSet<DuelScene_AvatarView>();
        private readonly HashSet<Image> hiddenNamePlates = new HashSet<Image>();
        private readonly ConditionalWeakTable<PlayerTimeoutDisplay, CanvasGroup> timeoutGroups =
            new ConditionalWeakTable<PlayerTimeoutDisplay, CanvasGroup>();
        private sealed class TableName
        {
            internal TextMeshProUGUI Text;
            internal CanvasGroup Group;
            internal string Title;
            internal float Capacity;
        }

        private readonly Dictionary<uint, TableName> namesBySeat = new Dictionary<uint, TableName>();
        private readonly ConditionalWeakTable<ZoneCountView, RectTransform> countPanels =
            new ConditionalWeakTable<ZoneCountView, RectTransform>();

        private static int SeatCount => LocalMatch.CommanderSeatCount;
        internal static bool HasTurnLabels => LocalMatch.CommanderSeatCount >= 2;
        internal static bool HasMultiplayerRoster => LocalMatch.CommanderOverview;
        private static bool Enabled => (LocalStartup.DuelMode || CommanderMenu.MatchActive) &&
            !UseNativeLayout && SeatCount is 3 or 4;

        private static bool ProfileFlag(string flag)
        {
            string data = Environment.GetEnvironmentVariable("FORGEBRIDGE_DATA");
            return !string.IsNullOrEmpty(data) && File.Exists(Path.Combine(data, flag));
        }

        internal static int LogicalSeat(uint protocolSeat) => LocalMatch.CommanderLogicalSeat(protocolSeat);

        public static void Install(GameManager manager)
        {
            CommanderTurnLabel.Attach(manager);
            if (!Enabled) return;
            inOverview = false;
            var table = manager.gameObject.AddComponent<CommanderTable>();
            table.game = manager;
            table.playmats = new CommanderPlaymats(manager, SeatCount);
            current = table;
            CommanderNavigation.Install(manager);
        }

        public static void ObserveOverview(bool value)
        {
            if (Enabled) inOverview = value;
        }

        // One offset for all native consumers, including the card holders, their region bounds, avatars and focus.
        public static Vector3 SeatOffset(Vector3 original, uint relativeSeat)
        {
            if (!Enabled) return original;
            const float column = 56f;
            float row = SeatCount == 4 ? 22f : 27f;
            return relativeSeat switch
            {
                1 when SeatCount == 3 => new Vector3(-column / 2f, 0f, 0f),
                2 => new Vector3(0f, 0f, -row),
                3 => new Vector3(-column, 0f, -row),
                4 => new Vector3(-column, 0f, 0f),
                _ => original
            };
        }

        // Commander projects the local player as protocol seat 1. Seat 4 is the near opponent.
        internal static bool IsNearOpponent(uint seat) => Enabled && SeatCount == 4 && seat == 4;
        internal static bool ShortTransfers => Enabled;

        public static bool UsesNearBattlefield(bool local, GreClient.Rules.MtgPlayer player) =>
            local || IsNearOpponent(player.InstanceId);

        // Move the native regions together so the noncreature, creature and land rows share
        // the lower-left battlefield's vertical spacing, including their hit targets.
        public static Vector3 BattlefieldOffset(Vector3 offset, uint seat) =>
            IsNearOpponent(seat) ? offset + Vector3.forward * NearRightDepth : offset;

        public static Vector3 NearAvatarPosition(Vector3 position, DuelScene_AvatarView avatar) =>
            IsNearOpponent(avatar.InstanceId) ? position + Vector3.forward * 22.5f : position;

        public static Vector3 NearZonePosition(Vector3 position, CardHolderBase holder, uint seat)
        {
            if (!IsNearOpponent(seat)) return position;
            if (holder is OpponentHandCardHolder or PlayerCommandCardHolder)
            {
                var baseline = OriginalZoneRotations.GetValue(holder, h => new HolderRotation(h.transform.rotation));
                holder.transform.rotation = Quaternion.AngleAxis(180f, Vector3.up) * baseline.Value;
                // Put the remote fan below its avatar and keep the commander beside the public piles.
                return holder is OpponentHandCardHolder
                    ? position + new Vector3(-3f, 0f, 31.5f)
                    : position + Vector3.forward * 27.5f;
            }
            // Use the inner end of the front shelf for piles. The noncreature region uses the
            // outer end and the native action controls sit beyond the outer corner.
            if (holder.CardHolderType is CardHolderType.Library or CardHolderType.Graveyard or CardHolderType.Exile)
                return position + NearRightPileShelf;
            return position + Vector3.forward * 26.5f;
        }

        public static Vector3 OverviewPosition(Vector3 original)
        {
            if (!Enabled) return original;
            return SeatCount == 3 ? new Vector3(-28f, 113f, 32.5f) : new Vector3(-28f, 110f, 34f);
        }

        public static GREPlayerNum ZoneCountPresentation(GREPlayerNum playerType) =>
            Enabled ? GREPlayerNum.Opponent : playerType;

        internal static bool TryGetTransferBounds(uint seat, out Rect bounds)
        {
            bounds = default;
            return current && current.playmats.TryGetBounds(seat, out bounds, out _);
        }

        internal static Vector3 BoundsCorner(Bounds bounds, int index) => new Vector3(
            (index & 1) == 0 ? bounds.min.x : bounds.max.x,
            (index & 2) == 0 ? bounds.min.y : bounds.max.y,
            (index & 4) == 0 ? bounds.min.z : bounds.max.z);

        private void LateUpdate()
        {
            if (!game || !game.MainCamera || game.ViewManager == null || game.MatchManager == null) return;
            if (camera != game.MainCamera)
            {
                RestoreCamera();
                camera = game.MainCamera;
                savedFlags = camera.clearFlags;
                savedColor = camera.backgroundColor;
                savedFov = camera.fieldOfView;
                checkedAspect = 0f;
                camera.backgroundColor = Backdrop;
                camera.clearFlags = CameraClearFlags.SolidColor;
            }
            UpdateAspectFit();
            playmats.TryCreate(!UseNeutralBackdrop);

            var names = game.UIManager?.PlayerNames;
            NeutralizeEnvironment();
            timers ??= game.Context.Get<IPlayerTimerProvider>();
            zoneCounts ??= game.Context.Get<IZoneCountProvider>();
            settings ??= game.Context.Get<SettingsMenuHost>();
            if (damageHud == null && game.Context.Get<ICanvasRootProvider>() is ICanvasRootProvider canvasRoots)
            {
                // ZoneCountViewBuilder uses this native canvas; dialogs render above both sets of counts.
                var hudRoot = canvasRoots.GetCanvasRoot(CanvasLayer.ScreenSpace_Default);
                if (hudRoot) damageHud = new CommanderDamageHud(hudRoot, SeatCount);
            }
            if (stack == null && game.Context.Get<ICardHolderProvider>() is ICardHolderProvider holders)
                stack = CardHolderReference<StackCardHolder>.Stack(holders);
            var stackBounds = GetStackScreenBounds();
            foreach (var player in game.MatchManager.Players)
            {
                damageHud?.SetName(player.SeatId, player.ScreenName);
                var counts = zoneCounts?.GetForPlayer(player.SeatId);
                var avatar = game.ViewManager.GetAvatarById(player.SeatId);
                if (avatar && avatar.Model != null)
                    playmats?.SetEliminated(player.SeatId, avatar.Model.Status == PlayerStatus.PendingLoss);
                if (!avatar || !avatar.gameObject.activeInHierarchy || !avatar.LifeDisplayPosition)
                {
                    PositionZoneCounts(counts, player.SeatId, false);
                    continue;
                }
                if (checkedAvatars.Add(avatar))
                {
                    // The stock duel's broad avatar shadow can cover cards in the fitted table.
                    foreach (var sprite in avatar.GetComponentsInChildren<SpriteRenderer>(true))
                        if (sprite.name == "Shadow" && sprite.transform.parent?.name == "SortingGroup")
                            HideRenderer(sprite);
                }
                var anchor = camera.WorldToScreenPoint(avatar.LifeDisplayPosition.position);
                bool showCounts = avatar.Model?.Status == PlayerStatus.InGame && anchor.z > 0 &&
                    camera.pixelRect.Contains(anchor);
                PositionZoneCounts(counts, player.SeatId, showCounts);
                if (names && names.TryGetPlayerNameById(player.SeatId, out var label) && label.TextRoot)
                {
                    // The native desktop plate spans the HUD and obscures the battlefield when moved.
                    if (label.TryGetComponent<Image>(out var plate) && plate.enabled)
                    {
                        hiddenNamePlates.Add(plate);
                        plate.enabled = false;
                    }
                    PositionName(label, player.SeatId, player.ScreenName,
                        avatar.Model?.Status == PlayerStatus.PendingLoss, stackBounds);
                }
                if (avatar.Model != null && timers?.GetPlayerTimer(player.SeatId)?.TimeoutDisplay is PlayerTimeoutDisplay timeout && timeout)
                {
                    bool eligible = avatar.Model.Status == PlayerStatus.InGame && avatar.Model.TimeoutCount > 0;
                    var group = timeoutGroups.GetValue(timeout, display => display.gameObject.AddComponent<CanvasGroup>());
                    group.alpha = eligible ? 1f : 0f;
                    if (eligible && timeout.gameObject.activeInHierarchy && anchor.z > 0)
                    {
                        float vertical = IsNearOpponent(player.SeatId) ? 0.016f : -0.008f;
                        var point = new Vector2(anchor.x - Screen.height * 0.066f, anchor.y + Screen.height * vertical);
                        Anchor(timeout.transform, timeout.transform, point);
                    }
                }
            }
            damageHud?.SetVisible(!CommanderVersus.IsShowing && game.BrowserManager?.IsBrowserVisible != true &&
                settings?.IsGameObjectActive() != true && SystemMessageManager.Instance?.ShowingMessage != true &&
                game.CardHolderManager?.Examine?.ClonedCardView?.isActiveAndEnabled != true);
        }

        private static RectTransform GetCountPanel(ZoneCountView view)
        {
            // Native zone holders own hovering and clicks. The counts only display information.
            if (view.GetComponentInChildren<CanvasGroup>(true) is CanvasGroup group)
            {
                group.blocksRaycasts = false;
                if (group.transform is RectTransform panel) return panel;
            }
            return view.transform as RectTransform;
        }

        private void PositionZoneCounts(ZoneCountView view, uint seat, bool showCounts)
        {
            var focused = CommanderNavigation.FocusedSeat;
            bool inView = focused == 0 || focused == seat || seat == 1;
            if (view) view.SetVisibility(showCounts && inView);

            // Anchor the whole native panel so optional count elements cannot move the badge.
            var panel = view ? countPanels.GetValue(view, GetCountPanel) : null;
            var viewport = camera.pixelRect;
            if (!inView || !TryGetPlaymatScreenRect(seat, out var mat) || !viewport.Overlaps(mat))
            {
                damageHud?.Place(seat, null, default, default, viewport, null, false);
                return;
            }
            float height = viewport.height;
            // The stock panel groups all four counts. Align that panel just inside the playmat's
            // inner edge so it leaves the hand and adjacent zone pile hit targets unobstructed.
            bool near = IsNearRow(seat);
            float x = mat.center.x;
            if (focused == 0 && SeatCount == 4)
            {
                uint pairedSeat = seat switch { 1 => 2u, 2 => 1u, 3 => 4u, _ => 3u };
                if (TryGetPlaymatScreenRect(pairedSeat, out var pairedMat))
                    x = (x + pairedMat.center.x) * .5f;
            }
            float y = near ? mat.yMax - height * .055f : mat.yMin + height * .055f;
            var point = new Vector2(Mathf.Clamp(x, viewport.xMin + height * .10f, viewport.xMax - height * .10f),
                Mathf.Clamp(y, viewport.yMin + height * .055f, viewport.yMax - height * .055f));
            var row = CommanderDamageState.Read(game.MatchManager, seat);
            bool insideViewport = viewport.Contains(new Vector2(x, y));
            if (panel && (showCounts || row != null && insideViewport))
                Anchor(view.transform, panel.TransformPoint(panel.rect.center), point);
            damageHud?.Place(seat, panel, point, mat, viewport, row, insideViewport);
        }

        private static bool IsNearRow(uint seat) => seat == 1 || IsNearOpponent(seat);

        private bool TryProjectMat(uint seat, Span<Vector2> corners)
        {
            if (!playmats.TryGetBounds(seat, out var mat, out float height)) return false;
            for (int corner = 0; corner < 4; corner++)
            {
                var point = camera.WorldToScreenPoint(new Vector3((corner & 1) == 0 ? mat.xMin : mat.xMax,
                    height, (corner & 2) == 0 ? mat.yMin : mat.yMax));
                if (point.z <= 0f) return false;
                corners[corner] = point;
            }
            return true;
        }

        private bool TryGetPlaymatScreenRect(uint seat, out Rect screen)
        {
            screen = default;
            Span<Vector2> corners = stackalloc Vector2[4];
            if (!TryProjectMat(seat, corners)) return false;
            screen = ProjectedRect(corners);
            return true;
        }

        private static Rect ProjectedRect(ReadOnlySpan<Vector2> corners)
        {
            var min = corners[0];
            var max = min;
            foreach (var point in corners)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static float SideAt(Vector2 start, Vector2 end, float y) =>
            Mathf.Lerp(start.x, end.x, Mathf.InverseLerp(start.y, end.y, y));

        private Rect GetStackScreenBounds()
        {
            var holder = stack?.Get();
            if (!holder || !holder.isActiveAndEnabled) return default;
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var card in holder.CardViews)
            {
                if (!card || !card.isActiveAndEnabled || !card.Collider) continue;
                var bounds = card.Collider.bounds;
                if (bounds.size == Vector3.zero) continue;
                for (int i = 0; i < 8; i++)
                {
                    var point = camera.WorldToScreenPoint(BoundsCorner(bounds, i));
                    if (point.z <= 0f) continue;
                    min = Vector2.Min(min, point);
                    max = Vector2.Max(max, point);
                }
            }
            if (min.x >= max.x || min.y >= max.y) return default;
            const float padding = 4f;
            return Rect.MinMaxRect(min.x - padding, min.y - padding, max.x + padding, max.y + padding);
        }

        private void PositionName(Wotc.Mtga.DuelScene.UI.PlayerName label, uint seat, string name, bool eliminated, Rect stackBounds)
        {
            if (!namesBySeat.TryGetValue(seat, out var nameView) || !nameView.Text)
            {
                var text = NameText?.GetValue(label) as TextMeshProUGUI;
                if (!text) return;
                nameView = new TableName { Text = text, Group = label.TextRoot.gameObject.AddComponent<CanvasGroup>() };
                namesBySeat[seat] = nameView;
                text.richText = false;
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.alignment = seat is 3 or 4 ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft;
            }
            var viewport = camera.pixelRect;
            var focused = CommanderNavigation.FocusedSeat;
            Span<Vector2> corners = stackalloc Vector2[4];
            bool hasMat = TryProjectMat(seat, corners);
            var mat = hasMat ? ProjectedRect(corners) : default;
            bool show = (focused == 0 || focused == seat) && hasMat && mat.Overlaps(viewport);
            if (!show)
            {
                nameView.Group.alpha = 0f;
                return;
            }

            bool near = IsNearRow(seat);
            bool right = seat == 3 || seat == 4;
            float margin = Mathf.Max(7f, viewport.height * .015f);
            var labelText = nameView.Text;
            var canvas = labelText.canvas;
            var uiCamera = canvas && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.rootCanvas.worldCamera : null;
            var rect = labelText.rectTransform;
            var origin = RectTransformUtility.WorldToScreenPoint(uiCamera, rect.position);
            float scale = Mathf.Max(.0001f, (RectTransformUtility.WorldToScreenPoint(uiCamera,
                rect.TransformPoint(Vector3.right)) - origin).magnitude);
            float lineHeight = labelText.fontSize * scale;
            float bottom = Mathf.Max(mat.yMin + margin, viewport.yMin + margin);
            float top = Mathf.Min(mat.yMax - margin, viewport.yMax - margin);
            float lineBottom = near ? top - lineHeight : bottom;
            float lineTop = lineBottom + lineHeight;
            float aBottom = SideAt(corners[0], corners[2], lineBottom), aTop = SideAt(corners[0], corners[2], lineTop);
            float bBottom = SideAt(corners[1], corners[3], lineBottom), bTop = SideAt(corners[1], corners[3], lineTop);
            float left = Mathf.Max(Mathf.Min(aBottom, bBottom), Mathf.Min(aTop, bTop));
            float rightEdge = Mathf.Min(Mathf.Max(aBottom, bBottom), Mathf.Max(aTop, bTop));
            var usable = Rect.MinMaxRect(Mathf.Max(left, viewport.xMin) + margin, bottom,
                Mathf.Min(rightEdge, viewport.xMax) - margin, top);
            if (usable.width <= 0f || usable.height < labelText.fontSize * scale)
            {
                nameView.Group.alpha = 0f;
                return;
            }
            float capacityPx = Mathf.Min(usable.width, Mathf.Min(mat.width * .30f, viewport.width * .20f));
            var countView = zoneCounts?.GetForPlayer(seat);
            if (countView && countPanels.GetValue(countView, GetCountPanel) is RectTransform countRect && countRect)
            {
                var countCanvas = countRect.GetComponentInParent<Canvas>()?.rootCanvas;
                var countCamera = countCanvas && countCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? countCanvas.worldCamera : null;
                var edge = new Vector2(right ? countRect.rect.xMax : countRect.rect.xMin, countRect.rect.center.y);
                float counterEdge = RectTransformUtility.WorldToScreenPoint(countCamera, countRect.TransformPoint(edge)).x;
                float gap = right ? usable.xMax - counterEdge : counterEdge - usable.xMin;
                if (gap > 0f) capacityPx = Mathf.Min(capacityPx, Mathf.Max(0f, gap - margin));
            }
            float capacity = capacityPx / scale;
            string suffix = eliminated ? " · Eliminated" : "";
            string title = name + suffix;
            if (nameView.Title != title || Mathf.Abs(nameView.Capacity - capacity) > 1f)
            {
                nameView.Title = title;
                nameView.Capacity = capacity;
                for (int count = name.Length; count > 0 && labelText.GetPreferredValues(title).x > capacity;)
                {
                    count--;
                    if (count > 0 && char.IsHighSurrogate(name[count - 1])) count--;
                    title = name.Substring(0, count) + "…" + suffix;
                }
                if (labelText.GetPreferredValues(title).x > capacity) title = "…";
                label.SetName(title);
                labelText.ForceMeshUpdate();
            }
            var bounds = labelText.textBounds;
            var corner = rect.TransformPoint(new Vector3(right ? bounds.max.x : bounds.min.x,
                near ? bounds.max.y : bounds.min.y, 0f));
            Anchor(label.transform, corner, new Vector2(right ? usable.xMax : usable.xMin, near ? usable.yMax : usable.yMin));
            var first = RectTransformUtility.WorldToScreenPoint(uiCamera,
                rect.TransformPoint(new Vector3(bounds.min.x, bounds.min.y, 0f)));
            var last = RectTransformUtility.WorldToScreenPoint(uiCamera,
                rect.TransformPoint(new Vector3(bounds.max.x, bounds.max.y, 0f)));
            // The quadrant labels can now occupy pixels normally reserved for the spell stack.
            // Keep only an overlapping label out of the way until the native card leaves.
            nameView.Group.alpha = stackBounds.width > 0f &&
                stackBounds.Overlaps(Rect.MinMaxRect(first.x, first.y, last.x, last.y)) ? 0f : 1f;
        }

        private void UpdateAspectFit()
        {
            float aspect = camera.aspect;
            if (camera.orthographic ||
                (checkedOverview == inOverview && Mathf.Abs(checkedAspect - aspect) < 0.001f)) return;
            checkedAspect = aspect;
            checkedOverview = inOverview;
            RestoreFieldOfView();
            if (!inOverview || aspect >= ReferenceAspect) return;

            // Preserve the overview's horizontal field of view. Leave the native lens alone in focus mode.
            float ratio = ReferenceAspect / Mathf.Max(1f, aspect);
            fittedFov = 2f * Mathf.Atan(Mathf.Tan(savedFov * Mathf.Deg2Rad / 2f) * ratio) * Mathf.Rad2Deg;
            camera.fieldOfView = fittedFov;
        }

        private void NeutralizeEnvironment()
        {
            if (environmentChecked || string.IsNullOrEmpty(BattlefieldUtil.BattlefieldSceneName)) return;
            // This environment is loaded separately from native cards, avatars, arrows and UI.
            var environment = SceneManager.GetSceneByName(BattlefieldUtil.BattlefieldSceneName);
            if (!environment.IsValid() || !environment.isLoaded) return;
            environmentChecked = true;
            if (environment.name != "Battlefield_DAR" || environment == camera.gameObject.scene ||
                environment == game.gameObject.scene) return;
            foreach (var root in environment.GetRootGameObjects())
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                    HideRenderer(renderer);
        }

        private void HideRenderer(Renderer renderer)
        {
            if (renderer.forceRenderingOff) return;
            hiddenRenderers.Add(renderer);
            renderer.forceRenderingOff = true;
        }

        private static void Anchor(Transform root, Transform reference, Vector2 point) =>
            Anchor(root, reference.position, point);

        private static void Anchor(Transform root, Vector3 reference, Vector2 point)
        {
            if (root.parent is not RectTransform parent) return;
            var canvas = root.GetComponentInParent<Canvas>();
            var uiCamera = canvas && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.rootCanvas.worldCamera : null;
            if (!RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, point, uiCamera, out var target)) return;
            var delta = target - reference;
            if (delta.sqrMagnitude > 0.0001f) root.position += delta;
        }

        private void OnDestroy()
        {
            if (current == this) current = null;
            damageHud?.Destroy();
            playmats?.Destroy();
            foreach (var renderer in hiddenRenderers)
                if (renderer) renderer.forceRenderingOff = false;
            foreach (var plate in hiddenNamePlates)
                if (plate) plate.enabled = true;
            RestoreCamera();
        }

        private void RestoreCamera()
        {
            if (!camera) return;
            if (camera.backgroundColor == Backdrop) camera.backgroundColor = savedColor;
            if (camera.clearFlags == CameraClearFlags.SolidColor) camera.clearFlags = savedFlags;
            RestoreFieldOfView();
        }

        private void RestoreFieldOfView()
        {
            if (fittedFov > 0f && Mathf.Abs(camera.fieldOfView - fittedFov) < 0.01f) camera.fieldOfView = savedFov;
            fittedFov = 0f;
        }

        internal float FocusFieldOfView(Camera active) => camera == active && fittedFov > 0f ? savedFov : active.fieldOfView;

        internal bool TryGetFocusMat(uint seat, out Rect bounds, out float height) =>
            playmats.TryGetBounds(seat, out bounds, out height);
    }
}
