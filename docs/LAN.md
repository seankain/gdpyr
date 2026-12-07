# gdpyr — LAN hosting with a dev build

One room, one checkout per machine, no export and no cloud. [`DEPLOYMENT.md`](DEPLOYMENT.md) is the
other end of the same problem — an exported dedicated server on a box with a public address, which
is what every milestone is verified against. This page is the short path: an evening of play, or a
two-machine check of something you can watch happen, entirely out of `godot --path .`.

Know what a LAN costs you before you trust it: sub-millisecond RTT hides every bug that latency
causes. Playing on one is fine; *verifying* netcode on one is not, and §6 says what to do instead.

---

## 1. What "a dev build" is here

The repository ships one export preset — `Linux Server` in `export_presets.cfg`, `runnable=false`,
dedicated-server. **There is no client preset**, so every machine that plays runs the project from a
checkout. That is the dev build: a Godot 4.6 .NET editor binary pointed at `--path .`.

Per machine:

| | |
|---|---|
| Godot | 4.6, the .NET build (the plain build cannot run C#) |
| .NET SDK | 8.0 — the project targets `net8.0` |
| Source | the checkout, at the **same commit** as everyone else (§5) |

```bash
git rev-parse --short HEAD            # everyone reads the same thing (§5)
dotnet build Gdpyr.csproj             # needs no Godot install
godot --headless --path . --import    # fresh checkout only: no .godot/ import cache yet
```

The editor builds the assembly when you press F5; launching from the command line does not, so a
stale or missing build is a stale or missing build. `scripts/export-server.sh` runs the same
`--import` first, for the same reason.

Godot consumes its own arguments first, so every game flag goes after a bare `--`. The project
renders on GL Compatibility, which is why a modest laptop is a usable seat.

---

## 2. Pick a host

| Host | Command | Notes |
|---|---|---|
| Dedicated, headless | `godot --headless --path . -- --server 7777` | A spare machine, or a second process on someone's. No local player. The fair option. |
| Listen | `godot --path . -- --listen 7777` | Authority plus a local player. One machine fewer, two asymmetries below. |

Two things about `--listen` are worth knowing before you pick it:

- **The host owes itself no lag compensation.** `NetworkManager.LagCompensationTicks` returns 0 for
  the listen host's own character; its input never crosses a jitter buffer and it never mispredicts,
  because there is nothing to predict ([`NETCODE.md`](NETCODE.md) §3, §4.3). Host advantage here is
  the design, not a rumour.
- **The host's process is not framerate-capped.** `Bootstrap` sets `Engine.MaxFps = 60` only for
  `LaunchMode.Server`. A listen host renders as fast as the GPU allows and the authority shares that
  CPU with it.

Running the authority as its own headless process removes both, even when it runs on the same
machine as a player and the client dials `127.0.0.1`. It costs one process.

---

## 3. Host it

```bash
dotnet build Gdpyr.csproj
godot --headless --path . -- --server 7777 --bots 6:1
```

The listener is already reachable from the room: `TransportFactory.CreateServer` leaves ENet's bind
address at its wildcard default and nothing in the project calls `SetBindIp`. There is no
"bind to the LAN" flag and none is needed — what stands between the room and the host is the host's
firewall.

### 3.1 The host's address

```bash
ip -4 -brief addr           # Linux
ipconfig getifaddr en0      # macOS (the interface that carries the LAN)
ipconfig                    # Windows -> IPv4 Address
```

Take the private address on the interface that carries the LAN — `192.168.x.x`, `10.x.x.x`, or
`172.16–31.x.x`. Machines with Docker, WSL or a VM bridge have several; the one on the same /24 as
your friends' machines is the one to hand out.

### 3.2 Firewall

One inbound rule, UDP only. ENet has no TCP channel to open.

```bash
sudo ufw allow from 192.168.0.0/16 to any port 7777 proto udp    # Ubuntu
sudo firewall-cmd --add-port=7777/udp                            # Fedora (--permanent + --reload to keep)
```

```powershell
New-NetFirewallRule -DisplayName "gdpyr" -Direction Inbound `
  -Protocol UDP -LocalPort 7777 -Profile Private -Action Allow
```

On Windows the first bind normally raises the Defender prompt — but a prompt dismissed once leaves a
*block* rule behind and never asks again, so check the inbound rules rather than waiting for it. On
macOS, allow the Godot binary in System Settings → Network → Firewall → Options.

Two hosts on one LAN want two ports: `--server 7777` and `--server 7778`, one rule each.

### 3.3 Seats, caps and bots

| Limit | Value | Where |
|---|---|---|
| Simultaneous clients | 16 | `TransportFactory.MaxClients` |
| Roster slots in a snapshot (people **and** bots) | 16 | `SnapshotCodec.MaxPlayers` |
| Strategists at once | 2, or 1 if the host panel says so (§3.4) | `TeamService.StrategistCap`, at most `TeamService.MaxStrategists` |
| The round the design is scoped to | 6v2 | [`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) |

