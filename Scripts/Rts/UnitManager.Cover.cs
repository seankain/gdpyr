using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// The cover board's engine half (docs/COVER.md §4): the map's cover boxes, read
/// once when the map is up, and every finished sandbag wall, mirrored once a tick.
/// Server-only, like every planner that reads it.
/// </summary>
public partial class UnitManager
{
	/// <summary>Map nodes in this group are cover: a <c>CSGBox3D</c> by its size and transform.</summary>
	public const string CoverGroup = "cover";

	/// <summary>
	/// Where a body can stand behind something on the field (docs/COVER.md). The
	/// map's boxes and the finished sandbag walls, either side's: cover is cover.
	/// Server-side; read by the ground bots, the units and the computer strategist.
	/// </summary>
	public CoverBoard Cover { get; } = new();

	/// <summary>Reused by every unit's cover search: the spots other units have taken, behind cover, to hide in and in a drill.</summary>
	private readonly Vector3[] _coverClaims = new Vector3[SimConfig.MaxUnits * 3];

	/// <summary>
	/// Reads the map's cover boxes onto the board. Only boxes: a <c>CSGBox3D</c>'s
	/// size scaled by its transform, turned by its yaw. A box that is tilted is
	/// read as though it were not, which is the same cut <see cref="StructurePose"/>
	/// makes — nothing here is built on a slope.
	/// </summary>
	private void CollectCover()
	{
		Cover.ClearLevel();
		int skipped = 0;
		foreach (Node node in GetTree().GetNodesInGroup(CoverGroup))
		{
			if (node is not CsgBox3D box)
			{
				skipped++;
				continue;
			}

			Basis basis = box.GlobalBasis;
			Vector3 size = box.Size * basis.Scale;
			float yaw = Mathf.Atan2(basis.Z.X, basis.Z.Z);
			if (Cover.AddLevel(box.GlobalPosition, yaw, size) < 0)
			{
				skipped++;
			}
		}

		GD.Print($"[cover] {Cover.LevelCount} boxes from the map"
			+ (skipped > 0 ? $", {skipped} in the '{CoverGroup}' group not read" : string.Empty));
	}

	/// <summary>
	/// Every structure slot onto the board as it stands this tick: a finished
	/// sandbag wall is cover, anything else — a site still going up, rubble, a
	/// pillbox that shoots whoever stands behind it — is not.
	/// </summary>
	private void SyncStructureCover()
	{
		for (int slot = 0; slot < _structures.Length; slot++)
		{
			Structure structure = _structures[slot];
			if (structure == null || !structure.IsBuilt || structure.IsDestroyed
				|| structure.Kind != StructureKinds.SandbagWall || structure.Definition == null)
			{
				Cover.ClearStructure(slot);
				continue;
			}

			Cover.SetStructure(slot, structure.Pose.Base, structure.Pose.Yaw, structure.Definition.BodySize);
		}
	}

	/// <summary>
	/// A cover search for one unit against a threat standing at <paramref name="threat"/>:
	/// its own body's numbers, and the spots every other unit on its side has taken. The
	/// body a box must hide is the one it has now, crouched or standing
	/// (docs/TACTICS.md §5.8); the eye it fires from is its standing one, as it stands to
	/// shoot.
	/// </summary>
	private CoverQuery UnitCoverQuery(Unit unit, Vector3 threat, bool mustFire, float searchMeters)
	{
		UnitBody body = unit.Body;
		return new CoverQuery
		{
			From = unit.GlobalPosition,
			Threat = threat,
			ThreatEyeMeters = CoverThreatEyeMeters,
			ThreatAimMeters = CoverThreatChestMeters,
			SearchMeters = searchMeters,
			BodyRadiusMeters = body.RadiusMeters,
			ProtectMeters = body.ProtectMeters(unit.Posture),
			EyeMeters = body.EyeHeight(UnitPosture.Standing),
			MustFire = mustFire,
			MinThreatMeters = mustFire ? CoverMinThreatMeters : 0f,
			MaxThreatMeters = mustFire ? unit.Traits.EngageRangeMeters : 0f,
		};
	}

