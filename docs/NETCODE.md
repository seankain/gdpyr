# gdpyr — Netcode & Simulation Design

Technical companion to [`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md). Model:
**server-authoritative fixed-tick simulation, client prediction for the local character and the
crew vehicle it drives only, snapshot interpolation for everything else, server-side lag
compensation.**

---

## 1. Authority model

| Entity | Simulated on | Client behaviour |
|---|---|---|
| Local FPS character | Server (authoritative) + owning client (predicted) | Predict, reconcile, replay |
| Remote FPS characters | Server | Interpolate between snapshots (~100 ms behind) |
| Crew vehicles — the ground force's 4x4 and helicopter (§10.11) | Server (authoritative) + the driver's or pilot's client (predicted) | The driver predicts, reconciles and replays it as it does its character; everybody else interpolates it. A seated body is pinned to its seat on the vehicle as drawn, not reconciled |
| Projectiles | Server (authoritative hits) | Deterministic replay from spawn parameters — see §4 |
| RTS units | Server only | Interpolate; never predicted |
| Strategist commands | Server | Immediate local UI acknowledgement, no prediction |
| Resource / ticket / point state | Server | Replicated on change |

Nothing a client says is trusted except its `InputFrame`, and even that is range-clamped on arrival
(move axes to [-1,1], look delta to a sane per-tick maximum, fire rate enforced server-side).

---

## 2. Time

- Simulation tick: **60 Hz**, in `_PhysicsProcess` only. `Engine.PhysicsTicksPerSecond = 60`.
- The server owns tick index `T_s` (a `uint`, wraps in ~2.2 years at 60 Hz — ignore).
- Clients estimate `T_s` from a ping/pong RTT probe every 0.5 s, then run their *input* clock ahead
  by `RTT/2 + jitterBuffer` so inputs arrive just before the server needs them, and run their
  *render* clock behind by ~100 ms so remote entities always have two snapshots to interpolate
  between. This is the standard two-clock arrangement; do not try to collapse it into one.
- The server reports, per client, the depth of its input buffer. The client nudges its clock
  ±1 tick when the buffer drifts outside 2–4 frames. Show this in the net HUD.

```
client input clock   ──►  T_s + RTT/2 + jitter     (inputs land slightly early)
server sim clock     ──►  T_s
client render clock  ──►  T_s − ~100 ms            (interpolation window)
```

---

## 3. Local character prediction

### 3.1 Required refactor

`fps_controller` currently reads `Input.GetVector(...)` inside `UpdateInput`
(`Scripts/Fps/fps_controller.cs:108`) and each `*State.Update` polls
`Input.IsActionJustPressed`. Replace with:

```csharp
public struct InputFrame
{
    public uint  Tick;
    public sbyte MoveX, MoveZ;   // quantized [-127,127]
    public ushort Yaw;           // quantized 0..65535 over 2π
    public short Pitch;          // quantized over ±π/2
    public ushort Buttons;       // jump, crouch, sprint, fire, ads, reload, use, melee, swap1..3
}
```

and make movement a pure function of `(state, input, dt)`:

```csharp
public static CharacterState Step(CharacterState s, in InputFrame input, float dt);
```

The FSM stays — `State.Update` takes an `InputFrame` instead of polling `Input`, and
`StateMachine` is driven from `_PhysicsProcess`, not `_Process`. Viewmodel sway
(`WeaponInit.SwayWeapon`) stays on the render frame; it is cosmetic and must not feed the
simulation.

### 3.2 Loop

```
client tick N:
    sample InputFrame  ─► ring buffer[N]
    apply Step(localState, input[N])           // predicted
    send {N-2, N-1, N} unreliable              // 3-frame redundancy, ~48 bytes

server tick N:
    pop input[N] for each client (repeat last frame if starved)
    Step(state, input)
    record hitbox transforms into history ring (§5)
    broadcast snapshot {tick, per-player state}

client receives snapshot for tick K:
    rewind local state to server state at K
    replay Step() for inputs K+1 .. N          // typically 6–12 ticks at 100ms RTT
    if |replayed - previously predicted| > 1cm : count a misprediction (HUD)
```

`MoveAndSlide()` is re-run during replay. It is deterministic enough for this *provided every
replayed tick uses the same fixed delta* (it does — it reads the physics step internally) *and*
position **and** velocity are both restored before replay. If residual drift shows up as constant
micro-corrections while standing still, do not chase determinism: apply the correction to the
simulation immediately but decay the *visual* offset over ~100 ms so the camera never snaps.

### 3.3 Remote characters

Buffer the last ~0.5 s of snapshots per remote player; render at `now − 100 ms` by interpolating
position and yaw between the two bracketing snapshots. Extrapolate for at most 2 ticks on packet
loss, then freeze. No prediction, no physics.

---

## 4. Ballistics

### 4.1 Port

`pyrrhic/Assets/Scripts/NPC/Weapons/BallisticArc.cs` contains `IntegrationMethods.Heuns`,
`BulletPhysics.CalculateBulletDragAcc`, `CalculateBulletLiftAcc` and `BulletData`
(originally from Erik Nordeus' Unity ballistics tutorial). It is pure math; the port is a
`UnityEngine.Vector3` → `Godot.Vector3` substitution and a move into `Scripts/Sim/Ballistics.cs`.

Drop the `BallisticArc` class itself — precomputing a `List<BallisticArcPoint>` per shot allocates
heavily. Step the integrator live instead.

### 4.2 Analytic projectiles, not rigid bodies

A projectile is **data, not a replicated node**:

```csharp
public struct ProjectileSpawn
{
    public uint    Id;
    public uint    SpawnTick;
    public int     OwnerId;
    public Vector3 Origin;
    public Vector3 Direction;
    public byte    ProjectileDefId;   // mass, radius, BC, muzzle velocity, damage
}
```

Given the spawn record every peer reproduces the identical trajectory with the same integrator.
Per-tick transform replication for bullets — the `PyrProjectile` rigid-body approach in pyrrhic —
is what makes 50 units × automatic weapons unaffordable. One 20-byte spawn message replaces it.

Per server tick, for each live projectile:

```
p1 = Heuns(p0, v0, dt)                         // integrate one tick
hit = IntersectRay(p0 → p1, mask)              // segment cast: no tunnelling at 900 m/s
if hit: resolve damage server-side, broadcast ProjectileHit{Id, point, surface}
if lifetime > max or below kill plane: expire
```

`IntersectRay` on `PhysicsDirectSpaceState3D` is the correct primitive; a 940 m/s round travels
15.7 m per 60 Hz tick, so anything but a segment cast will miss thin geometry and players.

### 4.3 Making it feel instant

- **Shooter**: on trigger pull, spawn a purely cosmetic local tracer immediately from the same
  integrator, and fire the `FireRequest` RPC. When the authoritative `ProjectileSpawn` arrives,
  drop the cosmetic one.
- **Other clients**: receive `ProjectileSpawn` with `SpawnTick` and fast-forward the trajectory to
  their current render tick before displaying it.
- **Lag compensation (prototype)**: on spawn, the server advances the projectile by the shooter's
  one-way latency. The shot then arrives where the shooter aimed. Favours the shooter; this is the
  Halo/Battlefield behaviour and it is one line of code.
- **Lag compensation (upgrade)**: full rewind — test each projectile step against hitbox positions
  at `now − shooterLatency` from the history ring (§5). Build the ring buffer in M2 even if you do
  not use it yet; it is ~80 lines and retrofitting it later is unpleasant.

### 4.4 Muzzle velocity is a gameplay knob, not a realism constant

Vacuum lower bounds (drag only makes flight time and drop *larger*), perpendicular target at
6 m/s sprint:

| Muzzle velocity | Range | Time of flight | Drop | Required lead |
|---|---|---|---|---|
| 940 m/s (real 5.56) | 100 m | 0.106 s | 0.06 m | 0.64 m |
| 940 m/s | 200 m | 0.213 s | 0.22 m | 1.28 m |
| 400 m/s | 100 m | 0.25 s | 0.31 m | 1.5 m |
| 400 m/s | 200 m | 0.50 s | 1.23 m | 3.0 m |
| 250 m/s | 100 m | 0.40 s | 0.79 m | 2.4 m |
| 250 m/s | 200 m | 0.80 s | 3.14 m | 4.8 m |

At realistic velocities and prototype engagement ranges, drop is centimetres and leading is under
one body width — the ballistics work is invisible. If travel time and target leading are meant to be
a *skill expression*, expect to run 200–400 m/s. Expose muzzle velocity, mass, radius and drag on the
`ProjectileDefinition` resource and tune them from playtests.

M2 ships in that band on purpose: 320 m/s for the pistol, 340 for the rifle, 400 for the DMR and
90 for the launcher. All four are guesses until someone has tried to lead a sprinting player with
them.

One correction to the port: the resource field is `DragCoefficient`, the dimensionless C_d of the
drag equation — *not* a G1 ballistic coefficient. `BallisticArc.cs` passed a G1 BC into that slot,
and the two are different quantities, so doing the same would have silently mis-scaled drag.

### 4.5 Accuracy cones

M3 added the second tuning knob the plan's §7 asks for: a half-angle cone about where the shooter
aimed (`Scripts/Sim/Spread.cs`). It is seeded, not random — the seed is
`(ownerId, weaponId, shotIndex)`, and `shotIndex` is advanced inside the deterministic weapon step,
so the server and the owning client derive the same offset for the same round without exchanging a
byte, and the predicted tracer of §4.3 stays on the authoritative line.

Directions are uniform over the spherical cap rather than over the angle: sampling the angle
uniformly piles shots into the middle and makes a wide cone behave like a narrow one.

All four of M2's weapons author **0 degrees** and are therefore unchanged. Cones are a unit
property in M3 (`UnitDefinition.AccuracyConeDegrees`, 2.5° for infantry) because that is what the
milestone needed them for; widening a player weapon is a playtest decision, not a side effect of
the mechanism arriving.

### 4.6 Tests (`Tests/`, no engine required)

- Zero-drag integration matches the closed-form `p(t) = p₀ + v₀t + ½gt²` within 1e-3 over 2 s.
- With drag: speed is strictly decreasing; drop is strictly increasing with range; flight time
  exceeds the vacuum solution.
- Integrator is step-size stable: 1 ms vs 0.5 ms steps agree within 1 cm at 300 m.
- Determinism: same spawn record → bit-identical trajectory across 1000 runs.

### 4.7 Aiming down the sights

The `Ads` bit has been in `InputFrame` since M1 and unread until now. What reads it is
`Scripts/Sim/Ads.cs`: a pure step over `(state, stats, input)`, exactly as `WeaponSim` is, that
counts how many ticks of a weapon's raise have elapsed. Held is up, released is down, at the same
rate in both directions, and a swap mid-raise keeps *how far up* the sights are rather than how many
ticks of the last weapon's raise that took.

Nothing authoritative reads the result yet — no accuracy cone narrows, no movement slows — so **the
aim state stays off the wire**. It needs to be there anyway rather than on the render frame, for two
reasons:

1. What it decides is what the local player sees: the camera's field of view, where the viewmodel is
   held, whether the scope's surround is up, and how far the mouse turns them. All four are
   presentation, and all four read the *recorded* frame, so a paused, dead or role-choosing player's
   sights behave like everything else that reads an `InputFrame` (§3.1) — a player killed behind an
   optic lowers it over the same ticks they raised it, because their frame becomes look-only.
2. The server steps it for every player anyway, from the inputs it already has, so the day something
   authoritative does want to know whether a shot was aimed, the number is there and both ends
   already agree on it without a byte being added to the snapshot.

**Zoom and look sensitivity move together.** Magnification is defined as the ratio of the two
tangents — `tan(hip/2) / tan(aimed/2)` — and `LocalInputSampler` divides sampled mouse motion by
whatever magnification is in force, so a pixel of travel is worth the same distance on screen at
every power. It is a change at the device end of the boundary and on the right side of it: what
reaches the simulation is still an absolute, quantized angle, and the sights the scale came from were
themselves advanced from a recorded frame.

---

## 5. Hitbox history

Server-side ring buffer, 500 ms (32 ticks at 60 Hz, a power of two so the index is a mask), per
damageable entity: the capsule plus the tick index. Fixed-size array, no allocation.

Built in M2 (`Scripts/Sim/HitboxHistory.cs`). **Melee already rewinds through it** — a swing is
instantaneous, so testing it against where the attacker's client saw the target is exactly right.
Projectiles do not: they use §4.3's cheap compensation instead, and moving them to a full rewind is
the upgrade this ring exists to make cheap.

RTS units keep no history and are tested against their current capsule. They have no client whose
view of them a hit has to be validated against, and at 4.5 m/s the half second this ring holds is
worth two metres of a capsule 0.8 m wide — which is to say, a rewind against a unit would change
the answer more often than it corrected it. Player hits are resolved against these capsules in
engine-free code (`Scripts/Sim/Hitbox.cs`), not by a physics query, which is why characters moved
to their own collision layer in M2 — a projectile's world query must not find them. Also the single
best debugging aid you will have: dump it on a disputed kill.

---

## 6. RTS replication and fog of war

### 6.1 Units

**M3 took the custom packed replicator, not `MultiplayerSpawner` + `MultiplayerSynchronizer`.**
One unreliable message at 20 Hz carrying an array of `{id, def, quantized pos, yaw, body, flight,
health%, turret}` — the body byte is state, team, whether the unit is aboard and its posture, the
flight byte how an aircraft is flying, the turret byte a turret's yaw against its hull (below) — 15
bytes each, 965 bytes for a full field of 64 — plus a reliable
spawn and despawn per unit per life. `Scripts/Sim/UnitSnapshotCodec.cs`, decoded into a `SnapshotInterpolator` per unit,
the same one remote characters use. Units never simulate on clients.

The original plan said to use the built-in nodes because they would be the least code. In this
codebase they are not, and there were three reasons to change:

1. every other message here is already a hand-packed codec with a total decoder and a unit test, so
   a second replication mechanism alongside them is a second set of rules to remember;
2. the fog of war in §6.2 is a filter over *which records go in which peer's packet*, which is a
   loop bound in the broadcast and a per-node API call in the alternative — M4 put that filter on
   the player snapshot rather than on this one (§6.2 says why), and it is the same loop in the
   same shape;
3. it closes the risk the plan flags against the built-in route — that per-peer visibility gates
   synchronization but perhaps not spawning — because a unit a peer is not told about has no record
   in its packet and therefore no node. M4 does not need the spike.

Cost: ~180 lines of codec and roster plumbing, and a manual roster replay to joining peers.
Budget check at 50 units: 50 × 15 B × 20 Hz ≈ **15 KB/s** per client (19.2 KB/s at a full 64),
against the ~25 KB/s §7 budgets for everything.

**Passengers cost nothing extra** ([`VEHICLES.md`](VEHICLES.md) §6). The body byte packs the state
in bits 0–1 and the team in bit 2; bit 3 says the unit is riding in a vehicle. A passenger's yaw
field carries its vehicle's id instead of a heading, and its position is the vehicle's. A record
marked aboard that names vehicle 0 decodes as a unit on foot, so decoding stays total.

**Posture** ([`TACTICS.md`](TACTICS.md) §5.8) is bits 4–5 of the body byte: 0 standing, 1 crouched,
2 and 3 reserved and read as standing; bits 6–7 are spare. A crouched unit is drawn, collides and is
hit as its crouched capsule. The **flight byte** is an aircraft's phase in bits 0–1 (0 grounded, 1
taking off, 2 cruising, 3 landing) and in bit 2 whether it is holding for want of a landing spot;
bits 3–7 are spare, and it is 0 for everything that does not fly. These were one byte until T3 of
the tactics plan — state, team, aboard, phase and cannot-land in 13 bytes, with one bit spare — and
the record grew a byte rather than squeeze a posture into it (`UnitBodyFlags`, `UnitFlightFlags`;
`DemoFormat.Version` 3).

**The turret byte** ([`UNIT_MODELS.md`](UNIT_MODELS.md) §4) is byte 14: a turret's yaw against its
hull over a whole turn, 256 steps of 1.4° (`Quantize.TurretYawToU8`), decoded either side of
straight ahead. The tank's hull faces where it is going and its turret what it is shooting at, and
a client has no other way to know the second. It is 0 for every unit without a turret and on a
passenger's record. The record grew from 14 bytes to 15 for it (`DemoFormat.Version` 7).
Riders stay in the packet: leaving them out would make demo playback despawn them and freeze live
puppets, visible, where they boarded.

A client applies the new state with three rules. What a unit is doing — alive, aboard, flying — is
taken only from a packet at or after the newest it has applied, though every packet still feeds the
interpolators: an unreliable packet arriving late would otherwise show a passenger who boarded a
moment ago, for one interval. (A packet more than five seconds older than the newest is a different
server's clock, and resets it.) Getting in and out happens at the render clock, not at decode — the
drawn transform is `InterpolationDelayTicks` behind — and a unit getting out has its samples from
before then dropped, so it appears where it got out instead of sliding from the truck. And a puppet
made by `ServerSpawnUnit`, which says nothing of riding, is hidden and solid to nothing until its
first record, which is applied whole whatever it says: a passenger never flashes visible to a peer
that joined while it was aboard. Each vehicle's passenger count on a client is the number of records
in the newest snapshot that name it; units are never fogged or truncated, so it is exact.

### 6.2 Fog of war

Fog of war is an **anti-cheat property, not a shader**. If the strategist client receives the
position, a modified client can display it. Filter on the server.

**M4 shipped it as a filter over the *player* snapshot**, not the unit one. §6.1 chose the packed
replicator partly to make this a loop bound rather than a per-node API call, and it is — but the
loop it turned out to be bound in is `PlayerManager.BroadcastSnapshot`, which is where the asymmetry
actually lives. Every unit on the field is the strategist's, so filtering `UnitSnapshot` per peer
would hide nothing from the side that owns them; the only thing it could hide is the strategist's
army from the ground force, and a unit blinking out of an FPS at forty metres because a 7.5 Hz
sphere test said so is a worse defect than the radar it would be closing. Units stay one broadcast.

What ships:

```
// VisibilityService, server-only, every SimConfig.FogRefreshIntervalTicks (8 ticks, 7.5 Hz)
sensors.Clear();
foreach (var unit in strategistUnits)      sensors.Add(unit.EyePosition, unit.SensorRadius);
foreach (var player in groundForcePlayers) contact[player] = sensors.Sees(player.Chest)
                                                             && anyClearLineOfSight(player.Chest);
// then, per peer, at SnapshotRate:
RpcId(peer, ServerSnapshot, Encode(tick, recordsVisibleTo(peer)))
```

- **Visibility is a property of the side, not of a peer.** Two strategists share an army and
  therefore share its eyes, so this is one recomputation and one `IsVisible` table however many
  strategists are seated.
- **Three records always go in a strategist's packet**: their own (their prediction is reconciled
  against it and their health comes from it), every other strategist's, and every visible
  ground-force player's. Everything else is a record that is not written.
- **Sensor radius lives on `UnitDefinition`** (45 m for infantry); different unit types get
  different radii, and that is the lever that makes scouting a real decision.
- **Line of sight is bounded, not free.** Fifty units may cover one player; only the
  `FogLineOfSightCandidates` nearest are asked whether a wall is in the way
  (`VisionField.Gather`), because each answer costs a ray against the physics world. Six players
  against three candidates at 7.5 Hz is ~135 rays a second, against ~2 250 for testing every
  sensor that covers.
- **Projectile messages are filtered by where they happened**, not by who fired them. A tracer
  leaving a muzzle says where somebody is just as loudly as a position record, and a flanker who
  opened fire would otherwise light themselves up on the strategist's screen from across the map.
  The test is `VisibilityService.Covers` — range only, no ray: gunfire thirty metres from a
  rifleman is something the man on the ground notices whether or not there is a wall between them,
  and a ray per shot would be a ray per shot. It falls out of this that a unit's own shots and hits
  on a unit are always sent, because the unit is a sensor standing at that point.
- **A client is never told it has lost contact.** There is no message for it, and none is needed:
  a snapshot carries the whole of what its peer may see, so a record missing from a packet that
  *arrived* was withheld on purpose. `Fog.IsLost` measures each peer's newest record against the
  newest packet the client has decoded, which makes the inference exact rather than a latency
  guess — a lost datagram takes the reference with it instead of aging anything, so loss and ping
  cannot manufacture a ghost. The timeout is four ticks, which covers an unreliable datagram
  arriving out of order and nothing else.
- **Stale information is what makes the role interesting, so it decays rather than disappearing.**
  The body is hidden the moment the contact is lost; `SelectionOverlay` keeps drawing a marker at
  the position it froze at, fading over `GhostLifetimeTicks` (8 s) and then gone. A right-click
  picks from those contacts rather than from the roster, so an order against a ghost is an order
  to where they were last seen — and a player whose ghost has faded cannot be clicked at all.
- **A listen host draws a curtain, not a filter.** The authority *is* the state and cannot be
  filtered against itself, so `PlayerManager.ApplyLocalFog` hides the characters instead. It is
  presentation and not protection, which is exactly why the plan verifies every milestone against
  the dedicated server.

Two things it deliberately does not do. The ground force is not fogged at all — they see each
other and the units with their eyes, the client needs the node to draw it, and a snapshot gap on
that side is packet loss rather than the fog. And a player who changes side while hidden keeps
their old team bit on the strategist's client until the next time they are seen, because the bit
rides the record that is being withheld; the cost is that an unseen player stays unseen, and it
corrects itself within one snapshot of them reappearing.

### 6.3 Commands

Plain RPCs, reliable, server-validated. As shipped in M3
(`Scripts/Rts/UnitManager.cs`):

```csharp
[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
     TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
private void ClientIssueOrder(int[] unitIds, byte kind, Vector3 target, int targetOwnerId)
```

Server checks, in order: the order type is one of Move/Attack/Patrol/Defend/Stop, the sender is a
strategist, and each id names a live unit on the sender's side. What a client cannot honestly send
is counted in `RejectedOrders` — an unknown order type, a sender who is not a strategist, a
malformed id, a unit of the other side — visible in the debug HUD, and anything but 0 on a server
with honest clients is a bug. What can change within a round trip is skipped without counting: a
unit that died, got into a vehicle or was freed a moment ago. An honest client's selection lags the
server by that much, so such an id is a race, not a forged packet. (Before the vehicles,
`ApplyOrder` counted a dead or unknown id, which made "0 for honest clients" untrue after any
death.)

Two more requests name a vehicle and follow the same rule ([`VEHICLES.md`](VEHICLES.md) §5.2):
`ClientEmbark(int[] unitIds, int vehicleId)` — the units on foot that can ride walk to the vehicle
and get in, nearest first, until it is full; the rest stop where they are; the vehicle holds and
waits — and `ClientUnload(int[] vehicleIds)`, which lets everybody out round each vehicle where it
stands. A vehicle that is not the sender's side's, a unit of the wrong side or of a kind that cannot
ride (a vehicle), and a sender who is not a strategist count; a vehicle with no free seat, an empty
one, and a dead, riding or freed id do not. An order given through `ClientIssueOrder` to a vehicle
that units are still walking to is kept and carried out once they are aboard (a stop applies at
once), and an order naming a rider skips it.

`targetOwnerId` is an `OwnerId` (§4.2): positive names a peer, negative a unit, 0 nothing. The
same folded id space that lets one `ProjectileSpawn` field name either kind of shooter lets one
order field name either kind of target.

There are three more, all with the same shape and the same strategist check: `ClientQueueUnit`,
`ClientCancelBuild` and `ClientSetRally`, each naming a barracks by its index in the map's
`barracks` group sorted by name — an order every peer derives from the same scene, like spawn
points.

**Micro-autonomy** ([`TACTICS.md`](TACTICS.md) §5.9) is two more requests and one state message.
`ClientSetAutonomy(int[] unitIds, byte mode)` sets whether the units use tactics on their own, by
`ClientIssueOrder`'s rules: a mode other than off (0) or on (1), a sender who is not a strategist, a
malformed id and a unit of the other side count in `RejectedOrders`; a dead id is skipped, and a rider
is set like any other unit. `ClientAutonomyDefault(byte mode)` sets what the side's new units start
with. The server answers neither. Instead, `ServerAutonomyState` carries the side's whole state —
the default, then every living unit whose mode is not it (`AutonomyStateCodec`: 3 B, plus 3 B a
unit) — reliably, **to strategist peers only**, on the barracks report's 5 Hz tick whenever it has
changed since that peer was last sent it, and whole to a peer that has just taken the chair. It is
not in the unit snapshot, which every ground client gets unfogged: a setting is an order, and orders
are not on the wire to the other side. A new round goes back to the default the server started with
(`--unit-autonomy`, else the game mode's `UnitAutonomy`: on since TACTICS T8).

**Standing production and squads** ([`SQUADS.md`](SQUADS.md) §8) are six more requests and two state
messages, by the same rules. `ClientSetProduction(byte siteKind, byte siteIndex, byte kind, int
seconds, byte squad)` sets or changes the rule at a barracks or a training structure, and removes it
with 0 seconds; `ClientProductionPaused(bool)` pauses the side's rules, and
`ClientProductionReserve(int)` sets the points they leave alone.
`ClientSquadMembers(byte squad, byte mode, int[] unitIds)` sets, adds to or removes from a squad's
members, and `ClientDisbandSquad(byte squad)` empties one and leaves its members' orders as they
are. `ClientSquadCommand(byte squads, byte kind, Vector3 target, int targetOwnerId, bool staged,
Vector3 staging)` gives every squad in the bit mask a standing command — Move, Attack, Patrol,
Defend, Stop, Take or Assault, the last two with the staging point the person placed, if any — and
makes the sender those squads' owner. A sender who is not a strategist, a site, squad, mode or kind
that does not exist, a malformed id, and a unit or site of the other side count in `RejectedOrders`;
a dead, riding or freed unit is skipped. The server answers none of them. `ServerProductionState`
(`ProductionStateCodec`) and `ServerSquadState` (`SquadStateCodec`) carry the side's rules and its
squads whole, reliably, to strategist peers only, on the barracks report's 5 Hz tick whenever they
have changed since that peer was last sent them, and whole to a peer that has just taken the chair,
as `ServerAutonomyState` does. A rule's next run is sent as a tick, so its countdown costs nothing
on the wire. Neither is in the unit snapshot or in a demo. Measured ([`SQUADS.md`](SQUADS.md) SQ9):
with eight squads of eight on Take in a fight, `ServerSquadState` averaged 36 B/s to a strategist
peer, 337 B at the largest; with three rules, `ServerProductionState` averaged 5.6 B/s, 39 B a
message.

Not checked: whether the target point is on the navmesh. A unit told to walk into a wall paths as
close as it can and stops, which is the same thing that happens when a wall is built across its
route, so there is no second behaviour to write.

---

## 7. Message set

| Message | Direction | Transfer | Rate | ~Size |
|---|---|---|---|---|
| `Input` (3 frames) | C→S | Unreliable | 60 Hz | ~48 B: 2 B of header — the count, and how far behind the newest frame the client drew the crew vehicles, in quarter ticks ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §5.6) — and 12 B a frame |
| `PlayerSnapshot` (visible players) | S→C | Unreliable | 30 Hz | 45 B × players (record v4, [`LOADOUT_V2.md`](LOADOUT_V2.md) §10.1, [`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §7) |
| `UnitSnapshot` (visible units) | S→C | Unreliable | 20 Hz | 5 B + 15 B × units |
| `ServerSpawnUnit` / `ServerDespawnUnit` | S→C | Reliable | per unit per life | ~24 B / 8 B |
| `ProjectileSpawn` | S→C | Reliable | per shot | 24 B: the last byte a build's barrel and the buckshot pattern flag ([`LOADOUT_V2.md`](LOADOUT_V2.md) §10.2) |
| `ProjectileHit` | S→C | Reliable | per hit | 15 B |
| `ClientIssueOrder` | C→S | Reliable | per click | ~16 B + 4 B/unit |
| `ClientSetAutonomy` / `ClientAutonomyDefault` | C→S | Reliable | per click | ~5 B + 4 B/unit / ~5 B |
| `ServerAutonomyState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 3 B + 3 B/unit not at the default |
| `ServerAmmoState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 2 B + 4 B/unit short of a full load (§10.7) |
| `ClientSetProduction` / `ClientProductionPaused` / `ClientProductionReserve` | C→S | Reliable | per click | ~8 B / ~3 B / ~6 B |
| `ClientSquadMembers` / `ClientDisbandSquad` | C→S | Reliable | per key | ~5 B + 4 B/unit / ~3 B |
| `ClientSquadCommand` | C→S | Reliable | per click | ~36 B |
| `ServerProductionState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 5 B + 4 B per distinct setter + 10 B/rule; at most 32 rules ([`SQUADS.md`](SQUADS.md) §8) |
| `ServerSquadState` (strategist peers only) | S→C | Reliable | ≤ 5 Hz, on change | 1 B + 18 B per squad sent (26 B with a staging point) + 2 B/member: eight squads holding all 64 units, 273–337 B |
| `ClientEmbark` / `ClientUnload` | C→S | Reliable | per click | ~8 B + 4 B/unit / ~4 B + 4 B/vehicle |
| `ServerBarracksState` | S→C | Reliable | 5 Hz per barracks | ~9 B: queue, head, progress, and since forward deployment where its next unit comes out ([`CONTROL_POINTS.md`](CONTROL_POINTS.md) §2) |
| `MatchState` (tickets, points) | S→C | Reliable | on change | ~22 B |
| `ServerNodeState` | S→C | Reliable | 5 Hz per *changed* node | ~8 B |
| `ServerDroneState` | S→C | Unreliable | 30 Hz | 4 B + 20 B per drone the peer may see: a strategist only those its sensors cover ([`CONTROL_POINTS.md`](CONTROL_POINTS.md) §4.3) |
| `ServerCrewVehicles` | S→C | Unreliable | 30 Hz, on the player snapshot's tick | 9 B + 46 B per crew vehicle the peer may see: a strategist only those its sensors cover (§10.11) |
| `ClientRequestVehicle` | C→S | Reliable | per request at the vehicle kiosk | ~3 B |
| `ServerKioskResult` (to the requester) | S→C | Reliable | per `ClientRequestVehicle` | ~3 B |
| `ServerGunState` / `ServerCanState` | S→C | Reliable | per transition | ~32 B / ~24 B |
| `ServerSpawnStructure` / `ServerDespawnStructure` | S→C | Reliable | per structure per life | ~26 B / ~8 B |
| `ServerStructureState` | S→C | Reliable | on a flag change, else 5 Hz while it changes | ~8 B |
| `ClientConstruct` / `ClientAssist` | C→S | Reliable | per placement | ~24 B / ~8 B + 4 B/builder |
| `ClientTrain` / `ClientCancelTrain` / `ClientTrainingRally` | C→S | Reliable | per click | ~5 B / ~5 B / ~17 B |
| `ServerTrainingState` | S→C | Reliable | 5 Hz per training structure while its queue changes | ~6 B |
| `ServerRoundSummary` (scoreboard) | S→C | Reliable | once per round | 16 B + 9 B/player |
| `ServerRequestRoleChoice` | S→C | Reliable | per person per round | ~4 B |
| `ClientSelectTeam` / `ClientSelectLoadout` | C→S | Reliable | per choice | ~4 B / ~10 B: the whole kit, six bytes (`KitCodec`) |
| `ClientLockerLoadout` | C→S | Reliable | per kit taken at a locker | ~10 B: the whole kit (`KitCodec`) |
| `ServerKitResult` (to the requester) | S→C | Reliable | per `ClientLockerLoadout` | ~4 B |
| `ClockProbe` / `ClockReply` | both | Unreliable | 2 Hz | ~12 B |
| `ServerMap` | S→C | Reliable | once a connection, ahead of the roster | ~16 B for a scene map; ~100 B for a data map: its id, hash, length, name and the connection's 16-byte nonce (§12) |
| `ClientRequestMap` | C→S | Reliable, channel 1 | once a connection, by a client that lacks the data map | ~80 B: the hash, as its 64 characters |
| `ServerMapChunk` | S→C | Reliable, channel 1 | 60 Hz while a peer fetches | ≤ 1,035 B: a 4-byte index and 1,024 B of the file |
| `ClientOfferMap` / `ServerMapOffer` | C→S / S→C | Reliable, channel 1 | per upload, to a server with `--map-upload-token` | ~120 B / ~7 B |
| `ClientMapChunk` | C→S | Reliable, channel 1 | 60 Hz during an upload | ≤ 1,035 B |
| `ServerMapStored` | S→C | Reliable, channel 1 | per upload | ~85 B and the reason it was not kept |
| `ClientSetNextMap` / `ServerNextMap` | C→S / S→C | Reliable, channel 1 | per request | ~117 B / ~79 B |

Both snapshots say *visible*, and since M4 the player one means it: a strategist peer is sent its
own record, the other strategists' and whichever of the ground force its units can see (§6.2), so
it is one packet per strategist rather than one broadcast. The ground force still shares a single
packet, and a round with nobody in the chair is still a single broadcast. The fog only ever
subtracts, so the budget below is the ceiling.

Quantize positions to three `int16` at 1 cm resolution (±327 m covers the map) and angles to
`uint16`. Rough budget at 8 players + 50 visible units, at the rates actually shipped (players
30 Hz, units 20 Hz):

- Downstream per client: 8 × 45 B × 30 Hz ≈ 10.8 KB/s + (5 + 50 × 15) B × 20 Hz ≈ 15 KB/s ≈
  **26 KB/s**, plus whatever is being shot. Record v3's ten bytes are 2.4 KB/s of it
  ([`LOADOUT_V2.md`](LOADOUT_V2.md) D33), and record v4's three for the stamina meter 0.7 KB/s
  ([`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) §7).
