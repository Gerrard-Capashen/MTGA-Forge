using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Core.Shared.Code;
using MTGA.Social;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;
using Wizards.Mtga;
using Wizards.Mtga.PlayBlade;

namespace ForgeBridge
{
    public sealed partial class CommanderMenu
    {
        private int friendSeat;
        private static JArray friendOffers;
        private static readonly Dictionary<string, long> prompted = new Dictionary<string, long>();
        private static bool openingFriendLobby;
        private static string attemptedGrant;

        internal static void UpdateFriendOffers(JArray offers) => friendOffers = offers;

        private static ISocialManager Social => Pantry.Get<ISocialManager>();

        private static SocialEntity FindFriend(string account) => string.IsNullOrEmpty(account)
            ? null : Social?.Friends.FirstOrDefault(friend => friend.PlayerId == account);

        private JObject InvitationFor(int slot) => (view?["invitations"] as JArray)?.OfType<JObject>()
            .FirstOrDefault(invitation => (int)invitation["slot"] == slot);

        private static bool Reserved(JObject invitation) => (bool?)invitation?["reserved"] == true;

        private static string InvitationStatus(JObject invitation)
        {
            return (string)invitation["state"] switch
            {
                "Pending" => "Invite pending",
                "Delivered" => "Awaiting response",
                "Accepted" => "Accepted · not connected",
                "Granted" => "Seat sent · not connected",
                "Joining" => "Joining · not connected",
                "Disconnected" => "Guest left",
                "Incompatible" => "Build mismatch",
                var stage => stage
            };
        }

        private static string FriendRosterState() => Social?.Friends == null ? "" :
            string.Join("|", Social.Friends.Select(friend => friend.PlayerId + friend.FullName + friend.Status));

        private void DrawFriendSelection()
        {
            int slot = friendSeat;
            var invitation = InvitationFor(slot);
            Label(Region(panel, .045f, .71f, .95f, .82f), $"Invite a friend · seat {slot}", 30, TextAnchor.MiddleLeft, Color.white);
            if (Reserved(invitation))
            {
                string account = (string)invitation["account"];
                var friend = FindFriend(account);
                string name = friend?.FullName ?? "Friend";
                Label(Region(panel, .055f, .50f, .94f, .69f), name + "\n" + InvitationStatus(invitation) +
                    (friend?.IsOnline == false ? " · offline" : ""), 24, TextAnchor.MiddleLeft, Muted);
                if ((string)invitation["state"] is "Pending" or "Delivered")
                    AtButton(panel, .055f, .26f, .27f, .37f, "Resend invitation",
                        () => RequestFriendOffer(slot, account)).interactable = friend?.IsOnline == true;
                AtButton(panel, .30f, .26f, .53f, .37f, "Cancel invitation",
                    () => Send("friendCancel", new JObject { ["slot"] = slot }));
                return;
            }

            var online = Social?.Friends.Where(friend => friend.IsOnline).OrderBy(friend => friend.FullName).ToList();
            if (online == null || online.Count == 0)
            {
                Label(Region(panel, .055f, .30f, .94f, .65f), "No friends are online. You can still share a manual invitation code.",
                    22, TextAnchor.MiddleLeft, Muted);
                return;
            }

            var box = Region(panel, .045f, .16f, .95f, .69f);
            Paint(box, new Color32(30, 37, 47, 255));
            box.gameObject.AddComponent<RectMask2D>();
            var scroll = box.gameObject.AddComponent<ScrollRect>();
            const float height = 76;
            var content = MakeRect(box, "Friends to invite");
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            content.sizeDelta = new Vector2(0, online.Count * height);
            content.anchoredPosition = Vector2.zero;
            scroll.viewport = box;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 60;
            for (int index = 0; index < online.Count; index++)
            {
                var friend = online[index];
                float top = 1f - index / (float)online.Count;
                var row = Region(content, .025f, top - .92f / online.Count, .975f, top);
                var portrait = Paint(Region(row, .01f, .10f, .07f, .90f), Color.white);
                portrait.sprite = CosmeticIcons.Acquire("/ServerRewards/ForgeAvatar_Avatar_Basic_Adventurer") as Sprite;
                portrait.preserveAspect = true;
                portrait.raycastTarget = false;
                portrait.enabled = portrait.sprite != null;
                Label(Region(row, .09f, 0, .58f, 1), friend.FullName, 21, TextAnchor.MiddleLeft, Color.white);
                Label(Region(row, .60f, 0, .76f, 1), friend.Status.ToString(), 17, TextAnchor.MiddleLeft, Muted);
                bool seated = (view?["invitations"] as JArray)?.OfType<JObject>().Any(item =>
                    (int)item["slot"] != slot && (string)item["account"] == friend.PlayerId && Reserved(item)) == true;
                AtButton(row, .78f, .06f, .99f, .94f, seated ? "Already invited" : "Invite",
                    () => RequestFriendOffer(slot, friend.PlayerId)).interactable = !seated;
            }
        }

