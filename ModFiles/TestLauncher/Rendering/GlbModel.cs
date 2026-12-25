using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Minimal reader for the .glb files written by Blender: the skinned characters
/// (<c>ModFiles/Models/Characters/export_human_rigged.py</c>) and the static ship props
/// (<c>ModFiles/Models/Props</c>). It reads one skin (if any), the mesh nodes with their extras, and
/// per primitive: positions, normals, UVs, up to four joint weights, indices and a material (base
/// colour texture or factor, alpha mode, whether it is emissive). Node transforms are ignored: both
/// exporters keep every node at the identity.
/// </summary>
internal sealed class GlbModel : IDisposable
{
    internal enum AlphaMode { Opaque, Mask, Blend }

    internal sealed class Primitive
    {
        internal required Vector3[] Positions { get; init; }
        internal required Vector3[] Normals { get; init; }
        internal required Vector2[] Uvs { get; init; }
        /// <summary>Four bone indices per vertex (into <see cref="JointNames"/>).</summary>
        internal required byte[] Joints { get; init; }
        internal required float[] Weights { get; init; }
        internal required int[] Indices { get; init; }
        internal Texture2D? Texture { get; init; }
        internal Color BaseColor { get; init; } = Color.White;
        internal AlphaMode Mode { get; init; }
        /// <summary>The material emits light (an emissive texture or a non-zero emissive factor).</summary>
        internal bool Emissive { get; init; }
    }

    internal sealed class Mesh
    {
        internal required string Name { get; init; }
        internal Matrix NodeRest { get; init; } = Matrix.Identity;
        internal (string Target, Matrix Frame)[] Anchors { get; init; } = [];
        internal required IReadOnlyDictionary<string, JsonElement> Extras { get; init; }
        internal required List<Primitive> Primitives { get; init; }

        internal string Text(string key) =>
            Extras.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

        internal bool Flag(string key) =>
            Extras.TryGetValue(key, out JsonElement value) && value.ValueKind is JsonValueKind.True ||
            Extras.TryGetValue(key, out value) && value.ValueKind == JsonValueKind.Number && value.GetDouble() != 0d;

        internal Point? Index(string key) =>
            Extras.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= 2
                ? new Point(value[0].GetInt32(), value[1].GetInt32()) : null;

        /// <summary>Limb (bone) the piece is worn on.</summary>
        internal string Limb => Text("rig_limb") is { Length: > 0 } rig ? rig : Text("limb_type") is { Length: > 0 } t ? t : Text("limb");
    }

    internal string[] JointNames { get; private init; } = [];
    /// <summary>Rest (bind) position of each joint's head in model space: the limb's pivot.</summary>
    internal Vector3[] JointHeads { get; private init; } = [];
    /// <summary>Each joint's nearest ancestor that is also a skin joint, as an index into <see cref="JointNames"/>; -1 for none.</summary>
    internal int[] JointParents { get; private init; } = [];
    /// <summary>
    /// Each joint's skinning matrix in the pose the file was exported in: inverse bind times the joint's node world
    /// transform. Identity for a file exported in its rest pose. Extra bones keep this pose relative to their driven
    /// ancestor (docs/custom-rigs.md).
    /// </summary>
    internal Matrix[] JointPoses { get; private init; } = [];
    /// <summary>Each joint node's glTF extras (Blender bone custom properties), such as <c>b3d_driver</c>.</summary>
    internal IReadOnlyDictionary<string, JsonElement>[] JointExtras { get; private init; } = [];
    /// <summary>Each joint's inverse bind matrix (model space to the joint's bind space).</summary>
    internal Matrix[] JointInverseBinds { get; private init; } = [];
    /// <summary>Each joint node's own transform relative to its parent node, as exported.</summary>
    internal Matrix[] JointLocals { get; private init; } = [];

