using System.Globalization;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Live state of one creature ragdoll limb, keyed by the ragdoll XML limb id.</summary>
internal struct CreatureLimbPose
{
    internal bool Valid;
    /// <summary>Limb body centre, submarine-local metres.</summary>
    internal Vector2 Position;
    internal float Rotation;
    internal float SimulationRotation;
    internal float Dir;
    internal bool Severed;
}

/// <summary>Everything needed to draw one non-human creature with its 3D model.</summary>
internal sealed class CreatureRequest
{
    internal string Species = "";
    internal readonly Dictionary<int, CreatureLimbPose> Limbs = [];
    /// <summary>Game metres per texture pixel (Limb.Scale * TextureScale / Params.Scale / 100).</summary>
    internal float MetresPerPixel;
    internal float Depth;
    internal Matrix Turn = Matrix.Identity;
    internal Color Tint = Color.White;
    /// <summary>Identifies the creature across frames for level-of-detail hysteresis (the Character).</summary>
    internal object? Key;
    internal (long Tick, Vector2 Root, object? Frame)? SpringSample;
    /// <summary>Scene point the creature looks at (its look bones), or null.</summary>
    internal Vector3? LookTarget;
    internal bool Talking;
    internal RigStates States;
    internal float? Cycle;

    internal void Reset()
    {
        Key = null;
        SpringSample = null;
        LookTarget = null;
        Talking = false;
        States = RigStates.None;
        Cycle = null;
        Species = "";
        Limbs.Clear();
        MetresPerPixel = 0f;
        Depth = 0f;
        Turn = Matrix.Identity;
        Tint = Color.White;
    }
}

/// <summary>
/// Creatures: <c>Creatures/&lt;Species&gt;/&lt;Species&gt;.glb</c> under the models root, built by
/// <c>ModFiles/Models/Characters/Creatures/creature_build.py</c>. One bone per ragdoll limb, named
/// <c>L&lt;id&gt;_&lt;Name&gt;</c> after the XML limb id (creature limb types repeat, so ids are the key). Each mesh node
/// carries <c>limb_id</c>, <c>centre_m</c> (the limb body centre in model space) and <c>px_to_m</c>.
/// Bones copy their ragdoll bodies exactly like the humans' (same pose formula); physics stays authoritative.
/// </summary>
internal sealed partial class CharacterModels
{
    private sealed class Creature
    {
        internal required GlbModel Model;
        /// <summary>Ragdoll limb id per skin joint (-1 if the name does not follow L&lt;id&gt;_).</summary>
        internal required int[] JointLimb;
        /// <summary>Limb body centre in model space, per skin joint.</summary>
        internal required Vector3[] JointCentre;
        /// <summary>Skin joint each mesh belongs to.</summary>
        internal required int[] MeshJoint;
        internal required HashSet<int> LimbIds;
        internal float PixelsToModel;
        /// <summary>Model units from a limb body centre to the farthest vertex of its mesh.</summary>
        internal float Reach;
        internal (int Joint, int Tip)? SpringTail;
        /// <summary>Joints with no <c>L&lt;id&gt;_</c> limb, posed from their nearest limb ancestor; each keeps its own joint slot.</summary>
        internal ExtraBones Extras = ExtraBones.None;
        /// <summary>Level 0 is <see cref="Model"/>; then the <c>&lt;Species&gt;_LOD&lt;n&gt;.glb</c> files that share its rig.</summary>
        internal List<Level> Levels = [];
    }

    /// <summary>
    /// One level of detail. <see cref="MeshTexture"/> is the atlas for meshes exported without images;
    /// <see cref="Number"/> is the n of its <c>_LOD&lt;n&gt;.glb</c> file (0 for the model itself).
    /// </summary>
    private sealed record Level(GlbModel Model, int[] MeshJoint, Texture2D?[] MeshTexture, int Triangles, int Number);

