#!/usr/bin/env bash
#
# The kick in live shooting (docs/LOADOUT_V2.md LR4, #122): a listen host and one client, each its
# own headless process, the client behind tools/EngineChecks/delay_relay.py (40 ± 10 ms each way,
# 2 % of datagrams dropped each way), through tools/EngineChecks/KickChecks.cs on a copy of the
# tree with that file added as an autoload. The host holds ten rounds of the default build at a
# wall 30 m away and measures the climb from the first impact to the tenth; the client fires its
# magazines in bursts and counts the shots the server put in a different direction from its own.
#
#   ./scripts/kick-checks.sh            # prints [checks] lines; exit = parts that failed
#   KEEP=1 ./scripts/kick-checks.sh     # keep the copy and its logs
#   NET_LOSS=0.05 ./scripts/kick-checks.sh
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT), the .NET SDK and python3.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7796}"
RELAY_PORT="${RELAY_PORT:-7797}"
NET_DELAY_MS="${NET_DELAY_MS:-40}"
NET_JITTER_MS="${NET_JITTER_MS:-10}"
NET_LOSS="${NET_LOSS:-0.02}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-kick-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/KickChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nKickChecks="*res://EngineChecks/KickChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

DIR="$COPY/kick"
mkdir -p "$DIR"

KICK_CHECK=host KICK_DIR="$DIR" timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
	-- --listen "$GAME_PORT" --no-bots > "$COPY/host.log" 2>&1 &
host=$!
python3 "$PROJECT_DIR/tools/EngineChecks/delay_relay.py" --listen "$RELAY_PORT" --server "127.0.0.1:$GAME_PORT" \
	--delay-ms "$NET_DELAY_MS" --jitter-ms "$NET_JITTER_MS" --loss "$NET_LOSS" > "$COPY/relay.log" 2>&1 &
relay=$!
sleep 5
KICK_CHECK=client KICK_DIR="$DIR" timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
	-- --client "127.0.0.1:$RELAY_PORT" > "$COPY/client.log" 2>&1 &
client=$!

# A part is judged by its own summary line, "<part>: N of N facts hold": Godot 4.6 .NET can
# crash in its shutdown after a part has quit with its count (signal 4 or 11, leaked references),
# as docs/LOADOUT_V2.md §11.4 records for other checks, and that exit code is not the part's.
judge() {
	local part="$1" log="$2" code="$3"
	grep '^\[checks\]' "$log"
	local summary
	summary="$(grep -E "^\[checks\] $part: [0-9]+ of [0-9]+ facts hold" "$log" | tail -n 1)"
	echo "$part: exit $code${summary:+ (${summary#\[checks\] })}"
	if [ -z "$summary" ] || ! echo "$summary" | grep -qE ": ([0-9]+) of \1 facts hold"; then
		failed=$((failed + 1))
	fi
}

failed=0
wait "$host"; code=$?
judge host "$COPY/host.log" "$code"
wait "$client"; code=$?
judge client "$COPY/client.log" "$code"
kill "$relay" 2>/dev/null
wait "$relay" 2>/dev/null
tail -n 2 "$COPY/relay.log"

[ "$failed" -ne 0 ] && echo "$failed parts failed (logs: $COPY${KEEP:+, kept})"
exit "$failed"
