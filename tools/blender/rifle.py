"""The rifle as parts (docs/LOADOUT_V2.md §11 LR8, #132): every receiver, barrel, stock, optic and
magazine a build can name, each its own low-poly mesh with sockets where the next part plugs in,
and a first-person viewmodel per receiver — the arms of Models/Weapons/arms/arms.blend holding it,
with idle, fire, reload and the sights up for each optic. Godot assembles a build's weapon from the
parts (Scripts/Fps/WeaponAssembly.cs); nothing here knows the rules beyond which parts exist.

    python3 tools/blender/rifle.py                 # with the `bpy` module (pip install bpy==5.3.0)
    python3 tools/blender/rifle.py --renders DIR   # also render the previews into DIR
    blender --background --python tools/blender/rifle.py

Writes, every one of them from what is below and nothing else:

    Models/Weapons/rifle/rifle_parts.glb        every part, laid out on a grid, with its sockets
    Models/Weapons/rifle/rifle_<receiver>_fp.glb  the viewmodel rig for one receiver: the arms,
                                                the weapon's bones and the clips, and no weapon:
                                                Godot hangs the build's parts on the bones
    tools/blender/Rifle.blend                   the same scene, to open and push around by hand

Parts (as Scripts/Sim/WeaponModel.cs names them, from the parts table's names):

    receiver_<r>                 4: 556, 300, 308, 50
    barrel_<r>_<b>               3 a receiver: compact, standard, marksman (bore and brake per receiver)
    stock_<s>                    3: none, telescoping, standard
    optic_<o>                    4: iron, reflex, medium, sniper; and front_sight, the iron sight's post
    magazine_<r>_<m>             3 a receiver: standard, extended, drum

No bipod: D4 deferred it past LR10.

Axes and origins. Blender +Y is where the muzzle points, +Z up, +X right; the exporter turns the
muzzle to Godot's -Z. A receiver's origin is on the bore axis at its front face, where the barrel
plugs in. Every other part's origin is the point it plugs in by: a barrel's at the receiver's
front face, a stock's at the receiver's back on the bore line, an optic's on the rail's top, a
magazine's at the bottom of the magazine well, the front sight's on the handguard's rail. Sockets
are empties parented to their part: `socket_barrel`, `socket_stock`, `socket_optic`,
`socket_magazine` on a receiver; `socket_front_sight` on a barrel. Named points: `muzzle` on a
barrel; `sight_rear` and `sight_front` on an optic (the front sight carries the iron sight's
`sight_front`). The sights' line is level in every build, at a height above the rail an optic sets
(SIGHT_HEIGHTS): the iron sight's post on every barrel reaches the same height as its aperture.

The viewmodel's origin is the eye, looking down +Y at VIEW_FOV, as tools/blender/launcher.py's.
Bones: `Root` at the eye; `Weapon` (the receiver's origin and axes, which the clips move);
`Magazine` (a child of Weapon at the magazine well: the reload's magazine out and in); the arms'.
`WeaponFrame`, an empty at the weapon's rest place, tells Godot where the bones' rest puts the
weapon. Clips: `idle` (looping), `fire`, `reload`, and for each optic `aim_<optic>` (the sights up,
one pose: that optic's line on the line of sight) and `aim_fire_<optic>`.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import bpy  # noqa: E402  (first among Blender's modules: the pip `bpy` puts mathutils on the path)
from mathutils import Euler, Matrix, Vector  # noqa: E402

import weaponkit as K  # noqa: E402
from weaponkit import (Z, attach_matrix, box, chamfered, frame_side, point_of, quad, render,  # noqa: E402
                       show_clip, washer, workbench, xcylinder, yring, zcylinder)

OUT_DIR = os.path.join(K.REPO, "Models", "Weapons", "rifle")
PARTS_GLB = os.path.join(OUT_DIR, "rifle_parts.glb")
BLEND_PATH = os.path.join(K.HERE, "Rifle.blend")

RECEIVERS = ("556", "300", "308", "50")
BARRELS = ("compact", "standard", "marksman")
STOCKS = ("none", "telescoping", "standard")
OPTICS = ("iron", "reflex", "medium", "sniper")
MAGAZINES = ("standard", "extended", "drum")

# Per receiver, in metres, from the receiver's origin (the bore at its front face). The 2D bench
# (docs/loadout-v2/mockups/art.js, Scripts/Ui/Loadout/BuildDrawing.cs) draws the same parts at
# about a pixel a millimetre, and these follow it.
#   length       front face to back
#   top, mid     the upper's top and its join with the lower; bottom, the lower's
#   half, lower  half-widths of the upper and the lower
#   rail         the rail's top, which every optic stands on
#   guard        the handguard: top, bottom, half-width; guard_ends per barrel
#   barrel       barrel radius; brake its length and radius; barrel_ends per barrel
#   well         the magazine well's front and back from the front face, and its depth below `bottom`
#   mag          the magazine: length below the well per kind, front-to-back, half-width, forward curve
#   mark         the band on the receiver's left side that tells receivers apart at a glance
#   kick         the fire clip's kick: back [m], up [deg]; and its length [frames]
RECEIVER = {
    "556": dict(length=0.190, top=0.016, mid=-0.012, bottom=-0.042, half=0.0125, lower=0.0115, rail=0.026,
                guard=(0.0145, -0.026, 0.0165), guard_ends=(0.140, 0.215, 0.245),
                barrel=0.0095, brake=(0.026, 0.0115), barrel_ends=(0.250, 0.342, 0.435),
                well=(-0.026, -0.080, 0.022),
                mag=dict(standard=0.104, extended=0.132, drum=0.064, depth=0.042, half=0.0105, curve=0.20,
                         wide=0.010),
                mark=None, kick=(0.012, 1.4, 8)),
    "300": dict(length=0.190, top=0.016, mid=-0.012, bottom=-0.042, half=0.0125, lower=0.0115, rail=0.026,
                guard=(0.0145, -0.026, 0.0165), guard_ends=(0.140, 0.215, 0.245),
                barrel=0.0100, brake=(0.022, 0.0125), barrel_ends=(0.250, 0.342, 0.435),
                well=(-0.026, -0.080, 0.022),
                mag=dict(standard=0.104, extended=0.132, drum=0.064, depth=0.042, half=0.0105, curve=0.20,
                         wide=0.010),
                mark="mark_300", kick=(0.014, 1.8, 9)),
    "308": dict(length=0.210, top=0.020, mid=-0.014, bottom=-0.050, half=0.0145, lower=0.013, rail=0.030,
                guard=(0.018, -0.030, 0.019), guard_ends=(0.140, 0.215, 0.245),
                barrel=0.0115, brake=(0.030, 0.0145), barrel_ends=(0.250, 0.342, 0.435),
                well=(-0.050, -0.104, 0.024),
                mag=dict(standard=0.058, extended=0.094, drum=0.058, depth=0.050, half=0.0125, curve=0.06,
                         wide=0.0),
                mark="mark_308", kick=(0.022, 4.0, 14)),
    "50": dict(length=0.248, top=0.030, mid=-0.016, bottom=-0.060, half=0.020, lower=0.018, rail=0.040,
               guard=(0.026, -0.036, 0.025), guard_ends=(0.140, 0.215, 0.245),
               barrel=0.016, brake=(0.046, 0.024), barrel_ends=(0.275, 0.367, 0.460),
               well=(-0.084, -0.138, 0.026),
               mag=dict(standard=0.054, extended=0.082, drum=0.062, depth=0.054, half=0.017, curve=0.06,
                        wide=0.0),
               mark="mark_50", kick=(0.040, 9.0, 24)),
}

# Where an optic stands on the rail: this far ahead of the receiver's back.
OPTIC_SOCKET_FROM_BACK = 0.020

# The line each optic's sights are on, above the rail's top [m]. The iron sight's front post on every
# barrel reaches the same height, so the line is level in every build.
SIGHT_HEIGHTS = dict(iron=0.022, reflex=0.030, medium=0.033, sniper=0.034)

# With the sights up: how far ahead of the eye each optic's rear sight is [m].
AIM_DISTANCE = dict(iron=0.20, reflex=0.20, medium=0.11, sniper=0.09)
AIM_KICK = 0.6

# Where the weapon is held, in the viewmodel: the receiver's front face from the eye, and its turn [deg]
# (pitch about X, roll about Y, yaw about Z), the muzzle turned a little in, as the launcher's.
HIP_POSITION = Vector((0.092, 0.30, -0.100))
HIP_ROTATION = (1.5, 0.0, 3.0)

# Every clip's frames are at weaponkit.FPS (30). Godot stretches the reload over the build's own
# reload time, so its length here is only its pace.
RELOAD_LENGTH = 66
TRIANGLE_BUDGET = 2000


# --------------------------------------------------------------------------------------------
# Materials


def make_materials():
    m = K.MATS
    m["metal"] = K.material("RifleMetal", K.srgb(66, 70, 72), metallic=0.1, roughness=0.6)
    m["dark"] = K.material("RifleDark", K.srgb(38, 41, 44), metallic=0.1, roughness=0.6)
    m["polymer"] = K.material("RiflePolymer", K.srgb(52, 56, 52), roughness=0.8)
    m["rail"] = K.material("RifleRail", K.srgb(28, 30, 32), metallic=0.1, roughness=0.6)
    m["brass"] = K.material("RifleBrass", K.srgb(196, 160, 96), metallic=0.2, roughness=0.5)
    m["glass"] = K.material("RifleGlass", K.srgb(70, 120, 150), metallic=0.0, roughness=0.15)
    m["dot"] = K.material("RifleDot", K.srgb(255, 70, 60), roughness=0.4)
    m["mark_300"] = K.material("RifleMark300", K.srgb(196, 168, 110), roughness=0.6)
    m["mark_308"] = K.material("RifleMark308", K.srgb(110, 140, 80), roughness=0.6)
    m["mark_50"] = K.material("RifleMark50", K.srgb(170, 60, 48), roughness=0.6)


# --------------------------------------------------------------------------------------------
# Small shapes


def side_slots(part, x, y0, y1, z0, z1, mat, step=0.034, length=0.020):
    """M-LOK slots on a side face at `x` (outward-facing), as dark quads just off the surface."""
    y = y0
    while y + length <= y1:
        if x > 0:
            quad(part, [(x, y, z0), (x, y + length, z0), (x, y + length, z1), (x, y, z1)], mat)
        else:
            quad(part, [(x, y, z0), (x, y, z1), (x, y + length, z1), (x, y + length, z0)], mat)
        y += step


def rail(part, y0, y1, top, half=0.0105, height=0.006, step=0.012):
    """A rail on top, from y0 to y1, its top at `top`, notched across every `step`."""
    part.loft(box(-half, half, y0, y1, top - height, top), "rail")
    y = y0 + step * 0.5
    while y + 0.004 <= y1:
        quad(part, [(-half, y, top + 0.0003), (half, y, top + 0.0003), (half, y + 0.004, top + 0.0003),
                    (-half, y + 0.004, top + 0.0003)], "dark")
        y += step


# --------------------------------------------------------------------------------------------
# Receivers


def build_receiver(name):
    p = RECEIVER[name]
    part = K.Part("receiver_" + name)
    L, top, mid, bot = p["length"], p["top"], p["mid"], p["bottom"]
    hw, lw = p["half"], p["lower"]
    # Upper: a chamfered box, its back a little lower than its front (the charging handle's notch).
    part.loft([chamfered(-L, hw, top - 0.002, mid, 0.004), chamfered(-L + 0.030, hw, top, mid, 0.004),
               chamfered(0.0, hw, top, mid, 0.004)], "metal")
    # Ejection port, on the right; forward assist, a bump behind it.
    quad(part, [(hw + 0.0004, -L * 0.62, mid + 0.006), (hw + 0.0004, -L * 0.30, mid + 0.006),
                (hw + 0.0004, -L * 0.30, top - 0.010), (hw + 0.0004, -L * 0.62, top - 0.010)], "dark")
    part.cylinder(Vector((hw * 0.6, -L * 0.66, top - 0.010)), Vector((hw + 0.006, -L * 0.70, top - 0.010)),
                  0.005, 6, "metal")
    # Charging handle, at the back of the rail.
    part.loft(box(-0.008, 0.008, -L - 0.008, -L + 0.004, top - 0.008, top - 0.002), "dark")
    part.loft(box(-0.014, -0.008, -L - 0.008, -L - 0.002, top - 0.008, top - 0.002), "dark")
    rail(part, -L + 0.004, -0.002, p["rail"], height=p["rail"] - top + 0.004)
    # Lower: the magazine well's flare in front, the buffer's housing behind.
    w0, w1, wd = p["well"]
    part.loft([chamfered(-L + 0.004, lw, mid, bot + 0.010, 0.003), chamfered(-L + 0.030, lw, mid, bot, 0.003),
               chamfered(w1 + 0.004, lw, mid, bot, 0.003), chamfered(-0.006, lw, mid, mid - 0.012, 0.003)], "metal")
    # The well, its mouth flared.
    part.loft([[Vector((x, y, z)) for x, y, z in ((lw + 0.0015, w1, bot + 0.004), (lw + 0.0015, w0, bot + 0.004),
                                                  (-lw - 0.0015, w0, bot + 0.004), (-lw - 0.0015, w1, bot + 0.004))],
               [Vector((x, y, z)) for x, y, z in ((lw + 0.0025, w1 - 0.003, bot - wd), (lw + 0.0025, w0 + 0.002, bot - wd),
                                                  (-lw - 0.0025, w0 + 0.002, bot - wd),
                                                  (-lw - 0.0025, w1 - 0.003, bot - wd))]],
              "metal", cap_start=False, cap_end=True)
    # Pistol grip, slanting back.
    gy0, gy1 = -L + 0.018, -L + 0.058
    gl = 0.084 * (1.0 + (abs(bot) - 0.042) * 2.0)
    grip = []
    for t in (0.0, 0.5, 1.0):
        z = bot - 0.002 - gl * t
        dy = -0.016 * t
        grip.append([Vector((x, y + dy, z)) for x, y in ((lw - 0.001, gy1), (lw - 0.001, gy0 + 0.004),
                                                         (lw - 0.004, gy0), (-lw + 0.004, gy0),
                                                         (-lw + 0.001, gy0 + 0.004), (-lw + 0.001, gy1))])
    part.loft(grip, "polymer")
    # Trigger guard and trigger.
    ty0 = -L + 0.062
    guard = [Vector((0, y, z)) for y, z in ((ty0, bot), (ty0 - 0.002, bot - 0.020), (ty0 + 0.010, bot - 0.030),
                                             (ty0 + 0.040, bot - 0.030), (ty0 + 0.048, bot - 0.004))]
    part.sweep(guard, 0.0045, 0.0022, "metal")
    trig = [Vector((0, y, z)) for y, z in ((ty0 + 0.020, bot), (ty0 + 0.018, bot - 0.010),
                                            (ty0 + 0.014, bot - 0.018))]
    part.sweep(trig, 0.003, 0.0018, "dark")
    # Pins and the bolt catch, on the left; the selector on both sides.
    for y, z in ((-L + 0.012, mid - 0.006), (-0.010, mid - 0.006), (-L + 0.050, bot + 0.010)):
        part.cylinder(Vector((-lw - 0.002, y, z)), Vector((lw + 0.002, y, z)), 0.0028, 6, "dark")
    part.loft(box(-lw - 0.003, -lw, w1 + 0.008, w1 + 0.020, mid - 0.010, mid - 0.002), "dark")
    # The receiver's mark, a band on its left.
    if p["mark"]:
        quad(part, [(-lw - 0.0004, w1 + 0.024, bot + 0.004), (-lw - 0.0004, w1 + 0.024, mid - 0.004),
                    (-lw - 0.0004, w1 + 0.034, mid - 0.004), (-lw - 0.0004, w1 + 0.034, bot + 0.004)], p["mark"])
        quad(part, [(lw + 0.0004, w1 + 0.024, bot + 0.004), (lw + 0.0004, w1 + 0.034, bot + 0.004),
                    (lw + 0.0004, w1 + 0.034, mid - 0.004), (lw + 0.0004, w1 + 0.024, mid - 0.004)], p["mark"])
    part.point("socket_barrel", (0, 0, 0))
    part.point("socket_stock", (0, -L, 0))
    part.point("socket_optic", (0, -L + OPTIC_SOCKET_FROM_BACK, p["rail"]))
    part.point("socket_magazine", (0, (w0 + w1) / 2, bot - wd))
    # Where the right hand holds it: the grip's middle (for the remote body's hand).
    part.point("grip", (0, (gy0 + gy1) / 2 - 0.008, bot - gl * 0.45))
    return part


# --------------------------------------------------------------------------------------------
# Barrels


def build_barrel(rname, bname):
    p = RECEIVER[rname]
    i = BARRELS.index(bname)
    part = K.Part(f"barrel_{rname}_{bname}")
    gt, gb, gh = p["guard"]
    ge = p["guard_ends"][i]
    be = p["barrel_ends"][i]
    blen, brad = p["brake"]
    r = p["barrel"]
    # Handguard: a chamfered tube round the barrel, a rail along its top, slots down its sides.
    part.loft([chamfered(0.0, gh, gt, gb, 0.007), chamfered(ge, gh, gt, gb, 0.007)], "polymer")
    rail(part, 0.002, ge - 0.002, p["rail"], height=p["rail"] - gt + 0.002)
    for z0, z1 in ((gt - 0.016, gt - 0.010), (gb + 0.008, gb + 0.014)):
        side_slots(part, gh + 0.0004, 0.022, ge - 0.010, z0, z1, "dark")
        side_slots(part, -gh - 0.0004, 0.022, ge - 0.010, z0, z1, "dark")
    # Barrel, and the brake at its end.
    n = 8
    part.loft([yring(ge - 0.006, r, n), yring(be - blen, r, n)], "dark", cap_start=False, cap_end=False)
    bore = r * 0.32
    part.loft([yring(be - blen, r, n), yring(be - blen, brad, n), yring(be, brad, n), yring(be, bore, n),
               yring(be - 0.012, bore, n)], "metal", cap_start=False, cap_end=True)
    # Ports in the brake, either side.
    ports = 3 if rname == "50" else 2
    for k in range(ports):
        y0 = be - blen + blen * (k + 0.5) / (ports + 0.5)
        y1 = y0 + blen * 0.18
        for x in (brad * math.cos(math.pi / n) + 0.0004, -brad * math.cos(math.pi / n) - 0.0004):
            h = brad * 0.35
            if x > 0:
                quad(part, [(x, y0, -h), (x, y1, -h), (x, y1, h), (x, y0, h)], "dark")
            else:
                quad(part, [(x, y0, -h), (x, y0, h), (x, y1, h), (x, y1, -h)], "dark")
    part.point("muzzle", (0, be, 0))
    part.point("socket_front_sight", (0, ge - 0.012, p["rail"]))
    # Where the left hand holds it, under the handguard: within the shortest handguard.
    part.point("grip_left", (0, min(ge - 0.040, 0.100), gb))
    return part


# --------------------------------------------------------------------------------------------
# Stocks (one set for every receiver; each plugs in at the receiver's back on the bore line)


def build_stock(name):
    part = K.Part("stock_" + name)
    if name == "none":
        # The buffer tube's end, capped, with a sling plate.
        part.loft([yring(0.0, 0.0125, 8), yring(-0.034, 0.0125, 8), yring(-0.040, 0.009, 8)], "dark")
        part.loft(box(-0.0015, 0.0015, -0.030, -0.014, -0.026, -0.010), "dark")
        loop = [Vector((0, -0.022 + 0.010 * math.cos(a), -0.028 + 0.008 * math.sin(a)))
                for a in [math.pi * k / 4 for k in range(-4, 1)]]
        part.sweep(loop, 0.0025, 0.0015, "dark")
    elif name == "telescoping":
        part.loft([yring(0.0, 0.0125, 8), yring(-0.125, 0.0125, 8)], "dark", cap_start=False)
        rings = [((-0.035, 0.016, -0.016)), ((-0.080, 0.018, -0.024)), ((-0.120, 0.020, -0.052)),
                 ((-0.165, 0.022, -0.070))]
        part.loft([chamfered(y, 0.016, top, bot, 0.005) for y, top, bot in rings], "polymer")
        part.loft([chamfered(-0.165, 0.018, 0.026, -0.074, 0.006), chamfered(-0.180, 0.018, 0.026, -0.074, 0.006)],
                  "dark")
        part.loft(box(-0.004, 0.004, -0.050, -0.036, -0.024, -0.016), "dark")  # the latch
    else:
        rings = [((0.0, 0.0135, 0.014, -0.030)), ((-0.050, 0.0145, 0.016, -0.040)), ((-0.140, 0.016, 0.019, -0.062)),
                 ((-0.196, 0.017, 0.020, -0.074))]
        part.loft([chamfered(y, w, top, bot, 0.006) for y, w, top, bot in rings], "polymer")
        part.loft([chamfered(-0.196, 0.018, 0.022, -0.076, 0.007), chamfered(-0.210, 0.018, 0.022, -0.076, 0.007)],
                  "dark")
        part.loft(box(-0.0145, 0.0145, -0.120, -0.100, 0.019, 0.026), "polymer")  # cheek riser
    return part


# --------------------------------------------------------------------------------------------
# Optics (one set for every receiver; each stands on the rail at the receiver's socket_optic)


def build_optic(name):
    part = K.Part("optic_" + name)
    h = SIGHT_HEIGHTS[name]
    if name == "iron":
        # A rear aperture on a clamp.
        part.loft(box(-0.0105, 0.0105, 0.000, 0.034, -0.001, 0.007), "dark")
        part.loft(box(-0.009, 0.009, 0.012, 0.022, 0.007, h - 0.004), "dark")
        washer(part, (0, 0.017, h), 0.0068, 0.0022, 0.004, 6, "dark")
        part.point("sight_rear", (0, 0.017, h))
    elif name == "reflex":
        part.loft(box(-0.0115, 0.0115, 0.052, 0.118, -0.001, 0.008), "dark")
        for x0, x1 in ((-0.017, -0.013), (0.013, 0.017)):
            part.loft(box(x0, x1, 0.060, 0.112, 0.008, h + 0.016), "metal")
        part.loft(box(-0.017, 0.017, 0.060, 0.112, h + 0.016, h + 0.020), "metal")
        part.loft(box(-0.013, 0.013, 0.104, 0.112, 0.008, 0.014), "metal")
        quad(part, [(-0.013, 0.100, 0.014), (0.013, 0.100, 0.014), (0.013, 0.100, h + 0.016),
                    (-0.013, 0.100, h + 0.016)], "glass")
        quad(part, [(-0.013, 0.100, 0.014), (-0.013, 0.100, h + 0.016), (0.013, 0.100, h + 0.016),
                    (0.013, 0.100, 0.014)], "glass")
        part.loft(box(-0.0012, 0.0012, 0.0995, 0.1005, h - 0.0012, h + 0.0012), "dot")
        part.point("sight_rear", (0, 0.060, h))
        part.point("sight_front", (0, 0.112, h))
    elif name == "medium":
        for y in (0.040, 0.112):
            part.loft(box(-0.0115, 0.0115, y, y + 0.014, -0.001, h - 0.010), "dark")
        n = 10
        part.loft([yring(0.010, 0.016, n, cz=h), yring(0.030, 0.016, n, cz=h), yring(0.036, 0.0125, n, cz=h),
                   yring(0.140, 0.0125, n, cz=h), yring(0.168, 0.0195, n, cz=h), yring(0.176, 0.0195, n, cz=h)],
                  "metal", cap_start=False, cap_end=False)
        # Lenses, glass across both ends.
        part.loft([yring(0.176, 0.0185, n, cz=h)], "glass", cap_start=False, cap_end=True)
        part.loft([yring(0.010, 0.0150, n, cz=h)], "glass", cap_start=True, cap_end=False)
        zcylinder(part, 0, 0.080, h + 0.011, h + 0.019, 0.008, 6, "dark")
        part.point("sight_rear", (0, 0.010, h))
        part.point("sight_front", (0, 0.176, h))
    else:
        for y in (0.058, 0.174):
            part.loft(box(-0.0115, 0.0115, y, y + 0.016, -0.001, h - 0.008), "dark")
        n = 10
        part.loft([yring(-0.034, 0.0185, n, cz=h), yring(-0.012, 0.0185, n, cz=h), yring(0.004, 0.012, n, cz=h),
                   yring(0.236, 0.012, n, cz=h), yring(0.280, 0.025, n, cz=h), yring(0.290, 0.025, n, cz=h)],
                  "metal", cap_start=False, cap_end=False)
        part.loft([yring(0.290, 0.0235, n, cz=h)], "glass", cap_start=False, cap_end=True)
        part.loft([yring(-0.034, 0.0170, n, cz=h)], "glass", cap_start=True, cap_end=False)
        zcylinder(part, 0, 0.120, h + 0.010, h + 0.024, 0.009, 8, "dark")
        xcylinder(part, 0.010, 0.024, 0.120, h, 0.009, 8, "dark")
        part.point("sight_rear", (0, -0.034, h))
        part.point("sight_front", (0, 0.290, h))
    return part


def build_front_sight():
    part = K.Part("front_sight")
    h = SIGHT_HEIGHTS["iron"]
    part.loft(box(-0.0105, 0.0105, -0.008, 0.008, -0.001, 0.007), "dark")
    for x0, x1 in ((-0.010, -0.007), (0.007, 0.010)):
        part.loft(box(x0, x1, -0.004, 0.004, 0.007, h - 0.001), "dark")
    part.loft(box(-0.0012, 0.0012, -0.0015, 0.0015, 0.007, h), "dark")
    part.point("sight_front", (0, 0, h))
    return part


# --------------------------------------------------------------------------------------------
# Magazines (per receiver; each plugs in at the bottom of its receiver's well, its top up inside it)


def build_magazine(rname, mname):
    p = RECEIVER[rname]
    m = p["mag"]
    part = K.Part(f"magazine_{rname}_{mname}", "Magazine")
    depth, hw = m["depth"], m["half"]
    inside = p["well"][2] - 0.004
    if mname == "drum":
        rad = m["drum"]
        # The feed tower up into the well, and the drum below it.
        part.loft(box(-hw, hw, -depth / 2 + 0.003, depth / 2 - 0.003, -0.026, inside), "polymer")
        cz = -0.026 - rad * 0.92
        dw = max(hw * 2.6, 0.026)
        xcylinder(part, -dw, dw, 0.004, cz, rad, 16, "polymer")
        for x0, x1 in ((dw, dw + 0.002), (-dw - 0.002, -dw)):
            xcylinder(part, x0, x1, 0.004, cz, rad * 0.68, 8, "dark")
        xcylinder(part, dw + 0.002, dw + 0.008, 0.004, cz, rad * 0.16, 6, "metal")
        part.point("grip_mag", (0, 0.004, cz))
    else:
        length = m[mname]
        wide = m["wide"] if mname == "extended" else 0.0
        rings = []
        k = 4
        for j in range(k + 1):
            t = j / k
            z = inside - (inside + length) * t
            dy = m["curve"] * length * (t ** 1.5)
            d0 = -depth / 2 + dy
            d1 = depth / 2 + dy + wide * min(1.0, t * 3)
            rings.append([Vector((hw, d1, z)), Vector((-hw, d1, z)), Vector((-hw, d0, z)), Vector((hw, d0, z))])
        part.loft(rings, "polymer", cap_start=True, cap_end=False)
        last = rings[-1]
        ys = [v.y for v in last]
        part.loft(box(-hw - 0.002, hw + 0.002, min(ys) - 0.003, max(ys) + 0.003, -length - 0.008, -length + 0.0005),
                  "dark")
        for t in (0.35, 0.68):
            z = -length * t
            dy = m["curve"] * length * (((inside - z) / (inside + length)) ** 1.5)
            quad(part, [(hw + 0.0004, -depth / 2 + dy + 0.004, z - 0.002), (hw + 0.0004, depth / 2 + dy - 0.004, z - 0.002),
                        (hw + 0.0004, depth / 2 + dy - 0.004, z + 0.002), (hw + 0.0004, -depth / 2 + dy + 0.004, z + 0.002)],
                 "dark")
        part.point("grip_mag", (0, m["curve"] * length * 0.3, -length * 0.45))
    # The receiver's mark on its magazines too, so a .300 magazine is not a 5.56's.
    if p["mark"]:
        quad(part, [(-hw - 0.0006, -depth / 2 + 0.004, -0.004), (-hw - 0.0006, -depth / 2 + 0.004, -0.014),
                    (-hw - 0.0006, depth / 2 - 0.004, -0.014), (-hw - 0.0006, depth / 2 - 0.004, -0.004)], p["mark"])
    return part


# --------------------------------------------------------------------------------------------
# The parts, as objects with their sockets


def build_parts():
    """Every part; returns {name: (object, Part)}."""
    out = {}
    for r in RECEIVERS:
        part = build_receiver(r)
        out[part.name] = part
        for b in BARRELS:
            part = build_barrel(r, b)
            out[part.name] = part
        for m in MAGAZINES:
            part = build_magazine(r, m)
            out[part.name] = part
    for s in STOCKS:
        part = build_stock(s)
        out[part.name] = part
    for o in OPTICS:
        part = build_optic(o)
        out[part.name] = part
    part = build_front_sight()
    out[part.name] = part
    return out


def finish_parts(parts):
    """Each Part's object, laid out on a grid by kind so the .blend and the .glb are readable."""
    objs = {}
    rows = {"receiver": 0, "barrel": 1, "magazine": 4, "stock": 7, "optic": 8, "front": 8}
    columns = {}
    for name, part in parts.items():
        obj = part.finish()
        kind = name.split("_")[0]
        row = rows[kind]
        if kind == "barrel":
            row += BARRELS.index(name.split("_")[2])
        if kind == "magazine":
            row += MAGAZINES.index(name.split("_")[2])
        col = columns.get(row, 0)
        columns[row] = col + 1
        obj.location = (0.0, col * 0.62, -row * 0.22)
        objs[name] = obj
    return objs


