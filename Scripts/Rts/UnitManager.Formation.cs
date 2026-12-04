using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// The engagement pacing's spacing, engine half (docs/ENGAGEMENT.md §4.5, E4): under
/// <c>--unit-pacing on</c>, a unit of a board squad with its micro-autonomy on walks on its
/// lane across the squad's way (<see cref="Formation"/>), and its cover searches keep it
/// <see cref="Formation.CoverSeparationMeters"/> from its squad-mates' spots and two to a
/// box. The drill's half is <see cref="SquadDrill.Paced"/>; its holders' turns are counted
/// here (<c>drill_cover</c>).
/// </summary>
public partial class UnitManager
{
	/// <summary>Reused by a spaced unit's cover search: its squad-mates' spots, apart from everyone else's.</summary>
	private readonly Vector3[] _squadCoverClaims = new Vector3[SimConfig.MaxUnits * 3];

	/// <summary>This round's lane points walked to, and those dropped inside a box or outside the leash (§4.5), for the log.</summary>
	private int _formationLanes;

	/// <inheritdoc cref="_formationLanes"/>
	private int _formationDrops;

	/// <summary>
	/// Whether a unit keeps its distance from its squad (§4.5): paced, a board squad of two
	/// or more counted, its micro-autonomy on, on foot. <paramref name="squad"/> is its slot.
	/// </summary>
	private bool SpacesSquad(Unit unit, out int squad)
	{
		squad = PacesFire && unit.Autonomy == MicroAutonomy.On && !(unit.Definition?.IsVehicle ?? false)
			? Squads.SquadOf(unit.UnitId)
			: -1;
		return squad >= 0 && _census.AliveIn(squad) >= 2;
	}

	/// <summary>
	/// Where a unit whose intent walks in formation (<see cref="UnitIntent.Formation"/>) goes:
	/// its lane across its squad's way to <paramref name="shared"/>, or <paramref name="own"/>
	/// — where its intent ends — when it does not space with its squad, when it is near
	/// enough to its own post, or when the lane's point is inside a cover box or outside its
	/// leash.
	/// </summary>
	private Vector3 InFormation(Unit unit, Vector3 own, Vector3 shared)
	{
		if (!SpacesSquad(unit, out int squad))
		{
			return own;
		}

		Vector3 centroid = _census.CentroidOf(squad);
		int count = _census.AliveIn(squad);
		int rank = Math.Max(_census.AcrossRank(squad, unit.UnitId, Formation.Across(centroid, shared)), 0);
		if (!Formation.TryPlace(unit.GlobalPosition, centroid, shared, own, rank, count, Formation.FormationMeters,
			Formation.LeadMeters, out Vector3 lane))
		{
			return own;
		}

		_formationLanes++;
		bool leashed = unit.Order.Kind is OrderKind.Defend or OrderKind.None;
		if (!Formation.Allows(lane, Cover, unit.Body.RadiusMeters, leashed, unit.Order.Anchor,
			unit.Traits.LeashRadiusMeters))
		{
			_formationDrops++;
			return own;
		}

		return lane;
	}

	/// <summary>
	/// <see cref="CoverClaims(Unit, Team)"/> for a unit spaced from its squad: everyone else's
	/// spots, and in <paramref name="mates"/> those of the other units of board squad
	/// <paramref name="squad"/>.
	/// </summary>
	private ReadOnlySpan<Vector3> CoverClaims(Unit self, Team team, int squad, out ReadOnlySpan<Vector3> mates)
	{
		int count = 0;
		int owned = 0;
		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			if (unit == self || !unit.IsAlive || unit.Team != team)
			{
				continue;
			}

			bool mate = Squads.SquadOf(unit.UnitId) == squad;
			Vector3[] into = mate ? _squadCoverClaims : _coverClaims;
			ref int at = ref mate ? ref owned : ref count;
			if (unit.HasCoverSpot && at < into.Length)
			{
				into[at++] = unit.CoverSpot;
			}

			if (unit.HasPeek && at < into.Length)
			{
				into[at++] = unit.Peek.Hide;
			}

			if (unit.HasDrillSpot && at < into.Length)
			{
				into[at++] = unit.DrillSpot;
			}
		}

