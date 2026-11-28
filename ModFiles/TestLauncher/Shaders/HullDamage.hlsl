// Structural damage on the ship's walls, decks, door and hatch leaves and damaged props, using the stock wall-damage
// stencil (Content/Map/walldamage.png) the way vanilla's damageshader.fx does: as a section's damage rises, the
// stencil's thin crack lines darken first, then a charred band spreads and, once the section leaks, the plate is cut
// away so the room or the sea behind shows through. Compiled with fxc for D3D feature level 9_3 and wrapped into
// MonoGame's MGFX container by HullDamageEffect.cs.
//
// Stencil texture (built at run time by HullDamage.cs, tiles every 1 / Damage.y metres):
//   r  the vanilla stencil alpha: low values break first
//   g  broad blob noise: where a section gives way first, so damage spreads from weak spots
//   b  fine soot noise
//
// Techniques: Surface (walls, decks, sliding door panels), SurfaceLights (the additive carried-light pass over the
// same surfaces, with the same holes), Model (door/hatch leaves and props, vertex coloured).

#define MAX_LIGHTS 4
// Carried-light spill: strength against the hotspot, and the cosine where it fades out (about 63 degrees).
#define SPILL 0.3
// sqrt(2 - 2 * 0.45): about 63 degrees.
#define SPILL_ANGLE 1.0488

cbuffer Parameters : register(b0)
{
    float4x4 WorldViewProj : packoffset(c0);
    // BasicEffect-style fog: saturate(dot(position, FogVector)) is the fog amount.
    float4 FogVector : packoffset(c4);
    float4 FogColor : packoffset(c5);
    float4 DiffuseColor : packoffset(c6);
    // x uniform damage 0-1 (added to the damage map), y stencil tiles per metre, z holes allowed (0/1), w alpha reference
    float4 Damage : packoffset(c7);
    // Which damage-map channel this surface reads: r vertical walls, g decks.
    float4 ChannelMask : packoffset(c8);
    // Stencil coordinates of a surface: (dot(position, AxisU), dot(position, AxisV)).
    float4 AxisU : packoffset(c9);
    float4 AxisV : packoffset(c10);
    float4 Eye : packoffset(c11);
    // Per light: [0] position xyz, 1/range; [1] direction xyz, cone outer cosine (-2 = omni); [2] colour rgb, cone inner cosine;
    // [3] the room it may reach: min x, min y, max x, max y (metres).
    float4 Lights[MAX_LIGHTS * 4] : packoffset(c12);
    // x light count, y lightmap scale (2 = vanilla's modulate, 1 with a white map)
    float4 Settings : packoffset(c28);
    float4 Shadow : packoffset(c29);
};

Texture2D Texture : register(t0);
sampler TextureSampler : register(s0);
Texture2D LightMap : register(t1);
sampler LightSampler : register(s1);
Texture2D DamageMap : register(t2);
sampler DamageSampler : register(s2);
Texture2D Stencil : register(t3);
sampler StencilSampler : register(s3);
#define SHADOW_SLOT t4
#define SHADOW_SAMPLER s4
#include "ItemShadows.hlsli"

struct SurfaceIn
{
    float4 Position : POSITION0;
    float2 Uv : TEXCOORD0;
    float2 LightUv : TEXCOORD1;
};

struct ModelIn
{
    float4 Position : POSITION0;
    float4 Color : COLOR0;
    float2 Uv : TEXCOORD0;
    // Stencil coordinates in metres, projected on the CPU from the piece's own space.
    float2 StencilUv : TEXCOORD1;
};

struct VSOut
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
    float2 Uv : TEXCOORD0;
    // Surfaces: lightmap / damage-map coordinate. Models: stencil coordinate in metres.
    float2 Second : TEXCOORD1;
    // xyz object-space position (surfaces), w fog amount
    float4 Local : TEXCOORD2;
};

VSOut SurfaceVS(SurfaceIn input)
{
    VSOut output;
    output.Position = mul(input.Position, WorldViewProj);
    output.Color = 1;
    output.Uv = input.Uv;
    output.Second = input.LightUv;
    output.Local = float4(input.Position.xyz, saturate(dot(input.Position, FogVector)));
    return output;
}

VSOut ModelVS(ModelIn input)
{
    VSOut output;
    output.Position = mul(input.Position, WorldViewProj);
    output.Color = input.Color;
    output.Uv = input.Uv;
    output.Second = input.StencilUv;
    output.Local = float4(input.Position.xyz, saturate(dot(input.Position, FogVector)));
    return output;
}

