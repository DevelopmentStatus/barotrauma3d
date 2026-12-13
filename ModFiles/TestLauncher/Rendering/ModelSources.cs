using System.Globalization;
using System.Xml.Linq;
using Barotrauma3D.VisualConstraints;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// Where the renderer finds its models, and what other mods add or replace (docs/extending.md).
/// <para>
/// A <see cref="Source"/> is a models folder laid out like <c>ModFiles/Models</c> (<c>Characters</c>, <c>Items</c>,
/// <c>Props</c>). Extension mods keep theirs at <c>&lt;mod&gt;/Barotrauma3D/Models</c> and may add a manifest,
/// <c>&lt;mod&gt;/Barotrauma3D/Barotrauma3D.xml</c>. Lookups go from the last source added to the first. Discover adds the
/// mods lowest priority first, so the mod highest in the Mods list wins (as for game content) and this mod's own
/// models come last.
/// </para>
/// <para>
/// This class has no reference to the game. The Workshop plugin fills it from the enabled content packages and the
/// <c>&lt;Barotrauma3D&gt;</c> elements in their item and character XML; the test launcher reads
/// <c>BAROTRAUMA3D_EXTENSIONS</c> (mod folders separated by <c>;</c>).
/// </para>
/// </summary>
internal static class ModelSources
{
    internal const int ManifestVersion = 3;
    internal const string ExtensionFolder = "Barotrauma3D";
    internal const string ManifestFile = "Barotrauma3D.xml";

    /// <summary>
    /// A models folder, and optionally a textures folder (<c>&lt;mod&gt;/Barotrauma3D/Textures</c>) whose
    /// <c>&lt;model key&gt;/&lt;material&gt;.png</c> files replace the base-colour image of a GLB material.
    /// </summary>
    internal sealed record Source(string Name, string Models, bool Builtin, string? Textures = null);

    /// <summary>A mod's replacement for one material's base-colour image and/or a tint multiplied into it.</summary>
    internal sealed record TextureEntry(string? Path, Vector3? Tint, string Origin);

    /// <summary>What a GLB material ends up using: a replacement image (null keeps the embedded one) and a tint.</summary>
    internal sealed record TextureOverride(string? Path, Vector3? Tint, string Origin);

    /// <summary>An item model chosen by a mod instead of <c>Items/&lt;id&gt;/&lt;id&gt;.glb</c>, and how to fit it.</summary>
    internal sealed record ItemEntry(string? Path, float Scale, Vector3 Offset, bool? Sprite, string Origin);
    internal enum PropMount { Auto, BackWall, FrontWall, Center, Ceiling }
    internal sealed record PropEntry(string Piece, string Origin, PropMount Mount, float ZOffset, bool SpriteBehindOverlay);

    /// <summary>Raised after <see cref="Reload"/>; the renderer drops its loaded models so they are read again.</summary>
    internal static event Action? Changed;

    private static readonly object Gate = new();
    private static List<Source> sources = [];
    private static Dictionary<string, ItemEntry> items = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, PropEntry> props = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, HatchPoseProfile?> hatchPoses = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, HeldGripProfile?> crateGrips = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, ItemPoseProfile?> itemPoses = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, ItemMotionProfile?> itemMotions = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, ItemBehavior?> behaviors = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, (string Path, string Origin)> creatures = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, (float Value, string Origin)> settings = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, TextureEntry> textures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> problems = [];

    /// <summary>Materials of every GLB loaded since the last reload, by model key, for <c>b3d textures</c>.</summary>
    private static readonly Dictionary<string, SortedDictionary<string, string?>> loadedMaterials = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Texture entries (manifest/API keys) that matched a loaded material.</summary>
    private static readonly HashSet<string> usedTextureEntries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Called by <see cref="Reload"/> to add what the game knows (packages, prefab XML). Set by the Workshop plugin.</summary>
    internal static Action<Builder>? Discover { get; set; }

    /// <summary>Registrations made through the public API; they survive <see cref="Reload"/> and win over files.</summary>
    private static readonly List<Action<Builder>> registered = [];

    private static volatile bool loaded;
    private static volatile bool reloadPending;

