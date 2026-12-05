#!/usr/bin/env python3
"""Every number in docs/LOADOUT_V2.md, from one place.

Run `python3 docs/loadout-v2/kit_model.py` and each table in the plan is printed as
Markdown. The functions mirror the engine-free rules they extend, line for line,
so a table here is what the C# will compute once the parts tables are authored:

  speed_scale        Scripts/Sim/Loadout.cs        Loadout.SpeedScale
  absorb             Scripts/Sim/BodyArmour.cs     BodyArmour.Absorb   (+ penetration, LR-D9)
  hits_to_kill       Scripts/Sim/BodyArmour.cs     BodyArmour.HitsToKill
  heun_step          Scripts/Sim/Ballistics.cs     Ballistics.Step / Integrate
  constants          Scripts/Sim/SimConfig.cs      TickRate 60, ProjectileSubSteps 8, AirDensity 1.204

Everything else (part weights, penetration, regions, recoil) is the plan's proposal:
tuning knobs that will live in .tres files, not facts about the game today. The values
follow the sign-off in #111 (docs/LOADOUT_V2.md §3) and LR0's measured hit spread (§4.2).
Standard library only; deterministic (the Monte Carlo is seeded).
"""

from __future__ import annotations

import math
import random
from dataclasses import dataclass

# --- Scripts/Sim/SimConfig.cs -------------------------------------------------
TICK_RATE = 60
PROJECTILE_SUBSTEPS = 8
AIR_DENSITY = 1.204
GRAVITY = 9.81
MAX_HEALTH = 100

# --- Scripts/Sim/Loadout.cs ---------------------------------------------------
SPEED_PER_KG = 0.02
MIN_SPEED, MAX_SPEED = 0.70, 1.12
WALK, SPRINT = 5.0, 8.0          # authored state speeds [m/s] (docs/LOADOUT.md §2)
SLIDE_MIN = 6.0                  # a slide needs more than this [m/s]


def speed_scale(kg: float, ref_kg: float) -> float:
    return min(max(1.0 + SPEED_PER_KG * (ref_kg - kg), MIN_SPEED), MAX_SPEED)


def round_away(x: float) -> int:
    """MathF.Round(x, MidpointRounding.AwayFromZero)."""
    return int(math.floor(abs(x) + 0.5)) * (1 if x >= 0 else -1)


def round_even(x: float) -> int:
    """MathF.Round(x): banker's rounding, as Python's round()."""
    return int(round(x))


# =============================================================================
# 1. The primary: two platforms built from parts (LR-D2 .. LR-D6)
# =============================================================================

@dataclass(frozen=True)
class Receiver:
    key: str
    label: str
    mode: str            # select (semi or auto, chosen in game: LR-D26) | pump
    ticks: int           # ticks between shots at 60 Hz
    damage: float        # per round (per pellet for buckshot)
    pen: float           # penetration class (LR-D9); 0 for explosive rounds, which use the blast rule
    explosive: bool
    grams: float         # projectile mass
    radius_mm: float
    cd: float
    mv: float            # muzzle velocity with the standard barrel [m/s]
    kick_deg: float      # vertical recoil per shot, telescoping stock, standard barrel
    recovery_dps: float  # recoil recovery [deg/s] once the delay has passed
    kg: float            # receiver group (upper + lower or action)
    barrel_kg: float     # standard barrel; compact x0.67, marksman/long x1.45
    mags: tuple          # capacities: standard, extended, drum (rifle) | short, full tube (pump)
    mag_kg: tuple        # one loaded magazine / tube, same order
    pouch: tuple         # (rounds, kg) one rig slot of spare ammunition holds (pump: shell carrier)
    reload_s: float      # standard magazine (rifle) | one shell (pump)
    ads_add: float       # added to the aim time [s]


