using Godot;
using Drycastle.Shooter.Net.Server;
using Drycastle.Shooter.Vehicles;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Chat;
using Drycastle.ShooterCore.Ice;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Waters;
using Drycastle.ShooterCore.Weapons;
using NVec3 = System.Numerics.Vector3;

namespace Drycastle.Shooter.Ice;

/// <summary>
/// The ice sheet on the server (docs/ice.md, #512). The sheet is built on a worker right after the map loads (188 tiles, 2.9 M cells: seconds, never on the main thread) and
/// handed to <see cref="Water.Ice"/>, so the movement of players and vehicles reads it. The <see cref="IceCycle"/> follows the weather (<c>snow</c>: Freezing, else Thawing),
/// unless an admin forced it (<c>/ice freeze|thaw</c>, forgotten when the weather changes); its plans are made on a worker. Everything the ice says goes through one ordered
/// <see cref="IceStream"/> (36 phase, 37 tick, 242 carve) to the clients that are up to date; a joiner gets the state and the stream so far, encoded on a worker, and is
/// added to the clients once it has it. What carves it: a blast (every path that carves houses, <see cref="Blast"/>), a bullet's end (<see cref="Shot"/>, a small op) and the box of a
/// heavy vehicle (<c>breaks_ice</c>, once a tick): the last two are batched and sent at the tick's end (<see cref="Flush"/>), an op that would take nothing is not made. The
/// server's collider follows the cells (<see cref="IceColliders"/>).
/// </summary>
internal sealed class IceServer
{
    /// <summary>Carve ops (bullets and vehicles) made in one tick at most: more wait for the next ones (they are the same cells, again).</summary>
    const int MaxQueuedPerTick = 512;

    sealed class Joining
    {
        public required ServerClient Client;
        public required IceJoinJob Job;
        public required Task<List<byte[]>> Encoded;
    }

    readonly ServerContext _ctx;
    readonly DestructionConfig _cfg;
    readonly Water _water;
    readonly Func<bool> _snow;
    readonly Func<IReadOnlyList<ServerCar>> _cars;
    readonly Node3D? _mapRoot;
    readonly uint _seed;
    readonly Task<IceSheet>? _build;
    IceSheet? _sheet;
    IceCycle? _cycle;
    IceStream? _stream;
    IceColliders? _colliders;
    /// <summary>The admin's choice (true: freeze, false: thaw), until the weather changes.</summary>
    bool? _admin;
    bool _lastSnow;
    readonly List<int> _changed = [];
    readonly HashSet<ServerClient> _ready = [];
    readonly List<Joining> _joining = [];
    readonly List<IceTile> _near = [];
    readonly List<(IceTile Tile, CarveOp Op)> _queued = [];
    readonly HashSet<(int Tile, CarveOp Op)> _queuedSet = [];

    /// <param name="firstIndex">The wire index of tile 0: the number of house grids (the fences use their own events).</param>
    public IceServer(ServerContext ctx, DestructionConfig cfg, Water water, int firstIndex, bool arenaMode, Func<bool> snowing, Func<IReadOnlyList<ServerCar>> cars, Node3D? mapRoot, uint seed)
    {
        _ctx = ctx; _cfg = cfg; _water = water; _snow = snowing; _cars = cars; _mapRoot = mapRoot; _seed = seed;
        if (arenaMode || !cfg.Enabled || water.Bodies.Count == 0) return;
        _build = Task.Run(() => { var s = IceSheet.Build(water, firstIndex); s.Reset(); return s; });
    }

    /// <summary>Whether this map has water to freeze and the ice is not off.</summary>
    public bool On => _build != null;

    public IcePhase? Phase => _cycle?.Phase;

    // ---- the clock ----

    /// <summary>Once a game tick: installs the built sheet, steps the cycle on the weather, hands the joiners their catch-up and the colliders their turn.</summary>
    public void Tick(double dt)
    {
        if (_build == null) return;
        if (_cycle == null && !Start()) return;
        var snow = _snow();
        if (snow != _lastSnow) { _lastSnow = snow; _admin = null; }
        _changed.Clear();
        _cycle!.Update(dt, _admin ?? snow, _changed);
        if (_colliders != null) foreach (var t in _changed) _colliders.Mark(t);
        Joins();
        _colliders?.Process(Time.GetTicksMsec() * 0.001);
    }

