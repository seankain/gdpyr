# Viewmodels

What the local player sees of the weapon in their hands. Until now every weapon was one static
`Mesh` on `WeaponDefinition`, moved between a hip and an aimed position; the launcher's was a
0.16 × 0.16 × 0.6 m box. The launcher is now a modelled, rigged and animated scene: a low-poly
break-action 40 mm launcher, held in the arms of `Models/Weapons/arms/arms.blend`, with idle,
fire, reload and sights-up clips driven from the simulation. Since LR8 (docs/LOADOUT_V2.md §11.9)
the two primaries — the rifle and the pump — are built from parts in the same way, and every build
is put together from them in the game (§8). Presentation only: nothing here feeds the simulation or
goes on the wire.

![The launcher, Workbench render](baselines/viewmodel-launcher-model.png)

| Part | File |
|---|---|
| generator (model, rigs, clips, exports) | `tools/blender/launcher.py` |
| the scene it builds, to open by hand | `tools/blender/Launcher.blend` |
| world model: weapon alone, rigged, `idle` `fire` `reload` | `Models/Weapons/launcher/launcher.glb` |
| viewmodel: weapon in the arms, from the eye, `idle` `fire` `reload` `aim` `aim_fire` | `Models/Weapons/launcher/launcher_fp.glb` |
| arms source (yours; read, not modified) | `Models/Weapons/arms/arms.blend`, `ArmSkin.png` |
| what a weapon is drawn with | `Scripts/Fps/WeaponDefinition.cs`: `Viewmodel`, `ViewmodelFovDegrees` |
| drawing it | `Scripts/Fps/AnimatedViewmodel.cs`, `Scripts/Fps/WeaponInit.cs` |
| which clip, how far in (engine-free) | `Scripts/Sim/ViewmodelAnimation.cs`, tested by `Tests/ViewmodelAnimationTests.cs` |
| the engine check | `tools/EngineChecks/ViewmodelChecks.cs`, `scripts/viewmodel-checks.sh` |

## 1. The model

Built by script, as `tools/blender/gully_bridge.py` builds the bridge, so every dimension is a
number in `PARAMS` and the whole thing is rebuilt in about three seconds (§6). It follows the
concept rendering: a twelve-sided barrel (7.4 cm across, 35.5 cm long) stepping up behind its
front half, a collar where it meets the receiver, a faceted receiver with a latch lever on top,
a hinge pin under the breech, a trigger guard with a second loop behind it, a faceted red-brown
stock whose faces are split into triangles and a third of them a darker wood, a rubber butt pad,
sling swivels under the barrel and the stock, a folded leaf sight with a notch, and a front blade
between ears. Overall 0.77 m. The round is a 40 mm case: red body, tan rim and ogive head.

Flat-shaded, seven materials with flat colours, no textures. Triangles: launcher 1,234, of which
the round is 162; arms 1,200 (arms.blend's, mirrored).

The weapon's bones: `Weapon` (the whole gun), `Barrel` (hinged at the pin; drops 46° to open),
`Round` (a child of the barrel: the round in the chamber, the case thrown out and the fresh one
carried in), `Latch` (swings 38° to the right) and `Trigger` (16°). Every part is weighted wholly
to one bone. A node at the muzzle, `Muzzle` (`Muzzle_FP` in the viewmodel), is where the flash is
drawn from.

## 2. First-person arms: the avenues

The question was whether to use the new arms or the arms the player model already has. Facts,
measured by the engine check (§5) and by reading the rig:

- The local player's body is the Universal Animation Library mannequin (`Scenes/humanoid.tscn`,
  Quaternius, CC0), scaled to the 2 m capsule. For the local player it is set to cast its shadow
  and not be drawn (`fps_controller.ConfigureForRole`), so nobody looks out from inside a skull.
- It is one mesh of 8,546 vertices, head included: hiding the head for a first-person body means
  scaling the `Head` bone to nothing, not hiding a mesh. Its arm clips are a pistol's:
  `Pistol_Aim_*`, `Pistol_Shoot`, `Pistol_Reload`. Nothing holds a long gun, nothing breaks a
  launcher open.
