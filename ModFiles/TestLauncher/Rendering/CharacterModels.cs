using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Live state of one ragdoll limb, read by <see cref="EntitySprites"/>.</summary>
internal struct LimbPose
{
    internal bool Valid;
    /// <summary>Limb body centre, submarine-local metres.</summary>
    internal Vector2 Position;
    internal float Rotation;
    internal float Dir;
}

/// <summary>
/// Where one hand should hold an item, in scene metres: the palm centre, the wrist-to-palm direction, the hand's
/// sideways axis (the rig's +Z, the character's right), and the direction the elbow should point.
/// </summary>
internal readonly record struct HandTarget(Vector3 Grip, Vector3 Fingers, Vector3 Side, Vector3 Pole, Vector3? PolePoint = null);

/// <summary>A held item's mesh placed in the scene with the character.</summary>
internal readonly record struct HeldItemDraw(ItemMesh Mesh, Matrix World, Color Tint, Vector3 Light, bool Foreground);

/// <summary>Everything needed to draw one human with the 3D models.</summary>
internal sealed class CharacterRequest
{
    /// <summary>Hand targets for arm IK: [0] left, [1] right; null keeps the ragdoll's arm.</summary>
    internal readonly HandTarget?[] Hands = new HandTarget?[2];
    internal bool ReportPalms;
    internal readonly float?[] PalmErrors = new float?[2];
    internal readonly List<HeldItemDraw> HeldItems = [];
    /// <summary>First person: the IK arms and held items are drawn over the scene (see <see cref="CharacterModels.DrawForeground"/>).</summary>
    internal bool ForegroundArms;
    internal bool TrackedArms;
    /// <summary>Head centre and level view-right axis for the first-person shoulder positions.</summary>
    internal (Vector3 Head, Vector3 Right)? ForegroundShoulders;
    internal readonly LimbPose[] Limbs = new LimbPose[CharacterModels.BoneNames.Length];
    internal readonly bool[] HiddenLimbs = new bool[CharacterModels.BoneNames.Length];
    /// <summary>Limbs replaced by a prosthetic: still posed, but no skin, clothes or cosmetics are drawn on them.</summary>
    internal readonly bool[] ReplacedLimbs = new bool[CharacterModels.BoneNames.Length];
    internal readonly List<(string Type, Point Sheet, Color Color)> Cosmetics = [];
    internal readonly List<(string Item, Color Color)> Items = [];
    internal bool Female;
    /// <summary>Game metres per texture pixel of the torso sprite (Limb.Scale * TextureScale / Params.Scale / 100).</summary>
    internal float MetresPerPixel;
    internal float Depth;
    /// <summary>Scene transform applied to the whole ragdoll pose.</summary>
    internal Matrix Turn;
    /// <summary>Extra scene transform of the head bone after <see cref="Turn"/>: the head following the look side to side.</summary>
    internal Matrix? HeadTurn;
    internal bool HideHead;
    /// <summary>Leave out the torso and legs, or the arms and hands (see <see cref="RenderSettings.FirstPersonHideBody"/>).</summary>
    internal bool HideBody, HideArms;
    /// <summary>Whether <see cref="HideHead"/>, <see cref="HideBody"/> or <see cref="HideArms"/> hides what belongs to this limb.</summary>
    internal bool HidesPart(int bone) => bone == CharacterModels.HeadBone && HideHead ||
        (CharacterModels.IsArm(bone) ? HideArms : HideBody);
    internal Point HeadTile;
    internal Color Skin = Color.White;
    /// <summary>False for the local player, whose body and arms belong to the camera.</summary>
    internal bool Cullable = true;
    /// <summary>Identifies the character across frames for its spring bones; null holds them in their pose.</summary>
    internal object? Key;
    /// <summary>Scene point the character looks at (eyes and other look bones), or null.</summary>
    internal Vector3? LookTarget;
    /// <summary>The character is talking (a speech bubble is showing): jaw and mouth bones move.</summary>
    internal bool Talking;
    /// <summary>Game states for the rig's state clips, and the stride (0–1) for walk, run and swim clips.</summary>
    internal RigStates States;
    internal float? Cycle;
    /// <summary>Set while posing held items: the character aims, or uses its item.</summary>
    internal bool Aiming, Using;

    internal void Reset()
    {
        ReportPalms = false;
        Array.Clear(PalmErrors);
        Cullable = true;
        Key = null;
        LookTarget = null;
        Talking = false;
        States = RigStates.None;
        Cycle = null;
        Aiming = Using = false;
        Array.Clear(Limbs);
        Array.Clear(HiddenLimbs);
        Array.Clear(ReplacedLimbs);
        Cosmetics.Clear();
        Items.Clear();
        HideHead = false;
        HideBody = HideArms = false;
        HeadTile = Point.Zero;
        Skin = Color.White;
        Depth = 0f;
        Turn = Matrix.Identity;
        HeadTurn = null;
        Array.Clear(Hands);
        HeldItems.Clear();
        ForegroundArms = false;
        TrackedArms = false;
        ForegroundShoulders = null;
    }
}

