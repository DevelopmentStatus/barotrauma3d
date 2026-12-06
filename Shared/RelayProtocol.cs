using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

// Compiled into both halves of Barotrauma 3D: the client renderer (Workshop build) and the optional dedicated-server
// relay (Relay/). Both must agree on every type here byte for byte, which they do because one package ships both.
// Design: docs/multiplayer-support.md, "Optional 3D relay".
namespace Barotrauma3D.Relay;

internal static class RelayProtocol
{
    /// <summary>Bumped whenever a message below changes shape.</summary>
    internal const int Version = 2;

    /// <summary><see cref="RelayView.HeadPitchMrad"/> for a player whose head keeps vanilla's angle.</summary>
    internal const short NoHeadLook = short.MinValue;

    /// <summary>Head turn and pitch limit (mrad): a quarter turn either way.</summary>
    internal const short MaxHeadMrad = 1571;

    /// <summary>Id of the hidden setting the server uses to announce the relay.</summary>
    internal const string AnnounceSettingName = "RelayProtocol";

    /// <summary>Most views in one <see cref="RelayViewBatch"/>. Past this many 3D players, the rest are left out of a batch.</summary>
    internal const int MaxBatch = 32;

    /// <summary>Depth sanity limit (mm). Hulls are a few metres deep; anything past this is clamped by both sides.</summary>
    internal const short MaxDepthMm = 8000;

    /// <summary>A client sends its view at most this often (ms) while it changes, and the server batches at the same rate.</summary>
    internal const int SendIntervalMs = 100;

    /// <summary>Unchanged views are still re-sent this often (ms), so a receiver can tell a still player from a gone one.</summary>
    internal const int KeepaliveMs = 1000;

    /// <summary>A view older than this (ms) is dropped: the server stops relaying it, the client eases the body back.</summary>
    internal const int StaleMs = 2000;
}

/// <summary>
/// Plugin message headers. The game sizes the header field from this enum's smallest and largest values, so every
/// header the protocol will use is listed now and the range never changes between versions.
/// </summary>
public enum RelayHeader
{
    /// <summary>Client → server: "I have the 3D mod and saw your announcement."</summary>
    Hello = 0,
    /// <summary>Server → client: reply to <see cref="Hello"/>.</summary>
    Welcome = 1,
    /// <summary>Client → server: this player's 3D view (relay step 3).</summary>
    ViewState = 2,
    /// <summary>Server → client: other 3D players' views (relay step 3).</summary>
    ViewBatch = 3
}

// Every serialized member carries its own [NetworkSerialize]: the game then orders members by the attribute's source
// line, which is identical in both assemblies because they compile this one file. (With the attribute on the struct
// instead, the order would be whatever reflection returns.)

public readonly record struct RelayHello(
    [property: NetworkSerialize] int Protocol) : INetSerializableStruct;

/// <summary>Reply to <see cref="RelayHello"/>. <paramref name="Listeners"/>: connected players with the 3D mod, this one included.</summary>
public readonly record struct RelayWelcome(
    [property: NetworkSerialize] int Protocol,
    [property: NetworkSerialize] int Listeners) : INetSerializableStruct;