        private void RequestFriendOffer(int slot, string account)
        {
            Send("friendOffer", new JObject { ["slot"] = slot, ["account"] = account });
        }

        private static bool CanReceiveFriendOffer(bool checkPopup = true)
        {
            var scene = SceneLoader.GetSceneLoader();
            if (!Available || MatchActive || matchClosing || scene?.CurrentNavContent is not HomePageContentController home
                || !home.isActiveAndEnabled || home.HasChallengeScreenOpen() || checkPopup && !scene.GetIsHomeScreenReady()) return false;
            if (UnityEngine.SceneManagement.SceneManager.GetSceneByName("DuelScene").isLoaded
                || UnityEngine.SceneManagement.SceneManager.GetSceneByName("PreGameScene").isLoaded
                || UnityEngine.SceneManagement.SceneManager.GetSceneByName("MatchEndScene").isLoaded) return false;
            return !current || current.opened && !current.busy && current.view?["mode"] == null;
        }

        private static void AdvanceFriendOffers()
        {
            if (friendOffers == null || friendOffers.Count == 0 || openingFriendLobby
                || SystemMessageManager.Instance == null || SystemMessageManager.Instance.ShowingMessage
                || !CanReceiveFriendOffer()) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (string id in prompted.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray()) prompted.Remove(id);
            var live = friendOffers.OfType<JObject>().Where(item => (long)item["expires"] > now).ToArray();
            var grant = live.FirstOrDefault(item => (string)item["state"] == "Granted" && (string)item["id"] != attemptedGrant);
            if (grant != null)
            {
                openingFriendLobby = true;
                Pantry.Get<GlobalCoroutineExecutor>().StartCoroutine(OpenFriendLobby((string)grant["id"]));
                return;
            }
            var offer = live.FirstOrDefault(item => (string)item["state"] == "Pending" &&
                !prompted.ContainsKey((string)item["id"]) && FindFriend((string)item["account"]) != null);
            if (offer == null) return;
            string offerId = (string)offer["id"];
            var sender = FindFriend((string)offer["account"]);
            prompted[offerId] = (long)offer["expires"];
            string name = sender.FullName.Replace("<", "‹").Replace(">", "›");
            SystemMessageManager.Instance.ShowMessage("Commander invitation",
                name + " invited you to a private Commander game. After you accept, the host starts gathering.",
                new List<SystemMessageManager.SystemMessageButtonData>
                {
                    new SystemMessageManager.SystemMessageButtonData { Text = "Decline", IsCancel = true,
                        Callback = () => AnswerOffer("friendDecline", offerId) },
                    new SystemMessageManager.SystemMessageButtonData { Text = "Accept", IsConfirm = true,
                        Callback = () => AnswerOffer("friendAccept", offerId) }
                });
        }

        private static void AnswerOffer(string action, string id)
        {
            if (action == "friendAccept" && !CanReceiveFriendOffer(checkPopup: false))
            {
                prompted.Remove(id);
                return;
            }
            Pantry.Get<GlobalCoroutineExecutor>().StartCoroutine(ReplyToOffer(action, id));
        }

        private static IEnumerator ReplyToOffer(string action, string id)
        {
            var request = Request(action, new JObject { ["id"] = id });
            while (!request.IsCompleted) yield return null;
            string error = request.Status == System.Threading.Tasks.TaskStatus.RanToCompletion
                ? (string)request.Result["error"] : "Commander is unavailable.";
            if (error != null)
            {
                prompted.Remove(id);
                SystemMessageManager.ShowSystemMessage("Commander invitation", error);
            }
        }

        private static IEnumerator OpenFriendLobby(string id)
        {
            try
            {
                if (!CanReceiveFriendOffer()) yield break;
                var home = (HomePageContentController)SceneLoader.GetSceneLoader().CurrentNavContent;
                var play = home.GetComponentInChildren<PlayBladeV3>(true);
                if (!play) yield break;
                if (!play.gameObject.activeInHierarchy) play.Show();
                float deadline = Time.unscaledTime + 8;
                while (play && !play.gameObject.activeInHierarchy && Time.unscaledTime < deadline) yield return null;
                if (!play || !play.gameObject.activeInHierarchy || !CanReceiveFriendOffer()) yield break;
                var blade = play.GetComponentInChildren<FindMatchBladeView>(true);
                if (!blade) yield break;
                var menu = PageFor(play);
                if (!menu.opened)
                {
                    menu.nativeDeck = Guid.Empty;
                    menu.Open(blade);
                }
                while (menu && menu.opened && menu.busy && Time.unscaledTime < deadline) yield return null;
                if (!menu || !menu.opened || menu.busy || menu.view?["mode"] != null ||
                    !(friendOffers?.OfType<JObject>().Any(item => (string)item["id"] == id &&
                        (string)item["state"] == "Granted" && (long)item["expires"] > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) ?? false)) yield break;
                attemptedGrant = id;
                menu.Send("friendJoin", new JObject { ["id"] = id });
            }
            finally { openingFriendLobby = false; }
        }
    }
}
