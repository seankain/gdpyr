# gdpyr — Larger maps: whether a map can be 2 km a side, and a canyon

**Status: measured, not built.** A data map today is 240 m a side (241 × 241 samples at 1 m,
LEVEL_EDITOR.md LE-D3), and the build refuses any other size. This document answers whether 4 km²
— 2 km × 2 km — is possible, with every limit the 240 m field sets (file and line, §2), what the
engine was measured to cost on fields of 240 m, 640 m and 2 km (§3), and what would have to change
(§6). It also records two things built while answering it: a generator that carves a canyon map
through the map editor's own commands (§4), bundled as `canyon`, and cover that keeps the ground
about it, the least-change flag (§5), which the canyon's cover needed.

## 1. The answer

**Not in this build; possible with the changes in §6, of which three are large.**

| Size | Samples | Area | What stands in the way |
|---|---|---|---|
| 240 m | 241 × 241 | 0.058 km² | nothing: today's maps |
| 640 m | 641 × 641 | 0.41 km² | the reader and the validator refuse its size (§2.1); the play bounds are constants (§2.3). Its positions fit the wire as it is (±327.67 m), its file fits under 1 MiB. The engine's costs: the collider is 171 MB and 0.6 s to build; one navigation region is 14 s to bake, which a round does on its first tick; 25 tiles are 12 s in all, at most 0.75 s each (§3). |
| 2 km | 2001 × 2001 | 4.0 km² | all of 640 m's, and: positions do not fit the wire or the file (§2.2); the file is over 1 MiB (§3.1); the collider is 1.5 GB and 5.4–5.6 s to build; the engine refuses to bake one navigation region, 256 tiles take 128 s to bake, and the navigation server 30 s for each pass over the mesh, however it is tiled; a path query at the engine's default search limit gets no further than 687 m (§3.3) |

The three large changes for 2 km: positions on the wire and in the file wider than int16
centimetres (every snapshot codec, demos, the agent API); the navigation mesh baked in tiles rather
than one region (§3.3); and the ground drawn with levels of detail rather than one mesh a 16 m
chunk (§3.2). The rest is replacing constants with the map's own extent.

## 2. What the 240 m field sets

### 2.1 The field and the file

| Where | What | At 2 km |
|---|---|---|
| `Scripts/Sim/Level/MapLimits.cs:12` | `TerrainSamples = 241` | the size every field is held to |
| `Scripts/Sim/Level/MapLimits.cs:18`, `:56` | `FieldHalfMeters = 120`, `PlayHalfMeters = 115` | the walls, and where a round's pieces may stand |
| `Scripts/Sim/Level/MapLimits.cs:61` | `MaxFileBytes = 1 << 20` | the 2 km canyon's file is 1,704,834 B (§3.1) |
| `Scripts/Sim/Level/MapFile.cs:603` | the reader refuses a `TERR` chunk not 241 × 241 | refused |
| `Scripts/Sim/Level/MapFile.cs:89`, `:95` | `RawHeightBytes` (241² × 2) and the `TERR` chunk's bound derived from it, `MaxTerrainBytes` | constants, not the file's |
| `Scripts/Sim/Level/MapFile.cs:724`–`726`, `:816` | object and road points are int16 centimetres: ±327.67 m | 2 km needs ±1,000 m |
| `Scripts/Sim/Level/MapValidator.cs:241` | the validator refuses a field not 241 × 241 | refused |
| `Scripts/Sim/Level/MapStore.cs:299`, `MapTransfer.cs:396` | a file, or a stream, over 1 MiB is refused | refused |
| `Scripts/Sim/Level/MapTransfer.cs:50`, `:65` | 1,024 B a chunk, one chunk a tick to a peer: 61 KB/s at 60 Hz | 27.7 s for the 2 km file (§3.1) |

`MapFile.Write` writes any size up to 65,535 samples a side, and `HeightField`, `TerrainBrush`,
`TerrainConform`, `MapEditSession` and `TerrainNode` take any odd size whose cells divide by 16:
the canyon generator carves 2001 × 2001 with them unchanged (§4.3), and the engine check builds the
game's terrain node from it (§3).

### 2.2 Positions on the wire

