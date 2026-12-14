using System;
using System.Collections.Generic;
using System.Linq;
using GreClient.Rules;
using MovementSystem;
using UnityEngine;
using UnityEngine.UI;
using Wizards.Mtga;
using Wotc.Mtga;
using Wotc.Mtga.DuelScene;
using Wotc.Mtga.DuelScene.Interactions;
using Wotc.Mtga.DuelScene.Interactions.SelectN;
using ClientMessageType = Wotc.Mtgo.Gre.External.Messaging.ClientMessageType;
using PlayerStatus = Wotc.Mtgo.Gre.External.Messaging.PlayerStatus;
using MatchState = Wotc.Mtgo.Gre.External.Messaging.MatchState;
using ZoneType = Wotc.Mtgo.Gre.External.Messaging.ZoneType;

namespace ForgeBridge
{
    /// <summary>Presentation controls for the native Commander camera and examination holder.</summary>
    public sealed class CommanderNavigation : MonoBehaviour
    {
        private static CommanderNavigation current;
        private GameManager game;
        private IGameStateProvider state;
        private CommanderDecisionStatus decisions;
        private SettingsMenuHost settings;
        private Canvas canvas;
        private RectTransform panel;
        private Font font;
        private sealed class SeatControl
        {
            internal Button Button;
            internal Text Name;
            internal Text Status;
            internal string FullName;
            internal float NameWidth;
        }

        private readonly Dictionary<uint, SeatControl> seatButtons = new Dictionary<uint, SeatControl>();
        private Button overview;
        private Button previous;
        private Button next;
        private Button close;
        private Button chooseTarget;
        private Text cardPosition;
        private Text spectatorStatus;
        private Button leaveMatch;
        private bool eliminated;
        private uint seat;
        private bool move;
        private Type tableDecision;
        private Vector2 viewSize;
        private readonly List<uint> inspection = new List<uint>();
        private int cardIndex;

        internal static void Install(GameManager manager)
        {
            current = manager.gameObject.AddComponent<CommanderNavigation>();
            current.game = manager;
        }

        public static bool HasFocus => current && current.seat != 0;
        internal static uint FocusedSeat => HasFocus ? current.seat : 0;
        public static bool AllowsGameplay() => !current || !current.eliminated;
        public static bool AllowNativeNavigation(bool pressed) => pressed && !current;
        public static ClientMessageType WorkflowCleanupType(ClientMessageType type) =>
            current && type == ClientMessageType.UndoReq ? ClientMessageType.CancelActionReq : type;

        // Called before Arena processes the next native camera frame.
        public static uint TakeSeat()
        {
            if (!HasFocus) return 0;
            var nav = current;
            if (!nav.IsLive(nav.seat))
            {
                nav.SetSeat(0);
                return 0;
            }
            if (!nav.move) return 0;
            nav.move = false;
            return nav.seat;
        }

        private bool IsLive(uint id) => game.ViewManager?.GetAvatarById(id)?.Model?.Status == PlayerStatus.InGame;

        private static Type DecisionKind(object workflow) => workflow switch
        {
            SelectTargetsWorkflow => typeof(SelectTargetsWorkflow),
            DeclareAttackersWorkflow => typeof(DeclareAttackersWorkflow),
            DeclareBlockersWorkflow => typeof(DeclareBlockersWorkflow),
            _ => null
        };

        private void ObserveDecision()
        {
            var active = game.CurrentInteraction;
            var pending = game.WorkflowController?.PendingWorkflow;
            var next = DecisionKind(pending) ?? DecisionKind(active);
            if (next != null && next != tableDecision && seat != 0)
                SetSeat(0);
            // The native controller may swap workflow instances while publishing an updated selection.
            // Treat an empty hand-off between them as part of the same interaction.
            if (next != null || pending != null || active != null)
                tableDecision = next;
        }

        private void SetSeat(uint id)
        {
            if (id != 0 && (!IsLive(id) || game.InteractionSystem?.DragController.IsDragging == true)) return;
            StopInspection();
            seat = id;
            move = id != 0;
        }

        // The native controller still sends this position through its spline and viewport update path.
        public static Vector3 FocusPosition(Vector3 original, uint id)
        {
            if (!HasFocus || current.seat != id || !current.game.MainCamera) return original;
            return current.Fit(id, current.game.MainCamera, original);
        }