The strategist cap is the only one enforced against people: a third `F2` lands on the ground
(`TeamService.Assign`), it does not error. Nothing caps the ground force below the transport's 16.

Bots default to 6 ground and 1 strategist from `Match/default_gamemode.tres`, and the flags override
what they name and nothing else:

| Flag | Ground target | Strategist target |
|---|---|---|
| *(none)* | 6 | 1 |
| `--bots 8` | 8 | 1 (game mode) |
| `--bots 6:2` | 6 | 2 |
| `--bots 0` | 0 | 1 (game mode) |
| `--no-bots` | 0 | 0 |

`--no-bots` is the one that means "nobody but us"; `--bots 0` leaves the strategist bot in its chair.
Either way bots only hold seats nobody wants and get up when a person takes one
(`BotFillPolicy.Plan`), and an empty server runs none at all — a host with nobody connected is
supposed to look idle.

A host started from the main menu sets both numbers in its panel instead (§3.4), and those win over
`--bots`.

Latecomers need no lobby: a peer that connects mid-round is spawned and sent the existing roster
(`PlayerManager.OnPeerJoined`), asked which side it wants, and walks in once it has answered.

Nobody is put on the field before they have picked a side — on joining, and again at the start of
every round (`TeamService.RequireChoice`). Somebody who leaves the panel open is simply not playing:
they hold their ground-force slot in the roster and no bot backfills it, which is the behaviour a
connected player has always had. The round itself does not wait for the last answer, only the
first — with bots on, that is the tick they join.

### 3.4 Hosting from the menu

**Host…** in the main menu opens a panel in place of the server list. **Start** binds UDP 7777 and
opens the round on what it says; **Back** or Escape returns to the list. (`--listen <port>` hosts on
another port, but it skips the menu and so the panel.)

| Setting | Range | Starts at | What it sets |
|---|---|---|---|
| Map | `MapCatalog.All`, then one's own maps from the editor that play | Greybox (`Scenes/Test.tscn`) | the map the host and every client load |
| Round length | 1–60 min | 20 | `GameModeDefinition.RoundDurationMinutes` |
| Ground force tickets | 1–999 | 50 | `GameModeDefinition.GroundForceTickets`: the respawns the ground force shares |
| Ground force team size | 1–14 | 6 | ground-force players filled to, humans included |
| Strategist team size | 1–2 | 1 | strategists filled to, humans included, and the most there may be at once |

The starting values are `Match/default_gamemode.tres`'s, with `--bots` over the team sizes where it
gave any, so a host who changes nothing gets the round `--listen` would have had — except that the
strategist team size is also the strategist cap, so leaving it at 1 seats one strategist where
`--listen` seats two. The ranges are `HostSettings`' and a typed number is pulled into them; 14 is
the roster's 16 slots less two strategists.

A team size is a seat count, filled the way `--bots <ground>:<strategists>` fills one (§3.3):
computer players take the seats nobody is in and get up when a person wants one. The strategist team
size is enforced against people too — a request for a full chair lands on the ground, as a third
`F2` always has. The ground force has no such ceiling; a person is never turned away from it.

The settings live for the process: they are put over a copy of the game mode before the map loads
(`CombatManager.ApplyHostSettings`), so every round of the session is played on them. Nothing on the
command line sets them, and a `--server` or `--listen` launch plays the game mode's numbers and the
default map as before.

**Clients load the host's map.** The server names its map to every peer the moment it connects,
ahead of the roster (`NetworkManager.ServerMap`): its catalog id; for a data map its SHA-256, its
file's length and its name as well; and 16 random bytes for the connection, which only an upload to
a dedicated server uses ([`LEVEL_EDITOR.md`](LEVEL_EDITOR.md) §6.10). A client — from the menu or
from `--client` — loads that map rather than its own default.

- **A scene map** is found by its id in the client's catalog. An id the client's build does not
  have is refused rather than guessed at: the menu says which map and drops the link, a `--client`
  launch logs it and exits 1.
