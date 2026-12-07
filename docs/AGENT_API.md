# gdpyr — Agent API: headless play for external policies

An out-of-band control channel that lets a process which is not a Godot client take a seat in a
round: an RL policy on the ground, an RL policy in the strategist's chair, or a coding agent
running a scripted playtest. The reference point is StarCraft II's `s2client-proto` — a headless
game, a socket, an observation request, an action request, and a step.

Companion documents:
[`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §M6–M7 — scope and sequencing ·
[`TRAINING.md`](TRAINING.md) — how to actually train something against it, with RLMatrix ·
[`NETCODE.md`](NETCODE.md) — the tick model, the message set and the fog this API is filtered
through · [`DEPLOYMENT.md`](DEPLOYMENT.md) — the box this must never be exposed on.

> **Status: shipped.** §1–§8 and §10 shipped in M6; the strategist seat (§6.2), the feature
> planes (§6.3), the strategist action (§7.4), the playtest harness (§9) and the Python client
> (§9.3) shipped in M7; `list_units` (§7.5) was added with the strategist learner in M7.5, because
> a policy cannot name a unit it has only seen. Deviations are recorded inline below rather than smoothed over. The
> observation schema is now `gdpyr-agent-obs-6`: M7 added a second observation, the planes and
> the command vocabulary to what `welcome` publishes (`-2`), TACTICS T8 each unit's
> micro-autonomy to the strategist vector (`-3`, §6.2), LOADOUT L8 the kit's five floats to the
> end of the ground vector (`-4`, §6.1), LOADOUT_V2 LR9 made those five eleven — the pistol,
> every armour piece and the kick (`-5`, §6.1), and ARMOUR_LAYERS the stamina meter twelve (`-6`,
> §6.1); a client decodes by the published schema rather than by this document (§4).

---

## 1. Feasibility

**Verdict: feasible, and cheaper here than it would be in most codebases**, because three of the
four hard parts were built for other reasons and already exist. The fourth — the socket, the
serializer and the episode control plane — is the only new construction.

### 1.1 The four seams

| What an agent API needs | Does it exist? | Where |
|---|---|---|
| A place where a player's intent comes from something other than a socket | **Yes** | `PlayerManager.SimulatePlayers` resolves a character's `InputFrame` from one of three sources and one of them is already a brain — `Scripts/Net/PlayerManager.cs:246`, `BotDirector.Sample` at `Scripts/Bots/BotDirector.cs:95` |
| A server-side command entry point that skips the RPC but not the validation | **Yes** | `UnitManager.ServerIssueOrder` / `ServerQueueUnit` (`Scripts/Rts/UnitManager.cs:649`, `:661`) land in the same `ApplyOrder` / `ApplyBuild` a client's RPC does |
| A principled answer to "what is this seat allowed to know" | **Yes** | `VisibilityService` (`Scripts/Match/VisibilityService.cs`) already decides what a strategist's packet may carry, and `BotPilot` already restricts a ground bot to its own eyes (`NETCODE.md` §9) |
| Headless operation with no display and no GPU | **Yes** | `godot --headless -- --server`, shipped since M0 |
| A transport an external process can speak | **No** | ENet, UDP, hand-packed — correct for the game, wrong for Python. §4 |
| Observation serialization and an episode control plane | **No** | §6, §7, §8 |

The first row is the whole reason this is a small feature. The action space of a ground policy is
not a new API surface that has to be kept honest against the game's: it **is** `InputFrame`, the
same twelve bytes a human client sends, consumed by the same movement FSM and the same `WeaponSim`.
`NETCODE.md` §9's claim — "a bot is a player" — is what makes "an external policy is a player"
follow for free. Everything this document adds sits beside `BotPilot`, not beside `PlayerManager`.

### 1.2 The simulation has no RNG of its own

`grep -rn 'GD.Rand\|new Random\|RandomNumberGenerator' Scripts/` returns nothing. Every stochastic
thing in the game — the accuracy cone, a bot's aim error, its strafe, its loiter point — is a hash
of values both ends already compute (`Spread.Seed`, `Scripts/Sim/Spread.cs`), because M2 needed the
shooter's client and the server to derive the same shot. That was a netcode decision, and it hands
this feature a simulation with **no unseeded randomness to chase down**.

What is left is engine nondeterminism, and it is real. §3.

### 1.3 What this is not

- **Not a way to answer "is it fun."** That is playtests with people and the per-round CSV (§M8).
  This API's two jobs are a regression harness that can play the game, and a research affordance.
- **Not a bot-difficulty feature.** `BotTraits.Default` stays the difficulty dial. An attached
  policy replaces a bot's brain; it does not replace the backfill, the roster, or the seat rules.
- **Not a client.** An agent never renders, never predicts, never reconciles. It talks to the
  authority, over loopback, and reads server-authoritative state at whatever fog its seat is behind.

---

## 2. Seats: an agent attaches to a bot

A policy does not connect as a peer and does not get a peer id of its own. It **claims a bot seat**
that `BotDirector` has already created.

```
BotDirector.Sample(peerId, tick)
  ├── seat is attached to an agent  → the frame the agent submitted for this tick   (new)
  └── otherwise                     → BotPilot.Sample(tick)                         (today)
```

One branch, in the one class that already knows bots exist as a category. Everything the seat
already has — a peer id from `BotRoster`'s reserved band, a character, a team, a loadout, a roster
slot, a ticket when it dies, a row in the scoreboard — it keeps. `PlayerManager` is not touched;
`CombatManager` is not touched; no client learns a new message. A round with four humans, two bots
and one attached policy is, on the wire, a round with seven players.

The loadout is the bot's, by roster slot: rifle, DMR, launcher, DMR, rifle, launcher
(`BotDirector.Equip`) — since [`LOADOUT_V2.md`](LOADOUT_V2.md) LR3 worn as the builds their jobs went
to: the default build, the marksman build (`.308 · marksman · standard stock · sniper`) and the
2-bore HESH pump. A scenario's first seat carries the rifle and its third the HESH pump — which
`Tests/Scenarios/armour_small_arms.json` relies on — and a seat that wants something else can walk to
a weapon locker and ask for a kit with the `loadout` op (§7.1, [`LOADOUT.md`](LOADOUT.md) §5.3), through
the validator a person's request goes through. A kit taken there is also the next spawn's, so a
`reset` gives each attached seat back the kit it was attached with — its `attach`'s `kit`, its last
`spawn`'s, else the default kit with its bot's primary, even on a server whose bots carry role kits
(`--bot-kits role`, [`LOADOUT.md`](LOADOUT.md) §8) — and episodes start alike.

The same shape on the strategist side: an attached strategist seat skips `BotStrategist.ServerTick`
and applies the agent's commands through `ServerIssueOrder` / `ServerQueueUnit` instead, so an
agent's order goes through the identical ownership checks a person's does. Two small additions are
needed for parity, because today's `RequestCancelBuild` and `RequestRally` assume the *local* peer
(`Scripts/Rts/UnitManager.cs:745`, `:758`): `ServerCancelBuild(peerId, index)` and
`ServerSetRally(peerId, index, point)`, each a three-line wrapper over the `Apply*` that already
exists.

### 2.1 Attachment is a lease, not ownership

An agent that stops sending is a body standing in the open, and a round that stalls on a crashed
Python process is worse than no API at all.

- **Real-time mode:** a seat whose agent has not submitted a frame for `AgentGraceTicks` (default
  30 — half a second) falls back to `BotPilot` for that tick and every tick until a frame arrives.
  The seat is not released; the policy can resume mid-round. This is silent by design: a policy
  running slower than 60 Hz is the normal case, not an error.
  **Deviation, shipped with M7:** the window is the larger of that half second and *two of the
  seat's own decisions* (`AgentSeat.GraceTicks`). A flat 30 ticks is right at `step_mul` 4 and
  wrong at `step_mul` 30, where a strategist's decisions are exactly half a second apart: it would
  be declared quiet between two decisions it made on time, and the round would flicker between the
  policy and `BotStrategist` every tick.
- **On socket close:** the seat is released outright and reverts to a bot. `BotDirector` then owns
  it again, including giving it up to a person who wants it (`BotFillPolicy`).
- **While attached, the backfill leaves the seat alone.** Two small changes in `BotDirector` make
  that true, and both were necessary rather than tidy. `RemoveOne` will not take an attached seat
  unless a *person* has asked for one (`YieldSeat`), because the reconcile runs twice a second and
  would otherwise evict a policy mid-episode. And `Census` counts an attached seat as somebody
  **playing** rather than as backfill — without that, an agent-only server (which is exactly what a
  training run is) sees nobody connected, fills neither side, and hands the policy an empty map to
  learn on.
- **Stepped mode:** there is no grace. The sim does not advance until every attached stepped seat
  has acted (§5.2), so a hung agent hangs the episode, which is what a training loop wants. A
  configurable `step_timeout_ms` ends the episode with `truncated: true` rather than hanging
  forever.

### 2.2 Seats are requested by role, not by id

`attach` takes a team and a policy kind, and the server picks a free bot seat — spawning one if the
side is under its target and the roster has room. A caller may name a `peer_id` to re-attach to a
seat it held before a reconnect. An agent may not take a seat a person is sitting in; that is the
one refusal `attach` has.

---

## 3. Determinism: what is reproducible and what is not

This is the most important honest caveat in the document, and it decides how the regression harness
in §9 may be written.

**Reproducible:** everything `Scripts/Sim` owns. Movement integration, ballistics, the accuracy
cone, damage, tickets, the economy, build queues, win conditions, every bot decision. These are
pure functions of recorded inputs and seeded hashes, and they are already covered by 34 test files
that run with no engine at all.

**Not guaranteed reproducible:** anything that goes through the engine.

- `MoveAndSlide()` (`Scripts/Fps/fps_controller.cs:343`) runs Godot's kinematic solver against the
  physics server. Contact ordering and solver iteration are not contractually stable across
  versions, and the plan already requires pinning `physics/3d/physics_engine` for exactly this
  reason (§3 of the plan).
- `NavigationAgent3D` pathing: path corridors depend on the baked mesh and on the agent's internal
  state; a unit that repaths one tick later takes a different corner.
- Float determinism across architectures is not claimed by Godot and is not claimed here.

**Consequence.** This is a *stochastic* environment with a *seeded* policy-relevant core, not a
replay-exact one. That is fine for RL — every physics-based RL environment is in this position —
and it is fine for a coding agent's playtest **provided assertions are written against invariants
and distributions, not trajectories**:

| Assert this | Not this |
|---|---|
| "the round ends within 8–20 minutes over 20 seeds" | "the round ends on tick 51,204" |
| "a rifleman at 100 m hits a stationary target ≥ 60% of 50 shots" | "shot 7 hits at position (12.40, 1.75, −8.31)" |
| "the strategist's balance never goes negative" | "the strategist's balance at tick 3600 is 412" |
| "no unit is ever stuck for > 10 s" | "the tank arrives at the node on tick 900" |

`state_hash` (§7) exists to **measure** divergence rather than to promise there is none: the
determinism test in §10 runs the same seeded episode twice in one process and reports the tick at
which the hashes part company. If that tick is consistently late (tens of thousands of ticks), the
engine is more stable than this section assumes and some assertions can tighten. If it is early,
the table above is the contract. Either way the number is measured before anything depends on it.

### 3.1 The measurement, taken

**The two runs disagree from the first tick** — `./scripts/divergence.sh`, Godot 4.6, a seven-seat
round with the backfill settled and one seat held on a fixed script.

Not because the engine drifts that fast. Because there is nothing to drift *from*: `reset` starts a
**fresh** round, not a repeatable one. Every stochastic decision in the game is a hash of the
**absolute server tick** — `Spread.Seed(ownerId, salt, tick)` drives the accuracy cone, a bot's aim
error, its strafe and its loiter point — and the server tick never rewinds. Two episodes therefore
never share a starting state, whatever `seed` was passed. §1.2 was right that there is no *unseeded*
randomness; what it did not say is that the seeds are keyed to a clock that only goes forwards.

So the `seed` on `reset` **labels** an episode and is echoed on `round_start`; it does not determine
one. The table above is the contract, and it is the contract for the strongest of reasons rather
than as a precaution.

Making episodes repeatable was a real option: key those hashes on ticks *since the round started*
rather than on the absolute tick. **M7 decided against it** — it would not make an episode
reproducible while `MoveAndSlide()` and `NavigationAgent3D` are the other half of the problem, and
it would hand every episode the same bot noise at the same moment, which is worse for both training
and a seed sweep. §12.1 has the argument in full. The seed labels an episode; the vocabulary is
distributional; that is the contract. M6 shipped two things that
pull in the same direction and were cheap: a round restart now zeroes each player's kills and deaths
— so a second round's scoreboard is not a running total, and everyone starts on their own spawn
point rather than one offset by a dead round's death count — and the probe warms the roster up
before either run so both start with the same seats on the field.


---

## 4. Transport

A TCP listener inside the server process. Not ENet: the agent channel is reliable, ordered,
request/response, local, and needs to be spoken by Python in twenty lines.

```
gdpyr --headless -- --server 7777 --agent-api 127.0.0.1:7900 [--agent-token <token>]
```

**Framing.** Every frame is length-prefixed, little-endian:

```
u32 length          bytes that follow
u8  kind            1 request · 2 response · 3 observation · 4 event · 5 error
u32 correlation     echoed on the response; 0 for unsolicited frames
... body            UTF-8 JSON, or packed binary for kind 3
```

**Bodies.** The control plane is JSON, always. Observations are JSON or packed `float32`, chosen
per session at the handshake. This is the one design choice that serves both consumers from one
API: a float array a tensor can be built from without parsing, and named fields for a coding agent
writing a playtest.

**Kind 3 is the packed-binary lane in both directions**: an observation from the server, and one or
more packed ground actions from the agent (§7.2). Everything else a client sends is kind 1 with a
JSON body. A packed observation carries its own twelve-byte header — seat (`i32`), flags (`u16`, bit
0 omniscient, bit 1 unbounded, **bit 2 feature planes attached**), two reserved, tick (`u32`) — so a
decoder never has to pair it with a separate envelope to know whose it is, or how long it is: which
of the two vectors arrived is read off the frame, because what is left after the planes matches
exactly one of the two float counts the schema published.

**The schema is fetched, not compiled.** `welcome` returns the observation layout — ordered field
names, shapes, dtypes, normalization bounds and a `schema_version` — so the binary path is
self-describing with no protobuf toolchain, no code generation and no version skew that fails
silently. A client that does not recognise `schema_version` refuses to decode rather than
misreading a float.

### 4.1 Security

The agent socket can spawn players, issue orders and reset rounds. On a box with a public Elastic
IP (`DEPLOYMENT.md`) that is remote control of the game server.

- **Default bind is `127.0.0.1`.** A bare `--agent-api 7900` binds loopback.
- **A non-loopback bind without `--agent-token` is a fatal start-up error**, the same way a server
  that cannot bind its UDP port is fatal (`NetworkManager.StartServer`). Not a warning.
- The token is compared in constant time and is the first frame of the session; a connection that
  has not authenticated within 2 s is dropped.
- **`deploy/gdpyr-server.service` never passes `--agent-api`.** Training and playtests run on a
  local box or on a machine whose security group has no inbound rule for the agent port. The one
  inbound rule in `DEPLOYMENT.md` §3 stays the one inbound rule.

---

## 5. Time

### 5.1 Real-time mode (default)

The sim runs at 60 Hz whatever the agents are doing. An action submitted for tick *T* is applied on
the next tick the server simulates; an action that arrives late is applied late; a seat with no
fresh action falls back to its bot (§2.1). This is the mode for **mixed rounds** — a person, five
bots and a policy on the field together — and the mode a coding agent uses when it wants to watch
something happen at the speed it happens.

### 5.2 Stepped mode

The sim advances only when every attached stepped seat has submitted an action for the current
tick. Implemented as a gate in `PlayerManager._PhysicsProcess` (`Scripts/Net/PlayerManager.cs:134`)
before `net.BeginTick()`: if the session is stepped and any seat is pending, the physics frame
returns without advancing the sim tick. The engine frame still happens; the *game* does not.

This is the mode for training and for deterministic-ish regression runs. Note what it does **not**
do: it does not stop a connected human client's clock, which will resync (`SimClock`,
`NETCODE.md` §2) and then be unplayable. Stepped mode therefore **refuses to engage while any
non-agent peer is connected**, and says so in the error rather than quietly producing a bad round.

### 5.3 Action repeat (`step_mul`)

A seat may declare `step_mul: K`. Its action is held for K ticks and it is asked for a new one on
every Kth tick. This is SC2's `step_mul` and it is worth having for the same two reasons: 60
decisions a second is a harder credit-assignment problem than the game needs, and it cuts socket
round-trips by K. Default 4 (15 Hz) for a ground policy; the strategist is naturally slower and
defaults to 30 (2 Hz), which is about what `StrategistTraits.DecisionIntervalTicks` already thinks
a strategist decision is worth.

Held actions are held *exactly* — the same `InputFrame` is re-submitted, so a fire button held for
four ticks produces the same button edges the FSM would see from a human holding it, and not four
separate presses.

**Deviation, shipped.** The movement axes and the buttons are held exactly; the *look* is held as a
**target** and the angle walks towards it at the seat's turn-rate ceiling, one simulated tick at a
time (§7.3, `AgentActionCodec.Resolve`). Holding the angle instead would let a policy at `step_mul` 4
turn four ticks' worth of ceiling inside one tick, which is the snap the ceiling exists to forbid.

### 5.4 Faster than wall clock: a spike, not a promise

**Throughput per instance is 60 ticks of game per second of wall clock, and the first answer to
wanting more is more instances, not a faster one.** A headless gdpyr server has no renderer and is
deliberately capped at 60 FPS so it does not burn EC2 CPU credits (`Scripts/Core/Bootstrap.cs:51`);
how many fit on one box is a measurement the debug HUD's server-frame-time row already supports
(`NETCODE.md` §8), and it should be taken before anyone designs around a number.

Acceleration inside one instance is a **timeboxed spike with a named blocker**, not a planned
feature:

> `MoveAndSlide()` uses the engine's physics delta, not `SimConfig.TickDelta`. Any mechanism that
> makes the engine step faster by changing that delta — raising `physics_ticks_per_second`, or
> `Engine.TimeScale` — silently changes how far a character moves per tick while every other
> integration in the game still uses 1/60. The character would diverge from the ballistics, the
> economy and the tests. So the spike's **first** question is not "does time scale work", it is
> "can movement stop reading the engine's delta" — which means replacing `Move() => MoveAndSlide()`
> with an explicit step at `SimConfig.TickDelta`. That is a netcode change, it affects prediction
> and reconciliation, and it is out of scope until parallel instances are proven insufficient.

---

## 6. Observations

Two observation spaces, one per policy kind. Both are **filtered to what the seat is allowed to
know**, and the filter is the game's own, not a second implementation of it.

### 6.1 Ground-force policy (egocentric)

What a ground bot may see is already settled by `NETCODE.md` §9: its own eyes, at its own sensor
radius, with line of sight. `BotPilot`'s acquisition is that filter, and the observation is built
from the same scan rather than from a fresh look at server state.

M6 made that literal: the radius-and-line-of-sight scan moved out of `BotPilot` into
`Scripts/Bots/GroundSensor.cs`, and both the bot's target acquisition and the observation encoder
call it. A policy and a bot look at one world through one pair of eyes, and a change to what a
ground bot may know changes what a policy may know on the same commit. The bot still only *shoots*
enemy units (`GroundSensor.NearestHostileUnit`); the observation carries friendlies and players too,
flagged, because "what may I shoot" is a narrower question than "what can I see" and an observation
that hid the teammate in the doorway would be lying.

| Block | Floats | Contents |
|---|---|---|
| Round | 4 | phase, seconds remaining (normalized), ground tickets / starting, tick parity for `step_mul` alignment |
| Self | 19 | position (3), velocity (3), yaw sin/cos (2), pitch, grounded, movement-state one-hot (6), health fraction, alive, move-speed scale |
| Weapon | 11 | slot one-hot (3), magazine fraction, reserve fraction, reload progress, can-fire, ADS, carrying a gun, mounted on a gun, shots since reload |
| Contacts | 8 × 11 | per contact: is-player, is-unit, hostile, bearing sin/cos, elevation, distance, closing speed, lateral speed, health fraction, ticks since seen |
| Rays | 16 | a horizontal fan ±60° about the look direction, normalized hit distance — the cheap "can I walk that way" signal an FPS policy otherwise has to learn from collisions |
| Objective | 6 | bearing sin/cos (2) and distance to the nearest enemy barracks, nodes held by each side (2), nodes contested |
| Kit | 12 | the primary's and the pistol's spare rounds as fractions of what the rig holds, grenades / 4, each of the six armour pieces' points as a fraction of its full, the load's speed scale / 1.12, the kick / 5°, the stamina meter over full — since `gdpyr-agent-obs-6` (eleven floats at `-5`, five at `-4`) |

**157 floats, 628 bytes** since `gdpyr-agent-obs-6`; 156 and 624 at `-5`, 150 and 600 at `-4`, 145 and 580 before it,
and the sketch above said 144. The movement-state one-hot is seven wide,
not six: the shipped FSM has idle, walking, sprinting, crouching, sliding, jumping and falling, so
the self block is 20. Recorded rather than rounded — a client decodes by the schema `welcome`
publishes and not by this document, which is the whole reason the schema is fetched (§4). The
weapon block's "reserve fraction" is published as `weapon.unlimited` for the same kind of reason:
when the vector was laid out the game had no reserve-ammunition pool, so the float carries whether
the magazine is counted at all. The kit block's `kit.reserve` is the reserve fraction, now that
there is a reserve.

**Beyond the vector, since LOADOUT.md L1:** `self.grenades`, `weapon.reserve` (spare rounds for the
weapon in the hands, −1 for one that reloads forever — since LOADOUT_V2 LR3 the pistol's are its rig's
pistol magazines, twelve each, LR-D14) and `weapon.reserve_max` (what the kit's
pouches hold for it full, −1 for unlimited), in raw units, published as the ground schema's
`extras` block. Every JSON observation carries them by name; a packed one only when the session's
`hello` asked (`"extras": true`), after the vector and any planes, with flag bit 3 (8) set. So
the vector — and `gdpyr-agent-obs-3` — stayed as they were until LOADOUT.md L8 appended five floats
of its own (below), and a client that does not ask reads no extras. The playtest harness asks. Since L3,
three more after those, appended so the first three keep their offsets: `self.armour` (the vest's
points left), `self.armour_max` (its tier's points when full) and `self.armour_tier` (0 none, 1
light, 2 medium, 3 heavy) — all 0 with no vest. Since L4, two more: `self.load_kg`, what the kit
weighs, and `self.load_scale`, the share of its speeds the kit leaves the seat (1 for the default
kit, 0.70 to 1.12 for any, LOADOUT.md L-D4). The vector's `move_speed_scale` is now the carry's scale
times `self.load_scale`, still clamped to 1, so a kit lighter than the default reads 1 there and
`self.load_scale` says by how much.

**The kit block, since LOADOUT.md L8 (`gdpyr-agent-obs-4`).** The kit those extras describe,
normalized, is the last five floats of the vector, appended so that every float before them is
where obs-3 put it:

| Field | Is | Range |
|---|---|---|
| `kit.grenades` | `self.grenades` / 3 | 0–1 |
| `kit.reserve` | the **primary's** spare rounds over what the kit's pouches hold for it, whatever is in the hands — what the locker's resupply would fill; 0 with no primary or no pouches | 0–1 |
| `kit.armour` | `self.armour` / `self.armour_max`; 0 with no vest | 0–1 |
| `kit.armour_tier` | `self.armour_tier` / 3: so a spent vest (0 points, its tier) is not no vest (0, 0) | 0–1 |
| `kit.load_scale` | `self.load_scale` / 1.12: 1 for the lightest kit, 0.89 for the default, 0.625 for the heaviest | 0.625–1 |

`kit.reserve` is the primary's where `weapon.reserve` is the hands': with the pistol up — which
reloads forever, as the slot already says — it still says whether the primary is worth switching
back to, which is the question a dry primary put away for the pistol leaves. `move_speed_scale`
is unchanged — still the carry's scale times the kit's, clamped to 1 — so the two together say both
what slows the seat and by how much.
The extras stay, raw, for the harness and for a client that wants the numbers.

**The kit block, since LOADOUT_V2.md LR9 (`gdpyr-agent-obs-5`).** The five floats above became
eleven, in their place at the end of the vector, so every float before them is still where obs-3
put it ([`LOADOUT_V2.md`](LOADOUT_V2.md) §9, D71 (a)):

| Field | Is | Range |
|---|---|---|
| `kit.reserve` | the **primary's** spare rounds over what the rig's spares hold, whatever is in the hands; 0 with no primary or no spares | 0–1 |
| `kit.pistol_reserve` | the pistol's spare rounds over what the rig's pistol magazines hold (12 each, LR-D14), whatever is in the hands; 0 with none on the rig | 0–1 |
| `kit.grenades` | `self.grenades` / 4, a rig's most (LR-D11) | 0–1 |
| `kit.armour.helmet`, `.vest`, `.neck`, `.arms`, `.groin`, `.legs` | each piece's points over its full (§4.2); 0 with no piece there, as for one with none left — the extras' `self.armour.<piece>.tier` tells them apart | 0–1 |
| `kit.load_scale` | `self.load_scale` / 1.12, as at obs-4 | 0.625–1 |
| `kit.kick` | the kick the next round of the weapon in the hands would leave with, up — the climb the camera draws (LR-D16) — over 5°, held at 1 past it: seventeen rounds of the default build held without pulling down; 0 for a weapon that does not kick | 0–1 |

`kit.armour` and `kit.armour_tier` are gone: the vest is `kit.armour.vest`, and its tier is the
extras' `self.armour.vest.tier` (and, as before, `self.armour_tier`). A ground checkpoint trained
on obs-4's 150 inputs does not fit obs-5's 156, and a client built before it refuses today's server
(§4); the first 145 floats mean what they meant, and the trainer does not widen a network's first
layer to carry one across.

**Beyond the vector, since obs-5:** twenty-two more extras, appended after `self.load_scale` so the
first eight keep their offsets: `self.pistol_reserve` (−1 for a pistol that reloads forever) and
`self.pistol_reserve_max`; `weapon.kick`, the kick above in degrees, and `weapon.kick_per_shot`,
what one round of the weapon in the hands kicks (the build's, §4.5); and each piece's
`self.armour.<piece>.tier`, `.points` and `.max` — helmet, vest, neck, arms, groin, legs. A JSON
observation also names the kit worn, which no float can: `self.build`, the build as a v2 kit spells
it (`{"platform":"rifle","receiver":"308","barrel":"marksman","stock":"standard","optic":"sniper","magazine":"standard","mode":"semi"}`,
the platform alone for no primary), and `self.rig`, the ten slots' items C1 first — `primary`,
`pistol`, `grenade` or `empty`.

**The stamina meter, since ARMOUR_LAYERS.md (`gdpyr-agent-obs-6`).** A kit's armour is one of three
layers and a sprint spends a stamina meter ([`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §3, §8). One float
is appended to the vector after `kit.kick`, so every float before it is where obs-5 put it:

| Field | Is | Range |
|---|---|---|
| `kit.stamina` | the meter over full (60 000): a sprint starts at 0.2 or more and ends at 0 | 0–1 |

and three extras after obs-5's thirty: `self.armour_layer` (1 light, 2 medium, 3 heavy),
`self.stamina` (the meter, 0–60 000) and `self.stamina_drain` (what a tick of sprint drains for this
kit: 100 × the layer's factor × the equipment's, 1–320; ARMOUR_LAYERS §3.2). The six pieces' floats
and extras stay: a layer is its pieces, and each piece still loses points to hits. A ground
checkpoint trained on obs-5's 156 inputs does not fit obs-6's 157, and a client built before it
refuses today's server (§4).

Contacts are the eight nearest the seat has actually acquired, ordered by
distance, zero-padded. A ray fan is 16 physics queries per seat per decision; at `step_mul` 4 and
six seats that is 1,440 queries a second, which is small next to the fog's own ray budget
(`SimConfig.FogLineOfSightCandidates`) but is staggered across seats anyway.

**A seat in a crew vehicle** ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11) reads the same 157
floats (156 at obs-5). The server pins a seated body to its seat every tick, so `self`'s position is the seat's and
its velocity the vehicle's; the contacts and the rays are taken from there. The weapon block is the
seat's own weapons: at the 4x4's gun `weapon.mounted` stays 0 — it is an emplacement's — and the
gun's box is in no field. Who sits where, and the vehicle's health and speed, are `list_vehicles`'
(§7.1), and getting in and out is on the stream (`vehicle_entered`, `vehicle_exited`, §8). A vehicle
block in the vector would be `obs-5`; GROUND_VEHICLES.md §15 leaves it out.

### 6.2 Strategist policy (global, fogged)

Exactly what a human strategist's client is sent, and nothing else. The ground-force contacts come
from `VisibilityService` (`Scripts/Match/VisibilityService.cs:117`), which is the same call that
filters the human's snapshot — so the fog is one implementation, and a change to what a strategist
can see changes what the policy can see on the same commit.

| Block | Floats | Contents |
|---|---|---|
| Round | 8 | phase, seconds remaining, points, income rate, ground tickets, live units, queued units, units lost |
| Own units | 64 × 15 | alive, tier one-hot (3), x, z, health fraction, order one-hot (5) — none/move/attack/patrol/defend — has-target, target distance, micro-autonomy (`autonomy`: 1 when on) |
| Barracks | 4 × 7 | x, z, queue depth, head tier, head progress, rally x, rally z |
| Nodes | 8 × 8 | x, z, owner one-hot (3), contested, capture progress, income paid |
| Contacts | 16 × 6 | x, z, visible now, ticks since seen, is-player, team — the ghosts M4 already decays, at the same decay |

