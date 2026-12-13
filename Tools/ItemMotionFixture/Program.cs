using System.Numerics;
using System.Text;
using Barotrauma3D.VisualConstraints;

const string xml = """
    <ItemMotion schemaVersion="1">
      <Placement view="placed">
        <Key time="0" position="0,0,0" rotation="0,0,0" size="1" />
        <Key time="2" position="2,0,0" rotation="0,0,2" size="3" />
      </Placement>
      <Placement view="firstPerson">
        <Key time="0" position="0,0.25,0" rotation="0,0,0" size="0.5" />
      </Placement>
    </ItemMotion>
    """;
ItemMotionProfile profile = Read(xml);
ItemMotionPose middle = profile.Sample(ItemMotionView.Placed, 3) ?? throw new Exception("No placed motion");
Near(middle.Position, Vector3.UnitX);
Near(middle.Rotation, Vector3.UnitZ);
if (middle.Size != 2 || profile.Sample(ItemMotionView.FullBody, 1) is not null) { throw new Exception("Incorrect motion track."); }
Near((profile.Sample(ItemMotionView.FirstPerson, 50) ?? throw new Exception("No held motion")).Position, Vector3.UnitY * .25f);

Matrix4x4 rest = Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(2, 3, 4);
Matrix4x4 rotated = new ItemMotionPose(new Vector3(1, 2, 3), Vector3.UnitZ * (MathF.PI / 2), .5f).Apply(rest);
Near(rotated.Translation, new Vector3(3, 6, 2));
Near(Vector3.Transform(Vector3.UnitX, rotated), new Vector3(3, 6, 1));
Reject(xml.Replace("time=\"2\"", "time=\"0\""));
Reject(xml.Replace("size=\"3\"", "size=\"-1\""));
Reject(xml.Replace("firstPerson", "placed"));
Console.WriteLine("Item motion tracks, looping, item-local pivot and validation passed.");

static ItemMotionProfile Read(string xml)
{
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    return ItemMotionProfile.Read(stream);
}

static void Near(Vector3 actual, Vector3 expected)
{
    if (Vector3.Distance(actual, expected) > 1e-5f) { throw new Exception($"Expected {expected}, got {actual}"); }
}

static void Reject(string xml)
{
    try { Read(xml); }
    catch (InvalidDataException) { return; }
    throw new Exception("Accepted an invalid item motion definition.");
}
