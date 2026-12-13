using System.Reflection;
using Barotrauma3D.VisualConstraints;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Textured item GLBs fitted to the game's sprite footprint and pivot.</summary>
internal sealed class ItemModels(GraphicsDevice graphics) : IDisposable
{
    private static readonly HashSet<string> SpriteTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "crowbar", "extinguisher", "flashlight", "handheldsonar", "hullrepairtool", "hull_repair_tool",
        "repairpack", "ruinscanner", "screwdriver", "sprayer", "wateringcan", "wrench",
        // weldingtool and plasmacutter use their GLBs, built from orthographic sheets (Items/tools3d/build_tools.py).
    };

    /// <summary>The item keeps its sprite: one of the tools above, unless a mod says otherwise (<c>sprite</c>, see <see cref="ModelSources"/>).</summary>
    internal static bool UsesToolSprite(string id) => ModelSources.Item(id)?.Sprite ?? SpriteTools.Contains(id);

    /// <summary>Texels below this alpha make their triangle see-through (the riot shield's panel).</summary>
    private const byte GlassAlpha = 250;

    /// <param name="tuning">A mod's size multiplier, about the sprite's centre, after the model is fitted to the sprite.</param>
    /// <param name="shift">A mod's offset in metres (x right, y up, z toward the viewer), after fitting.</param>
    private sealed class Asset(GlbModel model, GlbModel.Primitive primitive, float tuning, Vector3 shift, HeldGripProfile? grips)
    {
        private readonly Vector3 min = primitive.Positions.Aggregate(Vector3.Min);
        private readonly Vector3 max = primitive.Positions.Aggregate(Vector3.Max);
        private readonly Dictionary<(Vector3 Min, Vector3 Max), ItemMesh> fitted = [];
        /// <summary>Triangle order: opaque ones first, then those whose texel under the centre is see-through.</summary>
        private readonly (int[] Order, int Opaque) layout = Layout(primitive);

        internal GlbModel Model { get; } = model;

        private static (int[] Order, int Opaque) Layout(GlbModel.Primitive primitive)
        {
            int count = primitive.Indices.Length / 3;
            int[] all = Enumerable.Range(0, count).ToArray();
            Texture2D texture = primitive.Texture!;
            if (TextureCompression.ReadColors(texture) is not { } texels) { return (all, count); }
            bool Glass(int t)
            {
                Vector2 uv = (primitive.Uvs[primitive.Indices[3 * t]] + primitive.Uvs[primitive.Indices[3 * t + 1]] +
                    primitive.Uvs[primitive.Indices[3 * t + 2]]) / 3f;
                int x = Math.Clamp((int)(uv.X * texture.Width), 0, texture.Width - 1);
                int y = Math.Clamp((int)(uv.Y * texture.Height), 0, texture.Height - 1);
                return texels[y * texture.Width + x].A < GlassAlpha;
            }
            int[] opaque = all.Where(t => !Glass(t)).ToArray();
            return (opaque.Concat(all.Where(Glass)).ToArray(), opaque.Length);
        }

        internal ItemMesh Fit(ItemMesh sprite)
        {
            var key = (sprite.Min, sprite.Max);
            if (fitted.TryGetValue(key, out ItemMesh? existing)) { return existing; }

            Vector3 span = max - min;
            Vector3 footprint = sprite.Max - sprite.Min;
            float x = footprint.X / span.X, y = footprint.Y / span.Y;
            // Preserve thickness relative to the smaller of the two in-plane scales.
            Vector3 scale = new(x, y, Math.Min(x, y));
            Vector3 offset = (sprite.Min + sprite.Max - (min + max) * scale) * 0.5f;
            if (tuning != 1f || shift != Vector3.Zero)
            {
                // Scale about the sprite's centre, then move: p' = (p*scale + offset - c)*k + c + shift.
                Vector3 centre = (sprite.Min + sprite.Max) * 0.5f;
                offset = (offset - centre) * tuning + centre + shift;
                scale *= tuning;
            }
            Vector3 inverse = Vector3.One / scale;
            var triangles = new ItemMesh.Vertex[primitive.Indices.Length];
            for (int i = 0; i < triangles.Length; i++)
            {
                int v = primitive.Indices[3 * layout.Order[i / 3] + i % 3];
                Vector3 normal = CharacterModels.SafeNormal(primitive.Normals[v] * inverse, Vector3.UnitY);
                triangles[i] = new ItemMesh.Vertex(primitive.Positions[v] * scale + offset, primitive.Uvs[v], normal);
            }
            var mesh = new ItemMesh
            {
                Texture = primitive.Texture!,
                Triangles = triangles,
                Min = min * scale + offset,
                Max = max * scale + offset,
                Source = ItemMesh.MeshSource.Glb,
                LeftGrip = FitGrip(grips?.Left, scale, offset),
                RightGrip = FitGrip(grips?.Right, scale, offset),
                FitScale = scale,
                FitOffset = offset,
                GlassFrom = layout.Opaque < primitive.Indices.Length / 3 ? layout.Opaque * 3 : int.MaxValue,
            };
            fitted.Add(key, mesh);
            return mesh;
        }

        private static ItemMesh.FittedGrip? FitGrip(GripAttachment? attachment, Vector3 scale, Vector3 offset)
        {
            if (attachment is not { } grip) { return null; }
            System.Numerics.Vector3 p = grip.Fit(new(scale.X, scale.Y, scale.Z), new(offset.X, offset.Y, offset.Z));
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) { return null; }
            Quaternion? rotation = grip.Rotation is { } q ? new Quaternion(q.X, q.Y, q.Z, q.W) : null;
            return new ItemMesh.FittedGrip(new Vector3(p.X, p.Y, p.Z), rotation, grip.Id);
        }
    }

    private readonly string? root = FindRoot();
    private readonly Dictionary<string, Asset?> assets = new(StringComparer.OrdinalIgnoreCase);

    private static string? FindRoot()
    {
        if (PackagedModels.Root is { } root) { return Path.Combine(root, "Items"); }
        if (Environment.GetEnvironmentVariable("BAROTRAUMA3D_ITEM_MODELS") is { Length: > 0 } custom &&
            Directory.Exists(custom)) { return custom; }
        foreach (string? start in new[] { Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
        {
            for (DirectoryInfo? dir = start is null ? null : new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "ModFiles", "Models", "Items");
                if (Directory.Exists(candidate)) { return candidate; }
            }
        }
        return null;
    }

    internal ItemMesh? Get(string id, Texture2D texture, Rectangle source, Vector2 origin, float metresPerPixel)
    {
        if (UsesToolSprite(id)) { return null; }
        Asset? asset = GetAsset(id);
        return asset is not null && ItemMesh.Get(texture, source, origin, metresPerPixel) is { } sprite
            ? asset.Fit(sprite) : null;
    }

    /// <summary>A GLB is loaded for this identifier (not one of the tools that keep their sprite).</summary>
    internal bool Has(string id) => !UsesToolSprite(id) && GetAsset(id) is not null;

    private Asset? GetAsset(string id)
    {
        if (id.Length == 0) { return null; }
        if (assets.TryGetValue(id, out Asset? asset)) { return asset; }
        // A mod's model (manifest, item XML or API), else Items/<id>/<id>.glb from the mods, then from this mod.
        ModelSources.ItemEntry? entry = ModelSources.Item(id);
        string? path = entry?.Path;
        if (path is null && ModelSources.IsPlainName(id))
        {
            string relative = Path.Combine(id, id + ".glb");
            path = ModelSources.Find("Items", relative) ?? (root is null ? null : Path.Combine(root, relative));
        }
        if (path is not null && File.Exists(path))
        {
            GlbModel? model = null;
            try
            {
                model = GlbModel.Load(graphics, path);
                if (model.JointNames.Length != 0 || model.Meshes.Count != 1 || model.Meshes[0].Primitives.Count != 1)
                {
                    throw new InvalidDataException("Expected one unskinned mesh with one material.");
                }
                GlbModel.Primitive primitive = model.Meshes[0].Primitives[0];
                // BLEND is allowed: see-through texels are drawn with the glass (ItemMesh.GlassFrom).
                if (primitive.Texture is null ||
                    primitive.Positions.Length == 0 || primitive.Indices.Length == 0 || primitive.Indices.Length % 3 != 0 ||
                    primitive.Indices.Any(index => (uint)index >= (uint)primitive.Positions.Length) ||
                    primitive.Positions.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) ||
                    primitive.Positions.All(p => p.X == primitive.Positions[0].X) ||
                    primitive.Positions.All(p => p.Y == primitive.Positions[0].Y))
                {
                    throw new InvalidDataException("Expected textured triangles with a valid side profile.");
                }
                asset = new Asset(model, primitive, entry?.Scale ?? 1f, entry?.Offset ?? Vector3.Zero,
                    HeldGripProfile.SupportsCrate(id) ? ModelSources.CrateGrip(id) : null);
                model = null;
                TestLog.Write($"Item model {id}: {primitive.Indices.Length / 3} triangles from {path}{(entry is null ? "" : $" ({entry.Origin})")}.");
            }
            catch (Exception error)
            {
                TestLog.Write($"Item model {id} failed to load; using the sprite. {error.GetBaseException().Message}");
            }
            finally { model?.Dispose(); }
        }
        assets.Add(id, asset);
        return asset;
    }

    public void Dispose()
    {
        foreach (Asset? asset in assets.Values) { asset?.Model.Dispose(); }
        assets.Clear();
    }
}