RIFLE = {
    "556": Receiver("556", "5.56 mm / .223", "select", 6, 20, 1.0, False, 4.0, 2.8, 0.295, 340,
                    0.30, 6.0, 1.7, 0.9, (30, 60, 200), (0.5, 1.0, 3.3), None, 2.2, 0.00),
    "300": Receiver("300", ".300", "select", 7, 26, 1.5, False, 8.1, 3.9, 0.340, 260,
                    0.42, 6.0, 1.7, 0.9, (30, 60, 200), (0.6, 1.2, 3.9), None, 2.2, 0.00),
    "308": Receiver("308", ".308", "select", 30, 60, 3.0, False, 9.5, 3.9, 0.270, 400,
                    1.60, 8.0, 2.1, 1.2, (10, 20, 50), (0.6, 1.1, 2.4), None, 2.4, 0.02),
    "50": Receiver("50", ".50", "select", 60, 110, 5.0, False, 42.0, 6.5, 0.250, 450,
                   4.50, 9.0, 5.2, 2.4, (5, 10, 20), (0.8, 1.4, 2.7), None, 3.2, 0.12),
}

PUMP = {
    "12ga": Receiver("12ga", "12 ga buckshot", "pump", 45, 12, 0.0, False, 3.5, 4.2, 0.47, 200,
                     3.0, 7.0, 1.6, 0.8, (5, 8), (0.38, 0.61), (6, 0.30), 0.45, 0.00),
    "hesh": Receiver("hesh", "2-bore HESH", "pump", 90, 150, 0.0, True, 230.0, 16.8, 0.60, 150,
                     7.0, 6.0, 3.4, 1.6, (1, 2), (0.60, 1.05), (2, 1.00), 1.25, 0.08),
}

# Barrel: muzzle-velocity factor, weight factor, recoil factor, aim time added, aimed cone [deg]
RIFLE_BARRELS = {
    "compact": (0.88, 0.67, 1.10, -0.02, 0.25),
    "standard": (1.00, 1.00, 1.00, 0.00, 0.10),
    "marksman": (1.10, 1.45, 0.92, 0.03, 0.03),
}
# Pump barrel: velocity factor, weight factor, recoil factor, aim time added, pattern half-angle [deg]
PUMP_BARRELS = {
    "compact": (0.90, 0.67, 1.10, -0.02, 3.0),
    "standard": (1.00, 1.00, 1.00, 0.00, 2.2),
    "long": (1.08, 1.45, 0.95, 0.03, 1.6),
}
# Stock: kg, recoil factor, aim time added, hip cone factor
RIFLE_STOCKS = {
    "none": (0.0, 1.60, -0.03, 1.30),
    "telescoping": (0.3, 1.00, 0.00, 1.00),
    "standard": (0.6, 0.85, 0.02, 1.10),
}
PUMP_STOCKS = {
    "full": (0.6, 1.00, 0.00, 1.00),
    "pistol grip": (0.2, 1.80, -0.06, 1.40),
}
# Optic: kg, magnification, aim time added, drawn as
OPTICS = {
    "iron": (0.0, 1.10, 0.00, "sights"),
    "reflex": (0.2, 1.25, 0.00, "sights"),
    "medium": (0.5, 2.50, 0.06, "sight picture"),
    "sniper": (0.6, 4.00, 0.14, "scope overlay"),
}
# The bipod is deferred past LR10 (D4): it is in the sketch, not in this plan's parts.
BASE_ADS_S = 0.18          # today's rifle (Weapons/rifle/rifle.tres AimSeconds)
HIP_CONE_DEG = 1.5         # telescoping stock; LR-D8
TUBE_KG_PER_SLOT = 0.0     # a pump's tube weight is in mag_kg
MAG_INDEX = {"standard": 0, "extended": 1, "drum": 2}
RELOAD_FACTOR = (1.0, 1.15, 1.6)


@dataclass(frozen=True)
class RifleConfig:
    receiver: str = "556"
    barrel: str = "standard"
    stock: str = "telescoping"
    optic: str = "reflex"
    magazine: str = "standard"

    @property
    def r(self) -> Receiver:
        return RIFLE[self.receiver]

    def kg(self) -> float:
        b = RIFLE_BARRELS[self.barrel]
        return (self.r.kg + self.r.barrel_kg * b[1] + RIFLE_STOCKS[self.stock][0] + OPTICS[self.optic][0]
                + self.r.mag_kg[MAG_INDEX[self.magazine]])

    def capacity(self) -> int:
        return self.r.mags[MAG_INDEX[self.magazine]]

    def pouch(self) -> tuple:
        """(rounds, kg) one spare magazine is; a drum takes two side-by-side chest slots (LR-D12)."""
        i = MAG_INDEX[self.magazine]
        return self.r.mags[i], self.r.mag_kg[i]

    def slots_per_mag(self) -> int:
        return 2 if self.magazine == "drum" else 1

    def mv(self) -> float:
        return self.r.mv * RIFLE_BARRELS[self.barrel][0]

    def kick(self) -> float:
        return self.r.kick_deg * RIFLE_STOCKS[self.stock][1] * RIFLE_BARRELS[self.barrel][2]

    def ads(self) -> float:
        return (BASE_ADS_S + self.r.ads_add + RIFLE_BARRELS[self.barrel][3] + RIFLE_STOCKS[self.stock][2]
                + OPTICS[self.optic][2])

    def reload_s(self) -> float:
        return self.r.reload_s * RELOAD_FACTOR[MAG_INDEX[self.magazine]]

    def rpm(self) -> float:
        return 60.0 * TICK_RATE / self.r.ticks

    def summary(self) -> str:
        return f"{self.r.label} · {self.barrel} · {self.stock} stock · {self.optic} · {self.capacity()}"