`SimConfig.MaxPositionMeters = 327.67` (`Scripts/Sim/SimConfig.cs:456`), at a 1 cm quantum
(`:450`): `Quantize.MetersToI16` (`Scripts/Sim/Quantize.cs:72`) clamps every position to it. It is
written by `SnapshotCodec.cs:162`, `UnitSnapshotCodec.cs:137`, `ProjectileCodec.cs:200`,
`CrewVehicleCodec.cs:438` and `AiDebugCodec.cs:549`, and the map file's objects and roads use it
(§2.1). A 640 m field (±320 m) fits; a 2 km field does not. Prediction is corrected from 2 cm
(LEVEL_EDITOR.md LE-D25), so the quantum cannot simply be widened to 4 cm or more for players: the
range needs more bits (24-bit centimetres reach ±83 km, one byte more an axis), and every codec,
the demo format and the agent API's version move with it.

### 2.3 The play bounds and what is scaled to them

| Where | What |
|---|---|
| `Scripts/Sim/Cargo.cs:132`, `:249` | `FieldHalfExtentMeters = 115`: the one bound for flight, exit slots and landing spots |
| `Scripts/Sim/CrewSeats.cs:693` | crew seats' flight bound, the same constant |
| `Scripts/Rts/UnitManager.Flight.cs:65` | destinations clamped to it |
| `Scripts/Match/CombatManager.Drones.cs:221` | a drone past it is out of bounds |
| `Scripts/Rts/UnitManager.cs:3131` | the bake's box under water is ±121 m |
| `Scripts/Level/LevelBuilder.cs:178` | the walls stand at ±120 m |
| `Scripts/Ui/MinimapView.cs:33` | the minimap's extent defaults to ±120 m |
| `Scripts/MapEditor/MapEditorRoot.Roads.cs:57`, `:162`; `RoadPath.cs:217`; `PrefabPlacement.cs:474`–`491`; `MapValidator.cs:322`, `:412` | the editor's and the rules' bounds |
| `Scripts/Sim/Agent/AgentObservation.cs:254`, `AgentFeaturePlanes.cs:61` | the agent's observation normalises positions to 256 m and its feature planes cover ±128 m: a change to the observation, so trained policies are retrained |
| `Scripts/Sim/Level/TerrainBrush.cs:33` | a brush is at most 64 m across its radius: a 2 km map by hand is many strokes (§4.3) |

## 3. What the engine costs

Measured by `scripts/large-map-checks.sh` (§7) on the canyon generator's ground, seed 6, at each
size (§4.3): the game's `TerrainNode` built from it, its collider entered in the physics space
(GodotPhysics3D, as `project.godot` has it), rays, and the navigation bake with the round's settings
(`UnitManager.ConfigureBake`). Godot `4.6.stable.mono.official.89cea1439`, headless, four cores of a
cloud VM with 16 GB and nothing else running; every line is in `docs/baselines/large-*-engine-*.txt`.
Where two runs measured the same thing both are given. RSS is the process's resident memory, read
from `/proc/self/status`; "for the ground" is what building and entering it added.

### 3.1 The file

`MapFile.Write` of the ground alone, which it writes at any size (§2.1):

| Field | Raw heights | Map file | Of raw | Chunks of 1,024 B | Sent at one chunk a tick |
|---|---|---|---|---|---|
| 240 m | 116,162 B | 37,532 B | 32.3 % | 37 | 0.6 s |
| 640 m | 821,762 B | 239,649 B | 29.2 % | 235 | 3.9 s |
| 2 km | 8,008,002 B | 1,704,834 B | 21.3 % | 1,665 | 27.7 s |

### 3.2 The collider, the meshes and rays

| Field | Shapes | Triangles | Collider built | RSS for it | Collider and meshes built | RSS for both | Rays down | Rays 300 m level |
|---|---|---|---|---|---|---|---|---|
| 240 m | 225 | 115,200 | 108 ms | 25 MB | 165 ms | 68 MB | 11.9–16.7 µs | 10.3–34.4 µs |
| 640 m | 1,600 | 819,200 | 605 ms | 171 MB | 812 ms | 257 MB | 12.6–14.0 µs | 16.7–17.0 µs |
| 2 km | 15,625 | 8,000,000 | 5,421–5,593 ms | 1,510–1,512 MB | 7,252 ms | 1,947 MB | 13.9–15.4 µs | 24.9–25.4 µs |

Every one of 20,000 rays straight down met the collider at each size, to 0.00 cm of `Sample`. A ray
costs the same on the 2 km field as on the 240 m one: the physics space's tree finds the chunks a
ray crosses. Building is linear in the field's area, about 0.7 µs a triangle, and so is memory: the
collider holds about 200 B a triangle (1,511 MB for 8 M, 171 MB for 0.82 M). That is the server's
cost of the 2 km ground: 1.5 GB and 5.4–5.6 s on the main thread before the first tick, against
25 MB and 0.1 s today.

