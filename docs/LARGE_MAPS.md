# gdpyr — Larger maps: whether a map can be 2 km a side, and a canyon

**Status: 2 km measured, not built; 512 m built (§8).** A data map is 240 m a side (241 × 241
samples at 1 m, LEVEL_EDITOR.md LE-D3) or, since §8, 512 m a side (513 × 513), with 500 m × 500 m
to play in; the build refuses any other size. This document answers whether 4 km² — 2 km × 2 km —
is possible, with every limit the 240 m field sets (file and line, §2), what the engine was
measured to cost on fields of 240 m, 640 m and 2 km (§3), and what would have to change (§6). It
also records three things built while answering it: a generator that carves a canyon map through
the map editor's own commands (§4), bundled as `canyon`; cover that keeps the ground about it, the
least-change flag (§5), which the canyon's cover needed; and the 512 m field, the canyon bundled on
it (§8).

## 1. The answer

**Not in this build; possible with the changes in §6, of which three are large.**

| Size | Samples | Area | What stands in the way |
|---|---|---|---|
| 240 m | 241 × 241 | 0.058 km² | nothing: the standard map |
| 512 m | 513 × 513 | 0.26 km² (0.25 km² to play in) | nothing since §8, which made it a second size: the extent from the map, and a unit's path search without a limit. The first tick bakes one navigation region for 8.5–9.3 s (§8.3) |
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

The line numbers in §2 are those before §8. §8 made the reader, the validator and the file's bounds
of §2.1 take 513 × 513 as well, and replaced every row of this table but the last two with the map's
own extent (§8.2); the agent's scale and the brush are as they were.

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

Seed 6 on this field, `gdpyr-map canyon Maps/canyon.map --seed 6 --name Canyon`, 39,137 B,
SHA-256 `b735204202c106e80e573f49992e71f62721963a33c6224a29f8611c5b01dd7c`, was the bundled map
until §8: 37 strokes of 3,055 dabs, 2 ramps, 86 objects of which 72 cover (95 placements refused
along the way), 2 side canyons, 3 buttes; 10,268 faces over 40° carved, 8,612 furnished (83.9 %).
The generator still makes it byte for byte
(`CanyonGeneratorTests.TheStandardCanyon_IsByteForByteWhatItWasBeforeTheLargeField`). The bundled
`canyon` is now seed 6 on the 512 m field (§8.5).

![The canyon, seed 6: shaded relief, cliffs over 40° in red, objects marked](baselines/large-canyon-seed6.png)

### 4.3 At 640 m and 2 km

`gdpyr-map canyon-terrain <file> --seed N --samples N` carves the ground alone on any odd size from
81 to 4097, the network scaled to the field (the meander wider; side canyons, exits, pillars and
buttes as many to the square metre), and writes the heights as raw little-endian int16. It places
nothing: a round's pieces are held to ±115 m (§2.3), ±250 m on the 512 m field (§8). Seed 6, one
process each, the tool built Release, on the machine of §3 (`docs/baselines/large-*-generator.txt`):

| Field | Strokes | Dabs | Ramps | Side canyons | Buttes | Carving | Peak RSS | Faces over 40° |
|---|---|---|---|---|---|---|---|---|
| 240 m | 32 | 2,718 | 0 | 2 | 3 | 0.1 s | 42 MB | 10.34 % |
| 640 m | 99 | 13,466 | 2 | 6 | 20 | 0.7 s | 69 MB | 7.49 % |
| 2 km | 481 | 98,354 | 10 | 18 | 200 | 6.2 s | 369 MB | 5.39 % |

The editor's rules and undo history work at 2 km unchanged. What does not scale is the author: a dab
is 1/30 s of a held brush, so the 2 km ground is 55 minutes of brush held, against 91 s for 240 m,
with a brush no wider than 64 m in radius.

### 4.4 Played

