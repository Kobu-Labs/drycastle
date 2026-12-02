#!/usr/bin/env bash
# Runs an exported client on the measuring machine over ssh (HOST, default "gpu"), never on this one. The game runs there on its X display
# (:0) under prime-run (the NVIDIA card), with a new profile, and its output and the card's state per second come back here.
#
#   perf/remote_client.sh check                           # the machine: card, display, prime-run, the launcher's install, builds there
#   perf/remote_client.sh push [build dir]                # default out/perf/client-build -> ~/drycastle-perf/builds/<commit, 8 chars>
#   perf/remote_client.sh run <build> <label> <seconds> [engine args] -- [game args]
#                                                         # <build>: 8 chars of a pushed commit, or "installed" (the launcher's game there)
#   perf/remote_client.sh version <build>                 # starts the binary with --version: no window
#
# A pushed build takes its map, assets and private pack from the launcher's install on that machine (~/.local/share/Drycastle/game), so the
# install there must be the map build the test needs. Logs: out/perf/client/<UTC stamp>-<label>.log.full and .gpu, beside this checkout.
# The game is killed 90 s after <seconds>: a client that hangs on quit (issue 508) does not hold the run.
# The window opens with WORKSPACE (default 6). Needs there: Xorg running, prime-run, tar, zstd, nvidia-smi. Nothing is installed by this script.
set -euo pipefail
HOST=${HOST:-gpu}
ROOT='drycastle-perf'               # under the home folder there
INSTALL='.local/share/Drycastle/game'
here=$(cd "$(dirname "$0")/.." && pwd)
r() { ssh -o BatchMode=yes -o ConnectTimeout=10 "$HOST" "$@"; }
builddir() { [ "$1" = installed ] && echo "\$HOME/$INSTALL" || echo "\$HOME/$ROOT/builds/$1"; }
cmd=${1:?usage: perf/remote_client.sh check | push [dir] | run <build> <label> <seconds> [args] | version <build>}; shift

case $cmd in
check)
  r "set -e
    echo \"card: \$(nvidia-smi --query-gpu=name,memory.total,pstate,power.draw,temperature.gpu --format=csv,noheader)\"
    echo \"mains: \$(cat /sys/class/power_supply/A*/online 2>/dev/null | head -1)\"
    auth=\$(ls /tmp/serverauth.* 2>/dev/null | head -1); echo \"display: \$(XAUTHORITY=\$auth DISPLAY=:0 xrandr 2>&1 | grep -m1 '\\*' || echo none)\"
    command -v prime-run tar zstd timeout > /dev/null && echo 'tools: ok' || echo 'tools: one of prime-run tar zstd timeout is missing'
    echo \"install: \$(cat \$HOME/.local/share/Drycastle/installed.json 2>/dev/null || echo none)\"
    echo \"builds: \$(ls \$HOME/$ROOT/builds 2>/dev/null | tr '\n' ' ')\"
    pgrep -x drycastle-shoot > /dev/null && echo 'a game is running there now' || true"
  ;;
push)
  dir=${1:-$here/out/perf/client-build}
  [ -x "$dir/drycastle-shooter.x86_64" ] && [ -s "$dir/commit" ] || { echo "no export with a commit file in $dir (perf/vps_client_test.sh with EXPORT_ONLY=1 makes one)" >&2; exit 1; }
  c=$(cut -c1-8 "$dir/commit")
  r "mkdir -p \$HOME/$ROOT/builds/$c"
  tar -C "$dir" -cf - drycastle-shooter.x86_64 drycastle-shooter.pck data_shooter_linuxbsd_x86_64 commit | zstd -q -T0 | r "zstd -dq | tar -C \$HOME/$ROOT/builds/$c -xf -"
  r "cd \$HOME/$ROOT/builds/$c && for d in map assets assets-private; do ln -sfn \$HOME/$INSTALL/\$d \$d; done && test -e map/manifest.json" || { echo "pushed, but the install there has no map" >&2; exit 1; }
  echo "pushed: $c"
  ;;
version)
  r "cd $(builddir "${1:?build}") && ./drycastle-shooter.x86_64 --version"
  ;;
run)
  build=${1:?build}; label=${2:?label}; secs=${3:?seconds}; shift 3
  out=$here/out/perf/client; mkdir -p "$out"
  log=$out/$(date -u +%Y%m%dT%H%M%SZ)-$label.log
  args=$(printf ' %q' "$@")
  r "pgrep -x drycastle-shoot > /dev/null" && { echo "a game is already running on $HOST" >&2; exit 1; }
  r "set -u
    cd $(builddir "$build") || exit 1
    run=\$(mktemp -d); profile=\$run/profile; mkdir \$profile
    nvidia-smi --query-gpu=power.draw,clocks.gr,utilization.gpu,temperature.gpu,clocks_event_reasons.active,pstate --format=csv,noheader,nounits -l 1 > \$run/gpu 2> /dev/null & smi=\$!
    export DISPLAY=:0 XAUTHORITY=\$(ls /tmp/serverauth.* 2>/dev/null | head -1) XDG_DATA_HOME=\$profile WORKSPACE=${WORKSPACE:-6}
    timeout -s KILL $((secs + 90)) prime-run ./drycastle-shooter.x86_64$args > \$run/full 2>&1
    echo \"# exit \$?; mains \$(cat /sys/class/power_supply/A*/online 2>/dev/null | head -1); commit \$(cut -c1-8 commit 2>/dev/null || echo installed)\" >> \$run/full
    kill \$smi 2> /dev/null
    rm -rf \$profile; tar -C \$run -cf - full gpu | zstd -q; rm -rf \$run" | zstd -dq | tar -C "$out" -xf - --transform "s|^full$|$(basename "$log").full|;s|^gpu$|$(basename "$log").gpu|"
  awk -F', ' '$3 > 50 { n++; w += $1; c += $2; if ($4 > t) t = $4; if (strtonum($5) % 128 >= 4) cap++ }
    END { if (n) printf "# gpu: power_w=%.1f clock_mhz=%.0f temp_max_c=%d capped_pct=%.0f busy_s=%d\n", w / n, c / n, t, 100 * cap / n, n; else print "# gpu: never busy" }' "$log.gpu"
  echo "adapter: $(grep -a -m1 -oE 'Vulkan [0-9.]+ - .*|OpenGL API .*' "$log.full" || echo '?')"
  tail -1 "$log.full"; echo "log: $log.full"
  ;;
*) echo "unknown command: $cmd" >&2; exit 1 ;;
esac
