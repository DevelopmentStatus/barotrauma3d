using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Characters and creatures as occluders for the 3D light shadows. The shadow atlas renders before this frame's
/// models are posed, so it draws the previous frame's GPU-skinned draws with their bone palettes (cleared only when
/// the next frame starts queueing). Skinned on the GPU in the caster shader; CPU-skinned models and the first-person
/// arms don't cast. A limb whose bone sits right at the light (the hand holding a flashlight) is skipped for that
/// light, so it doesn't cover the lens.
/// </summary>
internal sealed partial class CharacterModels : IShadowCaster
{
    /// <summary>Radius around a draw's main bone that holds the whole limb mesh (frustum and range tests).</summary>
    private const float LimbReach = 0.8f;

    /// <summary>Limbs whose bone is this close to a light don't block it.</summary>
    private const float LensClearance = 0.35f;

    private readonly List<(SkinnedDraw Draw, BoundingSphere Sphere)> shadowDraws = [];
    private int shadowDrawCalls, lastShadowDrawCalls, shadowCharacters;

    public bool BeginShadowLight(GraphicsDevice graphics, in ItemLights.Light light)
    {
        shadowDraws.Clear();
        if (gpuOpaque.Count == 0 || skinnedEffect is null) { return false; }
        float reach = light.Range + LimbReach;
        foreach (SkinnedDraw draw in gpuOpaque)
        {
            if (draw.Palette >= paletteCount || draw.Texture.IsDisposed) { continue; }
            Vector4[] palette = palettes[draw.Palette];
            int b = draw.Main * 4;
            var bone = new Vector3(palette[b].W, palette[b + 1].W, palette[b + 2].W);
            float distance = Vector3.Distance(bone, light.Position);
            if (distance > reach || distance < LensClearance) { continue; }
            // Outside the light's cone a limb can't shadow anything the light reaches.
            if (!ItemLights.ReachesSphere(light, bone, LimbReach)) { continue; }
            shadowDraws.Add((draw, new BoundingSphere(bone, LimbReach)));
        }
        return shadowDraws.Count > 0;
    }

    public void DrawShadowFace(GraphicsDevice graphics, ShadowCasterEffect effect, BoundingFrustum frustum)
    {
        int current = -1;
        foreach ((SkinnedDraw draw, BoundingSphere sphere) in shadowDraws)
        {
            if (!frustum.Intersects(sphere)) { continue; }
            if (draw.Palette != current)
            {
                effect.UseSkinned(palettes[draw.Palette]);
                current = draw.Palette;
            }
            effect.SetDraw(draw.Texture, 0.5f, draw.Main, draw.UvOffset);
            effect.Apply();
            graphics.SetVertexBuffer(draw.Primitive.Vertices);
            graphics.Indices = draw.Primitive.Indices;
            graphics.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, draw.Primitive.Triangles);
            shadowDrawCalls++;
        }
    }

    /// <summary>Ends a frame's shadow statistics; called from <see cref="ClearGpu"/>.</summary>
    private void EndShadowFrame()
    {
        lastShadowDrawCalls = shadowDrawCalls;
        shadowDrawCalls = 0;
        shadowCharacters = paletteCount;
        shadowDraws.Clear();
    }

    public string ShadowSummary => skinnedEffect is null
        ? "characters off (CPU skinning)"
        : $"{shadowCharacters} characters ({lastShadowDrawCalls} skinned draws)";
}
