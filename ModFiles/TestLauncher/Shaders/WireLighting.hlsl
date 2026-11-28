#define MAX_LIGHTS 4

cbuffer Parameters : register(b0)
{
    float4x4 ViewProj : packoffset(c0);
    float4 FogVector : packoffset(c4);
    float4 FogColor : packoffset(c5);
    float4 LightUv : packoffset(c6);
    float4 Offset : packoffset(c7);
    // x: light count; y: base pass (1) or extra lights (0).
    float4 Settings : packoffset(c8);
    float4 Lights[MAX_LIGHTS * 4] : packoffset(c9);
    // xyz: view position; w: maximum depth from the ribbon centreline to either edge.
    float4 Camera : packoffset(c25);
};

Texture2D Lightmap : register(t0);
sampler LightSampler : register(s0);

struct VertexOut
{
    float4 Position : SV_Position;
    float4 Tint : COLOR0;
    float3 World : TEXCOORD0;
    float Fog : TEXCOORD1;
};

VertexOut MainVS(float4 position : POSITION0, float4 tint : COLOR0, float4 edge : TEXCOORD0)
{
    float3 centre = position.xyz + Offset.xyz;
    float3 side = cross(Camera.xyz - centre, edge.xyz);
    if (dot(side, side) < 1e-8) { side = cross(float3(0, 0, 1), edge.xyz); }
    float3 edgeOffset = normalize(side) * edge.w;
    edgeOffset.z = clamp(edgeOffset.z, -Camera.w, Camera.w);
    float4 world = float4(centre + edgeOffset, 1);

    VertexOut output;
    output.Position = mul(world, ViewProj);
    output.Tint = tint;
    output.World = world.xyz;
    output.Fog = saturate(dot(world, FogVector));
    return output;
}

float4 MainPS(VertexOut input) : SV_Target0
{
    float3 samplePosition = input.World;
    float3 total = 0;
    [unroll]
    for (int i = 0; i < MAX_LIGHTS; i++)
    {
        float4 a = Lights[i * 4];
        float4 b = Lights[i * 4 + 1];
        float4 c = Lights[i * 4 + 2];
        float4 room = Lights[i * 4 + 3];
        float3 toLight = a.xyz - samplePosition;
        float dist = length(toLight);
        float x = saturate(dist * a.w);
        // Vanilla light textures: a cone holds full brightness to 60% of its reach and fades out by the end
        // (lightcone.png); a point light falls off as about (1 - d / range)^1.5 (pointlight_rays, _bright, _bounce).
        // Written with literals the shaders already hold: level 9_3 has 32 constant registers and some are full.
        // c.w carries the cone's fade factor, 1 / (1 - 0.6) = 2.5 (ItemLights.ConeFade): a literal here would
        // overflow level 9_3's 32 constant registers in the busiest shaders.
        float q = 1 - x;
        float fade = saturate(q * c.w);
        float falloff = b.w < -1.5 ? q * sqrt(q) : fade * fade * (3 - 2 * fade);
        float3 direction = toLight / max(dist, 0.0001);
        // Edge and core angles as sqrt(2 - 2 cos), as in ItemLights.hlsl: vanilla's smoothstep-in-angle cone.
        float edge = saturate(1 - sqrt(max(2 - 2 * dot(-direction, b.xyz), 0)) / b.w);
        float cone = b.w < -1.5 ? 1 : edge * edge * (3 - 2 * edge);
        // The ribbons face the camera for readability. Light them as wall-mounted wires so turning the camera
        // leaves their response to nearby lamps and beams steady.
        float lambert = saturate(direction.z);
        float inside = step(room.x, samplePosition.x) * step(samplePosition.x, room.z) *
            step(room.y, samplePosition.y) * step(samplePosition.y, room.w);
        total += c.rgb * (falloff * cone * lambert * inside * (i < Settings.x ? 1 : 0));
    }

    float2 uv = samplePosition.xy * LightUv.xy + LightUv.zw;
    float3 ambient = Lightmap.Sample(LightSampler, uv).rgb * (2 * Settings.y);
    float3 lit = saturate(input.Tint.rgb * (ambient + total));
    return float4(lerp(lit, FogColor.rgb * Settings.y, input.Fog), 1);
}
