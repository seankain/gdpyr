#!/usr/bin/env bash
#
# The mannequin's bone heights per pose, which a hit's region is read against
# (docs/LOADOUT_V2.md LR-D8, D9), through tools/EngineChecks/BoneBandChecks.cs on a copy of
# the tree with that file added as an autoload.
#
#   ./scripts/bone-band-checks.sh            # prints [checks] lines; exit = facts that failed
#   KEEP=1 ./scripts/bone-band-checks.sh     # keep the copy and its log
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT) and the .NET SDK. Headless: the
# skeleton is posed by the AnimationTree whether or not anything is drawn.
set -uo pipefail

GODOT="${GODOT:-godot}"
PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-bone-band-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/BoneBandChecks.cs" "$COPY/EngineChecks/"
sed -i 's#^GameConsole="\*res://Scripts/Ui/GameConsole.cs"#&\nBoneBandChecks="*res://EngineChecks/BoneBandChecks.cs"#' \
	"$COPY/project.godot"

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

BONE_BAND_CHECK=run timeout 300 "$GODOT" --headless --path "$COPY" --fixed-fps 60 \
	-- --listen 7798 --no-bots > "$COPY/bone-bands.log" 2>&1
status=$?
grep '^\[checks\]' "$COPY/bone-bands.log"
[ "$status" -ne 0 ] && echo "exit $status (log: $COPY/bone-bands.log${KEEP:+, kept})"
exit "$status"
