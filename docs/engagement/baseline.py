#!/usr/bin/env python3
"""The engagement pacing's measures, read off playtest traces (docs/ENGAGEMENT.md §5 E0).

    python3 docs/engagement/baseline.py build/playtest/trace-*.jsonl

Traces are grouped by the scenario their header names. The bot-only rounds
(docs/engagement/bot_rounds.json) get T8's table (docs/TACTICS.md §6, T8) and the
new measures, a column per round; every other scenario gets the new measures, a
column per seed. Standard library only. Every number in ENGAGEMENT.md's baseline
comes from this script.

Definitions, where a count needs one:
- A round runs from its first round_start to its first round_end, or the trace's
  end; events outside that window are not counted (a reset after an early end
  starts another round in the same trace).
- Ground players killed: kill records whose victim is a peer.
- Node-time share: seconds the strategist held each node, summed over the map's
  nodes, over (nodes x the round's seconds). Every node starts neutral.
- First strike to capture: a squad_task with goal 4 (strike) whose point is within
  12 m of a node the strategist does not hold opens a strike on that node, unless
  one is open; the strategist's next capture of it closes it. Open at the round's
  end is "never".
- Per life and per unit: the last fire_taken record of each (peer, life) and the
  last unit_fire and cover_rhythm records of each unit, as the harness's pacing.*
  summary.
- An assault (E5): the strikes (squad_task goal 4) within 12 m of one node on one
  tick, whoever holds it; fire teams strike on one decision, and no two assaults go
  at one node. A strike's axis is the bearing from the node's centre to its point,
  for a point at least 1 m off the centre (a team's attack point is moved towards
  its own axis); a point nearer the centre has none. Two axes are distinct when they
  are at least 15 degrees apart, half of AxisSpreadDegrees.
"""

import glob
import json
import math
import statistics
import sys
from collections import defaultdict

TICK_RATE = 60
BOT_ROUNDS = "engagement pacing bot-only rounds"

# The greybox's resource nodes (Scenes/Test.tscn): x, z.
NODES = [(-30.0, -15.0), (0.0, -35.0), (-25.0, -100.0)]
STRIKE_REACH_METERS = 12.0
AXIS_MIN_OFFSET_METERS = 1.0
AXIS_APART_DEGREES = 15.0

# UnitCatalog ids (Scripts/Rts/UnitCatalog.cs).
TIER_NAMES = {0: "infantry", 1: "technical", 2: "tank", 3: "builder", 4: "truck", 5: "sniper",
              6: "gunner", 7: "dropship", 8: "drone", 9: "operative"}
RIFLEMAN = 0
GUNNER = 6

TECHNICAL = 1
TANK = 2

# OwnerId (Scripts/Sim/OwnerId.cs): a barracks defence's id is -(65536 + its index), one of
# SimConfig.MaxDefenses (16). A unit's damage names no weapon, so a hit's source is its
# attacker: a technical's mounted gun or a barracks defence, the guns E-D8 asks about.
DEFENSE_BASE = 65536
MAX_DEFENSES = 16

# NodeHolder: 0 neutral, 1 ground force, 2 strategist.
STRATEGIST = 2
STRIKE = 4
GROUND_ELIMINATED = 1


def read(path):
    header, events = None, []
    with open(path, encoding="utf-8-sig") as trace:
        for line in trace:
            try:
                record = json.loads(line)
            except json.JSONDecodeError:
                # A trace still being written ends in a partial line.
                print(f"{path}: stopped at a line that does not parse", file=sys.stderr)
                break
            if record.get("kind") == "scenario" and header is None:
                header = record
            elif record.get("kind") == "event":
                events.append(record)
    return header, events


def round_window(events):
    """The events of the trace's first round, and its start and end ticks."""
    start = next((e["t"] for e in events if e["event"] == "round_start"), 0)
    end_record = next((e for e in events if e["event"] == "round_end" and e["t"] >= start), None)
    end = end_record["t"] if end_record else (events[-1]["t"] if events else start)
    inside = [e for e in events if start <= e["t"] <= end and e["event"] != "round_start"]
    return inside, start, end, end_record


def node_of(x, z, reach):
    for index, (nx, nz) in enumerate(NODES):
        if (x - nx) ** 2 + (z - nz) ** 2 <= reach * reach:
            return index
    return None