def build_names(r, b, s, o, m):
    """The parts a build is drawn from, as Scripts/Sim/WeaponModel.cs lists them."""
    names = [f"receiver_{r}", f"barrel_{r}_{b}", f"stock_{s}", f"optic_{o}", f"magazine_{r}_{m}"]
    if o == "iron":
        names.append("front_sight")
    return names


def placements(objs, r, b, s, o, m):
    """Each part of a build and where it sits in the weapon's space: {name: matrix}."""
    rec = objs[f"receiver_{r}"]
    barrel = objs[f"barrel_{r}_{b}"]
    out = {
        rec.name: Matrix.Identity(4),
        barrel.name: point_of(rec, "socket_barrel"),
        f"stock_{s}": point_of(rec, "socket_stock"),
        f"optic_{o}": point_of(rec, "socket_optic"),
        f"magazine_{r}_{m}": point_of(rec, "socket_magazine"),
    }
    if o == "iron":
        out["front_sight"] = out[barrel.name] @ point_of(barrel, "socket_front_sight")
    return out


def sight_line(objs, r, b, o):
    """The rear and front sights of a build's optic, in the weapon's space."""
    rec = objs[f"receiver_{r}"]
    optic = objs[f"optic_{o}"]
    at = point_of(rec, "socket_optic")
    rear = (at @ point_of(optic, "sight_rear")).to_translation()
    if o == "iron":
        barrel = objs[f"barrel_{r}_{b}"]
        front = (point_of(rec, "socket_barrel") @ point_of(barrel, "socket_front_sight")
                 @ point_of(objs["front_sight"], "sight_front")).to_translation()
    else:
        front = (at @ point_of(optic, "sight_front")).to_translation()
    return rear, front


