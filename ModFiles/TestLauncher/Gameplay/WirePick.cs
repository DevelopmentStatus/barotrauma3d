using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Gameplay;

/// <summary>
/// Picks wires with the mouse while a connection panel is open. In vanilla a wire is only interactable then: while
/// the panel of an item it is plugged into is open and its other end is loose (or both ends are loose and the panel
/// lists it as disconnected). The panel frees the mouse, so the stock 2D cursor would land somewhere unrelated in
/// the 3D view; the pointer ray is cast through the 3D view instead and tested against each wire's sections on the
/// wall plane it is drawn on. Eligibility, reach and the pick itself stay with the stock code.
/// </summary>
internal sealed class WirePick
{
    /// <summary>How far from a section the pointer may land, in metres per metre of ray distance, and its minimum.</summary>
    private const float ToleranceSlope = 0.012f, MinTolerance = 0.03f;
    /// <summary>Wires lie just in front of the wall they are on, so a wall hit this close behind them does not hide them.</summary>
    private const float WallSlack = 0.05f;

    private readonly PropertyInfo selectedItem, heldItems, itemName;
    private readonly PropertyInfo components;
    private readonly Type panelType, wireType;
    private readonly FieldInfo nodes;
    private readonly PropertyInfo wireConnections, connectionItem, connectionName, connectionWires, wireActive;
    private readonly FieldInfo panelConnections, disconnected;
    private readonly float displayUnits;

    internal object? Hit { get; private set; }
    internal float HitDistance { get; private set; }
    /// <summary>The pointer ray was cast in a recent frame (a connection panel is open in the 3D view).</summary>
    internal bool Active => sampled && Environment.TickCount64 - sampledAt < 250;
    private bool sampled;
    private long sampledAt;
    internal int Candidates { get; private set; }
    internal long Overrides { get; set; }

