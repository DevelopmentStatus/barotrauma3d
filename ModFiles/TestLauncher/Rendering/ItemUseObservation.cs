using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Barotrauma3D.Rendering;

/// <summary>Observes accepted primary Holdable use on any item and derives a brief, actor-scoped sustained-use value.</summary>
internal static class ItemUseObservation
{
    private sealed class Use
    {
        internal bool Repeated;
        internal long Last;
        internal object? User;
    }

    private static readonly ConditionalWeakTable<object, Use> Items = new();
    private static Type? holdable;
    private const double SustainSeconds = 0.15;
    internal static bool Available { get; private set; }

    internal static void Install(Assembly assembly, Harmony harmony)
    {
        Type TypeOf(string name) => assembly.GetType("Barotrauma." + name, throwOnError: true)!;
        Type item = TypeOf("Item");
        holdable = TypeOf("Items.Components.Holdable");
        var use = AccessTools.DeclaredMethod(item, "UseItemComponent",
            [TypeOf("Items.Components.ItemComponent"), typeof(float), TypeOf("Character"), TypeOf("Limb"), TypeOf("Entity"), TypeOf("Character")]);
        if (use?.ReturnType != typeof(bool))
        {
            throw new MissingMethodException("Could not resolve the stock accepted-use callback.");
        }
        harmony.Patch(use, postfix: new HarmonyMethod(typeof(ItemUseObservation), nameof(OnAcceptedUse)));
        Available = true;
    }

    private static void OnAcceptedUse(object __instance, object __0, object? __2, bool __result)
    {
        if (!__result || __2 is null || __0.GetType() != holdable) { return; }
        Use use = Items.GetValue(__instance, _ => new Use());
        long now = Stopwatch.GetTimestamp();
        use.Repeated = ReferenceEquals(use.User, __2) && Stopwatch.GetElapsedTime(use.Last, now).TotalSeconds <= SustainSeconds;
        use.Last = now;
        use.User = __2;
    }

    internal static (bool Accepted, bool Sustained) Read(object item, object user)
    {
        if (!Items.TryGetValue(item, out Use? use) || !ReferenceEquals(use.User, user) ||
            Stopwatch.GetElapsedTime(use.Last).TotalSeconds > SustainSeconds) { return default; }
        return (true, use.Repeated);
    }
}
