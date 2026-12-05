"""The pump action as parts (docs/LOADOUT_V2.md §11 LR8, #133): both receivers — 12 ga and the 2-bore
HESH, whose bore is 1.8 times as wide (33.7 mm against 18.5 mm, D65 (a)) — their barrels, tubes,
forends and shells, and the two stocks, each its own low-poly mesh with sockets; and a first-person
viewmodel per receiver, the arms of Models/Weapons/arms/arms.blend holding it, with idle, the shot and
its cycle (the forend back and forward), one shell going into the tube, and the sights up. Godot
assembles a build's weapon from the parts (Scripts/Fps/WeaponAssembly.cs). It replaces the launcher's
viewmodel as the second core primary.

    python3 tools/blender/pump.py                 # with the `bpy` module (pip install bpy==5.3.0)
    python3 tools/blender/pump.py --renders DIR   # also render the previews into DIR
    blender --background --python tools/blender/pump.py

Writes:

    Models/Weapons/pump/pump_parts.glb          every part, laid out on a grid, with its sockets
    Models/Weapons/pump/pump_<receiver>_fp.glb  the viewmodel rig for one receiver: arms, bones, clips
    tools/blender/Pump.blend                    the same scene, to open and push around by hand

Parts (as Scripts/Sim/WeaponModel.cs names them):

    receiver_<r>          2: 12ga, hesh
    barrel_<r>_<b>        3 a receiver: compact, standard, long
    tube_<r>_<t>          2 a receiver: short, full
    forend_<r>, shell_<r> 1 a receiver: the forend that slides on the tube; a shell, for the reload's hand
    stock_<s>             2: full, pistol_grip

The tube hangs off a ring on the barrel: a barrel has `socket_tube_short` and, if the full tube fits
under it, `socket_tube_full`. A compact barrel is shorter than the full tube, so it has no ring for it,
and a compact barrel with the full tube has no assembly — as the rules give it none (LR-D6).

Axes and origins as tools/blender/rifle.py's: +Y the muzzle, +Z up; a receiver's origin on the bore at
its front face. A tube's origin is its front end, on its axis: it runs back from its ring to the
receiver. A stock's is at the receiver's back, SOCKET_STOCK_ABOVE_BOTTOM above the receiver's bottom,
so one stock fits both receivers. The sights: a notch at the receiver's back (`sight_rear`) and a
bead on a post at the muzzle (`sight_front`), both at the receiver's SIGHT_HEIGHT above the bore.

Bones: `Root`, `Weapon`, `Forend` (a child of Weapon on the tube: the cycle slides it back and
forward), `Shell` (a child of Weapon at the loading port: the shell the reload's hand carries in,
scaled to nothing whenever it is not in the hand), and the arms'. Clips: `idle`, `cycle` (the shot,
then the forend back and forward; Godot stretches it over the receiver's cycle), `reload` (one shell;
played once a shell, D65 (a)), `aim` and `aim_cycle`.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import bpy  # noqa: E402
from mathutils import Euler, Matrix, Vector  # noqa: E402

import weaponkit as K  # noqa: E402
from weaponkit import (Z, attach_matrix, box, chamfered, frame_side, point_of, quad, render,  # noqa: E402
                       show_clip, workbench, yring)

OUT_DIR = os.path.join(K.REPO, "Models", "Weapons", "pump")
PARTS_GLB = os.path.join(OUT_DIR, "pump_parts.glb")
BLEND_PATH = os.path.join(K.HERE, "Pump.blend")

RECEIVERS = ("12ga", "hesh")
BARRELS = ("compact", "standard", "long")
TUBES = ("short", "full")
STOCKS = ("full", "pistol_grip")

# Per receiver, in metres from the receiver's origin. 12 ga is 18.5 mm across the bore; a 2-bore 33.7 mm.
#   length, top, bottom, half      the receiver
#   bore, barrel                   bore and barrel radii
#   barrel_ends                    per barrel
#   tube                           tube radius, and its axis below the bore; tube_ends per tube
#   forend                         its radius, its rest from the receiver's face (back, front), and its stroke
#   shell                          a shell's radius and length
#   kick                           the shot: back [m], up [deg]
RECEIVER = {
    "12ga": dict(length=0.170, top=0.020, bottom=-0.050, half=0.0165, bore=0.00925, barrel=0.0115,
                 barrel_ends=(0.230, 0.352, 0.452), tube=0.0105, tube_z=-0.0245, tube_ends=(0.172, 0.304),
                 forend=(0.019, 0.080, 0.165, 0.070), shell=(0.0093, 0.066), kick=(0.030, 7.0)),
    "hesh": dict(length=0.202, top=0.032, bottom=-0.074, half=0.0275, bore=0.01685, barrel=0.0205,
                 barrel_ends=(0.208, 0.330, 0.430), tube=0.0185, tube_z=-0.0425, tube_ends=(0.170, 0.290),
                 forend=(0.028, 0.088, 0.168, 0.078), shell=(0.0168, 0.090), kick=(0.050, 12.0)),
}

# Where a stock plugs in: the receiver's back, this far above its bottom.
SOCKET_STOCK_ABOVE_BOTTOM = 0.030

# A tube fits under a barrel when its front is this far short of the muzzle.
TUBE_CLEARANCE = 0.010


def sight_height(r):
    """The sights' line above the bore: just over the receiver's top."""
    return RECEIVER[r]["top"] + 0.004


def tube_fits(r, b, t):
    p = RECEIVER[r]
    return p["tube_ends"][TUBES.index(t)] <= p["barrel_ends"][BARRELS.index(b)] - TUBE_CLEARANCE


AIM_DISTANCE = 0.22
AIM_KICK = 0.6
HIP_POSITION = Vector((0.096, 0.30, -0.105))
HIP_ROTATION = (1.5, 0.0, 3.0)

CYCLE_LENGTH = 30
# The reload's clip is one shell: 0.45 s for 12 ga, 1.25 s for HESH (PrimaryParts.Plan), which Godot
# stretches it over anyway.
SHELL_LENGTH = {"12ga": 14, "hesh": 38}


def make_materials():
    m = K.MATS
    m["metal"] = K.material("PumpMetal", K.srgb(62, 66, 70), metallic=0.1, roughness=0.6)
    m["dark"] = K.material("PumpDark", K.srgb(36, 38, 41), metallic=0.1, roughness=0.6)
    m["polymer"] = K.material("PumpPolymer", K.srgb(52, 56, 52), roughness=0.8)
    m["hesh"] = K.material("PumpHeshMetal", K.srgb(74, 80, 62), metallic=0.1, roughness=0.6)
    m["brass"] = K.material("PumpBrass", K.srgb(196, 160, 96), metallic=0.2, roughness=0.5)
    m["hull"] = K.material("PumpHull", K.srgb(176, 44, 36), roughness=0.5)
    m["hull_hesh"] = K.material("PumpHullHesh", K.srgb(70, 86, 52), roughness=0.6)
    m["band_hesh"] = K.material("PumpBandHesh", K.srgb(214, 176, 40), roughness=0.5)
    m["bead"] = K.material("PumpBead", K.srgb(230, 200, 120), metallic=0.3, roughness=0.4)


def body(r):
    return "hesh" if r == "hesh" else "metal"


def build_receiver(r):
    p = RECEIVER[r]
    part = K.Part("receiver_" + r)
    L, top, bot, hw = p["length"], p["top"], p["bottom"], p["half"]
    m = body(r)
    part.loft([chamfered(-L, hw, top - 0.006, bot + 0.004, 0.006), chamfered(-L + 0.020, hw, top, bot, 0.006),
               chamfered(0.0, hw, top, bot, 0.006)], m)
    # Ejection port on the right, loading port underneath.
    quad(part, [(hw + 0.0004, -L * 0.62, -0.006), (hw + 0.0004, -L * 0.22, -0.006),
                (hw + 0.0004, -L * 0.22, top - 0.010), (hw + 0.0004, -L * 0.62, top - 0.010)], "dark")
    quad(part, [(-hw * 0.7, -L * 0.55, bot - 0.0004), (hw * 0.7, -L * 0.55, bot - 0.0004),
                (hw * 0.7, -0.008, bot - 0.0004), (-hw * 0.7, -0.008, bot - 0.0004)], "dark")
    # The rear sight: a notch on a block at the back of the top.
    sh = sight_height(r)
    for x0, x1 in ((-0.008, -0.0025), (0.0025, 0.008)):
        part.loft(box(x0, x1, -L + 0.010, -L + 0.022, top - 0.001, sh + 0.002), "dark")
    # Trigger guard and trigger, at the back of the bottom.
    ty0 = -L + 0.050
    guard = [Vector((0, y, z)) for y, z in ((ty0, bot), (ty0 - 0.002, bot - 0.020), (ty0 + 0.010, bot - 0.030),
                                             (ty0 + 0.044, bot - 0.030), (ty0 + 0.050, bot - 0.002))]
    part.sweep(guard, 0.0045, 0.0022, "dark")
    trig = [Vector((0, y, z)) for y, z in ((ty0 + 0.020, bot), (ty0 + 0.018, bot - 0.010),
                                            (ty0 + 0.014, bot - 0.018))]
    part.sweep(trig, 0.003, 0.0018, "dark")
    # Pins, and the slide release.
    for y in (-L + 0.030, -L * 0.45):
        part.cylinder(Vector((-hw - 0.002, y, bot + 0.012)), Vector((hw + 0.002, y, bot + 0.012)), 0.0028, 6, "dark")
    part.loft(box(-hw - 0.003, -hw, ty0 + 0.054, ty0 + 0.064, bot + 0.004, bot + 0.010), "dark")
    part.point("socket_barrel", (0, 0, 0))
    part.point("socket_stock", (0, -L, bot + SOCKET_STOCK_ABOVE_BOTTOM))
    part.point("socket_forend", (0, p["forend"][1], p["tube_z"]))
    part.point("socket_shell", (0, -L * 0.40, p["tube_z"]))
    part.point("sight_rear", (0, -L + 0.016, sh))
    part.point("grip", (0, -L + 0.010, bot - 0.040))
    return part


def build_barrel(r, b):
    p = RECEIVER[r]
    part = K.Part(f"barrel_{r}_{b}")
    end = p["barrel_ends"][BARRELS.index(b)]
    rad, bore = p["barrel"], p["bore"]
    n = 10
    m = body(r)
    part.loft([yring(0.0, rad, n), yring(end - 0.012, rad, n), yring(end - 0.012, rad * 1.08, n),
               yring(end, rad * 1.08, n), yring(end, bore, n), yring(end - 0.020, bore, n)], m, cap_start=False,
              cap_end=True)
    # The vent rib along the top, and the bead's post at its end, up to the sights' line.
    sh = sight_height(r)
    rib = rad + 0.004
    part.loft(box(-0.003, 0.003, 0.004, end - 0.004, rad * 0.8, rib), "dark")
    part.loft(box(-0.0015, 0.0015, end - 0.010, end - 0.006, rib, sh - 0.0020), "dark")
    part.loft(box(-0.0022, 0.0022, end - 0.0102, end - 0.0058, sh - 0.0022, sh + 0.0022), "bead")
    part.point("muzzle", (0, end, 0))
    part.point("sight_front", (0, end - 0.008, sh))
    for t in TUBES:
        if tube_fits(r, b, t):
            part.point("socket_tube_" + t, (0, p["tube_ends"][TUBES.index(t)], p["tube_z"]))
    return part


def build_tube(r, t):
    p = RECEIVER[r]
    part = K.Part(f"tube_{r}_{t}")
    length = p["tube_ends"][TUBES.index(t)]
    rad = p["tube"]
    n = 10
    m = body(r)
    part.loft([yring(-length, rad, n), yring(-0.010, rad, n), yring(-0.010, rad * 1.12, n), yring(0.004, rad * 1.12, n)],
              m, cap_start=False, cap_end=True)
    # The band that clamps the tube's front to the barrel.
    up = -p["tube_z"] + p["barrel"]
    part.loft(box(-rad * 0.9, rad * 0.9, -0.022, -0.012, -rad * 0.6, up), "dark")
    return part


def build_forend(r):
    p = RECEIVER[r]
    part = K.Part("forend_" + r)
    rad, f0, f1, stroke = p["forend"]
    length = f1 - f0
    n = 10
    # Ribbed: the rings step in and out along it.
    rings = []
    k = 6
    for i in range(k + 1):
        y = length * i / k
        rr = rad if i % 2 == 0 else rad * 0.94
        rings.append(yring(y, rr, n))
    part.loft(rings, "polymer")
    # The action bars, back along either side of the tube into the receiver.
    for x in (-p["tube"] - 0.0015, p["tube"] + 0.0005):
        part.loft(box(x, x + 0.001, -stroke - 0.010, 0.010, -0.003, 0.003), "dark")
    part.point("grip_forend", (0, length * 0.5, 0))
    return part


def build_shell(r):
    p = RECEIVER[r]
    part = K.Part("shell_" + r, "Shell")
    rad, length = p["shell"]
    n = 8
    part.loft([yring(0.0, rad * 1.06, n), yring(0.003, rad * 1.06, n), yring(0.003, rad, n), yring(length * 0.25, rad, n)],
              "brass", cap_start=True, cap_end=False)
    hull = "hull_hesh" if r == "hesh" else "hull"
    part.loft([yring(length * 0.25, rad, n), yring(length, rad, n)], hull, cap_start=False, cap_end=True)
    if r == "hesh":
        part.loft([yring(length * 0.55, rad * 1.01, n), yring(length * 0.68, rad * 1.01, n)], "band_hesh",
                  cap_start=False, cap_end=False)
    return part


def build_stock(s):
    part = K.Part("stock_" + s)
    # Both have the same pistol grip, so the hand holds either the same way.
    grip = []
    for t in (0.0, 0.5, 1.0):
        z = -SOCKET_STOCK_ABOVE_BOTTOM - 0.002 - 0.082 * t
        dy = -0.016 * t
        grip.append([Vector((x, y + dy, z)) for x, y in ((0.010, 0.040), (0.010, 0.004), (0.007, 0.000), (-0.007, 0.000),
                                                         (-0.010, 0.004), (-0.010, 0.040))])
    part.loft(grip, "polymer")
    if s == "full":
        rings = [(0.0, 0.016, 0.012, -0.028), (-0.060, 0.016, 0.012, -0.040), (-0.150, 0.017, 0.010, -0.070),
                 (-0.205, 0.018, 0.009, -0.084)]
        part.loft([chamfered(y, w, top, bot, 0.006) for y, w, top, bot in rings], "polymer")
        part.loft([chamfered(-0.205, 0.019, 0.011, -0.086, 0.007), chamfered(-0.220, 0.019, 0.011, -0.086, 0.007)],
                  "dark")
    else:
        # An end cap where a stock would go, and a sling loop.
        part.loft([chamfered(0.0, 0.014, 0.012, -0.026, 0.004), chamfered(-0.012, 0.012, 0.008, -0.022, 0.004)], "dark")
        loop = [Vector((0, -0.010 + 0.008 * math.cos(a), -0.004 + 0.008 * math.sin(a)))
                for a in [math.pi * k / 4 for k in range(2, 7)]]
        part.sweep(loop, 0.002, 0.0015, "dark")
    return part


def build_parts():
    out = {}
    for r in RECEIVERS:
        for part in [build_receiver(r)] + [build_barrel(r, b) for b in BARRELS] + [build_tube(r, t) for t in TUBES] + \
                [build_forend(r), build_shell(r)]:
            out[part.name] = part
    for s in STOCKS:
        part = build_stock(s)
        out[part.name] = part
    return out


def finish_parts(parts):
    objs = {}
    rows = {"receiver": 0, "barrel": 1, "tube": 2, "forend": 3, "shell": 3, "stock": 4}
    columns = {}
    for name, part in parts.items():
        obj = part.finish()
        row = rows[name.split("_")[0]]
        col = columns.get(row, 0)
        columns[row] = col + 1
        obj.location = (0.0, col * 0.62, -row * 0.24)
        objs[name] = obj
    return objs


def placements(objs, r, b, s, t):
    """Each part of a build in the weapon's space, as Godot places it; None when its tube has no ring."""
    rec = objs[f"receiver_{r}"]
    barrel = objs[f"barrel_{r}_{b}"]
    ring = point_of(barrel, "socket_tube_" + t)
    if ring is None:
        return None
    at_barrel = point_of(rec, "socket_barrel")
    return {
        rec.name: Matrix.Identity(4),
        barrel.name: at_barrel,
        f"stock_{s}": point_of(rec, "socket_stock"),
        f"tube_{r}_{t}": at_barrel @ ring,
        f"forend_{r}": point_of(rec, "socket_forend"),
    }