The 240 m canyon, before §8 replaced it with the 512 m one (played in §8.3):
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
   positions fit the wire and whose file fits under 1 MiB. **Done for one more size, 513 samples
   (§8):** every constant but the agent's reads the map's extent, and a unit searches the whole mesh
   on that size; the reader takes 241 and 513 only.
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
   finished or knocked down (the canyon's one region took 968 ms to re-bake in §4.4). The work is
   set out in §9.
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
| The bundled canyon | `dotnet run --project tools/Gdpyr.MapTool -- canyon Maps/canyon.map --seed 6 --name Canyon --samples 513` | §8.5; `docs/baselines/large-b8fd75d-generator513.txt` |
| The 240 m canyon, a seed | `dotnet run --project tools/Gdpyr.MapTool -- canyon canyon-241.map --seed 6 --name Canyon` | §4.2 |
| The ground alone, any size | `dotnet run --project tools/Gdpyr.MapTool -- canyon-terrain ground.i16 --seed 6 --samples 2001` | §4.3 |
| The engine at 240 m, 640 m, 2 km | `GODOT=<godot> ./scripts/large-map-checks.sh` | §3; `docs/baselines/large-*-engine-*.txt` |
| The engine at 512 m | `GODOT=<godot> SIZES=513 ./scripts/large-map-checks.sh` | §8.3; `docs/baselines/large-b8fd75d-engine-7.txt` |
| The canyon played | `GODOT=<godot> MAP=canyon LE3_SECONDS=300 ./scripts/level-editor-checks.sh map-practice` | §8.3; `docs/baselines/large-b8fd75d-canyon512-practice-*.txt` (the 240 m canyon, §4.4: `large-3e283e9-canyon-practice.txt`) |
| The canyon from a server, to a client | `GODOT=<godot> MAP=canyon LE3_SECONDS=120 ./scripts/level-editor-checks.sh map-server` | §8.3; `docs/baselines/large-b8fd75d-canyon512-server.txt` |
| The rules | `dotnet test Tests/` (`LargeMapTests`, `CanyonGeneratorTests`, `LeastChangeCoverTests`, `BundledMapTests`) | — |

`scripts/large-map-checks.sh` runs `tools/EngineChecks/LargeMapChecks.cs` as the main scene of a
copy of the tree; its header lists its settings (`SIZES`, `BAKES_<size>`, `TILE`, `DRAW`, `COLLIDER`,
`IMPORT`, `KEEP`). Once, a 240 m process reported all its facts and then aborted in the engine's C#
teardown as it quit (exit 134, `docs/baselines/large-*-engine-4.txt`); the script counts that as a
failure. The other runs at that size exited 0.

## 8. The large map: 512 m, 500 m × 500 m to play in

Asked: whether 500 × 500 m (0.25 km²) is possible without significant change, and the canyon at
that size. A field of exactly 500 m is 501 samples, which `TerrainNode` cannot build: it cuts the
collider into chunks of 16 cells, and 500 does not divide by 16. The next size that does is 513
samples, 512 m (32 chunks a side). So the large map is 513 × 513: walls at ±256 m, and a round's
pieces, flight and drones held to ±250 m, a square 500 m × 500 m.

### 8.1 The answer

**Yes, with a moderate change and none to the wire or the file's format.** Positions on the
512 m field (±256 m) fit int16 centimetres (±327.67 m, §2.2); the largest a 513-sample file may be,
561,944 B, is under the 1 MiB every reader holds a file to; a 241-sample map keeps every bound it
had. What it took is §6 step 1 for one more size — every bound of §2.3 but the agent's read from
the map — and one change §3.3 predicted: a unit's path search without the engine's 4,096-polygon
limit on the large map (§8.4). The cost is the navigation bake: one region, on the first tick,
8.5–9.3 s with no tick run, against 2.0 s for the 240 m canyon and 3.0–3.3 s for `hills` (§8.3).

The reader takes two sizes, 241 and 513, and refuses every other, so every map that loads is one of
the two that were measured. A build before §8 refuses a 513-sample map's `TERR`, as it refused
every size but 241; a client on such a build refuses the map and drops the link, saying why
(LEVEL_EDITOR.md §9.3).

### 8.2 What changed

`Scripts/`: 22 files, 256 lines added and 90 removed against `f7ad890`, much of it comments.

| Where | What |
|---|---|
| `Scripts/Sim/Level/MapLimits.cs` | `LargeTerrainSamples = 513`; `IsTerrainSize` (241 or 513); `FieldHalf(samples)` and `PlayHalf(samples)`: 256 m and 250 m for 513, 120 m and 115 m for every other |
| `Scripts/Sim/Level/MapFile.cs` | the reader takes a `TERR` of either size; `MaxRawHeightBytes` 526,338 B (513² × 2), `MaxTerrainBytes` 526,531 B and `MaxMapBytes` 561,944 B derived from it. The format and its version are unchanged |
| `MapValidator.cs`, `PrefabPlacement.cs`, `RoadPath.cs`, `BridgeRules.cs`, `MapEditSession.cs` | every bound from the document's field: on the large map a round's piece stands within ±250 m, and footprints, roads and bridges within the walls, ±256 m |
| `Scripts/Sim/PlayField.cs` (new) | the round's play square, `HalfMeters`: `LevelRoot` sets it from the map on load and resets it to 115 m on exit. `Cargo.InField`, `CrewField`, drones (`CombatManager.Drones.cs`) and flight destinations (`UnitManager.Flight.cs`) read it in place of the constant |
| `LevelRoot.cs`, `LevelBuilder.cs`, `UnitManager.cs`, `Minimap.cs`, `StrategistController.cs` | `LevelRoot.FieldHalfMeters`; the walls at it; the bake's box at it plus 1 m; the minimap's extent from it |
| `MapEditorRoot.Roads.cs`, `MapEditorRoot.Deep.cs` | the editor's road clamps and its deep check's bake from the document |
| `LevelRoot.PathSearchMaxPolygonsFor`, `Unit.cs`, `BotPilot.cs`, `MapEditorRoot.Deep.cs` | on a 513-sample map a unit's and a ground bot's `NavigationAgent3D` and the editor's deep check search without a limit (`PathSearchMaxPolygons = 0`, which the engine reads as none); on a 241-sample map the engine's default, 4,096, as before (§8.4) |
| `tools/Gdpyr.MapTool/CanyonGenerator.cs`, `Program.cs` | `canyon --samples 513` (§8.5) |
| `Scripts/Core/MapCatalog.cs`, `Maps/canyon.map` | the bundled `canyon` is the 513-sample one |

The rules are held by `LargeMapTests` (the sizes and squares, a 513 map's round trip, the limits
against ground that does not compress, the validator, placement and road bounds per map, `PlayField`),
and by additions to `MapFileTests`, `MapTransferTests`, `CanyonGeneratorTests` and
`BundledMapTests`: 5,438 tests pass. `tools/EngineChecks/LevelMapChecks.cs` adds three facts to a
played data map: the walls stand at the map's ±`FieldHalf` and `PlayField` is its `PlayHalf`; every
path a round sends units on — the spawn line and the barracks' door to every node and to each other
— reaches its target at a unit's search limit on that map; and every `NavigationAgent3D` in the world
searches at that limit. Its rays are cast over the whole field.

### 8.3 What it costs

The canyon played, `MAP=canyon LE3_SECONDS=300 ./scripts/level-editor-checks.sh map-practice`: 300 s
of a bot round in one process (`docs/baselines/large-b8fd75d-canyon512-practice-1.txt`, before the
path facts and the search limit; `-practice-2.txt`, after). Beside it, the 240 m canyon of §4.4 and
`hills` with the same build as run 2 (`large-b8fd75d-hills-practice-2.txt`, 120 s).

| | 240 m canyon (§4.4) | `hills`, 240 m | 512 m canyon, run 1 | 512 m canyon, run 2 |
|---|---|---|---|---|
| Facts | 24 of 24 | 28 of 28 | 25 of 25 | 28 of 28 |
| File; chunks of 1,024 B; sent at one a tick | 39,137 B; 39; 0.7 s | 27,299 B; 27; 0.5 s | 161,435 B; 158; 2.6 s | the same |
| World built; of it, the collider's 1,024 or 225 shapes | not recorded | 150 ms; 69 ms | 422 ms; 354 ms | 373 ms; 316 ms |
| Navigation mesh | 6,538 vertices | 2,348 vertices, 4,273 polygons | 17,590 vertices | 17,590 vertices, 27,385 polygons |
| The longest frame up to the first tick's bake | 2,006 ms | 3,006 ms | 8,486 ms | 8,925 ms |
| Re-bakes around structures, in all; on the tick | 968 ms; 8.9 ms | not recorded | 6,794 and 7,072 ms; 29.3 and 36.7 ms | 6,494 and 7,429 ms; 32.5 and 33.2 ms |
| A tick: mean, p95, p99, max | 7.07, 9.30, 12.35, 151 ms | 5.49, 7.85, 9.39, 166 ms | 8.88, 16.97, 22.44, 245 ms | 8.86, 15.65, 21.11, 266 ms |
| Units trained; on the field, mean and most | 20; 9.2, 12 | 14; 5.7, 9 | 58; 22.8, 53 | 55; 20.9, 48 |
| Nodes taken; ground deaths | 2; 23 | 5; 8 | 5; 24 | 5; 25 |

- **The first tick.** The round bakes one region over the whole field on the main thread (§3.3), so
  no tick runs for 8.5–9.3 s at round start. The engine check of the ground alone (seed 6, 513
  samples, `docs/baselines/large-b8fd75d-engine-7.txt`) puts 8.09 s of that in the bake (13,498
  vertices, 20,648 polygons, peak RSS 784 MB); 16 tiles of 128 m took 7.59 s in all and at most
  0.81 s each, and answered all 200 of its seeded paths as the one region did. §6 step 4, tiles on a
  thread at round start, would remove the stall; it is not done here.
- **Re-bakes** run off the main thread, 6.5–7.8 s, against 1.0 s at 240 m: for that long after a
  structure is finished or knocked down, paths do not know of it. 29–39 ms of each is on the tick.
- **The tick.** The 512 m rounds' tick is slower at p95 and p99 (15.7–17.0 and 21.1–22.4 ms, against
  9.3 and 12.3 ms), with 2.3–2.5 times as many units on the field: the strategist trained 55–58
  units, against 20. These runs do not separate the field's size from the unit count. Run 2,
  searching without a limit, had a mean, p95 and p99 no higher than run 1's at 4,096; its longest
  tick was 266 ms against 245.