- Upstream per client: ≈ **3 KB/s**.

Comfortable. The unit snapshot is now the larger half, so it is the one to thin first — drop it to
10 Hz, or stop sending records for units that have not moved since the last one.

M5's four messages change none of that. Three of them are state rather than samples — who holds a
node, where a gun is, what the round ended as — and cost bytes only when something happens; the
node one is additionally filtered to the nodes whose state actually changed since the last report,
so eight nodes at a standstill cost nothing at all (§10.1).

`ServerRequestRoleChoice` is the role menu, and is deliberately the only message it needed. The
server holds a person off the field until they pick a side — on joining, and again when a round
starts — and "held" is expressed as a health of zero, which every client already knows how to draw
(`PlayerCombat.HoldForRoleChoice`). So the *consequences* ride the snapshot that was going out
anyway, the *answer* rides `ClientSelectTeam`, which has existed since M3, and the team a player
ends up on rides the flag byte's team bit. There is no third team and no wire change: `Team` is one
bit and stays one bit.

The same zero is what a client draws a death from. Players and units on foot are drawn as a
humanoid (`Scripts/Characters/HumanoidRig.cs`), and a ground-force record whose health reaches
zero makes that body fall and lie until it is down, rather than vanish. So a person held for the
menu as a round starts falls on other clients too, behind their own role menus; the server, which
knows a kill from a hold, falls only the killed. A remote body's crouch, sprint and jump come from
the record's movement state, and its shots and throws from `ProjectileSpawn`. None of it is a
message of its own.