        private Vector3 Fit(uint id, Camera camera, Vector3 original)
        {
            var avatar = game.ViewManager.GetAvatarById(id);
            if (!avatar || camera.orthographic) return original;
            var origin = avatar.transform.position;
            var rotation = camera.transform.rotation;
            var inverse = Quaternion.Inverse(rotation);
            var bounds = new Bounds(Vector3.zero, new Vector3(8f, 8f, 0f));

            void Include(Vector3 world) => bounds.Encapsulate(inverse * (world - origin));
            void IncludeCard(DuelScene_CDC card)
            {
                if (!card || !card.Collider) return;
                var box = card.Collider.bounds;
                var size = box.extents;
                for (int x = -1; x <= 1; x += 2)
                    for (int y = -1; y <= 1; y += 2)
                        for (int z = -1; z <= 1; z += 2)
                            Include(box.center + new Vector3(x * size.x, y * size.y, z * size.z));
            }

            if (avatar.LifeDisplayPosition) Include(avatar.LifeDisplayPosition.position);
            var table = game.GetComponent<CommanderTable>();
            bool nearOpponent = CommanderTable.IsNearOpponent(id);
            float? matCenter = null;
            if (nearOpponent && table.TryGetFocusMat(id, out var mat, out float matHeight))
            {
                const float inset = 2.5f;
                Include(new Vector3(mat.xMin + inset, matHeight, mat.yMin + inset));
                Include(new Vector3(mat.xMax - inset, matHeight, mat.yMin + inset));
                Include(new Vector3(mat.xMin + inset, matHeight, mat.yMax - inset));
                Include(new Vector3(mat.xMax - inset, matHeight, mat.yMax - inset));
                matCenter = (inverse * (new Vector3(mat.center.x, matHeight, mat.center.y) - origin)).x;
            }
            // Sparse local boards still have a real battlefield footprint. Use that footprint
            // so the camera does not center on just the avatar and the side-zone stacks.
            if (avatar.Model.IsLocalPlayer &&
                game.CardHolderManager.GetCardHolder(GREPlayerNum.Invalid, CardHolderType.Battlefield)
                    is BattlefieldCardHolder field && field.Layout is BattlefieldCardHolder.BattlefieldLayout layout)
            {
                foreach (var byOwner in layout.RegionsByCardTypeAndOwnerId.Values)
                {
                    if (!byOwner.TryGetValue(id, out var region) || region.LayoutVariant == null || !region.RegionLocator)
                        continue;
                    var rect = region.LayoutVariant.Bounds;
                    float y = region.RegionLocator.position.y;
                    Include(new Vector3(rect.xMin, y, rect.yMin));
                    Include(new Vector3(rect.xMax, y, rect.yMin));
                    Include(new Vector3(rect.xMin, y, rect.yMax));
                    Include(new Vector3(rect.xMax, y, rect.yMax));
                }
            }
            foreach (var card in game.ViewManager.GetAllCards())
                if (IsPermanent(card) && card.Model.Instance.Controller?.InstanceId == id)
                    IncludeCard(card);
            foreach (var holder in game.CardHolderManager.GetAllCardHolders())
            {
                if (nearOpponent && holder is OpponentHandCardHolder hand &&
                    hand.GetZone?.OwnerId == id)
                {
                    foreach (var card in hand.CardViews) IncludeCard(card);
                }
                // The relocated right-side piles are framed by the mat shelf. The native
                // holder roots can be outside their visible pile and skew the camera fit.
                if (!nearOpponent && holder is ZoneCardHolderBase zone && zone.GetZone?.OwnerId == id &&
                    zone.GetZoneType is ZoneType.Library or ZoneType.Graveyard && zone.CardRoot)
                    Include(zone.CardRoot.position);
                if (!nearOpponent && holder is IExileCardHolder exile && exile.GetSubCardHolderForPlayer(id)?.CardRoot is Transform exileAnchor)
                    Include(exileAnchor.position);
                if (holder is ICommandCardHolder command &&
                    command.GetSubCardHolderForPlayer(id) is ICardHolder commander)
                {
                    if (!nearOpponent && commander.CardRoot) Include(commander.CardRoot.position);
                    foreach (var card in commander.CardViews)
                        if (card && card.gameObject.activeInHierarchy) IncludeCard(card);
                }
            }

            const float padding = 4f;
            float fov = table.FocusFieldOfView(camera);
            float tangent = Mathf.Tan(fov * Mathf.Deg2Rad * 0.5f);
            var center = bounds.center;
            center.x = matCenter ?? center.x;
            float width = (bounds.extents.x + Mathf.Abs(center.x - bounds.center.x) + padding) / (0.72f * camera.aspect * tangent);
            float height = (bounds.extents.y + padding) / ((nearOpponent ? 0.76f : 0.64f) * tangent);
            float distance = Mathf.Max(39f, Mathf.Max(width, height) + bounds.extents.z);
            // Shift the content above the local hand and leave room beside the avatar for its label.
            float handClearance = nearOpponent ? 0.04f : 0.15f;
            return origin + rotation * (center + new Vector3(0f, -handClearance * tangent * distance, -distance));
        }

