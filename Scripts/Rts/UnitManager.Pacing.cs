using Gdpyr.Core;
using Gdpyr.Match;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// Engagement pacing (docs/ENGAGEMENT.md): the switch, and E0's counters.
///
/// The switch, <c>--unit-pacing on|off</c> else the game mode's <c>UnitPacing</c>, is
/// resolved once for the server. E0 adds it and nothing reads it yet; each later phase
/// tests <see cref="PacesFire"/>.
///
/// The counters measure what the plan sets out to change, with the switch either way:
/// per ground player life, the unit rounds that hit them, went close by and were fired at
/// them, how many units had a line to them at once, and how soon after being seen the
/// first round and the first hit came (<c>fire_taken</c>); grenade volleys
/// (<c>grenade_volley</c>); how a squad stands when it fights (<c>squad_spacing</c>);
/// each unit's rounds fired and trigger time, so its rate, its rounds per life and whether
/// it died dry, and how long it fought, crouched and in cover (<c>unit_fire</c>); and trips for
/// rounds alone (<c>ammo_trip</c>). Under <c>--bot-ai htn</c> only (§3 rule 1); no ray, and
/// nothing a person feels: they are written to the agent stream and read by the harness.
/// </summary>
public partial class UnitManager
{
	private bool _pacingResolved;

	private readonly FireTakenBook _fireTaken = new();
	private readonly GrenadeVolleys _volleys = new();
	private readonly SquadContactBook _squadContacts = new(SquadBoard.DefaultSquads);
	private readonly Vector3[] _spacingAt = new Vector3[SimConfig.MaxUnits];
	private readonly bool[] _spacingEngaged = new bool[SimConfig.MaxUnits];
	private readonly int[] _spacingScratch = new int[SimConfig.MaxUnits];
	private readonly ushort[] _spacingMembers = new ushort[SimConfig.MaxUnits];

	/// <summary>
	/// Whether the strategist side's units pace their fire, spacing and ammunition
	/// (docs/ENGAGEMENT.md §4): <c>--unit-pacing</c>, else the game mode's, else off.
	/// Authority only; a client never needs it.
	/// </summary>
	public UnitPacing Pacing { get; private set; } = UnitPacingNames.Default;

	/// <summary>The pacing applies: on, and units that plan (§3 rule 1).</summary>
	public bool PacesFire => _planning != null && Pacing == UnitPacing.On;

	/// <summary>Whether E0's counters run: under <c>--bot-ai htn</c>, on the authority.</summary>
	public bool CountsPacing => _planning != null;

	/// <summary>
	/// Resolves the switch once, on the authority, as <see cref="EnsureAutonomy"/> does the
	/// autonomy default: not latched before the round's game mode is there to read.
	/// </summary>
	private void EnsurePacing()
	{
		if (_pacingResolved)
		{
			return;
		}

		GameModeDefinition gameMode = CombatManager.Instance?.GameMode;
		if (gameMode == null)
		{
			Pacing = UnitPacingNames.Resolve(Bootstrap.Options?.UnitPacing, null);
			return;
		}

		_pacingResolved = true;
		Pacing = UnitPacingNames.Resolve(Bootstrap.Options?.UnitPacing, gameMode.UnitPacing);
		GD.Print($"[rts] unit pacing {UnitPacingNames.Name(Pacing)} (docs/ENGAGEMENT.md)");
	}

	// ---- E0 counters ------------------------------------------------------------

	/// <summary>A unit round struck ground player <paramref name="peerId"/>. From <c>CombatManager</c>.</summary>
	public void CountUnitHit(int peerId, uint tick) => _fireTaken.NoteHit(peerId, tick);

	/// <summary>
	/// Ground bot <paramref name="peerId"/>'s plan holds it suppressed this tick, down behind
	/// its wall or not (docs/ENGAGEMENT.md §5 E8). From <c>BotDirector</c>.
	/// </summary>
	public void CountSuppressed(int peerId, bool ducking)
	{
		if (CombatManager.Instance?.Find(peerId) is { IsAlive: true })
		{
			_fireTaken.NoteSuppressed(peerId, ducking);
		}
	}

	/// <summary>A unit round went close by ground player <paramref name="peerId"/> and did not hit them.</summary>
	public void CountUnitNearMiss(int peerId, uint tick) => _fireTaken.NoteNearMiss(peerId, tick);

