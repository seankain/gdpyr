using System;
using System.Collections.Generic;
using Gdpyr.Bots;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Gdpyr.Sim.Htn;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// The strategist side's squads 1–8 (docs/SQUADS.md §5, SQ4): units a strategist puts in a
/// numbered squad stay in it, as a control group does, until they are taken out, die or are
/// freed. The squads are the side's (<see cref="SquadRoster"/>, engine-free); either strategist
/// may set, add to, take from or disband any of them (SQ-D6), through the checks an order gets.
///
/// A squad command (§6.1, SQ5) gives one of the five plain orders to every attached member of
/// the squads it names, in one <see cref="ApplyOrder"/>, as the commanding strategist, who owns
/// them from then on; it is the squads' standing command. A direct order to a member detaches
/// it until the squad's next command (SQ-D5). A unit a production rule makes joins the rule's
/// squad at the door and gets the standing command rather than the Move to the rally point
/// (§5.3).
///
/// A Take or an Assault (§6.2–§6.7, SQ6) is a plan: the squads named gather at a staging point
/// and strike together, run by <see cref="SquadCommands"/> over the commander's squad domain,
/// one context a squad. Its intent goes to the attached members through
/// <see cref="ApplyOrder"/> as the squads' owner, and onto the board through
/// <see cref="SquadIntents"/>. Under <c>--bot-ai legacy</c> it strikes at once.
///
/// A unit in a squad owned by a person or a policy is theirs for as long as it is in it: a
/// computer strategist sharing the side never orders it (§5.2). A squad's owner who is no
/// longer a person or a policy in a strategist seat hands it to the other, or, with nobody
/// there, it keeps its members and loses its owner and command. A new round empties it.
///
/// The squads go to strategist peers only, as <c>ServerSquadState</c>, whole, at most at the
/// barracks report's 5 Hz and only when they changed, and whole to a peer that takes the
/// chair (docs/NETCODE.md §6.3). The authority reads its own roster through the same codec,
/// so that the host's squad bar and a client's are drawn from the same thing.
/// </summary>
public partial class UnitManager
{
	private const int DisbandSquadBytes = 3;

	/// <summary>Bytes counted for a squad command, for the bandwidth HUD (docs/SQUADS.md §8).</summary>
	private const int SquadCommandBytes = 36;

	/// <summary>The side's squads. Authority only: the HUD reads <see cref="TrySquad"/>.</summary>
	public SquadRoster Roster { get; } = new();

	/// <summary>
	/// Orders given to a member of an owned squad by anybody but its owner, this round
	/// (docs/SQUADS.md §7, the <c>squads</c> row). With a computer strategist sharing the side,
	/// anything but 0 is the squad claim failing.
	/// </summary>
	public int ForeignSquadOrders { get; private set; }

	private readonly RosterUnit[] _rosterUnits = new RosterUnit[SimConfig.MaxUnits];

	// A squad command's members, as the roster lists them and as ApplyOrder takes them.
	private readonly ushort[] _commandMembers = new ushort[SimConfig.MaxUnits];
	private readonly int[] _commandIds = new int[SimConfig.MaxUnits];

	/// <summary>Take and Assault commands given this round (docs/SQUADS.md §6.2–§6.3).</summary>
	public int PlannedSquadCommands { get; private set; }

	/// <summary>
	/// The executor of a person's Take and Assault (docs/SQUADS.md §6.6): the commander's squad
	/// domain under htn, the strike at once under legacy. Null until the bot AI is resolved, and
	/// on a client.
	/// </summary>
	public SquadCommands SquadCommands => _squadCommands;

	/// <summary>
	/// Whether a Take or an Assault gathers before it strikes: false under <c>--bot-ai legacy</c>
	/// (§6.7), which the card says. Read from the server's squad state on a client.
	/// </summary>
	public bool SquadCommandsGather => IsAuthority ? _squadCommands?.Plans ?? true : _squadViewGathers;

	private SquadCommands _squadCommands;
	private readonly SquadIntents _squadIntents = new();
	private readonly CommandMember[] _squadCommandUnits = new CommandMember[SimConfig.MaxUnits];
	private readonly IntentUnit[] _squadIntentUnits = new IntentUnit[SimConfig.MaxUnits];
	private readonly ushort[] _squadStrikers = new ushort[SimConfig.MaxUnits];
	private readonly int[] _squadBatch = new int[SimConfig.MaxUnits];
	private readonly Vector3[] _runningAttackPoints = new Vector3[SquadRoster.SquadCount];

	// What each squad's last squad_command record said (docs/SQUADS.md §9).
	private readonly SquadReport[] _squadReported = new SquadReport[SquadRoster.SquadCount];

