using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Fsm;

namespace Drycastle.ShooterCore.Ice;

/// <summary>Where the world's ice is in its year (docs/ice.md): the state of <see cref="IceCycle"/>.</summary>
public enum IcePhase { Open, Freezing, Frozen, Thawing }

/// <summary>Makes an <see cref="IcePlan"/> from a snapshot of the sheet: <see cref="IceCycle.Inline"/> at once (tests), <see cref="IceCycle.Worker"/> on a worker thread (the game).</summary>
public delegate Task<IcePlan> IcePlanner(IceSheet snapshot, IcePlanKind kind, uint seed);

/// <summary>
/// The ice's year (docs/ice.md, ADR 0048): when it snows the water freezes along a flood fill, when the snow stops the ice thaws along another. Owns the
/// <see cref="StateMachine{TState}"/> of <see cref="IcePhase"/> and the running <see cref="IcePlan"/>, and moves the <see cref="IceSheet"/>'s cells with them. One class for both
/// ends of the wire:
/// <list type="bullet">
/// <item><b>Authoritative</b> (the server): <see cref="Update"/> every tick with the weather. A new phase takes a snapshot of the cells and has the plan made from it (on a
/// worker); the plan's clock starts when it is ready, then every tick <see cref="Update"/> applies the cells that are due and says so (<see cref="Ticked"/>). Each change of
/// phase is said (<see cref="PhaseChanged"/>), at its place in the stream of carve ops, before the plan runs.</item>
/// <item><b>Follower</b> (a client): <see cref="OnPhase"/> and <see cref="OnTick"/> with what the server said, in the order it said it. The follower has no clock: it moves
/// the plan only to the ticks the server announces, so every carve op of the stream lands on exactly the state the server had. It makes the same plan from the same
/// snapshot (also on a worker) and holds still until it is ready (<see cref="Pending"/>: the caller keeps the later events back).</item>
/// </list>
/// Each cell is solid, and ground, the moment its plan applies it. A plan is made when a phase starts and is not remade: carves after it are not seeds or gaps in it.
/// </summary>
public sealed class IceCycle
{
    public static readonly StateMachineSpec<IcePhase> Spec = StateMachineSpec<IcePhase>.Define(
            "Ice.Phase", "The ice of the water bodies over the year: none, growing cell by cell while it snows, whole, melting away when the snow stops.", IcePhase.Open)
        .Allow(IcePhase.Open, IcePhase.Freezing)
        .Allow(IcePhase.Freezing, IcePhase.Frozen, IcePhase.Thawing)
        .Allow(IcePhase.Frozen, IcePhase.Thawing)
        .Allow(IcePhase.Thawing, IcePhase.Open, IcePhase.Freezing)
        .Note(IcePhase.Open, "No ice: every cell removed, the water reads as water. Snow starts the freeze.")
        .Note(IcePhase.Freezing, "Cells grow along the freeze plan (shore, seeds, standing ice); each is solid the moment it grows. Ends in Frozen when the last has; the snow stopping starts a thaw from the state it has.")
        .Note(IcePhase.Frozen, "Whole (or as carved). Holes stay until it thaws. The snow stopping starts the thaw.")
        .Note(IcePhase.Thawing, "Cells melt along the thaw plan (holes and seeds first); ends in Open when the last has. Snow returning starts a freeze from the state it has.")
        .Build();

    readonly IceSheet _sheet;
    readonly uint _seed;
    readonly IcePlanner _planner;
    readonly bool _authoritative;
    readonly StateMachine<IcePhase> _phase = new(Spec);
    readonly Dictionary<int, StartTile> _startTiles = [];
    int _plans;
    uint _planSeed;
    IcePlan? _plan;
    Task<IcePlan>? _pending;
    IceSheet? _start;
    double _clock;

    sealed class StartTile { public HouseCells Cells = null!; public readonly HouseCellsCatchUp CatchUp = new(); }

    /// <summary>
    /// Starts Open: melts the whole <paramref name="sheet"/> unless <paramref name="melted"/> (the caller already did, on its worker: a melt is a few milliseconds). A
    /// follower's <paramref name="seed"/> is not used: it takes the server's, sent with each phase.
    /// </summary>
    public IceCycle(IceSheet sheet, uint seed, IcePlanner planner, bool authoritative, bool melted = false)
    {
        _sheet = sheet; _seed = seed; _planner = planner; _authoritative = authoritative;
        if (!melted) sheet.Reset();
    }

    /// <summary>Plans at once, on the caller's thread (tests, tools).</summary>
    public static IcePlanner Inline(IceSection cfg) => (s, k, seed) => Task.FromResult(IcePlan.Plan(k, s, seed, cfg));

    /// <summary>Plans on a worker thread: the village's plan takes 0.3 s (Release) and must not stop a frame.</summary>
    public static IcePlanner Worker(IceSection cfg) => (s, k, seed) => Task.Run(() => IcePlan.Plan(k, s, seed, cfg));

