using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace Barotrauma3D.Rendering;

/// <summary>
/// A hull plate as the volumetric beams see it: a segment in the ship's plane (metres) that is solid where the depth
/// |z| is at least <paramref name="Inner"/> (0 for a plate through the whole depth), out to the outer skin. Plates are
/// symmetric front to back: a window or a door cut leaves an open band |z| &lt; Inner in the middle.
/// </summary>
internal readonly record struct HullOccluder(Vector2 A, Vector2 B, float Inner)
{
    /// <summary>The occluder for a rectangle with one edge along the depth (z), or null for any other plate.</summary>
    internal static HullOccluder? From(Vector3 start, Vector3 across, Vector3 up)
    {
        Vector3 depth, edge;
        if (Depthwise(across, up)) { (depth, edge) = (across, up); }
        else if (Depthwise(up, across)) { (depth, edge) = (up, across); }
        else { return null; }
        float lo = MathF.Min(start.Z, start.Z + depth.Z), hi = MathF.Max(start.Z, start.Z + depth.Z);
        float inner = lo <= 0.001f && hi >= -0.001f ? 0f : MathF.Min(MathF.Abs(lo), MathF.Abs(hi));
        var a = new Vector2(start.X, start.Y);
        return new HullOccluder(a, a + new Vector2(edge.X, edge.Y), inner);

        static bool Depthwise(Vector3 depth, Vector3 edge) =>
            MathF.Abs(depth.X) + MathF.Abs(depth.Y) < 1e-4f && MathF.Abs(depth.Z) > 1e-4f &&
            MathF.Abs(edge.Z) < 1e-4f && MathF.Abs(edge.X) + MathF.Abs(edge.Y) > 1e-4f;
    }
}

/// <summary>
/// The hull's walls, floors, ceilings and closed doors as occluders for the volumetric beams, independent of the shadow
/// atlas: always on, for every beam light, with no depth bias. The hull is axis-aligned plate extruded through the ship's
/// depth, so it is a 2D problem plus a depth band: for each light, a row of <see cref="Width"/> directions in the ship's
/// plane (a diamond parametrisation, cheap to invert in the shader) holds, as a fraction of the light's reach,
/// <list type="bullet">
/// <item>x: the distance to the first plate through the whole depth;</item>
/// <item>y: the distance to the first plate with an open band before it (an end window, a door or hatch cut);</item>
/// <item>z: that plate's open half-depth, as a fraction of the outer skin's.</item>
/// </list>
/// The shader finds where the segment from the light to a march sample crosses those distances and at what depth, so
/// light still goes through an end window's glass band or past the hull in front of or behind it. The table depends only
/// on the light's position, so the hull's part for lights that don't move (searchlights) is cached; closed doors and
/// hatches are drawn over a copy each frame, only across the directions they cover. The CPU builds it; the GPU tests
/// every march step against it.
/// </summary>
internal sealed class BeamHullOcclusion : IDisposable
{
    /// <summary>Directions per light. 2048 is about 0.25 degrees: 9 cm at 20 m.</summary>
    internal const int Width = 2048;

    /// <summary>Row 0 is open (nothing blocks); one row per beam after it.</summary>
    internal const int Rows = VolumetricBeams.MaxBeams + 1;

    /// <summary>Plates this close to a light don't stop it, so a lamp or turret set into the hull still shines out.</summary>
    private const float MinHit = 0.06f;

    private const int MaxCached = 48;

    private readonly record struct Key(int X, int Y, int Reach);

    private Texture2D? texture;
    private bool half;
    // What each row of the texture holds: the cached hull part and the doors drawn over it.
    private readonly (Vector4[]? Hull, int Doors)[] uploaded = new (Vector4[]?, int)[Rows];
    private readonly Vector4[]?[] rowBuffers = new Vector4[]?[Rows];
    private readonly Dictionary<Key, Vector4[]> cache = [];
    private IReadOnlyList<HullOccluder> plates = [];
    private readonly List<HullOccluder> doors = [];
    private readonly List<HullOccluder> near = [];
    private HalfVector4[]? halfRow;
    private object? scene;
    private readonly Stopwatch watch = new();
    private int rebuilt;

    private static readonly Vector4[] OpenRow = Enumerable.Repeat(new Vector4(1f, 1f, 1f, 0f), Width).ToArray();

    /// <summary>Why the table couldn't be created (the beams then pass through the hull, as before), or null.</summary>
    internal string? Failure { get; private set; }

    internal Texture2D? Texture => texture;

    /// <summary>The outer skin's half-depth: past it a segment runs in front of or behind the hull.</summary>
    private static float Outer => ShipInterior.HalfDepth + ShipInterior.ShellThickness;

