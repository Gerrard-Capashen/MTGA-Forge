using System.Runtime.CompilerServices;
using GreClient.Rules;
using MovementSystem;
using UnityEngine;
using Wotc.Mtga.DuelScene;
using Wotc.Mtgo.Gre.External.Messaging;

namespace ForgeBridge
{
    /// <summary>Fits ordinary native zone transitions to the recipient's Commander table.</summary>
    public static class CommanderTransfers
    {
        private static readonly ConditionalWeakTable<DuelScene_CDC, Transfer> Pending =
            new ConditionalWeakTable<DuelScene_CDC, Transfer>();
        private static SplineMovementData shortSpline;
        private static SplineMovementData crossTableSpline;

        private sealed class Transfer
        {
            internal ZoneType Destination;
            internal uint From, To;
            internal Vector3 Origin;
            internal bool HasOrigin;
        }

        public static MtgZone PreserveDestination(MtgZone candidate, ZoneTransferUXEvent transfer)
        {
            // The native asset rule can look up the first zone of a type. When Forge already
            // provided that type, keep its exact seat-specific zone. Intentional type changes still apply.
            var destination = transfer.ToZone;
            return CommanderTable.ShortTransfers && destination?.Owner != null && destination.Id != 0 &&
                destination.Type == candidate.Type ? destination : candidate;
        }

        public static void Capture(ZoneTransferUXEvent transfer, DuelScene_CDC card, ICardHolderProvider holders)
        {
            if (!CommanderTable.ShortTransfers || !card) return;
            Pending.Remove(card);
            var before = transfer.FromZone;
            var after = transfer.ToZone;
            bool token = transfer.NewInstance?.ObjectType == GameObjectType.Token && before.Type == ZoneType.None;
            if (transfer.IsMergeBreakup || !Routine(after.Type) || (!Routine(before.Type) && !token) ||
                (transfer.RevealEvents.Count != 0 && transfer.Reason.ToString() != "Mill")) return;

            // Public shared zones use the card's controller on the battlefield and its owner elsewhere.
            // Private zones already identify their recipient directly in the projected GRE message.
            uint from = Seat(before, transfer.OldInstance);
            uint to = Seat(after, transfer.NewInstance);
            var source = !token && before.Id != 0 ? holders.GetCardHolderByZoneId(before.Id) : null;
            var actual = card.CurrentCardHolder;
            bool useCard = actual != null && (before.Type == ZoneType.Battlefield || ReferenceEquals(source, actual));
            var anchor = source?.CardRoot;
            Pending.Add(card, new Transfer
            {
                Destination = after.Type, From = from, To = to,
                HasOrigin = useCard || anchor,
                Origin = useCard ? card.Root.position : anchor ? anchor.position : Vector3.zero
            });
        }

        private static uint Seat(MtgZone zone, MtgCardInstance card) => zone.Owner?.InstanceId ??
            (zone.Type == ZoneType.Battlefield ? card?.Controller?.InstanceId : card?.Owner?.InstanceId) ?? 0;

        private static bool Routine(ZoneType type) => type is ZoneType.Library or ZoneType.Hand or ZoneType.Battlefield
            or ZoneType.Graveyard or ZoneType.Exile or ZoneType.Command;

        public static SplineMovementData Fit(SplineMovementData native, CardHolderBase holder, CardLayoutData layout,
            bool added, IdealPoint end, ISplineMovementSystem movement)
        {
            if (!added || !CommanderTable.ShortTransfers || !Pending.TryGetValue(layout.Card, out var transfer)) return native;
            Pending.Remove(layout.Card);
            // Opening hand browsers and native presentation holders keep their own transitions.
            if (holder.CardHolderType != transfer.Destination.ToCardHolderType() &&
                !(transfer.Destination == ZoneType.Command && holder.CardHolderType == CardHolderType.Hand)) return native;

            bool crossesTable = transfer.From != 0 && transfer.To != 0 && transfer.From != transfer.To;
            var root = layout.Card.Root;
            var offset = transfer.HasOrigin ? transfer.Origin - end.Position : Vector3.up;
            if (!crossesTable)
            {
                offset = Vector3.ClampMagnitude(offset, 5f);
                if (offset.sqrMagnitude < 1f) offset = Vector3.up * 1.25f;
                if (CommanderTable.TryGetTransferBounds(transfer.To, out var mat) && mat.Contains(new Vector2(end.Position.x, end.Position.z)))
                {
                    var start = end.Position + offset;
                    start.x = Mathf.Clamp(start.x, Mathf.Min(end.Position.x, mat.xMin + 1f), Mathf.Max(end.Position.x, mat.xMax - 1f));
                    start.z = Mathf.Clamp(start.z, Mathf.Min(end.Position.z, mat.yMin + 1f), Mathf.Max(end.Position.z, mat.yMax - 1f));
                    offset = start - end.Position;
                    if (offset.sqrMagnitude < .5f) offset = Vector3.up * 1.25f;
                }
            }

            // Let Arena advance the tween, apply visibility and execute the original completion callbacks.
            movement.RemovePermanentGoal(root);
            root.SetPositionAndRotation(end.Position + offset, end.Rotation);
            root.localScale = end.Scale;
            if (crossesTable) return crossTableSpline ? crossTableSpline : crossTableSpline = CreateSpline(3.1f);
            return shortSpline ? shortSpline : shortSpline = CreateSpline(4.6f);
        }

        private static SplineMovementData CreateSpline(float speed)
        {
            var spline = ScriptableObject.CreateInstance<SplineMovementData>();
            spline.hideFlags = HideFlags.HideAndDontSave;
            spline.Speed = speed;
            spline.Easing = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            spline.Spline = new SplineData
            {
                Nodes = SplineData.Straight.Nodes,
                PositionStyle = SplineData.NodeType.Ignored,
                RotationStyle = SplineData.NodeType.Ignored
            };
            return spline;
        }
    }
}