- **The collider** (engine check): 1,024 shapes, 524,288 triangles, built in 544 ms with the
  meshes, 173 MB of RSS for the ground; rays cost 13.1 µs down and 17.8 µs level, as on the other
  sizes of §3.2. The meshes a client draws are 1,024 chunks; nothing here has a GPU to measure them on.
- **A server in real time** (`map-server`, 120 s, `docs/baselines/large-b8fd75d-canyon512-server.txt`):
  28 of 28 facts on the server, and 21 of 21 on a client that joined and checked the world it built
  from its own copy of the map — the walls, every count, every pad, 1,000 rays down and 1,000 slanted.
  The server's longest frame up to the bake was 9,324 ms; after it the tick held 60 Hz, a mean of
  16.68 ms frame to frame, p99 20.65 ms, the longest 300 ms (`hills`, `le8-f81e7ef-map-server.txt`:
  3,339 ms; 16.67, 20.17 and 66 ms). Re-bakes took 7,783 and 7,284 ms, 32.7 and 39.4 ms of each on
  the tick.
- **The file** of the bundled map is 161,435 B: 2.6 s to send to a client that lacks it, at
  MapTransfer's one 1,024 B chunk a tick. The largest a 513-sample map may be, 561,944 B, is 549
  chunks, 9.15 s (NETCODE.md §12.4, `MapTransferTests`).

