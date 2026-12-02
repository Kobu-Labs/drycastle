#!/usr/bin/env bash
# Exports the Linux client of a commit for the perf tests (a build: no window, nothing is run) to out/perf/builds/<commit, 8 chars>/, with
# the commit in a "commit" file beside it. perf/remote_client.sh push sends such a folder to the measuring machine.
#
#   perf/export_client.sh            # HEAD of this checkout (its godot/ must be committed)
#   perf/export_client.sh <ref>      # any commit: exported from a temporary detached worktree, removed afterwards
#
# Prints the export folder on its last line. An existing export of the commit is kept (FORCE=1 exports again).
# The import cache of this checkout (godot/shooter/.godot) seeds the temporary worktree, so it does not import everything from nothing.
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
ref=${1:-HEAD}
commit=$(git -C "$here" rev-parse --verify "$ref^{commit}")
dest=$here/out/perf/builds/${commit:0:8}
if [ -z "${FORCE:-}" ] && [ -x "$dest/drycastle-shooter.x86_64" ] && [ "$(cat "$dest/commit" 2>/dev/null)" = "$commit" ]; then echo "$dest"; exit 0; fi
src=$here; tmp=
if [ "$commit" != "$(git -C "$here" rev-parse HEAD)" ] || ! git -C "$here" diff --quiet HEAD -- godot; then
  tmp=$(mktemp -d); src=$tmp/src
  trap 'git -C "$here" worktree remove --force "$src" 2>/dev/null || true; rm -rf "$tmp"' EXIT
  git -C "$here" worktree add -q --detach "$src" "$commit"
  [ -d "$here/godot/shooter/.godot" ] && cp -r "$here/godot/shooter/.godot" "$src/godot/shooter/"
fi
mkdir -p "$dest"; rm -f "$dest/commit"
log=$dest/export.log
echo "exporting $(git -C "$here" rev-parse --short "$commit") from $src" >&2
{ dotnet build "$src/godot/shooter/shooter.csproj" -v q && godot --headless --path "$src/godot/shooter" --import \
  && godot --headless --path "$src/godot/shooter" --export-release "Linux Client" "$dest/drycastle-shooter.x86_64"; } > "$log" 2>&1 || { tail -20 "$log" >&2; exit 1; }
[ -n "$tmp" ] || git -C "$here" checkout -q -- godot/shooter/ui 2>/dev/null || true  # the export rewrites generated UI files
[ -x "$dest/drycastle-shooter.x86_64" ] || { tail -20 "$log" >&2; exit 1; }
echo "$commit" > "$dest/commit"
echo "$dest"
