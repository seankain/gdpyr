using System;
using System.Collections.Generic;
using System.Diagnostics;
using Gdpyr.Agent;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// Fourth autoload: the units, the barracks that make them and the orders that
/// move them (docs/IMPLEMENTATION_PLAN.md §M3).
///
/// The server is the only authority. It walks every unit, decides what each one
/// can see, fires their weapons through the same <c>ProjectileSim</c> players use,
/// and broadcasts one packed snapshot of the lot at 20 Hz. Clients hold puppet
/// nodes, interpolate them and are allowed to ask for two things: a unit on a
/// queue, and an order for units they own (docs/NETCODE.md §6).
///
/// It is also the registry §1 of the plan insists on. The pyrrhic original ran
/// <c>FindObjectsOfType&lt;PyrrhicPlayer&gt;()</c> inside per-unit logic, which at
/// fifty units is fifty scene scans a tick; here every query walks an array that
/// was already in hand, and target acquisition is staggered across
/// <see cref="SimConfig.UnitTargetRefreshTicks"/> on top of that.
///
/// Like every other manager here it never ticks itself: <see cref="PlayerManager"/>
/// drives it, before combat resolves projectiles, so that a round a unit fired on
/// this tick is in the air on this tick.
/// </summary>
public partial class UnitManager : Node
{
	public static UnitManager Instance { get; private set; }

	/// <summary>Nodes in this group carry the map's navigation mesh.</summary>
	private const string NavigationGroup = "navigation_region";

	/// <summary>Ticks a dead unit stays on the field before it is freed. Two seconds.</summary>
	private const int CorpseTicks = SimConfig.TickRate * 2;

	/// <summary>
	/// How far over a data map's highest possible ground its bake's box reaches [m]: a
	/// sniper tower's 7.9 m and a bridge's deck and rails with room over them.
	/// </summary>
	private const float BakeHeadroomMeters = 40f;

	/// <summary>
	/// How far above a player's feet the point a gunner suppresses is taken to be: the
	/// chest it last aimed at. Where a unit throws a grenade at a player it can no
	/// longer see (<see cref="ServerThrow"/>).
	/// </summary>
	private const float SuppressedChestMeters = 1f;

	/// <summary>How often a barracks tells everyone what it is building. 5 Hz is a progress bar.</summary>
	private const int BarracksReportIntervalTicks = SimConfig.TickRate / 5;

	/// <summary>Bytes counted for the barracks-state RPC, for the bandwidth HUD. One more since forward deployment.</summary>
	private const int BarracksStateBytes = 9;

	/// <summary>Messages arriving on the idle frame wait for the physics step, as snapshots do.</summary>
	private const int MaxPendingSnapshots = 8;

	/// <summary>What a client knows about one barracks: enough to draw a queue and a bar.</summary>
	public struct BarracksStatus
	{
		public byte Queued;
		public byte Head;
		public float Progress;

		/// <summary>
		/// Where its next unit comes out (docs/CONTROL_POINTS.md §2): 0 its door, otherwise
		/// one more than the resource node's index. Shifted so that a status nobody has
		/// sent yet reads as the door.
		/// </summary>
		public byte Deploy;

		/// <summary>The node it deploys at, or <see cref="ForwardDeploy.Door"/>.</summary>
		public readonly int DeployNode => Deploy == 0 ? ForwardDeploy.Door : Deploy - 1;

		public static byte EncodeDeploy(int node) =>
			node < 0 || node >= byte.MaxValue ? (byte)0 : (byte)(node + 1);
	}

	private readonly Dictionary<ushort, Unit> _units = new();
	private readonly List<Unit> _ordered = new();
	private readonly List<Barracks> _barracks = new();
	private readonly List<byte[]> _pendingSnapshots = new();

	private readonly UnitSnapshot[] _snapshotScratch = new UnitSnapshot[SimConfig.MaxUnits];
	private readonly Dictionary<ushort, SnapshotInterpolator> _interpolators = new();

	/// <summary>Scratch for <see cref="ApplyRecordedSnapshot"/>; a field so playback allocates nothing per tick.</summary>
	private readonly HashSet<ushort> _recordedIds = new();

	/// <summary>
	/// A client's newest applied unit-snapshot tick (docs/VEHICLES.md §6.1). Every
	/// packet feeds the interpolators, but what a unit is doing — alive, aboard, flying
	/// — is taken only from a packet at or after this one: an unreliable datagram
	/// arriving late would otherwise show a passenger who boarded a moment ago, or flip
	/// a landed dropship's collision, for one interval.
	/// </summary>
	private uint _newestUnitSnapshotTick;

	/// <summary>
	/// How much older than the newest a unit snapshot has to be to be a different
	/// server's clock — the client left one and joined another — rather than a late
	/// datagram, which is never more than a few intervals behind. Five seconds.
	/// </summary>
	private const uint UnitClockResetTicks = SimConfig.TickRate * 5;

	/// <summary>The units one order named, and what each was worth, for <see cref="Squads"/>. Pre-sized.</summary>
	private readonly ushort[] _orderedUnits = new ushort[SimConfig.MaxUnits];
	private readonly float[] _orderedStrengths = new float[SimConfig.MaxUnits];

	/// <summary>
	/// The unit domain every unit shares under <c>--bot-ai htn</c> (docs/HTN_BOTS.md
	/// §5.2); null for legacy, which leaves every legacy line as it was. Resolved once
	/// the bot director has read <c>--bot-ai</c>.
	/// </summary>
	private UnitPlanning _planning;
	private bool _aiResolved;

	/// <summary>Every squad counted once a tick, and every living unit as a neighbour, for the unit domain. Pre-sized.</summary>
	private readonly SquadCensus _census = new(SquadBoard.DefaultSquads, SimConfig.MaxUnits);
	private readonly Neighbour[] _neighbours = new Neighbour[SimConfig.MaxUnits];
	private readonly ushort[] _squadMembers = new ushort[SimConfig.MaxUnits];
	private int _neighbourCount;

	/// <summary>
	/// Every supply source on the field this tick (docs/HTN_BOTS.md §8, D2): each
	/// barracks' ring, then each living supply truck. Rebuilt once a tick before any
	/// unit moves; pre-sized.
	/// </summary>
	private readonly SupplySource[] _supplies = new SupplySource[SimConfig.MaxBarracks + SimConfig.MaxUnits];
	private int _supplyCount;

	/// <summary>The unit pass's cost, summed over <see cref="UnitTimeWindowTicks"/> and reported as a mean.</summary>
	private const int UnitTimeWindowTicks = SimConfig.TickRate;
	private long _unitTimeSum;
	private int _unitTimeSamples;

	private BarracksStatus[] _barracksStatus = Array.Empty<BarracksStatus>();

	private Node3D _unitsRoot;
	private ushort _nextUnitId = 1;
	private bool _started;

	/// <summary>
	/// True once the map's navigation mesh has been baked and has geometry. Units
	/// steer straight at their destination while it is false, which is worse pathing
	/// and a playable milestone (see <c>Unit.NextPathPosition</c>).
	/// </summary>
	public bool NavigationReady { get; private set; }

	/// <summary>Units alive on the field. For the net debug HUD (docs/NETCODE.md §8).</summary>
	public int LiveUnitCount
	{
		get
		{
			int live = 0;
			for (int i = 0; i < _ordered.Count; i++)
			{
				if (_ordered[i].IsAlive)
				{
					live++;
				}
			}
			return live;
		}
	}

	/// <summary>Every unit node in this process, alive or freshly dead.</summary>
	public int SlotCount => _ordered.Count;

	public Unit UnitAt(int index) => index >= 0 && index < _ordered.Count ? _ordered[index] : null;

	public Unit Find(ushort unitId) => _units.GetValueOrDefault(unitId);

	public int BarracksCount => _barracks.Count;

	public Barracks BarracksAt(int index) => index >= 0 && index < _barracks.Count ? _barracks[index] : null;

	/// <summary>
	/// Units on every barracks queue and every structure's training queue
	/// (docs/NETCODE.md §10.8). Server-side: a queued unit has already been paid for,
	/// so it is part of the strategist's army before it is on the field.
	/// </summary>
	public int QueuedUnits
	{
		get
		{
			int queued = QueuedInStructures;
			for (int i = 0; i < _barracks.Count; i++)
			{
				queued += _barracks[i].Queue.Count;
			}
			return queued;
		}
	}

	/// <summary>Units the server has produced this round. For the HUD and M8's CSV.</summary>
	public int UnitsProduced { get; private set; }

	/// <summary>Units killed. Server-side.</summary>
	public int UnitsLost { get; private set; }

	/// <summary>Orders refused because the sender did not own the units or the order made no sense.</summary>
	public int RejectedOrders { get; private set; }

	/// <summary>Health units have got back from resupply this round (docs/HTN_BOTS.md §8, D2). Server-side.</summary>
	public float HealthResupplied { get; private set; }

	/// <summary>Units that got health back on the last tick. Server-side, for the debug HUD.</summary>
	public int UnitsResupplied { get; private set; }

	/// <summary>Rounds units have been filled back up with this round (<see cref="Ammunition"/>). Server-side.</summary>
	public int RoundsResupplied { get; private set; }

	/// <summary>Units that fired every round they carry, as the last tick left them. Server-side, for the debug HUD.</summary>
	public int UnitsOutOfRounds { get; private set; }

	/// <summary>The supply sources as the last tick found them: barracks rings, then trucks. Server-side.</summary>
	public ReadOnlySpan<SupplySource> Supplies => _supplies.AsSpan(0, _supplyCount);

	/// <summary>
	/// The barracks' own guns and mortars (docs/NETCODE.md §10.4). Held here because
	/// they belong to the barracks this manager already owns, and ticked straight
	/// after the units for the reason the units are ticked before combat.
	/// </summary>
	public DefenseBattery Defenses { get; } = new();

	/// <summary>
	/// The strategist side's squads (docs/HTN_BOTS.md §4.3). Server-side, and never
	/// replicated: every order forms or joins one (<see cref="ApplyOrder"/>), and a
	/// unit leaves its squad when it is re-ordered, sent to build, or killed. Under
	/// <c>--bot-ai htn</c> the unit domain reads it, and the squad census moves each
	/// squad between moving and engaged (§5.2); a computer strategist's commander
	/// writes its squads' missions, staging points and phases (§5.3).
	/// </summary>
	public SquadBoard Squads { get; } = new();

	/// <summary>True when units plan with the unit HTN (docs/HTN_BOTS.md §5.2): <c>--bot-ai htn</c>, on the authority.</summary>
	public bool Plans => _planning != null;

	/// <summary>What every unit plans with, for the spectator's debugger (docs/AI_DEBUG.md §6); null under legacy and on a client.</summary>
	public UnitPlanning Planning => _planning;

	/// <summary>
	/// What the server spends on the units per tick — the squad count, then every
	/// unit's scan, plan, walk and shot — as a mean over the last second, in
	/// milliseconds. Authority only. The number to set against legacy at the unit
	/// ceiling (docs/HTN_BOTS.md §6, H3).
	/// </summary>
	public float UnitMilliseconds { get; private set; }

	public override void _Ready()
	{
		Instance = this;
		ProcessMode = ProcessModeEnum.Always;

		WeaponCatalog.Load();
		UnitCatalog.Load();

		_unitsRoot = new Node3D { Name = "Units" };
		AddChild(_unitsRoot);

		ReadyStructures();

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

	// ---- tick, driven by PlayerManager -------------------------------------

	/// <summary>
	/// One server tick: build, then think, then walk and shoot, then tell everyone.
	/// Called before combat steps the projectiles, so a unit's shot flies on the
	/// tick it was fired.
	/// </summary>
	public void ServerTick(uint tick)
	{
		EnsureStarted(server: true);
		EnsureAutonomy();
		EnsurePacing();

		// The smoke's clock first: every sight line of the tick asks the same field
		// (docs/OUTPOST.md §4.3). And the calls for covering fire that have run out.
		CombatManager.Instance?.Smoke.Step(tick);
		for (int i = 0; i < _coveringFire.Length; i++)
		{
			_coveringFire[i].Expire(tick);
		}

		// Standing production first (docs/SQUADS.md §3): a rule's unit is on its queue
		// before the queues tick, as a click's is.
		ServerProduction(tick);
		ServerBuild(tick);
		ServerSquads(tick);
		ResolveAi();

		long started = Stopwatch.GetTimestamp();
		SyncStructureCover();
		CollectSupplies();
		if (_planning != null)
		{
			CountSquads();
			RunDrills(tick);
			AssignEscorts(tick);
			AssignHitTokens(tick);
		}

		UnitsResupplied = 0;
		UnitsOutOfRounds = 0;
		for (int i = 0; i < _ordered.Count; i++)
		{
			SimulateUnit(_ordered[i], tick);
			UnitsOutOfRounds += _ordered[i].IsAlive && !_ordered[i].HasRounds ? 1 : 0;
		}

		TimeUnits(Stopwatch.GetTimestamp() - started);

		// The engagement pacing's counters (docs/ENGAGEMENT.md §5 E0), after every unit has
		// scanned and fired, and outside the unit pass's time: they measure it, not part of it.
		CountPacing(tick);

		// After the units, which counted the builders standing at each site, and
		// before combat, so that a pillbox's round flies on the tick it was fired.
		ServerStructures(tick);

		// After the structures, whose finish can still move a vehicle out of a
		// footprint, and before the snapshot: riders are put where their vehicles ended
		// up (docs/VEHICLES.md §5.3).
		ServerCargo(tick);

		Defenses.ServerTick(tick, CombatManager.Instance, GetTree()?.Root?.World3D?.DirectSpaceState);

		ServerReapCorpses(tick);

		if (tick % SimConfig.UnitSnapshotIntervalTicks == 0)
		{
			BroadcastUnitSnapshot(tick);
		}

		if (tick % BarracksReportIntervalTicks == 0)
		{
			BroadcastBarracksState(tick);
			SendAutonomyState();
			SendProductionState();
			SendSquadState();
			SendAmmoState();
		}
	}

	/// <summary>
	/// One client tick: apply what the server said, then place the puppets at the
	/// render clock — ~100 ms behind the server estimate, the same place remote
	/// characters are drawn (docs/NETCODE.md §2, §3.3).
	/// </summary>
	public void ClientTick(float renderTick)
	{
		EnsureStarted(server: false);
		ApplyPendingSnapshots();

		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			if (!_interpolators.TryGetValue(unit.UnitId, out SnapshotInterpolator interpolator))
			{
				continue;
			}

			// Into or out of a vehicle at the render clock, not at decode: the transform
			// drawn is that far behind. Out, it is drawn where it got out from the first
			// frame, not slid there from the vehicle.
			if (unit.TryTakeRidingChange(renderTick, out uint changeTick, out bool gotOut) && gotOut)
			{
				interpolator.DropBefore(changeTick);
			}

			// The pitch channel carries a turret's yaw, unwrapped (PushRecord); a unit has no pitch.
			if (interpolator.TrySample(renderTick, out Vector3 position, out float yaw, out float turretYaw))
			{
				unit.ApplyRemoteTransform(position, yaw, turretYaw);
			}
			interpolator.Prune(renderTick);
		}
	}

	/// <summary>
	/// Autoloads are ready before the map is, so the barracks and the navigation
	/// mesh cannot be found in <c>_Ready</c>. Same arrangement as the player
	/// roster's spawn points.
	/// </summary>
	private void EnsureStarted(bool server)
	{
		if (_started)
		{
			return;
		}

		_started = true;
		CollectBarracks();
		Defenses.Collect(GetTree());

		if (server)
		{
			BakeNavigation();
			CollectCover();
			PlaceMapStructures();
		}
	}