def build_triangles(objs, r, b, s, o, m):
    return sum(K.triangles(objs[n]) for n in build_names(r, b, s, o, m))


def assemble(objs, r, b, s, o, m, frame, coll, suffix):
    """Linked copies of a build's parts placed by `frame` (weapon space -> world), in `coll`."""
    out = []
    for name, at in placements(objs, r, b, s, o, m).items():
        src = objs[name]
        dup = bpy.data.objects.new(f"{name}.{suffix}", src.data)
        coll.objects.link(dup)
        dup.matrix_world = frame @ at
        out.append(dup)
    return out


# --------------------------------------------------------------------------------------------
# The viewmodel: one rig per receiver


def hip_frame():
    return Matrix.LocRotScale(HIP_POSITION, Euler([math.radians(a) for a in HIP_ROTATION], "XYZ"), None)


def aim_frame(objs, r, o):
    """The weapon square to the eye, the optic's rear sight AIM_DISTANCE[o] ahead of it on the line of sight."""
    rear, _ = sight_line(objs, r, "standard", o)
    return Matrix.Translation(Vector((0, AIM_DISTANCE[o], 0)) - rear)


def magazine_socket(r):
    p = RECEIVER[r]
    w0, w1, wd = p["well"]
    return Vector((0, (w0 + w1) / 2, p["bottom"] - wd))