@dataclass(frozen=True)
class PumpConfig:
    receiver: str = "12ga"
    barrel: str = "standard"
    stock: str = "full"
    tube: str = "full"       # short | full; a compact barrel takes only the short tube (LR-D6)

    @property
    def r(self) -> Receiver:
        return PUMP[self.receiver]

    def valid(self) -> bool:
        return not (self.barrel == "compact" and self.tube == "full")

    def capacity(self) -> int:
        return self.r.mags[0 if self.tube == "short" else 1]

    def kg(self) -> float:
        b = PUMP_BARRELS[self.barrel]
        return (self.r.kg + self.r.barrel_kg * b[1] + PUMP_STOCKS[self.stock][0]
                + self.r.mag_kg[0 if self.tube == "short" else 1])

    def pouch(self) -> tuple:
        return self.r.pouch

    def slots_per_mag(self) -> int:
        return 1

    def mv(self) -> float:
        return self.r.mv * PUMP_BARRELS[self.barrel][0]

    def kick(self) -> float:
        return self.r.kick_deg * PUMP_STOCKS[self.stock][1] * PUMP_BARRELS[self.barrel][2]

    def ads(self) -> float:
        return BASE_ADS_S + 0.12 + self.r.ads_add + PUMP_BARRELS[self.barrel][3] + PUMP_STOCKS[self.stock][2]

    def rpm(self) -> float:
        return 60.0 * TICK_RATE / self.r.ticks

    def summary(self) -> str:
        return f"{self.r.label} · {self.barrel} barrel · {self.stock} · {self.capacity()}-round tube"


# =============================================================================
# 2. Armour: helmet, vest and four modules over six hit regions (LR-D7 .. LR-D10)
# =============================================================================

@dataclass(frozen=True)
class Piece:
    name: str
    region: str
    protection: float
    share: float
    points: int
    kg: float


VEST = {  # today's three (Scripts/Sim/BodyArmour.cs), with a protection class added
    "none": None,
    "light": Piece("light vest", "torso", 1, 0.35, 35, 3.0),
    "medium": Piece("medium vest", "torso", 2, 0.50, 60, 6.0),
    "heavy": Piece("heavy vest", "torso", 3, 0.65, 100, 10.0),
}
HELMET = {
    "none": None,
    "standard": Piece("standard helmet", "head", 1, 0.50, 30, 1.4),
    "heavy": Piece("heavy helmet", "head", 3, 0.70, 60, 3.0),
}
MODULES = {
    "neck": Piece("neck collar", "neck", 1, 0.40, 20, 0.6),
    "arms": Piece("arm guards (pair)", "arms", 1, 0.40, 30, 1.6),
    "groin": Piece("groin plate", "groin", 1, 0.40, 20, 0.8),
    "legs": Piece("thigh guards (pair)", "legs", 1, 0.40, 40, 2.4),
}

