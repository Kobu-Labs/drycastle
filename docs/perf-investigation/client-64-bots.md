# Client load: one client in a fight of 64 bots (November 2026)

What a frame of the client costs in a full fight: a real client with a window plays by script against 64 bots on the VPS, and reports the same
numbers every player's game reports to the dashboard (`docs/monitoring.md`, "Clients"). The test is repeatable (`perf/vps_client_test.sh`); the
log of every run kept is in `client-logs/`, so a later run can be laid next to it. Updated 2026-11-20 with the first batches of fixes. The server's side of the same fight: `vps-64-bots.md`.

## The machine and the load

- Client: laptop, Intel i7-11850H, NVIDIA T1200 Laptop GPU (4 GB), Vulkan Forward+, Linux. The game's default settings (a new profile).
- The picture is drawn at 1920x1080 whatever size the window has; the frame cap (120, or 20 unfocused) and vsync are off, so fps is what the
  machine can do, not what a player sees.
- The player is scripted (`--perf-play`): sprints, turns a quarter every 1.5 s, jumps, fires half a second of every two, dies and respawns.
- Server: the VPS with `--bots 64`, map `0.14.0-village` (145 chunks). Ping about 60 ms.
- Not in the load: other humans, driving or flying, killstreaks, a Bigfoot / Gang / Scud event, the menus, the tactical map.

## How to run it

```
perf/vps_client_test.sh <label>                 # restarts the live server twice: only when nobody plays; opens a game window on ssh host gpu for 5.5 minutes
perf/client_summary.py docs/perf-investigation/client-logs/*.log.gz out/perf/client/<stamp>-<label>.log
```

- Since 2026-12-02 the client runs on the measuring machine (ssh `HOST`, default `gpu`: RTX 4050 Laptop, i9-14900HX, under `prime-run`) through
  `perf/remote_client.sh`; this machine only exports and summarises. `LOCAL=1` runs here (explicit opt-in).
- The script exports the committed code to `out/perf/client-build` (again whenever HEAD moved; it refuses a changed `godot/` tree) and pushes it.
  There it uses the map, assets and private pack of the launcher's install (`~/.local/share/Drycastle/game`; it must be the server's map build,
  printed before the run). `EXPORT=1` exports again regardless; another commit: `perf/export_client.sh <ref>`, then `BUILD=out/perf/builds/<commit> EXPORT=0`.
- The window opens on the hidden workspace (`WORKSPACE=6`) at a fixed 1920x1080.
- It restarts the server with the bots, runs the client for 330 s (`PLAY_SECONDS`; `RES`, `BOTS`; `GPU=intel` with `LOCAL=1`), keeps the `client: perf` lines,
  and puts the server back. It refuses when somebody plays or an override file is already on the VPS.
- The card is sampled every second; the log's second line is `# gpu:` (power, clock, temperature, share of time the card was power-capped).
- `client_summary.py` prints the median over the 10 s windows of each run (the first 3 left out: joining, shaders, the first spawn), the card
  state, the scopes in ms per second and per frame, and the cost per event.
- `perf/run_route.py` (offline route, no server) runs on the measuring machine too (`--host`, `--build <ref|export dir|installed>`; `--local` to run here).

The server must know the client's protocol version (an export of another branch may not match the live server). A server without
`EventKind.ClientReport` still gives a valid run: the log is the client's own; only the dashboard stays empty.

Traps met:
- The client aborts when it quits (after the play, in the engine's renderer teardown); the run is good when the log has its windows.
- The engine's error output lands in the middle of log lines; the summary reads `name=number` pairs wherever they are.
- Without `--perf-play` reaching the client the frame cap of an unfocused window (20 fps) is all the run records: check `fps` is not 20.
- The engine's "process time" counter is the worst frame of each second, not the mean (`process_peak_ms`).
- The card's power state decides the frame rate (next section). Read `# gpu:` before comparing anything with a frame time in it.

## The card decides the frame rate

The frame is GPU-bound. The laptop's firmware lets the card run at about 40 W for roughly one route (about 10 ms GPU per frame on the offline
route), then caps it at 20 W (about 30 ms for the same scene). A/B of the baseline build and the batch 3 build on the offline route in the same
capped state: 29.9 ms vs 30.5 ms.

- `fps`, frame times and `render_gpu_ms` must not be compared across the client runs. Card power per run is in the table below: batch 3 ran at
  the lowest power and shows 29 fps for that reason.
- The 2026-11-18 baseline's card state was not recorded: its GPU time and fps do not compare with the 2026-11-20 runs either.
- Batch 2's frame percentiles are also disturbed: compiles were running on the machine during it.
- What compares: nodes, draw calls, memory, allocation, collections and pause, scopes in ms per second for time-driven work, cost per event.
- Scopes in ms per second of per-frame work rise and fall with fps (the frame cap is off); that is why the summary also prints them per frame.

