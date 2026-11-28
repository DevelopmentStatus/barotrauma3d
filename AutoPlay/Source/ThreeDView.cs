using System.Reflection;
using Barotrauma;

namespace BarotraumaAutoPlay;

/// <summary>
/// Optional link to the Barotrauma 3D mod. When it is loaded, Auto-Play follows crewmates with its 3D camera and
/// reads its movement bindings. Without it, every call here does nothing and Auto-Play uses the stock 2D camera.
/// The 3D mod is found by name at run time, so neither mod needs the other to build or load.
/// </summary>
internal static class ThreeDView
{
    private const string AssemblyName = "Barotrauma3D.Workshop";
    private const string ApiTypeName = "Barotrauma3D.Workshop.ViewApi";
    private const int SupportedVersion = 1;

    private static Func<bool>? isReady, moveDown, isSpectating;
    private static Action<object>? startSpectating, followTarget;
    private static Action<bool>? stopSpectating;
    private static long nextLookup;
    private static bool loggedLink;

    /// <summary>The 3D mod is loaded and its renderer is running.</summary>
    internal static bool Available
    {
        get
        {
            if (isReady?.Invoke() == true) { return true; }
            // Look again now and then: the 3D renderer installs once the game screen exists, and the game can reload plugins.
            if (Environment.TickCount64 < nextLookup) { return false; }
            nextLookup = Environment.TickCount64 + 2000;
            Bind();
            return isReady?.Invoke() == true;
        }
    }

    internal static bool? MoveDown() => Available ? moveDown!() : null;

    internal static bool IsSpectating => Available && isSpectating!();

    internal static void StartSpectating(Character target) { if (Available) { startSpectating!(target); } }

    internal static void FollowSpectatorTarget(Character target) { if (Available) { followTarget!(target); } }

    internal static void StopSpectating(bool keepView = false) { if (Available) { stopSpectating!(keepView); } }

    internal static void Reset()
    {
        isReady = moveDown = isSpectating = null;
        startSpectating = followTarget = null;
        stopSpectating = null;
        nextLookup = 0;
        loggedLink = false;
    }

    private static void Bind()
    {
        // After a plugin reload an older copy of the 3D assembly can still be listed; use the newest one.
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Reverse())
        {
            if (assembly.GetName().Name != AssemblyName || assembly.GetType(ApiTypeName) is not { } api) { continue; }
            try
            {
                if (api.GetField("Version")?.GetValue(null) is not int version || version < SupportedVersion)
                {
                    Log.Write("The loaded Barotrauma 3D version has no compatible camera link; using the 2D camera.");
                    continue;
                }
                Func<bool> ready = Getter(api, "IsReady");
                if (!ready()) { continue; }
                isReady = ready;
                moveDown = Method<Func<bool>>(api, "MoveDown");
                isSpectating = Getter(api, "IsSpectating");
                startSpectating = Method<Action<object>>(api, "StartSpectating");
                followTarget = Method<Action<object>>(api, "FollowSpectatorTarget");
                stopSpectating = Method<Action<bool>>(api, "StopSpectating");
                if (!loggedLink) { Log.Write("Linked to Barotrauma 3D: Auto-Play follows crewmates in 3D."); }
                loggedLink = true;
                return;
            }
            catch (Exception error) when (error is ArgumentException or MissingMethodException or TargetInvocationException)
            {
                Reset();
                Log.Write($"Could not link to Barotrauma 3D; using the 2D camera. {error.Message}");
                nextLookup = long.MaxValue;
                return;
            }
        }
        isReady = null;
    }

    private static Func<bool> Getter(Type api, string name) =>
        api.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetMethod?.CreateDelegate<Func<bool>>() ??
        throw new MissingMethodException(api.FullName, name);

    private static T Method<T>(Type api, string name) where T : Delegate =>
        api.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.CreateDelegate<T>() ??
        throw new MissingMethodException(api.FullName, name);
}
