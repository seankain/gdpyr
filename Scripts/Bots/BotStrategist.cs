using System;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Bots;

/// <summary>
/// One computer strategist (docs/IMPLEMENTATION_PLAN.md §M3.5).
///
/// It holds a strategist slot like a person does — the same peer id, the same
/// entry in <see cref="TeamService"/>, the same cap of two — and plays through the
/// same two server-side requests a human client's RPCs land in: queue a unit, and
/// order units about (docs/NETCODE.md §6.3). Nothing here is privileged; an order
/// it gives goes through the identical ownership checks, so a bug that would let a
/// bot command somebody else's units is a bug that would let a client do it too.
///
/// Its intelligence is its units' intelligence: the only way it learns where the
/// ground force is, is that one of its own riflemen can see somebody. Until M4
/// that was read off <see cref="Unit.TargetOwnerId"/>, which is what a unit has
/// *acquired* and therefore a little narrower than what the side can see; it now
/// reads the same <see cref="VisibilityService"/> the human strategist's snapshot
/// is filtered through, so the two are behind one fog and not two
/// (docs/NETCODE.md §6.2, §9).
/// </summary>
public sealed class BotStrategist
{
	/// <summary>Ticks between sweeping the next spawn area when nothing has been seen.</summary>
	private const int SweepIntervalTicks = SimConfig.TickRate * 25;

	private readonly int _peerId;
	private readonly StrategistTraits _traits;

	/// <summary>Order batches, pre-sized: the plan forbids per-tick allocation on the unit path.</summary>
	private readonly int[] _assault = new int[SimConfig.MaxUnits];
	private readonly int[] _garrison = new int[SimConfig.MaxUnits];

	/// <summary>The army it already has, by tier, and what each tier costs. Rebuilt per decision.</summary>
	private readonly int[] _census = new int[SimConfig.MaxUnitDefinitions];
	private readonly int[] _costs = new int[SimConfig.MaxUnitDefinitions];

	/// <summary>Builders with nothing to build, gathered per decision.</summary>
	private readonly int[] _idleBuilders = new int[SimConfig.MaxUnits];

	/// <summary>Its units on the field, and on structures' training queues, by doctrine. Rebuilt per decision (T7).</summary>
	private readonly int[] _byDoctrine = new int[(int)UnitDoctrine.Marksman + 1];
	private readonly int[] _queuedByDoctrine = new int[(int)UnitDoctrine.Marksman + 1];

	/// <summary>The places it means to fortify, and which resource node each one is.</summary>
	private readonly FortificationSite[] _sites = new FortificationSite[SimConfig.MaxResourceNodes];
	private readonly int[] _siteNodes = new int[SimConfig.MaxResourceNodes];

	/// <summary>
	/// Per node and structure, the tick a refused placement may be tried again on.
	/// A site the server refuses — a wall in the way, ground a builder cannot reach —
	/// would otherwise be asked for twice a second for the rest of the round.
	/// </summary>
	private readonly uint[] _retryTick = new uint[SimConfig.MaxResourceNodes * StructureKinds.Count];

	/// <summary>How long a refused placement is left alone before it is tried again.</summary>
	private const int PlacementRetryTicks = SimConfig.TickRate * 30;

	/// <summary>Per commander squad and wall, the tick a refused dig-in placement may be tried again on (docs/COVER.md §7).</summary>
	private readonly uint[] _digInRetry;

	/// <summary>Spots behind cover a dig-in counts, reused every decision.</summary>
	private readonly CoverSpot[] _digInSpots = new CoverSpot[SimConfig.MaxUnits];

	/// <summary>
	/// Points held back from the queue this decision for a structure a builder is
	/// waiting to put up (<see cref="StrategistBrain.StructureSavings"/>). Set by
	/// <see cref="Fortify"/>, which runs first, and read by <see cref="Build"/>.
	/// </summary>
	private int _savings;

	private uint _nextDecisionTick;

	/// <summary>
	/// The commander under <c>--bot-ai htn</c> (docs/HTN_BOTS.md §5.3), and the side's
	/// picture of the map it decides over; both null for legacy, which leaves every
	/// legacy line as it was.
	/// </summary>
	private readonly Commander _commander;
	private readonly ZoneBoard _zones;

	// The commander's inputs and the order batches, reused every decision.
	private readonly CommandUnit[] _commandUnits = new CommandUnit[SimConfig.MaxUnits];
	private readonly ushort[] _squadMembers = new ushort[SimConfig.MaxUnits];
	private readonly int[] _batch = new int[SimConfig.MaxUnits];
	private readonly bool[] _boardSquads = new bool[SquadBoard.DefaultSquads];

	/// <summary>The goal each squad slot was last announced on the agent event stream with (<c>squad_task</c>).</summary>
	private readonly CommandGoal[] _announced;

	/// <summary>The zone the commander wants fortified first, as a node index; -1 for none.</summary>
	private int _priorityNode = -1;

	/// <summary>The round the commander's knowledge is from, by its start tick.</summary>
	private uint _roundStart;

	private readonly int _claimTicks;

	public BotStrategist(int peerId, in StrategistTraits traits, CommanderPlanning planning = null)
	{
		_peerId = peerId;
		_traits = traits;

		if (planning != null)
		{
			_commander = new Commander(planning, ThreatWeightsFor());
			_announced = new CommandGoal[_commander.Capacity];
			_digInRetry = new uint[_commander.Capacity * DigIn.MaxWallsPerAnchor];
			_zones = new ZoneBoard();
			_claimTicks = planning.Traits.ClaimTicks;
		}
	}

	public int PeerId => _peerId;

	/// <summary>True when this strategist decides with the commander HTN (docs/HTN_BOTS.md §5.3).</summary>
	public bool Plans => _commander != null;

	/// <summary>The commander, for the debug HUD; null under legacy.</summary>
	public Commander Commander => _commander;

	/// <summary>The zones its last decision was made over, for the spectator's debugger; null under legacy.</summary>
	public ZoneBoard Zones => _zones;

	/// <summary>Units it has ordered forward at the last decision. For the debug HUD.</summary>
	public int AssaultCount { get; private set; }

	/// <summary>Units it is keeping at home. For the debug HUD.</summary>
	public int GarrisonCount { get; private set; }

