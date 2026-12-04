#!/usr/bin/env python3
"""The numbers in docs/ENGAGEMENT.md, from the rules they mirror.

    python3 docs/engagement/fire_model.py

Mirrors, engine-free:
  - Spread.Apply: a direction uniform over the spherical cap of the unit's cone
    (Scripts/Sim/Spread.cs), about the aim point.
  - UnitManager.ServerFire: the muzzle at the unit's eye (1.5 m, Units/infantry.tres),
    aimed at the target's Hitbox.Center; a target standing still, so no lead.
  - The player's hitbox: Godot's CapsuleShape3D defaults (radius 0.5 m, height 2 m;
    Scenes/fps_controller.tscn sets neither), so the capsule's axis runs 0.5-1.5 m.
  - The rifle (Weapons/rifle/rifle.tres): 600 rpm, 30-round magazine, 2.2 s reload; an
    empty magazine reloads itself on the next pull (WeaponSim.Step).
  - FireDiscipline (Scripts/Sim/FireDiscipline.cs): bursts with a pause between, and the
    reload inside a pause. Its tests step the same rule against WeaponSim and find 2.72
    rounds/s for bursts of 3-5 and pauses of 0.7-1.3 s; this prints 2.74 for their means.
  - Hits to kill: 4.954, LR0's expected 5.56 hits on the default kit
    (docs/loadout-v2/lr0-result.md).

Seeded, so every run prints the same tables. Monte Carlo error at 200 000 samples is
under 0.005 on every probability printed.
"""
import math
import random

SAMPLES = 200_000
EYE = 1.5                      # unit muzzle height [m]
CAP_R, CAP_LO, CAP_HI = 0.5, 0.5, 1.5
CHEST = 1.0                    # Hitbox.Center height [m]
EAR = 1.6                      # a standing player's ear, for near-miss shares [m]
NEAR_MISS = 1.5                # NearMiss.Meters
FLYBY = 4.0                    # Flyby.RadiusOf(Bullet)
HTK = 4.954
RPM, MAG, RELOAD = 600.0, 30, 2.2
RANGES = (10, 15, 20, 30, 40)


def _basis(fx, fy, fz):
    rx, ry, rz = -fz, 0.0, fx                      # forward x up
    n = math.hypot(rx, rz)
    rx, rz = rx / n, rz / n
    ux, uy, uz = ry * fz - rz * fy, rz * fx - rx * fz, rx * fy - ry * fx
    return (rx, ry, rz), (ux, uy, uz)


def shoot(d, cone_deg, rng, aim_y=CHEST, aim_z=0.0):
    """One round at a player d metres away.

    Returns (hit, short, axis, ear): whether it strikes the capsule; whether it met the
    ground before the player's distance (it stops there: no near miss and nothing heard);
    how far from the capsule's axis it passes (NearMiss's measure); and how far from the
    ear (Flyby's). Measured where the round crosses the plane of the body, which for a
    shot this close to level is where it passes nearest."""
    fx, fy, fz = d, aim_y - EYE, aim_z
    n = math.sqrt(fx * fx + fy * fy + fz * fz)
    fx, fy, fz = fx / n, fy / n, fz / n
    (rx, ry, rz), (ux, uy, uz) = _basis(fx, fy, fz)
    cc = math.cos(math.radians(cone_deg))
    ct = 1.0 - rng.random() * (1.0 - cc)
    st = math.sqrt(max(0.0, 1.0 - ct * ct))
    ph = rng.random() * 2.0 * math.pi
    dx = fx * ct + st * (rx * math.cos(ph) + ux * math.sin(ph))
    dy = fy * ct + st * (ry * math.cos(ph) + uy * math.sin(ph))
    dz = fz * ct + st * (rz * math.cos(ph) + uz * math.sin(ph))
    t = d / dx
    y, z = EYE + dy * t, dz * t
    if y < 0.0:
        return False, True, float("inf"), float("inf")
    yc = min(max(y, CAP_LO), CAP_HI)
    axis = math.hypot(y - yc, z)
    return axis <= CAP_R, False, axis, math.hypot(y - EAR, z)


