#!/usr/bin/env bash
#
# The pause menu's "Quit to main menu" (docs/LAN.md §4.3), through
# tools/EngineChecks/MenuReturnChecks.cs on a copy of the tree with that file added as an
# autoload. Three processes:
#
#   practice  a launch with no flags, in a window: Practice offline, Escape, Quit to main menu;
#             the round's autoloads are new nodes in the old ones' places and nothing of the round
#             is left; a second Practice offline plays the same round; the strategist's chair
#             leaves the same way
#   host      a listen host, headless, and
#   client    a client of it, headless: the host leaves for the menu and the client hears it at
#             once; the host hosts again from its menu on the same port; the client joins that
#             round from its menu's address box, then leaves, and the host hears it at once
#
#   ./scripts/menu-return-checks.sh                   # prints [checks] lines; exit = phases that failed
#   KEEP=1 ./scripts/menu-return-checks.sh            # keep the copy and its logs
#   PHASES="practice" ./scripts/menu-return-checks.sh # one phase ("hostclient" is the pair)
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT), the .NET SDK, and a display or xvfb-run
# for the practice phase, whose buttons are clicked in a 1280 × 720 window.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7797}"
PHASES="${PHASES:-practice hostclient}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-menu-return-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/MenuReturnChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nMenuReturnChecks="*res://EngineChecks/MenuReturnChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

# A headless window is 64 × 64 and never sees the pointer enter, so the practice phase's buttons
# are clicked in a window: $DISPLAY, or xvfb-run when there is none.
RUN=("$GODOT" --rendering-method gl_compatibility --rendering-driver opengl3 --resolution 1280x720)
if [ -z "${DISPLAY:-}" ]; then
	if ! command -v xvfb-run >/dev/null 2>&1; then
		echo "error: no display and no xvfb-run: the practice phase needs a window" >&2
		exit 2
	fi

	RUN=(xvfb-run -a -s "-screen 0 1280x720x24" "${RUN[@]}")
fi

# The player's kit file is never touched.
export GDPYR_LOADOUTS="$COPY/loadouts.cfg"

# 0 when the log ends with every fact holding: a process that segfaults at exit after that
# exits 139 with the summary printed.
held() {
	grep -q "^\[checks\] $1: \([0-9]*\) of \1 facts hold" "$2"
}

failed=0
for phase in $PHASES; do
	if [ "$phase" = "hostclient" ]; then
		export MENU_RETURN_SYNC="$COPY/sync.txt"
		: > "$MENU_RETURN_SYNC"
		# Real time, not --fixed-fps: two processes on one link keep the wall clock's pace.
		MENU_RETURN_CHECK=host timeout 900 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --listen "$GAME_PORT" --no-bots > "$COPY/host.log" 2>&1 &
		host=$!
		# The client joins once the host's world is running, or it is never told the map.
		for _ in $(seq 1 240); do
			grep -q '^\[net\] tick 300 ' "$COPY/host.log" 2>/dev/null && break
			sleep 1
		done
		MENU_RETURN_CHECK=client timeout 840 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --client "127.0.0.1:$GAME_PORT" > "$COPY/client.log" 2>&1
		client_status=$?
		wait "$host"
		host_status=$?
		for side in host client; do
			grep '^\[checks\]' "$COPY/$side.log"
			if ! held "$side" "$COPY/$side.log"; then
				echo "$side: exit $([ "$side" = host ] && echo "$host_status" || echo "$client_status") (log: $COPY/$side.log${KEEP:+, kept})"
				failed=$((failed + 1))
			fi
		done

		continue
	fi

	MENU_RETURN_CHECK="$phase" timeout 600 "${RUN[@]}" --path "$COPY" --fixed-fps 60 > "$COPY/$phase.log" 2>&1
	status=$?
	grep '^\[checks\]' "$COPY/$phase.log"
	if held "$phase" "$COPY/$phase.log"; then
		status=0
	fi

	if [ "$status" -ne 0 ]; then
		echo "$phase: exit $status (log: $COPY/$phase.log${KEEP:+, kept})"
		failed=$((failed + 1))
	fi
done

exit "$failed"
