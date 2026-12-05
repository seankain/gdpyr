#!/usr/bin/env python3
"""LR10's measurements (docs/LOADOUT_V2.md §11, #137), and LR9's bot numbers (#135), from the
hit logs scripts/lr0-probe.sh writes for bot-only rounds of the built system.

  python3 docs/loadout-v2/lr10_measure.py build/lr10 build/lr10-legacy
  python3 docs/loadout-v2/lr10_measure.py --rounds-only build/pre-lr9 build/pre-lr9-legacy

--rounds-only prints the sets alone, for the same rounds on another commit (LR9's before and after).

The first directory is the HTN bots in their role kits (LR9: a rifleman, a marksman and an
anti-armour bot in every three); the second, legacy bots in the default kit with their role's
build, the training baseline (TRAINING.md §3, D70 (a)). Each is read as LR0's were
(lr0_spread.read_round): from the harness's reset for the seed to the round's first end or the
window's end, the idle seat left out of the lives and the spread.

It prints, for each set: the rounds (length, ground deaths a minute), rounds fired per life by
build and the share of lives that ended dry, and the region spread of the unit 5.56 hits on
players. Then, on the spread pooled over both sets: expected hits to kill and time to kill for
each rifle build against each kit of note, against what the rifle and the DMR took before v2,
and the .50's lethality at 110 damage and at 95 (§12's knob).

Time to kill here is the rules' (D73): (expected hits − 1) × the build's cycle, every round a hit,
the first hit at 0 s — the time the kit's armour and the regions buy, not a fight's.

Standard library only; the Monte Carlo is kit_model's, seeded.
"""

from __future__ import annotations

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import kit_model as km  # noqa: E402
import lr0_spread as lr0  # noqa: E402

TICK_RATE = 60

# What the hit log names a life's primary by (WeaponCatalog.NameOf), and the role that carries it.
BUILDS = {
    "rifle": "default build · 5.56 (rifleman)",
    "rifle_308": "marksman build · .308 (marksman)",
    "pump_hesh": "HESH pump (anti-armour)",
    "rifle_300": ".300",
    "rifle_50": ".50",
    "pump_12ga": "12 ga pump",
    "—": "no primary",
}

# Rifle builds' rounds and cycles (§4.1; Weapons/*.tres): damage, penetration, ticks between shots.
ROUNDS = [
    ("default build · 5.56", 20.0, 1.0, 6),
    ("carbine · .300", 26.0, 1.5, 7),
    ("marksman build · .308", 60.0, 3.0, 30),
    ("anti-materiel · .50 (110)", 110.0, 5.0, 60),
    ("anti-materiel · .50 at 95", 95.0, 5.0, 60),
]

KITS = [
    ("none", km.ArmourKit("none", "none")),
    ("default kit: standard helmet", km.ArmourKit("standard", "none")),
    ("rifleman: standard helmet · light vest", km.ArmourKit("standard", "light")),
    ("marksman: standard helmet · neck", km.ArmourKit("standard", "none", frozenset({"neck"}))),
    ("anti-armour: standard helmet · medium vest", km.ArmourKit("standard", "medium")),
    ("standard helmet · medium vest · neck + groin", km.ArmourKit("standard", "medium", frozenset({"neck", "groin"}))),
    ("heavy helmet · heavy vest · all four modules", km.ArmourKit("heavy", "heavy", frozenset(km.MODULES))),
]

# Before v2 (docs/LOADOUT.md §4.3): every hit alike, the vest the only piece. The rifle took 5 hits
# of 20 on a kit with no vest, 7 through a light vest; the DMR 2 of 60 on either.
TODAY = {"rifle": (5, 6), "dmr": (2, 30)}