    /// <summary>One animated property of one skin joint: key times (seconds) and values (3 or 4 floats a key).</summary>
    internal sealed record Track(int Joint, string Path, float[] Times, float[] Values, int Width, bool Step);

    /// <summary>The file's animations that move skin joints, by name: Blender actions (custom-rig poses and clips).</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<Track>> Animations { get; private init; } =
        new Dictionary<string, IReadOnlyList<Track>>();
    internal List<Mesh> Meshes { get; } = [];
    private readonly List<Texture2D> textures = [];

    /// <summary>Owns identical embedded textures shared by models loaded for the same renderer.</summary>
    internal sealed class TextureCache : IDisposable
    {
        private readonly Dictionary<string, Texture2D> byHash = [];

        internal Texture2D Get(GraphicsDevice graphics, ReadOnlySpan<byte> data)
        {
            string hash = Convert.ToHexString(SHA256.HashData(data));
            if (byHash.TryGetValue(hash, out Texture2D? texture)) { return texture; }
            texture = TextureCompression.Load(graphics, data.ToArray());
            byHash.Add(hash, texture);
            return texture;
        }

        private readonly Dictionary<(Texture2D, Vector3), Texture2D> tinted = [];

        /// <summary>A copy of <paramref name="source"/> multiplied by a mod's tint, shared like the images.</summary>
        internal Texture2D Tinted(GraphicsDevice graphics, Texture2D source, Vector3 tint)
        {
            if (tinted.TryGetValue((source, tint), out Texture2D? texture)) { return texture; }
            return tinted[(source, tint)] = TintCopy(graphics, source, tint);
        }

        public void Dispose()
        {
            foreach (Texture2D texture in byHash.Values) { texture.Dispose(); }
            foreach (Texture2D texture in tinted.Values) { texture.Dispose(); }
            byHash.Clear();
            tinted.Clear();
        }
    }

    /// <summary>A new texture with each pixel's colour multiplied by <paramref name="tint"/> (alpha kept).</summary>
    private static Texture2D TintCopy(GraphicsDevice graphics, Texture2D source, Vector3 tint)
    {
        Color[] pixels = TextureCompression.ReadColors(source) ?? throw new NotSupportedException($"Can't tint a {source.Format} texture.");
        for (int i = 0; i < pixels.Length; i++)
        {
            Color p = pixels[i];
            pixels[i] = new Color((byte)Math.Clamp(p.R * tint.X, 0f, 255f), (byte)Math.Clamp(p.G * tint.Y, 0f, 255f),
                (byte)Math.Clamp(p.B * tint.Z, 0f, 255f), p.A);
        }
        var copy = new Texture2D(graphics, source.Width, source.Height, false, SurfaceFormat.Color);
        copy.SetData(pixels);
        return TextureCompression.Enabled ? TextureCompression.Compress(graphics, copy) : copy;
    }

    public void Dispose()
    {
        foreach (Texture2D texture in textures) { texture.Dispose(); }
        textures.Clear();
    }

    private static Matrix[] RestTransforms(JsonElement nodes, int[] parents, Matrix[]? locals = null)
    {
        int count = nodes.GetArrayLength();
        var local = new Matrix[count];
        for (int i = 0; i < count; i++)
        {
            var node = nodes[i];
            if (node.TryGetProperty("children",out var children))
                foreach (var child in children.EnumerateArray()) { parents[child.GetInt32()] = i; }
            if (node.TryGetProperty("matrix",out var matrix))
            {
                float[] a = matrix.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                local[i] = new Matrix(a[0],a[1],a[2],a[3],a[4],a[5],a[6],a[7],a[8],a[9],a[10],a[11],a[12],a[13],a[14],a[15]);
                continue;
            }
            Vector3 Vector(string key, Vector3 fallback) => node.TryGetProperty(key,out var v)
                ? new Vector3(v[0].GetSingle(),v[1].GetSingle(),v[2].GetSingle()) : fallback;
            Quaternion rotation = node.TryGetProperty("rotation",out var q)
                ? new Quaternion(q[0].GetSingle(),q[1].GetSingle(),q[2].GetSingle(),q[3].GetSingle()) : Quaternion.Identity;
            local[i] = Matrix.CreateScale(Vector("scale",Vector3.One)) * Matrix.CreateFromQuaternion(rotation) *
                       Matrix.CreateTranslation(Vector("translation",Vector3.Zero));
        }
        if (locals is not null) { Array.Copy(local, locals, count); }
        var result = (Matrix[])local.Clone();
        for (int i=0; i<count; i++)
        {
            int depth = 0;
            for (int parent = parents[i]; parent >= 0; parent = parents[parent])
            {
                if (++depth >= count) { throw new InvalidDataException("Circular GLB node hierarchy."); }
                result[i] *= local[parent];
            }
        }
        return result;
    }

