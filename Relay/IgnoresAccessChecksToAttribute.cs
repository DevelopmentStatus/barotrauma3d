namespace System.Runtime.CompilerServices;

/// <summary>Honoured by the runtime: lets this assembly use the server's internal types, which the build sees publicized.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
{
    public string AssemblyName { get; } = assemblyName;
}
