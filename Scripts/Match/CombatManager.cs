using System;
using System.Collections.Generic;
using Gdpyr.Characters;
using Gdpyr.Core;
using Gdpyr.Effects;
using Gdpyr.Fps;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.Match;

/// <summary>
/// Fourth autoload: weapons, projectiles, damage, death and the round.
///
/// The server is the only authority here. It runs every player's weapon over the
/// inputs it received, puts the resulting projectiles in the air, steps them,
/// decides what they hit, and charges the ground force a ticket for each death.
/// Clients run the same weapon function on their own input so a tracer and an ammo
/// count appear on the tick the trigger was pulled (docs/NETCODE.md §4.3), and
/// otherwise do as they are told.
///
/// Like <see cref="NetworkManager"/>, it never ticks itself: <see cref="PlayerManager"/>
/// drives it, so the order of "simulate the character", "fire its weapon" and
/// "step the projectiles" is written down rather than inherited from the autoload
/// list.
/// </summary>
public partial class CombatManager : Node
{
	public static CombatManager Instance { get; private set; }

	private const string GameModePath = "res://Match/default_gamemode.tres";

	/// <summary>
	/// Marks a client's own predicted tracer. Server ids start at 1 and count up, so
	/// the high bit is free and the two spaces cannot collide.
	/// </summary>
	private const uint PredictedIdBit = 0x8000_0000u;

	/// <summary>
	/// How far a predicted tracer's spawn tick may be from the authoritative one and
	/// still be the same shot. A client's input clock runs ahead of the server's by
	/// its latency, and the two estimates of "now" are never exactly equal.
	/// </summary>
	private const int PredictionMatchWindowTicks = 8;

	/// <summary>
	/// How long a predicted tracer waits to be confirmed before it is dropped. Two
	/// seconds is far longer than any playable round trip.
	/// </summary>
	private const int PredictionExpiryTicks = SimConfig.TickRate * 2;

	/// <summary>Messages arriving on the idle frame wait for the physics step, as snapshots do.</summary>
	private const int MaxPendingMessages = 64;

	/// <summary>Bytes counted for the match-state RPC, for the bandwidth HUD.</summary>
	private const int MatchStateBytes = 22;

	/// <summary>Bytes counted for one resource node's state RPC.</summary>
	private const int NodeStateBytes = 8;

	/// <summary>
	/// How far back along its flight a grenade that struck something is put before it
	/// drops to the floor (<see cref="Settle"/>): off the face of a wall, and above the
	/// top of one it landed on.
	/// </summary>
	private const float SettleBackoffMeters = 0.1f;

	/// <summary>How far below that a grenade looks for a floor to come to rest on.</summary>
	private const float SettleDropMeters = 40f;

	/// <summary>A grenade at rest sits this far above the floor it found, so it is drawn on it rather than in it.</summary>
	private const float SettleLiftMeters = 0.06f;

	private readonly Dictionary<int, PlayerCombat> _players = new();
	private readonly List<PlayerCombat> _ordered = new();
	private readonly List<byte[]> _pendingSpawns = new();
	private readonly List<byte[]> _pendingHits = new();

	/// <summary>Client-side: tracers fired locally and not yet matched to the server's account of them.</summary>
	private readonly List<(uint Id, uint Tick, Vector3 Direction)> _predicted = new();

	/// <summary>
	/// Client-side: which weapon each explosive round seen fired came from, so that its
	/// hit message — which names it by id alone — is drawn as the explosion it was
	/// (docs/EFFECTS.md §2.1).
	/// </summary>
	private readonly RecentRounds _explosiveRounds = new();

	/// <summary>A hit whose round this peer cannot name: drawn as <see cref="Explosions.Unidentified"/> if it went off.</summary>
	private const byte UnknownRound = byte.MaxValue;

	/// <summary>A vehicle destroyed with somebody aboard, and by what (docs/VEHICLES.md §5.5).</summary>
	private struct Wreck
	{
		public ushort VehicleId;
		public int AttackerOwnerId;
		public byte Weapon;
		public float HeightAboveGround;
	}

	/// <summary>The vehicles destroyed this tick with anybody aboard, for <see cref="ResolveWrecks"/>. Pre-sized.</summary>
	private readonly Wreck[] _wrecks = new Wreck[SimConfig.MaxUnits];
	private int _wreckCount;

	/// <summary>A crew vehicle destroyed this tick, and by what (docs/GROUND_VEHICLES.md GV-D12).</summary>
	private struct CrewWreck
	{
		public int Slot;
		public int AttackerOwnerId;
		public byte Weapon;
		public bool KillsAll;
		public Vector3 At;
	}

	/// <summary>The crew vehicles destroyed this tick, for <see cref="ResolveCrewWrecks"/>. Pre-sized.</summary>
	private readonly CrewWreck[] _crewWrecks = new CrewWreck[SimConfig.MaxCrewVehicles];
	private int _crewWreckCount;
	private readonly int[] _ejectedPeers = new int[CrewLayout.MaxSeats];
	private readonly bool[] _ejectedPlaced = new bool[CrewLayout.MaxSeats];

	/// <summary>
	/// Client: a predicted round adopted by the server's spawn of it — the server's id, the
	/// origin this client's tracer left from and the one the server's round did. What an
	/// engine check compares a seated shooter's two origins by (docs/GROUND_VEHICLES.md
	/// §12, GV4); nothing in the game listens.
	/// </summary>
	public event Action<uint, uint, Vector3, Vector3> PredictionAdopted;

	/// <summary>
	/// Client: the same adoption, by direction — the server's id, the tick this client predicted
	/// the shot on, the direction it put it in and the one the server's round left in. What an
	/// engine check measures the kick's agreement by (docs/LOADOUT_V2.md §6.2, #122): the two
	/// differ only where the server's weapon state and this client's have; nothing in the game listens.
	/// </summary>
	public event Action<uint, uint, Vector3, Vector3> PredictionDirections;

	/// <summary>
	/// Server: every hit it publishes and the round's weapon — where a round stopped. What an
	/// engine check reads a burst's impacts off (docs/LOADOUT_V2.md §4.5, #122); nothing in the
	/// game listens.
	/// </summary>
	public event Action<ProjectileHit, byte> HitPublished;

	/// <summary>
	/// Server: a round fired from a crew vehicle's seat — the round's id, its shooter, the
	/// tick it was fired on and the view tick its origin was taken from (§5.6). For the
	/// same engine check; nothing in the game listens.
	/// </summary>
	public event Action<uint, int, uint, float> SeatedRoundFired;

	private ProjectileSim _projectiles;
	private GameModeDefinition _gameMode;
	private ProjectileView _view;
	private ExplosionEffects _explosions;
	private DroneView _droneView;
	private CombatHud _hud;
	private TeamSelect _teamSelect;
	private RoleSelect _roleSelect;
	private Scoreboard _scoreboard;
	private StrategistController _strategist;

	private uint[] _replicatedNodeVersions = Array.Empty<uint>();

	/// <summary>The end-of-round table, on every peer. Empty until a round ends.</summary>
	private readonly ScoreEntry[] _scores = new ScoreEntry[ScoreboardCodec.MaxEntries];

	private RoundSummary _summary;
	private int _scoreCount;

	private uint _nextPredictedId = 1;
	private uint _replicatedMatchVersion;
	private uint _replicatedPointsVersion;
	private bool _economyStarted;
	private uint _intermissionEndTick;
	private bool _intermissionArmed;

	/// <summary>The round. Server-authoritative; clients hold a replicated copy.</summary>
	public MatchState Match { get; } = new();

	/// <summary>
	/// Who is on which side. Server-side: a client learns its own team from the
	/// snapshot's flag byte and everyone else's the same way
	/// (docs/NETCODE.md §7), so this dictionary is only ever consulted here.
	/// </summary>
	public TeamService Teams { get; } = new();

	/// <summary>
	/// What the strategist is allowed to know (docs/IMPLEMENTATION_PLAN.md §M4).
	/// Server-side: it decides which records go in which peer's snapshot. A client
	/// holds one too but never recomputes it — on a listen host the local
	/// strategist reads it to draw its own fog, which is a curtain rather than a
	/// filter (docs/NETCODE.md §6.2).
	/// </summary>
	public VisibilityService Visibility { get; private set; }

	/// <summary>
	/// The strategist's income and the nodes it comes from
	/// (docs/IMPLEMENTATION_PLAN.md §M5). Ticked on the server; a client holds the
	/// same nodes and is told who owns each of them.
	/// </summary>
	public EconomyService Economy { get; } = new();

	/// <summary>Projectiles in flight in this process. For the net HUD (docs/NETCODE.md §8).</summary>
	public int LiveProjectiles => _projectiles?.LiveCount ?? 0;

	/// <summary>Shots this process has put in the air. For the net HUD.</summary>
	public int ShotsFired { get; private set; }

	/// <summary>Hits the server has resolved. Server-side only.</summary>
	public int HitsResolved { get; private set; }

	/// <summary>Projectiles refused because the pool was full. Anything but 0 is worth seeing.</summary>
	public int ProjectileOverflows => _projectiles?.Overflows ?? 0;

	public GameModeDefinition GameMode => _gameMode;

	public PlayerCombat Local { get; private set; }

	public override void _Ready()
	{
		Instance = this;
		ProcessMode = ProcessModeEnum.Always;

		WeaponCatalog.Load();
		_projectiles = new ProjectileSim(WeaponCatalog.Projectiles);

		// The ray is handed over rather than reached for: the fog is a Match concern
		// and which physics world answers "is there a wall in the way" is this
		// node's.
		Visibility = new VisibilityService(HasLineOfSight);

		_gameMode = GD.Load<GameModeDefinition>(GameModePath) ?? new GameModeDefinition();

		if (NetworkManager.Instance is { } net)
		{
			net.PeerJoined += OnPeerJoined;
		}
	}

	public override void _ExitTree()
	{
		if (Instance == this)
		{
			Instance = null;
		}
	}

	/// <summary>
	/// Puts what a host picked in the main menu over the game mode's numbers
	/// (docs/LAN.md §3.4): the round's length, the ground force's tickets, how many
	/// each side is filled to, and how many may sit in the strategist's chairs.
	///
	/// Called by the menu before the map loads, so the first round is already played
	/// on them. The game mode is copied rather than written to: the loaded resource is
	/// the cache's, and the next process to load it must get the file's numbers.
	/// </summary>
	public void ApplyHostSettings(HostSettings settings)
	{
		if (settings == null)
		{
			return;
		}

		var mode = (GameModeDefinition)_gameMode.Duplicate();
		mode.RoundDurationMinutes = settings.RoundMinutes;
		mode.GroundForceTickets = settings.GroundForceTickets;
		mode.BotGroundForce = settings.GroundForceSize;
		mode.BotStrategists = settings.StrategistSize;
		_gameMode = mode;

		Teams.SetStrategistCap(settings.StrategistSize);
		GD.Print($"[match] host settings: {settings}");
	}

	// ---- roster, driven by PlayerManager -----------------------------------

	public PlayerCombat Register(int peerId, fps_controller character, bool isLocal)
	{
		if (_players.TryGetValue(peerId, out PlayerCombat existing))
		{
			existing.Character = character;
			return existing;
		}

		var combat = new PlayerCombat(peerId, character);
		_players[peerId] = combat;
		_ordered.Add(combat);

		if (isLocal)
		{
			Local = combat;
			EnsureLocalUi();

			// The server asks a peer for its side while it is registering it, which on
			// a client is before the spawn message it is about to send. Anything that
			// arrived early is applied here, so a character is never briefly predicted
			// as alive while the server is holding it (docs/NETCODE.md §3.2).
			combat.AwaitingRole = LocalAwaitingRole;
		}

		// The authority, which offline is too: there is one there and it is this
		// process. Only a client is told what its team is instead of deciding.
		// Registered after Local, so that the local player's question is put to the
		// menu in this process rather than sent to it as an RPC.
		if (NetworkManager.Instance is { IsClient: false })
		{
			// A person is asked which side they want before they are put anywhere
			// (docs/IMPLEMENTATION_PLAN.md §M3). A computer player is not: it has no
			// menu to answer with, and the director assigns it a side on this tick.
			if (Teams.RequireChoice(peerId))
			{
				combat.Team = Teams.TeamOf(peerId);
				RequireRoleChoice(combat);
			}
			else
			{
				// Everyone arrives on the ground; the strategist slot is opted into.
				combat.Team = Teams.Assign(peerId, Team.GroundForce);
			}
		}

		return combat;
	}

	public void Unregister(int peerId)
	{
		Teams.Remove(peerId);
		Visibility.Forget(peerId);

		if (!_players.Remove(peerId, out PlayerCombat combat))
		{
			return;
		}

		_ordered.Remove(combat);
		if (Local == combat)
		{
			Local = null;
			LocalAwaitingRole = false;
			SyncLocalRole();
		}
	}

	public PlayerCombat Find(int peerId) => _players.GetValueOrDefault(peerId);

	/// <summary>
	/// The roster, as an index rather than an enumerator: <see cref="Rts.UnitManager"/>
	/// walks it once per unit scan, and the plan is explicit that no per-entity query
	/// may allocate or scan the scene (docs/IMPLEMENTATION_PLAN.md §1, §6).
	/// </summary>
	public int PlayerCount => _ordered.Count;

	public PlayerCombat PlayerAt(int index) => index >= 0 && index < _ordered.Count ? _ordered[index] : null;

	/// <summary>
	/// Whether this peer's character should be simulating its own movement. A dead
	/// player is fed a neutral frame instead of their input, on the server and on
	/// their own client alike, so the two agree about a corpse standing still. A
	/// strategist is never alive, which is how their body comes to stand still too.
	/// </summary>
	public bool IsAlive(int peerId) => Find(peerId)?.IsAlive ?? true;

	/// <summary>Which side a peer is on. Unknown peers are on the ground, like everyone else by default.</summary>
	public Team TeamOf(int peerId) => Find(peerId)?.Team ?? Team.GroundForce;

	// ---- server ------------------------------------------------------------

	/// <summary>
	/// Runs one player's weapons for a tick. Called immediately after that player's
	/// character has been simulated for the same tick, with the same input.
	/// </summary>
	public void ServerSimulate(int peerId, in InputContext input, uint tick)
	{
		PlayerCombat combat = Find(peerId);
		if (combat == null)
		{
			return;
		}

		if (!combat.IsAlive)
		{
			// A player who is off the field still has sights to lower: their frame is
			// look-only by then (InputFrame.LookOnly), so the same step that raised them
			// brings them down over the same ticks rather than snapping the view back
			// the instant they are killed.
			Ads.Step(ref combat.Aim, combat.EquippedAim, input);
			return;
		}

		EmplacementManager emplacements = EmplacementManager.Instance;

		// A tap at a weapon locker or the vehicle kiosk opens its panel in the player's own
		// process (docs/LOADOUT.md §7.2, docs/GROUND_VEHICLES.md §6.6). On a listen host the
		// host's player is simulated here, so this is that process; every other player's
		// client opens its own from its prediction of the same frames (ClientSimulateLocal).
		UseAction use = emplacements?.ServerUse(combat, input, tick) ?? UseAction.None;
		if (combat == Local)
		{
			OpenPanelFor(use, combat);
		}

		// In a crew vehicle's seat (docs/GROUND_VEHICLES.md §6.4): from the hull as the
		// player's client was drawing it when it sampled this frame (§5.6). Never a
		// grenade, a drone or the hammer.
		if (CrewVehicleManager.Instance is { } crew && crew.TrySeat(peerId, out CrewVehicle vehicle, out int seat))
		{
			SimulateSeated(combat, vehicle, seat, vehicle.Poses.Sample(ViewTickOf(combat, tick)), input, tick,
				authoritative: true);
			return;
		}

		// An FPV drone off the side's shelf, on its key's press (docs/CONTROL_POINTS.md §4).
		// Never from behind a mounted gun, whose trigger is the gun's.
		bool behindGun = emplacements != null && emplacements.TryMounted(peerId, out _);
		ServerDroneLaunch(combat, input, tick, behindGun);

		// A gunner's own weapons are not in their hands (docs/IMPLEMENTATION_PLAN.md
		// §M5): while they are behind a gun, the trigger fires the gun.
		if (emplacements != null && emplacements.TryMounted(peerId, out Emplacement mounted))
		{
			// A mounted gun is aimed over its own sights, which is what the traverse arc
			// already is; whatever the gunner had up is put away with the weapon.
			Ads.Step(ref combat.Aim, AimStats.None, input);
			FireMounted(combat, mounted, input, tick, authoritative: true);
			return;
		}

		combat.Slot = WeaponSim.SelectSlot(combat.Slot, input, combat.OccupiedSlots);

		// After the slot, so that the weapon that has just come up is the one whose
		// raise this tick counts against.
		Ads.Step(ref combat.Aim, combat.EquippedAim, input);

		// Behind high cover away from its ends the trigger and the throw are dead
		// (docs/THIRD_PERSON.md §5); everywhere else the frame is the frame.
		InputContext armed = CoverInput(combat, input);

		// The off hand's, whatever is in the other one: a throw does not wait for a
		// reload or a trigger, and a trigger does not wait for a throw
		// (docs/NETCODE.md §10.9).
		if (GrenadeSim.Step(ref combat.Grenades, armed, tick))
		{
			Throw(combat, tick);
		}

		// The build's kick moves on with every shot it fires (docs/LOADOUT_V2.md §4.5); the
		// pistol's and the hammer's do not kick.
		WeaponStats stats = combat.EquippedStats;
		if (WeaponSim.Step(ref combat.Equipped, stats, combat.EquippedRecoil, armed, tick) != WeaponAction.Fire)
		{
			return;
		}

		combat.ShotsFired++;
		if (combat.Slot == SimConfig.LargeSlot)
		{
			combat.PrimaryRoundsThisLife++;
		}

		if (stats.IsMelee)
		{
			ShotsFired++;
			ResolveMelee(combat, stats, tick);
			return;
		}

		// The process-wide counter is bumped by SpawnProjectile, which is also what
		// a unit's shot goes through, so the HUD's "shots fired" is every round this
		// process put in the air and not only the players'.
		Fire(combat, tick);
	}

