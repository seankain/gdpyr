using System;
using System.Collections.Generic;
using Gdpyr.Agent;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Bots;

/// <summary>
/// Keeps both sides filled with computer players
/// (docs/IMPLEMENTATION_PLAN.md §M3.5).
///
/// It is the only thing in the game that knows bots exist as a category. It
/// decides how many each side should have, asks <see cref="PlayerManager"/> to
/// spawn or despawn them, and hands out the per-tick <see cref="InputFrame"/> for
/// each one; everything downstream sees players.
///
/// The policy it executes is <see cref="BotFillPolicy"/> and is engine-free, so
/// the interesting question — what happens to the bots as people arrive and leave
/// — is answered by a test. What is left here is the doing of it.
///
/// Server-only, and never ticked by itself: <see cref="PlayerManager"/> drives it
/// at the top of the server tick, before the roster loop that reads its frames,
/// like every other manager in this codebase.
/// </summary>
public sealed class BotDirector
{
	/// <summary>
	/// Ticks between roster decisions. Half a second: fast enough that a bot has
	/// given up its seat before the human who wants it has finished loading, slow
	/// enough that it is not a per-tick scan of the roster.
	/// </summary>
	private const int ReconcileIntervalTicks = SimConfig.TickRate / 2;

	private readonly Dictionary<int, BotPilot> _pilots = new();
	private readonly Dictionary<int, BotStrategist> _commanders = new();

	private uint _nextReconcileTick;
	private uint _nextPruneTick;
	private uint _nextCoordinateTick;

	/// <summary>
	/// The ground domain every ground bot shares under <c>--bot-ai htn</c>, and the
	/// team layer above it (docs/HTN_BOTS.md §4.1, §5.1). Both null for legacy.
	/// </summary>
	private readonly GroundPlanning _groundPlanning;
	private readonly GroundCoordinator _coordinator;

	/// <summary>The squad domain every computer strategist's commander shares under <c>--bot-ai htn</c> (§5.3); null for legacy.</summary>
	private readonly CommanderPlanning _commanderPlanning;

	// The coordinator's inputs and outputs, reused every assignment.
	private readonly GroundMember[] _members = new GroundMember[SnapshotCodec.MaxPlayers];
	private readonly BotPilot[] _memberPilots = new BotPilot[SnapshotCodec.MaxPlayers];
	private readonly GroundOrders[] _orders = new GroundOrders[SnapshotCodec.MaxPlayers];
	private readonly GroundNode[] _nodes = new GroundNode[SimConfig.MaxResourceNodes];

	/// <param name="host">
	/// What a host picked in the main menu (docs/LAN.md §3.4), or null. Its team sizes
	/// win over the command line's <c>--bots</c>: they were chosen after it, by the
	/// person the round is for.
	/// </param>
	public BotDirector(GameModeDefinition gameMode, LaunchOptions options, HostSettings host = null)
	{
		int ground = host?.GroundForceSize ?? options?.GroundBots ?? gameMode?.BotGroundForce ?? 0;
		int strategists = host?.StrategistSize ?? options?.StrategistBots ?? gameMode?.BotStrategists ?? 0;

		GroundTarget = Math.Clamp(ground, 0, BotRoster.MaxBots);
		StrategistTarget = Math.Clamp(strategists, 0, TeamService.MaxStrategists);
		Ai = BotAiNames.Resolve(options?.BotAi, gameMode?.BotAi);

		// Role kits are the planners' (docs/LOADOUT.md L-D14): legacy is the training
		// baseline, and keeps the default kit whatever is asked.
		Kits = Ai == BotAi.Htn ? BotKitNames.Resolve(options?.BotKits, gameMode?.BotKits) : BotKits.Default;

		GD.Print(Enabled
			? $"[bots] backfilling to {GroundTarget} ground force and {StrategistTarget} strategist(s)"
				+ $" while anyone is connected, bot ai {BotAiNames.Name(Ai)}, bot kits {BotKitNames.Name(Kits)}"
			: "[bots] disabled");

		if (Ai == BotAi.Htn)
		{
			_groundPlanning = new GroundPlanning(GroundPlanTraits.Default);
			_coordinator = new GroundCoordinator(BotRoster.MaxBots, GroundCoordinatorTraits.Default);
			_commanderPlanning = new CommanderPlanning(CommanderTraitsFor(StrategistTraits.Default));

			if (Enabled)
			{
				GD.Print("[bots] ground bots, units and strategists plan with the HTN (docs/HTN_BOTS.md §5.1-§5.3)");
			}
		}
	}

