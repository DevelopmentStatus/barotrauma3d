using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// The wiring overlay of electrician's goggles (a StatusHUD with debugwiring) and the debug wiring mode. While
/// <c>ConnectionPanel.ShouldDebugDrawWiring</c> is on, vanilla's <c>Wire.DebugDraw</c> adds a pulsing red glow along
/// powered wires and dots that run along wires carrying a signal, once in the item pass and again in the light map.
/// Neither survives the 3D wall props: the colours are faint and additive (the props are alpha tested), and a static
/// wire's recorded draws are cached once stable, which would freeze the pulse. So the overlay is kept out of the
/// cached wire records and the stock <c>DebugDraw</c> is recorded again every frame for each wire in view, then
/// drawn additively just in front of the wire.
/// </summary>
internal sealed partial class EntitySprites
{
    /// <summary>Clearance from the back wall to the wire centreline, in metres.</summary>
    private const float WireWallLift = 0.02f;
    /// <summary>Small depth range that keeps the stock ordering of overlapping wires.</summary>
    private const float WireLayerDepth = 0.008f;
    /// <summary>Gap between the ribbon's foremost edge and the overlay, in metres.</summary>
    private const float WireGlowLift = 0.006f;
    /// <summary>Vanilla draws the overlay at 0.2 in the item pass and 0.4 into the light map.</summary>
    private const float WireGlowAlpha = 0.6f;
    private const float WireHighlightScale = 1.4f;
    // The stock wiring colours are UI-bright. Give the insulation headroom for the room's light modulation.
    private const float WireAlbedo = 0.55f;

    /// <summary>Premultiplied colours added to what is behind them, like the overlay's light-map pass.</summary>
    private static readonly BlendState WireGlowBlend = new()
    {
        Name = "Barotrauma3D.WireGlow",
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero, AlphaDestinationBlend = Blend.One,
    };

    private static bool wireDebugHooked;
    /// <summary>Set while this class records the overlay itself; any other recording skips it.</summary>
    private static bool recordingWireDebug;

    private readonly SpriteQuadBatch wireGlow = new();
    private readonly WireMesh wireMesh = new();
    private readonly PlacedWires placedWires = new();
    private readonly List<Vector2> wireNodes = [];
    private readonly List<Vector3> hanging = [];
    private FieldInfo? wireNextNode, wireCanPlace;
    private PropertyInfo? wireConnections;
    private PropertyInfo? debugWiring, itemComponents, spriteSource;
    // Read for every wire every frame: compiled, so the bools, colour and width aren't boxed (see Accessor).
    private Accessor<Color>? itemColorProperty;
    private Accessor<bool>? itemHighlighted, wireHidden;
    private Accessor<float>? wireWidth;
    private FieldInfo? wireNodeList, wireSpriteField;
    /// <summary>Each wire item's Wire component (an item's components never change), so it isn't looked up every frame.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<object?>> wireComponents = new();
    private MethodInfo? wireDebugDraw;
    private Type? wireType;
    private bool wireDebugFailed;
    private int wireGlowWires, wireGlowQuads;
    /// <summary>Stock highlight colour of a wire (Wire.higlightColor in the game view).</summary>
    private static readonly Color WireHighlight = Color.LightGreen;

    /// <summary>The stock flag set by electrician's goggles (for half a second after each update) or debugwiring.</summary>
    internal bool DebugWiring => BindWireDebug() && debugWiring!.GetValue(null) is true;

    internal string DescribeWireDebug() => !BindWireDebug()
        ? "3D wires unavailable (see the test log)."
        : $"Cables: {placedWires.Wires + wireMesh.Wires} of {wireSurfaces.Count} wires, " +
          $"{placedWires.Triangles + wireMesh.Triangles} triangles (GPU lighting {(placedWires.Active ? "on" : "off")}). " + (DebugWiring
            ? $"Wiring overlay on: {wireGlowQuads} glow and signal quads on {wireGlowWires} wires."
            : "Wiring overlay off (wear electrician's goggles, or run debugwiring).");