def build_triangles(objs, r, b, s, t):
    return sum(K.triangles(objs[n]) for n in placements(objs, r, b, s, t))


def assemble(objs, build, frame, coll, suffix):
    out = []
    for name, at in placements(objs, *build).items():
        dup = bpy.data.objects.new(f"{name}.{suffix}", objs[name].data)
        coll.objects.link(dup)
        dup.matrix_world = frame @ at
        out.append(dup)
    return out


# --------------------------------------------------------------------------------------------
# The viewmodel


def hip_frame():
    return Matrix.LocRotScale(HIP_POSITION, Euler([math.radians(a) for a in HIP_ROTATION], "XYZ"), None)


def aim_frame(objs, r):
    rear = point_of(objs[f"receiver_{r}"], "sight_rear").to_translation()
    return Matrix.Translation(Vector((0, AIM_DISTANCE, 0)) - rear)


def weapon_bones(r, objs):
    rec = objs[f"receiver_{r}"]

    def add(arm, frame, parent):
        up = frame.to_3x3() @ Z
        K.add_bone(arm, "Weapon", frame @ Vector((0, 0, 0)), frame @ Vector((0, 0.12, 0)), parent, up)
        for bone, socket in (("Forend", "socket_forend"), ("Shell", "socket_shell")):
            at = point_of(rec, socket).to_translation()
            K.add_bone(arm, bone, frame @ at, frame @ (at + Vector((0, 0.05, 0))), "Weapon", up)
    return add


