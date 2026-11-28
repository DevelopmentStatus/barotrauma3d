// Volumetric spot beams: the light a flashlight, suit lamp, scooter or searchlight scatters off the water or air
// it passes through. Each beam draws the back faces of a convex cone mesh around its light (so every covered
// pixel runs once, also with the camera inside the cone), at half resolution. The pixel finds where its view ray
// enters the cone and where it leaves (the cone's back face or the scene, from a radial depth view of the hull and
// props), and ray marches that span: angular feathering, range fade, animated noise in the medium, a
// Henyey-Greenstein phase and the light's cube shadow from ItemShadowAtlas, so occluders cut dark shafts.
// Additive; ShipLighting composites the result over the scene before particles. Compiled with fxc for D3D feature
// level 9_3 and wrapped into MonoGame's MGFX container by VolumetricBeamEffect.cs.

// Steps per pass: level 9_3 allows 512 instruction slots, four steps with a shadow tap and a hull test each. Longer
// marches draw the cone again with the next March.x, adding up.
#ifndef STEPS
#define STEPS 4
#endif

cbuffer Parameters : register(b0)
{
    float4x4 ViewProj : packoffset(c0);
    // xyz eye position, w time in seconds
    float4 Eye : packoffset(c4);
    // xyz light position, w 1 / range
    float4 LightPos : packoffset(c5);
    // xyz light direction, w cosine of the cone's edge (where the beam has faded out)
    float4 LightDir : packoffset(c6);
    // rgb colour × strength, w 1 / the edge angle in radians
    float4 LightColour : packoffset(c7);
    // x medium density (scattering), y extinction per density, z phase anisotropy g, w noise strength 0-1
    float4 Medium : packoffset(c8);
    // x 1 / depth view range (the depth target holds distance × this), y unused, z noise scale, w jitter 0/1
    float4 View : packoffset(c9);
    // x fog start, y fog end, z fog on (0/1), w unused
    float4 Fog : packoffset(c10);
    float4 Shadow : packoffset(c11);
    // x first step of this pass, y steps in all passes
    float4 March : packoffset(c12);
    // The room a lamp's light may fill, in submarine-local metres (min X, min Y, max X, max Y); a huge box otherwise.
    // Lamps have no shadow map of their own, so this keeps a beam or glow from crossing a floor or wall into the next
    // room, as their surface light already stops at the room's walls.
    float4 Room : packoffset(c13);
    // The hull occlusion row of this light (BeamHullOcclusion.cs): x its v coordinate in HullMap, z the reach its
    // distances are fractions of, w the outer skin's half-depth.
    float4 Hull : packoffset(c14);
};

Texture2D Depth : register(t0);
sampler DepthSampler : register(s0);
#define SHADOW_SLOT t1
#define SHADOW_SAMPLER s1
#include "ItemShadows.hlsli"
Texture2D Noise : register(t2);
sampler NoiseSampler : register(s2);
Texture2D HullMap : register(t3);
sampler HullSampler : register(s3);

// Whether the hull's walls, floors, ceilings and closed doors leave the segment from the light to a point open: 1 lit,
// 0 blocked. fromLight = point - light. The light's row holds, per direction in the ship's plane, the distance to the
// first plate through the whole depth (r) and to the first plate with an open middle band (g, a window or a door cut,
// whose open half-depth is b). A plate blocks when the segment reaches it and crosses it within the hull's depth (and,
// for the second kind, outside the open band).
float HullVisibility(float3 fromLight)
{
    float2 v = fromLight.xy;
    // Plain adds instead of max() guards: each guarded divide costs level 9_3 two extra slots.
    float t = v.x * rcp(abs(v.x) + abs(v.y) + 1e-5);
    float u = 0.5 - (v.y >= 0 ? 1 : -1) * (0.25 + 0.25 * t);
    float3 h = HullMap.Sample(HullSampler, float2(u, Hull.x)).rgb;
    // Where along the segment each plate is (past 1: beyond the point), and the depth there.
    float2 f = h.rg * (Hull.z * rsqrt(dot(v, v) + 1e-8));
    // Depth there as a fraction of the outer skin's (Hull.y = 1 / Hull.w).
    float2 z = abs((LightPos.z + f * fromLight.z) * Hull.y);
    // Each plate blocks when every one of its terms is under 1: reached (f), within the hull's depth (z), and for the
    // second kind outside its open band (1 + band - z).
    float block = min(max(f.x, z.x), max(max(f.y, z.y), 1 + h.b - z.y));
    return block >= 1;
}