    bool Start()
    {
        if (!_build!.IsCompleted) return false;
        if (_build.IsFaulted)
        {
            GD.PrintErr($"server: the ice sheet could not be built: {_build.Exception?.GetBaseException().Message}; no ice this session");
            return false;
        }
        _sheet = _build.Result;
        if (_sheet.Tiles.Count == 0) return false;
        _water.Ice.Sheet = _sheet;
        _cycle = new IceCycle(_sheet, _seed, IceCycle.Worker(_cfg.Ice), authoritative: true, melted: true);
        _stream = new IceStream(_cycle);
        _stream.Said += Said;
        if (_mapRoot != null) _colliders = new IceColliders(_sheet, _mapRoot);
        _lastSnow = _snow();
        GD.Print($"server: ice sheet ready, {_sheet.Tiles.Count} tiles, {_sheet.CellCount} cells");
        return true;
    }

    void Said(EventKind kind, byte[] payload)
    {
        foreach (var c in _ctx.Roster)
            if (_ready.Contains(c)) _ctx.SendEvent(c, kind, payload);
    }

    // ---- what carves ----

    /// <summary>A blast at <paramref name="at"/> (Godot world) of <paramref name="splashRadius"/> from <paramref name="source"/>: it carves its radius of house_destruction.json (0 = none), at once.</summary>
    public void Blast(Vector3 at, float splashRadius, BlastSource source)
    {
        if (_cycle == null) return;
        var r = _cfg.CarveRadius(source, splashRadius);
        if (r > 0) Carve(at, r, queue: false);
    }

    /// <summary>A sphere of <paramref name="radiusM"/> at <paramref name="at"/> (Godot world), at once (an admin test). Returns how many tiles it took cells from.</summary>
    public int CarveNow(Vector3 at, float radiusM) => _cycle == null ? 0 : Carve(at, radiusM, queue: false);

    /// <summary>A round that flew <paramref name="length"/> m from <paramref name="from"/> along <paramref name="dir"/> (Godot world) to where it stopped: if that is the ice, a small op there.</summary>
    public void Shot(NVec3 from, NVec3 dir, float length)
    {
        if (_cycle is not { Phase: not IcePhase.Open } || !(length > 0)) return;
        var end = new Vector3(from.X + dir.X * length, from.Y + dir.Y * length, from.Z + dir.Z * length);
        if (_water.BodyAt(end.X, end.Z) is not { } body || MathF.Abs(end.Y - body.SurfaceY) > 1.5f) return;
        Carve(end, _cfg.Ice.BulletRadiusM, queue: true);
    }

    /// <summary>Once a tick, after everything shot or drove: the heavy vehicles break what is under them, then the tick's batched ops go out, each tile once per op, and the colliders are told.</summary>
    public void Flush()
    {
        if (_cycle is not { Phase: not IcePhase.Open }) return;
        foreach (var car in _cars()) Break(car);
        foreach (var (tile, op) in _queued)
            if (tile.Cells.Carves(op, _cfg)) ApplyOp(tile, op);   // an earlier op of this batch may have taken them
        _queued.Clear(); _queuedSet.Clear();
    }

    /// <summary>A <c>breaks_ice</c> vehicle: spheres along its box, as wide as it is, at its feet.</summary>
    void Break(ServerCar car)
    {
        if (car.Def is not { BreaksIce: true } def || car.Flies) return;
        var p = car.GlobalPosition;
        if (_water.BodyAt(p.X, p.Z) is not { } body || MathF.Abs(p.Y - body.SurfaceY) > 2f) return;
        var r = MathF.Max(def.HalfWidth, 0.6f);
        var n = (int)MathF.Ceiling(def.HalfLength / r);
        var fwd = car.Forward;
        for (var k = -n; k <= n; k++) Carve(p + fwd * (k * r), r, queue: true);
    }

    int Carve(Vector3 at, float radiusM, bool queue)
    {
        _near.Clear();
        _sheet!.TilesNear(at.X, at.Z, radiusM, _near);
        var map = new NVec3(at.X, -at.Z, at.Y);
        var n = 0;
        foreach (var t in _near)
        {
            if (CarveOp.From(t.Grid, map, radiusM) is not { } op || !t.Cells.Carves(op, _cfg)) continue;
            n++;
            if (!queue) ApplyOp(t, op);
            else if (_queued.Count < MaxQueuedPerTick && _queuedSet.Add((t.Position, op))) _queued.Add((t, op));
        }
        return n;
    }