def weapon_bones(r):
    def add(arm, frame, parent):
        rot = frame.to_3x3()
        up = rot @ Z
        K.add_bone(arm, "Weapon", frame @ Vector((0, 0, 0)), frame @ Vector((0, 0.12, 0)), parent, up)
        sock = magazine_socket(r)
        K.add_bone(arm, "Magazine", frame @ sock, frame @ (sock + Vector((0, 0.05, 0))), "Weapon", up)
    return add


def grips(r):
    """The hands' holds, in the weapon's space: wrist position, finger direction, palm normal."""
    p = RECEIVER[r]
    L, bot = p["length"], p["bottom"]
    gt, gb, gh = p["guard"]
    right = (Vector((0.026, -L - 0.004, bot - 0.010)), Vector((-0.15, 0.85, -0.50)), Vector((-1.0, 0.0, 0.0)))
    left = (Vector((-gh - 0.016, 0.104, gb - 0.030)), Vector((0.62, 0.74, 0.26)), Vector((-0.1, 0.0, 1.0)))
    # Round a magazine, in its own space (origin at the well's bottom, the magazine below it).
    hw = p["mag"]["half"]
    mag = (Vector((-hw - 0.016, -0.030, -0.050)), Vector((0.20, 0.85, -0.45)), Vector((1.0, 0.0, 0.0)))
    return right, left, mag


