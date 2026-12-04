#!/usr/bin/env python3
"""Two sets of bot-only rounds against each other (docs/ENGAGEMENT.md §5 E5, E8).

    python3 docs/engagement/compare.py "a/trace-*.jsonl" "b/trace-*.jsonl"

Each set's rounds are read as baseline.py reads them (the first round of each
trace). For each measure, the mean and range of each set and a two-sided
permutation test of the difference of the means: every way of splitting the
pooled rounds into two sets of the same sizes (or 200,000 random ones, past that),
and the share of them whose difference is at least as large as the one observed.
Standard library only.
"""

import glob
import itertools
import random
import statistics
import sys

import baseline

MEASURES = [
    ("nodes captured", lambda r: r["nodes captured"]),
    ("node-time share", lambda r: r["node-time share"]),
    ("ground players killed per unit lost", lambda r: baseline.ratio(r["ground players killed"],
                                                                     r["strategist units lost"])),
    ("ground players killed", lambda r: r["ground players killed"]),
    ("strategist units lost", lambda r: r["strategist units lost"]),
    ("seconds", lambda r: r["seconds"]),
    ("infantry trained", lambda r: r["infantry trained"]),
    ("assaults by two squads or more (E5)", lambda r: r["assaults by two squads or more (E5)"]),
    ("... from two axes or more (E5)", lambda r: r["... from two axes or more (E5)"]),
]

EXACT_UP_TO = 200_000


def rounds(pattern):
    found = []
    for path in sorted(glob.glob(pattern)):
        header, events = baseline.read(path)
        if header is None or not header["name"].startswith(baseline.BOT_ROUNDS):
            continue
        found.append(baseline.round_measures(*baseline.round_window(events)))
    return found


def permutation(a, b):
    pooled = a + b
    observed = abs(statistics.mean(a) - statistics.mean(b))
    total = sum(pooled)
    n = len(a)
    splits = 0
    extreme = 0
    count = 1
    for k in range(n):
        count = count * (len(pooled) - k) // (k + 1)
    if count <= EXACT_UP_TO:
        for chosen in itertools.combinations(range(len(pooled)), n):
            left = sum(pooled[i] for i in chosen)
            difference = abs(left / n - (total - left) / (len(pooled) - n))
            extreme += difference >= observed - 1e-12
            splits += 1
    else:
        rng = random.Random(1)
        for _ in range(EXACT_UP_TO):
            shuffled = rng.sample(pooled, len(pooled))
            difference = abs(statistics.mean(shuffled[:n]) - statistics.mean(shuffled[n:]))
            extreme += difference >= observed - 1e-12
            splits += 1
    return extreme / splits


def main(first, second):
    a_rounds, b_rounds = rounds(first), rounds(second)
    print(f"{len(a_rounds)} rounds: {first}\n{len(b_rounds)} rounds: {second}\n")
    print(f"{'':40}{'first, mean (range)':>26}{'second, mean (range)':>26}{'p':>8}")
    for name, value in MEASURES:
        a = [value(r) for r in a_rounds]
        b = [value(r) for r in b_rounds]
        a = [v for v in a if v is not None]
        b = [v for v in b if v is not None]
        if not a or not b:
            continue
        print(f"{name:40}{baseline.spread(a):>26}{baseline.spread(b):>26}{permutation(a, b):>8.3f}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
