using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

// The build references publicized copies of the game assemblies; the shipping server keeps internal types.
[assembly: IgnoresAccessChecksTo("DedicatedServer")]

namespace Barotrauma3D.Relay;

/// <summary>
/// Server half of Barotrauma 3D (docs/multiplayer-support.md, "Optional 3D relay"). The dedicated server loads it from
/// the package's PluginInfo.xml (Targets="Server"); clients load the 3D renderer instead. The package is marked
/// notSyncedInMultiplayer, so a server running this never asks players to download the mod.
/// <list type="bullet">
/// <item>Handshake: the relay is announced through a hidden setting that only clients with this exact package read.
/// Those clients say hello and become listeners. Nothing is ever sent to anyone else, so players without the mod (or
/// with another version) never see a plugin message.</item>
/// <item>Relay: each listener sends its own 3D view; the server checks it belongs to that player's character and
/// forwards the latest views to every other listener ten times a second. The data is visual only and never touches
/// the simulation.</item>
/// </list>
/// </summary>
public sealed class RelayPlugin : IBarotraumaPlugin
{
    private static readonly Color LogColour = Color.LightSkyBlue;

    /// <summary>Views arriving faster than this (ms) are dropped, so a misbehaving client can't flood the relay.</summary>
    private const int MinAcceptIntervalMs = 40;

    private sealed class Listener
    {
        internal RelayView? View;
        internal long ReceivedAt, LastAccepted;
        internal int Rejected;
    }

    private readonly Dictionary<Client, Listener> listeners = [];
    private IGameNetwork? network;
    private float sinceBatch;
    private long lastBatchSent, lastChange;

    public void Init()
    {
        PluginServiceProvider.GetService<ISettingsService>().RegisterSetting(new RelayAnnounceSetting(RelayProtocol.Version));
        network = PluginServiceProvider.GetService<IGameNetwork>();
        network.RegisterNetworkHeaders<RelayHeader>();
        network.RegisterHandler<RelayHeader, RelayHello>(RelayHeader.Hello, OnHello);
        network.RegisterHandler<RelayHeader, RelayView>(RelayHeader.ViewState, OnView);
        ISimpleHookService hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginOnPostUpdateDelegate>(OnPostUpdate);
        hooks.RegisterHook<PluginClientDisconnectedDelegate>(OnDisconnected);
        Log($"Server relay loaded (protocol {RelayProtocol.Version}). Announcing it to players with the same version of the mod.");
    }

    public void OnContentLoaded() { }

    public void Dispose()
    {
        listeners.Clear();
        network = null;
    }

    private void OnHello(RelayHello hello, Client client)
    {
        Prune();
        if (hello.Protocol != RelayProtocol.Version)
        {
            // Can't happen with one package shipping both halves; a stray message is ignored, not answered.
            Log($"{client.Name} said hello with protocol {hello.Protocol}, expected {RelayProtocol.Version}. Ignored.");
            return;
        }
        bool added = listeners.TryAdd(client, new Listener());
        Log($"{client.Name} has the 3D mod{(added ? "" : " (hello repeated)")}. 3D players connected: {listeners.Count}.");
        network?.SendToClient(client, RelayHeader.Welcome, new RelayWelcome(RelayProtocol.Version, listeners.Count));
    }

    private void OnView(RelayView view, Client client)
    {
        if (!listeners.TryGetValue(client, out Listener? listener)) { return; }
        long now = Environment.TickCount64;
        // Only a player's own, living character, and not faster than a client legitimately sends.
        if (client.Character is not { Removed: false } character || character.ID != view.CharacterId ||
            now - listener.LastAccepted < MinAcceptIntervalMs)
        {
            if (++listener.Rejected % 100 == 1)
            {
                Log($"Ignored a 3D view from {client.Name} (not their character, or too frequent). {listener.Rejected} so far.");
            }
            return;
        }
        RelayView clamped = view with { DepthMm = Math.Clamp(view.DepthMm, (short)-RelayProtocol.MaxDepthMm, RelayProtocol.MaxDepthMm) };
        if (listener.View != clamped) { lastChange = now; }
        listener.View = clamped;
        listener.ReceivedAt = listener.LastAccepted = now;
    }

    private void OnPostUpdate(float deltaTime)
    {
        sinceBatch += deltaTime;
        if (sinceBatch * 1000f < RelayProtocol.SendIntervalMs || network is null || listeners.Count < 2) { return; }
        sinceBatch = 0f;
        long now = Environment.TickCount64;
        // Unchanged views still go out once a second so receivers can tell a still player from one that left.
        if (lastChange <= lastBatchSent && now - lastBatchSent < RelayProtocol.KeepaliveMs) { return; }
        Prune();
        lastBatchSent = now;
        foreach ((Client receiver, _) in listeners)
        {
            RelayView[] views = listeners
                .Where(pair => pair.Key != receiver && pair.Value.View.HasValue && now - pair.Value.ReceivedAt < RelayProtocol.StaleMs)
                .Select(pair => pair.Value.View!.Value)
                .Take(RelayProtocol.MaxBatch)
                .ToArray();
            if (views.Length == 0) { continue; }
            network.SendToClient(receiver, RelayHeader.ViewBatch, new RelayViewBatch(views));
        }
    }

    private void OnDisconnected(Client client)
    {
        if (listeners.Remove(client)) { Log($"{client.Name} (3D) left. 3D players connected: {listeners.Count}."); }
    }

    /// <summary>Forgets players who have left without a disconnect hook firing (it should, but this is cheap).</summary>
    private void Prune()
    {
        if (GameMain.Server?.ConnectedClients is not { } connected)
        {
            listeners.Clear();
            return;
        }
        foreach (Client gone in listeners.Keys.Where(listener => !connected.Contains(listener)).ToList())
        {
            listeners.Remove(gone);
            Log($"{gone.Name} (3D) is no longer connected. 3D players connected: {listeners.Count}.");
        }
    }

    private static void Log(string message) => DebugConsole.NewMessage("[Barotrauma 3D] " + message, LogColour);
}