/// <summary>
/// Draws humans with the skinned per-limb models from <c>ModFiles/Models/Characters</c>. Barotrauma has
/// no keyframed animation: each bone simply copies its ragdoll limb body every frame, so walking,
/// swimming, climbing, ragdolling and severed limbs all come from the game's physics.
/// Model space (glTF): +X forward, +Y up, +Z the character's right; game space: X/Y the 2D plane,
/// +Z towards the 2D viewer. A limb vertex v goes to
/// <c>P + Rz(rotation) · (Dir &lt; 0 ? Ry(180°) : I) · k · (v - centre.xy)</c>, blended over its bones.
/// </summary>
internal sealed partial class CharacterModels : IDisposable
{
    internal static readonly string[] BoneNames =
    [
        "Torso", "Head", "Waist", "LeftArm", "LeftForearm", "LeftHand", "RightArm", "RightForearm", "RightHand",
        "LeftThigh", "LeftLeg", "LeftFoot", "RightThigh", "RightLeg", "RightFoot",
    ];
    private static readonly Dictionary<string, int> boneIndex =
        BoneNames.Select((name, index) => (name, index)).ToDictionary(p => p.name, p => p.index);
    internal static int Bone(string name) => boneIndex.TryGetValue(name, out int index) ? index : -1;
    internal const int HeadBone = 1;
    /// <summary>Upper arms, forearms and hands, which sit together in <see cref="BoneNames"/>.</summary>
    internal static bool IsArm(int bone) => bone is >= 3 and <= 8;
    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(0.35f, 0.85f, 0.4f));

    private sealed class Skeleton
    {
        /// <summary>Limb body centre (sprite origin) in model space, per bone.</summary>
        internal readonly Vector3[] Centre = new Vector3[BoneNames.Length];
        /// <summary>Bone head (joint pivot) in model space, per bone.</summary>
        internal readonly Vector3[] Head = new Vector3[BoneNames.Length];
        /// <summary>Centre of each limb mesh (for the hands, the palm), model space.</summary>
        internal readonly Vector3[] Palm = new Vector3[BoneNames.Length];
        /// <summary>Extra lateral (model Z) shift per bone: the arm chains, moved off the torso.</summary>
        internal readonly Vector3[] Spread = new Vector3[BoneNames.Length];
        internal float PixelsToModel;
        /// <summary>The body's extra bones; extra bone e uses slot <c>BoneNames.Length + e</c>.</summary>
        internal ExtraBones Extras = ExtraBones.None;
        /// <summary>Slot of every bone of this body by joint name: the limb bones, then the extras.</summary>
        internal readonly Dictionary<string, int> SlotByName = new(StringComparer.Ordinal);
        internal int Slots => BoneNames.Length + Extras.Count;
        /// <summary>The limb bone a slot belongs to: itself for a limb bone, the driver for an extra bone.</summary>
        internal int LimbOf(int slot) => slot < BoneNames.Length ? slot : Extras.Driver[slot - BoneNames.Length];
    }

    private sealed class Entry
    {
        internal required GlbModel Model;
        private Skeleton? slotsFor;
        private int[] slots = [];

        /// <summary>
        /// This file's skin joints as slots of <paramref name="skeleton"/>'s body. A joint the body lacks takes the slot
        /// of its nearest ancestor the body has; -1 means none, and its weight follows the mesh's limb.
        /// </summary>
        internal int[] SlotsOf(Skeleton skeleton)
        {
            if (ReferenceEquals(slotsFor, skeleton)) { return slots; }
            string[] names = Model.JointNames;
            var result = new int[names.Length];
            for (int j = 0; j < names.Length; j++)
            {
                result[j] = -1;
                int depth = 0;
                for (int a = j; a >= 0 && depth++ <= names.Length; a = a < Model.JointParents.Length ? Model.JointParents[a] : -1)
                {
                    if (skeleton.SlotByName.TryGetValue(names[a], out int slot)) { result[j] = slot; break; }
                }
            }
            slotsFor = skeleton;
            return slots = result;
        }

        /// <summary>The limb bone a mesh is drawn with: its <c>rig_limb</c>, or for an extra bone that bone's driver.</summary>
        internal static int MainOf(Skeleton skeleton, GlbModel.Mesh mesh) =>
            skeleton.SlotByName.TryGetValue(mesh.Limb, out int slot) ? skeleton.LimbOf(slot) : -1;
    }

    private readonly string root;
    private readonly GraphicsDevice graphics;
    private readonly GlbModel.TextureCache textures = new();
    private readonly Dictionary<string, Entry?> cache = [];
    private readonly Dictionary<(string Type, bool Female, Point Sheet), Entry?> cosmetics = [];
    private readonly Dictionary<bool, Skeleton?> skeletons = [];
    private readonly Dictionary<Texture2D, List<VertexPositionColorTexture>> opaque = [], foreground = [];
    /// <summary>Arm, forearm and hand bones, per side: [0] left, [1] right.</summary>
    private static readonly (int Arm, int Forearm, int Hand)[] ArmChains =
        [(Bone("LeftArm"), Bone("LeftForearm"), Bone("LeftHand")), (Bone("RightArm"), Bone("RightForearm"), Bone("RightHand"))];
    private readonly Vector3[] previousVrElbow = new Vector3[2];
    private readonly bool[] foregroundBones = new bool[BoneNames.Length];
    private readonly List<(Texture2D Texture, VertexPositionColorTexture[] Triangles, float Distance)> glass = [];
    /// <summary>This character's bone matrices, lightmap shades and posed flags per slot: the limb bones, then any extras.</summary>
    private Matrix[] bones = new Matrix[BoneNames.Length];
    private Vector3[] light = new Vector3[BoneNames.Length];
    private bool[] posed = new bool[BoneNames.Length];
    private VertexPositionColorTexture[] staging = [];
    private Vector3[] scratchPositions = [];
    private Color[] scratchColors = [];
    private DynamicVertexBuffer? buffer;
    private readonly Texture2D white;
    internal int Characters { get; private set; }
    internal int Triangles { get; private set; }
    internal string? LastError { get; private set; }

    internal CharacterModels(GraphicsDevice graphics, string root)
    {
        this.graphics = graphics;
        this.root = root;
        white = new Texture2D(graphics, 1, 1);
        white.SetData(new[] { Color.White });
    }

    /// <summary>
    /// Models folder: <c>BAROTRAUMA3D_MODELS</c>, else <c>ModFiles/Models/Characters</c> found above the
    /// plugin assembly (build/test-launcher) or the working directory.
    /// </summary>
    internal static string? FindRoot()
    {
        if (PackagedModels.Root is { } root) { return Path.Combine(root, "Characters"); }
        if (Environment.GetEnvironmentVariable("BAROTRAUMA3D_MODELS") is { Length: > 0 } custom && Directory.Exists(custom)) { return custom; }
        foreach (string? start in new[] { Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
        {
            for (DirectoryInfo? dir = start is null ? null : new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "ModFiles", "Models", "Characters");
                if (File.Exists(Path.Combine(candidate, "Human_Male.glb"))) { return candidate; }
            }
        }
        return null;
    }

    internal bool HasBody(bool female) => Body(female) is not null;

    /// <summary>Model metres to game metres for this character (1 when the body is missing).</summary>
    internal float ScaleOf(CharacterRequest request) =>
        SkeletonOf(request.Female) is { PixelsToModel: > 0f } skeleton && request.MetresPerPixel > 0f
            ? request.MetresPerPixel / skeleton.PixelsToModel : 1f;
    internal bool HasItem(string item, bool female) => ItemModel(item, female) is not null;
    internal bool HasCosmetic(string type, bool female, Point sheet) => CosmeticModel(type, female, sheet) is not null;

    private static string Sex(bool female) => female ? "Female" : "Male";
    private Entry? Body(bool female) => Load($"Human_{Sex(female)}.glb");
    private Entry? ItemModel(string item, bool female) =>
        Load(Path.Combine("Outfits", $"Outfit_{item}_{Sex(female)}.glb")) ?? Load(Path.Combine("Headgear", $"Headgear_{item}_{Sex(female)}.glb"));
    private Entry? CosmeticModel(string type, bool female, Point sheet)
    {
        if (type is not ("Hair" or "Beard" or "FaceAttachment")) { return null; }
        var key = (type, female, sheet);
        if (cosmetics.TryGetValue(key, out Entry? entry)) { return entry; }
        string group = $"{type}_{Sex(female)}";
        string piece = FormattableString.Invariant($"{sheet.X}_{sheet.Y}.glb");
        Entry? Match(string folder)
        {
            foreach (string path in new[] { Path.Combine(folder, group, piece), Path.Combine(folder, group + ".glb") })
            {
                if (!cache.TryGetValue(path, out Entry? candidate)) { candidate = LoadFile(path, path); }
                if (candidate is not null && candidate.Model.Meshes.Any(mesh => mesh.Index("sheet_index") == sheet))
                {
                    return candidate;
                }
            }
            return null;
        }

        foreach (ModelSources.Source source in ModelSources.Sources.Reverse())
        {
            if (!source.Builtin && Match(Path.Combine(source.Models, "Characters")) is { } match)
            {
                return cosmetics[key] = match;
            }
        }
        return cosmetics[key] = Match(root);
    }

    private Entry? Load(string relative)
    {
        if (cache.TryGetValue(relative, out Entry? entry)) { return entry; }
        // Mods first (later in the load order wins), then this mod's own folder.
        string path = ModelSources.Find("Characters", relative) ?? Path.Combine(root, relative);
        return LoadFile(relative, path);
    }

    private Entry? LoadFile(string key, string path)
    {
        Entry? entry = null;
        if (File.Exists(path))
        {
            try
            {
                GlbModel model = GlbModel.Load(graphics, path, textures);
                entry = new Entry { Model = model };
            }
            catch (Exception error)
            {
                LastError = $"{path}: {error.GetBaseException().Message}";
                TestLog.Write($"Character model {path} failed to load. {error.GetBaseException().Message}");
            }
        }
        cache[key] = entry;
        return entry;
    }

    private Skeleton? SkeletonOf(bool female)
    {
        if (skeletons.TryGetValue(female, out Skeleton? skeleton)) { return skeleton; }
        skeleton = null;
        if (Body(female) is { } body)
        {
            skeleton = new Skeleton();
            for (int j = 0; j < body.Model.JointNames.Length; j++)
            {
                int bone = Bone(body.Model.JointNames[j]);
                if (bone < 0) { continue; }
                skeleton.Centre[bone] = body.Model.JointHeads[j];
                skeleton.Head[bone] = body.Model.JointHeads[j];
            }
            for (int b = 0; b < BoneNames.Length; b++) { skeleton.SlotByName[BoneNames[b]] = b; }
            skeleton.Extras = FindExtraBones(body.Model, j => Bone(body.Model.JointNames[j]), $"Human_{Sex(female)}");
            for (int e = 0; e < skeleton.Extras.Count; e++)
            {
                skeleton.SlotByName[body.Model.JointNames[skeleton.Extras.Joint[e]]] = BoneNames.Length + e;
            }
            foreach (GlbModel.Mesh mesh in body.Model.Meshes)
            {
                int limb = Bone(mesh.Limb);
                int vertices = mesh.Primitives.Sum(p => p.Positions.Length);
                if (limb >= 0 && vertices > 0)
                {
                    skeleton.Palm[limb] = mesh.Primitives.SelectMany(p => p.Positions).Aggregate(Vector3.Zero, (a, b) => a + b) / vertices;
                }
            }
            foreach (GlbModel.Mesh mesh in body.Model.Meshes)
            {
                int bone = Bone(mesh.Text("limb_type"));
                if (bone < 0 || !mesh.Extras.TryGetValue("sprite_centre_px", out var centre) ||
                    !mesh.Extras.TryGetValue("pivot_px", out var pivot) || !mesh.Extras.TryGetValue("px_to_m", out var scale))
                {
                    continue;
                }
                float pxToM = scale.GetSingle();
                skeleton.PixelsToModel = pxToM;
                // Bone heads sit on the joint pivots; the limb body sits on the sprite origin.
                skeleton.Centre[bone] += new Vector3((centre[0].GetSingle() - pivot[0].GetSingle()) * pxToM,
                    (centre[1].GetSingle() - pivot[1].GetSingle()) * pxToM, 0f);
            }
            foreach ((int arm, int forearm, int hand) in ArmChains)
            {
                // Move each arm farther to the side it already hangs on for both drawing and IK.
                float side = MathF.Sign(skeleton.Palm[arm].Z - skeleton.Palm[0].Z);
                foreach (int b in new[] { arm, forearm, hand }) { skeleton.Spread[b] = new Vector3(0f, 0f, side * VisualConstraints.ClassicPoseMath.ArmSpread); }
            }
        }
        skeletons[female] = skeleton;
        return skeleton;
    }

    internal void Clear()
    {
        foreach (var group in opaque.Values) { group.Clear(); }
        foreach (var group in foreground.Values) { group.Clear(); }
        glass.Clear();
        ClearGpu();
        ClearLods();
        EndSpringFrame();
        AgeSolidCache();
        Characters = Triangles = CreatureCount = 0;
    }

    /// <summary>Skins and queues one character. Returns false when its body model is missing.</summary>
    internal bool Add(CharacterRequest request, ShipLighting? lighting, Vector3 camera)
    {
        skinTimer.Start();
        try { return AddCharacter(request, lighting, camera); }
        finally { skinTimer.Stop(); }
    }

    private bool AddCharacter(CharacterRequest request, ShipLighting? lighting, Vector3 camera)
    {
        if (Body(request.Female) is not { } body || SkeletonOf(request.Female) is not { } skeleton || skeleton.PixelsToModel <= 0f)
        {
            return false;
        }
        float k = request.MetresPerPixel / skeleton.PixelsToModel;
        bool lit = lighting?.Active == true;
        Matrix turn = request.Turn;
        if (bones.Length < skeleton.Slots)
        {
            bones = new Matrix[skeleton.Slots];
            light = new Vector3[skeleton.Slots];
            posed = new bool[skeleton.Slots];
        }
        for (int b = 0; b < BoneNames.Length; b++)
        {
            LimbPose pose = request.Limbs[b];
            posed[b] = pose.Valid;
            if (!pose.Valid) { continue; }
            Vector3 centre = skeleton.Centre[b];
            bones[b] = Matrix.CreateTranslation(-centre.X, -centre.Y, skeleton.Spread[b].Z) * Matrix.CreateScale(k) *
                (pose.Dir < 0f ? Matrix.CreateRotationY(MathHelper.Pi) : Matrix.Identity) *
                Matrix.CreateRotationZ(pose.Rotation) *
                Matrix.CreateTranslation(pose.Position.X, pose.Position.Y, request.Depth) * turn;
            if (b == HeadBone && request.HeadTurn is { } headTurn) { bones[b] *= headTurn; }
            light[b] = lit ? BoneLight(lighting!, pose.Position, palette: UseGpu) : Vector3.One;
        }
        // Limbs, clothes and a held item stay within HumanReach of some limb body centre.
        if (request.Cullable && Frustum is not null &&
            !ViewCull.Visible(Frustum, LimbSphere(request.Limbs, request.Depth, turn, HumanReach), ViewCull.Kind.Character))
        {
            return true;
        }
        Array.Clear(foregroundBones);
        for (int side = 0; side < 2; side++)
        {
            if (request.Hands[side] is not { } target || !SolveArm(request, skeleton, k, ArmChains[side], target)) { continue; }
            var chain = ArmChains[side];
            if (request.ReportPalms)
            {
                request.PalmErrors[side] = Vector3.Distance(target.Grip, Vector3.Transform(skeleton.Palm[chain.Hand], bones[chain.Hand]));
            }
            if (request.ForegroundArms)
            {
                foregroundBones[chain.Arm] = foregroundBones[chain.Forearm] = foregroundBones[chain.Hand] = true;
            }
        }
        // Extra bones last, so they follow the IK arms and the head turn.
        PoseExtraBones(skeleton.Extras, e => BoneNames.Length + e, bones, light, posed, severed: null, request.Key,
            new RigInputs(request.LookTarget, request.Hands[0] is not null, request.Hands[1] is not null, request.Talking, request.States, request.Cycle));

        bool hideHair = false, hideFacial = false, hideAllCosmetics = false;
        var items = new List<(Entry Entry, Color Color)>(request.Items.Count);
        foreach ((string item, Color color) in request.Items)
        {
            if (ItemModel(item, request.Female) is not { } entry) { continue; }
            items.Add((entry, color));
            foreach (GlbModel.Mesh mesh in entry.Model.Meshes)
            {
                if (mesh.Flag("hide_other_wearables")) { hideAllCosmetics = true; }
                string types = mesh.Text("hide_wearable_types");
                if (types.Contains("Hair", StringComparison.OrdinalIgnoreCase)) { hideHair = true; }
                if (types.Contains("Beard", StringComparison.OrdinalIgnoreCase) || types.Contains("Moustache", StringComparison.OrdinalIgnoreCase)) { hideFacial = true; }
                if (mesh.Flag("hides_head") && Entry.MainOf(skeleton, mesh) == HeadBone) { request.HiddenLimbs[HeadBone] = true; }
            }
        }

        bool gpu = UseGpu;
        if (gpu) { BeginWideBones(skeleton.Slots, bones, light, posed, severed: null); }
        void Mesh(Entry entry, GlbModel.Mesh mesh, Color tint, Vector2 uvOffset)
        {
            if (gpu) { QueueHumanMesh(entry, mesh, skeleton, request, tint, uvOffset, camera); }
            else { AddMesh(entry, mesh, skeleton, request, tint, uvOffset, camera); }
        }

        // Body: skin tinted, head moved to the character's face tile on the head sheet.
        foreach (GlbModel.Mesh mesh in body.Model.Meshes)
        {
            int bone = Entry.MainOf(skeleton, mesh);
            if (bone < 0 || request.HiddenLimbs[bone]) { continue; }
            Vector2 offset = Vector2.Zero;
            if (bone == HeadBone && mesh.Extras.TryGetValue("sprite_rect", out var rect) && rect.GetArrayLength() == 4 &&
                mesh.Primitives.FirstOrDefault()?.Texture is { } headSheet)
            {
                offset = new Vector2(request.HeadTile.X * rect[2].GetSingle() / headSheet.Width,
                    request.HeadTile.Y * rect[3].GetSingle() / headSheet.Height);
            }
            Mesh(body, mesh, request.Skin, offset);
        }
        foreach ((string type, Point sheet, Color color) in request.Cosmetics)
        {
            if (hideAllCosmetics || type == "Hair" && hideHair || (type is "Beard" or "Moustache") && hideFacial) { continue; }
            if (CosmeticModel(type, request.Female, sheet) is not { } entry) { continue; }
            foreach (GlbModel.Mesh mesh in entry.Model.Meshes)
            {
                if (mesh.Index("sheet_index") == sheet) { Mesh(entry, mesh, color, Vector2.Zero); }
            }
        }
        foreach ((Entry entry, Color color) in items)
        {
            foreach (GlbModel.Mesh mesh in entry.Model.Meshes) { Mesh(entry, mesh, color, Vector2.Zero); }
        }
        foreach (HeldItemDraw held in request.HeldItems) { AddSolid(held.Mesh, held.World, held.Tint, held.Light, held.Foreground, camera, lighting); }
        Characters++;
        return true;
    }

    /// <summary>
    /// Turns a ragdoll facing +X or -X to the given yaw (0 = +X, π/2 = +Z) around a vertical axis.
    /// </summary>
    /// <summary>The view the next characters are queued for (<see cref="ViewCull.For"/>); null draws everything.</summary>
    internal BoundingFrustum? Frustum { get; set; }

    /// <summary>Metres from a limb centre to the farthest point of a human, its clothes or a held gun.</summary>
    private const float HumanReach = 1.6f;

    /// <summary>A sphere around the posed limb centres, grown by <paramref name="reach"/>.</summary>
    private static BoundingSphere LimbSphere(IEnumerable<(Vector2 Position, bool Valid)> limbs, float depth, in Matrix turn, float reach)
    {
        Vector3 sum = Vector3.Zero;
        int count = 0;
        foreach ((Vector2 position, bool valid) in limbs)
        {
            if (!valid) { continue; }
            sum += Vector3.Transform(new Vector3(position, depth), turn);
            count++;
        }
        if (count == 0) { return new BoundingSphere(Vector3.Zero, float.MaxValue); }
        Vector3 centre = sum / count;
        float radius = 0f;
        foreach ((Vector2 position, bool valid) in limbs)
        {
            if (valid) { radius = MathF.Max(radius, Vector3.Distance(centre, Vector3.Transform(new Vector3(position, depth), turn))); }
        }
        return new BoundingSphere(centre, radius + reach);
    }

    private static BoundingSphere LimbSphere(LimbPose[] limbs, float depth, in Matrix turn, float reach) =>
        LimbSphere(limbs.Select(l => (l.Position, l.Valid)), depth, turn, reach);

    internal static Matrix TurnTo(float pivotX, float depth, float direction, float yaw)
    {
        float facing = direction < 0f ? MathHelper.Pi : 0f;
        return Matrix.CreateTranslation(-pivotX, 0f, -depth) * Matrix.CreateRotationY(facing - yaw) *
            Matrix.CreateTranslation(pivotX, 0f, depth);
    }

    /// <summary>
    /// Two-bone IK: the upper arm hangs from the shoulder on the torso, the elbow bends towards the pole, and the
    /// hand's palm lands on the grip. Replaces the arm, forearm and hand bones. The rig's elbows bend about +Z.
    /// </summary>
    private bool SolveArm(CharacterRequest request, Skeleton skeleton, float k, (int Arm, int Forearm, int Hand) chain, HandTarget target)
    {
        (int arm, int forearm, int hand) = chain;
        if (!request.Limbs[0].Valid || !request.Limbs[arm].Valid || !request.Limbs[forearm].Valid || !request.Limbs[hand].Valid) { return false; }
        Vector3 shoulder = Vector3.Transform(skeleton.Head[arm] + skeleton.Spread[arm], bones[0]);
        if (request.ForegroundArms && request.ForegroundShoulders is { } view)
        {
            // The foreground arms share the camera's head reference with the item. This avoids
            // feeding the 2D torso's independent physics rotation into the first-person elbows.
            Vector3 offset = (skeleton.Head[arm] + skeleton.Spread[arm] - skeleton.Centre[HeadBone]) * k;
            Vector3 forward = Vector3.Cross(Vector3.Up, view.Right);
            shoulder = view.Head + forward * offset.X + Vector3.Up * offset.Y + view.Right * offset.Z;
        }
        if (!request.TrackedArms)
        {
            var rest = new VisualConstraints.ClassicPoseMath.Arm(skeleton.Head[arm].Numerics(),
                skeleton.Head[forearm].Numerics(), skeleton.Head[hand].Numerics(), skeleton.Palm[hand].Numerics());
            if (!VisualConstraints.ClassicPoseMath.TrySolveArm(rest, k, shoulder.Numerics(), target.Grip.Numerics(),
                target.Fingers.Numerics(), target.Side.Numerics(), target.Pole.Numerics(), out var pose,
                target.PolePoint?.Numerics())) { return false; }
            bones[arm] = pose.Upper.Xna();
            bones[forearm] = pose.Lower.Xna();
            bones[hand] = pose.Hand.Xna();
            return true;
        }
        float upper = Vector3.Distance(skeleton.Head[arm], skeleton.Head[forearm]) * k;
        float lower = Vector3.Distance(skeleton.Head[forearm], skeleton.Head[hand]) * k;
        float palm = Vector3.Distance(skeleton.Head[hand], skeleton.Palm[hand]) * k;
        if (upper < 1e-4f || lower < 1e-4f) { return false; }

        Vector3 fingers = SafeNormal(target.Fingers, Vector3.UnitX);
        Vector3 wrist = target.Grip - fingers * palm;
        Vector3 toWrist = wrist - shoulder;
        float distance = toWrist.Length();
        Vector3 along = distance > 1e-5f ? toWrist / distance : Vector3.Down;
        if (request.TrackedArms)
        {
            float lift = Math.Clamp(distance / (upper + lower) - 0.7f, 0f, 0.35f);
            shoulder += (along + Vector3.Up * MathF.Max(0f, along.Y)) * (0.10f * lift);
            toWrist = wrist - shoulder;
            distance = toWrist.Length();
            along = SafeNormal(toWrist, along);
        }
        // Leave a little bend at both limits, with a margin proportional to the arm length.
        float margin = MathF.Min(upper, lower) * 0.03f;
        float min = request.TrackedArms ? MathF.Sqrt(upper * upper + lower * lower - 1.8f * upper * lower)
            : MathF.Abs(upper - lower) + margin;
        distance = Math.Clamp(distance, min, upper + lower - margin);
        wrist = shoulder + along * distance;
        float a = (upper * upper - lower * lower + distance * distance) / (2 * distance);
        float h = MathF.Sqrt(MathF.Max(0f, upper * upper - a * a));
        Vector3 pole = target.Pole - along * Vector3.Dot(target.Pole, along);
        if (request.TrackedArms)
        {
            int side = arm == ArmChains[0].Arm ? 0 : 1;
            Vector3 previous = previousVrElbow[side] - along * Vector3.Dot(previousVrElbow[side], along);
            if (previous.LengthSquared() > 1e-5f)
            {
                Vector3 stable = Vector3.Normalize(previous);
                Vector3 desired = SafeNormal(pole, stable);
                if (h < upper * 0.21f || pole.LengthSquared() < 0.02f) { pole = stable; }
                else { pole = SafeNormal(Vector3.Lerp(stable, desired, 0.35f), desired); }
            }
            previousVrElbow[side] = pole;
        }
        pole = SafeNormal(pole, SafeNormal(Vector3.Cross(along, Vector3.UnitZ), Vector3.UnitY));
        Vector3 elbow = shoulder + along * a + pole * h;

        // A flexed elbow pokes out along the pole, so the bend axis is pole x along.
        Vector3 bend = Vector3.Cross(pole, along);
        bones[arm] = Place(skeleton.Head[arm], skeleton.Head[forearm] - skeleton.Head[arm], Vector3.UnitZ, k, shoulder, elbow - shoulder, bend);
        Vector3 forearmSide = request.TrackedArms ? Vector3.Lerp(bend, target.Side, 0.22f) : bend;
        bones[forearm] = Place(skeleton.Head[forearm], skeleton.Head[hand] - skeleton.Head[forearm], Vector3.UnitZ, k, elbow, wrist - elbow, forearmSide);
        bones[hand] = Place(skeleton.Head[hand], skeleton.Palm[hand] - skeleton.Head[hand], Vector3.UnitZ, k, wrist, fingers, target.Side);
        if (request.TrackedArms)
        {
            Vector3 axis = Vector3.Normalize(elbow - wrist);
            Matrix? tracked = arm == ArmChains[0].Arm ? VrIntegration.State.LeftHand : VrIntegration.State.RightHand;
            Vector3 up = tracked?.Up ?? Vector3.Up;
            Vector3 normal = SafeNormal(up - axis * Vector3.Dot(up, axis), SafeNormal(Vector3.Cross(axis, forearmSide), Vector3.Up));
            Matrix sleeve = Matrix.CreateWorld(wrist + (elbow - wrist) * 0.55f, axis, normal);
            var arms = VrIntegration.Forearms;
            VrIntegration.Forearms = arm == ArmChains[0].Arm ? (sleeve, arms.Right) : (arms.Left, sleeve);
        }
        return true;
    }

    /// <summary>
    /// A bone matrix that puts the model joint <paramref name="head"/> at <paramref name="at"/>, turns the model
    /// direction <paramref name="modelAlong"/> onto <paramref name="along"/>, and the model side axis onto <paramref name="side"/>.
    /// </summary>
    private static Matrix Place(Vector3 head, Vector3 modelAlong, Vector3 modelSide, float k, Vector3 at, Vector3 along, Vector3 side) =>
        Matrix.CreateTranslation(-head) * Matrix.CreateScale(k) *
        Matrix.Transpose(Frame(modelAlong, modelSide)) * Frame(along, side) * Matrix.CreateTranslation(at);

    /// <summary>Orthonormal rotation whose rows are x (along), y = z x x, z (side made perpendicular to x).</summary>
    internal static Matrix Frame(Vector3 along, Vector3 side)
    {
        Vector3 x = SafeNormal(along, Vector3.UnitX);
        Vector3 z = SafeNormal(side - x * Vector3.Dot(side, x), SafeNormal(Vector3.Cross(x, Vector3.UnitY), Vector3.UnitZ));
        Vector3 y = Vector3.Cross(z, x);
        return new Matrix(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f);
    }

    internal static Vector3 SafeNormal(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-10f ? Vector3.Normalize(value) : fallback;

    /// <summary>
    /// Queues a textured solid, shaded like the body. Its see-through triangles (<see cref="ItemMesh.GlassFrom"/>)
    /// join the glass, drawn blended back to front, when a camera is given and it is not in the foreground.
    /// </summary>
    /// <summary>
    /// Shaded vertices of static solids (the ammo boxes in racks and shelves), keyed by everything that shapes them: the
    /// mesh, its placement, tint and light (quantised to the vertex colour's 8 bits). A rack that hasn't changed reuses
    /// last frame's vertices instead of transforming and shading every one again. Entries unused for a while are dropped.
    /// </summary>
    private readonly Dictionary<(ItemMesh Mesh, Matrix World, Color Color, int Light), (VertexPositionColorTexture[] Vertices, int Frame)> solidCache = [];
    private int solidFrame;
    private const int SolidCacheLife = 300;

    /// <summary>For <c>:3d memory</c>: cached static solids and their vertex bytes; uploaded GPU primitives.</summary>
    internal (int Solids, long SolidBytes, int GpuPrimitives) CacheSize() =>
        (solidCache.Count, solidCache.Values.Sum(entry => (long)entry.Vertices.Length * 24), gpuPrimitives.Count);

    /// <summary><c>:3d solidcache on|off</c>: reuse static solids' shaded vertices (on by default).</summary>
    internal static bool SolidCacheEnabled { get; set; } = true;

    private void AgeSolidCache()
    {
        solidFrame++;
        if (solidFrame % SolidCacheLife != 0 || solidCache.Count == 0) { return; }
        foreach (var key in solidCache.Where(entry => solidFrame - entry.Value.Frame > SolidCacheLife).Select(entry => entry.Key).ToList())
        {
            solidCache.Remove(key);
        }
    }

    internal void AddSolid(ItemMesh mesh, Matrix world, Color color, Vector3 light, bool inForeground = false, Vector3? camera = null,
        ShipLighting? lighting = null, bool cacheStatic = false)
    {
        if (mesh.Texture.IsDisposed) { return; }
        // Static, lit by one value, no glass sorting: the result depends only on the key.
        if (cacheStatic && SolidCacheEnabled && lighting is null && !inForeground && !camera.HasValue)
        {
            Vector3 q = Vector3.Clamp(light, Vector3.Zero, new Vector3(4f)) * 63.75f;
            int lightKey = ((int)MathF.Round(q.X) << 20) | ((int)MathF.Round(q.Y) << 10) | (int)MathF.Round(q.Z);
            // The position is the item's minus the moving submarine's: round away float jitter (a millimetre).
            Matrix keyWorld = world;
            keyWorld.Translation = new Vector3(MathF.Round(world.M41 * 1000f), MathF.Round(world.M42 * 1000f), MathF.Round(world.M43 * 1000f));
            var key = (mesh, keyWorld, color, lightKey);
            if (!solidCache.TryGetValue(key, out var cached))
            {
                var vertices = new VertexPositionColorTexture[mesh.Triangles.Length];
                Vector4 shadeTint = color.ToVector4();
                for (int i = 0; i < vertices.Length; i++)
                {
                    ItemMesh.Vertex vertex = mesh.Triangles[i];
                    Vector3 normal = Vector3.TransformNormal(vertex.Normal, world);
                    bool hasNormal = normal.LengthSquared() > 1e-12f;
                    if (hasNormal) { normal = Vector3.Normalize(normal); }
                    float facing = hasNormal ? Vector3.Dot(normal, LightDirection) : 0.5f;
                    float shape = 0.72f + 0.28f * Math.Clamp(facing, 0f, 1f);
                    Vector3 rgb = new Vector3(shadeTint.X, shadeTint.Y, shadeTint.Z) * (light * shape);
                    vertices[i] = new VertexPositionColorTexture(Vector3.Transform(vertex.Position, world),
                        new Color(new Vector4(rgb, shadeTint.W)), vertex.Uv);
                }
                cached = (vertices, solidFrame);
            }
            solidCache[key] = (cached.Vertices, solidFrame);
            if (!opaque.TryGetValue(mesh.Texture, out List<VertexPositionColorTexture>? cachedGroup))
            {
                cachedGroup = [];
                opaque.Add(mesh.Texture, cachedGroup);
            }
            cachedGroup.AddRange(cached.Vertices);
            Triangles += mesh.Triangles.Length / 3;
            return;
        }
        // Lit per vertex when lighting is on: the stock map where each vertex sits and the 3D lights (lamps,
        // flashlights) on the side its normal faces, so a dropped or held item is shaded by the room around it
        // instead of taking one flat value at its centre.
        bool perVertex = lighting?.Active == true;
        if (perVertex) { lighting!.Items.Near(WorldBox(mesh, world), solidLights); }
        Dictionary<Texture2D, List<VertexPositionColorTexture>> target = inForeground ? foreground : opaque;
        if (!target.TryGetValue(mesh.Texture, out List<VertexPositionColorTexture>? group))
        {
            group = [];
            target.Add(mesh.Texture, group);
        }
        Vector4 tint = color.ToVector4();
        int glassFrom = !inForeground && camera.HasValue ? Math.Min(mesh.GlassFrom, mesh.Triangles.Length) : mesh.Triangles.Length;
        VertexPositionColorTexture Shade(ItemMesh.Vertex vertex)
        {
            Vector3 normal = Vector3.TransformNormal(vertex.Normal, world);
            bool hasNormal = normal.LengthSquared() > 1e-12f;
            if (hasNormal) { normal = Vector3.Normalize(normal); }
            float facing = hasNormal ? Vector3.Dot(normal, LightDirection) : 0.5f;
            float shape = 0.72f + 0.28f * Math.Clamp(facing, 0f, 1f);
            Vector3 position = Vector3.Transform(vertex.Position, world);
            Vector3 lit = perVertex ? lighting!.SampleSolid(position, normal, solidLights, shape) : light * shape;
            Vector3 rgb = new Vector3(tint.X, tint.Y, tint.Z) * lit;
            return new VertexPositionColorTexture(position, new Color(new Vector4(rgb, tint.W)), vertex.Uv);
        }
        for (int i = 0; i < glassFrom; i++) { group.Add(Shade(mesh.Triangles[i])); }
        if (glassFrom < mesh.Triangles.Length)
        {
            var triangles = new VertexPositionColorTexture[mesh.Triangles.Length - glassFrom];
            Vector3 centre = Vector3.Zero;
            for (int i = 0; i < triangles.Length; i++)
            {
                triangles[i] = Shade(mesh.Triangles[glassFrom + i]);
                centre += triangles[i].Position;
            }
            glass.Add((mesh.Texture, triangles, Vector3.DistanceSquared(centre / triangles.Length, camera!.Value)));
        }
        Triangles += mesh.Triangles.Length / 3;
    }

    private readonly List<ItemLights.Light> solidLights = [];

    private static BoundingBox WorldBox(ItemMesh mesh, Matrix world)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = Vector3.Transform(new Vector3((i & 1) == 0 ? mesh.Min.X : mesh.Max.X,
                (i & 2) == 0 ? mesh.Min.Y : mesh.Max.Y, (i & 4) == 0 ? mesh.Min.Z : mesh.Max.Z), world);
            min = Vector3.Min(min, corner);
            max = Vector3.Max(max, corner);
        }
        return new BoundingBox(min, max);
    }

    private void AddMesh(Entry entry, GlbModel.Mesh mesh, Skeleton skeleton, CharacterRequest request, Color tint, Vector2 uvOffset, Vector3 camera)
    {
        int main = Entry.MainOf(skeleton, mesh);
        int[] slots = entry.SlotsOf(skeleton);
        if (main < 0 || !request.Limbs[main].Valid || request.HidesPart(main)) { return; }
        // A prosthetic's pieces (extra prosthetic=1) show only on the limbs it replaces; everything else only on the others.
        if (request.ReplacedLimbs[main] != mesh.Flag("prosthetic")) { return; }
        foreach (GlbModel.Primitive primitive in mesh.Primitives)
        {
            int count = primitive.Positions.Length;
            if (scratchPositions.Length < count)
            {
                scratchPositions = new Vector3[count];
                scratchColors = new Color[count];
            }
            Vector3[] position = scratchPositions;
            Color[] color = scratchColors;
            Vector4 baseColor = tint.ToVector4() * primitive.BaseColor.ToVector4();
            for (int i = 0; i < count; i++)
            {
                Vector3 p = Vector3.Zero, n = Vector3.Zero, shade = Vector3.Zero;
                for (int w = 0; w < 4; w++)
                {
                    float weight = primitive.Weights[i * 4 + w];
                    if (weight <= 0f) { continue; }
                    int joint = primitive.Joints[i * 4 + w];
                    int bone = joint < slots.Length ? slots[joint] : -1;
                    if (bone < 0 || !posed[bone]) { bone = main; }
                    p += Vector3.Transform(primitive.Positions[i], bones[bone]) * weight;
                    n += Vector3.TransformNormal(primitive.Normals[i], bones[bone]) * weight;
                    shade += light[bone] * weight;
                }
                position[i] = p;
                float facing = n.LengthSquared() > 1e-12f ? Vector3.Dot(Vector3.Normalize(n), LightDirection) : 0.5f;
                Vector3 rgb = new Vector3(baseColor.X, baseColor.Y, baseColor.Z) * shade * (0.72f + 0.28f * Math.Clamp(facing, 0f, 1f));
                color[i] = new Color(new Vector4(rgb, baseColor.W));
            }

            Texture2D texture = primitive.Texture ?? white;
            int[] index = primitive.Indices;
            if (primitive.Mode == GlbModel.AlphaMode.Blend)
            {
                var triangles = new VertexPositionColorTexture[index.Length];
                Vector3 centre = Vector3.Zero;
                for (int t = 0; t < index.Length; t++)
                {
                    int v = index[t];
                    triangles[t] = new VertexPositionColorTexture(position[v], color[v], primitive.Uvs[v] + uvOffset);
                    centre += position[v];
                }
                glass.Add((texture, triangles, Vector3.DistanceSquared(centre / Math.Max(index.Length, 1), camera)));
            }
            else
            {
                Dictionary<Texture2D, List<VertexPositionColorTexture>> target = foregroundBones[main] ? foreground : opaque;
                if (!target.TryGetValue(texture, out List<VertexPositionColorTexture>? group))
                {
                    group = [];
                    target.Add(texture, group);
                }
                for (int t = 0; t < index.Length; t++)
                {
                    int v = index[t];
                    group.Add(new VertexPositionColorTexture(position[v], color[v], primitive.Uvs[v] + uvOffset));
                }
            }
            Triangles += index.Length / 3;
        }
    }

    /// <summary>
    /// Draws the queued characters: cut-out pieces first, then glass back to front. With
    /// <paramref name="includeGlass"/> false the glass waits for <see cref="DrawGlass"/>, so it can go after the
    /// props and windows: glass writes no depth, and anything opaque drawn after it would paint over it.
    /// </summary>
    internal void Draw(AlphaTestEffect effect, bool lightingActive, bool includeGlass = true)
    {
        DrawOpaque(effect, lightingActive);
        if (includeGlass) { DrawGlass(effect, lightingActive); }
    }

    /// <summary>The queued glass (visors, see-through item panels), blended back to front over the depth buffer.</summary>
    internal void DrawGlass(AlphaTestEffect effect, bool lightingActive)
    {
        if (gpuGlass.Count == 0 && glass.Count == 0) { return; }
        submitTimer.Start();
        effect.World = Matrix.Identity;
        Vector3 diffuse = lightingActive ? new Vector3(2f) : Vector3.One;
        effect.DiffuseColor = diffuse;
        effect.VertexColorEnabled = true;
        int reference = effect.ReferenceAlpha;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        try
        {
            if (gpuGlass.Count > 0)
            {
                gpuGlass.Sort((a, b) => b.Distance.CompareTo(a.Distance));
                graphics.BlendState = BlendState.NonPremultiplied;
                graphics.DepthStencilState = DepthStencilState.DepthRead;
                SubmitGpu(gpuGlass, effect, diffuse, 0);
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
            submitTimer.Stop();
        }
    }

    private void DrawOpaque(AlphaTestEffect effect, bool lightingActive)
    {
        submitTimer.Start();
        effect.World = Matrix.Identity;
        Vector3 diffuse = lightingActive ? new Vector3(2f) : Vector3.One;
        effect.DiffuseColor = diffuse;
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
            SubmitGpu(gpuOpaque, effect, diffuse, reference);
            SubmitGpuLights(gpuOpaque, effect, reference);
        }
        finally
        {
            effect.ReferenceAlpha = reference;
            effect.VertexColorEnabled = false;
            graphics.BlendState = BlendState.Opaque;
            graphics.DepthStencilState = DepthStencilState.Default;
            submitTimer.Stop();
        }
    }

    /// <summary>
    /// First person: the local arms and held items, over everything already drawn (the depth buffer is cleared
    /// first), so a gun never sinks into a wall.
    /// </summary>
    internal void DrawForeground(AlphaTestEffect effect, bool lightingActive)
    {
        if (gpuForeground.Count == 0 && !foreground.Values.Any(group => group.Count > 0)) { return; }
        submitTimer.Start();
        graphics.Clear(ClearOptions.DepthBuffer, Color.Black, 1f, 0);
        effect.World = Matrix.Identity;
        Vector3 diffuse = lightingActive ? new Vector3(2f) : Vector3.One;
        effect.DiffuseColor = diffuse;
        effect.VertexColorEnabled = true;
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        graphics.BlendState = BlendState.Opaque;
        graphics.DepthStencilState = DepthStencilState.Default;
        try
        {
            foreach ((Texture2D texture, List<VertexPositionColorTexture> group) in foreground)
            {
                if (group.Count == 0 || texture.IsDisposed) { continue; }
                Submit(effect, texture, group.Count, group.CopyTo);
            }
            SubmitGpu(gpuForeground, effect, diffuse, effect.ReferenceAlpha);
            SubmitGpuLights(gpuForeground, effect, effect.ReferenceAlpha);
        }
        finally
        {
            effect.VertexColorEnabled = false;
            submitTimer.Stop();
        }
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
        $"3D characters: {Characters} drawn, {Triangles} triangles, {cache.Count(p => p.Value is not null)} models loaded from {root}" +
        (LastError is null ? "." : $". Last load error: {LastError}") + DescribeCreatures() + DescribeRigs() + DescribeLods() + DescribeSkinning();

    public void Dispose()
    {
        cache.Clear();
        cosmetics.Clear();
        foreach (Creature? creature in creatures.Values)
        {
            if (creature is null) { continue; }
            creature.Model.Dispose();
            foreach (Level level in creature.Levels.Skip(1)) { level.Model.Dispose(); }
        }
        creatures.Clear();
        buffer?.Dispose();
        DisposeGpu();
        textures.Dispose();
        white.Dispose();
    }
}
