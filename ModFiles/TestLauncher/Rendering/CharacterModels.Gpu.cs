using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>A skinned model vertex: bind pose, four palette slots and their weights.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct SkinnedVertex : IVertexType
{
    internal Vector3 Position;
    internal Vector3 Normal;
    internal Vector2 Uv;
    internal Vector4 Indices;
    internal Vector4 Weights;

    internal static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.BlendIndices, 0),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.BlendWeight, 0));

    readonly VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// GPU skinning (<c>:3d skinning gpu|cpu</c>). Each model primitive is uploaded once in its bind pose with its
/// joints already mapped to palette slots; per frame only the bone palette (one per character) and a few
/// per-draw values go to the GPU. The vertex shader does the blending, the remapping of severed and unposed
/// bones, the lightmap shade and the directional shade that the CPU path computed per vertex.
/// </summary>
internal sealed partial class CharacterModels
{
    private sealed class GpuPrimitive : IDisposable
    {
        internal required VertexBuffer Vertices;
        internal required IndexBuffer Indices;
        internal required int Triangles;
        /// <summary>Mean bind-pose position, for sorting glass.</summary>
        internal required Vector3 Centre;
        /// <summary>
        /// Null when the vertices hold the character's own slots (all below the palette's last slot). Otherwise this
        /// chunk's palette slot → the character's slot, for rigs bigger than one palette; slot 0 is the mesh's main bone.
        /// </summary>
        internal int[]? Slots;

        public void Dispose()
        {
            Vertices.Dispose();
            Indices.Dispose();
        }
    }

    private readonly record struct SkinnedDraw(GpuPrimitive Primitive, Texture2D Texture, int Palette, int Main, Vector4 Material,
        Vector2 UvOffset, float Distance);

    /// <summary>Skin on the GPU when the effect is available; false falls back to per-vertex CPU skinning.</summary>
    internal static bool GpuSkinning { get; set; } = true;

    private readonly Dictionary<GlbModel.Primitive, GpuPrimitive[]> gpuPrimitives = new(ReferenceEqualityComparer.Instance);
    private readonly List<Vector4[]> palettes = [];
    private int paletteCount;
    /// <summary>
    /// The character being queued: its bones in every slot, laid out like a palette (4 rows per slot). Palettes are
    /// cut from it per chunk map, so a rig may have more bones than one palette holds.
    /// </summary>
    private Vector4[] wideBones = [];
    private int wideSlots, widePalette = -1;
    private readonly Dictionary<int[], int> mappedPalettes = new(ReferenceEqualityComparer.Instance);
    private int mappedUploads, lastMappedUploads, splitPrimitives;
    private readonly List<SkinnedDraw> gpuOpaque = [], gpuForeground = [], gpuGlass = [];
    private SkinnedModelEffect? skinnedEffect;
    private string? gpuFailure;
    // CPU time only: the GPU path's vertex work runs asynchronously on the GPU.
    private readonly Stopwatch skinTimer = new(), submitTimer = new();
    private int drawCalls, lastDrawCalls;
    private double lastSkinMs, lastSubmitMs;

    private bool UseGpu
    {
        get
        {
            if (!GpuSkinning || gpuFailure is not null) { return false; }
            if (skinnedEffect is not null) { return true; }
            try
            {
                skinnedEffect = new SkinnedModelEffect(graphics);
                TestLog.Write("GPU skinning effect built.");
                return true;
            }
            catch (Exception error)
            {
                gpuFailure = error.GetBaseException().Message;
                TestLog.Write($"GPU skinning unavailable, using CPU skinning. {gpuFailure}");
                return false;
            }
        }
    }

    private void ClearGpu()
    {
        lastSkinMs = skinTimer.Elapsed.TotalMilliseconds;
        lastSubmitMs = submitTimer.Elapsed.TotalMilliseconds;
        lastDrawCalls = drawCalls;
        lastMappedUploads = mappedUploads;
        mappedUploads = 0;
        skinTimer.Reset();
        submitTimer.Reset();
        drawCalls = 0;
        EndShadowFrame();
        paletteCount = 0;
        gpuOpaque.Clear();
        gpuForeground.Clear();
        gpuGlass.Clear();
    }

