using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The ray-marched beam pass (Shaders/VolumetricBeams.hlsl): fxc bytecode for feature level 9_3, embedded, and wrapped
/// in MonoGame's MGFX container (version 8, DirectX profile) like <see cref="ItemLightEffect"/>.
/// </summary>
internal sealed class VolumetricBeamEffect : IDisposable
{
    /// <summary>March steps the pixel shader takes per pass (its STEPS); more steps draw the cone again.</summary>
    internal const int StepsPerPass = 4;

    private const int ViewProjIndex = 0, EyeIndex = 1, LightPosIndex = 2, LightDirIndex = 3, LightColourIndex = 4,
        MediumIndex = 5, ViewIndex = 6, FogIndex = 7, ShadowIndex = 8, MarchIndex = 9, DepthIndex = 10, ShadowMapIndex = 11,
        NoiseIndex = 12, RoomIndex = 13, HullMapIndex = 14, HullIndex = 15;

    private readonly Effect effect;
    private readonly EffectParameter viewProj, eye, lightPos, lightDir, lightColour, medium, view, fog, shadow, march,
        depth, shadowMap, noise, room, hullMap, hull;

    internal VolumetricBeamEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        viewProj = effect.Parameters[ViewProjIndex];
        eye = effect.Parameters[EyeIndex];
        lightPos = effect.Parameters[LightPosIndex];
        lightDir = effect.Parameters[LightDirIndex];
        lightColour = effect.Parameters[LightColourIndex];
        medium = effect.Parameters[MediumIndex];
        view = effect.Parameters[ViewIndex];
        fog = effect.Parameters[FogIndex];
        shadow = effect.Parameters[ShadowIndex];
        march = effect.Parameters[MarchIndex];
        depth = effect.Parameters[DepthIndex];
        shadowMap = effect.Parameters[ShadowMapIndex];
        noise = effect.Parameters[NoiseIndex];
        room = effect.Parameters[RoomIndex];
        hullMap = effect.Parameters[HullMapIndex];
        hull = effect.Parameters[HullIndex];
    }

    /// <param name="medium">x density, y extinction per density, z phase anisotropy, w noise strength.</param>
    /// <param name="viewSettings">x 1 / depth view range, y edge exponent, z noise scale, w jitter.</param>
    internal void SetFrame(Matrix viewProjection, Vector3 eyePosition, float time, Vector4 medium, Vector4 viewSettings,
        (bool On, float Start, float End) fogRange, Texture2D depthView, Texture2D noiseTexture, Texture2D hullTable)
    {
        viewProj.SetValue(viewProjection);
        eye.SetValue(new Vector4(eyePosition, time));
        this.medium.SetValue(medium);
        view.SetValue(viewSettings);
        fog.SetValue(new Vector4(fogRange.Start, fogRange.End, fogRange.On ? 1f : 0f, 0f));
        depth.SetValue(depthView);
        noise.SetValue(noiseTexture);
        hullMap.SetValue(hullTable);
    }

    /// <param name="edgeCos">Cosine of the angle where the beam has faded out.</param>
    /// <param name="inverseEdge">1 / that angle in radians.</param>
    /// <param name="map">The shadow atlas when this light has a row in it, otherwise null.</param>
    /// <param name="hullRow">The light's row in the hull occlusion table: x its v coordinate, z the reach its distances
    /// are fractions of, w the outer skin's half-depth (see <see cref="BeamHullOcclusion"/>).</param>
    internal void SetLight(in ItemLights.Light light, Vector3 colour, float edgeCos, float inverseEdge, Texture2D? map, Vector4 shadowParameters,
        Texture2D fallbackMap, Vector4 hullRow)
    {
        lightPos.SetValue(new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f)));
        lightDir.SetValue(new Vector4(light.Direction, edgeCos));
        lightColour.SetValue(new Vector4(colour, inverseEdge));
        // A lamp's beam or glow stays in its room (Light.Room is a huge box for unconfined lights).
        room.SetValue(light.Room);
        // The shader wants 1 / the outer half-depth in y.
        hull.SetValue(hullRow with { Y = 1f / MathF.Max(hullRow.W, 0.01f) });
        // A sampler needs a texture even when the shader skips it (Shadow.x < 0).
        shadowMap.SetValue(map ?? fallbackMap);
        // The hard tap's bias in depth units (distance / range): 12 cm plus 0.4% of the range, at most 2% of it.
        float bias = MathF.Min(0.02f, 0.12f / MathF.Max(light.Range, 0.01f) + 0.004f);
        shadow.SetValue(map is null ? new Vector4(-1f, 1f, 0.5f, 0f) : shadowParameters with { W = bias });
    }

    /// <param name="point">The sphere march for a point light (PointPS) instead of the cone (MarchPS).</param>
    /// <summary>The medium around the next light: water or air (x density, y extinction, z anisotropy, w noise).</summary>
    internal void SetMedium(Vector4 value) => medium.SetValue(value);

    internal void Apply(int firstStep, int totalSteps, bool point)
    {
        march.SetValue(new Vector4(firstStep, totalSteps, 0f, 0f));
        effect.CurrentTechnique = effect.Techniques[point ? 1 : 0];
        effect.CurrentTechnique.Passes[0].Apply();
    }

    public void Dispose() => effect.Dispose();

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(VolumetricBeamEffect).Assembly;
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
        writer.Write((byte)8);
        writer.Write((byte)1);
        writer.Write(unchecked((int)0x5B3A_71CA)); // effect cache key, unique to this effect

        // One constant buffer (b0), laid out by packoffset in VolumetricBeams.hlsl.
        writer.Write((byte)1);
        writer.Write("Parameters");
        writer.Write((short)(15 * 16));
        (int Parameter, int Register)[] layout =
        [
            (ViewProjIndex, 0), (EyeIndex, 4), (LightPosIndex, 5), (LightDirIndex, 6), (LightColourIndex, 7), (MediumIndex, 8),
            (ViewIndex, 9), (FogIndex, 10), (ShadowIndex, 11), (MarchIndex, 12), (RoomIndex, 13), (HullIndex, 14),
        ];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }

        writer.Write((byte)3);
        // Vertex shader: POSITION0 only.
        WriteShader(true, "VolumetricBeams.vs.bin");
        writer.Write((byte)0);
        writer.Write((byte)1); writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write("POSITION0"); writer.Write((byte)VertexElementUsage.Position); writer.Write((byte)0); writer.Write((short)0);
        // Pixel shaders: depth view, shadow atlas, noise, hull occlusion. The cone march, then the sphere march.
        PixelShader("VolumetricBeams.ps.bin");
        PixelShader("VolumetricBeams.point.ps.bin");

        WriteParameters(writer);
        writer.Write((byte)2);
        Technique("March", 1);
        Technique("Point", 2);
        writer.Flush();
        return memory.ToArray();

        void PixelShader(string resource)
        {
            WriteShader(false, resource);
            writer.Write((byte)4);
            Sampler("Depth", 0, DepthIndex);
            Sampler("ShadowMap", 1, ShadowMapIndex);
            Sampler("Noise", 2, NoiseIndex);
            Sampler("HullMap", 3, HullMapIndex);
            writer.Write((byte)1); writer.Write((byte)0);
            writer.Write((byte)0);
        }

        void Technique(string name, byte pixel)
        {
            writer.Write(name); writer.Write((byte)0);
            writer.Write((byte)1);
            writer.Write("P0"); writer.Write((byte)0);
            writer.Write((byte)0); writer.Write(pixel);
            writer.Write(false); writer.Write(false); writer.Write(false);
        }

        void Sampler(string name, byte slot, int parameter)
        {
            writer.Write((byte)0); // Sampler2D
            writer.Write(slot); writer.Write(slot); writer.Write(false);
            writer.Write(name); writer.Write((byte)parameter);
        }

        void WriteShader(bool vertex, string resource)
        {
            byte[] code = Resource(resource);
            writer.Write(vertex); writer.Write(code.Length); writer.Write(code);
        }
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)16);
        Matrix(writer, "ViewProj");
        foreach (string name in new[] { "Eye", "LightPos", "LightDir", "LightColour", "Medium", "View", "Fog", "Shadow", "March" })
        {
            Vector(writer, name);
        }
        Texture(writer, "Depth");
        Texture(writer, "ShadowMap");
        Texture(writer, "Noise");
        Vector(writer, "Room");
        Texture(writer, "HullMap");
        Vector(writer, "Hull");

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
