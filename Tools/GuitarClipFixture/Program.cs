using System.Numerics;
using System.Text;
using Barotrauma3D.VisualConstraints;

string folder = AppContext.BaseDirectory;
string pose = File.ReadAllText(Path.Combine(folder, "guitar.xml"));
string clip = Path.Combine(folder, "guitar_strum.xml");
ItemPoseProfile profile = Read(pose, _ => clip);
Near(profile.Sample(0.05f), 0.0175f);
Near(profile.Sample(0.3f), -0.035f);
Near(profile.Sample(0.5f), 0.035f);
Near(profile.Sample(profile.Duration), 0f);
if (profile.ElbowPole(0) is not null || profile.ElbowPole(1) is not null)
    throw new Exception("Older guitar profiles must use the Classic elbow directions.");
string withPole = pose.Replace("goal=\"item:fret_grip\"", "goal=\"item:fret_grip\" pole=\"item:LeftElbowPole\"")
    .Replace("</ItemPose>", "<VirtualAttachment id=\"LeftElbowPole\" parent=\"ItemRoot\" position=\"0,0,-0.3\" /></ItemPose>");
ItemPoseProfile poled = Read(withPole, _ => clip);
Near(Vector3.Distance(poled.ElbowPole(0) ?? throw new Exception("Left pole missing"), new Vector3(0f, 0f, -0.3f)), 0f);
var poleArm = new ClassicPoseMath.Arm(Vector3.Zero, Vector3.UnitX * 0.3f, Vector3.UnitX * 0.6f, Vector3.UnitX * 0.7f);
Vector3 hand = Vector3.UnitX * 0.55f;
if (!ClassicPoseMath.TrySolveArm(poleArm, 1f, Vector3.Zero, hand, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY,
        out var leftPose, poled.ElbowPole(0))
    || !ClassicPoseMath.TrySolveArm(poleArm, 1f, Vector3.Zero, hand, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY,
        out var fallbackPose, Vector3.UnitX))
{
    throw new Exception("Pole fixtures failed to solve.");
}
if (leftPose.Lower.Translation.Z >= -0.15f || fallbackPose.Lower.Translation.Y <= 0.15f)
    throw new Exception("Elbow should bend toward the authored pole or use the default when collinear.");
Near(Vector3.Distance(leftPose.Palm, fallbackPose.Palm), 0f);

var playback = new ItemPoseProfile.Playback();
Near(profile.Advance(ref playback, true, 0.05f), 0f);
Near(profile.Advance(ref playback, true, 0.05f), 0.0175f);
Near(profile.Advance(ref playback, false, 0.06f), 0.00875f);
Near(profile.Advance(ref playback, false, 0.06f), 0f);
Near(playback.Phase, 0f);

// The animated delta follows the rotated guitar's up axis. The fretboard target remains fixed.
var world = Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateTranslation(2f, 3f, 4f);
Vector3 fret = Vector3.Transform(profile.Left!.Value.Position, world);
Vector3 rest = Vector3.Transform(profile.Right!.Value.Position, world);
Vector3 strum = Vector3.Transform(profile.Right!.Value.Position + Vector3.UnitY * profile.Sample(0.1f), world);
Near(Vector3.Distance(strum - rest, new Vector3(-0.035f, 0f, 0f)), 0f);
Near(Vector3.Distance(fret, new Vector3(1.825f, 2.9975f, 4.025f)), 0f);

Vector3 centre = new(0.01f, -0.04f, 0f), head = new(0.02f, 1.62f, 0f);
Vector3 eye = head + ClassicPoseMath.StandingEyeOffset(Vector3.UnitX, 0.5f);
Near(Vector3.Distance(eye, head + new Vector3(0.165f, 0.03f, 0f)), 0f);
var first = ClassicPoseMath.Instrument(centre, eye, Vector3.UnitX, Vector3.UnitZ, true, 1f);
var third = ClassicPoseMath.Instrument(centre, head, Vector3.UnitX, Vector3.UnitZ, false, 1f);
Near(Vector3.Distance(Vector3.Transform(centre, first), eye + new Vector3(0.30f, -0.46f, 0.03f)), 0f);
Near(Vector3.Distance(Vector3.Transform(centre, third), head + new Vector3(0.26f, -0.40f, 0.03f)), 0f);
Near(profile.HoldOffset(true).Length(), 0f);
var authored = Read(pose.Replace("referenceScale=\"0.5\"", "referenceScale=\"0.5\" holdFirstOffset=\"0.04,0.06,-0.1\" holdThirdOffset=\"0,0.01,0\""),
    _ => clip);
Near(Vector3.Distance(authored.HoldOffset(false), new Vector3(0f, 0.01f, 0f)), 0f);
var closer = ClassicPoseMath.Instrument(centre, eye, Vector3.UnitX, Vector3.UnitZ, true, 1f, authored.HoldOffset(true));
Near(Vector3.Distance(closer.Translation - first.Translation, new Vector3(-0.1f, 0.06f, 0.04f)), 0f);
Near(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitY, closer), Vector3.TransformNormal(Vector3.UnitY, first)), 0f);