# Regions (LR-D8): the damage multiplier and the share of hits. The measured shares are
# LR0's: 4,407 unit 5.56 hits on players (infantry rifle and heavy gunner's LMG) over 20 HTN
# bot-only rounds, by the bone bands below (docs/loadout-v2/lr0_spread.py; counts 852 / 167 / 483 / 686 / 263 / 1956). Only the head and neck
# multiply: torso, arms, groin and legs stay at 1.0, so §4.3's vest table stands. The head
# multiplier is LR0's re-solve (#112, D2): the value whose expected default-kit 5.56 hits to
# kill over the measured spread is closest to 5.00, ties to the larger (see T7's last line).
REGIONS = [
    # name,   mult, measured share (LR0), assumed share (the plan before LR0)
    ("head", 2.15, 0.1933, 0.08),
    ("neck", 1.5, 0.0379, 0.03),
    ("torso", 1.0, 0.1096, 0.42),
    ("arms", 1.0, 0.1557, 0.12),
    ("groin", 1.0, 0.0597, 0.05),
    ("legs", 1.0, 0.4438, 0.30),
]
MULT = {r[0]: r[1] for r in REGIONS}
P_HIT = {r[0]: r[2] for r in REGIONS}
P_HIT_ASSUMED = {r[0]: r[3] for r in REGIONS}

# LR10's re-measure (docs/LOADOUT_V2.md §11.11): 4,370 unit 5.56 hits on players in 24 bot-only
# rounds of the built system — 12 with the HTN bots in their role kits, 12 with legacy bots —
# by the same bands (docs/loadout-v2/lr10_measure.py). Head × 2.15 gives the default kit 4.96
# expected 5.56 hits on it, inside D2's 5.0 ± 0.1, so the head multiplier and the game's spread
# (HitRegions.MeasuredSpread, LR0's) stand; T7 prints the 5.56 column on this spread beside them.
LR10_COUNTS = {"head": 734, "neck": 187, "torso": 482, "arms": 618, "groin": 278, "legs": 2071}
P_HIT_LR10 = {n: c / sum(LR10_COUNTS.values()) for n, c in LR10_COUNTS.items()}

# The bands a hit is read against (D9: from the mannequin's bones, per pose): bone heights
# above the body's origin [m] and the upper-arm joints' offset across its facing, the mean
# over each pose's variants as scripts/bone-band-checks.sh measures them (standing still,
# walking and sprinting; crouched still and moving; airborne; each with the arms down and
# raised). A slide and a seat are drawn as the crouch, a ladder as standing.
BONE_BANDS = {
    "standing": {"head": 1.575, "neck": 1.502, "chest": 1.079, "hips": 0.951, "shoulder": 0.192},
    "crouched": {"head": 1.032, "neck": 0.995, "chest": 0.657, "hips": 0.530, "shoulder": 0.213},
    "airborne": {"head": 1.647, "neck": 1.565, "chest": 1.100, "hips": 0.980, "shoulder": 0.199},
}


def region_of(pose: str, height: float, lateral: float) -> str:
    """HitRegions.Of: head above the Head joint, neck from neck_01 to it, torso from spine_01 to
    neck_01 (an arm beyond the upper-arm joints across the facing), groin from the hip joints
    to spine_01, legs below the hip joints."""
    b = BONE_BANDS[pose]
    if height >= b["head"]:
        return "head"
    if height >= b["neck"]:
        return "neck"
    if height >= b["chest"]:
        return "arms" if abs(lateral) >= b["shoulder"] else "torso"
    if height >= b["hips"]:
        return "groin"
    return "legs"


PEN_SLOPE = 0.4   # share lost per class of penetration over protection (LR-D9)
EXPLOSIVE_SHARE_SCALE = 0.5


def pen_factor(pen: float, protection: float) -> float:
    return min(max(1.0 - PEN_SLOPE * max(0.0, pen - protection), 0.0), 1.0)


def absorb(piece: Piece | None, points: int, damage: float, pen: float, explosive: bool) -> tuple[float, int]:
    """BodyArmour.Absorb with the penetration factor: returns (to health, points left)."""
    if damage <= 0:
        return 0.0, points
    if piece is None:
        return damage, points
    share = piece.share * (EXPLOSIVE_SHARE_SCALE if explosive else pen_factor(pen, piece.protection))
    wanted = round_away(damage * share)
    taken = min(max(wanted, 0), max(points, 0))
    return max(damage - taken, 0.0), points - taken


def hits_to_kill(piece: Piece | None, damage: float, pen: float, explosive: bool = False,
                 mult: float = 1.0) -> int:
    """BodyArmour.HitsToKill, one region, the region's multiplier applied before the armour."""
    points = piece.points if piece else 0
    left = MAX_HEALTH
    for hits in range(1, MAX_HEALTH + 1):
        through, points = absorb(piece, points, damage * mult, pen, explosive)
        left -= round_even(through)
        if left <= 0:
            return hits
    return 0


