using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wizards.Mtga.Decks;

namespace ForgeBridge
{
    /// <summary>Keeps the Commander page opaque beneath the native camera-rendered deck boxes.</summary>
    internal sealed class CommanderDeckPickerBacking : MonoBehaviour
    {
        private Camera menuCamera;
        private RectTransform surface;
        private RectTransform source;
        private RectTransform pageBacking;
        private RectTransform pickerBacking;
        private readonly RectTransform[] viewportBorders = new RectTransform[4];
        private RectTransform pickerLayout;
        private RectTransform extent;
        private RectTransform nativeContent;
        private ScrollRect scroll;
        private DeckView[] tiles;
        private TextMeshProUGUI[][] tileLabels;
        private Renderer[][] tileMeshes;
        private readonly RendererSuppression hiddenDeckMeshes = new RendererSuppression();
        private Renderer[] boxes;
        private readonly Vector3[] corners = new Vector3[4];
        private Vector2 viewport;
        private Vector2 pageSize;
        private Vector2 pickerSize;
        private float contentHeight = -1f;
        private Rect meshViewport;
        private Vector2 scrollPosition = new Vector2(float.NaN, float.NaN);

        internal void Bind(RectTransform page, RectTransform picker, Component selector)
        {
            var canvas = page.GetComponentInParent<Canvas>()?.rootCanvas;
            if (!canvas || canvas.renderMode != RenderMode.ScreenSpaceCamera || !canvas.worldCamera)
                throw new InvalidOperationException("Native deck boxes require the Play menu camera.");
            menuCamera = canvas.worldCamera;
            boxes = selector.GetComponentsInChildren<MeshRenderer>(true);
            if (boxes.Length == 0) throw new InvalidOperationException("The native picker has no deck meshes.");
            surface = page;
            source = picker;
            pickerLayout = (RectTransform)selector.transform;
            scroll = selector.GetComponentInChildren<ScrollRect>(true);
            if (!scroll || !scroll.content) throw new InvalidOperationException("The native picker has no scroll content.");
            nativeContent = scroll.content;
            extent = (RectTransform)new GameObject("Commander deck scroll extent", typeof(RectTransform)).transform;
            extent.SetParent(nativeContent.parent, false);
            PinToTop(extent);
            nativeContent.SetParent(extent, false);
            PinToTop(nativeContent);
            nativeContent.anchoredPosition = new Vector2(0f, -12f);
            scroll.content = extent;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.horizontal = false;
            tiles = selector.GetComponentsInChildren<DeckView>(true);
            tileMeshes = tiles.Select(tile => tile.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
            tileLabels = tiles.Select(tile => tile.GetComponentsInChildren<TextMeshProUGUI>(true)).ToArray();
            pageBacking = MakeBacking(page);
            pickerBacking = MakeBacking(picker);
            for (int i = 0; i < viewportBorders.Length; i++)
                viewportBorders[i] = MakeBacking(page);
            Fit();
            page.GetComponent<Image>().enabled = false;
            picker.GetComponent<Image>().enabled = false;
        }

        private static RectTransform MakeBacking(RectTransform parent)
        {
            var obj = new GameObject("Commander deck picker backing", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent, false);
            rect.SetAsFirstSibling();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            var image = obj.GetComponent<Image>();
            image.color = parent.GetComponent<Image>().color;
            image.raycastTarget = false;
            return rect;
        }

        private void LateUpdate()
        {
            if (!surface) return;
            if (viewport != menuCamera.pixelRect.size || pageSize != surface.rect.size || pickerSize != source.rect.size)
                Fit();
            if (Mathf.Abs(contentHeight - nativeContent.rect.height) > .5f) UpdateExtent();
            if (scrollPosition != extent.anchoredPosition)
            {
                scrollPosition = extent.anchoredPosition;
                ClipDeckMeshes();
            }
        }

        internal static void SizePicker(RectTransform region, RectTransform layout)
        {
            const float scale = .72f;
            layout.anchorMin = layout.anchorMax = layout.pivot = new Vector2(0f, 1f);
            layout.sizeDelta = region.rect.size / scale;
            layout.anchoredPosition3D = Vector3.zero;
            layout.localScale = new Vector3(scale, scale, 1f);
        }

        private static void PinToTop(RectTransform rect)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(.5f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(0f, rect.sizeDelta.y);
        }

        private void UpdateExtent()
        {
            contentHeight = nativeContent.rect.height;
            float bottom = 0f;
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = tiles[i];
                if (!tile || !tile.gameObject.activeInHierarchy) continue;
                ((RectTransform)tile.transform).GetWorldCorners(corners);
                for (int corner = 0; corner < corners.Length; corner++)
                    bottom = Mathf.Min(bottom, nativeContent.InverseTransformPoint(corners[corner]).y);
                foreach (var label in tileLabels[i])
                {
                    if (!label || !label.isActiveAndEnabled || string.IsNullOrEmpty(label.text)) continue;
                    var bounds = label.textBounds;
                    var baseline = label.rectTransform.TransformPoint(new Vector3(bounds.center.x, bounds.min.y, 0f));
                    bottom = Mathf.Min(bottom, nativeContent.InverseTransformPoint(baseline).y);
                }
            }
            float height = -bottom + 30f;
            if (Mathf.Abs(extent.rect.height - height) > .5f) extent.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            scrollPosition = new Vector2(float.NaN, float.NaN);
        }