	/// <summary>Ground-force players wanted in total, humans included.</summary>
	public int GroundTarget { get; }

	/// <summary>Strategists wanted in total, humans included.</summary>
	public int StrategistTarget { get; }

	/// <summary>
	/// What the bots decide with: <c>--bot-ai</c>, else the game mode's, else htn
	/// (<see cref="BotAiNames.Default"/>, H6). The ground bots follow it from H2, the
	/// units — <c>UnitManager</c> reads it here — from H3, and the strategist from H4
	/// (docs/HTN_BOTS.md §6).
	/// </summary>
	public BotAi Ai { get; }

	/// <summary>
	/// What ground bots carry besides their roster slot's primary: <c>--bot-kits</c>, else
	/// the game mode's, under htn; the default kit under legacy (docs/LOADOUT.md §8).
	/// </summary>
	public BotKits Kits { get; }

	public bool Enabled => GroundTarget > 0 || StrategistTarget > 0;

	/// <summary>
	/// The ground force's contact memory (docs/HTN_BOTS.md §4.3, D3): what any ground
	/// bot's own scan has found — enemy units and armed structures — pooled for the
	/// team, as callouts would pool it. Sized for everything the strategist can field
	/// at once, with one observer per roster slot, live for one scan interval.
	/// Under <c>--bot-ai htn</c> the ground domain plans on it (§5.1).
	/// </summary>
	public ContactMemory GroundContacts { get; } = new(SimConfig.MaxUnits + SimConfig.MaxStructures,
		BotRoster.MaxBots, BotPilot.ScanIntervalTicks);

	/// <summary>
	/// The spots behind cover the ground bots have taken, by roster slot, so two do
	/// not walk to the same one (docs/COVER.md §5). Under <c>--bot-ai htn</c> only.
	/// </summary>
	public CoverClaims GroundCover { get; } = new(BotRoster.MaxBots);

	public int GroundBots => _pilots.Count;

	public int StrategistBots => _commanders.Count;

	// ---- for the spectator's debugger (docs/AI_DEBUG.md §6) ----------------

	/// <summary>The ground domain's planning, under htn; null under legacy.</summary>
	public GroundPlanning GroundPlanning => _groundPlanning;

	/// <summary>The commander squads' planning, under htn; null under legacy.</summary>
	public CommanderPlanning CommanderPlanning => _commanderPlanning;

	/// <summary>The ground bot driving <paramref name="peerId"/>, or null for a person or a strategist.</summary>
	public BotPilot PilotOf(int peerId) => _pilots.GetValueOrDefault(peerId);

	/// <summary>The computer strategist in <paramref name="peerId"/>'s seat, or null.</summary>
	public BotStrategist StrategistOf(int peerId) => _commanders.GetValueOrDefault(peerId);

	/// <summary>Every ground bot, in peer-id order so that what a spectator is sent does not shuffle.</summary>
	public void CollectPilots(List<BotPilot> into)
	{
		into.Clear();
		into.AddRange(_pilots.Values);
		into.Sort((a, b) => a.PeerId.CompareTo(b.PeerId));
	}

	/// <summary>Every computer strategist, in peer-id order.</summary>
	public void CollectStrategists(List<BotStrategist> into)
	{
		into.Clear();
		into.AddRange(_commanders.Values);
		into.Sort((a, b) => a.PeerId.CompareTo(b.PeerId));
	}

	public int Count => _pilots.Count + _commanders.Count;

