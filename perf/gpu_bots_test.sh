#!/usr/bin/env bash
# The client load test with everything on the measuring machine (ssh HOST, default "gpu"): the bot server runs there too, from the same
# pushed build, headless, on the efficiency cores (SERVER_CPUS, default 16-31), and the client (perf/remote_client.sh run, under prime-run)
# plays by script against it over loopback. No VPS, no live server touched, and client and server are always the same protocol.
# Ping is 0 here (about 60 ms on the VPS test): net numbers do not compare with perf/vps_client_test.sh runs, frame numbers do within this test.
#
#   perf/gpu_bots_test.sh <label>                       # HEAD of this checkout (exported and pushed when not there)
#   BUILD=<ref | export dir> perf/gpu_bots_test.sh <label>
#   BOTS=64 PLAY_SECONDS=330 RES=1920x1080 RENDERER=mobile EXTRA="--perf-animals-far" perf/gpu_bots_test.sh <label>
#
# Log: out/perf/client/<UTC stamp>-<label>.log (the "client: perf" lines; perf/client_summary.py reads it), .full, .gpu, .cpu, .server.
set -euo pipefail
label=${1:?usage: perf/gpu_bots_test.sh <label>}
BOTS=${BOTS:-64}; PLAY=${PLAY_SECONDS:-330}; RES=${RES:-1920x1080}; PORT=${PORT:-27015}
export HOST=${HOST:-gpu}
here=$(cd "$(dirname "$0")/.." && pwd)
r() { ssh -o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=15 -o ServerAliveCountMax=4 "$HOST" "$@"; }
build=${BUILD:-HEAD}
[ -d "$build" ] || build=$("$here/perf/export_client.sh" "$build" | tail -1)
"$here/perf/remote_client.sh" push "$build"
c=$(cut -c1-8 "$build/commit"); b="\$HOME/drycastle-perf/builds/$c"
out=$here/out/perf/client; mkdir -p "$out"
log=$out/$(date -u +%Y%m%dT%H%M%SZ)-$label.log

stop_server() { r "pkill -KILL -x drycastle-serve" 2> /dev/null || true; }
trap stop_server EXIT
stop_server
# the server under its own process name (the client run kills and checks "drycastle-shoot"): a link to the same binary and pack
r "cd $b && ln -sf drycastle-shooter.x86_64 drycastle-server.x86_64 && ln -sf drycastle-shooter.pck drycastle-server.pck && mkdir -p \$HOME/drycastle-perf/navcache &&
  (setsid taskset -c ${SERVER_CPUS:-16-31} ./drycastle-server.x86_64 --headless -- --role server --port $PORT --nav-cache \$HOME/drycastle-perf/navcache --allow-sandbox --unlock-all --bots $BOTS > \$HOME/drycastle-perf/server.log 2>&1 < /dev/null &)"
echo "server starting on $HOST with $BOTS bots (build $c)"
for i in $(seq 1 120); do
  r "grep -q 'bot navigation from' \$HOME/drycastle-perf/server.log" && break
  r "pgrep -x drycastle-serve > /dev/null" || { echo "the server died:" >&2; r "tail -5 \$HOME/drycastle-perf/server.log" >&2; exit 1; }
  [ "$i" -lt 120 ] || { echo "the server did not come up in 10 minutes" >&2; exit 1; }
  sleep 5
done
sleep 10

engine=(--resolution "$RES" --windowed); [ -z "${RENDERER:-}" ] || engine+=(--rendering-method "$RENDERER")
echo "client in for $PLAY s ($RES, $HOST, prime-run)"
LOG=$log KILL_AFTER=${KILL_AFTER:-60} "$here/perf/remote_client.sh" run "$c" "$label" "$PLAY" "${engine[@]}" -- --role client \
  --connect "127.0.0.1:$PORT" --name perf-client --perf-play --perf-seconds "$PLAY" --perf-res "$RES" ${EXTRA:-} > "$log.remote" 2>&1 || true  # it may crash on exit, after the play
r "grep -aE 'server: (stats|prof)' \$HOME/drycastle-perf/server.log" > "$log.server" || true
stop_server
{
  echo "# client load test, server on the same machine: $label; $(date -u +%FT%TZ); commit $c; bots $BOTS; $RES; $HOST, prime-run; renderer ${RENDERER:-default}; extra ${EXTRA:-}"
  grep -a '^# gpu:' "$log.remote" || true
  grep -a '^# cpu:' "$log.remote" || true
  echo "# adapter: $(grep -a -m1 -oE 'Vulkan [0-9.]+ - .*|OpenGL API .*' "$log.full" || echo '?'); $(tail -1 "$log.full")"
  grep -aE '^client: perf |^map merge:|^map load memory:' "$log.full" || true
} > "$log"
[ "$(grep -c '^client: perf fps=' "$log")" -ge $((PLAY / 10 - 2)) ] || echo "the client did not reach the end of its play: see $log.full" >&2
echo "kills the client saw: $(grep -ac 'kill feed' "$log.full" || true)"
echo "log: $log"
python3 "$here/perf/client_summary.py" "$log"
