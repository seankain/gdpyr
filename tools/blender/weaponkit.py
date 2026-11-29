"""Shared pieces of the weapon generators (tools/blender/rifle.py, tools/blender/pump.py): flat-shaded
low-poly parts built as bmesh lofts, bones, keyed tracks, the arms of Models/Weapons/arms/arms.blend
posed by IK, and the glTF export. Taken from tools/blender/launcher.py, which keeps its own copies
so that its output does not change; the conventions are the same:

    Blender +Y is where the muzzle points, +Z up, +X right. The exporter's (x, y, z) -> (x, z, -y)
    turns the muzzle to Godot's forward (-Z).

A part is one object with its own origin at the point it plugs in by, and its sockets — where the
next part plugs in — as empties parented to it, named `socket_*`; other named points (`muzzle`,
`sight_*`) are empties too. Godot reads the meshes and the empties' transforms
(Scripts/Fps/WeaponAssembly.cs) and builds a weapon from the parts a build names.

Not run on its own.
"""

import math
import os

import bpy  # first: the pip `bpy` module puts bmesh and mathutils on the path

import bmesh
from mathutils import Euler, Matrix, Quaternion, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "..", ".."))
ARMS_BLEND = os.path.join(REPO, "Models", "Weapons", "arms", "arms.blend")

FPS = 30

# The viewmodel's own vertical field of view [deg] (WeaponDefinition.ViewmodelFovDegrees): the
# launcher's, so every viewmodel is framed alike.
VIEW_FOV = 55.0

MATS = {}

# The arms, as launcher.py places them: each arm moved bodily so its shoulder is here (from the eye),
# scaled by ARM_SCALE and its hand again by HAND_SCALE about the wrist; the elbows pulled toward POLES.
SHOULDERS = {"L": Vector((-0.18, 0.02, -0.29)), "R": Vector((0.21, -0.07, -0.31))}
ARM_SCALE = 0.9
HAND_SCALE = 0.8
POLES = {"L": Vector((-0.55, 0.25, -0.75)), "R": Vector((0.45, 0.0, -1.0))}

X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))

def srgb(r, g, b):
    """A colour as an artist picks it (sRGB, 0-255), as Blender stores it (linear)."""

    def lin(c):
        c /= 255.0
        return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4

    return (lin(r), lin(g), lin(b), 1.0)


def material(name, rgba, metallic=0.0, roughness=0.6):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = rgba
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    mat.diffuse_color = rgba
    return mat


def ring(center, u, v, ru, rv, n, phase=0.0):
    """n points round `center` in the plane of u and v, an ellipse of radii ru and rv."""
    pts = []
    for i in range(n):
        a = phase + 2.0 * math.pi * i / n
        pts.append(center + u * (ru * math.cos(a)) + v * (rv * math.sin(a)))
    return pts



def yring(y, r, n, phase=None, cx=0.0, cz=0.0):
    """A ring across the bore axis at `y`. The default phase puts a flat on top."""
    if phase is None:
        phase = math.pi / n
    return ring(Vector((cx, y, cz)), X, Z, r, r, n, phase)


def chamfered(y, w, top, bottom, c, cx=0.0):
    """A rectangle across the Y axis with its corners cut: eight points, anticlockwise in X-Z."""
    return [Vector(p) for p in (
        (cx + w, y, bottom + c), (cx + w, y, top - c), (cx + w - c, y, top), (cx - w + c, y, top),
        (cx - w, y, top - c), (cx - w, y, bottom + c), (cx - w + c, y, bottom), (cx + w - c, y, bottom))]


def box(x0, x1, y0, y1, z0, z1):
    """A box as two four-point rings along Y."""
    return [[Vector((x1, y, z0)), Vector((x1, y, z1)), Vector((x0, y, z1)), Vector((x0, y, z0))] for y in (y0, y1)]