	/// <summary>
	/// One server tick: keep the roster at its target, then let each computer
	/// strategist think. Ground bots think when they are asked for a frame, which is
	/// what keeps their decision on the same tick as the character that acts on it.
	/// </summary>
	public void ServerTick(uint tick)
	{
		if (Enabled && tick >= _nextReconcileTick)
		{
			_nextReconcileTick = tick + (uint)ReconcileIntervalTicks;
			Reconcile();
		}

		if (tick >= _nextPruneTick)
		{
			_nextPruneTick = tick + (uint)BotPilot.ScanIntervalTicks;
			PruneGroundContacts(tick);
		}

		if (_coordinator != null && _pilots.Count > 0 && tick >= _nextCoordinateTick)
		{
			_nextCoordinateTick = tick + (uint)GroundCoordinator.IntervalTicks;
			CoordinateGround(tick);
		}

		AgentServer agents = AgentServer.Instance;
		foreach (BotStrategist commander in _commanders.Values)
		{
			// The strategist half of the one branch the agent API adds to the game
			// (docs/AGENT_API.md §2, §7.4): an attached seat's commands run instead of
			// this bot's decision, and a seat whose policy has gone quiet falls back to
			// the bot on this line.
			if (agents != null && agents.TryCommand(commander.PeerId, tick))
			{
				continue;
			}

			commander.ServerTick(tick);
		}

		// Each ground bot's time under fire it reacts to, beside what hit it
		// (docs/ENGAGEMENT.md §5 E8, ground_suppressed).
		if (UnitManager.Instance is { } units)
		{
			foreach (BotPilot pilot in _pilots.Values)
			{
				if (pilot.Suppressed)
				{
					units.CountSuppressed(pilot.PeerId, pilot.Ducking);
				}
			}
		}
	}

	/// <summary>
	/// This bot's intent for the tick. A peer that is not a bot — or a strategist
	/// bot, which has no body to drive — gets a neutral frame, which is what the
	/// server would have simulated for it anyway.
	/// </summary>
	public InputFrame Sample(int peerId, uint tick)
	{
		// The one branch the agent API adds to the game (docs/AGENT_API.md §2). A
		// seat whose policy has gone quiet falls back to its pilot on this line, and
		// nothing downstream — PlayerManager, CombatManager, any client — learns a
		// new concept.
		if (AgentServer.Instance is { } agents && agents.TrySample(peerId, tick, out InputFrame frame))
		{
			return frame;
		}

		// A policy's seat in a crew vehicle that has gone quiet holds still, looking where it
		// looked: its bot would press the use key, or sit at controls no bot may hold
		// (docs/GROUND_VEHICLES.md GV-D15). A bot of its own in a seat is an HTN bot riding
		// with a person (GV8), and its pilot decides for it; a policy's seat that detaches is a
		// bot again, put down on the next tick unless it may ride where it sits
		// (CrewVehicleManager.ReleaseTheGone).
		if (CrewVehicleManager.Instance is { } crew && crew.IsSeated(peerId)
			&& (AgentServer.Instance?.IsAttached(peerId) ?? false)
			&& PlayerManager.Instance?.CharacterOf(peerId) is { } seated)
		{
			return InputFrame.Neutral(tick, seated.Yaw, seated.Pitch);
		}

		return _pilots.TryGetValue(peerId, out BotPilot pilot) ? pilot.Sample(tick) : InputFrame.Neutral(tick);
	}

	/// <summary>
	/// Puts one more bot on <paramref name="team"/> now and hands back its peer id,
	/// or 0 when the roster has no room. Called by the agent API when a policy asks
	/// for a seat and the side has none free (docs/AGENT_API.md §2.2).
	/// </summary>
	public int SpawnSeat(Team team)
	{
		PlayerManager players = PlayerManager.Instance;
		if (players == null || players.PlayerCount >= SnapshotCodec.MaxPlayers)
		{
			return 0;
		}

		return TryAdd(team);
	}

	public bool IsBot(int peerId) => _pilots.ContainsKey(peerId) || _commanders.ContainsKey(peerId);

	/// <summary>
	/// Gives up one bot's seat on <paramref name="team"/> now, rather than at the
	/// next reconcile. Called when somebody has asked for a side that is full, which
	/// with two computer strategists is the one moment where the backfill would
	/// otherwise make a person ask twice.
	/// </summary>
	public bool YieldSeat(Team team) =>
		team == Team.Strategist
			? RemoveOne(_commanders.Keys, evictAttached: true)
			: RemoveOne(_pilots.Keys, evictAttached: true);

	/// <summary>
	/// Forgets a bot. Called by <see cref="PlayerManager"/> whenever a player is
	/// despawned, bot or not, so that the two rosters cannot drift apart.
	/// </summary>
	public void Release(int peerId)
	{
		// A lease on a seat that no longer exists would leave a session holding a
		// body nobody is simulating (docs/AGENT_API.md §2.1).
		AgentServer.Instance?.ReleaseSeat(peerId, "despawned");

		if (_pilots.Remove(peerId, out BotPilot pilot))
		{
			pilot.Dispose();
		}

		_commanders.Remove(peerId);
	}

