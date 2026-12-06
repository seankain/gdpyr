using System;
using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.AiDebug;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Bots;

/// <summary>
/// Reads the authority's planners into what a spectator is sent (docs/AI_DEBUG.md §6):
/// a label per planning agent, each computer strategist's commander squad by squad,
/// and the full plan of whatever the spectator has selected.
///
/// Read-only over the live contexts, and outside the planners' tick: nothing here
/// can change what a bot decides. It is called at most ten times a second, and only
/// while a spectator is watching, so it builds fresh objects rather than pooling
/// them — the planner's own path stays allocation-free (docs/HTN_BOTS.md §4.2 rule 3),
/// and this is not on it.
/// </summary>
public sealed class AiDebugPublisher
{
	private readonly BotDirector _bots;
	private readonly List<BotPilot> _pilots = new();
	private readonly List<BotStrategist> _strategists = new();
	private readonly ushort[] _members = new ushort[SimConfig.MaxUnits];

	public AiDebugPublisher(BotDirector bots) => _bots = bots ?? throw new ArgumentNullException(nameof(bots));

	/// <summary>One frame for one spectator's <paramref name="watch"/>.</summary>
	public AiDebugFrame Build(uint tick, AiWatch watch)
	{
		var frame = new AiDebugFrame
		{
			Tick = tick,
			BotAi = _bots.Ai,
			GroundSignature = _bots.GroundPlanning?.Map.Signature ?? 0u,
			UnitSignature = UnitManager.Instance?.Planning?.Map.Signature ?? 0u,
			SquadSignature = _bots.CommanderPlanning?.Map.Signature ?? 0u,
			DrillSignature = UnitManager.Instance?.Drill?.Planning.Map.Signature ?? 0u,
		};

		if (watch == null)
		{
			return frame;
		}

		if (watch.Wants(AiWatchFlags.Labels))
		{
			AddGroundLabels(frame);
			AddUnitLabels(frame);
		}

		if (watch.Wants(AiWatchFlags.Commander))
		{
			AddCommanders(frame, watch.CommanderPeerId);
		}

		foreach (AiEntityRef target in watch.Selected)
		{
			if (Inspect(target) is { } inspect)
			{
				frame.Inspected.Add(inspect);
			}
		}

		return frame;
	}

	/// <summary>Everything about one agent, or null when it is not on the field.</summary>
	public AiInspect Inspect(AiEntityRef target) => target.Kind switch
	{
		AiEntityKind.Player => InspectPlayer(target.Id),
		AiEntityKind.Unit => InspectUnit((ushort)Math.Clamp(target.Id, 0, ushort.MaxValue)),
		AiEntityKind.Squad => InspectSquad(target.Id, target.Slot),
		AiEntityKind.Drill => InspectDrill(target.Id),
		_ => null,
	};

	/// <summary>The computer strategists, for the console to name and the panel to list.</summary>
	public void CollectStrategists(List<int> peerIds)
	{
		peerIds.Clear();
		_bots.CollectStrategists(_strategists);
		foreach (BotStrategist strategist in _strategists)
		{
			peerIds.Add(strategist.PeerId);
		}
	}

	// ---- labels ------------------------------------------------------------

	private void AddGroundLabels(AiDebugFrame frame)
	{
		_bots.CollectPilots(_pilots);
		foreach (BotPilot pilot in _pilots)
		{
			GroundContext plan = pilot.Plan;
			if (plan == null)
			{
				continue;
			}

			GroundIntent intent = plan.Intent;
			frame.Labels.Add(new AiLabel
			{
				Ref = AiEntityRef.Player(pilot.PeerId),
				Goal = (byte)intent.Goal,
				Detail = (byte)plan.Role,
				Flags = (intent.HasPoint ? AiLabelFlags.HasPoint : AiLabelFlags.None)
					| (plan.Is(GroundFact.Sweep) ? AiLabelFlags.Sweeping : AiLabelFlags.None)
					| (pilot.TargetOwnerId != OwnerId.None ? AiLabelFlags.Engaging : AiLabelFlags.None),
				Point = intent.Point,
				TargetOwnerId = pilot.TargetOwnerId,
			});
		}
	}