	// ---- server: production ------------------------------------------------

	private void ServerBuild(uint tick)
	{
		for (int i = 0; i < _barracks.Count; i++)
		{
			Barracks barracks = _barracks[i];
			if (!barracks.Queue.Tick(tick, out byte definitionId, out byte tag))
			{
				continue;
			}

			Vector3 at = DeployPoint(barracks, definitionId, tick, out int node);
			Unit unit = SpawnUnit(definitionId, at, barracks.Team);
			if (unit == null)
			{
				// The field is full. Refund rather than swallow it: the strategist paid
				// for a unit and has to get either the unit or the points back.
				UnitDefinition definition = UnitCatalog.Definition(definitionId);
				CombatManager.Instance?.Match.Strategist.Refund(definition?.Cost ?? 0);
				GD.PushWarning($"[rts] unit pool full ({SimConfig.MaxUnits}); refunded a {UnitCatalog.NameOf(definitionId)}");
				continue;
			}

			// Fresh units walk out of the door rather than standing in it; a rule's unit
			// joins the rule's squad and gets its standing command instead (docs/SQUADS.md §5.3).
			unit.Order = new UnitOrder
			{
				Kind = OrderKind.Move,
				Target = barracks.RallyPoint,
				Anchor = unit.GlobalPosition,
				TargetOwnerId = OwnerId.None,
			};
			JoinRuleSquad(unit, tag, tick);
			UnitsProduced++;
			if (node != ForwardDeploy.Door)
			{
				UnitsDeployedForward++;
			}

			AgentEventBus.Emit(AgentEventKind.UnitBuilt, tick, unit.UnitId, definitionId, i,
				unit.GlobalPosition.X, unit.GlobalPosition.Z);
		}
	}

	/// <summary>
	/// Puts a unit on the field and tells every client about it. Reliable, because
	/// the roster is state and not a sample.
	/// </summary>
	private Unit SpawnUnit(byte definitionId, Vector3 position, Team team)
	{
		if (_ordered.Count >= SimConfig.MaxUnits)
		{
			return null;
		}

		ushort id = NextUnitId();
		if (id == 0)
		{
			return null;
		}

		Unit unit = CreateUnit(id, definitionId, position, team, simulated: true);

		if (Multiplayer.HasMultiplayerPeer() && Multiplayer.GetPeers().Length > 0)
		{
			Rpc(MethodName.ServerSpawnUnit, (int)id, definitionId, (byte)team, position);
		}

		return unit;
	}

	/// <summary>
	/// The lowest unused id. Ids are a ushort on the wire, so they wrap; at the
	/// production rates this game can sustain, wrapping means "a very long round",
	/// not "a collision".
	/// </summary>
	private ushort NextUnitId()
	{
		for (int attempt = 0; attempt <= ushort.MaxValue; attempt++)
		{
			ushort candidate = _nextUnitId++;
			if (_nextUnitId == 0)
			{
				// 0 is "no unit" everywhere it appears; skip it on the wrap.
				_nextUnitId = 1;
			}

			if (candidate != 0 && !_units.ContainsKey(candidate))
			{
				return candidate;
			}
		}

		return 0;
	}

	// ---- server: simulation ------------------------------------------------

	/// <summary>
	/// One unit's tick: re-scan for a target when it is due, decide what that makes
	/// it, walk, turn and shoot.
	/// </summary>
	private void SimulateUnit(Unit unit, uint tick)
	{
		if (!unit.IsAlive)
		{
			return;
		}

		// Before the plan, the scan and the target: a rider does none of it, and a unit
		// getting in this tick spends no ray and fires nothing from inside.
		if (SimulateCargo(unit, tick))
		{
			return;
		}

		// A drone flying the strategist's strike does nothing else (docs/OUTPOST.md §3.3).
		if (unit.Order.Kind == OrderKind.Strike)
		{
			ServerStrike(unit, tick);
			return;
		}

		UnitContext plan = PlanOf(unit);

		if (tick >= unit.NextScanTick)
		{
			// A unit that shoots nothing never picks a target — the dropship — so an attack
			// order is a flight to its point, a defend order to its anchor, and one that
			// names a player is a flight to where the click was (docs/VEHICLES.md §8.1).
			if (unit.Traits.EngageRangeMeters > 0f)
			{
				AcquireTarget(unit, tick);
			}

			// With nothing of its own to shoot, a call for covering fire to answer
			// (docs/OUTPOST.md §4.5).
			SenseCoveringFire(unit, tick);

			if (plan != null)
			{
				Encode(unit, plan, tick);
			}

			// Staggered by the unit's own id, so fifty units do not all re-scan on the
			// same tick (docs/IMPLEMENTATION_PLAN.md §6). The offset is taken once, on
			// the unit's first scan, and then every scan is a fixed interval later.
			uint stagger = unit.NextScanTick == 0 ? unit.UnitId % (uint)SimConfig.UnitTargetRefreshTicks : 0u;
			unit.NextScanTick = tick + (uint)SimConfig.UnitTargetRefreshTicks + stagger;
		}

		bool hasTarget = TryResolveTarget(unit, out Vector3 targetPoint, out Vector3 targetVelocity,
			out float targetDistance);

		// A unit with a suppression window — the heavy gunner — that has just lost
		// sight of a live target fights the place it last saw it as though the target
		// were still there (docs/NETCODE.md §10.8). Everything below sees a target; the
		// unit's own TargetOwnerId stays empty, so nobody takes it for a focus.
		if (hasTarget)
		{
			Suppression.Remember(ref unit.LastSeen, unit.TargetOwnerId, targetPoint, tick,
				unit.Definition?.SuppressTicks ?? 0);
		}
		else
		{
			unit.TargetOwnerId = OwnerId.None;
			hasTarget = !UnitContext.PicksNoTarget(DryPaced(unit), unit.Autonomy)
				&& Suppress(unit, tick, ref targetPoint, ref targetVelocity, ref targetDistance);
		}

		// An operative closing on a quarry runs its own tactics this tick, not its plan's
		// (docs/OUTPOST.md §4.2); one with no quarry is a unit like any other.
		OperativeDecision operative = default;
		if (IsOperative(unit))
		{
			operative = StepOperative(unit, tick, hasTarget);
			if (operative.Hunting)
			{
				plan = null;
			}
		}

		// Under micro-autonomy, a unit with nothing to shoot fires back at where fire came
		// from when its plan says to (docs/TACTICS.md §5.1) — last tick's plan, as the
		// squad focus is: a place, so nobody's focus and nothing to throw a grenade at.
		bool firingAtPlace = false;
		if (!hasTarget && plan is { Intent.FireAt: true })
		{
			firingAtPlace = hasTarget = FireAtPlace(unit, plan.Intent.FirePoint, ref targetPoint, ref targetVelocity,
				ref targetDistance);
		}

		// Else, at an operative's call, on its quarry (docs/OUTPOST.md §4.5): a place too.
		if (!hasTarget && unit.HasCoverCall && tick <= unit.CoverCallUntil)
		{
			firingAtPlace = hasTarget = FireAtPlace(unit, unit.CoverCallPoint, ref targetPoint, ref targetVelocity,
				ref targetDistance);
		}

		// What its weapon is doing, for a plan that crouches to reload in cover
		// (docs/TACTICS.md §5.8).
		plan?.SenseWeapon(unit.Weapon.IsReloading, unit.Weapon.ShotIndex, unit.Weapon.Ammo, unit.Discipline.BurstIndex,
			DryPaced(unit));

		// Resolved before the plan looks at the order: a finished site stands the
		// builder down this tick.
		Structure site = unit.Order.Kind == OrderKind.Build ? ResolveBuildOrder(unit) : null;

		// Where to go, and whether to stand to fight: the order's answer under legacy,
		// the running task's under --bot-ai htn (docs/HTN_BOTS.md §5.2). A patrol turns
		// round only on reaching an end its order sent it to.
		Vector3 destination;
		bool hasDestination;
		bool holdsWhileEngaging;
		bool followsOrder = true;
		if (operative.Hunting)
		{
			destination = operative.Point;
			hasDestination = operative.Moves;
			holdsWhileEngaging = !operative.Moves;
			followsOrder = false;
		}
		else if (plan != null)
		{
			destination = Planned(unit, plan, tick, hasTarget, firingAtPlace, targetPoint, out hasDestination,
				out holdsWhileEngaging, out followsOrder);
		}
		else
		{
			destination = UnitBrain.Destination(unit.Order, unit.GlobalPosition, hasTarget, targetPoint,
				unit.Traits, out hasDestination);
			holdsWhileEngaging = UnitBrain.HoldsWhileEngaging(unit.Order.Kind);
		}

		// Crouched or standing, as its plan says this tick (docs/TACTICS.md §5.8): legacy
		// plans nothing, and stands. Under --unit-pacing on, a unit keeping the cover rhythm
		// is down behind its low wall through its discipline's pause too (docs/ENGAGEMENT.md
		// §4.3); the plan's own crouch still wins.
		unit.Rhythm = PacesFire && !operative.Hunting && plan is { Intent.Rhythm: true } && unit.DisciplineTraits.Rises;
		unit.RhythmDown = unit.Rhythm && FireDiscipline.Down(unit.Discipline, tick);
		unit.TakePosture(operative.Hunting ? operative.Crouch ? UnitPosture.Crouched : UnitPosture.Standing
			: plan is { Intent.Crouch: true } || unit.RhythmDown ? UnitPosture.Crouched : UnitPosture.Standing);

		// A builder with a site to work on works on it whenever it is in reach, and
		// stands still to do it (docs/NETCODE.md §10.5). The structure counts it. One
		// whose plan has sent it to cover is not working, or it would stand there.
		bool working = site != null && followsOrder && Construction.InReach(site.Footprint, unit.GlobalPosition);
		if (working)
		{
			site.Workers++;
		}

		// An aircraft's destination is bounded to the field where it steers, and it has
		// arrived when it is over it, measured flat. Ground units keep the distance they
		// always had: legacy's decisions must not move (docs/HTN_BOTS.md D5).
		bool aircraft = unit.IsAircraft;
		if (aircraft)
		{
			destination = AircraftDestination(unit, destination);
		}

		float destinationDistance = !hasDestination || working ? 0f
			: aircraft ? AircraftDistance(unit, destination)
			: unit.GlobalPosition.DistanceTo(destination);

		var situation = new UnitSituation(unit.IsAlive, unit.Order.Kind, hasTarget, targetDistance,
			destinationDistance);
		unit.State = UnitBrain.Next(situation, unit.Traits);

		bool arrived = hasDestination && destinationDistance <= unit.Traits.ArrivalRadiusMeters;
		UnitBrain.AdvancePatrol(ref unit.Order, arrived && followsOrder);

		// A unit that stops to fight stops; one on a move order shoots on the walk.
		bool holding = working || (unit.State == UnitStateId.Engaging && holdsWhileEngaging);
		if (aircraft)
		{
			// A patrol that turned round this tick flies to its other end rather than
			// landing at this one.
			if (arrived && unit.Order.Kind == OrderKind.Patrol)
			{
				destination = AircraftDestination(unit, UnitBrain.Destination(unit.Order, unit.GlobalPosition, hasTarget,
					targetPoint, unit.Traits, out hasDestination));
			}

			SteerAircraft(unit, destination, hasDestination, tick);
		}
		else
		{
			unit.Steer(destination, hasDestination && !holding, SimConfig.TickDelta);
		}
		if (unit.FacesTravel)
		{
			// The hull the way it is going, a turret at what it is shooting
			// (docs/UNIT_MODELS.md §3, §7.3).
			unit.FaceTravelAndLay(targetPoint, hasTarget, SimConfig.TickDelta);
		}
		else
		{
			unit.FaceTowards(hasTarget ? targetPoint : working ? site.Pose.Base : destination, SimConfig.TickDelta);
		}

		// A marksman holding its fire leaves a target beyond its hold-fire range alone
		// (docs/TACTICS.md §5.3): it still sees it, and stands to it, but does not shoot.
		bool holdFire = operative.Hunting ? operative.HoldFire : HoldsFire(plan, hasTarget, targetDistance);

		// Bursts and a reaction before the first (docs/ENGAGEMENT.md §4.1): a planning unit
		// under --unit-pacing on, at a target or at a place alike, but for a place under the
		// gunner's SuppressPoint, which its plan already paces (1 s on, 1 s off).
		bool paced = PacesFire && plan != null
			&& !(firingAtPlace && plan.Intent.Goal == UnitGoal.SuppressPoint);
		ServerFire(unit, tick, hasTarget && !holdFire, targetPoint, targetVelocity, plan is { Intent.Reload: true },
			paced, tokens: PacesFire && plan != null, rhythm: unit.Rhythm);
		ServerThrow(unit, tick, hasTarget && !firingAtPlace && !holdFire, targetPoint, targetVelocity);
		if (plan is { Intent.ThrowAt: true })
		{
			ThrowAtHidden(unit, plan, tick);
		}

		ServerResupply(unit, tick);
	}

	// ---- server: resupply (docs/HTN_BOTS.md §8, D2) --------------------------

	/// <summary>
	/// The supply sources for this tick: every barracks' ring
	/// (<see cref="Resupply.BarracksReach"/>), then every living supply truck's reach.
	/// Taken before any unit moves, so every unit is measured against the same field.
	/// </summary>
	private void CollectSupplies()
	{
		_supplyCount = 0;
		for (int i = 0; i < _barracks.Count && _supplyCount < _supplies.Length; i++)
		{
			Barracks barracks = _barracks[i];
			_supplies[_supplyCount++] = new SupplySource(barracks.GlobalPosition,
				Resupply.BarracksReach(barracks.DefendedRadiusMeters), unitId: 0, barracks.Team);
		}

		for (int i = 0; i < _ordered.Count && _supplyCount < _supplies.Length; i++)
		{
			Unit unit = _ordered[i];
			if (unit.IsOnField && unit.Definition is { IsSupply: true } definition)
			{
				_supplies[_supplyCount++] = new SupplySource(unit.GlobalPosition, definition.SupplyRadiusMeters,
					unit.UnitId, unit.Team);
			}
		}
	}

	/// <summary>
	/// One tick of the resupply rule for one unit, while it is inside a friendly source's
	/// reach: health back at its own rate once it has not been hit for
	/// <see cref="Resupply.DamageLockoutTicks"/>, and its rounds filled back up at once,
	/// lockout or none (<see cref="Ammunition"/>). A rule of the game, whoever gave the
	/// unit its orders and whichever AI the bots run.
	/// </summary>
	private void ServerResupply(Unit unit, uint tick)
	{
		bool heals = unit.CanBeResupplied && Resupply.CanHeal(tick, unit.LastDamagedTick);
		bool rearms = unit.CanBeRearmed;
		if ((!heals && !rearms) || !Resupply.IsSupplied(unit.GlobalPosition, unit.UnitId, unit.Team, Supplies))
		{
			return;
		}

		if (rearms)
		{
			RoundsResupplied += unit.Rearm();
			_ammoRevision++;
		}

		if (!heals)
		{
			return;
		}

		float before = unit.Health;
		unit.Heal(SimConfig.TickDelta);
		HealthResupplied += unit.Health - before;
		UnitsResupplied++;
	}

