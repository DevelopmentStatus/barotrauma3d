using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Gameplay;

/// <summary>
/// Reads the turret a periscope is driving. The stock <c>Controller</c> sets the user's <c>ViewTarget</c> to the
/// connected turret item while it is selected, and aims it from <c>CursorWorldPosition</c> relative to the barrel
/// pivot (<c>WorldRect</c> corner plus <c>TransformedBarrelPos</c>, Y flipped). Turret angles use the stock convention:
/// clockwise from +X, so the barrel's world direction (Y up) is (cos R, −sin R).
/// </summary>
internal sealed class TurretLink
{
    internal readonly record struct Mount(object Item, object Turret, string Name, Vector2 PivotWorld, float Rotation,
        float MinRotation, float MaxRotation, bool Ready)
    {
        /// <summary>The barrel's current world direction (Y up).</summary>
        internal Vector2 Barrel => new(MathF.Cos(Rotation), -MathF.Sin(Rotation));
        /// <summary>The arc covers (nearly) the whole circle, so the aim is never clamped.</summary>
        internal bool FullCircle => MaxRotation - MinRotation >= MathHelper.TwoPi - 0.01f;
        internal bool Fixed => MathF.Abs(MaxRotation - MinRotation) < 0.001f;
    }

    private readonly Type turretType;
    private readonly PropertyInfo viewTarget, components, worldRect, barrelPos, rotation, itemName;
    private readonly FieldInfo minRotation, maxRotation;
    private readonly FieldInfo? reload;
    private readonly MethodInfo? hasPower;
    private readonly Type itemType;

    internal TurretLink(Assembly assembly)
    {
        Type Get(string name) => assembly.GetType($"Barotrauma.{name}", throwOnError: true)!;
        itemType = Get("Item");
        turretType = Get("Items.Components.Turret");
        viewTarget = Required(AccessTools.Property(Get("Character"), "ViewTarget"), "Character.ViewTarget");
        components = Required(AccessTools.Property(itemType, "Components"), "Item.Components");
        worldRect = Required(AccessTools.Property(itemType, "WorldRect"), "Item.WorldRect");
        itemName = Required(AccessTools.Property(itemType, "Name"), "Item.Name");
        barrelPos = Required(AccessTools.Property(turretType, "TransformedBarrelPos"), "Turret.TransformedBarrelPos");
        rotation = Required(AccessTools.Property(turretType, "Rotation") ?? AccessTools.Property(turretType, "BarrelRotation"), "Turret.Rotation");
        minRotation = Required(AccessTools.Field(turretType, "minRotation"), "Turret.minRotation");
        maxRotation = Required(AccessTools.Field(turretType, "maxRotation"), "Turret.maxRotation");
        // Optional: only colour the reticle.
        reload = AccessTools.Field(turretType, "reload");
        hasPower = AccessTools.DeclaredMethod(turretType, "HasPowerToShoot", Type.EmptyTypes);
    }

    /// <summary>The turret this character is looking through, or null.</summary>
    internal Mount? Resolve(object character)
    {
        if (viewTarget.GetValue(character) is not { } target || !itemType.IsInstanceOfType(target)) { return null; }
        object? turret = null;
        foreach (object component in (IEnumerable)components.GetValue(target)!)
        {
            if (turretType.IsInstanceOfType(component)) { turret = component; break; }
        }
        if (turret is null) { return null; }
        var rect = (Rectangle)worldRect.GetValue(target)!;
        var barrel = (Vector2)barrelPos.GetValue(turret)!;
        var pivot = new Vector2(rect.X + barrel.X, rect.Y - barrel.Y);
        bool ready = true;
        try
        {
            if (reload?.GetValue(turret) is float wait && wait > 0f) { ready = false; }
            if (hasPower?.Invoke(turret, null) is false) { ready = false; }
        }
        catch (TargetInvocationException) { }
        return new Mount(target, turret, itemName.GetValue(target) as string ?? "turret", pivot,
            (float)rotation.GetValue(turret)!, (float)minRotation.GetValue(turret)!, (float)maxRotation.GetValue(turret)!, ready);
    }

    /// <summary>
    /// The item this character looks through when it is not a turret (a surveillance center's camera), or null.
    /// </summary>
    internal object? ViewTargetItem(object character)
    {
        if (viewTarget.GetValue(character) is not { } target || !itemType.IsInstanceOfType(target)) { return null; }
        foreach (object component in (IEnumerable)components.GetValue(target)!)
        {
            if (turretType.IsInstanceOfType(component)) { return null; }
        }
        return target;
    }

    internal string Describe(object character) =>
        $"stock view target: {viewTarget.GetValue(character)?.ToString() ?? "none"}";

    private static T Required<T>(T? member, string name) where T : MemberInfo =>
        member ?? throw new MissingMemberException(name);
}
