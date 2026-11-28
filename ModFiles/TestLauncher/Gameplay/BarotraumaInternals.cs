#if WORKSHOP
using System.Runtime.CompilerServices;

// The build references publicized copies of the game assemblies; the shipping game keeps internal types.
[assembly: IgnoresAccessChecksTo("Barotrauma")]

namespace System.Runtime.CompilerServices;

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
{
    public string AssemblyName { get; } = assemblyName;
}
#endif