    public IcePhase Phase => _phase.Current;
    /// <summary>The running plan (Freezing or Thawing, once it is made), else null.</summary>
    public IcePlan? Plan => _plan;
    /// <summary>The plan of the phase is being made: the clock waits, a follower holds the later events back.</summary>
    public bool Pending => _pending is not null;
    /// <summary>The seed of the current (or last) plan.</summary>
    public uint PlanSeed => _planSeed;
    /// <summary>The plan's tick now (-1 while it is pending or there is none).</summary>
    public int Tick => _plan?.Tick ?? -1;
    /// <summary>The state the running plan was made from (the sheet as it was when the phase started), for a joiner; null when no plan runs.</summary>
    public IceSheet? Start => _start;

    /// <summary>Raised for every change of phase, at once (a round reset too). The server sends it.</summary>
    public event Action<IcePhaseMsg>? PhaseChanged;
    /// <summary>Raised when the plan's tick moved (the new tick). The server sends it.</summary>
    public event Action<int>? Ticked;

    /// <summary>The seed of plan number <paramref name="n"/> (1 for the first).</summary>
    public uint SeedOf(int n) => IcePlan.Hash(_seed, (uint)n, 0x1CE);

    // ---- the server ----

    /// <summary>
    /// Advances by <paramref name="dt"/> seconds with the weather (<paramref name="snowing"/>): installs a plan that is ready, applies the cells that are due (their tiles are
    /// added to <paramref name="changedTiles"/>) and moves the phase. True when the phase changed.
    /// </summary>
    public bool Update(double dt, bool snowing, List<int>? changedTiles = null)
    {
        var before = Phase;
        var installed = Complete(changedTiles);   // its clock starts now: no time passes for it in this update
        if (!installed && _plan is { Done: false } p && p.Tick >= 0)
        {
            _clock += dt;
            Advance(p, (int)(_clock * 1000 / IcePlan.TickMs), changedTiles);
        }
        switch (Phase)
        {
            case IcePhase.Open:
                if (snowing) Begin(IcePhase.Freezing);
                break;
            case IcePhase.Freezing:
                if (_plan is { Done: true }) Finish(IcePhase.Frozen);
                else if (!snowing) Begin(IcePhase.Thawing);
                break;
            case IcePhase.Frozen:
                if (!snowing) Begin(IcePhase.Thawing);
                break;
            case IcePhase.Thawing:
                if (_plan is { Done: true }) Finish(IcePhase.Open);
                else if (snowing) Begin(IcePhase.Freezing);
                break;
        }
        Complete(changedTiles);   // a plan that was made at once (an inline planner) runs from this update
        return Phase != before;
    }

    /// <summary>A new round: every cell removed, op counts 0, no plan; the phase is Open (the weather then starts a freeze if it snows). Said to everyone.</summary>
    public void RoundReset()
    {
        Cancel();
        _sheet.Reset();
        _phase.Reset(IcePhase.Open);
        PhaseChanged?.Invoke(new IcePhaseMsg(IcePhase.Open, 0, IcePhaseFlags.Reset, -1));
    }

    void Begin(IcePhase next)
    {
        Cancel();
        _planSeed = SeedOf(++_plans);
        _phase.Enter(next);
        StartPlan(next == IcePhase.Freezing ? IcePlanKind.Freeze : IcePlanKind.Thaw, _planSeed, _sheet.Snapshot());
        PhaseChanged?.Invoke(new IcePhaseMsg(next, _planSeed, IcePhaseFlags.None, -1));
    }

    void Finish(IcePhase next)
    {
        Cancel();
        _phase.Enter(next);
        PhaseChanged?.Invoke(new IcePhaseMsg(next, 0, IcePhaseFlags.None, -1));
    }

    void StartPlan(IcePlanKind kind, uint seed, IceSheet start)
    {
        _start = start;
        _pending = _planner(start, kind, seed);
    }

    void Cancel() { _pending = null; _plan = null; _start = null; _clock = 0; }

    /// <summary>The plan, if it is ready now: installed (the server starts its clock at tick 0, a joiner skips to the tick it joined at).</summary>
    bool Complete(List<int>? changedTiles)
    {
        if (_pending is not { IsCompleted: true } done) return false;
        _pending = null;
        _plan = done.GetAwaiter().GetResult();
        _clock = 0;
        if (_authoritative) Advance(_plan, 0, changedTiles);
        return true;
    }

    void Advance(IcePlan plan, int tick, List<int>? changedTiles)
    {
        var at = plan.Tick;
        plan.Advance(_sheet, tick, changedTiles);
        if (plan.Tick != at) Ticked?.Invoke(plan.Tick);
    }

    // ---- a client ----

    /// <summary>Installs the plan when it is ready. True when it has just become ready (the caller may go on with the events it held back).</summary>
    public bool Poll(List<int>? changedTiles = null) => Complete(changedTiles);