@dataclass(frozen=True)
class ArmourKit:
    helmet: str = "standard"
    vest: str = "none"
    modules: frozenset = frozenset()

    def pieces(self) -> dict:
        out = {"head": HELMET[self.helmet], "torso": VEST[self.vest]}
        for m in MODULES:
            out[MODULES[m].region] = MODULES[m] if m in self.modules else None
        return out

    def kg(self) -> float:
        return sum(p.kg for p in self.pieces().values() if p)

    def label(self) -> str:
        mods = "+".join(m for m in MODULES if m in self.modules) or "no modules"
        return f"{self.helmet} helmet · {self.vest} vest · {mods}"


def expected_htk(kit: ArmourKit, damage: float, pen: float, trials: int = 20000, seed: int = 7) -> float:
    """Mean hits to kill over the region distribution P_HIT. Seeded: the same every run."""
    rng = random.Random(seed)
    names = [r[0] for r in REGIONS]
    weights = [P_HIT[n] for n in names]
    pieces = kit.pieces()
    total = 0
    for _ in range(trials):
        points = {n: (pieces[n].points if pieces[n] else 0) for n in names}
        left, hits = MAX_HEALTH, 0
        while left > 0 and hits < 400:
            n = rng.choices(names, weights)[0]
            through, points[n] = absorb(pieces[n], points[n], damage * MULT[n], pen, False)
            left -= round_even(through)
            hits += 1
        total += hits
    return total / trials


# =============================================================================
# 3. The chest rig: four chest slots between the shoulder straps, six on the cummerbund
#    (LR-D11 .. LR-D13). Any slot holds any one item; a drum takes two side-by-side
#    chest slots. Where a magazine sits does not change the reload (D13).
# =============================================================================

BASE_KIT_KG = 2.0          # hammer, pistol and its loaded magazine, the empty rig (Loadout.BaseKitWeightKg)
GRENADE_KG = 0.4           # Loadout.GrenadeWeightKg
PISTOL_MAG = (12, 0.25)    # Weapons/pistol/pistol.tres MagazineSize; a loaded 12-round magazine
MAX_GRENADES = 4
CHEST, CUMMERBUND = 4, 6


@dataclass(frozen=True)
class Kit:
    name: str
    primary: object            # RifleConfig | PumpConfig | None
    primary_mags: int          # spare magazines / shell carriers
    pistol_mags: int
    grenades: int
    armour: ArmourKit

    def rig_fits(self) -> bool:
        if self.primary is None and self.primary_mags:
            return False
        if self.grenades > MAX_GRENADES:
            return False
        drum = self.primary is not None and self.primary.slots_per_mag() == 2
        if drum and self.primary_mags > CHEST // 2:
            return False
        used = self.primary_mags * (2 if drum else 1) + self.pistol_mags + self.grenades
        return used <= CHEST + CUMMERBUND

    def kg(self) -> float:
        kg = BASE_KIT_KG + self.grenades * GRENADE_KG + self.pistol_mags * PISTOL_MAG[1] + self.armour.kg()
        if self.primary:
            kg += self.primary.kg() + self.primary_mags * self.primary.pouch()[1]
        return kg

    def reserve(self) -> int:
        return self.primary_mags * self.primary.pouch()[0] if self.primary else 0


DEFAULT_KIT = Kit("Default", RifleConfig(), 5, 2, 3, ArmourKit("standard", "none"))
REF_KG = DEFAULT_KIT.kg()


# =============================================================================
# 4. Ballistics: Scripts/Sim/Ballistics.cs, Heun's method, 8 sub-steps a tick
# =============================================================================

def heun_step(dt, pos, vel, m_kg, area, cd):
    def acc(v):
        speed = math.hypot(*v)
        if speed <= 0:
            return (0.0, -GRAVITY)
        f = 0.5 * AIR_DENSITY * speed * speed * cd * area
        a = f / m_kg
        return (-v[0] / speed * a, -v[1] / speed * a - GRAVITY)

    a0 = acc(vel)
    ve = (vel[0] + dt * a0[0], vel[1] + dt * a0[1])
    a1 = acc(ve)
    nv = (vel[0] + dt * 0.5 * (a0[0] + a1[0]), vel[1] + dt * 0.5 * (a0[1] + a1[1]))
    npos = (pos[0] + dt * 0.5 * (vel[0] + ve[0]), pos[1] + dt * 0.5 * (vel[1] + ve[1]))
    return npos, nv


