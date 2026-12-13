# gdpyr

Greybox prototype of an asymmetric 6v2 FPS-vs-RTS round. Godot 4.6, C# (`net8.0`),
dedicated-server authoritative.

- [`docs/IMPLEMENTATION_PLAN.md`](docs/IMPLEMENTATION_PLAN.md) — scope, architecture, milestones
- [`docs/NETCODE.md`](docs/NETCODE.md) — tick model, message set, ballistics, fog of war
- [`docs/AGENT_API.md`](docs/AGENT_API.md) — headless play for external policies: RL agents on
  either side, and scripted playtests for coding agents
- [`docs/TRAINING.md`](docs/TRAINING.md) — training a policy for either seat against a headless
  server, in C#, with [RLMatrix](https://github.com/asieradzk/RL_Matrix)
- [`docs/RL_ARCHITECTURE.md`](docs/RL_ARCHITECTURE.md) — which algorithm to reach for in 2026, what
  changed since PPO, and the order to run things in here
- [`docs/HTN_BOTS.md`](docs/HTN_BOTS.md) — hierarchical task network planners for the ground
  bots, the RTS units and the computer strategist, on FluidHTN — what it is, what it was checked to
  do, what it costs, and the phases; H0–H5 are built, and since H6 the HTN bots are the default,
  with scenarios of their own and the legacy bots pinned for training
- [`docs/COVER.md`](docs/COVER.md) — cover: the low walls and blocks on the map, where the HTN
  bots and units stand to fight from behind them, aiming at what shows over a wall, and the
  computer strategist's builder laying sandbags in front of the squads it keeps holding ground
- [`docs/TACTICS.md`](docs/TACTICS.md) — unit tactics without micro — taking cover from
  the shooter, gunners suppressing for a rifle assault, snipers firing from concealment, grenades
  behind cover, a move to a control point that fights its way there, units holding ground covering
  an exposed builder while it builds, and a per-unit switch the strategist turns it off with; T0–T9
  are built, on by default since T8, with what bot-only rounds measured on and off
- [`docs/ENGAGEMENT.md`](docs/ENGAGEMENT.md) — engagement pacing: why a handful of units is a
  wall of fire without it (full-auto triggers, every unit on one player, one crowd on one wall),
  and the change — bursts, at most two units aiming to hit one player while the rest put rounds
  round them, fire teams on separate axes, spacing, a crouch between bursts, fewer rounds — with
  the numbers from a model script; E0–E8 are built behind `--unit-pacing on`, off by default,
  with what bot-only rounds and the suite measured on and off
- [`docs/SQUADS.md`](docs/SQUADS.md) — standing production, squads and squad orders for the
  strategist: a barracks or training structure set to queue a unit every N seconds while the
  points last; squads 1–8 that outlive their orders and take a rule's units as reinforcements; and
  squad commands — the plain orders, **Take** a control point and **Assault** a point or a contact —
  that gather at a staging point before going in, on the commander's squad domain; SQ0–SQ7 and SQ9
  are built, with what each phase ran and measured; SQ8, fire teams for a person's assault, is
  optional and not built
- [`docs/AI_DEBUG.md`](docs/AI_DEBUG.md) — spectating, and the AI debugger: every bot's, unit's
  and commander squad's HTN with the running, planned and paused tasks marked on it, as text, a
  graph and lines in the world
- [`docs/DEMOS.md`](docs/DEMOS.md) — recording a round and watching it back: the console, the
  journal, and what playback does with it
- [`docs/VEHICLES.md`](docs/VEHICLES.md) — vehicles that carry units: the technical with seats,
  boarding and unloading, and a vertical take-off and landing dropship
- [`docs/GROUND_VEHICLES.md`](docs/GROUND_VEHICLES.md) — vehicles the ground force drives; GV0–GV9,
  all built: a 4x4 — a six-wheeled buggy on three sprung axles, drawn as a model whose wheels
  roll, steer and ride on their wishbones — with a mounted gun and a passenger in the bed, and a
  light helicopter, an open space frame drawn as a model whose rotors turn, with a passenger on a
  seat outside it either side, predicted on the driver's client; passengers fire their
  own weapons, from where their own screen drew the seat; a kiosk beside the weapon locker hands one
  of each out on a respawn timer; 200 rifle hits destroy the 4x4, one direct hit from a tank either;
  either kills a strategist's unit on foot that it strikes at 8 m/s or more; HTN bots ride along
  with a person; and what is left for a person at the controls to check
- [`docs/LOADOUT.md`](docs/LOADOUT.md) — superseded by LOADOUT_V2 below, kept as the record of
  L0–L8: the ground force's loadout: a locker panel for
  the primary, spare magazines or grenades and body armour, weight that sets movement speed, and
  resupply at the locker; L0–L8, all built — how much bots fire in a life,
  which raised the default kit to five spare magazines; the kit itself: finite primary
  ammunition, no primary at all, and the player record that carries both; taking a kit at the
  locker, one validator for a person, a bot and an agent; body armour, a vest that takes a
  share of each hit until its points run out; weight, which sets how fast a kit moves;
  resupply within a metre of the locker, paced, and not under fire; the locker's panel on
  `E`, which is also the death screen's editor of the next spawn's kit; bots that rearm at the
  locker when they run dry, in kits for their roles; and the kit in the agent observation's
  vector, `gdpyr-agent-obs-4`
