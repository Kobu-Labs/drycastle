using Godot;
using Drycastle.Shooter.Vehicles;
using Drycastle.ShooterCore.Citizens;
using Drycastle.ShooterCore.Colliders;
using Drycastle.ShooterCore.Mining;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Waters;
using Drycastle.ShooterCore.Wildlife;
using Drycastle.ShooterServer.Persistence;


namespace Drycastle.Shooter.Net.Server.MineralLog;

/// <summary>
/// Finding minerals on the server (#401, GLOSSARY "Mineral node", "Find"). The world has mineral nodes (crystals); a player holds the interact key at one and the client sends
/// <see cref="EventKind.MineralPick"/>. The server checks reach, that the mineral is active now (<see cref="MineralActivity"/>: each mineral has its own criteria) and that the player
/// has not found it and that the node is not under ice (a node on the bed of a frozen water body needs a hole, `Water.UnderIce`), then records the find in the <see cref="MineralBook"/> (so the place among the finders needs no database) and queues it to the store. The book is replayed from the
/// store at start; a pick before it is read is ignored. Only stored players find (like the Hunter's Log, guests and bots are not logged). Static nodes never go away; a dynamic one (a creature's drop, GLOSSARY "Mineral") lies for anybody until its minute (Nazium: two) is over or the round ends; a Bloodstone also goes with its first taker. Nodes are the same for
/// everyone; the nodes and whether each is active go to everyone (changes only), the finds to their owner.
/// </summary>
internal sealed class MineralsServer
{
    const double LoadRetrySeconds = 5;

    readonly ServerContext _ctx;
    readonly IProgressionStore? _store;
    readonly Func<IReadOnlyList<MineralDrop>> _drops;
    readonly Func<IReadOnlyList<MineralNodeSpec>> _statics;
    readonly Func<bool> _holyMassPeaceful;
    readonly Func<bool> _storm;
    readonly Func<bool> _snow;
    readonly Water? _water;
    readonly Func<IReadOnlyList<System.Numerics.Vector3>>? _opalSpots;
    readonly Random? _rng;
    readonly Func<WorldQuery>? _query;

    /// <summary>The bunkers that have their Nazium this round.</summary>
    readonly HashSet<string> _naziumIn = new();

    MineralBook? _book;
    Task<IReadOnlyList<MineralFind>>? _load;
    double _retryAt;
    MineralNodeSet? _nodes;
    bool[] _active = Array.Empty<bool>();
    double _nextCheck;

    /// <param name="drops">The drops that already lie in the world (a drop cannot come before the nodes, but never lose one).</param>
    /// <param name="statics">The static nodes of the map (mineral_nodes.json, set in the editor's edits).</param>
    /// <param name="storm">A thunderstorm is on (<see cref="Drycastle.Shooter.Net.Server.Weather.WeatherServer.Storm"/>): Thundernite's rule.</param>
    /// <param name="snow">It is snowing (<see cref="Drycastle.Shooter.Net.Server.Weather.WeatherServer.Snow"/>): Frostbite's rule.</param>
    /// <param name="water">The map's water, whose ice sheet says whether a node on a bed is under ice (a pick is refused then).</param>
    /// <param name="opalSpots">Where the opal can stand: a spot in each hollow house (<see cref="Drycastle.ShooterCore.Buildings.HouseRooms"/>); each round it is in one of them, at random.</param>
    /// <param name="query">The world's rays: the ground a Bloodstone lies on and the floor under Nazium.</param>
    /// <param name="holyMassPeaceful">A Holy Mass was completed with no pastor killed, within holystone_seconds (60 s), and this round has not ended nor a new Mass begun (Holystone's rule, <see cref="HolyMassEvent.Peaceful"/>).</param>
    public MineralsServer(ServerContext ctx, IProgressionStore? store, Func<IReadOnlyList<MineralDrop>> drops, Func<IReadOnlyList<MineralNodeSpec>> statics, Func<bool> holyMassPeaceful, Func<bool> storm, Func<bool>? snow = null, Water? water = null, Func<IReadOnlyList<System.Numerics.Vector3>>? opalSpots = null, Random? rng = null, Func<WorldQuery>? query = null)
    {
        _opalSpots = opalSpots; _rng = rng; _query = query;
        _ctx = ctx; _store = store; _drops = drops; _statics = statics; _holyMassPeaceful = holyMassPeaceful; _storm = storm; _snow = snow ?? (() => false); _water = water;
    }

