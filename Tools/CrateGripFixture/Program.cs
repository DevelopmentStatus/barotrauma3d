using System.Numerics;
using System.Text;
using Barotrauma3D.VisualConstraints;

const float Tolerance = 0.00001f;
string xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "metalcrate.xml"));
var stock = Read(xml);
GripAttachment left = stock.Left ?? throw new InvalidDataException("Expected a left palm.");
GripAttachment right = stock.Right ?? throw new InvalidDataException("Expected a right palm.");
if (left.Position.X >= 0 || right.Position.X <= 0 || left.Rotation.HasValue || right.Rotation.HasValue)
{
    throw new InvalidDataException("The stock fixture must place both palms on the corresponding handles and keep Classic orientation.");
}
Vector3 scale = new(0.6f, 0.45f, 0.43f), offset = new(0.01f, 0.025f, -0.02f);
Matrix4x4 world = Matrix4x4.CreateRotationY(MathF.PI / 2f) * Matrix4x4.CreateTranslation(2f, 3f, 4f);
Vector3 leftWorld = Vector3.Transform(left.Fit(scale, offset), world);
Vector3 rightWorld = Vector3.Transform(right.Fit(scale, offset), world);
AssertNear(leftWorld, new Vector3(1.98f, 3.0385f, 4.523527f));
AssertNear(rightWorld, new Vector3(1.98f, 3.0385f, 3.456473f));

var onePalm = Read("""
    <ItemPose schemaVersion="1">
      <VirtualAttachment id="palm" parent="ItemRoot" position="1,0,0" rotation="0,0,0.70710678,0.70710678" />
      <TwoBoneIKConstraint chain="character:arm_r" goal="item:palm" />
    </ItemPose>
    """);
if (onePalm.Left is not null || onePalm.Right?.Rotation is not { } rotation)
{
    throw new InvalidDataException("A one-palm profile should leave the other hand on Classic.");
}
AssertNear(Vector3.Transform(Vector3.UnitX, rotation), Vector3.UnitY);

Reject(xml.Replace("item:RightHandIK", "item:missing", StringComparison.Ordinal));
Reject(xml.Replace("character:arm_r", "character:arm_l", StringComparison.Ordinal));
Reject(xml.Replace("0.8892113,0.03,0", "Infinity,0,0", StringComparison.Ordinal));
Reject(xml.Replace("position=\"0.8892113", "rotation=\"0,0,0,0\" position=\"0.8892113", StringComparison.Ordinal));
Reject(xml.Replace("schemaVersion=\"1\"", "schemaVersion=\"2\"", StringComparison.Ordinal));
if (!HeldGripProfile.SupportsCrate("metalcrate") || !HeldGripProfile.SupportsCrate("SecureMetalCrate") ||
    HeldGripProfile.SupportsCrate("guitar"))
{
    throw new InvalidDataException("Only the intended stock crate prefabs should resolve.");
}
Console.WriteLine("Crate grip fixtures passed: attachment fitting, rotated placement, partial fallback, palm rotation and invalid profiles.");

static HeldGripProfile Read(string text)
{
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
    return HeldGripProfile.Read(stream);
}

static void AssertNear(Vector3 actual, Vector3 expected)
{
    if (Vector3.Distance(actual, expected) > Tolerance)
    {
        throw new InvalidDataException($"Expected {expected}, got {actual}.");
    }
}

static void Reject(string text)
{
    try { Read(text); }
    catch (InvalidDataException) { return; }
    throw new InvalidDataException("An invalid crate grip profile was accepted.");
}
