using System.Buffers.Binary;
using System.Diagnostics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Net;

namespace Drycastle.ShooterCore.Ice;

/// <summary>A carve op that took cells: the tile, the sphere (quarter-cells, grid frame) and the indexes of the cells it removed.</summary>
public readonly record struct IceCarve(IceTile Tile, CarveOp Op, int[] Cells);

/// <summary>
/// The client's copy of the ice (docs/ice.md, #512): the server's events about it, applied in the order it sent them. 36 IcePhase and 37 IceTick drive an
/// <see cref="IceCycle"/> follower; 242 HouseCarve and 243 HouseCells of an ice tile's grid index go to that tile's <see cref="HouseReplica"/> (the same desync check as a
/// house's: op seq, hash after, a 249 asked for). Events are queued and applied within a time budget a frame, and not at all while the follower's plan is being made, so
/// the order, and with it every hash, is the server's. Pure: the Godot node draws what <see cref="Drain"/> says changed.
/// </summary>
public sealed class IceReplica
{
    readonly IceSheet _sheet;
    readonly DestructionConfig _cfg;
    readonly HouseReplica?[] _tiles;
    readonly Queue<(EventKind Kind, byte[] Payload)> _queue = new();

    /// <summary><paramref name="melted"/>: the sheet is already Open (melted on the worker that built it).</summary>
    public IceReplica(IceSheet sheet, DestructionConfig cfg, bool melted = false)
    {
        _sheet = sheet; _cfg = cfg;
        _tiles = new HouseReplica?[sheet.Tiles.Count];
        Cycle = new IceCycle(sheet, 0, IceCycle.Worker(cfg.Ice), authoritative: false, melted);
    }

    public IceSheet Sheet => _sheet;
    public IceCycle Cycle { get; }
    /// <summary>Events waiting (held back by a plan being made, or by the frame's budget).</summary>
    public int Queued => _queue.Count;
    /// <summary>Asks the server for an ice tile's removed cells again (249, with the tile's grid index).</summary>
    public Action<ushort>? RequestResync { get; set; }

    /// <summary>Said for each carve op (a bullet, a blast, a vehicle) that took cells, as it is applied: the client's shards and crack sound. Not for a freeze or a thaw, nor a resync.</summary>
    public event Action<IceCarve>? Carved;

    /// <summary>Whether this event is the ice's: 36-38, or a carve or cells message of one of the sheet's tiles.</summary>
    public bool Accepts(EventKind kind, ReadOnlySpan<byte> payload) => kind switch
    {
        EventKind.IcePhase or EventKind.IceTick or EventKind.IceStart => true,
        EventKind.HouseCarve or EventKind.HouseCells => payload.Length >= 2 && _sheet.TileOfGrid(BinaryPrimitives.ReadUInt16LittleEndian(payload)) is not null,
        _ => false,
    };

    public void Enqueue(EventKind kind, byte[] payload) => _queue.Enqueue((kind, payload));

    /// <summary>
    /// Installs the plan if it is ready and applies queued events until the queue is empty, a plan is being made, or <paramref name="budgetMs"/> has passed. The positions
    /// of the tiles whose cells changed (ascending order not guaranteed, repeats possible) are added to <paramref name="changedTiles"/>. Returns events applied.
    /// </summary>
    public int Drain(List<int> changedTiles, double budgetMs = 2)
    {
        Cycle.Poll(changedTiles);
        var start = Stopwatch.GetTimestamp();
        var n = 0;
        while (!Cycle.Pending && _queue.Count > 0)
        {
            var (kind, payload) = _queue.Dequeue();
            Apply(kind, payload, changedTiles);
            n++;
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budgetMs) break;
        }
        return n;
    }

    void Apply(EventKind kind, byte[] payload, List<int> changed)
    {
        switch (kind)
        {
            case EventKind.IcePhase when IceCodec.DecodePhase(payload) is { } phase:
                if (phase.Reset) foreach (var t in _tiles) t?.Reset(); // whole first: the sheet melts it right after
                Cycle.OnPhase(phase);
                if (phase.Reset || phase.Join) for (var t = 0; t < _sheet.Tiles.Count; t++) changed.Add(t);
                break;
            case EventKind.IceTick when IceCodec.DecodeTick(payload) is { } tick:
                Cycle.OnTick(tick, changed);
                break;
            case EventKind.IceStart when HouseCodec.DecodeCells(payload) is { } start:
                Cycle.OnStartCells(start);
                break;
            case EventKind.HouseCarve when HouseCodec.DecodeCarve(payload) is { } carve && _sheet.TileOfGrid(carve.House) is { } tile:
            {
                var (outcome, r) = Of(tile).OnCarve(carve, _cfg);
                if (r != null) changed.Add(tile.Position);
                if (outcome == HouseReplica.CarveOutcome.Applied && r!.Carved.Length > 0) Carved?.Invoke(new IceCarve(tile, carve.Op, r.Carved));
                if (outcome == HouseReplica.CarveOutcome.Desync) RequestResync?.Invoke(carve.House);
                break;
            }
            case EventKind.HouseCells when HouseCodec.DecodeCells(payload) is { } cells && _sheet.TileOfGrid(cells.House) is { } tile:
                switch (Of(tile).OnCells(cells))
                {
                    case CatchUpStep.Done: changed.Add(tile.Position); break;
                    case CatchUpStep.Broken: changed.Add(tile.Position); RequestResync?.Invoke(cells.House); break;
                }
                break;
        }
    }

    HouseReplica Of(IceTile t) => _tiles[t.Position] ??= new HouseReplica(t.Cells);

    /// <summary>Asks again for every tile that is waiting for its cells (a 243 that never came).</summary>
    public void RetryResyncs()
    {
        for (var i = 0; i < _tiles.Length; i++)
            if (_tiles[i] is { AwaitingResync: true }) RequestResync?.Invoke(_sheet.Tiles[i].Grid.Index);
    }

    /// <summary>Leaving the server: nothing queued, every tile Open again (the next server sends its own state).</summary>
    public void Reset(List<int> changedTiles)
    {
        _queue.Clear();
        foreach (var t in _tiles) t?.Reset();
        Cycle.OnPhase(new IcePhaseMsg(IcePhase.Open, 0, IcePhaseFlags.Reset, -1));
        for (var t = 0; t < _sheet.Tiles.Count; t++) changedTiles.Add(t);
    }
}
