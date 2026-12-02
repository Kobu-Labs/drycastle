using Drycastle.ShooterCore.Chat;
using Drycastle.ShooterCore.Match;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Weapons;


namespace Drycastle.Shooter.Net.Server;

/// <summary>
/// What a server feature (<c>LampsServer</c>, <c>MineralsServer</c>, ...) takes from the rest of the server: who is playing, the match, the clock and the two
/// ways to send. It reaches nothing else of <see cref="NetServer"/>; a feature that needs more is given it by its constructor, or by the feature that owns it.
/// </summary>
internal sealed class ServerContext
{
    readonly Dictionary<ushort, ServerClient> _players;
    readonly Func<double> _now;
    readonly Func<uint> _tick;
    readonly Action<EventKind, byte[]> _broadcast;
    readonly Action<ServerClient, ReliableMsg> _send;
    readonly Action<ServerClient, int, byte[]> _sendUnreliable;

    public ServerContext(MatchSim match, Dictionary<ushort, ServerClient> players, IEnumerable<ServerClient> connections,
        Func<double> now, Func<uint> tick, Action<EventKind, byte[]> broadcast, Action<ServerClient, ReliableMsg> send, Action<ServerClient, int, byte[]> sendUnreliable)
    {
        Match = match; _players = players; Connections = connections; _now = now; _tick = tick; _broadcast = broadcast; _send = send; _sendUnreliable = sendUnreliable;
    }

    public MatchSim Match { get; }

    /// <summary>The joined players by id, bots included.</summary>
    public IReadOnlyDictionary<ushort, ServerClient> Players => _players;

    /// <summary>The joined players, bots included, in the order they joined: the same as <see cref="Players"/>.Values, for the per-tick loops (no enumerator is allocated).</summary>
    public Dictionary<ushort, ServerClient>.ValueCollection Roster => _players.Values;

    /// <summary>Every connection, joined or not (the values of the server's peer table).</summary>
    public IEnumerable<ServerClient> Connections { get; }

    /// <summary>Server seconds since the first tick.</summary>
    public double Now => _now();

    public uint Tick => _tick();

    /// <summary>An event to every joined client.</summary>
    public void Broadcast(EventKind kind, byte[] payload) => _broadcast(kind, payload);

    /// <summary>A reliable message to one player; a bot has no connection and gets nothing.</summary>
    public void Send(ServerClient c, ReliableMsg m) => _send(c, m);

    /// <summary>A reliable event to one player.</summary>
    public void SendEvent(ServerClient c, EventKind kind, byte[] payload) => _send(c, new EventMsg((byte)kind, payload));

    /// <summary>A packet on one of the unreliable channels (<see cref="Wire.ChanRozhlasFeed"/>, ...) to one player.</summary>
    public void SendUnreliable(ServerClient c, int channel, byte[] packet) => _sendUnreliable(c, channel, packet);

    /// <summary>The player's ammunition and magazines, after what changed them.</summary>
    public void SendAmmo(ServerClient c)
    {
        c.W.Changed = false;
        SendEvent(c, EventKind.Ammo, WeaponCodec.Encode(WeaponCodec.BuildAmmo(c.W, Now)));
    }

    /// <summary>A chat line to one player.</summary>
    public void ChatTo(ServerClient? c, ChatLineKind kind, string text)
    {
        if (c == null) { Godot.GD.Print($"server: event schedule: {text}"); return; } // nobody typed it: the Event schedule started the kind, its answer goes to the log
        SendEvent(c, EventKind.ChatLine, ChatEvents.EncodeLine(new ChatLine(kind, "", text)));
    }

    /// <summary>Who started an Event, for the log and the answer: the admin, or the Event schedule (null).</summary>
    public static string Starter(ServerClient? admin) => admin == null ? "The schedule" : admin.Name;

    /// <summary>A chat line to everyone.</summary>
    /// <summary>A player's chat line to everyone. Only players' messages are broadcast: a command's result goes to the one who ran it (<see cref="ChatTo"/>), never to all.</summary>
    public void ChatToAll(string sender, string text) => Broadcast(EventKind.ChatLine, ChatEvents.EncodeLine(new ChatLine(ChatLineKind.Player, sender, text)));

    /// <summary>The name of a joined player, or "?".</summary>
    public string NameOf(ushort id) => Players.TryGetValue(id, out var c) ? c.Name : "?";

    /// <summary>A joined human by name (spaces ignored) or "#id", or null.</summary>
    public ServerClient? FindHuman(string who)
    {
        var humans = Players.Values.Where(o => !o.IsBot && o.Joined).ToList();
        return who.StartsWith('#') && ushort.TryParse(who.AsSpan(1), out var id)
            ? humans.FirstOrDefault(o => o.Id == id)
            : humans.FirstOrDefault(o => o.Name.Replace(" ", "").Equals(who, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether the player is alive in the match (not dead, not waiting to respawn).</summary>
    public bool IsAlive(ushort id) => Match.Get(id)?.Life == PlayerLife.Alive;
}
