using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Radial-depth writer for the dynamic shadow casters (Shaders/ShadowCaster.hlsl): props, characters and creatures
/// drawn into <see cref="ItemShadowAtlas"/> next to the hull. Built like <see cref="SkinnedModelEffect"/>: fxc bytecode
/// for feature level 9_3, embedded, and wrapped in MonoGame's MGFX container (version 8, DirectX profile).
/// Three techniques share one pixel shader: Mesh (one world matrix), Instanced (a world matrix per copy in stream 1)
/// Skinned (the GPU skinning bone palette in b1) and Rock (exterior terrain chunks, position only).
/// </summary>
internal sealed class ShadowCasterEffect : IDisposable
{
    private const int ViewProjIndex = 0, WorldIndex = 1, LightIndex = 2, SettingsIndex = 3, PaletteIndex = 4, TextureIndex = 5;
    private const int MeshVs = 0, InstancedVs = 1, SkinnedVs = 2, RockVs = 3, DepthPs = 4;

    private readonly Effect effect;
    private readonly EffectParameter viewProj, world, light, settings, palette, texture;
    private readonly EffectTechnique mesh, instanced, skinned, rock;
    private readonly Texture2D blank;

    internal ShadowCasterEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        viewProj = effect.Parameters[ViewProjIndex];
        world = effect.Parameters[WorldIndex];
        light = effect.Parameters[LightIndex];
        settings = effect.Parameters[SettingsIndex];
        palette = effect.Parameters[PaletteIndex];
        texture = effect.Parameters[TextureIndex];
        mesh = effect.Techniques[0];
        instanced = effect.Techniques[1];
        skinned = effect.Techniques[2];
        rock = effect.Techniques[3];
        blank = new Texture2D(graphics, 1, 1);
        blank.SetData([Color.White]);
    }

    internal GraphicsDevice GraphicsDevice => effect.GraphicsDevice;

    /// <summary>One cube face of one light.</summary>
    internal void SetFace(Matrix viewProjection, Vector3 position, float inverseRange)
    {
        viewProj.SetValue(viewProjection);
        light.SetValue(new Vector4(position, inverseRange));
    }

    internal void UseMesh(Matrix transform)
    {
        effect.CurrentTechnique = mesh;
        world.SetValue(transform);
    }

    /// <summary>An exterior rock chunk: untextured, so the whole mesh casts (call <see cref="Apply"/> after).</summary>
    internal void UseRock(Matrix transform)
    {
        effect.CurrentTechnique = rock;
        world.SetValue(transform);
        SetDraw(blank, 0f);
    }

    internal void UseInstanced() => effect.CurrentTechnique = instanced;

    internal void UseSkinned(Vector4[] bones)
    {
        effect.CurrentTechnique = skinned;
        palette.SetValue(bones);
    }

    /// <param name="alphaReference">Fragments below this alpha (0-1) cast no shadow: grate holes, rung gaps.</param>
    internal void SetDraw(Texture2D surface, float alphaReference, int mainBone = 0, Vector2 uvOffset = default)
    {
        texture.SetValue(surface);
        settings.SetValue(new Vector4(alphaReference, mainBone, uvOffset.X, uvOffset.Y));
    }

    internal void Apply() => effect.CurrentTechnique.Passes[0].Apply();

    public void Dispose()
    {
        effect.Dispose();
        blank.Dispose();
    }

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(ShadowCasterEffect).Assembly;
        string full = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith(name, StringComparison.Ordinal));
        using Stream stream = assembly.GetManifestResourceStream(full)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] Build()
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write((byte)'M'); writer.Write((byte)'G'); writer.Write((byte)'F'); writer.Write((byte)'X');
        writer.Write((byte)8); // MGFX version read by the game's MonoGame build
        writer.Write((byte)1); // DirectX 11 profile
        writer.Write(unchecked((int)0x3C8D_51AA)); // effect cache key, unique to this effect

        // Constant buffers, laid out by packoffset in ShadowCaster.hlsl.
        writer.Write((byte)2);
        writer.Write("Parameters");
        writer.Write((short)(10 * 16));
        (int Parameter, int Register)[] layout = [(ViewProjIndex, 0), (WorldIndex, 4), (LightIndex, 8), (SettingsIndex, 9)];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }
        writer.Write("Bones");
        writer.Write((short)(SkinnedModelEffect.MaxBones * 4 * 16));
        writer.Write((byte)1);
        writer.Write((byte)PaletteIndex);
        writer.Write((ushort)0);

        writer.Write((byte)5);
        VertexShader("ShadowCaster.mesh.vs.bin", [0], [("POSITION0", VertexElementUsage.Position, 0), ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0)]);
        VertexShader("ShadowCaster.instanced.vs.bin", [0],
        [
            ("POSITION0", VertexElementUsage.Position, 0), ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0),
            ("TEXCOORD1", VertexElementUsage.TextureCoordinate, 1), ("TEXCOORD2", VertexElementUsage.TextureCoordinate, 2),
            ("TEXCOORD3", VertexElementUsage.TextureCoordinate, 3), ("TEXCOORD4", VertexElementUsage.TextureCoordinate, 4),
        ]);
        VertexShader("ShadowCaster.skinned.vs.bin", [0, 1],
        [
            ("POSITION0", VertexElementUsage.Position, 0), ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0),
            ("BLENDINDICES0", VertexElementUsage.BlendIndices, 0), ("BLENDWEIGHT0", VertexElementUsage.BlendWeight, 0),
        ]);
        VertexShader("ShadowCaster.rock.vs.bin", [0], [("POSITION0", VertexElementUsage.Position, 0)]);
        // Pixel shader: the surface texture in t0/s0 (sampler state left to the device), constant buffer 0.
        byte[] pixel = Resource("ShadowCaster.ps.bin");
        writer.Write(false);
        writer.Write(pixel.Length);
        writer.Write(pixel);
        writer.Write((byte)1);
        writer.Write((byte)0); // Sampler2D
        writer.Write((byte)0); // texture slot
        writer.Write((byte)0); // sampler slot
        writer.Write(false);   // no sampler state of its own
        writer.Write("Texture");
        writer.Write((byte)TextureIndex);
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)0);

        WriteParameters(writer);

        writer.Write((byte)4);
        Technique("Mesh", MeshVs);
        Technique("Instanced", InstancedVs);
        Technique("Skinned", SkinnedVs);
        Technique("Rock", RockVs);
        writer.Flush();
        return memory.ToArray();

        void VertexShader(string resource, byte[] buffers, (string Name, VertexElementUsage Usage, int Index)[] attributes)
        {
            byte[] code = Resource(resource);
            writer.Write(true);
            writer.Write(code.Length);
            writer.Write(code);
            writer.Write((byte)0); // no samplers
            writer.Write((byte)buffers.Length);
            foreach (byte buffer in buffers) { writer.Write(buffer); }
            writer.Write((byte)attributes.Length);
            for (int i = 0; i < attributes.Length; i++)
            {
                writer.Write(attributes[i].Name);
                writer.Write((byte)attributes[i].Usage);
                writer.Write((byte)attributes[i].Index);
                writer.Write((short)i);
            }
        }

        void Technique(string name, int vertex)
        {
            writer.Write(name);
            writer.Write((byte)0); // annotations
            writer.Write((byte)1);
            writer.Write("P0");
            writer.Write((byte)0); // annotations
            writer.Write((byte)vertex);
            writer.Write((byte)DepthPs);
            writer.Write(false); writer.Write(false); writer.Write(false); // blend, depth and raster states come from the device
        }
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)6);
        Matrix(writer, "ViewProj");
        Matrix(writer, "World");
        Vector(writer, "Light");
        Vector(writer, "Settings");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Palette");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(SkinnedModelEffect.MaxBones * 4));
        for (int i = 0; i < SkinnedModelEffect.MaxBones * 4; i++) { Vector(writer, ""); }
        writer.Write((byte)0);
        writer.Write((byte)EffectParameterClass.Object);
        writer.Write((byte)EffectParameterType.Texture2D);
        writer.Write("Texture");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)0);

        static void Vector(BinaryWriter writer, string name)
        {
            writer.Write((byte)EffectParameterClass.Vector);
            writer.Write((byte)EffectParameterType.Single);
            writer.Write(name);
            writer.Write("");
            writer.Write((byte)0);
            writer.Write((byte)1);
            writer.Write((byte)4);
            writer.Write((byte)0);
            writer.Write((byte)0);
            for (int i = 0; i < 4; i++) { writer.Write(0f); }
        }

        static void Matrix(BinaryWriter writer, string name)
        {
            writer.Write((byte)EffectParameterClass.Matrix);
            writer.Write((byte)EffectParameterType.Single);
            writer.Write(name);
            writer.Write("");
            writer.Write((byte)0);
            writer.Write((byte)4);
            writer.Write((byte)4);
            writer.Write((byte)0);
            writer.Write((byte)0);
            for (int i = 0; i < 16; i++) { writer.Write(0f); }
        }
    }
}
