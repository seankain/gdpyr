#!/usr/bin/env bash
#
# The loadout screen and the HUD in the game (docs/LOADOUT_V2.md §7, #126–#131), through
# tools/EngineChecks/LoadoutScreenChecks.cs on a copy of the tree with that file added as an
# autoload. Three processes over one kit file (GDPYR_LOADOUTS, never the player's own):
#
#   menu     the main menu over a corrupt file: the screen from the menu's button, the Kit tab's
#            mockup kit by keys and by mouse, the rig's drag states, every bench option by keys
#            and by mouse, the battle rifle's figures, the 12 ga pattern, presets, the file written
#   restart  a new process on that file: the presets survived; Practice offline, the ground
#            force, and the first spawn wears the kit saved in the menu
#   listen   a listen host on Test.tscn: L, the pause menu's row, the death screen's E and the
#            locker's E; reach switching the mode; take-now applied and refused; what closes it;
#            the HUD's doll, rig strip, ammunition corner, prompts and load line
#   hudnet   a listen host and a client, two headless processes: the host hits the client's vest
#            six times and the client's doll shows each within a snapshot and a frame (wall clock,
#            one machine)
#
#   ./scripts/loadout-screen-checks.sh                 # prints [checks] lines; exit = phases that failed
#   SHOTS=/some/dir ./scripts/loadout-screen-checks.sh # on a display (or xvfb-run): also screenshots
#   KEEP=1 ./scripts/loadout-screen-checks.sh          # keep the copy and its logs
#   PHASES="listen" ./scripts/loadout-screen-checks.sh # one phase
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT), the .NET SDK, and a display or xvfb-run:
# every phase with a screen runs in a 1280 × 720 window with the Compatibility renderer.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7798}"
PHASES="${PHASES:-menu restart listen hudnet}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-loadout-screen-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/LoadoutScreenChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nLoadoutScreenChecks="*res://EngineChecks/LoadoutScreenChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

# The screen is a window's worth of controls: a headless window is 64 × 64 and never sees the
# pointer enter, so a button cannot be clicked in it. Every phase with a screen runs on a display —
# $DISPLAY, or xvfb-run when there is none — at 1280 × 720 with the Compatibility renderer.
if [ -n "${SHOTS:-}" ]; then
	mkdir -p "$SHOTS"
	SHOTS="$(cd "$SHOTS" && pwd)"
fi

RUN=("$GODOT" --rendering-method gl_compatibility --rendering-driver opengl3 --resolution 1280x720)
if [ -z "${DISPLAY:-}" ]; then
	if ! command -v xvfb-run >/dev/null 2>&1; then
		echo "error: no display and no xvfb-run: the screen needs a window" >&2
		exit 2
	fi

	RUN=(xvfb-run -a -s "-screen 0 1280x720x24" "${RUN[@]}")
fi

# The kit file every phase shares, starting corrupt: start-up must not be blocked by it.
export GDPYR_LOADOUTS="$COPY/loadouts.cfg"
printf '[loadouts\nthis is not a kit file\n' > "$GDPYR_LOADOUTS"

failed=0
for phase in $PHASES; do
	if [ "$phase" = "hudnet" ]; then
		export LOADOUT_HITS="$COPY/hits.txt"
		: > "$LOADOUT_HITS"
		# Real time, not --fixed-fps: two processes on one link have to keep the wall clock's pace.
		LOADOUT_CHECK=hud-host timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --listen "$GAME_PORT" --no-bots > "$COPY/hud-host.log" 2>&1 &
		host=$!
		# The client joins once the host's world is running, or it is never told the map.
		for _ in $(seq 1 240); do
			grep -q '^\[net\] tick 300 ' "$COPY/hud-host.log" 2>/dev/null && break
			sleep 1
		done
		# Headless, as the host is: a software-rendered window under xvfb runs well under 60
		# frames a second, and the latency measured would be its frame time, not the snapshot's.
		LOADOUT_CHECK=hud-client timeout 540 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --client "127.0.0.1:$GAME_PORT" > "$COPY/hud-client.log" 2>&1
		client_status=$?
		wait "$host"
		host_status=$?
		for side in host client; do
			grep '^\[checks\]' "$COPY/hud-$side.log"
			if ! grep -q "^\[checks\] hud-$side: \([0-9]*\) of \1 facts hold" "$COPY/hud-$side.log"; then
				echo "hud-$side: exit $([ "$side" = host ] && echo "$host_status" || echo "$client_status") (log: $COPY/hud-$side.log${KEEP:+, kept})"
				failed=$((failed + 1))
			fi
		done

		continue
	fi

	args=()
	if [ "$phase" = "listen" ]; then
		args=(-- --listen "$GAME_PORT" --no-bots)
	fi

	LOADOUT_CHECK="$phase" LOADOUT_SHOTS="${SHOTS:-}" timeout 600 "${RUN[@]}" --path "$COPY" --fixed-fps 60 \
		"${args[@]}" > "$COPY/$phase.log" 2>&1
	status=$?
	grep '^\[checks\]' "$COPY/$phase.log"
	# A process that segfaults at exit after every fact held exits 139 with the summary printed.
	if grep -q "^\[checks\] $phase: \([0-9]*\) of \1 facts hold" "$COPY/$phase.log"; then
		status=0
	fi

	if [ "$status" -ne 0 ]; then
		echo "$phase: exit $status (log: $COPY/$phase.log${KEEP:+, kept})"
		failed=$((failed + 1))
	fi
done

exit "$failed"
