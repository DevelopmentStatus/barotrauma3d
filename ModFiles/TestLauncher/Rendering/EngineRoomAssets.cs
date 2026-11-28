using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal readonly record struct RoomRect(float Left, float Top, float Width, float Height)
{
    internal float Right => Left + Width;
    internal float Bottom => Top - Height;
    internal float MidX => Left + Width / 2;
}

internal readonly record struct RoomSprite(Texture2D Texture, Rectangle Source);

internal sealed class EngineRoomAssets
{
    internal required RoomRect Bounds { get; init; }
    internal required RoomRect Opening { get; init; }
    internal required RoomSprite Wall { get; init; }
    internal required RoomSprite Trim { get; init; }
    internal required RoomSprite Door { get; init; }
    internal required RoomSprite Crate { get; init; }
    internal required (RoomRect Bounds, RoomSprite Sprite)[] Furniture { get; init; }
    internal required Func<float> DoorFraction { get; init; }

    internal static EngineRoomAssets Read(Assembly game)
    {
        Type TypeOf(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type submarineType = TypeOf("Submarine");
        object submarine = AccessTools.Property(submarineType, "MainSub").GetValue(null)
            ?? throw new InvalidOperationException("No main submarine loaded.");
        Vector2 hidden = (Vector2)AccessTools.Property(submarineType, "HiddenSubPosition").GetValue(submarine)!;
        float units = (float)AccessTools.Field(TypeOf("Physics"), "DisplayToSimRation").GetRawConstantValue()!;
        Type entityType = TypeOf("MapEntity");
        PropertyInfo rectField = AccessTools.Property(entityType, "Rect");
        PropertyInfo owner = AccessTools.Property(entityType, "Submarine");
        FieldInfo prefab = AccessTools.Field(entityType, "Prefab");
        FieldInfo identifier = AccessTools.Field(prefab.FieldType, "Identifier");
        PropertyInfo entitySprite = AccessTools.Property(entityType, "Sprite");
        Type spriteType = entitySprite.PropertyType;
        PropertyInfo texture = AccessTools.Property(spriteType, "Texture");
        PropertyInfo source = AccessTools.Property(spriteType, "SourceRect");
        Type hullType = TypeOf("Hull");
        PropertyInfo roomName = AccessTools.Property(hullType, "RoomName");

        bool InMainSub(object value) => ReferenceEquals(owner.GetValue(value), submarine);
        string? Id(object value) => prefab.GetValue(value) is { } entry ? identifier.GetValue(entry)?.ToString() : null;
        RoomRect Rect(object value)
        {
            var rect = (Rectangle)rectField.GetValue(value)!;
            return new RoomRect((rect.X - hidden.X) / units, (rect.Y - hidden.Y) / units, rect.Width / units, rect.Height / units);
        }
        RoomSprite Sprite(object? value)
        {
            if (value is null || texture.GetValue(value) is not Texture2D atlas)
            {
                throw new InvalidOperationException("A required stock sprite has no texture.");
            }
            return new RoomSprite(atlas, (Rectangle)source.GetValue(value)!);
        }

        var hulls = ((IEnumerable)AccessTools.Field(hullType, "HullList").GetValue(null)!).Cast<object>();
        object hull = hulls.Single(value => InMainSub(value) &&
            string.Equals(roomName.GetValue(value) as string, "roomname.engineroom", StringComparison.OrdinalIgnoreCase));
        RoomRect bounds = Rect(hull);

        Type gapType = TypeOf("Gap");
        PropertyInfo horizontal = AccessTools.Property(gapType, "IsHorizontal");
        PropertyInfo gapDoor = AccessTools.Property(gapType, "ConnectedDoor");
        var gaps = ((IEnumerable)AccessTools.Field(hullType, "ConnectedGaps").GetValue(hull)!).Cast<object>();
        object gap = gaps.Single(value => (bool)horizontal.GetValue(value)! &&
            MathF.Abs(Rect(value).MidX - bounds.Right) < 0.25f && gapDoor.GetValue(value) is not null);
        object door = gapDoor.GetValue(gap)!;
        PropertyInfo open = AccessTools.Property(door.GetType(), "OpenState");
        PropertyInfo broken = AccessTools.Property(door.GetType(), "IsBroken");
        FieldInfo doorSprite = AccessTools.Field(door.GetType(), "doorSprite");

        var entities = ((IEnumerable)AccessTools.Field(entityType, "MapEntityList").GetValue(null)!).Cast<object>()
            .Where(InMainSub)
            .Where(value =>
            {
                RoomRect rect = Rect(value);
                return rect.Left < bounds.Right && rect.Right > bounds.Left &&
                    rect.Top > bounds.Bottom && rect.Bottom < bounds.Top;
            }).ToArray();
        object Find(string key) =>
            entities.First(value => string.Equals(Id(value), key, StringComparison.OrdinalIgnoreCase));

        Type itemPrefab = TypeOf("ItemPrefab");
        MethodInfo findPrefab = AccessTools.Method(itemPrefab, "Find", [typeof(string), identifier.FieldType]);
        object crateKey = Activator.CreateInstance(identifier.FieldType, "metalcrate")!;
        object cratePrefab = findPrefab.Invoke(null, ["", crateKey])!;

        return new EngineRoomAssets
        {
            Bounds = bounds,
            Opening = Rect(gap),
            Wall = Sprite(entitySprite.GetValue(Find("ff_wall_c3"))),
            Trim = Sprite(entitySprite.GetValue(Find("decopanel4"))),
            Door = Sprite(doorSprite.GetValue(door)),
            Crate = Sprite(AccessTools.Property(itemPrefab, "Sprite").GetValue(cratePrefab)),
            Furniture = entities
                .Where(value => Id(value) is "mediumsteelcabinet" or "reactor1")
                .Select(value => (Rect(value), Sprite(entitySprite.GetValue(value)))).ToArray(),
            DoorFraction = () => (bool)broken.GetValue(door)! ? 1f : Math.Clamp((float)open.GetValue(door)!, 0f, 1f),
        };
    }
}
