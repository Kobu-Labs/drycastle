# Ice is a runtime destruction grid over water bodies

Decided for #511 (Ice sheet core), 2026-12-02, the first slice of the Frostbite plan: when it snows, ice forms on every water body, it breaks like a house, and the Frostbite on the bed of body A-0007 can be taken only through a hole in it. Contract: docs/ice.md. Slices after this one: the server and wire (#512), the client's look (#513).

**1. Built at load, never stored.** The ice is computed from `water.json` (the outline, the surface, the depth grid) by one deterministic function, so the server and every client get the same cells with no map format change, no file and no pipeline step. A new map or a changed water body is a new ice by existing.

**2. It is a house's voxel grid.** One tile is a 256 x 256 x 1 `HouseGrid` of 0.25 m cells (64 m), material `ice` (appended to `CellMaterial`), its removed cells a `HouseCells` bitmask. Everything that carves, hashes, encodes and meshes a house works on it as is (the carve op, the wire's removed runs, the greedy mesher), and the tiles take the grid ids after the houses and fences. Ice has no support or load: `HouseGrid.Floats` skips `Support.Settle`, so a carve is the whole change and costs microseconds. Tiles are a fixed lattice (not one grid per body) so a state and a wire message are bounded, a body of 3.5 km (the Morava, 138 tiles) is not one 14k-cell-wide grid, and a hole near a border touches two small grids.

**3. The slab straddles the waterline.** One cell, from 0.15 m below the surface to 0.10 m above, so no horizontal face is near the water (a coplanar face flickers against the water plane). A cell exists only where the depth is at least 0.25 m at its centre and the centre is inside the outline, so the ice stops before the bank and never rests near the bed. Where bodies overlap, the cell belongs to the body `Water.BodyAt` picks: an intact ice cell is exactly where that body's water was.

**4. The ice is ground where it stands.** `Water.Sample` takes the sheet (optional): feet inside the slab on an intact cell are dry (depth 0), so the shared movement step of the server and the client's prediction agree; a removed cell, and feet below the slab, are water as before. A null sheet is the old answer.

**5. The thaw is a pure function, not a stream.** Each tile picks K seed cells from a u32; every removed cell is a seed too; a cell melts at its flood-fill distance to the nearest seed times a step plus hash noise, in 0.1 s integer ticks, never after a maximum. The server sends the start (seed, time); every peer removes a cell when its time passes. Holes are seeds because a thaw starts from broken ice; so a joiner needs the removed set as it was when the thaw started. Snow returning mid-thaw restores every cell at once.

**6. A state machine, `Ice.Phase`.** Open (no ice: every cell removed) -> Freezing -> Frozen -> Thawing -> Open, and Thawing -> Freezing. Freezing is 60 s of look only (a client fade); the cells are whole at the start.

Consequences:

- The sheet is a few million cells in memory on every peer (2.9 M in 188 tiles on the village: 14 MB of cells and bitmasks, and a running thaw plan about 32 MB more); building it costs about 0.6 s in Release at load, a thaw plan about 0.3 s.
- A body fully covered by a higher one (A-0006 under GP-0023) has no ice; its water is not read by anything either.
- Water edges move with the map: a new depth grid changes the cells, so a map version change changes the ice (it must not be cached across maps).
- No debris, no sound, no repair within a freeze: a hole stays until the thaw, a new freeze makes it whole.