// One hard tap of the light's cube shadow (ItemShadows.hlsli's Visibility without the soft edges), with the face
// picked by selects instead of branches: the march takes one per step, and level 9_3 allows 512 instruction slots.
float HardVisibility(float3 ray, float depth)
{
    float3 axis = abs(ray);
    bool xMajor = axis.x >= max(axis.y, axis.z);
    bool yMajor = !xMajor && axis.y >= axis.z;
    float major = max(xMajor ? axis.x : (yMajor ? axis.y : axis.z), 1e-4);
    float sx = ray.x >= 0 ? 1 : -1, sy = ray.y >= 0 ? 1 : -1, sz = ray.z >= 0 ? 1 : -1;
    float face = xMajor ? (ray.x >= 0 ? 0 : 1) : (yMajor ? (ray.y >= 0 ? 2 : 3) : (ray.z >= 0 ? 4 : 5));
    float2 projected = xMajor ? float2(sx * ray.z, ray.y) : (yMajor ? float2(sy * ray.x, ray.z) : float2(-sz * ray.x, ray.y));
    float2 uv = clamp(projected / major * float2(0.5, -0.5) + 0.5, Shadow.z, 1 - Shadow.z);
    float2 stored = ShadowMap.Sample(ShadowSampler, float2((face + uv.x) / 6, Shadow.x + (uv.y - 0.5) * Shadow.y)).rg;
    // A generous bias: a missed sliver of shadow in the haze reads fine, acne across the whole beam does not.
    float blocker = dot(stored, float2(1, 1.0 / 255));
    // Nothing stored within the light's range: lit.
    // depth arrives already biased (MarchPS subtracts Shadow.w, the per-light bias in depth units).
    // An empty texel (cleared to white) reads 1 + 1/255, past any depth within the light's range, so it counts as lit.
    return step(depth, blocker);
}

struct VSOut
{
    float4 Position : SV_Position;
    float3 WorldPos : TEXCOORD0;
    float4 Clip : TEXCOORD1;
};

VSOut MainVS(float4 position : POSITION0)
{
    VSOut output;
    output.Position = mul(position, ViewProj);
    output.WorldPos = position.xyz;
    output.Clip = output.Position;
    return output;
}

// Where the ray first enters the light's infinite cone (cos² = c2) in front of the apex, or 0 when it starts inside.
float ConeEntry(float3 origin, float3 ray, float c2)
{
    float3 co = origin - LightPos.xyz;
    float vd = dot(ray, LightDir.xyz), od = dot(co, LightDir.xyz);
    float a = vd * vd - c2;
    float b = 2 * (vd * od - c2 * dot(ray, co));
    float c = od * od - c2 * dot(co, co);
    // Inside the forward nappe already.
    if (c > 0 && od > 0) { return 0; }
    float disc = b * b - 4 * a * c;
    if (disc < 0) { return 0; }
    float root = sqrt(disc);
    float t1 = (-b - root) / (2 * a), t2 = (-b + root) / (2 * a);
    float lo = min(t1, t2), hi = max(t1, t2);
    // The nearer root on the forward nappe; the other one belongs to the mirrored cone behind the apex.
    float entry = (lo > 0 && od + lo * vd > 0) ? lo : ((hi > 0 && od + hi * vd > 0) ? hi : 0);
    return entry;
}

