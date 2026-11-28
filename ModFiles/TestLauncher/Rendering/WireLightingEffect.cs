using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>Faces cached wall ribbons towards the camera and lights them from the ship lightmap and item lights.</summary>
internal sealed class WireLightingEffect : IDisposable
{
    internal const int MaxLights = ItemLightEffect.MaxLights;
    private const int LightVectors = MaxLights * ItemLightEffect.LightStride;
    private const int CameraIndex = 7;
    private const int CameraRegister = 9 + LightVectors;
    private const int MapIndex = 8;
    private readonly Vector4[] lightData = new Vector4[LightVectors];

    internal WireLightingEffect(GraphicsDevice graphics) => Effect = new Effect(graphics, Build());
    internal Effect Effect { get; }

    internal void SetFrame(AlphaTestEffect scene, LightGrid grid, Texture2D map, Vector3 camera)
    {
        Matrix view = scene.View;
        Effect.Parameters[0].SetValue(view * scene.Projection);
        Vector4 fog = Vector4.Zero;
        if (scene.FogEnabled)
        {
            if (scene.FogStart == scene.FogEnd) { fog.W = 1f; }
            else
            {
                float scale = 1f / (scene.FogStart - scene.FogEnd);
                fog = new Vector4(view.M13 * scale, view.M23 * scale, view.M33 * scale, (view.M43 + scene.FogStart) * scale);
            }
        }
        Effect.Parameters[1].SetValue(fog);
        Effect.Parameters[2].SetValue(new Vector4(scene.FogColor, 1f));
        Vector2 uv = grid.Uv(Vector2.Zero);
        Effect.Parameters[3].SetValue(new Vector4(grid.Uv(Vector2.UnitX).X - uv.X, grid.Uv(Vector2.UnitY).Y - uv.Y, uv.X, uv.Y));
        Effect.Parameters[CameraIndex].SetValue(new Vector4(camera, WallWireVertex.MaxDepthOverhang));
        Effect.Parameters[MapIndex].SetValue(map);
    }

    internal void SetOrigin(Vector2 origin) => Effect.Parameters[4].SetValue(new Vector4(origin.X, origin.Y, 0f, 0f));

    internal void SetLights(List<ItemLights.Light> lights, int first)
    {
        int count = Math.Min(MaxLights, lights.Count - first);
        Array.Clear(lightData);
        for (int i = 0; i < count; i++)
        {
            ItemLights.Light light = lights[first + i];
            int at = i * ItemLightEffect.LightStride;
            lightData[at] = new Vector4(light.Position, 1f / MathF.Max(light.Range, 0.01f));
            lightData[at + 1] = new Vector4(light.Direction, light.Spot ? light.EdgeAngle : -2f);
            lightData[at + 2] = new Vector4(light.Colour, light.Spot ? ItemLights.ConeFade : 1f);
            lightData[at + 3] = light.Room;
        }
        Effect.Parameters[5].SetValue(new Vector4(count, first == 0 ? 1f : 0f, 0f, 0f));
        Effect.Parameters[6].SetValue(lightData);
    }

    public void Dispose() => Effect.Dispose();

    private static byte[] Build()
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("MGFX"u8);
        writer.Write((byte)8);
        writer.Write((byte)1);
        writer.Write(0x6A7D_025D);

        writer.Write((byte)1); // Constant buffer b0, laid out in WireLighting.hlsl.
        writer.Write("Parameters");
        writer.Write((short)((CameraRegister + 1) * 16));
        writer.Write((byte)8);
        for (int i = 0; i < CameraIndex; i++)
        {
            writer.Write((byte)i);
            writer.Write((ushort)((i == 0 ? 0 : i + 3) * 16));
        }
        writer.Write((byte)CameraIndex);
        writer.Write((ushort)(CameraRegister * 16));

        writer.Write((byte)2);
        Shader(true, "WireLighting.vs.bin");
        writer.Write((byte)0); // Vertex samplers.
        BindConstants();
        writer.Write((byte)3);
        Attribute("POSITION0", VertexElementUsage.Position, 0);
        Attribute("COLOR0", VertexElementUsage.Color, 1);
        Attribute("TEXCOORD0", VertexElementUsage.TextureCoordinate, 2);

        Shader(false, "WireLighting.ps.bin");
        writer.Write((byte)1); // Pixel samplers.
        writer.Write((byte)0); // Sampler2D.
        writer.Write((byte)0); // Texture slot.
        writer.Write((byte)0); // Sampler slot.
        writer.Write(false); // Sampler state comes from the device.
        writer.Write("Lightmap");
        writer.Write((byte)MapIndex);
        BindConstants();
        writer.Write((byte)0);

        writer.Write((byte)9);
        Parameter(EffectParameterClass.Matrix, EffectParameterType.Single, "ViewProj", 4, 4);
        foreach (string name in new[] { "FogVector", "FogColor", "LightUv", "Offset", "Settings" })
        {
            Parameter(EffectParameterClass.Vector, EffectParameterType.Single, name, 1, 4);
        }
        Parameter(EffectParameterClass.Vector, EffectParameterType.Single, "Lights", 1, 4, LightVectors);
        Parameter(EffectParameterClass.Vector, EffectParameterType.Single, "Camera", 1, 4);
        Parameter(EffectParameterClass.Object, EffectParameterType.Texture2D, "Lightmap", 0, 0);

        writer.Write((byte)1); // One technique and pass.
        writer.Write("WireLighting");
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write("P0");
        writer.Write((byte)0);
        writer.Write((byte)0); // Vertex shader index.
        writer.Write((byte)1); // Pixel shader index.
        writer.Write(false);
        writer.Write(false);
        writer.Write(false);
        writer.Flush();
        return memory.ToArray();

        void Shader(bool vertex, string resource)
        {
            using Stream stream = typeof(WireLightingEffect).Assembly.GetManifestResourceStream(resource)!;
            using var bytecode = new MemoryStream();
            stream.CopyTo(bytecode);
            writer.Write(vertex);
            writer.Write((int)bytecode.Length);
            writer.Write(bytecode.ToArray());
        }

        void BindConstants()
        {
            writer.Write((byte)1);
            writer.Write((byte)0);
        }

        void Attribute(string name, VertexElementUsage usage, short register)
        {
            writer.Write(name);
            writer.Write((byte)usage);
            writer.Write((byte)0);
            writer.Write(register);
        }

        void Parameter(EffectParameterClass kind, EffectParameterType type, string name, byte rows, byte columns, byte elements = 0)
        {
            writer.Write((byte)kind);
            writer.Write((byte)type);
            writer.Write(name);
            writer.Write("");
            writer.Write((byte)0);
            writer.Write(rows);
            writer.Write(columns);
            writer.Write(elements);
            for (int i = 0; i < elements; i++)
            {
                Parameter(EffectParameterClass.Vector, EffectParameterType.Single, "", 1, 4);
            }
            writer.Write((byte)0);
            if (elements == 0 && type == EffectParameterType.Single)
            {
                for (int i = 0; i < rows * columns; i++) { writer.Write(0f); }
            }
        }
    }
}
