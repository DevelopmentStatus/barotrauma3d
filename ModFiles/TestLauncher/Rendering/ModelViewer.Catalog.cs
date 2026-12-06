using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>What the model viewer can show, and loading one entry into GPU buffers.</summary>
internal sealed partial class ModelViewer
{
    /// <summary>One row of the list: a GLB file, or a game item prefab drawn the way the 3D view draws it.</summary>
    private sealed record Entry(string Category, string Label, string? Path, object? Prefab, string Search)
    {
        internal bool IsCreature => Category == "Creatures";
    }

    /// <summary>Triangles of one material, expanded to a plain triangle list.</summary>
    private sealed class Part(VertexBuffer vertices, int triangles) : IDisposable
    {
        internal VertexBuffer Vertices { get; } = vertices;
        internal int Triangles { get; } = triangles;
        internal Texture2D? Texture { get; init; }
        internal Vector4 Colour { get; init; } = Vector4.One;
        internal bool Cutout { get; init; }
        internal bool Blend { get; init; }
        internal bool Emissive { get; init; }
        /// <summary>The image has premultiplied alpha (the game's sprite sheets); GLB images do not.</summary>
        internal bool Premultiplied { get; init; }
        /// <summary>Index into <see cref="Shown.Pieces"/>.</summary>
        internal int Piece { get; init; }
        public void Dispose() => Vertices.Dispose();
    }

    private sealed class Level(int number, List<Part> parts)
    {
        internal int Number { get; } = number;
        internal List<Part> Parts { get; } = parts;
        internal int Triangles { get; } = parts.Sum(p => p.Triangles);
    }

    /// <summary>The loaded entry: its levels of detail (one unless a creature has LOD files) and pieces.</summary>
    private sealed class Shown : IDisposable
    {
        internal required Entry Entry { get; init; }
        internal required List<Level> Levels { get; init; }
        /// <summary>Mesh names of an unskinned multi-mesh file (a prop group); empty when the file is shown whole.</summary>
        internal required string[] Pieces { get; init; }
        /// <summary>Bounds of each piece (level 0), then of everything at the end.</summary>
        internal required BoundingBox[] Bounds { get; init; }
        internal required string Source { get; init; }
        internal List<IDisposable> Owned { get; } = [];

        public void Dispose()
        {
            foreach (Level level in Levels) { foreach (Part part in level.Parts) { part.Dispose(); } }
            foreach (IDisposable owned in Owned) { owned.Dispose(); }
        }
    }