    internal WirePick(Assembly assembly)
    {
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), item = Get("Item"), wire = Get("Items.Components.Wire"),
            panel = Get("Items.Components.ConnectionPanel"), connection = Get("Items.Components.Connection");
        selectedItem = Required(AccessTools.Property(character, "SelectedItem"), character, "SelectedItem");
        heldItems = Required(AccessTools.Property(character, "HeldItems"), character, "HeldItems");
        itemName = Required(AccessTools.Property(item, "Name"), item, "Name");
        components = Required(AccessTools.Property(item, "Components"), item, "Components");
        panelType = panel;
        wireType = wire;
        nodes = Required(AccessTools.Field(wire, "nodes"), wire, "nodes");
        wireConnections = Required(AccessTools.Property(wire, "Connections"), wire, "Connections");
        wireActive = Required(AccessTools.Property(wire, "IsActive"), wire, "IsActive");
        connectionItem = Required(AccessTools.Property(connection, "Item"), connection, "Item");
        connectionName = Required(AccessTools.Property(connection, "DisplayName"), connection, "DisplayName");
        connectionWires = Required(AccessTools.Property(connection, "Wires"), connection, "Wires");
        panelConnections = Required(AccessTools.Field(panel, "Connections"), panel, "Connections");
        disconnected = Required(AccessTools.Field(panel, "DisconnectedWires"), panel, "DisconnectedWires");
        Type physics = Get("Physics");
        displayUnits = (float)AccessTools.Field(physics, "DisplayToSimRation").GetRawConstantValue()!;
    }

    /// <summary>The connection panel of the player's selected item, if any.</summary>
    internal object? OpenPanel(object player) =>
        selectedItem.GetValue(player) is { } selected ? Component(selected, panelType) : null;

    internal void Clear()
    {
        sampled = false;
        Hit = null;
        Candidates = 0;
    }

    /// <summary>
    /// Casts the pointer ray (scene metres) against the wires drawn this frame. <paramref name="blocked"/> is the
    /// distance to the first hull surface or closed panel along the ray.
    /// </summary>
    internal void Sample(IReadOnlyList<WireSurface> wires, Vector3 origin, Vector3 direction, float blocked)
    {
        sampled = true;
        sampledAt = Environment.TickCount64;
        Hit = null;
        Candidates = 0;
        float best = float.MaxValue;
        float limit = blocked + WallSlack;
        foreach (WireSurface wire in wires)
        {
            if (MathF.Abs(direction.Z) < 0.0001f) { break; }
            float distance = (wire.Z - origin.Z) / direction.Z;
            if (distance <= FirstPersonCamera.NearClip || distance > limit) { continue; }
            if (Component(wire.Item, wireType) is not { } component || nodes.GetValue(component) is not List<Vector2> points ||
                points.Count < 2) { continue; }
            Candidates++;
            Vector3 onPlane = origin + direction * distance;
            Vector2 point = new(onPlane.X, onPlane.Y);
            float tolerance = MathF.Max(MinTolerance, ToleranceSlope * distance);
            float nearest = float.MaxValue;
            for (int i = 0; i < points.Count - 1; i++)
            {
                Vector2 a = wire.Origin + points[i] / displayUnits, b = wire.Origin + points[i + 1] / displayUnits;
                nearest = MathF.Min(nearest, SegmentDistance(point, a, b));
            }
            if (nearest > tolerance) { continue; }
            // Prefer the wire the pointer is closest to, then the nearer one.
            float score = nearest / tolerance + distance * 0.001f;
            if (score >= best) { continue; }
            best = score;
            Hit = wire.Item;
            HitDistance = distance;
        }
    }

    internal string Describe(object? player)
    {
        if (player is null) { return "Wiring: no controlled character."; }
        var lines = new List<string>();
        object? selected = selectedItem.GetValue(player);
        object? panel = OpenPanel(player);
        if (selected is null) { lines.Add("Selected: nothing."); }
        else if (panel is null) { lines.Add($"Selected: {itemName.GetValue(selected)} (no connection panel)."); }
        else
        {
            var connections = (IList)panelConnections.GetValue(panel)!;
            var parts = new List<string>();
            foreach (object connection in connections)
            {
                int count = ((ICollection)connectionWires.GetValue(connection)!).Count;
                parts.Add($"{connectionName.GetValue(connection)} {count}");
            }
            int loose = ((ICollection)disconnected.GetValue(panel)!).Count;
            lines.Add($"Panel: {itemName.GetValue(selected)}, {connections.Count} connections ({string.Join(", ", parts)}), {loose} disconnected wires.");
        }
        foreach (object? held in (IEnumerable)heldItems.GetValue(player)!)
        {
            if (held is null || Component(held, wireType) is not { } wire) { continue; }
            int count = nodes.GetValue(wire) is List<Vector2> points ? points.Count : 0;
            lines.Add($"Held wire: {itemName.GetValue(held)}, {count} nodes, {(wireActive.GetValue(wire) is true ? "being laid" : "idle")}, ends: {Ends(wire)}.");
        }
        lines.Add(!Active
            ? "Pointer wire pick: inactive (open a connection panel in the 3D view)."
            : FormattableString.Invariant($"Pointer wire pick: {Candidates} wires in front of the wall; ") +
              (Hit is null ? "no wire under the pointer." : FormattableString.Invariant($"{itemName.GetValue(Hit)} at {HitDistance:F2} m ({Ends(Component(Hit, wireType)!)}).")) +
              $" Focus set from the 3D pick {Overrides} times.");
        return "Wiring. " + string.Join(" ", lines);
    }

    // ---- Test helpers (offline sandbox): reach a panel and a loose wire without driving the mouse by hand. ----

    /// <summary>What <c>:3d wiring kit</c> hands out: identifier, count, and the slot it should go in (null: any free slot).</summary>
    private static readonly (string Id, int Count, string? Slot)[] Kit =
    [
        ("electriciansgoggles", 1, "Head"),
        ("screwdriver", 1, null), ("wrench", 1, null),
        ("redwire", 3, null), ("bluewire", 3, null), ("orangewire", 2, null), ("greenwire", 2, null), ("blackwire", 2, null),
        ("andcomponent", 1, null), ("orcomponent", 1, null), ("notcomponent", 1, null), ("relaycomponent", 1, null),
        ("signalcheckcomponent", 1, null), ("delaycomponent", 1, null), ("memorycomponent", 1, null), ("oscillator", 1, null),
        ("wificomponent", 1, null), ("button", 2, null), ("lightcomponent", 2, null), ("alarmbuzzer", 1, null),
        ("terminal", 1, null), ("batterycell", 1, null),
    ];

    /// <summary>
    /// Queues the wiring kit into the character's inventory through the stock entity spawner, as
    /// <c>spawnitem &lt;item&gt; inventory</c> does. The goggles go on the head; what does not fit drops at the feet.
    /// </summary>
    internal string GiveKitForTest(object player)
    {
        Assembly assembly = player.GetType().Assembly;
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type itemPrefab = Get("ItemPrefab"), inventoryType = Get("Inventory"), slot = Get("InvSlotType");
        object spawner = AccessTools.Field(Get("Entity"), "Spawner").GetValue(null) ?? throw new InvalidOperationException("No entity spawner.");
        // The identifier struct's namespace differs between builds; take it from the lookup's own parameter.
        MethodInfo find = AccessTools.GetDeclaredMethods(Get("MapEntityPrefab")).FirstOrDefault(method =>
                method.Name == "FindByIdentifier" && method.IsStatic && method.GetParameters().Length == 1)
            ?? throw new MissingMethodException("MapEntityPrefab", "FindByIdentifier");
        Type identifier = find.GetParameters()[0].ParameterType;
        MethodInfo queue = AccessTools.GetDeclaredMethods(spawner.GetType()).First(method =>
            method.Name == "AddItemToSpawnQueue" && method.GetParameters() is { Length: >= 2 } ps &&
            ps[0].ParameterType == itemPrefab && ps[1].ParameterType == inventoryType);
        ParameterInfo[] parameters = queue.GetParameters();
        int slotIndex = Array.FindIndex(parameters, p => p.ParameterType == slot);
        object inventory = AccessTools.Property(player.GetType(), "Inventory").GetValue(player)
            ?? throw new InvalidOperationException("The character has no inventory.");

        int queued = 0;
        var missing = new List<string>();
        foreach (var (id, count, slotName) in Kit)
        {
            object? prefab = find.Invoke(null, [Activator.CreateInstance(identifier, id)]);
            if (prefab is null || !itemPrefab.IsInstanceOfType(prefab)) { missing.Add(id); continue; }
            for (int i = 0; i < count; i++)
            {
                object?[] args = parameters.Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
                args[0] = prefab;
                args[1] = inventory;
                if (slotName is not null && slotIndex >= 0) { args[slotIndex] = Enum.Parse(slot, slotName); }
                queue.Invoke(spawner, args);
                queued++;
            }
        }
        return $"Queued {queued} items into the inventory: electrician's goggles (head), screwdriver, wrench, 12 wires (red, blue, orange, green, black) " +
            "and signal components (and, or, not, relay, signal check, delay, memory, oscillator, wifi, 2 buttons, 2 lights, alarm buzzer, terminal, battery cell). " +
            "Items that do not fit drop at your feet." + (missing.Count > 0 ? $" Not found: {string.Join(", ", missing)}." : "");
    }

    private object? testWire;

    /// <summary>
    /// Equips a screwdriver from the character's inventory, moves the character to the <paramref name="index"/>-th
    /// junction box along the ship and selects it through the stock interaction, as the Select key would.
    /// </summary>
    internal string SelectForTest(object player, int index)
    {
        Assembly assembly = player.GetType().Assembly;
        Type item = assembly.GetType("Barotrauma.Item", throwOnError: true)!;
        Type character = assembly.GetType("Barotrauma.Character", throwOnError: true)!;
        PropertyInfo prefab = AccessTools.Property(item, "Prefab"), world = AccessTools.Property(item, "WorldPosition");
        string Id(object entry) => prefab.GetValue(entry) is { } p ? AccessTools.Property(p.GetType(), "Identifier")?.GetValue(p)?.ToString() ?? "" : "";
        var boxes = new List<(object Item, Vector2 At)>();
        var panelIds = new SortedSet<string>();
        foreach (object entry in (IEnumerable)AccessTools.Field(item, "ItemList").GetValue(null)!)
        {
            if (Component(entry, panelType) is null) { continue; }
            string id = Id(entry);
            panelIds.Add(id);
            if (id.Contains("junctionbox", StringComparison.OrdinalIgnoreCase)) { boxes.Add((entry, (Vector2)world.GetValue(entry)!)); }
        }
        if (boxes.Count == 0) { return $"No junction boxes found. Items with connection panels: {string.Join(", ", panelIds.Take(20))}."; }
        boxes.Sort((a, b) => a.At.X != b.At.X ? a.At.X.CompareTo(b.At.X) : a.At.Y.CompareTo(b.At.Y));
        if (index >= boxes.Count) { return $"Only {boxes.Count} junction boxes."; }

        object inventory = AccessTools.Property(character, "Inventory").GetValue(player)!;
        object? screwdriver = null;
        foreach (object entry in (IEnumerable)AccessTools.Property(inventory.GetType(), "AllItems").GetValue(inventory)!)
        {
            if (Id(entry).Equals("screwdriver", StringComparison.OrdinalIgnoreCase)) { screwdriver = entry; break; }
        }
        if (screwdriver is null) { return "No screwdriver in the inventory. Run enablecheats, then spawnitem screwdriver inventory."; }
        Type slot = assembly.GetType("Barotrauma.InvSlotType", throwOnError: true)!;
        Array hand = Array.CreateInstance(slot, 1);
        hand.SetValue(Enum.Parse(slot, "RightHand"), 0);
        MethodInfo put = AccessTools.GetDeclaredMethods(inventory.GetType()).First(method =>
            method.Name == "TryPutItem" && method.GetParameters() is { Length: >= 3 } ps &&
            ps[0].ParameterType == item && ps[1].ParameterType == character && ps[2].ParameterType.IsAssignableFrom(hand.GetType()));
        object?[] args = put.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        args[0] = screwdriver;
        args[1] = player;
        args[2] = hand;
        put.Invoke(inventory, args);

        var (target, at) = boxes[index];
        AccessTools.Method(character, "TeleportTo", [typeof(Vector2)])!.Invoke(player, [at]);
        bool selected = (bool)AccessTools.Method(item, "TryInteract", [character, typeof(bool), typeof(bool), typeof(bool)])!
            .Invoke(target, [player, false, true, false])!;
        testWire = null;
        return FormattableString.Invariant($"Junction box {index} of {boxes.Count} at ({at.X:F0}, {at.Y:F0}) DU: {(selected ? "selected" : "not selected")}. Screwdriver equipped.");
    }

    /// <summary>
    /// Frees the far end of a wire plugged into the open panel, as dragging it out of the other device's panel would,
    /// so it becomes pickable from the world while this panel stays open.
    /// </summary>
    internal string LooseForTest(object player)
    {
        if (selectedItem.GetValue(player) is not { } selected || OpenPanel(player) is not { } panel) { return "Open a connection panel first (:3d wiring select)."; }
        MethodInfo remove = AccessTools.Method(wireType, "RemoveConnection", [selected.GetType()]);
        foreach (object connection in (IList)panelConnections.GetValue(panel)!)
        {
            foreach (object wire in (IEnumerable)connectionWires.GetValue(connection)!)
            {
                var ends = (Array)wireConnections.GetValue(wire)!;
                object? far = ends.Cast<object?>().FirstOrDefault(end => end is not null && !ReferenceEquals(connectionItem.GetValue(end), selected));
                if (far is null || ends.Cast<object?>().Count(end => end is not null) != 2) { continue; }
                object farItem = connectionItem.GetValue(far)!;
                remove.Invoke(wire, [farItem]);
                testWire = AccessTools.Property(wireType, "Item").GetValue(wire);
                return $"Freed {itemName.GetValue(testWire!)} from {itemName.GetValue(farItem)}; it stays plugged into {connectionName.GetValue(connection)}. Ends: {Ends(wire)}.";
            }
        }
        return "No wire on this panel runs to another device.";
    }

    /// <summary>The scene point (metres) on the wall plane halfway along the longest section of the freed test wire.</summary>
    internal Vector3? TestWirePoint(IReadOnlyList<WireSurface>? wires)
    {
        if (testWire is null || wires is null) { return null; }
        foreach (WireSurface wire in wires)
        {
            if (!ReferenceEquals(wire.Item, testWire) || nodes.GetValue(Component(wire.Item, wireType)!) is not List<Vector2> points) { continue; }
            Vector2 best = Vector2.Zero;
            float longest = -1f;
            for (int i = 0; i < points.Count - 1; i++)
            {
                float length = Vector2.DistanceSquared(points[i], points[i + 1]);
                if (length <= longest) { continue; }
                longest = length;
                best = wire.Origin + (points[i] + points[i + 1]) / (2f * displayUnits);
            }
            return longest < 0f ? null : new Vector3(best, wire.Z);
        }
        return null;
    }

    /// <summary>The item's first component of <paramref name="type"/>, like the stock Item.GetComponent&lt;T&gt;.</summary>
    private object? Component(object item, Type type)
    {
        foreach (object component in (IEnumerable)components.GetValue(item)!)
        {
            if (type.IsInstanceOfType(component)) { return component; }
        }
        return null;
    }

    private string Ends(object wire)
    {
        var ends = (Array)wireConnections.GetValue(wire)!;
        var names = new List<string>();
        foreach (object? end in ends)
        {
            names.Add(end is null ? "loose" : $"{itemName.GetValue(connectionItem.GetValue(end)!)} {connectionName.GetValue(end)}");
        }
        return string.Join(" / ", names);
    }

    private static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 span = b - a;
        float length = span.LengthSquared();
        float t = length < 0.000001f ? 0f : Math.Clamp(Vector2.Dot(point - a, span) / length, 0f, 1f);
        return Vector2.Distance(point, a + span * t);
    }

    private static T Required<T>(T? member, Type type, string name) where T : MemberInfo =>
        member ?? throw new MissingMemberException(type.FullName, name);
}
