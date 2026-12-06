using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// What a roster squad is told to do (docs/SQUADS.md §6). The five plain orders carry
/// <see cref="OrderKind"/>'s numbers; <see cref="Take"/> and <see cref="Assault"/> follow. An
/// enum of its own: <see cref="OrderKind"/> 6 and 7 stay Build and Embark.
/// </summary>
public enum SquadCommandKind : byte
{
	/// <summary>No standing command: never commanded, or stopped.</summary>
	None = 0,

	Move = 1,

	Attack = 2,

	Patrol = 3,

	Defend = 4,

	/// <summary>Given as a stop; it clears the standing command and is never stored.</summary>
	Stop = 5,

	/// <summary>Gather, then take and hold a control point (§6.2).</summary>
	Take = 6,

	/// <summary>Gather, then strike a point or a contact, then defend where it ended (§6.3).</summary>
	Assault = 7,
}

/// <summary>Where a Take or an Assault is (§6.2–§6.3). A plain order has none.</summary>
public enum RosterPhase : byte
{
	None = 0,

	Gathering = 1,

	Striking = 2,

	/// <summary>A Take whose node is the side's: the same order holds it.</summary>
	Holding = 3,

	/// <summary>An Assault that has ended: the squad defends where it ended.</summary>
	Done = 4,
}

/// <summary>What a member request does to a squad (§8): set it to the units, add them, or take them out.</summary>
public enum RosterMode : byte
{
	Set = 0,

	Add = 1,

	Remove = 2,
}

/// <summary>Which members <see cref="SquadRoster.MembersOf"/> lists.</summary>
public enum RosterFilter : byte
{
	/// <summary>Every member.</summary>
	All = 0,

	/// <summary>Members under the squad's command: not detached by a direct order (SQ-D5).</summary>
	Attached = 1,

	/// <summary>Attached members that were in the squad when its command was given: the ones its gathering counts.</summary>
	Counted = 2,

	/// <summary>Members detached by a direct order (SQ-D5): <see cref="All"/> less <see cref="Attached"/>.</summary>
	Detached = 3,
}

/// <summary>A unit offered to a squad, and whether it is an aircraft, which no squad takes.</summary>
public readonly struct RosterUnit
{
	public RosterUnit(ushort id, bool aircraft = false)
	{
		Id = id;
		Aircraft = aircraft;
	}

	public ushort Id { get; }

	public bool Aircraft { get; }
}

/// <summary>A roster squad's standing command (§6), kept and given to reinforcements (§5.3).</summary>
public struct RosterCommand
{
	public SquadCommandKind Kind;

	/// <summary>The order's point: a destination, a node, or where a contact was.</summary>
	public Vector3 Target;

	/// <summary>The contact an attack or an assault names; <see cref="OwnerId.None"/> for none.</summary>
	public int TargetOwnerId;

	/// <summary>Where a Take or an Assault gathers; meaningful when <see cref="HasStaging"/>.</summary>
	public Vector3 StagingPoint;

	public bool HasStaging;

	/// <summary>The person placed the staging point (Shift+right-click) rather than the rule computing it (SQ-D7).</summary>
	public bool StagingChosen;

	public RosterPhase Phase;

	/// <summary>The tick it was given. A member that joined after it is not counted in its gathering.</summary>
	public uint Tick;

	/// <summary>
	/// The squads this command was given to together, a bit per squad 0–7 (§6.5): they share
	/// one staging point, one count and one board squad, and strike together. A squad given a
	/// later command leaves the group; the rest of it carries on.
	/// </summary>
	public byte Group;

	/// <summary>A Take or an Assault: a command with a plan, which gathers.</summary>
	public readonly bool Gathers => Kind is SquadCommandKind.Take or SquadCommandKind.Assault;

	/// <summary>A Take or an Assault that is gathering, striking, holding or done: what the executor plans.</summary>
	public readonly bool Runs => Gathers && Phase != RosterPhase.None;
}

/// <summary>One of a side's eight squads (§5): a <c>RosterSquad</c>, distinct from the board's <c>Squad</c> and the commander's <c>CommandSquad</c>.</summary>
public struct RosterSquad
{
	/// <summary>The peer whose squad it is: the last to command it, or to form it before anybody did (SQ-D6). Its orders are given as this peer. 0 for nobody.</summary>
	public int Owner;

