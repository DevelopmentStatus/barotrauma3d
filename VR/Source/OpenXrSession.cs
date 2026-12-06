using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpDX.Direct3D11;
using Dxgi = SharpDX.DXGI;
using NativeTexture = SharpDX.Direct3D11.Texture2D;
using DrawEye = System.Action<Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Matrix, Microsoft.Xna.Framework.Graphics.RenderTarget2D>;

namespace Barotrauma3D.VR;

internal sealed unsafe partial class OpenXrSession : IDisposable
{
    private static readonly MethodInfo TextureResource = typeof(Texture).GetMethod("GetTexture", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMethodException(typeof(Texture).FullName, "GetTexture");

    private readonly Dictionary<string, nint> functions = new(StringComparer.Ordinal);
    private readonly Eye?[] eyes = new Eye?[2];
    private readonly GraphicsDevice graphics;
    private readonly Device device;
    private nint loader, instance, session, local;
    private int sessionState;
    private bool running;
    private long pacingSampleStart;
    private int pacingSampleFrames;
    private double? submittedFramesPerSecond;
    private long predictedFramePeriod;

    internal bool Finished { get; private set; }
    internal bool HasFocus => sessionState == Xr.Focused && !Finished;
    internal bool FrameLoopActive => running && !Finished;
    internal GraphicsDevice Graphics => graphics;

    internal string DescribeFramePacing()
    {
        if (predictedFramePeriod <= 0 || eyes[1] is not { } eye) { return "OpenXR is waiting for headset frames."; }
        double runtimeHz = 1e9 / predictedFramePeriod;
        string rate = submittedFramesPerSecond is { } fps
            ? FormattableString.Invariant($"{fps:F1} submitted FPS")
            : "collecting submitted FPS";
        return FormattableString.Invariant($"OpenXR reported cadence {runtimeHz:F1} Hz, {rate}, {eye.Target.Width}x{eye.Target.Height} per eye. Desktop present interval {graphics.PresentationParameters.PresentationInterval}.");
    }

    internal OpenXrSession(string loaderPath, GraphicsDevice graphics, float eyeScale)
    {
        this.graphics = graphics;
        device = graphics.Handle as Device ?? throw new InvalidOperationException("Barotrauma's D3D11 device is unavailable.");
        if (!File.Exists(loaderPath)) { throw new FileNotFoundException("The VR package needs a Windows x64 openxr_loader.dll.", loaderPath); }

        loader = NativeLibrary.Load(loaderPath);
        try
        {
            CreateInstance();
            Xr.SystemInfo systemInfo = new() { Type = 4, FormFactor = 1 };
            ulong system = 0;
            Xr.Check(((delegate* unmanaged<nint, Xr.SystemInfo*, ulong*, int>)Function("xrGetSystem"))(instance, &systemInfo, &system), "xrGetSystem");
            CreateSession(system);
            CreateEyes(system, Math.Clamp(eyeScale, 0.65f, 1f));
            Xr.ReferenceSpace spaceInfo = new() { Type = 37, SpaceType = Xr.Local, Pose = Xr.Pose.Identity };
            nint space = 0;
            Xr.Check(((delegate* unmanaged<nint, Xr.ReferenceSpace*, nint*, int>)Function("xrCreateReferenceSpace"))(session, &spaceInfo, &space), "xrCreateReferenceSpace");
            local = space;
            CreateActions();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private nint Function(string name)
    {
        if (functions.TryGetValue(name, out nint address)) { return address; }
        return functions[name] = NativeLibrary.GetExport(loader, name);
    }

    private void CreateInstance()
    {
        Xr.InstanceInfo info = new() { Type = 3, ExtensionCount = 1, Application = new() { Version = 1, ApiVersion = 1UL << 48 } };
        "Barotrauma 3D VR"u8.CopyTo(new Span<byte>(info.Application.Name, 128));
        nint created = 0;
        fixed (byte* name = "XR_KHR_D3D11_enable\0"u8)
        {
            byte* extension = name;
            info.Extensions = &extension;
            Xr.Check(((delegate* unmanaged<Xr.InstanceInfo*, nint*, int>)Function("xrCreateInstance"))(&info, &created), "xrCreateInstance");
        }
        instance = created;
    }

    private void CreateSession(ulong system)
    {
        var requirements = (delegate* unmanaged<nint, ulong, Xr.GraphicsRequirements*, int>)
            Xr.Extension(loader, instance, "xrGetD3D11GraphicsRequirementsKHR\0"u8);
        Xr.GraphicsRequirements required = new() { Type = 1000027002 };
        Xr.Check(requirements(instance, system, &required), "xrGetD3D11GraphicsRequirementsKHR");
        using var dxgiDevice = device.QueryInterface<Dxgi.Device>();
        using var adapter = dxgiDevice.Adapter;
        if (adapter.Description.Luid != required.AdapterLuid || (int)device.FeatureLevel < required.FeatureLevel)
        {
            throw new InvalidOperationException("Barotrauma is using a graphics adapter or feature level incompatible with the active OpenXR runtime.");
        }

        Xr.GraphicsBinding binding = new() { Type = 1000027000, Device = device.NativePointer };
        Xr.SessionInfo info = new() { Type = 8, Next = (nint)(&binding), SystemId = system };
        nint created = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.SessionInfo*, nint*, int>)Function("xrCreateSession"))(instance, &info, &created), "xrCreateSession");
        session = created;
    }

