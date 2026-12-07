#!/usr/bin/env bash
#
# The kit on the wire (docs/LOADOUT_V2.md LR3, #120): a listen host and one client, each its own
# headless process, the client behind tools/EngineChecks/delay_relay.py (40 ± 10 ms each way),
# through tools/EngineChecks/LoadoutWireChecks.cs on a copy of the tree with that file added as an
# autoload. The client asks for a kit by the widened request and plays a minute; host and client
# must agree on the reserves, the grenades, the speed and the rig at every input tick both hold.
# The host records the minute into a demo (version 9), which a third process plays back.
#
#   ./scripts/loadout-wire-checks.sh            # prints [checks] lines; exit = parts that failed
#   KEEP=1 ./scripts/loadout-wire-checks.sh     # keep the copy and its logs
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT), the .NET SDK and python3.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7794}"
RELAY_PORT="${RELAY_PORT:-7795}"
NET_DELAY_MS="${NET_DELAY_MS:-40}"
NET_JITTER_MS="${NET_JITTER_MS:-10}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-loadout-wire-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/LoadoutWireChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nLoadoutWireChecks="*res://EngineChecks/LoadoutWireChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

DIR="$COPY/wire"
mkdir -p "$DIR"

LOADOUT_WIRE_CHECK=host LOADOUT_WIRE_DIR="$DIR" timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
	-- --listen "$GAME_PORT" --no-bots > "$COPY/host.log" 2>&1 &
host=$!
python3 "$PROJECT_DIR/tools/EngineChecks/delay_relay.py" --listen "$RELAY_PORT" --server "127.0.0.1:$GAME_PORT" \
	--delay-ms "$NET_DELAY_MS" --jitter-ms "$NET_JITTER_MS" > "$COPY/relay.log" 2>&1 &
relay=$!
sleep 5
LOADOUT_WIRE_CHECK=client LOADOUT_WIRE_DIR="$DIR" timeout 600 "$GODOT" --headless --path "$COPY" --max-fps 60 \
	-- --client "127.0.0.1:$RELAY_PORT" > "$COPY/client.log" 2>&1 &
client=$!

failed=0
wait "$host"; code=$?
grep '^\[checks\]' "$COPY/host.log"
echo "host: exit $code"
[ "$code" -ne 0 ] && failed=$((failed + 1))
wait "$client"; code=$?
grep '^\[checks\]' "$COPY/client.log"
echo "client: exit $code"
[ "$code" -ne 0 ] && failed=$((failed + 1))
kill "$relay" 2>/dev/null

if [ -f "$DIR/demo" ]; then
	# The host's demo is in its user:// directory, which the playback process shares.
	LOADOUT_WIRE_CHECK=playback LOADOUT_WIRE_DIR="$DIR" timeout 600 "$GODOT" --headless --path "$COPY" --fixed-fps 60 \
		-- --playdemo lr3-wire > "$COPY/playback.log" 2>&1
	code=$?
	grep '^\[checks\]' "$COPY/playback.log"
	echo "playback: exit $code"
	[ "$code" -ne 0 ] && failed=$((failed + 1))
else
	echo "playback: no demo to play"
	failed=$((failed + 1))
fi

[ "$failed" -ne 0 ] && echo "$failed parts failed (logs: $COPY${KEEP:+, kept})"
exit "$failed"
