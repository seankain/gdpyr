# gdpyr — Character models: the sniper and the heavy gunner drawn as their own characters

The sniper and the heavy gunner were drawn as every unit on foot is: the Universal Animation
Library's mannequin, tinted in the unit definition's colour. The sniper is now drawn as the cyborg
partisan and the heavy gunner as the cyborg assault, two rigged characters under
`Models/Characters/`. The mannequin is still the body that is animated and measured; it is hidden,
and every frame its pose is put on the character's skeleton (§3). Each character file's one clip, a
run, is made onto the mannequin and added to the legs' layer of the animation tree (§4).

| What | Where |
|---|---|
| the characters | `Models/Characters/CyborgPartisan/cyborg_partisan.fbx`, `Models/Characters/CyborgAssault/CyborgAssault.fbx` |
| which unit is drawn as which, and runs with which clip | `Units/sniper.tres`, `Units/heavy_gunner.tres` (`BodyModel`, `RunClip`), `Scripts/Rts/UnitDefinition.cs` |
| drawing a body as a character | `Scripts/Characters/HumanoidRig.cs` (`Embody`, `RunClip`, `PrepareCharacters`), `Scripts/Rts/Unit.cs` (`BuildBody`) |
| which bone is which, by rig | `Scripts/Sim/HumanoidBones.cs` |
| posing one skeleton as another, and on the ground | `Scripts/Sim/PoseRetarget.cs` |
| a character's stance, placement and contacts | `Scripts/Characters/CharacterModel.cs` |
| the pose, every frame | `Scripts/Characters/CharacterRetarget.cs` |
| the characters' clips, made onto the mannequin | `Scripts/Characters/CharacterClips.cs` |
| the clips in the tree | `Scripts/Sim/BodyAnimation.cs` (`BodyClip.Running`, `BodyClip.RifleCharge`, `BodyAnimator.RunClip`), `Scripts/Characters/HumanoidBlendTree.cs` |
| tests | `Tests/HumanoidBonesTests.cs`, `Tests/PoseRetargetTests.cs`, `Tests/BodyAnimatorTests.cs` |
| engine check | `tools/EngineChecks/CharacterModelChecks.cs`, `scripts/character-model-checks.sh`; output `docs/baselines/character-model-checks.txt` |

---

## 1. What is asked, and what is not

Asked: the sniper, which the strategist's sniper tower trains, drawn as the cyborg partisan in place
of the mannequin; the heavy gunner drawn as the cyborg assault; and the partisan file's new
animations added to the animation tree.

Each file holds one animation: one `AnimationStack` in the FBX, and one clip in Godot's import of it.

| File | Clip | Length | What it shows |
|---|---|---|---|
| `cyborg_partisan.fbx` | `Armature\|Armature\|Armature\|Armature\|running\|baselayer` | 0.633 s | a run, the arms pumping |
| `CyborgAssault.fbx` | `Rifle_Charge` | 0.500 s | a run, a rifle held across the chest |

The partisan file therefore adds one animation, not several. Both clips are added:
`BodyClip.Running` is the partisan's and `BodyClip.RifleCharge` the assault's. The sniper runs with
`Running` and the heavy gunner with `RifleCharge`; `RunClip` in a unit's `.tres` changes that.

Not changed: what a unit collides with and is hit as (its capsule), its stats, its weapon and where
its shots leave from; every other unit on foot, still the mannequin in its colour; players' bodies;
and every clip but the run: idle, walk, sprint, crouch, the air, aim, fire, throw and death are the
mannequin's clips, put on the character as they play (§3). Nothing is added to the wire: a machine
builds a unit's body from its definition, and which clip a body shows is worked out where it is
drawn. A dedicated server builds no bodies. Nothing under `Models/` is changed.

---

## 2. The characters