    private bool BindWireDebug()
    {
        if (debugWiring is not null) { return true; }
        if (wireDebugFailed) { return false; }
        try
        {
            Type panel = gameAssembly.GetType("Barotrauma.Items.Components.ConnectionPanel", throwOnError: true)!;
            wireType = gameAssembly.GetType("Barotrauma.Items.Components.Wire", throwOnError: true)!;
            Type item = gameAssembly.GetType("Barotrauma.Item", throwOnError: true)!;
            wireDebugDraw = AccessTools.DeclaredMethod(wireType, "DebugDraw", [typeof(SpriteBatch), typeof(float)])
                ?? throw new MissingMethodException(wireType.FullName, "DebugDraw");
            itemComponents = AccessTools.Property(item, "Components") ?? throw new MissingMemberException(item.FullName, "Components");
            itemColorProperty = new(AccessTools.Property(item, "Color") ?? throw new MissingMemberException(item.FullName, "Color"));
            itemHighlighted = new(AccessTools.Property(item, "IsHighlighted") ?? throw new MissingMemberException(item.FullName, "IsHighlighted"));
            wireNodeList = AccessTools.Field(wireType, "nodes") ?? throw new MissingMemberException(wireType.FullName, "nodes");
            wireWidth = new(AccessTools.Property(wireType, "Width") ?? throw new MissingMemberException(wireType.FullName, "Width"));
            wireHidden = AccessTools.Field(wireType, "Hidden") is { } hidden ? new(hidden) : null;
            wireNextNode = AccessTools.Field(wireType, "newNodePos") ?? throw new MissingMemberException(wireType.FullName, "newNodePos");
            wireCanPlace = AccessTools.Field(wireType, "canPlaceNode") ?? throw new MissingMemberException(wireType.FullName, "canPlaceNode");
            wireConnections = AccessTools.Property(wireType, "Connections") ?? throw new MissingMemberException(wireType.FullName, "Connections");

            wireSpriteField = AccessTools.Field(wireType, "wireSprite") ?? throw new MissingMemberException(wireType.FullName, "wireSprite");
            spriteSource = AccessTools.Property(wireSpriteField.FieldType, "SourceRect")
                ?? throw new MissingMemberException(wireSpriteField.FieldType.FullName, "SourceRect");
            PropertyInfo flag = AccessTools.Property(panel, "ShouldDebugDrawWiring")
                ?? throw new MissingMemberException(panel.FullName, "ShouldDebugDrawWiring");
            if (!wireDebugHooked)
            {
                new Harmony("barotrauma3d.wire-debug").Patch(wireDebugDraw,
                    prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(EntitySprites), nameof(SkipRecordedWireDebug))));
                wireDebugHooked = true;
            }
            debugWiring = flag;
            return true;
        }
        catch (Exception error)
        {
            wireDebugFailed = true;
            TestLog.Write($"3D wiring overlay unavailable. {error.GetBaseException().Message}");
            return false;
        }
    }

    /// <summary>Keeps the overlay out of a wire's ordinary (cached) recorded draws; the 2D view is unaffected.</summary>
    private static bool SkipRecordedWireDebug() => SpriteRecorder.Target is null || recordingWireDebug;

    /// <summary>
    /// Notes a wire with nodes in this scene, placed or being laid. Stock nodes are relative to the sub's
    /// DrawPosition + HiddenSubPosition, which is where its sections draw from; <paramref name="local"/> maps that
    /// origin into this scene. The ribbon centreline sits close to the back wall, behind mounted displays.
    /// </summary>
    private void AddWireSurface(object item, object submarine, Func<Vector2, Vector2> local)
    {
        if (entityRemoved(item) || itemHidden(item) || !itemVisible(item) || !BindWireDebug()) { return; }
        if (WireComponent(item) is not { } component || wireNodeList!.GetValue(component) is not List<Vector2> { Count: > 0 }) { return; }
        // Like the stock Wire.GetDrawOffset: a wire carried outside every hull has no sub, and draws from its connections'.
        if ((owner(item) ?? ConnectedSub(component)) is not { } sub || !InScene(sub, submarine)) { return; }
        float layer = (0.5f - Math.Clamp(itemDepth(item), 0f, 1f)) * WireLayerDepth;
        float z = -ShipInterior.HalfDepth + WireWallLift + layer;
        wireSurfaces.Add(new WireSurface(item, local(subDraw(sub) + subHidden(sub)), z, sub));
    }

    private object? ConnectedSub(object component)
    {
        if (wireConnections!.GetValue(component) is not Array ends) { return null; }
        foreach (object? end in ends)
        {
            if (end is not null && connectionItem(end) is { } connected && owner(connected) is { } sub) { return sub; }
        }
        return null;
    }

    /// <summary>
    /// Queues placed cables for the GPU and generates the live laying preview. The CPU mesh also serves as the
    /// fallback if the cable lighting effect cannot run.
    /// </summary>
    private void AddWireMeshes(GraphicsDevice graphics, Func<Vector2, Vector2> local, Vector3 camera)
    {
        wireMesh.Clear();
        placedWires.Begin(graphics, batch.Lighting);
        if (wireSurfaces.Count == 0 || !BindWireDebug()) { return; }
        Func<Vector3, Vector3, Vector3>? light = batch.Lighting is { Active: true } lighting ? lighting.ShadeWire : null;
        foreach (WireSurface wire in wireSurfaces)
        {
            if (WireComponent(wire.Item) is not { } component || wireHidden?.GetValue(component) is true ||
                wireNodeList!.GetValue(component) is not List<Vector2> nodes || nodes.Count == 0) { continue; }
            float radius = WireRadius(component);
            Color tint = itemColorProperty!.GetValue(wire.Item);
            if (nodes.Count >= 2)
            {
                bool highlighted = itemHighlighted!.GetValue(wire.Item) is true;
                float meshRadius = highlighted ? radius * WireHighlightScale : radius;
                Color meshTint = highlighted ? WireHighlight : new Color(tint.ToVector3() * WireAlbedo);
                if (placedWires.Active) { placedWires.Add(wire, nodes, displayUnits, meshRadius, meshTint); }
                else
                {
                    wireNodes.Clear();
                    foreach (Vector2 node in nodes) { wireNodes.Add(wire.Origin + node / displayUnits); }
                    wireMesh.Add(wireNodes, wire.Z, meshRadius, meshTint, camera, light);
                }
                AddFrontWallRuns(wire, component, nodes, meshRadius, meshTint, light, local);
            }
            if (Gameplay.WireLayingState.Fresh && ReferenceEquals(Gameplay.WireLayingState.Wire, wire.Item))
            {
                AddLayingPreview(wire, component, nodes, radius, tint, light, local, camera);
            }
        }
    }

    /// <summary>How far under the ceiling a cable to a front-wall device runs across the room, in metres.</summary>
    private const float CeilingRunDrop = 0.04f;

    /// <summary>
    /// A wire stays on the back wall, but a device it plugs into may stand on the front wall (see
    /// <see cref="FrontWallPieces"/>). For each such end the cable carries on from its last node on the back wall: up to
    /// the ceiling, across it to the front wall, and down to the device's connector, mirrored like the device itself.
    /// </summary>
    private void AddFrontWallRuns(WireSurface wire, object component, List<Vector2> nodes, float radius, Color tint,
        Func<Vector3, Vector3, Vector3>? light, Func<Vector2, Vector2> local)
    {
        if (Layout is null || wireConnections!.GetValue(component) is not Array ends) { return; }
        foreach (object? end in ends)
        {
            if (end is null || connectionItem(end) is not { } device || ResolveProp(device) is not (string name, _))
            {
                continue;
            }
            ModelSources.PropEntry? placement = PropConfig(device);
            if (!UsesFrontWall(name, placement?.Mount ?? ModelSources.PropMount.Auto)) { continue; }
            Vector2 at = local(entityDraw(device));
            if (Layout.Walls.RegionAt(owner(device), at) is not { } room) { continue; }
            Vector2 first = wire.Origin + nodes[0] / displayUnits, last = wire.Origin + nodes[^1] / displayUnits;
            Vector2 node = Vector2.DistanceSquared(first, at) <= Vector2.DistanceSquared(last, at) ? first : last;
            float ceiling = MathF.Max(node.Y, room.Top - CeilingRunDrop - radius);
            float front = ShipInterior.HalfDepth - WireWallLift;
            // The front-wall model is turned half a turn about its centre, so its connector is mirrored across it.
            float plug = 2f * at.X - node.X;
            hanging.Clear();
            hanging.Add(new Vector3(node, wire.Z));
            hanging.Add(new Vector3(node.X, ceiling, wire.Z));
            hanging.Add(new Vector3(node.X, ceiling, front));
            hanging.Add(new Vector3(plug, ceiling, front));
            hanging.Add(new Vector3(plug, node.Y, front));
            if (placement?.ZOffset is float zOffset && zOffset != 0f)
            {
                hanging.Add(new Vector3(plug, node.Y, front + zOffset));
            }
            wireMesh.AddFree(hanging, radius, tint, light);
        }
    }

    /// <summary>Half-width of the ribbon, based on the wire sprite's height and stock width multiplier.</summary>
    private float WireRadius(object component)
    {
        float width = wireWidth!.GetValue(component);
        float sourceHeight = wireSpriteField!.GetValue(component) is { } sprite && spriteSource!.GetValue(sprite) is Rectangle source
            ? source.Height : 16f;
        return MathF.Max(0.006f, width * sourceHeight / displayUnits * 0.5f);
    }

    /// <summary>
    /// The 3D counterpart of the stock laying preview (Wire.Draw while IsActive): a paler run from the last node to where
    /// the next node would snap, a square marker there (green where a node can go, red where the stock code refuses),
    /// and the loose end sagging from the wall to the wire in the player's hand.
    /// </summary>
    private void AddLayingPreview(WireSurface wire, object component, List<Vector2> nodes, float radius, Color tint,
        Func<Vector3, Vector3, Vector3>? light, Func<Vector2, Vector2> local, Vector3 camera)
    {
        Vector2 last = wire.Origin + nodes[^1] / displayUnits;
        Vector2 hangFrom = last;
        if (Gameplay.WireLayingState.Valid && wireNextNode!.GetValue(component) is Vector2 next && next != Vector2.Zero)
        {
            Vector2 snapped = wire.Origin + next / displayUnits;
            bool placeable = wireCanPlace!.GetValue(component) is true;
            wireNodes.Clear();
            wireNodes.Add(last);
            wireNodes.Add(snapped);
            Vector3 previewTint = Vector3.Lerp(tint.ToVector3(), Vector3.One, 0.55f) * WireAlbedo;
            wireMesh.Add(wireNodes, wire.Z, radius * 0.8f, new Color(previewTint), camera, light);
            wireMesh.AddMarker(snapped, wire.Z, 0.035f, 0.005f, placeable ? Color.LimeGreen : Color.Red, camera);
            hangFrom = snapped;
        }

        Vector3 start = new(hangFrom, wire.Z);
        Vector3 hand = posedGrips.TryGetValue(wire.Item, out Vector3 grip)
            ? grip
            : new Vector3(local(entityDraw(wire.Item)), PlayerView?.Head.Z ?? 0f);
        // A slack cable: a quadratic curve whose middle drops by a quarter of the span.
        float span = Vector3.Distance(start, hand);
        if (span < 0.01f) { return; }
        Vector3 middle = (start + hand) / 2f - Vector3.UnitY * MathF.Max(0.05f, span * 0.25f);
        hanging.Clear();
        const int steps = 12;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1f - t;
            hanging.Add(u * u * start + 2f * u * t * middle + t * t * hand);
        }
        wireMesh.AddFree(hanging, radius, tint, light);
    }

    /// <summary>Records this frame's overlay for every wire in view, in this scene's metres.</summary>
    private void AddWireDebug(Func<Vector2, Vector2> local)
    {
        wireGlow.Clear();
        wireGlowWires = wireGlowQuads = 0;
        if (recorder is null || wireSurfaces.Count == 0 || !DebugWiring) { return; }
        List<RecordedDraw> draws = SpriteRecorder.Draws;
        var sections = SpriteRecorder.VertexDraws;
        object?[] args = [recorder, WireGlowAlpha];
        foreach (WireSurface wire in wireSurfaces)
        {
            if (WireComponent(wire.Item) is not { } component) { continue; }
            draws.Clear();
            sections.Clear();
            SpriteRecorder.Target = recorder;
            SpriteRecorder.CollectVertices = true;
            recordingWireDebug = true;
            try { wireDebugDraw!.Invoke(component, args); }
            catch (Exception error)
            {
                wireDebugFailed = true;
                debugWiring = null;
                TestLog.Write($"3D wiring overlay disabled. {error.GetBaseException().Message}");
                return;
            }
            finally
            {
                recordingWireDebug = false;
                SpriteRecorder.CollectVertices = false;
                SpriteRecorder.Target = null;
            }
            if (draws.Count == 0 && sections.Count == 0) { continue; }
            wireGlowWires++;
            float z = wire.Z + WallWireVertex.MaxDepthOverhang + WireGlowLift;
            foreach (RecordedDraw draw in draws)
            {
                Vector2 loc = local(new Vector2(draw.Position.X, -draw.Position.Y));
                wireGlow.Add(new SpriteQuad(new RoomSprite(draw.Texture, draw.Source), draw.Origin, draw.Scale / displayUnits,
                    new Vector3(loc, z), Vector3.UnitX, -draw.Rotation, draw.Effects, draw.Color));
                wireGlowQuads++;
            }
            // Stock section quads are start+, start-, end+, end- (2D world, Y down); walk them round as start+, end+, end-, start-.
            foreach (var (texture, vertices) in sections)
            {
                (Vector3, Vector2) Corner(VertexPositionColorTexture vertex) =>
                    (new Vector3(local(new Vector2(vertex.Position.X, -vertex.Position.Y)), z), vertex.TextureCoordinate);
                wireGlow.AddCorners(texture, vertices[0].Color, Corner(vertices[0]), Corner(vertices[2]), Corner(vertices[3]), Corner(vertices[1]));
                wireGlowQuads++;
            }
        }
        draws.Clear();
        sections.Clear();
    }

    private object? WireComponent(object item)
    {
        if (wireComponents.TryGetValue(item, out var known)) { return known.Value; }
        object? found = null;
        foreach (object component in (IEnumerable)itemComponents!.GetValue(item)!)
        {
            if (wireType!.IsInstanceOfType(component)) { found = component; break; }
        }
        wireComponents.AddOrUpdate(item, new System.Runtime.CompilerServices.StrongBox<object?>(found));
        return found;
    }

    private void DrawWires(GraphicsDevice graphics, AlphaTestEffect effect, BoundingFrustum? frustum, Vector3 camera)
    {
        placedWires.Draw(graphics, effect, batch.Lighting, frustum, displayUnits, camera);
        try { wireMesh.Draw(graphics, effect); }
        catch (Exception error)
        {
            wireDebugFailed = true;
            debugWiring = null;
            wireMesh.Clear();
            TestLog.Write($"3D wires disabled. {error.GetBaseException().Message}");
        }
        if (wireGlowQuads > 0) { wireGlow.DrawGlow(graphics, effect, WireGlowBlend); }
    }
}