    /// <summary>A joiner: one message of a tile's start state (the removed runs when the plan started), before the <see cref="OnPhase"/> it belongs to.</summary>
    public void OnStartCells(HouseCellsMsg m)
    {
        if (_sheet.TileOfGrid(m.House) is not { } tile) return;
        if (!_startTiles.TryGetValue(tile.Position, out var st)) _startTiles[tile.Position] = st = new StartTile { Cells = new HouseCells(tile.Grid) };
        st.CatchUp.Add(m, st.Cells);
    }

    /// <summary>
    /// The server's phase message. A Freezing or Thawing makes its plan from a snapshot of the sheet (on a worker: <see cref="Pending"/> until it is ready). A joiner's
    /// (<see cref="IcePhaseMsg.Join"/>) first sets the sheet to the state the plan was made from, which came before it, and then gets the ticks and ops since as any
    /// follower: so it ends in the server's state with the server's hashes all along. A Frozen joiner gets the sheet's tiles as 243 messages after.
    /// </summary>
    public void OnPhase(IcePhaseMsg m)
    {
        Cancel();
        if (m.Reset)
        {
            _startTiles.Clear();
            _sheet.Reset();
            _phase.Reset(IcePhase.Open);
            return;
        }
        if (m.Join)
        {
            if ((m.Flags & IcePhaseFlags.Removed) != 0) _sheet.Reset(); else _sheet.Restore();
            foreach (var (pos, st) in _startTiles) _sheet.Tiles[pos].Cells.CopyFrom(st.Cells);
            _phase.Reset(m.Phase);
        }
        else _phase.Enter(m.Phase);
        _startTiles.Clear();
        _planSeed = m.Seed;
        if (m.Phase is IcePhase.Freezing or IcePhase.Thawing)
            StartPlan(m.Phase == IcePhase.Freezing ? IcePlanKind.Freeze : IcePlanKind.Thaw, m.Seed, _sheet.Snapshot());
    }

    /// <summary>The server's plan tick: the plan's cells up to it are applied. Nothing when no plan runs.</summary>
    public void OnTick(int tick, List<int>? changedTiles = null)
    {
        if (_plan is { } p) p.Advance(_sheet, tick, changedTiles);
    }

    // ---- a joiner's catch-up ----

    /// <summary>
    /// What a joiner needs, taken now (cheap: a snapshot of the cells): null when the ice is Open. <see cref="IceJoin.Encode"/> turns it into messages on a worker;
    /// <see cref="IceStream"/> adds what the others saw since.
    /// </summary>
    public IceJoin? CaptureJoin()
    {
        if (Phase == IcePhase.Open) return null;
        var plan = Phase is IcePhase.Freezing or IcePhase.Thawing && _start is not null;
        var state = plan ? _start! : _sheet.Snapshot();   // the plan's start state is never changed after it is made
        var flags = IcePhaseFlags.Join;
        if (MostlyRemoved(state)) flags |= IcePhaseFlags.Removed;
        return new IceJoin(state, plan, new IcePhaseMsg(Phase, _planSeed, flags, -1));
    }

    /// <summary>More tiles fully removed than whole: the default a joiner's tiles start from, so fewer have to be sent.</summary>
    internal static bool MostlyRemoved(IceSheet s)
    {
        int removed = 0, whole = 0;
        foreach (var t in s.Tiles)
        {
            if (t.Cells.RemovedCount == t.CellCount) removed++;
            else if (t.Cells.RemovedCount == 0) whole++;
        }
        return removed >= whole;
    }
}

/// <summary>
/// The ice as a joiner needs it (<see cref="IceCycle.CaptureJoin"/>): for a Freezing or Thawing the state its plan was made from, for Frozen the sheet now, and the phase
/// message that says which default the tiles without a message have. Immutable once taken, so <see cref="Encode"/> can run on a worker.
/// </summary>
public sealed class IceJoin
{
    readonly IceSheet _state;

    internal IceJoin(IceSheet state, bool planState, IcePhaseMsg phase) { _state = state; PlanState = planState; Phase = phase; }

    /// <summary>The 36 message: it follows <see cref="Encode"/>'s 38 messages (<see cref="PlanState"/>) or goes before its 243 messages (Frozen).</summary>
    public IcePhaseMsg Phase { get; }
    /// <summary>The messages are the plan's start state (38, before the phase message), else the sheet's tiles (243, after it).</summary>
    public bool PlanState { get; }

    /// <summary>The messages of the tiles that are not the default, or that have seen an op (their op count must match). Thread-safe.</summary>
    public List<byte[]> Encode()
    {
        var removed = (Phase.Flags & IcePhaseFlags.Removed) != 0;
        var all = new List<byte[]>();
        foreach (var t in _state.Tiles)
            if (t.Cells.RemovedCount != (removed ? t.CellCount : 0) || t.Cells.OpSeq != 0) all.AddRange(HouseCodec.EncodeCells(t.Cells));
        return all;
    }
}