def build_viewmodel(r):
    arms_obj, src_bones = K.import_arms()
    bones = K.place_arms(arms_obj, src_bones)
    arm = K.new_armature(f"RifleRig_{r}")
    K.edit_mode(arm)
    K.add_bone(arm, "Root", Vector((0, 0, 0)), Vector((0, 0.05, 0)), None, Z, deform=True)
    frame = hip_frame()
    weapon_bones(r)(arm, frame, "Root")
    order = [n for n in bones if not n.startswith("IK")]
    done = set()
    while order:
        for n in list(order):
            parent = bones[n]["parent"]
            if parent in (None, "Root") or parent in done:
                b = bones[n]
                K.add_bone(arm, n, b["head"], b["tail"], "Root" if parent in (None, "Root") else parent, b["z"],
                           deform=True, connect=b["connect"])
                done.add(n)
                order.remove(n)
    for side in ("L", "R"):
        palm = arm.data.edit_bones["Palm." + side]
        parent = "Weapon" if side == "R" else "Root"
        eb = K.add_bone(arm, "IK.Hand." + side, palm.head.copy(), palm.tail.copy(), parent, palm.z_axis.copy(),
                        deform=False)
        eb.roll = palm.roll
        K.add_bone(arm, "IK.Pole." + side, K.POLES[side], K.POLES[side] + Vector((0, 0.05, 0)), "Root", Z,
                   deform=False)
    K.object_mode()
    K.skin(arms_obj, arm)
    arms_obj.name = f"Arms_{r}"
    for side in ("L", "R"):
        fore = arm.pose.bones["Forearm." + side]
        ik = fore.constraints.new("IK")
        ik.target, ik.subtarget = arm, "IK.Hand." + side
        ik.pole_target, ik.pole_subtarget = arm, "IK.Pole." + side
        ik.chain_count = 2
        palm = arm.pose.bones["Palm." + side]
        cr = palm.constraints.new("COPY_ROTATION")
        cr.target, cr.subtarget = arm, "IK.Hand." + side
    wf = bpy.data.objects.new(f"WeaponFrame__{r}", None)
    bpy.context.scene.collection.objects.link(wf)
    wf.empty_display_size = 0.03
    wf.matrix_world = frame
    return arm, arms_obj, wf