| | cyborg partisan | cyborg assault | mannequin |
|---|---|---|---|
| bone names | Meshy's: `Hips`, then `Spine02`, `Spine01`, `Spine` from the hips up, `neck`, `LeftArm`, `LeftUpLeg` | Mixamo's: `mixamorig_Hips`, `mixamorig_Spine` to `Spine2` (the importer makes the colon an underscore) | the library's: `pelvis`, `spine_01`, `upperarm_l` |
| bones | 24 | 24 | 65 |
| mesh | 1 surface, 10,000 triangles, 13,548 vertices | 1 surface, 10,000 triangles, 10,684 vertices | 2 surfaces, 13,744 triangles, 8,546 vertices |
| textures its material uses | two, 4096 × 4096, VRAM-compressed | two, 4096 × 4096, VRAM-compressed | |
| in its own scene, at rest | −0.042 to 1.667 m | 0.000 to 1.700 m (the skeleton in centimetres, under a node scaled 0.01) | |
| standing as a body stands it | −0.048 to 1.662 m | −0.028 to 1.687 m | |
| legs, hip to knee to ankle | 0.993 of the mannequin's | 0.938 of the mannequin's | |

**Which bone is which.** `HumanoidBones` names 22 slots: the hips; three bones of spine; the neck
and the head; each arm from the shoulder to the hand; each leg from the hip to the toes. Fingers,
roots and end bones are no slot's. A skeleton is matched to the first naming that finds a bone for
every slot (`TryMatch`). No skeleton matches two: Meshy's and Mixamo's names share `Hips` and
`Spine`, but each has spine and neck names the other lacks. Meshy's default export numbers the
spine down from the chest, the reverse of Mixamo's. A scene that no naming matches is not drawn;
the body stays the mannequin, with a warning.

**Standing as a body stands it** (`CharacterModel.Stance`). A rig's rest is not how a body stands.
The character's height and the height of its soles are measured on its skinned mesh with each slot's
bone turned to point as the mannequin's does at rest (the retarget of §3, from the mannequin at
rest) and its hips where its own rest puts them. `CharacterModel.Placement` turns it as the
mannequin is turned (both face +Z as imported), scales it to the mannequin's 1.83 m and raises it so
that its soles are on the mannequin's ground. `HumanoidRig.Fit` then scales the whole body to the
unit's capsule, 1.8 m for both units.

**From its rest.** Godot's import leaves a skeleton in the first pose of its clip. In the partisan's
that puts both thighs 1.05–1.08 cm off their rests. The retarget sets only the slots' rotations and
the hips' position, and relies on every other bone being at its rest, so `Embody` frees the
imported `AnimationPlayer` and resets the skeleton to its rests (`ResetBonePoses`).

---

## 3. Posing a character as the mannequin

The mannequin's `AnimationTree` is unchanged: the legs' stride, the aim, recoil, throws and death are
worked out and played on the mannequin as before. `Embody` hides the mannequin's meshes and adds
`CharacterRetarget`, a `SkeletonModifier3D` on the mannequin's skeleton after `TorsoAlign`. Every
frame it reads the mannequin's pose, the torso already turned onto the aim, and writes the
character skeleton's pose through `PoseRetarget.Transfer`. Nothing else poses the character's
skeleton.

`PoseRetarget` (engine-free):

- **Rotations.** Each slot's bone turns, in the body's frame, by as much as the mannequin's bone has
  turned from its rest. The difference between the two rigs' rests (an A-pose against a T-pose, a
  spine curved differently) is taken out once: each of the character's rest bones is turned, by the
  shortest arc, to point where the mannequin's points at rest, towards the next bone along its chain
  (`HumanoidBones.Tip`). A bone at the end of a chain (the head, a hand, the toes) turns as its
  parent does. Bones that are no slot's stay at their rests.
- **Positions.** The character's own, so that its proportions are kept, except the hips'. These
  move from their rest as far as the mannequin's do, scaled by `MotionScale`, the ratio of the two
  rigs' leg lengths, so that a crouch or a run's rise and fall is as deep for the legs that make it.