**The loadout is two requests and the record** (§10.6, [`LOADOUT.md`](LOADOUT.md) §6). **Since
[`LOADOUT_V2.md`](LOADOUT_V2.md) LR3 the kit is a build, an armour set and a rig**: the two requests carry
it whole in six bytes (`KitCodec`: the build 2, the armour tiers 1, the rig 3), the refusals gain
`bad_build` (8) and `rig_full` (9), and the record is v3, 42 B — LOADOUT_V2.md §10.1 has its layout
and `KitFlags` its packing; the table below is record v2's, as LOADOUT L1 built it. **Since
[`ARMOUR_LAYERS.md`](ARMOUR_LAYERS.md) the armour is one of three layers and a sprint spends a stamina
meter**: the record is v4, 45 B — bytes 42–43 the meter (a little-endian `uint16`, 0 to 60 000) and
the low six bits of byte 44 its rest in ticks (0 to 60) — and a predicted meter that differs from
the record's in any unit is a misprediction the owning client replays from (ARMOUR_LAYERS.md §7). A kit —
primary, magazine pouches, grenade pouches, vest: four bytes — is asked for with
`ClientLockerLoadout` at a locker, which the server answers to the asker alone with
`ServerKitResult` (taken, or one of `dead`, `not_at_locker`, `mounted`, `carrying`, `invalid`,
`too_soon`, `seated` — [`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §6.4), or with `ClientSelectLoadout` for the next spawn, which is not answered. Everything a
kit changes rides the player record, which went from 29 to 32 B for it (LOADOUT.md L-D13):

| Offset | Contents |
|---|---|
| 0–27 | peer id, position, velocity, yaw, pitch, last input tick, state, buffer depth, health, ammo |
| 28 | weapon (`WeaponFlags`): slot 2 · reloading 1 · team 1 · primary 2 (an index into `WeaponCatalog.LargeWeapons` plus one; **0 is no primary**) · grenades 2 |
| 29–30 | one little-endian 16-bit field (`KitFlags.PackSpare`): the primary's **spare rounds** in the low 9 bits (0–511; a rifle at nine pouches is 270), the vest's **points** in the high 7 (0–127; heavy is 100) |
| 31 | the **kit** (`KitFlags`): vest 2 · magazine pouches 4 · grenade pouches 2 |

The owning client takes its whole kit from the record — so its weight, and the speed it predicts
with (§10.6), are the server's word a round trip late — and its reserve under the same
acknowledgement guard as the magazine. Taking a kit is server-side and not predicted, one round
trip like a mount; the locker's resupply sends nothing, being the reserve, the grenades and the
points going up in the record. The primary's two bits also closed a gap that predates the locker:
before them a client was never told which large weapon a respawn had given it, so a remote player
who picked the DMR drew and predicted a rifle for as long as they played. A strategist's client is
sent the same record and so could read a player's vest; nothing on that side reads it.

**Hand grenades are not a message either** (§10.9). A throw is a `ProjectileSpawn`; a grenade
coming to rest is a `ProjectileHit` with `HitFlags.Landed`, and its blast another; and how many a
player has left is the last two bits of the same flag byte (bits 6–7). They cost the record nothing,
and the input frame stays twelve bytes — the key is bit 11 of its button field.

**The crew vehicles are one message and a request** (§10.11). `ServerCrewVehicles` carries every
vehicle's pose, rates, health, gun box and seats, and the kiosk's line for each kind, on every
snapshot tick — a 9-byte header when no vehicle is out, 101 B (3.0 KB/s a client) with both kinds
out. Getting in, changing seat, getting out and driving are the use key, the axes and the look in the
same twelve-byte frame. The one byte the input packet's header gained is how far behind its newest
frame the client drew the vehicles, so the server knows where a seated shooter saw the seat
(the `Input` row above). The player record is unchanged: a seated player's record is where the seat
was.

**A map that travels is eight messages, and seven of them are on a channel of their own** (§12).
`ServerMap` is what it always was, the first thing a connection is sent, and gained a data map's
hash, length and name and a nonce. Everything else — a client fetching the map it lacks, and a client
uploading one to a dedicated server — is reliable on transfer channel 1, so that a lost 1 KB chunk
holds back only the chunks behind it and none of the round's reliable messages. A fetching peer costs
61 KB/s over the 21 KB/s above for at most 2.5 s, before it is on the field.

**LAN discovery is not on this wire at all.** The server browser answers "who is listening?" before
there is a connection to ask it over, so it is its own datagram on its own UDP socket
(`Scripts/Net/DiscoveryCodec.cs`, [`LAN.md`](LAN.md) §4) and the transport knows nothing about it.

---

## 8. Debug HUD (build in M1, not later)

In the existing `Debug` panel (`Scripts/Ui/Debug.cs`, toggled with `` ` ``):

RTT · client/server tick delta · server-side input buffer depth · mispredictions per second ·
mean/max prediction error · bytes in/out per second · live projectile count · replicated unit count ·
server frame time.

M3 added the unit half: live units against the cap, units built and lost, whether the navigation
mesh baked, the strategist's points, how many strategists are seated, and — on a server — orders
refused. "Live units against the cap" is the number that says whether §6 of the implementation
plan's 50-unit budget is real; "no navmesh" next to it is why twenty riflemen are walking into a
wall.

M5 added the economy and the guns: how many nodes each side holds and how many are contested, what
the nodes have paid the strategist against what is left of it, and how many guns are manned,
carried and fed. "0 contested" next to a live round says nobody is walking out to a node; "0 cans
spent" says nobody is feeding a gun. Both are findings rather than bugs, and both are invisible
without a number.

M4 added the fog. On the authority: how many of the ground force its sensors have out of how many
are on the field, how many sensors that is, how many records and messages the filter has kept off
the wire, and how many line-of-sight rays it has spent. "0 withheld" next to a live round with a
strategist in it means the fog is not being applied; "seen" climbing towards "tracked" as an attack
goes in is what scouting looks like as a number. On a strategist's client, the other side of it:
how many players it is still being told about, and how many it is drawing from memory.

M8.5 added one row that is only there while it is true: the demo being recorded, its kind, how many
ticks are in it and how big it is ([`DEMOS.md`](DEMOS.md)). "Two hundred bytes after five minutes"
is a recording that stopped, and there is no other way to see it. There is no row for a demo being
*watched*, because this panel lives in the local player's interface and a replay has no local
player — the read head gets a one-line bar of its own instead.

Every hard bug in this system is a timing bug. Without these numbers you are guessing.

---

## 9. Computer players

A bot is a player. It holds a peer id, a roster slot, a character, a loadout and a place in the
player snapshot exactly as a person does; the only thing that differs is where its `InputFrame`
comes from — `BotDirector` rather than a socket (`Scripts/Net/PlayerManager.cs`, one branch in the
server's roster loop).

That is the whole design, and it is what keeps the feature out of the netcode:

- **No new message.** A bot arrives on a client through the same reliable `SpawnPlayer` and is
  interpolated from the same snapshot as any other remote character. A client cannot tell the
  difference, and does not need to.
- **No new authority.** A bot's shots go through `WeaponSim` and `ProjectileSim`, its hits through
  the same resolution, its deaths through the same ticket pool. A computer strategist's orders go
  through the same `ApplyOrder`/`ApplyBuild` a client's RPC lands in, so it is subject to every
  ownership check a person is (§6.3).
- **No lag compensation.** A bot has no client and therefore no latency to owe, exactly as a unit
  has none (§4.3). Its `LagCompensationTicks` stays 0 by virtue of never appearing in the clock
  probe's table.

Cost on the wire: 32 B per bot per snapshot at 30 Hz — **0.96 KB/s down per client per bot**. Seven
bots (a full 6 + 1) is ~6.7 KB/s, which is the same as seven more people and is already inside the
budget in §7 for that reason. Bots are also bounded by the same `SnapshotCodec.MaxPlayers` as
everybody else: `BotFillPolicy` will not spawn one that the broadcast could not carry.

What a bot knows is deliberately not everything the server does. A ground bot acquires only what it
has line of sight to, at its own sensor radius. A computer strategist has no sensor of its own at
all: its intel is what its units can see, and when it has seen nothing it sweeps the ground force's
spawn areas, which are static map geometry a human strategist can see on screen anyway.

M4 made that literal. Until then the bot read `Unit.TargetOwnerId` — what a unit had *acquired*,
which is a little narrower than what the side can see; it now reads the same `VisibilityService`
the human strategist's packet is filtered through, so the two are behind one fog rather than two,
and a change to what the fog shows changes both. It reads the live contact and not the last known
position on purpose: a bot that chased ghosts would be a different opponent from the one this
exists to be.

---

## 10. Economy, emplacements, the scoreboard, barracks defences, structures, armour, resupply, training, grenades and vehicles

M5 added three things that are neither a per-tick sample nor a projectile, and all three are on the
wire as **state**: sent when it changes, reliable, and absent the rest of the time.

### 10.1 Resource nodes

A node is a map node in the `resource_node` group, named on the wire by its index in that group
sorted by name — the same arrangement barracks and spawn points use, and for the same reason: the
index has to be something every peer derives from the same scene rather than something a message
has to carry a path for.

The capture itself is engine-free (`Scripts/Sim/Capture.cs`) and counted in *ticks*, not seconds:

```
every SimConfig.CaptureScanIntervalTicks (4 ticks, 15 Hz), per node:
    ground      = living ground-force players inside the radius
    strategist  = living strategist units inside the radius
    contested   = both
    progress   += one scan, towards whichever side is there alone
    income      = owner is the strategist AND no ground-force body is standing on it
```

Four consequences worth stating, because each is a design decision rather than an implementation
detail:

- **Presence captures, not builders.** §5 of the implementation plan cuts builder units from the
  first pass; a proximity test exercises the same economy loop with far less code, and what is
  being measured is whether the loop is worth playing at all.
- **One rifleman stops the money.** Denial does not need a capture: standing on a strategist's node
  stops it paying from the first scan, and the eight seconds of capture on top of that are what
  it takes to make the node yours. This is the whole of the ground force's reason to leave the
  fight and walk somewhere.
- **Contested freezes rather than resets.** A firefight on a pad that one side walks away from
  leaves the other where it got to.
- **Income is paid on a tick index**, never accumulated into a float. Two peers have to agree what
  the strategist has; sixty additions a second of `0.41666` would not.
- **The nodes are not the only income.** A baseline (`BaselineIncome`, 10 points every 5 s by
  default) is paid for the whole of a live round whatever is held, on a schedule kept from the
  round's start (`MatchState.PayBaseline`). Denying every node shrinks the strategist's waves; it
  cannot stop them, and the strategist loses only on the clock (implementation plan §M5). Nothing
  new is on the wire: the balance replicates on the ledger's version as a node's payment does.

Replication is one ~8-byte reliable message per node whose state changed, at 5 Hz, plus the whole
set to a joining peer. There is **no fog over it**: both sides can see who is standing on a pad in
any RTS anyone has played, and a node nobody can find is not an objective.

### 10.2 Heavy guns: what is predicted, and what is not

A gun and an ammunition can are map nodes in the `emplacement` and `ammo_can` groups, named by
index the same way. The use bit has been on the wire since M1 (`InputButtons.Use`); M5 is where the
device end of it is finally sampled and where it means something.

One key does everything, which needs two intents, and both come out of the recorded frames rather
than out of a timer (`UseTracker`): a **tap** is every interaction that leaves things where they
are — mount, dismount, deploy, load a can — and a **hold** of half a second is the one that picks
something up and walks off with it. The table is `EmplacementSim.Resolve`, engine-free and tested.

**Transitions are not predicted. Firing is.**

That split is the interesting part:

- A transition happens perhaps four times in a round. Predicting one buys a round trip and costs a
  client that has mounted a gun the server never gave it — with *no message to correct it*, because
  a rejection is not a transition and only transitions are on the wire. The same round trip is what
  the plan already accepts for every RTS order (§2).
- Firing happens sixty times a second, and the cost of not predicting it is the thing §4.3 exists
  to avoid. So a mounted gun goes through the identical `WeaponSim.Step` a rifle does, over the
  identical input frames, on the server and on the gunner's client — tracer and belt count on the
  tick the trigger was pulled, confirmed a round trip later.
- Two things differ from a rifle: the round leaves the **muzzle** rather than the gunner's eye, and
  the direction is clamped to the gun's **traverse arc** about the yaw it was deployed at
  (`EmplacementSim.Traverse`). Both ends compute that from the same replicated `DeployYaw`, so the
  predicted tracer is still on the authoritative line.
- The gunner's client keeps its own belt count and ignores the server's, exactly as it ignores the
  server's magazine for its own rifle (§3.2's argument, in `PlayerCombat.ApplyAuthoritative`): the
  server's number is a round trip old and applying it would make the HUD count backwards.

What *is* mispredicted, deliberately: **how fast a carrier walks**. `MoveSpeedScale` is applied
before each simulated tick from what this process believes the player is carrying, so for one round
trip after a pickup the client thinks it is walking at full speed and the server disagrees. That is
a correction of a few centimetres arriving through the ordinary reconciliation path (§3.2), which
is what that path is for. A replay also uses the *current* scale rather than the one in force on the
tick being replayed, for the same reason and with the same size of error.

A deployed gun is deliberately **not a collider**. One that could be sheltered behind would have to
be a static body that moves, which the navigation bake and the projectile queries would both have
to be taught about; here it is something to stand behind and shoot with, and rounds pass through it.

Ammunition is a belt and not a magazine: the heavy gun is the one weapon in the catalog with
`ReloadSeconds = 0`, so `WeaponSim` cannot refill it and an empty one dry-fires until somebody
carries a can out to it. A can fills the belt and wastes whatever does not fit, which is what makes
walking one out to a nearly-full gun a wasted walk rather than a free top-up.

### 10.3 The scoreboard

Kills and deaths are server-side counters all round — nothing puts them on the wire, because a
snapshot carrying them thirty times a second would be paying continuously for a table that is
looked at once. At the end of a round one reliable `ServerRoundSummary` carries the whole thing:
16 bytes of round summary and 9 bytes per player (`ScoreboardCodec`), which is 160 bytes for a full
server, once.

The server fills the same table locally before sending it, because a listen host sends itself
nothing and its scoreboard has to come from somewhere; a peer that connects during the intermission
is sent the table everyone else is looking at.

### 10.4 Barracks defences

Added after playtesting, because the default round had become the ground force parked on the
barracks door shooting every unit the strategist paid for as it walked out. A barracks now defends
the ground around itself: nobody can stand within about 100 m of it for long.

A defence is a `DefenseMount`: a map node authored as a child of the barracks it guards, in the
`barracks_defense` group, named by its index in that group sorted by scene path. It is the
building's, not the strategist's — it costs nothing, is never on a queue, cannot be selected,
ordered or killed, runs out of nothing, and is not a unit, so it counts for nothing in the
strategist's defeat condition ([`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §M5). Two kinds, with every number an export on the node:

| | Gun (`Kind = Gun`) | Mortar (`Kind = Mortar`) |
|---|---|---|
| weapon | `turret` (catalog 8): the technical's 12.7 mm round, 450 rpm, **no magazine** | `mortar` (catalog 9): an 81 mm shell at 34 m/s, one every 4 s, **no magazine** |
| engages | nearest ground-force player within 100 m **it can see** | nearest ground-force player 15–100 m away **its shell can reach**, **seen or not** |
| before it fires | 0.5 s reaction, then it must have swung to within 2° at 90°/s | 1.5 s laying time |
| aims | first-order lead on the chest, 1.2° cone | where they are standing now, no lead, 3 m scatter |

The gun is the one a player reads: it has to see you, turn to you and has a reaction to beat, so a
sprint across its front to cover is a real decision. The mortar is the answer to that cover. It has
no line-of-sight test at all and drops an 8 m blast on wherever you were when it fired, six to seven
seconds later — so what it punishes is **standing still inside the ring**, which is exactly what
camping a door is. The high-arc elevation is found by false position over the real integrator
(`MortarSolver`, in `Scripts/Sim/Defense.cs`): range falls monotonically above the elevation of
greatest range, so a bracket on that branch cannot find the low, flat solution a wall would stop.
Its rings are distances in three dimensions and its reach is not: from the Test map's roof, a target
25 m up — a helicopter at its ceiling ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §14) — is out of
reach past about 97 m. So a mortar neither picks up nor keeps a target its shell cannot come down on
(`MortarSolver.CanReach`: one flight at the high arc's flattest elevation, asked after the cheaper
questions); before that rule, one that had taken a helicopter in reach kept it as it flew out of
reach, inside the 110 m it keeps a target to, and fired at nobody. Nobody on the ground is out of
its reach inside the ring: from 7.1 m it carries 121 m.