# The weapon's own motion. Each returns {key: Track of (loc) or (rot [deg])}.

def tracks_fire(r, kick=1.0):
    back, up, n = RECEIVER[r]["kick"]

    def k(v):
        return tuple(x * kick for x in v)

    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "linear"), (1, k((0.0, -back, back * 0.3)), "out"),
                               (max(n // 2, 2), k((0.0, -back * 0.3, back * 0.1)), "smooth"), (n, (0, 0, 0), "smooth")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "linear"), (1, k((up, 0.4, -0.3)), "out"),
                               (max(n // 2, 2), k((up * 0.3, 0.1, 0.0)), "smooth"), (n, (0, 0, 0), "smooth")]),
    }


def tracks_idle():
    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "smooth"), (30, (0.0, 0.0, -0.002), "smooth"), (60, (0, 0, 0), "smooth")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "smooth"), (30, (-0.4, 0.0, 0.2), "smooth"), (60, (0, 0, 0), "smooth")]),
    }


# The reload, in frames of RELOAD_LENGTH: the weapon turned to show its well, the magazine out and down
# out of view, a fresh one up from the left and in, the weapon back.
RELOAD = dict(turn=(0, 8), grab=(6, 11), out=(11, 17), away=(17, 23), hidden=(23, 28), lift=(28, 40), entry=46,
              seated=51, back=(54, 60), level=(56, 64))
RELOAD_LOC = (-0.030, -0.025, 0.060)
RELOAD_ROT = (6.0, 14.0, 20.0)


def tracks_reload():
    r = RELOAD
    n = RELOAD_LENGTH
    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "linear"), (r["turn"][1], RELOAD_LOC, "smooth"),
                               (r["seated"], RELOAD_LOC, "linear"),
                               (r["seated"] + 2, (RELOAD_LOC[0], RELOAD_LOC[1], RELOAD_LOC[2] + 0.008), "out"),
                               (r["seated"] + 4, RELOAD_LOC, "smooth"), (r["level"][0], RELOAD_LOC, "linear"),
                               (r["level"][1], (0, 0, 0), "smooth"), (n, (0, 0, 0), "linear")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "linear"), (r["turn"][1], RELOAD_ROT, "smooth"),
                               (r["seated"], RELOAD_ROT, "linear"),
                               (r["seated"] + 2, (RELOAD_ROT[0] + 2.0, RELOAD_ROT[1], RELOAD_ROT[2]), "out"),
                               (r["seated"] + 4, RELOAD_ROT, "smooth"), (r["level"][0], RELOAD_ROT, "linear"),
                               (r["level"][1], (0, 0, 0), "smooth"), (n, (0, 0, 0), "linear")]),
    }


def key_weapon(arm, tracks, length, base=None):
    """Keys the Weapon bone from its tracks on every frame; `base` is a pose the motion is made from."""
    for f in range(length + 1):
        wl = tracks.get("Weapon.loc")
        wr = tracks.get("Weapon.rot")
        loc = Vector(wl.at(f) if wl else (0, 0, 0))
        rot = Euler([math.radians(a) for a in (wr.at(f) if wr else (0, 0, 0))], "XYZ").to_quaternion()
        if base is not None:
            loc, rot, _ = (base @ Matrix.LocRotScale(loc, rot, None)).decompose()
        K.key_pose(arm.pose.bones["Weapon"], f, loc=loc, rot=rot)


