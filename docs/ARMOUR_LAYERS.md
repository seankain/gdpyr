# Armour layers: light, medium and heavy, and a stamina meter for sprint

Status: **built; unit-tested; measured in the engine (§9).** Built on top of
[`LOADOUT_V2.md`](LOADOUT_V2.md) (LR0–LR10). This document replaces how armour is *chosen* — its
§4.2 choice of helmet, vest and modules one by one, its §7.1 armour panel, and the agent's armour
object of its §9 — and adds a stamina meter to the sprint. The pieces themselves, what a hit is
resolved against (`BodyArmour`, LOADOUT_V2 §4.2), are unchanged. Every number in §2–§4 is the
engine-free rules' (`Scripts/Sim/ArmourLayers.cs`, `Scripts/Sim/Stamina.cs`, `Loadout.SpeedScale`),
pinned by `Tests/ArmourLayersTests.cs` and `Tests/StaminaTests.cs`.

Companion documents: [`LOADOUT_V2.md`](LOADOUT_V2.md) (the pieces, weight, the loadout screen),
[`LOADOUT.md`](LOADOUT.md), [`NETCODE.md`](NETCODE.md) §7 (the player record),
[`AGENT_API.md`](AGENT_API.md), [`DEMOS.md`](DEMOS.md).

---

## 1. What is asked

> The armor component of the loadout interactions is too complicated to be fun for players. There
> should just be 3 selectable layers of armor. Light, Medium and Heavy. Light should have
> significant mobility bonuses in sprinting and sliding. There should be a stamina meter for
> sprinting that depletes faster on a gradient based on armor and equipment load. Heavy players
> also have a slower maximum sprinting speed.

Before this change a kit chose a helmet (none, standard, heavy), a vest (none, light, medium,
heavy) and any of four modules (neck, arms, groin, legs): 3 × 4 × 16 = 192 armour combinations,
each with its own weight, coverage and speed. Sprint was unlimited.

## 2. The layers

A kit names one of three layers. Each layer is a fixed set of the existing pieces; the vest's tier
names the layer, and the helmet and modules follow from it (`ArmourLayers.Wear`). The validator
(`Loadout.Check`) refuses any helmet, vest and modules that are not exactly one layer's
(`ArmourLayers.IsWorn`) as `invalid`; there is no "no armour" kit.

| Layer | Pieces | Armour weight | Regions covered | Share of hits covered¹ |
|---|---|---|---|---|
| **Light** (default) | standard helmet 1.4 kg, light vest 3.0 kg | **4.4 kg** | head, torso | 30.3 % |
| **Medium** | standard helmet 1.4, medium vest 6.0, neck 0.6, groin 0.8, legs 2.4 | **11.2 kg** | head, neck, torso, groin, legs | 84.4 % |
| **Heavy** | heavy helmet 3.0, heavy vest 10.0, neck 0.6, arms 1.6, groin 0.8, legs 2.4 | **18.4 kg** | every region | 100 % |

¹ The loadout screen's *covered* row: the share of the reference spread's hits that land on a
region the layer covers (`LoadoutEditor.ReadoutOf`).

The default kit (`Loadout.DefaultKit`) wears the light layer: 14.2 kg, of which 9.8 kg is
equipment (everything but the armour: the base kit, the build loaded, the spares, pistol
magazines and grenades — `Loadout.EquipmentKg`). The weight line's reference is the default kit's
weight (`Loadout.ReferenceKg`), so it moves with the light vest from 11.2 kg to 14.2 kg:
`Loadout.SpeedScale = clamp(1 + 0.02 × (14.2 − kg), 0.70, 1.12)` reads 1.00 for the default kit, which
walks and sprints as fast as the vestless default kit did, and the line's floor moves from 26.2 kg to
29.2 kg.

## 3. Stamina

### 3.1 Rules — `Scripts/Sim/Stamina.cs`

The meter is whole numbers, so the server, the owning client and a replay step it to the same unit.