    internal static IReadOnlyList<Source> Sources
    {
        get
        {
            Current();
            lock (Gate) { return sources; }
        }
    }

    /// <summary>Loads on first use, and applies a <see cref="RequestReload"/> before the next lookup.</summary>
    private static void Current()
    {
        if (!loaded || reloadPending) { Reload(); }
    }

    /// <summary>Reloads before the next lookup, so many API registrations in a row cost one reload.</summary>
    internal static void RequestReload() => reloadPending = true;
    internal static IReadOnlyList<string> Problems { get { lock (Gate) { return problems.ToArray(); } } }

    /// <summary>Collects one generation of sources and registrations; <see cref="Reload"/> swaps it in at once.</summary>
    internal sealed class Builder
    {
        internal List<Source> Sources { get; } = [];
        internal Dictionary<string, ItemEntry> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, PropEntry> Props { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, HatchPoseProfile?> HatchPoses { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, HeldGripProfile?> CrateGrips { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, ItemPoseProfile?> ItemPoses { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, ItemMotionProfile?> ItemMotions { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, ItemBehavior?> Behaviors { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, (string Path, string Origin)> Creatures { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, (float Value, string Origin)> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Keyed by <see cref="TextureKey"/>; a material of <c>*</c> covers every material of the model.</summary>
        internal Dictionary<string, TextureEntry> Textures { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<string> Problems { get; } = [];

        internal void AddTexture(string model, string? material, TextureEntry entry) =>
            Textures[TextureKey(model, material)] = entry;

        internal void Problem(string message)
        {
            Problems.Add(message);
            TestLog.Write($"3D extensions: {message}");
        }

        /// <summary>Adds a mod folder: its <c>Barotrauma3D/Models</c> (when present) and its manifest (when present).</summary>
        internal void AddMod(string name, string modDirectory)
        {
            string folder = System.IO.Path.Combine(modDirectory, ExtensionFolder);
            string models = System.IO.Path.Combine(folder, "Models");
            string textures = System.IO.Path.Combine(folder, "Textures");
            bool hasTextures = Directory.Exists(textures);
            if (Directory.Exists(models) || hasTextures)
            {
                Sources.Add(new Source(name, System.IO.Path.GetFullPath(models), Builtin: false,
                    hasTextures ? System.IO.Path.GetFullPath(textures) : null));
            }
            string manifest = System.IO.Path.Combine(folder, ManifestFile);
            if (File.Exists(manifest)) { ReadManifest(name, modDirectory, manifest); }
        }

        internal void AddItem(string identifier, ItemEntry entry) => Items[identifier] = entry;
        internal void AddProp(string identifier, string piece, string origin) =>
            Props[identifier] = new PropEntry(piece, origin, PropMount.Auto, 0f, false);
        internal void AddCreature(string species, string path, string origin) => Creatures[species] = (path, origin);

        /// <summary>
        /// Reads a <c>&lt;Barotrauma3D&gt;</c> element on an item: <c>model</c>, <c>prop</c>, <c>scale</c>, <c>offset</c>
        /// and <c>sprite</c>. <paramref name="resolve"/> turns the <c>model</c> attribute into a full path.
        /// </summary>
        internal void ReadItemElement(string identifier, XElement element, string origin, Func<string, string?> resolve)
        {
            if (Attribute(element, "prop") is { } piece) { AddProp(identifier, piece, origin); }
            string? path = null;
            if (Attribute(element, "model") is { } model)
            {
                path = resolve(model);
                if (path is null || !File.Exists(path))
                {
                    Problem($"{origin}: item {identifier} names model \"{model}\", which was not found.");
                    path = null;
                }
            }
            float scale = Number(element, "scale", 1f, origin);
            Vector3 offset = Vector(element, "offset", origin);
            bool? sprite = Attribute(element, "sprite") is { } s ? Truth(s) : null;
            if (path is not null || scale != 1f || offset != Vector3.Zero || sprite.HasValue)
            {
                AddItem(identifier, new ItemEntry(path, scale, offset, sprite, origin));
            }
        }

        /// <summary>Reads a <c>&lt;Barotrauma3D model="..."/&gt;</c> element on a character (creature) definition.</summary>
        internal void ReadCreatureElement(string species, XElement element, string origin, Func<string, string?> resolve)
        {
            if (Attribute(element, "model") is not { } model) { return; }
            if (resolve(model) is { } path && File.Exists(path)) { AddCreature(species, path, origin); }
            else { Problem($"{origin}: creature {species} names model \"{model}\", which was not found."); }
        }

        private void ReadManifest(string name, string modDirectory, string file)
        {
            string origin = $"{name} ({ManifestFile})";
            XElement root;
            try { root = XDocument.Load(file).Root ?? throw new InvalidDataException("The file is empty."); }
            catch (Exception error)
            {
                Problem($"{origin} could not be read. {error.GetBaseException().Message}");
                return;
            }
            if (!root.Name.LocalName.Equals("Barotrauma3D", StringComparison.OrdinalIgnoreCase))
            {
                Problem($"{origin}: the root element must be <Barotrauma3D>, not <{root.Name.LocalName}>.");
                return;
            }
            int version = (int)Number(root, "version", ManifestVersion, origin);
            if (version > ManifestVersion)
            {
                Problem($"{origin} is manifest version {version}; this build of Barotrauma 3D reads up to {ManifestVersion}. Update Barotrauma 3D.");
                return;
            }
            string? Resolve(string path) => ResolvePath(path, modDirectory);
            foreach (XElement element in root.Elements())
            {
                switch (element.Name.LocalName.ToLowerInvariant())
                {
                    case "item":
                        if (Attribute(element, "identifier") is { } id) { ReadItemElement(id, element, origin, Resolve); }
                        else { Problem($"{origin}: an <Item> has no identifier."); }
                        break;
                    case "prop":
                        if (Attribute(element, "item") is { } item && Attribute(element, "piece") is { } piece)
                        {
                            string? mountName = Attribute(element, "mount");
                            PropMount mount = PropMount.Auto;
                            if (mountName is not null &&
                                !Enum.GetNames<PropMount>().Any(name => name.Equals(mountName, StringComparison.OrdinalIgnoreCase)))
                            {
                                Problem($"{origin}: unknown prop mount \"{mountName}\". Using auto.");
                            }
                            else if (mountName is not null) { mount = Enum.Parse<PropMount>(mountName, ignoreCase: true); }
                            Props[item] = new PropEntry(piece, origin, mount, Number(element, "zoffset", 0f, origin),
                                Attribute(element, "spritebehindoverlay") is { } overlay && Truth(overlay));
                        }
                        else { Problem($"{origin}: a <Prop> needs item and piece."); }
                        break;
                    case "creature":
                        if (Attribute(element, "species") is { } species) { ReadCreatureElement(species, element, origin, Resolve); }
                        else { Problem($"{origin}: a <Creature> has no species."); }
                        break;
                    case "setting":
                        if (Attribute(element, "name") is { } setting && Attribute(element, "value") is { } text &&
                            ParseNumber(text) is { } value)
                        {
                            Settings[setting] = (value, origin);
                        }
                        else { Problem($"{origin}: a <Setting> needs a name and a numeric (or true/false) value."); }
                        break;
                    case "texture":
                        ReadTextureElement(element, origin, Resolve);
                        break;
                    case "visualdefinition":
                        ReadVisualDefinition(element, origin, Resolve);
                        break;
                    default:
                        Problem($"{origin}: unknown element <{element.Name.LocalName}> ignored.");
                        break;
                }
            }
        }

        private void ReadVisualDefinition(XElement element, string origin, Func<string, string?> resolve)
        {
            string? kind = Attribute(element, "kind");
            if (kind == "itemBehavior" && Attribute(element, "key") is { } behaviorItem && IsPlainName(behaviorItem))
            {
                ReadProfile(element, origin, resolve, behaviorItem, "item behavior", Behaviors, ItemBehavior.Read);
                return;
            }
            if (kind == "itemMotion" && Attribute(element, "key") is { } motionItem && IsPlainName(motionItem))
            {
                ReadProfile(element, origin, resolve, motionItem, "item motion", ItemMotions, ItemMotionProfile.Read);
                return;
            }
            if (kind == "itemPose")
            {
                if (Attribute(element, "key") is not { } item || !IsPlainName(item))
                {
                    Problem($"{origin}: itemPose needs an item identifier key.");
                    return;
                }
                if (HeldGripProfile.SupportsCrate(item))
                {
                    ReadProfile(element, origin, resolve, item, "crate grip", CrateGrips, HeldGripProfile.Read);
                    return;
                }
                ReadProfile(element, origin, resolve, item, "item pose", ItemPoses,
                    stream => ItemPoseProfile.Read(stream, resolve));
                return;
            }
            if (kind != "propPose" || Attribute(element, "key") is not { } prefab ||
                !IsPlainName(prefab))
            {
                Problem($"{origin}: <VisualDefinition> needs kind=\"propPose\", \"itemPose\" or \"itemMotion\" and a matching prefab key.");
                return;
            }
            ReadProfile(element, origin, resolve, prefab, "hatch", HatchPoses, HatchPoseProfile.Read);
        }

        private void ReadProfile<T>(XElement element, string origin, Func<string, string?> resolve,
            string prefab, string label, Dictionary<string, T?> profiles, Func<Stream, T> read) where T : class
        {
            // An invalid higher-priority definition restores Classic for this prefab.
            profiles[prefab] = null;
            try
            {
                if (Attribute(element, "file") is not { } file || resolve(file) is not { } path)
                {
                    throw new InvalidDataException("Expected a profile file inside the companion package.");
                }
                using FileStream stream = File.OpenRead(path);
                profiles[prefab] = read(stream);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                System.Xml.XmlException or ArgumentException or NotSupportedException)
            {
                Problem($"{origin}: {label} profile for {prefab}: {error.Message} Using Classic.");
            }
        }

        /// <summary>
        /// <c>&lt;Texture model="Items/crowbar" material="Crowbar" file="..." tint="r,g,b"/&gt;</c>. Without
        /// <c>material</c> it covers every material of the model; it needs a <c>file</c>, a <c>tint</c> or both.
        /// </summary>
        private void ReadTextureElement(XElement element, string origin, Func<string, string?> resolve)
        {
            if (Attribute(element, "model") is not { } model)
            {
                Problem($"{origin}: a <Texture> has no model (a key shown by b3d textures, such as Items/crowbar).");
                return;
            }
            string? path = null;
            if (Attribute(element, "file") is { } file)
            {
                path = resolve(file);
                if (path is null || !File.Exists(path))
                {
                    Problem($"{origin}: texture for {model} names file \"{file}\", which was not found.");
                    path = null;
                }
            }
            Vector3? tint = Attribute(element, "tint") is not null ? Vector(element, "tint", origin, Vector3.One) : null;
            if (path is null && tint is null)
            {
                // A named file that's missing was reported above.
                if (Attribute(element, "file") is null) { Problem($"{origin}: the <Texture> for {model} needs a file, a tint, or both."); }
                return;
            }
            AddTexture(model, Attribute(element, "material"), new TextureEntry(path, tint, origin));
        }

        private float Number(XElement element, string name, float fallback, string origin)
        {
            if (Attribute(element, name) is not { } text) { return fallback; }
            if (ParseNumber(text) is { } value) { return value; }
            Problem($"{origin}: {name}=\"{text}\" is not a number.");
            return fallback;
        }

        /// <summary>Up to three comma-separated numbers; missing ones keep <paramref name="fallback"/>'s (zero by default).</summary>
        private Vector3 Vector(XElement element, string name, string origin, Vector3? fallback = null)
        {
            Vector3 start = fallback ?? Vector3.Zero;
            if (Attribute(element, name) is not { } text) { return start; }
            string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
            float[] values = [start.X, start.Y, start.Z];
            for (int i = 0; i < parts.Length && i < 3; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !float.IsFinite(values[i]))
                {
                    Problem(fallback is null
                        ? $"{origin}: {name}=\"{text}\" should be \"x,y\" or \"x,y,z\" in metres."
                        : $"{origin}: {name}=\"{text}\" should be \"r,g,b\" multipliers, such as 1,0.8,0.8.");
                    return start;
                }
            }
            return new Vector3(values[0], values[1], values[2]);
        }
    }

    /// <summary>
    /// Rebuilds the sources: this mod's own models (<see cref="PackagedModels.Root"/> or the development folder),
    /// then <see cref="Discover"/> (enabled mods, lowest priority first) or <c>BAROTRAUMA3D_EXTENSIONS</c> (later folders win), then API registrations.
    /// </summary>
    internal static void Reload()
    {
        loaded = true;
        reloadPending = false;
        var builder = new Builder();
        if (BuiltinRoot() is { } builtin) { builder.Sources.Add(new Source("Barotrauma 3D", builtin, Builtin: true)); }
        try
        {
            if (Discover is { } discover) { discover(builder); }
            else if (Environment.GetEnvironmentVariable("BAROTRAUMA3D_EXTENSIONS") is { Length: > 0 } list)
            {
                foreach (string dir in list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (Directory.Exists(dir)) { builder.AddMod(System.IO.Path.GetFileName(dir.TrimEnd('/', '\\')), dir); }
                    else { builder.Problem($"BAROTRAUMA3D_EXTENSIONS folder {dir} does not exist."); }
                }
            }
        }
        catch (Exception error) { builder.Problem($"Looking for extension mods failed. {error}"); }
        Action<Builder>[] api;
        lock (Gate) { api = registered.ToArray(); }
        foreach (Action<Builder> registration in api)
        {
            try { registration(builder); }
            catch (Exception error) { builder.Problem($"An API registration failed. {error.GetBaseException().Message}"); }
        }
        lock (Gate)
        {
            sources = builder.Sources;
            items = builder.Items;
            props = builder.Props;
            hatchPoses = builder.HatchPoses;
            crateGrips = builder.CrateGrips;
            itemPoses = builder.ItemPoses;
            itemMotions = builder.ItemMotions;
            behaviors = builder.Behaviors;
            creatures = builder.Creatures;
            settings = builder.Settings;
            textures = builder.Textures;
            problems.Clear();
            problems.AddRange(builder.Problems);
            loadedMaterials.Clear();
            usedTextureEntries.Clear();
        }
        TestLog.Write(Describe());
        Changed?.Invoke();
    }

    /// <summary>Adds a registration that is applied now (on the next <see cref="Reload"/>) and on every later reload.</summary>
    internal static void Register(Action<Builder> registration)
    {
        lock (Gate) { registered.Add(registration); }
    }

    internal static void ClearRegistrations()
    {
        lock (Gate) { registered.Clear(); }
    }

    internal static HatchPoseProfile? HatchPose(string? prefab)
    {
        if (prefab is null) { return null; }
        Current();
        lock (Gate) { return hatchPoses.GetValueOrDefault(prefab); }
    }

    internal static HeldGripProfile? CrateGrip(string prefab)
    {
        Current();
        lock (Gate) { return crateGrips.GetValueOrDefault(prefab); }
    }

    internal static ItemPoseProfile? ItemPose(string prefab)
    {
        Current();
        lock (Gate) { return itemPoses.GetValueOrDefault(prefab); }
    }

    internal static ItemBehavior? Behavior(string prefab)
    {
        Current();
        lock (Gate) { return behaviors.GetValueOrDefault(prefab); }
    }

    internal static ItemMotionProfile? ItemMotion(string prefab)
    {
        Current();
        lock (Gate) { return itemMotions.GetValueOrDefault(prefab); }
    }

    /// <summary>
    /// The first existing <c>&lt;source&gt;/&lt;category&gt;/&lt;relative&gt;</c>, searching the last-added source first.
    /// Without <paramref name="includeBuiltin"/> only mods are searched: the loaders fall back to their own folder,
    /// which the development variables (<c>BAROTRAUMA3D_MODELS</c> and so on) can point elsewhere.
    /// </summary>
    internal static string? Find(string category, string relative, bool includeBuiltin = false) =>
        FindWithSource(category, relative, includeBuiltin)?.Path;

    internal static (string Path, Source Source)? FindWithSource(string category, string relative, bool includeBuiltin = false)
    {
        IReadOnlyList<Source> list = Sources;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].Builtin && !includeBuiltin) { continue; }
            string path = System.IO.Path.Combine(list[i].Models, category, relative);
            if (File.Exists(path)) { return (path, list[i]); }
        }
        return null;
    }

    /// <summary>Every <c>*.glb</c> in a category and its subfolders, lowest-priority mod first.</summary>
    internal static IEnumerable<(string Path, Source Source)> ExtensionFiles(string category)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (Source source in Sources.Where(s => !s.Builtin))
        {
            string folder = System.IO.Path.Combine(source.Models, category);
            if (!Directory.Exists(folder)) { continue; }
            foreach (string file in Directory.EnumerateFiles(folder, "*.glb", options).Order(StringComparer.OrdinalIgnoreCase))
            {
                yield return (file, source);
            }
        }
    }

    internal static ItemEntry? Item(string identifier) { Current(); lock (Gate) { return items.GetValueOrDefault(identifier); } }
    internal static PropEntry? Prop(string identifier) { Current(); lock (Gate) { return props.GetValueOrDefault(identifier); } }
    internal static string? PropPiece(string identifier) => Prop(identifier)?.Piece;
    internal static string? CreaturePath(string species) { Current(); lock (Gate) { return creatures.TryGetValue(species, out var c) ? c.Path : null; } }

    /// <summary>A mod's value for a render setting, used while the player's own setting is at its default.</summary>
    internal static float? Setting(string name) { Current(); lock (Gate) { return settings.TryGetValue(name, out var s) ? s.Value : null; } }

    private static readonly string[] Categories = ["Characters", "Items", "Props"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    /// <summary>
    /// The name texture overrides use for a GLB: its path under a models folder, with <c>/</c>, without <c>.glb</c>, and
    /// with a file named after its folder folded in (<c>Items/crowbar/crowbar.glb</c> is <c>Items/crowbar</c>).
    /// </summary>
    internal static string ModelKey(string glbPath)
    {
        string full = System.IO.Path.GetFullPath(glbPath);
        string? relative = null;
        foreach (Source source in Sources)
        {
            string prefix = source.Models.EndsWith(System.IO.Path.DirectorySeparatorChar) ? source.Models : source.Models + System.IO.Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { relative = full[prefix.Length..]; break; }
        }
        string[] parts = (relative ?? full).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (relative is null)
        {
            // Outside every source (a development folder, or b3d_model elsewhere in a mod): start at the category folder.
            int category = Array.FindLastIndex(parts, p => Categories.Contains(p, StringComparer.OrdinalIgnoreCase));
            parts = category >= 0 ? parts[category..] : parts[^1..];
        }
        return NormalizeModel(string.Join('/', parts));
    }

    private static string NormalizeModel(string model)
    {
        string text = model.Replace('\\', '/').Trim('/');
        if (text.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) { text = text[..^4]; }
        string[] parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[^1].Equals(parts[^2], StringComparison.OrdinalIgnoreCase)) { parts = parts[..^1]; }
        return string.Join('/', parts);
    }

    /// <summary>A material name as a file name: no image extension, and no characters a file name can't hold.</summary>
    internal static string MaterialFileName(string material)
    {
        string name = material.Trim();
        foreach (string extension in ImageExtensions)
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) { name = name[..^extension.Length]; break; }
        }
        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        name = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray());
        return name.Length == 0 ? "_" : name;
    }

