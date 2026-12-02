#!/usr/bin/env bash
# Runs an exported client on the measuring machine over ssh (HOST, default "gpu"), never on this one. The game runs there on its X display
# (:0) under prime-run (the NVIDIA card), with a new profile, and its output and the card's state per second come back here.
#
#   perf/remote_client.sh check                           # the machine: card, display, prime-run, the launcher's install, builds there
#   perf/remote_client.sh push [build dir]                # default out/perf/client-build -> ~/drycastle-perf/builds/<commit, 8 chars>
#                                                         # (perf/export_client.sh [ref] makes one; a commit already there is not sent again, FORCE=1 sends it)
#   perf/remote_client.sh run <build> <label> <seconds> [engine args] -- [game args]
#                                                         # <build>: 8 chars of a pushed commit, or "installed" (the launcher's game there)
#   perf/remote_client.sh version <build>                 # starts the binary with --version: no window
#
# A pushed build takes its map, assets and private pack from the launcher's install on that machine (~/.local/share/Drycastle/game), so the
# install there must be the map build the test needs. Asset files this checkout has and the install lacks (or has in another size) are copied
# into the build's own assets folder (ASSETS, default assets/ here); the install is never changed.
# A run starts cool: it waits (COOL_WAIT, default 300 s) until the card is at most COOL_GPU_C (62) and the processor at most COOL_CPU_C (78),
# a few degrees above the idle state of that machine (55 / 70), and refuses on battery. The last line of the log has the start temperatures; "# cpu:" the processor's through the run. Logs: out/perf/client/<UTC stamp>-<label>.log.full and .gpu, beside this checkout.
# The game is killed 90 s after <seconds>: a client that hangs on quit (issue 508) does not hold the run.
# The window opens with WORKSPACE (default 6). Needs there: Xorg running, prime-run, tar, zstd, base64, nvidia-smi. Nothing is installed by this script.
#
# run, optional environment:
#   OUT_DIR=<local dir>   the game's output folder: "@OUT@" in the arguments is a new folder there, brought back into OUT_DIR after the run
#   DONE_FILE=<name>      the game is killed 5 s after <name> appears in @OUT@ (the route's route-summary.json)
#   OVERRIDE_CFG=<text>   written as override.cfg beside the binary there for the run (refused when one is there), removed after
#   KILL_AFTER=<s>        seconds past <seconds> before the hard kill (default 90)
#   LOG=<local path>      the log's base name (default out/perf/client/<UTC stamp>-<label>.log)
set -euo pipefail
HOST=${HOST:-gpu}
ROOT='drycastle-perf'               # under the home folder there
INSTALL='.local/share/Drycastle/game'
here=$(cd "$(dirname "$0")/.." && pwd)
r() { ssh -o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=15 -o ServerAliveCountMax=4 "$HOST" "$@"; }
builddir() { [ "$1" = installed ] && echo "\$HOME/$INSTALL" || echo "\$HOME/$ROOT/builds/$1"; }
# The build's assets: the install's files by link, and from here every file the install lacks or has in another size (a build newer than the install).
sync_assets() {
  local c=$1 src=${ASSETS:-$here/assets} files
  files=$([ -d "$src" ] && LC_ALL=C comm -23 <(cd "$src" && find -L . -type f -printf '%s\t%P\n' | LC_ALL=C sort) <(r "cd \$HOME/$INSTALL/assets && find -L . -type f -printf '%s\t%P\n'" | LC_ALL=C sort) | cut -f2-)
  if [ -z "$files" ]; then r "cd \$HOME/$ROOT/builds/$c && rm -rf assets && ln -sfn \$HOME/$INSTALL/assets assets"; return; fi
  r "cd \$HOME/$ROOT/builds/$c && rm -rf assets && cp -rs \$HOME/$INSTALL/assets assets"
  tar -C "$src" -chf - -T - <<< "$files" | zstd -q -T0 | r "zstd -dq | tar -C \$HOME/$ROOT/builds/$c/assets --unlink-first -xf -"
  echo "assets: $(wc -l <<< "$files") files copied from here (not in the install there): $(sed 's|/[^/]*$||' <<< "$files" | sort -u | tr '\n' ' ')"
}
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
  if [ -z "${FORCE:-}" ] && r "test -x \$HOME/$ROOT/builds/$c/drycastle-shooter.x86_64 && test \"\$(cat \$HOME/$ROOT/builds/$c/commit)\" = $(cat "$dir/commit")"; then
    sync_assets "$c"; echo "pushed: $c (already there)"; exit 0
  fi
  r "mkdir -p \$HOME/$ROOT/builds/$c"
  tar -C "$dir" -cf - drycastle-shooter.x86_64 drycastle-shooter.pck data_shooter_linuxbsd_x86_64 commit | zstd -q -T0 | r "zstd -dq | tar -C \$HOME/$ROOT/builds/$c -xf -"
  r "cd \$HOME/$ROOT/builds/$c && for d in map assets-private; do ln -sfn \$HOME/$INSTALL/\$d \$d; done && test -e map/manifest.json" || { echo "pushed, but the install there has no map" >&2; exit 1; }
  sync_assets "$c"
  echo "pushed: $c"
  ;;
