using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Wotc.Mtga;

namespace ForgeBridge
{
    /// <summary>Non-interactive neoprene surfaces on the native battlefield plane.</summary>
    internal sealed class CommanderPlaymats
    {
        private static readonly Color32[] Palette =
        {
            new Color32(0x35, 0x4F, 0x41, 255),
            new Color32(0x30, 0x46, 0x5D, 255),
            new Color32(0x54, 0x3D, 0x40, 255),
            new Color32(0x4D, 0x42, 0x58, 255)
        };
        private const float Aspect = 24f / 13.5f;
        private const float Radius = 1.45f;
        private const float Margin = 0.85f;
        private const float RowGutter = 2.3f;
        private const float FabricTone = 0.84f;
        private const float StitchInset = 0.43f;
        private const int TextureWidth = 1024;
        private const int TextureHeight = 512;
        private static readonly float[] ThreadProfile = { -0.65f, -0.2f, 0.55f, 1f, 0.25f, -0.55f };
        private static readonly int Tint = Shader.PropertyToID("_Color");

        private readonly GameManager game;
        private readonly int count;
        private readonly Dictionary<uint, Mat> mats = new Dictionary<uint, Mat>();
        private Material material;
        private Texture2D surface;
        private bool initialized;
        private Rect[] rectangles;
        private float[] heights;

        private sealed class Mat
        {
            internal MeshRenderer Renderer;
            internal Mesh Mesh;
            internal bool Eliminated;
        }

        internal CommanderPlaymats(GameManager game, int count)
        {
            this.game = game;
            this.count = count;
        }

        internal void TryCreate(bool render)
        {
            if (initialized || game.CardHolderManager?.GetCardHolder(GREPlayerNum.Invalid, CardHolderType.Battlefield)
                is not BattlefieldCardHolder holder || holder.Layout is not BattlefieldCardHolder.BattlefieldLayout layout)
                return;

            var bounds = new Rect[count];
            var height = new float[count];
            for (int index = 0; index < count; index++)
            {
                uint seat = (uint)index + 1;
                if (render && CommanderTable.LogicalSeat(seat) == 0)
                {
                    initialized = true;
                    return;
                }
                bool found = false;
                foreach (var byOwner in layout.RegionsByCardTypeAndOwnerId.Values)
                {
                    if (!byOwner.TryGetValue(seat, out var region) || region.LayoutVariant == null || !region.RegionLocator)
                        return;
                    var rect = region.LayoutVariant.Bounds;
                    if (!found)
                    {
                        bounds[index] = rect;
                        height[index] = region.RegionLocator.position.y;
                        found = true;
                    }
                    else
                    {
                        var previous = bounds[index];
                        bounds[index] = Rect.MinMaxRect(Mathf.Min(previous.xMin, rect.xMin), Mathf.Min(previous.yMin, rect.yMin),
                            Mathf.Max(previous.xMax, rect.xMax), Mathf.Max(previous.yMax, rect.yMax));
                        height[index] = Mathf.Min(height[index], region.RegionLocator.position.y);
                    }
                }
                if (!found || bounds[index].width < 2f || bounds[index].height < 2f) return;
            }

            initialized = true;
            // Seat 4's contents are shifted inside the playmat. Keep the near row's table geometry fixed.
            if (count == 4) bounds[3].center = new Vector2(bounds[3].center.x, bounds[0].center.y);
            rectangles = FitPlaymats(bounds);
            heights = height;
            if (!render || rectangles[0].height <= 2f * Radius) return;
            var shader = Shader.Find("Sprites/Default");
            if (!shader || !shader.isSupported)
            {
                Log.Info("Commander playmats: the unlit sprite shader is unavailable. Using the slate backdrop.");
                return;
            }
            material = new Material(shader) { name = "Commander playmat material", renderQueue = (int)RenderQueue.Background };
            // FitPlaymats gives every seat the same size, so one texture keeps the stitch pitch
            // and weave identical across the table. UVs stay fixed through focus and resizing.
            surface = BuildSurface(rectangles[0].size);
            material.mainTexture = surface;
            for (int index = 0; index < count; index++)
            {
                var seat = (uint)index + 1;
                var color = Palette[CommanderTable.LogicalSeat(seat) - 1];
                mats.Add(seat, CreateMat(seat, rectangles[index], height[index] - 0.45f, color, holder.gameObject.layer));
            }
        }