	/// <summary>
	/// Runs a unit's weapon over a synthesized input frame. The frame holds the
	/// trigger down and reports it as a fresh press every tick, which is right for
	/// both fire modes: <see cref="FireMode.Auto"/> reads the hold and everything
	/// else reads the edge, and <see cref="WeaponState.NextFireTick"/> is what
	/// actually decides the cadence either way. With nothing to fire at, a plan that asks
	/// for a reload presses that instead (docs/TACTICS.md §5.2).
	///
	/// A unit that has fired every round it carries does not pull the trigger
	/// (<see cref="Ammunition"/>): it still sees, aims and stands to its target, and fires
	/// nothing until it is back inside a supply source's reach. Every round that leaves
	/// spends one.
	///
	/// A <paramref name="paced"/> unit pulls it only when its discipline says
	/// (<see cref="FireDiscipline"/>): in bursts, after a reaction to a player it has newly
	/// seen, and reloading inside a pause when the magazine is short of a burst. A unit under
	/// the hit <paramref name="tokens"/> aims as they say (docs/ENGAGEMENT.md §4.2) — every
	/// planning unit under the switch, the gunner's <c>SuppressPoint</c> too, which its
	/// discipline leaves to the plan's own rhythm. A unit keeping the cover
	/// <paramref name="rhythm"/> stands a moment after a pause before its next burst (§4.3).
	/// </summary>
	private void ServerFire(Unit unit, uint tick, bool hasTarget, Vector3 targetPoint, Vector3 targetVelocity,
		bool reload = false, bool paced = false, bool tokens = false, bool rhythm = false)
	{
		CombatManager combat = CombatManager.Instance;
		if (combat == null)
		{
			return;
		}

		// A crouched unit does not fire — it stands to shoot (docs/TACTICS.md §5.8) — and
		// its weapon still steps, so a reload runs on behind the wall.
		bool pullingTrigger = hasTarget && unit.State == UnitStateId.Engaging && unit.Posture == UnitPosture.Standing
			&& unit.HasRounds;
		if (pullingTrigger)
		{
			CountTrigger(unit);
		}

		int owner = OwnerId.ForUnit(unit.UnitId);
		if (paced)
		{
			int carried = Ammunition.IsLimited(unit.Rounds) ? unit.Rounds : int.MaxValue;
			FireCall call = FireDiscipline.Step(ref unit.Discipline, unit.DisciplineTraits, owner, tick, pullingTrigger,
				unit.TargetOwnerId, unit.Weapon.Ammo, carried, rhythm);
			pullingTrigger = call == FireCall.Fire;
			reload |= call == FireCall.Reload && !unit.Weapon.IsReloading;
		}

		InputButtons buttons = pullingTrigger ? InputButtons.Fire : reload ? InputButtons.Reload : InputButtons.None;

		var frame = InputFrame.Create(tick, 0f, 0f, unit.Yaw, 0f, buttons);
		var context = new InputContext(frame, (ushort)InputButtons.None, SimConfig.TickDelta);

		WeaponStats stats = WeaponCatalog.StatsFor(unit.Weapon.DefinitionId);
		if (WeaponSim.Step(ref unit.Weapon, stats, context, tick) != WeaponAction.Fire)
		{
			return;
		}

		unit.LastShotTick = tick;
		if (unit.SpendRound())
		{
			_ammoRevision++;
		}

		CountRoundFired(unit, tick);

		// Fire an operative can move under (docs/OUTPOST.md §4.5).
		if (unit.Definition is { GivesCoveringFire: true })
		{
			_coveringFire[(int)unit.Team].NoteShot(targetPoint, tick);
		}

		Vector3 muzzle = unit.EyePosition;
		ProjectileStats projectile = WeaponCatalog.Projectiles.Length > unit.Weapon.DefinitionId
			? WeaponCatalog.Projectiles[unit.Weapon.DefinitionId]
			: default;

		Vector3 lead = UnitBrain.Lead(muzzle, targetPoint, targetVelocity, projectile.MuzzleVelocity);
		Vector3 aim = (lead - muzzle).Normalized();

		// The unit's own cone, not the weapon's: the same rifle in a rifleman's hands
		// and a tank's should not shoot the same (docs/IMPLEMENTATION_PLAN.md §M3).
		float cone = unit.Definition?.AccuracyConeRadians ?? 0f;
		uint coneSeed = Spread.Seed(owner, unit.Weapon.DefinitionId, unit.Weapon.ShotIndex);

		// Under the tokens, at a player: a hit token's holder settles its cone, any other aims
		// on the miss ring; at a place, guarded off the players it would hit (docs/ENGAGEMENT.md
		// §4.2).
		Vector3? tokenAim = tokens
			? TokenAimOf(unit, combat, tick, owner, muzzle, aim, lead, targetPoint, projectile, cone, coneSeed)
			: null;
		Vector3 direction = tokenAim ?? Spread.Apply(aim, cone, coneSeed);

		// No lag compensation: a unit has no client and therefore no latency to owe.
		combat.SpawnProjectile(tick, owner, unit.Weapon.DefinitionId, muzzle, direction, catchUpTicks: 0);

		// After the aim, which reads the burst this round belongs to and whether it is the
		// first at its player.
		if (paced)
		{
			FireDiscipline.Shot(ref unit.Discipline, unit.DisciplineTraits, owner, tick, unit.Weapon.Ammo);
		}
	}

	/// <summary>
	/// A unit's hand grenade (docs/NETCODE.md §10.9): thrown at the player it is
	/// fighting when they are in throwing range and either behind something — their
	/// middle hidden with their head over a wall, or gone to ground where a gunner is
	/// still firing (<see cref="Suppression"/>) — or slow enough to still be there when
	/// the fuse runs out (<see cref="GrenadeSim.ShouldThrow"/>). Aimed at their feet on
	/// the low arc, with the unit's own cone, as its gun is. A reflex of the unit's
	/// hands, like the trigger: the same under either AI, and whoever gave the order.
	///
	/// Under <c>--unit-pacing on</c> a planning unit's throws are rationed (docs/ENGAGEMENT.md
	/// §4.6): it waits its own seeded interval after its last throw
	/// (<see cref="GrenadeSim.RationedIntervalTicks"/>), leaves a player or a fired-from cell
	/// another unit of its side threw at within <see cref="GrenadePlan.ClaimTicks"/> to that
	/// throw (<see cref="GrenadeClaims"/>), and throws only if no unit of its board squad has
	/// within <see cref="UnitPlanTraits.SquadGrenadeTicks"/>. A throw refused by any of these
	/// spends nothing and restarts no interval.
	///
	/// Its own blast spares its own side (<c>CombatManager.Explode</c>), so a unit has
	/// no friend near the target to mind.
	/// </summary>
	private void ServerThrow(Unit unit, uint tick, bool hasTarget, Vector3 targetPoint, Vector3 targetVelocity)
	{
		// Decided at the scan rate, staggered by id as the scans are: working out the
		// arc is a few thousand integration steps, and a throw a sixth of a second late
		// at somebody standing still lands in the same place.
		if (!hasTarget || unit.State != UnitStateId.Engaging || !unit.Grenades.HasAny
			|| unit.Posture != UnitPosture.Standing
			|| (tick + unit.UnitId) % (uint)SimConfig.UnitTargetRefreshTicks != 0
			|| CombatManager.Instance is not { } combat)
		{
			return;
		}

		// A target it can still see stands where the player's feet are. One it is
		// suppressing has no player any more, only a point: their middle, as last seen.
		bool suppressing = unit.TargetOwnerId == OwnerId.None;
		Vector3 feet;
		if (suppressing)
		{
			feet = targetPoint + (Vector3.Down * SuppressedChestMeters);
		}
		else if (combat.Find(PeerId(unit.TargetOwnerId)) is { Character: { } character })
		{
			feet = character.SimPosition;
		}
		else
		{
			return;
		}

		Vector3 eye = unit.EyePosition;
		var situation = new ThrowSituation(
			hasGrenade: true,
			ready: GrenadeReady(unit, tick),
			distanceMeters: eye.DistanceTo(feet),
			targetSpeed: new Vector2(targetVelocity.X, targetVelocity.Z).Length(),
			targetInCover: suppressing || unit.AimsHigh,
			endangersFriends: false);

		// Rationed (docs/ENGAGEMENT.md §4.6): one grenade at a player in the air for the side,
		// claimed as a throw at a hidden one is, and one a board squad in its interval.
		bool rationed = RationsGrenades(unit);
		long key = suppressing
			? GrenadeCandidate.Fired(feet, tick).Key
			: GrenadeCandidate.Contact(unit.TargetOwnerId, feet, tick).Key;
		GrenadeClaims claims = _grenadeClaims[(int)unit.Team];

		ProjectileStats round = WeaponCatalog.RoundFor(WeaponCatalog.HandGrenade);
		if (!GrenadeSim.ShouldThrow(situation)
			|| (rationed && (claims.IsClaimedByOther(key, tick, unit.UnitId) || SquadHoldsGrenade(unit, tick)))
			|| !GrenadeSim.TrySolve(eye, feet, round, out Vector3 aim)
			|| !GrenadeSim.TrySpend(ref unit.Grenades, tick, GrenadeSim.ThrowIntervalTicks))
		{
			return;
		}

		if (rationed)
		{
			claims.Claim(key, tick, unit.UnitId);
			NoteSquadGrenade(unit, tick);
		}

		LaunchGrenade(unit, combat, tick, aim, situation.TargetInCover);
	}

	// TODO(control points 1, docs/CONTROL_POINTS.md §6): strategist units should be able to
	// shoot at drones. A drone is never a candidate here, and a unit's round is never
	// tested against one (CombatManager.FirstContact): it needs both.
	/// <summary>
	/// Finds the nearest ground-force player this unit can see, and keeps the one it
	/// has while that is still true. One line-of-sight ray per unit per scan, which
	/// at fifty units and a ten-tick stagger is five rays a tick.
	/// </summary>
	private void AcquireTarget(Unit unit, uint tick)
	{
		CombatManager combat = CombatManager.Instance;
		if (combat == null)
		{
			return;
		}

		// Dry under the pacing, its micro-autonomy on (docs/ENGAGEMENT.md §4.4): nothing to
		// fire, so nothing to stand in the open for. It keeps to its order's walk.
		if (UnitContext.PicksNoTarget(DryPaced(unit), unit.Autonomy))
		{
			unit.TargetOwnerId = OwnerId.None;
			unit.AimsHigh = false;
			return;
		}

		// Down behind its low wall by the cover rhythm (docs/ENGAGEMENT.md §4.3): while the
		// pause lasts it keeps the target it has, alive and in reach, without a ray — a crouched
		// eye does not see over the wall, and a scan from it would end the fight from cover in
		// every pause. When it does look, it looks from its standing eye, as it stands to fire.
		Vector3 eye = unit.RhythmDown ? StandingEye(unit) : unit.EyePosition;
		if (FireDiscipline.KeepsTarget(unit.RhythmDown, unit.Discipline, tick) && OwnerId.IsPeer(unit.TargetOwnerId)
			&& combat.Find(OwnerId.PeerOf(unit.TargetOwnerId)) is { Character: not null, IsAlive: true } kept
			&& kept.Team != unit.Team && UnitBrain.CanAcquire(eye.DistanceTo(kept.Character.EyePosition), unit.Traits))
		{
			return;
		}

		// A target the strategist named outranks whatever the sensor finds, for as
		// long as it is alive and in range. Past that the unit falls back to the
		// sensor and walks towards where the order said it was.
		if (unit.Order.Kind == OrderKind.Attack && OwnerId.IsPeer(unit.Order.TargetOwnerId))
		{
			PlayerCombat named = combat.Find(OwnerId.PeerOf(unit.Order.TargetOwnerId));
			if (named?.Character != null && named.IsAlive && named.Team != unit.Team
				&& UnitBrain.CanAcquire(eye.DistanceTo(named.Character.EyePosition), unit.Traits))
			{
				unit.TargetOwnerId = unit.Order.TargetOwnerId;
				unit.AimsHigh = AimsHigh(unit, eye, named);
				return;
			}
		}

		// Under micro-autonomy, whoever last fired at it next (docs/TACTICS.md §4.1): it
		// shoots back at its shooter when it can see them, by the focus's rule below —
		// one ray, which replaces the search's when it is clear.
		int shooter = unit.Plan != null && unit.Autonomy == MicroAutonomy.On && FiredUpon.IsRecent(unit.Fire, tick)
			? PeerId(unit.Fire.ShooterOwnerId)
			: 0;
		int blockedShooter = 0;
		if (shooter != 0 && combat.Find(shooter) is { Character: not null, IsAlive: true } fired
			&& fired.Team != unit.Team
			&& UnitBrain.CanAcquire(eye.DistanceTo(fired.Character.EyePosition), unit.Traits))
		{
			if (HasLineOfSight(eye, fired.Character.EyePosition))
			{
				unit.TargetOwnerId = OwnerId.ForPeer(shooter);
				unit.AimsHigh = AimsHigh(unit, eye, fired);
				return;
			}

			blockedShooter = shooter;
		}

		// An escort next tries whoever is shooting at the builder it guards (docs/TACTICS.md
		// §5.10), by the same rule: one ray, which replaces the search's when it is clear.
		int builderShooter = EscortShooter(unit);
		int blockedBuilderShooter = 0;
		if (builderShooter != 0 && builderShooter != blockedShooter
			&& combat.Find(builderShooter) is { Character: not null, IsAlive: true } attacker
			&& attacker.Team != unit.Team
			&& UnitBrain.CanAcquire(eye.DistanceTo(attacker.Character.EyePosition), unit.Traits))
		{
			if (HasLineOfSight(eye, attacker.Character.EyePosition))
			{
				unit.TargetOwnerId = OwnerId.ForPeer(builderShooter);
				unit.AimsHigh = AimsHigh(unit, eye, attacker);
				return;
			}

			blockedBuilderShooter = builderShooter;
		}

		// Under --bot-ai htn, the squad's focus next (docs/HTN_BOTS.md §5.2): a target
		// a squad-mate holds, taken when this unit's sensor has it with a clear line.
		// Its one ray replaces the search's when it is clear; when it is not, the search
		// skips that player rather than paying for the same ray twice.
		int focused = PeerId(unit.Plan?.Intent.TargetOwnerId ?? OwnerId.None);
		int blocked = 0;
		if (focused != 0 && focused != blockedShooter && focused != blockedBuilderShooter
			&& combat.Find(focused) is { Character: not null, IsAlive: true } focus
			&& focus.Team != unit.Team
			&& UnitBrain.CanAcquire(eye.DistanceTo(focus.Character.EyePosition), unit.Traits))
		{
			if (HasLineOfSight(eye, focus.Character.EyePosition))
			{
				unit.TargetOwnerId = OwnerId.ForPeer(focused);
				unit.AimsHigh = AimsHigh(unit, eye, focus);
				return;
			}

			blocked = focused;
		}

		PlayerCombat best = null;
		float bestDistance = float.MaxValue;

		for (int i = 0; i < combat.PlayerCount; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);
			if (player?.Character == null || !player.IsAlive || player.Team == unit.Team
				|| (blocked != 0 && player.PeerId == blocked) || (blockedShooter != 0 && player.PeerId == blockedShooter)
				|| (blockedBuilderShooter != 0 && player.PeerId == blockedBuilderShooter))
			{
				continue;
			}

			float distance = eye.DistanceTo(player.Character.EyePosition);
			if (!UnitBrain.CanAcquire(distance, unit.Traits) || distance >= bestDistance)
			{
				continue;
			}

			if (!HasLineOfSight(eye, player.Character.EyePosition))
			{
				continue;
			}

			best = player;
			bestDistance = distance;
		}

