using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// GPU skinning for the ragdoll-driven models (Shaders/Skinned.hlsl). Built the same way as
/// <see cref="ItemLightEffect"/>: fxc bytecode for feature level 9_3, embedded, and wrapped in MonoGame's MGFX
/// container (version 8, DirectX profile). Two constant buffers: b0 holds the per-draw values and b1 the
/// bone palette, so switching primitive within one character does not re-upload the palette.
/// </summary>
internal sealed class SkinnedModelEffect : IDisposable
{
    /// <summary>Palette slots. The last one is reserved for joints that map to no ragdoll limb.</summary>
    internal const int MaxBones = 60;
    internal const int UnmappedBone = MaxBones - 1;

    // Parameter indices, in the order WriteParameters writes them.
    private const int ViewProjIndex = 0, FogVectorIndex = 1, FogColorIndex = 2, SettingsIndex = 3, DiffuseIndex = 4,
        MaterialIndex = 5, PaletteIndex = 6, TextureIndex = 7, LightInfoIndex = 8, EyeIndex = 9, ShadowIndex = 10,
        LightsIndex = 11, ShadowMapIndex = 12;

    /// <summary>Lights per additive pass (Skinned.hlsl's MAX_LIGHTS); a shadowed pass uses only the first.</summary>
    internal const int MaxLights = 4;

    private readonly Effect effect;
    private readonly EffectParameter viewProj, fogVector, fogColor, settings, diffuse, material, palette, texture,
        lightInfo, eye, shadow, lights, shadowMap;
    private readonly Vector4[] lightData = new Vector4[MaxLights * 4];
    private float referenceAlpha;

    internal SkinnedModelEffect(GraphicsDevice graphics)
    {
        effect = new Effect(graphics, Build());
        viewProj = effect.Parameters[ViewProjIndex];
        fogVector = effect.Parameters[FogVectorIndex];
        fogColor = effect.Parameters[FogColorIndex];
        settings = effect.Parameters[SettingsIndex];
        diffuse = effect.Parameters[DiffuseIndex];
        material = effect.Parameters[MaterialIndex];
        palette = effect.Parameters[PaletteIndex];
        texture = effect.Parameters[TextureIndex];
        lightInfo = effect.Parameters[LightInfoIndex];
        eye = effect.Parameters[EyeIndex];
        shadow = effect.Parameters[ShadowIndex];
        lights = effect.Parameters[LightsIndex];
        shadowMap = effect.Parameters[ShadowMapIndex];
    }

    /// <summary>The plain pass: lightmap shade per bone.</summary>
    internal void UseBase() => effect.CurrentTechnique = effect.Techniques[0];

