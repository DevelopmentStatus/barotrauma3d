using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Xml;
using Barotrauma3D.VisualConstraints;

string xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "hatch.xml"));
HatchPoseProfile profile = Read(xml);
float classicA = ClassicTravel(HatchPoseProfile.LeafA);
float classicB = ClassicTravel(HatchPoseProfile.LeafB);
Close(new Vector3(0, 0, classicA), new Vector3(0, 0, -0.501f), "Stock A travel");
Close(new Vector3(0, 0, classicB), new Vector3(0, 0, 0.501f), "Stock B travel");

foreach (float fraction in new[] { 0f, 0.5f, 0.994f, 0.995f, 1f, -0.1f, 1.1f })
{
    HatchPose pose = Evaluate(profile, fraction);
    float clamped = Math.Clamp(fraction, 0f, 1f);
    Close(pose.LeafA, new Vector3(0, 0, clamped * classicA), $"Classic A at {fraction}");
    Close(pose.LeafB, new Vector3(0, 0, clamped * classicB), $"Classic B at {fraction}");
}

HatchPose halfway = Evaluate(profile, 0.5f);
HatchPose closed = Evaluate(profile, 0f);
HatchPose open = Evaluate(profile, 1f);
Close(closed.LeafA, Vector3.Zero, "Second instance closed");
Close(open.LeafB, new Vector3(0, 0, classicB), "First instance open");
Close(Evaluate(profile, 0.5f).LeafA, halfway.LeafA, "Independent instance sampling");

Matrix4x4 movedFrame = Matrix4x4.CreateScale(1.5f, 1f, 1f) *
    Matrix4x4.CreateRotationY(MathF.PI / 2f) * Matrix4x4.CreateTranslation(4f, 2f, 8f);
Matrix4x4 movedLeaf = Matrix4x4.CreateTranslation(halfway.LeafA) * movedFrame;
Close(movedLeaf.Translation, new Vector3(3.7495f, 2f, 8f), "Frame-local offset under a moved, rotated frame");

HatchPoseProfile authored = Read(xml.Replace("position=\"0,0,0\"", "position=\"0.1,0.2,0.3\"")
    .Replace("axis=\"0,0,-1\"", "axis=\"0,0,-2\""));
Close(Evaluate(authored, 0.5f).LeafA, halfway.LeafA + new Vector3(0.1f, 0.2f, 0.3f),
    "Virtual rest attachment and normalized axis");

string withModifiers = xml.Replace("</Constraints>",
    """
      <FollowConstraint target="DoorButton" source="Hatch_Frame" offset="0.58,0.12,0" />
    </Constraints>
    <RenderModifiers>
      <ClipBox name="HatchOpening" anchor="Hatch_Frame" targets="Hatch_Leaf_A Hatch_Leaf_B"
               center="0,0,0" halfExtents="0.5,0.15,0.49058" />
    </RenderModifiers>
    """);
HatchPoseProfile modifiers = Read(withModifiers);
HatchPose halfWithModifiers = Evaluate(modifiers, 0.5f);
if (halfWithModifiers.Clip is not { } clipBox || halfWithModifiers.Button is not { } button)
{
    throw new InvalidOperationException("Expected the authored Clip Box and Follow.");
}
Close(button, new Vector3(0.58f, 0.12f, 0f), "Frame-relative button offset");
Close(Evaluate(modifiers, 1f).Button!.Value, button, "Opening the leaves preserves the button offset");
var (leafMinimum, leafMaximum) = clipBox.AtLeaf(halfWithModifiers.LeafA);
Close(leafMinimum, new Vector3(-0.5f, -0.15f, -0.24008f), "Stationary box in moving leaf space");
Close(leafMaximum, new Vector3(0.5f, 0.15f, 0.74108f), "Opposite plane stays with the frame");
Require(clipBox.AtLeaf(open.LeafA).Min.Z > 0 && clipBox.AtLeaf(open.LeafB).Max.Z < 0,
    "At full slide the positive and negative leaves both lie outside the clip volume");
