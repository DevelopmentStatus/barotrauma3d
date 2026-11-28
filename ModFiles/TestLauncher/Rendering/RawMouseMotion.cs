using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

internal sealed class RawMouseMotion
{
    private const uint MouseInput = 0;
    private const uint WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RemoveDevice = 1;
    private const ushort AbsoluteMovement = 1;
    private const int InsufficientBuffer = 122;
    private static readonly uint DeviceSize = (uint)Marshal.SizeOf<RawDevice>();
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawHeader>();
    private static readonly uint PacketSize = (uint)Marshal.SizeOf<RawPacket>();

    private readonly SubclassProc callback;
    private nint window;
    private bool ownsRegistration;
    private Vector2 pending;

    internal RawMouseMotion() => callback = HandleMessage;
    internal bool Active => window != 0;

    internal bool Start(nint target)
    {
        if (!OperatingSystem.IsWindows() || target == 0) { return false; }
        var registered = new RawDevice[4];
        uint count = (uint)registered.Length;
        uint result = GetRegisteredRawInputDevices(registered, ref count, DeviceSize);
        if (result == uint.MaxValue && Marshal.GetLastPInvokeError() == InsufficientBuffer)
        {
            registered = new RawDevice[count];
            result = GetRegisteredRawInputDevices(registered, ref count, DeviceSize);
        }
        if (result == uint.MaxValue)
        {
            TestLog.Write($"Querying raw input registrations failed with Win32 error {Marshal.GetLastPInvokeError()}.");
            return false;
        }

        int mouse = Array.FindIndex(registered, 0, (int)result, device => device.UsagePage == 1 && device.Usage == 2);
        if (mouse >= 0 && registered[mouse].Window != target)
        {
            TestLog.Write("Raw mouse input is already registered to another window in this process.");
            return false;
        }
        if (!SetWindowSubclass(target, callback, 1, 0))
        {
            TestLog.Write($"Could not attach raw mouse handler. Game window thread: {GetWindowThreadProcessId(target, 0)}. Calling thread: {GetCurrentThreadId()}.");
            return false;
        }
        if (mouse < 0 && !RegisterRawInputDevices(new RawDevice(1, 2, 0, target), 1, DeviceSize))
        {
            TestLog.Write($"Registering raw mouse input failed with Win32 error {Marshal.GetLastPInvokeError()}.");
            RemoveWindowSubclass(target, callback, 1);
            return false;
        }
        ownsRegistration = mouse < 0;
        window = target;
        return true;
    }

    internal Vector2 Consume()
    {
        Vector2 movement = pending;
        pending = Vector2.Zero;
        return movement;
    }

    internal void Stop()
    {
        if (!Active) { return; }
        nint target = window;
        window = 0;
        pending = Vector2.Zero;
        if (ownsRegistration)
        {
            RegisterRawInputDevices(new RawDevice(1, 2, RemoveDevice, 0), 1, DeviceSize);
            ownsRegistration = false;
        }
        RemoveWindowSubclass(target, callback, 1);
    }

    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmInput && wParam == 0 && hwnd == window)
        {
            uint size = PacketSize;
            if (GetRawInputData(lParam, RidInput, out RawPacket packet, ref size, HeaderSize) == PacketSize &&
                packet.Header.Type == MouseInput && (packet.Mouse.Flags & AbsoluteMovement) == 0)
            {
                pending += new Vector2(packet.Mouse.X, packet.Mouse.Y);
            }
        }
        // Pass the message down so Windows can clean up WM_INPUT and the game keeps its own input.
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawDevice(ushort UsagePage, ushort Usage, uint Flags, nint Window);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader
    {
        public uint Type, Size;
        public nint Device;
        public nuint WParam;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(12)] public int X;
        [FieldOffset(16)] public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawPacket
    {
        public RawHeader Header;
        public RawMouse Mouse;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool RegisterRawInputDevices(in RawDevice device, uint count, uint size);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetRegisteredRawInputDevices([Out] RawDevice[] devices, ref uint count, uint size);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetRawInputData(nint input, uint command, out RawPacket packet, ref uint size, uint headerSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, nint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