    /// <summary>Once a tick: builds the nodes (once the spawns are known), loads the book, sends the finds to joiners and the nodes when an activity changed.</summary>
    public void Tick(bool spawnsKnown)
    {
        if (_nodes == null && _ctx.Tick >= 4 && spawnsKnown) BuildNodes();
        if (_book == null) LoadBook();
        else foreach (var c in _ctx.Connections)
            if (!c.FindsSent && c.Joined && c.Profile is { Persist: true } p) { c.FindsSent = true; SendFinds(c, p.DbId, 255); }
        if (_nodes != null && _ctx.Now >= _nextCheck)
        {
            _nextCheck = _ctx.Now + 1;
            if (_nodes.Expire(_ctx.Now).Count > 0) NodesChanged(); // a drop's minute is over: it burns away
            var now = ActiveNow();
            if (!now.SequenceEqual(_active)) { _active = now; _ctx.Broadcast(EventKind.MineralNodes, NodesPayload()); }
        }
    }

    /// <summary>The static nodes the map names (mineral_nodes.json: the places #389 to #397 each bring theirs), then the drops that already lie in the world.</summary>
    void BuildNodes()
    {
        _nodes = new MineralNodeSet();
        var added = MineralNodeFile.AddTo(_nodes, _statics(), m => GD.PrintErr($"server: mineral node skipped, {m}"));
        GD.Print($"server: {added} mineral node(s)");
        PlaceOpal();
        _active = ActiveNow();
        foreach (var d in _drops()) _nodes.AddDrop(d);
    }

    /// <summary>The opal of the round stands in a random hollow house until the round ends. A map without hollow houses has none.</summary>
    void PlaceOpal()
    {
        if (_opalSpots?.Invoke() is not { Count: > 0 } spots || _rng == null) return;
        if (_nodes!.AddForRound("opal", spots[_rng.Next(spots.Count)]) is { } node) GD.Print($"server: opal in a house at ({node.Position.X:F0}, {node.Position.Y:F0}, {node.Position.Z:F0})");
    }

    /// <summary>What the activity rules look at, read from the server's other parts.</summary>
    MineralWorld World() => new(HolyMassPeaceful: _holyMassPeaceful(), Storm: _storm(), Snow: _snow());

    bool[] ActiveNow() { var world = World(); return _nodes!.Nodes.Select(n => MineralActivity.IsActive(n.MineralId, world)).ToArray(); }

    byte[] NodesPayload() => MineralRules.EncodeNodes(_nodes!.Nodes.Select((n, i) => (n, _active[i])).ToList());

    /// <summary>The nodes changed (a drop came or went): everyone gets the whole set again.</summary>
    void NodesChanged()
    {
        _active = ActiveNow();
        _ctx.Broadcast(EventKind.MineralNodes, NodesPayload());
    }

    /// <summary>A dropped mineral (a dead Phoenix's, <see cref="WildlifeKeeper.MineralDropped"/>; senin from a burnt harvester bale) lies where it was left as a node anybody can take, for a minute (GLOSSARY "Mineral").</summary>
    public void OnDropped(MineralDrop drop)
    {
        if (_nodes == null) return;
        if (_nodes.AddDrop(drop, _ctx.Now) is { } node) { NodesChanged(); GD.Print($"server: {drop.MineralId} lies as mineral node {node.Id} at ({drop.At.X:F0}, {drop.At.Y:F0}, {drop.At.Z:F0})"); }
        else GD.PrintErr($"server: no free mineral node id for the dropped {drop.MineralId}");
    }

    /// <summary>An enemy player was killed at <paramref name="at"/>: by chance a Bloodstone lies on the ground under them (<see cref="MineralRules.RollBloodstone"/>). Over no ground: none.</summary>
    public void OnPlayerKill(Vector3 at)
    {
        if (_nodes == null || _rng == null || MineralRules.RollBloodstone(_rng, at.ToNumerics()) is not { } drop) return;
        if (_query?.Invoke().Ground(MoverKind.Player, at, 1f, 500f) is { } ground) OnDropped(drop with { At = ground.Position.ToNumerics() });
    }