**1,156 floats, 4.5 KB** — 8 + 960 + 28 + 64 + 96, and shipped at exactly that. It was 1,092 under
`gdpyr-agent-obs-2`, with 14 floats a unit: TACTICS T8 added the fifteenth, `autonomy`, at the end
of each unit's record, whether the unit uses tactics on its own ([`TACTICS.md`](TACTICS.md) §5.9) —
what a person's selection card shows — so the fields before it keep their places in the record, and
every offset after the unit block moved by 64. Note what is *not*
in the unit block: a unit id. Ordering a particular unit means joining this block to `list_units`
(§7.5), which returns the same army in the same order. The unit block is
the whole `SimConfig.MaxUnits` ceiling, zero-padded, so the tensor shape never changes mid-episode,
and the contact block is `SnapshotCodec.MaxPlayers` (16) for the same reason.

Four things the shipped encoder settled that the table above does not say
(`Scripts/Sim/Agent/AgentStrategistObservation.cs`):

- **The barracks block needed a protocol constant, so M7 added one.** `SimConfig.MaxBarracks = 4`,
  and `UnitManager.CollectBarracks` now warns and truncates past it exactly as the resource nodes
  already did. A barracks is named by its index on the wire; four slots in an observation and an
  unbounded number on the map would have been an observation that silently lies about a map. The
  slots are the *map's* indices, not a compaction of the ones the seat owns, so reading slot 1 and
  writing `barracks: 1` addresses one building. A barracks the seat does not own keeps its slot and
  is left zeroed — a queue it may not spend from is not a queue it may read.
- **Contacts are ordered: live ahead of ghosts, ghosts by age.** Nothing about the fog decides this;
  it is so that the nearest thing to live information is always in the low slots, which is
  otherwise something a policy has to learn before it learns anything else.
- **The seat's own side is carried, flagged.** That is exactly what a human strategist's packet has
  in it: `VisibilityService.IsVisibleTo` admits the viewer's own record, every strategist's, and
  every visible ground-force player. The `team` float is what tells them apart.
- **A peer nobody has ever seen is not in the vector at all**, rather than being a zeroed record.
  An unseen enemy and a dead one look the same, and they should: a policy that could tell the
  difference would be reading the absence of a record as intelligence the fog exists to withhold.