def grips(r):
    """The hands' holds: the right on the pistol grip, in the weapon's space; the left round the forend and
    round a shell, each in its own space."""
    p = RECEIVER[r]
    L, bot = p["length"], p["bottom"]
    rad = p["forend"][0]
    right = (Vector((0.026, -L - 0.004, bot - 0.002)), Vector((-0.15, 0.85, -0.50)), Vector((-1.0, 0.0, 0.0)))
    forend = (Vector((-rad - 0.014, 0.020, -rad - 0.012)), Vector((0.62, 0.74, 0.26)), Vector((-0.1, 0.0, 1.0)))
    shell = (Vector((-0.012, -0.050, -0.022)), Vector((0.15, 0.95, 0.25)), Vector((0.2, 0.0, 1.0)))
    return right, forend, shell


def build_viewmodel(r, objs):
    arms_obj, src_bones = K.import_arms()
    bones = K.place_arms(arms_obj, src_bones)
    arm = K.new_armature(f"PumpRig_{r}")
    K.edit_mode(arm)
    K.add_bone(arm, "Root", Vector((0, 0, 0)), Vector((0, 0.05, 0)), None, Z, deform=True)
    frame = hip_frame()
    weapon_bones(r, objs)(arm, frame, "Root")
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
        eb = K.add_bone(arm, "IK.Hand." + side, palm.head.copy(), palm.tail.copy(), "Weapon" if side == "R" else "Root",
                        palm.z_axis.copy(), deform=False)
        eb.roll = palm.roll
        K.add_bone(arm, "IK.Pole." + side, K.POLES[side], K.POLES[side] + Vector((0, 0.05, 0)), "Root", Z, deform=False)
    K.object_mode()
    K.skin(arms_obj, arm)
    arms_obj.name = f"Arms_{r}"
    for side in ("L", "R"):
        ik = arm.pose.bones["Forearm." + side].constraints.new("IK")
        ik.target, ik.subtarget = arm, "IK.Hand." + side
        ik.pole_target, ik.pole_subtarget = arm, "IK.Pole." + side
        ik.chain_count = 2
        cr = arm.pose.bones["Palm." + side].constraints.new("COPY_ROTATION")
        cr.target, cr.subtarget = arm, "IK.Hand." + side
    wf = bpy.data.objects.new(f"WeaponFrame__{r}", None)
    bpy.context.scene.collection.objects.link(wf)
    wf.empty_display_size = 0.03
    wf.matrix_world = frame
    return arm, arms_obj, wf