- **A data map** is found by its hash: in the build, then the cache, then one's own maps, each read
  again, hashed and validated. One the client has not got it **fetches from the host** over the
  same connection, before it is put on the field: the menu's line reads `fetching 'ridge' 47 / 114`,
  a chunk of 1,024 B a tick: 27 chunks and 0.45 s for a 27 KB map. It is hashed, read and
  validated, kept as `user://maps/cache/<sha-256>.map` for the next time, and played. A fetch that
  stalls for 10 s, a stream that does not hash to what the host named, and a map this build's
  validator refuses — a prefab id it has not got — are refused, the menu saying why, and the link
  dropped; `--client` logs it and exits 1. While a client fetches it is connected and held off the
  field, as anybody who has not picked a side is.

A server that names no map within five seconds is refused too — it is a server from before this
panel. Either way, both machines want the same commit (§5): a fetched map is data, but what its
prefab ids are is the build's.

A scene map is one entry in `Scripts/Core/MapCatalog.cs`: an id, a name, a scene and a line of
description. The scene inherits `Scenes/Maps/MapBase.tscn`, which holds what a round needs —
`player_spawn` markers, a barracks, a resource node, a weapon locker, a navigation region — and the
id must never change once a build with it is out, because it is what a client is told. A data map
is a file made in the game's map editor and needs no entry: one of one's own that the validator
passes is listed after the catalog's, as `Name — name, yours`. The full list of requirements, and
how to check a map against them, is [`MAPS.md`](MAPS.md); a data map is its §6.

---

## 4. Join from the other machines

The short way, and the one to hand to whoever is not reading this page:

```bash
dotnet build Gdpyr.csproj
godot --path .            # the main menu; the host is in the list
```

The main menu lists what is on this network, with each row's name, address, roster and round state.
Pick one and press **Join**, or double-click it. Nothing has to be typed and nobody has to be told
an IP.

### 4.1 How the list is filled

Each server opens a second, tiny UDP socket beside the game's and answers one datagram with one
datagram (`Scripts/Net/ServerAdvertiser.cs`). A menu broadcasts a query every 2.5 s; a row that
stops answering ages out after six.

| | |
|---|---|
| Discovery ports | UDP **7780–7783** — a server takes the first free one |
| Query | broadcast to `255.255.255.255` and to `127.0.0.1`, on all four |
| Reply | name, game port, players, bots, round phase, clock — 47 bytes at most |
| Reach | the broadcast domain. One subnet, one Wi-Fi, one switch |

The address in a row is the one the reply arrived *from*, never one the host claimed: a machine with
Docker, WSL or a VM bridge has several and does not know which of them you can reach, and this one
demonstrably works. A host on the same machine as the menu shows up twice — once on `127.0.0.1` and
once on its LAN address — because both are true and both connect.

Two flags change what a host looks like:

| Flag | Effect |
|---|---|
| `--name <text>` | what the row says, instead of the machine's hostname |
| `--no-advertise` | answer nothing; the server is unlisted and the address still works |