def assaults(events):
    """Each assault on a node (E5): its node, its tick, and its strikes' axes in degrees (None for none)."""
    groups = defaultdict(list)
    for e in events:
        if e["event"] != "squad_task" or e["goal"] != STRIKE:
            continue
        node = node_of(e["x"], e["z"], STRIKE_REACH_METERS)
        if node is None:
            continue
        dx, dz = e["x"] - NODES[node][0], e["z"] - NODES[node][1]
        axis = math.degrees(math.atan2(dx, dz)) if math.hypot(dx, dz) >= AXIS_MIN_OFFSET_METERS else None
        groups[(e["t"], node)].append(axis)
    return [(node, t, axes) for (t, node), axes in sorted(groups.items())]


def distinct_axes(axes):
    """How many of the bearings are at least AXIS_APART_DEGREES from each other, greedily round the circle."""
    kept = []
    for axis in sorted(a for a in axes if a is not None):
        if all(abs((axis - k + 180.0) % 360.0 - 180.0) >= AXIS_APART_DEGREES for k in kept):
            kept.append(axis)
    return len(kept)


def last_lives(events):
    last = {}
    for e in events:
        if e["event"] == "fire_taken":
            last[(e["peer"], e["life"])] = e
    return list(last.values())


def last_units(events):
    last = {}
    for e in events:
        if e["event"] == "unit_fire":
            last[e["unit"]] = e
    return list(last.values())


def last_suppressed(events):
    last = {}
    for e in events:
        if e["event"] == "ground_suppressed":
            last[(e["peer"], e["life"])] = e
    return list(last.values())


def last_rhythms(events):
    last = {}
    for e in events:
        if e["event"] == "cover_rhythm":
            last[e["unit"]] = e
    return list(last.values())


def ratio(top, bottom):
    return top / bottom if bottom else None