Close(Vector3.Transform(button, movedFrame), new Vector3(4f, 2.12f, 7.13f), "Button follows a rotated fitted frame");

foreach (float? missing in new float?[] { null, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Require(!profile.TryEvaluate(missing, out _), "Invalid input must select Classic fallback");
}
foreach (string invalid in new[]
{
    xml.Replace("schemaVersion=\"1\"", "schemaVersion=\"2\""),
    xml.Replace("source=\"Door.OpenFraction\"", "source=\"Item.Condition\""),
    xml.Replace("axis=\"0,0,-1\"", "axis=\"0,0,0\""),
    xml.Replace("min=\"0\"", "min=\"1\""),
    xml.Replace("max=\"0.501\"", "max=\"NaN\""),
    xml.Replace("target=\"Hatch_Leaf_B\"", "target=\"Hatch_Leaf_A\""),
    xml.Replace("target=\"Hatch_Leaf_B\"", "target=\"UnknownLeaf\""),
    xml.Replace("rest=\"leaf_a_rest\"", "rest=\"unbound\""),
    xml.Replace("parent=\"Hatch_Frame\"", "parent=\"Hatch_Leaf_A\""),
    xml.Replace("<Model ", "<!DOCTYPE Model [<!ENTITY test 'value'>]><Model "),
    withModifiers.Replace("halfExtents=\"0.5,0.15,0.49058\"", "halfExtents=\"0,0.15,0.49\""),
    withModifiers.Replace("targets=\"Hatch_Leaf_A Hatch_Leaf_B\"", "targets=\"Hatch_Leaf_A DoorButton\""),
    withModifiers.Replace("target=\"DoorButton\"", "target=\"Hatch_Frame\"")
})
{
    try
    {
        Read(invalid);
    }
    catch (Exception error) when (error is InvalidDataException or XmlException)
    {
        continue;
    }
    throw new InvalidOperationException("Accepted an invalid hatch profile.");
}

Console.WriteLine("Stock travel, moved frame, virtual attachments, Clip Box, Follow and fallback validation passed.");

static HatchPoseProfile Read(string xml)
{
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    return HatchPoseProfile.Read(stream);
}

static HatchPose Evaluate(HatchPoseProfile profile, float fraction) =>
    profile.TryEvaluate(fraction, out HatchPose pose) ? pose : throw new InvalidOperationException("Expected a pose.");

static float ClassicTravel(string target)
{
    using var reader = new BinaryReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, target + ".glb")));
    Require(reader.ReadUInt32() == 0x46546C67 && reader.ReadUInt32() == 2, "Expected GLB version 2");
    reader.ReadUInt32();
    int jsonLength = reader.ReadInt32();
    Require(reader.ReadUInt32() == 0x4E4F534A, "Expected a GLB JSON chunk");
    using JsonDocument document = JsonDocument.Parse(reader.ReadBytes(jsonLength));
    JsonElement root = document.RootElement;
    JsonElement node = root.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("name").GetString() == target);
    JsonElement mesh = root.GetProperty("meshes")[node.GetProperty("mesh").GetInt32()];
    JsonElement accessors = root.GetProperty("accessors");
    JsonElement[] positions = mesh.GetProperty("primitives").EnumerateArray()
        .Select(primitive => accessors[primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32()]).ToArray();
    float min = positions.Min(accessor => accessor.GetProperty("min")[2].GetSingle());
    float max = positions.Max(accessor => accessor.GetProperty("max")[2].GetSingle());
    float anchor = MathF.Abs(min) > MathF.Abs(max) ? min : max;
    float travel = node.GetProperty("extras").GetProperty("open_travel_m").GetSingle();
    return MathF.Sign(anchor) * travel;
}

static void Close(Vector3 actual, Vector3 expected, string description) =>
    Require(Vector3.Distance(actual, expected) < 0.00001f, $"{description}: expected {expected}, got {actual}");

static void Require(bool condition, string message)
{
    if (!condition) { throw new InvalidOperationException(message); }
}
