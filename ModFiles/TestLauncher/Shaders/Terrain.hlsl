// Exterior rock and wreck debris seen from the water: light from the surface far above, carried lamps,
// faint caustics, and fog that swallows red first. Vertex rgb is the albedo; alpha packs two 4-bit values,
// sway * 16 + glow (see ExteriorTerrain.Flora.cs). Rock and debris use 0.
// Compiled with fxc for D3D feature level 9_3 and wrapped into MonoGame's MGFX container by TerrainEffect.cs.

#define MAX_LIGHTS 4

cbuffer Parameters : register(b0)
{
    float4x4 WorldViewProj : packoffset(c0);
    // xyz: chunk origin in submarine-local metres (lights and eye use the same space).
    // w: wall texture repeats per metre (stock tiles one texel per display unit).
    float4 Offset : packoffset(c4);
    // Per light, as in ItemLights.hlsl: [0] position xyz, 1/range; [1] direction xyz, cone outer cosine
    // (-2 = omni); [2] colour rgb, cone inner cosine.
    float4 Lights[MAX_LIGHTS * 3] : packoffset(c5);
    // x light count, y fog density (1/m), z time (s), w caustic strength
    float4 Settings : packoffset(c17);
    // xyz camera position, w periscope zoom offset from the simulation plane (0 in first person).
    float4 Eye : packoffset(c18);
    // rgb fog colour (matches the clear colour), w how much faster red is absorbed
    float4 FogColour : packoffset(c19);
    // w: average luminance of the wall texture (1 for the plain white stand-in), so it modulates albedo around 1.
    float4 AmbientTop : packoffset(c20);
    // w: glow from the wall texture's hot cracks.
    float4 AmbientBottom : packoffset(c21);
    // rgb albedo multiplier, w = 1 + damage fraction for a cave plug, 3 + damage fraction for an ice spire
    // (0 for ordinary terrain).
    float4 Tint : packoffset(c22);
    // xy: chunk origin in level metres, so caustics stay on the rock while the submarine moves.
    // Feature level 9_3 pixel shaders have 32 constant registers and this one uses them all, so the wall
    // settings live in spare components: Offset.w (vertex shader), AmbientTop.w and AmbientBottom.w.
    float4 Anchor : packoffset(c23);
};

Texture2D Rock : register(t0);
sampler RockSampler : register(s0);

struct VSIn
{
    float4 Position : POSITION0;
    float3 Normal : NORMAL0;
    float4 Colour : COLOR0;
};

struct VSOut
{
    float4 Position : SV_Position;
    float4 Colour : COLOR0;
    float3 Normal : TEXCOORD0;
    float3 WorldPos : TEXCOORD1;
    float3 Level : TEXCOORD2;
    float Glow : TEXCOORD3;
    float2 CrackPaths : TEXCOORD4;
    // Level position in wall texture repeats.
    float3 WallUv : TEXCOORD5;
};

VSOut MainVS(VSIn input)
{
    VSOut output;
    float packed = floor(input.Colour.a * 255 + 0.5);
    float sway = floor(packed / 16 + 0.001);
    float glow = packed - sway * 16;
    // Plants bend with a slow surge; neighbours share a phase so a meadow moves in waves.
    float4 position = input.Position;
    float levelX = position.x + Anchor.x;
    float phase = levelX * 0.35 + position.z * 0.22 + Anchor.y * 0.01;
    float t = Settings.z;
    float3 bend = float3(sin(t * 0.9 + phase) + 0.4 * sin(t * 2.3 + phase * 3.1), 0,
        0.5 * cos(t * 0.7 + phase * 1.3)) * (sway / 15 * 0.28);
    position.xyz += bend;
    output.Position = mul(position, WorldViewProj);
    output.Colour = input.Colour;
    output.Normal = input.Normal;
    output.WorldPos = position.xyz + Offset.xyz;
    // Keep both caustics and cracks fixed in level coordinates.
    output.Level = float3(levelX, position.y + Anchor.y, position.z);
    output.Glow = glow / 15;
    output.WallUv = output.Level * Offset.w;
    float3 p = output.Level * 0.5;
    float2 warp = float2(p.x + p.z + p.y * 2, p.y - p.x + p.z * 2);
    output.CrackPaths = float2(p.y - p.z + p.x, p.y + p.z - p.x * 2) +
        sin(warp * 3) * 0.25 + sin(warp.yx * 5) * 0.11;
    return output;
}