	// ---- knowledge ---------------------------------------------------------

	/// <summary>
	/// Ages the ground memory, and forgets what is dead: a unit killed or a structure
	/// knocked down is no contact to plan against. That is no privilege — the unit
	/// snapshot is not fogged for the ground force, so every ground client draws a
	/// unit's death, and every structure's (docs/NETCODE.md §6.2, §10.5). A unit that got
	/// into a vehicle is forgotten the same way: every ground client sees it vanish
	/// into the truck (docs/VEHICLES.md V-D12).
	/// </summary>
	private void PruneGroundContacts(uint tick)
	{
		ContactMemory memory = GroundContacts;
		memory.Age(tick);

		UnitManager units = UnitManager.Instance;
		if (units == null)
		{
			return;
		}

		for (int i = memory.Count - 1; i >= 0; i--)
		{
			int ownerId = memory.At(i).OwnerId;
			bool gone = OwnerId.IsStructure(ownerId)
				? units.StructureOf(ownerId) is not { IsDestroyed: false }
				: units.Find(OwnerId.UnitOf(ownerId)) is not { IsOnField: true };

			if (gone)
			{
				memory.Forget(ownerId);
			}
		}
	}

	/// <summary>
	/// The ground coordinator's assignment (docs/HTN_BOTS.md §5.1): every ground-force
	/// player counted, people and seats a policy drives included, and the orders
	/// handed to the bots this director drives. A seat an external policy holds is
	/// counted as a person: its pilot is not the one deciding.
	/// </summary>
	private void CoordinateGround(uint tick)
	{
		CombatManager combat = CombatManager.Instance;
		if (combat == null)
		{
			return;
		}

		AgentServer agents = AgentServer.Instance;
		int count = 0;
		for (int i = 0; i < combat.PlayerCount && count < _members.Length; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);
			if (player == null || player.Team != Team.GroundForce || player.AwaitingRole || player.Character == null)
			{
				continue;
			}

			BotPilot pilot = _pilots.TryGetValue(player.PeerId, out BotPilot found) && found.Plans
				&& !(agents?.IsAttached(player.PeerId) ?? false)
					? found
					: null;

			_memberPilots[count] = pilot;
			_members[count++] = new GroundMember
			{
				Id = player.PeerId,
				Slot = pilot != null ? BotRoster.SlotOf(player.PeerId) : -1,
				Alive = player.IsAlive,
				Position = player.Character.SimPosition,
				Explosive = WeaponCatalog.RoundFor(player.Loadout.Large).IsExplosive,
				SensorRadiusMeters = pilot?.SensorRadiusMeters ?? BotTraits.Default.SensorRadiusMeters,
				FailedLockerTrips = pilot?.FailedLockerTrips ?? 0,
			};
		}

		EconomyService economy = combat.Economy;
		int nodes = 0;
		for (int i = 0; i < economy.NodeCount && nodes < _nodes.Length; i++)
		{
			ResourceNode node = economy.NodeAt(i);
			_nodes[nodes++] = node == null
				? default
				: new GroundNode
				{
					Position = node.GlobalPosition,
					RadiusMeters = node.CaptureRadiusMeters,
					Holder = node.Capture.Owner,
				};
		}

		Vector3 spawn = PlayerManager.Instance?.SpawnCentroid ?? Vector3.Zero;
		Vector3 locker = Vector3.Zero;
		bool hasLocker = EmplacementManager.Instance?.TryNearestLocker(spawn, out locker, out _) ?? false;

		_coordinator.Assign(tick, _members.AsSpan(0, count), _nodes.AsSpan(0, nodes), GroundContacts, spawn,
			hasLocker, locker, _orders);

