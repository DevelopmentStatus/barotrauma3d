using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;

namespace Barotrauma3D.VisualConstraints;

/// <summary>Data-only scalar visual drivers. All playback state belongs to one game item instance.</summary>
internal sealed class ItemBehavior
{
    private sealed record Driver(string Source, string Target, string Channel, float Factor, float Offset);
    private sealed record Clip(string Id, string Target, string Channel, (float Time, float Value)[] Keys);
    private sealed class Instance
    {
        internal double Time = double.NaN;
        internal Dictionary<string, Func<float>?> Readers = [];
        internal Dictionary<string, double> Phase = [];
        internal Dictionary<string, long> Seen = [];
        internal Dictionary<string, ItemMotionPose> Poses = [];
    }
    private sealed class Signals
    {
        internal readonly Dictionary<string, long> Counts = [];
        internal void Fire(string source) { lock (Counts) { Counts[source] = Counts.GetValueOrDefault(source) + 1; } }
        internal long Count(string source) { lock (Counts) { return Counts.GetValueOrDefault(source); } }
    }
    private sealed class Listener(Signals signals, string name)
    {
        public void OnUsed<T>(T _) => signals.Fire(name);
    }
    private static readonly ConditionalWeakTable<object, Signals> Events = new();
    private static readonly Dictionary<string, Func<object, float>> Providers = [];
    private static readonly Lazy<HashSet<string>> Native = new(() =>
    {
        using var stream = typeof(ItemBehavior).Assembly.GetManifestResourceStream("StudioComponentCatalog")!;
        using var catalog = JsonDocument.Parse(stream);
        var result = new HashSet<string>();
        foreach (var component in catalog.RootElement.GetProperty("components").EnumerateObject())
        foreach (var member in component.Value.GetProperty("members").EnumerateObject())
            if (member.Value.GetProperty("runtime").GetBoolean()) { result.Add(component.Name + "." + member.Name); }
        return result;
    });
    internal static void Register(string source, Func<object, float>? reader)
    {
        lock (Providers) { if (reader == null) { Providers.Remove(source); } else { Providers[source] = reader; } }
    }
    internal static void Signal(object item, string source) => Events.GetOrCreateValue(item).Fire(source);
    private readonly ConditionalWeakTable<object, Instance> states = new();
    private readonly List<Driver> drivers = [];
    private readonly List<Clip> clips = [];
    private readonly Dictionary<string, string> triggers = [];
    internal HashSet<string> Targets { get; } = new(StringComparer.Ordinal);
    internal static ItemBehavior Read(Stream stream)
    {
        var result = new ItemBehavior();
        XElement root = HeldGripProfile.ReadRoot(stream, 1024 * 1024);
        HeldGripProfile.Check(root, "ItemBehavior", "schemaVersion");
        if ((string?)root.Attribute("schemaVersion") != "1") { throw new InvalidDataException("Unknown behavior version."); }
        var writers = new HashSet<(string,string)>();
        var ids = new HashSet<string>();
        string Required(XElement n, string key) => (string?)n.Attribute(key) is { Length: > 0 } v ? v : throw new InvalidDataException($"Missing {key}.");
        foreach (var n in root.Elements())
        {
            string tag = n.Name.LocalName;
            if (tag == "On")
            {
                HeldGripProfile.Check(n, tag, "source", "clip");
                if (n.HasElements || !result.triggers.TryAdd(Required(n,"clip"), Required(n,"source"))) { throw new InvalidDataException("Invalid clip trigger."); }
                continue;
            }
            string target = Required(n,"target"), channel = Required(n,"channel");
            bool speed = tag == "Bind" && target.StartsWith("clip:", StringComparison.Ordinal) && channel == "speed";
            if ((!speed && (channel is not ("rotation.x" or "rotation.y" or "rotation.z" or "position.x" or "position.y" or "position.z") ||
                !(target == "item" || new[]{"part:", "attachment:", "constraint:"}.Any(p => target.StartsWith(p, StringComparison.Ordinal) && target.Length > p.Length)))) || !writers.Add((target,channel)))
            { throw new InvalidDataException($"Invalid or duplicate target channel {target}.{channel}."); }
            if (tag == "Bind")
            {
                HeldGripProfile.Check(n, tag, "source","target","channel","factor","offset");
                if (n.HasElements) { throw new InvalidDataException("Unexpected children in Bind."); }
                result.drivers.Add(new(Required(n,"source"),target,channel, HeldGripProfile.Number((string?)n.Attribute("factor") ?? "1","factor"),
                    HeldGripProfile.Number((string?)n.Attribute("offset") ?? "0","offset")));
            }
            else
            {
                HeldGripProfile.Check(n,"Clip","id","target","channel");
                string id = Required(n,"id");
                var keys = n.Elements().Select(k => {
                    HeldGripProfile.Check(k,"Key","time","value");
                    if (k.HasElements) { throw new InvalidDataException("Invalid clip key."); }
                    return (Time: HeldGripProfile.Number(Required(k,"time"),"time"), Value: HeldGripProfile.Number(Required(k,"value"),"value"));
                }).ToArray();
                if (!ids.Add(id) || keys.Length is < 2 or > 601 || keys[0].Time != 0 || keys[^1].Time > 10 ||
                    keys.Zip(keys.Skip(1)).Any(p => p.First.Time >= p.Second.Time)) { throw new InvalidDataException("Invalid clip keys or duplicate ID."); }
                result.clips.Add(new(id,target,channel,keys));
            }
        }
        if (result.triggers.Keys.Concat(result.drivers.Where(d => d.Channel == "speed").Select(d => d.Target[5..])).Any(id => !ids.Contains(id)))
            throw new InvalidDataException("Missing behavior clip.");
        result.Targets.UnionWith(writers.Select(w => w.Item1));
        return result;
    }