        internal bool TryGetBounds(uint seat, out Rect rect, out float height)
        {
            if (rectangles == null || seat == 0 || seat > count)
            {
                rect = default;
                height = 0f;
                return false;
            }
            rect = rectangles[seat - 1];
            height = heights[seat - 1];
            return rect.width > 0f && rect.height > 0f;
        }

        private static Rect[] FitPlaymats(Rect[] bounds)
        {
            float width = 0f;
            float near = float.NegativeInfinity;
            float far = float.PositiveInfinity;
            foreach (var region in bounds)
            {
                width = Mathf.Max(width, region.width + 2f * Margin);
                near = Mathf.Max(near, region.center.y);
                far = Mathf.Min(far, region.center.y);
            }

            float rowSpacing = near - far;
            for (int i = 0; i < bounds.Length; i++)
                for (int j = i + 1; j < bounds.Length; j++)
                {
                    var difference = bounds[i].center - bounds[j].center;
                    if (Mathf.Abs(difference.y) < rowSpacing * 0.5f)
                        width = Mathf.Min(width, Mathf.Abs(difference.x) - 2f * Margin);
                }
            float depth = Mathf.Min(width / Aspect, rowSpacing - RowGutter);
            width = depth * Aspect;
            float inward = Mathf.Clamp((rowSpacing - depth - RowGutter) * 0.5f, 0f, 3.8f);
            float middle = (near + far) * 0.5f;
            var result = new Rect[bounds.Length];
            for (int i = 0; i < bounds.Length; i++)
            {
                var center = bounds[i].center;
                center.y += center.y > middle ? -inward : inward;
                result[i] = new Rect(center.x - width * 0.5f, center.y - depth * 0.5f, width, depth);
            }
            return result;
        }

        private Mat CreateMat(uint seat, Rect rect, float y, Color32 color, int layer)
        {
            var obj = new GameObject("Commander playmat " + seat) { layer = layer };
            obj.transform.SetParent(game.transform, true);
            var mesh = BuildMesh(rect, y, color);
            obj.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = obj.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return new Mat { Renderer = renderer, Mesh = mesh };
        }