        private void FitViewport()
        {
            var box = ScreenRect(source);
            float inset = Mathf.Max(3f, box.height * .025f);
            var view = scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform;
            var scrollbar = scroll.verticalScrollbar ? (RectTransform)scroll.verticalScrollbar.transform : null;
            float scrollbarSpace = scrollbar ? inset * 3f : inset;
            meshViewport = Rect.MinMaxRect(box.xMin + inset, box.yMin + inset,
                box.xMax - scrollbarSpace, box.yMax - inset);
            FitScreenRect(view, meshViewport);
            if (scrollbar) FitScreenRect(scrollbar, Rect.MinMaxRect(box.xMax - inset * 2.5f, box.yMin + inset,
                box.xMax - inset, box.yMax - inset));
            // RectMask2D clips the UI graphics. The opaque page margins cover native 3D deck
            // meshes at the same edges while allowing a partially scrolled row to remain visible.
            var page = ScreenRect(surface);
            FitScreenRect(viewportBorders[0], Rect.MinMaxRect(page.xMin, meshViewport.yMax, page.xMax, page.yMax));
            FitScreenRect(viewportBorders[1], Rect.MinMaxRect(page.xMin, page.yMin, page.xMax, meshViewport.yMin));
            FitScreenRect(viewportBorders[2], Rect.MinMaxRect(page.xMin, meshViewport.yMin, meshViewport.xMin, meshViewport.yMax));
            FitScreenRect(viewportBorders[3], Rect.MinMaxRect(meshViewport.xMax, meshViewport.yMin, page.xMax, meshViewport.yMax));
        }

        private void FitScreenRect(RectTransform rect, Rect pixels)
        {
            if (rect.parent is not RectTransform parent ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, pixels.min, menuCamera, out var min) ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, pixels.max, menuCamera, out var max)) return;
            rect.anchorMin = rect.anchorMax = parent.pivot;
            rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = Vector2.Scale(max - min, new Vector2(1f / rect.localScale.x, 1f / rect.localScale.y));
            rect.anchoredPosition = (min + max) * .5f;
        }

        private Rect ScreenRect(RectTransform reference)
        {
            reference.GetWorldCorners(corners);
            var min = menuCamera.WorldToScreenPoint(corners[0]);
            var max = menuCamera.WorldToScreenPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private void ClipDeckMeshes()
        {
            for (int tile = 0; tile < tiles.Length; tile++)
            {
                if (!tiles[tile] || !tiles[tile].gameObject.activeInHierarchy) continue;
                Bounds bounds = default;
                bool hasBounds = false;
                foreach (var mesh in tileMeshes[tile])
                {
                    if (!mesh || !mesh.gameObject.activeInHierarchy) continue;
                    if (hasBounds) bounds.Encapsulate(mesh.bounds);
                    else bounds = mesh.bounds;
                    hasBounds = true;
                }
                if (!hasBounds) continue;
                Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                for (int i = 0; i < 8; i++)
                {
                    var point = menuCamera.WorldToScreenPoint(CommanderTable.BoundsCorner(bounds, i));
                    min = Vector2.Min(min, point);
                    max = Vector2.Max(max, point);
                }
                bool visible = meshViewport.Overlaps(Rect.MinMaxRect(min.x, min.y, max.x, max.y));
                foreach (var mesh in tileMeshes[tile])
                {
                    if (!mesh || !mesh.transform.IsChildOf(tiles[tile].transform) || visible)
                        hiddenDeckMeshes.Restore(mesh);
                    else
                        hiddenDeckMeshes.Hide(mesh);
                }
            }
        }

        private void Fit()
        {
            viewport = menuCamera.pixelRect.size;
            pageSize = surface.rect.size;
            pickerSize = source.rect.size;
            SizePicker(source, pickerLayout);
            FitViewport();
            LayoutRebuilder.ForceRebuildLayoutImmediate(pickerLayout);
            UpdateExtent();
            var forward = menuCamera.transform.forward;
            float depth = menuCamera.WorldToScreenPoint(surface.position).z;
            foreach (var box in boxes)
            {
                if (!box) continue;
                var bounds = box.bounds;
                var extents = bounds.extents;
                float radius = Mathf.Abs(forward.x) * extents.x + Mathf.Abs(forward.y) * extents.y +
                    Mathf.Abs(forward.z) * extents.z;
                depth = Mathf.Max(depth, menuCamera.WorldToScreenPoint(bounds.center).z + radius);
            }
            // The backing sits behind the native box meshes, within the same Play-menu camera.
            float margin = Mathf.Max(.002f, depth * .001f);
            Position(pageBacking, surface, depth + margin * 2f);
            Position(pickerBacking, source, depth + margin);
        }

        private void Position(RectTransform backing, RectTransform reference, float depth)
        {
            var frameCenter = menuCamera.WorldToScreenPoint(reference.TransformPoint(reference.rect.center));
            float scale = menuCamera.orthographic ? 1f : depth / frameCenter.z;
            backing.sizeDelta = reference.rect.size;
            backing.localScale = new Vector3(scale, scale, 1f);
            frameCenter.z = depth;
            backing.position = menuCamera.ScreenToWorldPoint(frameCenter);
        }

        private void OnDisable()
        {
            hiddenDeckMeshes.Release();
            scrollPosition = new Vector2(float.NaN, float.NaN);
        }

        private void OnDestroy()
        {
            if (pageBacking) Destroy(pageBacking.gameObject);
            foreach (var border in viewportBorders)
                if (border) Destroy(border.gameObject);
        }
    }
}