- [`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) — LR0–LR10 built and measured: the rules, the receivers and parts as
  catalog resources, the player record v3 with the whole kit, demo format 8; hit regions,
  penetration, recoil, select fire and optics in play; the pump's pellets and HESH; the loadout
  screen — one screen from the main menu, the pause menu, `L`, the death screen and the locker,
  with the armour on a paper doll, a ten-slot chest rig filled by drag and drop, the rifle and pump
  benches, and presets kept in `user://loadouts.cfg`; and the HUD's armour doll, rig strip and
  ammunition corner; the rifle and the pump modelled as parts that every build is put together from,
  held by arms with their own clips, and every player's armour, rig and build drawn on their body;
  bots in their roles' builds who pull down against their own kick and fire bursts at range, and the
  agent observation `gdpyr-agent-obs-5`; and LR10's measurement of it all in bot-only rounds — rounds
  per life by build, time to kill per armour kit on the re-measured hit spread, the marksman build
  against the DMR and the .50's lethality. Mockups in `docs/loadout-v2/`. Its armour choice of
  helmet, vest and modules is replaced by ARMOUR_LAYERS below
- [`docs/ARMOUR_LAYERS.md`](docs/ARMOUR_LAYERS.md) — armour as three layers, light, medium and
  heavy, each a fixed set of the pieces; a stamina meter that a sprint drains at a rate graded by the
  layer and the rest of the kit's weight; the light layer's faster sprint, faster and longer slide
  and slower drain, and the heavy layer's slower sprint; the player record v4 with the meter, demo
  format 9, and the agent observation `gdpyr-agent-obs-6`
- [`docs/CONTROL_POINTS.md`](docs/CONTROL_POINTS.md) — what the resource nodes do besides pay:
  a node the strategist holds is a door for its barracks (forward deployment, which the computer
  strategist uses), and a node can carry a perk for the ground force — the FPV drone, flown by
  looking, which kills a tank on a direct hit; what bot-only rounds measured, and what is left for
  a person to playtest
- [`docs/EFFECTS.md`](docs/EFFECTS.md) — explosions: what is drawn when a grenade, a launcher round,
  a tank shell or a drone goes off and when a vehicle is destroyed, the placeholder that draws it,
  and where art goes to replace it
- [`docs/HURT_FEEDBACK.md`](docs/HURT_FEEDBACK.md) — what a ground-force player sees when hit: a
  small camera shake and a red tunnel vision that fades, both deeper the more grievous the hit;
  the look is scenes, curves, noise and a shader in `Effects/Hurt/`, edited in the Godot editor,
  and the console's `hurt` to see it
- [`docs/THIRD_PERSON.md`](docs/THIRD_PERSON.md) — the `third_person` branch's experiment: the
  ground force drawn over the shoulder, the look converged on what the reticle covers, telescopic
  optics cutting to the eye; and cover — slide to a wall and hold it, rise or lean out to aim, fire
  blind and throw from behind it — predicted like any other movement
- [`docs/LADDERS.md`](docs/LADDERS.md) — ladders: walk into one to take it, towards it to climb
  and away to come down, over the top onto its landing, a jump to push off; predicted like any
  other movement, and climbed by ground bots along navigation links units do not use; and the
  scaffold building on the greybox to try them on — two floors, a roof and a two-lift scaffold,
  joined by four ladders of four kinds
- [`docs/AUDIO.md`](docs/AUDIO.md) — weapon sounds: every weapon's shot, heard at the muzzle and
  at the ear of whoever fired it, and rounds heard going past the listener where they came closest;
  the placeholders synthesized for each until there are recordings, and where recordings go
- [`docs/MUZZLE_EFFECTS.md`](docs/MUZZLE_EFFECTS.md) — muzzle flashes, smoke and spent cases: drawn
  for your own shots from the viewmodel's barrel, and for anyone else's only within a few metres
  of the camera, each part to its own reach; the placeholders, what they cost, and the console's
  `muzzle`
- [`docs/VIEWMODELS.md`](docs/VIEWMODELS.md) — what the local player sees in their hands: the
  launcher modelled, rigged and animated by script (idle, fire, a break-open reload, sights) in
  the arms of `Models/Weapons/arms/`, drawn at its own field of view and driven from the
  simulation; first-person arms against the body's own, and the eye height found on the way
- [`docs/UNIT_MODELS.md`](docs/UNIT_MODELS.md) — the tank drawn from a low-poly model built by
  script in Blender instead of its capsule: its hull faces the way it goes and its turret what it
  shoots at, the turret's yaw one byte more in the unit record, and what still is the capsule; and
  the supply truck, a six-wheeled cargo truck built the same way, facing the way it goes
- [`docs/CHARACTER_MODELS.md`](docs/CHARACTER_MODELS.md) — the sniper drawn as the cyborg partisan
  and the heavy gunner as the cyborg assault in place of the mannequin: the mannequin still animated
  and hidden, its pose put on the character's skeleton every frame and the character on the ground
  as the mannequin is; each file's one clip, a run, made onto the mannequin and added to the legs'
  layer of the tree, and the stride speed it plays at; what was measured, and what is not done
- [`docs/OUTPOST.md`](docs/OUTPOST.md) — the outpost, a builder's fourth structure, and the two units
  it trains: the scout drone, which hovers 12 m up, reveals the ground force to the strategist, patrols,
  and goes off once on the strategist's explicit strike order; and the operative, fast and soft, who
  closes from cover to cover, smokes open ground, waits for its side's riflemen, tanks and heavy gunners
  to cover a bound — or calls for it — and kills with a suppressed pistol or a knife; the smoke that
  stops sight lines; what was checked headless, in scenarios and on screen, and what is left
- [`docs/LAN.md`](docs/LAN.md) — hosting a room of machines from a checkout, with a dev build
- [`docs/MAPS.md`](docs/MAPS.md) — making a map: the template scene new maps inherit from
  (`Scenes/Maps/MapBase.tscn`), what a map scene must hold, and the catalog entry that puts it in
  the host panel's map picker; and data maps, the `.map` files the map editor makes — what one must
  hold, where they live, how to check one and how to bundle one with the build
- [`docs/LARGE_MAPS.md`](docs/LARGE_MAPS.md) — whether a map can be 2 km a side (4 km²): every
  limit the 240 m field sets, with its file and line, what the engine was measured to cost at 640 m
  and 2 km, and what would have to change; the large map, 512 m between its walls and 500 m × 500 m
  to play in, which the build now takes; the canyon generator, which carves a map through the
  editor's own commands, and cover that keeps the ground about it (`K`)
- [`docs/LEVEL_EDITOR.md`](docs/LEVEL_EDITOR.md) — a level editor in the game, and maps as data;
  LE0–LE9, all built: terrain raised and lowered with brushes that set its grade and textured by
  height and slope, prefabs placed on ground levelled for them, roads and bridges (**Map editor** on
  the menu, `--edit`, `Scenes/MapEditor/`); maps as `.map` files, saved, cloned and exported,
  validated, played (`--map`, `Scenes/Maps/MapHost.tscn`, two bundled maps), fetched by a client from
  the server it joins (`user://maps/cache/`), and given to a dedicated server
  (`scripts/deploy-map.sh`, `maps/active`, `--map-upload-token` and the editor's **Publish**, the next
  map); the engine-free rules in `Scripts/Sim/Level/` with a script for each phase that breaks each
  rule to show a test fails, and the engine checks in `scripts/level-editor-checks.sh`; and what is
  left for a person — the box, two machines, and everything drawn looked at
- [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) — AWS EC2 dedicated-server runbook
- [`docs/UNIT_STRESS_TEST.md`](docs/UNIT_STRESS_TEST.md) — a development scene for finding how many
  strategist units can fight on screen before a frame gets too slow: an offline round, run on its own
  (`Scenes/Dev/UnitStressTest.tscn`), where the player is the ground force with the locker and the
  kiosk, and a panel on `F10` puts units round a barracks — waves, a count kept alive, or a ramp that
  stops under a frame-rate floor — and reads the frame, the unit pass and the physics tick; nothing in
  the game is changed for it

## Layout

```
Scripts/Core/   Bootstrap (CLI args, engine settings), LaunchOptions, weapon and unit catalogs
Scripts/Net/    TransportFactory, NetworkManager (transport + clocks), PlayerManager (tick loop, roster)
Scripts/Sim/    Engine-free simulation code; unit-tested without Godot
Scripts/Sim/Demo/ The demo container: header, records, writer, reader — a codec like the others
Scripts/Sim/Htn/ HTN planning: the pooled FluidHTN factory, the contact memories, squad and zone
                boards and force ratio, the ground bot's domain and its coordinator (H2),
                the unit domain and its squad census (H3), the strategist's commander (H4)
Scripts/Sim/AiDebug/ The AI debugger's engine-free half: domain maps, plan traces and history,
                the text and graph renderers, and the spectator's wire format
Scripts/Fps/    Character controller, movement FSM, input sampler, weapons, viewmodel (a mesh, or an
                animated scene: docs/VIEWMODELS.md; which clip is Scripts/Sim/ViewmodelAnimation.cs),
                ladders and the climbing state (docs/LADDERS.md; the rules are Scripts/Sim/Ladders.cs),
                the over-the-shoulder camera and the cover states (docs/THIRD_PERSON.md; the rules
                are Scripts/Sim/ThirdPerson.cs and Scripts/Sim/PlayerCover.cs)
Scripts/Characters/ The humanoid body players and units on foot are drawn as: the rig whose
                AnimationTree poses the Universal Animation Library's mannequin in layers —
                the legs' stride, the arms' aim, recoil and throw over it, a death over
                both; how it is posed is Scripts/Sim/BodyAnimation.cs, engine-free. A body
                drawn as a character in place of the mannequin, posed as the mannequin is,
                and characters' clips made onto the mannequin (docs/CHARACTER_MODELS.md; the
                retarget is Scripts/Sim/PoseRetarget.cs and Scripts/Sim/HumanoidBones.cs)
Scripts/Rts/    Units, barracks, orders, the strategist camera and selection
Scripts/Match/  CombatManager (the round), MatchState, TeamService
Scripts/Bots/   Computer players: the roster director, the ground pilot, the strategist, the sensor
Scripts/Agent/  The agent control channel: listener, sessions, seats, observations, feature planes
Scripts/Ui/     Main menu and server browser, role select, pause menu, reticle, combat HUD, RTS HUD,
                net debug HUD, the `~` console and the demo camera
Scripts/Ui/Spectator/ The spectator's camera, and the AI debugger's panel, graph and world overlay
Scripts/MapEditor/ The map editor (docs/LEVEL_EDITOR.md §8): its scene's root, panels and keys; what
                it does to a map is Scripts/Sim/Level/MapEditSession.cs and MapStore.cs
Scripts/Dev/    Development tools in scenes of their own: the unit stress test's node, panel and the
                rules they share (docs/UNIT_STRESS_TEST.md). Nothing in a round uses them
Scripts/Effects/ Explosions as drawn: the pooled manager, the placeholder, and the contract art
                replaces it under (docs/EFFECTS.md); what they decide is Scripts/Sim/Explosions.cs.
                Weapon sounds as played (docs/AUDIO.md); what they are made of and when a round
                has gone past is Scripts/Sim/WeaponSounds.cs and Scripts/Sim/Flyby.cs.
                Muzzle flashes, smoke and cases as drawn (docs/MUZZLE_EFFECTS.md); what each
                kind draws, how far off, and how a case falls is Scripts/Sim/Muzzles.cs.
                The camera shake and tunnel vision of a hit on the local player
                (docs/HURT_FEEDBACK.md); how grievous a hit was is Scripts/Sim/HurtFeedback.cs
Effects/        Art an artist edits in the Godot editor: Effects/Hurt/, the hurt feedback's scenes
                and shader (docs/HURT_FEEDBACK.md)
Scenes/         Main menu, greybox map, player, humanoid body, weapon, pause menu
Scenes/Maps/    The template new maps inherit from (docs/MAPS.md)
Scenes/MapEditor/ The map editor's scene (docs/LEVEL_EDITOR.md §8)
Scenes/Dev/     Development scenes, run on their own and in no catalog: the unit stress test
Scenes/Environment/ Map pieces: the barracks, the pillbox, the vehicle test strip, the scaffold
                building (docs/LADDERS.md §7)
Units/          UnitDefinition resources: three fighting tiers, the builder, the supply truck, the
                sniper and heavy gunner a sniper tower and a pillbox train, the dropship, and the
                scout drone and operative an outpost trains
Structures/     StructureDefinition resources: pillbox, sandbag wall, sniper tower, outpost
Models/Characters/ Rigged characters units on foot are drawn as: the cyborg partisan (the
                sniper) and the cyborg assault (the heavy gunner) (docs/CHARACTER_MODELS.md)
Models/Weapons/ Weapon art: the launcher's world model and viewmodel (built by
                tools/blender/launcher.py) and the first-person arms they are built from
Models/Vehicles/ Vehicle art: the tank, whose turret turns free of its hull, and the supply truck
                (built by tools/blender/tank.py and supply_truck.py; docs/UNIT_MODELS.md); the
                ground force's 4x4, its wheels, wishbones, coilovers and gun in pieces that move
                (tools/blender/four_by_four.py; docs/GROUND_VEHICLES.md §16); and its helicopter,
                an open space frame whose two rotors turn (tools/blender/helicopter.py; §17)
Tests/          xUnit over the engine-free sources — `dotnet test`, no Godot needed
Tests/Scenarios/ Playtest scenario files: data, and authoring one needs no Godot install
ThirdParty/     Vendored source: FluidHTN at a pinned commit (docs/HTN_BOTS.md §3.8); and assets: the
                Universal Animation Library's mannequin and clips (Quaternius, CC0), and the
                prototyping models and textures
tools/          External processes that talk to a server over a socket: the agent client (both
                seats' action spaces, rewards and environments), the RLMatrix trainer, the
                divergence probe, the playtest harness, a Python client, and the HTN planner
                probes and benchmark (docs/HTN_BOTS.md §3). Never part of the
                game assembly (docs/TRAINING.md). And tools/blender/: scripts that build models
                with Blender's `bpy` (the Gully's bridge, the launcher, the tank, the supply truck, the 4x4,
                the helicopter), and what they build
```

The simulation runs in `_PhysicsProcess` at a fixed 60 Hz and reads nothing but the recorded
`InputFrame` for the tick. `Scripts/Fps/LocalInputSampler.cs` is the only place the `Input`
singleton is read, and rendering-only work (viewmodel sway, the correction offset the camera is
drawn with) is the only thing left on the render frame.

That one property is what makes demos cheap: write the frames out where they are resolved and you
have written the round down ([`docs/DEMOS.md`](docs/DEMOS.md)).

## Running

Godot consumes its own arguments first, so the game's arguments go after a bare `--`.

| Command | Mode |
|---|---|
| `godot --path .` | the main menu (also what F5 in the editor does) |
| `godot --path . -- --listen [port]` | authority plus a local player, for solo testing |
| `godot --path . -- --client <host[:port]>` | connect to a server |
| `godot --path . --headless -- --server [port]` | headless authority, no local player |

Default port is 7777/UDP. A dedicated-server export with no mode flag defaults to
`--server` rather than to offline.

**The main menu** lists the servers on this network, takes an address for one anywhere else, and
hosts or runs a round on its own. **Host…** opens a panel for the round it hosts: the map, the
round's length, the ground force's starting tickets, and how many players each side is filled to —
bots take the seats nobody is in, and the strategist size is also the most strategists at once
([`docs/LAN.md`](docs/LAN.md) §3.4). A client loads whichever map its host picked. Adding a map
to the picker is [`docs/MAPS.md`](docs/MAPS.md); one's own maps from the editor that pass the
validator are listed after the catalog's. A client without the host's map fetches it from the host
as it joins — `fetching 'ridge' 47 / 114` — hashes, reads and validates it, and keeps it in
`user://maps/cache/<sha-256>.map` for next time; a map it cannot play, or a fetch that stalls or
does not hash to what the host named, is refused and the link dropped, saying why
([`docs/LEVEL_EDITOR.md`](docs/LEVEL_EDITOR.md) §9.3). A launch that
named a mode on the command line goes straight past it into the map, before a widget is built — so
the headless server, the playtest harness and the training runs are on the path they always were.

The list is LAN discovery and nothing else: each server answers a broadcast query on UDP 7780–7783
with its name, its game port and its roster, and a row that stops answering ages out
([`docs/LAN.md`](docs/LAN.md) §4). It reaches the room, not the internet — there is still no
matchmaking and none is planned. Two flags change what a host looks like in it:

| Flag | Effect |
|---|---|
| `--name <text>` | what this server calls itself in the list (default: the machine's hostname) |
| `--no-advertise` | answer no discovery queries; the address still works |

Hosting for other people on the same network — addresses, the one firewall rule, seats and bots,
and what a LAN hides — is [`docs/LAN.md`](docs/LAN.md); no export needed.

Four more flags change the computer players the authority keeps around, and how the units fight:

| Flag | Effect |
|---|---|
| `--bots <n>` | fill the ground force to `n` players, humans included |
| `--bots <n>:<m>` | ...and the strategists to `m` |
| `--no-bots` | no computer players at all |
| `--bot-ai legacy\|htn` | what they decide with: the HTN planners of [`docs/HTN_BOTS.md`](docs/HTN_BOTS.md), the default, or the code from before them |
| `--bot-kits default\|role` | what HTN ground bots carry besides their roster slot's build ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §8): a kit for the role, the default since LOADOUT L7 — a rifleman the default build, 4 magazines, 2 grenades, 2 pistol magazines, a standard helmet and a light vest; a marksman the marksman build, 5, 1, 2, a standard helmet and a neck collar; anti-armour the HESH pump, 3 shell carriers, 2 grenades, 2 pistol magazines, a standard helmet and a medium vest — or the default kit with the role's build. Legacy bots carry the default kit either way, and so does a policy's seat |
| `--unit-autonomy on\|off` | whether the strategist side's new units use tactics on their own ([`docs/TACTICS.md`](docs/TACTICS.md) §5.9); on by default since T8, and a strategist changes it in game; `off` is how units fought before the tactics |
| `--unit-pacing on\|off` | whether the strategist side's units under `--bot-ai htn` pace their fire, spread out and ration grenades and rounds ([`docs/ENGAGEMENT.md`](docs/ENGAGEMENT.md)); off by default, which E8 kept after measuring on against it. Since E1, on: riflemen and heavy gunners fire in seeded bursts with pauses between, take 0.3–1.0 s to open fire on a player they have newly seen, and 0.15–0.6 s to react to rounds near them; since E2, at most two of them at a time hold a hit token on one player and may hit them, their first round at a player newly seen and any on the walk at twice their cone, while the rest aim on a ring 0.7–1.6 m beside the player that never crosses them, and a unit's fire at a place is turned off every player it would hit whose token it does not hold; since E3, a unit waits 4–8 s after its own grenade, a board squad throws one grenade in 8 s, and no two units of a side throw at one player, or one place fired from, within 4 s; since E4, a board squad with its micro-autonomy on walks on lanes 5 m apart across its way, takes cover 4 m from its squad-mates and at most two to a box, bounds to open points 5 m apart, and half its holders cover each bound while the other half stay down; since E5, the commander sends an assault of more than four on foot as teams on separate axes that strike together; since E6, a unit fighting from a spot behind a low wall crouches between its bursts and rises 0.3 s before the next; since E7, a rifleman carries 90 rounds and a heavy gunner 300, rounds alone send no unit for resupply, and a unit that has run dry takes cover and stays down while its squad is brought back for rounds. The server reports it and counts how units fire either way |

None is needed to get bots: the numbers default to `BotGroundForce` and `BotStrategists` in
`Match/default_gamemode.tres` (6 and 1), the AI to its `BotAi` (htn since H6), the bots' kits to
its `BotKits` (role since LOADOUT L7), the units' micro-autonomy to its `UnitAutonomy` (on
since TACTICS T8), and their engagement pacing to its `UnitPacing` (off, kept by ENGAGEMENT
E8). `--bots 4` overrides only the ground force and leaves the strategists to the game mode. The training and
evaluation scripts start their servers with `--bot-ai legacy` whatever the default is: the legacy
bots are the baseline a policy is measured against ([`docs/TRAINING.md`](docs/TRAINING.md) §3,
§9). Under `htn` the ground bots plan
with the HTN of [`docs/HTN_BOTS.md`](docs/HTN_BOTS.md) §5.1 (H2), the units with §5.2's (H3),
whoever ordered them, and the computer strategist with §5.3's commander (H4) — which, from H5,
buys a supply truck once it has eight fighting units, stations it behind its squads, and sends a
wounded squad, or a bot's wounded unit, to the nearest supply to heal; and, from T7
([`docs/TACTICS.md`](docs/TACTICS.md) §6), trains a heavy gunner at its pillboxes for every three
riflemen past its garrison, one to each assault squad, and two snipers at its towers, which join
the garrison or a squad holding a zone. Every unit on foot with a doctrine — a rifleman, a heavy
gunner, a sniper — uses the tactics of [`docs/TACTICS.md`](docs/TACTICS.md) §5 while its
micro-autonomy is on, the default since T8, whoever ordered it; from T9 that includes a rifleman or
heavy gunner holding ground going to cover a builder fired upon at its site nearby (§5.10). The debug HUD's
`ground plan` row counts the ground bots on each task and the roles their coordinator handed out,
`unit plan` the units on each task, `unit ms` what the unit pass costs a tick, `resupply` the units
healing and the health given back this round (under either AI), and `commander` each computer
strategist's squads and what each is doing.

Two more watch rather than play ([`docs/AI_DEBUG.md`](docs/AI_DEBUG.md)):

| Flag | Effect |
|---|---|
| `--spectate` | join as a spectator: no character, a free camera, and the AI debugger. Alone, an offline round of bots to watch |
| `--ai-debug`, `--no-ai-debug` | whether this authority sends its bots' plans to spectators; on except in a dedicated-server export |

Four more choose the map and play it on your own, make one, or let a server be sent one ([`docs/LEVEL_EDITOR.md`](docs/LEVEL_EDITOR.md) §8, §9.5):

| Flag | Effect |
|---|---|
| `--map <map>` | with `--server`, `--listen` or `--practice`: a catalog id (`greybox`, `gully`, `hills`, `canyon`), a map's name in `user://maps`, 8 or more hex digits of a map file's SHA-256 (one's own, bundled or received), or a path ending `.map`. A map file that does not read or does not pass the validator is a launch error. A client that has not got the map fetches it from the server |
| `--map-upload-token <token>` | with `--server`: take maps from clients that prove they hold this token — the editor's **Publish…** — to `user://maps/cache/`, and let them name the map it plays next. 16 characters or more; off unless given, and `deploy/gdpyr-server.service` does not give it |
| `--practice` | the main menu's "Practice offline", with no menu |
| `--edit [name]` | the main menu's **Map editor**, with no menu: one's own map `user://maps/<name>.map`, or a new one by that name; with no name, the editor's list of maps to open and to clone. Leaving it comes back to the menu |

**The map editor** (LE4) raises and lowers the ground with the brushes of LEVEL_EDITOR.md §6.2 — eleven presets, raise on
the left button and lower on the right, `[` `]` the radius, `-` `=` the rate or strength, `,` `.`
the core or grade — and draws its bands, slope or contours (`O`). `Ctrl+Z` and `Ctrl+Y` undo and
redo, `Ctrl+S` saves, and an unsaved map is autosaved every minute and offered back. **Validate**
lists what stops a map being hosted; **Test** (`F5`) plays the saved map in a second process. The
camera flies on `WASD`, `Space`/`E` and `Q`, and looks on the middle button; `T` looks straight
down. The prefab tool (`2`, LE5) places a round's pieces, cover, scenery and structures from a
palette that counts each against its limit: a ghost of the prefab's boxes stands on its pad under the
cursor, green or red with why; a click places it and levels its pad, a click on a placed one selects
it, `R` and `Shift+R` turn it 15°, `G` snaps to the metre grid, `Del` takes it up; with `K` on, cover
is placed keeping the ground about it, so a wall at a cliff's foot leaves the cliff standing. A structure stands
when each round starts, the strategist's and as destructible as one a builder made. **Deep**, on the
validator's list, bakes the navigation mesh and asks for a path from every barracks door and the
spawn line to every node. The road tool (`3`, LE6) draws a road a click a point, its ribbon and
profile previewed with its deepest cut and fill; `Enter` grades the ground to it, no steeper than its
limit (6–15 %, `-` `=`) and 4, 6 or 8 m wide (`[` `]`), and an end clicked near a bridge's end or
another road's joins it. A click on a road takes its points up to move. The bridge tool (`4`, LE6)
places spans and ramps: near a free end, drawn as a ring, a section joins it (`Tab` by its other end);
elsewhere it floats at the last section's height (`PgUp` `PgDn`), the first with its −Z end on the
ground. With supports on (`U`) each end stands on a pier to the ground, and an end within 0.5 m of the
ground is landed: the ground along its line is put at the deck's top by the least change, and none is
moved where it is flush already. A click on a placed section selects it, at whatever height it stands;
a drag, a second click or `M` moves it, a click puts it down and `Esc` puts it back; `R`, `PgUp` and
`PgDn` turn and raise the selected section where it is, and `Del` takes it up.

| Key | In the map editor |
|---|---|
| `1` `2` `3` `4` | terrain, prefabs, roads, bridges |
| left / right button | terrain: raise / lower the ground; prefabs and bridges: place or select / drop the selection; roads: the next point / drop what is drawn |
| `[` `]` · `-` `=` · `,` `.` | brush radius or road width · rate, strength or grade limit · core or grade |
| `R`, `Shift+R` · `G` | turn a prefab or a bridge section 15° · snap to the metre grid |
| `K` | cover placed from now on keeps the ground about it rather than laying it back to 30° |
| `Tab` · `PgUp` `PgDn` · `U` | turn a bridge section end for end · raise or lower it · its supports on or off |
| `M` | pick up the selected bridge section to move it; a click puts it down |
| `Enter` · `Del` · `Esc` | grade the road drawn · take up what is selected · drop it, or put a section being moved back |
| `O` · `T` | next overlay — none, bands, slope, buildable, contours · look straight down |
| `Ctrl+Z` `Ctrl+Y` · `Ctrl+S` · `F5` | undo, redo · save · test |
| `WASD`, `Space`/`E`, `Q`, `Shift`, middle button | fly, up, down, faster, look |

The bar across the top: the map's name (its name, author and description), **Maps**, **Validate**,
**Test**, **Save**, **Save as…** — a fork with a new identity — **Export…**, **Publish…** and
**Exit**. A map saves with errors in it, and is listed in the host panel, hosted and sent only
without them.

**A map on a dedicated server** (LE8, LEVEL_EDITOR.md §9.5). `./scripts/deploy-map.sh <file> [--activate]`
validates a map, copies it to the box's `user://maps` over ssh, and with `--activate` writes its
SHA-256 to `maps/active` and restarts the unit: a server started with no `--map` plays the map
`maps/active` names, and one that names a map it cannot play does not start. A server started with
`--map-upload-token` also takes a map from the editor's **Publish…** — an address, the token, and
whether to make it the next map — hashed, read and validated before it is kept. Told its next map,
the server plays its round out and exits 0 for its supervisor to start it on that map; everybody is
dropped, and joins again. A server run by hand stays down, and says so.

Two more record a round or watch one back ([`docs/DEMOS.md`](docs/DEMOS.md)):

| Flag | Effect |
|---|---|
| `--record <name>` | write a demo from the round's first tick; how a headless server records |
| `--playdemo <name>` | watch a demo instead of playing, on the map it was recorded on (a data map is found by its hash in the build, one's own maps or the cache); no mode flag may go beside it |

Four more open the agent control channel, which lets a process that is not a Godot client take a
bot's seat ([`docs/AGENT_API.md`](docs/AGENT_API.md)):

| Flag | Effect |
|---|---|
| `--agent-api [host:]port` | listen for external policies; a bare port binds loopback |
| `--agent-token <token>` | required for a non-loopback bind, which is otherwise a fatal start-up error |
| `--agent-unbounded` | lift the turn-rate and APM ceilings; research runs only |
| `--agent-omniscient` | drop the fog for attached seats, and label every observation as cheating |

The deploy unit never passes any of them: the socket can spawn players, issue orders and reset
rounds, and the box in [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) has a public address.

The server spawns a character per connected peer at the map's `player_spawn` markers; each client
predicts its own and interpolates everyone else.

## Playing either side

Every round opens on the same question: ground force, or strategist. The panel is up when you join
and again when a round starts, and the server holds you off the field until you answer — nobody is
spawned into a side they did not pick. Answering with `F1` / `F2` is the same answer as clicking;
the two keys keep working mid-round for changing your mind.

`Esc` opens the pause menu: **Resume**, **Loadout**, **Quit to main menu** and **Quit to desktop**.
Quit to main menu leaves the round for the main menu without restarting the game; a host's round
ends with it, for everybody connected ([`docs/LAN.md`](docs/LAN.md) §4.3).

Two strategists at a time — or one, if the host's panel said so; a request for a full chair lands
on the ground, and you find that out from the HUD rather than from a second menu. A strategist's body
leaves the field and the camera moves above the map.

The HUD keeps text to a minimum: three short lines top left (points, units and clock; what the
barracks is building; the nodes), a **map** in the bottom-right corner, and beside it a **command
card** for whatever is selected, each button with its key printed on it:

| selected | the card |
|---|---|
| the barracks | a button per unit it trains, the queue, **Cancel last**; right-click the ground sets its rally point |
| a finished sniper tower or pillbox | its one unit, its queue, **Cancel last** |
| a finished outpost | its two units — **Scout Drone (-)**, **Operative (=)** — its queue, **Cancel last** |
| nothing but builders | a button per structure — **Pillbox (5)**, **Sandbag wall (6)**, **Sniper tower (7)**, **Outpost (O)** — with its price; the armed one stays lit until it is placed, or pressed again; and the orders |
| a technical or a dropship, among anything | who is aboard of how many seats, the orders, **Unload (U)**, and **Tactics (H)** if units on foot are selected too |
| any other units | the orders — **Attack-move (X)**, **Patrol (C)**, **Defend (B)**, **Stop (Z)**, the armed one lit — **Strike (J)** while scout drones are selected, and **Tactics (H)** for units that have tactics |

Every card up for units ends its status line with their ammunition: `ammo 24/30` for one, the share
left (and how many are out) for several.

The **map** is the field from straight above, north (−Z) up, shaded from the world's own heights
(one ray straight down per 1.5 m cell against the world layer, taken over the first second, so
nothing that moves is in the picture). On it, every frame: the side's units on foot as dots,
vehicles as squares, aircraft as diamonds, the selection in white, barracks, finished structures by
their footprints, sites as amber outlines, and the outline of the ground the camera sees.

| on the map | |
|---|---|
| left-click | the camera goes straight over that point, looking straight down, at the height it was |
| left-drag | the camera follows the pointer across the map |
| middle button (`rts_map_zoom`) | zoom the map in about the pointer — ×2, ×4 — and from ×4 back out to the whole field |
| mouse wheel | zoom the map in and out about the pointer; the camera is not zoomed |

Zoomed in, the map follows the camera when it is flown off the square shown. A right-click on the map
does nothing: the map stops it reaching the world behind. `./scripts/minimap-checks.sh` (a Godot 4.6
.NET binary on `PATH` or in `$GODOT`) checks all of it in the game; `SHOTS=dir` saves screenshots.

Every key below works whether or not the card is up. `K`, or the **Keys** button bottom left, opens
and folds away the full key list:

| | |
|---|---|
| WASD, or the screen edge | pan |
| Q / E, mouse wheel | rotate, zoom (over the map: zoom the map) |
| left-drag, left-click, `F` | box select, single select, select all |
| right-click | order the selection (or, with nothing selected, move the barracks rally point — onto a node you hold, and the barracks' units come out there) |
| `X` `C` `B` `Z` | attack-move · patrol · defend · stop, applied by the next right-click |
| `1` `2` `3` `4` `8`, Backspace | queue an infantryman, a technical, a tank, a builder or a supply truck; cancel the last one |
| `5` `6` `7` `O` | with builders selected: put a pillbox, a sandbag wall, a sniper tower or an outpost where the next right-click lands |
| `9` `0` | queue a sniper at a sniper tower, a heavy gunner at a pillbox (the selected one, else the one with the shortest queue) |
| `-` `=` | queue a scout drone, an operative, at an outpost (the selected one, else the one with the shortest queue) |
| `J` | with scout drones selected: the next right-click sends them to dive on that point — or on the enemy player clicked — and go off there. Pressed again, it puts the strike away; nothing else ever sets a drone off |
| `T` | queue a dropship at the barracks |
| right-click a technical or a dropship, with units selected | they walk to it and get in, nearest first, up to its seats (four, or eight); the vehicle becomes the selection and waits for them — a dropship in the air comes down to be boarded |
| `U` | every selected vehicle with anybody aboard lets them out round it, where it is; a dropship lands first |
| `H`, or the card's **Tactics** button | the selection's tactics ([`docs/TACTICS.md`](docs/TACTICS.md) §5.9). **Auto**, the default: units take cover from where they are fired on and fire back, throw grenades at enemies the side knows are behind cover, heavy gunners suppress where enemies are or were, snipers fire from concealment, pop out and move on, and a move onto a resource node is taken as a squad — to ground, a base of fire, bounds from cover, grenades, the rush — rather than walked into fire. **Direct**: they do what they are told, as before the tactics. The **new units** button beside the points sets what the side's next units start with |
| `Ctrl`+`1`…`8` · `Ctrl`+`Shift`+`1`…`8` · `Shift`+`1`…`8` | set squad n to the selection · add the selection to it · select it, and pressed again within 0.4 s, centre the camera on it ([`docs/SQUADS.md`](docs/SQUADS.md) §7). The squad bar above the card does the same with clicks |
| `Y` `N` | arm **Take** for the next right-click, on a node, or **Assault**, on a point or an enemy; pressed again, put it away. With one armed, Shift+right-click places the staging point the squads gather at. A selection that is not whole squads goes into the lowest free squad first |
| `K`, or the **Keys** button | show or hide the full key list |

Right-clicking an enemy player orders an attack on that player rather than on the ground under
them. Units are server-simulated and never predicted; the order marker appears immediately and the
units move a round trip later, which is what an RTS feels like anyway.

**Standing production and squads** ([`docs/SQUADS.md`](docs/SQUADS.md)). Under each unit's button on
a barracks' or a training structure's card is a rule row — **auto**, an interval (−/+ in 5 s steps,
1 s with Shift) and a squad — and with it on, the site queues that unit every so many seconds while
the points last, and the unit joins the squad. The production line has the side's rule count, a
pause toggle and a reserve the rules leave alone. Squads 1–8 outlive their orders: an order to a
selection of whole squads is their standing command, which the units a rule sends them carry out
too, and an order to any other selection detaches the squad members in it. **Take** and **Assault**
gather first, 60 m short of the target on the side the squad comes from (or where it stands, if it
is within 72 m), and go in once 80 % of it is within 12 m of that point, or after 30 s. Both
strategists share the eight squads, and the computer strategist leaves a person's squads alone.

**Control points** ([`docs/CONTROL_POINTS.md`](docs/CONTROL_POINTS.md)) are doors as well as
income. Put the barracks' rally point on the pad of a node you hold and what it trains comes out at
the node instead of at the barracks — every unit but the dropship — while nobody from the ground
force is standing on that pad; the production line says `· out at the held node` while it does. The
computer strategist does the same with a quiet node towards the ground force once its home garrison
is full, and keeps the squads it is forming there.

**Builders** put up four structures ([`docs/NETCODE.md`](docs/NETCODE.md) §10.5) — the fourth, the
outpost, is below. A **pillbox**
(150 points) is a concrete box with a gun in it that bullets do nothing to; a **sandbag wall** (25) is
waist-high cover and nothing else; a **sniper tower** (125) puts a marksman eight metres up who sees
and shoots to 90 m, and is as bullet-proof as the pillbox. A structure faces the way the camera
does, so a wall lies across the screen and `Q`/`E` turn it. It is paid for when it is placed, goes up
while builders stand beside it — two build twice as fast — and cannot finish while somebody from the
ground force is standing where it goes. Right-clicking builders onto one of your own sites or damaged
structures finishes or mends it. Finished, it is solid for everybody: it stops bullets, bodies and
sight lines, and a crouched player behind a sandbag wall is hidden from a rifleman in front of it.

**Towers and pillboxes train units** ([`docs/NETCODE.md`](docs/NETCODE.md) §10.8). Click a finished
one and the card is its queue, as a barracks' is; a right-click on the ground with no units selected
moves its rally point. A **sniper tower** trains **snipers** (60 points, `9`): the tower's marksman on
foot, shooting as far as it sees, 70 m, two hits to a kill, on a body softer than a rifleman's. A
**pillbox** trains **heavy gunners** (90 points, `0`): slow, tougher, with a 150-round belt, and they
fire suppressively — a gunner that loses sight of a target keeps firing for four seconds at the
place it last saw it, so a player who ducks behind a wall finds the wall still being shot at when they
look up. Neither comes out of a barracks. A knocked-down structure refunds what was still on its queue.

**Outposts train scout drones and operatives** ([`docs/OUTPOST.md`](docs/OUTPOST.md)). An
**outpost** (125 points, `O`) is a squat hut with a drone pad and a mast: no gun, eyes to 35 m, and
rifles chip at it as at sandbags. Click it for its card. A **scout drone** (75, `-`) takes off from its
door and hovers 12 m up — over wherever it was last sent, never landing — and sees 60 m from there over
every low wall: every ground-force player it sees, the strategist sees, and the side's units hunt by
what it saw. Patrol it with `C`. It is unarmed and soft (60 health), and it carries one charge that goes
off **only** on the strategist's strike: select it, press `J` (or the card's **Strike**) and right-click
a point or an enemy — it dives at 18 m/s, follows a named player while it can see them, and goes off on
arrival, on an enemy coming within 2 m, or on flying into something, killing within about 2.5 m. An
**operative** (80, `=`) is fast (7 m/s) and soft (60 health), with a suppressed pistol and a knife and
three smoke grenades, and with tactics on it goes after the ground-force player its order names, the one
it sees, or the nearest the side remembers: from cover to cover nearer them, crouched between bounds,
waiting for the side's riflemen, tanks or heavy gunners to fire on them — it calls for that fire, and
those with nothing of their own to shoot answer, firing on where it is after — and over open ground
they watch it throws smoke first and runs through the screen. It holds its fire until it is close, and
while it is unseen — behind its smoke or at their back — it goes for the knife, which kills outright.
Smoke stops sight for everybody for eighteen seconds: units, gun posts, bots and the strategist's fog.

**Cover** ([`docs/COVER.md`](docs/COVER.md)): the map has 18 low walls, 1.2 m high, that a
standing body fires over and a crouched one hides behind, and 8 blocks nothing sees through. A
finished sandbag wall is cover in the same way. A map marks its cover by putting `CSGBox3D` nodes
in the `cover` group.

**The technical carries four** ([`docs/VEHICLES.md`](docs/VEHICLES.md)). Select units on foot and
right-click a technical: the nearest four walk to it and get in, the rest stop where they are, and the
truck holds until they are aboard — a right-click on the ground in the meantime is where it drives
once they are. Pips over the truck show who is aboard. Passengers do not shoot, see, hold a node or
heal, and nothing can hit them; select the truck and press `U` (or the card's **Unload**) and they
get out round it. A truck destroyed with them aboard throws them out, each losing half its health.

**The dropship carries eight** (250 points, `T`). It takes off when it has somewhere to go, flies a
straight line at 14 m over everything, and lands whenever it has nowhere to go — on arriving, on
`Z`, and to be boarded or unloaded; a ring on the ground shows where it is over, red when it has found
no room to land. It is unarmed, so attack-move and defend are only somewhere to fly, sees 40 m from
up there over every wall, and bullets do half to it. Destroyed within 4 m of the ground it throws its
riders out as the truck does; higher than that, nobody aboard lives.

**Units heal** ([`docs/HTN_BOTS.md`](docs/HTN_BOTS.md) §8, D2) inside a barracks' red ring and inside
the green ring round a **supply truck** (120 points, `8`), once nothing has hit them for three
seconds — a rifleman at half health is whole again ten seconds later. The truck is soft, carries a
pistol and does not heal itself; move it up behind a fight and send the wounded back to it.

**Ammunition runs out** ([`docs/NETCODE.md`](docs/NETCODE.md) §10.7) outside those same rings. Each
unit carries `MaxRounds` for its weapon (`Units/*.tres`): the tank thirty main-gun rounds, a
rifleman 210, the technical 300, a heavy gunner 600, a sniper 40, the builder and the supply truck 48.
Every round fired spends one; a unit with none left still sees and aims but does not fire. Inside a
barracks' ring or a supply truck's it is filled back up at once, under fire or not. The card's status
line reads the selection's ammunition — `ammo 24/30` for one unit, the share left and how many are
out for several — and every unit on the field has a small health bar over it that runs green,
yellow, orange, red as it is hurt. A unit a computer strategist ordered with under a quarter of its
rounds left and nothing in sight walks back to the nearest source within 60 m, as a wounded one does.

**Hand grenades** ([`docs/NETCODE.md`](docs/NETCODE.md) §10.9): as many as your rig carries —
three in the default kit, four at most — thrown with `G`
whatever is in your hands, 10° above where you are looking — 17 m looking level, 33 m looking 35° up.
They go off three seconds after the throw, lying where they landed; anything that would stop a
bullet stops one, and one that hits somebody drops at their feet. They are anti-personnel: a blast
that kills within 2 m and reaches 7 m, and a quarter of that to a vehicle or a structure. The blast
hurts you and your teammates too. Strategist units on foot carry three as well and throw them at a
player who is behind a wall or standing still 6–28 m away; the technical, the tank, the supply
truck and the dropship carry none.

**Over the shoulder, and cover** (the `third_person` branch, [`docs/THIRD_PERSON.md`](docs/THIRD_PERSON.md)):
the ground force is drawn in third person, the camera behind the right shoulder and the body whole
with its kit; rounds still leave from the eye, and the look each frame carries goes from there
through whatever the reticle covers. Reflex and iron sights zoom the view a little and keep it over
the shoulder; the medium sight and the sniper scope fly the camera to the eye and cut to the scope's
view. The reticle turns red when the round would not reach what it covers. The console's
`thirdperson off` goes back to the eye's view.

| On the ground | |
|---|---|
| `C` | take cover against the wall in reach (`[C] take cover`): the body slides to it and holds it, crouched behind a low wall, standing at a high one; the walk moves along it; `C` again, or a walk away, leaves it |
| right mouse, in cover | rise over a low wall, or lean out of the end of a high one, and aim |
| left mouse · `G`, in cover | not aiming: fire blind over the wall or round its end where the reticle points, in a wider cone · throw over it or round it. Away from a high wall's ends there is no shot and no throw |
| `X` | the camera over the other shoulder |

On the ground, right mouse raises the sights. What that gets you is the optic on the build
([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §6.3), or the weapon's:

| Optic or weapon | Aiming |
|---|---|
| sniper scope | four-power — the eyepiece takes the screen, the gun leaves it, and the view goes with it |
| medium sight | two and a half — a reticle ring over a view that is not blacked out |
| reflex sight, iron sights, the pump's full stock, the pistol | the sights come to the middle of the screen, with a fraction of the zoom (1.25× reflex, 1.1× iron) |
| the pump's pistol grip alone | nothing to raise and nothing magnified: aiming braces it, which narrows its pattern over the aim time |
| hammer, a mounted heavy gun or mortar launcher | nothing to raise; a mounted gun is aimed over its own sights |

Turn rate is divided by whatever magnification is in force, so a pixel of mouse travel is worth the
same distance on screen at every power — a four-power scope at the hip's sensitivity sweeps four
times as much of what you can see. The sights are a client's own: they are raised from the same
recorded input frame the rest of the simulation runs on, and nothing about them goes on the wire
([`docs/NETCODE.md`](docs/NETCODE.md) §4.7).

**The primary is built from parts** ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §4.1). The rifle
takes a receiver — 5.56 mm (600 rpm, 20 damage), .300 (514 rpm, 26), .308 (120 rpm, 60) or .50
(60 rpm, 110) — a barrel (compact, standard or marksman: the round leaves at 0.88, 1 or 1.1 times
the receiver's speed, and the aimed cone is 0.25°, 0.10° or 0.03°), a stock (none, telescoping or
standard: the kick ×1.6, ×1 or ×0.85), an optic (iron, reflex, medium or sniper) and a magazine
(standard, extended or drum: 30, 60 or 200 rounds of 5.56 or .300, 10, 20 or 50 of .308, 5, 10 or
20 of .50). The default build is the rifle every player had before builds: 5.56 · standard barrel ·
telescoping stock · reflex · 30. A larger round goes through more armour (below). Every rifle fires
semi or auto; `B` switches it in play, and the bench sets the mode a life starts in. Each round
kicks the view up — 0.30° for the default build, 1.25° for the marksman's .308, 3.5° for the .50 —
and a little sideways, and the kick comes back once you have not fired for eight ticks, so in a long
burst you pull the mouse down against it. From the hip a round leaves inside a 1.5° cone, times the
stock's factor; with the sights up, inside the barrel's.

**The pump** takes the launcher's place ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §4.7). Its 12 ga
receiver fires nine pellets of 12 damage in a fixed pattern — with the standard barrel all nine land
on a standing body to 18 m, five to 26 m — and its 2-bore HESH receiver one explosive round, 150 on
a hit and 80 over 3 m, the only thing a player carries that hurts a tank, a pillbox or a tower. The
tube holds 5 or 8 shells, or 1 or 2 HESH rounds, and a compact barrel takes only the short tube.
Shells go in one at a time, and a pull of the trigger during a reload stops it after the shell going
in, so the next pull fires.

**The chest rig** has ten slots: four on the chest between the shoulder straps (C1–C4) and six round
the cummerbund (W1–W6). Any slot takes one item — a primary magazine or shell carrier, a pistol
magazine or a grenade — a drum takes a pair of chest slots side by side, and four grenades are the
most. The pistol's rounds are finite: twelve loaded and twelve more for each pistol magazine on the
rig. Where an item sits decides nothing but which slot the HUD shows spent.

**Armour, and the weapon locker.** The tank, the pillbox and the sniper tower are armour: every
rifle round, the pump's buckshot, the pistol's and the heavy guns' stop against them and do nothing,
and only the HESH pump's round — by its impact or its blast — hurts them properly; a hand grenade
does a quarter of its blast. The dropship
is not armour, but its airframe takes half of what a bullet does. The answer when one turns up is the **weapon locker** at the spawn:
stand within a metre of the cabinet and press `E` (the prompt reads `[E] weapon locker`), and the
**loadout screen** opens in take-now mode ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §7). The same
screen opens from the main menu's **Loadout** (the kit kept between games, in `user://loadouts.cfg`),
from the pause menu's Loadout row or `L` in play, and from the death screen's `E` (the next spawn's
kit); any of them within a locker's reach is take-now. It has three tabs: **Kit** — the armour on a
paper doll (helmet, vest, and neck, arm, groin and thigh pieces, each drawn in its protection class's
colour), the chest rig's ten slots with a tray to drag magazines, pistol magazines and grenades onto,
and the weapons with the kit's expected hits to kill; **Primary** — the bench, where the rifle or the
pump is built from its parts with each figure against the kit as opened, the drop curve and, for the
pump, its pellet pattern at 10, 20 and 30 m; and **Presets** — four named kits. The footer says what
the kit weighs, how fast it moves, what it carries, and the mode's action. You stand still and the
mouse is free while it is up; the game does not pause. Walking out of the locker's reach turns
take-now into next-spawn and keeps what you changed; walking back in turns it back. A different
build comes with full magazines; what you already carried keeps what is left in it, and a slot added
is filled by standing there. A kit taken is also the next spawn's and the one kept for the next game,
and joining a side sends the kept kit, so the first spawn is the one built in the main menu
(`loadout` on the `~` console sets the next spawn's kit too). A hit on armour that did nothing shows
no hit marker ([`docs/NETCODE.md`](docs/NETCODE.md) §10.6).

| In the loadout screen | |
|---|---|
| Enter | the mode's action: Save, Save for next spawn, or Take kit |
| Backspace · `D` | back to the kit as it opened · the default kit |
| Tab | the next tab: Kit, Primary, Presets |
| Escape, `L` | close, taking nothing; Escape does not open the pause menu while the screen is up |
| *Kit:* arrows · `1` `2` `3` · Del | move between rig slots, C1–C4 then W1–W6 · put a magazine, a pistol magazine or a grenade in the slot · empty it |
| *Kit:* `F` · `R` · `X` | fill the chest with magazines · the default rig · an empty rig |
| *Kit:* `H` · `V` · `N` `A` `G` `T` | step the helmet · step the vest · neck, arm, groin and thigh pieces on or off |
| *Primary:* `Q` `E` · arrows | the previous or next part · its previous or next option |
| *Presets:* arrows · Space · `S` · `F2` · Del | move between presets · load one · keep the kit as it · rename it · delete it |

The mouse does the same: click a chip or a segment, drag an item onto a slot (a full slot swaps,
and what was there goes back to the tray; right-click empties one), click a part of the drawn gun
and then an option's card (hovering a card previews it in the stats and the footer). A kit the
server refuses says why in the footer (`refused (too_soon): one kit a quarter-second; take it
again`) and leaves the screen open; a kit taken closes it, and so do dying in take-now mode,
changing side, the role menu and the end of the round. A preset file that does not read is the
defaults, with a line in the log; a kit in it that no longer fits the rules is trimmed, and the
Presets tab says what changed.

A kit's last word is **body armour**, piece by piece over the hit's region
([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §4.2): a helmet (standard or heavy) over the head, a
vest (light, medium or heavy) over the torso, and a neck collar, arm guards, a groin plate and thigh
guards, each on or off. A hit lands on one region — a head hit does 2.15 times the round's damage, a
neck hit 1.5 times, anywhere else the damage — and the piece over it takes its share up to its
points: less of a round that penetrates more than the piece's class stops, so a .308 goes most of
the way through a light vest and a .50 through everything but a heavy plate. The HUD's bottom-left corner draws it on a small
figure, each region in its piece's class colour while it has two thirds of its points, amber under
that, red under a third, outlined when spent and dark where nothing is worn, with health and each
piece's points beside it. The bottom-right corner is the ammunition: the magazine and the spare
rounds, the fire mode (`B` switches it) and the optic; the rig strip, the ten slots as they sit on
the carrier, with the spent ones hollow in the order reloads and throws take them; the pistol's
rounds and the grenades. A reload says which slot its magazine comes from (`reloading · from the
chest, C2`). Every other player wears what they carry: each armour piece on the part of the body it
covers, in its class's colour; the rig's pouches with what is in them; and their build in the right
hand while it is up, slung across the back while it is not. Asking a locker for a piece you already
wear does not refill it — standing at it does.

**FPV drones** ([`docs/CONTROL_POINTS.md`](docs/CONTROL_POINTS.md) §4). The middle node and the far
one are drone nodes — a post with a ring on it at the middle of the pad, lit while your side holds
it. Each one your side holds builds a drone in two minutes — both together, in one — and the side
keeps one at a time; `Q` launches it while your side still holds a drone node. You see out of its nose and fly it by
looking — it goes 24 m/s and turns towards wherever you look — while your body stands where you
left it. It goes off on whatever it hits, on `fire` once it has flown half a second, or when its
15 s battery runs out: 800 to what it hits, which is a dead tank, and a 4 m blast for everything
near. If you die, it falls and does nothing. The strategist's units cannot shoot one down yet
([`docs/CONTROL_POINTS.md`](docs/CONTROL_POINTS.md) §6, TODO 1). The line under the round's clock says what you have
(`[Q] drone`, `drone 40 %`, `drone 12 s · fire sets it off`).

**Resupply.** Stand within a metre of the locker's cabinet — inside the green line on the floor
round it — and it tops your kit back up, item by item: a magazine or a shell carrier every half
second (a drum every second), a pistol magazine every half second, a grenade every second, and
thirty armour points a second, vest first, then the helmet, the neck, groin, arm and thigh pieces —
up to what the kit holds, but not health and not the magazine in the weapon, and nothing at all for
three seconds after anything hurts you. The prompt
under the reticle says what it is filling (`resupplying — magazines 3/4 · grenades 1/2 · vest 38/60`,
or `resupply waits: under fire`) ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §5.3).

Everything in a kit **weighs** something, and the weight sets how fast its carrier moves: the
default kit — the default rifle, five spare magazines, three grenades, two pistol magazines and a
standard helmet, 11.2 kg — walks at 5 and sprints at 8 m/s, as every player always has; each
kilogram over it costs 2 % of every movement speed and each one under it gains 2 %, from a pistol
alone at 112 % (2.0 kg, sprinting at 9.0 m/s) down to 70 % at 26.2 kg and over — a .308 with heavy
armour everywhere is 33.8 kg, and its 5.6 m/s sprint is too slow to slide. A jump is as high in any
kit, and weight is the kit as taken, not as spent: firing a magazine away makes nobody faster. The
line over the HUD's armour reads `load 17.7 kg · 87 %` ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §4.4).

**The mortar launcher** stands between the two heavy guns in the middle of the map, six metres from
their ammunition cans, and is handled as they are: hold `E` beside it to pick it up (you walk at
55 %), tap `E` to put it down
facing where you look, tap `E` beside it to get behind it. Behind it, look at the ground where you
want the shell to land — a ring there shows where it will come down, and the prompt gives the range,
15 m to about 116 m on level ground, inside 45° either side of the way it was put down — and click.
It holds five shells and never reloads: any ammunition can on the ground within a metre of it gives
it five more once it is empty, and tapping `E` with a can beside it sets the can down there. A direct
hit takes 300 off a tank, so three destroy one; the blast of a near miss takes at most 120.

**Vehicles** ([`docs/GROUND_VEHICLES.md`](docs/GROUND_VEHICLES.md)). Beside the weapon locker
stands the **vehicle kiosk**: `E` there (`[E] vehicle kiosk`) opens its panel, `1` puts a **4x4** on
its pad outside the bunker's door and `2` a **helicopter** on its pad round the corner. One of each
is out at a time; both are ready when a round starts, and the next is ready 45 s (4x4) or 90 s
(helicopter) after the last is destroyed, or taken away after a minute left empty with nobody near
it. The line under the round's clock says which (`4x4 ready · helicopter 0:42`), and a refusal says
why at the panel's foot (`refused (not_ready): ready in 0:42`). Walk up to one, carrying no gun or
can, and the prompt says which seat a tap gets you (`[E] drive 4x4`, `[E] 4x4 gun`, `[E] 4x4 bed`,
`[E] fly helicopter`, `[E] helicopter left seat`, `[E] helicopter right seat`); it has to be stopped,
and a helicopter on the ground. The 4x4 seats a driver, a gunner at its 12.7 mm gun and a passenger
in the bed; the helicopter a pilot in its cockpit and two passengers on the seats outside its frame,
the left one ahead of the stub wing and the right one behind it. Drivers and pilots do not shoot; the gunner fires the gun,
and a passenger their own primary and pistol, within the seat's arc — `· no shot` under the reticle
says you are looking through the cab or the helicopter's frame, or too steeply up or down. The driver and the
pilot are behind the hull, which takes 200 rifle hits on the 4x4 and 113 on the helicopter; the
gunner and a passenger are out in the open. A tank's direct hit wrecks either, throwing everybody
aboard out with 50 damage — out of a helicopter more than 4 m up, nobody lives. At 8 m/s or more the
hull kills a strategist's unit on foot it strikes, in the driver's name; slower, it pushes them
aside.

| Seated | |
|---|---|
| tap `E` · hold `E` | get out · move to the next free seat (the line under the reticle names it) |
| 4x4: `W` / `S`, `A` / `D`, Space | throttle, then brake and reverse · steer · handbrake; the mouse looks round, and the camera follows the truck |
| helicopter: `W` `A` `S` `D`, Space / Ctrl, mouse | fly along and across the heading · climb, descend, up to 25 m above the ground · turn it towards where you look. Out only 4 m or less above the ground (`too high to get out`) |
| gun · bed or door | left mouse fires · as on foot, with `2` and `3`; no grenade, hammer or drone from a seat |

On the `~` console, `vehicle <4x4|helicopter|clear>` puts one in front of you offline or on a
listen host, or takes them all away, and `kiosk <4x4|helicopter>` asks the kiosk from wherever you
stand.

## Playing on your own

Computer players fill both sides so that one person is enough for a round. They arrive as soon as
anybody is connected and leave as people take their seats — a bot holds a slot only while nobody
else wants it, and an empty server runs no bots at all.

**Practice offline** in the main menu is the whole thing with no networking at all: the same
authoritative path, the same bots, every broadcast skipped for want of a peer.

A bot is a player: same peer id, same character, same loadout, same place in the snapshot, same
ticket when it dies. The only difference is that the server takes its input from a brain rather than
from a socket (`docs/NETCODE.md` §9), so a client cannot tell one from a person and no part of the
netcode had to learn about them. The one thing they are never asked is which side they want — the
director assigns that on the tick they join, so the role menu is a question for people only and a
round full of bots starts without waiting for anybody.

- **On the ground** they walk towards the enemy barracks and wait at the edge of its defences,
  engage the nearest unit they can see, close to about 25 m and then strafe, and hold fire when
  somebody on their side is in the way.
  They are deliberately mediocre shots — a 3° aim error held for a third of a second at a time, and
  a 200 ms reaction. `BotTraits.Default` in `Scripts/Sim/BotBrain.cs` is the whole difficulty dial.
  Six are two riflemen with the default build, two marksmen with the marksman build and two
  anti-armour bots with the HESH pump ([`docs/LOADOUT_V2.md`](docs/LOADOUT_V2.md) §8). Only the
  HESH pumps take on a tank, a pillbox or a tower, and they hold fire while the blast would reach a
  teammate or themselves. They pull down against their own kick, half of it, and past 30 m an
  automatic build fires bursts — five rounds of the default build — and waits for the kick to come
  back. Every bot throws
  its grenades at a unit on foot that is behind a wall or standing still 9–28 m away, under the same
  check for teammates. Under the HTN
  bots, one with a low wall within 25 m of a fight walks to the side of it away from the enemy,
  fights from there, and crouches behind it to reload. A unit whose chest is behind a wall is
  shot at by its head.
  An HTN bot with a drone on its side's shelf puts it up at a strategist tank it can see 15–140 m
  away, with nothing on foot within 20 m of it, and flies it into the hull; the legacy bots do not.
  Their ammunition runs out as anyone's does: a bot whose primary is dry fights on with the pistol,
  and under the HTN one with nothing in sight walks back to the weapon locker and stands in its
  reach until its kit is full — and one whose pistol is dry too goes whatever is in sight. HTN bots
  carry a kit for their role — a rifleman 4 spare magazines, 2 grenades, a standard helmet and a
  light vest; a marksman 5, 1, a standard helmet and a neck collar; anti-armour 3 shell carriers, 2
  grenades, a standard helmet and a medium vest, each with 2 pistol magazines — and `--bot-kits
  default` gives them the default kit with their role's build instead. A rifleman sent to the
  locker for armour takes the anti-armour kit there for that life.
  Bots never drive or fly, but an HTN bot with nothing in sight within 15 m of a person's stopped
  4x4 or helicopter gets in — at the gun first, then the bed or an outer seat — fights from the seat, and
  gets out when the person leaves the controls; the legacy bots never get in
  ([`docs/GROUND_VEHICLES.md`](docs/GROUND_VEHICLES.md) GV8).
- **In the strategist's chair** one queues infantry at every barracks while the points last, keeps
  four units home defending, and attack-moves the rest at whatever its units have actually seen —
  it gets no free knowledge of where anybody is. Once it has four fighting units it buys a builder,
  and fortifies the resource nodes with a pillbox, a wall in front of it and a tower behind, facing
  the ground force's spawn. Ground bots shoot a pillbox or a tower only when no unit is in sight.
  Under the HTN commander its builder also lays sandbags across the bearing a squad reinforcing a
  zone faces, and, once it has a pillbox, the bearing its garrison faces: up to two walls, a wall
  for every three units without a spot.
  Its units fight from behind low walls, move their posts behind them, and a builder that is
  shot at hides behind cover.

The debug HUD below counts them: `bots: 5/6 ground  1/1 strategist` is five ground bots against a
target of six, and one strategist bot against a target of one.

## Watching the bots think

**Watch the bots** on the main menu — or `--spectate`, or **Spectate (F3)** on the role menu, or
`F3` mid-round — takes you off the field with no character and a free camera (right-drag to look,
WASD to fly). Bots fill both sides for a spectator as they would for a player. Click a bot or a
unit, and the panel shows its HTN: the task running (`>>`), the tasks planned behind it (`#1`,
`#2`), those behind a pause (`||`), which conditions hold now (`+`) and which do not (`-`), its
facts, and the last sixteen things its planner did and why; in the world, a line to every place
its plan knows about. `F6` does the same for the computer strategist's commander, squad by squad;
`F5` labels every agent's task at once; `F7` draws the tree as a graph. On the console,
`ai_plan bot 3`, `ai_squads` and `ai_tree ground` print the same as text. The whole of it, and what
a server sends a spectator, is [`docs/AI_DEBUG.md`](docs/AI_DEBUG.md).

Press `` ` `` on a client for the net debug HUD — RTT, clock lead, input buffer depth, mispredictions
per second, prediction error, bytes in/out, server frame time. A headless server has no HUD and logs
a line every five seconds instead:

```
[net] tick 1800 | peers 3 | in 9.2 KB/s | out 22.1 KB/s
```

How to read those numbers, and how to inject latency with `tc netem` to test against something other
than a perfect link, is in [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) §4.

## Watching a round back

Press `~` — shift and the backtick — for the console. It is there at the main menu as well as in the
map, because `playdemo` is asked for before there is a round; `` ` `` on its own is still the net
debug HUD above.

```
record game.demo        start writing a demo of this round
stoprecord              close it
mark <text>             put a note in the demo at this tick
playdemo game.demo      watch one
demos, demoinfo <name>  what is in the folder, and what is in one
demospeed, demopause, demofollow <peer>
```

A demo is the round's **input journal** — every character's `InputFrame`, every tick, as the
authority resolved it — plus the snapshots it broadcast. Playback re-runs the movement step over the
journal at the full 60 Hz and lets the snapshots correct it, which is why a replay moves the way the
round did rather than the way a 30 Hz recording of it would. Journalling is also the cheap half of
the file: eight players of intent is 8.4 KB/s, against 24 KB/s for the keyframes beside it.

A client can record too. It is never told what anybody else pressed, so what it writes is its own
input and the packets it was sent, and that plays back by interpolation — a Source-style demo rather
than a journal. Neither is chosen: `record` writes the kind this process can.

| Flag | Effect |
|---|---|
| `--record <name>` | record from the round's first tick; how a headless server records |
| `--playdemo <name>` | go straight past the menu into a replay |

The whole of it — the format, the cost, the camera, and what this first cut deliberately leaves out
— is [`docs/DEMOS.md`](docs/DEMOS.md).

## Building

```bash
dotnet build Gdpyr.csproj     # game assembly (needs no Godot install)
dotnet test                   # Tests/Gdpyr.Tests.csproj
./scripts/export-server.sh    # headless Linux server -> build/server/
./scripts/deploy.sh           # rsync to EC2 + restart the systemd unit
./scripts/deploy-map.sh f.map # a map to the box's user://maps; --activate to play it
```

## Training agents

A headless server plus an out-of-band socket is enough to put a reinforcement-learning policy in
either seat — the ground force or the strategist's chair. The learner is C# —
[RLMatrix](https://github.com/asieradzk/RL_Matrix) on TorchSharp — and lives outside the game
assembly:

```bash
./scripts/train.sh                                 # one server, PPO, a ground seat
./scripts/train.sh --policy strategist             # the other chair
./scripts/train.sh --ports 7900,7901 --history 4   # two servers, one learner, stacked frames
./scripts/evaluate.sh runs/ppo-ground --episodes 20    # win rate against the scripted bots
./scripts/train-selfplay.sh --freeze ground --load-ground runs/ppo-ground
./scripts/divergence.sh --ticks 600                # how reproducible is a seeded episode? (§3.1)
```

Each seat is three files you are meant to disagree with: an action space (what the policy may do), a
reward (what it is being asked to want) and an environment. The game itself emits events and no
rewards, on purpose. [`docs/TRAINING.md`](docs/TRAINING.md) has the whole story — including why you
should train in stepped mode, how two learners share one server, and the large libtorch download
RLMatrix's packaging makes unavoidable — and
[`docs/RL_ARCHITECTURE.md`](docs/RL_ARCHITECTURE.md) answers the question that comes first: PPO is
still the default, a modern DQN is Rainbow and is the sample-efficient alternative worth measuring
against it here, and what actually changed in the last decade is everything around the algorithm.

There is a Gymnasium-shaped Python client in [`tools/gdpyr_env/`](tools/gdpyr_env/) for the rest of
the RL ecosystem — `numpy` and nothing else.

## Playtests without people

The same socket answers "did my change break the game" with no display and nobody in a voice call.
A scenario is a JSON file — a seed, a roster, what to put on the map, what to script, and what to
claim about the result — and running one is an exit code:

```bash
./scripts/playtest.sh Tests/Scenarios/rifle_lethality.json
./scripts/playtest.sh Tests/Scenarios/*.json --json   # machine-readable, for CI
```

Exit 0 when every claim held, 1 when one failed, 2 when the harness could not run it. A failure
names the tick it failed on and a `trace-<seed>.jsonl` that replays. The assertion vocabulary is
distributional on purpose — `between`, `percentile`, `over_seeds`, and deliberately nothing that
names a tick — because this is a stochastic environment with a seeded core and a suite that asserts
trajectories is a suite that flakes ([`docs/AGENT_API.md`](docs/AGENT_API.md) §3, §9).

The `htn_*` scenarios make claims about the HTN bots and say so (`"bot_ai": "htn"`); the harness
starts their server with them, and `--bot-ai legacy` on the command line runs the same claims
against the legacy bots, which fail them ([`docs/HTN_BOTS.md`](docs/HTN_BOTS.md) §6, H6).
