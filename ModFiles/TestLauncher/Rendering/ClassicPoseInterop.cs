using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal static class ClassicPoseInterop
{
    internal static System.Numerics.Vector3 Numerics(this Vector3 value) => new(value.X, value.Y, value.Z);
    internal static Vector3 Xna(this System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);

    internal static System.Numerics.Matrix4x4 Numerics(this Matrix value) => new(
        value.M11, value.M12, value.M13, value.M14, value.M21, value.M22, value.M23, value.M24,
        value.M31, value.M32, value.M33, value.M34, value.M41, value.M42, value.M43, value.M44);

    internal static Matrix Xna(this System.Numerics.Matrix4x4 value) => new(
        value.M11, value.M12, value.M13, value.M14, value.M21, value.M22, value.M23, value.M24,
        value.M31, value.M32, value.M33, value.M34, value.M41, value.M42, value.M43, value.M44);
}