A `HeightMapShape3D` a chunk instead, which LEVEL_EDITOR.md LE-D5 replaced: 14 MB and 41 ms at
640 m, 151 MB and 0.42 s at 2 km, a tenth of the triangles' memory, with every ray down met and rays
costing the same (`docs/baselines/large-*-engine-6.txt`). LE0 rejected it because slanted rays of
16–200 m passed through it — 36 of 10,000 on level ground (LEVEL_EDITOR.md §10.1) — and this check
does not test that, so the memory it saves is not yet a reason to go back to it.

The meshes were built headless, so their arrays are counted and the GPU's copy is not. By
arithmetic, not measurement: the 2 km ground is 15,625 meshes of 289 vertices, 4.5 M vertices,
which at 40 B a vertex (position, normal, colour) is 181 MB of vertex buffers, and up to 15,625 draw
calls with the whole field in view. Nothing here has a GPU to measure it on (§6, step 5).

### 3.3 Navigation

The round bakes one region over the whole field, on the first tick (`UnitManager.BakeNavigation`,
`onThread: false`). The check bakes the same triangles with the same settings as one region, and as
tiles of 128 m, each from the chunks it reaches with a 2 m border, as regions of the same map, which
joins them at their edges.

| Field | One region | Its vertices | Peak RSS | 128 m tiles | All tiles' bake | The slowest tile | Their vertices | The map's sync |
|---|---|---|---|---|---|---|---|---|
| 240 m | 1.59 s | 3,360 | 455 MB | 4 | 1.56 s | 0.52 s | 3,410 | 45 ms one region, 63 ms tiles |
| 640 m | 14.0–14.1 s | 21,692 | 918–1,038 MB | 25 | 12.0–12.1 s | 0.73–0.75 s | 22,563 | 163 ms one region, 736 ms tiles |
| 2 km | refused | 0 | 2,234 MB | 256 | 127.5–129.1 s | 0.84–0.88 s | 187,003 | 56.5–58.7 s tiles: one whole iteration 30.0 s |

**Paths.** The same 200 seeded pairs of points under 15° of slope, each pair at least a quarter of
the field apart, asked of each mesh at the search limit a unit's `NavigationAgent3D` and the editor's
deep check use — the engine's default, 4,096 polygons — and with none. A pair is reached when its
path ends within 1.5 m of its target; the canyon's buttes and some of its floor are not reachable
from everywhere, so the counts are compared rather than held to 200.

| Field | Mesh | Reached at 4,096 polygons | The longest path | Reached with no limit | The longest path | A query, average and slowest, with no limit |
|---|---|---|---|---|---|---|
| 240 m | one region | 80 | 258 m | 80 | 258 m | 0.6 ms, 1.2 ms |
| 240 m | 4 tiles | 80 | 261 m | 80 | 261 m | 0.6 ms, 1.5 ms |
| 640 m | one region | 67 | 575 m | 83 | 910 m | 6.3 ms, 13.2 ms |
| 640 m | 25 tiles | 65 | 543 m | 83 | 904 m | 7.2 ms, 15.9 ms |
| 2 km | 256 tiles | 4 | 687 m | 191 | 2,649 m | 45.9–46.2 ms, 214 ms |
| 2 km | 64 tiles of 256 m | 2 | 725 m | 191 | 2,621 m | 43.5 ms, 203 ms |

With no limit, the 4 tiles at 240 m and the 25 at 640 m answer every one of the 200 pairs as the one
region does: the tiles join. At 640 m and the default limit six pairs differ, because a search cut
off at 4,096 polygons stops in a different place on a differently cut mesh.

What this says:

- **One region does not scale.** 7.1 times the area took 8.9 times as long to bake. 14 s at 640 m is
  14 s on the first tick; the canyon's 240 m bake is already the round's longest frame, 2.0 s (§4.4).
  At 2 km the engine refuses to bake it: "NavigationMesh baking process would likely crash the
  engine. Source geometry is suspiciously big for the current Cell Size and Cell Height"
  (`nav_mesh_generator_3d.cpp:413`, `docs/baselines/large-*-engine-3.txt`), a check behind the project
  setting `navigation/baking/use_crash_prevention_checks`. With that setting off, the bake ran 14.7 s,
  peaked at 5.7 GB and returned an empty mesh, with no message.