### 8.4 Paths and the search limit

The round's paths on the 512 m canyon — the spawn line and 3 m out of the barracks' door, to every
node and to each other, 11 paths — asked of the round's own navigation map once it has synchronised,
at four search limits (run 2; `LevelMapChecks.Paths`):

| Search limit | 512 m canyon: reached | The longest path | The slowest query | `hills`: reached |
|---|---|---|---|---|
| 4,096 polygons, the engine's default | 5 of 11 | 392 m | 5.1 ms | 7 of 7, 260 m |
| 8,192 | 7 of 11 | 499 m | 8.8 ms | 7 of 7 |
| 16,384 | 11 of 11 | 593 m | 7.3 ms | 7 of 7 |
| none | 11 of 11 | 593 m | 6.7 ms | 7 of 7, 0.6 ms the slowest |

At the default 6 of the 11 end short of their target — the spawn line to nodes 1, 2 and 4, the
barracks to nodes 3 and 5, and the barracks to the spawn line — as §3.3 found for long paths at
640 m and 2 km: a unit sent along one stops short. The mesh is 27,385 polygons; a search to
the far side of it passes more than 4,096. On a 513-sample map a unit's, a bot's and the editor's
searches have no limit; on a 241-sample map they keep the default, under which every path of
`hills` is reached. The engine check holds both: 11 of 11 paths reached at a unit's limit on the
canyon, 7 of 7 on `hills`; 53 agents searching without a limit on the canyon, 13 at 4,096 on `hills`.
The real-time server of §8.3 found the same counts at each limit, its slowest queries 6.4–9.1 ms.