// The span of the view ray inside Room (a slab test in X and Y): x where it enters, y where it leaves.
float2 RoomSpan(float3 ray)
{
    float2 inverse = 1 / (abs(ray.xy) > 1e-5 ? ray.xy : 1e-5);
    float2 a = (Room.xy - Eye.xy) * inverse, b = (Room.zw - Eye.xy) * inverse;
    float2 lo = min(a, b), hi = max(a, b);
    return float2(max(lo.x, lo.y), min(hi.x, hi.y));
}

float Phase(float cosine, float g)
{
    // Henyey-Greenstein, scaled so an isotropic medium (g = 0) gives 1.
    float g2 = g * g;
    return (1 - g2) / pow(max(1 + g2 - 2 * g * cosine, 1e-3), 1.5);
}

float4 MarchPS(VSOut input) : SV_Target0
{
    float3 toBack = input.WorldPos - Eye.xyz;
    float back = length(toBack);
    float3 ray = toBack / max(back, 1e-4);

    float2 uv = input.Clip.xy / input.Clip.w * float2(0.5, -0.5) + 0.5;
    float2 packed = Depth.Sample(DepthSampler, uv).rg;
    float scene = dot(packed, float2(1, 1.0 / 255)) / View.x;

    float outer = LightDir.w;
    float2 room = RoomSpan(ray);
    float tEnd = min(min(back, scene), room.y);
    float tStart = min(max(ConeEntry(Eye.xyz, ray, outer * outer), room.x), tEnd);
    float span = tEnd - tStart;
    if (span <= 0.01) { return 0; }

    // Interleaved gradient noise on the pixel hides the step banding (the half-resolution upsample smooths it).
    float2 pixel = uv * float2(1024, 768);
    float jitter = View.w > 0.5 ? frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715)))) : 0.5;
    float dt = span / March.y;
    float inverseRange = LightPos.w;
    float3 total = 0;
    [unroll]
    for (int i = 0; i < STEPS; i++)
    {
        float t = tStart + (March.x + i + jitter) * dt;
        float3 p = Eye.xyz + ray * t;
        float3 fromLight = p - LightPos.xyz;
        float d2 = dot(fromLight, fromLight) + 1e-8;
        float inverseD = rsqrt(d2);
        float d = d2 * inverseD;
        float facing = dot(fromLight, LightDir.xyz) * inverseD;
        // Vanilla's cone texture (Content/Lights/lightcone.png, shared by flashlights, scooters, suit lamps and
        // turret searchlights) falls off as a smoothstep in angle: full on the axis, half at 14 degrees, gone by 30.
        // The angle comes from 1 - cos = angle² / 2, close enough over that range.
        float angle = sqrt(max(2 - 2 * facing, 0));
        float angular = facing > 0 ? smoothstep(0, 1, 1 - angle * LightColour.w) : 0;
        // Along the axis the texture stays at full brightness to 60% of the cone's reach (the light's range, 1.25 ×
        // vanilla's TextureRange) and fades out by its end, as the surface lights do.
        float falloff = 1 - smoothstep(0.6, 1, d * inverseRange);
        // Two slices of a tiling 2D noise, drifting at different speeds, stand in for a 3D cloud.
        float2 q = p.xy * View.z + p.z * float2(0.37, -0.21) * View.z;
        float n = Noise.Sample(NoiseSampler, q + Eye.w * float2(0.031, 0.012)).r * 0.6
            + Noise.Sample(NoiseSampler, q * 2.3 - Eye.w * float2(0.017, 0.043)).r * 0.4;
        float rho = Medium.x * lerp(1, n * 1.6, Medium.w);
        // The hull always occludes; the shadow atlas adds props, characters and rock when the light has a row.
        float visibility = HullVisibility(fromLight) * (Shadow.x < 0 ? 1 : HardVisibility(fromLight, d * inverseRange - Shadow.w));
        float transmittance = exp(-Medium.x * Medium.y * t);
        total += angular * falloff * visibility * rho * transmittance;
    }

    // One phase value for the pixel: the angle between the beam and the view ray varies slowly along it.
    float phase = Phase(dot(LightDir.xyz, -ray), Medium.z);
    float fog = Fog.z > 0.5 ? saturate((tStart + span * 0.5 - Fog.x) / max(Fog.y - Fog.x, 0.001)) : 0;
    float3 colour = LightColour.rgb * total * dt * phase * (1 - fog);
    return float4(colour, 1);
}

