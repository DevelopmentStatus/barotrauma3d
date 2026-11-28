using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The additive pass for carried and loose item lights (Shaders/ItemLights.hlsl). The bytecode is compiled
/// by fxc for feature level 9_3 and embedded; this class wraps it in MonoGame's MGFX container (version 8,
/// DirectX profile), which the game's MonoGame build reads with <c>new Effect(device, bytes)</c>.
/// </summary>
internal sealed class ItemLightEffect : IDisposable
{
    internal const int MaxLights = 4;

    // Parameter indices, in the order WriteParameters writes them.
    private const int WorldViewProjIndex = 0, LightsIndex = 1, SettingsIndex = 2, EyeIndex = 3, DiffuseIndex = 4, TextureIndex = 5;
    private const int ShadowIndex = 6, ShadowMapIndex = 7;

    private readonly Effect effect;
    private readonly EffectParameter worldViewProj, lights, settings, eye, diffuse, texture, shadow, shadowMap;
    private bool shadowed;
    /// <summary>Constants per light: position, direction, colour and the room box (see ItemLights.hlsl).</summary>
    internal const int LightStride = 4;

    private readonly Vector4[] lightData = new Vector4[MaxLights * LightStride];

    internal static readonly BlendState Additive = new()
    {
        Name = "Barotrauma3D.ItemLightAdditive",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    internal static readonly BlendState AlphaAdditive = new()
    {
        Name = "Barotrauma3D.AlphaItemLightAdditive",
        ColorSourceBlend = Blend.SourceAlpha,
        ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    internal ItemLightEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        worldViewProj = effect.Parameters[WorldViewProjIndex];
        lights = effect.Parameters[LightsIndex];
        settings = effect.Parameters[SettingsIndex];
        eye = effect.Parameters[EyeIndex];
        diffuse = effect.Parameters[DiffuseIndex];
        texture = effect.Parameters[TextureIndex];
        shadow = effect.Parameters[ShadowIndex];
        shadowMap = effect.Parameters[ShadowMapIndex];
    }

    internal Effect Effect => effect;

    internal void SetFrame(Matrix view, Matrix projection, Vector3 eyePosition, IReadOnlyList<ItemLights.Light> sources,
        (bool On, float Start, float End) fog)
    {
        worldViewProj.SetValue(view * projection);
        this.fog = fog;
        eye.SetValue(new Vector4(eyePosition, 1f));
        SetLights(sources);
    }

    private (bool On, float Start, float End) fog;

    /// <summary>The next group of up to <see cref="MaxLights"/> lights, for another additive pass in the same frame.</summary>
    internal void SetLights(IReadOnlyList<ItemLights.Light> sources)
    {
        int count = Math.Min(sources.Count, MaxLights);
        Array.Clear(lightData);
        for (int i = 0; i < count; i++)
        {
            ItemLights.Light light = sources[i];
            int at = i * LightStride;
            lightData[at] = new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f));
            lightData[at + 1] = new Vector4(light.Direction, light.Spot ? light.EdgeAngle : -2f);
            lightData[at + 2] = new Vector4(light.Colour, light.Spot ? ItemLights.ConeFade : 1f);
            lightData[at + 3] = light.Room;
        }
        lights.SetValue(lightData);
        settings.SetValue(new Vector4(count, fog.Start, fog.End, fog.On ? 1f : 0f));
    }

    internal void SetSurface(Texture2D surface, Vector3 tint)
    {
        texture.SetValue(surface);
        diffuse.SetValue(new Vector4(tint, 1f));
    }

    internal void SetShadow(Texture2D? map, Vector4 parameters)
    {
        shadowed = map is not null;
        if (map is not null)
        {
            shadowMap.SetValue(map);
            shadow.SetValue(parameters);
        }
    }

    internal void SelectSurface(bool quad) => effect.CurrentTechnique = effect.Techniques[(quad ? 1 : 0) + (shadowed ? 2 : 0)];

    public void Dispose() => effect.Dispose();

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(ItemLightEffect).Assembly;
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
        writer.Write(unchecked((int)0x1B3D_1A47)); // effect cache key, unique to this effect

        // One constant buffer (register b0), laid out by packoffset in ItemLights.hlsl.
        writer.Write((byte)1);
        writer.Write("Parameters");
        writer.Write((short)(24 * 16));
        (int Parameter, int Register)[] layout =
            [(WorldViewProjIndex, 0), (LightsIndex, 4), (SettingsIndex, 20), (EyeIndex, 21), (DiffuseIndex, 22), (ShadowIndex, 23)];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }

        writer.Write((byte)4);
        VertexShader("ItemLights.vs.bin", quad: false);
        VertexShader("ItemLights.quad.vs.bin", quad: true);
        PixelShader("ItemLights.ps.bin", shadows: false);
        PixelShader("ItemLights.shadowed.ps.bin", shadows: true);
        WriteParameters(writer);
        writer.Write((byte)4);
        Technique("ItemLights", 0, 2);
        Technique("QuadLights", 1, 2);
        Technique("ShadowedLights", 0, 3);
        Technique("ShadowedQuadLights", 1, 3);
        writer.Flush();
        return memory.ToArray();

        void VertexShader(string resource, bool quad)
        {
            WriteShader(true, resource);
            writer.Write((byte)0); // samplers
            writer.Write((byte)1); writer.Write((byte)0); // constant buffer
            writer.Write((byte)(quad ? 3 : 2));
            Attribute("POSITION0", VertexElementUsage.Position, 0);
            Attribute("TEXCOORD0", VertexElementUsage.TextureCoordinate, 1);
            if (quad) { Attribute("COLOR0", VertexElementUsage.Color, 2); }
        }

        void Attribute(string name, VertexElementUsage usage, short register)
        {
            writer.Write(name); writer.Write((byte)usage); writer.Write((byte)0); writer.Write(register);
        }

        void PixelShader(string resource, bool shadows)
        {
            WriteShader(false, resource);
            writer.Write((byte)(shadows ? 2 : 1));
            Sampler("Texture", 0, TextureIndex);
            if (shadows) { Sampler("ShadowMap", 1, ShadowMapIndex); }
            writer.Write((byte)1); writer.Write((byte)0); // constant buffer
            writer.Write((byte)0); // attributes
        }

        void Sampler(string name, byte slot, byte parameter)
        {
            writer.Write((byte)0); // Sampler2D
            writer.Write(slot); writer.Write(slot); writer.Write(false);
            writer.Write(name); writer.Write(parameter);
        }

        void WriteShader(bool vertex, string resource)
        {
            byte[] code = Resource(resource);
            writer.Write(vertex); writer.Write(code.Length); writer.Write(code);
        }

        void Technique(string name, byte vertex, byte pixel)
        {
            writer.Write(name); writer.Write((byte)0);
            writer.Write((byte)1);
            writer.Write("P0"); writer.Write((byte)0);
            writer.Write(vertex); writer.Write(pixel);
            writer.Write(false); writer.Write(false); writer.Write(false);
        }
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)8);
        Matrix(writer, "WorldViewProj");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Lights");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(MaxLights * LightStride));
        for (int i = 0; i < MaxLights * LightStride; i++) { Vector(writer, ""); }
        writer.Write((byte)0);
        Vector(writer, "Settings");
        Vector(writer, "Eye");
        Vector(writer, "DiffuseColor");
        Texture(writer, "Texture");
        Vector(writer, "Shadow");
        Texture(writer, "ShadowMap");

        static void Texture(BinaryWriter writer, string name)
        {
            writer.Write((byte)EffectParameterClass.Object);
            writer.Write((byte)EffectParameterType.Texture2D);
            writer.Write(name);
            writer.Write("");
            for (int i = 0; i < 5; i++) { writer.Write((byte)0); }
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