def read_set(out_dir: str):
    rounds = []
    for path in sorted(lr0.glob.glob(os.path.join(out_dir, "hits-*.jsonl")),
                       key=lambda p: int(p.rsplit("-", 1)[1].split(".")[0])):
        seed = int(path.rsplit("-", 1)[1].split(".")[0])
        start, end, early = window(path)
        hits, deaths, _ = lr0.read_round(path)
        seat = lr0.first_seat_peer(os.path.join(out_dir, f"trace-{seed}"))
        rounds.append({
            "seed": seed,
            "hits": [h for h in hits if h["victim"] != seat],
            "deaths": [d for d in deaths if d["victim"] != seat],
            "all_deaths": len(deaths),
            "early": early,
            "ticks": (end - start) if start is not None else 0,
        })
    return rounds


def window(path: str):
    """The measured round's first and last tick, and whether it ended on tickets."""
    start = None
    with open(path) as f:
        for line in f:
            rec = lr0.json.loads(line)
            if rec["kind"] == "reset":
                if start is not None:
                    return start, rec["tick"], False
                start = rec["tick"]
                continue
            if start is None:
                continue
            if rec["tick"] > start + lr0.WINDOW_TICKS:
                return start, start + lr0.WINDOW_TICKS, False
            if rec["kind"] == "round_end":
                return start, rec["tick"], True
    return start, (start or 0) + lr0.WINDOW_TICKS, False


def report_set(name: str, rounds: list):
    print(f"## {name}\n")
    minutes = sum(r["ticks"] for r in rounds) / TICK_RATE / 60
    deaths = sum(r["all_deaths"] for r in rounds)
    print(f"Rounds: {len(rounds)} (seeds {', '.join(str(r['seed']) for r in rounds)}); "
          f"{sum(1 for r in rounds if r['early'])} ended early on tickets. "
          f"{minutes:.1f} min measured; {deaths} ground deaths, the idle seat's included: "
          f"**{deaths / minutes:.2f} tickets a minute**. Per round: "
          + ", ".join(f"{r['all_deaths'] / (r['ticks'] / TICK_RATE / 60):.1f}" for r in rounds if r["ticks"]) + ".\n")

    print("### Rounds fired per life, by build (primary at death); deaths only\n")
    lives = [d for r in rounds for d in r["deaths"]]
    rows = []
    for primary in sorted({d["primary"] for d in lives}):
        rs = [d["rounds"] for d in lives if d["primary"] == primary]
        dry = sum(1 for d in lives if d["primary"] == primary and d["dry"])
        rows.append((BUILDS.get(primary, primary), len(rs), lr0.percentile(rs, 50), lr0.percentile(rs, 90),
                     f"**{lr0.percentile(rs, 95)}**", max(rs), f"{dry} (**{dry / len(rs):.1%}**)"))
    dry_all = sum(1 for d in lives if d["dry"])
    rows.append(("all", len(lives), "", "", "", "", f"{dry_all} ({dry_all / len(lives):.1%})" if lives else "—"))
    lr0.md(["Build", "Deaths", "Median", "p90", "p95", "Max", "Dry at death"], rows)

    hits = [h for r in rounds for h in r["hits"]]
    unit = [h for h in hits if h["shooter"] == "unit"]
    solve = [h for h in unit if h["weapon"] in lr0.SOLVE_WEAPONS]
    s, counts, total = lr0.shares(solve, lr0.region_bones)
    print(f"### Region spread: {total} unit 5.56 hits on players (bone bands, D9)\n")
    lr0.md(["Region", *lr0.REGION_NAMES],
           [("hits", *(counts[n] for n in lr0.REGION_NAMES)),
            ("share", *(f"{s[n]:.1%}" for n in lr0.REGION_NAMES)),
            ("LR0", *(f"{km.P_HIT[n]:.1%}" for n in lr0.REGION_NAMES))])
    return solve


def with_spread(p_hit: dict, fn):
    saved = dict(km.P_HIT)
    km.P_HIT.update(p_hit)
    try:
        return fn()
    finally:
        km.P_HIT.clear()
        km.P_HIT.update(saved)


