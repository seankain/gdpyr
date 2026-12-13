#!/usr/bin/env bash
#
# The characters a body is drawn as in place of the mannequin (docs/CHARACTER_MODELS.md), through
# tools/EngineChecks/CharacterModelChecks.cs on a copy of the tree with that file added as an
# autoload: the game itself never compiles or loads it.
#
# Clips: each character's run is made onto the mannequin with the first body, before any body runs
# with it; it loops and runs in place, and the mannequin's soles come down to the ground over it as
# the character's do. Rigs: a body drawn as
# the cyborg partisan and as the cyborg assault hides the mannequin, stands as tall as its capsule
# facing -Z, points each bone as the mannequin does in every pose and keeps its feet on the ground;
# its run's stride speed in the rig's clip table is the speed the skin under its feet goes back at
# as it is drawn running, and running at its unit's speed that skin keeps pace with the ground.
# Units: a placed sniper and heavy gunner are drawn as the two characters and run with their runs;
# a rifleman is still the mannequin.
#
#   ./scripts/character-model-checks.sh            # prints [checks] lines; exit = facts that failed
#   KEEP=1 ./scripts/character-model-checks.sh     # keep the copy and its log
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK. Headless: the skeletons
# are posed whether or not anything is drawn.
set -uo pipefail

GODOT="${GODOT:-godot}"
GAME_PORT="${GAME_PORT:-7803}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-character-model-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/CharacterModelChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nCharacterModelChecks="*res://EngineChecks/CharacterModelChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

CHARACTER_MODEL_CHECK=run timeout 400 "$GODOT" --headless --path "$COPY" --fixed-fps 60 \
	-- --listen "$GAME_PORT" --no-bots > "$COPY/character-models.log" 2>&1
status=$?
grep -E '^\[(checks|humanoid)\]' "$COPY/character-models.log"
[ "$status" -ne 0 ] && echo "exit $status (log: $COPY/character-models.log${KEEP:+, kept})"
exit "$status"