def pacing_measures(events):
    """The E0 counters' measures over one round or one seed."""
    lives = last_lives(events)
    suppressed = last_suppressed(events)
    strategist_hits = [e for e in events if e["event"] == "damage" and e["victim"] > 0 and e["attacker"] < 0]
    built = {e["unit"]: e["tier"] for e in events if e["event"] == "unit_built"}
    defence_hits = sum(1 for e in strategist_hits if DEFENSE_BASE <= -e["attacker"] < DEFENSE_BASE + MAX_DEFENSES)
    units = last_units(events)
    riflemen = [u for u in units if u["tier"] == RIFLEMAN]
    dead = [u for u in units if u["end"] > 0]
    dead_riflemen = [u for u in dead if u["tier"] == RIFLEMAN]
    dead_gunners = [u for u in dead if u["tier"] == GUNNER]
    hits = sum(l["hits"] for l in lives)
    near = sum(l["near_misses"] for l in lives)
    rounds_at = sum(l["rounds_at"] for l in lives)
    to_hit = [l["seen_to_hit"] for l in lives if l["seen_to_hit"] >= 0]
    to_round = [l["seen_to_round"] for l in lives if l["seen_to_round"] >= 0]
    rates = [u["rounds_fired"] / u["trigger_seconds"] for u in riflemen if u["trigger_seconds"] > 0]
    spacing = [e for e in events if e["event"] == "squad_spacing"]
    first = [e for e in spacing if e["first"] == 1]
    nearest = [e["nearest"] for e in spacing if e["nearest"] >= 0]
    first_nearest = [e["nearest"] for e in first if e["nearest"] >= 0]
    engaged = sum(u["engaged_seconds"] for u in riflemen)
    volleys = [e for e in events if e["event"] == "grenade_volley"]
    unit_throws = [e for e in events if e["event"] == "grenade_thrown" and e["thrower"] < 0]
    gaps = [(b["t"] - a["t"]) / TICK_RATE for a, b in zip(unit_throws, unit_throws[1:])]
    own_gaps = []
    for thrower in {e["thrower"] for e in unit_throws}:
        own = [e["t"] for e in unit_throws if e["thrower"] == thrower]
        own_gaps += [(b - a) / TICK_RATE for a, b in zip(own, own[1:])]
    tokens = [e for e in events if e["event"] == "hit_token"]
    covers = [e for e in events if e["event"] == "drill_cover"]
    given = [e for e in tokens if e["act"] == 1]
    rhythms = last_rhythms(events)
    rhythm = sum(r["rhythm_seconds"] for r in rhythms)
    dries = [e for e in events if e["event"] == "unit_dry"]
    refills = [e for e in events if e["event"] == "squad_refill"]
    return {
        "lives under unit fire": len(lives),
        "unit hits": hits,
        "unit near misses": near,
        "unit rounds fired at them": rounds_at,
        "hits per round at them": ratio(hits, rounds_at),
        "near misses per hit": ratio(near, hits),
        "hit tokens given (E2)": len(given),
        "most units holding a token on one player (E2)": max((e["holders"] for e in tokens), default=0),
        "wait before a token, mean s (E2)": statistics.mean(e["waited"] for e in given) if given else None,
        "bullet hits from a unit without a token on the player (E2)": (sum(1 for e in tokens if e["act"] == 2)
                                                                        if tokens else None),
        "most units with a line to one player": max((l["most_lines"] for l in lives), default=0),
        "seen to first round, median s": statistics.median(to_round) if to_round else None,
        "seen to first round, min s": min(to_round) if to_round else None,
        "seen to first hit, median s": statistics.median(to_hit) if to_hit else None,
        "seen to first hit, min s": min(to_hit) if to_hit else None,
        "riflemen's rate, all rounds / all trigger s": ratio(sum(u["rounds_fired"] for u in riflemen),
                                                            sum(u["trigger_seconds"] for u in riflemen)),
        "riflemen's rate, mean of each": statistics.mean(rates) if rates else None,
        "riflemen crouched, share of engaged s": ratio(sum(u["crouched_seconds"] for u in riflemen), engaged),
        "riflemen in cover, share of engaged s": ratio(sum(u["cover_seconds"] for u in riflemen), engaged),
        "riflemen engaged, s": engaged,
        "riflemen in the cover rhythm, share of engaged s (E6)": ratio(
            sum(r["rhythm_seconds"] for r in rhythms if r["tier"] == RIFLEMAN), engaged),
        "units in the cover rhythm, s (E6)": rhythm,
        "units in the cover rhythm, crouched share (E6)": ratio(sum(r["crouched_seconds"] for r in rhythms), rhythm),
        "plans that left their task while down (E6)": sum(r["left_down"] for r in rhythms),
        "units died": len(dead),
        "rounds per life, riflemen who died, mean": (statistics.mean(u["rounds_fired"] for u in dead_riflemen)
                                                     if dead_riflemen else None),
        "rounds per life, riflemen who died, max": max((u["rounds_fired"] for u in dead_riflemen), default=None),
        "riflemen's lives at 90 rounds or more (E7)": sum(1 for u in riflemen if u["rounds_fired"] >= 90),
        "riflemen's lives at 120 rounds or more (E7)": sum(1 for u in riflemen if u["rounds_fired"] >= 120),
        "riflemen's lives at 150 rounds or more (E7)": sum(1 for u in riflemen if u["rounds_fired"] >= 150),
        "rounds per life, heavy gunners who died, mean (E7)": (statistics.mean(u["rounds_fired"] for u in dead_gunners)
                                                               if dead_gunners else None),
        "rounds per life, heavy gunners who died, max (E7)": max((u["rounds_fired"] for u in dead_gunners),
                                                                 default=None),
        "dry at death": sum(1 for u in dead if u["end"] == 2),
        "units run dry (E7)": len(dries),
        "units run dry, their full load, most (E7)": max((e["full"] for e in dries), default=None),
        "squads sent back to fill up (E7)": len(refills),
        "squads sent back to fill up, a member dry (E7)": sum(1 for e in refills if e["dry"] > 0),
        "squads sent back to fill up, half or more dry (E7)": sum(1 for e in refills
                                                                  if e["members"] > 0 and 2 * e["dry"] >= e["members"]),
        "squads sent back to fill up, dry share of members, mean (E7)": (
            statistics.mean(e["dry"] / e["members"] for e in refills if e["members"] > 0)
            if any(e["members"] > 0 for e in refills) else None),
        "ammunition-only trips": sum(1 for e in events if e["event"] == "ammo_trip"),
        "ground bots' seconds suppressed (E8)": sum(e["suppressed_seconds"] for e in suppressed),
        "ground bots' seconds ducking (E8)": sum(e["ducking_seconds"] for e in suppressed),
        "seconds suppressed per life under unit fire (E8)": ratio(sum(e["suppressed_seconds"] for e in suppressed),
                                                                  len(lives)),
        "strategist hits on players (E8)": len(strategist_hits),
        "... from a technical (E8)": sum(1 for e in strategist_hits if built.get(-e["attacker"]) == TECHNICAL),
        "... from a barracks defence (E8)": defence_hits,
        "... from a tank (E8)": sum(1 for e in strategist_hits if built.get(-e["attacker"]) == TANK),
        "grenade volleys (a record per grenade from the 2nd)": len(volleys),
        "grenade volleys, most grenades in one": max((v["grenades"] for v in volleys), default=0),
        "unit grenades thrown": len(unit_throws),
        "unit grenades, shortest gap between two, s (E3)": min(gaps, default=None),
        "unit grenades, shortest gap between one unit's two, s (E3)": min(own_gaps, default=None),
        "squad first contacts": len(first),
        "largest group within 5 m at first contact, max": max((e["largest_group"] for e in first), default=None),
        "largest group within 5 m at first contact, mean": (statistics.mean(e["largest_group"] for e in first)
                                                            if first else None),
        "first contacts with a group over 3": sum(1 for e in first if e["largest_group"] > 3),
        "nearest squad-mate at first contact, mean m": statistics.mean(first_nearest) if first_nearest else None,
        "nearest squad-mate while engaged, mean m (each second)": statistics.mean(nearest) if nearest else None,
        "nearest squad-mate at first contact, min m (E4)": min(first_nearest, default=None),
        "drill bounds with holders (E4)": len(covers),
        "drill bounds, most holders firing beyond half (E4)": max((e["over"] for e in covers), default=None),
        "drill bounds, holders firing / holders (E4)": ratio(sum(e["fired"] for e in covers),
                                                             sum(e["holders"] for e in covers)),
    }


