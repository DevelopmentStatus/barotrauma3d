using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The exterior rock shader (Shaders/Terrain.hlsl): hemisphere light from the surface, up to four carried
/// lamps, caustics and absorbing fog. Built the same way as <see cref="ItemLightEffect"/>: fxc bytecode for
/// feature level 9_3, embedded, and wrapped in MonoGame's MGFX container (version 8, DirectX profile).
/// </summary>
internal sealed class TerrainEffect : IDisposable
{
    internal const int MaxLights = 4;

    // Parameter indices, in the order WriteParameters writes them.
    private const int WorldViewProjIndex = 0, OffsetIndex = 1, LightsIndex = 2, SettingsIndex = 3, EyeIndex = 4,
        FogIndex = 5, TopIndex = 6, BottomIndex = 7, TintIndex = 8, AnchorIndex = 9, RockIndex = 10;

    private readonly Effect effect;
    private readonly EffectParameter worldViewProj, offset, lights, settings, eye, fog, top, bottom, tint, anchor,
        rockTexture;
    // Wall texture repeats per metre, packed into Offset.w (see Terrain.hlsl).
    private float wallScale;
    // Stands in for the wall texture when a level has none: the shader divides by its luminance, 1.
    private readonly Texture2D plain;
    private readonly Vector4[] lightData = new Vector4[MaxLights * 3];
    private Matrix viewProjection;

