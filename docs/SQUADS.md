# Standing production, squads and squad orders — implementation plan

Status: **built: SQ0 to SQ7 and SQ9. SQ8, the optional fire teams for a person's assault, is not
built (SQ-D18).** Each phase's result in §11 names the commit it ran on and what it ran:
`dotnet test`, 5,126 tests at SQ7; each guard of §12 failing a named test when removed; `--listen`
rounds with a second client and the keys sent as input events (SQ2, SQ4, SQ5);
`scripts/squad-take-checks.sh`, 31 of 31 facts (SQ6); the five `squads_*` scenarios on seeds 1–5,
headless, and the whole suite (SQ7); the twelve `htn_*` scenarios beside the build before SQ0 (SQ0);
and the cost, about 0.1 ms a tick and 36 B/s to a strategist peer for eight squads of eight in a
fight (SQ9). Decisions SQ-D1 to SQ-D19 are in §13, built as written and open to objection. Planned
from the code at `59ca303`; built and run headless with Godot 4.6 .NET and the .NET 8 SDK on four
cores of a cloud VM. Nothing has been looked at by a person at a display. It builds on the
strategist's requests in [`NETCODE.md`](NETCODE.md) §6.3 and §10.8, the squad board of
[`HTN_BOTS.md`](HTN_BOTS.md) §4.3, the commander's squad domain of HTN_BOTS.md §5.3 and the
take-the-point drill of [`TACTICS.md`](TACTICS.md) §5.5–§5.6.

Scope: three controls for a strategist, whether a person in the chair or a policy on an agent seat:

1. **Standing production.** A barracks or a training structure queues a given unit every N seconds
   while the points last, without a click per unit. A rule may send the units it makes to a squad.
2. **Squads.** Units are put in squad 1–8. A squad outlives the order it was given, like a control
   group, and is selected, ordered and reinforced by its number.
3. **Squad commands.** A squad, or several together, can be given one of the five plain orders,
   which it keeps as its standing command. It can also be given one of two commands that carry a
   plan: **Take** a control point, or **Assault** a point or a contact. Both gather at a staging
   point before going in, as the computer strategist's attacks do (HTN_BOTS.md §5.3).

What does not change:

- The order kinds (`OrderKind`, `Scripts/Sim/UnitOrder.cs`) and the unit snapshot.
- The computer strategist's behaviour. SQ0 proves it unchanged (§11).
- The unit domain. No unit fact or condition is added; it is at 102 tasks and 223 conditions of the
  wire's 255 ([`AI_DEBUG.md`](AI_DEBUG.md)).
- The agent observation (`gdpyr-agent-obs-5`) and the reference action space.
- Demos. They record the unit snapshot and do not journal the strategist's requests
  ([`DEMOS.md`](DEMOS.md) §6).

Planning stays engine-free, allocation-free on the tick and deterministic (HTN_BOTS.md §4.2).

---

## 1. What the code does today