var arm = new ClassicPoseMath.Arm(Vector3.Zero, new Vector3(0f, -0.3f, 0f),
    new Vector3(0f, -0.55f, 0f), new Vector3(0f, -0.65f, 0f));
Vector3 pole = ClassicPoseMath.ArmPole(Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, 1f);
var grip = new Vector3(0.4f, -0.1f, 0.05f);
if (!ClassicPoseMath.TrySolveArm(arm, 1f, Vector3.Zero, grip, Vector3.UnitX, Vector3.UnitZ, pole, out var reached) ||
    !ClassicPoseMath.TrySolveArm(arm, 1f, Vector3.Zero, Vector3.UnitX, Vector3.UnitX, Vector3.UnitZ, pole, out var clamped))
{
    throw new InvalidDataException("The Classic arm solver rejected a valid arm.");
}
Near(Vector3.Distance(reached.Palm, grip), 0f);
Near(Vector3.Distance(Vector3.Transform(arm.Wrist, clamped.Hand), Vector3.Zero), 0.5425f);
Near(Vector3.Distance(Vector3.Transform(arm.Forearm, clamped.Lower),
    Vector3.Transform(arm.Wrist, clamped.Lower)), 0.25f);

Reject(() => Read(pose, _ => null));
Reject(() => Read(pose.Replace("item:strum_ik_end", "item:missing"), _ => clip));
Reject(() => Read(pose.Replace("Item.InstrumentPlaying", "Item.Used"), _ => clip));
Reject(() => Read(pose.Replace("referenceScale=\"0.5\"", "referenceScale=\"0.5\" holdFirstOffset=\"0,0,3\""), _ => clip));
Reject(() => Read(withPole.Replace("pole=\"item:LeftElbowPole\"", "pole=\"item:fret_grip\""), _ => clip));
Reject(() => Read(withPole.Replace("position=\"0,0,-0.3\"", "position=\"0,0,-4.1\""), _ => clip));
// Any item: one grip, no clip, no scale.
string oneHanded = "<ItemPose schemaVersion=\"1\"><VirtualAttachment id=\"RightHandIK\" parent=\"ItemRoot\" position=\"0.1,0,0\" />" +
    "<TwoBoneIKConstraint chain=\"character:arm_r\" goal=\"item:RightHandIK\" /></ItemPose>";
ItemPoseProfile single = Read(oneHanded, _ => null);
if (single.HasClip || single.TwoHanded || single.Left is not null || single.ReferenceScale is not null || single.Grip(1) is null)
    throw new Exception("A one-handed pose should expose only its right grip.");
var idle = new ItemPoseProfile.Playback();
Near(single.Advance(ref idle, true, 0.1f), 0f);
// A clip may drive whichever grip it names, here the left one.
ItemPoseProfile leftClip = Read(pose.Replace("target=\"strum_ik_end\" file", "target=\"fret_grip\" file"),
    _ => WriteTemp(File.ReadAllText(clip).Replace("target=\"strum_ik_end\"", "target=\"fret_grip\"")));
if (!leftClip.Animates(leftClip.Left!.Value) || leftClip.Animates(leftClip.Right!.Value))
    throw new Exception("The clip should follow its named grip.");
Reject(() => Read(oneHanded.Replace("</ItemPose>", "<VirtualAttachment id=\"loose\" parent=\"ItemRoot\" position=\"0,0,0\" /></ItemPose>"), _ => null));
Reject(() => Read(pose.Replace("target=\"strum_ik_end\" file", "target=\"nothing\" file"), _ => clip));

string scratch = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
try
{
    File.WriteAllText(scratch, File.ReadAllText(clip).Replace("time=\"0.4\" offset=\"0\"", "time=\"0.4\" offset=\"0.1\""));
    Reject(() => Read(pose, _ => scratch));
}
finally { File.Delete(scratch); }
Console.WriteLine("Item pose fixture passed: one-handed grips, clip on any grip, local clip, Classic hold placement, arm reach, loop seam, release blend and invalid profiles.");

static ItemPoseProfile Read(string xml, Func<string, string?> resolve)
{
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    return ItemPoseProfile.Read(stream, resolve);
}

static string WriteTemp(string text)
{
    string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
    File.WriteAllText(path, text);
    return path;
}

static void Near(float value, float expected)
{
    if (MathF.Abs(value - expected) > 0.00001f)
    {
        throw new InvalidDataException($"Expected {expected}, got {value}.");
    }
}

static void Reject(Func<ItemPoseProfile> read)
{
    try { read(); }
    catch (InvalidDataException) { return; }
    throw new InvalidDataException("An invalid item pose profile was accepted.");
}
