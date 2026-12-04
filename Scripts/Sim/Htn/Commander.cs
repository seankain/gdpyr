using System;
using FluidHTN;
using FluidHTN.Factory;
using Gdpyr.Sim.AiDebug;
using Godot;

namespace Gdpyr.Sim.Htn;

/// <summary>One of the side's fighting units, as the commander counts it. Builders are not passed: they are Fortify's.</summary>
public struct CommandUnit
{
	public ushort Id;

	public Vector3 Position;

	/// <summary><see cref="ForceRatio.Strength"/>: cost times health fraction.</summary>
	public float Strength;

	/// <summary>A tank: it goes only with an infantry squad (§5.3, "escort armour").</summary>
	public bool Armour;

	/// <summary>A technical, the scout of choice: a 70 m sensor at 8 m/s.</summary>
	public bool Scout;

	/// <summary>A supply truck (D2, H5): never in a fighting squad; the commander stations it where its squads will want it.</summary>
	public bool Supply;

	/// <summary>
	/// A heavy gunner (docs/TACTICS.md §5.2, T7): an assault squad's base of fire. At
	/// most one a squad, attached as a tank is; never the garrison or the scout.
	/// </summary>
	public bool Gunner;

	/// <summary>
	/// A sniper (docs/TACTICS.md §5.3, T7): it joins the garrison or a squad
	/// reinforcing a zone, and waits in no squad while there is none; never the scout.
	/// </summary>
	public bool Marksman;

	/// <summary>What <see cref="Strength"/> is at full health: its cost. What resupply can bring it back to.</summary>
	public float FullStrength;

	public bool Engaging;

	/// <summary>Somebody else's to order (D1): a person or a policy's seat in the last 30 s, or another computer strategist.</summary>
	public bool Claimed;
}

/// <summary>What the commander is told about the map besides the boards.</summary>
public struct CommanderWorld
{
	public uint Tick;

	/// <summary>The first barracks' rally point: what the garrison defends and where a depleted squad refills.</summary>
	public Vector3 Home;

	/// <summary>Where the ground force comes from: the centroid of its spawns.</summary>
	public Vector3 Threat;

	/// <summary>
	/// Where production comes out while it is deployed forward (docs/CONTROL_POINTS.md §3):
	/// the held node <see cref="Commander.ChooseMuster"/> picked, which the engine half
	/// puts the barracks' rally point on. Read only while <see cref="HasMuster"/>.
	/// </summary>
	public Vector3 Muster;

	/// <summary>
	/// Production is deployed forward, so a squad with nothing to do waits at
	/// <see cref="Muster"/> rather than in front of home — where the units joining it come
	/// out. False is how every decision was made before forward deployment.
	/// </summary>
	public bool HasMuster;
}

/// <summary>What a commander squad is for, apart from the task it has now.</summary>
public enum CommandRole : byte
{
	None = 0,

	/// <summary>The standing Defend Zone squad at home: the first <see cref="CommanderTraits.GarrisonUnits"/> units.</summary>
	Garrison = 1,

	/// <summary>One unit, a technical if there is one, on recon.</summary>
	Scout = 2,

	/// <summary>Everything else: formed from production, sent where the assignment says.</summary>
	Assault = 3,

	/// <summary>The supply trucks (D2, H5), stationed where the squads will want resupply.</summary>
	Supply = 4,
}

/// <summary>What an attack is aimed at.</summary>
public enum CommandTarget : byte
{
	None = 0,

	/// <summary>A live contact, named in the order (D4: never a ghost).</summary>
	Contact = 1,

	/// <summary>A node the side does not hold: retaking a denied one, or taking a neutral one.</summary>
	Zone = 2,

	/// <summary>A ground spawn, one at a time, when nothing else is known: legacy's sweep.</summary>
	Sweep = 3,
}

/// <summary>One of the commander's squads, as the last decision left it.</summary>
public struct CommandSquad
{
	public bool Active;

	public CommandRole Role;

	/// <summary>
	/// An assault squad that has reached <see cref="CommanderTraits.AssaultSquadSize"/>
	/// once, or has been sent on a combined assault, and may be given a target.
	/// </summary>
	public bool Ready;

	public int Members;

	public int Armour;

	/// <summary>
	/// Technicals in it. A squad still forming with nothing else in it is the side's
	/// next scout (§5.3, Recon), and is kept out of a combined assault.
	/// </summary>
	public int Scouts;

	/// <summary>Heavy gunners in it: one at most (T7).</summary>
	public int Gunners;

	/// <summary>
	/// Snipers in it. The garrison's are on top of its
	/// <see cref="CommanderTraits.GarrisonUnits"/> riflemen: a sniper stands with them,
	/// not in place of one (T7).
	/// </summary>
	public int Marksmen;

	public int Engaging;

	public float Strength;

	/// <summary>What its units would be worth at full health: what resupply can bring it back to (D2).</summary>
	public float FullStrength;

	/// <summary>What its units were worth when they joined: Retreat and Resupply measure what is left against it.</summary>
	public float StrengthAtFormation;

	public Vector3 Centroid;

	public CommandTask Task;

	public CommandTarget Target;

	/// <summary>The board zone the task is at: the zone defended, the node attacked, the spawn swept; -1 for none.</summary>
	public int Zone;

	/// <summary>The contact an attack names, or <see cref="OwnerId.None"/>.</summary>
	public int TargetOwnerId;

	public Vector3 TaskPoint;

	public Vector3 StagingPoint;

	/// <summary>
	/// In a combined assault, the slot of the squad leading it — the lowest slot of the
	/// squads sent together — which each of them carries: they stage at one point and
	/// strike together. -1 for a squad attacking alone, or not attacking.
	/// </summary>
	public int Lead;

	/// <summary>The tick the task was given.</summary>
	public uint TaskTick;

	/// <summary>An idle assault squad too weak for every known target: production goes to it first (§5.3, Economy).</summary>
	public bool Short;

	public bool Depleted;

	/// <summary>Healing its units would bring it back above its resupply share: it heals rather than being merged (D2).</summary>
	public bool Healable;

	public bool FallingBack;

	public Vector3 FallbackPoint;

	public uint FormedTick;

	/// <summary>
	/// A fire team's attack point's offset from its target (docs/ENGAGEMENT.md §4.5, E5):
	/// towards its own axis, so that the board keeps the teams of one assault apart. Zero for
	/// a squad that is not one of several teams.
	/// </summary>
	public Vector3 AttackOffset;

	/// <summary>
	/// Which wave of its assault a team strikes in, by slot: 0 for the first. A later wave
	/// waits <see cref="CommanderTraits.TeamStaggerTicks"/> a wave after the assault has assembled.
	/// </summary>
	public int Wave;

	/// <summary>Its assault has assembled, first on <see cref="AssembledTick"/>: what a later wave counts from.</summary>
	public bool HasAssembled;

	public uint AssembledTick;
}

/// <summary>
/// What every commander plans with: one squad domain, one planner and one pooled
/// factory, shared by every squad of every computer strategist (§3.4, P6 — safe
/// because the server tick is single-threaded).
/// </summary>
public sealed class CommanderPlanning
{
	public CommanderPlanning(in CommanderTraits traits, IFactory factory = null)
	{
		Factory = factory ?? new PooledHtnFactory();
		Traits = traits;
		Domain = CommanderDomain.Build(Factory);
		Map = HtnDomainMap.Build(HtnDomainKind.Squad, Domain);
	}

	public IFactory Factory { get; }

	public CommanderTraits Traits { get; }

	public Domain<CommandContext> Domain { get; }

	/// <summary>The domain numbered for the debugger (docs/AI_DEBUG.md §3.1): what a task index on the wire means.</summary>
	public HtnDomainMap Map { get; }

	public Planner<CommandContext> Planner { get; } = new();

	/// <summary>
	/// A context, walked once through every branch of the domain and cleared again: a
	/// context grows its plan queue, traversal record and change stacks the first
	/// time a plan needs them, and a squad slot that first falls back or strikes an
	/// hour into a round would otherwise allocate then (§4.2 rule 3).
	/// </summary>
	public CommandContext CreateContext()
	{
		var context = new CommandContext(Factory, Traits);
		context.Init();

		for (int branch = 0; branch < 7; branch++)
		{
			context.Clear();
			context.Sense(CommandFact.FallingBack, branch == 0);
			context.Sense(CommandFact.Task, (byte)(branch switch
			{
				1 => CommandTask.Defend,
				2 or 3 => CommandTask.Attack,
				4 => CommandTask.Recon,
				6 => CommandTask.Supply,
				_ => CommandTask.None,
			}));
			context.Sense(CommandFact.Depleted, branch == 5);
			context.Assembled = branch == 3;

			// Twice: a staged attack strikes on its second decision.
			Planner.Tick(Domain, context);
			Planner.Tick(Domain, context);

			// And a pre-emption of whatever is running.
			context.Sense(CommandFact.FallingBack, true);
			Planner.Tick(Domain, context);
			Planner.Reset(context);
		}

		context.Clear();

		// After the walk, so that what the debugger shows starts with the squad's first
		// real decision rather than with seven rehearsals.
		context.History = new HtnHistory();
		context.History.Attach(context.PlannerState, Map, () => context.Tick);
		return context;
	}

	/// <summary>Drops a squad's plan, stopping its operator: a new task, or the same task somewhere else.</summary>
	public void Reset(CommandContext context)
	{
		Planner.Reset(context);
		context.History?.RecordReset();
	}
}

/// <summary>
/// The computer strategist's commander (docs/HTN_BOTS.md §5.3): once a decision,
/// which of its units are in which squad, what each squad is asked to do, and — by
/// ticking each squad's planner over <see cref="CommanderDomain"/> — the order each
/// squad should be under.
///
/// Two halves, as the ground side has (§5.1): an assignment, which is a plain
/// function because it assigns rather than sequences — squads formed from
/// production, a threatened zone given the nearest squad strong enough for it, an
/// idle squad given the nearest target it is strong enough for, squads too weak
/// alone sent at a node together, one scout, the supply trucks stationed — and a
/// planner per squad, which sequences: stage then strike,
/// fall back when losing, refill when depleted — at a supply source when healing can
/// bring the squad back (D2, H5), else at home where it is merged.
///
/// It knows what the side knows (§4.2 rule 2): its own units, the
/// <see cref="ZoneBoard"/> the engine half fills from the economy, the fog and the
/// unit census, and the side's <see cref="ContactMemory"/>, live contacts and
/// ghosts — ghosts for estimates, recon and staging, never to name a target (D4).
/// It leaves alone every unit somebody else has claimed (D1).
///
/// Engine-free, deterministic (ties go to the lower index) and allocation-free
/// after construction.
/// </summary>
public sealed class Commander
{
	/// <summary>The garrison's slot. The others are scouts and assaults, in any order.</summary>
	public const int GarrisonSlot = 0;

	private readonly CommanderPlanning _planning;
	private readonly CommanderTraits _traits;
	private readonly ThreatWeights _weights;

	private readonly CommandSquad[] _squads;
	private readonly CommandContext[] _contexts;

	/// <summary>The binding each squad's plan was made for: a new one resets the plan.</summary>
	private readonly CommandTask[] _boundTask;
	private readonly int[] _boundZone;
	private readonly int[] _boundOwner;
	private readonly CommandTarget[] _boundTarget;

