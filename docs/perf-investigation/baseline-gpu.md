# Client performance baseline: the measuring machine (`gpu`), December 2026

From 2026-12-02 every client performance number comes from one machine, ssh host `gpu`. Nothing is measured on the dev laptop.
Older numbers (T1200 laptop, VPS fights: `client-64-bots.md`) do not compare with these.

## The machine

- Laptop, Intel i9-14900HX (8 fast cores = threads 0-15, 16 efficiency cores = threads 16-31), 62 GB, NVIDIA RTX 4050 Laptop (6 GB), Arch, Xorg on `:0`.
- Hybrid graphics: the game starts under `prime-run`. Always on mains (a run on battery is refused).
- Idle: card 55 C, processor 70 C. Under the game the card sits at 88-89 C and is power-capped 60-95 % of the time: that is the machine's normal state.
- It has a launcher install (`~/.local/share/Drycastle/game`: map, assets, private pack). Builds are pushed to `~/drycastle-perf/builds/<commit>` and use
  that install's map and assets; asset files a newer build needs are copied into the build's own folder. The install is never changed.
- No godot or dotnet there: builds are exported on the dev machine (`perf/export_client.sh`).

## The two tests

| Test | Command | Time | What it is |
|---|---|---|---|
| Route | `perf/run_route.py --host gpu --build <ref> --variants base,mobile-msaa2 --repeat 3` | 3-7 min a run | Offline, 48 fixed views, no players. The same picture every time. |
| Fight | `perf/gpu_bots_test.sh <label>` (`BUILD=<ref or export dir>`, `RENDERER=mobile`, `EXTRA=`, `OVERRIDE_CFG=`) | 9 min | Scripted player against 64 bots for 330 s. The bot server runs on the same machine, from the same build, on the efficiency cores. No VPS. |

- Summary of fight logs: `perf/client_summary.py out/perf/client/<a>.log <b>.log` (one column per log).
- Every run waits until the card is at most 62 C and the processor at most 78 C, or 5 minutes, before it starts; the start temperatures are on the log's last line.
- A run whose ssh session dies ends (keepalive) instead of hanging.

## What compares, and how far

| Number | Test | Run to run | Use |
|---|---|---|---|
| GPU ms per frame | route | within 2 % (3 runs) | yes |
| Draws, primitives per view | route | identical | yes |
| Render CPU ms, fps | route | follow processor heat: compare only runs with the same start temperatures | with care |
| Allocation, collections, scopes per frame, cost per event | fight | within about 10 % (2 runs) | yes |
| fps, frame p50 / p99 | fight | about 5 % between two runs of one build | differences over 10 % |
| Draws, primitives, GPU ms | fight | depend on where the fight happens (2422 and 3577 draws for one build) | no: use the route |

## Baseline, 2026-12-02

Builds: RC = `release-0.17v` at `ce8d85ab`; "perf" = `perf-client-0.17v` at `70af1d69` (the port of the November tickets, the triangle cuts, the
renderer setting); "fixes" = the same branch after the 2026-12-02 fixes (`e7733bcb` in run 1, `f2a49200` in run 2, `0586f27c` in run 3); "final" = its state at the end of the day, with the last allocation fixes.

### Route, 3 runs each (GPU ms per frame, each run)

| Build | Forward+ MSAA 2x | Mobile MSAA 2x | Primitives p50 |
|---|---|---|---|
| RC `ce8d85ab` | 4.74, 4.91, 4.89 | 2.87, 2.90, 2.87 | 3.30 M |
| perf `70af1d69` | 3.21, 3.21, 3.22 | 1.96, 1.97, 1.98 | 1.82 M |
| fixes `f2a49200` (1 run) | 3.29 | 2.02 | 1.82 M |

Draws per view are the same in perf and fixes; the fixes run started 3 C warmer (the cool-start limits were loosened between the two).

### Fight, 64 bots (median of the 10 s windows)