	/// <summary>
	/// One decision, at most every <see cref="StrategistTraits.DecisionIntervalTicks"/>.
	/// Called every server tick by <see cref="BotDirector"/>, which does not itself
	/// know how often a strategist should think.
	/// </summary>
	public void ServerTick(uint tick)
	{
		if (tick < _nextDecisionTick)
		{
			return;
		}

		// Staggered off the peer id so two strategists do not decide on the same tick.
		_nextDecisionTick = tick + (uint)_traits.DecisionIntervalTicks
			+ (uint)(_peerId % _traits.DecisionIntervalTicks);

		CombatManager combat = CombatManager.Instance;
		UnitManager units = UnitManager.Instance;
		if (combat == null || units == null || combat.TeamOf(_peerId) != Team.Strategist)
		{
			return;
		}

		// Nothing is worth spending or ordering between rounds: the field is cleared
		// and the queues emptied when the next one starts (UnitManager.ClearUnits).
		if (combat.Match.Phase == RoundPhase.Ended)
		{
			_commander?.Clear();
			if (_announced != null)
			{
				Array.Clear(_announced);
			}

			return;
		}

		if (_commander != null)
		{
			// A new round, whether or not a decision saw the last one end — an agent's
			// reset starts the next at once. What the side saw last round it has not seen
			// in this one: every zone is unseen again, as on a fresh server, and Recon
			// reads that (docs/HTN_BOTS.md §5.3).
			if (combat.Match.StartTick != _roundStart)
			{
				_roundStart = combat.Match.StartTick;
				_commander.Clear();
				_zones.Clear();
				_musterNode = -1;
				Array.Clear(_announced);
			}

			// The commander decides first, so the node it wants fortified is this
			// decision's; the orders go out after the points are spent, as legacy's do.
			Decide(tick, combat, units);
			Fortify(tick, combat, units);
			QueueSupply(combat, units);
			Train(combat, units);
			Build(combat, units);
			ApplyIntents(tick, units);
			return;
		}

		// Fortify first: it decides whether this decision's points are the army's or
		// a waiting builder's.
		Fortify(tick, combat, units);
		Build(combat, units);
		Command(tick, combat, units);
	}

	// ---- commander (--bot-ai htn, docs/HTN_BOTS.md §5.3) -------------------

	/// <summary>The resource node production is deployed at (docs/CONTROL_POINTS.md §3), or -1 for the door.</summary>
	private int _musterNode = -1;

	/// <summary>Per barracks, the rally point this strategist last put there; what tells its own from somebody else's.</summary>
	private readonly Vector3[] _rallySet = new Vector3[SimConfig.MaxBarracks];

	/// <summary>The resource node the computer strategist's production comes out at, or -1. For the debug HUD.</summary>
	public int MusterNode => _musterNode;

	/// <summary>
	/// Puts each of its barracks' rally points on the muster node, or back on the
	/// barracks' own ground when there is none: the rally point is what forward
	/// deployment reads (<see cref="ForwardDeploy"/>). A rally point somebody else moved —
	/// a person sharing the chair — is theirs and is left alone until they put it back
	/// home.
	/// </summary>
	private void Deploy(CombatManager combat, UnitManager units)
	{
		ResourceNode node = _musterNode >= 0 ? combat.Economy?.NodeAt(_musterNode) : null;
		for (int i = 0; i < units.BarracksCount && i < _rallySet.Length; i++)
		{
			Barracks barracks = units.BarracksAt(i);
			if (barracks == null || barracks.Team != Team.Strategist)
			{
				continue;
			}

			bool ours = barracks.RallyPoint == barracks.HomePoint || barracks.RallyPoint == _rallySet[i];
			Vector3 rally = node?.GlobalPosition ?? barracks.HomePoint;
			if (!ours || barracks.RallyPoint == rally)
			{
				continue;
			}

			units.ServerSetRally(_peerId, i, rally);
			_rallySet[i] = rally;
		}
	}

	/// <summary>
	/// What a remembered contact is worth to the commander's estimates: its cost. The
	/// strategist's side only ever remembers ground-force players (§4.3), each worth
	/// two riflemen — a person aims, takes cover and picks up a launcher.
	/// </summary>
	private static ThreatWeights ThreatWeightsFor()
	{
		float rifleman = UnitCatalog.IsLoaded ? UnitCatalog.CostOf(UnitCatalog.Infantry) : 50f;
		float tank = UnitCatalog.IsLoaded ? UnitCatalog.CostOf(UnitCatalog.Tank) : 400f;
		return new ThreatWeights(infantry: rifleman, armour: tank, armedStructure: tank, player: 2f * rifleman,
			unansweredArmourScale: 1f);
	}

	/// <summary>
	/// The side's zone board rebuilt from what it may know (§4.3), its fighting units
	/// counted, and one commander decision over them.
	/// </summary>
	private void Decide(uint tick, CombatManager combat, UnitManager units)
	{
		ContactMemory contacts = combat.Visibility?.Contacts;
		FillZones(tick, combat, units, contacts);

		int count = 0;
		for (int i = 0; i < units.SlotCount && count < _commandUnits.Length; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit == null || IsOutOfCommand(unit) || unit.Team != Team.Strategist
				|| UnitCatalog.CanConstruct(unit.DefinitionId))
			{
				continue;
			}

			int cost = UnitCatalog.CostOf(unit.DefinitionId);
			UnitDoctrine doctrine = UnitCatalog.TraitsFor(unit.DefinitionId).Doctrine;
			_commandUnits[count++] = new CommandUnit
			{
				Id = unit.UnitId,
				Position = unit.GlobalPosition,
				Strength = ForceRatio.Strength(cost, unit.Health / (unit.Definition?.MaxHealth ?? 100f),
					units.PacesFire && unit.IsDry),
				FullStrength = cost,
				Armour = unit.DefinitionId == UnitCatalog.Tank,
				Scout = unit.DefinitionId == UnitCatalog.Technical,
				Supply = UnitCatalog.IsSupply(unit.DefinitionId),
				Gunner = doctrine == UnitDoctrine.Gunner,
				Marksman = doctrine == UnitDoctrine.Marksman,
				Engaging = unit.State == UnitStateId.Engaging,
				Claimed = IsClaimed(unit, tick),
			};
		}

		PlayerManager players = PlayerManager.Instance;
		Vector3 threat = players?.SpawnCentroid ?? Vector3.Zero;
		var world = new CommanderWorld
		{
			Tick = tick,
			Home = Home(units, threat, hasObjective: true),
			Threat = threat,
		};

		// Forward deployment (docs/CONTROL_POINTS.md §3): chosen on what the last decision
		// left the garrison as, and in place before this one, so that the squads it leaves
		// with nothing to do wait where the units joining them will come out.
		int muster = _commander.ChooseMuster(world, _zones, contacts, _musterNode);
		_musterNode = muster >= 0 ? _zones.At(muster).Index : -1;
		if (muster >= 0)
		{
			world.Muster = _zones.At(muster).Position;
			world.HasMuster = true;
		}

		// TODO(control points 1, docs/CONTROL_POINTS.md §6): keep tanks back from the ground
		// force while it has a drone ready (combat.Drones.CanLaunch): a tank's one defence is distance.
		// Fire teams on separate axes (docs/ENGAGEMENT.md §4.5, E5): paced, and the side's
		// units under micro-autonomy, whose staging posts and spacing the teams rely on.
		_commander.Teams = units.PacesFire && units.AutonomyDefault == MicroAutonomy.On;
		_commander.Reachable ??= Reachable;
		_commander.Decide(world, _commandUnits.AsSpan(0, count), _zones, contacts);
		Deploy(combat, units);

