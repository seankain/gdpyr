#!/usr/bin/env bash
#
# The kit on the third-person body (docs/LOADOUT_V2.md §11 LR8, #134: Scripts/Characters/HumanoidRig.cs
# Wear, tools/EngineChecks/BodyKitChecks.cs).
#
#   net       a listen host and a client, two headless processes in real time. The host records a
#             demo and gives the client's player three kits as the locker's validator gives them:
#             on the listen host the client's body wears each exactly — every armour piece in its
#             protection class, every pouch with its item, the build in its hand. It gives its own
#             player three kits too, and the client draws each on the host's body from the first
#             snapshot at or after the tick it changed.
#   playback  the demo played back (--playdemo): both bodies wear each kit the recording had.
#   look      a listen host draws three bodies in three kits in front of its camera; with SHOTS, on a
#             display or under xvfb-run, it photographs them.
#
#   ./scripts/body-kit-checks.sh                   # net, playback, look
#   ./scripts/body-kit-checks.sh net playback
#   SHOTS=/some/dir ./scripts/body-kit-checks.sh look
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK. One line per fact, PASS or
# FAIL; exits non-zero when any fails. KEEP=1 keeps the copy and its logs.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7803}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [ $# -eq 0 ]; then
	PHASES=(net playback look)
else
	PHASES=("$@")
fi

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-body-kit-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks" "$COPY/net"
cp "$PROJECT_DIR/tools/EngineChecks/BodyKitChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nBodyKitChecks="*res://EngineChecks/BodyKitChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

failed=0
held() { grep -q "^\[checks\] $1: \([0-9]*\) of \1 facts hold" "$2"; }

for phase in "${PHASES[@]}"; do
	case "$phase" in
	net)
		rm -f "$COPY/net"/*
		# Real time, not --fixed-fps: two processes on one link keep the wall clock's pace.
		BODY_KIT_CHECK=host BODY_KIT_DIR="$COPY/net" timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --listen "$GAME_PORT" --no-bots > "$COPY/host.log" 2>&1 &
		host=$!
		for _ in $(seq 1 240); do
			grep -q '^\[net\] tick 300 ' "$COPY/host.log" 2>/dev/null && break
			sleep 1
		done
		BODY_KIT_CHECK=client BODY_KIT_DIR="$COPY/net" timeout 540 "$GODOT" --headless --path "$COPY" --max-fps 60 \
			-- --client "127.0.0.1:$GAME_PORT" > "$COPY/client.log" 2>&1
		wait "$host"
		for side in host client; do
			grep '^\[checks\]' "$COPY/$side.log"
			if ! held "$side" "$COPY/$side.log"; then
				echo "$side: failed (log: $COPY/$side.log${KEEP:+, kept})"
				failed=$((failed + 1))
			fi
		done
		;;
	playback)
		BODY_KIT_CHECK=playback BODY_KIT_DIR="$COPY/net" timeout 600 "$GODOT" --headless --path "$COPY" --fixed-fps 60 \
			-- --playdemo lr8-body-kit > "$COPY/playback.log" 2>&1
		grep '^\[checks\]' "$COPY/playback.log"
		held playback "$COPY/playback.log" || { echo "playback: failed (log: $COPY/playback.log${KEEP:+, kept})"; failed=$((failed + 1)); }
		;;
	look)
		RUN=("$GODOT" --headless)
		if [ -n "${SHOTS:-}" ]; then
			mkdir -p "$SHOTS"
			SHOTS="$(cd "$SHOTS" && pwd)"
			RUN=("$GODOT" --rendering-method gl_compatibility --rendering-driver opengl3 --resolution 1280x720)
			[ -z "${DISPLAY:-}" ] && RUN=(xvfb-run -a -s "-screen 0 1280x720x24" "${RUN[@]}")
		fi
		BODY_KIT_CHECK=look BODY_KIT_SHOTS="${SHOTS:-}" timeout 600 "${RUN[@]}" --path "$COPY" --fixed-fps 60 \
			-- --listen "$((GAME_PORT + 1))" --no-bots > "$COPY/look.log" 2>&1
		grep '^\[checks\]' "$COPY/look.log"
		held look "$COPY/look.log" || { echo "look: failed (log: $COPY/look.log${KEEP:+, kept})"; failed=$((failed + 1)); }
		;;
	*)
		echo "error: no such phase: $phase (net, playback, look)" >&2
		failed=$((failed + 1))
		;;
	esac
done
exit "$failed"
