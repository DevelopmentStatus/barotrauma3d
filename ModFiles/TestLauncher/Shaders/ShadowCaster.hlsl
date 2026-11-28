// Dynamic shadow casters for the 3D light shadow atlas (ItemShadowAtlas.cs): props, characters and creatures.
// Writes the same radial depth as HullDamage.hlsl's ShadowDepthPS (distance from the light / range, in two UNORM
// channels), so the receivers' ItemShadows.hlsli lookup treats every caster alike. Alpha-tested: grates, rungs and
// cut-out sprites cast their holes. Compiled with fxc for D3D feature level 9_3 and wrapped into MonoGame's MGFX
// container by ShadowCasterEffect.cs.
//
// Techniques: Mesh (one world matrix, stream 0 POSITION/TEXCOORD0), Instanced (stream 1 holds a row-vector world
// matrix per copy, as PropInstanced.hlsl), Skinned (the bone palette of CharacterModels.Gpu.cs / Skinned.hlsl),
// Rock (exterior terrain chunks: position only, one world matrix; drawn with a blank texture so nothing is clipped).

#define MAX_BONES 60

cbuffer Parameters : register(b0)
{
    float4x4 ViewProj : packoffset(c0);
    float4x4 World : packoffset(c4);
    // xyz light position, w 1 / range
    float4 Light : packoffset(c8);
    // x reference alpha (0-1), y main bone, zw texture offset
    float4 Settings : packoffset(c9);
};

cbuffer Bones : register(b1)
{
    float4 Palette[MAX_BONES * 4] : packoffset(c0);
};

Texture2D Texture : register(t0);
sampler TextureSampler : register(s0);

struct VSOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
    float3 WorldPos : TEXCOORD1;
};

VSOut Output(float3 world, float2 uv)
{
    VSOut output;
    output.Position = mul(float4(world, 1), ViewProj);
    output.Uv = uv + Settings.zw;
    output.WorldPos = world;
    return output;
}

VSOut MeshVS(float4 position : POSITION0, float2 uv : TEXCOORD0)
{
    return Output(mul(position, World).xyz, uv);
}

VSOut RockVS(float4 position : POSITION0)
{
    return Output(mul(position, World).xyz, float2(0, 0));
}

VSOut InstancedVS(float3 position : POSITION0, float2 uv : TEXCOORD0, float4 w0 : TEXCOORD1, float4 w1 : TEXCOORD2,
    float4 w2 : TEXCOORD3, float4 w3 : TEXCOORD4)
{
    float4x4 world = float4x4(w0, w1, w2, w3);
    return Output(mul(float4(position, 1), world).xyz, uv);
}

VSOut SkinnedVS(float3 position : POSITION0, float2 uv : TEXCOORD0, float4 indices : BLENDINDICES0, float4 weights : BLENDWEIGHT0)
{
    // Same blending and severed/unposed remapping as Skinned.hlsl, positions only.
    int main = (int)Settings.y;
    float group = Palette[main * 4 + 3].w;
    float4 p = float4(position, 1);
    float3 blended = 0;
    float used = 0;
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float w = weights[i];
        int b = (int)(indices[i] + 0.5);
        b = abs(Palette[b * 4 + 3].w - group) < 0.5 ? b : main;
        blended += float3(dot(p, Palette[b * 4]), dot(p, Palette[b * 4 + 1]), dot(p, Palette[b * 4 + 2])) * w;
        used += w;
    }
    if (used > 1e-5) { blended /= used; }
    return Output(blended, uv);
}

float4 DepthPS(VSOut input) : SV_Target0
{
    clip(Texture.Sample(TextureSampler, input.Uv).a - Settings.x);
    float depth = min(length(input.WorldPos - Light.xyz) * Light.w, 0.99999);
    float low = frac(depth * 255);
    return float4(depth - low / 255, low, 0, 1);
}
