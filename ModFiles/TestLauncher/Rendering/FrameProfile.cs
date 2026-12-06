using System.Collections;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;

namespace Barotrauma3D.Rendering;

/// <summary>
/// <c>:3d profile</c>: CPU time per frame stage, averaged since the last reset, with the entity counts it ran at.
/// The game's own Update and Draw (and the stock 2D map pass inside Draw) are timed through Harmony; the 3D frame's
/// stages are timed with <see cref="Time"/> scopes. Cheap enough to stay on: two timestamps and a dictionary add per
/// scope, a few dozen scopes per frame.
/// </summary>
internal static class FrameProfile
{
    private sealed class Stage
    {
        internal double Total, Max;
        internal long Calls, Bytes;
    }

    private static readonly Dictionary<string, Stage> stages = new(StringComparer.Ordinal);
    private static readonly List<string> order = [];
    private static long draws, updates, since = Stopwatch.GetTimestamp(), sinceBytes = GC.GetTotalAllocatedBytes();
    private static int[] sinceGc = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
    private static FieldInfo? characterList, itemList;

    internal readonly struct Scope(string name) : IDisposable
    {
        private readonly long start = Stopwatch.GetTimestamp(), allocated = GC.GetAllocatedBytesForCurrentThread();
        public void Dispose() =>
            Add(name, Stopwatch.GetElapsedTime(start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    /// <summary>Times the enclosing block under <paramref name="name"/> (<c>using var _ = FrameProfile.Time("...")</c>).</summary>
    internal static Scope Time(string name) => new(name);

    internal static void Add(string name, double ms, long bytes = 0)
    {
        if (!stages.TryGetValue(name, out Stage? stage))
        {
            stages[name] = stage = new Stage();
            order.Add(name);
        }
        stage.Total += ms;
        stage.Calls++;
        stage.Bytes += bytes;
        if (ms > stage.Max) { stage.Max = ms; }
    }

    internal static void Install(Assembly game, Harmony harmony)
    {
        Type main = game.GetType("Barotrauma.GameMain", throwOnError: true)!;
        Type gameScreen = game.GetType("Barotrauma.GameScreen", throwOnError: true)!;
        characterList = AccessTools.Field(game.GetType("Barotrauma.Character"), "CharacterList");
        itemList = AccessTools.Field(game.GetType("Barotrauma.Item"), "ItemList");
        HarmonyMethod Method(string name) => new(AccessTools.DeclaredMethod(typeof(FrameProfile), name)) { priority = Priority.First };
        HarmonyMethod Last(string name) => new(AccessTools.DeclaredMethod(typeof(FrameProfile), name)) { priority = Priority.Last };
        // First prefix and last postfix, so each span includes the other patches on the method (the 3D frame is drawn
        // in a DrawMap prefix: "game DrawMap" minus "3D frame" is the stock 2D pass).
        harmony.Patch(AccessTools.DeclaredMethod(main, "Update", [typeof(Microsoft.Xna.Framework.GameTime)]),
            prefix: Method(nameof(Begin)), postfix: Last(nameof(EndUpdate)));
        harmony.Patch(AccessTools.DeclaredMethod(main, "Draw", [typeof(Microsoft.Xna.Framework.GameTime)]),
            prefix: Method(nameof(Begin)), postfix: Last(nameof(EndDraw)));
        harmony.Patch(AccessTools.DeclaredMethod(gameScreen, "DrawMap"),
            prefix: Method(nameof(Begin)), postfix: Last(nameof(EndMap)));
    }

    private static void Begin(out (long Start, long Allocated) __state) => __state = (Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());

    private static void End(string name, (long Start, long Allocated) state) =>
        Add(name, Stopwatch.GetElapsedTime(state.Start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - state.Allocated);

    private static void EndUpdate((long, long) __state)
    {
        updates++;
        End("game Update (simulation, AI, physics)", __state);
    }

    private static void EndDraw((long, long) __state)
    {
        draws++;
        End("game Draw (all drawing)", __state);
    }

    private static void EndMap((long, long) __state) => End("game DrawMap (3D frame + stock 2D pass)", __state);

    internal static void Reset()
    {
        stages.Clear();
        order.Clear();
        draws = updates = 0;
        since = Stopwatch.GetTimestamp();
        sinceBytes = GC.GetTotalAllocatedBytes();
        sinceGc = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
    }

    private static int Count(FieldInfo? list) => list?.GetValue(null) is ICollection collection ? collection.Count : -1;

    internal static string Describe()
    {
        if (draws == 0) { return "No frames profiled yet. Use :3d profile reset, wait a few seconds, then :3d profile."; }
        double seconds = Stopwatch.GetElapsedTime(since).TotalSeconds;
        var lines = new List<string>
        {
            FormattableString.Invariant(
                $"Profile over {seconds:F1} s: {draws} drawn frames ({draws / seconds:F1} fps), {updates} updates ({(double)updates / draws:F2} per frame). Characters {Count(characterList)}, items {Count(itemList)}."),
            FormattableString.Invariant($"Allocated on all threads: {(GC.GetTotalAllocatedBytes() - sinceBytes) / seconds / 1048576:F1} MB/s ({(GC.GetTotalAllocatedBytes() - sinceBytes) / draws / 1024.0:F0} KB per drawn frame); gen0/1/2 collections {GC.CollectionCount(0) - sinceGc[0]}/{GC.CollectionCount(1) - sinceGc[1]}/{GC.CollectionCount(2) - sinceGc[2]}."),
            "ms per drawn frame (mean / worst single call / calls per frame / KB allocated per frame on this thread):",
        };
        foreach (string name in order)
        {
            Stage stage = stages[name];
            lines.Add(FormattableString.Invariant(
                $"  {stage.Total / draws,7:F2}  {stage.Max,7:F2}  {(double)stage.Calls / draws,5:F2}  {stage.Bytes / 1024.0 / draws,8:F1}  {name}"));
        }
        return string.Join(Environment.NewLine, lines);
    }
}