float4 MainPS(VSOut input) : SV_Target0
{
    float3 n = normalize(input.Normal);
    float3 toEye = Eye.xyz - input.WorldPos;
    float dist = length(float3(toEye.xy, max(0, abs(toEye.z) - Eye.w)));
    if (dot(n, toEye) < 0) { n = -n; }

    // Dim light from the surface: undersides and overhangs fall to near black.
    float up = n.y * 0.5 + 0.5;
    float3 light = lerp(AmbientBottom.rgb, AmbientTop.rgb, up * up);

    // Two warped wave bands; their crossings make the bright caustic web on up-facing rock.
    float t = Settings.z;
    float2 q = input.Level.xz * 0.85;
    float a = sin(q.x * 1.7 + sin(q.y * 1.3 + t * 0.8) * 1.4 + t * 0.6);
    float b = sin(q.y * 1.9 + sin(q.x * 1.1 - t * 0.7) * 1.6 - t * 0.5);
    float web = saturate(1 - abs(a + b) * 0.9);
    web = web * web * web;
    light += AmbientTop.rgb * (web * Settings.w * saturate(n.y) * saturate(1 - dist / 30));

    [unroll]
    for (int i = 0; i < MAX_LIGHTS; i++)
    {
        float4 la = Lights[i * 3];
        float4 lb = Lights[i * 3 + 1];
        float4 lc = Lights[i * 3 + 2];
        float3 toLight = la.xyz - input.WorldPos;
        float d = length(toLight);
        float3 l = toLight / max(d, 0.0001);
        float x = saturate(d * la.w);
        // Vanilla light textures: a cone holds full brightness to 60% of its reach and fades out by the end
        // (lightcone.png); a point light falls off as about (1 - d / range)^1.5 (pointlight_rays, _bright, _bounce).
        // Written with literals the shaders already hold: level 9_3 has 32 constant registers and some are full.
        // lc.w carries the cone's fade factor, 1 / (1 - 0.6) = 2.5 (ItemLights.ConeFade): a literal here would
        // overflow level 9_3's 32 constant registers in the busiest shaders.
        float q = 1 - x;
        float fade = saturate(q * lc.w);
        float falloff = lb.w < -1.5 ? q * sqrt(q) : fade * fade * (3 - 2 * fade);
        // A searchlight (aim with Z exactly 0) tests its cone in the simulation plane, as stock's 2D light does,
        // so it lights rock in front of and behind the plane all along its beam.
        float3 flat = float3(toLight.xy, 0);
        float3 along = lb.z == 0 ? flat / max(length(flat), 0.0001) : l;
        // Edge and core angles as sqrt(2 - 2 cos), as in ItemLights.hlsl: vanilla's smoothstep-in-angle cone.
        float edge = saturate(1 - sqrt(max(2 - 2 * dot(-along, lb.xyz), 0)) / lb.w);
        float cone = lb.w < -1.5 ? 1 : edge * edge * (3 - 2 * edge);
        // A little wrap so a lamp grazing the rock still reads.
        float lambert = saturate(dot(n, l) * 0.8 + 0.2);
        float on = i < Settings.x ? 1 : 0;
        light += lc.rgb * (falloff * cone * lambert * on);
    }

    float3 albedo = input.Colour.rgb * Tint.rgb;
    if (Tint.w > 0.5)
    {
        // Feature level 9_3 allows only a few literal registers beyond the cbuffer, so this block reuses
        // constants that already appear in the shader. w in [1, 2] is a plug, [3, 4] a spire.
        float spire = saturate(Tint.w - 2);
        float damage = saturate(Tint.w - 1 - spire * 2);
        float2 paths = input.CrackPaths;
        // Stagger the branches between the main fissures so they meet in irregular joints.
        paths.y += frac(floor(paths.x + 0.5) * 0.38);
        float2 creases = abs(frac(paths) - 0.5);
        float width = (1 + damage * 4) * 0.009;
        float2 crack = saturate(1 - (creases - width) * 40);
        float fork = crack.y * saturate((0.15 + damage - creases.x) * 2);
        float rim = saturate(1 - (creases.x - width) * 16) - crack.x;
        // A spire starts whole, like stock's sprite, and only splits open as it takes damage.
        float split = lerp(0.5 + damage * 0.4, damage * 0.9, spire);
        albedo *= (1 - saturate(crack.x + fork) * split) * (1 + rim * 0.4 * lerp(1, damage, spire));

        // Spire face: small cobbles with dark grout and a domed highlight, and a paler crumbly rim where
        // the slab turns away from the viewer (stock's edge sprite).
        float2 cells = input.CrackPaths * 4;
        cells.y += frac(floor(cells.x + 0.5) * 0.38);
        float2 seams = abs(frac(cells) - 0.5);
        float joint = min(seams.x, seams.y);
        float grout = saturate(1 - joint * 16);
        float dome = saturate(joint * 4);
        float edge = 1 - abs(n.z);
        float cobble = (1 - grout * 0.6) * (0.8 + dome * 0.2) * (1 + edge * edge * 0.4);
        albedo *= lerp(1, cobble, spire);
    }

    // Stock wall texture, projected along all three axes so curved rock never stretches it.
    float3 axes = abs(normalize(input.Normal));
    axes *= axes;
    axes *= axes;
    axes /= axes.x + axes.y + axes.z;
    float3 uvw = input.WallUv;
    float3 wall = Rock.Sample(RockSampler, uvw.xy).rgb * axes.z
        + Rock.Sample(RockSampler, uvw.zy).rgb * axes.x
        + Rock.Sample(RockSampler, uvw.xz).rgb * axes.y;
    albedo *= min(wall / AmbientTop.w, 4);
    // Warm, saturated texels are the lava cracks: they emit their own colour.
    float hot = saturate((wall.r - wall.b * 2 - 0.15) * 4);

    // Bioluminescent plants light themselves.
    float3 colour = albedo * (light + input.Glow * 2.2) + wall * hot * AmbientBottom.w;

    // Exponential-squared fog; red is absorbed faster than green and blue.
    float3 k = float3(1 + FogColour.w, 1, 1 - FogColour.w * 0.15) * (dist * Settings.y);
    float3 fog = 1 - exp(-k * k);
    return float4(lerp(colour, FogColour.rgb, fog), 1);
}

technique Terrain
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 MainVS();
        PixelShader = compile ps_4_0_level_9_3 MainPS();
    }
}