def round_measures(events, start, end, end_record):
    """T8's table (docs/TACTICS.md §6, T8) for one bot-only round."""
    seconds = (end - start) / TICK_RATE
    built = [e for e in events if e["event"] == "unit_built"]
    lost = [e for e in events if e["event"] == "unit_lost"]
    killed = sum(1 for e in events if e["event"] == "kill" and e["victim"] > 0)

    holder = [0] * len(NODES)
    since = [start] * len(NODES)
    held = [0.0] * len(NODES)
    captures = 0
    strikes_open = {}
    strike_to_capture = []
    never = 0
    for e in events:
        if e["event"] == "node_captured":
            node = node_of(e["x"], e["z"], 1.0)
            if node is None:
                continue
            if holder[node] == STRATEGIST:
                held[node] += (e["t"] - since[node]) / TICK_RATE
            holder[node] = e["owner"]
            since[node] = e["t"]
            if e["owner"] == STRATEGIST:
                captures += 1
                if node in strikes_open:
                    strike_to_capture.append((e["t"] - strikes_open.pop(node)) / TICK_RATE)
        elif e["event"] == "squad_task" and e["goal"] == STRIKE:
            node = node_of(e["x"], e["z"], STRIKE_REACH_METERS)
            if node is not None and holder[node] != STRATEGIST and node not in strikes_open:
                strikes_open[node] = e["t"]
    for node in range(len(NODES)):
        if holder[node] == STRATEGIST:
            held[node] += (end - since[node]) / TICK_RATE
    never += len(strikes_open)

    thrown = [e for e in events if e["event"] == "grenade_thrown" and e["thrower"] < 0]
    teamed = [a for a in assaults(events) if len(a[2]) >= 2]
    return {
        "seconds": seconds,
        "strategist won inside the time": bool(end_record and end_record["outcome"] == GROUND_ELIMINATED),
        "ground players killed": killed,
        "strategist units lost": len(lost),
        "lost by tier": {TIER_NAMES.get(t, t): sum(1 for e in lost if e["tier"] == t)
                         for t in sorted({e["tier"] for e in lost})},
        "infantry trained": sum(1 for e in built if e["tier"] == RIFLEMAN),
        "gunners trained": sum(1 for e in built if e["tier"] == 6),
        "snipers trained": sum(1 for e in built if e["tier"] == 5),
        "node-time share": sum(held) / (len(NODES) * seconds) if seconds else 0.0,
        "nodes captured": captures,
        "strike to capture s": strike_to_capture,
        "strikes never captured": never,
        "unit grenades at hidden": sum(1 for e in thrown if e["hidden"] == 1),
        "unit grenades at seen": sum(1 for e in thrown if e["hidden"] == 0),
        "assaults on a node (E5)": len(assaults(events)),
        "assaults by two squads or more (E5)": len(teamed),
        "... from two axes or more (E5)": sum(1 for a in teamed if distinct_axes(a[2]) >= 2),
        "... from as many axes as squads (E5)": sum(1 for a in teamed if distinct_axes(a[2]) == len(a[2])),
    }