    /// <summary>Pick creature levels of detail by projected size (<c>:3d lod on|off</c>).</summary>
    internal static bool LodEnabled { get; set; } = true;
    /// <summary>
    /// Projected radius in pixels below which level 1, 2 and 3 are used. A level without a file is covered by the
    /// next finer one: the built-in creatures ship the base model and LOD3 only, so LOD3 takes over below 30 px.
    /// </summary>
    internal static readonly float[] LodPixels = [160f, 70f, 30f];
    /// <summary>A level only gets finer once the size is this much past its threshold, so levels do not flicker.</summary>
    internal const float LodHysteresis = 1.15f;
    private readonly Dictionary<object, (int Level, int Frame)> lodHistory = new(ReferenceEqualityComparer.Instance);
    private readonly int[] lodDrawn = new int[4], lastLodDrawn = new int[4];
    private int lodFrame, lodEpoch;

    /// <summary>The camera for level-of-detail selection, set with <see cref="Frustum"/>.</summary>
    internal (Matrix View, Matrix Projection, int ViewportHeight)? LodCamera { get; set; }

    private static int[] MeshJoints(GlbModel model) =>
        model.Meshes.Select(mesh => Array.IndexOf(model.JointNames, mesh.Limb)).ToArray();

    /// <summary>
    /// A creature's level-0 model: a mod's (character XML or manifest), else <c>Creatures/&lt;Species&gt;/&lt;Species&gt;.glb</c>
    /// from the mods, then from this mod. Its levels of detail sit beside it.
    /// </summary>
    private string CreaturePath(string species) =>
        ModelSources.CreaturePath(species) ??
        ModelSources.Find("Characters", Path.Combine("Creatures", species, species + ".glb")) ??
        Path.Combine(root, "Creatures", species, species + ".glb");

    private void LoadLevels(Creature creature, string species, string main)
    {
        GlbModel lod0 = creature.Model;
        creature.Levels.Add(new Level(lod0, creature.MeshJoint, new Texture2D?[lod0.Meshes.Count], Count(lod0), 0));
        for (int n = 1; n <= 3; n++)
        {
            string relative = $"{Path.GetFileNameWithoutExtension(main)}_LOD{n}.glb";
            string path = Path.Combine(Path.GetDirectoryName(main) ?? "", relative);
            // Levels are optional one by one (the built-in creatures ship only LOD3).
            if (!File.Exists(path)) { continue; }
            try
            {
                GlbModel model = GlbModel.Load(graphics, path);
                if (!model.JointNames.SequenceEqual(lod0.JointNames))
                {
                    model.Dispose();
                    TestLog.Write($"Creature level {relative} skipped: its rig differs from {species}.glb.");
                    break;
                }
                // Same limb, same atlas as level 0.
                var texture = model.Meshes.Select(mesh => lod0.Meshes.FirstOrDefault(m => m.Limb == mesh.Limb)?
                    .Primitives.Select(p => p.Texture).FirstOrDefault(t => t is not null)).ToArray();
                creature.Levels.Add(new Level(model, MeshJoints(model), texture, Count(model), n));
            }
            catch (Exception error)
            {
                TestLog.Write($"Creature level {relative} failed to load. {error.GetBaseException().Message}");
                break;
            }
        }
        TestLog.Write($"Creature {species}: {creature.Levels.Count} levels of detail ({string.Join(", ", creature.Levels.Select(l => $"LOD{l.Number} {l.Triangles}"))} triangles).");

        static int Count(GlbModel model) => model.Meshes.Sum(m => m.Primitives.Sum(p => p.Indices.Length / 3));
    }

    /// <summary>Index in <see cref="Creature.Levels"/> for a creature whose bounding sphere is <paramref name="sphere"/>.</summary>
    private int LevelFor(Creature creature, BoundingSphere sphere, object? key)
    {
        if (!LodEnabled || creature.Levels.Count < 2 || LodCamera is not { } camera) { return 0; }
        float depth = MathF.Max(-Vector3.Transform(sphere.Center, camera.View).Z, 0.05f);
        float pixels = sphere.Radius * camera.Projection.M22 * camera.ViewportHeight * 0.5f / depth;
        int level = 0;
        while (level < LodPixels.Length && pixels < LodPixels[level]) { level++; }
        if (key is not null && lodHistory.TryGetValue(key, out var previous) && level < previous.Level)
        {
            // Going finer: stay coarser until the size is clearly past the threshold.
            int held = previous.Level;
            while (held > level && pixels >= LodPixels[held - 1] * LodHysteresis) { held--; }
            level = held;
        }
        if (key is not null) { lodHistory[key] = (level, lodFrame); }
        // The coarsest loaded level that is no coarser than this one (level 0 is always loaded).
        int index = creature.Levels.FindLastIndex(l => l.Number <= level);
        return Math.Max(index, 0);
    }

