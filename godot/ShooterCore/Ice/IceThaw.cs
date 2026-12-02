using Drycastle.ShooterCore.Buildings.Destruction;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// The thaw: a plan of when each cell of an <see cref="IceSheet"/> melts, as a pure function of (the sheet's removed cells when it is planned, a u32 seed,
/// the config). The melt spreads backwards from seeds like a reverse flood fill: a cell melts at <c>distance * thaw_step_s + noise</c> after the thaw starts, where
/// distance is the steps (4-neighbour, across tile borders of one body) to the nearest <b>seed</b>, a seed being one of <c>thaw_seeds_per_tile</c> cells each tile picks
/// from the seed, or any cell already removed (a hole). A part of the ice with no seed gets its first cell as one. Noise is a hash of (seed, tile, cell) in
/// [0, thaw_noise_s]; no cell melts after <c>thaw_max_s</c>.
/// <para>
/// All times are whole 0.1 s ticks (<see cref="TickMs"/>), integers throughout: every peer that plans from the same removed cells and seed gets the same
/// plan, and removes a cell once its time has passed (<see cref="Advance"/>), so the thaw costs no traffic beyond its start. Plan from the state at the moment the
/// thaw starts: later holes would be seeds too and change the times.
/// </para>
/// </summary>
public sealed class IceThaw
{
    /// <summary>One tick of melt time (ms).</summary>
    public const int TickMs = 100;
    const ushort Unplanned = ushort.MaxValue;

    readonly IceSheet _sheet;
    readonly ushort[][] _ticks;   // per tile, per cell: the tick the cell melts at; Unplanned for no ice (or a hole at plan time)
    readonly ushort[][] _order;   // per tile: the planned cells by (tick, cell)
    readonly int[][] _start;      // per tile: _start[t] = how many of _order melt before tick t (length MaxTick + 2)
    readonly int[] _done;         // per tile: how many of _order are removed

    IceThaw(IceSheet sheet, uint seed, ushort[][] ticks, ushort[][] order, int[][] start, int maxTick, int planned)
    {
        _sheet = sheet; Seed = seed; _ticks = ticks; _order = order; _start = start; MaxTick = maxTick; Planned = planned;
        _done = new int[sheet.Tiles.Count];
    }

    public uint Seed { get; }
    /// <summary>The tick of the last cell to melt.</summary>
    public int MaxTick { get; }
    /// <summary>Milliseconds from the start until the last cell has melted.</summary>
    public int TotalMs => MaxTick * TickMs;
    /// <summary>Cells that melt in this plan (the intact ones when it was made).</summary>
    public int Planned { get; }

    /// <summary>Milliseconds after the thaw's start at which cell <paramref name="cell"/> of tile <paramref name="tile"/> (position in <see cref="IceSheet.Tiles"/>) melts; -1 when it is not in the plan.</summary>
    public int MeltMs(int tile, int cell) { var t = _ticks[tile][cell]; return t == Unplanned ? -1 : t * TickMs; }