class MagazinePath:
    """The reload's magazine, as armature-space holds: seated, pulled down, taken away and hidden, a fresh
    one up from low on the left, lined up under the well, and pushed home."""

    def __init__(self, arm):
        r = RELOAD
        self.arm = arm
        weapon_rest = arm.data.bones["Weapon"].matrix_local
        seat_off = weapon_rest.inverted() @ arm.data.bones["Magazine"].matrix_local
        seated = K.on_bone("Weapon", seat_off)
        out = K.on_bone("Weapon", seat_off @ Matrix.Translation((0, 0, -0.085)))
        entry = K.on_bone("Weapon", seat_off @ Matrix.Translation((0, 0, -0.045)))
        away = K.fixed(Matrix.LocRotScale(Vector((-0.06, 0.24, -0.46)), Euler((math.radians(-30), 0, math.radians(20))),
                                          None))
        pouch = K.fixed(Matrix.LocRotScale(Vector((-0.12, 0.24, -0.52)), Euler((math.radians(-20), 0, math.radians(30))),
                                           None))
        lift = K.fixed(Matrix.LocRotScale(Vector((0.03, 0.30, -0.105)), Euler((math.radians(-6), math.radians(14), math.radians(20))),
                                          None))
        self.hidden = r["hidden"]
        self.timeline = [(0, seated), (r["out"][0], seated), (r["out"][1], out), (r["away"][1], away),
                         (r["hidden"][0], away), (r["hidden"][0] + 0.001, pouch), (r["hidden"][1], pouch),
                         (r["lift"][1], lift), (r["entry"], entry), (r["seated"], seated), (RELOAD_LENGTH, seated)]

    def at(self, f):
        return K.follow(self.arm, self.timeline, f)

    def visible(self, f):
        return 0.0 if self.hidden[0] <= f < self.hidden[1] else 1.0


def key_magazine(arm, path, length):
    scene = bpy.context.scene
    pb = arm.pose.bones["Magazine"]
    for f in range(length + 1):
        scene.frame_set(f)
        loc, rot, _ = K.basis_for(arm, "Magazine", path.at(f)).decompose()
        K.key_pose(pb, f, loc=loc, rot=rot, scale=path.visible(f))


def animate_viewmodel(arm, r, objs):
    scene = bpy.context.scene
    frame = hip_frame()
    weapon_rest = arm.data.bones["Weapon"].matrix_local
    mag_rest = arm.data.bones["Magazine"].matrix_local
    right_grip, left_grip, mag_grip = grips(r)

    def grip(spec_frame, wrist, fingers, normal, side):
        rot = spec_frame.to_3x3()
        return K.hand_matrix(arm, side, spec_frame @ wrist, rot @ fingers, rot @ normal)

    right = grip(frame, *right_grip, "R")
    right_loc, right_rot, _ = (arm.data.bones["IK.Hand.R"].matrix_local.inverted() @ right).decompose()
    on_guard = K.on_bone("Weapon", weapon_rest.inverted() @ grip(frame, *left_grip, "L"))
    mag_off = mag_rest.inverted() @ grip(mag_rest, *mag_grip, "L")
    path = MagazinePath(arm)
    on_mag = lambda arm_: path.at(scene.frame_current) @ mag_off  # noqa: E731

    for side, (loc, rot) in (("R", (right_loc, right_rot)),
                             ("L", K.basis_for(arm, "IK.Hand.L", on_guard(arm)).decompose()[:2])):
        pb = arm.pose.bones["IK.Hand." + side]
        pb.rotation_mode = "QUATERNION"
        pb.location, pb.rotation_quaternion = loc, rot
    K.tune_poles(arm)

    rl = RELOAD
    trigger = [(0, "grip_r"), (1, "trigger_r"), (4, "trigger_r"), (8, "grip_r")]
    fire_len = RECEIVER[r]["kick"][2]
    clips = {
        "idle_loop": (60, tracks_idle(), None, [(0, on_guard), (60, on_guard)], [(0, "grip_r")], [(0, "guard_l")], False),
        "fire": (fire_len, tracks_fire(r), None, [(0, on_guard), (fire_len, on_guard)], trigger, [(0, "guard_l")], False),
        "reload": (RELOAD_LENGTH, tracks_reload(), None,
                   [(0, on_guard), (rl["grab"][0], on_guard), (rl["grab"][1], on_mag), (rl["seated"] + 2, on_mag),
                    (rl["back"][1], on_guard), (RELOAD_LENGTH, on_guard)],
                   [(0, "grip_r")],
                   [(0, "guard_l"), (rl["grab"][0], "guard_l"), (rl["grab"][1], "mag_l"), (rl["seated"] + 2, "mag_l"),
                    (rl["back"][1], "guard_l")], True),
    }
    for o in OPTICS:
        aimed = weapon_rest.inverted() @ aim_frame(objs, r, o)
        clips[f"aim_{o}"] = (1, {}, aimed, [(0, on_guard), (1, on_guard)], [(0, "grip_r")], [(0, "guard_l")], False)
        clips[f"aim_fire_{o}"] = (fire_len, tracks_fire(r, AIM_KICK), aimed, [(0, on_guard), (fire_len, on_guard)],
                                  trigger, [(0, "guard_l")], False)
    for name, (length, tracks, base, left, fingers_r, fingers_l, has_mag) in clips.items():
        action = K.new_action(arm, f"Rifle{r}.{name}")
        key_weapon(arm, tracks, length, base)
        for f in (0, length):
            K.key_pose(arm.pose.bones["IK.Hand.R"], f, loc=right_loc, rot=right_rot)
        K.key_fingers(arm, "R", fingers_r, length)
        K.key_fingers(arm, "L", fingers_l, length)
        K.key_all(arm, length)
        if has_mag:
            key_magazine(arm, path, length)
        target = arm.pose.bones["IK.Hand.L"]
        for f in range(length + 1):
            scene.frame_set(f)
            m = K.follow(arm, left, f)
            loc, rot, _ = K.basis_for(arm, "IK.Hand.L", m).decompose()
            K.key_pose(target, f, loc=loc, rot=rot)
        K.stash(arm, action, name, length)


def weapon_pose(arm):
    """Where the weapon's space is, as the rig is posed: the Weapon bone's pose from its rest, applied to the hip frame."""
    return arm.pose.bones["Weapon"].matrix @ arm.data.bones["Weapon"].matrix_local.inverted() @ hip_frame()


def report(arms, objs):
    """Where every optic's sights are, from the eye, with the sights up; and the default build's muzzle held."""

    def godot(v):
        return f"({v.x:+.4f}, {v.z:+.4f}, {-v.y:+.4f})"

    for r in RECEIVERS:
        arm = arms[r]
        for o in OPTICS:
            show_clip(arm, f"aim_{o}")
            w = weapon_pose(arm)
            for b in BARRELS if o == "iron" else ("standard",):
                rear, front = sight_line(objs, r, b, o)
                print(f"aimed {r} {o:<6} {b:<8}: rear {godot(w @ rear)} front {godot(w @ front)} (Godot, from the eye)")
        show_clip(arm, "idle_loop")
        muzzle = point_of(objs[f"barrel_{r}_standard"], "muzzle").to_translation()
        print(f"held {r}: muzzle {godot(weapon_pose(arm) @ muzzle)}")


# --------------------------------------------------------------------------------------------
# Previews


