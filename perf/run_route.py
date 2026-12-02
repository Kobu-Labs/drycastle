#!/usr/bin/env python3
"""R1-R7 + L2: graphical client frame measurement on the real map (measurement plan group R).

Starts the client offline (`--role client --offline --perf-route`) in a 1920x1080 window, samples its RSS/CPU, measures the wall time to SHOOTER_READY
(process start -> map loaded -> in the world) and collects route-summary.json / route-frames.csv written by PerfRoute.cs. One variant per run:
  (see VARIANTS) base | msaa0 | msaa2 | msaa4 | msaa8 | noshadow | shadow100 | mobile | compat

Runs on the measuring machine over ssh (--host, default "gpu") through perf/remote_client.sh: the build is exported here (perf/export_client.sh),
pushed, run there under prime-run with the map, assets and private pack of the launcher's install there, and its output folder comes back to
out/perf/<UTC>/<tag>-<host>-<variant>-<n>/ here. A run on this machine needs --local.

Usage: run_route.py --variants base,msaa0,noshadow,mobile [--build origin/release-0.17v] [--views 48] [--dwell 1.5]
  --build: a git ref (exported here, default HEAD), an export folder, or "installed" (the launcher's game there). Several builds: comma list,
           every variant of each build in turn.
  --local [--gpu nvidia|intel] [--exe out/perf/client-build/drycastle-shooter.x86_64]: this machine (--gpu nvidia sets the PRIME offload
           variables, --gpu intel leaves the iGPU).
"""
import argparse, json, os, re, shutil, statistics, subprocess, sys, time
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import *

VARIANTS = {
    "base": [],
    "msaa0": ["--perf-msaa", "0"], "msaa2": ["--perf-msaa", "2"], "msaa4": ["--perf-msaa", "4"], "msaa8": ["--perf-msaa", "8"],
    "noshadow": ["--perf-noshadow"], "shadow100": ["--perf-shadow-dist", "100"], "shadow60": ["--perf-shadow-dist", "60"], "shadow40": ["--perf-shadow-dist", "40"],
    "mobile": ["--perf-msaa", "0"], "compat": ["--perf-msaa", "0"],
    # what a part of the picture costs: the frame without it (PerfRoute --perf-hide), and the pixels against the geometry (--perf-scale)
    "hide-trees": ["--perf-hide", "trees"], "hide-meadow": ["--perf-hide", "meadow"], "hide-clutter": ["--perf-hide", "clutter"], "hide-crops": ["--perf-hide", "crops"],
    "hide-objects": ["--perf-hide", "objects"], "hide-terrain": ["--perf-hide", "terrain"], "hide-veg": ["--perf-hide", "trees,meadow,clutter,crops"],
    "hide-all": ["--perf-hide", "trees,meadow,clutter,crops,objects,chunks,water,lamps,cables"],
    "hide-merged": ["--perf-hide", "merged"], "hide-water": ["--perf-hide", "water"], "hide-lamps": ["--perf-hide", "lamps"], "hide-cables": ["--perf-hide", "cables"], "hide-chunks": ["--perf-hide", "chunks"],
    "noglow": ["--perf-noglow"], "nofog": ["--perf-nofog"], "scale50": ["--perf-scale", "0.5"], "scale75": ["--perf-scale", "0.75"],
    # the clock is frozen at the start hour in every route run; --perf-hour H holds another (22 = night)
    "base-night": ["--perf-hour", "22"], "noshadow-night": ["--perf-noshadow", "--perf-hour", "22"],
    "flatsky": ["--perf-flatsky"], "sky32": ["--perf-sky", "32"], "sky64": ["--perf-sky", "64"],
    "shadowq-hard": ["--perf-shadowq", "hard"], "shadowq-verylow": ["--perf-shadowq", "verylow"], "shadowq-low": ["--perf-shadowq", "low"],
    "nomerge": ["--perf-nomerge"], "nolights": ["--perf-nolights"], "nolights-night": ["--perf-nolights", "--perf-hour", "22"], "lambert": ["--perf-lambert"],
    "noprepass": ["--perf-noprepass"],  # the flag only labels the run; the setting is an override.cfg written below (OVERRIDE_CFG)
    "mobile-msaa2": ["--perf-msaa", "2"], "mobile-night": ["--perf-msaa", "2", "--perf-hour", "22"],
    "scale75-fsr": ["--perf-scale", "0.75", "--perf-fsr"], "scale85-fsr": ["--perf-scale", "0.85", "--perf-fsr"],
    "pssm2": ["--perf-pssm", "2"], "pssm1": ["--perf-pssm", "1"], "shadow2048": ["--perf-shadow-size", "2048"], "glow-night": ["--perf-glow-night"],
    "trees160": ["--perf-tree-range", "160"], "trees120": ["--perf-tree-range", "120"], "lod4": ["--perf-lod-bias", "4"],
    "thread-separate": [],  # the setting is an override.cfg (OVERRIDE_CFG); route-summary.json flags.thread_model says it took
    "mobile-noglow": ["--perf-msaa", "0", "--perf-noglow"], "mobile-sky32": ["--perf-msaa", "0", "--perf-sky", "32"], "mobile-noshadow": ["--perf-msaa", "0", "--perf-noshadow"],
    "mobile-pssm2": ["--perf-msaa", "0", "--perf-pssm", "2"], "mobile-thread-separate": ["--perf-msaa", "0"],
}
RENDERER = {"mobile": ["--rendering-method", "mobile"], "compat": ["--rendering-method", "gl_compatibility"], "mobile-msaa2": ["--rendering-method", "mobile"], "mobile-night": ["--rendering-method", "mobile"],
            **{v: ["--rendering-method", "mobile"] for v in ["mobile-noglow", "mobile-sky32", "mobile-noshadow", "mobile-pssm2", "mobile-thread-separate"]}}
