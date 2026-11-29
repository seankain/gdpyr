#!/usr/bin/env python3
"""LR0's analysis (docs/LOADOUT_V2.md §11, #112): the measured hit-region spread and rounds
per life, from the hit logs scripts/lr0-probe.sh writes.

  python3 docs/loadout-v2/lr0_spread.py build/lr0

Each hits-<seed>.jsonl is one server's GDPYR_HIT_LOG: a `reset` line when the harness
resets the round for the seed, then the measured round's `hit` lines and `death` lines, up
to its `round_end` (the ground force out of tickets) or the end of the file. The idle
seat (the first peer the round's trace names) is left out of everything.

A hit is classified by the bone bands of kit_model.BONE_BANDS for its pose (D9), and, for
comparison, by LR-D8's original fixed capsule fractions. The spread the head multiplier is
solved on is the unit 5.56 hits (infantry rifle, weapon 3; heavy gunner's LMG, weapon 11;
#112's sign-off); every other weapon's spread is reported beside it. The head multiplier is
re-solved over a 0.05 grid to the value whose expected default-kit 5.56 hits to kill is
closest to 5.00, ties to the larger (D2).

Standard library only; the bootstrap is seeded.
"""

from __future__ import annotations

import glob
import json
import math
import os
import random
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import kit_model as km

REGION_NAMES = ["head", "neck", "torso", "arms", "groin", "legs"]
WEAPONS = {1: "pistol 9 mm (builder, or friendly)", 2: "DMR (friendly)", 3: "rifle 5.56", 5: "technical HMG 12.7",
           7: "emplacement 12.7", 8: "barracks gun 12.7", 10: "sniper .308", 11: "heavy gunner LMG 5.56",
           14: "4x4 gun 12.7", 18: "operative 9 mm"}
SOLVE_WEAPONS = {3, 11}
WINDOW_TICKS = 60 + 21600  # the warm-up and the measured round (scripts/lr0-probe.sh)
POSE_BANDS = {"standing": "standing", "climbing": "standing", "crouched": "crouched", "sliding": "crouched",
              "seated": "crouched", "airborne": "airborne"}

# LR-D8 as first planned (D9 (a)), for comparison only: capsule fractions and the 45 % arm rule.
FIXED = [("head", 0.86), ("neck", 0.80), ("torso", 0.52), ("groin", 0.45), ("legs", 0.0)]


def region_fixed(hit: dict) -> str:
    span = hit["hi"] - hit["lo"]
    f = min(max((hit["h"] - hit["lo"]) / span, 0.0), 1.0) if span > 0 else 0.0
    for name, lo in FIXED:
        if f >= lo:
            if name == "torso" and abs(hit["lat"]) > 0.55 * hit["r"]:
                return "arms"
            return name
    return "legs"


def region_bones(hit: dict) -> str:
    return km.region_of(POSE_BANDS[hit["pose"]], hit["h"], hit["lat"])


def first_seat_peer(trace_dir: str) -> int | None:
    """The idle seat's peer id: the one seat the round's trace sends actions for."""
    for path in glob.glob(os.path.join(trace_dir, "trace-*.jsonl")):
        with open(path, encoding="utf-8-sig") as f:
            for line in f:
                rec = json.loads(line)
                if rec.get("kind") == "action" and isinstance(rec.get("seat"), int):
                    return rec["seat"]
    return None


def read_round(path: str) -> tuple[list, list, bool]:
    """(hits, deaths, ended early) of the measured round in one hit log: from the harness's
    reset for the seed to the round's first end, the window's end or the next reset."""
    hits, deaths, start = [], [], None
    with open(path) as f:
        for line in f:
            rec = json.loads(line)
            if rec["kind"] == "reset":
                if start is not None:
                    break
                start = rec["tick"]
                continue
            if start is None:
                continue
            if rec["tick"] > start + WINDOW_TICKS:
                break
            if rec["kind"] == "round_end":
                return hits, deaths, True
            if rec["kind"] == "hit":
                hits.append(rec)
            elif rec["kind"] == "death":
                deaths.append(rec)
    return hits, deaths, False


