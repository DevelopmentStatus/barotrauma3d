using System.Reflection;
using HarmonyLib;

namespace Barotrauma3D;

/// <summary>
/// Game updates tend to append optional parameters to methods and turn fields into properties (Barotrauma 1.15 did
/// both: Item.Drop, Item.IsInteractable, Holdable.CanBeAttached, Inventory.TryPutItem, Submarine.TeamID). These
/// lookups accept either form, so the mod runs against the old and the new game.
/// </summary>
internal static class ReflectionCompat
{
    /// <summary>
    /// The overload of <paramref name="name"/> whose leading parameters accept <paramref name="leading"/>
    /// (or base types of them) and whose remaining parameters are all optional; the shortest such overload wins.
    /// </summary>
    internal static MethodInfo? Method(Type type, string name, params Type[] leading) =>
        AccessTools.GetDeclaredMethods(type).Concat(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Where(method => method.Name == name && method.GetParameters() is { } p && p.Length >= leading.Length &&
                leading.Select((t, i) => p[i].ParameterType.IsAssignableFrom(t)).All(match => match) &&
                p.Skip(leading.Length).All(extra => extra.IsOptional))
            .OrderBy(method => method.GetParameters().Length)
            .FirstOrDefault();

    /// <summary>Calls <paramref name="method"/> with <paramref name="arguments"/> and the defaults of any parameters past them.</summary>
    internal static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
    {
        ParameterInfo[] parameters = method.GetParameters();
        if (parameters.Length == arguments.Length) { return method.Invoke(target, arguments); }
        var full = new object?[parameters.Length];
        for (int i = 0; i < full.Length; i++)
        {
            full[i] = i < arguments.Length ? arguments[i] : DefaultOf(parameters[i]);
        }
        return method.Invoke(target, full);
    }

    internal static object? DefaultOf(ParameterInfo parameter) =>
        parameter.HasDefaultValue && parameter.DefaultValue is not DBNull ? parameter.DefaultValue
        : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;

    /// <summary>A getter for a field or property named <paramref name="name"/>, whichever the game has.</summary>
    internal static Func<object?, object?>? Getter(Type type, string name)
    {
        if (AccessTools.Property(type, name) is { GetMethod: not null } property) { return property.GetValue; }
        if (AccessTools.Field(type, name) is { } field) { return field.GetValue; }
        return null;
    }
}