// A point light (a lamp, a glowing limb or creature) lights the water around it in a sphere of its range, as vanilla's
// 2D water background shows its centred radial texture. Instead of marching, the glow is integrated exactly along the
// view ray (in the spirit of Sun et al. 2005, "A Practical Analytic Single Scattering Model"): with the falloff
// (1 - d² / r²)³, which follows vanilla's pointlight_rays, _bright and _bounce within about 0.1, the brightness at a
// distance s along the ray from its closest approach to the light is (a² - s²)³ / r⁶ (a² = r² - h², h the closest
// distance). That is a polynomial in s, so its integral between where the ray enters the sphere and where it leaves
// it or meets the scene is exact, at any range, with no step banding and one evaluation per pixel. Transmittance,
// phase and the medium's noise are taken at the closest point, where nearly all of the glow comes from.

// The integral of (a² - s²)³ ds: a⁶ s - a⁴ s³ + 3/5 a² s⁵ - s⁷ / 7.
float GlowIntegral(float s, float a2)
{
    float s2 = s * s;
    return s * (a2 * a2 * a2 - a2 * a2 * s2 + 0.6 * a2 * s2 * s2 - s2 * s2 * s2 / 7);
}

float4 PointPS(VSOut input) : SV_Target0
{
    float3 toBack = input.WorldPos - Eye.xyz;
    float back = length(toBack);
    float3 ray = toBack / max(back, 1e-4);

    float2 uv = input.Clip.xy / input.Clip.w * float2(0.5, -0.5) + 0.5;
    float2 packed = Depth.Sample(DepthSampler, uv).rg;
    float scene = dot(packed, float2(1, 1.0 / 255)) / View.x;

    float radius = 1 / LightPos.w;
    float3 toLight = LightPos.xyz - Eye.xyz;
    float closest = dot(toLight, ray);
    float h2 = max(dot(toLight, toLight) - closest * closest, 0);
    float a2 = radius * radius - h2;
    if (a2 <= 0) { return 0; }
    float a = sqrt(a2);
    float2 room = RoomSpan(ray);
    float tStart = max(max(closest - a, 0), room.x);
    float tEnd = min(min(min(closest + a, back), scene), room.y);
    if (tEnd - tStart <= 0.001) { return 0; }

    float r2 = radius * radius;
    float glow = (GlowIntegral(tEnd - closest, a2) - GlowIntegral(tStart - closest, a2)) / (r2 * r2 * r2);

    // Where along the visible span the light is nearest: the glow's centre of mass, near enough.
    float t = clamp(closest, tStart, tEnd);
    float3 p = Eye.xyz + ray * t;
    float3 fromLight = p - LightPos.xyz;
    float3 away = fromLight / max(length(fromLight), 1e-3);
    float phase = Phase(dot(away, -ray), Medium.z);
    float2 q = p.xy * View.z + p.z * float2(0.37, -0.21) * View.z;
    float n = Noise.Sample(NoiseSampler, q + Eye.w * float2(0.031, 0.012)).r * 0.6
        + Noise.Sample(NoiseSampler, q * 2.3 - Eye.w * float2(0.017, 0.043)).r * 0.4;
    float rho = Medium.x * lerp(1, n * 1.6, Medium.w);
    float transmittance = exp(-Medium.x * Medium.y * t);
    float fog = Fog.z > 0.5 ? saturate((t - Fog.x) / max(Fog.y - Fog.x, 0.001)) : 0;
    // The hull between the light and where the glow comes from (a creature's glow outside doesn't light a dry room).
    float hull = HullVisibility(fromLight);
    return float4(LightColour.rgb * glow * rho * phase * transmittance * (1 - fog) * hull, 1);
}