	public RosterCommand Command;

	public int Members;

	/// <summary>Members detached by a direct order since the last command (SQ-D5).</summary>
	public int Detached;

	/// <summary>Orders from anybody but the owner to attached members since the last command.</summary>
	public int ForeignOrders;

	public readonly bool HasCommand => Command.Kind != SquadCommandKind.None;
}

/// <summary>
/// A side's eight squads (docs/SQUADS.md §5): numbered 1–8 on screen and 0–7 here and on the
/// wire, shared by the side's two strategists (SQ-D6). A squad outlives the order it was
/// given, as a control group does, and keeps a standing command its reinforcements get.
///
/// A unit is in one squad at most: setting or adding it to another takes it out of its old
/// one. It leaves when it dies or is freed. An aircraft is never in one. A direct order to a
/// member detaches it from the squad's command, and the squad's next command re-attaches every
/// member (SQ-D5). A member that joined after the command was given is not counted in its
/// gathering. An empty squad keeps its owner and command until it is disbanded, so that a
/// rule's units join it with the command it had.
///
/// The roster orders nobody: the engine half reads it and gives orders through
/// <c>ApplyOrder</c>. Engine-free, deterministic and allocation-free after construction: a
/// membership table of at most <see cref="SimConfig.MaxUnits"/> rows, searched linearly.
/// </summary>
public sealed class SquadRoster
{
	/// <summary>Squads a side has (§5.1).</summary>
	public const int SquadCount = 8;

	private readonly RosterSquad[] _squads = new RosterSquad[SquadCount];

	// Membership rows, packed at the front, in the order units joined.
	private readonly ushort[] _unit;
	private readonly byte[] _squadOf;
	private readonly uint[] _joined;
	private readonly bool[] _detached;

	public SquadRoster(int members = SimConfig.MaxUnits)
	{
		members = Math.Max(members, 1);
		_unit = new ushort[members];
		_squadOf = new byte[members];
		_joined = new uint[members];
		_detached = new bool[members];
	}

	/// <summary>Units in any squad.</summary>
	public int MemberCount { get; private set; }

	/// <summary>Units refused because the membership table was full. Anything but 0 is a sizing bug.</summary>
	public int Overflows { get; private set; }

	/// <summary>Bumped on every change worth sending to the strategists' squad bars.</summary>
	public uint Version { get; private set; }

	public static bool IsSquad(int squad) => squad >= 0 && squad < SquadCount;

	public RosterSquad At(int squad) => IsSquad(squad) ? _squads[squad] : default;

	/// <summary>The squad this unit is in, or -1.</summary>
	public int SquadOf(ushort unitId)
	{
		int row = RowOf(unitId);
		return row < 0 ? -1 : _squadOf[row];
	}

	/// <summary>Whether this unit is a member detached from its squad's command.</summary>
	public bool IsDetached(ushort unitId)
	{
		int row = RowOf(unitId);
		return row >= 0 && _detached[row];
	}

	/// <summary>The tick this unit joined its squad; false for a unit in none.</summary>
	public bool TryJoinedTick(ushort unitId, out uint tick)
	{
		int row = RowOf(unitId);
		tick = row < 0 ? 0 : _joined[row];
		return row >= 0;
	}

	/// <summary>
	/// Whether this member counts in its squad's gathering: attached, and in the squad when its
	/// command was given. False for a unit in no squad.
	/// </summary>
	public bool IsCounted(ushort unitId)
	{
		int row = RowOf(unitId);
		return row >= 0 && Counts(row);
	}

	/// <summary>Writes a squad's members that pass <paramref name="filter"/> into <paramref name="into"/>, as many as fit, and returns how many.</summary>
	public int MembersOf(int squad, Span<ushort> into, RosterFilter filter = RosterFilter.All)
	{
		int count = 0;
		for (int row = 0; row < MemberCount && count < into.Length; row++)
		{
			if (_squadOf[row] != squad)
			{
				continue;
			}

			bool passes = filter switch
			{
				RosterFilter.Attached => !_detached[row],
				RosterFilter.Counted => Counts(row),
				RosterFilter.Detached => _detached[row],
				_ => true,
			};
			if (passes)
			{
				into[count++] = _unit[row];
			}
		}

		return count;
	}