def one_hit_kill(kit: km.ArmourKit, damage: float, pen: float) -> float:
    """The chance one hit kills, exactly: the regions' shares where one hit is enough."""
    pieces = kit.pieces()
    return sum(km.P_HIT[n] for n in km.MULT
               if km.hits_to_kill(pieces[n], damage, pen, mult=km.MULT[n]) == 1)


def report_ttk(spread: dict):
    print("## On the pooled spread: " + ", ".join(f"{n} {spread[n]:.1%}" for n in lr0.REGION_NAMES)
          + f"; head × {km.MULT['head']:.2f}, neck × {km.MULT['neck']:.2f}\n")

    def table():
        rows = []
        for kit_name, kit in KITS:
            row = [kit_name, f"{kit.kg():.1f}"]
            for _, damage, pen, ticks in ROUNDS:
                e = km.expected_htk(kit, damage, pen)
                row.append(f"{e:.2f} · {(e - 1) * ticks / TICK_RATE:.2f} s")
            rows.append(row)
        return rows

    print("### Expected hits to kill · time to kill, every round a hit (Monte Carlo, 20 000 lives, seed 7)\n")
    lr0.md(["Armour", "kg", *[n for n, *_ in ROUNDS]], with_spread(spread, table))

    default = km.ArmourKit("standard", "none")
    rifle = with_spread(spread, lambda: km.expected_htk(default, 20.0, 1.0))
    marks = with_spread(spread, lambda: km.expected_htk(default, 60.0, 3.0))
    t_rifle, t_dmr = (TODAY["rifle"][0] - 1) * 6 / TICK_RATE, (TODAY["dmr"][0] - 1) * 30 / TICK_RATE
    v_rifle, v_marks = (rifle - 1) * 6 / TICK_RATE, (marks - 1) * 30 / TICK_RATE
    print("### Against what the rifle and the DMR took before v2, on the default kit (D73 (a))\n")
    lr0.md(["", "Before v2", "Built", "Change", "D73 (a)"], [
        ("default build vs today's rifle", f"{TODAY['rifle'][0]} hits · {t_rifle:.3f} s",
         f"{rifle:.2f} hits · {v_rifle:.3f} s", f"{(v_rifle / t_rifle - 1):+.1%}", "±10 %"),
        ("marksman build vs today's DMR", f"{TODAY['dmr'][0]} hits · {t_dmr:.3f} s",
         f"{marks:.2f} hits · {v_marks:.3f} s", f"{(v_marks / t_dmr - 1):+.1%}", "±15 %"),
    ])

    print("### The .50's lethality: the chance one hit kills, by kit\n")
    rows = []
    for kit_name, kit in KITS:
        rows.append((kit_name, *(f"{with_spread(spread, lambda: one_hit_kill(kit, d, 5.0)):.1%}" for d in (110.0, 95.0)),
                     f"{with_spread(spread, lambda: one_hit_kill(kit, 60.0, 3.0)):.1%}"))
    lr0.md(["Armour", ".50 at 110", ".50 at 95", ".308 (60)"], rows)


def main(argv: list):
    rounds_only = "--rounds-only" in argv
    argv = [a for a in argv if a != "--rounds-only"]
    where = "the commit these rounds were run on" if rounds_only else "LR9"
    sets = [(argv[0] if argv else "build/lr10", f"HTN bots, role kits ({where})")]
    if len(argv) > 1:
        sets.append((argv[1], f"legacy bots, default kits ({where})"))
    print(f"<!-- generated by docs/loadout-v2/lr10_measure.py from {' '.join(d for d, _ in sets)} -->\n")
    pooled = []
    for out_dir, name in sets:
        pooled += report_set(name, read_set(out_dir))
    if rounds_only:
        return
    spread, _, total = lr0.shares(pooled, lr0.region_bones)
    print(f"Pooled: {total} unit 5.56 hits.\n")
    report_ttk(spread)


if __name__ == "__main__":
    main(sys.argv[1:])