class Part:
    """
    One piece of the weapon under construction: a bmesh, the bone it rides on, its faces'
    materials, and its named points (sockets) in its own space.
    """

    def __init__(self, name, bone="Weapon"):
        self.name = name
        self.bone = bone
        self.bm = bmesh.new()
        self.slots = []
        self.points = []

    def point(self, name, at, rot=None):
        """A named point in the part's own space: a socket another part plugs into, the muzzle, a sight."""
        m = Matrix.Translation(Vector(at))
        if rot is not None:
            m = m @ Euler([math.radians(a) for a in rot], "XYZ").to_matrix().to_4x4()
        self.points.append((name, m))

    def slot(self, key):
        if key not in self.slots:
            self.slots.append(key)
        return self.slots.index(key)

    def loft(self, rings, mat, cap_start=True, cap_end=True, closed=True):
        """Quads between consecutive rings, all of one length; caps across the first and last."""
        bm = self.bm
        idx = self.slot(mat)
        verts = [[bm.verts.new(p) for p in r] for r in rings]
        n = len(rings[0])
        faces = []
        for a, b in zip(verts, verts[1:]):
            for i in range(n if closed else n - 1):
                j = (i + 1) % n
                faces.append(bm.faces.new((a[i], a[j], b[j], b[i])))
        if cap_start:
            faces.append(bm.faces.new(list(reversed(verts[0]))))
        if cap_end:
            faces.append(bm.faces.new(verts[-1]))
        for f in faces:
            f.material_index = idx
        return faces

    def sweep(self, path, half_width, half_thickness, mat, axis=X, caps=True):
        """A bar of rectangular section along `path` (points in the plane normal to `axis`)."""
        rings = []
        for i, p in enumerate(path):
            a = path[max(i - 1, 0)]
            b = path[min(i + 1, len(path) - 1)]
            t = (b - a).normalized()
            nrm = axis.cross(t).normalized()
            rings.append([p + axis * half_width + nrm * half_thickness, p - axis * half_width + nrm * half_thickness,
                          p - axis * half_width - nrm * half_thickness, p + axis * half_width - nrm * half_thickness])
        return self.loft(rings, mat, caps, caps)

    def cylinder(self, a, b, r, n, mat, phase=0.0):
        """A closed prism of n sides from point a to point b."""
        axis = (b - a).normalized()
        u = axis.orthogonal().normalized()
        v = axis.cross(u)
        return self.loft([ring(a, u, v, r, r, n, phase), ring(b, u, v, r, r, n, phase)], mat)

    def finish(self):
        bm = self.bm
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        mesh = bpy.data.meshes.new(self.name)
        bm.to_mesh(mesh)
        bm.free()
        for key in self.slots:
            mesh.materials.append(MATS[key])
        for poly in mesh.polygons:
            poly.use_smooth = False
        obj = bpy.data.objects.new(self.name, mesh)
        bpy.context.scene.collection.objects.link(obj)
        self.empties = []
        for name, m in self.points:
            e = bpy.data.objects.new(name + "__" + self.name, None)
            bpy.context.scene.collection.objects.link(e)
            e.empty_display_size = 0.01
            e.empty_display_type = "ARROWS"
            e.parent = obj
            e.matrix_parent_inverse = Matrix.Identity(4)
            e.matrix_basis = m
            self.empties.append(e)
        return obj


def triangles(obj):
    """Triangles in a mesh object, as Godot will draw it."""
    return sum(len(p.vertices) - 2 for p in obj.data.polygons)


def point_name(empty):
    """
    An empty's point name. Blender names are unique, so a part's points carry its name after a
    double underscore — `socket_barrel__receiver_556` — which Godot keeps (it would turn a dot into
    an underscore) and Scripts/Fps/WeaponAssembly.cs cuts off.
    """
    return empty.name.split("__")[0]


def new_armature(name):
    data = bpy.data.armatures.new(name)
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    data.display_type = "STICK"
    obj.show_in_front = True
    return obj


def edit_mode(obj):
    bpy.context.view_layer.objects.active = obj
    for o in bpy.context.view_layer.objects:
        o.select_set(o is obj)
    bpy.ops.object.mode_set(mode="EDIT")


def object_mode():
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")


def add_bone(arm, name, head, tail, parent=None, up=Z, deform=True, connect=False):
    eb = arm.data.edit_bones.new(name)
    eb.head = head
    eb.tail = tail
    eb.align_roll(up)
    eb.use_deform = deform
    if parent:
        eb.parent = arm.data.edit_bones[parent]
        eb.use_connect = connect
    return eb


def skin(mesh_obj, arm):
    mesh_obj.parent = arm
    mod = mesh_obj.modifiers.new("Armature", "ARMATURE")
    mod.object = arm


# --------------------------------------------------------------------------------------------
# Animation helpers