- **Tiles do.** The 2 km field's 256 tiles took 32 µs a square metre, where one region took 28–34 µs
  at 240 m and 640 m, and no tile took more than 0.88 s, so they can be baked on worker threads, or
  spread over frames, and only the tiles a structure touches baked again.
- **The map's sync is the new cost.** The navigation server takes the regions in by iterations of
  its own, off the main thread, and answers queries from the last finished one. At 2 km one whole
  iteration took 30.0 s over 256 tiles of 128 m and 29.2 s over 64 tiles of 256 m (179,634 vertices,
  282,887 polygons; the slowest tile 2.6 s): the cost follows the mesh's size, not how many regions
  it is cut into. At 640 m the whole wait was 0.16–0.74 s. Every re-bake around a structure starts
  another iteration, so on a 2 km mesh paths would lag every change by half a minute. A coarser mesh
  would cost less; its cell size is set by the rifleman's 0.4 m radius
  (`UnitManager.ConfigureBake`), and nothing here measured another.
- **The search limit is a real limit.** At 4,096 polygons no path on the 2 km mesh is longer than
  687 m, and 4 of 200 reach their target: a unit sent across the map stops short. Without a limit
  191 of 200 do, at up to 214 ms a query on the calling thread.

## 4. The canyon generator

`tools/Gdpyr.MapTool/CanyonGenerator.cs`, run as `gdpyr-map canyon <file> --seed N --name TEXT`.
It changes the map only through `MapEditSession` — `SetBands`, `TrySetText`, brush strokes
(`BeginStroke`, `StrokeTo`, `EndStroke`) with §6.2's presets, `Ramp` and `Place` — so every map it
makes is one an author at the editor could have made with the same strokes, and every rule the
editor holds a stroke or a placement to holds here. Its random numbers come from the seed alone:
the same seed is the same file, byte for byte (`CanyonGeneratorTests`).

### 4.1 What it does

| Step | Commands | Result |
|---|---|---|
| Bands | `SetBands` | water at −16 m, the lowest a sample may be, so the floor never floods; sand to 3.5 m, mud to 8 m, grass to 28 m |
| Plateau | Plain, 64 m radius, core 0.5, on a 40 m grid, two rounds | the field raised to a mean of 8 m, ±30 % in value noise |
| Main canyon | Cliff 60°, 22 m radius, dwelt at every second point of a meandering west–east line until the ground is at −14 m; then Level, 9 m radius, along it twice | a floor at −14 m between walls up to 22 m high and up to 60° |
| Basin | Level, 20 m radius, at the line's middle | the canyon's node |
| Side canyons | Mound 30° at a 45° grade, 22 m radius; the floor's target rising from −14 m to the ground at the far end | two on the 240 m field, one off each side: ways up |
| Exits | the ramp tool, 8 m wide, at most 17°, 62 m either side of the basin, turned 70° off the canyon toward the plateau, its top kept away from the bases | the floor and the plateau joined on foot and by vehicle |
| Pillars and buttes | Cliff 60° at 6.5 m on the floor; Bluff, 18 m radius, on the plateau | cover in the canyon's middle and high ground above it |
| A round's pieces | Level at each site, then `Place` | the base at (−78, 88) with the spawn line, locker, kiosk, emplacements and ammo; the barracks at (90, −90) with a pillbox and a sandbag wall; three nodes — the basin and one on the plateau each side; the strategist's anchor; a sniper tower on the rim north of the basin |
| Cover | `Place`, every piece with the least-change flag (§5) | four round each node (three low walls and a block, 12–22 m out); then along the canyons' floors, 4.5 m off the line, turned across it ±30°, 9 m apart, up to 34; then on the plateau, 16 m apart, to 72 in all |

A placement the rules refuse — too steep, in the way, disturbing a neighbour's pad — is skipped and
counted, and the next spot tried: the cover is sporadic because the canyon's ground decides where it
can stand, not because it is drawn from a fixed list.

### 4.2 What it made

Seeds 1 to 12 (`docs/baselines/large-*-generator.txt`): every one 0 errors and 0 warnings from the
validator; 86 or 87 objects, 72 of them cover; one or two ramps, two side canyons, two or three
buttes. Of the faces over 40° the ground was carved with, the furnished map keeps 67.0–83.9 %
(§5.1).