**Builders and structures are not a block of their own** ([`NETCODE.md`](NETCODE.md) §10.5), and
the schema is unchanged by them. A builder is a unit in the unit block with no tier bit set (its
catalog id is 3, past the one-hot's three), a unit on a `Build` order has no order bit set, and a
barracks building one reads a head tier of 1, the same as a tank. A **supply truck**
([`HTN_BOTS.md`](HTN_BOTS.md) §8, D2) is the same case again: catalog id 4, no tier bit, a head tier
of 1, queued with `{"cmd":"build","tier":4}`. What it does — units heal within its 12 m and inside a
barracks' ring, three seconds after they were last hit — shows in the vector only as the health
fraction of the units it heals. The **sniper** and the **heavy gunner** ([`NETCODE.md`](NETCODE.md)
§10.8) are the same case: catalog ids 5 and 6, no tier bit; so is the **dropship**
([`VEHICLES.md`](VEHICLES.md) §8): catalog id 7, no tier bit, queued with `{"cmd":"build","tier":7}`,
and its height is `list_units`' `y`. A structure's training queue is not in
the barracks block; the round block's queued-unit count includes it. What a policy's builders put up is
not in the vector at all: a strategist policy can build (§7.4) but cannot see what it built. That is
the first thing to add when somebody trains one that wants to — a structure block, and a schema
version.

**Vehicles that carry units change nothing in the vector either** ([`VEHICLES.md`](VEHICLES.md)
§10), and the schema stayed `gdpyr-agent-obs-2` through them. A passenger is a row of its own, alive, at its
vehicle's position (the server pins it there every tick); its order byte is `Embark` (7), and a
vehicle letting its riders out has `Unload` (8) — both past the order one-hot's five, as `Stop` and
`Build` are, so neither sets a bit. Who is riding in what, and how many seats a vehicle has, is in
`list_units` (§7.5). A trailing transport block would be a schema version of its own.

**Fog parity is one call, not a re-implementation.** The live records come from
`VisibilityService.IsVisible`, the ghosts from `VisibilityService.TryContact` — the same two
answers a human strategist's snapshot and HUD are built from (`NETCODE.md` §6.2). The rule that
turns them into the vector is engine-free and tested (`AgentStrategistObservation.SelectContacts`,
`Tests/AgentObservationTests.cs`); the lookup is not, because a wall is the engine's business.

### 6.3 Optional feature planes

Off by default, requested per session with `config {feature_planes: true}`: an `N × N × C` grid
over the map — own-unit density, contact density, node ownership, passability — at `N = 32`,
`C = 4`. This is SC2's feature-layer idea and it is what makes a convolutional strategist policy
possible at all. It costs a scatter over live units per observation, which is why it is opt-in
rather than always paid for.

**Shipped, with three things the sketch did not say:**

- **They are a strategist affordance and nothing else.** A ground seat that asks for planes does not
  get them. Its spatial signal is the ray fan (§6.1): egocentric, sixteen floats rather than four
  thousand, and a top-down grid of the whole map is not what a body in a corridor needs.
- **They ride in the same frame as the vector**, after it, with bit 2 of the observation header set
  so a decoder cannot disagree with the server about where the floats end. Channel-last
  (`[row][column][channel]`), because that is the layout every convolution library wants and
  reshaping 4,096 floats a decision buys nothing.
- **Passability is probed once per map, not per observation.** One downward ray per cell asks the
  cheap question — is there ground here — and the answer does not move. A thousand rays is far too
  many to spend at 2 Hz and nothing at all to spend once. `reset` invalidates the probe, in case
  the map changed under it.

Contact density is behind the same fog the vector's contacts are, and node ownership is one ordered
channel (0 neutral, 0.5 ground force, 1 strategist) rather than three sparse ones: whose ground this
is, is a single ordered question for a convolution, and three planes would spend three quarters of
the grid saying it.

### 6.4 The omniscient flag is for debugging and is labelled as cheating

`--agent-omniscient` drops both filters and hands a seat full server state. It exists because "is
the policy losing because it cannot see, or because it is bad" is otherwise unanswerable. Every
observation frame produced under it carries `"omniscient": true`, every episode's trace records it,
and the playtest harness (§9) **fails any scenario that asserts a win under it**, because a result
obtained by cheating is not a result about this game.

---

## 7. Actions and the control plane

### 7.1 Operations

| `op` | Direction | Purpose |
|---|---|---|
| `hello` | → | protocol version, observation format, token |
| `welcome` | ← | tick rate, build id, observation schema, current seed, `bot_ai` — what the server's bots decide with, `legacy` or `htn` ([`HTN_BOTS.md`](HTN_BOTS.md) §8, D5; added in H6, and absent from a server that predates it, whose bots were legacy) — `bot_kits`, what the server's ground bots carry besides their primary, `default` or `role` ([`LOADOUT.md`](LOADOUT.md) §8; `role` only under `htn`; absent from a server that predates it, whose bots carried the default kit) — `unit_autonomy`, what the strategist side's new units start with, `on` or `off` ([`TACTICS.md`](TACTICS.md) §5.9; absent from a server that predates it, whose units had no tactics: off) — `unit_pacing`, whether those units pace their fire, `on` or `off` ([`ENGAGEMENT.md`](ENGAGEMENT.md) §5; absent from a server that predates E0, whose units did not: off) — and `map`, the map the round is played on: `{ "id", "name", "hash" }`, the id the catalog's (empty for a data map that is not bundled), the hash a data map's SHA-256 and `null` for a scene map ([`LEVEL_EDITOR.md`](LEVEL_EDITOR.md) §9.6; absent from a server that predates it, which played the greybox). `GdpyrConnection.MapId`, `MapName` and `MapHash` and `gdpyr_env`'s `map` read it. The observation does not change with the map: positions still scale by 256 m, and the passability plane is still probed by rays |
| `config` | → | `mode` (realtime/stepped), `step_timeout_ms`, feature planes on/off |
| `list_seats` | → ← | every roster slot: peer id, team, controller (human/bot/agent), alive |
| `list_units` | → ← | a strategist seat's army, in the order its observation carries it, **with the ids an order names** (§7.5) |
| `list_squads` | → ← | the side's eight squads for a strategist seat this session holds ([`SQUADS.md`](SQUADS.md) §9, SQ7): per squad, `squad` (1–8), `owner` (its peer, 0 for nobody), `members` and `detached` (unit ids), `command` (`none`, `move`, `attack`, `patrol`, `defend`, `take` or `assault`), `phase` (`none`, `gathering`, `striking`, `holding`, `done`), `seconds` since the command, `staging` and `target` (`[x, z]`, `null` without one), `target_owner`, and `foreign`, the orders from anybody but the owner to its attached members since the command. Answered as `op` `squads`; a ground seat is refused (`wrong_policy`) |
| `list_production` | → ← | the side's standing production for a strategist seat this session holds ([`SQUADS.md`](SQUADS.md) §4, §9): `paused`, `reserve`, and each rule — `rule`, its site as a command names it (`barracks`, or `slot` for a training structure), `tier`, `every` [s], `squad` (1–8, 0 for none), `status` (`pending`, `queued`, `waiting_entry`, `waiting_queue`, `waiting_field`, `waiting_points`, `held_back`, `paused`, `refused`), `next_tick`, `next_seconds` and `setter`. Answered as `op` `production` |
| `attach` | → ← | claim a seat by team + policy kind (+ optional `peer_id`, `step_mul`, and for a ground seat a `kit` it is equipped with and starts every episode in, [`LOADOUT.md`](LOADOUT.md) §9). `policy: "strategist"` implies the team |
| `detach` | → | release a seat back to its bot |
| `act` | → | one action for one seat, for one tick |
| `observe` | → ← | the current observation for one seat |
| `step` | → ← | stepped mode: advance N ticks, return each attached seat's observation |
| `reset` | → ← | end the round now and start a fresh one. The `seed` labels the episode and is echoed on `round_start`; it does not determine it (§3.1). Every attached ground seat respawns in the kit it was attached with (§2). `strategist_points`, 0 or more, is the strategist's balance when the round it starts begins, in place of the game mode's, and is echoed; the next round without one starts as the game mode says ([`SQUADS.md`](SQUADS.md) SQ7; a scenario's `strategist_points`, §9.1). Scenarios are M7 |
| `spawn` | → ← | place one of this session's seats, or a unit, where a scenario asked for it (§9.1). M7. A strategist unit may start in a squad, `"squad": 1`–`8`, joined as `"seat"`, a strategist seat this session holds, who owns the squad from then unless somebody already did; refused `not_attached` for any other seat and `not_joined` for a unit that cannot be in one, an aircraft ([`SQUADS.md`](SQUADS.md) §9). A crew vehicle too, free and outside the kiosk's cap — `{"op":"spawn","vehicle":"4x4","at":[x,y,z],"yaw":0,"health":600}`, answered with its slot — and a seat placement may sit in one, `"vehicle_seat":{"vehicle":0,"role":"gunner"}`, seated by the server directly ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11, GV7) |
| `loadout` | → ← | a kit for one of this session's ground seats: `{"op":"loadout","seat":3,"kit":{"primary":"launcher","magazines":3,"grenades":2,"armour":"medium"},"when":"locker"}`. `locker` (the default) takes it at the weapon locker the seat stands at, through the one validator a person's request and a bot's go through; `spawn` keeps it for the next spawn. The answer is `"applied": true`, or `false` with `refusal` — `dead`, `not_at_locker`, `mounted`, `carrying`, `invalid`, `too_soon` ([`LOADOUT.md`](LOADOUT.md) §5.3, §6.2) — which is an answer, not an error; a kit of the wrong shape is `bad_request`, one that breaks a loadout rule `invalid`, as for `spawn`. **The kit's v2 form** ([`LOADOUT_V2.md`](LOADOUT_V2.md) §9, since LR3) is accepted beside the old one: `"kit":{"build":{"platform":"rifle","receiver":"308","barrel":"marksman","stock":"standard","optic":"sniper","magazine":"standard","mode":"semi"},"armour":"medium","rig":["primary","primary","primary","primary","pistol","pistol","grenade",null,null,null]}` — a pump takes `tube` for `optic` and `magazine`; what is left out is the default kit's. `armour` is a layer's name, `light`, `medium` or `heavy`, in either form ([`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §6); the pieces object written before the layers, `{"helmet":"standard","vest":"medium","modules":["neck"]}`, still reads, and is refused as `invalid` unless it is exactly one layer's pieces. A name that is no layer's, `"none"` included, is `invalid` in the old form and `bad_request` in the v2 form. A v2 kit that breaks a rule is refused with the validator's own code, `bad_build`, `rig_full` or `invalid` (LR-D21), at the locker as an answer and elsewhere as the error. The old form is worn as the builds its primaries' jobs went to: the rifle the default build, `dmr` the marksman build, `launcher` the HESH pump, in the armour layer it names, with two pistol magazines. Every answer that echoes a kit gives `kit` in the old form and, additively, `kit_v2` in the new |
| `vehicle` | → ← | a crew vehicle asked for at the vehicle kiosk by one of this session's ground seats: `{"op":"vehicle","seat":3,"kind":"4x4"}`, through the validator a person's panel goes through (`KioskRules.Check`), paced the same way, and a `vehicle_requested` event either way. The answer's `taken` says whether it went on its pad — then `vehicle` is its slot — and `answer` is `taken` or the refusal's code (`not_at_kiosk`, `out`, `not_ready`, …): an answer, not an error ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11, GV7) |
| `list_vehicles` | → ← | every crew vehicle — `slot`, `type`, `x`, `y`, `z`, `yaw`, `health`, `speed`, `destroyed`, `airborne`, `from_kiosk`, and its `seats`' `role` and `peer` — as the vehicle record carries them, and each kind's line at the kiosk (`ready`, `out`, `counting` with `seconds_left`, `disabled`). Named for a strategist seat this session holds, only what its side sees, unless the server is omniscient; with no seat, every one, the control plane's view as `state_hash`'s is (GV7) |
| `events` | → ← | every event since a tick (§8) |
| `state_hash` | → ← | a hash of the tick's simulation state, for §3's divergence measurement |
| `quit` | → | close the session; every seat it holds reverts to a bot |

### 7.2 Ground action

The action **is** an `InputFrame`. In binary that is literally the twelve bytes
`Scripts/Sim/InputFrame.cs` defines, prefixed by a seat id, a flag word and two reserved bytes —
**twenty bytes, not the sixteen sketched here**, because a seat is named by its peer id and
`BotRoster` draws those from the top of the positive `int` range so they cannot collide with a Godot
client's. A seat id folded into sixteen bits addresses somebody else's character, or nobody's. In
JSON:

```json
{"op":"act","seat":3,"tick":51204,
 "action":{"move":[0.0,-1.0],"look":{"dyaw":-0.031,"dpitch":0.004},
           "buttons":["sprint","fire"]}}
```

`look` accepts either `{"yaw","pitch"}` absolute — what the wire format carries, and what a replay
needs — or `{"dyaw","dpitch"}` deltas, which is the parameterization a policy should be learning in.
Deltas are **clamped server-side** to the attached seat's turn-rate ceiling.

The button names are the ones `welcome` publishes: `jump`, `crouch`, `sprint`, `fire`, `ads`,
`reload`, `use`, `melee`, `weapon1`–`weapon3`, and since hand grenades `grenade` (bit 11), which
throws one on the press ([`NETCODE.md`](NETCODE.md) §10.9) — as many as the rig carries, at most
four (LOADOUT_V2 LR-D11), refilled by a respawn and by the locker's resupply; one a second. Held, it
is one throw, as a held trigger on a semi-automatic weapon is one shot. The observation counts them:
`kit.grenades` in the vector, over four since obs-5, and `self.grenades` among the extras (§6.1). Since the
control-point perks, `drone` (bit 12) launches an FPV drone on the press while the ground force
holds a drone node and has one built ([`CONTROL_POINTS.md`](CONTROL_POINTS.md) §4); the seat's body
then stands still, its look angles steer the drone and `fire` sets it off. The observation does not
carry the drone yet: a policy learns of one from the `kill` and `damage` events, whose `weapon` is
13. Since loadout v2's LR4, `fire_mode` (bit 13) moves a rifle build's selector between semi and
auto on the press ([`LOADOUT_V2.md`](LOADOUT_V2.md) LR-D26); a pump, the pistol and the hammer
ignore it.

**A crew vehicle is driven with the same frame** ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11).
`use` beside a hull, carrying no gun or can, gets in at the free seat whose door is nearest; seated,
a tap of `use` — pressed then released inside 30 ticks — gets out, and a hold moves to the next free
seat.
At a 4x4's wheel `move` is throttle and steering, `jump` the handbrake; at a helicopter's controls
`move` flies it along and across its heading, `jump` and `crouch` climb and descend, and the look's
yaw is the heading it turns to. At the gun `fire` and `reload` work the 4x4's gun; in the bed or on
a helicopter's outer seats `fire`, `ads`, `reload`, `weapon2` and `weapon3` are the seat's own pistol
and primary, and
`fire` does nothing outside the seat's arc. `grenade`, `drone`, `melee` and `weapon1`, the hammer,
do nothing in any seat. The kiosk's request is not a button but the `vehicle` op (§7.1).

### 7.3 The fairness ceilings are on by default

An agent that snap-aims across 180° in one tick and fires at the exact instant its crosshair
crosses a head is not playing the game a person plays, and a playtest against it measures nothing.
Every attached seat carries the same ceilings a bot does, from `BotTraits`:

| Ceiling | Default | Source |
|---|---|---|
| Turn rate | 4.5 rad/s | `BotTraits.Default.TurnRateRadians` — about half a mouse |
| Commands per second (strategist) | 8 | new; an APM cap, and a bound on server cost |
| Fire rate, reload, spread | weapon's own | already enforced by `WeaponSim`; no new work |

`--agent-unbounded` lifts the first two, is recorded in the trace exactly as `--agent-omniscient`
is, and is for research runs rather than for playtests. **The ceilings are enforced on the server**,
by clamping the submitted frame, not by trusting the client to have clamped it — the same posture
`NETCODE.md` §1 takes towards every other byte a client chooses.

### 7.4 Strategist action

A list of commands, applied in order, rate-limited by §7.3:

```json
{"op":"act","seat":7,"tick":51204,"action":{"commands":[
  {"cmd":"build","barracks":1,"tier":0},
  {"cmd":"order","kind":"attack","units":[12,13,14],"target":[42.0,-8.5],"target_owner":0},
  {"cmd":"rally","barracks":1,"target":[30.0,-2.0]}
]}}
```

`cmd` is one of `order` (kind: move/attack/patrol/defend/stop/strike), `build`, `cancel`, `rally`, `noop`
and `construct`. An order of kind `strike` is given only to the units it names that carry a charge —
the scout drone — and the rest keep the order they had ([`OUTPOST.md`](OUTPOST.md) §3.3). `construct` sends builders to put a structure up ([`NETCODE.md`](NETCODE.md) §10.5)
and lands in the same `UnitManager.ServerConstruct` a human strategist's `ClientConstruct` does, so it
is charged, placed and refused by the same rules:

```json
{"cmd":"construct","units":[31],"structure":"pillbox","target":[-24.0,-94.0],"yaw":3.14}
```

`structure` is one of the names `welcome` publishes under `strategist_action.structures` —
`pillbox`, `sandbag_wall`, `sniper_tower`, `outpost` — or its index; `yaw` is the way its front faces, in
radians, and the server finds the ground under `target` itself.

`build`, `cancel` and `rally` with a `slot` mean the finished sniper tower, pillbox or outpost in that
structure slot instead of a barracks ([`NETCODE.md`](NETCODE.md) §10.8): a sniper tower trains
snipers and a pillbox heavy gunners, so `tier` is ignored there; an outpost trains two, and `tier`
says which — 8 a scout drone, 9 an operative — and anything else is refused
([`OUTPOST.md`](OUTPOST.md) §2). They land in `UnitManager.ServerTrain`,
`ServerCancelTrain` and `ServerSetTrainingRally`, the same checks a human strategist's
`ClientTrain` gets. A slot is the number `structure_placed` reported. A `build` at a barracks asking
for one of the four (`tier` 5, 6, 8 or 9) is refused: none comes out of a barracks.

```json
{"cmd":"build","slot":3}
```
Unit ids that the seat does not own are rejected by `ApplyOrder` exactly as a client's would be,
and the rejection is counted in `UnitManager.RejectedOrders` — so a policy emitting garbage shows
up on the debug HUD rather than silently doing nothing. An id of a unit that has died, got into a
vehicle or been freed since the observation is skipped without counting
([`NETCODE.md`](NETCODE.md) §6.3).

`embark` and `unload` put units into a vehicle and let them out ([`VEHICLES.md`](VEHICLES.md) §10),
through `UnitManager.ServerEmbark` and `ServerUnload` — the checks a human strategist's right-click
and `U` get:

```json
{"cmd":"embark","units":[12,13,14,15,16],"vehicle":31}
{"cmd":"unload","units":[31]}
```

An embark sends the units that can ride — anything on foot — walking to the vehicle, nearest first,
until its seats are full (the technical has four, the dropship eight); the rest stop where they are,
and the vehicle holds until its boarders are aboard, keeping an `order` given to it meanwhile for
then. An unload's `units` are vehicles; each with anybody aboard stops and lets them out round it. A
dropship in the air comes down where it is for either, and takes nobody in or lets nobody out until
it has landed (`dropship_landed`, §8). They are commands
rather than order kinds on purpose: `OrderFromName` turns a kind it does not know into a move, so
`"kind":"embark"` sent to an older server would march the units to the origin, whereas a `cmd` it
does not know is skipped.

`autonomy` and `autonomy_default` set micro-autonomy ([`TACTICS.md`](TACTICS.md) §5.9): whether
units use tactics on their own, per unit, and what the side's new units start with. They go through
`UnitManager.ServerSetAutonomy` and `ServerAutonomyDefault`, the checks a person's selection card
gets — a strategist seat, the side's own units, a mode that exists — and a rejection is counted in
`RejectedOrders` as an order's is:

```json
{"cmd":"autonomy","units":[12,13],"mode":"on"}
{"cmd":"autonomy_default","mode":"off"}
```

A `mode` other than `on` or `off` skips the command, as an unknown `cmd` is skipped. The setting
is a fact the unit's planner observes; it changes nothing under `--bot-ai legacy`, which plans
nothing. A new round starts from the server's default again (`--unit-autonomy`, else the game
mode's — on since TACTICS.md T8), whatever the last round set. The strategist observation carries
each unit's mode from `gdpyr-agent-obs-3`: the last float of its record, `autonomy` (§6.2).

**Standing production and squads** ([`SQUADS.md`](SQUADS.md) §4–§6, §9; SQ7) are six more commands,
appended, each landing in the `Server*` wrapper of the person's request with its checks, and each
counted against the APM cap:

```json
{"cmd":"production","barracks":0,"tier":0,"every":10,"squad":2}
{"cmd":"production","slot":3,"tier":5,"every":0}
{"cmd":"production_paused","paused":true}
{"cmd":"production_reserve","points":400}
{"cmd":"squad","squad":2,"mode":"set","units":[12,13,14,15]}
{"cmd":"disband","squad":2}
{"cmd":"squad_order","squads":[2,3],"kind":"take","target":[0.0,-35.0]}
{"cmd":"squad_order","squads":[4],"kind":"assault","target":[10.0,30.0],"target_owner":3,"staging":[0.0,-20.0]}
```

- `production` sets a standing rule at a barracks, or with `slot` a training structure (§4.1):
  `tier` every `every` seconds, its units to `squad` (1–8, 0 for none); `every` 0 removes it, and a
  missing `every` is refused as malformed. `ServerSetProduction`, the card's checks.
- `production_paused` takes a `paused` of `true` or `false`, and is skipped without one;
  `production_reserve` takes the `points` below which rules may not spend. `ServerProductionPaused`
  and `ServerProductionReserve`.
- `squad` sets squad `squad` (1–8) to `units`, or adds or removes them, by `mode` (`set`, `add` or
  `remove`); `disband` empties it and drops its command. `ServerSquadMembers` and
  `ServerDisbandSquad`.
- `squad_order` gives `squads` (an array of 1–8, or one number) a command: `kind` `move`, `attack`,
  `patrol`, `defend`, `stop`, `take` or `assault`, at `target` `[x, z]`, naming the contact an
  attack or an assault is on in `target_owner`, and for a Take or an Assault, where it gathers in
  `staging`, placed as a person's Shift+right-click places it; without one the server computes it
  (§6.4). A squad number outside 1–8 names no squad, which the server refuses and counts.
  `ServerSquadCommand`.

A `mode` or a `kind` the server does not know skips the command, as an unknown `cmd` does, rather
than being read as something else. `welcome`'s `strategist_action` names them: `squad_orders` (a
kind's number is its index plus one, `SquadCommandKind`), `squad_modes`, `squad_phases` (the
numbers a `squad_command` record carries), and `squads`, 8. The rules and the squads are
control-plane state, read with `list_production` and `list_squads` (§7.1) rather than carried in the
observation, which does not change.

**Shipped**, with the two parity wrappers the sketch named — `ServerCancelBuild(peerId, index)` and
`ServerSetRally(peerId, index, point)` — plus three things worth writing down:

- **A command list is consumed, not held.** §5.3 says a held action is held *exactly*, and that is
  right for an `InputFrame`: a fire button held for four ticks produces the button edges a person
  holding it would. Holding a command list for `step_mul` 30 would instead put the same unit on the
  same queue thirty times. So a ground action repeats and a command list runs once; the *lease* is
  what the two share, and a strategist that stops deciding falls back to `BotStrategist` on the same
  line a ground seat falls back to `BotPilot` (§2.1).
- **The APM cap is spent when the tick runs the list, not when the socket carries it**, because it
  is a bound on what the game does rather than on what the wire delivers. Commands past the budget
  are dropped for that decision and counted in `AgentCommandBudget.Refused`.
- **Parsing is total and forgiving in one direction only.** A `cmd` the schema does not name is
  skipped, the way an unknown button name is — a policy built against a newer schema must degrade,
  not disconnect. Everything that *is* named goes through the ownership checks a person's RPC gets.

An attached strategist seat takes `BotStrategist`'s place in `BotDirector.ServerTick`, which is the
strategist half of the one branch this API adds to the game (§2).

### 7.5 `list_units`: the join between the observation and an order

The strategist vector carries a unit's tier, position, health and order and **no id** (§6.2) — an id
is not a number a policy has any use for as an input, and putting one in the tensor would invite a
policy to learn it. An `order` command, however, names ids (§7.4). Something has to join the two,
and this is it:

```json
→ {"op":"list_units","seat":7}
← {"op":"units","seat":7,"units":[
    {"id":12,"tier":0,"alive":true,"x":-41.5,"z":8.25,"health":1.0,"order":7,
     "riding_in":31,"seats":0,"aboard":0,"y":0.5,"squad":2},
    {"id":13,"tier":2,"alive":false,"x":12.0,"z":-3.5,"health":0.0,"order":0,
     "riding_in":0,"seats":0,"aboard":0,"y":0.5,"squad":0},
    {"id":31,"tier":1,"alive":true,"x":-41.5,"z":8.25,"health":0.8,"order":1,
     "riding_in":0,"seats":4,"aboard":1,"y":0.5,"squad":0}]}
```

- **Entry *i* is slot *i* of the observation's unit block.** Both walk `UnitManager` in registry
  order and filter on the same team, so "the unit in slot 3" and "unit id 13" are the same unit
  within one decision, and a policy can select by what it sees and command by what it names.
- **A corpse is carried until the reaper takes it**, flagged `alive: false`, for the same reason the
  observation carries one: a policy that saw a unit vanish a tick before its `unit_lost` would have
  to infer the loss from a hole in a tensor.
- **It is bounded by ownership, not by sight, and that costs the fog nothing.** Every unit on the
  field belongs to the strategist, so this is a seat reading its own army — what a human
  strategist's client already draws. A ground seat asking is refused (`wrong_policy`): it sees units
  through `GroundSensor` or not at all.
- **Positions are metres**, not the normalized floats of the observation, because a command's target
  is in metres. `y` is the height, which an aircraft makes worth carrying.
- **Who rides in what** ([`VEHICLES.md`](VEHICLES.md) §10): `riding_in` is the vehicle a unit is in, 0
  on foot, and a passenger is listed at its vehicle's position; `seats` is how many a vehicle carries
  (0 for anything that carries nobody) and `aboard` how many it carries now. A passenger can be
  ordered nowhere until it is out — an order naming it skips it — and the reference action space
  leaves it out of every group.
- **Which squad** ([`SQUADS.md`](SQUADS.md) §9): `squad` is the one the unit is in, 1–8 as on
  screen, 0 for none; absent from a server that predates squads. The squads themselves are
  `list_squads` (§7.1).

The alternative considered and rejected was a client-side roster built from `unit_built` and
`unit_lost`. It drifts — the events fire at build and at death, the observation carries a corpse
until the reaper takes it, and the two disagree for exactly as long as it takes to notice nothing
was wrong. One round trip at a strategist's 2 Hz is not worth a class of silent bug.

---

## 8. Events

The API emits events rather than rewards. **No reward function lives in the game**: what a trainer
values is the trainer's business, and baking one in would be a gameplay claim disguised as
plumbing. What the game owes is the raw record, because otherwise every trainer re-derives kills
from position deltas and gets it slightly wrong.

```json
{"kind":"kill","tick":51204,"attacker":2147483641,"victim":3,"weapon":2,"distance":63.4,"rounds_fired":47}
```

| Event | Fields beyond `tick` |
|---|---|
| `round_start` / `round_end` | seed, outcome, duration, the whole `RoundSummary` |
| `kill` / `death` | attacker, victim, weapon, distance, rounds_fired — the rounds a player victim's large slot fired in the life the kill ended, a locker's kit included; −1 for a unit or a structure ([`LOADOUT.md`](LOADOUT.md) L0) |
| `kit` | peer, primary (its catalog id; −1 for none), armour (the armour layer, its vest's tier: 1 light, 2 medium, 3 heavy — [`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §2), magazines, grenades — a player took a kit at a weapon locker: a person's request, a bot's locker run, or a policy's `loadout` op ([`LOADOUT.md`](LOADOUT.md) §5.3). A kit kept for the next spawn is not one |
| `resupply` | peer, rounds, grenades, armour, since_hurt, pistol — a weapon locker's resupply gave a player within a metre of it something on this tick, per rig item ([`LOADOUT_V2.md`](LOADOUT_V2.md) §5.3): a primary magazine's or shell carrier's rounds every half second, a drum's every second (to the reserve, not the magazine), a pistol magazine's rounds every half second (`pistol`), a grenade every second, armour points at 30 a second into the pieces vest first, then helmet, neck, groin, arms and legs — or several at once, never past the kit; `since_hurt` is the ticks since anything last hurt the player, −1 for never this life, and is never under 180 — the three seconds after a hit, in which nothing is given ([`LOADOUT.md`](LOADOUT.md) L-D7, §5.4). At most a record every tenth of a second per player, and none once the kit is full |
| `damage` | attacker, victim, weapon, amount, remaining, absorbed, region, penetration — `amount` is the health lost, `absorbed` what the armour piece over the region a player victim was hit on took on top of it ([`LOADOUT.md`](LOADOUT.md) §4.3, [`LOADOUT_V2.md`](LOADOUT_V2.md) §4.2); 0 with no piece there, and for a unit or a structure. `region` is where a player was hit — 0 head, 1 neck, 2 torso, 3 arms, 4 groin, 5 legs; a swing and a blast are the torso — and −1 for a unit or a structure; `amount + absorbed` is the round's damage times the region's multiplier (head 2.15, neck 1.5). `penetration` is the round's (LR-D9: 9 mm and buckshot 0, 5.56 1.0, .300 1.5, .308 3.0, .50 5.0), 0 for a unit or a structure. With `fire_taken` and `unit_fire`, the only kinds with seven and eight fields; `squad_command` alone has nine |
| `unit_built` / `unit_lost` | unit id, tier, barracks, position — a unit a sniper tower or pillbox trained has `barracks` = −(slot + 1) ([`NETCODE.md`](NETCODE.md) §10.8) |
| `node_captured` | node, owner, claimant — `claimant` is the side that held it before, `NodeHolder` numbered: 0 neutral, 1 ground force, 2 strategist; x, z |
| `seat_attached` / `seat_released` | seat, policy, and `step_mul` or a reason |
| `structure_placed` | structure (its slot), type, builders sent, x, z |
| `structure_built` / `structure_lost` | structure, type, x, z; and for a loss, the killer |
| `squad_task` | strategist (its peer id), squad (the commander's slot), goal, x, z — a computer strategist's commander squad took a new goal. `--bot-ai htn` only (H6) |
| `contact_spotted` | peer, observer, first, x, z — the strategist side's fog picked up a ground-force player it did not have in sight at the refresh before. Either bot AI (H6) |
| `node_contested` | node, owner, contested, ticks — a node's contest (both sides inside its radius) started (`contested` 1) or ended (0, with `ticks` it lasted). Either bot AI (H6) |
| `unit_embarked` / `unit_disembarked` | unit, vehicle, tier (the passenger's), x, z — a unit got into a vehicle (at the vehicle) or out of one (where it got out): an unload, or thrown out alive from a wreck ([`VEHICLES.md`](VEHICLES.md) §10) |
| `dropship_landed` | unit, aboard, x, z — a dropship touched down, with how many were aboard ([`VEHICLES.md`](VEHICLES.md) §8.2) |
| `unit_task` | unit, tier, goal, x, z — a unit started one of the tactics of [`TACTICS.md`](TACTICS.md) §5, by its `UnitGoal` number, a protocol constant from here on: 18 take cover from fire, 19 return fire, 20 throw a grenade at an enemy hidden behind cover, a marksman's 21 to its hide spot, 22 pop out, 23 fire from a peek, 24 duck, 25 relocate (§5.3), a heavy gunner's 26 suppress a place and 27 fill its belt (§5.2), and its part in its squad's drill (§5.5): 28 to ground, 29 to a fire position, 30 bound, 31 hold and 32 rush; and 33 escort an exposed builder (§5.10); where it was when it started. Only a unit whose micro-autonomy is on, under `--bot-ai htn` — except goal 5, wait for the squad: a member of a Take or an Assault that has reached its staging point and waits there for the rest while the squad gathers ([`SQUADS.md`](SQUADS.md) §6.2), whatever its micro-autonomy (SQ7) |
| `squad_drill` | squad (its board slot), phase, elements, x, z — a board squad's drill changed phase ([`TACTICS.md`](TACTICS.md) §5.5), by its `DrillPhase` number, a protocol constant: 1 approach, 2 hold the point, 3 go to ground, 4 set the base, 5 bound, 6 grenades, 7 rush, and 0 when the squad stops drilling; how many of its units take part; its threat point, else where its order goes. Only a squad of two units or more whose micro-autonomy is on, under an attack or a move onto a node, under `--bot-ai htn` |
| `grenade_thrown` | thrower (owner id), tier (its catalog id; −1 for a player), hidden (1 when a unit threw at something hidden from it — behind a wall with only its head showing, out of sight where a gunner is still firing, or, under micro-autonomy, an enemy the side knows is crouched behind cover — 0 when it could see it, −1 for a player, whose aim is its own), x, z (where the thrower stood) — a hand grenade left somebody's hand ([`NETCODE.md`](NETCODE.md) §10.9, [`TACTICS.md`](TACTICS.md) §5.4). Either bot AI |
| `vehicle_requested` | peer, type, refusal — a crew vehicle asked for at the vehicle kiosk and the answer, `KioskRefusal`'s number, 0 for taken ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11): a person's panel or console, or a policy's `vehicle` op, every one through `KioskRules.Check` |
| `vehicle_spawned` | vehicle, type, peer, x, z — a crew vehicle put on the field: `vehicle` its slot, 0–3, as the vehicle record names it; `type` its `CrewVehicleKind`, 0 the 4x4 and 1 the helicopter (`kind` is every record's own); `peer` who asked for it, 0 for nobody |
| `vehicle_entered` / `vehicle_exited` | peer, vehicle, seat — `seat` its `SeatRole`: 0 the controls, 1 the gun, 2 a passenger's; and for an exit, x and z where they were put down. An exit is any way out: a tap of E, thrown out of a wreck, or put down where they sat — dead, leaving, or the vehicle taken away |
| `vehicle_damaged` | attacker, vehicle, weapon, dealt, health — what a crew vehicle's hull took after its armour ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) GV-D9), and what it has left. A hit its armour took all of is no record |
| `vehicle_destroyed` | attacker, vehicle, weapon, x, z — a crew vehicle destroyed: its crew's `vehicle_exited` come first on the same tick, each dealt 50 as an explosive in the attacker's name (a `damage`), or killed outright from a helicopter more than 4 m up |
| `vehicle_rammed` | vehicle, unit, killer, speed, x, z — a crew vehicle ran one of the strategist's units on foot over at `speed` m/s or more where it touched, towards the unit ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) GV-D17); `killer` the peer credited, 0 for nobody. The unit's `damage`, `kill` and `unit_lost` name weapon 15, the ram |
| `unit_strike` | unit, end, killed, x, z — a scout drone went off on the strategist's `strike` ([`OUTPOST.md`](OUTPOST.md) §3.3): `end` 1 it reached its aim, 2 an enemy came within 2 m, 3 it flew into something, 4 its eight seconds ran out; `killed` 1 when a player died of it. Its `unit_lost` follows, in its own name |
| `operative` | unit, phase, act, x, z — an operative moving on its quarry ([`OUTPOST.md`](OUTPOST.md) §4.2): `phase` 1 bound, 2 hold, 3 smoke, 4 dash, 5 close; `act` 0 went into the phase, 1 threw smoke, 2 stabbed, 3 stabbed and killed |
| `covering_fire` | unit, tier, x, z — a rifleman, tank or heavy gunner took up an operative's call for covering fire, and the point it fires at ([`OUTPOST.md`](OUTPOST.md) §4.5) |
| `fire_taken` | peer, hits, near_misses, seen_to_hit, seen_to_round, most_lines, rounds_at, life — one ground player's life under the strategist's unit fire so far ([`ENGAGEMENT.md`](ENGAGEMENT.md) §5 E0), cumulative: unit rounds that struck them, that passed within the near-miss reach of their capsule and did not (`NearMiss`, counted for every ground player, not only bots that perceive fire), and that units fired with them as their target; the most units that had them as their target on any one tick; the seconds from the first tick a unit had them as its target, or the first round or hit if earlier, to the first hit and to the first round, −1 for none; and `life`, the tick the life's first count came on, which with `peer` names the life. Sent when something changed, at most every quarter second, and at once when the player dies; the last record of a `(peer, life)` is its total. `--bot-ai htn` only, either `--unit-pacing` |
| `grenade_volley` | peer, grenades, x, z — a unit's grenade came to rest within 6 m of a living ground player, and `grenades` of them, this one included, have within the last 2 s: one record for each grenade from the second on, at the point it came to rest. Smoke is not counted. Under `--unit-pacing on` a unit's grenades are rationed ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.6, E3), and `pacing_grenade_rationing` claims `events.grenade_volley.count == 0`. `--bot-ai htn` only |
| `squad_spacing` | squad (its board slot), members, largest_group, nearest, engaged, first — how a board squad stands while any of its members on foot is engaging: its members on the field, the largest group of them within 5 m of each other by single linkage (a member within 5 m of any member of a group is in it, measured flat), the mean distance from each engaging member to its nearest squad-mate (−1 with none engaging or one member), and how many engage. `first` is 1 on the squad's first engaging tick, its first contact, and the record comes every second after that while any member engages; a slot the board reuses is a new squad. `--bot-ai htn` only |
| `unit_fire` | unit, tier, rounds_fired, trigger_seconds, engaged_seconds, crouched_seconds, end, cover_seconds — one unit's rounds fired this life, and the seconds it had the trigger to pull by the rule before ENGAGEMENT.md (a target, engaging, standing, rounds carried), so its rate is the one over the other; the seconds it was engaging on the field, and of those, the seconds it was crouched and the seconds it stood in a cover spot that still hid it from the fight or the fire (its plan's `Cover` or `FireCover` fact, `In`); `end` 0 while it lives, 1 on the record sent on the tick it dies, 2 if it died dry — no rounds and not reloading. Sent when it changed, at most every second. `--bot-ai htn` only |
| `ammo_trip` | unit, tier, rounds, x, z — a unit's plan set off for resupply for its rounds alone: its health at or above the fraction that ends a trip for health (`ResupplyDoneFraction`) and its rounds short of full. `--bot-ai htn` only |
| `fire_felt` | unit, tier, fire, delay, x, z — a unit's plan first felt a window of fire ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.6, E1): `fire` the worst in the window by then, 1 a near miss and 2 a hit; `delay` the seconds since the window's first round; where the unit stood. Under `--unit-pacing on` the delay is the unit's seeded reaction, 0.15–0.6 s for a rifleman or a gunner, so units near-missed by one round feel it on different ticks; off, the plan feels it on its next tick (0.017 s in `pacing_reaction_to_fire`). Once a window per unit. `--bot-ai htn` only |
| `hit_token` | unit, tier, peer, holders, meters, waited, act — a unit took a hit token on a player (`act` 1), gave one up (0), or hit them with a bullet while it held none (2) ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.2, E2): its rounds may hit a player while it holds a token on them, a unit without one aims on the miss ring beside them, and fire at a place is turned off every ground player whose token the unit does not hold, so `events.hit_token[act=2].count == 0` is the scheme's claim. `peer` is the player; `holders` how many units hold a token on that player after it, counted off the units, so `events.hit_token.holders.max <= 2` bounds them; `meters` how far the unit is from the player, -1 for a token given up; `waited` the seconds since it noticed the player or last gave a token on them up, for a token taken. A unit that dies holding one says nothing more: its `unit_lost` ends it. Act 2 counts a hit within 10 ticks of giving the token up as the holder's. Under `--unit-pacing on` and `--bot-ai htn` only |
| `drill_cover` | squad, serial, holders, fired, over, covering — a board squad's drill finished a stretch of covering fire under one bound serial: a bound, then the grenades or the rush under the same serial ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.6, E4). `holders` is how many members held in it, `fired` how many of them fired a round while holding (from the decision each was first seen holding), `over` how many of those were beyond half the holders rounded up (0 when at most that many fired), `covering` how many it told to cover. Under `--unit-pacing on` half the holders, by their order and their half's bound count, rest each bound — down, firing at nothing beyond 10 m — so `events.drill_cover.over.max == 0` is the claim; off, every holder covers. A stretch still open when the round ends is not sent. `--bot-ai htn` only |
| `cover_rhythm` | unit, tier, left_down, rhythm_seconds, crouched_seconds — how one unit has kept the cover rhythm this life ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.3, E6): the seconds it was engaging, on the field, in a spot behind a low wall under `HoldCover`, `HoldPointCover`, `ReturnFire`, `DrillHold` or `DrillFirePosition`, its micro-autonomy on; of those the seconds it was crouched; and `left_down`, how many times its plan left its task on a tick it was down in a discipline pause, the player it last fired at still alive. Cumulative, sent with its `unit_fire` once it has kept the rhythm. A reader takes the last record of each unit. Under `--unit-pacing on`, `--bot-ai htn` only |
| `unit_dry` | unit, tier, full, rounds_fired, x, z — a unit has run dry ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.4, E7): no rounds left and none coming from a reload. The rounds it carries full — its paced load under `--unit-pacing on` — and the rounds it had fired this life by then, so a unit never filled shows its load; and where it was. Once a run dry; filled, it can run dry again. `--bot-ai htn` only |
| `squad_refill` | strategist, squad, members, dry, share — the commander has sent a squad back to fill up (`squad_task` goal 7, E7): its members on the field, how many of them are dry, and its strength over its strength at formation, in which a dry unit counts a quarter of itself under `--unit-pacing on` (`ForceRatio.DryStrengthShare`). `--bot-ai htn` only |
| `ground_suppressed` | peer, suppressed_seconds, ducking_seconds, life — a ground bot's life under the units' fire ([`ENGAGEMENT.md`](ENGAGEMENT.md) §5, E8): over the life so far, the seconds its plan held `GroundFact.Suppressed` ([`TACTICS.md`](TACTICS.md) §5.7), and of those the seconds it was ducking behind its wall (`Intent.Duck`); `life` as `fire_taken`'s. Counted only on a life that unit fire has opened; sent with that life's `fire_taken` once it has been suppressed, under either setting. `--bot-ai htn` only |
| `squad_command` | peer, squad, command, x, z, seconds, phase, members, foreign — a person's or a policy's squad ([`SQUADS.md`](SQUADS.md) §5, §6, §9): a squad command was given (a plain order has `phase` 0), its Take or Assault changed phase, or an order from anybody but its owner reached one of its attached members. `peer` is the owner, whose command it is; `squad` 1–8; `command` the `SquadCommandKind` by number, 1 move, 2 attack, 3 patrol, 4 defend, 5 stop, 6 take, 7 assault (not `kind`, which every record has); x, z where it points, the staging point while a Take or an Assault gathers and its target after; `seconds` since the command was given, so "it struck within 30 s" is a claim on the `striking` record's; `phase` the `RosterPhase` by number, 0 none, 1 gathering, 2 striking, 3 holding, 4 done; `members` the squad's members then; `foreign` the orders from anybody else to its attached members since the command. A stop is one record with phase 0. Either bot AI, though only `--bot-ai htn` gathers |
| `production_rule` | peer, site, tier, interval, squad, act — a standing production rule ([`SQUADS.md`](SQUADS.md) §4, §9): `act` 0 it was set where there was none, 1 changed (its interval or its squad), 2 removed — asked to, its site lost, or its setter gone with nobody to hand it to — and 3 it put its unit on the queue. `peer` is who it acts as (the one who removed it, for a removal asked for); `site` a barracks' index or a training structure's −(slot + 1), as `unit_built`'s `barracks`; `tier` the unit by catalog id (not `kind`); `interval` in seconds; `squad` 1–8, 0 for none. So `events.production_rule[act=3].count` is how many units the rules queued. Either bot AI |