	private static void AddUnitLabels(AiDebugFrame frame)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null)
		{
			return;
		}

		for (int i = 0; i < units.SlotCount && frame.Labels.Count < AiDebugCodec.MaxLabels; i++)
		{
			Unit unit = units.UnitAt(i);
			// No label for a rider: it plans nothing while it rides (docs/VEHICLES.md §5.6).
			if (unit is not { IsOnField: true, Plan: { } plan })
			{
				continue;
			}

			bool hasPoint = TryIntentPoint(unit, plan, out Vector3 point);
			frame.Labels.Add(new AiLabel
			{
				Ref = AiEntityRef.Unit(unit.UnitId),
				Goal = (byte)plan.Intent.Goal,
				Detail = (byte)unit.Order.Kind,
				Flags = (hasPoint ? AiLabelFlags.HasPoint : AiLabelFlags.None)
					| (plan.Waiting && UnitContext.Paces(plan.Intent.Goal) ? AiLabelFlags.Waiting : AiLabelFlags.None)
					| (unit.TargetOwnerId != OwnerId.None ? AiLabelFlags.Engaging : AiLabelFlags.None),
				Point = point,
				TargetOwnerId = unit.TargetOwnerId,
			});
		}
	}

	/// <summary>
	/// Where the unit's running task is taking it: the intent's point, or for a task that
	/// follows the order, where the order points. Nothing for one that holds.
	/// </summary>
	private static bool TryIntentPoint(Unit unit, UnitContext plan, out Vector3 point)
	{
		switch (plan.Intent.Move)
		{
			case UnitMove.Point:
			case UnitMove.Target:
				point = plan.Intent.Point;
				return true;

			case UnitMove.Order when unit.Order.IsStanding:
				point = unit.Order.Kind == OrderKind.Patrol && unit.Order.Returning ? unit.Order.Anchor : unit.Order.Target;
				return true;

			default:
				point = default;
				return false;
		}
	}

	// ---- the commander ------------------------------------------------------

	private void AddCommanders(AiDebugFrame frame, int onlyPeerId)
	{
		HtnDomainMap map = _bots.CommanderPlanning?.Map;
		_bots.CollectStrategists(_strategists);
		foreach (BotStrategist strategist in _strategists)
		{
			Commander commander = strategist.Commander;
			if (commander == null || (onlyPeerId != 0 && strategist.PeerId != onlyPeerId)
				|| frame.Commanders.Count >= AiDebugCodec.MaxCommanders)
			{
				continue;
			}

			var summary = new AiCommander
			{
				PeerId = strategist.PeerId,
				BuyTimeZone = commander.BuyTimeZone,
				ReconWanted = commander.ReconWanted,
			};

			for (int s = 0; s < commander.Capacity; s++)
			{
				if (commander.SquadAt(s).Active)
				{
					summary.Squads.Add(Squad(commander, s, map));
				}
			}

			frame.Commanders.Add(summary);
		}

		AddRosterCommanders(frame, onlyPeerId, map);
	}

	/// <summary>
	/// A row per peer whose Take or Assault runs on the roster (docs/SQUADS.md §6.2–§6.3), after
	/// the computer strategists' commanders and inside the same limit: the squad domain's plan
	/// for squads a person commands, which the roster plans as a commander would.
	/// </summary>
	private static void AddRosterCommanders(AiDebugFrame frame, int onlyPeerId, HtnDomainMap map)
	{
		UnitManager units = UnitManager.Instance;
		if (units?.Roster == null)
		{
			return;
		}

		Span<int> owners = stackalloc int[SquadRoster.SquadCount];
		int count = AiRosterSquads.Owners(units.Roster, owners);
		for (int i = 0; i < count && frame.Commanders.Count < AiDebugCodec.MaxCommanders; i++)
		{
			if ((onlyPeerId != 0 && owners[i] != onlyPeerId) || frame.Commander(owners[i]) != null)
			{
				continue;
			}

			if (AiRosterSquads.Commander(units.Roster, units.SquadCommands, owners[i], map, CentroidOf) is { } commander)
			{
				frame.Commanders.Add(commander);
			}
		}
	}

	private static Vector3 CentroidOf(int squad) =>
		UnitManager.Instance?.TrySquadCentroid(squad, out Vector3 centroid, out _) == true ? centroid : Vector3.Zero;

	private AiSquad Squad(Commander commander, int slot, HtnDomainMap map)
	{
		CommandSquad squad = commander.SquadAt(slot);
		CommandIntent intent = commander.IntentOf(slot);
		CommandContext context = commander.ContextOf(slot);

		var row = new AiSquad
		{
			Slot = (byte)slot,
			Role = (byte)squad.Role,
			Task = (byte)squad.Task,
			Target = (byte)squad.Target,
			Goal = (byte)intent.Goal,
			Order = (byte)intent.Order,
			Phase = (byte)intent.Phase,
			Flags = (squad.Ready ? AiSquadFlags.Ready : AiSquadFlags.None)
				| (squad.Depleted ? AiSquadFlags.Depleted : AiSquadFlags.None)
				| (squad.Healable ? AiSquadFlags.Healable : AiSquadFlags.None)
				| (squad.FallingBack ? AiSquadFlags.FallingBack : AiSquadFlags.None)
				| (squad.Short ? AiSquadFlags.Short : AiSquadFlags.None)
				| (squad.Engaging > 0 ? AiSquadFlags.Engaged : AiSquadFlags.None)
				| (squad.Lead >= 0 && squad.Task == CommandTask.Attack ? AiSquadFlags.Combined : AiSquadFlags.None),
			Zone = squad.Zone,
			TargetOwnerId = squad.TargetOwnerId,
			Strength = squad.Strength,
			FullStrength = squad.FullStrength,
			StrengthAtFormation = squad.StrengthAtFormation,
			Centroid = squad.Centroid,
			TaskPoint = squad.TaskPoint,
			StagingPoint = squad.StagingPoint,
			FallbackPoint = squad.FallbackPoint,
			OrderPoint = intent.Point,
		};

		int members = commander.MembersOf(slot, _members);
		for (int i = 0; i < members; i++)
		{
			row.Members.Add(_members[i]);
		}

		HtnTracer.Capture(map, context, context?.History, row.Trace);
		return row;
	}

	// ---- inspection ---------------------------------------------------------

	private AiInspect InspectPlayer(int peerId)
	{
		PlayerCombat combat = CombatManager.Instance?.Find(peerId);
		if (combat == null)
		{
			return null;
		}

		var inspect = new AiInspect { Ref = AiEntityRef.Player(peerId) };
		inspect.Add(AiValueKey.Health, combat.Health);
		inspect.Add(AiValueKey.Team, (int)combat.Team);
		if (combat.Team == Team.GroundForce)
		{
			AddKit(inspect, combat);
		}

		BotPilot pilot = _bots.PilotOf(peerId);
		GroundContext plan = pilot?.Plan;
		if (plan == null || (Agent.AgentServer.Instance?.IsAttached(peerId) ?? false))
		{
			// A person, an external policy's seat, a strategist, or a legacy bot: there
			// is no plan here to show, and the panel says which.
			inspect.Add(AiValueKey.Person, BotRoster.IsBot(peerId) ? 0 : 1);
			return inspect;
		}

		inspect.Planning = true;
		inspect.Goal = (byte)plan.Intent.Goal;
		HtnTracer.Capture(_bots.GroundPlanning.Map, plan, plan.History, inspect.Trace);

		GroundIntent intent = plan.Intent;
		if (intent.HasPoint)
		{
			inspect.Add(AiMarkerKey.Intent, intent.Point);
		}

		if (plan.Is(GroundFact.InsideDefences))
		{
			inspect.Add(AiMarkerKey.Exit, plan.ExitPoint);
		}

		inspect.Add(AiMarkerKey.Fallback, plan.FallbackPoint);

		if (plan.HasLocker && (plan.Role == GroundRole.LockerRunner || intent.Goal == GroundGoal.Rearm))
		{
			inspect.Add(AiMarkerKey.Locker, plan.LockerPoint);
		}

		if (plan.Get(GroundFact.Contact) == (byte)ContactLevel.Ghost)
		{
			inspect.Add(AiMarkerKey.Ghost, plan.GhostPoint);
		}

		if (plan.HasArmourPoint)
		{
			inspect.Add(AiMarkerKey.Armour, plan.ArmourPoint);
		}

		if (plan.HasZone)
		{
			inspect.Add(AiMarkerKey.Zone, plan.ZonePoint);
		}

		if (plan.Is(GroundFact.Sweep))
		{
			inspect.Add(AiMarkerKey.Sweep, plan.SweepPoint);
		}

		if (plan.HasBuddy)
		{
			inspect.Add(AiMarkerKey.Buddy, plan.BuddyPoint);
		}

		inspect.Add(AiValueKey.Role, (int)plan.Role);
		inspect.Add(AiValueKey.Move, (int)intent.Move);
		inspect.Add(AiValueKey.Target, pilot.TargetOwnerId);
		inspect.Add(AiValueKey.Focus, plan.FocusOwnerId);
		inspect.Add(AiValueKey.FailedTrips, plan.FailedLockerTrips);
		inspect.Add(AiValueKey.FailedRearms, plan.FailedRearms);
		return inspect;
	}

	/// <summary>
	/// A ground player's kit, and what is left of it (docs/LOADOUT_V2.md §8): the build, the
	/// armour set and the rig; the primary's magazine and spare rounds, the pistol's spare
	/// rounds, the grenades and each piece's points. For a person and a legacy bot too, whose
	/// kits run out the same way.
	/// </summary>
	private static void AddKit(AiInspect inspect, PlayerCombat combat)
	{
		LoadoutSelection kit = combat.Loadout;
		WeaponState primary = combat.Weapons[SimConfig.LargeSlot];
		ArmourSet armour = combat.Armour;
		inspect.Add(AiValueKey.KitBuild, KitFlags.PackBuildWithPlatform(kit.Build));
		inspect.Add(AiValueKey.KitArmour, KitFlags.PackTiers(kit.Helmet, kit.Armour, kit.Modules));
		inspect.Add(AiValueKey.KitRig, (int)kit.Rig.Bits);
		inspect.Add(AiValueKey.Magazine, primary.IsEmpty ? 0 : primary.Ammo);
		inspect.Add(AiValueKey.Reserve, primary.IsEmpty ? 0 : primary.Reserve);
		inspect.Add(AiValueKey.PistolReserve, combat.Weapons[SimConfig.SidearmSlot].Reserve);
		inspect.Add(AiValueKey.Grenades, combat.Grenades.Count);
		inspect.Add(AiValueKey.HelmetPoints, armour.Helmet.Points);
		inspect.Add(AiValueKey.VestPoints, armour.Vest.Points);
		inspect.Add(AiValueKey.ModulePoints, AiDebugText.PackModulePoints(armour));
	}

	private AiInspect InspectUnit(ushort unitId)
	{
		Unit unit = UnitManager.Instance?.Find(unitId);
		if (unit == null)
		{
			return null;
		}

		var inspect = new AiInspect { Ref = AiEntityRef.Unit(unitId) };

		// In percent: the snapshot's HealthPercent is a byte scaled to 255, not to 100.
		float maxHealth = unit.Definition?.MaxHealth ?? 100f;
		inspect.Add(AiValueKey.Health, maxHealth > 0f ? Mathf.RoundToInt(100f * unit.Health / maxHealth) : 0);
		inspect.Add(AiValueKey.Order, (int)unit.Order.Kind);
		inspect.Add(AiValueKey.Issuer, unit.OrderIssuer);
		inspect.Add(AiValueKey.Target, unit.TargetOwnerId);

		if (unit.Order.IsStanding)
		{
			inspect.Add(AiMarkerKey.Order, unit.Order.Target);
			if (unit.Order.Kind is OrderKind.Patrol or OrderKind.Defend)
			{
				inspect.Add(AiMarkerKey.Anchor, unit.Order.Anchor);
			}
		}

		// Vehicles (docs/VEHICLES.md §10): what it is riding in, or who is aboard it, and
		// for a unit walking to get in, where the vehicle is.
		if (unit.IsRiding)
		{
			inspect.Add(AiValueKey.RidingIn, unit.RidingIn);
		}

		if (unit.HasSeats)
		{
			inspect.Add(AiValueKey.Seats, unit.Cargo.Seats);
			inspect.Add(AiValueKey.Aboard, unit.AboardCount);
		}

		if (unit.IsAircraft && float.IsFinite(unit.HeightAboveGround))
		{
			inspect.Add(AiValueKey.Altitude, Mathf.RoundToInt(unit.HeightAboveGround * 100f));
		}

		if (unit is { IsOnField: true, Order.Kind: OrderKind.Embark } && OwnerId.IsUnit(unit.Order.TargetOwnerId)
			&& UnitManager.Instance.Find(OwnerId.UnitOf(unit.Order.TargetOwnerId)) is { } vehicle)
		{
			inspect.Add(AiMarkerKey.Vehicle, vehicle.GlobalPosition);
		}

		_bots.CollectStrategists(_strategists);
		foreach (BotStrategist strategist in _strategists)
		{
			int slot = strategist.Commander?.SquadOf(unitId) ?? -1;
			if (slot >= 0)
			{
				inspect.Add(AiValueKey.Commander, strategist.PeerId);
				inspect.Add(AiValueKey.CommanderSquad, slot);
				break;
			}
		}

		UnitContext plan = unit.Plan;
		HtnDomainMap map = UnitManager.Instance.Planning?.Map;
		if (plan == null || map == null)
		{
			return inspect;
		}

		inspect.Planning = true;
		inspect.Goal = (byte)plan.Intent.Goal;
		HtnTracer.Capture(map, plan, plan.History, inspect.Trace);

		if (TryIntentPoint(unit, plan, out Vector3 point))
		{
			inspect.Add(AiMarkerKey.Intent, point);
		}

		if (plan.HasNamedTargetPoint)
		{
			inspect.Add(AiMarkerKey.NamedTarget, plan.NamedTargetPoint);
		}

		if (plan.HasSquad)
		{
			inspect.Add(AiMarkerKey.Squad, plan.SquadCentroid);
		}

		if (plan.HasSupport)
		{
			inspect.Add(AiMarkerKey.Support, plan.SupportPoint);
		}

		if (plan.HasPost)
		{
			inspect.Add(AiMarkerKey.Post, plan.PostPoint);
		}

		if (plan.HasStaging)
		{
			inspect.Add(AiMarkerKey.Staging, plan.StagingPoint);
		}

		if (plan.Get(UnitFact.Stance) == (byte)UnitStance.Autonomous)
		{
			inspect.Add(AiMarkerKey.Fallback, plan.FallbackPoint);
		}

		if (plan.Is(UnitFact.UnderFire) && plan.Is(UnitFact.FriendNear))
		{
			inspect.Add(AiMarkerKey.Friend, plan.FriendPoint);
		}

		if (plan.Is(UnitFact.Supply))
		{
			inspect.Add(AiMarkerKey.Supply, plan.SupplyPoint);
		}

		// Its part in its squad's drill (docs/TACTICS.md §5.5): the squad's threat point, the
		// spot its task takes it to, and the place it fires at with nobody named.
		var drillTask = (DrillTask)plan.Get(UnitFact.DrillTask);
		int squad = UnitManager.Instance.Squads.SquadOf(unitId);
		if (drillTask != DrillTask.None)
		{
			inspect.Add(AiValueKey.DrillSquad, squad);
			inspect.Add(AiValueKey.DrillPhase, plan.Get(UnitFact.DrillPhase));
			inspect.Add(AiValueKey.DrillTask, (int)drillTask);
			if (UnitManager.Instance.Drill?.Board.TryThreat(squad, out Vector3 threat) == true)
			{
				inspect.Add(AiMarkerKey.Threat, threat);
			}

			if (plan.HasDrillPoint)
			{
				inspect.Add(AiMarkerKey.DrillSpot, plan.DrillPoint);
			}
		}

		if (plan.Intent.FireAt)
		{
			inspect.Add(AiMarkerKey.FireAt, plan.Intent.FirePoint);
		}

		inspect.Add(AiValueKey.Move, (int)plan.Intent.Move);
		inspect.Add(AiValueKey.Focus, plan.FocusOwnerId);
		inspect.Add(AiValueKey.SquadAlive, plan.HasSquad ? plan.SquadAlive : 0);
		inspect.Add(AiValueKey.Waiting, plan.Waiting ? 1 : 0);
		inspect.Add(AiValueKey.StopToFight, plan.Intent.StopToFight ? 1 : 0);
		inspect.Add(AiValueKey.FailedResupplies, plan.FailedResupplies);
		if (unit.HitTokenOwnerId != 0)
		{
			inspect.Add(AiValueKey.HitToken, unit.HitTokenOwnerId);
		}

		return inspect;
	}

	/// <summary>
	/// A board squad's drill (docs/TACTICS.md §5.5): its plan, its threat point and where its
	/// assault rushes, every member's spot, its phase, how many take part, which half bounds,
	/// and how often it has bounded and given up. Null for a slot that does not drill.
	/// </summary>
	private static AiInspect InspectDrill(int slot)
	{
		SquadDrill drill = UnitManager.Instance?.Drill;
		if (drill == null || !drill.Board.IsActive(slot))
		{
			return null;
		}

		DrillContext context = drill.ContextOf(slot);
		DrillBoard board = drill.Board;
		var inspect = new AiInspect
		{
			Ref = AiEntityRef.Drill(slot),
			Planning = true,
			Goal = (byte)board.PhaseOf(slot),
		};
		HtnTracer.Capture(drill.Planning.Map, context, context.History, inspect.Trace);

		if (board.TryThreat(slot, out Vector3 threat))
		{
			inspect.Add(AiMarkerKey.Threat, threat);
			inspect.Add(AiMarkerKey.Rush, board.RushPointOf(slot));
		}

		int elements = 0;
		foreach (DrillDirective d in board.DirectivesOf(slot))
		{
			elements += d.Role != DrillRole.None ? 1 : 0;
			if (d.HasSpot && inspect.Markers.Count < AiDebugCodec.MaxMarkers)
			{
				inspect.Add(AiMarkerKey.DrillSpot, d.Spot);
			}
		}

		inspect.Add(AiValueKey.DrillPhase, (int)board.PhaseOf(slot));
		inspect.Add(AiValueKey.Elements, elements);
		inspect.Add(AiValueKey.Moving, (int)board.MovingOf(slot));
		inspect.Add(AiValueKey.Bounds, context.Bounds);
		inspect.Add(AiValueKey.GiveUps, context.GiveUps);
		return inspect;
	}

	private AiInspect InspectSquad(int strategistPeerId, int slot)
	{
		Commander commander = _bots.StrategistOf(strategistPeerId)?.Commander;
		if (commander == null)
		{
			// Not a computer strategist: a person's, or an agent seat's, Take or Assault.
			UnitManager units = UnitManager.Instance;
			return AiRosterSquads.Inspect(units?.Roster, units?.SquadCommands, strategistPeerId, slot,
				_bots.CommanderPlanning?.Map, CentroidOf(slot));
		}

		if (!commander.SquadAt(slot).Active)
		{
			return null;
		}

		CommandContext context = commander.ContextOf(slot);
		CommandIntent intent = commander.IntentOf(slot);
		CommandSquad squad = commander.SquadAt(slot);

		var inspect = new AiInspect
		{
			Ref = AiEntityRef.Squad(strategistPeerId, slot),
			Planning = true,
			Goal = (byte)intent.Goal,
		};

		HtnTracer.Capture(_bots.CommanderPlanning.Map, context, context.History, inspect.Trace);
		inspect.Add(AiMarkerKey.Squad, squad.Centroid);
		inspect.Add(AiMarkerKey.Intent, intent.Point);
		if (intent.Phase == SquadPhase.Gathering)
		{
			inspect.Add(AiMarkerKey.Staging, intent.StagingPoint);
		}

		if (squad.FallingBack)
		{
			inspect.Add(AiMarkerKey.Fallback, squad.FallbackPoint);
		}

		if (intent.Goal == CommandGoal.Refill && squad.Healable)
		{
			inspect.Add(AiMarkerKey.Supply, context.SupplyPoint);
		}

		inspect.Add(AiValueKey.Order, (int)intent.Order);
		inspect.Add(AiValueKey.Target, intent.TargetOwnerId);
		return inspect;
	}
}
