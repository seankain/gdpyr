# Third person and cover

Status: **experimental, on the `third_person` branch for playtesting before any merge to `main`.**
The ground force is drawn over the shoulder instead of from the eye, and a ground player can take
cover against walls: slide up to one and hold it, rise or lean out to aim, fire blind and throw
grenades from behind it. Everything else about the ground game is unchanged.

| Part | File |
|---|---|
| the camera's rules: shoulder, boom, the sights that keep the shoulder, the converged look | `Scripts/Sim/ThirdPerson.cs`, tested by `Tests/ThirdPersonTests.cs` |
| the cover rules: heights, sliding in, moving along, leaning, firing and throwing from cover | `Scripts/Sim/PlayerCover.cs`, tested by `Tests/PlayerCoverTests.cs` |
| the camera | `Scripts/Fps/ThirdPersonView.cs`, the `ThirdPersonView` node of `Scenes/fps_controller.tscn` |
| the converged look and the walk turned to the camera | `Scripts/Fps/LocalInputSampler.cs` |
| the rays that find and hold a wall, the lean, where rounds and grenades leave from | `Scripts/Fps/fps_controller.Cover.cs` |
| the two movement states | `Scripts/Fps/PlayerCoverState.cs`, `Scripts/Fps/PlayerCoverPeekState.cs`, the last two children of `PlayerStateMachine` |
| the cover rule applied to the weapons, server and prediction | `Scripts/Match/CombatManager.cs` (`CoverInput`, `Fire`, `Throw`, `PredictShot`, `PredictThrow`) |
| the reticle and the prompt | `Scripts/Ui/Reticle.cs`, `Scripts/Ui/CombatHud.cs` (`CoverLine`) |
| the engine check | `tools/EngineChecks/ThirdPersonChecks.cs`, run by `scripts/third-person-checks.sh` |

The AI's cover — the board of low walls and blocks that bots and units fight from — is
[`docs/COVER.md`](COVER.md). It is unchanged; the two share only the 0.9 m height under which
something is not cover (`CoverBoard.MinHeightMeters`, `PlayerCover.MinProbeMeters`).

## 1. Keys

| Key | |
|---|---|
| `C` (`cover`) | take cover against the wall in reach; again, leave it |
| `X` (`shoulder_swap`) | the camera over the other shoulder |
| right mouse (`aim`) | as before; in cover, rise over a low wall or lean out of the end of a high one |
| left mouse (`fire`), `G` (`throw_grenade`) | as before; in cover and not aiming, blind fire and a throw over or round it |
| console `thirdperson [on\|off]` | over the shoulder (the default here) or from the eye, to compare the two |

`C` and `X` are also the strategist's Patrol and Attack-move, as `B` is both fire mode and Defend.
They do not meet: a strategist is never alive on the field, so the frames of their character carry
the look alone (`InputFrame.LookOnly`), and the strategist's camera reads its keys only in the
chair.

## 2. The view over the shoulder

### 2.1 Where the camera is

The camera looks along the player's look from behind a shoulder: 0.6 m to the side and 0.2 m above
a pivot, and 2.6 m back from there along the look (`ThirdPerson.Shoulder`, `CameraAt`). The pivot is
0.3 m under the top of the body's capsule, measured from the capsule — standing 1.7 m over the
floor, crouched 0.9 m — and behind a low wall it is held 0.35 m over the wall's top, so the view is
over the wall the body is crouched behind. A lean out of high cover carries it (§4.4). It follows a
crouch, a stand and a step in about a tenth of a second and snaps across a teleport.

The shoulder and then the boom are swept with a 0.2 m sphere against the world and vehicles, so the
camera never passes into a wall: a wall behind the body shortens the boom at once, and it grows back
at 6/s once clear. At the end of a high wall the camera goes over the shoulder on the side the wall
ends, the side a lean goes out of; elsewhere it is the player's choice, `X`.

### 2.2 Who draws

On foot, the shoulder camera. The eye camera — the body's own, where rounds leave from and what
every bot looks for — draws instead in a crew vehicle's passenger or gunner seat, behind a mounted
gun, and at a telescopic optic's eyepiece (§3.1). The strategist's camera, a drone's and a driver's
chase camera are left alone. `fps_controller.EnterFirstPerson`, which every one of those calls on
the way back, hands the view to the shoulder camera when it is on.

The camera is presentation only. Nothing it does moves the eye, and the simulation is fed nothing
from it but the look the next frames carry (§3.2), which is a client's to choose like any look.

### 2.3 The body, its kit and its shots