**A vehicle destroyed with passengers aboard** is several `unit_lost` records on one tick, all
naming the killer: on the ground each passenger is thrown out (a `unit_disembarked`) and dealt half
its maximum health, and any it kills is lost; from higher than 4 m — an aircraft's wreck — all of
them are lost, with no `unit_disembarked`. A reward that counts units lost feels one launcher round
as five losses, which is what happened.

**The ninth slot.** An event record carries six slots, `A`, `B`, `C`, `X`, `Y`, `Z`; `damage` added two,
`D` and `W`, and `squad_command` a ninth, `E` (`AgentEvent.E`), for its `foreign`. A slot is written
only for a kind whose schema names it, so no other record changed.

`node_contested` was in this table from M6 and first emitted in H6. `gun_mounted` and `can_spent`
were in it too and are still not emitted, so neither is a kind a scenario can name (§9.1).

**The three H6 kinds** exist because a claim about the HTN bots (docs/HTN_BOTS.md §6) needs words
the older kinds do not have. `squad_task`'s `goal` is the commander's `CommandGoal` by number, a
protocol constant from here on: 1 fall back, 2 reinforce (defend a zone — the garrison's standing
task at home is one), 3 stage, 4 strike, 5 scout, 6 station (the supply trucks), 7 refill, 8 hold,
and 0 when the squad disbands; x and z are where the goal's order points. It fires when a squad's
goal changes, not when the point under the same goal moves, so a strike on a moving contact is one
record; the end of a round clears every squad without one, and the next round's first decision
announces them afresh. `contact_spotted`'s `observer` is the tier of the unit whose sensor saw the player (0
infantry, 1 technical, 2 tank, 3 builder, 4 supply truck) or −1 for a structure's, and `first` is 1
when nothing had seen that player before this round; a body waiting out its respawn is not spotted.
A player at the edge of a sensor is spotted each time the edge is crossed, as often as every fog
refresh (8 ticks). `node_contested` is read off the capture scan, so a contest's `ticks` is a
multiple of its interval; one the round or the episode ends in the middle of has no end record, and
`events.node_contested[contested=0].sum` — the shorthand's field is `ticks` — counts only the
contests that finished.