- **The first-person camera is at the mannequin's knee, not its head.** Measured from an outside
  camera (last picture below): the eye is 1.06 m below the `Head` bone. `CameraController` rests at
  0.596 m in `Scenes/fps_controller.tscn`, and only the crouch, jump and slide animations move it
  to 1.5 m; a player who has not yet crouched or jumped sees from 0.6 m. Not changed here (§7).
- With the body drawn from that camera — hip, aimed, and looking 75° down — nothing of it is in
  view but one forearm when looking down.

Three ways to give the camera arms:

| | A. Arms of its own (built here) | B. The body the camera is in | C. Both |
|---|---|---|---|
| What | arms and weapon in one scene per weapon, authored from the eye; the body stays shadow-only | the mannequin drawn, its head hidden, the weapon in its right hand, the left hand by IK | A for the owner's camera; the world model in the mannequin's hand for everyone else and for the owner's shadow |
| Framing | exact: authored against the camera it is seen through | wherever the clip puts the hands; a body's aim pose puts them at the edge of view or out of it | A's |
| Field of view | its own (`fov_override`): 55° here against the game's 75° | the game's: at 107° across, held things look small and stretched | A's |
| Walls | does not clip into them (`z_clip_scale`) | clips into them as the body does | A's |
| Clips | per weapon, first-person only | one set for both views, but none exists for a long gun | A's per weapon; long-gun body clips later |
| Shadow and legs | shadow is the mannequin's pistol pose; no legs looking down (as now) | consistent | A's, with the weapon in the shadow |
| Needs first | nothing | the eye moved into the head; head hiding; long-gun clips; IK | A; then a hand attachment and the world model's clips |

**Recommendation: C, of which A is done.** A is what nearly every shipped shooter does for the
camera, because the view from the eye and the view of a body are framed for different things;
here B is not reachable without new body clips and the eye height fixed first. The second half of
C is small and the pieces exist: `launcher.glb` is the same weapon with the same clips on its own
bones, ready for a `BoneAttachment3D` on the mannequin's `hand_r` (as `HumanoidRig.Chest` hangs a
vest off `spine_03`), its `reload` driven by the same `ViewmodelAnimator` from a remote player's
`IsReloading` flag in the snapshot.

The arms are bare skin (`ArmSkin.png`); the body they belong to is a cyan mannequin. Sleeves or a
tint would match them; the texture is the place.

![From the eye in Blender: held, fire, sights, sights fire; reload](baselines/viewmodel-launcher-blender-eye.png)

## 3. The viewmodel scene

What `WeaponDefinition.Viewmodel` takes. Any `PackedScene` with:

- one `AnimationPlayer` holding `idle` (looped), `fire` and `reload`; optionally `aim` (the sights
  up, one pose) and `aim_fire` (a round from there). A missing clip shows `idle`.
- one `Skeleton3D` that the clips pose: arms and weapon in one.
- a node whose name starts with `Muzzle`, at the end of the barrel.
- framed from the eye, looking down −Z, at `ViewmodelFovDegrees` (vertical). `Position` and
  `Rotation` offset it from there and are zero for one framed as held; with `aim` clips,
  `AimPosition` and `AimRotation` are zero too, because the sights are in the clip.

`AnimatedViewmodel` instantiates it under the `WeaponRig/Weapon` node once per weapon and keeps
it; `WeaponInit` hides the mesh while it is shown, and draws the mesh if the scene is not a 3D
one (the launcher keeps its box as that fallback). Every material is copied with
`use_fov_override` at `ViewmodelFovDegrees` and `use_z_clip_scale` at 0.4 (Godot 4.5+), and every
mesh casts no shadow. That replaces the disabled `WeaponViewport` sub-viewport in
`Scenes/fps_controller.tscn`, which was the pre-4.5 way to get both.

## 4. Driving it from the simulation

Polled on the render frame from the local player's equipped `WeaponState`, as the sights already
are (`LocalAim`); never pushed, never fed back (docs/NETCODE.md §3.1). `ViewmodelAnimator`:

- **Reload** is a span the state holds: the clip is placed at
  `1 − (ReloadEndTick − now) / ReloadTicks`, `now` being the simulated tick plus the render
  frame's fraction of the next. A server correction, a hitch or a reload longer than the clip
  (2.5 s each for the launcher) all show the barrel where the simulation has it.
