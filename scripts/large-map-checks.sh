#!/usr/bin/env bash
#
# What a larger field costs the engine (docs/LARGE_MAPS.md §3), measured on a copy of the tree
# by tools/EngineChecks/LargeMapChecks.cs as its main scene. For each size in SIZES (samples a
# side, 1 m apart; "241 641 2001" unless given) the canyon generator carves the ground alone
# (gdpyr-map canyon-terrain --seed SEED, 6 unless given); the game's terrain node is built from
# it, with the meshes a client draws (DRAW=1, the default), its collider entered in the physics
# space and held to the field by rays; then the navigation bake, as the one region a round
# bakes now and as tiles of TILE m (128). BAKES_<size> names the bakes for a size: "single,tiles"
# up to 641 samples and "tiles" above unless given, since the single region is what is in
# question there (BAKES_2001=single,tiles tries it). COLLIDER=heightmap measures a
# HeightMapShape3D a chunk instead of the game's trimesh, the bakes left out.
#
#   ./scripts/large-map-checks.sh
#   SIZES="2001" BAKES_2001=single ./scripts/large-map-checks.sh
#
# Wall times: run on a machine doing nothing else. Requires a Godot 4.6 .NET binary on PATH
# (or $GODOT) and the .NET SDK. Prints the check's [large] lines; exits non-zero when a fact
# fails or a process does not end. KEEP=1 keeps the copy and its logs; IMPORT=0 skips the asset import.
set -uo pipefail

GODOT="${GODOT:-godot}"
SIZES="${SIZES:-241 641 2001}"
SEED="${SEED:-6}"
TILE="${TILE:-128}"
DRAW="${DRAW:-1}"
COLLIDER="${COLLIDER:-trimesh}"

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

COPY="$(mktemp -d "${TMPDIR:-/tmp}/gdpyr-large-checks.XXXXXX")"
if [ "${KEEP:-0}" != "1" ]; then
	trap 'rm -rf "$COPY"' EXIT
fi

(cd "$PROJECT_DIR" && tar --exclude=./.git --exclude=./build --exclude='./*/bin' --exclude='./*/obj' \
	--exclude='./tools/*/bin' --exclude='./tools/*/obj' -cf - .) | (cd "$COPY" && tar -xf -)

mkdir -p "$COPY/EngineChecks"
cp "$PROJECT_DIR/tools/EngineChecks/LargeMapChecks.cs" "$COPY/EngineChecks/"
cat > "$COPY/EngineChecks/LargeMap.tscn" <<'EOF'
[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://EngineChecks/LargeMapChecks.cs" id="1"]

[node name="LargeMapChecks" type="Node3D"]
script = ExtResource("1")
EOF

if ! (cd "$COPY" && dotnet build Gdpyr.csproj -nologo -v quiet > "$COPY/build.log" 2>&1); then
	cat "$COPY/build.log" >&2
	echo "error: the copy did not build" >&2
	exit 2
fi

if ! dotnet build "$PROJECT_DIR/tools/Gdpyr.MapTool" -c Release -nologo -v quiet > "$COPY/maptool.log" 2>&1; then
	cat "$COPY/maptool.log" >&2
	echo "error: the map tool did not build" >&2
	exit 2
fi
MAPTOOL="$PROJECT_DIR/tools/Gdpyr.MapTool/bin/Release/net8.0/gdpyr-map"

# The check loads no imported asset of its own; IMPORT=0 skips the import, which takes minutes on a fresh copy.
if [ "${IMPORT:-1}" != "0" ] && [ ! -d "$COPY/.godot/imported" ]; then
	"$GODOT" --headless --path "$COPY" --import > "$COPY/import.log" 2>&1
fi

failed=0
for size in $SIZES; do
	ground="$COPY/canyon-$size.i16"
	if ! "$MAPTOOL" canyon-terrain "$ground" --seed "$SEED" --samples "$size"; then
		echo "error: no ground of $size samples" >&2
		failed=1
		continue
	fi

	bakes_var="BAKES_$size"
	if [ -n "${!bakes_var:-}" ]; then
		bakes="${!bakes_var}"
	elif [ "$size" -le 641 ]; then
		bakes="single,tiles"
	else
		bakes="tiles"
	fi
	if [ "$COLLIDER" != "trimesh" ]; then
		bakes=""
	fi

	log="$COPY/large-$size.log"
	LARGE_FILE="$ground" LARGE_SAMPLES="$size" LARGE_COLLIDER="$COLLIDER" LARGE_DRAW="$DRAW" LARGE_BAKE="$bakes" \
		LARGE_TILE="$TILE" timeout 3600 "$GODOT" --headless --path "$COPY" res://EngineChecks/LargeMap.tscn > "$log" 2>&1
	status=$?
	grep -E '^\[large\]' "$log"
	if [ "$status" -ne 0 ]; then
		echo "[large] FAIL $size samples: the process ended with $status"
		grep -E 'ERROR|error' "$log" | head -n 10
		failed=1
	fi
done

exit "$failed"