- **The ground.** The hips are then raised or lowered to put the character on the ground as the
  mannequin is on it (§3.1).

Measured in the engine check: a pose transferred in 7.2–7.3 µs, and in 30.3–32.3 µs with the ground
matched. Each body drawn as a character pays this each frame its skeleton is posed.

### 3.1 On the ground: contacts

The hips' travel, scaled, does not by itself put the character's feet where the mannequin's are.
Rigs differ in where the hips bone sits on the pelvis, in how far under the ankle the sole is, and in
build; and a dead body lies on its back and shoulders, not on its feet. `PoseRetarget.StandOn` gives
each rig a list of contacts, points of its skin it can come down on. From then on each `Transfer`
moves the character's hips up or down so that its lowest contact is as high off the ground (Y = 0) as
the mannequin's lowest contact, times `MotionScale`. A planted sole stays planted; a foot off the
ground is off it in proportion.

The contacts (`CharacterModel.Contacts`, from the meshes at rest, once per scene):

- A contact is a skinned vertex, carried as skinning carries it: by up to four bones, each with its
  weight. Posed, it is the weighted sum of where each of its bones puts it. The share of a bone that
  is neither a slot's nor an ancestor of one (a finger, a twist bone) goes to its nearest ancestor
  that is. Carried by its heaviest bone alone, a vertex at a bent joint goes lower than it is drawn:
  with such contacts the assault stood 1.7–2.2 cm off the ground, and the partisan lay 4.3 cm off it
  dying.
- Of the vertices most weighted to each bone, the contacts are those furthest out in each of 146
  directions (the lattice points |x| + |y| + |z| = 6, on the unit sphere: no direction is more than
  12.7° from one of them). Where several vertices lie within 2 mm of the furthest, as on a flat sole,
  the ends of that patch along eight ways across it, 45° apart, are contacts too. A contact within
  1 mm of one already kept is dropped.
- Every bone has contacts, not only the feet: with the feet's alone, the partisan sank 12 cm into
  the ground dying.
- Each pose works out only the contacts that can be lowest. They are grouped by the bone each is
  most weighted to, and each group is bounded by a sphere for each bone that carries it: a contact is
  a weighted mean of points its bones carry, so it is no lower than the lowest of them. Groups are
  worked out lowest bound first, while the bound is below the lowest contact found.

Measured: the partisan has 796 contacts on 22 bones, worked out in 99 ms; the assault 974, in 85 ms;
the mannequin 1,348, in 71–73 ms (§5 for when this is paid).

---

## 4. The characters' clips

`BodyClip.Running` (15) and `BodyClip.RifleCharge` (16) are legs' clips, the last two inputs of the
tree's `Legs` layer (`HumanoidBlendTree.LegsClips`). A body shows its `RunClip` wherever it would show
`Run`, on the ground at a run's speed. Walking, sprinting, crouching and the air are the same
whichever run it has. `BodyAnimator.RunClip` takes only a run (`Run`, `Running` or `RifleCharge`); a
`.tres` that names anything else gets `Run`.

### 4.1 Made onto the mannequin

The tree poses the mannequin, so each character's clip is brought onto the mannequin's skeleton
(`CharacterClips`), into one library every body shares (`characters/running`,
`characters/Rifle_Charge`):