    /// <summary>A fresh palette with every slot unposed; returns its index.</summary>
    private int NewPalette()
    {
        if (paletteCount == palettes.Count) { palettes.Add(new Vector4[SkinnedModelEffect.MaxBones * 4]); }
        Vector4[] palette = palettes[paletteCount];
        for (int b = 0; b < SkinnedModelEffect.MaxBones; b++) { palette[b * 4 + 3] = new Vector4(0f, 0f, 0f, -1f); }
        palette[SkinnedModelEffect.UnmappedBone * 4 + 3].W = -2f;
        return paletteCount++;
    }

    private static void WriteBone(Vector4[] p, int slot, in Matrix m, Vector3 shade, bool severed)
    {
        p[slot * 4] = new Vector4(m.M11, m.M21, m.M31, m.M41);
        p[slot * 4 + 1] = new Vector4(m.M12, m.M22, m.M32, m.M42);
        p[slot * 4 + 2] = new Vector4(m.M13, m.M23, m.M33, m.M43);
        p[slot * 4 + 3] = new Vector4(shade, severed ? 1f : 0f);
    }

    /// <summary>Starts queueing a character: its bones in all <paramref name="slots"/>, unposed slots marked -1.</summary>
    private void BeginWideBones(int slots, Matrix[] bones, Vector3[] shade, bool[] posed, bool[]? severed)
    {
        if (wideBones.Length < slots * 4) { wideBones = new Vector4[slots * 4]; }
        wideSlots = slots;
        widePalette = -1;
        mappedPalettes.Clear();
        for (int s = 0; s < slots; s++)
        {
            if (posed[s]) { WriteBone(wideBones, s, bones[s], shade[s], severed?[s] == true); }
            else { wideBones[s * 4 + 3] = new Vector4(0f, 0f, 0f, -1f); }
        }
    }

    /// <summary>The palette a chunk of the current character draws with, filled on first use.</summary>
    private int PaletteOf(GpuPrimitive chunk)
    {
        if (chunk.Slots is not { } map)
        {
            if (widePalette < 0)
            {
                widePalette = NewPalette();
                Array.Copy(wideBones, 0, palettes[widePalette], 0, Math.Min(wideSlots, SkinnedModelEffect.UnmappedBone) * 4);
            }
            return widePalette;
        }
        if (mappedPalettes.TryGetValue(map, out int known)) { return known; }
        int palette = NewPalette();
        Vector4[] p = palettes[palette];
        for (int local = 0; local < map.Length; local++)
        {
            if (map[local] < wideSlots) { Array.Copy(wideBones, map[local] * 4, p, local * 4, 4); }
        }
        mappedUploads++;
        return mappedPalettes[map] = palette;
    }

    /// <summary>The draw for one chunk: its palette, and its main bone as a slot of that palette.</summary>
    private SkinnedDraw DrawOf(GpuPrimitive chunk, Texture2D texture, int main, Vector4 material, Vector2 uvOffset, float distance) =>
        new(chunk, texture, PaletteOf(chunk), chunk.Slots is null ? main : 0, material, uvOffset, distance);