def flight(r: Receiver, mv: float, ranges=(50, 100, 200, 300)):
    """Drop below the bore line [m], time of flight [s] and speed [m/s] at each range, fired level."""
    m = r.grams / 1000.0
    area = math.pi * (r.radius_mm / 1000.0) ** 2
    pos, vel, t = (0.0, 0.0), (mv, 0.0), 0.0
    h = 1.0 / TICK_RATE / PROJECTILE_SUBSTEPS
    out, want = {}, list(ranges)
    while want and t < 8.0:
        prev = pos
        pos, vel = heun_step(h, pos, vel, m, area, r.cd)
        t += h
        while want and pos[0] >= want[0]:
            f = (want[0] - prev[0]) / (pos[0] - prev[0])
            out[want[0]] = (-(prev[1] + f * (pos[1] - prev[1])), t, math.hypot(*vel))
            want.pop(0)
        if vel[0] <= 1.0:
            break
    return out


# =============================================================================
# 5. Buckshot: a fixed nine-pellet pattern (LR-D16)
# =============================================================================

def pellet_pattern():
    """Centre, four at half the cone (0/90/180/270 deg), four at the full cone (45/135/225/315 deg)."""
    pts = [(0.0, 0.0)]
    pts += [(0.5 * math.cos(math.radians(a)), 0.5 * math.sin(math.radians(a))) for a in (0, 90, 180, 270)]
    pts += [(math.cos(math.radians(a)), math.sin(math.radians(a))) for a in (45, 135, 225, 315)]
    return pts


def pellets_on_target(half_angle_deg: float, distance: float) -> int:
    """Pellets inside a standing player's silhouette (capsule radius 0.5 m, 2 m tall), aimed at 1.3 m."""
    rr = distance * math.tan(math.radians(half_angle_deg))
    n = 0
    for x, y in pellet_pattern():
        px, py = x * rr, y * rr
        if abs(px) <= 0.5 and -1.3 <= py <= 0.7:
            n += 1
    return n


def last_range_with(half_angle_deg: float, pellets: int) -> float:
    d = 0.0
    while pellets_on_target(half_angle_deg, d + 0.1) >= pellets and d < 200:
        d += 0.1
    return d


# =============================================================================
# Tables
# =============================================================================

def md(headers, rows):
    print("| " + " | ".join(headers) + " |")
    print("|" + "|".join("---" for _ in headers) + "|")
    for row in rows:
        print("| " + " | ".join(str(c) for c in row) + " |")
    print()