def show(value):
    if value is None:
        return "-"
    if isinstance(value, bool):
        return "yes" if value else "no"
    if isinstance(value, float):
        return f"{value:.3g}" if abs(value) < 10 else f"{value:.1f}"
    return str(value)


def spread(values):
    values = [v for v in values if v is not None]
    if not values:
        return "-"
    if all(isinstance(v, bool) for v in values):
        return f"{sum(values)} of {len(values)}"
    return f"{show(statistics.mean(values))} ({show(min(values))}-{show(max(values))})"


def table(title, columns, rows):
    print(f"\n{title}")
    width = max(len(r) for r in rows) + 2
    print("".ljust(width) + "".join(str(c).rjust(9) for c in columns) + "   mean (range)")
    for name, values in rows.items():
        print(name.ljust(width) + "".join(show(v).rjust(9) for v in values) + "   " + spread(values))


def main(paths):
    by_scenario = defaultdict(list)
    for path in paths:
        header, events = read(path)
        if header is None:
            continue
        by_scenario[header["name"]].append((header, events))

    for name, runs in sorted(by_scenario.items()):
        runs.sort(key=lambda run: run[0]["seed"])
        seeds = [h["seed"] for h, _ in runs]
        header = runs[0][0]
        print(f"\n=== {name}")
        print(f"    seeds {seeds}; bot ai {header.get('bot_ai')}, unit autonomy {header.get('unit_autonomy')}, "
              f"unit pacing {header.get('unit_pacing')}")

        windows = [round_window(events) for _, events in runs]
        if name.startswith(BOT_ROUNDS):
            rounds = [round_measures(*w) for w in windows]
            rows = {}
            for key in rounds[0]:
                if key in ("lost by tier", "strike to capture s"):
                    continue
                rows[key] = [r[key] for r in rounds]
            table("T8's measures, a column per round", seeds, rows)
            tiers = sorted({t for r in rounds for t in r["lost by tier"]})
            for tier in tiers:
                values = [r["lost by tier"].get(tier, 0) for r in rounds]
                print(f"  lost, {tier}: " + " ".join(str(v) for v in values) + f"   mean {statistics.mean(values):.2f}")
            killed = sum(r["ground players killed"] for r in rounds)
            lost = sum(r["strategist units lost"] for r in rounds)
            print(f"  ground players killed per unit lost, all rounds: {killed} / {lost} = {show(ratio(killed, lost))}")
            pooled = sorted(s for r in rounds for s in r["strike to capture s"])
            never = sum(r["strikes never captured"] for r in rounds)
            if pooled:
                print(f"  first strike to capture, pooled: median {statistics.median(pooled):.0f} s "
                      f"({pooled[0]:.0f}-{pooled[-1]:.0f}); {len(pooled)} captured, {never} never")
            wins = [r["seconds"] for r in rounds if r["strategist won inside the time"]]
            print(f"  strategist wins inside the time: {len(wins)} of {len(rounds)}"
                  + (f", at {min(wins):.0f}-{max(wins):.0f} s" if wins else ""))

        measures = [pacing_measures(w[0]) for w in windows]
        rows = {key: [m[key] for m in measures] for key in measures[0]}
        table("The engagement pacing's counters (E0)", seeds, rows)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    files = [f for pattern in sys.argv[1:] for f in sorted(glob.glob(pattern))]
    if not files:
        sys.exit("no trace matches")
    main(files)
