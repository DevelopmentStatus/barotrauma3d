using Barotrauma;
using Barotrauma.Plugins;
using Barotrauma3D.Relay;
using Barotrauma3D.Rendering;

namespace Barotrauma3D.Workshop;

/// <summary>
/// Client half of the optional server relay (docs/multiplayer-support.md, "Optional 3D relay").
/// <list type="bullet">
/// <item>Handshake: the server announces the relay through <see cref="RelayAnnounceSetting"/>, which reaches only
/// clients with this exact package. Only after that does this client say hello, so it never sends a plugin message to a
/// server that lacks the relay (which would log an error there).</item>
/// <item>Relay: once welcomed, it sends this player's 3D view (body depth, yaw, swim tilt, head look) while the 3D camera is
/// drawing, and feeds other players' views into <see cref="RemoteViews"/> for the renderer.</item>
/// </list>
/// Everything is tied to the current <c>GameMain.Client</c> connection; a new connection starts from scratch.
/// </summary>
internal static class RelayClient
{
    // Smallest changes worth sending before the keepalive is due.
    private const int DepthStepMm = 10, YawStep = 182, ElevationStepMrad = 17, BlendStep = 8;

    private static IGameNetwork? network;
    private static object? announcedOn, helloSentOn, welcomedOn;
    private static bool mismatchLogged, sendingLogged, receivingLogged;
    private static RelayView? lastSent;
    private static long lastSentAt;

    /// <summary>True while connected to a server whose relay has answered our hello.</summary>
    internal static bool Available => GameMain.Client is { } client && ReferenceEquals(welcomedOn, client);

    internal static void Install(ISettingsService settings)
    {
        RelayAnnounceSetting.Received = OnAnnounced;
        settings.RegisterSetting(new RelayAnnounceSetting(0));
        network = PluginServiceProvider.GetService<IGameNetwork>();
        network.RegisterNetworkHeaders<RelayHeader>();
        network.RegisterHandler<RelayHeader, RelayWelcome>(RelayHeader.Welcome, OnWelcome);
        network.RegisterHandler<RelayHeader, RelayViewBatch>(RelayHeader.ViewBatch, OnViewBatch);
        RemoteViews.IdOf = static character => character is Entity entity ? entity.ID : null;
    }

    /// <summary>Called every game update, whether or not the 3D view is on.</summary>
    internal static void Poll(SmokeRenderer? renderer)
    {
        if (GameMain.Client is not { } client)
        {
            if (announcedOn is not null || helloSentOn is not null || welcomedOn is not null) { Forget(); }
            return;
        }
        if (network is null) { return; }
        if (ReferenceEquals(announcedOn, client) && !ReferenceEquals(helloSentOn, client))
        {
            Forget();
            announcedOn = helloSentOn = client;
            network.Send(RelayHeader.Hello, new RelayHello(RelayProtocol.Version));
            TestLog.Write("This server runs the Barotrauma 3D relay. Said hello.");
            return;
        }
        if (ReferenceEquals(welcomedOn, client)) { SendView(renderer); }
    }

    internal static void Reset()
    {
        RelayAnnounceSetting.Received = null;
        RemoteViews.IdOf = null;
        network = null;
        announcedOn = null;
        Forget();
    }

    /// <summary>Drops everything tied to a connection, keeping a fresh announcement.</summary>
    private static void Forget()
    {
        helloSentOn = welcomedOn = null;
        mismatchLogged = sendingLogged = receivingLogged = false;
        lastSent = null;
        lastSentAt = 0;
        RemoteViews.Clear();
        if (GameMain.Client is null) { announcedOn = null; }
    }

    private static void SendView(SmokeRenderer? renderer)
    {
        // Only this player's own body, and only while the 3D camera is drawing it. Otherwise nothing is sent and the
        // others ease this body back to the centre once the view goes stale.
        if (renderer?.LivePlayerView is not { } view || view.Actor is not Character actor ||
            !ReferenceEquals(actor, Character.Controlled) || actor.Removed)
        {
            return;
        }
        RelayView state = RelayView.Encode(actor.ID, view.Head.Z, view.Yaw, view.SwimElevation, view.SwimBlend,
            view.HeadYaw, view.HeadPitch);
        long now = Environment.TickCount64;
        long since = now - lastSentAt;
        if (since < RelayProtocol.SendIntervalMs) { return; }
        if (since < RelayProtocol.KeepaliveMs && lastSent is { } previous && !Changed(previous, state)) { return; }
        network!.Send(RelayHeader.ViewState, state);
        lastSent = state;
        lastSentAt = now;
        if (!sendingLogged)
        {
            sendingLogged = true;
            TestLog.Write(FormattableString.Invariant($"Sending this player's 3D view to the relay (depth {state.Depth:F2} m)."));
        }
    }

    private static bool Changed(RelayView a, RelayView b)
    {
        int yaw = (a.Yaw - b.Yaw) & 0xFFFF;
        yaw = Math.Min(yaw, 65536 - yaw); // shortest way round
        return a.CharacterId != b.CharacterId || Math.Abs(a.DepthMm - b.DepthMm) >= DepthStepMm || yaw >= YawStep ||
            Math.Abs(a.SwimElevationMrad - b.SwimElevationMrad) >= ElevationStepMrad || Math.Abs(a.SwimBlend - b.SwimBlend) >= BlendStep ||
            a.HasHeadLook != b.HasHeadLook ||
            Math.Abs(a.HeadYawMrad - b.HeadYawMrad) >= ElevationStepMrad || Math.Abs(a.HeadPitchMrad - b.HeadPitchMrad) >= ElevationStepMrad;
    }

    private static void OnAnnounced(int protocol)
    {
        if (GameMain.Client is not { } client) { return; }
        if (protocol != RelayProtocol.Version)
        {
            // Can't happen with one package shipping both halves; never answer a relay we don't understand.
            if (!mismatchLogged) { TestLog.Write($"The server's relay speaks protocol {protocol}, this mod {RelayProtocol.Version}. Not using it."); }
            mismatchLogged = true;
            return;
        }
        announcedOn = client;
    }

    private static void OnWelcome(RelayWelcome welcome)
    {
        if (GameMain.Client is not { } client || !ReferenceEquals(helloSentOn, client)) { return; }
        welcomedOn = client;
        TestLog.Write($"The server relay answered (protocol {welcome.Protocol}). 3D players connected: {welcome.Listeners}.");
    }

    private static void OnViewBatch(RelayViewBatch batch)
    {
        if (!Available || batch.Views is null) { return; }
        ushort? own = Character.Controlled?.ID;
        foreach (RelayView view in batch.Views)
        {
            if (view.CharacterId == own) { continue; }
            RemoteViews.Update(view.CharacterId, view.Depth, view.YawRadians, view.SwimElevation, view.SwimBlendAmount,
                view.HeadYaw, view.HeadPitch);
        }
        if (!receivingLogged && batch.Views.Length > 0)
        {
            receivingLogged = true;
            TestLog.Write($"Receiving other players' 3D views from the relay ({batch.Views.Length} in the first batch).");
        }
    }
}