    internal static string TextureKey(string model, string? material) =>
        $"{NormalizeModel(model)}|{(material is null or "*" ? "*" : MaterialFileName(material))}";

    /// <summary>
    /// The override for one material of a loaded GLB, or null. A manifest or API entry for the material wins over one
    /// for the whole model; an entry with no file uses <c>Textures/&lt;model&gt;/&lt;material&gt;.png</c> from the
    /// highest-priority mod that has one, else the embedded image. Also records the material for <c>b3d textures</c>.
    /// </summary>
    internal static TextureOverride? Texture(string modelKey, string material)
    {
        Current();
        string fileName = MaterialFileName(material);
        string exact = TextureKey(modelKey, material), whole = TextureKey(modelKey, null);
        TextureOverride? result;
        lock (Gate)
        {
            string? used = textures.ContainsKey(exact) ? exact : textures.ContainsKey(whole) ? whole : null;
            TextureEntry? entry = used is null ? null : textures[used];
            if (used is not null) { usedTextureEntries.Add(used); }
            string? file = entry?.Path;
            string origin = entry?.Origin ?? "";
            if (file is null)
            {
                for (int i = sources.Count - 1; i >= 0 && file is null; i--)
                {
                    if (sources[i].Textures is not { } folder) { continue; }
                    foreach (string extension in ImageExtensions)
                    {
                        string candidate = System.IO.Path.Combine(folder, modelKey.Replace('/', System.IO.Path.DirectorySeparatorChar), fileName + extension);
                        if (File.Exists(candidate))
                        {
                            file = candidate;
                            origin = entry is null ? $"{sources[i].Name} (Textures folder)" : $"{origin}; image from {sources[i].Name}";
                            break;
                        }
                    }
                }
            }
            result = file is null && entry?.Tint is null ? null : new TextureOverride(file, entry?.Tint, origin);
            if (!loadedMaterials.TryGetValue(modelKey, out var materials))
            {
                loadedMaterials[modelKey] = materials = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            }
            materials[fileName] = result is null ? null
                : $"{(result.Path is null ? "embedded image" : System.IO.Path.GetFileName(result.Path))}{(result.Tint is { } t ? FormattableString.Invariant($", tint {t.X:0.##},{t.Y:0.##},{t.Z:0.##}") : "")} — {result.Origin}";
        }
        return result;
    }

    /// <summary>A problem found while loading (not while reading the mods), shown by <c>b3d extensions problems</c>.</summary>
    internal static void ReportProblem(string message)
    {
        lock (Gate) { if (!problems.Contains(message)) { problems.Add(message); } }
        TestLog.Write($"3D extensions: {message}");
    }

    /// <summary>
    /// <c>b3d textures [filter]</c>: the materials of the loaded models a texture override can target. Without a filter
    /// it writes everything to the log and returns a summary.
    /// </summary>
    internal static string DescribeTextures(string? filter)
    {
        List<string> lines = [];
        int models, materialCount, overridden;
        string[] unused;
        lock (Gate)
        {
            models = loadedMaterials.Count;
            materialCount = loadedMaterials.Values.Sum(m => m.Count);
            overridden = loadedMaterials.Values.Sum(m => m.Values.Count(v => v is not null));
            unused = textures.Keys.Where(k => !usedTextureEntries.Contains(k)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var (key, materials) in loadedMaterials.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (filter is { Length: > 0 } && !key.Contains(filter, StringComparison.OrdinalIgnoreCase)) { continue; }
                lines.Add($"{key}: " + string.Join(", ", materials.Select(m => m.Value is null ? m.Key : $"{m.Key} [{m.Value}]")));
            }
        }
        string unusedText = unused.Length == 0 ? "" :
            $" {unused.Length} texture entries matched no loaded model yet: {string.Join(", ", unused.Take(8))}{(unused.Length > 8 ? ", ..." : "")}.";
        if (filter is { Length: > 0 })
        {
            if (lines.Count == 0) { return $"No loaded model key contains \"{filter}\". Models load when they are first drawn.{unusedText}"; }
            foreach (string line in lines) { TestLog.Write($"textures {line}"); }
            return string.Join(" | ", lines.Take(12)) + (lines.Count > 12 ? $" | ... {lines.Count - 12} more in the log." : ".") + unusedText;
        }
        foreach (string line in lines) { TestLog.Write($"textures {line}"); }
        return $"{models} loaded models with {materialCount} materials, {overridden} overridden. Wrote every model key and material to the log; " +
            $"use b3d textures <part of a key> to see some here.{unusedText}";
    }

    /// <summary>An item has a model from a mod or by the <c>Items/&lt;id&gt;/&lt;id&gt;.glb</c> convention in any source.</summary>
    internal static bool HasItemFile(string identifier) =>
        Item(identifier)?.Path is not null || (IsPlainName(identifier) && Find("Items", System.IO.Path.Combine(identifier, identifier + ".glb"), includeBuiltin: true) is not null);

    internal static bool IsPlainName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static string Describe()
    {
        lock (Gate)
        {
            var text = new System.Text.StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"3D model sources ({sources.Count}, last wins): ");
            text.AppendJoin("; ", sources.Select(s => $"{s.Name} [{s.Models}]"));
            text.Append(CultureInfo.InvariantCulture,
                $". Mod entries: {items.Count} items, {props.Count} prop mappings, {creatures.Count} creatures, {settings.Count} settings, " +
                $"{textures.Count} textures; {sources.Count(s => s.Textures is not null)} textures folders; " +
                $"{hatchPoses.Count(pair => pair.Value is not null)} hatch pose profiles; " +
                $"{crateGrips.Count(pair => pair.Value is not null)} crate grip profiles; {itemPoses.Count(pair => pair.Value is not null)} item pose profiles; " +
                $"{itemMotions.Count(pair => pair.Value is not null)} item motion profiles; " +
                $"{behaviors.Count(pair => pair.Value is not null)} item behavior profiles.");
            if (problems.Count > 0) { text.Append(CultureInfo.InvariantCulture, $" {problems.Count} problems (see :3d extensions problems)."); }
            return text.ToString();
        }
    }