// Darkens, cracks and chars the albedo for a damage of 0-1 and returns it; keep is negative where the plate is gone.
float3 Damaged(float3 albedo, float damage, float2 stencilUv, out float keep)
{
    float4 s = Stencil.Sample(StencilSampler, stencilUv);
    // Weak spots (blob noise) give way first, so holes open and spread instead of the whole plate thinning evenly.
    float local = saturate(damage * (0.45 + 1.1 * s.g));
    float crackCut = 0.65 * local;                                    // vanilla aCutoff
    float holeCut = 0.65 * saturate((local - 0.1) / 0.9) * Damage.z;  // cut through once the section leaks (10%)
    keep = s.r - holeCut;

    float crack = saturate((crackCut - s.r) * 20);
    float band = saturate((crackCut * 1.2 - s.r) * 8);               // vanilla cCutoff: charred edge around cracks
    float soot = saturate(local * 1.4 - s.b * 0.7);
    float3 c = albedo * (1 - 0.6 * soot);
    c = lerp(c, c * 0.35 + float3(0.05, 0.03, 0.02), band);
    c = lerp(c, float3(0.02, 0.018, 0.016), crack);
    // Torn metal: a bare-steel lip right at the edge of a hole.
    float lip = holeCut > 0.001 ? saturate(1 - (s.r - holeCut) * 25) : 0;
    return lerp(c, float3(0.34, 0.31, 0.27), lip * 0.85);
}

float3 SurfaceAlbedo(VSOut input, out float alpha)
{
    float4 albedo = Texture.Sample(TextureSampler, input.Uv) * DiffuseColor;
    clip(albedo.a - Damage.w);
    alpha = albedo.a;
    float damage = saturate(dot(DamageMap.Sample(DamageSampler, input.Second), ChannelMask) + Damage.x);
    float2 stencilUv = float2(dot(input.Local.xyz, AxisU.xyz), dot(input.Local.xyz, AxisV.xyz)) * Damage.y;
    float keep;
    float3 c = Damaged(albedo.rgb, damage, stencilUv, keep);
    clip(keep);
    return c;
}

float4 SurfacePS(VSOut input) : SV_Target0
{
    float alpha;
    float3 c = SurfaceAlbedo(input, alpha) * LightMap.Sample(LightSampler, input.Second).rgb * Settings.y;
    return float4(lerp(c, FogColor.rgb, input.Local.w), alpha);
}

float4 SurfaceLighting(VSOut input, bool shadows)
{
    float alpha;
    float3 albedo = SurfaceAlbedo(input, alpha);
    float3 wp = input.Local.xyz;
    float3 n = normalize(cross(ddy(wp), ddx(wp)));
    if (dot(n, Eye.xyz - wp) < 0) { n = -n; }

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
        float inside = step(room.x, wp.x) * step(wp.x, room.z) * step(room.y, wp.y) * step(wp.y, room.w);
        // Unused slots carry no colour and are marked as point lights (HullDamageEffect.SetLights), so they add nothing
        // without an "i < count" test, whose index literals don't fit in this pass's 32 constant registers.
        total += c.rgb * (falloff * cone * saturate(dot(n, l)) * inside);
    }
    float visibility = shadows ? Visibility(wp - Lights[0].xyz, Lights[0].w, Shadow) : 1;
    return float4(albedo * total * (1 - input.Local.w) * visibility, alpha);
}

float4 SurfaceLightsPS(VSOut input) : SV_Target0 { return SurfaceLighting(input, false); }
float4 ShadowedLightsPS(VSOut input) : SV_Target0 { return SurfaceLighting(input, true); }

float4 ShadowDepthPS(VSOut input) : SV_Target0
{
    float alpha;
    SurfaceAlbedo(input, alpha);
    // Store radial depth in two UNORM channels. The rasterizer picks the nearest surface.
    float depth = min(length(input.Local.xyz * Shadow.xyz - Eye.xyz) * Shadow.w, 0.99999);
    float low = frac(depth * 255);
    return float4(depth - low / 255, low, 0, 1);
}

float4 ModelPS(VSOut input) : SV_Target0
{
    float4 albedo = Texture.Sample(TextureSampler, input.Uv) * input.Color * DiffuseColor;
    clip(albedo.a - Damage.w);
    float keep;
    float3 c = Damaged(albedo.rgb, Damage.x, input.Second * Damage.y, keep);
    clip(keep);
    return float4(lerp(c, FogColor.rgb, input.Local.w), albedo.a);
}

technique Surface
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 SurfaceVS();
        PixelShader = compile ps_4_0_level_9_3 SurfacePS();
    }
}

technique SurfaceLights
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 SurfaceVS();
        PixelShader = compile ps_4_0_level_9_3 SurfaceLightsPS();
    }
}

technique Model
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 ModelVS();
        PixelShader = compile ps_4_0_level_9_3 ModelPS();
    }
}