## Results

Medians over the 10 s windows. Batch 1 = commits up to `7d971f10`, batch 2 = up to `8fc369f6` plus `d03c0016`, batch 3 = up to `55aa4bd6`.
(Batch 2's log header names `55aa4bd6`, but its scopes and node count are those of the commits up to `8fc369f6`.)
The 2026-11-20 baseline is `main` before the batches (`aa5f5a79`).

| | 11-18 baseline | 11-20 baseline | Batch 1 | Batch 2 | Batch 3 |
|---|---|---|---|---|---|
| Log in `client-logs/` (`2026-11-..`) | `18-0-baseline` | `20-0-baseline-main` | `20-1-batch1` | `20-2-batch2` | `20-3-batch3` |
| Card state | unknown | 28.9 W, 98 % capped | 33.5 W, 99 % | 33.1 W, 98 % | 25.5 W, 100 % |
| Windows | 29 | 28 | 28 | 29 | 29 |
| **Not comparable (card)** | | | | | |
| Frames per second | 52.1 | 56.2 | 66.9 | 57.8 | 29.4 |
| Frame time p50 / p99, ms | 18.3 / 36.8 | 17.9 / 36.0 | 14.8 / 29.3 | 15.3 / 64.3 | 32.8 / 51.8 |
| Frames over 33 ms per 10 s | 6 | 7 | 4 | 21 | 104 |
| Render time per frame: processor / card, ms | 4.0 / 10.9 | 3.3 / 15.5 | 2.6 / 13.4 | 3.9 / 13.7 | 3.0 / 33.3 |
| **Comparable** | | | | | |
| Draw calls per frame | 2317 | 2319 | 1865 | 1805 | 1790 |
| Primitives per frame, thousands | 3510 | 4219 | 4409 | 4659 | 5166 |
| Nodes in the scene | 240,757 | 308,089 | 305,727 | 305,846 | 52,289 |
| Process memory, MB | 4256 | 4593 | 4435 | 4489 | 3948 |
| C# heap, MB | 847 | 987 | 814 | 885 | 883 |
| Video memory, MB | 1869 | 2006 | 1917 | 2055 | 1955 |
| Allocation, MB/s | 7.8 | 8.2 | 7.6 | 6.5 | 4.5 |
| Collections per 10 s (gen0 / gen1 / gen2) | 6 / 6 / 0 | 6 / 6 / 0 | 6 / 6 / 0 | 5 / 5 / 0 | 4 / 3 / 0 |
| Collector pause per 10 s, ms | 109 | 79 | 95 | 86 | 40 |
| Slowest frame of the run, ms | 296 | 295 | 296 | 285 | 269 |
| Traffic in / out, kB/s | 38.9 / 1.9 | 39.7 / 1.9 | 37.4 / 1.9 | 38.1 / 1.9 | 39.1 / 1.9 |

Primitives per frame went up from run to run (4.2 to 5.2 million); no fix aimed at it, cause not looked at.

### Before and after: 11-20 baseline to batch 3

| | Baseline | Batch 3 |
|---|---|---|
| Nodes | 308,089 | 52,289 |
| Draw calls per frame | 2319 | 1790 |
| Process memory, MB | 4593 | 3948 |
| Allocation, MB/s | 8.2 | 4.5 |
| Collections per 10 s, gen1 | 6 | 3 |
| Collector pause per 10 s, ms | 79 | 40 |
| `net` scope, ms/s (own work only) | 2.2 | 2.6 |
| `net_events`, ms/s | 64.9 | 22.1 |
| `net_snapshot`, ms/s | 5.0 | 7.7 |
| `Shot`, us per event | 226 | 137 |
| `WorldSpawn`, us per event | 8897 | 534 |
| `Explosion`, us per event | 7900 | 2041 |
| `PelletFan`, us per event | 435 | 147 |
| `Launch`, us per event | 1423 | 741 |
| `players`, ms/s (ms per frame) | 36.8 (0.66) | 26.5 (0.90) |
| `vehicles`, ms/s (ms per frame) | 12.2 (0.22) | 10.8 (0.37) |
| all scopes, ms/s (ms per frame) | 163 (2.90) | 112 (3.82) |

Per frame the `players`, `vehicles` and all-scopes numbers are higher in batch 3, with half the fps: per-frame work is not cut by the
batches that touched it, and the ms/s fall is mostly the lower frame rate.

### Per batch

| | Baseline | Batch 1 | Batch 2 | Batch 3 |
|---|---|---|---|---|
| Draw calls | 2319 | 1865 | 1805 | 1790 |
| Nodes | 308,089 | 305,727 | 305,846 | 52,289 |
| Allocation, MB/s | 8.2 | 7.6 | 6.5 | 4.5 |
| `net_events`, ms/s | 64.9 | 63.5 | 30.7 | 22.1 |
| `Shot`, us per event | 226 | 326 | 220 | 137 |
| `WorldSpawn`, us per event | 8897 | 7140 | 667 | 534 |
| `Explosion`, us per event | 7900 | 14600 | 14009 | 2041 |
| `creatures` (animals + flocks), ms per frame | 0.37 | 0.38 | 0.50 | 0.62 |
| `creatures_animals`, ms per frame | - | - | 0.45 | 0.54 |

The client's scopes, ms per second of play (10 ms/s is 1 % of a core; 1 ms per frame is 1000 / fps ms/s), 11-20 baseline and batch 3 (the
2026-11-18 run had no split of `net`):

