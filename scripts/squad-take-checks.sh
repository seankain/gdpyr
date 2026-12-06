#!/usr/bin/env bash
#
# A person's Take and Assault engine check (docs/SQUADS.md §6.2-§6.7, SQ6).
#
# A listen host on Test.tscn at --fixed-fps 60 with no bots takes the strategist seat. Six
# riflemen 80 m apart are selected with F and given Take on the far node with Y and a right-click:
# they go into squad 1, gather at the staging point, strike at 80 % within 12 m or at 30 s, go in
# and hold the node, and the AI debugger lists the squad's Stage and then Strike. Then N,
# Shift+right-click and a right-click give squad 1 an Assault with its staging point placed.
# Headless, on a copy of the tree with tools/EngineChecks/SquadTakeChecks.cs added as an autoload:
# the game itself never compiles or loads it.
#
#   ./scripts/squad-take-checks.sh
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK. One line per fact, PASS
# or FAIL; exits non-zero when any fails. KEEP=1 keeps the copy and its log.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7798}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-squad-take-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/SquadTakeChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nSquadTakeChecks="*res://EngineChecks/SquadTakeChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

RUN=("$GODOT" --headless)

SQUAD_CHECK=listen timeout 900 "${RUN[@]}" --path "$COPY" --fixed-fps 60 \
	-- --listen "$GAME_PORT" --no-bots > "$COPY/squad.log" 2>&1
status=$?

grep '^\[checks\]' "$COPY/squad.log"
if [ "$status" -ne 0 ]; then
	echo "squad take: exit $status (log: $COPY/squad.log${KEEP:+, kept})"
fi
exit "$status"