### 8.5 The canyon at 512 m

`gdpyr-map canyon <file> --seed N --name TEXT --samples 513` makes the same canyon on the large
field, its network scaled by 256 / 120: the meander and its constraints, the side canyons, the
exits, the buttes, the base at (−166.4, 187.7) and the barracks at (192, −192). The base's pieces
keep their offsets from it. On this field it adds a ramp out every 130 m beyond the two by the basin,
on alternating walls; two nodes more on the plateau, each at least 120 m from every other node, five
in all; and up to 96 cover, at most 44 of them on the canyons' floors — 96 is the most a map may
hold. Without `--samples` it makes the 240 m canyon byte for byte as before (§4.2).

Seeds 1 to 12 (`docs/baselines/large-b8fd75d-generator513.txt`): every one 0 errors and 0 warnings;
112 or 113 objects of which 96 cover; 5 nodes, 4 ramps, 5 side canyons and 13 buttes; 147,581 to
161,435 B; 0.75–1.06 s a process. Of the faces over 40° carved, the furnished map keeps 87.4–92.0 %.

The bundled map is seed 6: `gdpyr-map canyon Maps/canyon.map --seed 6 --name Canyon --samples 513`,
161,435 B, SHA-256 `d4d979684be690f50756e435de85c97c897fb82e015b27c1629ca820e0b92b4e`. 82 strokes
of 9,243 dabs, 4 ramps, 113 objects of which 96 cover (70 placements refused along the way), 5
nodes, 5 side canyons, 13 buttes; 34,560 faces over 40° carved, 30,218 furnished (87.4 %).
`BundledMapTests.TheCanyonIsTheCanyonGeneratorsSeedSix_OnTheLargeField` makes it again byte for
byte; `CanyonGeneratorTests.OnTheLargeField_ItIsTheSameCanyon…` holds its shape (the floor, at
least four side canyons and three ramps, the sites, five nodes 50 m apart or more, pieces beyond
±115 m and within ±250 m, the cover flagged, two thirds of the steep faces kept).

![The canyon on the 512 m field, seed 6: shaded relief, cliffs over 40° in red, objects marked](baselines/large-canyon512-seed6.png)

### 8.6 What is left

