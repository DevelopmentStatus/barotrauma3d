// GPU skinning for the ragdoll-driven character and creature models (CharacterModels.Gpu.cs).
// Reproduces the CPU path it replaces: up to four bone weights, a per-bone ship-lightmap sample, the fixed
// directional shade, AlphaTestEffect's cut-out test and its linear fog. Compiled with fxc for D3D feature
// level 9_3 and wrapped into MonoGame's MGFX container by SkinnedModelEffect.cs.

#define MAX_BONES 60
#define MAX_LIGHTS 4
#define SPILL 0.3
// sqrt(2 - 2 * 0.45): about 63 degrees.
#define SPILL_ANGLE 1.0488

// Per draw: cheap to update between the draws of one character.
cbuffer Parameters : register(b0)
{
    float4x4 ViewProj : packoffset(c0);
    // dot(float4(world, 1), FogVector) is the fog factor (MonoGame's BasicEffect convention).
    float4 FogVector : packoffset(c4);
    float4 FogColor : packoffset(c5);
    // x reference alpha (0-1), y main bone, zw texture offset
    float4 Settings : packoffset(c6);
    // rgb effect diffuse colour (2 under the ship lightmap)
    float4 Diffuse : packoffset(c7);
    // the primitive's base colour times the character tint
    float4 Material : packoffset(c8);
    // 3D light passes (LightsPS / ShadowedLightsPS): x light count
    float4 LightInfo : packoffset(c9);
    float4 Eye : packoffset(c10);
    float4 Shadow : packoffset(c11);
    // Per light, as ItemLights.hlsl: [0] position, 1/range; [1] direction, cone outer cosine (-2 = omni);
    // [2] colour, cone inner cosine; [3] room box.
    float4 Lights[MAX_LIGHTS * 4] : packoffset(c12);
};

// Per character: the bone palette. Bone b: [b*4+0..2] the first three columns of its row-vector matrix,
// [b*4+3] rgb lightmap sample, w group (-1 unposed, 0 attached, 1 severed). A weight whose bone is in a
// different group than the main bone moves with the main bone instead, so a severed limb never drags its
// old neighbour along and an unposed bone never moves anything.
cbuffer Bones : register(b1)
{
    float4 Palette[MAX_BONES * 4] : packoffset(c0);
};

Texture2D Texture : register(t0);
sampler TextureSampler : register(s0);
#define SHADOW_SLOT t1
#define SHADOW_SAMPLER s1
#include "ItemShadows.hlsli"

static const float3 LightDirection = float3(0.3491, 0.8479, 0.3990); // normalize(0.35, 0.85, 0.4), as CharacterModels.LightDirection

struct VSIn
{
    float3 Position : POSITION0;
    float3 Normal : NORMAL0;
    float2 Uv : TEXCOORD0;
    float4 Indices : BLENDINDICES0;
    float4 Weights : BLENDWEIGHT0;
};

struct VSOut
{
    float4 Position : SV_Position;
    float4 Colour : COLOR0;
    float2 Uv : TEXCOORD0;
    float Fog : TEXCOORD1;
    float3 WorldPos : TEXCOORD2;
    float3 Normal : TEXCOORD3;
};

VSOut MainVS(VSIn input)
{
    int main = (int)Settings.y;
    float group = Palette[main * 4 + 3].w;
    float4 p = float4(input.Position, 1);
    float3 position = 0, normal = 0, shade = 0;
    float used = 0;
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float w = input.Weights[i];
        int b = (int)(input.Indices[i] + 0.5);
        b = abs(Palette[b * 4 + 3].w - group) < 0.5 ? b : main;
        float4 c0 = Palette[b * 4], c1 = Palette[b * 4 + 1], c2 = Palette[b * 4 + 2];
        position += float3(dot(p, c0), dot(p, c1), dot(p, c2)) * w;
        normal += float3(dot(input.Normal, c0.xyz), dot(input.Normal, c1.xyz), dot(input.Normal, c2.xyz)) * w;
        shade += Palette[b * 4 + 3].rgb * w;
        used += w;
    }
    if (used > 1e-5) { position /= used; shade /= used; }

    float facing = dot(normal, normal) > 1e-12 ? dot(normalize(normal), LightDirection) : 0.5;
    VSOut output;
    output.Position = mul(float4(position, 1), ViewProj);
    output.Colour = saturate(float4(Material.rgb * shade * (0.72 + 0.28 * saturate(facing)), Material.a));
    output.Uv = input.Uv + Settings.zw;
    output.Fog = saturate(dot(float4(position, 1), FogVector));
    output.WorldPos = position;
    output.Normal = normal;
    return output;
}