    /// <summary>The shader's Hull parameters for a light nothing blocks.</summary>
    // The reach is what a texel of 1 means: it must dwarf any distance a light reaches, or "no plate" becomes a wall
    // that far out (a 1 m reach cut clipped lamps' glow to a tube 1 m around them).
    internal static Vector4 Open => new(0.5f / Rows, 0f, 1e4f, Outer);

    /// <summary>Starts a frame: this ship's plates and the doors as they stand now.</summary>
    internal void Begin(GraphicsDevice graphics, ShipInterior ship)
    {
        watch.Restart();
        rebuilt = 0;
        Create(graphics);
        if (!ReferenceEquals(scene, ship))
        {
            cache.Clear();
            scene = ship;
            plates = ship.BeamOccluders;
        }
        doors.Clear();
        ship.AddPanelOccluders(doors);
        watch.Stop();
    }

    /// <summary>
    /// Fills row <paramref name="row"/> for <paramref name="light"/>, whose beam or glow reaches <paramref name="reach"/>
    /// metres from it, and returns the shader's Hull parameters (x the row, z the reach, w the outer half-depth).
    /// Lamps confined to their room (<see cref="ItemLights.Light.Clip"/>) already stop at its walls and use the open row.
    /// </summary>
    internal Vector4 Row(int row, in ItemLights.Light light, float reach)
    {
        if (texture is null || light.Clip is not null || row <= 0 || row >= Rows) { return Open; }
        watch.Start();
        var origin = new Vector2(light.Position.X, light.Position.Y);
        var key = new Key((int)MathF.Round(origin.X * 100f), (int)MathF.Round(origin.Y * 100f), (int)MathF.Round(reach * 10f));
        float range = key.Reach / 10f;
        if (!cache.TryGetValue(key, out Vector4[]? data))
        {
            if (cache.Count >= MaxCached) { cache.Clear(); }
            data = Build(origin, range);
            cache.Add(key, data);
            rebuilt++;
        }
        // The closed doors and hatches within reach, and whether they stand as this row was last uploaded.
        near.Clear();
        int doorHash = 17;
        foreach (HullOccluder door in doors)
        {
            if (SegmentDistanceSquared(origin, door.A, door.B) >= range * range) { continue; }
            near.Add(door with { A = door.A - origin, B = door.B - origin });
            doorHash = HashCode.Combine(doorHash, (int)(door.A.X * 1000f), (int)(door.A.Y * 1000f), (int)(door.B.X * 1000f), (int)(door.B.Y * 1000f));
        }
        if (!ReferenceEquals(uploaded[row].Hull, data) || uploaded[row].Doors != doorHash)
        {
            if (near.Count == 0) { Upload(row, data); }
            else
            {
                Vector4[] buffer = rowBuffers[row] ??= new Vector4[Width];
                Array.Copy(data, buffer, Width);
                foreach (HullOccluder door in near) { AddDoor(buffer, door, range); }
                Upload(row, buffer);
            }
            uploaded[row] = (data, doorHash);
        }
        watch.Stop();
        return new Vector4((row + 0.5f) / Rows, 0f, range, Outer);
    }

    /// <summary>
    /// Draws a closed door or hatch (relative to the light) over a row: the directions between its ends, the short way
    /// round, get it as a plate through the whole depth where it is nearer than what they hold.
    /// </summary>
    private static void AddDoor(Vector4[] row, HullOccluder door, float reach)
    {
        int first = Texel(door.A), last = Texel(door.B);
        int span = (last - first + Width) % Width;
        if (span > Width / 2) { (first, span) = (last, Width - span); }
        Vector2 edge = door.B - door.A;
        for (int k = 0; k <= span; k++)
        {
            int i = (first + k) % Width;
            Vector2 ray = Vector2.Normalize(Direction(i));
            float denominator = Cross(ray, edge);
            if (MathF.Abs(denominator) < 1e-9f) { continue; }
            float s = Cross(door.A, edge) / denominator;
            float u = Cross(door.A, ray) / denominator;
            if (s < MinHit || u < -1e-3f || u > 1f + 1e-3f) { continue; }
            float full = s / reach;
            if (full >= row[i].X) { continue; }
            // A plate with an open band now only counts while it is still in front.
            row[i] = row[i].Y >= full ? new Vector4(full, 1f, 1f, 0f) : row[i] with { X = full };
        }
    }