- **Fire** is an edge: `ShotIndex` going up. The shot is dated `NextFireTick − TicksBetweenShots`,
  the tick the step that fired it set the cadence from, and shown for the clip's length from
  there. A weapon drawn with rounds already fired, a weapon switched to, and a count that went
  back to zero on a respawn are adopted without a shot.
- **Idle** loops on the render clock.
- **Sights**: `aim`/`aim_fire` are blended over the held clip bone by bone by the sights'
  progress, so the shoulders stay put and only weapon and hands come up. A reload takes them down
  over 0.15 s, and puts them back after.

The skeleton is reset to rest before each clip is sought: Godot drops tracks that never change
from an import, and a reload cut short must not leave the barrel open under `idle`. The two
`.glb.import` files keep them anyway (`animation/remove_immutable_tracks=false`).

The flash: drawn at the viewmodel's muzzle moved outward from the line of sight by
`ViewmodelOptics.Spread = tan(camera/2) / tan(viewmodel/2)` (1.474 at 75° and 55°), which puts it
on screen where the 55° barrel is. Measured: 751, 508 against 751, 508 px.

## 5. Checks

- `Tests/ViewmodelAnimationTests.cs`, from states the weapon step itself produces: no recoil on
  drawing, the fire clip from the shot's own tick and ending after its length, the reload half done
  half way, the reload over the recoil, respawn and weapon switch adopted, the spread's values and
  that it lands a point where the other lens draws it. `dotnet test`: 4,046 of 4,046 pass.
- `scripts/viewmodel-checks.sh` (Godot 4.6 .NET; `SHOTS=<dir>` adds screenshots under
  `xvfb-run`): a listen host gives its player the launcher and, through the input map, checks 19
  facts — drawn by the scene not the mesh, 42 bones in one skeleton, the muzzle node, every one
  of 8 surfaces at 55° with the depth scale and no shadow, idle, the shot's flash on the drawn
  barrel, the kick (4.4° at the fourth tick) and the settle, the empty launcher's next pull
  reloading it, the barrel 46° open part way and shut on a round at the end, the sights putting
  the muzzle at (0.000, −0.066, −0.601) m from the eye — 66 mm under the line of sight, 0.60 m
  out — a round from the sights, and the sights coming down. Then the body drawn from the eye and
  from outside (§2). Output: `docs/baselines/viewmodel-checks.txt`.

![In the game: held, fire, open, case thrown, round in, closing, sights, sights fire, and the eye (yellow) from outside](baselines/viewmodel-launcher-engine.png)

The test map's sky is a strong blue and tints the gunmetal blue and the skin pale; in Blender the
same materials are the concept's grey-green and skin.

## 6. Rebuilding

```
python3 -m pip install bpy==5.3.0        # Blender as a module; needs Python 3.13
python3 tools/blender/launcher.py        # or: blender --background --python tools/blender/launcher.py
```

It writes both `.glb` files and `tools/blender/Launcher.blend`, and prints where the notch, the
front blade and the muzzle are from the eye. Godot re-imports the `.glb` files on its next scan.
In `Launcher.blend` the arms are posed by IK: the right hand's target rides on the weapon, the
left one is keyed every frame from a timeline of what it holds (barrel, nothing, the round,
barrel). The glTF exporter samples the solved pose, so Godot gets plain bone rotations and no IK.

What the script changes from its sources, on its own copies only:

- arms.blend's arms are moved bodily (each its own shoulder), scaled 0.9 and their hands 0.8;
- arms.blend's `Skin` material has its image node unconnected — Blender's viewport shows it, a
  glTF carries only what is connected — so the copy connects it to the base colour;
- the viewmodel's muzzle is `Muzzle_FP` because Blender names are unique.

