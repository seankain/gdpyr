#!/usr/bin/env bash
#
# The third-person engine check (Scripts/Fps/ThirdPersonView.cs, Scripts/Fps/fps_controller.Cover.cs,
# Scripts/Fps/PlayerCoverState.cs, Scripts/Fps/PlayerCoverPeekState.cs, docs/THIRD_PERSON.md §7).
#
# Every process builds the same range above the map: a floor, a long high wall with free ends, a
# low wall, a block near and a backstop far.
#
# listen: a listen host at --fixed-fps 60, its own player through the input map. The shoulder
# camera draws, the body whole; the look the frames carry goes through the point under the
# reticle, near and far; the shoulder swaps; a wall behind shortens the boom; a reflex zooms a
# little over the shoulder; each telescopic optic flies the camera to the eye and cuts to the eye
# camera without the look jumping. Cover: taken with the key, held, dead in the middle of a high
# wall, leaned out of at its end with the eye and the hitbox carried out, blind rounds and a
# grenade round the end and over a low wall, risen over the low wall with the aim held, left with
# the key and with a walk away. The console's thirdperson turns the view to the eye and back.
#
# net: a dedicated server puts a client's player in front of the long wall; the client takes
# cover, leans out at the end, fires blind, walks along it and leaves it, predicted; the server
# has the player where the client does and in the state it does at each stop, and the
# corrections are counted.
#
# Headless, on a copy of the tree with tools/EngineChecks/ThirdPersonChecks.cs added as an
# autoload: the game itself never compiles or loads it.
#
#   ./scripts/third-person-checks.sh                       # listen and net
#   ./scripts/third-person-checks.sh listen
#   SHOTS=/some/dir ./scripts/third-person-checks.sh listen   # on a display: also screenshots
#
# With SHOTS, the listen part is run on a display rather than headless — $DISPLAY, or xvfb-run
# when there is none — with the Compatibility renderer. Requires a Godot 4.6 .NET binary on PATH
# (or $GODOT) and the .NET SDK. One line per fact, PASS or FAIL; exits non-zero when any fails.
# KEEP=1 keeps the copy and its logs.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7811}"
NET_SERVER_PORT="${NET_SERVER_PORT:-7812}"
if [ $# -eq 0 ]; then
	MODES=(listen net)
else
	MODES=("$@")
fi

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-third-person-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/ThirdPersonChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nThirdPersonChecks="*res://EngineChecks/ThirdPersonChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

run_listen() {
	local run=("$GODOT" --headless)
	if [ -n "${SHOTS:-}" ]; then
		mkdir -p "$SHOTS"
		SHOTS="$(cd "$SHOTS" && pwd)"
		run=("$GODOT" --rendering-method gl_compatibility --rendering-driver opengl3 --resolution 1280x720)
		if [ -z "${DISPLAY:-}" ]; then
			run=(xvfb-run -a -s "-screen 0 1280x720x24" "${run[@]}")
		fi
	fi

	TP_CHECK=listen TP_SHOTS="${SHOTS:-}" timeout 900 "${run[@]}" --path "$COPY" --fixed-fps 60 \
		-- --listen "$GAME_PORT" --no-bots > "$COPY/tp-listen.log" 2>&1
	local status=$?
	grep '^\[checks\]' "$COPY/tp-listen.log"
	[ "$status" -ne 0 ] && echo "listen: exit $status (log: $COPY/tp-listen.log${KEEP:+, kept})"
	return "$status"
}

run_net() {
	local dir="$COPY/net"
	mkdir -p "$dir"
	rm -f "$dir"/*

	TP_CHECK=server TP_DIR="$dir" timeout 300 "$GODOT" --headless --path "$COPY" --max-fps 60 \
		-- --server "$NET_SERVER_PORT" --no-bots > "$COPY/tp-server.log" 2>&1 &
	local server=$!
	sleep 5
	TP_CHECK=client TP_DIR="$dir" timeout 300 "$GODOT" --headless --path "$COPY" --max-fps 60 \
		-- --client "127.0.0.1:$NET_SERVER_PORT" > "$COPY/tp-client.log" 2>&1 &
	local client=$!

	local status=0
	wait "$server" || status=1
	wait "$client" || status=1
	grep '^\[checks\]' "$COPY/tp-server.log"
	grep '^\[checks\]' "$COPY/tp-client.log"
	[ "$status" -ne 0 ] && echo "net: failed (logs: $COPY/tp-server.log, $COPY/tp-client.log${KEEP:+, kept})"
	return "$status"
}

overall=0
for mode in "${MODES[@]}"; do
	case "$mode" in
		listen) run_listen || overall=1 ;;
		net) run_net || overall=1 ;;
		*) echo "error: no such part: $mode (listen, net)" >&2; overall=2 ;;
	esac
done
exit "$overall"