Over the shoulder the local body is drawn whole, with the kit it wears (armour, rig, the primary in
its hands or slung), which every other player was already drawn with (`docs/LOADOUT_V2.md` §11
LR8); the viewmodel is put away. At the eyepiece, in a seat or behind a gun, the body is back to
casting its shadow only and the viewmodel is out. Its arms show its own shots and throws on the
tick they are predicted, and its own muzzle flash is drawn where its muzzle is held, following the
body rather than the camera. A corpse seen over the shoulder falls as anyone else's does.

Hits shake the shoulder camera as they shake the eye's (`docs/HURT_FEEDBACK.md` §2); the camera
also takes the weapon's kick (`AimZoom`), so the reticle is where the next round goes.

### 2.4 Turning it off

The console's `thirdperson off` puts the eye camera up and the body back to its shadow at once;
`thirdperson on` puts the shoulder back up. There is no launch flag: the default on this branch is
over the shoulder.

## 3. Sights and the reticle

### 3.1 Which sights keep the shoulder

| Sights | Over the shoulder |
|---|---|
| reflex, iron sights, the pump's full stock, the pistol | the view stays over the shoulder and zooms by the sights' fraction (1.25× reflex: 75° to 63°; 1.1× iron: to 69°); the reticle stays up |
| medium sight, sniper scope | the camera flies from the shoulder towards the eye over the first half of the raise and cuts to the eye camera there: the scope's view and overlay as before (`ScopeOverlay` fades in from 0.55 into the raise, `SightRing` from 0.5) |
| the pump's pistol grip alone, the hammer | nothing to raise: the view stays as it is |

`ThirdPerson.UsesEyepiece` is the split: a scope or a sight picture (`AimSight.Scope`, `Ring`) goes
to the eye, anything else stays over the shoulder. Turn rate is still divided by the magnification
in force (`docs/NETCODE.md` §4.7).

### 3.2 The look the frames carry

The reticle is the middle of the shoulder camera's picture, and the camera is 0.6 m beside the eye
rounds leave from. A round sent along the camera's look would pass beside what the reticle covers,
by more the nearer it is. So the mouse turns the camera's look, and the frame carries another: the
line from the body's shot origin — the eye, or a blind round's origin in cover (§5) — to the first
thing along the camera's line from the body on, or a point 1 km down it
(`ThirdPersonView.TryConverge`, `ThirdPerson.Converge`). It is held within 0.35 rad (20°) of the
camera's look in yaw and pitch, and a point nearer than 1.5 m keeps the camera's look. The walk is
turned by the same difference, so forward is the camera's forward (`ThirdPerson.TurnMoveAxes`).

All of it is at the device end of the boundary (`docs/NETCODE.md` §3.1), as the zoom's turn rate is:
the simulation still gets one absolute, quantized look and walk per frame, and the server, a demo's
playback and every other client see a body that looks where it shoots. When the view leaves the
shoulder — to the eyepiece, a seat, the eye — the camera's look is put where the body's was, so the
scope's view starts where the shoulder aimed and the look does not jump at the cut.

### 3.3 The blocked reticle

The reticle turns red while the round would not reach what it covers: the line from the shot origin
runs into the world first — the reticle over a ledge the eye is under — or cover leaves no shot
(§5). The check is one ray from the shot origin along the converged look, made with the
convergence on the physics frame.

## 4. Cover

### 4.1 Taking cover

`C` with a wall in reach takes it: up to 3 m away along the walk, or else along the look, no more
than 60° off square to its face, on the ground, by a ray 0.9 m above the floor, with the same wall
found again by a ray square to its face. The body slides in square
to the face at 7 m/s and stops 0.55 m off it — the capsule's radius and 5 cm — where it holds. From
a slide the slide stops where it is. The HUD offers it: `[C] take cover` while the look is on a wall
in reach.

Walls are the world layer only: a vehicle is not cover, because a client draws vehicles where it
predicts or interpolates them, and the rays that hold cover run inside the prediction (§4.5).

### 4.2 Heights

A ray at 0.9 m that meets the wall makes it cover; one at 1.35 m that also meets it makes it **high**
cover, else **low** (`PlayerCover.Classify`). A low wall's top is found by a ray down just behind its
face. The two heights fit the AI's: under 0.9 m is not cover for anyone, and over the low wall a
standing body's 1.5 m eye fires with clearance (`CoverBoard`, `docs/COVER.md` §2).