**Nothing new is on the wire.** A defence fires through `CombatManager.SpawnProjectile` like a
unit, so every client already receives its rounds as ordinary spawn records, and the only state a
client ever needs — which way the barrel is pointing — is the direction of the last one
(`DefenseBattery.OnShot`). Its rounds name it as their owner from a third range of the owner id's
negative half, below the units': `OwnerId.ForDefense(i)` is `-(65536 + i)`, and
`SimConfig.MaxDefenses` (16) is the width of that range. "Negative is the strategist's side" stays
true, which is what the agent client's reward functions read the event stream by
([`AGENT_API.md`](AGENT_API.md) §8). Nothing is predicted, because nothing about a defence is any
client's own.

**The ring is a level-design constraint, and the map has to be built around it.** A barracks'
`DefendedRadiusMeters` — the furthest any of its defences reaches, plus how far that defence stands
off-centre — is drawn on the ground as a red ring, and it is what the rules below are measured
against:

- **The ground force's spawn goes outside it**, with room to spare. A spawn inside the ring is a
  ticket drain with no decision in it.
- **Every resource node goes outside it.** A node inside is one the ground force can never stand on,
  so its income can never be denied, and denial is the ground force's whole reason to walk to a
  node.
- **Keep the ring inside the playable space where you can.** A ring that runs past a wall leaves
  ground between the two that looks outside the ring and is not.

`Scenes/Test.tscn` moved its barracks to (100, 0.5, −100), in the corner of the walled 240 m arena,
for these reasons: the ring is 107 m; the ground spawn is 144 m from the nearest defence; and
resource node 3 moved out of the ring to (−25, −100). Its two guns stand at diagonally opposite
corners of the building, so that between them they see all four walls, and the mortar is on the
roof.

**Ground bots wait at the ring's edge**, 10 m outside it on the side they came from, instead of on
the door; a unit they chase inside it is fought from that edge, and a bot that finds itself inside
walks straight out (`BotPilot.OutsideDefences`). The waiting point is snapped to the navigation
mesh, because the part of a ring beyond a wall is a waiting point a bot slides along the wall
towards — back into the guns. A three-minute soak of six ground bots against one strategist bot on
the Test map loses nobody to the defences; before the snap, the same soak lost 11 bots, every one of
them to a gun, after sliding along a wall into the ring.

Measured on the Test map (`Tests/Scenarios/barracks_defense.json`, `barracks_mortar.json`): a player
standing still 40 m in front of the door is hit 0.6 s after coming into view and dead at 0.87 s, three
rounds of 45; one standing behind the arena wall, where neither gun can see, takes 82 from the first
shell at 8.6 s and dies to the second at 12.6 s.

### 10.5 Builders and structures

Added so that the strategist can shape the ground rather than only fill it. §5 of the plan cut
builder units from the first pass because capture-by-presence tests the economy with less code, and
that is still how the economy works: a builder does not mine anything. It **puts up structures** —
pillboxes, sandbag walls and sniper towers — that stop rounds, stop bodies, and, for the two with a
gun, shoot.

**The builder** is the fourth line in the unit catalog (`Units/builder.tres`, id 3): 60 points, six
seconds at the barracks, 80 health, a rifleman's pace and a pistol. What makes it a builder is one
flag, `UnitDefinition.CanConstruct`. It is not a tier — `UnitCatalog.Tiers` is still the three
fighting units, which is what the computer strategist chooses its army from — and it costs more than
a rifleman.

**The structures** are three resources (`Structures/*.tres`, `StructureCatalog`, ids in
`StructureKinds`), and every number that decides how strong one is lives there:

| | Pillbox | Sandbag wall | Sniper tower |
|---|---|---|---|
| cost, build time (one builder) | 150, 15 s | 25, 5 s | 125, 14 s |
| health; share of a bullet it takes | 700; **0** (§10.6) | 400; 0.3 | 450; **0** (§10.6) |
| boxes (across × deep × high) | 3.6 × 3.6 × 2.2 m | 4.0 × 0.8 × 1.1 m | 2 × 2 × 7 m column, 3.2 × 3.2 × 0.9 m cabin on it |
| gun | `turret` (catalog 8): 45 m, 0.6 s reaction, 120°/s, 2° cone | — | `marksman` (catalog 10): the DMR round every 2 s, bottomless; 90 m, 1.2 s, 60°/s, 0.35° |
| eyes | 50 m, from just outside each wall | none | 90 m, from over the parapet |

Explosives do their whole damage to a structure and bullets a share of it (`Armour.DamageTaken`).
The pillbox and the tower take **no** share — they are armour, and only the launcher hurts them
(§10.6); the wall of sandbags still takes 0.3. The sniper tower's cabin hides the ground within
about 12 m of its foot from the marksman — dead ground, and the way in.

**Placing one.** With builders selected, `5`/`6`/`7` arm a pillbox, a wall or a tower the way `X`
arms an attack-move, and the next right-click sends `ClientConstruct` (builders, kind, point, yaw).
The yaw is the camera's, so a wall lies across the screen and `Q`/`E` are how one is turned. The
server's `ApplyConstruct` answers every byte of it, in this order (`PlacementResult`): the sender is a
strategist; the kind exists; at least one named unit is a live builder of theirs; there is a free
slot of `SimConfig.MaxStructures` (32); the rectangle is on the map, clear of every standing
structure (touching is allowed, so walls chain) and more than 10 m from a barracks door; the ground
is found by a ray down, and the site is moved onto it; the navigation mesh comes within 1.5 m of the
footprint, so a builder can reach it and it is not on a roof; and a box query finds nothing on the
world layer where its boxes would go. Then it is **charged, on placement**, exactly as a unit is
charged on the queue — a site is a commitment, and one knocked down before it is finished is not
refunded. The builders get `OrderKind.Build`, which is deliberately not `IsIssuable` through the
generic order message: it names a structure, so it has its own request with its own checks.