    private void CreateEyes(ulong system, float eyeScale)
    {
        var enumerateFormats = (delegate* unmanaged<nint, uint, uint*, long*, int>)Function("xrEnumerateSwapchainFormats");
        uint count = 0;
        Xr.Check(enumerateFormats(session, 0, &count, null), "xrEnumerateSwapchainFormats");
        var formats = new long[count];
        fixed (long* values = formats) { Xr.Check(enumerateFormats(session, count, &count, values), "xrEnumerateSwapchainFormats"); }
        long format = Array.Find(formats, value => value == (long)Dxgi.Format.R8G8B8A8_UNorm);
        if (format == 0) { format = Array.Find(formats, value => value == (long)Dxgi.Format.R8G8B8A8_UNorm_SRgb); }
        if (format == 0) { throw new InvalidOperationException("The active OpenXR runtime offers no RGBA8 swapchain format."); }

        Xr.ViewConfiguration* configuration = stackalloc Xr.ViewConfiguration[2];
        for (int index = 0; index < 2; index++) { configuration[index] = new() { Type = 41 }; }
        var enumerateViews = (delegate* unmanaged<nint, ulong, int, uint, uint*, Xr.ViewConfiguration*, int>)Function("xrEnumerateViewConfigurationViews");
        Xr.Check(enumerateViews(instance, system, Xr.Stereo, 2, &count, configuration), "xrEnumerateViewConfigurationViews");
        if (count != 2) { throw new InvalidOperationException("The active OpenXR runtime did not provide two stereo views."); }
        for (int index = 0; index < 2; index++)
        {
            Xr.ViewConfiguration view = configuration[index];
            view.Width = (uint)Math.Max(1, (int)(view.Width * eyeScale));
            view.Height = (uint)Math.Max(1, (int)(view.Height * eyeScale));
            eyes[index] = CreateEye(view, format);
        }
    }