		for (int i = 0; i < count; i++)
		{
			_memberPilots[i]?.Apply(_orders[i]);
			_memberPilots[i] = null;
		}
	}

	/// <summary>
	/// What the planning ground bots are doing, for the debug HUD: how many run each
	/// task, and the roles the coordinator handed out. Empty under legacy.
	/// </summary>
	public string DescribeGroundPlans()
	{
		if (_groundPlanning == null)
		{
			return string.Empty;
		}

		Span<int> goals = stackalloc int[(int)GroundGoal.LeaveVehicle + 1];
		int deniers = 0;
		int runners = 0;
		int sweepers = 0;
		int suppressed = 0;
		int ducking = 0;
		foreach (BotPilot pilot in _pilots.Values)
		{
			goals[(int)pilot.Goal]++;
			deniers += pilot.Role == GroundRole.Denier ? 1 : 0;
			runners += pilot.Role == GroundRole.LockerRunner ? 1 : 0;
			sweepers += pilot.Sweeping ? 1 : 0;
			suppressed += pilot.Suppressed ? 1 : 0;
			ducking += pilot.Ducking ? 1 : 0;
		}

		var text = new System.Text.StringBuilder();
		for (int g = 1; g < goals.Length; g++)
		{
			if (goals[g] > 0)
			{
				text.Append(goals[g]).Append(' ').Append((GroundGoal)g).Append("  ");
			}
		}

		if (goals[0] > 0)
		{
			text.Append(goals[0]).Append(" idle  ");
		}

		text.Append($"| {deniers} denier {runners} runner {sweepers} sweep | {suppressed} suppressed {ducking} down");
		return text.ToString();
	}

	/// <summary>The commander's knobs, with the garrison legacy keeps (§5.3: "garrison stays as today's").</summary>
	private static CommanderTraits CommanderTraitsFor(in StrategistTraits strategist)
	{
		CommanderTraits d = CommanderTraits.Default;
		return new CommanderTraits(strategist.GarrisonUnits, d.AssaultSquadSize, d.RetreatShare, d.RetreatEnemyRatio,
			d.EnemyNearMeters, d.ThreatMeters, d.ReinforceRatio, d.AttackRatio, d.ClusterMeters, d.StagingMeters,
			d.AssembleMeters, d.AssembleShare, d.StageMaxTicks, d.ReconQuietTicks, d.ReconStaleTicks, d.ResupplyShare,
			d.ResupplyHysteresis, d.ClaimTicks, d.ArriveMeters, d.ReserveOffsetMeters, d.SweepIntervalTicks,
			d.RefillHealTicks, d.SupplyStandoffMeters);
	}

	/// <summary>
	/// What each planning strategist's squads are doing, for the debug HUD: per squad,
	/// its role, size and running task, and the zone it is buying time for. Empty
	/// under legacy.
	/// </summary>
	public string DescribeCommanders()
	{
		if (_commanderPlanning == null)
		{
			return string.Empty;
		}

		var text = new System.Text.StringBuilder();
		foreach (BotStrategist strategist in _commanders.Values)
		{
			Commander commander = strategist.Commander;
			if (commander == null)
			{
				continue;
			}

			if (text.Length > 0)
			{
				text.Append(" || ");
			}

			for (int s = 0; s < commander.Capacity; s++)
			{
				CommandSquad squad = commander.SquadAt(s);
				if (!squad.Active)
				{
					continue;
				}

				char role = squad.Role switch
				{
					CommandRole.Garrison => 'g',
					CommandRole.Scout => 's',
					CommandRole.Supply => 'r',
					_ => squad.Ready ? 'a' : 'f',
				};
				text.Append(role).Append(squad.Members).Append(' ').Append(commander.IntentOf(s).Goal).Append("  ");
			}

			if (commander.BuyTimeZone >= 0)
			{
				text.Append("| buying time");
			}
		}

		return text.ToString();
	}

	// ---- roster ------------------------------------------------------------

	/// <summary>
	/// Brings the bot roster to what <see cref="BotFillPolicy"/> asks for.
	///
	/// Removals happen all at once and additions one at a time. A seat a person
	/// wants has to be free now; a seat nobody wants can fill over the next few
	/// seconds, which also spreads the cost of building six characters over six
	/// ticks instead of one.
	/// </summary>
	private void Reconcile()
	{
		CombatManager combat = CombatManager.Instance;
		PlayerManager players = PlayerManager.Instance;
		if (combat == null || players == null)
		{
			return;
		}

		Census(combat, out int groundHumans, out int strategistHumans, out int reserved);

		// Spectators are somebody to run the bots for, and nobody a seat is kept for
		// (docs/AI_DEBUG.md §2).
		BotFill want = BotFillPolicy.Plan(new BotDemand(GroundTarget, StrategistTarget, groundHumans,
			strategistHumans, SnapshotCodec.MaxPlayers - reserved, combat.Teams.StrategistCap,
			players.SpectatorCount));

		// Seats an external policy is sitting in are counted as participants in the
		// census, not as backfill, so they come off both sides of the comparison:
		// the fill policy is being asked how many *bots* are wanted beside them.
		// RemoveOne never takes an attached seat, so these two are constant across
		// the loops below (docs/AGENT_API.md §2.1).
		int attachedGround = CountAttached(_pilots.Keys);
		int attachedStrategists = CountAttached(_commanders.Keys);

		while (_commanders.Count - attachedStrategists > want.Strategist && RemoveOne(_commanders.Keys))
		{
		}

		while (_pilots.Count - attachedGround > want.Ground && RemoveOne(_pilots.Keys))
		{
		}

		if (_commanders.Count - attachedStrategists < want.Strategist)
		{
			TryAdd(Team.Strategist);
		}
		else if (_pilots.Count - attachedGround < want.Ground)
		{
			TryAdd(Team.GroundForce);
		}
	}

	/// <summary>How many of these seats an external policy holds.</summary>
	private static int CountAttached(IEnumerable<int> peerIds)
	{
		AgentServer agents = AgentServer.Instance;
		if (agents == null)
		{
			return 0;
		}

		int count = 0;
		foreach (int peerId in peerIds)
		{
			if (agents.IsAttached(peerId))
			{
				count++;
			}
		}

		return count;
	}

	/// <summary>
	/// Counts the people on each side, and the roster slots that are neither theirs
	/// nor this director's.
	///
	/// A peer is a person unless this director is driving it, and a seat an external
	/// policy has attached to counts as a person too. That is a stronger
	/// test than <see cref="BotRoster.IsBot"/> alone, and it is the one that makes
	/// the bot id band safe: Godot draws client ids from the whole positive range,
	/// so one could in principle land inside the band, and when it does it is
	/// counted as the person it is.
	///
	/// <paramref name="reserved"/> comes off the seat budget rather than the head
	/// count, because a slot that is neither a bot nor a person is still a slot the
	/// snapshot has to carry.
	/// </summary>
	private void Census(CombatManager combat, out int ground, out int strategists, out int reserved)
	{
		ground = 0;
		strategists = 0;
		reserved = 0;

		NetworkManager net = NetworkManager.Instance;
		bool hostPlays = net?.HasLocalPlayer ?? true;
		int hostPeerId = net?.LocalPeerId ?? 1;

		for (int i = 0; i < combat.PlayerCount; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);
			if (player == null)
			{
				continue;
			}

			// A seat an external policy is driving is somebody playing, not backfill.
			// Without this an agent-only server — which is exactly what a training run
			// is — would see nobody connected, fill neither side, and hand the policy
			// an empty map to learn on (docs/AGENT_API.md §2).
			if (IsBot(player.PeerId) && !(AgentServer.Instance?.IsAttached(player.PeerId) ?? false))
			{
				continue;
			}

			// A dedicated server no longer spawns a character for itself, but if one
			// ever appears again it is a body nobody is behind and must not be counted
			// as somebody who wants to play.
			if (!hostPlays && player.PeerId == hostPeerId)
			{
				reserved++;
				continue;
			}

			if (player.Team == Team.Strategist)
			{
				strategists++;
			}
			else
			{
				ground++;
			}
		}
	}

	/// <summary>Adds one bot on <paramref name="team"/>. Returns its peer id, or 0.</summary>
	private int TryAdd(Team team)
	{
		CombatManager combat = CombatManager.Instance;
		PlayerManager players = PlayerManager.Instance;
		if (combat == null || players == null)
		{
			return 0;
		}

		int peerId = FreePeerId(players);
		if (peerId == 0)
		{
			return 0;
		}

		fps_controller character = players.SpawnBot(peerId);
		if (character == null)
		{
			return 0;
		}

		Team granted = combat.ServerAssignTeam(peerId, team);
		if (granted != team)
		{
			// The cap refused it. The policy already accounts for the cap, so this is
			// a disagreement worth hearing about rather than one to paper over.
			GD.PushWarning($"[bots] {BotRoster.NameOf(peerId)} asked for {team} and got {granted}");
			players.DespawnBot(peerId);
			return 0;
		}

		if (team == Team.Strategist)
		{
			_commanders[peerId] = new BotStrategist(peerId, StrategistTraits.Default, _commanderPlanning);
		}
		else
		{
			Equip(combat, peerId);
			_pilots[peerId] = new BotPilot(peerId, character, BotTraits.Default, GroundContacts, _groundPlanning,
				GroundCover);

			// A bot that plans perceives the strategist's fire (docs/TACTICS.md §5.7); a
			// legacy one would only pay for a pass nothing reads.
			if (combat.Find(peerId) is { } seat)
			{
				seat.PerceivesFire = _groundPlanning != null;
			}
		}

		GD.Print($"[bots] {BotRoster.NameOf(peerId)} joined as {team}");
		return peerId;
	}

	/// <summary>
	/// Takes the highest-numbered bot off the given roster. Last in, first out.
	///
	/// A seat an external policy is sitting in is not a candidate unless
	/// <paramref name="evictAttached"/> says so, which only <see cref="YieldSeat"/>
	/// does. The backfill's rule is that a bot holds a slot while nobody else wants
	/// it, and a policy is somebody who wants it — otherwise an agent-only server,
	/// which is exactly what a training run is, would have its seat taken away
	/// every half second because the fill policy sees no people (docs/AGENT_API.md
	/// §2.1). A person still outranks a policy: that is what the flag is for.
	/// </summary>
	private bool RemoveOne(IEnumerable<int> peerIds, bool evictAttached = false)
	{
		int last = 0;
		int lastAttached = 0;
		AgentServer agents = AgentServer.Instance;

		foreach (int peerId in peerIds)
		{
			if (agents != null && agents.IsAttached(peerId))
			{
				lastAttached = Math.Max(lastAttached, peerId);
				continue;
			}

			last = Math.Max(last, peerId);
		}

		if (last == 0 && evictAttached)
		{
			last = lastAttached;
		}

		if (last == 0)
		{
			return false;
		}

		GD.Print($"[bots] {BotRoster.NameOf(last)} left");

		// Despawning calls back into Release, which is what actually drops the pilot.
		PlayerManager.Instance?.DespawnBot(last);
		Release(last);
		return true;
	}

	/// <summary>
	/// The lowest bot id nobody is using. Checks the whole roster rather than only
	/// this director's, so a client that happened to be given an id in the band
	/// cannot be collided with.
	/// </summary>
	private static int FreePeerId(PlayerManager players)
	{
		for (int slot = 0; slot < BotRoster.MaxBots; slot++)
		{
			int peerId = BotRoster.PeerIdFor(slot);
			if (peerId != 0 && !players.HasPlayer(peerId))
			{
				return peerId;
			}
		}

		return 0;
	}

	/// <summary>
	/// Arms a fresh bot: a rifle, a DMR or a launcher, by roster slot, so six bots
	/// carry two of each, and the rest of the kit as <see cref="Kits"/> says.
	///
	/// Launchers were left out until armour arrived: the blast damages players on
	/// both sides (<c>CombatManager.Explode</c>, which spares friendly *units* and
	/// nobody else), and a bot that occasionally kills the person it spawned to help
	/// is worse than no bot. Now a tank, a pillbox and a sniper tower take nothing
	/// from a bullet (docs/NETCODE.md §10.6), and a ground force of bots with no
	/// launcher could not touch any of them. What makes one safe to carry is the
	/// pilot: it holds a launcher's fire while a teammate, or the bot itself, is
	/// inside the blast (<c>BotPilot.BlastEndangersFriends</c>).
	/// </summary>
	private void Equip(CombatManager combat, int peerId)
	{
		PlayerCombat player = combat.Find(peerId);
		if (player == null)
		{
			return;
		}

		int slot = BotRoster.SlotOf(peerId);
		byte large = slot % 3 == 2 ? WeaponCatalog.Launcher
			: (slot & 1) == 0 ? WeaponCatalog.Rifle
			: WeaponCatalog.Dmr;

		// The primary by slot, and the rest the default kit's — five magazines, three
		// grenades, no vest — or the primary's role's (docs/LOADOUT.md §8).
		LoadoutSelection kit = WeaponCatalog.ToV1(WeaponCatalog.DefaultLoadout);
		kit.Large = large;

		// In the old form, as the role kits are spelt (docs/LOADOUT.md §8), worn as the build
		// each primary's job has gone to (docs/LOADOUT_V2.md §8): the DMR's the marksman build,
		// the launcher's the HESH pump. Role builds proper are LR9's.
		player.PendingLoadout = WeaponCatalog.FromV1(BotKitNames.KitFor(Kits, kit, WeaponCatalog.LargeWeapons));
		player.Equip(player.PendingLoadout);
	}
}