| Scope | 11-18 baseline | 11-20 baseline | Batch 3 | What it is |
|---|---|---|---|---|
| `net` | 71.4 | 2.2 | 2.6 | packets read and applied; from 11-20 the events and the snapshot are their own scopes |
| `net_events` | - | 64.9 | 22.1 | events handled (shots, hits, kills, spawns, blasts) |
| `net_snapshot` | - | 5.0 | 7.7 | snapshots decoded |
| `net_world` | - | 2.2 | 2.0 | world channel |
| `players` | 44.9 | 36.8 | 26.5 | remote players, corpses, ground items, care packages, turrets |
| `creatures` | 29.6 | 20.7 | 0.14 | batch 3: the part not in the four below |
| `creatures_animals` / `_flocks` | - | - | 16.0 / 2.4 | citizens and Gang under 0.1 each |
| `vehicles` | 16.4 | 12.2 | 10.8 | cars, harvester, aircraft |
| `predict` | 13.3 | 10.2 | 14.2 | the physics step: own input, prediction, sending |
| `view` | 8.3 | 5.8 | 5.6 | water, viewmodel, shake, dust, death |
| `projectiles` | 2.4 | 2.2 | 1.9 | |
| `hud` | 0.8 | 0.7 | 0.5 | |
| all | 187 | 163 | 112 | 3.6 / 2.9 / 3.8 ms of a frame; the rest of the frame is the engine and the card |

### RTX 4050 Laptop (ssh `gpu`), 2026-12-02: three builds

Not the T1200 of the tables above: ssh host `gpu` (RTX 4050 Laptop, i9-14900HX, `prime-run`), same test and load (64 bots on the VPS, server
v0.16, protocol 90, map `0.16.1-village`; client map `map-20261128-8d788d30`). One run each, back to back, 13:06-13:40 UTC. Medians over the 10 s
windows (`perf/client_summary.py`). Logs: `client-logs/2026-12-02-gpu-*.log.gz`.

| | Baseline | Port | Triangle cuts |
|---|---|---|---|
| Branch | `origin/release-0.17v` | `perf-port-0.17v` | `perf-triangle-cuts` (port merged in, cover range 600 m) |
| Commit | `0d695248` | `def3b8ef` | `eb2bb5c9` |
| Log | `2026-12-02-gpu-1-release-0.17v` | `2026-12-02-gpu-2-perf-port-0.17v` | `2026-12-02-gpu-3-perf-triangle-cuts` |
| Card state | 54.2 W, 2454 MHz, 88 °C, 58 % capped | 54.5 W, 2331 MHz, 89 °C, 78 % | 55.8 W, 2343 MHz, 89 °C, 87 % |
| Windows | 30 | 29 | 29 |
| Frames per second | 76.9 | 89.8 | 105 |
| Frame time p50 / p99, ms | 11.25 / 25.25 | 9.75 / 22.5 | 8.5 / 17.75 |
| Worst frame per window (median) / of the run, ms | 38.1 / 260 | 38.4 / 280 | 29.6 / 112 |
| Frames over 33 / 50 / 100 ms per 10 s | 1 / 0 / 0 | 1 / 0 / 0 | 0 / 0 / 0 |
| Render time per frame: processor / card, ms | 3.18 / 5.12 | 3.28 / 5.25 | 2.97 / 3.73 |
| Draw calls per frame | 2993 | 3137 | 3062 |
| Primitives per frame, thousands | 4333 | 4110 | 2610 |
| Nodes in the scene | 55,936 | 54,896 | 54,972 |
| Process memory, MB | 5369 | 5446 | 5910 |
| C# heap, MB | 1051 | 1181 | 1345 |
| Video memory, MB | 2045 | 2073 | 2128 |
| Allocation, MB/s | 8.9 | 7.2 | 6.8 |
| Collections per 10 s (gen0 / gen1 / gen2) | 5 / 5 / 0 | 4 / 4 / 0 | 4 / 4 / 0 |
| Collector pause per 10 s, ms | 85 | 59 | 51 |
| Map merge (`map merge:` line) | - | 322 of 1216 candidates folded into 87 | 222 of 1289 into 37 |
| `net_events`, ms/s | 32.9 | 19.5 | 7.9 |
| `players`, ms/s (ms per frame) | 41.5 (0.54) | 40.0 (0.45) | 43.8 (0.42) |
| `creatures` (animals + flocks), ms/s | 24.0 (no split) | 35.4 | 39.1 |
| `vehicles`, ms/s (ms per frame) | 18.7 (0.24) | 23.8 (0.26) | 27.5 (0.26) |
| `view`, ms/s | 7.9 | 11.4 | 12.9 |
| `predict`, ms/s | 8.6 | 9.7 | 9.4 |
| `net_snapshot`, ms/s | 4.3 | 4.8 | 5.2 |
| all scopes, ms/s (ms per frame) | 143 (1.87) | 152 (1.69) | 153 (1.45) |
| `Shot`, us per event (per s) | 128 (120) | 113 (123) | 53 (121) |
| `WorldSpawn`, us per event | 2785 | 243 | 124 |
| `Explosion`, us per event | 5889 | 1677 | 1460 |
| `PelletFan`, us per event | 297 | 233 | 93 |
| `Launch`, us per event | 1209 | 627 | 520 |
| `MatchState`, us per event | 147 | 242 | 195 |
| Ping, ms / loss, % / reconciles per 10 s | 62 / 0.09 / 0 | 52 / 0.06 / 1 | 63 / 0.03 / 0 |

