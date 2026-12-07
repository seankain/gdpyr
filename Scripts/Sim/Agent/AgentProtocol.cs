using System;
using System.Buffers.Binary;

namespace Gdpyr.Sim.Agent;

/// <summary>What a frame on the agent socket is (docs/AGENT_API.md §4).</summary>
public enum AgentFrameKind : byte
{
	Request = 1,
	Response = 2,
	Observation = 3,
	Event = 4,
	Error = 5,
}

/// <summary>
/// Framing for the agent control channel: length-prefixed, little-endian, one
/// frame per message (docs/AGENT_API.md §4).
///
/// <code>
/// u32 length          bytes that follow
/// u8  kind            1 request · 2 response · 3 observation · 4 event · 5 error
/// u32 correlation     echoed on the response; 0 for unsolicited frames
/// ... body            UTF-8 JSON, or packed float32 for kind 3
/// </code>
///
/// Engine-free and total: a malformed or hostile prefix comes back as false
/// rather than as an exception, the same posture <see cref="InputCodec"/> takes
/// towards a datagram. This is a trust boundary even on loopback — the socket can
/// spawn players and reset rounds (docs/AGENT_API.md §4.1).
/// </summary>
public static class AgentProtocol
{
	/// <summary>Bumped when the wire format changes in a way a client must notice.</summary>
	public const int Version = 1;

	/// <summary>
	/// Identifies the observation layout <c>welcome</c> publishes. A client that
	/// does not recognise it must refuse to decode rather than misread a float
	/// (docs/AGENT_API.md §4).
	///
	/// Bumped to <c>-2</c> by M7, which added the strategist vector, the feature
	/// planes and the command vocabulary to what <c>welcome</c> publishes. The
	/// ground layout is byte-for-byte what <c>-1</c> published, and a client that
	/// only ever reads it would have been fine — but the version names the whole
	/// published schema, and a client that could not tell whether the server it is
	/// talking to has a strategist seat would have to find out by being refused.
	///
	/// Bumped to <c>-3</c> by docs/TACTICS.md T8, when new units began with their
	/// micro-autonomy on: each unit of the strategist vector gained a float saying
	/// whether it is (§5.9), so the unit block's records are 15 floats, not 14, and
	/// every offset after the block moved. The ground layout is unchanged again.
	///
	/// Bumped to <c>-4</c> by docs/LOADOUT.md L8: the ground vector gained a kit block
	/// of five floats at its end — grenades, reserve, armour, the vest's tier and the
	/// load's scale — so it is 150 floats, not 145. Every offset before the block is
	/// where <c>-3</c> put it; the strategist layout is unchanged.
	///
	/// Bumped to <c>-5</c> by docs/LOADOUT_V2.md LR9: the kit block's five floats are eleven —
	/// the primary's and the pistol's spare rounds, grenades over four, each of the six armour
	/// pieces' points over its full, the load's scale and the kick over 5° — so the ground
	/// vector is 156 floats. Every offset before the block is where <c>-3</c> put it; the
	/// strategist layout is unchanged.
	///
	/// Bumped to <c>-6</c> by docs/ARMOUR_LAYERS.md §8: a sprint now spends a stamina meter, so
	/// the ground vector gained <c>kit.stamina</c>, the meter over full, at its end — 157 floats —
	/// and the extras gained <c>self.armour_layer</c>, <c>self.stamina</c> and
	/// <c>self.stamina_drain</c> at theirs. Every offset before them is where <c>-5</c> put it;
	/// the strategist layout is unchanged.
	/// </summary>
	public const string SchemaVersion = "gdpyr-agent-obs-6";

	/// <summary>The u32 length prefix itself.</summary>
	public const int LengthBytes = 4;

	/// <summary>Kind and correlation: what the length counts before the body.</summary>
	public const int HeaderBytes = 5;

	/// <summary>
	/// Largest frame either end will write or accept. A strategist observation with
	/// feature planes is ~20 KB, so this is two orders of magnitude of headroom and
	/// still bounds what one prefix can make the server allocate.
	/// </summary>
	public const int MaxFrameBytes = 1 << 20;

	/// <summary>Total bytes on the wire for a body of the given length.</summary>
	public static int FrameBytes(int bodyLength) => LengthBytes + HeaderBytes + bodyLength;

	/// <summary>
	/// Writes one frame. Returns the bytes written, or 0 when
	/// <paramref name="into"/> is too small — never a partial frame.
	/// </summary>
	public static int Encode(AgentFrameKind kind, uint correlation, ReadOnlySpan<byte> body, Span<byte> into)
	{
		int size = FrameBytes(body.Length);
		if (into.Length < size || size > MaxFrameBytes)
		{
			return 0;
		}

		BinaryPrimitives.WriteUInt32LittleEndian(into, (uint)(HeaderBytes + body.Length));
		into[LengthBytes] = (byte)kind;
		BinaryPrimitives.WriteUInt32LittleEndian(into[(LengthBytes + 1)..], correlation);
		body.CopyTo(into[(LengthBytes + HeaderBytes)..]);
		return size;
	}

	public static byte[] Encode(AgentFrameKind kind, uint correlation, ReadOnlySpan<byte> body)
	{
		var frame = new byte[FrameBytes(body.Length)];
		Encode(kind, correlation, body, frame);
		return frame;
	}

	/// <summary>
	/// Reads one frame out of a stream buffer.
	///
	/// <paramref name="consumed"/> is the bytes to drop from the front of
	/// <paramref name="buffer"/> once the body has been handled. A return of false
	/// with <paramref name="fatal"/> false means "not enough bytes yet"; with
	/// <paramref name="fatal"/> true it means the stream is unusable and the
	/// session must be dropped.
	/// </summary>
	public static bool TryDecode(ReadOnlySpan<byte> buffer, out AgentFrameKind kind, out uint correlation,
		out int bodyOffset, out int bodyLength, out int consumed, out bool fatal)
	{
		kind = default;
		correlation = 0;
		bodyOffset = 0;
		bodyLength = 0;
		consumed = 0;
		fatal = false;

		if (buffer.Length < LengthBytes)
		{
			return false;
		}

		uint length = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
		if (length < HeaderBytes || length > MaxFrameBytes - LengthBytes)
		{
			fatal = true;
			return false;
		}

		int total = LengthBytes + (int)length;
		if (buffer.Length < total)
		{
			return false;
		}

		byte raw = buffer[LengthBytes];
		if (raw is < (byte)AgentFrameKind.Request or > (byte)AgentFrameKind.Error)
		{
			fatal = true;
			return false;
		}

		kind = (AgentFrameKind)raw;
		correlation = BinaryPrimitives.ReadUInt32LittleEndian(buffer[(LengthBytes + 1)..]);
		bodyOffset = LengthBytes + HeaderBytes;
		bodyLength = (int)length - HeaderBytes;
		consumed = total;
		return true;
	}
}
