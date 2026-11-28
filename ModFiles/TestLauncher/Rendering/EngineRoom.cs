using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma3D.Rendering;

internal sealed class EngineRoom : IDisposable
{
    private const float HalfDepth = 1.45f;
    private const float DoorHalfWidth = 1.02f;
    private const float ThresholdLength = 1.20f;

    private readonly EngineRoomAssets assets;
    private readonly List<Section> sections = [];
    private readonly float doorBottom;
    private readonly float doorTop;
    private readonly Vector3 cratePosition;
    private MeshBuffers? doorMesh;
    private MeshBuffers? crateMesh;
    private bool cameraInRoom;

    internal Vector2 Origin => new(assets.Bounds.Left, assets.Bounds.Bottom);

    internal EngineRoom(GraphicsDevice graphics, EngineRoomAssets assets)
    {
        this.assets = assets;
        float width = assets.Bounds.Width;
        float height = assets.Bounds.Height;
        doorBottom = Math.Clamp(assets.Opening.Bottom - assets.Bounds.Bottom, 0f, height);
        doorTop = Math.Clamp(assets.Opening.Top - assets.Bounds.Bottom, 0f, height);
        cratePosition = new Vector3(1.35f, 0.01f, 0.80f);
        if (doorTop - doorBottom < 1.4f)
        {
            throw new InvalidOperationException("The engine-room gap is too small for the selected doorway.");
        }

        var geometry = new Dictionary<Material, SurfaceMesh>();
        var wall = new Material(assets.Wall.Texture, new Vector3(0.83f, 0.75f, 0.66f));
        var floor = new Material(assets.Trim.Texture, new Vector3(0.73f, 0.71f, 0.67f));
        var ceiling = new Material(assets.Trim.Texture, new Vector3(0.60f, 0.64f, 0.66f));
        var trim = new Material(assets.Trim.Texture, new Vector3(0.87f, 0.79f, 0.65f));

        void Surface(Material material, RoomSprite sprite, Vector3 corner, Vector3 across, Vector3 up,
            float tileWidth, float tileHeight, bool mirror = false)
        {
            if (!geometry.TryGetValue(material, out SurfaceMesh? mesh))
            {
                mesh = new SurfaceMesh();
                geometry.Add(material, mesh);
            }
            mesh.Add(sprite, corner, across, up, tileWidth, tileHeight, mirror);
        }

        Vector3 xSpan = new(width, 0, 0);
        Vector3 heightSpan = new(0, height, 0);
        Vector3 zSpan = new(0, 0, 2 * HalfDepth);
        Surface(floor, assets.Trim, new(0, 0, -HalfDepth), xSpan, zSpan, 1.65f, 0.72f);
        Surface(ceiling, assets.Trim, new(0, height, -HalfDepth), xSpan, zSpan, 1.65f, 0.72f);
        Surface(wall, assets.Wall, new(0, 0, -HalfDepth), xSpan, heightSpan, 1.92f, height);
        Surface(wall, assets.Wall, new(0, 0, HalfDepth), xSpan, heightSpan, 1.92f, height, mirror: true);
        Surface(wall, assets.Wall, new(0, 0, -HalfDepth), zSpan, heightSpan, 1.45f, height);

        // Cut the live gap out of the forward end wall. Keep the remaining wall and lintel.
        EndStrip(-HalfDepth, -DoorHalfWidth, 0f, height);
        EndStrip(DoorHalfWidth, HalfDepth, 0f, height);
        EndStrip(-DoorHalfWidth, DoorHalfWidth, doorTop, height);
        EndStrip(-DoorHalfWidth, DoorHalfWidth, 0f, doorBottom);

        foreach (float sign in new[] { -1f, 1f })
        {
            float z = sign * (HalfDepth - 0.006f);
            Surface(trim, assets.Trim, new(0, 0.01f, z), xSpan, new(0, 0.30f, 0), 1.65f, 0.30f, sign > 0);
            Surface(trim, assets.Trim, new(0, height - 0.34f, z), xSpan, new(0, 0.34f, 0), 1.65f, 0.34f, sign > 0);
            Surface(trim, assets.Trim, new(width - 0.02f, doorBottom, sign * DoorHalfWidth),
                new(ThresholdLength, 0, 0), new(0, doorTop - doorBottom, 0), 0.62f, 1.80f, sign > 0);
        }
        Surface(floor, assets.Trim, new(width - 0.02f, doorBottom, -DoorHalfWidth),
            new(ThresholdLength, 0, 0), new(0, 0, 2 * DoorHalfWidth), 0.62f, 0.68f);
        Surface(ceiling, assets.Trim, new(width - 0.02f, doorTop, -DoorHalfWidth),
            new(ThresholdLength, 0, 0), new(0, 0, 2 * DoorHalfWidth), 0.62f, 0.68f);

        foreach ((RoomRect rect, RoomSprite sprite) in assets.Furniture)
        {
            Vector3 start = new(rect.Left - assets.Bounds.Left, Math.Max(0.01f, rect.Bottom - assets.Bounds.Bottom), -HalfDepth + 0.04f);
            Surface(new Material(sprite.Texture, Vector3.One, Transparent: true), sprite,
                start, new(rect.Width, 0, 0), new(0, rect.Height, 0), rect.Width, rect.Height);
        }

        try
        {
            foreach ((Material material, SurfaceMesh mesh) in geometry)
            {
                sections.Add(new Section(material, mesh.Upload(graphics)));
            }
            var door = new SurfaceMesh();
            door.Add(assets.Door, new(width - 0.015f, 0, -DoorHalfWidth), new(0, 0, 2 * DoorHalfWidth),
                Vector3.Up, 2 * DoorHalfWidth, 1f);
            doorMesh = door.Upload(graphics);
            var crate = new SurfaceMesh();
            crate.Add(assets.Crate, new(-0.37f, 0, 0), new(0.74f, 0, 0), new(0, 0.60f, 0), 0.74f, 0.60f);
            crateMesh = crate.Upload(graphics);
        }
        catch
        {
            Dispose();
            throw;
        }

        void EndStrip(float zMin, float zMax, float yMin, float yMax)
        {
            if (yMax <= yMin) { return; }
            Surface(wall, assets.Wall, new(width, yMin, zMin), new(0, 0, zMax - zMin),
                new(0, yMax - yMin, 0), 1.06f, height);
        }
    }