    /// <summary>
    /// Uploads a primitive once. <paramref name="slotOf"/> maps a skin joint to the character's slot (-1: none, so it
    /// follows <paramref name="main"/>). A primitive whose slots all fit in one palette is one chunk with the slots as
    /// they are; otherwise its triangles are split into chunks of at most one palette's bones, each with its own map.
    /// </summary>
    private GpuPrimitive[] GpuChunks(GlbModel.Primitive primitive, Func<int, int> slotOf, int main)
    {
        if (gpuPrimitives.TryGetValue(primitive, out GpuPrimitive[]? known)) { return known; }
        const int Limit = SkinnedModelEffect.UnmappedBone;
        int count = primitive.Positions.Length;
        var global = new int[count * 4];
        bool fits = main < Limit;
        for (int i = 0; i < count * 4; i++)
        {
            global[i] = primitive.Weights[i] > 0f ? slotOf(primitive.Joints[i]) : -1;
            if (global[i] >= Limit) { fits = false; }
        }
        int[] indices = primitive.Indices;
        GpuPrimitive[] chunks;
        if (fits) { chunks = [UploadChunk(primitive, global, indices, null, null)]; }
        else
        {
            var list = new List<GpuPrimitive>();
            var localOf = new Dictionary<int, int> { [main] = 0 };
            var triangles = new List<int>();
            var added = new List<int>(12);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                added.Clear();
                for (int c = 0; c < 3; c++)
                {
                    for (int w = 0; w < 4; w++)
                    {
                        int g = global[indices[t + c] * 4 + w];
                        if (g >= 0 && !localOf.ContainsKey(g) && !added.Contains(g)) { added.Add(g); }
                    }
                }
                if (localOf.Count + added.Count > Limit && triangles.Count > 0)
                {
                    list.Add(UploadChunk(primitive, global, [.. triangles], localOf, MapOf(localOf)));
                    localOf = new Dictionary<int, int> { [main] = 0 };
                    triangles.Clear();
                    t -= 3;
                    continue;
                }
                foreach (int g in added) { localOf[g] = localOf.Count; }
                triangles.Add(indices[t]);
                triangles.Add(indices[t + 1]);
                triangles.Add(indices[t + 2]);
            }
            if (triangles.Count > 0) { list.Add(UploadChunk(primitive, global, [.. triangles], localOf, MapOf(localOf))); }
            chunks = [.. list];
            splitPrimitives++;
        }
        gpuPrimitives.Add(primitive, chunks);
        return chunks;