    internal IReadOnlyDictionary<string, ItemMotionPose> Evaluate(object item, double now, Action<string> report)
    {
        var s = states.GetValue(item, key => Bind(key, report));
        if (now == s.Time) { return s.Poses; }
        double dt = double.IsNaN(s.Time) ? 0 : Math.Max(0, now - s.Time);
        s.Time = now;
        s.Poses.Clear();
        foreach (Driver d in drivers)
        {
            if (s.Readers[d.Source] is not { } read) { continue; }
            try {
                float value = read() * d.Factor + d.Offset;
                if (!float.IsFinite(value)) { continue; }
                if (d.Channel == "speed") { s.Phase[d.Target] = Math.Clamp(value, 0, 1000); }
                else { Write(s,d.Target,d.Channel,value); }
            }
            catch (Exception error) { s.Readers[d.Source] = null; report($"{d.Source}: {error.GetBaseException().Message}"); }
        }
        foreach (Clip clip in clips)
        {
            bool triggered = triggers.TryGetValue(clip.Id, out var source);
            double t = s.Phase.GetValueOrDefault(clip.Id, triggered ? double.PositiveInfinity : 0);
            t += dt * s.Phase.GetValueOrDefault("clip:" + clip.Id, 1);
            if (triggered)
            {
                long count = Events.GetOrCreateValue(item).Count(source!);
                if (count != s.Seen.GetValueOrDefault(clip.Id)) { t = 0; s.Seen[clip.Id] = count; }
            }
            else { t %= clip.Keys[^1].Time; }
            s.Phase[clip.Id] = t;
            if (t > clip.Keys[^1].Time) { continue; }
            int hi = Array.FindIndex(clip.Keys, 1, k => k.Time >= t);
            var a = clip.Keys[hi-1]; var b = clip.Keys[hi];
            Write(s,clip.Target,clip.Channel,(float)(a.Value + ((double)b.Value-a.Value)*(t-a.Time)/(b.Time-a.Time)));
        }
        return s.Poses;
    }
    private static void Write(Instance s, string target, string channel, float value)
    {
        var pose = s.Poses.GetValueOrDefault(target, new ItemMotionPose(Vector3.Zero,Vector3.Zero,1));
        bool rotation = channel.StartsWith("rotation", StringComparison.Ordinal);
        var v = rotation ? pose.Rotation : pose.Position;
        if (channel[^1] == 'x') { v.X = value; } else if (channel[^1] == 'y') { v.Y = value; } else { v.Z = value; }
        s.Poses[target] = rotation ? pose with { Rotation = v } : pose with { Position = v };
    }
    private Instance Bind(object item, Action<string> report)
    {
        var s = new Instance();
        var components = (item.GetType().GetProperty("Components")?.GetValue(item) as IEnumerable)?.Cast<object>().ToArray() ?? [];
        foreach (string source in drivers.Select(d => d.Source).Concat(triggers.Values).Distinct())
        {
            s.Readers[source] = null;
            var path = source.Split('.', 2);
            if (path.Length != 2) { report($"Invalid behavior source {source}"); continue; }
            if (path[0] == "Wiring")
            {
                var panel = components.FirstOrDefault(c => c.GetType().Name == "ConnectionPanel");
                var pins = panel?.GetType().GetField("Connections")?.GetValue(panel) as IEnumerable;
                var pin = pins?.Cast<object>().FirstOrDefault(c => (string?)c.GetType().GetField("Name")?.GetValue(c) == path[1]);
                if (pin == null) { report($"Missing connection {path[1]}."); continue; }
                var type = pin.GetType();
                var signal = type.GetProperty(type.GetField("IsOutput")?.GetValue(pin) is true ? "LastSentSignal" : "LastReceivedSignal");
                var value = signal?.PropertyType.GetField("value");
                if (signal != null && value != null)
                    s.Readers[source] = () => float.TryParse((string?)value.GetValue(signal.GetValue(pin)),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,out float f) && float.IsFinite(f) ? f : 0;
                continue;
            }
            Type? Matching(object c)
            {
                for (Type? t=c.GetType(); t != null; t=t.BaseType) { if (t.Name == path[0]) { return t; } }
                return null;
            }
            var matches = components.Where(c => Matching(c) != null).ToArray();
            if (matches.Length != 1) { report($"{source}: expected one matching component, found {matches.Length}."); continue; }
            object component = matches[0];
            if (triggers.Values.Contains(source))
            {
                if (path[1] != "Used") { continue; } // Custom signals enter through ExtensionApi.
                try {
                    var ev = component.GetType().GetField("OnUsed")!.GetValue(component)!;
                    var register = ev.GetType().GetMethod("RegisterOverwriteExisting")!;
                    var args = register.GetParameters();
                    var listener = new Listener(Events.GetOrCreateValue(item), source);
                    var handler = typeof(Listener).GetMethod("OnUsed")!.MakeGenericMethod(args[1].ParameterType.GenericTypeArguments[0]);
                    register.Invoke(ev,[Activator.CreateInstance(args[0].ParameterType, "b3dstudio." + source),handler.CreateDelegate(args[1].ParameterType, listener)]);
                } catch (Exception e) { report($"{source}: {e.GetBaseException().Message}"); }
                continue;
            }
            lock (Providers) { if (Providers.TryGetValue(source,out var custom)) { s.Readers[source] = () => custom(component); continue; } }
            var property = Matching(component)!.GetProperty(path[1]);
            if (property?.GetMethod?.GetBaseDefinition().DeclaringType is { } declaring &&
                Native.Value.Contains(declaring.Name + "." + property.Name))
                s.Readers[source] = () => Convert.ToSingle(property.GetValue(component), System.Globalization.CultureInfo.InvariantCulture);
            else { report($"No runtime provider for {source}."); }
        }
        return s;
    }
}