The bundled map is seed 6: `gdpyr-map canyon Maps/canyon.map --seed 6 --name Canyon`, 39,137 B,
SHA-256 `b735204202c106e80e573f49992e71f62721963a33c6224a29f8611c5b01dd7c`. 37 strokes of 3,055
dabs, 2 ramps, 86 objects of which 72 cover (95 placements refused along the way), 2 side canyons, 3
buttes; 10,268 faces over 40° carved, 8,612 furnished (83.9 %).
`BundledMapTests.TheCanyonIsTheCanyonGeneratorsSeedSix` makes it again byte for byte; its catalog id
is `canyon` (`Scripts/Core/MapCatalog.cs`).

![The canyon, seed 6: shaded relief, cliffs over 40° in red, objects marked](baselines/large-canyon-seed6.png)

### 4.3 At 640 m and 2 km

`gdpyr-map canyon-terrain <file> --seed N --samples N` carves the ground alone on any odd size from
81 to 4097, the network scaled to the field (the meander wider; side canyons, exits, pillars and
buttes as many to the square metre), and writes the heights as raw little-endian int16. It places
nothing: a round's pieces are held to ±115 m (§2.3). Seed 6, one process each, the tool built Release,
on the machine of §3 (`docs/baselines/large-*-generator.txt`):

| Field | Strokes | Dabs | Ramps | Side canyons | Buttes | Carving | Peak RSS | Faces over 40° |
|---|---|---|---|---|---|---|---|---|
| 240 m | 32 | 2,718 | 0 | 2 | 3 | 0.1 s | 42 MB | 10.34 % |
| 640 m | 99 | 13,466 | 2 | 6 | 20 | 0.7 s | 69 MB | 7.49 % |
| 2 km | 481 | 98,354 | 10 | 18 | 200 | 6.2 s | 369 MB | 5.39 % |

The editor's rules and undo history work at 2 km unchanged. What does not scale is the author: a dab
is 1/30 s of a held brush, so the 2 km ground is 55 minutes of brush held, against 91 s for 240 m,
with a brush no wider than 64 m in radius.

### 4.4 Played

`MAP=canyon LE3_SECONDS=300 ./scripts/level-editor-checks.sh map-practice` at `3e283e9`: 24 of 24
facts hold (`docs/baselines/large-3e283e9-canyon-practice.txt`). The navigation mesh bakes at 40° with
6,538 vertices (hills: 2,348), the longest frame up to it 2,006 ms; every count in the world is the
file's, with 72 cover boxes; every padded object stands on its pad to 0.000 mm; 1,000 rays down and
2,000 slanted meet the ground as the file has it. In 300 s of a bot round the strategist trained 20
units, a node was taken twice and 23 ground units died.

## 5. Cover that keeps the ground: the least-change flag

A placed prefab levels its pad and lays everything about it steeper than 30° back to 30°, out to
max |h − level| / tan 30° (LEVEL_EDITOR.md LE-D10, §6.3): 38 m from a pad at the foot of a 22 m wall.
That is what lets a unit walk onto any pad from any side. For cover in a canyon it is the wrong
answer: with the skirt, seed 1's 72 pieces took its faces over 40° from 11,069 to 3,025 — 73 % of the
cliffs laid back — and seeds 3 and 7 lost 70 % and 77 %. Cover is not walked onto; it is stood behind.

### 5.1 The rule

`MapObject.LeastChangeFlag`, bit 0 of the flags byte every object already has in the file (§6.8),
which no build defined and every validator refused set. Only cover takes it:

- `PrefabPlacement.Check` keeps it from the request for cover and drops it for anything else; the
  pad is levelled as before — every sample within 1.5 m of the footprint at the pad's level — and the
  ground about it is met by §6.3's least form (`TerrainConform.Least`), which moves each sample the
  least amount that leaves no edge of the collider steeper than the steeper of what it was and 30°.
  Ground that was walkable stays walkable; a cliff beside the pad stays a cliff.
- §6.5's keeping of pads after a stroke (`KeepPads`) uses the same operator for a flagged piece, so a
  stroke near it does not lay the cliff back either.
- Turning a piece or editing it keeps the flag (`MapEditSession.RequestFor`); the file keeps it.
- The validator refuses the flag on anything but cover, and still refuses any bit this build does not
  define.
- A map with no flag set is placed exactly as before: `hills` is still the generator's seed 3 byte for
  byte.

With the flag the canyon keeps 67.0–83.9 % of its steep faces over seeds 1–12 (seed 1: 8,825 of
11,069, 79.7 %).