        public static IdealPoint KeepHoverOnScreen(IdealPoint point, DuelScene_CDC preview, Camera camera)
        {
            if (!current || !preview || !camera || !preview.ActiveScaffold) return point;
            var position = point.Position;
            var scale = point.Scale;
            FitHover(preview, camera, point.Rotation, ref position, ref scale);
            point.Position = position;
            point.Scale = scale;
            return point;
        }

        private void FitCurrentHover()
        {
            if (game.InteractionSystem?.HoverController is not CardHoverController hover ||
                !hover.HoverCardCopy || !hover.HoverCardCopy.ActiveScaffold || !game.MainCamera) return;
            var preview = hover.HoverCardCopy;
            var root = preview.Root;
            var position = root.position;
            var scale = root.localScale;
            FitHover(preview, game.MainCamera, root.rotation, ref position, ref scale);
            if ((root.position - position).sqrMagnitude > .000001f) root.position = position;
            if (root.localScale != scale) root.localScale = scale;
        }

        private static void FitHover(DuelScene_CDC preview, Camera camera, Quaternion rotation,
            ref Vector3 position, ref Vector3 scale)
        {
            // Scaffold collider bounds are card-local. Project the finished transform rather than
            // translating those bounds as if they were coordinates in the battlefield scene.
            var collider = preview.Collider;
            if (!collider) return;
            var bounds = new Bounds(collider.center, collider.size);
            var localGeometry = preview.Root.worldToLocalMatrix * collider.transform.localToWorldMatrix;
            var viewport = camera.pixelRect;
            float margin = Mathf.Max(5f, viewport.height * .012f);
            viewport = Rect.MinMaxRect(viewport.xMin + margin, viewport.yMin + margin,
                viewport.xMax - margin, viewport.yMax - margin);
            float pixelScale = camera.orthographic ? camera.pixelRect.height / (2f * camera.orthographicSize) :
                camera.pixelRect.height / (2f * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f));
            for (int pass = 0; pass < 5; pass++)
            {
                var lower = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                var upper = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                for (int corner = 0; corner < 8; corner++)
                {
                    var screen = camera.WorldToScreenPoint(position + rotation *
                        Vector3.Scale(scale, localGeometry.MultiplyPoint3x4(CommanderTable.BoundsCorner(bounds, corner))));
                    if (screen.z <= camera.nearClipPlane) return;
                    float worldPerPixel = (camera.orthographic ? 1f : screen.z) / pixelScale;
                    lower = Vector2.Max(lower, (viewport.min - (Vector2)screen) * worldPerPixel);
                    upper = Vector2.Min(upper, (viewport.max - (Vector2)screen) * worldPerPixel);
                }
                if (lower.x <= upper.x && lower.y <= upper.y)
                {
                    position += camera.transform.right * Mathf.Clamp(0f, lower.x, upper.x) +
                        camera.transform.up * Mathf.Clamp(0f, lower.y, upper.y);
                    return;
                }
                // Only shrink when the full native silhouette cannot fit at its original size.
                scale *= .85f;
            }
        }

