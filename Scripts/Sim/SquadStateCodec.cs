using System;
using System.Buffers.Binary;
using Godot;

namespace Gdpyr.Sim;

/// <summary>One roster squad as a strategist's squad bar and map draw it (docs/SQUADS.md §7).</summary>
public struct SquadView
{
	/// <summary>0–7; 1–8 on screen.</summary>
	public byte Squad;

	/// <summary>The peer whose squad it is (SQ-D6); 0 for nobody.</summary>
	public int Owner;

	public SquadCommandKind Kind;

	public RosterPhase Phase;

	/// <summary>The standing command's point, on the ground plane (y 0).</summary>
	public Vector3 Target;

	public bool HasStaging;

	/// <summary>The person placed the staging point (SQ-D7).</summary>
	public bool StagingChosen;

	/// <summary>Where a Take or an Assault gathers, on the ground plane; meaningful when <see cref="HasStaging"/>.</summary>
	public Vector3 Staging;

	/// <summary>Where its members start in the member list the decode filled.</summary>
	public int MemberStart;

	public int Members;

	/// <summary>The last this many of its members are detached by a direct order (SQ-D5).</summary>
	public int Detached;

	public readonly bool HasCommand => Kind != SquadCommandKind.None;
}

/// <summary>
/// Packs <c>ServerSquadState</c> (docs/SQUADS.md §8): the strategist side's eight squads, as its
/// strategists' squad bars, selection keys and maps need them. Sent reliably, to strategist
/// peers only, whole, at most at the barracks report's 5 Hz and only when the roster changed,
/// and whole to a peer that takes the chair: squads are orders, and orders are not on the
/// wire to the ground force (docs/NETCODE.md §6.3).
///
/// <code>
/// [squads: u8, bit 7 set when commands do not gather (--bot-ai legacy, §6.7)]
/// squads × [squad: u8] [flags: u8, bit 0 staging, bit 1 chosen] [owner: i32] [kind: u8] [phase: u8]
///          [members: u8] [detached: u8] [target x: f32] [target z: f32]
///          (staging) [staging x: f32] [staging z: f32]
///          members × [unit id: u16], the attached first and the detached last
/// </code>
///
/// 18 B a squad, 26 B with a staging point, and 2 B a member: eight squads holding all 64
/// units are under 300 B. A squad with no members, no owner and no command is not sent.
///
/// Decoding is total, as every codec here is: a malformed payload returns false and never
/// throws. A squad twice, a unit twice, a unit id of 0, a stop as a standing command, a phase
/// or staging point on a plain order, and a coordinate that is not finite are malformed.
/// </summary>
public static class SquadStateCodec
{
	public const int HeaderBytes = 1;

	public const int SquadBytes = 18;

	public const int StagingBytes = 8;

	public const int MemberBytes = 2;

	public const int MaxMembers = SimConfig.MaxUnits;

	public const int MaxPayloadBytes =
		HeaderBytes + (SquadRoster.SquadCount * (SquadBytes + StagingBytes)) + (MaxMembers * MemberBytes);

	private const byte StagingFlag = 1;
	private const byte ChosenFlag = 2;

	/// <summary>The header's bit for a server whose Take and Assault do not gather (§6.7).</summary>
	private const byte NoGatheringFlag = 0x80;

	/// <summary>Whether a squad is worth a record: it has members, an owner or a command.</summary>
	public static bool IsSent(in RosterSquad squad) => squad.Members > 0 || squad.Owner != 0 || squad.HasCommand;

	/// <summary>The roster, encoded; allocates the payload.</summary>
	/// <param name="gathers">False under <c>--bot-ai legacy</c>, where a Take or an Assault strikes at once (§6.7).</param>
	public static byte[] Encode(SquadRoster roster, bool gathers = true)
	{
		Span<byte> scratch = stackalloc byte[MaxPayloadBytes];
		int size = Encode(roster, scratch, gathers);
		return scratch[..size].ToArray();
	}

	/// <summary>Returns the number of bytes written, or 0 if <paramref name="into"/> is too small.</summary>
	public static int Encode(SquadRoster roster, Span<byte> into, bool gathers = true)
	{
		if (into.Length < HeaderBytes)
		{
			return 0;
		}

		Span<ushort> members = stackalloc ushort[MaxMembers];
		int offset = HeaderBytes;
		int sent = 0;
		int written = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = roster.At(s);
			if (!IsSent(squad))
			{
				continue;
			}

			int room = MaxMembers - written;
			int attached = roster.MembersOf(s, members[..room], RosterFilter.Attached);
			int detached = roster.MembersOf(s, members.Slice(attached, room - attached), RosterFilter.Detached);
			int count = attached + detached;
			RosterCommand command = squad.Command;
			bool staging = command.Gathers && command.HasStaging;
			int size = SquadBytes + (staging ? StagingBytes : 0) + (count * MemberBytes);
			if (into.Length < offset + size)
			{
				return 0;
			}

			into[offset] = (byte)s;
			into[offset + 1] = (byte)((staging ? StagingFlag : 0) | (staging && command.StagingChosen ? ChosenFlag : 0));
			BinaryPrimitives.WriteInt32LittleEndian(into[(offset + 2)..], squad.Owner);
			into[offset + 6] = (byte)command.Kind;
			into[offset + 7] = command.Gathers ? (byte)command.Phase : (byte)0;
			into[offset + 8] = (byte)count;
			into[offset + 9] = (byte)detached;
			BinaryPrimitives.WriteSingleLittleEndian(into[(offset + 10)..], command.Target.X);
			BinaryPrimitives.WriteSingleLittleEndian(into[(offset + 14)..], command.Target.Z);
			offset += SquadBytes;
			if (staging)
			{
				BinaryPrimitives.WriteSingleLittleEndian(into[offset..], command.StagingPoint.X);
				BinaryPrimitives.WriteSingleLittleEndian(into[(offset + 4)..], command.StagingPoint.Z);
				offset += StagingBytes;
			}

			for (int m = 0; m < count; m++)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(into[offset..], members[m]);
				offset += MemberBytes;
			}