	/// <summary>
	/// Where the units of <paramref name="team"/> other than <paramref name="self"/> have taken
	/// cover, where its marksmen hide (docs/TACTICS.md §5.3), and where its squads' drills
	/// send them (§5.5).
	/// </summary>
	private ReadOnlySpan<Vector3> CoverClaims(Unit self, Team team)
	{
		int count = 0;
		for (int i = 0; i < _ordered.Count && count < _coverClaims.Length - 2; i++)
		{
			Unit unit = _ordered[i];
			if (unit == self || !unit.IsAlive || unit.Team != team)
			{
				continue;
			}

			if (unit.HasCoverSpot)
			{
				_coverClaims[count++] = unit.CoverSpot;
			}

			if (unit.HasPeek)
			{
				_coverClaims[count++] = unit.Peek.Hide;
			}

			if (unit.HasDrillSpot && count < _coverClaims.Length)
			{
				_coverClaims[count++] = unit.DrillSpot;
			}
		}

		return _coverClaims.AsSpan(0, count);
	}

	/// <summary>
	/// Keeps a unit's spot against the query's threat while the box beside it
	/// still hides it from there and it is still within reach; otherwise finds the
	/// best one nobody else has — under <c>--unit-pacing on</c>, apart from its squad
	/// (<see cref="FindUnitCover"/>). Returns false, and lets the claim go, when there is
	/// none. A kept spot is what stops a squad shuffling between walls every scan.
	/// </summary>
	private bool UpdateUnitCover(Unit unit, in CoverQuery query, out CoverSpot spot)
	{
		if (unit.HasCoverSpot)
		{
			int box = Cover.ProtectingBox(unit.CoverSpot, query);
			if (box >= 0 && KeepsSpot(box, unit.CoverSpot, query))
			{
				spot = new CoverSpot { Position = unit.CoverSpot, Object = box, Low = IsLow(box, query) };
				return true;
			}
		}

		if (FindUnitCover(unit, query, out spot))
		{
			unit.HasCoverSpot = true;
			unit.CoverSpot = spot.Position;
			return true;
		}

		unit.HasCoverSpot = false;
		return false;
	}

	/// <summary>
	/// Whether a spot already taken behind box <paramref name="box"/> still does: within
	/// reach of the body, and — for a spot to fight from — still in the fight's range
	/// with a box low enough to fire over.
	/// </summary>
	private bool KeepsSpot(int box, Vector3 at, in CoverQuery query)
	{
		if (Flat(at, query.From) > query.SearchMeters)
		{
			return false;
		}

		if (!CoverBoard.OnTheWay(at, query))
		{
			return false;
		}

		if (!query.MustFire)
		{
			return true;
		}

		float range = Flat(at, query.Threat);
		return IsLow(box, query) && range >= query.MinThreatMeters
			&& (query.MaxThreatMeters <= 0f || range <= query.MaxThreatMeters);
	}

	private bool IsLow(int box, in CoverQuery query) =>
		Cover.HeightOf(box) <= query.EyeMeters - CoverBoard.FireClearanceMeters;

	/// <summary>
	/// The unit's spot behind cover from where it was fired upon (docs/TACTICS.md §5.1), on
	/// its scan, when it is one that reacts: micro-autonomy on, a doctrine, rounds in the
	/// window, an order it reacts under, and nothing of its own to fight from cover. A low
	/// wall it can fire over within <see cref="ReactCoverSearchMeters"/>, else anything
	/// that hides it within <see cref="ReactHideSearchMeters"/>; on its way when its order
	/// goes somewhere. A unit that must stand on a point does not leave it for one.
	/// </summary>
	private bool SenseFireCover(Unit unit, UnitContext plan, in UnitOrder order, uint tick, bool objective,
		Vector3 point, bool holds)
	{
		plan.HasFireCoverPoint = false;
		plan.FireCoverLow = false;
		bool reacts = unit.Autonomy == MicroAutonomy.On && unit.Traits.Doctrine != UnitDoctrine.None
			&& Cover.Count > 0 && FiredUpon.IsRecent(unit.Fire, tick)
			&& order.Kind is not (OrderKind.Build or OrderKind.Embark or OrderKind.Unload)
			&& (unit.TargetOwnerId == OwnerId.None || UnitContext.FightsOnTheWay(order.Kind))
			&& !(objective && holds) && !UnitContext.MovesInDrill((DrillTask)plan.Get(UnitFact.DrillTask));
		if (!reacts)
		{
			return false;
		}

		// Never round a box towards the fire: the walk to such a spot is down the line of it.
		CoverQuery query = UnitCoverQuery(unit, FiredFromFeet(unit), mustFire: true, ReactCoverSearchMeters);
		query.MinThreatMeters = 0f;
		query.MaxThreatMeters = 0f;
		query.StaySameSide = true;
		if (UnitContext.GoesSomewhere(order.Kind))
		{
			query.HasToward = true;
			query.Toward = OrderToward(plan, order, objective, point);
			query.MaxBackMeters = ReactBackMeters;
			query.MaxOffLineMeters = ReactOffLineMeters;
		}

		if (!UpdateUnitCover(unit, query, out CoverSpot spot))
		{
			query.MustFire = false;
			query.SearchMeters = ReactHideSearchMeters;
			if (!UpdateUnitCover(unit, query, out spot))
			{
				return false;
			}
		}

		plan.HasFireCoverPoint = true;
		plan.FireCoverPoint = spot.Position;
		plan.FireCoverLow = spot.Low;
		return true;
	}

