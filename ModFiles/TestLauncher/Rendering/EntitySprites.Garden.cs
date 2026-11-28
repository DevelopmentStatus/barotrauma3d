using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>:3d garden</c>: a test helper for the planter and plant models. Spawn a planter and a seed with the stock
/// console first (<c>spawnitem smallplanter inventory</c>, <c>spawnitem tobaccovineseed inventory</c>); the command drops
/// a carried planter at the player's feet (or takes the loose one nearest), fixes it to the floor and plants the
/// nearest seed (carried or loose) in it. The stock <c>growthdelay 0.05</c> then grows it in seconds.
/// </summary>
internal sealed partial class EntitySprites
{
    internal string GardenCommand()
    {
        Type Get(string name) => gameAssembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type itemType = Get("Item"), holdable = Get("Items.Components.Holdable");
        if (AccessTools.Property(Get("Character"), "Controlled").GetValue(null) is not { } player) { return "Control a character first."; }
        Vector2 near = entityDraw(player);
        object? playerInventory = AccessTools.Property(Get("Character"), "Inventory").GetValue(player);
        object? planter = null, seed = null;
        float planterDistance = float.MaxValue, seedDistance = float.MaxValue;
        foreach (object item in items(null))
        {
            if (entityRemoved(item) || itemPrefab(item) is not { } prefab) { continue; }
            object? holder = parentInventory(item);
            if (holder is not null && !ReferenceEquals(holder, playerInventory)) { continue; }
            string id = prefabId(prefab).ToString() ?? "";
            // Carried items count as nearest.
            float distance = holder is null ? Vector2.DistanceSquared(entityDraw(item), near) : -1f;
            if (id is "smallplanter" or "largeplanter" && distance < planterDistance) { planter = item; planterDistance = distance; }
            else if (id.EndsWith("seed", StringComparison.Ordinal) && distance < seedDistance) { seed = item; seedDistance = distance; }
        }
        if (planter is null) { return "No planter: spawnitem smallplanter inventory (or largeplanter)"; }
        if (parentInventory(planter) is not null)
        {
            ReflectionCompat.Invoke(ReflectionCompat.Method(itemType, "Drop", Get("Character"), typeof(bool), typeof(bool))!, planter, player, true, true);
        }

        var components = (IEnumerable)AccessTools.Property(itemType, "Components").GetValue(planter)!;
        object? hold = components.Cast<object>().FirstOrDefault(holdable.IsInstanceOfType);
        if (hold is null) { return "The planter has no Holdable."; }
        bool attached = (bool)AccessTools.Property(holdable, "Attached").GetValue(hold)!;
        if (!attached) { AccessTools.Method(holdable, "AttachToWall").Invoke(hold, null); }

        if (seed is null) { return "Planter attached. No seed to plant: spawnitem tobaccovineseed inventory"; }
        object inventory = AccessTools.Property(itemType, "OwnInventory").GetValue(planter)!;
        MethodInfo put = inventory.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == "TryPutItem" && m.GetParameters() is { Length: >= 3 } p && p[0].ParameterType == itemType &&
                p[1].ParameterType.Name == "Character");
        // (item, user, allowedSlots, then optional flags: createNetworkEvent, ignoreCondition, triggerOnInsertedEffects)
        object?[] arguments = put.GetParameters().Select((p, i) => i switch { 0 => seed, < 3 => null, < 6 => (object?)true, _ => ReflectionCompat.DefaultOf(p) }).ToArray();
        bool planted = (bool)put.Invoke(inventory, arguments)!;
        return planted ? "Planter attached and seed planted. Speed it up with: growthdelay 0.05" : "Planter attached; the seed did not fit.";
    }
}