- **The first tick's bake**, 8.5–9.3 s with no tick after the map is loaded (§8.3). §6 step 4; the
  work is set out in §9.
- **Re-bakes**, 6.5–7.8 s during which paths ignore a new or fallen structure (§9).
- **The agent API.** Positions are divided by 256 m (`AgentObservation.PositionScaleMeters`), which
  holds ±250 m; the feature planes cover ±128 m (`AgentFeaturePlanes.HalfExtentMeters`), so a body
  outside the middle 256 m of the large field is off the grid. Changing that is a change to the
  observation, and trained policies are retrained (§2.3).
- **The game at that scale**: speeds, ticket rates, the time to cross 500 m on foot. The bot rounds
  above took five nodes and fought; nothing here judges how a round plays.
- **The client's drawing** of 1,024 chunks, which needs a GPU to measure.
- **Other sizes.** A 641-sample field would take the same code with one more size and the costs of
  §3 (14 s for one region); none is allowed.

## 9. Navigation in the background and in parallel: the work

**Status: not started.** What it would take to bake the navigation mesh without stopping the tick,
and to bake and re-bake it in parallel pieces; written for the session that does it. Tracked in
GitHub issue `seankain/gdpyr#182`. Line numbers are those at the commit that added this section.

### 9.1 Where it stands

| What | Where | Cost measured |
|---|---|---|
| The first bake: one region over the whole field, `BakeNavigationMesh(onThread: false)`, on the first server tick | `UnitManager.EnsureStarted` (`Scripts/Rts/UnitManager.cs:409`) → `BakeNavigation` (`:3049`, the bake at `:3082`) | no tick for 8.5–9.3 s at 512 m, 2.0–3.3 s at 240 m (§8.3) |
| Re-bakes: the whole field, `BakeNavigationMesh(onThread: true)`; requests made while one runs folded into the next (`_navigationDirty`) | `UnitManager.ServerNavigation` (`Scripts/Rts/UnitManager.Structures.cs:1117`), called every server tick (`:670`) | 6.5–7.8 s on a worker at 512 m, 1.0 s at 240 m; of it on the tick, where the geometry is parsed, 29–39 ms at 512 m and 8.9 ms at 240 m |
| The map's own structures: put up after the first bake, with `requireNavigation: false` (`:281`), each one `RequestNavigationRebake()` (`:290`) | `PlaceMapStructures` (`:930`) | a map with structures (the canyon has three) re-bakes the whole field once at round start, right after the first bake |
| Readiness: `NavigationReady` (`UnitManager.cs:158`), set once after the first bake and never cleared | units' and bots' paths: `Unit.cs:1315`, `:1333`; `BotPilot.cs:1381`, `:1484`. Placement's mesh checks: `UnitManager.Structures.cs:444`, `UnitManager.Deploy.cs:120`, `UnitManager.Cargo.cs:882`, `UnitManager.Flight.cs:247` | while false, a unit or bot steers straight at its goal and placement skips the mesh; a re-bake swaps the mesh under units still pathing on the old one |
| The editor's deep check: its own region, `BakeNavigationMesh(onThread: false)` | `Scripts/MapEditor/MapEditorRoot.Deep.cs:71` | the editor stops for the bake; not measured on a large map |
| One region per map, found by group `navigation_region` | `Scenes/Maps/MapHost.tscn:31`, the scene maps, `UnitManager._navigationRegion`, `LevelMapChecks.cs:238`, `:315`, `:578`, `LevelChecks.cs:213`, `:599`, `:643`, `UnitStressTest` | — |

Who the first bake stops: a listen server or practice host, whose window stops drawing; a dedicated
server, which runs no tick and polls no connection for that long, at start and after each restart
for a next map (`MapTransferService.LeaveForNextMap`, `Scripts/Net/MapTransferService.cs:799`, exits
the process); the editor's Test process. The synchronous bake is deliberate (the comment on
`BakeNavigation`): "a unit that spawns into a half-baked map paths through a wall". Any change has
to keep that promise by another means.