def shares(hits: list, classify) -> dict:
    counts = {n: 0 for n in REGION_NAMES}
    for h in hits:
        counts[classify(h)] += 1
    total = sum(counts.values())
    return {n: (counts[n] / total if total else 0.0) for n in REGION_NAMES}, counts, total


DEFAULT_ARMOUR = km.ArmourKit("standard", "none")


def expected_htk_with(p_hit: dict, head_mult: float, kit=DEFAULT_ARMOUR, damage=20.0, pen=1.0):
    saved_p, saved_m = dict(km.P_HIT), km.MULT["head"]
    km.P_HIT.update(p_hit)
    km.MULT["head"] = head_mult
    try:
        return km.expected_htk(kit, damage, pen)
    finally:
        km.P_HIT.clear()
        km.P_HIT.update(saved_p)
        km.MULT["head"] = saved_m


def solve_head(p_hit: dict) -> tuple[float, float, list]:
    grid = [round(1.0 + 0.05 * i, 2) for i in range(61)]  # 1.00 .. 4.00
    table = [(m, expected_htk_with(p_hit, m)) for m in grid]
    inside = [(m, v) for m, v in table if abs(v - 5.0) <= 0.1]
    if not inside:
        best = min(table, key=lambda mv: (abs(mv[1] - 5.0), -mv[0]))
        return best[0], best[1], table
    gap = min(abs(v - 5.0) for _, v in inside)
    best = max((mv for mv in inside if abs(abs(mv[1] - 5.0) - gap) < 1e-9), key=lambda mv: mv[0])
    return best[0], best[1], table


def percentile(values: list, p: float) -> int:
    """Nearest rank, as LOADOUT L0."""
    if not values:
        return 0
    s = sorted(values)
    return s[max(math.ceil(p / 100 * len(s)) - 1, 0)]


def md(headers, rows):
    print("| " + " | ".join(headers) + " |")
    print("|" + "|".join("---" for _ in headers) + "|")
    for r in rows:
        print("| " + " | ".join(str(c) for c in r) + " |")
    print()