| Rule | Value |
|---|---|
| Full meter | 60 000 |
| A tick of sprint with a walk key down | drains `Mobility.StaminaDrain` (§3.2); the rest count restarts |
| A tick of slide | holds the meter; the rest count restarts |
| Any other tick (walk, idle, crouch, jump, fall, ladder, seated) | rests; after 60 rested ticks (1 s) refills 250 a tick |
| Starting a sprint | needs a fresh press of the sprint key and at least 12 000 (a fifth) |
| An empty meter | ends the sprint, as letting go of the key does |
| A new life | starts full and rested (`fps_controller.RefillStamina`, from `PlayerManager.TeleportToSpawn`) |

Consequences: empty to full takes 60 + 240 = 300 ticks (5 s); empty to a startable sprint takes
60 + 48 = 108 ticks (1.8 s). The meter is stepped by the state that ran the tick
(`fps_controller.StaminaUseOf`), so the tick on which a sprint starts is a rest tick and the tick on
which it ends is a drain tick.

### 3.2 The drain gradient

```
drain per tick = max(1, round(100 × layer factor × equipment factor))
layer factor     light 0.70 · medium 1.00 · heavy 1.60
equipment factor clamp(1 + 0.04 × (equipment kg − 9.8), 0.60, 2.00)
```

The armour is graded by the layer factor and the rest of the kit by its weight, so neither counts
twice. 9.8 kg, the reference, is computed from the default kit (`Loadout.ReferenceEquipmentKg`),
so the default kit's equipment factor is exactly 1. Drain per tick, and the seconds of sprint a
full meter lasts:

