using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The static 3D ship props from <c>ModFiles/Models/Props</c> (doors, hatches, ladders, wall items,
/// docking ports, storage, power, command, machines, loaders, lights, turrets, logic modules, electrical; see docs/ship-props.md). Pieces are addressed by their Blender object name. Each
/// frame the callers queue instances with a world matrix and a light value; <see cref="Draw"/> then
/// draws them like the character models: CPU-transformed, lightmap-tinted triangles grouped by
/// texture, with glass sorted back to front. Emissive primitives (lamp lenses) ignore the lightmap.
/// </summary>
internal sealed partial class PropModels : IDisposable
{
    /// <summary><c>:3d props on|off</c>. Takes effect when the ship geometry is next built.</summary>
    internal static bool Enabled { get; set; } = true;

    private static readonly string[] Files =
        ["Door_Watertight.glb", "Hatch_Watertight.glb", "Ladder_Modular.glb", "WallItems.glb", "Docking.glb", "Storage.glb", "Power.glb", "Command.glb", "Machines.glb", "Loaders.glb", "Lights.glb", "Turrets.glb", "Logic.glb", "Electrical.glb", "Displays.glb", "Bunks.glb", "Chairs.glb", "Tables.glb", "OutpostFixtures.glb", "Garden.glb"];
    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(0.35f, 0.85f, 0.4f));

    internal sealed class Piece
    {
        internal required GlbModel.Mesh Mesh { get; init; }
        internal IReadOnlyList<Piece> Assembly { get; init; } = [];
        internal required Vector3 Min { get; init; }
        internal required Vector3 Max { get; init; }

        internal RaySurface FrontSurface(Matrix world)
        {
            Vector3 size = Max - Min;
            return new RaySurface(Vector3.Transform(new Vector3(Min.X, Min.Y, Max.Z), world),
                Vector3.TransformNormal(new Vector3(size.X, 0f, 0f), world),
                Vector3.TransformNormal(new Vector3(0f, size.Y, 0f), world));
        }

        internal ItemSurface ButtonSurface(object item, Matrix world)
        {
            // Add a little room for aiming at the edges, without extending behind the mounting plane.
            float scale = Vector3.TransformNormal(Vector3.UnitX, world).Length();
            var front = FrontSurface(world);
            if (scale <= 0f) { return new ItemSurface(item, front, IsButton: true); }
            var padding = new Vector3(ItemSurface.ButtonPadding / scale, ItemSurface.ButtonPadding / scale, 0f);
            var hitbox = new ButtonHitbox(new BoundingBox(Min - padding, Max + padding), Matrix.Invert(world));
            return new ItemSurface(item, front, IsButton: true, Hitbox: hitbox);
        }
    }

    private readonly GraphicsDevice graphics;
    private readonly GlbModel.TextureCache textures = new();
    private readonly Dictionary<string, Piece> pieces = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Pieces that came from another mod's <c>Barotrauma3D/Models/Props</c>: they may be matched to items by name.</summary>
    private readonly HashSet<string> extensionPieces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Texture2D, List<VertexPositionColorTexture>> opaque = [];
    private readonly List<(Texture2D Texture, VertexPositionColorTexture[] Triangles, float Distance)> glass = [];
    /// <summary>Lightmapped triangles by texture; Soft = faces not looking into the room (they read the blurred map).</summary>
    private readonly Dictionary<(Texture2D Texture, bool Soft, bool Cutout), List<VertexPositionColorDualTexture>> mapped = [];

    /// <summary>World bounds of each <see cref="mapped"/> group this frame, so light passes that can't reach it are skipped.</summary>
    private readonly Dictionary<(Texture2D Texture, bool Soft, bool Cutout), BoundingBox> mappedBounds = [];
    /// <summary>Damaged triangles drawn with the hull-damage shader, by texture, damage (in 64ths) and whether holes are cut.</summary>
    private readonly Dictionary<(Texture2D Texture, int Level, bool Holes), List<VertexPositionColorDualTexture>> damaged = [];
    private static readonly Noise3D SootNoise = new(7331);
    private readonly Texture2D white;
    private DynamicVertexBuffer? buffer, mappedBuffer;
    private VertexPositionColorTexture[] staging = [];
    private VertexPositionColorDualTexture[] mappedStaging = [];
    private int frameInstances, frameTriangles, frameDamaged, frameDamagedTriangles;

    internal string Root { get; }
    internal int Instances { get; private set; }
    internal int Triangles { get; private set; }
    internal int DamagedInstances { get; private set; }
    internal int DamagedTriangles { get; private set; }

    private PropModels(GraphicsDevice graphics, string root)
    {
        this.graphics = graphics;
        Root = root;
        white = new Texture2D(graphics, 1, 1);
        white.SetData(new[] { Color.White });
        // Use the individual pieces where available, then loose GLBs and extension mods in load order.
        // A piece loaded later replaces an earlier piece with the same name.
        var paths = new List<(string Path, string Label, bool Extension)>();
        foreach (string file in Files)
        {
            string group = Path.GetFileNameWithoutExtension(file);
            string folder = Path.Combine(root, group);
            string[] pieces = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.glb")
                : [];
            if (pieces.Length == 0) { paths.Add((Path.Combine(root, file), file, false)); }
            foreach (string piece in pieces.Order(StringComparer.OrdinalIgnoreCase))
            {
                paths.Add((piece, Path.Combine(group, Path.GetFileName(piece)), false));
            }
        }
        if (Directory.Exists(root))
        {
            foreach (string file in Directory.EnumerateFiles(root, "*.glb").Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!Files.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)) { paths.Add((file, Path.GetFileName(file), false)); }
            }
        }
        foreach ((string file, ModelSources.Source source) in ModelSources.ExtensionFiles("Props"))
        {
            paths.Add((file, $"{source.Name}: {Path.GetFileName(file)}", true));
        }
        foreach ((string path, string file, bool extension) in paths)
        {
            if (!File.Exists(path)) { continue; }
            try
            {
                GlbModel model = GlbModel.Load(graphics, path, textures, propNodes: true);
                List<Piece> assembly = [];
                foreach (GlbModel.Mesh mesh in model.Meshes)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    foreach (GlbModel.Primitive primitive in mesh.Primitives)
                    {
                        foreach (Vector3 p in primitive.Positions)
                        {
                            min = Vector3.Min(min, p);
                            max = Vector3.Max(max, p);
                        }
                    }
                    if (min.X <= max.X)
                    {
                        if (extension && pieces.ContainsKey(mesh.Name)) { TestLog.Write($"Prop piece {mesh.Name} replaced by {file}."); }
                        var piece = new Piece { Mesh = mesh, Min = min, Max = max, Assembly = assembly };
                        pieces[mesh.Name] = piece;
                        assembly.Add(piece);
                        if (extension) { extensionPieces.Add(mesh.Name); }
                        else { extensionPieces.Remove(mesh.Name); }
                    }
                }
            }
            catch (Exception error)
            {
                TestLog.Write($"Prop model {file} failed to load. {error.GetBaseException().Message}");
            }
        }
    }

    /// <summary>Loads the props when enabled and found; null otherwise (the renderer keeps its sprites).</summary>
    internal static PropModels? TryCreate(GraphicsDevice graphics)
    {
        if (!Enabled) { return null; }
        if (FindRoot() is not { } root)
        {
            TestLog.Write("ModFiles/Models/Props not found; set BAROTRAUMA3D_PROPS. Using sprites for doors, hatches and ladders.");
            return null;
        }
        var props = new PropModels(graphics, root);
        if (props.pieces.Count == 0)
        {
            props.Dispose();
            return null;
        }
        TestLog.Write($"Prop models from {root}: {props.pieces.Count} pieces ({props.extensionPieces.Count} from other mods).");
        return props;
    }

    /// <summary><c>BAROTRAUMA3D_PROPS</c>, else <c>ModFiles/Models/Props</c> above the plugin assembly or the working directory.</summary>
    private static string? FindRoot()
    {
        if (PackagedModels.Root is { } root) { return Path.Combine(root, "Props"); }
        if (Environment.GetEnvironmentVariable("BAROTRAUMA3D_PROPS") is { Length: > 0 } custom && Directory.Exists(custom)) { return custom; }
        foreach (string? start in new[] { Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
        {
            for (DirectoryInfo? dir = start is null ? null : new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "ModFiles", "Models", "Props");
                if (File.Exists(Path.Combine(candidate, Files[0])) ||
                    Directory.Exists(Path.Combine(candidate, Path.GetFileNameWithoutExtension(Files[0])))) { return candidate; }
            }
        }
        return null;
    }

    internal Piece? Get(string name) => pieces.TryGetValue(name, out Piece? piece) ? piece : null;

    /// <summary>The piece came from another mod (see <see cref="extensionPieces"/>).</summary>
    internal bool FromExtension(string name) => extensionPieces.Contains(name);

    internal int ExtensionPieceCount => extensionPieces.Count;

    /// <summary>The hull-damage shader for damaged pieces (set by the ship each frame); null darkens them instead.</summary>
    internal HullDamageEffect? DamageEffect { get; set; }

    /// <summary>
    /// Brightness left on a damaged piece at a point in its own space: soot blotches that spread as
    /// <paramref name="damage"/> (0-1) rises. Used where the damage shader isn't (lightmapped faces, no shader).
    /// </summary>
    internal static float Soot(Vector3 point, float damage)
    {
        if (damage <= 0.004f) { return 1f; }
        float noise = SootNoise.Sample(point * 3.1f) * 0.5f + 0.5f;
        return 1f - 0.6f * Math.Clamp(damage * 1.4f - noise * 0.7f, 0f, 1f);
    }

    /// <summary>
    /// Queues one instance. <paramref name="light"/> is the lightmap sample (0–1) or one when unlit.
    /// With an active <paramref name="map"/>, opaque non-emissive faces read the ship lightmap per pixel instead,
    /// like the wall sprites: faces looking into the room get the full map, so the game's light sprites (screen
    /// glows, blinking indicators) land on the model's front; other faces read the blurred copy.
    /// </summary>
    /// <param name="damage">The item's damage, 0-1: cracks and soot, and with <paramref name="holes"/> the plate is cut
    /// away like a damaged wall (door and hatch leaves). A fully damaged piece with holes drops its glass.</param>
    /// <param name="clip">A world-space box; geometry outside it is cut away (a door panel sliding into its header,
    /// a sill that would poke through the ceiling below). The box must be axis-aligned in the piece's own space too,
    /// which holds for the scale/quarter-turn/translate matrices the doors and hatches use.</param>
    /// <param name="lightWorld">Where the piece sits in the game's 2D view, when the 3D placement moves it elsewhere
    /// (a door button turned into the door jamb). The lightmap, and the focused-item highlight drawn into it, are read
    /// there so the piece still lines up with them.</param>
    /// <summary>The view the next pieces are queued for (<see cref="ViewCull.For"/>); null draws everything.</summary>
    internal BoundingFrustum? Frustum { get; set; }

    /// <summary>While set, queued pieces skip portal culling (door and hatch models sit between room boxes).</summary>
    internal bool InPortal { get; set; }

    internal void Add(Piece piece, Matrix world, Vector3 light, bool lit, Vector3 camera, ShipLighting? map = null,
        float damage = 0f, bool holes = false, BoundingBox? clip = null, Matrix? lightWorld = null, Func<Vector3, Vector2>? lightAt = null,
        BoundingBox? leafClip = null)
    {
        // Before view culling: a prop out of view can still shadow what is in view.
        if (leafClip is null) { RecordCaster(piece, world); }
        // Culled before the per-vertex transform below, which is where a prop's CPU cost is.
        bool visible = Frustum is null ||
            ViewCull.Visible(Frustum, ViewCull.Transform(piece.Min, piece.Max, world), ViewCull.Kind.Prop, portals: !InPortal);
        if (!visible && (leafClip is null || !RecordShadowCasters)) { return; }
        bool perPixel = map is { Active: true, Texture: not null };
        bool shader = damage > 0.004f && DamageEffect is not null;
        if (damage > 0.004f) { frameDamaged++; }
        BoundingBox? local = leafClip ?? (clip is { } box ? ToLocal(box, world) : null);
        // Undamaged, unclipped and posed where it is lit: the GPU can place every copy (see PropModels.Instanced.cs).
        // A piece a 3D light reaches takes the mapped path, which draws the additive light passes.
        bool instanced = CanInstance && perPixel && damage <= 0.004f && local is null &&
            (lightWorld is null || lightWorld.Value == world) && lightAt is null &&
            !map!.Items.Reaches(ViewCull.Transform(piece.Min, piece.Max, world));
        foreach (GlbModel.Primitive source in piece.Mesh.Primitives)
        {
            GlbModel.Primitive primitive = local is { } bounds ? Clip(source, bounds) : source;
            if (primitive.Indices.Length == 0) { continue; }
            if (leafClip is { } clipped) { RecordClippedCaster(piece, source, primitive, world, clipped); }
            if (!visible) { continue; }
            if (holes && damage >= 0.999f && primitive.Mode == GlbModel.AlphaMode.Blend) { continue; }
            if (primitive.Texture is { } material)
            {
                TextureAudit.Drawing3D?.ModelTexture(piece.Mesh.Name, material);
            }
            if (instanced && !primitive.Emissive && primitive.Mode != GlbModel.AlphaMode.Blend)
            {
                QueueInstanced(primitive, world);
                continue;
            }
            if (perPixel && !primitive.Emissive && primitive.Mode != GlbModel.AlphaMode.Blend)
            {
                AddMapped(primitive, world, map!, damage, lightWorld ?? world, lightAt);
                continue;
            }
            Vector4 baseColor = primitive.BaseColor.ToVector4();
            Vector3 glow = new(lit ? 0.62f : 1f);
            int count = primitive.Positions.Length;
            var position = new Vector3[count];
            var color = new Color[count];
            for (int i = 0; i < count; i++)
            {
                position[i] = Vector3.Transform(primitive.Positions[i], world);
                Vector3 rgb;
                if (primitive.Emissive)
                {
                    rgb = new Vector3(baseColor.X, baseColor.Y, baseColor.Z) * glow;
                }
                else
                {
                    Vector3 n = Vector3.TransformNormal(primitive.Normals[i], world);
                    float facing = n.LengthSquared() > 1e-12f ? Vector3.Dot(Vector3.Normalize(n), LightDirection) : 0.5f;
                    // Two-sided: the props are seen from both rooms.
                    rgb = new Vector3(baseColor.X, baseColor.Y, baseColor.Z) * light * (0.72f + 0.28f * MathF.Abs(facing));
                    if (!shader && damage > 0.004f) { rgb *= Soot(primitive.Positions[i], damage); }
                }
                color[i] = new Color(new Vector4(rgb, baseColor.W));
            }

            Texture2D texture = primitive.Texture ?? white;
            int[] index = primitive.Indices;
            if (shader && !primitive.Emissive && primitive.Mode != GlbModel.AlphaMode.Blend)
            {
                AddDamaged(primitive, position, color, texture, damage, holes);
            }
            else if (primitive.Mode == GlbModel.AlphaMode.Blend)
            {
                var triangles = new VertexPositionColorTexture[index.Length];
                Vector3 centre = Vector3.Zero;
                for (int t = 0; t < index.Length; t++)
                {
                    int v = index[t];
                    triangles[t] = new VertexPositionColorTexture(position[v], color[v], primitive.Uvs[v]);
                    centre += position[v];
                }
                glass.Add((texture, triangles, Vector3.DistanceSquared(centre / Math.Max(index.Length, 1), camera)));
            }
            else
            {
                if (!opaque.TryGetValue(texture, out List<VertexPositionColorTexture>? group))
                {
                    group = [];
                    opaque.Add(texture, group);
                }
                foreach (int v in index) { group.Add(new VertexPositionColorTexture(position[v], color[v], primitive.Uvs[v])); }
            }
            frameTriangles += index.Length / 3;
        }
        frameInstances++;
    }

    /// <summary>A world-space box in a piece's own space (exact for axis-aligned scale, quarter turns and translation).</summary>
    private static BoundingBox ToLocal(BoundingBox box, Matrix world)
    {
        Matrix inverse = Matrix.Invert(world);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (Vector3 corner in box.GetCorners())
        {
            Vector3 p = Vector3.Transform(corner, inverse);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return new BoundingBox(min, max);
    }

    private readonly record struct ClipVertex(Vector3 Position, Vector3 Normal, Vector2 Uv)
    {
        internal static ClipVertex Lerp(ClipVertex a, ClipVertex b, float t) =>
            new(Vector3.Lerp(a.Position, b.Position, t), Vector3.Lerp(a.Normal, b.Normal, t), Vector2.Lerp(a.Uv, b.Uv, t));
    }

    internal static int ClippedTriangleCount(Piece piece, BoundingBox bounds) =>
        piece.Mesh.Primitives.Sum(primitive => Clip(primitive, bounds).Indices.Length / 3);

    /// <summary>
    /// The part of a primitive inside a box (its own space): each triangle is clipped against the six faces
    /// (Sutherland–Hodgman) and fanned back into triangles, with normals and UVs interpolated, so a cut leaf keeps its
    /// texture where it was instead of squashing it. Untouched primitives come back as they are.
    /// </summary>
    private static GlbModel.Primitive Clip(GlbModel.Primitive primitive, BoundingBox box)
    {
        const float Epsilon = 1e-4f;
        bool inside = true;
        foreach (Vector3 p in primitive.Positions)
        {
            if (p.X < box.Min.X - Epsilon || p.Y < box.Min.Y - Epsilon || p.Z < box.Min.Z - Epsilon ||
                p.X > box.Max.X + Epsilon || p.Y > box.Max.Y + Epsilon || p.Z > box.Max.Z + Epsilon)
            {
                inside = false;
                break;
            }
        }
        if (inside) { return primitive; }

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        var polygon = new List<ClipVertex>(9);
        var next = new List<ClipVertex>(9);
        int[] index = primitive.Indices;
        for (int t = 0; t + 2 < index.Length; t += 3)
        {
            polygon.Clear();
            for (int k = 0; k < 3; k++)
            {
                int v = index[t + k];
                polygon.Add(new ClipVertex(primitive.Positions[v], primitive.Normals[v], primitive.Uvs[v]));
            }
            for (int plane = 0; plane < 6 && polygon.Count > 0; plane++)
            {
                int axis = plane >> 1;
                bool upper = (plane & 1) == 1;
                float limit = Component(upper ? box.Max : box.Min, axis);
                // Signed distance inside the plane: positive keeps.
                float Inside(ClipVertex c) => upper ? limit - Component(c.Position, axis) : Component(c.Position, axis) - limit;
                next.Clear();
                for (int i = 0; i < polygon.Count; i++)
                {
                    ClipVertex a = polygon[i], b = polygon[(i + 1) % polygon.Count];
                    float da = Inside(a), db = Inside(b);
                    if (da >= 0) { next.Add(a); }
                    if ((da >= 0) != (db >= 0)) { next.Add(ClipVertex.Lerp(a, b, da / (da - db))); }
                }
                (polygon, next) = (next, polygon);
            }
            if (polygon.Count < 3) { continue; }
            int start = positions.Count;
            foreach (ClipVertex c in polygon)
            {
                positions.Add(c.Position);
                normals.Add(c.Normal);
                uvs.Add(c.Uv);
            }
            for (int i = 1; i + 1 < polygon.Count; i++)
            {
                indices.Add(start);
                indices.Add(start + i);
                indices.Add(start + i + 1);
            }
        }
        return new GlbModel.Primitive
        {
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Uvs = uvs.ToArray(),
            Joints = new byte[positions.Count * 4],
            Weights = new float[positions.Count * 4],
            Indices = indices.ToArray(),
            Texture = primitive.Texture,
            BaseColor = primitive.BaseColor,
            Mode = primitive.Mode,
            Emissive = primitive.Emissive,
        };

        static float Component(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    }

    /// <summary>
    /// Queues a primitive for the damage shader. Each triangle's stencil coordinates are its corners in the piece's own
    /// space (metres), projected along the axis it faces most, so the cracks stay put on a sliding or scaled leaf.
    /// </summary>
    private void AddDamaged(GlbModel.Primitive primitive, Vector3[] position, Color[] color, Texture2D texture, float damage, bool holes)
    {
        var key = (texture, (int)MathF.Round(damage * 64f), holes);
        if (!damaged.TryGetValue(key, out List<VertexPositionColorDualTexture>? group))
        {
            group = [];
            damaged.Add(key, group);
        }
        int[] index = primitive.Indices;
        frameDamagedTriangles += index.Length / 3;
        for (int t = 0; t + 2 < index.Length; t += 3)
        {
            Vector3 a = primitive.Positions[index[t]], b = primitive.Positions[index[t + 1]], c = primitive.Positions[index[t + 2]];
            Vector3 n = Vector3.Cross(b - a, c - a);
            n = new Vector3(MathF.Abs(n.X), MathF.Abs(n.Y), MathF.Abs(n.Z));
            int axis = n.X >= n.Y && n.X >= n.Z ? 0 : n.Y >= n.Z ? 1 : 2;
            for (int k = 0; k < 3; k++)
            {
                int v = index[t + k];
                Vector3 p = primitive.Positions[v];
                Vector2 stencil = axis == 0 ? new Vector2(p.Z, p.Y) : axis == 1 ? new Vector2(p.X, p.Z) : new Vector2(p.X, p.Y);
                group.Add(new VertexPositionColorDualTexture(position[v], color[v], primitive.Uvs[v], stencil));
            }
        }
    }

    private void AddMapped(GlbModel.Primitive primitive, Matrix world, ShipLighting map, float damage, Matrix lightWorld,
        Func<Vector3, Vector2>? lightAt = null)
    {
        Vector2 Uv(int vertex)
        {
            Vector3 p = Vector3.Transform(primitive.Positions[vertex], lightWorld);
            return map.Grid.Uv(lightAt?.Invoke(p) ?? new Vector2(p.X, p.Y));
        }
        Vector4 baseColor = primitive.BaseColor.ToVector4();
        Texture2D texture = primitive.Texture ?? white;
        bool cutout = primitive.Mode == GlbModel.AlphaMode.Mask;
        int[] index = primitive.Indices;
        // A flip (negative X scale) mirrors the winding; the face normal below doesn't depend on it.
        for (int t = 0; t + 2 < index.Length; t += 3)
        {
            Vector3 a = Vector3.Transform(primitive.Positions[index[t]], world);
            Vector3 b = Vector3.Transform(primitive.Positions[index[t + 1]], world);
            Vector3 c = Vector3.Transform(primitive.Positions[index[t + 2]], world);
            Vector3 n = Vector3.TransformNormal(primitive.Normals[index[t]] + primitive.Normals[index[t + 1]] +
                primitive.Normals[index[t + 2]], world);
            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ;
            var key = (texture, n.Z < 0.5f, cutout);
            if (!mapped.TryGetValue(key, out List<VertexPositionColorDualTexture>? group))
            {
                group = [];
                mapped.Add(key, group);
            }
            BoundingBox box = mappedBounds.TryGetValue(key, out BoundingBox current)
                ? current
                : new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));
            mappedBounds[key] = new BoundingBox(Vector3.Min(box.Min, Vector3.Min(a, Vector3.Min(b, c))),
                Vector3.Max(box.Max, Vector3.Max(a, Vector3.Max(b, c))));
            float soot = damage > 0.004f
                ? Soot((primitive.Positions[index[t]] + primitive.Positions[index[t + 1]] + primitive.Positions[index[t + 2]]) / 3f, damage)
                : 1f;
            var color = new Color(new Vector4(new Vector3(baseColor.X, baseColor.Y, baseColor.Z) *
                (0.72f + 0.28f * MathF.Abs(Vector3.Dot(n, LightDirection))) * soot, baseColor.W));
            group.Add(new(a, color, primitive.Uvs[index[t]], Uv(index[t])));
            group.Add(new(b, color, primitive.Uvs[index[t + 1]], Uv(index[t + 1])));
            group.Add(new(c, color, primitive.Uvs[index[t + 2]], Uv(index[t + 2])));
        }
        frameTriangles += index.Length / 3;
    }

    /// <summary>Draws the lightmapped triangles queued by <see cref="Add"/> (vanilla's 2× modulate, like the walls).</summary>
    private void DrawMapped(AlphaTestEffect view, DualTextureEffect lit, ShipLighting lighting)
    {
        lit.World = Matrix.Identity;
        lit.View = view.View;
        lit.Projection = view.Projection;
        lit.DiffuseColor = Vector3.One;
        lit.VertexColorEnabled = true;
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        graphics.SamplerStates[1] = SamplerState.LinearClamp;
        ItemLightEffect? itemPass = lighting.PrepareItemPass(graphics, view.View, view.Projection, lit);
        // Cut-out (glTF MASK) groups need a pixel discard, which DualTextureEffect can't do: they use the prop
        // shader's MappedMask pass, the same shading with the clip. Without the shader they draw as DualTextureEffect.
        PropInstancedEffect? masked = null;
        if (mapped.Any(entry => entry.Key.Cutout && entry.Value.Count > 0) && instancingFailure is null)
        {
            try
            {
                masked = instancedEffect ??= new PropInstancedEffect(graphics);
                masked.SetFrame(lit, view.View, view.Projection, lighting);
            }
            catch (Exception error)
            {
                instancingFailure = error.GetBaseException().Message;
                TestLog.Write($"Prop shader unavailable; cut-out props draw without their holes. {error}");
                masked = null;
            }
        }
        try
        {
            foreach (((Texture2D texture, bool soft, bool cutout), List<VertexPositionColorDualTexture> group) in mapped)
            {
                Texture2D? map = soft ? lighting.SoftTexture ?? lighting.Texture : lighting.Texture;
                if (group.Count == 0 || texture.IsDisposed || map is null) { continue; }
                BoundingBox bounds = mappedBounds.GetValueOrDefault((texture, soft, cutout));
                lit.Texture = texture;
                lit.Texture2 = map;
                PropInstancedEffect? clip = cutout ? masked : null;
                if (clip is not null)
                {
                    clip.SetDraw(texture, new Vector4(lit.DiffuseColor, lit.Alpha));
                    clip.SetLightmap(map);
                }
                const int maxVertices = 3 * 20000;
                for (int offset = 0; offset < group.Count;)
                {
                    int count = Math.Min(group.Count - offset, maxVertices);
                    if (mappedBuffer is null || mappedStaging.Length < count)
                    {
                        int capacity = 3 * 1024;
                        while (capacity < count) { capacity *= 2; }
                        mappedBuffer?.Dispose();
                        mappedStaging = new VertexPositionColorDualTexture[capacity];
                        mappedBuffer = new DynamicVertexBuffer(graphics, VertexPositionColorDualTexture.Declaration, capacity, BufferUsage.WriteOnly);
                    }
                    group.CopyTo(offset, mappedStaging, 0, count);
                    mappedBuffer.SetData(mappedStaging, 0, count, SetDataOptions.Discard);
                    graphics.SetVertexBuffer(mappedBuffer);
                    if (clip is not null)
                    {
                        clip.Apply(PropInstancedEffect.Pass.MappedMask);
                        graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, count / 3);
                    }
                    else
                    {
                        foreach (EffectPass pass in lit.CurrentTechnique.Passes)
                        {
                            pass.Apply();
                            graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, count / 3);
                        }
                    }
                    for (int lights = 0; itemPass is not null && lights < lighting.ItemPassCount; lights++)
                    {
                        if (!ItemLights.Reaches(lighting.ItemPassLights(lights), bounds)) { continue; }
                        lighting.UseItemPass(itemPass, lights);
                        ShipLighting.DrawItemPass(graphics, itemPass, texture, Vector3.One, effect =>
                        {
                            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                            {
                                pass.Apply();
                                graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, count / 3);
                            }
                        }, cutout: cutout);
                    }
                    offset += count;
                }
            }
        }
        finally
        {
            lit.VertexColorEnabled = false;
        }
    }

    /// <summary>
    /// Front surface of a piece (largest model Z) under a point in the piece's own space, or null where the
    /// point misses it. Overlays (animated layers, text) sit on this instead of the piece's bounding front.
    /// </summary>
    internal float? FrontAt(Piece piece, Vector2 point)
    {
        var key = (piece, (int)MathF.Round(point.X * 500f), (int)MathF.Round(point.Y * 500f));
        if (fronts.TryGetValue(key, out float? cached)) { return cached; }
        float? best = null;
        foreach (GlbModel.Primitive primitive in piece.Mesh.Primitives)
        {
            if (primitive.Mode == GlbModel.AlphaMode.Blend) { continue; }
            int[] index = primitive.Indices;
            for (int t = 0; t + 2 < index.Length; t += 3)
            {
                Vector3 a = primitive.Positions[index[t]], b = primitive.Positions[index[t + 1]], c = primitive.Positions[index[t + 2]];
                float det = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
                if (MathF.Abs(det) < 1e-10f) { continue; }
                float u = ((b.Y - c.Y) * (point.X - c.X) + (c.X - b.X) * (point.Y - c.Y)) / det;
                float v = ((c.Y - a.Y) * (point.X - c.X) + (a.X - c.X) * (point.Y - c.Y)) / det;
                if (u < -1e-4f || v < -1e-4f || u + v > 1.0001f) { continue; }
                float z = u * a.Z + v * b.Z + (1f - u - v) * c.Z;
                if (best is null || z > best) { best = z; }
            }
        }
        if (fronts.Count > 20000) { fronts.Clear(); }
        fronts[key] = best;
        return best;
    }

    private readonly Dictionary<(Piece, int, int), float?> fronts = [];

    /// <summary>Draws and clears everything queued since the last call: opaque first, then glass back to front.</summary>
    internal void Draw(AlphaTestEffect effect, bool lightingActive, DualTextureEffect? lit = null, ShipLighting? lighting = null)
    {
        if (lit is not null && lighting?.Texture is not null)
        {
            DrawInstanced(effect, lit, lighting);
            DrawMapped(effect, lit, lighting);
        }
        else
        {
            foreach (GpuPrimitive gpu in queuedPrimitives) { gpu.Worlds.Clear(); }
            queuedPrimitives.Clear();
        }
        effect.World = Matrix.Identity;
        effect.DiffuseColor = lightingActive ? new Vector3(2f) : Vector3.One;
        effect.VertexColorEnabled = true;
        int reference = effect.ReferenceAlpha;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        try
        {
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            foreach ((Texture2D texture, List<VertexPositionColorTexture> group) in opaque)
            {
                if (group.Count == 0 || texture.IsDisposed) { continue; }
                Submit(effect, texture, group.Count, group.CopyTo);
            }
            if (DamageEffect is { } hull && damaged.Values.Any(group => group.Count > 0))
            {
                DrawDamaged(effect, hull, lightingActive);
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
            }
            if (glass.Count > 0)
            {
                glass.Sort((a, b) => b.Distance.CompareTo(a.Distance));
                effect.ReferenceAlpha = 0;
                graphics.BlendState = BlendState.NonPremultiplied;
                graphics.DepthStencilState = DepthStencilState.DepthRead;
                foreach ((Texture2D texture, VertexPositionColorTexture[] triangles, _) in glass)
                {
                    Submit(effect, texture, triangles.Length, (start, target, at, count) => Array.Copy(triangles, start, target, at, count));
                }
            }
        }
        finally
        {
            effect.ReferenceAlpha = reference;
            effect.VertexColorEnabled = false;
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            foreach (var group in opaque.Values) { group.Clear(); }
            foreach (var group in mapped.Values) { group.Clear(); }
            mappedBounds.Clear();
            foreach (var group in damaged.Values) { group.Clear(); }
            glass.Clear();
        }
    }

    /// <summary>Draws the damaged triangles with the hull-damage shader's Model technique, lit like the alpha-tested ones.</summary>
    private void DrawDamaged(AlphaTestEffect view, HullDamageEffect hull, bool lightingActive)
    {
        hull.SetFrame(view.View, view.Projection, view);
        hull.Effect.CurrentTechnique = hull.Model;
        HullDamageEffect.PrepareSamplers(graphics);
        float reference = view.ReferenceAlpha / 255f;
        foreach (((Texture2D texture, int level, bool holes), List<VertexPositionColorDualTexture> group) in damaged)
        {
            if (group.Count == 0 || texture.IsDisposed) { continue; }
            hull.SetModel(texture, new Vector3(lightingActive ? 2f : 1f), level / 64f, holes, reference);
            const int maxVertices = 3 * 20000;
            for (int offset = 0; offset < group.Count;)
            {
                int count = Math.Min(group.Count - offset, maxVertices);
                if (mappedBuffer is null || mappedStaging.Length < count)
                {
                    int capacity = 3 * 1024;
                    while (capacity < count) { capacity *= 2; }
                    mappedBuffer?.Dispose();
                    mappedStaging = new VertexPositionColorDualTexture[capacity];
                    mappedBuffer = new DynamicVertexBuffer(graphics, VertexPositionColorDualTexture.Declaration, capacity, BufferUsage.WriteOnly);
                }
                group.CopyTo(offset, mappedStaging, 0, count);
                mappedBuffer.SetData(mappedStaging, 0, count, SetDataOptions.Discard);
                graphics.SetVertexBuffer(mappedBuffer);
                foreach (EffectPass pass in hull.Effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, count / 3);
                }
                offset += count;
            }
        }
    }

    /// <summary>Ends a frame's statistics (called once per frame, after both callers drew).</summary>
    internal void EndFrame()
    {
        Instances = frameInstances;
        Triangles = frameTriangles;
        DamagedInstances = frameDamaged;
        DamagedTriangles = frameDamagedTriangles;
        InstancedDraws = frameInstancedDraws;
        InstancedCopies = frameInstancedCopies;
        frameInstances = frameTriangles = frameDamaged = frameDamagedTriangles = frameInstancedDraws = frameInstancedCopies = 0;
        SwapShadowCasters();
    }

    private delegate void CopyRange(int start, VertexPositionColorTexture[] target, int at, int count);

    private void Submit(AlphaTestEffect effect, Texture2D texture, int total, CopyRange copy)
    {
        const int maxVertices = 3 * 20000;
        effect.Texture = texture;
        for (int offset = 0; offset < total;)
        {
            int count = Math.Min(total - offset, maxVertices);
            if (buffer is null || staging.Length < count)
            {
                int capacity = 3 * 1024;
                while (capacity < count) { capacity *= 2; }
                buffer?.Dispose();
                staging = new VertexPositionColorTexture[capacity];
                buffer = new DynamicVertexBuffer(graphics, typeof(VertexPositionColorTexture), capacity, BufferUsage.WriteOnly);
            }
            copy(offset, staging, 0, count);
            buffer.SetData(staging, 0, count, SetDataOptions.Discard);
            graphics.SetVertexBuffer(buffer);
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                graphics.DrawPrimitives(PrimitiveType.TriangleList, 0, count / 3);
            }
            offset += count;
        }
    }

    internal string Describe() =>
        $"3D props: {Instances} instances, {Triangles} triangles last frame ({DamagedInstances} damaged, {DamagedTriangles} triangles through the damage shader{(DamageEffect is null ? ", shader not set" : "")}); {pieces.Count} pieces from {Root} ({extensionPieces.Count} from other mods)." + DescribeInstancing();

    public void Dispose()
    {
        pieces.Clear();
        buffer?.Dispose();
        buffer = null;
        mappedBuffer?.Dispose();
        mappedBuffer = null;
        DisposeShadows();
        DisposeInstancing();
        mapped.Clear();
        mappedBounds.Clear();
        damaged.Clear();
        fronts.Clear();
        textures.Dispose();
        white.Dispose();
    }
}
