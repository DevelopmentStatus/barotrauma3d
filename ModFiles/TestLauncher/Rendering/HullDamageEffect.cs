using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The structural-damage shader (Shaders/HullDamage.hlsl). Built like <see cref="ItemLightEffect"/>: fxc bytecode for
/// feature level 9_3, embedded, and wrapped in MonoGame's MGFX container (version 8, DirectX profile).
/// <list type="bullet">
/// <item><see cref="Surface"/>: walls, decks and sliding door panels, lit by the ship lightmap, damage read per pixel from
/// the damage map (or a uniform amount).</item>
/// <item><see cref="SurfaceLights"/>: the additive carried-light pass over the same surfaces, with the same holes.</item>
/// <item><see cref="Model"/>: vertex-coloured model triangles (door and hatch leaves, props) with a uniform damage.</item>
/// </list>
/// Textures bind to slots 0–3; the caller sets the sampler states (see <see cref="PrepareSamplers"/>).
/// </summary>
internal sealed class HullDamageEffect : IDisposable
{
    internal const int MaxLights = 4;

    /// <summary>The stencil repeats every 1 / StencilScale metres.</summary>
    internal const float StencilScale = 1f / 2.6f;

    // Parameter indices, in the order WriteParameters writes them.
    private const int WorldViewProjIndex = 0, FogVectorIndex = 1, FogColorIndex = 2, DiffuseIndex = 3, DamageIndex = 4,
        ChannelIndex = 5, AxisUIndex = 6, AxisVIndex = 7, EyeIndex = 8, LightsIndex = 9, SettingsIndex = 10,
        TextureIndex = 11, LightMapIndex = 12, DamageMapIndex = 13, StencilIndex = 14, ShadowIndex = 15, ShadowMapIndex = 16;

    private readonly Effect effect;
    private readonly EffectParameter worldViewProj, fogVector, fogColor, diffuse, damage, channel, axisU, axisV, eye, lights,
        settings, texture, lightMap, damageMap, stencil, shadow, shadowMap;
    private readonly Vector4[] lightData = new Vector4[MaxLights * ItemLightEffect.LightStride];
    private Matrix view, projection;
    private (bool On, Vector3 Colour, float Start, float End) fog;
    private int lightCount;

    internal HullDamageEffect(GraphicsDevice graphics, Texture2D stencilTexture)
    {
        effect = new Effect(graphics, Build());
        EffectParameter At(int index) => effect.Parameters[index];
        worldViewProj = At(WorldViewProjIndex);
        fogVector = At(FogVectorIndex);
        fogColor = At(FogColorIndex);
        diffuse = At(DiffuseIndex);
        damage = At(DamageIndex);
        channel = At(ChannelIndex);
        axisU = At(AxisUIndex);
        axisV = At(AxisVIndex);
        eye = At(EyeIndex);
        lights = At(LightsIndex);
        settings = At(SettingsIndex);
        texture = At(TextureIndex);
        lightMap = At(LightMapIndex);
        damageMap = At(DamageMapIndex);
        stencil = At(StencilIndex);
        shadow = At(ShadowIndex);
        shadowMap = At(ShadowMapIndex);
        stencil.SetValue(stencilTexture);
        Surface = effect.Techniques["Surface"];
        SurfaceLights = effect.Techniques["SurfaceLights"];
        ShadowedLights = effect.Techniques["ShadowedLights"];
        ShadowDepth = effect.Techniques["ShadowDepth"];
        Model = effect.Techniques["Model"];
    }

    internal Effect Effect => effect;
    internal EffectTechnique Surface { get; }
    internal EffectTechnique SurfaceLights { get; }
    private EffectTechnique ShadowedLights { get; }
    internal EffectTechnique ShadowDepth { get; }
    internal EffectTechnique Model { get; }

    /// <summary>Linear-clamped albedo, lightmap and damage map; the stencil wraps.</summary>
    internal static void PrepareSamplers(GraphicsDevice graphics)
    {
        graphics.SamplerStates[0] = SamplerState.LinearClamp;
        graphics.SamplerStates[1] = SamplerState.LinearClamp;
        graphics.SamplerStates[2] = SamplerState.LinearClamp;
        graphics.SamplerStates[3] = SamplerState.LinearWrap;
    }

    internal EffectTechnique LightTechnique(Texture2D? map, Vector4 parameters)
    {
        if (map is null) { return SurfaceLights; }
        shadowMap.SetValue(map);
        shadow.SetValue(parameters);
        effect.GraphicsDevice.SamplerStates[4] = SamplerState.PointClamp;
        return ShadowedLights;
    }

    internal void SetShadowFrame(Matrix viewMatrix, Matrix projectionMatrix, Vector3 position, float inverseRange)
    {
        view = viewMatrix;
        projection = projectionMatrix;
        fog = default;
        SetShadowWorld(Matrix.Identity, position, inverseRange);
    }