    internal static IEnumerable<string> DescribeEntries()
    {
        lock (Gate)
        {
            foreach (var (id, e) in items.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                yield return FormattableString.Invariant(
                    $"item {id}: {(e.Path ?? "(convention path)")}, scale {e.Scale:F2}, offset {e.Offset}, sprite {(e.Sprite?.ToString() ?? "default")} — {e.Origin}");
            }
            foreach (var (id, p) in props.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                yield return FormattableString.Invariant(
                    $"prop {id} -> {p.Piece}, mount {p.Mount}, Z {p.ZOffset} m, sprite behind overlay {p.SpriteBehindOverlay} — {p.Origin}");
            }
            foreach (var (id, pose) in hatchPoses.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                yield return $"hatch pose {id}: {(pose is null ? "invalid, using Classic" : "two Sliders")}";
            }
            foreach (var (id, c) in creatures.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)) { yield return $"creature {id}: {c.Path} — {c.Origin}"; }
            foreach (var (id, s) in settings.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                yield return FormattableString.Invariant($"setting {id} = {s.Value} — {s.Origin}");
            }
            foreach (var (key, t) in textures.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                yield return FormattableString.Invariant(
                    $"texture {key}: {t.Path ?? "(Textures folder or embedded)"}{(t.Tint is { } c ? $", tint {c.X},{c.Y},{c.Z}" : "")} — {t.Origin}");
            }
            foreach (Source source in sources.Where(s => s.Textures is not null)) { yield return $"textures folder {source.Name}: {source.Textures}"; }
        }
    }

    /// <summary>
    /// A path from a manifest or the API: <c>%ModDir%/...</c> or relative to <paramref name="modDirectory"/>, or absolute.
    /// Paths that leave the mod folder are refused.
    /// </summary>
    internal static string? ResolvePath(string path, string modDirectory)
    {
        const string token = "%ModDir%";
        string relative = path.StartsWith(token, StringComparison.OrdinalIgnoreCase) ? path[token.Length..].TrimStart('/', '\\') : path;
        string root = System.IO.Path.GetFullPath(modDirectory);
        string full = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(relative) ? relative : System.IO.Path.Combine(root, relative));
        string prefix = root.EndsWith(System.IO.Path.DirectorySeparatorChar) ? root : root + System.IO.Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string? Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() is { Length: > 0 } value
            ? value : null;

    private static bool Truth(string text) => text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";

    private static float? ParseNumber(string text) =>
        text.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1f :
        text.Equals("false", StringComparison.OrdinalIgnoreCase) ? 0f :
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? value : null;

    /// <summary>This mod's own models folder: the package's, else <c>ModFiles/Models</c> above the assembly or working directory.</summary>
    private static string? BuiltinRoot()
    {
        if (PackagedModels.Root is { } root) { return root; }
        foreach (string? start in new[] { System.IO.Path.GetDirectoryName(typeof(ModelSources).Assembly.Location), Environment.CurrentDirectory })
        {
            for (DirectoryInfo? dir = start is { Length: > 0 } ? new DirectoryInfo(start) : null; dir is not null; dir = dir.Parent)
            {
                string candidate = System.IO.Path.Combine(dir.FullName, "ModFiles", "Models");
                if (Directory.Exists(System.IO.Path.Combine(candidate, "Characters"))) { return candidate; }
            }
        }
        return null;
    }
}