Noise: one run each, so no run-to-run spread is known. The spread between windows of a run (interquartile range) is the yardstick used:
- Outside it, read as real: triangle cuts' card time 5.1-5.3 to 3.7 ms per frame (-28 %; windows 3.4-4.0 vs 4.6-5.8) and primitives 4.1-4.3 to
  2.6 M (-40 %), at the same card power (54-56 W); same direction and size as the offline route (-34 %, -48 %). Its process memory +460-540 MB
  (windows 5.88-5.96 GB vs 5.26-5.50 GB; the LOD meshes are the likely cause, not looked at). Per-event costs `WorldSpawn`, `Explosion`, `Launch`
  of baseline vs the port (2-10x). `net_events` per second.
- Inside it: draw calls (2993 / 3137 / 3062; windows 2.5-3.6k in each run), nodes, video memory (+4 %), C# heap (the windows run from 0.7 to 1.4 GB:
  the sawtooth of the collector), port vs triangle cuts on allocation, collections and pause, `players` and `predict` per frame.
- Not decidable with one run: fps and frame times. They rise in the order of the card time (77 / 90 / 105 fps, p99 25 / 22.5 / 17.75 ms), but on
  this machine fps follows the hot processor (offline route above), and capped share differs (58 / 78 / 87 %). Baseline vs port fps (windows 71-86
  vs 82-105) overlaps. The worst frame of the run (260 / 280 / 112 ms) is one frame each.
- Allocation and pause baseline vs port (8.9 to 7.2 MB/s, 85 to 59 ms per 10 s): windows overlap (8.2-12.8 vs 6.1-9.2); same direction as the 11-20 batches.
- `Shot` 113 to 53 us and `PelletFan` 233 to 93 us per event in triangle cuts: no commit there aims at them; one run; cause not looked at.
- `vehicles` and `view` ms/s rise with fps; per frame they are flat.
- Baseline has no `creatures` sub-scopes; its 24.0 is the whole scope.
- Exit: every build prints heap corruption at exit and is killed (137) after the play, as on the offline route; all three runs complete (32-33 windows).

## What was done

Issue titles as on GitHub. Commits in `git log aa5f5a79..HEAD`.