def smooth(t):
    t = min(max(t, 0.0), 1.0)
    return t * t * (3 - 2 * t)


def ease_out(t):
    t = min(max(t, 0.0), 1.0)
    return 1 - (1 - t) ** 3


def ease_in(t):
    t = min(max(t, 0.0), 1.0)
    return t ** 3


class Track:
    """A value through time from (frame, value, easing-into-it) keys; values are floats or tuples."""

    def __init__(self, keys):
        self.keys = keys

    def at(self, f):
        keys = self.keys
        if f <= keys[0][0]:
            return keys[0][1]
        for (f0, v0, _), (f1, v1, ease) in zip(keys, keys[1:]):
            if f0 <= f <= f1:
                t = (f - f0) / (f1 - f0) if f1 > f0 else 1.0
                t = {"smooth": smooth, "out": ease_out, "in": ease_in, "linear": lambda x: x,
                     "step": lambda x: 1.0 if x >= 1.0 else 0.0}[ease](t)
                if isinstance(v0, tuple):
                    return tuple(a + (b - a) * t for a, b in zip(v0, v1))
                return v0 + (v1 - v0) * t
        return keys[-1][1]


def key_pose(pb, f, loc=None, rot=None, scale=None):
    """Keys a pose bone: loc in the bone's own axes, rot an XYZ Euler [deg] or a Quaternion."""
    pb.rotation_mode = "QUATERNION"
    if loc is not None:
        pb.location = loc
        pb.keyframe_insert("location", frame=f)
    if rot is not None:
        q = rot if isinstance(rot, Quaternion) else Euler([math.radians(a) for a in rot], "XYZ").to_quaternion()
        pb.rotation_quaternion = q
        pb.keyframe_insert("rotation_quaternion", frame=f)
    if scale is not None:
        pb.scale = (scale, scale, scale)
        pb.keyframe_insert("scale", frame=f)


def new_action(arm, name):
    action = bpy.data.actions.new(name)
    arm.animation_data_create()
    arm.animation_data.action = action
    for pb in arm.pose.bones:
        pb.rotation_mode = "QUATERNION"
        pb.location = (0, 0, 0)
        pb.rotation_quaternion = (1, 0, 0, 0)
        pb.scale = (1, 1, 1)
    return action


def stash(arm, action, track_name, length):
    """Puts the action on an NLA track of its own, named as the glTF animation will be."""
    action.use_fake_user = True
    action.use_frame_range = True
    action.frame_range = (0, length)
    ad = arm.animation_data
    track = ad.nla_tracks.new()
    track.name = track_name
    strip = track.strips.new(track_name, 0, action)
    if hasattr(strip, "action_slot") and action.slots:
        strip.action_slot = action.slots[0]
    strip.action_frame_start, strip.action_frame_end = 0, length
    # Muted while the next action is authored, or its keys would pick up this one's pose.
    track.mute = True
    ad.action = None


def pose_matrix(arm, name):
    """A bone's evaluated pose, in the armature's space, with constraints."""
    return arm.pose.bones[name].matrix.copy()


def basis_for(arm, name, armature_space):
    """The pose-basis a bone needs to sit at `armature_space`, given its parent's current pose."""
    pb = arm.pose.bones[name]
    rest = pb.bone.matrix_local
    if pb.parent is None:
        return rest.inverted() @ armature_space
    parent_rest = pb.parent.bone.matrix_local
    parent_pose = pb.parent.matrix
    return (parent_pose @ parent_rest.inverted() @ rest).inverted() @ armature_space


def blend(a, b, t):
    la, ra, _ = a.decompose()
    lb, rb, _ = b.decompose()
    return Matrix.LocRotScale(la.lerp(lb, t), ra.slerp(rb, t), None)


def follow(arm, timeline, f):
    """
    Where something is at frame f from a timeline of (frame, spec) holds, blending smoothly from
    one spec to the next. A spec is a function of the armature's current (evaluated) pose that
    returns an armature-space matrix, so that something holding the barrel moves with it.
    """
    if f <= timeline[0][0]:
        return timeline[0][1](arm)
    for (f0, s0), (f1, s1) in zip(timeline, timeline[1:]):
        if f0 <= f <= f1:
            if s0 is s1 or f1 <= f0:
                return s1(arm)
            return blend(s0(arm), s1(arm), smooth((f - f0) / (f1 - f0)))
    return timeline[-1][1](arm)