/// <summary>
/// One player's 3D view, as the renderer poses their body: depth across the hull (the body's Z in the submarine's
/// local frame, millimetres), body yaw (camera convention, full turn = 65536) and the swim tilt; and, when their head
/// follows their look, the head's turn from the body and the look's elevation (mrad; the pitch is
/// <see cref="RelayProtocol.NoHeadLook"/> otherwise).
/// Purely visual: neither side ever applies it to the simulation (the receiving client only turns the head limb, as
/// vanilla does while aiming).
/// </summary>
public readonly record struct RelayView(
    [property: NetworkSerialize] ushort CharacterId,
    [property: NetworkSerialize] short DepthMm,
    [property: NetworkSerialize] ushort Yaw,
    [property: NetworkSerialize] short SwimElevationMrad,
    [property: NetworkSerialize] byte SwimBlend,
    [property: NetworkSerialize] short HeadYawMrad,
    [property: NetworkSerialize] short HeadPitchMrad) : INetSerializableStruct
{
    internal float Depth => DepthMm / 1000f;
    internal float YawRadians => Yaw / 65536f * MathF.Tau;
    internal float SwimElevation => SwimElevationMrad / 1000f;
    internal float SwimBlendAmount => SwimBlend / 255f;
    internal bool HasHeadLook => HeadPitchMrad != RelayProtocol.NoHeadLook;
    internal float HeadYaw => HasHeadLook ? HeadYawMrad / 1000f : 0f;
    internal float? HeadPitch => HasHeadLook ? HeadPitchMrad / 1000f : null;

    internal static RelayView Encode(ushort characterId, float depth, float yaw, float swimElevation, float swimBlend,
        float headYaw = 0f, float? headPitch = null)
    {
        float turns = yaw / MathF.Tau;
        turns -= MathF.Floor(turns);
        return new RelayView(characterId,
            (short)Math.Clamp(MathF.Round(depth * 1000f), -RelayProtocol.MaxDepthMm, RelayProtocol.MaxDepthMm),
            (ushort)((int)MathF.Round(turns * 65536f) & 0xFFFF),
            (short)Math.Clamp(MathF.Round(swimElevation * 1000f), -1571f, 1571f),
            (byte)Math.Clamp(MathF.Round(swimBlend * 255f), 0f, 255f),
            headPitch.HasValue ? Mrad(headYaw) : (short)0,
            headPitch is float pitch ? Mrad(pitch) : RelayProtocol.NoHeadLook);
    }

    private static short Mrad(float radians) => float.IsFinite(radians)
        ? (short)Math.Clamp(MathF.Round(radians * 1000f), -RelayProtocol.MaxHeadMrad, RelayProtocol.MaxHeadMrad)
        : (short)0;

    /// <summary>This view with every field inside the protocol's limits (the server's check on what a client sent).</summary>
    internal RelayView Sanitized() => this with
    {
        DepthMm = Math.Clamp(DepthMm, (short)-RelayProtocol.MaxDepthMm, RelayProtocol.MaxDepthMm),
        HeadYawMrad = HasHeadLook ? Math.Clamp(HeadYawMrad, (short)-RelayProtocol.MaxHeadMrad, RelayProtocol.MaxHeadMrad) : (short)0,
        HeadPitchMrad = HasHeadLook
            ? Math.Clamp(HeadPitchMrad, (short)-RelayProtocol.MaxHeadMrad, RelayProtocol.MaxHeadMrad)
            : RelayProtocol.NoHeadLook
    };
}

/// <summary>Server → client: the latest view of every other 3D player the server has heard from recently.</summary>
public readonly record struct RelayViewBatch(
    [property: NetworkSerialize(ArrayMaxSize = RelayProtocol.MaxBatch)] RelayView[] Views) : INetSerializableStruct;

/// <summary>
/// The handshake's first leg. Plugin messages tagged with a package hash the receiver doesn't have log an error, but
/// plugin settings for an unknown package or setting id are skipped silently, and every client requests all plugin
/// settings when it reaches the lobby. So the server announces the relay through this hidden, server-authority setting,
/// and only a client with this exact package ever sees it.
/// The value is never saved: on the server it is always <see cref="RelayProtocol.Version"/>; on the client it stays at
/// 0, and each received announcement is reported through <see cref="Received"/> instead.
/// </summary>
internal sealed class RelayAnnounceSetting : BaseSetting<int>
{
    /// <summary>Raised on the receiving side (the client) with the announced protocol version. Unused on the server.</summary>
    internal static Action<int>? Received { get; set; }

    internal RelayAnnounceSetting(int value) : base(RelayProtocol.AnnounceSettingName.ToIdentifier(), value)
    {
        SyncMode = SettingSyncMode.ServerAuthority;
        ShowInUI = false;
    }

    public override void Load(XElement element) { }
    public override void Save(XElement element) { }
    public override void WriteMessage(IWriteMessage message) => message.WriteInt32(Value);
    public override void ReadMessage(IReadMessage message) => Received?.Invoke(message.ReadInt32());
}
