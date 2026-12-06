using System.Reflection;
using Barotrauma;
using Barotrauma.Plugins;
using Barotrauma3D.Gameplay;
using Barotrauma3D.Rendering;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma3D.Workshop;

/// <summary>
/// Entry point for the game's own plugin loader (Barotrauma 1.15+). The package's PluginInfo.xml points the game at
/// this assembly; no LuaCs is involved.
/// </summary>
public sealed class WorkshopPlugin : IBarotraumaPlugin
{
    private const string PackageName = "Barotrauma 3D";
    private static readonly Harmony Harmony = new("barotrauma3d.workshop");
    private static readonly Assembly GameAssembly = typeof(ContentPackage).Assembly;
    private static readonly Type GameMainType = GameAssembly.GetType("Barotrauma.GameMain", throwOnError: true)!;
    private static readonly FieldInfo GameScreen = AccessTools.Field(GameMainType, "GameScreen");
    private static bool triedInstall;
    private static ContentPackage? package;

    internal static SmokeRenderer? Renderer { get; private set; }

    public void Init()
    {
        TestLog.FileName = "barotrauma3d-workshop.log";
        package = PluginServiceProvider.GetService<IContentPackageRetrievalService>().ContentPackage;
        // Registered here; the game loads the saved values once the package's content has loaded.
        ISettingsService settings = PluginServiceProvider.GetService<ISettingsService>();
        WorkshopSettings.Register(settings);
        try { RelayClient.Install(settings); }
        catch (Exception error)
        {
            // Optional: without it other 3D players are drawn at the centre depth, as on a server without the relay.
            TestLog.Write($"Server relay support unavailable. {error}");
        }
    }

    public void OnContentLoaded()
    {
        var update = AccessTools.DeclaredMethod(GameMainType, "Update", [typeof(GameTime)]);
        Harmony.Patch(update, postfix: new HarmonyMethod(typeof(WorkshopPlugin), nameof(AfterUpdate)));
        TestLog.Write($"The game loaded the Barotrauma 3D plugin ({package?.Name ?? PackageName}). Waiting for the game screen.");
    }

    private static void AfterUpdate(object __instance)
    {
        try { RelayClient.Poll(Renderer); }
        catch (Exception error)
        {
            TestLog.Write($"Server relay handshake failed; relay support off for this session. {error}");
            RelayClient.Reset();
        }
        if (Renderer is not null)
        {
            WorkshopExtensions.RefreshEnabledPackages();
            return;
        }
        if (triedInstall || GameScreen.GetValue(null) is null) { return; }
        triedInstall = true;

        try
        {
            var source = package ?? ContentPackageManager.EnabledPackages.Regular.First(p => p.Name == PackageName);
            PackagedModels.Root = Path.GetFullPath(Path.Combine(source.Dir, "ModFiles", "Models"));
            TestLog.Write($"Using Workshop models from {PackagedModels.Root}.");
            // Other mods' Barotrauma3D folders and b3d_* attributes (docs/extending.md); failures only cost their models.
            try { WorkshopExtensions.Install(source); }
            catch (Exception error) { TestLog.Write($"Extension mod support unavailable. {error}"); }
            var networkMember = AccessTools.Property(GameMainType, "NetworkMember");
            var connectCommand = AccessTools.Field(GameMainType, "ConnectCommand");
            var isSome = AccessTools.DeclaredMethod(connectCommand.FieldType, "IsSome", Type.EmptyTypes);
            Renderer = SmokeRenderer.TryInstall(GameAssembly,
                () => networkMember.GetValue(null) is not null ||
                    (bool)isSome.Invoke(connectCommand.GetValue(__instance), null)!);
        }
        catch (Exception error)
        {
            TestLog.Write($"Workshop startup failed. {error}");
        }
    }

    public void Dispose()
    {
        foreach (string patchOwner in new[]
        {
            Harmony.Id, "barotrauma3d.render-smoke", "barotrauma3d.gameplay",
            "barotrauma3d.gamepad", "barotrauma3d.sprite-recorder", ShipLighting.PatchId
        })
        {
            Harmony.UnpatchID(patchOwner);
        }
        Renderer?.Shutdown();
        WorkshopSettings.Reset();
        RelayClient.Reset();
        Renderer = null;
        package = null;
        Rendering.SpriteRecorder.Reset();
        ShipLighting.ResetPatches();
        WorkshopExtensions.Reset();
        PackagedModels.Root = null;
        triedInstall = false;
    }
}

/// <summary>
/// The 3D camera for other mods, such as Barotrauma Auto-Play. They find this type by name at run time, so they
/// need no build reference to this mod. Characters are passed as <see cref="object"/> for the same reason.
/// Raise <see cref="Version"/> when a member changes or goes away; adding members keeps it.
/// </summary>
public static class ViewApi
{
    public const int Version = 1;

    /// <summary>The 3D renderer is installed. The other members do nothing until it is.</summary>
    public static bool IsReady => WorkshopPlugin.Renderer is not null;

    /// <summary>The 3D camera is following a character other than <c>Character.Controlled</c>.</summary>
    public static bool IsSpectating => WorkshopPlugin.Renderer?.IsSpectating == true;

    /// <summary>One of this mod's movement keys (forward, backward, strafe) is held.</summary>
    public static bool MoveDown()
    {
        KeyboardState keys = Keyboard.GetState();
        return ControlSettings.Down(Control.Forward, keys) || ControlSettings.Down(Control.Backward, keys) ||
            ControlSettings.Down(Control.StrafeLeft, keys) || ControlSettings.Down(Control.StrafeRight, keys);
    }

    /// <summary>Switches to 3D and follows <paramref name="character"/> in third person.</summary>
    public static void StartSpectating(object character) => WorkshopPlugin.Renderer?.StartSpectating(character);

    /// <summary>Keeps spectating, now following <paramref name="character"/>.</summary>
    public static void FollowSpectatorTarget(object character) => WorkshopPlugin.Renderer?.FollowSpectatorTarget(character);

    /// <param name="keepView">Keep the current first/third-person view instead of the one used before spectating.</param>
    public static void StopSpectating(bool keepView) => WorkshopPlugin.Renderer?.StopSpectating(keepView);
}