	/// <summary>
	/// A unit grenade came to rest within <see cref="GrenadeVolleys.RadiusMeters"/> of
	/// ground player <paramref name="peerId"/> at <paramref name="point"/>: a
	/// <c>grenade_volley</c> when another did within the window before it.
	/// </summary>
	public void CountUnitGrenadeNear(int peerId, Vector3 point, uint tick)
	{
		int grenades = _volleys.Land(peerId, tick);
		if (grenades >= 2)
		{
			AgentEventBus.Emit(AgentEventKind.GrenadeVolley, tick, peerId, grenades, 0, point.X, point.Z);
		}
	}

	/// <summary>
	/// A tick a unit had the trigger to pull by the rule before docs/ENGAGEMENT.md: something to
	/// fire at, engaging, standing, rounds left. Its rate of fire is rounds over these.
	/// </summary>
	private static void CountTrigger(Unit unit) => unit.FireTally.Trigger();

	/// <summary>A unit fired a round. Counted against its target when that is a player.</summary>
	private void CountRoundFired(Unit unit, uint tick)
	{
		unit.FireTally.Fired();
		if (_planning != null && OwnerId.IsPeer(unit.TargetOwnerId))
		{
			_fireTaken.NoteRound(OwnerId.PeerOf(unit.TargetOwnerId), tick);
		}
	}

	/// <summary>A unit died: the last record of what it fired in its life, and whether it had anything left.</summary>
	private void CountUnitDeath(Unit unit, uint tick)
	{
		if (_planning == null)
		{
			return;
		}

		EmitUnitFire(unit, tick, dead: true);
	}

	/// <summary>
	/// <c>end</c>: 0 alive, 1 dead with rounds left, 2 dead and dry. With it a <c>cover_rhythm</c>
	/// once the unit has kept the rhythm (docs/ENGAGEMENT.md §4.3).
	/// </summary>
	private static void EmitUnitFire(Unit unit, uint tick, bool dead)
	{
		AgentEventBus.Emit(AgentEventKind.UnitFire, tick, unit.UnitId, unit.DefinitionId, unit.FireTally.RoundsFired,
			unit.FireTally.TriggerSeconds, unit.FireTally.EngagedSeconds, unit.FireTally.CrouchedSeconds,
			dead ? (unit.IsDry ? 2 : 1) : 0, unit.FireTally.CoverSeconds);
		if (unit.FireTally.KeptRhythm)
		{
			AgentEventBus.Emit(AgentEventKind.CoverRhythm, tick, unit.UnitId, unit.DefinitionId, unit.FireTally.LeftDown,
				unit.FireTally.RhythmSeconds, unit.FireTally.RhythmCrouchedSeconds);
		}
	}

	/// <summary>
	/// A tick a planning unit fought: engaging, on the field. Crouched is its posture; in
	/// cover is its plan's own word for it, a spot it stands in that still hides it from the
	/// fight or from the fire (<see cref="CoverState.In"/>); the rhythm, that it kept the
	/// cover rhythm this tick (docs/ENGAGEMENT.md §4.3).
	/// </summary>
	private static void CountEngaged(Unit unit)
	{
		if (unit.Plan == null || unit.State != UnitStateId.Engaging)
		{
			return;
		}

		bool inCover = unit.Plan.Get(UnitFact.Cover) == (byte)CoverState.In
			|| unit.Plan.Get(UnitFact.FireCover) == (byte)CoverState.In;
		unit.FireTally.Engaged(unit.Posture == UnitPosture.Crouched, inCover, unit.Rhythm);
	}

	/// <summary>
	/// A unit's plan feels a window of fire on <paramref name="tick"/>: once a window, a
	/// <c>fire_felt</c> with how long after the window's first round (docs/ENGAGEMENT.md §4.6).
	/// </summary>
	private static void CountFireFelt(Unit unit, FireKind kind, uint tick)
	{
		if (unit.HasFeltFire && unit.FeltWindowTick == unit.Fire.FirstTick)
		{
			return;
		}

		unit.HasFeltFire = true;
		unit.FeltWindowTick = unit.Fire.FirstTick;
		float delay = (tick - unit.Fire.FirstTick) / (float)SimConfig.TickRate;
		AgentEventBus.Emit(AgentEventKind.FireFelt, tick, unit.UnitId, unit.DefinitionId, (int)kind, delay,
			unit.GlobalPosition.X, unit.GlobalPosition.Z);
	}

	/// <summary>
	/// A unit's plan has just set off for resupply (<see cref="UnitGoal.Resupply"/>): a trip
	/// for its rounds alone when its health is not a reason to go (docs/ENGAGEMENT.md §4.4).
	/// The health band is not that test: it is back to ok before health reaches
	/// <see cref="UnitPlanTraits.ResupplyDoneFraction"/>, and below that a unit with every
	/// round still goes. A trip for rounds alone is one with health at or above that fraction
	/// and rounds short of full.
	/// </summary>
	private void CountResupplyTrip(Unit unit, UnitContext plan, uint tick)
	{
		if (HealthFraction(unit) >= plan.Traits.ResupplyDoneFraction
			&& !Ammunition.IsFull(unit.Rounds, unit.FullRounds))
		{
			AgentEventBus.Emit(AgentEventKind.AmmoTrip, tick, unit.UnitId, unit.DefinitionId, unit.Rounds,
				unit.GlobalPosition.X, unit.GlobalPosition.Z);
		}
	}

