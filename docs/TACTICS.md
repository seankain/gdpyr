# Unit tactics — implementation plan

Status: **T0–T9 built (§6); micro-autonomy is on by default since T8, which measured it in
bot-only rounds against off; T9 adds escorts for exposed builders. Decisions T-D1 to T-D7 taken
(§8).** Planned from the code at
`6213d05`. Extends the unit HTN of [`HTN_BOTS.md`](HTN_BOTS.md) §5.2 and the cover of
[`COVER.md`](COVER.md).

Scope: strategist units that fight well without micro. Six requirements:

1. Heavy gunners suppress where enemies are or were, and anchor an assault by riflemen.
2. Snipers engage from range out of concealment: hide, pop out, fire, duck, relocate.
3. Every unit on foot takes cover from where it was last fired upon.
4. Every unit with grenades throws them at known enemies behind cover.
5. A Move to a control point is a goal — take the point — whose subgoals are 1–4 and moving as a
   team, not a march into fire.
6. Units holding ground cover and defend an exposed builder in their area while it builds: they
   go to it, stand between it and the threat or behind a wall beside it, and fire back at where
   its fire came from (T9, §5.10).

And one control: **micro-autonomy**, a per-unit setting the strategist switches in game, observed
by the unit's planner as a fact. On, a unit does all of the above; off, it carries out orders as it
does today.

What does not change: legacy (`--bot-ai legacy`, the RL baseline, D5); `UnitBrain`'s
Idle/Moving/Engaging state, `Unit.Steer`, `WeaponSim`; the damage model; nothing about a player's
aim or view (NETCODE.md §10.8). Planning stays engine-free, allocation-free and deterministic
(HTN_BOTS.md §4.2).

---

## 1. What the code does today

| Requirement | Today | Gap |
|---|---|---|
| 1. Gunner suppression | `Suppression.Remember` / `TryPoint` (`Scripts/Sim/Suppression.cs`): a unit with `SuppressSeconds` (heavy gunner: 4 s) that loses sight of its own target keeps firing at the last aimed point (`UnitManager.SimulateUnit`, `UnitManager.cs:470`; `Suppress`, `:847`). | A reflex only. No fire on a position another unit saw, no role in its squad, nothing waits on its fire. The commander never trains gunners or snipers: neither appears in `Commander.cs` or `BotStrategist.cs`. Ground bots do not perceive fire: no suppression fact in `GroundDomain.cs`, `BotPilot.cs` or `BotBrain.cs`, so suppression costs a bot only the rounds that hit it. |
| 2. Sniper concealment | The rifleman's domain and branches. `sniper.tres`: 70 m sensor and engage range, 80 hp; the marksman rifle fires 30 rpm. | No notion of being seen. `CoverBoard` spots are "fight over a low wall" or "hide behind anything" (builders); COVER.md §10: no peeking round a block. Units cannot crouch: `Unit.Hitbox` is the definition's full height (`Unit.cs:249`), so a unit behind a 1.2 m wall always shows its head. |
| 3. Cover from the shooter | `UnitManager.Damage` (`:1547`) sets `Unit.LastDamagedTick`; `attackerOwnerId` is carried "only so that the agent API's `unit_lost` record can name who did it". `UnitFact.UnderFire` (hit ≤ 2 s) is read by Build only. | No position for a shot. Near misses are not seen. Cover is sought from the unit's own target, the nearest remembered contact (builders) or the ring's threat (`SenseCover`, `:1230`), never from the shooter. A unit shot by someone it cannot see stands in the open. |
| 4. Grenades | `ServerThrow` (`:709`): at the current target only, while Engaging, when `suppressing \|\| AimsHigh` or the target is slow. Low arc only (`GrenadeSim.TrySolve`). | Never at a contact the unit cannot see, so never at a player crouched fully behind a wall (COVER.md §3: a crouched head does not show). No check that the arc clears the wall. No coordination: every unit in range may throw at one player. |
| 5. Move to a control point | Right-click defaults to `OrderKind.Move` (`StrategistController.cs:140`). The unit domain's "obey" follows the order, firing on the walk. `UnitFact.Objective` is set only for an Attack naming no contact (`SenseObjective`, `UnitDomain.cs:577`). HTN_BOTS.md §5.2: "A `Move` order is never second-guessed". | A person's move to a node walks the straight route through whatever is shooting at it. |
| Control | None. A unit's behaviour depends on the server's `--bot-ai` and on who issued its order (`UnitStance`, D1). | A strategist who wants a unit to do exactly what it is told cannot say so. |

---

## 2. Rules

HTN_BOTS.md §4.2 holds. Added:

1. **The order is the goal; the unit and its squad choose the subgoals.** A Move to a control point
   is the goal "take the point" (T-D1). Any other Move gains "react to fire", under a cap.
2. **Micro-autonomy is the strategist's, per unit, and the planner observes it.** It is a fact in
   the unit's world state (§5.9). Every method this plan adds requires it on, and every operator
   it adds holds only while it is on, so switching it off ends a running tactic on that tick and
   switching it on lets one pre-empt (HTN_BOTS.md §3.4, P2, P3).
3. **Every deviation is bounded.** A tactic that leaves the order's line has a distance bound, a
   time cap, and a give-up that turns it off for a while (P4). A squad pinned for ever is the most
   likely failure of this plan (§9).
4. **A unit knows where a round came from, not who fired it or where they are now**, with an error
   of 10 % of range (T-D3). That knowledge is the unit's and its squad's. It does not enter the
   side's `ContactMemory`, so the commander, the fog and the strategist's observation are unchanged
   (D3, D4).
5. **No status on people.** A person is suppressed by rounds and nothing else (NETCODE.md §10.8). A
   ground bot gets a perception fact (T-D6, §5.7).
6. **No new rays.** Near misses are analytic (segment against capsule). Concealment, peeks, bound
   spots and grenade arcs are `CoverBoard` box arithmetic. A preferred shooter replaces the
   acquisition search's ray when its line is clear, as the squad focus does (HTN_BOTS.md §5.2).

---

## 3. Architecture

```
 Commander HTN (bot strategist)          person / policy seat / scenario script
   │ + trains gunners and snipers,                 │  + micro-autonomy per unit, and the
   │   one gunner per assault squad (T7)           │    team's default for new units (§5.9)
   ▼  ServerIssueOrder                             ▼  ApplyOrder · ClientSetAutonomy
 SquadBoard  (one order batch = one squad; unchanged)
   │
   ▼  NEW  squad drill, per board squad, every 10 ticks                   NEW  FireMemory, per unit
   │       threat point · roles · phase · bound spots · grenade claims        ▲ hits and near misses
   ▼  DrillBoard                                                              │ from CombatManager
 Unit HTN  (§5.2 + the facts and branches of §5, gated by MicroAutonomy) ─────┘
   ▼  UnitIntent  (+ FireAt, ThrowAt, HoldFire, Crouch)
 UnitManager: Steer · ServerFire (+ at a point) · ServerThrow (+ at a remembered point) · posture
```

| Piece | Where | What |
|---|---|---|
| Projectile origin | `ProjectileSim.cs` (`Projectile`, `ProjectileSegment`) | `Origin`: where the round left the muzzle. Server-side; the spawn message already carries it (`ProjectileCodec`). |
| `FireMemory` | `Scripts/Sim/FireMemory.cs` (T0) | Per unit (`Unit.Fire`): the worst round this window (near miss · hit), the perceived origin and the shooter of the latest, its tick, rounds in the window. Pure functions in `FiredUpon`, as `Suppression` is for its memory. |
| `NearMiss` | `Scripts/Sim/NearMiss.cs` (T0), called through `UnitManager.NoteRound` / `NoteBlast` (`UnitManager.Fire.cs`) from `CombatManager.ResolveSegment`, `ResolveFused`, `Detonate` and `ResolveMelee` | A round's chord, up to what it hit, against every enemy body near it, behind a per-chord box (`NearMiss.Chord`). Feeds `FireMemory` (units, T0) and the ground sensor (bots, T5). |
| `Doctrine` | `UnitDefinition` export, mirrored in `UnitTraits` | `Rifleman`, `Gunner`, `Marksman`, `None` (builders, vehicles, trucks). Explicit in each `.tres`, not inferred from `SuppressSeconds` or range. |
| `CoverBoard` additions | `Scripts/Sim/Cover.cs` | `Concealed` (no remembered threat's eye sees a point); `ClearLine`; `TryFindPeek` and `KeepsPeek` over a `PeekQuery` (a hide spot and a fire spot beside it, T4); `CoverQuery.Toward` and `MinProgressMeters` (spots that gain ground). |
| Marksman | `Scripts/Sim/Marksman.cs` (`MarksmanPlan`), `Scripts/Rts/UnitManager.Marksman.cs` (T4) | The scan's geometry and whom to peek at, as pure functions; the engine half gathers the threats, keeps or finds the pair, and holds a marksman's fire (§5.3). |
| Gunner | `Scripts/Sim/Gunner.cs` (`GunnerPlan`), `Scripts/Rts/UnitManager.Gunner.cs` (T5) | The places a gunner may suppress and which the next burst goes to, as pure functions; the engine half gathers them on the scan (§5.2). |
| Bots fired upon | `Scripts/Match/CombatManager.FiredUpon.cs`, `PlayerCombat.PerceivesFire` and `LastFiredUponTick` (T5) | The near-miss pass for the strategist's rounds against the ground bots that plan; the pilot reads it into `GroundFact.Suppressed` (§5.7). |
| Posture | `Unit.cs`; unit snapshot v2 (§5.8); `UnitDefinition.CrouchHeightMeters` | Units on foot crouch: lower hitbox and eye, slower, no fire. Replicated as a field of its own. |
| Squad drill | `Scripts/Sim/Htn/DrillDomain.cs`, `SquadDrill.cs`; `Scripts/Rts/UnitManager.Drill.cs` (T6) | A FluidHTN domain per board squad: the squad's half of "take the point" and of an attack. Roles are a plain function (`DrillRoles.Assign`), as the ground coordinator's are. `SquadDrill` writes a `DrillDirective` per member onto the `DrillBoard`; the engine half hands it each squad's members and reads the board back into each unit's scan (§5.5). |
| `GrenadePlan` | `Scripts/Sim/Grenades.cs` | Choosing a remembered contact behind cover; `TrySolveOver`: the low arc, else the high one, checked against `CoverBoard` boxes. |
| Micro-autonomy | `Unit.cs` (`Autonomy`), `UnitFact.MicroAutonomy`, `UnitManager` requests, `StrategistController`, `StrategistHud`, `AgentCommand.cs`, `tools/Gdpyr.Playtest/Scenario.cs`, `LaunchOptions`, `GameModeDefinition` | §5.9. |
| Unit domain | `Scripts/Sim/Htn/UnitDomain.cs` | The facts and branches of §5. |
| Engine half | `Scripts/Rts/UnitManager.cs` | Encodes the new facts; carries out the new intent fields. |
| Ground domain | `GroundDomain.cs`, `BotPilot.cs`, `BotBrain.cs` | `GroundFact.Suppressed`, `GroundIntent.Duck`, `BotSituation.Duck` (§5.7). |
| Debugger | `Scripts/Sim/AiDebug/` | The drill as a domain kind; new facts and goals in `HtnSchema` / `AiGoals`; world lines for threat points, fire lines and bound spots. |
| Commander | `StrategistBrain.TrainedWanted` and `ShouldTrain`, `StrategistTraits.RiflemenPerGunner` and `Snipers`; `Commander.Route` (`Spearhead`, `Holding`), `CommandUnit.Gunner` and `Marksman`; `BotStrategist.Train` (T7) | Gunners trained at its pillboxes and snipers at its towers; one gunner to an assault squad, attached as a tank is; snipers to the squads holding ground. Composition only: the drill is the units'. |
| Escort | `Scripts/Sim/Escort.cs` (`EscortPlan`, `EscortCharge`, `EscortCandidate`), `Scripts/Rts/UnitManager.Escort.cs` (T9) | Which builders are exposed, who escorts whom, and where an escort with no wall stands, as pure functions; the engine half assigns escorts once a tick and finds each one's spot and line on its scan (§5.10). |
| Agent events | `Scripts/Sim/Agent/AgentEvents.cs` | `grenade_thrown` (T0: thrower, its catalog id, whether the target was hidden); `unit_task` (a unit started one of §5's goals, from T1) and `squad_drill` (a drill phase change, from T6), each added with the first thing that emits it. For scenarios; additive. |

---

## 4. The threat picture

### 4.1 Fired upon

| | |
|---|---|
| Hits | In `ResolveSegment`, every chord goes to `UnitManager.NoteRound` with the round's `FireSource` (origin, owner, definition, id) and the unit it hit, if any: that unit records a hit. A round that went off where it stopped (the launcher's) is a hit on every unit its blast reached. A grenade's blast (`Detonate`) is a hit on every unit within its reach. Damage itself is unchanged: `Damage` still sets `LastDamagedTick`. |
| Near misses | The same call: the chord from `From` to where the round stopped — the contact point, else the chord's end — against every unit of the other side on foot whose capsule axis it passes within `NearMiss.Meters` (1.5 m) of, the victim excluded (T-D2). Broad phase: one box per chord, grown by 1.5 m (or a blast's reach plus the widest unit's 2 m radius), against each unit's feet, before any capsule is built. A grenade that comes to rest (`ResolveFused`) is a near miss on every unit within its blast's reach (7 m). |
| Melee | `ResolveMelee`: the swing from the attacker's eye to what it reached, by the same rules. |
| Perceived origin | The true origin moved along the line from the unit's eye by up to `FiredUpon.ErrorFraction` (0.1) of the range, in or out — the direction exact, the range to 10 % (T-D3) — seeded by `Spread.Seed(unit owner, definition, round id)`. |
| Window | `FiredUpon.WindowTicks` (3 s) after the latest round; rounds inside it keep it open, the worst kind in it is kept, and one after it starts a new window. `UnitFact.FiredUpon` = none · near miss · hit, read from it every tick (T1). Build's `UnderFire` (hit within 2 s, from `LastDamagedTick`) is left as it is rather than folded into `FiredUpon = hit`: every builder reads it, micro-autonomy on or off, and a 3 s window would change what an off builder does. |
| Shooter | `AcquireTarget` tries the shooter after a named target and before the squad focus, by the focus's rule — under micro-autonomy, while the window is open: one ray, replacing the search's when clear; when it is blocked, neither the focus nor the search pays for it again. Returning fire at the shooter needs a line to them; without one, §5.1 fires at the place. |

Recording runs whatever a unit's micro-autonomy, under `--bot-ai htn` only (legacy plans nothing,
so the pass would be cost with no reader); only planning reads it.

### 4.2 Where enemies are and were

One list per squad, rebuilt on the drill's cadence, is what gunners suppress, grenades are thrown
at and the drill moves against:

- every contact the side remembers (`ContactMemory`): at its live position while any friendly sees
  it, at its last-known position as a ghost until the side forgets it (`SimConfig.GhostLifetimeTicks`,
  8 s);
- every fired-from point in its members' `FireMemory`, kept on the `DrillBoard` for
  `FiredFromMemoryTicks` (8 s, the same lifetime) after the round.

That is T-D5: a gunner may fire at any place an enemy is seen or was last seen. A contact's trail
of older positions is not kept: an older position is a worse guess than the last one.

Since T8 a contact more than 5 m behind the squad (`SquadDrill.BehindMeters`) — measured from its
centroid along the line to where its order goes, while that is more than 20 m away
(`BehindFromMeters`) — is not on the squad's list unless one of its members was fired upon from
within 5 m of it: a player the squad has walked past, and who is not shooting at it, is for its
units' own sights, not a reason to turn its base round (T8, "found by the suite").

The **threat point** is the entry within 60 m of the squad's centroid or of the line to its
objective with the most members fired upon from within 5 m of it, then the nearest the objective
line, then the lowest owner id. The **suppression point** of any entry is its position raised to
`SuppressAimMeters` (1.3 m) above its ground: rounds aimed there strike the top of a 1.2 m wall or
the head over it.

A ghost as a place to fire at, never as a target to name, is within D4; units already walk to
ghosts (HTN_BOTS.md §5.2, "support").

---

## 5. Behaviours

### 5.0 The goal and its subgoals (T-D1)

"Take the control point" is the order's task when the order is a Move, or an Attack naming no
contact, whose point is on a resource node. It decomposes at two layers: the squad's drill picks
the subgoal for the squad, and each unit's domain carries out its part.

| Subgoal (squad drill, §5.5) | When | What each unit does (unit domain) |
|---|---|---|
| Hold the point | an element on the point, and nothing on the squad's list on it | hold the point from cover · hold the point (existing) |
| Get into cover | fired upon, the base not yet sent | the base to its fire positions; the rest to cover from the threat point (`DrillGround`) |
| Assault | the leading element within 20 m of the threat point, the base firing | grenades at the hidden contact (§5.4), holding in cover; then the rush onto the point |
| Bound | in contact, the base firing | base: suppress (§5.2) · moving element: to the next cover towards the point · the other: hold and fire · overwatch: peek and fire (§5.3) |
| Establish a base of fire | in contact | the gunner, or a rifle half, to fire positions (§5.2); the rest hold in cover |
| Approach | no contact for 5 s, or the drill given up for 20 s | take the point, keeping pace with the squad (existing) |

A unit alone, or a squad with fewer than two units on foot whose micro-autonomy is on, has no
drill: it reacts, throws, suppresses or peeks by its own doctrine, and takes the point.

As built in T6, "on the point" is an element inside the capture radius by the economy's rule
**and no entry of the squad's list on the point** (`SquadDrill.Contested`). The plan's row alone
would hand the whole squad back to today's take-the-point — walking in — the moment one rifleman
crossed the edge of a 10–12 m radius with an enemy still behind a wall at its middle; the rule is a
choice made on reading the plan, not one a round forced.

### 5.0.1 The unit domain

As built in T6. New branches in bold; `{…}` are executing conditions. Every new method also
requires `MicroAutonomy=on` and every new operator holds only while it is on and while its order
holds (HTN_BOTS.md §5.2, "Order").