		mates = _squadCoverClaims.AsSpan(0, owned);
		return _coverClaims.AsSpan(0, count);
	}

	/// <summary>
	/// A cover search for <paramref name="unit"/> with the side's claims: spaced from its
	/// squad (§4.5) when it keeps its distance, as before otherwise.
	/// </summary>
	private bool FindUnitCover(Unit unit, in CoverQuery query, out CoverSpot spot)
	{
		if (!SpacesSquad(unit, out int squad))
		{
			return Cover.TryFindSpot(query, CoverClaims(unit, unit.Team), out spot);
		}

		CoverQuery spaced = query;
		spaced.SquadSeparationMeters = Formation.CoverSeparationMeters;
		spaced.SquadPerBox = Formation.CoverPerBox;
		ReadOnlySpan<Vector3> others = CoverClaims(unit, unit.Team, squad, out ReadOnlySpan<Vector3> mates);
		return Cover.TryFindSpot(spaced, others, mates, out spot);
	}

	/// <summary>The lane points counted at the last report, so a quiet stretch prints nothing.</summary>
	private int _formationReported;

	/// <summary>
	/// The round's formation so far on the log, every 30 s while it grows (§4.5: how often a
	/// lane's point is dropped). <paramref name="reset"/> prints it once more and starts again.
	/// </summary>
	private void ReportFormation(uint tick, bool reset = false)
	{
		if ((reset || tick % (SimConfig.TickRate * 30) == 0) && _formationLanes != _formationReported)
		{
			GD.Print($"[pacing] formation at tick {tick}: {_formationLanes} lane points walked to, {_formationDrops}"
				+ " dropped (inside a cover box or outside the leash)");
			_formationReported = _formationLanes;
		}

		if (reset)
		{
			_formationLanes = 0;
			_formationDrops = 0;
			_formationReported = 0;
		}
	}

	// ---- the drill's holders, counted (drill_cover) -----------------------------------

	/// <summary>Per board squad: a stretch of covering fire under one bound serial is open, and its serial.</summary>
	private readonly bool[] _coverOpen = new bool[SquadBoard.DefaultSquads];

	/// <inheritdoc cref="_coverOpen"/>
	private readonly int[] _coverSerial = new int[SquadBoard.DefaultSquads];

	/// <summary>Per board squad, the members that held in the open stretch; whether each fired while holding, and was told to cover.</summary>
	private readonly ushort[,] _coverHolders = new ushort[SquadBoard.DefaultSquads, SimConfig.MaxUnits];

	/// <inheritdoc cref="_coverHolders"/>
	private readonly bool[,] _coverFired = new bool[SquadBoard.DefaultSquads, SimConfig.MaxUnits];

	/// <inheritdoc cref="_coverHolders"/>
	private readonly bool[,] _coverTold = new bool[SquadBoard.DefaultSquads, SimConfig.MaxUnits];

	/// <summary>
	/// Per board squad and holder, from when its rounds count as fired while holding: one scan
	/// (<see cref="SimConfig.UnitTargetRefreshTicks"/>) after the decision it was first seen
	/// holding on, as a unit reads its drill's task on its own scan.
	/// </summary>
	private readonly uint[,] _coverSince = new uint[SquadBoard.DefaultSquads, SimConfig.MaxUnits];

	/// <inheritdoc cref="_coverHolders"/>
	private readonly int[] _coverCount = new int[SquadBoard.DefaultSquads];

	/// <summary>
	/// On a squad's drill decision: in a bound, the grenades or the rush, each holder is
	/// noted, and while it still holds, whether it has fired since it read that it holds; a
	/// new serial, or the end of covering, closes the stretch onto the stream
	/// (<c>drill_cover</c>). A round it fires once it holds no more — rushing, bounding — is
	/// not counted.
	/// </summary>
	private void CountDrillCover(int squad, uint tick, DrillPhase phase)
	{
		if (squad < 0 || squad >= _coverOpen.Length)
		{
			return;
		}

		bool covering = phase is DrillPhase.Bound or DrillPhase.Grenades or DrillPhase.Rush;
		int serial = covering ? _drill.ContextOf(squad)?.Intent.BoundSerial ?? 0 : 0;
		if (_coverOpen[squad] && (!covering || serial != _coverSerial[squad]))
		{
			CloseDrillCover(squad, tick);
		}

		if (!covering)
		{
			return;
		}

		if (!_coverOpen[squad])
		{
			_coverOpen[squad] = true;
			_coverSerial[squad] = serial;
			_coverCount[squad] = 0;
		}

		ReadOnlySpan<DrillDirective> directives = _drill.Board.DirectivesOf(squad);
		for (int i = 0; i < directives.Length; i++)
		{
			if (directives[i].Task != DrillTask.Hold || Find(directives[i].UnitId) is not { } unit)
			{
				continue;
			}

			int k = 0;
			while (k < _coverCount[squad] && _coverHolders[squad, k] != unit.UnitId)
			{
				k++;
			}

			if (k == _coverCount[squad])
			{
				if (k == SimConfig.MaxUnits)
				{
					continue;
				}

				_coverHolders[squad, k] = unit.UnitId;
				_coverFired[squad, k] = false;
				_coverTold[squad, k] = false;
				_coverSince[squad, k] = tick + (uint)SimConfig.UnitTargetRefreshTicks;
				_coverCount[squad]++;
			}

			_coverTold[squad, k] |= directives[i].Covers;
			_coverFired[squad, k] |= unit.LastShotTick != 0 && unit.LastShotTick >= _coverSince[squad, k];
		}
	}

	private void CloseDrillCover(int squad, uint tick)
	{
		_coverOpen[squad] = false;
		int holders = _coverCount[squad];
		if (holders == 0)
		{
			return;
		}

		int fired = 0;
		int told = 0;
		for (int k = 0; k < holders; k++)
		{
			fired += _coverFired[squad, k] ? 1 : 0;
			told += _coverTold[squad, k] ? 1 : 0;
		}

		int over = Math.Max(fired - ((holders + 1) / 2), 0);
		AgentEventBus.Emit(AgentEventKind.DrillCover, tick, squad, _coverSerial[squad], holders, fired, over, told);
	}

	/// <summary>A new round: no stretch is open.</summary>
	private void ResetDrillCover()
	{
		Array.Clear(_coverOpen);
		Array.Clear(_coverCount);
	}
}