        public static bool InspectStack(CdcStackCounterView counter, SimpleInteractionType click)
        {
            if (!current || !counter || click != SimpleInteractionType.Secondary ||
                current.game.BrowserManager?.IsBrowserVisible == true) return false;
            var battlefield = current.game.CardHolderManager
                .GetCardHolder(GREPlayerNum.Invalid, CardHolderType.Battlefield) as IBattlefieldCardHolder;
            var stack = battlefield?.GetStackForInstanceId(counter.parentInstanceId);
            return stack != null && current.StartInspection(stack.AllCards);
        }

        private static bool IsPermanent(DuelScene_CDC card) => card && card.Model?.Instance != null &&
            card.HolderType == CardHolderType.Battlefield && card.Model.ZoneType == ZoneType.Battlefield;

        private static bool IsInspectable(DuelScene_CDC card) =>
            IsPermanent(card) && card.VisualModel != null && card.VisualModel.GrpId != 0 &&
            !card.VisualModel.IsDisplayedFaceDown;

        private bool StartInspection(IEnumerable<DuelScene_CDC> cards)
        {
            if (game.CardHolderManager?.Examine == null || panel == null) return false;
            var ids = cards.Where(IsInspectable).Select(card => card.InstanceId).Distinct().ToArray();
            if (ids.Length == 0) return false;
            inspection.Clear();
            inspection.AddRange(ids);
            cardIndex = 0;
            ShowCard();
            return true;
        }

        private DuelScene_CDC CurrentCard()
        {
            if (inspection.Count == 0) return null;
            var card = game.ViewManager.GetCardView(inspection[cardIndex]);
            return IsInspectable(card) ? card : null;
        }

        private void Step(int direction)
        {
            while (inspection.Count > 0)
            {
                cardIndex = (cardIndex + inspection.Count + direction) % inspection.Count;
                if (CurrentCard())
                {
                    ShowCard();
                    return;
                }
                inspection.RemoveAt(cardIndex);
                cardIndex = Mathf.Max(0, cardIndex - (direction > 0 ? 1 : 0));
            }
            StopInspection();
        }

        private void ShowCard()
        {
            var card = CurrentCard();
            if (!card) { StopInspection(); return; }
            game.InteractionSystem.HoverController.EndHover();
            game.CardHolderManager.Examine.ExamineCard(card);
            string status = card.Model.Instance.IsTapped ? "Tapped" : "Untapped";
            cardPosition.text = $"{cardIndex + 1} of {inspection.Count}  ·  {status}";
        }

        private void StopInspection()
        {
            if (inspection.Count == 0) return;
            inspection.Clear();
            game.CardHolderManager?.Examine?.Dismiss();
        }

        private bool CanChoose(DuelScene_CDC card) =>
            !eliminated && card && game.CurrentInteraction is SelectTargetsWorkflow workflow &&
            workflow.CanClick(card, SimpleInteractionType.Primary);

        private void ChooseTarget()
        {
            var card = CurrentCard();
            if (!CanChoose(card)) return;
            StopInspection();
            game.InteractionSystem.HandleViewDismissCardClick(card);
        }