- At each key (the clip's step: 1/30 s in both files), the character's pose is put on the mannequin by
  `PoseRetarget`, from the character to the mannequin. The pose is every bone's rotation track, and
  its position track where it has one; a bone without a track holds its rest. The result is a
  rotation track for each of the mannequin's 22 slot bones and a position track for its hips.
- The hips' level travel from the first key to the last is taken off, spread evenly over the clip, so
  that it runs in place as the mannequin's own runs do (`PoseRetarget.InPlaceShift`). The rise and
  fall stay.
- At each key the mannequin is put on the ground as the character is on its own ground (§3.1, with
  the character as the source). The partisan's clip also moves its thighs' positions, by up to
  1.08 cm; its contacts are placed from those positions.

Measured in the engine check:

| | `running` (partisan) | `Rifle_Charge` (assault) |
|---|---|---|
| loops, as long as in its file | 0.633 s | 0.500 s |
| in place: hips end where they start; stray at most | 0.0 mm; 0.086 m | 0.0 mm; 0.056 m |
| first and last frames differ, at the worst bone | 0.0° | 6.9° |
| lowest sole over the cycle: the mannequin's, on the made clip; the character's, on its own | 0.007 m; 0.006 m | −0.002 m; −0.002 m |

### 4.2 Stride speed

The rig plays a legs clip at its rate times the body's ground speed over the clip's stride speed
(`BodyAnimator.StrideScale`), so that the feet keep pace with the ground. The mannequin's clips take
their stride speeds from the library's root motion. A character's run has none that applies to the
mannequin, so its stride speed is measured on the skin as drawn: the speed at which the skin under
the feet moves back while it bears weight.

- Over one cycle at rate 1, in 720 samples, each foot's lowest vertex (of the vertices most weighted
  to the foot or the toes) is taken where it is within 3 cm of the lowest any foot vertex comes over
  the cycle. The speed at which that same vertex moves back (+Z; the body faces −Z) to the next sample
  is one reading. The stride speed is the median of the readings.
- Against the mannequin's own clips (root-motion stride speed in brackets): Walk 0.982 m/s (0.975),
  Crouch_Fwd 0.701 (0.750), Jog_Fwd 5.979 (5.357), Sprint 8.976 (8.250). The measure agrees with root
  motion to within 1% on the walk and 7% on the crouched walk, and reads 9–12% higher on the jog and
  the sprint, in which a foot bears for 11–16% of the cycle. The mannequin's clips keep their
  root-motion values.
- Each character's run drawn at rate 1 as the rig draws it (the made clip on the mannequin, put back
  on the character): the skin under the partisan's feet moves back at 5.834 m/s, under the assault's
  at 6.317 m/s. The clip table holds stride speeds at the mannequin's legs, and the rig multiplies
  them by the drawn legs' ratio (`HumanoidRig.StrideRatio`, the retarget's `MotionScale`): 5.834 m/s
  at 0.993 is 5.875 m/s at the mannequin's legs, and 6.317 m/s at 0.938 is 6.732 m/s. The table holds
  5.88 and 6.74.
- In the game: a body drawn as the partisan, running at 4.50 m/s, plays `Running` at 0.771, and the
  skin under its feet moves back at 4.395 m/s; one drawn as the assault, at 3.60 m/s, plays
  `RifleCharge` at 0.569, and the skin moves back at 3.528 m/s: 2.3% and 2.0% under the ground
  speed.

---

## 5. In the game

- `UnitDefinition.BodyModel` is a rigged humanoid scene a unit on foot is drawn as; null draws the
  mannequin. `UnitDefinition.RunClip` is what its body shows at a run: `Run` if the file says nothing.
- `Units/sniper.tres`: the partisan, `RunClip = 15` (`Running`). `Units/heavy_gunner.tres`: the
  assault, `RunClip = 16` (`RifleCharge`).
- `Unit.BuildBody` calls `Embody` with the definition's `BodyModel`, sets `RunClip`, then calls `Fit`
  and `Tint` as before. `Tint` leaves a character's meshes alone: the characters are drawn in their
  own textures, and the definitions' `Color` no longer shows on these two units' bodies.
- **Worked out ahead.** Making the two runs, working out both characters' stances and the three
  rigs' contacts takes 288 ms (the engine check's log, a Debug build). Done on the frame the first
  sniper or heavy gunner is built, it would stall that frame, and on a listen host the snapshots it
  sends. The first body a process readies does it instead
  (`HumanoidRig.PrepareCharacters`), as the first body already reads the weapon parts scenes
  ([`LOADOUT_V2.md`](LOADOUT_V2.md) §11.9), and logs one line,
  `[humanoid] characters worked out ahead, with the first body, in … ms`. Not on a dedicated server.
  After it, a body readied and drawn as a character takes 3.1 ms, against 0.7–1.0 ms for one left the
  mannequin.

