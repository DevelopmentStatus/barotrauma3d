using System.Text;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma3D.Rendering;
using Microsoft.Xna.Framework;

namespace Barotrauma3D.Workshop;

/// <summary>
/// Feeds <see cref="ModelSources"/> from the game: every enabled content package's <c>Barotrauma3D</c> folder (models and
/// manifest), and the <c>b3d_*</c> attributes on item and character definitions. Also adds the <c>b3d</c> console command.
/// See docs/extending.md.
/// </summary>
internal static class WorkshopExtensions
{
    /// <summary>Attribute prefix on &lt;Item&gt; and &lt;Character&gt; elements. The game ignores attributes it does not know.</summary>
    internal const string AttributePrefix = "b3d_";
    private const string CommandName = "b3d";

    private static ContentPackage? own;
    private static DebugConsole.Command? command;
    private static Md5Hash? packageSnapshot;

    internal static void Install(ContentPackage? package)
    {
        own = package;
        ModelSources.Discover = Discover;
        ModelSources.Reload();
        AddCommand();
    }

    internal static void Reset()
    {
        if (command is not null) { DebugConsole.Commands.Remove(command); }
        command = null;
        ModelSources.Discover = null;
        ModelSources.ClearRegistrations();
        own = null;
        packageSnapshot = null;
    }

    internal static void RefreshEnabledPackages()
    {
        // The game creates a new hash object after loading and sorting its enabled content.
        // Compare object identity so reloads and model-only packages also invalidate the model caches.
        if (packageSnapshot is not null && !ReferenceEquals(packageSnapshot, ContentPackageManager.EnabledPackages.MergedHash))
        {
            ModelSources.Reload();
        }
    }

    private static void Discover(ModelSources.Builder builder)
    {
        packageSnapshot = ContentPackageManager.EnabledPackages.MergedHash;
        // Prefab attributes first, so a manifest (read with its package below) can correct a content mod's tags.
        foreach (ItemPrefab prefab in ItemPrefab.Prefabs)
        {
            if (Tags(prefab.ConfigElement) is not { } tags) { continue; }
            string origin = $"{prefab.ContentPackage?.Name ?? "?"}: item {prefab.Identifier}";
            builder.ReadItemElement(prefab.Identifier.Value, tags, origin, path => Resolve(prefab.ContentPackage, path));
        }
        foreach (CharacterPrefab prefab in CharacterPrefab.Prefabs)
        {
            if (Tags(prefab.ConfigElement) is not { } tags) { continue; }
            string origin = $"{prefab.ContentPackage?.Name ?? "?"}: character {prefab.Identifier}";
            builder.ReadCreatureElement(prefab.Identifier.Value, tags, origin, path => Resolve(prefab.ContentPackage, path));
        }
        // Sources added later win. The game gives the mod at the TOP of the Mods list the highest priority
        // (PrefabSelector picks the lowest EnabledPackages index), so add the core package, then the regular
        // packages from the bottom of the list up.
        IEnumerable<ContentPackage> lowestPriorityFirst = ContentPackageManager.EnabledPackages.Core is { } core
            ? ContentPackageManager.EnabledPackages.Regular.Reverse().Prepend<ContentPackage>(core)
            : ContentPackageManager.EnabledPackages.Regular.Reverse();
        foreach (ContentPackage package in lowestPriorityFirst)
        {
            if (ReferenceEquals(package, own) || package == ContentPackageManager.VanillaCorePackage) { continue; }
            try { builder.AddMod(package.Name, package.Dir); }
            catch (Exception error) { builder.Problem($"{package.Name}: {error.GetBaseException().Message}"); }
        }
    }

    /// <summary>The element's <c>b3d_*</c> attributes as a <c>&lt;Barotrauma3D&gt;</c> element without the prefix, or null.</summary>
    private static XElement? Tags(ContentXElement? element)
    {
        if (element?.Element is not { } xml) { return null; }
        XAttribute[] tags = xml.Attributes()
            .Where(a => a.Name.LocalName.StartsWith(AttributePrefix, StringComparison.OrdinalIgnoreCase) && a.Name.LocalName.Length > AttributePrefix.Length)
            .Select(a => new XAttribute(a.Name.LocalName[AttributePrefix.Length..].ToLowerInvariant(), a.Value))
            .ToArray();
        return tags.Length == 0 ? null : new XElement("Barotrauma3D", tags);
    }

    private static string? Resolve(ContentPackage? package, string path) =>
        package?.Dir is { Length: > 0 } dir ? ModelSources.ResolvePath(path, dir) : null;

    private static void AddCommand()
    {
        if (command is not null) { return; }
        command = new DebugConsole.Command(CommandName,
            "b3d [extensions|extensions list|extensions problems|reload|missing|models|props|textures [filter]|viewer [model]|target]: Barotrauma 3D model sources, mod models, the model viewer, and what the crosshair is on.",
            args => DebugConsole.NewMessage(Run(args), Color.LightSkyBlue),
            () => [["extensions", "reload", "missing", "models", "props", "textures", "viewer", "target"]]);
        DebugConsole.Commands.Add(command);
    }