| Equipment | Equipment factor | Light | Medium | Heavy |
|---|---|---|---|---|
| 2.0 kg (no primary, empty rig) | 0.688 | 48 (20.8 s) | 69 (14.5 s) | 110 (9.1 s) |
| 8.0 kg | 0.928 | 65 (15.4 s) | 93 (10.8 s) | 148 (6.8 s) |
| **9.8 kg (default kit)** | **1.000** | **70 (14.3 s)** | **100 (10.0 s)** | **160 (6.25 s)** |
| 12.0 kg | 1.088 | 76 (13.2 s) | 109 (9.2 s) | 174 (5.8 s) |
| 15.4 kg (the juggernaut's) | 1.224 | 86 (11.6 s) | 122 (8.2 s) | 196 (5.1 s) |
| 17.9 kg (launcher, nine carriers) | 1.324 | 93 (10.8 s) | 132 (7.6 s) | 212 (4.7 s) |
| 25.0 kg | 1.608 | 113 (8.8 s) | 161 (6.2 s) | 257 (3.9 s) |
| 34.8 kg and over | 2.000 | 140 (7.2 s) | 200 (5.0 s) | 320 (3.1 s) |

Seconds are `ceil(60 000 / drain) / 60`. On the default kit the light layer sprints 2.29 times as
long as the heavy one from a full meter (858 ticks against 375).

### 3.3 Computer players — `Scripts/Sim/BotBrain.cs`

A bot holds a sprint under way until the meter ends it; after that it lets go of the key and
presses again only once half the meter is back (`BotBrain.SprintResumeFraction` = 0.5), so it walks
while the meter refills instead of starting sprints a fifth of a meter would end at once.
`BotPilot` hands the brain the character's meter and whether it is in the sprint state.

## 4. Movement — `Scripts/Fps/PlayerSprintingState.cs`, `PlayerSlidingState.cs`

Each layer's factors, against the medium layer (`ArmourLayers`), on top of the weight line, which
scales every movement state:

| Factor | Light | Medium | Heavy |
|---|---|---|---|
| Sprint speed × | **1.10** | 1.00 | **0.85** |
| Slide start speed × | **1.20** | 1.00 | 1.00 |
| Slide length × | **1.40** | 1.00 | 0.80 |
| Stamina drain × | **0.70** | 1.00 | 1.60 |

### 4.1 Sprint

The sprint state's authored 8 m/s × `SpeedScale` × the layer's sprint factor. A heavy kit's top
sprint is therefore 0.85 of what its weight alone allows, besides the heavier weight itself. The
default kit in each layer:

| Default kit in | Weight | `SpeedScale` | Walk | Sprint | Against light |
|---|---|---|---|---|---|
| Light | 14.2 kg | 1.000 | 5.0 m/s | **8.8 m/s** | 1.00 |
| Medium | 21.0 kg | 0.864 | 4.32 m/s | **6.912 m/s** | 0.79 |
| Heavy | 28.2 kg | 0.720 | 3.6 m/s | **4.896 m/s** | 0.56 |

### 4.2 Slide

A slide starts from a sprint faster than 6 m/s (`WeaponCatalog.SlideMinSpeed`) on a press of
crouch. On entering it the horizontal velocity is multiplied by the slide boost; the slide keeps
that speed (no steering) for the authored slide — the scene's `sliding` animation, 5 s played at
4, 1.25 s = 75 ticks — × the slide length, after which the character crouches. The stamina meter
holds through it (§3.1).

| Default kit in | Slide starts at | Lasts | Carries |
|---|---|---|---|
| Light | 8.8 × 1.20 = **10.56 m/s** | 1.25 × 1.40 = **1.75 s**; 104 ticks measured² | **18.5 m**³ |
| Medium | 6.912 m/s | 1.25 s; 75 ticks measured² | 8.6 m |
| Heavy | — | — | its 4.896 m/s sprint is under 6 m/s: too heavy to slide |

² In the sliding state, in the engine (§9). The slide ends on the animation's `Finish` key at 5 s,
so the tick it ends on is the animation clock's: the light layer's 1.75 s is 105 ticks on paper and
104 in the engine, the medium layer's 75 on both.
³ What the loadout screen shows (`KitReadout.SlideMeters`: start speed × 1.25 s × the length); over
the 104 measured ticks the light slide carries 18.3 m.

**No heavy kit slides with the authored speeds.** The 6 m/s threshold is older than the layers
(LOADOUT_V2 §7.1's *too heavy to slide*); the heavy layer's armour weight and sprint factor together
keep every heavy kit under it. The lightest heavy kit — no primary, an empty rig: 2.0 kg of equipment
and 18.4 kg of armour, 20.4 kg — sprints at 8 × 0.876 × 0.85 = 5.957 m/s, 0.7 % short of it
(`ArmourLayersTests.NoHeavyKit_Slides_TheLightestSprintsUnderTheSlidesSixMetresASecond`). The heavy
layer's slide length, 0.80 (60 ticks), applies only if the authored sprint or the threshold change.
A medium kit slides under 26.7 kg (`SpeedScale` 0.75, a sprint of 6 m/s). **Every light kit
slides**: its slowest sprint, at the weight line's floor, is 8 × 0.70 × 1.10 = 6.16 m/s.

## 5. The loadout screen, the HUD, presets and computer players' kits

- **Kit tab** (`Scripts/Ui/Loadout/ArmourDoll.cs`, `LoadoutEditor`): the three layers side by side,
  each a column of what its pieces weigh, the share of hits they cover, the sprint, the slide, the
  seconds of sprint a full meter holds and the hits to kill against each rifle round, worked out for
  the kit as it stands with that layer in place of the worn one. The worn column is lit; another
  column's figure is green where it beats the worn layer's and red where it falls short. A click on
  a layer's heading wears it, `V` steps light → medium → heavy → light (`EditorAction.CycleArmour`),
  and the pointer over a heading previews that layer in the footer. Under the table, the body wearing
  the layer, each piece in its protection class's colour.
- **Footer** (`LoadoutFooter`): `LOAD 14.2 kg   SPEED 100 %   walk 5.0 · sprint 8.8 m/s · slides ·
  stamina 14.3 s`; a kit too heavy to slide reads `too heavy to slide`.
- **HUD** (`HudKit`, `CombatHud`): a stamina bar under the health with a mark at a fifth, blue while
  a sprint can start, amber under a fifth, red when empty, and the seconds of sprint it holds at the
  kit's drain. The owning client predicts it with the movement (§7).
- **Presets** (`LoadoutStore.Seed`): Rifleman medium (20.1 kg, sprint 7.1 m/s, 10.4 s), Marksman
  light (15.9 kg, 8.5 m/s, 13.3 s), Breacher heavy (26.4 kg, 5.1 m/s, too heavy to slide, 6.7 s),
  Anti-armour medium (24.2 kg, 6.4 m/s, 8.9 s).
- **Computer players' kits** (`BotKits`): rifleman light (13.3 kg, `SpeedScale` 1.02), marksman light
  (15.9 kg, 0.97), anti-armour medium (24.2 kg, 0.80).

## 6. Kit forms

| Where | Form | Pieces written before the layers |
|---|---|---|
| Agent `loadout` / `spawn` `kit`, v2 form | `"armour": "light" \| "medium" \| "heavy"` | The pieces object `{"helmet", "vest", "modules"}` still reads, as the pieces it names; the validator refuses them as `invalid` unless they are exactly one layer's. A name that is no layer's is `bad_request`. |
| Agent old form | `{"primary", "magazines", "grenades", "armour": "light"}` | `"armour": "none"` is refused as `invalid`: no layer is none. |
| Console `loadout` | `loadout rifle 5 3 medium` | as the old form |
| `user://loadouts.cfg` | pieces, as before | `Loadout.Sanitize` wears the layer the vest names (light for no vest) and the load note says `armour standard helmet · medium vest · neck → medium`. |
| Scenario `kit` | either agent form; `ScenarioKit.Armours` = light, medium, heavy | — |

Any case is read (`ArmourLayers.TryParse`); a kit written out names its layer in lower case.

## 7. On the wire

- **The player record, v4: 45 bytes** (was v3, 42; `PlayerSnapshot.SizeBytes`). Bytes 42–43: what is
  left of the meter, a little-endian uint16 clamped to 60 000; byte 44: its rest count, 0 to 60, in
  the low six bits (`SnapshotCodec.StaminaRestMask` = `0x3F`); the top two bits are written clear.
  The armour pieces are carried as before (the kit byte's tiers and the points), so a body is drawn
  and hit as its pieces.
- **Prediction** (`PredictionLedger.Decide`): the meter is part of the simulated state; a predicted
  meter that differs from the server's in any unit is a misprediction and replays, as a position
  past the threshold does. `CharacterState` carries it; `fps_controller.CaptureState`/`RestoreState`
  save and restore it with the body.
- **Mobility**: derived from the kit alone (`Loadout.MobilityOf`), so the server and the owning
  client hold the same one; set on the character before every simulated tick beside the speed scale.
- **Demos: format 9** (`DemoFormat.Version`). A version-8 demo's 42-byte records would misread from
  the second record on, so it is refused with its reason. Playback sets each body's mobility from the
  recorded kit and its meter from the record.

## 8. Agent API: `gdpyr-agent-obs-6`

- Ground vector: 157 floats; `kit.stamina` (the meter over full, 0 to 1) at offset 156. Every offset
  before it is where `-5` put it.
- Extras, raw: `self.armour_layer` (1 light, 2 medium, 3 heavy) at 30, `self.stamina` (0 to 60 000)
  at 31, `self.stamina_drain` (units a tick of sprint drains, 1 to 320) at 32.
- An answer that echoes a kit names its armour by layer (`"armour": "medium"`, old form and v2);
  the `kit` event's `armour` is the layer's number, its vest's tier. `tools/gdpyr_env` and
  `tools/Gdpyr.AgentClient` name the schema `-6`; the .NET client's `GdpyrKit.Armour` defaults to
  `light`.

## 9. Verification

Measured on this branch with Godot 4.6 .NET, headless on Linux x86-64, and .NET 8.0.

### 9.1 Unit tests

`dotnet test Tests/`: **5 244 passed, 0 failed**, of them `ArmourLayersTests` (27) and
`StaminaTests` (41): the layers' pieces, weights and factors, the validator's refusals,
§3.2's drain table, §3.1's rules to the unit, that no heavy kit slides and every light kit does
(§4.2), the player record v4 and demo format 9.

### 9.2 Engine checks

| Check | Facts | What it shows for this change |
|---|---|---|
| `primary-catalog-checks.sh` | 37 of 37 | the default kit in the light layer weighs 14.20 kg, its equipment 9.80 kg |
| `loadout-wire-checks.sh` | 32 of 32 | a client in the medium layer (drain 129 a tick, for its kit) and the host step its meter alike at every tick both hold, over a minute in which the meter took 702 values and the last sprint emptied it; the minute is a version-9 demo (1 893 player records) and a version-8 copy is refused: `demo format version 8; this build reads 9` |
| `loadout-screen-checks.sh` | 108 of 108 | the kit tab's layers for the check's kit: sprint 9.0, 7.1 and 5.0 m/s, 14.9, 10.4 and 6.5 s of stamina; `V` and the mouse wear the medium layer whole; the pointer over HEAVY previews 20.1 → 27.3 kg and 10.4 → 6.5 s; presets survive a restart; on a listen host, Enter takes the default kit in the medium layer and the player's mobility becomes that layer's (sprint × 1.00, drain 100 a tick), and a preset taken at the locker arrives whole |
| `body-kit-checks.sh` | 17 of 17, run alone | each layer's pieces drawn on the host, the client, a demo's playback and three bodies side by side; the client sees each of the host's three kit changes in the first snapshot after it, 2, 1 and 2 ticks later (one every 2 ticks). Beside other engine runs the same fact failed twice, the client seeing the changes 12, 7 and 2 ticks after them, then 1, 20 and 1 |

### 9.3 Scenarios

`./scripts/playtest.sh Tests/Scenarios/*.json`, the 93 files in nine shards run side by side: **86 pass, 6 fail
and 1 is refused at setup**. The re-pinned scenarios below were each run again after their change and pass.
Of the seven others, `pacing_hit_tokens` fails on a fault the light vest exposes, and the other six fail
at `76450c9`, before this change, on the same claims (§9.4). The scenarios this change added or changed,
over their two seeds (identical in both unless a range is given):

| Scenario | Measured |
|---|---|
| `stamina_sprint.json` (new) | drain 70, 100 and 160 a tick; in the sprint state 859, 721 (601 + 120) and 496 (376 + 120) ticks; light's second press, 42 ticks after its meter emptied, starts nothing; the meters end at 25 250, 48 100 and 40 960, which §3.1 gives to the unit |
| `slide_layers.json` (new) | the slides start at 10.56 and 6.912 m/s (the observation's −0.66 and −0.432 of 16 m/s) and last 104 and 75 ticks; the heavy kit sprints at 4.896 m/s (−0.306) and never slides |
| `weight_speed.json`, `weight_speed_v2.json` (the heavy seat from x = −45, §9.4) | stripped : default : heavy distances 1.12–1.123 : 1 : 0.544; top speeds 9.86, 8.8 and 4.75 m/s (the observation's −0.616, −0.55 and −0.297 of 16 m/s). The heavy seat's walk is 0.70 of the default's and its sprint 0.541, and stepping each tick's velocity 10 % toward its state's speed gives 0.543 |
| `armour_vs_rifleman.json` | the light layer dies to 5–6 rifle hits, of which it absorbs one (7 on the vest or 22 on the helmet); the heavy layer to 8–10, absorbing 99–105; the light seat replaces the seat with no armour, which no kit can be |
| `armour_regions.json` | on the light layer the vest takes 7 of a 5.56's 20, the helmet 22 of 43, the bare thigh nothing |
| `pump_pattern.json` | 9, 5 and 3 pellets hit at 10, 20 and 30 m as before; on its light layer the vest takes 4 of a pellet's 12 and the helmet 13 of 25.8 |
| `penetration_vs_vest.json` | the medium vest takes 18 of a .308's 60 and 10 of a 5.56's 20 |
| `vehicle_tank_direct_hit.json`, `vehicle_wreck_ejects.json` | the wreck's 50 to a driver in the light layer, 9 of it to the vest |
| `bot_kits_role_seat_default.json` | a seat on the rifle bot's slot starts in the default kit, now in the light layer: armour tier 1 and 35 armour, where it wore none |

### 9.4 Found while measuring

- **Two observations a tick.** In stepped mode a seat at `step_mul` 1 is sent an observation on its
  decision tick and another after the step's answer, and the harness reads both, so an
  `observation.*` sum or count is twice the ticks: `stamina_sprint` claims 1 718, 1 442 and 991
  sprint observations for 859, 721 and 496 ticks (991: the heavy seat's last frame arrives after the
  harness's last read, 2 289 frames to the others' 2 290). [`AGENT_API.md`](AGENT_API.md)'s metric
  table now says so; ratios of such sums, as `weight_speed` claims, are not affected.
- **The slide ends on an engine frame.** Its end is the `sliding` animation's key, and the player's
  `AnimationPlayer` advances on the engine's physics frame (`fps_controller._Ready`), which stepped
  mode does not hold ([`AGENT_API.md`](AGENT_API.md) §5.2). A frame held mid-slide moves the
  animation and not the character: with the server and harness on one core beside three busy
  loops, the light slide lasted 103 ticks in one of two seeds, 104 in the other. `slide_layers`
  claims the light slide at 98–105 ticks and the medium at 70–76 for this.
- **Lane x = −40.** The heavy launcher kit, sprinting at 4.76 m/s from (−40, 1, 35), covers 3.6 %
  less ground than the same kit from x = −45, −50 or −60, which matches the step toward its speed
  within 0.25 %; it moves only along z there, and a heavy rifle kit (4.896 m/s) and a medium one
  match that step in the same lane. Before the layers it sprinted at 5.6 m/s and lost no ground
  there. `weight_speed` and `weight_speed_v2` start their heavy seat at x = −45.
- **A unit's round hits a player as the player stands up.** `pacing_hit_tokens` claims that no
  unit hits a player it holds no hit token on (`hit_token` act 2, [`ENGAGEMENT.md`](ENGAGEMENT.md)
  E2), and in seed 1 one does. The light vest keeps the east seat alive through the heavy gunner's
  110.9 (19 absorbed, 8 left), which killed the vestless default kit; 1–4 ticks after the seat next
  rises from its crouch (`peek_over_wall`), a rifleman with no token on it hits it, and it dies.
  Three runs: up on tick 932, hit on 935 (head); up on 947, hit on 951; and at `76450c9`, before
  this change, with the seats in a standard helmet and a light vest, up on 933, hit on 934 (torso).
  At `76450c9` in its own default kit the seat dies to the gunner on tick 748 and the claim holds.
  The guard keeps a round aimed beside a player 0.2 m off the player's capsule as it is when the
  round is fired (`UnitManager.TokenAimOf`, `MissRing.Aim`); standing up is applied on one tick
  (`PlayerCrouchingState`), the capsule's top going from 0.9 m to 2.0 m over the feet, and a rifle
  round is in the air for up to 10 ticks inside a unit's engage range (`TokenFlightTicks`). It is
  a third fault of the kind E2 fixed two of (the round's fall, fire at a place); this change does
  not touch the guard. Guarding a crouched player's standing capsule would close it, at the cost of
  every round now aimed to pass just over a crouched head; that is left for decision, and the
  scenario fails until it is made.
- **Six scenarios fail before this change.** At `76450c9`, with its own harness and scenario
  files, each fails as it does here. All six are among the eight [`ENGAGEMENT.md`](ENGAGEMENT.md)
  records failing at its E0 suite; the other two, `htn_locker_runner_kit` and `htn_squad_retreats`,
  pass here.
  - `htn_commander_trains` stops at its setup: `structure_refused: no sniper_tower at (120, -80):
    the ground is too steep`.
  - `tactics_move_to_node` enters no drill phase past holding the point (2) in any of its three
    seeds, so its claim of a bound (phase 5) fails. In both builds the drill starts on the same
    ticks (approach on 80, 7 880 and 15 680; holding the point on 750, 8 550 and 16 350), and the
    squad takes the node in every seed.
  - `vehicle_4x4_small_arms` counts 58 hull hits in seed 1 and 73 in seed 2, in two runs of each
    build, against its claim of at least 60.
  - `htn_strategist_digs_in`: in seed 2, the second episode of the run, the builder places one
    pillbox, on tick 17 146, and nothing more, so no sandbags go down at home. Run alone, seed 2
    lays them in either build.
  - `operative_covering_fire`: in seed 3 an `operative` record has act 1 and the mark lives.
  - `locker_resupply_under_fire`: in seed 1 the wearer dies and no unit is lost, so no armour comes
    back, and seed 3 ends with 50 armour of 60. The seat's `"armour": "medium"` now wears the
    medium layer, whose modules take hits the vest alone did not: in seed 1 the rifleman's rounds
    strike the legs and groin, the modules take 8 of 20 from each of the first seven and 4 from the
    eighth, and the wearer dies to that eighth, on tick 459; at `76450c9` it absorbed nothing and
    died to its 5th hit, on tick 182. So here the claim of at most 7 hits fails as well, and the
    claim that something is absorbed passes.

## 10. Files

| Concern | Files |
|---|---|
| Rules | `Scripts/Sim/ArmourLayers.cs` (new), `Scripts/Sim/Stamina.cs` (new: `Stamina`, `StaminaState`, `StaminaUse`, `Mobility`), `Scripts/Sim/Loadout.cs`, `Scripts/Sim/WeaponSim.cs` |
| Movement | `Scripts/Fps/fps_controller.cs`, `State.cs`, `PlayerWalkingState.cs`, `PlayerSprintingState.cs`, `PlayerSlidingState.cs`, `Scripts/Net/PlayerManager.cs`, `Scripts/Fps/PlayerCombat.cs`, `Scripts/Core/WeaponCatalog.cs` |
| Wire | `Scripts/Sim/PlayerSnapshot.cs`, `SnapshotCodec.cs`, `CharacterState.cs`, `PredictionLedger.cs`, `Scripts/Sim/Demo/DemoFormat.cs` |
| Screen and HUD | `Scripts/Sim/LoadoutEditor.cs`, `KitReadouts.cs`, `LoadoutStore.cs`, `Scripts/Ui/LoadoutScreen.cs`, `Scripts/Ui/Loadout/ArmourDoll.cs`, `LoadoutFooter.cs`, `HudKit.cs`, `Scripts/Ui/CombatHud.cs`, `Scripts/Ui/GameConsole.cs` |
| Bots | `Scripts/Sim/BotBrain.cs`, `Scripts/Bots/BotPilot.cs`, `Scripts/Sim/BotKits.cs` |
| Agent | `Scripts/Sim/Agent/AgentJson.cs`, `AgentObservation.cs`, `AgentProtocol.cs`, `Scripts/Agent/AgentServerOps.cs`, `AgentGroundView.cs`, `tools/Gdpyr.AgentClient`, `tools/gdpyr_env/gdpyr_env.py`, `tools/Gdpyr.Playtest/Scenario.cs` |
| Tests | `Tests/ArmourLayersTests.cs`, `Tests/StaminaTests.cs` (new); the loadout, codec, demo, ledger, agent and bot tests updated |
| Engine | `tools/EngineChecks/{BodyKit,LoadoutWire,LoadoutScreen,PrimaryCatalog}Checks.cs`; scenarios `stamina_sprint.json`, `slide_layers.json` (new), `weight_speed.json`, `weight_speed_v2.json`, `armour_vs_rifleman.json`, `armour_regions.json`, `pump_pattern.json`, `penetration_vs_vest.json`, `vehicle_tank_direct_hit.json`, `vehicle_wreck_ejects.json`, `bot_kits_role_seat_default.json` and the scenarios whose kits named `"armour": "none"` updated (§9.3) |