        private void LateUpdate()
        {
            if (!game || game.MatchManager == null || !game.MainCamera || game.ViewManager == null) return;
            state ??= game.Context.Get<IGameStateProvider>();
            settings ??= game.Context.Get<SettingsMenuHost>();
            MtgGameState model = state?.CurrentGameState;
            if (model == null || model.Players.Count < 3) return;
            if (!canvas) BuildControls();
            decisions ??= CommanderDecisionStatus.For(game);
            ObserveDecision();
            UpdateSpectator(model);
            bool modalOpen = game.BrowserManager?.IsBrowserVisible == true || settings?.IsGameObjectActive() == true;
            bool complete = game.MatchManager.MatchState == MatchState.MatchComplete;
            canvas.gameObject.SetActive(!modalOpen && !CommanderVersus.IsShowing);
            if (modalOpen) StopInspection();

            var size = new Vector2(game.MainCamera.pixelWidth, game.MainCamera.pixelHeight);
            if (size != viewSize)
            {
                viewSize = size;
                if (seat != 0) move = true;
            }
            overview.interactable = seat != 0;
            CommanderControlSkin.SetTableSelected(overview, seat == 0);
            foreach (var player in game.MatchManager.Players)
            {
                var id = player.SeatId;
                if (!seatButtons.TryGetValue(id, out var control))
                {
                    var button = AddButton(panel, player.ScreenName, () => SetSeat(id));
                    button.transform.SetSiblingIndex(seatButtons.Count + 1);
                    var label = button.GetComponentInChildren<Text>();
                    label.resizeTextForBestFit = false;
                    label.horizontalOverflow = HorizontalWrapMode.Overflow;
                    label.gameObject.AddComponent<RectMask2D>();
                    var status = MakeText(button.transform, "");
                    status.fontStyle = FontStyle.Bold;
                    status.fontSize = 10;
                    status.resizeTextForBestFit = false;
                    status.rectTransform.anchorMin = Vector2.zero;
                    status.rectTransform.anchorMax = new Vector2(1f, .47f);
                    status.rectTransform.offsetMin = new Vector2(3f, 0f);
                    status.rectTransform.offsetMax = new Vector2(-3f, 0f);
                    control = new SeatControl { Button = button, Name = label, Status = status };
                    seatButtons.Add(id, control);
                }
                control.Button.interactable = IsLive(id);
                CommanderControlSkin.SetTableSelected(control.Button, id == seat);
                bool eliminated = model.TryGetPlayer(id, out var visiblePlayer) && visiblePlayer.Status == PlayerStatus.PendingLoss;
                bool turn = id == model.ActivePlayer?.InstanceId;
                string marker = complete ? "" : decisions?.Marker(id) ?? "";
                var tone = eliminated ? new Color32(209, 174, 161, 255)
                    : marker == "Reconnecting" ? new Color32(248, 194, 136, 255)
                    : marker == "Choosing" ? new Color32(156, 227, 217, 255)
                    : new Color32(247, 216, 152, 255);
                if (eliminated) marker = "Eliminated";
                else if (turn && !complete) marker = marker.Length == 0 ? "Turn" : "Turn • " + marker;
                var name = id == model.LocalPlayer?.InstanceId ? "Your battlefield" : player.ScreenName;
                bool ai = LocalMatch.CommanderAi(id);
                control.Name.rectTransform.anchorMin = new Vector2(0, marker.Length == 0 ? 0f : .47f);
                ApplySeatName(control, name, ai);
                control.Status.text = marker;
                control.Status.color = tone;
            }

            FitCurrentHover();

            var card = CurrentCard();
            if (inspection.Count > 0 && (!card || game.CardHolderManager.Examine?.ClonedCardView?.isActiveAndEnabled != true))
                StopInspection();
            bool examining = inspection.Count > 0;
            cardPosition.gameObject.SetActive(examining);
            previous.gameObject.SetActive(examining);
            next.gameObject.SetActive(examining);
            previous.interactable = next.interactable = inspection.Count > 1;
            close.gameObject.SetActive(examining);
            chooseTarget.gameObject.SetActive(examining && CanChoose(card));
        }

        private static void ApplySeatName(SeatControl control, string name, bool ai)
        {
            var label = control.Name;
            string suffix = ai ? " · AI" : "";
            string title = name + suffix;
            float width = label.rectTransform.rect.width;
            if (control.FullName == title && Mathf.Abs(control.NameWidth - width) < .5f) return;
            control.FullName = title;
            control.NameWidth = width;
            if (width > 0f)
            {
                var settings = label.GetGenerationSettings(label.rectTransform.rect.size);
                var generator = label.cachedTextGeneratorForLayout;
                float limit = width * label.pixelsPerUnit;
                for (int count = name.Length; count > 0 && generator.GetPreferredWidth(title, settings) > limit;)
                {
                    count--;
                    if (count > 0 && char.IsHighSurrogate(name[count - 1])) count--;
                    title = name.Substring(0, count) + "…" + suffix;
                }
            }
            if (label.text != title) label.text = title;
        }