def on_bone(name, offset):
    """A spec: held at `offset` from a bone's pose (scale stripped)."""

    def spec(arm):
        loc, rot, _ = pose_matrix(arm, name).decompose()
        return Matrix.LocRotScale(loc, rot, None) @ offset

    return spec


def fixed(matrix):
    return lambda arm: matrix


def key_all(arm, length):
    """Every bone gets a key at both ends, so an animation leaves nothing of the last one behind."""
    scene = bpy.context.scene
    for f in (0, length):
        scene.frame_set(f)
        for pb in arm.pose.bones:
            for path in ("location", "rotation_quaternion", "scale"):
                pb.keyframe_insert(path, frame=f)


def import_arms():
    """arms.blend's arms, mirrored, as (mesh object in world space, {bone: (head, tail, roll-up, parent, connect)})."""
    with bpy.data.libraries.load(ARMS_BLEND, link=False) as (src, dst):
        dst.objects = [n for n in src.objects if n in ("Arms", "Armature", "ScaleReference")]
    objs = {o.name: o for o in dst.objects if o}
    for o in objs.values():
        bpy.context.scene.collection.objects.link(o)
    src_arm, src_mesh = objs["Armature"], objs["Arms"]
    # The mesh, with its mirror applied and the armature left out, in world space.
    for m in src_mesh.modifiers:
        if m.type == "ARMATURE":
            m.show_viewport = False
    dg = bpy.context.evaluated_depsgraph_get()
    mesh = bpy.data.meshes.new_from_object(src_mesh.evaluated_get(dg), preserve_all_data_layers=True, depsgraph=dg)
    mesh.transform(src_mesh.matrix_world)
    mesh.validate()
    mesh.name = "Arms"
    names = list(src_mesh.vertex_groups.keys())
    mats = list(src_mesh.data.materials)
    bones = {}
    for b in src_arm.data.bones:
        m = src_arm.matrix_world @ b.matrix_local
        bones[b.name] = dict(head=src_arm.matrix_world @ b.head_local, tail=src_arm.matrix_world @ b.tail_local,
                             z=(m.to_3x3() @ Z).normalized(), parent=b.parent.name if b.parent else None,
                             connect=b.use_connect, deform=b.use_deform)
    obj = bpy.data.objects.new("Arms", mesh)
    bpy.context.scene.collection.objects.link(obj)
    if not obj.vertex_groups:  # the names travel with the mesh since Blender 3.0
        for n in names:
            obj.vertex_groups.new(name=n)
    obj.data.materials.clear()
    for m in mats:
        obj.data.materials.append(m)
    # The skin's image, by where it is rather than relative to arms.blend; and wired to the
    # surface's colour, which in arms.blend it is not (Blender's viewport shows an image node
    # either way; a glTF only carries what is connected).
    for img in bpy.data.images:
        if img.filepath.endswith("ArmSkin.png"):
            img.filepath = os.path.join(os.path.dirname(ARMS_BLEND), "ArmSkin.png")
            img.reload()
    for mat in mats:
        if mat and mat.node_tree:
            nodes = mat.node_tree.nodes
            tex = next((n for n in nodes if n.type == "TEX_IMAGE" and n.image), None)
            bsdf = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
            if tex and bsdf and not bsdf.inputs["Base Color"].is_linked:
                mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    for o in objs.values():
        bpy.data.objects.remove(o)
    obj.name = "Arms"
    return obj, bones


def side_of(name):
    return "L" if name.endswith(".L") else "R" if name.endswith(".R") else None


HAND_BONES = ("Palm", "Pinky", "Ring", "Middle", "Index", "Thumb")