| Need | Today | Gap |
|---|---|---|
| Standing production | One queue entry per click or command. `ApplyBuild` (`Scripts/Rts/UnitManager.cs:2416`) and `ApplyTrain` (`Scripts/Rts/UnitManager.Training.cs:173`) charge when they queue (`BuildQueue.TryEnqueue`, `Scripts/Sim/BuildQueue.cs:49`). A queue holds 24 entries (`SimConfig.MaxBuildQueue`). A finished unit gets a Move to the rally point (`ServerBuild`, `UnitManager.cs:424–462`; `ServerTraining`, `UnitManager.Training.cs:229`). The computer strategist re-queues on every decision, every 30 ticks (`BotStrategist.Build`, `Scripts/Bots/BotStrategist.cs:636`). | Nothing repeats. A person who wants a steady stream clicks once per unit, or queues up to 24 and pays for all of them at once. |
| Squads | `SquadBoard` (`Scripts/Sim/Htn/SquadBoard.cs`): "the units of one order are one squad, whoever gave it" (`UnitManager.cs:2328`). A stop takes units out (`:2330–2336`). There are 8 slots; when full, the least recently ordered squad is recycled and counted in `Evictions` (`SquadBoard.cs:111`, `:139`). The board is server-only. | A squad lasts only as long as its order. There are no numbers and no control groups, so a squad cannot be selected again or reinforced. |
| Gathering before an attack | Only the commander gathers: stage, `PausePlan`, strike (`Scripts/Sim/Htn/CommanderDomain.cs:580–588`). It stages 60 m short of the target (`Commander.Staging`, `Scripts/Sim/Htn/Commander.cs:1781`). A squad is assembled when 80 % of it is within 12 m (`Commander.Assembled`, `:2649`), or after 30 s (`CommanderDomain.cs:431`). Units hold at the staging point while their board squad is `Gathering` (the unit domain's "wait for squad", `Scripts/Sim/Htn/UnitDomain.cs:2824–2825`). | No person's order sets `Gathering`. A person's attack goes in unit by unit, as each one arrives. |
| Taking a node | An Attack naming no contact on a node is "take the point" (`TakesPointUnder`, `UnitDomain.cs:1173–1177`). So is a Move onto one under micro-autonomy. The board squad drills it (TACTICS.md §5.5–§5.6). | Each unit starts from wherever it stands. Gathering the units first is done by hand. |
| Who commands a unit | `BotStrategist.IsClaimed` (`BotStrategist.cs:391–402`) leaves a unit a person or policy ordered alone for 30 s (`CommanderTraits.ClaimTicks`). A unit from production has issuer 0 and belongs to the computer strategist at once (HTN_BOTS.md §8, D1). | With a person and a computer strategist on one side, the bot takes a person's units 30 s after their last order, and takes every unit a rule makes. |
| Keys | Digits 1–8 queue units or place structures (`project.godot`; `Scripts/Ui/StrategistCards.cs:56`, `Scripts/Ui/StrategistHud.cs:107`). Godot matches an action while any other modifier is also held, unless the action is tested with `exactMatch` (`Scripts/Ui/Debug.cs:58–61`, `Scripts/Ui/GameConsole.cs:160`). Ctrl is `crouch`, which lowers the strategist camera (`Scripts/Rts/StrategistController.cs:535`). | No key row is free for squad numbers. Today Ctrl+1 queues a rifleman and lowers the camera. |

---

## 2. Rules

HTN_BOTS.md §4.2 and TACTICS.md §2 hold. Added:

1. **One path for every request.** What a rule or a squad command does goes through the same
   `Apply*` a click does (`ApplyBuild`, `ApplyTrain`, `ApplyOrder`), under the peer id of a
   strategist on the side. Ownership, cost and refusal are those of a click, and `RejectedOrders`
   stays 0 with honest clients (NETCODE.md §6.3).
2. **No new order kind.** Take and Assault are today's orders and board phases in sequence.
   `OrderKind`, `UnitOrder.IsIssuable` and the unit snapshot do not change.
3. **Rules and squads go to strategists only.** They are sent to strategist peers only, like
   `ServerAutonomyState` (NETCODE.md §6.3; TACTICS.md F3). They are orders, and orders are not on
   the wire to the other side.
4. **The rules live in engine-free halves.** `ProductionRules` and `SquadRoster` are in
   `Scripts/Sim`, on fixed arrays, and are tested without Godot. The engine halves only read the
   scene and call `Apply*`.
5. **Every wait is bounded or shown.** A gathering ends after 30 s, whatever has arrived
   (`StageMaxTicks`). A rule that is short of points waits until the points come or the rule is
   switched off. The card says what it is waiting for.
6. **A person's direct order wins.** An order given by selection to a squad member detaches it from
   the squad's command until the next squad command (SQ-D5).
7. **Legacy degrades.** Under `--bot-ai legacy`, which plans nothing, rules and squads still work.
   Take and Assault give the strike's order at once, without the gathering (§6.7).

---

## 3. Architecture

| Piece | Where | Does |
|---|---|---|
| `ProductionRules` | `Scripts/Sim/ProductionRules.cs` | The side's rule table: which rule is due, in what order, and what each one waits for (§4). No engine types. |
| The queue's tag | `Scripts/Sim/BuildQueue.cs` | A byte per entry naming the rule that queued it, 0 for an entry queued by hand. `Tick` returns it (§4.2). |
| `UnitManager.Production.cs` | `Scripts/Rts/` | `ServerProduction`, the requests and their checks, and `ServerProductionState`. |
| `SquadRoster` | `Scripts/Sim/SquadRoster.cs` | The side's eight squads: members, the standing command, which members are detached and which joined after the command (§5). A squad here is a `RosterSquad`, distinct from the board's `Squad` and the commander's `CommandSquad`. |
| `SquadIntents` | `Scripts/Sim/Htn/SquadIntents.cs` | `BotStrategist.ApplyIntents` and `WriteBoard` (`BotStrategist.cs:532–622`), moved out with the issuer as a parameter. It puts a `CommandIntent` onto units and the board (SQ0). |
| `StagingRules` | `Scripts/Sim/Htn/StagingRules.cs` | `Commander.Staging` (`Commander.cs:1781–1794`) as a static function of the traits. Both the commander and the roster call it (SQ0). |
| `UnitManager.Roster.cs` | `Scripts/Rts/` | The squad requests, the executor's tick, routing the units a rule makes, and `ServerSquadState`. |
| Codecs | `Scripts/Sim/` | `ProductionStateCodec` and `SquadStateCodec`. Both are engine-free and total on read, as `AutonomyStateCodec` is. |
| HUD | `StrategistHud`, `StrategistCards`, `Scripts/Ui/Minimap.cs`, `StrategistController` | The rule controls on the card, the squad bar, the keys and the markers (§7). |

Where each piece runs in `UnitManager.ServerTick` (`UnitManager.cs:295`):

- `ServerProduction` runs first, before `ServerBuild`.
- A rule's unit is routed where it spawns, in `ServerBuild` and `ServerTraining`, by its entry's
  tag.
- The roster's executor runs after `ServerBuild` and before `ResolveAi`, so the units read the
  board phase it writes on the same tick.
- The two state messages go out on `BarracksReportIntervalTicks` (5 Hz, `:60`, `:355`), beside
  `SendAutonomyState`.

---

## 4. Standing production

### 4.1 A rule

There is one rule per site and unit kind. A site is a barracks, named by its index as in
`ClientQueueUnit`, or a training structure, named by its slot as in `ClientTrain`.

| Field | Meaning |
|---|---|
| `Site`, `Kind` | Where, and what. The kind must be one the site makes: `TrainedInBarracks` at a barracks (`UnitManager.cs:2429`), `StructureTraining.TryChoose` at a structure (`UnitManager.Training.cs:178`). |
| `IntervalTicks` | Whole seconds, from the unit's build time rounded up, to 600 s. The default is 20 s, or the build time when that is longer (tank: 22 s). |
| `Squad` | 0, or the squad 1–8 its units join (§5.3). |
| `NextTick` | When the rule is next due. |
| `Setter` | The peer that last set the rule. The rule acts as this peer (§4.3). |
| `Status` | What the rule did last: queued; waiting for points, for room in the queue or for room on the field; or paused. |

A side has a table of 32 rules. That is more than every barracks kind at every barracks
(`SimConfig.MaxBarracks` 4 × 6 kinds = 24), with 8 left for structures. The card refuses a 33rd. A
request for a 33rd that comes from a lagging card is skipped without counting, as a race. All rules
draw on the side's one ledger (`Match.Strategist`).

### 4.2 When a rule queues (SQ-D1, SQ-D2, SQ-D3)

Every tick, `ServerProduction` takes each rule that is on, not paused and due (`tick ≥ NextTick`).
It takes them in order of `NextTick`, then index. For each rule:

1. **One entry at a time.** While the site's queue holds an entry with this rule's tag
   (`BuildQueue.CountOfTag`), the rule waits. A rule never stacks entries behind a busy queue.
2. **Room.** While the queue is full (24) or the field is full (`SimConfig.MaxUnits`, 64), the rule
   waits. The field check stops a charge that `ServerBuild` would refund on the tick the unit is
   done (`UnitManager.cs:436–443`).
3. **Points.** If the cost would take the balance below the reserve (SQ-D2, default 0), the rule
   waits. So does every rule due after it on this tick (SQ-D3).
4. Otherwise the rule queues through `ApplyBuild` or `ApplyTrain` with its tag, and
   `NextTick = tick + IntervalTicks`.

The interval counts from when the unit is queued, not from when it leaves the door. A wait for
points delays a unit; it never skips one. The next interval counts from when the delayed unit was
queued (SQ-D1).

Example: a rifleman (50 points, 4 s) every 10 s costs 300 points a minute. That is one default
node's income (`ResourceNode.IncomePoints` 25 every 5 s, `Scripts/Rts/ResourceNode.cs:36–40`), on
top of the baseline's 120 (10 every 5 s, `Match/default_gamemode.tres`).

Cancelling a rule's entry (Backspace, `CancelLast`) refunds it as it does today, and the rule queues
again when it is next due. A rule switched off or removed retags its pending entry 0, so that entry
finishes as a unit queued by hand. A destroyed site's rules are removed with it. Its queue's refund
is the existing one (`RefundTraining`, `UnitManager.Training.cs:304`).

Two controls apply to the whole side:

- **Pause** stops every rule and keeps their settings.
- **Reserve** is the balance below which rules may not spend.

### 4.3 Whose rules (SQ-D4)

Rules belong to the side. Either strategist can set, change or remove any of them, and the card shows
who last set each one. A rule acts as its `Setter`. That peer must be a strategist to pass
`ApplyBuild`'s check (`ValidateBarracks`, `UnitManager.cs:2453`).

When the setter leaves the strategist side, its rules pass to the other person or policy in a
strategist seat. If neither seat has one, every rule is removed, and the computer strategist's own
production (`BotStrategist.Build`) is all that is left, as today.

A new round clears the table, as the computer strategist clears its commander when
`MatchState.StartTick` changes (`BotStrategist.cs:183–185`).

### 4.4 On the card

The barracks card (`StrategistHud.BuildCard`, `StrategistHud.cs:653`) and a training structure's card
(`RefreshTraining`, `:463`) each gain a rule row under every unit's button. The row has:

- an **auto** toggle;
- the interval, with −/+ in 5 s steps, or 1 s steps with Shift;
- the squad: none, or 1–8.

A left click on the unit's button still queues one unit. The row's text is the rule's status:

- `auto every 20 s → squad 2 · next 0:07`
- `auto every 20 s · waiting: points (400, have 230)`
- `auto every 20 s · waiting: queue full`
- `auto paused`

The production line (`_production`, `StrategistHud.cs:121`) gains the side's rule count, the pause
toggle and the reserve.

---

## 5. Squads

### 5.1 Membership (SQ-D5, SQ-D6)

A side has eight squads, numbered 1–8 on screen and 0–7 on the wire. Its two strategists share them
(SQ-D6): either can set, select or command any squad. A squad records its owner, the peer that gave
its standing command. Its orders are given as that peer.

- A unit is in at most one squad. Setting or adding it to another squad takes it out of its old one.
- Set, add, remove and disband are requests (§8). Disbanding leaves the members' orders as they are.
- A unit that dies or is freed leaves its squad where it leaves the board: `Squads.Leave` on death
  (`UnitManager.cs:2053`) and on despawn (`:2858`).
- An aircraft (the dropship) is never in a squad, as it is never in a board squad
  (`UnitManager.cs:2307–2313`). It is skipped without counting.
- A member riding in a vehicle stays a member. Squad orders skip it, as `ApplyOrder` skips riders.
- **Detached** (SQ-D5). A member can be given an order that is not its squad's: a person's
  right-click on a selection that is not whole squads, or an agent's `order`. It stays a member and
  is still selected with the squad. The squad's executor does not order it until the squad's next
  command, which re-attaches every member.

### 5.2 Who commands a squad member

`IsClaimed` gains one case. A unit in a squad whose owner is a person or a policy is claimed for as
long as it is in that squad, not only for 30 s after its last order. So a unit that a rule makes
and sends to a squad is never the computer strategist's. Without this case, a bot sharing the side
re-orders a person's gathering squad within 30 s (HTN_BOTS.md §8, D1).

The rule moves into an engine-free function,
`StrategistClaims.IsClaimed(issuer, orderTick, tick, claimTicks, isBot, inSquad)`, so it can be
tested without Godot.

Squad orders are given as the owner, who is a person or a policy. The units therefore keep
`UnitStance.Obey` (`UnitDomain.cs:237–244`), and a person's squad never retreats or refills on its
own (SQ-D10).

### 5.3 Reinforcement

A rule's units join its squad as they leave the door, before their first tick. Instead of the Move
to the rally point, each gets the squad's standing command:

| Standing command | The new unit gets |
|---|---|
| None (never commanded, or stopped) | The Move to the rally point, as today. |
| Move, Attack, Patrol or Defend | The same order, given as the owner. Through `ApplyOrder` it merges into the squad's board squad, because issuer, kind, focus and target are the same (`SquadBoard.Form`, `SquadBoard.cs:185`). |
| Take or Assault, gathering | The command's order. The unit walks to the staging point. It is not counted in the gathering, because it joined after the command. This stops a squad waiting 30 s for a unit leaving a door 300 m away. |
| Take or Assault, striking | The command's order. The unit goes in behind the squad. |
| Assault, done | The Defend the assault ended with (§6.3). |

Built in SQ5 (`SquadRoster.TryReinforcement`, `UnitManager.JoinRuleSquad`). The unit joins as the
rule's setter, who becomes the squad's owner if it has none; an aircraft joins no squad and keeps
the Move. A Patrol reinforcement patrols between where it was ordered, the door, and the squad's
point, because `ApplyOrder` anchors a patrol where the unit stands.

**A rule that names no squad** (settled in SQ5, #166) keeps today's Move to the rally point with
issuer 0. Its units are the side's pool: a computer strategist sharing the side orders them at once
(HTN_BOTS.md §8, D1), as it orders a unit queued by hand. The card's rule row says so: `auto every
20 s → pool · next 0:07`, and the squad button's tooltip names the pool. The alternative, the setter
as issuer, would claim the unit for only 30 s.

---

## 6. Squad commands

A command names one or more squads, a kind, a target and, optionally, a staging point (§8). The
kinds are `Move`, `Attack`, `Patrol`, `Defend` and `Stop`, numbered 1–5 as in `OrderKind`, then
`Take` (6) and `Assault` (7). This is an enum of its own; `OrderKind` 6 and 7 stay Build and Embark.
Strike is not a squad command: it belongs to the drone, and a selection gets it as today.

### 6.1 Plain orders

The order goes, as the owner, to every attached member that is not riding. It goes through one
`ApplyOrder` call for all the squads the command names, so they form one board squad, as one order
does today. The order becomes the squad's standing command and is given to reinforcements (§5.3). A
Stop gives a stop and clears the standing command.

Built in SQ5 (`ClientSquadCommand`, `UnitManager.ApplySquadCommand`, `SquadRoster.Command` over a
mask). The command makes the sender the owner of every squad it names and re-attaches every member
before the order is given, so it is never counted as foreign. A squad with no member on the field
takes the command and keeps it for its reinforcements. Every other order that reaches a member,
through `ApplyOrder`, boarding, an unload or a builder's assignment, is direct and detaches it.
Take and Assault are built in SQ6 (§6.2–§6.7): `UnitManager.ApplyPlannedSquadCommand` checks and
places them, and `SquadCommands` (`Scripts/Sim/Htn/SquadCommands.cs`) runs them.

### 6.2 Take a control point (SQ-D11)

The target is a resource node. The server takes the node whose capture pad covers the point (10 m,
`ResourceNode.CaptureRadiusMeters`, `ResourceNode.cs:28`). A point on no node is refused and
counted (`SquadCommandVerdict.NoNode`). An honest client never sends one: its click snaps to a
node, or the HUD says "not a control point" and Take stays armed. The target is the node's middle,
moved as §6.5 says when another of the owner's commands runs there.

1. **Gather.** Every attached member that is not riding gets an Attack on the node that names no
   contact (`TargetOwnerId` 0), given as the owner. Its board squad is set to `Gathering` at the
   staging point (§6.4). Builders and supply trucks get a Move to the staging point and stay
   there. The drill does not run while a board squad gathers (`UnitManager.Drill.cs:84`).
2. **Strike.** The board squad goes to `Moving` when 80 % of the counted members are within 12 m of
   the staging point, or 30 s after the gathering began. The order does not change.
3. **Hold.** An Attack that names no contact on a node is the objective "take the point", whatever
   the micro-autonomy setting (`TakesPointUnder`, `UnitDomain.cs:1175`). With micro-autonomy on,
   the board squad's drill takes and holds the node: approach, ground, base of fire, bound,
   grenades, rush (TACTICS.md §5.5–§5.6). With it off, the units walk on and fight on the way. Once
   the node is the side's, the same order holds it. There is no next step.

A Move would not do. A Move onto a node is the objective only with micro-autonomy on
(`UnitDomain.cs:1176`), and a Take must mean the same whatever the members' setting.

### 6.3 Assault

The target is a point, or a contact named by its owner id: a player or a vehicle the side remembers
(`targetOwnerId`, NETCODE.md §6.3).

1. **Gather**, as in §6.2, except that the order is an Attack on the point, or one naming the
   contact.
2. **Strike**, as in §6.2.
3. **Done.** For a contact, the assault is done when the contact is dead or is no longer in the
   side's `ContactMemory` (`Scripts/Sim/Htn/ContactMemory.cs:66`). For a point, it is done when two
   conditions hold. First, 80 % of the striking members have been within 25 m of the point. Second,
   since then, the side has remembered no contact within 25 m of it for 10 s. The squad then gets a
   Defend at the point, or, for a contact, where the contact was last remembered. It keeps that
   Defend as its standing command.

The 25 m and 10 s are `RosterTraits`. The gathering's numbers are `CommanderTraits.Default`'s:
staging 60 m, assembled 80 % within 12 m, give-up 30 s (`CommanderDomain.cs:137–146`).

### 6.4 The staging point (SQ-D7)

**Computed** by default with `StagingRules.Point(target, centroid)`. The point is 60 m short of the
target, on the side the squad comes from. If the squad is already within 72 m of the target, the
point is where the squad stands (`Commander.Staging`, `Commander.cs:1781–1794`). The point is then
snapped to the navigation mesh, as the computer strategist snaps its points
(`BotStrategist.Reachable`, `BotStrategist.cs:349`). The centroid is taken over the attached members
that are on the field and not riding.

**Chosen** by the person: with Take or Assault armed, Shift+right-click places the staging point,
and the next right-click places the target. The server snaps the chosen point as it snaps a
computed one.

### 6.5 Several squads at once, and one place twice

Squads commanded together share one staging point, taken from their joint centroid. They are
counted together and strike together, through one `ApplyOrder` and one board squad. This is how the
commander's combined assault works: `Commander.Assembled` (`Commander.cs:2649`) counts every squad
`Together`.

Two squads that one person commands apart, to the same place, would merge into one board squad
(`SquadBoard.MergeRadiusMeters`, 2 m, `SquadBoard.cs:114`). The second squad's gathering would then
pull the first back from its strike. To prevent this, the second command's attack point is offset
from every running one by 2.5 m (`MergeRadiusMeters` + `Commander.AttackPointMarginMeters`,
`Commander.cs:1802`). On a node, the point is also kept at least 1 m inside the radius
(`AttackPointInsideMeters`, `:1805`), as the commander spaces its fire teams. A 10 m node has room
for more than 20 such points on one ring.

### 6.6 The executor (SQ-D9, SQ-D10)

Take and Assault run on the commander's squad domain (`CommanderDomain`,
`CommanderDomain.cs:564–613`), with one `CommandContext` per roster squad. Each context is built
once with `CommanderPlanning.CreateContext` (`Commander.cs:242`), so planning allocates nothing.
Each tick, the roster writes the context's facts and points, the domain plans, and `SquadIntents`
applies the intent as the owner.

| Roster state | Context | Branch | Intent |
|---|---|---|---|
| Take or Assault, gathering or striking | `Task` Attack; `TaskPoint` the target; `TaskOwnerId` the contact or 0; `StagingPoint`; `Assembled` from the roster's count (§6.2) | attack: Stage, `PausePlan`, Strike | Attack, phase `Gathering`, then `Moving` |
| Assault, done | `Task` Defend; `TaskPoint` the point | defend zone: Reinforce | Defend at the point |
| A plain order | Not planned | — | The order itself (§6.1) |

The roster never sets `FallingBack` or `Depleted`, so the retreat and refill branches never run for
a person's squad (SQ-D10). It never sets the `Recon` or `Supply` task either. The bottom branch,
Hold, would give a squad with no task a Defend at the reserve point, so the roster does not tick the
planner of a squad unless a Take or an Assault is running.

Each squad's planner ticks every 10 ticks, on its own tick (`tick mod 10 = squad`), as the drill
staggers its squads (TACTICS.md §5.5).

The AI debugger lists a running squad as an `AiEntityKind.Squad`
(`Scripts/Sim/AiDebug/AiDebugFrame.cs:19`), under its owner's peer id and its number. For a person's
peer, `AiDebugPublisher.InspectSquad` (`Scripts/Bots/AiDebugPublisher.cs:79`) answers from the
roster's contexts (SQ-D14).

As built in SQ6:

- Squads commanded together carry the command's mask (`RosterCommand.Group`). The lowest of them
  that still runs it decides for all, and each keeps its own context with the same facts. A squad
  given another command leaves the group; the rest go on, and do not gather again.
- Once the squad strikes, `Assembled` stays true, so a later decision does not send it back to the
  staging point.
- The first decision is on the tick of the command; after it, every 10 ticks on the lead's own
  tick (`tick mod 10 = lead mod 10`).
- An assault on a contact ends whenever the contact is dead or forgotten, also while it gathers
  (SQ-D15). An assault on a point is checked only while it strikes. A Take never ends.
- The striking members' intent goes through `SquadIntents.Select` and `ApplyOrder` as the owner,
  and their board squad through `SquadIntents.WriteBoard`. Builders and supply trucks get the Move
  to the staging point until the assault is done, then the Defend.
- A squad whose Take or Assault no longer runs has its context cleared (`SquadCommands.Release`).

### 6.7 Under legacy

The gathering is held by the unit domain's "wait for squad" (`UnitDomain.cs:2824–2825`).
`--bot-ai legacy` does not plan with the unit domain. Under legacy, a Take is the Attack on the node
at once, and an Assault is the Attack and then, when done, the Defend. The card says "no gathering
under legacy". A client learns this from bit 7 of the squad state's first byte (§8), which is set
when the commands do not gather; the format is otherwise unchanged.

---

## 7. Keys and the HUD (SQ-D8)

| Key | Does |
|---|---|
| Ctrl+1…8 | Sets squad n to the selection: its members become those selected units that can be in a squad. |
| Ctrl+Shift+1…8 | Adds the selection to squad n. |
| Shift+1…8 | Selects squad n. Pressed again within 0.4 s, it centres the camera on the squad. |
| Y | Arms **Take** for the next right-click, which must be on a node. |
| N | Arms **Assault** for the next right-click, on a point or a contact. |
| Shift+right-click, with Take or Assault armed | Places the staging point. The next right-click places the target. |

The plain orders keep their keys: X, C, B, Z and right-click. A selection that is exactly whole
squads is one made with Shift+n or from the squad bar, and not changed since. An order to such a
selection is a squad command (§6.1). An order to any other selection is a direct order, and it
detaches the squad members in it (SQ-D5).

As built in SQ5: Ctrl+n also leaves the selection as squad n whole, since it is exactly that squad,
unless an aircraft in it stays out; otherwise the first right-click after forming a squad would
detach every member. Ctrl+Shift+n leaves it not whole. Dead units and riders dropping out of the
selection do not change it. An empty selection is never whole squads: a right-click with nothing
selected still moves the rally point. A strike, boarding, a builder's assignment and a placement
are direct orders whatever the selection.

Take and Assault given to a selection that is not whole squads first put its units in the lowest
free squad, taking them out of the squads they were in. If no squad is free, the HUD says so and
nothing is sent.

Y and N are bound to nothing in `project.godot`, ground actions included. G and V are nearer the
left hand, but they are the ground force's `throw_grenade` and `melee`, and `LocalInputSampler`
reads those whatever the seat (`Scripts/Fps/LocalInputSampler.cs:137–142`).

Changes the keys need:

- The eight actions on 1–8 are tested with `exactMatch: true`, as `debug` and `console` are, so a
  chord no longer fires them. They are `rts_build_infantry`, `rts_build_technical`,
  `rts_build_tank`, `rts_build_builder`, `rts_build_supply`, `rts_place_pillbox`,
  `rts_place_sandbags` and `rts_place_tower`.
- 26 new actions, all exact: `rts_squad_set_1`…`8`, `rts_squad_add_1`…`8`,
  `rts_squad_select_1`…`8`, `rts_squad_take` and `rts_squad_assault`. The controller names each one
  as a literal, because `EveryStrategistKey_IsWhereItWas` (`Tests/StrategistCardTests.cs:180–183`)
  looks for every `rts_*` action's name in its source.
- The camera's lift (`StrategistController.cs:535`) ignores `crouch` from a Ctrl+digit chord until
  Ctrl is released, so setting a squad does not lower the camera.
- `StrategistCards.KeyList` and the card tests gain the new keys. `EveryStrategistKey_IsWhereItWas`
  keeps every existing key where it is.

The HUD:

- **Squad bar**, above the card. It has eight buttons. Each shows the squad's number, its members
  on the field, its standing command and that command's phase: gathering, striking, holding or done.
  A click selects the squad, Shift+click adds it to the selection, and a double click centres the
  camera on it.
- **Card.** A selection of whole squads is titled with them, for example "Squads 2 + 3 · 11". The
  order row gains Take (Y) and Assault (N).
- **Minimap** (`Scripts/Ui/Minimap.cs`). Each squad's number is drawn at its centroid. A running
  Take or Assault's staging point and target are drawn, joined by a line.
- **World.** The staging point and the target are drawn as `FlashOrder` draws an order
  (`StrategistController.cs:895`).

As built in SQ6: Y and N arm the command, and pressed again (or their buttons) put it away; an
order key, a structure or the right-click that sends it disarms it. Shift+right-click places the
staging point and leaves the command armed. The card's footer says what the next right-click does
and whether the staging point is placed. The world marks the staging point with a ring 12 m across
(the gathering's count) while the squad gathers, and the target with a ring, a cross and the
squad's number until an Assault is done; a dashed line joins them. The minimap draws a circle, a
cross and a dashed line. Both read the squad state (`StrategistCards.ShowsStaging`,
`ShowsTarget`), so a second strategist sees the same marks. The state carries points on the ground
plane, so the world marks find the ground with one ray each, and again only when a point moves.
- **Debug HUD.** A `production` row: rules on, rules waiting, and units queued by rules this round.
  A `squads` row: squads, members, running commands, foreign orders to commanded members, and board
  evictions.

---

## 8. Wire

Every request is checked as `ClientIssueOrder` is. These count in `RejectedOrders`:

- a sender who is not a strategist;
- a malformed id;
- a site, squad or kind that does not exist;
- a unit or site of the other side.

A dead, riding or freed unit is skipped without counting.

| Message | Direction | Transfer | Rate | ~Size |
|---|---|---|---|---|
| `ClientSetProduction(byte site, byte index, byte kind, int seconds, byte squad)`; seconds 0 removes the rule | C→S | Reliable | per click | ~8 B |
| `ClientProductionPaused(bool)` / `ClientProductionReserve(int)` | C→S | Reliable | per click | ~3 B / ~6 B |
| `ClientSquadMembers(byte squad, byte mode, int[] unitIds)`; mode is set, add or remove | C→S | Reliable | per key | ~5 B + 4 B/unit |
| `ClientDisbandSquad(byte squad)` | C→S | Reliable | per click | ~3 B |
| `ClientSquadCommand(byte squads, byte kind, Vector3 target, int targetOwnerId, bool staged, Vector3 staging)`; squads is a bit mask | C→S | Reliable | per click | ~36 B |
| `ServerProductionState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 4 B + 10 B/rule, and 1 B + 4 B per distinct setter |
| `ServerSquadState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 1 B + 18 B/squad (26 B with a staging point) + 2 B/member |

Both state messages go whole to a peer that has just taken the chair, as `ServerAutonomyState` does
(NETCODE.md §6.3). A rule's next tick is sent as a tick, so its countdown costs nothing on the wire.
Eight squads holding all 64 units are 273 B, and 337 B with a staging point each. Neither message is
in the unit snapshot or in a demo.

---

## 9. Agent API

The commands are additive (AGENT_API.md §7.4). An older server skips a `cmd` it does not know:

```json
{"cmd":"production","barracks":0,"tier":0,"every":10,"squad":2}
{"cmd":"production","slot":3,"tier":5,"every":0}
{"cmd":"production_paused","paused":true}
{"cmd":"production_reserve","points":400}
{"cmd":"squad","squad":2,"mode":"set","units":[12,13,14,15]}
{"cmd":"disband","squad":2}
{"cmd":"squad_order","squads":[2,3],"kind":"take","target":[42.0,-8.5]}
{"cmd":"squad_order","squads":[4],"kind":"assault","target":[10.0,30.0],"target_owner":3,"staging":[0.0,-20.0]}
```

- `tier` names the unit kind, as it does for `build`. `every` is in seconds; 0 removes the rule.
- `mode` is `set`, `add` or `remove`.
- `kind` is `move`, `attack`, `patrol`, `defend`, `stop`, `take` or `assault`.
- An unknown `mode` or `kind` skips the command, as an unknown `cmd` does.
- Squads are numbered 1–8 here, as on screen.
- Each command lands in the `Server*` wrapper of the matching client request, with its checks, and
  counts against the APM cap of 8 commands a second (AGENT_API.md §7.3).

New ops:

- `list_squads`: for each squad, its number, owner, members and which of them are detached, the
  standing command and its phase, the staging point and the target.
- `list_production`: the pause, the reserve, and the rules with their status and next tick.

`list_units` records gain `squad` (0 for none). `welcome`'s `strategist_action` names the squad
command kinds (`squad_orders`), the modes (`squad_modes`) and the phases (`squad_phases`).

`reset` takes `strategist_points`, the balance the next round starts with, and a scenario sets it
with a root field of the same name (SQ7's decision: a scenario field, not a script that spends the
balance down).

New events, appended after `GroundSuppressed` (44):

| # | Name | When | Fields |
|---|---|---|---|
| 45 | `squad_command` | A squad command is given, each time its phase changes, and each time an order from anyone else reaches an attached member | peer, squad, command, x, z, seconds, phase, members, foreign (orders from anyone else to its attached members since the command) |
| 46 | `production_rule` | A rule is set, changed or removed, and each time it queues | peer, site, tier, interval, squad, act (0 set, 1 changed, 2 removed, 3 queued) |

As built (SQ7), two fields have other names than this table first gave them, and one was added. A
record's own `kind` is every record's event name, so no field may be called that: the squad
command's kind is `command` and the rule's unit is `tier`, as `unit_built` names it. `seconds`, the
time since the command was given, was added so that "the striking record no more than 30 s after the
gathering's" is a claim on one record. `squad_command` needs nine slots, one more than `damage`'s
eight, so `AgentEvent` gained a ninth, `E`, written only for a kind whose schema names it
(AGENT_API.md §8).

The observation and the reference action space do not change. Rules and squads are control-plane
state, which an agent reads with the two ops, as it reads `list_units`.

The scenario harness gains the script commands `production`, `squad` and `squad_order` beside
`ScriptCommand.Names` (`tools/Gdpyr.Playtest/Scenario.cs:76`), and a spawn field, `"squad"`, which
joins a strategist unit to a squad as a strategist seat the session holds, through the `spawn` op's
`squad` and `seat`.

---

## 10. The board's capacity

A person's squads form board squads beside the commander's. With eight slots, a full board recycles
the least recently ordered squad (`Evictions`). That drops a gathering squad's phase and sends it in
early.

The fix: `SquadBoard.DefaultSquads` goes to 16, and the commander gets its own constant at 8
(`Commander.DefaultSquads`), so the commander's behaviour does not change. Every array sized by the
board takes the board's constant:

| Array | Where |
|---|---|
| `_boardSquads` | `Scripts/Bots/BotStrategist.cs:96` |
| `_squadContacts` | `Scripts/Rts/UnitManager.Pacing.cs:33` |
| The cover arrays, `_coverOpen` to `_coverCount` | `Scripts/Rts/UnitManager.Formation.cs:160–182` |
| `_census` | `Scripts/Rts/UnitManager.cs:129` |
| `_drillPhases` | `Scripts/Rts/UnitManager.Drill.cs:26` |
| The `DrillBoard`, `SquadDrill` and `SquadCensus` defaults | `Scripts/Sim/Htn/SquadDrill.cs:268`, `:497`; `Scripts/Sim/Htn/SquadCensus.cs:49` |
| `Commander`'s default, which becomes `Commander.DefaultSquads` | `Scripts/Sim/Htn/Commander.cs:374` |
| Tests | `Tests/CommanderHtnTests.cs:60`, `Tests/AiDebugCodecTests.cs:232`, `Tests/SquadDrillTests.cs:1417`, `:1430` |

The drill decides squad `s` on ticks where `tick mod 10 = s mod 10`. With 16 slots, two squads can
share a tick. `SquadsDecideOnTheirOwnTicks_AtMostOneATick` (`SquadDrillTests.cs:1412`) changes to
at most two. TACTICS.md §9's "one drill decision a tick" is updated with the cost measured in SQ9.

The cover arrays grow from about 4 KB to about 8 KB.

---

## 11. Phases

Estimates are in solo-dev days, as in HTN_BOTS.md §6.

### SQ0 — Prerequisites, with no change in behaviour (1 day)

- `exactMatch: true` on the eight actions on 1–8.
- Extract `StagingRules` from `Commander.Staging`.
- Extract `SquadIntents` from `ApplyIntents` and `WriteBoard`, with the issuer as a parameter.
- `Commander.DefaultSquads`, and the board at 16 (§10).
- Tests:
  - `CommanderHtnTests` (98 methods) pass unchanged.
  - `SquadIntents` tests for what `WriteBoard` did:
    - writes the mission;
    - calls `Stage` only when the staging point moved more than 2 m;
    - sets `Moving` from `Gathering` or `FallingBack`;
    - touches only the board squads the issuer formed.
  - The drill's stagger test, changed to at most two.
  - A source test that every `rts_build_*` and `rts_place_*` test in `StrategistController.cs`
    passes `exactMatch: true`.
- **Done when:**
  - `dotnet test` passes, with only the changes named here;
  - the `htn_*` scenarios pass as before on this build;
  - Ctrl+1 in a `--listen` round queues nothing.
- **Result** (`c24d1bc`). `dotnet test` 4828 pass: `SquadIntentsTests`, `StagingRulesTests`, the
  source test that the eight digit actions match exactly, and a board-capacity test; each new guard
  fails a named test when removed. No eight-wide bit mask, byte field or codec width was found
  beyond the arrays listed: a board slot is a byte in `SquadBoard` and an int in agent events and
  the AI debugger's drill reference, and `AiDebugCodec.MaxSquads` (32) bounds the commander's
  squads, which stay at 8. Ctrl+1 queued nothing in SQ4's `--listen` round. The twelve `htn_*`
  scenarios, headless on the SQ7 build's code (`ade15db`): 9 pass. The other three fail the same way
  on the build before SQ0 (`86c8a24`): `htn_commander_trains` stops at a spawn (`structure_refused`:
  no sniper tower at (120, −80), the ground too steep); `htn_strategist_digs_in` lays no sandbags at
  home on seed 2 (failing at tick 28,922 there and 28,923 here); and in `htn_squad_retreats` an
  assault squad falls back on 1 of 4 seeds there and on 0 and then 1 of 4 in two runs here, against
  the 2 its claim needs. So they pass and fail as before.

### SQ1 — Production rules, engine-free (1 day)

- `ProductionRules`.
- The queue's tag: `TryEnqueue(…, tag)`, `Tick(…, out tag)`, `CountOfTag` and `Retag`.
- Tests (`ProductionRulesTests`, `BuildQueueTests`):
  - a rule is due at its interval and not before;
  - one entry per rule;
  - waiting for points delays and does not skip, and the next interval counts from the queueing;
  - the reserve;
  - the oldest due rule goes first, and one short of points holds back those due after it;
  - pause;
  - the interval's clamps;
  - a removed site's rules go;
  - a removed rule's entry is retagged 0;
  - a new round clears the table;
  - the tag survives `Tick` and `CancelLast`;
  - 0 B over 32 rules × 36,000 ticks;
  - two runs are equal.
- **Done when:** the tests pass, and a named test fails when each of the one-entry cap, the
  hold-back and the reserve is removed in turn.
- **Result** (`ffa8196`). `ProductionRulesTests` (37) over real queues and a real ledger: 12
  riflemen in 120 s at 10 s; 4 in 120 s from 0 points on the baseline income; 0 B over 32 rules ×
  36,000 ticks beside a run that allocates; two runs equal. `BuildQueueTests` for the tag. Removing
  the one-entry cap, the hold-back or the reserve fails
  `OneEntryPerRule_ARuleNeverStacksBehindABusyQueue`,
  `ARuleShortOfPoints_HoldsBackTheRulesDueAfterIt` and `TheReserve_IsLeftOnTheLedger` in turn. As
  built: a new rule is due at once, a changed one an interval after it last queued, and a request
  the server refuses is counted (`Refusals`) and asked again an interval later.

### SQ2 — Production on the server, the wire and the card (1.5 days)

- `UnitManager.Production.cs`: `ServerProduction`; the four requests and their checks;
  `ServerProductionState` and its codec; the hand-over when a setter leaves (§4.3).
- The card's rule row and the `production` debug row.
- Tests: the codec (round trip, and total on bad bytes); the request checks that are engine-free.
- **Done when**, in a `--listen` round with one node held:
  - a rule for a rifleman every 10 s makes 12 ± 1 riflemen in two minutes, with `RejectedOrders`
    at 0;
  - with the balance under 50, the card shows "waiting: points", and the rule resumes when income
    arrives;
  - a second strategist client sees the rule and its countdown;
  - a rule at a destroyed structure is gone from both cards.
- **Result** (`29cd548`). In a `--listen` round with a second strategist client: a rifleman rule
  every 10 s made 12 in 120 s with `RejectedOrders` at 0, waited on points and resumed, and a
  destroyed pillbox's rule left both peers' tables. The requests are 8 B, 3 B and 6 B.

### SQ3 — The roster, engine-free (1 day)

- `SquadRoster`: set, add, remove and disband; one squad per unit; leaving on death; aircraft
  refused; detached on a foreign order and re-attached on a command; the standing command;
  `JoinedTick`; the owner's hand-over.
- Tests (`SquadRosterTests`): each rule above; 0 B over 64 units × 36,000 ticks of joins and
  leaves; two runs are equal.
- **Done when:** the tests pass, and a named test fails when each of the one-squad rule, the detach
  and the joined-after exclusion is removed.
- **Result** (`a8e0575`). `SquadRosterTests` (32). Removing the one-squad rule, the detach or the
  joined-after exclusion fails `AUnitIsInOneSquadAtMost_SettingOrAddingItElsewhereMovesIt`,
  `ADirectOrder_DetachesTheMember_UntilTheSquadsNextCommand` and
  `AMemberThatJoinsAfterTheCommand_IsNotCountedInItsGathering` in turn. 0 B over 64 units × 36,000
  ticks beside a run that allocates; two runs equal.

### SQ4 — Squads on the server, the keys and the HUD (2 days)

- `UnitManager.Roster.cs`: the member and disband requests, `ServerSquadState` and the hand-over.
- `IsClaimed`'s squad case, through `StrategistClaims`.
- The keys of §7, the camera fix, the squad bar, the minimap's numbers and the `squads` debug row.
- Tests: `StrategistClaimsTests` (each case of D1, and the squad case); the codec;
  `StrategistCardTests` for the new keys and the key list.
- **Done when**, in a `--listen` round:
  - Ctrl+1 makes squad 1 without queueing a unit or lowering the camera;
  - Shift+1 selects it, and a second Shift+1 centres on it;
  - a second client in the other chair sees the bar change;
  - with a computer strategist in the other chair for two minutes, the bot gives no order to any
    member of a person's squad: the `squads` row's foreign count stays 0.
- **Result** (`1db2282`). In `--listen` rounds with the keys sent as input events: Ctrl+1 made
  squad 1 (6 units) with nothing queued and the camera back at 45.55 m; Shift+1 selected 6 of 6,
  and a second Shift+1 put the squad's centroid 0.0 m from the screen's middle; a second strategist
  client's bar went to "1 · 4" and "2 · 2" after the host's Ctrl+2; with a computer strategist in
  the other chair for 125 s, the foreign count stayed 0. That last round ran on the build before
  the bot stopped taking an idle builder from a person's squad for construction. Removing the squad
  claim (`inSquad` in `StrategistClaims.IsClaimed`) fails
  `AUnitInAPersonsSquad_IsClaimedForAsLongAsItIsInIt_WhoeverOrderedIt`, checked on `ade15db`.

### SQ5 — Plain squad orders and reinforcement (1 day)

- `ClientSquadCommand` for the five plain kinds; the standing command; the detach rule in
  `ApplyOrder`.
- Routing a rule's units by tag in `ServerBuild` and `ServerTraining` (§5.3).
- Tests: the standing command and the routing table of §5.3; detaching on a direct order; Stop
  clears the standing command.
- **Done when**, in a `--listen` round:
  - a rule naming squad 2 sends each new rifleman to squad 2's Defend point, and the AI debugger
    shows them in one board squad with it;
  - a right-click on part of squad 2 detaches those units until the next squad order.
- **Result** (`34b9fda`). `dotnet test` 5031 pass (44 new). Removing the Assault-done route or the whole-squads
  condition fails named tests. In a `--listen` round on `Test.tscn`, with the keys sent as input
  events and a second strategist client, 24 host facts and 3 client facts held: F and Ctrl+2 made
  squad 2 of four riflemen and left it selected whole; B and an order gave all four a Defend as
  the host, in one board squad; a rule every 10 s to squad 2 sent riflemen that joined with the
  Defend, in that board squad, and were not counted in the command; a click on one member and a
  Move detached it, the rest and the next rifleman kept the Defend, and a new Defend to squad 2
  attached it again; Shift+2 and Z cleared the standing command, and the next rifleman came out on
  the Move to the rally point with issuer 0; the client's `ClientSquadCommand` made squad 2 the
  client's, on its Attack, with no foreign order; `RejectedOrders` stayed 0. The board's squad
  is read on the server's `SquadBoard`, which the AI debugger lists.

### SQ6 — Take and Assault (2.5 days)

- The executor (§6.6).
- The staging point, computed or chosen with Shift+right-click, and the gathering count.
- Commands to several squads, and the offset attack point.
- An assault's end, and legacy's degraded form.
- The markers, and the AI debugger's entries.
- Tests (`SquadCommandTests`):
  - fact vector → plan for Take and Assault, through `CommanderDomain`;
  - the strike starts at 80 % or at 30 s, and not before;
  - members that joined after the command are not counted;
  - several squads strike together;
  - a second command's attack point is 2.5 m off and inside the node;
  - an assault ends on a dead contact, a forgotten contact and a quiet point, and does not end on a
    point with a contact remembered within 25 m;
  - the roster never sets `FallingBack` or `Depleted`;
  - there is no plan for a squad with a plain order;
  - 0 B over 8 squads × 36,000 ticks;
  - two runs are equal.
- **Done when:**
  - the tests pass;
  - in a `--listen` round, six riflemen spread over 80 m and given Take on a node gather at the
    staging point and then go in together;
  - the AI debugger shows the squad's Stage, pause and Strike.
- **Result** (`343f41c`). `dotnet test` 5084 pass (53 new: 29 in `SquadCommandTests`, 7 in
  `AiRosterSquadsTests`, 16 in `StrategistCardTests`, 1 in `SquadStateCodecTests`). The 0 B run is
  8 squads × 36,000 ticks beside a run that allocates. Removing the joined-after exclusion fails
  `MembersThatJoinedAfterTheCommand_AreNotCounted`; replacing the 80 % with one member fails
  `TheStrike_StartsAtEightyPercent_AndNotBefore`, `AMemberJustOutside12m_IsNotPresent` and
  `SeveralSquads_ShareOneCount_AndStrikeTogether`; removing the 10 s quiet period fails
  `AnAssaultOnAPoint_EndsWhenItIsQuiet_10sAfterItWasReached`. Each was restored. The `--listen`
  round is `scripts/squad-take-checks.sh` (`tools/EngineChecks/SquadTakeChecks.cs`): six riflemen
  80 m apart, F, Y and a right-click on `Test.tscn`'s far node, then facts on squad 1, the orders,
  the board squad, the gathering, the strike, the node's capture and the AI debugger's Stage and
  Strike, then N, Shift+right-click and a right-click for an Assault. Run headless with Godot 4.6
  .NET on the SQ7 commit (`ade15db`): **31 of 31 facts hold**. The staging point was computed 60.0 m
  from the node with the riflemen 80.0 m from it; the squad struck 17.4 s after the command, with 5
  of 6 within 12 m, and none had gone past the staging point (the nearest 61.8 m from the node); 5
  of 6 reached the pad together, and the Take held the node 37.7 s after the command; the AI
  debugger listed squad 1 on Stage, then Strike; Shift+right-click placed the Assault's staging
  point where it was clicked; `RejectedOrders` stayed 0. The same 31 held, with the same figures,
  on SQ6 with SQ7's work in progress beside it.

### SQ7 — Agent API and scenarios (1.5 days)

- The commands, ops and events of §9; the harness's script commands and spawn field; AGENT_API.md
  §7.4, §7.5 and §8.
- Scenarios:
  - `squads_production_every`. A rule for a rifleman every 10 s, for 120 s, with points to spare.
    Claims: `unit_built` 12 ± 1, and `production_rule` queue records 12 ± 1.
  - `squads_production_points_short`. The same rule from a balance of 0, with baseline income only
    (120 points a minute). Claim: `unit_built` 4 ± 1.
  - `squads_take_node`. Six riflemen in squad 1, spread over 80 m, given Take on the middle node,
    which two ground bots hold. Claims: `squad_command` records for gathering and then striking,
    with the striking record no more than 30 s after the gathering's; `node_captured` for the
    strategist in k of n seeds. k is set in SQ7 against the rate of a plain Attack from the same
    start.
  - `squads_assault_gathers`. Units spread 30–80 m from the staging point. Claims: `squad_command`
    for gathering and then striking, and `unit_task` records with goal `WaitForSquad` from members
    between the two.
  - `squads_shared_chair`. A scripted strategist seat holds a squad on Defend for 180 s, with a
    computer strategist in the other seat. Claim: `foreign` is 0 on every `squad_command` record.
- **Done when:** the scenarios pass on seeds 1–5, headless, and the whole suite passes as before.
- **Result** (`ade15db`). `dotnet test` 5126 pass (42 new: 21 in `SquadAgentApiTests`, 21 in
  `ScenarioTests`). The commands, ops and events are §9's, under the names of its as-built
  paragraph. A scenario's starting balance is a new field, `strategist_points`, which the harness
  sends with `reset` (the first decision): the balance is not spent down by the script. Headless,
  `--bot-ai htn`, unit pacing off, **all five pass on seeds 1–5**:
  - `squads_production_every`: the rule set once, 12 queue records and 12 riflemen in every seed;
  - `squads_production_points_short`: the round started at 0 points, no node was taken, and 4
    riflemen were built in every seed;
  - `squads_assault_gathers`: the striking record 10.95 s after the gathering's, with six
    `WaitForSquad` tasks between;
  - `squads_take_node`: the striking record 7.1 s after the gathering's; the strategist took the
    node in 5 of 5 seeds, 30.5–31.8 s after the strike, and lost no rifleman;
  - `squads_shared_chair`: `foreign` 0 on every `squad_command` record, beside 31–74 of the
    commander's own squad tasks a seed.

  The striking claim's bound is 30.5 s, not 30: the executor decides every 10 ticks, so a give-up
  at 30 s is recorded up to a sixth of a second later. The node in `squads_take_node` is held by two
  scripted ground seats that stand still on it, not by computer bots, which hold no given node at a
  given time; they do not fire. In the scenario's first form the riflemen started within 42 m of
  them, inside a rifleman's 45 m sensor and 40 m range, and killed both before they had held the
  node the 10 s a capture takes; they now start 74 m or more from them and 77–87 m from the node's
  middle, 80 m from first to last, and the Take is given 20 s in, when the ground players have held
  the node 10 s. k: a plain squad Attack from the same start, a calibration run not kept in the
  suite, took the node in 5 of 5 seeds, 34.2–36.3 s after the order against the Take's 37.6–38.9 s;
  so k is 5 of 5, an `over_seeds` claim with fraction 1.0. With `--unit-pacing on`,
  `squads_take_node` passes too (the strike 7.0 s after the gathering, the node taken 37.2–37.8 s
  after the order in 5 of 5 seeds, no rifleman lost), and so does `squads_assault_gathers` (the
  strike 10.8 s after the gathering, six `WaitForSquad` tasks).

  The whole suite, the 91 scenarios of `Tests/Scenarios/*.json`, headless on `ade15db` in three
  groups side by side on four cores (63 min): **84 pass, 5 fail and 2 error**, the five `squads_*`
  scenarios among the 84. Six of the seven fail or error the same way on the build before SQ0,
  `86c8a24`'s, with that tree's copy (`htn_strategist_digs_in` run for SQ0's result):
  `tactics_move_to_node` (no bound, `squad_drill` phase 5, in 0 of 3 seeds),
  `htn_strategist_digs_in` (seed 2, at tick 28,922), `vehicle_4x4_small_arms` (`vehicle_damaged` 58,
  against 60), `locker_resupply_under_fire` (the same seven claims) and `operative_covering_fire`
  (seed 3's `operative` act 1 and its mark alive) fail there with the same values, and
  `htn_commander_trains` errors there with the same `structure_refused`. The seventh,
  `pacing_reaction_to_fire`, errored on the harness's own check: the server it reached had pacing
  off, as the scenario before it in that group did. Run again alone on `ade15db` it passes, with the
  figures it has on `86c8a24` (`fire_felt` 9, delays 0.233–0.6 s, 7–9 distinct). So the suite passes
  as before.

### SQ8 — Fire teams for a person's assault (optional, 1.5 days)

This applies under `--unit-pacing on` with micro-autonomy on. A Take or Assault squad with more than
four units on foot splits into teams, each on its own axis, as `Commander.FormTeams`
(`Commander.cs:1817`) does ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.5, E5). Do this only after SQ7's
scenarios show what a person's squads do without it.

**Decision** (SQ-D18): **not built.** SQ7's scenarios ran with `--unit-pacing` on as well as off
(`ade15db`, seeds 1–5). `squads_take_node` took the node in 5 of 5 seeds either way, 37.6–38.9 s
after the order with pacing off and 37.2–37.8 s with it on, losing no rifleman;
`squads_assault_gathers` struck 10.95 s and 10.8 s after the gathering. Their ground players do not
fire. SQ9's setup B is a fight: eight squads of eight told to Take the three nodes, against five HTN
ground bots, 180 s, 2 seeds. With pacing off and on alike every squad gathered, struck and held, and
the side held all three nodes 17.93 s (off) and 18.25 s (on) after the order, having lost no
rifleman in seed 1 and one in seed 2. Over the whole round it lost 16 and 12 riflemen with pacing
off, and 20 and 32 units with it on (48 of them riflemen); all but the one in seed 2 fell after the
nodes did, while holding them. Its units and structures killed 26 and 33 ground players with pacing
off, and 23 and 18 with it on. Fire teams change how a squad goes in — its axis and its attack point
— and the going in cost one rifleman at most in either case, so nothing here is what teams would
fix; the dearer holding with pacing on comes with pacing, which lets at most two units at a time hit
one player (ENGAGEMENT.md E2), not with how the squads went in. None of these assaults met players
already on the node and firing: that is the run to make before building the teams. The issue's
done-when item that `squads_take_node` passes with `--unit-pacing on` holds without them.

### SQ9 — Measure and document (1 day)

- `unit ms` at 64 units, in two setups: the commander only; and eight person squads on Take, with
  the commander in the other seat.
- The bytes of the two state messages, in the debug HUD's `out` row.
- Documents to update:
  - the README;
  - NETCODE.md §6.3 and §7;
  - AGENT_API.md §7.4, §7.5 and §8;
  - HTN_BOTS.md §8 D1 (the squad claim);
  - TACTICS.md §5.5 and §9 (two drill decisions a tick);
  - IMPLEMENTATION_PLAN.md M14;
  - this document's results, recorded per phase as TACTICS.md records them.
- **Result** (`ade15db`, with a temporary probe that is not committed). Headless, Godot 4.6 .NET on
  four cores of a cloud VM, `--bot-ai htn`, pacing off, against five HTN ground bots, 2 × 180 s a
  setup. The probe added timers around the executor (`ServerSquads`, which runs before the timed
  unit pass and is not in `unit ms`) and around the board's part of the unit pass (`CountSquads` to
  `AssignHitTokens`, and `RunDrills` within it), counters at the two state messages' sends, and a
  node that printed them once a second beside `unit ms` (the debug HUD's mean over 60 ticks); every
  other file is `ade15db`'s. Means in ms a tick over 369 one-second windows, and over the 43 to 76
  of them with 64 live units; in brackets, the first runs of A and B, made before the board's part
  was timed:

  | Setup | Live units | `unit ms` | At 64 live units | Executor | Board's part | Drill |
  |---|---|---|---|---|---|---|
  | A: 64 riflemen placed, the commander only | 58.5 | 2.02 (2.37) | 1.89 (2.23) | 0.004 (0.005) | 0.058 | 0.019 |
  | B: the 64 in eight person squads of eight, told to Take the three nodes; the commander in the other seat | 60.2 | 2.82 (2.83) | 2.30 (2.47) | 0.034 (0.037) | 0.081 | 0.038 |
  | B0: B's units and nodes on plain Attacks, sent again every 25 s; no squads | 61.4 | 2.74 | 2.27 | 0.004 | 0.077 | 0.038 |
  | C: the board full: eight person squads of four on Take and eight groups of four on plain Attacks, 16 board squads drilling; no computer strategist | 58.1 | 2.92 | 2.19 | 0.026 | 0.078 | 0.042 |

  - **What squads cost.** B against B0, the same units on the same nodes without squads: `unit ms`
    +0.08 ms (+0.03 at 64 live units) and the executor +0.03 ms, about 0.1 ms a tick. The two runs
    of A differed by 0.35 ms. B0 is 0.72 ms over A, so most of B's 0.8 ms over A comes with where
    its units are sent and what they do there, not with the squads.
  - **The bound** (SQ-D19). The executor and the board's part together averaged 0.06 ms a tick in
    A, 0.11 in B, 0.08 in B0 and 0.10 in C, and 0.32 ms in B's dearest second. With all 16 slots
    drilling, so that slots n and n + 10 share a tick for n from 0 to 5, the drill averaged 0.042 ms
    a tick (C), against 0.038 ms with eight (B). That is under 0.5 ms, so the drill's stagger stays
    at 10 ticks.
  - **Bytes.** The harness's seats are not network peers, so the `out` row read 0 in these runs.
    The probe counted, for one strategist peer, the payloads the server adds to the `out` row
    (`Stats.RecordSent`), by the server's rule: on the barracks report's 5 Hz tick, when changed.
    `ServerSquadState` in B: 40 and 41 messages in 360 s, 13,046 B and 13,123 B, 36 B/s on average
    and 674 B in the busiest second; the largest 337 B, eight squads with staging points and all 64
    members, as §8 gives (1 + 8 × 26 + 2 × 64). In C: 26 messages, 6,748 B, the largest 273 B.
    `ServerProductionState`, from a third setup, three rules at the barracks for 120 s from 3,000
    points (a rifleman every 10 s to squad 1 on Defend, a technical every 30 s, a builder every
    60 s): 19 messages, 673 B, 5.6 B/s; 17 of them 39 B, the three rules (5 + 4 + 3 × 10), and two
    the empty table at the round's start. `ServerSquadState` there: 14 messages, 362 B, the largest
    41 B.
  - **Documents.** The README's entry, key rows and paragraph; NETCODE.md §6.3 and §7; HTN_BOTS.md
    D1 in §5.3 and §8; TACTICS.md §5.5's cadence and §9's cost; IMPLEMENTATION_PLAN.md M14; this
    document's Status, results and decisions. AGENT_API.md §7.4, §7.5 and §8 were written with SQ7
    (`ade15db`).
  - **Not checked.** The `out` row with a strategist client connected; `unit ms` on a display.

**Total: about 12.5 days; 14 with SQ8.**

---

## 12. Verification

| Claim | Proof |
|---|---|
| The computer strategist is unchanged | SQ0: `CommanderHtnTests` and the `htn_*` scenarios pass unchanged after the extractions |
| Every automatic request is a click's | Rules call `ApplyBuild` and `ApplyTrain`; squads call `ApplyOrder`; `RejectedOrders` is 0 in every SQ2–SQ7 round |
| A rule never stacks or skips a unit | `ProductionRulesTests`; the `squads_production_*` scenarios |
| The bot does not take a person's squad | `StrategistClaimsTests`; `squads_shared_chair` |
| A Take gathers, then strikes together | `SquadCommandTests`; `squads_take_node` and `squads_assault_gathers` |
| Nothing allocates on the tick | 0 B runs over `ProductionRules`, `SquadRoster` and the executor, each beside a run that must allocate, so that the measurement can fail |
| Deterministic | Two runs equal, over the rules and over the roster |
| It costs little | SQ9's `unit ms` and bytes |
| The guards can fail | Per phase, remove each of: the one-entry cap, the hold-back, the reserve, the detach, the joined-after exclusion and the squad claim. Each fails a named test, then is restored. |

---

## 13. Decisions

All are built as written, and still open to objection: SQ-D1 to SQ-D11 as proposed, SQ-D12 to
SQ-D15 settled while building SQ6, and SQ-D16 to SQ-D19 the decisions the SQ7 to SQ9 issues asked
to settle.

| # | Question | Proposed | Why |
|---|---|---|---|
| SQ-D1 | When does a rule's interval start, and what happens when points are short? | The interval counts from the queueing. A rule has one entry at a time. Short of points, it waits and does not skip. Intervals are whole seconds, from the build time to 600 s. | Counting from the unit's exit would make the interval the gap between units, but a busy queue would push a rule's units later and later. A rule that skipped would make "every 20 s" mean "every 20 s when affordable", with no sign of it. |
| SQ-D2 | Can rules leave points for other spending? | Yes: a side-wide reserve, default 0. | Otherwise a rifleman rule eats the points saved for a tank or a structure. |
| SQ-D3 | Which due rule goes first, and does a rule short of points block the rest? | The oldest due goes first. A rule short of points blocks the rules due after it. | An expensive rule then saves up rather than being starved by a cheap one. The alternative, skipping to what is affordable, spends faster and never queues the tank. |
| SQ-D4 | Whose are the rules, and what happens when the setter leaves? | The side's. A rule acts as the peer that last set it. When that peer leaves, the rules pass to the other person or policy in a chair; with none left, they are removed. A new round clears them. | They need a strategist's peer id to pass `ApplyBuild`'s check, and the side's points are shared. |
| SQ-D5 | What does a direct order to a squad member do? | It detaches the member from the squad's command until the next squad command. The unit stays a member. | Removing the unit would shrink the squad with every correction a person makes. Keeping it under command would undo the person's order on the executor's next tick. |
| SQ-D6 | Squads per strategist, or per side? | Per side: eight, and either strategist can command any. The last to command a squad owns it. | Micro-autonomy's default is per side for the same reason (TACTICS.md F4): two strategists share one army. |
| SQ-D7 | Who chooses the staging point? | It is computed by the commander's rule; Shift+right-click overrides it. | — |
| SQ-D8 | Keys | Ctrl+n sets, Ctrl+Shift+n adds, Shift+n selects (twice: centres the camera). Y is Take and N is Assault. The digit row's build actions match exactly. | Plain digits keep queueing units, as `EveryStrategistKey_IsWhereItWas` requires. |
| SQ-D9 | What runs Take and Assault? | A: the commander's squad domain, with one context per squad. | B, a state machine in the roster, is less code. But it would be a second copy of staging, assembling and giving up, which the commander's tests do not cover, and it would give the AI debugger nothing to show. |
| SQ-D10 | Do a person's squads retreat or refill on their own? | No. The roster never sets `FallingBack` or `Depleted`, and the units keep `UnitStance.Obey`. | HTN_BOTS.md D1: autonomous retreat and resupply are for units a bot ordered. |
| SQ-D11 | What order does a Take give? | An Attack on the node naming no contact. It is the objective whatever the micro-autonomy setting (`TakesPointUnder`). | A Move is the objective only with micro-autonomy on. |
| SQ-D12 | What does a Take on a node the side already holds do? | The same as on any node: it gathers and goes in. Once it strikes on a held node it is `Holding`. | It is how a person reinforces a node. A Take that skipped the gathering when the node was held would go in alone if the node were lost on the way. |
| SQ-D13 | What does a reinforcement to a squad on a Take or an Assault do? | It gets the command's order at once (`TryReinforcement`) and is never counted. On the next decision it joins the board squad: while the squad gathers, it waits at the staging point; once the squad strikes, it goes in. | Holding the strike for it would let one late unit stop a squad. A unit that gathered alone after the strike would stand at the staging point with nobody to wait for. |
| SQ-D14 | How does the AI debugger show a person's squads? | A commander row per peer that owns a running Take or Assault, after the computer strategists' and within their limit of four. Each squad's row carries `AiSquadFlags.Person` and the command as its role (T or A), and inspecting it reads the roster's context. No message changes. | The strategist tab already lists commanders' squads with their plans; a new entity kind would need a codec change for the same table. |
| SQ-D15 | When does an assault on a contact end? | When the contact is dead or forgotten, in any phase, gathering included. The squad then defends where the contact was last remembered. | The commander drops a target it no longer remembers (`Commander.TryRemembered`). A squad that went on gathering for a contact nobody remembers would wait for nothing. |
| SQ-D16 | How does a scenario start the strategist at a given balance? | A scenario field, `strategist_points`, that the harness sends with `reset`. The server keeps it for the next round's start and then forgets it, so a later round starts as the game mode says (`CombatManager.NextRoundStrategistPoints`). | No such field existed. Spending the balance down in the script would depend on prices and on when the script's commands land. |
| SQ-D17 | What is k for `squads_take_node`? | 5 of 5. A plain squad Attack from the same start took the node in 5 of 5 seeds (§11 SQ7). | The plan's rule: at least the plain Attack's count. |
| SQ-D18 | Build SQ8's fire teams for a person's Take or Assault? | Not now (§11 SQ8): with pacing on as with it off, SQ7's scenarios and SQ9's setup B took their nodes, and lost one rifleman at most going in. | The teams change how a squad goes in. Build them when a person's squads are seen to fail at that, against players on the node who fire. |
| SQ-D19 | What bound on the added cost? | 0.5 ms a tick for the 16 board slots and the executor together; over it, the drill's stagger widens from 10 to 16 ticks. Measured at 0.11 ms with eight person squads and 0.10 ms with all 16 slots drilling (§11 SQ9), so the stagger stays at 10. | The plan set none. The stagger is what spreads the drill's decisions over ticks; at 16 ticks a squad would decide every 0.27 s instead of every 0.17 s. |

---

## 14. Risks

| Risk | Signal | Mitigation |
|---|---|---|
| Rules drain the points | The balance stays at 0; no structure or tank is ever bought | The reserve (SQ-D2); the pause; the card's waiting text; the `production` debug row |
| The executor fights the person | Units seem to ignore a right-click | The detach (SQ-D5); plain orders bypass the planner; the executor orders only attached members |
| The bot takes squad units | `foreign` above 0 | The squad claim (§5.2); `squads_shared_chair` |
| Key conflicts | A chord queues a unit; the camera drops while Ctrl is held | Exact matching on 1–8; `crouch` ignored during a chord; `StrategistCardTests` |
| Board evictions | `Evictions` above 0 while person squads run | The board at 16 (§10); the `squads` row shows evictions |
| Drill cost | `unit ms` rises with 16 slots | At most two drill decisions a tick: 0.042 ms a tick with all 16 slots drilling (SQ9); the stagger can widen to 16 ticks if needed (SQ-D19) |
| A gathering never completes | Squads wait the full 30 s every time | The 30 s give-up; units that joined late, riders and detached members are not counted |
| An assault never ends | A squad strikes at a point for minutes | It is fighting, which is what it was ordered to do; the person's next command ends it; `list_squads` shows the phase |
| AI debugger limits | The unit domain at 223 of 255 conditions | No unit fact or condition is added; the executor uses the commander's domain as it is |