    /// <summary>A bunker holds enough killed players (<see cref="MineralRules.NaziumCorpses"/>): Nazium stands on the floor where the newest lies for <see cref="MineralRules.NaziumSeconds"/>. Once a round per bunker.</summary>
    public void OnBunkerFull(string bunker, Vector3 at)
    {
        if (_nodes == null || _naziumIn.Contains(bunker)) return;
        var floor = _query?.Invoke().Ground(MoverKind.Player, at, 1f, 5f) is { } ground ? ground.Position : at;
        if (_nodes.AddDrop(new MineralDrop(MineralRules.NaziumId, floor.ToNumerics(), 0), _ctx.Now, MineralRules.NaziumSeconds) is not { } node) { GD.PrintErr("server: no free mineral node id for nazium"); return; }
        _naziumIn.Add(bunker);
        NodesChanged();
        GD.Print($"server: nazium in bunker {bunker} as mineral node {node.Id}");
    }

    /// <summary>A round starts: the drops of the last one are gone and the opal moves to another house.</summary>
    public void RoundStart()
    {
        if (_nodes == null) return;
        _naziumIn.Clear();
        var gone = _nodes.ClearDrops();
        var before = _nodes.Nodes.Count;
        PlaceOpal();
        if (gone || _nodes.Nodes.Count > before) NodesChanged();
    }

    void LoadBook()
    {
        if (_load == null)
        {
            if (_ctx.Now < _retryAt) return;
            if (_store == null) { _book = new MineralBook(); return; } // no store: every player is a guest, nothing is found
            _load = _store.Minerals.GetAllAsync();
            return;
        }
        if (!_load.IsCompleted) return;
        if (!_load.IsCompletedSuccessfully)
        {
            GD.PrintErr($"server: the mineral log could not be read, retrying: {_load.Exception?.GetBaseException().Message}");
            _load = null;
            _retryAt = _ctx.Now + LoadRetrySeconds;
            return;
        }
        var rows = _load.Result;
        _book = MineralBook.From(rows);
        _load = null;
        GD.Print($"server: mineral log loaded, {rows.Count} finds replayed");
    }

    /// <summary>Join: the nodes (the finds follow from <see cref="Tick"/> once the book is there).</summary>
    public void SendOnJoin(ServerClient c)
    {
        c.FindsSent = false;
        if (_nodes != null) _ctx.SendEvent(c, EventKind.MineralNodes, NodesPayload());
    }

    void SendFinds(ServerClient c, long playerId, byte justFound) =>
        _ctx.SendEvent(c, EventKind.MineralFinds, MineralRules.EncodeFinds(_book!.RanksOf(playerId), justFound));

    /// <summary>A client held the key at a node: the server checks the player, the reach, the activity and the once-only rule.</summary>
    public void OnPick(ServerClient c, byte[] payload)
    {
        if (!MineralRules.TryDecodePick(payload, out var id) || _book is not { } book || _nodes == null) return;
        if (c.IsBot || c.W == null || c.Car != null || !_ctx.IsAlive(c.Id) || c.Profile is not { Persist: true } p) return;
        var node = _nodes.Find(id);
        var underIce = node != null && _water?.UnderIce(node.Position, MineralRules.UnderIceRadiusM) == true; // the sheet is the server's own: a frozen body over the node
        var result = book.Check(p.DbId, node, node != null && MineralActivity.IsActive(node.MineralId, World()), c.Body.GlobalPosition.ToNumerics(), underIce: underIce);
        if (result != MineralPickResult.Ok || node == null)
        {
            GD.Print($"server: {c.Name} mineral node {id} not taken: {result}");
            return;
        }
        var rank = book.Add(p.DbId, node.MineralId);
        _ = _store!.Minerals.AppendAsync(new MineralFind(p.DbId, node.MineralId, DateTime.UtcNow));
        SendFinds(c, p.DbId, (byte)MineralRules.IndexOf(node.MineralId));
        GD.Print($"server: {c.Name} found {node.MineralId}, {MineralFormat.Ordinal(rank)} finder");
        if (MineralRules.TakenByOne(node.MineralId) && _nodes.Remove(node.Id)) NodesChanged(); // one taker, then it is gone for everyone
    }
}