def place_arms(mesh_obj, bones):
    """Moves each arm bodily so its shoulder is at SHOULDERS[side], and shrinks the hands."""
    out = {}
    wrist = {}
    transforms = {}
    for side in ("L", "R"):
        shoulder = bones["Bicep." + side]["head"]
        transforms[side] = Matrix.Translation(SHOULDERS[side]) @ Matrix.Scale(ARM_SCALE, 4) @ Matrix.Translation(-shoulder)
        wrist[side] = transforms[side] @ bones["Palm." + side]["head"]

    def hand_scale(p, side, w):
        return wrist[side] + (p - wrist[side]) * (1.0 + (HAND_SCALE - 1.0) * w)

    for name, b in bones.items():
        side = side_of(name)
        if side is None:
            continue
        t = transforms[side]
        head, tail = t @ b["head"], t @ b["tail"]
        if name.split(".")[0].rstrip("0123456789") in HAND_BONES and not name.startswith("IK"):
            head, tail = hand_scale(head, side, 1.0), hand_scale(tail, side, 1.0)
        out[name] = dict(b, head=head, tail=tail)
    # The mesh: by which side its weights are on, and by how much of it is hand.
    groups = {g.index: g.name for g in mesh_obj.vertex_groups}
    for v in mesh_obj.data.vertices:
        w_side = {"L": 0.0, "R": 0.0}
        w_hand = 0.0
        total = 0.0
        for g in v.groups:
            name = groups[g.group]
            s = side_of(name)
            if s:
                w_side[s] += g.weight
                total += g.weight
                if name.split(".")[0].rstrip("0123456789") in HAND_BONES:
                    w_hand += g.weight
        side = "L" if w_side["L"] >= w_side["R"] else "R"
        p = transforms[side] @ v.co
        v.co = hand_scale(p, side, w_hand / total if total else 0.0)
    return out


def tune_poles(arm):
    """The pole angle that puts each elbow on its pole's side, of the four square ones."""
    for side in ("L", "R"):
        ik = arm.pose.bones["Forearm." + side].constraints[0]
        best = None
        for deg in (-90, 0, 90, 180):
            ik.pole_angle = math.radians(deg)
            bpy.context.view_layer.update()
            sh = arm.pose.bones["Bicep." + side].head
            wr = arm.pose.bones["Forearm." + side].tail
            el = arm.pose.bones["Forearm." + side].head
            pole = arm.pose.bones["IK.Pole." + side].head
            mid = (sh + wr) / 2
            axis = (wr - sh).normalized()

            def perp(v):
                return (v - axis * v.dot(axis)).normalized()

            score = perp(el - mid).dot(perp(pole - mid))
            if best is None or score > best[0]:
                best = (score, deg)
        ik.pole_angle = math.radians(best[1])
        print(f"pole angle {side}: {best[1]} deg (alignment {best[0]:.3f})")


def hand_matrix(arm, side, wrist, fingers, palm_normal):
    """An IK target's armature-space matrix: the wrist there, the fingers along `fingers`, the palm facing `palm_normal`."""
    bone = arm.data.bones["Palm." + side]
    rest = bone.matrix_local.to_3x3()
    rest_normal = rest.inverted() @ Vector((0, 0, -1))  # arms.blend's palms face down at rest
    f = fingers.normalized()
    n = (palm_normal - f * palm_normal.dot(f)).normalized()
    local_y = Vector((0, 1, 0))
    ln = (rest_normal - local_y * rest_normal.dot(local_y)).normalized()
    src = Matrix((local_y, ln, local_y.cross(ln))).transposed()
    dst = Matrix((f, n, f.cross(n))).transposed()
    rot = dst @ src.inverted()
    return Matrix.Translation(wrist) @ rot.to_4x4()


# Finger curls [deg] per segment (1, 2, 3) for each hand pose.
CURLS = {
    "grip_r": dict(Index=(25, 40, 20), Middle=(70, 80, 45), Ring=(72, 82, 45), Pinky=(75, 80, 45), Thumb=(15, 30, 20)),
    "trigger_r": dict(Index=(38, 58, 30), Middle=(70, 80, 45), Ring=(72, 82, 45), Pinky=(75, 80, 45), Thumb=(15, 30, 20)),
    "barrel_l": dict(Index=(30, 30, 15), Middle=(34, 32, 16), Ring=(36, 34, 18), Pinky=(40, 38, 20), Thumb=(5, 10, 5)),
    "open_l": dict(Index=(8, 10, 5), Middle=(10, 12, 6), Ring=(12, 14, 6), Pinky=(14, 16, 8), Thumb=(0, 5, 0)),
    "round_l": dict(Index=(35, 45, 25), Middle=(45, 55, 30), Ring=(60, 65, 35), Pinky=(70, 70, 40), Thumb=(15, 20, 10)),
    # Added for the rifle and the pump: a hand round a handguard or a forend, round a magazine,
    # and pinching a shell between thumb and fingers.
    "guard_l": dict(Index=(40, 45, 20), Middle=(48, 50, 24), Ring=(52, 54, 26), Pinky=(56, 56, 28), Thumb=(20, 25, 10)),
    "mag_l": dict(Index=(45, 50, 25), Middle=(55, 60, 30), Ring=(60, 64, 32), Pinky=(64, 66, 34), Thumb=(25, 30, 15)),
    "shell_l": dict(Index=(30, 50, 30), Middle=(45, 60, 35), Ring=(70, 75, 40), Pinky=(75, 80, 45), Thumb=(30, 35, 15)),
}