    /// <summary>The texel of a direction, the shader's mapping (see <see cref="Direction"/>).</summary>
    private static int Texel(Vector2 v)
    {
        float t = v.X / (MathF.Abs(v.X) + MathF.Abs(v.Y) + 1e-5f);
        float u = 0.5f - (v.Y >= 0f ? 1f : -1f) * (0.25f + 0.25f * t);
        return Math.Clamp((int)(u * Width), 0, Width - 1);
    }

    internal string Describe() => Failure is not null ? $"hull occlusion off: {Failure}"
        : texture is null ? "hull occlusion not created yet"
        : FormattableString.Invariant($"hull occlusion {plates.Count} plates and {doors.Count} closed doors, {rebuilt} rows rebuilt, {watch.Elapsed.TotalMilliseconds:F2} ms, {(half ? "half" : "float")} table");

    private Vector4[] Build(Vector2 origin, float reach)
    {
        near.Clear();
        foreach (HullOccluder occluder in plates)
        {
            if (SegmentDistanceSquared(origin, occluder.A, occluder.B) < reach * reach)
            {
                near.Add(occluder with { A = occluder.A - origin, B = occluder.B - origin });
            }
        }
        float outer = Outer;
        var data = new Vector4[Width];
        for (int i = 0; i < Width; i++)
        {
            Vector2 ray = Vector2.Normalize(Direction(i));
            float full = reach, part = reach, inner = 0f;
            foreach (HullOccluder occluder in near)
            {
                Vector2 edge = occluder.B - occluder.A;
                float denominator = Cross(ray, edge);
                if (MathF.Abs(denominator) < 1e-9f) { continue; }
                float s = Cross(occluder.A, edge) / denominator;
                if (s < MinHit || s >= full) { continue; }
                float u = Cross(occluder.A, ray) / denominator;
                // A hair of overlap so neighbouring plates leave no crack at their joint.
                if (u < -1e-4f || u > 1f + 1e-4f) { continue; }
                if (occluder.Inner <= 0f) { full = s; }
                else if (s < part) { part = s; inner = occluder.Inner; }
            }
            if (part >= full) { part = reach; inner = outer; }
            data[i] = new Vector4(full / reach, part / reach, MathF.Min(inner / outer, 1f), 0f);
        }
        return data;
    }

    /// <summary>
    /// Texel <paramref name="i"/>'s direction: the diamond |x| + |y| = 1 walked from +x through +y, -x and -y. The shader
    /// maps a direction v back with u = 0.5 - sign(v.y) (0.25 + 0.25 v.x / (|v.x| + |v.y|)).
    /// </summary>
    private static Vector2 Direction(int i)
    {
        float u = (i + 0.5f) / Width;
        if (u < 0.5f)
        {
            float t = 1f - 4f * u;
            return new Vector2(t, 1f - MathF.Abs(t));
        }
        float b = 4f * u - 3f;
        return new Vector2(b, MathF.Abs(b) - 1f);
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static float SegmentDistanceSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float length = ab.LengthSquared();
        float t = length < 1e-9f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / length, 0f, 1f);
        return Vector2.DistanceSquared(p, a + ab * t);
    }

    private void Create(GraphicsDevice graphics)
    {
        if (Failure is not null || (texture is not null && ReferenceEquals(texture.GraphicsDevice, graphics) && !texture.IsDisposed)) { return; }
        texture?.Dispose();
        texture = null;
        Array.Clear(uploaded);
        string? error = null;
        // Half floats where the device has them (feature level 9_3 samples them, point filtered), else full floats.
        foreach (SurfaceFormat format in new[] { SurfaceFormat.HalfVector4, SurfaceFormat.Vector4 })
        {
            try
            {
                texture = new Texture2D(graphics, Width, Rows, false, format);
                half = format == SurfaceFormat.HalfVector4;
                for (int row = 0; row < Rows; row++) { Upload(row, OpenRow); }
                return;
            }
            catch (Exception exception)
            {
                error = exception.GetBaseException().Message;
                texture?.Dispose();
                texture = null;
            }
        }
        Failure = error ?? "no float texture format";
        TestLog.Write($"Beam hull occlusion disabled: {Failure}");
    }

    private void Upload(int row, Vector4[] data)
    {
        var rectangle = new Rectangle(0, row, Width, 1);
        if (half)
        {
            halfRow ??= new HalfVector4[Width];
            for (int i = 0; i < Width; i++) { halfRow[i] = new HalfVector4(data[i]); }
            texture!.SetData(0, rectangle, halfRow, 0, Width);
        }
        else
        {
            texture!.SetData(0, rectangle, data, 0, Width);
        }
    }

    public void Dispose()
    {
        texture?.Dispose();
        texture = null;
    }
}