def main():
    print(f"<!-- generated by docs/loadout-v2/kit_model.py; reference kit {REF_KG:.2f} kg -->\n")

    print("### T1. Rifle receivers\n")
    md(["Receiver", "Modes", "Rate", "Damage", "Pen.", "Bullet", "MV (std)", "Kick/shot", "Magazines", "Receiver kg"],
       [(r.label, "semi / auto" if r.mode == "select" else r.mode, f"{60 * TICK_RATE / r.ticks:.0f} rpm ({r.ticks} ticks)", r.damage, r.pen,
         f"{r.grams} g", f"{r.mv:.0f} m/s", f"{r.kick_deg:.2f}°", " / ".join(map(str, r.mags)), r.kg)
        for r in RIFLE.values()])

    print("### T2. Rifle presets (built from parts)\n")
    presets = [
        ("Default (today's rifle)", RifleConfig()),
        ("Carbine, CQB", RifleConfig("300", "compact", "none", "iron")),
        ("Automatic rifle, drum", RifleConfig("556", "standard", "standard", "reflex", "drum")),
        ("Marksman (replaces the DMR)", RifleConfig("308", "marksman", "standard", "sniper")),
        ("Battle rifle", RifleConfig("308", "standard", "telescoping", "medium", "extended")),
        ("Anti-materiel", RifleConfig("50", "marksman", "standard", "sniper", "standard")),
    ]
    md(["Preset", "Parts", "kg", "Magazine", "MV m/s", "Kick", "Aim s", "Reload s"],
       [(n, c.summary(), f"{c.kg():.2f}", c.capacity(), f"{c.mv():.0f}", f"{c.kick():.2f}°",
         f"{c.ads():.2f}", f"{c.reload_s():.2f}") for n, c in presets])

    print("### T3. Pump presets\n")
    pumps = [
        ("Breacher", PumpConfig("12ga", "compact", "pistol grip", "short")),
        ("Default pump", PumpConfig()),
        ("Long gun", PumpConfig("12ga", "long", "full", "full")),
        ("HESH, anti-armour", PumpConfig("hesh", "standard", "full", "full")),
        ("HESH, short", PumpConfig("hesh", "compact", "full", "short")),
    ]
    md(["Preset", "Parts", "valid", "kg", "Tube", "Rate", "MV m/s", "Kick"],
       [(n, c.summary(), c.valid(), f"{c.kg():.2f}", c.capacity(), f"{c.rpm():.0f} rpm", f"{c.mv():.0f}",
         f"{c.kick():.1f}°") for n, c in pumps])
    print(f"Compact barrel + full tube is refused: {not PumpConfig('12ga', 'compact', 'full', 'full').valid()}\n")

    print("### T4. Armour pieces\n")
    rows = []
    for group in (HELMET, VEST):
        for k, p in group.items():
            if p:
                rows.append((p.name, p.region, p.protection, f"{p.share:.0%}", p.points, p.kg))
    for p in MODULES.values():
        rows.append((p.name, p.region, p.protection, f"{p.share:.0%}", p.points, p.kg))
    md(["Piece", "Covers", "Protection", "Share", "Points", "kg"], rows)

    print("### T5. Penetration factor (share kept) by round and protection class\n")
    rounds = [("9 mm pistol", 0.0), ("12 ga pellet", 0.0), ("5.56", 1.0), (".300", 1.5), (".308", 3.0), (".50", 5.0)]
    md(["Round (pen.)", "Prot. 1", "Prot. 2", "Prot. 3"],
       [(f"{n} ({p})", *(f"{pen_factor(p, c):.2f}" for c in (1, 2, 3))) for n, p in rounds])

    print("### T6. Torso hits to kill a still player, full vest (today's table with penetration)\n")
    shots = [("Pistol 9 mm (14)", 14, 0.0), ("5.56 (20)", 20, 1.0), (".300 (26)", 26, 1.5),
             (".308 (60)", 60, 3.0), (".50 (110)", 110, 5.0)]
    md(["Round", "None", "Light", "Medium", "Heavy"],
       [(n, *(hits_to_kill(VEST[v], d, p) for v in ("none", "light", "medium", "heavy"))) for n, d, p in shots])

    print("### T7. Expected hits to kill over LR0's measured region spread (Monte Carlo, seed 7)\n")
    kits = [
        ArmourKit("none", "none"),
        ArmourKit("standard", "none"),
        ArmourKit("standard", "light"),
        ArmourKit("standard", "medium", frozenset({"neck", "groin"})),
        ArmourKit("heavy", "heavy", frozenset(MODULES)),
    ]
    def on_lr10(kit):
        saved = dict(P_HIT)
        P_HIT.update(P_HIT_LR10)
        try:
            return expected_htk(kit, 20, 1.0)
        finally:
            P_HIT.update(saved)

    md(["Armour", "kg", *[n for n, _, _ in shots[1:]], "5.56, LR10's spread"],
       [(k.label(), f"{k.kg():.1f}", *(f"{expected_htk(k, d, p):.2f}" for _, d, p in shots[1:]),
         f"{on_lr10(k):.2f}") for k in kits])
    ev = sum(P_HIT[n] * MULT[n] for n in MULT)
    print(f"Mean region multiplier over the measured spread: {ev:.3f}. "
          f"Default kit's expected 5.56 hits to kill: {expected_htk(ArmourKit('standard', 'none'), 20, 1.0):.2f} "
          f"(today: {hits_to_kill(None, 20, 0)}, every hit alike).\n")

    print("### T8. Kits: weight and speed (reference = the default kit)\n")
    kit_rows = [
        Kit("Stripped: pistol only", None, 0, 0, 0, ArmourKit("none", "none")),
        DEFAULT_KIT,
        Kit("Rifleman (bot role)", RifleConfig(), 4, 2, 2, ArmourKit("standard", "light")),
        Kit("Marksman (bot role)", RifleConfig("308", "marksman", "standard", "sniper"), 5, 2, 1,
            ArmourKit("standard", "none", frozenset({"neck"}))),
        Kit("Breacher", PumpConfig("12ga", "compact", "pistol grip", "short"), 4, 2, 4,
            ArmourKit("standard", "medium", frozenset({"arms", "groin"}))),
        Kit("Anti-armour (bot role)", PumpConfig("hesh"), 3, 2, 2, ArmourKit("standard", "medium")),
        Kit("Automatic rifle, drums", RifleConfig("556", "standard", "standard", "reflex", "drum"), 2, 2, 2,
            ArmourKit("standard", "medium", frozenset({"neck"}))),
        Kit("Juggernaut", RifleConfig("308", "standard", "standard", "medium", "extended"), 6, 2, 2,
            ArmourKit("heavy", "heavy", frozenset(MODULES))),
        Kit("Anti-materiel", RifleConfig("50", "marksman", "standard", "sniper", "standard"), 6, 2, 2,
            ArmourKit("standard", "light")),
    ]
    rows = []
    for k in kit_rows:
        s = speed_scale(k.kg(), REF_KG)
        rows.append((k.name, "yes" if k.rig_fits() else "**no**", f"{k.kg():.1f}", f"{s:.2f}",
                     f"{WALK * s:.1f} / {SPRINT * s:.1f}", "yes" if SPRINT * s > SLIDE_MIN else "no",
                     k.reserve()))
    md(["Kit", "Rig fits", "kg", "Scale", "Walk / sprint m/s", "Slides", "Spare rounds"], rows)

    print("### T9. Ballistics: drop below the bore line, fired level (time of flight)\n")
    rows = []
    for key, r in RIFLE.items():
        for b in ("compact", "standard", "marksman"):
            mv = r.mv * RIFLE_BARRELS[b][0]
            f = flight(r, mv)
            rows.append((r.label, b, f"{mv:.0f}",
                         *(f"{f[d][0]:.2f} m ({f[d][1]:.2f} s)" if d in f else "—" for d in (100, 200, 300))))
    md(["Receiver", "Barrel", "MV", "100 m", "200 m", "300 m"], rows)
    hesh = flight(PUMP["hesh"], PUMP["hesh"].mv, (25, 50, 100))
    g40 = Receiver("40", "40 mm (today)", "single", 90, 40, 0, True, 230.0, 20.0, 0.60, 90, 0, 0, 0, 0, (), (), None, 0, 0)
    old = flight(g40, 90, (25, 50, 100))
    md(["Round", "25 m", "50 m", "100 m"],
       [("2-bore HESH, standard barrel (150 m/s)", *(f"{hesh[d][0]:.2f} m" for d in (25, 50, 100))),
        ("40 mm grenade, today's launcher (90 m/s)", *(f"{old[d][0]:.2f} m" for d in (25, 50, 100)))])

    print("### T10. Buckshot: pellets on a standing player by barrel (12 dmg each, 9 pellets)\n")
    rows = []
    for b, spec in PUMP_BARRELS.items():
        a = spec[4]
        rows.append((b, f"{a}°", f"{last_range_with(a, 9):.1f} m", f"{last_range_with(a, 5):.1f} m",
                     *(pellets_on_target(a, d) for d in (10, 20, 30, 40))))
    md(["Barrel", "Cone", "All 9 (108)", "≥ 5 (60)", "10 m", "20 m", "30 m", "40 m"], rows)

    print("### T11. Recoil: climb after ten rounds held in auto, no pull-down (recovery waits 8 ticks)\n")
    rows = []
    for n, c in presets:
        k = c.kick()
        ticks = c.r.ticks
        settle = (8 + k / c.r.recovery_dps * TICK_RATE) / TICK_RATE
        # A build whose cadence outlasts its settling never climbs past one kick, in either mode.
        climb = k if ticks / TICK_RATE >= settle else k * 10
        rows.append((n, f"{60 * TICK_RATE / ticks:.0f} rpm", f"{k:.2f}°", f"{climb:.1f}°",
                     f"{30 * math.tan(math.radians(climb)):.2f} m", f"{settle:.2f} s"))
    md(["Preset", "Rate", "Kick/shot", "10-round climb", "at 30 m", "Settles in"], rows)


if __name__ == "__main__":
    main()