An `attacker` or `victim` is an `OwnerId` (`Scripts/Sim/OwnerId.cs`): positive is a peer, and
everything the strategist's side fires with is negative — `-1` to `-65535` a unit, `-65536` down
to `-65551` a barracks' own gun or mortar ([`NETCODE.md`](NETCODE.md) §10.4), and `-65552` down to
`-65583` a structure a builder put up, by its slot ([`NETCODE.md`](NETCODE.md) §10.5). A defence
is never a victim, because nothing can damage one; a structure is, and its `damage` records carry
what it actually took after its armour, not what the round would have done to a body. So does a
unit's. A hit that took nothing — any bullet into a tank, a pillbox or a sniper tower, which only
explosives hurt ([`NETCODE.md`](NETCODE.md) §10.6) — is no record at all. Either one's
`weapon` field reads 0, as a unit's does. A hit a player's vest took whole is a record, with
`amount` 0 and the hit in `absorbed`: the shooter did something, and it is confirmed as one.

A player's `weapon` is the weapon whose round did it, not whatever the player is holding when it
lands: 12 for a hand grenade ([`NETCODE.md`](NETCODE.md) §10.9), 7 for a mounted heavy gun's
round, 14 for the 4x4's mounted gun, 15 — the ram — for a unit a crew vehicle ran over
([`NETCODE.md`](NETCODE.md) §10.11), and for a swing the hammer. Before hand grenades it was the
weapon in hand at the moment of
the hit, which named the large weapon for a mounted gunner's kills.

**This event stream is most of M8's per-round CSV.** The columns that milestone names — round
length, ticket curve, strategist income against spending, units built and lost by tier, nodes held
over time, cans spent — are all in the table above, and the counters behind them already exist and
are already labelled for it in the source (`EconomyService.cs:42`, `UnitManager.cs:126`,
`Capture.cs:81`, `BuildQueue.cs:38`, `EmplacementManager.cs:65`). Building this first means M8
becomes a writer over an existing stream rather than a second pass over the whole codebase, which
is the ordering argument for putting the agent API ahead of it.

---

## 9. Playtests for coding agents

The second consumer. A coding agent — Claude Code running in CI or on a branch — should be able to
answer "did my change break the game" without a human, a display, or eight people in a voice call.

### 9.1 Scenario files

A scenario is a JSON file: the seed, the roster, the loadouts, optional scripted spawns, and a list
of assertions. It is checked into the repo beside the tests.

```json
{
  "name": "rifle lethality at 100 m",
  "seed": 7,
  "duration_ticks": 900,
  "roster": {"ground": 1, "strategists": 0},
  "seats": [{"id":"agent0","team":"ground","policy":"ground","step_mul":4,
             "script":"scripts/hold_and_fire.json"}],
  "spawns": [{"peer":"agent0","at":[-60,1,50],"look":[0,0]},
             {"unit":"infantry","team":"strategist","at":[-60,1,-50],"order":"none"}],
  "assert": [
    {"metric":"counters.pilot_fallbacks","op":"==","value":0},
    {"metric":"observation.weapon.magazine.min","op":"<","value":1},
    {"metric":"events.damage.count","op":">=","value":1},
    {"metric":"events.damage.sum","op":"between","value":[20,400]},
    {"metric":"events.unit_lost.count","op":">=","value":1}
  ]
}
```

**A ground seat can carry a kit** (LOADOUT.md §9): `"kit": {"primary": "rifle", "magazines": 0,
"grenades": 0, "armour": "light"}`, any field left out being the default kit's (rifle, five
magazines, three grenades, the light armour layer; `armour` is `light`, `medium` or `heavy`,
[`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §6) — or, since [`LOADOUT_V2.md`](LOADOUT_V2.md) LR3, the kit's v2 form
(`build`, `armour`, `rig`, §7.1's `loadout`), sent as written and checked by the server
(`Tests/Scenarios/weight_speed_v2.json`). It is checked when the file is read — a primary or vest there
is none of, more than three grenades, more than nine pouches, or magazines with no primary — and
sent with the seat's `spawn` op (with no `spawn` entry, a `spawn` that names no `at` and only
equips), which equips it and makes it the seat's respawn kit, and the kit `reset` gives it back; the
server refuses one that breaks a loadout rule (`invalid`) rather than trimming it. Harness-only, like
the rest of `spawn`.

**A ground step can ask for a kit**, as the `loadout` op does (§7.1): `"loadout": {"kit": {...},
"when": "locker"}`, `when` defaulting to the locker and the kit checked as a seat's is. It is sent
once, on the step's first tick and before that tick's action, and answered before the tick is
stepped — not in the warmup, before the seat has been placed. A refusal is a result, not a harness
failure: `counters.loadouts_applied` and `counters.loadouts_refused` count the answers, and
`counters.loadouts_refused.<code>` each refusal by its code (`not_at_locker`, `too_soon`, `bad_build`,
`rig_full`, …). The
trace has every answer.

**A window that waits on ground bots walking is sized for the slowest one.** Since LOADOUT.md L4 a
player moves at its kit's speed, and no kit is slower than 0.70 of the authored speeds (L-D4); a
bot carries its roster slot's primary — a DMR bot moves at 0.974, a launcher bot at 0.912 — and
per-role kits (L7) may load one more. So a scenario whose claims need ground bots to get somewhere
counts their time in metres rather than seconds: its `duration_ticks` is the window bots at the
default kit's speed would be given, divided by 0.70 and rounded up to a whole second.
`htn_ground_denies_node`, `htn_squad_retreats` and `tactics_move_to_node` run 7,740 ticks for that
reason, and `htn_locker_runner_kit` and `tactics_sniper_overwatch` 5,160. A scripted seat is not a
bot: it moves at its own kit's speed, which a scenario that moves one states with `kit`.

A spawn names exactly one of a `peer` (a seat to place), a `unit` (`infantry`, `technical`,
`tank`, `builder`, `supply_truck`, `sniper`, `heavy_gunner`, `dropship`, `scout_drone` or `operative`) or a `structure` (`pillbox`, `sandbag_wall`, `sniper_tower`, `outpost`, with a `yaw`). A
structure is put up finished and free, and the server refuses one that does not fit where it was put
rather than guessing — a pillbox inside a wall is a typo in the scenario, not a test.

**A unit spawn can carry a label and start aboard.** `"id": "truck"` names a unit spawn for the rest
of the file; `"aboard": "truck"` puts a unit in the seats of an earlier unit spawn instead of on the
ground (its `at` is ignored), and the server seats it directly through the `spawn` op's `aboard` and
`seat` fields — harness-only, like the rest of `spawn`. A vehicle loaded by nobody would be unloaded
on its first tick (an orphaned vehicle lets its riders out, docs/VEHICLES.md §5.3), so the boarding
is issued by a strategist seat: the one named by the spawn's `"seat"`, or the scenario's only
strategist seat. It is a separate field because a spawn already names exactly one of `peer`, `unit`
and `structure`. All of it is checked when the file is read, and each refusal is a sentence naming
the spawn: an `id`, `aboard` or `seat` on anything but a unit spawn, two spawns with one id, an
`aboard` naming no earlier unit spawn (a forward reference is refused, not resolved), a unit aboard a
passenger, a `seat` with no `aboard`, and an `aboard` with no strategist seat to answer to, or with
two and no `seat` to choose between them. What only the server knows it refuses with
`not_boarded`, and the harness stops (exit 2): a kind that cannot ride, a rider on another team than
its vehicle (an `aboard` spawn's `team` defaults to `strategist`, as every unit spawn's does), and one
rider more than the vehicle seats.

**A spawn can put a crew vehicle down, and a seat placement can sit in one**
([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §11, GV7): `{"vehicle": "4x4", "id": "truck", "at": [x, y,
z], "yaw": 0, "health": 600}`, `y` the ground the 4x4 stands on and a helicopter's skids — one put
off the ground hovers with its rotor at full speed, so a pilot seated in it holds its height — and
`health` left out for full; then `{"peer": "me", "seat": {"vehicle": "truck", "role": "gunner"}}`,
the role `driver` (or `pilot`), `gunner` or `passenger` — the helicopter has two `passenger` seats,
the first such placement taking its left seat and the second its right. A seat in a vehicle is put where the
vehicle was and looks the way it faces unless the spawn says otherwise; a pilot's look is the heading
the helicopter turns to. A crew vehicle's label is only a seat placement's to name: a unit's
`aboard` and a strategist's command name unit spawns. Refused when the file is read, each with a
sentence: a kind there is none of, a health above the kind's or not above 0, a `health` on anything
else, a seat in a label that is not an earlier vehicle spawn's (unknown, or forward), a role the kind
has no seat for, a seat sat in twice, and a seat object on anything but a `peer`. What only the server
knows — nowhere to stand, a seat it cannot give — it refuses with `vehicle_refused` or `not_seated`,
and the harness stops (exit 2).

**A ground step can ask the kiosk for a vehicle, and look at a point.** `"vehicle": "4x4"` is the
`vehicle` op, sent once on the step's first tick before its action, as a `loadout` is:
`counters.vehicles_taken`, `counters.vehicles_refused` and `counters.vehicles_refused.<code>` count
the answers. `"look_at": [x, y, z]` keeps the seat's eye on a point for the step's ticks, in place of
a `look`'s deltas: each action carries the absolute look (the packed action's look-is-a-delta flag
clear) from the eye where the seat's last two observations put it, led to the tick the action is
stepped on — what a policy aiming at a point does, from nothing a policy is not sent, and the one
way a scripted passenger in a 4x4 at 18 m/s keeps a rifleman 25 m off in its sights. The eye is the
observed position plus 0.596 m, the body's camera on the headless authority (`tools/Gdpyr.Playtest/
ScriptAim.cs`). A step with both `look` and `look_at`, a `look_at` that is not three numbers, an
unknown kind, and either on a strategist's step are refused when the file is read. The sixteen
crew vehicle scenarios — the twelve `vehicle_*` and `heli_*` files and the four `htn_bot*` ones of
[`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) GV7 and GV8 — are the ones that use them.

**A strategist unit spawn can start in a squad** ([`SQUADS.md`](SQUADS.md) §9): `"squad": 1` to `8`
puts it in that squad as it is placed, through the `spawn` op's `squad` and `seat` fields, joined as a
strategist seat — the one its `"seat"` names, or the scenario's only one — who owns the squad from
then. A squad owned by a seat is one the side's computer strategist leaves alone, which is what
`squads_shared_chair.json` claims. Refused when the file is read: a squad outside 1–8, on anything
but a strategist unit, or with no strategist seat to join as.