def curl_rotations(arm, side, pose):
    """The pose-basis rotation of every finger segment for a hand pose: each curled toward the palm."""
    out = {}
    normal = Vector((0, 0, -1))  # the palms face down at rest, and the arms were moved, not turned
    for finger, angles in CURLS[pose].items():
        for seg, deg in enumerate(angles, start=1):
            name = f"{finger}{seg}.{side}"
            bone = arm.data.bones[name]
            d = (bone.tail_local - bone.head_local).normalized()
            axis = d.cross(normal)
            if axis.length < 1e-4:
                continue
            local = bone.matrix_local.to_3x3().inverted() @ axis.normalized()
            out[name] = Quaternion(local, math.radians(deg))
    return out


def key_fingers(arm, side, timeline, length):
    """Keys a hand's fingers from (frame, pose-name) holds, blending between poses."""
    poses = {}
    for _, name in timeline:
        poses.setdefault(name, curl_rotations(arm, side, name))
    bones = sorted({b for p in poses.values() for b in p})
    for f in range(length + 1):
        if f <= timeline[0][0]:
            a = b = timeline[0][1]
            t = 0.0
        else:
            a = b = timeline[-1][1]
            t = 0.0
            for (f0, n0), (f1, n1) in zip(timeline, timeline[1:]):
                if f0 <= f <= f1:
                    a, b, t = n0, n1, smooth((f - f0) / (f1 - f0)) if f1 > f0 else 1.0
                    break
        for name in bones:
            qa = poses[a].get(name, Quaternion())
            qb = poses[b].get(name, Quaternion())
            key_pose(arm.pose.bones[name], f, loc=(0, 0, 0), rot=qa.slerp(qb, t))


def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.fps = FPS
    scene.unit_settings.system = "METRIC"
    bpy.context.preferences.edit.keyframe_new_interpolation_type = "LINEAR"
    bpy.context.preferences.filepaths.save_version = 0  # no .blend1 beside the .blend


def collect(name, objs):
    coll = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(coll)
    for o in objs:
        for c in o.users_collection:
            c.objects.unlink(o)
        coll.objects.link(o)
    return coll


def export(path, objs):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    object_mode()
    for o in objs:
        if o.animation_data:
            o.animation_data.action = None
            for track in o.animation_data.nla_tracks:
                track.mute = False
    for o in bpy.context.view_layer.objects:
        o.select_set(o in objs)
    bpy.ops.export_scene.gltf(
        filepath=path, export_format="GLB", use_selection=True, export_yup=True, export_apply=True,
        export_animations=True, export_animation_mode="NLA_TRACKS", export_force_sampling=True,
        export_def_bones=True, export_optimize_animation_size=False, export_rest_position_armature=True,
        export_anim_single_armature=True, export_skins=True, export_extras=False)
    print("wrote", os.path.relpath(path, REPO))


def attach(obj, arm, bone, at_point):
    """Parents an object to a bone, placed at an armature-space point with the armature at rest."""
    obj.parent = arm
    obj.parent_type = "BONE"
    obj.parent_bone = bone
    obj.matrix_parent_inverse = Matrix.Identity(4)
    b = arm.data.bones[bone]
    # A bone's child hangs off its tail, in the bone's own axes.
    tail = arm.matrix_world @ b.matrix_local @ Matrix.Translation((0, b.length, 0))
    obj.matrix_basis = tail.inverted() @ Matrix.Translation(at_point)


# --------------------------------------------------------------------------------------------
# Shapes, points and previews the rifle and the pump share


def quad(part, corners, mat):
    """A single quad, for slots and notches drawn on a surface rather than cut into it."""
    bm = part.bm
    verts = [bm.verts.new(Vector(c)) for c in corners]
    f = bm.faces.new(verts)
    f.material_index = part.slot(mat)
    return f


