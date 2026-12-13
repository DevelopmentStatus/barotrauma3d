using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Xml;
using Barotrauma3D.VisualConstraints;

if (args is not [var session] || !Directory.Exists(session))
{
    Console.Error.WriteLine("Expected a Studio preview session directory.");
    return 1;
}

string requestPath = Path.Combine(session, "request.json");
string replyPath = Path.Combine(session, "reply.json");
string temporaryReply = Path.Combine(session, "reply.tmp");
HatchPoseProfile? profile = null;
string? revision = null;
int tick = 0;
while (Directory.Exists(session))
{
    if (!File.Exists(requestPath))
    {
        Thread.Sleep(10);
        continue;
    }
    int requestId = 0;
    object reply;
    try
    {
        if (new FileInfo(requestPath).Length > 64 * 1024) { throw new InvalidDataException("Preview request is too large."); }
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(requestPath));
        JsonElement request = document.RootElement;
        requestId = request.GetProperty("id").GetInt32();
        switch (request.GetProperty("type").GetString())
        {
            case "hello":
                if (request.GetProperty("protocol").GetInt32() != 1) { throw new InvalidDataException("Unsupported preview protocol."); }
                reply = new { id = requestId, type = "capabilities", protocol = 1, schema = 1, tickRate = 60,
                    item = true, holdOffset = true, gripRotation = true, elbowPoles = true, itemMotion = true };
                break;
            case "item":
                reply = ItemPreview.Sample(requestId, request);
                break;
            case "load":
                string candidateRevision = request.GetProperty("revision").GetString() ?? "";
                if (candidateRevision.Length is < 1 or > 64) { throw new InvalidDataException("Invalid profile revision."); }
                using (var xml = new MemoryStream(Encoding.UTF8.GetBytes(request.GetProperty("xml").GetString() ?? "")))
                {
                    HatchPoseProfile next = HatchPoseProfile.Read(xml);
                    profile = next;
                    revision = candidateRevision;
                    tick = 0;
                }
                reply = new { id = requestId, type = "loaded", revision, tick };
                break;
            case "sample":
                int ticks = request.GetProperty("ticks").GetInt32();
                float fraction = request.GetProperty("fraction").GetSingle();
                if (profile is null || request.GetProperty("revision").GetString() != revision)
                {
                    throw new InvalidDataException("Load the matching profile before sampling.");
                }
                if (ticks is < 0 or > 6 || !profile.TryEvaluate(fraction, out HatchPose pose))
                {
                    throw new InvalidDataException("Invalid visual tick count or open fraction.");
                }
                tick = checked(tick + ticks);
                reply = new
                {
                    id = requestId, type = "pose", revision, tick, a = Coordinates(pose.LeafA), b = Coordinates(pose.LeafB),
                    clip = pose.Clip is { } box ? new { center = Coordinates(box.Center), half = Coordinates(box.HalfExtents) } : null,
                    button = pose.Button is { } button ? Coordinates(button) : null
                };
                break;
            default:
                throw new InvalidDataException("Unknown preview request.");
        }
    }
    catch (Exception error) when (error is JsonException or InvalidDataException or XmlException or
        InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
    {
        reply = new { id = requestId, type = "error", revision, message = error.Message };
    }
    File.Delete(requestPath);
    File.WriteAllBytes(temporaryReply, JsonSerializer.SerializeToUtf8Bytes(reply));
    File.Move(temporaryReply, replyPath, overwrite: true);
}
return 0;

static float[] Coordinates(Vector3 point) => [point.X, point.Y, point.Z];