    /// <summary>
    /// An additive 3D light pass, per pixel: up to four lights, or one light tested against the shadow atlas
    /// (<paramref name="shadowAtlas"/> set). Call after <see cref="SetFrame"/>.
    /// </summary>
    internal void UseLights(IReadOnlyList<ItemLights.Light> sources, Vector3 eyePosition, Texture2D? shadowAtlas, Vector4 shadowParameters)
    {
        int count = Math.Min(sources.Count, MaxLights);
        Array.Clear(lightData);
        for (int i = 0; i < count; i++)
        {
            ItemLights.Light light = sources[i];
            lightData[i * 4] = new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f));
            lightData[i * 4 + 1] = new Vector4(light.Direction, light.Spot ? light.EdgeAngle : -2f);
            lightData[i * 4 + 2] = new Vector4(light.Colour, light.Spot ? ItemLights.ConeFade : 1f);
            lightData[i * 4 + 3] = light.Room;
        }
        lights.SetValue(lightData);
        lightInfo.SetValue(new Vector4(count, 0f, 0f, 0f));
        eye.SetValue(new Vector4(eyePosition, 1f));
        if (shadowAtlas is not null)
        {
            shadowMap.SetValue(shadowAtlas);
            shadow.SetValue(shadowParameters);
            effect.GraphicsDevice.SamplerStates[1] = SamplerState.PointClamp;
        }
        effect.CurrentTechnique = effect.Techniques[shadowAtlas is not null ? 2 : 1];
    }

    /// <summary>Copies the camera, fog and diffuse colour from the cut-out effect the CPU path would draw with.</summary>
    internal void SetFrame(AlphaTestEffect source, Vector3 diffuseColor, int alphaReference)
    {
        Matrix worldView = source.World * source.View;
        viewProj.SetValue(worldView * source.Projection);
        Vector4 fog = Vector4.Zero;
        if (source.FogEnabled)
        {
            // MonoGame's EffectHelpers.SetFogVector.
            if (source.FogStart == source.FogEnd) { fog = new Vector4(0f, 0f, 0f, 1f); }
            else
            {
                float scale = 1f / (source.FogStart - source.FogEnd);
                fog = new Vector4(worldView.M13 * scale, worldView.M23 * scale, worldView.M33 * scale, (worldView.M43 + source.FogStart) * scale);
            }
        }
        fogVector.SetValue(fog);
        fogColor.SetValue(new Vector4(source.FogColor, 1f));
        diffuse.SetValue(new Vector4(diffuseColor, 1f));
        referenceAlpha = alphaReference / 255f;
        UseBase();
    }

    internal void SetReferenceAlpha(int alphaReference) => referenceAlpha = alphaReference / 255f;

    internal void SetPalette(Vector4[] bones) => palette.SetValue(bones);

    internal void SetDraw(Texture2D surface, Vector4 colour, int mainBone, Vector2 uvOffset)
    {
        texture.SetValue(surface);
        material.SetValue(colour);
        settings.SetValue(new Vector4(referenceAlpha, mainBone, uvOffset.X, uvOffset.Y));
    }

    internal void Apply() => effect.CurrentTechnique.Passes[0].Apply();

    public void Dispose() => effect.Dispose();

    private static byte[] Resource(string name)
    {
        Assembly assembly = typeof(SkinnedModelEffect).Assembly;
        string full = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith(name, StringComparison.Ordinal));
        using Stream stream = assembly.GetManifestResourceStream(full)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] Build()
    {
        byte[] vertex = Resource("Skinned.vs.bin");
        byte[] pixel = Resource("Skinned.ps.bin");
        byte[] lightsPixel = Resource("Skinned.lights.ps.bin");
        byte[] shadowedPixel = Resource("Skinned.shadowed.ps.bin");
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write((byte)'M'); writer.Write((byte)'G'); writer.Write((byte)'F'); writer.Write((byte)'X');
        writer.Write((byte)8); // MGFX version read by the game's MonoGame build
        writer.Write((byte)1); // DirectX 11 profile
        writer.Write(unchecked((int)0x5D1A_3E71)); // effect cache key, unique to this effect

        // Constant buffers, laid out by packoffset in Skinned.hlsl.
        writer.Write((byte)2);
        writer.Write("Parameters");
        writer.Write((short)(28 * 16));
        (int Parameter, int Register)[] layout =
        [
            (ViewProjIndex, 0), (FogVectorIndex, 4), (FogColorIndex, 5), (SettingsIndex, 6), (DiffuseIndex, 7), (MaterialIndex, 8),
            (LightInfoIndex, 9), (EyeIndex, 10), (ShadowIndex, 11), (LightsIndex, 12),
        ];
        writer.Write((byte)layout.Length);
        foreach ((int parameter, int register) in layout)
        {
            writer.Write((byte)parameter);
            writer.Write((ushort)(register * 16));
        }
        writer.Write("Bones");
        writer.Write((short)(MaxBones * 4 * 16));
        writer.Write((byte)1);
        writer.Write((byte)PaletteIndex);
        writer.Write((ushort)0);

        writer.Write((byte)4);
        // Vertex shader: no samplers, constant buffers 0 (slot b0) and 1 (slot b1).
        writer.Write(true);
        writer.Write(vertex.Length);
        writer.Write(vertex);
        writer.Write((byte)0);
        writer.Write((byte)2); writer.Write((byte)0); writer.Write((byte)1);
        writer.Write((byte)5);
        writer.Write("POSITION0"); writer.Write((byte)VertexElementUsage.Position); writer.Write((byte)0); writer.Write((short)0);
        writer.Write("NORMAL0"); writer.Write((byte)VertexElementUsage.Normal); writer.Write((byte)0); writer.Write((short)1);
        writer.Write("TEXCOORD0"); writer.Write((byte)VertexElementUsage.TextureCoordinate); writer.Write((byte)0); writer.Write((short)2);
        writer.Write("BLENDINDICES0"); writer.Write((byte)VertexElementUsage.BlendIndices); writer.Write((byte)0); writer.Write((short)3);
        writer.Write("BLENDWEIGHT0"); writer.Write((byte)VertexElementUsage.BlendWeight); writer.Write((byte)0); writer.Write((short)4);
        // Pixel shaders: the surface texture in t0/s0 (sampler state left to the device), constant buffer 0; the
        // shadowed light pass also reads the shadow atlas in t1/s1.
        PixelShader(pixel, shadows: false);
        PixelShader(lightsPixel, shadows: false);
        PixelShader(shadowedPixel, shadows: true);

        WriteParameters(writer);

        writer.Write((byte)3);
        Technique("Skinned", 1);
        Technique("SkinnedLights", 2);
        Technique("SkinnedShadowedLights", 3);
        writer.Flush();
        return memory.ToArray();

        void PixelShader(byte[] code, bool shadows)
        {
            writer.Write(false);
            writer.Write(code.Length);
            writer.Write(code);
            writer.Write((byte)(shadows ? 2 : 1));
            Sampler(0, "Texture", TextureIndex);
            if (shadows) { Sampler(1, "ShadowMap", ShadowMapIndex); }
            writer.Write((byte)1); writer.Write((byte)0);
            writer.Write((byte)0);
        }

        void Sampler(int slot, string name, int parameter)
        {
            writer.Write((byte)0); // Sampler2D
            writer.Write((byte)slot); // texture slot
            writer.Write((byte)slot); // sampler slot
            writer.Write(false);   // no sampler state of its own
            writer.Write(name);
            writer.Write((byte)parameter);
        }

        void Technique(string name, int pixelShader)
        {
            writer.Write(name);
            writer.Write((byte)0); // annotations
            writer.Write((byte)1);
            writer.Write("P0");
            writer.Write((byte)0); // annotations
            writer.Write((byte)0); // vertex shader index
            writer.Write((byte)pixelShader);
            writer.Write(false); writer.Write(false); writer.Write(false); // blend, depth and raster states come from the device
        }
    }

    private static void WriteParameters(BinaryWriter writer)
    {
        writer.Write((byte)13);
        Matrix(writer, "ViewProj");
        Vector(writer, "FogVector");
        Vector(writer, "FogColor");
        Vector(writer, "Settings");
        Vector(writer, "Diffuse");
        Vector(writer, "Material");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Palette");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(MaxBones * 4));
        for (int i = 0; i < MaxBones * 4; i++) { Vector(writer, ""); }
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
        Vector(writer, "LightInfo");
        Vector(writer, "Eye");
        Vector(writer, "Shadow");
        writer.Write((byte)EffectParameterClass.Vector);
        writer.Write((byte)EffectParameterType.Single);
        writer.Write("Lights");
        writer.Write("");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)4);
        writer.Write((byte)(MaxLights * 4));
        for (int i = 0; i < MaxLights * 4; i++) { Vector(writer, ""); }
        writer.Write((byte)0);
        writer.Write((byte)EffectParameterClass.Object);
        writer.Write((byte)EffectParameterType.Texture2D);
        writer.Write("ShadowMap");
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
