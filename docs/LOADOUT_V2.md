# Ground-force loadout v2: the loadout screen, primary builds, armour by region, the chest rig — design plan

Status: **planned, nothing built.** Planned from the code at `68c4a54`, on top of
[`LOADOUT.md`](LOADOUT.md) (L0–L8, built). Decisions LR-D1 to LR-D25 (§3) are the defaults the
plan is written against — flag any you disagree with before LR1 starts. Every number in §4 comes
from [`loadout-v2/kit_model.py`](loadout-v2/kit_model.py), which mirrors the engine-free rules it
extends (`Loadout.SpeedScale`, `BodyArmour.Absorb`, `Ballistics.Step`) and prints each table:
`python3 docs/loadout-v2/kit_model.py`. The images in §7 are rendered from
[`loadout-v2/mockups/`](loadout-v2/mockups) (`node docs/loadout-v2/mockups/render.mjs`).

Companion documents: [`LOADOUT.md`](LOADOUT.md) (the kit, body armour, weight, the locker panel,
resupply — this plan replaces its §4.1 primary choice, §4.3 single vest, §7.2 panel and §7.3 death
screen line), [`NETCODE.md`](NETCODE.md) §4 (projectiles), §7 (the player record),
[`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §7 (the accuracy cone), [`VIEWMODELS.md`](VIEWMODELS.md),
[`AGENT_API.md`](AGENT_API.md), [`HTN_BOTS.md`](HTN_BOTS.md) §5.1, [`DEMOS.md`](DEMOS.md).

---

## 1. What is asked

1. **One loadout menu**, reachable before a game and during one, that is a coherent visual
   experience rather than a row of number keys.
2. **Helmet:** heavy, default or none.
3. **Vest:** light, medium or heavy.
4. **Armour modules:** arm, leg, groin and neck. Each adds weight, slows the player and reduces damage
   further.
5. **A chest rig** with a fixed number of slots — six across the cummerbund, four on the chest
   between the shoulder straps — into which the player interactively places primary magazines,
   secondary magazines and grenades.
6. **The primary is a configuration, not a choice of weapon.** The assault rifle and the DMR become
   one rifle with parts: stock (standard, telescoping, none), optic (sniper, medium range, reflex,
   iron), receiver (5.56 mm / .223, .300, .308, .50), magazine (30, 60, 200-round drum), barrel
   (compact, standard, marksman). The sketch also draws a bipod.
7. **A pump-action primary replaces the launcher:** stock (full, pistol grip only), receiver
   (12 ga, 2-bore heavy HESH), magazine tube capped at 8 for 12 ga and 2 for HESH, barrel (compact,
   standard, long) for effective range.
8. **Follow-on effects** on the weapon locker and on ground-force shooting: larger rounds do more
   damage and penetrate more armour, cost weight and speed, and each round has its own ballistics,
   fire rate and recoil.
9. **A design plan with refined UI images** — this document and §7.

## 2. What the code does today

| Concern | Today | Where |
|---|---|---|
| The kit | A primary (none, DMR, rifle, launcher), nine pouches shared between magazines and up to three grenades, and a vest. Hammer and pistol always carried. | `Scripts/Sim/Loadout.cs`, `LoadoutSelection` in `Scripts/Sim/WeaponSim.cs:294` |
| Choosing it | The locker panel (`E` within 1 m) and the death screen's next-spawn line; keys `1`–`0`, `Enter`, `Backspace`, `D`. Not reachable from the main menu or the pause menu. | `Scripts/Ui/LoadoutPanel.cs`, `Scripts/Sim/LoadoutDraft.cs`, `Scripts/Ui/PauseMenu.cs` |
| Weapons | Rifle: 600 rpm auto, 30 rounds, 20 damage, 5.56 at 340 m/s. DMR: 120 rpm semi, 10 rounds, 60 damage, 7.62 at 400 m/s, 4× scope. Launcher: 40 rpm, one 40 mm grenade at 90 m/s. Rifle and DMR are drawn as box meshes; the launcher has a Blender model. | `Weapons/rifle/rifle.tres`, `Weapons/dmr/dmr.tres`, `Weapons/launcher/launcher.tres`, `Weapons/projectiles/*.tres` |
| Accuracy | Players' weapons have no cone (`SpreadRadians` 0) and **no recoil**: the only recoil is the body animation's. The seeded cone exists for units. | `WeaponStats.SpreadRadians` (`Scripts/Sim/WeaponSim.cs:59`), `Scripts/Sim/Spread.cs`, `Scripts/Sim/BodyAnimation.cs` |
| Ammunition | The primary's spare rounds are a pool (`WeaponState.Reserve`); the pistol, every unit weapon and every mounted gun reload forever (`Reserve = -1`). | `Scripts/Sim/WeaponSim.cs:123` |
| Armour | One vest: a share of each hit up to its points (35 / 50 / 65 %, 35 / 60 / 100 pts), half against blasts. Every round is the same to it. | `Scripts/Sim/BodyArmour.cs` |
| Hit location | **None.** A player is one capsule (Godot's default, 2 m × 0.5 m radius); a hit anywhere does the round's damage. | `Scripts/Sim/Hitbox.cs`, `fps_controller.Hitbox` (`Scripts/Fps/fps_controller.cs:177`) |
| Weight | `SpeedScale = clamp(1 + 0.02 × (9.3 − kg), 0.70, 1.12)`; 9.3 kg is the default kit. | `Loadout.SpeedScale`, `WeaponCatalog` |
| Player record | 32 B: reserve 9 bits · vest points 7 · kit byte (vest 2 · magazines 4 · grenades 2); the large weapon in 2 bits of the weapon byte. | `Scripts/Sim/PlayerSnapshot.cs`, `Scripts/Sim/KitFlags.cs` |
| Projectile spawn | 23 B, naming the weapon (`DefinitionId`), which names the projectile. | `Scripts/Sim/ProjectileCodec.cs` |
| Pause menu | Resume / Quit; pauses the scene tree. | `Scripts/Ui/PauseMenu.cs` |
| Versions | Demo format 7; agent schema `gdpyr-agent-obs-4`. | `Scripts/Sim/Demo/DemoFormat.cs:127`, `Scripts/Sim/Agent/AgentProtocol.cs:59` |

## 3. Decisions

| | Decision | Why |
|---|---|---|
| LR-D1 | **One loadout screen, three modes.** *Saved kit* from the main menu; *next spawn* from the pause menu, the new `loadout` action (`L`) and the death screen's line; *take now* at a locker. Tabs: Kit, Primary, Presets. It replaces `LoadoutPanel`. | The request's "before or during a game". One editor means one set of rules and one look, wherever it opens (§7.5). |
| LR-D2 | **Two primary platforms built from parts.** Rifle: stock, optic, receiver, magazine, barrel, bipod. Pump: stock, receiver, tube, barrel. The DMR and the launcher stop being player primaries; "no primary" stays. | The request. The DMR is a rifle build (`.308 · marksman · sniper`, §4.1); the launcher's anti-armour job goes to the HESH receiver. |
| LR-D3 | **A receiver is a catalog weapon** (`WeaponDefinition`): cartridge, fire mode, cadence, damage, penetration, base kick, magazine capacities, projectile. The other parts are modifiers from one parts table (`PrimaryParts`, a resource). Unit weapons are untouched. | The catalog, the spawn record's `DefinitionId` and the audio already key on a weapon id; a cartridge is what those ids mean. Parts only scale. |
| LR-D4 | **The default build is today's rifle:** 5.56 · standard · telescoping · reflex · 30 → 3.60 kg, 600 rpm, 20 damage, 340 m/s, 0.18 s to aim, 2.2 s reload — equal to `rifle.tres` in every number. Recoil and the cone (LR-D16, LR-D17) are the new things. | Every scenario, bot measurement and TTK in LOADOUT.md is against this gun. |
| LR-D5 | **Magazines by receiver:** 5.56 and .300 take 30 / 60 / 200 (the request's numbers); .308 10 / 20 / 50; .50 5 / 10 / 20. | .300 uses the 5.56 magazine at the same capacity, as .300 Blackout does on an AR-15. 200 rounds of .50 BMG (≈ 114 g a cartridge) would weigh ≈ 23 kg. 10 keeps the .308 standard magazine the DMR's. |
| LR-D6 | **Pump:** 12 ga fires nine pellets of 12 damage, penetration 0; 2-bore HESH fires one explosive round, 150 direct and 80 over 3 m, which hurts tanks, pillboxes and towers. Tube short / full: 5 / 8 (12 ga), 1 / 2 (HESH); **a compact barrel takes only the short tube.** Shells load one at a time and a shot interrupts the reload. Cycle 45 ticks (12 ga), 90 (HESH, the launcher's 40 rpm). | The request's caps, a tube that has to fit under its barrel, and the launcher's role kept: `Armour` lets only explosives hurt bullet-proof targets. |
| LR-D7 | **Armour is six pieces over six regions:** helmet (none, standard, heavy) → head; vest (none, light, medium, heavy) → torso; modules neck, arms (pair), groin, legs (thigh pair), each on or off. Each piece is today's points-and-share rule (`BodyArmour.Absorb`) over its own region. | One rule the player already knows, applied where the round lands. Vests keep today's numbers. |
| LR-D8 | **Hit regions from the capsule.** The hit point's height along the capsule picks head (top 14 %), neck (6 %), torso (28 %), groin (7 %), legs (45 %); in the torso band, a hit in the outer 45 % of the radius, measured across the victim's facing, is an arm. Damage multipliers: head 2.5, neck 1.5, every other region 1.0. | Helmets and modules mean nothing without location. Engine-free, from the capsule a round hits and the victim's yaw at that tick, both of which the server has (projectiles hit the present capsule, NETCODE §4.3); no bones. Only the head and neck multiply, so the torso table of LOADOUT §4.3 stands, and 2.5 is the head multiplier that keeps the default kit at today's five rifle hits (4.96 expected, §4.2) — on an assumed hit spread that LR0 measures. |
| LR-D9 | **Penetration against protection class.** A round has a penetration, a piece a class; the piece keeps `clamp(1 − 0.4 × (pen − class), 0, 1)` of its share. 9 mm and buckshot 0, 5.56 1.0, .300 1.5, .308 3.0, .50 5.0. Classes: light vest, standard helmet and every module 1; medium vest 2; heavy vest and heavy helmet 3. Explosives keep today's half share. | "Larger rounds have higher armour penetration." 5.56 at 1.0 leaves every vest's numbers against the rifle exactly as today. |
| LR-D10 | **The default kit:** the default build; standard helmet, no vest, no modules; rig C1–C4 and W1 rifle magazines, W2–W4 grenades, W5–W6 pistol magazines. 11.2 kg, the new speed reference. | Today's five magazines and three grenades, the pistol's spare made explicit (LR-D14), and the "default" helmet the request names. |
| LR-D11 | **The rig: ten slots,** C1–C4 on the chest between the straps and W1–W6 on the cummerbund, three a side. Any slot takes any one item: a primary magazine (or shell carrier), a pistol magazine, a grenade. A drum takes two side-by-side chest slots (C1+C2 or C3+C4). At most four grenades. | The request's six and four. One rule ("any slot, one item") plus one exception that the drum's size explains. |
| LR-D12 | **Primary magazine items are always the build's magazine type.** Changing the build converts them where they sit; a slot the new type cannot use (a drum away from a chest pair) empties, and the footer says how many and why. | A magazine the gun cannot load is not a choice worth offering. |
| LR-D13 | **Placement matters once:** a reload draws from the chest first; a magazine off the cummerbund takes 0.3 s longer. Derived from the reserve and the layout, so no new state. | Without it the rig is decoration; with it, the chest is the fast pocket, which is what it is. |
| LR-D14 | **The pistol's ammunition is finite:** 12 loaded, plus 12 per pistol magazine on the rig. Units, mounted guns and the hammer keep `Reserve = -1`. | "Secondary magazines" are rig items; free reloads would make them meaningless. |
| LR-D15 | **Rounds stay a pool** (LOADOUT L-D2): the HUD shows magazines as `ceil(reserve / capacity)`; partial magazines are not tracked. | One number on the wire and in prediction, as today. |
| LR-D16 | **Recoil is simulated and deterministic.** `WeaponState` gains a kick offset (pitch, yaw): each shot adds the receiver's kick × stock × barrel (× 0.4 on a bipod, crouched and still), sideways by a fixed per-receiver pattern; it recovers after 8 ticks without a shot. The offset is added to the shot's direction on the server and the owning client alike, and drawn on the camera; the player pulls down against it. | "Each round has unique recoil." Kept inside `WeaponSim`'s pure step so prediction stays exact (§6.2). |
| LR-D17 | **Cones:** an aimed cone from the barrel (compact 0.25°, standard 0.10°, marksman 0.03°) and a hip cone of 1.5° × the stock's factor, both through `Spread.Seed` as units' are. | Barrel length should matter to a rifle beyond velocity; the seeded cone already exists. |
| LR-D18 | **Buckshot is a fixed pattern:** a centre pellet, four at half the cone (0°, 90°, 180°, 270°), four at its edge (45°, …). The pattern's centre goes through the cone like any shot; the pellets keep their offsets. One spawn record per shot; every peer expands it. | Learnable reach, and no seed per pellet on the wire. |
| LR-D19 | **Weight:** L-D4's line unchanged, referenced to the new default kit (11.2 kg); the 0.70 floor arrives at 26.2 kg. | Default kit moves as today; the line players already learned. |
| LR-D20 | **Player record v3: 32 → 42 B** (§10.1); projectile spawn 23 → 24 B (the barrel); `DemoFormat.Version` 7 → 8. | The owning client derives speed, reserve and reload time from the record, as L-D13 decided. +2.4 KB/s a client at eight players. |
| LR-D21 | **One kit request, one validator** (L-D9 kept): the request carries the whole kit (build, armour, rig); the validator adds "the build is valid" and "the rig fits". | A person, a bot and an agent stay on one rule. |
| LR-D22 | **Take-now refills only what changed** (L-D10 extended): a build with the same receiver and magazine type keeps its rounds; a different one comes full; an armour piece changed comes full, one kept keeps its points. | Opening the screen under fire still cannot refill what resupply's lockout refuses. |
| LR-D23 | **Leaving a locker's reach with the screen open switches it to next-spawn mode** instead of closing it. | Supersedes L-D12's close-on-leave: a half-built kit should not be lost to a step backwards. |
| LR-D24 | **Saved kit and presets** live in `user://loadouts.cfg`: the current kit and four named presets. Joining a side sends the current kit as the next-spawn kit. | The request's "before starting a game". Nothing new on the wire. |
| LR-D25 | **Bots and agents:** HTN role kits become builds (§8); bot aim compensates recoil with skill-scaled error; legacy bots carry the default kit. Agent JSON is additive; the flat vector changes, so `gdpyr-agent-obs-5`. | As L-D14 and L-D15 did. |

## 4. The rules, engine-free

Each rule lives under `Scripts/Sim` and is tested by `dotnet test` with no engine.

### 4.1 Primary builds — `Scripts/Sim/PrimaryBuild.cs` (new), `Tests/PrimaryBuildTests.cs`

```
enum Platform { None, Rifle, Pump }
struct PrimaryBuild { Platform; byte Receiver; Barrel; Stock; Optic; Magazine; bool Bipod; Tube }
static PrimaryBuild.Sanitize(build, parts) / IsValid(build, parts)
static PrimaryBuild.Stats(build, parts) -> (WeaponStats, CarryStats, RecoilStats, float muzzleVelocity, float aimSeconds)
```

Receivers (rifle):

| Receiver | Mode | Rate | Damage | Pen. | Bullet | MV (std) | Kick/shot | Magazines | Receiver kg |
|---|---|---|---|---|---|---|---|---|---|
| 5.56 mm / .223 | auto | 600 rpm (6 ticks) | 20 | 1.0 | 4.0 g | 340 m/s | 0.30° | 30 / 60 / 200 | 1.7 |
| .300 | auto | 514 rpm (7 ticks) | 26 | 1.5 | 8.1 g | 260 m/s | 0.42° | 30 / 60 / 200 | 1.7 |
| .308 | semi | 180 rpm (20 ticks) | 60 | 3.0 | 9.5 g | 400 m/s | 1.60° | 10 / 20 / 50 | 2.1 |
| .50 | semi | 60 rpm (60 ticks) | 110 | 5.0 | 42.0 g | 450 m/s | 4.50° | 5 / 10 / 20 | 5.2 |

Parts (each a modifier; aim time is additive to 0.18 s):

| Part | Option | kg | Effect |
|---|---|---|---|
| Barrel | compact / standard / marksman | × 0.67 / 1.00 / 1.45 of the receiver's barrel (0.9 kg 5.56/.300, 1.2 .308, 2.4 .50) | MV × 0.88 / 1.00 / 1.10 · kick × 1.10 / 1.00 / 0.92 · aim −0.02 / 0 / +0.03 s · aimed cone 0.25° / 0.10° / 0.03° |
| Stock | none / telescoping / standard | 0 / 0.3 / 0.6 | kick × 1.60 / 1.00 / 0.85 · aim −0.03 / 0 / +0.02 s · hip cone × 1.3 / 1.0 / 1.1 |
| Optic | iron / reflex / medium / sniper | 0 / 0.2 / 0.5 / 0.6 | 1.10× / 1.25× / 2.5× / 4× · aim 0 / 0 / +0.06 / +0.14 s · sniper uses today's scope overlay |
| Magazine | standard / extended / drum | per receiver, loaded (0.5 / 1.0 / 3.3 for 5.56) | reload × 1.00 / 1.15 / 1.60 |
| Bipod | off / on | 0 / 0.4 | kick × 0.4 crouched and still · aim +0.02 s |

Builds, as the model computes them:

| Build | Parts | kg | Magazine | MV m/s | Kick | Aim s | Reload s |
|---|---|---|---|---|---|---|---|
| Default (today's rifle) | 5.56 · standard · telescoping stock · reflex · 30 | 3.60 | 30 | 340 | 0.30° | 0.18 | 2.20 |
| Carbine, CQB | .300 · compact · no stock · iron · 30 | 2.90 | 30 | 229 | 0.74° | 0.13 | 2.20 |
| Automatic rifle, drum | 5.56 · standard · standard stock · reflex · 200 · bipod | 7.10 | 200 | 340 | 0.26° | 0.22 | 3.52 |
| Marksman (replaces the DMR) | .308 · marksman · standard stock · sniper · 10 | 5.64 | 10 | 440 | 1.25° | 0.39 | 2.40 |
| Battle rifle | .308 · standard · telescoping stock · medium · 20 | 5.20 | 20 | 400 | 1.60° | 0.26 | 2.76 |
| Anti-materiel | .50 · marksman · standard stock · sniper · 5 · bipod | 11.08 | 5 | 495 | 3.52° | 0.51 | 3.20 |

The marksman build is not today's DMR: 180 rpm against 120, 440 m/s against 400, 0.39 s to aim
against 0.35, 5.64 kg against 4.4, and recoil. Bots' marksman role is re-measured (LR10).

Pump builds:

| Build | Parts | kg | Tube | Rate | MV m/s | Kick |
|---|---|---|---|---|---|---|
| Breacher | 12 ga · compact · pistol grip · short | 2.72 | 5 | 80 rpm | 180 | 5.9° |
| Default pump | 12 ga · standard · full stock · full | 3.61 | 8 | 80 rpm | 200 | 3.0° |
| Long gun | 12 ga · long · full stock · full | 3.97 | 8 | 80 rpm | 216 | 2.8° |
| HESH | 2-bore HESH · standard · full stock · full | 6.65 | 2 | 40 rpm | 150 | 7.0° |
| HESH, short | 2-bore HESH · compact · full stock · short | 5.67 | 1 | 40 rpm | 135 | 7.7° |

A pistol grip alone cannot raise sights: aiming with it narrows the cone without magnification.

Tests: the default build equals `rifle.tres` field for field; every invalid combination
(compact + full tube; a rifle part on a pump; a drum on a receiver without one) is refused by
`IsValid` and trimmed by `Sanitize`; weights are the table to 0.005; stats are monotonic in each
part's direction; hostile bytes.

### 4.2 Armour by region — `Scripts/Sim/HitRegion.cs` (new), `Scripts/Sim/BodyArmour.cs`, tests

```
enum HitRegion { Head, Neck, Torso, Arms, Groin, Legs }
HitRegion HitRegions.Of(in HitCapsule capsule, Vector3 point, float victimYaw)
struct ArmourSet { BodyArmourState Helmet, Vest, Neck, Arms, Groin, Legs }   // tier + points each
float BodyArmour.Absorb(ref ArmourSet set, HitRegion region, float damage, float penetration, bool explosive)
```

`Absorb` multiplies by the region (LR-D8), picks the piece covering it, scales its share by
LR-D9's factor (or the blast half), and runs today's rounding and points rule.

| Piece | Covers | Class | Share | Points | kg |
|---|---|---|---|---|---|
| Standard helmet | head | 1 | 50 % | 30 | 1.4 |
| Heavy helmet | head | 3 | 70 % | 60 | 3.0 |
| Light vest | torso | 1 | 35 % | 35 | 3.0 |
| Medium vest | torso | 2 | 50 % | 60 | 6.0 |
| Heavy vest | torso | 3 | 65 % | 100 | 10.0 |
| Neck collar | neck | 1 | 40 % | 20 | 0.6 |
| Arm guards (pair) | arms | 1 | 40 % | 30 | 1.6 |
| Groin plate | groin | 1 | 40 % | 20 | 0.8 |
| Thigh guards (pair) | legs | 1 | 40 % | 40 | 2.4 |

Share kept against each class:

| Round (pen.) | Class 1 | Class 2 | Class 3 |
|---|---|---|---|
| 9 mm, 12 ga pellet (0) | 1.00 | 1.00 | 1.00 |
| 5.56 (1.0) | 1.00 | 1.00 | 1.00 |
| .300 (1.5) | 0.80 | 1.00 | 1.00 |
| .308 (3.0) | 0.20 | 0.60 | 1.00 |
| .50 (5.0) | 0.00 | 0.00 | 0.20 |

Torso hits to kill a still player in a full vest (LOADOUT §4.3's table; the 5.56 row is unchanged):

| Round | None | Light | Medium | Heavy |
|---|---|---|---|---|
| Pistol 9 mm (14) | 8 | 10 | 12 | 15 |
| 5.56 (20) | 5 | 7 | 8 | 10 |
| .300 (26) | 4 | 6 | 7 | 8 |
| .308 (60) | 2 | 2 | 3 | 4 |
| .50 (110) | 1 | 1 | 1 | 2 |

Expected hits to kill over an **assumed** spread of hits — head 8 %, neck 3 %, torso 42 %, arms
12 %, groin 5 %, legs 30 % — by Monte Carlo (20 000 lives, seed 7):

| Armour | kg | 5.56 | .300 | .308 | .50 |
|---|---|---|---|---|---|
| none | 0.0 | 4.68 | 3.76 | 1.92 | 1.00 |
| **standard helmet (default kit)** | 1.4 | **4.96** | 3.96 | 1.92 | 1.00 |
| standard helmet · light vest | 4.4 | 6.15 | 4.59 | 1.92 | 1.00 |
| standard helmet · medium vest · neck + groin | 8.8 | 6.71 | 5.20 | 2.14 | 1.00 |
| heavy helmet · heavy vest · all four modules | 18.4 | 9.95 | 7.27 | 2.90 | 1.42 |

Today every kit without a vest dies to exactly 5 rifle hits. LR0 measures the real spread from
bot rounds, and the head multiplier is re-solved so the default kit's expectation stays 5.0 ± 0.1.

Tests: the region bands at standing, crouched and sliding capsules; arms by facing at 0°, 90°,
180°; the tables above; a piece at zero points absorbs nothing; penetration never raises a share;
blasts ignore penetration; determinism.

### 4.3 The rig — `Scripts/Sim/Rig.cs` (new), `Tests/RigTests.cs`

```
enum RigItem : byte { Empty, Primary, Pistol, Grenade }      // two bits a slot on the wire
struct Rig { RigItem C1..C4, W1..W6 }                        // a drum is Primary in both slots of a chest pair
Rig.Fits(rig, build) · Rig.Convert(rig, oldBuild, newBuild, out int emptied)
Rig.Counts(rig, build) -> (primaryMags, pistolMags, grenades)
Rig.ReloadSeconds(rig, build, reserve)                       // + 0.3 s once the chest's magazines are spent
```

| Item | Fits | One weighs | Limit |
|---|---|---|---|
| Primary magazine | any slot | 0.5–1.4 kg (the build's magazine, loaded) | 10 |
| Drum | a chest pair | 2.4–3.9 kg | 2 |
| Shell carrier | any slot | 0.30 kg (six 12 ga) / 1.00 kg (two HESH) | 10 |
| Pistol magazine | any slot | 0.25 kg (12 rounds) | 10 |
| Grenade | any slot | 0.4 kg | 4 |

Consumption order is fixed — chest left to right, then cummerbund left to right — so the server
and the owning client agree on which slot is spent without sending it.

### 4.4 Weight and speed — `Scripts/Sim/Loadout.cs`

`WeightKg` sums the base kit (2.0 kg), the build, its rig items, grenades, pistol magazines and the
armour pieces; `SpeedScale` is unchanged with `referenceKg` = the default kit's 11.2 kg.

| Kit | kg | Scale | Walk / sprint m/s | Slides | Spare rounds |
|---|---|---|---|---|---|
| Stripped: pistol only | 2.0 | 1.12 | 5.6 / 9.0 | yes | 0 |
| **Default** | **11.2** | **1.00** | **5.0 / 8.0** | yes | 150 |
| Rifleman (bot role) | 13.3 | 0.96 | 4.8 / 7.7 | yes | 120 |
| Marksman (bot role) | 13.5 | 0.95 | 4.8 / 7.6 | yes | 50 |
| Breacher | 17.8 | 0.87 | 4.3 / 6.9 | yes | 24 |
| Anti-armour (bot role, HESH) | 20.3 | 0.82 | 4.1 / 6.5 | yes | 6 |
| Anti-materiel | 23.6 | 0.75 | 3.8 / 6.0 | yes | 30 |
| Automatic rifle, two drums | 25.0 | 0.72 | 3.6 / 5.8 | no | 400 |
| Juggernaut: .308, heavy everything, six magazines | 33.8 | 0.70 | 3.5 / 5.6 | no | 120 |

### 4.5 Recoil and the cone — `Scripts/Sim/Recoil.cs` (new), `WeaponSim`, `Spread`

`WeaponState` gains `KickPitch`, `KickYaw` (radians) and `LastShotTick`. `WeaponSim.Step` adds
the kick when it fires and recovers it at the receiver's rate once 8 ticks pass without a shot. The
yaw of shot *n* is `kick × 0.35 × pattern[n mod 8]`, a fixed per-receiver sequence. A shot leaves
at the input aim + the kick accumulated before it, then the cone (`Spread.Seed(owner, definition,
ShotIndex)`), and then adds its own kick: the tenth round of a burst carries nine.

| Build | Kick/shot | Climb at full rate, 10 rounds, no pull-down | At 30 m | Settles in | Bipod, crouched |
|---|---|---|---|---|---|
| Default | 0.30° | 3.0° | 1.57 m | 0.18 s | — |
| Carbine, CQB | 0.74° | 7.4° | 3.89 m | 0.26 s | — |
| Automatic rifle, drum | 0.26° | 2.5° | 1.34 m | 0.18 s | 0.10° |
| Marksman | 1.25° | 1.3° | 0.66 m | 0.29 s | — |
| Battle rifle | 1.60° | 1.6° | 0.84 m | 0.33 s | — |
| Anti-materiel | 3.52° | 3.5° | 1.84 m | 0.52 s | 1.41° |

Semi-automatic builds settle before their next shot can fire, so their climb is one kick.

### 4.6 Ballistics — `Weapons/projectiles/*.tres` and the existing integrator

New projectile definitions: `rifle_300`, `rifle_308` (`dmr_762`'s ballistics; `dmr_762` stays the
unit marksman's), `rifle_50`, `buckshot_12`, `hesh_2bore`. `ProjectileDefinition` gains `Penetration`,
default 1.0, so every existing round — the units' LMG on `rifle_556` and marksman on `dmr_762`
included — meets every armour piece as today. The barrel scales muzzle velocity; `Ballistics.Step`
does the rest.

| Receiver | Barrel | MV | Drop at 100 m | 200 m | 300 m |
|---|---|---|---|---|---|
| 5.56 | compact / standard / marksman | 299 / 340 / 374 | 0.59 / 0.46 / 0.38 m | 2.55 / 1.97 / 1.63 m | 6.21 / 4.81 / 3.98 m |
| .300 | compact / standard / marksman | 229 / 260 / 286 | 1.02 / 0.79 / 0.65 m | 4.43 / 3.43 / 2.84 m | 10.90 / 8.44 / 6.98 m |
| .308 | compact / standard / marksman | 352 / 400 / 440 | 0.42 / 0.32 / 0.27 m | 1.77 / 1.37 / 1.13 m | 4.22 / 3.27 / 2.70 m |
| .50 | compact / standard / marksman | 396 / 450 / 495 | 0.32 / 0.25 / 0.21 m | 1.33 / 1.03 / 0.85 m | 3.10 / 2.40 / 1.99 m |

Drop below the bore line, fired level, at 60 Hz with 8 sub-steps. HESH at 150 m/s drops 0.57 m at
50 m; today's 40 mm at 90 m/s drops 1.62 m.

Buckshot on a standing player (1 × 2 m hitbox, aimed at 1.3 m), the fixed pattern of LR-D18:

| Barrel | Cone | All 9 hit (108) to | 5+ hit (60) to | 10 m | 20 m | 30 m | 40 m |
|---|---|---|---|---|---|---|---|
| Compact | 3.0° | 13.4 m | 19.0 m | 9 | 3 | 2 | 2 |
| Standard | 2.2° | 18.4 m | 26.0 m | 9 | 5 | 3 | 2 |
| Long | 1.6° | 25.3 m | 35.8 m | 9 | 9 | 5 | 3 |

### 4.7 The pump — `WeaponSim`

`FireMode.Pump`: a shot starts the cycle (45 or 90 ticks); a reload moves **one shell** from the
reserve every `ReloadTicks` (0.45 s, 1.25 s) until the tube is full or the reserve empty, and the
trigger ends it after the current shell. Tests: shell-by-shell counts; interruption; an empty reserve.

## 5. The server

### 5.1 Damage — `Scripts/Match/CombatManager.cs`

The three call sites (`Damage` from the swing, a round's contact, a blast) gain the region and the
round's penetration: a round's contact computes `HitRegions.Of` from the capsule it hit and
the victim's yaw that tick; a swing is the torso (`HitboxHistory` keeps capsules, not yaw); a blast is
the torso at the blast rule.
The `damage` event gains `region`, `absorbed` stays. A HESH contact on a unit or structure goes through
`Armour.DamageTaken` with `explosive = true`, as the 40 mm does.

### 5.2 One validator — `CombatManager.TryApplyLockerKit`

Today's checks (alive, ground force, not mounted, not carrying, within reach + 0.5 m, at most one kit
per 0.25 s) plus `PrimaryBuild.IsValid` and `Rig.Fits`. Refusals add `bad_build` and `rig_full`
to `KitRefusal`. On success LR-D22's refit, `PendingLoadout = kit`, the `kit` event.

### 5.3 Resupply — `Scripts/Sim/LockerSupply.cs`

The same pacing per rig item: one primary magazine or shell carrier every 0.5 s (a drum 1.0 s), one
pistol magazine every 0.5 s, one grenade every 1 s; armour 30 points a second, vest first, then helmet,
then neck, groin, arms, legs; nothing inside the 3 s damage lockout. The prompt names what is filling.

## 6. Ground-force shooting

### 6.1 What changes for a shot

1. The weapon id is the receiver's (LR-D3); the build's other parts are read from the record.
2. Muzzle velocity = the projectile's × the barrel's factor. The spawn record gains one byte
   (barrel 2 bits, pellet-pattern flag 1, reserved 5) so every peer integrates the same flight.
3. Direction = aim + kick (LR-D16) + cone (LR-D17).
4. 12 ga: one spawn, nine pellets expanded on every peer; nine `ProjectileHit`s at most.
5. On contact: region, multiplier, the covering piece, penetration (LR-D8, LR-D9).

### 6.2 Prediction

Kick is a function of `WeaponState` and the input frames, both of which the owning client
predicts, so a predicted shot leaves where the server's does. It is not on the record: after a
correction the client's kick may differ until the next pause in fire, by at most the climb since the
last one (3.0° over ten rounds for the default build) — accepted, and measured in LR4 (§12).

### 6.3 Optics and aiming

The optic sets `AimMagnification` and `AimSeconds`; sniper uses today's scope overlay
(`Scripts/Ui/ScopeOverlay.cs`); medium draws a sight picture (a reticle ring, the view not blacked
out); iron and reflex raise the viewmodel's sights as the rifle does today. `AimZoom` reads them
from the build.

## 7. The loadout screen

Built in code on `Ui/theme.tres`, as `CombatHud` is: `Scripts/Ui/LoadoutScreen.cs` and three
controls — `ArmourDoll`, `RigView`, `PrimaryBench` — drawing a model, `Scripts/Sim/LoadoutEditor.cs`,
that replaces `LoadoutDraft` and is tested without a window. Mouse first; every action has a key.
Minimum layout 1280 × 720, where the three columns of §7.1 stack into two.

### 7.1 Kit tab

![Kit tab: armour on a paper doll, the chest rig, weapon cards and the load/speed footer](loadout-v2/01-kit.png)

- **Armour (left).** A front-view paper doll; each piece is a chip with a leader line to its region:
  helmet and vest as segmented choices, modules as toggles. Pieces are drawn in their protection
  class colour (khaki, olive, charcoal — today's vest bands); uncovered regions stay the uniform's
  colour. The footer line says what share of hits the kit covers.
- **Chest rig (centre).** The ten slots at the size they are dropped into; the item tray below,
  each card with its weight and count; quick fills (chest full of magazines, default rig, empty).
- **Weapons (right).** The primary card draws the current build from its parts and opens the bench;
  the secondary card shows the pistol with its spare magazines; *hits to kill* is the kit's expected
  value against four rounds, from `BodyArmour`, so the screen cannot disagree with a fight.
- **Footer.** Load as a stacked bar (weapons, ammunition, armour) with the default kit and the
  speed floor marked; speed with walk and sprint and whether a slide is possible; ammunition; the
  mode's action.

### 7.2 Rig interaction

![Chest rig: dragging a magazine, a drum, and swapping into a full slot](loadout-v2/02-rig.png)

Dragging lights every slot that takes the item and refuses the rest in red with the reason; the
footer previews the load and speed it would leave. A drum targets a free chest pair as one. A drop on
a full slot swaps, and the item it displaces returns to the tray. Right-click or `Del` empties a slot.
Without a mouse: arrows move the focus over C1–C4 then W1–W6; `1` / `2` / `3` put a primary
magazine, a pistol magazine or a grenade in it.

### 7.3 Primary tab: the rifle bench

![Rifle bench: the build drawn from its parts, part chips, receiver picker and stats](loadout-v2/03-rifle-bench.png)

The rifle is drawn from its parts at the size of the stage, each part a chip with a leader line —
stock, optic, barrel, receiver, magazine, bipod. Clicking a part (or `Q` / `E`) opens its picker
along the bottom: one card per option with the numbers that option changes. The stats column shows
each figure against the kit as opened (green better, red worse, the tick the old value), the drop
curve against the 5.56 default from the integrator, and torso hits to kill against each vest. The
platform switch (Rifle | Pump) sits in the header.

### 7.4 Primary tab: the pump bench

![Pump bench: tube capacity, barrel picker with hover preview, pellet pattern](loadout-v2/04-pump-bench.png)

The same bench for the pump: stock and receiver as segmented chips, the tube with its shells drawn
out, the barrel picker previewing the hovered option in the stats column (`→ 216`). The pattern panel
plots the fixed pattern on a standing hitbox at 10, 20 and 30 m for the fitted barrel. The compact
barrel's card says *short tube only*; picking it sets the tube and says so. The HESH card states the
launcher's job.

### 7.5 Entry points and modes

![Entry points: main menu, pause menu, death screen and locker into one screen with three modes](loadout-v2/05-entry-points.png)

| Entry | Mode | Primary action | Sends |
|---|---|---|---|
| Main menu → Loadout | saved kit | Save | nothing; `user://loadouts.cfg` |
| Pause menu → Loadout, `L`, death screen `E` | next spawn | Save for next spawn | `ClientSelectLoadout` (widened) |
| Weapon locker `E`, or any entry within reach | take now | Take kit | `ClientLockerLoadout` (widened) |

While open: `InputFocus.Menu` (neutral input frames, the mouse released), the game is not paused;
`Esc` closes the screen, not the game. It closes on death only in take-now mode, and on side change,
round end and the role menu; leaving reach switches mode (LR-D23).

### 7.6 The HUD

![HUD: armour doll by region, rig strip, ammunition](loadout-v2/06-hud.png)

- **Armour doll** replaces `vest 60`: each region in its piece's class colour when full, amber under
  two thirds, red under one third, outlined when spent; points per piece beside it.
- **Rig strip:** the ten slots, spent ones hollow, in consumption order.
- **Ammunition:** magazine / spare rounds; fire mode and optic from the build; pistol and grenades.
- **Prompts:** `reload · from the cummerbund +0.3 s`; the resupply line names items.

## 8. Computer players

- **Role kits as builds** (HTN, `--bot-kits role`): rifleman — default build, 4 magazines, 2
  grenades, 2 pistol magazines, standard helmet, light vest (13.3 kg); marksman — `.308 · marksman ·
  standard stock · sniper · 10`, 5 magazines, 1 grenade, standard helmet, neck (13.5 kg); anti-armour —
  HESH standard build, 3 carriers, 2 grenades, standard helmet, medium vest (20.3 kg). The locker
  runner asks for the anti-armour kit. Legacy bots: the default kit.
- **Recoil:** `BotBrain` aims at the target minus its own weapon's kick plus an error of
  `kick × (1 − skill)` a shot, so bots climb as people do, less when skilled. `BotBrainTests`.
- **Bursts:** with recoil, an automatic build fires bursts of `ceil(1.5° / kick)` rounds at range
  over 30 m (5 for the default build).
- **Targets:** `GroundSensor` treats a HESH bot as today's launcher bot for tanks and pillboxes.
- The AI debugger's inspect panel shows the build, the armour set and the rig.

## 9. Agent API, harness and scenarios

- **Observation (JSON, additive):** `self.build` (platform and part names), `self.armour` per piece
  (`tier`, `points`, `max`), `self.rig` (ten item names), `weapon.kick`, `weapon.reserve`.
- **Flat ground vector:** today's five kit floats are replaced by eleven — reserve fraction, pistol
  reserve fraction, grenades / 4, six armour fractions, load scale, kick / 5° — so
  `gdpyr-agent-obs-5`.
- **`loadout` op:** `{"op":"loadout","seat":3,"kit":{"build":{"platform":"rifle","receiver":"308",
  "barrel":"marksman","stock":"standard","optic":"sniper","magazine":"standard"},"armour":{"helmet":
  "standard","vest":"medium","modules":["neck"]},"rig":["primary","primary","primary","primary",
  "pistol","pistol","grenade",null,null,null]},"when":"locker"|"spawn"}`. The old `primary`,
  `magazines`, `grenades`, `armour` form is accepted and mapped (`dmr` → the marksman build,
  `launcher` → HESH).
- **Events:** `damage.region`, `damage.absorbed`, `damage.penetration`.

| Scenario | Phase | Claims |
|---|---|---|
| `armour_regions.json` | LR4 | A still seat shot by a scripted rifleman at chest, head and leg height: `damage.region` names each; head damage is 2.5× before armour. |
| `penetration_vs_vest.json` | LR4 | A .308 and a 5.56 lane against full medium vests: the first torso hit's `absorbed` is 18 of 60 and 10 of 20. |
| `recoil_climb.json` | LR4 | A seat holding fire with the default build at a wall 30 m away: the tenth impact is 1.3–1.5 m above the first (nine kicks, 2.7°). |
| `pump_pattern.json` | LR5 | 12 ga standard at 10, 20, 30 m: 9, 5, 3 `damage` records a shot. |
| `hesh_vs_tank.json` | LR5 | A HESH seat kills the lane's tank; a 12 ga seat never damages it. Replaces `locker_launcher_vs_tank.json`'s claim. |
| `rig_reload.json` | LR6 | A seat with 1 chest and 1 cummerbund magazine: the second reload takes 0.3 s longer. |
| `weight_speed_v2.json` | LR6 | Stripped, default, juggernaut sprint for 3 s: distances in ratio 1.12 : 1.00 : 0.70 within 3 %. |
| `locker_kit_v2.json` | LR6 | A take-now request with a full rig and a build change is applied; one with five grenades is refused `rig_full`. |

## 10. On the wire

### 10.1 The player record, v3 (42 B)

| Offset | v2 (32 B) | v3 (42 B) |
|---|---|---|
| 0–27 | peer, position, velocity, yaw, pitch, input tick, state, buffer, health, ammo | unchanged |
| 28 | weapon: slot 2 · reloading 1 · team 1 · large 2 · grenades 2 | weapon: slot 2 · reloading 1 · team 1 · **platform 2** · reserved 2 |
| 29–30 | reserve 9 · vest points 7 | **build** 16: rifle — receiver 2 · barrel 2 · stock 2 · optic 2 · magazine 2 · bipod 1; pump — receiver 1 · barrel 2 · stock 1 · tube 1 |
| 31 | kit: vest 2 · magazines 4 · grenades 2 | — |
| 31–33 | — | primary reserve 10 (≤ 1023; two drums are 400) · pistol reserve 7 (≤ 120) · grenades 3 · reserved 4 |
| 34 | — | armour tiers: helmet 2 · vest 2 · modules 4 |
| 35–38 | — | points: vest 7 · helmet 6 · neck, arms, groin, legs in eighths of full, 3 bits each · reserved 7 |
| 39–41 | — | rig: ten slots × 2 bits · reserved 4 |

Cost: 10 B × 8 players × 30 Hz ≈ 2.4 KB/s a client, against NETCODE §7's ≈ 20 KB/s. Module points
travel in eighths because only the server applies damage; a client draws them.

### 10.2 Messages

| Message | Change | ~Size |
|---|---|---|
| `ClientSelectLoadout`, `ClientLockerLoadout` | carry the whole kit: build 2 B, armour 1 B, rig 3 B | ~10 B |
| `ServerKitResult` | refusals `bad_build` (8), `rig_full` (9) appended | ~4 B |
| `ProjectileSpawn` | + build byte (barrel, pattern flag) | 23 → 24 B |

### 10.3 Demos

`DemoFormat.Version` 7 → 8; version 7 is refused with its reason, as before. Journal playback
sets `MoveSpeedScale` from the v3 record's kit fields.

## 11. Phases

Estimates in solo-dev days, as the other plans.

| Phase | Days | Builds | Done when |
|---|---|---|---|
| **LR0 — Measure** | ½ | A probe over bot-only rounds records each player hit's point relative to the victim's capsule and yaw; rounds fired per life by role. | The real region spread; the head multiplier re-solved so the default kit's expected rifle hits to kill is 5.0 ± 0.1; §4.2 updated. |
| **LR1 — Rules** | 2½ | `PrimaryBuild`, `PrimaryParts`, `Rig`, `HitRegions`, `ArmourSet`, penetration, `Recoil`, the pump's fire mode, `Loadout.WeightKg` v2, `LoadoutEditor`. | `dotnet test` green; every table in §4 pinned by a test that reads the same numbers as `kit_model.py`. |
| **LR2 — Catalog** | 1 | Receivers as `WeaponDefinition`s; `Penetration` on projectiles; `rifle_300`, `rifle_308`, `rifle_50`, `buckshot_12`, `hesh_2bore`; `Weapons/primary/parts.tres`; DMR and launcher out of the panel's primaries; `WeaponCatalog.CarryFor` from builds. | A headless boot loads every receiver; the default build's stats equal `rifle.tres`. |
| **LR3 — Wire** | 1½ | Record v3, `KitFlags` v3, the widened requests, the spawn byte, demo v8, `ApplyAuthoritative`. | Codec round-trips; a listen host and a client agree on reserve, speed and rig over a minute of play. |
| **LR4 — Shooting** | 2½ | Regions and penetration in `CombatManager.Damage`; kick and cones in `WeaponSim`; the camera's kick; optics; `armour_regions`, `penetration_vs_vest`, `recoil_climb`. | The three scenarios pass; `htn_*` scenarios still pass, or their changed times are recorded with a reason. |
| **LR5 — Pump** | 1½ | `FireMode.Pump`, shell reload, pellets, HESH; `pump_pattern`, `hesh_vs_tank`. | Both pass; the launcher's scenarios migrated. |
| **LR6 — Screen** | 3 | `LoadoutScreen` (kit tab, rig drag and drop, both benches, presets), the pause menu row, `loadout` action, main menu entry, `user://loadouts.cfg`, the death screen line; `rig_reload`, `weight_speed_v2`, `locker_kit_v2`. | A person builds each image's kit in §7 by mouse and by keys; the scenarios pass. |
| **LR7 — HUD** | 1 | Armour doll, rig strip, ammunition corner, prompts; debug HUD kit row. | §7.6 on a listen host. |
| **LR8 — Presentation** | 3 | `tools/blender/rifle.py` (each part a mesh on sockets), `tools/blender/pump.py`, viewmodels from parts; armour pieces and pouches on `HumanoidRig` (the vest anchor exists); remote players drawn from the record. Until then builds draw as today's box mesh scaled by length. | Engine checks for both models, as `TankModelChecks`. |
| **LR9 — Bots and agents** | 2 | Role builds, recoil compensation, bursts; obs-5; the `loadout` op v2 with the old form mapped. | `htn_*` pass under role kits; the agent suite passes against obs-5; legacy baseline re-measured. |
| **LR10 — Measure, document** | 1 | Rounds per life per build; TTK per region spread; time-to-kill of the marksman build against today's DMR; this document's status and tables. | Numbers in §4 replaced by measured ones where they differ. |

Total ≈ 19½ days.

## 12. Risks

| Risk | Mitigation |
|---|---|
| Regions change every TTK a player suffers, including from units. | LR0 measures; the head multiplier holds the default kit at five rifle hits; units' rounds keep penetration 1.0 (§4.6), so vests treat them as today. |
| Recoil lowers everyone's hit rate; bot scenarios slow down. | The default build's kick is small (3° over ten rounds); bots compensate; changed scenario times are recorded, not hidden. |
| Kick not on the record: a correction can shift a few shots. | Measured in LR4 (`recoil_climb` on a lossy link); if shots disagree in more than 1 % of rounds, add 2 B of kick to the record. |
| The .50 one-shots any unarmoured hit and passes all but a heavy plate. | It costs 11 kg, 60 rpm, 3.5° a shot and 5-round magazines; LR10 measures, and damage 110 → 95 is the knob. |
| Heavy kits all sit on the 0.70 floor from 26.2 kg. | Accepted for this plan; a lower floor or stamina is §13. |
| Art: six receivers × three barrels × four optics as models. | Parts are separate meshes on sockets (LR8); the greybox until then is enough to play. |
| The screen is much larger than the panel it replaces. | The engine-free `LoadoutEditor` holds every rule; the widgets only draw it, so tests cover behaviour without a window. |

## 13. Not in this plan

Suppressors, underbarrel launchers, lights and lasers; partial magazines; stamina; customising the
pistol; armour that breaks into pieces visibly; a strategist-side view of a player's build beyond
the record; armour or builds for units.