| | in cover | popped out (aim held) |
|---|---|---|
| low | crouched (the crouch's capsule and hit pose); moves along at 2 m/s | stood up over it, the eye at 1.5 m |
| high | standing; moves along at 2.5 m/s | leaned out past its end (§4.4); only at an end with room to lean |

### 4.3 Moving in cover, and leaving it

The walk moves the body along the face only, at the speeds above times the kit's speed scale, and
stops it 0.35 m short of an end. The drawn body turns to face the wall. It leaves cover for: `C`
again; a walk away from the wall within 45° of straight out from it (`AwayDot`); a jump or
a sprint, standing up first where there is room; the wall gone from in front of it; a fall. A
crouched body that leaves stands up if there is room and the crouch key is not held.

### 4.4 Rising and leaning

Holding aim in cover pops the body out. Behind a low wall it stands up over the wall, and is shot
at as a standing body. At the end of a high wall it leans out past the end, up to 0.8 m, less where
something is in the way, and not at all with under 0.45 m of room — measured at the legs and the
head. With both ends in reach (a pillar narrower than a body) it leans out of the one the look is
turned towards.

A lean is virtual: the body's position does not move. The eye, the hitbox and its regions' origin,
and the drawn body move by the lean, so the leaning player sees past the corner, fires from there,
and is hit there; bots and units, which look for `fps_controller.EyePosition` and the hitbox, see
them there. The lean is set again by the peek state every tick and ends on any tick that does not
set it, a rewind into another state included. A remote body in cover is drawn as its owner has it:
its own wall found by the same rays from the snapshot's position, crouched or leaned by the same
rules.

### 4.5 Netcode

Nothing new goes on the wire. The cover key is bit 14 of the frame's buttons (`InputButtons.Cover`),
which was spare. The two states are movement states 8 and 9 in the replicated state id; the agent
observation's movement one-hot covers 0–6 and leaves cover all zero, as it does climbing.

As a ladder is (`docs/LADDERS.md` §2), the wall is found again every tick from where the body is,
never remembered: restoring a position and a state restores everything a replayed tick needs. The
one thing kept between ticks is the wall's normal, as a hint for the first ray; a body whose hint
is stale or missing — a rewind, a remote body — searches round itself with 8 rays for the nearest
wall. The rays are physics queries inside the tick, as the crew vehicles' are; static walls answer
them the same on every peer.

## 5. Firing and throwing from cover

| In cover | The trigger | `G` |
|---|---|---|
| sliding in, not yet against the wall | fires as in the open | throws as in the open |
| popped out | aimed, from the eye (leaned out, from past the end) | from the eye |
| against a low wall, not aiming | **blind**: from 0.15 m over the wall's top, 0.1 m past its face | over the top, from 0.35 m over it |
| against a high wall at an end with room to lean | **blind**: round the end, at shoulder height (1.35 m), as far out as a lean goes | round the end, at head height (1.5 m) |
| against a high wall away from its ends | nothing: the trigger and the throw are dead; a melee swing still hits | nothing |

A blind round goes where the reticle points — along the converged look, kicked by the weapon's
recoil — inside the hip cone widened to at least 6° (`PlayerCover.BlindCone`,
`WeaponSim.BlindFireDirection`), from the same seeded spread the server applies. The rule is applied
to the frame's buttons before the weapon and grenade steps, on the server and in the owner's
prediction alike (`CombatManager.CoverInput`), so a dead trigger neither fires nor spends a round,
and the HUD says `high cover: no shot from here`.

## 6. What is not changed

- Bots, units and the agent API: bots drive no camera, and an agent's seat sends looks as before;
  `cover` is not one of the agent API's button names (`AgentActionCodec.ButtonNames`), so a policy
  cannot take cover yet.
- The demo format: a demo records the frames, which carry the converged look and the cover bit. A
  build from before this branch replays a demo recorded with cover in it wrongly: it does not know
  bit 14 or states 8 and 9.
- The first-person view: `thirdperson off` is the old view, viewmodel and all.

## 7. Checks

`dotnet test Tests/Gdpyr.Tests.csproj` runs `ThirdPersonTests` and `PlayerCoverTests` with the rest.
`./scripts/third-person-checks.sh` (a Godot 4.6 .NET binary on `PATH` or in `$GODOT`) runs the game
on a range it builds above the map:

- **listen**: the shoulder camera draws, behind and to the right, the body whole and the viewmodel
  away; the look the frames carry goes through the point under the reticle near and far; `X` swaps
  the shoulder; a wall behind shortens the boom and it grows back; a reflex zooms over the shoulder;
  each telescopic optic flies the camera to the eye and cuts to the eye camera without the look
  jumping; cover is taken with the key and held 0.55 m off the face; in the middle of a high wall
  the trigger and the throw are dead; at its end the aim leans the body out with the eye and the
  hitbox, aimed and blind rounds are fired and a grenade thrown round it; behind a low wall the body
  crouches, rises with the aim, fires blind and throws over it; the key and a walk away leave it;
  `thirdperson off` and `on`.
- **net**: a dedicated server and a client; the client takes cover, leans out, fires blind, walks
  along the wall and leaves it, predicted, and the server has the player where the client does and in
  the state it does at every stop, with no more mispredictions than ticks the server ran short of
  input.

`SHOTS=dir` saves screenshots of the listen part.

The checks that look at the first-person view — `viewmodel-checks.sh`, `muzzle-effects-checks.sh`,
`rifle-model-checks.sh` and `pump-model-checks.sh` — turn this view off at their start (§2.4). The
rest run with it on, as the game does on this branch.

### 7.1 Runs at this commit

Headless, Godot 4.6 .NET, `--fixed-fps 60`:

| Check | This view | Facts | Process exit |
|---|---|---|---|
| `third-person-checks.sh listen` | on | 54 of 54 | 0, 3 runs of 3 |
| `third-person-checks.sh net` | on | server 6 of 6, client 8 of 8: 0 mispredictions, the worst error 0.4 cm, 14 ticks short of input | 0 |
| `ladder-checks.sh` | on | listen 49 of 49, server 4 of 4, client 6 of 6 | 0 |
| `kick-checks.sh` | on | host 9 of 9, client 6 of 6 | 0 |
| `body-kit-checks.sh` | on | host 8 of 8, client 5 of 5, playback 3 of 3, look 1 of 1 | 0 |
| `weapon-audio-checks.sh` | on | 21 of 21 | 0 |
| `loadout-screen-checks.sh` | on | menu 63 of 63, restart 7 of 7, listen 32 of 32, HUD 2 of 2 and 4 of 4 | 0 |
| `crew-vehicle-checks.sh` (physics, game) | on | 66 of 66, 37 of 37 | 0 |
| `hurt-feedback-checks.sh` | on | listen 25 of 29, server 4 of 4, client 5 of 6 | the number that failed: 4, 0, 1 |
| `viewmodel-checks.sh` | off | 19 of 19 | 0 |
| `muzzle-effects-checks.sh` | off | 30 of 30 | 134, 4 runs of 4 |
| `rifle-model-checks.sh` | off | 32 of 32 | 0 |
| `pump-model-checks.sh` | off | 26 of 26 | 0 |

- **The hurt feedback check's five failures are main's.** The same five — a rifle round's tunnel
  0.462 where 0.375 is asked, a DMR round that kills from 79 health, the killing blow, the round on a
  vest, and the client's rifle round — fail the same way at `f958ad6`, this branch's base. Two more
  failed here at first and are fixed in the check: "at rest the camera is turned as the look says" and
  "once settled, the camera is given back to the look exactly" measured 0.0396° between two equal
  rotations. That is 2·acos(1 − 2⁻²⁴), the least angle an arccosine of a float dot product can give;
  over the shoulder the look the frames carry is pitched off level (−0.0318 rad there, from the
  convergence), and the eye camera's Euler angles were the look's to the last digit. At the base both
  facts hold. The check now takes the angle from the half angle's sine and cosine.
- **Processes that abort as they quit.** `FATAL: Condition "csharp_lang &&
  !csharp_lang->script_bindings.is_empty()"`, `handle_crash`, exit 134, after every fact has held: a
  C# object finalized after the .NET runtime has gone (`docs/LEVEL_EDITOR.md`, "crashes as it exits").
  The muzzle effects check ended so in 4 runs of 4 here and in 2 of 4 at `f958ad6`. The third-person
  listen part ended so in 5 runs of 5; with its range freed before the quit, in 3 of 3; with the range
  freed and the garbage collected and finalized (`GC.WaitForPendingFinalizers`) before the quit, in 0
  of 3, which its check now does (`ThirdPersonChecks.LetGo`). So objects the game itself lets go of
  are among those finalized late, and whether this view makes the game's own quit abort more often
  than main's is not measured.

## 8. Known issues

- **The eye at 0.6 m.** The eye camera's node rests at 0.596 m above the feet until the walk, crouch,
  jump or slide animation first moves it to 1.5 m (`docs/VIEWMODELS.md` §7), and rounds leave from
  the eye. Over the shoulder the view is from the capsule's height whatever the node does, so a
  player who has not moved since spawning fires from 0.6 m while looking from 1.9 m: the reticle
  turns red when that matters. Cover's crouch and stand put the eye where the crouch animation does,
  0.75 m and 1.5 m above the origin.
- **Postures in cover are instant**, as the crouch's own stand-up is: crouching on arriving at a low
  wall, standing to rise over it, and stopping a slide to take cover all happen in one tick.
- The camera's swept boom and the reticle's line are presentation and use this client's drawn world:
  over a remote player's interpolated capsule the look converges on where that player is drawn.
- **A log line each time cover crouches or stands the body**: `AnimationMixer ... 'sprinting', Value
  Track: 'CameraController/Camera3D:position:z' must have at least one key to cache for blending`.
  The sprint animation's bezier track for the eye's z has no points (`Scenes/fps_controller.tscn`,
  unchanged on this branch); the error is printed as the crouch animation is played and sought.