def tracks_idle():
    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "smooth"), (30, (0.0, 0.0, -0.002), "smooth"), (60, (0, 0, 0), "smooth")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "smooth"), (30, (-0.4, 0.0, 0.2), "smooth"), (60, (0, 0, 0), "smooth")]),
    }


# The shot and the cycle, in frames of CYCLE_LENGTH.
CYCLE = dict(kick=(0, 2, 7), back=(8, 14), forward=(16, 21), settle=26)


def tracks_cycle(r, kick=1.0):
    back, up = RECEIVER[r]["kick"]
    stroke = RECEIVER[r]["forend"][3]
    c = CYCLE

    def k(v):
        return tuple(x * kick for x in v)

    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "linear"), (c["kick"][1], k((0.0, -back, back * 0.35)), "out"),
                               (c["kick"][2], k((0.0, -back * 0.3, back * 0.1)), "smooth"),
                               (c["back"][1], (0.0, -0.010, 0.004), "smooth"), (c["forward"][1], (0.0, 0.004, 0.0), "smooth"),
                               (c["settle"], (0, 0, 0), "smooth"), (CYCLE_LENGTH, (0, 0, 0), "linear")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "linear"), (c["kick"][1], k((up, 0.8, -0.6)), "out"),
                               (c["kick"][2], k((up * 0.3, 0.2, 0.0)), "smooth"),
                               (c["back"][1], (1.5, 0.0, 0.0), "smooth"), (c["forward"][1], (-0.6, 0.0, 0.0), "smooth"),
                               (c["settle"], (0, 0, 0), "smooth"), (CYCLE_LENGTH, (0, 0, 0), "linear")]),
        "Forend": K.Track([(0, (0.0,), "linear"), (c["back"][0], (0.0,), "linear"), (c["back"][1], (-stroke,), "smooth"),
                           (c["forward"][0], (-stroke,), "linear"), (c["forward"][1], (0.0,), "smooth"),
                           (CYCLE_LENGTH, (0.0,), "linear")]),
    }


