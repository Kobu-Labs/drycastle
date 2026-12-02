using Drycastle.ShooterCore.Buildings.Destruction;

namespace Drycastle.ShooterCore.Ice;

/// <summary>Which way a plan moves the ice: cells melt (Thaw) or grow (Freeze).</summary>
public enum IcePlanKind { Thaw, Freeze }

/// <summary>
/// The freeze or the thaw: a plan of when each cell of an <see cref="IceSheet"/> changes, as a pure function of (the sheet's removed cells when it is planned, a u32
/// seed, the config). Both are flood fills from seeds, one the mirror of the other (docs/ice.md):
/// <list type="bullet">
/// <item><b>Thaw</b>: a cell melts at <c>distance * thaw_step_s + noise</c>, distance being the steps (4-neighbour, across tile borders of one body) over intact cells to the
/// nearest <b>seed</b>: one of <c>thaw_seeds_per_tile</c> cells each tile picks from the seed, or any cell already removed (a hole).</item>
/// <item><b>Freeze</b>: a removed cell grows back at <c>distance * freeze_step_s + noise</c>, distance being the steps over removed cells to the nearest seed: a <b>shore
/// cell</b> (next to a place with no ice cell: the bank, the edge of the body), one of <c>freeze_seeds_per_tile</c> cells each tile picks, or any cell still standing (a floe
/// grows from its edge). Each cell is solid, and ground, the moment it grows: there is no fade.</item>
/// </list>
/// A part with no seed in it gets its first cell as one. Noise is a hash of (seed, tile, cell) in [0, noise_s]; no cell changes later than <c>*_max_s</c>.
/// <para>
/// All times are whole 0.1 s ticks (<see cref="TickMs"/>), integers throughout: every peer that plans from the same removed cells and seed gets the same plan and
/// applies a cell once its tick is reached (<see cref="Advance"/>), so a freeze costs no traffic beyond its start and a tick marker. Plan from the state at the moment
/// the phase starts: a later carve would be a seed (thaw) or a gap (freeze) and change the times. A plan reads its sheet only while it is made, so it can be made on a
/// worker from a <see cref="IceSheet.Snapshot"/>; it applies to any sheet with the same tiles.
/// </para>
/// </summary>
public sealed class IcePlan
{
    /// <summary>One tick of plan time (ms).</summary>
    public const int TickMs = 100;
    const ushort Unplanned = ushort.MaxValue;

    readonly ushort[][] _ticks;   // per tile, per cell: the tick the cell changes at; Unplanned for a cell the plan leaves alone
    readonly ushort[][] _order;   // per tile: the planned cells by (tick, cell)
    readonly int[][] _start;      // per tile: _start[t] = how many of _order change before tick t (length MaxTick + 2)
    readonly int[] _done;         // per tile: how many of _order are applied

    IcePlan(IcePlanKind kind, uint seed, ushort[][] ticks, ushort[][] order, int[][] start, int maxTick, int planned)
    {
        Kind = kind; Seed = seed; _ticks = ticks; _order = order; _start = start; MaxTick = maxTick; Planned = planned;
        _done = new int[ticks.Length];
    }

    public IcePlanKind Kind { get; }
    public uint Seed { get; }
    /// <summary>The tick of the last cell to change.</summary>
    public int MaxTick { get; }
    /// <summary>Milliseconds from the start until the last cell has changed.</summary>
    public int TotalMs => MaxTick * TickMs;
    /// <summary>Cells the plan changes (the intact ones for a thaw, the removed ones for a freeze, when it was made).</summary>
    public int Planned { get; }
    /// <summary>The last tick applied (-1 before the first <see cref="Advance"/>).</summary>
    public int Tick { get; private set; } = -1;
    /// <summary>The last cell has been applied.</summary>
    public bool Done => Tick >= MaxTick;

    /// <summary>Milliseconds after the start at which cell <paramref name="cell"/> of tile <paramref name="tile"/> (position in <see cref="IceSheet.Tiles"/>) changes; -1 when it is not in the plan.</summary>
    public int TimeMs(int tile, int cell) { var t = _ticks[tile][cell]; return t == Unplanned ? -1 : t * TickMs; }

    /// <summary>Plans the melt of the cells of <paramref name="sheet"/> that are intact now.</summary>
    public static IcePlan Thaw(IceSheet sheet, uint seed, IceSection cfg) => Plan(IcePlanKind.Thaw, sheet, seed, cfg);

    /// <summary>Plans the growth of the cells of <paramref name="sheet"/> that are removed now.</summary>
    public static IcePlan Freeze(IceSheet sheet, uint seed, IceSection cfg) => Plan(IcePlanKind.Freeze, sheet, seed, cfg);

