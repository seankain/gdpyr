# gdpyr — Greybox Prototype Implementation Plan

Goal: answer one question as cheaply as possible — **is asymmetric FPS-vs-RTS fun enough that people
want to keep playing it?** Everything in this plan is scoped to that question. Primitive meshes, no
art, no audio pass, no progression, no matchmaking.

Target: a playable 6v2 (6 Ground Force, 2 Strategist) 20-minute round on one map, over the internet,
with friends, in roughly 4–6 solo engineering-weeks.

Companion documents:
[`NETCODE.md`](NETCODE.md) — tick model, message set, ballistics, fog of war ·
[`AGENT_API.md`](AGENT_API.md) — headless play for external policies (§M6–M7) ·
[`TRAINING.md`](TRAINING.md) — training agents against it, with RLMatrix (§M6) ·
[`DEPLOYMENT.md`](DEPLOYMENT.md) — AWS EC2 dedicated server runbook.

---

## 1. Current state

### `gdpyr` (this repo)

Godot **4.6**, C# (`net8.0`, `Godot.NET.Sdk/4.6.0`), GL Compatibility renderer. It is a single-player
FPS-controller tutorial project, ~1100 lines of C#:

| Area | Files | Reusable? |
|---|---|---|
| Character controller | `Scripts/Fps/fps_controller.cs` | Yes, after refactor (§3.1) |
| Movement FSM | `Scripts/Fps/StateMachine.cs`, `State.cs`, `Player*State.cs` | Yes, after refactor |
| Weapon data | `Scripts/Fps/WeaponDefinition.cs` (`[GlobalClass] Resource`) | Yes — extended in M2 |
| Viewmodel + sway | `Scripts/Fps/WeaponInit.cs`, `WeaponCamera.cs`, `WeaponSubViewport.cs` | Yes, cosmetic only |
| Debug panel | `Scripts/Ui/Debug.cs` | Yes — host the net HUD here |
| Pause menu, reticle | `Scripts/Ui/PauseMenu.cs`, `Reticle.cs` | Yes |
| Greybox assets | `Textures/kenney_prototype/`, `Scenes/Test.tscn` | Yes |

Paths are as of M0, which moved the tutorial project into the layout in §3; M2, which renamed
`Weapons.cs` to `WeaponDefinition.cs` when it grew a combat half; M3, which added `Scripts/Rts/`
and a fourth autoload; and M5, which added a fifth for the heavy guns
(`Scripts/Fps/EmplacementManager.cs`). The two defects below were *not* fixed in M0; both were fixed
in M1, which moved the simulation onto the fixed tick and made it read recorded `InputFrame`s
rather than the device.

1. **Movement runs on the render frame.** `StateMachine._Process` → `State.Update(delta)` →
   `fps_controller.UpdateVelocity()` → `MoveAndSlide()`
   (`Scripts/Fps/StateMachine.cs:34`, `State.cs:47`, `fps_controller.cs:126`).
   `MoveAndSlide()` internally uses the *physics* delta, so movement distance per second scales with
   framerate. It must run in `_PhysicsProcess` at a fixed tick.
2. **Movement reads the global `Input` singleton directly** (`Scripts/Fps/fps_controller.cs:108`,
   `PlayerWalkingState.cs:23`). Prediction requires re-running past ticks from stored input, which is
   impossible while the simulation reads live device state.

### `pyrrhic` (Unity reference, read-only)

Unity 2022.1, Netcode for GameObjects 1.1.0, ~3600 lines. Worth porting:

| Asset | Verdict |
|---|---|
| `Assets/Scripts/NPC/Weapons/BallisticArc.cs` — `IntegrationMethods.Heuns`, `BulletPhysics`, `BulletData` | **Port nearly verbatim.** Pure math, engine-agnostic apart from `Vector3`. This is the single most valuable thing in the old repo. |
| `Assets/Scripts/Game/GameMode.cs` — `BootLives`, `StrategistTickets`, `GameDurationMinutes` | Port as a Godot `Resource`. |
| `UnitCommandType` (Move / Attack / …), `PyrrhicTeam` enums | Port the enums, drop the class hierarchy. |
| `Assets/Scripts/UI/SquareDrawer.cs`, `SelectSquare.cs` | Port the concept (screen-rect → frustum select). |

Do **not** port:

- `UnitBase` / `UnitCapability` / `CommandableCapability` — runtime `AddComponent` capability
  composition (`UnitBase.cs:27-42`). Over-engineered for a greybox; one `Unit` class driven by a
  `UnitDefinition` resource is enough.
- `FindObjectsOfType<PyrrhicPlayer>()` inside per-unit logic (`UnitBase.cs:62`, `UnitCapability.cs:18`).
  At 50 units this is a full scene scan per unit per query. Use a server-side registry.
- Rigidbody projectiles (`PyrProjectile.cs`). Replaced by analytic projectiles — see `NETCODE.md` §4.
- `PyrrhicGame.AddPlayerToTeamServerRpc` (`PyrrhicGame.cs:73-83`): it mutates a `List<T>` *inside* a
  `NetworkVariable<TeamInfo>.Value` without reassigning, so the variable is never marked dirty and
  the change never replicates. The same trap exists in Godot if you mutate a synchronized
  `Godot.Collections.Array` in place — replicate immutable snapshots instead.

---

## 2. Networking decision

### Requirement vs. reality

"Prediction and rollback" means two different things, and the distinction decides the architecture:

- **Rollback netcode** (GGPO / netfox / fighting games): every peer simulates *all* entities
  deterministically and re-simulates on input mismatch. With 50+ navmesh-driven units and a physics
  engine in the loop, full-state re-simulation at 60 Hz is both expensive and fragile (float
  determinism, Jolt/Godot Physics solver state). **Wrong tool for this game.**
- **Server-authoritative prediction + reconciliation + lag compensation** (Quake 3 / Source /
  Overwatch): the server is the only authority; each client predicts *only its own character* and
  replays unacknowledged inputs on correction; everything else is interpolated from snapshots.
  **This is what shooters with dedicated servers actually use, and it is what this design needs.**

The RTS side needs neither: 100–250 ms of command latency is normal for RTS and imperceptible.
Strategist commands are plain RPCs with immediate local UI acknowledgement.

### Options evaluated