def tracks_reload(r):
    n = SHELL_LENGTH[r]

    def at(t):
        return round(n * t)

    roll = (4.0, 10.0, 6.0)
    return {
        "Weapon.loc": K.Track([(0, (0, 0, 0), "linear"), (at(0.2), (-0.010, 0.0, 0.012), "smooth"),
                               (at(0.8), (-0.010, 0.0, 0.012), "linear"), (n, (0, 0, 0), "smooth")]),
        "Weapon.rot": K.Track([(0, (0, 0, 0), "linear"), (at(0.2), roll, "smooth"), (at(0.62), roll, "linear"),
                               (at(0.70), (roll[0] + 1.5, roll[1], roll[2]), "out"), (at(0.8), roll, "smooth"),
                               (n, (0, 0, 0), "smooth")]),
    }


def key_weapon(arm, tracks, length, base=None):
    for f in range(length + 1):
        wl, wr = tracks.get("Weapon.loc"), tracks.get("Weapon.rot")
        loc = Vector(wl.at(f) if wl else (0, 0, 0))
        rot = Euler([math.radians(a) for a in (wr.at(f) if wr else (0, 0, 0))], "XYZ").to_quaternion()
        if base is not None:
            loc, rot, _ = (base @ Matrix.LocRotScale(loc, rot, None)).decompose()
        K.key_pose(arm.pose.bones["Weapon"], f, loc=loc, rot=rot)
        fe = tracks.get("Forend")
        K.key_pose(arm.pose.bones["Forend"], f, loc=(0, fe.at(f)[0] if fe else 0.0, 0), rot=(0, 0, 0))