version)
  r "cd $(builddir "${1:?build}") && ./drycastle-shooter.x86_64 --version"
  ;;
run)
  build=${1:?build}; label=${2:?label}; secs=${3:?seconds}; shift 3
  out=$here/out/perf/client; mkdir -p "$out"
  log=${LOG:-$out/$(date -u +%Y%m%dT%H%M%SZ)-$label.log}; mkdir -p "$(dirname "$log")"
  args=$(printf ' %q' "$@"); args=${args//@OUT@/\$run/out}
  cfg=$(printf %s "${OVERRIDE_CFG:-}" | base64 -w0)
  done_file=${DONE_FILE:-}
  r "pgrep -x drycastle-shoot > /dev/null" && { echo "a game is already running on $HOST" >&2; exit 1; }
  back=$(mktemp -d); trap 'rm -rf "$back"' EXIT
  r "set -u
    cd $(builddir "$build") || exit 1
    if [ -n '$cfg' ]; then [ ! -e override.cfg ] || { echo 'override.cfg is already there: refusing to overwrite it' >&2; exit 1; }; echo '$cfg' | base64 -d > override.cfg; fi
    run=\$(mktemp -d); profile=\$run/profile; mkdir \$profile \$run/out
    [ \"\$(cat /sys/class/power_supply/A*/online 2>/dev/null | head -1)\" != 0 ] || { echo 'on battery: not measuring' >&2; exit 1; }
    cpu_c() { local z; for z in /sys/class/thermal/thermal_zone*; do [ \"\$(cat \$z/type)\" = x86_pkg_temp ] && echo \$((\$(cat \$z/temp) / 1000)); done | head -1; }
    t0=\$(date +%s)
    while :; do
      g=\$(nvidia-smi --query-gpu=temperature.gpu --format=csv,noheader,nounits | cut -d. -f1); p=\$(cpu_c); waited=\$((\$(date +%s) - t0))
      { [ \$g -le ${COOL_GPU_C:-62} ] && [ \${p:-0} -le ${COOL_CPU_C:-78} ]; } || [ \$waited -ge ${COOL_WAIT:-300} ] && break
      sleep 5
    done
    while sleep 1; do cpu_c; done > \$run/cpu 2> /dev/null & cpus=\$!
    nvidia-smi --query-gpu=power.draw,clocks.gr,utilization.gpu,temperature.gpu,clocks_event_reasons.active,pstate --format=csv,noheader,nounits -l 1 > \$run/gpu 2> /dev/null & smi=\$!
    export DISPLAY=:0 XAUTHORITY=\$(ls /tmp/serverauth.* 2>/dev/null | head -1) XDG_DATA_HOME=\$profile WORKSPACE=${WORKSPACE:-6}
    timeout -s KILL $((secs + ${KILL_AFTER:-90})) prime-run ./drycastle-shooter.x86_64$args > \$run/full 2>&1 & game=\$!
    while kill -0 \$game 2> /dev/null; do
      if [ -n '$done_file' ] && [ -e \$run/out/'$done_file' ]; then sleep 5; pkill -KILL -x drycastle-shoot; fi
      sleep 1
    done
    wait \$game; ec=\$?
    [ -z '$cfg' ] || rm -f override.cfg
    echo \"# exit \$ec; mains \$(cat /sys/class/power_supply/A*/online 2>/dev/null | head -1); commit \$(cut -c1-8 commit 2>/dev/null || echo installed); start gpu \${g}C cpu \${p}C after \${waited}s\" >> \$run/full
    kill \$smi \$cpus 2> /dev/null
    rm -rf \$profile; tar -C \$run -cf - full gpu cpu out | zstd -q; rm -rf \$run" | zstd -dq | tar -C "$back" -xf -
  mv "$back/full" "$log.full"; mv "$back/gpu" "$log.gpu"; mv "$back/cpu" "$log.cpu"
  if [ -n "${OUT_DIR:-}" ]; then mkdir -p "$OUT_DIR"; cp -r "$back/out/." "$OUT_DIR/"; fi
  awk -F', ' '$3 > 50 { n++; w += $1; c += $2; if ($4 > t) t = $4; if (strtonum($5) % 128 >= 4) cap++ }
    END { if (n) printf "# gpu: power_w=%.1f clock_mhz=%.0f temp_max_c=%d capped_pct=%.0f busy_s=%d\n", w / n, c / n, t, 100 * cap / n, n; else print "# gpu: never busy" }' "$log.gpu"
  awk '{ n++; s += $1; if ($1 > m) m = $1 } END { if (n) printf "# cpu: temp_mean_c=%.0f temp_max_c=%d\n", s / n, m }' "$log.cpu"
  echo "adapter: $(grep -a -m1 -oE 'Vulkan [0-9.]+ - .*|OpenGL API .*' "$log.full" || echo '?')"
  tail -1 "$log.full"; echo "log: $log.full"
  ;;
*) echo "unknown command: $cmd" >&2; exit 1 ;;
esac