def main(out_dir: str):
    rounds = []
    for path in sorted(glob.glob(os.path.join(out_dir, "hits-*.jsonl")),
                       key=lambda p: int(p.rsplit("-", 1)[1].split(".")[0])):
        seed = int(path.rsplit("-", 1)[1].split(".")[0])
        hits, deaths, early = read_round(path)
        seat = first_seat_peer(os.path.join(out_dir, f"trace-{seed}"))
        hits = [h for h in hits if h["victim"] != seat]
        deaths = [d for d in deaths if d["victim"] != seat]
        rounds.append((seed, hits, deaths, early, seat))

    all_hits = [h for _, hs, _, _, _ in rounds for h in hs]
    unit = [h for h in all_hits if h["shooter"] == "unit"]
    solve = [h for h in unit if h["weapon"] in SOLVE_WEAPONS]
    print(f"<!-- generated by docs/loadout-v2/lr0_spread.py from {out_dir} -->\n")
    print(f"Rounds: {len(rounds)} (seeds {', '.join(str(r[0]) for r in rounds)}); "
          f"{sum(1 for r in rounds if r[3])} ended early on tickets. "
          f"Hits on players: {len(all_hits)} — by units {len(unit)}, by players {len(all_hits) - len(unit)}; "
          f"unit 5.56 hits (the solve sample) {len(solve)}.\n")

    print("### Hits on players by weapon and pose\n")
    poses = ["standing", "crouched", "sliding", "airborne", "seated", "climbing"]
    rows = []
    for w in sorted({h["weapon"] for h in all_hits}):
        for shooter in ("unit", "player"):
            hs = [h for h in all_hits if h["weapon"] == w and h["shooter"] == shooter]
            if hs:
                rows.append((WEAPONS.get(w, f"weapon {w}"), shooter, len(hs),
                             *(sum(1 for h in hs if h["pose"] == p) for p in poses)))
    md(["Weapon", "Fired by", "Hits", *poses], rows)

    print("### Region spread (bone bands per pose, D9)\n")
    rows = []
    groups = [("**unit 5.56 (solve)**", solve)]
    for w in sorted({h["weapon"] for h in unit} - SOLVE_WEAPONS):
        groups.append((WEAPONS.get(w, f"weapon {w}"), [h for h in unit if h["weapon"] == w]))
    groups.append(("all unit rounds", unit))
    groups.append(("friendly fire", [h for h in all_hits if h["shooter"] == "player"]))
    groups.append(("assumed (plan)", None))
    for name, hs in groups:
        if hs is None:
            rows.append((name, "—", *(f"{km.P_HIT_ASSUMED[n]:.1%}" for n in REGION_NAMES)))
            continue
        if not hs:
            continue
        s, _, total = shares(hs, region_bones)
        rows.append((name, total, *(f"{s[n]:.1%}" for n in REGION_NAMES)))
    md(["Rounds", "Hits", *REGION_NAMES], rows)

    s_fixed, _, total = shares(solve, region_fixed)
    print("The same unit 5.56 hits by LR-D8's original capsule fractions (D9 (a)): "
          + ", ".join(f"{n} {s_fixed[n]:.1%}" for n in REGION_NAMES) + ".\n")

    # Stability: the share per region over bootstrap resamples of whole rounds.
    rng = random.Random(7)
    per_round = [[h for h in hs if h["shooter"] == "unit" and h["weapon"] in SOLVE_WEAPONS]
                 for _, hs, _, _, _ in rounds]
    boot = {n: [] for n in REGION_NAMES}
    for _ in range(2000):
        sample = [h for i in range(len(per_round)) for h in per_round[rng.randrange(len(per_round))]]
        if not sample:
            continue
        s, _, _ = shares(sample, region_bones)
        for n in REGION_NAMES:
            boot[n].append(s[n])
    s_solve, counts, _ = shares(solve, region_bones)
    print("### Stability of the solve sample: 90 % of 2 000 bootstrap resamples of whole rounds\n")
    md(["Region", "Hits", "Share", "5th–95th percentile"],
       [(n, counts[n], f"{s_solve[n]:.1%}",
         f"{sorted(boot[n])[100]:.1%}–{sorted(boot[n])[1899]:.1%}" if boot[n] else "—") for n in REGION_NAMES])

    head, value, table = solve_head(s_solve)
    print("### The head multiplier, re-solved (D2: closest to 5.00, ties to the larger)\n")
    band = [m for m, v in table if abs(v - 5.0) <= 0.1]
    print(f"Head × {head:.2f}: default kit's expected 5.56 hits to kill {value:.3f}. "
          f"Values meeting 5.0 ± 0.1 on the measured spread: "
          + (f"{band[0]:.2f}–{band[-1]:.2f}" if band else "none") + ". "
          f"The plan's 2.5 gives {expected_htk_with(s_solve, 2.5):.3f}.\n")
    md(["Head ×", *[f"{m:.2f}" for m, _ in table[::4]]], [("Expected hits", *[f"{v:.3f}" for _, v in table[::4]])])

    print("### Rounds fired per life, by role (primary at death); deaths only\n")
    rows = []
    deaths = [d for _, _, ds, _, _ in rounds for d in ds]
    for primary in sorted({d["primary"] for d in deaths}):
        rs = [d["rounds"] for d in deaths if d["primary"] == primary]
        dry = sum(1 for d in deaths if d["primary"] == primary and d["dry"])
        rows.append((primary, len(rs), percentile(rs, 50), percentile(rs, 90), f"**{percentile(rs, 95)}**", max(rs),
                     f"{dry} ({dry / len(rs):.1%})"))
    md(["Primary", "Deaths", "Median", "p90", "p95", "Max", "Dry at death"], rows)
    return s_solve, head


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "build/lr0")
