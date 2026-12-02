# Ice (the ice sheet: core #511, server and wire #512, client look #513)

When it snows, ice grows over every water body cell by cell, it breaks like a house, it thaws. Decision: ADR 0048. Core: `godot/ShooterCore/Ice/` (namespace `Drycastle.ShooterCore.Ice`; pure: no Godot, no Random, no file). Server and client glue: `godot/shooter/Ice/` (`IceServer`, `IceWorldNode`, `IceColliders`). Tests: `godot/ShooterCore.Tests/Ice/`.

## Rules

| # | rule |
|---|---|
| I1 | **Built at load from `water.json`**, same input same bytes on the server and every client, on a worker thread (never the main thread). No map format change. Every body, the Morava included. |
| I2 | **Fixed tiles**: 64 m (256 x 256 x 1 cells of 0.25 m) on a lattice of map local metres (tile (0, 0) has its min corner at the map's origin). A body is the set of its non-empty tiles. A tile is a `HouseGrid` (yaw 0: grid +x east, +y north, +z up) so it rides the house carve wire and the house mesher. |
| I3 | **The slab straddles the waterline**: one cell, underside at surface - 0.15 m, top at surface + 0.10 m. No horizontal face of the ice is within 0.15 m of the water. |
| I4 | **A cell exists only where** its centre is inside the body's outline (`WaterBody.Contains`), the body's depth there (`DepthAt`, bilinear) is at least 0.25 m, and no body that `Water.BodyAt` prefers there contains the centre. So an intact cell is exactly where that body's water is. |
| I5 | **Material `ice`** (`CellMaterial.Ice` = 10), its own `resist` (0.8). **Ice skips `Support.Settle`** (`HouseGrid.Floats`): a carve is the whole change. No weight, strength, debris or fallen parts. |
| I6 | **An intact cell is ground**, a removed cell is water (`Water.Sample`, below). Each cell is **solid and walkable the moment it grows**: no fade in the rules (a look may fade, #513). |
| I7 | **Deterministic**: integer maths after the build; no `Random`; the hash is murmur3's finalizer; no hash-set order. Tiles are ordered body, then row (Ty), then column (Tx). |
| I8 | **One state machine**, `Ice.Phase` (`IceCycle.Spec`, docs/state-machines.md): Open -> Freezing -> Frozen -> Thawing -> Open; Freezing -> Thawing and Thawing -> Freezing when the weather turns (the plan is made from the state it has). |
| I9 | **Freezing is a flood fill, the mirror of the thaw**: made from the same cells as the buildings, grown from the shore, from seeds and from ice that still stands. |

## Build

```csharp
var sheet = IceSheet.Build(water, firstIndex: houseGrids);   // tile k is grid FirstIndex + k
```

- `sheet.Tiles` (`IceTile`: `Position`, `Grid`, `Cells` (`HouseCells`), `Body`, `Tx`, `Ty`, `CellCount`), `sheet.CellCount`, `sheet.Hash()`, `Snapshot()` (a copy of every tile's cells, for a plan or a joiner), `Reset()` (Open: every cell removed, op counts 0), `Restore()`.
- **Wire index**: `tile.Grid.Index = firstIndex + tile.Position` (u16). `firstIndex` is the house grids' count (the highest house grid index + 1: `HouseDestructionServer.GridCount`, `HouseWorldNode.GridCount`; 0 with no house file). Fences have their own events and use no grid index. Grid ids are `ice:<body id>:<tx>:<ty>`.
- The village: 188 tiles, 2.87 M cells in about 0.6 s Release, on a worker (`Task.Run`, started where the map is loaded, on the server in `IceServer`'s constructor and on the client in `IceWorldNode.Create`). Nothing ice-related waits for it: until it is built there is no sheet (`Water.Ice.Sheet` is null) and events for it are held.
- Carve: `sheet.TilesNear(x, z, radius, list)` (Godot ground axes), then per tile `CarveOp.From(tile.Grid, mapLocalPoint, radius)` (map local: x east, y north = -z, z up), `tile.Cells.Carves(op, cfg)` (would it remove a cell: a dry run) and `tile.Cells.Apply(op, cfg)`.

## Sampling (`Water.Sample`, `Water.OpenBodyAt`)

`Water` holds the sheet (`water.Ice`, an `IceHandle` the server's and the client's worker fill when the sheet is built), so whoever has the water can ask. `water.Sample(ref state, water.Ice.Sheet)` is `Sample(ref state)` with one more rule: feet over a body, below its surface, in a column whose cell is intact are on dry ground (`WaterDepth` 0, `WaterSurfaceY` NaN), whatever their height; swimming is at the surface only, so the one under a slab is somebody the ice has just grown over, and `MoveState.IceLift` says how far up the top of the slab is. `Player` (the server's body and the client's prediction, one shared step) sets them on it (position and feet up by `IceLift`, no downward speed). A removed cell is water as before. A null sheet is the old call.

- `water.OpenBodyAt(x, z)` is `BodyAt` that answers null where the ice is intact: `ServerCar.Step` (the amphibious craft is not afloat on ice) and `DriveProbe.WaterY` use it, so the amphibious transport drives on the ice and floats again in a hole. The flight sim too (#513): `FlightProbe.WaterY` is `Water.OpenSurfaceY` (`OpenBodyAt`'s surface, negative infinity over intact ice), so a seaplane or helicopter over intact ice has no water under it (`InWater` false, `Agl` from the slab's collider, which the aircraft's ground mask holds) and lands on it, and over a hole it is on the water as before. The server's `ServerCar` probe and the pilot's `FlightClient` prediction build the same probe from the same `Water`, so they agree (`IceFlightTests`).
- `sheet.Intact(body, x, z)`: two dictionary lookups, no allocation. `IceSheet.TopY(body)` = surface + 0.10; `BottomY(body)` = surface - 0.15.

## Meshing and the anti-flicker rules

`IceMesher.Surface(sheet, tile, quads)` (and the `CellBox` region form) gives the greedy quads of a tile in grid units. Use it, not `HouseMesher.Surface`, which closes every tile at its edge.

- **A face only where a solid cell meets a non-solid one.** Across a tile border the neighbour tile of the same body is read. Regions that tile the grid give the same faces together as the whole tile.
- **No horizontal face within 2 cm of the water.** A client must not move the faces toward the surface; draw the water over the sides as it does.
- **No cell where the depth is under 0.25 m** (I4).

## Phases (`IceCycle`)

```
Open -> Freezing -> Frozen -> Thawing -> Open
          |   ^                  |
          |   +------------------+   (snow returns: the freeze is planned from the state it has)
          +--------------> Thawing   (the snow stops mid-freeze: the thaw is planned from the state it has)
```

- **Open**: no ice, every cell removed. **Freezing**: cells grow along the freeze plan; ends in Frozen when the last has. **Frozen**: whole, or as carved; the snow stopping starts a thaw. **Thawing**: cells melt along the thaw plan; ends in Open when the last has.
- One class, both ends of the wire. **Authoritative** (the server): `cycle.Update(dt, snowing, changedTiles)` every tick. A new phase takes `sheet.Snapshot()`, has the plan made from it on a worker (`IceCycle.Worker`; `Inline` for tests), says `PhaseChanged`, and when the plan is ready its clock starts at tick 0; each tick it applies the due cells and says `Ticked(tick)`. **Follower** (a client): `OnPhase`, `OnTick`, `OnStartCells` and `Poll`; no clock, it moves its plan only to the ticks the server says; `Pending` while its plan is being made.
- **Lockstep.** A plan is a pure function of (the cells at the phase event, the seed, the config); a carve op is applied on the state of the ticks said before it. So a client that applies the server's events in the server's order has the server's cells and every carve hash holds. A client holds the events behind its own plan while it is made (`IceReplica` queues them), so a slow worker delays, never reorders. The server and the clients plan from the cells at the phase event: carves between the event and the plan being ready change the live cells, not the plan.
- **Round reset** (`RoundReset()`): every cell removed, no plan, Open; said as a phase with the Reset flag; the next update starts a freeze when it snows.
- A weather change (snow starting or stopping) ends an admin's `/ice freeze|thaw`.

## Freeze (`IcePlan.Freeze`)

A pure function of (the removed cells when planned, a u32 seed, the `ice` config). In 0.1 s ticks:

1. **Sources** (time 0 or by distance): every cell still standing (it is not planned), every cell on the **shore** (a cell of an open tile with a missing 4-neighbour: the body's outline or a depth under 0.25 m beside it), and for each tile K = `freeze_seeds_per_tile` of its open cells picked by hash(seed, tile, k, salt 0xF4EE).
2. **Distance**: breadth-first from all sources over open cells, 4 neighbours, across tile borders of the same body. An open pocket no source reached gets its first cell (by tile, then index) as a source.
3. **Time**: `min(freeze_max_s, distance * freeze_step_s + noise)`, noise = hash(seed, tile, cell) in [0, `freeze_noise_s`], whole ticks.
4. `plan.TimeMs(tile, cell)` (-1 when not planned), `plan.TotalMs`, `plan.Advance(sheet, tick, changed)` adds every cell due (never removes; a carved cell not yet due is added when due). The plan also serves as the thaw (`IcePlan.Thaw`: sources are the holes and K intact seeds, melts instead of adds).
- On the village with the shipped numbers (24 seeds, 1 s, 2 s noise): whole freeze 85.8 s, median cell 14.6 s, 95th percentile 36 s (the cap is 90 s and only a safety). Plan about 0.3 s Release on a worker.

## Thaw (`IcePlan.Thaw`)

Seeds: every removed cell (a hole) and K = `thaw_seeds_per_tile` intact cells per tile; time `min(thaw_max_s, distance * thaw_step_s + noise)`. Shipped: 24 seeds, 3 s, 4 s noise, max 290 s: whole thaw 285.7 s, median 55 s, 95th percentile 127 s. Same hashes and salts as #511's `IceThaw`.

## Wire (protocol 93)

| event | kind | direction | payload |
|---|---|---|---|
| `IcePhase` | 36 | to everyone | `IceCodec.EncodePhase`: u8 phase, u8 flags (Reset 1, Join 2, Removed 4), u32 plan seed, i32 tick (-1, unused) |
| `IceTick` | 37 | to everyone, ten a second while a plan runs | u16 plan tick reached |
| `IceStart` | 38 | to a joiner | a `HouseCells` payload (243 layout): a tile's removed runs as they were when the plan started |
| `HouseCarve` | 242 | to everyone | a carve op on an ice tile: its grid index is `FirstIndex + k`; the house layout and desync check (op seq, hash after) |
| `HouseCells` | 243 | to a joiner, on resync | the tile's removed runs |
| `HouseResync` | 249 | client to server | an ice tile's grid index: the server answers with 243 |

- Everything the ice says goes through one ordered stream (`IceStream`: the cycle's phase and tick, then the carve ops), sent to the clients that are up to date.
- **Join** (`IceStream.BeginJoin` -> `IceJoin.Encode` on a worker -> `Complete`): Open: nothing. **Freezing/Thawing**: 38 for every tile that is not the default of its flag (`Removed`: fully removed when the flag is set), then 36 with the Join flag and the plan's seed, then the stream since the plan started (ticks and carve ops, in order): the joiner makes the plan from the start state and replays. **Frozen**: 36 (Join, with its default), 243 for every tile that is not the default or has seen an op (its op count must match), then the carve ops since the capture. A phase change while it was encoded makes the capture stale: it is taken again. The joiner is sent nothing else of the ice until it has all this; then it gets the live stream.
- The client (`IceReplica`, pure): queues events, applies them within a time budget a frame (1.5 ms) and not while its plan is being made; a desync of a tile asks for a 249 and `RetryResyncs` asks again every 5 s for a tile still waiting.

## Server (`IceServer`)

- Built after the house and fence servers; `Tick(dt)` after the weather's: `Update(dt, _admin ?? weather.Snow)`. **Round start**: ice follows the weather (snowing: a fresh Freezing from Open, else Open). `/ice freeze|thaw` (admin) forces it until the weather changes; `/weather snow|clear` drive it normally.
- **Carving.** Every blast path that carves houses also carves ice (`WorldBlasts.Blast`, `WorldBlasts.Carve`; `/carve` too), at once, by `house_destruction.json` `carve` (the source's radius). **Bullets**: `SceneryServer.Shot` (every bullet, pellet and vehicle gun round) hands the end of the round to `IceServer.Shot`; if it ended within 1.5 m of a body's surface, a sphere of `ice.bullet_radius_m` (0.3 m, about a cell) is queued, no flood. **Vehicles**: `vehicles.json` `breaks_ice: true` (scud, truck, bus, flak, harvester; not humvee, car, golf_mk2, motorcycle, quad, amphibious): each tick spheres along the vehicle's box, as wide as it, are queued at its feet. Queued ops are deduplicated, skipped when they would take nothing (`Carves`), capped at 512 a tick and sent at the tick's end (`Flush`), so a stopped truck costs one cheap check a tick. The ram of a vehicle against a house wall is unchanged (houses only).
- **Colliders** (`IceColliders`, the same class on the client): one static body under the map root, per tile 4 x 4 chunks of 64 cells as trimeshes of the live cells' faces (`IceMesher.Surface` region, `HouseFrame.Triangles`, backfaces solid, layer World). A changed tile is meshed on a worker at most once a second; a chunk whose faces did not change is not set again; finished chunks are set within 1.5 ms of main thread a frame. So shots, vehicles and `WorldQuery` see the ice, trailing the cells by a second or two while the whole sheet is freezing. A player or vehicle whose column grew over them is lifted by `Water.Sample` regardless.
- Cost: nothing ice-related takes more than about 2 ms of the main thread a frame (the sheet, the plans and the joiners' encoding are on workers; events and colliders have a budget).

## Config: house_destruction.json

```json
"materials": { ..., "ice": { "resist": 0.8, "weight": 0, "strength": 0 } },
"ice": { "freeze_seeds_per_tile": 24, "freeze_step_s": 1, "freeze_noise_s": 2, "freeze_max_s": 90,
         "thaw_seeds_per_tile": 24, "thaw_step_s": 3, "thaw_noise_s": 4, "thaw_max_s": 290, "bullet_radius_m": 0.3 }
```

- Both sections optional. `*_max_s` is 0..6000; `*_seeds_per_tile` at least 1; the steps positive. `freeze_fade_s` of #511 is gone.
- The slab (-0.15 / +0.10 m), the 0.25 m minimum depth, the cell and the tile are constants (`IceConsts`), not config.
- The whole freeze on the village must take 60 to 90 s (`The_whole_freeze_of_the_real_map_takes_60_to_90_seconds`), the thaw 180 to 300 s.

## Client (#513): `IceRender`, `IceFx`, `IceCalm`, `shaders/ice.gdshader`

`IceWorldNode._Process` hands the tiles `IceReplica.Drain` says changed to the colliders and to the render, and eases the waves; the replica's `Carved` event (a carve op that took cells, not a freeze or a thaw) feeds the shards. Headless clients (bots, tests) build none of the look.

- **Mesh** (`IceRender`): per tile 4 x 4 chunks of 64 cells (16 m), each a MeshInstance3D with its own ArrayMesh, from `IceMesher.Surface` on a region (greedy, no face between two solid cells, across tile borders too) through `IceMeshData` (indexed quads, Godot map local metres, the colliders' frame). Same pipeline as `IceColliders`: a changed tile is meshed on a worker at most once a second (`RebuildEveryS`), up to 6 tiles in flight, **nearest the camera first**; a chunk whose faces did not change (FNV of the vertices) is not uploaded; finished chunks are uploaded within 1.5 ms of main thread a frame. A new mesh replaces the old in the same call (`ClearSurfaces` + `AddSurfaceFromArrays`), so a chunk is never empty between two meshes. A tile a carve touched (`Urgent`) is rebuilt after 0.15 s, first in line, so the hole and the shards agree. No shadows cast. Cells growing and melting are cells appearing and disappearing, solid at once (ADR 0048); **No chunk is drawn beyond `IceConsts.DrawDistanceM` (600 m from the camera, the chunk's centre)**: `VisibilityRangeEnd` on the chunk MeshInstance3Ds, with `VisibilityRangeFadeMode.Self` and an end margin of `IceConsts.DrawFadeM` (40 m): on the opaque ice that is Godot's dither fade, never a blend (the exact start of the fade within the margin is the engine's; the cut is about 600 m). Colliders and the shards are unaffected. There is **no per-cell pop-in** (a face of the greedy mesh is not a cell, and a dither on it would need a birth time a cell: not done, never blended).
- **Depth under the ice** (per vertex, from the mesher): `IceMeshData.Add(grid, quads, body)` gives every vertex `Beds` = 1 - `body.DepthAt` / `IceConsts.DepthScaleM` (3 m), clamped 0..1 (1: the bed right under the ice, 0: deep), which `IceRender` puts in the vertex colour's red. Deterministic (the body's depth grid, bilinear), cheap (worker thread, one `DepthAt` a vertex). So that the depth is more than four corner samples of a greedy rectangle that may be 16 m wide, quads facing up or down are cut on a lattice of `IceConsts.DepthLatticeCells` (8 cells = 2 m) aligned to the grid, with the cut coordinates set exactly (not lerped): neighbouring quads, chunks and tiles cut on the same lines, the faces stay at their heights (rule 1 below holds), side faces are not cut. About 90 000 quads for the whole village sheet (top and underside, 4 m² each; an estimate from its 2.87 M cells, not measured). A shard (a box, no vertex colour: white) reads as the shallow, light ice.
- **Material** (`ice.gdshader`, one shared ShaderMaterial): opaque, never a blend. **Dark blue, somewhat translucent, faked**: the tone is a function of the depth above: shallow = lighter blue-green with a little of the bed's brown showing through (`shallow_colour`, `bed_colour`), deep = near-black blue (`deep_colour`), slow noise of the world position varies it a little. The top is glossy (roughness 0.05, specular 0.85: the sky and the sun reflect in it) with a fresnel rim toward `sky_colour`, and carries a faint inner layer of bubbles and crack lines (a hashed voronoi's cell edges) that sits 35 cm below the top (the layer is sampled at the view ray's offset, so it slides against the surface as the camera moves, as if inside) and fades out with distance (`detail_range` 70 m, so far ice is flat and cannot shimmer). The sides, a cut through the slab (a hole's walls, the shore), are a lighter cyan (`edge_colour`): thick ice edges. The underside is the deep tone, darker. No textures. `fade` below 1 discards by an interleaved-gradient dither (a sinking shard): opaque pass, no blending.
- **No snow on the ice** (the owner's call): the shader reads no `snow_cover` and has no frost grain; the ice stays dark blue while it snows. `IceRender.LoadShader` no longer declares the global. (Roads: see below.)
- **A real alpha path** (not built, ask first): the ice over the water could be a blended layer over opaque terrain only if the water surface under intact ice were hidden (no water mesh where a cell is whole, so only the opaque bed is behind) and the surface were redrawn at every carve and thaw cell. That is the water mesh's job (`WaterSurfaces`, waves, calm), it would put a seam of blended ice against blended water at every hole, and a hole's sides would still need the opaque path. The opaque fake above has none of this risk; a blend is not worth it unless the owner wants to see fish or the bed in detail.
- **Anti-flicker** (non-negotiable):
  1. Slab faces are never at the water level: the core's rule (no horizontal face within 2 cm of it; the slab is -0.15 / +0.10 m) is kept, the mesh is never moved toward the surface, and `IceClientTests` checks the mesh data for it. The water is drawn over the sides as before.
  2. **Waves ease to 0 on a frozen body** (`IceCalm`, `WaterPalettes.SetCalm`): a body with an intact cell, or any body with ice tiles while the sheet is Freezing (before its first cell), goes to calm 0 over 1.5 s, and back over 1.5 s once its last cell has melted. `WaterPalettes.WaveAmplitude` is times the calm, so the surface mesh (`wave_amp`, set when it moves), the boats' bob and the corpses on the waves all follow. A crest (up to 16 cm on a river) can therefore never rise through the slab's top (10 cm), and the water in a hole is still.
  3. **No ripples, splashes or wading on intact ice**: `WaterClient` reads `Water.WetDepthAt` (0 on intact ice) for the local and remote swimmers and the rockets, and `Water.OpenBodyAt` for wake rings, wading splashes, the craft's bob and `SplashAt`; a bullet that ends on or crosses intact ice (`IceSurface.TopAt`) draws ice chips, not a splash (`WaterClient.BulletSurfaceHit`); `ImpactsClient` draws chips for a burst or plume on ice (the small server puff of a bullet draws nothing, its shot has drawn the chips). `CorpsesClient` lays a body on the slab (no waves, no drift), `FlightClient`'s rotor wash reads the slab's top as dry ground, and `CorpseServer` floats a body only on `OpenBodyAt` water (it lands on the ice's collider). `FlightProbe.WaterY` (the flight sim's water) reads `OpenSurfaceY` too (see the top).
- **Shards** (`IceFx`): a carve that takes cells throws up to 4 small ice pieces from the removed cells (evenly picked), popping up 1.6 to 3 m/s with a little push away from the sphere's centre; in the air they fall, at the water surface they sink at 0.3 m/s and dither away over the last 40 % of 2.2 s. Pool of 24 (the oldest is taken), at most 2 carves a frame throw (a truck's spheres, a joiner's replay), none beyond 80 m or with reduce motion. Client only, no collision. **Chips**: one-shot CPU particles (three banks by size, 3 each) where a bullet, shell or blast meets intact ice.
- **Sounds**: `ice.crack` when a carve took 6 cells or more (a blast, a vehicle), `ice.chip` for a bullet or blast on ice (min gap 70 ms). **Both are placeholders** (sounds.json has no glass or crack sound: `ice.crack` is `shock_crackle` and the bullet impact pitched down, `ice.chip` the casing tink); replace the files with real ice. **Footsteps on ice are not done**: the footstep system has one `footstep` sound and no surface types, so there is nothing to select; it needs a surface lookup first.
- Frostbite sits on the bed of A-0007 and is taken only while it snows, through a hole in the ice: the hole is a removed cell (`sheet.Intact` false). **Under ice** (#515): `sheet.AnyIntact(body, x, z, r)` / `Water.UnderIce(p, r)` (point below the surface, an intact cell centre within `r` flat); `MineralsServer.OnPick` refuses a pick with `MineralPickResult.UnderIce` (r = `MineralRules.UnderIceRadiusM`, 1 m), for any node in a frozen body; `MineralsClient` shows no prompt there.
- **A crystal under water** (any `CrystalFx` whose node lies on the bed of a water body: Frostbite on A-0007): cause of "not occluded": the water surface is blended at `WaterSurfaces.RenderPriority` (-1, depth_draw_never, alpha 0.82 to 0.94) and the crystal's blended things (quartz, particles, glints, icicles) were at priority 0, so they drew over the water whole, and its OmniLight (range 2.2 m) reached past the surface. `MineralsClient` calls `CrystalFx.SetWater(body.SurfaceY)` when the node is below the surface: the crystal's materials go to `UnderWaterPriority` (water's minus 1), so the water blends over them and tints and dims them with its own depth colour (and the opaque ice hides them while it is whole); its lights end before the surface and dim with depth (`Submersion.LightRange`, `LightScale`, floor 25 %); its particle emitters are cut to a volume under the surface and a particle that would rise through it lives only until it reaches it (`FitExtent`, `MaxLifetime`; Frostbite's mist and snow fall, so only the snow's 0.4 m sphere is trimmed); a glint on a facet above the surface is not shown (`AboveWater`). Materials baked into an ArrayMesh surface (Rosaline's rose meshes) keep priority 0. Not measured: the look in game.
- **Roads in the snow** (not the ice's, but the owner's feedback with it): roads do not go white. The `roads` node of every chunk (every highway ribbon: paved, unpaved, footpaths, cycleways; there is no separate pavement or sidewalk mesh in the map) has its own material, `road_map.gdshader` (`MapLoader.RoadGlazeMaterial`, chosen in `SnowMaterialOf`): flat_map's look and, from the same global `snow_cover`, an icy glaze (`snow_glaze` in `snow_cover.gdshaderinc`): the road's own vertex colour mixed up to 60 % toward a pale blue-grey (`GLAZE_ALBEDO`), patchy with faint streaks (two noises of the world position, gone beyond 60 m so a far road cannot shimmer), roughness down to 0.22 and specular up to 0.6. Zero cover is the road as before.
- Not measured: the owner's visual check in game (A-0007 pond, Morava, near and far), and the cost of the 1 500 chunk meshes of a fully frozen village sheet (frustum culling and the 600 m draw distance).