    private void ClearLods()
    {
        Array.Copy(lodDrawn, lastLodDrawn, lodDrawn.Length);
        Array.Clear(lodDrawn);
        lodFrame++;
        // After a camera cut every creature picks its level afresh: the held level belonged to the old view.
        if (lodEpoch != ViewCull.CutEpoch)
        {
            lodEpoch = ViewCull.CutEpoch;
            lodHistory.Clear();
        }
        if (lodFrame % 300 == 0)
        {
            foreach (object key in lodHistory.Where(p => lodFrame - p.Value.Frame > 300).Select(p => p.Key).ToList()) { lodHistory.Remove(key); }
        }
    }

    private readonly Dictionary<string, Creature?> creatures = new(StringComparer.OrdinalIgnoreCase);
    private Matrix[] creatureBones = [];
    private Vector3[] creatureLight = [];
    private bool[] creatureValid = [], creatureSevered = [];
    internal int CreatureCount { get; private set; }

    internal bool HasCreature(string species) => CreatureOf(species) is not null;
    internal bool CreatureHasLimb(string species, int limbId) => CreatureOf(species)?.LimbIds.Contains(limbId) == true;
    internal IEnumerable<string> LoadedCreatures => creatures.Where(p => p.Value is not null).Select(p => p.Key);