PREVIEW_BUILDS = [
    ("default", ("556", "standard", "telescoping", "reflex", "standard")),
    ("marksman", ("308", "marksman", "standard", "sniper", "standard")),
    ("battle", ("308", "standard", "telescoping", "medium", "extended")),
    ("anti-materiel", ("50", "marksman", "standard", "sniper", "standard")),
    ("compact .300", ("300", "compact", "none", "iron", "standard")),
    ("drum", ("556", "standard", "standard", "medium", "drum")),
]


def renders(out_dir, objs, arms):
    os.makedirs(out_dir, exist_ok=True)
    scene = bpy.context.scene
    workbench(scene)
    # The parts as laid out, and the assembled builds one above the other.
    for coll_name, file_name, width in (("Parts", "rifle-parts.png", 1800), ("Builds", "rifle-builds.png", 1400)):
        coll = bpy.data.collections[coll_name]
        for c in bpy.data.collections:
            c.hide_render = c.name != coll_name
        cam, height = frame_side(coll_name + "Camera", [o for o in coll.objects if o.type == "MESH"], width)
        render(os.path.join(out_dir, file_name), cam, width, height)
    # From the eye: held, the sights up with each optic and part of the reload, on the default
    # receiver; the .50 held and through its scope.
    workbench(scene, background=(0.47, 0.55, 0.63))
    eye = bpy.data.objects["Eye"]
    for r, shots in (("556", [("idle_loop", 0, "reflex"), ("aim_iron", 0, "iron"), ("aim_reflex", 0, "reflex"),
                              ("aim_medium", 0, "medium"), ("reload", 14, "reflex"), ("reload", 40, "reflex")]),
                     ("50", [("idle_loop", 0, "sniper"), ("aim_sniper", 0, "sniper")])):
        for c in bpy.data.collections:
            c.hide_render = c.name != f"Viewmodel_{r}"
        for clip, f, optic in shots:
            for o in bpy.data.collections[f"Viewmodel_{r}"].objects:
                if o.name.startswith(("optic_", "front_sight")):
                    shown = o.name.startswith(f"optic_{optic}.") or (optic == "iron" and o.name.startswith("front_sight"))
                    o.hide_render = not shown
            show_clip(arms[r], clip, f)
            render(os.path.join(out_dir, f"rifle-eye-{r}-{clip}-{f}.png"), eye, 640, 360)


def hold(objs, arm, r, build, coll):
    """
    A build's parts on the rig's bones, to see the weapon in the hands (in the .blend and its renders
    only): with every optic and the front sight, so a render can show the one its sights are up on.
    """
    b, s, o, m = build
    frame = hip_frame()
    rec = objs[f"receiver_{r}"]
    placed = placements(objs, r, b, s, o, m)
    for other in OPTICS:
        placed[f"optic_{other}"] = point_of(rec, "socket_optic")
    placed["front_sight"] = placed[f"barrel_{r}_{b}"] @ point_of(objs[f"barrel_{r}_{b}"], "socket_front_sight")
    for name, at in placed.items():
        dup = bpy.data.objects.new(f"{name}.held_{r}", objs[name].data)
        coll.objects.link(dup)
        bone = "Magazine" if name.startswith("magazine") else "Weapon"
        attach_matrix(dup, arm, bone, frame @ at)
        if name.startswith(("optic_", "front_sight")) and not name == f"optic_{o}":
            dup.hide_viewport = True


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    render_dir = args[args.index("--renders") + 1] if "--renders" in args else None

    K.reset_scene()
    make_materials()
    parts = build_parts()
    objs = finish_parts(parts)
    part_objs = list(objs.values()) + [e for p in parts.values() for e in p.empties]
    K.collect("Parts", part_objs)

    # Every build: its parts exist, its sockets are there, and it is within the budget.
    worst = (0, None)
    count = 0
    for r in RECEIVERS:
        for b in BARRELS:
            for s in STOCKS:
                for o in OPTICS:
                    for m in MAGAZINES:
                        placements(objs, r, b, s, o, m)
                        tris = build_triangles(objs, r, b, s, o, m)
                        count += 1
                        worst = max(worst, (tris, (r, b, s, o, m)))
    print(f"{count} builds; the most triangles: {worst[0]} ({' '.join(worst[1])}); budget {TRIANGLE_BUDGET}")
    for name, obj in objs.items():
        print(f"  {name:<28} {K.triangles(obj):>4} triangles")
    if worst[0] > TRIANGLE_BUDGET:
        raise SystemExit(f"over the budget: {worst[0]} > {TRIANGLE_BUDGET}")

    # Assembled previews, one above the other.
    builds = bpy.data.collections.new("Builds")
    bpy.context.scene.collection.children.link(builds)
    z = 0.0
    for label, (r, b, s, o, m) in PREVIEW_BUILDS:
        assemble(objs, r, b, s, o, m, Matrix.Translation((0, 0, z - 4.0)), builds, label.replace(" ", "_"))
        z -= 0.34 if m == "drum" or r == "50" else 0.27

    arms = {}
    for r in RECEIVERS:
        arm, arms_obj, wf = build_viewmodel(r)
        coll = K.collect(f"Viewmodel_{r}", [arm, arms_obj, wf])
        animate_viewmodel(arm, r, objs)
        arms[r] = arm
        K.export(os.path.join(OUT_DIR, f"rifle_{r}_fp.glb"), [arm, arms_obj, wf])
        hold(objs, arm, r, ("marksman", "standard", "sniper", "standard") if r == "50" else
             ("standard", "telescoping", "reflex", "standard"), coll)
    K.export(PARTS_GLB, part_objs)
    report(arms, objs)

    cam_data = bpy.data.cameras.new("Eye")
    cam_data.sensor_fit = "VERTICAL"
    cam_data.angle_y = math.radians(K.VIEW_FOV)
    cam_data.clip_start = 0.02
    cam = bpy.data.objects.new("Eye", cam_data)
    cam.rotation_euler = (math.radians(90), 0, 0)
    bpy.context.scene.collection.objects.link(cam)
    bpy.context.scene.camera = cam

    if render_dir:
        renders(render_dir, objs, arms)

    for arm in arms.values():
        show_clip(arm, "reload")
    scene = bpy.context.scene
    scene.frame_start, scene.frame_end = 0, RELOAD_LENGTH
    scene.frame_set(0)
    for c in bpy.data.collections:
        c.hide_render = False
        if c.name.startswith("Viewmodel") and c.name != "Viewmodel_556":
            c.hide_viewport = True
    bpy.ops.wm.save_as_mainfile(filepath=BLEND_PATH, compress=True)
    bpy.ops.file.make_paths_relative()
    bpy.ops.wm.save_mainfile(compress=True)
    print("wrote", os.path.relpath(BLEND_PATH, K.REPO))


if __name__ == "__main__" or "--background" in sys.argv:
    main()