class ShellPath:
    """The shell in the reload's hand: hidden, then up from low on the left in the hand, under the loading
    port, pushed in and forward into the tube, hidden there."""

    def __init__(self, arm, r):
        n = SHELL_LENGTH[r]
        self.arm = arm
        self.n = n
        weapon_rest = arm.data.bones["Weapon"].matrix_local
        port = weapon_rest.inverted() @ arm.data.bones["Shell"].matrix_local
        below = K.on_bone("Weapon", port @ Matrix.Translation((0, -0.010, -0.040)))
        inside = K.on_bone("Weapon", port @ Matrix.Translation((0, 0.030, 0.0)))
        pouch = K.fixed(Matrix.LocRotScale(Vector((-0.10, 0.26, -0.40)), Euler((math.radians(-30), 0, math.radians(30))),
                                           None))
        self.shown = (round(n * 0.15), round(n * 0.72))
        self.timeline = [(0, pouch), (round(n * 0.25), pouch), (round(n * 0.52), below), (round(n * 0.70), inside),
                         (n, inside)]

    def at(self, f):
        return K.follow(self.arm, self.timeline, f)

    def visible(self, f):
        return 1.0 if self.shown[0] <= f < self.shown[1] else 0.0


def key_shell(arm, path, length):
    scene = bpy.context.scene
    pb = arm.pose.bones["Shell"]
    for f in range(length + 1):
        scene.frame_set(f)
        if path is None:
            K.key_pose(pb, f, loc=(0, 0, 0), rot=(0, 0, 0), scale=0.0)
            continue
        loc, rot, _ = K.basis_for(arm, "Shell", path.at(f)).decompose()
        K.key_pose(pb, f, loc=loc, rot=rot, scale=path.visible(f))