	/// <summary>
	/// Where an order that goes somewhere (<see cref="UnitContext.GoesSomewhere"/>) is
	/// going now: the point it attacks, the end of the patrol it walks to, the advance's
	/// next point, or the move's target.
	/// </summary>
	private static Vector3 OrderToward(UnitContext plan, in UnitOrder order, bool objective, Vector3 point) =>
		objective ? point
		: order.Kind == OrderKind.Patrol && order.Returning ? order.Anchor
		: order.Kind == OrderKind.Attack ? plan.AdvancePoint
		: order.Target;

	/// <summary>The feet of whoever fired the latest round at the unit, as it reckons it: a standing body's eye below where the round came from.</summary>
	private static Vector3 FiredFromFeet(Unit unit) => unit.Fire.Origin + (Vector3.Down * CoverThreatEyeMeters);

	/// <summary>The board and its use, for the debug HUD: map boxes, sandbag walls, units holding a spot.</summary>
	public string DescribeCover()
	{
		int holding = 0;
		for (int i = 0; i < _ordered.Count; i++)
		{
			holding += _ordered[i].IsAlive && _ordered[i].HasCoverSpot ? 1 : 0;
		}

		return $"{Cover.LevelCount} map boxes  {Cover.Count - Cover.LevelCount} sandbag walls  {holding} units holding a spot"
			+ (Cover.Overflow > 0 ? $"  ({Cover.Overflow} map boxes not read)" : string.Empty);
	}

	/// <summary>
	/// Where a standing ground player's sight leaves from, above their feet: for a
	/// cover search against one, and for a ground bot's own search.
	/// </summary>
	public const float CoverThreatEyeMeters = 1.5f;

	/// <summary>Where a standing ground player is aimed at, above their feet: the middle of the 2 m capsule.</summary>
	public const float CoverThreatChestMeters = 1.0f;

	/// <summary>A fight closer than this is not one to walk to cover for: it is already at the wall.</summary>
	public const float CoverMinThreatMeters = 6f;

	/// <summary>How far from where it stands a unit in a fight looks for a low wall to fight from.</summary>
	public const float UnitCoverSearchMeters = 10f;

	/// <summary>How far a builder under fire will go to get something between it and the shooter.</summary>
	public const float BuilderCoverSearchMeters = 15f;

	/// <summary>How far a unit fired upon goes for a low wall it can fire back over (docs/TACTICS.md §5.1).</summary>
	public const float ReactCoverSearchMeters = 10f;

	/// <summary>How far it goes for anything that hides it, when no such wall is in reach.</summary>
	public const float ReactHideSearchMeters = 6f;

	/// <summary>How much further from where its order goes than it stands a spot may be: cover on the way, not behind.</summary>
	public const float ReactBackMeters = 3f;

	/// <summary>How far off the line to where its order goes a spot may be.</summary>
	public const float ReactOffLineMeters = 6f;

	/// <summary>How far past its ring's far side a unit on a defended ring looks for a wall to stand behind.</summary>
	public const float PostCoverSearchMeters = 5f;

	/// <summary>
	/// How far outside its ring a post may move to stand behind a wall: as far as the
	/// spots behind a wall the commander lays for the ring (<see cref="DigIn"/>), and no
	/// further, so a squad holding a node stays inside its capture radius.
	/// </summary>
	public const float PostCoverSlackMeters = DigIn.OutsideRingMeters + 1f;

	private static float Flat(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return MathF.Sqrt((x * x) + (z * z));
	}
}