| Batch | Issue | Result |
|---|---|---|
| 0 | #386 Client performance: finish measuring what costs GPU time and what is inside net | test on its own export, card state per run, per-event costs, baseline of `main` |
| 1 | #441 Client perf: merge static chunk meshes per material to cut draw calls (2,317 per frame) | draw calls 2319 to 1865; no GPU time gain |
| 1 | #443 Client perf: clutter grouping produces more nodes than intended (F-07) | stored clutter in 64 m cells, MultiMesh from 24 instances; 4,171 to 2,898 nodes |
| 1 | #444 Client perf: limit sun shadow distance and turn off shadow casting on small props and the viewmodel; #458 Client perf: redraw minimap and day-night parameters only on change | shadows to 150 m; minimap and day-night on change |
| 1 | #447 Client perf: opaque explosion particles and cheaper water blending | explosion fire and sparks opaque; water part not done |
| 1 | #448 Client perf: shared materials for characters instead of four per character | shared suit, gear, tuft materials (but see bugs) |
| 1 | #449 Client perf: reduce animation rate for far and off-screen characters; #450 Client perf: cheap corpses (static mesh after ragdoll settles) | 30/15/5 Hz far characters; settled corpses freeze |
| 1 | #451 Client perf: update far creatures and citizens at a lower rate | far creatures update every 2nd to 6th frame |
| 1 | #453 Client perf: pool explosion effects instead of building nodes per blast; #454 Client perf: remove per-shot tween and closure allocation in shot effects | blast kit animates itself; tracers in their own `_Process` |
| 2 | #455 Client perf: split the net scope and cut snapshot and event handling cost | `net` split; shots culled by range before lookups; direct handlers for Shot, PelletFan, WorldSpawn; pooled corpse views; characters built once; creature sub-scopes. `WorldSpawn` 8897 to 667 us per event |
| 2 | #451 Client perf: update far creatures and citizens at a lower rate | pacing without engine calls per creature (camera and planes once a frame, stride every 8th frame) |
| 3 | #442 Client perf: cut scene node count (240k) by merging clutter and props into per-chunk meshes | tree solids are shape owners of their body, not `CollisionShape3D` nodes: 305,846 to 52,289 nodes |
| 3 | #457 Client perf: prewarm shader and material variants at load | effects drawn once in a hidden viewport behind the loading screen |
| 3 | #453 Client perf: pool explosion effects instead of building nodes per blast | dust wave samples its ground over about 6 frames, not 1,089 rays in one; `Explosion` 14009 to 2041 us per event |
| 3 | #452 Client perf: remove per-frame allocations in the hot paths (7.8 MB/s, gen1 hitches) | decoders reuse dictionaries; name tag per remote; no `GetChildren` per frame; `Launch`, `Explosion` on the direct route. Allocation 6.5 to 4.5 MB/s, gen1 5 to 3 per 10 s |
| 3 | #455 Client perf: split the net scope and cut snapshot and event handling cost | muzzle node and flash kept per held weapon; `Shot` 220 to 137 us per event |

### Tried, no gain seen

- Far-creature pacing (#451 Client perf: update far creatures and citizens at a lower rate) and far-character animation rate (#449 Client perf:
  reduce animation rate for far and off-screen characters) do not show in their scopes. `creatures` is almost all animals, 0.45 ms per frame in
  batch 2. The engine's animation time is outside the scopes and cannot be separated while the card state changes.