	/// <summary>
	/// Sets, adds to or takes from a squad, as <paramref name="peer"/>; returns how many units
	/// were put in or taken out, or -1 for a squad that does not exist. A unit named twice, an
	/// id of 0 and an aircraft are skipped without counting. For <see cref="RosterMode.Remove"/>
	/// only the ids are read.
	/// </summary>
	public int Apply(int squad, RosterMode mode, ReadOnlySpan<RosterUnit> units, int peer, uint tick) => mode switch
	{
		RosterMode.Set => Set(squad, units, peer, tick),
		RosterMode.Add => Add(squad, units, peer, tick),
		RosterMode.Remove => Remove(squad, units),
		_ => -1,
	};

	/// <summary>
	/// Makes the squad's members exactly <paramref name="units"/>, less aircraft: members not
	/// named leave it, and named units in other squads move to it. A member that stays keeps
	/// when it joined and whether it is detached. Returns how many units joined, or -1.
	/// </summary>
	public int Set(int squad, ReadOnlySpan<RosterUnit> units, int peer, uint tick)
	{
		if (!IsSquad(squad))
		{
			return -1;
		}

		bool changed = false;
		for (int row = MemberCount - 1; row >= 0; row--)
		{
			if (_squadOf[row] == squad && !Names(units, _unit[row]))
			{
				RemoveRow(row);
				changed = true;
			}
		}

		int joined = Add(squad, units, peer, tick);
		if (changed && joined == 0)
		{
			Version++;
		}

		return joined;
	}

	/// <summary>
	/// Puts <paramref name="units"/>, less aircraft, in the squad, taking each out of any other.
	/// A unit already in this squad is left as it is. The squad becomes <paramref name="peer"/>'s
	/// when it has no owner. Returns how many units joined, or -1.
	/// </summary>
	public int Add(int squad, ReadOnlySpan<RosterUnit> units, int peer, uint tick)
	{
		if (!IsSquad(squad))
		{
			return -1;
		}

		int joined = 0;
		for (int i = 0; i < units.Length; i++)
		{
			RosterUnit unit = units[i];
			if (unit.Id == 0 || unit.Aircraft)
			{
				continue;
			}

			int row = RowOf(unit.Id);
			if (row >= 0 && _squadOf[row] == squad)
			{
				continue;
			}

			if (row >= 0)
			{
				RemoveRow(row);
			}

			if (MemberCount == _unit.Length)
			{
				Overflows++;
				continue;
			}

			_unit[MemberCount] = unit.Id;
			_squadOf[MemberCount] = (byte)squad;
			_joined[MemberCount] = tick;
			_detached[MemberCount] = false;
			MemberCount++;
			_squads[squad].Members++;
			joined++;
		}

		if (joined > 0)
		{
			if (_squads[squad].Owner == 0)
			{
				_squads[squad].Owner = peer;
			}

			Version++;
		}

		return joined;
	}

	/// <summary>Takes the named members out of the squad; a unit in another squad, or in none, is left alone. Returns how many left, or -1.</summary>
	public int Remove(int squad, ReadOnlySpan<RosterUnit> units)
	{
		if (!IsSquad(squad))
		{
			return -1;
		}

		int removed = 0;
		for (int i = 0; i < units.Length; i++)
		{
			int row = units[i].Id == 0 ? -1 : RowOf(units[i].Id);
			if (row >= 0 && _squadOf[row] == squad)
			{
				RemoveRow(row);
				removed++;
			}
		}

		if (removed > 0)
		{
			Version++;
		}

		return removed;
	}

	/// <summary>
	/// Empties a squad and forgets its owner and command. Its units keep the orders they have.
	/// False for a squad that does not exist.
	/// </summary>
	public bool Disband(int squad)
	{
		if (!IsSquad(squad))
		{
			return false;
		}

		for (int row = MemberCount - 1; row >= 0; row--)
		{
			if (_squadOf[row] == squad)
			{
				RemoveRow(row);
			}
		}

		_squads[squad] = default;
		Version++;
		return true;
	}

	/// <summary>Takes a unit that died or was freed out of its squad. False when it was in none.</summary>
	public bool Leave(ushort unitId)
	{
		int row = RowOf(unitId);
		if (row < 0)
		{
			return false;
		}

		RemoveRow(row);
		Version++;
		return true;
	}

