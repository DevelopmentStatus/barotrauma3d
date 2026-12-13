// Hardware-instanced props under the ship lightmap (PropModels.Instanced.cs). Reproduces PropModels.AddMapped plus
// DualTextureEffect: per-triangle directional shade from the face normal, the lightmap read at the world position
// (the soft map for triangles not facing the camera side), vanilla's 2x modulate and BasicEffect-style linear fog.
// Stream 0 holds one mesh primitive, de-indexed so each vertex carries its triangle's model-space normal sum;
// stream 1 holds one row-vector world matrix per instance. Compiled with fxc for D3D feature level 9_3 and wrapped
// into MonoGame's MGFX container by PropInstancedEffect.cs.

cbuffer Parameters : register(b0)
{
    float4x4 ViewProj : packoffset(c0);
    // dot(float4(world, 1), FogVector) is the fog factor (MonoGame's BasicEffect convention, world = identity).
    float4 FogVector : packoffset(c4);
    float4 FogColor : packoffset(c5);
    // Lightmap coordinate = world.xy * LightUv.xy + LightUv.zw (ShipLighting.Uv).
    float4 LightUv : packoffset(c6);
    // The primitive's base colour.
    float4 Material : packoffset(c7);
};

Texture2D Texture : register(t0);
sampler TextureSampler : register(s0);
Texture2D Lightmap : register(t1);
sampler LightmapSampler : register(s1);
Texture2D SoftLightmap : register(t2);
sampler SoftLightmapSampler : register(s2);

static const float3 LightDirection = float3(0.3491, 0.8479, 0.3990); // normalize(0.35, 0.85, 0.4), as PropModels.LightDirection

struct VSIn
{
    float3 Position : POSITION0;
    float3 Normal : NORMAL0;
    float2 Uv : TEXCOORD0;
    float4 World0 : TEXCOORD1;
    float4 World1 : TEXCOORD2;
    float4 World2 : TEXCOORD3;
    float4 World3 : TEXCOORD4;
};

struct VSOut
{
    float4 Position : SV_Position;
    float4 Colour : COLOR0;
    float2 Uv : TEXCOORD0;
    float2 LightUv : TEXCOORD1;
    // x fog factor, y 1 for the soft lightmap
    float2 FogSoft : TEXCOORD2;
};

VSOut MainVS(VSIn input)
{
    float4x4 world = float4x4(input.World0, input.World1, input.World2, input.World3);
    float4 position = mul(float4(input.Position, 1), world);
    float3 n = mul(input.Normal, (float3x3)world);
    n = dot(n, n) > 1e-12 ? normalize(n) : float3(0, 0, 1);
    VSOut output;
    output.Position = mul(position, ViewProj);
    output.Colour = saturate(float4(Material.rgb * (0.72 + 0.28 * abs(dot(n, LightDirection))), Material.a));
    output.Uv = input.Uv;
    output.LightUv = position.xy * LightUv.xy + LightUv.zw;
    output.FogSoft = float2(saturate(dot(position, FogVector)), n.z < 0.5 ? 1 : 0);
    return output;
}

float4 MainPS(VSOut input) : SV_Target0
{
    float4 colour = Texture.Sample(TextureSampler, input.Uv);
    float4 overlay = lerp(Lightmap.Sample(LightmapSampler, input.LightUv), SoftLightmap.Sample(SoftLightmapSampler, input.LightUv), input.FogSoft.y);
    colour.rgb *= 2;
    colour *= overlay * input.Colour;
    colour.rgb = lerp(colour.rgb, FogColor.rgb * colour.a, input.FogSoft.x);
    return colour;
}

// Cut-out (glTF MASK) materials such as grates and fan blades: the same shading, but texels under the 0.5 cutoff are
// discarded, so they neither draw nor write depth. Opaque materials keep MainPS, so stock props are untouched.
float4 MaskPS(VSOut input) : SV_Target0
{
    clip(Texture.Sample(TextureSampler, input.Uv).a * input.Colour.a - 0.5);
    return MainPS(input);
}

// The CPU-built lightmapped triangles of PropModels.AddMapped (VertexPositionColorDualTexture, submarine-local
// metres), as DualTextureEffect draws them, so cut-out pieces on that path can use MaskPS. The caller binds the
// group's lightmap (hard or soft) to Lightmap; FogSoft.y = 0 reads it.
struct MappedIn
{
    float4 Position : POSITION0;
    float4 Colour : COLOR0;
    float2 Uv : TEXCOORD0;
    float2 LightUv : TEXCOORD1;
};

VSOut MappedVS(MappedIn input)
{
    VSOut output;
    output.Position = mul(input.Position, ViewProj);
    output.Colour = input.Colour * Material;
    output.Uv = input.Uv;
    output.LightUv = input.LightUv;
    output.FogSoft = float2(saturate(dot(input.Position, FogVector)), 0);
    return output;
}

technique PropInstanced
{
    pass P0
    {
        VertexShader = compile vs_4_0_level_9_3 MainVS();
        PixelShader = compile ps_4_0_level_9_3 MainPS();
    }
    pass Mask
    {
        VertexShader = compile vs_4_0_level_9_3 MainVS();
        PixelShader = compile ps_4_0_level_9_3 MaskPS();
    }
    pass MappedMask
    {
        VertexShader = compile vs_4_0_level_9_3 MappedVS();
        PixelShader = compile ps_4_0_level_9_3 MaskPS();
    }
}