	/// <summary>
	/// Closes the server's tick: records where everyone was, flies the projectiles,
	/// resolves what they hit, brings the dead back, resupplies whoever is at a weapon
	/// locker and runs the round's clock.
	/// </summary>
	public void ServerPostTick(uint tick)
	{
		EnsureEconomy();

		RecordHitboxes(tick);
		StepProjectiles(tick, authoritative: true);
		ListenForFlybys();

		// After the rounds and against the same hitboxes; before the wrecks, so a truck a
		// drone destroys throws its riders out this tick (docs/CONTROL_POINTS.md §4).
		ServerDrones(tick);

		// Anybody in the water (docs/MAPS.md §3.2): a kill like the others, so before the
		// wrecks — a carrier that went in throws its riders out this tick — and the respawns.
		ServerKillPlane(tick);

		// After every kill of the tick — a melee kill in the roster loop earlier
		// included — and outside every damage loop, so what a destroyed vehicle does to
		// its riders does not depend on where they are in the registry
		// (docs/VEHICLES.md §5.5). Before the economy and the fog, which then see them
		// where they landed.
		ResolveWrecks(tick);

		// The crew vehicles' wrecks, right after the strategist's and for the same reasons
		// (docs/GROUND_VEHICLES.md §6.5): every kill of the tick is in, and nobody's fate
		// depends on where they are in a damage loop.
		ResolveCrewWrecks(tick);
		ServerRespawns(tick);

		// After every hit of the tick, so a hit on this tick locks this tick's resupply
		// out, and after the respawns, whose kits are full anyway (docs/LOADOUT.md §5.4).
		ServerResupply(tick);

		// Before the round's clock, so a payment due on the round's last tick is made
		// before it ends (docs/IMPLEMENTATION_PLAN.md §M5).
		Economy.ServerTick(tick, this, UnitManager.Instance);
		BroadcastNodeState(tick);

		ServerRound(tick);

		// After the units have moved and before PlayerManager broadcasts the snapshot
		// this decides the contents of (docs/IMPLEMENTATION_PLAN.md §M4).
		Visibility.ServerTick(tick, this, UnitManager.Instance);

		ReplicateMatchState();
		UpdateHud(tick);
	}

