using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>:3d memory</c>: where the process's memory is. The .NET heap by generation, everything else (native: the
/// graphics driver, texture and buffer copies, the runtime) as the remainder, and the graphics resources the device
/// still tracks, summed by kind with their estimated size, the largest textures listed with their names.
/// Sizes of graphics resources are estimates from their dimensions and formats (the driver may keep more).
/// </summary>
internal static class MemoryReport
{
    private const double MB = 1024 * 1024;

    internal static string Describe(GraphicsDevice graphics, string? caches, bool collect = false)
    {
        var lines = new List<string>();
        if (collect)
        {
            // Full blocking collection with the large-object heap compacted: what is left is live.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            lines.Add("(After a forced full, compacting collection.)");
        }
        using Process process = Process.GetCurrentProcess();
        GCMemoryInfo gc = GC.GetGCMemoryInfo();
        long committed = gc.TotalCommittedBytes;
        lines.Add(FormattableString.Invariant(
            $"Process: private {process.PrivateMemorySize64 / MB:F0} MB, working set {process.WorkingSet64 / MB:F0} MB, peak working set {process.PeakWorkingSet64 / MB:F0} MB, up {(DateTime.Now - process.StartTime).TotalMinutes:F0} min."));
        string[] names = ["gen0", "gen1", "gen2", "large objects", "pinned"];
        string generations = string.Join(", ", gc.GenerationInfo.ToArray().Select((info, i) =>
            FormattableString.Invariant($"{(i < names.Length ? names[i] : $"#{i}")} {info.SizeAfterBytes / MB:F0}")));
        lines.Add(FormattableString.Invariant(
            $".NET heap: {gc.HeapSizeBytes / MB:F0} MB in use ({generations} MB after the last GC), {gc.FragmentedBytes / MB:F0} MB fragmented, {committed / MB:F0} MB committed. Collections gen0/1/2: {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}; allocated in total {GC.GetTotalAllocatedBytes() / MB / 1024:F1} GB."));
        lines.Add(FormattableString.Invariant(
            $"Native (private minus the committed .NET heap): about {(process.PrivateMemorySize64 - committed) / MB:F0} MB — graphics driver, texture and buffer copies, audio, the runtime."));

        if (Resources(graphics) is { } resources)
        {
            var kinds = new Dictionary<string, (int Count, long Bytes)>();
            var textures = new List<(string Name, int Width, int Height, long Bytes)>();
            foreach (GraphicsResource resource in resources)
            {
                if (resource.IsDisposed) { continue; }
                long bytes = SizeOf(resource);
                string kind = resource switch
                {
                    RenderTarget2D => "render targets",
                    Texture2D => "textures",
                    Texture => "other textures",
                    VertexBuffer => "vertex buffers",
                    IndexBuffer => "index buffers",
                    _ => "other",
                };
                kinds[kind] = kinds.TryGetValue(kind, out var sum) ? (sum.Count + 1, sum.Bytes + bytes) : (1, bytes);
                if (resource is Texture2D texture and not RenderTarget2D)
                {
                    textures.Add((string.IsNullOrEmpty(texture.Name) ? "(unnamed)" : texture.Name, texture.Width, texture.Height, bytes));
                }
            }
            lines.Add("Graphics resources the device tracks (estimated): " + string.Join(", ", kinds.OrderByDescending(k => k.Value.Bytes)
                .Select(k => FormattableString.Invariant($"{k.Key} {k.Value.Count} ({k.Value.Bytes / MB:F0} MB)"))) + ".");
            // Unnamed textures are the mod's own (model textures, extruded sprites, lightmaps); vanilla loads by path.
            var unnamed = textures.Where(t => t.Name == "(unnamed)").ToList();
            lines.Add(FormattableString.Invariant(
                $"Textures without a name (mostly the mod's: model, extruded and generated textures): {unnamed.Count} ({unnamed.Sum(t => t.Bytes) / MB:F0} MB); named (vanilla content): {textures.Count - unnamed.Count} ({textures.Where(t => t.Name != "(unnamed)").Sum(t => t.Bytes) / MB:F0} MB)."));
            lines.Add("Largest textures: " + string.Join("; ", textures.OrderByDescending(t => t.Bytes).Take(12)
                .Select(t => FormattableString.Invariant($"{t.Name} {t.Width}x{t.Height} {t.Bytes / MB:F1} MB"))) + ".");
            var sizes = textures.GroupBy(t => (t.Width, t.Height)).OrderByDescending(g => g.Sum(t => t.Bytes)).Take(6);
            lines.Add("Most memory by texture size: " + string.Join("; ", sizes.Select(g =>
                FormattableString.Invariant($"{g.Key.Width}x{g.Key.Height} x{g.Count()} = {g.Sum(t => t.Bytes) / MB:F0} MB"))) + ".");
            var formats = resources.OfType<Texture2D>().Where(t => t is not RenderTarget2D && !t.IsDisposed)
                .GroupBy(t => (t.Format, Mipped: t.LevelCount > 1)).OrderByDescending(g => g.Sum(SizeOf));
            lines.Add("Textures by format: " + string.Join("; ", formats.Select(g =>
                FormattableString.Invariant($"{g.Key.Format}{(g.Key.Mipped ? " mipmapped" : "")} x{g.Count()} = {g.Sum(SizeOf) / MB:F0} MB"))) + ".");
        }
        else { lines.Add("Graphics resources: the device's resource list was not found."); }
        if (caches is not null) { lines.Add(caches); }
        lines.Add(TextureCompression.Describe());
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The device's list of live resources (MonoGame keeps weak references to every resource it creates).</summary>
    private static IEnumerable<GraphicsResource>? Resources(GraphicsDevice graphics)
    {
        foreach (FieldInfo field in typeof(GraphicsDevice).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (field.GetValue(graphics) is not IEnumerable list || list is string) { continue; }
            Type? element = field.FieldType.IsGenericType ? field.FieldType.GetGenericArguments().FirstOrDefault() : null;
            if (element is null || !typeof(WeakReference).IsAssignableFrom(element)) { continue; }
            var found = new List<GraphicsResource>();
            lock (list)
            {
                foreach (object? entry in list)
                {
                    if (entry is WeakReference { Target: GraphicsResource resource }) { found.Add(resource); }
                }
            }
            return found;
        }
        return null;
    }

    private static long SizeOf(GraphicsResource resource)
    {
        switch (resource)
        {
            case Texture2D texture:
            {
                long total = 0;
                int w = texture.Width, h = texture.Height;
                for (int level = 0; level < Math.Max(1, texture.LevelCount); level++)
                {
                    total += LevelBytes(texture.Format, w, h);
                    w = Math.Max(1, w / 2);
                    h = Math.Max(1, h / 2);
                }
                return total;
            }
            case VertexBuffer vertices: return (long)vertices.VertexCount * vertices.VertexDeclaration.VertexStride;
            case IndexBuffer indices: return (long)indices.IndexCount * (indices.IndexElementSize == IndexElementSize.SixteenBits ? 2 : 4);
            default: return 0;
        }
    }

    private static long LevelBytes(SurfaceFormat format, int width, int height) => format switch
    {
        SurfaceFormat.Dxt1 or SurfaceFormat.Dxt1a or SurfaceFormat.Dxt1SRgb => (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 8,
        SurfaceFormat.Dxt3 or SurfaceFormat.Dxt5 or SurfaceFormat.Dxt3SRgb or SurfaceFormat.Dxt5SRgb => (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 16,
        SurfaceFormat.Alpha8 => (long)width * height,
        SurfaceFormat.Bgr565 or SurfaceFormat.Bgra5551 or SurfaceFormat.Bgra4444 or SurfaceFormat.HalfSingle => (long)width * height * 2,
        SurfaceFormat.Vector4 => (long)width * height * 16,
        SurfaceFormat.HalfVector4 or SurfaceFormat.Vector2 => (long)width * height * 8,
        _ => (long)width * height * 4,
    };
}