**Building one.** Every builder standing within 2.5 m of the footprint adds one tick of work a tick,
up to four (`Construction.Work`), so two builders take half as long. A site starts at 10% of its
health and gains the rest with the work, so a site shot at while it goes up finishes as hurt as it
was made. Until it is finished it is **not solid** and is only as tall as it has been built — the
model and the analytic hit volume are both squashed by the same progress (`StructureShape.Raised`),
so what you can see of a half-built wall is exactly what stops a round. When the last tick of work is
in, it finishes only if **no ground-force body is standing in its footprint**: standing on a site is
how the ground force keeps one from finishing, as standing on a node is how it keeps one from paying,
and the strategist's HUD rings a held site in red. The strategist's own units are walked out of the
footprint instead. Builders right-clicked onto a site finish it; onto a hurt structure, they mend it
at half the build rate, for nothing — the price of a repair is a builder standing in the open.

**Finished, it is part of the world.** A finished structure is a `StaticBody3D` on the world layer
**on every peer**, so movement and a client's prediction of its own movement, every sight line (units,
fog, defences, bots) and the projectile world ray all stop against it without being taught a new
layer. Which structure a round hit is still decided analytically, against the same boxes grown by
2 cm, so that the analytic answer wins a tie with the world ray at the same face and the round is
credited. A round a structure's own side fires is stopped by it and never damages it. The navigation
mesh is **re-baked on a thread** when a structure finishes or falls (`UnitManager.ServerNavigation`,
requests folded while a bake is running); until the new mesh is swapped in, a unit may walk into a
new wall and slide along it, which is the fallback every unit already has.

**Its gun is a barracks gun.** The target selection, reaction, slew and fire that §10.4 describes now
run over a small interface, `IGunPost`, which a `DefenseMount` and a `Structure` both implement; the
only differences are where a post looks from and where its round leaves from. A pillbox does both
through the slit in whichever wall faces the target (a sight line from the middle of a concrete box
would start inside the concrete, and one from the roof would miss everybody standing close to it),
and gives the fog four sensors, one outside each wall. A structure's rounds name it from a fourth
range of the owner id's negative half: `OwnerId.ForStructure(slot)` is `-(65552 + slot)`, directly
below the defences'.

**On the wire:** three reliable messages, all state — `ServerSpawnStructure` (slot, kind, team, base,
yaw; ~26 B, once per structure per life), `ServerStructureState` (health, progress, flags; ~8 B,
sent at once when it is finished, knocked down or held up, because those change what a client
collides with, and at 5 Hz while only its health or progress moves) and `ServerDespawnStructure` —
plus `ClientConstruct` and `ClientAssist` the other way. Rounds are ordinary spawn records, and a
client points the barrel from them, as for a defence. A knocked-down structure lies as rubble for
three seconds before it is despawned. Structures, like defences, **count for nothing in the defeat
condition**: a pillbox holds no ground and earns nothing, so a strategist with only concrete left
has nothing left to play with.

**The computer strategist** keeps one builder, bought once it has four fighting units, and fortifies
the resource nodes — the ones it holds, then the neutral ones, nearest its barracks first — with a
pillbox 6 m in front of the node towards the ground force's spawn, then a wall 10 m in front lying
across that line, then a tower 7 m behind (`StrategistBrain.TryPlanStructure`, `Layout`). While a
builder is idle with a structure planned that it cannot yet afford, the queue stops spending the
structure's price (`StructureSavings`) — without that, the queue spends every point as it arrives
and no pillbox is ever affordable. A refused placement is not asked for again for 30 s. **Ground bots**
shoot the nearest hostile unit, and only when there is none the nearest structure with a gun — and
since §10.6, only what their weapon can hurt: a bot with a rifle or a DMR passes over a pillbox, a
tower and a tank, and leaves them to the bots carrying launchers.

Measured on the Test map (`Tests/Scenarios/pillbox_fire.json`, `sniper_tower_reach.json`,
`sandbag_cover.json`, `sandbag_absorbs.json`, `builder_fortifies.json`): a player standing 30 m from
a pillbox is first hit 0.67 s after being put there and dead at 1.2 s, three rounds of 45, while one
65 m away is untouched; a player 80 m from a tower is hit at 1.4 s and dead at 3.4 s, two rounds of
60; a crouched player behind a sandbag wall is never fired on by a rifleman 30 m away while one
crouched in the open is killed; thirty rifle rounds into a wall stop in it and do 6 each, not 20; and
the computer strategist, alone on the map, buys its builder at 44 s, places a pillbox 6 m from node 3
at 45 s, takes the node with the builder standing on it at 80 s and finishes the pillbox at 87 s. (Its
first choice, node 2, is refused as blocked — a crate stands where the pillbox would go — and the
30-second retry sends it to the next node, which is the refusal path working.) The re-bake that
follows takes 1.07 s on the worker and 0.2 ms of the tick.

**Not in it:** demos do not record structures (they are not in the unit snapshot, and a structure's
messages are not journalled — [`DEMOS.md`](DEMOS.md) §6); the agent API's strategist observation has
no structure block, so the schema is unchanged (a policy may build through `construct` but cannot
see what it built, [`AGENT_API.md`](AGENT_API.md) §6.2); a hammer does not damage a structure; and
one navigation mesh still serves every unit (§M5 of the plan).

### 10.6 Armour, the loadout and the weapon locker

**Three of the strategist's builds are armour: the tank, the pillbox and the sniper tower.** Small
arms do nothing to them — not the rifle, not the DMR, not the pistol, and not the heavy gun's
12.7 mm either — and only an explosive does: the launcher's grenade, by its impact or its blast.
(A hand grenade is an explosive too, but an anti-personnel one: a quarter of its blast, §10.9.)
Everything else the strategist fields is soft and takes a bullet whole, but for two: a wall of
sandbags still takes 0.3 of one, and the dropship's airframe half ([`VEHICLES.md`](VEHICLES.md) §8.1).

It is one number on each definition: `BulletDamageScale`, which structures already had
(`Structures/*.tres`) and units now have too (`Units/*.tres`, default 1). The tank, the pillbox and
the tower are at 0. One rule applies it to both (`Armour.DamageTaken`, `Scripts/Sim/Armour.cs`):
whether a hit is explosive is the *round's* (`ProjectileStats.IsExplosive`), so a grenade's direct
impact counts as well as its blast, and a hammer — no round at all — is a bullet. A hit that deals
nothing is **not confirmed**: no hit marker, and no `damage` record on the agent stream
([`AGENT_API.md`](AGENT_API.md) §8), because a marker tells a rifleman they are doing something and a
stream of zeros is noise a reward function would have to learn to ignore. The round still stops at
the armour and still draws its impact, so what a player sees is sparks and no marker.

| | Health | Share of a bullet | Grenade: direct / blast at the face |
|---|---|---|---|
| tank | 700 | 0 | 40 / up to 90 |
| pillbox | 700 | 0 | 40 / up to 90 |
| sniper tower | 450 | 0 | 40 / up to 90 |
| sandbag wall | 400 | 0.3 | 40 / up to 90 |
| dropship | 400 | 0.5 | 40 / up to 90 |

