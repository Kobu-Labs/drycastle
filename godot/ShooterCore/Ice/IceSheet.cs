using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// The ice of every water body of a map, as a set of <see cref="IceTile"/>s (docs/ice.md, ADR 0048). Built at load from <c>water.json</c> alone, so the server and every
/// client get the same cells: no map format change, no file. The cells are whole after <see cref="Build"/>; <see cref="IceCycle"/> melts them while it is Open.
/// <para>
/// A cell exists where its body is at least <see cref="IceConsts.MinDepthM"/> deep at its centre, the centre is inside the body's outline, and no body that
/// <see cref="Water.BodyAt"/> would prefer there (higher surface, or earlier at the same surface) contains it. So an intact cell is exactly where
/// <c>Water.Sample</c> with the sheet reads the body's water. Tiles are in body order, then rows (Ty), then columns (Tx), so the order is fixed.
/// </para>
/// </summary>
public sealed class IceSheet
{
    static readonly (CellMaterial Material, byte R, byte G, byte B)[] Palette =
        [(CellMaterial.Air, 0, 0, 0), (CellMaterial.Ice, IceConsts.Colour.R, IceConsts.Colour.G, IceConsts.Colour.B)];

    readonly List<IceTile> _tiles = [];
    readonly Dictionary<(int Body, int Tx, int Ty), IceTile> _byKey = [];
    readonly Dictionary<WaterBody, int> _bodyIndex = [];
    readonly WaterBody[] _bodies;
    readonly bool[] _hasTiles;

    IceSheet(IReadOnlyList<WaterBody> bodies, int firstIndex)
    {
        _bodies = bodies.ToArray();
        _hasTiles = new bool[_bodies.Length];
        for (var i = 0; i < _bodies.Length; i++) _bodyIndex[_bodies[i]] = i;
        FirstIndex = firstIndex;
    }

    /// <summary>The wire index of tile 0: the grid indexes after the houses and fences (the carve wire's u16 grid id), so tile k is <c>FirstIndex + k</c>.</summary>
    public int FirstIndex { get; }
    public IReadOnlyList<IceTile> Tiles => _tiles;
    /// <summary>Cells the sheet is built of (whole).</summary>
    public int CellCount { get; private set; }

    /// <summary>The empty sheet: no water, no ice.</summary>
    public static IceSheet None => new(Array.Empty<WaterBody>(), 0);

    /// <summary>Builds the ice of every body of <paramref name="water"/>; tile grids get the wire indexes <paramref name="firstIndex"/>, +1, ... Deterministic.</summary>
    public static IceSheet Build(Water water, int firstIndex = 0)
    {
        var sheet = new IceSheet(water.Bodies, firstIndex);
        var bodies = sheet._bodies;
        for (var bi = 0; bi < bodies.Length; bi++) sheet.BuildBody(bi, bodies);
        return sheet;
    }