```
unit
├─ Retreat                      unchanged
├─ **Grenade**                  [Grenade ∧ Doctrine≠none ∧ Contact≠own ∧ SquadPhase≠falling back
│                                ∧ Order∉{Build,Embark,Unload}]  ThrowGrenade {the same}            §5.4
├─ **React to fire**            [FiredUpon≠none ∧ Contact≠own ∧ FireCover≠none ∧ Peek=none
│   │                            ∧ DrillTask∉{Ground,Bound,Rush} ∧ SquadPhase≠falling back
│   │                            ∧ Order∉{Build,Embark,Unload}]                                      §5.1
│   ├─ return fire from cover   [FireCover=in]  ReturnFire {FiredUpon≠none, FireCover=in}
│   └─ get to cover             TakeCoverFromFire {FiredUpon≠none, FireCover≠none}
├─ Resupply                     unchanged
├─ Build                        "hide behind cover" hides from the fired-from point when there is one
├─ **Guard a builder**          [MicroAutonomy=on ∧ Doctrine∈{rifleman,gunner} ∧ Order∈{Defend,None}
│                                ∧ SquadPhase≠falling back ∧ Guard≠none]  GuardBuilder {the same}    §5.10
├─ **Marksman**                 [Doctrine=marksman ∧ (Order∈{Attack,Defend,None} ∨ Objective) ∧ Peek≠none]  §5.3
│   ├─ displace                 [Burned ∨ Standoff]  Relocate
│   ├─ engage                   [Peek=ready ∧ PeekTarget ∧ (DrillTask≠overwatch ∨ DrillPhase∈{bound,
│   │                            grenades,rush})]  PopOut → FireFromPeek → Duck
│   └─ hide                     ToHide
├─ **Gunner**                   [Doctrine=gunner ∧ (Order∈{Attack,Defend,None} ∨ Objective) ∧ Contact≠own
│   │                            ∧ SquadPhase≠falling back]                                          §5.2
│   ├─ reload                   [BeltLow]  Reload {BeltLow}
│   └─ suppress                 [Suppress]  SuppressPoint {Suppress}; into the reserve, reload pre-empts it
├─ **Take the point**           [Objective: an attack naming no contact, or under micro-autonomy a move,
│   │                            on a node]                                                          §5.0, §5.6
│   ├─ wait for squad           [SquadPhase=gathering]  WaitForSquad
│   ├─ **drill**                [MicroAutonomy=on ∧ Doctrine≠none ∧ SquadPhase≠falling back]         §5.5
│   │   ├─ to ground            [DrillTask=ground]  DrillGround {drilling ground onto the point}
│   │   ├─ fire position        [DrillTask=fire position]  DrillFirePosition {…}
│   │   ├─ bound                [DrillTask=bound]  DrillBound {…}
│   │   ├─ hold                 [DrillTask=hold]  DrillHold {…}
│   │   └─ rush                 [DrillTask=rush]  DrillRush {…}
│   └─ hold the point from cover · hold the point · take the point     moved here from Attack
├─ Attack                       today's, for an attack not on a point; **drill** (as above, holding
│                                while the order is an attack) above engage from cover
├─ Defend Zone                  unchanged; React to fire covers a ring shot at from beyond its sensor
└─ Recon · Obey · Carry         unchanged
```

With micro-autonomy off, every bold branch fails its condition and the tree is today's, except that
an objective under a Move is not formed either: `UnitContext.TakesPointUnder` makes a Move onto a
node an objective only for a unit whose micro-autonomy is on, so an off unit on a Move obeys as it
does today. A drill task of overwatch or none has no sequence in the drill and falls through to
the order's own methods. Each drill step holds by one executing condition rather than four — the
drill appears twice, and the unit domain's conditions are numbered into a byte on the debugger's
wire (212 of 255 after T6; AI_DEBUG.md §3.1).

### 5.1 React to fire — requirement 3

As built in T1 (`UnitDomain.cs`'s "react to fire" select, below Retreat and above Resupply;
`UnitManager.SenseFireCover`):

| | |
|---|---|
| Who | A unit with a doctrine (`UnitTraits.Doctrine` not `None`: not a builder, a vehicle, a supply truck or the dropship), its micro-autonomy on. Riders and aircraft plan nothing. |
| Facts | `FiredUpon` (§4.1, every tick); `FireCover`: `CoverState` against the fired-from point, the spot found on the scan and banded every tick as `Cover` is; `ReactSpent`, the cap below. |
| When | Fired upon, with a spot, the cap not spent, its board squad not falling back (§5.6), its order not a build, a walk to a vehicle or an unload — and nothing of its own to fight from cover: no target, or an order that shoots on the walk (a move or a patrol). A unit under an attack or a defend order that can see its target fights it from cover against it, as before (COVER.md §6). |
| Spot | A low wall it can fire over within 10 m (`ReactCoverSearchMeters`), at any range from the shooter, else anything that hides it within 6 m (`ReactHideSearchMeters`). Under an order that goes somewhere — a move, a patrol, an attack — it must be on the way (`CoverQuery.HasToward`): no further from where the order goes than the unit is plus 3 m, and within 6 m of the line to it. Only behind a box the unit is not already in front of (`CoverQuery.StaySameSide`): a unit between a wall and the shooter would reach the wall's far face only by walking round its end, down the line the fire comes along. One spot a unit: while it reacts, the fire spot is its claimed spot, and the fight's is not looked for. A unit that must stand on a point (`ControlPoint.Holds`) does not leave it for one; T6 left that as it is: under a move onto a point it holds the point too. |
| Operators | `TakeCoverFromFire`: to the spot without stopping. `ReturnFire`: in it, holding. Both fire at the fired-from point for `ReturnFireTicks` (2 s) after each round that reaches it (`UnitIntent.FireAt`), when it is inside the unit's engage range — a shooter beyond 40 m is hidden from, not answered, and since T3 the planner says so too (`FireBack` measures it), rather than leaving the engine to refuse — and never throw a grenade at that point: it is a place, not a player, and nobody's focus. From T3, `ReturnFire` crouches whenever it is not firing back and has no target of its own (§5.8). A unit dry under `--unit-pacing on` fires back at nothing, so it runs to its spot without firing and stays crouched in it ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.4, E7). |
| Shooter | `AcquireTarget` tries whoever last fired at it before the squad focus (§4.1): a unit that can see its shooter shoots them, and then fights them as its target. |
| Ends | The window (3 s after the last round); a target of its own under an order with a fight of its own; the spot no longer hiding it; its squad falling back; a build order; micro-autonomy off — each an executing condition, each a test. |
| Cap | Under an order that goes somewhere, `ReactMaxTicks` (8 s) in all since the order, the windows' tails included; then `ReactSpent` until the next hit (`FireMemory.LastHitTick`) or a new order, so the order still arrives. Under a defend order or none there is no cap: holding in cover while fire keeps coming is what holding is. The plan had the cap on a move only; an attack with no drill yet (T6) would otherwise be pinned for ever by one shooter it cannot see. |
| Builder | Under micro-autonomy, "hide behind cover" hides from the fired-from point when there is one, else from the nearest contact, as before. |
| Not | A squad falling back. From T6, a unit on its way in its squad's drill — going to ground, bounding, rushing (`UnitContext.MovesInDrill`): its move is to cover, or onto the point. The half holding and the base it pre-empts, as the plan has it (§5.5). |

### 5.2 Heavy gunner: base of fire — requirement 1