        static int[] MapOf(Dictionary<int, int> localOf)
        {
            var map = new int[localOf.Count];
            foreach ((int g, int local) in localOf) { map[local] = g; }
            return map;
        }
    }

    /// <summary>
    /// Uploads the vertices <paramref name="triangles"/> use. <paramref name="localOf"/> maps the character's slots to
    /// this chunk's palette slots (null: unchanged); slot -1 becomes the unmapped slot.
    /// </summary>
    private GpuPrimitive UploadChunk(GlbModel.Primitive primitive, int[] global, int[] triangles, Dictionary<int, int>? localOf, int[]? map)
    {
        var vertexOf = new Dictionary<int, int>();
        var order = new List<int>();
        var local = new int[triangles.Length];
        for (int t = 0; t < triangles.Length; t++)
        {
            if (!vertexOf.TryGetValue(triangles[t], out int v))
            {
                v = order.Count;
                vertexOf.Add(triangles[t], v);
                order.Add(triangles[t]);
            }
            local[t] = v;
        }
        var vertices = new SkinnedVertex[order.Count];
        Vector3 centre = Vector3.Zero;
        Span<float> slot = stackalloc float[4], weight = stackalloc float[4];
        for (int n = 0; n < order.Count; n++)
        {
            int i = order[n];
            for (int w = 0; w < 4; w++)
            {
                weight[w] = MathF.Max(0f, primitive.Weights[i * 4 + w]);
                int g = global[i * 4 + w];
                slot[w] = weight[w] <= 0f ? 0f : g < 0 ? SkinnedModelEffect.UnmappedBone : localOf is null ? g : localOf[g];
            }
            vertices[n] = new SkinnedVertex
            {
                Position = primitive.Positions[i],
                Normal = primitive.Normals[i],
                Uv = primitive.Uvs[i],
                Indices = new Vector4(slot[0], slot[1], slot[2], slot[3]),
                Weights = new Vector4(weight[0], weight[1], weight[2], weight[3]),
            };
            centre += primitive.Positions[i];
        }
        var vertexBuffer = new VertexBuffer(graphics, SkinnedVertex.Declaration, Math.Max(vertices.Length, 1), BufferUsage.WriteOnly);
        if (vertices.Length > 0) { vertexBuffer.SetData(vertices); }
        IndexBuffer indexBuffer;
        if (vertices.Length <= ushort.MaxValue)
        {
            indexBuffer = new IndexBuffer(graphics, IndexElementSize.SixteenBits, Math.Max(local.Length, 1), BufferUsage.WriteOnly);
            if (local.Length > 0) { indexBuffer.SetData(local.Select(i => (ushort)i).ToArray()); }
        }
        else
        {
            indexBuffer = new IndexBuffer(graphics, IndexElementSize.ThirtyTwoBits, Math.Max(local.Length, 1), BufferUsage.WriteOnly);
            if (local.Length > 0) { indexBuffer.SetData(local); }
        }
        return new GpuPrimitive
        {
            Vertices = vertexBuffer, Indices = indexBuffer, Triangles = local.Length / 3,
            Centre = order.Count > 0 ? centre / order.Count : Vector3.Zero, Slots = map,
        };
    }

    /// <summary>Queues one human mesh for the GPU; same filtering and colours as <see cref="AddMesh"/>.</summary>
    private void QueueHumanMesh(Entry entry, GlbModel.Mesh mesh, Skeleton skeleton, CharacterRequest request, Color tint, Vector2 uvOffset, Vector3 camera)
    {
        int main = Entry.MainOf(skeleton, mesh);
        if (main < 0 || !request.Limbs[main].Valid || main == HeadBone && request.HideHead) { return; }
        // A prosthetic's pieces (extra prosthetic=1) show only on the limbs it replaces; everything else only on the others.
        if (request.ReplacedLimbs[main] != mesh.Flag("prosthetic")) { return; }
        int[] slots = entry.SlotsOf(skeleton);
        Func<int, int> slotOf = joint => joint < slots.Length ? slots[joint] : -1;
        foreach (GlbModel.Primitive primitive in mesh.Primitives)
        {
            Vector4 material = tint.ToVector4() * primitive.BaseColor.ToVector4();
            Texture2D texture = primitive.Texture ?? white;
            foreach (GpuPrimitive chunk in GpuChunks(primitive, slotOf, main))
            {
                if (primitive.Mode == GlbModel.AlphaMode.Blend)
                {
                    float distance = Vector3.DistanceSquared(Vector3.Transform(chunk.Centre, bones[main]), camera);
                    gpuGlass.Add(DrawOf(chunk, texture, main, material, uvOffset, distance));
                }
                else
                {
                    (foregroundBones[main] ? gpuForeground : gpuOpaque).Add(DrawOf(chunk, texture, main, material, uvOffset, 0f));
                }
                Triangles += chunk.Triangles;
            }
        }
    }

    /// <summary>Queues a creature for the GPU after <see cref="AddCreature"/> has posed its bones.</summary>
    private void QueueCreature(Creature creature, Level level, Vector4 tint)
    {
        int joints = creature.JointLimb.Length;
        BeginWideBones(joints, creatureBones, creatureLight, creatureValid, creatureSevered);
        Func<int, int> slotOf = joint => joint < joints ? joint : -1;
        for (int m = 0; m < level.Model.Meshes.Count; m++)
        {
            int main = level.MeshJoint[m];
            if (main < 0 || !creatureValid[main]) { continue; }
            foreach (GlbModel.Primitive primitive in level.Model.Meshes[m].Primitives)
            {
                Vector4 material = tint * primitive.BaseColor.ToVector4();
                material.W = 1f;
                Texture2D texture = primitive.Texture ?? level.MeshTexture[m] ?? white;
                foreach (GpuPrimitive chunk in GpuChunks(primitive, slotOf, main))
                {
                    gpuOpaque.Add(DrawOf(chunk, texture, main, material, Vector2.Zero, 0f));
                    Triangles += chunk.Triangles;
                }
            }
        }
    }

    /// <summary>This frame's ship lighting: its 3D light passes are drawn per pixel over the GPU-skinned models.</summary>
    internal ShipLighting? Lighting { get; set; }

    /// <summary>
    /// A bone's lightmap shade. GPU-skinned models take the 3D lights (flashlights, lamps) per pixel with shadows in
    /// <see cref="SubmitGpuLights"/>, so their palette holds only the stock map; the CPU path keeps them per bone.
    /// </summary>
    private Vector3 BoneLight(ShipLighting lighting, Vector2 point, bool palette) =>
        palette && lighting.ItemPassCount > 0 ? lighting.SampleBase(point) : lighting.Sample(point);

    private readonly List<SkinnedDraw> passDraws = [];

    /// <summary>
    /// The 3D light passes over the GPU-skinned models: additive, per pixel, and for a shadow-casting light tested
    /// against the shadow atlas, so a character in another's (or its own) shadow darkens like the walls behind it.
    /// </summary>
    private void SubmitGpuLights(List<SkinnedDraw> draws, AlphaTestEffect source, int referenceAlpha)
    {
        if (draws.Count == 0 || skinnedEffect is null || Lighting is not { Active: true, ItemPassCount: > 0 } lighting) { return; }
        BlendState blend = graphics.BlendState;
        DepthStencilState depth = graphics.DepthStencilState;
        SamplerState sampler = graphics.SamplerStates[1];
        graphics.BlendState = ItemLightEffect.Additive;
        graphics.DepthStencilState = DepthStencilState.DepthRead;
        Vector3 eye = Matrix.Invert(source.View).Translation;
        try
        {
            for (int index = 0; index < lighting.ItemPassCount; index++)
            {
                (IReadOnlyList<ItemLights.Light> lights, Texture2D? shadow, Vector4 parameters) = lighting.ItemPass(index);
                passDraws.Clear();
                foreach (SkinnedDraw draw in draws)
                {
                    if (draw.Palette >= paletteCount) { continue; }
                    Vector4[] palette = palettes[draw.Palette];
                    int b = draw.Main * 4;
                    var bone = new Vector3(palette[b].W, palette[b + 1].W, palette[b + 2].W);
                    // Range, room and cone: a turret searchlight outside the hull reaches every limb inside by range
                    // alone, and each pass redraws every limb it reaches.
                    if (ItemLights.ReachesSphere(lights, bone, LimbReach)) { passDraws.Add(draw); }
                }
                if (passDraws.Count == 0) { continue; }
                skinnedEffect.SetFrame(source, Vector3.One, referenceAlpha);
                skinnedEffect.UseLights(lights, eye, shadow, parameters);
                SubmitDraws(passDraws);
            }
        }
        finally
        {
            skinnedEffect.UseBase();
            graphics.BlendState = blend;
            graphics.DepthStencilState = depth;
            graphics.SamplerStates[1] = sampler;
        }
    }

    private void SubmitGpu(List<SkinnedDraw> draws, AlphaTestEffect source, Vector3 diffuseColor, int referenceAlpha)
    {
        if (draws.Count == 0 || skinnedEffect is null) { return; }
        skinnedEffect.SetFrame(source, diffuseColor, referenceAlpha);
        SubmitDraws(draws);
    }

    private void SubmitDraws(List<SkinnedDraw> draws)
    {
        int current = -1;
        foreach (SkinnedDraw draw in draws)
        {
            if (draw.Texture.IsDisposed) { continue; }
            if (draw.Palette != current)
            {
                skinnedEffect!.SetPalette(palettes[draw.Palette]);
                current = draw.Palette;
            }
            skinnedEffect!.SetDraw(draw.Texture, draw.Material, draw.Main, draw.UvOffset);
            skinnedEffect.Apply();
            graphics.SetVertexBuffer(draw.Primitive.Vertices);
            graphics.Indices = draw.Primitive.Indices;
            graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, draw.Primitive.Triangles);
            drawCalls++;
        }
    }

    private string DescribeSkinning() =>
        (UseGpu ? $" Skinning: GPU, {lastDrawCalls} skinned draw calls" +
            (splitPrimitives > 0 ? $", {splitPrimitives} primitives remapped for rigs past one palette, {lastMappedUploads} extra palettes" : "") : $" Skinning: CPU{(gpuFailure is null ? "" : $" (GPU unavailable: {gpuFailure})")}") +
        FormattableString.Invariant($"; last frame {lastSkinMs:F2} ms skinning and queueing, {lastSubmitMs:F2} ms submitting.");

    private void DisposeGpu()
    {
        foreach (GpuPrimitive gpu in gpuPrimitives.Values.SelectMany(chunks => chunks)) { gpu.Dispose(); }
        gpuPrimitives.Clear();
        skinnedEffect?.Dispose();
        skinnedEffect = null;
    }
}
