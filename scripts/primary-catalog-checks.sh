#!/usr/bin/env bash
#
# The primaries as catalog resources (docs/LOADOUT_V2.md LR2, #119): a headless boot of a
# listen server with no bots, through tools/EngineChecks/PrimaryCatalogChecks.cs on a copy of
# the tree with that file added as an autoload. Fails on a fact that does not hold, and on any
# error the boot logs (a receiver or a part that did not load, a receiver that is not its
# reference build).
#
#   ./scripts/primary-catalog-checks.sh            # prints [checks] lines; exit = facts that failed
#   KEEP=1 ./scripts/primary-catalog-checks.sh     # keep the copy and its log
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK.
set -uo pipefail

GODOT="${GODOT:-godot}"
PORT="${PORT:-7797}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-primary-catalog-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/PrimaryCatalogChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nPrimaryCatalogChecks="*res://EngineChecks/PrimaryCatalogChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

PRIMARY_CATALOG_CHECK=run timeout 300 "$GODOT" --headless --path "$COPY" --fixed-fps 60 \
	-- --listen "$PORT" --no-bots > "$COPY/primary-catalog.log" 2>&1
status=$?
grep '^\[checks\]' "$COPY/primary-catalog.log"

# The boot itself: anything the catalog or a resource load pushed as an error. Godot's own
# shutdown noise (leaked instances, unreferenced static strings) is not the boot's.
errors="$(grep -E '^(ERROR|SCRIPT ERROR|USER ERROR)' "$COPY/primary-catalog.log" \
	| grep -vE 'leaked|Unreferenced static string|Pages in use exist at exit|resources still in use at exit' || true)"
if [ -n "$errors" ]; then
	echo "[checks] FAIL the boot logged errors:"
	echo "$errors"
	[ "$status" -eq 0 ] && status=1
else
	echo "[checks] ok   the boot logged no errors"
fi

[ "$status" -ne 0 ] && echo "exit $status (log: $COPY/primary-catalog.log${KEEP:+, kept})"
exit "$status"
