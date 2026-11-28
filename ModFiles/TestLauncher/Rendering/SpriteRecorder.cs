using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

/// <summary>One stock sprite draw, in the 2D world space vanilla draws in (Y pointing down).</summary>
internal readonly record struct RecordedDraw(
    Texture2D Texture, Rectangle Source, Vector2 Position, Vector2 Origin, Vector2 Scale,
    float Rotation, SpriteEffects Effects, Color Color, float Depth);

/// <summary>
/// Captures the draws vanilla code issues to one private <see cref="SpriteBatch"/>. Calling the stock
/// <c>Item.Draw</c> with that batch yields every layer the 2D view would draw for the item: the active,
/// broken or contained sprite, animated decorative sprites, upgrade sprites, lit lamp sprites and other
/// component draws. Draws to any other batch run unchanged.
/// </summary>
internal static class SpriteRecorder
{
    private static bool installed;

    /// <summary>The batch being recorded. Null outside a recording, so no other draw is intercepted.</summary>
    internal static SpriteBatch? Target { get; set; }

    internal static List<RecordedDraw> Draws { get; } = [];

    /// <summary>Draws the recorder could not represent as a quad, such as deformable vertex meshes.</summary>
    internal static int Unsupported { get; set; }

    internal static void Install()
    {
        if (installed) { return; }
        var harmony = new Harmony("barotrauma3d.sprite-recorder");
        Type batch = typeof(SpriteBatch);
        void Hook(string prefix, params Type[] parameters)
        {
            var original = AccessTools.DeclaredMethod(batch, "Draw", parameters)
                ?? throw new MissingMethodException(batch.FullName, $"Draw({string.Join(", ", parameters.Select(p => p.Name))})");
            harmony.Patch(original, prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(SpriteRecorder), prefix)));
        }
        Hook(nameof(Full), typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float),
            typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float));
        Hook(nameof(Uniform), typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float),
            typeof(Vector2), typeof(float), typeof(SpriteEffects), typeof(float));
        Hook(nameof(Destination), typeof(Texture2D), typeof(Rectangle), typeof(Rectangle?), typeof(Color), typeof(float),
            typeof(Vector2), typeof(SpriteEffects), typeof(float));
        Hook(nameof(PositionSource), typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color));
        Hook(nameof(DestinationSource), typeof(Texture2D), typeof(Rectangle), typeof(Rectangle?), typeof(Color));
        Hook(nameof(PositionOnly), typeof(Texture2D), typeof(Vector2), typeof(Color));
        Hook(nameof(DestinationOnly), typeof(Texture2D), typeof(Rectangle), typeof(Color));
        Hook(nameof(Vertices), typeof(Texture2D), typeof(VertexPositionColorTexture[]), typeof(float), typeof(int?));
        installed = true;
    }

    private static bool Suppress(SpriteBatch instance) => ReferenceEquals(instance, Target);
    private static bool Capturing(SpriteBatch instance) => Suppress(instance) ||
        TextureAudit.DrawingStock is { Entity: not null };

    private static void Record(RecordedDraw draw)
    {
        if (TextureAudit.DrawingStock is not null) { TextureAudit.Stock(draw); }
        else { Draws.Add(draw); }
    }

    internal static void Reset()
    {
        installed = false;
        Target = null;
        Draws.Clear();
        Unsupported = 0;
    }

    private static void Add(Texture2D? texture, Vector2 position, Rectangle? source, Color color, float rotation,
        Vector2 origin, Vector2 scale, SpriteEffects effects, float depth)
    {
        if (texture is null || texture.IsDisposed) { return; }
        Rectangle region = source ?? texture.Bounds;
        if (region.Width == 0 || region.Height == 0) { return; }
        Record(new RecordedDraw(texture, region, position, origin, scale, rotation, effects, color, depth));
    }

    private static void AddDestination(Texture2D? texture, Rectangle destination, Rectangle? source, Color color,
        float rotation, Vector2 origin, SpriteEffects effects, float depth)
    {
        if (texture is null || texture.IsDisposed) { return; }
        Rectangle region = source ?? texture.Bounds;
        if (region.Width == 0 || region.Height == 0) { return; }
        var scale = new Vector2(destination.Width / (float)region.Width, destination.Height / (float)region.Height);
        Record(new RecordedDraw(texture, region, destination.Location.ToVector2(), origin, scale, rotation, effects, color, depth));
    }

    private static bool Full(SpriteBatch __instance, Texture2D __0, Vector2 __1, Rectangle? __2, Color __3, float __4,
        Vector2 __5, Vector2 __6, SpriteEffects __7, float __8)
    {
        if (!Capturing(__instance)) { return true; }
        Add(__0, __1, __2, __3, __4, __5, __6, __7, __8);
        return !Suppress(__instance);
    }

    private static bool Uniform(SpriteBatch __instance, Texture2D __0, Vector2 __1, Rectangle? __2, Color __3, float __4,
        Vector2 __5, float __6, SpriteEffects __7, float __8)
    {
        if (!Capturing(__instance)) { return true; }
        Add(__0, __1, __2, __3, __4, __5, new Vector2(__6), __7, __8);
        return !Suppress(__instance);
    }

    private static bool Destination(SpriteBatch __instance, Texture2D __0, Rectangle __1, Rectangle? __2, Color __3, float __4,
        Vector2 __5, SpriteEffects __6, float __7)
    {
        if (!Capturing(__instance)) { return true; }
        AddDestination(__0, __1, __2, __3, __4, __5, __6, __7);
        return !Suppress(__instance);
    }

    private static bool PositionSource(SpriteBatch __instance, Texture2D __0, Vector2 __1, Rectangle? __2, Color __3)
    {
        if (!Capturing(__instance)) { return true; }
        Add(__0, __1, __2, __3, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f);
        return !Suppress(__instance);
    }

    private static bool DestinationSource(SpriteBatch __instance, Texture2D __0, Rectangle __1, Rectangle? __2, Color __3)
    {
        if (!Capturing(__instance)) { return true; }
        AddDestination(__0, __1, __2, __3, 0f, Vector2.Zero, SpriteEffects.None, 0f);
        return !Suppress(__instance);
    }

    private static bool PositionOnly(SpriteBatch __instance, Texture2D __0, Vector2 __1, Color __2)
    {
        if (!Capturing(__instance)) { return true; }
        Add(__0, __1, null, __2, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f);
        return !Suppress(__instance);
    }

    private static bool DestinationOnly(SpriteBatch __instance, Texture2D __0, Rectangle __1, Color __2)
    {
        if (!Capturing(__instance)) { return true; }
        AddDestination(__0, __1, null, __2, 0f, Vector2.Zero, SpriteEffects.None, 0f);
        return !Suppress(__instance);
    }

    /// <summary>
    /// Raw vertex quads drawn to the recording batch (the stock wire sections), in the same 2D world space as
    /// <see cref="Draws"/>. Only collected while <see cref="CollectVertices"/> is set; ordinary recordings skip them.
    /// </summary>
    internal static List<(Texture2D Texture, VertexPositionColorTexture[] Vertices)> VertexDraws { get; } = [];
    internal static bool CollectVertices { get; set; }

    private static bool Vertices(SpriteBatch __instance, Texture2D __0, VertexPositionColorTexture[] __1)
    {
        if (!Capturing(__instance)) { return true; }
        if (CollectVertices && Suppress(__instance) && __0 is { IsDisposed: false } && __1 is { Length: 4 })
        {
            VertexDraws.Add((__0, (VertexPositionColorTexture[])__1.Clone()));
            return false;
        }
        if (__0 is not null)
        {
            (TextureAudit.DrawingStock ?? TextureAudit.Drawing3D)?.StockMeshTexture(__0);
        }
        if (TextureAudit.DrawingStock is { } audit) { audit.UnsupportedStockDraws++; }
        else { Unsupported++; }
        return !Suppress(__instance);
    }
}