	/// <summary>Membership rows: a unit, and the squad it is in. Packed at the front.</summary>
	private readonly ushort[] _memberUnit;
	private readonly byte[] _memberSquad;
	private int _members;

	/// <summary>Per input unit, this decision: its squad, or -1.</summary>
	private readonly int[] _unitSquad;

	private readonly Vector3[] _sum;

	/// <summary>Per zone, this decision: already given a defender; or, for a combined assault, already weighed.</summary>
	private readonly bool[] _zoneDone = new bool[ZoneBoard.DefaultCapacity];

	/// <summary>Per squad, this decision: picked for the combined assault being put together.</summary>
	private readonly bool[] _picked;

	/// <summary>Fire teams (E5), reused each decision: the squads of the assault being formed, and which assaults have been.</summary>
	private readonly int[] _group;
	private readonly bool[] _grouped;

	/// <summary>The team slots of the assault being split, and what each team's strength at formation adds up to.</summary>
	private readonly int[] _teamSlot;
	private readonly float[] _teamFormation;
	private readonly int[] _teamGunners;
	private readonly Vector3[] _teamSum;
	private readonly int[] _teamCount;

	/// <summary>Per squad: its strength at formation over its strength, which its units carry into their teams.</summary>
	private readonly float[] _formationRatio;

	/// <summary>The units being dealt into teams, in order across the assault's way, and their team.</summary>
	private readonly int[] _dealt;
	private readonly float[] _dealtKey;
	private readonly int[] _dealtTeam;

	/// <summary>The teams of an assault in order of their bearing from its target.</summary>
	private readonly int[] _bearingOrder;
	private readonly float[] _bearingKey;

	/// <summary>The last tick a contact was live; the first decision's until one is, so a quiet start counts as quiet.</summary>
	private uint _lastLiveTick;
	private bool _started;

	public Commander(CommanderPlanning planning, in ThreatWeights weights, int squads = SquadBoard.DefaultSquads,
		int members = SimConfig.MaxUnits)
	{
		_planning = planning ?? throw new ArgumentNullException(nameof(planning));
		_traits = planning.Traits;
		_weights = weights;

		squads = Math.Clamp(squads, 2, byte.MaxValue);
		members = Math.Max(members, 1);

		_squads = new CommandSquad[squads];
		_contexts = new CommandContext[squads];
		_boundTask = new CommandTask[squads];
		_boundZone = new int[squads];
		_boundOwner = new int[squads];
		_boundTarget = new CommandTarget[squads];
		_sum = new Vector3[squads];
		_picked = new bool[squads];
		_group = new int[squads];
		_grouped = new bool[squads];
		_teamSlot = new int[squads];
		_teamFormation = new float[squads];
		_teamGunners = new int[squads];
		_teamSum = new Vector3[squads];
		_teamCount = new int[squads];
		_formationRatio = new float[squads];
		_bearingOrder = new int[squads];
		_bearingKey = new float[squads];
		for (int s = 0; s < squads; s++)
		{
			_contexts[s] = planning.CreateContext();
			_boundZone[s] = -1;
			_squads[s].Lead = -1;
		}

		_memberUnit = new ushort[members];
		_memberSquad = new byte[members];
		_unitSquad = new int[members];
		_dealt = new int[members];
		_dealtKey = new float[members];
		_dealtTeam = new int[members];
	}

	/// <summary>Squad slots.</summary>
	public int Capacity => _squads.Length;

	/// <summary>
	/// Whether assaults go as fire teams on separate axes (docs/ENGAGEMENT.md §4.5, E5): the
	/// engine half sets it under <c>--unit-pacing on</c> with micro-autonomy on. Off, every
	/// decision is the one made before E5.
	/// </summary>
	public bool Teams { get; set; }

	/// <summary>
	/// The nearest point units can walk to from a team's staging point, from the engine
	/// half's navigation mesh; null takes the point as it is. A team whose reachable
	/// staging point is within <see cref="CommanderTraits.TeamSeparationMeters"/> of another
	/// team's shares that team's staging and attack points, so the board makes the two one
	/// squad (docs/ENGAGEMENT.md §4.5, E5).
	/// </summary>
	public Func<Vector3, Vector3> Reachable { get; set; }

	/// <summary>Units the last decision counted, past what it can hold. Anything but 0 is a sizing bug.</summary>
	public int Overflows { get; private set; }

	/// <summary>
	/// The zone the last decision sent reserve production to because no squad was
	/// strong enough for its threat (§5.3, "buy time"); -1 for none. The engine half
	/// fortifies it first.
	/// </summary>
	public int BuyTimeZone { get; private set; } = -1;

	/// <summary>Whether the last decision wanted a scout out.</summary>
	public bool ReconWanted { get; private set; }

	/// <summary>
	/// Slots for assault squads after the last decision: the assault squads it has and
	/// the slots still free. A heavy gunner goes one to a squad (T7), so this is as
	/// many as it can place.
	/// </summary>
	public int AssaultSlots { get; private set; }

	public CommandSquad SquadAt(int squad) => InRange(squad) ? _squads[squad] : default;

	/// <summary>
	/// Whether the next rifleman produced would join the garrison (<see cref="Route"/>):
	/// it is at home and short of riflemen. While it is, production stays at the door.
	/// </summary>
	public bool GarrisonWantsProduction
	{
		get
		{
			ref CommandSquad garrison = ref _squads[GarrisonSlot];
			bool home = garrison.Task != CommandTask.Attack;
			return home && (!garrison.Active || garrison.Members - garrison.Marksmen < _traits.GarrisonUnits);
		}
	}

	/// <summary>
	/// The resource node the side's production should come out at
	/// (docs/CONTROL_POINTS.md §3), as a zone index, or -1 for the barracks' door.
	///
	/// None while the garrison wants the next riflemen at home. Otherwise a node the side
	/// holds, uncontested, with no remembered enemy within
	/// <see cref="CommanderTraits.ThreatMeters"/>, and nearer the threat than home is —
	/// forward, and quiet: production put out into a firefight arrives one at a time and
	/// is shot one at a time. <paramref name="current"/>, the node chosen last (a node
	/// index, -1 for none), is kept while it still qualifies, so the rally point does not
	/// swing between two nodes on every decision; otherwise the qualifying node nearest the
	/// threat.
	/// </summary>
	public int ChooseMuster(in CommanderWorld world, ZoneBoard zones, ContactMemory contacts, int current)
	{
		if (zones == null || GarrisonWantsProduction)
		{
			return -1;
		}

		float home = Flat(world.Home, world.Threat);
		int best = -1;
		float bestDistance = float.MaxValue;

		for (int z = 0; z < zones.Count; z++)
		{
			Zone zone = zones.At(z);
			if (zone.Kind != ZoneKind.ResourceNode || zone.Holder != NodeHolder.Strategist || zone.Contested
				|| zone.EnemyStrength > 0f)
			{
				continue;
			}

			float distance = Flat(zone.Position, world.Threat);
			if (distance >= home || EnemyNear(contacts, world.Tick, zone.Position, _traits.ThreatMeters) > 0f)
			{
				continue;
			}

			if (zone.Index == current)
			{
				return z;
			}

			if (distance < bestDistance)
			{
				best = z;
				bestDistance = distance;
			}
		}

		return best;
	}

	/// <summary>What the squad's running task asked for at the last decision.</summary>
	public CommandIntent IntentOf(int squad) => InRange(squad) && _squads[squad].Active ? _contexts[squad].Intent : default;

	/// <summary>The squad's planning context. For the tests and the debug HUD.</summary>
	public CommandContext ContextOf(int squad) => InRange(squad) ? _contexts[squad] : null;

	/// <summary>The squad this unit is in, or -1.</summary>
	public int SquadOf(ushort unitId)
	{
		int row = RowOf(unitId);
		return row < 0 ? -1 : _memberSquad[row];
	}

	/// <summary>Writes a squad's units into <paramref name="into"/>, as many as fit, and returns how many.</summary>
	public int MembersOf(int squad, Span<ushort> into)
	{
		int count = 0;
		for (int row = 0; row < _members && count < into.Length; row++)
		{
			if (_memberSquad[row] == squad)
			{
				into[count++] = _memberUnit[row];
			}
		}

		return count;
	}