`LeastChangeCoverTests` holds the rule: a low wall at a cliff's foot removes fewer than 2 % of the
steep faces with the flag, more than 400 without; over 60 seeded placements on generated ground no
sample moves further with the flag than with the skirt; a stroke beside a flagged block leaves the
cliff's samples as they were; the validator's two refusals; a turn and the file keep the flag.

A build before this one refuses a map that uses the flag: its validator reads the bit as undefined,
as it did every flag. A client on such a build that fetches the map from a server refuses it and
drops the link, saying why, as it does any map that does not validate (LEVEL_EDITOR.md §9.3).

### 5.2 In the editor

`K`, with the prefab tool, places cover from then on with the flag; a check box in the prefab panel
says the same. A piece keeps what it was placed with; to change one, take it up and place it again.

## 6. What 2 km would take

In the order that lets each step be checked before the next. Each names what it touches; none is
started here.

1. **The extent from the file.** The field's size is already in the file (`TERR`'s width and depth).
   Let the reader and the validator take any odd size whose cells divide by 16, and replace every
   constant of §2.3 with the document's extent: the walls, the flight and drone bounds, the minimap,
   the editor's clamps, the bake's box. With step 4 this alone gives 640 m (0.41 km²), whose
   positions fit the wire and whose file fits under 1 MiB.
2. **The file, version 2.** Object and road points wider than int16 centimetres; `MaxFileBytes` raised
   to what a 2 km map needs — the 2 km canyon is 1,704,834 B, and a rougher ground compresses worse
   (the 240 m canyon's heights are 32 % of raw, the 2 km canyon's 21 %; at 32 % a 2 km field is
   2.6 MB); and the transfer's rate raised from one 1,024 B chunk a tick to a peer, or 2.6 MB takes
   43 s to join.
3. **Positions on the wire.** Every codec of §2.2 at 24-bit centimetres, with the protocol's, the
   demo format's and the agent API's versions; the bandwidth this adds per entity measured against
   NETCODE.md's budget.
4. **The navigation mesh in tiles** (§3.3): baked from the chunks a tile reaches, on a thread at round
   start rather than on the first tick, and only the tiles a structure touches re-baked when it is
   finished or knocked down (the canyon's one region took 968 ms to re-bake in §4.4).
5. **The collider and the ground drawn** (§3.2): the collider's memory is the server's; the drawn
   ground needs chunks that cover more ground far from the camera (levels of detail, or a clipmap
   from the height data), measured on a GPU, which nothing here has.
6. **The game at that scale**, which no measurement here answers: at most 8 nodes
   (`SimConfig.MaxResourceNodes`), 96 cover and 512 objects to a map; unit and vehicle speeds and
   counts, spawning and the time to cross 2 km on foot; the agent's observation, whose position
   scale and feature planes are fixed at 256 m, so its policies are retrained; and the editor, whose
   brush is at most 64 m in radius (§4.3).

## 7. How to run it again

| What | Command | Where its output is |
|---|---|---|
| The canyon, a seed | `dotnet run --project tools/Gdpyr.MapTool -- canyon Maps/canyon.map --seed 6 --name Canyon` | the bundled map's numbers, §4.2 |
| The ground alone, any size | `dotnet run --project tools/Gdpyr.MapTool -- canyon-terrain ground.i16 --seed 6 --samples 2001` | §4.3 |
| The engine at 240 m, 640 m, 2 km | `GODOT=<godot> ./scripts/large-map-checks.sh` | §3; `docs/baselines/large-*-engine-*.txt` |
| The canyon played | `GODOT=<godot> MAP=canyon LE3_SECONDS=300 ./scripts/level-editor-checks.sh map-practice` | §4.4; `docs/baselines/large-3e283e9-canyon-practice.txt` |
| The rules | `dotnet test Tests/` (`CanyonGeneratorTests`, `LeastChangeCoverTests`, `BundledMapTests`) | — |

`scripts/large-map-checks.sh` runs `tools/EngineChecks/LargeMapChecks.cs` as the main scene of a
copy of the tree; its header lists its settings (`SIZES`, `BAKES_<size>`, `TILE`, `DRAW`, `COLLIDER`,
`IMPORT`, `KEEP`). Once, a 240 m process reported all its facts and then aborted in the engine's C#
teardown as it quit (exit 134, `docs/baselines/large-*-engine-4.txt`); the script counts that as a
failure. The other runs at that size exited 0.
