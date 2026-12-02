using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// One 64 m tile of a water body's ice: a 256 x 256 x 1 <see cref="HouseGrid"/> (so it rides the house carve wire and mesher as a grid) with its live
/// <see cref="HouseCells"/>. Grid +x is east, +y north (yaw 0), the origin is the tile's min corner at the slab's underside.
/// </summary>
public sealed class IceTile
{
    internal IceTile(int position, int bodyIndex, WaterBody body, int tx, int ty, HouseGrid grid, int cellCount, ulong[]? originals = null)
    {
        Position = position; BodyIndex = bodyIndex; Body = body; Tx = tx; Ty = ty; Grid = grid; CellCount = cellCount; Cells = new HouseCells(grid);
        if (originals is null)
        {
            originals = new ulong[(grid.Count + 63) >> 6];
            var cells = grid.Cells.Span;
            for (var i = 0; i < cells.Length; i++) if (cells[i] != 0) originals[i >> 6] |= 1UL << (i & 63);
        }
        Originals = originals;
    }

    /// <summary>Index in <see cref="IceSheet.Tiles"/>; the grid's wire index is <see cref="IceSheet.FirstIndex"/> + this.</summary>
    public int Position { get; }
    /// <summary>Index of the body in <c>Water.Bodies</c>.</summary>
    public int BodyIndex { get; }
    public WaterBody Body { get; }
    /// <summary>Lattice column and row: the tile covers map local x in [Tx * 64, Tx * 64 + 64) and y (north) in [Ty * 64, Ty * 64 + 64).</summary>
    public int Tx { get; }
    public int Ty { get; }
    public HouseGrid Grid { get; }
    public HouseCells Cells { get; }
    /// <summary>Ice cells the tile is built of (whole): <see cref="HouseCells.RemovedCount"/> equal to this is Open, 0 is whole.</summary>
    public int CellCount { get; }
    /// <summary>One bit per cell index, set where the tile has an ice cell: what an Open tile has removed (made once, shared by snapshots).</summary>
    internal ulong[] Originals { get; }
    /// <summary>The ice's top face (map local z, which is the Godot y).</summary>
    public float TopY => Body.SurfaceY + IceConsts.AboveM;
}
