using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The agent socket's framing and its ground action (docs/AGENT_API.md §4, §7.2).
///
/// Decoding is a trust boundary even on loopback — the channel can spawn players
/// and reset rounds — so the interesting cases here are the hostile ones.
/// </summary>
public class AgentCodecTests
{
	// ---- framing -----------------------------------------------------------

	[Fact]
	public void FrameRoundTripsKindAndCorrelation()
	{
		byte[] body = { 1, 2, 3, 4, 5 };
		byte[] frame = AgentProtocol.Encode(AgentFrameKind.Response, 0xDEADBEEF, body);

		Assert.Equal(AgentProtocol.FrameBytes(body.Length), frame.Length);
		Assert.True(AgentProtocol.TryDecode(frame, out AgentFrameKind kind, out uint correlation,
			out int offset, out int length, out int consumed, out bool fatal));

		Assert.False(fatal);
		Assert.Equal(AgentFrameKind.Response, kind);
		Assert.Equal(0xDEADBEEFu, correlation);
		Assert.Equal(body.Length, length);
		Assert.Equal(frame.Length, consumed);
		Assert.Equal(body, frame.AsSpan(offset, length).ToArray());
	}

	[Fact]
	public void TwoFramesInOneBufferDecodeInOrder()
	{
		byte[] first = AgentProtocol.Encode(AgentFrameKind.Request, 1, new byte[] { 9 });
		byte[] second = AgentProtocol.Encode(AgentFrameKind.Event, 2, new byte[] { 8, 7 });
		var buffer = new byte[first.Length + second.Length];
		first.CopyTo(buffer, 0);
		second.CopyTo(buffer, first.Length);

		Assert.True(AgentProtocol.TryDecode(buffer, out _, out uint a, out _, out _, out int consumed, out _));
		Assert.Equal(1u, a);
		Assert.True(AgentProtocol.TryDecode(buffer.AsSpan(consumed), out _, out uint b, out _, out int length,
			out _, out _));
		Assert.Equal(2u, b);
		Assert.Equal(2, length);
	}

	[Fact]
	public void APartialFrameIsNotAnError_ItIsJustNotHereYet()
	{
		byte[] frame = AgentProtocol.Encode(AgentFrameKind.Request, 1, new byte[] { 1, 2, 3 });

		for (int prefix = 0; prefix < frame.Length; prefix++)
		{
			Assert.False(AgentProtocol.TryDecode(frame.AsSpan(0, prefix), out _, out _, out _, out _, out _,
				out bool fatal));
			Assert.False(fatal);
		}
	}

	[Fact]
	public void AnAbsurdLengthPrefixIsFatalRatherThanAnAllocation()
	{
		var buffer = new byte[16];
		System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer, uint.MaxValue);