	/// <summary>
	/// A direct order reached a member (SQ-D5): it is detached from its squad's command until
	/// the squad's next one, and stays a member. An order from anybody but the owner to an
	/// attached member is counted as foreign. False for a unit in no squad, or one already
	/// detached.
	/// </summary>
	public bool Detach(ushort unitId, int issuer)
	{
		int row = RowOf(unitId);
		if (row < 0 || _detached[row])
		{
			return false;
		}

		ref RosterSquad squad = ref _squads[_squadOf[row]];
		_detached[row] = true;
		squad.Detached++;
		if (issuer != squad.Owner)
		{
			squad.ForeignOrders++;
		}

		Version++;
		return true;
	}

	/// <summary>
	/// Gives a squad its standing command, as <paramref name="owner"/>, who owns it from now
	/// (SQ-D6). Every member is re-attached (SQ-D5) and the foreign count starts again. A
	/// <see cref="SquadCommandKind.Stop"/> clears the standing command. A Take or an Assault
	/// starts gathering unless the command says otherwise; a plain order has no phase. False
	/// for a squad that does not exist, and for <see cref="SquadCommandKind.None"/> or a kind
	/// past <see cref="SquadCommandKind.Assault"/>.
	/// </summary>
	public bool Command(int squad, RosterCommand command, int owner, uint tick)
	{
		if (!IsSquad(squad) || command.Kind is SquadCommandKind.None or > SquadCommandKind.Assault)
		{
			return false;
		}

		if (command.Kind == SquadCommandKind.Stop)
		{
			command = default;
		}
		else if (!command.Gathers)
		{
			command.Phase = RosterPhase.None;
			command.HasStaging = false;
			command.StagingChosen = false;
		}
		else if (command.Phase == RosterPhase.None)
		{
			command.Phase = RosterPhase.Gathering;
		}

		command.Tick = tick;
		if (command.Kind != SquadCommandKind.None && !Names(command.Group, squad))
		{
			command.Group = MaskOf(squad);
		}

		ref RosterSquad target = ref _squads[squad];
		target.Owner = owner;
		target.Command = command;
		target.Detached = 0;
		target.ForeignOrders = 0;
		for (int row = 0; row < MemberCount; row++)
		{
			if (_squadOf[row] == squad)
			{
				_detached[row] = false;
			}
		}

		Version++;
		return true;
	}

	/// <summary>
	/// Gives every squad named in <paramref name="squads"/> (a bit per squad, 0–7) the same
	/// command, as <paramref name="owner"/> (§6.1, §6.5), and writes their members, every one
	/// attached by it, into <paramref name="into"/>, as many as fit: the units of the one
	/// <c>ApplyOrder</c> the engine half gives. Returns how many, or -1 for a kind
	/// <see cref="Command(int, RosterCommand, int, uint)"/> refuses.
	/// </summary>
	public int Command(byte squads, RosterCommand command, int owner, uint tick, Span<ushort> into)
	{
		if (command.Kind is SquadCommandKind.None or > SquadCommandKind.Assault)
		{
			return -1;
		}

		command.Group = squads;
		int count = 0;
		for (int s = 0; s < SquadCount; s++)
		{
			if (Names(squads, s) && Command(s, command, owner, tick))
			{
				count += MembersOf(s, into[count..], RosterFilter.Attached);
			}
		}

		return count;
	}

	/// <summary>
	/// A unit a production rule made joins the rule's squad as it leaves the door (§5.3),
	/// as <paramref name="peer"/>, the rule's setter: the squad's owner when it has none.
	/// False for an aircraft, a squad that does not exist, and a full table.
	/// </summary>
	public bool Join(int squad, RosterUnit unit, int peer, uint tick) =>
		Add(squad, new ReadOnlySpan<RosterUnit>(in unit), peer, tick) > 0;

	/// <summary>Whether <paramref name="squads"/>, a bit per squad 0–7, names <paramref name="squad"/>.</summary>
	public static bool Names(byte squads, int squad) => IsSquad(squad) && (squads & (1 << squad)) != 0;

	/// <summary>The bit that names <paramref name="squad"/> (0–7), or 0 for one that does not exist.</summary>
	public static byte MaskOf(int squad) => IsSquad(squad) ? (byte)(1 << squad) : (byte)0;

