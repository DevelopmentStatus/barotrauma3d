using Barotrauma;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Reflection.Emit;
using DrawEye = System.Action<Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Graphics.RenderTarget2D>;
using Device = SharpDX.Direct3D11.Device;

namespace Barotrauma3D.VR;

public sealed class VrPlugin : IBarotraumaPlugin
{
    private const string ProbeCommand = "b3dvr_probe";
    private const string VrCommand = "b3dvr";
    private static readonly Func<bool>? ConsoleIsOpen = AccessTools.PropertyGetter(
        typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole"), "IsOpen")?.CreateDelegate<Func<bool>>();
    private static VrPlugin? runningPlugin;
    private readonly Harmony lifecycle = new("barotrauma3d.vr.lifecycle");
    private IDebugConsole? console;
    private VrSettings settings = null!;
    private string loaderPath = "";
    private VrHost? host;
    private OpenXrSession? session;
    private VrHud? hud;
    private VrControls? controls;
    private SpriteBatch? mirrorBatch;
    private RenderTarget2D? mirrorFrame;

    public void Init() => settings = new VrSettings(PluginServiceProvider.GetService<ISettingsService>());

    public void OnContentLoaded()
    {
        var debugConsole = PluginServiceProvider.GetService<IDebugConsole>();
        string assemblyDirectory = Path.GetDirectoryName(typeof(VrPlugin).Assembly.Location)!;
        loaderPath = Path.Combine(assemblyDirectory, "openxr_loader.dll");

        debugConsole.RegisterCommand(ProbeCommand, "Check the Direct3D 11 device and active OpenXR runtime.",
            CommandFlags.DoNotRelayToServer, _ =>
            {
                var device = GameMain.Instance?.GraphicsDevice?.Handle as Device;
                debugConsole.NewMessage(device is { NativePointer: not 0 }
                    ? $"Barotrauma Direct3D 11 device is ready (feature level {device.FeatureLevel})."
                    : "Barotrauma's Direct3D 11 device is unavailable.");
                debugConsole.NewMessage(OpenXrProbe.Run(loaderPath));
            });

        debugConsole.RegisterCommand(VrCommand, "Control OpenXR with b3dvr start|stop|recenter|status.",
            CommandFlags.DoNotRelayToServer, Command);
        console = debugConsole;
        lifecycle.Patch(AccessTools.DeclaredMethod(typeof(GameMain), "Update", [typeof(GameTime)]),
            postfix: new HarmonyMethod(typeof(VrPlugin), nameof(StopOutsideRound)));
        lifecycle.Patch(AccessTools.DeclaredMethod(typeof(GameMain), "Draw", [typeof(GameTime)]),
            transpiler: new HarmonyMethod(typeof(VrPlugin), nameof(UseOpenXrFramePacing)),
            postfix: new HarmonyMethod(typeof(VrPlugin), nameof(ShowDesktopMirror)) { priority = Priority.Last });
    }

    private static IEnumerable<CodeInstruction> UseOpenXrFramePacing(IEnumerable<CodeInstruction> instructions)
    {
        var frameLimit = AccessTools.PropertyGetter(typeof(Timing), nameof(Timing.FrameLimit));
        var getLimit = AccessTools.DeclaredMethod(typeof(VrPlugin), nameof(DrawFrameLimit));
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(frameLimit))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = getLimit;
            }
            yield return instruction;
        }
    }

    // xrWaitFrame paces VR. A software cap here would sleep before every headset frame.
    private static int DrawFrameLimit() => runningPlugin?.session is { FrameLoopActive: true } &&
        ReferenceEquals(Screen.Selected, GameMain.GameScreen) ? 0 : Timing.FrameLimit;

    private void Command(string[] args)
    {
        try
        {
            switch (args.FirstOrDefault()?.ToLowerInvariant())
            {
                case "start":
                    Start();
                    break;
                case "stop":
                    Stop();
                    console?.NewMessage("VR stopped.");
                    break;
                case "recenter" when controls is not null:
                    controls.Recenter();
                    break;
                case "status":
                    console?.NewMessage(session?.DescribeFramePacing() ?? "VR is stopped.");
                    break;
                default:
                    console?.NewMessage("Use b3dvr start, b3dvr stop, b3dvr recenter, or b3dvr status.");
                    break;
            }
        }
        catch (Exception error)
        {
            console?.AddWarning(error.GetBaseException().Message);
        }
    }

    private void Start()
    {
        if (session is not null) { return; }
        if (Character.Controlled is null) { throw new InvalidOperationException("Take control of a character before starting VR."); }
        var graphics = GameMain.Instance.GraphicsDevice;
        host = new VrHost();
        try
        {
            session = new OpenXrSession(loaderPath, graphics, settings.EyeScale.Value);
            hud = new VrHud(graphics);
            hud.InstallInput();
            controls = new VrControls(host, settings, hud);
            host.Connect(Frame, hud.Draw);
            runningPlugin = this;
            console?.NewMessage("OpenXR session created. Close the console and return to the round.");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void Frame(GraphicsDevice graphics, Matrix desktopView, DrawEye drawEye)
    {
        if (session is not { } current || controls is not { } input) { return; }
        try
        {
            if (!ReferenceEquals(current.Graphics, graphics))
            {
                throw new InvalidOperationException("The graphics device changed. Restart VR from the console.");
            }
            current.PumpEvents();
            if (current.Finished)
            {
                Stop();
                return;
            }
            if (!current.HasFocus) { input.Clear(); }
            mirrorFrame = current.DrawFrame((head, hands) => input.Update(desktopView, head, hands, current), drawEye);
        }
        catch (Exception error)
        {
            Stop();
            console?.AddWarning($"VR stopped. {error.GetBaseException().Message}");
        }
    }

    private void Stop()
    {
        if (ReferenceEquals(runningPlugin, this)) { runningPlugin = null; }
        host?.Connect(null, null);
        host = null;
        controls = null;
        var oldHud = hud;
        var oldSession = session;
        hud = null;
        session = null;
        mirrorFrame = null;
        mirrorBatch?.Dispose();
        mirrorBatch = null;
        try { oldHud?.Dispose(); }
        finally { oldSession?.Dispose(); }
    }

    public void Dispose()
    {
        Stop();
        Harmony.UnpatchID(lifecycle.Id);
        console?.DeregisterCommand(VrCommand);
        console?.DeregisterCommand(ProbeCommand);
        console = null;
    }

    private static void StopOutsideRound()
    {
        if (runningPlugin is { } plugin && !ReferenceEquals(Screen.Selected, GameMain.GameScreen)) { plugin.Stop(); }
    }

    private static void ShowDesktopMirror(GameMain __instance)
    {
        if (runningPlugin is not { } plugin) { return; }
        RenderTarget2D? frame = plugin.mirrorFrame;
        plugin.mirrorFrame = null;
        if (!plugin.settings.DesktopMirror.Value || frame is null || frame.IsDisposed ||
            ConsoleIsOpen?.Invoke() == true || GUI.InputBlockingMenuOpen ||
            !ReferenceEquals(Screen.Selected, GameMain.GameScreen)) { return; }

        GraphicsDevice graphics = __instance.GraphicsDevice;
        if (graphics.GetRenderTargets().Length != 0) { return; }
        Viewport viewport = graphics.Viewport;
        if (viewport.Width <= 0 || viewport.Height <= 0) { return; }
        float scale = MathF.Min(viewport.Width / (float)frame.Width, viewport.Height / (float)frame.Height);
        int width = Math.Max(1, (int)(frame.Width * scale)), height = Math.Max(1, (int)(frame.Height * scale));
        Rectangle destination = new((viewport.Width - width) / 2, (viewport.Height - height) / 2, width, height);
        try
        {
            SpriteBatch batch = plugin.mirrorBatch ??= new SpriteBatch(graphics);
            if (width != viewport.Width || height != viewport.Height) { graphics.Clear(Color.Black); }
            batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
            try { batch.Draw(frame, destination, Color.White); }
            finally { batch.End(); }
        }
        catch (Exception error)
        {
            plugin.settings.DesktopMirror.Value = false;
            plugin.console?.AddWarning($"Desktop mirror disabled. {error.GetBaseException().Message}");
        }
    }
}