def animate_viewmodel(arm, r, objs):
    scene = bpy.context.scene
    frame = hip_frame()
    weapon_rest = arm.data.bones["Weapon"].matrix_local
    forend_rest = arm.data.bones["Forend"].matrix_local
    shell_rest = arm.data.bones["Shell"].matrix_local
    right_grip, forend_grip, shell_grip = grips(r)

    def grip(spec_frame, wrist, fingers, normal, side):
        rot = spec_frame.to_3x3()
        return K.hand_matrix(arm, side, spec_frame @ wrist, rot @ fingers, rot @ normal)

    right = grip(frame, *right_grip, "R")
    right_loc, right_rot, _ = (arm.data.bones["IK.Hand.R"].matrix_local.inverted() @ right).decompose()
    on_forend = K.on_bone("Forend", forend_rest.inverted() @ grip(forend_rest, *forend_grip, "L"))
    path = ShellPath(arm, r)
    shell_off = shell_rest.inverted() @ grip(shell_rest, *shell_grip, "L")
    on_shell = lambda arm_: path.at(scene.frame_current) @ shell_off  # noqa: E731

    for side, (loc, rot) in (("R", (right_loc, right_rot)),
                             ("L", K.basis_for(arm, "IK.Hand.L", on_forend(arm)).decompose()[:2])):
        pb = arm.pose.bones["IK.Hand." + side]
        pb.rotation_mode = "QUATERNION"
        pb.location, pb.rotation_quaternion = loc, rot
    K.tune_poles(arm)

    n = SHELL_LENGTH[r]
    trigger = [(0, "trigger_r"), (3, "trigger_r"), (6, "grip_r")]
    aimed = weapon_rest.inverted() @ aim_frame(objs, r)
    clips = {
        "idle_loop": (60, tracks_idle(), None, [(0, on_forend), (60, on_forend)], [(0, "grip_r")], [(0, "guard_l")], None),
        "cycle": (CYCLE_LENGTH, tracks_cycle(r), None, [(0, on_forend), (CYCLE_LENGTH, on_forend)], trigger,
                  [(0, "guard_l")], None),
        "reload": (n, tracks_reload(r), None,
                   [(0, on_forend), (round(n * 0.18), on_shell), (round(n * 0.72), on_shell), (n, on_forend)],
                   [(0, "grip_r")],
                   [(0, "guard_l"), (round(n * 0.18), "shell_l"), (round(n * 0.72), "shell_l"), (n, "guard_l")], path),
        "aim": (1, {}, aimed, [(0, on_forend), (1, on_forend)], [(0, "grip_r")], [(0, "guard_l")], None),
        "aim_cycle": (CYCLE_LENGTH, tracks_cycle(r, AIM_KICK), aimed, [(0, on_forend), (CYCLE_LENGTH, on_forend)],
                      trigger, [(0, "guard_l")], None),
    }
    for name, (length, tracks, base, left, fingers_r, fingers_l, shell) in clips.items():
        action = K.new_action(arm, f"Pump{r}.{name}")
        key_weapon(arm, tracks, length, base)
        for f in (0, length):
            K.key_pose(arm.pose.bones["IK.Hand.R"], f, loc=right_loc, rot=right_rot)
        K.key_fingers(arm, "R", fingers_r, length)
        K.key_fingers(arm, "L", fingers_l, length)
        K.key_all(arm, length)
        key_shell(arm, shell, length)
        target = arm.pose.bones["IK.Hand.L"]
        for f in range(length + 1):
            scene.frame_set(f)
            m = K.follow(arm, left, f)
            loc, rot, _ = K.basis_for(arm, "IK.Hand.L", m).decompose()
            K.key_pose(target, f, loc=loc, rot=rot)
        K.stash(arm, action, name, length)


def weapon_pose(arm):
    return arm.pose.bones["Weapon"].matrix @ arm.data.bones["Weapon"].matrix_local.inverted() @ hip_frame()


def report(arms, objs):
    def godot(v):
        return f"({v.x:+.4f}, {v.z:+.4f}, {-v.y:+.4f})"

    for r in RECEIVERS:
        arm = arms[r]
        show_clip(arm, "aim")
        w = weapon_pose(arm)
        rear = point_of(objs[f"receiver_{r}"], "sight_rear").to_translation()
        for b in BARRELS:
            front = (point_of(objs[f"receiver_{r}"], "socket_barrel")
                     @ point_of(objs[f"barrel_{r}_{b}"], "sight_front")).to_translation()
            print(f"aimed {r} {b:<8}: rear {godot(w @ rear)} front {godot(w @ front)} (Godot, from the eye)")


PREVIEW_BUILDS = [
    ("12 ga standard full", ("12ga", "standard", "full", "full")),
    ("12 ga compact short pistol grip", ("12ga", "compact", "pistol_grip", "short")),
    ("12 ga long full", ("12ga", "long", "full", "full")),
    ("HESH standard full", ("hesh", "standard", "full", "full")),
    ("HESH compact short", ("hesh", "compact", "full", "short")),
    ("HESH long full pistol grip", ("hesh", "long", "pistol_grip", "full")),
]


