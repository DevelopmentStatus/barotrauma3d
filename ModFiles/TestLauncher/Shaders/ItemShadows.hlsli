Texture2D ShadowMap : register(SHADOW_SLOT);
sampler ShadowSampler : register(SHADOW_SAMPLER);

// The six faces occupy consecutive columns, in +X, -X, +Y, -Y, +Z, -Z order.
// Shadow: x row center (negative when disabled), y inverse row count, z half a face texel, w light size in metres
// (0 = hard edges).
// Each face is rendered by ItemShadowAtlas with Matrix.CreateLookAt (up +Y, or +Z for the Y faces), which is
// right-handed: the ±X faces put +Z / -Z on the right, not the D3D cube-map convention. The lookup below must
// match that exactly, or a shadow lands mirrored in depth (in front of an occluder instead of behind it).

// Stored radial depth (distance / range) at a face coordinate, kept inside the face.
float ShadowDepth(float face, float2 uv, float4 shadow)
{
    uv = clamp(uv, shadow.z, 1 - shadow.z);
    float2 depth = ShadowMap.Sample(ShadowSampler, float2((face + uv.x) / 6, shadow.x + (uv.y - 0.5) * shadow.y)).rg;
    return dot(depth, float2(1, 1.0 / 255));
}

float Visibility(float3 ray, float inverseRange, float4 shadow)
{
    if (shadow.x < 0) { return 1; }
    float3 axis = abs(ray);
    float face;
    float2 projected;
    float major;
    if (axis.x >= max(axis.y, axis.z))
    {
        face = ray.x >= 0 ? 0 : 1;
        major = max(axis.x, 0.0001);
        projected = float2(ray.x >= 0 ? ray.z : -ray.z, ray.y);
    }
    else if (axis.y >= axis.z)
    {
        face = ray.y >= 0 ? 2 : 3;
        major = axis.y;
        projected = float2(ray.y >= 0 ? ray.x : -ray.x, ray.z);
    }
    else
    {
        face = ray.z >= 0 ? 4 : 5;
        major = axis.z;
        projected = float2(ray.z >= 0 ? -ray.x : ray.x, ray.y);
    }
    float2 uv = projected / major * float2(0.5, -0.5) + 0.5;
    float distance = length(ray);
    float receiver = (distance - max(0.06, distance * 0.018)) * inverseRange;
    float centre = ShadowDepth(face, uv, shadow);
    if (shadow.w <= 0) { return step(receiver, centre); }

    // Soft edges, contact-hardening (a cut-down PCSS). A world offset s at the receiver is s * 0.5 / major in face
    // coordinates. First find the average blocker depth around the point, then blur by the penumbra the light's
    // size casts across the gap between blocker and receiver: sharp where a foot meets the floor, soft on the wall.
    float texel = shadow.z * 2;
    float2 search = max(0.5 * shadow.w / major, texel * 1.5);
    float4 around = float4(
        ShadowDepth(face, uv + search * float2(-1, -1), shadow), ShadowDepth(face, uv + search * float2(1, -1), shadow),
        ShadowDepth(face, uv + search * float2(-1, 1), shadow), ShadowDepth(face, uv + search * float2(1, 1), shadow));
    float4 blocked = step(around, receiver);
    float centreBlocked = step(centre, receiver);
    float count = dot(blocked, 1) + centreBlocked;
    if (count < 0.5) { return 1; }
    float blocker = (dot(around * blocked, 1) + centre * centreBlocked) / count;
    float penumbra = shadow.w * clamp((receiver - blocker) / max(blocker, 0.002), 0, 3);
    float radius = clamp(0.5 * penumbra / major, texel * 0.75, texel * 6);

    // Eight taps on two rotated squares plus the centre.
    float lit = step(receiver, centre);
    float2 a = radius * float2(0.5, 0.5), b = radius * float2(1, 0);
    lit += step(receiver, ShadowDepth(face, uv + a, shadow));
    lit += step(receiver, ShadowDepth(face, uv - a, shadow));
    lit += step(receiver, ShadowDepth(face, uv + float2(a.x, -a.y), shadow));
    lit += step(receiver, ShadowDepth(face, uv - float2(a.x, -a.y), shadow));
    lit += step(receiver, ShadowDepth(face, uv + b, shadow));
    lit += step(receiver, ShadowDepth(face, uv - b, shadow));
    lit += step(receiver, ShadowDepth(face, uv + b.yx, shadow));
    lit += step(receiver, ShadowDepth(face, uv - b.yx, shadow));
    return lit / 9;
}