### 9.2 What is measured to build on

- **Tiles join and answer as one region.** `LargeMapChecks.Tiles` (`tools/EngineChecks/LargeMapChecks.cs:221`)
  bakes 128 m tiles as regions of one navigation map, each from the terrain chunks it reaches
  (`Add`, `:418`, from `TerrainNode.ChunkFaces`) with a 2 m border: `NavigationMesh.BorderSize` 2 m
  and `FilterBakingAabb` the tile grown by 2 m (`Configured`, `:434`). At 512 m: 16 tiles, 7.59 s in
  all, the slowest 0.81 s; all 200 seeded paths answered as by one region, at 4,096 polygons and
  without a limit (`docs/baselines/large-b8fd75d-engine-7.txt`). The same at 240 m and 640 m, and
  256 tiles at 2 km (§3.3).
- **The map's sync follows the mesh's size, not the tile count**: at 512 m 107 ms for one region,
  394 ms for 16 tiles; at 2 km 29–30 s an iteration either way (§3.3). Tiles do not make that
  cheaper.
- **Not measured: tiles baked at the same time.** The check bakes them one after another with
  `NavigationServer3D.BakeFromSourceGeometryData`. 7.59 s over four cores is 1.9 s at best, by
  arithmetic.
- **Not measured: source geometry from the map's data beyond the terrain.** The check bakes the
  ground alone; the round's mesh also has the map's objects, the perimeter, bridges and structures
  (17,590 vertices against the bare ground's 13,498 at 512 m).

The engine's calls this needs are all in `GodotSharp` 4.6: `NavigationServer3D.ParseSourceGeometryData`
(reads the scene tree: main thread only), `BakeFromSourceGeometryDataAsync` (a worker),
`IsBakingNavigationMesh`, `MapGetIterationId`, `RegionGetIterationId`, `MapGetUseAsyncIterations`,
`RegionCreate` and `RegionSetNavigationMesh`; `NavigationMeshSourceGeometryData3D.AddFaces`,
`AppendArrays` and `Merge`.

### 9.3 The work, in order

Each step can be checked before the next.

**A. The first bake on a worker, behind a gate.** Removes the stall; the wait remains.

1. `BakeNavigation` bakes with `onThread: true`. `NavigationReady` turns true in `BakeFinished`, and
   only once the navigation map's iteration includes the new mesh (`MapGetIterationId` past the
   iteration at the swap). `LevelMapChecks` waits for the map's first iteration before its path
   facts (`LevelMapChecks.cs:309`).
2. A gate for what must not run without a mesh. Recommended: the round stays in warmup until
   `NavigationReady` (`CombatManager.ServerRound`, `Scripts/Match/CombatManager.cs:2021`), and
   barracks deploy no unit and ground bots do not move until then. To find out first: what the
   strategist and the bots do during warmup today. The straight-line fallback stays for a bake that
   yields nothing.
3. The map's structures put up before the bake, which they do not need (`requireNavigation: false`),
   so that the first bake includes them and the round no longer starts with a second whole-field
   bake. A structure's body is in group `navmesh` from the start (`Structure.cs:463`) and the bake
   reads it once it is on the world layer; the map's are placed finished (`PlaceFinished`), so
   placing them before the parse is enough. Between rounds,
   `ClearStructures` and `PlaceMapStructures` put the same ones back; a re-bake is needed only if
   other structures stood.
4. Checks. `LevelMapChecks`: "the longest frame up to the first tick's bake" becomes a fact with a
   bound (100 ms, say) on every map; the path facts hold once ready; a new fact that no unit was
   deployed and no bot moved before `NavigationReady`. Measured: load to ready, at 240 m and 512 m.

**B. Tiles on data maps.** Shortens the wait and the re-bakes; scene maps keep their one region.

