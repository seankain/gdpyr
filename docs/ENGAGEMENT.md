# Engagement pacing — evaluation and implementation plan

Status: **E0–E8 built (§5): the `--unit-pacing` switch, the counters and the baseline at
`df5a6a6`; fire discipline and reaction time, hit tokens, the miss ring and the settle, grenade
rationing, spacing, fire teams on separate axes, the cover rhythm, and ammunition and the dry
unit, under `--unit-pacing on`; E8 measured on against off and kept the default off: under
on, `tactics_move_to_node`'s squad kills too few and loses the node it took (§5, E8).** Planned from the code at
`715beb5`. Extends the unit HTN of
[`HTN_BOTS.md`](HTN_BOTS.md) §5.2, the commander of §5.3, [`TACTICS.md`](TACTICS.md) and
[`COVER.md`](COVER.md). Every number in §2 and §4 comes from
[`engagement/fire_model.py`](engagement/fire_model.py), which mirrors the engine rules it models
(`Spread.Apply`, `UnitManager.ServerFire`, the rifle's cadence, the player's capsule, LR0's hits to
kill) and prints each table: `python3 docs/engagement/fire_model.py`.

Tracked in [seankain/gdpyr#144](https://github.com/seankain/gdpyr/issues/144), one issue a phase
(#145–#153). Each phase issue lists the decisions to settle while it is worked: the §7 decisions
that fall to it, its trait values, and the points this plan leaves open.

Scope: the strategist's units on foot as enemies of the ground force. They gather into large groups,
and every member of a group fires, throws and moves on the same beat, so a handful of units is a
wall of fire. Three changes are proposed:

1. Infantry spend more time in cover and fire short bursts at ground players; they carry fewer
   rounds and do not go looking for resupply when they run low.
2. Accuracy is tuned so that units feel dangerous — rounds land around the player — while landing
   fewer hits.
3. Units advance in smaller groups and spread out among cover points rather than arriving as one
   crowd next to the player.

This plan evaluates each against the code (§2), states a verdict (§1), designs the change (§4) and
phases it (§5). It adds a fourth item that the three need and do not name: **desynchronising**
what units in one group do (§4.6).

---

## 1. Verdict

| Proposal | Feasible | Verdict |
|---|---|---|
| 1a. Short bursts | Yes; engine half only | **The largest single lever.** A rifleman holds the trigger down for as long as it sees a target: 5.88 rounds/s sustained. Bursts of 4 with a 1 s mean pause, the reload inside a pause, are 2.74 rounds/s, 47 % of it, for every unit and at every range. No domain change. |
| 1b. More time in cover | Yes, with one known risk | Crouching behind a low wall between bursts uses the posture of TACTICS T3; units then show themselves for about 38 % of the time they fight from such a wall, not all of it. The risk is the one T4 hit with the sniper: a crouched eye loses its target, and the plan oscillates (§4.3). |
| 1c. Fewer rounds, no resupply trips | Yes, but weak alone | A load caps how long a unit can fire, not how hard: today's 210 rounds last 36 s of full-auto fire, and a cut to 150 or 120 leaves the first 26 or 20 s of contact — the part that kills players — exactly as it is. With bursts, 210 rounds last 84 s, so the cut has to follow 1a to mean anything. A unit that runs dry today stands in the open aiming and firing nothing; it needs a behaviour, and the commander needs to know its squad is dry (§4.4). |
| 2. Dangerous but fewer hits | Yes; engine half only | **A cone alone cannot do both.** What kills a player is the number of units with a line to them times each unit's hit rate (§2.2). Any per-unit setting that makes six units fair makes one unit harmless. The proposal: at most *K* units (2) may aim to hit one player at a time — *hit tokens* — and the rest aim at a ring 0.7–1.6 m round the player, so their rounds crack past and strike beside them; a token holder's aim settles over 1.5 s (§4.2). |
| 3. Smaller groups, spread among cover | Yes; commander and engine half | The crowd is built in three places: the commander's combined assaults are one order, so one board squad that stages within 12 m of one point; five unit operators steer every member to one shared point; and cover claims let squad-mates take slots 1.3 m apart on one wall. Each has a direct fix (§4.5). The trade-off: H6 found squads that arrived one at a time lost; teams on separate axes that strike on the same decision keep the arrival together and the bodies apart. |
| 4. Desynchronise (not proposed; needed) | Yes | The reflex grenade (`ServerThrow`) ignores the side's grenade claims; near misses reach every unit within 1.5 m of a round at once; the drill's holders all fire at the threat point on the same phase. Seeded per-unit latencies, claims on the reflex path and a squad grenade interval break the beat (§4.6). |

All of it fits the existing rules: legacy is untouched (D5), planning stays deterministic and
allocation-free, and nothing needs a new ray or a byte on the wire (§3). The order of work puts
measurement first and the engine-only fire changes next, because they are the cheapest and act on
the complaint directly (§5).

---

## 2. What the code does today

### 2.1 Where each part of the complaint comes from

| Complaint | Cause | Where |
|---|---|---|
| Withering fire | A unit with a visible target holds the trigger every tick it is standing and Engaging. The rifle is full auto at 600 rpm, 30 rounds, 2.2 s reload: 5.88 rounds/s sustained. Firing back at a place (`FireAtPlace`: React, the drill's base and holders, an escort) goes through the same trigger. Only the heavy gunner's `SuppressPoint` bursts (1 s on, 1 s off). | `UnitManager.ServerFire`, `UnitManager.cs:808`; `Weapons/rifle/rifle.tres`; `UnitDomain.cs:1738` |
| Every unit on the same player | Acquisition tries, in order: the target an order named, whoever last fired at the unit, whoever fired at the builder it escorts, the squad's focus, then the nearest. Every member of a squad with a line to the focus takes it. | `UnitManager.AcquireTarget`, `UnitManager.cs:921`–`1037` |
| Accuracy | A direction uniform over a 2.5° cap round the target's chest (`Hitbox.Center`), led. Table below. | `Spread.Apply`; `Units/infantry.tres` |
| Grenades together | The reflex `ServerThrow` throws at the unit's current target whenever it is 6–28 m off and in cover *or moving under 2.5 m/s* — a player standing or crouched — on the unit's scan, every 6 s. It does not consult `GrenadeClaims`; only §5.4's `ThrowAtHidden` does. Six units engaging a player who stands still, each with a grenade ready, all pass the test within the same 10 ticks. | `UnitManager.cs:864`; `UnitManager.Grenades.cs:121`–`140`; `GrenadeSim.ShouldThrow`, `Grenades.cs:197` |
| Same action, same moment | Drill phases are the squad's: every member goes to ground on one decision, and every holder fires at the one threat point while an element bounds (`DrillHold` → `FireAtThreat`, continuous). A round's near miss reaches every unit within 1.5 m of its chord, so a tight group reacts to fire on one tick. Scans are spread over 10 ticks (0.17 s), which a person does not see as a stagger. | `UnitDomain.cs:1771`–`1783`, `1844`; `NearMiss.Meters`; `SimConfig.UnitTargetRefreshTicks` |
| Large groups | A combined assault (HTN_BOTS.md §5.3) gives two or more commander squads one order, so on the `SquadBoard` they are one squad; it stages until 80 % are within 12 m of one point. In the unit domain `Advance`, `Support`, `EngageFocus`, `TakePoint` and `WaitForSquad` steer every member to one shared point: the order's target, the focus's last position or the engaged centroid. | `CommanderDomain.cs:222`–`246`; `UnitDomain.cs:1601`–`1625`, `AdvancePoint` at `:1262`; `UnitManager.cs:1340`–`1362` |
| Packed on one wall | Cover slots are 1.3 m apart on a face, and a claim excludes only 1.1 m, so a squad lines a wall shoulder to shoulder. The drill's open-ground bound points are 3 m apart. | `Cover.cs:232`, `:241`; `DrillDomain.cs:365` |
| Ammunition | 210 rounds a rifleman. Under a quarter, `Wounded` goes true and a unit under a computer strategist's order walks to a supply source within 60 m when out of contact. A unit with none stands, aims, and fires nothing. | `Units/infantry.tres`; `UnitDomain.cs:1415`–`1417`, `:2479`; `ServerFire`'s summary |

What the rounds already say: in LR0's twenty bot-only rounds, 4,801 of 4,897 hits on players were
units' (`loadout-v2/lr0-result.md`); in T8's nine rounds with micro-autonomy on, the strategist's
units killed a mean of 44.9 ground players in six minutes against five bots (TACTICS.md §6, T8).

### 2.2 The numbers

P(hit) for one round at a standing player, aimed at the chest:

| Cone (half-angle) | 10 m | 15 m | 20 m | 30 m | 40 m |
|---|---|---|---|---|---|
| **2.5° (today)** | 1.00 | 0.87 | 0.68 | 0.33 | 0.19 |
| 3.0° | 0.99 | 0.75 | 0.52 | 0.23 | 0.13 |
| 4.0° | 0.82 | 0.51 | 0.29 | 0.13 | 0.07 |
| 5.0° | 0.68 | 0.33 | 0.19 | 0.08 | 0.05 |

Seconds of exposure to kill a standing player (4.954 hits), by how many units have a line to them:

| Model | 20 m ×1 | 20 m ×3 | 20 m ×6 | 30 m ×1 | 30 m ×3 | 30 m ×6 |
|---|---|---|---|---|---|---|
| **Today: full auto, 2.5°** | 1.24 | 0.41 | **0.21** | 2.55 | 0.85 | **0.43** |
| Bursts, 2.5° | 2.67 | 0.89 | 0.45 | 5.49 | 1.83 | 0.91 |
| Bursts, 4° | 6.23 | 2.08 | 1.04 | 13.90 | 4.63 | 2.32 |
| Bursts, 2.5°, 2 hit tokens | 2.67 | 1.34 | 1.34 | 5.49 | 2.74 | 2.74 |
| Bursts, 2.5°, 1 hit token | 2.67 | 2.67 | 2.67 | 5.49 | 5.49 | 5.49 |

Read down a column: every model but the token ones scales with the number of shooters. Bursts at 4°
still let six units at 30 m kill in 2.3 s, while one unit at 30 m needs fourteen seconds — a unit
alone stops mattering. With two tokens, one unit is exactly as dangerous as it is with bursts
alone, and six are no worse than two. The figures are for a player standing still in the open; a
moving player, cover, and the settle of §4.2 all lengthen them.

---

## 3. Rules

[`HTN_BOTS.md`](HTN_BOTS.md) §4.2 and [`TACTICS.md`](TACTICS.md) §2 hold. Added:

1. **Legacy does not change** (D5, the RL baseline). Every change is under `--bot-ai htn`: the
   engine half tests `unit.Plan != null`, as `AimsHigh` does.
2. **How a unit fires is not a tactic.** Bursts, hit tokens, the miss ring, reaction latency and
   grenade rationing apply to every planning unit, micro-autonomy on or off: they are the trigger
   and the hand, as the cone is. Spacing, teams and the cover rhythm are tactics, and need
   micro-autonomy on (TACTICS.md rule 2). E-D1.
3. **Seeded, not random.** Burst lengths, pauses, latencies and miss offsets are drawn from
   `Spread.Seed` with salts of their own over (unit, burst index) or (unit, tick of the event), so a
   scenario replays the same and the debugger can show why a unit paused.
4. **No new rays.** The guard that keeps a miss off its target is `Hitbox.SegmentIntersects`
   against that one capsule (TACTICS.md rule 6). Spacing and team axes are `CoverBoard` and
   arithmetic.
5. **Nothing on the wire.** A unit round's direction is on its spawn record (`ProjectileCodec`), so
   where a unit chooses to aim needs nothing new for clients or demos.
6. **No status on people** (NETCODE.md §10.8). Tokens change where rounds go, never a player's
   state; a person feels only rounds.
7. **The unit domain is near its debugger limit**: 217 of 255 conditions (AI_DEBUG.md §3.1). This
   plan adds one fact, one method and at most six conditions (§4.4); everything else is the engine
   half and pure functions in `Scripts/Sim/`.
8. **Every number is a trait** with a default, on `UnitDefinition` (per unit kind) or on
   `UnitPlanTraits`/`CommanderTraits`, so tuning is a data change.

---

## 4. Design

### 4.1 Fire discipline — proposal 1a

| | |
|---|---|
| Data | `UnitDefinition`: `BurstRoundsMin`/`Max`, `BurstPauseSecondsMin`/`Max`, `ReactionSecondsMin`/`Max`, `TargetLostSeconds` (2 s), and §4.6's `FireReactionSecondsMin`/`Max`. Zero bursts is today's trigger, which is what a file that says nothing gets. Rifleman 3–5 rounds, 0.7–1.3 s; heavy gunner at a target it sees 6–10 rounds, 0.8–1.5 s (its `SuppressPoint` rhythm at places is the planner's and stays); sniper, operative and vehicles 0. |
| Pure half | `Scripts/Sim/FireDiscipline.cs`: a state per unit (phase ready · reacting · burst · pause, rounds left in the burst, the tick the phase ends, burst index, its target, and the last player it had and when) and `Step(ref state, traits, owner, tick, wantsFire, target, magazine, carried)` → hold, fire or reload, with `Shot` after each round that leaves. A burst ends at its count, when the magazine empties, or when the target goes or changes; the pause starts when the burst ends; a reload falls inside a pause when fewer rounds are left than the shortest burst and more are carried; a magazine shorter than the burst drawn fires what it has and ends the burst there. `FireDisciplineTests` in `Tests/`. |
| Engine half | `ServerFire`: `pullingTrigger &= discipline` for a planning unit. Applies to a target and to a place alike, so React, the drill's base and holders and an escort's covering fire all burst — except a place under the gunner's `SuppressPoint`, which the planner already paces (1 s on, 1 s off). |
| Reaction | A new target — a player other than the last one the unit had, or the same one after more than `TargetLostSeconds` without them — starts the seeded reaction time (0.3–1.0 s, per unit and tick) before the first burst; a shorter loss resumes where it was. A place is not a new target. A unit that sees a player is seen to notice them, and six units that see one player at once open fire over most of a second rather than on one tick. |
| Effect | 5.88 → 2.74 rounds/s a rifleman (bursts of 4, 1.0 s mean, the reload inside a pause). Time to kill, row 2 of §2.2. |

### 4.2 Hit tokens and the miss ring — proposal 2

| | |
|---|---|
| Tokens | Per ground player, at most `HitTokensPerTarget` (*K*, 2) units hold a hit token. Assigned once a tick in `UnitManager.AssignHitTokens`, after `AssignEscorts` and before any unit moves, from last tick's targets: candidates are planning units whose target is that player, Engaging and with rounds, standing or crouched by their own discipline between bursts (§4.3) — so the cover rhythm does not pass a token on at every pause. A holder keeps its token for `TokenHoldSeconds` (3 s) while it is still a candidate; then, if another candidate is waiting, the token passes to the one that has had the player longest, then the nearest, then the lowest id. Hits therefore come from one or two directions at a time and change direction, as a squad's would. Pure half: `HitTokens.Assign` in `Scripts/Sim/HitTokens.cs`, fixed arrays, as `EscortPlan.Assign` is. |
| Holder | Aims as today — the chest, or the head over a wall (`AimsHigh`), led — with its cone scaled by `ColdConeScale` (2.0) on the first round at a new target, falling to 1 over `SettleSeconds` (1.5 s) on that target, and by `MovingConeScale` (2.0) on any tick it walks. Today a unit firing on the walk is as accurate as one standing still. |
| Not a holder | Aims at the chest moved by a seeded offset on a ring 0.7–1.6 m across the line of fire, never below 0.4 m off the ground; drawn once a burst, with a small per-round drift so a burst walks; then the cone; then the guard: if the round's segment from the muzzle to 1 m past the target crosses the target's capsule (`Hitbox.SegmentIntersects` against its `HitCapsule`), it is turned about the line of aim until it passes 0.2 m outside it. Another player who stands in its way is hit as any other: they were not its target. |
| Where rounds go | Table below. |
| Marksmen | Outside the scheme: a sniper's two shots a peek (TACTICS.md §5.3) are its own rhythm and its own exposure. E-D3. |
| Bots | A ring round near-misses a ground bot (`NearMiss.Meters`, 1.5 m) and sets `GroundFact.Suppressed` (TACTICS.md §5.7): bots will duck more. Bot-only rounds after this phase are not comparable with T8's on bot behaviour alone (§8). |
| Close range | *K* holds at every range. If six units are then too easy to rush, *K* rises inside `TokenCloseMeters` (12 m) — a trait, decided on measurement (E-D2). |

Shares of all rounds fired by one unit (`fire_model.py`). A near miss passes within 1.5 m of the
capsule's axis; heard is within the 4 m a bullet's flyby is heard at (`Flyby.RadiusOf`); short met
the ground before the player's distance.

| Range | Shot | Hit | Near miss | Heard | Short |
|---|---|---|---|---|---|
| 15 m | today: 2.5° at the chest | 0.87 | 0.13 | 0.13 | 0.00 |
| 15 m | ring 0.7–1.6 m, floor 0.4 m, 2.5°, no guard | 0.19 | 0.66 | 0.76 | 0.05 |
| 15 m | **ring, guarded** | **0.00** | **0.84** | **0.95** | 0.05 |
| 15 m | ring, guarded, bursts of 3–5 walking ≤ 0.15 m a round (E2) | 0.00 | 0.84 | 0.95 | 0.05 |
| 30 m | today: 2.5° at the chest | 0.33 | 0.60 | 0.60 | 0.07 |
| 30 m | ring 0.7–1.6 m, floor 0.4 m, 2.5°, no guard | 0.19 | 0.44 | 0.67 | 0.14 |
| 30 m | **ring, guarded** | **0.00** | **0.63** | **0.86** | 0.14 |
| 30 m | ring, guarded, bursts of 3–5 walking ≤ 0.15 m a round (E2) | 0.00 | 0.63 | 0.87 | 0.13 |

Without the guard the cone carries a fifth of the ring's rounds back onto the body at both ranges;
with it, none, and most of what a unit without a token fires is heard going past or seen striking
beside the player. The guard is what lets the ring stay tight enough to sound dangerous.

### 4.3 The cover rhythm — proposal 1b

| | |
|---|---|
| What | A unit in a spot behind a low wall (`CoverSpot.Low`) under `HoldCover`, `HoldPointCover`, `ReturnFire`, `DrillHold` or `DrillFirePosition` crouches through its discipline's pause and stands `RiseSeconds` (0.3 s) before its next burst. `GuardBuilder` does not: an escort stands watch by design (TACTICS.md §5.10). The planner's own `Intent.Crouch` still wins. Engine half: `crouch = plan.Intent.Crouch || (discipline.Down && unit in a low spot)`. |
| Exposure | A 1.0 s mean pause crouched, a 0.3 s rise, a burst of 4 at 600 rpm (0.3 s): shown 0.6 s in 1.6 s, 38 %. Today 100 %. The player gets windows to shoot back in, and sees each unit come up before it fires. The rise lengthens the cycle, so a unit in the rhythm fires 2.33 rounds/s rather than §4.1's 2.74. |
| Risk | A crouched eye (0.85 m) does not see over the wall it hides behind, so a scan during the pause finds no target, Contact goes from own, and the plan leaves "engage from cover" — the loop T4 found with the sniper (TACTICS.md §5.3, "React to fire"). Fix: `AcquireTarget` keeps the target it has, without a ray, while the unit's crouch is the discipline's and the pause has not ended, and measures from the standing eye when it does look — as `UnitCoverQuery` fires from the standing eye already (TACTICS.md §5.8). A domain test and a scenario check the loop does not start. |
| Seeking cover first | Under micro-autonomy, a rifleman under an attack, a defend or no order whose target is beyond `CoverFirstMeters` (20 m) and who has a cover spot in reach (`Cover` ≠ none) fires one burst and goes to it, rather than standing in the open between bursts — today "engage from cover" walks there firing, which §4.1 and the walking cone of §4.2 already make less dangerous. A change to `HoldCover`'s operator, no new condition. Whether `UnitCoverSearchMeters` (10 m) should grow is decided on E0's measure of time spent in cover. |

### 4.4 Ammunition — proposal 1c

Read as: units carry fewer rounds, and running low does not send a unit off to resupply.

| MaxRounds | Seconds of fire, full auto | Seconds of fire, bursts of 4 / 1.0 s |
|---|---|---|
| 210 (today) | 36 | 77 |
| 150 | 26 | 55 |
| 120 | 20 | 44 |
| 90 | 15 | 33 |

| | |
|---|---|
| Order | After §4.1: with bursts, today's load lasts 2.1 times as long, so the number is set on the rounds fired per unit life that E0 counts (§5, E0: a mean of 45 and at most 150 at `df5a6a6`, without bursts). 90 rounds gives 33 s, about today's 36 s; 120 gives 44 s and 150 gives 55 s, each second carrying 47 % of today's rounds. The starting point is 120. E-D5. |
| No trips | Under htn, `AmmoLow` leaves the rule that sets `Wounded` (`UnitDomain.cs:1415`–`1417`): health still sends a unit for resupply; rounds alone do not. Rearming inside a source's reach stays as it is (`ServerResupply`): it is a rule of the game, not a decision. |
| Dry | A unit with no rounds and not reloading is *dry*: `UnitFact.Dry`, the one fact this plan adds. Under micro-autonomy: `AcquireTarget` gives a dry unit no target, so it never stands in the open to fight with nothing to fire and keeps to its order's movement with its squad; a "dry" method below Retreat — [MicroAutonomy=on ∧ Doctrine≠none ∧ Dry ∧ Cover≠none] `TakeCover` {Dry}, crouched once in its spot — takes it behind cover when there is some in reach; and the engine half leaves it out of the members it hands `DrillRoles.Assign`, so a drill never makes a dry unit its base. Off, it does as today. About six conditions with the executing ones. |
| The squad | `ForceRatio.Strength` counts a dry unit at `DryStrengthShare` (0.25) of itself. A squad that has fired its load then looks depleted to the commander, whose existing Resupply/Refill (HTN_BOTS.md §5.3, H5) pulls it back to a truck or home as a squad. That is the only way back to rounds, and it gives the ground force a lull between pushes. E-D4. |
| Both strategists | `UnitDefinition` is shared: a person's riflemen carry the same load, and a person playing the strategist has to bring them back to a truck. A balance change for that seat as well as for the ground force. E-D7. |

### 4.5 Smaller groups, spread among cover — proposal 3

**The commander** (`Commander.cs`, `CommanderDomain.cs`):

| | |
|---|---|
| Teams | `MaxTeamSize` (4 on foot; a gunner counts, a tank does not). A combined assault — or any assault squad — larger than that is sent as teams of at most that size. |
| Separate orders | Each team gets its own order and staging point. Staging points sit on an arc round the target at `AxisSpreadDegrees` (30°) apart, at least 20 m from each other; each team's attack point is the node's centre moved a third of its capture radius towards its own axis — still on the node, and more than `SquadBoard.MergeRadiusMeters` (2 m) from its neighbour's, so the board keeps them as separate squads with separate drills, threat points and focuses. |
| Together in time | `Assembled` still counts every team, so they strike on the same decision (H6's lesson: squads striking a decision apart arrive a squad at a time). They arrive together from different directions, not as one crowd. `TeamStaggerSeconds` (0) makes the second team a following wave instead if playtests want one. E-D6. |
| Staging | Units wait on posts round their staging point `StagingPostMeters` (5 m) apart — `DefendPosts`, as a defended ring's — not on the point itself. Posts 5 m apart put 15 units on a ring of 11.9 m, so `AssembleMeters` (12 m) still counts them assembled. |

**The units** (engine half and `Scripts/Sim/`):

| | |
|---|---|
| Formation | `Formation.Offset(rank, count, from, to, spacing)`: a line across the axis from the unit to the shared point, `FormationMeters` (5 m) apart, in rank order (`SquadCensus.Rank`), so no two cross. Added to the shared point of `Advance`, `Support`, `TakePoint` before it is near its post, `WaitForSquad` without staging, and `EngageFocus`'s walk towards its target. Dropped when it falls inside a cover box or outside the leash; `ObjectivePost` and defend posts are rings already. Pure, tested. |
| Cover spacing | `CoverQuery.SquadSeparationMeters` (4 m): another member of the same board squad's claimed spot excludes 4 m; anyone else's still 1.1 m. At most `SquadPerBox` (2) members of one squad on one box (`CoverSpot.Object`). Ground bots' queries pass neither and are unchanged. |
| The drill | `OpenRankMeters` 3 → 5; the drill's ground and bound spots take the squad separation. |
| Side effect | A round's near miss reaches units within 1.5 m of it: units 4–5 m apart are reacting to their own rounds, not their neighbour's, which is part of §4.6. |

### 4.6 Desynchronising

| | |
|---|---|
| Reaction to fire | `plan.SenseFire` sees a near miss or a hit from the window's first round's tick plus a seeded `FireReactionSeconds` (0.15–0.6 s) per unit and window, not on the tick: units flinch one after another. The delay is the engine half's (`UnitManager.FeltFire` hands the plan no fire until it has passed); the domain is unchanged, and the rest of the engine — cover searches, the drill, a gunner's list — knows of the fire at once, as before. |
| First fire | §4.1's reaction time. |
| Grenades | Under htn, `ServerThrow` checks and writes `GrenadeClaims` as `ThrowAtHidden` does: one grenade per player per 4 s, side-wide. `SquadGrenadeSeconds` (8 s): one throw per board squad in that time, whichever path throws. A unit's own interval is 6 s ± 2 s, seeded, not 6 s flat. Legacy is unchanged. |
| The drill's holders | In bound, grenades and the rush, a holder fires only in its own bursts (§4.1), and only the half of the holders whose parity matches the bound's serial (`DrillIntent.BoundSerial`): half the holders cover one bound, the other half the next. |
| Focus | Kept: it is what makes a squad's fire coherent, and with tokens a focus is no longer a death sentence. Teams (§4.5) each pick their own. |

---

## 5. Phases

Estimates in solo-dev days, as TACTICS.md §6. Each phase behind one switch so a scenario can run
with it and without it, as `--unit-autonomy` was for T0–T8: `--unit-pacing on|off`, a game mode's
`UnitPacing`, a scenario's `"unit_pacing"`. Off is `715beb5`'s behaviour; the default flips in E8.

### E0 — Measure first (1 day)

- **Counters and events**, server-side, `htn` only: per ground player life, unit rounds that hit
  them, that near-missed them (the near-miss pass of `CombatManager.FiredUpon.cs`, counted for every
  player and not only bots that perceive fire — counting changes nothing a person feels), and the
  seconds from first being seen to first hit; the most units with a line to one player on any
  tick; grenade volleys (two or more unit grenades coming to rest within 6 m of one player within
  2 s); per squad at its first contact, the largest group of members within 5 m of each other, and
  the mean distance to the nearest squad-mate while engaged; rounds fired per unit life, units dry
  at death, ammunition-only resupply trips.
- **Scenarios**: `pacing_squad_vs_stationary` — six riflemen 25 m from one ground seat that holds
  still behind a sandbag wall and peeks on a script; `pacing_squad_takes_node` — a combined assault
  of eight riflemen and a gunner against two scripted seats on a node.
- **Baseline**: both scenarios, seeds 1–3; and nine bot-only rounds as T8's (five HTN bots and the
  idle seat against one HTN commander, 6 min), with every T8 measure and the new ones.
- **The switch**: `--unit-pacing on|off`, `GameModeDefinition.UnitPacing` (off) and a scenario's
  `"unit_pacing"`, passed by the harness as `--unit-autonomy` is; nothing reads it yet.
- Done when the numbers are recorded here and the suite passes unchanged.

- **Result — built; the baseline is `df5a6a6`.**
  - `dotnet test`: 4539 passed, 0 failed (4505 before). `dotnet build Gdpyr.csproj`: 0 warnings,
    0 errors; the harness builds.
  - **The switch.** `UnitPacing` (`Scripts/Sim/UnitPacing.cs`): `--unit-pacing`, else the game
    mode's `UnitPacing`, else off, resolved once on the authority as `--unit-autonomy` is
    (`UnitManager.Pacing.cs`). `welcome` reports `unit_pacing`; the harness passes a scenario's
    `"unit_pacing"` or its own `--unit-pacing`, refuses a server that reports another, and names it
    in the summary line, the `--json` summary and every trace header. Nothing reads it in E0.
  - **The counters**, under `--bot-ai htn`, with the switch either way, written to the agent stream
    as five kinds appended as 33–37 (AGENT_API.md §8) and summed by the harness as `pacing.*`:
    `fire_taken` (a ground player's life: unit hits, near misses, rounds fired at them, the most
    units with them as their target on one tick, seconds from first seen to the first round and the
    first hit), `grenade_volley`, `squad_spacing`, `unit_fire` (a unit's rounds, trigger seconds,
    engaged, crouched and in-cover seconds, and how it ended) and `ammo_trip`. The pure halves are in
    `Scripts/Sim/PacingCounters.cs`, with `PacingCountersTests`. `docs/engagement/baseline.py`
    prints every table below from the traces.
  - **Decisions settled.**
    - *One switch*, `--unit-pacing`, off until E8; each later phase's traits keep a value that is
      today's behaviour (zero bursts is today's trigger), so one part can be turned off as data.
    - *A line to a player* is a unit whose target that tick, from its last scan, is that player
      (`TargetOwnerId`); no ray is cast for the count.
    - *The largest group within 5 m* is by single linkage, measured flat: a line of units 4 m apart
      is one group.
    - *A squad's first contact* is the first tick any member on foot is Engaging; a board slot
      reused by a new squad (a new `FormedTick`) is a new squad with a first contact of its own.
    - *Where the counts are reported*: the per-episode summary is the harness's (`pacing.*` in
      `EpisodeMetrics`). The per-life and per-unit rows are on the event stream in every round,
      not only where a scenario needs them: the stream is the only way the harness reads the
      server. A `fire_taken` or `unit_fire` row is sent only when it changed, at most every
      quarter second and every second; a `squad_spacing` row every second while the squad fights.
    - *The thresholds of E1–E7*: below, against the baseline.
    - *The baseline commit*: `df5a6a6`, the commit E0 lands on.
  - **Beyond the plan.**
    - `unit_fire` carries the seconds each unit was engaging, and of those crouched and in a cover
      spot that still hid it (its plan's `Cover` or `FireCover` fact, `In`): §4.3 decides
      `UnitCoverSearchMeters` on "E0's measure of time spent in cover" and E6's claim is a crouched
      share, and the plan's list for E0 had neither.
    - *An ammunition-only trip* is one with health at or above `ResupplyDoneFraction` and rounds
      short of full. The health band is not the test: it is back to ok before health reaches that
      fraction, and below it a unit with every round still goes. Counted by the band, a first run
      reported trips by units that had every round.
    - *First seen* is the first tick a unit had the player as its target, or the first round at
      them or hit on them if one came first.
  - **The baseline** (Godot 4.6 .NET, headless, through the harness, `--bot-ai htn`, micro-autonomy
    on, `--unit-pacing off`, at `df5a6a6`). Bot-only rounds: `docs/engagement/bot_rounds.json` —
    five HTN ground bots and the idle seat in the far corner against one HTN computer strategist,
    6 min, seeds 1–9. The rounds are not reproducible seed for seed, so each column is nine samples.
    Every number below is printed by `python3 docs/engagement/baseline.py '<traces>'` from the
    rounds' traces.

    | Per round, mean (range) | E0, `df5a6a6` | T8, on (TACTICS.md §6) |
    |---|---|---|
    | Strategist wins inside 6 min (ground force out of tickets) | 9 of 9, at 253–351 s | 6 of 9, at 250–300 s |
    | Ground players killed | 50 every round (its 50 tickets) | 44.9 (20–50) |
    | Strategist units lost | 19.8 (8–35) | 22.9 (18–32) |
    | … infantry · builders · technicals · trucks · tanks · gunners | 16.4 · 0.8 · 0.8 · 0 · 0.8 · 1.0 | 19.4 · 1.8 · 0.8 · 0.4 · 0.3 · 0.1 |
    | Ground players killed per unit lost | 2.53 | 1.98 |
    | Infantry trained | 44.4 (32–58) | 28.2 (18–36) |
    | Share of node-time the strategist held | 62.2 % (55.8–71.1) | 37.5 % (12.8–53.7) |
    | Nodes it captured | 3 every round | 3.1 (2–6) |
    | First strike on a node it did not hold, to its capture | median 29 s (19–86); 23 captured, 0 never | median 33 s (19–119); 24 captured, 5 never |
    | Grenades thrown by its units at a hidden · a seen enemy, all rounds | 17 · 17 | 23 · 9 |
    | Heavy gunners · snipers trained, all rounds | 55 · 0 | 5 · 0 |

    The counters, the bot-only rounds beside the two scenarios (seeds 1–3, `pacing_*` as
    committed):

    | Per round or seed, mean (range) | Bot-only rounds | `pacing_squad_vs_stationary` | `pacing_squad_takes_node` |
    |---|---|---|---|
    | Ground player lives under unit fire | 51.4 (50–54) | 1 | 2 |
    | Unit hits · near misses · rounds fired at them | 217 · 1032 · 1050 | 4.3 · 7.3 · 29 | 9.3 · 41 · 84 |
    | Hits per round at them | 0.208 (0.185–0.223) | 0.152 (0.125–0.192) | 0.111 (0.092–0.123) |
    | Near misses per hit | 4.75 (4.29–5.35) | 1.73 (1.0–3.0) | 4.46 (3.70–4.88) |
    | Most units with a line to one player, on one tick | 9.6 (8–13) | 6 | 9 |
    | First seen to the first round, median · least, s | 1.82 (1.30–2.58) · 0 | 0 · 0 | 1.51 · 0.03–0.07 |
    | First seen to the first hit, median · least, s | 1.07 (0.35–1.42) · 0 | 0.98 (0.07–2.6) | 1.71 · 0.17–0.28 |
    | A rifleman's rate: rounds over trigger seconds, pooled | 7.99 (7.59–8.82) | 11.7 (11.3–12.1) | 7.33 (7.29–7.38) |
    | Riflemen's engaged time crouched · in a cover spot | 1.3 % · 1.9 % | 0 · 0 | 2.0 % · 0 |
    | Units died | 19.8 (8–35) | 0 | 0 |
    | Rounds fired in the life of a rifleman who died, mean · most | 45 (23–69) · 150 | — | — |
    | Dry at death · ammunition-only trips | 0 · 0 | 0 · 0 | 0 · 0 |
    | Grenade volleys · most grenades in one | one in nine rounds · 2 | one a seed · 6 | 0 · 0 |
    | Unit grenades thrown | 3.8 (1–8) | 6 | 0 |
    | Squad first contacts | 42.8 (30–58) | 1 | 1 |
    | Largest group within 5 m at first contact, most · mean | 7.8 (5–10) · 2.65 | 6 · 6 | 7 · 7 |
    | … first contacts with a group over 3 | 10.4 (1–20) | 1 | 1 |
    | Nearest squad-mate at first contact · while engaged, mean m | 8.7 · 8.9 | 2.0 · 3.0 | 2.6 (2.47–2.69) · 5.9 |

    The rifleman's rate is above §2.2's sustained 5.88: a reload counts in the trigger's seconds
    only while the unit still has a target, and the cadence itself is 10 rounds/s. In
    `pacing_squad_vs_stationary` the six riflemen see the seat on the round's first tick and put
    15–18 rounds at it before it crouches, and each throws a grenade within 0.15 s; when the seat
    rises to peek, 2.5 s later, their rifles kill it (2.7–2.8 s after they first saw it),
    0.2–0.35 s before the first grenade goes off.
  - **The later phases' thresholds against the baseline.**
    - *E1*, a rifleman's rate and the first round: off, 7.99 rounds/s pooled in the bot-only
      rounds, 11.3–12.1 in `pacing_squad_vs_stationary` and 7.3 at the node; the first round on the
      tick the seat is first seen. Both claims separate; where they are measured is E1's (below).
    - *E2*, hits per round at a player and near misses per hit: 0.21 and 4.75 in the bot-only
      rounds, 0.15 and 1.7 in `pacing_squad_vs_stationary`, 0.11 and 4.5 at the node. Kept.
    - *E3*, no grenade volley in `pacing_squad_vs_stationary`: off has one in every seed, all six
      riflemen's grenades. The bot-only rounds had one in nine rounds, of two grenades, among 3.8
      unit grenades a round. Kept; the scenario is the measure.
    - *E4*, the largest group within 5 m at first contact at most 3: 7 in every seed of
      `pacing_squad_takes_node`, so it separates. The mean distance to the nearest squad-mate
      *while engaged* is already 5.9 m there (and 8.9 m, 5.7–11.7, in the bot-only rounds), so
      "at least 4 m" separates nothing. It is measured *at first contact* instead, where it is
      2.47–2.69 m at the node, still against 4 m.
    - *E5*, "within T8's spread": the game has changed since T8. In these nine rounds the
      strategist wins all nine, holds 62.2 % of the node-time against T8's 37.5 %, and kills 2.53
      ground players per unit lost against 1.98. E5 and E8 compare against this baseline's spread.
    - *E6*, riflemen behind a low wall crouched for 50–70 % of the fight: the riflemen of
      `pacing_squad_vs_stationary` stand in the open with no wall of their own (crouched 0 %), so
      E6 gives them walls, or a scenario of its own, before its claim can be read. In the bot-only
      rounds riflemen were crouched for 1.3 % of their engaged time and in a cover spot for 1.9 %;
      that is the measure §4.3 decides `UnitCoverSearchMeters` on, in E6.
    - *E7*, no unit walks for resupply on rounds alone: none did in the nine rounds, and none
      died dry. A rifleman who died had fired a mean of 45 rounds that life (23–69 by round) of the
      210 it carries; the busiest life of a round fired 120 or more in five of the nine. E-D5's 120
      is set after E1–E6, whose bursts lower these.
  - **The suite** at `df5a6a6`, `--unit-pacing off`, one scenario at a time: of 79, 71 pass, 7
    fail and 1 is refused at setup. Each of the eight does the same at `975dd4d`, the commit
    before E0, on the same assertions with the same values, so none is E0's:
    `htn_commander_trains` (refused: "no sniper_tower at (120, -80): the ground is too steep"),
    `htn_locker_runner_kit` (no `kit` event in any seed), `htn_squad_retreats` (a retreat in 1 of
    4 seeds, against 50 %), `htn_strategist_digs_in` (no pillbox placed at the far node in seed
    2), `locker_resupply_under_fire` (in seed 1 the vest absorbs nothing, its wearer dies and no
    unit is lost; seed 3 ends with 50 armour of 60), `operative_covering_fire` (seed 3: an
    `operative` record with act 1, and the mark lives), `tactics_move_to_node` (no assault phase, `squad_drill` phase 5, in 0 of 3
    seeds) and `vehicle_4x4_small_arms` (58 hull hits in seed 1, against 60). The ticks of
    the failures differ between the two commits by the start-up offset alone (6–15 ticks). The suites of
    E1–E3 are compared with this one.

### E1 — Fire discipline and reaction time (1.5 days)

§4.1, and §4.6's reaction to fire. `FireDiscipline` and its tests (a burst's length and pause
within the trait's range, seeded the same twice; a burst ends with its target; a reload inside a
pause). Done when, in `pacing_squad_vs_stationary`, a rifleman's mean rate over the fight is
2.3–2.7 rounds/s, the first unit round comes at least 0.3 s after the first unit sees the seat, and
units near-missed by one round start reacting on different ticks.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4562 passed, 0 failed (4539 at E0; 23 new: 20 in `FireDisciplineTests`, one each
    in `FireMemoryTests`, `AgentEventTests` and `ScenarioTests`). `dotnet build Gdpyr.csproj`:
    0 warnings, 0 errors. The tests that count allocated bytes on a thread (`*_AllocateNothing`)
    failed in some full runs while five game servers shared the machine — on this tree with
    `FireDisciplineTests` left out as well (`MarksmanTests` and `SquadBoardTests`, one run of six)
    — and pass when run alone (eight of eight).
  - **What is built.** `Scripts/Sim/FireDiscipline.cs` (traits, state, `Step`, `Shot`,
    `FeelsFire`); the traits on `UnitDefinition` and `UnitCatalog.DisciplineFor`; `Unit.Discipline`;
    `ServerFire` asks `Step` for a planning unit under `--unit-pacing on` unless it fires at a place
    under the gunner's `SuppressPoint`, and tells it of each round with `Shot`; `FeltFire` holds
    the plan's fire back until the unit's reaction to the window's first round has passed
    (`FireMemory.FirstTick` is that round's tick). Rifleman 3–5 rounds, 0.7–1.3 s; heavy gunner
    6–10 rounds, 0.8–1.5 s; both react in 0.3–1.0 s to a new player and 0.15–0.6 s to fire. Every
    other unit's file sets none of it and fires as today, as does every unit with the switch off.
  - **The tests test something.** Seventeen rules of `FireDiscipline` removed one at a time — the
    burst's count, the pause, each seed's unit and the burst's index, the end of a burst with its
    target, with a change of target and with the magazine, the reload in a pause and its
    threshold, the reaction, the 2 s gap both ways, a reaction that would cut a longer pause short,
    the reaction to fire — each failed between one and eight of the 35 tests of `FireDiscipline`
    and `FireMemory` (`docs/engagement/e1-mutations.txt`). The first run left two passing — the
    pause's seed without the unit, and a reaction cutting a longer pause short — and two tests were
    added for them.
  - **Decisions settled.**
    - *E-D1*: with micro-autonomy off too. `ServerFire` reads the switch and the plan, not the
      unit's mode.
    - *E-D7*: a person's units too. The traits are on `UnitDefinition`, which both strategist seats
      share, and the discipline applies to every planning unit, whoever ordered it.
    - *The rifleman's burst and pause, the heavy gunner's at a target, everything else 0*: as
      recommended.
    - *Reaction time*: 0.3–1.0 s, per (unit, tick of the sighting).
    - *What counts as a new target*: a player other than the last one the unit had, or the same
      one after more than `TargetLostSeconds` (2 s) without them; a shorter loss resumes where the
      discipline was. A place is not one. The peeking seat of the scenarios below ducks 2.5 s, so
      each of its peeks is noticed afresh.
    - *`FireReactionSeconds`*: 0.15–0.6 s, per (unit, window): the delay is drawn over the
      window's first round's tick, so a unit reacts to a burst once, not to each round of it.
    - *A short magazine*: reloaded in a pause when fewer rounds are left than the shortest burst
      and more are carried; otherwise fired out, the burst ending when the magazine does.
  - **Scenarios**, seeds 1–3 each, on and off from the same build:

    | | on | off |
    |---|---|---|
    | `pacing_fire_discipline`: a rifleman's rate over the fight, rounds/s | 2.26–2.53 (1.85–2.31 in a run before the claims were added) | 10.9–11.4 |
    | … first unit round after the first unit saw the seat, s | 2.85–2.95 | 0 |
    | … the seat's first hit after it was first seen, s | 3.1–3.4 | 2.6–2.8 |
    | … unit rounds at the seat · hits · near misses | 38–73 · 4–5 · 27–53 | 42–58 · 4–5 · 16–28 |
    | `pacing_reaction_to_fire`: `fire_felt` delays, s | 0.15–0.6; 8–9 different values in 9 a seed | one tick (0.017) every time |
    | `pacing_squad_takes_node`: a rifleman's rate over the fight, rounds/s | 2.89–2.96 | 7.29–7.38 (E0, `df5a6a6`) |

    `pacing_fire_discipline` passes on and fails off on the rate and the first round, and on
    nothing else; `pacing_reaction_to_fire` passes on and fails off on the delay's minimum and
    its distinct values.
    In `pacing_reaction_to_fire` the round passes two units each time; of the 15 windows in the
    three seeds, 12 were felt by both, on ticks 1–12 apart, and three by one.
  - **`pacing_squad_vs_stationary` under on fails** `pacing.rounds_at` and `pacing.fire_rate` in
    seed 3. The six riflemen see the seat standing on the round's first tick and each throws a
    grenade within 0.15 s; it crouches behind the wall, out of their sight, before their
    reaction (0.3–1.0 s) ends. When it rises 2.5 s later they react to it afresh, and the grenades
    kill it 3 s after they were thrown, before a burst. Seeds 1 and 2 put one and two rounds at it.
    Off, the riflemen put 15–18 rounds at it in the first moment and kill it with their rifles when
    it rises, before the grenades go off (E0's table). E3 rations those grenades; until then the
    scenario is E0's, run off.
  - **Off is unchanged.** With the switch off `paced` is false, so `ServerFire` takes the path it
    took before, and `FeltFire` returns `FiredUpon.KindAt` as `SenseFire` was given before; the
    only difference is a `fire_felt` record, with a delay of one tick. Legacy units have no plan and reach
    neither.
  - **Differences from the plan above.**
    - *The rate claim moved, and its band.* At 25 m the riflemen's grenades decide the stationary
      fight (above), so the rate and first-round claims are in a scenario of their own,
      `pacing_fire_discipline`: the same seat and wall, the riflemen at 35 m, beyond the 28 m a
      unit throws (`GrenadeSim.MaxThrowMeters`). The plan's 2.3–2.7 was the sustained rate, from a
      model that counted the reload after the pause rather than inside it (2.51); the design puts
      it inside, and the model now says 2.74 (§2.2, §4.1). The sustained rate is
      `FireDisciplineTests`' claim (2.55–2.85 over a minute with a target in sight, 2.72 over twenty
      units, through `WeaponSim`). The scenario's is the rate over a fight, which counts each
      reaction as time with a target and no round; its band is 1.5–3.0, which off (11) is far
      outside.
    - *The reaction to fire is the engine half's*, in `UnitManager.FeltFire`, not in
      `UnitDomain.SenseFire`: the plan is handed the fire once the delay has passed. The domain,
      its conditions and `UnitHtnTests` are unchanged.
    - *`Step` returns hold, fire or reload*, and `Shot` is told of each round, rather than one call
      that returns whether to pull: the reload in a pause is the discipline's to ask for.
    - *New on the stream*: `fire_felt` (38) — unit, tier, the worst fire, the delay, where — sent once
      per unit and window; and the harness's `distinct` aggregate, the number of different values
      of an event's field.

### E2 — Hit tokens, the miss ring, the settle (2 days)

§4.2. `HitTokens.Assign` tests: never more than *K* holders a player; a holder keeps its token for
the hold time; the token passes to the longest-waiting; deterministic. Miss-ring tests: the guard
leaves no round crossing the target's capsule over 10,000 seeds at 5–45 m; the share passing within
1.5 m of the axis matches `fire_model.py` within 0.03. Done when, in both scenarios, unit hits per
unit round fired at the seat fall by at least half from E0, near misses per hit rise at least
threefold, and no tick has more than *K* units holding a token on one player.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4587 passed, 0 failed (4562 at E1; 25 new: 12 in `HitTokensTests`, 11 in
    `SpreadTests`, one each in `AgentEventTests` and `AiDebugTextTests`). `dotnet build
    Gdpyr.csproj`: 0 warnings, 0 errors. The allocation tests passed in each of this tree's full
    runs.
  - **What is built.** `Scripts/Sim/HitTokens.cs`: `HitTokens.Assign` over fixed arrays (at most
    256 candidates a tick); `TokenAim.ConeScale`, the settle; `MissRing` — the offset
    (`Next`), the aim (`Aim`, `Point`), the guard's fall (`DropOver`, `Guarded`) and the guard
    for fire at a place (`GuardPlace`). `Spread.Ring` draws the offset uniformly over the
    annulus; `Hitbox.Deflect` is the guard. `UnitManager.AssignHitTokens` runs once a tick after
    `AssignEscorts`, on last tick's targets, and `ServerFire` asks `TokenAimOf` where each round
    goes. The traits: *K*, its close-range value, the close range and the hold on
    `UnitPlanTraits`; the cone scales and the ring on `UnitDefinition`, set in
    `Units/infantry.tres` and `Units/heavy_gunner.tres` and in no other unit's file, so every
    other kind is outside the scheme and fires as before.
  - **The tests test something.** Thirty rules removed one at a time — each of `Assign`'s
    (the cap, filling free tokens, the hold, the pass, the three orderings, the unit that gave
    one up this tick, the trim, the close count), the settle's six, the ring's guard and its
    growth and side, the drift and its bound, the floor, the ring's area, the fall and where it
    is taken, and the place guard's five — each failed between one and eight of the 64 tests
    of `HitTokensTests`, `SpreadTests` and `FireDisciplineTests`
    (`docs/engagement/e2-mutations.txt`). The first run left two of the place guard's rules
    passing — its allowance for the fall, and its test of a line passing over a head — and a
    test and two assertions were added for them.
  - **Decisions settled.**
    - *E-D2*: *K* = 2 at every range. `HitTokensClose` (2) and `TokenCloseMeters` (12 m) are
      built as traits, so E8 can raise the close value as a data change.
    - *E-D3*: snipers are outside the scheme. The marksman's file sets no ring, so it aims as
      before (`TheRiflemanAndTheGunner_AreInTheScheme_AndNothingElseIs`).
    - *E-D8*: mounted guns, the technical's HMG and the tank are outside it too: no ring in their
      files. A candidate kind of their own can take them in later.
    - *Which targets take tokens*: ground players, people and bots alike. Fire at units,
      vehicles and structures is unchanged.
    - *The ring*: 0.7–1.6 m, floor 0.4 m, as recommended.
    - *Per-round drift*: at most 0.15 m a round, put back onto the ring along its bearing when
      it leaves it. `fire_model.py`'s row for it: near misses 0.843 and 0.633 of rounds at 15
      and 30 m, against 0.842 and 0.632 without it; the test of the engine's shares holds them
      to the model within 0.03, with no hit.
    - *The settle*: `ColdConeScale` 2.0 on the first round at a player noticed afresh, falling
      linearly to 1 over `SettleSeconds` 1.5 s; `MovingConeScale` 2.0 on any tick the unit moves
      faster than 0.5 m/s. "Noticed afresh" is E1's: another player, or the same one after more
      than 2 s without them. The settle runs from the first round, not from the notice.
    - *Hold and handover*: 3 s (`TokenHoldTicks`); then to the candidate that has had the player
      longest (since it noticed them, or since it last gave up a token on them), then the
      nearest, then the lowest id. A unit that gives a token up on a tick does not take it back
      on that tick.
    - *Where the traits live*: as recommended.
    - *The debugger*: the unit's row ends "· hit token on *player*" while it holds one
      (`AiDebugFrame.HitToken`). It is a field, not a domain condition, so the condition budget is
      unchanged.
    - *Ground bots will duck more*: accepted. It is not measured here: bot-only rounds, and the
      ducking time beside the kill counts, are E8's (§6).
  - **Scenarios**, seeds 1–3 each, on and off from the same build:

    | | on | off |
    |---|---|---|
    | `pacing_fire_discipline`: unit hits per unit round at the seat | 0.0155 (0.0052–0.026) | 0.0967 (0.069–0.119) |
    | … near misses per hit | 41.9 (16.6–89) | 4.73 (3.2–7) |
    | … rounds at the seat · hits · near misses | 192–197 · 1–5 · 60–89 | 42–58 · 4–5 · 16–28 |
    | … tokens taken · most units holding one on the seat · bullet hits without one | 24–36 · 2 · 0 | 0 · 0 · 0 |
    | … the seat's first hit after it was first seen, least, s | 3.6–7.4 | 2.6–2.75 |
    | `pacing_hit_tokens`: unit hits per unit round at the seats | 0.0086 (0.0081–0.0089) | 0.111 (0.092–0.123) |
    | … near misses per hit | 91 (73–104) | 4.36 (3.4–4.88) |
    | … rounds at the seats · hits · near misses | 112–124 · 1 · 73–104 | 81–87 · 8–10 · 34–48 |
    | … tokens taken · most units holding one on a seat · bullet hits without one | 18–26 · 2 · 0 | 0 · 0 · 0 |
    | … a rifleman's rate over the fight, rounds/s | 2.74–2.96 | 7.29–7.37 |
    | … unit grenades thrown | 10 a seed | 0 |

    Against the claims: at the 35 m seat hits per round fall 84 % (to at most 0.026 in a seed,
    under the claim's 0.048, half of off's mean) and near misses per hit rise 8.9-fold (at least
    16.6 in a seed, over the claim's 14.2, three times off's 4.73); at the node they fall 92 %
    from E0's 0.111 and rise 20-fold from E0's 4.46 (claims 0.055 and 13.4). No tick has more than
    two units holding a token on one player. Both scenarios pass on and fail off on the tokens
    taken, hits per round and hits per near miss; `pacing_fire_discipline` fails off on E1's
    two claims as well. The seats live longer on, so the units put more rounds at them. Off,
    rifle fire kills every seat (blows of 20–43), about 4 s into the fight at 35 m and 8–9 s
    in at the node. On, one of the three seats at 35 m dies, 28 s in; at the node all six
    still die, 12–19 s in, each to one grenade's blast (96–136). Unit grenades at the node:
    none a seed off (E0's as well), 3–4 under E1, 10 under E2. They are outside the token
    scheme, and E3's to ration.
  - **Two faults the scenarios found, and fixed before the numbers above.** The first on run
    had bullet hits from units without a token (`hit_token` act 2): three in the 35 m scenario
    (seed 1 ticks 764 and 769, seed 2 tick 2133) and one at the node (seed 2, tick 6326).
    - *The fall.* The three at 35 m were all head hits from ring rounds. A rifle round falls
      about 7 cm below its line by 39 m (`rifle_556`: 340 m/s, with drag), and the guard tested
      a straight line, so a round aimed just over the head dropped onto it. The guard now tests
      the capsule with its top raised by the round's fall at its far side (`MissRing.Guarded`,
      `DropOver`, from `KitReadouts.DropAt`'s integration). Flown tick by tick through the
      integrator, 40 of 10,000 ring rounds guarded as a straight line strike; guarded for the
      fall, none does.
    - *Fire at a place.* The hit at the node came from a rifleman in `DrillHold` firing at a
      place, 19 m from the player it hit, while nobody held a token on them. The first guard of
      place fire turned a round only off a player within 2 m of the place. A place is a guess at
      a player, often their position misjudged along the line to them (TACTICS.md §4.1), so a
      round at it goes on into them. Place fire is now turned off every living ground player
      whose token the unit does not hold. Each body rules out a run of headings, and the round is
      turned to the nearer end of the run it is in: turning it off one body at a time sent it
      back and forth between two players standing side by side. With the place at half to one
      and a half times a player's range, up to 1 m off the line, and a second player 2–8 m from
      the first, 3,323 of 10,000 rounds strike one of them unguarded and none guarded.
  - **Off is unchanged.** With the switch off, `paced` and `tokens` are false, so `ServerFire`
    aims as before; `AssignHitTokens` and `NoteTokenlessHit` return at once. Off, the 35 m
    scenario's rounds, hits and near misses equal E1's off run's in every seed, and the node's
    hits per round are E0's (0.111, 0.092–0.123); its near misses per hit are 4.36
    (3.4–4.88) against E0's 4.46 (3.70–4.88). The suite under off at this commit is recorded
    with E1's and E3's, at the end of E3.
  - **Cost.** One pass over the units a tick for the tokens. Each ring round makes one capsule
    test, plus the fall's integration to the target (about 60 steps at 39 m). A round at a place
    makes one height test a ground player, and works out the fall only for a player whose head
    its line passes over by at most 2 m at their range. (The scenario runs above predate that
    last restriction, which reorders two tests and changes no result: the fall is never
    negative.)
  - **Differences from the plan above.**
    - *Candidates stand.* A unit crouched by its discipline between bursts is not one yet: there
      is no crouch between bursts until the cover rhythm, and E6 adds it.
    - *The guard turns a round horizontally across the line of fire*, keeping its height, rather
      than about the line of aim: a body's axis is upright. It tests the capsule where the lead
      puts it, grown by the lead's length, so the round clears where the player is now as well.
      It also allows for the round's fall (above).
    - *Fire at a place is in the scheme*, guarded off players (above). The gunner's
      `SuppressPoint`, which the discipline leaves to its own rhythm, is guarded as well: the
      tokens apply to every planning unit under the switch.
    - *The scenarios.* `pacing_fire_discipline` stands in for `pacing_squad_vs_stationary`, which
      the riflemen's grenades decide (E1, above). `pacing_hit_tokens` is
      `pacing_squad_takes_node` with `unit_pacing` on and E2's claims; the E0 scenario stays
      E0's baseline, run off.
    - *New on the stream*: `hit_token` (39) — unit, tier, player, holders, meters, waited, act.
      Act 2 is a bullet hit from a unit holding no token on the player: a hit within 10 ticks of
      giving one up counts as the holder's, for a round already in the air, and a grenade's
      damage is not counted (blast damage, outside the scheme).
    - *The settle's state is on `FireDisciplineState`* (`NoticedTick`, `AwaitingFirstRound`,
      `FirstRoundTick`), next to E1's notion of noticing afresh, which it shares.

### E3 — Grenade rationing (0.5 day)

§4.6's grenade row. Done when `pacing_squad_vs_stationary` has no grenade volley, and
`tactics_grenade_behind_wall` still kills the hider in every seed.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4592 passed, 0 failed (4587 at E2; 5 new: 4 in `GrenadeTests`, 1 in
    `SquadBoardTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors. Of five full runs in
    this tree, one failed `HtnDebugTests.PlanningWithHistory_AllocatesNothingOnTheTick` (8,104
    bytes, in the ground bots' planner, which E3 does not touch); it passed alone three times out of three and
    in the other four runs.
  - **What is built.**
    - `GrenadeSim.RationedIntervalTicks`: a unit's wait after a throw, uniform over 4–8 s with
      both ends drawn, seeded by the unit and how many grenades it has thrown this life
      (`GrenadeState.Thrown`); and an `AiReady` that takes the wait.
    - `SquadBoard.MayThrowGrenade` and `NoteGrenade`: a board squad's last throw. A squad opens
      and closes with none noted, so a new squad in a recycled slot may throw at once.
    - `UnitPlanTraits`: `SquadGrenadeTicks` (8 s), `GrenadeIntervalTicks` (6 s) and
      `GrenadeIntervalSpreadTicks` (2 s).
    - The engine half, `UnitManager.Grenades.cs`. `RationsGrenades` is true for a planning unit
      under the switch. `ServerThrow`, the reflex throw, keys its target as `ThrowAtHidden`'s
      candidates are: the player by `GrenadeCandidate.Contact`, a point it is suppressing by
      `GrenadeCandidate.Fired`'s 3 m cell. It refuses a throw at a key another unit of its side
      claimed within 4 s (`GrenadeClaims`), or one its board squad's interval holds, and claims
      and notes after it throws. `ThrowAtHidden` and `SenseGrenade` hold to the squad's interval
      and the unit's seeded wait as well.
  - **The tests test something.** Eighteen rules were removed one at a time: the squad's
    interval, its bound, a unit in no squad, the throw and its tick noted, and a squad not on
    the board; the wait's spread, its seeding by unit and by throw, its top end and its clamp;
    `AiReady`'s wait, its hand and its old form; the contact's key and the claim's 4 s; and the
    three traits. Each failed one or two of the 112 tests of `GrenadeTests`, `SquadBoardTests`
    and `ThrowGrenadeTests` (`docs/engagement/e3-mutations.txt`). The first run left one passing:
    `MayThrowGrenade` checked that the squad was on the board, which cannot matter, since a
    squad closes to its default with no throw noted. That check was removed, and a test was added
    for the same check in `NoteGrenade`, which can matter.
  - **Decisions settled.**
    - *E-D1*: rationing applies with micro-autonomy off. `RationsGrenades` reads the switch and
      whether the unit plans, not its autonomy. Legacy units do not plan and are unchanged.
    - *`SquadGrenadeSeconds`*: 8 s, `SquadGrenadeTicks`.
    - *A unit's interval*: 6 s ± 2 s, uniform, seeded per unit and throw index, as recommended.
    - *Which squad*: the board squad (`SquadBoard.SquadOf`). A unit in no squad is held only by
      its own wait and the side's claims.
    - *A refused throw* spends nothing and starts no wait. The unit fires on and asks again on
      its next scan (`UnitTargetRefreshTicks`).
  - **Scenarios**, seeds 1–3 each. `pacing_grenade_rationing` is new: `pacing_squad_vs_stationary`
    with `unit_pacing` on and E3's claims (no `grenade_volley`; a unit grenade, and the seat
    killed, in every seed). The E0 scenario stays E0's baseline, run off. The columns are from one
    build.

    | | on | off |
    |---|---|---|
    | `pacing_grenade_rationing`: unit grenades a seed | 1 | 6, within 0.15 s |
    | … grenade volley records · most grenades in one | 0 · 0 | 5 · 6, every seed |
    | … the seat's death after the round starts, s · by | 4.0–4.05 · the grenade (108–135) | 3.70–3.77 · rifle fire (20–43 a hit) |
    | `tactics_grenade_behind_wall`: throws at the hidden player a seed · the hider killed | 1 · 3 of 3, at 12.47–12.53 s | 1 · 3 of 3, on the same ticks |
    | `pacing_hit_tokens`: unit grenades a seed · volley records · shortest gap, s | 2 · 0 · 8.0 | — |

    `pacing_grenade_rationing` passes on and fails off on the volley alone. Under E2 the node
    scenario threw 10 grenades a seed, with five-grenade volleys, and each of the six seats
    died to a blast. Under E3 one rifleman threw two a seed, 8.0 s apart: the board squad's
    interval. Five of the six seats died to a blast (97–135); the sixth survived a blast of 94 and
    died to a rifle hit 3.35 s later. E2's claims there still pass: hits per round at most 0.009 against the claim's
    0.055, at most 2 holders, no tokenless hit.
  - **E2's near-miss claim depended on the tick a run starts on.** `pacing_fire_discipline`, which
    throws nothing (35 m), failed it in seed 1 at this build: 5 hits and 37 near misses in 117
    rounds before the seat died at 17.5 s, 0.135 against 0.071. The cause is the harness, not E3.
    A run's first round starts on server tick 9–18, wherever the harness's connection lands, and
    the units' scans and seeded draws follow the absolute tick, so each start tick is its own
    fight. Fifteen runs of the scenario, at `2add057` (E2) and `0947a13` (E3), by start tick:

    | Start tick | Runs at E2 · at E3 | Seeds 1 · 2 · 3: hits / near misses / rounds | Worst seed's ratio | Median seed's |
    |---|---|---|---|---|
    | 9 | 4 · 1 | 5/83/192 · 3/60/197 · 1/89/193 | 0.060 | 0.050 |
    | 11 | 0 · 1 | 5/57/133 · 1/86/216 · 2/102/216 | 0.088 | 0.020 |
    | 13 | 0 · 1 | 5/53/123 · 2/81/208 · 1/92/213 | 0.094 | 0.025 |
    | 14 | 0 · 1 | 5/38/114 · 1/93/229 · 1/99/222 | 0.132 | 0.011 |
    | 17 | 1 · 1 | 4/88/213 · 2/78/223 · 3/93/197 | 0.045 | 0.032 |
    | 18 | 1 · 4 | 5/37/117 · 1/73/209 · 1/82/209 | 0.135 | 0.014 |

    Every run on one start tick fought the same fight, to the round, at either commit. E3 changes
    nothing in a fight without a throw: every check it adds returns its old value until a unit
    has thrown. The per-seed claim (0.071) fails at four of the six start ticks, each time in
    seed 1, where the seat died early (16.8–20.2 s) after few rounds. The claim is now the median
    seed's ratio (`percentile` 50): the plan's "near misses per hit rise at least threefold" in
    the scenario. It passes at every start tick above (at most 0.050). Off it fails, as before:
    0.250, from seeds of 0.143, 0.312 and 0.250 at start tick 9. Every other claim of the
    scenario held in all fifteen runs.
    Making a run start on a fixed tick is a harness change that moves every scenario's fight, and
    the suites are compared across commits by assertion; it is left for E8.
  - **Off is unchanged.** With the switch off `RationsGrenades` is false: `GrenadeReady` is the
    old `AiReady`, the squad holds nothing, and `ServerThrow` neither checks nor writes a claim.
    `ThrowAtHidden` claimed before E3 and still does. Off, `pacing_grenade_rationing` is E0's
    stationary fight: six grenades within 0.15 s of the first sight, and the seat killed by rifle
    fire 2.70–2.77 s after it (E0: 2.7–2.8 s). `tactics_grenade_behind_wall` is the same on and off,
    tick for tick. The suite under off at this commit is recorded with E1's and E2's, below.
  - **Left open.** Under on, a unit throws on the first scan that sees the seat, before E1's
    reaction time lets a round go: the reaction time holds the trigger only. At 25 m that one
    grenade kills the seat 3 s later in every seed. §4.6 lists first fire and grenades
    separately and asks nothing of the throw's timing. Whether the reaction holds the throw as
    well is for E8's playtests.
  - **Differences from the plan above.** The claim is in a scenario of its own,
    `pacing_grenade_rationing`, as E2's are, rather than in the E0 scenario, which stays the
    baseline. `GrenadeSim.ShouldThrow` is unchanged: the rationing sits around it, in
    `AiReady`'s wait, the claims and the board.
  - **The suites of E1–E3**, `--unit-pacing off`, one scenario at a time, each at its phase's
    commit, compared with the baseline's above by assertion. None of the three fails an
    assertion the baseline passed, outside the pacing scenarios.

    | | E1 (`dc9a217`) | E2 (`2add057`) | E3 (`0947a13`) |
    |---|---|---|---|
    | scenarios · pass · fail · refused | 81 · 72 · 8 · 1 | 82 · 71 · 10 · 1 | 83 · 71 · 11 · 1 |
    | the baseline's eight | seven, on the same assertions; `htn_squad_retreats` passes (3 of 4 seeds) | all eight, on the same assertions | all eight, on the same assertions |
    | pacing scenarios that need on, failing off | `pacing_fire_discipline`, `pacing_reaction_to_fire` | E1's two and `pacing_hit_tokens` | E2's three and `pacing_grenade_rationing` |

    Two of the eight move with the start tick (E3, above). `htn_squad_retreats` retreats in 1, 3, 1
    and 1 of 4 seeds at the baseline, E1, E2 and E3. `htn_locker_runner_kit` fails at each commit, on
    values that differ: at the baseline, E1 and E3 the runner took no kit in seed 1; at E2, starting
    on tick 4 against the baseline's 3, it took one in seed 1 and none in seed 2. The kit it took
    reports a primary of 25, `WeaponCatalog.PumpHesh`, the launcher kit's receiver since Loadout
    v2 LR2 (`b89e26a`); the scenario's `events.kit.primary.min == 4` was written before LR2, so
    it fails whenever a kit is taken. That is the scenario's, not E2's: off, E2 takes the path
    it took before (above). It is left as it is, with the other seven.

### E4 — Spacing (1.5 days)

§4.5's units table, and §4.6's drill holders. `Formation.Offset` tests; cover separation and
per-box tests in `CoverTests`; the holders' parity in `SquadDrillTests`. Done when, in
`pacing_squad_takes_node`, the largest group within 5 m at first contact is at most 3, the mean
distance to the nearest squad-mate while engaged is at least 4 m, at most half the holders fire in
any one bound, and `tactics_move_to_node` still captures in every seed.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4624 passed, 0 failed (4592 at E3; 32 new: 11 in `FormationTests`, 15 in
    `SquadDrillTests`, 4 in `CoverTests`, 1 in `UnitHtnTests` and 1 in `AgentEventTests`).
    `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors. Of three full runs in this tree, one
    failed two allocation tests, `HtnDebugTests.PlanningWithHistory_AllocatesNothingOnTheTick`
    (E3 saw it fail once in five) and
    `MarksmanTests.PeekingAndMovingOn_AllocatesNothingOnTheTick_WithThePooledFactory`; both
    passed alone and in the other two runs.
  - **What is built.**
    - `Formation` (new, `Scripts/Sim/Formation.cs`), pure. One axis per squad, from its census
      centroid to the point it walks to. A member's rank is its place across that axis
      (`SquadCensus.AcrossRank`: the squad-mates further to the left, ties to the lower id), and
      its lane runs parallel to the axis at `Offset(rank, count, …)`, `FormationMeters` (5 m)
      from the next. A member walks to the point on its lane `LeadMeters` (10 m) beyond
      whichever is further on of itself and the centroid, and never past the line across the
      shared point: the squad spreads in its first steps, not at the end of its walk, and no
      member turns back to reach its lane. `TryPlace` gives a member with a post of its own
      (`TakePoint`'s `ObjectivePost`) that post once it is within the lead of the point's line.
      `Allows` drops a lane's point inside a cover box, with the body's radius round it, or
      outside a leashed unit's leash.
    - The unit domain marks a walk as one in formation (`UnitIntent.Formation`,
      `FormationPoint`, the shared point): `Advance`, `Support`, `TakePoint` and `EngageFocus`'s
      walk towards its target. The engine (`UnitManager.Formation.cs`, `InFormation`) puts the
      walk on the unit's lane for a unit on foot, its micro-autonomy on, of a board squad of two
      or more, under the switch. A dropped point leaves the walk as it was.
    - `CoverQuery.SquadSeparationMeters` and `SquadPerBox`, and `CoverBoard.TryFindSpot` and
      `FindSpots` overloads that take the squad's claims apart from everyone else's: a
      squad-mate's claim excludes 4 m, anyone else's `ClaimMeters` (1.1 m), and a box with two
      squad-mates' claims beside it (within `AdjacentMeters`, 1.5 m, of its footprint) is
      skipped. The unit's own cover search (`FindUnitCover`) and the drill's ground and bound
      spots (`SquadDrill.Paced`) pass them under the switch. Ground bots' queries pass neither.
    - The drill, paced: open bound points `Formation.OpenRankMeters` (5 m) apart across the
      axis, the trait's 3 m otherwise. `DrillDirective.Covers`: in the bound, the grenades and
      the rush, holder `h` in unit-id order covers when `h` and its half's bound count have one
      parity. A holder that does not cover (`UnitContext.DrillCovers` false) holds its fire
      (`HoldFire`) at anything beyond `RestFireMeters` (10 m, a new trait) and stays crouched.
    - `drill_cover` (40) on the stream: a squad, a bound serial, its holders, how many fired
      while holding, how many fired beyond half (`over`), and how many were told to cover. A
      holder's rounds count from one scan (`UnitTargetRefreshTicks`) after the decision it was
      first seen holding on, and only while it still holds. The first build counted from the
      decision on, into the rush, and reported 5 of 8 holders firing in one rush: it counted
      rounds fired in the scan before a holder read that it rests, and after it had started to
      rush. `baseline.py` reads the record.
    - `[pacing] formation` on the server log, every 30 s while it grows: the unit-ticks whose
      walk was put on a lane, and those whose lane's point was dropped.
  - **The tests test something.** Thirty-nine rules were removed one at a time: the offset's
    spacing, centring, clamp and direction; the lane's lead, where it is measured from, its stop
    at the point's line and its offset; a member's own post; the box and the leash; the rank's
    order, its ties and its squad; the cover search's separation, its squad claims, its per-box
    limit, that limit's bound and what counts as beside a box; the drill's open rank, its
    separation, its per-box limit and the engine's squad claims; the holders' turns (all
    covering, the serial for the half's count, a lone holder, which half first, the unit-id
    order, and unpaced); a resting holder's fire, its crouch and its 10 m; and each of the four
    walks in formation. Each failed at least one of the 381 tests of `FormationTests`,
    `CoverTests`, `SquadDrillTests`, `UnitHtnTests` and `SquadCensusTests`
    (`docs/engagement/e4-mutations.txt`), except two in the first run, and a test was added for
    each (383 tests). *The drill's per-box limit*: no test had a box that could take three of a
    squad 4 m apart (below); the new test has a ten-metre block with the threat off its corner.
    *A lone holder*: no test had a bound with one holder on an odd half's count; the new test
    has two riflemen, whose halves leapfrog one apiece.
  - **Decisions settled.**
    - *The formation's axis*: one per squad, from its census centroid to the shared point, as
      recommended. Lanes are parallel, so they never cross. A member's walk onto its lane can
      cross a neighbour's when they start at different depths: the rank is the order across the
      axis, not along it. `FormationTests` checks members abreast, which never cross.
    - *`FormationMeters`*: 5 m.
    - *A dropped offset*: the walk goes to the shared point (the unit's own point), as before; no
      other slot is searched for. In `pacing_squad_spacing` a lane's point was computed on 4,864,
      5,113 and 4,979 unit-ticks a seed and dropped on 221, 138 and 137 (4.5 %, 2.7 %, 2.8 %).
    - *`SquadSeparationMeters`*: 4 m. *`OpenRankMeters`*: 5 m. *`SquadPerBox`*: 2. A face holds
      slots 1.3 m apart, at most eight (`SlotSpacingMeters`, `MaxSlotsPerFace`): 4 m apart, a
      4 m sandbag wall's face (three slots) takes one of a squad, a face of about 6 m or more
      takes two, and no face takes three. The per-box limit tells only on a box that hides on
      two faces.
    - *Holders' parity*: the half's own bound count, not the serial: with two halves
      leapfrogging, each half holds on every other serial, so the serial's parity would pick the
      same holders every time; its count is `BoundSerial >> 1`. A lone holder covers every bound.
      Of an odd number the larger half covers first (count 0, holders 0, 2, 4, …). Half is
      rounded up: `over` counts holders firing beyond `(holders + 1) / 2`.
    - *A resting holder* fires at a threat within `RestFireMeters` (10 m), as a unit holding its
      fire does within `HoldFireMeters`: the parity rests its fire, not its life.
    - *A person's units with micro-autonomy on*: the same spacing (E-D7). `SpacesSquad` reads the
      switch, the unit's autonomy and its board squad, not its owner.
    - *`WaitForSquad`*: no formation. Without staging it holds, so it walks nowhere; with
      staging it walks to its staging point, which E5 gives posts of their own.
  - **Scenarios**, seeds 1–3 each. `pacing_squad_spacing` is new: `pacing_squad_takes_node` with
    `unit_pacing` on and E4's claims. The E0 scenario stays E0's baseline, run off. The columns
    are from one build.

    | `pacing_squad_spacing` | on | off |
    |---|---|---|
    | largest group within 5 m at first contact | 2, every seed | 7, every seed |
    | nearest squad-mate at first contact, m | 6.21, 6.2, 7.0 | 2.68, 2.65, 2.47 |
    | nearest squad-mate while engaged, mean m (each second) | 9.22–10.1 | 6.2–6.24 |
    | stretches of covering fire (a serial each) · holders firing / holders | 4 · 1/4, 2/4, 4/8, 4/8, every seed | 3 · 3/4, 4/4, 8/8, every seed |
    | the seats' deaths after the round starts, s · by | 12.4–12.7 and 20.5–20.7 · the grenades (108–135) | 7.9–8.2 and 8.6–8.7 · rifle fire (43 a hit) |
    | the node taken by the strategist, s | 29.3–29.7 | 27.2–27.4 |

    `pacing_squad_spacing` passes on, and fails off on the group, the nearest squad-mate and
    the holders. On, the second record under serial 3 is a second grenades phase, entered from
    holding the point without a new bound. The node is taken 2 s later on than off: the seats
    live 4.5 and 12 s longer, under E1–E3.

    `tactics_move_to_node` under on captures the node in 3 of 3 seeds, at 20.3 s, and has no
    assault phase in any, as off. It fails a second claim under on: units kill at least 5 ground
    bots in half the seeds. That claim fails under on at E3 as well. At `84fded5` (E3) and at
    E4 both runs started on the same ticks, so each seed is one fight at both commits until E4's
    first difference:

    | `tactics_move_to_node`, on | E3 (`84fded5`) | E4 |
    |---|---|---|
    | ground bots killed by units, seeds 1 · 2 · 3 | 3 · 4 · 8 | 2 · 2 · 1 |
    | units lost (of 7) | 7 · 7 · 7 | 7 · 7 · 7 |
    | the last unit lost, s | 35.9 · 61.3 · 97.8 | 81.0 · 56.1 · 34.6 |

    Under both, the ground bots counter-attack after the capture. At E3 one hand grenade or HESH
    round killed two or three units on one tick five times, in every seed; at E4 once, a hand
    grenade killing three in seed 2. Three runs at one start tick are three fights, not a
    distribution; whether spacing costs the squad its defence of a node is for E5's permutation test over the
    bot-only rounds and E8's playtests.
  - **Off is unchanged.** With the switch off `SpacesSquad` is false, so a walk ends where it
    did and a cover search takes the old overload; the drill is not `Paced`, so its claims are
    merged as before, its open rank is the trait's and every holder covers. `drill_cover` is
    counted off as on: off, every holder is told to cover, and all of them fired in the rush.
  - **The suite** at `64ee58f`, `--unit-pacing off`, one scenario at a time, compared with the
    baseline's and E3's by assertion: of 84, 71 pass, 12 fail and 1 is refused. The baseline's
    eight fail as at E3, on the same assertions with the same values (`htn_squad_retreats`
    retreats in 1 of 4 seeds; `htn_locker_runner_kit` takes no kit in seed 1). The other five
    are the pacing scenarios that need on: E3's four and `pacing_squad_spacing`, which fails off
    on the group, the nearest squad-mate and the holders, as above.
  - **Differences from the plan above.**
    - *The claims are in a scenario of their own*, `pacing_squad_spacing`, as E2's and E3's are;
      `pacing_squad_takes_node` stays E0's baseline, run off.
    - *The nearest squad-mate is claimed at first contact*, at least 4 m in every seed, not as
      the mean while engaged: that mean is 6.2 m off, above the plan's 4 m, so it would not tell
      on from off.
    - *The lane is ahead of the squad, not at the shared point*: an offset added to the shared
      point alone brings the squad together on the way and spreads it at the end.
    - *`TakePoint`* goes to its post within `LeadMeters` of the point's line, rather than "before
      it is near its post".
    - *New on the stream*: `drill_cover` (40). The engine counts the holders' rounds, not the
      drill.

### E5 — Fire teams on separate axes (2 days)

§4.5's commander table. `CommanderHtnTests`: an assault over `MaxTeamSize` is two board squads;
their staging points are at least 20 m apart and their attack points more than 2 m apart; they
strike on one decision. Done when the bot-only rounds show strikes from two axes wherever two teams
went, and captures, node-time and ground players killed per unit lost are within T8's spread
(a permutation test over the nine rounds, as T8's), so the commander is not crippled.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4648 passed, 0 failed (4624 at E4; 24 new: 22 in `CommanderHtnTests`, 2 in
    `FormationTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors.
  - **What is built.**
    - `Commander.Teams`, the switch: `BotStrategist` sets it each decision to
      `--unit-pacing on` with the side's micro-autonomy on. Off, `FormTeams` returns at once and
      every decision is the one made before E5.
    - `FormTeams`, after `AssignAttacks`: each assault given its target on this decision, alone or
      combined (its squads linked by `Lead`), is split (`Split`) when one of its squads has more
      than `MaxTeamSize` on foot, then, two squads or more, given axes (`Axes`).
    - *The split.* The fewest teams of at most `MaxTeamSize` on foot, as far as free slots go
      with one left for the squad production forms next; sizes one apart at most, the first ones
      the larger. The units on foot are dealt in their order across the way from the target to
      the assault, a contiguous block a team; a heavy gunner is then swapped from a team with two
      to the nearest team with none, for that team's rifleman nearest it. A tank or a technical
      goes with the team whose units on foot are nearest it. The garrison is never split and takes
      no one: it is a team of its own. Each team is an assault squad of its own slot, ready, with
      the task; its strength at formation is its units' strength times their old squad's ratio
      of strength at formation to strength, so a team is as depleted as the squad it came from.
    - *The axes.* Centred on the bearing from the target to the assault's centroid; neighbours
      `AxisSpreadDegrees` (30°) apart, or as far as puts their staging points
      `TeamSeparationMeters` (20 m) apart, and never more than half round the target in all (past
      that the arc widens instead). A team stages on its axis as far out as the assault would
      have staged (`StagingMeters`, 60 m, or where it stands when nearer than 72 m), on the
      navigation mesh (`Commander.Reachable`, `NavigationServer3D.MapGetClosestPoint` in the
      engine half); teams take the axes in their order of bearing from the target, so no two
      walk across each other. Its attack point is the target moved along its axis by a third of
      the zone's radius (a node's capture radius, a ground spawn's 20 m), or further where its
      neighbour's would be within 2.5 m of it, and a metre inside the zone at most; on a contact,
      which has no radius, by the 2.5 m clearance alone (4.8 m at 30°). On a live contact the
      offset follows the contact.
    - `Assembled` counts each unit at its own squad's staging point: one point for a combined
      assault, as before; one a team for teams. All the assault's squads are still counted, so
      they strike on one decision. `TeamStaggerTicks` (0) makes the team in the next slot a wave
      that many ticks after the assault first assembled, whether it still is or not.
    - *Staging posts.* A paced unit of a board squad of two or more with micro-autonomy on waits
      at post `rank` of `count` round its squad's staging point (`Formation.StagingPost`,
      `DefendPosts`), 5 m apart round the ring (`StagingPostMeters`), at least 2.5 m and at most
      10 m from the point (`StagingPostMaxMeters`), the first towards the squad's attack point.
  - **The tests test something.** Forty-two rules were removed one at a time: the switch; forming
    teams once, on the decision the target is given; each rule of the split (never, its size, a
    tank on foot, the free slot, sizes one apart, the order across the way, the gunners, the
    vehicles, the strength at formation, the garrison); each rule of the axes (none, the spread,
    the separation, the half-round limit and its widening, the staging distance, the centring,
    the bearing order, the attack offset, its third, its merge clearance, its limit inside the
    node, a shared axis and its attack point, the navigation mesh, the waves); `Assembled` at the
    lead's staging point and at its own team only; the stagger and its latch; the offset on a
    contact and its reset; the four traits; and the staging posts (on the point, their least and
    greatest radius, their facing). Each failed at least one of the 126 tests of
    `CommanderHtnTests` and `FormationTests` (`docs/engagement/e5-mutations.txt`).
  - **Decisions settled.**
    - *E-D6*: separate axes, `TeamStaggerTicks` 0, as recommended. It is in ticks, as the
      commander's other times are.
    - *`MaxTeamSize`*: 4 on foot; a heavy gunner and a sniper count, a tank and a technical do not.
    - *How an assault is split*: as recommended — the fewest teams, sizes one apart, gunners one
      to a team; nine on foot are 3, 3, 3. Only an assault with a squad of more than four on foot
      is split; a combined assault of squads of four or fewer keeps its squads, each on an axis.
      One slot is always left free. The garrison is never split.
    - *`AxisSpreadDegrees`*: 30°, with the 20 m minimum first at short range, as recommended, and
      the arc no more than half round (five teams 22 m out: 45° apart on an arc of 26.1 m).
    - *Where the arc is centred*: on the bearing from the target to the assault's centroid when the
      order is given, as recommended; with an even number of teams no team keeps today's approach
      exactly, the two middle ones are 15° either side of it.
    - *A staging point off the mesh*: the nearest point on it. A team whose point lands within
      20 m of a neighbour's shares that neighbour's staging and attack points, so the board makes
      the two one squad; the commander keeps both, so each is still counted and pulled back on its
      own strength.
    - *The attack-point offset*: a third of the capture radius is 3.3 m on a 10 m node, which
      leaves neighbours 30° apart 1.7 m apart, inside the board's 2 m merge radius; the offset is
      raised to clear it by 0.5 m (4.8 m at 30°), and kept a metre inside the node.
    - *`StagingPostMeters`*: 5 m, as recommended, on a ring of at most 10 m: fifteen units 5 m
      apart would stand on 11.9 m, which leaves no room for a unit's arrival inside 12 m.
    - *Strength, Resupply and Refill per team*: per team, as recommended: a team is a commander
      squad.
    - *The debugger budget*: the commander domain is unchanged, 24 nodes and 16 conditions (8
      preconditions, 8 executing); the unit domain is 217 of 255.
  - **Bot-only rounds**, `docs/engagement/bot_rounds.json`, seeds 1–9: under on at E5 and at E4
    (`64ee58f`), beside E0's under off (`df5a6a6`, above). `docs/engagement/compare.py` (new)
    prints each measure's mean and range for two sets of rounds and a two-sided permutation test
    of the difference of their means over all 48,620 splits of the eighteen rounds
    (`python3 compare.py '<first>' '<second>'`, run in `docs/engagement`). The two group
    measures are `baseline.py`'s, tested the same way.

    | Per round, mean (range) | E0, off | E4, on | E5, on | p: E5 against E0 · E4 |
    |---|---|---|---|---|
    | Nodes captured | 3 (3–3) | 3.33 (2–4) | 3 (1–4) | 1.000 · 0.578 |
    | Share of node-time held | 0.622 (0.558–0.711) | 0.559 (0.235–0.693) | 0.505 (0.034–0.762) | 0.201 · 0.592 |
    | Ground players killed per unit lost, a round's | 2.99 (1.43–6.25) | 1.29 (0.72–2.38) | 1.18 (0.857–1.72) | < 0.001 · 0.598 |
    | Ground players killed | 50 (50–50) | 38.6 (18–50) | 35.4 (13–50) | < 0.001 · 0.594 |
    | Strategist units lost | 19.8 (8–35) | 31.2 (21–41) | 29.7 (15–38) | 0.013 · 0.646 |
    | Strategist wins inside 6 min | 9 of 9 | 2 of 9 | 1 of 9 | |
    | Infantry trained | 44.4 (32–58) | 48.7 (35–61) | 46 (19–60) | 0.793 · 0.658 |
    | Hits per round at a ground player | 0.208 (0.185–0.223) | 0.105 (0.070–0.150) | 0.108 (0.093–0.128) | |
    | Assaults on a node by two squads or more | 1.67 (1–2) | 2.33 (1–5) | 2.44 (1–6) | 0.304 · 1.000 |
    | … from two axes or more | 0 | 0 | 2.44 (1–6) | < 0.001 · < 0.001 |
    | Largest group within 5 m at first contact, mean | 2.65 (1.96–3.33) | 2.03 (1.42–3.09) | 1.61 (1.07–2.16) | < 0.001 · 0.070 |
    | First contacts with a group over 3 | 10.4 (1–20) | 5.78 (0–15) | 4 (0–12) | 0.020 · 0.504 |

    *Strikes from two axes wherever two teams went*: every assault on a node by two squads or
    more, 22 in the nine rounds, struck from as many axes as squads, neighbours 30° apart; none
    of E4's 21 did, nor any of E0's 15. Of the strikes by two squads or more on one tick, at a
    node or not, none at E5 shared a point (0 of 25); at E4 21 of 22 did, at E0 15 of 16.

    *Within the spread*: against E4 on, no measure moves but the axes (p 0.578 or more).
    Against E0 off, captures (p 1.000) and node-time (0.201) hold, and ground players killed per
    unit lost does not: 1.18 against 2.99. It fell before E5: E4 on against E0 off is 1.29,
    p 0.001, with ground players killed 38.6, p 0.002. E1–E4 are built to land fewer hits, and
    do: 0.105 and 0.108 hits per round at a ground player against E0's 0.208. The strategist
    wins inside the time less often because the ground force runs out of its 50 tickets less
    often. Whether the pacing as a whole leaves the commander too weak is E8's criterion,
    against off; E5 alone does not move it.

    E5's lowest node-time, 0.034, is round 8: the ground bots took all three nodes in the first
    56 s; the commander struck node 1 with two teams at 148 s and at 295 s, was driven back each
    time, and took it at 324 s. E4's lowest is 0.235.
  - **Off is unchanged.** `Teams` is false, so `FormTeams` returns at once. Every squad of a
    combined assault has the lead's staging point, so `Assembled` at each squad's own point is
    the count at the lead's, as before. `Wave` is 0 and `AttackOffset` zero for every squad, and
    the staging posts are under `SpacesSquad`, which reads the switch.
  - **The suite** at `1f7738b`, `--unit-pacing off`, one scenario at a time, compared with E4's
    by assertion: of 84, 72 pass, 11 fail and 1 is refused. Seven of the baseline's eight fail as
    at E4, on the same assertions with the same values; `htn_squad_retreats` passes, retreating
    in 2 of 4 seeds (1 at E4; 1, 3, 1 and 1 at the baseline and E1–E3: it moves with the start
    tick). The other five are E4's pacing scenarios that need on.
  - **Left open.** *Sweeps*: with nothing known, each squad given an attack on one decision is
    sent to the same ground spawn (legacy's sweep, `CommandTarget.Sweep`). Those are separate
    assaults, not one the commander combines, so `FormTeams` does not take them as one; their
    orders have one point, and the board makes them one squad (`SquadBoard.MergeRadiusMeters`),
    which walks to its staging point as one group. Stage orders giving two to five squads one
    spawn point: 76 at E0 off, 18 at E4 on, 50 at E5 on, where an assault's teams are each sent
    on afterwards. None of them struck together on one tick at E5. Giving a sweep's squads axes,
    or a spawn each, is outside §4.5, which splits an assault.
  - **Differences from the plan above.**
    - *`TeamStaggerTicks`*, in ticks as the commander's other times are, rather than
      `TeamStaggerSeconds`.
    - *A staging point within 20 m of a neighbour's* shares that neighbour's axis, its staging
      and attack points, rather than merging the two teams: the board makes them one squad, and
      the commander keeps both, each counted and pulled back on its own strength.
    - *The attack-point offset* is a third of the capture radius or more: as far as clears the
      board's merge radius by 0.5 m between neighbours, and at least a metre inside the node.
    - *The arc* is at most half round the target; past that its radius widens.
    - *The staging posts* are on a ring of at most `StagingPostMaxMeters` (10 m), so the posts
      of a squad of more than twelve are nearer each other than 5 m.
    - *Files*: `SquadBoard`, `SquadCensus` and `ForceRatio` are unchanged. The posts are
      `Formation.StagingPost` over `DefendPosts`, set in `UnitManager` from two traits of
      `UnitPlanTraits`.
    - *New measures*: `baseline.py`'s assaults on a node and their axes, and `compare.py`.

### E6 — The cover rhythm (1.5 days)

§4.3. Done when, in `pacing_squad_vs_stationary`, riflemen behind a low wall are crouched for
50–70 % of the fight, the plan does not leave "engage from cover" during a pause (a test and the
event stream), and `tactics_react_to_fire` and `sandbag_cover` pass.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4680 passed, 0 failed (4648 at E5; 32 new: 18 in `UnitHtnTests`, 6 in
    `FireDisciplineTests`, 2 in `SquadDrillTests`, 2 in `PacingCountersTests`, and 1 each in
    `ReactToFireTests`, `EscortTests`, `AgentEventTests` and `ScenarioTests`).
    `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors.
  - **What is built.**
    - `FireDiscipline`, pure. `FirePhase.Rising` (4) and the trait `RiseTicks`
      (`UnitDefinition.RiseSeconds`, 0.3 s on the rifleman and the heavy gunner, 0 on every other
      kind). `Step` takes `rhythm`: a pause that ends while the unit keeps the rhythm, its kind
      with a rise, becomes `Rising` for `RiseTicks`, standing and not firing, then `Ready` and the
      burst. Out of the rhythm, or with no rise, it fires on the ticks it fired on before (a
      test). `Down(state, tick)`: a pause that has not ended. `KeepsTarget(down, state, tick)`:
      last tick it was down by the rhythm and the pause still runs. A player newly seen while
      rising is reacted to as one seen in a pause: the rise counts as pausing, and a reaction that
      outlasts it is waited out.
    - The unit domain marks the rhythm (`UnitIntent.Rhythm`): set in `Perform` when the unit is in
      a spot behind a low wall for its task, micro-autonomy on. Under `HoldCover` and
      `HoldPointCover` the spot is its `Cover` spot (`In`) and `CoverLow`; under `ReturnFire` its
      `FireCover` spot and `FireCoverLow`; under `DrillFirePosition` and `DrillHold` its drill spot
      (`DrillSpot` `In`), covering, and `DrillLow`. Every other task, `GuardBuilder` with it,
      leaves it false, and on the way to a spot it is false. The engine sets the three `…Low`
      facts from the spot it found (`CoverSpot.Low`); the drill's from the box that protects its
      spot from the threat (`SenseDrill`).
    - The engine half (`UnitManager`): `unit.Rhythm` is the switch, a unit not hunting, the
      plan's `Intent.Rhythm`, and a kind with a rise; `unit.RhythmDown` is that and `Down`. The
      posture is crouched for `Intent.Crouch` or `RhythmDown`, so the planner's crouch still wins
      and the rhythm only adds one. `ServerFire` passes `rhythm` to `Step`.
    - *Keeping the target.* `AcquireTarget`, for a unit down by the rhythm whose pause has not
      ended, keeps its player while that player is alive, on the other team and within the unit's
      acquisition range, without a ray; when it does look, it measures from the standing eye
      (`StandingEye`). The plan therefore sees its target through the pause and stays in its task.
    - *Cover first.* `UnitContext.TakesCoverFirst`: under the switch, micro-autonomy on, a
      rifleman under an attack, a defend or no order, with rounds, whose target is beyond
      `CoverFirstMeters` (20 m, `UnitPlanTraits`). The scan sets `CoverFirst`; `HoldCover`'s
      operator then holds where it stands until the unit has fired a burst since the task began
      (`Bursts`, the discipline's `BurstIndex`, against its count at `Begin`), then walks to its
      spot. No new condition: the unit domain is still 217 of 255.
    - *Hit tokens.* A unit crouched by the rhythm is a candidate (`TokenCandidateOf`); one
      crouched for anything else is not, as at E2.
    - *Counting.* `UnitFireTally` counts the ticks a unit kept the rhythm, those crouched, and
      each tick its plan's goal changed while it was down by the rhythm with the player it last
      fired at alive (`LeftWhileDown`). `cover_rhythm` (41) on the stream, sent with `unit_fire`
      once a unit has kept the rhythm: unit, tier, `left_down`, `rhythm_seconds`,
      `crouched_seconds`. The harness's `pacing.rhythm_seconds`, `pacing.rhythm_share` and
      `pacing.left_down` read each unit's last record; `baseline.py` reads them too.
    - `pacing_cover_rhythm` (new): six riflemen ordered to defend a line, each 3 m behind a 4 m
      sandbag wall of its own, 30–32 m from a player in heavy armour standing still in the open.
  - **The tests test something.** Forty-two rules were removed one at a time: the rise (never,
    out of the rhythm too, firing while rising, as long as a tick, not clamped); `Down` (any
    phase, through the pause's last tick); keeping the target (without being down, whenever it
    was down); a reaction during the rise (not kept, not waited out); the rhythm (never, with
    micro-autonomy off, on the way to cover, behind a tall box, not on a point, not returning
    fire, returning fire behind a tall box, not in a drill, a drill spot in the open, an escort
    too, not kept by the plan); the drill's low spot; cover first (never, no burst counted, the
    burst count not taken at `Begin`, not sensed, not paced, micro-autonomy off, any doctrine,
    any order, dry, at 20 m exactly, 25 m); the tally (the rhythm, any crouch in it, `left_down`
    counted and sent, a record kept by ticks only); and the summary (its crouched seconds, a share
    of nothing, every record summed rather than the last). Each failed at least one of the 564
    tests of `FireDisciplineTests`, `UnitHtnTests`, `ReactToFireTests`, `SquadDrillTests`,
    `EscortTests`, `PacingCountersTests`, `ScenarioTests` and `AgentEventTests`
    (`docs/engagement/e6-mutations.txt`). *The domain test the issue asks for*:
    `ThroughItsPauses_ThePlanStaysInEngageFromCover_OnlyWhileItKeepsItsTarget` runs a unit in
    `HoldCover` behind a low wall for 10 s through its discipline, a scan every
    `UnitTargetRefreshTicks`. With the rule (the target kept while down, the scan from the
    standing eye) the plan is in `HoldCover` on every tick it is down, and it is down for 50–70 %
    of the ticks; without it (the scan from the crouched eye, which loses the player behind the
    wall) the plan leaves `HoldCover` while down. `KeepsTarget` itself has a test of its own
    (`TheTarget_IsKeptWithoutLooking_OnlyWhileDownByTheRhythm_AndThePauseLasts`).
  - **Decisions settled.**
    - *`RiseSeconds`*: 0.3 s, as recommended. The discipline alone, twenty riflemen for 60 s at a
      player in sight: 2.330 rounds/s each, the model's 2.33 (§4.3; the issue's 2.11 is not the
      model's), and down 0.572 of the time.
    - *`CoverFirstMeters`*: 20 m, as recommended. A target at 20 m exactly is not beyond it.
    - *`UnitCoverSearchMeters`*: unchanged, 10 m. In `pacing_squad_vs_stationary` no rifleman
      reaches a spot, at any radius: the one box is the player's own wall, 23.6 m off, on the player's side.
      In `pacing_cover_rhythm` all six do. In the bot-only rounds riflemen were in a cover spot
      for 2.7 % of their engaged time, against 1.9 % at E5 and at E0 (p 0.342 and 0.519, below);
      the criterion is the scenario's, which a larger radius does not change, so the radius stays.
    - *Which tasks*: the five, as recommended; `GuardBuilder` does not (`EscortTests`).
    - *Tall cover*: out of scope, as recommended. A spot behind a tall box sets no `…Low` fact,
      so the unit stands through its pauses as before (`ReactToFireTests`).
    - *Hit tokens while crouched*: a unit crouched by the rhythm stays a candidate and keeps its
      token for E2's 3 s hold. In `pacing_cover_rhythm` the player's two tokens were given 180
      ticks apart in every seed (ticks 74, 254 and 434 in seed 1), not at each pause, which comes
      about every 96 ticks.
  - **The scenarios.**

    | | on | off |
    |---|---|---|
    | `pacing_cover_rhythm` | **pass**: each rifleman fought 6.17, 6.48 and 5.80 s before the player died; in the rhythm 28.4–31.5 of the six riflemen's 34.8–38.9 s a seed (0.788–0.817), crouched for 0.623–0.646 of it and 0.509–0.516 of all; `left_down` 0; 87–96 rounds at the player | **fail**, as it should: each fought 0.50, 0.40 and 0.60 s; no rhythm; 24–36 rounds at the player |
    | `tactics_react_to_fire` | pass | pass |
    | `sandbag_cover` | fail: `exposed` alive at tick 783 in seed 12 | pass |

    The riflemen out of the rhythm, a fifth of their time, are firing their first burst and
    walking the 3 m to their walls (cover first). The fight is short because the player dies:
    six riflemen in the rhythm kill the player in about 6 s at 30 m, six on full auto in about 0.5 s.

    *`pacing_cover_rhythm` without the rule that keeps the target* (the build above with that rule
    removed, the scan from the crouched eye): `left_down` 28, 35 and 33 by seed; in the rhythm
    8.7, 6.4 and 5.8 s; crouched 0.755, 0.644 and 0.805 of it. That is T4's loop in the engine:
    each pause, the scan loses the player behind the wall, Contact leaves own, the plan leaves
    `HoldCover`, and the unit stands up out of the rhythm. With the rule: 0 in each seed.

    *The eight `pacing_*` scenarios under on at E6*: seven pass. `pacing_squad_vs_stationary`
    fails `pacing.rounds_at` and `pacing.fire_rate` as at E1 (above): the squad's one grenade
    (E3) kills the seat peeking over its wall 0.7 s into the fight, before a burst; 0, 1 and 1
    rounds by seed. It is E0's scenario, run off. None of its riflemen has a wall of its own, so
    none keeps the rhythm.

    *`sandbag_cover` under on* fails in seed 12 at every phase from E1: at E1 (`dc9a217`), E2
    (`2add057`), E4 (`64ee58f`), E5 (`1f7738b`) and E6 alike; at E0 (`df5a6a6`) it passes. It gives
    one rifleman 12 s to kill a player crouched in the open 30 m off. In seed 12 at E0 it fires 42
    rounds at that player and hits 5 times, which kills; at E6 it fires 30 and hits 3 times, the
    first 5.0 s after it saw the player, who lives. The scenario was written for full-auto fire, and passes
    under off at every phase. It is E1's bursts and reaction time, not the rhythm; E8 decides on
    it with the rest of the suite under on.
  - **Off is unchanged.** `unit.Rhythm` reads the switch, so under off no unit is down by the
    rhythm, `Step` never rises, `AcquireTarget` keeps nothing, and the posture is the plan's.
    `TakesCoverFirst` reads the switch, so `HoldCover` walks to its spot at once, as before.
  - **The suite** at `4fe9091`, `--unit-pacing off`, one scenario at a time, compared with E5's
    by assertion: of 85, 71 pass, 13 fail and 1 is refused. The baseline's eight do as at the
    baseline, on the same assertions with the same values: `htn_commander_trains` is refused and
    the other seven fail, `htn_squad_retreats` among them, which retreats in 1 of 4 seeds (2 at
    E5, where it passed; it moves with the start tick, above). The other six are the pacing
    scenarios that need on: E5's five, on the same assertions, and `pacing_cover_rhythm`, which
    fails off on the rhythm, as above.
  - **Bot-only rounds**, `docs/engagement/bot_rounds.json`, seeds 1–9, under on at E6, beside
    E5's under on and E0's under off (above), `compare.py`; the cover measures are `baseline.py`'s,
    tested the same way.

    | Per round, mean (range) | E0, off | E5, on | E6, on | p: E6 against E0 · E5 |
    |---|---|---|---|---|
    | Nodes captured | 3 (3–3) | 3 (1–4) | 3.67 (2–6) | 0.206 · 0.320 |
    | Share of node-time held | 0.622 (0.558–0.711) | 0.505 (0.034–0.762) | 0.526 (0.081–0.748) | 0.259 · 0.857 |
    | Ground players killed per unit lost, a round's | 2.99 (1.43–6.25) | 1.18 (0.857–1.72) | 1.10 (0.80–1.55) | < 0.001 · 0.578 |
    | Ground players killed | 50 (50–50) | 35.4 (13–50) | 32.2 (17–49) | < 0.001 · 0.598 |
    | Strategist units lost | 19.8 (8–35) | 29.7 (15–38) | 29.2 (19–41) | 0.030 · 0.927 |
    | Strategist wins inside 6 min | 9 of 9 | 1 of 9 | 0 of 9 | |
    | Hits per round at a ground player | 0.208 (0.185–0.223) | 0.108 (0.093–0.128) | 0.103 (0.083–0.135) | < 0.001 · 0.480 |
    | Riflemen crouched, share of engaged s | 0.013 (0.001–0.043) | 0.047 (0.014–0.106) | 0.064 (0.025–0.086) | < 0.001 · 0.150 |
    | Riflemen in a cover spot, share of engaged s | 0.019 (0–0.093) | 0.019 (0.001–0.054) | 0.027 (0–0.053) | 0.519 · 0.342 |
    | Riflemen in the rhythm, share of engaged s | 0 | 0 | 0.030 (0–0.070) | |

    *The rhythm in the rounds*: riflemen kept it for 3.0 % of their engaged time, about the time
    they spent in a spot behind cover (2.7 %): it needs a low wall, and few of these fights are
    behind one. Units in it were crouched for 0.60 of it (0.34–0.68 by round), as in the
    scenario. Against E5 no measure moves (p 0.150 or more); against E0 off, ground players killed
    per unit lost and hits per round are lower, as at E5.

    *Plans that left their task while down*: 10 in the nine rounds (0–3 a round), against 0 in
    the scenario. Nine are a fire team's drill (§5.5) moving a unit on from a step that keeps the
    rhythm: to bound (six), to hold, to a fire position and to ground (one each), on the drill's
    turn. The tenth followed fire felt 0.4 s before, with no tactic on the stream. None is the
    scan losing its target, which without the rule left a task 28–35 times a seed in
    `pacing_cover_rhythm`. The counter counts every change of goal while down; a drill's turn
    is the drill working.
  - **Differences from the plan above.**
    - *A scenario of its own*, not `pacing_squad_vs_stationary`, whose riflemen have no wall
      (E0, above). In a first version, with walls and the defend's point 33 m from a player
      peeking over a wall, the leash (20 m round the anchor, for the unit and for its target)
      kept every rifleman in `HoldPost`, a task that keeps no rhythm, and the peeking player drew
      a grenade. `pacing_cover_rhythm` puts the defend's point between the lines and the player in
      the open, standing still, in heavy armour: without armour the player died in 3.5 s.
    - *`left_down`* counts a plan leaving its task while down only while the player it last fired
      at is alive: at that player's death every unit leaves its task, which is the fight ending,
      not the loop (the first count read 3 in a seed, all on the kill).
    - *Only a kind with a rise keeps the rhythm*: the rifleman and the heavy gunner. A kind with
      `RiseSeconds` 0 would stand and fire on one tick, which §4.3 does not want.
    - *Cover first needs rounds left*: a dry rifleman has no burst to fire first.
    - *New on the stream*: `cover_rhythm` and its three summaries, to read the done-when from the
      event stream.
    - *Files*: `Scripts/Sim/Cover.cs` and `CoverTests` are unchanged; the low facts come from the
      `CoverSpot.Low` the engine already had.

### E7 — Ammunition and the dry unit (1 day)

§4.4, with `MaxRounds` set from E0–E6's rounds fired per life. Done when no unit walks for
resupply on rounds alone, a dry unit is never a drill's base, and a squad that has fired its load is
pulled back by the commander in the bot-only rounds.

- **Result — built, behind `--unit-pacing on`.**
  - `dotnet test`: 4724 passed, 0 failed (4680 at E6; 44 new: 13 in `UnitHtnTests`, 8 in
    `SquadDrillTests`, 8 in `TrainedUnitResourceTests`, 7 in `AmmunitionTests`, 4 in
    `CommanderHtnTests`, and 1 each in `GunnerTests`, `ReactToFireTests`, `AgentEventTests` and
    `PacingCountersTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors.
  - **What is built.**
    - *The paced load.* `UnitDefinition.PacedMaxRounds`, carried under the switch in place of
      `MaxRounds` (`Ammunition.FullFor`; zero carries `MaxRounds`): 90 on the rifleman, three of its
      rifle's magazines, and 300 on the heavy gunner, two of its belts; zero on every other kind
      (`TrainedUnitResourceTests`). `Unit.PacedLoad` is set when the unit is made, from the switch
      on the authority; units made before the first server tick resolve it there. The strategist's
      client learns it from the top bit of `ServerAmmoState`'s count (`AmmoStateCodec.PacedBit`;
      `SimConfig.MaxUnits` is 64, so the bit was free), and its card reads the paced load as full. A
      payload from before reads as unpaced; no payload grows.
    - *No trips on rounds alone.* `UnitSense.Paced`: under the switch `AmmoLow` no longer sets
      `Wounded`; health still does. Rearming inside a source's reach (`ServerResupply`) is
      unchanged.
    - *`UnitFact.Dry`*, after `Guard`: no rounds and not reloading (`Unit.IsDry`), sensed under the
      switch for a unit that plans (`DryPaced`). `HtnSchema` names it.
    - *No target.* `UnitContext.PicksNoTarget(dry, autonomy)`: under micro-autonomy a dry unit's
      `AcquireTarget` and its suppression fallback pick nothing, so its plan sees no target of its
      own; a dry heavy gunner senses no places to suppress (`SenseWeapon`), from the tick it runs
      dry until its first scan with rounds; and a dry unit fired upon answers nothing (`FireBack`):
      it runs for cover without firing and stays crouched in it, where `ReturnFire` stood it up for
      the two seconds after each round.
    - *The "dry" method*, below resupply and above build: [MicroAutonomy=on ∧ Doctrine≠none ∧ Dry ∧
      Cover≠none] `TakeCover` {Dry, Cover≠none}. `TakeCover`'s operator, for a dry unit in its spot,
      crouches and holds. The engine finds the spot for a dry unit with no target from where it was
      fired from, or from its nearest contact (`SenseCover`), within `UnitCoverSearchMeters`, under
      an attack, a defend or no order, and inside the order's leash. Under a move the engine gives
      no cover, so a dry unit goes with its squad.
    - *The drill.* `DrillMember.TakesPart` takes `dry`: the engine hands `DrillRoles.Assign` a dry
      member as taking no part, so it is never the base and the riflemen bound without it.
    - *The squad.* `ForceRatio.Strength(cost, health, dry)` counts a dry unit at `DryStrengthShare`
      (0.25) of itself, in `CommandUnit.Strength` and on the zone board. A squad at full health then
      reads below `ResupplyShare` (0.6) once more than 53 % of its strength is dry, and the
      commander's Refill (goal 7) sends it to a truck, or home.
    - *Counting.* `unit_dry` (42): unit, tier, its full load, the rounds it had fired that life,
      where it was; once a run, again after a fill (`UnitFireTally.WentDry`). `squad_refill` (43):
      the commander sent a squad to fill up, with its members on the field, how many are dry and its
      strength share. `baseline.py` reads both, and the rounds per life of riflemen and heavy
      gunners.
    - The unit domain is 102 tasks and 223 conditions of 255 (99 and 217 before; `AI_DEBUG.md`
      §3.1).
  - **The tests test something.** Thirty-four rules were removed one at a time: the paced load
    (ignored, carried off too, a paced zero carried); the header's bit (never written, a lower bit,
    not masked, never read); a dry unit's strength (whole, half, nothing); the drill (a dry unit
    takes part); the fact (never sensed); resupply (rounds alone send under the pacing, rounds alone
    never send); the target (none with micro-autonomy off too, always picked); a dry gunner's
    suppression; a dry unit's fire back; cover (a dry unit in it not held, held standing); the
    method (none, above resupply, micro-autonomy off too, any doctrine, with no cover in reach, not
    ended by rounds, not ended when cover goes); the tally (dry every tick, never filled); and the
    events (each schema's fields swapped, each default, the harness's fields). Each failed at least
    one of the 781 tests of `UnitHtnTests`, `GunnerTests`, `ReactToFireTests`, `SquadDrillTests`,
    `CommanderHtnTests`, `AmmunitionTests`, `AgentEventTests`, `PacingCountersTests`, `EscortTests`,
    `ScenarioTests` and `HtnDebugTests` (`docs/engagement/e7-mutations.txt`). The issue's domain
    tests: `UnderThePacing_RoundsAlone_NeverMakeAUnitWounded` fails without the resupply rule,
    `ADryUnit_WithCoverInReach_TakesIt_StaysDownInIt_AndLeavesItWithRoundsAgain` without the method
    or the fact, and `ADryGunner_IsNeverTheBase_TheRiflemenGoInHalves` without the drill's;
    `UnderThePacing_ASquadMoreThan53PercentDry_AtFullHealth_IsSentToATruck` without the quarter. In
    the first run one survived, the method's executing condition on cover: without it a dry unit
    whose cover was lost walked to a friend rather than back to its order.
    `ADryUnit_WhoseCoverIsLost_GoesBackToItsOrder_RatherThanToAFriend` was added for it.
  - **Decisions settled.**
    - *E-D5, the rifleman's load*: 90, three magazines. Rounds fired in a rifleman's life in the
      bot-only rounds, every life (one still alive at the round's end counts what it had fired):

      | | lives | mean | median | 95th percentile | most | 90 or more | 120 or more | 150 or more |
      |---|---|---|---|---|---|---|---|---|
      | E0, off, full auto | 242 | 42.7 | 30.5 | 122 | 185 | 34 | 13 | 2 |
      | E5, on | 311 | 24.9 | 20 | 68 | 114 | 3 | 0 | 0 |
      | E6, on | 317 | 25.1 | 19 | 73 | 147 | 6 | 5 | 0 |

      With bursts a life fires about half what it did, and few fire many: of the 628 lives of E5 and
      E6, none would have run dry at 150, five at 120 and nine at 90. The load paces only through
      the lives that run it dry (§4.4: a squad that has fired it withdraws), so the range's floor,
      which binds most, is taken. 90 rounds is 39 s of fire at the rhythm's 2.33 rounds a second.
    - *E-D4, dry units*: as recommended. No trip on rounds alone; a dry unit counts a quarter.
    - *`DryStrengthShare`*: 0.25. In `CommanderHtnTests` a squad of four riflemen at full health
      with two dry reads 125 of its 200 (0.625, not depleted) and with three 87.5 (0.44, depleted,
      sent to the truck): half its strength dry is under 53 %, three quarters over it.
    - *E-D7, a person's riflemen*: yes. The load is the kind's, whoever orders the unit: under the
      switch every strategist unit carries it, and a person playing the strategist brings them back
      to a truck for rounds. A balance change for that seat, recorded here.
    - *The heavy gunner's load*: 300, two belts. Recommended was unchanged unless its rounds per
      life showed it outlasting fights, and they do: of 93 gunner lives in E0, E5 and E6 none ran
      its 600 dry (the most 444), and the median fired 88–121 rounds, a fifth of it. At 300, four of
      the 65 lives under on would have run dry (315, 360, 365 and 444).
    - *A dry unit and its squad's assembly*: unchanged. It moves with its squad under a move and
      counts towards `Assembled`; `SquadCensus` is not touched.
    - *The condition budget*: six conditions, 223 of 255.
  - **`pacing_dry_squad`** (new), seeds 1–3, at `df40e89`: an HTN commander's four riflemen, 35 m
    from a driver in a 4x4 whose hull stops the rounds (3 of its 600 a hit), and a supply truck 30 m
    behind them.

    | | on | off |
    |---|---|---|
    | `pacing_dry_squad` | **pass**: each rifleman ran dry at 90 rounds (`unit_dry`, `full` 90), 32.0–34.8 s in, and its engaged time grew no more after its first tally record after that (5–58 ticks after; the records are a second apart); 0.22–0.42 s after the last ran dry the commander sent the squad home (`squad_task` goal 1, to (100, −86)) in each seed; the 4x4 stood | **fail**, as it should: no unit ran dry, a rifleman had fired 97–99 rounds when the 4x4 burned 17.15–17.35 s in, and no squad was sent back |

    The squad goes back by its commander's FallBack, not Refill: a squad of four dry riflemen is at
    a quarter of its formation strength, under `RetreatShare` (0.4), with the driver inside
    `EnemyNearMeters` (40 m), and the retreat method is above resupply in the commander's domain.
    Its fallback point is home, whose barracks is a supply source (NETCODE.md §10.7), so it is
    filled there. A squad with some members still firing, above 0.4, or with no enemy near, is sent
    to a truck by Refill instead (`CommanderHtnTests`).
  - **Bot-only rounds**, `docs/engagement/bot_rounds.json`, seeds 1–9, under on at `df40e89`, beside
    E6's under on and E0's under off (above), `compare.py`; the ammunition and squad measures are
    `baseline.py`'s and the `squad_task` stream's, tested the same way.

    | Per round, mean (range) | E0, off | E6, on | E7, on | p: E7 against E0 · E6 |
    |---|---|---|---|---|
    | Nodes captured | 3 (3–3) | 3.67 (2–6) | 3.33 (3–4) | 0.206 · 0.652 |
    | Share of node-time held | 0.622 (0.558–0.711) | 0.526 (0.081–0.748) | 0.696 (0.619–0.751) | 0.008 · 0.038 |
    | Ground players killed per unit lost, a round's | 2.99 (1.43–6.25) | 1.10 (0.80–1.55) | 1.31 (0.70–1.79) | < 0.001 · 0.175 |
    | Ground players killed | 50 (50–50) | 32.2 (17–49) | 46.3 (38–50) | 0.009 · 0.006 |
    | Strategist units lost | 19.8 (8–35) | 29.2 (19–41) | 37.7 (28–54) | < 0.001 · 0.076 |
    | Strategist wins inside 6 min | 9 of 9 | 0 of 9 | 3 of 9 | |
    | Hits per round at a ground player | 0.208 (0.185–0.223) | 0.103 (0.083–0.135) | 0.114 (0.099–0.133) | < 0.001 · 0.128 |
    | Rounds per life, riflemen who died | 45.1 (23.2–68.9) | 24.2 (17.4–32.6) | 29.7 (22.4–55.1) | 0.040 · 0.132 |
    | Riflemen's lives at 90 rounds or more | 3.78 (0–8) | 0.67 (0–3) | 1.11 (0–6) | 0.039 · 0.723 |
    | Squads sent to fill up (`squad_task` goal 7) | 5.89 (2–10) | 5.11 (1–10) | 6.44 (2–13) | 0.741 · 0.400 |
    | Squads sent back (`squad_task` goal 1) | 0.67 (0–2) | 3 (0–5) | 2.33 (1–4) | 0.003 · 0.451 |
    | Units run dry | 0 | 0 | 0.22 (0–1) | |
    | Ammunition-only trips | 0 | 0 | 0 | |

    *The done-when in the rounds.* No unit walked for resupply on rounds alone (`ammo_trip`), as at
    E0 and E6, where a rifleman was low only below 52 of its 210 rounds and none fired 150 in a
    life. Two riflemen ran dry at 90 rounds, one each in rounds 2 and 7, of 339 units lost; they
    died 0.1 s and 2.1 s after. The second was engaged for at most 9 ticks after it ran dry; neither
    started a tactic or a drill step after (`unit_task`). Eight other lives fired 92–151 rounds,
    filled at a source before they ran dry. No heavy gunner ran dry (the most in a life, 289). No
    squad fired its load, so none was pulled back for it: the commander sent squads to fill up 58
    times (2–13 a round), none with a member dry (`squad_refill`), about as often as at E0 and E6,
    for their losses. The done-when's last clause, a squad that has fired its load pulled back by
    the commander in the bot-only rounds, is therefore not shown there: in these rounds a squad is
    refilled or lost before it fires its load. `pacing_dry_squad` shows it in each seed.

    *Two faults found in the rounds, fixed here.* At `1ddae81` two dry heavy gunners kept
    suppressing places (`unit_task` 26, repeated): one until it died 27.9 s later (round 5), its
    engaged time growing 12.4 s, the other's growing 16.5 s (round 9). The scan found places for it
    before its weapon was sensed; from `45e6929` a dry gunner senses none. At `45e6929` a dry heavy
    gunner returned fire twice from its spot (round 6, `unit_task` 19) and a dry rifleman ran for
    cover firing back (round 2, 18), engaged 0.65 s and 0.7 s more with nothing to fire; from
    `df40e89` a dry unit fires back at nothing. Over the three sets, 27 rounds, eight units ran dry:
    four heavy gunners at 300 (three at `1ddae81`, one at `45e6929`) and four riflemen at 90.

    *Against E6.* Ground players killed is higher (46.3 against 32.2, p 0.006), and so is the share
    of node-time (p 0.038). The same rounds at `1ddae81` and `45e6929`, whose rules differ from
    `df40e89`'s only for the two or three units a set that ran dry, killed 38.6 and 41.2;
    `1ddae81`'s set differs from `df40e89`'s in units lost (p 0.004) and node-time share (p 0.024).
    Sets of nine rounds of one build vary that much, so one p under 0.05 among these measures says
    little. The 27 rounds of the three sets pooled, against E6: ground players killed 42.0 (p
    0.014), per unit lost 1.43 (p 0.065), units lost 31.6 (p 0.511), node-time share 0.607 (p
    0.251); the strategist won 8 of 27. Neither the trips removed (none at E6) nor the dry units
    (two or three a set) accounts for more kills, and resupply costs the strategist nothing, so a
    smaller load frees no resources. Whether the difference holds is for E8's rounds and playtests.
  - **Off is unchanged.** `PacesFire` is false, so `PacedLoad` is false and every unit carries
    `MaxRounds`; the header's bit is clear; `Paced` is false, so `AmmoLow` sets `Wounded` as before;
    `DryPaced` is false, so `Dry` is never set, every unit picks targets and takes part in its
    drill; and `Strength` is passed `dry` false. `FireBack` and `SenseWeapon` read `Dry`, never set.
    `CreateUnit` resolves the switch and the planning on the authority when a strategist unit is
    made, which the server tick has already done before any scenario spawns.
  - **The suite** at `1ddae81`, `--unit-pacing off`, one scenario at a time, compared with E6's by
    assertion: of 85, 71 pass, 13 fail and 1 is refused, the same scenarios on the same assertions.
    Values differ in three. `htn_squad_retreats` retreats in 0 of 4 seeds (1 at E6);
    `htn_locker_runner_kit` takes the launcher kit in seed 1 (primary 25) and none in seed 2, as at
    E2 (above); and `pacing_hit_tokens` hits 0.119 of its rounds in seed 1 (0.112 at E6). Every
    other difference is the tick a failed check is reported on, with the same value. The suite's
    `htn_squad_retreats` started on tick 9, E6's on 18. Six more runs of it, by start tick:

    | Start tick | Commit | Seeds that retreat, of 4 |
    |---|---|---|
    | 18 | E6, `4fe9091` | 1 (the suite), 3 |
    | 18 | E7, `45e6929` | 2, 2 |
    | 9–10 | E7, `1ddae81` | 0 (the suite), 0, 0 |
    | 4 | E6, `4fe9091` | 0 |

    Runs on one start tick differ here, unlike `pacing_fire_discipline` (E3, above); the early
    starts retreat in none at either commit, the late ones in 1–3 at either. `45e6929` and `df40e89`
    change only what a dry unit does. `pacing_dry_squad`, added after `1ddae81`, fails off, as
    above.
  - **Differences from the plan above.**
    - *`PacedMaxRounds`*, not a new `MaxRounds`: the switch decides which load a unit carries, so
      off is today's game.
    - *The paced load on the wire*: the top bit of `ServerAmmoState`'s count, so a person's card
      shows the load the server counts.
    - *The dry method is below resupply*, as well as below Retreat: a dry unit that is also hurt and
      has a source in reach goes to it, which fills its rounds too.
    - *Cover for a unit with no target*: `SenseCover` gave cover only from a target or from fire; a
      dry unit has no target, so it also finds cover from its nearest contact.
    - *New on the stream*: `unit_dry` and `squad_refill`, to read the done-when off the event
      stream.
    - *The done-when's last clause is shown in a scenario*, not in the bot-only rounds, where no
      squad fired its load (above).

### E8 — Measure, switch on, document (1–2 days, then ongoing)

Nine bot-only rounds `--unit-pacing on` against `off`, every E0 measure. Flip the default if the
ground force's deaths per round fall and the strategist's captures and node-time stay within the
spread of `off`; the suite passes under both. A round with people on the ground side — the only test
of "feels dangerous" — with the questions in §6. Update HTN_BOTS.md §5.2–§5.3, TACTICS.md §5,
COVER.md §6, README.

- **Result — built; the default stays off.**
  - `dotnet test`: 4726 passed, 0 failed (4724 at E7; 2 new: 1 in `PacingCountersTests`, 1 in
    `AgentEventTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors.
  - **What is built.**
    - *Ground bots' time suppressed* (§8's risk: bots duck more under the ring). Each server tick
      `BotDirector` counts every HTN ground bot whose plan holds `GroundFact.Suppressed`
      (`BotPilot.Suppressed`), and of those the ones ducking (`Intent.Duck`), on that bot's life
      under unit fire (`UnitManager.CountSuppressed`, `FireTakenBook.NoteSuppressed`); a life is
      opened by unit fire, so a bot suppressed before any reaches it is not counted.
      `ground_suppressed` (44) on the stream with that life's `fire_taken`: peer,
      `suppressed_seconds`, `ducking_seconds`, life. Under either setting, as the other counters.
    - *Hits by source.* `baseline.py` classes the strategist's hits on players by the attacker: a
      technical (tier 1), a tank (tier 2), a barracks defence (owner −65536 to −65551), else a unit
      on foot. A unit's bullet carries weapon 0 on `damage`, so the attacker, not the weapon,
      names the gun.
    - *The default*: unchanged, off (the gate, below). `UnitPacingNames.Default`'s summary and
      `GameModeDefinition.UnitPacing`'s say E8 kept it.
    - `AGENT_API.md` lists `ground_suppressed`; `HTN_BOTS.md` §5.2 and §5.3, `TACTICS.md` §5.11,
      `COVER.md` §6 and the README describe the pacing as built.
  - **The tests test something.** Ten rules were removed one at a time: the count on a life not
    opened by unit fire, ducking always and never, the record not made due, ticks for seconds
    twice, the schema's fields swapped and renamed, the harness's default field and its fields.
    Each failed at least one of the 65 tests of `PacingCountersTests` and `AgentEventTests`
    (`docs/engagement/e8-mutations.txt`).
  - **Bot-only rounds**, `docs/engagement/bot_rounds.json`, seeds 1–9, under on and under off at
    `576fd57`, the two servers side by side, beside E0's under off at `df5a6a6` (above);
    `baseline.py` and `compare.py`, p on against off. E0's traces have no `ground_suppressed` (–).

    | Per round, mean (range) | E0, off | off | on | p |
    |---|---|---|---|---|
    | Ground players killed | 50 (50–50) | 49.8 (48–50) | 37.7 (12–50) | < 0.001 |
    | Strategist units lost | 19.8 (8–35) | 20.2 (12–30) | 29.4 (16–40) | 0.013 |
    | Ground players killed per unit lost | 2.99 (1.43–6.25) | 2.78 (1.60–4.17) | 1.27 (0.75–1.68) | < 0.001 |
    | Nodes captured | 3 (3–3) | 3 (3–3) | 3.22 (3–5) | 1.000 |
    | Share of node-time held | 0.622 (0.558–0.711) | 0.651 (0.549–0.713) | 0.565 (0.069–0.738) | 0.342 |
    | Strategist wins inside 6 min | 9 of 9 | 8 of 9 | 1 of 9 | |
    | Round length, s | 301 (253–351) | 304 (268–361) | 358 (339–361) | < 0.001 |
    | Infantry trained | 44.4 (32–58) | 48.4 (39–58) | 49 (18–63) | 0.939 |
    | Lives under unit fire | 51.4 (50–54) | 51.2 (49–54) | 40 (14–53) | 0.003 |
    | Hits per round at a ground player | 0.208 (0.185–0.223) | 0.218 (0.199–0.233) | 0.111 (0.096–0.167) | < 0.001 |
    | Near misses per hit | 4.75 (4.29–5.35) | 4.79 (4.28–5.10) | 6.20 (4.43–7.35) | 0.002 |
    | Most units with a line to one player | 9.56 (8–13) | 9.11 (7–11) | 14 (4–19) | 0.017 |
    | Seen to first round, median s | 1.82 (1.30–2.58) | 1.86 (1.00–2.90) | 2.75 (1.83–4.51) | 0.034 |
    | Seen to first hit, median s | 1.07 (0.35–1.42) | 0.49 (0.15–0.88) | 3.65 (1.76–8.76) | < 0.001 |
    | Riflemen's rounds a trigger second | 7.99 (7.59–8.82) | 8.01 (7.28–8.48) | 2.75 (2.57–2.93) | < 0.001 |
    | Unit grenades thrown | 3.78 (1–8) | 2.56 (0–5) | 11.7 (6–18) | < 0.001 |
    | Largest group within 5 m at first contact, mean | 2.65 (1.96–3.33) | 2.76 (2.21–3.38) | 1.87 (1.12–2.34) | < 0.001 |
    | First contacts with a group over 3 | 10.4 (1–20) | 14.3 (6–26) | 5.44 (0–15) | 0.007 |
    | Assaults from two axes or more | 0 | 0 | 2 (0–4) | < 0.001 |
    | Riflemen crouched, share of engaged s | 0.013 (0.001–0.043) | 0.012 (0.000–0.050) | 0.050 (0.028–0.087) | < 0.001 |
    | Riflemen in the cover rhythm, share of engaged s | 0 | 0 | 0.030 (0.014–0.051) | < 0.001 |
    | Rounds per life, riflemen who died | 45.1 (23.2–68.9) | 40.2 (18.9–66.5) | 23.8 (17.9–31.3) | 0.020 |
    | Units run dry | 0 | 0 | 0.44 (0–2) | 0.206 |
    | Ammunition-only trips | 0 | 0 | 0 | |
    | Ground bots' seconds suppressed | – | 196 (161–224) | 225 (76–286) | 0.278 |
    | Ground bots' seconds ducking | – | 11.9 (2.3–22.1) | 38.3 (11.7–87.1) | 0.002 |
    | Seconds suppressed per life under unit fire | – | 3.83 (3.16–4.31) | 5.62 (4.52–6.96) | < 0.001 |
    | Strategist hits on players | 221 (198–235) | 226 (200–246) | 139 (39–182) | < 0.001 |
    | ... from a technical | 14.7 (0–39) | 4.44 (0–27) | 12.3 (0–29) | 0.102 |
    | ... from a tank | 6.89 (4–12) | 6.67 (3–10) | 12.2 (3–26) | 0.049 |
    | ... from a barracks defence | 0 | 0 | 0 | |
    | Units killed by ground players within 12 m | 0 | 0 | 0.22 (0–1) | 0.471 |

    *Off is unchanged.* Off at `576fd57` and E0's off at `df5a6a6` killed 49.8 and 50 ground
    players, lost 20.2 and 19.8 units, hit with 0.218 and 0.208 of their rounds at players, and won
    8 and 9 rounds of 9.

    *Every E0 measure.* `baseline.py` prints each for both sets; the rows above are the gate's
    and those that moved. Under on a rifleman fires 2.75 rounds a trigger second, 34 % of off's;
    half as many of a unit's rounds hit, and 6.2 near misses go past for each hit against 4.8; the
    first hit on a player newly seen comes 3.65 s after, not 0.49; fewer of a squad's units stand
    within 5 m of each other at first contact; units throw more grenades (11.7 against 2.6 a round,
    6.1 of them at a player seen), with riflemen engaged 333 s a round against 131 s off; and two
    of 4.1 assaults on a node a round come from two axes or more.

    *Why the strategist won 1 round of 9.* The ground force has 50 lives a round (its tickets).
    Off, the strategist's units spent them in 304 s on average; on, 37.7 of them in 358 s, so seven
    rounds ran the six minutes out. In every round, under either setting, the ground bots took the
    nodes in the first minute; off, the strategist had all three back by 93–169 s in each round,
    and on by 105–278 s in seven. In round 5 the commander's first two structures were destroyed
    3.5 s and 1.9 s after they were placed, its squads were pulled back three times by 106 s, and it
    trained no unit between 114 s and 209 s; it took two nodes back at 307 s and 352 s, held 0.069
    of the node-time and killed 12. In round 8 it trained four units between 109 s and 215 s and
    took the nodes back at 169 s, 200 s and 354 s (0.332). The other seven held 0.543–0.738 of the
    node-time, four of them above off's highest.
  - **The gate.** Not met; the default stays off. Two of its three clauses hold: ground players
    killed a round fell from 49.8 to 37.7 (p < 0.001), and nodes captured (p 1.000) and the share
    of node-time (p 0.342) are within off's spread by the permutation test, though on's node-time
    spread is the wider (0.069–0.738 against 0.549–0.713). The third does not: under on, three
    scenarios fail claims they pass under off (the suite, below).
    - `tactics_move_to_node`: the squad takes the node 1,219 ticks after the round starts, as off's
      does at 1,207, then kills 3 ground bots in each seed and loses all seven units and the node;
      at E7 under off it killed 8–9, lost 4–5 and held the node. Its claim of five kills in half the
      seeds fails. This is the pacing's lower lethality (a unit's rounds hit half as often in the
      bot-only rounds) on a squad holding a node it has taken, and §8's first risk — units that lose
      fights lose nodes — in one scenario.
    - `sandbag_cover`: the control, a rifleman killing a player crouched in the open within 12 s,
      fails in seed 12, where the rifleman fired 29 rounds in 11 s of trigger time and hit three
      times of the five that kill. Over seeds 1–12 with the scenario's time doubled to 24 s, the
      control's kill took 6.7–17.4 s under on (six of the twelve after 12 s) and 2.0–7.1 s under
      off; every seed passed every claim at 24 s under both settings. The claim under test, that
      the wall hides the other player, held in every run.
    - `armour_vs_rifleman`: the player in heavy armour died to 7 hits in seed 7, three of them to
      the head, against a band of 8–10. Over seeds 1–12 under each setting the heavy armour took
      7–10 hits under on and 6–10 under off: the band holds for the file's two seeds under off and
      for neither setting over more seeds, so this failure is the seeds', not the pacing's.

    What would let the switch go on is a decision on `tactics_move_to_node`'s kills under the
    pacing — a claim set against full-auto fire, which E2 and E6 meant to change, beside a squad
    that now loses the node it took — together with the people playtest: in the bot-only rounds the
    strategist won 1 round of 9 under on against 8 under off.

    *Two of the three, fixed after the result.* `sandbag_cover` runs 1,440 ticks, not 720, so the
    control has the 24 s that paced fire needs; `armour_vs_rifleman`'s heavy seat is claimed to take
    6–10 hits, not 8–10, the range over the 24 runs above. Each file with its own seeds then passed
    every claim under on and under off at `576fd57` (the heavy seat 7–10 hits under on, 8–10 under
    off). `armour_vs_rifleman`'s absorbed points, claimed 90–120, spread as widely over those runs
    (77–134 under on, 77–139 under off) and pass on the file's two seeds under both; that band is
    unchanged. `tactics_move_to_node`'s kills are the one claim under on still failing.
  - **The unit pass's cost.** As T8's (TACTICS.md §6, T8): a temporary print, not committed, of
    `UnitMilliseconds` every second at `576fd57`; 56 units placed — 46 riflemen, 6 heavy gunners, 4
    snipers — and the commander's own, against five HTN ground bots, 2 × 90 s each way, one run at a
    time with nothing else running. At 50–57 live units it averaged 1.68 ms a tick on (1.24–3.12
    over 102 one-second windows) and 1.51 ms off (1.05–2.56 over 59); at 50–61, 1.62 ms on and
    1.55 ms off over 180 windows each. The rise is 0.07–0.17 ms, under the 0.5 ms that would block
    the switch. T8 measured 2.09 ms on with two other servers running.
  - **Decisions settled.**
    - *The gate*: as recommended — deaths a round fall, captures and node-time within off's spread
      by a permutation test, as T8's, and the suite under both settings. Not met on the
      suite (above); the default stays off, and the switch stays a one-line change.
    - *E-D2, K inside 12 m*: unchanged, 2 at every range (`HitTokensClose` 2). Of 265 units the
      ground bots killed under on, 2 were within 12 m of them (0.8 %); the median was 37.6 m (49.9
      m off). The rounds show no rushes; whether people rush is for the playtest.
    - *E-D6, waves*: unchanged, `TeamStaggerTicks` 0. The bot-only rounds cannot say whether teams
      arriving from separate axes read as one crowd; that is a question for people.
    - *E-D8, mounted guns*: under on, 221 of 1,251 hits on players (17.7 %) came from a technical's
      or a tank's gun, against 100 of 2,031 off (4.9 %), 194 of 1,987 in E0's rounds (9.8 %), and
      LR0's 364 of 4,801 (7.6 %). The share rose because the other units' hits fell (114 a round
      against 215); the mounted guns' hits per minute were 4.11 on and 2.20 off (p 0.091), and 4.29 in E0's.
      The share is more than twice LR0's, which the issue's recommendation names as the case for a
      follow-up issue on tokens for mounted guns: opened as
      [#156](https://github.com/seankain/gdpyr/issues/156).
    - *The unit pass's cost*: reported above; not blocking.
    - *Traits*: every number stays a trait. E8 adds none; the default is the switch's.
    - *The people playtest*: not done. It needs people on the ground side, which this phase's
      sessions do not have. The questions stand as §6 lists them: does fire from a group feel
      dangerous; can a player tell where it comes from; do they get windows to return fire; does
      the strategist side still take ground; is "two of them aim" noticeable. The bot-only rounds
      answer the fourth for bots only (3.22 captures a round under on, 3 off) and touch the third
      (bots ducked 3.2 times as long under on, and the first hit on a player newly seen came 3.65 s
      after against 0.49).
  - **The suite.** At `576fd57`, one scenario at a time, each setting from its own copy of the
    tree, the two runs side by side; the on run was stopped once for the unit pass's timing and
    once by a restart of the machine, and resumed at the scenario it was in. By assertion:

    | | pass | fail | refused |
    |---|---|---|---|
    | off | 71 | 14 | 1 |
    | on | 77 | 8 | 1 |

    *Off against E7's off suite at `1ddae81`*: the same scenarios fail on the same assertions, and
    `pacing_dry_squad`, added after it, fails as it should. Values differ in two:
    `htn_squad_retreats` retreats in 1 of 4 seeds (0 at E7), and `htn_locker_runner_kit` takes no
    launcher kit in either seed (seed 1 took one at E7), as at E2.

    *On against off*: on passes the seven `pacing_*` files that name it, which off fails, and
    `htn_squad_retreats` (3 of 4 seeds retreat). It fails three claims that off passes:
    `armour_vs_rifleman`, `sandbag_cover`, and `tactics_move_to_node`'s kills (the gate, above).
    Both fail six others on the same assertions: `htn_commander_trains` (refused: the sniper
    tower's ground is too steep), `htn_locker_runner_kit`, `htn_strategist_digs_in` (under on the
    pillbox is placed in both seeds and not built in seed 2; off it is neither),
    `locker_resupply_under_fire`, `operative_covering_fire`, and `vehicle_4x4_small_arms` (the 4x4
    is hit 30 times in seed 1 under on and 58 under off, of 60 claimed); and both fail
    `tactics_move_to_node`'s assault phase.
  - **Differences from the plan above.**
    - *Ground bots' ducking* is counted with their time suppressed: `GroundFact.Suppressed` is
      what a bot perceives, the duck what it does about it, and the ring raised the second more
      than the first (3.2 times against 1.15 times off's a round).
    - *Hits by the attacker*, not by the weapon, for the mounted guns' share (above).
    - *The people playtest* is recorded as open, not as done (above).

---

## 6. Verification

- `dotnet test`: the new pure halves (`FireDiscipline`, `HitTokens`, the miss ring and its guard,
  `Formation`, cover separation) and the domain and commander tests above, each checked to fail
  with its rule removed, as T8's were.
- `./scripts/playtest.sh Tests/Scenarios/*.json`: the suite under `--unit-pacing on` and `off`; the
  two `pacing_*` scenarios pass on and fail off on the claims that separate them.
- Bot-only rounds as T8's, on against off.
- `python3 docs/engagement/fire_model.py` prints the tables of §2.2 and §4.2; a change to a rule it
  mirrors changes the script in the same commit.
- People: does fire from a group feel dangerous; can a player tell where it comes from; do they
  get windows to return fire; does the strategist side still take ground; is "two of them aim"
  noticeable. A playtest with people is the only check on feel; every other check is on numbers.

---

## 7. Decisions

| # | Question | Recommended |
|---|---|---|
| E-D1 | Do bursts, tokens, the ring, latencies and grenade rationing apply with micro-autonomy off? | Yes: they are how a unit fires, as the cone is (§3 rule 2). Spacing, teams, the cover rhythm and the dry behaviour need it on. |
| E-D2 | *K*, hit tokens per player. | 2; raised inside 12 m only if E8 finds units too easy to rush. |
| E-D3 | Snipers in the token scheme? | No. Their peek rhythm is their limit. |
| E-D4 | Dry units: no trip on rounds alone; the commander counts a dry unit at a quarter of itself, so a squad that has fired its load withdraws as a squad. | As written. The alternative — dry units stay and do nothing — leaves targets in the open and squads attacking with nothing. |
| E-D5 | `MaxRounds` for a rifleman. | Start at 120; set between 90 and 150 after E1–E6 from rounds fired per life. |
| E-D6 | Teams: one strike decision on separate axes, or waves? | Separate axes, `TeamStaggerSeconds` 0; waves are one trait away if playtests want them. |
| E-D7 | A person's units too? | Yes: this is how units fire and carry, whoever orders them. |
| E-D8 | Pillbox and barracks guns, the technical's HMG, the tank: in scope? | Not now. LR0 counted 364 of 4,801 unit hits from mounted 12.7 mm guns; tokens can take them in later with a candidate kind of their own. |

---

## 8. Risks

| Risk | Mitigation |
|---|---|
| The strategist side becomes too weak: units that lose fights lose nodes, earn less and field less, and the ground force has less to fight. | E5 and E8 gate on captures and node-time staying within `off`'s spread; *K*, burst lengths and the settle are traits. Units also live longer in the cover rhythm. |
| Players notice that only two units shoot well. | Tokens rotate every 3 s and pass to the unit that has waited longest, so hits come from changing directions; the settle makes a holder's first rounds miss as well. A people playtest asks (§6). |
| Crouching between bursts loses the target (T4's loop). | §4.3's retention rule; a domain test that fails without it; the event stream in E6. |
| Formation offsets put units in walls or off the point. | Offsets inside a box or outside the leash are dropped; units steer on the navigation mesh (`Unit.Steer` → `NextPathPosition`), which already finds the nearest reachable point. |
| Bot-only metrics shift for reasons other than the units' fire: ground bots perceive near misses (TACTICS.md §5.7) and will duck more under the ring. | Report bot ducking time (`GroundFact.Suppressed`) beside the kill counts; the scenarios with scripted seats do not perceive fire and isolate the units. |
| The debugger's condition byte. | About six conditions in all (§3 rule 7): 223 of 255. |
| Cost. | Token assignment is one pass over the units a tick; the guard is one capsule test a round. T8 measured the unit pass at 2.09 ms a tick at 50–57 units; E8 measures it again. |