    /// <summary>Plans the thaw of the cells of <paramref name="sheet"/> that are intact now.</summary>
    public static IceThaw Plan(IceSheet sheet, uint seed, IceSection cfg)
    {
        var tiles = sheet.Tiles;
        int stepTicks = Math.Max(1, (int)MathF.Round(cfg.ThawStepS * 1000f / TickMs));
        int noiseTicks = (int)MathF.Round(cfg.ThawNoiseS * 1000f / TickMs);
        int maxTicks = Math.Min(Unplanned - 1, (int)MathF.Round(cfg.ThawMaxS * 1000f / TickMs));
        const int n = IceConsts.TileCells * IceConsts.TileCells;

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
                if (cells.Grid.Original(i) && !cells.Solid(i)) { d[i] = 0; queue[tail++] = t << 16 | i; } // a hole: a seed
        }
        // the seeds each tile picks: K cells of its intact ones, by hash (a repeat is the same cell, so the tile has fewer)
        var intact = new List<int>();
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            intact.Clear();
            for (var i = 0; i < n; i++) if (cells.Solid(i)) intact.Add(i);
            planned += intact.Count;
            var key = TileKey(tiles[t]);
            if (intact.Count <= cfg.ThawSeedsPerTile)
                foreach (var i in intact) Seed0(dist[t], queue, ref tail, t, i);
            else
                for (var k = 0; k < cfg.ThawSeedsPerTile; k++) Seed0(dist[t], queue, ref tail, t, intact[(int)(Hash(seed, key, (uint)k) % (uint)intact.Count)]);
        }
        Flood(sheet, dist, queue, ref head, ref tail);
        // a part of the ice no seed reached (a pocket inside one tile that missed its picks): its first cell is a seed
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            for (var i = 0; i < n; i++)
                if (dist[t][i] == Unplanned && cells.Solid(i))
                {
                    Seed0(dist[t], queue, ref tail, t, i);
                    Flood(sheet, dist, queue, ref head, ref tail);
                }
        }

        // distance -> tick, then each tile's cells in melt order (a counting sort: stable, so ties go by cell index)
        var ticks = dist; // reused: the array of a tile holds distances until the loop below turns them into ticks
        var maxTick = 0;
        for (var t = 0; t < tiles.Count; t++)
        {
            var cells = tiles[t].Cells;
            var key = TileKey(tiles[t]);
            var tk = ticks[t];
            for (var i = 0; i < n; i++)
            {
                if (!cells.Solid(i)) { tk[i] = Unplanned; continue; }
                var noise = noiseTicks == 0 ? 0 : (int)(Hash(seed, key, 0x10000u + (uint)i) % (uint)(noiseTicks + 1));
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
        return new IceThaw(sheet, seed, ticks, order, start, maxTick, planned);
    }

    /// <summary>
    /// Removes every planned cell whose time is at or before <paramref name="elapsedMs"/> since the thaw started (never un-removes: a smaller value than before
    /// does nothing). Returns how many were removed now; their tiles' positions (ascending, once each) are added to <paramref name="changedTiles"/>.
    /// </summary>
    public int Advance(int elapsedMs, List<int>? changedTiles = null)
    {
        if (elapsedMs < 0) return 0;
        var tick = Math.Min(elapsedMs / TickMs, MaxTick);
        var removed = 0;
        for (var t = 0; t < _order.Length; t++)
        {
            var due = _start[t][tick + 1];
            if (_done[t] >= due) continue;
            var cells = _sheet.Tiles[t].Cells;
            for (var k = _done[t]; k < due; k++) cells.Remove(_order[t][k]);
            removed += due - _done[t];
            _done[t] = due;
            changedTiles?.Add(t);
        }
        return removed;
    }

    static void Seed0(ushort[] dist, int[] queue, ref int tail, int tile, int cell)
    {
        if (dist[cell] == 0) return;
        dist[cell] = 0;
        queue[tail++] = tile << 16 | cell;
    }

    /// <summary>Breadth-first from the queued cells over the intact ones, 4 neighbours, through tile borders of the same body.</summary>
    static void Flood(IceSheet sheet, ushort[][] dist, int[] queue, ref int head, ref int tail)
    {
        const int n = IceConsts.TileCells;
        var tiles = sheet.Tiles;
        while (head < tail)
        {
            var q = queue[head++];
            int t = (int)((uint)q >> 16), i = q & 0xFFFF, x = i & (n - 1), y = i >> 8;
            var next = (ushort)Math.Min(dist[t][i] + 1, Unplanned - 1);
            if (x > 0) Visit(tiles[t], dist[t], i - 1, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], -1, 0) is { } l) Visit(l, dist[l.Position], i + n - 1, l.Position, next, queue, ref tail);
            if (x < n - 1) Visit(tiles[t], dist[t], i + 1, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 1, 0) is { } r) Visit(r, dist[r.Position], i - (n - 1), r.Position, next, queue, ref tail);
            if (y > 0) Visit(tiles[t], dist[t], i - n, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 0, -1) is { } d) Visit(d, dist[d.Position], i + n * (n - 1), d.Position, next, queue, ref tail);
            if (y < n - 1) Visit(tiles[t], dist[t], i + n, t, next, queue, ref tail);
            else if (sheet.Neighbour(tiles[t], 0, 1) is { } u) Visit(u, dist[u.Position], i - n * (n - 1), u.Position, next, queue, ref tail);
        }
    }

    static void Visit(IceTile tile, ushort[] dist, int cell, int t, ushort next, int[] queue, ref int tail)
    {
        if (dist[cell] != Unplanned || !tile.Cells.Solid(cell)) return;
        dist[cell] = next;
        queue[tail++] = t << 16 | cell;
    }

    static uint TileKey(IceTile t) => unchecked((uint)t.Tx * 73856093u ^ (uint)t.Ty * 19349663u ^ (uint)t.BodyIndex * 83492791u);

    /// <summary>The murmur3 finalizer over the three words: the integer hash behind every pick and noise of the thaw (one function, so it is the same everywhere).</summary>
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