        private static Texture2D BuildSurface(Vector2 size)
        {
            var half = size * 0.5f;
            var corner = half - Vector2.one * Radius;
            float stitchRadius = Radius - StitchInset;
            float arc = stitchRadius * Mathf.PI * 0.5f;
            float quadrant = corner.x + arc + corner.y;
            float perimeter = 4f * quadrant;
            float pitch = perimeter / Mathf.Max(1, Mathf.RoundToInt(perimeter / 0.70f));
            float aa = 0.65f * Mathf.Max(size.x / TextureWidth, size.y / TextureHeight);
            float logoWidth = size.x * 0.46f;
            float logoHeight = logoWidth / CommanderMatLogo.Aspect;
            var pixels = new Color32[TextureWidth * TextureHeight];

            for (int row = 0; row < TextureHeight; row++)
            {
                float z = (row + 0.5f) * size.y / TextureHeight - half.y;
                float dz = Mathf.Abs(z) - corner.y;
                float logoV = 0.5f + z / logoHeight;
                int threadWidth = ThreadProfile.Length;
                float weft = ThreadProfile[row % threadWidth];
                for (int column = 0; column < TextureWidth; column++)
                {
                    float x = (column + 0.5f) * size.x / TextureWidth - half.x;
                    float dx = Mathf.Abs(x) - corner.x;
                    // Distance inward from the original rounded silhouette, in world units.
                    float inset = Radius - (dx > 0f && dz > 0f
                        ? Mathf.Sqrt(dx * dx + dz * dz) : Mathf.Max(dx, dz));
                    if (inset <= 0f) continue;

                    float warp = ThreadProfile[column % threadWidth];
                    bool warpOnTop = ((column / threadWidth + row / threadWidth) & 1) == 0;
                    uint grainSeed = (uint)column * 0x1e35a7bdu ^ (uint)row * 0x94d049bbu;
                    float grain = ((grainSeed ^ (grainSeed >> 13)) & 15) * 0.001f - 0.0075f;
                    float cloth = FabricTone + grain + (warpOnTop ? 0.019f * warp + 0.007f * weft : 0.007f * warp + 0.019f * weft);
                    // The edge shadow and thin rubber lip fit inside the existing footprint.
                    float face = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 0.22f, inset));
                    float shade = Mathf.Lerp(0.26f, cloth - 0.11f * Mathf.Clamp01(1f - inset / 0.55f), face);
                    if (Mathf.Abs(inset - StitchInset) < 0.17f)
                    {
                        float along = StitchDistance(x, z, dx, dz, corner, stitchRadius, arc, quadrant);
                        float stitch = along - pitch * Mathf.Round(along / pitch);
                        float across = inset - StitchInset - 0.18f * stitch;
                        float tip = Mathf.Max(0f, Mathf.Abs(stitch) - 0.15f);
                        float distance = Mathf.Sqrt(tip * tip + across * across);
                        float thread = 1f - Mathf.InverseLerp(0.059f - aa, 0.059f + aa, distance);
                        float shadow = 1f - Mathf.InverseLerp(0.057f, 0.11f, distance);
                        shade = Mathf.Lerp(shade * (1f - 0.23f * shadow), 0.99f, thread);
                    }
                    // Bake the monochrome watermark into the cloth so it shares the tint,
                    // mip chain and draw call. The camera reads from negative world X.
                    if (logoV is >= 0f and <= 1f && Mathf.Abs(x) <= logoWidth * 0.5f)
                    {
                        float coverage = CommanderMatLogo.Sample(0.5f - x / logoWidth, logoV);
                        shade += 0.13f * coverage;
                    }
                    byte value = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(shade));
                    byte opacity = (byte)Mathf.RoundToInt(255f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(inset / 0.15f)));
                    pixels[row * TextureWidth + column] = new Color32(value, value, value, opacity);
                }
            }

            var texture = new Texture2D(TextureWidth, TextureHeight, TextureFormat.RGBA32, true, true)
            {
                name = "Commander neoprene surface",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return texture;
        }

        private static float StitchDistance(float x, float z, float dx, float dz, Vector2 corner,
            float stitchRadius, float arc, float quadrant)
        {
            float folded = dx > 0f && dz > 0f ? corner.x + stitchRadius * Mathf.Atan2(dx, dz)
                : dz >= dx ? Mathf.Abs(x) : quadrant - Mathf.Abs(z);
            if (x >= 0f) return z >= 0f ? folded : 2f * quadrant - folded;
            return z >= 0f ? 4f * quadrant - folded : 2f * quadrant + folded;
        }

        private static Mesh BuildMesh(Rect rect, float y, Color32 color)
        {
            // Preserve the existing palette at the average fabric tone.
            byte TintChannel(byte channel) => (byte)Mathf.Min(255, Mathf.RoundToInt(channel / FabricTone));
            var tint = new Color32(TintChannel(color.r), TintChannel(color.g), TintChannel(color.b), color.a);
            return new Mesh
            {
                name = "Commander playmat",
                vertices = new[]
                {
                    new Vector3(rect.xMin, y, rect.yMin), new Vector3(rect.xMin, y, rect.yMax),
                    new Vector3(rect.xMax, y, rect.yMax), new Vector3(rect.xMax, y, rect.yMin)
                },
                colors32 = new[] { tint, tint, tint, tint },
                uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
        }

        internal void SetEliminated(uint seat, bool eliminated)
        {
            if (!mats.TryGetValue(seat, out var mat) || mat.Eliminated == eliminated) return;
            mat.Eliminated = eliminated;
            if (!eliminated)
            {
                mat.Renderer.SetPropertyBlock(null);
                return;
            }
            var properties = new MaterialPropertyBlock();
            properties.SetColor(Tint, new Color(0.57f, 0.57f, 0.57f, 1f));
            mat.Renderer.SetPropertyBlock(properties);
        }

        internal void Destroy()
        {
            foreach (var mat in mats.Values)
            {
                if (mat.Renderer) Object.Destroy(mat.Renderer.gameObject);
                Object.Destroy(mat.Mesh);
            }
            if (material) Object.Destroy(material);
            if (surface) Object.Destroy(surface);
        }
    }
}