    void BuildBody(int bi, WaterBody[] bodies)
    {
        var b = bodies[bi];
        if ((b.Grid?.MaxDepth ?? b.Depth) < IceConsts.MinDepthM) return;
        // the bodies Water.BodyAt would prefer over this one where they overlap
        var over = new List<WaterBody>();
        for (var j = 0; j < bodies.Length; j++)
        {
            var o = bodies[j];
            if (j == bi || !(o.SurfaceY > b.SurfaceY || (o.SurfaceY == b.SurfaceY && j < bi))) continue;
            if (o.MinX <= b.MaxX && o.MaxX >= b.MinX && o.MinZ <= b.MaxZ && o.MaxZ >= b.MinZ) over.Add(o);
        }
        // edges as flat arrays, in ring order (Water.Contains's order)
        var ea = new List<Vector2>(); var eb = new List<Vector2>();
        foreach (var ring in b.Rings)
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) { ea.Add(ring[i]); eb.Add(ring[j]); }
        var ty0 = (int)MathF.Floor(-b.MaxZ / IceConsts.TileM);
        var ty1 = (int)MathF.Floor(-b.MinZ / IceConsts.TileM);
        var xs = new List<float>();
        var band = new List<int>();
        var made = new SortedDictionary<int, (byte[] Cells, int Count)>();
        for (var ty = ty0; ty <= ty1; ty++)
        {
            // the edges that reach this band of rows (z = -north)
            float zLo = -(ty + 1) * IceConsts.TileM, zHi = -ty * IceConsts.TileM;
            band.Clear();
            for (var e = 0; e < ea.Count; e++)
                if (MathF.Max(ea[e].Y, eb[e].Y) >= zLo && MathF.Min(ea[e].Y, eb[e].Y) <= zHi) band.Add(e);
            if (band.Count == 0) continue;
            made.Clear();
            for (var j = 0; j < IceConsts.TileCells; j++)
            {
                var z = -(ty * IceConsts.TileCells + j + 0.5f) * IceConsts.CellM;
                xs.Clear();
                foreach (var e in band)
                {
                    Vector2 a = ea[e], c = eb[e];
                    if ((a.Y > z) != (c.Y > z)) xs.Add((c.X - a.X) * (z - a.Y) / (c.Y - a.Y) + a.X); // Water.Contains's crossing
                }
                if (xs.Count < 2) continue;
                xs.Sort();
                for (var k = 0; k + 1 < xs.Count; k += 2)
                {
                    int g0 = FirstCentreAtOrAfter(xs[k]), g1 = FirstCentreAtOrAfter(xs[k + 1]);
                    for (var g = g0; g < g1; g++)
                    {
                        var x = Centre(g);
                        if (b.DepthAt(x, z) < IceConsts.MinDepthM) continue;
                        var covered = false;
                        foreach (var o in over) if (o.Contains(x, z)) { covered = true; break; }
                        if (covered) continue;
                        var tx = g >> 8;
                        if (!made.TryGetValue(tx, out var t)) made[tx] = t = (new byte[IceConsts.TileCells * IceConsts.TileCells], 0);
                        t.Cells[(g & 255) + IceConsts.TileCells * j] = 1;
                        made[tx] = (t.Cells, t.Count + 1);
                    }
                }
            }
            foreach (var (tx, (cells, count)) in made)
            {
                if (count == 0) continue;
                var index = FirstIndex + _tiles.Count;
                if (index > ushort.MaxValue) throw new InvalidOperationException("ice: more tiles than the carve wire's u16 grid ids");
                var origin = new Vector3(tx * IceConsts.TileM, ty * IceConsts.TileM, b.SurfaceY - IceConsts.BelowM);
                var grid = new HouseGrid((ushort)index, $"ice:{b.Id}:{tx}:{ty}", origin, 0f, IceConsts.CellM, IceConsts.TileCells, IceConsts.TileCells, 1, Palette, cells);
                var tile = new IceTile(_tiles.Count, bi, b, tx, ty, grid, count);
                _tiles.Add(tile);
                _byKey[(bi, tx, ty)] = tile;
                _hasTiles[bi] = true;
                CellCount += count;
            }
        }
    }

    /// <summary>The centre (m) of lattice column <paramref name="g"/> (cell g of the whole lattice, 0.25 m cells from the map's origin). Exact in a float.</summary>
    static float Centre(int g) => (g + 0.5f) * IceConsts.CellM;

    /// <summary>The first lattice column whose centre is at or past <paramref name="x"/> (what <c>x &lt;= centre</c> means in Water.Contains's even-odd spans).</summary>
    static int FirstCentreAtOrAfter(float x)
    {
        var g = (int)Math.Clamp(MathF.Ceiling(x / IceConsts.CellM - 0.5f), -1_000_000f, 1_000_000f);
        while (Centre(g - 1) >= x) g--;
        while (Centre(g) < x) g++;
        return g;
    }

    /// <summary>The tile of <paramref name="body"/> at lattice (<paramref name="tx"/>, <paramref name="ty"/>), or null (no ice cell there).</summary>
    public IceTile? TileAt(WaterBody body, int tx, int ty) =>
        _bodyIndex.TryGetValue(body, out var bi) && _byKey.TryGetValue((bi, tx, ty), out var t) ? t : null;

    /// <summary>The neighbour of <paramref name="t"/> on the same body, <paramref name="dx"/> columns and <paramref name="dy"/> rows away, or null.</summary>
    public IceTile? Neighbour(IceTile t, int dx, int dy) => _byKey.TryGetValue((t.BodyIndex, t.Tx + dx, t.Ty + dy), out var n) ? n : null;

    /// <summary>
    /// Whether the ice of <paramref name="body"/> is intact at the Godot ground point (x, z): a cell exists there and is not removed. Pass the body
    /// <see cref="Water.BodyAt"/> gave. Allocation-free; two dictionary lookups.
    /// </summary>
    public bool Intact(WaterBody body, float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z) || MathF.Abs(x) > 1e6f || MathF.Abs(z) > 1e6f) return false;
        if (!_bodyIndex.TryGetValue(body, out var bi)) return false;
        int gx = (int)MathF.Floor(x / IceConsts.CellM), gy = (int)MathF.Floor(-z / IceConsts.CellM);
        return _byKey.TryGetValue((bi, gx >> 8, gy >> 8), out var t) && t.Cells.Solid((gx & 255) + IceConsts.TileCells * (gy & 255));
    }

    /// <summary>
    /// Whether any intact ice cell of <paramref name="body"/> has its centre within <paramref name="radius"/> (m, flat) of the Godot ground point (x, z): is there ice over a thing the size of
    /// the circle (a hole must clear it all). Allocation-free; one lookup pair per cell of the circle's box.
    /// </summary>
    public bool AnyIntact(WaterBody body, float x, float z, float radius)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z) || !(radius >= 0f)) return false;
        int gx0 = (int)MathF.Floor((x - radius) / IceConsts.CellM), gx1 = (int)MathF.Floor((x + radius) / IceConsts.CellM);
        int gy0 = (int)MathF.Floor((-z - radius) / IceConsts.CellM), gy1 = (int)MathF.Floor((-z + radius) / IceConsts.CellM);
        for (var gy = gy0; gy <= gy1; gy++)
            for (var gx = gx0; gx <= gx1; gx++)
            {
                var cx = Centre(gx); var cz = -Centre(gy);
                if ((cx - x) * (cx - x) + (cz - z) * (cz - z) <= radius * radius && Intact(body, cx, cz)) return true;
            }
        return false;
    }

    /// <summary>The top of <paramref name="body"/>'s ice (m): the dry ground an intact cell stands as.</summary>
    public static float TopY(WaterBody body) => body.SurfaceY + IceConsts.AboveM;

    /// <summary>The underside of <paramref name="body"/>'s ice (m).</summary>
    public static float BottomY(WaterBody body) => body.SurfaceY - IceConsts.BelowM;

    /// <summary>
    /// Adds to <paramref name="into"/> every tile whose box is within <paramref name="radius"/> of the Godot ground point (x, z) (a blast's candidates; each grid
    /// then answers <see cref="CarveOp.From"/> itself, which also checks the height). Body order, then rows, then columns.
    /// </summary>
    public void TilesNear(float x, float z, float radius, List<IceTile> into)
    {
        for (var bi = 0; bi < _bodies.Length; bi++)
        {
            if (!_hasTiles[bi] || _bodies[bi].BoxDistance(x, z) > radius) continue;
            int tx0 = (int)MathF.Floor((x - radius) / IceConsts.TileM), tx1 = (int)MathF.Floor((x + radius) / IceConsts.TileM);
            int ty0 = (int)MathF.Floor((-z - radius) / IceConsts.TileM), ty1 = (int)MathF.Floor((-z + radius) / IceConsts.TileM);
            for (var ty = ty0; ty <= ty1; ty++)
                for (var tx = tx0; tx <= tx1; tx++)
                    if (_byKey.TryGetValue((bi, tx, ty), out var t)) into.Add(t);
        }
    }

    /// <summary>Every cell removed (the sheet is Open: no ice).</summary>
    public void Melt() { foreach (var t in _tiles) t.Cells.RemoveAll(t.Originals, t.CellCount); }

    /// <summary>Every cell whole (also resets the op counters): the state of a sheet that is Frozen and unhurt.</summary>
    public void Restore() { foreach (var t in _tiles) t.Cells.Restore(); }

    /// <summary>Every cell removed and the op counters at 0: the state of a sheet that is Open (round reset).</summary>
    public void Reset() { foreach (var t in _tiles) { t.Cells.Restore(); t.Cells.RemoveAll(t.Originals, t.CellCount); } }

    /// <summary>
    /// A copy of the sheet's state: the same tiles and grids (shared, they never change), cells and op counters of its own. A worker plans from it while the sheet goes on
    /// changing; its tile positions equal this sheet's, so a plan made on it applies here.
    /// </summary>
    public IceSheet Snapshot()
    {
        var s = new IceSheet(_bodies, FirstIndex) { CellCount = CellCount };
        foreach (var t in _tiles)
        {
            var c = new IceTile(t.Position, t.BodyIndex, t.Body, t.Tx, t.Ty, t.Grid, t.CellCount, t.Originals);
            c.Cells.CopyFrom(t.Cells);
            s._tiles.Add(c);
            s._byKey[(t.BodyIndex, t.Tx, t.Ty)] = c;
            s._hasTiles[t.BodyIndex] = true;
        }
        return s;
    }

    /// <summary>The tile whose grid has wire index <paramref name="gridIndex"/>, or null (not an ice grid).</summary>
    public IceTile? TileOfGrid(int gridIndex) => gridIndex >= FirstIndex && gridIndex - FirstIndex < _tiles.Count ? _tiles[gridIndex - FirstIndex] : null;

    /// <summary>FNV-1a 32 over the tiles' <see cref="HouseCells.Hash"/> in order: one number for the state of the whole sheet.</summary>
    public uint Hash()
    {
        var h = 2166136261u;
        foreach (var t in _tiles)
        {
            var v = t.Cells.Hash();
            for (var s = 0; s < 32; s += 8) { h ^= (byte)(v >> s); h *= 16777619u; }
        }
        return h;
    }
}
