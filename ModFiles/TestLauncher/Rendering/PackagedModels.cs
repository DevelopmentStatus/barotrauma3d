namespace Barotrauma3D.Rendering;

internal static class PackagedModels
{
    // The plugin loader may load the assembly from memory, so the package supplies the asset root.
    internal static string? Root { get; set; }
}