	private readonly Dictionary<int, uint> _squadSent = new();
	private byte[] _squadPayload;
	private uint _squadPayloadVersion;
	private bool _squadPayloadValid;
	private bool _squadPayloadGathers;

	// The squads as the bar draws them: decoded from the last ServerSquadState on a client, and
	// from the authority's own roster, encoded and decoded, on the authority.
	private readonly SquadView[] _squadViews = new SquadView[SquadRoster.SquadCount];
	private readonly ushort[] _squadViewMembers = new ushort[SquadStateCodec.MaxMembers];
	private readonly byte[] _squadViewScratch = new byte[SquadStateCodec.MaxPayloadBytes];
	private int _squadViewCount;
	private uint _squadViewVersion;
	private bool _squadViewValid;
	private bool _squadViewGathers = true;

	/// <summary>Bumped whenever the squads the HUD reads change, on either side of the wire.</summary>
	public uint SquadViewRevision { get; private set; }

	/// <summary>Squad <paramref name="squad"/> (0–7), as the bar draws it. False for one with nothing in it and nobody's.</summary>
	public bool TrySquad(int squad, out SquadView view)
	{
		RefreshSquadViews();
		for (int i = 0; i < _squadViewCount; i++)
		{
			if (_squadViews[i].Squad == squad)
			{
				view = _squadViews[i];
				return true;
			}
		}

		view = default;
		return false;
	}

	/// <summary>A squad's members as <see cref="TrySquad"/> read them: the attached first, the detached last.</summary>
	public ReadOnlySpan<ushort> SquadMembers(in SquadView view) =>
		view.MemberStart >= 0 && view.MemberStart + view.Members <= _squadViewMembers.Length
			? _squadViewMembers.AsSpan(view.MemberStart, view.Members)
			: ReadOnlySpan<ushort>.Empty;

	/// <summary>
	/// The middle of squad <paramref name="squad"/>'s members on the field, and how many there
	/// are, as the HUD knows them: for the bar, the minimap's number and the camera's centring
	/// (docs/SQUADS.md §7). False for a squad with nobody on the field.
	/// </summary>
	public bool TrySquadCentroid(int squad, out Vector3 centroid, out int onField)
	{
		centroid = Vector3.Zero;
		onField = 0;
		if (!TrySquad(squad, out SquadView view))
		{
			return false;
		}

		ReadOnlySpan<ushort> members = SquadMembers(view);
		Vector3 sum = Vector3.Zero;
		for (int i = 0; i < members.Length; i++)
		{
			if (Find(members[i]) is { IsOnField: true } unit)
			{
				sum += unit.GlobalPosition;
				onField++;
			}
		}

		if (onField == 0)
		{
			return false;
		}

		centroid = sum / onField;
		return true;
	}

	/// <summary>The squad (0–7) a unit is in, as the HUD knows it, or -1.</summary>
	public int SquadOfUnit(ushort unitId)
	{
		RefreshSquadViews();
		for (int i = 0; i < _squadViewCount; i++)
		{
			if (SquadMembers(_squadViews[i]).IndexOf(unitId) >= 0)
			{
				return _squadViews[i].Squad;
			}
		}

		return -1;
	}

	/// <summary>
	/// Whether a unit is in a squad whose owner is a person or a policy in a strategist seat
	/// other than <paramref name="exceptPeer"/>: the squad claim (docs/SQUADS.md §5.2). Authority only.
	/// </summary>
	public bool IsInCommandedSquad(ushort unitId, int exceptPeer)
	{
		int squad = Roster.SquadOf(unitId);
		if (squad < 0 || CombatManager.Instance is not { } combat)
		{
			return false;
		}

		int owner = Roster.At(squad).Owner;
		return owner != 0 && owner != exceptPeer && IsCommandingPeer(combat, owner);
	}

	private void RefreshSquadViews()
	{
		if (!IsAuthority || (_squadViewValid && _squadViewVersion == Roster.Version))
		{
			return;
		}

		int size = SquadStateCodec.Encode(Roster, _squadViewScratch, SquadCommandsGather);
		if (SquadStateCodec.TryDecode(_squadViewScratch.AsSpan(0, size), _squadViews, _squadViewMembers,
			out int count, out _, out bool gathers))
		{
			_squadViewCount = count;
			_squadViewGathers = gathers;
		}

		_squadViewVersion = Roster.Version;
		_squadViewValid = true;
		SquadViewRevision++;
	}

	// ---- requests -----------------------------------------------------------