def p_hit(d, cone_deg, seed=1):
    rng = random.Random(seed)
    return sum(shoot(d, cone_deg, rng)[0] for _ in range(SAMPLES)) / SAMPLES


def rate(burst_rounds=None, pause_s=0.0):
    """Sustained rounds a second: full auto when burst_rounds is None.

    In bursts the reload falls inside the pause after the magazine's last burst
    (FireDiscipline: a pause reloads a magazine short of the shortest burst), so a magazine
    costs its bursts and pauses and only the part of the reload the pause does not cover."""
    interval = 60.0 / RPM
    if burst_rounds is None:
        return MAG / ((MAG - 1) * interval + RELOAD)
    burst_s = (burst_rounds - 1) * interval
    bursts = MAG / burst_rounds
    return MAG / (bursts * (burst_s + pause_s) + max(0.0, RELOAD - pause_s))


def ttk(shooters, rounds_per_s, p):
    return HTK / (shooters * rounds_per_s * p)


def miss_model(d, cone_deg, inner, outer, floor, guard, drift=0.0, burst=(3, 5), seed=2):
    """The proposed miss for a shooter without a hit token (ENGAGEMENT.md §4.2).

    Aim at the chest moved by an offset uniform over an annulus [inner, outer] in the plane
    across the line of fire, never lower than `floor` above the ground (an offset that would
    be is a strike by the feet, where it is seen); then the unit's cone; then, with the
    guard, a round that would still strike the target is deflected to just outside the
    capsule (the engine's analytic test, no ray). Returns (P(hit), and of all rounds: within
    NearMiss.Meters of the axis, heard, stopped short).

    With no drift every round's offset is drawn afresh. With a drift (MissRing.Next), the
    offset is drawn once a burst of `burst` rounds, and each round after the first moves it
    by a step uniform over a disc of radius `drift` (Spread.Disc), put back onto the ring
    along its bearing when it leaves it (MissRing.IntoRing).

    Rounds fly straight here. The engine's fall (a rifle round drops about 7 cm by 39 m) is
    met by its guard raising the capsule's top by the fall (MissRing.Guarded): a round that
    would have dropped onto the head is turned to pass 0.7 m from the axis instead, a near
    miss and heard either way, so the shares below are the same."""
    rng = random.Random(seed)
    hits = near = heard = short = 0
    left = 0
    oy = oz = 0.0
    for _ in range(SAMPLES):
        if drift <= 0.0 or left == 0:
            r = math.sqrt(inner * inner + rng.random() * (outer * outer - inner * inner))
            a = rng.random() * 2.0 * math.pi
            oz, oy = r * math.cos(a), r * math.sin(a)
            left = rng.randint(*burst) if drift > 0.0 else 1
        else:
            step = drift * math.sqrt(rng.random())
            a = rng.random() * 2.0 * math.pi
            oz, oy = oz + step * math.cos(a), oy + step * math.sin(a)
            r = math.hypot(oz, oy)
            k = min(max(r, inner), outer) / r
            oz, oy = oz * k, oy * k
        left -= 1
        y = max(CHEST + oy, floor)
        z = oz
        hit, stopped, axis, ear = shoot(d, cone_deg, rng, aim_y=y, aim_z=z)
        if hit and guard:
            hit, axis, ear = False, CAP_R + 0.2, min(ear, 1.0)
        hits += hit
        short += stopped
        near += (not hit) and axis <= NEAR_MISS
        heard += (not hit) and ear <= FLYBY
    return hits / SAMPLES, near / SAMPLES, heard / SAMPLES, short / SAMPLES


def today_misses(d, cone_deg, seed=3):
    """Today's shot at the chest: P(hit), and of all rounds: near, heard, stopped short."""
    rng = random.Random(seed)
    hits = near = heard = short = 0
    for _ in range(SAMPLES):
        hit, stopped, axis, ear = shoot(d, cone_deg, rng)
        hits += hit
        short += stopped
        near += (not hit) and axis <= NEAR_MISS
        heard += (not hit) and ear <= FLYBY
    return hits / SAMPLES, near / SAMPLES, heard / SAMPLES, short / SAMPLES