        private void UpdateSpectator(MtgGameState model)
        {
            if (!eliminated && model.LocalPlayer?.Status == PlayerStatus.PendingLoss)
            {
                eliminated = true;
                SetSeat(0);
                game.InteractionSystem?.CancelAnyDrag();
                game.UIManager?.ClearInteractions();
            }
            bool spectating = eliminated && Pantry.Get<MatchManager>()?.MatchState != MatchState.MatchComplete;
            spectatorStatus.gameObject.SetActive(spectating);
            leaveMatch.gameObject.SetActive(spectating);
            if (!eliminated) return;
            var ui = game.UIManager;
            if (ui != null)
            {
                ui.GetMainPromptButton()?.SetActive(false);
                ui.GetSecondaryPromptButton()?.SetActive(false);
                if (ui.EndTurnButton) ui.EndTurnButton.gameObject.SetActive(false);
            }
        }

        private static void LeaveSpectatorMatch()
        {
            if (!LocalMatch.CommanderHost)
            {
                Exit();
                return;
            }
            SystemMessageManager.Instance?.ShowMessage("End hosted match?",
                "Leaving will end the match for everyone.", "Keep spectating", () => { },
                "End match", Exit);

            void Exit()
            {
                if (CommanderMenu.MatchActive && MatchSceneManager.Instance != null)
                    MatchSceneManager.Instance.ExitMatchScene();
                else
                    Application.Quit();
            }
        }

        private void BuildControls()
        {
            var root = new GameObject("Commander navigation", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            root.transform.SetParent(transform, false);
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 80;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = 0.5f;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            panel = BuildRow(root.transform, "Table controls", 9);
            var details = BuildRow(root.transform, "Inspection and spectator controls", 42);

            overview = AddButton(panel, "Table overview", () => SetSeat(0));
            AddButton(panel, "Inspect permanents", () => StartInspection(game.ViewManager.GetAllCards().Where(card =>
                IsPermanent(card) && (seat == 0 || card.Model.Instance.Controller?.InstanceId == seat))), 118);
            cardPosition = AddLabel(details, "Permanent position");
            previous = AddButton(details, "Previous permanent", () => Step(-1), 116);
            next = AddButton(details, "Next permanent", () => Step(1));
            chooseTarget = AddButton(details, "Choose this target", ChooseTarget, 116);
            close = AddButton(details, "Close inspection", StopInspection);
            spectatorStatus = AddLabel(details, "Spectator status");
            spectatorStatus.text = "Eliminated · Spectating";
            leaveMatch = AddButton(details, "Leave match", LeaveSpectatorMatch, 84);
        }

        private static RectTransform BuildRow(Transform parent, string name, float top)
        {
            var item = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            var row = item.GetComponent<RectTransform>();
            row.SetParent(parent, false);
            row.anchorMin = row.anchorMax = row.pivot = new Vector2(.5f, 1f);
            row.anchoredPosition = new Vector2(0, -top);
            var layout = item.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 5f;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleCenter;
            var fitter = item.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return row;
        }

        private Text AddLabel(RectTransform row, string name)
        {
            var label = MakeText(row, "");
            label.gameObject.name = name;
            var layout = label.gameObject.AddComponent<LayoutElement>();
            layout.preferredWidth = 124;
            layout.preferredHeight = 24;
            return label;
        }

        private Button AddButton(RectTransform row, string title, UnityEngine.Events.UnityAction click, int width = 104)
        {
            var item = new GameObject(title, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            item.transform.SetParent(row, false);
            var layout = item.GetComponent<LayoutElement>();
            layout.preferredWidth = width;
            layout.preferredHeight = row == panel ? 28 : 24;
            var button = item.GetComponent<Button>();
            button.targetGraphic = item.GetComponent<Image>();
            CommanderControlSkin.ApplyTable(button, title == "Leave match");
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(click);
            var label = MakeText(item.transform, title).rectTransform;
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.offsetMin = new Vector2(4, 0);
            label.offsetMax = new Vector2(-4, 0);
            return button;
        }

        private Text MakeText(Transform parent, string value)
        {
            var item = new GameObject("Label", typeof(RectTransform), typeof(Text));
            item.transform.SetParent(parent, false);
            var text = item.GetComponent<Text>();
            text.font = font;
            text.fontSize = 12;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 10;
            text.resizeTextMaxSize = 12;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color32(245, 233, 212, 255);
            text.text = value;
            return text;
        }

        private void OnDestroy()
        {
            if (current == this) current = null;
        }
    }
}