float4 MainPS(VSOut input) : SV_Target0
{
    float4 colour = Texture.Sample(TextureSampler, input.Uv) * input.Colour * float4(Diffuse.rgb, 1);
    clip(colour.a - Settings.x - 0.5 / 255);
    colour.rgb = lerp(colour.rgb, FogColor.rgb * colour.a, input.Fog);
    return colour;
}

// The additive 3D light passes (flashlights, lamps), per pixel with the shadow atlas, so a character standing in a
// shadow darkens like the walls do. Same vertex shader as the main pass, so the depth matches exactly.
float4 Lighting(VSOut input, bool shadows)
{
    float4 albedo = Texture.Sample(TextureSampler, input.Uv) * Material;
    clip(albedo.a - Settings.x - 0.5 / 255);
    float3 wp = input.WorldPos;
    float3 n = dot(input.Normal, input.Normal) > 1e-12 ? normalize(input.Normal) : normalize(Eye.xyz - wp);
    float3 total = 0;
    [unroll]
    for (int i = 0; i < (shadows ? 1 : MAX_LIGHTS); i++)
    {
        float4 a = Lights[i * 4];
        float4 b = Lights[i * 4 + 1];
        float4 c = Lights[i * 4 + 2];
        float4 room = Lights[i * 4 + 3];
        float3 toLight = a.xyz - wp;
        float dist = length(toLight);
        float3 l = toLight / max(dist, 0.0001);
        float x = saturate(dist * a.w);
        // Vanilla light textures: a cone holds full brightness to 60% of its reach and fades out by the end
        // (lightcone.png); a point light falls off as about (1 - d / range)^1.5 (pointlight_rays, _bright, _bounce).
        // Written with literals the shaders already hold: level 9_3 has 32 constant registers and some are full.
        // c.w carries the cone's fade factor, 1 / (1 - 0.6) = 2.5 (ItemLights.ConeFade): a literal here would
        // overflow level 9_3's 32 constant registers in the busiest shaders.
        float q = 1 - x;
        float fade = saturate(q * c.w);
        float falloff = b.w < -1.5 ? q * sqrt(q) : fade * fade * (3 - 2 * fade);
        // Vanilla's cone texture falls off as a smoothstep in angle (half at 14 degrees, gone by 30); b.w holds
        // the edge angle (the core is the axis), measured as sqrt(2 - 2 cos), which tracks the angle in radians closely.
        float facing = dot(-l, b.xyz);
        float angle = sqrt(max(2 - 2 * facing, 0));
        // smoothstep(b.w, 0, angle) written out: its 0 - b.w would cost a -1 literal, one register too many here.
        float edge = saturate(1 - angle / b.w);
        float hot = edge * edge * (3 - 2 * edge);
        float spill = room.x < -1e4 ? SPILL * smoothstep(SPILL_ANGLE, b.w, angle) : 0;
        float cone = b.w < -1.5 ? 1 : hot + (1 - hot) * spill;
        // A little wrap: skin and cloth aren't perfectly matte, and the limbs are low-poly.
        float lambert = saturate((dot(n, l) + 0.15) / 1.15);
        float inside = step(room.x, wp.x) * step(wp.x, room.z) * step(room.y, wp.y) * step(wp.y, room.w);
        float on = i < LightInfo.x ? 1 : 0;
        total += c.rgb * (falloff * cone * lambert * inside * on);
    }
    float visibility = shadows ? Visibility(wp - Lights[0].xyz, Lights[0].w, Shadow) : 1;
    return float4(albedo.rgb * total * visibility * (1 - input.Fog), 1);
}

float4 LightsPS(VSOut input) : SV_Target0 { return Lighting(input, false); }
float4 ShadowedLightsPS(VSOut input) : SV_Target0 { return Lighting(input, true); }

technique Skinned
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 MainVS();
        PixelShader = compile ps_4_0_level_9_3 MainPS();
    }
}