	private void RecordHitboxes(uint tick)
	{
		NetworkManager net = NetworkManager.Instance;

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat combat = _ordered[i];

			// Refreshed for everyone, alive or not: a player who respawns this tick
			// shoots on the next one, and would otherwise do it uncompensated.
			combat.LagCompensationTicks = net?.LagCompensationTicks(combat.PeerId) ?? 0;

			if (combat.Character == null || !combat.IsAlive)
			{
				continue;
			}

			combat.History.Record(tick, combat.Character.Hitbox);
		}
	}

	/// <summary>
	/// A round on foot: from the eye, or blind from cover — over the wall's top or round its
	/// end, in the blind cone (docs/THIRD_PERSON.md §5).
	/// </summary>
	private void Fire(PlayerCombat combat, uint tick)
	{
		fps_controller character = combat.Character;
		Fire(combat, tick, character.ShotOrigin, character.CoverFire == CoverFire.Blind);
	}

	/// <summary>The equipped weapon's round, from <paramref name="origin"/>: the eye on foot, a seat's eye in a vehicle. Its id, or 0.</summary>
	private uint Fire(PlayerCombat combat, uint tick, Vector3 origin, bool blind = false)
	{
		byte definitionId = combat.EquippedDefinitionId;

		// The kick and the cone are applied from the weapon state the step just advanced, so
		// the owning client's predicted tracer computes the identical direction from the
		// identical shot index (docs/IMPLEMENTATION_PLAN.md §7, docs/LOADOUT_V2.md §6.2).
		Vector3 direction = combat.ShotDirection(combat.Character.AimDirection, blind);

		// A build's round leaves at its barrel's speed, which the spawn says (docs/LOADOUT_V2.md §6.1).
		combat.EquippedShot(out byte barrel, out bool pattern);

		// Lag compensation, the cheap way (docs/NETCODE.md §4.3): the round starts its
		// life the shooter's one-way latency further along, so it arrives where they
		// aimed rather than where they would have had to lead to allow for the link.
		return SpawnProjectile(tick, OwnerId.ForPeer(combat.PeerId), definitionId, origin, direction,
			combat.LagCompensationTicks, barrel, pattern);
	}

	/// <summary>
	/// The tick <paramref name="combat"/>'s client was drawing when it sampled the frame
	/// the server steps on <paramref name="tick"/> (docs/GROUND_VEHICLES.md §5.6): what its
	/// input packet said, or — for a client that has not said — an estimate from its
	/// latency, its buffer and the interpolation delay. <paramref name="tick"/> itself for a
	/// player with no client across a link.
	/// </summary>
	private static float ViewTickOf(PlayerCombat combat, uint tick)
	{
		PlayerManager players = PlayerManager.Instance;
		return PoseHistory.ViewTick(tick, players?.DrawnTickOf(combat.PeerId) ?? float.NaN, combat.LagCompensationTicks,
			players?.InputBufferDepthOf(combat.PeerId) ?? 0f, players?.HasRemoteClient(combat.PeerId) ?? false);
	}

	/// <summary>
	/// One tick of a seated player's weapons (docs/GROUND_VEHICLES.md §6.4), on the
	/// authority and on their own client alike, over the same frame: the hull at
	/// <paramref name="pose"/> is the server's at their view tick there, and the hull as
	/// this client draws it here — the same place, a link apart (§5.6).
	///
	/// The driver's and the pilot's sights come down and nothing fires. The gunner's
	/// trigger is the vehicle's gun, aimed by their look clamped to its mount. A
	/// passenger has their own pistol and primary, sights, reload and swap, with the
	/// trigger dead while they look outside the seat's arc; their round leaves from the
	/// seat's eye. Nobody seated throws a grenade, launches a drone or swings the hammer
	/// (<see cref="CrewSeats.SeatButtons"/>).
	/// </summary>
	private void SimulateSeated(PlayerCombat combat, CrewVehicle vehicle, int seatIndex, in CrewPose pose,
		in InputContext input, uint tick, bool authoritative)
	{
		CrewSeat seat = vehicle.Seats[seatIndex];
		if (seat.Role == SeatRole.Gunner && vehicle.Gun is { } gun)
		{
			Ads.Step(ref combat.Aim, AimStats.None, input);
			gun.Pose = pose;
			uint round = FireMounted(combat, gun, SeatInput(input, SeatRole.Gunner, insideArc: true), tick, authoritative);
			if (round != 0)
			{
				SeatedRoundFired?.Invoke(round, combat.PeerId, tick, ViewTickOf(combat, tick));
			}

			return;
		}

		if (seat.Role != SeatRole.Passenger)
		{
			Ads.Step(ref combat.Aim, AimStats.None, input);
			return;
		}

		fps_controller character = combat.Character;
		CrewSeats.RelativeAim(pose, character.Yaw, character.Pitch, out float yaw, out float pitch);
		InputContext seated = SeatInput(input, SeatRole.Passenger, CrewSeats.MayFire(seat, yaw, pitch));

		int slots = CrewSeats.PassengerSlots(combat.OccupiedSlots);
		combat.Slot = WeaponSim.SelectSlot(CrewSeats.PassengerSlot(combat.Slot, combat.OccupiedSlots), seated, slots);
		Ads.Step(ref combat.Aim, combat.EquippedAim, seated);

		WeaponStats stats = combat.EquippedStats;
		WeaponAction action = WeaponSim.Step(ref combat.Equipped, stats, combat.EquippedRecoil, seated, tick);
		if (!authoritative && action != WeaponAction.None)
		{
			combat.LastPredictedWeaponTick = tick;
		}

		if (action != WeaponAction.Fire || stats.IsMelee)
		{
			return;
		}

		Vector3 eye = pose.ToWorld(seat.Eye);
		if (!authoritative)
		{
			PredictShot(combat, stats, tick, eye);
			return;
		}

		combat.ShotsFired++;
		if (combat.Slot == SimConfig.LargeSlot)
		{
			combat.PrimaryRoundsThisLife++;
		}

		uint id = Fire(combat, tick, eye);
		if (id != 0)
		{
			SeatedRoundFired?.Invoke(id, combat.PeerId, tick, ViewTickOf(combat, tick));
		}
	}

	/// <summary>The frame as a seat's weapons see it (<see cref="CrewSeats.SeatButtons"/>); the previous tick's buttons as they were.</summary>
	private static InputContext SeatInput(in InputContext input, SeatRole role, bool insideArc)
	{
		InputFrame frame = input.Frame;
		frame.Buttons = CrewSeats.SeatButtons(role, frame.Buttons, insideArc);
		return new InputContext(frame, input.PreviousButtons, input.Dt);
	}

	/// <summary>
	/// The frame as a body in cover's weapons see it (<see cref="PlayerCover.WeaponButtons"/>):
	/// the trigger and the throw dead behind high cover away from its ends; the previous tick's
	/// buttons as they were. The same on the authority and the owning client, from the same
	/// movement state and the same wall.
	/// </summary>
	private static InputContext CoverInput(PlayerCombat combat, in InputContext input)
	{
		CoverFire fire = combat.Character?.CoverFire ?? CoverFire.Open;
		if (fire != CoverFire.Blocked)
		{
			return input;
		}

		InputFrame frame = input.Frame;
		frame.Buttons = PlayerCover.WeaponButtons(frame.Buttons, fire, combat.EquippedStats.IsMelee);
		return new InputContext(frame, input.PreviousButtons, input.Dt);
	}

	/// <summary>
	/// Puts a player's hand grenade in the air (docs/NETCODE.md §10.9): from the eye — or from
	/// cover, over the wall or round its end (docs/THIRD_PERSON.md §5) — lofted above where they
	/// are looking (<see cref="GrenadeSim.ThrowDirection"/>), and compensated for their latency
	/// as a shot is.
	/// </summary>
	private void Throw(PlayerCombat combat, uint tick)
	{
		fps_controller character = combat.Character;
		SpawnProjectile(tick, OwnerId.ForPeer(combat.PeerId), WeaponCatalog.HandGrenade, character.GrenadeOrigin,
			GrenadeSim.ThrowDirection(character.Yaw, character.Pitch), combat.LagCompensationTicks);
		AgentEventBus.Emit(AgentEventKind.GrenadeThrown, tick, OwnerId.ForPeer(combat.PeerId), -1, -1,
			character.SimPosition.X, character.SimPosition.Z);
	}

	/// <summary>
	/// Runs a deployed heavy gun or mortar launcher over its gunner's input
	/// (docs/IMPLEMENTATION_PLAN.md §M5), or a crew vehicle's mounted gun.
	///
	/// The same <see cref="WeaponSim"/> step a rifle goes through, over the same
	/// frame, on both ends — so the belt count and the tracer appear on the tick the
	/// trigger was pulled and the server confirms them a round trip later
	/// (docs/NETCODE.md §4.3). What differs is where the round comes from and where
	/// it may be pointed: the muzzle rather than the gunner's eye, and inside the
	/// traverse arc the gun was deployed at rather than wherever they are looking — for
	/// a mortar, on the arc that comes down where they are looking (<see cref="Sim.MortarLay"/>).
	/// </summary>
	private uint FireMounted(PlayerCombat combat, IGunMount gun, in InputContext input, uint tick,
		bool authoritative)
	{
		WeaponStats stats = gun.Stats;

		// The gunner's client steps the same belt the server does and keeps its own
		// count: the server's will not overwrite it while this peer is the gunner,
		// because the server's number is a round trip old (docs/NETCODE.md §10.2).
		WeaponAction action = WeaponSim.Step(ref gun.Belt, stats, input, tick);

		if (action != WeaponAction.Fire)
		{
			return 0;
		}

		combat.ShotsFired++;

		Vector3 aim = gun.AimFor(combat.Character.EyePosition, combat.Character.Yaw, combat.Character.Pitch);
		Vector3 direction = WeaponSim.FireDirection(gun.Belt, stats, combat.PeerId, aim);
		Vector3 muzzle = gun.MuzzleFor(aim);

		if (authoritative)
		{
			return SpawnProjectile(tick, OwnerId.ForPeer(combat.PeerId), gun.WeaponDefinitionId, muzzle, direction,
				combat.LagCompensationTicks);
		}

		ShotsFired++;
		PresentOwnShot(gun.WeaponDefinitionId, muzzle, direction);

		uint id = PredictedIdBit | _nextPredictedId++;
		if (_projectiles.TrySpawn(id, tick, OwnerId.ForPeer(combat.PeerId), gun.WeaponDefinitionId, muzzle,
			direction, 0, out _))
		{
			_predicted.Add((id, tick, direction));
		}

		return 0;
	}

	/// <summary>
	/// Puts one authoritative round in the air and tells every client about it.
	///
	/// Shared by players and by units, because units fire the *same* projectiles
	/// (docs/IMPLEMENTATION_PLAN.md §M3): one pool, one integrator, one spawn
	/// message, and one place where "what does a shot cost on the wire" is answered.
	/// <paramref name="ownerId"/> is an <see cref="OwnerId"/>, so it names either.
	/// </summary>
	public uint SpawnProjectile(uint tick, int ownerId, byte definitionId, Vector3 origin, Vector3 direction,
		int catchUpTicks, byte barrel = 0, bool pattern = false)
	{
		// A buckshot shot is nine pellets under one spawn record (docs/LOADOUT_V2.md §6.1,
		// LR-D18): ids in a row from the record's, expanded here as every client expands it.
		float muzzle = WeaponCatalog.MuzzleScaleOf(definitionId, barrel);
		uint id = pattern
			? _projectiles.SpawnPattern(tick, ownerId, definitionId, origin, direction,
				WeaponCatalog.PatternRadiansOf(definitionId, barrel), catchUpTicks, muzzle)
			: _projectiles.Spawn(tick, ownerId, definitionId, origin, direction, catchUpTicks, muzzle);

		if (id == 0)
		{
			GD.PushWarning($"[combat] projectile pool full; dropped a shot from owner {ownerId}");
			return 0;
		}

		ShotsFired++;
		ShowFired(ownerId, definitionId);
		PresentShot(ownerId, definitionId, origin, direction, authoritative: true);

		Broadcast(MethodName.ServerProjectileSpawn, ProjectileCodec.EncodeSpawn(new ProjectileSpawn
		{
			Id = id,
			SpawnTick = tick,
			OwnerPeerId = ownerId,
			DefinitionId = definitionId,
			Origin = origin,
			Direction = direction,
			Barrel = barrel,
			Pattern = pattern,
		}), origin);

		return id;
	}

	/// <summary>
	/// Shows a round on the body that fired it (<see cref="HumanoidRig"/>): a grenade is a
	/// throw, anything else a shot. From the spawn, which a listen host makes and every
	/// client is sent, so no message of its own; a dedicated server has no bodies.
	/// </summary>
	private void ShowFired(int ownerId, byte definitionId)
	{
		HumanoidRig body = OwnerId.IsPeer(ownerId) ? Find(ownerId)?.Character?.Humanoid
			: OwnerId.IsUnit(ownerId) ? UnitManager.Instance?.Find(OwnerId.UnitOf(ownerId))?.Humanoid
			: null;

		if (body == null)
		{
			return;
		}

		if (definitionId == WeaponCatalog.HandGrenade)
		{
			body.Throw();
		}
		else
		{
			body.Shoot();
		}
	}

	/// <summary>
	/// A melee swing: instantaneous, so it is the one attack for which rewinding the
	/// target to the attacker's view of the world is exactly right, and the reason
	/// the hitbox ring exists at this milestone (docs/NETCODE.md §5).
	/// </summary>
	private void ResolveMelee(PlayerCombat attacker, in WeaponStats stats, uint tick)
	{
		Vector3 origin = attacker.Character.EyePosition;
		Vector3 to = origin + (attacker.Character.AimDirection * stats.RangeMeters);
		uint rewindTick = tick - (uint)Math.Min(attacker.LagCompensationTicks, (int)tick);

		float nearest = WorldHitFraction(origin, to, out Vector3 wallPoint, out bool blocked);
		PlayerCombat victim = null;
		Vector3 point = blocked ? wallPoint : to;

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat target = _ordered[i];
			if (target == attacker || !target.IsAlive || !target.History.TrySampleOrLatest(rewindTick, out HitCapsule capsule))
			{
				continue;
			}

			if (Hitbox.SegmentIntersects(capsule, origin, to, stats.SweepRadiusMeters, out float t) && t < nearest)
			{
				nearest = t;
				victim = target;
				point = origin + ((to - origin) * t);
			}
		}

		// Units are not rewound: they have no client whose view of them a swing has to
		// be validated against, and at 4.5 m/s half a second of rewind is worth two
		// metres of a capsule that is 0.8 m wide.
		Unit unitVictim = null;
		if (UnitManager.Instance is { } units)
		{
			unitVictim = units.QuerySegment(origin, to, stats.SweepRadiusMeters,
				OwnerId.ForPeer(attacker.PeerId), attacker.Team, ref nearest, out Vector3 unitPoint);

			if (unitVictim != null)
			{
				// Nearer than whatever the player loop found, or QuerySegment would not
				// have returned it.
				victim = null;
				point = unitPoint;
			}

			// A swing is fire too, from where the swinger stands (docs/TACTICS.md §4.1).
			units.NoteRound(new FireSource(origin, OwnerId.ForPeer(attacker.PeerId), attacker.EquippedDefinitionId,
				tick), attacker.Team, origin, point, unitVictim, 0f, tick);
		}

		// A hull stops a swing as it stops a round, so nobody reaches a driver through the
		// cab's door (docs/GROUND_VEHICLES.md GV-D11), and takes it as a bullet.
		Vector3 hullPoint = to;
		CrewVehicle hullVictim = CrewVehicleManager.Instance?.QuerySegment(origin, to, stats.SweepRadiusMeters,
			OwnerId.ForPeer(attacker.PeerId), ref nearest, out hullPoint);
		if (hullVictim != null)
		{
			victim = null;
			unitVictim = null;
			point = hullPoint;
		}

		HitFlags flags = HitFlags.Melee;
		if (hullVictim != null)
		{
			flags |= DamageCrewVehicle(hullVictim, stats.Damage, explosive: false, roundVehicleScale: 1f, attacker,
				OwnerId.ForPeer(attacker.PeerId), attacker.EquippedDefinitionId, tick);
		}
		else if (victim != null)
		{
			flags |= Damage(victim, stats.Damage, explosive: false, attacker, OwnerId.ForPeer(attacker.PeerId),
				attacker.EquippedDefinitionId, tick);
		}
		else if (unitVictim != null)
		{
			flags |= DamageUnit(unitVictim, stats.Damage, explosive: false, vehicleScale: 1f, attacker,
				OwnerId.ForPeer(attacker.PeerId), attacker.EquippedDefinitionId, tick);
		}
		else if (!blocked)
		{
			// A swing that connected with nothing is still worth telling clients
			// about: it is the only feedback the animation has.
			point = to;
		}

		PublishHit(new ProjectileHit
		{
			Id = 0,
			Point = point,
			VictimPeerId = victim?.PeerId ?? (unitVictim != null ? OwnerId.ForUnit(unitVictim.UnitId) : 0),
			Flags = flags,
		}, attacker.EquippedDefinitionId);
	}

	/// <summary>
	/// Flies every projectile a tick and, on the server, decides what each one hit.
	///
	/// World geometry is the engine's problem — a ray query against the world layer —
	/// and players are ours, tested analytically against the capsules recorded this
	/// tick (docs/NETCODE.md §5). Splitting them that way is what lets a hit that
	/// killed someone be re-derived later without an engine.
	/// </summary>
	private void StepProjectiles(uint tick, bool authoritative)
	{
		_projectiles.Step(SimConfig.TickDelta);

		if (!authoritative)
		{
			return;
		}

		ReadOnlySpan<ProjectileSegment> segments = _projectiles.Segments;
		for (int i = 0; i < segments.Length; i++)
		{
			ResolveSegment(segments[i], tick);
		}
	}

	private void ResolveSegment(in ProjectileSegment segment, uint tick)
	{
		ProjectileStats stats = _projectiles.StatsFor(segment.DefinitionId);
		int ownerId = segment.OwnerPeerId;
		Team ownerTeam = TeamOfOwner(ownerId);

		if (stats.Fused)
		{
			ResolveFused(segment, stats, ownerTeam, tick);
			return;
		}

		bool contact = FirstContact(segment, ownerId, ownerTeam, tick, out Vector3 point, out PlayerCombat victim,
			out Unit unitVictim, out Structure structureVictim, out CrewVehicle crewVictim);

		// Every round the other side's units see go by, hit or not, up to where it
		// stopped (docs/TACTICS.md §4.1).
		UnitManager.Instance?.NoteRound(new FireSource(segment.Origin, ownerId, segment.DefinitionId, segment.Id),
			ownerTeam, segment.From, contact ? point : segment.To, contact ? unitVictim : null,
			contact && stats.IsExplosive ? stats.ExplosionRadiusMeters : 0f, tick);

		// And every strategist round the ground bots that plan see go by (docs/TACTICS.md §5.7).
		NoteRoundAtBots(ownerTeam, segment.From, contact ? point : segment.To, contact ? victim : null,
			contact && stats.IsExplosive ? stats.ExplosionRadiusMeters : 0f, tick);

		// And, for the engagement pacing's counters, every unit round's hit or near miss on
		// any ground player (docs/ENGAGEMENT.md §5 E0).
		CountUnitRound(ownerId, segment.From, contact ? point : segment.To, contact ? victim : null,
			contact && stats.IsExplosive ? stats.ExplosionRadiusMeters : 0f, tick);

		if (!contact)
		{
			return;
		}

		_projectiles.Kill(segment.Id);
		HitsResolved++;

		PlayerCombat attacker = Find(OwnerId.PeerOf(ownerId));
		byte weapon = WeaponOnStream(attacker, segment.DefinitionId);
		HitFlags flags = HitFlags.None;

		if (victim != null)
		{
			if (!stats.IsExplosive)
			{
				// The round's own weapon, not the stream's: a unit's is 0 on the stream, and
				// which unit weapon struck is what LR0 sorts the spread by.
				RecordHit(victim, point, attacker, segment.DefinitionId, tick);
			}

			// Where on the body it landed, from the capsule it struck and the body's facing and
			// pose this tick (docs/LOADOUT_V2.md §5.1) — an explosive's contact too (D37).
			flags |= Damage(victim, stats.Damage, stats.IsExplosive, attacker, ownerId, weapon, tick,
				RegionOf(victim, point, tick), stats.Penetration);
		}
		else if (unitVictim != null)
		{
			flags |= DamageUnit(unitVictim, stats.Damage, stats.IsExplosive, stats.VehicleDamageScale, attacker,
				ownerId, weapon, tick);
		}
		else if (structureVictim != null)
		{
			flags |= DamageStructure(structureVictim, stats.Damage, stats.IsExplosive, stats.StructureDamageScale,
				attacker, ownerId, weapon, tick);
		}
		else if (crewVictim != null)
		{
			// The tank's round has a number of its own for a hull it strikes (GV-D10).
			flags |= DamageCrewVehicle(crewVictim, CrewCombat.DirectDamage(stats), stats.IsExplosive,
				stats.VehicleDamageScale, attacker, ownerId, weapon, tick);
		}

		if (stats.IsExplosive)
		{
			flags |= HitFlags.Exploded;
			flags |= Explode(point, stats, attacker, ownerId, ownerTeam, weapon, victim, unitVictim, structureVictim,
				crewVictim, tick);
		}

		PublishHit(new ProjectileHit
		{
			Id = segment.Id,
			Point = point,
			VictimPeerId = victim?.PeerId
				?? (unitVictim != null ? OwnerId.ForUnit(unitVictim.UnitId)
					: structureVictim?.ShooterId ?? 0),
			Flags = flags,
		}, segment.DefinitionId);
	}

	/// <summary>
	/// The first thing a chord runs into, if anything: the world, a player, a unit or a
	/// structure, whichever the round reaches first.
	///
	/// World geometry is the engine's problem — a ray query against the world layer —
	/// and players are ours, tested analytically against the capsules recorded this
	/// tick (docs/NETCODE.md §5). Exactly one of the three victims is set when
	/// something with a body was hit, and none when it was the world.
	/// </summary>
	private bool FirstContact(in ProjectileSegment segment, int ownerId, Team ownerTeam, uint tick,
		out Vector3 point, out PlayerCombat victim, out Unit unitVictim, out Structure structureVictim,
		out CrewVehicle crewVictim)
	{
		float nearest = WorldHitFraction(segment.From, segment.To, out point, out bool blocked);
		victim = null;
		unitVictim = null;
		structureVictim = null;
		crewVictim = null;
		CrewVehicleManager crew = CrewVehicleManager.Instance;

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat target = _ordered[i];

			// The shooter's own capsule contains the muzzle, so a round would kill its
			// owner on the tick it was fired. Nor does a round fired from a seat hit
			// anybody in that vehicle (docs/GROUND_VEHICLES.md GV-D6).
			if (OwnerId.ForPeer(target.PeerId) == ownerId || !target.IsAlive
				|| (crew != null && crew.RidesWithOwner(target.PeerId, ownerId)))
			{
				continue;
			}

			if (!target.History.TrySample(tick, out HitCapsule capsule))
			{
				continue;
			}

			if (Hitbox.SegmentIntersects(capsule, segment.From, segment.To, segment.SweepRadius, out float t)
				&& t < nearest)
			{
				nearest = t;
				victim = target;
				blocked = true;
				point = segment.PointAt(t);
			}
		}

		// Units are resolved after players and against the same fraction, so whichever
		// the round reaches first wins however they are ordered in memory.
		if (UnitManager.Instance is { } units)
		{
			unitVictim = units.QuerySegment(segment.From, segment.To, segment.SweepRadius, ownerId, ownerTeam,
				ref nearest, out Vector3 unitPoint);

			if (unitVictim != null)
			{
				victim = null;
				blocked = true;
				point = unitPoint;
			}

			// Structures last, and the same way. A finished one is also a world
			// collider, so the world ray above has already stopped the round at its
			// face; the analytic test is what says *whose* face that was
			// (docs/NETCODE.md §10.5).
			structureVictim = units.QueryStructureSegment(segment.From, segment.To, segment.SweepRadius, ownerTeam,
				ref nearest, out Vector3 structurePoint);

			if (structureVictim != null)
			{
				victim = null;
				unitVictim = null;
				blocked = true;
				point = structurePoint;
			}
		}

		// The crew vehicles' hulls, the same way (docs/GROUND_VEHICLES.md §6.5): a driver's
		// or pilot's capsule lies inside its hull box, so a round from outside reaches the
		// hull first, by a strictly smaller fraction (§5.4). Not the shooter's own vehicle.
		if (crew != null)
		{
			crewVictim = crew.QuerySegment(segment.From, segment.To, segment.SweepRadius, ownerId, ref nearest,
				out Vector3 hullPoint);

			if (crewVictim != null)
			{
				victim = null;
				unitVictim = null;
				structureVictim = null;
				blocked = true;
				point = hullPoint;
			}
		}

		return blocked;
	}

	/// <summary>
	/// A fused round — the hand grenade (docs/NETCODE.md §10.9). Whatever would stop a
	/// bullet stops it, and it drops to the floor there and lies still: a grenade that
	/// strikes a body hurts nobody, and goes off at their feet. It detonates where it
	/// is when its fuse runs out, in the air if it is still flying.
	///
	/// Landing is a hit message of its own (<see cref="HitFlags.Landed"/>), so every
	/// client puts its copy down where the server did rather than letting it fall
	/// through the floor until the blast; the blast is a second one.
	/// </summary>
	private void ResolveFused(in ProjectileSegment segment, in ProjectileStats stats, Team ownerTeam, uint tick)
	{
		Vector3 point = segment.To;
		bool stopped = false;
		if (!segment.Resting && FirstContact(segment, segment.OwnerPeerId, ownerTeam, tick, out Vector3 contact,
			out _, out _, out _, out _))
		{
			stopped = true;
			point = Settle(segment, contact);
		}

		if (segment.Detonates)
		{
			// One that goes off before it ever lay still lies where it goes off, for the
			// engagement pacing's count of volleys (docs/ENGAGEMENT.md §5 E0).
			if (!segment.Resting)
			{
				CountUnitGrenadeRest(segment.OwnerPeerId, stats, point, tick);
			}

			Detonate(segment, stats, ownerTeam, point, tick);
			return;
		}

		if (!stopped || !_projectiles.Land(segment.Id, point))
		{
			return;
		}

		CountUnitGrenadeRest(segment.OwnerPeerId, stats, point, tick);

		// A live grenade at a unit's feet is a round it has been sent (docs/TACTICS.md §4.1).
		UnitManager.Instance?.NoteBlast(new FireSource(segment.Origin, segment.OwnerPeerId, segment.DefinitionId,
			segment.Id), ownerTeam, point, stats.ExplosionRadiusMeters, FireKind.NearMiss, tick);

		PublishHit(new ProjectileHit
		{
			Id = segment.Id,
			Point = point,
			VictimPeerId = 0,
			Flags = HitFlags.Landed,
		}, segment.DefinitionId);
	}

	/// <summary>
	/// Where a grenade that struck something comes to rest: a little way back along
	/// its flight from what it hit, then straight down to the first floor below. One
	/// ray. A grenade that hit a wall lies at its foot, one that hit the top of a low
	/// wall lies on it, and one that hit somebody lies at their feet.
	/// </summary>
	private Vector3 Settle(in ProjectileSegment segment, Vector3 contact)
	{
		Vector3 travel = segment.Delta;
		float length = travel.Length();
		Vector3 from = length > 1e-4f ? contact - (travel / length * SettleBackoffMeters) : contact;

		WorldHitFraction(from, from + (Vector3.Down * SettleDropMeters), out Vector3 floor, out bool found);
		return found ? floor + (Vector3.Up * SettleLiftMeters) : from;
	}

	/// <summary>
	/// A fused round's fuse has run out: its blast, at <paramref name="point"/>, to
	/// everyone in reach — nobody is its direct victim — and the hit message that draws
	/// it.
	/// </summary>
	private void Detonate(in ProjectileSegment segment, in ProjectileStats stats, Team ownerTeam, Vector3 point,
		uint tick)
	{
		// A smoke grenade lets out a cloud and hurts nobody (docs/OUTPOST.md §4.3).
		if (stats.MakesSmoke)
		{
			LetOutSmoke(segment, point, tick);
			return;
		}

		_projectiles.Kill(segment.Id);
		HitsResolved++;

		int ownerId = segment.OwnerPeerId;
		PlayerCombat attacker = Find(OwnerId.PeerOf(ownerId));
		HitFlags flags = HitFlags.Exploded | Explode(point, stats, attacker, ownerId, ownerTeam,
			WeaponOnStream(attacker, segment.DefinitionId), null, null, null, null, tick);
		UnitManager.Instance?.NoteBlast(new FireSource(segment.Origin, ownerId, segment.DefinitionId, segment.Id),
			ownerTeam, point, stats.ExplosionRadiusMeters, FireKind.Hit, tick);
		NoteBlastAtBots(ownerTeam, point, stats.ExplosionRadiusMeters, tick);

		PublishHit(new ProjectileHit
		{
			Id = segment.Id,
			Point = point,
			VictimPeerId = 0,
			Flags = flags,
		}, segment.DefinitionId);
	}

	/// <summary>
	/// What the agent stream says a round was fired from (docs/AGENT_API.md §8): the
	/// weapon whose round it is, for a player — the grenade for a grenade, the heavy
	/// gun for a mounted gunner's — and 0 for anything the strategist's side fired.
	/// </summary>
	private static byte WeaponOnStream(PlayerCombat attacker, byte definitionId) =>
		attacker != null ? definitionId : (byte)0;

	/// <summary>
	/// Whose round this is. A projectile carries one owner id across both id spaces
	/// (<see cref="OwnerId"/>), and every friendly-fire question downstream is
	/// really a question about this.
	/// </summary>
	private Team TeamOfOwner(int ownerId)
	{
		if (OwnerId.IsUnit(ownerId))
		{
			return UnitManager.Instance?.Find(OwnerId.UnitOf(ownerId))?.Team ?? Team.Strategist;
		}

		if (OwnerId.IsDefense(ownerId))
		{
			return UnitManager.Instance?.Defenses.OwnerOf(ownerId)?.Team ?? Team.Strategist;
		}

		if (OwnerId.IsStructure(ownerId))
		{
			return UnitManager.Instance?.StructureOf(ownerId)?.Team ?? Team.Strategist;
		}

		return TeamOf(OwnerId.PeerOf(ownerId));
	}

	/// <summary>
	/// Blast damage, to everyone in reach including whoever fired it. Self-damage is
	/// deliberate: a launcher that is safe at point blank is a shotgun.
	/// </summary>
	private HitFlags Explode(Vector3 point, in ProjectileStats stats, PlayerCombat attacker, int attackerOwnerId,
		Team attackerTeam, byte weapon, PlayerCombat direct, Unit directUnit, Structure directStructure,
		CrewVehicle directCrew, uint tick)
	{
		HitFlags flags = HitFlags.None;
		CrewVehicleManager crew = CrewVehicleManager.Instance;

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat target = _ordered[i];

			// A driver or a pilot is inside the hull, which takes the blast for them
			// (docs/GROUND_VEHICLES.md GV-D11); a gunner or a passenger stands in it.
			if (target == direct || !target.IsAlive || (crew != null && crew.ShieldedFromBlast(target.PeerId))
				|| !target.History.TrySampleOrLatest(tick, out HitCapsule capsule))
			{
				continue;
			}

			float distance = Mathf.Max(0f, Mathf.Sqrt(Hitbox.DistanceToAxisSquared(capsule, point)) - capsule.Radius);
			float damage = stats.SplashDamageAt(distance);
			if (damage > 0f)
			{
				flags |= Damage(target, damage, explosive: true, attacker, attackerOwnerId, weapon, tick);
			}
		}

		UnitManager units = UnitManager.Instance;
		for (int i = 0; units != null && i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);

			// A blast spares its own side, unlike the self-damage above: a launcher
			// that clears a room is the point, and one that also clears the room's
			// owner's infantry is a different weapon. A rider is inside its vehicle; what
			// happens to it is the wreck's (ResolveWrecks).
			if (unit == null || unit == directUnit || !unit.IsOnField || unit.Team == attackerTeam)
			{
				continue;
			}

			float damage = stats.SplashDamageAt(UnitManager.DistanceToBlast(unit, point));
			if (damage > 0f)
			{
				flags |= DamageUnit(unit, damage, explosive: true, stats.VehicleDamageScale, attacker, attackerOwnerId,
					weapon, tick);
			}
		}

		// Structures take a blast whole — explosives are what they are weak to — but for
		// the round's own share, which only a hand grenade's is short of
		// (docs/NETCODE.md §10.9).
		for (int i = 0; units != null && i < SimConfig.MaxStructures; i++)
		{
			Structure structure = units.StructureAt(i);
			if (structure == null || structure == directStructure || structure.IsDestroyed
				|| structure.Team == attackerTeam)
			{
				continue;
			}

			float damage = stats.SplashDamageAt(UnitManager.DistanceToBlast(structure, point));
			if (damage > 0f)
			{
				flags |= DamageStructure(structure, damage, explosive: true, stats.StructureDamageScale, attacker,
					attackerOwnerId, weapon, tick);
			}
		}

		// The crew vehicles, by the face of the nearest hull box, the direct victim left
		// out (docs/GROUND_VEHICLES.md §6.5). Whoever's: friendly fire is as for players,
		// and a blast spares no player, its own thrower included.
		for (int slot = 0; crew != null && slot < SimConfig.MaxCrewVehicles; slot++)
		{
			CrewVehicle vehicle = crew.VehicleAt(slot);
			if (vehicle == null || vehicle == directCrew || vehicle.Destroyed)
			{
				continue;
			}

			float damage = stats.SplashDamageAt(crew.BlastDistance(vehicle, point));
			if (damage > 0f)
			{
				flags |= DamageCrewVehicle(vehicle, damage, explosive: true, stats.VehicleDamageScale, attacker,
					attackerOwnerId, weapon, tick);
			}
		}

		return flags;
	}

	/// <summary>
	/// Applies a hit to a crew vehicle (docs/GROUND_VEHICLES.md §6.5, GV-D9): what its
	/// armour lets through (<see cref="CrewCombat.DamageTaken"/>), and the round's own share
	/// against a vehicle. Nothing dealt is no marker and no event, as for a unit's armour
	/// (NETCODE.md §10.6). One it destroys is written down as a wreck, which throws its
	/// crew out once every kill of the tick is in (<see cref="ResolveCrewWrecks"/>).
	/// Nobody is credited with a kill for it: it was the ground force's own.
	/// </summary>
	private HitFlags DamageCrewVehicle(CrewVehicle vehicle, float amount, bool explosive, float roundVehicleScale,
		PlayerCombat attacker, int attackerOwnerId, byte weapon, uint tick)
	{
		if (vehicle == null || vehicle.Destroyed || amount <= 0f)
		{
			return HitFlags.None;
		}

		float dealt = Mathf.Min(
			CrewCombat.DamageTaken(amount, explosive, vehicle.Definition.BulletDamageScale, roundVehicleScale),
			vehicle.Health);
		if (dealt <= 0f)
		{
			return HitFlags.None;
		}

		vehicle.Health -= dealt;
		bool killed = vehicle.Health <= 0f;
		ConfirmHit(attacker, null, killed);
		AgentEventBus.Emit(AgentEventKind.VehicleDamaged, tick, attackerOwnerId, vehicle.Slot, weapon, dealt,
			Mathf.Max(vehicle.Health, 0f));

		if (!killed)
		{
			return HitFlags.None;
		}

		vehicle.Health = 0f;
		vehicle.Destroyed = true;
		vehicle.DestroyedTick = tick;

		// A kiosk vehicle's loss starts its kind's timer now, not when the wreck is taken
		// away (GV-D13).
		CrewVehicleManager.Instance?.NoteLost(vehicle, tick);
		if (_crewWreckCount < _crewWrecks.Length)
		{
			_crewWrecks[_crewWreckCount++] = new CrewWreck
			{
				Slot = vehicle.Slot,
				AttackerOwnerId = attackerOwnerId,
				Weapon = weapon,
				// The helicopter's height as its last ray found it; nought for a 4x4.
				KillsAll = CrewCombat.WreckKillsAll(vehicle.Kind,
					vehicle.Kind == CrewVehicleKind.Helicopter ? vehicle.HeightAboveGround : 0f),
				At = vehicle.Pose.Position,
			};
		}

		vehicle.PresentDestroyed();
		GD.Print($"[combat] the {vehicle.KindName} in slot {vehicle.Slot} destroyed by {DescribeOwner(attackerOwnerId)}");
		return HitFlags.Killed;
	}

	/// <summary>
	/// Everybody out of every crew vehicle destroyed this tick (docs/GROUND_VEHICLES.md
	/// GV-D12, §6.5): each at an exit point and dealt <see cref="CrewCombat.WreckDamage"/>
	/// as an explosive, the vest its share, in the killer's name — or killed outright where
	/// they sat when the wreck is a helicopter more than 4 m up, or nowhere is clear for
	/// them. Then <c>vehicle_destroyed</c>. The wreck burns where it is and is taken away
	/// two seconds later (<c>CrewVehicleManager.ServerTick</c>). No hit message: no round hit them.
	/// </summary>
	private void ResolveCrewWrecks(uint tick)
	{
		CrewVehicleManager crew = CrewVehicleManager.Instance;
		for (int w = 0; crew != null && w < _crewWreckCount; w++)
		{
			CrewWreck wreck = _crewWrecks[w];
			PlayerCombat attacker = OwnerId.IsPeer(wreck.AttackerOwnerId)
				? Find(OwnerId.PeerOf(wreck.AttackerOwnerId))
				: null;

			int count = crew.EjectFromWreck(wreck.Slot, wreck.KillsAll, _ejectedPeers, _ejectedPlaced);
			for (int i = 0; i < count; i++)
			{
				PlayerCombat victim = Find(_ejectedPeers[i]);
				if (victim == null || !victim.IsAlive)
				{
					continue;
				}

				Damage(victim, CrewCombat.WreckDamageTo(_ejectedPlaced[i], victim.Health, victim.Vest.Points),
					explosive: true, attacker, wreck.AttackerOwnerId, wreck.Weapon, tick);
			}

			AgentEventBus.Emit(AgentEventKind.VehicleDestroyed, tick, wreck.AttackerOwnerId, wreck.Slot, wreck.Weapon,
				wreck.At.X, wreck.At.Z);
		}

		_crewWreckCount = 0;
	}

	/// <summary>
	/// A unit on foot a crew vehicle struck fast enough (docs/GROUND_VEHICLES.md GV-D17,
	/// §6.5), from <c>CrewVehicleManager</c>'s tick: dealt its health through
	/// <see cref="DamageUnit"/>, as an explosive so no armour scale leaves it standing,
	/// with weapon 15, the ram, and <paramref name="creditPeerId"/> as the attacker — or
	/// nobody's, with no kill counted. <c>damage</c>, <c>kill</c>, <c>unit_lost</c>, the
	/// driver's marker and kill count are then the ordinary ones, and
	/// <c>vehicle_rammed</c> records the speed.
	/// </summary>
	public void RamUnit(Unit unit, int vehicleSlot, int creditPeerId, float impactSpeed, uint tick)
	{
		if (unit == null || !unit.IsAlive)
		{
			return;
		}

		PlayerCombat attacker = creditPeerId != 0 ? Find(creditPeerId) : null;
		int ownerId = attacker != null ? OwnerId.ForPeer(creditPeerId) : OwnerId.None;
		Vector3 at = unit.GlobalPosition;
		DamageUnit(unit, unit.Health, explosive: true, vehicleScale: 1f, attacker, ownerId, WeaponCatalog.Ram, tick);
		AgentEventBus.Emit(AgentEventKind.VehicleRammed, tick, vehicleSlot, unit.UnitId, attacker?.PeerId ?? 0,
			impactSpeed, at.X, at.Z);
		GD.Print($"[combat] {UnitCatalog.NameOf(unit.DefinitionId)} {unit.UnitId} run over at {impactSpeed:0.0} m/s by"
			+ $" the vehicle in slot {vehicleSlot}, credited to {DescribeOwner(ownerId)}");
	}

	/// <summary>
	/// Applies a hit to a structure (docs/NETCODE.md §10.5). Like a unit's, it costs
	/// nobody a ticket; unlike a unit's, what it takes depends on what it was hit
	/// with, and the stream records what it actually took. Knocking one down counts
	/// as a kill, because it is the strategist's points destroyed.
	/// </summary>
	private HitFlags DamageStructure(Structure structure, float amount, bool explosive, float structureScale,
		PlayerCombat attacker, int attackerOwnerId, byte weapon, uint tick)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null || structure == null || structure.IsDestroyed || amount <= 0f)
		{
			return HitFlags.None;
		}

		bool killed = units.DamageStructure(structure, amount, explosive, structureScale, attackerOwnerId, tick,
			out float dealt);
		if (dealt <= 0f)
		{
			// Armour that took nothing (docs/NETCODE.md §10.6). No hit marker and no
			// damage record: a marker would tell the rifleman they were doing
			// something, and a stream of zero-damage records is noise a reward
			// function would have to learn to ignore.
			return HitFlags.None;
		}

		ConfirmHit(attacker, null, killed);

		if (killed && attacker != null)
		{
			attacker.Kills++;
		}

		if (AgentEventBus.Active != null)
		{
			int victimId = structure.ShooterId;
			AgentEventBus.Emit(AgentEventKind.Damage, tick, attackerOwnerId, victimId, weapon, dealt,
				structure.Health, d: AgentEventSchema.NoRegion);
			if (killed)
			{
				float range = attacker?.Character == null
					? 0f
					: attacker.Character.SimPosition.DistanceTo(structure.Pose.Base);
				AgentEventBus.Emit(AgentEventKind.Kill, tick, attackerOwnerId, victimId, weapon, range,
					AgentEventSchema.NoRoundsFired);
			}
		}

		if (killed)
		{
			GD.Print($"[combat] {StructureCatalog.NameOf(structure.Kind)} {structure.Slot} destroyed by"
				+ $" {DescribeOwner(attackerOwnerId)}");
		}

		return killed ? HitFlags.Killed : HitFlags.None;
	}

	/// <summary>
	/// Applies damage to a unit. Unlike a player's death this costs no ticket — the
	/// ground force's pool is theirs, and a unit is already paid for out of the
	/// strategist's points. What it takes depends on what it was hit with, as a
	/// structure's does: a tank takes nothing from a bullet (docs/NETCODE.md §10.6).
	/// </summary>
	private HitFlags DamageUnit(Unit unit, float amount, bool explosive, float vehicleScale, PlayerCombat attacker,
		int attackerOwnerId, byte weapon, uint tick)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null || unit == null || !unit.IsAlive || amount <= 0f)
		{
			return HitFlags.None;
		}

		bool killed = units.Damage(unit, amount, explosive, vehicleScale, attackerOwnerId, tick, out float dealt);
		if (dealt <= 0f)
		{
			// Armour that took nothing, as for a structure above.
			return HitFlags.None;
		}

		ConfirmHit(attacker, null, killed);

		if (killed && attacker != null)
		{
			attacker.Kills++;
		}

		// Only written down here: its riders are taken out after the projectile step,
		// once every kill of the tick is in (ResolveWrecks).
		if (killed && unit.Cargo is { IsEmpty: false } && _wreckCount < _wrecks.Length)
		{
			_wrecks[_wreckCount++] = new Wreck
			{
				VehicleId = unit.UnitId,
				AttackerOwnerId = attackerOwnerId,
				Weapon = weapon,
				// Measured for an aircraft, as the last tick's ray found it; nought for
				// anything that does not fly (docs/VEHICLES.md V-D7).
				HeightAboveGround = unit.HeightAboveGround,
			};
		}

		// A unit is named on the stream the way a projectile names it: one signed id
		// across both spaces, units in the negative half (see OwnerId). A ground
		// policy shoots units far more often than it shoots people, so a stream that
		// only recorded player damage would be a stream nothing could learn from.
		if (AgentEventBus.Active != null)
		{
			int victimId = OwnerId.ForUnit(unit.UnitId);
			AgentEventBus.Emit(AgentEventKind.Damage, tick, attackerOwnerId, victimId, weapon, dealt,
				unit.Health, d: AgentEventSchema.NoRegion);
			if (killed)
			{
				AgentEventBus.Emit(AgentEventKind.Kill, tick, attackerOwnerId, victimId, weapon,
					UnitSeparation(attacker, unit), AgentEventSchema.NoRoundsFired);
			}
		}

		return killed ? HitFlags.Killed : HitFlags.None;
	}

	/// <summary>
	/// Takes the riders out of every vehicle destroyed this tick with anybody aboard
	/// (docs/VEHICLES.md §5.5, V-D7). A wreck on the ground throws them out round it,
	/// each dealt half its maximum health as explosive damage; one higher than
	/// <see cref="Cargo.WreckSurvivableHeightMeters"/> kills them all, as does a wreck
	/// with no clear place for one. The damage goes through <see cref="DamageUnit"/> in
	/// the killer's name — so <c>Damage</c>, <c>Kill</c> and <c>unit_lost</c> are the
	/// ordinary ones — with the killer when they are still a player on the roster;
	/// one who has left, or a unit or a structure, gets no kill and no marker. No hit
	/// message is broadcast: no round hit them.
	///
	/// Riders are invisible to the segment queries and the splash loop, so the blast
	/// that destroyed the vehicle cannot also touch them.
	/// </summary>
	private void ResolveWrecks(uint tick)
	{
		UnitManager units = UnitManager.Instance;
		for (int w = 0; units != null && w < _wreckCount; w++)
		{
			Wreck wreck = _wrecks[w];
			Unit vehicle = units.Find(wreck.VehicleId);
			if (vehicle?.Cargo == null)
			{
				continue;
			}

			PlayerCombat attacker = OwnerId.IsPeer(wreck.AttackerOwnerId)
				? Find(OwnerId.PeerOf(wreck.AttackerOwnerId))
				: null;
			bool survivable = !Cargo.WreckKillsAll(wreck.HeightAboveGround);

			while (!vehicle.Cargo.IsEmpty)
			{
				Unit rider = units.EjectFromWreck(vehicle, vehicle.Cargo[0], survivable, tick, out bool placed);
				if (rider == null)
				{
					continue;
				}

				float damage = placed ? Cargo.WreckDamage(rider.Definition?.MaxHealth ?? 100f) : rider.Health;
				DamageUnit(rider, damage, explosive: true, vehicleScale: 1f, attacker, wreck.AttackerOwnerId,
					wreck.Weapon, tick);
			}
		}

		_wreckCount = 0;
	}

	/// <summary>Forgets every wreck not yet resolved: the field they were on is being cleared.</summary>
	public void ClearWrecks()
	{
		_wreckCount = 0;
		_crewWreckCount = 0;
	}

	/// <summary>How far the shooter was from a unit it killed. Zero when a unit or the world did it.</summary>
	private static float UnitSeparation(PlayerCombat attacker, Unit unit) =>
		attacker?.Character == null || unit == null
			? 0f
			: attacker.Character.SimPosition.DistanceTo(unit.GlobalPosition);

	/// <summary>
	/// Applies damage and, if that killed the victim, spends a ticket for it.
	///
	/// The hit lands on <paramref name="region"/> (docs/LOADOUT_V2.md §5.1, LR-D8): a round's
	/// contact where it struck, a swing and a blast the torso. It is multiplied for the
	/// region — the head × 2.15, the neck × 1.5 — and the piece over that region takes its
	/// share first (§4.2): of a bullet or a swing kept by the round's
	/// <paramref name="penetration"/> against the piece's class (LR-D9), or half that of
	/// anything <paramref name="explosive"/> — a round that explodes, on contact or by its
	/// blast — whatever it penetrates. What is left reaches health. A torso hit of
	/// penetration 1 is today's vest rule exactly, which is what every call site that names
	/// no region gets.
	///
	/// <paramref name="attackerOwnerId"/> is carried alongside
	/// <paramref name="attacker"/> because a unit has no <see cref="PlayerCombat"/>:
	/// it is null for every round a unit fires, and a kill log that called all of
	/// those "the world" would make the one record M8 derives its per-round CSV from
	/// useless the moment the strategist starts winning.
	/// </summary>
	private HitFlags Damage(PlayerCombat victim, float amount, bool explosive, PlayerCombat attacker,
		int attackerOwnerId, byte weapon, uint tick, HitRegion region = HitRegion.Torso,
		float penetration = ProjectileStats.DefaultPenetration)
	{
		if (victim == null || !victim.IsAlive || amount <= 0f)
		{
			return HitFlags.None;
		}

		int healthBefore = victim.Health;
		int armourBefore = victim.Armour.Points;
		float hit = amount * HitRegions.Multiplier(region);
		float lost = BodyArmour.Absorb(ref victim.Armour, region, amount, penetration, explosive);

		// Zero is "never" to the resupply's lockout, so a hit on tick 0 is recorded as tick 1.
		victim.LastDamagedTick = Math.Max(tick, 1u);
		bool killed = victim.ApplyDamage(lost);

		// The hit as this screen's own player feels it, on a listen host or offline
		// (docs/HURT_FEEDBACK.md §4); a client's is its player record's, in ApplySnapshot.
		if (victim == Local)
		{
			victim.Character?.PresentHurt(HurtFeedback.Severity(healthBefore - victim.Health,
				armourBefore - victim.Armour.Points, killed));
		}

		// Confirmed even when the vest took all of it: the shooter did something.
		ConfirmHit(attacker, victim, killed);

		// The event stream is what a trainer derives its own reward from, and what
		// M8's per-round CSV is written out of (docs/AGENT_API.md §8). It costs a
		// null check on a round nobody has attached to. The amount is health lost,
		// which is what a reward reads; the armour's share is beside it, out of the hit as
		// the region multiplied it, and where it landed and what it penetrates after that.
		if (AgentEventBus.Active != null)
		{
			float range = Separation(attacker, victim);
			AgentEventBus.Emit(AgentEventKind.Damage, tick, attackerOwnerId, victim.PeerId, weapon,
				lost, victim.Health, hit - lost, (int)region, penetration);
			if (killed)
			{
				AgentEventBus.Emit(AgentEventKind.Kill, tick, attackerOwnerId, victim.PeerId, weapon, range,
					victim.PrimaryRoundsThisLife);
			}
		}

		if (!killed)
		{
			return HitFlags.None;
		}

		victim.Deaths++;
		victim.RespawnTick = tick + (uint)WeaponStats.SecondsToTicks(_gameMode.RespawnSeconds);
		victim.Character?.SetDeadPresentation(true, killed: true);
		victim.History.Clear();

		if (attacker != null && attacker != victim)
		{
			attacker.Kills++;
		}

		// A strategist has no body on the field, so every player death is a
		// ground-force death and costs the pool a ticket.
		Match.RegisterGroundDeath(tick);

		// Whether the life ended with nothing left for the primary, magazine or pouches: what
		// a kit is sized against (docs/LOADOUT.md L0, L7).
		WeaponState primary = victim.Weapons[SimConfig.LargeSlot];
		bool dry = !primary.IsEmpty && primary.Ammo <= 0 && primary.Reserve == 0;
		GD.Print($"[combat] peer {victim.PeerId} killed by {DescribeOwner(attackerOwnerId)}"
			+ $" | tickets {Match.GroundTickets}"
			+ $" | {WeaponCatalog.NameOf(victim.Loadout.Large)} {victim.PrimaryRoundsThisLife} rounds this life"
			+ (dry ? ", dry" : string.Empty));
		LogLife(victim, "death", dry, tick);
		return HitFlags.Killed;
	}

	// ---- LR0's hit spread (docs/LOADOUT_V2.md §11) --------------------------

	/// <summary>
	/// Every bullet that strikes a player this round, binned by shooter, pose and height
	/// (LR0, D1): printed at the round's end and cleared. Blasts and explosive contacts are
	/// not counted — a blast has no point on the body.
	/// </summary>
	public HitSpreadCounter HitSpread { get; } = new();

	/// <summary>
	/// Where <c>GDPYR_HIT_LOG</c> names a file, each counted hit, each ground life's end, each
	/// round's end and each agent reset is appended to it as one JSON line: LR0's probe reads
	/// that file. Off
	/// unless the variable is set; a server with no such variable writes nothing.
	/// </summary>
	private System.IO.StreamWriter _hitLog;

	private bool _hitLogOpened;

	/// <summary>
	/// The region a round that struck <paramref name="victim"/> at <paramref name="point"/> on
	/// <paramref name="tick"/> landed on (docs/LOADOUT_V2.md §5.1, LR-D8): the hit in the body's
	/// own frame — the capsule recorded that tick, the body's origin, facing and pose — read
	/// against the mannequin's bones (<see cref="HitRegions.Of(in HitCapsule, Vector3, float, Vector3, HitPose)"/>).
	/// The torso for a body that cannot be read, which is today's rule.
	/// </summary>
	private static HitRegion RegionOf(PlayerCombat victim, Vector3 point, uint tick)
	{
		fps_controller body = victim.Character;
		return body != null && victim.History.TrySample(tick, out HitCapsule capsule)
			? HitRegions.Of(capsule, body.HitOrigin, body.Yaw, point, body.HitPose)
			: HitRegion.Torso;
	}

	private void RecordHit(PlayerCombat victim, Vector3 point, PlayerCombat attacker, byte weapon, uint tick)
	{
		fps_controller body = victim.Character;
		if (body == null || !victim.History.TrySample(tick, out HitCapsule capsule))
		{
			return;
		}

		HitSample sample = HitSample.Of(capsule, body.HitOrigin, body.Yaw, point, body.HitPose,
			attacker != null ? HitShooter.Player : HitShooter.Unit, weapon);
		HitSpread.Record(sample);
		WriteHitLog(sample.ToJson(tick, victim.PeerId));
	}

	/// <summary>A ground life's end in the hit log: its primary and the rounds it fired (LR0's rounds per life by role).</summary>
	private void LogLife(PlayerCombat combat, string kind, bool dry, uint tick)
	{
		if (HitLog == null)
		{
			return;
		}

		WriteHitLog(string.Create(System.Globalization.CultureInfo.InvariantCulture,
			$"{{\"kind\":\"{kind}\",\"tick\":{tick},\"victim\":{combat.PeerId},"
			+ $"\"primary\":\"{WeaponCatalog.NameOf(combat.Loadout.Large)}\","
			+ $"\"rounds\":{combat.PrimaryRoundsThisLife},\"dry\":{(dry ? "true" : "false")}}}"));
	}

	/// <summary>At a round's end: the counter to the log, the lives still running as censored ones, a marker line.</summary>
	private void EndHitSpread(uint tick)
	{
		GD.Print($"[combat] {HitSpread.Summary()}");
		HitSpread.Clear();
		if (HitLog == null)
		{
			return;
		}

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat combat = _ordered[i];
			if (combat.IsAlive)
			{
				WeaponState primary = combat.Weapons[SimConfig.LargeSlot];
				LogLife(combat, "alive", !primary.IsEmpty && primary.Ammo <= 0 && primary.Reserve == 0, tick);
			}
		}

		WriteHitLog($"{{\"kind\":\"round_end\",\"tick\":{tick}}}");
	}

	private System.IO.StreamWriter HitLog
	{
		get
		{
			if (!_hitLogOpened)
			{
				_hitLogOpened = true;
				string path = System.Environment.GetEnvironmentVariable("GDPYR_HIT_LOG");
				if (!string.IsNullOrEmpty(path))
				{
					_hitLog = new System.IO.StreamWriter(path, append: true) { AutoFlush = true };
					GD.Print($"[combat] hit log: {path}");
				}
			}

			return _hitLog;
		}
	}

	private void WriteHitLog(string line) => HitLog?.WriteLine(line);

	/// <summary>
	/// How far apart two players were, for the kill record. Zero when the attacker
	/// was a unit or the world, which is the same "unknown" a null attacker means
	/// everywhere else on the stream.
	/// </summary>
	private static float Separation(PlayerCombat attacker, PlayerCombat victim)
	{
		if (attacker?.Character == null || victim?.Character == null)
		{
			return 0f;
		}

		return attacker.Character.SimPosition.DistanceTo(victim.Character.SimPosition);
	}

	/// <summary>Names whatever fired a round, for the server log.</summary>
	private string DescribeOwner(int ownerId)
	{
		if (OwnerId.IsUnit(ownerId))
		{
			ushort unitId = OwnerId.UnitOf(ownerId);
			return $"{UnitCatalog.NameOf(UnitManager.Instance?.Find(unitId)?.DefinitionId ?? 0)} {unitId}";
		}

		if (OwnerId.IsDefense(ownerId))
		{
			DefenseMount mount = UnitManager.Instance?.Defenses.OwnerOf(ownerId);
			return mount != null ? $"barracks {mount.Kind.ToString().ToLowerInvariant()} {mount.Name}" : "a barracks";
		}

		if (OwnerId.IsStructure(ownerId))
		{
			Structure structure = UnitManager.Instance?.StructureOf(ownerId);
			return structure != null
				? $"{StructureCatalog.NameOf(structure.Kind)} {structure.Slot}"
				: "a structure";
		}

		return OwnerId.IsPeer(ownerId) ? $"peer {OwnerId.PeerOf(ownerId)}" : "the world";
	}

	private void ServerRespawns(uint tick)
	{
		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat combat = _ordered[i];

			// A strategist is never alive and never comes back: they have no body on
			// the field to put anywhere (see PlayerCombat.IsAlive). Neither does
			// somebody who has not said which of the two they want yet — the clock
			// that brings a body back is started by their answer, not by a timer.
			if (combat.Team == Team.Strategist || combat.AwaitingRole || combat.IsAlive
				|| tick < combat.RespawnTick)
			{
				continue;
			}

			// A round that is over does not put anyone back on the field; they come
			// back together when the next one starts.
			if (Match.Phase == RoundPhase.Ended)
			{
				continue;
			}

			Respawn(combat, tick);
		}
	}

	/// <summary>
	/// The weapon lockers' resupply (docs/LOADOUT.md L-D7, §5.4): every living
	/// ground-force player whose feet are within a metre of a locker's footprint is
	/// topped up to their kit at <see cref="LockerSupply.Step"/>'s pace — rounds, grenades
	/// and the vest, not health — and given nothing while anything has hurt them in the
	/// last three seconds. A rule of the game, not of the use key: a person, a bot and a
	/// policy standing there are resupplied alike. What it gave reaches every client in
	/// the player record, so nothing is sent for it.
	/// </summary>
	private void ServerResupply(uint tick)
	{
		EmplacementManager lockers = EmplacementManager.Instance;
		if (lockers == null || lockers.LockerCount == 0)
		{
			return;
		}

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat combat = _ordered[i];

			// Nothing from the locker reaches a crew vehicle's seat (docs/GROUND_VEHICLES.md §6.4).
			if (!combat.IsAlive || combat.Character == null
				|| CrewVehicleManager.Instance?.IsSeated(combat.PeerId) == true
				|| !LockerSupply.InReach(lockers.LockerDistance(combat.Character.SimPosition)))
			{
				continue;
			}

			SupplyGiven given = combat.TakeResupply(tick);
			if (!given.Any)
			{
				continue;
			}

			_resupplied.Add(combat.PeerId);
			RoundsResupplied += given.Rounds;
			PistolRoundsResupplied += given.PistolRounds;
			GrenadesResupplied += given.Grenades;
			ArmourResupplied += given.ArmourPoints;
			AgentEventBus.Emit(AgentEventKind.Resupply, tick, combat.PeerId, given.Rounds, given.Grenades,
				given.ArmourPoints, LockerSupply.TicksSinceHurt(tick, combat.LastDamagedTick), given.PistolRounds);
		}
	}

	private void Respawn(PlayerCombat combat, uint tick)
	{
		if (combat.Team == Team.Strategist)
		{
			return;
		}

		combat.Respawn();
		combat.History.Clear();
		combat.Character?.SetDeadPresentation(false);
		PlayerManager.Instance?.TeleportToSpawn(combat.PeerId, combat.Deaths);
		GD.Print($"[combat] peer {combat.PeerId} respawned with {WeaponCatalog.Describe(combat.Loadout)}");
	}

	private void ServerRound(uint tick)
	{
		switch (Match.Phase)
		{
			// Nothing counts until somebody is on the field, so the round starts on the
			// first player rather than on the server's first tick — and a player who
			// is still looking at the role menu is not on it yet (docs/NETCODE.md §7).
			case RoundPhase.Warmup when Teams.ReadyCount > 0:
				int startingPoints = NextRoundStrategistPoints >= 0
					? NextRoundStrategistPoints
					: _gameMode.StrategistTickets;
				NextRoundStrategistPoints = -1;
				Match.Start(tick, _gameMode.GroundForceTickets, startingPoints,
					_gameMode.RoundDurationMinutes * 60 * SimConfig.TickRate, _gameMode.StrategistBaseline);
				AgentEventBus.Emit(AgentEventKind.RoundStart, tick, RoundSeed, Match.GroundTickets,
					Match.StrategistPoints, _gameMode.RoundDurationMinutes);
				GD.Print($"[match] round live | tickets {Match.GroundTickets}"
					+ $" | points {Match.StrategistPoints}"
					+ $" | baseline {Match.Baseline.PointsPerMinute:0}/min"
					+ $" | {_gameMode.RoundDurationMinutes} minutes");
				break;

			// The round ends on the clock or on the last ticket (Damage()), and in no
			// other way: the strategist directs the waves and cannot be bankrupted out of
			// the round, because the baseline always pays for another one
			// (docs/IMPLEMENTATION_PLAN.md §M5).
			case RoundPhase.Live:
				Match.PayBaseline(tick);
				Match.Advance(tick);
				break;
		}

		if (Match.Phase != RoundPhase.Ended)
		{
			return;
		}

		// A round ends on the clock here, or on the last ticket inside Damage(). The
		// intermission is armed off the phase so that both routes go through one path.
		if (!_intermissionArmed)
		{
			_intermissionArmed = true;
			_intermissionEndTick = tick + (uint)WeaponStats.SecondsToTicks(_gameMode.IntermissionSeconds);
			PublishScoreboard(tick, 0);
			AgentEventBus.Emit(AgentEventKind.RoundEnd, tick, (int)Match.Outcome, Match.GroundTickets,
				UnitManager.Instance?.UnitsLost ?? 0, _summary.Minutes,
				UnitManager.Instance?.UnitsProduced ?? 0);
			EndHitSpread(tick);
			GD.Print($"[match] round over: {Match.Outcome} | winner {Match.Winner?.ToString() ?? "nobody"}"
				+ $" | tickets {Match.GroundTickets} | deaths {Match.GroundDeaths} | kits taken {KitsTaken}"
				+ $" | resupplied {PlayersResupplied} players: {RoundsResupplied} rounds, {GrenadesResupplied} grenades,"
				+ $" {ArmourResupplied} armour"
				+ $" | next round in {_gameMode.IntermissionSeconds:0}s");
			return;
		}

		if (tick < _intermissionEndTick)
		{
			return;
		}

		// A server told its next map plays no next round on this one: the round in progress is over,
		// and the process goes, for its supervisor to start it on that map (docs/LEVEL_EDITOR.md §9.5).
		if (NetworkManager.Instance?.MapTransfer?.LeaveForNextMap("the round is over") == true)
		{
			return;
		}

		RestartRound(tick);
	}

	/// <summary>
	/// Wipes the field and puts the round back in warmup, which the next tick with
	/// anybody on it turns live again.
	///
	/// Extracted from the intermission so that the agent API's <c>reset</c> and the
	/// clock arrive at the same state by the same path (docs/AGENT_API.md §7.1): a
	/// training loop that reset the round through a shortcut would eventually be
	/// training against a round shape no playtest ever produces.
	/// </summary>
	private void RestartRound(uint tick)
	{
		_intermissionArmed = false;
		_scoreCount = 0;
		KitsTaken = 0;
		_resupplied.Clear();
		RoundsResupplied = 0;
		GrenadesResupplied = 0;
		ArmourResupplied = 0;
		PistolRoundsResupplied = 0;
		Match.Reset();
		_projectiles.Clear();
		_explosions?.Clear();
		_sounds?.Clear();
		_muzzles?.Clear();
		Visibility.Clear();
		Smoke.Clear();
		DroneStrikes = 0;
		DroneStrikeKills = 0;
		Stabs = 0;
		StabKills = 0;
		Economy.Reset();
		ResetDrones();
		SendNodeState(0);
		EmplacementManager.Instance?.ResetAll();
		UnitManager.Instance?.ClearUnits();

		// A data map's structures stand when a round starts, every round (docs/LEVEL_EDITOR.md §6.5).
		UnitManager.Instance?.PlaceMapStructures();

		// Every crew vehicle off the field, its riders put down where they sat before the
		// respawns below put them back on their spawns, and both kinds ready at the kiosk
		// (docs/GROUND_VEHICLES.md §6.6).
		CrewVehicleManager.Instance?.ResetRound(tick);

		// A fresh round asks the people here which side they want to play it on,
		// before anybody is put back on the field (docs/IMPLEMENTATION_PLAN.md §M3).
		// The bots are not asked and are simply put back; the director will re-plan
		// the seats around whatever the people choose.
		Teams.RequireChoiceFromPeople();

		for (int i = 0; i < _ordered.Count; i++)
		{
			// A fresh round is a fresh scoreboard. Without this the table published at
			// the end of round two carries round one's kills, and every player
			// respawns at their own spawn point offset by a death count from a round
			// that is over — so no two rounds even start in the same places.
			_ordered[i].Kills = 0;
			_ordered[i].Deaths = 0;

			if (Teams.AwaitingChoice(_ordered[i].PeerId))
			{
				RequireRoleChoice(_ordered[i]);
				continue;
			}

			Respawn(_ordered[i], tick);
		}
	}

	/// <summary>
	/// Ends the round now and starts a fresh one — what the agent API's
	/// <c>reset</c> does (docs/AGENT_API.md §7.1).
	///
	/// A live round is ended as undecided and its scoreboard is published, so a
	/// policy's episode terminates with the same <c>RoundSummary</c> a human's
	/// would; a round already over skips straight past the intermission. Server
	/// only, and never reachable from a client: the one caller is the agent socket,
	/// which the deploy unit never opens.
	/// </summary>
	public void ServerResetRound(uint tick)
	{
		if (Match.Phase == RoundPhase.Live)
		{
			Match.End(tick, RoundOutcome.Undecided);
			PublishScoreboard(tick, 0);
			AgentEventBus.Emit(AgentEventKind.RoundEnd, tick, (int)Match.Outcome, Match.GroundTickets,
				UnitManager.Instance?.UnitsLost ?? 0, Match.ElapsedTicks(tick) / (float)SimConfig.TickRate / 60f,
				UnitManager.Instance?.UnitsProduced ?? 0);
			EndHitSpread(tick);
		}

		GD.Print($"[match] round reset by the agent api at tick {tick}");
		WriteHitLog($"{{\"kind\":\"reset\",\"tick\":{tick}}}");
		RestartRound(tick);
	}

	// ---- the scoreboard (docs/IMPLEMENTATION_PLAN.md §M5) -------------------

	/// <summary>
	/// The table the round ended on: one row per player, plus what the round cost
	/// both sides. Valid on every peer once the round is over.
	/// </summary>
	public ReadOnlySpan<ScoreEntry> Scores => _scores.AsSpan(0, _scoreCount);

	public RoundSummary Summary => _summary;

	/// <summary>
	/// The label the agent API's <c>reset</c> put on this episode
	/// (docs/AGENT_API.md §7.1). It is carried on <c>round_start</c> and in the
	/// trace; the simulation consumes no global seed, because it has no RNG of its
	/// own to seed (docs/AGENT_API.md §1.2).
	/// </summary>
	public int RoundSeed { get; set; }

	/// <summary>
	/// The strategist's balance at the start of the next round, in place of the game mode's,
	/// when the agent API's <c>reset</c> named one (docs/AGENT_API.md §7.1, §9.1); -1 for the
	/// game mode's. Spent by the round it starts, so a later round starts as the mode says.
	/// Harness-only: a scenario is a laboratory, not a round.
	/// </summary>
	public int NextRoundStrategistPoints { get; set; } = -1;

	/// <summary>
	/// Builds the scoreboard and sends it. Kills and deaths are server-side counters
	/// the whole round — nothing else puts them on the wire — so this one reliable
	/// message at the end is where a client learns them.
	///
	/// <paramref name="peerId"/> of 0 broadcasts; anything else is a peer that
	/// joined after the round ended and needs the table that is on everyone else's
	/// screen.
	/// </summary>
	private void PublishScoreboard(uint tick, int peerId)
	{
		if (peerId == 0)
		{
			CaptureScores(tick);
		}

		if (_scoreCount == 0 || !Multiplayer.HasMultiplayerPeer() || Multiplayer.GetPeers().Length == 0)
		{
			return;
		}

		byte[] payload = ScoreboardCodec.Encode(_summary, Scores);

		if (peerId == 0)
		{
			Rpc(MethodName.ServerRoundSummary, payload);
			NetworkManager.Instance?.Stats.RecordSent(payload.Length * Multiplayer.GetPeers().Length);
			return;
		}

		RpcId(peerId, MethodName.ServerRoundSummary, payload);
		NetworkManager.Instance?.Stats.RecordSent(payload.Length);
	}

	/// <summary>
	/// Fills the local table from the roster. The server does this for itself as
	/// well as for the wire: a listen host sends itself nothing, and its scoreboard
	/// has to come from somewhere.
	/// </summary>
	private void CaptureScores(uint tick)
	{
		UnitManager units = UnitManager.Instance;

		_scoreCount = 0;
		for (int i = 0; i < _ordered.Count && _scoreCount < ScoreboardCodec.MaxEntries; i++)
		{
			PlayerCombat player = _ordered[i];
			_scores[_scoreCount++] = new ScoreEntry
			{
				PeerId = player.PeerId,
				Kills = (short)Mathf.Clamp(player.Kills, short.MinValue, short.MaxValue),
				Deaths = (short)Mathf.Clamp(player.Deaths, short.MinValue, short.MaxValue),
				Team = player.Team,
				IsBot = BotRoster.IsBot(player.PeerId),
			};
		}

		_summary = new RoundSummary
		{
			Outcome = (byte)Match.Outcome,
			GroundTickets = (short)Mathf.Clamp(Match.GroundTickets, short.MinValue, short.MaxValue),
			StrategistPoints = Match.StrategistPoints,
			UnitsBuilt = (ushort)Mathf.Clamp(units?.UnitsProduced ?? 0, 0, ushort.MaxValue),
			UnitsLost = (ushort)Mathf.Clamp(units?.UnitsLost ?? 0, 0, ushort.MaxValue),
			RoundTicks = Match.ElapsedTicks(tick),
		};
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerRoundSummary(byte[] payload)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net == null || !net.IsClient)
		{
			return;
		}

		net.Stats.RecordReceived(payload.Length);

		if (ScoreboardCodec.TryDecode(payload, _scores, out RoundSummary summary, out int count))
		{
			_summary = summary;
			_scoreCount = count;
		}
	}

	// ---- teams (docs/IMPLEMENTATION_PLAN.md §M3) ----------------------------

	/// <summary>
	/// Asks the server for a side. Applied immediately when this process is the
	/// authority; a client finds out what it got from the next snapshot's team bit,
	/// which is a frame or two and no new message.
	/// </summary>
	public void RequestTeam(Team team)
	{
		if (Local == null)
		{
			return;
		}

		// The menu closes on the click rather than a round trip later. The answer it
		// is closing on may still be corrected — a full strategist's chair lands on
		// the ground — but that correction arrives as a team bit the HUD reads, not as
		// a second menu (docs/NETCODE.md §7).
		LocalAwaitingRole = false;

		// The kit kept in user://loadouts.cfg goes first, as the next spawn's (docs/LOADOUT_V2.md
		// LR-D24, D60), so the spawn the side brings is the kit built in the main menu: both
		// requests are reliable on one channel, so the server has the kit before the side.
		if (team == Team.GroundForce && LoadoutLibrary.SendOnJoin)
		{
			RequestLoadout(LoadoutLibrary.Current);
		}

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			// The hold is the server's to lift, and it lifts it in the snapshot that
			// brings the health back. Clearing the mirror here only stops the client
			// from holding itself for a round trip longer than the server does.
			Local.AwaitingRole = false;
			RpcId(1, MethodName.ClientSelectTeam, (byte)team);
			return;
		}

		AssignTeam(Local.PeerId, team);
	}

	/// <summary>
	/// Whether the local player can open the loadout screen now (docs/LOADOUT_V2.md §7.5): on
	/// the ground force, a side picked, the round not over. The pause menu's row asks.
	/// </summary>
	public bool CanOpenLoadout => Local is { Team: Team.GroundForce, Character: not null } && !LocalAwaitingRole
		&& Match.Phase != RoundPhase.Ended && _hud != null;

	/// <summary>The pause menu's Loadout row: the screen, in take-now mode within a locker's reach, else next-spawn.</summary>
	public void OpenLoadoutScreen()
	{
		if (CanOpenLoadout)
		{
			_hud.OpenLoadout(Local);
		}
	}

	/// <summary>
	/// True while this process's own player owes an answer to the role menu
	/// (<see cref="Ui.RoleSelect"/>).
	///
	/// A client's copy of a question the server asked, kept here rather than on
	/// <see cref="PlayerCombat"/> because the question can arrive before the client
	/// has a character to hang it on: the server registers a peer, and therefore asks
	/// it, inside the same spawn it is about to announce.
	/// </summary>
	public bool LocalAwaitingRole { get; private set; }

	/// <summary>
	/// Server-side: takes a player off the field and asks which side they want
	/// (docs/IMPLEMENTATION_PLAN.md §M3). Done when they join and again when a round
	/// starts, so that the sides are picked per round rather than per connection.
	///
	/// A bot is never asked — <see cref="TeamService.RequireChoice"/> refuses to ask
	/// one — so this is only ever reached for a person.
	/// </summary>
	private void RequireRoleChoice(PlayerCombat combat)
	{
		combat.HoldForRoleChoice();
		combat.History.Clear();
		combat.Character?.SetDeadPresentation(true);

		if (combat == Local)
		{
			// A listen host or an offline round: the question and the menu are in the
			// same process, so there is nothing to send.
			LocalAwaitingRole = true;
			return;
		}

		if (Multiplayer.HasMultiplayerPeer() && !BotRoster.IsBot(combat.PeerId))
		{
			RpcId(combat.PeerId, MethodName.ServerRequestRoleChoice);
		}
	}

	/// <summary>
	/// Server -> one peer: pick a side. Reliable, and the only message the role menu
	/// needed — the answer comes back as the team request that already existed, and
	/// the consequences of it ride the snapshot's health and team bits.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerRequestRoleChoice()
	{
		if (NetworkManager.Instance is not { IsClient: true })
		{
			return;
		}

		LocalAwaitingRole = true;

		// The character predicts nothing while it is being held, which is what the
		// server is doing to it. Without this the client would predict a couple of
		// ticks of walking before the first snapshot said otherwise.
		if (Local != null)
		{
			Local.AwaitingRole = true;
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSelectTeam(byte team)
	{
		if (NetworkManager.Instance is { IsServer: true })
		{
			// Anything but a known team reads as the ground force, which is where a
			// client that sends nonsense belongs (docs/NETCODE.md §1).
			AssignTeam(Multiplayer.GetRemoteSenderId(),
				team == (byte)Team.Strategist ? Team.Strategist : Team.GroundForce);
		}
	}

	/// <summary>
	/// Puts a peer on a side without them having asked, and reports what they got.
	///
	/// This is how a computer player takes a seat (docs/IMPLEMENTATION_PLAN.md
	/// §M3.5): a bot has no client to send <see cref="ClientSelectTeam"/> from, but
	/// it is a peer in every other respect and goes through the same assignment,
	/// the same strategist cap and the same body handling as a person.
	/// </summary>
	public Team ServerAssignTeam(int peerId, Team team)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			return TeamOf(peerId);
		}

		return AssignTeam(peerId, team);
	}

	/// <summary>
	/// Server-side: puts a peer on a side, subject to the strategist cap, and makes
	/// their body match. Going up takes the body off the field; coming back down
	/// puts a fresh one on it. Returns the side they ended up on.
	/// </summary>
	private Team AssignTeam(int peerId, Team requested)
	{
		PlayerCombat combat = Find(peerId);
		if (combat == null)
		{
			return Team.GroundForce;
		}

		// A computer strategist holding the last chair stands up for a person who
		// wants it. Bots never do this for each other — the fill policy already
		// accounts for the cap, and a bot evicting a bot would be a loop
		// (docs/IMPLEMENTATION_PLAN.md §M3.5).
		if (requested == Team.Strategist && !BotRoster.IsBot(peerId) && !Teams.CanJoin(peerId, requested))
		{
			PlayerManager.Instance?.Bots?.YieldSeat(Team.Strategist);
		}

		// An answer to the role menu is an assignment like any other, but it is also
		// the thing that puts a body back on the field — so it must not take the
		// early-out below just because the side it picked is the side the player was
		// already filed under (docs/IMPLEMENTATION_PLAN.md §M3).
		bool wasAwaiting = combat.AwaitingRole;

		Team granted = Teams.Assign(peerId, requested);
		if (granted == combat.Team && !wasAwaiting)
		{
			return granted;
		}

		combat.AwaitingRole = false;
		combat.Team = granted;
		combat.History.Clear();

		if (granted == Team.Strategist)
		{
			combat.Character?.SetDeadPresentation(true);
		}
		else
		{
			// Back on the ground with a full magazine and whatever they last chose,
			// at a spawn point rather than wherever the body was parked.
			combat.Respawn();
			combat.Character?.SetDeadPresentation(false);
			PlayerManager.Instance?.TeleportToSpawn(peerId, combat.Deaths);
		}

		GD.Print($"[match] {BotRoster.NameOf(peerId)} is now {granted}"
			+ $" ({Teams.StrategistCount}/{Teams.StrategistCap} strategists)");
		return granted;
	}

	// ---- client ------------------------------------------------------------

	/// <summary>
	/// Runs the local player's weapons for a predicted tick. Identical to the
	/// server's step over the identical frame, which is what makes the tracer and
	/// the ammo count it produces the same ones the server will confirm
	/// (docs/NETCODE.md §4.3).
	/// </summary>
	public void ClientSimulateLocal(in InputContext input, uint tick)
	{
		PlayerCombat combat = Local;
		if (combat?.Character == null)
		{
			return;
		}

		if (!combat.IsAlive)
		{
			// The same lowering the server runs for a player who is off the field, over
			// the same look-only frame.
			Ads.Step(ref combat.Aim, combat.EquippedAim, input);
			return;
		}

		// The use press, read where the server reads it — after the death check, before
		// the gun — from the same frames: the one action of it that is this client's to
		// take is opening a weapon locker's or the vehicle kiosk's panel (docs/LOADOUT.md
		// §7.2, docs/GROUND_VEHICLES.md §6.6). Everything else a press does is the
		// server's, a round trip later.
		OpenPanelFor(EmplacementManager.Instance?.PredictUse(combat, input) ?? UseAction.None, combat);

		// The server's rule for a seated player, over the same frames, from the hull as this
		// client draws it — where the player sees their seat (docs/GROUND_VEHICLES.md §6.4).
		if (CrewVehicleManager.Instance is { } crew && crew.TrySeat(combat.PeerId, out CrewVehicle vehicle, out int seat))
		{
			SimulateSeated(combat, vehicle, seat, vehicle.DrawnPose, input, tick, authoritative: false);
			return;
		}

		// Mounting is not predicted — it is one round trip, once, and a rejected
		// mount has no message to correct it with. Firing the gun is, through the
		// same step the server will run over the same frames (docs/NETCODE.md §10.2).
		if (EmplacementManager.Instance is { } emplacements
			&& emplacements.TryMounted(combat.PeerId, out Emplacement mounted))
		{
			Ads.Step(ref combat.Aim, AimStats.None, input);
			FireMounted(combat, mounted, input, tick, authoritative: false);
			return;
		}

		combat.Slot = WeaponSim.SelectSlot(combat.Slot, input, combat.OccupiedSlots);
		Ads.Step(ref combat.Aim, combat.EquippedAim, input);

		// The server's cover rule over the same frame (docs/THIRD_PERSON.md §5).
		InputContext armed = CoverInput(combat, input);

		// The same throw the server will make from the same frame, so the grenade leaves
		// the hand and the count drops on the tick the key went down.
		if (GrenadeSim.Step(ref combat.Grenades, armed, tick))
		{
			combat.LastPredictedThrowTick = tick;
			PredictThrow(combat, tick);
		}

		WeaponStats stats = combat.EquippedStats;
		WeaponAction action = WeaponSim.Step(ref combat.Equipped, stats, combat.EquippedRecoil, armed, tick);
		if (action == WeaponAction.None)
		{
			return;
		}

		combat.LastPredictedWeaponTick = tick;
		if (action != WeaponAction.Fire)
		{
			return;
		}

		if (stats.IsMelee)
		{
			// Nothing to predict: a swing's only feedback is the server's hit message.
			combat.ShotsFired++;
			ShotsFired++;
			return;
		}

		fps_controller character = combat.Character;
		PredictShot(combat, stats, tick, character.ShotOrigin, character.CoverFire == CoverFire.Blind);
	}

	/// <summary>
	/// The owning client's tracer for a shot it just stepped, from <paramref name="origin"/>:
	/// the eye on foot, the seat's eye in a vehicle. The same cone the server will apply,
	/// from the same shot index — the weapon step advanced both ends identically — so the
	/// tracer this puts up is the line the authoritative round will fly down
	/// (docs/IMPLEMENTATION_PLAN.md §7).
	/// </summary>
	private void PredictShot(PlayerCombat combat, in WeaponStats stats, uint tick, Vector3 origin, bool blind = false)
	{
		combat.ShotsFired++;
		ShotsFired++;

		Vector3 direction = combat.ShotDirection(combat.Character.AimDirection, blind);
		PresentOwnShot(combat.EquippedDefinitionId, origin, direction);

		// The body's arms, on the tick the shot is predicted: the server's spawn, which shows
		// everyone else's (ShowFired), is adopted without a second showing.
		combat.Character.Humanoid?.Shoot();

		combat.EquippedShot(out byte barrel, out bool pattern);
		byte definitionId = combat.EquippedDefinitionId;
		float muzzle = WeaponCatalog.MuzzleScaleOf(definitionId, barrel);
		if (pattern)
		{
			// The nine pellets the server's spawn record will name, expanded here first and
			// adopted in order (TryAdoptPrediction).
			uint first = PredictedIdBit | _nextPredictedId;
			_nextPredictedId += Buckshot.Pellets;
			_projectiles.TrySpawnPattern(first, tick, OwnerId.ForPeer(combat.PeerId), definitionId, origin, direction,
				WeaponCatalog.PatternRadiansOf(definitionId, barrel), 0, muzzle);
			for (uint i = 0; i < Buckshot.Pellets; i++)
			{
				_predicted.Add((first + i, tick, direction));
			}

			return;
		}

		uint id = PredictedIdBit | _nextPredictedId++;
		if (_projectiles.TrySpawn(id, tick, OwnerId.ForPeer(combat.PeerId), definitionId, origin, direction, 0, out _,
			muzzle))
		{
			_predicted.Add((id, tick, direction));
		}
	}

	/// <summary>
	/// The owning client's copy of its own throw, adopted by the server's spawn when it
	/// arrives as a predicted tracer is.
	/// </summary>
	private void PredictThrow(PlayerCombat combat, uint tick)
	{
		ShotsFired++;

		fps_controller character = combat.Character;
		character.Humanoid?.Throw();
		uint id = PredictedIdBit | _nextPredictedId++;
		Vector3 direction = GrenadeSim.ThrowDirection(character.Yaw, character.Pitch);
		if (_projectiles.TrySpawn(id, tick, OwnerId.ForPeer(combat.PeerId), WeaponCatalog.HandGrenade,
			character.GrenadeOrigin, direction, 0, out _))
		{
			_predicted.Add((id, tick, direction));
		}
	}

	/// <summary>Closes a client's tick: applies what the server said, then flies the tracers.</summary>
	public void ClientPostTick(uint tick)
	{
		EnsureEconomy();
		ApplyPendingMessages(tick);
		ApplyDroneState(tick);
		PrunePredictions(tick);
		StepProjectiles(tick, authoritative: false);
		ListenForFlybys();
		UpdateHud(tick);
	}

	/// <summary>
	/// Forgets predicted tracers the server never accounted for. A shot the server
	/// refused — fired on a tick it had already decided the shooter was dead on, or
	/// while its pool was full — never gets an authoritative spawn to be adopted by,
	/// and the list would otherwise only grow.
	/// </summary>
	private void PrunePredictions(uint tick)
	{
		for (int i = _predicted.Count - 1; i >= 0; i--)
		{
			if (tick > _predicted[i].Tick + PredictionExpiryTicks)
			{
				_projectiles.Kill(_predicted[i].Id);
				_predicted.RemoveAt(i);
			}
		}
	}

	/// <summary>Takes the server's word on a player's health, ammunition and weapon.</summary>
	public void ApplySnapshot(in PlayerSnapshot snapshot)
	{
		PlayerCombat combat = Find(snapshot.PeerId);
		if (combat == null)
		{
			return;
		}

		bool wasAlive = combat.IsAlive;
		int health = combat.Health;
		ArmourSet armour = combat.Armour;
		combat.ApplyAuthoritative(snapshot, snapshot.LastInputTick, combat == Local);
		int armourLost = ArmourSet.PointsLost(armour, combat.Armour);

		// A hit, as the owner can tell one: health or the points of a piece still worn fell in
		// a life that goes on. Only for the HUD's "resupply waits" — the server's lockout is
		// its own — and so late by a one-way trip, which ends the prompt a little late.
		if (combat == Local && wasAlive && combat.IsAlive && (combat.Health < health || armourLost > 0))
		{
			combat.LastDamagedTick = Math.Max(NetworkManager.Instance?.Tick ?? 1u, 1u);
		}

		// The same fall, as the player feels it (docs/HURT_FEEDBACK.md §4), the killing one
		// included: a ground-force player still on the field or downed by it. Not one taken
		// off the field for the role menu or the strategist's chair, whose health goes to
		// zero with nobody having hit them. A record can carry several hits; they are felt
		// as one, as grievous as all of them.
		if (combat == Local && wasAlive && !LocalAwaitingRole && (combat.IsAlive || combat.IsDowned))
		{
			int healthLost = health - combat.Health;
			if (healthLost > 0 || armourLost > 0)
			{
				combat.Character?.PresentHurt(HurtFeedback.Severity(healthLost, armourLost, combat.IsDowned));
			}
		}

		// A player the server has put back on the field is a player it has stopped
		// waiting on, whatever became of the answer this client sent. Belt and braces:
		// the client is never left holding a character the server is simulating.
		if (combat == Local && combat.AwaitingRole && snapshot.Health > 0)
		{
			combat.AwaitingRole = false;
			LocalAwaitingRole = false;
		}

		if (wasAlive != combat.IsAlive)
		{
			// Downed is a ground-force player at zero health: a death, as far as a client
			// can tell, and the body falls. A person held for the role menu as a round
			// starts is at zero health too (docs/NETCODE.md §7), so other clients show
			// that as a fall as well.
			combat.Character?.SetDeadPresentation(!combat.IsAlive, killed: combat.IsDowned);
		}

		// A respawn: the server armed the new life with full magazines in all three
		// slots, and the owner predicts every one of them, so it arms the same life
		// rather than carrying the last one's empty pistol into it. The large weapon
		// is already the one the server named, above.
		if (combat == Local && !wasAlive && combat.IsAlive)
		{
			combat.Equip(combat.Loadout);
			combat.LastDamagedTick = 0;
		}
	}

	private void ApplyPendingMessages(uint tick)
	{
		float renderTick = NetworkManager.Instance?.Clock.RenderTick ?? tick;

		for (int i = 0; i < _pendingSpawns.Count; i++)
		{
			if (ProjectileCodec.TryDecodeSpawn(_pendingSpawns[i], out ProjectileSpawn spawn))
			{
				ApplySpawn(spawn, renderTick);
			}
		}
		_pendingSpawns.Clear();

		for (int i = 0; i < _pendingHits.Count; i++)
		{
			if (ProjectileCodec.TryDecodeHit(_pendingHits[i], out ProjectileHit hit))
			{
				ApplyHit(hit);
			}
		}
		_pendingHits.Clear();
	}

	private void ApplySpawn(in ProjectileSpawn spawn, float renderTick)
	{
		// Before anything can return: an adopted prediction goes off as much as any other round.
		if (WeaponCatalog.RoundFor(spawn.DefinitionId).GoesOff)
		{
			_explosiveRounds.Note(spawn.Id, spawn.DefinitionId);
		}

		// The client's own shot is already in the air as a predicted tracer. Adopting
		// it — taking the server's id for the projectile that is already flying —
		// rather than replacing it keeps the tracer from jumping back down its own
		// trajectory by a round trip's worth of flight.
		if (Local != null && spawn.OwnerPeerId == Local.PeerId && TryAdoptPrediction(spawn))
		{
			return;
		}

		// A barracks defence has no state on the wire but its rounds, so a round is
		// what turns its barrel (docs/NETCODE.md §10.4).
		if (OwnerId.IsDefense(spawn.OwnerPeerId))
		{
			UnitManager.Instance?.Defenses.OnShot(spawn.OwnerPeerId, spawn.Direction);
		}
		else if (OwnerId.IsStructure(spawn.OwnerPeerId))
		{
			UnitManager.Instance?.OnStructureShot(spawn.OwnerPeerId, spawn.Direction);
		}

		ShowFired(spawn.OwnerPeerId, spawn.DefinitionId);

		// The local player's own shots were heard and drawn when they were predicted,
		// adopted or not (docs/AUDIO.md §2.1, docs/MUZZLE_EFFECTS.md §2.2): every one with a
		// sound is.
		if (!IsLocalOwner(spawn.OwnerPeerId))
		{
			PresentShot(spawn.OwnerPeerId, spawn.DefinitionId, spawn.Origin, spawn.Direction, authoritative: false);
		}

		// Everyone else's shot is fast-forwarded to the tick this client is rendering,
		// which is where the shooter is drawn too (docs/NETCODE.md §4.3).
		int catchUp = (int)Mathf.Max(0f, renderTick - spawn.SpawnTick);
		float muzzle = WeaponCatalog.MuzzleScaleOf(spawn.DefinitionId, spawn.Barrel);
		if (spawn.Pattern)
		{
			// The nine pellets the server expanded from the same record (LR-D18).
			_projectiles.TrySpawnPattern(spawn.Id, spawn.SpawnTick, spawn.OwnerPeerId, spawn.DefinitionId, spawn.Origin,
				spawn.Direction, WeaponCatalog.PatternRadiansOf(spawn.DefinitionId, spawn.Barrel), catchUp, muzzle);
			return;
		}

		_projectiles.TrySpawn(spawn.Id, spawn.SpawnTick, spawn.OwnerPeerId, spawn.DefinitionId, spawn.Origin,
			spawn.Direction, catchUp, out _, muzzle);
	}

	private bool TryAdoptPrediction(in ProjectileSpawn spawn)
	{
		for (int i = 0; i < _predicted.Count; i++)
		{
			(uint id, uint predictedTick, Vector3 predictedDirection) = _predicted[i];
			if (Math.Abs((long)predictedTick - spawn.SpawnTick) > PredictionMatchWindowTicks)
			{
				continue;
			}

			// A grenade thrown on the tick a rifle fired is two predictions in one
			// window; each is adopted by the spawn of its own kind.
			bool flying = _projectiles.TryGet(id, out Projectile predicted);
			if (flying && predicted.DefinitionId != spawn.DefinitionId)
			{
				continue;
			}

			_predicted.RemoveAt(i);
			if (flying)
			{
				PredictionAdopted?.Invoke(spawn.Id, predictedTick, predicted.Origin, spawn.Origin);
				PredictionDirections?.Invoke(spawn.Id, predictedTick, predictedDirection, spawn.Direction);
			}

			bool adopted = _projectiles.Rekey(id, spawn.Id);

			// A pattern's other eight pellets were predicted on the same tick, right after its
			// first, and the spawn's ids run on from its own in the same order (LR-D18).
			for (uint pellet = 1; spawn.Pattern && pellet < Buckshot.Pellets && i < _predicted.Count; pellet++)
			{
				(uint next, uint nextTick, _) = _predicted[i];
				if (nextTick != predictedTick
					|| (_projectiles.TryGet(next, out Projectile other) && other.DefinitionId != spawn.DefinitionId))
				{
					break;
				}

				_predicted.RemoveAt(i);
				adopted |= _projectiles.Rekey(next, spawn.Id + pellet);
			}

			return adopted;
		}

		return false;
	}

	private void ApplyHit(in ProjectileHit hit)
	{
		// A grenade that has landed is put down where the server put it, and goes on
		// lying there until its own blast arrives (docs/NETCODE.md §10.9).
		if (hit.Flags.HasFlag(HitFlags.Landed))
		{
			_projectiles.Land(hit.Id, hit.Point);
			return;
		}

		if (hit.Id != 0)
		{
			_projectiles.Kill(hit.Id);
		}

		PresentHit(hit, RoundOfHit(hit));
	}

	/// <summary>
	/// Which weapon's round a hit message was about, as far as this client can say: the
	/// one it noted when the round was fired. A blast that names no round is a drone's —
	/// the one thing that goes off without being a projectile (docs/CONTROL_POINTS.md §4).
	/// </summary>
	private byte RoundOfHit(in ProjectileHit hit)
	{
		if (hit.Id == 0)
		{
			return hit.Flags.HasFlag(HitFlags.Exploded) ? WeaponCatalog.FpvDrone : UnknownRound;
		}

		return _explosiveRounds.TryGet(hit.Id, out byte definitionId) ? definitionId : UnknownRound;
	}

	/// <summary>
	/// A hit, to every peer allowed to know of it (<see cref="Broadcast"/>), and drawn on
	/// this one when it draws anything — a listen host or an offline round, which the
	/// broadcast it sends tells nothing (docs/EFFECTS.md §2.2).
	/// <paramref name="definitionId"/> is the weapon whose round it was.
	/// </summary>
	private void PublishHit(in ProjectileHit hit, byte definitionId)
	{
		Broadcast(MethodName.ServerProjectileHit, ProjectileCodec.EncodeHit(hit), hit.Point);
		HitPublished?.Invoke(hit, definitionId);

		// What the broadcast keeps from a strategist's peer in the fog, this one is not shown either.
		if (Local is { Team: Team.Strategist } && !Visibility.Covers(hit.Point))
		{
			return;
		}

		PresentHit(hit, definitionId);
	}

	/// <summary>
	/// What a hit looks like here: an explosion for a round that went off, the impact
	/// marker for one that only stopped or a swing, and nothing for a grenade that has
	/// only landed (docs/EFFECTS.md §2.1). Nothing at all on a process that draws nothing.
	/// </summary>
	private void PresentHit(in ProjectileHit hit, byte definitionId)
	{
		if (_view == null)
		{
			return;
		}

		ExplosionKind kind = Explosions.ForHit(hit.Flags, WeaponCatalog.ExplosionOf(definitionId));
		if (kind != ExplosionKind.None)
		{
			_explosions?.Spawn(kind, hit.Point, WeaponCatalog.RoundFor(definitionId).ExplosionRadiusMeters);
			return;
		}

		if (!hit.Flags.HasFlag(HitFlags.Landed))
		{
			_view.Impact(hit.Point, hit.Flags);
		}
	}

	/// <summary>
	/// Server -> the shooter alone. The hit message everyone gets says where a round
	/// stopped; it deliberately does not say who fired it, so "did I hit them" is a
	/// separate two-byte message to the one peer the answer belongs to.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerHitConfirm(bool killed)
	{
		_hud?.FlashHitMarker(killed);
	}

	private void ConfirmHit(PlayerCombat attacker, PlayerCombat victim, bool killed)
	{
		// Blowing yourself up is not a hit marker.
		if (attacker == null || attacker == victim)
		{
			return;
		}

		if (attacker == Local)
		{
			_hud?.FlashHitMarker(killed);
			return;
		}

		// A bot — or an agent seat, which is one — has no connection to be told on;
		// its peer id is from the reserved band and an RPC to it is an error in the
		// log for every hit it lands.
		if (BotRoster.IsBot(attacker.PeerId))
		{
			return;
		}

		if (Multiplayer.HasMultiplayerPeer() && attacker.PeerId != Multiplayer.GetUniqueId())
		{
			RpcId(attacker.PeerId, MethodName.ServerHitConfirm, killed);
		}
	}

	// ---- loadout -----------------------------------------------------------

	/// <summary>
	/// Asks the server for a whole kit on the next spawn (docs/LOADOUT.md §5.3:
	/// <c>ClientSelectLoadout</c> widened to the kit, next-spawn only): the death
	/// screen's panel (§7.3) and the console's <c>loadout</c>. Applied immediately when
	/// this process is the authority; accepted at any time, so nothing comes back.
	/// </summary>
	public void RequestLoadout(LoadoutSelection kit)
	{
		if (Local == null)
		{
			return;
		}

		LoadoutSelection wanted = WeaponCatalog.Sanitize(kit);
		Local.PendingLoadout = wanted;

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			// The whole kit, build, armour and rig (docs/LOADOUT_V2.md §10.2, LR-D21).
			RpcId(1, MethodName.ClientSelectLoadout, KitCodec.Encode(wanted));
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSelectLoadout(byte[] kit)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		PlayerCombat combat = Find(Multiplayer.GetRemoteSenderId());
		if (combat == null || !KitCodec.TryDecode(kit, out LoadoutSelection asked))
		{
			return;
		}

		// Sanitized rather than trusted: these are bytes a client chose
		// (docs/NETCODE.md §1).
		combat.PendingLoadout = WeaponCatalog.Sanitize(asked);
	}

	/// <summary>Kits taken at a weapon locker this round, for the round-over log. Server-side.</summary>
	public int KitsTaken { get; private set; }

	private readonly HashSet<int> _resupplied = new();

	/// <summary>Players a weapon locker has given anything this round (docs/LOADOUT.md §5.4). Server-side.</summary>
	public int PlayersResupplied => _resupplied.Count;

	/// <summary>Primary rounds the lockers' resupply gave this round. Server-side.</summary>
	public int RoundsResupplied { get; private set; }

	/// <summary>Hand grenades the lockers' resupply gave this round. Server-side.</summary>
	public int GrenadesResupplied { get; private set; }

	/// <summary>Armour points the lockers' resupply gave this round. Server-side.</summary>
	public int ArmourResupplied { get; private set; }

	/// <summary>Pistol rounds the lockers' resupply gave this round (docs/LOADOUT_V2.md §5.3). Server-side.</summary>
	public int PistolRoundsResupplied { get; private set; }

	/// <summary>
	/// The one way a kit is taken at a weapon locker (docs/LOADOUT.md L-D9, §5.3): a
	/// living ground-force player, not behind a gun and carrying nothing, whose feet are
	/// within the locker's reach of its footprint plus <see cref="KitRequest.SlackMeters"/>,
	/// asking for a kit <see cref="Loadout.Sanitize"/> would leave as it is, and not
	/// within a quarter-second of the last one. A person's request
	/// (<see cref="ClientLockerLoadout"/>), a bot's locker run and a policy's
	/// <c>loadout</c> op all come here, and are refused alike.
	///
	/// On success the kit is taken — only what changed is re-equipped (L-D10) — and is
	/// also the next spawn's (L-D11). No message: the player record carries the kit,
	/// the reserve and the grenades to every client, the owner's prediction included.
	/// Server-side; a client is refused as if it were dead, having no say.
	/// </summary>
	public bool TryApplyLockerKit(PlayerCombat combat, LoadoutSelection kit, uint tick, out KitRefusal refusal)
	{
		refusal = KitRefusal.Dead;
		if (combat?.Character == null || NetworkManager.Instance is { IsClient: true })
		{
			return false;
		}

		EmplacementManager emplacements = EmplacementManager.Instance;
		var situation = new KitSituation(
			combat.IsAlive,
			emplacements != null && emplacements.TryMounted(combat.PeerId, out _),
			emplacements?.CarryOf(combat.PeerId) ?? CarryKind.None,
			emplacements?.LockerDistance(combat.Character.SimPosition) ?? float.PositiveInfinity,
			WeaponCatalog.IsValidKit(kit),
			tick,
			combat.LastKitTick,
			seated: CrewVehicleManager.Instance?.IsSeated(combat.PeerId) == true,
			kitFault: WeaponCatalog.KitFault(kit));

		refusal = KitRequest.Check(situation);
		if (refusal != KitRefusal.None)
		{
			return false;
		}

		LoadoutSelection taken = WeaponCatalog.Sanitize(kit);
		combat.ApplyKit(taken);
		combat.PendingLoadout = taken;

		// Zero is "never" to the pace check, so a kit on tick 0 is recorded as tick 1.
		combat.LastKitTick = Math.Max(tick, 1u);
		KitsTaken++;

		AgentEventBus.Emit(AgentEventKind.Kit, tick, combat.PeerId,
			taken.HasPrimary ? taken.Large : AgentEventSchema.NoPrimary, (int)taken.Armour, taken.Magazines,
			taken.Grenades);
		GD.Print($"[locker] peer {combat.PeerId} took {WeaponCatalog.Describe(taken)}");
		return true;
	}

	/// <summary>
	/// Asks the server for a kit at the weapon locker the local player is standing at
	/// (docs/LOADOUT.md §5.3): the locker panel's Enter. Applied directly when this
	/// process is the authority, as <see cref="RequestLoadout"/> is, and answered on the
	/// spot; a client's answer is <see cref="ServerKitResult"/>. Either way the answer
	/// goes to the panel, which closes on a kit taken and shows a refusal.
	/// </summary>
	public void RequestLockerKit(LoadoutSelection kit)
	{
		if (Local == null)
		{
			return;
		}

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientLockerLoadout, KitCodec.Encode(kit));
			return;
		}

		TryApplyLockerKit(Local, kit, net?.Tick ?? 0, out KitRefusal refusal);
		_hud?.AnswerKit(refusal);
	}

	/// <summary>
	/// Client -> server, reliable: a kit asked for at a locker. Not sanitized before the
	/// validator sees it: a kit the client did not mean is refused, not trimmed into one
	/// it did not ask for (docs/NETCODE.md §1).
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientLockerLoadout(byte[] kit)
	{
		if (NetworkManager.Instance is not { IsServer: true } net)
		{
			return;
		}

		int sender = Multiplayer.GetRemoteSenderId();
		PlayerCombat combat = Find(sender);
		if (combat == null)
		{
			return;
		}

		// A payload too short to be a kit is refused as one that could never be taken.
		KitRefusal refusal = KitRefusal.Invalid;
		if (KitCodec.TryDecode(kit, out LoadoutSelection asked))
		{
			TryApplyLockerKit(combat, asked, net.Tick, out refusal);
		}

		RpcId(sender, MethodName.ServerKitResult, (byte)refusal);
	}

	/// <summary>The local player's own panel for a press of the use key: the locker's or the kiosk's.</summary>
	private void OpenPanelFor(UseAction use, PlayerCombat combat)
	{
		switch (use)
		{
			case UseAction.OpenLocker:
				_hud?.OpenLocker(combat);
				break;

			case UseAction.OpenKiosk:
				_hud?.OpenKiosk(combat);
				break;
		}
	}

	/// <summary>
	/// The vehicle kiosk's answer to the local player (docs/GROUND_VEHICLES.md §6.6), from
	/// <c>CrewVehicleManager</c>: to the kiosk's panel when it asked, and to the console's
	/// scrollback when the console's <c>kiosk</c> did.
	/// </summary>
	public void AnswerKiosk(byte kind, KioskRefusal refusal)
	{
		if (_hud != null && _hud.AnswerKiosk(refusal))
		{
			return;
		}

		string answer = refusal == KioskRefusal.None
			? "taken: it is on its pad"
			: $"refused ({KioskRules.CodeOf(refusal)}): "
				+ KioskMenu.Explain(refusal, CrewVehicleManager.Instance?.KioskLineOf(kind) ?? KioskLine.None);
		GameConsole.Print($"kiosk, {KioskMenu.NameOf(kind)}: {answer}");
	}

	/// <summary>Server -> the requester alone: whether its kit was taken, and if not, why (§6.2).</summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerKitResult(byte refusal)
	{
		if (NetworkManager.Instance is not { IsClient: true })
		{
			return;
		}

		_hud?.AnswerKit(KitRequest.TryRead(refusal, out KitRefusal read) ? read : KitRefusal.Invalid);
	}

	// ---- replication -------------------------------------------------------

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerProjectileSpawn(byte[] payload)
	{
		if (NetworkManager.Instance is not { IsClient: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(payload.Length);
		Queue(_pendingSpawns, payload);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerProjectileHit(byte[] payload)
	{
		if (NetworkManager.Instance is not { IsClient: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(payload.Length);
		Queue(_pendingHits, payload);
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerMatchState(byte phase, byte outcome, int tickets, int startingTickets, int points,
		uint endTick, uint version)
	{
		if (NetworkManager.Instance is not { IsClient: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(MatchStateBytes);
		Match.Apply((RoundPhase)phase, (RoundOutcome)outcome, tickets, startingTickets, points, endTick, version);
	}

	/// <summary>
	/// Sends the round's state when any part of it has changed. The strategist's
	/// balance keeps its own version because it changes on a different schedule from
	/// the phase — every unit queued moves it, and none of those is a round event —
	/// but the two ride the same message, which is small and reliable and rare.
	/// </summary>
	private void ReplicateMatchState()
	{
		if (Match.Version == _replicatedMatchVersion && Match.Strategist.Version == _replicatedPointsVersion)
		{
			return;
		}

		_replicatedMatchVersion = Match.Version;
		_replicatedPointsVersion = Match.Strategist.Version;

		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.GetPeers().Length > 0)
		{
			SendMatchState(0);
			NetworkManager.Instance?.Stats.RecordSent(MatchStateBytes * Multiplayer.GetPeers().Length);
		}
	}

	private void OnPeerJoined(int peerId)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		// The round is already running; a newcomer needs its state, not the next
		// change to it. Same for the nodes: who holds one is state, and the next
		// change to it might be minutes away.
		SendMatchState(peerId);
		SendNodeState(peerId);

		// Somebody who connects during the intermission sees the table everyone else
		// is looking at rather than an empty one.
		if (Match.Phase == RoundPhase.Ended)
		{
			PublishScoreboard(0, peerId);
		}
	}

	/// <summary>Broadcasts when <paramref name="peerId"/> is 0, otherwise sends to that one peer.</summary>
	private void SendMatchState(int peerId)
	{
		if (peerId == 0)
		{
			Rpc(MethodName.ServerMatchState, (byte)Match.Phase, (byte)Match.Outcome, Match.GroundTickets,
				Match.StartingGroundTickets, Match.StrategistPoints, Match.EndTick, Match.Version);
			return;
		}

		RpcId(peerId, MethodName.ServerMatchState, (byte)Match.Phase, (byte)Match.Outcome, Match.GroundTickets,
			Match.StartingGroundTickets, Match.StrategistPoints, Match.EndTick, Match.Version);
	}

	// ---- resource nodes (docs/IMPLEMENTATION_PLAN.md §M5) -------------------

	/// <summary>
	/// Tells everyone about the nodes that have changed since the last report.
	///
	/// Reliable and only on change, unlike a snapshot: who holds a node is state
	/// that changes a handful of times a round, and the progress bar in between is
	/// worth 5 Hz and eight bytes. There is no fog over it — both sides can see who
	/// is standing on a pad from the other end of the map in any RTS anyone has
	/// played, and a node nobody can find is not an objective.
	/// </summary>
	private void BroadcastNodeState(uint tick)
	{
		if (tick % SimConfig.NodeReportIntervalTicks != 0
			|| !Multiplayer.HasMultiplayerPeer() || Multiplayer.GetPeers().Length == 0)
		{
			return;
		}

		int peers = Multiplayer.GetPeers().Length;
		int sent = 0;

		for (int i = 0; i < Economy.NodeCount; i++)
		{
			ResourceNode node = Economy.NodeAt(i);
			if (node == null || node.Capture.Version == VersionOf(i))
			{
				continue;
			}

			SetVersion(i, node.Capture.Version);
			Rpc(MethodName.ServerNodeState, i, (byte)node.Capture.Owner, (byte)node.Capture.Claimant,
				NodeFlags(node), ProgressByte(node));
			sent++;
		}

		if (sent > 0)
		{
			NetworkManager.Instance?.Stats.RecordSent(NodeStateBytes * sent * peers);
		}
	}

	/// <summary>Broadcasts every node when <paramref name="peerId"/> is 0, otherwise sends to that one peer.</summary>
	private void SendNodeState(int peerId)
	{
		if (!Multiplayer.HasMultiplayerPeer() || Multiplayer.GetPeers().Length == 0)
		{
			return;
		}

		for (int i = 0; i < Economy.NodeCount; i++)
		{
			ResourceNode node = Economy.NodeAt(i);
			if (node == null)
			{
				continue;
			}

			SetVersion(i, node.Capture.Version);

			if (peerId == 0)
			{
				Rpc(MethodName.ServerNodeState, i, (byte)node.Capture.Owner, (byte)node.Capture.Claimant,
					NodeFlags(node), ProgressByte(node));
			}
			else
			{
				RpcId(peerId, MethodName.ServerNodeState, i, (byte)node.Capture.Owner,
					(byte)node.Capture.Claimant, NodeFlags(node), ProgressByte(node));
			}
		}
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerNodeState(int index, byte owner, byte claimant, byte flags, byte progress)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net == null || !net.IsClient)
		{
			return;
		}

		net.Stats.RecordReceived(NodeStateBytes);

		ResourceNode node = Economy.NodeAt(index);
		if (node == null)
		{
			return;
		}

		node.Capture.Apply(Sanitize(owner), Sanitize(claimant), (flags & 1) != 0,
			progress / (float)byte.MaxValue, node.Rules);
	}

	/// <summary>A holder byte that arrived from the wire. Anything unknown is nobody's.</summary>
	private static NodeHolder Sanitize(byte holder) =>
		holder <= (byte)NodeHolder.Strategist ? (NodeHolder)holder : NodeHolder.Neutral;

	private static byte NodeFlags(ResourceNode node) => (byte)(node.Capture.Contested ? 1 : 0);

	private static byte ProgressByte(ResourceNode node) =>
		(byte)Mathf.RoundToInt(node.Capture.Progress(node.Rules) * byte.MaxValue);

	private uint VersionOf(int index) =>
		index >= 0 && index < _replicatedNodeVersions.Length ? _replicatedNodeVersions[index] : 0u;

	private void SetVersion(int index, uint version)
	{
		if (index >= 0 && index < _replicatedNodeVersions.Length)
		{
			_replicatedNodeVersions[index] = version;
		}
	}

	/// <summary>
	/// Finds the map's resource nodes, once. Autoloads are ready before the map is,
	/// the same arrangement the barracks and the spawn points use.
	///
	/// On a client as well as on the server: a client holds the same nodes, paints
	/// them for whoever the server says owns them, and never ticks a capture.
	/// </summary>
	private void EnsureEconomy()
	{
		if (_economyStarted)
		{
			return;
		}

		_economyStarted = true;
		Economy.Collect(GetTree());
		_replicatedNodeVersions = new uint[Economy.NodeCount];

		if (Economy.NodeCount == 0)
		{
			GD.PushWarning($"[economy] no nodes in group '{ResourceNode.Group}';"
				+ " the strategist's points are a fixed pool and cannot be denied");
		}
	}

	/// <summary>
	/// Sends a projectile message to everyone it is allowed to reach: a tracer
	/// leaving a muzzle or a round striking a wall says where somebody is, so a
	/// strategist whose fog does not reach <paramref name="point"/> does not get it
	/// (docs/NETCODE.md §6.2). A flanker who opens fire would otherwise light
	/// themselves up on the strategist's screen from across the map.
	///
	/// One test, not one per peer: the strategists share an army and therefore its
	/// eyes. A shot inside the fog is still the common case, and stays a single
	/// broadcast.
	/// </summary>
	private void Broadcast(StringName method, byte[] payload, Vector3 point)
	{
		if (!Multiplayer.HasMultiplayerPeer())
		{
			return;
		}

		int[] peers = Multiplayer.GetPeers();
		if (peers.Length == 0)
		{
			return;
		}

		if (Visibility.Covers(point))
		{
			Rpc(method, payload);
			NetworkManager.Instance?.Stats.RecordSent(payload.Length * peers.Length);
			return;
		}

		int sent = 0;
		int withheld = 0;
		for (int i = 0; i < peers.Length; i++)
		{
			if (TeamOf(peers[i]) == Team.Strategist)
			{
				withheld++;
				continue;
			}

			RpcId(peers[i], method, payload);
			sent++;
		}

		Visibility.CountWithheld(withheld);
		if (sent > 0)
		{
			NetworkManager.Instance?.Stats.RecordSent(payload.Length * sent);
		}
	}

	private static void Queue(List<byte[]> into, byte[] payload)
	{
		into.Add(payload);
		if (into.Count > MaxPendingMessages)
		{
			into.RemoveAt(0);
		}
	}

	// ---- world queries -----------------------------------------------------

	/// <summary>
	/// How far along a segment the world stops it, or 1 for a clear line. Only world
	/// geometry: players live on their own collision layer and are resolved against
	/// recorded hitboxes instead, so that a hit can be re-derived without the physics
	/// server's current state.
	/// </summary>
	private float WorldHitFraction(Vector3 from, Vector3 to, out Vector3 point, out bool blocked)
	{
		point = to;
		blocked = false;

		PhysicsDirectSpaceState3D space = GetTree()?.Root?.World3D?.DirectSpaceState;
		if (space == null || from.IsEqualApprox(to))
		{
			return 1f;
		}

		var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.World);
		Godot.Collections.Dictionary result = space.IntersectRay(query);
		if (result.Count == 0)
		{
			return 1f;
		}

		point = result["position"].AsVector3();
		blocked = true;

		float length = (to - from).Length();
		return length > 0f ? Mathf.Clamp((point - from).Length() / length, 0f, 1f) : 0f;
	}

	/// <summary>
	/// Whether the line between two points is clear of world geometry. The fog's one
	/// engine dependency (<see cref="VisibilityService"/>), and the same query a
	/// unit's own target acquisition makes.
	/// </summary>
	/// <summary>
	/// Whether the line is clear of the world and of smoke (docs/OUTPOST.md §4.3): the fog's
	/// test, so a ground-force player inside a cloud, or behind one, is hidden from the
	/// strategist's sensors as one behind a wall is.
	/// </summary>
	private bool HasLineOfSight(Vector3 from, Vector3 to)
	{
		WorldHitFraction(from, to, out _, out bool blocked);
		return !blocked && !Smoke.Blocks(from, to);
	}

	// ---- local presentation ------------------------------------------------

	private void EnsureLocalUi()
	{
		if (Bootstrap.IsDedicatedServer || _view != null)
		{
			return;
		}

		_view = new ProjectileView { Name = "ProjectileView" };
		AddChild(_view);

		// Where rounds go off and vehicles are destroyed (docs/EFFECTS.md).
		_explosions = new ExplosionEffects { Name = "ExplosionEffects" };
		AddChild(_explosions);

		// Shots, and rounds going past the listener (docs/AUDIO.md).
		_sounds = new WeaponAudio { Name = "WeaponAudio" };
		AddChild(_sounds);

		// Muzzle flashes, smoke and spent cases, near the camera only (docs/MUZZLE_EFFECTS.md).
		_muzzles = new MuzzleEffects { Name = "MuzzleEffects" };
		AddChild(_muzzles);

		// The drones in the air, and the pilot's view out of theirs (docs/CONTROL_POINTS.md §4).
		_droneView = new DroneView { Name = "DroneView" };
		AddChild(_droneView);

		_hud = new CombatHud { Name = "CombatHud" };
		AddChild(_hud);

		_teamSelect = new TeamSelect { Name = "TeamSelect" };
		AddChild(_teamSelect);

		_roleSelect = new RoleSelect { Name = "RoleSelect" };
		AddChild(_roleSelect);

		_scoreboard = new Scoreboard { Name = "Scoreboard" };
		AddChild(_scoreboard);
	}

	private void UpdateHud(uint tick)
	{
		SyncLocalRole();
		Economy.Refresh();
		PresentKits();
		_view?.Render(_projectiles);
		_hud?.Refresh(Local, Match, tick, LocalAwaitingRole);
		_strategist?.Refresh(tick);
		_scoreboard?.Refresh(this);

		// After SyncLocalRole, which is what puts the strategist's camera up or takes
		// it down: closing this panel hands the mouse to whichever of the two games
		// the player has just chosen.
		_roleSelect?.Refresh(LocalAwaitingRole, Local?.Team ?? Team.GroundForce);
	}

	/// <summary>
	/// Every other player's kit on their body — armour pieces, rig, primary (docs/LOADOUT_V2.md
	/// §11 LR8, #134): on a client the kit is the record's, on the authority its own, so the one
	/// pass draws both. An unchanged kit costs a comparison each. The local player's own too while
	/// they are seen over the shoulder (docs/THIRD_PERSON.md §2.3).
	/// </summary>
	private void PresentKits()
	{
		if (Bootstrap.IsDedicatedServer)
		{
			return;
		}

		for (int i = 0; i < _ordered.Count; i++)
		{
			PlayerCombat combat = _ordered[i];
			if (combat != Local || ThirdPersonView.Enabled)
			{
				combat.Character?.SetKitPresentation(BodyKit.Of(combat.Loadout), combat.Slot == SimConfig.LargeSlot);
			}
		}
	}

	/// <summary>
	/// Puts the right game in front of the local player.
	///
	/// A strategist's character stays in the world — the roster, the snapshot and
	/// the prediction loop are all built around every peer having one — but it is
	/// hidden, uncollidable and fed nothing but its look angles, and the process
	/// draws the map from above instead. Switching back frees the camera and hands
	/// the mouse back to the first-person rig.
	/// </summary>
	private void SyncLocalRole()
	{
		if (Bootstrap.IsDedicatedServer)
		{
			return;
		}

		bool wantsStrategist = Local is { Team: Team.Strategist };

		if (wantsStrategist && _strategist == null)
		{
			_strategist = new StrategistController { Name = "StrategistController" };
			AddChild(_strategist);
		}
		else if (!wantsStrategist && _strategist != null)
		{
			_strategist.QueueFree();
			_strategist = null;
			Local?.Character?.EnterFirstPerson();
		}
	}
}
