using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;

#pragma warning disable CS0649 // Runtime-filled fields and zero-initialized OpenXR header members.

namespace Barotrauma3D.VR;

// Windows x64 layouts from the Khronos OpenXR core and D3D11 headers.
internal static unsafe class Xr
{
    internal const int Stereo = 2, Local = 2, Opaque = 1;
    internal const int Ready = 2, Focused = 5, Stopping = 6, LossPending = 7, Exiting = 8;
    internal const int EventUnavailable = 4;
    internal const ulong ValidPose = 3;

    internal struct Application
    {
        public fixed byte Name[128];
        public uint Version;
        public fixed byte Engine[128];
        public uint EngineVersion;
        public ulong ApiVersion;
    }

    internal struct InstanceInfo
    {
        public int Type;
        public nint Next;
        public ulong Flags;
        public Application Application;
        public uint LayerCount;
        public nint Layers;
        public uint ExtensionCount;
        public byte** Extensions;
    }

    internal struct SystemInfo { public int Type; public nint Next; public int FormFactor; }
    internal struct Header { public int Type; public nint Next; }
    internal struct GraphicsRequirements { public int Type; public nint Next; public long AdapterLuid; public int FeatureLevel; }
    internal struct GraphicsBinding { public int Type; public nint Next; public nint Device; }
    internal struct SessionInfo { public int Type; public nint Next; public ulong Flags; public ulong SystemId; }
    internal struct SessionBegin { public int Type; public nint Next; public int ViewConfiguration; }

    internal struct EventBuffer { public int Type; public nint Next; public fixed byte Data[4000]; }
    internal struct SessionEvent { public int Type; public nint Next; public nint Session; public int State; public long Time; }

    internal struct Pose
    {
        public Quaternion Orientation;
        public Vector3 Position;

        internal static Pose Identity => new() { Orientation = Quaternion.Identity };
        internal readonly Matrix Transform()
        {
            Matrix matrix = Matrix.CreateFromQuaternion(Orientation);
            matrix.Translation = Position;
            return matrix;
        }
    }

    internal struct ReferenceSpace { public int Type; public nint Next; public int SpaceType; public Pose Pose; }
    internal struct ViewConfiguration
    {
        public int Type;
        public nint Next;
        public uint Width, MaxWidth, Height, MaxHeight, Samples, MaxSamples;
    }

    internal struct SwapchainInfo
    {
        public int Type;
        public nint Next;
        public ulong Flags, Usage;
        public long Format;
        public uint Samples, Width, Height, Faces, ArraySize, Mips;
    }

    internal struct SwapchainImage { public int Type; public nint Next; public nint Texture; }
    internal struct ImageWait { public int Type; public nint Next; public long Timeout; }
    internal struct FrameState { public int Type; public nint Next; public long DisplayTime, Period; public uint ShouldRender; }
    internal struct FrameEnd
    {
        public int Type;
        public nint Next;
        public long DisplayTime;
        public int BlendMode;
        public uint LayerCount;
        public nint* Layers;
    }

    internal struct ViewLocate { public int Type; public nint Next; public int Configuration; public long DisplayTime; public nint Space; }
    internal struct ViewState { public int Type; public nint Next; public ulong Flags; }
    internal struct Fov
    {
        public float Left, Right, Up, Down;

        internal readonly Matrix Projection(float near, float far) => Matrix.CreatePerspectiveOffCenter(
            near * MathF.Tan(Left), near * MathF.Tan(Right), near * MathF.Tan(Down), near * MathF.Tan(Up), near, far);
    }

    internal struct View { public int Type; public nint Next; public Pose Pose; public Fov Fov; }
    internal struct SubImage { public nint Swapchain; public int X, Y, Width, Height; public uint ArrayIndex; }
    internal struct ProjectionView { public int Type; public nint Next; public Pose Pose; public Fov Fov; public SubImage Image; }
    internal struct ProjectionLayer { public int Type; public nint Next; public ulong Flags; public nint Space; public uint Count; public ProjectionView* Views; }

    internal struct ActionSetInfo
    {
        public int Type;
        public nint Next;
        public fixed byte Name[64];
        public fixed byte Label[128];
        public uint Priority;
    }

    internal struct ActionInfo
    {
        public int Type;
        public nint Next;
        public fixed byte Name[64];
        public int ActionType;
        public uint PathCount;
        public ulong* Paths;
        public fixed byte Label[128];
    }

    internal struct Binding { public nint Action; public ulong Path; }
    internal struct SuggestedBindings { public int Type; public nint Next; public ulong Profile; public uint Count; public Binding* Bindings; }
    internal struct Attach { public int Type; public nint Next; public uint Count; public nint* Sets; }
    internal struct ActiveSet { public nint Set; public ulong Path; }
    internal struct Sync { public int Type; public nint Next; public uint Count; public ActiveSet* Sets; }
    internal struct ActionSpace { public int Type; public nint Next; public nint Action; public ulong Path; public Pose Pose; }
    internal struct Location { public int Type; public nint Next; public ulong Flags; public Pose Pose; }
    internal struct ActionGet { public int Type; public nint Next; public nint Action; public ulong Path; }
    internal struct AxisState { public int Type; public nint Next; public Vector2 Value; public uint Changed; public long Time; public uint Active; }
    internal struct FloatState { public int Type; public nint Next; public float Value; public uint Changed; public long Time; public uint Active; }
    internal struct ButtonState { public int Type; public nint Next; public uint Value, Changed; public long Time; public uint Active; }
    internal struct HapticAction { public int Type; public nint Next; public nint Action; public ulong Path; }
    internal struct Vibration { public int Type; public nint Next; public long Duration; public float Frequency, Amplitude; }

    internal static void Check(int result, string operation)
    {
        if (result < 0) { throw new InvalidOperationException($"OpenXR {operation} returned {result}."); }
    }

    internal static nint Extension(nint loader, nint instance, ReadOnlySpan<byte> name)
    {
        var get = (delegate* unmanaged<nint, byte*, nint*, int>)NativeLibrary.GetExport(loader, "xrGetInstanceProcAddr");
        nint address = 0;
        fixed (byte* symbol = name) { Check(get(instance, symbol, &address), "xrGetInstanceProcAddr"); }
        return address != 0 ? address : throw new InvalidOperationException("OpenXR returned a null extension function.");
    }
}