| Option | Verdict |
|---|---|
| **Godot built-in high-level multiplayer (`ENetMultiplayerPeer` + `MultiplayerSpawner`/`MultiplayerSynchronizer`) + hand-written prediction layer** | **Chosen.** Zero dependencies, pure C#, headless dedicated server is a one-line export, transport is swappable behind `MultiplayerPeer`, and `MultiplayerSynchronizer`'s per-peer visibility is a ready-made fog-of-war mechanism. Cost: ~400–600 lines of prediction/reconciliation you own. |
| **[Netick for Godot](https://kakr.itch.io/netick-for-godot)** | Strong on paper — free, C#, engine-agnostic core, ships client-side prediction, lag compensation, snapshot interpolation, delta compression. But the Godot port is at 0.7.x, is closed-source middleware distributed via itch.io, its documentation is Unity-oriented, and adopting it means restructuring the whole project around its object model. **Worth a 1-day timeboxed spike before committing to the hand-written layer** — if the spike is smooth it saves 1–2 weeks. If anything is rough, walk away; you cannot patch it. |
| **[netfox](https://foxssake.github.io/netfox/latest/) / [NetfoxSharp](https://godotengine.org/asset-library/asset/3945)** | Core is GDScript; C# support is an explicitly experimental wrapper. Full-rollback model is the wrong fit (above), and marshalling 50+ entities per tick across the GDScript↔C# boundary is a performance risk. **Its `noray` NAT-punch relay is independently useful** and can be adopted without the rest. |
| **Steam as the foundation (GodotSteam / SteamMultiplayerPeer)** | Steam is a *transport and lobby* concern, not an architecture. As of now there are no official .NET builds of GodotSteam, C# bindings are community forks, and [expressobits/steam-multiplayer-peer](https://github.com/expressobits/steam-multiplayer-peer) paused development in Dec 2025 and points users back at GodotSteam. Pure-C# routes exist ([steam-multiplayer-peer-csharp](https://github.com/craethke/steam-multiplayer-peer-csharp), [SteamNetGodot](https://github.com/OverfortGames/SteamNetGodot)) but each carries caveats (no channel support; custom non-`MultiplayerPeer` API). **Adds dependency risk now for zero gameplay benefit.** |

### The actual "rapid prototyping with friends" answer

Connectivity, not netcode, is what blocks playtests. **The playtest strategy is a headless dedicated
server on an AWS EC2 instance with an Elastic IP**; clients connect straight to `<ip>:7777` over UDP.
Full runbook in [`DEPLOYMENT.md`](DEPLOYMENT.md).

1. Godot dedicated-server export (Linux x86_64, Strip Visuals, embedded PCK) → `scripts/deploy.sh`
   uploads and restarts a systemd unit on the box.
2. Security group: one inbound rule, Custom UDP 7777. ENet is UDP-only.
3. Clients launch with `gdpyr --client <elastic-ip>:7777`.

The server has a public address and clients dial out, so no player needs port forwarding, NAT
punch-through, or a relay. An overlay network (Tailscale/ZeroTier) is only the fallback if you ever
host on a home desktop instead.

Steam integration (lobbies + Steam Datagram Relay so friends click "Join") becomes worthwhile only
when "my friends can't connect" is the real bottleneck. Because the transport sits behind the
`MultiplayerPeer` interface, swapping ENet for a Steam peer is a change to **one factory method**
(`Scripts/Net/TransportFactory.cs`) and touches no gameplay code. Deferred to M9.

---

## 3. Architecture

```
Scripts/
  Core/        Bootstrap (CLI args, mode select), GameConfig resources, ServiceRegistry
  Net/         TransportFactory, NetworkManager, SimClock, MessageIds, snapshot/input codecs
  Sim/         Pure C#, no Godot nodes, unit-testable: Ballistics, ProjectileSim, ResourceLedger
  Fps/         PlayerCharacter (predicted), InputFrame, movement FSM, weapons, emplacements
  Rts/         StrategistController, Selection, Unit, UnitDefinition, Barracks, ResourceNode
  Match/       MatchState (tickets/points, baseline income), TeamService, VisibilityService (fog)
  Bots/        BotDirector (backfill), BotPilot (ground), BotStrategist (RTS) — decisions in Sim/
  Agent/       M6: the agent listener and the seat leases; M7: the strategist view and the planes.
               Codecs, observations and the command model live in Sim/Agent/
  Ui/          Main menu (server browser), role select, loadout select, RTS HUD, net debug HUD
Scenes/        Main menu, greybox map, player, units, props
Tests/         xUnit project over Scripts/Sim (no engine required)
Tests/Scenarios/  M7: playtest scenario files — data, no engine needed to author one
tools/         Gdpyr.AgentClient (protocol), Gdpyr.Trainer (RLMatrix), Gdpyr.Probe (divergence),
               Gdpyr.Playtest (M7: the scenario harness), gdpyr_env/ (M7: the Python client)
```

Rules that keep this from rotting:

- **The simulation never reads `Input` or `_Process`.** Gameplay runs in `_PhysicsProcess` at a
  fixed 60 Hz tick. Rendering/viewmodel/sway stay on `_Process`.
- **Movement is a pure function**: `Move(CharacterState, InputFrame, float dt) -> CharacterState`.
  This is the prerequisite for prediction; everything else follows from it.
- **`Scripts/Sim` has no Godot node dependencies** (Godot *math* types are fine) so it is testable
  in CI without an engine.
- **No per-tick allocations in the unit/projectile paths.** Pre-size arrays, use structs, keep a
  server-side entity registry instead of scene scans. C# GC hitches are the most likely reason a
  50-entity Godot prototype feels bad.
- Pin `physics/3d/physics_engine` explicitly in `project.godot` so server and clients agree
  (Godot 4.6 defaults new projects to Jolt; this project predates that setting).

---

## 4. Milestones

Each milestone ends in something you can play or measure. Estimates are solo-dev engineering days.

### M0 — Foundations (1 day)

- Rename `Fps 2` → `Gdpyr` (csproj, sln, `project.godot` assembly name), root namespace `Gdpyr`.
- Directory layout above; move existing scripts into it.
- `Bootstrap.cs` autoload parsing `OS.GetCmdlineUserArgs()`: `--server [port]`,
  `--client <host:port>`, `--listen` (host+play, for solo testing).
- `Linux Server` dedicated-server export preset; `Engine.PhysicsTicksPerSecond = 60`,
  `Engine.MaxFps = 60` on the server (headless Godot otherwise pegs a core).
- `Tests/Gdpyr.Tests.csproj` (xUnit, references `GodotSharp`), `dotnet test` green.
- **Stand up the AWS box and the deploy path now** — `scripts/export-server.sh`,
  `scripts/deploy.sh`, `deploy/gdpyr-server.service`, per [`DEPLOYMENT.md`](DEPLOYMENT.md). Every
  later milestone is verified against the real server, not localhost; latency bugs do not reproduce
  on loopback.
- **Done when:** `./scripts/deploy.sh` puts a build on EC2 and a client on your desktop connects to
  `<elastic-ip>:7777`, both logging matching tick counters.

### M1 — Netcode spine (4–5 days) ← *the hard part; do not rush it*

- `TransportFactory` (ENet today), `NetworkManager` autoload with Server/Client/Listen modes.
- `SimClock`: authoritative server tick; client estimates server tick from RTT and runs a jitter
  buffer (see `NETCODE.md` §2).
- `InputFrame` struct + client sampler; redundant input packets (last 3 frames, unreliable).
- **Refactor `fps_controller` + `State`/`*State` to consume `InputFrame`** and run in
  `_PhysicsProcess`. Delete direct `Input.*` reads from all simulation paths.
- Prediction + reconciliation for the local character; snapshot interpolation for remote characters.
- **Net debug HUD** inside the existing `Debug` panel: RTT, tick drift, input buffer depth,
  prediction error magnitude, mispredictions/sec, bytes in/out. Build this *now* — without it,
  every later bug is unfalsifiable.
- **Done when:** 3 capsules move smoothly on a dedicated server with 80 ms RTT and 20 ms jitter
  injected (`tc netem` on Linux / Clumsy on Windows), with no rubber-banding and prediction error
  under ~2 cm in steady state.

### M2 — Ground Force combat (5–6 days)

- Extend `Weapons.cs` → `WeaponDefinition : Resource`: fire mode, RPM, magazine, reload time,
  damage, and a `ProjectileDefinition` (mass g, radius mm, G1 BC, muzzle velocity).
- Port `Ballistics.cs` from pyrrhic (`IntegrationMethods.Heuns`, `BulletPhysics`); unit-test against
  the closed-form no-drag solution.
- `ProjectileSim`: analytic, server-authoritative, segment raycast per step, owner-predicted tracer
  (`NETCODE.md` §4).
- Loadout: hammer (melee shapecast), semi-auto pistol, and one of DMR / assault rifle / single-shot
  grenade launcher. Selection on spawn and on each respawn. **Superseded by M11**
  ([`LOADOUT.md`](LOADOUT.md)): the hammer and the pistol are still always carried, but the third
  slot may hold no primary, and a kit adds nine pouches — spare magazines, the primary's
  ammunition being finite, or hand grenades, at most three — and a vest. It is chosen at the weapon
  locker's panel (`E`) for this life and the next, or on the death screen for the next spawn; the
  default is the rifle, five magazines, three grenades and no vest.
- Health, death, respawn, ground-team ticket counter.
- Weapon models: reuse the existing geopick + pistol; everything else is a scaled `BoxMesh`.
- **Done when:** two players on a dedicated server can kill each other at 100 m, leading a moving
  target, and tickets decrement to zero and end the round.

### M3 — Strategist core (6–7 days)

- Strategist camera: pan / edge-scroll / zoom / rotate, ground-plane raycast cursor.
- Box selection (port `SquareDrawer` concept) + command issue: Move, Attack, Patrol, Defend.
- `Unit`: server-only simulation. `NavigationAgent3D` over a baked `NavigationRegion3D`, FSM of
  Idle → Moving → Engaging → Dead. One class, parameterised by `UnitDefinition`
  (HP, speed, sensor radius, weapon, cost).
- Units fire the *same* `ProjectileSim` projectiles as players, with an accuracy cone.
- Barracks: build queue, spawn point, cost deduction.
- Replication: ~~`MultiplayerSpawner` + `MultiplayerSynchronizer`~~ **a packed `UnitSnapshot`
  broadcast at 20 Hz** plus reliable spawn/despawn, client-side interpolation. The deviation and
  its three reasons are recorded in [`NETCODE.md`](NETCODE.md) §6.1; the short version is that the
  built-in nodes would have been a second replication mechanism in a codebase that already hand-packs
  every message, and that filtering a packet per peer is what M4's fog of war actually needs. Budget
  check at 50 units: ~13 KB/s down per client (see §6).
- **Done when:** a strategist queues 20 infantry, orders an attack, and the ground team fights them
  in a real firefight on a dedicated server.

### M3.5 — Computer players (2 days)

The blocker on every milestone from here is that playing the game needs eight people in a voice
call. This makes one person enough to see a round.

- `BotFillPolicy` (engine-free): how many bots each side should have, given who is already there.
  Bots fill the seats nobody is sitting in and get up when somebody wants one; an empty server gets
  none at all, because a headless Godot fighting itself spends the EC2 box's CPU credits before a
  playtest starts (`DEPLOYMENT.md` §5).
- **A bot is a player.** Same peer id (from a reserved band at the top of the positive range, so
  `OwnerId`'s negative half stays the units'), same roster slot, same character, same snapshot
  record. The only difference is that `PlayerManager` takes its `InputFrame` from `BotDirector`
  instead of from a jitter buffer — one branch in the server's roster loop, and nothing downstream
  of it knows. No new message, no new authority (`NETCODE.md` §9).
- `BotBrain` (engine-free): one tick of intent as a pure function — turn towards the target at a
  capped rate, hold an aim error for a window rather than re-rolling it per tick, strafe at
  preferred range, sprint on the way, jump when wedged, fire only once it has both reacted and
  turned onto the target.
- `BotStrategist`: queues at every barracks while the points last, keeps a garrison, attack-moves
  the rest. Its intel is the union of what its own units have acquired and nothing else, so it is
  already behind the fog M4 builds.
- Ground bots do not target players, and check that nobody on their own side is in the line of fire
  before shooting: friendly fire between players is on, and a bot that kills the person it spawned
  to help is worse than no bot.
- `--bots <n>[:<m>]` / `--no-bots`, defaulting to the game mode's `BotGroundForce` and
  `BotStrategists` (6 and 1).
- **Done when:** one person can launch `--listen`, be shot at by infantry a computer strategist
  ordered, and have five bots on their side doing the same thing back — and when a second person
  joining takes a bot's seat rather than a ninth slot.

### M4 — Fog of war (2–3 days)

- Server `VisibilityService`, recomputed at 5–10 Hz: a ground-team entity is visible to a strategist
  peer iff some friendly unit is within its `SensorRadius` (optionally plus a LOS ray). Shipped at
  7.5 Hz with the ray, bounded to the three nearest sensors that cover the point — fifty units may
  cover one player and each answer costs a ray against the physics world.
- ~~Drive `MultiplayerSynchronizer.SetVisibilityFor(peerId, …)` from it~~ — that mechanism was
  replaced in M3 ([`NETCODE.md`](NETCODE.md) §6.1). The filter is applied while building each
  strategist's **player** snapshot (`PlayerManager.BroadcastSnapshot`), and to the projectile
  spawn and hit messages by where the shot happened, because a tracer leaving a muzzle says where
  somebody is just as loudly as a position record does. The *unit* snapshot stays one broadcast:
  every unit on the field belongs to the side the fog is being kept from, so filtering it per peer
  would hide nothing, and hiding units from the ground force at a 7.5 Hz sphere test would make
  them blink in and out of an FPS at forty metres. §6.2 records the deviation.
- Render "last known position" ghosts client-side that fade after N seconds. Inferred rather than
  announced: there is no "contact lost" message, only a record that has stopped arriving, so the
  client turns a 300 ms gap into a lost contact and decays the marker over eight seconds. A
  right-click picks from those contacts, so an order against a ghost goes to where they were last
  seen and one whose ghost has faded cannot be clicked at all.
- **Done when:** a strategist genuinely cannot track a flanking player, and scouting has value.

### M5 — Economy, tiers, win/lose (3–4 days)

- `ResourceNode`s with capture radius and income tick; contested state. Shipped as presence capture
  counted in ticks (`Scripts/Sim/Capture.cs`), 15 Hz occupancy scans, and one reliable ~8-byte
  message per *changed* node at 5 Hz ([`NETCODE.md`](NETCODE.md) §10.1). One addition to what the
  bullet asked for: **a single ground-force body standing on a node stops it paying immediately**,
  without having to finish a capture. Denial is the ground force's reason to leave a firefight and
  walk somewhere, and eight seconds of standing there to make it theirs is a second decision on top
  of the first. Holding a node earns the ground force nothing — they have tickets, not income; what
  it buys them is the strategist's money not arriving.
- Three unit tiers, **one unit each**: Infantry (T0) → Technical, HMG-armed (T1) → Tank (T2).
  Shipped as three `.tres` files and three catalog lines, which is what §M3 promised the table was
  for. The tiers differ where the fog made it matter: the technical sees 70 m and shoots to 50,
  which is the scout M4 argued for; the tank sees 40 and shoots to 38 and is the only thing on the
  field that survives being shot at. **One navigation mesh serves all three** — Godot bakes an
  agent radius into the mesh, and a second bake per tier is a real cost for a greybox whose map is
  mostly open ground, so a tank paths through gaps it does not fit through and shoves itself out of
  them. That is the first thing to fix if vehicles start wedging in doorways.
- Heavy-gun emplacements: pick up (movement penalty), deploy, mount, fire; ammo cans carried from
  the ground spawn to resupply. One key does all of it — a tap mounts, deploys and loads, a
  half-second hold picks the thing up and carries it off — and the decision table is engine-free
  and tested. Three deviations, all recorded in [`NETCODE.md`](NETCODE.md) §10.2: **mounting is not
  predicted** (a rejected mount has no message to correct it with, and the round trip is the one §2
  already accepts for RTS orders) while **firing is**, through the same `WeaponSim` a rifle uses;
  a mounted gunner is *pinned* where they stood rather than teleported onto a seat, so there is
  nothing to snap; and a deployed gun is **not a collider**, because one that could be sheltered
  behind would have to be a static body the navigation bake and the projectile queries both knew
  about. The gun is the one weapon in the catalog with no reload: its belt is its ammunition, and
  a can fills it and wastes the rest.
- **Added after M5: the mortar launcher** (`Scripts/Fps/MortarLauncher.cs`, weapon 16). A heavy gun
  with a tube in place of the barrel — the same `emplacement` group, index on the wire, carry
  penalty, hold-to-pick-up, tap-to-deploy and tap-to-mount, and no message of its own. It differs
  in three things. It is **laid, not pointed**: the shell comes down where the gunner's look meets
  a level plane through the launcher's feet, inside the heavy gun's ±45° traverse and between 15 m
  (outside its own 8 m blast for a gunner at arm's length) and the high arc's furthest, about
  116 m on level ground (`Scripts/Sim/MortarLay.cs`, the barracks mortar's `MortarSolver`). A
  plane rather than a ray into the world, so the server and the predicting client lay the same
  arc from the same recorded look; the gunner's client draws a ring where it will land, and the
  prompt gives the range. It is **fed from the ground**: five rounds to a tube, no reload, and any
  ammunition can resting within 1 m of the deployed launcher gives it five rounds once the tube is
  empty (`EmplacementSim.FeedsFrom`, `TakesCan`), so a can is never part-wasted; a can tapped onto
  it is set down 0.6 m from it, and a can within that metre is the launcher's — the use key no
  longer offers it, so walking back to the tube mounts the tube. And its **shell** is the barracks
  mortar's 81 mm with a 300-point direct hit (`mortar_81_launcher.tres`, the barracks' own left at
  100): two direct hits leave a 700-point tank at 100 and the third destroys it. At 20 rounds a
  minute the shells come 3 s apart, the length of the resupply lockout, so a tank in a supply ring
  under steady fire heals at most a tick's worth between them — and three hits destroy one even
  if it healed the whole time. Tested in `Tests/MortarLauncherTests.cs` from the resource files, and in the engine
  by `scripts/mortar-checks.sh` (a listen host: carried, deployed, mounted, a tank 60 m off
  destroyed by the third shell and not the second, a can 1.5 m off left alone and 0.8 m off
  feeding five).
- Win/lose: ground team loses at 0 tickets; strategist loses when points < cheapest unit cost
  **and** no units remain alive **and** no resource node is held. Round end → scoreboard → restart.
  Shipped with **a fourth clause: nothing on a barracks queue.** A queued unit has already been
  paid for (`BuildQueue.TryEnqueue` charges on order), so a strategist with an empty balance and
  three riflemen in the oven is not out of the round — and the tick the last queue empties is the
  tick the answer can change, which is why the check runs every tick rather than on a timer. The
  clock running out is a **ground-force win**: twenty minutes with a ticket left is what surviving
  an assault looks like. The scoreboard is one reliable message at round end (§10.3) and the
  existing intermission restarts the round, because a playtest that needs somebody to press a key
  between rounds gets fewer rounds per session.
  **Superseded: the strategist can no longer be eliminated.** The strategist is the director of
  the waves the ground force has to survive, as in Halo's Firefight, not an opponent to be
  bankrupted, so a round ends two ways only: the ground force out of tickets (a strategist win),
  or the clock running out with tickets left (a ground-force win). The four-clause check and
  `WinConditions` are gone; `RoundOutcome.StrategistEliminated` (3) is kept as a retired wire value
  so older demos and traces still read. In its place the strategist is paid a **baseline income**
  for the whole of a live round, whatever it holds (`Scripts/Sim/BaselineIncome.cs`,
  `MatchState.PayBaseline`): `StrategistBaselineIncome` points every
  `StrategistBaselineIntervalSeconds` in `Match/default_gamemode.tres`, 10 every 5 s — 120 a
  minute, a four-rifleman wave about every hundred seconds with every node lost. A node pays 300 a
  minute on top, so the nodes still decide how big the waves are; they no longer decide whether
  there are any. The baseline is not in `round.income_paid` (§M6's observation, and the strategist
  reward's income term), which stays the nodes' alone: it is not something a policy earns.
- **Barracks defences** *(added after playtesting)*. Rounds kept ending up as the ground force
  parked on the barracks door, killing every unit the strategist paid for as it walked out. A
  barracks now carries its own guns and a mortar (`DefenseMount`, [`NETCODE.md`](NETCODE.md)
  §10.4): free, bottomless, unkillable, and not units, so they count for nothing in the defeat
  condition above. The gun has to see you, turn to you and has a reaction to beat; the mortar needs
  none of that and drops a shell where you were standing, which is what makes camping behind cover
  by the door as costly as camping in the open. Nothing new is on the wire — their rounds are
  ordinary spawn records under a third range of `OwnerId` — and the one real cost is to the map:
  **the ~100 m ring is a level-design constraint**. The ground spawn and every resource node go
  outside it, or the round turns into a ticket drain or a clock, and the Test map's barracks and
  third node moved to satisfy it. Ground bots wait at the edge of the ring rather than on the door.
- **Builders and structures** *(added after the barracks defences)*. §5 cut builder units from
  the first pass; they are back, but as the thing §5 did not cut — capture-by-presence is still
  the economy — so a builder does not mine, it **builds** ([`NETCODE.md`](NETCODE.md) §10.5). A
  fourth catalog unit (`Units/builder.tres`, 60 points, `4` to queue) puts up three structures from
  `Structures/*.tres`: a **pillbox** (150, 15 s) with a barracks-style gun that shrugs off rifle
  fire, a **sandbag wall** (25, 5 s) that is waist-high cover and nothing else, and a **sniper
  tower** (125, 14 s) with a marksman who sees and shoots to 90 m. With builders selected, `5`/`6`/`7`
  arm one and a right-click places it, facing the way the camera is turned; it is paid for on
  placement, goes up while builders stand next to it, and cannot finish while a ground-force body
  stands on it. Three decisions worth writing down: **a finished structure is world geometry on
  every peer** — a static collider on layer 1 — so movement, prediction, every sight line and every
  round stop against it with nothing taught a new layer, at the cost of a threaded navigation re-bake
  whenever one finishes or falls; **a structure is not a unit**, so it counts for nothing in the
  defeat condition, exactly as a defence does; and **its gun is a barracks gun** — `DefenseBattery`'s
  target, slew and fire now run over an `IGunPost` interface both implement, rather than a copy. The
  computer strategist keeps one builder and fortifies the nodes, and ground bots shoot a pillbox only
  when there is no unit to shoot.
- **Armour and the weapon locker** *(added after builders)*. The tank, the pillbox and the sniper
  tower are armour: small arms do nothing to them and only an explosive does
  ([`NETCODE.md`](NETCODE.md) §10.6). It is one number per definition, `BulletDamageScale`, which
  structures had and units now have, set to 0 on those three and applied by one rule
  (`Armour.DamageTaken`) to both. The answer is a **weapon locker** at the ground force's spawn: a
  tap of the use key beside it swaps the large weapon in hand for the next one — rifle, launcher,
  DMR — for the rest of that life. It is the use key's rather than a menu's so that bots, policies
  and scenarios use it as a person does, and it costs nothing on the wire but two spare bits of the
  snapshot's flag byte, which also, at last, tell a client which large weapon a respawn gave it.
  Ground bots now carry two launchers in six, hold their fire while the blast would reach a
  teammate or themselves, leave armour alone when they have no explosive, and let go of the trigger
  between shots with a weapon that fires on the press.
- **Resupply and the supply truck** *(added with the HTN bots' H5)*. Units heal inside a barracks'
  defended ring and within 12 m of a **supply truck** — a fifth catalog unit
  (`Units/supply_truck.tres`, 120 points, `8` to queue) — once nothing has hit them for three
  seconds, each at its own `RegenPerSecond` ([`NETCODE.md`](NETCODE.md) §10.7,
  [`HTN_BOTS.md`](HTN_BOTS.md) §8, D2). Nothing new on the wire: health was already in the unit
  snapshot.

### M6 — Agent API: headless play for external policies (3–4 days) ✅ *shipped*

Design: [`AGENT_API.md`](AGENT_API.md); how to train against it:
[`TRAINING.md`](TRAINING.md). An out-of-band control channel that lets a process which is
not a Godot client take a seat in a round — an RL policy on the ground, an RL policy in the
strategist's chair, or a coding agent running a scripted playtest. The reference point is
StarCraft II's `s2client-proto`.

**The learner is .NET, not Python.** [RLMatrix](https://github.com/asieradzk/RL_Matrix) is deep RL
in C# on TorchSharp and is already proven against Godot; the rest of this repository is C#, and a
training loop in a second language would mean a second toolchain, a second set of types for
`InputFrame`, and a second place for the observation layout to be wrong. `tools/Gdpyr.AgentClient`
is the protocol client and the `IEnvironmentAsync<float[]>` adapter (no TorchSharp),
`tools/Gdpyr.Trainer` is the learner, `tools/Gdpyr.Probe` is §3's divergence probe.

**Why it is cheap here.** Three of the four hard parts exist for other reasons.
`PlayerManager.SimulatePlayers` already resolves a character's intent from a source that is not a
socket (`Scripts/Net/PlayerManager.cs:246`), so a ground policy's action space **is** `InputFrame`
and not a parallel API that has to be kept honest against the human one. `ServerIssueOrder` /
`ServerQueueUnit` (`Scripts/Rts/UnitManager.cs:649`) already accept a command from a peer with no
client and run it through the same ownership checks a client's RPC gets. `VisibilityService`
already decides what a strategist is allowed to know, so the policy sits behind the human's fog
rather than behind a second one. And the simulation has **no RNG of its own** — every stochastic
thing in the game is a seeded hash, because M2 needed the shooter's client and the server to derive
the same shot (`Scripts/Sim/Spread.cs`).

- **Transport:** a loopback TCP listener, length-prefixed frames, JSON control plane, `float32`
  observations. `--agent-api [host:]port`, `--agent-token`. A non-loopback bind with no token is a
  fatal start-up error, and `deploy/gdpyr-server.service` never passes the flag: the agent socket
  can spawn players and reset rounds, and the box in [`DEPLOYMENT.md`](DEPLOYMENT.md) has a public
  address.
- **Seats:** an agent attaches to a bot seat rather than connecting as a peer. One branch in
  `BotDirector.Sample`, in the one class that already knows bots exist as a category; nothing
  downstream — `PlayerManager`, `CombatManager`, any client — learns a new concept. Attachment is a
  **lease**: a silent grace window falls back to `BotPilot`, and a closed socket releases the seat
  outright, so a crashed trainer cannot leave a body standing in the open or stall a round.
- **Ground observation and action:** self, weapon, the eight nearest contacts its own eyes have
  acquired, a 16-ray fan, the objective — and the twelve bytes of `InputFrame` back. Shipped as
  **145 floats, not 144**: the movement-state one-hot is seven wide because the FSM has seven
  states (150 since M11 appended the kit's five, `gdpyr-agent-obs-4`), and a client decodes by the schema `welcome` publishes rather than by this document. The
  radius-and-line-of-sight scan moved out of `BotPilot` into `Scripts/Bots/GroundSensor.cs` so that
  a bot's acquisition and a policy's observation are one filter and not two.
- **Time:** real time by default (mixed human/bot/policy rounds), plus a **stepped** mode that will
  not advance a tick until every attached seat has acted, which is what makes a regression test
  synchronous instead of sleep-and-hope. Stepped mode refuses to engage while a human peer is
  connected, because their clock would resync and the round would be unplayable. `step_mul` holds an
  action for K ticks (4 on the ground, 30 for a strategist).
- **Fairness ceilings on by default:** an attached seat is clamped server-side to `BotTraits`' turn
  rate, and a strategist to 8 commands a second. A policy that snap-aims is not playing the game
  people play, and a playtest against one measures nothing. `--agent-unbounded` and
  `--agent-omniscient` lift the clamps and the fog for research runs, are stamped into every
  observation and every trace, and make the playtest harness fail any scenario that asserts a win.
- **Events, not rewards.** The game emits kills, damage, units built and lost, node transitions,
  round outcomes; what to value is the trainer's business. That stream is also most of M8's CSV,
  which is the ordering argument for building it first.
- **Determinism is measured, not claimed.** `Scripts/Sim` is reproducible; `MoveAndSlide()` and
  `NavigationAgent3D` are not. A `state_hash` probe reports the tick at which two seeded episodes
  part company, and that number — not an assumption — decides how tightly M7's assertions may be
  written ([`AGENT_API.md`](AGENT_API.md) §3). **Measured, and the answer is "the first tick"**: not
  because the engine drifts that fast but because every stochastic decision in the game is a hash of
  the *absolute* server tick, which never rewinds, so `reset` starts a fresh round rather than a
  repeatable one (§3.1). **M7 decided not to re-key them** on ticks since the round started: it would
  not make an episode reproducible while the engine is the other half of the problem, and it would
  hand every episode the same bot noise at the same moment (`AGENT_API.md` §12.1). So the
  distributional assertion vocabulary is the contract for the strongest of reasons rather than as a
  precaution.
- **Done when:** an external process attaches to a ground seat on a headless server, plays a full
  round against the computer strategist, and its episode ends with the same `RoundSummary` a human's
  would — and when detaching mid-round hands the seat back to a bot without a hitch in the snapshot.
  **Done:** `gdpyr-train` plays a full round through the socket; the round ends `TimeExpired` with
  the tickets, units built and units lost a human's scoreboard would carry; detaching hands the seat
  straight back to `BotPilot`, and so does going quiet for half a second. Two defects the episode
  boundary surfaced were fixed with it: a round restart did not reset the per-player kill and death
  counters (so round two's scoreboard was a running total, and everyone respawned at a spawn point
  offset by a dead round's death count), and the bot backfill did not count an attached policy as
  somebody playing (so a training server filled neither side and handed the policy an empty map).

### M7 — Strategist policies and the playtest harness (2–3 days) ✅ *shipped*

The half of M6 that makes it useful to somebody who is not training a network.

- **Strategist observation and action:** 1,092 floats — its units, its barracks, the nodes, and the
  fogged contacts `VisibilityService` already decays into ghosts for the human — and a command list
  back through `ServerIssueOrder` / `ServerQueueUnit`. Two three-line additions for parity:
  `ServerCancelBuild` and `ServerSetRally`, because today's `Request*` pair assumes the local peer
  (`Scripts/Rts/UnitManager.cs:745`). **Shipped at exactly 1,092**, and it needed one protocol
  constant the design had not noticed: `SimConfig.MaxBarracks = 4`, because a barracks is named by
  its index on the wire and four observation slots against an unbounded map would have been an
  observation that lies. `UnitManager` warns and truncates past it, exactly as the resource nodes
  already did.
- **Optional feature planes:** a 32×32×4 grid — own units, contacts, node ownership, passability.
  Off by default; it is what makes a convolutional strategist policy possible at all. **Shipped as
  a strategist affordance only** — a ground policy's spatial signal is its ray fan — and with
  passability probed once per map rather than once per observation, because the map does not move.
- **Scenario files and assertions:** JSON, checked in beside the tests — seed, roster, scripted
  spawns, and a list of claims. `./scripts/playtest.sh Tests/Scenarios/<file>.json` exits 0 or 1 and
  prints a machine-readable summary on `--json`. **Shipped**, with the harness starting the server
  itself (the roster a scenario wants is in the scenario file, and a wrapper that read the JSON to
  build a command line would be a JSON parser written in bash), plus a `spawn` op so a scenario can
  put a rifleman and a target 100 m apart rather than waiting for a round to produce that situation.
- **The assertion vocabulary is distributional on purpose** — `between`, `percentile`, `over_seeds`,
  and deliberately no `assert_position_equals`. §3 of the design says why: this is a stochastic
  environment with a seeded core, and a suite that asserts trajectories is a suite that flakes.
  **Shipped, with the rule that decides what a sweep means written down once:** a comparison and
  `between` are per-episode invariants that have to hold in every seed; `percentile` and
  `over_seeds` are the two operators that talk about the distribution.
- **`tools/gdpyr_env/`:** a Gymnasium-shaped Python client in one module, `numpy` and nothing else.
  **Shipped**, and it is not a second implementation of the observation layout: it fetches the
  schema at the handshake, decodes by name, and refuses a `schema_version` it does not recognise.
- **The divergence probe:** two seeded 600-tick episodes in one process, `state_hash` compared per
  tick, first disagreement reported. Run it before writing assertions, not after. **It was, in M6,
  and the answer decided M7's open question** ([`AGENT_API.md`](AGENT_API.md) §12.1): the seeded
  hashes stay keyed on the absolute server tick and `reset` starts a fresh round rather than a
  repeatable one. Re-keying them on ticks since the round started would not make an episode
  reproducible — `MoveAndSlide()` and `NavigationAgent3D` are the other half of §3 — and it would
  hand every episode the same bot aim error and the same strafe at the same moment, which turns a
  twenty-seed sweep into twenty runs of one script.
- **Done when:** a coding agent with no Godot knowledge can add a scenario file, run
  `./scripts/playtest.sh`, and have a regression in ballistics, the economy or the win conditions
  come back as a failed assertion with the tick it failed on and a trace that replays.
  **Done:** three scenarios are checked in — rifle lethality at 100 m, contact acquisition over a
  three-seed sweep, and the strategist's economy — and the vocabulary they are written in is
  answered by `dotnet test` with no server and no engine (`Tests/ScenarioTests.cs`,
  `Tests/AgentObservationTests.cs`). The schema `welcome` publishes moved to
  `gdpyr-agent-obs-2` with them. **Not verified by running:** this branch was written in an
  environment with no Godot and no .NET SDK, so the three scenario files' numeric bounds are
  authored from the weapon and unit definitions rather than measured, and are the first thing to
  re-tighten on a machine that can run them.

### M7.5 — Training runs for both seats (1–2 days) ✅ *shipped*

M6 shipped a learner for the ground seat and M7 shipped the strategist *protocol* while explicitly
declining to choose a discretization for it ([`TRAINING.md`](TRAINING.md) §7). That left the
strategist trainable in principle and not in practice. This closes it, and adds the pieces a run is
actually judged by.

- **`list_units`, a new control-plane op** ([`AGENT_API.md`](AGENT_API.md) §7.5). The strategist
  observation carries positions and no unit ids; an `order` names ids. The join was the missing
  piece, and it is a call rather than fifteen more floats in the tensor because an id is not an
  input a policy should be learning from. Entry *i* is slot *i* of the observation's unit block:
  both walk `UnitManager` in registry order.
- **A strategist action space, reward and environment**, in the same three-file shape the ground
  seat has: `StrategistActionSpace.cs` (six discrete heads of eight, at most two commands a
  decision, a target grid fitted to the map rather than to the encoder's half-extent),
  `StrategistReward.cs` (the enemy ticket pool as the dense term, because it *is* the win
  condition) and `GdpyrStrategistEnv.cs`. All three are hypotheses in one readable file each,
  which is the posture `GroundReward` set.
- **Frame stacking** (`ObservationStack.cs`, `--history N`). Both seats are partially observed and
  RLMatrix does not expose a recurrent policy through this interface, so the shipped answer to a
  non-Markov observation is the cheap one ([`RL_ARCHITECTURE.md`](RL_ARCHITECTURE.md) §4).
- **Evaluation as a first-class thing.** `--episodes`, a win-rate summary counted over *decided*
  rounds rather than over episodes, a `--metrics` CSV, and `scripts/evaluate.sh`. The reward is a
  number this repository made up; the round outcome is the game's, and only one of them is a result.
- **Co-training on one server** (`scripts/train-selfplay.sh`, `--no-reset`, `--step-timeout`).
  Stepped mode already makes two learners a barrier rather than a race — the sim holds while any
  stepped session has no ticks outstanding — but `reset` ends the round for everybody, so exactly
  one process may own the episode boundary. `RL_ARCHITECTURE.md` §7 argues for doing this last,
  against frozen checkpoints, rather than first.
- **Done when:** `./scripts/train.sh --policy strategist` trains a policy that beats
  `BotStrategist` more often than a fresh one does, measured by `./scripts/evaluate.sh` over a
  seed sweep. **Not verified by running:** like M7, this branch was written in an environment with
  no Godot and no .NET SDK, so nothing here has been compiled or trained. The engine-free half —
  the action space, the reward, the observation stack — is covered by `dotnet test`
  (`Tests/StrategistActionSpaceTests.cs`, `Tests/StrategistRewardTests.cs`,
  `Tests/ObservationStackTests.cs`); the halves that need a socket and libtorch have not been run.

### M8 — Playtest instrumentation (1–2 days, then ongoing) *(was M6)*

- Per-round CSV dump: round length, ticket curve over time, strategist point curve, kills/deaths and
  positions, unit losses by type, time-to-first-contact.
- Post-round 3-question in-game survey.
- **This is the actual deliverable of the whole project.** "Is it fun" is answered by round-length
  distributions and whether people ask for another round, not by intuition.
- M6's event stream is most of the header row already ([`AGENT_API.md`](AGENT_API.md) §8), so what
  is left here is a writer and the survey rather than a second pass over the codebase. That is the
  reason the agent API was sequenced ahead of it — **and the reason it must not displace it.** An
  agent can tell you the round still ends; only people can tell you they want another one.

### M8.5 — Demos: recording a round and watching it back (1–2 days) ✅ *shipped*

Sequenced here rather than earlier because it is M8's other half: a CSV row says a round ended in
nine minutes with four tickets left, and a demo is the nine minutes. It cost a day because §3's tick
model had already paid for it — the simulation reads nothing but the recorded `InputFrame`, and
`PlayerManager.SimulatePlayers` is the one place a character's intent becomes one, so the journal is
a single line in the loop that already exists.

- A tagged, length-delimited container under `user://demos`, engine-free and total on read like
  every other codec here — header, records, writer, reader, summary, and a `dotnet test` suite over
  a `MemoryStream` that includes the truncated, spliced and hostile cases
  ([`DEMOS.md`](DEMOS.md) §2).
- Two kinds, decided by what the recording process actually has rather than by a setting: the
  authority journals every character's input and adds the snapshots it broadcast; a client records
  its own input and the packets it was sent ([`NETCODE.md`](NETCODE.md) §11).
- A `~` console — an autoload, so it is at the main menu as well as in the map — with `record`,
  `stoprecord`, `mark`, `demos`, `demoinfo`, `playdemo`, `stopdemo`, `demospeed`, `demopause` and
  `demofollow`. The command table and the line parser are engine-free and unit-tested; the part with
  a text box in it is not.
- `--record <name>` and `--playdemo <name>`, because a dedicated server has no console to type into.
- Playback re-runs the movement step over the journal at the full tick rate and lets the keyframes
  correct it — the arrangement §3.2 of the netcode design uses on a client, pointed at a file.

**Deliberately not in it:** projectiles and hit effects are not re-fired, the strategist's orders are
not journalled (they arrive as their own RPCs rather than as an `InputFrame`, so the one hook does
not see them), there is no scrubbing, and "a recorded round replays as the same round" is not
asserted anywhere — that assertion needs an engine, and the honest place for it is the playtest
harness, which already runs a seeded episode headlessly ([`DEMOS.md`](DEMOS.md) §6).

### M9 — Steam (deferred, 2–3 days when needed) *(was M7)*

Swap `TransportFactory` to a Steam `MultiplayerPeer`, add lobby create/join. Re-evaluate the options
in §2 at that time — that corner of the ecosystem moves.

### M10 — Vehicles that carry units (8–9 days) *built: V1–V7; its four scenarios pass in Godot, the listen-host and dedicated-server checks are outstanding*

The technical gets seats: units right-clicked onto it board until it is full, ride, and get out
when its card's **Unload** is pressed. A vertical take-off and landing **dropship** does the same
from the air. The design, decisions and milestones (V1–V7) are [`VEHICLES.md`](VEHICLES.md); it
lifts the "Dropships and troop carriers" cut in §5.

### M11 — Ground-force loadout: the locker panel, body armour and weight (~12 days) *L0–L8 built; engine-side checks partly taken*

`E` at the weapon locker opens a loadout panel instead of cycling the large weapon: a primary (or
none), nine pouches that each hold a spare magazine or a grenade, and no, light, medium or heavy body
armour. Every component weighs something and the total sets movement speed — the default kit moves
as today, a stripped one faster, a heavy one slower. Primary ammunition becomes finite, and a player
within a metre of a locker is resupplied with ammunition, grenades and armour. The design,
decisions (L-D1–L-D15) and phases (L0–L8) are [`LOADOUT.md`](LOADOUT.md); it changes §M2's loadout
and supersedes [`NETCODE.md`](NETCODE.md) §10.6's locker, which that section now describes.

Built: finite primary ammunition and a 32-byte player record (L1, `DemoFormat` version 4); one
validator for a kit, which a person's request, a bot's and an agent's `loadout` op all go through
(L2); body armour (L3); weight that sets speed (L4); resupply within a metre of the locker, paced
and locked out for three seconds after a hit (L5); the locker's panel and the death screen's editor
of the next spawn's kit (L6); HTN bots that rearm at the locker when dry, in kits for their roles,
`--bot-kits role` being the default (L7); and the ground observation's kit block,
`gdpyr-agent-obs-4` (L8). Each phase in LOADOUT.md §10 says what it ran and what it did not: no
listen-host or dedicated-server check by a person has been taken for any of them, L3's and L4's
scenarios first ran in L5's suite, and L8's engine-side checks — the suite against obs-4, the
legacy baseline's re-measure and a PPO smoke run — have not been taken.

### M12 — Vehicles the ground force drives (~20 days) *built: GV0–GV9; its sixteen scenarios and the engine checks pass in Godot, the checks by a person at the controls are outstanding*

A 4x4 technical — a sprung chassis, a mounted 12.7 mm gun, a passenger in the bed — and a
helicopter with a passenger in its door, driven and flown by ground-force players from their own
input frames and predicted on the driver's client as a character is; passengers fire their own
weapons from their seats. A kiosk beside the weapon locker puts one of each on a pad outside the
spawn bunker, and another 45 s or 90 s after it is lost. At 600 and 450 health, with bullets doing
0.15 and 0.2, they take 200 and 113 rifle hits; a direct hit by the tank's round destroys either.
Either kills a strategist's unit on foot that it strikes at 8 m/s or more, in its driver's name.
The design, decisions (GV-D1–GV-D17) and phases (GV0–GV9) are
[`GROUND_VEHICLES.md`](GROUND_VEHICLES.md); GV0–GV4 with GV6 are the 4x4 alone, about 14 days.

Built: the engine-free rules (GV1); the 4x4 on the authority, its springs over a test strip, the
seats and the use key, and the bunker made solid (GV2, GV5); the vehicles on the wire, fogged, and
predicted on the driver's client — 0.51 cm of error at worst, the record's resolution, on the
straight at 18 m/s over an 80 ms link (GV3, [`NETCODE.md`](NETCODE.md) §10.11); firing from the
seats from the pose each shooter's client drew, the hull's armour, the tank's direct hit, wrecks and
running units over (GV4); the helicopter flown over the arena and onto the bunker's roof, and the
barracks mortar no longer holding a target it cannot reach (GV5); the kiosk, its panel and its
timers (GV6); the agent API's `vehicle` and `list_vehicles`, the harness's vehicle spawns and seats,
eleven scenarios and demo version 5 (GV7); and HTN ground bots that ride with a person, with five
more scenarios (GV8).
Each phase in GROUND_VEHICLES.md §12 says what it ran and what it did not: `dotnet test` at 3,052,
the engine checks (`scripts/crew-vehicle-checks.sh`) as a listen host and as a `--server` process
with clients behind a relay standing in for `tc netem`, and the suite at 50 of 57, the seven that
fail being GV0's own. Nothing drawn — the vehicles, the chase camera, the kiosk's panel, a wreck —
has been looked at by a person, and none of it has run on a dedicated server over a real link.

### M13 — A level editor, and maps as data (~28 days) *built: LE0–LE9; the engine checks pass in Godot, the box and the checks by a person are outstanding*

An editor in the game. Terrain is a 241 × 241 heightfield over the 240 m field, raised and lowered
with brushes whose grade and radius are set, and textured by height and slope: water, sand, mud,
grass, stone. Prefabs — scenery, the pieces a round needs, strategist structures that stand when a
round starts — are placed upright, checked against what is already there, on ground levelled to the
average under them. Roads grade the ground they cross; bridge sections join end to end, floating or
on piers. A map made this way is a data file, not a scene: saved, cloned and exported from the
editor, named on the wire by its hash, fetched by a client from the server it joins, and given to a
dedicated server as a file. The design, decisions (LE-D1–LE-D25) and phases (LE0–LE9) are
[`LEVEL_EDITOR.md`](LEVEL_EDITOR.md); LE0–LE3 with LE7, about 14 days, is data maps played and
fetched with no editor yet. It lifts §5's "Multiple maps" cut, which [`MAPS.md`](MAPS.md)'s template
and the host panel's picker began to.

Built: the plan's ground measured in the engine, which changed it in four places — the collider is
triangle meshes and not a heightmap, which let rays through; walkable is 40° and not 45°; the 4x4 is
a road vehicle on such a map until its hull pitches with its chassis; and a correction is applied
from 2 cm (LE0); the terrain's rules engine-free, as `Scripts/Sim/Level/` (LE1); the map file, its
validator, undo and `tools/Gdpyr.MapTool` (LE2); a map played from its file — `--map`, `--practice`,
`Scenes/Maps/MapHost.tscn`, one bundled map, `hills` (LE3); the editor's shell and terrain tool —
**Map editor** on the menu and `--edit`, save, autosave, validate and test (LE4); its prefab tool,
structures that stand when a round starts, the buildable overlay and the deep check (LE5); its road
and bridge tools (LE6); a client fetching the map it lacks from its server on a transfer channel of
its own, the host panel's own maps, demo version 6 and the agent's `welcome` map (LE7); a dedicated
server given a map by `scripts/deploy-map.sh` and `maps/active`, or by the editor's **Publish** to a
server started with `--map-upload-token`, and told its next map, which it plays after a restart
(LE8); and the other documents — MAPS.md §6, LAN.md §3.4, NETCODE.md §7 and §12, DEMOS.md,
AGENT_API.md, DEPLOYMENT.md §3.1 and the README (LE9). Each phase in LEVEL_EDITOR.md §11 says what it
ran: `dotnet test` at 3,909, a script per phase that breaks each of its rules in turn to show a test
fails, and `scripts/level-editor-checks.sh`'s engine checks, on Godot 4.6 .NET, on four cores of a
cloud VM, every process on one machine. Nothing has run on the box or under its systemd unit, on two
machines, or been looked at by a person: the editor's screen, the menu's line while a map arrives,
and a player dropped when their server leaves for another map.

### M14 — Standing production, squads and squad orders (~12.5 days, 14 with fire teams) *built: SQ0–SQ7 and SQ9; SQ8, the optional fire teams, not built*

A strategist sets a barracks or a training structure to queue a given unit every N seconds while the
points last, with a side-wide pause and a reserve the rules may not spend below. Units are put in
squads 1–8, which outlive their orders, are selected and ordered by number, and take a rule's units
as reinforcements. A squad, or several together, is given a plain order as its standing command, or
told to **Take** a control point or **Assault** a point or a contact. Both gather at a staging point
and strike together, on the computer strategist's squad domain; an assault that is done holds the
point. Every request goes through the checks a click does, and nothing is added to the unit
snapshot, the order kinds or the agent observation. The design, decisions (SQ-D1–SQ-D19) and phases
(SQ0–SQ9) are [`SQUADS.md`](SQUADS.md).

Built: the prerequisites, with no change in the computer strategist — the digit keys matched
exactly, `StagingRules`, `SquadIntents` and the board at 16 slots (SQ0); standing production
engine-free, and the build queue's tag (SQ1); production on the server, its three requests,
`ServerProductionState` and the card's rule row (SQ2); the squad roster engine-free (SQ3); squads on
the server, the claim that keeps the computer strategist off a person's squad, the keys, the squad
bar and the minimap's numbers (SQ4); plain orders as a squad's standing command, the detach, and
reinforcement by rule (SQ5); Take and Assault on the commander's squad domain, gathering at a
computed or placed staging point and striking at 80 % or after 30 s (SQ6); the agent API's commands,
ops and events, the harness and five `squads_*` scenarios (SQ7); and the measurements and the
documents (SQ9). Each phase in SQUADS.md §11 says what it ran: `dotnet test` at 5,126, a named test
failing when each guard is removed, `--listen` rounds with the keys sent as input events,
`scripts/squad-take-checks.sh` (31 of 31 facts) and the five scenarios on seeds 1–5, on Godot 4.6
.NET on four cores of a cloud VM. SQ9 measured the cost against the same units on the same nodes
without squads: about 0.1 ms a tick for eight squads of eight on Take, executor included; the drill
took 0.042 ms a tick with all 16 board slots drilling, so its stagger stays at 10 ticks; and
`ServerSquadState` at 36 B/s to a strategist peer, 337 B at the largest. Not built: SQ8, the fire
teams for a person's assault (SQUADS.md §11 SQ8 says why). Nothing has been looked at by a person at
a display.

**Total: ~29–37 engineering days to end of M8.**

> **Renumbering, M6 onwards.** M6 and M7 were "Playtest instrumentation" and "Steam"; they are now
> M8 and M9, and the two new milestones took their numbers. Source comments that still say "M6's
> CSV" mean M8 and were updated on the same commit.

---

## 5. Scope cuts (deliberate — flag if you disagree)

| Cut | Rationale |
|---|---|
| ~~**Builder units** in the first pass~~ | Resource nodes captured by proximity test the same economy loop with far less code. **Builders were added after M5** (§M5, [`NETCODE.md`](NETCODE.md) §10.5), and the cut still holds where it mattered: they build structures, they do not harvest, and capture-by-presence is still the economy. |
| ~~**Dropships and troop carriers**~~ | Transport/logistics is a second system (load/unload, pathing, drop physics). Defer until the base loop is proven fun. **Built as M10** ([`VEHICLES.md`](VEHICLES.md), [`NETCODE.md`](NETCODE.md) §10.10): the technical carries four and a dropship eight. What the cut was about still holds in part: no computer strategist loads anything, and there is no drop physics — a dropship lands to unload. Its engine-side checks — the four vehicle scenarios and a listen-host round — have not been run. |
| Matchmaking, and any server list that is not a broadcast | Direct IP over Tailscale, and — since the main menu — LAN discovery on top of it: each server answers a broadcast query on UDP 7780–7783 with its name, port and roster ([`LAN.md`](LAN.md) §4). That is ~200 lines, one datagram each way, no registry and no service to run, and it covers the case the cut was really about: a room of people who should not have to be told an IP. It reaches the broadcast domain and stops there. Anything further away is still typed in, and matchmaking is still M9's problem. |
| Animation, audio, VFX beyond placeholders | Greybox. |
| Anti-cheat beyond server authority | Server authority is free and sufficient here. |
| ~~**Multiple maps**~~ | One map, iterated on. Map layout is a top-3 fun variable — iterate the one map instead of building three. **Lifted by M13** ([`LEVEL_EDITOR.md`](LEVEL_EDITOR.md), [`MAPS.md`](MAPS.md)): the host panel picks from the catalog's maps — the greybox and the bundled `hills` — and one's own, made in the game's map editor, which clients fetch as they join. What the cut was about still holds in part: no second map has been playtested by people, and the greybox is still the default every scenario but two plays. |

---

## 6. Risks

| Risk | Signal | Mitigation |
|---|---|---|
| **The core mechanic is asymmetrically boring** — a worse FPS attached to a worse RTS | Strategists stop volunteering for the strategist slot | Front-load M3/M4. Fog of war (M4) is what makes the strategist role a *game* rather than a spawn button — do not defer it. |
| `MoveAndSlide()` replay drift during reconciliation | Constant small corrections in the net HUD even when idle | All replayed ticks use the same fixed delta; restore position *and* velocity before replay; if drift persists, smooth visual error instead of snapping (`NETCODE.md` §3). |
| C# GC hitches at 50+ units | Frame spikes correlated with unit count | No per-tick allocation in unit/projectile paths; pooled projectiles; entity registry instead of scene scans. |
| ~~`MultiplayerSynchronizer` visibility gates *sync* but perhaps not *spawn*~~ | — | **Closed in M3.** Units replicate through a packed per-peer message (`NETCODE.md` §6.1), so a unit a peer is not told about has no node at all. M4 needed no spike: it applied the same filter to the player snapshot, which is now one packet per strategist rather than one broadcast. |
| Netick spike (M1) burns a day and is discarded | — | Timebox to 1 day, hard stop. |
| **Vehicles wedge on a navmesh baked for a rifleman** | Technicals and tanks stop on corners the infantry walks round | One region, one agent radius (§M5). Open ground hides it; the fix is a second region and a second bake per tier, and it is worth paying for only once somebody has watched a tank get stuck. |
| Realistic muzzle velocities make leading imperceptible | Players report shooting feels hitscan | See `NETCODE.md` §4.4: at 940 m/s a 6 m/s target at 100 m needs only 0.64 m of lead. Muzzle velocity is a **gameplay tuning knob**, not a realism constant — expect to run 200–400 m/s. |
| **The engine is not deterministic, so M7's playtests flake** | A scenario passes on one run and fails on the next with no code change | `Scripts/Sim` is reproducible and has no RNG at all; `MoveAndSlide()` and `NavigationAgent3D` are not. Measure the divergence with the `state_hash` probe **before** writing assertions, and keep the assertion vocabulary distributional — `between`, `percentile`, `over_seeds`, and deliberately no `assert_position_equals` (`AGENT_API.md` §3). |
| **The agent socket is remote control of the game server** | — | Loopback bind by default; a non-loopback bind with no token is a fatal start-up error; `deploy/gdpyr-server.service` never passes `--agent-api`. The one inbound rule in `DEPLOYMENT.md` §3 stays the one inbound rule. |
| **A policy that snap-aims is not the game people play** | Playtests against an agent stop predicting anything about playtests with people | Turn rate and command rate are clamped **server-side** to `BotTraits`' numbers for every attached seat; lifting them needs `--agent-unbounded`, which is stamped into every observation and every trace and fails any scenario asserting a win (`AGENT_API.md` §7.3). |
| **Agent throughput is 60 Hz of wall clock per instance** | A training run wants more episodes than a box produces | Parallel headless instances first — measure with the debug HUD's server-frame-time row. Acceleration inside one instance is blocked on `MoveAndSlide()` reading the engine's physics delta (`Scripts/Fps/fps_controller.cs:343`), which is a netcode change; timebox it and only after parallelism is proven insufficient. |
| **The agent API displaces the playtests it was meant to support** | M8 keeps slipping because the regression suite is green | An agent can tell you the round still ends; only people can tell you they want another one. M8 is still the deliverable, and M6's event stream exists to make it cheaper, not optional. |

---

## 7. Immediate next actions

M0 through M5 are done. M3 shipped the strategist camera and box selection, the four orders, the
`Unit` FSM over `NavigationAgent3D`, unit weapons through the same `ProjectileSim` players use,
the barracks build queue and the strategist's point pool, team selection with a two-strategist cap,
and the packed unit replicator the deviation in §M3 describes. It also closed the two items M2 left
open for whichever milestone needed them: **accuracy cones** (`NETCODE.md` §4.5 — seeded, so the
predicted tracer still matches) are in, authored at 0° for every player weapon and 2.5° for
infantry.

M3.5 made one person enough to run a round: bots backfill both sides while anybody is connected and
stand up again as people arrive. M4 put the fog in front of the strategist — a ground-force player
is in a strategist's packet only while one of the strategist's units has them in sensor range with
a clear line, and what is left behind is a decaying ghost rather than nothing.

M6 opened the agent channel: a process that is not a Godot client can now take a bot's seat on the
ground, be handed 145 floats of what that seat's own eyes have picked up, and hand back the same
twelve bytes of `InputFrame` a person's client sends — behind the same fog, the same turn-rate
ceiling and the same ownership checks. The learner is .NET rather than Python
([`TRAINING.md`](TRAINING.md)): `tools/Gdpyr.AgentClient` is the protocol and the
`IEnvironmentAsync<float[]>` adapter, `tools/Gdpyr.Trainer` runs RLMatrix's PPO or DQN over one or
more headless servers, and `tools/Gdpyr.Probe` is the divergence probe whose answer
([`AGENT_API.md`](AGENT_API.md) §3.1) M7's assertions were written against.

M7 finished the other half: a policy can now take the strategist's chair behind the same fog a
person is behind (1,092 floats out of `VisibilityService`, a command list back through the same
`ServerIssueOrder` a person's RPC lands in), and a coding agent with no Godot knowledge can add a
JSON scenario, run `./scripts/playtest.sh`, and get back a failed assertion with the tick it failed
on and a trace that replays. It also answered the one question M6 left for it
([`AGENT_API.md`](AGENT_API.md) §12.1): the seeded hashes stay keyed on the absolute server tick,
so `reset` labels an episode rather than reproducing one, and the assertion vocabulary is
distributional because that is what this environment is.

M5 gave both sides something to do with the map. The strategist's points are a rate rather than a
pool: three nodes pay for being held and stop paying the moment a rifleman stands on one, which is
the first reason the ground force has had to leave a firefight and walk somewhere. The catalog grew
the two tiers the fog argued for — a technical that sees 70 m and shoots to 50, and a tank that
survives being shot at — and the ground force got heavy guns it can pick up, carry, put down and
feed. The round can be lost from either side: at zero tickets, or on the clock. (M5 shipped a
third way, the strategist with no points, no units, nothing building and no ground; it was
retired for a baseline income that always pays for another wave — §M5.) It ends on a scoreboard
and restarts itself.

The front door came last: a main menu that lists the servers on this network and a panel that asks
which side you want before a round puts you anywhere. Both are deliberately small. The browser is
one datagram each way on its own UDP socket ([`LAN.md`](LAN.md) §4) and reaches the broadcast domain
and no further — the matchmaking in §5 is still cut. The role menu needed no new team and no wire
change: a person who has not answered is simply not alive, which the simulation has meant "keep the
look angles and ignore the rest" since M1, and the answer rides the `ClientSelectTeam` M3 already
had. `F1` / `F2` still work and mean the same thing. What the menu did cost is an entry point: the
map is no longer the main scene, so `Session` gates the tick loop until the map is in the tree, and
a command line that names a mode goes straight through before a widget is built.

1. **Play a round and watch the three node numbers before anything else.** 25 points every five
   seconds, twice, plus 35 from the middle, is 510 points a minute with everything held — ten
   riflemen a minute, against `StrategistTickets = 1000` of starting capital. That is a guess made
   at a text editor. The question a playtest answers first is whether the ground force ever *goes*:
   the debug HUD's `nodes` row says how many are contested, and "0 contested" for twenty minutes
   means the economy is decoration and the numbers are too small to be worth a walk.
2. **Watch whether the tiers get built, and whether the tank is a mistake.** 400 points and 22
   seconds is eight riflemen and most of a minute, and `StrategistBrain.TryChooseTier` will not buy
   one until three riflemen are already out. A tank that six players cannot deal with makes the
   round a foregone conclusion; one they melt in ten seconds makes the tier a trap the strategist
   only falls into once. Both are findings; the fix in either direction is `Units/tank.tres` and
   nothing else. Since armour ([`NETCODE.md`](NETCODE.md) §10.6) only grenades hurt it: 700 health
   is eighteen direct hits of 40, or about eight that land at its tracks for up to 90, at one every
   four seconds per launcher — so watch how many people walk back to the locker, and whether a
   grenade striking the hull doing less than one at its feet reads as a bug to them (it is M2's
   rule, `CombatManager.Explode`, and changing it changes a direct hit on a player too).
3. **Watch whether anybody mounts a gun, and whether anybody ever carries a can.** The whole
   emplacement loop is two guns, four cans and a walk, and the debug HUD's `guns` row counts all of
   it. "0 cans spent" across a session means the belt is too big, the walk is too long, or a gun is
   simply not worth standing behind while twenty riflemen are shooting at it — and which of the
   three it is decides whether the feature is tuned or cut.
4. **Verify the economy and the guns on the real server, not on a listen host.** Both are
   server-authoritative state on reliable messages, so a listen host proves only that the rules are
   right. What it cannot show is a mount that takes a round trip to happen (`NETCODE.md` §10.2) or
   a carry whose speed the client mispredicts for that long. Two machines and the EC2 box is the
   only test that answers whether either is annoying.
5. **Still open from M2: a full hitbox rewind for projectiles** (§4.3's "upgrade" — the ring is
   built and melee uses it, projectiles still use the cheap spawn-time advance). Nothing since has
   needed it, and units deliberately keep no history at all (`NETCODE.md` §5).
6. **Run the three scenarios on a machine with Godot, and re-tighten their bounds.** M6 and M7 are
   in, but this branch was written without a Godot binary or a .NET SDK, so
   `Tests/Scenarios/*.json` carry numbers authored from `Weapons/rifle/rifle.tres` and
   `Units/infantry.tres` rather than measured ones. `./scripts/playtest.sh Tests/Scenarios/*.json`
   is the whole check. Still outstanding from M6's own list: measure how many headless instances
   fit on one box, from the debug HUD's server-frame-time row, before anyone plans a training run
   around a number nobody has taken.
7. **M8 — playtest instrumentation.** It is the actual deliverable of the whole project, and M5
   just made most of its columns exist: round length, outcome, ticket curve, the strategist's
   income against their spending, units built and lost by tier, nodes held over time, cans spent.
   `ScoreboardCodec`'s `RoundSummary` is already half the CSV's header row, and M6's event stream
   (`AGENT_API.md` §8) is most of the rest. It was renumbered from M6, not deferred: it still ends
   the project.
8. **Open the menu on two machines and watch the list fill.** The browser and the role menu were
   written without a Godot binary, like the scenarios in item 6: they compile and their codec and
   their team rules are unit-tested, but nothing has drawn a widget or put a datagram on a wire.
   What to check, in order: a host appears in the other machine's list within a refresh or two
   (§4.1 of [`LAN.md`](LAN.md)); a second host on the same machine takes 7781 and both rows show;
   joining from the list lands in the same round joining by address does; the role panel is up
   before anybody is on the field and again after the intermission; and answering it with the mouse
   leaves the pointer where the side you picked wants it. Wi-Fi with client isolation and a machine
   with a Docker bridge are the two environments most likely to embarrass the list.
9. **Watch whether anybody builds, and what the ground force does about it.** Builders and
   structures ([`NETCODE.md`](NETCODE.md) §10.5) were written with every number authored rather
   than played: a pillbox's 700 health against nothing but grenades since armour, a wall's 25
   points, a tower that kills at 80 m in 3.4 s. The debug HUD's `structures` row counts what is
   standing, what was built, what was lost and how many navigation re-bakes that cost. "0 built"
   across a session means the feature is unused; a pillbox nobody walks back to the weapon locker to
   answer means the locker is too far or the launcher too weak against 700 health; and a re-bake
   count much higher than the built count means sites are being knocked down as fast as they go up.
   `Structures/*.tres` is the whole dial.
10. Four smaller things earlier milestones left where they were: a unit hit is tested against its
   *current* capsule rather than a rewound one (justified in `NETCODE.md` §5); the strategist HUD
   can only build from barracks 0 — the RPCs take an index, the three build keys still send zero,
   and the computer strategist already uses every barracks on the map, so the gap is only in the
   human's UI; the ground force is not fogged at all, which is a deliberate cut with a reason
   (§6.2) rather than an oversight; and one navigation mesh serves all three tiers (§M5), so a tank
   paths like a rifleman and is wider than one.

---

## Sources

- [Godot 4.6 release notes](https://godotengine.org/releases/4.6/)
- [Netick for Godot](https://kakr.itch.io/netick-for-godot)
- [netfox](https://foxssake.github.io/netfox/latest/) · [NetfoxSharp](https://godotengine.org/asset-library/asset/3945)
- [expressobits/steam-multiplayer-peer](https://github.com/expressobits/steam-multiplayer-peer) (development paused, Dec 2025)
- [craethke/steam-multiplayer-peer-csharp](https://github.com/craethke/steam-multiplayer-peer-csharp)
- [OverfortGames/SteamNetGodot](https://github.com/OverfortGames/SteamNetGodot)
- [GodotSteam](https://github.com/GodotSteam/GodotSteam)