	/// <summary>
	/// The order a squad's standing command gives a unit that joins it from a rule
	/// (docs/SQUADS.md §5.3), given as the squad's owner. False for no command: the unit
	/// keeps the Move to the rally point it came out with.
	///
	/// A plain order is the same order. A Take is the Attack on its node that names no
	/// contact (SQ-D11), gathering or striking; the newcomer walks to the staging point and is
	/// not counted, because it joined after the command. An Assault is the Attack on its point
	/// or its contact, and once done the Defend where it ended.
	/// </summary>
	public static bool TryReinforcement(in RosterCommand command, out OrderKind kind, out Vector3 target,
		out int targetOwnerId)
	{
		target = command.Target;
		targetOwnerId = OwnerId.None;
		switch (command.Kind)
		{
			case SquadCommandKind.Move:
			case SquadCommandKind.Patrol:
			case SquadCommandKind.Defend:
				kind = (OrderKind)command.Kind;
				return true;
			case SquadCommandKind.Attack:
				kind = OrderKind.Attack;
				targetOwnerId = command.TargetOwnerId;
				return true;
			case SquadCommandKind.Take:
				kind = OrderKind.Attack;
				return true;
			case SquadCommandKind.Assault when command.Phase == RosterPhase.Done:
				kind = OrderKind.Defend;
				return true;
			case SquadCommandKind.Assault:
				kind = OrderKind.Attack;
				targetOwnerId = command.TargetOwnerId;
				return true;
			default:
				kind = OrderKind.None;
				return false;
		}
	}

	/// <summary>Moves a Take or an Assault to another phase. False for a squad without one.</summary>
	public bool SetPhase(int squad, RosterPhase phase)
	{
		if (!IsSquad(squad) || !_squads[squad].Command.Gathers)
		{
			return false;
		}

		if (_squads[squad].Command.Phase != phase)
		{
			_squads[squad].Command.Phase = phase;
			Version++;
		}

		return true;
	}

	/// <summary>
	/// An Assault has ended (§6.3): the squad defends <paramref name="at"/>, the point it struck
	/// or where its contact was last remembered, and keeps that as its standing command, which
	/// its reinforcements get. False for a squad without an Assault.
	/// </summary>
	public bool Finish(int squad, Vector3 at)
	{
		if (!IsSquad(squad) || _squads[squad].Command.Kind != SquadCommandKind.Assault)
		{
			return false;
		}

		ref RosterCommand command = ref _squads[squad].Command;
		if (command.Phase != RosterPhase.Done || command.Target != at)
		{
			command.Phase = RosterPhase.Done;
			command.Target = at;
			Version++;
		}

		return true;
	}

	/// <summary>
	/// The squads that share <paramref name="squad"/>'s running Take or Assault (§6.5): those
	/// its command was given to that still have that command, itself included. 0 for a squad
	/// with no Take or Assault running.
	/// </summary>
	public byte GroupOf(int squad)
	{
		if (!IsSquad(squad) || !_squads[squad].Command.Runs)
		{
			return 0;
		}

		RosterCommand command = _squads[squad].Command;
		byte group = 0;
		for (int s = 0; s < SquadCount; s++)
		{
			RosterCommand other = _squads[s].Command;
			if (Names(command.Group, s) && other.Runs && other.Tick == command.Tick && other.Group == command.Group
				&& other.Kind == command.Kind)
			{
				group |= MaskOf(s);
			}
		}

		return group;
	}

	/// <summary>The lowest squad in <paramref name="squad"/>'s group, which decides for it; -1 for a squad with nothing running.</summary>
	public int LeadOf(int squad)
	{
		byte group = GroupOf(squad);
		for (int s = 0; s < SquadCount; s++)
		{
			if (Names(group, s))
			{
				return s;
			}
		}

		return -1;
	}

	/// <summary>
	/// Hands every squad <paramref name="from"/> owns to <paramref name="to"/>, when
	/// <paramref name="from"/> leaves the strategist side. With nobody to hand them to (0), they
	/// keep their members and lose their owner and command: there is no strategist to give
	/// their orders as. Returns how many squads changed hands.
	/// </summary>
	public int HandOver(int from, int to)
	{
		if (from == 0 || from == to)
		{
			return 0;
		}

		int handed = 0;
		for (int s = 0; s < SquadCount; s++)
		{
			ref RosterSquad squad = ref _squads[s];
			if (squad.Owner != from)
			{
				continue;
			}

			squad.Owner = to;
			if (to == 0)
			{
				squad.Command = default;
			}

			handed++;
		}

		if (handed > 0)
		{
			Version++;
		}

		return handed;
	}

