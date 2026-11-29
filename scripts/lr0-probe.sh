#!/usr/bin/env bash
#
# LR0's probe (docs/LOADOUT_V2.md §11, #112): bot-only rounds, as LOADOUT L0's — five HTN
# ground bots in their role kits and an idle seat holding still at (110, 1, 110) against one
# computer strategist, 21,600 ticks (6 min) after a 60-tick warm-up, one server per seed —
# with GDPYR_HIT_LOG set, so each server appends every bullet that strikes a player, and each
# ground life's end, to hits-<seed>.jsonl. docs/loadout-v2/lr0_spread.py reads them.
#
#   ./scripts/lr0-probe.sh                     # seeds 1-20, three servers at a time, into build/lr0
#   SEEDS="21 22" PARALLEL=2 ./scripts/lr0-probe.sh
#   OUT=build/lr0-b ./scripts/lr0-probe.sh
#
# Requires a Godot 4.6 .NET binary on PATH (or $GODOT), an imported project, and the .NET SDK.
set -uo pipefail

GODOT="${GODOT:-godot}"
SEEDS="${SEEDS:-$(seq -s ' ' 1 20)}"
PARALLEL="${PARALLEL:-3}"
TICKS="${TICKS:-21600}"
BOT_AI="${BOT_AI:-htn}"
BOT_KITS="${BOT_KITS:-role}"

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$PROJECT_DIR"
OUT="$(mkdir -p "${OUT:-build/lr0}" && cd "${OUT:-build/lr0}" && pwd)"

if ! command -v "$GODOT" >/dev/null 2>&1 && [ ! -x "$GODOT" ]; then
	echo "error: Godot not found. Set GODOT to your Godot .NET binary." >&2
	exit 2
fi

dotnet build Gdpyr.csproj -nologo -v quiet > "$OUT/build.log" 2>&1 || { cat "$OUT/build.log" >&2; exit 2; }
dotnet build tools/Gdpyr.Playtest -c Release -nologo -v quiet >> "$OUT/build.log" 2>&1 \
	|| { cat "$OUT/build.log" >&2; exit 2; }
HARNESS="$(ls tools/Gdpyr.Playtest/bin/Release/net*/gdpyr-playtest.dll | head -1)"

run_seed() {
	local seed=$1 slot=$2
	local scenario="$OUT/round-$seed.json"
	cat > "$scenario" <<EOF
{
  "name": "lr0 bot-only round",
  "bot_ai": "$BOT_AI",
  "bot_kits": "$BOT_KITS",
  "seeds": [$seed],
  "duration_ticks": $TICKS,
  "warmup_ticks": 60,
  "roster": { "ground": 6, "strategists": 1 },
  "seats": [
    { "id": "idle", "team": "ground", "policy": "ground", "step_mul": 4,
      "script": "$PROJECT_DIR/Tests/Scenarios/scripts/hold_still.json" }
  ],
  "spawns": [ { "peer": "idle", "at": [110, 1, 110], "look": [0, 0] } ],
  "assert": [ { "metric": "counters.pilot_fallbacks", "op": ">=", "value": 0 } ]
}
EOF
	rm -f "$OUT/hits-$seed.jsonl"
	GDPYR_HIT_LOG="$OUT/hits-$seed.jsonl" dotnet "$HARNESS" --godot "$GODOT" --project "$PROJECT_DIR" \
		--port $((7910 + slot)) --game-port $((7810 + slot)) --trace-dir "$OUT/trace-$seed" --json "$scenario" \
		> "$OUT/result-$seed.json" 2> "$OUT/harness-$seed.log"
	echo "seed $seed: exit $? ($(grep -c '"kind":"hit"' "$OUT/hits-$seed.jsonl" 2>/dev/null || echo 0) hits)"
}

# Each running seed holds a slot, and with it a pair of ports, until it ends: a seed is only
# started on a slot whose last seed has finished, so no two servers ever share a port.
declare -a SLOT_PID
for seed in $SEEDS; do
	slot=""
	while [ -z "$slot" ]; do
		for ((i = 0; i < PARALLEL; i++)); do
			if [ -z "${SLOT_PID[$i]:-}" ] || ! kill -0 "${SLOT_PID[$i]}" 2>/dev/null; then
				slot=$i
				break
			fi
		done
		[ -z "$slot" ] && wait -n
	done
	run_seed "$seed" "$slot" &
	SLOT_PID[$slot]=$!
done
wait
echo "logs in $OUT"