As built in T5, without the drill (`Gunner.cs`'s `GunnerPlan`; `UnitManager.Gunner.cs`; the unit
domain's "gunner" select, below "marksman" and above Attack):

| | |
|---|---|
| Who | A unit whose doctrine is `Gunner` (the heavy gunner), its micro-autonomy on, with no target of its own, its squad not falling back, under an attack, a defend, no order or a point to take (`UnitContext.SuppressesUnder`: the orders a marksman peeks under). A move or a patrol shoots on the walk, as given. Retreat, Grenade and React to fire are above it. |
| Places | On its scan (`UnitManager.SenseGunner`, `GunnerPlan.Gather`, `Entries`): every ground-force player the side remembers, at its live position while a friend sees it and where it was last seen as a ghost until the side forgets it (8 s), and not dead since; and where its own latest round came from, for 8 s after it (`FiredFromTicks`), unless that is within 3 m of a contact (`SameEnemyMeters`: the same enemy). One is kept when its aim point, 1.3 m above it (`SuppressAimMeters`), is inside the gun's 45 m and no cover-board box crosses the line to it from the gunner's standing eye (`CoverBoard.ClearLine`): rounds that would only strike a block are not suppression. Nearest first. As its squad drill's base it fires where the drill says instead — squad-mates' fired-from points among them (T6, below). A target it sees itself it engages as before. |
| Bursts | `SuppressPoint`: `UnitIntent.FireAt` at the aim point for the first `SuppressBurstTicks` (1 s, 9 rounds at the LMG's 550 rpm) of every `SuppressCycleTicks` (2 s); each burst at the place after the last one's — the nearest, then the next, and round again (`GunnerPlan.Next`). A replan does not restart the rhythm; a lull of a whole cycle does, so the first burst after one is at once. A place gone from the list mid-burst is not fired at again. The engine fires at a place as `ReturnFire` does (`FireAtPlace`): inside its engage range, not led, nobody's focus, no grenade. Today's 4 s reflex stays, and runs first. `unit_task` goal 26. |
| Where | From a low wall it can fire over at the nearest place, within 10 m and its leash (`SenseCover`, against the place as against a target), walking to it firing; with none, where it stands. |
| Ammunition | The 150-round belt is 16 bursts and a half, 33 s of the cycle, 13 of them before the reserve. `BeltLow`, every tick from the weapon: under `BeltReserveRounds` (30) it suppresses nothing — except as the base of a drill whose element is bounding or assaulting behind its fire (`UnitContext.CoversTheMove`, T6), when it spends the reserve and the weapon reloads on empty. `Reload`, above `SuppressPoint`: it presses reload (`UnitIntent.Reload`) with nothing to fire at, from its spot when it has one, crouched while the reload runs (6 s, `CrouchToReload`), with a place to suppress or none — a belt into its reserve is filled between fights. `unit_task` goal 27. |
| Cap | Under an order that goes somewhere (an attack, a point to take), `SuppressMaxTicks` (8 s) of suppressing, then `SuppressRetryTicks` (8 s) of the order before it suppresses again; a new order lifts it. None under a defend order or none. The plan gave no bound for a gunner alone; rule 3 asks for one, and without it an attack whose gunner has a ghost in reach stops for as long as the side remembers anyone. |
| Domain | `reload` [BeltLow] `Reload` {BeltLow}; `suppress` [Suppress] `SuppressPoint` {Suppress}; both {MicroAutonomy=on, a gunner under an order it suppresses under, Contact≠own, not falling back}. Into the reserve, `reload` pre-empts `suppress` on the tick (P2). |
| In a drill | As built in T6: always the base (`DrillRole.Base`), its task `FirePosition` in every phase in contact. Its fire position is the drill's (§5.5): a low-wall spot 20–40 m from the threat point it can fire over at the suppression point, the first of the best four 30° or more off the assault's axis, else the best; with none in reach and the threat beyond 40 m, an open point 3 m inside that; inside the band and with none, where it stands. Its places are the drill's: the threat point first, then the rest of the squad's list nearest it, those it reaches with a line over the cover board — else its own, as above. Its 8 s cap does not apply (the drill's 60 s does). The drill does not bound until the base is firing, or 6 s have passed. |
| Lift and shift | Unit rounds pass through friendly units (`UnitManager.QuerySegment` skips the shooter's team), so lifting fire is about tempo, not safety: in the rush, once an assault member is within 8 m of the threat point, the base's places are only the entries within 25 m beyond it (further from the assault than it is) and none within 8 m of an assault member; with none, its task is `Rush` and it goes onto the point with the assault (T6). |
| Leading the assault | The gunner sets the tempo: its position is the first move after contact, its fire is the trigger for the bounds, and the commander builds assault squads round gunners. A drill whose gunner dies falls back to a rifle half as its base. |
| The commander's | As built in T7 (`StrategistBrain`, `Commander.Route`, `BotStrategist.Train`): a computer strategist under `htn` trains a gunner at a finished pillbox of its own while it has fewer — counting the ones queued — than one for every `RiflemenPerGunner` (3) riflemen past its garrison and no more than the commander's slots for assault squads (`Commander.AssaultSlots`: the assault squads it has and the slots still free), by the barracks' rules (it can afford it, at most `QueueDepth` on the pillbox's queue, under the field cap), before the barracks spend what is left. A gunner never joins the garrison or scouts, and never a commander squad that has one: it refills a depleted squad without one, else joins the assault squad with riflemen and no gunner, the most riflemen first, as escort armour attaches a tank (HTN_BOTS.md §5.3), else a short squad, else the squad still forming, else a new one; with every slot taken by squads that have one, it waits in no squad. Legacy trains nothing at a structure (D5). |

### 5.3 Sniper: concealment, pop out, relocate — requirement 2

As built in T4 (`Cover.cs`'s `PeekQuery`, `TryFindPeek`, `KeepsPeek`, `Concealed` and `ClearLine`;
`Marksman.cs`'s `MarksmanPlan`; `UnitManager.Marksman.cs`; the unit domain's "marksman" select,
below Build and above Attack):

| | |
|---|---|
| Who | A unit whose doctrine is `Marksman` (the sniper), its micro-autonomy on, under an attack, a defend, no order, or a point to take (`UnitContext.PeeksUnder`). A move, a patrol, a build or a ride is carried out as given. |
| Threats | On its scan: every ground-force player the side remembers within 90 m (`MarksmanPlan.ThreatMeters`: the band's far edge plus the search), live or a ghost, and not dead since; and its own fired-from point while its window is open; from T6, its squad drill's fired-from points within 90 m too (§4.2). |
| Concealed | `CoverBoard.Concealed`: for every threat, a box crosses the line from its eye (1.5 m above where it was recorded) to the unit's crown at the posture it waits in — crouched (1.0 m) behind a low wall, standing (1.8 m) behind anything taller. The crown, not the eye: T3 found a standing player's line over a sandbag wall clears a 1.0 m crown and clips a 1.1 m one. Range alone is not concealment. |
| Peek pair | `CoverBoard.TryFindPeek`: a hide spot on a face turned away from the target, concealed from the target and every threat, and a fire spot within 2.5 m of it (`PairMeters`) whose standing eye has a clear line, with `FireClearanceMeters` of air, to the target's eye. Behind a low wall the fire spot is the hide spot, stood up in; behind a taller box it is one slot past the face's end. Search: the hide spot within 25 m of the sniper (`SearchMeters`), the fire spot 35–65 m from the target (`MinRangeMeters`, `MaxRangeMeters`, and never beyond the rifle's 70 m), both inside its leash under Defend or no order, neither nearer any threat than 30 m (`StandoffMeters`), the hide spot not claimed by another unit's cover or hide spot. Best: the shortest walk in bands of the pair's 2.5 m, then the fewest threats that see the fire spot, then the widest angle off its squad's axis (a flank), then the shortest walk. A pair is kept while `KeepsPeek` says it still does; one that no longer does is searched again. |
| Targets | `MarksmanPlan.ChooseTarget`: the squad's focus when it is a candidate; else one a friend is engaging; else, and among those, the slowest, the weakest, the lowest id. When no pair sees that one, the next it would choose, and so on; when none, a pair that only hides it from the nearest threat, with no target to peek at. |
| Facts | `Peek` (`PeekState`): none · away · hidden · ready · exposed — the pair is the scan's; in the hide spot from 1.0 m, held to 1.6 m (`CoverBands`); ready after `MinHideTicks` (2 s) there; exposed from popping out until it has ducked. `PeekTarget` (a target the fire spot sees); `Standoff` (a threat inside 30 m); `Burned` (fired upon while exposed, or `PeeksPerPair` (2) peeks from one pair). Doctrine is the unit's trait, read by a condition, not a fact. |
| Domain | `displace` [Burned ∨ Standoff] `Relocate`: to the pair the scan found — which, while burned, has its fire spot ≥ 8 m (`RelocateMeters`) from the last and ≥ 6 m (`RecentFireMeters`) from every one of the last 20 s (`RecentFireTicks`); Burned ends when it is hidden at such a pair, or after 20 s (`BurnedMaxTicks`). `engage` [Peek=ready ∧ PeekTarget] `PopOut` → `FireFromPeek` {≤ `PeekMaxTicks` (4.5 s) from popping out, ≤ `ShotsPerPeek` (2; the rifle fires every 2 s), the target named so it is acquired first} → `Duck`. `hide` `ToHide`, crouched in the spot behind a low wall. `ToHide`, `Duck` and `Relocate` hold fire beyond 30 m (`UnitIntent.HoldFire`, `HoldFireMeters`): the engine leaves such a target alone. No pair: fall through to the order's branches, as a rifleman. |
| Bounds | A walk to a hide spot, under `ToHide` or `Relocate`, of more than 12 s (`PeekWalkMaxTicks`) gives peeking up for 10 s (`PeekRetryTicks`): no pair, the order's branches. Every operator holds only while micro-autonomy is on, it has a pair and its order is one it peeks under; `PopOut` and `FireFromPeek` also while it has a target. |
| React to fire | Not for a marksman with a pair (`Peek=none` on the select and its executing conditions): its hide spot is concealed from where the fire came from already, which is one of the pair's threats. Found in T4's first runs: React stood it up to fire back, it saw its shooter, a target of its own ended React, `ToHide` crouched it, it lost the target, and React began again, every scan. Without a pair it reacts as a rifleman does. |
| `unit_task` | Goals 21 to hide, 22 pop out, 23 fire from a peek, 24 duck, 25 relocate. Behind a low wall a duck begins and ends on one tick, so 24 is seen only from a block. |
| The commander's | As built in T7: a computer strategist under `htn` trains snipers at its finished sniper towers up to `StrategistTraits.Snipers` (2) on the field, counting the ones queued, once it has the garrison's four riflemen on the field. A sniper joins a squad holding a zone — the garrison at home, or a squad sent to reinforce one — the fewest snipers first, then the nearest; the garrison's are on top of its four riflemen. Never the scout or an assault being formed: with no squad holding ground (the garrison out on an assault, say) it waits in no squad. A squad it joined that is later sent to attack takes it along, as it takes any member. |
| In a drill | As built in T6: overwatch (`DrillRole.Overwatch`, task `Overwatch`), not an element and no spot of the drill's. Its "engage" needs the drill to be bounding, at its grenades or rushing (`IfPeekTimed`), so it pops out while an element moves; between, it waits hidden. With no pair it falls through to taking the point. |

### 5.4 Grenades at known enemies behind cover — requirement 4

| | |
|---|---|
As built in T2 (`Grenades.cs`'s `GrenadePlan`, `GrenadeClaims` and `GrenadeSim.TrySolveOver`;
`UnitManager.Grenades.cs`; the unit domain's "grenade" select, below Retreat and above React to
fire):

| | |
|---|---|
| Who | A unit with a doctrine and a grenade ready (`GrenadeSim.AiReady`: one left, 6 s since its last), its micro-autonomy on, no target of its own, its order not a build, a walk to a vehicle or an unload, its squad not falling back. The plan had any unit on foot; a builder's micro-autonomy means nothing on the card (§5.9), so it does not throw on its own either. |
| Candidates | On the unit's scan: every ground-force player the side remembers (`ContactMemory`) seen ≤ 3 s ago (`GrenadePlan.FreshTicks`) and still alive — as a gunner stops firing at a dead target (`Suppress`) — and the unit's own fired-from point while its window is open; 6–28 m from its eye; behind a `CoverBoard` box — the line from its eye to 0.5 m above where the enemy was recorded crosses one (`HiddenAimMeters`: a crouched player's recorded position is its origin, 0.3 m off the ground, so the plan's chest is over a 1.1 m wall). A fired-from point within 3 m of a contact in the list is that contact. On the way first (within 6 m of the line to where its order goes), then the nearest. From T6, its squad drill's fired-from points as well, each by the tick its round came (§4.2). |
| Arc | `GrenadeSim.TrySolveOver`: today's low arc, flown tick by tick through the projectile integrator against `CoverBoard.FirstHit`; it comes to rest against the first box it strikes, else where it comes down, and the throw is made only if that is within `KillReach` of the enemy, measured flat: the blast's lethal distance from a full-health body (140 × (1 − d/7) ≥ 100 → 2 m) against a 0.5 m capsule ending at the feet, 2.45 m. A blast is not stopped by walls (`CombatManager.Explode`), so a grenade that stops against the near face of the wall an enemy crouches behind kills them, and one that stops against a 3 m block between them does not. **No high arc**: at 18 m/s the high root is still in the air when the 3 s fuse runs out at every range `GrenadeTests` tries, 6 to 28 m, so the plan's fallback never lands. Seen from above a flight is a straight line (drag acts along the velocity), so the boxes near it are gathered once (`CoverBoard.Near`) and each chord asks only those. A unit that finds no arc does not look again for a second (`Unit.NoArcUntilTick`). |
| Claims | `GrenadeClaims`, one table per side: one claim per contact, per 3 m cell for a fired-from point, for 4 s (`GrenadePlan.ClaimTicks`) after the throw — one grenade per hidden enemy at a time. Checked on the scan and again at the throw. The plan put them on the squad's `DrillBoard`; T6 kept the side-wide table, the stricter of the two. |
| Planner | `UnitFact.Grenade`, set on the scan; `ThrowGrenade` stands for one tick with `UnitIntent.ThrowAt` and `ThrowPoint`, and the engine throws that tick and clears the fact, thrown or not (`UnitContext.Threw`). Above React to fire: a unit running for cover throws on the way. `unit_task` goal 20. |
| Engine half | `UnitManager.ThrowAtHidden`, a second path beside `ServerThrow`'s (unchanged): from where the unit stands that tick, `ShouldThrow` with `targetInCover: true`, `targetSpeed: 0`, the claim, then `TrySolveOver` again; `grenade_thrown` with `hidden` 1. `htn` only, as every plan is. |
| In an assault | As built in T6: the drill's grenades phase (§5.5) holds the assault in its spots while a member with a grenade ready is 6–28 m from the threat point; the throw is this section's, at the squad's list among the candidates; the rush begins 2 s after an assault member's throw, or after 5 s without one. |

### 5.5 The squad drill: fire and manoeuvre — requirements 1 and 5

As built in T6 (`DrillDomain.cs`: the facts, phases, traits, context and domain; `SquadDrill.cs`:
`DrillRoles`, `DrillBoard`, `SquadDrill`; `UnitManager.Drill.cs`, the engine half; the unit
domain's "drill" select, §5.0.1):

| | |
|---|---|
| Squads | Board squads with ≥ 2 elements under an Attack or an objective (an Attack naming no contact, or a Move, on a node). An element is a unit on the field and on foot with a doctrine whose micro-autonomy is on: not a builder, a tank, a technical, a truck, an aircraft, or a unit whose micro-autonomy is off, which keep today's behaviour. A person's squads as well as the commander's: the drill is how an order is carried out (D1). Not Defend (the ring, React and "answer a call" cover it), Patrol, a Move that is not an objective, or Build; not while the board says the squad is gathering or falling back. |
| Cadence | Every 10 ticks per squad, staggered by board slot (`SquadDrill.IsDue`: tick mod 10 = slot mod 10), after `CountSquads` and before any unit moves. Eight squads: at most one decision a tick; since [`SQUADS.md`](SQUADS.md) SQ0 the board has 16 slots (the commander's 8 and a person's squads), so at most two: slots n and n + 10 share a tick, for n from 0 to 5. With all 16 drilling the drill took 0.042 ms a tick, against 0.038 ms with eight ([`SQUADS.md`](SQUADS.md) SQ9). Units read their part off the board on their own scans, up to 10 ticks later. |
| Roles | `DrillRoles.Assign`, in unit id order. Gunners: base. Marksmen: overwatch. Riflemen, with a gunner: the assault, bounding in halves A and B when there are four or more, together (A) below that. Without a gunner: halves A and B, the first ⌈n/2⌉ in A; A is the base until a half has bounded, and from then the half not moving is — behind a bound, and when the squad sets its base again (`DrillContext.RiflesBase`), so a bound stopped for want of the holding half's fire sends that half to its fire positions, not the half on its way. A member that is not an element has no role. |
| List | §4.2, on each decision (`SquadDrill.GatherEntries`): every contact the side remembers and has not seen die since, and the squad's fired-from points, kept on the board 8 s after the round (`DrillBoard.RememberFired`, 16 a squad), one within 3 m of a contact being that contact; only those within 60 m of the squad's centroid or of the line from it to where its order goes; and, since T8, a contact more than 5 m behind the squad, over 20 m from where its order goes, only when a member was fired upon from within 5 m of it. The threat point: the entry with the most elements fired upon from within 5 m of it, then nearest that line, then the lowest owner id (a contact before a fired-from point), then the earlier. It is held through a lull for as long as the drill is in contact. |
| Facts | `Contact` none · known · fired upon (an element in its window), held 5 s after the last threat point (`QuietTicks`). `Base` none · moving · firing: none until the drill sends its base (on going to ground or setting it), firing while a member at a fire position — or, in a bound, a member holding — fired a round in the last 2 s since it was sent (`Unit.LastShotTick`); out of contact it stands down. `BaseLate`: sent 6 s ago. `Range` from the leading element (the nearest assault member) to the threat point: far (> 45 m) · bound · assault (< 20 m), each edge held 2 m past itself. `Arrived`: every member of the element bounding within 1.5 m of its spot. `Objective` none · approach · on (§5.0). `HasGunner`; `Grenade` (an assault member with a grenade ready 6–28 m from the threat point); `GivenUp`; `Moving` (the half bounding, the bound's own). |
| Domain | In priority order: `hold the point` [Objective=on] `HoldPoint` {Objective=on}; `given up` [GivenUp] `Approach` {GivenUp}; `get into cover` [Contact=fired upon ∧ Base=none] `GoToGround` {≤ 4 s, Contact≠none}, then the base is set; `assault` [Range=assault ∧ base ready ∧ Grenade] `Grenades` → `Rush`, else [Range=assault ∧ base ready] `Rush`, each {Contact≠none, Range=assault}; `bound` [Contact≠none ∧ base ready] `Bound` {base ready: out of contact the base stands down, so this ends it too}; `establish base` [Contact≠none] `SetBase` {Contact≠none}; `approach`. "Base ready" is Base=firing ∨ BaseLate: the squad does not bound until the base fires, or 6 s after it was sent. `Grenades` ends 2 s after an assault member's throw, or after 5 s with none. |
| Bound | `Bound` starts with the first half — A with a gunner, B without one, A was the base — and hands over to the other when every member of the moving one is in its spot, or after 8 s; with one half, that half again from where it got to. Each hand-over is a new bound, numbered (`DrillIntent.BoundSerial`), once a decision at most. |
| Tasks | `DrillRoles.TaskFor`: in contact the base's is `FirePosition`; the assault's `Ground` while going to ground (the rifle base's `FirePosition`), `Hold` while the base is set and for the grenades, `Bound` for the half moving and `Hold` for the other, `Rush` in the rush; a marksman's `Overwatch`. Approaching or holding the point, none. |
| Spots | All cover-board searches (rule 6), claimed against the rest of the squad and every other unit's cover, hide and drill spot (`Unit.DrillSpot`). Fire position: §5.2's, kept while it is still in the band behind a box low enough to fire over that still hides it. Ground: as React's (§5.1) against the threat point — a low wall within 10 m on the way to the point, else anything that hides it within 6 m, never round a box towards the threat — kept while it hides; none in reach, whatever spot it has while that hides, else where it stands. Bound: found once per bound from where the member stands then, and kept for it: a low wall it can fire over, else any box, within 12 m, at least 5 m nearer where the order goes than it is (`CoverQuery.MinProgressMeters`), no further than it from there, within 8 m of the line, never round a box towards the threat, and no nearer the threat point than 12 m; with none, an open point 8 m on along the axis (short of the point), the half's points 3 m apart across it in the order its members stand across it (so no two cross), and never inside the 12 m — halved twice, then where it stands. Hold: the spot it has. Rush and overwatch: none. |
| Unit operators | `DrillGround` (goal 28): to its spot without stopping, firing on the way; in it, or with none, it holds. `DrillFirePosition` (29): the same, and firing at the threat point raised 1.3 m (`UnitIntent.FireAt`) when its scan finds that in its engage range with a line over the cover board — a place, nobody's focus, no grenade by it. `DrillBound` (30): to its spot, not stopping, firing on the way. `DrillHold` (31): in its spot, firing at the threat point while an element bounds, throws or rushes; between, down behind its box when the spot is behind one and it has no target of its own. `DrillRush` (32): onto its post on the point, or the threat point under a plain attack, without waiting for the squad. A gunner as the base runs §5.2's operators at the drill's fire position. |
| Directive | `DrillBoard[squad]`: whether it drills, its phase, the half moving, the threat point, where the assault rushes, whether the base has lifted, the list (§4.2) and the base's places, and for each member its role, half, task and spot (`DrillDirective`). Units encode `DrillPhase`, `DrillTask` and `DrillSpot` (the spot's band, every tick) from it on their scan (`UnitManager.SenseDrill`); a gunner's places, a grenade's candidates and a marksman's threats take the squad's fired-from points from it. |
| Give-ups | 4 s to go to ground; 6 s for the base; 8 s a bound; 5 s for a grenade; 60 s in contact in all (any threat point: the clock starts again only out of contact), then the squad approaches without a threat point for 20 s (P4). H6's stall — a squad 50–60 m short of a node for a minute, killing a raider each time it respawned (HTN_BOTS.md §5.3, "fresh rounds") — is this case. |
| Pre-emption | Retreat pre-empts any role. React to fire does not pre-empt a unit on its way in the drill — going to ground, bounding or rushing (`UnitContext.MovesInDrill`) — and does pre-empt the half holding and the base. A new order resets the drill (a board squad formed or ordered again: `Squad.FormedTick`, `OrderedTick`). |
| `squad_drill` | On each phase change, the squad's slot, the phase by its `DrillPhase` number (1 approach, 2 hold the point, 3 go to ground, 4 set the base, 5 bound, 6 grenades, 7 rush, 0 no drill), how many elements, and its threat point. |
| Debugger | `HtnDomainKind.Drill` and `AiEntityKind.Drill` (a drill by board slot): its trace, threat point, rush point and every member's spot; a unit's inspection adds its drill task, its spot, its squad's threat point and the place it fires at (`ai_plan drill <slot>`, `ai_tree drill`; AI_DEBUG.md). The debug HUD's `drill` row lists each squad drilling and its phase. |

### 5.6 A Move to a control point — requirement 5

As built in T6:

- `UnitManager.Encode` marks an objective for a Move whose target is on a node, by the rule it uses
  for an Attack, for a unit with a doctrine whose micro-autonomy is on and whose board squad is not
  falling back (`UnitContext.TakesPointUnder`); `SenseObjective` applies the same rule every tick,
  so switching micro-autonomy off turns the take back into an obeyed Move on that tick.
- The point's three methods moved from Attack into the "take the point" select that both kinds
  reach (§5.0.1). Attack's chasing methods (engage focus, support, advance) stay Attack-only, so a
  Move does not chase what it sees off the point: its subgoals are cover, suppression, grenades and
  the team's bounds, all towards the point.
- A Move anywhere else keeps today's Obey, plus React to fire under its cap.
- **No new order kind.** The first cut of this plan had a `Rush` order for "just go". Micro-autonomy
  off (§5.9) is that, for a person; for the commander, whose retreats are moves so as not to stop
  (HTN_BOTS.md §5.3), units in a squad whose board phase is falling back do not react, and the
  commander's Refill move sets that phase as Retreat's does. Its supply trucks take no part in
  React, and since T6 none in taking a point either: a Move objective needs a doctrine.

### 5.7 Ground bots perceive fire — needed to measure requirement 1

As built in T5:

| | |
|---|---|
| Sense | `CombatManager.NoteRoundAtBots` and `NoteBlastAtBots` (`CombatManager.FiredUpon.cs`), beside `UnitManager.NoteRound`: every chord of a round of the strategist's side — a unit's or a structure's — against every ground player whose `PlayerCombat.PerceivesFire` is set, which the bot director sets on a bot that plans. Passing within `NearMiss.Meters` (1.5 m) of its capsule, hitting it, or a blast reaching it writes `PlayerCombat.LastFiredUponTick`. A person's is never written, nor a legacy bot's (T-D6). |
| Fact | `GroundFact.Suppressed`, every tick in the pilot: within `SuppressedTicks` (1.5 s) of that tick. The AI debugger names it. |
| Down | `HoldCover`, which runs only in the spot, suppressed: `GroundIntent.Duck` → `BotSituation.Duck` — crouched as for a reload, neither firing nor throwing, reloading if it needs to — for `SuppressedMaxTicks` (3 s) from the tick it goes down in that suppression; then it stands regardless and fights while the fire goes on. A lull of 1.5 s ends the suppression, and the next round starts the clock again. The clock starts when it goes down, not when the fire began: a bot that ran to its spot under fire would otherwise arrive with its three seconds spent. |
| Pre-emption | "fight from cover" needs `Contact=visible ∨ Suppressed`. The plan's case — Suppressed letting cover pre-empt "engage" — needed nothing: cover already pre-empts a fight in the open whenever a spot exists (COVER.md §5, P2). What `Suppressed` adds is the bot whose fight is out of sight, a ghost, with a spot it kept: it goes to the spot rather than investigating. |
| Fire it cannot place | Attack's select and both cover operators hold on `Contact≠none ∨ Suppressed`, and the pilot keeps its spot while suppressed (`BotPilot.SenseCover`): a bot down behind its wall for long enough that the team forgets who is firing (8 s) is still being fired at, and stays. Found in the done-when round: it walked out to its node under the fire. With no spot, suppression gives it nothing to do and its plan is as before. |

### 5.8 Posture, and the unit snapshot v2

Needed for a sniper's low-wall peek (§5.3) and for reloading or returning fire behind a 1.2 m wall
(§5.1, §5.2). As built in T3:

| | |
|---|---|
| Body | `UnitBody` (`Scripts/Sim/UnitBody.cs`, engine-free): height, eye, hitbox, protect height and speed by posture. `UnitDefinition.CrouchHeightMeters` and `CrouchEyeHeightMeters`, 1.0 m and 0.85 m for the four units on foot, nothing for a vehicle or an aircraft, which stand. The plan's 1.1 m is the sandbag wall's own height: a standing player's line over the wall's back edge still clips the crown of a 1.1 m capsule 0.6 m behind it, at every range from 5 to 60 m, and 1.0 m is clear at all of them (`UnitBodyTests`). |
| Crouched | `Unit.Posture`, set every tick from `UnitIntent.Crouch` (legacy plans nothing, and stands). The hitbox and the collider are the crouched capsule, the eye is 0.85 m, it walks at half speed, and it does not fire or throw: the weapon still steps, so a reload runs on. `VisibilityService` and every line of sight start at `EyePosition`, so a crouched unit sees nothing over a wall it is hidden behind. |
| When | `ReturnFire`, whenever it is not firing back (more than 2 s since a round, or a shooter beyond its engage range) and has no target of its own. Under micro-autonomy, any unit in its spot behind cover — `HoldCover`, `HoldPointCover`, `ReturnFire` — while its weapon reloads (`UnitContext.SenseWeapon`, a field, not a fact: nothing is planned on it). From T4, a marksman in its hide spot behind a low wall (`ToHide`, `Duck`, `Relocate`), standing to peek. |
| Cover | `UnitCoverQuery` protects the body the unit has now — a crouched unit is behind cover behind a box that would leave it standing in the open — and fires from its standing eye, as it stands to shoot. |
| Client | `Unit.TakePosture` on each record, the collider and the drawing reshaped from the feet; demo playback goes through the same call. The posture is applied when the record is decoded, a snapshot interval before the drawn transform reaches its tick, as the state already is. |

The record is redesigned rather than squeezed (T-D4). Today's one flag byte packs a unit's body and
an aircraft's flight into eight bits with one spare (NETCODE.md §6.1); posture as an enum with room
does not fit, and the flight bits mean nothing to a unit on foot. v2 splits it:

| Byte | v1 (13 B) | v2 (14 B) |
|---|---|---|
| flags | state (2) · team (1) · aboard (1) · flight phase (2) · cannot land (1) · spare (1) | — |
| body | — | state (2) · team (1) · aboard (1) · posture (2: standing, crouched, two reserved) · spare (2) |
| flight | — | phase (2) · cannot land (1) · spare (5) |

The other fields are unchanged. Cost: 64 B more for a full field of 64, ≈ 1.3 KB/s per client at
20 Hz, against NETCODE.md §7's ≈ 20 KB/s downstream. `UnitSnapshot` and its `SizeBytes`,
`UnitFlags` (split into `UnitBodyFlags` and `UnitFlightFlags`; `PackHealth`, which `Structure` also
uses, stays), `UnitSnapshotCodec` and `Unit.ApplyRemoteState` (`Unit.cs:483`) change together;
`DemoFormat.Version` goes from 2 to 3, and
`DemoHeader`'s version check (`DemoHeader.cs:84`) refuses an older demo with its reason rather
than misreading it. No translation layer, as `DemoFormat.cs` already says of bumps.

### 5.9 Micro-autonomy — the strategist's switch (T-D7)

| | |
|---|---|
| State | `Unit.Autonomy`: `MicroAutonomy.Off` · `On`, server-side, per unit. Kept under legacy too, where nothing reads it. |
| In the planner | `UnitFact.MicroAutonomy`, written every tick from the unit, as `Order` is. Every method of §5 requires `On`; every operator of §5 holds while `On` (rule 2). It is a fact rather than a flag outside the planner so the debugger shows it, the domain tests cover it, and switching it is a replan like any other change. |
| What Off is | The unit domain as it is at `6213d05`: the order carried out as given, with H3–H6's and COVER.md's methods — keeping pace, focus fire, posts, fighting from cover on an attack or defend, taking a point on an attack. Not an element of a drill, never an objective under a Move, no React, no peeks, no deliberate suppression, no grenade at a remembered contact. Retreat and Resupply still follow `UnitStance` (D1), which is about who gave the order, not about this. |
| New units | Start with the team's default: the game mode's `UnitAutonomy` (on since T8; off before it), overridden by `--unit-autonomy on\|off`, and set in game by either strategist (two share the army; the last to set it wins, and both are shown it). A new round goes back to the default the server started with, whatever the last round set: one round's settings must not leak into the next's, which is what made scenario seeds depend on each other in HTN_BOTS.md §5.3. |
| In game | The selection card shows **Tactics: Auto / Direct** for the selection (**Mixed** when it differs) and toggles it; `H` (unbound in `project.godot`) toggles the selection; the HUD has the team default for new units beside the points. |
| Wire | `ClientSetAutonomy(int[] unitIds, byte mode)` and `ClientAutonomyDefault(byte mode)`, C→S, reliable, per click; the server checks the sender is a strategist and the units are its side's, as `ApplyOrder` does, counting what an honest client cannot send in `RejectedOrders`. `ServerAutonomyState`, S→C, reliable, **to strategist peers only**, whole — the default, then every living unit whose mode is not it (`AutonomyStateCodec`, 3 B + 3 B a unit) — on the barracks report's 5 Hz tick to every strategist peer not yet sent the current revision, so a peer that takes the chair gets it within 0.2 s. Not in the unit snapshot, which every ground client receives unfogged: a setting is an order, and orders are not on the wire to anyone (NETCODE.md §6.3). |
| Agent API | Strategist commands `autonomy {units, mode}` and `autonomy_default {mode}`; `welcome` says `unit_autonomy`, the server's default. Since T8 the unit block of the strategist observation carries the mode, the 15th float of each unit's record (`autonomy`), which changed the published layout: `gdpyr-agent-obs-2` → `-3` (AGENT_API.md §4, §6.2). |
| Scenarios | A spawn's `"autonomy": "on" \| "off"`; a strategist script's `autonomy` and `autonomy_default` commands; a scenario's `"unit_autonomy"`, which the harness passes to the server it starts as `--unit-autonomy`, as it does `bot_ai` — and its own `--unit-autonomy` overrides, as `--bot-ai` does. That is the A/B for every claim of §6: the same build, tactics on and off. |
| Commander | Sets nothing: its units take the team default, and it never changes a unit's setting, so a person sharing the army with it keeps the modes they chose. |

### 5.10 Escorting an exposed builder — requirement 6

As built in T9 (`Escort.cs`'s `EscortPlan`; `UnitManager.Escort.cs`; the unit domain's "guard a
builder" select, below Build and above the marksman):

| | |
|---|---|
| Who escorts | A rifleman or a heavy gunner (`UnitContext.Escorts`), its micro-autonomy on, holding ground — a defend order or none (`UnitContext.EscortsUnder`) — on the field and on foot, its squad not falling back. A marksman's part stays overwatch from its own concealment (§5.3). A move, an attack, a patrol, a build or a ride is carried out as given (HTN_BOTS.md §5.2). |
| Whom | A builder with a build order at its site — within 20 m of the structure's base point (`EscortPlan.SiteMeters`): working, or behind the cover it took from there — that is exposed: fired upon in its window (§4.1), or with a contact the side remembers, live or a ghost and not dead since, within 30 m of it (`ThreatMeters`). Its threat is where its fire came from, else the nearest such contact. |
| Who escorts whom | Once a tick, after the census and the drills and before any unit moves (`UnitManager.AssignEscorts`, `EscortPlan.Assign`): for each exposed builder — those fired upon first — the two (`PerBuilder`) nearest units that may escort and have it inside their leash, measured from the order's anchor; each escorts one builder. One that escorted it on the last pass counts 3 m nearer (`KeepMeters`), so two walking past each other do not swap; ties go to the lower id. Written on the unit as `Unit.Escorting`. |
| Spot | On the escort's scan (`SenseEscort`): a low wall within 8 m of the builder (`SpotMeters`) it can fire over at the threat, 6 m to its engage range from it, inside its leash — the board's search from the builder, with the side's claims; else a screen between the builder and the threat, 4 m out from it (`ScreenMeters`), less where that would put it within 6 m of the threat, two escorts 3 m apart across the line in slot order (`ScreenPoint`), brought inside its leash (`IntoLeash`). In the open, its body is between the builder and the fire. One spot a unit: one reacting to fire keeps its fire-cover spot, and its guard spot is the screen until that ends; while it escorts, the fight's cover is not looked for. |
| Fact | `UnitFact.Guard`, a `CoverState`: none (escorting nobody) · near · in. The duty and the spot are the scan's, the band every tick's, as `DrillSpot`'s are. |
| Operator | `GuardBuilder` (goal 33): to the spot without stopping, firing on the way; in it, holding, standing to fight — standing watch, not down behind the wall, except to reload behind a box (§5.8). A target of its own it fights from there. Covering fire: at where the builder's latest round came from, for 2 s after each (`ReturnFireTicks`), when the scan found that inside its engage range with a line over the cover board — a place, nobody's focus, no grenade by it, as `ReturnFire`'s. |
| Shooter | `AcquireTarget` tries whoever last fired at the builder it escorts after its own shooter and before the squad focus, by the same rule: one ray, replacing the search's when it is clear; when it is blocked, neither the focus nor the search pays for it again (§4.1). |
| Bounds | Distance: the leash — the builder must be inside it, and the spot is brought inside it. Time: the duty lasts while the builder is exposed and at its site, and no longer; there is no cap under a defend order or none, as React and a gunner have none there (§5.1, §5.2). A walk to the spot of more than 12 s under one operator (`GuardWalkMaxTicks`) covers the builder from where it stands (P4). |
| Domain | `guard a builder` [MicroAutonomy=on ∧ Doctrine∈{rifleman,gunner} ∧ Order∈{Defend,None} ∧ SquadPhase≠falling back ∧ Guard≠none] `GuardBuilder`, holding by one executing condition, the same every tick (AI_DEBUG.md §3.1). Below Retreat, Grenade, React to fire — which looks after the unit itself — Resupply and Build; above the marksman, the gunner and Defend Zone, so a garrison's posts give way to the builder putting up its walls. |
| Knowledge | The builder's fired-from point and its shooter's id are shared with its escorts, as a squad's are among its members (§4.2, rule 4); none of it enters `ContactMemory`, and an escort shoots the builder's shooter only once it has a line to them. |
| Not changed | What a builder does: it hides when hit, as before (§5.1, "Builder"). The commander: nothing; its garrisons hold ground under Defend, so a builder digging in for them (COVER.md §7) is escorted by them. Legacy plans nothing. |
| Debugger | `Guard` among the unit facts; `GuardBuilder` a Defend Zone task; the intent's point is the spot and `FireAt` the covering fire. The debug HUD's `fire` row counts builders escorted. The unit domain is 99 tasks and 217 conditions (96 and 212 before). |

### 5.11 Under the engagement pacing

[`ENGAGEMENT.md`](ENGAGEMENT.md) (`--unit-pacing on`, off by default (E8)) changes how the behaviours above
fire, throw and spread out, not what they decide:

| Behaviour | Under the pacing |
|---|---|
| React to fire (§5.1) | The plan feels a round 0.15–0.6 s after it, seeded per unit, so a squad flinches one unit after another; the engine's cover searches and the drill know of it at once. In `ReturnFire` behind a low wall a unit keeps the cover rhythm. A dry unit answers nothing: it runs to its spot without firing and stays crouched in it. |
| Base of fire (§5.2) | A heavy gunner at a target it sees fires bursts of 6–10 rounds with 0.8–1.5 s between; at a place, `SuppressPoint`'s 1 s on and 1 s off, as before. It carries 300 rounds; dry, it suppresses nothing and is never the base. |
| Marksman (§5.3) | Unchanged: outside the hit tokens (E-D3); its two shots a peek are its own rhythm. |
| Grenades (§5.4) | One throw per board squad in 8 s, one per player or place fired from in 4 s for the side, and 4–8 s between a unit's own. |
| The drill (§5.5) | Open rank 5 m; ground and bound spots 4 m from the squad's others, at most two to a box; half the holders cover each bound, by their half's bound count; a holder that does not cover fires only within 10 m and stays crouched; a holder in `DrillHold` or `DrillFirePosition` behind a low wall keeps the cover rhythm; a dry unit takes no part. |
| A move to a point (§5.6) | The commander sends an assault of more than four on foot as teams on separate axes ([`HTN_BOTS.md`](HTN_BOTS.md) §5.3); a squad walks on lanes 5 m apart and waits on posts 5 m apart. |
| Ground bots (§5.7) | Rounds on the miss ring pass within 1.5 m of a player, so a ground bot is suppressed more often; `ground_suppressed` counts its time suppressed and ducking (E8). |
| Posture (§5.8) | The cover rhythm adds a crouch: through each pause between bursts in a spot behind a low wall, standing 0.3 s before the next burst. |
| Escort (§5.10) | `GuardBuilder` does not keep the rhythm: an escort stands watch. |

---

## 6. Phases

Estimates in solo-dev days, as HTN_BOTS.md §6. Every phase is under `--bot-ai htn`. The team
default (`UnitAutonomy`) was off until T8, so each phase before it left a round played as before
unless a strategist or a scenario turned micro-autonomy on; T8 turned it on.

### T0 — Sensing and the switch (1.5 days)

- `Projectile.Origin`, `ProjectileSegment.Origin`; `FireMemory`; `NearMiss` and its call in
  `ResolveSegment`; hits through `Damage`; `Doctrine` on `UnitDefinition` and the eight `.tres`;
  the three agent events and the harness's vocabulary for them.
- Micro-autonomy's server half (§5.9): `Unit.Autonomy`, the fact, the two requests, the
  strategist-only state message, `UnitAutonomy` and `--unit-autonomy`, the scenario spawn field
  and script command, the agent commands.
- Tests: `NearMissTests` (geometry, broad phase, victim excluded, fused rounds, determinism, 0 B);
  `FireMemoryTests` (window, kinds, seeded and bounded error, shooter id); `LaunchOptionsTests`;
  request validation (wrong team, not a strategist); the state message's codec; scenario and agent
  command parsing.
- **Done when:** the debug HUD counts units fired upon and near misses in a `--listen` round;
  `unit ms` at 64 units moves by less than run-to-run noise; a scratch program puts the near-miss
  pass under 20 µs a tick with 64 units and 30 rounds in flight.
- **Result — built.**
  - `dotnet test`: 1772 passed, 0 failed (1704 before; 68 new: 17 in `NearMissTests`, 13 in
    `FireMemoryTests`, 9 in `MicroAutonomyTests`, 9 in `LaunchOptionsTests`, 9 in
    `TrainedUnitResourceTests`, 7 in `ScenarioTests`, 3 in `AgentEventTests`, 1 in
    `ProjectileSimTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors; the playtest harness
    and the agent client build.
  - **Cost.** A scratch program, not committed, doing what `NoteRound` does without the engine — 30
    chords a tick, each against 64 units spread over 120 m × 60 m, recording what each near one
    perceives — for 3,600 ticks after 1,000 of warm-up, `TieredCompilation` off: 7.86, 8.06 and
    10.64 µs a tick over three runs, 9.02 notes a tick, **0 B**; Intel Xeon @ 2.80 GHz, .NET SDK
    8.0.132. Without the per-chord box (`NearMiss.Chord`), building every unit's capsule first,
    it was 35.0–38.4 µs, with the same 9.02 notes a tick: the box is why the pass is under budget,
    and `NearMissTests` checks it never turns away a body the exact test keeps.
  - **In a round** (Godot 4.6 .NET, headless, through the harness; a temporary probe, not
    committed, printed each unit's fire memory and mode every second). A scripted ground seat
    firing a rifle down a line 50 m long, past three riflemen outside their own 45 m sensor: the one
    in the line recorded 5 hits, as many as the round's 5 `damage` records, and died; the one 1.2 m
    beside the line recorded 47 near misses by tick 300 and 139 by tick 840, its perceived origin at
    z = 47.5 to 51.2 against a muzzle at z ≈ 50 — on the line, within the ±5 m that 10 % of 50 m
    allows; the one 20 m off it recorded nothing. In the same round a scripted strategist seat's
    `autonomy_default on` left the three existing units as they were and changed the default; its
    `autonomy` on one unit and then another changed each, and each unit's `MicroAutonomy` fact
    followed within the tick; a spawn's `"autonomy": "on"` started that unit on. A second round,
    a rifleman 15 m from a crouched player, recorded `grenade_thrown` with `tier` 0 and `hidden` 0.
  - **Scenarios**: `./scripts/playtest.sh Tests/Scenarios/*.json` on this build, headless, default
    `htn` and micro-autonomy off: 23 of 23 passed, 0 failed, in 36 min 11 s (recorded after the
    T0 commit, on that commit's build).
  - **Differences from the plan above.** Hits are recorded where the round is resolved
    (`NoteRound` naming its victim), not inside `Damage`, so a blast and a swing are recorded by the
    same call; §4.1 says so. `unit_task` and `squad_drill` are not added yet: nothing emits them
    before T1 and T6, and a kind nothing emits is one a scenario can name and never see.
  - **Not checked.** The debug HUD's `fire` row on a display — its text is `DescribeFire`, which
    the probe printed; `unit ms` at 64 units in the engine; `ServerAutonomyState` reaching a
    networked strategist client, and the request validation (`ApplyAutonomy`, engine-side as
    `ApplyOrder` is, so not in `dotnet test`) refusing a ground peer or another side's unit — the
    round above exercised only a strategist seat's accepted commands. All four are for T1's
    display check, which has the selection card to look at.

### T1 — React to fire, the shooter, the in-game switch (1.5 days)

- §5.1; §4.1's shooter preference; the selection card's toggle, the `H` key and the HUD default
  (§5.9); the commander's Refill move marked falling back.
- Tests (`UnitHtnTests`): each row of §5.1; pre-emption of a running Obey and Advance; the Move cap
  and its reset on a hit; no React in a squad falling back; every new operator ending when its
  premise goes and when micro-autonomy goes off (the existing operator theory, extended); a switch
  on pre-empting Obey; 0 B over 64 units × 7,200 ticks.
- Scenario `tactics_react_to_fire`: riflemen ordered to move past a scripted ground seat firing
  from 50 m, beyond their 45 m sensor. Claims: `unit_task[goal=TakeCoverFromFire]` ≥ 1 every
  seed; every unit that lives arrives (the cap); units lost below the same scenario with
  `--unit-autonomy off`, over the seeds.
- **Done when:** a display check shows the card's toggle, `Mixed` on a mixed selection, and a
  second strategist's client showing the first's change.
- **Result — built.**
  - `dotnet test`: 1823 passed, 0 failed (1772 before; 51 new: 34 in `ReactToFireTests`, 11 in
    `CoverTests`, 4 in `MicroAutonomyTests`, 1 in `FireMemoryTests`, 1 in `AgentEventTests`).
    `UnitHtnTests`' 0 B population (64 units × 7,200 ticks) has two more situations, a defender
    fired upon running to cover and in it; `CommanderHtnTests` checks both Refill moves are
    falling back. `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors; the harness builds.
  - **The tests test something.** One piece removed at a time, each made tests fail, and each
    restored passed: the micro-autonomy executing condition (3 failed), the cap (2), the
    not-falling-back condition (3), the doctrine condition (1), a hit lifting the cap (1), the
    Refill moves marked falling back (1).
  - **Scenario** `tactics_react_to_fire` (headless, through the harness). Its claims: 0 pilot
    fallbacks, and on every seed at least one `unit_task` with goal 18 (take cover from fire) and
    node 0 captured by the strategist side. Its first runs found a defect the unit tests had not:
    riflemen between the wall and the shooter walked round the wall's end, down the line of fire,
    to the spot behind it, and died. `CoverQuery.StaySameSide` is the fix, and the scenario's wall
    stands at z = −8. On the T1 commit's build, seeds 1–3:

    | | micro-autonomy on | off (`"unit_autonomy": "off"`, otherwise the same file) |
    |---|---|---|
    | Claims | 3 of 3 held | `unit_task` 0 of 3 seeds — the claim fails, as it should; the other two held |
    | `unit_task`: take cover from fire · return fire | 3 · 1, 2 · 1, 2 · 0 | none |
    | Hits on the riflemen (20 damage each) | 6, 7, 6 | 6, 6, 6 |
    | Riflemen killed | 0 | 0 |
    | Node 0 captured, ticks after the round starts | 1,213 every seed | 1,234 every seed |

    The riflemen take cover from fire they cannot see and still arrive (21 ticks sooner than with
    it off): T1's claims. They are not hit less for it here (19 hits on, 18 off), and nobody dies in
    either, so the plan's third claim, units lost below the off run, is not in the file: this
    geometry, one 4 m × 1.1 m sandbag wall on the way, does not show a benefit. Whether reacting
    to fire saves units is for T8 to measure, over rounds with more exposure than this one.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the same build, default `htn` and
    micro-autonomy off except where a scenario sets it: 24 of 24 passed, 0 failed, in 38 min 35 s.
    Among them, the two commander scenarios, `htn_squad_retreats` and
    `htn_strategist_defends_node`, after the Refill moves were marked falling back.
  - **Display check** (Godot 4.6 .NET under Xvfb, `opengl3`, 1600 × 900: a host with
    `--listen --no-bots` and a client on it; a temporary probe, not committed, pressed keys, placed
    units, took screenshots and printed every unit's mode). Four riflemen and a builder selected:
    the card read "5 selected · tactics direct" and "Tactics: Direct (H)". After `H`: "5 selected ·
    tactics auto", the HUD line "tactics auto for 4", and on the host the four riflemen on, the
    builder off. A fifth rifleman placed and all selected: "6 selected · tactics mixed (4 of 5
    auto)", "Tactics: Mixed (H)". The HUD button read "new units: Direct", then "new units: Auto"
    after the default was switched, with no existing unit changed. The client, on the ground force,
    asked for all six units off: the host's rejected-order count went from 0 to 1 and no unit
    changed. The client then joined the strategists: the state it received was the host's —
    default on, the four riflemen on, the builder and the fifth rifleman off — and its card read
    "6 selected · tactics mixed (4 of 5 auto)". The check also showed the key list, a line longer,
    running off the bottom of the screen (26 px a line, not 24); `KeysHeight` is 260 now, and a
    second screenshot has its last line at y ≈ 874 of 900.
  - **Differences from the plan above.** The tests are in `ReactToFireTests`, not `UnitHtnTests`.
    The cap is on every order that goes somewhere (a move, a patrol, an attack), not a move only,
    and a hit lifts it (§5.1 says why). A unit that holds a point does not leave it for fire cover.
    Fire back reaches only as far as the unit's engage range and never throws a grenade at the
    fired-from point. Build's `UnderFire` is not folded into `FiredUpon` (§4.1 says why). The drill's
    moving element, which the plan excluded, does not exist until T6.
  - **Not checked.** The debug HUD's `fire` row on a display; `unit ms` at 64 units in the engine;
    `ApplyAutonomy` refusing a strategist's request for a unit of another side — only a ground
    peer's request was refused in the round above.

### T2 — Grenades behind cover (1 day)

- §5.4.
- Tests (`GrenadeTests`): `TrySolveOver` over a 1.2 m wall and a 3 m block at 8–28 m, the high
  root's fuse margin, no arc; `GrenadePlan`'s candidates (hidden only, range, freshness) and claims.
  `UnitHtnTests`: the intent; nothing with micro-autonomy off; legacy unchanged.
- Scenario `tactics_grenade_behind_wall`: a ground seat crouched still behind a low wall
  (`scripts/crouch_still.json`) 15 m from three riflemen under an attack order. Claims:
  `grenade_thrown[hidden=1]` ≥ 1 every seed; the seat killed in ≥ half. Off, no hidden throw
  happens: today's rule needs the head to show.
- **Result — built.**
  - `dotnet test`: 1868 passed, 0 failed (1823 before; 45 new: 24 in `GrenadeTests`, 15 in
    `ThrowGrenadeTests`, 6 in `CoverTests`). `UnitHtnTests`' 0 B population has a 22nd situation,
    a defender with a hidden enemy to throw at; `AgentEventTests` pins goal 20. `dotnet build
    Gdpyr.csproj`: 0 warnings, 0 errors; the harness builds.
  - **The tests test something.** One piece removed at a time; the count of tests that failed:
    the micro-autonomy condition 2, the doctrine condition 1, the no-target condition 1, the
    falling-back condition 1, the executing conditions 6, the hidden test 1, freshness 2, claims 1,
    a box stopping the arc 8, the reach check 3. The no-target condition first failed nothing:
    the executing condition still kept the throw from running, so the test only saw "not
    throwing". Without the condition the planner plans the throw, aborts it and has nothing to
    do, every tick; the test now asks for the same goal as a unit with nothing to throw at, and
    fails without it.
  - **Cost** (a temporary test, not committed; Release, Intel Xeon @ 2.80 GHz, while a scenario
    suite ran on the same four cores): `TrySolveOver` against a board of 128 boxes, 257 and 261 µs
    a call — `TrySolve`, today's solver, is 165 µs of it — down from 347–365 µs before the flight
    gathered its boxes once (one `FirstHit` over the whole board is about 2 µs, and a flight is
    about 90 chords). `Choose` over seven candidates, 3.5–4.7 µs. A unit solves on its scan only
    with a grenade ready (6 s after its last), a hidden candidate and no failed solve in the last
    second, and once more at the throw.
  - **Scenario** `tactics_grenade_behind_wall`. As planned it showed nothing about T2, and its
    runs found four things. (1) Riflemen placed in sight of the seat saw it standing before its
    first crouch, and today's rule threw at it in the open (`hidden` 0) and killed it; they now
    walk in from 66 m on a move order, after it is down. (2) The plan's 1 m chest, above a crouched
    player's recorded position, is over a 1.1 m wall: no candidate was ever hidden;
    `HiddenAimMeters` is 0.5 m. (3) A crouched player behind the wall is hidden from the riflemen
    and from the side's fog alike, so the side needs eyes on the flank: a dropship, which sees and
    never shoots. At 25 m it lost the seat as the riflemen closed in — the fog asks only the 3
    nearest sensors per contact (`SimConfig.FogLineOfSightCandidates`), and three riflemen nearer
    than it, all blind, crowded it out — so it stands 12 m off. (4) A second rifleman threw at the
    dead seat's last position after the first claim ran out; dead contacts are no longer candidates.
    Claims: 0 pilot fallbacks; `grenade_thrown[hidden=1]` ≥ 1 and `[hidden=0]` none, every seed; the
    seat killed in at least half. Seeds 1–3, on the build before the flight gathered its boxes once
    (which gives the same answers, `CoverTests`) and before the one-second back-off:

    | | micro-autonomy on | off (`"unit_autonomy": "off"`, otherwise the same file) |
    |---|---|---|
    | Claims | 4 of 4 held | the hidden throw and the kill fail on every seed, as they should |
    | `grenade_thrown`, hidden | 1 a seed, by the same rifleman on its walk, about 28 m from the seat | none |
    | Damage to the seat | 108.2, 110.5, 111.2: killed when the fuse ran out, 3 s after the throw | none; alive at the end |

    The side spots the seat 62 ticks into the round in every run, on and off. Off, the riflemen
    walk up and stand 16 m from a player they cannot see, which is today's behaviour. On the T2
    commit's own build, both runs gave the same results to the tick: the throw at tick 572, 568
    and 570, the same damage, the kill 180 ticks later; off, no throw and the seat alive.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T2 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 25 of 25 passed, 0 failed, in
    40 min 25 s. A first run reported `armour_small_arms` failed with a damage record naming a
    seat the scenario does not have: a suite started before it, which had been meant to be
    stopped, was still running on the same ports. With every stray server stopped, it passed.
  - **Found in T1, fixed here.** A unit firing back at a place (`FireAtPlace`) has no target of its
    own, but `Planned` passed the engine's "has a target" to `Track`, which banded it as one: under
    a defend order, an attack or none, the reaction's executing condition (nothing of its own to
    fight from cover) ended it the tick after it began firing, and the next tick, with no fire at a
    place, began it again. `Planned` now passes `hasTarget && !firingAtPlace`. Found by reading;
    no scenario shows it, because a unit fires at a place only when the shooter is within its
    40 m engage range and out of its sight, and every round from a shooter it can see within its
    45 m sensor makes that shooter its target. T1's scenario is a move order, which reacts either
    way.
  - **Differences from the plan above.** No high arc, and the arc is judged by where it comes to
    rest, not by clearing the wall (§5.4 says why). A doctrine is required, as for every tactic.
    Claims are per side, not on a squad's `DrillBoard`; squad-mates' fired-from points and the
    assault's first throws wait for T6. The hidden test aims 0.5 m above the recorded position,
    not at the chest. Contacts that have died since they were seen are not candidates. The tests
    are in `ThrowGrenadeTests`, not `UnitHtnTests`. Legacy is untouched: it has no plan, and
    `ServerThrow`'s path is the same code, with its launch (the throwing error, the spawn, the event)
    moved into `LaunchGrenade` for both paths to share.
  - **Not checked.** A grenade's cost per tick in the engine with many units; a display.

### T3 — Posture and the unit snapshot v2 (1.5 days)

- §5.8: the v2 record, the codec, the client's application of it, the unit's render, the demo
  version; crouching in `ReturnFire`, a gunner's reload and `Duck`. NETCODE.md §6.1 and §7 updated
  with the layout and the budget.
- Tests: `UnitSnapshotCodecTests` (every field round-trips, posture's reserved values decode to
  standing, decoding stays total); `DemoCodecTests` (a version-2 header is refused with its
  reason); `CoverTests` (crouched protect height); the crouched hitbox.
- **Done when:** `sandbag_cover` and the existing suite pass unchanged, a demo recorded on this
  build plays back with crouched units drawn crouched, and a display check shows a crouched unit
  behind a low wall hidden from a standing player.
- **Result — built.**
  - `dotnet test`: 1901 passed, 0 failed (1868 before; 33 new: 10 in `UnitBodyTests`, 9 in
    `UnitSnapshotCodecTests`, 8 in `TrainedUnitResourceTests`, 3 in `ReactToFireTests`, 2 in
    `UnitHtnTests`, 1 in `DemoCodecTests`). `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors; the
    harness builds.
  - **The tests test something.** One piece changed at a time, the count of tests that failed:
    `ReturnFire`'s crouch removed 2; crouching with a target of its own 1; `FireBack`'s range
    check removed 1; the reload crouch without micro-autonomy 1, or out of its spot 1; reserved
    postures read raw 3; the posture left off the wire 1; a body that cannot crouch crouching 1;
    the protect height ignoring posture 2; the crouched height ignoring posture 8.
  - **Display check and demo** (Godot 4.6 .NET under Xvfb, `opengl3`, 1600 × 900; a temporary
    probe, not committed). A `--listen` host recording a demo put a sandbag wall at (−60, 48.6), a
    rifleman behind it under a defend order with micro-autonomy on, and its own player standing
    56 m in front of it, beyond the rifleman's 45 m sensor; from 7.5 s to 16 s it wrote a near miss
    from the player's position into the rifleman's fire memory every half second. The rifleman
    went to `ReturnFire` and crouched — top of the capsule 1.50 m against the wall's 1.6 m, eye
    1.35 m (the ground is at 0.5) — and stood again when the window closed, 3 s after the last
    round. Through an 8° camera at the standing player's eye: standing, its head showed over the
    wall; crouched, nothing did. The demo, played back, showed the rifleman crouched from 8.6 s to
    18.2 s and standing before and after, its client copy's posture from the records, drawn as the
    short capsule. The playback draws no sandbag wall: demos record no structures (`DemoRecordKind`
    has no kind for one), which predates T3.
  - **Found by the display check.** `FireBack` asked for fire at any fired-from point, and the
    engine refused one beyond the engage range: a unit answering a shooter at 56 m stood up to fire
    and did not, so it never crouched. The planner now applies the same range, and the T1 tests'
    shooter moved from 50 m to 35 m, inside it.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T3 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 25 of 25 passed, 0 failed, in
    40 min 30 s; `sandbag_cover` among them, unchanged. `tactics_react_to_fire`, whose riflemen now
    crouch in `ReturnFire`, passed with take cover from fire · return fire 3 · 1, 2 · 1, 3 · 1 a
    seed (T1's: 3 · 1, 2 · 1, 2 · 0), hits on them 6, 7, 7 (6, 7, 6), none killed, and node 0
    captured at 1,213 ticks, as before.
  - **Differences from the plan above.** Crouched 1.0 m with the eye at 0.85 m, not 1.1 m and
    0.95 m (§5.8 says why). A gunner's reload is any unit's reload in its spot under
    micro-autonomy; `Duck` waits for T4, which adds it. The display check's player was the host's
    own; a second machine's client was not used, the demo playback being the client path.
  - **Not checked.** A remote client's view of a crouched unit, beyond the demo playback that
    decodes the same records; `unit ms` at 64 units.

### T4 — Sniper (2 days)

- §5.3; `CoverBoard.Concealed`, `TryFindPeek`; `UnitIntent.HoldFire`.
- Tests: `CoverTests` for both peek shapes, concealment against several threats, determinism, 0 B;
  `UnitHtnTests` for every row, the peek clock, displacement and the recent-spot rule.
- Scenario `tactics_sniper_overwatch`: a sniper (catalog id 5) defending near a block and a low
  wall; ground bots walking at it from 90 m (roster, with H6's idle seat in the far corner).
  Claims: `unit_task[goal=FireFromPeek]` ≥ 2; `events.kill.count` ≥ 1 (the sniper is the only
  strategist unit; a unit's kill reports weapon 0, `CombatManager.WeaponOnStream`, so the filter
  cannot name the rifle); the sniper alive at the end in ≥ half the seeds; each against off.
- **Result — built. In the scenario's rounds the tactic, as planned, loses to micro-autonomy off.**
  - `dotnet test`: 1958 passed, 0 failed (1901 before; 57 new: 38 in `MarksmanTests`, 19 in
    `CoverTests`). `UnitHtnTests`' 0 B population has 24 situations and one context in four a
    marksman, the last two a marksman away from its pair and in it; `AgentEventTests` pins goals
    21–25. `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors; the harness builds.
  - **The tests test something.** One piece removed at a time, the count of tests that failed:
    the micro-autonomy condition 2; the doctrine and order condition 5; the operators' executing
    conditions 3; the target's 1; the hide clock 13; shots per peek 6; the peek's time cap 1; the
    burn on a round while out 1; the burn after two peeks 1; a burn held until a pair 8 m on 2;
    the walk give-up 1; holding fire on the way 3; React leaving a marksman with a pair alone 1,
    and its executing condition 1; the hide spot's concealment 1; the standoff 1; relocating away
    from the last fire spot 2; the fewest threats seen 1; the band 2. The fire spot's line to the
    target first failed nothing; `AFireSpotThatCannotSeeTheTarget_IsNoFireSpot` fails without it.
  - **Cost** (a temporary test, not committed; Release, `TieredCompilation` off, Intel Xeon @
    2.80 GHz): `TryFindPeek` 12.9–15.1 µs a call over the map's 26 cover boxes and 76–91 µs over a
    full board of 128; `KeepsPeek` 5.8 and 12.7 µs. A marksman asks on its scan only, every 10
    ticks, with a threat within 90 m; a kept pair costs one `KeepsPeek` for each target tried.
  - **Scenario** `tactics_sniper_overwatch`: a sniper defending at (−43, −60), between Block02
    (−50, −55) and the low wall CoverLow16 (−35, −60), all three nodes 40–55 m off; three roster
    ground bots from the spawns 80 m away, and H6's idle seat in the far corner. Its first runs
    found two defects. (1) The React thrash §5.3 describes: `unit_task` alternated 21 and 19 on
    every scan. (2) The target the rule chose — the slowest, a bot standing on node 1 — sat at
    64–67 m, so the pair against it came and went with the band's edge and the sniper stood at its
    post every other scan; the next target is now tried, then a pair that only hides it. Claims: 0
    pilot fallbacks; `unit_task` 21 (to hide) and 23 (fire from a peek) ≥ 1 every seed — the two
    that held in every one of fifteen seeds run with micro-autonomy on. Seeds 1–3, 3,600 ticks, on
    the T4 commit's build, with the first version of the file, whose two further claims are below:

    | | micro-autonomy on | off (`"unit_autonomy": "off"`, otherwise the same file) |
    |---|---|---|
    | Claims | 5 of 5 held | the three hide and peek claims fail, as they should; the kill claim holds |
    | Same build, in the suite | 3 of 5: peeks 1, 1, 2 and kills 0, 0, 1, so 23 ≥ 2 and a kill in half the seeds failed | — |
    | Peeks (`unit_task` 23) | 3, 2, 6 | none |
    | Sniper's kills · hits | 3 · 7, 1 · 2, 5 · 11 | 12 · 25, 7 · 15, 7 · 15 |
    | Sniper lost, ticks after the round starts | 2,002, 974, 2,540 | alive at the end, 2,105, 2,318 |

    Over six seeds of 5,400 ticks the same: kills 2, 0, 5, 0, 0, 4 on against 18, 4, 7, 11, 7, 4
    off; lost at 649–2,359 ticks on, every seed, against one seed alive and 1,350–3,342 off. Off
    holds its post behind the wall and fires every 2 s, a hit every 2.5 s in its best seed. On, it
    fires two shots a peek and holds its fire while it walks, and the walks are where it is hit:
    of the twelve hits on it in the six seeds, six came while relocating, four while out on a peek
    and two under `ToHide`, one of them on its first walk to a hide spot; seven were launcher
    rounds, whose blast no low wall stops, and five a DMR's. Not the burn rule alone: with a pair never burned by its count (a temporary
    `PeeksPerPair` of 99), on still made 18 kills in six seeds to off's 51 and lost the sniper in
    every one. So the plan's survival claim is not in the file — it fails on and off alike, and off
    does better. Whether a marksman should walk with its fire held, move on after two peeks or when
    hit, or hold a pair it is concealed in and peek on, is for T8 to settle against these numbers;
    the file's claims are the behaviour, not a benefit. The rounds are not reproducible to the
    tick: the same build lost the sniper in seed 3 at 1,894 ticks in one run and 2,359 in another.
    The suite's run of the same file and build lost the sniper at 795, 777 and 1,249 ticks; a run
    after it, at 775, 985 and 765. A kill by the sniper, in at least half the seeds, and two peeks,
    in at least half, were the file's first claims; they failed in the suite, so the file claims
    only what held every time. Kills by the sniper over the fifteen seeds: none in six. The harness
    runs whatever `dotnet build Gdpyr.csproj` last built, and does not build it.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T4 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 25 of 26 passed, in 43 min 24 s.
    The one that failed was `tactics_sniper_overwatch`, on the two claims above; with them taken out
    it passed on the same build (peeks 1, 2, 2; the sniper lost at 775, 985 and 765 ticks).
    `tactics_grenade_behind_wall` and `tactics_react_to_fire` passed, the riflemen in them having no
    marksman's doctrine.
  - **Found in T1, fixed here.** The debug HUD's `unit plan` row counted goals into a span sized
    for the goals before T1, so a unit taking cover from fire, firing back or throwing (18–20)
    made it throw an `IndexOutOfRangeException`; it is sized by the goal enum. Found by reading.
  - **Differences from the plan above.** `Doctrine` is the unit's trait, read by a condition, not a
    fact. `Peek` has five values, the hide clock among them. Concealment is to the crown at the
    posture it waits in. React to fire leaves a marksman with a pair alone. When no pair sees the
    chosen target, the next is tried, then a pair against the nearest threat with nothing to peek
    at. The standoff also keeps both spots 30 m from every threat, so a relocation away from one
    goes somewhere it would not be inside it again. The leash holds under no order as under Defend,
    as `InLeash` does. `Duck` and `Relocate` hold fire too. A walk to a hide spot is bounded (12 s,
    then 10 s without peeking), as P4 asks and the plan gave no numbers for. Hide spots are claimed
    as cover spots are. The tests are in `MarksmanTests`, not `UnitHtnTests`.
  - **Not checked.** A display; `unit ms` at 64 units in the engine; a person, rather than bots,
    against a marksman; overwatch in a drill (T6).

### T5 — Gunner suppression; bots perceive it (1.5 days)

- §5.2 without the drill, over §4.2's list; §5.7.
- Tests: `UnitHtnTests` for `SuppressPoint` (bursts; live, ghost and fired-from entries; one the
  side has forgotten is not fired at; the reserve; reloading in cover; nothing without an entry);
  `GroundHtnTests` for `Suppressed` (crouch, the cap, pre-emption); `BotBrainTests` unchanged.
- **Done when:** in a bot round a gunner firing at a ground bot behind a wall keeps it crouched
  (the AI debugger shows `Suppressed` on the bot), and the bot rises after 3 s of continuous fire.
- **Result — built.**
  - `dotnet test`: 2000 passed, 0 failed (1958 before; 42 new: 29 in `GunnerTests`, 13 in
    `GroundHtnTests`). `UnitHtnTests`' 0 B population has 26 situations and one context in four a
    heavy gunner, the last two a gunner with a place to suppress and one into its reserve;
    `GroundHtnTests`' has an eleventh, a bot pinned down in its spot; `AgentEventTests` pins goals
    26 and 27; `BotBrainTests` is unchanged and passes. `dotnet build Gdpyr.csproj`: 0 warnings,
    0 errors.
  - **The tests test something.** One piece removed at a time, the count of tests that failed —
    the gunner: the micro-autonomy condition 3; the doctrine and order condition 3; the no-target
    condition 1; the falling-back condition 1; the executing conditions 2; the burst's length 2;
    the next burst at the next place 1; a place gone mid-burst 1; the rhythm across a re-begun
    operator 1; the cap 2; the give-up on the scan 1; a new order lifting it 1; the reserve 4; the
    belt only a gunner's 1; the reload's crouch 1; firing from its spot 1; the line over cover 1;
    the range 2; a round from where a contact stands 1; nearest first 1; a forgotten contact 1; a
    dead one 1. The ground bot: the 1.5 s window 2; the 3 s cap 3; a lull resetting it 1; the clock
    from going down, not from the fire 1; ducking at all 4; the pre-emption 2; Attack's select under
    fire 1; holding cover under fire 1; the brain's crouch 2, held fire 1, held throw 1. Two guards
    failed nothing and are gone: `SuppressPoint`'s {¬BeltLow}, which `reload` above it pre-empts on
    the tick anyway, and a check that `HoldCover` ducks only in its spot, which is the only place it
    runs. The falling-back condition and the rhythm first failed nothing too: the executing
    conditions caught the one, and a replan to the same plan does not begin the operator again; the
    tests now ask that no plan names `SuppressPoint`, and interrupt the bursts with a grenade.
  - **Cost** (a temporary test, not committed; Release, `TieredCompilation` off, Intel Xeon @
    2.80 GHz): `GunnerPlan.Entries` over 9 places, 2.65–3.11 µs a call over 26 cover boxes and
    6.14–9.05 µs over 128 — once on each scan of a gunner with micro-autonomy on and no target. The
    bots' near-miss pass, 30 chords a tick against 6 capsules, 2.56–2.66 µs a tick; the 40 B the
    window counted is its own `Stopwatch`.
  - **Scenario** `tactics_gunner_suppression`: a player seat crouched still behind a sandbag wall
    at (−60, 48.6), a dropship 12 m off it so the side sees it (T2's arrangement), and a heavy
    gunner defending 36 m away. Its first run found the roster's computer strategist giving the
    gunner an order, which clears the 4 s reflex; the file has none. Claims: 0 pilot fallbacks;
    `unit_task` 26 (suppress) and 27 (fill its belt) ≥ 1 every seed. Seeds 1–3, on a build with
    this phase's unit code and its ground code before fix (4) below, which the hider, a scripted
    seat, does not run:

    | | micro-autonomy on | off (`"unit_autonomy": "off"`, otherwise the same file) |
    |---|---|---|
    | Claims | 3 of 3 held | 26 and 27 fail on every seed, as they should |
    | `unit_task` | 26, 27, 26 every seed: suppressing 250 ticks after the side spotted the hider, into its reserve 1,103 ticks later, suppressing again after the 6 s reload | none |
    | Hits on the hider (20 damage) | 1, 0, 1; never killed | 0, 0, 0 |

    In the file's first version, the one with a computer strategist, a probe (a temporary print,
    not committed) showed the bursts going to (−60, 2.1, 50) — the hider's recorded origin, 0.8 m,
    plus 1.3 m — nine rounds every two seconds, the belt 146 to 29, and the reload stood, there
    being no wall within 10 m of the gunner. Off, the gunner fires its 4 s reflex after the hider
    goes down, and nothing more.
  - **Done when** (a bot round; a temporary probe, not committed, printed each bot's facts,
    intent, state and hitbox every 15 ticks, and every 2 s the AI debugger's text for a suppressed
    bot — `AiDebugText.Describe` over the publisher's frame, what the console's `ai_plan bot` prints):
    three roster ground seats, two of them bots and H6's idle seat in the far corner, against a heavy
    gunner defending at (5, −38) with micro-autonomy on; 3 seeds × 3,600 ticks. The bots walked out
    of the spawn into the gunner's fire and took cover behind CoverLow01, 31 m from it. In seed 1 a
    bot reached its spot at tick 328, suppressed since tick 152 on the way; crouched (hitbox top
    0.90 m above its feet) and stayed down while rounds kept coming (329, 364, 399, 448, 462); and
    at tick 508, 180 ticks after it went down, stood (top 2.00 m) with `Suppressed` still true. The
    debugger's text at tick 480 read `Suppressed=True`, `Cover=In`, `running HoldCover 2.6s`, and on
    the tree `fight from cover [+ThreatKind=Infantry +Contact=Visible or Suppressed +Cover!=None]`.
    Over the three seeds the two bots went down in a spot under fire 14 times: 9 ended on the cap,
    180 ticks after going down, standing with the fire still coming; 4 when the fire stopped, after
    97–171 ticks; 1 when a reload took over. None lasted longer.
  - **Found by the done-when round, fixed here.** (1) Since M1 a player who let go of crouch while
    standing still stayed crouched: `PlayerCrouchingState` played the crouch backwards and handed
    over to `PlayerIdleState`, whose `Enter` pauses the animation player, and walking's animation
    moves only the camera. A seat crouched 180 ticks and then stood still had a hitbox top of 0.90 m
    and an eye of 0.75 m above its origin for the 300 ticks after, and still 0.90 m once it walked.
    The stand-up now applies the standing pose on its tick (2.00 m and 1.50 m on the tick it let go),
    as the code's own comment said it did. People are affected as much as bots: their hitbox stood
    up with them from this build on. (2) A bot holding its spot with a target in sight counted as
    wanting to move, so the stuck check made it jump every half second, which stands it up: 52 of
    157 sampled `HoldCover` rows were jumps in the first round, 0 of 304 in the last. (3) The pilot
    kept a spot through a remembered fight by the last scan's `Contact`, which is still `Visible`
    on the scan a bot that has just crouched loses sight: it walked out to its node 18 ticks after
    going down; it keeps it by this scan's memory now. (4) Down for 8 s, the team forgot the gunner
    and a bot under its fire walked out to its node (19 sampled rows in one round, 0 after):
    Attack's select and the cover operators hold on `Contact≠none ∨ Suppressed`. (5) The 3 s clock
    ran from the start of the suppression, so a bot that ran to its spot under fire arrived with it
    spent: it now runs from going down. (1)–(3) predate T5; (4) and (5) are T5's own.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T5 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 27 of 27 passed, 0 failed, in
    44 min 43 s. Among them `tactics_gunner_suppression`; the other three `tactics_*`, with
    `tactics_sniper_overwatch`'s hides 2–3 and peeks 1–3 a seed; and the two that crouch players
    behind a sandbag wall, `sandbag_cover` and `sandbag_absorbs`, after the stand-up fix.
  - **Differences from the plan above.** The tests are in `GunnerTests`, and the ground bot's in
    `GroundHtnTests` with the brain's half there too, so `BotBrainTests` stays as it was. "The
    nearest, then the next" is a round over the places, one burst each. A gunner into its reserve
    reloads with nothing to fire at, a goal of its own (`Reload`, `UnitIntent.Reload`), rather
    than only when the belt runs out. The cap and its give-up under an attack are this phase's
    (§5.2 says why). The places are the cover board's to clear, not the world's (rule 6), and a
    fired-from point is the gunner's own for 8 s; squad-mates' wait for T6. The ground bot hears
    every round of the strategist's side, a structure's included, and a blast reaching it; the
    plan said a unit's round. The 3 s are counted from going down. A bot keeps its spot under fire
    after its team forgets the shooter. Three defects outside T5 are fixed, above.
  - **Not checked.** A display of the debugger's panel (its text was read through the same
    `AiDebugText` the console prints); a person, or a networked client, crouching and standing on
    this build — the stand-up fix runs on every client as on the server, as prediction needs, and
    only a server-side seat was measured; `unit ms` at 64 units; the drill's base of fire (T6).

### T6 — Take the control point: the drill, and a Move to a node (3 days)

- §5.0, §5.5, §5.6. The drill in the AI debugger: a domain kind on the spectator channel
  (additive, AI_DEBUG.md §5), and world lines.
- Tests (`SquadDrillTests`): roles for each mix (gunner + 3, gunner + 6, 4 riflemen, 2, a sniper
  among them, a unit with micro-autonomy off among them); every domain row; bound alternation;
  base first; the 6 s, 8 s and 60 s give-ups; holding the point; reset on a new order;
  determinism; 0 B over 8 squads × 7,200 ticks. `UnitHtnTests`: a Move on a node is an objective
  with micro-autonomy on and is not with it off; a Move elsewhere is not; a Move objective never
  runs engage focus, support or advance.
- Scenario `tactics_move_to_node`: a scripted strategist seat moves a gunner and six riflemen to
  the middle node, held by ground bots behind its walls. Claims: the strategist captures the node
  in ≥ half the seeds; `squad_drill[phase=bound]` ≥ 1; units lost below off's over the seeds.
  Thresholds from drafts of more seeds than the file holds, as H6 set its.
- **Result — built.**
  - `dotnet test`: 2115 passed, 0 failed (2000 before; 115 new: 102 in `SquadDrillTests`, 6 in
    `UnitHtnTests`, 5 in `AiDebugTextTests`, 1 each in `AiDebugCodecTests` and `AgentEventTests`;
    `HtnDebugTests`' unit schema names 30 facts). `SquadDrillTests` covers the plan's list: roles
    for a gunner and 3, a gunner and 6, 4 riflemen, 2, a marksman among them and a unit with
    micro-autonomy off among them, and each role's task in each phase; every domain row, each phase
    ending when its premise goes and no lower one replacing it; bound alternation, with and without
    a gunner and with one half; without a gunner, the half not moving as the base, so a bound it
    cannot cover sends it to fire and not the half on its way; base first; the 4 s, 6 s, 8 s, 5 s
    and 60 s give-ups and the 20 s retry; holding the point, and not holding one an enemy is still
    on; a new order; determinism; 0 B over 8 squads × 7,200 ticks, against a `DefaultFactory` run
    that must allocate. Over a cover board: the list, the threat point, the fired-from memory, every
    kind of spot, the claims, the lift and shift, and a squad walked in bound by bound to the
    assault. And the unit's half: each drill task its operator, firing only with a line, holding
    down between the bounds, the rush, micro-autonomy off and falling back ending it, React leaving
    a bound alone, the marksman's overwatch and the gunner's reserve and cap. Every loop in them is
    bounded (720 decisions). `UnitHtnTests`: a Move onto a node is the point to take with
    micro-autonomy on, and obeyed with it off, with no doctrine, or with its squad falling back;
    switching micro-autonomy off turns the take back into a Move on the tick; a Move elsewhere is
    obeyed either way; a Move objective never plans engage focus, support or advance. Its 0 B
    population has 28 situations, the last two a Move onto a point bounding in a drill and an
    attack's half holding. `AgentEventTests` pins `squad_drill` and goals 28–32; `AiDebugCodecTests`
    and `AiDebugTextTests` the drill's reference, inspection, signature and version 2. `dotnet build
    Gdpyr.csproj`: 0 warnings, 0 errors. Domains (`ai_tree`): unit 96 tasks and 212 conditions (71
    and 188 before), drill 25 and 23; the debugger's wire allows 255.
  - **The tests test something.** One piece removed at a time, the count of tests that failed — the
    drill's domain: base first 30; 4 s to ground 1; the base late at 6 s 2; the 8 s bound 1; the 60
    s give-up 1; the 20 s retry 1; contact held 5 s 1; the hold-the-point row 3; set base's
    executing condition 1; the bound's 2; the rush's on range 1; the grenade waited for 1; the
    second half first without a gunner 1; the base's fire counted only after it was sent 1; the
    range's hysteresis 2. The squad drill: the contested point 2; the squad's claims 1; a bound
    gaining ground 1; a bound's spot kept for the bound 2; the base off the axis 1; its open fire
    position 1; the lift 1; the base following the rush 1; fired-from points kept 8 s 1; one beside
    a contact being it 2; the list within 60 m of the squad 1; the threat point by who was fired
    upon 1; two elements 1; the open bound's standoff 1; its spacing 1; without a gunner, the half
    not moving as the base 2, and with one half that half 1. Roles: halves from four with a gunner
    2; unit id order 1; micro-autonomy off no role 1. The unit: drill tasks holding by
    micro-autonomy 1; React's select leaving a bound alone 1, its executing condition 1; overwatch
    timed to the bounds 1; the reserve spent covering a move 1; the gunner's cap off in a drill 1; a
    Move objective needing micro-autonomy 7, a doctrine 1, a squad not falling back 1; holding fire
    only while one moves 1; holding down between 1; down when gone to ground 1; fire only with a
    line 1; the rush onto the post 1; the drill not while falling back 1. Four first failed nothing:
    the bound's executing condition on contact, gone — out of contact the base stands down, so "base
    ready" ends the bound as well; a bound's 5 m of progress, whose test had a wall that passed
    either way (it has one 2.5 m ahead now); the open bound's standoff, which the default numbers
    never reach (a test with a 16 m step now); and its spacing, whose test now asks for 3 m between
    the open points and found defect (4) below. The base-first, standoff, spacing and rifle-base
    rows were run on the final code, the rest on it before the fixes (4) and (6), which touch only
    the open bound and a squad without a gunner.
  - **Cost** (a temporary test, not committed; Release, `TieredCompilation` off, Intel Xeon @ 2.80
    GHz, with scenario servers running beside it): `SquadDrill.Decide` for a gunner and six riflemen
    against a contact on the point, a new order every 40 decisions, over 26 and 96 cover boxes —
    1.71 and 2.50 µs a decision on average; 3.03–3.06 and 5.92–5.95 µs with every rifleman fired
    upon on every decision. The first two decisions of an order, which search every spot again,
    13.4–44.6 µs; the slowest 55–130 µs. The code before (4)'s fix measured within 0.05 µs of these
    on average, but for one run with a 2.28 ms outlier, three servers beside it. Measured before
    (6)'s fix, which adds one comparison a decision. Eight squads make at most one decision a tick.
  - **Scenario** `tactics_move_to_node`: a scripted strategist seat moves a heavy gunner and six
    riflemen onto node 0 at (−30, −15), 62 m away; three roster ground bots (H6's idle seat in the
    far corner the fourth) go to the node; two sandbag walls by the node and three on the way.
    Claims: 0 pilot fallbacks; `squad_drill[phase=5]` (bound) ≥ 1 every seed; the node captured by
    the strategist in ≥ half the seeds; ≥ 5 kills by its units in ≥ half the seeds. Seeds 1–3 in the
    file; six each way on the T6 commit's build:

    | | micro-autonomy on | off (`--unit-autonomy off`, otherwise the same file) |
    |---|---|---|
    | Claims | 4 of 4 held (kills ≥ 5 in 6 of 6 seeds, the node captured in 4 of 6) | the bound and the kills fail (no bound, kills ≥ 5 in 2 of 6 seeds), as they should; the capture holds |
    | `squad_drill` | approach; to ground at 212–242 ticks, the threat point 32–38 m from the node's centre; bound 240 ticks later; holding the point at 1,602–2,132 in four seeds, the other two down to one element first; grenades in seeds 5 and 6, then bounding again; no drill once one element is left | none |
    | `unit_task` 28–32 a seed | ground 5–6; fire position 3–4; bound 20–28; hold 21–26; rush none | none |
    | Captured (ticks from the round's start) | 2,070–2,606, in 4 seeds | 1,206, every seed |
    | Node held, of 5,400 ticks | 0–2,794, mean 1,319; held at the end in 1 seed | 1,308–2,404, mean 1,679; in none |
    | Kills by its units | 6, 10, 6, 7, 10, 13: 52 | 3, 3, 5, 5, 3, 3: 22 |
    | Units lost | 42 of 42; the last at 1,789–5,336 | 42 of 42; the last at 1,504–2,516 |
    | Grenades thrown by its units | 1, 1, 2, 1, 2, 0 | none |

    The rounds are not repeatable. A run of the same six seeds on the build before (6)'s fix, whose
    drill in these rounds is the same decision for decision — (6) changes only who fires while a
    squad without a gunner goes to ground or sets its base, and no round here set its base without
    one — captured the node in all six, held it 2,168 ticks on average and at the end in one, and
    killed 42 (9, 9, 6, 5, 5, 8); off, 25 (4, 3, 5, 5, 4, 4). The build before (4)'s fix: 47 kills
    (12, 6, 9, 5, 7, 8), 41 lost, captured in all six, held at the end in 2, 2,220 held on average.
    Off, whose path none of these fixes touches, gave seeds 1–3 3, 3, 5 kills, 4, 3, 5 on two other
    builds and 4, 3, 4 on a third. So the file's thresholds are what held over all of them: over 18
    seeds on, at least 5 kills in every one, the node captured in 16; over 21 off, 5 kills in 5 and
    never more, while seeds 1 and 2 never reached 5. Seeds 1–3 on gave 6, 10, 6, then 9, 9, 6, then
    12, 6, 9 kills, and captured in seeds 1 and 2 every time. The file's first threshold, 6 kills,
    is 5 now: 3 of the 18 seeds on fell below 6. The drill never reached the rush: the threat point
    stayed 18–55 m from the node's centre — the bots coming in from their side, not sitting on it —
    and the leading element came within 20 m of it with the base ready in 3 of the 18 seeds, each
    time with a grenade: the grenades phase ran, and the squad went back to bounding.

  - **Found by the scenario and the tests, fixed here.** (1) A base with no wall in reach held where
    it stood, 58 m from the threat point, beyond its gun's 45 m: it never fired, and every bound
    waited out the 6 s. With none in reach and the threat beyond 40 m it now closes to an open point
    3 m inside that. (2) A half holding in the open, and a member gone to ground with no spot,
    stood, and the bots shot them at 41–58 m; `DrillHold` and `DrillGround` crouch in the open as
    behind a wall when not firing. Six seeds before the crouch: captured 4, held at the end 1, 49
    kills. (3) The first draft — six bots, the middle node at (0, −35) — was a grinder: on and off,
    all seven units died in every seed; captured 2 of 3 on and 1 of 3 off, 27 kills against 31. With
    six bots respawning the squad lost every unit either way, and the round could not tell the drill
    from walking in; the file has three and node 0. (4) The open bound offset each member by its
    unit id's rank, so two could cross: the spacing test found two spots 1.3 m apart, (−2.78,
    −57.09) and (−3.77, −58.0). The rank is now where each stands across the axis
    (`SquadDrill.AcrossRank`). (5) Four executing conditions a drill step took the unit domain to
    246 of the 255 conditions the debugger's wire allows; one a step, naming the task and the order,
    brought it to 212. (6) The suite's `tactics_react_to_fire` — four riflemen ordered together onto
    node 0, which from T6 is a squad taking the point — found the drill thrashing without a gunner.
    After a hand-over the half now holding had no shot at the shooter, 54 m off, so the bound
    stopped; setting the base again sent half A, the half on its way, to its fire positions; it
    fired, and bounded again the next decision. Set base and bound alternated every 10 ticks, 13
    times in seed 1, until the base was 6 s late. The rifle base is now the half not moving
    (`DrillContext.RiflesBase`), as `TaskFor`'s summary already said; two tests. With a gunner the
    base never changes hands; `tactics_move_to_node`, whose base is a gunner, never set its base
    again after a bound. That file on the fixed build, seeds 1–3: set base 2 times a seed instead of
    9–10, `unit_task` 29 (fire position) 4 times instead of 18–20, the node captured at 1,730–1,770
    ticks instead of 1,793–1,877; 0 riflemen lost either way.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T6 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 28 of 28 passed, 0 failed, in 49
    min 34 s. Among them `tactics_move_to_node` — kills 12, 8, 7, the node captured in all three
    seeds at 2,065–2,097 ticks, every unit lost — and the other four `tactics_*`. The run before
    (6)'s fix and the change to `tactics_react_to_fire` below failed that file alone: no `unit_task`
    18 in any seed, its riflemen drilling onto the node instead.
  - **Differences from the plan above.** The plan's last claim, units lost below off's, is not in
    the file: the bots respawn and the squad does not, so on and off both lose all seven in every
    seed of every run but one (41 of 42 on, on an earlier build). What differs is the bots it kills,
    42–52 against 22–25 over six seeds in each of three runs, and kills are the claim. How long it
    holds the node does not differ reliably: 1,319–2,220 ticks on average on, 1,603–1,679 off. The
    capture claim holds on and off alike: off walks in and takes the node at 1,205–1,206 ticks every
    seed, the drill's bounds take longer — the risk §9 names, "time from an order on a node to its
    capture grows" — and it is a floor, not a difference. The scenario is node 0 with three bots,
    not the middle node with six ((3) above). `tactics_react_to_fire`, T1's, moves its riflemen to
    (−45, −15), 15 m off node 0's centre, where it moved them onto the node: from T6 a Move onto a
    node is the point to take, and no unit on its way to one reacts — a squad drills, and React
    leaves a unit on its way in the drill alone (§5.1), while a unit alone must stand on a point
    nobody holds (`ControlPoint.Holds`), which T1 already kept from reacting under an attack on a
    point. A Move anywhere else reacts as T1 built it (§5.6). "And still get there" is each rifleman
    alive and within 4 m of its target at the end, from the strategist seat's observation (`units`:
    alive at 0, distance to its order's target at 13, of each 14), in place of the capture. Seeds
    1–3 on the final build: on, `unit_task` 18 four times and 19 twice a seed, 4 hits, nobody lost,
    all four within 2.4 m; off, no reaction — the claim fails, as it should — 2 hits, nobody lost,
    all within 1.5 m. A unit encodes its drill task (`DrillTask`), its phase and its spot's band,
    not its role; React's ¬Bounding is `DrillTask∉{ground, bound, rush}`. On the point excludes a
    contested one (§5.0). A Move is an objective only for a unit with a doctrine whose squad is not
    falling back (§5.6). Each drill step holds by one executing condition ((5) above). The 60 s
    clock counts contact with any threat point, so a squad cannot keep its drill by its threat point
    changing. Grenade claims stay side-wide (§5.4). The base closes to an open fire position, and
    the half holding crouches in the open ((1), (2)). The marksman's overwatch is its engage timed
    to the bounds; the base gunner's own 8 s cap gives way to the drill's 60 s, and it spends its
    reserve while an element moves (§5.2). The debugger's frame header carries the drill's
    signature, so its codec is version 2 — not additive as the plan said: a version-1 peer and a
    version-2 one refuse each other's messages (AI_DEBUG.md §5.3).
  - **Not checked.** In a round: the rush, the lift and the shift (the grenades phase ran in 3 of 18
    seeds, the rush in none; each is in `SquadDrillTests`); a squad with a marksman, or under an
    attack rather than a Move; a squad without a gunner but in T1's file as it was, outside the
    suite ((6) above). The debugger's panel and world lines on a display (the text was read through
    `AiDebugText`, the wire by the codec's round trips); a spectating client over the network; `unit
    ms` at 64 units; the commander's squads, which T7 builds round gunners.

### T7 — The commander uses them (1 day)

- Trains gunners at its pillboxes and snipers at its towers (`StrategistBrain`, numbers on
  `StrategistTraits`); at most one gunner per assault squad, attached as "escort armour" attaches
  tanks (HTN_BOTS.md §5.3); snipers join the garrison or a reinforcing squad, never the scout.
  The drill is the units', so this is composition only.
- Tests in `CommanderHtnTests` and `StrategistBrainTests`.
- **Result — built.**
  - `dotnet test`: 2134 passed, 0 failed (2115 before; 19 new: 12 in `CommanderHtnTests`, 7 in
    `StrategistBrainTests`). The commander's churned round — what its determinism, 0 B and
    goal-coverage tests walk — has gunners and snipers in it, about one in nine of its new riflemen
    each, and a new test walks it for 2,000 decisions checking after every one that no squad has two
    gunners, the garrison none, and neither the scout nor the trucks a gunner or a sniper. `dotnet
    build Gdpyr.csproj`: 0 warnings, 0 errors.
  - **The tests test something.** One piece removed at a time, the count of tests that failed — the
    garrison: no gunner 3; no sniper by its fill 2; its snipers on top of its riflemen 1. A sniper:
    only to a squad holding ground 4; only a squad under Defend 4; the fewest snipers first 1. The
    scout: never a gunner 2, never a sniper 2. A gunner: a refilling squad without one 1; attached
    at all (`Spearhead`) 1; never to a squad with one 4; to a squad with riflemen 1; the most
    riflemen first 1; a short squad without one 1; the squad forming without one 2; the smallest
    squad without one 1; never the garrison as the last resort 1. The counts: gunners and snipers on
    joining 1 and 1, each decision 4 and 1; `AssaultSlots`' free slots 1, and assault squads only 1.
    Training: riflemen past the garrison 1; no more gunners than slots 1; zero riflemen a gunner
    training none 1; snipers once the garrison's riflemen are out 1; counting the ones queued 1; the
    barracks' rules 1. One first failed nothing: a gunner skipping a squad with no riflemen, which
    mattered only when every squad without a gunner was tanks alone;
    `AGunner_IsNotASquadOfTanks_Base_ButStartsOneForTheRiflemen` fails without it. Two guards were
    taken out before the runs, as saying nothing "under Defend" does not: a sniper's squad not
    falling back, and being the garrison or an assault — only those two are given Defend, and a
    squad that starts falling back gives its task up. The routing rows were run on the code before
    `AssaultSlots`, which only counts at the end of a decision; the rest on the final code.
  - **Cost** (a temporary test, not committed; Release, `TieredCompilation` off, Intel Xeon @ 2.10
    GHz, four cores, with the scenario suite running beside it): `Commander.Decide` over 64 units —
    46 riflemen, 7 gunners, 3 snipers, 4 tanks, 4 technicals — every unit routed again every other
    decision, 4,000 decisions a run: 11.7–14.7 µs a decision over ten runs, against 11.6–13.2 µs for
    the same units with their gunner and sniper flags cleared. One decision every 30 ticks a
    strategist. Without tiering off the first runs of each differed by up to 50 µs, JIT and not the
    routing. `BotStrategist.Train` is two passes over the units and the structure slots a decision,
    in the engine, and allocates nothing (its counts are two arrays of four).
  - **Scenario** `htn_commander_trains`: the HTN computer strategist given a finished pillbox at
    (80, −80) and a sniper tower at (120, −80) beside its barracks and eleven riflemen, H6's idle
    seat in the far corner. Claims: 0 pilot fallbacks; at least two gunners and two snipers trained
    at a structure (`unit_built[tier=6,barracks<0]`, `[tier=5,barracks<0]`) every seed. Seeds 1–2,
    2,400 ticks, on the build before the cap below: 3 gunners and 2 snipers each seed; under
    `--bot-ai legacy`, otherwise the same file, 0 and 0 — both claims fail, as they should (D5). A
    probe (a temporary print, not committed) showed each commander squad's members every 5 s. In
    2,400 ticks the three assault squads had a gunner each by 626, 1,221 and 1,501 ticks, the
    garrison none; both snipers waited in no squad, the garrison being out on a combined assault
    from the first decision and no squad holding a zone. One seed of 9,000 ticks: the garrison was
    home by 3,006 ticks, and both snipers stood with it from then to the end, six with its four
    riflemen; five assault squads of 7–8, one gunner in each.
  - **Found by the round, fixed here.** On the build before the cap the 9,000-tick round trained a
    sixth gunner, which waited in no squad from 8,711 ticks: every slot was taken — the garrison,
    the scout, the trucks and five assault squads, each with a gunner — and one gunner for every
    three riflemen past the garrison was some ten by then. The commander places one a squad, so the
    rule is capped at its slots for assault squads (`Commander.AssaultSlots`). The same round with
    the cap trained five, none waiting.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the T7 commit's build, default
    `htn` and micro-autonomy off except where a scenario sets it: 29 of 29 passed, 0 failed, in 50
    min 42 s. Among them `htn_commander_trains` on the capped build — 2 and 3 gunners, 2 snipers a
    seed — `htn_recon_finds_contact`, `htn_squad_retreats`, `htn_strategist_defends_node` and
    `htn_strategist_digs_in`, and the five `tactics_*`.
  - **Differences from the plan above.** The plan gave no numbers: a gunner for every three riflemen
    past the garrison, so a squad of four forms round one, no more than the commander has slots for;
    two snipers, once the garrison's riflemen are on the field. A gunner is placed by a rule of its
    own beside escort armour's — a squad with riflemen and no gunner, the most riflemen first, where
    a tank takes the fewest tanks, then the most members — and never the garrison, as a tank is not.
    A sniper with no squad holding ground waits in no squad rather than walk out after a garrison on
    an assault, and goes with a squad it joined that is later sent to attack; the garrison's snipers
    are on top of its four riflemen. Training is after the trucks and before the barracks, which
    spend every point left. The plan named only the two test classes; the scenario is added.
  - **Not checked.** A round in which the ground force fights back — whether squads formed round
    gunners take or hold more, or a sniper beside the garrison lives longer — which is T8's measure,
    with micro-autonomy on and off; with the default off, a gunner and a sniper fight as H3–H6's
    units do. A sniper joining a squad reinforcing a zone in a round (the tests only). A person
    sharing the army with the commander. A display: the debug HUD's `commander` row does not show
    gunners or snipers.

### T8 — Measure, switch on, document (1–2 days, then ongoing)

- Bot-only rounds as COVER.md §9 (five bots and the idle seat against one commander, 6 min, nine
  seeds), `--unit-autonomy on` against `off`: units lost by tier; ground players killed; node-time
  held; time from an order on a node to its capture; sniper lifetime; grenades thrown, hidden and
  not.
- The `tactics_*` scenarios pass on and fail off on the claims that separate them; the existing
  suite passes under both.
- `UnitAutonomy` defaults to on. The strategist observation gains the mode (`gdpyr-agent-obs-3`).
  Update HTN_BOTS.md §5.2 (the Move rule), COVER.md §6 and §10 (peeks), NETCODE.md (the requests,
  the state message), AGENT_API.md (the commands, the three events, obs-3), README (the toggle,
  the key, the behaviour).
- **Result — built; micro-autonomy is on by default.**
  - `dotnet test`: 2138 passed, 0 failed (2134 before; 4 new: 3 in `SquadDrillTests`, 1 in
    `AgentObservationTests`; `LaunchOptionsTests`' default test now asks for on). `dotnet build
    Gdpyr.csproj`: 0 warnings, 0 errors; the harness and the probe build.
  - **The tests test something.** One piece changed at a time, each failed exactly one test: the
    default back to off; the observation's `autonomy` float left unwritten; and, in the drill's
    list, the contact behind the squad kept, kept though no round came from it, dropped near the
    point as well, and dropped at once behind the centroid rather than 5 m behind it.
  - **The default.** `MicroAutonomyNames.Default` and `default_gamemode.tres`'s `UnitAutonomy` are
    on; `--unit-autonomy off`, a scenario's `"unit_autonomy": "off"`, the card and `H` still turn
    it off. The harness reports what a server's `welcome` says: every scenario that names no mode
    ran "unit autonomy on" in the suite below.
  - **`gdpyr-agent-obs-3`.** Each unit of the strategist vector has a fifteenth float, `autonomy`,
    1 when its micro-autonomy is on, after `target_distance`: 1,156 floats, every offset after the
    unit block 64 further on (AGENT_API.md §6.2). The server, the .NET client and the Python
    client name the new version; a client built before it refuses the server. The one checked-in
    file that indexes the block, `tactics_react_to_fire`, reads alive at 0, 15, 30, 45 and the
    distance to the target at 13, 28, 43, 58, and passed so against a running server.
  - **Bot-only rounds** (Godot 4.6 .NET, headless, through the harness, as COVER.md §9): five HTN
    ground bots and the idle seat in the far corner against one HTN computer strategist, 6 min,
    seeds 1–9, `--unit-autonomy on` and `off`, otherwise the same file (not committed), read off
    each round's event stream. The rounds are not reproducible seed for seed, so each column is
    nine samples, not nine measurements of a seed; a round ends early when the ground force runs
    out of tickets. "On, before the fix" is the same nine on the build before the drill fix below;
    off does not drill, and the fix does not touch it.

    | Per round, mean (range) | on | off | on, before the fix |
    |---|---|---|---|
    | Strategist wins inside 6 min (ground force out of tickets) | 6 of 9, at 250–300 s | 4 of 9, at 158–348 s | 4 of 9, at 190–343 s |
    | Ground players killed | 44.9 (20–50) | 38.2 (14–50) | 31.9 (13–50) |
    | Strategist units lost | 22.9 (18–32) | 24.7 (9–41) | 14.3 (9–27) |
    | … infantry · builders · technicals · trucks · tanks · gunners | 19.4 · 1.8 · 0.8 · 0.4 · 0.3 · 0.1 | 21.9 · 1.4 · 0.9 · 0.1 · 0.3 · 0 | 11.9 · 1.4 · 0.4 · 0 · 0.6 · 0 |
    | Ground players killed per unit lost | 1.98 | 1.72 | 2.18 |
    | Infantry trained | 28.2 (18–36) | 29.1 (10–51) | 18.7 (9–31) |
    | Share of node-time the strategist held | 37.5 % (12.8–53.7) | 31.2 % (5.2–60.3) | 19.5 % (3.3–39.1) |
    | Nodes it captured | 3.1 (2–6) | 2.8 (2–4) | 1.9 (1–3) |
    | First strike (`squad_task` goal 4) on a node it did not hold, to its capture | median 33 s (19–119); 24 captured, 5 never | median 22 s (19–125); 21 captured, 6 never | median 32 s (26–104); 14 captured, 4 never |
    | Grenades thrown by its units at a hidden · a seen enemy, all rounds | 23 · 9 | 15 · 20 | 19 · 15 |
    | Heavy gunners · snipers trained, all rounds | 5 · 0 | 1 · 0 | 0 · 0 |

    Over the nine rounds on, `unit_task`: take cover from fire 140, return fire 80, a grenade at a
    hidden enemy 6, suppress 9; in a drill, to ground 49, to a fire position 84, bound 345, hold
    384, rush 7. `squad_drill`: to ground 28, set the base 33, bound 42, grenades 3, the rush 2,
    holding the point 15. 0 pilot fallbacks in all 27 rounds.

    **What that says.** Against off, a permutation test over the nine rounds a side finds no
    difference in any per-round count above the rounds' own spread — units lost p = 0.69, ground
    players killed 0.29, node-time 0.40, captures 0.70. What does differ is time: from the first
    strike on a node to its capture the median is 33 s on against 22 s off (p ≈ 0.04 for the
    medians, strikes pooled across rounds) — the drill's bounds take longer than walking in, the
    risk §9 names. That is the trade the default takes: a squad that drills onto a node arrives
    later and, in these rounds, kills as much, loses as much and holds as much as one that walks.
    Grenades shift from enemies the units can see to ones they cannot (15 → 23 hidden, 20 → 9
    seen; at most 6 of the hidden ones are §5.4's — `unit_task` 20 is the attempt — and the rest
    `ServerThrow`'s, which reports a head over a wall as hidden under either mode). The commander
    trained five gunners in nine rounds on and one off; a gunner needs a finished pillbox, the
    first structure `Fortify` builds at a node the commander holds, and six gunners are too few to
    say why. **No sniper was trained in any of the 27 rounds**: a tower is the third structure
    `Fortify` builds at a held node, after a pillbox and a wall, and no round got that far. Sniper
    lifetime is the scenario's instead (below).

    **On before the fix lost fewer units for the wrong reason.** Against itself after the fix it
    captured fewer nodes (1.9 against 3.1, p ≈ 0.02), held less node-time (19.5 % against 37.5 %,
    p ≈ 0.02), so earned and trained less (18.7 infantry against 28.2) and had less to lose
    (14.3 against 22.9, p ≈ 0.006): squads stalled on their way, as below, and fought less.
  - **Found by the suite, fixed here.** `htn_strategist_defends_node` failed under the new default
    (seed 2: two nodes taken in the minute, not three). The four riflemen the commander sends on
    from the middle node to the far one (−25, −100) had the raider 45–60 m behind them — within
    60 m of the squad's centroid, so on its list (§4.2) — and the drill set a rifle base facing
    back towards it and bounded the other half on in 5–12 m steps; the far node was not reached
    in the minute (seed 1 took it at 45.8 s, after its drill went back to approaching at 43 s).
    Off, the same squad walks there. A contact more than 5 m behind the squad, measured along the line to
    where its order goes while that is more than 20 m off, is no longer on the squad's list unless
    a member was fired upon from within 5 m of it (`SquadDrill.BehindMeters`, `BehindFromMeters`,
    `Behind`; §4.2, §5.5). Three tests: a contact behind, off the list until it fires; one abreast,
    on it; one behind within 20 m of the point, on it. After it the scenario took the far node at
    2,418–2,438 ticks in all three seeds, approaching without a drill.
  - **Cost** (a temporary print, not committed, of `UnitMilliseconds` every second; the build
    before the drill fix, which adds one dot product per contact per drill decision): 56 units
    placed — 46 riflemen, 6 heavy gunners, 4 snipers — and the commander's own, against five HTN
    ground bots, 2 × 90 s each way. The unit pass at 50–57 live units averaged 2.09 ms a tick on
    (1.02–3.35 over 67 one-second windows) and 2.65 ms off (0.82–3.88 over 55): on is not the dearer,
    within a spread that two other servers on the same four cores widen. `unit ms` on a display
    stays unread.
  - **Suites**: `./scripts/playtest.sh Tests/Scenarios/*.json` on the final build, headless, the two
    runs side by side from two copies of the tree, beside the bot-only rounds' server for most of
    their length. The default, now on: **29 of 29 passed**, in
    49 min 48 s. `--unit-autonomy off`: **24 of 29** — every scenario but the five `tactics_*`,
    which fail on the claims that separate on from off and on no other: the hidden grenade and the
    kill (`tactics_grenade_behind_wall`), suppressing and filling the belt
    (`tactics_gunner_suppression`), the bound and the kills (`tactics_move_to_node`, whose capture
    holds off, as in T6), taking cover from fire (`tactics_react_to_fire`, whose riflemen all
    arrive off too), hiding and peeking (`tactics_sniper_overwatch`). 0 pilot fallbacks in both.
    The build before the drill fix, under the default, passed 28 of 29: `htn_strategist_defends_node`
    was the one (above). The `tactics_*` files on against off, seeds 1–3, from the same runs:

    | | on | off |
    |---|---|---|
    | `tactics_move_to_node`: node 0 captured, ticks from the round's start | 2,201–2,637 | 1,205 every seed |
    | … kills by its units · its units lost | 12, 6, 7 · 7 of 7 each seed | 4, 3, 4 · 7 of 7 each seed |
    | `tactics_sniper_overwatch`: the sniper lost at, of 3,600 ticks | 795, 991, 2,564 | alive at the end, 2,118, 1,469 |
    | … its kills | 0, 0, 4 | 12, 6, 4 |
    | `tactics_react_to_fire`: hits on the riflemen · lost | 4 a seed · none | 2 a seed · none |
    | `tactics_grenade_behind_wall`: hidden throws · the hider killed | 1 a seed · every seed | none · never |
    | `tactics_gunner_suppression`: `unit_task` 26 · 27 | 2 · 1 a seed | none |

  - **The marksman question T4 left for T8 is still open.** T4 found its sniper killing less and
    dying sooner with micro-autonomy on than off, and left whether it should walk with its fire
    held, move on after two peeks or when hit, or hold a concealed pair and peek on "for T8 to
    settle against these numbers". The scenario says the same again (lost at a median of 991
    ticks on against 2,118 off, 4 kills in three seeds against 22), and the bot-only rounds cannot
    settle it: they trained no sniper. The default is one per side (F4), so a sniper starts on
    with the rest; a strategist who wants it to hold its post and fire sets it to Direct.
  - **Differences from the plan above.** The drill's list leaves out an unfired contact behind the
    squad (above). Sniper lifetime is the scenario's: the rounds trained no sniper. "Time from an
    order on a node to its capture" is measured from the commander's first strike on a node it
    does not hold, as the commander's orders are what bot-only rounds have. The plan put the
    observation's mode in with the flip and so it is; the vehicles' "trailing transport block"
    that AGENT_API.md called `obs-3` is a version of its own now.
  - **Not checked.** A round with people, on either side, against units with micro-autonomy on —
    whether a person reads the drill as their order carried out (§9, "orders feel ignored"); a
    strategist client's card and HUD showing the new default over the network (T1's display check
    showed the default's button, set by hand); `unit ms` on the final build; a sniper in a
    bot-only round; a commander's assault squad drilling round its gunner in a round — five
    gunners were trained in the nine rounds on, and the event stream does not say which squads
    they drilled with.

### T9 — Escorting an exposed builder (1 day)

- §5.10: the escort pass, the spot and the screen, the unit domain's "guard a builder", the
  builder's shooter in target acquisition; a `construct` command for scenario scripts, so a file
  can put a builder to work (AGENT_API.md §9.1).
- **Result — built.**
  - `dotnet test`: 2175 passed, 0 failed (2138 before; 37 new: 33 in `EscortTests`, 4 in
    `ScenarioTests`). `UnitHtnTests`' 0 B population and its determinism trace have 30 situations,
    the last two a defender escorting a builder, on its way to its spot and in it covering it;
    `AgentEventTests` pins goal 33. `dotnet build Gdpyr.csproj`: 0 warnings, 0 errors. Domains:
    unit 99 tasks and 217 conditions (96 and 212 before), of the debugger's 255; unit facts 31, of
    the trace's 32 (`HtnTrace.MaxFacts`) — the next unit fact needs that limit raised.
  - **The tests test something.** One piece removed at a time, the count of tests that failed:
    the select's micro-autonomy condition 1; its doctrine and order condition 4; its falling-back
    condition 1; the executing condition 5; covering fire's two seconds 1; covering fire only with
    a line 1; the walk give-up 1; crouching to reload behind a box 1, and only behind one 1; the
    branch below React to fire (moved above it) 1; builders fired upon first 1; keeping the duty
    against a unit less than 3 m nearer 1; ties to the lower id 1; the builder inside the leash 1;
    one builder an escort 3; two escorts a builder (three) 4; the screen's standoff 1; its spacing
    2; brought inside the leash 1; the threat within 30 m 1; no dead threat 1, no forgotten one 1;
    the fired-from point before a contact 1; the goal a tactic on the stream 2. The falling-back
    condition first failed nothing: the executing condition ended the plan on its first tick, and
    the test asked only that the unit was not escorting; it now asks that no plan names
    `GuardBuilder`.
  - **Scenario** `tactics_escort_builder`: a scripted ground seat at (−10, 50) firing down x = −10
    (`hold_and_fire`); a builder sent by a scripted strategist seat's `construct` to put a sandbag
    wall up at (−11.2, 13), standing 1.2 m beside that line on the wall's far side, so the rounds
    reach it as near misses and the site takes the rest; two riflemen defending at (−14, −3) and
    (−16, −3), 18 m from the builder and 53 m from the shooter — beyond their 45 m sensor. Claims: 0
    pilot fallbacks; `unit_task` 33 ≥ 1 and the shooter's health below full, every seed. Seeds
    1–3, 1,200 ticks, on this phase's build, ticks counted from the spawns:

    | | micro-autonomy on | off (`--unit-autonomy off`, otherwise the same file) |
    |---|---|---|
    | Claims | 3 of 3 held | goal 33 and the shooter hit fail on every seed, as they should; the fallbacks hold |
    | Escorts (`unit_task` 33) | both riflemen every seed, at 67–76 ticks — 7–16 after the first round at 60 | none |
    | The shooter first hit · killed | 253–262 · 297–325 | never · never |
    | The wall built | 342 every seed | 342 every seed |
    | Hits on the builder · on its escorts | 0 · 0 | 0 · — |

    Off, the riflemen hold their anchors and never see the shooter; the builder, whose 20 m engage
    range does not reach it, works on. The first draft stood one rifleman at (−10, −3), on the line
    of fire: off, the shooter killed it at 53 m, five hits in 24 ticks. The wall goes up at the same tick either
    way: the site stops what the near misses do not, and a near miss does not stop a builder, which
    hides only when hit (§5.1). So the file claims the behaviour — the escort, and the shooter
    answered — not a builder saved; a round in which the builder is hit is not in it.
  - **Suite**: `./scripts/playtest.sh Tests/Scenarios/*.json` on this phase's build, headless, the
    default (micro-autonomy on) except where a scenario sets it: **30 of 30 passed**, 0 failed, in
    50 min 59 s of rounds; 0 pilot fallbacks. Among them `tactics_escort_builder` (goal 33 in 3 of
    3 seeds, the shooter hit in 3 of 3), the five other `tactics_*`, `builder_fortifies` and
    `htn_strategist_digs_in`. The suite with `--unit-autonomy off` was not run for this phase.
  - **Differences from the first idea.** Escorts are riflemen and heavy gunners only, under a
    defend order or none; a marksman keeps its overwatch, and a move is not second-guessed. Two a
    builder, not every unit in reach, so a garrison keeps its ring. Covering fire answers rounds at
    the builder, as `ReturnFire` answers rounds at the unit, rather than firing at a contact that
    has not fired. In a spot it stands watch rather than crouching between rounds — it is there to
    see — and crouches only to reload behind a box.
  - **Not checked.** A round with the commander's builder digging in for a garrison under fire;
    bot-only rounds on and off; a builder actually hit, and whether escorts save it; a gunner as an
    escort in a round; the debug HUD's `fire` row and the debugger's panel on a display; `unit ms`.

Total: about 14–15 days.

---

## 7. Verification

| Claim | Proof |
|---|---|
| A situation produces a given plan | Fact-vector → task-chain tests for every new row (`UnitHtnTests`, `SquadDrillTests`, `GroundHtnTests`) |
| Every new long-running operator ends when its premise does, and when micro-autonomy goes off | The operator/premise theories, extended with the switch; the P3 case on the new branches |
| Off is today | With micro-autonomy off on every unit, the H3–H6 and cover tests and the existing scenario suite pass unchanged |
| Nothing allocates on the tick | Zero-byte runs over the unit domain, the drill, `NearMiss`, `FireMemory`, the peek and arc searches, each with a `DefaultFactory` run that must allocate |
| Deterministic | Two-run trace equality with micro-autonomy on, near-miss pass and perception error included |
| Legacy is intact | `UnitBrainTests`, `BotBrainTests`, `StrategistBrainTests` unchanged |
| The tactics are what helps | Each `tactics_*` scenario passes on and fails off; T8's rounds |
| It costs nothing noticeable | `unit ms` at 64 units, on against off; a scratch-program figure per phase; the v2 record's bytes in the debug HUD's `out` row |
| The guards can fail | Per phase, as H2–H6 did: remove an executing condition, a cap, a claim, the base-first rule, the switch's executing condition; each fails a named test, then is restored |

---

## 8. Decisions

| # | Question | Decided |
|---|---|---|
| T-D1 | Does a Move to a control point become a goal the units pursue tactically? | Yes: taking the point is the goal; moving into cover, suppressing fire, grenades and team movements are its subgoals (§5.0). |
| T-D2 | Do near misses count, or only hits? | Near misses count (§4.1). |
| T-D3 | How well does a unit know where a shot came from? | Direction exactly, range to 10 %, for now (`FiredFromErrorFraction`, §4.1). |
| T-D4 | How does posture get onto the wire? | A clean, versioned schema rather than a spare bit: unit snapshot v2 and demo format 3; old demos are not supported (§5.8). |
| T-D5 | Where may a gunner suppress? | Anywhere an enemy is seen now or was last seen, and anywhere fire came from, for as long as the side remembers it (§4.2, §5.2). |
| T-D6 | Ground bots perceive fire; people get nothing. | Yes (§5.7). |
| T-D7 | How are the tactics switched off? | Per unit, by the strategist in game, as a fact the unit's HTN observes (§5.9). It is also the A/B switch, replacing the first cut's `--unit-tactics`. |

Choices this revision makes to carry those out, open to objection:

| # | Choice | Why |
|---|---|---|
| F1 | No `Rush` order. | Micro-autonomy off is "just go" for a person; the commander's retreats and refills are marked falling back, and units falling back do not react (§5.6). One mechanism instead of two. |
| F2 | Off means today's `htn` unit behaviour, not legacy's FSM. | It is what units do now, so off is a baseline that has been measured (H6, COVER.md §9), and switching does not change how cover and focus fire work under every other order. A stricter third mode is a value of the same enum if it is wanted. |
| F3 | The setting goes to strategists only, not into the unit snapshot. | The unit snapshot reaches every ground client unfogged; a setting is an order, and orders are not on the wire (NETCODE.md §6.3). |
| F4 | One default for new units per team; the last strategist to set it wins. | Two strategists share one army (HTN_BOTS.md §1); a per-strategist default would make a unit's mode depend on which barracks queue a strategist clicked. |
| F5 | The observation gains the mode only in T8, with `gdpyr-agent-obs-3`. | A layout change makes clients refuse obs-2 policies (AGENT_API.md §4); one bump, when the default flips, rather than one per phase. |

---

## 9. Risks

| Risk | Signal | Mitigation |
|---|---|---|
| Pinned for ever: react, suppression and drills keep a squad in cover | Time from an order on a node to its capture grows; `squad_drill` phases repeat | Caps on every phase and on a Move's react (§5.1, §5.5); give-ups with a retry delay (P4) |
| Orders feel ignored | Strategists report units "stopping" on a move | The toggle (§5.9); React's cap on a plain Move; the drill visible in the AI debugger |
| Plan thrash at band edges | The debugger's history alternates goals each scan | Hysteresis on `FiredUpon` (its window), `Range` (2 m) and `Peek`; the drill on a 10-tick cadence |
| Too strong | The ground force loses bot-only rounds it used to win | Every number on `UnitPlanTraits` / `DrillTraits`; the team default |
| Privilege creep | Units act on what a person in their place would not know | Fired-from points with error, the unit's and squad's only; nothing into `ContactMemory`; no new rays; suppression bounded by the side's memory |
| Cost | `unit ms` grows | A broad phase on the near-miss pass; box arithmetic only; one drill decision a tick, two since the board's 16 slots ([`SQUADS.md`](SQUADS.md) SQ0): 0.042 ms a tick with all 16 drilling (SQUADS.md SQ9), so the stagger stays at 10 ticks; it widens to 16 if the board and the squad executor cost more than 0.5 ms a tick (SQUADS.md SQ-D19) |
| Wire | The v2 record and the new messages | One byte a unit; codec tests; demo format 3 refuses older demos by its header check |
| Map dependence | `Test.tscn`'s 18 low walls and 8 blocks; peeks and bounds find little elsewhere | Every new branch falls through to today's behaviour when it finds no spot; the dig-in (COVER.md §7) adds walls |