**A scenario can set the strategist's starting balance:** `"strategist_points": 0` is sent with each
episode's `reset` (§7.1), so the round starts with that balance instead of the game mode's. It is
how `squads_production_points_short.json` starts from nothing rather than spending its balance down
in a script. A negative number, or one that is not a whole number, is refused when the file is read.

**A unit spawn can name its micro-autonomy** ([`TACTICS.md`](TACTICS.md) §5.9): `"autonomy": "on"`
or `"off"`, through the `spawn` op's field of the same name; left out, the unit starts with the
side's default for new units. So can the scenario, for every unit the round makes: `"unit_autonomy":
"on"` starts the harness's server with `--unit-autonomy on`, and `--unit-autonomy` on the harness's
command line overrides it, as `--bot-ai` overrides `bot_ai` — which is how one file's claims about
the tactics are checked with them off. A server already listening (`--attach`) whose `welcome`
names another default is a harness error, not a run. Anything but `on` or `off`, and an `autonomy` on
a seat or a structure, are refused when the file is read.

**A scenario can name its engagement pacing** ([`ENGAGEMENT.md`](ENGAGEMENT.md) §5): `"unit_pacing":
"on"` starts the harness's server with `--unit-pacing on`, and `--unit-pacing` on the harness's
command line overrides it, so one file's claims are checked either way. A server whose `welcome`
names another is a harness error, not a run; with no `unit_pacing` in it, a pre-E0 server, the
harness reads off. The summary line, the `--json` summary and every trace header say which it was.
Anything but `on` or `off` is refused when the file is read.

**A scenario can name what the ground bots carry** ([`LOADOUT.md`](LOADOUT.md) §8): `"bot_kits":
"role"` starts the harness's server with `--bot-kits role`, and `"default"` with `--bot-kits
default`; `--bot-kits` on the harness's command line overrides it, which is how one file's claims
are checked in either. A server whose `welcome` names other kits is a harness error, not a run.
Anything but `default` or `role` is refused when the file is read.

**A scenario can name its map** ([`LEVEL_EDITOR.md`](LEVEL_EDITOR.md) §9.6): `"map": "hills"`
starts the harness's server with `--map hills`; with none, the server plays the catalog's default,
the greybox, as every scenario did before. The value is a map's name — `a-z`, `0-9`, `_` and `-`, at
most 48, not starting with `-` — so a catalog id or a map in the server's `user://maps`, never a path;
anything else is refused when the file is read, and every checked-in scenario's must be a catalog id
(`ScenarioTests.EveryCheckedInScenarioPlaysAMapThisBuildHas`). The server's `welcome` is held to it:
its `map.id`, or for a map of one's own, which has none, its `map.name`. One that plays another map —
an `--attach`ed server started otherwise — is a harness error, not a run (exit 2): *this server plays
map 'greybox', and the scenario names 'hills'*. `hills_strategist_economy.json` and
`hills_spawn_points_shared.json` are the two that name one: the scenarios of those names, on the
bundled data map.

**A strategist seat's script is commands, not input.** Its steps carry `commands` instead of
`move`, `look` and `buttons`, naming units by spawn label:

```json
{"id":"chair","team":"strategist","policy":"strategist","step_mul":6,
 "script":{"repeat":false,"steps":[
   {"ticks":720,"commands":[{"cmd":"order","kind":"move","units":["truck"],"target":[10,60]}]},
   {"ticks":780,"commands":[{"cmd":"unload","units":["truck"]}]}]}}
```

`cmd` is `embark` (with a `vehicle` label), `unload`, `order` (with a `kind` of `move`, `attack`,
`patrol`, `defend`, `stop` or `strike`, and a `target` `[x, z]` unless it is `stop`), `autonomy` (units and a
`mode` of `on` or `off`), `autonomy_default` (a `mode`, and no units), `construct` (builders, a
`structure` of `pillbox`, `sandbag_wall`, `sniper_tower` or `outpost`, a `target` `[x, z]` and a `yaw` in
radians, sent as §7.4's `construct`) or `train` (a structure `slot` — a scenario's structures take
slots in the order they are listed, from 0 — and a `unit` of `sniper`, `heavy_gunner`, `scout_drone`
or `operative`, sent as §7.4's `build` with a `slot`; no units), and since squads
([`SQUADS.md`](SQUADS.md) §9, SQ7) `production` (a `unit` named as a spawn names it, `rifleman` too,
`every` in seconds — 0 removes the rule — at a `barracks`, 0 unless named, or a structure `slot`, and
a `squad` 1–8 or none; no units), `squad` (a `squad` 1–8, a `mode` of `set`, `add` or `remove`, and
units) and `squad_order` (`squads`, an array of 1–8, a `kind` of `move`, `attack`, `patrol`,
`defend`, `stop`, `take` or `assault`, a `target` `[x, z]` unless it is `stop`, and optionally a
`staging` `[x, z]`; no units). A step's commands are
sent once, through `act` (§7.4), on the step's first tick — each pass of a repeating script enters
its steps again — and apply on the server's next tick; a step with no commands holds. In the warm-up
the seat sends one empty command list, which takes it from its bot — a seat that has never acted
is still the bot's (§2.1) — without ordering anything, so `counters.pilot_fallbacks` stays zero. A ground seat's script with `commands`, a
strategist seat's with input, an unknown command, kind, structure or label, and a command missing
its units, vehicle, structure or target are refused when the file is read. `technical_boards_squad.json`,
`technical_carries_squad.json`, `technical_wreck_ejects.json` and `dropship_lands_to_unload.json` are
the four that use both.

That is `Tests/Scenarios/rifle_lethality.json` as checked in. Two differences from the sketch above
it are worth naming, because both are the published schema winning an argument with a document:
**`observation.self.health` is a fraction, not 100** — the JSON lane carries the same normalized
float the binary lane does, and an assertion reads what a policy reads — and the seats and the unit
stand at `x = -60` rather than on the origin, because the origin of the greybox map has crates on
it and a lethality test wants a clear lane.

Run it:

```bash
./scripts/playtest.sh Tests/Scenarios/rifle_lethality.json
# rifle lethality at 100 m .......... PASS  (900 ticks, 15.0 s sim, 4.2 s wall, 1 seed)
#   counters.pilot_fallbacks == 0               0   ok
#   observation.weapon.magazine.min < 1         0.2 ok
#   events.damage.count >= 1                    6   ok
#   events.damage.sum in [20,400]               120 ok
#   events.unit_lost.count >= 1                 1   ok
```

Exit code 0 on pass, 1 on any failed assertion, 2 on a harness error. That is the whole CI contract,
and it is the thing that makes this usable from an agent loop: a deterministic exit code, a
machine-readable summary on `--json`, and a trace file to re-run.

**The harness starts the server itself**, one per scenario file, because the roster a scenario wants
is in the scenario file: `--bots 6:1` is a launch option, and a wrapper that had to read the JSON to
build a command line would be a JSON parser written in bash. `--attach` uses a server somebody
already started instead. **What the bots decide with** is the scenario's `bot_ai` (`legacy` or
`htn`) when it names one, `--bot-ai` on the command line over that, and the server's default —
htn since H6 — when neither says; the harness checks the server's `welcome` against what was asked
and refuses a mismatch (exit 2), including an `--attach`ed server started otherwise. A scenario whose
claims are about one AI names it; the command line overriding it is how the same claims are checked
against the other (docs/HTN_BOTS.md §6, H6). The summary line, the `--json` summary and every trace
header say which it was. Everything binds loopback, and `deploy/gdpyr-server.service` still never
passes `--agent-api` (§4.1).

**The metric vocabulary**, which is what an assertion's `metric` names:

| Metric | Is |
|---|---|
| `events.<kind>.count` | how many of that event fired. A kind that never fired reads **zero**; a kind that does not exist **fails** |
| `events.<kind>.<field>.<agg>` | an aggregate over one event field — `sum`, `mean`, `min`, `max`, `last`, `first`, `count`, `distinct`. `first` is what came first (GV7): `events.damage[victim=@driver].amount.first` is the first hit a seat took. `distinct` is how many different values the field took (ENGAGEMENT E1): `events.fire_felt.delay.distinct` is 1 when every unit felt fire after the same delay; it is the events' only, and an `observation.*` metric ending in it fails |
| `events.<kind>.<agg>` | shorthand for that kind's own field (`damage` → `amount`, `kill` → `distance`, `squad_task` → `goal`) |
| `events.<kind>[<cond>,…].<rest>` | any of the three above, over only the events matching every condition: a field, one of `=` `!=` `<` `<=` `>` `>=`, and a number — or `@` and a seat's id, which is that seat's peer id. `events.unit_lost[tier=2].count` is tanks lost; `events.node_captured[owner=1,claimant=2].count` strategist nodes the ground force took; `events.damage[victim=@heavy].count` the hits the seat `heavy` took. Nothing matching reads zero; a field the kind does not have, or a seat the scenario does not, fails |
| `observation.<field>` | an observation field by its published name, for the scenario's first seat |
| `observation.<field>.<n>` | element *n* of a field that is a run — `observation.contacts.6` is the nearest contact's distance |
| `observation.<seat id>.<field>` | the same, for a named seat, when a scenario holds more than one |
| `observation.<field>.<agg>` | an aggregate over the episode, with the tick the extremum happened on. It is over the observation frames the harness read, the warmup's included: in stepped mode a seat at `step_mul` 1 gets two a tick — the one pushed on its decision tick and the one after the step's answer (§5.2, §5.3) — so its `sum` and `count` are twice its ticks (`stamina_sprint.json`, [`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §9). A ratio of two such seats' sums is not affected |
| `round.ticks`, `round.seconds` | how long the measured window ran |
| `counters.pilot_fallbacks` | ticks a bot had to cover for, because the script had not acted (§2.1) |
| `counters.loadouts_applied`, `counters.loadouts_refused[.<code>]` | a script's kit requests and their answers |
| `counters.vehicles_taken`, `counters.vehicles_refused[.<code>]` | a script's kiosk requests and their answers (GV7) |
| `pacing.lives`, `.hits`, `.near_misses`, `.rounds_at`, `.most_lines`, `.hits_per_round`, `.near_misses_per_hit`, `.seen_to_hit.{mean,min,max}`, `.seen_to_round.{mean,min,max}` | over the last `fire_taken` record of each ground player life ([`ENGAGEMENT.md`](ENGAGEMENT.md) §5 E0): lives counted; hits, near misses and rounds summed; the most lines on any tick of any life; the two ratios of the sums; the seconds over the lives that had one |
| `pacing.fire_rate`, `.crouched_share`, `.cover_share`, `.unit_deaths`, `.rounds_per_life`, `.dry_at_death` | over the last `unit_fire` record of each unit: all rounds fired over all trigger seconds; all crouched and all cover seconds over all engaging seconds; the units that died; their mean rounds fired; how many of them died dry |
| `pacing.rhythm_seconds`, `.rhythm_share`, `.left_down` | over the last `cover_rhythm` record of each unit (E6): all seconds kept in the rhythm; all crouched seconds over them, nothing when there are none; all times a plan left its task down |

**An episode's events start after its reset.** What the `reset` itself emitted — the last round's
`round_end`, and since GV7 a `vehicle_exited` for everybody it unseated — is stamped with the reset's
tick and arrives after its answer; the C# and Python clients drop events from before one past that
tick, so the second seed's metrics do not count the first seed's end.

An observation field that answers to nothing **fails** rather than reading zero: the harness samples
every field the schema publishes, so a name it does not know is a typo, and a typo that read as zero
would be an assertion that passes for the wrong reason. The harness asks for the extras, so it
samples those too: `observation.weapon.reserve` is spare rounds, raw, and since obs-4
`observation.kit.reserve` the same as a fraction of the kit's.

**A claim relative to another metric** names it in `relative_to`, and is then about the first
metric divided by the second, in the same episode: `{"metric":
"observation.stripped.self.velocity.2.sum", "op": "between", "value": [1.0864, 1.1536],
"relative_to": "observation.default.self.velocity.2.sum"}` is one seat going 1.12 times as far as
another, within 3 %, whatever the distance itself came to (LOADOUT.md §9, `weight_speed.json`). A
reference that answers to nothing fails as a metric does, and one that came to 0 fails rather than
dividing by it.

A `pacing.*` ratio or mean with nothing under it — hits per round where no round was fired at
anybody, seconds to a hit where nobody was hit — **fails** rather than reading zero, as a typo
does: a claim about a rate that never happened passes for the wrong reason otherwise.

**What a scalar claim means across a seed sweep** is stated once, in
`tools/Gdpyr.Playtest/Assertions.cs`: a comparison and `between` are **per-episode invariants** and
have to hold in every episode, while `percentile` and `over_seeds` are the two operators that talk
about the distribution. That split is what makes "the round ends within 8–20 minutes over 20 seeds"
the natural thing to write.

### 9.2 What makes it usable rather than merely possible

- **It is synchronous.** `reset → step(n) → observe → assert` with no sleeps and no polling. Stepped
  mode (§5.2) is what buys this; wall-clock waits in a test are how a suite becomes flaky. The one
  clock the harness waits on is the server's *port* opening, before any of the game has run.
- **It reads back.** `observe` in JSON mode returns named fields, so an assertion is
  `observation.self.health`, not offset 37 of a float array.
- **It fails with a trace.** Every episode writes `trace-<scenario>-<seed>.jsonl`: the scenario
  header (including whether the run was omniscient or unbounded), every scripted spawn, every
  action, every event, and the `state_hash` once a second. A failed assertion prints the tick it
  failed on, the seed it failed under, and the directory the traces are in.

  **What "the trace replays" means, precisely.** It records everything needed to drive the run
  again — the seed, the placements, and every action with the tick it was submitted on — and
  re-running is re-running the scenario. What it is *not* is a promise of a byte-identical second
  run, and it never could be: §3.1 is why. The `state_hash` line per second is in the trace to
  measure that, not to hide it. There is deliberately no `--replay` flag pretending otherwise.
- **It is honest about §3.** The assertion vocabulary has `between`, `percentile` and `over_seeds`
  precisely so that the natural thing to write is a distributional claim. There is deliberately no
  `assert_position_equals`.
- **It needs no Godot install to author.** Scenario files are data; the schema is published at
  `welcome`. Only running one needs the exported headless server, which `scripts/export-server.sh`
  already builds. What a scenario file *means* — the parser, the metric vocabulary, the assertion
  operators — is answered by `dotnet test` with no server and no engine, because those three files
  are compiled into `Tests/Gdpyr.Tests.csproj` as well (`Tests/ScenarioTests.cs`).

### 9.3 The client, and the trainer

**The client is .NET, not Python**, and the reference learner is
[RLMatrix](https://github.com/asieradzk/RL_Matrix) — deep RL in C#, on TorchSharp, already proven
against Godot. The rest of this repository is C#; a training loop in a second language would mean a
second toolchain, a second set of types for `InputFrame`, and a second place for the observation
layout to be wrong. [`TRAINING.md`](TRAINING.md) is the whole story; the shape is:

| `tools/` | Depends on | What it is |
|---|---|---|
| `Gdpyr.AgentClient` | `RLMatrix.Common` only | The protocol client, the schema-driven observation decoder, and `GdpyrGroundEnv : IEnvironmentAsync<float[]>`. No TorchSharp. |
| `Gdpyr.Trainer` | the client + `RLMatrix` | `gdpyr-train`: PPO or DQN over one or more servers. Where libtorch is paid for. |
| `Gdpyr.Probe` | the client only | `gdpyr-probe`: §3's divergence probe. Needs no libtorch, because the number it measures decides how every later assertion may be written. |
| `Gdpyr.Playtest` | the client only | `gdpyr-playtest`: §9's scenario harness. No libtorch either — a regression run in CI must not pull two gigabytes down to find out whether the economy still works. |
| `gdpyr_env/` | `numpy` only | A Gymnasium-shaped Python client in one module, for the Python RL ecosystem. Not a second implementation of the layout: it fetches the schema and decodes by name, and refuses a `schema_version` it does not know. |

```csharp
var env = await GdpyrGroundEnv.CreateAsync(port: 7900, stepMul: 4, stepped: true);
var agent = new LocalDiscreteRolloutAgent<float[]>(ppoOptions, new[] { env });

for (int step = 0; step < 100_000; step++)
{
    await agent.Step(isTraining: true);
}
```

`GdpyrGroundEnv` is an ordinary `IEnvironmentAsync<float[]>`, so it drops into RLMatrix's networked
trainer (`RemoteDiscreteRolloutAgent`, SignalR) unchanged as well. Two things that would otherwise
be the server's opinion are kept out of it and put in one readable file each: the discretization of
the action space (`GroundActionSpace.cs` — six heads of five, because RLMatrix requires uniform
heads) and the reward (`GroundReward.cs`). **The game emits events and no rewards**, per §8.

The protocol is usable without any of this. `tools/Gdpyr.AgentClient/AgentProtocol.cs` implements
the framing and the packed action a *second* time on purpose: it is what an outside process links,
and a client compiled against the game's own source would hide exactly the version skew the
published schema exists to catch. `Tests/AgentInteropTests.cs` checks the two agree byte for byte.

---

## 10. Tests

The same rule the rest of the codebase follows: the interesting part is engine-free and answered by
`dotnet test`, with no Godot install.

| Test | Lives in | |
|---|---|---|
| Frame codec round-trips, including every button bit and the sbyte axis quantization | `Tests/AgentCodecTests.cs` | M6 |
| Framing is total: a partial frame is not an error, an absurd length prefix and an unknown kind are fatal | `Tests/AgentCodecTests.cs` | M6 |
| Observation encoder: known state in, known float vector out; padding, ordering by distance, zero-fill | `Tests/AgentObservationTests.cs` | M6 |
| The schema `welcome` publishes matches what the encoder writes — field count, offsets, bounds | `Tests/AgentObservationTests.cs` | M6 |
| Every float lands inside the bounds the schema publishes, for hostile inputs | `Tests/AgentObservationTests.cs` | M6 |
| Turn-rate and APM clamps: a 180° snap arrives as 4.5 rad/s, nine commands become eight | `Tests/AgentLimitsTests.cs` | M6 |
| Seat lease: grace expiry falls back to the pilot, socket close releases, a person's seat is refused | `Tests/AgentSeatTests.cs` | M6 |
| Event ring: a reader that fell behind is told how much it lost; no record writes a duplicate JSON key | `Tests/AgentEventTests.cs` | M6 |
| The external .NET client and the server agree on the framing, the buttons and the packed action, byte for byte | `Tests/AgentInteropTests.cs` | M6 |
| `--agent-api` on a public address without a token is a start-up failure, not a warning | `Tests/LaunchOptionsTests.cs` | M6 |
| The strategist vector: 1,092 floats, tier and order one-hots, padding, truncation, bounds | `Tests/AgentObservationTests.cs` | M7 |
| The strategist schema `welcome` publishes matches that encoder, block by block | `Tests/AgentObservationTests.cs` | M7 |
| Fog parity: a peer nobody has seen is absent, a lost one is a ghost with its age, live sorts first | `Tests/AgentObservationTests.cs` | M7 |
| Feature planes: the map-to-cell mapping, saturation, and that a clear keeps the passability probe | `Tests/AgentObservationTests.cs` | M7 |
| Scenario parser: seeds, roster, seats, spawns, scripts, and every malformed field as a sentence | `Tests/ScenarioTests.cs` | M7 |
| The metric vocabulary: counts, aggregates, the event shorthand, and a typo that fails rather than reading zero | `Tests/ScenarioTests.cs` | M7 |
| The assertion vocabulary: `between`, `percentile`, `over_seeds`, and that nothing names a tick | `Tests/ScenarioTests.cs` | M7 |
| Event filters: only matching events count, nothing matching reads zero, a field, kind or operator nothing answers to fails; a scenario's `bot_ai` | `Tests/ScenarioTests.cs` | H6 |
| Every checked-in scenario parses, and every `events.*` metric in it names a kind, field and aggregate that exist | `Tests/ScenarioTests.cs` | H6 |
| The harness knows every event kind and every field of each that the game's schema publishes; `squad_task`'s goal numbers | `Tests/AgentEventTests.cs` | H6 |
| `autonomy` and `autonomy_default` keep their numbers after the vehicle commands; `grenade_thrown` and `unit_task` after the vehicle events, and `unit_task`'s goal numbers; a scenario's and a spawn's `autonomy`, the script commands, and each malformed one as a sentence | `Tests/AgentEventTests.cs`, `Tests/ScenarioTests.cs` | TACTICS T0–T2 |
| `squad_drill` after `unit_task`, its fields and its phase numbers; `unit_task`'s drill goals 28–32 | `Tests/AgentEventTests.cs`, `Tests/SquadDrillTests.cs` | TACTICS T6 |
| `unit_task`'s goal 33, escorting a builder; a script's `construct`, and each malformed one as a sentence | `Tests/AgentEventTests.cs`, `Tests/EscortTests.cs`, `Tests/ScenarioTests.cs` | TACTICS T9 |
| The strategist vector's `autonomy`, the last of a unit's 15 floats, and 1,156 floats in all (`gdpyr-agent-obs-3`); the client and the server name one schema version | `Tests/AgentObservationTests.cs`, `Tests/AgentInteropTests.cs` | TACTICS T8 |
| The ground vector's kit block, the last eleven of 156 floats (`gdpyr-agent-obs-5`): in obs-4's five's place, the kit normalized, the primary's and the pistol's reserves whatever is in the hands and no spares empty, every piece, grenades over four, the kick held at 5°, the load's cap and floor; the extras' pistol, kick and pieces, raw; `self.build` and `self.rig` named in JSON and read back as a kit; the .NET client, the Python client and the server name one schema version | `Tests/AgentObservationTests.cs`, `Tests/AgentInteropTests.cs` | LOADOUT L8, LOADOUT_V2 LR9 |
| `kit.stamina`, the 157th float (`gdpyr-agent-obs-6`), the meter over full; the extras' `self.armour_layer`, `self.stamina` and `self.stamina_drain`, raw, with the drain's published maximum 320; every earlier offset where obs-5 put it; the clients and the server name one schema version | `Tests/AgentObservationTests.cs`, `Tests/AgentInteropTests.cs`, `Tests/Scenarios/stamina_sprint.json` | ARMOUR_LAYERS §8 |
| A scenario's `map`, and each malformed one as a sentence; every checked-in scenario's map is one the catalog has | `Tests/ScenarioTests.cs` | LEVEL_EDITOR LE3 |
| The seven `vehicle_*` kinds appended as 23–29; a vehicle's kind named `type`, since every record has a `kind` | `Tests/AgentEventTests.cs` | GROUND_VEHICLES GV4 |
| `unit_strike`, `operative` and `covering_fire` appended as 30–32, `covering_fire` the last; `outpost` the fourth structure name, `strike` the sixth order name | `Tests/OutpostTests.cs`, `Tests/AgentEventTests.cs` | OUTPOST |
| `fire_taken`, `grenade_volley`, `squad_spacing`, `unit_fire` and `ammo_trip` appended as 33–37, `ammo_trip` the last, and `fire_taken`'s eight fields; the counters under them (a life's counts and its seconds, a volley's window, single linkage, a squad's first contact); `--unit-pacing` and a scenario's `unit_pacing`; the `pacing.*` summary over each life's and each unit's last record | `Tests/AgentEventTests.cs`, `Tests/PacingCountersTests.cs`, `Tests/LaunchOptionsTests.cs`, `Tests/ScenarioTests.cs` | ENGAGEMENT E0 |
| `fire_felt` appended as 38, its `fire` field not `kind`; the `distinct` aggregate, filtered or not, and failing on an observation | `Tests/AgentEventTests.cs`, `Tests/ScenarioTests.cs` | ENGAGEMENT E1 |
| `hit_token` appended as 39 with its seven fields and `holders` its default | `Tests/AgentEventTests.cs` | ENGAGEMENT E2 |
| `drill_cover` appended as 40 with its six fields and `fired` its default | `Tests/AgentEventTests.cs` | ENGAGEMENT E4 |
| `cover_rhythm` appended as 41, with its five fields and `crouched_seconds` its default; the `pacing.rhythm_*` and `pacing.left_down` summary over each unit's last record | `Tests/AgentEventTests.cs`, `Tests/PacingCountersTests.cs`, `Tests/ScenarioTests.cs` | ENGAGEMENT E6 |
| `unit_dry` and `squad_refill` appended as 42 and 43, `squad_refill` the last, with their fields and defaults; a unit's tally says it went dry once a run | `Tests/AgentEventTests.cs`, `Tests/PacingCountersTests.cs` | ENGAGEMENT E7 |
| `ground_suppressed` appended as 44, the last; a bot's ticks suppressed and ducking counted on its life under unit fire, none before unit fire opens one, and none on another's | `Tests/AgentEventTests.cs`, `Tests/PacingCountersTests.cs` | ENGAGEMENT E8 |
| The `vehicle` and `list_vehicles` ops: a vehicle spawn and a seat placement, and each malformed one as a sentence; a ground step's `vehicle` and `look_at`; the `first` aggregate; the harness's kinds, seats, health and refusals against the files and `KioskRules`; `list_vehicles` as the server writes it and the client reads it; the state hash over a vehicle; a unit aboard a crew vehicle and a strategist command naming one refused | `Tests/CrewVehicleAgentTests.cs`, `Tests/ScenarioTests.cs` | GROUND_VEHICLES GV7 |

One test is not engine-free and is worth the exception: the **divergence probe** of §3 — two seeded
600-tick episodes against one headless server, comparing `state_hash` per tick and reporting the
first disagreement. It runs under `./scripts/divergence.sh` (`tools/Gdpyr.Probe`), not
`dotnet test`, and its output is a number to be believed rather than a pass/fail. §3.1 records what
it said.

---

## 11. Message set

Mirroring `NETCODE.md` §7, so the two can be read together. All of it is loopback TCP and none of it
touches the UDP budget in that section.

| Frame | Direction | Rate | ~Size |
|---|---|---|---|
| `act` (ground, binary) | A→S | 15 Hz per seat at `step_mul` 4 | 20 B (§7.2) |
| `act` (strategist, JSON) | A→S | 2 Hz per seat | ~200 B |
| Observation (ground, binary) | S→A | 15 Hz per seat | 592 B (§6.1) |
| Observation (strategist, binary) | S→A | 2 Hz per seat | 4.5 KB |
| Feature planes (optional) | S→A | with the observation | 16 KB |
| Event | S→A | per event | ~120 B |
| Control (`attach`, `reset`, `step`, …) | both | per call | < 1 KB |
| `list_units` (strategist) | both | 2 Hz per seat | ~80 B per unit (§7.5) |

Six ground seats and one strategist, binary, no feature planes:
6 × 576 B × 15 Hz + 4,368 B × 2 Hz ≈ **61 KB/s over loopback.** The bound on throughput is the
60 Hz simulation, never this socket.

---

## 12. Open questions

1. ~~**How far apart do two seeded episodes actually drift?**~~ **Answered, and the answer is
   "immediately"** — §3.1. ~~*Should* `reset` reproduce an episode?~~ **Decided in M7: no, and the
   seeded hashes stay keyed on the absolute tick.** Three reasons, in the order they matter.

   - **It would not buy reproducibility.** `MoveAndSlide()` and `NavigationAgent3D` are the other
     half of §3 and neither becomes deterministic because a hash was re-keyed. The assertion
     vocabulary would still have to be distributional, so the change buys a property nothing is
     allowed to depend on.
   - **It would make every episode's noise identical, which is worse for the thing this is for.**
     `Spread.Seed(peerId, salt, bucket)` with a round-relative bucket gives every episode the same
     bot aim error, the same strafe and the same loiter point at the same moment. A policy trained
     across episodes would see one fixed noise sequence instead of a distribution to generalize
     over — and a playtest sweep over twenty seeds would be twenty runs of one script.
   - **It costs a change to `BotBrain`, to `BotPilot` and to the tests around both**, for a
     property that (per the first two) is not wanted.

   So the `seed` on `reset` **labels** an episode and does not determine it, and M7's assertions
   are written against that: `Tests/Scenarios/contact_acquisition.json` sweeps three seeds with
   `over_seeds` and `percentile`, and there is deliberately no operator that names a tick.
2. **How many headless instances fit on one box?** The debug HUD reports server frame time
   (`NETCODE.md` §8); take the number before planning a training run.
3. **Is the ray fan the right local observation, or should it be a small occupancy patch?** 16 rays
   is the cheap answer and is what M6 ships; a policy that keeps walking into walls is the signal to
   revisit.
4. **Should an attached policy be visible to clients?** Today it is indistinguishable from a bot,
   which is correct for playtests and possibly wrong for a human who wants to know what they are
   fighting. A flag in the scoreboard row is one byte if it is ever wanted.
5. **Self-play against the human seat.** Nothing prevents two attached policies on opposite sides;
   whether the round is worth watching is a question for after M6.
6. **Should `--agent-unbounded` change the action space a client offers?** It does not today:
   `GroundActionSpace` assumes the 4.5 rad/s ceiling either way, so a policy trained unbounded and
   one trained bounded stay comparable. A research run that actually wants the snap has to say so.
7. **RLMatrix pulls a Windows CUDA libtorch on every platform.** Its package depends on
   `TorchSharp-cuda-windows`; `Gdpyr.Trainer.csproj` excludes that package's build assets on
   non-Windows and references `TorchSharp-cpu` instead, but NuGet still downloads several gigabytes
   nobody outside Windows can use. That is upstream packaging, and the fix belongs upstream
   ([`TRAINING.md`](TRAINING.md) §2).