---

## 6. Checks

- `dotnet test`: `HumanoidBonesTests` (each rig's names matched; a skeleton missing any slot not
  matched; one bone a slot), `PoseRetargetTests` (16: a skeleton retargeted to itself; an A-pose rest
  against a T-pose; every bone pointing where the source's does in random poses; the hips moved by
  the legs' ratio; bones of no slot at rest; the target as high off the ground as the source, in
  proportion, on its soles and on contacts all over the body, blended across two bones; positions
  the source moves read when given; the in-place shift), `BodyAnimatorTests` (4 more: a body that
  runs with a character's run shows it where it would run and nowhere else; landing at a run goes on
  with the body's own run; a run clip that is no run is taken as `Run`; an engaged unit raises its
  arms over its own run). The whole suite:
  5,399 of 5,399. With the contact spheres' radius taken out of the bound, or with each contact
  carried by its heaviest bone alone, `ContactsAllOverTheBody_…` fails.
- `scripts/character-model-checks.sh` (Godot 4.6 .NET, a headless listen host, `--fixed-fps 60`):
  - **clips:** both runs are made with the first body, before any body runs with one; each is in the
    library, loops, is as long as in its file, runs in place, and puts the mannequin's soles on the
    ground within 3 cm (§4.1).
  - **rigs**, for each character: drawn as it, the mannequin's meshes hidden; standing as tall as the
    capsule, 1.80 m, soles at 0.000 m; facing −Z (right hip to +X, toes ahead of the ankles, head over
    the hips); its run's table stride speed within 3% of the one measured as drawn (§4.2); standing,
    running, crouched, crouched and moving, aiming, aiming and running, in the air and dying, every
    slot's bone pointing as the mannequin's does within 1° (measured: 0.00°); on the ground, the
    lowest sole within 3 cm of it (measured: −0.007 to 0.007 m, within 1 mm of the mannequin's); running at its
    unit's speed, the skin under its feet moving back at that speed within 5% (§4.2).
  - **units:** a placed sniper and heavy gunner drawn as the partisan and the assault, running with
    `Running` and `RifleCharge` (235 and 234 of 240 ticks at a run); a rifleman still the mannequin,
    running with `Run`.

**Result, on the branch that adds it:** 60 of 60 facts (`docs/baselines/character-model-checks.txt`).
`scripts/body-kit-checks.sh net playback` 16 of 16, `scripts/bone-band-checks.sh` 13 of 13 and
`scripts/viewmodel-checks.sh` 19 of 19, as before.

---

## 7. Not done

- **The clips are as their files have them.** `Rifle_Charge`'s first and last frames differ by up
  to 6.9° at a bone, which shows as a jump once a cycle. In both runs the bearing foot's lowest
  point rises from 0.7 cm to 3–4 cm over the ground during the stance, and its speed back is not
  constant: 4.4 to 7.0 m/s in the partisan's run at rate 1, about 1.9 and then 5 to 7 m/s in the
  assault's. The stride speed of §4.2 is the median, so within a step the foot still moves against
  the ground by the difference.
- **Kit hangs on the mannequin's bones.** `HumanoidRig.Wear` (armour, pouches, the weapon in the
  hand or slung) attaches its pieces to the hidden mannequin's bones, so on a body drawn as a
  character they would sit at the mannequin's proportions. No unit wears kit (only players' bodies
  call `Wear`), and no player's body is drawn as a character.
- **No tint.** A character is not tinted with its definition's `Color`.
- **Only characters whose runs are in the clip table are worked out ahead** (§5). A `BodyModel` with
  no clip there works out its stance and contacts the first time a body is drawn as it.
