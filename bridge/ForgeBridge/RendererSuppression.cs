using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GreClient.CardData;
using UnityEngine;
using Wotc.Mtgo.Gre.External.Messaging;

namespace ForgeBridge
{
    /// <summary>Tracks only the renderer flags set by a ForgeBridge presentation surface.</summary>
    public sealed class RendererSuppression
    {
        private static readonly ConditionalWeakTable<Renderer, RendererSuppression> Owners =
            new ConditionalWeakTable<Renderer, RendererSuppression>();
        private static int suppressedCount;
        private readonly HashSet<Renderer> hidden = new HashSet<Renderer>();

        internal void Hide(Renderer renderer)
        {
            if (!renderer || renderer.forceRenderingOff || renderer.GetComponentInParent<DuelScene_CDC>(true)) return;
            if (Owners.TryGetValue(renderer, out var prior)) prior.Restore(renderer);
            hidden.Add(renderer);
            Owners.Add(renderer, this);
            suppressedCount++;
            renderer.forceRenderingOff = true;
        }

        internal void Restore(Renderer renderer)
        {
            if (!hidden.Remove(renderer)) return;
            Owners.Remove(renderer);
            suppressedCount--;
            if (renderer) renderer.forceRenderingOff = false;
        }

        internal void Release()
        {
            foreach (var renderer in hidden)
            {
                Owners.Remove(renderer);
                if (renderer) renderer.forceRenderingOff = false;
            }
            suppressedCount -= hidden.Count;
            hidden.Clear();
        }

        public static void RestoreLocalHand(BASE_CDC view, ICardDataAdapter model)
        {
            if (suppressedCount == 0 || !CommanderTable.HasMultiplayerRoster ||
                view is not DuelScene_CDC card || model == null || model.IsDisplayedFaceDown ||
                model.ZoneType != ZoneType.Hand || model.Instance?.Owner?.InstanceId != 1) return;

            // A pooled mesh can outlive the surface that hid it. Release only flags we own,
            // and only after Arena has bound the viewer's face-up hand model.
            foreach (var renderer in card.GetComponentsInChildren<Renderer>(true))
                if (Owners.TryGetValue(renderer, out var owner)) owner.Restore(renderer);
        }
    }
}