			written += count;
			sent++;
		}

		into[0] = (byte)(sent | (gathers ? 0 : NoGatheringFlag));
		return offset;
	}

	/// <summary>
	/// Reads a payload: the squads into <paramref name="squads"/>, in the roster's order, and
	/// their members into <paramref name="members"/>. False, with nothing to trust in the
	/// outputs, for a malformed payload or one that does not fit.
	/// </summary>
	public static bool TryDecode(ReadOnlySpan<byte> payload, Span<SquadView> squads, Span<ushort> members,
		out int squadCount, out int memberCount) =>
		TryDecode(payload, squads, members, out squadCount, out memberCount, out _);

	/// <summary>As <see cref="TryDecode(ReadOnlySpan{byte}, Span{SquadView}, Span{ushort}, out int, out int)"/>, and whether the server's Take and Assault gather.</summary>
	public static bool TryDecode(ReadOnlySpan<byte> payload, Span<SquadView> squads, Span<ushort> members,
		out int squadCount, out int memberCount, out bool gathers)
	{
		squadCount = 0;
		memberCount = 0;
		gathers = true;
		if (payload.Length < HeaderBytes)
		{
			return false;
		}

		int count = payload[0] & ~NoGatheringFlag;
		if (count > SquadRoster.SquadCount || squads.Length < count)
		{
			return false;
		}

		int offset = HeaderBytes;
		int seen = 0;
		int written = 0;
		for (int i = 0; i < count; i++)
		{
			if (payload.Length < offset + SquadBytes)
			{
				return false;
			}

			byte squad = payload[offset];
			byte flags = payload[offset + 1];
			int owner = BinaryPrimitives.ReadInt32LittleEndian(payload[(offset + 2)..]);
			byte kind = payload[offset + 6];
			byte phase = payload[offset + 7];
			int total = payload[offset + 8];
			int detached = payload[offset + 9];
			bool staging = (flags & StagingFlag) != 0;
			bool planned = kind is (byte)SquadCommandKind.Take or (byte)SquadCommandKind.Assault;
			if (squad >= SquadRoster.SquadCount || (seen & (1 << squad)) != 0
				|| flags > (StagingFlag | ChosenFlag) || ((flags & ChosenFlag) != 0 && !staging)
				|| kind > (byte)SquadCommandKind.Assault || kind == (byte)SquadCommandKind.Stop
				|| phase > (byte)RosterPhase.Done || (!planned && (phase != 0 || staging))
				|| detached > total || written + total > MaxMembers || members.Length < written + total)
			{
				return false;
			}

			var target = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(payload[(offset + 10)..]), 0f,
				BinaryPrimitives.ReadSingleLittleEndian(payload[(offset + 14)..]));
			offset += SquadBytes;
			Vector3 stagingPoint = Vector3.Zero;
			if (staging)
			{
				if (payload.Length < offset + StagingBytes)
				{
					return false;
				}

				stagingPoint = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(payload[offset..]), 0f,
					BinaryPrimitives.ReadSingleLittleEndian(payload[(offset + 4)..]));
				offset += StagingBytes;
			}

			if (!float.IsFinite(target.X) || !float.IsFinite(target.Z)
				|| !float.IsFinite(stagingPoint.X) || !float.IsFinite(stagingPoint.Z)
				|| payload.Length < offset + (total * MemberBytes))
			{
				return false;
			}

			for (int m = 0; m < total; m++)
			{
				ushort id = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
				if (id == 0 || members[..(written + m)].IndexOf(id) >= 0)
				{
					return false;
				}

				members[written + m] = id;
				offset += MemberBytes;
			}

			seen |= 1 << squad;
			squads[i] = new SquadView
			{
				Squad = squad,
				Owner = owner,
				Kind = (SquadCommandKind)kind,
				Phase = (RosterPhase)phase,
				Target = target,
				HasStaging = staging,
				StagingChosen = (flags & ChosenFlag) != 0,
				Staging = stagingPoint,
				MemberStart = written,
				Members = total,
				Detached = detached,
			};
			written += total;
		}

		if (offset != payload.Length)
		{
			return false;
		}

		squadCount = count;
		memberCount = written;
		gathers = (payload[0] & NoGatheringFlag) == 0;
		return true;
	}
}