	/// <summary>
	/// Sets squad <paramref name="squad"/> (0–7) to the units, adds them to it, or takes them
	/// out (docs/SQUADS.md §5.1). Applied at once on the authority; a client asks.
	/// </summary>
	public void RequestSquadMembers(int squad, RosterMode mode, int[] unitIds)
	{
		if (unitIds == null || !SquadRoster.IsSquad(squad))
		{
			return;
		}

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientSquadMembers, (byte)squad, (byte)mode, unitIds);
			net.Stats.RecordSent(5 + (unitIds.Length * 4));
			return;
		}

		ApplySquadMembers(net?.LocalPeerId ?? 1, squad, (byte)mode, unitIds);
	}

	/// <summary>Empties squad <paramref name="squad"/> and forgets its owner and command; its units keep their orders.</summary>
	public void RequestDisbandSquad(int squad)
	{
		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientDisbandSquad, (byte)squad);
			net.Stats.RecordSent(DisbandSquadBytes);
			return;
		}

		ApplyDisbandSquad(net?.LocalPeerId ?? 1, squad);
	}

	/// <summary>
	/// Commands the squads named in <paramref name="squads"/> (a bit per squad, 0–7) together
	/// (docs/SQUADS.md §6.1): the order goes to their attached members and becomes their
	/// standing command. Applied at once on the authority; a client asks.
	/// </summary>
	public void RequestSquadCommand(byte squads, SquadCommandKind kind, Vector3 target, int targetOwnerId,
		bool staged = false, Vector3 staging = default)
	{
		if (squads == 0)
		{
			return;
		}

		NetworkManager net = NetworkManager.Instance;
		if (net != null && net.IsClient)
		{
			RpcId(1, MethodName.ClientSquadCommand, squads, (byte)kind, target, targetOwnerId, staged, staging);
			net.Stats.RecordSent(SquadCommandBytes);
			return;
		}

		ApplySquadCommand(net?.LocalPeerId ?? 1, squads, (byte)kind, target, targetOwnerId, staged, staging);
	}

	/// <summary>An agent seat's <c>squad_order</c> command (docs/SQUADS.md §9): the checks a person's request gets.</summary>
	public void ServerSquadCommand(int senderPeerId, byte squads, SquadCommandKind kind, Vector3 target,
		int targetOwnerId, bool staged = false, Vector3 staging = default)
	{
		if (IsAuthority)
		{
			ApplySquadCommand(senderPeerId, squads, (byte)kind, target, targetOwnerId, staged, staging);
		}
	}

	/// <summary>An agent seat's <c>squad</c> command (docs/SQUADS.md §9): the checks a person's request gets.</summary>
	public void ServerSquadMembers(int senderPeerId, int squad, RosterMode mode, ReadOnlySpan<int> unitIds)
	{
		if (IsAuthority)
		{
			ApplySquadMembers(senderPeerId, squad, (byte)mode, unitIds);
		}
	}

	/// <summary>An agent seat's <c>disband</c> command.</summary>
	public void ServerDisbandSquad(int senderPeerId, int squad)
	{
		if (IsAuthority)
		{
			ApplyDisbandSquad(senderPeerId, squad);
		}
	}

	/// <summary>
	/// A scenario's unit spawned into a squad (docs/AGENT_API.md §9.1, docs/SQUADS.md §9): it
	/// joins squad <paramref name="squad"/> (0–7) as <paramref name="peer"/>, the strategist seat
	/// it answers to, who owns the squad from now when nobody did. Harness-only, as the rest of
	/// the spawn op is: a policy forms squads with the <c>squad</c> command. Null, or why not.
	/// </summary>
	public string ServerJoinPlacedSquad(ushort unitId, int squad, int peer)
	{
		if (!SquadRoster.IsSquad(squad))
		{
			return $"squad {squad + 1} is not one of 1-{SquadRoster.SquadCount}";
		}

		Unit unit = Find(unitId);
		if (unit == null || unit.Team != Team.Strategist)
		{
			return $"unit {unitId} is not one of the strategist side's";
		}

		if (unit.IsAircraft)
		{
			return "an aircraft is in no squad (docs/SQUADS.md §5.1)";
		}

		return Roster.Join(squad, new RosterUnit(unitId), peer, NetworkManager.Instance?.Tick ?? 0)
			? null
			: "the roster is full";
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSquadMembers(byte squad, byte mode, int[] unitIds)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(5 + ((unitIds?.Length ?? 0) * 4));
		ApplySquadMembers(Multiplayer.GetRemoteSenderId(), squad, mode, unitIds);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientSquadCommand(byte squads, byte kind, Vector3 target, int targetOwnerId, bool staged,
		Vector3 staging)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(SquadCommandBytes);
		ApplySquadCommand(Multiplayer.GetRemoteSenderId(), squads, kind, target, targetOwnerId, staged, staging);
	}

	[Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ClientDisbandSquad(byte squad)
	{
		if (NetworkManager.Instance is not { IsServer: true })
		{
			return;
		}

		NetworkManager.Instance.Stats.RecordReceived(DisbandSquadBytes);
		ApplyDisbandSquad(Multiplayer.GetRemoteSenderId(), squad);
	}

	/// <summary>
	/// Validates and applies a member request, by <see cref="ApplyOrder"/>'s rules (docs/SQUADS.md
	/// §8): the sender is a strategist, the squad and the mode exist, each id is well formed and
	/// names a unit of the sender's side. Those count in <see cref="RejectedOrders"/>. A unit that
	/// died, got into a vehicle or was freed a moment ago is skipped without counting, as is an
	/// aircraft, which no squad takes (§5.1).
	/// </summary>
	private void ApplySquadMembers(int senderPeerId, int squad, byte mode, ReadOnlySpan<int> unitIds)
	{
		Team senderTeam = CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce;
		if (senderTeam != Team.Strategist || !SquadRoster.IsSquad(squad) || mode > (byte)RosterMode.Remove)
		{
			RejectedOrders++;
			return;
		}

		int count = 0;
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

			if (count < _rosterUnits.Length)
			{
				_rosterUnits[count++] = new RosterUnit(unit.UnitId, unit.IsAircraft);
			}
		}

		Roster.Apply(squad, (RosterMode)mode, _rosterUnits.AsSpan(0, count), senderPeerId,
			NetworkManager.Instance?.Tick ?? 0);
	}

	private void ApplyDisbandSquad(int senderPeerId, int squad)
	{
		if ((CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce) != Team.Strategist
			|| !SquadRoster.IsSquad(squad))
		{
			RejectedOrders++;
			return;
		}

		Roster.Disband(squad);
	}

	/// <summary>
	/// Validates and applies a squad command (docs/SQUADS.md §6.1, §8), by
	/// <see cref="SquadCommandRequest.Check"/>: the sender is a strategist, the command names a
	/// squad, and the kind is one of the seven. Those count in <see cref="RejectedOrders"/>.
	///
	/// A plain order becomes the standing command of every squad named, which the sender owns
	/// from now (SQ-D6); every member is attached again (SQ-D5), and the attached members get
	/// the order through one <see cref="ApplyOrder"/>, so that the squads are one board squad,
	/// as one order's units are. A member riding, dead or freed a moment ago is skipped there
	/// without counting. A Stop gives a stop and clears the standing command. A squad with no
	/// member on the field keeps the command for the units a rule sends it (§5.3).
	///
	/// A Take or an Assault is <see cref="ApplyPlannedSquadCommand"/>'s.
	/// </summary>
	private void ApplySquadCommand(int senderPeerId, byte squads, byte kind, Vector3 target, int targetOwnerId,
		bool staged, Vector3 staging)
	{
		bool strategist = (CombatManager.Instance?.TeamOf(senderPeerId) ?? Team.GroundForce) == Team.Strategist;
		SquadCommandVerdict verdict = SquadCommandRequest.Check(strategist, squads, kind);
		if (verdict == SquadCommandVerdict.Planned)
		{
			ApplyPlannedSquadCommand(senderPeerId, squads, (SquadCommandKind)kind, target, targetOwnerId, staged,
				staging);
			return;
		}

		if (verdict != SquadCommandVerdict.Plain)
		{
			RejectedOrders += SquadCommandRequest.Counts(verdict) ? 1 : 0;
			return;
		}

		var ordered = (OrderKind)kind;
		var command = new RosterCommand
		{
			Kind = (SquadCommandKind)kind,
			Target = target,
			TargetOwnerId = UnitOrder.NamesTarget(ordered) ? targetOwnerId : OwnerId.None,
			StagingPoint = staging,
			HasStaging = staged,
		};
		uint tick = NetworkManager.Instance?.Tick ?? 0;
		int count = Roster.Command(squads, command, senderPeerId, tick, _commandMembers);
		for (int i = 0; i < count; i++)
		{
			_commandIds[i] = _commandMembers[i];
		}

		EmitSquadCommands(squads, (SquadCommandKind)kind, target, tick);
		if (count > 0)
		{
			ApplyOrder(senderPeerId, _commandIds.AsSpan(0, count), kind, target, targetOwnerId, squadOrder: true);
		}
	}

	/// <summary>
	/// A Take or an Assault (docs/SQUADS.md §6.2–§6.5), already checked as a squad command. A
	/// Take's point snaps to the node whose capture pad covers it; a point on no node is
	/// refused and counted, which an honest client never sends. The staging point is the one
	/// the person placed, else <see cref="StagingRules.Point"/> from the attached members'
	/// centroid, snapped to the navigation mesh as the computer strategist's points are. The
	/// attack point is kept <see cref="RosterTraits.SpacingMeters"/> off every running one of the
	/// sender's, inside the node, so that the board never merges two commands (§6.5). The
	/// squads named become one group, gathering; the executor gives the order on its next
	/// decision.
	/// </summary>
	private void ApplyPlannedSquadCommand(int senderPeerId, byte squads, SquadCommandKind kind, Vector3 target,
		int targetOwnerId, bool staged, Vector3 staging)
	{
		if (!target.IsFinite() || (staged && !staging.IsFinite()))
		{
			RejectedOrders++;
			return;
		}

		ResourceNode node = NodeCovering(target);
		if (kind == SquadCommandKind.Take)
		{
			if (node == null)
			{
				RejectedOrders += SquadCommandRequest.Counts(SquadCommandVerdict.NoNode) ? 1 : 0;
				return;
			}

			target = node.GlobalPosition;
			targetOwnerId = OwnerId.None;
		}

		Vector3 sum = Vector3.Zero;
		int onField = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (!SquadRoster.Names(squads, s))
			{
				continue;
			}

			int members = Roster.MembersOf(s, _commandMembers, RosterFilter.Attached);
			for (int m = 0; m < members; m++)
			{
				if (Find(_commandMembers[m]) is { IsOnField: true } unit)
				{
					sum += unit.GlobalPosition;
					onField++;
				}
			}
		}

		Vector3 centroid = onField > 0 ? sum / onField : target;
		CommanderTraits traits = _squadCommands?.CommanderTraits ?? CommanderTraits.Default;
		Vector3 stagingPoint = BotStrategist.Reachable(staged ? staging : StagingRules.Point(traits, target, centroid));

		int running = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad other = Roster.At(s);
			if (!SquadRoster.Names(squads, s) && other.Owner == senderPeerId && other.Command.Runs
				&& other.Command.Phase != RosterPhase.Done)
			{
				_runningAttackPoints[running++] = other.Command.Target;
			}
		}

		Vector3 attack = SquadCommands.AttackPoint(RosterTraits.Default, target, centroid,
			node?.GlobalPosition ?? target, node?.CaptureRadiusMeters ?? 0f, _runningAttackPoints.AsSpan(0, running));
		var command = new RosterCommand
		{
			Kind = kind,
			Target = attack,
			TargetOwnerId = kind == SquadCommandKind.Assault ? targetOwnerId : OwnerId.None,
			StagingPoint = stagingPoint,
			HasStaging = true,
			StagingChosen = staged,
			Phase = RosterPhase.Gathering,
		};
		uint tick = NetworkManager.Instance?.Tick ?? 0;
		Roster.Command(squads, command, senderPeerId, tick, _commandMembers);
		PlannedSquadCommands++;
		EmitSquadCommands(squads, kind, attack, tick);
	}

	/// <summary>The resource node whose capture pad covers <paramref name="point"/> (§6.2), or null.</summary>
	internal static ResourceNode NodeCovering(Vector3 point)
	{
		EconomyService economy = CombatManager.Instance?.Economy;
		for (int i = 0; economy != null && i < economy.NodeCount; i++)
		{
			ResourceNode node = economy.NodeAt(i);
			if (node != null && node.Covers(point))
			{
				return node;
			}
		}

		return null;
	}

	/// <summary>
	/// A unit a production rule made, on the tick it leaves the door (docs/SQUADS.md §5.3): it
	/// joins the squad the rule names, and gets the squad's standing command, given as the
	/// squad's owner, in place of the Move to the rally point it came out with. Through
	/// <see cref="ApplyOrder"/> it merges into the squad's board squad, whose issuer, kind,
	/// contact and point it shares. A rule naming no squad, an entry queued by hand, an
	/// aircraft and a squad with no standing command leave it on the Move, as before; the
	/// Move has no issuer, so a unit in no squad is the side's, a computer strategist's
	/// included (HTN_BOTS.md §8, D1).
	/// </summary>
	private void JoinRuleSquad(Unit unit, byte tag, uint tick)
	{
		ProductionRule rule = Production.At(ProductionRules.RuleOf(tag));
		if (!rule.Active || rule.Squad == 0)
		{
			return;
		}

		int squad = rule.Squad - 1;
		if (!Roster.Join(squad, new RosterUnit(unit.UnitId, unit.IsAircraft), rule.Setter, tick))
		{
			return;
		}

		RosterSquad joined = Roster.At(squad);
		if (!SquadRoster.TryReinforcement(joined.Command, out OrderKind kind, out Vector3 target, out int contact)
			|| CombatManager.Instance is not { } combat || !IsCommandingPeer(combat, joined.Owner))
		{
			return;
		}

		_commandIds[0] = unit.UnitId;
		ApplyOrder(joined.Owner, _commandIds.AsSpan(0, 1), (byte)kind, target, contact, squadOrder: true);
	}

	// ---- server: the tick ---------------------------------------------------

	/// <summary>
	/// After <see cref="ServerBuild"/> and before the units think (docs/SQUADS.md §3): a squad
	/// whose owner is no longer a person or a policy in a strategist seat passes to the other;
	/// then the running Takes and Assaults decide, so that the units read the board phase they
	/// write on the same tick.
	/// </summary>
	private void ServerSquads(uint tick)
	{
		if (Roster.MemberCount == 0 && Roster.Version == 0)
		{
			return;
		}

		if (CombatManager.Instance is not { } combat)
		{
			return;
		}

		HandOverSquads(combat);
		if (_squadCommands != null)
		{
			RunSquadCommands(tick, combat);
		}

		ReportSquadPhases(tick);
	}

	/// <summary>A squad whose owner is no longer a person or a policy in a strategist seat passes to the other (§5.1).</summary>
	private void HandOverSquads(CombatManager combat)
	{
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			int owner = Roster.At(s).Owner;
			if (owner != 0 && !IsCommandingPeer(combat, owner))
			{
				int to = CommandingPeerOtherThan(combat, owner);
				Roster.HandOver(owner, to);
				GD.Print($"[rts] squads of peer {owner} "
					+ (to != 0 ? $"pass to peer {to}" : "lose their owner and command: no strategist left")
					+ " (docs/SQUADS.md §5.1)");
			}
		}
	}

	/// <summary>
	/// The executor's tick (docs/SQUADS.md §6.6): a squad with no Take or Assault running drops
	/// its plan; the lead of each running group decides when it is due, with the group's
	/// attached members on the field; and the intent goes to them as the owner.
	/// </summary>
	private void RunSquadCommands(uint tick, CombatManager combat)
	{
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = Roster.At(s);
			if (!squad.Command.Runs)
			{
				_squadCommands.Release(s);
				continue;
			}

			if (Roster.LeadOf(s) != s || !_squadCommands.Due(Roster, s, tick) || !IsCommandingPeer(combat, squad.Owner))
			{
				continue;
			}

			int count = CollectCommandUnits(s);
			var senses = new CommandSenses { Contacts = combat.Visibility?.Contacts };
			RosterCommand command = squad.Command;
			if (OwnerId.IsPeer(command.TargetOwnerId))
			{
				senses.ContactGone = combat.Find(OwnerId.PeerOf(command.TargetOwnerId)) is not { IsAlive: true };
			}

			if (command.Kind == SquadCommandKind.Take)
			{
				senses.NodeHeld = NodeCovering(command.Target)?.Capture.Owner == NodeHolder.Strategist;
			}

			CommandIntent intent = _squadCommands.Decide(Roster, s, tick, _squadCommandUnits.AsSpan(0, count), senses);
			GiveSquadIntent(squad.Owner, Roster.At(s).Command, intent, count);
		}
	}

	/// <summary>The attached members on the field of the group <paramref name="lead"/> leads, into <see cref="_squadCommandUnits"/>.</summary>
	private int CollectCommandUnits(int lead)
	{
		byte group = Roster.GroupOf(lead);
		int count = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (!SquadRoster.Names(group, s))
			{
				continue;
			}

			int members = Roster.MembersOf(s, _commandMembers, RosterFilter.Attached);
			for (int m = 0; m < members && count < _squadCommandUnits.Length; m++)
			{
				Unit unit = Find(_commandMembers[m]);
				if (unit == null || !unit.IsOnField)
				{
					continue;
				}

				_squadCommandUnits[count++] = new CommandMember
				{
					Unit = new IntentUnit
					{
						Id = unit.UnitId,
						State = unit.State,
						Order = unit.Order.Kind,
						OrderTarget = unit.Order.Target,
						OrderTargetOwnerId = unit.Order.TargetOwnerId,
					},
					Position = unit.GlobalPosition,
					Counted = Roster.IsCounted(unit.UnitId),
					Support = unit.Definition is { CanConstruct: true } or { IsSupply: true },
				};
			}
		}

		return count;
	}

	/// <summary>
	/// A decision's intent onto the group's members, as <paramref name="owner"/> (§6.2): the
	/// striking members that need its order get it in one batch, and their board squad is
	/// written; builders and supply trucks get the move to the staging point.
	/// </summary>
	private void GiveSquadIntent(int owner, in RosterCommand command, in CommandIntent intent, int count)
	{
		if (intent.Goal == CommandGoal.None)
		{
			return;
		}

		int strikers = 0;
		for (int i = 0; i < count; i++)
		{
			if (!_squadCommandUnits[i].Support)
			{
				_squadIntentUnits[strikers] = _squadCommandUnits[i].Unit;
				_squadStrikers[strikers++] = _squadCommandUnits[i].Unit.Id;
			}
		}

		int batch = SquadIntents.Select(intent, _squadIntentUnits.AsSpan(0, strikers), StrategistTraits.Default,
			_squadBatch);
		if (batch > 0)
		{
			ApplyOrder(owner, _squadBatch.AsSpan(0, batch), (byte)intent.Order, intent.Point, intent.TargetOwnerId,
				squadOrder: true);
		}

		_squadIntents.WriteBoard(Squads, owner, _squadStrikers.AsSpan(0, strikers), intent);

		int support = 0;
		for (int i = 0; i < count; i++)
		{
			if (_squadCommandUnits[i].Support)
			{
				_squadIntentUnits[support++] = _squadCommandUnits[i].Unit;
			}
		}

		if (support == 0)
		{
			return;
		}

		CommandIntent station = SquadCommands.SupportIntent(command, intent);
		batch = SquadIntents.Select(station, _squadIntentUnits.AsSpan(0, support), StrategistTraits.Default,
			_squadBatch);
		if (batch > 0)
		{
			ApplyOrder(owner, _squadBatch.AsSpan(0, batch), (byte)station.Order, station.Point, station.TargetOwnerId,
				squadOrder: true);
		}
	}

	/// <summary>
	/// A direct order reached a unit: one that is not its squad's command (SQ-D5). A member is
	/// detached from the squad's command until the squad's next one, and stays a member. The
	/// order is counted as foreign when the squad is somebody's and the order is not theirs
	/// (the <c>squads</c> row).
	/// </summary>
	private void DirectSquadOrder(ushort unitId, int senderPeerId)
	{
		int squad = Roster.SquadOf(unitId);
		if (squad < 0)
		{
			return;
		}

		int owner = Roster.At(squad).Owner;
		if (owner != 0 && owner != senderPeerId)
		{
			ForeignSquadOrders++;
		}

		int foreign = Roster.At(squad).ForeignOrders;
		Roster.Detach(unitId, senderPeerId);
		if (Roster.At(squad).ForeignOrders > foreign)
		{
			EmitSquadCommand(squad, NetworkManager.Instance?.Tick ?? 0);
		}
	}

	// ---- the agent stream ---------------------------------------------------

	/// <summary>
	/// A <c>squad_command</c> record (docs/SQUADS.md §9) for every squad a command was just
	/// given to: <paramref name="kind"/> as given, so that a stop, which the roster does not
	/// keep, is a record of one, at <paramref name="point"/>, its target.
	/// </summary>
	private void EmitSquadCommands(byte squads, SquadCommandKind kind, Vector3 point, uint tick)
	{
		if (AgentEventBus.Active == null)
		{
			return;
		}

		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (!SquadRoster.Names(squads, s))
			{
				continue;
			}

			if (kind == SquadCommandKind.Stop)
			{
				RosterSquad squad = Roster.At(s);
				AgentEventBus.Emit(AgentEventKind.SquadCommand, tick, squad.Owner, s + 1, (int)kind, point.X, point.Z,
					0f, (int)RosterPhase.None, squad.Members, squad.ForeignOrders);
				_squadReported[s] = default;
				continue;
			}

			EmitSquadCommand(s, tick);
		}
	}

	/// <summary>
	/// A <c>squad_command</c> record for squad <paramref name="squad"/> as the roster has it:
	/// its owner, its command and phase, where the phase's order points — a Take's or an
	/// Assault's staging point while it gathers, else its target — the seconds since the command
	/// was given, its members and its foreign orders since then.
	/// </summary>
	private void EmitSquadCommand(int squad, uint tick)
	{
		if (AgentEventBus.Active == null || !SquadRoster.IsSquad(squad))
		{
			return;
		}

		RosterSquad state = Roster.At(squad);
		RosterCommand command = state.Command;
		Vector3 point = command.Phase == RosterPhase.Gathering && command.HasStaging
			? command.StagingPoint
			: command.Target;
		float seconds = command.Kind != SquadCommandKind.None && tick >= command.Tick
			? (tick - command.Tick) / (float)SimConfig.TickRate
			: 0f;
		AgentEventBus.Emit(AgentEventKind.SquadCommand, tick, state.Owner, squad + 1, (int)command.Kind, point.X,
			point.Z, seconds, (int)command.Phase, state.Members, state.ForeignOrders);
		_squadReported[squad] = new SquadReport { Tick = command.Tick, Kind = command.Kind, Phase = command.Phase };
	}

	/// <summary>
	/// After the executor's decisions: a record for every squad whose Take or Assault changed
	/// phase since its last one — gathering to striking, striking to holding, an Assault done.
	/// A command given since then had its own record when it was given.
	/// </summary>
	private void ReportSquadPhases(uint tick)
	{
		if (AgentEventBus.Active == null)
		{
			return;
		}

		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterCommand command = Roster.At(s).Command;
			SquadReport reported = _squadReported[s];
			if (command.Kind != SquadCommandKind.None && command.Kind == reported.Kind && command.Tick == reported.Tick
				&& command.Phase != reported.Phase)
			{
				EmitSquadCommand(s, tick);
			}
		}
	}

	/// <summary>What the last <c>squad_command</c> record of a squad said, so a phase change is told once.</summary>
	private struct SquadReport
	{
		public uint Tick;
		public SquadCommandKind Kind;
		public RosterPhase Phase;
	}

	/// <summary>A new round: no squads, and every strategist told so.</summary>
	private void ResetRoster()
	{
		Roster.Clear();
		Array.Clear(_squadReported);
		_squadCommands?.Clear();
		ForeignSquadOrders = 0;
		PlannedSquadCommands = 0;
		if (!IsAuthority)
		{
			_squadViewCount = 0;
			SquadViewRevision++;
		}
	}

	/// <summary>
	/// The debug HUD's <c>squads</c> row (docs/SQUADS.md §7): squads, members, running
	/// commands, foreign orders to members, and the board's evictions.
	/// </summary>
	public string DescribeSquads()
	{
		int squads = 0;
		int commands = 0;
		int running = 0;
		int detached = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = Roster.At(s);
			squads += squad.Members > 0 ? 1 : 0;
			commands += squad.HasCommand ? 1 : 0;
			running += squad.Command.Runs && squad.Command.Phase != RosterPhase.Done ? 1 : 0;
			detached += squad.Detached;
		}

		return $"{squads}/{SquadRoster.SquadCount}  {Roster.MemberCount} units  {detached} detached  {commands} commanded"
			+ $"  {running} take/assault  {ForeignSquadOrders} foreign  board {Squads.Evictions} recycled"
			+ (Roster.Overflows > 0 ? $"  {Roster.Overflows} dropped" : string.Empty)
			+ (_squadCommands is { Plans: false } ? "  no gathering (legacy)" : string.Empty);
	}

	// ---- server: state ------------------------------------------------------

	/// <summary>The squads to every strategist peer that has not been sent this version, whole.</summary>
	private void SendSquadState()
	{
		if (!Multiplayer.HasMultiplayerPeer() || CombatManager.Instance is not { } combat)
		{
			return;
		}

		int[] peers = Multiplayer.GetPeers();
		for (int i = 0; i < peers.Length; i++)
		{
			int peerId = peers[i];
			if (combat.TeamOf(peerId) != Team.Strategist)
			{
				_squadSent.Remove(peerId);
				continue;
			}

			uint version = Roster.Version;
			if (_squadSent.TryGetValue(peerId, out uint sent) && sent == version)
			{
				continue;
			}

			bool gathers = SquadCommandsGather;
			if (!_squadPayloadValid || _squadPayloadVersion != version || _squadPayloadGathers != gathers)
			{
				_squadPayload = SquadStateCodec.Encode(Roster, gathers);
				_squadPayloadVersion = version;
				_squadPayloadGathers = gathers;
				_squadPayloadValid = true;
			}

			RpcId(peerId, MethodName.ServerSquadState, _squadPayload);
			NetworkManager.Instance?.Stats.RecordSent(_squadPayload.Length);
			_squadSent[peerId] = version;
		}
	}

	// ---- client -------------------------------------------------------------

	/// <summary>Server → strategist clients: the side's squads, whole.</summary>
	[Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
		TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
	private void ServerSquadState(byte[] payload)
	{
		NetworkManager.Instance?.Stats.RecordReceived(payload?.Length ?? 0);
		if (SquadStateCodec.TryDecode(payload, _squadViews, _squadViewMembers, out int count, out _, out bool gathers))
		{
			_squadViewCount = count;
			_squadViewGathers = gathers;
			SquadViewRevision++;
		}
	}
}
