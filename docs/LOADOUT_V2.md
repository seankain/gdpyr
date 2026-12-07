# Ground-force loadout v2: the loadout screen, primary builds, armour by region, the chest rig — design plan

Status: **built and measured: signed off (#111), LR0 measured (§11.1), LR1 built (§11.2), LR2 and LR3
built (§11.3, §11.4), LR4 and LR5 built (§11.5, §11.6), LR6 and LR7 built (§11.7, §11.8), LR8 built
(§11.9), LR9 built (§11.10), LR10 measured (§11.11), with two of D73's thresholds missed and both
misses accepted as they stand (2026-11-30): the marksman build's time to kill, 16.6 % under the DMR's,
and the anti-armour role's dry share, 19.6 %. After LR10 (§11.12): the bench draws the build from its
models (#129, D57 (b)), each optic is measured in play (#123), and `htn_locker_runner_kit` passes
(#135).** Every table in §4 is marked measured or a design target. Planned from the code at
`68c4a54`, on top of [`LOADOUT.md`](LOADOUT.md) (L0–L8, built). Decisions LR-D1 to LR-D26 (§3) are
signed off: the ten flagged in #111 were accepted or replaced as §3.1 records. Every number in §4 comes
from [`loadout-v2/kit_model.py`](loadout-v2/kit_model.py), which mirrors the engine-free rules it
extends (`Loadout.SpeedScale`, `BodyArmour.Absorb`, `Ballistics.Step`) and prints each table:
`python3 docs/loadout-v2/kit_model.py`. The images in §7 are rendered from
[`loadout-v2/mockups/`](loadout-v2/mockups) (`node docs/loadout-v2/mockups/render.mjs`).

**Superseded in part by [`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) (2026-12-06):** a kit no longer
chooses its helmet, vest and modules one by one (§1 items 2–4, §4.2's choice, §7.1's armour panel,
§9's armour object); it chooses one of three layers — light, medium or heavy — each a fixed set of
the pieces §4.2 defines, which hits are still resolved against. The default kit wears the light
layer (14.2 kg, the weight line's new reference); a sprint spends a stamina meter; the player record
is v4 (45 B) and demos are format 9. The tables below that name other armour kits are the record of
what was measured before.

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
| LR-D2 | **Two primary platforms built from parts.** Rifle: stock, optic, receiver, magazine, barrel (the bipod is deferred, §3.1). Pump: stock, receiver, tube, barrel. The DMR and the launcher stop being player primaries; "no primary" stays. | The request. The DMR is a rifle build (`.308 · marksman · sniper`, §4.1); the launcher's anti-armour job goes to the HESH receiver. |
| LR-D3 | **A receiver is a catalog weapon** (`WeaponDefinition`): cartridge, fire modes (LR-D26), cadence, damage, penetration, base kick, magazine capacities, projectile. The other parts are modifiers from one parts table (`PrimaryParts`, a resource). Unit weapons are untouched. | The catalog, the spawn record's `DefinitionId` and the audio already key on a weapon id; a cartridge is what those ids mean. Parts only scale. |
| LR-D4 | **The default build is today's rifle:** 5.56 · standard · telescoping · reflex · 30 → 3.60 kg, 600 rpm, 20 damage, 340 m/s, 0.18 s to aim, 2.2 s reload — equal to `rifle.tres` in every number. Recoil and the cone (LR-D16, LR-D17) are the new things. | Every scenario, bot measurement and TTK in LOADOUT.md is against this gun. |
| LR-D5 | **Magazines by receiver:** 5.56 and .300 take 30 / 60 / 200 (the request's numbers); .308 10 / 20 / 50; .50 5 / 10 / 20. | .300 uses the 5.56 magazine at the same capacity, as .300 Blackout does on an AR-15. 200 rounds of .50 BMG (≈ 114 g a cartridge) would weigh ≈ 23 kg. 10 keeps the .308 standard magazine the DMR's. |
| LR-D6 | **Pump:** 12 ga fires nine pellets of 12 damage, penetration 0; 2-bore HESH fires one explosive round, 150 direct and 80 over 3 m, which hurts tanks, pillboxes and towers. Tube short / full: 5 / 8 (12 ga), 1 / 2 (HESH); **a compact barrel takes only the short tube.** Shells load one at a time and a shot interrupts the reload. Cycle 45 ticks (12 ga), 90 (HESH, the launcher's 40 rpm). | The request's caps, a tube that has to fit under its barrel, and the launcher's role kept: `Armour` lets only explosives hurt bullet-proof targets. |
| LR-D7 | **Armour is six pieces over six regions:** helmet (none, standard, heavy) → head; vest (none, light, medium, heavy) → torso; modules neck, arms (pair), groin, legs (thigh pair), each on or off. Each piece is today's points-and-share rule (`BodyArmour.Absorb`) over its own region. | One rule the player already knows, applied where the round lands. Vests keep today's numbers. |
| LR-D8 | **Hit regions from the mannequin's bones, per pose** (D9, §4.2). The hit point's height above the body's origin, read against the bone heights of the pose the body is in (standing, crouched — which a slide and a seat are drawn as — or airborne), picks head, neck, torso, groin or legs; a torso-band hit beyond the shoulder joints across the victim's facing is an arm. The bone heights are measured once from the mannequin by `scripts/bone-band-checks.sh` and kept as a table, so `HitRegions` stays engine-free. Damage multipliers: head **2.15** (LR0), neck 1.5, every other region 1.0. | Helmets and modules mean nothing without location. From the point a round hits, the victim's origin, yaw and movement state at that tick, all of which the server has (projectiles hit the present capsule, NETCODE §4.3). Only the head and neck multiply, so the torso table of LOADOUT §4.3 stands; the head multiplier is the one LR0 solved on the measured spread so the default kit takes 5.0 ± 0.1 rifle hits (§4.2). |
| LR-D9 | **Penetration against protection class.** A round has a penetration, a piece a class; the piece keeps `clamp(1 − 0.4 × (pen − class), 0, 1)` of its share. 9 mm and buckshot 0, 5.56 1.0, .300 1.5, .308 3.0, .50 5.0. Classes: light vest, standard helmet and every module 1; medium vest 2; heavy vest and heavy helmet 3. Explosives keep today's half share. | "Larger rounds have higher armour penetration." 5.56 at 1.0 leaves every vest's numbers against the rifle exactly as today. |
| LR-D10 | **The default kit:** the default build; standard helmet, no vest, no modules; rig C1–C4 and W1 rifle magazines, W2–W4 grenades, W5–W6 pistol magazines. 11.2 kg, the new speed reference. | Today's five magazines and three grenades, the pistol's spare made explicit (LR-D14), and the "default" helmet the request names. |
| LR-D11 | **The rig: ten slots,** C1–C4 on the chest between the straps and W1–W6 on the cummerbund, three a side. Any slot takes any one item: a primary magazine (or shell carrier), a pistol magazine, a grenade. A drum takes two side-by-side chest slots (C1+C2 or C3+C4). At most four grenades. | The request's six and four. One rule ("any slot, one item") plus one exception that the drum's size explains. |
| LR-D12 | **Primary magazine items are always the build's magazine type.** Changing the build converts them where they sit; a slot the new type cannot use (a drum away from a chest pair) empties, and the footer says how many and why. | A magazine the gun cannot load is not a choice worth offering. |
| LR-D13 | **Placement does not change the reload** (D13, replacing the 0.3 s cummerbund penalty). The fixed consumption order (§4.3) only says which slot the HUD shows spent. | Signed off as cosmetic: the rig decides what is carried and how much it weighs, not how fast it reloads. |
| LR-D14 | **The pistol's ammunition is finite:** 12 loaded, plus 12 per pistol magazine on the rig. Units, mounted guns and the hammer keep `Reserve = -1`. | "Secondary magazines" are rig items; free reloads would make them meaningless. |
| LR-D15 | **Rounds stay a pool** (LOADOUT L-D2): the HUD shows magazines as `ceil(reserve / capacity)`; partial magazines are not tracked. | One number on the wire and in prediction, as today. |
| LR-D16 | **Recoil is simulated and deterministic.** `WeaponState` gains a kick offset (pitch, yaw): each shot adds the receiver's kick × stock × barrel, sideways by a fixed per-receiver pattern; it recovers after 8 ticks without a shot. The offset is added to the shot's direction on the server and the owning client alike, and drawn on the camera; the player pulls down against it. | "Each round has unique recoil." Kept inside `WeaponSim`'s pure step so prediction stays exact (§6.2). |
| LR-D17 | **Cones:** an aimed cone from the barrel (compact 0.25°, standard 0.10°, marksman 0.03°) and a hip cone of 1.5° × the stock's factor, both through `Spread.Seed` as units' are. | Barrel length should matter to a rifle beyond velocity; the seeded cone already exists. |
| LR-D18 | **Buckshot is a fixed pattern:** a centre pellet, four at half the cone (0°, 90°, 180°, 270°), four at its edge (45°, …). The pattern's centre goes through the cone like any shot; the pellets keep their offsets. One spawn record per shot; every peer expands it. | Learnable reach, and no seed per pellet on the wire. |
| LR-D19 | **Weight:** L-D4's line unchanged, referenced to the new default kit (11.2 kg); the 0.70 floor arrives at 26.2 kg. | Default kit moves as today; the line players already learned. |
| LR-D20 | **Player record v3: 32 → 42 B** (§10.1), the fire mode in a bit of byte 28; projectile spawn 23 → 24 B (the barrel); `DemoFormat.Version` 7 → 8. | The owning client derives speed, reserve and reload time from the record, as L-D13 decided. +2.4 KB/s a client at eight players. |
| LR-D21 | **One kit request, one validator** (L-D9 kept): the request carries the whole kit (build, armour, rig); the validator adds "the build is valid" and "the rig fits". | A person, a bot and an agent stay on one rule. |
| LR-D22 | **Take-now refills only what changed** (L-D10 extended): a build with the same receiver and magazine type keeps its rounds; a different one comes full; an armour piece changed comes full, one kept keeps its points. | Opening the screen under fire still cannot refill what resupply's lockout refuses. |
| LR-D23 | **Leaving a locker's reach with the screen open switches it to next-spawn mode** instead of closing it. | Supersedes L-D12's close-on-leave: a half-built kit should not be lost to a step backwards. |
| LR-D24 | **Saved kit and presets** live in `user://loadouts.cfg`: the current kit and four named presets. Joining a side sends the current kit as the next-spawn kit. | The request's "before starting a game". Nothing new on the wire. |
| LR-D25 | **Bots and agents:** HTN role kits become builds (§8); bot aim compensates recoil with skill-scaled error; legacy bots carry the default kit. Agent JSON is additive; the flat vector changes, so `gdpyr-agent-obs-5`. | As L-D14 and L-D15 did. |
| LR-D26 | **Select fire** (D5). Every rifle receiver fires semi or auto; a new `fire_mode` action (`B`) switches it in play, the bench sets the mode a life starts in. The mode lives in `WeaponState`, so prediction stays exact, and travels in one of byte 28's reserved bits. Cadence is the receiver's in both modes: the .308 is **120 rpm (30 ticks)**, the DMR's rate, semi or auto. The pump has no selector. | Signed off in place of "the marksman build is not today's DMR": the marksman build fires at the DMR's 120 rpm, and the battle rifle keeps a role as the .308 in auto. Its other differences from the DMR — 440 m/s, 0.39 s to aim, 5.64 kg, recoil — stand, and LR10 measures them. |

### 3.1 Sign-off (#111)

The ten decisions #111 flagged, as signed off on 2026-11-28; the issue comments number them D1–D73.

| #111 item | Decision | Signed off |
|---|---|---|
| LR-D5 Magazines by receiver | D3 | **Accepted:** 5.56 and .300 30 / 60 / 200; .308 10 / 20 / 50; .50 5 / 10 / 20. |
| LR-D8 Hit regions and multipliers | D8 | **Accepted:** head × the LR0 value, neck × 1.5, the rest × 1.0. **Bands replaced (D9): from the mannequin's bones per pose**, not fixed fractions of the capsule — joint to joint, an arm past the upper-arm joints (§4.2). |
| LR-D9 Penetration | D10 | **Accepted:** slope 0.4; 9 mm and buckshot 0, 5.56 1.0, .300 1.5, .308 3.0, .50 5.0. |
| LR-D13 Cummerbund reload | D13 | **Replaced: no penalty;** placement is cosmetic. |
| LR-D11 Rig slots | D12 | **Accepted:** any slot, one item; a drum on C1+C2 or C3+C4; at most 4 grenades. |
| LR-D14 Finite pistol | D14 | **Accepted:** 12 loaded plus 12 per pistol magazine on the rig. |
| LR-D6 Pump tube | D21 | **Accepted:** short or full, 5 / 8 (12 ga) and 1 / 2 (HESH); a compact barrel takes only the short tube. |
| Bipod | D4 | **Deferred past LR10** (§13). The drum and anti-materiel builds lose 0.4 kg and 0.02 s to aim. |
| Marksman build ≠ DMR | D5 | **Replaced: select fire on every rifle receiver, and the .308 at 120 rpm in both modes** (LR-D26). |
| LR-D23 Leaving locker reach | D24 | **Accepted:** take-now switches to next-spawn and keeps the edits. |

For LR0 (#112): D1 — the probe now and the committed counter for play with people; D2 — the head
multiplier is re-solved on the measured spread to the value whose expected hits are closest to 5.00,
ties to the larger; the spread is solved on the rounds ground players fire, and units' hits are
reported beside it.

## 4. The rules, engine-free

Each rule lives under `Scripts/Sim` and is tested by `dotnet test` with no engine.

### 4.1 Primary builds — `Scripts/Sim/PrimaryBuild.cs` (new), `Tests/PrimaryBuildTests.cs`

```
enum Platform { None, Rifle, Pump }
struct PrimaryBuild { Platform; byte Receiver; Barrel; Stock; Optic; Magazine; Tube; FireMode StartMode }
static PrimaryBuild.Sanitize(build, parts) / IsValid(build, parts)
static PrimaryBuild.Stats(build, parts) -> (WeaponStats, CarryStats, RecoilStats, float muzzleVelocity, float aimSeconds)
```

Receivers (rifle):

| Receiver | Modes | Rate | Damage | Pen. | Bullet | MV (std) | Kick/shot | Magazines | Receiver kg |
|---|---|---|---|---|---|---|---|---|---|
| 5.56 mm / .223 | semi / auto | 600 rpm (6 ticks) | 20 | 1.0 | 4.0 g | 340 m/s | 0.30° | 30 / 60 / 200 | 1.7 |
| .300 | semi / auto | 514 rpm (7 ticks) | 26 | 1.5 | 8.1 g | 260 m/s | 0.42° | 30 / 60 / 200 | 1.7 |
| .308 | semi / auto | 120 rpm (30 ticks) | 60 | 3.0 | 9.5 g | 400 m/s | 1.60° | 10 / 20 / 50 | 2.1 |
| .50 | semi / auto | 60 rpm (60 ticks) | 110 | 5.0 | 42.0 g | 450 m/s | 4.50° | 5 / 10 / 20 | 5.2 |

*Design target (signed off, §3.1): the receivers' `.tres` files carry these numbers, pinned by `PrimaryCatalogTests` (LR2).*

The rate is the fastest either mode fires: in semi, one round a pull, no sooner than that (LR-D26).

Parts (each a modifier; aim time is additive to 0.18 s):

| Part | Option | kg | Effect |
|---|---|---|---|
| Barrel | compact / standard / marksman | × 0.67 / 1.00 / 1.45 of the receiver's barrel (0.9 kg 5.56/.300, 1.2 .308, 2.4 .50) | MV × 0.88 / 1.00 / 1.10 · kick × 1.10 / 1.00 / 0.92 · aim −0.02 / 0 / +0.03 s · aimed cone 0.25° / 0.10° / 0.03° |
| Stock | none / telescoping / standard | 0 / 0.3 / 0.6 | kick × 1.60 / 1.00 / 0.85 · aim −0.03 / 0 / +0.02 s · hip cone × 1.3 / 1.0 / 1.1 |
| Optic | iron / reflex / medium / sniper | 0 / 0.2 / 0.5 / 0.6 | 1.10× / 1.25× / 2.5× / 4× · aim 0 / 0 / +0.06 / +0.14 s · sniper uses today's scope overlay |
| Magazine | standard / extended / drum | per receiver, loaded (0.5 / 1.0 / 3.3 for 5.56) | reload × 1.00 / 1.15 / 1.60 |

*Design target: `Weapons/primary/parts.tres`, pinned by `PrimaryCatalogTests`.*

Builds, as the model computes them:

| Build | Parts | kg | Magazine | MV m/s | Kick | Aim s | Reload s |
|---|---|---|---|---|---|---|---|
| Default (today's rifle) | 5.56 · standard · telescoping stock · reflex · 30 | 3.60 | 30 | 340 | 0.30° | 0.18 | 2.20 |
| Carbine, CQB | .300 · compact · no stock · iron · 30 | 2.90 | 30 | 229 | 0.74° | 0.13 | 2.20 |
| Automatic rifle, drum | 5.56 · standard · standard stock · reflex · 200 | 6.70 | 200 | 340 | 0.26° | 0.20 | 3.52 |
| Marksman (replaces the DMR) | .308 · marksman · standard stock · sniper · 10 | 5.64 | 10 | 440 | 1.25° | 0.39 | 2.40 |
| Battle rifle | .308 · standard · telescoping stock · medium · 20 | 5.20 | 20 | 400 | 1.60° | 0.26 | 2.76 |
| Anti-materiel | .50 · marksman · standard stock · sniper · 5 | 10.68 | 5 | 495 | 3.52° | 0.49 | 3.20 |

*Computed from the parts (`PrimaryBuild.Stats`), pinned to 0.005 by `PrimaryBuildTests` (T1–T3); the battle rifle's row read back on the screen in a window (§11.7).*

The marksman build fires at today's DMR's 120 rpm (LR-D26) but is not otherwise the DMR: 440 m/s
against 400, 0.39 s to aim against 0.35, 5.64 kg against 4.4, recoil, and an auto mode. Bots'
marksman role is re-measured (LR10): §11.11 — 1.83 expected hits on the default kit against the DMR's 2.

Pump builds:

| Build | Parts | kg | Tube | Rate | MV m/s | Kick |
|---|---|---|---|---|---|---|
| Breacher | 12 ga · compact · pistol grip · short | 2.72 | 5 | 80 rpm | 180 | 5.9° |
| Default pump | 12 ga · standard · full stock · full | 3.61 | 8 | 80 rpm | 200 | 3.0° |
| Long gun | 12 ga · long · full stock · full | 3.97 | 8 | 80 rpm | 216 | 2.8° |
| HESH | 2-bore HESH · standard · full stock · full | 6.65 | 2 | 40 rpm | 150 | 7.0° |
| HESH, short | 2-bore HESH · compact · full stock · short | 5.67 | 1 | 40 rpm | 135 | 7.7° |

*Computed from the parts, pinned by `PrimaryBuildTests`; the cycles measured in play by `pump-model-checks.sh` (45 and 90 ticks, §11.9).*

A pistol grip alone cannot raise sights: aiming with it narrows the cone without magnification.

Tests: the default build equals `rifle.tres` field for field; every invalid combination
(compact + full tube; a rifle part on a pump; a drum on a receiver without one) is refused by
`IsValid` and trimmed by `Sanitize`; weights are the table to 0.005; stats are monotonic in each
part's direction; hostile bytes.

### 4.2 Armour by region — `Scripts/Sim/HitRegion.cs` (new), `Scripts/Sim/BodyArmour.cs`, tests

```
enum HitRegion { Head, Neck, Torso, Arms, Groin, Legs }
HitRegion HitRegions.Of(HitPose pose, float height, float lateral)   // HitSample's height and lateral (LR0)
static class BoneBands { Head, Neck, Chest, Hips, Shoulder per pose }  // from scripts/bone-band-checks.sh
struct ArmourSet { BodyArmourState Helmet, Vest, Neck, Arms, Groin, Legs }   // tier + points each
float BodyArmour.Absorb(ref ArmourSet set, HitRegion region, float damage, float penetration, bool explosive)
```

`HitRegions.Of` reads a hit's height above the body's origin and its offset across the body's
facing — `HitSample`, which LR0 added (`Scripts/Sim/HitSpread.cs`) — against the bone heights of
the pose the body is in (D9, signed off as rule 1 of three):

| Region | Band (bone joints, above the body's origin) |
|---|---|
| head | above the `Head` joint (the base of the skull) |
| neck | `neck_01` to `Head` |
| torso | `spine_01` to `neck_01`, within the upper-arm joints across the facing |
| arms | `spine_01` to `neck_01`, beyond the upper-arm joints |
| groin | the hip joints (`thigh_l`, `thigh_r`) to `spine_01` |
| legs | below the hip joints |

*The rule (D9), pinned by `HitRegionTests`; regions measured in play by `armour_regions.json` (§11.5).*

The joints' heights, from the mannequin as `fps_controller` draws it (fitted to the 2 m standing
capsule), as the mean over each pose's variants — still, walking and sprinting, or still and
moving, each with the arms down and raised to aim:

| Pose | `Head` | `neck_01` | `spine_01` | Hip joints | Upper-arm joints, across |
|---|---|---|---|---|---|
| standing | 1.57 m | 1.50 m | 1.08 m | 0.95 m | ±0.19 m |
| crouched | 1.03 m | 0.99 m | 0.66 m | 0.53 m | ±0.21 m |
| airborne | 1.65 m | 1.56 m | 1.10 m | 0.98 m | ±0.20 m |

*Measured: `scripts/bone-band-checks.sh` (LR0, §11.1).*

A slide and a seat are drawn as the crouch, and a ladder as standing, so they read the crouch's and
standing's bands. The mannequin is far narrower than the 1 m capsule a round hits: a hit in the
capsule's outer half at chest height is read as an arm, and a hit beside the head as the head.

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

*Design target (D11), pinned by `BodyArmourTests`.*

Share kept against each class:

| Round (pen.) | Class 1 | Class 2 | Class 3 |
|---|---|---|---|
| 9 mm, 12 ga pellet (0) | 1.00 | 1.00 | 1.00 |
| 5.56 (1.0) | 1.00 | 1.00 | 1.00 |
| .300 (1.5) | 0.80 | 1.00 | 1.00 |
| .308 (3.0) | 0.20 | 0.60 | 1.00 |
| .50 (5.0) | 0.00 | 0.00 | 0.20 |

*The rule (LR-D9), computed; pinned by `BodyArmourTests`.*

Torso hits to kill a still player in a full vest (LOADOUT §4.3's table; the 5.56 row is unchanged):

| Round | None | Light | Medium | Heavy |
|---|---|---|---|---|
| Pistol 9 mm (14) | 8 | 10 | 12 | 15 |
| 5.56 (20) | 5 | 7 | 8 | 10 |
| .300 (26) | 4 | 6 | 7 | 8 |
| .308 (60) | 2 | 2 | 3 | 4 |
| .50 (110) | 1 | 1 | 1 | 2 |

*The rule, computed (T6), pinned by `BodyArmourTests`; the first torso hit of a .308 and of a 5.56 on a medium vest measured in play, 18 and 10 absorbed, by `penetration_vs_vest.json` (§11.5).*

Expected hits to kill over **LR0's measured spread** (§11.1) — head 19.3 %, neck 3.8 %, torso
11.0 %, arms 15.6 %, groin 6.0 %, legs 44.4 % of 4,407 unit 5.56 hits — with the head × 2.15, by
Monte Carlo (20 000 lives, seed 7); the plan's assumed spread and × 2.5 beside the 5.56 column:

| Armour | kg | 5.56 | .300 | .308 | .50 | 5.56, assumed spread (plan) | 5.56, LR10's spread |
|---|---|---|---|---|---|---|---|
| none | 0.0 | 4.32 | 3.48 | 1.81 | 1.00 | 4.68 | 4.39 |
| **standard helmet (default kit)** | 1.4 | **4.95** | 3.90 | 1.81 | 1.00 | 4.96 | **4.96** |
| standard helmet · light vest | 4.4 | 5.28 | 4.08 | 1.81 | 1.00 | 6.15 | 5.30 |
| standard helmet · medium vest · neck + groin | 8.8 | 5.61 | 4.33 | 1.83 | 1.00 | 6.71 | 5.66 |
| heavy helmet · heavy vest · all four modules | 18.4 | 8.48 | 6.10 | 2.22 | 1.11 | 9.95 | 8.57 |

*Computed on a measured spread, LR0's (§11.1), which the game's screen reads (`HitRegions.MeasuredSpread`). LR10 measured it again in 24 bot-only rounds of the built system — head 16.8 %, neck 4.3 %, torso 11.0 %, arms 14.1 %, groin 6.4 %, legs 47.4 % of 4,370 unit 5.56 hits (§11.11) — and on that spread, the last column, the default kit reads 4.96, still inside D2's 5.0 ± 0.1: the head multiplier and the game's spread stand, and no cell moves by more than 0.09.*

Today every kit without a vest dies to exactly 5 rifle hits; with head × 2.15 the default kit's
expectation is 4.95, inside LR0's 5.0 ± 0.1. **A vest is worth far less than the plan assumed:** 11 %
of hits land on the torso, not 42 %, so a light vest adds 0.33 expected hits (today's light vest
is 7 torso hits against 5). Hits fall over the whole 1 m × 2 m capsule a round is tested against,
which is more than twice as wide as the drawn body; the piece numbers (D11, #114) are to be
weighed against this spread before LR1 pins them.

Tests: each region's band at its bone heights for standing, crouched (and so sliding and seated)
and airborne; arms by facing at 0°, 90°, 180°; the tables above; a piece at zero points absorbs
nothing; penetration never raises a share; blasts ignore penetration; determinism.

### 4.3 The rig — `Scripts/Sim/Rig.cs` (new), `Tests/RigTests.cs`

```
enum RigItem : byte { Empty, Primary, Pistol, Grenade }      // two bits a slot on the wire
struct Rig { RigItem C1..C4, W1..W6 }                        // a drum is Primary in both slots of a chest pair
Rig.Fits(rig, build) · Rig.Convert(rig, oldBuild, newBuild, out int emptied)
Rig.Counts(rig, build) -> (primaryMags, pistolMags, grenades)
```

| Item | Fits | One weighs | Limit |
|---|---|---|---|
| Primary magazine | any slot | 0.5–1.4 kg (the build's magazine, loaded) | 10 |
| Drum | a chest pair | 2.4–3.9 kg | 2 |
| Shell carrier | any slot | 0.30 kg (six 12 ga) / 1.00 kg (two HESH) | 10 |
| Pistol magazine | any slot | 0.25 kg (12 rounds) | 10 |
| Grenade | any slot | 0.4 kg | 4 |

*Design target (D12), pinned by `RigTests`.*

Consumption order is fixed — chest left to right, then cummerbund left to right — so the server
and the owning client agree on which slot is spent without sending it. It changes nothing but which
slot the HUD's rig strip shows spent: a reload takes the build's time from any slot (LR-D13).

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
| Anti-materiel | 23.2 | 0.76 | 3.8 / 6.1 | yes | 30 |
| Automatic rifle, two drums | 24.6 | 0.73 | 3.7 / 5.9 | no | 400 |
| Juggernaut: .308, heavy everything, six magazines | 33.8 | 0.70 | 3.5 / 5.6 | no | 120 |

*Computed (T8), pinned by `LoadoutTests` and `BotKitsTests`; the stripped, default and juggernaut rows' sprints measured in play, 1.12–1.123 : 1.00 : 0.698–0.700, by `weight_speed_v2.json` (§11.4).*

### 4.5 Recoil and the cone — `Scripts/Sim/Recoil.cs` (new), `WeaponSim`, `Spread`

`WeaponState` gains `KickPitch`, `KickYaw` (radians) and `LastShotTick`. `WeaponSim.Step` adds
the kick when it fires and recovers it at the receiver's rate once 8 ticks pass without a shot. The
yaw of shot *n* is `kick × 0.35 × pattern[n mod 8]`, a fixed per-receiver sequence. A shot leaves
at the input aim + the kick accumulated before it, then the cone (`Spread.Seed(owner, definition,
ShotIndex)`), and then adds its own kick: the tenth round of a burst carries nine.

| Build | Rate | Kick/shot | Climb, 10 rounds held in auto, no pull-down | At 30 m | Settles in |
|---|---|---|---|---|---|
| Default | 600 rpm | 0.30° | 3.0° | 1.57 m | 0.18 s |
| Carbine, CQB | 514 rpm | 0.74° | 7.4° | 3.89 m | 0.26 s |
| Automatic rifle, drum | 600 rpm | 0.26° | 2.5° | 1.34 m | 0.18 s |
| Marksman | 120 rpm | 1.25° | 1.3° | 0.66 m | 0.29 s |
| Battle rifle | 120 rpm | 1.60° | 1.6° | 0.84 m | 0.33 s |
| Anti-materiel | 60 rpm | 3.52° | 3.5° | 1.84 m | 0.52 s |

*The rule, computed (T11), pinned by `RecoilTests`; the default build measured in play: the tenth round of a held burst 1.412 m above the first at 30 m — nine kicks, 2.7° — by `scripts/kick-checks.sh` (§11.5).*

The .308 and .50 builds settle before their next shot can fire, in auto as in semi, so their climb
is one kick; auto on them saves pulling the trigger, not time.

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

*Computed by the integrator every peer runs (`Ballistics.Step`), pinned by `BallisticsTests`; the .308's 1.37 m at 200 m read on the bench in a window (§11.7).*

Drop below the bore line, fired level, at 60 Hz with 8 sub-steps. HESH at 150 m/s drops 0.57 m at
50 m; today's 40 mm at 90 m/s drops 1.62 m.

Buckshot on a standing player (1 × 2 m hitbox, aimed at 1.3 m), the fixed pattern of LR-D18:

| Barrel | Cone | All 9 hit (108) to | 5+ hit (60) to | 10 m | 20 m | 30 m | 40 m |
|---|---|---|---|---|---|---|---|
| Compact | 3.0° | 13.4 m | 19.0 m | 9 | 3 | 2 | 2 |
| Standard | 2.2° | 18.4 m | 26.0 m | 9 | 5 | 3 | 2 |
| Long | 1.6° | 25.3 m | 35.8 m | 9 | 9 | 5 | 3 |

*Computed (T10), pinned by `BuckshotTests`; the standard barrel's 9 / 5 / 3 at 10, 20 and 30 m measured in play by `pump_pattern.json` (§11.6).*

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

1. The weapon id is the receiver's (LR-D3); the build's other parts and the fire mode (LR-D26) are
   read from the record.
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
stock, optic, barrel, receiver, magazine (the mockup's bipod is deferred, §13), and a fire-mode chip
setting the mode a life starts in (LR-D26). Clicking a part (or `Q` / `E`) opens its picker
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
- **Ammunition:** magazine / spare rounds; the fire mode (`B` switches it) and the optic; pistol and grenades.
- **Prompts:** the resupply line names items.

## 8. Computer players

- **Role kits as builds** (HTN, `--bot-kits role`): rifleman — default build, 4 magazines, 2
  grenades, 2 pistol magazines, standard helmet, light vest (13.3 kg); marksman — `.308 · marksman ·
  standard stock · sniper · 10`, 5 magazines, 1 grenade, standard helmet, neck (13.5 kg); anti-armour —
  HESH standard build, 3 carriers, 2 grenades, standard helmet, medium vest (20.3 kg). The locker
  runner asks for the anti-armour kit. Legacy bots: the default kit.
- **Recoil:** `BotBrain` aims at the target minus its own weapon's kick plus an error of
  `kick × (1 − skill)` a shot, so bots climb as people do, less when skilled. `BotBrainTests`.
  As built (§11.10): `BotTraits.RecoilSkill`, 0.5 in the shipped profile — the aim is turned down
  and back by half the kick the next round leaves with (`BotBrain.Compensate`).
- **Bursts:** with recoil, a 5.56 or .300 build in auto fires bursts of `ceil(1.5° / kick)` rounds at
  range over 30 m (5 for the default build); a .308 or .50 build fires semi. As built: a burst ends
  once that many rounds have left since the kick was last fully back, and the trigger is let go
  until it is back again (`BotBrain.BurstHolds`, `BotSituation.BurstPause`).
- **Targets:** `GroundSensor` treats a HESH bot as today's launcher bot for tanks and pillboxes.
- **Ammunition:** a bot whose primary and finite pistol are both empty (`AmmoBand.Spent`) rearms
  whatever is in sight (§11.10).
- The AI debugger's inspect panel shows the build, the armour set and the rig.

## 9. Agent API, harness and scenarios

- **Observation (JSON, additive):** `self.build` (platform and part names), `self.armour` per piece
  (`tier`, `points`, `max`), `self.rig` (ten item names), `weapon.kick`, `weapon.reserve`.
- **Flat ground vector:** today's five kit floats are replaced by eleven — reserve fraction, pistol
  reserve fraction, grenades / 4, six armour fractions, load scale, kick / 5° — so
  `gdpyr-agent-obs-5`. As built (§11.10): 156 floats; the kick is the one the next round leaves
  with — the climb the camera draws — held at 1 past 5°; `self.armour` per piece is the extras'
  `self.armour.<piece>.tier`, `.points` and `.max`, so a binary observation carries it too.
- **`loadout` op:** `{"op":"loadout","seat":3,"kit":{"build":{"platform":"rifle","receiver":"308",
  "barrel":"marksman","stock":"standard","optic":"sniper","magazine":"standard","mode":"semi"},"armour":{"helmet":
  "standard","vest":"medium","modules":["neck"]},"rig":["primary","primary","primary","primary",
  "pistol","pistol","grenade",null,null,null]},"when":"locker"|"spawn"}`. The old `primary`,
  `magazines`, `grenades`, `armour` form is accepted and mapped (`dmr` → the marksman build,
  `launcher` → HESH).
- **Events:** `damage.region`, `damage.absorbed`, `damage.penetration`.

| Scenario | Phase | Claims |
|---|---|---|
| `armour_regions.json` | LR4 | A still seat shot by a scripted rifleman at chest, head and leg height: `damage.region` names each; head damage is 2.15× before armour. |
| `penetration_vs_vest.json` | LR4 | A .308 and a 5.56 lane against full medium vests: the first torso hit's `absorbed` is 18 of 60 and 10 of 20. |
| `recoil_climb` | LR4 | A seat holding fire with the default build at a wall 30 m away: the tenth impact is 1.3–1.5 m above the first (nine kicks, 2.7°). An engine check, `scripts/kick-checks.sh`, not a scenario: the agent stream has no impact point to assert on (§11.5). |
| `select_fire.json` | LR4 | A seat with the battle-rifle build holding the trigger: one round in semi; after `fire_mode`, a round every 30 ticks. |
| `pump_pattern.json` | LR5 | 12 ga standard at 10, 20, 30 m: 9, 5, 3 `damage` records a shot. |
| `pump_reload_interrupted.json` | LR5 | A pull of the trigger during the shell-by-shell reload ends it after the shell going in; the next pull fires. |
| `hesh_vs_tank.json` | LR5 | A HESH seat kills the lane's tank; a 12 ga seat never damages it. Replaces `locker_launcher_vs_tank.json`'s claim. |
| `weight_speed_v2.json` | LR6 | Stripped, default, juggernaut sprint for 3 s: distances in ratio 1.12 : 1.00 : 0.70 within 3 %. |
| `locker_kit_v2.json` | LR5 (#125) | A take-now request with a full rig and a build change is applied; one with five grenades is refused `rig_full`. |

## 10. On the wire

### 10.1 The player record, v3 (42 B)

| Offset | v2 (32 B) | v3 (42 B) |
|---|---|---|
| 0–27 | peer, position, velocity, yaw, pitch, input tick, state, buffer, health, ammo | unchanged |
| 28 | weapon: slot 2 · reloading 1 · team 1 · large 2 · grenades 2 | weapon: slot 2 · reloading 1 · team 1 · **platform 2** · **fire mode 1** · reserved 1 |
| 29–30 | reserve 9 · vest points 7 | **build** 16: rifle — receiver 2 · barrel 2 · stock 2 · optic 2 · magazine 2 · reserved 1 (the deferred bipod); pump — receiver 1 · barrel 2 · stock 1 · tube 1 |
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
| **LR1 — Rules** | 2½ | `PrimaryBuild`, `PrimaryParts`, `Rig`, `HitRegions`, `ArmourSet`, penetration, `Recoil`, select fire in `WeaponState` (LR-D26), the pump's fire mode, `Loadout.WeightKg` v2, `LoadoutEditor`. | `dotnet test` green; every table in §4 pinned by a test that reads the same numbers as `kit_model.py`. |
| **LR2 — Catalog** | 1 | Receivers as `WeaponDefinition`s; `Penetration` on projectiles; `rifle_300`, `rifle_308`, `rifle_50`, `buckshot_12`, `hesh_2bore`; `Weapons/primary/parts.tres`; DMR and launcher out of the panel's primaries; `WeaponCatalog.CarryFor` from builds. | A headless boot loads every receiver; the default build's stats equal `rifle.tres`. |
| **LR3 — Wire** | 1½ | Record v3, `KitFlags` v3, the widened requests, the spawn byte, demo v8, `ApplyAuthoritative`. | Codec round-trips; a listen host and a client agree on reserve, speed and rig over a minute of play. |
| **LR4 — Shooting** | 2½ | Regions and penetration in `CombatManager.Damage`; kick and cones in `WeaponSim`; the `fire_mode` action and the mode on the record; the camera's kick; optics; `armour_regions`, `penetration_vs_vest`, `recoil_climb`, `select_fire`. | The four scenarios pass; `htn_*` scenarios still pass, or their changed times are recorded with a reason. |
| **LR5 — Pump** | 1½ | `FireMode.Pump`, shell reload, pellets, HESH; `pump_pattern`, `hesh_vs_tank`. | Both pass; the launcher's scenarios migrated. |
| **LR6 — Screen** | 3 | `LoadoutScreen` (kit tab, rig drag and drop, both benches, presets), the pause menu row, `loadout` action, main menu entry, `user://loadouts.cfg`, the death screen line; `weight_speed_v2`, `locker_kit_v2`. | A person builds each image's kit in §7 by mouse and by keys; the scenarios pass. |
| **LR7 — HUD** | 1 | Armour doll, rig strip, ammunition corner, prompts; debug HUD kit row. | §7.6 on a listen host. |
| **LR8 — Presentation** | 3 | `tools/blender/rifle.py` (each part a mesh on sockets), `tools/blender/pump.py`, viewmodels from parts; armour pieces and pouches on `HumanoidRig` (the vest anchor exists); remote players drawn from the record. Until then builds draw as today's box mesh scaled by length. | Engine checks for both models, as `TankModelChecks`. |
| **LR9 — Bots and agents** | 2 | Role builds, recoil compensation, bursts; obs-5; the `loadout` op v2 with the old form mapped. | `htn_*` pass under role kits; the agent suite passes against obs-5; legacy baseline re-measured. |
| **LR10 — Measure, document** | 1 | Rounds per life per build; TTK per region spread; time-to-kill of the marksman build against today's DMR; this document's status and tables. | Numbers in §4 replaced by measured ones where they differ. |

Total ≈ 19½ days.

### 11.1 LR0 — result (#112)

**Done: the spread is measured, and the head multiplier is re-solved from 2.5 to 2.15.**

- **The instrument.** `Scripts/Sim/HitSpread.cs`: `HitSample.Of` puts a hit in the victim's own
  frame — height above the body's origin, offset across and along its facing, the capsule's span —
  with the pose (`fps_controller.HitPose`: standing, crouched, sliding, airborne, seated, climbing),
  who fired (a player, or a unit) and the round's weapon. `CombatManager` samples every bullet
  that strikes a player (explosive contacts are left out: a blast has no point on the body) into a
  `HitSpreadCounter` — tenths of the capsule's height, inner or outer 55 % of the radius, by shooter
  and pose — and prints it at each round's end (`[combat] hit spread: …`): the counter D1 keeps for
  rounds with people in them. With `GDPYR_HIT_LOG` set, each hit, each ground life's end (its primary
  and rounds fired) and each round's end or reset is also appended to that file as a JSON line; a
  server without the variable writes nothing. `Tests/HitSpreadTests.cs` (12 cases).
- **The bone bands** (D9): `scripts/bone-band-checks.sh` poses the mannequin as each pose is drawn
  and prints every bone's height and offset; 13 of 13 facts hold (the standing mannequin's top
  measures 1.999 m against the 2 m capsule). §4.2 has the table and the rule.
- **The rounds** (`scripts/lr0-probe.sh`; Godot 4.6 .NET, headless, through the harness, as LOADOUT
  L0): five HTN ground bots in their role kits and the idle seat holding still at (110, 1, 110)
  against one computer strategist, 21,600 ticks (6 min) after a 60-tick warm-up, seeds 1–20, one
  server a seed, three at a time, each held by the harness's steps. Each round is read from the
  harness's reset to its first end, else the window's end. 16 of 20 ended early, the ground force
  out of tickets; seed 20 was quiet (9 deaths, 34 hits). The idle seat is left out. Seeds 7 and 11–13
  were run again after the first run's slot rotation put two servers on one port; seed 4's server
  was reached by the stray harness only after its window had closed (tick 21,670).
- **What hits players.** 4,897 bullets struck players: 4,801 fired by units, 96 by teammates. The
  solve sample is the unit 5.56: **4,407 hits**, 3,548 from infantry rifles and 859 from heavy
  gunners' LMGs; the rest were the technical's HMG (322), the barracks gun (42) and builders'
  pistols (30). No sniper (.308) or operative round struck a player in the 20 rounds. Of the unit
  5.56 hits, 4,032 found the victim standing, 268 in the air and 107 crouched; none sliding, seated
  or climbing.
- **The spread**, by the bone bands of §4.2, with 90 % of 2,000 bootstrap resamples of whole rounds:

  | Rounds | Hits | Head | Neck | Torso | Arms | Groin | Legs |
  |---|---|---|---|---|---|---|---|
  | **Unit 5.56 (solved on)** | 4,407 | **19.3 %** (18.2–20.4) | **3.8 %** (3.4–4.3) | **11.0 %** (10.4–11.5) | **15.6 %** (14.9–16.3) | **6.0 %** (5.2–6.7) | **44.4 %** (43.3–45.6) |
  | Technical HMG 12.7 | 322 | 19.9 % | 4.7 % | 7.8 % | 14.9 % | 9.3 % | 43.5 % |
  | All unit rounds | 4,801 | 19.2 % | 3.9 % | 10.8 % | 15.9 % | 6.2 % | 44.1 % |
  | Friendly fire | 96 | 19.8 % | 3.1 % | 9.4 % | 32.3 % | 17.7 % | 17.7 % |
  | Assumed by the plan | — | 8 % | 3 % | 42 % | 12 % | 5 % | 30 % |

  By LR-D8's first rule (fixed fractions of the capsule, outer 45 % an arm) the same hits read head
  11.8 %, neck 6.6 %, torso 19.2 %, arms 15.4 %, groin 6.1 %, legs 40.9 %.
- **The head multiplier** (D2: closest to 5.00, ties to the larger, on a 0.05 grid from 1.00 to
  4.00): **× 2.15**, the default kit's expected 5.56 hits to kill **4.954**. 2.00–2.20 all meet
  5.0 ± 0.1 (2.00–2.15 give 4.954, 2.20 gives 4.949); the plan's 2.5 gives 4.815, outside it. §4.2's
  tables and `kit_model.py` (`REGIONS`, `BONE_BANDS`, `region_of`) carry the result.
- **Rounds fired per life**, by the primary at death (nearest rank; deaths only — the lives still
  running at a window's end are not logged):

  | Primary · role kit | Deaths | Median | p90 | **p95** | Max | Dry at death |
  |---|---|---|---|---|---|---|
  | Rifle · 4 magazines | 384 | 38 | 86 | **130** | 150 | 3.9 % |
  | DMR · 5 magazines | 210 | 10 | 19 | **22** | 35 | 0 |
  | Launcher · 3 pouches | 345 | 3 | 7 | **7** | 9 | 9.6 % |

  The v2 default kit's 30 + 150 rifle rounds (LR-D10) cover the rifle's p95 of 130.
- **What it changes.** LR-D8's head multiplier is 2.15. A vest covers 11 % of hits rather than 42 %
  (§4.2), which takes most of the value out of every vest and leaves the arm guards and thigh
  guards covering more hits than the vest does; D11 (#114) is to be settled against this spread.
- **Not taken:** the counter in rounds with people (D1's second half) — there were none; anything on
  a listen host or a dedicated server. The hit logs are not committed; `python3
  docs/loadout-v2/lr0_spread.py build/lr0` reads them, and its output for these rounds is
  [`loadout-v2/lr0-result.md`](loadout-v2/lr0-result.md).

### 11.2 LR1 — result (#113–#118)

**Done: the rules are engine-free and pinned by `dotnet test`** (4,397 tests pass; LR1 adds 257).
Nothing in the game reads them yet: the record, the requests, the spawn and live shooting move
across in LR2–LR5.

| Issue | Built | Pinned |
|---|---|---|
| #113 | `PrimaryBuild`, `PrimaryParts` (`Plan` holds §4.1's table), `PrimaryStats` | The default build equals `rifle.tres` field for field (read from the file); T1–T3 to 0.005; every invalid combination refused by `Check` and trimmed by `Sanitize` (20 000 hostile builds); each stat monotonic along each part. |
| #114 | `HitRegion`, `HitRegions.Of` (§4.2's bone bands), `ArmourSet`, `BodyArmour.Absorb` by region with penetration, `HitsToKill` per region, `ExpectedHitsToKill` | Bands per pose and arms at 0°, 90°, 180°; T4–T6 (the 5.56 row is LOADOUT §4.3's); T7 to 0.01 — computed exactly rather than sampled, the default kit 4.954. |
| #115 | `Rig`, `RigItem`, `LoadoutSelection`'s build, helmet, modules and rig; `Loadout.WeightKg` v2, `PrimaryReserve`, `PistolReserve`, `DefaultKit` | The item rules with a fault for each; `Convert` (in place, to a drum with a count, to a pump); T8 to 0.005 kg; the default kit exactly 1.0; 26.2 kg on the floor; the consumption order. |
| #116 | `Recoil`, `RecoilStats`, the kick in `WeaponState`, `FireDirection` with kick and cones, select fire (LR-D26) | T11; the tenth round 2.7° (1.41 m at 30 m); the 8-tick wait; bit-identical repeats; units unchanged. |
| #117 | `FireMode.Pump`, the shell-by-shell reload (`WeaponAction.ReloadShell`), `Buckshot.Expand` | 80 / 40 rpm; shells, interruption, an empty reserve, the tube's cap; T10 exactly. |
| #118 | `LoadoutEditor`, `EditorCatalog` | Each action's enabled state; each mode's action; the mode on reach, death, side change and round end; drag targets per slot; a valid kit after every edit over 40 random runs of 400. |

Where LR1 departs from the issues as written, after the sign-off:

- **No bipod** (D4): no field, and no ×0.4.
- **No cummerbund penalty** (D13): placement changes nothing but which slot the HUD shows spent.
- **Bands from the bones** (D9), not capsule fractions; head × 2.15 (LR0).
- **`LoadoutDraft` stays**, marked superseded: `LoadoutPanel` draws it and sends v1 requests, so
  it goes with the panel when the screen replaces it (#126).
- **Choices the plan left open**, each in one place to change: the eight-step yaw patterns
  (`PrimaryParts.Plan`); a pump has no aimed cone of its own, so its pattern is its spread
  aimed; a pistol grip's magnification is 1 (D42 decides whether it can aim, #123); a shot's
  pattern step is its index in the life, not in the burst.

### 11.3 LR2 — result (#119)

**Done: the receivers, their rounds and the parts table are catalog resources** (D27–D30 at their
defaults, (a) each).

- **Receivers are catalog weapons.** The 5.56 is the rifle, id 3, whose file gains the receiver's
  fields; .300, .308, .50, 12 ga and 2-bore HESH are appended as ids 21–25
  (`Weapons/rifle_300`, `rifle_308`, `rifle_50`, `pump_12ga`, `pump_hesh`). A receiver's file carries
  its own numbers — kick, recovery, yaw pattern, receiver and standard-barrel weight, magazine or tube
  capacities and their weights, the pump's carrier, the aim time it adds — and its round carries the
  damage, penetration, muzzle velocity and blast (`WeaponDefinition.ToReceiverPart`). The rest of the
  file, its weapon numbers, is its **reference build**'s: standard barrel, telescoping stock, reflex,
  standard magazine for a rifle; standard barrel, full stock, full tube for a pump
  (`WeaponCatalog.ReferenceBuild`). So a demo, a unit or an old request naming the id gets the gun the
  build is, and `WeaponCatalog.ReferenceMismatch` checks it for every receiver at every load — for the
  5.56, "the default build's stats from the catalog equal `rifle.tres`". `RifleReceivers` and
  `PumpReceivers` map a build's receiver byte to its id, protocol tables as `LargeWeapons` was.
- **Rounds.** `ProjectileDefinition.Penetration`, default 1.0, carried to `ProjectileStats`. Every
  older round's file is unchanged, so the units' LMG (`rifle_556`) and marksman (`dmr_762`) meet armour
  as before. New: `rifle_300` (1.5), `rifle_308` (3.0, `dmr_762`'s ballistics), `rifle_50` (5.0),
  `buckshot_12` (0), `hesh_2bore` (150 direct, 80 over 3 m, drawn as the launcher's blast).
- **Parts.** `Weapons/primary/parts.tres` (`PrimaryPartsDefinition` of `PrimaryPartDefinition`s): the
  barrels, stocks, optics and shared numbers. `WeaponCatalog.Parts` is built from it and the receivers;
  a missing file or receiver is an error and the plan's table stands in.
- **Catalog.** `StatsOf` and `CarryFor` take a build; `ReceiverOf`, `PlatformOf`. The DMR (2) and the
  launcher (4) leave the panel's primaries and keep their ids.
- **Verified.** `PrimaryCatalogTests`: each receiver's and the parts file's numbers against the plan's
  table, each receiver its reference build, the build tables from the files, no older round naming a
  penetration. `scripts/primary-catalog-checks.sh`: a headless listen boot loads all 26 weapons and the
  parts, 36 of 36 facts, no error logged. Sound and flyby kinds for the new receivers are placeholders
  (.300 the rifle's, .308 and 12 ga the DMR's, .50 the heavy gun's, HESH the launcher's) until LR8.

### 11.4 LR3 — result (#120)

**Done: the game wears v2 kits; the record is v3, the kit requests carry the whole kit, a shot its
barrel, and demos are version 8** (D31–D34 at their defaults, (a) each).

- **Record v3, 42 B**, as §10.1 (`KitFlags`, `WeaponFlags`, `SnapshotCodec`), with two choices the
  table left open: the build word's bit 11 is the build's start mode, so the record says the whole kit
  (byte 28's mode bit is the primary's mode now); and a module's points are a level of **sevenths**,
  not eighths — three bits cannot say both none and full eighths — exact at none and at full and within
  a seventh between.
- **Kit requests.** `ClientSelectLoadout` and `ClientLockerLoadout` carry six bytes (`KitCodec`: the
  build with its platform, the armour tiers, the rig), decoded as asked. One validator,
  `Loadout.Check`: `bad_build` (8), `rig_full` (9) or `invalid`, refused before anything about the
  asker, as an invalid kit was.
- **`ProjectileSpawn`, 24 B.** The build byte: barrel 2 bits (0 for a shot that is not a build's, else
  the barrel's index plus one), pellet pattern 1, reserved 5. Every peer flies a build's round at its
  barrel's speed (`PrimaryParts.MuzzleVelocityFactor`). The pattern flag is carried; pellets are LR5's.
- **Demo format 8**; version 7 is refused, saying why.
- **The kit worn.** `PlayerCombat` holds a v2 kit: the large slot steps the build's weapon and sights
  (`Primary`), the pistol's ammunition is finite (LR-D14), a life's grenades are its rig's (up to four),
  the armour is a set. Until LR4 gives hits regions, every hit wears the vest by today's rule. A kit
  taken at a locker refits by LR-D22: the same receiver and magazine keep their rounds, a piece of armour
  kept keeps its points. `PlayerManager` scales the walk by the v2 weight against 11.2 kg, and journal
  playback by the v3 record's kit.
- **The old kit form, worn as builds** (§9's mapping, needed now rather than at LR9): the console's
  `loadout`, the agent's old `loadout` form, the bots' role kits and the old panel ask in it, and
  `WeaponCatalog.FromV1` wears the rifle as the default build, the DMR as the marksman build and the
  launcher as the HESH pump, with the default kit's standard helmet and two pistol magazines. The old
  default kit is exactly the new one. The panel weighs what it asks for as worn. The bots' marksman
  role carries the marksman build and the anti-armour role the HESH pump; the locker runner asks for
  the HESH pump.
- **The agent's v2 kit form (§9), early.** `weight_speed_v2.json` needs kits the old form cannot say —
  no helmet, no pistol magazines, a .308 with modules — so the `loadout`, `attach` and `spawn` ops and
  the harness accept `{"build", "armour", "rig"}` beside the old form, and every echoed kit carries
  `kit_v2` beside `kit`. The observation is unchanged (obs-4), but for the pistol's `weapon.reserve`,
  which is finite now.
- **Verified.** `dotnet test`: every field of the record at its limits (two drums' 400 rounds, the
  pistol's 120, the heavy vest's 100 and helmet's 60, a rig's four grenades), every valid build in the
  record and in a request, 20 000 hostile records and 50 000 hostile requests; the refusals; the old
  form's mapping; the refit. `weight_speed_v2.json`: stripped, default and juggernaut sprint
  1.12–1.123 : 1.00 : 0.698–0.700 (2.0, 11.2 and 33.8 kg). `scripts/loadout-wire-checks.sh`: a listen
  host and a client behind 80 ms of jitter; the client asks for a kit no old form could say by the
  widened request, and over a minute of play — drum bursts and reloads, the pistol emptied and reloaded
  from its magazines, a grenade, walking and sprinting — host and client agree on both reserves, the
  grenades, the magazine, the kit's and the body's speed scale, the rig and the build at every one of
  3,692 input ticks both logged (the server discarded 94 late frames); the minute is a version-8 demo,
  a version-7 copy of it is refused, and playback walks the client at its kit's speed at every tick.
  In an earlier run, under heavier load, two runs of 11 ticks differed: a respawn the client is told of
  a round trip late, and one pistol reload the client predicted on a frame the server did not get in
  time, both corrected by the next record; the check allows a run of up to half a second.
- **The scenarios.** All 70 run on this branch and, where one failed, on the commit before LR2
  (`1e8d82a`). 60 pass. Three changed because of LR3 and are migrated: `armour_small_arms.json` (its
  grenadier carries the HESH pump, id 25, re-aimed for 150 m/s), `no_primary_pistol.json` (the pistol's
  spares are the rig's two magazines, not unlimited) and `technical_wreck_ejects.json` (four HESH
  rounds wreck the technical, so the grenadier fires four and its riders get out alive; it failed
  before LR3 as well). The other ten fail, or error, on `1e8d82a` too, on the same assertions:
  `locker_launcher_vs_tank`, `locker_resupply`, `locker_resupply_under_fire` and
  `htn_locker_runner_kit` stand where the weapon locker no longer is (it is at (−79.5, 91.4) on
  `Test.tscn`); `htn_commander_trains` asks for a sniper tower on ground too steep for one;
  `htn_squad_retreats`, `htn_strategist_digs_in`, `tactics_move_to_node`, `operative_covering_fire`
  and `vehicle_4x4_small_arms` miss their thresholds on both. The launcher's own claims in the locker
  scenarios are LR5's to migrate once they stand at the locker.
- **The engine checks.** All pass on this branch but for two processes that segfault at exit after
  every fact holds: `crew-vehicle-checks.sh net`'s driver (21 of 21; on `1e8d82a` it crashes the same
  way and fails five facts besides) and `level-editor-checks.sh`'s `ground, slab` (2 of 2).
  `heli-net` failed once while the scenario suite shared the machine and passed when run again.
- **Not in LR3.** The locker's resupply still gives primary rounds, grenades and vest points only —
  pistol magazines and the other armour pieces are #125's (D47, D48); regions, penetration and kick in
  play are LR4's, pellets and HESH's own scenarios LR5's, the screen LR6's, role builds proper and obs-5
  LR9's.

### 11.5 LR4 — result (#121–#123)

**Done: hits have regions and rounds penetrate in server damage; the build kicks and fires through
its cones in live shooting, predicted exactly; optics come from the build** (D35–D42 at their
defaults, (a) each).

- **Regions and penetration (#121).** `CombatManager.Damage` takes the region and the round's
  penetration. A round's contact reads `HitRegions.Of` from the capsule it struck and the body's
  origin, facing and pose that tick — an explosive's contact too (D37); a swing (D35), a blast
  (D36), a wreck's ejection and the kill plane are the torso at penetration 1, which is today's
  vest rule exactly. The piece over the region takes its share (`BodyArmour.Absorb` by region).
  The `damage` record gains `region` (0 head … 5 legs; −1 for a unit or a structure) and
  `penetration`, an event's seventh and eighth slots (`AgentEvent.D`, `W`); `absorbed` is out of the
  hit as the region multiplied it. The hurt feedback and a client's "hit" read every piece
  (`ArmourSet.Points`, `ArmourSet.PointsLost`), not the vest alone.
- **Kick and cones (#122).** The server, the owning client and a seated passenger step the large
  slot with the build's `RecoilStats` and fire along `PlayerCombat.ShotDirection` — the aim, the
  kick before the shot, the cone for how far the sights are up. The pistol, the hammer, mounted
  guns and units step with `RecoilStats.None` and fire as before. The camera draws the kick
  (`AimZoom`, D40): the view, not the look the input sends, so pulling down is what brings it back.
  `fire_mode` (`B`, bit 13 of the frame) moves the selector (`WeaponAction.SwitchMode`, predicted as
  a reload is); agents name it `fire_mode`. The issue's 0.3 s cummerbund penalty is D13's: none, a
  reload takes the build's time from any slot, which LR1 pins. The barrel on the spawn record is LR3's.
- **Optics (#123).** `AimStats.Sight`: irons for the iron and reflex sights, which raise the
  viewmodel as the rifle does; `Ring` for the medium optic (`Scripts/Ui/SightRing.cs`, a reticle
  ring over a view that is not blacked out, D41), flagged on the parts file (`SightPicture`);
  `Scope` for the sniper (today's `ScopeOverlay`); `Unsighted` for a pistol-grip pump (D42): aiming
  braces it — the cone narrows over the aim time — but nothing magnifies, the viewmodel stays at the
  hip and the hip reticle stays up. The marksman build aims at 4× through the scope in 0.39 s.
- **Verified.** `dotnet test`: 4,493 pass, 24 more than LR3's 4,469, the locker's resupply cases
  rewritten for the rig (§11.6). Each scenario on seeds 6 and 7:

  | Claim | Where | Measured |
  |---|---|---|
  | A still seat shot at chest, head and legs takes each in its region; the head × 2.15 | `armour_regions.json` | regions 2, 0, 5; 20, 43, 20 health; nothing absorbed |
  | Full medium vests take 18 of a .308's 60 and 10 of a 5.56's 20 | `penetration_vs_vest.json` | 18 / 42 at penetration 3; 10 / 10 at penetration 1 |
  | The battle rifle: one round held in semi; a round every 30 ticks after `fire_mode` | `select_fire.json` | 1 round in 2 s held; 4 in 2 s held in auto |
  | Ten rounds of the default build held at a wall 30 m away climb 1.3–1.5 m | `scripts/kick-checks.sh`, host | 1.412 m, 0.03 m across; every impact at or above the last |
  | Server and client put shots in the same direction on a lossy link (D39: ≤ 1 % keeps kick off the record) | `scripts/kick-checks.sh`, client behind 40 ± 10 ms, 2 % of datagrams dropped each way | 180 of 180 rounds adopted; 0 in a different direction |

  The climb is an engine check rather than `recoil_climb.json`: the agent stream carries no impact
  point. The host holds the default build on the map's west wall through a `HitPublished` hook
  (nothing in the game listens). The client compares each predicted shot's direction with the
  server's spawn of it (`PredictionDirections`, likewise), after putting the predicted one through
  the two 16-bit angles the spawn record carries a direction in: compared raw, 164 of 180 differed by
  up to 0.0029°, which is the record's quantization and not the kick. D39 (a) stands; the record
  stays 42 B.

### 11.6 LR5 — result (#124, #125)

**Done: the pump fires pellets and HESH in play; the weapon locker resupplies per rig item and
per armour piece** (D43–D48 at their defaults, (a) each).

- **Pellets (#124).** A 12 ga shot is one spawn record with the pattern flag. `ProjectileSim.SpawnPattern`
  takes nine ids in a row and expands the fixed pattern (`Buckshot.Expand`) at the barrel's
  half-angle, which every peer reads off the record's barrel (`PrimaryParts.PatternRadians`); a
  client expands the same nine from the record, the owning client predicts them and adopts them in
  order, and each pellet resolves and reports its own hit. Pellets are bullets (D46): penetration 0,
  nothing to tanks, pillboxes or towers.
- **HESH** is LR2's explosive round, so it hurts tanks, pillboxes and towers by the explosive path
  the 40 mm took; its contact takes the region (D37). The shell-by-shell reload is LR1's `FireMode.Pump`,
  which the owning client predicts by the same step.
- **The locker (#125).** The validator (`bad_build`, `rig_full`) and the refit (LR-D22) are LR3's.
  The resupply is per rig item now (`LockerSupply.Step` over `KitState`: the primary's and the
  pistol's spare rounds, the grenades and every armour piece): a magazine or shell carrier every
  0.5 s, a drum every 1.0 s, a pistol magazine every 0.5 s, a grenade every 1 s, and armour at 30
  points a second a piece at a time — vest, helmet, neck, groin, arms, legs — a handful that fills
  one going on into the next (D48); nothing inside the 3 s lockout. The `resupply` record gains
  `pistol`, and the prompt names what is filling, in the order it fills it
  (`LockerSupply.Filling`: `resupplying — magazines 3/5 · grenades 2/3 · vest 40/60`).
  `LockerSupplyTests` cover the pace per item, the armour's order, the lockout and never filling past
  the kit.
- **The locker's scenarios stand at the locker.** It is inside the bunker on `Test.tscn`, at
  (−79.5, 91.4), racks facing −Z, on a floor 0.81 m up; the bunker's one low opening faces 307°–325°
  (from +Z towards +X) from the racks, at 1.1–4.9 m. `locker_launcher_vs_tank.json` fires HESH
  through it at a tank 42 m out along 310°, beyond the tank's 38 m reach and turned along the north
  wall; `locker_kit_refused.json` and `locker_resupply.json` keep their seats 3 m from the racks.
- **Verified**, each scenario on its seeds:

  | Claim | Where | Measured |
  |---|---|---|
  | The standard 12 ga at 10, 20, 30 m: 9, 5, 3 `damage` records a shot | `pump_pattern.json` | 9, 5, 3; at 20 and 30 m the top pellet is a head hit (25.8), at 20 m the side ones arms |
  | A pull during the shell-by-shell reload ends it after the shell going in | `pump_reload_interrupted.json` | tube 4 → 6 (not 8), the next pull fires: 5; reserve 24 → 22 |
  | HESH kills a tank; the 12 ga never damages one | `hesh_vs_tank.json` | the tank lost in 5 hits; 0 records from the 12 ga seat |
  | The old form's launcher at the locker is the HESH pump, and it hurts a tank | `locker_launcher_vs_tank.json` | kit primary 25, 3 carriers; 5 hits, the tank lost |
  | Asked 3 m out, refused `not_at_locker`; the rifle fights on | `locker_kit_refused.json` | refused once; ≥ 5 rifle hits on the sandbags |
  | Spent magazines and grenades come back per item within 3 s of walking up | `locker_resupply.json` | 2 × 30 rounds, 3 grenades, no pistol rounds or armour, 4 records |
  | A whole kit with a new build and a full rig is taken; five grenades are refused `rig_full` | `locker_kit_v2.json` | applied: the .308 (22), 6 magazines, 2 grenades, a light vest, 20 + 120 rounds; then refused `rig_full` |

- **The scenarios.** All 77 run on this branch, two runners at a time, each on its seeds; where one
  failed it was run again on the commit before LR4 (`3471851`). **70 pass.**
  - *Changed by LR4, and migrated* (D38: a change recorded with its reason). Five held the trigger
    from the hip at their target, and with the kick (LR-D16) and the 1.5° hip cone (LR-D17) stopped
    landing what they claim on: `magazines_run_dry` (2 of 30 rounds on the sandbags), `sandbag_absorbs`
    (2 hits), `rifle_lethality` (no kill at 100 m), `technical_wreck_ejects` (3 HESH hits of 4),
    `vehicle_passenger_fires` (2 hits of 3). Their scripts now raise the sights and fire single rounds
    or short bursts that let the kick come back (`aimed_single_rounds`, `crouch_aimed_bursts` — aimed
    0.025 rad low so a burst's third round stays on the sandbags — `hesh_four_rounds_aimed`,
    `passenger_aimed_bursts`); each passes with its old script on `3471851` and with its new one
    here. `armour_vs_rifleman` claimed a single vest's numbers: with regions its "bare" seat's old-form
    kit wears the default kit's helmet, and a vest sees only torso hits; it now compares no armour
    (4–5 rifle hits, nothing absorbed) with heavy armour on every region (8–10 hits, 99–105 points;
    claimed 6–10 hits since [`ENGAGEMENT.md`](ENGAGEMENT.md) E8, over 12 seeds a setting).
  - *Fail on `3471851` too* — six on the same assertions: `htn_commander_trains` (a sniper tower on
    ground too steep), `htn_locker_runner_kit` (no kit: it walks to where the locker was),
    `htn_strategist_digs_in`, `tactics_move_to_node`, `operative_covering_fire` and
    `vehicle_4x4_small_arms` (58 hull hits of 60, units' rounds, which LR4 leaves alone).
    `locker_resupply_under_fire` stands where the locker was, as on `3471851`, and here also its
    infantry kills the seat through regions and its medium vest is rarely hit; it is not migrated —
    its claim needs a seat at the locker inside the bunker that survives a rifleman outside the door.
    Tried after LR10 (§11.12) and not found: the locker stands on the axis of the pillbox's doorway
    (local +X, 8.4 m in; the opening 3.2 m wide from the floor up), so a rifleman 25 m out along it
    sees the whole body, and it killed a seat at the racks with five or six hits, mostly to the legs,
    on all eight seeds before the seat fired more than two rounds. Behind a spawned sandbag wall 2 or
    3 m towards the door, standing exposed head, neck, torso and arms as intended, but the 5.56 and
    the marksman build both lost the duel on six of eight seeds; crouched behind it, head hits went
    on and the rifleman's grenades killed the seat on five of eight. The lockout it claims stays
    pinned by `LockerSupplyTests` and the pacing by `locker_resupply.json`.
  - `htn_squad_retreats`, which LR3 found failing on both, passes here.

### 11.7 LR6 — result (#126–#130)

**Done: one loadout screen, in three modes and three tabs, from every entry; the saved kit and
presets in `user://loadouts.cfg`** (D49–D61 at their defaults, (a) each).

- **The screen (#126).** `Scripts/Ui/LoadoutScreen.cs` draws `LoadoutEditor` and does what it says;
  `LoadoutPanel` and `LoadoutDraft` are gone. The header: the mode, the tabs (Kit, Primary, Presets),
  on the Primary tab the platform switch and the build picker (§4.1's named builds), the preset the
  kit came from (`PRESET Rifleman · edited`), Save as… and Close. The footer: the load as a bar
  stacked by weapons, ammunition and armour with the default kit (11.2 kg) and the speed floor
  (26.2 kg) marked, the speed with walk and sprint and whether a slide is possible, the ammunition,
  the footer's message, and the mode's action. Entries: the main menu's **Loadout** (saved kit), the
  pause menu's Loadout row, the `loadout` action on `L` (D49) and the death screen's `E` (next spawn),
  the locker's `E` (take now) — and any entry within a locker's reach is take-now. While open it holds
  `InputFocus.Menu` and the pointer and pauses nothing (D50); Escape and `L` close it. It lays out in
  three columns at 1600 × 900 and over, two at 1280 × 720 with the Kit tab scrolling (D52), and
  scales down to fit a smaller window. Every key is the editor's (`ActionOf`, D55), which gained
  `H`/`V`/`N`/`A`/`G`/`T` for the armour, `R`/`X` for the default and empty rig, and the Presets tab's
  arrows, Space, `S`, `F2` and Del.
- **The Kit tab (#127).** `ArmourDoll` (a chip and a leader line per piece; segments for the helmet
  and the vest, toggles for the modules; class colours; the coverage line, D54), `WeaponCard` (the
  build drawn from its parts, the pistol and its spares, hits to kill against the four rifle rounds
  beside no armour's, D53 (a)), `RigView`, and `LoadoutFooter`.
- **The rig (#128).** `RigView`: the ten slots on the carrier, the tray (a card greys out at four
  grenades, at two drums, with no primary), Godot's drag and drop — every slot lit green or refused
  red with its reason, a drum targeting a chest pair as one, a drop on a full slot swapping its item
  back to the tray, the footer previewing the drop (`LoadoutEditor.HoverPlace`, `HoverMove`) — right
  click and Del, the arrows and `1`/`2`/`3`, and the quick fills (D56). A click on a tray card puts one
  in the focused slot.
- **The bench (#129).** `PrimaryBench` and `BuildDrawing`, a port of `mockups/art.js` drawn in code
  (D57 (b): 2D until #132 / #133; since LR8 the models, §11.12): the parts with chips and leader lines, the picker of option cards
  (the figures each option changes; a refused one badged with its reason, `short tube only`),
  hovering previewing it in the stats and the footer, and the stats column against the kit as opened
  (D58) with the drop curve from `Ballistics.Step` against the 5.56 default and torso hits to kill by
  vest — or, for the pump, the tube's shells, the pattern panel at 10, 20 and 30 m and the other
  receiver's card. The figures are `KitReadouts` (engine-free, `KitReadoutsTests`).
- **Presets (#130).** `LoadoutStore` (engine-free): the file is a `ConfigFile` whose kits are the agent
  API's v2 kit JSON (§9), so a kit names its parts rather than their bytes. A missing file is the
  defaults; a corrupt one or another version is the defaults with a log line; a kit that does not read
  is the default kit with a line; one that reads but no longer fits is trimmed and the line says what
  changed (D61). New files start with four presets: the Kit tab mockup's rifleman, and §4.4's
  marksman, breacher and anti-armour kits (D59). `LoadoutLibrary` reads and writes it (or
  `GDPYR_LOADOUTS`'s file). Save (saved kit), Save for next spawn and a kit taken at a locker all keep
  the kit as the current one; joining a side sends it first (`RequestTeam` → `RequestLoadout`, D60) for
  a session the menu started — a command line that named a mode is the harness's road and spawns the
  default kit, as it always has.
- **Where this departs from the issues as written:**
  - *Hits to kill* read **5.6 / 4.3 / 1.8 / 1.0** for the mockup's kit, not 6.7 / 5.2 / 2.1 / 1.0: the
    mockup was drawn over the plan's assumed spread with the head × 2.5; the screen reads the rule the
    server applies, over LR0's measured spread with × 2.15 (§4.2's row: 5.61, 4.33, 1.83, 1.00). The
    coverage line likewise reads 40 % (head, neck, torso, groin measured), not 58 %.
  - *The battle rifle* reads **120 rpm**, not 180: LR-D26 put the .308 at the DMR's rate in both modes.
    Its other figures are the issue's.
  - *The cummerbund's +0.3 s* is not drawn anywhere: D13 took the penalty out, so the rig's hint gives
    the reload time from any slot.
  - *No bipod chip* (D4).
- **Verified.** `dotnet test`: 4,505 pass — `KitReadoutsTests` (the mockup kit's 17.7 kg, 87 %,
  4.4 / 7.0 m/s and its stacked parts 5.6 / 3.3 / 8.8 kg; the battle rifle's figures and its 1.37 m at
  200 m from `rifle_308.tres`; the 12 ga's 9 / 5 / 3 and every barrel's row of §4.6; §4.2's torso
  table; the HUD's thresholds and rig strip), `LoadoutStoreTests` (round trips, corrupt and older
  files, trimmed kits, names) and `LoadoutEditorScreenTests` (every new key, presets, drag previews,
  the tray). `scripts/loadout-screen-checks.sh` drives the screen in a 1280 × 720 window by keys and
  mouse (a headless window is 64 × 64 and never sees the pointer enter, so it runs on a display or
  xvfb):

  | Claim | Phase | Measured |
  |---|---|---|
  | A corrupt `loadouts.cfg` does not block start-up | menu | the menu up; one log line; the default kit |
  | The main menu's Loadout opens the saved kit; two columns at 1280 × 720 | menu | `SAVED KIT`, `SAVE`; layout 1280 wide |
  | The mockup's kit by keys and again by mouse reads 17.7 kg, 87 %, 4.4 / 7.0 m/s | menu | both; hits to kill 5.6 / 4.3 / 1.8 / 1.0 |
  | The rig's three states: a magazine, a drum, a swap | menu | W3 previews 17.7 → 18.2 kg, 87 → 86 %; a drum over W2 refused `drums go in chest pairs`, over C4 takes C3+C4; a pistol magazine on W1's magazine swaps it to the tray |
  | A build change says what it removed | menu | `1 magazine removed: drums go in chest pairs` |
  | The battle rifle's figures | menu | 60, 3.0, 120 rpm, 1.60°, 400 m/s, 0.26 s, 2.76 s, 20, 5.20 kg; 1.37 m at 200 m |
  | Every rifle and pump option by keys and by mouse | menu | 6 rifle and 4 pump parts, every option fitted each way |
  | The 12 ga pattern; a hovered option previews | menu | 9 / 5 / 3; the long barrel `→ 216 m/s`, nothing fitted |
  | A refused combination says why | menu | the compact barrel's full tube: `short tube only`, not fitted on a click |
  | Presets kept, renamed, saved as; the file | menu | `S`, `F2` and typing, Save as… by mouse; `ConfigFile` reads the file |
  | Presets survive a restart; the first spawn after joining wears the menu's kit | restart | a new process: no notes, the names kept; Practice offline, the ground force, the rifleman kit |
  | `L`, the pause menu's row, the death screen's `E`, the locker's `E` | listen | next spawn, next spawn (unpaused), next spawn, take now |
  | Escape closes the screen, not the game; input held, nothing paused | listen | as claimed |
  | Out of reach and back with the screen open | listen | next spawn, then take now, the edit kept both ways |
  | Take-now applies and closes; a refusal stays with its reason | listen | taken; then `refused (too_soon): one kit a quarter-second; take it again`, open |
  | Death closes take-now, not next-spawn; a side change closes it | listen | as claimed |
  | §9's LR6 scenarios on this branch | `weight_speed_v2.json`, `locker_kit_v2.json` | both pass on their two seeds: sprint ratios 1.12–1.123 : 1 : 0.70; the whole kit applied, five grenades refused `rig_full` |

### 11.8 LR7 — result (#131)

**Done: the HUD draws the kit** (D62, D63 at their defaults, (a) each).

- **The armour doll** (`HudArmourPanel`, bottom left) replaces `HP 100   vest 60   grenades 3`: the
  figure's regions in the piece's class colour at two thirds or more, amber under, red under a third,
  outlined at 0 and dark with no piece (`KitReadouts.Gauge`); HP with its bar; each piece's points.
- **The ammunition corner** (`HudAmmoPanel`, bottom right): the weapon in the hands (`5.56 · RIFLE`),
  its fire mode and optic, magazine / spare; the rig strip, the ten slots as they sit, spent ones
  hollow in consumption order (`Rig.Spent` over `ceil(reserve / per item)`, D17); the pistol's rounds and
  the grenades.
- **Prompts.** A reload names the slot its spare comes from (`reloading · from the chest, C2`; no time
  added, D13); the resupply line names the items it fills (LR5's `LockerSupply.Filling`); the load line
  `load 17.7 kg · 87 %` sits over the doll with the score.
- **The debug HUD's kit row**: players by platform and by vest, the mean load; on the authority the
  kits taken and the items resupplied.
- **Verified** (`scripts/loadout-screen-checks.sh`):

  | Claim | Phase | Measured |
  |---|---|---|
  | The mockup's state reads as drawn: HP 72, vest 38/60, groin 9/20, one chest magazine spent, one grenade thrown | listen | helmet and neck full, vest and groin amber, arms and legs dark, HP 72; C1 and W4 hollow; `5.56 · RIFLE [AUTO REFLEX] 30 / 90`; `load 17.7 kg · 87 %` |
  | Two torso hits take the vest under a third | listen | 18/60, red |
  | The reload and resupply prompts | listen | `reloading · from the chest, C2`; `resupplying — magazines 3/4 · vest 21/60 · groin plate 9/20` |
  | The debug HUD's kit row | listen | `1 rifle 0 pump 0 no primary · vests … · mean load 17.7 kg`; kits taken, items resupplied |
  | The doll updates within one snapshot of a hit | hudnet (host and client, headless) | six hits on the client's heavy vest: each on its doll from the snapshot 2 ticks after the hit (a snapshot every 2), 49–51 ms wall clock |

### 11.9 LR8 — result (#132–#134)

**Done: the rifle and the pump are built from modelled parts, held in the hands by a rig per receiver;
every other player's body wears its armour, its rig and its build** (D64–D67 at their defaults, (a)
each). docs/VIEWMODELS.md §8 has the models, the rigs and how a build is put together.

- **The rifle (#132).** `tools/blender/rifle.py` (with `tools/blender/weaponkit.py`, the helpers it
  shares with the pump's) builds every part as its own mesh with its sockets — 4 receivers, 3 barrels
  a receiver, 3 stocks, 4 optics and the iron sight's post, 3 magazines a receiver; no bipod (D4) —
  into `Models/Weapons/rifle/rifle_parts.glb`, and a rig per receiver (`rifle_<r>_fp.glb`: the arms,
  the `Weapon` and `Magazine` bones, `idle`, `fire`, `reload`, and `aim_<optic>`/`aim_fire_<optic>` for
  each optic). `Scripts/Sim/WeaponModel.cs` (engine-free) names a build's parts and the sockets they
  plug into; `Scripts/Fps/WeaponAssembly.cs` puts them together and hangs them on the rig's bones;
  `WeaponInit` draws the large slot's build so, one viewmodel per build held, and the receiver's mesh
  only if the models do not load. Low-poly and flat-shaded (D64 (a)).
- **The pump (#133).** `tools/blender/pump.py`: both receivers (the 2-bore's bore 33.7 mm, 1.8 × the
  12 ga's, D65 (a)), 3 barrels, 2 tubes, a forend and a shell a receiver, 2 stocks, into
  `Models/Weapons/pump/pump_parts.glb`, and a rig per receiver (`pump_<r>_fp.glb`: `Forend` and
  `Shell` bones; `idle`, `cycle`, `reload` — one shell —, `aim`, `aim_cycle`). It replaces the
  launcher's viewmodel as the second core primary. A tube hangs off a ring on the barrel, and the
  compact barrel has no ring for the full tube, so that build has no assembly, as the rules give it
  none. `ViewmodelAnimation` places the cycle from the shot's tick to `NextFireTick` and the reload a
  shell at a time from `ReloadEndTick` (D65 (a)): no state the engine keeps.
- **The body (#134).** `HumanoidRig.Wear` draws a `BodyKit` (`Scripts/Sim/BodyKit.cs`, engine-free:
  each piece's protection class, each pouch's item, the build as its model): the helmet (standard or
  heavy), the vest by tier, the neck collar, the arm guards, the groin plate and the thigh guards as
  greybox pieces in their classes' colours (D67 (a), the doll's colours) on the bones they cover; the
  rig's pouches, C1–C4 across the chest and W1–W6 round the cummerbund (W1–W3 the left), each with its
  item — a drum once across its pair, a pump's spares as shell carriers; and the build's parts in the
  right hand while the large slot is up, slung across the back otherwise. From the kit on the
  authority and from the v3 record on a client and in a demo (`PlayerManager.ApplyPlaybackSnapshot`),
  for every player (D66 (a)). It replaces the vest band (LOADOUT §7.5).
- **Loading ahead.** The first body reads both parts scenes and the viewmodel requests every receiver's
  rig on a loader thread when it is readied: reading a rig on the frame a locker hands over a new
  receiver stalled a listen host for about 0.4 s, which the record showed as 20–27 ticks between a
  kit change and the snapshot carrying it.
- **Verified.** `dotnet test`: 4,526 pass, 21 more than LR7's 4,505 (`WeaponModelTests`,
  `BodyKitTests`, `PumpViewmodelAnimationTests`). `EscortTests.AssigningEscorts_AllocatesNothing` and
  `ContactMemoryTests.ObservingAndAgeing_AllocateNothing` fail now and then on a loaded machine; the
  first does so on `8fab534` as well (1 run in 6). The engine checks, Godot 4.6 .NET, outputs in
  `docs/baselines/{rifle,pump}-model-checks.txt` and `body-kit-checks.txt`:

  | Claim | Where | Measured |
  |---|---|---|
  | Every rifle build the rules accept assembles without a missing part or socket | `scripts/rifle-model-checks.sh` | 432 of 432 |
  | … within the triangle budget, 2,000 (D64), as `TankModelChecks` | rifle | 758–1,070 (the most: .50, marksman, telescoping, sniper, drum) |
  | Every receiver's rig: its bones and clips | rifle | 4 rigs, 39 bones, 11 of 11 clips each |
  | With the sights up, every optic's rear and front sights on the line of sight, every receiver, irons on every barrel | rifle | 24 builds, the worst 0.0000° (tolerance 0.05°) |
  | In play: the build's rig and parts, not the mesh; 55° and no shadow; fire, reload (the magazine out 0.45 m and swapped unseen), idle; the sights; a build taken at the locker drawn by its own rig | rifle | 22 of 22 facts |
  | Every pump build the rules accept assembles; the compact barrel with the full tube does not | `scripts/pump-model-checks.sh` | 20 of 20; 0 of 4 (`barrel_12ga_compact has no socket_tube_full`, likewise HESH) |
  | The cycle from `ViewmodelAnimation`, over the action's ticks; the forend back and home | pump | 45 ticks (46 drawn), 0.070 m; HESH 90 (92 drawn) |
  | The reload, one shell's clip a shell; a pull stops it after the shell in hand, the next pull cycles | pump | 2 clips for 2 shells; 6 → 7, then `cycle` |
  | A pistol grip alone is braced, not raised (D42) | pump | aim 1.00, sights' clip 0.00 |
  | A remote player's armour and rig match their kit on a listen host | `scripts/body-kit-checks.sh net` (host) | the spawn kit and three kits given as the locker gives them, each piece and pouch as the kit says; the build in the right hand |
  | A kit change reaches the body within one snapshot | net (client) | the host's three changes in the record from the snapshot 1, 2 and 1 ticks after (a snapshot every 2), on the body the same frame |
  | And in a demo | `body-kit-checks.sh playback` | 6 of 6 kits on both bodies after each change |

  Pictures: `docs/baselines/{rifle,pump}-model-{parts,builds,eye}.png` (Blender) and
  `{rifle,pump}-model-godot.png`, `body-kit-godot.png` (the game under xvfb).

  ![Three kits on three bodies: heavy armour with every module and a drum rifle; a medium vest, collar and groin plate with the HESH pump and shell carriers; light armour, arm and thigh guards with the marksman build](baselines/body-kit-godot.png)

- **Where this departs from the issues as written:**
  - *Barrels "per receiver family"* are per receiver: the .300's bore and brake differ from the 5.56's
    (the bench draws them so). Its magazines have the 5.56's shape (LR-D5) with the .300's band.
  - *Aim positions per optic* are clips, one per optic in each receiver's rig, not numbers on the
    weapon definition: the sights' line differs per optic and receiver, and a clip moves the hands with
    the weapon.
  - *The pump's stocks* share one pistol grip, so the hand holds either the same way; the full stock adds
    the butt.
  - *`Scenes/humanoid.tscn`* is unchanged: the pieces are made in `HumanoidRig`, placed from the
    mannequin's bone rests.
- **Not done:**
  - ~~The bench still draws the gun in 2D~~: done after LR10, §11.12.
  - Modelled armour pieces (D67's later half), and armour drawn worn down (§13).
  - Sounds for the reload's and the cycle's beats; the pistol's, the hammer's and the grenade's models.

### 11.10 LR9 — result (#135, #136)

**Done: bots carry their roles' builds and pull down against their kick; the agent observation is
`gdpyr-agent-obs-5`** (D68–D72 at their defaults, (a) each).

- **Role builds (#135).** `BotKitNames.RoleOf` gives each roster slot a role, two of each in six —
  rifleman, marksman, anti-armour — where the rifle, the DMR and the launcher were handed out, and
  `BotKitNames.KitFor` its kit as a v2 kit: the rifleman the default build, 4 magazines, 2 grenades,
  2 pistol magazines, a standard helmet and a light vest (13.30 kg); the marksman the marksman build,
  5 magazines, a grenade, 2 pistol magazines, a standard helmet and a neck collar (13.54 kg); anti-armour
  the HESH pump, 3 shell carriers, 2 grenades, 2 pistol magazines, a standard helmet and a medium vest
  (20.35 kg) — §4.4's rows, which print one decimal. Under `--bot-kits default`, and so for every
  legacy bot (D70 (a)), the default kit with the role's build, its spares converted where they sit:
  exactly what the old form gave them before (`BotKitsTests`). The locker runner asks for the
  anti-armour kit, for that life.
- **Recoil (#135).** `BotTraits.RecoilSkill`, 0.5 in the shipped profile: the brain aims at the target
  turned down and back by half the kick the next round leaves with (`BotBrain.Compensate`), and tests
  its trigger against that aim, so a long burst's pull-down does not stop it firing. Each round leaves
  `kick × (1 − skill)` off for every kick before it: held at 20 m, the default build's tenth round
  leaves 1.35° high, against 2.70° with no skill and 0 with all of it (`BotBrainTests`). Past 30 m an
  automatic build fires bursts of `ceil(1.5° / kick)` rounds — 5 of the default build, 6 of the drum,
  3 of the CQB carbine — counted from when the kick was last fully back, and lets go until it is back
  again (`BotBrain.BurstHolds`, `BotSituation.BurstPause`): at 40 m, bursts of 5 with a gap of at least
  the 23 ticks five kicks take to come back. The marksman fires semi and the pump has no selector, so
  neither bursts. The pilot now reads the selector's mode (`WeaponSim.ModeOf`), not the build's start,
  for whether to let go between rounds.
- **Targets and ammunition (#135).** `GroundSensor` already keyed on whether the round in the hands
  goes off, which the HESH round does: nothing to change but its comment. New: a bot whose primary
  *and* finite pistol are both empty is `AmmoBand.Spent`, and the HTN's `rearm, nothing left` runs it
  to the locker whatever is in sight and keeps it there until the kit is full or the stay is up —
  before, it stood in the fight pulling an empty trigger. `Rearm` reads the rig's counts and the
  pistol's through `LockerSupply.NeedsAnything`, as LR5 left it.
- **The debugger (#135).** The inspect panel's kit line is the build, the rig's items, the armour set
  and what is left of each: `kit .308 · marksman · standard stock · sniper · 10 · 5 mags · 1 grenade ·
  2 pistol mags · standard helmet · no vest · neck collar · rounds 10 + 50 · pistol 24 · grenades 1 ·
  helmet 30 · neck collar 20`, from six new values (`AiValueKey.KitBuild` … `ModulePoints`); the four v1
  keys keep their numbers and are no longer published.
- **obs-5 (#136).** The ground vector's kit block is the eleven floats of §9 in place of obs-4's five —
  156 floats; every offset before the block stands. The kick is the one the next round leaves with
  (the climb the camera draws), held at 1 past 5°. The extras gain the pistol's rounds and their full,
  `weapon.kick` and `weapon.kick_per_shot` in degrees, and every piece's tier, points and full
  (`self.armour.vest.points`, …), so a binary observation carries them too; the extras' grenades are
  held to the rig's four, not the old three. A JSON observation names `self.build`, as a v2 kit spells
  it, and `self.rig`, ten item names. The server, the .NET client and the Python client name
  `gdpyr-agent-obs-5` (`AgentInteropTests`).
- **The `loadout` op, events and harness (#136)** were LR3's and LR4's, and are as §9 asks: the op takes
  `{build, armour, rig}` and maps the old form (`dmr` the marksman build, `launcher` the HESH pump,
  magazines and grenades onto the default rig's layout); refusals are the validator's codes,
  `bad_build` and `rig_full` among them; `damage` carries `region` and `penetration`; a seat's `kit` and a
  step's `loadout` take the v2 form, sent as written. Old-form requests in the scenarios still apply
  (`locker_launcher_vs_tank`, `locker_kit_refused`, `no_primary_pistol` and the rest pass).
- **Verified.** `dotnet test`: 4,559 pass, 33 more than LR8's 4,526 (`BotKitsTests` rewritten,
  `BotBrainTests`' recoil and bursts, `GroundHtnTests`' spent rearm, `AgentObservationTests`' obs-5,
  `AiDebugTextTests`' kit line). `GroundCoordinatorTests.Assigning_AllocatesNothing` and
  `SquadBoardTests.OrdersAndDeaths_AllocateNothing` fail now and then on a loaded machine, on `1a0e43f`
  as here (1 run in 4 there). The engine side, Godot 4.6 .NET, headless:
  - **The scenarios.** All 77, three runners at a time, each on its seeds: **70 pass**. The seven that
    fail are §11.6's seven and fail on `1a0e43f`, the commit before LR9, on the same assertions —
    several at the same tick: `htn_commander_trains` (a sniper tower on ground too steep),
    `htn_locker_runner_kit` (no kit: it walks to where the locker was), `htn_strategist_digs_in`,
    `tactics_move_to_node`, `operative_covering_fire`, `vehicle_4x4_small_arms` (58 hull hits of 60)
    and `locker_resupply_under_fire`. Of the twelve `htn_*`, nine pass under the role kits and the three
    that fail are on that list; no scenario's claims or times were changed for LR9. The agent suite passes against obs-5.
  - **The PPO smoke run** (`scripts/train.sh`, against legacy bots): attached with 156 floats, trained
    1,200 steps over four episodes, truncated, and logged as TRAINING.md §3 describes.
  - **Bot-only rounds**, LR0's probe (`scripts/lr0-probe.sh`) on seeds 1–12 for each AI, two servers at
    a time; read by `docs/loadout-v2/lr10_measure.py`, whose output for these rounds is
    [`loadout-v2/lr10-result.md`](loadout-v2/lr10-result.md). Before LR9 is the same probe on `1a0e43f`.

    | | HTN, role kits: before LR9 | after | legacy, default kits: before LR9 | after |
    |---|---|---|---|---|
    | Rounds, ended early on tickets | 12, 11 | 12, 9 | 12, 8 | 12, 7 |
    | Minutes measured | 63.8 | 64.5 | 59.9 | 62.4 |
    | Ground tickets lost a minute | 9.22 | **8.71** | 8.96 | **7.56** |
    | … change, 90 % of 4,000 bootstrap resamples of whole rounds | | −5.6 % (−16.4 to +5.4) | | −15.6 % (−36.4 to +12.3) |
    | Default build: median · p95 rounds a life; dry | 36 · 133; 4.7 % | 30 · 108; 1.7 % | 30 · 150; 2.5 % | 28 · 145; 4.7 % |
    | Marksman build: median · p95; dry | 10 · 27; 0 | 10 · 27; 0.8 % | 8 · 29; 0 | 9 · 37; 1.0 % |
    | HESH pump: median · p95; dry | 4 · 8; 16.1 % | 4 · 8; 19.6 % | 3 · 8; 2.2 % | 3 · 9; 3.4 % |
    | Lives ended dry: all roles | 8.0 % | 8.2 % | 1.9 % | 3.4 % |

    Before LR9 the bots fired through their kick without pulling it down and held an automatic build's
    trigger at any range, in the role kits LR3 mapped from the old form (the marksman without a collar,
    anti-armour with three grenades). After it, the HTN riflemen fire fewer rounds a life — a median of
    30 against 36, a p95 of 108 against 133 — which bursts at range would; both AIs lose tickets more
    slowly, but by less than twelve rounds of each can tell from the spread between rounds, so LR9 is
    not shown to change the pace of a round. The anti-armour role's dry share was 16.1 % before LR9 too:
    its three carriers are LR3's mapping of the launcher's three pouches.

    **The legacy baseline is re-measured** (D70 (a), TRAINING.md §9): legacy bots in the default kit
    with their roles' builds, recoil they pull half of down, bursts at range and a finite pistol lose
    the ground force's tickets at 7.56 a minute. The last legacy numbers, LOADOUT L0's, were taken
    before finite ammunition, builds, regions and recoil — 12.5 deaths in a six-minute round, about 2.1
    a minute, with no round ending early — so they stand beside these only as a different game.
  - **The bots' dry share per life** (LOADOUT L7's measure): of HTN lives ended by a death, the
    rifleman's 1.7 % and the marksman's 0.8 % ended dry, the anti-armour role's **19.6 %**: its p90, p95
    and longest life are all 8 rounds, the kit's every one. Under legacy, whose anti-armour
    bots carry the default kit's five carriers (12 rounds) and never rearm, 3.4 %. L7's aim, and D73's,
    is 5 % for each role; the anti-armour kit misses it (§11.11).
- **Where this departs from the issues as written:**
  - *The role kits' pistol magazines*: two each, as `kit_model.py`'s T8 has them; the issue lists them
    for the rifleman only.
  - *The spent rearm* is beyond the issue's words ("`Rearm` works with … the finite pistol"): with the
    pistol finite, a bot with nothing left would otherwise never leave a fight it cannot shoot in.
  - *`self.armour` per piece* is flat extras (`self.armour.helmet.tier`, …) rather than a nested object:
    the extras are how the observation names its raw fields, and the binary lane can carry them.

### 11.11 LR10 — result (#137)

**Done: the built system is measured in bot-only rounds, the .50 stays at 110, and every table in §4
is marked measured or a design target. Two of D73's three thresholds are missed: the marksman build
kills 16.6 % faster than the DMR did, and the anti-armour role ends 19.6 % of its lives dry** (D73 at
its default, (a)). **Both misses are accepted as they stand (2026-11-30):** the .308's damage, the
standard helmet's class and the anti-armour kit's three carriers (D68 (a)) are unchanged.

- **The rounds** are §11.10's: twelve with the HTN bots in their role kits and twelve with legacy
  bots, `docs/loadout-v2/lr10_measure.py` over their hit logs, its output
  [`loadout-v2/lr10-result.md`](loadout-v2/lr10-result.md).
- **Rounds fired per life, by build** (nearest rank; deaths only; "dry" is a death with nothing left
  for the primary). No bot carries the carbine, the drum, the battle rifle, the anti-materiel build or
  the 12 ga, so theirs are not measured; their rows in §4 are the rules'.

  | Build · AI | Deaths | Median | p90 | **p95** | Max | Dry at death | The kit holds |
  |---|---|---|---|---|---|---|---|
  | default build · `htn` (rifleman) | 229 | 30 | 74 | **108** | 205 | 1.7 % | 30 + 120 |
  | marksman build · `htn` | 124 | 10 | 21 | **27** | 60 | 0.8 % | 10 + 50 |
  | HESH pump · `htn` (anti-armour) | 209 | 4 | 8 | **8** | 8 | **19.6 %** | 2 + 6 |
  | default build · `legacy` | 171 | 28 | 94 | **145** | 180 | 4.7 % | 30 + 150 |
  | marksman build · `legacy` | 98 | 9 | 23 | **37** | 60 | 1.0 % | 10 + 50 |
  | HESH pump · `legacy` | 203 | 3 | 7 | **9** | 12 | 3.4 % | 2 + 10 |

  An HTN life can fire more than its kit holds by rearming at the locker; a legacy one cannot. The
  default build's p95 of 108 (HTN) and 145 (legacy) are inside its 150 and 180, as LOADOUT L0 sized
  them; the marksman build's 27 and 37 inside its 60.
- **The spread** (§4.2): head 16.8 %, neck 4.3 %, torso 11.0 %, arms 14.1 %, groin 6.4 %, legs 47.4 %
  of 4,370 unit 5.56 hits, against LR0's 19.3, 3.8, 11.0, 15.6, 6.0 and 44.4 % of 4,407 — fewer heads
  and more legs than LR0's 90 % ranges. With head × 2.15 the default kit takes 4.96 expected rifle hits
  on it, inside D2's 5.0 ± 0.1, so the multiplier is not re-solved and the game keeps LR0's spread
  for the screen's figures (`HitRegions.MeasuredSpread`); T7 prints the 5.56 column on LR10's beside it.
- **Time to kill per armour kit**, on the pooled spread: expected hits, and the time they take with every
  round a hit — (hits − 1) × the build's cycle, the rules' figure (D73), not a fight's.

  | Armour | 5.56 (0.10 s) | .300 (0.117 s) | .308 (0.50 s) | .50 at 110 (1.0 s) | .50 at 95 |
  |---|---|---|---|---|---|
  | none | 4.39 · 0.34 s | 3.54 · 0.30 s | 1.83 · 0.42 s | 1.00 · 0 s | 1.79 · 0.79 s |
  | **default kit** (standard helmet) | **4.96 · 0.40 s** | 3.92 · 0.34 s | **1.83 · 0.42 s** | 1.00 · 0 s | 1.79 · 0.79 s |
  | rifleman (+ light vest) | 5.30 · 0.43 s | 4.11 · 0.36 s | 1.83 · 0.42 s | 1.00 · 0 s | 1.79 · 0.79 s |
  | marksman (+ neck collar) | 5.14 · 0.41 s | 3.92 · 0.34 s | 1.83 · 0.42 s | 1.00 · 0 s | 1.79 · 0.79 s |
  | anti-armour (+ medium vest) | 5.31 · 0.43 s | 4.24 · 0.38 s | 1.85 · 0.42 s | 1.00 · 0 s | 1.79 · 0.79 s |
  | medium vest, neck and groin | 5.66 · 0.47 s | 4.37 · 0.39 s | 1.86 · 0.43 s | 1.00 · 0 s | 1.79 · 0.79 s |
  | heavy everything | 8.57 · 0.76 s | 6.17 · 0.60 s | 2.22 · 0.61 s | 1.11 · 0.11 s | 1.79 · 0.79 s |

- **D73's thresholds**, against the game before v2 (LOADOUT §4.3: every hit alike, the rifle 5 hits on a
  kit with no vest, the DMR 2):

  | Threshold | Before v2 | Built | | |
  |---|---|---|---|---|
  | The default kit's time to kill, ±10 % | rifle 5 hits · 0.40 s | default build 4.96 · 0.396 s | −1.0 % | **met** |
  | The marksman build's against today's DMR, ±15 % | DMR 2 hits · 0.50 s | 1.83 · 0.417 s | −16.6 % | **missed; accepted** |
  | Each role's dry share, ≤ 5 % (L7) | — | rifleman 1.7 %, marksman 0.8 %, anti-armour 19.6 % | | **missed by anti-armour; accepted** |

  - *The marksman build* is faster than the DMR for the head: a .308 head hit (60 × 2.15 = 129, of
    which a standard helmet keeps 20 % of its 50 % share against penetration 3) kills, and 16.8 % of
    hits are heads, where before v2 no single DMR hit killed. To be within 15 % it needs 1.85
    expected hits on the default kit, 0.02 more than it takes. What would move it, each a decision this
    phase does not take: the .308's damage (at 51 or less a head hit through a standard helmet does not
    kill — 2.00 hits, 0 % — but the battle rifle and every vest row of §4.2 move with it), the standard
    helmet's class against the .308, or the threshold.
  - *The anti-armour role* fires every round its kit holds in 10 % or more of its lives; its p90, p95 and
    maximum are all 8. Legacy anti-armour bots, in the default kit's five carriers (12 rounds), ended
    3.4 % of their lives dry without ever rearming. Five carriers in the role kit (D68 sets three)
    would weigh 22.35 kg, a speed of 0.78 against 0.82, and fit the rig (5 + 2 + 2 of 10 slots). Not
    changed here: D68 (a) accepted three.
- **The .50 stays at 110** (D30 (a), §12's knob not turned). On the pooled spread one hit of it kills on
  every kit but heavy armour everywhere (89 %), where one .308 hit kills 16.8 % of the time. The knob has
  no middle: through every piece but a heavy vest a body hit of 100 or more kills a 100-point player in
  one, and anything less in two, so 95 is the only other setting, and at 95 a hit kills only on the head
  or neck (21.1 %) and the build takes 1.79 expected hits — at half the marksman build's rate, so 0.79 s
  to kill against the marksman build's 0.42 s on every kit, heavy armour included (0.79 against 0.61).
  At 95 the anti-materiel build would be the marksman build's worse against every kit for 5 kg more,
  3.5° of kick and five-round magazines; at 110 it buys one-hit kills with them, which is the trade §12
  names. No bot carries it, so how it plays in a fight is not measured.
- **Documents.** This file's status; the marker under every table in §4 — design target, computed and
  pinned, or measured, and where; T7's LR10 column; `kit_model.py`'s LR10 spread (`P_HIT_LR10`); README's
  player-facing paragraphs on the primary built from parts, recoil and select fire, the pump, the rig,
  armour by region, optics, resupply, weight, other players' kits and the bots; LOADOUT.md's pointer
  turned to "superseded"; NETCODE §10.6 and HTN_BOTS §5.1 on the bots' kits; AGENT_API, TRAINING and
  RL_ARCHITECTURE on obs-5.
- **Mockups re-rendered** where a figure changed since they were drawn, to what the built screen reads
  (§11.7): the Kit tab's hits to kill (5.6 / 4.3 / 1.8 / 1.0 against no armour's 4.3 / 3.5 / 1.8 / 1.0, not
  6.7 / 5.2 / 2.1 / 1.0) and coverage (40 % on the measured spread, not 58 % on the assumed); the rifle bench's
  .308 at 120 rpm in either mode and no bipod chip; the rig's and the HUD's reload with no cummerbund
  penalty (D13). The pump bench drew nothing that changed.
- **Not measured:** time to kill in a fight — with misses, recoil and cones — for any build: the agent
  stream carries no shot that missed, and bots fight units, not players; anything with people in it.

### 11.12 After LR10 — the bench's models, the optics in play, the locker runner (#129, #123, #135)

**Done: the bench draws the build from the LR8 models (D57 (b)); each optic is measured at its
magnification and aim time on a listen host; `htn_locker_runner_kit` passes. D73's two misses are
accepted as they stand (§11.11).**

- **The bench's models (#129, D57 (b)).** `Scripts/Ui/Loadout/BuildRender.cs` puts the build together
  from the #132 / #133 parts at rest (`WeaponAssembly.Assemble`, the world model a body carries) in a
  `SubViewport` with a world of its own: an orthographic camera square on to the weapon's right side,
  the muzzle to the right, a key and a fill light, and a transparent background. The bench's stage and
  the Kit tab's primary card draw its texture where the 2D drawing was. A platform is framed once, by
  the box every build of it fills (`WeaponAssembly.TryRestBounds` over `WeaponModel.Every`), so a longer
  barrel or a drum draws longer or deeper and the camera does not zoom to each build. The focused part is
  tinted in the accent colour, and each chip's leader line ends on the middle of the parts it chooses;
  the fire mode's ends on the selector over the grip. The framing, the projection and which bench part
  a model part belongs to are engine-free (`Scripts/Sim/BenchView.cs`, `BenchViewTests`). A build whose
  parts do not load is drawn by `BuildDrawing`, as before. Verified by `scripts/loadout-screen-checks.sh`'s
  `menu` phase under xvfb, 56 of 56 facts (`docs/baselines/bench-render-checks.txt`):

  | Claim | Measured |
  |---|---|
  | The battle rifle is drawn from its parts | `receiver_308 + barrel_308_standard + stock_telescoping + optic_medium + magazine_308_extended`; 15.3 % of a 556 × 200 px picture is gun |
  | Every chip's leader line ends on the gun | 6 of 6 for the rifle, 4 of 4 for the short HESH pump |
  | The focused part is tinted | the receiver, both platforms |
  | A longer barrel draws longer | the marksman barrel puts the muzzle 51 px further right (462 → 513) |
  | The Kit tab's card draws the same models | the same five parts; the HESH pump's five |

  ![The bench: the battle rifle from its parts, the receiver focused](baselines/bench-render-rifle-godot.png)

  ![The bench: the short HESH pump from its parts](baselines/bench-render-pump-godot.png)

- **Each optic in play (#123).** The rifle and pump model checks end with an optics pass on the listen
  host (`WeaponModelChecks.Optics`): from the hip to full aim with the aim held, the ticks the sights
  take, the camera's field of view as a magnification, and what is drawn over the view. Each is a tick
  over its aim time — the press is read the tick after it is made — and every magnification is the
  optic's to 0.01:

  | Build | Magnification | Aim | Field of view (hip 75.0°) | Over the view |
  |---|---|---|---|---|
  | 5.56, iron sight | 1.10× | 12 ticks (0.18 s: 11) | 69.8° | nothing (the sights are the picture) |
  | 5.56, reflex | 1.25× | 12 (11) | 63.1° | nothing |
  | 5.56, medium | 2.50× | 15 (14) | 34.1° | the ring (D41) |
  | 5.56, sniper | 4.00× | 20 (19) | 21.7° | the scope |
  | The marksman build | 4.00× | 24 (23) | 21.7° | the scope, as the DMR's |
  | The default pump | 1.10× | 19 (18) | 69.8° | nothing |
  | A pistol-grip pump | 1.00× | 14 (13) | 75.0° | the hip reticle (D42) |

  Rifle 32 of 32 facts, pump 26 of 26 (`docs/baselines/rifle-model-checks.txt`, `pump-model-checks.txt`).

- **`htn_locker_runner_kit` (#135).** It did not fail for where the locker stands. Its runner takes the
  job and runs to the locker in the bunker, but with the scenario's roster — the idle seat and two HTN
  bots in role kits, a marksman and an anti-armour bot — the only bot without a round that goes off is
  the team's denier (one in three, `GroundCoordinatorTraits.DenierShare`), and a denier is never free to
  run: the job is handed out only in the gaps when the denier dies, and whether the trip then ends
  inside the window changed from run to run (CONTROL_POINTS §5.5 saw the same). With one bot more
  (`roster.ground` 4) a second marksman is free; and the kit is the HESH pump, id 25, not the
  launcher's 4. No bot's behaviour changed. Where the tank stands was measured too:

  | Tank | Window | Seed-runs with the kit | Kit taken at (ticks after the round's start) |
  |---|---|---|---|
  | (8, −35.5), on the node, as written | 5,160 | 14 of 15 (five runs of seeds 1–3) | 2,114–2,755; the miss: the free marksman walked into the tank's reach twice and died without a shot |
  | (8, −35.5) | 7,200 | 6 of 6 (seeds 1–6) | 2,195–3,051 |
  | **(−40, 10), where the bots leave the base** | **5,160** | **9 of 9 (seeds 1–3, then 1–6)** | **1,089–1,722** |

  The scenario stands the tank at (−40, 10), where the bots meet it on the way out of the base, 90 m
  from the locker: the kit comes in half the time, with 3,400 ticks of the window to spare.
- **`locker_resupply_under_fire`** is not migrated: §11.6 records what was tried and why it does not
  hold.
- **Verified.** `dotnet test`: 4,577 pass (LR10's 4,559 and `BenchViewTests`' 18 more).

## 12. Risks

| Risk | Mitigation |
|---|---|
| Regions change every TTK a player suffers, including from units. | LR0 measured it (§11.1): head × 2.15 holds the default kit at 4.95 rifle hits; units' rounds keep penetration 1.0 (§4.6). |
| Vests cover 11 % of hits, not the 42 % the plan assumed (§4.2), because a round is tested against a capsule twice as wide as the body. | D11 (#114) weighs the piece numbers against the measured spread before LR1 pins them. |
| Recoil lowers everyone's hit rate; bot scenarios slow down. | The default build's kick is small (3° over ten rounds); bots take out half of theirs and fire bursts at range (§11.10); no scenario's claims or times changed for LR9, and LR4's five migrated scenarios are recorded in §11.6. |
| Kick not on the record: a correction can shift a few shots. | Measured in LR4 (§11.5): 0 of 180 shots apart behind 40 ± 10 ms with 2 % of datagrams dropped each way, against the 1 % that would add 2 B of kick to the record. |
| The .50 one-shots any unarmoured hit and passes all but a heavy plate. | It costs 11 kg, 60 rpm, 3.5° a shot and 5-round magazines; LR10 measured it (§11.11): one hit kills on every kit but heavy armour everywhere (89 %), and at 95 it would kill only on the head or neck (21 %) and be the marksman build's worse on every kit. It stays at 110. |
| Heavy kits all sit on the 0.70 floor from 26.2 kg. | Accepted for this plan; a lower floor or stamina is §13. |
| Art: six receivers × three barrels × four optics as models. | Parts are separate meshes on sockets (LR8); the greybox until then is enough to play. |
| The screen is much larger than the panel it replaces. | The engine-free `LoadoutEditor` holds every rule; the widgets only draw it, so tests cover behaviour without a window; `scripts/loadout-screen-checks.sh` drives the widgets by keys and mouse in a window (§11.7). |

## 13. Not in this plan

The bipod (D4: deferred past LR10; the record keeps its bit reserved); suppressors, underbarrel
launchers, lights and lasers; partial magazines; stamina; customising the
pistol; armour that breaks into pieces visibly; a strategist-side view of a player's build beyond
the record; armour or builds for units.
