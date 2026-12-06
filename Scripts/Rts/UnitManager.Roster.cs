using System;
using System.Collections.Generic;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// The strategist side's squads 1–8 (docs/SQUADS.md §5, SQ4): units a strategist puts in a
/// numbered squad stay in it, as a control group does, until they are taken out, die or are
/// freed. The squads are the side's (<see cref="SquadRoster"/>, engine-free); either strategist
/// may set, add to, take from or disband any of them (SQ-D6), through the checks an order gets.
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

	/// <summary>The side's squads. Authority only: the HUD reads <see cref="TrySquad"/>.</summary>
	public SquadRoster Roster { get; } = new();

	/// <summary>
	/// Orders given to a member of an owned squad by anybody but its owner, this round
	/// (docs/SQUADS.md §7, the <c>squads</c> row). With a computer strategist sharing the side,
	/// anything but 0 is the squad claim failing.
	/// </summary>
	public int ForeignSquadOrders { get; private set; }

	private readonly RosterUnit[] _rosterUnits = new RosterUnit[SimConfig.MaxUnits];

	private readonly Dictionary<int, uint> _squadSent = new();
	private byte[] _squadPayload;
	private uint _squadPayloadVersion;
	private bool _squadPayloadValid;

	// The squads as the bar draws them: decoded from the last ServerSquadState on a client, and
	// from the authority's own roster, encoded and decoded, on the authority.
	private readonly SquadView[] _squadViews = new SquadView[SquadRoster.SquadCount];
	private readonly ushort[] _squadViewMembers = new ushort[SquadStateCodec.MaxMembers];
	private readonly byte[] _squadViewScratch = new byte[SquadStateCodec.MaxPayloadBytes];
	private int _squadViewCount;
	private uint _squadViewVersion;
	private bool _squadViewValid;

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

		int size = SquadStateCodec.Encode(Roster, _squadViewScratch);
		if (SquadStateCodec.TryDecode(_squadViewScratch.AsSpan(0, size), _squadViews, _squadViewMembers,
			out int count, out _))
		{
			_squadViewCount = count;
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

	// ---- server: the tick ---------------------------------------------------

	/// <summary>
	/// After <see cref="ServerBuild"/> and before the units think (docs/SQUADS.md §3): a squad
	/// whose owner is no longer a person or a policy in a strategist seat passes to the other.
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
	/// An order reached a unit: counted as foreign when the unit is in a squad somebody owns
	/// and the order is not theirs (the <c>squads</c> row).
	/// </summary>
	private void CountSquadOrder(ushort unitId, int senderPeerId)
	{
		int squad = Roster.SquadOf(unitId);
		if (squad >= 0 && Roster.At(squad).Owner is var owner && owner != 0 && owner != senderPeerId)
		{
			ForeignSquadOrders++;
		}
	}

	/// <summary>A new round: no squads, and every strategist told so.</summary>
	private void ResetRoster()
	{
		Roster.Clear();
		ForeignSquadOrders = 0;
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
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = Roster.At(s);
			squads += squad.Members > 0 ? 1 : 0;
			commands += squad.HasCommand ? 1 : 0;
		}

		return $"{squads}/{SquadRoster.SquadCount}  {Roster.MemberCount} units  {commands} commanded"
			+ $"  {ForeignSquadOrders} foreign  board {Squads.Evictions} recycled"
			+ (Roster.Overflows > 0 ? $"  {Roster.Overflows} dropped" : string.Empty);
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

			if (!_squadPayloadValid || _squadPayloadVersion != version)
			{
				_squadPayload = SquadStateCodec.Encode(Roster);
				_squadPayloadVersion = version;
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
		if (SquadStateCodec.TryDecode(payload, _squadViews, _squadViewMembers, out int count, out _))
		{
			_squadViewCount = count;
			SquadViewRevision++;
		}
	}
}