    private static readonly HashSet<string> Forwarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "extensions", "reload", "models", "props", "lod", "creatures", "viewer", "target",
    };

    private static string Run(string[] args)
    {
        string text = string.Join(' ', args).Trim().ToLowerInvariant();
        if (text.Length == 0) { return ModelSources.Describe(); }
        if (text == "missing") { return Missing(); }
        // Keeps the filter's case out of the lowered text; works with or without the renderer.
        if (args[0].Equals("textures", StringComparison.OrdinalIgnoreCase))
        {
            return ModelSources.DescribeTextures(args.Length > 1 ? string.Join(' ', args.Skip(1)).Trim() : null);
        }
        if (!Forwarded.Contains(args[0]))
        {
            return $"Unknown b3d command \"{text}\". Try: extensions, extensions list, extensions problems, reload, missing, models, props, textures, viewer, target.";
        }
        // Without the renderer (before a round) the source commands still work.
        if (WorkshopPlugin.Renderer is { } renderer) { return renderer.Command(text); }
        switch (text)
        {
            case "extensions": return ModelSources.Describe();
            case "reload": case "extensions reload": ModelSources.Reload(); return ModelSources.Describe();
            case "extensions problems":
                return ModelSources.Problems is { Count: > 0 } problems ? string.Join(" | ", problems) : "No problems reading the mods' 3D files.";
            default: return "Start a round first; the 3D renderer is not running yet.";
        }
    }

    /// <summary>
    /// Items from enabled mods (not vanilla, not this mod) with neither a GLB nor a prop piece. They still draw, as
    /// extruded sprites; the list is written to the log and summarised in the console.
    /// </summary>
    private static string Missing()
    {
        var missing = new List<(string Package, string Id)>();
        foreach (ItemPrefab prefab in ItemPrefab.Prefabs)
        {
            ContentPackage? package = prefab.ContentPackage;
            if (package is null || package == ContentPackageManager.VanillaCorePackage || ReferenceEquals(package, own)) { continue; }
            string id = prefab.Identifier.Value;
            if (ModelSources.HasItemFile(id) || ModelSources.PropPiece(id) is not null || EntitySprites.HasStockPropMapping(id) ||
                ModelSources.Item(id)?.Sprite == true)
            {
                continue;
            }
            missing.Add((package.Name, id));
        }
        if (missing.Count == 0) { return "Every item from your enabled mods has a 3D model or prop piece."; }
        var summary = new StringBuilder();
        foreach (var group in missing.GroupBy(m => m.Package).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            TestLog.Write($"No 3D model in {group.Key}: {string.Join(", ", group.Select(m => m.Id).Order(StringComparer.OrdinalIgnoreCase))}");
            summary.Append($"{group.Key}: {group.Count()}; ");
        }
        return $"{missing.Count} modded items use their extruded sprite (no GLB or prop piece). {summary}Full list in barotrauma3d-workshop.log.";
    }
}

/// <summary>
/// Model registration for other code mods. Like <see cref="ViewApi"/>, find this type by name at run time
/// (<c>Barotrauma3D.Workshop.ExtensionApi</c>) so you need no build reference. Registrations are kept across
/// <see cref="Reload"/> and win over files and XML. Paths are absolute. Raise <see cref="Version"/> when a member changes
/// or goes away; adding members keeps it. See docs/extending.md.
/// </summary>
public static class ExtensionApi
{
    public const int Version = 1;

    /// <summary>Supply the scalar declared by a mod's Studio schema. Pass null when unloading the provider.</summary>
    public static void SetBehaviorReader(string source, Func<object,float>? reader)
    {
        VisualConstraints.ItemBehavior.Register(source, reader);
        ModelSources.RequestReload();
    }

    /// <summary>Trigger a schema-declared visual event on this item instance.</summary>
    public static void FireBehaviorSignal(Item item, string source) => VisualConstraints.ItemBehavior.Signal(item, source);

    /// <summary>Read an authored target's current additive offset in Blender local axes (metres and radians).</summary>
    public static bool TryGetBehaviorOffset(Item item, string target, out System.Numerics.Vector3 position, out System.Numerics.Vector3 rotation)
    {
        var profile = ModelSources.Behavior(item.Prefab.Identifier.ToString());
        if (profile != null && profile.Evaluate(item, Timing.TotalTimeUnpaused, ModelSources.ReportProblem).TryGetValue(target,out var pose))
        {
            position = pose.Position;
            rotation = pose.Rotation;
            return true;
        }
        position = rotation = System.Numerics.Vector3.Zero;
        return false;
    }

    /// <summary>The manifest version this build reads (<c>&lt;Barotrauma3D version="..."&gt;</c>).</summary>
    public const int ManifestVersion = ModelSources.ManifestVersion;