# project-setting overrides a variant needs at start: written as override.cfg beside the exported exe (or in the project folder without --exe), removed after the run
OVERRIDE_CFG = {"noprepass": "[rendering]\n\ndriver/depth_prepass/enable=false\n",
                "thread-separate": "[rendering]\n\ndriver/threads/thread_model=2\n", "mobile-thread-separate": "[rendering]\n\ndriver/threads/thread_model=2\n"}


def gpu_state_of(csv):
    """The card's state over the seconds it was drawing (busy over 50 %): a laptop caps its power when it is hot, and a capped run is not
    comparable with a free one. capped_pct: share of those seconds with a power cap or thermal slowdown reason."""
    rows = [l.strip().split(", ") for l in open(csv, errors="replace") if l.count(",") == 5] if Path(csv).exists() else []
    busy = [r for r in rows if r[2].strip().isdigit() and float(r[2]) > 50]
    if not busy:
        return {}
    reasons = sorted({r[4] for r in busy})
    capped = [r for r in busy if int(r[4], 16) & 0x6c]
    return {"power_w": statistics.fmean(float(r[0]) for r in busy), "clock_mhz": statistics.fmean(float(r[1]) for r in busy), "temp_c": max(float(r[3]) for r in busy),
            "pstates": sorted({r[5] for r in busy}), "clock_reasons": reasons, "capped": bool(capped), "capped_pct": 100 * len(capped) / len(busy), "busy_s": len(busy)}


REMOTE = Path(__file__).resolve().parent / "remote_client.sh"


def remote_build(spec, host):
    """(build name there, commit 8 chars): an export folder is pushed; a git ref is exported here first (perf/export_client.sh)."""
    if spec == "installed":
        return "installed", "installed"
    d = Path(spec)
    if not (d / "drycastle-shooter.x86_64").exists():
        d = Path(subprocess.run([str(REPO / "perf/export_client.sh"), spec], check=True, stdout=subprocess.PIPE, text=True).stdout.strip().splitlines()[-1])
    subprocess.run([str(REMOTE), "push", str(d)], check=True, env={**os.environ, "HOST": host})
    c = (d / "commit").read_text().strip()[:8]
    return c, c


