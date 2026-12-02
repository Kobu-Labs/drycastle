using Drycastle.ShooterCore.Buildings.Destruction;
using Drycastle.ShooterCore.Waters;

namespace Drycastle.ShooterCore.Ice;

/// <summary>
/// One 64 m tile of a water body's ice: a 256 x 256 x 1 <see cref="HouseGrid"/> (so it rides the house carve wire and mesher as a grid) with its live
/// <see cref="HouseCells"/>. Grid +x is east, +y north (yaw 0), the origin is the tile's min corner at the slab's underside.
/// </summary>
public sealed class IceTile
{
    internal IceTile(int position, int bodyIndex, WaterBody body, int tx, int ty, HouseGrid grid)
    {
        Position = position; BodyIndex = bodyIndex; Body = body; Tx = tx; Ty = ty; Grid = grid; Cells = new HouseCells(grid);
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
    /// <summary>The ice's top face (map local z, which is the Godot y).</summary>
    public float TopY => Body.SurfaceY + IceConsts.AboveM;
}