    internal TerrainEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        worldViewProj = effect.Parameters[WorldViewProjIndex];
        offset = effect.Parameters[OffsetIndex];
        lights = effect.Parameters[LightsIndex];
        settings = effect.Parameters[SettingsIndex];
        eye = effect.Parameters[EyeIndex];
        fog = effect.Parameters[FogIndex];
        top = effect.Parameters[TopIndex];
        bottom = effect.Parameters[BottomIndex];
        tint = effect.Parameters[TintIndex];
        anchor = effect.Parameters[AnchorIndex];
        rockTexture = effect.Parameters[RockIndex];
        plain = new Texture2D(graphics, 1, 1);
        plain.SetData([Color.White]);
        fog.SetValue(new Vector4(UnderwaterLook.Haze.ToVector3(), UnderwaterLook.RedAbsorption));
        top.SetValue(new Vector4(UnderwaterLook.AmbientTop, 1f));
        bottom.SetValue(new Vector4(UnderwaterLook.AmbientBottom, 1f));
        tint.SetValue(Vector4.One);
    }

    /// <summary>Per-frame state. Lights are in submarine-local metres, like the eye.</summary>
    internal void SetFrame(Matrix view, Matrix projection, Vector3 eyePosition, IReadOnlyList<ItemLights.Light> sources,
        float time, float periscopeDistance)
    {
        viewProjection = view * projection;
        int count = Math.Min(sources.Count, MaxLights);
        Array.Clear(lightData);
        for (int i = 0; i < count; i++)
        {
            ItemLights.Light light = sources[i];
            lightData[i * 3] = new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f));
            lightData[i * 3 + 1] = new Vector4(light.Direction, light.Spot ? light.EdgeAngle : -2f);
            lightData[i * 3 + 2] = new Vector4(light.Colour, light.Spot ? ItemLights.ConeFade : 1f);
        }
        lights.SetValue(lightData);
        // Wrap the time so the caustic phase keeps its precision in long rounds.
        float density = periscopeDistance > 0f ? UnderwaterLook.PeriscopeFogDensity : UnderwaterLook.FogDensity;
        density *= RenderSettings.WaterFogDensity;
        Vector3 fogColour = UnderwaterLook.Haze.ToVector3();
        // Seen from inside a flooded hull, the rock fades into that room's water (see UnderwaterLook.Veil).
        if (UnderwaterLook.Veil is { } veil && periscopeDistance <= 0f) { fogColour = veil; }
        settings.SetValue(new Vector4(count, density, time % 3600f, UnderwaterLook.Caustics));
        // The biome look can change between levels while this effect lives on.
        fog.SetValue(new Vector4(fogColour, UnderwaterLook.RedAbsorption));
        BiomeLook look = BiomeLook.Current;
        bool textured = look.Wall is { IsDisposed: false };
        rockTexture.SetValue(textured ? look.Wall : plain);
        // Stock draws one texel per display unit, and a metre is 100 display units.
        wallScale = textured ? 100f / look.Wall!.Width : 0f;
        Vector3 average = look.WallAverage;
        float luminance = MathF.Max(0.2126f * average.X + 0.7152f * average.Y + 0.0722f * average.Z, 0.01f);
        // Keep the texture's light-dark detail at the biome's strength by lifting the divisor toward the texels.
        top.SetValue(new Vector4(UnderwaterLook.AmbientTop, textured ? luminance / MathF.Max(look.WallDetail, 0.05f) : 1f));
        bottom.SetValue(new Vector4(UnderwaterLook.AmbientBottom, textured ? look.WallGlow : 0f));
        eye.SetValue(new Vector4(eyePosition, periscopeDistance));
    }

    /// <summary>Places one chunk: its origin in submarine-local metres and in level metres.</summary>
    internal void SetChunk(Vector3 local, Vector2 level, Vector4 material)
    {
        worldViewProj.SetValue(Matrix.CreateTranslation(local) * viewProjection);
        offset.SetValue(new Vector4(local, wallScale));
        anchor.SetValue(new Vector4(level, 0f, 0f));
        tint.SetValue(material);
    }

    internal void Apply()
    {
        effect.CurrentTechnique.Passes[0].Apply();
        // The wall texture tiles, as in stock's level renderer.
        effect.GraphicsDevice.SamplerStates[0] = SamplerState.LinearWrap;
    }

    public void Dispose()
    {
        effect.Dispose();
        plain.Dispose();
    }

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(TerrainEffect).Assembly;
        string full = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith(name, StringComparison.Ordinal));
        using Stream stream = assembly.GetManifestResourceStream(full)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] Build()
    {
        byte[] vertex = Resource("Terrain.vs.bin");
        byte[] pixel = Resource("Terrain.ps.bin");
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write((byte)'M'); writer.Write((byte)'G'); writer.Write((byte)'F'); writer.Write((byte)'X');
        writer.Write((byte)8); // MGFX version read by the game's MonoGame build
        writer.Write((byte)1); // DirectX 11 profile
        writer.Write(unchecked((int)0x2C4E_2B5A)); // effect cache key, unique to this effect

        // One constant buffer (register b0), laid out by packoffset in Terrain.hlsl.
        writer.Write((byte)1);
        writer.Write("Parameters");
        writer.Write((short)(24 * 16));
        (int Parameter, int Register)[] layout =
        [
            (WorldViewProjIndex, 0), (OffsetIndex, 4), (LightsIndex, 5), (SettingsIndex, 17), (EyeIndex, 18),
            (FogIndex, 19), (TopIndex, 20), (BottomIndex, 21), (TintIndex, 22), (AnchorIndex, 23),
        ];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }

        writer.Write((byte)2);
        // Vertex shader: no samplers, constant buffer 0, position, normal and colour.
        writer.Write(true);
        writer.Write(vertex.Length);
        writer.Write(vertex);
        writer.Write((byte)0);
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)3);
        writer.Write("POSITION0"); writer.Write((byte)VertexElementUsage.Position); writer.Write((byte)0); writer.Write((short)0);
        writer.Write("NORMAL0"); writer.Write((byte)VertexElementUsage.Normal); writer.Write((byte)0); writer.Write((short)1);
        writer.Write("COLOR0"); writer.Write((byte)VertexElementUsage.Color); writer.Write((byte)0); writer.Write((short)2);
        // Pixel shader: the wall texture sampler, constant buffer 0, no attributes.
        writer.Write(false);
        writer.Write(pixel.Length);
        writer.Write(pixel);
        writer.Write((byte)1);
        writer.Write((byte)0); // Sampler2D
        writer.Write((byte)0); writer.Write((byte)0); writer.Write(false); // texture slot, sampler slot, no state
        writer.Write("Rock"); writer.Write((byte)RockIndex);
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)0);

        WriteParameters(writer);

        writer.Write((byte)1);
        writer.Write("Terrain");
        writer.Write((byte)0); // annotations
        writer.Write((byte)1);
        writer.Write("P0");
        writer.Write((byte)0); // annotations
        writer.Write((byte)0); // vertex shader index
        writer.Write((byte)1); // pixel shader index
        writer.Write(false); writer.Write(false); writer.Write(false); // blend, depth and raster states come from the device
        writer.Flush();
        return memory.ToArray();
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)11);
        Matrix(writer, "WorldViewProj");
        Vector(writer, "Offset");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Lights");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(MaxLights * 3));
        for (int i = 0; i < MaxLights * 3; i++) { Vector(writer, ""); }
        writer.Write((byte)0);
        Vector(writer, "Settings");
        Vector(writer, "Eye");
        Vector(writer, "FogColour");
        Vector(writer, "AmbientTop");
        Vector(writer, "AmbientBottom");
        Vector(writer, "Tint");
        Vector(writer, "Anchor");
        writer.Write((byte)EffectParameterClass.Object);
        writer.Write((byte)EffectParameterType.Texture2D);
        writer.Write("Rock");
        writer.Write("");
        for (int i = 0; i < 5; i++) { writer.Write((byte)0); }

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
