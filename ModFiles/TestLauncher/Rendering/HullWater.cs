using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Live water state of the main submarine's hulls and gaps, read from the stock simulation each frame.
/// Everything is converted to submarine-local metres like <see cref="ShipLayout"/>; nothing is written back.
/// </summary>
internal sealed class HullWater
{
    /// <summary>Metres between the stock wave columns (<c>Hull.WaveWidth</c> = 32 display units).</summary>
    internal const float ColumnMetres = 0.32f;

    internal sealed class Room(object entity, ushort id, RoomRect bounds, Vector2 origin)
    {
        internal object Entity { get; } = entity;
        internal ushort Id { get; } = id;
        internal RoomRect Bounds { get; } = bounds;
        internal Vector2 Origin { get; } = origin;
        /// <summary>The client's smoothed water surface, in metres.</summary>
        internal float Surface { get; set; }
        /// <summary>Displacement of each wave column from the surface, in metres.</summary>
        internal float[] Waves { get; set; } = [];
        internal float Fill { get; set; }
        internal bool Wet => Surface > Bounds.Bottom + 0.01f;

        /// <summary>The wavy surface height at a submarine-local X, clamped inside the hull.</summary>
        internal float SurfaceAt(float x)
        {
            float level = Surface;
            if (Waves.Length > 0)
            {
                float f = Math.Clamp((x - Bounds.Left) / ColumnMetres, 0f, Waves.Length - 1);
                int i = (int)f;
                int j = Math.Min(i + 1, Waves.Length - 1);
                level += MathHelper.Lerp(Waves[i], Waves[j], f - i);
            }
            return Math.Clamp(level, Bounds.Bottom, Bounds.Top);
        }

        internal bool Contains(Vector2 point) =>
            point.X >= Bounds.Left && point.X <= Bounds.Right && point.Y >= Bounds.Bottom && point.Y <= Bounds.Top;
    }

    internal sealed class Opening(object entity, RoomRect bounds, bool horizontal, Room[] linked)
    {
        internal object Entity { get; } = entity;
        internal RoomRect Bounds { get; } = bounds;
        internal bool Horizontal { get; } = horizontal;
        /// <summary>Linked hulls in stock order: left then right, or top then bottom. One entry for an outside gap.</summary>
        internal Room[] Linked { get; } = linked;
        /// <summary>The stock smoothed flow force, display units; at most 500 per axis.</summary>
        internal Vector2 Flow { get; set; }
        internal float Open { get; set; }
        internal Room? Target { get; set; }
    }

    private readonly float units;
    private readonly FieldInfo drawSurface, waveY, waterVolume;
    private readonly PropertyInfo volume, waterVolumeSetter, flow, open, flowTarget;
    private readonly Dictionary<object, Room> byHull = new(ReferenceEqualityComparer.Instance);

    internal Room[] Rooms { get; }
    internal Opening[] Openings { get; }

    internal HullWater(Assembly game, ShipLayout layout)
    {
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        units = (float)AccessTools.Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
        Type map = TypeOf("MapEntity");
        Type hullType = TypeOf("Hull");
        Type gapType = TypeOf("Gap");
        PropertyInfo owner = AccessTools.Property(map, "Submarine");
        PropertyInfo rect = AccessTools.Property(map, "Rect");
        FieldInfo linkedTo = AccessTools.Field(map, "linkedTo");
        PropertyInfo horizontal = AccessTools.Property(gapType, "IsHorizontal");
        drawSurface = Required(AccessTools.Field(hullType, "drawSurface"), "Hull.drawSurface");
        waveY = Required(AccessTools.Field(hullType, "waveY"), "Hull.waveY");
        waterVolume = Required(AccessTools.Field(hullType, "waterVolume"), "Hull.waterVolume");
        volume = Required(AccessTools.Property(hullType, "Volume"), "Hull.Volume");
        waterVolumeSetter = Required(AccessTools.Property(hullType, "WaterVolume"), "Hull.WaterVolume");
        flow = Required(AccessTools.Property(gapType, "LerpedFlowForce"), "Gap.LerpedFlowForce");
        open = Required(AccessTools.Property(gapType, "Open"), "Gap.Open");
        flowTarget = Required(AccessTools.Property(gapType, "FlowTargetHull"), "Gap.FlowTargetHull");

        foreach (ShipCell cell in layout.Cells)
        {
            byHull.Add(cell.Entity, new Room(cell.Entity, cell.Id, cell.Bounds, layout.Origins[owner.GetValue(cell.Entity)!]));
        }
        var openings = new List<Opening>();
        foreach (object gap in (IEnumerable)AccessTools.Field(gapType, "GapList").GetValue(null)!)
        {
            if (owner.GetValue(gap) is not { } sub || !layout.Origins.TryGetValue(sub, out Vector2 origin)) { continue; }
            Room[] linked = ((IEnumerable)linkedTo.GetValue(gap)!).Cast<object>()
                .Select(entity => byHull.GetValueOrDefault(entity)).OfType<Room>().ToArray();
            if (linked.Length == 0) { continue; }
            Rectangle r = (Rectangle)rect.GetValue(gap)!;
            var bounds = new RoomRect((r.X - origin.X) / units, (r.Y - origin.Y) / units, r.Width / units, r.Height / units);
            openings.Add(new Opening(gap, bounds, (bool)horizontal.GetValue(gap)!, linked));
        }
        Rooms = byHull.Values.ToArray();
        Openings = openings.ToArray();
    }

    /// <summary>Reads this frame's surfaces, waves and gap flows.</summary>
    internal void Update()
    {
        foreach (Room room in Rooms)
        {
            room.Surface = ((float)drawSurface.GetValue(room.Entity)! - room.Origin.Y) / units;
            var raw = (float[]?)waveY.GetValue(room.Entity) ?? [];
            if (room.Waves.Length != raw.Length) { room.Waves = new float[raw.Length]; }
            for (int i = 0; i < raw.Length; i++) { room.Waves[i] = raw[i] / units; }
            float capacity = (float)volume.GetValue(room.Entity)!;
            room.Fill = capacity > 0f ? (float)waterVolume.GetValue(room.Entity)! / capacity : 0f;
        }
        foreach (Opening opening in Openings)
        {
            opening.Flow = (Vector2)flow.GetValue(opening.Entity)!;
            opening.Open = (float)open.GetValue(opening.Entity)!;
            object? target = flowTarget.GetValue(opening.Entity);
            opening.Target = target is null ? null : byHull.GetValueOrDefault(target);
        }
    }

    /// <summary>Debug: sets a hull's water through the stock <c>WaterVolume</c> setter, as the editwater console tool does.</summary>
    internal void SetFill(Room room, float fraction)
    {
        float capacity = (float)volume.GetValue(room.Entity)!;
        waterVolumeSetter.SetValue(room.Entity, Math.Clamp(fraction, 0f, 1f) * capacity);
    }

    internal Room? RoomAt(Vector2 point) => Rooms.FirstOrDefault(room => room.Contains(point));

    /// <summary>Converts a stock sub-relative display position (particles, limbs) to submarine-local metres.</summary>
    internal Vector2 ToLocal(Vector2 display, object hull) => (display - byHull[hull].Origin) / units;

    internal float Units => units;

    private static T Required<T>(T? member, string name) where T : MemberInfo =>
        member ?? throw new MissingMemberException(name);
}