def run_remote(a, v, build, commit, d):
    """One variant on the measuring machine: the game writes into a folder there that comes back into d; it is killed once the summary is written."""
    game = ["--resolution", a.res, "--windowed"] + (["--gpu-index", str(a.gpu_index)] if a.gpu_index >= 0 else []) + RENDERER.get(v, []) + ["--", "--role", "client", "--offline",
            "--perf-route", "--perf-out", "@OUT@", "--perf-views", str(a.views), "--perf-dwell", str(a.dwell), "--perf-tag", v] + VARIANTS.get(v, []) \
        + (["--perf-blasts", str(a.blasts)] if a.blasts > 0 else []) + (["--perf-anchors", a.anchors] if a.anchors else []) + ["--perf-settle", str(a.settle)] + a.extra.split()
    env = {**os.environ, "HOST": a.host, "OUT_DIR": str(d), "DONE_FILE": "route-summary.json", "LOG": str(d / "client"), "KILL_AFTER": "0"}
    if v in OVERRIDE_CFG:
        env["OVERRIDE_CFG"] = OVERRIDE_CFG[v]
    t0 = time.time()
    p = subprocess.run([str(REMOTE), "run", build, f"route-{v}", str(a.timeout)] + game, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    (d / "remote.txt").write_text(p.stdout)
    if (d / "client.full").exists():
        (d / "client.full").rename(d / "client.log")
    if (d / "client.gpu").exists():
        (d / "client.gpu").rename(d / "gpu-state.csv")
    if p.returncode != 0 or not (d / "route-summary.json").exists():
        print(f"{v}: the run on {a.host} failed (exit {p.returncode}):\n{p.stdout[-1500:]}", file=sys.stderr, flush=True)
    res = json.loads((d / "route-summary.json").read_text()) if (d / "route-summary.json").exists() else {}
    res.update({"variant": v + (f" {a.extra}" if a.extra else ""), "host": a.host, "build": commit, "wall_s": time.time() - t0, "gpu_state": gpu_state_of(d / "gpu-state.csv")})
    return res


def row(res):
    g, gs = res.get("render_gpu_ms", {}), res.get("gpu_state", {})
    return (f'| {res.get("build", "")} | {res["variant"]} | {res.get("renderer", "?")} {res.get("msaa", "")} | {g.get("mean", 0):.2f} | {g.get("p95", 0):.1f} | '
            f'{res.get("render_cpu_ms", {}).get("mean", 0):.2f} | {res.get("fps_mean", 0):.0f} | {res.get("draws", {}).get("p50", "")} | {res.get("prims", {}).get("p50", 0) / 1e6:.2f} | '
            f'{gs.get("power_w", 0):.0f} W {",".join(gs.get("pstates", []))} | {gs.get("capped_pct", 0):.0f} |')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--map", default=str(REPO / "out/village/map"))
    ap.add_argument("--variants", default="base")
    ap.add_argument("--views", type=int, default=48)
    ap.add_argument("--dwell", type=float, default=1.5)
    ap.add_argument("--gpu", default="nvidia")
    ap.add_argument("--tag", default="R1-route")
    ap.add_argument("--res", default="1920x1080")
    ap.add_argument("--timeout", type=int, default=900)
    ap.add_argument("--gpu-index", type=int, default=-1, help="Godot --gpu-index (pick the adapter: 0/1)")
    ap.add_argument("--repeat", type=int, default=1)
    ap.add_argument("--exe", default="", help="an exported client to run instead of the project (perf/vps_client_test.sh keeps one of the last commit in out/perf/client-build): the run then does not depend on the state of the working tree")
    ap.add_argument("--keep-profile", action="store_true", help="use the real saved settings (default: a fresh profile = new install)")
    ap.add_argument("--blasts", type=float, default=0, help="bench: rocket explosions per second around the camera (--perf-blasts)")
    ap.add_argument("--anchors", default="", help='viewpoints "x,y,z;x,y,z" (Godot axes) instead of the spawn points (--perf-anchors)')
    ap.add_argument("--settle", type=float, default=0.6, help="seconds at a view before it is measured (--perf-settle)")
    ap.add_argument("--host", default=os.environ.get("HOST", "gpu"), help="the measuring machine (ssh host)")
    ap.add_argument("--build", default="HEAD", help='remote: git ref(s) exported here, an export folder, or "installed"; comma list')
    ap.add_argument("--extra", default="", help='game arguments added to every variant (remote), e.g. "--perf-nomerge"')
    ap.add_argument("--local", action="store_true", help="run on this machine instead (an explicit opt-in: perf runs belong on the measuring machine)")
    a = ap.parse_args()
    if not a.local:
        results = []
        builds = [(spec,) + remote_build(spec, a.host) for spec in a.build.split(",")]
        for spec, build, commit in builds:
            for v in [x for _ in range(a.repeat) for x in a.variants.split(",")]:
                d = out_dir(f"{a.tag}-{a.host}-{commit}-{v}-{int(time.time()) % 100000}")
                res = run_remote(a, v, build, commit, d)
                write_json(d / "result.json", res)
                results.append(res)
                print(row(res) + f"  -> {d}", flush=True)
        print("\n| build | variant | renderer msaa | GPU ms mean | GPU ms p95 | CPU render ms | fps | draws p50 | prims p50 (M) | card | capped % |\n|---|---|---|---|---|---|---|---|---|---|---|")
        print("\n".join(row(r) for r in results))
        return
    for v in [x for _ in range(a.repeat) for x in a.variants.split(",")]:
        d = out_dir(f"{a.tag}-{a.gpu}{a.gpu_index if a.gpu_index >= 0 else ''}-{v}-{int(time.time()) % 100000}")
        env = window_env()
        if not a.keep_profile:  # a new install: no saved settings file, so game defaults (MSAA etc.) apply
            import tempfile
            env["XDG_DATA_HOME"] = tempfile.mkdtemp(prefix="drycastle-fresh-profile-")
        if a.gpu == "nvidia":
            env.update({"__NV_PRIME_RENDER_OFFLOAD": "1", "__GLX_VENDOR_LIBRARY_NAME": "nvidia", "__VK_LAYER_NV_optimus": "NVIDIA_only", "DRI_PRIME": "1"})
        args = ([a.exe] if a.exe else [GODOT, "--path", str(SHOOTER)]) + ["--resolution", a.res, "--windowed"] + (["--gpu-index", str(a.gpu_index)] if a.gpu_index >= 0 else []) + RENDERER.get(v, []) + ["--", "--role", "client", "--offline", "--map", a.map, "--perf-route", "--perf-out", str(d),
                "--perf-views", str(a.views), "--perf-dwell", str(a.dwell), "--perf-tag", v] + VARIANTS.get(v, []) + (["--perf-blasts", str(a.blasts)] if a.blasts > 0 else []) + (["--perf-anchors", a.anchors] if a.anchors else []) + ["--perf-settle", str(a.settle)]
        log = open(d / "client.log", "w")
        override = None
        if v in OVERRIDE_CFG:
            override = (Path(a.exe).resolve().parent if a.exe else Path(SHOOTER)) / "override.cfg"
            if override.exists():
                sys.exit(f"{override} exists: refusing to overwrite it")
            override.write_text(OVERRIDE_CFG[v])
        # the graphics card's own state through the run: a laptop caps its power when it is hot, and a capped run is not comparable with a free one
        smi = None
        if shutil.which("nvidia-smi") and a.gpu == "nvidia":
            smi = subprocess.Popen(["nvidia-smi", "--query-gpu=power.draw,clocks.gr,utilization.gpu,temperature.gpu,clocks_event_reasons.active,pstate", "--format=csv,noheader,nounits", "-l", "1"],
                                   stdout=open(d / "gpu-state.csv", "w"), stderr=subprocess.DEVNULL)
        t0 = time.time()
        p = subprocess.Popen(args, stdout=log, stderr=subprocess.STDOUT, text=True, env=env)
        smp = Sampler(p.pid); smp.start()
        t_ready = None  # an exported client does not print the marker: do not sit out the whole wait once the game is gone or the route is done
        while time.time() - t0 < 300 and p.poll() is None and not (d / "route-summary.json").exists():
            if "SHOOTER_READY" in (d / "client.log").read_text(errors="replace"):
                t_ready = time.time() - t0
                break
            time.sleep(0.5)
        # the game takes minutes to tear its scene down after Quit: once the summary is written there is nothing more to wait for
        end = time.time() + a.timeout
        while p.poll() is None and time.time() < end and not (d / "route-summary.json").exists():
            time.sleep(1)
        try:
            p.wait(timeout=5)
        except subprocess.TimeoutExpired:
            p.kill(); p.wait()
        smp.stop(); log.close()
        if override is not None:
            override.unlink(missing_ok=True)
        gpu_state = {}
        if smi:
            smi.terminate(); smi.wait()
            gpu_state = gpu_state_of(d / "gpu-state.csv")
        smp.write_csv(d / "proc.csv")
        res = {}
        sp = d / "route-summary.json"
        if sp.exists():
            res = json.loads(sp.read_text())
        res.update({"variant": v, "gpu_env": a.gpu, "wall_to_ready_s": t_ready, "rss_mb": stats([r["rss_kb"] / 1024 for r in smp.rows]), "hwm_mb": max((r["hwm_kb"] for r in smp.rows), default=0) / 1024,
                    "machine": machine(), "gpu_state": gpu_state})
        write_json(d / "result.json", res)
        fm = res.get("frame_ms", {})
        print(f'{v:10} adapter={res.get("adapter")} renderer={res.get("renderer")} msaa={res.get("msaa")} hour={res.get("hour")} prepass={res.get("prepass")} ready={t_ready and round(t_ready, 1)}s  fps={res.get("fps_mean", 0):.0f}  frame p50/p95/p99/max={fm.get("p50", 0):.1f}/{fm.get("p95", 0):.1f}/{fm.get("p99", 0):.1f}/{fm.get("max", 0):.1f} ms  '
              f'draws p50/p90={res.get("draws", {}).get("p50")}/{res.get("draws", {}).get("p90")}  per-view draws p50/p90={res.get("per_view_mean_draws", {}).get("p50", 0):.0f}/{res.get("per_view_mean_draws", {}).get("p90", 0):.0f}  gpu={res.get("render_gpu_ms", {}).get("mean", 0):.1f}ms at {gpu_state.get("power_w", 0):.0f}W {gpu_state.get("clock_mhz", 0):.0f}MHz{" CAPPED" if gpu_state.get("capped") else ""}  rss={res.get("hwm_mb", 0):.0f}MB vram={res.get("video_mem_mb", 0):.0f}MB -> {d}', flush=True)


if __name__ == "__main__":
    main()
