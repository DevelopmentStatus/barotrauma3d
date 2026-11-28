// Additive 3D lights for carried and loose items (flashlights, diving suits, scooters, gun lights).
// Drawn as a second pass over surfaces that are already lit by the stock lightmap; outputs only the
// extra light, which the blend state adds on top. Compiled with fxc for D3D feature level 9_3 and
// wrapped into MonoGame's MGFX container by ItemLightEffect.cs.

#define MAX_LIGHTS 4
// Carried-light spill: strength against the hotspot, and the cosine where it fades out (about 63 degrees).
#define SPILL 0.3
// sqrt(2 - 2 * 0.45): about 63 degrees.
#define SPILL_ANGLE 1.0488

cbuffer Parameters : register(b0)
{
    float4x4 WorldViewProj : packoffset(c0);
    // Per light: [0] position xyz, 1/range; [1] direction xyz, cone outer cosine (-2 = omni);
    // [2] colour rgb, cone inner cosine; [3] the room it may reach: min x, min y, max x, max y (metres).
    float4 Lights[MAX_LIGHTS * 4] : packoffset(c4);
    // x light count, y eye-space fog start, z fog end, w fog on (0/1)
    float4 Settings : packoffset(c20);
    float4 Eye : packoffset(c21);
    float4 DiffuseColor : packoffset(c22);
    float4 Shadow : packoffset(c23);
};

Texture2D Texture : register(t0);
sampler TextureSampler : register(s0);
#define SHADOW_SLOT t1
#define SHADOW_SAMPLER s1
#include "ItemShadows.hlsli"

struct VSIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
};

struct VSOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
    float3 WorldPos : TEXCOORD1;
    float4 Tint : COLOR0;
};

VSOut MainVS(VSIn input)
{
    VSOut output;
    output.Position = mul(input.Position, WorldViewProj);
    output.Uv = input.Uv;
    // Ship surfaces and mapped props are stored in submarine-local metres (world = identity).
    output.WorldPos = input.Position.xyz;
    output.Tint = 1;
    return output;
}

VSOut QuadVS(float4 position : POSITION0, float2 uv : TEXCOORD0, float4 tint : COLOR0)
{
    VSIn input;
    input.Position = position;
    input.Uv = uv;
    VSOut output = MainVS(input);
    output.Tint = tint;
    return output;
}

float4 Illuminate(VSOut input, bool shadows)
{
    float4 albedo = Texture.Sample(TextureSampler, input.Uv) * DiffuseColor * input.Tint;
    float3 wp = input.WorldPos;
    float3 n = normalize(cross(ddy(wp), ddx(wp)));
    float3 toEye = Eye.xyz - wp;
    if (dot(n, toEye) < 0) { n = -n; }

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
        // Spots: the hotspot cone, plus for carried lights (no room box) a dim spill out to about 63 degrees, as a real
        // flashlight has. Without it the floor ahead of a beam aimed level gets almost nothing, so no shadow shows there.
        // Vanilla's cone texture falls off as a smoothstep in angle (half at 14 degrees, gone by 30); b.w holds
        // the edge angle (the core is the axis), measured as sqrt(2 - 2 cos), which tracks the angle in radians closely.
        float facing = dot(-l, b.xyz);
        float angle = sqrt(max(2 - 2 * facing, 0));
        // smoothstep(b.w, 0, angle) written out: its 0 - b.w would cost a -1 literal, one register too many here.
        float edge = saturate(1 - angle / b.w);
        float hot = edge * edge * (3 - 2 * edge);
        float spill = room.x < -1e4 ? SPILL * smoothstep(SPILL_ANGLE, b.w, angle) : 0;
        float cone = b.w < -1.5 ? 1 : hot + (1 - hot) * spill;
        float lambert = saturate(dot(n, l));
        // Stationary lights stop at their room's walls (vanilla's 2D shadows did that); carried lights pass a huge box.
        float inside = step(room.x, wp.x) * step(wp.x, room.z) * step(room.y, wp.y) * step(wp.y, room.w);
        float on = i < Settings.x ? 1 : 0;
        total += c.rgb * (falloff * cone * lambert * inside * on);
    }

    float fog = Settings.w > 0.5 ? saturate((length(toEye) - Settings.y) / max(Settings.z - Settings.y, 0.001)) : 0;
    float visibility = shadows ? Visibility(wp - Lights[0].xyz, Lights[0].w, Shadow) : 1;
    return float4(albedo.rgb * total * (1 - fog) * visibility, albedo.a);
}

float4 MainPS(VSOut input) : SV_Target0 { return Illuminate(input, false); }
float4 ShadowedPS(VSOut input) : SV_Target0 { return Illuminate(input, true); }

technique ItemLights
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 MainVS();
        PixelShader = compile ps_4_0_level_9_3 MainPS();
    }
}