    // Shadow panels only scale along their slide axis and translate into the opening.
    internal void SetShadowWorld(Matrix world, Vector3 position, float inverseRange)
    {
        SetWorld(world);
        eye.SetValue(new Vector4(position - world.Translation, 1f));
        shadow.SetValue(new Vector4(world.M11, world.M22, world.M33, inverseRange));
    }

    /// <summary>Per-frame camera and fog, the same values the stock effects of this pass use.</summary>
    internal void SetFrame(Matrix viewMatrix, Matrix projectionMatrix, IEffectFog fogSource)
    {
        view = viewMatrix;
        projection = projectionMatrix;
        fog = (fogSource.FogEnabled, fogSource.FogColor, fogSource.FogStart, fogSource.FogEnd);
        fogColor.SetValue(new Vector4(fog.Colour, 1f));
        eye.SetValue(new Vector4(Matrix.Invert(view).Translation, 1f));
        SetWorld(Matrix.Identity);
    }

    /// <summary>Object-to-world transform for the next draws; the stencil follows the object's own space.</summary>
    internal void SetWorld(Matrix world)
    {
        Matrix worldView = world * view;
        worldViewProj.SetValue(worldView * projection);
        // BasicEffect's fog vector (EffectHelpers.SetFogVector): fog = saturate(dot(position, vector)).
        Vector4 vector = Vector4.Zero;
        if (fog.On && fog.Start != fog.End)
        {
            float scale = 1f / (fog.Start - fog.End);
            vector = new Vector4(worldView.M13 * scale, worldView.M23 * scale, worldView.M33 * scale, (worldView.M43 + fog.Start) * scale);
        }
        else if (fog.On)
        {
            vector = new Vector4(0f, 0f, 0f, 1f);
        }
        fogVector.SetValue(vector);
    }