    public static IcePlan Plan(IcePlanKind kind, IceSheet sheet, uint seed, IceSection cfg)
    {
        var tiles = sheet.Tiles;
        var freeze = kind == IcePlanKind.Freeze;
        int stepTicks = Math.Max(1, (int)MathF.Round((freeze ? cfg.FreezeStepS : cfg.ThawStepS) * 1000f / TickMs));
        int noiseTicks = (int)MathF.Round((freeze ? cfg.FreezeNoiseS : cfg.ThawNoiseS) * 1000f / TickMs);
        int maxTicks = Math.Min(Unplanned - 1, (int)MathF.Round((freeze ? cfg.FreezeMaxS : cfg.ThawMaxS) * 1000f / TickMs));
        int perTile = freeze ? cfg.FreezeSeedsPerTile : cfg.ThawSeedsPerTile;
        const int n = IceConsts.TileCells * IceConsts.TileCells;
        uint salt = freeze ? 0xF4EEu : 0u; // a freeze and a thaw of one seed pick different cells

        var dist = new ushort[tiles.Count][];
        var queue = new int[Math.Max(sheet.CellCount, 1)];
        int head = 0, tail = 0;
        var planned = 0;
        for (var t = 0; t < tiles.Count; t++)
        {
            dist[t] = new ushort[n];
            Array.Fill(dist[t], Unplanned);
            var cells = tiles[t].Cells;
            var d = dist[t];
            for (var i = 0; i < n; i++)
            {
                if (!cells.Grid.Original(i)) continue;
                // a thaw starts from its holes, a freeze from the ice that stands; a freeze also from the shore (below)
                var source = freeze ? cells.Solid(i) : !cells.Solid(i);
                if (source) { d[i] = 0; queue[tail++] = t << 16 | i; }
            }
        }
        // the shore: the cells that grow first, where the water meets the bank
        if (freeze)
            for (var t = 0; t < tiles.Count; t++)
            {
                var cells = tiles[t].Cells;
                for (var i = 0; i < n; i++)
                    if (Target(kind, cells, i) && dist[t][i] == Unplanned && IsShore(sheet, tiles[t], i)) Seed0(dist[t], queue, ref tail, t, i);
            }
        // the seeds each tile picks: K of its target cells, by hash (a repeat is the same cell, so the tile has fewer)
        var targets = new List<int>();
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            targets.Clear();
            for (var i = 0; i < n; i++) if (Target(kind, cells, i)) targets.Add(i);
            planned += targets.Count;
            var key = TileKey(tiles[t]);
            if (targets.Count <= perTile)
                foreach (var i in targets) Seed0(dist[t], queue, ref tail, t, i);
            else
                for (var k = 0; k < perTile; k++) Seed0(dist[t], queue, ref tail, t, targets[(int)(Hash(seed, key, salt + (uint)k) % (uint)targets.Count)]);
        }
        Flood(kind, sheet, dist, queue, ref head, ref tail);
        // a part no seed reached (a pocket inside one tile that missed its picks): its first cell is a seed
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            for (var i = 0; i < n; i++)
                if (dist[t][i] == Unplanned && Target(kind, cells, i))
                {
                    Seed0(dist[t], queue, ref tail, t, i);
                    Flood(kind, sheet, dist, queue, ref head, ref tail);
                }
        }

        // distance -> tick, then each tile's cells in order (a counting sort: stable, so ties go by cell index)
        var ticks = dist; // reused: the array of a tile holds distances until the loop below turns them into ticks
        var maxTick = 0;
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            var key = TileKey(tiles[t]);
            var tk = ticks[t];
            for (var i = 0; i < n; i++)
            {
                if (!Target(kind, cells, i)) { tk[i] = Unplanned; continue; }
                var noise = noiseTicks == 0 ? 0 : (int)(Hash(seed ^ salt, key, 0x10000u + (uint)i) % (uint)(noiseTicks + 1));
                var tick = (int)Math.Min(maxTicks, (long)tk[i] * stepTicks + noise);
                tk[i] = (ushort)tick;
                if (tick > maxTick) maxTick = tick;
            }
        }
        var order = new ushort[tiles.Count][];
        var start = new int[tiles.Count][];
        for (var t = 0; t < tiles.Count; t++)
        {
            var tk = ticks[t];
            var s = start[t] = new int[maxTick + 2];
            var count = 0;
            for (var i = 0; i < n; i++) if (tk[i] != Unplanned) { s[tk[i] + 1]++; count++; }
            for (var k = 1; k < s.Length; k++) s[k] += s[k - 1];
            var o = order[t] = new ushort[count];
            var at = (int[])s.Clone();
            for (var i = 0; i < n; i++) if (tk[i] != Unplanned) o[at[tk[i]]++] = (ushort)i;
        }
        return new IcePlan(kind, seed, ticks, order, start, maxTick, planned);
    }

    /// <summary>The cells a plan of this kind changes: intact ones (thaw), removed ones that have an ice cell (freeze).</summary>
    static bool Target(IcePlanKind kind, HouseCells cells, int i) => kind == IcePlanKind.Thaw ? cells.Solid(i) : cells.Grid.Original(i) && !cells.Solid(i);

    /// <summary>
    /// Applies every planned cell whose tick is at or before <paramref name="tick"/> to <paramref name="sheet"/> (remove for a thaw, add for a freeze; a cell
    /// already in that state is left; a smaller tick than before does nothing). Returns how many cells it changed; their tiles' positions (ascending, once each) are
    /// added to <paramref name="changedTiles"/>.
    /// </summary>
    public int Advance(IceSheet sheet, int tick, List<int>? changedTiles = null)
    {
        if (tick <= Tick) return 0;
        tick = Math.Min(tick, MaxTick);
        var changed = 0;
        var freeze = Kind == IcePlanKind.Freeze;
        for (var t = 0; t < _order.Length; t++)
        {
            var due = _start[t][tick + 1];
            if (_done[t] >= due) continue;
            var cells = sheet.Tiles[t].Cells;
            var any = false;
            for (var k = _done[t]; k < due; k++)
            {
                int c = _order[t][k];
                if (freeze ? !cells.Solid(c) : cells.Solid(c)) { any = true; changed++; }
                if (freeze) cells.Add(c); else cells.Remove(c);
            }
            _done[t] = due;
            if (any) changedTiles?.Add(t);
        }
        Tick = tick;
        return changed;
    }

    /// <summary><see cref="Advance"/> to the tick a time in milliseconds after the start falls in (tests, tools).</summary>
    public int AdvanceMs(IceSheet sheet, int elapsedMs, List<int>? changedTiles = null) => elapsedMs < 0 ? 0 : Advance(sheet, elapsedMs / TickMs, changedTiles);

    static void Seed0(ushort[] dist, int[] queue, ref int tail, int tile, int cell)
    {
        if (dist[cell] == 0) return;
        dist[cell] = 0;
        queue[tail++] = tile << 16 | cell;
    }

    /// <summary>A cell with a side on a place that has no ice cell: past a tile's edge with no tile of the body there, or across it a cell the body has none at.</summary>
    static bool IsShore(IceSheet sheet, IceTile tile, int i)
    {
        const int n = IceConsts.TileCells;
        int x = i & (n - 1), y = i >> 8;
        return Gap(x > 0 ? tile : sheet.Neighbour(tile, -1, 0), x > 0 ? i - 1 : i + n - 1)
            || Gap(x < n - 1 ? tile : sheet.Neighbour(tile, 1, 0), x < n - 1 ? i + 1 : i - (n - 1))
            || Gap(y > 0 ? tile : sheet.Neighbour(tile, 0, -1), y > 0 ? i - n : i + n * (n - 1))
            || Gap(y < n - 1 ? tile : sheet.Neighbour(tile, 0, 1), y < n - 1 ? i + n : i - n * (n - 1));
    }

    static bool Gap(IceTile? tile, int cell) => tile is null || !tile.Grid.Original(cell);

    /// <summary>Breadth-first from the queued cells over the target ones, 4 neighbours, through tile borders of the same body.</summary>
    static void Flood(IcePlanKind kind, IceSheet sheet, ushort[][] dist, int[] queue, ref int head, ref int tail)
    {
        const int n = IceConsts.TileCells;
        var tiles = sheet.Tiles;
        while (head < tail)
        {
            var q = queue[head++];
            int t = (int)((uint)q >> 16), i = q & 0xFFFF, x = i & (n - 1), y = i >> 8;
            var next = (ushort)Math.Min(dist[t][i] + 1, Unplanned - 1);
            if (x > 0) Visit(kind, tiles[t], dist[t], i - 1, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], -1, 0) is { } l) Visit(kind, l, dist[l.Position], i + n - 1, l.Position, next, queue, ref tail);
            if (x < n - 1) Visit(kind, tiles[t], dist[t], i + 1, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 1, 0) is { } r) Visit(kind, r, dist[r.Position], i - (n - 1), r.Position, next, queue, ref tail);
            if (y > 0) Visit(kind, tiles[t], dist[t], i - n, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 0, -1) is { } d) Visit(kind, d, dist[d.Position], i + n * (n - 1), d.Position, next, queue, ref tail);
            if (y < n - 1) Visit(kind, tiles[t], dist[t], i + n, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 0, 1) is { } u) Visit(kind, u, dist[u.Position], i - n * (n - 1), u.Position, next, queue, ref tail);
        }
    }

    static void Visit(IcePlanKind kind, IceTile tile, ushort[] dist, int cell, int t, ushort next, int[] queue, ref int tail)
    {
        if (dist[cell] != Unplanned || !Target(kind, tile.Cells, cell)) return;
        dist[cell] = next;
        queue[tail++] = t << 16 | cell;
    }

    static uint TileKey(IceTile t) => unchecked((uint)t.Tx * 73856093u ^ (uint)t.Ty * 19349663u ^ (uint)t.BodyIndex * 83492791u);

    /// <summary>The murmur3 finalizer over the three words: the integer hash behind every pick and noise of a plan (one function, so it is the same everywhere).</summary>
    internal static uint Hash(uint seed, uint a, uint b)
    {
        unchecked
        {
            var h = Fmix(seed ^ 0x9E3779B9u);
            h = Fmix(h ^ a * 0x85EBCA6Bu);
            return Fmix(h ^ b * 0xC2B2AE35u);
        }
    }

    static uint Fmix(uint h)
    {
        unchecked
        {
            h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
            return h;
        }
    }
}