def table(headers, rows):
    out = ["| " + " | ".join(headers) + " |", "|" + "---|" * len(headers)]
    out += ["| " + " | ".join(str(c) for c in row) + " |" for row in rows]
    return "\n".join(out)


def main():
    print("### P(hit): one round at a standing player, aimed at the chest\n")
    cones = (2.5, 3.0, 4.0, 5.0)
    p = {(c, d): p_hit(d, c) for c in cones for d in RANGES}
    print(table(["Cone (half-angle)"] + [f"{d} m" for d in RANGES],
                [[f"{c}°"] + [f"{p[(c, d)]:.2f}" for d in RANGES] for c in cones]))

    auto, burst = rate(), rate(4, 1.0)
    print("\n### Sustained rate of fire, rifleman\n")
    print(table(["Trigger", "Rounds/s"], [
        ["Full auto (today)", f"{auto:.2f}"],
        ["Bursts of 4, 1.0 s mean pause", f"{burst:.2f}"],
        ["Bursts of 3, 1.2 s mean pause", f"{rate(3, 1.2):.2f}"],
        ["Bursts of 4, 1.0 s crouched + 0.3 s rise (the cover rhythm)", f"{rate(4, 1.3):.2f}"],
    ]))

    print("\n### Seconds of exposure to kill a standing player, by shooters with a line to them\n")
    configs = [
        ("Today: full auto, 2.5°", auto, 2.5, None),
        ("Bursts, 2.5°", burst, 2.5, None),
        ("Bursts, 4°", burst, 4.0, None),
        ("Bursts, 2.5°, 2 hit tokens", burst, 2.5, 2),
        ("Bursts, 2.5°, 1 hit token", burst, 2.5, 1),
    ]
    rows = []
    for name, r, c, k in configs:
        row = [name]
        for d in (20, 30):
            for n in (1, 3, 6):
                shooters = min(n, k) if k else n
                row.append(f"{ttk(shooters, r, p[(c, d)]):.2f}")
        rows.append(row)
    print(table(["Model", "20 m ×1", "20 m ×3", "20 m ×6", "30 m ×1", "30 m ×3", "30 m ×6"], rows))

    print("\n### Seconds of continuous fire a load lasts, rifleman\n")
    loads = (210, 150, 120, 90)
    print(table(["MaxRounds", "Full auto", "Bursts of 4, 1.0 s"],
                [[m, f"{m / auto:.0f}", f"{m / burst:.0f}"] for m in loads]))

    print("\n### Where rounds go: today's shot against the proposed miss for a shooter without a hit token\n")
    print("Shares of all rounds fired. A near miss passes within NearMiss.Meters (1.5 m) of the capsule's axis;")
    print("heard is within Flyby's 4 m of the ear; short met the ground before the player's distance.\n")
    rows = []
    for d in (15, 30):
        h, n2, f2, s2 = today_misses(d, 2.5)
        rows.append([f"{d} m", "today: 2.5° at the chest", f"{h:.2f}", f"{n2:.2f}", f"{f2:.2f}", f"{s2:.2f}"])
        for guard, drift in ((False, 0.0), (True, 0.0), (True, 0.15)):
            h, n2, f2, s2 = miss_model(d, 2.5, 0.7, 1.6, 0.4, guard, drift)
            label = "miss ring 0.7–1.6 m, floor 0.4 m, 2.5°" + (", guarded" if guard else ", no guard")
            label += f", bursts of 3–5 walking {drift} m a round" if drift > 0.0 else ""
            rows.append([f"{d} m", label, f"{h:.2f}", f"{n2:.3f}", f"{f2:.2f}", f"{s2:.2f}"])
    print(table(["Range", "Shot", "Hit", "Near miss", "Heard", "Short"], rows))


if __name__ == "__main__":
    main()