    private static readonly Regex LodFile = new(@"_LOD\d+\.glb$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] CategoryOrder = ["Characters", "Creatures", "Outfits", "Headgear", "Hair & faces", "Items", "Items (game)", "Props", "Ship"];

    private List<Entry> BuildCatalog()
    {
        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModelSources.Source source in ModelSources.Sources)
        {
            if (!Directory.Exists(source.Models)) { continue; }
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(source.Models, "*.glb", SearchOption.AllDirectories).ToList(); }
            catch (Exception error)
            {
                TestLog.Write($"Model viewer could not list {source.Models}. {error.GetBaseException().Message}");
                continue;
            }
            foreach (string file in files)
            {
                if (LodFile.IsMatch(file) || !seen.Add(Path.GetFullPath(file))) { continue; }
                string relative = Path.GetRelativePath(source.Models, file).Replace('\\', '/');
                string category = CategoryOf(relative);
                if (!source.Builtin) { category = $"{source.Name}: {category}"; }
                string label = Path.GetFileNameWithoutExtension(file);
                string folder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
                // A file in a subfolder gets the folder (Bunks/BunkMilitary); a file in its own folder (Items/x/x.glb,
                // Creatures/x/x.glb) or at the top of its category does not.
                string[] folders = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string parent = folders.LastOrDefault() ?? "";
                int top = CategoryOf(relative) is "Characters" ? 1 : folders.Length > 0 && folders[0].Equals("Characters", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                if (folders.Length > top && !parent.Equals(label, StringComparison.OrdinalIgnoreCase) &&
                    category is not ("Outfits" or "Headgear" or "Hair & faces"))
                {
                    label = $"{parent}/{label}";
                }
                entries.Add(new Entry(category, label, file, null, $"{category} {relative}".ToLowerInvariant()));
            }
        }
        try { AddGameItems(entries); }
        catch (Exception error) { TestLog.Write($"Model viewer could not list the game's items. {error.GetBaseException().Message}"); }

        return entries
            .OrderBy(e => Array.IndexOf(CategoryOrder, e.Category) is var i and >= 0 ? i : CategoryOrder.Length)
            .ThenBy(e => e.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string CategoryOf(string relative)
    {
        string[] parts = relative.Split('/');
        string top = parts[0];
        if (!top.Equals("Characters", StringComparison.OrdinalIgnoreCase)) { return parts.Length > 1 ? top : "Other"; }
        string sub = parts.Length > 2 ? parts[1] : "";
        return sub.ToLowerInvariant() switch
        {
            "creatures" => "Creatures",
            "outfits" => "Outfits",
            "headgear" or "headgearref" => "Headgear",
            var s when s.StartsWith("hair", StringComparison.Ordinal) || s.StartsWith("beard", StringComparison.Ordinal) ||
                s.StartsWith("faceattachment", StringComparison.Ordinal) => "Hair & faces",
            _ => "Characters",
        };
    }

    private Func<object?, object?>? prefabSprite;
    private Func<object?, float>? prefabScale;
    private Func<object?, Texture2D?>? spriteTexture;
    private Func<object?, Rectangle>? spriteSource;
    private Func<object?, Vector2>? spriteOrigin;

    /// <summary>Every item prefab with a sprite: shown as its fitted GLB, else as the extruded sprite the 3D view falls back to.</summary>
    private void AddGameItems(List<Entry> entries)
    {
        Type prefabType = game.GetType("Barotrauma.ItemPrefab", throwOnError: true)!;
        Type spriteType = game.GetType("Barotrauma.Sprite", throwOnError: true)!;
        object? collection = AccessTools.Field(prefabType, "Prefabs")?.GetValue(null) ?? AccessTools.Property(prefabType, "Prefabs")?.GetValue(null);
        if (collection is not IEnumerable prefabs) { return; }
        Func<object?, object?> identifier = PlantMesh.Bind<object?>(prefabType, "Identifier");
        prefabSprite = PlantMesh.Bind<object?>(prefabType, "Sprite");
        prefabScale = PlantMesh.Bind<float>(prefabType, "Scale");
        spriteTexture = PlantMesh.Bind<Texture2D?>(spriteType, "Texture");
        spriteSource = PlantMesh.Bind<Rectangle>(spriteType, "SourceRect");
        spriteOrigin = PlantMesh.Bind<Vector2>(spriteType, "Origin");
        int count = 0;
        foreach (object prefab in prefabs)
        {
            if (prefabSprite(prefab) is null || identifier(prefab)?.ToString() is not { Length: > 0 } id) { continue; }
            string kind = ItemModels.UsesToolSprite(id) ? "tool sprite" : ModelSources.HasItemFile(id) ? "model" : "sprite";
            entries.Add(new Entry("Items (game)", $"{id}  [{kind}]", null, prefab, $"items game {id} {kind}".ToLowerInvariant()));
            count++;
        }
        TestLog.Write($"Model viewer: {count} game items listed.");
    }

    private Shown Load(GraphicsDevice graphics, Entry entry)
    {
        if (entry.Prefab is { } prefab) { return LoadItem(graphics, entry, prefab); }
        string path = entry.Path!;
        var models = new List<(GlbModel Model, int Number)>();
        try
        {
            holes.Clear();
            GlbModel main = GlbModel.Load(graphics, path);
            models.Add((main, 0));
            if (main.JointNames.Length > 0)
            {
                for (int n = 1; n <= 3; n++)
                {
                    string lod = Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)}_LOD{n}.glb");
                    if (!File.Exists(lod)) { continue; }
                    GlbModel model = GlbModel.Load(graphics, lod);
                    // The game skips levels whose rig differs (CharacterModels.LoadLevels); so does the viewer.
                    if (!model.JointNames.SequenceEqual(main.JointNames)) { model.Dispose(); break; }
                    models.Add((model, n));
                }
            }
        }
        catch
        {
            foreach ((GlbModel model, _) in models) { model.Dispose(); }
            throw;
        }

        GlbModel lod0 = models[0].Model;
        bool split = lod0.JointNames.Length == 0 && lod0.Meshes.Count > 1;
        string[] pieces = split ? lod0.Meshes.Select((m, i) => m.Name.Length > 0 ? m.Name : $"piece {i + 1}").ToArray() : [];
        var levels = new List<Level>();
        foreach ((GlbModel model, int number) in models)
        {
            var parts = new List<Part>();
            for (int m = 0; m < model.Meshes.Count; m++)
            {
                GlbModel.Mesh mesh = model.Meshes[m];
                // Lower levels are exported without images: they share level 0's atlas for the same limb.
                Texture2D? limbTexture = number == 0 ? null : lod0.Meshes.FirstOrDefault(l => l.Limb == mesh.Limb)?
                    .Primitives.Select(p => p.Texture).FirstOrDefault(t => t is not null);
                foreach (GlbModel.Primitive primitive in mesh.Primitives)
                {
                    if (BuildPart(graphics, primitive, primitive.Texture ?? limbTexture, split ? m : 0) is { } part) { parts.Add(part); }
                }
            }
            levels.Add(new Level(number, parts));
        }
        var shown = new Shown
        {
            Entry = entry, Levels = levels, Pieces = pieces, Bounds = PieceBounds(lod0, split),
            Source = $"{path}{(models.Count > 1 ? $" (+ {string.Join(", ", models.Skip(1).Select(m => $"LOD{m.Number}"))})" : "")}",
        };
        shown.Owned.AddRange(models.Select(m => m.Model));
        return shown;
    }