`Models/Weapons/arms/` has a `.gdignore`. Without it a headless Godot without a Blender path
stops at `arms.blend` ("Blender path is invalid or not set ... Cannot configure blender path in
headless mode") and imports nothing, which every `scripts/*-checks.sh` on a fresh checkout does;
with it the same import, on a clean copy of the tree, runs to the end and imports both `.glb`
files. The arms reach Godot through
`launcher_fp.glb`, which embeds their texture. Delete the file to have the editor import the
`.blend` directly.

## 7. Not done, and found on the way

- **Eye height** (§2): the first-person camera starts at 0.596 m and reaches 1.5 m only after a
  crouch, jump or slide. Shots leave from the camera (`fps_controller.EyePosition`), and
  docs/GROUND_VEHICLES.md already records the headless server at 0.596 m; changing it moves where
  every player's rounds come from, so it is left for its own change.
- `WeaponInit.SwayWeapon` computes a sway and never applies it: `AimWeapon` sets the node's
  position and rotation every frame and the sway's results are not read.
- The launcher's world model is exported and not used: the launcher is no longer a player's
  primary (LR2). A remote player's primary is drawn from its build's parts since LR8 (§8.5).
- The launcher, the rifle and the pump have viewmodels; the pistol, the hammer and the grenade are
  still their meshes.
- No reload sounds; the clips' beats (latch 6–10, open 10–17, case out 22, round in 46–52, shut
  58–62, of 75 frames at 30 fps) are where they would go.

## 8. Modular weapons: the rifle and the pump (LR8)