    internal static GlbModel Load(GraphicsDevice graphics, string path, TextureCache? sharedTextures = null, bool propNodes = false)
    {
        byte[] file = File.ReadAllBytes(path);
        if (file.Length < 20 || BitConverter.ToUInt32(file, 0) != 0x46546C67) { throw new InvalidDataException($"{path} is not a GLB file."); }
        int jsonLength = BitConverter.ToInt32(file, 12);
        using JsonDocument document = JsonDocument.Parse(new ReadOnlyMemory<byte>(file, 20, jsonLength));
        JsonElement root = document.RootElement;
        int binStart = 20 + jsonLength + 8;
        var binary = new ReadOnlyMemory<byte>(file, binStart, file.Length - binStart);

        JsonElement nodes = root.GetProperty("nodes");
        var parents = propNodes ? Enumerable.Repeat(-1,nodes.GetArrayLength()).ToArray() : [];
        Matrix[]? rest = propNodes ? RestTransforms(nodes,parents) : null;
        IEnumerable<(string,Matrix)> Anchors(int index)
        {
            if (rest == null) { yield break; }
            for (int p = parents[index]; p >= 0; p = parents[p])
            {
                JsonElement parent = nodes[p];
                if (parent.TryGetProperty("mesh",out _)) { continue; }
                string? id = parent.TryGetProperty("name",out var name) ? name.GetString() : null;
                if (parent.TryGetProperty("extras",out var extras) && extras.ValueKind == JsonValueKind.Object &&
                    (extras.TryGetProperty("b3d_attachment_id",out var stable) || extras.TryGetProperty("attachmentId",out stable)) &&
                    stable.ValueKind == JsonValueKind.String) { id = stable.GetString(); }
                if (!string.IsNullOrEmpty(id)) { yield return ("attachment:" + id,rest[p]); }
            }
        }
        JsonElement accessors = root.GetProperty("accessors");
        JsonElement views = root.GetProperty("bufferViews");

        ReadOnlySpan<byte> View(int index, out int stride)
        {
            JsonElement view = views[index];
            int offset = view.TryGetProperty("byteOffset", out JsonElement o) ? o.GetInt32() : 0;
            stride = view.TryGetProperty("byteStride", out JsonElement s) ? s.GetInt32() : 0;
            return binary.Span.Slice(offset, view.GetProperty("byteLength").GetInt32());
        }

        float[] Floats(int accessor, out int width)
        {
            JsonElement a = accessors[accessor];
            width = a.GetProperty("type").GetString() switch
            {
                "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16,
                var t => throw new InvalidDataException($"Unsupported accessor type {t}."),
            };
            int count = a.GetProperty("count").GetInt32();
            int component = a.GetProperty("componentType").GetInt32();
            bool normalized = a.TryGetProperty("normalized", out JsonElement n) && n.GetBoolean();
            int size = component switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException($"Component {component}.") };
            ReadOnlySpan<byte> data = View(a.GetProperty("bufferView").GetInt32(), out int stride);
            int start = a.TryGetProperty("byteOffset", out JsonElement bo) ? bo.GetInt32() : 0;
            if (stride == 0) { stride = size * width; }
            var result = new float[count * width];
            for (int i = 0; i < count; i++)
            {
                for (int c = 0; c < width; c++)
                {
                    ReadOnlySpan<byte> at = data[(start + i * stride + c * size)..];
                    float value = component switch
                    {
                        5126 => BitConverter.ToSingle(at),
                        5125 => BitConverter.ToUInt32(at),
                        5123 => normalized ? BitConverter.ToUInt16(at) / 65535f : BitConverter.ToUInt16(at),
                        5122 => normalized ? Math.Max(BitConverter.ToInt16(at) / 32767f, -1f) : BitConverter.ToInt16(at),
                        5121 => normalized ? at[0] / 255f : at[0],
                        _ => normalized ? Math.Max((sbyte)at[0] / 127f, -1f) : (sbyte)at[0],
                    };
                    result[i * width + c] = value;
                }
            }
            return result;
        }

