using System.Buffers;
using System.Numerics;
using Drycastle.ShooterCore.Buildings.Destruction;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// Faces and boxes of an ice tile that know their neighbours. <see cref="HouseMesher.Surface(HouseCells, List{Quad})"/> alone would close every tile at its edge, a wall
/// between two cells of one sheet; here the cells just across the edge (in the neighbour tile of the same body) count as solid, so there is no face between two solid
/// cells on a tile border, and the tiles together are one smooth slab. Quads are in the tile's grid units like the house mesher's (x east, y north, z up; cell = 1).
/// </summary>
public static class IceMesher
{
    const int P = IceConsts.TileCells + 2;

    /// <summary>Every face of the live cells of <paramref name="tile"/> toward air, a removed cell, or a tile border with no solid cell across it. Greedy.</summary>
    public static void Surface(IceSheet sheet, IceTile tile, List<Quad> into) => Surface(sheet, tile, new CellBox(0, 0, 0, IceConsts.TileCells, IceConsts.TileCells, 1), into);

    /// <summary>
    /// <see cref="Surface(IceSheet, IceTile, List{Quad})"/> of the cells in <paramref name="region"/> only (a re-mesh of a hole's chunk). Regions that tile the grid
    /// give the same faces together as the whole tile, because a face between two live cells is never made.
    /// </summary>
    public static void Surface(IceSheet sheet, IceTile tile, CellBox region, List<Quad> into)
    {
        const int n = IceConsts.TileCells;
        int x0 = Math.Max(region.X0, 0), y0 = Math.Max(region.Y0, 0), x1 = Math.Min(region.X1, n), y1 = Math.Min(region.Y1, n);
        if (x0 >= x1 || y0 >= y1 || region.Z0 > 0 || region.Z1 < 1) return;
        var vol = ArrayPool<byte>.Shared.Rent(P * P);
        try
        {
            Array.Clear(vol, 0, P * P);
            var cells = tile.Cells;
            // the region and the ring of cells around it (inside this tile, or across the border in a neighbour)
            for (var y = Math.Max(y0 - 1, 0); y < Math.Min(y1 + 1, n); y++)
                for (var x = Math.Max(x0 - 1, 0); x < Math.Min(x1 + 1, n); x++)
                    if (cells.Solid(x + n * y)) vol[x + 1 + P * (y + 1)] = 1;
            if (x0 == 0) Border(sheet.Neighbour(tile, -1, 0), vol, n - 1, 0, -1, y0, y1, vertical: true);
            if (x1 == n) Border(sheet.Neighbour(tile, 1, 0), vol, 0, 0, n, y0, y1, vertical: true);
            if (y0 == 0) Border(sheet.Neighbour(tile, 0, -1), vol, 0, n - 1, -1, x0, x1, vertical: false);
            if (y1 == n) Border(sheet.Neighbour(tile, 0, 1), vol, 0, 0, n, x0, x1, vertical: false);
            HouseMesher.Greedy(vol, P, P, 1, x0 + 1, y0 + 1, 0, x1 + 1, y1 + 1, 1, new Vector3(-1, -1, 0), into);
        }
        finally { ArrayPool<byte>.Shared.Return(vol); }
    }

    /// <summary>
    /// Copies the solid cells of one column (vertical) or row of <paramref name="from"/> into the padding of the volume. The column or row is at
    /// <paramref name="fx"/> / <paramref name="fy"/> of the neighbour and lands at padded coordinate <paramref name="at"/> + 1 of this tile.
    /// </summary>
    static void Border(IceTile? from, byte[] vol, int fx, int fy, int at, int lo, int hi, bool vertical)
    {
        if (from is null) return;
        for (var i = lo; i < hi; i++)
        {
            var (x, y) = vertical ? (fx, i) : (i, fy);
            if (from.Cells.Solid(x + IceConsts.TileCells * y))
                vol[vertical ? at + 1 + P * (i + 1) : i + 1 + P * (at + 1)] = 1;
        }
    }

    /// <summary>Non-overlapping boxes that cover exactly the live cells of <paramref name="tile"/> (grid units, Min inclusive, Max exclusive), for colliders. Tiles need no cross-border merge.</summary>
    public static void Boxes(IceTile tile, List<(Vector3 Min, Vector3 Max)> into) => HouseMesher.Boxes(tile.Cells, into);
}