	/// <summary>Disbands everything, between rounds.</summary>
	public void Clear()
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			Close(s);
		}

		_members = 0;
		_started = false;
		_lastLiveTick = 0;
		BuyTimeZone = -1;
		ReconWanted = false;
		AssaultSlots = 0;
		Overflows = 0;
	}

	/// <summary>
	/// One decision. <paramref name="units"/> is every fighting unit of the side, in
	/// the unit manager's order; <paramref name="zones"/> the side's board, rebuilt
	/// for this decision; <paramref name="contacts"/> the side's memory, which may be
	/// null. Afterwards each active squad's <see cref="IntentOf"/> is the order its
	/// members should be under.
	/// </summary>
	public void Decide(in CommanderWorld world, ReadOnlySpan<CommandUnit> units, ZoneBoard zones,
		ContactMemory contacts)
	{
		uint tick = world.Tick;
		if (units.Length > _unitSquad.Length)
		{
			Overflows += units.Length - _unitSquad.Length;
			units = units[.._unitSquad.Length];
		}

		if (!_started || (contacts != null && contacts.LiveCount(tick) > 0))
		{
			_lastLiveTick = tick;
			_started = true;
		}

		Sync(units);
		Aggregate(units);

		ReconWanted = WantsRecon(tick, zones);
		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active && (_squads[s].Members == 0 || (_squads[s].Role == CommandRole.Scout && !ReconWanted)))
			{
				Dissolve(s, units);
			}
		}

		Route(tick, units);
		Aggregate(units);

		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active)
			{
				Assess(s, world, units, zones, contacts);
			}
		}

		BuyTimeZone = -1;
		bool quiet = HomeQuiet(world, zones, contacts);
		AssignGarrison(world, zones, quiet);
		AssignDefence(world, zones, contacts);
		AssignAttacks(world, zones, contacts, quiet);
		FormTeams(world, units, zones);
		AssignScout(tick, zones);
		AssignSupply(world, contacts);

		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active)
			{
				Plan(s, world, units);
			}
		}

		AssaultSlots = 0;
		for (int s = GarrisonSlot + 1; s < _squads.Length; s++)
		{
			AssaultSlots += !_squads[s].Active || _squads[s].Role == CommandRole.Assault ? 1 : 0;
		}
	}

	// ---- membership --------------------------------------------------------

	/// <summary>Drops the rows of units that are gone or claimed, and finds every unit's squad.</summary>
	private void Sync(ReadOnlySpan<CommandUnit> units)
	{
		for (int row = _members - 1; row >= 0; row--)
		{
			int index = IndexOf(units, _memberUnit[row]);
			if (index < 0 || units[index].Claimed)
			{
				RemoveRow(row);
			}
		}

		for (int i = 0; i < units.Length; i++)
		{
			_unitSquad[i] = units[i].Claimed ? -1 : SquadOf(units[i].Id);
		}
	}

	private void Aggregate(ReadOnlySpan<CommandUnit> units)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			_squads[s].Members = 0;
			_squads[s].Armour = 0;
			_squads[s].Scouts = 0;
			_squads[s].Gunners = 0;
			_squads[s].Marksmen = 0;
			_squads[s].Engaging = 0;
			_squads[s].Strength = 0f;
			_squads[s].FullStrength = 0f;
			_sum[s] = Vector3.Zero;
		}

		for (int i = 0; i < units.Length; i++)
		{
			int s = _unitSquad[i];
			if (s < 0)
			{
				continue;
			}

			ref CommandSquad squad = ref _squads[s];
			squad.Members++;
			squad.Armour += units[i].Armour ? 1 : 0;
			squad.Scouts += units[i].Scout ? 1 : 0;
			squad.Gunners += units[i].Gunner ? 1 : 0;
			squad.Marksmen += units[i].Marksman ? 1 : 0;
			squad.Engaging += units[i].Engaging ? 1 : 0;
			squad.Strength += MathF.Max(units[i].Strength, 0f);
			squad.FullStrength += MathF.Max(units[i].FullStrength, 0f);
			_sum[s] += units[i].Position;
		}

		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Members > 0)
			{
				_squads[s].Centroid = _sum[s] / _squads[s].Members;
			}
		}
	}

	/// <summary>
	/// Puts every unit in no squad into one, in the unit manager's order: a supply
	/// truck into the trucks' squad, and never anywhere else; the garrison while it is
	/// short of riflemen and at home, riflemen only — a tank goes with infantry, a
	/// technical's 70 m sensor is wasted at home, a heavy gunner is an assault's, and a
	/// unit produced while the garrison is out on an assault would walk out after it
	/// alone; one scout when recon is wanted; a sniper with a squad holding a zone, and
	/// nowhere else (T7); then a depleted squad that is refilling; then, for a tank, an
	/// infantry squad to escort it, and for a heavy gunner a rifle squad without one;
	/// then an idle squad too weak for its target; then the squad forming from
	/// production. A gunner never joins a squad that has one.
	/// </summary>
	private void Route(uint tick, ReadOnlySpan<CommandUnit> units)
	{
		for (int i = 0; i < units.Length; i++)
		{
			if (!Free(units, i) || !units[i].Supply)
			{
				continue;
			}

			int supply = FindRole(CommandRole.Supply);
			int slot = supply >= 0 ? supply : FreeSlot();
			if (slot >= 0)
			{
				Join(Ensure(slot, CommandRole.Supply, tick), units, i);
			}
		}

		bool garrisonHome = _squads[GarrisonSlot].Task != CommandTask.Attack;
		for (int i = 0; i < units.Length; i++)
		{
			if (Free(units, i) && Rifleman(units[i]) && garrisonHome
				&& _squads[GarrisonSlot].Members - _squads[GarrisonSlot].Marksmen < _traits.GarrisonUnits)
			{
				Join(Ensure(GarrisonSlot, CommandRole.Garrison, tick), units, i);
			}
		}

		if (ReconWanted && FindRole(CommandRole.Scout) < 0)
		{
			int scout = Recruit(units);
			int slot = scout >= 0 ? FreeSlot() : -1;
			if (slot >= 0)
			{
				Leave(units, scout);
				Join(Ensure(slot, CommandRole.Scout, tick), units, scout);
			}
		}

		for (int i = 0; i < units.Length; i++)
		{
			// A truck with no slot of its own is left alone rather than sent to fight.
			if (!Free(units, i) || units[i].Supply)
			{
				continue;
			}

			// A sniper holds ground, so it waits for a squad that does rather than form
			// an assault of its own (docs/TACTICS.md §6, T7).
			if (units[i].Marksman)
			{
				Join(Holding(units[i].Position), units, i);
				continue;
			}

			bool gunner = units[i].Gunner;
			int squad = Refilling(gunner);
			if (squad < 0 && units[i].Armour)
			{
				squad = Escort();
			}

			if (squad < 0 && gunner)
			{
				squad = Spearhead();
			}

			if (squad < 0)
			{
				squad = ShortSquad(gunner);
			}

			if (squad < 0)
			{
				squad = Forming(tick, gunner);
			}

			Join(squad, units, i);
		}
	}

	private bool Free(ReadOnlySpan<CommandUnit> units, int i) => _unitSquad[i] < 0 && !units[i].Claimed;

	/// <summary>A rifleman: none of the kinds the commander places by kind — a tank, a technical, a truck, a gunner or a sniper.</summary>
	private static bool Rifleman(in CommandUnit unit) =>
		!unit.Armour && !unit.Scout && !unit.Supply && !unit.Gunner && !unit.Marksman;

	/// <summary>Members of a squad that are riflemen, by <see cref="Rifleman"/>'s rule. Trucks are never in one with others.</summary>
	private static int Riflemen(in CommandSquad squad) =>
		squad.Members - squad.Armour - squad.Scouts - squad.Gunners - squad.Marksmen;

	/// <summary>
	/// The scout (§5.3, "one technical — else one rifleman"): a technical in no squad,
	/// else one in an assault squad with nothing to do and no fight, else a rifleman
	/// in no squad, else one from the squad still forming. Never a heavy gunner or a
	/// sniper (T7). -1 for none.
	/// </summary>
	private int Recruit(ReadOnlySpan<CommandUnit> units)
	{
		for (int pass = 0; pass < 4; pass++)
		{
			for (int i = 0; i < units.Length; i++)
			{
				if (units[i].Claimed || units[i].Armour || units[i].Supply || units[i].Gunner || units[i].Marksman
					|| (pass < 2 && !units[i].Scout))
				{
					continue;
				}

				int squad = _unitSquad[i];
				bool candidate = pass switch
				{
					0 or 2 => squad < 0,
					1 => squad >= 0 && Idle(_squads[squad]) && _squads[squad].Engaging == 0,
					_ => squad >= 0 && Idle(_squads[squad]) && !_squads[squad].Ready,
				};

				if (candidate)
				{
					return i;
				}
			}
		}

		return -1;
	}

	/// <summary>Takes a unit out of its squad, and what it brought with it: it was moved, not lost.</summary>
	private void Leave(ReadOnlySpan<CommandUnit> units, int i)
	{
		int squad = _unitSquad[i];
		int row = RowOf(units[i].Id);
		if (squad < 0 || row < 0)
		{
			return;
		}

		RemoveRow(row);
		_unitSquad[i] = -1;

		ref CommandSquad left = ref _squads[squad];
		float strength = MathF.Max(units[i].Strength, 0f);
		left.Members--;
		left.Armour -= units[i].Armour ? 1 : 0;
		left.Scouts -= units[i].Scout ? 1 : 0;
		left.Gunners -= units[i].Gunner ? 1 : 0;
		left.Marksmen -= units[i].Marksman ? 1 : 0;
		left.Strength -= strength;
		left.StrengthAtFormation = MathF.Max(left.StrengthAtFormation - strength, 0f);
		if (left.Members == 0)
		{
			Dissolve(squad, units);
		}
	}

	/// <summary>A depleted assault squad refilling; for a <paramref name="gunner"/>, one without a gunner. -1 for none.</summary>
	private int Refilling(bool gunner)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (squad.Active && squad.Role == CommandRole.Assault && squad.Depleted && !squad.FallingBack
				&& squad.Strength < squad.StrengthAtFormation && (!gunner || squad.Gunners == 0))
			{
				return s;
			}
		}

		return -1;
	}

	/// <summary>The assault squad with infantry in it and the fewest tanks, then the most members.</summary>
	private int Escort()
	{
		int best = -1;
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (!squad.Active || squad.Role != CommandRole.Assault || squad.FallingBack || squad.Members - squad.Armour <= 0)
			{
				continue;
			}

			if (best < 0 || squad.Armour < _squads[best].Armour
				|| (squad.Armour == _squads[best].Armour && squad.Members > _squads[best].Members))
			{
				best = s;
			}
		}

		return best;
	}

	/// <summary>
	/// For a heavy gunner (T7), as <see cref="Escort"/> is for a tank: the assault
	/// squad with riflemen in it and no gunner, the most riflemen first — the gunner
	/// is its base of fire (docs/TACTICS.md §5.2). -1 for none.
	/// </summary>
	private int Spearhead()
	{
		int best = -1;
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (!squad.Active || squad.Role != CommandRole.Assault || squad.FallingBack || squad.Gunners > 0
				|| Riflemen(squad) <= 0)
			{
				continue;
			}

			if (best < 0 || Riflemen(squad) > Riflemen(_squads[best]))
			{
				best = s;
			}
		}

		return best;
	}

	/// <summary>
	/// For a sniper (T7): a squad holding a zone — the garrison at home, or a squad
	/// sent to reinforce one, the only squads under Defend; one falling back has
	/// given its task up — the fewest snipers first, then the nearest. Never the
	/// scout, the trucks, or a squad attacking or waiting for a target. -1 for none.
	/// </summary>
	private int Holding(Vector3 at)
	{
		int best = -1;
		float bestDistance = float.MaxValue;
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (!squad.Active || squad.Task != CommandTask.Defend)
			{
				continue;
			}

			float distance = Flat(squad.Centroid, at);
			if (best < 0 || squad.Marksmen < _squads[best].Marksmen
				|| (squad.Marksmen == _squads[best].Marksmen && distance < bestDistance))
			{
				best = s;
				bestDistance = distance;
			}
		}

		return best;
	}

	/// <summary>An idle assault squad too weak for its target; for a <paramref name="gunner"/>, one without a gunner. -1 for none.</summary>
	private int ShortSquad(bool gunner)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (squad.Active && squad.Role == CommandRole.Assault && squad.Short && squad.Task == CommandTask.None
				&& !squad.FallingBack && !squad.Depleted && (!gunner || squad.Gunners == 0))
			{
				return s;
			}
		}

		return -1;
	}

	/// <summary>
	/// The assault squad still forming, else a new one, else the smallest assault
	/// squad, else the garrison. For a <paramref name="gunner"/>, only squads without
	/// one, and never the garrison: with every slot taken by squads that have a
	/// gunner, it is left in no squad (-1).
	/// </summary>
	private int Forming(uint tick, bool gunner)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active && _squads[s].Role == CommandRole.Assault && !_squads[s].Ready
				&& (!gunner || _squads[s].Gunners == 0))
			{
				return s;
			}
		}

		int slot = FreeSlot();
		if (slot >= 0)
		{
			return Ensure(slot, CommandRole.Assault, tick);
		}

		int smallest = -1;
		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active && _squads[s].Role == CommandRole.Assault && (!gunner || _squads[s].Gunners == 0)
				&& (smallest < 0 || _squads[s].Members < _squads[smallest].Members))
			{
				smallest = s;
			}
		}

		return smallest >= 0 || gunner ? smallest : Ensure(GarrisonSlot, CommandRole.Garrison, tick);
	}

	private int FindRole(CommandRole role)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			if (_squads[s].Active && _squads[s].Role == role)
			{
				return s;
			}
		}

		return -1;
	}

	/// <summary>The first free slot after the garrison's, or -1.</summary>
	private int FreeSlot()
	{
		for (int s = GarrisonSlot + 1; s < _squads.Length; s++)
		{
			if (!_squads[s].Active)
			{
				return s;
			}
		}

		return -1;
	}

	private int Ensure(int slot, CommandRole role, uint tick)
	{
		if (!_squads[slot].Active)
		{
			Close(slot);
			_squads[slot].Active = true;
			_squads[slot].Role = role;
			_squads[slot].FormedTick = tick;
		}

		return slot;
	}

	private void Join(int squad, ReadOnlySpan<CommandUnit> units, int i)
	{
		if (squad < 0)
		{
			return;
		}

		if (_members == _memberUnit.Length)
		{
			Overflows++;
			return;
		}

		_memberUnit[_members] = units[i].Id;
		_memberSquad[_members] = (byte)squad;
		_members++;
		_unitSquad[i] = squad;

		ref CommandSquad joined = ref _squads[squad];
		joined.Members++;
		joined.Armour += units[i].Armour ? 1 : 0;
		joined.Scouts += units[i].Scout ? 1 : 0;
		joined.Gunners += units[i].Gunner ? 1 : 0;
		joined.Marksmen += units[i].Marksman ? 1 : 0;
		joined.Strength += MathF.Max(units[i].Strength, 0f);

		// The most it has been: a unit refilling a depleted squad makes up what it lost
		// rather than raising the bar it is measured against.
		joined.StrengthAtFormation = MathF.Max(joined.StrengthAtFormation, joined.Strength);
		if (joined.Role == CommandRole.Assault && joined.Members >= _traits.AssaultSquadSize)
		{
			joined.Ready = true;
		}
	}

	/// <summary>Takes every unit out of a squad and closes it. Its units are routed again at the next decision.</summary>
	private void Dissolve(int squad, ReadOnlySpan<CommandUnit> units)
	{
		for (int row = _members - 1; row >= 0; row--)
		{
			if (_memberSquad[row] == squad)
			{
				RemoveRow(row);
			}
		}

		for (int i = 0; i < units.Length; i++)
		{
			if (_unitSquad[i] == squad)
			{
				_unitSquad[i] = -1;
			}
		}

		Close(squad);
	}

	private void Close(int squad)
	{
		_planning.Planner.Reset(_contexts[squad]);
		_contexts[squad].Clear();

		// The slot's next squad is another squad: its history starts empty.
		_contexts[squad].History?.Clear();
		_squads[squad] = new CommandSquad { Zone = -1, Lead = -1 };
		_boundTask[squad] = CommandTask.None;
		_boundZone[squad] = -1;
		_boundOwner[squad] = OwnerId.None;
		_boundTarget[squad] = CommandTarget.None;
	}

	private int RowOf(ushort unitId)
	{
		for (int row = 0; row < _members; row++)
		{
			if (_memberUnit[row] == unitId)
			{
				return row;
			}
		}

		return -1;
	}

	private void RemoveRow(int row)
	{
		int last = _members - 1;
		_memberUnit[row] = _memberUnit[last];
		_memberSquad[row] = _memberSquad[last];
		_memberUnit[last] = 0;
		_memberSquad[last] = 0;
		_members--;
	}

	private static int IndexOf(ReadOnlySpan<CommandUnit> units, ushort id)
	{
		for (int i = 0; i < units.Length; i++)
		{
			if (units[i].Id == id)
			{
				return i;
			}
		}

		return -1;
	}

	// ---- what each squad's facts are ----------------------------------------

	/// <summary>Depleted, and losing: a squad losing its fight starts falling back, and gives its task up.</summary>
	private void Assess(int s, in CommanderWorld world, ReadOnlySpan<CommandUnit> units, ZoneBoard zones,
		ContactMemory contacts)
	{
		ref CommandSquad squad = ref _squads[s];
		float formation = squad.StrengthAtFormation;

		if (squad.Role == CommandRole.Assault && squad.Ready)
		{
			float share = squad.Depleted ? _traits.ResupplyShare + _traits.ResupplyHysteresis : _traits.ResupplyShare;
			squad.Depleted = squad.Strength < share * formation;

			// Whether healing alone would end it: its units at full health are worth what
			// a depleted squad has to get back to. One that has lost too many cannot heal
			// its way back, and is merged at home as before D2.
			squad.Healable = squad.FullStrength >= (_traits.ResupplyShare + _traits.ResupplyHysteresis) * formation;
		}

		// The garrison holds home whatever it costs; out on an assault it is a squad like any other.
		bool retreats = squad.Role != CommandRole.Garrison || squad.Task == CommandTask.Attack;
		if (retreats && !squad.FallingBack && squad.Strength < _traits.RetreatShare * formation)
		{
			float enemy = EnemyNear(contacts, world.Tick, squad.Centroid, _traits.EnemyNearMeters);
			if (enemy > 0f && enemy >= _traits.RetreatEnemyRatio * squad.Strength)
			{
				squad.FallingBack = true;
				squad.FallbackPoint = Fallback(s, world, zones, contacts);
				Drop(ref squad);
			}
		}
	}

	/// <summary>
	/// The nearest zone the side holds with friends at it that are not themselves
	/// outmatched — the squad's own strength not counted — else home (§5.3, "the
	/// nearest held zone with friends").
	/// </summary>
	private Vector3 Fallback(int s, in CommanderWorld world, ZoneBoard zones, ContactMemory contacts)
	{
		ref CommandSquad squad = ref _squads[s];
		Vector3 best = world.Home;
		float bestDistance = float.MaxValue;

		for (int z = 0; zones != null && z < zones.Count; z++)
		{
			Zone zone = zones.At(z);
			if (!Held(zone))
			{
				continue;
			}

			float friends = zone.FriendlyStrength;
			if (Flat(zone.Position, squad.Centroid) <= zone.RadiusMeters)
			{
				friends -= squad.Strength;
			}

			if (friends <= 0f || EnemyNear(contacts, world.Tick, zone.Position, _traits.ThreatMeters) >= friends)
			{
				continue;
			}

			float distance = Flat(zone.Position, squad.Centroid);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = zone.Position;
			}
		}

		return best;
	}

	private bool WantsRecon(uint tick, ZoneBoard zones)
	{
		if (tick - _lastLiveTick >= (uint)_traits.ReconQuietTicks)
		{
			return true;
		}

		int stalest = zones?.Stalest(ZoneKind.ResourceNode, tick) ?? -1;
		return stalest >= 0 && zones.TicksSinceObserved(stalest, tick) >= (uint)_traits.ReconStaleTicks;
	}

	// ---- assignment --------------------------------------------------------

	/// <summary>
	/// Defend Zone (§5.3): every zone the side holds that is contested, or has a
	/// remembered contact within <see cref="CommanderTraits.ThreatMeters"/>, most
	/// threatened first, is given the nearest idle or forming squad at least
	/// <see cref="CommanderTraits.ReinforceRatio"/> times the threat — unless the
	/// squads already there are. With none that strong, the forming squad goes anyway
	/// and the zone is fortified first: buying time.
	/// </summary>
	private void AssignDefence(in CommanderWorld world, ZoneBoard zones, ContactMemory contacts)
	{
		uint tick = world.Tick;

		// A squad keeps a zone while the zone is still threatened.
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (squad.Active && squad.Role == CommandRole.Assault && squad.Task == CommandTask.Defend
				&& !Threatened(zones, squad.Zone, contacts, tick, out _))
			{
				Drop(ref squad);
			}
		}

		// Most threatened first, then the lower index; a zone at a time.
		int count = zones == null ? 0 : Math.Min(zones.Count, _zoneDone.Length);
		Array.Clear(_zoneDone);
		for (int handled = 0; handled < count; handled++)
		{
			int worst = -1;
			float worstThreat = -1f;
			for (int z = 0; z < count; z++)
			{
				if (!_zoneDone[z] && Threatened(zones, z, contacts, tick, out float threat) && threat > worstThreat)
				{
					worst = z;
					worstThreat = threat;
				}
			}

			if (worst < 0)
			{
				break;
			}

			_zoneDone[worst] = true;
			Defend(worst, worstThreat, world, zones);
		}
	}

	private void Defend(int zone, float threat, in CommanderWorld world, ZoneBoard zones)
	{
		Vector3 at = zones.At(zone).Position;
		float needed = _traits.ReinforceRatio * threat;

		float covered = 0f;
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (squad.Active && squad.Task == CommandTask.Defend && squad.Zone == zone)
			{
				covered += squad.Strength;
			}
		}

		if (covered > 0f && covered >= needed)
		{
			return;
		}

		int best = -1;
		float bestDistance = float.MaxValue;
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (!Idle(squad) || squad.Strength <= 0f || squad.Strength < needed)
			{
				continue;
			}

			float distance = Flat(squad.Centroid, at);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = s;
			}
		}

		if (best < 0)
		{
			// Buy time: the reserve goes now, and the zone is fortified first.
			for (int s = 0; s < _squads.Length && best < 0; s++)
			{
				best = Idle(_squads[s]) && !_squads[s].Ready ? s : -1;
			}

			if (BuyTimeZone < 0)
			{
				BuyTimeZone = zone;
			}
		}

		if (best >= 0)
		{
			Give(ref _squads[best], CommandTask.Defend, CommandTarget.Zone, zone, OwnerId.None, at, world.Tick);
		}
	}

	/// <summary>An assault squad with no task, not falling back: what Defend Zone may take.</summary>
	private static bool Idle(in CommandSquad squad) =>
		squad.Active && squad.Role == CommandRole.Assault && squad.Task == CommandTask.None && !squad.FallingBack;

	private bool Threatened(ZoneBoard zones, int z, ContactMemory contacts, uint tick, out float threat)
	{
		threat = 0f;
		if (zones == null || z < 0 || z >= zones.Count)
		{
			return false;
		}

		Zone zone = zones.At(z);
		if (!Held(zone))
		{
			return false;
		}

		threat = EnemyNear(contacts, tick, zone.Position, _traits.ThreatMeters);
		return zone.Contested || threat > 0f;
	}

	/// <summary>
	/// Attack (§5.3): an idle, ready, undepleted squad is given the nearest target it
	/// is at least <see cref="CommanderTraits.AttackRatio"/> times — a live contact,
	/// then a node the ground force holds, then a neutral node — that no other squad
	/// has. When nothing at all is known it sweeps the ground spawns in turn, as
	/// legacy does. Squads too weak for every known target alone are sent at a node
	/// together when together they are strong enough (<see cref="Combine"/>); one
	/// still too weak waits, and is sent the next units produced.
	/// </summary>
	private void AssignAttacks(in CommanderWorld world, ZoneBoard zones, ContactMemory contacts, bool quiet)
	{
		uint tick = world.Tick;
		bool known = false;
		for (int i = 0; contacts != null && i < contacts.Count && !known; i++)
		{
			known = contacts.IsLive(i, tick);
		}

		for (int z = 0; zones != null && z < zones.Count && !known; z++)
		{
			known = Takeable(zones.At(z));
		}

		// Keep what is still worth taking; let go of the rest.
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (!squad.Active || squad.Task != CommandTask.Attack)
			{
				continue;
			}

			bool keep = squad.Target switch
			{
				CommandTarget.Contact => TryRemembered(contacts, squad.TargetOwnerId, tick, out squad.TaskPoint)
					&& Offset(ref squad),
				CommandTarget.Zone => zones != null && squad.Zone < zones.Count && Takeable(zones.At(squad.Zone)),
				CommandTarget.Sweep => !known && tick - squad.TaskTick < (uint)_traits.SweepIntervalTicks
					&& Flat(squad.Centroid, squad.TaskPoint) > _traits.ArriveMeters,
				_ => false,
			};

			// A depleted squad out of the fight goes to refill rather than on.
			if (!keep || (squad.Depleted && squad.Engaging == 0))
			{
				Drop(ref squad);
			}
		}

		// A garrison whose assault is over goes home.
		AssignGarrison(world, zones, quiet);

		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			squad.Short = false;
			if (!Idle(squad) || !squad.Ready || squad.Depleted)
			{
				continue;
			}

			if (TryTarget(s, tick, zones, contacts, known, out CommandTarget target, out int zone, out int owner,
				out Vector3 point))
			{
				Give(ref squad, CommandTask.Attack, target, zone, owner, point, tick);
				squad.StagingPoint = Staging(point, squad.Centroid);
			}
			else
			{
				squad.Short = known;
			}
		}

		Combine(tick, zones, contacts, quiet);
	}

	/// <summary>
	/// Combined assaults (§5.3): squads each too weak alone for every target are sent
	/// at a control point together. Of the squads free to go (<see cref="Joins"/>), the
	/// nearest node the side does not hold that all of them together are at least
	/// <see cref="CommanderTraits.AttackRatio"/> times — a denied one first, then a
	/// neutral one — is given to as few of them as beat it: ready assault squads, then
	/// the squad still forming, then the garrison, the nearest the node first in each.
	/// They stage at one point and strike when the assault as a whole has assembled
	/// (<see cref="Assembled"/>). It takes two squads at least, and as many units as a
	/// squad forms with: the squad still forming never goes alone, but with the next
	/// in turn. Then again with the squads left.
	/// </summary>
	private void Combine(uint tick, ZoneBoard zones, ContactMemory contacts, bool quiet)
	{
		int count = zones == null ? 0 : Math.Min(zones.Count, _zoneDone.Length);
		Array.Clear(_zoneDone);

		// Each round weighs one node, so there are at most as many rounds as zones.
		for (int round = 0; round < count; round++)
		{
			float pool = 0f;
			int squads = 0;
			int members = 0;
			Vector3 sum = Vector3.Zero;
			for (int s = 0; s < _squads.Length; s++)
			{
				if (Joins(s, quiet) >= 0)
				{
					pool += _squads[s].Strength;
					squads++;
					members += _squads[s].Members;
					sum += _squads[s].Centroid * _squads[s].Members;
				}
			}

			if (squads < 2 || members < _traits.AssaultSquadSize)
			{
				return;
			}

			Vector3 centre = sum / members;
			int zone = -1;
			float estimate = 0f;
			float bestDistance = float.MaxValue;
			for (int pass = 0; pass < 2 && zone < 0; pass++)
			{
				NodeHolder wanted = pass == 0 ? NodeHolder.GroundForce : NodeHolder.Neutral;
				for (int z = 0; z < count; z++)
				{
					Zone candidate = zones.At(z);
					if (_zoneDone[z] || candidate.Kind != ZoneKind.ResourceNode || candidate.Holder != wanted
						|| Targeted(CommandTarget.Zone, z, OwnerId.None))
					{
						continue;
					}

					float distance = Flat(centre, candidate.Position);
					float enemy = EnemyNear(contacts, tick, candidate.Position, candidate.RadiusMeters + _traits.ClusterMeters);
					if (distance < bestDistance && Beats(pool, enemy))
					{
						bestDistance = distance;
						zone = z;
						estimate = enemy;
					}
				}
			}

			if (zone < 0)
			{
				return;
			}

			_zoneDone[zone] = true;
			Vector3 point = zones.At(zone).Position;
			if (Pick(point, estimate, quiet))
			{
				Send(tick, zone, point);
			}
		}
	}

	/// <summary>
	/// Whether a squad may go on a combined assault, and in which turn: 0, an idle
	/// assault squad that is ready and not depleted; 1, the squad still forming, unless
	/// it is technicals only — the side's next scout, as the garrison keeps them out
	/// for; 2, the garrison, at home, while home is quiet. -1 for none.
	/// </summary>
	private int Joins(int s, bool quiet)
	{
		ref CommandSquad squad = ref _squads[s];
		if (!squad.Active || squad.Members == 0 || squad.Strength <= 0f || squad.FallingBack)
		{
			return -1;
		}

		if (squad.Role == CommandRole.Assault && squad.Task == CommandTask.None)
		{
			return squad.Ready ? (squad.Depleted ? -1 : 0) : squad.Members > squad.Scouts ? 1 : -1;
		}

		return s == GarrisonSlot && squad.Role == CommandRole.Garrison && squad.Task == CommandTask.Defend && quiet
			? 2
			: -1;
	}

	/// <summary>
	/// Marks in <see cref="_picked"/> the fewest squads, taken in <see cref="Joins"/>'
	/// turns and nearest <paramref name="point"/> first in each, that together beat
	/// <paramref name="estimate"/> and make a combined assault; true when there are.
	/// </summary>
	private bool Pick(Vector3 point, float estimate, bool quiet)
	{
		Array.Clear(_picked);
		float strength = 0f;
		int picked = 0;
		int members = 0;
		for (int turn = 0; turn < 3 && !Combined(strength, estimate, picked, members); turn++)
		{
			while (!Combined(strength, estimate, picked, members))
			{
				int next = -1;
				float nearest = float.MaxValue;
				for (int s = 0; s < _squads.Length; s++)
				{
					float distance = Flat(_squads[s].Centroid, point);
					if (!_picked[s] && Joins(s, quiet) == turn && distance < nearest)
					{
						next = s;
						nearest = distance;
					}
				}

				if (next < 0)
				{
					break;
				}

				_picked[next] = true;
				strength += _squads[next].Strength;
				members += _squads[next].Members;
				picked++;
			}
		}

		return Combined(strength, estimate, picked, members);
	}

	/// <summary>
	/// Squads that beat the estimate together and are a combined assault: two at
	/// least, and as many units as a squad forms with. A squad still forming that
	/// would beat a node alone does not go alone; the next in turn goes with it.
	/// </summary>
	private bool Combined(float strength, float estimate, int squads, int members) =>
		Beats(strength, estimate) && squads >= 2 && members >= _traits.AssaultSquadSize;

	/// <summary>Gives the picked squads the node, led by the lowest slot, staging at one point short of it.</summary>
	private void Send(uint tick, int zone, Vector3 point)
	{
		int lead = -1;
		int members = 0;
		Vector3 sum = Vector3.Zero;
		for (int s = 0; s < _squads.Length; s++)
		{
			if (_picked[s])
			{
				lead = lead < 0 ? s : lead;
				members += _squads[s].Members;
				sum += _squads[s].Centroid * _squads[s].Members;
			}
		}

		Vector3 staging = Staging(point, sum / members);
		for (int s = 0; s < _squads.Length; s++)
		{
			if (!_picked[s])
			{
				continue;
			}

			ref CommandSquad squad = ref _squads[s];
			Give(ref squad, CommandTask.Attack, CommandTarget.Zone, zone, OwnerId.None, point, tick);
			squad.Lead = lead;
			squad.StagingPoint = staging;
			squad.Short = false;

			// Committed: the squad still forming is no longer the one production fills.
			squad.Ready |= squad.Role == CommandRole.Assault;
		}
	}

	/// <summary>Whether two squads stage and strike as one: the same squad, or two in the same combined assault.</summary>
	private bool Together(int a, int b)
	{
		if (a == b)
		{
			return true;
		}

		ref CommandSquad x = ref _squads[a];
		ref CommandSquad y = ref _squads[b];
		return x.Lead >= 0 && x.Lead == y.Lead && x.Task == CommandTask.Attack && y.Task == CommandTask.Attack
			&& x.Target == y.Target && x.Zone == y.Zone;
	}

	private bool TryTarget(int s, uint tick, ZoneBoard zones, ContactMemory contacts, bool known,
		out CommandTarget target, out int zone, out int owner, out Vector3 point)
	{
		ref CommandSquad squad = ref _squads[s];
		target = CommandTarget.None;
		zone = -1;
		owner = OwnerId.None;
		point = Vector3.Zero;
		float bestDistance = float.MaxValue;

		// Live contacts: the only ones it may name (D4).
		for (int i = 0; contacts != null && i < contacts.Count; i++)
		{
			if (!contacts.IsLive(i, tick))
			{
				continue;
			}

			KnownContact contact = contacts.At(i);
			float distance = Flat(squad.Centroid, contact.Position);
			if (distance >= bestDistance || Targeted(CommandTarget.Contact, -1, contact.OwnerId)
				|| !Beats(squad.Strength, EnemyNear(contacts, tick, contact.Position, _traits.ClusterMeters)))
			{
				continue;
			}

			bestDistance = distance;
			target = CommandTarget.Contact;
			owner = contact.OwnerId;
			point = contact.Position;
		}

		if (target != CommandTarget.None)
		{
			return true;
		}

		// Nodes: a denied one first, then a neutral one.
		for (int pass = 0; pass < 2 && target == CommandTarget.None; pass++)
		{
			NodeHolder wanted = pass == 0 ? NodeHolder.GroundForce : NodeHolder.Neutral;
			for (int z = 0; zones != null && z < zones.Count; z++)
			{
				Zone candidate = zones.At(z);
				if (candidate.Kind != ZoneKind.ResourceNode || candidate.Holder != wanted)
				{
					continue;
				}

				float distance = Flat(squad.Centroid, candidate.Position);
				if (distance >= bestDistance || Targeted(CommandTarget.Zone, z, OwnerId.None)
					|| !Beats(squad.Strength, EnemyNear(contacts, tick, candidate.Position,
						candidate.RadiusMeters + _traits.ClusterMeters)))
				{
					continue;
				}

				bestDistance = distance;
				target = CommandTarget.Zone;
				zone = z;
				point = candidate.Position;
			}
		}

		if (target != CommandTarget.None || known)
		{
			return target != CommandTarget.None;
		}

		// Nothing known: legacy's sweep, one spawn at a time.
		int spawns = 0;
		for (int z = 0; zones != null && z < zones.Count; z++)
		{
			spawns += zones.At(z).Kind == ZoneKind.GroundSpawn ? 1 : 0;
		}

		if (spawns == 0)
		{
			return false;
		}

		int turn = (int)(tick / (uint)_traits.SweepIntervalTicks % (uint)spawns);
		for (int z = 0; z < zones.Count; z++)
		{
			if (zones.At(z).Kind != ZoneKind.GroundSpawn || turn-- != 0)
			{
				continue;
			}

			target = CommandTarget.Sweep;
			zone = z;
			point = zones.At(z).Position;
			return true;
		}

		return false;
	}

	private bool Beats(float strength, float estimate) => strength > 0f && strength >= _traits.AttackRatio * estimate;

	private bool Targeted(CommandTarget target, int zone, int owner)
	{
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (squad.Active && squad.Task == CommandTask.Attack && squad.Target == target
				&& (target == CommandTarget.Contact ? squad.TargetOwnerId == owner : squad.Zone == zone))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Where a squad stages: <see cref="CommanderTraits.StagingMeters"/> short of the
	/// target on its own side, past what the target's eyes reach; where it stands
	/// when it is already that near.
	/// </summary>
	public Vector3 Staging(Vector3 target, Vector3 centroid)
	{
		Vector3 away = centroid - target;
		away.Y = 0f;
		float distance = away.Length();
		if (distance <= _traits.StagingMeters + _traits.AssembleMeters)
		{
			return centroid;
		}

		Vector3 point = target + (away / distance * _traits.StagingMeters);
		point.Y = centroid.Y;
		return point;
	}

	// ---- fire teams (docs/ENGAGEMENT.md §4.5, E5) ----------------------------

	/// <summary>
	/// How much further apart than <see cref="SquadBoard.MergeRadiusMeters"/> neighbouring
	/// teams' attack points are at least, so the board never takes them for one order.
	/// </summary>
	public const float AttackPointMarginMeters = 0.5f;

	/// <summary>A team's attack point is at least this far inside a node's capture radius: an attack on the node is still one.</summary>
	public const float AttackPointInsideMeters = 1f;

	/// <summary>How much nearer than the separation two reachable staging points are before they are one axis: rounding is not.</summary>
	private const float ShareToleranceMeters = 0.01f;

	/// <summary>
	/// Under <see cref="Teams"/>, each assault given its target on this decision, alone or
	/// combined, goes as fire teams: split when a squad in it has more than
	/// <see cref="CommanderTraits.MaxTeamSize"/> on foot (<see cref="Split"/>), and, two teams
	/// or more, each team staged on an axis of its own round the target with an attack point
	/// of its own (<see cref="Axes"/>).
	/// </summary>
	private void FormTeams(in CommanderWorld world, ReadOnlySpan<CommandUnit> units, ZoneBoard zones)
	{
		if (!Teams)
		{
			return;
		}

		Array.Clear(_grouped);
		for (int s = 0; s < _squads.Length; s++)
		{
			ref CommandSquad squad = ref _squads[s];
			if (_grouped[s] || !squad.Active || squad.Task != CommandTask.Attack || squad.TaskTick != world.Tick)
			{
				continue;
			}

			int count = 0;
			for (int t = 0; t < _squads.Length; t++)
			{
				if (_squads[t].Active && _squads[t].Task == CommandTask.Attack && Together(s, t))
				{
					_group[count++] = t;
					_grouped[t] = true;
				}
			}

			count = Split(world.Tick, units, count);
			for (int k = 0; k < count; k++)
			{
				_grouped[_group[k]] = true;
			}

			Axes(zones, count);
		}
	}

	/// <summary>Units of a squad on foot: a heavy gunner and a sniper count, a tank and a technical do not.</summary>
	private static int OnFoot(in CommandSquad squad) => squad.Members - squad.Armour - squad.Scouts;

	private bool Grouped(int squad, int count)
	{
		for (int k = 0; k < count; k++)
		{
			if (_group[k] == squad)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Splits the assault in <see cref="_group"/>'s first <paramref name="count"/> slots into
	/// fire teams when a squad in it has more than <see cref="CommanderTraits.MaxTeamSize"/> on
	/// foot: the fewest teams of at most that many, as far as free slots go — one is left for
	/// the squad production forms next — their sizes one apart at most. The units on foot are
	/// dealt in their order across the assault's way, a contiguous block a team, then a heavy
	/// gunner moved to each team without one while another has two; a vehicle goes with the
	/// team nearest it. The garrison is never split and takes no one: it is a team of its own.
	/// Each team is an assault squad of its own, ready, with the task, and its strength at
	/// formation is its units' share of their squads'. Returns how many squads the assault
	/// is now, lowest slot first in <see cref="_group"/>.
	/// </summary>
	private int Split(uint tick, ReadOnlySpan<CommandUnit> units, int count)
	{
		int max = _traits.MaxTeamSize;
		int onFoot = 0;
		int slots = 0;
		int first = -1;
		bool over = false;
		for (int k = 0; k < count; k++)
		{
			int t = _group[k];
			if (t == GarrisonSlot)
			{
				continue;
			}

			int foot = OnFoot(_squads[t]);
			onFoot += foot;
			slots++;
			over |= foot > max;
			first = first < 0 ? t : first;
		}

		int free = 0;
		for (int s = GarrisonSlot + 1; s < _squads.Length; s++)
		{
			free += _squads[s].Active ? 0 : 1;
		}

		int teams = Math.Min((onFoot + max - 1) / max, slots + Math.Max(free - 1, 0));
		if (!over || teams < 2)
		{
			return count;
		}

		CommandSquad task = _squads[first];
		for (int k = 0; k < count; k++)
		{
			ref CommandSquad squad = ref _squads[_group[k]];
			_formationRatio[_group[k]] = squad.Strength > 0f ? squad.StrengthAtFormation / squad.Strength : 1f;
		}

		// The team slots: the assault's own, lowest first, then free ones.
		int n = 0;
		for (int k = 0; k < count && n < teams; k++)
		{
			if (_group[k] != GarrisonSlot)
			{
				_teamSlot[n++] = _group[k];
			}
		}

		while (n < teams)
		{
			_teamSlot[n++] = Ensure(FreeSlot(), CommandRole.Assault, tick);
		}

		// The units on foot, across the way from the target to them.
		Vector3 across = Across(task.TaskPoint, Centroid(units, count, onFootOnly: true));
		int dealt = 0;
		for (int i = 0; i < units.Length; i++)
		{
			int from = _unitSquad[i];
			if (from < 0 || from == GarrisonSlot || !Grouped(from, count) || units[i].Armour || units[i].Scout)
			{
				continue;
			}

			Vector3 d = units[i].Position - task.TaskPoint;
			_dealt[dealt] = i;
			_dealtKey[dealt] = (d.X * across.X) + (d.Z * across.Z);
			dealt++;
		}

		SortDealt(units, dealt);

		// Contiguous blocks, the first ones a unit larger.
		int size = dealt / teams;
		int larger = dealt % teams;
		Array.Clear(_teamGunners);
		for (int p = 0, team = 0, left = size + (larger > 0 ? 1 : 0); p < dealt; p++, left--)
		{
			if (left == 0)
			{
				team++;
				left = size + (team < larger ? 1 : 0);
			}

			_dealtTeam[p] = team;
			_teamGunners[team] += units[_dealt[p]].Gunner ? 1 : 0;
		}

		SpreadGunners(units, dealt, teams);

		// Strength at formation, centroids for the vehicles, and the units moved.
		Array.Clear(_teamFormation);
		Array.Clear(_teamSum);
		Array.Clear(_teamCount);
		for (int p = 0; p < dealt; p++)
		{
			int i = _dealt[p];
			int team = _dealtTeam[p];
			_teamFormation[team] += MathF.Max(units[i].Strength, 0f) * _formationRatio[_unitSquad[i]];
			_teamSum[team] += units[i].Position;
			_teamCount[team]++;
			Move(units, i, _teamSlot[team]);
		}

		for (int i = 0; i < units.Length; i++)
		{
			int from = _unitSquad[i];
			if (from < 0 || from == GarrisonSlot || !Grouped(from, count) || !(units[i].Armour || units[i].Scout))
			{
				continue;
			}

			int nearest = 0;
			float best = float.MaxValue;
			for (int team = 0; team < teams; team++)
			{
				float distance = _teamCount[team] > 0 ? Flat(units[i].Position, _teamSum[team] / _teamCount[team]) : float.MaxValue;
				if (distance < best)
				{
					best = distance;
					nearest = team;
				}
			}

			_teamFormation[nearest] += MathF.Max(units[i].Strength, 0f) * _formationRatio[from];
			Move(units, i, _teamSlot[nearest]);
		}

		// The assault's squads that are no team now are empty.
		for (int k = 0; k < count; k++)
		{
			int t = _group[k];
			bool kept = t == GarrisonSlot;
			for (int team = 0; team < teams && !kept; team++)
			{
				kept = _teamSlot[team] == t;
			}

			if (!kept)
			{
				Close(t);
			}
		}

		bool garrison = Grouped(GarrisonSlot, count);
		int lead = garrison ? GarrisonSlot : int.MaxValue;
		for (int team = 0; team < teams; team++)
		{
			lead = Math.Min(lead, _teamSlot[team]);
		}

		for (int team = 0; team < teams; team++)
		{
			ref CommandSquad squad = ref _squads[_teamSlot[team]];
			squad.Active = true;
			squad.Role = CommandRole.Assault;
			squad.Ready = true;
			squad.Task = task.Task;
			squad.Target = task.Target;
			squad.Zone = task.Zone;
			squad.TargetOwnerId = task.TargetOwnerId;
			squad.TaskPoint = task.TaskPoint;
			squad.TaskTick = task.TaskTick;
			squad.StagingPoint = task.StagingPoint;
			squad.StrengthAtFormation = _teamFormation[team];
			squad.Healable = task.Healable;
			squad.Short = false;
			squad.Depleted = false;
			squad.FallingBack = false;
		}

		count = 0;
		if (garrison)
		{
			_group[count++] = GarrisonSlot;
			_squads[GarrisonSlot].Lead = lead;
		}

		for (int s = GarrisonSlot + 1; s < _squads.Length; s++)
		{
			for (int team = 0; team < teams; team++)
			{
				if (_teamSlot[team] == s)
				{
					_group[count++] = s;
					_squads[s].Lead = lead;
				}
			}
		}

		Aggregate(units);
		return count;
	}

	/// <summary>
	/// Moves a heavy gunner from a team with two or more to the nearest team without one, in
	/// exchange for that team's rifleman nearest it, until no team has two while another has
	/// none.
	/// </summary>
	private void SpreadGunners(ReadOnlySpan<CommandUnit> units, int dealt, int teams)
	{
		while (true)
		{
			int from = -1;
			for (int team = 0; team < teams && from < 0; team++)
			{
				from = _teamGunners[team] >= 2 ? team : -1;
			}

			int to = -1;
			for (int team = 0; team < teams && from >= 0; team++)
			{
				if (_teamGunners[team] == 0 && (to < 0 || Math.Abs(team - from) < Math.Abs(to - from)))
				{
					to = team;
				}
			}

			if (from < 0 || to < 0)
			{
				return;
			}

			// The gunner at the end of its block nearer the other team, and the rifleman at
			// the end of the other's block nearer it.
			int gunner = -1;
			int rifleman = -1;
			for (int p = 0; p < dealt; p++)
			{
				int q = to > from ? p : dealt - 1 - p;
				if (_dealtTeam[q] == from && units[_dealt[q]].Gunner)
				{
					gunner = q;
				}

				if (rifleman < 0 && _dealtTeam[q] == to && !units[_dealt[q]].Gunner)
				{
					rifleman = q;
				}
			}

			_dealtTeam[gunner] = to;
			_dealtTeam[rifleman] = from;
			_teamGunners[from]--;
			_teamGunners[to]++;
		}
	}

	/// <summary>Insertion sort of the dealt units by their place across the way; ties to the lower id.</summary>
	private void SortDealt(ReadOnlySpan<CommandUnit> units, int dealt)
	{
		for (int p = 1; p < dealt; p++)
		{
			int unit = _dealt[p];
			float key = _dealtKey[p];
			int q = p - 1;
			while (q >= 0 && (_dealtKey[q] > key || (_dealtKey[q] == key && units[_dealt[q]].Id > units[unit].Id)))
			{
				_dealt[q + 1] = _dealt[q];
				_dealtKey[q + 1] = _dealtKey[q];
				q--;
			}

			_dealt[q + 1] = unit;
			_dealtKey[q + 1] = key;
		}
	}

	/// <summary>Puts a unit in another squad. <see cref="Aggregate"/> counts it there afterwards.</summary>
	private void Move(ReadOnlySpan<CommandUnit> units, int i, int squad)
	{
		int row = RowOf(units[i].Id);
		if (row >= 0)
		{
			_memberSquad[row] = (byte)squad;
		}

		_unitSquad[i] = squad;
	}

	/// <summary>The centroid of the units of the squads in <see cref="_group"/>'s first <paramref name="count"/>, outside the garrison.</summary>
	private Vector3 Centroid(ReadOnlySpan<CommandUnit> units, int count, bool onFootOnly)
	{
		Vector3 sum = Vector3.Zero;
		int n = 0;
		for (int i = 0; i < units.Length; i++)
		{
			int s = _unitSquad[i];
			if (s < 0 || s == GarrisonSlot || !Grouped(s, count) || (onFootOnly && (units[i].Armour || units[i].Scout)))
			{
				continue;
			}

			sum += units[i].Position;
			n++;
		}

		return n > 0 ? sum / n : Vector3.Zero;
	}

	/// <summary>
	/// Each squad of the assault in <see cref="_group"/>'s first <paramref name="count"/>, two
	/// or more, on an axis of its own (§4.5). The axes fan out round the target, centred on the
	/// bearing from it to the assault's centroid, <see cref="CommanderTraits.AxisSpreadRadians"/>
	/// apart, or more where the staging points would otherwise be nearer each other than
	/// <see cref="CommanderTraits.TeamSeparationMeters"/>, and never more than half round it.
	/// A team stages on its axis, as far from the target as the assault would have staged; it
	/// takes the axis on its side, in their order round the target, so no two cross; and its
	/// attack point is the target moved along its axis by
	/// <see cref="CommanderTraits.AttackOffsetShare"/> of the node's radius, or further where
	/// neighbours' points would be within <see cref="AttackPointMarginMeters"/> of the board's
	/// merge radius, but <see cref="AttackPointInsideMeters"/> inside the node at least. Its wave
	/// is its place in slot order.
	/// </summary>
	private void Axes(ZoneBoard zones, int count)
	{
		if (count < 2)
		{
			return;
		}

		ref CommandSquad first = ref _squads[_group[0]];
		Vector3 target = first.TaskPoint;
		Vector3 sum = Vector3.Zero;
		int members = 0;
		for (int k = 0; k < count; k++)
		{
			ref CommandSquad squad = ref _squads[_group[k]];
			sum += squad.Centroid * squad.Members;
			members += squad.Members;
		}

		if (members == 0)
		{
			return;
		}

		Vector3 centre = sum / members;
		Vector3 away = centre - target;
		away.Y = 0f;
		float distance = away.Length();
		Vector3 bearing = distance > 1e-3f ? away / distance : new Vector3(0f, 0f, 1f);

		float separation = _traits.TeamSeparationMeters;
		float radius = distance > _traits.StagingMeters + _traits.AssembleMeters ? _traits.StagingMeters : distance;
		radius = MathF.Max(radius, separation);
		float step = MathF.Max(_traits.AxisSpreadRadians,
			radius > 0f ? 2f * MathF.Asin(MathF.Min(separation / (2f * radius), 1f)) : 0f);
		if ((count - 1) * step > MathF.PI)
		{
			step = MathF.PI / (count - 1);
			radius = MathF.Max(radius, separation / (2f * MathF.Sin(step * 0.5f)));
		}

		float reach = first.Target is CommandTarget.Zone or CommandTarget.Sweep && zones != null && first.Zone >= 0
			&& first.Zone < zones.Count
			? zones.At(first.Zone).RadiusMeters
			: 0f;
		float half = MathF.Sin(step * 0.5f);
		float offset = MathF.Max(reach * _traits.AttackOffsetShare,
			half > 1e-3f ? (SquadBoard.MergeRadiusMeters + AttackPointMarginMeters) / (2f * half) : 0f);
		if (reach > 0f)
		{
			offset = MathF.Min(offset, MathF.Max(reach - AttackPointInsideMeters, 0f));
		}

		for (int k = 0; k < count; k++)
		{
			int t = _group[k];
			Vector3 d = _squads[t].Centroid - target;
			_bearingOrder[k] = t;
			_bearingKey[k] = MathF.Atan2((bearing.X * d.Z) - (bearing.Z * d.X), (bearing.X * d.X) + (bearing.Z * d.Z));
		}

		for (int p = 1; p < count; p++)
		{
			int t = _bearingOrder[p];
			float key = _bearingKey[p];
			int q = p - 1;
			while (q >= 0 && (_bearingKey[q] > key || (_bearingKey[q] == key && _bearingOrder[q] > t)))
			{
				_bearingOrder[q + 1] = _bearingOrder[q];
				_bearingKey[q + 1] = _bearingKey[q];
				q--;
			}

			_bearingOrder[q + 1] = t;
			_bearingKey[q + 1] = key;
		}

		for (int k = 0; k < count; k++)
		{
			float angle = (k - ((count - 1) * 0.5f)) * step;
			float cos = MathF.Cos(angle);
			float sin = MathF.Sin(angle);
			var axis = new Vector3((bearing.X * cos) - (bearing.Z * sin), 0f, (bearing.X * sin) + (bearing.Z * cos));

			Vector3 staging = target + (axis * radius);
			staging.Y = centre.Y;
			staging = Reachable?.Invoke(staging) ?? staging;
			Vector3 attack = axis * offset;

			// A team whose reachable staging point is on top of a neighbour's shares its axis.
			for (int j = 0; j < k; j++)
			{
				ref CommandSquad earlier = ref _squads[_bearingOrder[j]];
				if (Flat(earlier.StagingPoint, staging) < separation - ShareToleranceMeters)
				{
					staging = earlier.StagingPoint;
					attack = earlier.AttackOffset;
					break;
				}
			}

			ref CommandSquad team = ref _squads[_bearingOrder[k]];
			team.StagingPoint = staging;
			team.AttackOffset = attack;
			team.TaskPoint = target + attack;
		}

		for (int k = 0; k < count; k++)
		{
			_squads[_group[k]].Wave = k;
		}
	}

	/// <summary>The flat unit vector across the way from <paramref name="target"/> to <paramref name="from"/>, to the side a positive bearing turns to.</summary>
	private static Vector3 Across(Vector3 target, Vector3 from)
	{
		float x = from.X - target.X;
		float z = from.Z - target.Z;
		float length = MathF.Sqrt((x * x) + (z * z));
		return length > 1e-3f ? new Vector3(-z / length, 0f, x / length) : new Vector3(-1f, 0f, 0f);
	}

	/// <summary>A team's attack point on a contact that has moved: the contact, moved by the team's offset (E5). Always true.</summary>
	private static bool Offset(ref CommandSquad squad)
	{
		squad.TaskPoint += squad.AttackOffset;
		return true;
	}

	/// <summary>
	/// The garrison is a standing Defend Zone squad at home (§5.3), counted as the
	/// defence of the barracks zone it stands in, so that a threat there sends
	/// another squad only when the garrison is not enough. While home is quiet it may
	/// go out on a combined assault (<see cref="Combine"/>), which keeps it until the
	/// assault ends; the moment home is not quiet, it comes home.
	/// </summary>
	private void AssignGarrison(in CommanderWorld world, ZoneBoard zones, bool quiet)
	{
		ref CommandSquad garrison = ref _squads[GarrisonSlot];

		// Falling back from an assault it was losing: Retreat has it, as it has any squad.
		if (!garrison.Active || garrison.FallingBack || (garrison.Task == CommandTask.Attack && quiet))
		{
			return;
		}

		garrison.Task = CommandTask.Defend;
		garrison.Target = CommandTarget.Zone;
		garrison.Zone = HomeZone(world, zones);
		garrison.TargetOwnerId = OwnerId.None;
		garrison.TaskPoint = world.Home;
		garrison.Lead = -1;
		garrison.AttackOffset = Vector3.Zero;
		garrison.Wave = 0;
		garrison.HasAssembled = false;
	}

	/// <summary>The barracks zone the garrison stands in: held, and home inside it; -1 for none.</summary>
	private static int HomeZone(in CommanderWorld world, ZoneBoard zones)
	{
		int home = -1;
		float nearest = float.MaxValue;
		for (int z = 0; zones != null && z < zones.Count; z++)
		{
			Zone zone = zones.At(z);
			float distance = Flat(zone.Position, world.Home);
			if (zone.Kind == ZoneKind.Barracks && Held(zone) && distance <= zone.RadiusMeters && distance < nearest)
			{
				home = z;
				nearest = distance;
			}
		}

		return home;
	}

	/// <summary>
	/// Nothing threatens home, as Defend Zone counts a threat: its barracks is not
	/// contested, and the side remembers no enemy within
	/// <see cref="CommanderTraits.ThreatMeters"/> of it.
	/// </summary>
	private bool HomeQuiet(in CommanderWorld world, ZoneBoard zones, ContactMemory contacts)
	{
		int home = HomeZone(world, zones);
		return (home < 0 || !zones.At(home).Contested)
			&& EnemyNear(contacts, world.Tick, world.Home, _traits.ThreatMeters) <= 0f;
	}

	/// <summary>The scout patrols to the zone the side has gone longest without seeing.</summary>
	private void AssignScout(uint tick, ZoneBoard zones)
	{
		int s = FindRole(CommandRole.Scout);
		if (s < 0 || _squads[s].FallingBack)
		{
			return;
		}

		ref CommandSquad squad = ref _squads[s];
		int zone = ReconZone(tick, zones);
		if (zone >= 0 && (squad.Task != CommandTask.Recon || squad.Zone != zone))
		{
			Give(ref squad, CommandTask.Recon, CommandTarget.Zone, zone, OwnerId.None, zones.At(zone).Position, tick);
		}
	}

	/// <summary>
	/// Where the supply trucks stand (D2, H5), as one squad: with a depleted squad that
	/// healing will restore and that is out of its fight — one coming to them to heal,
	/// to meet it, or one still holding a zone, to heal it there; else at the staging
	/// point of the nearest attack — out of the target's sight, and never nearer it
	/// than a staging point would be — which its units come back to; else behind the
	/// nearest squad defending a zone away from home; else in reserve in front of home.
	/// Only where the side remembers no enemy within
	/// <see cref="CommanderTraits.SupplyStandoffMeters"/>: a truck is soft, and one sent
	/// to a squad that has only just broken contact is shot where the squad was.
	/// </summary>
	private void AssignSupply(in CommanderWorld world, ContactMemory contacts)
	{
		int s = FindRole(CommandRole.Supply);
		if (s < 0 || _squads[s].FallingBack)
		{
			return;
		}

		ref CommandSquad trucks = ref _squads[s];
		Vector3 point = Station(trucks.Centroid, world, contacts);
		if (trucks.Task != CommandTask.Supply)
		{
			Give(ref trucks, CommandTask.Supply, CommandTarget.None, -1, OwnerId.None, point, world.Tick);
		}
		else
		{
			trucks.TaskPoint = point;
		}
	}

	private Vector3 Station(Vector3 trucks, in CommanderWorld world, ContactMemory contacts)
	{
		for (int kind = 0; kind < 3; kind++)
		{
			int best = -1;
			float bestDistance = float.MaxValue;
			Vector3 bestPoint = Vector3.Zero;
			for (int s = 0; s < _squads.Length; s++)
			{
				ref CommandSquad squad = ref _squads[s];
				if (!squad.Active || !StationFor(kind, squad, trucks, world, out Vector3 point))
				{
					continue;
				}

				float distance = Flat(point, trucks);
				if (distance < bestDistance && EnemyNear(contacts, world.Tick, point, _traits.SupplyStandoffMeters) <= 0f)
				{
					best = s;
					bestDistance = distance;
					bestPoint = point;
				}
			}

			if (best >= 0)
			{
				return bestPoint;
			}
		}

		return Reserve(world);
	}

	/// <summary>
	/// Where the trucks would stand for <paramref name="squad"/>, by kind of station: 0,
	/// a depleted squad healing will restore, out of its fight and nearer the trucks
	/// than home, whatever its task — at it; 1, an attack — a staging distance back from
	/// its target; 2, a defence away from home — behind it.
	/// </summary>
	private bool StationFor(int kind, in CommandSquad squad, Vector3 trucks, in CommanderWorld world, out Vector3 point)
	{
		point = Vector3.Zero;
		switch (kind)
		{
			case 0:
				// One that home is nearer is going home (NearestSupply), so it is not met.
				if (squad.Role != CommandRole.Assault || !squad.Depleted || !squad.Healable || squad.FallingBack
					|| squad.Engaging > 0 || Flat(squad.Centroid, trucks) >= Flat(squad.Centroid, world.Home))
				{
					return false;
				}

				point = squad.Centroid;
				return true;

			case 1:
				if (squad.Task != CommandTask.Attack)
				{
					return false;
				}

				point = Behind(squad.TaskPoint, squad.StagingPoint, world.Home, _traits.StagingMeters);
				return true;

			default:
				if (squad.Role != CommandRole.Assault || squad.Task != CommandTask.Defend
					|| Flat(squad.TaskPoint, world.Home) <= _traits.ArriveMeters)
				{
					return false;
				}

				point = Behind(squad.TaskPoint, squad.TaskPoint, world.Home, _traits.SupplyStandoffMeters);
				return true;
		}
	}

	/// <summary>
	/// <paramref name="point"/> when it is at least <paramref name="meters"/> from
	/// <paramref name="target"/>; else the point that far from the target towards home,
	/// or home when home is nearer than that. A squad that staged where it stood staged
	/// in the fight, and a truck there dies in it.
	/// </summary>
	private static Vector3 Behind(Vector3 target, Vector3 point, Vector3 home, float meters)
	{
		if (Flat(point, target) >= meters - 0.5f)
		{
			return point;
		}

		Vector3 back = home - target;
		back.Y = 0f;
		float length = back.Length();
		return length > meters ? target + (back / length * meters) : home;
	}

	/// <summary>A node unseen for <see cref="CommanderTraits.ReconStaleTicks"/>, the stalest; else the stalest zone of any kind.</summary>
	private int ReconZone(uint tick, ZoneBoard zones)
	{
		if (zones == null)
		{
			return -1;
		}

		int node = zones.Stalest(ZoneKind.ResourceNode, tick);
		if (node >= 0 && zones.TicksSinceObserved(node, tick) >= (uint)_traits.ReconStaleTicks)
		{
			return node;
		}

		int best = -1;
		uint oldest = 0;
		for (int z = 0; z < zones.Count; z++)
		{
			uint age = zones.TicksSinceObserved(z, tick);
			if (!Held(zones.At(z)) && (best < 0 || age > oldest))
			{
				best = z;
				oldest = age;
			}
		}

		return best >= 0 ? best : node;
	}

	private static void Give(ref CommandSquad squad, CommandTask task, CommandTarget target, int zone, int owner,
		Vector3 point, uint tick)
	{
		squad.Task = task;
		squad.Target = target;
		squad.Zone = zone;
		squad.TargetOwnerId = owner;
		squad.TaskPoint = point;
		squad.TaskTick = tick;
		squad.Lead = -1;
		squad.AttackOffset = Vector3.Zero;
		squad.Wave = 0;
		squad.HasAssembled = false;
	}

	private static void Drop(ref CommandSquad squad)
	{
		squad.Task = CommandTask.None;
		squad.Target = CommandTarget.None;
		squad.Zone = -1;
		squad.TargetOwnerId = OwnerId.None;
		squad.Lead = -1;
		squad.AttackOffset = Vector3.Zero;
		squad.Wave = 0;
		squad.HasAssembled = false;
	}

	// ---- planning ----------------------------------------------------------

	/// <summary>The squad's facts and places into its context, then one tick of its planner.</summary>
	private void Plan(int s, in CommanderWorld world, ReadOnlySpan<CommandUnit> units)
	{
		ref CommandSquad squad = ref _squads[s];
		CommandContext context = _contexts[s];

		// A new task, or the same task somewhere else, is a new plan: an attack on a new
		// target stages again.
		if (_boundTask[s] != squad.Task || _boundZone[s] != squad.Zone || _boundOwner[s] != squad.TargetOwnerId
			|| _boundTarget[s] != squad.Target)
		{
			_planning.Reset(context);
			context.End();
			_boundTask[s] = squad.Task;
			_boundZone[s] = squad.Zone;
			_boundOwner[s] = squad.TargetOwnerId;
			_boundTarget[s] = squad.Target;
		}

		context.Tick = world.Tick;
		context.TaskPoint = squad.TaskPoint;
		context.TaskOwnerId = squad.TargetOwnerId;
		context.StagingPoint = squad.StagingPoint;
		bool assembled = Assembled(s, units);
		if (assembled && !squad.HasAssembled)
		{
			squad.HasAssembled = true;
			squad.AssembledTick = world.Tick;
		}

		context.Assembled = Waited(squad, world.Tick, assembled);
		context.FallbackPoint = squad.FallbackPoint;
		context.AtFallback = Flat(squad.Centroid, squad.FallbackPoint) <= _traits.ArriveMeters;
		context.HomePoint = world.Home;
		context.AtHome = Flat(squad.Centroid, world.Home) <= _traits.ArriveMeters;
		context.ReservePoint = Reserve(world);
		context.Healable = squad.Healable;
		context.SupplyPoint = NearestSupply(squad.Centroid, world.Home, units);
		context.Arrived = false;

		context.Sense(CommandFact.Task, (byte)squad.Task);
		context.Sense(CommandFact.FallingBack, squad.FallingBack);
		context.Sense(CommandFact.Depleted, squad.Depleted);
		context.Sense(CommandFact.Engaged, squad.Engaging > 0);

		_planning.Planner.Tick(_planning.Domain, context);

		if (context.Arrived)
		{
			// Merged on arrival (§5.3): its units go back to the pool, and the next
			// decision routes them — to a squad refilling, else the one forming. A
			// depleted squad that has reached home is merged the same way, rather than
			// holding a slot until production that may never come refills it.
			Dissolve(s, units);
		}
	}

	/// <summary>
	/// At least <see cref="CommanderTraits.AssembleShare"/> of the assault is at its
	/// staging point: of the squad, or of every squad in its combined assault, so that
	/// they strike on the same decision. Each unit is counted at its own squad's staging
	/// point: one for a combined assault, one a team for fire teams (E5).
	/// </summary>
	private bool Assembled(int s, ReadOnlySpan<CommandUnit> units)
	{
		int members = 0;
		int present = 0;
		for (int i = 0; i < units.Length; i++)
		{
			int squad = _unitSquad[i];
			if (squad < 0 || !Together(s, squad))
			{
				continue;
			}

			members++;
			if (Flat(units[i].Position, _squads[squad].StagingPoint) <= _traits.AssembleMeters)
			{
				present++;
			}
		}

		return members > 0 && present >= MathF.Ceiling(_traits.AssembleShare * members);
	}

	/// <summary>
	/// Whether a team strikes now (E-D6): when its assault is assembled; a later wave, under a
	/// <see cref="CommanderTraits.TeamStaggerTicks"/>, that many ticks a wave after its assault
	/// first was, whether or not it still is.
	/// </summary>
	private bool Waited(in CommandSquad squad, uint tick, bool assembled)
	{
		if (squad.Wave <= 0 || _traits.TeamStaggerTicks <= 0)
		{
			return assembled;
		}

		return squad.HasAssembled && tick - squad.AssembledTick >= (uint)(squad.Wave * _traits.TeamStaggerTicks);
	}

	/// <summary>
	/// The supply source nearest a point (D2): home — the first barracks' rally point,
	/// inside its ring — or a supply truck, whoever's it is; a truck heals a squad
	/// whoever gave it its orders.
	/// </summary>
	private static Vector3 NearestSupply(Vector3 from, Vector3 home, ReadOnlySpan<CommandUnit> units)
	{
		Vector3 best = home;
		float bestDistance = Flat(from, home);
		for (int i = 0; i < units.Length; i++)
		{
			float distance = units[i].Supply ? Flat(from, units[i].Position) : float.MaxValue;
			if (distance < bestDistance)
			{
				best = units[i].Position;
				bestDistance = distance;
			}
		}

		return best;
	}

	/// <summary>
	/// Where a squad with nothing to do waits: in front of home, towards the threat — or,
	/// while production is deployed forward, at the node it comes out at, which is where
	/// the units that will fill it arrive (docs/CONTROL_POINTS.md §3).
	/// </summary>
	private Vector3 Reserve(in CommanderWorld world)
	{
		if (world.HasMuster)
		{
			return world.Muster;
		}

		Vector3 towards = world.Threat - world.Home;
		towards.Y = 0f;
		float length = towards.Length();
		return length > 0.001f ? world.Home + (towards / length * _traits.ReserveOffsetMeters) : world.Home;
	}

	// ---- knowledge ---------------------------------------------------------

	/// <summary>
	/// The estimated enemy strength within <paramref name="radius"/> of a point: every
	/// contact the side remembers there, live or ghost, at its kind's weight times its
	/// health (§4.3).
	/// </summary>
	public float EnemyNear(ContactMemory contacts, uint tick, Vector3 point, float radius)
	{
		float strength = 0f;
		for (int i = 0; contacts != null && i < contacts.Count; i++)
		{
			if (!contacts.IsRemembered(i, tick))
			{
				continue;
			}

			KnownContact contact = contacts.At(i);
			if (Flat(contact.Position, point) <= radius)
			{
				strength += ForceRatio.Strength(_weights.Of(contact.Kind), contact.HealthFraction);
			}
		}

		return strength;
	}

	private static bool TryRemembered(ContactMemory contacts, int ownerId, uint tick, out Vector3 position)
	{
		int index = ownerId == OwnerId.None ? -1 : contacts?.IndexOf(ownerId) ?? -1;
		bool remembered = index >= 0 && contacts.IsRemembered(index, tick);
		position = remembered ? contacts.At(index).Position : Vector3.Zero;
		return remembered;
	}

	/// <summary>A node or barracks the side holds.</summary>
	private static bool Held(in Zone zone) =>
		zone.Kind != ZoneKind.GroundSpawn && zone.Holder == NodeHolder.Strategist;

	/// <summary>A node the side does not hold.</summary>
	private static bool Takeable(in Zone zone) =>
		zone.Kind == ZoneKind.ResourceNode && zone.Holder != NodeHolder.Strategist;

	private bool InRange(int squad) => squad >= 0 && squad < _squads.Length;

	private static float Flat(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return MathF.Sqrt((x * x) + (z * z));
	}
}
