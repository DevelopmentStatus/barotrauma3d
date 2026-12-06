using System.Runtime.InteropServices;

namespace Barotrauma3D.VR;

// Minimal Windows x64 ABI for the startup probe. See openxr.h in the Khronos OpenXR SDK.
internal static unsafe class OpenXrProbe
{
    private const int InstanceCreateInfoType = 3;
    private const int SystemGetInfoType = 4;
    private const int HeadMountedDisplay = 1;
    private const int ExtensionNotPresent = -9;
    private const int FormFactorUnavailable = -35;
    private const int RuntimeUnavailable = -51;
    private const ulong Version1_0 = 1UL << 48;

    internal static string Run(string loaderPath)
    {
        if (!File.Exists(loaderPath))
        {
            return "OpenXR loader is missing. Build the package with -OpenXrLoaderPath pointing to your Windows x64 openxr_loader.dll.";
        }

        if (!NativeLibrary.TryLoad(loaderPath, out nint loader))
        {
            return "The packaged OpenXR loader could not be loaded. Check that it is a Windows x64 build and has its native dependencies.";
        }

        try
        {
            if (!NativeLibrary.TryGetExport(loader, "xrCreateInstance", out nint createAddress) ||
                !NativeLibrary.TryGetExport(loader, "xrGetSystem", out nint getSystemAddress) ||
                !NativeLibrary.TryGetExport(loader, "xrDestroyInstance", out nint destroyAddress))
            {
                return "The packaged OpenXR loader is missing required OpenXR exports.";
            }

            var create = (delegate* unmanaged<InstanceCreateInfo*, nint*, int>)createAddress;
            var getSystem = (delegate* unmanaged<nint, SystemGetInfo*, ulong*, int>)getSystemAddress;
            var destroy = (delegate* unmanaged<nint, int>)destroyAddress;
            ReadOnlySpan<byte> extensionName = "XR_KHR_D3D11_enable\0"u8;

            InstanceCreateInfo info = new()
            {
                Type = InstanceCreateInfoType,
                Application = new() { ApplicationVersion = 1, ApiVersion = Version1_0 },
                ExtensionCount = 1
            };
            "Barotrauma 3D VR"u8.CopyTo(new Span<byte>(info.Application.ApplicationName, 128));

            nint instance = 0;
            int result;
            fixed (byte* extension = extensionName)
            {
                byte* extensionPointer = extension;
                info.ExtensionNames = &extensionPointer;
                result = create(&info, &instance);
            }

            if (result < 0)
            {
                return result switch
                {
                    ExtensionNotPresent => "The active OpenXR runtime does not offer XR_KHR_D3D11_enable.",
                    RuntimeUnavailable => "OpenXR found no active runtime. Set Meta Horizon Link as active in its Windows app.",
                    _ => $"OpenXR xrCreateInstance returned {result}."
                };
            }

            string status;
            int destroyResult;
            try
            {
                SystemGetInfo systemInfo = new() { Type = SystemGetInfoType, FormFactor = HeadMountedDisplay };
                ulong systemId = 0;
                result = getSystem(instance, &systemInfo, &systemId);
                status = result switch
                {
                    >= 0 => "OpenXR found a headset and accepted XR_KHR_D3D11_enable.",
                    FormFactorUnavailable => "OpenXR is active, but it did not find a headset. Connect and start Link on the Quest, then retry.",
                    _ => $"OpenXR xrGetSystem returned {result}."
                };
            }
            finally
            {
                destroyResult = destroy(instance);
            }

            return destroyResult < 0 ? $"{status} xrDestroyInstance returned {destroyResult}." : status;
        }
        finally
        {
            NativeLibrary.Free(loader);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public fixed byte ApplicationName[128];
        public uint ApplicationVersion;
        public fixed byte EngineName[128];
        public uint EngineVersion;
        public ulong ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int Type;
        public nint Next;
        public ulong CreateFlags;
        public ApplicationInfo Application;
        public uint ApiLayerCount;
        public nint ApiLayerNames;
        public uint ExtensionCount;
        public byte** ExtensionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemGetInfo
    {
        public int Type;
        public nint Next;
        public int FormFactor;
    }
}
