using System.Collections;
using HarmonyLib;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>:3d prosthetic</c>: a test helper for Barotrauma 1.15 prosthetics. Sever a limb and spawn a prosthetic first
/// (<c>severlimb /me RightArm RightForearm</c>, <c>spawnitem prostheticbasicarm inventory</c>); the command moves the
/// carried prosthetic into the controlled character's prosthetic slots, as the health interface does.
/// </summary>
internal sealed partial class EntitySprites
{
    internal string ProstheticCommand()
    {
        Type Get(string name) => gameAssembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        Type character = Get("Character"), itemType = Get("Item"), slotType = Get("InvSlotType");
        if (AccessTools.Property(character, "Controlled").GetValue(null) is not { } player) { return "Control a character first."; }
        if (AccessTools.Property(character, "Inventory").GetValue(player) is not { } inventory) { return "The character has no inventory."; }
        var all = (IEnumerable)AccessTools.Property(inventory.GetType(), "AllItems").GetValue(inventory)!;
        object? prosthetic = all.Cast<object>().FirstOrDefault(item => itemPrefab(item) is { } prefab &&
            prefabId(prefab).ToString() is { } id && (id.StartsWith("prosthetic", StringComparison.Ordinal) || id == "woodenleg"));
        if (prosthetic is null) { return "No prosthetic carried: spawnitem prostheticbasicarm inventory"; }

        // Every prosthetic slot; the item's Wearable decides which of them it fits.
        Array slots = Array.CreateInstance(slotType, 4);
        string[] names = ["RightHandProsthetic", "LeftHandProsthetic", "RightLegProsthetic", "LeftLegProsthetic"];
        for (int i = 0; i < names.Length; i++) { slots.SetValue(Enum.Parse(slotType, names[i]), i); }
        var put = inventory.GetType().GetMethods().First(m => m.Name == "TryPutItem" && m.GetParameters() is { Length: >= 3 } p &&
            p[0].ParameterType == itemType && p[1].ParameterType == character && p[2].ParameterType.IsAssignableFrom(slots.GetType()));
        object?[] arguments = put.GetParameters().Select((p, i) => i switch { 0 => prosthetic, 1 => player, 2 => slots, _ => ReflectionCompat.DefaultOf(p) }).ToArray();
        bool equipped = (bool)put.Invoke(inventory, arguments)!;
        string name = itemPrefab(prosthetic) is { } prefab ? prefabId(prefab).ToString() ?? "prosthetic" : "prosthetic";
        return equipped ? $"Equipped {name} as a prosthetic." : $"{name} did not fit a prosthetic slot (is the matching limb severed?).";
    }
}