A grenade's direct victim takes the impact (40) and is left out of its own blast
(`CombatManager.Explode`), so a grenade that lands at a tank's tracks does more than one that
strikes its hull. That is M2's rule for everything, players included, and armour inherits it rather
than changing it; which way it should go is a playtest question
([`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §7, item 2).

**The loadout and the weapon locker** ([`LOADOUT.md`](LOADOUT.md), which has the rules, the
numbers and how each was measured). A ground-force player's kit is a **primary** — none, the rifle,
the DMR or the launcher — **nine pouches**, each one reload of the primary (rifle 30 rounds, DMR 10,
launcher 2 grenades) or one hand grenade, at most three grenades, and a **vest**: none, light,
medium or heavy. The hammer and the pistol are always carried. Everything is optional, as in
Counter-Strike's buy menu: a player with nothing but the pistol is the fastest on the field and the
easiest to kill. A player who never chooses carries the **default kit**, rifle, five magazines,
three grenades and no vest (L-D3).

- **Primary ammunition is finite.** A reload moves what the magazine is missing out of the
  primary's spare rounds (`WeaponState.Reserve`); with none spare it does not start, and a dry
  primary dry-fires. The pistol, every unit's weapon and every mounted gun reload forever
  (`Reserve = -1`), so units and the heavy gun are as they were.
- **A vest is points and a share** (`BodyArmour`, `Scripts/Sim/BodyArmour.cs` — not this section's
  `Armour`, which is the tanks' and the structures' rule). It takes its share of each bullet or
  swing — light 35 %, medium 50 %, heavy 65 % — and half that of a blast, out of its points, 35, 60
  and 100; spent, it does nothing until resupplied. Five rifle rounds kill a player without one and
  ten one in a heavy vest. A `damage` record says how much the vest `absorbed` beside the health
  lost.
- **Weight sets speed.** What the kit weighs, as taken — firing a magazine away makes nobody faster
  — scales every movement state's speed by `clamp(1 + 0.02 × (9.3 − kg), 0.70, 1.12)`, 9.3 kg being
  the default kit's, so the default moves as players always have. That multiplies the carry scale
  (a gun 0.55, a can 0.8) and is set before every simulated tick on the server and the owning
  client alike, from the record (§7); the replay takes a new kit's scale at once. A pistol alone
  sprints at 9.0 m/s, the heaviest kit at 5.6, which is too slow to slide.

A **weapon locker** (`Scripts/Fps/WeaponLocker.cs`, group `weapon_locker`) stands at the ground
force's spawn — the Test map has one at (−79.45, 1.95, 91.38), inside the ground force's concrete
bunker (`Scenes/Environment/Pillbox.tscn`, solid since [`GROUND_VEHICLES.md`](GROUND_VEHICLES.md)
GV5), with the vehicle kiosk 3.5 m beside it (§10.11). It was at (8, 0.5, 11), three metres behind
the old spawn line, until `0a75fc4` moved it and the spawns. Its origin is 1.14 m above the bunker's
floor, so its cabinet is drawn in the air, which its flat reach does not notice. That reach is
**1 m, flat, from its 1.2 × 0.5 m cabinet** turned with its node
(`LockerSupply.FootprintDistance`; guns and cans keep 2.5 m from their origin), and within it two
things happen:

- **Resupply, on its own.** A living ground-force player in reach is topped up to what their kit
  says — one pouch's rounds every 0.5 s, one grenade every second, 30 vest points a second — and
  given nothing while anything has hurt them in the last three seconds, §10.7's lockout for units.
  Health is not resupplied. Nothing is sent for it but the record (§7), and the agent stream has a
  `resupply` record for each tick that gave anything.
- **A tap of the use key opens the locker's panel** (`UseAction.OpenLocker`, from the same decision
  table as a gun and a can, `EmplacementSim.Resolve`; the owning client resolves its own tap from
  its predicted frames, so the panel opens without a round trip). The panel chooses the primary,
  the pouches and the vest, and reads out the kit's weight, its speed and its vest's hits to kill
  from the simulation's own functions; while it is open the player stands still, the sampler sending
  neutral frames, and it closes on `E`, `Esc`, a kit taken, death, leaving the reach or the round's
  end. The death screen opens the same panel on the next spawn's kit.

**Choosing a kit is a request, not input**, and that answers the argument this section once made
for the use key alone: a menu's keys would be recorded input the simulation runs on, and 1, 2 and 3
already switch slots. So the panel's keys never reach the frames, and what it chose travels as
`ClientLockerLoadout` (§7). **One validator** takes it (`KitRequest.Check`,
`CombatManager.TryApplyLockerKit`): a living ground-force player, not mounted, carrying nothing,
within the locker's reach plus 0.5 m of latency slack, asking for a kit `Loadout.Sanitize` would not
change — refused, not trimmed — and not within a quarter-second of the last kit taken. A bot and a
policy on the agent socket (the `loadout` op) ask through the same validator, so a person, a bot
and a policy are on one rule. **Taking a kit fills what changed**: a different primary comes with a
full magazine and full pouches, a different vest full; what did not change keeps its state and is
left to the resupply, so opening the panel under fire refills nothing the lockout would refuse.
**A kit taken is also the next spawn's** (`PendingLoadout`); the next spawn's kit alone is
`ClientSelectLoadout`, from the death screen.

A locker still has no state of its own — every locker offers every kit to everybody, always — and
no collider: it is furniture to walk up to, like a can.

**Ground bots** are two of each role (`BotDirector.Equip`, by roster slot: rifleman, marksman,
anti-armour, marksman, rifleman, anti-armour; [`LOADOUT_V2.md`](LOADOUT_V2.md) §8): under
`--bot-ai htn`, the default, in the role's kit (`--bot-kits role`: the rifleman the default build,
four magazines, two grenades, a standard helmet and a light vest; the marksman the marksman build,
five magazines, a grenade, a standard helmet and a neck collar; anti-armour the HESH pump, three
shell carriers, two grenades, a standard helmet and a medium vest; each two pistol magazines), and
under `legacy` the default kit with the role's build. A bot whose primary runs dry puts it away for
the pistol under either AI; an HTN bot with nothing in sight walks back to the locker to be
resupplied (`Rearm`), and goes whatever is in sight once its pistol is dry too; its locker runner
asks the validator for the anti-armour kit ([`HTN_BOTS.md`](HTN_BOTS.md) §5.1). Explosives were left
off them until armour, because a blast
spares friendly *units* and no players; a bot carrying one now holds its fire while a teammate is
within the blast radius plus 2 m of the target, or the target is that close to the bot itself
(`BotPilot.BlastEndangersFriends`, `BotSituation.HoldFire`) — it keeps its ground and strafes
rather than walking into what it is too close to shoot. A bot without an explosive does not pick
armour as a target at all (`GroundSensor.NearestHostileTarget`). And every bot now lets go of the
trigger between shots with a weapon that fires on the press (`BotSituation.SemiAutomatic`): held,
a DMR fires once per target and a launcher once per life, which is what DMR bots had been doing
since M3.5. Since recoil (LOADOUT_V2 LR9), a bot aims against half of its own kick
(`BotTraits.RecoilSkill`), and past 30 m an automatic build fires bursts of `ceil(1.5° / kick)`
rounds — five of the default build — then lets go until the kick is back (`BotSituation.BurstPause`).

Measured on the Test map (`Tests/Scenarios/armour_small_arms.json`,
`locker_launcher_vs_tank.json`): four lanes, one seat each — a rifle at a tank 50 m away, a DMR at a
sniper tower 100 m away, a DMR at a pillbox 60 m away, and a launcher at a pillbox 56 m away. Over
two seeds every rifle and DMR round that arrives deals nothing, and the only damage on the stream is
the launcher's: three grenades of 40 into its pillbox. The same lanes with the old shares restored
(tank 1, pillbox 0.25, tower 0.5) put 35 rifle rounds of 20 into the tank and kill it, and 15 and
18 DMR rounds of 30 and 15 into the tower and the pillbox — so the rounds are arriving, and the
armour is what stops them. A seat spawned 0.75 m from the locker's footprint with a rifle asks it,
a second in, for a launcher kit with three pouches (a `loadout` step), and puts four grenades of 40
into a tank 45 m away, one every 4.3 s — the launcher's 1.5 s cycle and 2.5 s reload, rounded up to
the script's next pull of the trigger. That was with the locker at (8, 0.5, 11). Since it moved,
`locker_launcher_vs_tank`, `locker_resupply` and `locker_resupply_under_fire` still spawn their
seats there, 119–121 m from it, and fail: no kit is taken and no resupply paid
([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) GV0). Moving those spawns to the locker is the fix.

**Not in it:** the ground observation carries the kit's state — grenades, spare rounds, the vest's
points and tier, the load's scale, normalized in the vector since `gdpyr-agent-obs-4` and raw in its
extras ([`AGENT_API.md`](AGENT_API.md) §6.1) — but no field for which primary a seat carries: the
`loadout` op's answer and the `kit` event name it, and a policy that uses a locker remembers what it
took. The strategist's units do not know what the ground force is carrying — a tank does not stand
off from a grenadier, and no unit prefers the unarmoured.

### 10.7 Resupply and the supply truck

Added with the HTN bots' H5 ([`HTN_BOTS.md`](HTN_BOTS.md) §8, D2), because a unit had nothing to
come back from: magazines reload without a reserve and nothing healed, so a unit that walked out of
a fight at a quarter health was a quarter of a unit for the rest of its life.

**The rule** (`Scripts/Sim/Resupply.cs`, engine-free, `Tests/ResupplyTests.cs`): a strategist unit
gets health back at its own `UnitDefinition.RegenPerSecond` while it stands inside a friendly
**supply source's reach** and nothing has hurt it for three seconds (`Resupply.DamageLockoutTicks`).
Two things are sources: every barracks, out to its defended ring (§10.4; never less than 25 m, for a
barracks with no defences), and every living **supply truck**, out to its `SupplyRadiusMeters`.
Reach is measured flat, as the ring is drawn. A truck does not resupply itself; two trucks resupply
each other. The lockout is what keeps it resupply rather than armour: a fight at the door is fought
at the health the units walked into it with. It is a rule of the game, not of a bot — a person's
units heal where a computer strategist's do, under `--bot-ai legacy` as under `htn`. The rates are
five percent of health a second for a rifleman, technical and builder, 2.5 % for the tank: a
rifleman at half health is whole again in ten seconds, a tank from nothing in forty.

| | rifleman | technical | tank | builder | supply truck |
|---|---|---|---|---|---|
| `RegenPerSecond` | 5 | 11 | 17.5 | 4 | 13 |

**The supply truck** is the fifth line in the unit catalog (`Units/supply_truck.tres`, id 4, `8` to
queue): 120 points, ten seconds at the barracks, 260 health that bullets hurt, 6.5 m/s, a pistol,
and a 12 m reach drawn on the ground as a ring in its colour. What makes it a truck is one number,
`UnitDefinition.SupplyRadiusMeters`, as `CanConstruct` makes a builder. Like the builder it is not
a tier, so `UnitCatalog.Tiers`, the computer strategist's army and the defeat condition's cheapest
unit are unchanged.

**On the wire: one catalog line.** Health is already in the unit snapshot as a byte (§6.1), so a
client sees a unit heal with nothing added to any message; the truck is a unit, spawned by the
roster message every unit is. Appending is what the catalog allows (`UnitCatalog`): every other id
still means what it did, and a client built before the truck has no line 4 and draws one with the
defaults a missing definition gets — a rifleman-sized capsule. The agent schema is unchanged
too ([`AGENT_API.md`](AGENT_API.md) §6.2): the truck is a unit with no tier bit, like the builder.

**Who uses it.** A person moves units into a ring. Under `--bot-ai htn` a computer strategist buys
one truck once it has eight fighting units and stations it behind its squads, a depleted squad that
healing can bring back heals at the nearest source instead of being merged, and a wounded unit a bot
ordered, with nothing in sight, walks to a source within 60 m of its reach and stands in it until it
is back to 95 % ([`HTN_BOTS.md`](HTN_BOTS.md) §5.2, §5.3). Legacy's strategist never buys one; its
garrison heals where it stands, inside the ring.

**Ammunition.** Added because the tank was too much for the ground force: a unit that never ran out
could sit on a node and shell it for the whole round. Every strategist unit with a gun now carries
`UnitDefinition.MaxRounds` for it (`Scripts/Sim/Ammunition.cs`, engine-free,
`Tests/AmmunitionTests.cs`). Every round that leaves the muzzle spends one, whatever the magazine
says — the magazine still empties and reloads on the weapon's cadence, and a reload still draws on
nothing; what runs out is the unit's count, so the sniper, whose weapon has no magazine, runs out like
the rest. A unit with none left sees, aims and stands to its target, and does not pull the trigger.
Inside a friendly supply source's reach — the same reach that heals, never its own truck — it is
filled back up at once, every tick, with no lockout: in reach its ammunition is not finite at all. Zero
never runs out, which is what a file that says nothing gets: the dropship, which has no gun. Barracks
defences and structures' guns are not units and are unchanged.

| | tank | rifleman | technical | heavy gunner | sniper | builder | supply truck |
|---|---|---|---|---|---|---|---|
| `MaxRounds` | 30 | 210 | 300 | 600 | 40 | 48 | 48 |
| `PacedMaxRounds`, under `--unit-pacing on` | — | 90 | — | 300 | — | — | — |

The tank's thirty is three minutes of its gun at its fastest — a round every six seconds, the
3 s cycle and the 3 s reload — and a rifleman's 210 seven magazines. On the wire it is one message,
`ServerAmmoState` (`AmmoStateCodec`: 2 B — the count, whose top bit says the side carries its paced
loads — then 4 B — unit id, rounds — for every living strategist unit short of a full load; every
unit not listed is full), reliable, **to strategist peers only**, on
the barracks report's 5 Hz tick to every one that has not been sent the current revision, which every
round fired and every refill bumps — micro-autonomy's scheme (§7). Not in the unit snapshot, which
every ground client receives: what a tank has left is the strategist's to know. The card's status line
shows it (`ammo 24/30`; for several units the mean share left and how many are out), and the overlay
draws a small health bar over every unit on the field, green through yellow and orange to red
(`Scripts/Ui/UnitBars.cs`) — health was already in every snapshot record, so the bars cost nothing.
Under `--bot-ai htn` a unit a bot ordered with under a quarter of its rounds left
(`UnitPlanTraits.AmmoLowFraction`) and nothing in sight goes to a source in range as a wounded one
does, and stays until it is full, which is the moment it is inside (`UnitFact.Wounded` is "wants
resupply"). The agent schema is unchanged.

Under `--unit-pacing on` ([`ENGAGEMENT.md`](ENGAGEMENT.md) §4.4, E7) a kind with a
`UnitDefinition.PacedMaxRounds` carries that instead (`Ammunition.FullFor`; zero carries
`MaxRounds`): the rifleman three magazines, the heavy gunner two belts. The bit above tells the
strategist's client so, whose card would otherwise read the full load off the file. Rounds alone then send no unit to a source: a dry unit under micro-autonomy
picks no target, takes cover within reach of the shooter or the nearest contact and stays down in it,
and leaves its fire team's drill; it counts a quarter of itself in its squad's strength, so a squad
mostly dry is depleted and its commander sends it to a truck (`unit_dry`, `squad_refill`). A payload
from before the bit reads as unpaced, and the size of every payload is unchanged.

### 10.8 Units a structure trains: the sniper and the heavy gunner

A finished **sniper tower** trains **snipers** and a finished **pillbox** trains **heavy
gunners**, each from a queue of its own, as a barracks trains from its. Neither unit comes out of a
barracks (`UnitDefinition.TrainedInBarracks` is false), which is what makes the structure worth
putting up for something besides its gun, and keeps the barracks' card the five things it was.

| | rifleman | sniper | heavy gunner |
|---|---|---|---|
| catalog id, key | 0, `1` | 5, `9` | 6, `0` |
| trained by | barracks | sniper tower | pillbox |
| cost, seconds | 50, 4 | 60, 5 | 90, 7 |
| health, regen /s | 100, 5 | 80, 4 | 140, 7 |
| speed | 4.5 m/s | 4.5 m/s | 3.6 m/s |
| sees, shoots | 45 m, 40 m | 70 m, 70 m | 45 m, 45 m |
| weapon | rifle: 600 rpm, 30 rounds, 2.2 s reload | the tower's marksman: 30 rpm, no reload | `lmg`: 550 rpm, 150 rounds, 6 s reload |
| round | 5.56, 20 | 7.62, 60 | 5.56, 20 |
| cone | 2.5° | 0.45° | 3° |
| suppresses for | — | — | 4 s |

**The sniper** is the tower's marksman on foot: the tower's gun (`WeaponCatalog.Marksman`, one
7.62 round every two seconds, two hits to a kill), the tightest cone of any unit and the longest
reach: it shoots as far as it sees, 70 m, which is as far as the technical sees and so as far as any
unit lifts the fog (§6.2). It is softer than a rifleman and slightly dearer, and it is not armour:
rifles kill it.

**The heavy gunner** carries a belt-fed gun (`WeaponCatalog.Lmg`, id 11: the rifle's round, faster,
and 150 of them — sixteen seconds of fire — before a six-second reload) and fires **suppressively**:
a gunner that loses sight of a live target keeps firing at the point it last saw it for
`UnitDefinition.SuppressSeconds`, as though the target were still there. A player who goes to
ground behind a wall finds the wall still being shot at, and one who stands up to shoot back inside
the window stands up into the burst. The rule (`Scripts/Sim/Suppression.cs`, engine-free,
`Tests/SuppressionTests.cs`) works on what the gunner saw, not on what is true — it keeps firing at
the spot when the player has crawled away from it, which is what fire on a position is. It ends
when the window does, when the player dies, when the point is out of range, when the gunner sees
somebody again, or when it is given an order. While it lasts, the gunner's FSM, its HTN and its
trigger see a target at that point and it holds and fires as it would at a player; its
`TargetOwnerId` stays empty, so no squad-mate takes a wall for a focus. **It is not a status on the
player**: nothing touches a player's aim or view, because a ground-force client predicts its own
shots and a spread the server widened without saying so would be a misprediction on every round.

**Training** (`Scripts/Rts/UnitManager.Training.cs`) is a barracks' rule pointed at a structure:
`Structure.Queue` is the same `BuildQueue`, so a unit is charged for when it is queued, cancelling
the last one refunds it, and one comes out at a time. A site trains nothing and cannot be queued at.
The door is worked out rather than authored (`Scripts/Sim/StructureTraining.cs`,
`Tests/StructureTrainingTests.cs`): the wall facing the nearest friendly barracks — the side away
from what the structure was put up to face — or the next wall round that no other structure's
footprint is on. Fresh units stand in rows along it and walk to the structure's rally point, six
metres straight out until the strategist moves it. **A knocked-down structure refunds its queue**:
the strategist paid for units and gets the units or the points. `UnitManager.QueuedUnits` counts
units on a structure's queue as it counts a barracks'.

**For the strategist:** click a finished tower or pillbox and the card is its queue — one button,
the queue, the progress bar, cancel — and a right-click on the ground with no units selected moves
its rally point. `9` and `0` queue a sniper or a heavy gunner without a click: at the selected
structure if it trains that unit, else at whichever of the side's has the shortest queue.

**On the wire:** three requests, and one report. `ClientTrain(slot)`, `ClientCancelTrain(slot)` and
`ClientTrainingRally(slot, point)` are validated as a barracks' are — the sender is a strategist,
the structure is theirs, standing, finished and trains something. `ServerTrainingState(slot,
queued, progress)` goes out at the structure report rate (5 Hz) while a queue's depth or its head's
progress changes, and to a joining peer for every queue with something on it; what the head is
needs no saying, because a structure trains one kind of unit. The units themselves are units: the
roster message spawns them and the unit snapshot carries them. The two catalog lines and the weapon
line are appends, so every older id still means what it did. A unit-built event names a structure
as `barracks = -(slot + 1)` ([`AGENT_API.md`](AGENT_API.md) §8).

**Not in it:** the computer strategist — legacy and HTN alike — trains neither; it is a person's
and a policy's choice for now. A strategist policy can train with `{"cmd":"build","slot":n}`
([`AGENT_API.md`](AGENT_API.md) §7.4), and its observation has no tier bit for either unit and no
structure block, as for the builder and the truck.


### 10.9 Hand grenades

Every strategist unit on foot carries **three hand grenades** (`UnitDefinition.Grenades`, by
default `GrenadeSim.Carried`, which the technical, the tank, the supply truck and the dropship set to
0), and a ground-force player as many as their kit's grenade pouches, at most three — three in the
default kit ([`LOADOUT.md`](LOADOUT.md) L-D1, L-D3). They are **anti-personnel**: a wide blast that kills a person near it, and a
quarter of that to a vehicle or a structure.

| | hand grenade | launcher grenade (§10.6) |
|---|---|---|
| catalog id | 12 (`WeaponCatalog.HandGrenade`) | 4 |
| leaves at | 18 m/s, 10° above the sights | 90 m/s, along them |
| goes off | on a 3 s fuse, from the throw | on contact |
| direct hit | nothing — it drops at their feet | 40 |
| blast | 140 at the centre, to nothing at 7 m | 90, to nothing at 5 m |
| a person (100) | killed within 2 m; 80 at 3 m, 40 at 5 m | 40 from a direct hit, or up to 90 from the blast |
| a vehicle, a structure | a quarter: at most 35 | all of it |

**Throwing.** `G` (`throw_grenade`, `InputButtons.Grenade` — bit 11 of the frame, which was spare,
so the frame is still twelve bytes). It is the off hand's: it throws whatever slot is up, while
reloading, and without lowering the sights, and a trigger pulled on the same tick fires too. A
mounted gunner cannot throw. One throw per press, at most one a second, and no more carried than
the kit's grenade pouches, three at most ([`LOADOUT.md`](LOADOUT.md) L-D1); a respawn refills them,
and so does a weapon locker's resupply, one a second to a player within a metre of it and not hurt
in the last three seconds ([`LOADOUT.md`](LOADOUT.md) L-D7). The grenade leaves the eye 10° above where the player is
looking (`GrenadeSim.ThrowDirection`): from a standing eye on flat ground, looking level puts it 17 m
off a second later, and looking 35° up puts it 33 m off with 0.3 s of fuse to spare; much higher
than that and it goes off in the air. It is lag-compensated as a shot is (§4.3).

**The fuse** is the round's `LifetimeSeconds`, on a round marked `Fused` (`ProjectileStats.Fused`,
`Weapons/projectiles/hand_grenade.tres`). Anything that would stop a bullet stops a grenade — the
world, a player, a unit, a structure — and it comes to rest there: ten centimetres back along its
flight, then straight down to the first floor (`CombatManager.Settle`, one ray). So a grenade that
hits a wall lies at its foot, one that hits the top of a low wall lies on it, and one that hits
somebody lies at their feet and hurts nobody until it goes off. It does not bounce or roll. While it
lies there it flies no chord and touches nothing (`ProjectileSim.Land`, `Projectile.Resting`); when
the fuse runs out its last chord is marked `Detonates` and it goes off where it is — in the air if it
is still flying — with nobody as its direct victim (`CombatManager.Detonate`). The blast is the
launcher's rule (`CombatManager.Explode`): it reaches through walls, it hurts every player in reach,
the thrower and their teammates included, and it spares units on the thrower's own side.

**Against vehicles and structures** it is the round's own share, applied after the armour rule of
§10.6 (`Armour.DamageTaken(amount, explosive, bulletScale, roundScale)`): a grenade is an explosive,
so it does hurt a tank, a pillbox and a tower, but its `VehicleDamageScale` and `StructureDamageScale`
are 0.25. A vehicle is a unit whose definition says `IsVehicle` — the technical, the tank, the
supply truck and the dropship — which is a separate flag from armour on purpose: three of the four
are vehicles a bullet hurts. Every other round's shares are 1, so nothing else changed.

**Units throw** (`UnitManager.ServerThrow`) at the player they are fighting when they are 6–28 m off
and either behind something or slower than 2.5 m/s — standing or crouched, not walking — and at most
once every six seconds (`GrenadeSim.ShouldThrow`, `GrenadeSim.AiReady`). "Behind something" is a
target whose chest is hidden and head is not (`Unit.AimsHigh`, under `--bot-ai htn`), or the point a
heavy gunner is suppressing after its target went to ground (§10.8) — the gunner throws at the place
the player ducked. It is aimed at the player's feet on the low arc, solved in a vacuum and then
corrected against the integrator the round flies with (`GrenadeSim.TrySolve`), with the unit's own
accuracy cone. A reflex, like the trigger: the same under either AI and whoever gave the order. A
unit's blast spares its own side, so it has nobody near the target to mind. It is decided at the
scan rate, staggered by unit id (six times a second): solving the arc costs about 140 µs, and a
target slow enough to throw at is where it was a sixth of a second later.

**Ground bots throw** (`BotPilot.GrenadeAim`) at the unit they are fighting by the same rule, when it
is on foot — never at a vehicle or a structure — and when the blast would reach neither the bot nor a
teammate (`BotPilot.BlastEndangersFriends`, the launcher's check, with the grenade's 7 m). The pilot
works out the arc and the look that throws along it (`GrenadeSim.LookFor`); the brain turns to it at
its own rate, with its own held error, holds its fire meanwhile, and presses the key once it has
reacted and is pointed within its fire angle (`BotBrain.ShouldThrow`). Unlike a shot, a throw needs
no clear line: a target behind a wall is what it is for. The decision is remade at the scan rate, or
when the target changes.

**On the wire:** no new message. A throw is a `ProjectileSpawn` with weapon id 12, and the owner
predicts it as it predicts a shot — the grenade leaves the hand and the count drops on the tick the
key went down. Its spawn is matched to the prediction by kind as well as tick, so a grenade and a
rifle round fired together each find their own. Landing is a `ProjectileHit` with the new
`HitFlags.Landed` (bit 3) and the rest point: a client puts its copy down there rather than taking
it out of the air, and it lies there until the blast, which is a second `ProjectileHit` with
`Exploded`. The count a player has left is in the last two bits of the snapshot's flag byte (bits
6–7, `WeaponFlags.Grenades`, so the most a body carries is `SimConfig.MaxGrenades`, 3), applied to
the owner's prediction once it acknowledges its last throw, as the magazine is; the kit byte's
grenade pouches are the ceiling (§7). A unit's grenades are server-side and not replicated. On the agent stream
([`AGENT_API.md`](AGENT_API.md) §8) a player's grenade's `damage` and `kill` records name weapon 12,
and a ground seat's observation counts what it has left: `self.grenades` among the extras, and
`kit.grenades`, over three, in the vector since `gdpyr-agent-obs-4` (§6.1 there).

**Not in it:** the RL action space in `tools/` has no grenade head (the
raw `grenade` button works on the socket); a unit does not get out of the way of a grenade, and
neither does a bot; and the computer strategist does not plan with grenades — its units throw them
on their own. Not run in Godot here: everything above that is engine-free is in
`Tests/GrenadeTests.cs` and `Tests/BotBrainTests.cs`.

### 10.10 Vehicles that carry units: the technical's seats, and the dropship

Added as M10 ([`VEHICLES.md`](VEHICLES.md)), which lifts the "Dropships and troop carriers" cut
([`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §5): the technical gets seats that units are
ordered into and let out of, and a vertical take-off and landing dropship does the same from the air.
Until then the only way to move a squad was to walk it, at 4.5 m/s.

**The rule** (`Scripts/Sim/Cargo.cs` and `Scripts/Sim/Flight.cs`, engine-free,
`Tests/CargoTests.cs` and `Tests/FlightTests.cs`; the engine half is `Scripts/Rts/UnitManager.Cargo.cs`
and `UnitManager.Flight.cs`). Any unit on foot rides, one seat each, and no vehicle carries a vehicle.
Told to **embark**, the units that can ride walk to the vehicle and get in as each comes within reach
— both radii and a metre, measured flat, inside the 4 m band a capture pad uses — nearest first until
the seats are full; the rest stop where they are, and a boarder that has not arrived in 20 s gives up.
The vehicle holds where it is and waits: an order given to it while they are on their way is kept for
when they are aboard. **A rider stays a unit** — same id, same health — alive, hidden, solid to
nothing, not simulated and pinned to its vehicle's position every tick; everything outside the unit
loop that asks whether a unit is there to be hit, seen, counted on a node or selected asks
`Unit.IsOnField`. Only the counts of the side's army keep counting riders — the defeat condition's,
and the computer strategist's census of builders and trucks — because they are still its army. Told to **unload**, the vehicle stops — the dropship lands — and each rider
gets out at the first exit slot round it that is in the field, in sight of the vehicle, on the
ground, on the navigation mesh and clear of bodies; one with nowhere clear stays aboard and is tried
again. A vehicle whose loader is no longer a seated strategist unloads on its own. A vehicle
**destroyed** with riders throws them out round the wreck, each dealt half its maximum health in the
killer's name, if it was within 4 m of the ground; higher than that, everybody aboard dies. Wrecks
are resolved after the projectile step, so the blast that destroyed the vehicle never touches them
and the order the units are listed in decides nothing.

**The dropship flies** a straight line over everything at 14 m and lands whenever it has nowhere to
go: on arriving, on a stop or a hold, and to be boarded or unloaded. Below 10 m it moves only up and
down, clear of every roof on the map. It comes down only on a spot it found clear first — the
ground, not a roof or a block, on the navigation mesh, with nothing in a hull-wide cylinder up to
10 m — trying the point, then rings at 6 m and 12 m; with none it holds at cruise and says so, and at
2 m it waits for anybody under it to move. Off the ground it is on no collision layer and meets only
the world. It carries no gun, so it never picks a target: an attack order is somewhere to fly.

| | technical | dropship |
|---|---|---|
| catalog id, key | 1, `2` | 7, `T` |
| seats | 4 | 8 |
| cost, seconds | 150, 9 | 250, 14 |
| health, share of a bullet | 220, 1 | 400, 0.5 (§10.6) |
| speed | 8 m/s | 12 m/s in the air, none on the ground |
| sees, shoots | 70 m, 50 m | 40 m (from 16 m up), nothing |
| body | radius 1.0, height 2.2 | radius 2.0, height 4.0 |
| a rifleman gets in from | 2.4 m | 3.4 m, once it has landed |
| exit slots for a rifleman | 26 | 36 |
| flight | — | cruise 14 m, climb 4 m/s, descent 3 m/s, clear 10 m |

**On the wire: no new server message.** The unit record stayed 13 bytes (§6.1; 14 since the tactics
plan's T3 split its flag byte): bit 3 of its flag byte said aboard, bits 4–5 the flight phase, bit 6
no room to land, and a passenger's yaw field names its vehicle. A client counts each vehicle's passengers from the records that name it.
The two requests are `ClientEmbark` and `ClientUnload` (§6.3, §7), checked as an order is. The
dropship is one catalog line, appended, so every older id means what it did; `DemoFormat.Version`
went to 2 for the flag byte ([`DEMOS.md`](DEMOS.md) §6). The agent API is additive
([`AGENT_API.md`](AGENT_API.md) §6.2, §7.4, §7.5, §8): two commands, four `list_units` fields and
three events, with the observation schema and the action heads unchanged. **One build for
everybody**: there is no join-time protocol check, and new `[Rpc]` methods on `UnitManager` can
renumber its RPCs, so a server and a client from either side of this change misroute every unit RPC
silently rather than failing a decode. That was already the practice; this is the change that makes
it load-bearing, and a protocol version in the join handshake is a small change worth making first.

**Who uses it.** A person right-clicks a friendly vehicle with units selected, presses `U` or the
card's **Unload**, and queues a dropship on `T`. A policy sends `embark` and `unload`. The playtest
harness starts units aboard and scripts a strategist seat's commands ([`AGENT_API.md`](AGENT_API.md)
§9.1), and four scenarios check it, all passing in Godot: `technical_boards_squad`,
`technical_carries_squad`, `technical_wreck_ejects` and `dropship_lands_to_unload`. **No computer
strategist loads anything** (V-D9): riders, boarders, a vehicle with anybody aboard or on the way, and
every aircraft are left out of its command outright ([`HTN_BOTS.md`](HTN_BOTS.md) D1), so a person's
loaded truck is never recruited as a scout. Under `--bot-ai htn` a unit walking to get in, or a vehicle unloading, is never
pulled off it to retreat or resupply. Ground bots do not see riders, and walk to the ground under an
airborne dropship to shoot at it.

**Not in it** ([`VEHICLES.md`](VEHICLES.md) §14): the computer strategist using vehicles at all;
unloading at a point; firing from the technical's bed; seat sizes and vehicles carrying vehicles; a
helipad; a transport block in the agent observation; ground bots leading a launcher round against an
aircraft, and a door gun.

### 10.11 Crew vehicles: the 4x4 and the helicopter the ground force drives

Added as M12 ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md)): a 4x4 technical — a sprung chassis, a
mounted 12.7 mm gun, a passenger in the bed — and a helicopter with a passenger in its door, driven
and flown by ground-force players from their own input frames. They are not §10.10's vehicles,
which are the strategist's units, ordered by clicking, their riders hidden and inert: these are
predicted on the driver's client, and their passengers shoot. In code they are **crew vehicles**
(`Crew*`), because `Vehicle` and `IsVehicle` already mean a strategist unit that is one; players,
the HUD and the agent API call them the 4x4 and the helicopter.