def xcylinder(part, x0, x1, cy, cz, r, n, mat, caps=True):
    """A prism of n sides along X (a drum, a turret on the side)."""
    a = ring(Vector((x0, cy, cz)), Y, Z, r, r, n, math.pi / n)
    b = ring(Vector((x1, cy, cz)), Y, Z, r, r, n, math.pi / n)
    return part.loft([a, b], mat, cap_start=caps, cap_end=caps)


def zcylinder(part, x, y, z0, z1, r, n, mat):
    a = ring(Vector((x, y, z0)), X, Y, r, r, n, math.pi / n)
    b = ring(Vector((x, y, z1)), X, Y, r, r, n, math.pi / n)
    return part.loft([a, b], mat)


def washer(part, center, r_out, r_in, depth, n, mat):
    """A ring facing along Y: an aperture."""
    c = Vector(center)
    a = [p for p in yring(c.y - depth / 2, r_out, n, cx=c.x, cz=c.z)]
    b = [p for p in yring(c.y + depth / 2, r_out, n, cx=c.x, cz=c.z)]
    bi = [p for p in yring(c.y + depth / 2, r_in, n, cx=c.x, cz=c.z)]
    ai = [p for p in yring(c.y - depth / 2, r_in, n, cx=c.x, cz=c.z)]
    part.loft([a, b, bi, ai, a], mat, cap_start=False, cap_end=False)


def point_of(obj, name):
    """A part's named point, in the part's own space; None when it has none."""
    for child in obj.children:
        if point_name(child) == name:
            return child.matrix_basis.copy()
    return None


def show_clip(arm, name, f=0):
    for track in arm.animation_data.nla_tracks:
        track.mute = track.name != name
    bpy.context.scene.frame_set(f)


def bounds(objs):
    """The world-space box round some objects: (min, max)."""
    lo = Vector((1e9, 1e9, 1e9))
    hi = -lo
    for o in objs:
        for c in o.bound_box:
            w = o.matrix_world @ Vector(c)
            lo = Vector(map(min, lo, w))
            hi = Vector(map(max, hi, w))
    return lo, hi


def workbench(scene, background=(0.62, 0.66, 0.70)):
    """Blender's Workbench: flat materials (and the arms' skin texture), studio light, a plain background."""
    scene.render.engine = "BLENDER_WORKBENCH"
    shading = scene.display.shading
    shading.light = "STUDIO"
    shading.color_type = "TEXTURE"
    shading.show_cavity = True
    shading.cavity_type = "WORLD"
    shading.show_object_outline = False
    scene.display.render_aa = "8"
    scene.render.film_transparent = False
    scene.world = scene.world or bpy.data.worlds.new("World")
    scene.world.color = background
    scene.render.image_settings.file_format = "PNG"


def side_camera(name, center, width):
    """An orthographic camera on the weapon's right, the muzzle to the right of the picture."""
    data = bpy.data.cameras.new(name)
    data.type = "ORTHO"
    data.ortho_scale = width
    cam = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(cam)
    cam.location = center + Vector((2.0, 0, 0))
    cam.rotation_euler = (math.radians(90), 0, math.radians(90))
    return cam


def frame_side(name, objs, width_px, margin=0.04):
    """A side camera round some objects; returns (camera, height in pixels)."""
    lo, hi = bounds(objs)
    w = hi.y - lo.y + 2 * margin
    h = hi.z - lo.z + 2 * margin
    cam = side_camera(name, Vector((0, (lo.y + hi.y) / 2, (lo.z + hi.z) / 2)), max(w, h))
    cam.data.sensor_fit = "HORIZONTAL" if w >= h else "VERTICAL"
    return cam, int(round(width_px * h / w))


def render(path, cam, x, y):
    scene = bpy.context.scene
    scene.camera = cam
    scene.render.resolution_x, scene.render.resolution_y = x, y
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("rendered", path)


def attach_matrix(obj, arm, bone, matrix):
    """Parents an object to a bone so that, at rest, it sits at the armature-space `matrix`."""
    obj.parent = arm
    obj.parent_type = "BONE"
    obj.parent_bone = bone
    obj.matrix_parent_inverse = Matrix.Identity(4)
    b = arm.data.bones[bone]
    tail = b.matrix_local @ Matrix.Translation((0, b.length, 0))
    obj.matrix_basis = tail.inverted() @ matrix