| | RC | perf, run 1 | perf, run 2 | fixes, run 1 | fixes, run 2 | fixes, run 3 | final |
|---|---|---|---|---|---|---|---|
| fps | 67.0 | 93.9 | 97.8 | 105 | 109 | 103 | 112 |
| Frame p50, ms | 13.75 | 9.25 | 8.50 | 8.50 | 7.50 | 6.75 | 6.75 |
| Frame p99, ms | 28.6 | 24.0 | 20.3 | 19.5 | 22.0 | 28.0 | 22.3 |
| Allocation, MB/s | 8.93 | 7.05 | 7.43 | 2.95 | 2.67 | 2.48 | 1.56 |
| Collections per 10 s | 5 | 4 | 4 | 2 | 2 | 1 | 1 |
| GC pause per 10 s, ms | 91.7 | 74.9 | 65.0 | 46.3 | 54.3 | 40.5 | 47.7 |
| Scripts, all scopes of the RC's set, ms per frame | 2.20 | 1.70 | 1.62 | 1.15 | 1.25 | 1.3 | 1.15 |
| Creatures (animals, flocks, citizens, gang), ms per frame | 0.41 | 0.40 | 0.38 | 0.15 | 0.15 | - | 0.15 |
| Event handling, ms per frame | 0.60 | 0.18 | 0.15 | 0.13 | 0.13 | - | 0.14 |
| Process memory, MB | 5475 | 5593 | 5437 | 5344 | 5477 | - | 5404 |

"Scripts" leaves out the scopes that exist only in the fixes build (world_stream, anim, hud_other, minimap_draw), which time work the other builds also do but do not report.

### Where a frame goes (fixes build, run 2; 9.2 ms mean)

| Part | ms per frame |
|---|---|
| Draw (the engine's render call: 2.8 render CPU, the rest waiting for the card) | 5.41 |
| Process pass (all scripts and engine nodes) | 2.26 |
| of which timed scopes | 1.81 |
| Before draw (transform and skeleton updates, minimap draw) | 0.90 |
| Physics, signals, after draw | 0.40 |

The frame is bound by drawing, also on this machine. Scripts are a fifth of it.

### What is left of the allocation (final build, kB per second)

net_events 163, players 104, hud 80, the rest under 50 each; the tree and grass streamer went from 1036 to 4. One collection per 10 s is left, and it
pauses for about 45 ms: fewer hitches than the RC's five, not shorter ones.

### Render settings, route, Forward+ unless said (`eb49c41d`, 1 run each, same session)

| Variant | GPU ms | Against base | Draws p50 | Note |
|---|---|---|---|---|
| base | 3.27 | | 1676 | |
| no glow (`noglow`) | 2.85 | -13 % | 1676 | daytime bloom on muzzle flashes and tracers goes |
| sky reflection map 32, incremental (`sky32`) | 2.94 | -10 % | 1676 | |
| 2 shadow cascades (`pssm2`) | 3.24 | -1 % | 1495 | fewer draws, the card does not care here |
| render thread separate (`thread-separate`) | 3.31 | +1 % | 1676 | nothing on the route; in the fight 118 fps against 109 (one run), frame p99 no better |
| no depth prepass (`noprepass`) | 3.37 | +3 % | 1781 | worse on this card (it helped on the T1200 in November) |
| Mobile, MSAA 2x | 2.02 | -38 % | 1693 | |
| Mobile, MSAA off, render thread separate | 1.89 | -42 % | 1598 | |

## Traps

- Every build aborts on exit after the scripted play (exit 134 or a kill): the run is good when the log has its 29 windows.
- `release-0.17v` moves during a day: name the commit, not the branch.
- The RC's protocol (93) is not the live server's (90): a build can only fight a server of its own commit, which is what the fight test does.
- The machine is on wifi: an ssh session dropped twice in one day. The run then ends with no data and may leave a game running there (`pgrep -x drycastle-shoot` there, kill it, run again).
- Ping is 0 in the fight test: net numbers do not compare with the VPS runs.