        // Textures: embedded images, decoded once.
        var images = new Dictionary<int, Texture2D>();
        Texture2D? Image(int textureIndex)
        {
            int source = root.GetProperty("textures")[textureIndex].GetProperty("source").GetInt32();
            if (images.TryGetValue(source, out Texture2D? cached)) { return cached; }
            JsonElement image = root.GetProperty("images")[source];
            if (!image.TryGetProperty("bufferView", out JsonElement bv)) { return null; }
            ReadOnlySpan<byte> data = View(bv.GetInt32(), out _);
            Texture2D texture;
            if (sharedTextures is not null) { texture = sharedTextures.Get(graphics, data); }
            else
            {
                texture = TextureCompression.Load(graphics, data.ToArray());
            }
            images[source] = texture;
            return texture;
        }

        // Skin: joint names, bind positions, hierarchy and exported pose.
        string[] jointNames = [];
        Vector3[] heads = [];
        int[] jointParents = [];
        Matrix[] jointPoses = [];
        IReadOnlyDictionary<string, JsonElement>[] jointExtras = [];
        Matrix[] jointInverseBinds = [], jointLocals = [];
        var animations = new Dictionary<string, IReadOnlyList<Track>>(StringComparer.Ordinal);
        if (root.TryGetProperty("skins", out JsonElement skins) && skins.GetArrayLength() > 0)
        {
            JsonElement skin = skins[0];
            JsonElement joints = skin.GetProperty("joints");
            jointNames = new string[joints.GetArrayLength()];
            heads = new Vector3[jointNames.Length];
            jointParents = new int[jointNames.Length];
            jointPoses = new Matrix[jointNames.Length];
            jointExtras = new IReadOnlyDictionary<string, JsonElement>[jointNames.Length];
            int[] nodeParents = Enumerable.Repeat(-1, nodes.GetArrayLength()).ToArray();
            var nodeLocals = new Matrix[nodes.GetArrayLength()];
            Matrix[] world = RestTransforms(nodes, nodeParents, nodeLocals);
            jointInverseBinds = new Matrix[jointNames.Length];
            jointLocals = new Matrix[jointNames.Length];
            var jointOfNode = new Dictionary<int, int>();
            for (int j = 0; j < jointNames.Length; j++) { jointOfNode[joints[j].GetInt32()] = j; }
            float[] inverse = Floats(skin.GetProperty("inverseBindMatrices").GetInt32(), out _);
            for (int j = 0; j < jointNames.Length; j++)
            {
                int node = joints[j].GetInt32();
                jointNames[j] = nodes[node].GetProperty("name").GetString() ?? "";
                var boneExtras = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                if (nodes[node].TryGetProperty("extras", out JsonElement je) && je.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty property in je.EnumerateObject()) { boneExtras[property.Name] = property.Value.Clone(); }
                }
                jointExtras[j] = boneExtras;
                // glTF matrices are column-major, which is XNA's row-vector layout read row by row.
                var m = new Matrix(
                    inverse[j * 16 + 0], inverse[j * 16 + 1], inverse[j * 16 + 2], inverse[j * 16 + 3],
                    inverse[j * 16 + 4], inverse[j * 16 + 5], inverse[j * 16 + 6], inverse[j * 16 + 7],
                    inverse[j * 16 + 8], inverse[j * 16 + 9], inverse[j * 16 + 10], inverse[j * 16 + 11],
                    inverse[j * 16 + 12], inverse[j * 16 + 13], inverse[j * 16 + 14], inverse[j * 16 + 15]);
                heads[j] = Matrix.Invert(m).Translation;
                jointPoses[j] = m * world[node];
                jointInverseBinds[j] = m;
                jointLocals[j] = nodeLocals[node];
                jointParents[j] = -1;
                for (int p = nodeParents[node]; p >= 0; p = nodeParents[p])
                {
                    if (jointOfNode.TryGetValue(p, out int parent)) { jointParents[j] = parent; break; }
                }
            }
        }

        if (jointNames.Length > 0 && root.TryGetProperty("animations", out JsonElement anims) && skins.GetArrayLength() > 0)
        {
            var jointOfNode = new Dictionary<int, int>();
            JsonElement skinJoints = skins[0].GetProperty("joints");
            for (int j = 0; j < skinJoints.GetArrayLength(); j++) { jointOfNode[skinJoints[j].GetInt32()] = j; }
            int unnamed = 0;
            foreach (JsonElement animation in anims.EnumerateArray())
            {
                string name = animation.TryGetProperty("name", out JsonElement an) && an.GetString() is { Length: > 0 } n ? n : $"animation{unnamed}";
                unnamed++;
                JsonElement samplers = animation.GetProperty("samplers");
                var tracks = new List<Track>();
                foreach (JsonElement channel in animation.GetProperty("channels").EnumerateArray())
                {
                    JsonElement target = channel.GetProperty("target");
                    if (!target.TryGetProperty("node", out JsonElement tn) || !jointOfNode.TryGetValue(tn.GetInt32(), out int joint)) { continue; }
                    string property = target.GetProperty("path").GetString() ?? "";
                    if (property is not ("translation" or "rotation" or "scale")) { continue; }
                    JsonElement sampler = samplers[channel.GetProperty("sampler").GetInt32()];
                    string interpolation = sampler.TryGetProperty("interpolation", out JsonElement ip) ? ip.GetString() ?? "LINEAR" : "LINEAR";
                    float[] times = Floats(sampler.GetProperty("input").GetInt32(), out _);
                    float[] values = Floats(sampler.GetProperty("output").GetInt32(), out int width);
                    if (interpolation == "CUBICSPLINE")
                    {
                        // Keep the values and drop the tangents (in-tangent, value, out-tangent per key).
                        var kept = new float[times.Length * width];
                        for (int k = 0; k < times.Length; k++) { Array.Copy(values, (k * 3 + 1) * width, kept, k * width, width); }
                        values = kept;
                    }
                    if (times.Length == 0 || values.Length < times.Length * width) { continue; }
                    tracks.Add(new Track(joint, property, times, values, width, interpolation == "STEP"));
                }
                if (tracks.Count > 0) { animations[name] = tracks; }
            }
        }

        var model = new GlbModel { JointNames = jointNames, JointHeads = heads, JointParents = jointParents, JointPoses = jointPoses,
            JointExtras = jointExtras, JointInverseBinds = jointInverseBinds, JointLocals = jointLocals, Animations = animations };
        JsonElement meshes = root.GetProperty("meshes");
        JsonElement materials = root.TryGetProperty("materials", out JsonElement mats) ? mats : default;

        // Texture overrides from mods (docs/extending.md, "Textures"): one lookup per material.
        string modelKey = ModelSources.ModelKey(path);
        var overrides = new Dictionary<int, (Texture2D? Texture, Vector3? Tint)>();
        var overrideImages = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        (Texture2D? Texture, Vector3? Tint) Override(int index, JsonElement material)
        {
            if (overrides.TryGetValue(index, out var known)) { return known; }
            string name = material.TryGetProperty("name", out JsonElement mn) && mn.GetString() is { Length: > 0 } n ? n : $"material{index}";
            Texture2D? replaced = null;
            Vector3? tint = null;
            if (ModelSources.Texture(modelKey, name) is { } found)
            {
                tint = found.Tint;
                if (found.Path is { } file && !overrideImages.TryGetValue(file, out replaced))
                {
                    try
                    {
                        byte[] data = File.ReadAllBytes(file);
                        if (sharedTextures is not null) { replaced = sharedTextures.Get(graphics, data); }
                        else
                        {
                            replaced = TextureCompression.Load(graphics, data);
                            model.textures.Add(replaced);
                        }
                        overrideImages[file] = replaced;
                    }
                    catch (Exception error)
                    {
                        ModelSources.ReportProblem($"{found.Origin}: texture {file} for {modelKey} material {name} could not be read. {error.GetBaseException().Message}");
                        replaced = null;
                    }
                }
            }
            return overrides[index] = (replaced, tint);
        }
        var tinted = new Dictionary<(Texture2D, Vector3), Texture2D>();
        Texture2D Tinted(Texture2D source, Vector3 tint)
        {
            if (tinted.TryGetValue((source, tint), out Texture2D? done)) { return done; }
            Texture2D result = sharedTextures?.Tinted(graphics, source, tint) ?? TintCopy(graphics, source, tint);
            if (sharedTextures is null) { model.textures.Add(result); }
            return tinted[(source, tint)] = result;
        }
        int nodeIndex = -1;
        foreach (JsonElement node in nodes.EnumerateArray())
        {
            nodeIndex++;
            if (!node.TryGetProperty("mesh", out JsonElement meshIndex)) { continue; }
            var extras = new Dictionary<string, JsonElement>();
            if (node.TryGetProperty("extras", out JsonElement nodeExtras) && nodeExtras.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in nodeExtras.EnumerateObject()) { extras[property.Name] = property.Value.Clone(); }
            }
            Matrix nodeRest = rest?[nodeIndex] ?? Matrix.Identity;
            // Placement and picking use the housing's vertices directly, in the prop's authored coordinates.
            bool assemblyHousing = propNodes && extras.TryGetValue("b3d_behavior_assembly", out var assembly) &&
                assembly.ValueKind == JsonValueKind.True;
            Matrix normalBasis = assemblyHousing ? Matrix.Transpose(Matrix.Invert(nodeRest)) : Matrix.Identity;
            var mesh = new Mesh { Name = node.TryGetProperty("name", out JsonElement nm) ? nm.GetString() ?? "" : "",
                Extras = extras, Primitives = [], NodeRest = assemblyHousing ? Matrix.Identity : nodeRest,
                Anchors = propNodes ? Anchors(nodeIndex).ToArray() : [] };
            foreach (JsonElement primitive in meshes[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
            {
                JsonElement attributes = primitive.GetProperty("attributes");
                float[] pos = Floats(attributes.GetProperty("POSITION").GetInt32(), out _);
                int count = pos.Length / 3;
                float[] nor = attributes.TryGetProperty("NORMAL", out JsonElement na) ? Floats(na.GetInt32(), out _) : new float[count * 3];
                float[] uv = attributes.TryGetProperty("TEXCOORD_0", out JsonElement ta) ? Floats(ta.GetInt32(), out _) : new float[count * 2];
                float[] jo = attributes.TryGetProperty("JOINTS_0", out JsonElement ja) ? Floats(ja.GetInt32(), out _) : new float[count * 4];
                float[] we = attributes.TryGetProperty("WEIGHTS_0", out JsonElement wa) ? Floats(wa.GetInt32(), out _) : new float[count * 4];
                int[] indices = primitive.TryGetProperty("indices", out JsonElement ia)
                    ? Array.ConvertAll(Floats(ia.GetInt32(), out _), f => (int)f)
                    : Enumerable.Range(0, count).ToArray();

                Texture2D? texture = null;
                Color baseColor = Color.White;
                AlphaMode mode = AlphaMode.Opaque;
                bool emissive = false;
                if (primitive.TryGetProperty("material", out JsonElement mi) && materials.ValueKind == JsonValueKind.Array)
                {
                    JsonElement material = materials[mi.GetInt32()];
                    (Texture2D? replacement, Vector3? tint) = Override(mi.GetInt32(), material);
                    emissive = material.TryGetProperty("emissiveTexture", out _) ||
                        material.TryGetProperty("emissiveFactor", out JsonElement ef) && ef.EnumerateArray().Any(c => c.GetSingle() > 0.001f);
                    mode = material.TryGetProperty("alphaMode", out JsonElement am) ? am.GetString() switch
                    {
                        "MASK" => AlphaMode.Mask, "BLEND" => AlphaMode.Blend, _ => AlphaMode.Opaque,
                    } : AlphaMode.Opaque;
                    if (material.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
                    {
                        if (pbr.TryGetProperty("baseColorFactor", out JsonElement f))
                        {
                            baseColor = new Color(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
                        }
                        if (pbr.TryGetProperty("baseColorTexture", out JsonElement bt))
                        {
                            texture = replacement ?? Image(bt.GetProperty("index").GetInt32());
                        }
                    }
                    // A replacement also covers a material that had only a colour; its UVs decide whether that looks right.
                    texture ??= replacement;
                    if (tint is { } t)
                    {
                        // Baked into the image: item meshes draw the texture without the material colour.
                        if (texture is not null) { texture = Tinted(texture, t); }
                        else
                        {
                            Vector4 c = baseColor.ToVector4();
                            baseColor = new Color(Math.Clamp(c.X * t.X, 0f, 1f), Math.Clamp(c.Y * t.Y, 0f, 1f), Math.Clamp(c.Z * t.Z, 0f, 1f), c.W);
                        }
                    }
                }

                var prim = new Primitive
                {
                    Positions = new Vector3[count], Normals = new Vector3[count], Uvs = new Vector2[count],
                    Joints = new byte[count * 4], Weights = new float[count * 4], Indices = indices,
                    Texture = texture, BaseColor = baseColor, Mode = mode, Emissive = emissive,
                };
                for (int i = 0; i < count; i++)
                {
                    prim.Positions[i] = new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                    prim.Normals[i] = new Vector3(nor[i * 3], nor[i * 3 + 1], nor[i * 3 + 2]);
                    if (assemblyHousing)
                    {
                        prim.Positions[i] = Vector3.Transform(prim.Positions[i], nodeRest);
                        Vector3 normal = Vector3.TransformNormal(prim.Normals[i], normalBasis);
                        prim.Normals[i] = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.Zero;
                    }
                    prim.Uvs[i] = new Vector2(uv[i * 2], uv[i * 2 + 1]);
                    float sum = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        prim.Joints[i * 4 + k] = (byte)jo[i * 4 + k];
                        prim.Weights[i * 4 + k] = we[i * 4 + k];
                        sum += we[i * 4 + k];
                    }
                    if (sum > 0f) { for (int k = 0; k < 4; k++) { prim.Weights[i * 4 + k] /= sum; } }
                }
                mesh.Primitives.Add(prim);
            }
            model.Meshes.Add(mesh);
        }
        if (sharedTextures is null) { model.textures.AddRange(images.Values); }
        return model;
    }
}
