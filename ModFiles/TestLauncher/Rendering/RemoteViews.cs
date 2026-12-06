using Microsoft.Xna.Framework;

namespace Barotrauma3D.Rendering;

/// <summary>
/// A remote 3D player's view as drawn this frame (eased): body depth, body yaw and swim tilt, and where their head
/// looks (<see cref="RenderSettings.HeadFollowsLook"/>): its turn from the body, and the look's elevation, or null when
/// their head keeps vanilla's angle.
/// </summary>
internal readonly record struct RemoteView(float Depth, float Yaw, float SwimElevation, float SwimBlend,
    float HeadYaw = 0f, float? HeadPitch = null);

/// <summary>
/// Other 3D players' views received through the optional server relay (docs/multiplayer-support.md, "Optional 3D
/// relay"), keyed by character ID. The renderer reads <see cref="Sample"/> while posing each character.
/// Updates arrive about ten times a second, sometimes in bursts, so the drawn values ease towards the latest update
/// rather than replaying them; nothing ever snaps backwards. An entry that stops updating eases back to the stock pose
/// (centre depth, stock facing) and is then forgotten. Purely visual.
/// The store stays empty unless the Workshop build's relay client fills it, so the test launcher never uses it.
/// </summary>
internal static class RemoteViews
{
    /// <summary>Per-second rate the drawn values close in on the latest update.</summary>
    private const float Response = 12f;
    /// <summary>An entry with no update for this long (ms) eases back to the stock pose.</summary>
    private const long FreshMs = 1500;

    private sealed class Entry
    {
        internal float Depth, Yaw, SwimElevation, SwimBlend, HeadYaw;
        internal float? HeadPitch;
        internal float ShownDepth, ShownYaw, ShownElevation, ShownBlend, ShownHeadYaw, ShownHeadPitch;
        internal long ReceivedAt;
        internal bool Shown, LookShown;
    }

    private static readonly Dictionary<ushort, Entry> entries = [];

    /// <summary>The game entity ID of a character; set by the relay client.</summary>
    internal static Func<object, ushort?>? IdOf { get; set; }

    internal static int Count => entries.Count;

    internal static void Update(ushort characterId, float depth, float yaw, float swimElevation, float swimBlend,
        float headYaw = 0f, float? headPitch = null)
    {
        if (!entries.TryGetValue(characterId, out Entry? entry))
        {
            entry = new Entry();
            entries.Add(characterId, entry);
        }
        entry.Depth = depth;
        entry.Yaw = yaw;
        entry.SwimElevation = swimElevation;
        entry.SwimBlend = swimBlend;
        entry.HeadYaw = headPitch.HasValue ? headYaw : 0f;
        entry.HeadPitch = headPitch;
        entry.ReceivedAt = Environment.TickCount64;
    }

    /// <summary>
    /// The eased view for <paramref name="character"/>, or null when there is none. Call once per character per frame.
    /// <paramref name="stockYaw"/> is the yaw its stock left/right facing corresponds to; a stale entry eases there.
    /// </summary>
    internal static RemoteView? Sample(object character, float stockYaw, float step)
    {
        if (entries.Count == 0 || IdOf?.Invoke(character) is not ushort id || !entries.TryGetValue(id, out Entry? entry))
        {
            return null;
        }
        bool fresh = Environment.TickCount64 - entry.ReceivedAt < FreshMs;
        float depth = fresh ? entry.Depth : 0f, yaw = fresh ? entry.Yaw : stockYaw;
        float elevation = fresh ? entry.SwimElevation : 0f, blend = fresh ? entry.SwimBlend : 0f;
        float? headPitch = fresh ? entry.HeadPitch : null;
        float headYaw = headPitch.HasValue ? entry.HeadYaw : 0f;
        if (!entry.Shown)
        {
            // First sight: start where the player really is.
            (entry.ShownDepth, entry.ShownYaw, entry.ShownElevation, entry.ShownBlend) = (depth, yaw, elevation, blend);
            (entry.ShownHeadYaw, entry.ShownHeadPitch) = (headYaw, headPitch ?? 0f);
            entry.Shown = true;
        }
        else
        {
            float k = 1f - MathF.Exp(-Response * Math.Clamp(step, 0f, 0.1f));
            entry.ShownDepth = MathHelper.Lerp(entry.ShownDepth, depth, k);
            entry.ShownYaw = BodyYaw.WrapPi(entry.ShownYaw + BodyYaw.WrapPi(yaw - entry.ShownYaw) * k);
            entry.ShownElevation = MathHelper.Lerp(entry.ShownElevation, elevation, k);
            entry.ShownBlend = MathHelper.Lerp(entry.ShownBlend, blend, k);
            // The head turn eases back to the body when the look stops; the pitch is only eased while it is followed
            // (without it the game's own head angle takes over, which the physics already smooths).
            entry.ShownHeadYaw = MathHelper.Lerp(entry.ShownHeadYaw, headYaw, k);
            entry.ShownHeadPitch = headPitch is float pitch
                ? entry.LookShown ? MathHelper.Lerp(entry.ShownHeadPitch, pitch, k) : pitch
                : 0f;
        }
        entry.LookShown = headPitch.HasValue;
        if (!fresh && MathF.Abs(entry.ShownDepth) < 0.005f && entry.ShownBlend < 0.01f &&
            MathF.Abs(BodyYaw.WrapPi(entry.ShownYaw - stockYaw)) < 0.01f && MathF.Abs(entry.ShownHeadYaw) < 0.01f)
        {
            entries.Remove(id);
            return null;
        }
        float shownHeadYaw = MathF.Abs(entry.ShownHeadYaw) < 0.001f ? 0f : entry.ShownHeadYaw;
        return new RemoteView(entry.ShownDepth, entry.ShownYaw, entry.ShownElevation, entry.ShownBlend,
            shownHeadYaw, headPitch.HasValue ? entry.ShownHeadPitch : null);
    }

    internal static void Clear() => entries.Clear();
}
