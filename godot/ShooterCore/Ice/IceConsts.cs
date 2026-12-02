namespace Drycastle.ShooterCore.Ice;

/// <summary>The ice sheet's fixed numbers (docs/ice.md). They are the contract of the grid's shape, so every peer builds the same cells; the clocks are in house_destruction.json <c>ice</c>.</summary>
public static class IceConsts
{
    /// <summary>Cell edge (m): a house's cell.</summary>
    public const float CellM = 0.25f;
    /// <summary>Cells along a tile's edge.</summary>
    public const int TileCells = 256;
    /// <summary>Tile edge (m): 64. Tiles sit on a fixed lattice of map local metres, tile (0, 0) with its min corner at the map's origin.</summary>
    public const float TileM = TileCells * CellM;
    /// <summary>The slab's underside is this far below the water surface (m).</summary>
    public const float BelowM = 0.15f;
    /// <summary>The slab's top is this far above the water surface (m). The one cell is <see cref="BelowM"/> + this = 0.25 m: no horizontal face of the ice is at the waterline.</summary>
    public const float AboveM = 0.10f;
    /// <summary>A cell exists only where the body is at least this deep at its centre (m): the ice stops before the bank, and never rests near the bed.</summary>
    public const float MinDepthM = 0.25f;
    /// <summary>A player under the slab is set on top of it only when it is this far up (m): the last centimetres are the physics' contact, not a jump.</summary>
    public const float LiftMinM = 0.02f;
    /// <summary>The depth (m) at which the client's ice is fully "deep" (near-black blue): the mesh data carries a vertex's depth as 1 - depth / this, clamped (<see cref="IceMeshData"/>).</summary>
    public const float DepthScaleM = 3f;
    /// <summary>The top and underside of the client's mesh are cut on a lattice of this many cells (8 = 2 m) so each vertex samples the water's depth: a big greedy quad would see only its corners.</summary>
    public const int DepthLatticeCells = 8;
    /// <summary>The client draws no ice chunk beyond this camera distance (m, from the chunk's centre; colliders unaffected): <c>VisibilityRangeEnd</c> of the chunk MeshInstance3Ds (#513).</summary>
    public const float DrawDistanceM = 600f;
    /// <summary>The dither fade margin (m) of that cut: Godot's <c>VisibilityRangeFadeMode.Self</c> on the opaque ice is an alpha-hash dither, never a blend.</summary>
    public const float DrawFadeM = 40f;
    /// <summary>Palette colour of the ice (a pale blue; the client may tint it).</summary>
    public static readonly (byte R, byte G, byte B) Colour = (200, 224, 238);
}