    private Eye CreateEye(Xr.ViewConfiguration view, long format)
    {
        const ulong ColorAttachment = 1, TransferDestination = 16;
        Xr.SwapchainInfo info = new()
        {
            Type = 9, Usage = ColorAttachment | TransferDestination, Format = format,
            Width = view.Width, Height = view.Height, Samples = 1, Faces = 1, ArraySize = 1, Mips = 1
        };
        nint handle = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.SwapchainInfo*, nint*, int>)Function("xrCreateSwapchain"))(session, &info, &handle), "xrCreateSwapchain");
        var textures = new List<NativeTexture>();
        RenderTarget2D? target = null;
        try
        {
            var enumerate = (delegate* unmanaged<nint, uint, uint*, Xr.SwapchainImage*, int>)Function("xrEnumerateSwapchainImages");
            uint count = 0;
            Xr.Check(enumerate(handle, 0, &count, null), "xrEnumerateSwapchainImages");
            var images = new Xr.SwapchainImage[count];
            for (int index = 0; index < images.Length; index++) { images[index].Type = 1000027001; }
            fixed (Xr.SwapchainImage* data = images) { Xr.Check(enumerate(handle, count, &count, data), "xrEnumerateSwapchainImages"); }
            for (int index = 0; index < count; index++)
            {
                nint pointer = images[index].Texture;
                Marshal.AddRef(pointer);
                textures.Add(new NativeTexture(pointer));
            }
            target = new RenderTarget2D(graphics, (int)view.Width, (int)view.Height, false, SurfaceFormat.Color, DepthFormat.Depth24);
            if (TextureResource.Invoke(target, null) is not Resource source)
            {
                throw new InvalidOperationException("Could not resolve the D3D11 eye render target.");
            }
            return new Eye(handle, target, source, textures.ToArray());
        }
        catch
        {
            target?.Dispose();
            foreach (NativeTexture texture in textures) { texture.Dispose(); }
            Destroy("xrDestroySwapchain", handle);
            throw;
        }
    }

    internal void PumpEvents()
    {
        var poll = (delegate* unmanaged<nint, Xr.EventBuffer*, int>)Function("xrPollEvent");
        while (true)
        {
            Xr.EventBuffer data = new() { Type = 16 };
            int result = poll(instance, &data);
            if (result == Xr.EventUnavailable) { return; }
            Xr.Check(result, "xrPollEvent");
            if (data.Type == 17) { Finished = true; return; }
            if (data.Type != 18) { continue; }
            Xr.SessionEvent change = *(Xr.SessionEvent*)(&data);
            if (change.Session != session) { continue; }
            sessionState = change.State;
            switch (sessionState)
            {
                case Xr.Ready when !running:
                    Xr.SessionBegin begin = new() { Type = 10, ViewConfiguration = Xr.Stereo };
                    Xr.Check(((delegate* unmanaged<nint, Xr.SessionBegin*, int>)Function("xrBeginSession"))(session, &begin), "xrBeginSession");
                    running = true;
                    break;
                case Xr.Stopping when running:
                    Xr.Check(((delegate* unmanaged<nint, int>)Function("xrEndSession"))(session), "xrEndSession");
                    running = false;
                    break;
                case Xr.Exiting or Xr.LossPending:
                    Finished = true;
                    return;
            }
        }
    }

    internal RenderTarget2D? DrawFrame(Func<Matrix, TrackingInput, Matrix> update, DrawEye drawEye)
    {
        if (!FrameLoopActive) { return null; }
        Xr.Header wait = new() { Type = 33 };
        Xr.FrameState frame = new() { Type = 44 };
        Xr.Check(((delegate* unmanaged<nint, Xr.Header*, Xr.FrameState*, int>)Function("xrWaitFrame"))(session, &wait, &frame), "xrWaitFrame");
        predictedFramePeriod = frame.Period;
        if (pacingSampleStart == 0) { pacingSampleStart = Stopwatch.GetTimestamp(); }
        Xr.Header begin = new() { Type = 46 };
        Xr.Check(((delegate* unmanaged<nint, Xr.Header*, int>)Function("xrBeginFrame"))(session, &begin), "xrBeginFrame");

        Xr.View* views = stackalloc Xr.View[2];
        Xr.ProjectionView* submissions = stackalloc Xr.ProjectionView[2];
        Xr.ProjectionLayer layer = new() { Type = 35, Space = local, Count = 2, Views = submissions };
        nint layerPointer = (nint)(&layer);
        Xr.FrameEnd end = new() { Type = 12, DisplayTime = frame.DisplayTime, BlendMode = Xr.Opaque };
        try
        {
            if (frame.ShouldRender == 0 || !LocateViews(frame.DisplayTime, views)) { return null; }
            Matrix head = views[0].Pose.Transform();
            head.Translation = (views[0].Pose.Position + views[1].Pose.Position) * 0.5f;
            Matrix trackingToScene = update(head, HasFocus ? ReadActions(frame.DisplayTime) : default);
            for (int index = 0; index < 2; index++)
            {
                Eye eye = eyes[index]!;
                Xr.View view = views[index];
                DrawView(eye, Matrix.Invert(view.Pose.Transform() * trackingToScene), view.Fov.Projection(0.035f, 120f), drawEye);
                submissions[index] = new()
                {
                    Type = 48, Pose = view.Pose, Fov = view.Fov,
                    Image = new() { Swapchain = eye.Handle, Width = eye.Target.Width, Height = eye.Target.Height }
                };
            }
            end.LayerCount = 1;
            end.Layers = &layerPointer;
        }
        finally
        {
            Xr.Check(((delegate* unmanaged<nint, Xr.FrameEnd*, int>)Function("xrEndFrame"))(session, &end), "xrEndFrame");
            if (end.LayerCount != 0) { pacingSampleFrames++; }
            long now = Stopwatch.GetTimestamp();
            double seconds = Stopwatch.GetElapsedTime(pacingSampleStart, now).TotalSeconds;
            if (seconds >= 1d)
            {
                submittedFramesPerSecond = pacingSampleFrames / seconds;
                pacingSampleStart = now;
                pacingSampleFrames = 0;
            }
        }
        return eyes[1]!.Target;
    }

    private bool LocateViews(long time, Xr.View* views)
    {
        views[0] = new() { Type = 7 };
        views[1] = new() { Type = 7 };
        Xr.ViewLocate info = new() { Type = 6, Configuration = Xr.Stereo, DisplayTime = time, Space = local };
        Xr.ViewState state = new() { Type = 11 };
        uint count = 0;
        var locate = (delegate* unmanaged<nint, Xr.ViewLocate*, Xr.ViewState*, uint, uint*, Xr.View*, int>)Function("xrLocateViews");
        Xr.Check(locate(session, &info, &state, 2, &count, views), "xrLocateViews");
        return count == 2 && (state.Flags & Xr.ValidPose) == Xr.ValidPose;
    }

    private void DrawView(Eye eye, Matrix view, Matrix projection, DrawEye draw)
    {
        Xr.Header acquire = new() { Type = 55 };
        uint image = 0;
        Xr.Check(((delegate* unmanaged<nint, Xr.Header*, uint*, int>)Function("xrAcquireSwapchainImage"))(eye.Handle, &acquire, &image), "xrAcquireSwapchainImage");
        Xr.ImageWait wait = new() { Type = 56, Timeout = long.MaxValue };
        Xr.Check(((delegate* unmanaged<nint, Xr.ImageWait*, int>)Function("xrWaitSwapchainImage"))(eye.Handle, &wait), "xrWaitSwapchainImage");
        try
        {
            draw(view, projection, eye.Target);
            device.ImmediateContext.CopyResource(eye.Source, eye.Images[image]);
        }
        finally
        {
            Xr.Header release = new() { Type = 57 };
            Xr.Check(((delegate* unmanaged<nint, Xr.Header*, int>)Function("xrReleaseSwapchainImage"))(eye.Handle, &release), "xrReleaseSwapchainImage");
        }
    }

    private void Destroy(string function, nint handle)
    {
        if (handle != 0) { _ = ((delegate* unmanaged<nint, int>)Function(function))(handle); }
    }

    public void Dispose()
    {
        if (loader == 0) { return; }
        foreach (Eye? eye in eyes)
        {
            if (eye is null) { continue; }
            eye.Target.Dispose();
            foreach (NativeTexture image in eye.Images) { image.Dispose(); }
            Destroy("xrDestroySwapchain", eye.Handle);
        }
        DestroyActionSpaces();
        Destroy("xrDestroySpace", local);
        Destroy("xrDestroySession", session);
        Destroy("xrDestroyActionSet", actionSet);
        Destroy("xrDestroyInstance", instance);
        NativeLibrary.Free(loader);
        loader = 0;
        Finished = true;
    }

    private sealed record Eye(nint Handle, RenderTarget2D Target, Resource Source, NativeTexture[] Images);
}