docs/LOADOUT_V2.md LR-D2 made the primary a build: a rifle of receiver, barrel, stock, optic and
magazine, or a pump of receiver, barrel, stock and tube — 432 rifles and 20 pumps the rules accept.
They are not modelled one by one. Each part is a mesh with sockets where the next part plugs in, and
the game puts a build together from its parts (#132, #133).

| Part | File |
|---|---|
| shared generator code (lofts, bones, arms, export, previews) | `tools/blender/weaponkit.py` |
| the rifle's parts and its four rigs | `tools/blender/rifle.py` → `Models/Weapons/rifle/rifle_parts.glb`, `rifle_{556,300,308,50}_fp.glb`, `tools/blender/Rifle.blend` |
| the pump's parts and its two rigs | `tools/blender/pump.py` → `Models/Weapons/pump/pump_parts.glb`, `pump_{12ga,hesh}_fp.glb`, `tools/blender/Pump.blend` |
| the previews' sheets | `tools/blender/sheets.py` → `docs/baselines/{rifle,pump}-model-*.png` |
| which parts a build is, where each plugs in (engine-free) | `Scripts/Sim/WeaponModel.cs`, tested by `Tests/WeaponModelTests.cs` |
| putting a build together, hanging it on a rig | `Scripts/Fps/WeaponAssembly.cs` |
| the viewmodel, the build in the hands | `Scripts/Fps/AnimatedViewmodel.cs`, `Scripts/Fps/WeaponInit.cs` |
| the pump's cycle and shells (engine-free) | `Scripts/Sim/ViewmodelAnimation.cs`, tested by `Tests/ViewmodelAnimationTests.cs` |
| the engine checks | `tools/EngineChecks/WeaponModelChecks.cs` (+ `RifleModelChecks.cs`, `PumpModelChecks.cs`), `scripts/rifle-model-checks.sh`, `scripts/pump-model-checks.sh` |

### 8.1 The parts

Low-poly and flat-shaded, flat-colour materials and no textures, as the launcher (D64 (a)). Sizes follow
the bench's drawing (`docs/loadout-v2/mockups/art.js`, about a pixel a millimetre).

- **Rifle** (`rifle_parts.glb`): four receivers (`receiver_556`, `_300`, `_308`, `_50`); three barrels a
  receiver (`barrel_<r>_{compact,standard,marksman}`: handguard, rail, barrel and brake, each
  receiver's bore and brake); three stocks (`stock_{none,telescoping,standard}`); four optics
  (`optic_{iron,reflex,medium,sniper}`) and the iron sight's post (`front_sight`); three magazines a
  receiver (`magazine_<r>_{standard,extended,drum}`; the .300's are the 5.56's shape with the .300's
  tan band, as its receiver has). No bipod: D4 deferred it.
- **Pump** (`pump_parts.glb`): two receivers (`receiver_12ga`, `receiver_hesh`; the 2-bore is 33.7 mm
  across the bore against 18.5 mm, 1.8 ×, D65 (a)); three barrels a receiver
  (`barrel_<r>_{compact,standard,long}`, a vent rib and a bead); two tubes a receiver
  (`tube_<r>_{short,full}`); a forend and a shell a receiver; two stocks (`stock_{full,pistol_grip}`,
  the same pistol grip on both, so the hand holds either alike).

A part's origin is the point it plugs in by; its sockets and named points are empties parented to it,
named `point__part` (Blender's names are unique; Godot keeps the double underscore, and
`WeaponPartLibrary` cuts it off). A receiver has `socket_barrel` (its origin: the bore at its front
face), `socket_stock`, `socket_optic` (the rail's top) and `socket_magazine` (the well's bottom), or a
pump's `socket_forend` and `socket_shell`; a rifle barrel `socket_front_sight` and `muzzle`; a pump
barrel `muzzle`, `sight_front` and a ring for each tube that fits under it — `socket_tube_short`,
and `socket_tube_full` on the standard and long barrels only. The tube hangs off its ring and runs
back to the receiver, so **the compact barrel with the full tube has no assembly**: the rules refuse
it (LR-D6) and the model has no ring for it.

Every optic's line is level, at a height above the rail the optic sets (iron 22 mm, reflex 30, medium
33, sniper 34); the iron sight's post on every barrel reaches the aperture's height. A pump's notch
and bead are both 4 mm over its receiver.

### 8.2 The rigs

One viewmodel rig per receiver: the arms of `arms.blend` placed as the launcher's, the bones and the
clips, and no weapon. The bones are `Root` (the eye), `Weapon` (the receiver's origin and axes, at
rest where it is held), and the parts a clip moves on their own: a rifle's `Magazine`; a pump's
`Forend` and `Shell`. An empty, `WeaponFrame`, marks where the bones' rest holds the weapon.

| Rig | Clips |
|---|---|
| `rifle_<r>_fp.glb` | `idle`, `fire` (the receiver's kick: 8 frames for 5.56, 24 for .50), `reload` (66 frames, stretched over the build's reload: turned to show the well, the magazine down and away, a fresh one up and in), and for each optic `aim_<optic>` and `aim_fire_<optic>` |
| `pump_<r>_fp.glb` | `idle`, `cycle` (the shot, then the forend back by its stroke — 70 mm, 78 for HESH — and home), `reload` (one shell: the hand from the forend to the carrier, the shell under the loading port and in), `aim`, `aim_cycle` |

Each optic has its own sights clip because each puts its own line on the line of sight: the rear sight
20 cm ahead of the eye for irons and the reflex, 11 cm for the medium optic, 9 for the scope; the
weapon square to the eye. A pump's notch is 22 cm ahead.

### 8.3 Putting a build together

`WeaponModel.TryParts` lists a build's parts from the parts table's names — receiver first, each after
the part it plugs into, with the socket and the bone it rides. `WeaponAssembly.Assemble` reads the parts
scene once (`WeaponPartLibrary`), places each part by its parent's socket and refuses, saying which, a
part or a socket it does not find. The parts at rest are the world model, in the receiver's space.

In the hands, `WeaponInit` draws the large slot's build — when what is up is the build's receiver — as
its receiver's rig with the assembly hung on the skeleton, one viewmodel per build held, kept
(`WeaponModel.ModelKey`: the start mode does not change a model). Every frame, after the clip is posed,
each part is put where its bone's move from rest puts it (`WeaponAssembly.Follow`): the receiver,
barrel, stock, optic and tube on `Weapon`, the magazine on `Magazine`, the forend on `Forend`, the
loose shell on `Shell`; a bone scaled to nothing hides its part. The sights' clip is the build's
(`WeaponModel.AimClip`); a pistol-grip pump is braced and not raised (D42), so its sights' clip stays
down. A build whose rig or parts do not load is drawn as its receiver's mesh, as before LR8.

### 8.4 The pump in the simulation's terms

`ViewmodelAnimator` (engine-free) places a pump's two clips from the weapon's state, nothing else:

- **The cycle** is a span: from the shot's tick (`NextFireTick − TicksBetweenShots`) to `NextFireTick`,
  45 ticks for 12 ga and 90 for HESH. The clip is placed by where the drawn tick is in it.
- **The reload** is a shell at a time (§4.7 of the plan): the state's `ReloadEndTick` is the end of the
  shell going in, so the reload clip is one shell's, played from its start for each shell (D65 (a)). A
  pull during the reload ends it after the shell in hand, clip and all, and the next pull plays the cycle.

### 8.5 The world model

A remote player's body (`HumanoidRig.Wear`, docs/LOADOUT_V2.md §11.9) carries its build's parts at rest
in the right hand while its large slot is up, and slung across the back otherwise; full parts for every
player (D64 (a)).

The loadout screen's bench and the Kit tab's primary card draw the same world model
(`Scripts/Ui/Loadout/BuildRender.cs`, docs/LOADOUT_V2.md §11.12, D57 (b)): the parts at rest in a
`SubViewport` of their own, seen square on from the right under an orthographic camera, muzzle to the
right, framed once per platform by the box every build of it fills (`Scripts/Sim/BenchView.cs`) so a
longer barrel draws longer. The focused part is tinted, and each chip's leader line ends on the middle
of the parts it chooses. A build whose parts do not load is drawn by `BuildDrawing`, the 2D port of the
mockups.

### 8.6 Triangles

Per assembled build, the weapon alone, against a budget of 2,000 (D64 (a): the launcher's 1,234 is the
reference): rifles 758–1,070 (the most: .50, marksman barrel, telescoping stock, sniper, drum), pumps
660–684. The arms are 1,200 more in the hands.

![The rifle's parts](baselines/rifle-model-parts.png)

![Builds, from the side: default; marksman; battle rifle; anti-materiel; compact .300 on irons; drum](baselines/rifle-model-builds.png)

![From the eye: the .50 through its scope and held; the 5.56 on irons, the medium optic, the reflex, held, and two frames of the reload](baselines/rifle-model-eye.png)

![The pump's parts](baselines/pump-model-parts.png)

![Builds: 12 ga standard, compact with the short tube and a pistol grip, long; HESH standard, compact, long with a pistol grip](baselines/pump-model-builds.png)

![From the eye: each receiver held, mid-cycle with the forend back, with the sights up, and half way through a shell](baselines/pump-model-eye.png)

### 8.7 Checks

`scripts/rifle-model-checks.sh` and `scripts/pump-model-checks.sh` (Godot 4.6 .NET; `SHOTS=<dir>`
adds screenshots under `xvfb-run`) run `tools/EngineChecks/WeaponModelChecks.cs` for one platform on
a listen host. First the models: every build the rules accept assembles without a missing part or
socket, within the budget, with a muzzle and both sights (432 rifles, 20 pumps), and the four pump
builds the rules refuse do not; every rig has its bones and clips; with the sights clip on, every
optic's rear and front sights — irons on every barrel, the pump's bead on every barrel — are on the
line of sight (the worst 0.0000°). Then in play, as the authority hands a kit over: the build's rig
and parts, not the mesh, every surface at 55° without a shadow; the shot or the cycle (the forend
back 70 mm over the action's 45 ticks), the reload (the magazine out and swapped unseen; a clip a
shell, stopped by a pull after the shell in hand), the sights in play, a pistol grip braced and not
raised, another build's rig after the locker. Last, each optic in play (#123): from the hip to full aim,
the ticks the sights take against the build's aim time, the field of view as a magnification against
the optic's, and what is drawn over the view — the scope for the sniper sight, the ring for the medium,
the hip reticle for a pistol-grip pump. 32 of 32 facts for the rifle, 26 of 26 for the pump:
`docs/baselines/rifle-model-checks.txt`, `pump-model-checks.txt`.

![In the game: the default build held, its reload, its reflex; the .50 with a drum and the medium optic held and through it](baselines/rifle-model-godot.png)

![In the game: the 12 ga held, mid-cycle, its sights; a pistol grip braced; the HESH held and its sights](baselines/pump-model-godot.png)

### 8.8 Rebuilding

```
python3 -m pip install bpy==5.3.0                  # Blender as a module; Python 3.13
python3 tools/blender/rifle.py --renders build/renders
python3 tools/blender/pump.py --renders build/renders
python3 tools/blender/sheets.py build/renders      # Pillow; the docs' pictures
```

Each prints every part's triangles, the most a build draws against the budget, which builds have no
assembly, and where every optic's sights are from the eye with its sights clip on. Godot re-imports
the `.glb` files on its next scan; their `.import` files keep tracks that never change, as the
launcher's.
