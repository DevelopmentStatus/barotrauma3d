using System.Linq.Expressions;
using System.Reflection;

namespace Barotrauma3D.Rendering;

/// <summary>
/// A game field or property read through a compiled delegate instead of <see cref="PropertyInfo.GetValue(object)"/>:
/// no boxing of value types and no argument arrays, for members read every frame. <typeparamref name="T"/> is the
/// member's type (or a type it converts to, such as <c>object</c> for a game class). Falls back to reflection if the
/// expression can't be compiled.
/// </summary>
internal sealed class Accessor<T>
{
    private readonly Func<object?, T> get;

    internal MemberInfo Member { get; }

    internal Accessor(MemberInfo member)
    {
        Member = member;
        try { get = Compile(member); }
        catch (Exception error)
        {
            TestLog.Write($"Compiled access to {member.DeclaringType?.Name}.{member.Name} unavailable; using reflection. {error.GetBaseException().Message}");
            get = member is FieldInfo field
                ? instance => (T)field.GetValue(instance)!
                : instance => (T)((PropertyInfo)member).GetValue(instance)!;
        }
    }

    internal T GetValue(object? instance) => get(instance);

    /// <summary>Writes through reflection (rare: a few writes a frame at most).</summary>
    internal void SetValue(object? instance, object? value)
    {
        if (Member is FieldInfo field) { field.SetValue(instance, value); }
        else { ((PropertyInfo)Member).SetValue(instance, value); }
    }

    private static Func<object?, T> Compile(MemberInfo member)
    {
        ParameterExpression instance = Expression.Parameter(typeof(object), "instance");
        bool isStatic = member switch
        {
            FieldInfo field => field.IsStatic,
            PropertyInfo property => property.GetMethod?.IsStatic ?? throw new MissingMethodException(member.Name, "get"),
            _ => throw new ArgumentException($"{member.Name} is not a field or property."),
        };
        Type owner = member.DeclaringType!;
        Expression? target = isStatic ? null
            : owner.IsValueType ? Expression.Unbox(instance, owner) : Expression.Convert(instance, owner);
        Expression access = member is FieldInfo f ? Expression.Field(target, f) : Expression.Property(target, (PropertyInfo)member);
        if (access.Type != typeof(T)) { access = Expression.Convert(access, typeof(T)); }
        return Expression.Lambda<Func<object?, T>>(access, instance).Compile();
    }
}