**Discovery is a convenience, not the transport.** A host that cannot open a discovery port logs a
warning and plays on; the game's own bind failing is still fatal (§7). Nothing about a round depends
on it, and it is not matchmaking: a broadcast does not leave the subnet, so a server on EC2 or at
the other end of Tailscale is typed into the address box and always will be
([`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) §5).

### 4.2 The long way, which still works

```bash
godot --path . -- --client 192.168.1.20         # port defaults to 7777
godot --path . -- --client 192.168.1.20:7778    # or name one
```

A command line that names a mode skips the menu entirely, which is what keeps the headless server,
the playtest harness and the training runs on the path they have always been on. The menu's address
box takes exactly what `--client` does, parsed by the same function.

A hostname works wherever the machine can resolve it (`hostbox.local` on a network with mDNS); an IP
removes the question. Don't make people type either one twice — drop a wrapper next to the checkout:

```bash
#!/usr/bin/env bash
# play.sh — join the host, from this checkout
cd "$(dirname "$0")" || exit 1
dotnet build Gdpyr.csproj || exit 1
exec "${GODOT4:-godot}" --path . -- --client "${1:-192.168.1.20}"
```

`.vscode/launch.json` already carries **Launch (Listen Server)**, **Launch (Headless Server)** and
**Launch (Client -> localhost)**, all of which run `$GODOT4` after the `build` task; copying the
client one and changing the address is the editor-side equivalent.

The round opens by asking which side you want, and holds you off the field until you answer; `F1`
ground and `F2` strategist are the same answer and keep working afterwards. `` ` `` is the net HUD,
`Esc` pause and quit. The rest of the controls are in the README.

### 4.3 Back to the menu

`Esc` opens the pause menu: **Resume**, **Loadout**, **Quit to main menu** and **Quit to desktop**.
Quit to main menu leaves the round and brings up the main menu in the same process:

| Who leaves | What happens |
|---|---|
| A client | It disconnects at once; the host frees its seat on the next frame rather than when the link times out. The menu lists the servers again. |
| A listen host | The round ends for everybody. The port is closed and each client is told at once; a client that was dropped stays on its map until it quits too. |
| Practice offline, or the strategist's chair | The round ends. |

The menu that comes up is the one a launch with no flags gets, whatever the command line said:
`--listen`, `--client`, `--practice`, `--spectate`, `--playdemo`, `--record`, `--map`, `--edit`,
`--map-upload-token` and the `--agent-*` flags are forgotten, so nothing reopens a port, dials a
server or starts a round on its own. What describes a
round rather than a way into one is kept for the host panel — the bots (`--bots`, `--no-bots`,
`--bot-ai`, `--bot-kits`), `--unit-autonomy`, `--unit-pacing`, `--name`, `--no-advertise`,
`--ai-debug` — and so is the port a `--listen` or `--server` launch named; any other launch falls
back to 7777. `Bootstrap.Options` prints the result as `[boot] back to the menu: …`.

A round is not a scene. The map is one, but the roster, the clock, the prediction ledger, the round,
the economy, the units, the guns and the crew vehicles are held by the six round autoloads, which
outlast every scene change. So `Scripts/Core/RoundExit.cs` does not reset them field by field: it
closes the link, unloads the map, frees each of them and builds a new node of the same class in the
same place under the root, in the order the engine built the first ones. The next round starts from
the state a new process starts from. Which autoloads are the round's and which are the process's is
`Scripts/Core/Autoloads.cs`; an autoload added to `project.godot` without being put in one of its
two lists fails `Tests/MenuReturnTests.cs`.

Spectating (**Watch the bots**, `--spectate`) and demo playback have no pause menu and leave as they
always have, by quitting. A dedicated server has no menu to return to.

`scripts/menu-return-checks.sh` runs the whole path in the engine: Practice offline, Quit to main
menu and a second round on fresh managers, in a window; a listen host and its client, headless, each
leaving for the menu and finding the other again from it.

---

## 5. One commit, every machine

**Nothing checks that the two ends were built from the same source.** There is no version in the
handshake, and `SimConfig` is explicit about why that matters: *"Server and clients must be built
from the same values. Every one of these is a protocol constant, not a tuning knob: changing one
changes the meaning of the bytes on the wire or of a recorded tick index."*

So a mismatched client connects — successfully — and then disagrees. What that looks like:

- mispredictions per second that are not zero while walking in a straight line, and a mean
  prediction error that climbs past the healthy couple of centimetres ([`DEPLOYMENT.md`](DEPLOYMENT.md) §4)
- shots that land on nothing, units drawn where they are not, a round that ends on one screen only
- a decode that throws outright, if a codec's layout moved

`git rev-parse --short HEAD` on every machine before the first round, and `dotnet build` after every
pull. It is thirty seconds against an evening of blaming the Wi-Fi.

A data map the host made in the editor is the one thing that does not need the same checkout: a
client fetches it (§3.4). It still names its pieces by the build's prefab catalog, which is
append-only, so a client a few commits behind refuses a map that uses a prefab it has not got, and
says so, rather than building something else.

---

## 6. Verify the link

The host logs, and on a dev build the boot line always says `dedicated server: False` — that tag
comes from the export preset, not from `--server`:

```
[boot] gdpyr Server on port 7777 | bots 6 ground, 1 strategist | tick 60 Hz | dedicated server: False
[net] listening on UDP 7777 (Server)
[net] peer 1234567890 connected (1 total)
[net] tick 1800 | peers 3 | in 9.2 KB/s | out 22.1 KB/s
```

The heartbeat is one line every five seconds, and a client prints its own version of it — RTT, clock
lead, buffer depth, mispredictions per second — which is worth having on screen when the client is
the machine you are debugging from.

If the host says it is listening and a client still cannot reach it:

```bash
ss -ulnp | grep 7777                     # bound, and by whom?
sudo tcpdump -i any -n udp port 7777     # do the client's packets arrive at all?
```

`tcpdump` is decisive here exactly as it is on EC2: packets arriving while the game fails is a game
problem; packets not arriving is the firewall, the address, or client isolation on the access point.

### Reading the HUD on a LAN

`` ` `` opens the debug panel ([`NETCODE.md`](NETCODE.md) §8). Healthy, wired:

| Number | Expect |
|---|---|
| RTT | ~1 ms or below |
| Input buffer depth | 2–4, steady |
| Clock nudges / resyncs | rare / none |
| Mean prediction error | under 2 cm |
| Mispredictions/s | ~0 while walking straight |

Wi-Fi shows up as jitter rather than as latency: buffer depth wandering, nudges that never settle.
Fine for playing, misleading for measuring.

### A LAN hides the bugs the game ships into

At sub-millisecond RTT the lag-compensation rewind rounds to zero ticks, interpolation always has
two snapshots to work with, and the jitter buffer never has to defend itself. Nothing latency-shaped
can reproduce. When the point is netcode rather than an evening of play, shape the client's link and
watch the same HUD: [`DEPLOYMENT.md`](DEPLOYMENT.md) §4 has the `tc netem` lines (40 ms delay with
10 ms jitter ≈ an 80 ms broadband round trip), and Clumsy does the job on Windows.

---

## 7. When it does not come up

| Symptom | Cause | Fix |
|---|---|---|
| The host is running but its row never appears | discovery is blocked, or the machines are not on one broadcast domain | open UDP 7780–7783 the way §3.2 opens 7777, check for client isolation on the AP, and join by address meanwhile |
| `[net] ... will not appear in anybody's browser` on the host | all four discovery ports are taken — usually a fifth server, or a previous run | `ss -ulnp \| grep 778`, kill it; the game is unaffected |
| A row for a server that is no longer there | it has up to six seconds to age out | wait, or press Refresh |
| `gdpyr: unrecognized argument '…'` then the usage block, exit 1 | a typo, or a game flag Godot already ate | every game flag goes after a bare `--` |
| Godot's own "unknown command line argument" | the flag landed before the `--` | same |
| `[net] could not listen on UDP 7777: …`, exit 1 | port already bound — usually a previous run | `ss -ulnp \| grep 7777`, kill it or pick another port |
| `[net] connection failed: no answer from the server.` | firewall, wrong address, host not running, or the client is on another subnet / a guest SSID with client isolation | §3.2, then `tcpdump` on the host |
| `[net] could not open a socket to …` on the client | the client's own socket never opened; the process **continues offline** (`NetworkManager.StartClient` resets `Mode`) | read the log before wondering why the map is empty |
| Connected, but nothing else is on the map | the host was started `--no-bots` and you are first | wait for people, or restart the host with bots (§3.3) |
| Everything connects and then disagrees | mismatched builds | §5 |
| `--agent-api … is not loopback and has no --agent-token` | refusing to expose the agent channel | §8 |

Both halves on one machine, which is also the smallest possible repro for anything netcode-shaped:

```bash
godot --headless --path . -- --server 7777 &
godot --path . -- --client 127.0.0.1
```

---

## 8. The agent channel stays off

`--agent-api` is not part of a LAN party. The socket can spawn players, issue orders and reset
rounds, so it binds `127.0.0.1` by default and a non-loopback bind without `--agent-token` is a
fatal start-up error, not a warning ([`AGENT_API.md`](AGENT_API.md) §4.1). "The LAN" is also
whatever else is on the Wi-Fi.

If a harness genuinely has to drive the host from another machine, in order of preference:

1. Run it on the host and leave the channel on loopback.
2. Forward it: `ssh -L 7900:127.0.0.1:7900 host` — no bind change, no firewall rule.
3. Bind it wide and defend it, which is two decisions and not one:

```bash
godot --headless --path . -- --server 7777 \
  --agent-api 0.0.0.0:7900 --agent-token "$GDPYR_AGENT_TOKEN"
```

...plus an inbound TCP rule for 7900 scoped to that one machine's address.

Note that stepped mode — the one training and deterministic runs use — **refuses to engage while any
non-agent peer is connected** ([`AGENT_API.md`](AGENT_API.md) §5.2). The server people are playing
on is not the server a training run steps, and it says so rather than quietly ruining the round.

---

## 9. When a LAN stops being enough

- **People stop being in the same building** → [`DEPLOYMENT.md`](DEPLOYMENT.md): the same build,
  exported once, on a box with a public address. No player needs port forwarding; the clients dial
  out.
- **You want the numbers to mean something** → also `DEPLOYMENT.md`. Latency, jitter and loss bugs
  do not reproduce on a switch.
- **Handing out an IP gets old** → on one network it already has: §4's browser fills the list by
  broadcast. Off it, Steam lobbies and the Steam Datagram Relay are M9, and the transport sits
  behind `Scripts/Net/TransportFactory.cs` for that reason.
- **People want a rematch without the menu** → Quit to main menu (§4.3) is the way back to the menu
  today, and the host's Start the way into the next round. A rematch button would put the round's
  autoloads back the same way without unloading the map, and keep the link open while it does.