    private static BoundingBox[] PieceBounds(GlbModel model, bool split)
    {
        var all = new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));
        var result = new List<BoundingBox>();
        foreach (GlbModel.Mesh mesh in model.Meshes)
        {
            var box = new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (GlbModel.Primitive primitive in mesh.Primitives)
            {
                foreach (Vector3 p in primitive.Positions)
                {
                    box.Min = Vector3.Min(box.Min, p);
                    box.Max = Vector3.Max(box.Max, p);
                }
            }
            if (split) { result.Add(Valid(box)); }
            all = new BoundingBox(Vector3.Min(all.Min, box.Min), Vector3.Max(all.Max, box.Max));
        }
        result.Add(Valid(all));
        return result.ToArray();

        static BoundingBox Valid(BoundingBox box) => box.Min.X <= box.Max.X ? box : new BoundingBox(-Vector3.One * 0.5f, Vector3.One * 0.5f);
    }

    private static Part? BuildPart(GraphicsDevice graphics, GlbModel.Primitive primitive, Texture2D? texture, int piece)
    {
        int[] indices = primitive.Indices;
        int triangles = indices.Length / 3;
        if (triangles == 0) { return null; }
        var vertices = new VertexPositionNormalTexture[triangles * 3];
        for (int t = 0; t < triangles; t++)
        {
            int a = indices[3 * t], b = indices[3 * t + 1], c = indices[3 * t + 2];
            if ((uint)a >= primitive.Positions.Length || (uint)b >= primitive.Positions.Length || (uint)c >= primitive.Positions.Length) { continue; }
            Vector3 face = Vector3.Cross(primitive.Positions[b] - primitive.Positions[a], primitive.Positions[c] - primitive.Positions[a]);
            if (face.LengthSquared() > 0f) { face.Normalize(); }
            for (int k = 0; k < 3; k++)
            {
                int i = indices[3 * t + k];
                Vector3 normal = primitive.Normals[i];
                vertices[3 * t + k] = new VertexPositionNormalTexture(primitive.Positions[i],
                    normal.LengthSquared() > 0.0001f ? Vector3.Normalize(normal) : face, primitive.Uvs[i]);
            }
        }
        var buffer = new VertexBuffer(graphics, VertexPositionNormalTexture.VertexDeclaration, vertices.Length, BufferUsage.WriteOnly);
        buffer.SetData(vertices);
        return new Part(buffer, triangles)
        {
            Texture = texture, Colour = primitive.BaseColor.ToVector4(), Piece = piece, Emissive = primitive.Emissive,
            Cutout = primitive.Mode == GlbModel.AlphaMode.Mask || texture is not null && primitive.Mode == GlbModel.AlphaMode.Opaque && HasHoles(texture),
            Blend = primitive.Mode == GlbModel.AlphaMode.Blend,
        };
    }

    private static readonly Dictionary<Texture2D, bool> holes = new(ReferenceEqualityComparer.Instance);

    /// <summary>Opaque materials whose image still has cut-out texels (character atlases): drawn with the alpha test, as in game.</summary>
    private static bool HasHoles(Texture2D texture)
    {
        if (holes.TryGetValue(texture, out bool known)) { return known; }
        bool found = false;
        try { found = TextureCompression.ReadColors(texture)?.Any(c => c.A < 128) == true; }
        catch (Exception) { found = true; }
        return holes[texture] = found;
    }

    /// <summary>A game item: its GLB fitted to the sprite (as held and placed items are), else the extruded sprite.</summary>
    private Shown LoadItem(GraphicsDevice graphics, Entry entry, object prefab)
    {
        object sprite = prefabSprite!(prefab) ?? throw new InvalidDataException("The item has no sprite.");
        Texture2D texture = spriteTexture!(sprite) ?? throw new InvalidDataException("The item's sprite texture is not loaded.");
        Rectangle source = spriteSource!(sprite);
        Vector2 origin = spriteOrigin!(sprite);
        float metresPerPixel = prefabScale!(prefab) / displayUnitsPerMetre;
        string id = entry.Label.Split(' ')[0];
        itemModels ??= new ItemModels(graphics);
        ItemMesh mesh = itemModels.Get(id, texture, source, origin, metresPerPixel) ??
            ItemMesh.Get(texture, source, origin, metresPerPixel) ??
            throw new InvalidDataException("No mesh could be built from the item's sprite.");

        var vertices = mesh.Triangles.Select(v => new VertexPositionNormalTexture(v.Position, v.Normal, v.Uv)).ToArray();
        var parts = new List<Part>();
        int glass = Math.Clamp(mesh.GlassFrom, 0, vertices.Length);
        glass -= glass % 3;
        bool premultiplied = mesh.Source != ItemMesh.MeshSource.Glb;
        void Add(int from, int count, bool blend)
        {
            if (count < 3) { return; }
            var buffer = new VertexBuffer(graphics, VertexPositionNormalTexture.VertexDeclaration, count, BufferUsage.WriteOnly);
            buffer.SetData(vertices, from, count);
            parts.Add(new Part(buffer, count / 3) { Texture = mesh.Texture, Cutout = !blend, Blend = blend, Premultiplied = premultiplied });
        }
        Add(0, glass, false);
        Add(glass, vertices.Length - glass, true);
        string kind = mesh.Source switch
        {
            ItemMesh.MeshSource.Glb => "GLB fitted to the sprite",
            ItemMesh.MeshSource.Extruded => "fallback: extruded sprite",
            _ => "fallback: stacked sprite slices",
        };
        return new Shown
        {
            Entry = entry, Levels = [new Level(0, parts)], Pieces = [], Bounds = [new BoundingBox(mesh.Min, mesh.Max)],
            Source = $"{kind} ({texture.Name ?? "sprite sheet"} {source.Width}x{source.Height} px)",
        };
    }
}