def renders(out_dir, arms):
    os.makedirs(out_dir, exist_ok=True)
    scene = bpy.context.scene
    workbench(scene)
    for coll_name, file_name, width in (("Parts", "pump-parts.png", 1600), ("Builds", "pump-builds.png", 1400)):
        coll = bpy.data.collections[coll_name]
        for c in bpy.data.collections:
            c.hide_render = c.name != coll_name
        cam, height = frame_side(coll_name + "Camera", [o for o in coll.objects if o.type == "MESH"], width)
        render(os.path.join(out_dir, file_name), cam, width, height)
    workbench(scene, background=(0.47, 0.55, 0.63))
    eye = bpy.data.objects["Eye"]
    for r in RECEIVERS:
        for c in bpy.data.collections:
            c.hide_render = c.name != f"Viewmodel_{r}"
        n = SHELL_LENGTH[r]
        for clip, f in (("idle_loop", 0), ("cycle", CYCLE["back"][1]), ("aim", 0), ("reload", round(n * 0.5))):
            show_clip(arms[r], clip, f)
            render(os.path.join(out_dir, f"pump-eye-{r}-{clip}-{f}.png"), eye, 640, 360)


def hold(objs, arm, r, build, coll):
    frame = hip_frame()
    placed = placements(objs, r, *build)
    placed[f"shell_{r}"] = point_of(objs[f"receiver_{r}"], "socket_shell")
    for name, at in placed.items():
        dup = bpy.data.objects.new(f"{name}.held_{r}", objs[name].data)
        coll.objects.link(dup)
        bone = "Forend" if name.startswith("forend") else "Shell" if name.startswith("shell") else "Weapon"
        attach_matrix(dup, arm, bone, frame @ at)


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    render_dir = args[args.index("--renders") + 1] if "--renders" in args else None

    K.reset_scene()
    make_materials()
    parts = build_parts()
    objs = finish_parts(parts)
    part_objs = list(objs.values()) + [e for p in parts.values() for e in p.empties]
    K.collect("Parts", part_objs)

    worst, valid, refused = (0, None), 0, []
    for r in RECEIVERS:
        for b in BARRELS:
            for s in STOCKS:
                for t in TUBES:
                    if placements(objs, r, b, s, t) is None:
                        refused.append(f"{r} {b} {s} {t}")
                        continue
                    valid += 1
                    worst = max(worst, (build_triangles(objs, r, b, s, t), (r, b, s, t)))
    print(f"{valid} builds assemble; no assembly for: {', '.join(refused)}")
    print(f"the most triangles: {worst[0]} ({' '.join(worst[1])}); budget 2000")
    for name, obj in objs.items():
        print(f"  {name:<24} {K.triangles(obj):>4} triangles")

    builds = bpy.data.collections.new("Builds")
    bpy.context.scene.collection.children.link(builds)
    z = 0.0
    for label, build in PREVIEW_BUILDS:
        assemble(objs, build, Matrix.Translation((0, 0, z - 4.0)), builds, label.replace(" ", "_"))
        z -= 0.24 if build[0] == "hesh" else 0.20

    arms = {}
    for r in RECEIVERS:
        arm, arms_obj, wf = build_viewmodel(r, objs)
        coll = K.collect(f"Viewmodel_{r}", [arm, arms_obj, wf])
        animate_viewmodel(arm, r, objs)
        arms[r] = arm
        K.export(os.path.join(OUT_DIR, f"pump_{r}_fp.glb"), [arm, arms_obj, wf])
        hold(objs, arm, r, ("standard", "full", "full"), coll)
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
        renders(render_dir, arms)

    for arm in arms.values():
        show_clip(arm, "cycle")
    scene = bpy.context.scene
    scene.frame_start, scene.frame_end = 0, CYCLE_LENGTH
    scene.frame_set(0)
    for c in bpy.data.collections:
        c.hide_render = False
        if c.name == "Viewmodel_hesh":
            c.hide_viewport = True
    bpy.ops.wm.save_as_mainfile(filepath=BLEND_PATH, compress=True)
    bpy.ops.file.make_paths_relative()
    bpy.ops.wm.save_mainfile(compress=True)
    print("wrote", os.path.relpath(BLEND_PATH, K.REPO))


if __name__ == "__main__" or "--background" in sys.argv:
    main()
