#!/usr/bin/env bash
#
# The modular weapons' engine check (tools/blender/rifle.py, tools/blender/pump.py,
# Scripts/Fps/WeaponAssembly.cs, docs/VIEWMODELS.md §8, docs/LOADOUT_V2.md §11 LR8):
# tools/EngineChecks/WeaponModelChecks.cs, for one platform.
#
# A listen host on Test.tscn at --fixed-fps 60. First the models alone: every build the rules
# accept put together from the parts scene without a missing part or socket, within the triangle
# budget; every build they refuse (the compact pump barrel with the full tube) not at all; every
# receiver's rig with its bones and clips; and with the sights up, every optic's rear and front
# sights on the line of sight. Then in play: the local player takes builds as a locker gives them,
# and the viewmodel follows — the build's rig and parts, not the mesh; the shot, or the pump's
# cycle; the reload, a magazine out and in, or a clip a shell; the sights. Headless, on a copy of
# the tree with the check added as an autoload: the game itself never compiles or loads it.
#
#   ./scripts/weapon-model-checks.sh rifle
#   ./scripts/weapon-model-checks.sh pump
#   SHOTS=/some/dir ./scripts/weapon-model-checks.sh rifle   # on a display (or xvfb-run): screenshots
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK. One line per fact, PASS or
# FAIL; exits non-zero when any fails. KEEP=1 keeps the copy and its log.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7801}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

case "${1:-}" in
	rifle) CLASS=RifleModelChecks; ENV_NAME=RIFLE_MODEL_CHECK ;;
	pump) CLASS=PumpModelChecks; ENV_NAME=PUMP_MODEL_CHECK; GAME_PORT="${GAME_PORT_PUMP:-7802}" ;;
	*) echo "usage: $0 rifle|pump" >&2; exit 2 ;;
esac

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-$1-model-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/WeaponModelChecks.cs" "$PROJECT_DIR/tools/EngineChecks/$CLASS.cs" "$COPY/EngineChecks/"
sed -i "s#^GameConsole=\"\\*res://Scripts/Ui/GameConsole.cs\"#&\\n$CLASS=\"*res://EngineChecks/$CLASS.cs\"#" \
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
if [ -n "${SHOTS:-}" ]; then
	mkdir -p "$SHOTS"
	SHOTS="$(cd "$SHOTS" && pwd)"
	RUN=("$GODOT" --rendering-method gl_compatibility --rendering-driver opengl3 --resolution 1280x720)
	if [ -z "${DISPLAY:-}" ]; then
		RUN=(xvfb-run -a -s "-screen 0 1280x720x24" "${RUN[@]}")
	fi
fi

env "$ENV_NAME=listen" WEAPON_MODEL_SHOTS="${SHOTS:-}" timeout 900 "${RUN[@]}" --path "$COPY" --fixed-fps 60 \
	-- --listen "$GAME_PORT" --no-bots > "$COPY/$1-model.log" 2>&1
status=$?

grep '^\[checks\]' "$COPY/$1-model.log"
if [ "$status" -ne 0 ]; then
	echo "$1 model: exit $status (log: $COPY/$1-model.log${KEEP:+, kept})"
fi
exit "$status"
