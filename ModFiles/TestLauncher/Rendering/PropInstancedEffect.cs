using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Hardware-instanced lightmapped props (Shaders/PropInstanced.hlsl). Built like <see cref="SkinnedModelEffect"/>:
/// fxc bytecode for feature level 9_3, embedded, and wrapped in MonoGame's MGFX container (version 8, DirectX
/// profile). One constant buffer (b0) and three textures: the surface (t0), the lightmap (t1) and its soft copy (t2).
/// Its Mask and MappedMask passes draw cut-out (glTF MASK) materials, instanced or from PropModels.AddMapped.
/// </summary>
internal sealed class PropInstancedEffect : IDisposable
{
    private const int ViewProjIndex = 0, FogVectorIndex = 1, FogColorIndex = 2, LightUvIndex = 3, MaterialIndex = 4,
        TextureIndex = 5, LightmapIndex = 6, SoftIndex = 7;

    /// <summary>Stream 1: one row-vector world matrix per instance, as TEXCOORD1-4.</summary>
    internal static readonly VertexDeclaration InstanceDeclaration = new(
        new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
        new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3),
        new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 4));

    private readonly Effect effect;
    private readonly EffectParameter viewProj, fogVector, fogColor, lightUv, material, texture, lightmap, soft;

    internal PropInstancedEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        viewProj = effect.Parameters[ViewProjIndex];
        fogVector = effect.Parameters[FogVectorIndex];
        fogColor = effect.Parameters[FogColorIndex];
        lightUv = effect.Parameters[LightUvIndex];
        material = effect.Parameters[MaterialIndex];
        texture = effect.Parameters[TextureIndex];
        lightmap = effect.Parameters[LightmapIndex];
        soft = effect.Parameters[SoftIndex];
    }

    /// <summary>Camera and fog from the lightmapped effect the CPU path draws with; the lightmap's placement.</summary>
    internal void SetFrame(DualTextureEffect source, Matrix view, Matrix projection, ShipLighting lighting)
    {
        viewProj.SetValue(view * projection);
        Vector4 fog = Vector4.Zero;
        if (source.FogEnabled)
        {
            // MonoGame's EffectHelpers.SetFogVector with world = identity.
            if (source.FogStart == source.FogEnd) { fog = new Vector4(0f, 0f, 0f, 1f); }
            else
            {
                float scale = 1f / (source.FogStart - source.FogEnd);
                fog = new Vector4(view.M13 * scale, view.M23 * scale, view.M33 * scale, (view.M43 + source.FogStart) * scale);
            }
        }
        fogVector.SetValue(fog);
        fogColor.SetValue(new Vector4(source.FogColor, 1f));
        // ShipLighting.Uv is affine: u = 0.5 + (x - cx) k / W, v = 0.5 - (y - cy) k / H.
        Vector2 o = lighting.Grid.Uv(Vector2.Zero), u = lighting.Grid.Uv(Vector2.UnitX) - o, v = lighting.Grid.Uv(Vector2.UnitY) - o;
        lightUv.SetValue(new Vector4(u.X, v.Y, o.X, o.Y));
        lightmap.SetValue(lighting.Texture);
        soft.SetValue(lighting.SoftTexture ?? lighting.Texture);
    }

    internal void SetDraw(Texture2D surface, Vector4 colour)
    {
        texture.SetValue(surface);
        material.SetValue(colour);
    }

    /// <summary>The lightmap a <see cref="Pass.MappedMask"/> draw reads (the group's hard or soft map); SetFrame resets it.</summary>
    internal void SetLightmap(Texture2D map) => lightmap.SetValue(map);

    /// <summary>Instanced opaque, instanced cut-out (glTF MASK), and cut-out for PropModels.AddMapped's CPU triangles.</summary>
    internal enum Pass { Main, Mask, MappedMask }

    internal void Apply(Pass pass = Pass.Main) => effect.CurrentTechnique.Passes[(int)pass].Apply();

    public void Dispose() => effect.Dispose();

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(PropInstancedEffect).Assembly;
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
        writer.Write(unchecked((int)0x6E2B_4F84)); // effect cache key, unique to this effect (and its shader set)

        // One constant buffer, laid out by packoffset in PropInstanced.hlsl.
        writer.Write((byte)1);
        writer.Write("Parameters");
        writer.Write((short)(8 * 16));
        (int Parameter, int Register)[] layout =
        [
            (ViewProjIndex, 0), (FogVectorIndex, 4), (FogColorIndex, 5), (LightUvIndex, 6), (MaterialIndex, 7),
        ];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }

        // Shaders: 0 instanced VS, 1 main PS, 2 cut-out PS, 3 mapped VS.
        writer.Write((byte)4);
        VertexShader(writer, Resource("PropInstanced.vs.bin"),
        [
            ("POSITION0", VertexElementUsage.Position, 0), ("NORMAL0", VertexElementUsage.Normal, 0),
            ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0), ("TEXCOORD1", VertexElementUsage.TextureCoordinate, 1),
            ("TEXCOORD2", VertexElementUsage.TextureCoordinate, 2), ("TEXCOORD3", VertexElementUsage.TextureCoordinate, 3),
            ("TEXCOORD4", VertexElementUsage.TextureCoordinate, 4),
        ]);
        PixelShader(writer, Resource("PropInstanced.ps.bin"));
        PixelShader(writer, Resource("PropInstanced.mask.ps.bin"));
        VertexShader(writer, Resource("PropInstanced.mapped.vs.bin"),
        [
            ("POSITION0", VertexElementUsage.Position, 0), ("COLOR0", VertexElementUsage.Color, 0),
            ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0), ("TEXCOORD1", VertexElementUsage.TextureCoordinate, 1),
        ]);

        WriteParameters(writer);

        writer.Write((byte)1);
        writer.Write("PropInstanced");
        writer.Write((byte)0); // annotations
        (string Name, byte Vertex, byte Pixel)[] passes = [("P0", 0, 1), ("Mask", 0, 2), ("MappedMask", 3, 2)];
        writer.Write((byte)passes.Length);
        foreach ((string name, byte vertexShader, byte pixelShader) in passes)
        {
            writer.Write(name);
            writer.Write((byte)0); // annotations
            writer.Write(vertexShader);
            writer.Write(pixelShader);
            writer.Write(false); writer.Write(false); writer.Write(false); // blend, depth and raster states come from the device
        }
        writer.Flush();
        return memory.ToArray();
    }

    /// <summary>A vertex shader entry: no samplers, constant buffer 0, and its input attributes in register order.</summary>
    private static void VertexShader(BinaryWriter writer, byte[] code, (string Name, VertexElementUsage Usage, byte Index)[] inputs)
    {
        writer.Write(true);
        writer.Write(code.Length);
        writer.Write(code);
        writer.Write((byte)0);
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)inputs.Length);
        for (int i = 0; i < inputs.Length; i++)
        {
            writer.Write(inputs[i].Name); writer.Write((byte)inputs[i].Usage); writer.Write(inputs[i].Index); writer.Write((short)i);
        }
    }

    /// <summary>A pixel shader entry: three textures in t0-t2/s0-s2 (sampler states left to the device), constant buffer 0.</summary>
    private static void PixelShader(BinaryWriter writer, byte[] code)
    {
        writer.Write(false);
        writer.Write(code.Length);
        writer.Write(code);
        writer.Write((byte)3);
        foreach ((int slot, string name, int parameter) in new[] { (0, "Texture", TextureIndex), (1, "Lightmap", LightmapIndex), (2, "SoftLightmap", SoftIndex) })
        {
            writer.Write((byte)0); // Sampler2D
            writer.Write((byte)slot); // texture slot
            writer.Write((byte)slot); // sampler slot
            writer.Write(false);   // no sampler state of its own
            writer.Write(name);
            writer.Write((byte)parameter);
        }
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)0);
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)8);
        Matrix(writer, "ViewProj");
        Vector(writer, "FogVector");
        Vector(writer, "FogColor");
        Vector(writer, "LightUv");
        Vector(writer, "Material");
        Texture(writer, "Texture");
        Texture(writer, "Lightmap");
        Texture(writer, "SoftLightmap");

        static void Texture(BinaryWriter writer, string name)
        {
            writer.Write((byte)EffectParameterClass.Object);
            writer.Write((byte)EffectParameterType.Texture2D);
            writer.Write(name);
            writer.Write("");
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
        }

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
