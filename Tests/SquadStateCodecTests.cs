using System;
using System.Linq;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The squads on the wire (<see cref="SquadStateCodec"/>, docs/SQUADS.md §8, SQ4): what every
/// strategist's squad bar, selection keys and map are drawn from.
/// </summary>
public class SquadStateCodecTests
{
	private const int Person = 7;
	private const int Other = 1_234_567;

	private static RosterUnit[] Units(params ushort[] ids) => ids.Select(id => new RosterUnit(id)).ToArray();

	/// <summary>Squad 1 set and given a plain Defend, squad 3 on a Take with a chosen staging point, squad 8 with no members but an owner.</summary>
	private static SquadRoster Roster()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);
		roster.Command(0, new RosterCommand { Kind = SquadCommandKind.Defend, Target = new Vector3(5f, 1f, -6f) },
			Person, 101);
		roster.Detach(12, Other);

		roster.Set(2, Units(21, 22), Other, 100);
		roster.Command(2, new RosterCommand
		{
			Kind = SquadCommandKind.Take,
			Target = new Vector3(42f, 0f, -8.5f),
			StagingPoint = new Vector3(10f, 0f, -20f),
			HasStaging = true,
			StagingChosen = true,
		}, Other, 102);

		roster.Set(7, Units(31), Person, 100);
		roster.Remove(7, Units(31));
		return roster;
	}

	private static (SquadView[] squads, ushort[] members) Decode(byte[] payload)
	{
		var squads = new SquadView[SquadRoster.SquadCount];
		var members = new ushort[SquadStateCodec.MaxMembers];
		Assert.True(SquadStateCodec.TryDecode(payload, squads, members, out int count, out int memberCount));
		return (squads[..count], members[..memberCount]);
	}

	[Fact]
	public void RoundTrip_KeepsWhatTheBarAndTheMapDraw()
	{
		SquadRoster roster = Roster();
		(SquadView[] squads, ushort[] members) = Decode(SquadStateCodec.Encode(roster));

		Assert.Equal(new byte[] { 0, 2, 7 }, squads.Select(s => s.Squad).ToArray());

		SquadView first = squads[0];
		Assert.Equal(Person, first.Owner);
		Assert.Equal(SquadCommandKind.Defend, first.Kind);
		Assert.Equal(RosterPhase.None, first.Phase);
		Assert.Equal(new Vector3(5f, 0f, -6f), first.Target);
		Assert.False(first.HasStaging);
		Assert.Equal(3, first.Members);
		Assert.Equal(1, first.Detached);

		// The attached first, the detached last.
		Assert.Equal(new ushort[] { 11, 13, 12 }, members.AsSpan(first.MemberStart, first.Members).ToArray());

		SquadView take = squads[1];
		Assert.Equal(Other, take.Owner);
		Assert.Equal(SquadCommandKind.Take, take.Kind);
		Assert.Equal(RosterPhase.Gathering, take.Phase);
		Assert.True(take.HasStaging);
		Assert.True(take.StagingChosen);
		Assert.Equal(new Vector3(42f, 0f, -8.5f), take.Target);
		Assert.Equal(new Vector3(10f, 0f, -20f), take.Staging);
		Assert.Equal(new ushort[] { 21, 22 }, members.AsSpan(take.MemberStart, take.Members).ToArray());
		Assert.Equal(0, take.Detached);

		SquadView empty = squads[2];
		Assert.Equal(Person, empty.Owner);
		Assert.Equal(0, empty.Members);
		Assert.False(empty.HasCommand);
	}

	[Fact]
	public void AnEmptyRoster_IsOneByte_AndASquadNobodyHasIsNotSent()
	{
		var roster = new SquadRoster();
		Assert.Single(SquadStateCodec.Encode(roster));

		roster.Set(4, Units(5), Person, 1);
		roster.Disband(4);
		Assert.Single(SquadStateCodec.Encode(roster));
		Assert.Empty(Decode(SquadStateCodec.Encode(roster)).squads);
	}

	[Fact]
	public void Size_IsEighteenBytesASquad_EightMoreForAStagingPoint_AndTwoAMember()
	{
		Assert.Equal(1 + 18 + (3 * 2) + 18 + 8 + (2 * 2) + 18, SquadStateCodec.Encode(Roster()).Length);

		// Eight squads holding all 64 units, each on a Take with a staging point: the most there can be.
		var full = new SquadRoster();
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			full.Set(s, Units(Enumerable.Range(1 + (s * 8), 8).Select(i => (ushort)i).ToArray()), Person, 1);
			full.Command(s, new RosterCommand { Kind = SquadCommandKind.Take, HasStaging = true }, Person, 2);
		}

		int bytes = SquadStateCodec.Encode(full).Length;
		Assert.Equal(1 + (8 * 26) + (64 * 2), bytes);
		Assert.True(bytes <= SquadStateCodec.MaxPayloadBytes);
		Assert.Equal(64, Decode(SquadStateCodec.Encode(full)).members.Length);
	}

	/// <summary>Under <c>--bot-ai legacy</c> a Take or an Assault does not gather (§6.7): the card says so, from bit 7 of the count.</summary>
	[Fact]
	public void NoGathering_IsTheCountsTopBit_AndChangesNothingElse()
	{
		SquadRoster roster = Roster();
		byte[] planned = SquadStateCodec.Encode(roster);
		byte[] legacy = SquadStateCodec.Encode(roster, gathers: false);

		Assert.Equal(planned.Length, legacy.Length);
		Assert.Equal(planned[0] | 0x80, legacy[0]);
		Assert.Equal(planned[1..], legacy[1..]);

		var squads = new SquadView[SquadRoster.SquadCount];
		var members = new ushort[SquadStateCodec.MaxMembers];
		Assert.True(SquadStateCodec.TryDecode(planned, squads, members, out int count, out _, out bool gathers));
		Assert.True(gathers);
		Assert.Equal(3, count);

		var legacySquads = new SquadView[SquadRoster.SquadCount];
		Assert.True(SquadStateCodec.TryDecode(legacy, legacySquads, members, out int legacyCount, out _, out gathers));
		Assert.False(gathers);
		Assert.Equal(count, legacyCount);
		Assert.Equal(squads, legacySquads);

		// Nothing in the roster: the one byte still says it.
		byte[] empty = SquadStateCodec.Encode(new SquadRoster(), gathers: false);
		Assert.Equal(new byte[] { 0x80 }, empty);
		Assert.True(SquadStateCodec.TryDecode(empty, squads, members, out count, out _, out gathers));
		Assert.Equal(0, count);
		Assert.False(gathers);
	}

	[Fact]
	public void Encode_IntoTooSmall_WritesNothing()
	{
		Span<byte> small = stackalloc byte[20];
		Assert.Equal(0, SquadStateCodec.Encode(Roster(), small));
	}

	[Fact]
	public void Decode_IntoTooSmall_IsRefused()
	{
		byte[] payload = SquadStateCodec.Encode(Roster());
		Assert.False(SquadStateCodec.TryDecode(payload, new SquadView[2], new ushort[64], out _, out _));
		Assert.False(SquadStateCodec.TryDecode(payload, new SquadView[8], new ushort[4], out _, out _));
	}

	[Fact]
	public void Decode_EveryTruncationAndOneByteTooMany_AreRefused()
	{
		byte[] payload = SquadStateCodec.Encode(Roster());
		var squads = new SquadView[8];
		var members = new ushort[64];
		for (int length = 0; length < payload.Length; length++)
		{
			Assert.False(SquadStateCodec.TryDecode(payload.AsSpan(0, length), squads, members, out _, out _));
		}

		byte[] longer = new byte[payload.Length + 1];
		payload.CopyTo(longer, 0);
		Assert.False(SquadStateCodec.TryDecode(longer, squads, members, out _, out _));
	}

	/// <summary>Each field that cannot be, written into a good payload: malformed, every one.</summary>
	[Theory]
	[InlineData("9 squads")]
	[InlineData("squad 8")]
	[InlineData("squad twice")]
	[InlineData("flags 4")]
	[InlineData("chosen without staging")]
	[InlineData("kind stop")]
	[InlineData("kind 8")]
	[InlineData("phase on a plain order")]
	[InlineData("staging on a plain order")]
	[InlineData("phase 5")]
	[InlineData("more detached than members")]
	[InlineData("unit 0")]
	[InlineData("unit twice")]
	[InlineData("target not finite")]
	public void Decode_FieldsThatCannotBe_AreRefused(string what)
	{
		byte[] payload = SquadStateCodec.Encode(Roster());
		const int first = 1;
		const int second = first + 18 + 6;
		switch (what)
		{
			case "9 squads":
				payload[0] = 9;
				break;
			case "squad 8":
				payload[first] = 8;
				break;
			case "squad twice":
				payload[second] = payload[first];
				break;
			case "flags 4":
				payload[second + 1] = 4;
				break;
			case "chosen without staging":
				payload[first + 1] = 2;
				break;
			case "kind stop":
				payload[first + 6] = (byte)SquadCommandKind.Stop;
				break;
			case "kind 8":
				payload[first + 6] = 8;
				break;
			case "phase on a plain order":
				payload[first + 7] = (byte)RosterPhase.Striking;
				break;
			case "staging on a plain order":
				payload[second + 6] = (byte)SquadCommandKind.Move;
				payload[second + 7] = 0;
				break;
			case "phase 5":
				payload[second + 7] = 5;
				break;
			case "more detached than members":
				payload[first + 9] = 4;
				break;
			case "unit 0":
				payload[first + 18] = 0;
				payload[first + 19] = 0;
				break;
			case "unit twice":
				payload[first + 20] = payload[first + 18];
				payload[first + 21] = payload[first + 19];
				break;
			case "target not finite":
				BitConverter.GetBytes(float.NaN).CopyTo(payload, first + 10);
				break;
		}

		Assert.False(SquadStateCodec.TryDecode(payload, new SquadView[8], new ushort[64], out _, out _));
	}

	[Fact]
	public void Decode_IsTotal_OnNoiseAndOnFlippedBits()
	{
		var random = new Random(165);
		var squads = new SquadView[8];
		var members = new ushort[64];
		for (int i = 0; i < 20_000; i++)
		{
			byte[] noise = new byte[random.Next(0, SquadStateCodec.MaxPayloadBytes + 8)];
			random.NextBytes(noise);
			if (noise.Length > 0)
			{
				noise[0] = (byte)random.Next(0, 4);
			}

			SquadStateCodec.TryDecode(noise, squads, members, out _, out _);
		}

		byte[] payload = SquadStateCodec.Encode(Roster());
		for (int i = 0; i < payload.Length * 8; i++)
		{
			byte[] flipped = (byte[])payload.Clone();
			flipped[i / 8] ^= (byte)(1 << (i % 8));
			if (SquadStateCodec.TryDecode(flipped, squads, members, out int count, out int memberCount))
			{
				Assert.InRange(count, 0, 8);
				Assert.InRange(memberCount, 0, 64);
			}
		}
	}
}