	/// <summary>A new round: no members, no owners, no commands, and the counters at 0.</summary>
	public void Clear()
	{
		Array.Clear(_squads);
		MemberCount = 0;
		Overflows = 0;
		Version++;
	}

	private bool Counts(int row) => !_detached[row] && _joined[row] <= _squads[_squadOf[row]].Command.Tick;

	private static bool Names(ReadOnlySpan<RosterUnit> units, ushort unitId)
	{
		for (int i = 0; i < units.Length; i++)
		{
			if (units[i].Id == unitId && !units[i].Aircraft)
			{
				return true;
			}
		}

		return false;
	}

	private int RowOf(ushort unitId)
	{
		if (unitId == 0)
		{
			return -1;
		}

		for (int row = 0; row < MemberCount; row++)
		{
			if (_unit[row] == unitId)
			{
				return row;
			}
		}

		return -1;
	}

	/// <summary>Takes a row out, keeping the rest in the order they joined.</summary>
	private void RemoveRow(int row)
	{
		ref RosterSquad squad = ref _squads[_squadOf[row]];
		squad.Members--;
		if (_detached[row])
		{
			squad.Detached--;
		}

		for (int i = row + 1; i < MemberCount; i++)
		{
			_unit[i - 1] = _unit[i];
			_squadOf[i - 1] = _squadOf[i];
			_joined[i - 1] = _joined[i];
			_detached[i - 1] = _detached[i];
		}

		MemberCount--;
	}
}

/// <summary>What the server makes of a strategist's squad command (docs/SQUADS.md §8).</summary>
public enum SquadCommandVerdict : byte
{
	/// <summary>One of the five plain orders: given at once to the squads' attached members (§6.1).</summary>
	Plain = 0,

	/// <summary>A Take or an Assault, which carry a plan (§6.2–§6.3).</summary>
	Planned = 1,

	/// <summary>The sender is not a strategist. Counted.</summary>
	NotStrategist = 2,

	/// <summary>The command names no squad. Counted.</summary>
	NoSquad = 3,

	/// <summary>A kind that is not one of the seven. Counted.</summary>
	NoKind = 4,

	/// <summary>A Take whose point is on no control point (§6.2): an honest client snaps to one. Counted.</summary>
	NoNode = 5,
}

/// <summary>
/// The checks a squad command gets (docs/SQUADS.md §8), in the order <c>ClientIssueOrder</c>
/// makes them: the sender, then the squads and the kind, each a number a client chose. A
/// squad's members that died, got into a vehicle or were freed a moment ago are the engine
/// half's to skip without counting, as <c>ApplyOrder</c> skips them.
/// </summary>
public static class SquadCommandRequest
{
	/// <summary>Whether a refusal counts in <c>RejectedOrders</c>: something an honest client never sends.</summary>
	public static bool Counts(SquadCommandVerdict verdict) => verdict is SquadCommandVerdict.NotStrategist
		or SquadCommandVerdict.NoSquad or SquadCommandVerdict.NoKind or SquadCommandVerdict.NoNode;

	/// <summary>A kind off the wire that is one of the five plain orders, which share <see cref="OrderKind"/>'s numbers.</summary>
	public static bool IsPlain(byte kind) => kind >= (byte)SquadCommandKind.Move && kind <= (byte)SquadCommandKind.Stop;

	/// <param name="squads">A bit per squad 0–7; every bit names one, and 0 names none.</param>
	public static SquadCommandVerdict Check(bool strategist, byte squads, byte kind)
	{
		if (!strategist)
		{
			return SquadCommandVerdict.NotStrategist;
		}

		if (squads == 0)
		{
			return SquadCommandVerdict.NoSquad;
		}

		if (IsPlain(kind))
		{
			return SquadCommandVerdict.Plain;
		}

		return kind is (byte)SquadCommandKind.Take or (byte)SquadCommandKind.Assault
			? SquadCommandVerdict.Planned
			: SquadCommandVerdict.NoKind;
	}
}
