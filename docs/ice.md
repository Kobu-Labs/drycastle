# Ice (the ice sheet, #511 core; server #512 and client #513 build on it)

When it snows, ice forms on every water body; it breaks like a house; it thaws. This doc is the contract for the three slices. Decision: ADR 0048. Code: `godot/ShooterCore/Ice/`, namespace `Drycastle.ShooterCore.Ice`. Tests: `godot/ShooterCore.Tests/Ice/`. Pure ShooterCore: no Godot, no Random, no file.

## Rules

| # | rule |
|---|---|
| I1 | **Built at load from `water.json`**, same input same bytes on the server and every client. No map format change. Every body, the Morava included. |
| I2 | **Fixed tiles**: 64 m (256 x 256 x 1 cells of 0.25 m) on a lattice of map local metres (tile (0, 0) has its min corner at the map's origin). A body is the set of its non-empty tiles. A tile is a `HouseGrid` (yaw 0: grid +x east, +y north, +z up) so it rides the house carve wire and the house mesher. |
| I3 | **The slab straddles the waterline**: one cell, underside at surface - 0.15 m, top at surface + 0.10 m. No horizontal face of the ice is within 0.15 m of the water. |
| I4 | **A cell exists only where** its centre is inside the body's outline (`WaterBody.Contains`), the body's depth there (`DepthAt`, bilinear) is at least 0.25 m, and no body that `Water.BodyAt` prefers there (higher surface; earlier at the same surface) contains the centre. So an intact cell is exactly where that body's water is. |
| I5 | **Material `ice`** (`CellMaterial.Ice` = 10, appended after concrete), its own `resist` in house_destruction.json `materials.ice` (0.8: brittler than a wall, a 1.5 m blast cuts a 1.9 m hole). **Ice skips `Support.Settle`**: `HouseGrid.Floats` (every solid palette entry is ice) makes `HouseCells.Apply` carve and stop. No weight, strength, debris or fallen parts. |
| I6 | **An intact cell is ground**, a removed cell is water: `Water.Sample(ref state, sheet)` (below). |
| I7 | **Deterministic**: integer maths after the build; no `Random`; the hash is murmur3's finalizer; no hash-set order. Tiles are ordered body, then row (Ty), then column (Tx). |
| I8 | **One state machine**, `Ice.Phase` (`IceCycle.Spec`, in docs/state-machines.md): Open -> Freezing -> Frozen -> Thawing -> Open; Thawing -> Freezing when snow returns. |

## Build

```csharp
var sheet = IceSheet.Build(water, firstIndex: houses.Count + fences.Count);   // tile k is grid FirstIndex + k
```

- `sheet.Tiles` (`IceTile`: `Position`, `Grid`, `Cells` (`HouseCells`), `Body`, `BodyIndex`, `Tx`, `Ty`), `sheet.CellCount`, `sheet.Hash()` (FNV over the tiles' `HouseCells.Hash()`).
- **Wire index**: `tile.Grid.Index = firstIndex + tile.Position` (u16; the build throws past 65535). Pass the same `firstIndex` on the server and the clients: the number of grids the house file holds (houses and fences, sorted as in house_voxels.bin). Grid ids are `ice:<body id>:<tx>:<ty>`.
- Build once per map load, before any carve. The village: 188 tiles, 2.87 M cells (179,000 m2; Morava 138 tiles, 2.0 M) in about 0.6 s Release (0.8 to 1.3 s Debug). A body too shallow everywhere (max depth under 0.25 m), or covered entirely by a higher body (A-0006 under GP-0023), has no tiles.
- Carve: `sheet.TilesNear(x, z, radius, list)` (Godot ground axes) gives the candidate tiles in order; each answers `CarveOp.From(tile.Grid, mapLocalPoint, radius)` (map local: x east, y north = -z, z up) and `tile.Cells.Apply(op, cfg)`. The result has no Crumbled and no Fallen. The carve of a 14 m radius (a MOAB) costs 0.04 ms in Release.
- Everything else of a house grid applies to a tile: `HouseCells.Hash`, `EncodeRemoved`/`DecodeRemoved`, `Restore`. Nothing of the support, fracture or debris code does.

## Sampling (`Water.Sample`)

`water.Sample(ref state, sheet)` is `Sample(ref state)` with one more rule: when the feet are over a body, below its surface, at or above the slab's underside (surface - 0.15), and the cell under them is intact, the feet are on dry ground (`WaterDepth` 0, `WaterSurfaceY` NaN, `ShoreDistance` MaxValue). Feet below the slab (a swimmer under the ice) are still in water; a removed cell is water. A null sheet is the old call, byte for byte. The server and the client prediction must pass the same sheet in the same state, or they disagree on a step.

- `sheet.Intact(body, x, z)`: the body `Water.BodyAt` gave and the Godot ground point. Two dictionary lookups, no allocation.
- `IceSheet.TopY(body)` = surface + 0.10: the height of the ground an intact cell stands as. `BottomY(body)` = surface - 0.15. The collider (#512) is `IceMesher.Boxes` (per tile; greedy boxes in grid units; `grid.ToMap` to place them).

## Meshing and the anti-flicker rules

`IceMesher.Surface(sheet, tile, quads)` (and the `CellBox` region form, for re-meshing a hole's chunk) gives the greedy quads of a tile in grid units (the house mesher's `Quad`, palette 1 = ice). Use it, not `HouseMesher.Surface`, which closes every tile at its edge.

- **A face only where a solid cell meets a non-solid one.** Across a tile border the neighbour tile of the same body is read: no wall between two solid cells on either side of a border. Test: the area of the faces equals the open sides counted cell by cell, on every tile.
- **No horizontal face within 2 cm of the water.** The faces are at surface - 0.15 and surface + 0.10. A client must not move them (an extra bias, a skirt) toward the surface; draw the water over the sides as it does.
- **No cell where the depth is under 0.25 m** (I4), so the ice stops before the bank and its underside (surface - 0.15) is always at least 0.10 m above the bed at the cell's centre.
- Quads are per tile; a client meshes a tile when a carve or a melt changes it (`IceThaw.Advance` and `IceCycle.Update` report the tile positions).

## Phases (`IceCycle`)

```
Open -> Freezing -> Frozen -> Thawing -> Open
                       ^          |
                       +----------+   (snow returns: Thawing -> Freezing, everything restored)
```

```csharp
var cycle = new IceCycle(sheet, destructionConfig.Ice, seed);   // starts Open: melts the whole sheet
cycle.Update(dt, snowing, changedTiles);                        // server, every tick
```

- **Open**: no ice, every cell removed. The wire sends nothing per tile in Open (the phase says it).
- **Freezing**: entered when it snows in Open or Thawing; every cell is whole at once (`sheet.Restore()`; `changedTiles` gets every tile). The countdown is `ice.freeze_fade_s` (60 s): `cycle.Fade` is 0..1 for the client's fade-in. The ice is solid and reads as ground from the first tick (a decision of #511: only the look fades; change it in #512 if play wants otherwise). It ends in Frozen even if the snow stops.
- **Frozen**: holes stay. The snow stopping starts the thaw.
- **Thawing**: `cycle.Thaw` is the plan; the countdown is its total (`TotalMs`). `Update` removes the due cells each tick. Snow returning: back to Freezing.
- The thaw seed of thaw number n is `cycle.ThawSeed(n)` = hash(base seed, n). **What a peer needs for a thaw**: the removed set at the moment it started (`HouseCells.EncodeRemoved` per tile, which every peer already holds from the carve ops), the seed, and the elapsed time; then `IceThaw.Plan(sheet, seed, cfg.Ice)` and `plan.Advance(elapsedMs)`. A joiner in mid-thaw needs the removed set **as of the thaw's start**, not the current one (the holes it has since lost would be seeds and move every time), then `Advance(elapsed)` in one jump (same state as stepping).

## Thaw (`IceThaw`)

A pure function of (the removed cells when planned, a u32 seed, the `ice` config). In 0.1 s ticks:

1. **Seeds**: every removed cell (a hole), and for each tile K = `thaw_seeds_per_tile` of its intact cells, picked by hash(seed, tile, k) (a tile with K or fewer intact cells makes all of them seeds). Tile identity is (body index, Tx, Ty), not its list position.
2. **Distance**: breadth-first from all seeds over intact cells, 4 neighbours, across tile borders of the same body. A part of the ice no seed reached (a pocket inside a tile that missed its picks) gets its first cell, by tile then cell index, as a seed.
3. **Time**: `min(thaw_max_s, distance * thaw_step_s + noise)`, noise = hash(seed, tile, cell) in [0, `thaw_noise_s`], all in whole ticks.
4. `plan.MeltMs(tile, cell)` (-1 when not planned), `plan.TotalMs`, `plan.Advance(elapsedMs, changedTiles)`: removes every planned cell whose time is at or before elapsed (a counting sort per tile; each call touches only the due cells; never un-removes). A cell carved meanwhile is skipped.
- On the village with the shipped numbers (24 seeds, 3 s, 4 s noise, max 290 s): whole thaw 285.7 s; median cell 55 s, 95th percentile 127 s (the long thin Morava tiles have the farthest cells; distances reach 91 cells). Plan 0.33 s Release for all 2.87 M cells (3.4 s Debug), 51 ms for `Advance` over the whole thaw at 10 Hz.

## Config: house_destruction.json

```json
"materials": { ..., "ice": { "resist": 0.8, "weight": 0, "strength": 0 } },
"ice": { "freeze_fade_s": 60, "thaw_seeds_per_tile": 24, "thaw_step_s": 3, "thaw_noise_s": 4, "thaw_max_s": 290 }
```

- `materials.ice` is optional (a file without it gets 0.8 / 0 / 0); the `ice` section too. `thaw_max_s` is 0..6000; `thaw_seeds_per_tile` at least 1; `thaw_step_s` positive.
- The slab (-0.15 / +0.10 m), the 0.25 m minimum depth, the cell and the tile are constants (`IceConsts`), not config: they are the grid's shape and every peer must agree.
- Whole thaw = longest distance x step + noise, so 3 to 5 minutes means the step and K are tuned together on the real map (`The_whole_thaw_of_the_real_map_takes_3_to_5_minutes`, 180 to 300 s).
## For the next slices

- **#512 (server, wire)**: build the sheet after the house and fence grids with their count as `firstIndex`; run `IceCycle.Update` with the weather; carve tiles in `WorldBlasts` through the existing house carve path (the grid index is `tile.Grid.Index`); phase event with (phase, elapsed, thaw number); join catch-up per phase (Open: none; Freezing/Frozen: removed runs; Thawing: removed runs as of the start); pass the sheet to `Water.Sample` in the server and in `Player.cs`; the ice collider from `IceMesher.Boxes`.
- **#513 (client)**: mesh with `IceMesher.Surface`, fade with `cycle.Fade`, re-mesh the tiles `Advance` and carves report; keep the rules above.
- Frostbite sits on the bed of A-0007 (6 tiles, 130,000 cells) and is taken only while it snows, through a hole in the ice: that rule is #512's; the core only gives the hole.

## Not in the core

No wire, no server wiring, no rendering, no sound, no debris of ice, no snow weather source (`snowing` is the caller's). Later: parallel build per body (the build is single-threaded; Morava is most of it).