- Merging chunk meshes (#441 Client perf: merge static chunk meshes per material to cut draw calls (2,317 per frame)) cut draw calls, not GPU time.
- `Shot` cost per event did not move until batch 3 (226, 326, 220, 137 us).

### Bugs found on the way

- The suit shader of #448 Client perf: shared materials for characters instead of four per character did not compile in batch 1; fixed in
  `d03c0016` (batch 2 onwards).
- The `!is_inside_tree()` error: 372 per run at baseline, 270 in batch 1, 0 from batch 2.

## What it shows now

- The frame is the engine's and the card's, not the scripts': scripts are 2.9 to 3.8 ms of a frame. Frame rate follows the card's power state.
- Scene weight: nodes 308k to 52k, draw calls 2319 to 1790, process memory 4.6 to 3.9 GB. Ground-object collision nodes (about 9k) stay: the
  nav bake reads them.
- Events were the costliest scope part (`net_events` 65 ms/s); now 22 ms/s. `WorldSpawn` and `Explosion` per event fell about 17x and 4x.
  `Shot` is now the largest event (137 us, about 117 per second).
- Allocation 8.2 to 4.5 MB/s; gen1 collections 6 to 3 per 10 s; every collection is still a gen1 and as long as a frame on an 880 MB heap.
- `players` is the largest per-frame scope (0.9 ms per frame), `animals` the next (0.54).
- Network: 30 snapshots a second, no reconciles, loss 0.03 to 0.09 %.

### Open

- Nobody has looked at the game since the changes: characters' suits, opaque explosion fire, far creatures and players, the dust wave.
- The slowest frame of a run is still about 270-295 ms; prewarm (#457 Client perf: prewarm shader and material variants at load) did not remove it.
- #447 Client perf: opaque explosion particles and cheaper water blending: the water part is not done.
- GPU cost breakdown: being measured separately on the offline route.

Not measured: another graphics card or settings, driving and flying, killstreaks, events, a real player's input, more than one human.

## GPU time on the offline route

`perf/run_route.py --variants ... --build <ref>`: offline client, 1920x1080, fresh profile (game defaults), frozen clock at the start hour, a
fixed walk over the spawn points (1.5 s dwell, 0.6 s settle per view), the summary written by `PerfRoute.cs`. GPU / CPU render ms = the engine's
per-frame render times (mean); draws = mean per view; primitives = mean per frame. Card = mean over the seconds it was busy; capped = share of
those seconds with a power or thermal clock reason (nvidia-smi `clocks_event_reasons`, mask 0x6c).

### RTX 4050 Laptop (ssh `gpu`), 2026-12-02

Exports made here (`perf/export_client.sh`), pushed with `perf/remote_client.sh`; map `map-20261128-8d788d30` (the 0.16 launcher install there).
Baseline = `origin/release-0.17v` `0d695248`; port = `perf-port-0.17v` `9cf2c4a9` run with `--perf-nomerge` (it crashes without, below).
Raw: `out/perf/20261202T11*/R1-0.17v-gpu-*`.

| Build | Variant | Renderer, MSAA | GPU ms mean / p95 | CPU render ms | fps | Draws | Prims, M | Card | Capped |
|---|---|---|---|---|---|---|---|---|---|
| 0d695248 | base | Forward+, 2x | 5.34 / 9.3 | 2.75 | 144 | 2757 | 4.09 | 59 W, 2142 MHz, 89 °C | 99 % |
| 0d695248 | mobile | Mobile, off | 2.92 / 5.2 | 2.69 | 169 | 4367 | 3.78 | 52 W, 2131 MHz, 91 °C | 94 % |
| 0d695248 | mobile-msaa2 | Mobile, 2x | 3.39 / 5.5 | 3.09 | 146 | 4367 | 4.39 | 53 W, 2136 MHz, 90 °C | 95 % |
| 0d695248 | msaa0 | Forward+, off | 5.36 / 9.5 | 3.95 | 108 | 2758 | 4.44 | 53 W, 2147 MHz, 89 °C | 96 % |
| 0d695248 | scale75 | Forward+, 2x, 0.75 bilinear | 4.73 / 9.1 | 3.92 | 109 | 2757 | 4.01 | 52 W, 2150 MHz, 89 °C | 87 % |
| 0d695248 | noglow | Forward+, 2x | 5.02 / 8.8 | 3.80 | 111 | 2756 | 4.19 | 53 W, 2098 MHz, 89 °C | 91 % |
| 0d695248 | noshadow (does not hold in this build) | Forward+, 2x | 5.66 / 9.6 | 4.27 | 96 | 2754 | 4.29 | 52 W, 2047 MHz, 89 °C | 88 % |
| 9cf2c4a9 | base | Forward+, 2x | 5.41 / 9.6 | 4.35 | 97 | 2877 | 4.29 | 53 W, 2132 MHz, 89 °C | 93 % |
| 9cf2c4a9 | mobile | Mobile, off | 3.22 / 5.7 | 3.57 | 127 | 4581 | 4.48 | 51 W, 2118 MHz, 90 °C | 88 % |
| 9cf2c4a9 | mobile-msaa2 | Mobile, 2x | 3.05 / 6.0 | 3.30 | 134 | 4582 | 3.70 | 52 W, 2084 MHz, 90 °C | 91 % |
| 9cf2c4a9 | msaa0 | Forward+, off | 4.89 / 9.3 | 4.07 | 102 | 2876 | 3.87 | 53 W, 2195 MHz, 90 °C | 92 % |
| 9cf2c4a9 | scale75 | Forward+, 2x, 0.75 bilinear | 4.80 / 8.8 | 4.19 | 101 | 2877 | 4.16 | 53 W, 2117 MHz, 89 °C | 88 % |
| 9cf2c4a9 | noglow | Forward+, 2x | 5.01 / 9.3 | 4.41 | 96 | 2875 | 4.30 | 51 W, 2120 MHz, 89 °C | 83 % |
| 9cf2c4a9 | noshadow | Forward+, 2x | 5.19 / 9.1 | 4.12 | 96 | 2513 | 4.04 | 52 W, 2193 MHz, 89 °C | 88 % |

- Card state: all 14 runs at about 52 W, P0 (dropping to P3-P8 in the loading seconds), 89-91 °C, "SW thermal slowdown" most busy seconds:
  comparable with each other. The first two runs of the day, cooler, are not: baseline base 4.83 ms at 73 W (196 fps, CPU render 1.93 ms),
  port nomerge base 5.16 ms at 63 W.
- The frame is not GPU-bound on this machine: about 5 ms GPU at about 100 fps. fps and CPU render time fell with the heat (196 to 96-144 fps,
  1.9 to 4.4 ms CPU render) while GPU time hardly moved: fps here measures the hot processor, not the card.
- Builds: base, msaa0, scale75, noglow within ±0.5 ms of each other, inside the noise of one run each. Draws 2757 vs 2877 (+4 %) without the merge.
- Mobile is the only switch that clearly pays: GPU time 5.3 to 2.9-3.4 ms (about -40 %), with more draw calls (4.4-4.6k).
- MSAA, glow and the 0.75 scale move GPU time by 0 to 0.6 ms (under 12 %).
- The baseline's no-shadow switch does not hold (draws unchanged, GPU time not lower); the port's (`c9779e05`) does: draws 2877 to 2513, 5.41 to 5.19 ms.
- The baseline's summary names the renderer `forward_plus` for the Mobile runs; the engine's log line ("Forward Mobile") shows Mobile ran.
- Not run: `noprepass` (not in this batch), the port with its chunk merge (crash).
- Port crash: `9cf2c4a9` with the chunk merge on (its default) segfaults about 3 s after start, twice, in a .NET long-running worker thread
  (the map prefetch workers are `TaskCreationOptions.LongRunning`). `--perf-nomerge` runs. Likely the merge arrays read in `PrepareChunk` on the
  prefetch workers (`e096dc43`, #441 Client perf: merge static chunk meshes per material to cut draw calls (2,317 per frame)). Confirmed and
  fixed (`ee953e23`, `ff056be3`): next section.

### RTX 4050 Laptop (ssh `gpu`), 2026-12-02, merge fixed; `perf-triangle-cuts`

One session, 12:20-12:45 UTC, every build/variant twice (pass 2 in reverse order). Same route, map and method as above; draws = mean per view.
Builds: `origin/release-0.17v` `0d695248`; `perf-port-0.17v` `ff056be3` (merge crash fixed, below); `perf-triangle-cuts` `a66d9cc0`
(`perf-port-0.17v` merged in, plus draw ranges, prefab LODs, shadow-only baked trees, detail-patch ranges). Raw: `out/perf/20261202T12[2-4]*/`.

| Branch | Build | Variant | Pass | Renderer, MSAA | GPU ms mean / p95 | CPU render ms | fps | Draws | Prims mean / p50, M | Card | Capped |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `origin/release-0.17v` | 0d695248 | base | 1 | Forward+, 2x | 5.37 / 9.3 | 3.07 | 132 | 2757 | 4.10 / 3.30 | 59 W, 2169 MHz, 89 °C | 95 % |
| `origin/release-0.17v` | 0d695248 | base | 2 | Forward+, 2x | 5.27 / 9.8 | 3.73 | 112 | 2755 | 4.03 / 3.30 | 55 W, 2139 MHz, 90 °C | 96 % |
| `perf-port-0.17v` | ff056be3 | base (merge on) | 1 | Forward+, 2x | 5.44 / 9.5 | 3.42 | 119 | 2785 | 4.16 / 3.80 | 58 W, 2106 MHz, 89 °C | 96 % |
| `perf-port-0.17v` | ff056be3 | base (merge on) | 2 | Forward+, 2x | 5.14 / 8.8 | 3.56 | 114 | 2786 | 3.83 / 2.54 | 56 W, 2136 MHz, 89 °C | 93 % |
| `perf-port-0.17v` | ff056be3 | nomerge | 1 | Forward+, 2x | 5.44 / 9.7 | 3.91 | 108 | 2877 | 4.37 / 3.79 | 54 W, 2102 MHz, 90 °C | 90 % |
| `perf-port-0.17v` | ff056be3 | nomerge | 2 | Forward+, 2x | 5.61 / 9.6 | 3.97 | 100 | 2872 | 4.46 / 3.87 | 54 W, 2100 MHz, 90 °C | 90 % |
| `perf-triangle-cuts` | a66d9cc0 | base | 1 | Forward+, 2x | 3.53 / 5.1 | 2.62 | 153 | 2361 | 2.07 / 1.84 | 54 W, 2097 MHz, 90 °C | 94 % |
| `perf-triangle-cuts` | a66d9cc0 | base | 2 | Forward+, 2x | 3.50 / 4.7 | 2.68 | 147 | 2361 | 2.14 / 1.84 | 53 W, 2144 MHz, 89 °C | 89 % |
| `perf-triangle-cuts` | a66d9cc0 | base, `--extra=--perf-noranges` | 1 | Forward+, 2x | 4.48 / 6.7 | 3.70 | 114 | 2782 | 3.21 / 3.17 | 53 W, 2116 MHz, 89 °C | 89 % |
| `perf-triangle-cuts` | a66d9cc0 | base, `--extra=--perf-noranges` | 2 | Forward+, 2x | 4.27 / 6.4 | 3.49 | 123 | 2783 | 2.81 / 2.95 | 53 W, 2131 MHz, 89 °C | 89 % |
| `perf-triangle-cuts` | a66d9cc0 | mobile | 1 | Mobile, off | 2.05 / 3.5 | 2.12 | 196 | 2412 | 2.11 / 1.88 | 50 W, 2124 MHz, 89 °C | 89 % |
| `perf-triangle-cuts` | a66d9cc0 | mobile | 2 | Mobile, off | 2.05 / 2.9 | 2.01 | 207 | 2411 | 2.13 / 1.88 | 51 W, 2105 MHz, 90 °C | 93 % |

- Card state: all 12 runs 50-59 W, P0, 2097-2169 MHz, 89-90 °C, capped 89-96 % (SW thermal slowdown): comparable. fps (100-207) follows the
  hot CPU; GPU ms, draws and primitives are the numbers to read.
- Merge (port base vs nomerge): draws 2875 to 2786 (-3 %), primitives 4.4 to 3.8-4.2 M, GPU 5.53 to 5.29 ms (-4 %, inside the pass-to-pass
  spread). Port with merge vs baseline: GPU, draws and primitives within 2 %. Scene nodes 46,670 to 46,433 with the merge: it folds few nodes.
- `perf-triangle-cuts` vs baseline: GPU 5.32 to 3.52 ms (-34 %), p95 9.5 to 4.9 ms, draws 2756 to 2361 (-14 %), primitives 4.07 to 2.1 M
  (-48 %), CPU render 3.4 to 2.65 ms.
- Its draw ranges (`--perf-noranges` off): 4.38 to 3.52 ms, 2783 to 2361 draws, 3.0 to 2.1 M primitives. The rest (LODs, shadow-only trees)
  against the port: 5.29 to 4.38 ms, 4.0 to 3.0 M primitives, draws unchanged.
- `perf-triangle-cuts` mobile: 2.05 ms, 2411 draws, 2.1 M primitives (Forward+ 3.52 ms).
- Exit: every build, the baseline too, prints heap corruption at exit ("corrupted size vs. prev_size" / "double free") and is killed (exit
  137) after the summary is written; not new.
- Merge crash, cause: `PrepareChunk` (prefetch worker) read the merge nodes with `GltfState.GetSceneNode`. `GenerateScene` replaces each
  `ImporterMeshInstance3D` by a `MeshInstance3D` and frees it; the state keeps the freed pointer, so the worker read freed memory (segfault,
  timing-dependent). Fixed in `ee953e23`: the worker walks the generated scene and maps nodes by their (unique) glTF names. Next failure,
  `IndexOutOfRange` at load: the merge took the array format from the drawn surface (the engine adds tangents the glTF has not), then read the
  missing tangents from the kept arrays. Fixed in `ff056be3`: format and lengths from the kept arrays (`ArraysFormat`).

### NVIDIA T1200 Laptop (development laptop), 2026-11-20

Checkout `2044ffc1` (batch 3 code), 32 views on that day's map, card free (44-45 W, P0, 81-86 °C, power-cap reason only).
Raw: `out/perf/20261120T20*/gpu11-nvidia-*` of the main checkout.

| Variant | Renderer, MSAA | GPU ms mean / p95 | CPU render ms | fps | Draws | Prims, M | Card |
|---|---|---|---|---|---|---|---|
| base | Forward+, 2x | 9.81 / 16.1 | 1.89 | 101 | 1232 | 4.19 | 44 W, 1629 MHz |
| mobile | Mobile, off | 5.53 / 9.4 | 1.45 | 176 | 2888 | 4.10 | 44 W, 1561 MHz |
| mobile-msaa2 | Mobile, 2x | 5.85 / 10.3 | 1.51 | 167 | 2888 | 4.13 | 45 W, 1557 MHz |
| msaa0 | Forward+, off | 9.34 / 15.6 | 1.95 | 105 | 1232 | 4.17 | 45 W, 1625 MHz |
| scale75-fsr | Forward+, 2x, 0.75 FSR | 9.16 / 15.6 | 1.70 | 107 | 1232 | 4.15 | 44 W, 1601 MHz |
| noglow | Forward+, 2x | 8.56 / 15.0 | 1.80 | 115 | 1232 | 4.09 | 44 W, 1616 MHz |
| noprepass | Forward+, 2x, no depth prepass | 9.13 / 15.2 | 1.20 | 108 | 1232 | 4.39 | 44 W, 1610 MHz |

- Base run 3 times in that batch: 9.76-9.81 ms. On the T1200 the frame was GPU-bound (fps = 1000 / GPU ms).
- Same picture as on the 4050: Mobile about -44 %, every other switch -5 to -13 %.