    /// <summary>Carried and body-attached lights for <see cref="SurfaceLights"/>, as <see cref="ItemLightEffect"/> takes them.</summary>
    internal void SetLights(IReadOnlyList<ItemLights.Light> sources)
    {
        lightCount = Math.Min(sources.Count, MaxLights);
        Array.Clear(lightData);
        // Unused slots: no colour, and a point light so the cone math stays finite. The shader adds every slot.
        for (int i = lightCount; i < MaxLights; i++) { lightData[i * ItemLightEffect.LightStride + 1] = new Vector4(0f, 0f, 0f, -2f); }
        for (int i = 0; i < lightCount; i++)
        {
            ItemLights.Light light = sources[i];
            int at = i * ItemLightEffect.LightStride;
            lightData[at] = new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f));
            lightData[at + 1] = new Vector4(light.Direction, light.Spot ? light.EdgeAngle : -2f);
            lightData[at + 2] = new Vector4(light.Colour, light.Spot ? ItemLights.ConeFade : 1f);
            lightData[at + 3] = light.Room;
        }
        lights.SetValue(lightData);
    }

    /// <summary>
    /// A wall, deck or panel: its texture and tint, the lightmap it reads (scale 2 for vanilla's modulate, 1 for a
    /// white map), the damage-map channel it reads and the two axes its stencil runs along.
    /// </summary>
    internal void SetSurface(Texture2D albedo, Vector4 tint, Texture2D light, float lightScale, Texture2D map, Vector4 mapChannel,
        Vector3 u, Vector3 v, float uniformDamage, bool holes, float alphaReference)
    {
        texture.SetValue(albedo);
        diffuse.SetValue(tint);
        lightMap.SetValue(light);
        damageMap.SetValue(map);
        channel.SetValue(mapChannel);
        axisU.SetValue(new Vector4(u, 0f));
        axisV.SetValue(new Vector4(v, 0f));
        damage.SetValue(new Vector4(uniformDamage, StencilScale, holes ? 1f : 0f, alphaReference));
        settings.SetValue(new Vector4(lightCount, lightScale, 0f, 0f));
    }

    /// <summary>Vertex-coloured model triangles with one damage amount; stencil coordinates come with the vertices.</summary>
    internal void SetModel(Texture2D albedo, Vector3 tint, float uniformDamage, bool holes, float alphaReference)
    {
        texture.SetValue(albedo);
        diffuse.SetValue(new Vector4(tint, 1f));
        damage.SetValue(new Vector4(uniformDamage, StencilScale, holes ? 1f : 0f, alphaReference));
    }

    public void Dispose() => effect.Dispose();

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(HullDamageEffect).Assembly;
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
        writer.Write(unchecked((int)0x3D5F_3C69)); // effect cache key, unique to this effect

        // One constant buffer (register b0), laid out by packoffset in HullDamage.hlsl.
        writer.Write((byte)1);
        writer.Write("Parameters");
        writer.Write((short)(30 * 16));
        (int Parameter, int Register)[] layout =
        [
            (WorldViewProjIndex, 0), (FogVectorIndex, 4), (FogColorIndex, 5), (DiffuseIndex, 6), (DamageIndex, 7),
            (ChannelIndex, 8), (AxisUIndex, 9), (AxisVIndex, 10), (EyeIndex, 11), (LightsIndex, 12), (SettingsIndex, 28),
            (ShadowIndex, 29),
        ];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }

        (string Name, VertexElementUsage Usage, byte Index)[] surfaceInput =
            [("POSITION0", VertexElementUsage.Position, 0), ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0),
             ("TEXCOORD1", VertexElementUsage.TextureCoordinate, 1)];
        (string Name, VertexElementUsage Usage, byte Index)[] modelInput =
            [("POSITION0", VertexElementUsage.Position, 0), ("COLOR0", VertexElementUsage.Color, 0),
             ("TEXCOORD0", VertexElementUsage.TextureCoordinate, 0), ("TEXCOORD1", VertexElementUsage.TextureCoordinate, 1)];
        (string Name, int Parameter, byte Slot)[] allTextures =
            [("Texture", TextureIndex, 0), ("LightMap", LightMapIndex, 1), ("DamageMap", DamageMapIndex, 2), ("Stencil", StencilIndex, 3),
             ("ShadowMap", ShadowMapIndex, 4)];

        writer.Write((byte)7);
        VertexShader(Resource("HullDamage.surface.vs.bin"), surfaceInput);
        VertexShader(Resource("HullDamage.model.vs.bin"), modelInput);
        PixelShader(Resource("HullDamage.surface.ps.bin"), allTextures[..4]);
        PixelShader(Resource("HullDamage.lights.ps.bin"), [allTextures[0], allTextures[2], allTextures[3]]);
        PixelShader(Resource("HullDamage.model.ps.bin"), [allTextures[0], allTextures[3]]);
        PixelShader(Resource("HullDamage.shadowed.ps.bin"), [allTextures[0], allTextures[2], allTextures[3], allTextures[4]]);
        PixelShader(Resource("HullDamage.shadow.ps.bin"), [allTextures[0], allTextures[2], allTextures[3]]);

        WriteParameters(writer);

        writer.Write((byte)5);
        Technique("Surface", 0, 2);
        Technique("SurfaceLights", 0, 3);
        Technique("Model", 1, 4);
        Technique("ShadowedLights", 0, 5);
        Technique("ShadowDepth", 0, 6);
        writer.Flush();
        return memory.ToArray();

        void VertexShader(byte[] code, (string Name, VertexElementUsage Usage, byte Index)[] input)
        {
            writer.Write(true);
            writer.Write(code.Length);
            writer.Write(code);
            writer.Write((byte)0);                     // no samplers
            writer.Write((byte)1); writer.Write((byte)0); // constant buffer 0
            writer.Write((byte)input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                writer.Write(input[i].Name);
                writer.Write((byte)input[i].Usage);
                writer.Write(input[i].Index);
                writer.Write((short)i);
            }
        }

        void PixelShader(byte[] code, (string Name, int Parameter, byte Slot)[] textures)
        {
            writer.Write(false);
            writer.Write(code.Length);
            writer.Write(code);
            writer.Write((byte)textures.Length);
            foreach ((string name, int parameter, byte slot) in textures)
            {
                writer.Write((byte)0);   // Sampler2D
                writer.Write(slot);      // texture slot
                writer.Write(slot);      // sampler slot
                writer.Write(false);     // no sampler state of its own
                writer.Write(name);
                writer.Write((byte)parameter);
            }
            writer.Write((byte)1); writer.Write((byte)0); // constant buffer 0
            writer.Write((byte)0);                        // no attributes
        }

        void Technique(string name, byte vertex, byte pixel)
        {
            writer.Write(name);
            writer.Write((byte)0); // annotations
            writer.Write((byte)1);
            writer.Write("P0");
            writer.Write((byte)0); // annotations
            writer.Write(vertex);
            writer.Write(pixel);
            writer.Write(false); writer.Write(false); writer.Write(false); // blend, depth and raster states come from the device
        }
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)17);
        Matrix(writer, "WorldViewProj");
        Vector(writer, "FogVector");
        Vector(writer, "FogColor");
        Vector(writer, "DiffuseColor");
        Vector(writer, "Damage");
        Vector(writer, "ChannelMask");
        Vector(writer, "AxisU");
        Vector(writer, "AxisV");
        Vector(writer, "Eye");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Lights");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(MaxLights * ItemLightEffect.LightStride));
        for (int i = 0; i < MaxLights * ItemLightEffect.LightStride; i++) { Vector(writer, ""); }
        writer.Write((byte)0);
        Vector(writer, "Settings");
        foreach (string name in new[] { "Texture", "LightMap", "DamageMap", "Stencil" }) { Texture(writer, name); }
        Vector(writer, "Shadow");
        Texture(writer, "ShadowMap");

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
