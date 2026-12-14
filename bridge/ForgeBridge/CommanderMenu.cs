using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using AssetLookupTree;
using AssetLookupTree.Payloads.Prefab;
using Core.Code.AssetLookupTree.AssetLookup;
using Core.Code.Decks;
using Core.Code.Input;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Wizards.Mtga;
using Wizards.Mtga.Decks;
using Wizards.Mtga.PlayBlade;

namespace ForgeBridge
{
    /// <summary>Commander controls on the existing menu canvas. Forge owns the lobby, decks and match.</summary>
    public sealed partial class CommanderMenu : MonoBehaviour, IBackActionHandler
    {
        internal const string CustomEvent = "CustomPlay_Commander";
        private static readonly string Key = Environment.GetEnvironmentVariable("FORGEBRIDGE_COMMANDER_MENU_KEY");
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
        }) { Timeout = TimeSpan.FromSeconds(45) };
        private static readonly int ArtPort = int.TryParse(Environment.GetEnvironmentVariable("FORGEBRIDGE_ARTPORT"), out int port) ? port : 30011;
        private static readonly Color Surface = new Color32(24, 30, 39, 255);
        private static readonly Color ButtonFace = CommanderControlSkin.Surface;
        private static readonly Color Accent = CommanderControlSkin.Accent;
        private static readonly Color Muted = new Color32(174, 185, 202, 255);
        private RectTransform panel;
        private readonly List<GameObject> suspended = new List<GameObject>();
        private IActionSystem navigation;
        private CustomButton nativePlay;
        private TMP_FontAsset nativeFont;
        private TMP_FontAsset nativeHeading;
        private static Task cleanup = Task.CompletedTask;
        private static CommanderMenu current;
        private Task<JObject> requestInFlight;
        private string activeAction;
        private Action afterStatus;
        private Font font;
        private JObject view;
        private JArray choices;
        private string error;
        private string notice;
        private bool opened;
        private bool busy;
        private bool editingDeck;
        private bool editingSpeed;
        private int aiProfileSlot;
        private Guid nativeDeck;
        private static readonly string[] AiSpeeds = { "Instant", "Fast", "Normal", "Relaxed" };
        private int deckSlot;
        private string deckSource;
        private string selectedDeck;
        private DeckViewInfo selectedDeckView;
        private readonly Dictionary<int, DeckViewInfo> seatDecks = new Dictionary<int, DeckViewInfo>();
        private readonly Dictionary<int, AssetLoader.AssetTracker<Texture2D>> seatArt = new Dictionary<int, AssetLoader.AssetTracker<Texture2D>>();
        private bool listSaved;
        private string invitationText;
        private string importText;
        private float nextPoll;
        private string rendered;
        private bool confirming;
        private bool closeAfterRequest;
        private int pageGeneration;
        internal static bool MatchActive { get; private set; }
        private static bool matchClosing;
        private static long expiry;
        private static bool warned;

        internal static bool Available => !LocalStartup.DuelMode && !string.IsNullOrEmpty(Key) && LocalMatch.Host == "127.0.0.1";

        private const BindingFlags NativeFields = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo SelectionInfo = typeof(FindMatchBladeView).GetField("_selectionInfo", NativeFields);
        private static readonly FieldInfo PlayButton = typeof(FindMatchBladeView).GetField("_playButton", NativeFields);
        private static readonly FieldInfo NativeClick = typeof(CustomButton).GetField("_onClick", NativeFields);
        private static readonly FieldInfo NativeClickDown = typeof(CustomButton).GetField("_onClickDown", NativeFields);
        private static readonly FieldInfo NativeRightClick = typeof(CustomButton).GetField("_onRightClick", NativeFields);

        private static FindMatchSelectionInfo CommanderSelection(FindMatchBladeView blade)
        {
            if (!Available) return null;
            var selected = (SelectionInfo?.GetValue(blade) as BladeSelectionInfo)?.FindMatchInfo;
            return selected?.SelectedEventName == CustomEvent ? selected : null;
        }

        public static void ConfigurePlayButton(FindMatchBladeView blade)
        {
            // Joining a private room does not require a deck to be selected yet.
            if (CommanderSelection(blade) != null && PlayButton?.GetValue(blade) is CustomButton play)
                play.Interactable = true;
        }

        public static bool OpenFromPlay(FindMatchBladeView blade)
        {
            var selection = CommanderSelection(blade);
            if (selection == null) return false;
            var play = blade.GetComponentInParent<PlayBladeV3>();
            if (play == null) return true;
            var menu = PageFor(play);
            menu.nativeDeck = selection.SelectedDeckId;
            menu.Open(blade);
            return true;
        }

        private static CommanderMenu PageFor(PlayBladeV3 play)
        {
            var menu = play.GetComponent<CommanderMenu>();
            if (menu == null)
            {
                menu = play.gameObject.AddComponent<CommanderMenu>();
                menu.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }
            return menu;
        }

        private void Open(FindMatchBladeView blade)
        {
            if (opened || MatchActive) return;
            if (panel == null && !BuildPage(blade))
            {
                SystemMessageManager.ShowSystemMessage("Commander", "This Arena build does not expose the Commander Play page.");
                return;
            }
            opened = true;
            pageGeneration++;
            current = this;
            error = notice = null;
            foreach (Transform sibling in panel.parent)
            {
                if (sibling == panel || !sibling.gameObject.activeSelf) continue;
                suspended.Add(sibling.gameObject);
                sibling.gameObject.SetActive(false);
            }
            panel.gameObject.SetActive(true);
            navigation = Pantry.Get<IActionSystem>();
            navigation?.PushFocus(this);
            Render();
            Send("status");
        }

        private bool BuildPage(FindMatchBladeView blade)
        {
            // The Play blade owns both the stock popout and this sibling view. Its SafeArea scales and
            // animates with the native blade and leaves the global navigation bar available.
            var safe = transform.Find("SafeArea");
            var popout = safe?.Find("Popout");
            if (popout == null || !blade.transform.IsChildOf(popout)) return false;
            nativePlay = PlayButton?.GetValue(blade) as CustomButton;
            nativeFont = nativePlay?.GetComponentInChildren<TextMeshProUGUI>(true)?.font;
            nativeHeading = popout.GetComponentsInChildren<TextMeshProUGUI>(true)
                .Where(label => label.font != null).OrderByDescending(label => label.fontSize).FirstOrDefault()?.font;
            panel = Region(safe, .025f, .035f, .975f, .915f);
            panel.name = "Commander lobby";
            Paint(panel, Surface);
            panel.gameObject.AddComponent<CanvasGroup>();
            panel.gameObject.SetActive(false);
            return true;
        }

        private void OnDisable()
        {
            if (!opened) return;
            if (!MatchActive) cleanup = ReleaseAfter(Task.WhenAll(cleanup, requestInFlight ?? Task.CompletedTask));
            closeAfterRequest = false;
            afterStatus = null;
            StopAllCoroutines();
            FinishRequest();
            Hide();
        }

        private void OnDestroy()
        {
            ClearSeatArt();
        }

        private void Update()
        {
            if (!opened || busy || editingDeck || editingSpeed || aiProfileSlot != 0 || confirming || Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 1.5f;
            Send("status");
        }

        private void Send(string action, JObject args = null, Action<JObject> success = null)
        {
            if (busy)
            {
                if (activeAction == "status" && action != "status" && afterStatus == null)
                {
                    afterStatus = () => Send(action, args, success);
                    if (panel != null) panel.GetComponent<CanvasGroup>().interactable = false;
                }
                return;
            }
            busy = true;
            activeAction = action;
            if (action != "status")
            {
                error = notice = null;
                if (panel != null) panel.GetComponent<CanvasGroup>().interactable = false;
            }
            StartCoroutine(Wait(action, args, success));
        }

        private IEnumerator Wait(string action, JObject args, Action<JObject> success)
        {
            while (!cleanup.IsCompleted) yield return null;
            var task = requestInFlight = Request(action, args);
            while (!task.IsCompleted) yield return null;
            if (task.IsFaulted || task.IsCanceled)
            {
                error = "Commander is unavailable. Check that MTGA Forge is running and up to date.";
                FinishRequest();
                Render();
                yield break;
            }
            var reply = task.Result;
            if (reply["error"] != null)
            {
                error = (string)reply["error"];
                FinishRequest();
                Render();
                yield break;
            }
            if (success == null)
            {
                if (!JToken.DeepEquals(view, reply) && action == "status") error = notice = null;
                view = reply;
            }
            else success(reply);
            if ((action == "solo" || action == "host" || action == "join") && nativeDeck != Guid.Empty)
            {
                string id = nativeDeck.ToString();
                nativeDeck = Guid.Empty;
                var saved = requestInFlight = Request("decks", new JObject { ["source"] = "saved" });
                while (!saved.IsCompleted) yield return null;
                if (saved.Status == TaskStatus.RanToCompletion && saved.Result["decks"] is JArray candidates &&
                    candidates.Any(deck => string.Equals((string)deck["id"], id, StringComparison.OrdinalIgnoreCase)))
                {
                    int slot = action == "join" ? 0 : 1;
                    var selection = requestInFlight = Request("deck", new JObject { ["slot"] = slot, ["id"] = id });
                    while (!selection.IsCompleted) yield return null;
                    if (selection.Status == TaskStatus.RanToCompletion)
                    {
                        if (selection.Result["error"] != null) error = (string)selection.Result["error"];
                        else view = selection.Result;
                    }
                }
            }
            FinishRequest();
            if (opened) Render();
        }

        private void FinishRequest()
        {
            busy = false;
            activeAction = null;
            requestInFlight = null;
            var queued = afterStatus;
            afterStatus = null;
            if (panel && panel.TryGetComponent<CanvasGroup>(out var controls)) controls.interactable = true;
            if (closeAfterRequest && opened)
            {
                closeAfterRequest = false;
                Back();
            }
            else if (opened) queued?.Invoke();
        }

        private static async Task ReleaseAfter(Task pending)
        {
            try { if (pending != null) await pending.ConfigureAwait(false); }
            catch { /* The abandoned request still needs a leave attempt. */ }
            try { await Request("leave").ConfigureAwait(false); }
            catch { Log.Info("Commander: could not release the closed lobby."); }
        }

        private static async Task<JObject> Request(string action, JObject args = null)
        {
            args ??= new JObject();
            args["action"] = action;
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + ArtPort + "/commander");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Key);
            request.Content = new StringContent(args.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
            using var reply = await Http.SendAsync(request).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            return JObject.Parse(await reply.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        private void Render()
        {
            if (!opened || panel == null) return;
            string mode = (string)view?["mode"];
            string frame = view?.ToString(Newtonsoft.Json.Formatting.None) + error + notice +
                editingDeck + deckSlot + deckSource + selectedDeck + choices?.Count + listSaved + editingSpeed + aiProfileSlot +
                friendSeat + (friendSeat == 0 ? "" : FriendRosterState());
            if (frame == rendered) return;
            rendered = frame;
            ClearPage();
            Label(Region(panel, .04f, .84f, .76f, .97f), "Commander", 44, TextAnchor.MiddleLeft, Color.white);
            AtButton(panel, .81f, .86f, .965f, .95f,
                mode == null || editingDeck || editingSpeed || aiProfileSlot != 0 || friendSeat != 0 ? "Back" : "Close lobby", Back);
            Paint(Region(panel, .04f, .831f, .96f, .834f), new Color32(154, 121, 78, 215)).raycastTarget = false;
            string status = error ?? notice ?? (string)view?["status"] ?? (string)view?["blocker"];
            if (!string.IsNullOrWhiteSpace(status))
                Label(Region(panel, .035f, .025f, .965f, .15f), status, 19, TextAnchor.MiddleLeft, error == null ? Muted : new Color32(255, 186, 134, 255));
            if (editingDeck) { DrawDecks(); return; }
            if (editingSpeed) { DrawAiSpeed(); return; }
            if (aiProfileSlot != 0) { DrawAiProfile(); return; }
            if (friendSeat != 0) { DrawFriendSelection(); return; }
            if (mode == null) { DrawEntry(); return; }
            DrawLobby(mode);
        }

        private void DrawEntry()
        {
            AtButton(panel, .04f, .67f, .35f, .78f, "Play against AI", () => Send("solo"), true);
            AtButton(panel, .04f, .51f, .35f, .62f, "Host private Commander", () => Send("host"), true)
                .interactable = EnabledOnline();
            Label(Region(panel, .39f, .51f, .95f, .62f), EnabledOnline()
                ? "Invite up to three friends through the private relay."
                : "Internet hosting needs an authorized coordinator configured for this installation.", 20, TextAnchor.MiddleLeft, Muted);
            var input = Input(Region(panel, .04f, .33f, .72f, .43f), "Paste your private invitation", false, 256);
            input.inputType = InputField.InputType.Password;
            input.text = invitationText ?? "";
            input.onValueChanged.AddListener(value => invitationText = value);
            AtButton(panel, .74f, .33f, .96f, .43f, "Join private game",
                () => Send("join", new JObject { ["invite"] = input.text.Trim() })).interactable = EnabledOnline();
            Label(Region(panel, .04f, .18f, .96f, .28f),
                "The relay gathers a fixed guest list before opening. Its three-hour lifetime includes lobby time.",
                19, TextAnchor.MiddleLeft, Muted);
        }

        private bool EnabledOnline() => (bool?)view?["online"] == true;

        internal static bool JoinFromInvitation(string invitation)
        {
            var page = current;
            if (!page || !page.opened || page.busy || page.view?["mode"] != null || !page.EnabledOnline()
                || string.IsNullOrWhiteSpace(invitation) || invitation.Length > 256) return false;
            page.Send("join", new JObject { ["invite"] = invitation.Trim() });
            return true;
        }

        private void DrawLobby(string mode)
        {
            bool host = mode != "guest";
            bool gathering = (bool?)view["gathering"] == true;
            bool formed = (bool?)view["formed"] == true;
            bool started = (bool?)view["started"] == true;
            int local = (int?)view["localSlot"] ?? 0;
            Label(Region(panel, .04f, .72f, .96f, .81f),
                mode == "solo" ? "Solo Commander" : "Private Commander  /  Internet relay", 23, TextAnchor.MiddleLeft, Muted);
            foreach (JObject row in (JArray)view["rows"])
            {
                int slot = (int)row["slot"];
                string kind = (string)row["kind"];
                float y = .62f - (slot - 1) * .107f;
                Paint(Region(panel, .035f, y, .965f, y + .09f), new Color32(36, 44, 56, 255));
                string name = (string)row["name"];
                var invite = InvitationFor(slot);
                var friend = FindFriend((string)invite?["account"]);
                if (string.IsNullOrEmpty(name) && friend != null) name = friend.FullName;
                string player = kind == "Empty" ? "Empty" : string.IsNullOrEmpty(name) ? "Human guest" : name;
                Label(Region(panel, .047f, y, .065f, y + .09f), slot.ToString(), 17, TextAnchor.MiddleLeft, Muted);
                if (kind != "Empty")
                {
                    var avatar = Paint(Region(panel, .068f, y + .009f, .109f, y + .081f), Color.white);
                    avatar.sprite = CosmeticIcons.Acquire("/ServerRewards/ForgeAvatar_" +
                        (kind == "AI" ? "Avatar_Basic_ChandraNalaar" : slot == local ? LocalProfile.Avatar : "Avatar_Basic_Adventurer")) as Sprite;
                    avatar.preserveAspect = true;
                    avatar.raycastTarget = false;
                    avatar.enabled = avatar.sprite != null;
                }
                Label(Region(panel, .116f, y, .245f, y + .09f), player, 19, TextAnchor.MiddleLeft, Color.white);
                string connection = kind == "Human" ? ((bool)row["connected"] ? "Connected" : "Waiting") : kind;
                if (kind == "Human" && !(bool)row["connected"] && invite != null)
                    connection = InvitationStatus(invite);
                string aiProfile = (string)row["aiProfile"] ?? "Forge setting";
                bool pickProfile = kind == "AI" && host && !started && view["aiProfiles"] is JArray profiles && profiles.Count > 0;
                if (kind == "AI" && !pickProfile) connection += " · " + aiProfile;
                string details = kind == "Empty" ? "" : connection + "  /  " + ((bool)row["ready"] ? "Ready" : "Not ready") + "\n" + (string)row["deck"];
                bool artwork = kind != "Empty" && (slot == local || host && kind == "AI") && DrawSeatArt(slot, y);
                var info = Label(Region(panel, artwork ? .34f : .25f, y, pickProfile ? .51f : .65f, y + .09f), details, 16, TextAnchor.MiddleLeft, Muted);
                info.textWrappingMode = TextWrappingModes.Normal;
                if (pickProfile)
                    AtButton(panel, .52f, y + .01f, .65f, y + .08f, "AI · " + aiProfile,
                        () => { aiProfileSlot = slot; Render(); }).gameObject.name = "Commander slot " + slot + " AI behaviour";
                if (!started && host && slot > 1 && !gathering && !formed)
                    SeatType(Region(panel, .66f, y + .01f, .798f, y + .08f), mode, slot, kind);
                if (!started && (slot == local || host && kind == "AI"))
                    AtButton(panel, .816f, y + .01f, .95f, y + .08f, "Select deck", () => ChooseDeck(slot))
                        .gameObject.name = "Commander slot " + slot + " deck";
                if (host && slot > 1 && gathering && kind == "Human" && !Reserved(invite))
                    AtButton(panel, .792f, y + .01f, .95f, y + .08f, "Copy invitation", () =>
                        Send("invite", new JObject { ["slot"] = slot }, reply =>
                        {
                            GUIUtility.systemCopyBuffer = (string)reply["invite"];
                            notice = "Copied the private invitation for slot " + slot + ". Share it only with that guest.";
                        })).gameObject.name = "Commander slot " + slot + " invitation";
                if (host && slot > 1 && kind == "Human" && !gathering && !formed && (bool?)view["friendInvites"] == true)
                {
                    string label = Reserved(invite) ? "Manage invite" : "Invite friend";
                    AtButton(panel, .81f, y + .01f, .95f, y + .08f, label, () => { friendSeat = slot; Render(); })
                        .gameObject.name = "Commander slot " + slot + " friend";
                }
            }
            if (local == 0 && !host)
            {
                Label(Region(panel, .045f, .34f, .96f, .60f),
                    (string)view["deck"] ?? "Prepare a deck while waiting for your seat.", 23, TextAnchor.MiddleLeft, Color.white);
                AtButton(panel, .045f, .19f, .24f, .29f, "Select deck", () => ChooseDeck(0));
            }
            string speed = (string)view["aiPacing"];
            if (speed != null)
            {
                if (host && !started)
                    AtButton(panel, .37f, .16f, .65f, .25f, "AI speed · " + speed, () => { editingSpeed = true; Render(); });
                else
                    Label(Region(panel, .37f, .16f, .65f, .25f), "AI speed · " + speed, 19, TextAnchor.MiddleCenter, Muted);
            }
            if (started)
                AtButton(panel, .76f, .16f, .96f, .25f, "Enter match", () => Send("enter", success: Enter), true);
            else if (host)
            {
                if (mode == "host" && !gathering && !formed)
                    AtButton(panel, .04f, .16f, .33f, .25f, "Gather invited players", () => Send("gather"), true);
                if (mode == "host" && (gathering || formed))
                    AtButton(panel, .04f, .16f, .33f, .25f, "Reset gathering", () =>
                        Confirm("Reset gathering", "Clear the current invitations and release any joined guests?",
                            () => Send("cancelGathering")));
                var start = AtButton(panel, .76f, .16f, .96f, .25f, "Start match", () =>
                {
                    if (formed) Confirm("Start match", "The relay room expires within three hours of formation. Time in the lobby counts toward that limit.", () => Send("start"));
                    else Send("start");
                }, true);
                start.interactable = view["blocker"] == null && !gathering && (mode == "solo" || formed);
            }
            else if (local != 0)
            {
                bool ready = (bool)view["ready"];
                AtButton(panel, .76f, .16f, .96f, .25f, ready ? "Unready" : "Ready",
                    () => Send("ready", new JObject { ["ready"] = !ready }), true);
            }
        }

        private bool DrawSeatArt(int slot, float y)
        {
            if (!seatDecks.TryGetValue(slot, out var deck) || string.IsNullOrEmpty(deck.deckImageAssetPath)) return false;
            if (!seatArt.TryGetValue(slot, out var tracker))
            {
                tracker = new AssetLoader.AssetTracker<Texture2D>("Commander seat " + slot);
                seatArt[slot] = tracker;
            }
            var texture = tracker.Acquire(deck.deckImageAssetPath);
            if (texture == null) return false;
            var image = Region(panel, .255f, y + .009f, .326f, y + .081f).gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = false;
            deck.crop?.ApplyToUi(image);
            return true;
        }

        private void ClearSeatArt()
        {
            foreach (var tracker in seatArt.Values) tracker.Cleanup();
            seatArt.Clear();
            seatDecks.Clear();
            selectedDeckView = null;
        }

        private void SeatType(RectTransform region, string mode, int slot, string kind)
        {
            var types = mode == "solo" ? new[] { "AI", "Empty" } : new[] { "Human", "AI", "Empty" };
            for (int i = 0; i < types.Length; i++)
            {
                string choice = types[i];
                float start = i / (float)types.Length;
                Button(Region(region, start, 0, start + 1f / types.Length - .015f, 1), choice, $"Commander slot {slot} {choice}",
                    () => Send("configure", new JObject { ["slot"] = slot, ["kind"] = choice }, reply =>
                    {
                        view = reply;
                        seatDecks.Remove(slot);
                        if (seatArt.TryGetValue(slot, out var tracker)) tracker.Cleanup();
                    }), choice == kind ? Accent : ButtonFace)
                    .interactable = choice != kind;
            }
        }

        private void DrawAiSpeed()
        {
            Label(Region(panel, .06f, .60f, .94f, .78f), "AI speed", 30, TextAnchor.MiddleLeft, Color.white);
            Label(Region(panel, .06f, .45f, .94f, .59f),
                "How long Forge shows an AI spell, stack ability, or combat declaration before moving on. Lands and resolutions pause for less time.",
                20, TextAnchor.MiddleLeft, Muted);
            string selected = (string)view["aiPacing"];
            string[] durations = { "No delay", "About 0.5 s", "About 1.5 s", "About 3 s" };
            for (int i = 0; i < AiSpeeds.Length; i++)
            {
                string speed = AiSpeeds[i];
                float left = .06f + i * .224f;
                AtButton(panel, left, .28f, left + .21f, .39f, speed + "  ·  " + durations[i],
                    () => Send("pacing", new JObject { ["speed"] = speed }, reply =>
                    {
                        view = reply;
                        editingSpeed = false;
                    }), selected == speed);
            }
        }

        private void DrawAiProfile()
        {
            int slot = aiProfileSlot;
            var row = view["rows"][slot - 1];
            Label(Region(panel, .06f, .62f, .94f, .78f), "AI behaviour · " + (string)row["name"],
                30, TextAnchor.MiddleLeft, Color.white);
            Label(Region(panel, .06f, .48f, .94f, .61f),
                "Choose how this opponent plays. Hard and Hardest can spend longer thinking. Forge setting uses the host's existing Forge preference.",
                20, TextAnchor.MiddleLeft, Muted);
            string selected = (string)row["aiProfile"] ?? "";
            var profiles = (JArray)view["aiProfiles"];
            for (int i = 0; i <= profiles.Count; i++)
            {
                string profile = i == 0 ? "" : (string)profiles[i - 1];
                float left = .06f + (i % 3) * .299f;
                float bottom = .35f - (i / 3) * .13f;
                AtButton(panel, left, bottom, left + .28f, bottom + .10f,
                    i == 0 ? "Forge setting" : profile,
                    () => Send("aiProfile", new JObject { ["slot"] = slot, ["profile"] = profile }, reply =>
                    {
                        view = reply;
                        aiProfileSlot = 0;
                    }), selected == profile);
            }
        }

        private void Confirm(string label, string message, Action action)
        {
            if (confirming) return;
            confirming = true;
            int generation = pageGeneration;
            SystemMessageManager.Instance.ShowMessage("Commander", message, new System.Collections.Generic.List<SystemMessageManager.SystemMessageButtonData>
            {
                new SystemMessageManager.SystemMessageButtonData { Text = "Cancel", IsCancel = true, Callback = () =>
                {
                    if (generation == pageGeneration) confirming = false;
                } },
                new SystemMessageManager.SystemMessageButtonData { Text = label, IsConfirm = true, Callback = () =>
                {
                    if (generation != pageGeneration) return;
                    confirming = false;
                    if (opened) action();
                } }
            });
        }

        public void OnBack(ActionContext context)
        {
            if (!opened || context.Used) return;
            context.Used = true;
            Back();
        }

        private void Back()
        {
            if (busy) { closeAfterRequest = true; return; }
            if (confirming) return;
            if (editingDeck || editingSpeed || aiProfileSlot != 0 || friendSeat != 0)
            {
                editingDeck = editingSpeed = false;
                aiProfileSlot = 0;
                friendSeat = 0;
                importText = null;
                Render();
            }
            else if (view?["mode"] == null)
            {
                Hide();
            }
            else
                Confirm("Close lobby", "Release your seat? Closing a hosted room also releases its guests.",
                    () => Send("leave", success: reply => { view = reply; Hide(); GetComponent<PlayBladeV3>().Hide(true); }));
        }

        private void ChooseDeck(int slot)
        {
            deckSlot = slot;
            editingDeck = true;
            listSaved = false;
            importText = null;
            DeckSource("saved");
        }

        private void DeckSource(string source)
        {
            deckSource = source;
            selectedDeckView = null;
            selectedDeck = null;
            choices = null;
            if (source is "saved" or "presets")
                Send("decks", new JObject { ["source"] = source }, reply => choices = (JArray)reply["decks"]);
            Render();
        }

        private static readonly Rect DeckPickerArea = Rect.MinMaxRect(.045f, .27f, .955f, .67f);

        private void DrawDecks()
        {
            var sources = new[] { ("saved", "Saved Commander decks"), ("presets", "Forge presets"),
                ("arena", "Import Arena text"), ("import", "Import Forge .dck") };
            for (int i = 0; i < sources.Length; i++)
            {
                var (source, title) = sources[i];
                float left = .04f + i * .232f;
                var region = Region(panel, left, .71f, left + .224f, .81f);
                Button(region, title, title, () => DeckSource(source), deckSource == source ? Accent : ButtonFace);
            }
            bool ai = deckSlot > 1 && (string)view["mode"] is "solo" or "host";
            if (ai)
                AtButton(panel, .04f, .16f, .33f, .25f, "Random Commander Deck",
                    () => SubmitDeck(new JObject { ["random"] = true }));
            if (deckSource is "import" or "arena")
            {
                bool arena = deckSource == "arena";
                var input = Input(Region(panel, .045f, .28f, .955f, .67f),
                    arena ? "Paste an Arena export with Commander and Deck sections" : "Paste the contents of a Forge .dck file", true, 65536);
                input.text = importText ?? "";
                input.onValueChanged.AddListener(value => importText = value);
                AtButton(panel, .70f, .16f, .955f, .25f, "Validate and select", () =>
                    SubmitDeck(new JObject { ["text"] = input.text, ["format"] = arena ? "arena" : "forge" }), true);
                return;
            }
            if (deckSource == "saved")
                AtButton(panel, .54f, .16f, .70f, .25f, "Refresh", () => DeckSource("saved"));
            if (choices == null || choices.Count == 0)
            {
                Label(Region(panel, .045f, .27f, .955f, .65f),
                    choices == null ? "Loading decks…" : deckSource == "saved"
                        ? "No decks with commanders in this Forge profile. Save a deck in Decks or paste a Commander export here."
                        : "No installed Forge presets are compatible with this client.",
                    21, TextAnchor.MiddleLeft, Muted);
                return;
            }
            var box = Region(panel, DeckPickerArea.xMin, DeckPickerArea.yMin, DeckPickerArea.xMax, DeckPickerArea.yMax);
            Paint(box, new Color32(36, 44, 56, 255));
            var use = AtButton(panel, .73f, .16f, .955f, .25f, "Select this deck", () =>
                SubmitDeck(new JObject { ["id"] = selectedDeck }), true);
            use.interactable = selectedDeck != null;
            if (deckSource == "saved")
            {
                AtButton(panel, .36f, .16f, .52f, .25f, listSaved ? "Deck tiles" : "List view", () =>
                {
                    listSaved = !listSaved;
                    Render();
                });
                if (!listSaved)
                {
                    StartCoroutine(PopulateSavedTiles(box, use));
                    return;
                }
            }
            box.gameObject.AddComponent<RectMask2D>();
            var scroll = box.gameObject.AddComponent<ScrollRect>();
            var list = MakeRect(box, "Commander deck options");
            list.anchorMin = new Vector2(0, 1);
            list.anchorMax = Vector2.one;
            list.pivot = new Vector2(.5f, 1);
            list.sizeDelta = new Vector2(0, choices.Count * 39);
            scroll.viewport = box;
            scroll.content = list;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 35;
            Button picked = null;
            int index = 0;
            foreach (JObject choice in choices)
            {
                string id = (string)choice["id"];
                index++;
                float count = choices.Count;
                var row = Region(list, .015f, 1 - index / count, .985f, 1 - (index - .93f) / count);
                Button button = null;
                button = Button(row, (string)choice["label"], "Commander deck " + id, () =>
                {
                    if (picked != null) ((Image)picked.targetGraphic).color = ButtonFace;
                    picked = button;
                    ((Image)button.targetGraphic).color = Accent;
                    selectedDeck = id;
                    use.interactable = true;
                }, id == selectedDeck ? Accent : ButtonFace);
                if (id == selectedDeck) picked = button;
            }
        }

        private IEnumerator PopulateSavedTiles(RectTransform parent, PageButton confirm)
        {
            var all = WrapperController.Instance?.DecksManager?.GetAllDecks();
            if (all != null)
                while (parent && parent.gameObject.activeInHierarchy && !all.IsDone) yield return null;
            if (!parent || !parent.gameObject.activeInHierarchy) yield break;
            try
            {
                if (all?.Successful == true)
                {
                    var ids = new System.Collections.Generic.HashSet<string>(
                        choices.Select(choice => (string)choice["id"]), StringComparer.OrdinalIgnoreCase);
                    var decks = all.Result.Where(deck => ids.Contains(deck.Id.ToString())).ToList();
                    var cards = Pantry.Get<DeckViewBuilder>().CreateDeckViewInfos(decks);
                    if (cards.Count == ids.Count)
                    {
                        var assets = Pantry.Get<AssetLookupManager>().AssetLookupSystem;
                        assets.Blackboard.Clear();
                        var payload = assets.TreeLoader.LoadTree<DeckViewSelectorPrefab>().GetPayload(assets.Blackboard);
                        var picker = AssetLoader.Instantiate(payload.Prefab, parent);
                        var rect = picker.GetComponent<RectTransform>();
                        rect.localRotation = Quaternion.identity;
                        CommanderDeckPickerBacking.SizePicker(parent, rect);
                        picker.Initialize(info =>
                        {
                            selectedDeckView = info;
                            selectedDeck = info == null ? null : new Client_Deck(info.deck.Summary, info.deck.Contents).Id.ToString();
                            confirm.interactable = selectedDeck != null;
                        }, _ => { }, simpleSelect: true);
                        picker.SetDecks(cards, allowUnownedCards: false);
                        picker.SetFormat(null, allowUnownedCards: false);
                        foreach (var folder in picker.GetComponentsInChildren<DeckFolderView>(true))
                        {
                            // Keep the normal Decks page's saved fold state.
                            var toggle = folder.GetComponentInChildren<Toggle>(true);
                            if (toggle != null) toggle.SetIsOnWithoutNotify(true);
                            folder.SetFolderOpenState(true);
                        }
                        foreach (var grid in picker.GetComponentsInChildren<GridLayoutGroup>(true))
                        {
                            grid.childAlignment = TextAnchor.UpperLeft;
                            grid.padding.top = 6;
                        }
                        foreach (var canvas in picker.GetComponentsInChildren<Canvas>(true)) canvas.overrideSorting = false;
                        parent.gameObject.AddComponent<RectMask2D>();
                        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
                        Canvas.ForceUpdateCanvases();
                        var scroll = picker.GetComponentInChildren<ScrollRect>();
                        if (scroll != null) scroll.verticalNormalizedPosition = 1f;
                        if (seatDecks.TryGetValue(deckSlot, out var prior)) picker.SelectDeck(prior.deckId.ToString());
                        parent.gameObject.AddComponent<CommanderDeckPickerBacking>().Bind(panel, parent, picker);
                        yield break;
                    }
                }
            }
            catch (Exception failure) { Log.Info("Commander deck tiles unavailable: " + failure.GetType().Name); }
            listSaved = true;
            Render();
        }

        private void SubmitDeck(JObject payload)
        {
            payload["slot"] = deckSlot;
            Send("deck", payload, reply =>
            {
                if (selectedDeckView != null && payload["id"] != null) seatDecks[deckSlot] = selectedDeckView;
                else
                {
                    seatDecks.Remove(deckSlot);
                    if (seatArt.TryGetValue(deckSlot, out var tracker)) tracker.Cleanup();
                }
                view = reply;
                editingDeck = false;
                importText = null;
            });
        }

        private void Enter(JObject reply)
        {
            try
            {
                expiry = (long)reply["expiry"];
                warned = false;
                LocalMatch.SetCommanderHost((bool)reply["host"]);
                var config = LocalMatch.BuildCommanderConfig((int)reply["port"], (JArray)reply["players"]);
                MatchActive = true;
                Log.Info("Commander: opening the native match from the client menu.");
                LocalStartup.EnterCommander(config);
                Hide();
            }
            catch (Exception e)
            {
                Log.Error("Commander could not enter the native match: " + e.GetType().Name);
                StartCoroutine(ExitFailedEntry());
                error = "Arena could not enter this match. Close the lobby and try again.";
            }
        }

        private void Hide()
        {
            if (!opened) return;
            panel.gameObject.SetActive(false);
            ClearPage();
            foreach (var sibling in suspended)
                if (sibling) sibling.SetActive(true);
            suspended.Clear();
            navigation?.PopFocus(this);
            navigation = null;
            EventSystem.current?.SetSelectedGameObject(null);
            opened = editingDeck = editingSpeed = confirming = closeAfterRequest = false;
            aiProfileSlot = 0;
            friendSeat = 0;
            invitationText = importText = null;
            rendered = null;
            view = null;
            ClearSeatArt();
            if (current == this) current = null;
        }

        private void ClearPage()
        {
            panel.GetComponent<Image>().enabled = true;
            foreach (Transform child in panel)
            {
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }
        }

        internal static IEnumerator Exit()
        {
            matchClosing = true;
            MatchActive = false;
            LocalMatch.ResetCommander();
            var close = Request("leave");
            while (!close.IsCompleted) yield return null;
            if (close.IsFaulted) Log.Info("Commander menu connection closed during match exit.");
        }

        internal static void EndExit() => matchClosing = false;

        private static IEnumerator ExitFailedEntry()
        {
            try { yield return Exit(); }
            finally { EndExit(); }
        }

        // This local Match Door belongs to the menu session. Stock reconnect only knows
        // about matches owned by the regular Front Door and holds a full-screen spinner.
        public static bool OwnsReconnect(Core.Shared.Code.Connection.ConnectionType type) =>
            type == Core.Shared.Code.Connection.ConnectionType.MatchDoor && (MatchActive || matchClosing);

        internal static IEnumerator Watch()
        {
            if (LocalStartup.DuelMode || string.IsNullOrEmpty(Key)) yield break;
            while (true)
            {
                yield return new WaitForSecondsRealtime(3f);
                AdvanceFriendOffers();
                if (!MatchActive || SystemMessageManager.Instance == null) continue;
                var task = Request("status");
                while (!task.IsCompleted) yield return null;
                if (!MatchActive) continue;
                if (Pantry.Get<MatchManager>()?.MatchState == Wotc.Mtgo.Gre.External.Messaging.MatchState.MatchComplete)
                    continue;
                string interruption = task.Status == TaskStatus.RanToCompletion ? (string)task.Result["interruption"] : "connection-lost";
                if (interruption != null && MatchSceneManager.Instance != null)
                {
                    // Arena's reconnect overlay owns pointer input. Leave the dead match through the
                    // normal scene exit first, then show the reason on the menu.
                    MatchSceneManager.Instance.ExitMatchScene();
                    while (MatchActive || UnityEngine.SceneManagement.SceneManager.GetSceneByName("DuelScene").isLoaded ||
                           SystemMessageManager.Instance == null)
                        yield return null;
                    SystemMessageManager.Instance.ShowMessage("Private Commander",
                        interruption == "relay-ended" ? "The relay room closed or expired."
                            : interruption == "host-ended" ? "The host ended the match." : "The match connection was lost.",
                        "OK", () => { });
                }
                else if (!warned && expiry > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expiry - 600)
                {
                    warned = true;
                    SystemMessageManager.Instance.ShowMessage("Relay room lifetime",
                        "The private room may reach its three-hour limit soon. The estimate includes lobby time.",
                        "Continue playing", () => { });
                }
            }
        }

        private static RectTransform MakeRect(Transform parent, string name)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static RectTransform Region(Transform parent, float left, float bottom, float right, float top)
        {
            var rect = MakeRect(parent, "Commander content");
            rect.anchorMin = new Vector2(left, bottom);
            rect.anchorMax = new Vector2(right, top);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static void Fill(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static Image Paint(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        private TextMeshProUGUI Label(RectTransform rect, string value, int size, TextAnchor alignment, Color color)
        {
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            var face = size >= 30 ? nativeHeading ?? nativeFont : nativeFont;
            if (face != null) text.font = face;
            text.text = value;
            text.fontSize = size * 1.45f;
            text.alignment = alignment switch
            {
                TextAnchor.MiddleCenter => TextAlignmentOptions.Center,
                TextAnchor.UpperLeft => TextAlignmentOptions.TopLeft,
                _ => TextAlignmentOptions.MidlineLeft
            };
            text.color = color;
            text.richText = false;
            text.raycastTarget = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        private Text InputLabel(RectTransform rect, string value, TextAnchor alignment, Color color)
        {
            var text = rect.gameObject.AddComponent<Text>();
            text.font = font;
            text.text = value;
            text.fontSize = 20;
            text.alignment = alignment;
            text.color = color;
            text.supportRichText = false;
            text.raycastTarget = false;
            return text;
        }

        private PageButton AtButton(Transform parent, float x0, float y0, float x1, float y1, string title, Action click, bool accent = false)
        {
            var region = Region(parent, x0, y0, x1, y1);
            if (accent && nativePlay && NativeClick != null && NativeClickDown != null && NativeRightClick != null)
            {
                region.gameObject.SetActive(false);
                var button = Instantiate(nativePlay, region, false);
                Fill((RectTransform)button.transform);
                button.gameObject.name = title;
                NativeClick.SetValue(button, new UnityEngine.Events.UnityEvent());
                NativeClickDown.SetValue(button, new UnityEngine.Events.UnityEvent());
                NativeRightClick.SetValue(button, new UnityEngine.Events.UnityEvent());
                button.OnClick.AddListener(() => click());
                button.OnClickedReturnSource = null;
                var label = button.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null)
                {
                    var localize = label.GetComponent<Wotc.Mtga.Loc.Localize>();
                    if (localize != null) localize.enabled = false;
                    label.enableAutoSizing = true;
                    label.fontSizeMin = 16;
                    label.fontSizeMax = 34;
                    label.text = title;
                }
                button.Interactable = true;
                region.gameObject.SetActive(true);
                return new PageButton(button);
            }
            return new PageButton(Button(region, title, title, click, accent ? Accent : ButtonFace));
        }

        private readonly struct PageButton
        {
            private readonly CustomButton native;
            private readonly Button fallback;
            public PageButton(CustomButton button) { native = button; fallback = null; }
            public PageButton(Button button) { native = null; fallback = button; }
            public GameObject gameObject => native ? native.gameObject : fallback.gameObject;
            public bool interactable
            {
                set { if (native) native.Interactable = value; else if (fallback) fallback.interactable = value; }
            }
        }

        private Button Button(RectTransform rect, string title, string name, Action click, Color color)
        {
            var node = MakeRect(rect, name);
            Fill(node);
            var button = node.gameObject.AddComponent<Button>();
            button.targetGraphic = Paint(node, color);
            CommanderControlSkin.Apply(button, color);
            button.onClick.AddListener(() => click());
            var text = Label(Region(node, .025f, 0, .975f, 1), title, 20, TextAnchor.MiddleCenter, Color.white);
            text.enableAutoSizing = true;
            text.fontSizeMin = 16;
            text.fontSizeMax = 29;
            return button;
        }

        private InputField Input(RectTransform rect, string hint, bool multiline, int max)
        {
            var background = Paint(rect, new Color32(41, 50, 63, 255));
            var field = rect.gameObject.AddComponent<InputField>();
            field.targetGraphic = background;
            field.characterLimit = max;
            field.lineType = multiline ? InputField.LineType.MultiLineNewline : InputField.LineType.SingleLine;
            var alignment = multiline ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft;
            field.textComponent = InputLabel(Region(rect, .02f, .08f, .98f, .92f), "", alignment, Color.white);
            field.placeholder = InputLabel(Region(rect, .02f, .08f, .98f, .92f), hint, alignment, Muted);
            return field;
        }
    }
}