    void ApplyOp(IceTile t, CarveOp op)
    {
        var result = t.Cells.Apply(op, _cfg);
        _stream!.Carved(new HouseCarveMsg(t.Grid.Index, t.Cells.OpSeq, op, result.Hash)); // every op, even one that took nothing: the clients count them too
        if (result.Carved.Length > 0) _colliders?.Mark(t.Position);
    }

    // ---- rounds and catch-up ----

    /// <summary>A new round: the admin's choice forgotten, the ice melted for everyone; it follows the weather again from the next tick.</summary>
    public void RoundStart()
    {
        _admin = null;
        if (_cycle == null) return;
        _queued.Clear(); _queuedSet.Clear();
        _cycle.RoundReset();
        _colliders?.MarkAll();
    }

    /// <summary>A joiner: nothing when the ice is Open, else the state and the stream so far (on a worker); until then it is sent nothing else of the ice.</summary>
    public void SendOnJoin(ServerClient c)
    {
        if (!On || c.IsBot) return;   // a bot has no connection
        if (_stream == null) { _ready.Add(c); return; }   // the sheet is not built: whatever the ice says first, it hears
        Begin(c);
    }

    void Begin(ServerClient c)
    {
        if (_stream!.BeginJoin() is not { } job) { _ready.Add(c); return; }
        _joining.Add(new Joining { Client = c, Job = job, Encoded = Task.Run(job.Join.Encode) });
    }

    void Joins()
    {
        _ready.RemoveWhere(c => !_ctx.Players.ContainsKey(c.Id));
        for (var i = _joining.Count - 1; i >= 0; i--)
        {
            var j = _joining[i];
            if (!j.Encoded.IsCompleted) continue;
            _joining.RemoveAt(i);
            if (!_ctx.Players.ContainsKey(j.Client.Id)) { _stream!.Abandon(j.Job); continue; }
            if (j.Encoded.IsFaulted)
            {
                GD.PrintErr($"server: the ice catch-up of {j.Client.Name} failed: {j.Encoded.Exception?.GetBaseException().Message}");
                _stream!.Abandon(j.Job);
                _ready.Add(j.Client);
                continue;
            }
            var events = _stream!.Complete(j.Job, j.Encoded.Result);
            if (events == null) { Begin(j.Client); continue; }   // the phase changed while it was encoded: take it again
            foreach (var (kind, payload) in events) _ctx.SendEvent(j.Client, kind, payload);
            _ready.Add(j.Client);
        }
    }

    /// <summary>A client's tile differs from the server's (u16 grid index): it gets the tile's removed cells.</summary>
    public void OnResync(ServerClient c, byte[] payload)
    {
        if (_sheet == null || HouseCodec.DecodeResync(payload) is not { } i || _sheet.TileOfGrid(i) is not { } tile) return;
        foreach (var m in HouseCodec.EncodeCells(tile.Cells)) _ctx.SendEvent(c, EventKind.HouseCells, m);
    }

    // ---- admin ----

    /// <summary>"/ice freeze|thaw": the ice freezes or thaws now, until the weather changes (the next weather or round).</summary>
    public void Chat(ServerClient c, IReadOnlyList<string> args)
    {
        if (!On) { _ctx.ChatTo(c, ChatLineKind.Error, "The ice is off: this map has no water, or house_destruction.json turns it off."); return; }
        if (_cycle == null) { _ctx.ChatTo(c, ChatLineKind.Error, "The ice sheet is still being built; try again in a few seconds."); return; }
        if (args.Count == 0) { _ctx.ChatTo(c, ChatLineKind.Info, $"The ice is {_cycle.Phase}{(_admin is { } a ? $" ({(a ? "freeze" : "thaw")} forced)" : "")}."); return; }
        _admin = args[0] == "freeze";
        _ctx.ChatTo(c, ChatLineKind.Info, $"{c.Name} made the ice {(_admin == true ? "freeze" : "thaw")} until the weather changes.");
    }
}