**The rule** (engine-free in `Scripts/Sim` — `FourByFour.cs`, `Helicopter.cs`, `CrewSeats.cs`,
`CrewCombat.cs`, `Ramming.cs`, `PoseHistory.cs`, `CrewLedger.cs`, `VehicleKiosk.cs`, each with its
`Tests/*Tests.cs`; the engine half is `Scripts/Fps/CrewVehicle.cs` and `CrewVehicleManager.cs`). A
crew vehicle is a `CharacterBody3D` on a fourth physics layer, Vehicles, in a registry of its own
with four slots, never a `Unit`: a unit is never predicted, never fogged, and counts towards the
strategist's defeat. Its step is a pure function of its state, the input frame and its ray contacts
— six wheel rays and six spring-dampers on three axles for the 4x4, one height ray for the helicopter — so a
replay re-runs it; the collider stays upright and the attitude is drawn on the mesh. **Seats are the
use key**: beside a hull a tap of `E` gets in at the free seat whose door is nearest; seated, a tap
gets out and a hold moves to the next free seat — rows of the one table that already answered for
guns, cans and the locker (`EmplacementSim.Resolve`). Anybody gets in at 3 m/s or less, a helicopter
only on the ground, and out of a helicopter only 4 m or less above it. A seated body is on no layer
and is pinned to its seat every tick with the vehicle's velocity and the seat's capsule as its
hitbox, so units lead it, the fog sees it and the hitbox ring records it with no code of their own.
Bodies are solid to vehicles and vehicles are not solid to bodies: a hull pushes a player or a unit
aside through their own `MoveAndSlide`, and nothing on foot stops a truck.