		unit.TargetOwnerId = best != null ? OwnerId.ForPeer(best.PeerId) : OwnerId.None;
		unit.AimsHigh = best != null && AimsHigh(unit, eye, best);
	}

	/// <summary>
	/// Dry under the pacing (docs/ENGAGEMENT.md §4.4, <see cref="UnitFact.Dry"/>): a unit that
	/// plans, with no rounds left and none coming from a reload.
	/// </summary>
	private bool DryPaced(Unit unit) => PacesFire && unit.Plan != null && unit.IsDry;

	/// <summary>Where its eye is when it stands, whatever its posture now.</summary>
	private static Vector3 StandingEye(Unit unit) =>
		unit.GlobalPosition + (Vector3.Up * unit.Body.EyeHeight(UnitPosture.Standing));

	/// <summary>
	/// Where a unit that has lost sight of its target keeps firing, if it is one that
	/// does (<see cref="Suppression"/>): the point it last aimed at, still, while its
	/// window is open, the player is alive and the point is in range. The point is a
	/// place and not a player, so it is not led.
	/// </summary>
	private static bool Suppress(Unit unit, uint tick, ref Vector3 point, ref Vector3 velocity, ref float distance)
	{
		if (!unit.LastSeen.IsSet)
		{
			return false;
		}

		int peer = PeerId(unit.LastSeen.OwnerId);
		bool alive = peer != 0 && CombatManager.Instance?.Find(peer) is { IsAlive: true };
		Vector3 eye = unit.EyePosition;
		if (!Suppression.TryPoint(unit.LastSeen, tick, alive, eye, unit.Traits.EngageRangeMeters, out Vector3 at))
		{
			Suppression.Clear(ref unit.LastSeen);
			return false;
		}

		point = at;
		velocity = Vector3.Zero;
		distance = eye.DistanceTo(at);
		return true;
	}

	/// <summary>
	/// Where a unit firing back at a place aims (docs/TACTICS.md §5.1): the point, while
	/// it is inside the unit's engage range. Not led — it is a place.
	/// </summary>
	private static bool FireAtPlace(Unit unit, Vector3 at, ref Vector3 point, ref Vector3 velocity, ref float distance)
	{
		Vector3 eye = unit.EyePosition;
		float range = eye.DistanceTo(at);
		if (range > unit.Traits.EngageRangeMeters)
		{
			return false;
		}

		point = at;
		velocity = Vector3.Zero;
		distance = range;
		return true;
	}

	/// <summary>
	/// Whether a planning unit should aim at its target's head rather than its chest
	/// (docs/COVER.md §3): the chest is behind something and the head is not — a point
	/// <see cref="Exposure.HeadMeters"/> under the eye can be seen, so a crouched head
	/// whose crown clears a wall does not count. Under <c>--bot-ai htn</c> only: legacy
	/// aims where it always has. Two rays on the scan, and only for a planning unit.
	/// </summary>
	private bool AimsHigh(Unit unit, Vector3 eye, PlayerCombat target) =>
		unit.Plan != null && !HasLineOfSight(eye, target.Character.Hitbox.Center)
		&& HasLineOfSight(eye, Exposure.Below(target.Character.EyePosition));

	/// <summary>
	/// Where this unit's current target is right now, if it still has one worth
	/// having. Runs every tick — unlike acquisition — because a target's position is
	/// what the unit is aiming at.
	/// </summary>
	private bool TryResolveTarget(Unit unit, out Vector3 point, out Vector3 velocity, out float distance)
	{
		point = Vector3.Zero;
		velocity = Vector3.Zero;
		distance = float.MaxValue;

		if (unit.TargetOwnerId == OwnerId.None || CombatManager.Instance is not { } combat)
		{
			return false;
		}

		if (!OwnerId.IsPeer(unit.TargetOwnerId))
		{
			return false;
		}

		PlayerCombat target = combat.Find(OwnerId.PeerOf(unit.TargetOwnerId));
		if (target?.Character == null || !target.IsAlive)
		{
			return false;
		}

		// Chest rather than eye: the centre of the capsule is what a hit test is most
		// likely to agree with — unless the chest is behind cover and the head is not
		// (docs/COVER.md §3).
		point = unit.AimsHigh ? target.Character.EyePosition : target.Character.Hitbox.Center;
		velocity = target.Character.Velocity;
		distance = unit.EyePosition.DistanceTo(point);

		return !UnitBrain.ShouldDropTarget(distance, unit.Traits);
	}

	// ---- server: planning (--bot-ai htn) ------------------------------------

	/// <summary>
	/// Decides, once, whether units plan: when the bot director has resolved
	/// <c>--bot-ai</c> over the game mode. The director is made on the first server
	/// frame, so this waits for it rather than reading the flag a second way.
	/// </summary>
	private void ResolveAi()
	{
		if (_aiResolved || PlayerManager.Instance?.Bots is not { } bots)
		{
			return;
		}

		_aiResolved = true;

		// A person's Take and Assault run on the commander's squad domain under htn, and strike
		// at once under legacy, which plans nothing (docs/SQUADS.md §6.6–§6.7).
		_squadCommands = new SquadCommands(bots.Ai == BotAi.Htn ? bots.CommanderPlanning : null, RosterTraits.Default);
		if (bots.Ai == BotAi.Htn)
		{
			_planning = new UnitPlanning(UnitPlanTraits.Default);
			_drill = new SquadDrill(new DrillPlanning(DrillTraits.Default), Squads.Capacity);
			GD.Print("[rts] units plan with the HTN (docs/HTN_BOTS.md §5.2)");
		}
	}

	/// <summary>A unit's planning context, made the first time it is simulated; null under legacy.</summary>
	private UnitContext PlanOf(Unit unit)
	{
		// An aircraft follows its order through UnitBrain: cover, defend posts and pad
		// posts mean nothing to it (docs/VEHICLES.md §9.2).
		if (_planning == null || unit.Team != Team.Strategist || unit.IsAircraft)
		{
			return null;
		}

		return unit.Plan ??= _planning.CreateContext(unit.Traits);
	}

	/// <summary>Drops a unit's plan: it has a new order, or it is dead. Its pooled queues go back to the pool.</summary>
	private void ResetPlan(Unit unit)
	{
		unit.HasDrillSpot = false;
		if (unit.Plan != null)
		{
			_planning?.Reset(unit.Plan);
		}
	}

	/// <summary>
	/// The squad census and the neighbour list, once a tick, before any unit moves
	/// (docs/HTN_BOTS.md §5.2): every squad's living units, centroid, fight and
	/// focus, and every living unit as a friend to be surveyed. One pass over the
	/// units and one over the board's members; no rays.
	/// </summary>
	private void CountSquads()
	{
		_neighbourCount = 0;
		for (int i = 0; i < _ordered.Count && _neighbourCount < _neighbours.Length; i++)
		{
			Unit unit = _ordered[i];

			// Riders and aircraft are nobody's neighbours: a dropship's position fourteen
			// metres up, and its view over every wall, would skew the odds round it.
			if (unit.IsOnField && !unit.IsAircraft && unit.Team == Team.Strategist)
			{
				_neighbours[_neighbourCount++] = new Neighbour(unit.UnitId, unit.GlobalPosition, HealthFraction(unit),
					unit.State == UnitStateId.Engaging);
			}
		}

		_census.Begin();
		for (int s = 0; s < Squads.Capacity; s++)
		{
			if (!Squads.At(s).Active)
			{
				continue;
			}

			int members = Squads.MembersOf(s, _squadMembers);
			for (int m = 0; m < members; m++)
			{
				Unit unit = Find(_squadMembers[m]);
				if (unit != null && unit.IsOnField && !unit.IsAircraft)
				{
					_census.Add(s, unit.UnitId, unit.GlobalPosition, unit.State == UnitStateId.Engaging,
						unit.TargetOwnerId);
				}
			}
		}

		_census.End(Squads, CombatManager.Instance?.Visibility?.Contacts);
	}

	/// <summary>
	/// Bands what the side remembers, who is around, the unit's squad and its own
	/// body into the unit facts, and fills in the places its operators steer by
	/// (docs/HTN_BOTS.md §5.2). On the unit's own scan, over what the side already
	/// knows: no ray here.
	/// </summary>
	private void Encode(Unit unit, UnitContext plan, uint tick)
	{
		plan.Tick = tick;
		Vector3 at = unit.GlobalPosition;
		UnitOrder order = unit.Order;
		UnitPlanTraits traits = plan.Traits;
		ContactMemory memory = CombatManager.Instance?.Visibility?.Contacts;
		float sensor = unit.Traits.SensorRadiusMeters;
		bool attackNamed = order.Kind == OrderKind.Attack && order.TargetOwnerId != OwnerId.None;

		int squad = Squads.SquadOf(unit.UnitId);
		Squad board = Squads.At(squad);
		bool hasSquad = squad >= 0 && _census.AliveIn(squad) > 0;

		// A control point to take (docs/HTN_BOTS.md §5.2, "take the point"): an attack that
		// names no contact, at a point on a resource node, by the rule the economy counts
		// bodies with; and under micro-autonomy a move onto one (docs/TACTICS.md §5.6).
		bool objective = false;
		Vector3 node = Vector3.Zero;
		float nodeRadius = 0f;
		EconomyService economy = CombatManager.Instance?.Economy;
		bool takes = UnitContext.TakesPointUnder(order.Kind, order.TargetOwnerId, unit.Autonomy, unit.Traits.Doctrine,
			hasSquad ? board.Phase : SquadPhase.Moving);
		for (int i = 0; takes && economy != null && i < economy.NodeCount && !objective; i++)
		{
			ResourceNode candidate = economy.NodeAt(i);
			if (candidate != null && candidate.Covers(order.Target))
			{
				objective = true;
				node = candidate.GlobalPosition;
				nodeRadius = candidate.CaptureRadiusMeters;
			}
		}

		// What the side remembers: anything within this unit's sensor range of it or
		// of its anchor; where the target an attack order named was last seen; and
		// the contact nearest the anchor, which a defended ring turns to face.
		bool sideKnown = false;
		bool named = false;
		Vector3 namedPoint = Vector3.Zero;
		bool threat = false;
		float threatMeters = traits.ThreatBearingMeters;
		Vector3 threatPoint = Vector3.Zero;
		float nearestMeters = sensor;
		bool nearest = false;
		Vector3 nearestPoint = Vector3.Zero;
		bool pointThreatened = false;
		float pointThreatMeters = traits.ThreatBearingMeters;
		Vector3 pointThreat = Vector3.Zero;
		for (int i = 0; memory != null && i < memory.Count; i++)
		{
			if (!memory.IsRemembered(i, tick))
			{
				continue;
			}

			KnownContact known = memory.At(i);
			float fromAnchor = order.Anchor.DistanceTo(known.Position);
			float fromUnit = at.DistanceTo(known.Position);
			sideKnown |= fromAnchor <= sensor || fromUnit <= sensor;

			if (fromUnit <= nearestMeters)
			{
				nearest = true;
				nearestMeters = fromUnit;
				nearestPoint = known.Position;
			}

			if (attackNamed && known.OwnerId == order.TargetOwnerId)
			{
				named = true;
				namedPoint = known.Position;
			}

			if (fromAnchor <= threatMeters)
			{
				threat = true;
				threatMeters = fromAnchor;
				threatPoint = known.Position;
			}

			// The threat to the point: measured from the point, not from where the unit
			// stood when it was ordered, which is what an attack order's anchor is.
			float fromPoint = objective ? node.DistanceTo(known.Position) : float.MaxValue;
			if (fromPoint <= pointThreatMeters)
			{
				pointThreatened = true;
				pointThreatMeters = fromPoint;
				pointThreat = known.Position;
			}
		}

		plan.HasNamedTargetPoint = named;
		plan.NamedTargetPoint = namedPoint;

		Neighbourhood around = Neighbourhood.Survey(unit.UnitId, at, _neighbours.AsSpan(0, _neighbourCount), memory,
			tick, (OddsBand)plan.Get(UnitFact.Odds), engagedRadiusMeters: traits.EngagedFriendMeters);
		plan.FriendPoint = around.NearestFriendPosition;

		plan.HasSquad = hasSquad;
		plan.SquadAlive = hasSquad ? _census.AliveIn(squad) : 0;
		plan.SquadCentroid = hasSquad ? _census.CentroidOf(squad) : at;
		plan.FocusOwnerId = hasSquad ? _census.FocusOf(squad) : OwnerId.None;
		plan.HasStaging = hasSquad && board.HasStaging;
		plan.StagingPoint = board.StagingPoint;
		if (plan.HasStaging && SpacesSquad(unit, out int spaced))
		{
			// Paced, a squad waits on posts round its staging point, not on the point
			// (docs/ENGAGEMENT.md §4.5, E5), the first towards where it will attack.
			plan.StagingPoint = Formation.StagingPost(board.StagingPoint, board.Target,
				Math.Max(_census.Rank(spaced, unit.UnitId), 0), _census.AliveIn(spaced), traits.StagingPostMeters,
				traits.StagingPostMaxMeters);
		}

		// A fight to go to. A squad-mate's first: at the squad's focus, where the side
		// last saw it, else where its units in the fight stand. Else the nearest friend
		// in a fight nearby: at its target, else where it stands.
		int matesEngaging = hasSquad
			? _census.EngagingIn(squad) - (unit.State == UnitStateId.Engaging ? 1 : 0)
			: 0;
		bool support = false;
		Vector3 supportPoint = Vector3.Zero;
		if (matesEngaging > 0)
		{
			support = true;
			supportPoint = TryRemembered(memory, plan.FocusOwnerId, tick, out Vector3 focusPoint)
				? focusPoint
				: _census.EngagedCentroidOf(squad);
		}
		else if (around.EngagedFriendId != 0)
		{
			support = true;
			Unit friend = Find((ushort)around.EngagedFriendId);
			supportPoint = friend != null && TryRemembered(memory, friend.TargetOwnerId, tick, out Vector3 friendTarget)
				? friendTarget
				: around.EngagedFriendPosition;
		}

		plan.HasSupport = support;
		plan.SupportPoint = supportPoint;

		// Post k of n on a ring round the anchor, the first facing the threat: the
		// nearest remembered contact, else the ground force's spawns.
		plan.HasPost = order.Kind == OrderKind.Defend;
		float ringMeters = 0f;
		if (plan.HasPost)
		{
			int count = hasSquad ? _census.AliveIn(squad) : 1;
			int rank = hasSquad ? Math.Max(_census.Rank(squad, unit.UnitId), 0) : 0;
			Vector3 towards = threat ? threatPoint : PlayerManager.Instance?.SpawnCentroid ?? order.Anchor;
			float radius = DefendPosts.Radius(count, traits.PostSpacingMeters, traits.PostMinRadiusMeters,
				unit.Traits.LeashRadiusMeters * traits.PostLeashShare);
			plan.PostPoint = DefendPosts.Post(order.Anchor, rank, count, DefendPosts.Bearing(order.Anchor, towards),
				radius);
			ringMeters = radius;
		}

		// Its post on the point its attack is on: k of n round the centre, as a defended
		// ring is, facing the threat to the point; in from the edge by what keeps it on
		// the point however far short of its post it stops. And whether it is one of
		// those that must stand on the point, or may fight from cover beside it.
		bool holds = false;
		if (objective)
		{
			if (!pointThreatened)
			{
				pointThreat = PlayerManager.Instance?.SpawnCentroid ?? order.Anchor;
			}

			int count = hasSquad ? _census.AliveIn(squad) : 1;
			int rank = hasSquad ? Math.Max(_census.Rank(squad, unit.UnitId), 0) : 0;
			float limit = ControlPoint.PostLimit(nodeRadius, traits.ObjectiveEnterMeters,
				unit.Traits.ArrivalRadiusMeters, traits.PointPostMarginMeters);
			float radius = DefendPosts.Radius(count, traits.PostSpacingMeters, MathF.Min(traits.PostMinRadiusMeters, limit),
				limit);
			plan.ObjectivePost = DefendPosts.Post(node, rank, count, DefendPosts.Bearing(node, pointThreat), radius);
			holds = ControlPoint.Holds(unit.UnitId, at, node, nodeRadius, _neighbours.AsSpan(0, _neighbourCount),
				traits.HoldersPerPoint);
		}

		plan.ObjectivePoint = node;
		plan.ObjectiveRadius = nodeRadius;

		// Its part in its squad's drill (docs/TACTICS.md §5.5), before everything the drill
		// changes: where a gunner suppresses, whether it reacts, where its cover is.
		SenseDrill(unit, plan, squad);

		// A heavy gunner's places to suppress (docs/TACTICS.md §5.2), before its cover, which
		// is behind a wall it can fire over at the nearest.
		SenseGunner(unit, plan, order, tick, memory, objective, squad);

		// Cover from the fire when it is reacting to it (docs/TACTICS.md §5.1), else a spot by
		// the builder it escorts (§5.10), else cover from the fight: one spot a unit, so one of
		// the three.
		bool hasFireCover = SenseFireCover(unit, plan, order, tick, objective, node, holds);
		bool escorting = SenseEscort(unit, plan, order, mayTakeCover: !hasFireCover);
		bool hasCover = !hasFireCover && !escorting && SenseCover(unit, plan, order, tick, nearest, nearestPoint,
			threat ? threatPoint : PlayerManager.Instance?.SpawnCentroid ?? order.Anchor, ringMeters,
			objective, node, nodeRadius, holds, pointThreat);
		if (hasFireCover || escorting)
		{
			plan.HasCoverPoint = false;
		}

		// Under --unit-pacing on, a rifleman whose target is far off fires one burst where it
		// stands before it walks to its spot (docs/ENGAGEMENT.md §4.3).
		plan.CoverFirst = TryTargetFeet(unit, out Vector3 targetFeet)
			&& UnitContext.TakesCoverFirst(PacesFire, unit.Autonomy, unit.Traits.Doctrine, order.Kind, unit.HasRounds,
				Flat(unit.GlobalPosition, targetFeet), plan.Traits.CoverFirstMeters);

		// A grenade at a hidden enemy (docs/TACTICS.md §5.4): on its way first, when its
		// order goes somewhere.
		SenseGrenade(unit, plan, order, tick, memory, UnitContext.GoesSomewhere(order.Kind),
			OrderToward(plan, order, objective, node), squad);

		// A marksman's peek pair and whom to peek at (docs/TACTICS.md §5.3).
		SenseMarksman(unit, plan, order, tick, memory, objective, squad);

		plan.FallbackPoint = plan.HasStaging ? plan.StagingPoint
			: TryNearestRally(unit.Team, at, out Vector3 rally) ? rally
			: order.Anchor;

		// The nearest friendly supply source, by the edge of its reach (D2): a barracks'
		// ring or a truck, never the unit's own truck. One a unit with no rate to heal
		// at and no rounds to run out of is no source at all.
		int source = Resupply.Nearest(at, unit.UnitId, unit.Team, Supplies, out float supplyEdge);
		bool serves = source >= 0
			&& ((unit.Definition?.RegenPerSecond ?? 0f) > 0f || Ammunition.IsLimited(unit.FullRounds));
		plan.SupplyPoint = serves ? _supplies[source].Position : at;

		plan.Encode(new UnitSense
		{
			SideKnown = sideKnown,
			HealthFraction = HealthFraction(unit),
			Odds = around.Odds,
			FriendEngaged = support,
			HasSquad = hasSquad,
			SquadPhase = board.Phase,
			Autonomous = IsBotOrder(unit.OrderIssuer),
			UnderFire = unit.LastDamagedTick != 0 && tick - unit.LastDamagedTick <= (uint)traits.UnderFireTicks,
			FriendNear = around.Friends > 0,
			HasSupply = serves,
			SupplyEdgeMeters = supplyEdge,
			AmmoShort = !Ammunition.IsFull(unit.Rounds, unit.FullRounds),
			AmmoLow = Ammunition.IsBelow(unit.Rounds, unit.FullRounds, traits.AmmoLowFraction),
			Paced = PacesFire,
			HasCover = hasCover,
			CoverHides = hasCover,
			Objective = objective,
			HasFireCover = hasFireCover,
			FireCoverHides = hasFireCover,
		});
	}

	/// <summary>
	/// The unit's cover, on its scan (docs/COVER.md §6), from what it is doing: a
	/// builder hides from the nearest contact the side remembers, behind anything, and so
	/// does a unit dry under the pacing (docs/ENGAGEMENT.md §4.4) from where it was shot at
	/// or that contact, under a fighting order and inside its leash; a
	/// unit with a target takes a low wall it can fire over at it, inside its leash
	/// when it has one, and a heavy gunner suppressing without one does the same
	/// against the nearest place it suppresses (docs/TACTICS.md §5.2); a unit on a
	/// defended ring with nothing to shoot moves its post
	/// to a spot beside it with a wall between it and the ring's threat; a unit taking
	/// a control point takes a low wall on the point, or just off it when it need not
	/// stand on it, against the threat to the point. Returns true for a spot to fight
	/// or hide from — what the <see cref="UnitFact.Cover"/> fact is about; a post behind
	/// cover is just where its post is.
	/// </summary>
	private bool SenseCover(Unit unit, UnitContext plan, in UnitOrder order, uint tick, bool nearest, Vector3 nearestPoint,
		Vector3 ringThreat, float ringMeters, bool objective, Vector3 point, float pointRadius, bool holds,
		Vector3 pointThreat)
	{
		plan.HasCoverPoint = false;
		plan.CoverLow = false;
		if (Cover.Count == 0 || (unit.Definition?.IsSupply ?? false))
		{
			unit.HasCoverSpot = false;
			return false;
		}

		// The base of its squad's drill fights from the fire position the drill found it
		// (docs/TACTICS.md §5.5): a low wall it can fire over at the threat point.
		if (plan.Get(UnitFact.DrillTask) == (byte)DrillTask.FirePosition && plan.HasDrillPoint)
		{
			unit.HasCoverSpot = false;
			plan.HasCoverPoint = true;
			plan.CoverPoint = plan.DrillPoint;
			plan.CoverLow = plan.DrillLow;
			return true;
		}

		// Dry under the pacing, its micro-autonomy on (docs/ENGAGEMENT.md §4.4): behind anything in
		// reach, from where it was shot at or the nearest contact the side remembers, inside its
		// leash, under a fighting order. On a point, the point's spot below.
		CoverSpot spot;
		bool fromFire = FiredUpon.IsRecent(unit.Fire, tick);
		if (order.Kind is OrderKind.Attack or OrderKind.Defend or OrderKind.None && !objective
			&& unit.Autonomy == MicroAutonomy.On && DryPaced(unit) && (fromFire || nearest)
			&& UpdateUnitCover(unit, UnitCoverQuery(unit, fromFire ? FiredFromFeet(unit) : nearestPoint, mustFire: false,
				UnitCoverSearchMeters), out spot)
			&& InLeash(order, spot.Position, unit))
		{
			return Use(spot);
		}

		if (order.Kind == OrderKind.Build)
		{
			// From where it was shot at, under micro-autonomy, when it knows (docs/TACTICS.md
			// §5.0.1); else from the nearest contact the side remembers, as before.
			bool fired = unit.Autonomy == MicroAutonomy.On && FiredUpon.IsRecent(unit.Fire, tick);
			if ((fired || nearest) && UpdateUnitCover(unit, UnitCoverQuery(unit, fired ? FiredFromFeet(unit) : nearestPoint,
				mustFire: false, BuilderCoverSearchMeters), out spot))
			{
				return Use(spot);
			}
		}
		else if (objective)
		{
			// Against the threat to the point rather than whatever it is shooting, so the
			// spot does not move with each target; inside the radius for a unit that must
			// stand on the point, up to a few metres outside it for one that need not; and
			// only once near enough to walk to, so a squad still on its way keeps pace
			// rather than running for a wall (docs/HTN_BOTS.md §5.2, "take the point").
			UnitPlanTraits traits = plan.Traits;
			float bound = holds
				? pointRadius - traits.ObjectiveEnterMeters - traits.PointPostMarginMeters
				: pointRadius + traits.PointCoverSlackMeters;
			if (bound > 0f && Flat(unit.GlobalPosition, point) <= bound + UnitCoverSearchMeters)
			{
				CoverQuery query = UnitCoverQuery(unit, pointThreat, mustFire: true, bound);
				query.From = point;
				query.MinThreatMeters = 0f;
				query.MaxThreatMeters = 0f;
				if (UpdateUnitCover(unit, query, out spot))
				{
					return Use(spot);
				}
			}
		}
		else if (order.Kind is OrderKind.Attack or OrderKind.Defend or OrderKind.None
			&& TryTargetFeet(unit, out Vector3 target))
		{
			if (UpdateUnitCover(unit, UnitCoverQuery(unit, target, mustFire: true, UnitCoverSearchMeters), out spot)
				&& InLeash(order, spot.Position, unit))
			{
				return Use(spot);
			}
		}
		else if (order.Kind is OrderKind.Attack or OrderKind.Defend or OrderKind.None && plan.SuppressPlaces.Length > 0
			&& (plan.Is(UnitFact.Suppress) || plan.Is(UnitFact.BeltLow)))
		{
			// A heavy gunner with nothing of its own to shoot, suppressing or filling its belt:
			// a low wall it can fire over at the nearest place it suppresses (docs/TACTICS.md §5.2).
			if (UpdateUnitCover(unit, UnitCoverQuery(unit, plan.SuppressPlaces[0], mustFire: true, UnitCoverSearchMeters),
				out spot) && InLeash(order, spot.Position, unit))
			{
				return Use(spot);
			}
		}
		else if (plan.HasPost && order.Kind == OrderKind.Defend)
		{
			// Anywhere on or just outside the ring, nearest its own post first, against
			// the ring's threat however far off it is — a ring faces the spawns before
			// anything has been seen. Across the ring, so that a wall laid on the threat's
			// side is found from the posts behind it too (docs/COVER.md §7); and no further
			// out than a wall laid for it, so a squad holding a node stays on the node.
			CoverQuery query = UnitCoverQuery(unit, ringThreat, mustFire: true,
				(2f * ringMeters) + PostCoverSearchMeters);
			query.From = plan.PostPoint;
			query.MinThreatMeters = 0f;
			query.MaxThreatMeters = 0f;
			if (UpdateUnitCover(unit, query, out spot)
				&& Flat(order.Anchor, spot.Position) <= ringMeters + PostCoverSlackMeters)
			{
				plan.PostPoint = spot.Position;
				return false;
			}
		}

		unit.HasCoverSpot = false;
		return false;

		bool Use(in CoverSpot found)
		{
			plan.HasCoverPoint = true;
			plan.CoverPoint = found.Position;
			plan.CoverLow = found.Low;
			return true;
		}
	}

	/// <summary>Where its target's feet are, for a player it is shooting at.</summary>
	private static bool TryTargetFeet(Unit unit, out Vector3 feet)
	{
		feet = Vector3.Zero;
		if (!OwnerId.IsPeer(unit.TargetOwnerId)
			|| CombatManager.Instance?.Find(OwnerId.PeerOf(unit.TargetOwnerId)) is not { Character: not null } target)
		{
			return false;
		}

		feet = target.Character.SimPosition;
		return true;
	}

	/// <summary>A spot inside the leash of a unit that has one: defending or holding, as <see cref="UnitBrain.InLeash"/> reads it.</summary>
	private static bool InLeash(in UnitOrder order, Vector3 spot, Unit unit) =>
		order.Kind is not (OrderKind.Defend or OrderKind.None)
		|| Flat(order.Anchor, spot) <= unit.Traits.LeashRadiusMeters;

	/// <summary>
	/// The worst fire this window, as the plan feels it: under --unit-pacing on, not until
	/// the unit's seeded reaction to the window's first round has passed (docs/ENGAGEMENT.md
	/// §4.6), so units near-missed by one round flinch one after another, not on its tick.
	/// The rest of the engine — cover searches, the drill, a gunner's list — knows of the
	/// fire at once, as before: only the plan's reaction waits.
	/// </summary>
	private FireKind FeltFire(Unit unit, uint tick)
	{
		FireKind kind = FiredUpon.KindAt(unit.Fire, tick);
		if (kind == FireKind.None)
		{
			return kind;
		}

		if (PacesFire
			&& !FireDiscipline.FeelsFire(unit.DisciplineTraits, OwnerId.ForUnit(unit.UnitId), unit.Fire.FirstTick, tick))
		{
			return FireKind.None;
		}

		CountFireFelt(unit, kind, tick);
		return kind;
	}

	/// <summary>
	/// One tick of the unit domain: the order, position and target into the context,
	/// the planner ticked, and the intent it leaves turned into where to walk and
	/// whether to stand to fight. An intent that follows the order asks
	/// <see cref="UnitBrain.Destination"/>, as legacy does.
	/// </summary>
	private Vector3 Planned(Unit unit, UnitContext plan, uint tick, bool hasTarget, bool firingAtPlace,
		Vector3 targetPoint, out bool hasDestination, out bool holdsWhileEngaging, out bool followsOrder)
	{
		plan.Tick = tick;
		plan.SenseAutonomy(unit.Autonomy);
		plan.SenseFire(FeltFire(unit, tick), unit.Fire.Origin, unit.Fire.LastTick, unit.Fire.LastHitTick);

		// Firing back at a place is not a target of its own (docs/TACTICS.md §5.1): the
		// plan that asked for it must not read it as one and end itself.
		plan.Track(unit.GlobalPosition, unit.Order, hasTarget && !firingAtPlace, targetPoint);
		UnitGoal before = plan.Intent.Goal;
		_planning.Tick(plan);

		// A unit starting one of the tactics of docs/TACTICS.md §5, for the agent stream; and
		// one waiting for its squad to gather, which a Take or an Assault asks of its members
		// whatever their micro-autonomy (docs/SQUADS.md §6.2, §9).
		if (plan.Intent.Goal != before
			&& (UnitContext.IsTactic(plan.Intent.Goal) || plan.Intent.Goal == UnitGoal.WaitForSquad))
		{
			AgentEventBus.Emit(AgentEventKind.UnitTask, tick, unit.UnitId, unit.DefinitionId, (int)plan.Intent.Goal,
				unit.GlobalPosition.X, unit.GlobalPosition.Z);
		}

		// And one setting off for resupply, for the engagement pacing's count of trips for
		// rounds alone (docs/ENGAGEMENT.md §5 E0).
		if (plan.Intent.Goal != before && plan.Intent.Goal == UnitGoal.Resupply)
		{
			CountResupplyTrip(unit, plan, tick);
		}

		// And one leaving its task while it is down behind its wall in a pause by the cover
		// rhythm, the player it last fired at still alive (docs/ENGAGEMENT.md §4.3): what
		// keeping the target is there to prevent. A target killed in the pause ends the fight.
		if (plan.Intent.Goal != before && unit.RhythmDown && FireDiscipline.Down(unit.Discipline, tick)
			&& OwnerId.IsPeer(unit.Discipline.TargetOwnerId)
			&& CombatManager.Instance?.Find(OwnerId.PeerOf(unit.Discipline.TargetOwnerId)) is { IsAlive: true })
		{
			unit.FireTally.LeftWhileDown();
		}

		UnitIntent intent = plan.Intent;
		followsOrder = intent.Goal == UnitGoal.None || intent.Move == UnitMove.Order;
		holdsWhileEngaging = intent.Goal == UnitGoal.None
			? UnitBrain.HoldsWhileEngaging(unit.Order.Kind)
			: intent.StopToFight;

		if (followsOrder)
		{
			return UnitBrain.Destination(unit.Order, unit.GlobalPosition, hasTarget, targetPoint, unit.Traits,
				out hasDestination);
		}

		hasDestination = true;
		switch (intent.Move)
		{
			case UnitMove.Target:
				return !intent.Formation ? hasTarget ? targetPoint : intent.Point
					: hasTarget ? InFormation(unit, targetPoint, targetPoint)
					: InFormation(unit, intent.Point, intent.FormationPoint);

			case UnitMove.Point:
				return intent.Formation ? InFormation(unit, intent.Point, intent.FormationPoint) : intent.Point;

			default:
				hasDestination = false;
				return unit.GlobalPosition;
		}
	}

	/// <summary>
	/// Whether the order came from a computer strategist, which is what lets a unit
	/// retreat on its own (docs/HTN_BOTS.md §8, D1). A person's order, a seat an
	/// external policy drives, and no order at all are carried out as given.
	/// </summary>
	private static bool IsBotOrder(int issuer) =>
		issuer != 0 && (PlayerManager.Instance?.Bots?.IsBot(issuer) ?? false)
		&& !(AgentServer.Instance?.IsAttached(issuer) ?? false);

	/// <summary>Where the side last saw <paramref name="ownerId"/>, if it remembers it.</summary>
	private static bool TryRemembered(ContactMemory memory, int ownerId, uint tick, out Vector3 position)
	{
		int index = ownerId == OwnerId.None ? -1 : memory?.IndexOf(ownerId) ?? -1;
		bool remembered = index >= 0 && memory.IsRemembered(index, tick);
		position = remembered ? memory.At(index).Position : Vector3.Zero;
		return remembered;
	}

	/// <summary>The rally point of the nearest barracks on <paramref name="team"/>'s side.</summary>
	private bool TryNearestRally(Team team, Vector3 from, out Vector3 rally)
	{
		rally = Vector3.Zero;
		float best = float.MaxValue;
		for (int i = 0; i < _barracks.Count; i++)
		{
			Barracks barracks = _barracks[i];
			float distance = barracks.Team == team ? from.DistanceSquaredTo(barracks.RallyPoint) : float.MaxValue;
			if (distance < best)
			{
				best = distance;
				rally = barracks.RallyPoint;
			}
		}

		return best < float.MaxValue;
	}

	private static float HealthFraction(Unit unit) => unit.Health / (unit.Definition?.MaxHealth ?? 100f);

	private static int PeerId(int ownerId) => OwnerId.IsPeer(ownerId) ? OwnerId.PeerOf(ownerId) : 0;

	/// <summary>Adds one tick's unit pass to the running mean on the HUD.</summary>
	private void TimeUnits(long elapsed)
	{
		_unitTimeSum += elapsed;
		if (++_unitTimeSamples < UnitTimeWindowTicks)
		{
			return;
		}

		UnitMilliseconds = (float)(_unitTimeSum * 1000.0 / Stopwatch.Frequency / _unitTimeSamples);
		_unitTimeSum = 0;
		_unitTimeSamples = 0;
	}

	/// <summary>How many unit goals there are, none included: they are numbered from 0 without a gap.</summary>
	private static readonly int GoalCount = Enum.GetValues<UnitGoal>().Length;

	/// <summary>
	/// What the planning units are doing, for the debug HUD: how many run each task,
	/// and how many are waiting for their squad. Empty under legacy.
	/// </summary>
	public string DescribeUnitPlans()
	{
		if (_planning == null)
		{
			return string.Empty;
		}

		Span<int> goals = stackalloc int[GoalCount];
		int waiting = 0;
		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			if (unit.IsOnField && unit.Plan != null)
			{
				goals[(int)unit.Plan.Intent.Goal]++;
				waiting += UnitContext.Paces(unit.Plan.Intent.Goal) && unit.Plan.Waiting ? 1 : 0;
			}
		}

		var text = new System.Text.StringBuilder();
		for (int g = 1; g < goals.Length; g++)
		{
			if (goals[g] > 0)
			{
				text.Append(goals[g]).Append(' ').Append((UnitGoal)g).Append("  ");
			}
		}

		if (goals[0] > 0)
		{
			text.Append(goals[0]).Append(" idle  ");
		}

		text.Append($"| {waiting} waiting for squad");
		return text.ToString();
	}

	/// <summary>
	/// Takes corpses off the field once clients have had time to see them die. A
	/// dead unit stays in the snapshot until then, which is what makes its death
	/// visible rather than a node that vanished.
	/// </summary>
	private void ServerReapCorpses(uint tick)
	{
		for (int i = _ordered.Count - 1; i >= 0; i--)
		{
			Unit unit = _ordered[i];
			if (unit.IsAlive || unit.DespawnTick == 0 || tick < unit.DespawnTick)
			{
				continue;
			}

			ushort id = unit.UnitId;
			Despawn(id);

			if (Multiplayer.HasMultiplayerPeer() && Multiplayer.GetPeers().Length > 0)
			{
				Rpc(MethodName.ServerDespawnUnit, (int)id);
			}
		}
	}

	// ---- server: damage, asked for by CombatManager -------------------------

	/// <summary>
	/// The first unit a segment runs into, if any is nearer than
	/// <paramref name="nearest"/>.
	///
	/// Like a player's, a unit's hit is decided here and not by a physics query:
	/// units are on their own collision layer precisely so that a projectile's world
	/// cast finds the wall behind them and not them (docs/NETCODE.md §5).
	/// </summary>
	public Unit QuerySegment(Vector3 from, Vector3 to, float sweepRadius, int attackerOwnerId, Team attackerTeam,
		ref float nearest, out Vector3 point)
	{
		point = to;
		Unit hit = null;

		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];

			// Its own muzzle sits inside its own capsule, and friendly fire between
			// units would make a firing line a suicide pact. A rider is inside its
			// vehicle, and nothing reaches it there (docs/VEHICLES.md V-D6).
			if (!unit.IsOnField || unit.Team == attackerTeam || OwnerId.ForUnit(unit.UnitId) == attackerOwnerId)
			{
				continue;
			}

			if (Hitbox.SegmentIntersects(unit.Hitbox, from, to, sweepRadius, out float t) && t < nearest)
			{
				nearest = t;
				hit = unit;
				point = from + ((to - from) * t);
			}
		}

		return hit;
	}

	/// <summary>
	/// Applies a hit to a unit, scaled for what it was hit with
	/// (<see cref="Armour.DamageTaken"/>), and reports what that came to. Returns
	/// true when that killed it. A tank takes nothing from a bullet
	/// (docs/NETCODE.md §10.6); everything else takes all of one.
	///
	/// <paramref name="attackerOwnerId"/> is carried only so that the agent API's
	/// <c>unit_lost</c> record can name who did it (docs/AGENT_API.md §8); nothing
	/// in the simulation reads it.
	///
	/// <paramref name="vehicleScale"/> is the round's own share against a vehicle
	/// (<see cref="ProjectileStats.VehicleDamageScale"/>), applied only to a unit that
	/// is one (<see cref="UnitDefinition.IsVehicle"/>): a hand grenade does a quarter of
	/// itself to a truck or a tank (docs/NETCODE.md §10.9).
	/// </summary>
	public bool Damage(Unit unit, float amount, bool explosive, float vehicleScale, int attackerOwnerId, uint tick,
		out float dealt)
	{
		dealt = 0f;
		if (unit == null || !unit.IsAlive)
		{
			return false;
		}

		UnitDefinition definition = unit.Definition;
		dealt = Armour.DamageTaken(amount, explosive, definition?.BulletDamageScale ?? 1f,
			definition?.IsVehicle == true ? vehicleScale : 1f);
		if (dealt > 0f)
		{
			unit.LastDamagedTick = tick;
		}

		if (!unit.ApplyDamage(dealt))
		{
			return false;
		}

		UnitsLost++;
		unit.DespawnTick = tick + CorpseTicks;
		ResetPlan(unit);
		_coveringFire[(int)unit.Team].Withdraw(unit.UnitId);
		Squads.Leave(unit.UnitId);
		Roster.Leave(unit.UnitId);

		// A dead unit is never aboard (docs/VEHICLES.md §5.1). Nothing reaches a rider
		// to kill it, and a wreck takes its riders out before it hurts them; this is
		// the guard for whatever does anyway.
		if (unit.IsRiding)
		{
			Find(unit.RidingIn)?.Cargo?.Remove(unit.UnitId);
			unit.RidingIn = 0;
			unit.ApplyPresentation();
		}

		CountUnitDeath(unit, tick);
		AgentEventBus.Emit(AgentEventKind.UnitLost, tick, unit.UnitId, unit.DefinitionId, attackerOwnerId,
			unit.GlobalPosition.X, unit.GlobalPosition.Z);
		return true;
	}

	/// <summary>Distance from a blast to a unit's capsule, for splash damage.</summary>
	public static float DistanceToBlast(Unit unit, Vector3 point)
	{
		HitCapsule capsule = unit.Hitbox;
		return Mathf.Max(0f, Mathf.Sqrt(Hitbox.DistanceToAxisSquared(capsule, point)) - capsule.Radius);
	}

	// ---- orders (docs/NETCODE.md §6.3) --------------------------------------

	/// <summary>
	/// Asks the server to order units about. Applied immediately when this process
	/// is the authority; a client shows its own marker and finds out what happened
	/// by watching where the units go.
	/// </summary>
	public void RequestOrder(int[] unitIds, OrderKind kind, Vector3 target, int targetOwnerId)
	{
		if (unitIds == null || unitIds.Length == 0)
		{
			return;
		}

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientIssueOrder, unitIds, (byte)kind, target, targetOwnerId);
			net.Stats.RecordSent(16 + (unitIds.Length * 4));
			return;
		}

		ApplyOrder(net?.LocalPeerId ?? 1, unitIds, (byte)kind, target, targetOwnerId);
	}

	/// <summary>Client -> server, reliable: an order is a decision, not a sample.</summary>
	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientIssueOrder(int[] unitIds, byte kind, Vector3 target, int targetOwnerId)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(16 + ((unitIds?.Length ?? 0) * 4));
		ApplyOrder(Multiplayer.GetRemoteSenderId(), unitIds, kind, target, targetOwnerId);
	}

	/// <summary>
	/// Server-side: issues an order on behalf of a peer that has no client to send
	/// one, which is what a computer strategist is
	/// (docs/IMPLEMENTATION_PLAN.md §M3.5).
	///
	/// It lands in the same <see cref="ApplyOrder"/> a client's RPC does, so the bot
	/// is subject to every ownership check a person is. A span rather than an array
	/// because the caller batches its orders out of a buffer it keeps, and the unit
	/// path allocates nothing per tick (docs/IMPLEMENTATION_PLAN.md §3).
	/// </summary>
	public void ServerIssueOrder(int peerId, ReadOnlySpan<int> unitIds, OrderKind kind, Vector3 target,
		int targetOwnerId)
	{
		if (NetworkManager.Instance is { IsClient: true })
		{
			return;
		}

		ApplyOrder(peerId, unitIds, (byte)kind, target, targetOwnerId);
	}

	/// <summary>Server-side: queues a unit on behalf of a peer with no client. See <see cref="ServerIssueOrder"/>.</summary>
	public bool ServerQueueUnit(int peerId, int barracksIndex, byte definitionId)
	{
		if (NetworkManager.Instance is { IsClient: true })
		{
			return false;
		}

		return ApplyBuild(peerId, barracksIndex, definitionId);
	}

	/// <summary>
	/// Server-side: takes the last unit off a queue on behalf of a peer with no
	/// client. The parity half of <see cref="RequestCancelBuild"/>, which assumes
	/// the local peer and therefore cannot serve a strategist policy
	/// (docs/AGENT_API.md §2, §7.4).
	/// </summary>
	public void ServerCancelBuild(int peerId, int barracksIndex)
	{
		if (NetworkManager.Instance is { IsClient: true })
		{
			return;
		}

		ApplyCancelBuild(peerId, barracksIndex);
	}

	/// <summary>Server-side: moves a barracks' rally point. See <see cref="ServerCancelBuild"/>.</summary>
	public void ServerSetRally(int peerId, int barracksIndex, Vector3 point)
	{
		if (NetworkManager.Instance is { IsClient: true })
		{
			return;
		}

		ApplyRally(peerId, barracksIndex, point);
	}

	/// <summary>
	/// Puts a unit on the field where a scenario asked for one, outside the build
	/// queue and without charging anybody (docs/AGENT_API.md §9.1).
	///
	/// This is the one entry point in the game that exists only for the playtest
	/// harness, and it is deliberately narrow: no ownership check, because there is
	/// no owner to check — the caller is the agent socket, which is a trust
	/// boundary of its own and is refused on a public bind without a token
	/// (§4.1). Returns the unit id, or 0 when the field is full.
	/// </summary>
	public ushort ServerPlaceUnit(byte definitionId, Vector3 position, Team team, OrderKind order)
	{
		if (NetworkManager.Instance is { IsClient: true } || !UnitCatalog.TrySanitize(definitionId, out byte id))
		{
			return 0;
		}

		Unit unit = SpawnUnit(id, position, team);
		if (unit == null)
		{
			return 0;
		}

		unit.Order = order == OrderKind.None || order == OrderKind.Stop
			? UnitOrder.Hold(position)
			: new UnitOrder
			{
				Kind = order,
				Target = position,
				Anchor = position,
				TargetOwnerId = OwnerId.None,
			};

		return unit.UnitId;
	}

	/// <summary>
	/// Validates and applies an order. Every one of these checks is answering a
	/// byte a client chose (docs/NETCODE.md §1, §6.3): is the sender a strategist,
	/// does the order type exist, does the sender's side own each unit.
	///
	/// What a client cannot honestly send counts in <see cref="RejectedOrders"/>: a
	/// malformed id, a unit of the other side. What can change within a round trip — a
	/// unit that died, got into a vehicle or was freed a moment ago — is skipped without
	/// counting, because an honest client's selection lags the server by that much
	/// (docs/VEHICLES.md §5.2). Riders are skipped, so ordering a vehicle never touches
	/// its passengers; and a vehicle with units still walking to it keeps the order for
	/// when they are aboard, unless it is a stop.
	///
	/// An order to a squad member is a direct order, which detaches it from its squad's
	/// command until the squad's next one (docs/SQUADS.md §5.1, SQ-D5), unless it is the
	/// squad's own: <paramref name="squadOrder"/>, a squad command or a reinforcement's
	/// standing command, given as the squad's owner.
	/// </summary>
	private void ApplyOrder(int senderPeerId, ReadOnlySpan<int> unitIds, byte kind, Vector3 target,
		int targetOwnerId, bool squadOrder = false)
	{
		if (unitIds.Length == 0 || !UnitOrder.IsIssuable(kind))
		{
			RejectedOrders++;
			return;
		}

		Team senderTeam = CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce;
		if (senderTeam != Team.Strategist)
		{
			RejectedOrders++;
			return;
		}

		var ordered = (OrderKind)kind;
		uint tick = NetworkManager.Instance?.Tick ?? 0;
		int accepted = 0;

		for (int i = 0; i < unitIds.Length; i++)
		{
			int raw = unitIds[i];
			if (raw <= 0 || raw > ushort.MaxValue)
			{
				RejectedOrders++;
				continue;
			}

			Unit unit = Find((ushort)raw);
			if (unit == null || !unit.IsOnField)
			{
				continue;
			}

			if (unit.Team != senderTeam)
			{
				RejectedOrders++;
				continue;
			}

			// A strike is given only to the units of the order that carry a charge
			// (docs/OUTPOST.md §3.3): the rest of a mixed selection keep the order they had.
			if (ordered == OrderKind.Strike && unit.Definition is not { CanStrike: true })
			{
				continue;
			}

			UnitOrder order = ordered == OrderKind.Stop
				? UnitOrder.Hold(unit.GlobalPosition)
				: new UnitOrder
				{
					Kind = ordered,
					Target = target,
					// A patrol runs between where the unit was told and where it stood
					// when it was told; a defend order anchors on the point itself.
					Anchor = ordered == OrderKind.Defend ? target : unit.GlobalPosition,
					TargetOwnerId = UnitOrder.NamesTarget(ordered) ? targetOwnerId : OwnerId.None,
					Returning = false,
				};
			unit.OrderIssuer = senderPeerId;
			unit.OrderTick = tick;
			if (!squadOrder)
			{
				DirectSquadOrder(unit.UnitId, senderPeerId);
			}

			// "Click the truck, click where to go" while its passengers are still on
			// their way: it goes when they are aboard (ServerCargo), in a squad of its own.
			if (ordered != OrderKind.Stop && unit.HasSeats && CountBoarders(unit) > 0)
			{
				unit.Departure = order;
				unit.HasDeparture = true;
				continue;
			}

			unit.Order = order;
			unit.HasDeparture = false;

			// Re-evaluate on the next tick rather than at the end of the current scan
			// interval: an order the units do not react to for a sixth of a second
			// reads as an order that was dropped. A new order is a new plan, too.
			unit.NextScanTick = 0;
			ResetPlan(unit);
			Suppression.Clear(ref unit.LastSeen);

			// An aircraft is in no squad: a dropship in a mixed order adds no strength to it
			// (docs/VEHICLES.md §5.6).
			if (unit.IsAircraft)
			{
				Squads.Leave(unit.UnitId);
				continue;
			}

			// A client chooses the list, so the same unit may be in it any number of
			// times. Recorded once, every unit the order reached fits the scratch: there
			// are never more of them alive than it holds.
			if (accepted < _orderedUnits.Length
				&& _orderedUnits.AsSpan(0, accepted).IndexOf(unit.UnitId) < 0)
			{
				_orderedUnits[accepted] = unit.UnitId;
				_orderedStrengths[accepted] = ForceRatio.Strength(UnitCatalog.CostOf(unit.DefinitionId),
					unit.HealthPercent / (float)byte.MaxValue);
				accepted++;
			}
		}

		// The units of one order are one squad, whoever gave it (docs/HTN_BOTS.md §4.3).
		// A stop is the absence of an order, so it only takes them out of theirs.
		if (ordered == OrderKind.Stop)
		{
			for (int i = 0; i < accepted; i++)
			{
				Squads.Leave(_orderedUnits[i]);
			}
		}
		else
		{
			Squads.Form(tick, senderPeerId, ordered, target, ordered == OrderKind.Attack ? targetOwnerId : OwnerId.None,
				_orderedUnits.AsSpan(0, accepted), _orderedStrengths.AsSpan(0, accepted));
		}
	}

	// ---- production requests ------------------------------------------------

	public void RequestBuild(int barracksIndex, byte definitionId)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientQueueUnit, barracksIndex, definitionId);
			net.Stats.RecordSent(6);
			return;
		}

		ApplyBuild(net?.LocalPeerId ?? 1, barracksIndex, definitionId);
	}

	public void RequestCancelBuild(int barracksIndex)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientCancelBuild, barracksIndex);
			net.Stats.RecordSent(5);
			return;
		}

		ApplyCancelBuild(net?.LocalPeerId ?? 1, barracksIndex);
	}

	public void RequestRally(int barracksIndex, Vector3 point)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientSetRally, barracksIndex, point);
			net.Stats.RecordSent(17);
			return;
		}

		ApplyRally(net?.LocalPeerId ?? 1, barracksIndex, point);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientQueueUnit(int barracksIndex, byte definitionId)
	{
		if (NetworkManager.Instance is { IsServer: true })
		{
			ApplyBuild(Multiplayer.GetRemoteSenderId(), barracksIndex, definitionId);
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientCancelBuild(int barracksIndex)
	{
		if (NetworkManager.Instance is { IsServer: true })
		{
			ApplyCancelBuild(Multiplayer.GetRemoteSenderId(), barracksIndex);
		}
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSetRally(int barracksIndex, Vector3 point)
	{
		if (NetworkManager.Instance is { IsServer: true })
		{
			ApplyRally(Multiplayer.GetRemoteSenderId(), barracksIndex, point);
		}
	}

	/// <summary>
	/// Returns true when the unit was actually charged for and queued. <paramref name="tag"/>
	/// names the production rule that asked, 0 for a click (docs/SQUADS.md §4.2).
	/// </summary>
	private bool ApplyBuild(int senderPeerId, int barracksIndex, byte definitionId, byte tag = 0)
	{
		Barracks barracks = ValidateBarracks(senderPeerId, barracksIndex);
		if (barracks == null || !UnitCatalog.TrySanitize(definitionId, out byte id))
		{
			RejectedOrders++;
			return false;
		}

		// A sniper or a heavy gunner comes out of the structure that trains it, never a
		// barracks (docs/NETCODE.md §10.8).
		UnitDefinition definition = UnitCatalog.Definition(id);
		ResourceLedger ledger = CombatManager.Instance?.Match.Strategist;
		if (definition == null || !definition.TrainedInBarracks || ledger == null)
		{
			RejectedOrders++;
			return false;
		}

		return barracks.Queue.TryEnqueue(id, definition.Cost, definition.BuildTicks, ledger, tag);
	}

	private void ApplyCancelBuild(int senderPeerId, int barracksIndex)
	{
		Barracks barracks = ValidateBarracks(senderPeerId, barracksIndex);
		barracks?.Queue.CancelLast(CombatManager.Instance?.Match.Strategist);
	}

	private void ApplyRally(int senderPeerId, int barracksIndex, Vector3 point)
	{
		Barracks barracks = ValidateBarracks(senderPeerId, barracksIndex);
		if (barracks != null)
		{
			barracks.RallyPoint = point;
		}
	}

	private Barracks ValidateBarracks(int senderPeerId, int index)
	{
		Team senderTeam = CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce;
		if (senderTeam != Team.Strategist)
		{
			return null;
		}

		Barracks barracks = BarracksAt(index);
		return barracks != null && barracks.Team == senderTeam ? barracks : null;
	}

	// ---- replication --------------------------------------------------------

	private void BroadcastUnitSnapshot(uint tick)
	{
		int peers = Multiplayer.HasMultiplayerPeer() ? Multiplayer.GetPeers().Length : 0;

		// A demo is the other consumer of this packet, and an authority recording one
		// may well have no peers at all — a round played on your own is the cheapest
		// way to record anything (docs/DEMOS.md §4.1). The snapshot is built when
		// either of the two wants it and skipped when neither does.
		DemoRecorder demo = PlayerManager.Instance?.Recorder;
		if (peers == 0 && demo == null)
		{
			return;
		}

		int count = 0;
		for (int i = 0; i < _ordered.Count && count < UnitSnapshotCodec.MaxUnits; i++)
		{
			Unit unit = _ordered[i];
			_snapshotScratch[count++] = new UnitSnapshot
			{
				UnitId = unit.UnitId,
				DefinitionId = unit.DefinitionId,
				Position = unit.GlobalPosition,
				Yaw = unit.Yaw,
				State = unit.State,
				Team = unit.Team,
				HealthPercent = unit.HealthPercent,

				// Never both dead and aboard (docs/VEHICLES.md §5.1).
				RidingIn = unit.IsAlive ? unit.RidingIn : (ushort)0,
				Phase = unit.Phase,
				CannotLand = unit.CannotLand,
				Posture = unit.Posture,
				TurretYaw = unit.TurretYaw,
			};
		}

		// Still one packet for everyone. M4 put the fog in front of the *player*
		// snapshot, which is where the asymmetry is: every unit on the field is the
		// strategist's, so filtering this per peer would hide nothing from the side
		// that owns them, and hiding units from the ground force at a 7.5 Hz sphere
		// test would make them blink in and out of an FPS at forty metres
		// (docs/NETCODE.md §6.2).
		byte[] payload = UnitSnapshotCodec.Encode(tick, _snapshotScratch.AsSpan(0, count));
		demo?.UnitSnapshot(tick, payload);

		if (peers == 0)
		{
			return;
		}

		Rpc(MethodName.ServerUnitSnapshot, payload);
		NetworkManager.Instance?.Stats.RecordSent(payload.Length * peers);
	}

	private void BroadcastBarracksState(uint tick)
	{
		int peers = Multiplayer.HasMultiplayerPeer() ? Multiplayer.GetPeers().Length : 0;
		if (peers == 0)
		{
			return;
		}

		for (int i = 0; i < _barracks.Count; i++)
		{
			BuildQueue queue = _barracks[i].Queue;
			Rpc(MethodName.ServerBarracksState, i, (byte)Mathf.Min(queue.Count, byte.MaxValue), queue.Head,
				(byte)Mathf.RoundToInt(queue.Progress(tick) * byte.MaxValue),
				BarracksStatus.EncodeDeploy(DeployNodeOf(_barracks[i])));
		}

		NetworkManager.Instance?.Stats.RecordSent(BarracksStateBytes * _barracks.Count * peers);
	}

	/// <summary>Server -> clients, unreliable, at <see cref="SimConfig.UnitSnapshotRate"/>.</summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
	private void ServerUnitSnapshot(byte[] payload)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net == null || !net.IsClient)
		{
			return;
		}

		net.Stats.RecordReceived(payload.Length);

		// Queued rather than applied here: this arrives on the idle frame and the
		// render clock it is sampled against only advances inside the physics step.
		_pendingSnapshots.Add(payload);
		if (_pendingSnapshots.Count > MaxPendingSnapshots)
		{
			_pendingSnapshots.RemoveAt(0);
		}
	}

	/// <summary>
	/// Server -> clients, reliable. Ids are sent as <c>int</c> rather than
	/// <c>ushort</c> because that is the width every other id on this wire already
	/// uses, and a roster message costs four bytes once per unit per life.
	/// </summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerSpawnUnit(int unitId, byte definitionId, byte team, Vector3 position)
	{
		if (NetworkManager.Instance is not { IsClient: true }
			|| unitId <= 0 || unitId > ushort.MaxValue
			|| _units.ContainsKey((ushort)unitId))
		{
			return;
		}

		CreateUnit((ushort)unitId, definitionId, position, (Team)team, simulated: false);
		_interpolators[(ushort)unitId] = new SnapshotInterpolator();
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerDespawnUnit(int unitId)
	{
		if (NetworkManager.Instance is { IsClient: true } && unitId > 0 && unitId <= ushort.MaxValue)
		{
			Despawn((ushort)unitId);
		}
	}

	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerBarracksState(int index, byte queued, byte head, byte progress, byte deploy)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net == null || !net.IsClient)
		{
			return;
		}

		net.Stats.RecordReceived(BarracksStateBytes);

		if (index < 0 || index >= _barracksStatus.Length)
		{
			return;
		}

		_barracksStatus[index] = new BarracksStatus
		{
			Queued = queued,
			Head = head,
			Progress = progress / (float)byte.MaxValue,
			Deploy = deploy,
		};
	}

	private void ApplyPendingSnapshots()
	{
		DemoRecorder demo = PlayerManager.Instance?.Recorder;

		for (int s = 0; s < _pendingSnapshots.Count; s++)
		{
			if (!UnitSnapshotCodec.TryDecode(_pendingSnapshots[s], _snapshotScratch, out uint tick, out int count))
			{
				continue;
			}

			// Recorded here rather than where it arrives, because this is where the
			// packet's own tick has been decoded and a demo's records are ordered by
			// the tick they are about (docs/DEMOS.md §4.2).
			demo?.UnitSnapshot(tick, _pendingSnapshots[s]);

			bool newest = TakeNewestUnitSnapshot(tick);
			for (int i = 0; i < count; i++)
			{
				ref UnitSnapshot snapshot = ref _snapshotScratch[i];
				Unit unit = Find(snapshot.UnitId);
				if (unit == null)
				{
					// The spawn message has not arrived yet; the next snapshot will do.
					continue;
				}

				if (newest)
				{
					unit.ApplyRemoteState(snapshot, tick);
				}

				if (_interpolators.TryGetValue(snapshot.UnitId, out SnapshotInterpolator interpolator))
				{
					PushRecord(interpolator, unit, snapshot, tick);
				}
			}

			if (newest)
			{
				CountAboard(count);
			}
		}

		_pendingSnapshots.Clear();
	}

	/// <summary>
	/// Applies one recorded unit snapshot during demo playback (docs/DEMOS.md §5.2),
	/// and returns false when the payload does not decode.
	///
	/// It differs from the live path in one way, and the difference is the reason
	/// this is a separate method rather than a flag on that one: a unit a demo has
	/// never mentioned is *created* here, and one missing from the newest snapshot
	/// is despawned. On the wire that would be wrong twice over — a unit is
	/// announced by its own reliable message, and a snapshot is an unreliable
	/// datagram that may simply not have arrived, so treating an absence as a death
	/// would kill the whole army on one dropped packet. A file drops nothing and
	/// reorders nothing, so here the snapshot is the roster.
	/// </summary>
	public bool ApplyRecordedSnapshot(ReadOnlySpan<byte> payload)
	{
		EnsureStarted(server: false);

		if (!UnitSnapshotCodec.TryDecode(payload, _snapshotScratch, out uint tick, out int count))
		{
			return false;
		}

		_recordedIds.Clear();

		for (int i = 0; i < count; i++)
		{
			ref UnitSnapshot snapshot = ref _snapshotScratch[i];
			_recordedIds.Add(snapshot.UnitId);

			Unit unit = Find(snapshot.UnitId);
			if (unit == null)
			{
				unit = CreateUnit(snapshot.UnitId, snapshot.DefinitionId, snapshot.Position, snapshot.Team,
					simulated: false);
				_interpolators[snapshot.UnitId] = new SnapshotInterpolator();
			}

			unit.ApplyRemoteState(snapshot, tick);
			PushRecord(_interpolators[snapshot.UnitId], unit, snapshot, tick);
		}

		for (int i = _ordered.Count - 1; i >= 0; i--)
		{
			ushort id = _ordered[i].UnitId;
			if (!_recordedIds.Contains(id))
			{
				Despawn(id);
			}
		}

		// In order and complete, so every record is the newest and the count is exact.
		CountAboard(count);
		return true;
	}

	/// <summary>
	/// Whether a unit snapshot about <paramref name="tick"/> is the newest this client
	/// has had, and if so takes it as the newest. A packet from much further back than
	/// any datagram is late is a new server's clock, and starts the count again.
	/// </summary>
	private bool TakeNewestUnitSnapshot(uint tick)
	{
		if (tick < _newestUnitSnapshotTick && _newestUnitSnapshotTick - tick <= UnitClockResetTicks)
		{
			return false;
		}

		_newestUnitSnapshotTick = tick;
		return true;
	}

	/// <summary>
	/// One record into a unit's interpolator. A passenger's has no heading — its yaw
	/// field named its vehicle — so it keeps the one it is drawn with. A turret's yaw
	/// rides in the pitch channel, which a unit has no other use for, unwrapped so that
	/// blending it straight turns the turret the short way (docs/UNIT_MODELS.md §4).
	/// </summary>
	private static void PushRecord(SnapshotInterpolator interpolator, Unit unit, in UnitSnapshot record, uint tick)
	{
		interpolator.Push(tick, record.Position, record.IsAboard ? unit.Yaw : record.Yaw,
			unit.UnwrapTurretYaw(record.TurretYaw));
	}

	/// <summary>
	/// Every vehicle's passengers, counted from the records in the snapshot just
	/// applied that name it (docs/VEHICLES.md §6.1). Client-side; the authority reads
	/// its holds.
	/// </summary>
	private void CountAboard(int count)
	{
		for (int i = 0; i < _ordered.Count; i++)
		{
			if (_ordered[i].HasSeats)
			{
				_ordered[i].SetRemoteAboard(0);
			}
		}

		for (int i = 0; i < count; i++)
		{
			ushort vehicle = _snapshotScratch[i].RidingIn;
			if (vehicle != 0 && Find(vehicle) is { HasSeats: true } carrier)
			{
				carrier.SetRemoteAboard(carrier.AboardCount + 1);
			}
		}
	}

	/// <summary>
	/// The roster a joining peer needs before any snapshot means anything, plus the
	/// state of every barracks.
	/// </summary>
	private void OnPeerJoined(int peerId)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			RpcId(peerId, MethodName.ServerSpawnUnit, (int)unit.UnitId, unit.DefinitionId, (byte)unit.Team,
				unit.GlobalPosition);
		}

		for (int i = 0; i < _barracks.Count; i++)
		{
			BuildQueue queue = _barracks[i].Queue;
			RpcId(peerId, MethodName.ServerBarracksState, i, (byte)Mathf.Min(queue.Count, byte.MaxValue),
				queue.Head, (byte)0, BarracksStatus.EncodeDeploy(DeployNodeOf(_barracks[i])));
		}

		SendStructuresTo(peerId);
	}

	// ---- roster -------------------------------------------------------------

	private Unit CreateUnit(ushort id, byte definitionId, Vector3 position, Team team, bool simulated)
	{
		var unit = new Unit
		{
			Name = $"Unit_{id}",
			UnitId = id,
			DefinitionId = definitionId,
			Definition = UnitCatalog.Definition(definitionId),
			Team = team,
			IsSimulated = simulated,
			Position = position,
		};

		// What the side's new units start with (docs/TACTICS.md §5.9): on the authority
		// the state, on a client the last the strategist's state message said. Its load
		// is the paced one under the switch (docs/ENGAGEMENT.md §4.4), set before it
		// enters the tree, where it is filled.
		if (team == Team.Strategist)
		{
			if (simulated)
			{
				EnsureAutonomy();
				EnsurePacing();
				ResolveAi();
			}

			unit.Autonomy = AutonomyDefault;
			unit.PacedLoad = simulated ? PacesFire : _pacedLoadsHeard;
		}

		_unitsRoot.AddChild(unit);
		_units[id] = unit;
		_ordered.Add(unit);

		// A client's copy is nothing until a record says what it is: the spawn message
		// says nothing of whether it is riding in a vehicle (docs/VEHICLES.md §6.2).
		if (!simulated)
		{
			unit.HideUntilFirstRecord();
		}

		return unit;
	}

	private void Despawn(ushort unitId)
	{
		if (!_units.Remove(unitId, out Unit unit))
		{
			return;
		}

		_ordered.Remove(unit);
		_interpolators.Remove(unitId);
		ResetPlan(unit);
		Squads.Leave(unitId);
		Roster.Leave(unitId);
		if (unit.IsSimulated)
		{
			ReleaseCargo(unit);
		}

		unit.QueueFree();
	}

	/// <summary>
	/// Server-side, for a unit being freed: a rider leaves its vehicle's hold, and a
	/// vehicle frees nobody with itself (docs/VEHICLES.md §5.5). A corpse is reaped two
	/// seconds after its riders were taken out of the wreck and a round's field is
	/// emptied after every hold is, so a vehicle with anybody aboard here is a bug: it
	/// is logged and its riders are left on their feet where it was — never put
	/// anywhere, never announced.
	/// </summary>
	private void ReleaseCargo(Unit unit)
	{
		if (unit.IsRiding)
		{
			Find(unit.RidingIn)?.Cargo?.Remove(unit.UnitId);
			unit.RidingIn = 0;
		}

		if (unit.Cargo is not { IsEmpty: false } hold)
		{
			return;
		}

		GD.PushError($"[rts] {UnitCatalog.NameOf(unit.DefinitionId)} {unit.UnitId} freed with {hold.Count} aboard");
		for (int i = 0; i < hold.Count; i++)
		{
			if (Find(hold[i]) is { } rider)
			{
				rider.RidingIn = 0;
				rider.ApplyPresentation();
			}
		}

		hold.Clear();
	}

	/// <summary>Clears the field. Called between rounds, on the server.</summary>
	public void ClearUnits()
	{
		// Every hold and every wreck first, so no despawn below frees anybody aboard
		// and no wreck is resolved against a field that is gone.
		CombatManager.Instance?.ClearWrecks();
		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			unit.Cargo?.Clear();
			unit.RidingIn = 0;
			unit.HasDeparture = false;
		}

		for (int i = _ordered.Count - 1; i >= 0; i--)
		{
			ushort id = _ordered[i].UnitId;
			Despawn(id);
			if (Multiplayer.HasMultiplayerPeer() && Multiplayer.GetPeers().Length > 0)
			{
				Rpc(MethodName.ServerDespawnUnit, (int)id);
			}
		}

		for (int i = 0; i < _barracks.Count; i++)
		{
			_barracks[i].Queue.Clear();
		}

		Defenses.Reset();
		ClearStructures();
		Squads.Clear();

		UnitsProduced = 0;
		UnitsDeployedForward = 0;
		UnitsLost = 0;
		HealthResupplied = 0f;
		UnitsResupplied = 0;
		RoundsResupplied = 0;
		UnitsOutOfRounds = 0;
		_supplyCount = 0;
		ResetFire();
		ResetGrenades();
		ResetOperatives();
		ResetAutonomy();
		ResetProduction();
		ResetRoster();
		ResetAmmo();
		ResetDrills();
		ResetPacing();
	}

	/// <summary>
	/// The barracks come from the map, as nodes in the <c>barracks</c> group,
	/// sorted by name: an order every peer derives from the same scene, because the
	/// index is what an order names on the wire.
	/// </summary>
	private void CollectBarracks()
	{
		foreach (Node node in GetTree().GetNodesInGroup(Barracks.Group))
		{
			if (node is Barracks barracks)
			{
				_barracks.Add(barracks);
			}
		}

		_barracks.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

		// Capped exactly as the resource nodes are: the index is what an order names
		// on the wire, and it is the width of the barracks block in a strategist's
		// observation (docs/AGENT_API.md §6.2).
		if (_barracks.Count > SimConfig.MaxBarracks)
		{
			GD.PushWarning($"[rts] {_barracks.Count} barracks; only the first {SimConfig.MaxBarracks}"
				+ " are addressable on the wire");
			_barracks.RemoveRange(SimConfig.MaxBarracks, _barracks.Count - SimConfig.MaxBarracks);
		}

		_barracksStatus = new BarracksStatus[_barracks.Count];

		if (_barracks.Count == 0)
		{
			GD.PushWarning($"[rts] no nodes in group '{Barracks.Group}'; the strategist has nothing to build from");
		}
	}

	/// <summary>
	/// What a client knows about a barracks. On a server this is read straight from
	/// the queue instead, so the HUD has one shape either way.
	/// </summary>
	public BarracksStatus StatusOf(int index, uint tick)
	{
		Barracks barracks = BarracksAt(index);
		if (barracks != null && NetworkManager.Instance is { IsServer: true })
		{
			return new BarracksStatus
			{
				Queued = (byte)Mathf.Min(barracks.Queue.Count, byte.MaxValue),
				Head = barracks.Queue.Head,
				Progress = barracks.Queue.Progress(tick),
				Deploy = BarracksStatus.EncodeDeploy(DeployNodeOf(barracks)),
			};
		}

		return index >= 0 && index < _barracksStatus.Length ? _barracksStatus[index] : default;
	}

	// ---- navigation ---------------------------------------------------------

	/// <summary>
	/// Bakes the map's navigation mesh, once, on the server.
	///
	/// Baked at runtime rather than shipped in the scene because the greybox map is
	/// edited constantly and a stale baked mesh is a bug that looks like a pathing
	/// bug. It is synchronous on purpose: this runs on the first server tick, before
	/// anyone has connected, and a unit that spawns into a half-baked map paths
	/// through a wall.
	/// </summary>
	private void BakeNavigation()
	{
		NavigationRegion3D region = null;
		foreach (Node node in GetTree().GetNodesInGroup(NavigationGroup))
		{
			if (node is NavigationRegion3D found)
			{
				region = found;
				break;
			}
		}

		if (region?.NavigationMesh is not NavigationMesh mesh)
		{
			GD.PushWarning($"[rts] no NavigationRegion3D in group '{NavigationGroup}';"
				+ " units will steer straight at their destination");
			return;
		}

		// Kept, so that a structure finished or knocked down later can have the mesh
		// re-baked around it (ServerNavigation).
		_navigationRegion = region;

		bool dataMap = Gdpyr.Level.LevelRoot.Current is { Document: not null };
		Gdpyr.Level.LevelRoot level = Gdpyr.Level.LevelRoot.Current;
		ConfigureBake(mesh, dataMap, dataMap && level.HasWater ? level.BakeFloorMeters : float.NegativeInfinity,
			Gdpyr.Level.LevelRoot.FieldHalfMeters);
		if (dataMap)
		{
			GD.Print($"[rts] baking a data map: slope {mesh.AgentMaxSlope:0}°, "
				+ (level.HasWater ? $"floor {level.BakeFloorMeters:0.00} m, 1 m under the water" : "no water over the ground"));
		}

		region.BakeNavigationMesh(onThread: false);

		NavigationReady = mesh.GetVertices().Length > 0;
		GD.Print(NavigationReady
			? $"[rts] navigation baked: {mesh.GetVertices().Length} vertices"
			: "[rts] navigation bake produced no geometry; units will steer straight at their destination");
	}

	/// <summary>
	/// The bake's settings (docs/LEVEL_EDITOR.md §7.3): the rifleman's, from colliders in group
	/// <c>navmesh</c>; on a data map walkable to 40° (LE-D23), and with water a floor at
	/// <paramref name="floor"/> (LE-D8; negative infinity for none) under a box to the field's
	/// edge, <paramref name="fieldHalfMeters"/> from its middle. What a round bakes with, and
	/// the map editor's deep check (LE5), which must bake the same mesh.
	/// </summary>
	public static void ConfigureBake(NavigationMesh mesh, bool dataMap, float floor,
		float fieldHalfMeters = Gdpyr.Sim.Level.MapLimits.FieldHalfMeters)
	{
		UnitDefinition infantry = UnitCatalog.Definition(UnitCatalog.Infantry);

		// Baked for the rifleman, and used by all three of M5's tiers. Godot bakes one
		// mesh per region and an agent radius is baked in, so a tank at 1.6 m will path
		// through gaps it does not fit through and shove itself out of them. The
		// alternative is a second region and a second bake per tier, which is a real
		// cost for a greybox whose map is mostly open ground — so this is a deliberate
		// cut, and the thing to fix first if vehicles start wedging in doorways
		// (docs/IMPLEMENTATION_PLAN.md §M5).
		//
		// Set here rather than in the scene so the numbers are compile-checked and so
		// they track the unit they exist for.
		//
		// The two cell sizes divide the infantry's radius, height and climb exactly
		// (0.4/0.2, 1.8/0.1, 0.5/0.1). Anything else is ceiled to whole voxels and the
		// engine warns about the precision it lost doing it. They must also match
		// `navigation/3d/default_cell_*` in project.godot, or the map rasterizes the
		// baked mesh's edges at a different resolution from the one it was baked at.
		mesh.CellSize = 0.2f;
		mesh.CellHeight = 0.1f;
		mesh.AgentRadius = infantry?.RadiusMeters ?? 0.4f;
		mesh.AgentHeight = infantry?.HeightMeters ?? 1.8f;
		mesh.AgentMaxClimb = 0.5f;
		mesh.AgentMaxSlope = 45f;

		// A data map (docs/LEVEL_EDITOR.md §7.3): walkable is 40°, which a body and a unit
		// walk with 2° to spare, where the engine's 45° kept faces they stall on (LE-D23);
		// and with water, the bake's box has its floor 1 m under it, so units do not path
		// where the bed is deeper than that (LE-D8). A scene map is baked as it always was.
		if (dataMap)
		{
			mesh.AgentMaxSlope = Gdpyr.Sim.Level.MapLimits.WalkableSlopeDegrees;
			if (float.IsFinite(floor))
			{
				float half = fieldHalfMeters + 1f;
				float ceiling = Gdpyr.Sim.Level.MapLimits.MaxHeightMeters + BakeHeadroomMeters;
				mesh.FilterBakingAabb = new Aabb(new Vector3(-half, floor, -half),
					new Vector3(2f * half, ceiling - floor, 2f * half));
			}
		}

		// Colliders only, not meshes. A mesh source would make the bake read geometry
		// back off the GPU, which the engine warns about and which a headless server
		// exported with Strip Visuals does not have in the first place
		// (docs/DEPLOYMENT.md §2). Everything a unit can walk on or into is a collider.
		mesh.GeometryParsedGeometryType = NavigationMesh.ParsedGeometryType.StaticColliders;
		mesh.GeometryCollisionMask = CollisionLayers.World;
		mesh.GeometrySourceGeometryMode = NavigationMesh.SourceGeometryMode.GroupsWithChildren;
		mesh.GeometrySourceGroupName = "navmesh";
	}

	/// <summary>
	/// Whether a unit at <paramref name="from"/> sees <paramref name="to"/>: no world collider
	/// between, and no smoke (docs/OUTPOST.md §4.3) — a cloud is asked only once the ray says
	/// the line is clear, which on the field is the rarer answer.
	/// </summary>
	private bool HasLineOfSight(Vector3 from, Vector3 to)
	{
		PhysicsDirectSpaceState3D space = GetTree()?.Root?.World3D?.DirectSpaceState;
		if (space == null)
		{
			return true;
		}

		var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.World);
		return space.IntersectRay(query).Count == 0 && CombatManager.Instance?.Smoke.Blocks(from, to) != true;
	}
}