    internal bool Contains(Vector2 local)
    {
        cameraInRoom = local.X >= 0.02f && local.X <= assets.Bounds.Width + ThresholdLength - 0.08f &&
            local.Y > 0.02f && local.Y < assets.Bounds.Height - 0.02f;
        return cameraInRoom;
    }

    internal string Describe() => FormattableString.Invariant(
        $"Humpback engine room: {assets.Bounds.Width:F2} × {assets.Bounds.Height:F2} m; visual depth {2 * HalfDepth:F2} m; forward gap {doorTop - doorBottom:F2} m high; door {assets.DoorFraction():P0} open; camera {(cameraInRoom ? "inside" : "outside")}; {assets.Furniture.Length} fixed furniture planes.");

    internal void Draw(GraphicsDevice graphics, BasicEffect effect, Vector3 camera)
    {
        foreach (Section batch in sections.Where(section => !section.Material.Transparent))
        {
            DrawSection(batch.Mesh, batch.Material, Matrix.Identity);
        }

        float height = (doorTop - doorBottom) * (1f - assets.DoorFraction());
        if (height > 0.008f)
        {
            DrawSection(doorMesh!, new Material(assets.Door.Texture, new Vector3(0.90f), Transparent: true),
                Matrix.CreateScale(1, height, 1) * Matrix.CreateTranslation(0, doorTop - height, 0));
        }
        foreach (Section batch in sections.Where(section => section.Material.Transparent))
        {
            DrawSection(batch.Mesh, batch.Material, Matrix.Identity);
        }

        Vector3 toCamera = camera - cratePosition;
        Matrix faceCamera = Matrix.CreateRotationY(MathF.Atan2(toCamera.X, toCamera.Z)) * Matrix.CreateTranslation(cratePosition);
        DrawSection(crateMesh!, new Material(assets.Crate.Texture, Vector3.One, Transparent: true), faceCamera);

        void DrawSection(MeshBuffers mesh, Material material, Matrix world)
        {
            graphics.BlendState = material.Transparent ? BlendState.NonPremultiplied : BlendState.Opaque;
            graphics.DepthStencilState = material.Transparent ? DepthStencilState.DepthRead : DepthStencilState.Default;
            graphics.SamplerStates[0] = SamplerState.LinearClamp;
            effect.World = world;
            effect.Texture = material.Texture;
            effect.DiffuseColor = material.Tint;
            mesh.Draw(graphics, effect);
        }
    }

    public void Dispose()
    {
        foreach (Section section in sections) { section.Mesh.Dispose(); }
        sections.Clear();
        doorMesh?.Dispose();
        crateMesh?.Dispose();
    }

    private readonly record struct Material(Texture2D Texture, Vector3 Tint, bool Transparent = false);
    private readonly record struct Section(Material Material, MeshBuffers Mesh);
}