    /// <summary>
    /// Adds a models folder laid out like this mod's (<c>Characters</c>, <c>Items</c>, <c>Props</c>), searched before the others.
    /// A <c>Textures</c> folder next to it is used for texture overrides.
    /// </summary>
    public static void AddModelFolder(string name, string modelsFolder) =>
        Register(builder =>
        {
            if (Directory.Exists(modelsFolder))
            {
                string models = Path.GetFullPath(modelsFolder);
                string textures = Path.Combine(Path.GetDirectoryName(models.TrimEnd(Path.DirectorySeparatorChar)) ?? models, "Textures");
                builder.Sources.Add(new ModelSources.Source(name, models, Builtin: false, Directory.Exists(textures) ? textures : null));
            }
            else { builder.Problem($"{name}: model folder {modelsFolder} does not exist."); }
        });

    /// <summary>Uses <paramref name="glbPath"/> for the item. <paramref name="offset"/> is in metres: x, y, z (toward the viewer).</summary>
    public static void SetItemModel(string identifier, string glbPath, float scale = 1f, float offsetX = 0f, float offsetY = 0f, float offsetZ = 0f) =>
        Register(builder => builder.AddItem(identifier,
            new ModelSources.ItemEntry(Path.GetFullPath(glbPath), scale, new Vector3(offsetX, offsetY, offsetZ), Sprite: false, "ExtensionApi")));

    /// <summary>Keeps (true) or drops (false) the item's flat sprite instead of a 3D model.</summary>
    public static void SetItemUsesSprite(string identifier, bool sprite) =>
        Register(builder => builder.AddItem(identifier,
            (builder.Items.GetValueOrDefault(identifier) ?? new ModelSources.ItemEntry(null, 1f, Vector3.Zero, null, "ExtensionApi")) with { Sprite = sprite }));

    /// <summary>Draws the item with a prop piece (a mesh object name in a Props GLB) instead of its sprite.</summary>
    public static void SetPropPiece(string itemIdentifier, string pieceName) =>
        Register(builder => builder.AddProp(itemIdentifier, pieceName, "ExtensionApi"));

    /// <summary>Uses <paramref name="glbPath"/> (built like <c>Characters/Creatures</c>) for a creature species.</summary>
    public static void SetCreatureModel(string species, string glbPath) =>
        Register(builder => builder.AddCreature(species, Path.GetFullPath(glbPath), "ExtensionApi"));

    /// <summary>
    /// Replaces the base-colour image of one material of a model (<paramref name="material"/> null: every material).
    /// <paramref name="model"/> is a key shown by <c>b3d textures</c>, such as <c>Items/crowbar</c> or
    /// <c>Characters/Human_Male</c>. <paramref name="pngPath"/> may be null to tint the embedded image only.
    /// Tint components multiply the colour (1 keeps it); pass all three or none.
    /// </summary>
    public static void SetTexture(string model, string? material, string? pngPath, float tintR = 1f, float tintG = 1f, float tintB = 1f) =>
        Register(builder =>
        {
            string? path = pngPath is null ? null : Path.GetFullPath(pngPath);
            if (path is not null && !File.Exists(path)) { builder.Problem($"ExtensionApi: texture {pngPath} for {model} does not exist."); path = null; }
            Vector3? tint = tintR == 1f && tintG == 1f && tintB == 1f ? null : new Vector3(tintR, tintG, tintB);
            if (path is null && tint is null) { return; }
            builder.AddTexture(model, material, new ModelSources.TextureEntry(path, tint, "ExtensionApi"));
        });

    /// <summary>A default for a render setting (as in Mod Settings); the player's own value wins once they change it.</summary>
    public static void SetSettingDefault(string settingName, float value) =>
        Register(builder => builder.Settings[settingName] = (value, "ExtensionApi"));

    /// <summary>Rescans the mods and drops loaded models; they load again on the next 3D frame. Registrations reload on their own.</summary>
    public static void Reload() => ModelSources.Reload();

    /// <summary>The item has a model from any source: a GLB, a prop mapping, or one of this mod's prop pieces.</summary>
    public static bool HasItemModel(string identifier) =>
        ModelSources.HasItemFile(identifier) || ModelSources.PropPiece(identifier) is not null || EntitySprites.HasStockPropMapping(identifier);

    /// <summary>Raised after every reload (on the thread that called it), once the new sources are in place.</summary>
    public static event Action? Reloaded
    {
        add => ModelSources.Changed += value;
        remove => ModelSources.Changed -= value;
    }

    /// <summary>Lines describing every source and mod entry, for a mod's own diagnostics.</summary>
    public static IReadOnlyList<string> Describe() =>
        [ModelSources.Describe(), .. ModelSources.Sources.Select(s => $"source {s.Name}: {s.Models}"), .. ModelSources.DescribeEntries(), .. ModelSources.Problems];

    private static void Register(Action<ModelSources.Builder> registration)
    {
        ModelSources.Register(registration);
        ModelSources.RequestReload();
    }
}