    private static int LimbIdOf(string joint)
    {
        int end = joint.IndexOf('_');
        return joint.Length > 1 && joint[0] == 'L' && end > 1 &&
            int.TryParse(joint.AsSpan(1, end - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? id : -1;
    }

    private Creature? CreatureOf(string species)
    {
        if (string.IsNullOrEmpty(species)) { return null; }
        if (creatures.TryGetValue(species, out Creature? creature)) { return creature; }
        creature = null;
        string path = CreaturePath(species);
        string relative = path;
        if (File.Exists(path))
        {
            try
            {
                GlbModel model = GlbModel.Load(graphics, path);
                int joints = model.JointNames.Length;
                int[] limb = model.JointNames.Select(LimbIdOf).ToArray();
                var centre = (Vector3[])model.JointHeads.Clone();
                var meshJoint = new int[model.Meshes.Count];
                float pxToM = 0f;
                for (int m = 0; m < model.Meshes.Count; m++)
                {
                    GlbModel.Mesh mesh = model.Meshes[m];
                    meshJoint[m] = Array.IndexOf(model.JointNames, mesh.Limb);
                    if (meshJoint[m] < 0) { continue; }
                    if (mesh.Extras.TryGetValue("centre_m", out JsonElement c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 2)
                    {
                        centre[meshJoint[m]] = new Vector3(c[0].GetSingle(), c[1].GetSingle(), 0f);
                    }
                    if (mesh.Extras.TryGetValue("px_to_m", out JsonElement s) && s.ValueKind == JsonValueKind.Number) { pxToM = s.GetSingle(); }
                }
                if (pxToM <= 0f || limb.All(id => id < 0)) { throw new InvalidDataException("no px_to_m or L<id>_ joints"); }
                float reach = 0f;
                for (int m = 0; m < model.Meshes.Count; m++)
                {
                    if (meshJoint[m] < 0) { continue; }
                    foreach (GlbModel.Primitive primitive in model.Meshes[m].Primitives)
                    {
                        foreach (Vector3 p in primitive.Positions) { reach = MathF.Max(reach, Vector3.Distance(p, centre[meshJoint[m]])); }
                    }
                }
                creature = new Creature
                {
                    Model = model, JointLimb = limb, JointCentre = centre, MeshJoint = meshJoint,
                    LimbIds = limb.Where(id => id >= 0).ToHashSet(), PixelsToModel = pxToM, Reach = reach,
                };
                creature.SpringTail = FindSpringTail(species, path, model);
                creature.Extras = FindExtraBones(model, j => limb[j] >= 0 ? j : -1, species);
                TestLog.Write($"Creature model {relative}: {joints} limbs, {model.Meshes.Count} meshes.");
                LoadLevels(creature, species, path);
            }
            catch (Exception error)
            {
                LastError = $"{relative}: {error.GetBaseException().Message}";
                TestLog.Write($"Creature model {relative} failed to load. {error.GetBaseException().Message}");
            }
        }
        if (creature is null && VariantParent(species) is { } parent)
        {
            // Scale-only and stat-only variants (Crawler_large, Moloch_m) reuse the parent's model. The ragdoll
            // scalemultiplier needs nothing here: it is already in the limb scale behind MetresPerPixel.
            creature = CreatureOf(parent);
            if (creature is not null) { TestLog.Write($"Creature model for {species}: using {parent}'s."); }
        }
        creatures[species] = creature;
        return creature;
    }

    private static Dictionary<string, string>? variantParents;

    /// <summary>The species a <c>&lt;Charactervariant&gt;</c> inherits from, when the variant keeps the parent's look:
    /// no texture of its own, or a texture from the parent's folder (Mudraptor_passive). Variants with their own
    /// texture need their own model and get no fallback, so they stay sprites until one is built.</summary>
    private static string? VariantParent(string species)
    {
        if (variantParents is null)
        {
            variantParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string folder = Path.Combine("Content", "Characters", "Variants");
            if (Directory.Exists(folder))
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.xml", SearchOption.AllDirectories))
                {
                    try
                    {
                        var root = System.Xml.Linq.XDocument.Load(file).Root;
                        if (root is null || !root.Name.LocalName.Equals("Charactervariant", StringComparison.OrdinalIgnoreCase)) { continue; }
                        string? Attr(string name) => root.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
                        string? name = Attr("speciesname"), inherit = Attr("inherit"), texture = Attr("texture");
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(inherit)) { continue; }
                        if (!string.IsNullOrEmpty(texture) &&
                            !texture.Replace('\\', '/').StartsWith($"Content/Characters/{inherit}/", StringComparison.OrdinalIgnoreCase)) { continue; }
                        variantParents[name] = inherit;
                    }
                    catch (Exception error) { TestLog.Write($"Variant {file} skipped. {error.GetBaseException().Message}"); }
                }
            }
        }
        return variantParents.TryGetValue(species, out string? parent) ? parent : null;
    }

    /// <summary>Skins and queues one creature. Returns false when it has no model or no posed limbs.</summary>
    internal bool AddCreature(CreatureRequest request, ShipLighting? lighting)
    {
        skinTimer.Start();
        try { return AddCreatureModel(request, lighting); }
        finally { skinTimer.Stop(); }
    }

    private bool AddCreatureModel(CreatureRequest request, ShipLighting? lighting)
    {
        if (CreatureOf(request.Species) is not { } creature || request.MetresPerPixel <= 0f) { return false; }
        float k = request.MetresPerPixel / creature.PixelsToModel;
        int joints = creature.JointLimb.Length;
        if (creatureBones.Length < joints)
        {
            creatureBones = new Matrix[joints];
            creatureLight = new Vector3[joints];
            creatureValid = new bool[joints];
            creatureSevered = new bool[joints];
        }
        bool lit = lighting?.Active == true, any = false;
        for (int j = 0; j < joints; j++)
        {
            creatureValid[j] = request.Limbs.TryGetValue(creature.JointLimb[j], out CreatureLimbPose pose) && pose.Valid;
            if (!creatureValid[j]) { continue; }
            Vector3 centre = creature.JointCentre[j];
            creatureBones[j] = Matrix.CreateTranslation(-centre.X, -centre.Y, 0f) * Matrix.CreateScale(k) *
                (pose.Dir < 0f ? Matrix.CreateRotationY(MathHelper.Pi) : Matrix.Identity) *
                Matrix.CreateRotationZ(pose.Rotation) *
                Matrix.CreateTranslation(pose.Position.X, pose.Position.Y, request.Depth) * request.Turn;
            creatureSevered[j] = pose.Severed;
            creatureLight[j] = lit ? BoneLight(lighting!, pose.Position, palette: UseGpu) : Vector3.One;
            any = true;
        }
        if (!any) { return false; }
        float springReach = ApplyCreatureSpring(creature, request);
        int[] extraJoints = creature.Extras.Joint;
        PoseExtraBones(creature.Extras, e => extraJoints[e], creatureBones, creatureLight, creatureValid, creatureSevered, request.Key,
            new RigInputs(request.LookTarget, false, false, request.Talking, request.States, request.Cycle));
        BoundingSphere sphere = LimbSphere(request.Limbs.Values.Select(l => (l.Position, l.Valid)), request.Depth, request.Turn,
            creature.Reach * k + springReach + 0.25f);
        // Culled creatures count as handled, so they do not fall back to sprites.
        // Inside, creatures seen through windows are drawn before a depth clear, so only outside views use queries.
        object? occlusionKey = ViewCull.Mode == ViewCull.CameraMode.Interior ? null : request.Key;
        if (Frustum is not null && !ViewCull.Visible(Frustum, sphere, ViewCull.Kind.Creature, occlusionKey)) { return true; }
        int lod = LevelFor(creature, sphere, request.Key);
        Level level = creature.Levels[lod];
        lodDrawn[level.Number]++;

        Vector4 tint = request.Tint.ToVector4();
        // Rigs past the palette size are split into smaller draws when uploaded (GpuChunks).
        if (UseGpu)
        {
            QueueCreature(creature, level, tint);
            CreatureCount++;
            return true;
        }
        for (int m = 0; m < level.Model.Meshes.Count; m++)
        {
            int main = level.MeshJoint[m];
            if (main < 0 || !creatureValid[main]) { continue; }
            foreach (GlbModel.Primitive primitive in level.Model.Meshes[m].Primitives)
            {
                int count = primitive.Positions.Length;
                if (scratchPositions.Length < count)
                {
                    scratchPositions = new Vector3[count];
                    scratchColors = new Color[count];
                }
                Vector4 baseColor = tint * primitive.BaseColor.ToVector4();
                for (int i = 0; i < count; i++)
                {
                    Vector3 p = Vector3.Zero, n = Vector3.Zero, shade = Vector3.Zero;
                    float used = 0f;
                    for (int w = 0; w < 4; w++)
                    {
                        float weight = primitive.Weights[i * 4 + w];
                        if (weight <= 0f) { continue; }
                        int bone = primitive.Joints[i * 4 + w];
                        // A severed limb takes none of its old neighbours' motion, and they take none of its.
                        if (bone >= joints || !creatureValid[bone] || creatureSevered[bone] != creatureSevered[main]) { bone = main; }
                        p += Vector3.Transform(primitive.Positions[i], creatureBones[bone]) * weight;
                        n += Vector3.TransformNormal(primitive.Normals[i], creatureBones[bone]) * weight;
                        shade += creatureLight[bone] * weight;
                        used += weight;
                    }
                    if (used > 1e-5f && MathF.Abs(used - 1f) > 1e-3f)
                    {
                        p /= used;
                        shade /= used;
                    }
                    scratchPositions[i] = p;
                    float facing = n.LengthSquared() > 1e-12f ? Vector3.Dot(Vector3.Normalize(n), LightDirection) : 0.5f;
                    Vector3 rgb = new Vector3(baseColor.X, baseColor.Y, baseColor.Z) * shade * (0.72f + 0.28f * Math.Clamp(facing, 0f, 1f));
                    scratchColors[i] = new Color(new Vector4(rgb, 1f));
                }

                Texture2D texture = primitive.Texture ?? level.MeshTexture[m] ?? white;
                if (!opaque.TryGetValue(texture, out List<VertexPositionColorTexture>? group))
                {
                    group = [];
                    opaque.Add(texture, group);
                }
                int[] index = primitive.Indices;
                for (int t = 0; t < index.Length; t++)
                {
                    int v = index[t];
                    group.Add(new VertexPositionColorTexture(scratchPositions[v], scratchColors[v], primitive.Uvs[v]));
                }
                Triangles += index.Length / 3;
            }
        }
        CreatureCount++;
        return true;
    }

    private string DescribeLods() => !LodEnabled ? " Creature levels of detail off." :
        $" Creature levels of detail drawn last frame: {string.Join(", ", lastLodDrawn.Select((n, i) => $"LOD{i} {n}"))}.";

    private string DescribeCreatures() =>
        creatures.Count == 0 ? "" : $" Creatures: {CreatureCount} drawn; models for {string.Join(", ", LoadedCreatures.DefaultIfEmpty("none"))}" +
            (creatures.Any(p => p.Value is null) ? $" (no model: {string.Join(", ", creatures.Where(p => p.Value is null).Select(p => p.Key))})." : ".");
}
