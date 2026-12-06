using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using DrawEye = System.Action<Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Graphics.RenderTarget2D>;

namespace Barotrauma3D.VR;

internal sealed class VrHost
{
    internal Action<Action<GraphicsDevice, Matrix, DrawEye>?, Action<GraphicsDevice, Matrix, Matrix>?> Connect { get; }
    internal Action<Vector2, Vector3?, Matrix?, Matrix?, Matrix?, int, int?> SetInput { get; }
    internal Action<object?, object?, Vector2> SetBelt { get; }
    internal Action<float?> SetBodyYaw { get; }
    internal Action<Vector2?> SetPanelPointer { get; }
    internal Func<Vector3, Vector3, Vector3> LimitHand { get; }
    internal Func<Vector3, Vector3?> LadderRung { get; }
    internal Func<bool> NearLadder { get; }
    internal Func<Matrix?> Waist { get; }
    internal Func<Texture2D?> StationFeed { get; }
    internal Func<(Matrix? Left, Matrix? Right)> Forearms { get; }
    internal Func<(string Label, Vector3 Position, bool Reachable)?> Prompt { get; }
    internal Func<Matrix, (Vector3 Position, float Remaining)?> RepairTarget { get; }

    internal VrHost()
    {
        Type api = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name == "Barotrauma3D.Workshop")
            .Select(assembly => assembly.GetType("Barotrauma3D.Rendering.VrIntegration"))
            .FirstOrDefault(type => type is not null)
            ?? throw new InvalidOperationException("Enable a Barotrauma 3D build with the VR integration interface.");
        if (api.GetField("Version")?.GetRawConstantValue() is not 1)
        {
            throw new InvalidOperationException("The enabled Barotrauma 3D build uses an incompatible VR interface.");
        }

        Connect = Bind<Action<Action<GraphicsDevice, Matrix, DrawEye>?, Action<GraphicsDevice, Matrix, Matrix>?>>(nameof(Connect));
        SetInput = Bind<Action<Vector2, Vector3?, Matrix?, Matrix?, Matrix?, int, int?>>(nameof(SetInput));
        SetBelt = Bind<Action<object?, object?, Vector2>>(nameof(SetBelt));
        SetBodyYaw = Bind<Action<float?>>(nameof(SetBodyYaw));
        SetPanelPointer = Bind<Action<Vector2?>>(nameof(SetPanelPointer));
        LimitHand = Bind<Func<Vector3, Vector3, Vector3>>(nameof(LimitHand));
        LadderRung = Bind<Func<Vector3, Vector3?>>(nameof(LadderRung));
        NearLadder = Bind<Func<bool>>("get_NearLadder");
        Waist = Bind<Func<Matrix?>>("get_Waist");
        StationFeed = Bind<Func<Texture2D?>>("get_StationFeed");
        Forearms = api.GetMethod("get_Forearms")?.CreateDelegate<Func<(Matrix?, Matrix?)>>() ?? (() => default);
        Prompt = Bind<Func<(string, Vector3, bool)?>>("get_Prompt");
        RepairTarget = Bind<Func<Matrix, (Vector3, float)?>>(nameof(RepairTarget));

        T Bind<T>(string name) where T : Delegate => api.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?
            .CreateDelegate<T>() ?? throw new MissingMethodException(api.FullName, name);
    }
}