1. Regions: N × N tiles of 128 m (4 on the 240 m field, 16 on the 512 m one), each with its own
   `NavigationMesh` from `ConfigureBake` plus `FilterBakingAabb` (the tile grown by the border) and
   `BorderSize`, as `LargeMapChecks.Configured` does. Either nodes made by `LevelBuilder` in group
   `navigation_region`, or regions `UnitManager` owns through `NavigationServer3D.RegionCreate`.
2. Source geometry per tile, built off the main thread. The terrain from `TerrainNode.ChunkFaces`,
   which is data from the `HeightField` and safe on any thread; cached per chunk for the map's life,
   since the ground does not change in a round. Everything else the bake reads — on a data map the
   children of `Geometry` (group `navmesh`, parsed with its children, `MapHost.tscn:29`): the map's
   objects, the perimeter and bridges; and structures and ladders, which join the group themselves
   (`Structure.cs:463`, `Ladder.cs:147`) — parsed on the main thread with `ParseSourceGeometryData`,
   with the terrain taken out of what it parses (it is a child of `Geometry` now), and split by tile
   in C#. That parse reads boxes, not the ground's 524,288 triangles. One source per tile, so that
   no source is read by two bakes at once.
3. Each tile baked with `BakeFromSourceGeometryDataAsync`; at most one bake of a tile in flight
   (`IsBakingNavigationMesh`); a request for a tile while it bakes folded into its next, the rule
   `_navigationDirty` keeps now, per tile.
4. A re-bake takes only the tiles a structure's footprint touches, grown by the agent's radius and
   the border: one to four tiles at 128 m for a 3.6 m pillbox, against the whole field now. The
   footprint-to-tiles function belongs in `Scripts/Sim` and in `Tests/`, with no engine.
5. Readiness: every tile baked and the map synced. After that a tile's re-bake swaps that tile only;
   units keep pathing on the old tile until then, as they do on the old mesh now.
6. Everything that assumes one region (§9.1's last row) changed to take several: the
   polygon count and "1 region(s)" facts, `TheBedIsLeftOut`, the path probe's map,
   `LevelChecks`' bake and re-bake checks.
7. Settings to read before measuring: how much of the worker pool the bakes may take beside physics
   and the tick on a four-core server (the project settings under `navigation/baking/thread_model`),
   and `navigation/3d/default_edge_connection_margin` against the border, so that tiles join (they
   did in the engine check with the defaults).
8. Checks: per tile non-empty; the 200-pair comparison of `LargeMapChecks` run on the round's own
   tiled mesh against one region baked from the same source; a structure re-bakes the tiles the
   function names and no other. Measured: load to ready, and a structure's re-bake, at 240 m and
   512 m.

**C. The editor's deep check on the same code**, without freezing the editor, and on the same
tiles, so that its answer stays the round's (`ConfigureBake`: "the map editor's deep check (LE5),
which must bake the same mesh").

### 9.4 What must not change

- One set of bake settings for the round and the editor: `ConfigureBake` (`UnitManager.cs:3097`).
- The fallback: a unit or a bot with no mesh steers straight at its goal.
- Units keep pathing on the old mesh while a new one bakes.
- Clients: units are simulated on the server only; clients and demos receive snapshots, so when a
  bake finishes changes nothing on a client. Re-bakes already finish at a time that depends on the
  machine. The engine scenarios with structures (`Tests/Scenarios/builder_fortifies.json` and the
  others of NETCODE.md §10.5, run by `scripts/playtest.sh`) are to be run again after B.

### 9.5 What to expect

At 512 m, by the measurements of §9.2, not yet by a run of the change: after A, no frame near the
current 8.5–9.3 s, and the round waits about that long in warmup instead; after B, the wait is the
tiles baked in parallel (1.9 s at best on four cores, by arithmetic) plus the sync (0.39 s for 16
tiles), and a structure's re-bake one to four tiles of at most 0.81 s each, against 6.5–7.8 s now.
At 2 km tiles are necessary (one region is refused, §3.3) but not sufficient: the sync's 30 s an
iteration remains.