	/// <summary>
	/// After every unit has scanned, moved and fired this tick: the units with a line to each
	/// ground player, every life that is due reported, and each squad in contact sampled.
	/// </summary>
	private void CountPacing(uint tick)
	{
		if (_planning == null)
		{
			return;
		}

		// A line, for the count, is a unit's target this tick from its last scan: no ray
		// of its own (§3 rule 4).
		_fireTaken.BeginLines();
		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			if (unit.IsOnField && OwnerId.IsPeer(unit.TargetOwnerId))
			{
				_fireTaken.AddLine(OwnerId.PeerOf(unit.TargetOwnerId), tick);
			}

			if (unit.IsOnField)
			{
				CountEngaged(unit);
			}

			if (unit.IsAlive && unit.FireTally.TakeDue(tick))
			{
				EmitUnitFire(unit, tick, dead: false);
			}

			if (unit.IsAlive && unit.FireTally.WentDry(unit.IsDry))
			{
				AgentEventBus.Emit(AgentEventKind.UnitDry, tick, unit.UnitId, unit.DefinitionId, unit.FullRounds,
					unit.FireTally.RoundsFired, unit.GlobalPosition.X, unit.GlobalPosition.Z);
			}
		}

		_fireTaken.EndLines(tick);

		CombatManager combat = CombatManager.Instance;
		for (int slot = 0; slot < _fireTaken.Slots; slot++)
		{
			FireTakenLife open = _fireTaken.At(slot);
			if (!open.Open)
			{
				continue;
			}

			bool alive = combat?.Find(open.PeerId) is { IsAlive: true };
			if (_fireTaken.TakeDue(slot, tick, alive, out FireTakenLife life))
			{
				AgentEventBus.Emit(AgentEventKind.FireTaken, tick, life.PeerId, life.Hits, life.NearMisses,
					life.SeenToHitSeconds, life.SeenToRoundSeconds, life.MostLines, life.RoundsAt, life.StartTick);
				if (life.SuppressedTicks > 0)
				{
					AgentEventBus.Emit(AgentEventKind.GroundSuppressed, tick, life.PeerId, 0, 0,
						life.SuppressedSeconds, life.DuckingSeconds, life.StartTick);
				}
			}
		}

		CountSquadSpacing(tick);
		ReportFormation(tick);
	}

	/// <summary>Each board squad with a member engaging: on its first contact, then once a second.</summary>
	private void CountSquadSpacing(uint tick)
	{
		for (int s = 0; s < Squads.Capacity; s++)
		{
			Squad squad = Squads.At(s);
			if (!squad.Active)
			{
				continue;
			}

			int listed = Squads.MembersOf(s, _spacingMembers);
			int members = 0;
			int engaged = 0;
			for (int m = 0; m < listed; m++)
			{
				Unit unit = Find(_spacingMembers[m]);
				if (unit == null || !unit.IsOnField || unit.IsAircraft)
				{
					continue;
				}

				_spacingAt[members] = unit.GlobalPosition;
				_spacingEngaged[members] = unit.State == UnitStateId.Engaging;
				engaged += _spacingEngaged[members] ? 1 : 0;
				members++;
			}

			if (members == 0 || !_squadContacts.Due(s, squad.FormedTick, engaged > 0, tick, out bool first))
			{
				continue;
			}

			int largest = SquadSpacing.LargestGroup(new System.ReadOnlySpan<Vector3>(_spacingAt, 0, members),
				SquadSpacing.GroupMeters, _spacingScratch);
			float nearest = SquadSpacing.MeanNearest(new System.ReadOnlySpan<Vector3>(_spacingAt, 0, members),
				new System.ReadOnlySpan<bool>(_spacingEngaged, 0, members));
			AgentEventBus.Emit(AgentEventKind.SquadSpacing, tick, s, members, largest, nearest, engaged,
				first ? 1f : 0f);
		}
	}

	/// <summary>A new round: nobody has been fired at, and no squad has met anybody.</summary>
	private void ResetPacing()
	{
		ReportFormation(0, reset: true);
		_fireTaken.Clear();
		_volleys.Clear();
		_squadContacts.Clear();
	}
}