**Combat.** Drivers and pilots do not fire. The gunner fires the 4x4's gun — weapon 14, the
12.7 mm round at 450 rpm from a 100-round box — through `FireMounted`, as at an emplacement; a
passenger fires their own primary and pistol inside the seat's arc, never a grenade, the hammer, a
drone or a locker kit. **A seated shooter's round leaves from the pose that shooter's client drew**:
each vehicle keeps a 32-tick pose ring, and each input packet says how far behind its newest frame
the client was drawing the vehicles (§7), so over an 80 ms link at 18 m/s round and tracer left at
most 0.9 cm apart where the server's own tick put them 3.6 m apart. A round from a seat never hits
its own vehicle or anybody in it. Hulls are oriented boxes in `FirstContact` after the units and
structures; an enclosed seat's capsule lies inside its hull box, so a round meets the hull first and
a blast skips the driver and the pilot, while the gunner and a passenger are exposed. Armour is
§10.6's one number: bullets do 0.15 to the 4x4 and 0.2 to the helicopter, explosives their damage
times the round's `VehicleDamageScale`, and a round's `VehicleImpactDamage` replaces its damage on a
direct hit — the tank's is 1,000, so one direct hit destroys either while its blast still does up to
80. A wreck throws everybody aboard out, each dealt 50 as an explosive in the killer's name — a
helicopter destroyed more than 4 m up kills everybody aboard — and burns for 2 s. **Running units
over**: a hull that strikes one of the strategist's units on foot at 8 m/s or more, measured where
it touches and towards the unit, kills it with weapon 15, the ram, in the name of whoever is at the
controls or left them under 3 s before; slower, the unit is pushed aside unhurt, and the strategist's
vehicles are never run over. The vehicle loses no speed and takes no damage from it, so the driver's
prediction never depends on units its client sees a round trip late.

**The kiosk.** One beside the weapon locker in the bunker (§10.6), whose panel — a tap of `E` within
1 m of it — asks for either kind with `ClientRequestVehicle`. One validator (`KioskRules.Check`)
answers a person, a bot and a policy's `vehicle` op alike, and a vehicle taken goes on its kind's pad
outside the bunker. At most one of each kind is alive; both are ready when the round starts, and the
next is ready 45 s or 90 s after the last is lost — destroyed, or taken away after a minute empty
with nobody of the ground force within 15 m.

| | 4x4 | helicopter |
|---|---|---|
| kind id, file | 0, `Vehicles/four_by_four.tres` | 1, `Vehicles/helicopter.tres` |
| seats | driver (enclosed), gunner at the mounted gun, passenger in the bed | pilot (enclosed), passenger in the left door |
| health, share of a bullet | 600, 0.15: 200 rifle hits | 450, 0.2: 113 rifle hits |
| a tank's direct hit | destroyed | destroyed |
| speed | 18 m/s forward, about 4.5 s from rest; 6 m/s in reverse | 22 m/s forward, 10 m/s sideways or back; climbs at 5 m/s, descends at 6, to 25 m above the ground |
| controls | `W`/`S` throttle, brake and reverse, `A`/`D` steer, `Space` handbrake; springs at 1.6 Hz, damping ratio 0.3 | `W`/`S`/`A`/`D` move, `Space`/`Ctrl` up and down, the look turns it at up to 90°/s |
| at the kiosk | one alive; the next 45 s after it is lost | one alive; the next 90 s after |
| runs a unit over at | 8 m/s | 8 m/s, when its cabin or boom is low enough to touch one |
| gets in · gets out | at 3 m/s or less · always | on the ground · 4 m or less above it |

**On the wire: one new server message and one request** (§7). `ServerCrewVehicles`, unreliable on
the player snapshot's tick, is a 9-byte header — the tick, a count, and each kind's line at the
kiosk — and a 46-byte record a vehicle: slot, kind and flags, position, velocity, yaw and yaw rate,
the chassis's or the tilt's attitude and its rates, the 4x4's steering or the rotor, health, the
gun's box, the driver's acknowledgement and the three seats' peers
(`Scripts/Sim/CrewVehicleCodec.cs`, total on decode). That acknowledgement is the slot the server
stepped (`ServerInputQueue.ConsumedTick`), its own frame or a repeat, not the last real frame the
player snapshot acknowledges: a vehicle is stepped once a slot whatever arrives, and acknowledging
the last real frame corrected a 4x4 by 2 m after seven starved slots. **The driver predicts**
through the character's input ring and a second ledger (`CrewLedger`: 3 cm, 0.5 m/s, 0.5°),
replaying the vehicle's step, rays and `MoveAndSlide` over the stored frames; a correction is drawn
away on the hull at the character's 50 ms half-life. Everybody else interpolates it at the render
clock, smoothed so that a whole-tick correction of the clock is slewed over ten ticks rather than
jumping a truck and the passenger looking out of it 30 cm (`SmoothRenderClock`). Over 80 ms RTT with 20 ms of
jitter the driver's error on the straight at 18 m/s was 0.33–0.47 cm on average, the record's
resolution, with no replay. **Fog** is the players' rule (§6.2): a strategist's packet carries a
vehicle while the side's sensors see its hull's centre, and a seated player exactly when it carries
their vehicle, so the two never disagree about who is in it. The input frame stays twelve bytes and
the player record 32; the input packet's header gained one byte (§7). `DemoFormat.Version` went to 5
for a `CrewVehicles` record ([`DEMOS.md`](DEMOS.md) §2). Weapon ids 14, the gun, and 15, the ram,
are appended to the catalog. The agent API is additive ([`AGENT_API.md`](AGENT_API.md) §7.1, §8,
§9.1): the `vehicle` and `list_vehicles` ops, seven events, a vehicle spawn and a seat placement,
with the observation schema `gdpyr-agent-obs-4` unchanged. **One build for everybody**, as §10.10
says: the new RPCs are on a new autoload, `CrewVehicleManager`, so a server and a client from either
side of the change misroute or drop them rather than failing a decode.

**Who uses it.** A person, at the kiosk and with `E`, the movement keys and the mouse
([`README.md`](../README.md)); on the `~` console `vehicle <4x4|helicopter|clear>` puts one in front
of them offline or on a listen host, and `kiosk <4x4|helicopter>` asks the kiosk from anywhere. A
policy asks the kiosk with `vehicle` and gets in, drives and gets out with the frame's `use` button,
axes and look. The playtest harness puts vehicles down and seats players in them, and sixteen
scenarios check it, all passing in Godot (`vehicle_*`, `heli_*` and four `htn_bot*`). Under
`--bot-ai htn` a ground bot with nothing in sight gets into a person's stopped vehicle within 15 m,
at the gun first, fights from the seat with its own aim and gets out when the person leaves the
controls; with nobody or only a bot at them none gets in, and the legacy bots never do
([`HTN_BOTS.md`](HTN_BOTS.md) §5.1). Bots never drive or fly. The strategist's units shoot at the
occupants, leading by the vehicle's velocity, and their rounds meet the hull. The debug HUD's
`vehicles` row counts them, who is aboard, the kiosk's lines, units run over and, on the driver's
client, mispredictions and replays.

**Not in it** ([`GROUND_VEHICLES.md`](GROUND_VEHICLES.md) §15): damage from collisions to players or
to a crew vehicle, and ramming the strategist's vehicles; units that get out of a vehicle's way;
repair and rearming at the kiosk; bots that drive or fly, and the computer strategist answering
vehicles; grenades, the hammer and the drone from a seat, and getting out above 4 m; a vehicle block
in the agent observation; more kinds, more seats or a second kiosk; and rewound hits against hulls,
which are tested where they are now, as a unit's capsule is (§5). Everything drawn — the greybox,
the chase camera, the wreck, the kiosk's panel — has been driven headless and never looked at, and
none of it has run on a dedicated server over a real link.

---

## 11. Demos

The tick model §2 and §3 describe has one property that is worth more than it cost: the simulation
reads nothing but the recorded `InputFrame` for the tick, and `PlayerManager.SimulatePlayers` is the
one place a character's intent — a socket, a device or a bot's brain — becomes that frame. Writing
the frame out there writes the round down. That is the input journal Quake III's `com_journal` is
named after, and it is what a demo is here.

Two consequences follow from the authority model rather than from a decision.

**Only the authority can journal.** A client is never told what anybody else pressed (§1), so a
client's demo is what it *was* sent — its own input and the snapshots — and plays back by
interpolation rather than by re-simulation. The two kinds are `Journal` and `Stream`, and `record`
writes whichever the process it is running in can.

**A journal alone is not enough to draw.** Physics is not bit-exact across builds and the RTS half
is not journalled at all, so the file also carries the snapshots the authority broadcast, verbatim:
the player snapshot at `SnapshotRate` and the unit snapshot at `UnitSnapshotRate`, the same bytes
§7's message set already puts on the wire. Playback re-runs the movement step over the journal at
the full tick rate and lets those keyframes correct it every second tick, which is the same
arrangement §3.2 uses on a client — predict at 60 Hz, correct at 30 — pointed at a file instead of a
socket.

The demo's version is therefore tied to the wire's: the payloads are the codecs' own bytes and a
protocol change invalidates old demos. `DemoHeader.IsPlayable` makes that a refusal rather than a
mystery, and the same check refuses a demo recorded at a different `SimConfig.TickRate` — every
recorded tick index would mean something else.

The whole of it, including what this first cut does not replay, is [`DEMOS.md`](DEMOS.md).

---

## 12. Maps on the wire

Added by the level editor ([`LEVEL_EDITOR.md`](LEVEL_EDITOR.md) LE7, LE8). A **data map** is a file,
at most 1 MiB, that every peer builds the same world from: no float in it, the samples exact, and its
SHA-256 its name (LEVEL_EDITOR §6.8). A scene map is still its catalog id, as [`LAN.md`](LAN.md) §3.4
has it, and costs nothing new.

**Naming the map.** `ServerMap(id, hash, length, name, nonce)` is sent to each peer as it connects,
ahead of the roster, on the default channel. For a scene map the hash is empty and the length 0. For
a data map the hash is 64 lower-case hex digits and the id the catalog's only when it is bundled; a
client finds the map by its hash — in its build, its cache, its own maps — whatever the id says. The
nonce is 16 random bytes for this connection (§12.3).

**Fetching it** (`Scripts/Sim/Level/MapTransfer.cs`; the engine half is
`Scripts/Net/MapTransferService.cs`, at `/root/NetworkManager/MapTransfer`). A client that has not got
the map sends `ClientRequestMap(hash)` and is sent the file as `ServerMapChunk`s: a little-endian
`u32` index and 1,024 B of the file, every chunk but the last, about 1,035 B on the wire with Godot's
header — one datagram, under ENet's MTU, never a fragment.

| | Rule |
|---|---|
| The server | sends only the map it plays, from the bytes it loaded, and only to a peer that asked once on its connection for that hash; a second request, or one for another map, is sent nothing. One chunk a tick to a peer, at most four a tick across peers, the peers taken in turn |
| The client | knows the hash and the length before the first chunk; refuses a hash that is not 64 lower-case hex digits, a length of nothing or over 1 MiB, a chunk out of turn, past the end or of the wrong size, and 10 s of real time with nothing arriving — real time, since the menu that waits does not tick |
| At the last chunk | the bytes are hashed, read and validated against this build, and only then kept in `user://maps/cache/<hash>.map` and played. A refusal keeps nothing, says why, and drops the link |

The client is connected and held off the field while it fetches, as a person who has not picked a
side is (§7's `ServerRequestRoleChoice`). Its role request is kept.

### 12.1 Transfer channel 1

The seven messages after `ServerMap` are `[Rpc(TransferChannel = 1)]`, reliable. A chunk is a
reliable message on the same link as the round, and ENet holds each channel's reliable messages
behind its own lost ones: on the default channel a lost chunk would hold back every reliable message
the round sent after it. `TransportFactory` is not touched — a host made with the default channel
count has 255 — and `create_server`'s `max_channels` must stay unset, since at 4.6 it lands in the
incoming-bandwidth position (LEVEL_EDITOR §3).

LE7 measured it behind a relay that dropped datagrams: of 104 reliable messages sent on the default
channel after a chunk, 60 arrived ahead of a chunk sent before them, and of 104 sent on the map's
channel, none. Which is the point: the round's messages do not wait for the map's, and the map's
arrive in order (LEVEL_EDITOR §11, LE7).

### 12.2 Uploading to a dedicated server

Off unless the server was started with `--map-upload-token <token>`, which the deploy unit never
passes ([`DEPLOYMENT.md`](DEPLOYMENT.md) §3.1). With no token every offer and next-map request is
answered `uploads_off` and every chunk is dropped.

| Message | Arguments | Answer |
|---|---|---|
| `ClientOfferMap` | hash, length, proof | `ServerMapOffer`, by number: `ok` 0, `have_it` 1, `uploads_off` 2, `bad_proof` 3, `too_large` 4, `busy` 5. Asked in the order `uploads_off`, `bad_proof`, `too_large` (nothing, or over 1 MiB), `have_it`, `busy`, else `ok` |
| `ClientMapChunk` | a chunk, as `ServerMapChunk`'s | — : after `ok`, from that peer alone, a chunk a tick |
| — | — | `ServerMapStored(hash, error)`: kept as `cache/<hash>.map`, or why not |
| `ClientSetNextMap` | hash, proof | `ServerNextMap(answer, hash)`: `ok` 0, `ok_stays_down` 1, `playing` 2, `uploads_off` 3, `bad_proof` 4, `not_here` 5, `pinned` 6, `not_written` 7 |

The server takes one upload at a time, through the same receiver a client fetches with, and writes
nothing until the bytes hash to the offer, read and validate; the name on its disk is the hash it
worked out, never anything a peer sent. A next-map request writes `maps/active`; when the round in
progress has had its intermission, the server keeps its link up a second, so that what it has said
arrives, closes it and exits 0, and its supervisor starts it on the new map. Nothing tells a client
why it was dropped (LEVEL_EDITOR §9.5, §14).

### 12.3 The proof

`HMAC-SHA256(token, nonce ‖ hash ‖ op)`: the connection's 16-byte nonce, the map's hash as its 32
bytes, and one byte of op — 1 to upload a map, 2 to name the next one. It is keyed by the token as
UTF-8 and compared in constant time; the token never crosses the wire. A proof is good for one map,
one op and one connection: sent on another connection, which was sent another nonce, it is
`bad_proof`. The proof is asked for before anything else is said, so a peer without the token learns
nothing of what the server has.

The link is not encrypted, and what a proof is made over crosses it in the clear beside it: whoever
hears one can try tokens against it at leisure. So a token is 16 to 256 characters with no space, a
shorter one is a fatal start-up error, and a long random one is the defence (LEVEL_EDITOR §13).

### 12.4 What a map costs the round

A fetching peer is sent 61,440 B/s — a chunk a tick — over §7's 21 KB/s, before it is on the
field: 0.45 s for a 27 KB map, 2.5 s for the largest file a map of this field can be (151,643 B,
LEVEL_EDITOR §10), 9.1 s for the largest a large map can be (561,944 B, LARGE_MAPS §8) — the
bundled canyon, 161,435 B, is 2.6 s — and 17.1 s for the reader's limit of 1 MiB. Four chunks a tick go out in all,
245,760 B/s: more than four peers fetching share them in turn, and six are each sent a chunk every
tick and a half.