		Assert.False(AgentProtocol.TryDecode(buffer, out _, out _, out _, out _, out _, out bool fatal));
		Assert.True(fatal);
	}

	[Fact]
	public void AnUnknownFrameKindIsFatal()
	{
		byte[] frame = AgentProtocol.Encode(AgentFrameKind.Request, 0, new byte[] { 1 });
		frame[AgentProtocol.LengthBytes] = 99;

		Assert.False(AgentProtocol.TryDecode(frame, out _, out _, out _, out _, out _, out bool fatal));
		Assert.True(fatal);
	}

	// ---- the ground action -------------------------------------------------

	[Fact]
	public void EveryButtonBitSurvivesTheRoundTrip()
	{
		var packed = new byte[AgentActionCodec.GroundSizeBytes];
		foreach (InputButtons button in Enum.GetValues<InputButtons>())
		{
			var action = new AgentGroundAction { Buttons = (ushort)button };

			Assert.Equal(AgentActionCodec.GroundSizeBytes,
				AgentActionCodec.EncodeGround(7, action, 100, packed));
			Assert.True(AgentActionCodec.TryDecodeGround(packed, out int seat, out uint tick,
				out AgentGroundAction back));

			Assert.Equal(7, seat);
			Assert.Equal(100u, tick);
			Assert.Equal((ushort)button, back.Buttons);
		}
	}

	[Fact]
	public void EveryNamedButtonMapsToABit()
	{
		foreach (string name in AgentActionCodec.ButtonNames)
		{
			Assert.NotEqual(InputButtons.None, AgentActionCodec.ButtonFromName(name));
		}

		// An unknown name degrades rather than disconnecting: a policy built against a
		// newer schema must keep playing.
		Assert.Equal(InputButtons.None, AgentActionCodec.ButtonFromName("teleport"));
	}

	[Theory]
	[InlineData(0f, 0f)]
	[InlineData(1f, -1f)]
	[InlineData(-1f, 1f)]
	[InlineData(0.5f, -0.25f)]
	public void MovementAxesSurviveTheSbyteQuantization(float x, float z)
	{
		var action = new AgentGroundAction { MoveX = x, MoveZ = z };
		Span<byte> packed = stackalloc byte[AgentActionCodec.GroundSizeBytes];
		AgentActionCodec.EncodeGround(0, action, 1, packed);
		Assert.True(AgentActionCodec.TryDecodeGround(packed, out _, out _, out AgentGroundAction back));

		Assert.InRange(back.MoveX, x - 0.01f, x + 0.01f);
		Assert.InRange(back.MoveZ, z - 0.01f, z + 0.01f);
	}

	[Fact]
	public void AnOutOfRangeAxisIsClampedRatherThanWrapped()
	{
		var action = new AgentGroundAction { MoveX = 7f, MoveZ = -7f };
		Span<byte> packed = stackalloc byte[AgentActionCodec.GroundSizeBytes];
		AgentActionCodec.EncodeGround(0, action, 1, packed);
		Assert.True(AgentActionCodec.TryDecodeGround(packed, out _, out _, out AgentGroundAction back));

		Assert.InRange(back.MoveX, 0.99f, 1.01f);
		Assert.InRange(back.MoveZ, -1.01f, -0.99f);
	}

	[Fact]
	public void ANegativeLookDeltaComesBackNegative()
	{
		// A delta is quantized the same way an absolute yaw is, so it arrives in
		// [0, 2π); the shortest way round is the one that was meant.
		var action = new AgentGroundAction { LookIsDelta = true, Yaw = -0.031f, Pitch = 0.004f };
		Span<byte> packed = stackalloc byte[AgentActionCodec.GroundSizeBytes];
		AgentActionCodec.EncodeGround(3, action, 51204, packed);

		Assert.True(AgentActionCodec.TryDecodeGround(packed, out _, out _, out AgentGroundAction back));
		Assert.True(back.LookIsDelta);
		Assert.InRange(back.Yaw, -0.032f, -0.030f);
		Assert.InRange(back.Pitch, 0.003f, 0.005f);
	}

	[Fact]
	public void ASeatIsNamedByItsPeerId_WhichDoesNotFitInSixteenBits()
	{
		// BotRoster draws bot ids from the top of the positive int range so they
		// cannot collide with a Godot client's. A seat field narrower than an int
		// would address somebody else's character, or nobody's.
		int seat = BotRoster.PeerIdFor(0);
		Assert.True(seat > ushort.MaxValue);

		var packed = new byte[AgentActionCodec.GroundSizeBytes];
		AgentActionCodec.EncodeGround(seat, AgentGroundAction.Neutral, 1, packed);

		Assert.True(AgentActionCodec.TryDecodeGround(packed, out int back, out _, out _));
		Assert.Equal(seat, back);
	}

	[Fact]
	public void ATruncatedActionDoesNotDecode()
	{
		Span<byte> packed = stackalloc byte[AgentActionCodec.GroundSizeBytes - 1];
		Assert.False(AgentActionCodec.TryDecodeGround(packed, out _, out _, out _));
	}

	[Fact]
	public void DeltaLookIsAppliedToWhereTheCharacterIsLooking()
	{
		var action = new AgentGroundAction { LookIsDelta = true, Yaw = 0.2f, Pitch = -0.1f };
		AgentActionCodec.Target(action, 1f, 0.3f, out float yaw, out float pitch);

		Assert.Equal(1.2f, yaw, 4);
		Assert.Equal(0.2f, pitch, 4);
	}

	[Fact]
	public void AbsoluteLookIsTakenAsGiven()
	{
		var action = new AgentGroundAction { Yaw = 2f, Pitch = 0.5f };
		AgentActionCodec.Target(action, 1f, 0.3f, out float yaw, out float pitch);

		Assert.Equal(2f, yaw, 4);
		Assert.Equal(0.5f, pitch, 4);
	}

	[Fact]
	public void ResolveProducesAnOrdinaryInputFrame()
	{
		var action = new AgentGroundAction
		{
			MoveX = 0f,
			MoveZ = -1f,
			Yaw = 1f,
			Pitch = 0f,
			Buttons = (ushort)(InputButtons.Sprint | InputButtons.Fire),
		};

		InputFrame frame = AgentActionCodec.Resolve(action, 42, 1f, 0f, AgentLimits.Default,
			SimConfig.TickDelta);

		Assert.Equal(42u, frame.Tick);
		Assert.True(frame.Held(InputButtons.Sprint));
		Assert.True(frame.Held(InputButtons.Fire));
		Assert.False(frame.Held(InputButtons.Jump));
		Assert.InRange(frame.MoveZAxis, -1.01f, -0.99f);
	}

	// ---- a kit in a request (docs/LOADOUT.md §9) ---------------------------------

	private static System.Text.Json.JsonElement Json(string text) =>
		System.Text.Json.JsonDocument.Parse(text).RootElement.Clone();

	[Fact]
	public void AKitLeftOutIsTheDefaultKitField_ByField()
	{
		Assert.True(AgentJson.TryReadKit(Json("{}"), out string primary, out int magazines, out int grenades,
			out string armour, out _));
		Assert.Equal(("rifle", 5, 3, "light"), (primary, magazines, grenades, armour));

		Assert.True(AgentJson.TryReadKit(Json("""{"magazines":0,"grenades":0}"""), out primary, out magazines,
			out grenades, out armour, out _));
		Assert.Equal(("rifle", 0, 0, "light"), (primary, magazines, grenades, armour));

		Assert.True(AgentJson.TryReadKit(Json("""{"primary":"launcher","magazines":3,"grenades":2,"armour":"medium"}"""),
			out primary, out magazines, out grenades, out armour, out _));
		Assert.Equal(("launcher", 3, 2, "medium"), (primary, magazines, grenades, armour));
	}

	[Theory]
	[InlineData("[]", "object")]
	[InlineData("""{"primary":3}""", "name")]
	[InlineData("""{"magazines":"five"}""", "whole number")]
	[InlineData("""{"grenades":1.5}""", "whole number")]
	[InlineData("""{"helmet":"yes"}""", "no field")]
	public void AKitOfTheWrongShapeIsRefusedSayingWhy(string json, string says)
	{
		Assert.False(AgentJson.TryReadKit(Json(json), out _, out _, out _, out _, out string error));
		Assert.Contains(says, error);
	}

	[Fact]
	public void TheClientsKitIsTheKitTheServerReads()
	{
		// The two halves are written apart on purpose (docs/AGENT_API.md §4); a kit sent
		// with attach, spawn or loadout has to arrive as the kit the caller meant.
		var sent = new Gdpyr.AgentClient.GdpyrKit { Primary = "dmr", Magazines = 4, Grenades = 1, Armour = "heavy" };
		var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
		using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			Gdpyr.AgentClient.GdpyrConnection.WriteKit(writer, sent);
			writer.WriteEndObject();
		}

		System.Text.Json.JsonElement root = System.Text.Json.JsonDocument.Parse(buffer.WrittenMemory).RootElement;
		Assert.True(AgentJson.TryReadKit(root.GetProperty("kit"), out string primary, out int magazines,
			out int grenades, out string armour, out _));
		Assert.Equal(("dmr", 4, 1, "heavy"), (primary, magazines, grenades, armour));
	}

	/// <summary>
	/// The client's kit left as it is, is the server's default kit (docs/ARMOUR_LAYERS.md §6): the
	/// light layer, which the server takes, not the old form's no vest, which it refuses.
	/// </summary>
	[Fact]
	public void TheClientsDefaultKit_IsTheServersDefaultKit()
	{
		var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
		using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			Gdpyr.AgentClient.GdpyrConnection.WriteKit(writer, new Gdpyr.AgentClient.GdpyrKit());
			writer.WriteEndObject();
		}

		System.Text.Json.JsonElement root = System.Text.Json.JsonDocument.Parse(buffer.WrittenMemory).RootElement;
		Assert.True(AgentJson.TryReadKit(root.GetProperty("kit"), out string primary, out int magazines,
			out int grenades, out string armour, out _));
		Assert.Equal(("rifle", 5, 3, "light"), (primary, magazines, grenades, armour));
		Assert.True(Loadout.TryParse(primary, magazines, grenades, armour, new byte[] { 2, 3, 4 }, out LoadoutSelection kit,
			out string error), error);
		Assert.Equal(ArmourLayers.Default, kit.Armour);
		Assert.False(Loadout.TryParse(primary, magazines, grenades, "none", new byte[] { 2, 3, 4 }, out _, out error));
		Assert.Contains("armour", error);
	}
}