		int buyTime = _commander.BuyTimeZone;
		Zone zone = _zones.At(buyTime);
		_priorityNode = buyTime >= 0 && zone.Kind == ZoneKind.ResourceNode ? zone.Index : -1;

		int garrison = _commander.SquadAt(Commander.GarrisonSlot).Members;
		GarrisonCount = garrison;
		AssaultCount = 0;
		for (int s = 0; s < _commander.Capacity; s++)
		{
			AssaultCount += s == Commander.GarrisonSlot ? 0 : _commander.SquadAt(s).Members;
		}
	}

	/// <summary>
	/// The nearest point on the navigation mesh to a team's staging point (E5): an arc round a
	/// target can end off the mesh, where its units would stop short and never count as
	/// assembled. The point itself when there is no mesh.
	/// </summary>
	private static Vector3 Reachable(Vector3 point)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null || !units.IsInsideTree())
		{
			return point;
		}

		Vector3 walkable = NavigationServer3D.MapGetClosestPoint(units.GetTree().Root.World3D.NavigationMap, point);
		return walkable == Vector3.Zero ? point : walkable;
	}

	/// <summary>
	/// Whether a unit is part of somebody's transport (docs/VEHICLES.md §9.1): dead, a
	/// rider, a unit walking to get in, or a vehicle with anybody aboard or on the way.
	/// None of them is the computer strategist's to order, from the click on and not
	/// through <see cref="IsClaimed"/> — a policy's seat is a bot peer whose fallback
	/// commander would otherwise recruit its loaded technical, technicals first. Nothing
	/// is lost: no computer strategist loads anything (V-D9), and a vehicle whose loader
	/// has gone unloads by itself. Emptied, a vehicle is an ordinary unit again.
	/// </summary>
	private static bool IsInTransport(Unit unit) =>
		!unit.IsOnField || unit.Order.Kind == OrderKind.Embark
		|| (unit.HasSeats && (!unit.Cargo.IsEmpty || unit.BoardersWalking > 0));

	/// <summary>
	/// Whether a unit is outside the computer strategist's command altogether: part of a
	/// transport (<see cref="IsInTransport"/>), or an aircraft (docs/VEHICLES.md §9.1). An
	/// aircraft has no role, is never in the garrison, and a landed, unarmed dropship at
	/// the rally point would add its price to the barracks zone's friendly strength,
	/// which is where the commander sends squads to fall back. No computer strategist
	/// buys one; a person's or a policy's is theirs alone.
	/// </summary>
	private static bool IsOutOfCommand(Unit unit) => IsInTransport(unit) || unit.IsAircraft;

	/// <summary>
	/// Whether somebody else has the say over a unit (docs/HTN_BOTS.md §8, D1): a
	/// person, or a seat an external policy drives, that ordered it in the last 30 s;
	/// or another computer strategist, for as long as it is one — two bots sharing
	/// an army each keep the units they ordered rather than re-ordering each other's
	/// on every decision.
	/// </summary>
	private bool IsClaimed(Unit unit, uint tick)
	{
		int issuer = unit.OrderIssuer;
		if (issuer == 0 || issuer == _peerId)
		{
			return false;
		}

		bool bot = (PlayerManager.Instance?.Bots?.IsBot(issuer) ?? false)
			&& !(Gdpyr.Agent.AgentServer.Instance?.IsAttached(issuer) ?? false);
		return bot || tick - unit.OrderTick < (uint)_claimTicks;
	}

	/// <summary>
	/// Lays the board out once per map — every resource node, every barracks, every
	/// ground spawn — and rebuilds what the side knows of each: who holds it, its own
	/// strength there, the enemy's from memory, and whether a sensor covers it now
	/// (range only, as <see cref="VisibilityService.Covers"/> is; no ray).
	/// </summary>
	private void FillZones(uint tick, CombatManager combat, UnitManager units, ContactMemory contacts)
	{
		EconomyService economy = combat.Economy;
		PlayerManager players = PlayerManager.Instance;
		int nodes = economy?.NodeCount ?? 0;
		int spawns = players?.SpawnPointCount ?? 0;

		bool same = _zones.Count == nodes + units.BarracksCount + spawns;
		for (int z = 0; same && z < _zones.Count; z++)
		{
			Zone zone = _zones.At(z);
			same = zone.Position == ZonePosition(zone.Kind, zone.Index, economy, units, players);
		}

		if (!same)
		{
			_zones.Clear();
			for (int i = 0; i < nodes; i++)
			{
				ResourceNode node = economy.NodeAt(i);
				_zones.Add(ZoneKind.ResourceNode, i, node?.GlobalPosition ?? Vector3.Zero, node?.CaptureRadiusMeters ?? 0f);
			}

			for (int i = 0; i < units.BarracksCount; i++)
			{
				Barracks barracks = units.BarracksAt(i);
				_zones.Add(ZoneKind.Barracks, i, barracks?.HomePoint ?? Vector3.Zero, BarracksZoneMeters);
			}

			for (int i = 0; i < spawns; i++)
			{
				_zones.Add(ZoneKind.GroundSpawn, i, players.SpawnPositionAt(i), SpawnZoneMeters);
			}
		}

		for (int z = 0; z < _zones.Count; z++)
		{
			Zone zone = _zones.At(z);
			switch (zone.Kind)
			{
				case ZoneKind.ResourceNode:
					ResourceNode node = economy.NodeAt(zone.Index);
					_zones.SetHolder(z, node?.Capture.Owner ?? NodeHolder.Neutral, node?.Capture.Contested ?? false);
					break;

				case ZoneKind.Barracks:
					Barracks barracks = units.BarracksAt(zone.Index);
					_zones.SetHolder(z, barracks?.Team == Team.Strategist ? NodeHolder.Strategist : NodeHolder.GroundForce,
						contested: false);
					break;

				default:
					_zones.SetHolder(z, NodeHolder.GroundForce, contested: false);
					break;
			}

			if (combat.Visibility?.Covers(zone.Position) == true)
			{
				_zones.MarkObserved(z, tick);
			}
		}

		_zones.BeginCensus();
		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit != null && !IsOutOfCommand(unit) && unit.Team == Team.Strategist)
			{
				_zones.AddFriendly(unit.GlobalPosition, ForceRatio.Strength(UnitCatalog.CostOf(unit.DefinitionId),
					unit.Health / (unit.Definition?.MaxHealth ?? 100f), units.PacesFire && unit.IsDry));
			}
		}

		_zones.AddEnemies(contacts, tick, ThreatWeightsFor(), explosives: 0);
	}

	/// <summary>How far round a barracks' home point the barracks zone reaches: where its garrison stands.</summary>
	private const float BarracksZoneMeters = 20f;

	/// <summary>How far round a ground spawn point its zone reaches.</summary>
	private const float SpawnZoneMeters = 20f;

	private static Vector3 ZonePosition(ZoneKind kind, int index, EconomyService economy, UnitManager units,
		PlayerManager players) => kind switch
	{
		ZoneKind.ResourceNode => economy?.NodeAt(index)?.GlobalPosition ?? Vector3.Zero,
		ZoneKind.Barracks => units.BarracksAt(index)?.HomePoint ?? Vector3.Zero,
		_ => players?.SpawnPositionAt(index) ?? Vector3.Zero,
	};

	/// <summary>
	/// Puts each squad's members under the order its running task asked for — only
	/// the ones not already under it, as legacy's <see cref="StrategistBrain.NeedsOrder"/>
	/// decides, one batch a squad — and writes what the order alone does not say onto
	/// the <see cref="SquadBoard"/> their units read: the mission, and the phase with
	/// its staging point (§4.3, §5.2). A squad whose goal changed is announced on
	/// the agent event stream (docs/AGENT_API.md §8, <c>squad_task</c>), a disbanded
	/// one as goal 0.
	/// </summary>
	/// <summary>
	/// A squad sent back to fill up (docs/ENGAGEMENT.md §4.4, <c>squad_refill</c>): its members
	/// on the field, how many are dry, and its strength over its strength at formation.
	/// </summary>
	private void EmitRefill(uint tick, UnitManager units, int s)
	{
		int members = _commander.MembersOf(s, _squadMembers);
		int onField = 0;
		int dry = 0;
		for (int m = 0; m < members; m++)
		{
			if (units.Find(_squadMembers[m]) is { IsOnField: true } unit)
			{
				onField++;
				dry += unit.IsDry ? 1 : 0;
			}
		}

		CommandSquad squad = _commander.SquadAt(s);
		float share = squad.StrengthAtFormation > 0f ? squad.Strength / squad.StrengthAtFormation : 0f;
		AgentEventBus.Emit(AgentEventKind.SquadRefill, tick, _peerId, s, onField, dry, share);
	}

	private void ApplyIntents(uint tick, UnitManager units)
	{
		SquadBoard board = units.Squads;
		for (int s = 0; s < _commander.Capacity; s++)
		{
			CommandIntent intent = _commander.IntentOf(s);
			if (intent.Goal != _announced[s])
			{
				_announced[s] = intent.Goal;
				AgentEventBus.Emit(AgentEventKind.SquadTask, tick, _peerId, s, (int)intent.Goal, intent.Point.X,
					intent.Point.Z);
				if (intent.Goal == CommandGoal.Refill)
				{
					EmitRefill(tick, units, s);
				}
			}

			if (intent.Goal == CommandGoal.None)
			{
				continue;
			}

			int members = _commander.MembersOf(s, _squadMembers);
			int batch = 0;
			for (int m = 0; m < members; m++)
			{
				Unit unit = units.Find(_squadMembers[m]);
				if (unit == null || IsOutOfCommand(unit))
				{
					continue;
				}

				float drift = unit.Order.Target.DistanceTo(intent.Point);
				bool named = intent.Order == OrderKind.Attack && unit.Order.TargetOwnerId != intent.TargetOwnerId;
				if (named || StrategistBrain.NeedsOrder(unit.State, unit.Order.Kind, intent.Order, drift, _traits))
				{
					_batch[batch++] = unit.UnitId;
				}
			}

			if (batch > 0)
			{
				units.ServerIssueOrder(_peerId, _batch.AsSpan(0, batch), intent.Order, intent.Point, intent.TargetOwnerId);
			}

			WriteBoard(board, units, members, intent);
		}
	}

	/// <summary>The mission and phase onto every board squad the commander squad's units are in that this bot formed.</summary>
	private void WriteBoard(SquadBoard board, UnitManager units, int members, in CommandIntent intent)
	{
		Array.Clear(_boardSquads);
		for (int m = 0; m < members; m++)
		{
			int b = board.SquadOf(_squadMembers[m]);
			if (b < 0 || b >= _boardSquads.Length || _boardSquads[b] || board.At(b).Issuer != _peerId)
			{
				continue;
			}

			_boardSquads[b] = true;
			Squad squad = board.At(b);
			board.SetMission(b, intent.Mission);

			switch (intent.Phase)
			{
				case SquadPhase.Gathering:
					if (squad.Phase != SquadPhase.Gathering || !squad.HasStaging
						|| squad.StagingPoint.DistanceTo(intent.StagingPoint) > SquadBoard.MergeRadiusMeters)
					{
						board.Stage(b, intent.StagingPoint);
					}

					break;

				case SquadPhase.FallingBack:
					board.SetPhase(b, SquadPhase.FallingBack);
					break;

				default:
					// Moving and engaged are the census's to move between (§5.2).
					if (squad.Phase is SquadPhase.Gathering or SquadPhase.FallingBack)
					{
						board.SetPhase(b, SquadPhase.Moving);
					}

					break;
			}
		}
	}

	/// <summary>
	/// Puts units on every barracks queue it owns, while the points last.
	///
	/// Every barracks, not only the first: the strategist HUD can address one today
	/// (docs/IMPLEMENTATION_PLAN.md §7) but the RPC has always taken an index, and a
	/// bot that only ever used one door would make a two-door map read as a broken
	/// map.
	///
	/// Since M5 it also has three tiers to choose between. The choice is
	/// <see cref="StrategistBrain.TryChooseTier"/> and the census it needs is taken
	/// here, once per decision rather than once per barracks.
	/// </summary>
	private void Build(CombatManager combat, UnitManager units)
	{
		// The fighting tiers only: a builder is not the best thing it can afford,
		// whatever its index says (Fortify buys those).
		int tiers = Math.Min(UnitCatalog.Tiers.Length, Math.Min(UnitCatalog.Count, SimConfig.MaxUnitDefinitions));
		if (tiers == 0)
		{
			return;
		}

		Array.Clear(_census, 0, tiers);
		for (int i = 0; i < tiers; i++)
		{
			_costs[i] = UnitCatalog.CostOf((byte)i);
		}

		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit != null && unit.IsAlive && unit.Team == Team.Strategist && unit.DefinitionId < tiers)
			{
				_census[unit.DefinitionId]++;
			}
		}

		int live = units.LiveUnitCount;

		for (int i = 0; i < units.BarracksCount; i++)
		{
			Barracks barracks = units.BarracksAt(i);
			if (barracks == null || barracks.Team != Team.Strategist)
			{
				continue;
			}

			// The balance is re-read per barracks because the previous one may just
			// have spent it, less whatever a waiting builder is being saved for.
			int points = combat.Match.StrategistPoints - _savings;
			if (!StrategistBrain.TryChooseTier(points, _costs.AsSpan(0, tiers), _census.AsSpan(0, tiers),
				_traits, out byte tier))
			{
				continue;
			}

			if (!StrategistBrain.ShouldQueue(points, _costs[tier], barracks.Queue.Count, live, _traits,
				SimConfig.MaxUnits))
			{
				continue;
			}

			if (units.ServerQueueUnit(_peerId, i, tier))
			{
				// Counted as though it were already on the field, so that two barracks
				// do not each decide the army is short of the same tank.
				_census[tier]++;
			}
		}
	}

	/// <summary>
	/// Sorts the units into a garrison and an assault, and gives each group the one
	/// order it needs. Two messages at most per decision, however many units there
	/// are, because every unit in a group is being sent to the same place.
	/// </summary>
	private void Command(uint tick, CombatManager combat, UnitManager units)
	{
		bool hasObjective = TryObjective(tick, combat, units, out Vector3 objective, out int targetOwnerId);
		Vector3 home = Home(units, objective, hasObjective);

		int assault = 0;
		int garrison = 0;
		int assigned = 0;
		int assaultOrders = 0;
		int garrisonOrders = 0;

		for (int i = 0; i < units.SlotCount; i++)
		{
			// No claim at all here, so the units getting into or out of a vehicle, the
			// vehicle and any aircraft are left out outright (docs/VEHICLES.md §9.1). For a
			// round with no vehicle carrying anybody and no aircraft that is no change (D5).
			Unit unit = units.UnitAt(i);
			if (unit == null || IsOutOfCommand(unit) || unit.Team != Team.Strategist)
			{
				continue;
			}

			// Builders are Fortify's, and are never sent to fight.
			if (UnitCatalog.CanConstruct(unit.DefinitionId))
			{
				continue;
			}

			// Roles are assigned in registry order, so a garrison that loses somebody
			// is refilled by the next unit to need an order rather than by a bespoke
			// bookkeeping pass.
			bool defends = StrategistBrain.ShouldGarrison(assigned, _traits);
			assigned++;

			if (defends)
			{
				garrison++;
			}
			else
			{
				assault++;
				if (!hasObjective)
				{
					// Nothing seen and nowhere to sweep: it keeps whatever it was doing.
					continue;
				}
			}

			Vector3 destination = defends ? home : objective;
			OrderKind wanted = StrategistBrain.OrderFor(defends);
			float drift = unit.Order.Target.DistanceTo(destination);
			if (!StrategistBrain.NeedsOrder(unit.State, unit.Order.Kind, wanted, drift, _traits))
			{
				continue;
			}

			if (defends)
			{
				_garrison[garrisonOrders++] = unit.UnitId;
			}
			else
			{
				_assault[assaultOrders++] = unit.UnitId;
			}
		}

		AssaultCount = assault;
		GarrisonCount = garrison;

		if (garrisonOrders > 0)
		{
			units.ServerIssueOrder(_peerId, _garrison.AsSpan(0, garrisonOrders),
				StrategistBrain.OrderFor(garrison: true), home, OwnerId.None);
		}

		if (assaultOrders > 0)
		{
			// Attack-move rather than move: a bot has no plan past "go where they
			// are", so stopping to fight whatever it meets on the way *is* the plan
			// (StrategistBrain.OrderFor).
			units.ServerIssueOrder(_peerId, _assault.AsSpan(0, assaultOrders),
				StrategistBrain.OrderFor(garrison: false), objective, targetOwnerId);
		}
	}

	/// <summary>
	/// Keeps a builder and uses it (docs/NETCODE.md §10.5): one is bought once there
	/// is an army out, an idle one finishes any site that has nobody working on it,
	/// and otherwise fortifies the resource nodes — the ones it holds first, then the
	/// neutral ones, nearest home first — with a pillbox, then a wall in front of it,
	/// then a tower behind it, facing the ground force's spawn.
	///
	/// The nodes, because they are what the strategist's income is and what the
	/// ground force walks to: a pillbox on one is the thing standing on it that a
	/// rifleman cannot. The spawn as the threat is static map geometry, as the
	/// assault's sweep is; nothing here reads where anybody actually is.
	/// </summary>
	private void Fortify(uint tick, CombatManager combat, UnitManager units)
	{
		_savings = 0;
		if (_traits.Builders == 0 || !UnitCatalog.IsBuildable(UnitCatalog.Builder))
		{
			return;
		}

		int builders = 0;
		int idle = 0;
		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit == null || !unit.IsAlive || unit.Team != Team.Strategist
				|| !UnitCatalog.CanConstruct(unit.DefinitionId))
			{
				continue;
			}

			// Counted riding or not — a riding builder is still one, and skipping it would
			// buy a second — but only one on foot and not on its way into a vehicle is
			// idle: a rider's order is Embark, not Build (docs/VEHICLES.md §9.1).
			builders++;
			if (unit.IsOnField && unit.Order.Kind is not (OrderKind.Build or OrderKind.Embark))
			{
				_idleBuilders[idle++] = unit.UnitId;
			}
		}

		QueueBuilder(combat, units, builders);

		if (idle == 0)
		{
			return;
		}

		ReadOnlySpan<int> free = _idleBuilders.AsSpan(0, idle);

		// A site somebody paid for and nobody is building is money on the floor —
		// except, for the commander, a sandbag wall: one is left unfinished when its
		// builder was killed on the way, usually into the fight it was for, and the
		// next builder walks the same way. Twenty-five points are not worth sixty
		// (docs/COVER.md §7).
		int abandoned = AbandonedSite(units, skipSandbags: _commander != null);
		if (abandoned >= 0)
		{
			units.ServerAssist(_peerId, free, abandoned);
			return;
		}

		// Then sandbags for the squads holding ground, before the nodes: twenty-five
		// points and five seconds that every unit on the ring stands behind
		// (docs/COVER.md §7). The commander's only; legacy is left as it was (D5).
		if (_commander != null && DigInSquads(tick, combat, units, free, builders))
		{
			return;
		}

		PlayerManager players = PlayerManager.Instance;
		if (players == null || players.SpawnPointCount == 0)
		{
			return;
		}

		Vector3 threat = players.SpawnPositionAt(0);
		int sites = CollectSites(tick, combat.Economy, units, threat);
		if (!StrategistBrain.TryPlanStructure(_sites.AsSpan(0, sites), out int site, out byte kind))
		{
			return;
		}

		int cost = StructureCatalog.CostOf(kind);
		if (combat.Match.StrategistPoints < cost)
		{
			_savings = StrategistBrain.StructureSavings(cost, builderWaiting: true, units.LiveUnitCount - builders,
				_traits);
			return;
		}

		StrategistBrain.Layout(_sites[site].Anchor, threat, kind, out Vector3 at, out float facing);
		PlacementResult result = units.ServerConstruct(_peerId, free, kind, at, facing, out _);
		if (result != PlacementResult.Ok && result != PlacementResult.CannotAfford)
		{
			_retryTick[(_siteNodes[site] * StructureKinds.Count) + kind] = tick + PlacementRetryTicks;
		}
	}

	/// <summary>
	/// Sandbags for the squads holding ground (docs/COVER.md §7): the garrison, and
	/// every squad reinforcing a zone, each a ring of posts round its anchor facing the
	/// threat its units' rings face. Where fewer of their units than there are would
	/// find a spot behind cover from that threat, a wall goes across the bearing just
	/// outside the ring — up to <see cref="DigIn.MaxWallsPerAnchor"/> — unless the side
	/// remembers an enemy within <see cref="DigIn.SafeMeters"/> of it, which is a fight
	/// and not a building site. True when it placed one or is saving up for one.
	/// </summary>
	private bool DigInSquads(uint tick, CombatManager combat, UnitManager units, ReadOnlySpan<int> free, int builders)
	{
		StructureDefinition wall = StructureCatalog.Definition(StructureKinds.SandbagWall);
		UnitDefinition infantry = UnitCatalog.Definition(UnitCatalog.Infantry);
		if (wall == null || infantry == null)
		{
			return false;
		}

		ContactMemory contacts = combat.Visibility?.Contacts;
		Vector3 spawns = PlayerManager.Instance?.SpawnCentroid ?? Vector3.Zero;
		UnitPlanTraits posts = UnitPlanTraits.Default;

		// The garrison's barracks has guns and a mortar of its own; a node has nothing
		// until a pillbox goes up, and the builder's first trip there is often what
		// takes it. So the garrison waits for the first pillbox; a squad reinforcing a
		// threatened zone does not.
		bool garrisonsTurn = OwnsAny(units, StructureKinds.Pillbox);

		for (int s = 0; s < _commander.Capacity; s++)
		{
			CommandIntent intent = _commander.IntentOf(s);
			int members = _commander.SquadAt(s).Members;
			// The garrison's standing task at home is a reinforce too, so it is told
			// apart by its slot, not its goal.
			bool holds = intent.Order == OrderKind.Defend
				&& (s == Commander.GarrisonSlot ? garrisonsTurn : intent.Goal == CommandGoal.Reinforce);
			if (!holds || members == 0 || HeldByEarlierSquad(s, intent.Point)
				|| EnemyWithin(contacts, intent.Point, DigIn.SafeMeters, tick))
			{
				continue;
			}

			Vector3 anchor = intent.Point;
			Vector3 threat = RingThreat(contacts, anchor, tick, posts.ThreatBearingMeters, spawns);
			float ring = DefendPosts.Radius(members, posts.PostSpacingMeters, posts.PostMinRadiusMeters,
				infantry.LeashRadiusMeters * posts.PostLeashShare);

			var query = new CoverQuery
			{
				From = anchor,
				Threat = threat,
				ThreatEyeMeters = UnitManager.CoverThreatEyeMeters,
				ThreatAimMeters = UnitManager.CoverThreatChestMeters,
				SearchMeters = ring + DigIn.OutsideRingMeters + UnitManager.PostCoverSearchMeters,
				BodyRadiusMeters = infantry.RadiusMeters,
				ProtectMeters = infantry.HeightMeters * 0.5f,
				EyeMeters = infantry.EyeHeightMeters,
				MustFire = true,
			};

			int spots = units.Cover.FindSpots(query, default, _digInSpots.AsSpan(0, Math.Min(members, _digInSpots.Length)));
			OwnWalls(units, anchor, query.SearchMeters, out int walls, out int going);
			if (DigIn.WallsWanted(members, spots + (going * DigIn.SpotsPerWall), walls) == 0)
			{
				continue;
			}

			for (int index = 0; index < DigIn.MaxWallsPerAnchor; index++)
			{
				int retry = (s * DigIn.MaxWallsPerAnchor) + index;
				if (tick < _digInRetry[retry])
				{
					continue;
				}

				DigIn.Layout(anchor, threat, ring, index, wall.BodySize.X, out Vector3 at, out float facing);
				if (OwnStructureAt(units, at, wall.BodySize.X * 0.5f))
				{
					continue;
				}

				if (combat.Match.StrategistPoints < wall.Cost)
				{
					_savings = StrategistBrain.StructureSavings(wall.Cost, builderWaiting: true,
						units.LiveUnitCount - builders, _traits);
					return true;
				}

				PlacementResult result = units.ServerConstruct(_peerId, free, StructureKinds.SandbagWall, at, facing,
					out _);
				if (result == PlacementResult.Ok)
				{
					return true;
				}

				if (result != PlacementResult.CannotAfford)
				{
					_digInRetry[retry] = tick + PlacementRetryTicks;
				}
			}
		}

		return false;
	}

	/// <summary>Whether an earlier commander squad holds ground within a ring's reach of <paramref name="anchor"/>: one dig-in each.</summary>
	private bool HeldByEarlierSquad(int squad, Vector3 anchor)
	{
		for (int s = 0; s < squad; s++)
		{
			CommandIntent earlier = _commander.IntentOf(s);
			if (earlier.Order == OrderKind.Defend && _commander.SquadAt(s).Members > 0
				&& (s == Commander.GarrisonSlot || earlier.Goal == CommandGoal.Reinforce)
				&& earlier.Point.DistanceTo(anchor) < StrategistBrain.SiteRadiusMeters)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Whether the side remembers an enemy within <paramref name="meters"/> of a point.</summary>
	private static bool EnemyWithin(ContactMemory contacts, Vector3 point, float meters, uint tick)
	{
		for (int i = 0; contacts != null && i < contacts.Count; i++)
		{
			if (contacts.IsRemembered(i, tick) && contacts.At(i).Position.DistanceTo(point) <= meters)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// What a ring round <paramref name="anchor"/> faces, as its units' posts do
	/// (<c>UnitManager.Encode</c>): the remembered contact nearest it within
	/// <paramref name="meters"/>, else the ground force's spawns.
	/// </summary>
	private static Vector3 RingThreat(ContactMemory contacts, Vector3 anchor, uint tick, float meters, Vector3 spawns)
	{
		Vector3 threat = spawns;
		float best = meters;
		for (int i = 0; contacts != null && i < contacts.Count; i++)
		{
			if (!contacts.IsRemembered(i, tick))
			{
				continue;
			}

			float distance = anchor.DistanceTo(contacts.At(i).Position);
			if (distance <= best)
			{
				best = distance;
				threat = contacts.At(i).Position;
			}
		}

		return threat;
	}

	/// <summary>Its own sandbag walls within <paramref name="meters"/> of a point: finished, and still going up.</summary>
	private static void OwnWalls(UnitManager units, Vector3 point, float meters, out int walls, out int going)
	{
		walls = 0;
		going = 0;
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = units.StructureAt(slot);
			if (structure == null || structure.IsDestroyed || structure.Team != Team.Strategist
				|| structure.Kind != StructureKinds.SandbagWall
				|| structure.Pose.Base.DistanceTo(point) > meters)
			{
				continue;
			}

			walls++;
			going += structure.IsBuilt ? 0 : 1;
		}
	}

	/// <summary>Whether it has a structure of <paramref name="kind"/> on the field, finished or going up.</summary>
	private static bool OwnsAny(UnitManager units, byte kind)
	{
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = units.StructureAt(slot);
			if (structure != null && !structure.IsDestroyed && structure.Team == Team.Strategist
				&& structure.Kind == kind)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Whether one of its own structures already stands within <paramref name="meters"/> of a point.</summary>
	private static bool OwnStructureAt(UnitManager units, Vector3 point, float meters)
	{
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = units.StructureAt(slot);
			if (structure != null && !structure.IsDestroyed && structure.Team == Team.Strategist
				&& structure.Pose.Base.DistanceTo(point) <= meters)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Puts a supply truck on the first queue it owns, when it has fewer than it wants
	/// and an army worth resupplying (docs/HTN_BOTS.md §8, D2). The commander's only:
	/// legacy is left as it was (D5). After <see cref="Fortify"/>, so a builder
	/// waiting for a structure's points keeps them.
	/// </summary>
	private void QueueSupply(CombatManager combat, UnitManager units)
	{
		if (_traits.SupplyTrucks == 0 || !UnitCatalog.IsBuildable(UnitCatalog.SupplyTruck))
		{
			return;
		}

		int trucks = 0;
		int builders = 0;
		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit == null || !unit.IsAlive || unit.Team != Team.Strategist)
			{
				continue;
			}

			trucks += UnitCatalog.IsSupply(unit.DefinitionId) ? 1 : 0;
			builders += UnitCatalog.CanConstruct(unit.DefinitionId) ? 1 : 0;
		}

		int queued = 0;
		int door = -1;
		for (int i = 0; i < units.BarracksCount; i++)
		{
			Barracks barracks = units.BarracksAt(i);
			if (barracks == null || barracks.Team != Team.Strategist)
			{
				continue;
			}

			queued += barracks.Queue.CountOf(UnitCatalog.SupplyTruck);
			if (door < 0)
			{
				door = i;
			}
		}

		int fighting = units.LiveUnitCount - builders - trucks;
		if (door >= 0 && StrategistBrain.ShouldQueueSupply(combat.Match.StrategistPoints - _savings,
			UnitCatalog.CostOf(UnitCatalog.SupplyTruck), trucks, queued, fighting, _traits))
		{
			units.ServerQueueUnit(_peerId, door, UnitCatalog.SupplyTruck);
		}
	}

	/// <summary>
	/// Heavy gunners at its pillboxes and snipers at its sniper towers
	/// (docs/TACTICS.md §6, T7), as many as <see cref="StrategistBrain.TrainedWanted"/>
	/// asks for the riflemen it has: a gunner for each assault squad the commander
	/// forms round one, no more than it has slots for, and snipers for the squads
	/// holding ground. What a structure trains is told apart by its doctrine, as the
	/// commander tells its units apart. The commander's only: legacy is left as it
	/// was (D5). After <see cref="QueueSupply"/>, so a builder waiting for a structure
	/// keeps its points, and before <see cref="Build"/>, which spends every point left
	/// at the barracks.
	/// </summary>
	private void Train(CombatManager combat, UnitManager units)
	{
		Array.Clear(_byDoctrine);
		Array.Clear(_queuedByDoctrine);
		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit != null && unit.IsAlive && unit.Team == Team.Strategist)
			{
				_byDoctrine[DoctrineIndex(unit.DefinitionId)]++;
			}
		}

		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			if (Trainer(units, slot) is { } structure)
			{
				_queuedByDoctrine[DoctrineIndex(structure.TrainsUnit)] += structure.Queue.Count;
			}
		}

		int riflemen = _byDoctrine[(int)UnitDoctrine.Rifleman];
		int live = units.LiveUnitCount;
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = Trainer(units, slot);
			if (structure == null)
			{
				continue;
			}

			byte kind = structure.TrainsUnit;
			int doctrine = DoctrineIndex(kind);
			int wanted = StrategistBrain.TrainedWanted((UnitDoctrine)doctrine, riflemen, _commander.AssaultSlots, _traits);

			// The balance is re-read per structure, as per barracks: the last one may have spent it.
			if (StrategistBrain.ShouldTrain(combat.Match.StrategistPoints - _savings, UnitCatalog.CostOf(kind),
					_byDoctrine[doctrine], _queuedByDoctrine[doctrine], wanted, structure.Queue.Count, live, _traits,
					SimConfig.MaxUnits)
				&& units.ServerTrain(_peerId, slot))
			{
				_queuedByDoctrine[doctrine]++;
			}
		}
	}

	/// <summary>A finished structure of its own that trains a unit, or null: what <c>ServerTrain</c> would take.</summary>
	private static Structure Trainer(UnitManager units, int slot)
	{
		Structure structure = units.StructureAt(slot);
		return structure is { IsDestroyed: false, IsBuilt: true, Trains: true } && structure.Team == Team.Strategist
			? structure
			: null;
	}

	/// <summary>A unit kind's doctrine, as an index into the per-doctrine counts.</summary>
	private static int DoctrineIndex(byte definitionId) =>
		Math.Min((int)UnitCatalog.TraitsFor(definitionId).Doctrine, (int)UnitDoctrine.Marksman);

	/// <summary>Puts a builder on the first queue it owns, when it has fewer than it wants.</summary>
	private void QueueBuilder(CombatManager combat, UnitManager units, int builders)
	{
		int queued = 0;
		int door = -1;
		for (int i = 0; i < units.BarracksCount; i++)
		{
			Barracks barracks = units.BarracksAt(i);
			if (barracks == null || barracks.Team != Team.Strategist)
			{
				continue;
			}

			queued += barracks.Queue.CountOf(UnitCatalog.Builder);
			if (door < 0)
			{
				door = i;
			}
		}

		int fighting = units.LiveUnitCount - builders;
		if (door >= 0 && StrategistBrain.ShouldQueueBuilder(combat.Match.StrategistPoints,
			UnitCatalog.CostOf(UnitCatalog.Builder), builders, queued, fighting, _traits))
		{
			units.ServerQueueUnit(_peerId, door, UnitCatalog.Builder);
		}
	}

	/// <summary>The slot of a site of its own that no builder is working on, or -1.</summary>
	private static int AbandonedSite(UnitManager units, bool skipSandbags)
	{
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = units.StructureAt(slot);
			if (structure == null || structure.IsBuilt || structure.IsDestroyed || structure.Team != Team.Strategist
				|| (skipSandbags && structure.Kind == StructureKinds.SandbagWall))
			{
				continue;
			}

			bool worked = false;
			for (int i = 0; i < units.SlotCount && !worked; i++)
			{
				Unit unit = units.UnitAt(i);
				worked = unit != null && unit.IsAlive && unit.Order.Kind == OrderKind.Build
					&& unit.Order.TargetOwnerId == structure.ShooterId;
			}

			if (!worked)
			{
				return slot;
			}
		}

		return -1;
	}

	/// <summary>
	/// The nodes worth fortifying, most important first — held, then neutral; nearest
	/// home first within each — with what already stands at each. A node the ground
	/// force holds or is fighting over is not somewhere to send a builder.
	/// </summary>
	private int CollectSites(uint tick, EconomyService economy, UnitManager units, Vector3 threat)
	{
		int count = 0;
		if (economy == null)
		{
			return 0;
		}

		Vector3 home = Home(units, threat, hasObjective: true);

		for (int pass = 0; pass < 2; pass++)
		{
			NodeHolder wanted = pass == 0 ? NodeHolder.Strategist : NodeHolder.Neutral;
			int first = count;

			for (int i = 0; i < economy.NodeCount && count < _sites.Length; i++)
			{
				ResourceNode node = economy.NodeAt(i);
				if (node == null || node.Capture.Owner != wanted || node.Capture.Contested)
				{
					continue;
				}

				var site = new FortificationSite { Anchor = node.GlobalPosition, Threat = threat };
				Survey(units, ref site);

				int retry = i * StructureKinds.Count;
				site.HasPillbox |= tick < _retryTick[retry + StructureKinds.Pillbox];
				site.HasWall |= tick < _retryTick[retry + StructureKinds.SandbagWall];
				site.HasTower |= tick < _retryTick[retry + StructureKinds.SniperTower];

				// Nearest home first, by insertion into this pass's run; the node the
				// commander is buying time for before any (docs/HTN_BOTS.md §5.3).
				float distance = SiteKey(i, site.Anchor, home);
				int at = count;
				while (at > first && SiteKey(_siteNodes[at - 1], _sites[at - 1].Anchor, home) > distance)
				{
					_sites[at] = _sites[at - 1];
					_siteNodes[at] = _siteNodes[at - 1];
					at--;
				}

				_sites[at] = site;
				_siteNodes[at] = i;
				count++;
			}
		}

		return count;
	}

	/// <summary>A site's place in its pass: its distance from home, and before everything for the commander's priority node.</summary>
	private float SiteKey(int node, Vector3 anchor, Vector3 home) =>
		node == _priorityNode ? -1f : home.DistanceSquaredTo(anchor);

	/// <summary>What of its own already stands within reach of a site, finished or going up.</summary>
	private static void Survey(UnitManager units, ref FortificationSite site)
	{
		float radius = StrategistBrain.SiteRadiusMeters;
		for (int slot = 0; slot < SimConfig.MaxStructures; slot++)
		{
			Structure structure = units.StructureAt(slot);
			if (structure == null || structure.IsDestroyed || structure.Team != Team.Strategist
				|| structure.Pose.Base.DistanceSquaredTo(site.Anchor) > radius * radius)
			{
				continue;
			}

			switch (structure.Kind)
			{
				case StructureKinds.Pillbox: site.HasPillbox = true; break;
				case StructureKinds.SandbagWall: site.HasWall = true; break;
				case StructureKinds.SniperTower: site.HasTower = true; break;
			}
		}
	}

	/// <summary>
	/// Where to send the assault: the nearest player its units can see, or — when
	/// nothing has been seen — the ground force's spawn areas, walked one at a time.
	///
	/// "Can see" is <see cref="VisibilityService"/>, the same answer the human
	/// strategist's packet is built from, so neither of them knows anything the
	/// other would not (docs/IMPLEMENTATION_PLAN.md §M4). It deliberately reads the
	/// live contact rather than the last known position: a bot that chased ghosts
	/// would be a different opponent from the one this exists to be, and the
	/// position it orders an attack on is the one the fog is currently offering.
	///
	/// Sweeping known spawns is not cheating: they are static map geometry, which a
	/// human strategist can see on the same screen. What the bot does not get is a
	/// position for a player nobody is looking at.
	/// </summary>
	private bool TryObjective(uint tick, CombatManager combat, UnitManager units, out Vector3 objective,
		out int targetOwnerId)
	{
		objective = Vector3.Zero;
		targetOwnerId = OwnerId.None;

		PlayerCombat best = null;
		float bestDistance = float.MaxValue;

		for (int i = 0; i < combat.PlayerCount; i++)
		{
			PlayerCombat seen = combat.PlayerAt(i);
			if (seen?.Character == null || !seen.IsAlive || seen.Team != Team.GroundForce
				|| combat.Visibility?.IsVisible(seen.PeerId) != true)
			{
				continue;
			}

			float distance = NearestUnitDistance(units, seen.Character.SimPosition);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = seen;
			}
		}

		if (best != null)
		{
			objective = best.Character.SimPosition;
			targetOwnerId = OwnerId.ForPeer(best.PeerId);
			return true;
		}

		PlayerManager players = PlayerManager.Instance;
		if (players == null || players.SpawnPointCount == 0)
		{
			return false;
		}

		uint sweep = tick / (uint)SweepIntervalTicks;
		objective = players.SpawnPositionAt((int)(sweep % (uint)players.SpawnPointCount));
		return true;
	}

	/// <summary>
	/// How far the nearest unit is from a contact. It decides which of several
	/// contacts the assault is sent at, so it is measured from the army and not from
	/// the bot, which has no position of its own.
	/// </summary>
	private static float NearestUnitDistance(UnitManager units, Vector3 point)
	{
		float nearest = float.MaxValue;

		for (int i = 0; i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit == null || !unit.IsAlive || unit.Team != Team.Strategist)
			{
				continue;
			}

			float distance = unit.GlobalPosition.DistanceTo(point);
			if (distance < nearest)
			{
				nearest = distance;
			}
		}

		return nearest;
	}

	/// <summary>
	/// What the garrison defends: the first barracks it owns, or the objective when
	/// the map has none — a defend order with no anchor would park every unit on the
	/// origin.
	/// </summary>
	private static Vector3 Home(UnitManager units, Vector3 objective, bool hasObjective)
	{
		for (int i = 0; i < units.BarracksCount; i++)
		{
			Barracks barracks = units.BarracksAt(i);
			if (barracks != null && barracks.Team == Team.Strategist)
			{
				return barracks.HomePoint;
			}
		}

		return hasObjective ? objective : Vector3.Zero;
	}
}
