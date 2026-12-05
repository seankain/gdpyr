using System;
using System.Buffers.Binary;

namespace Gdpyr.Sim;

/// <summary>One standing-production rule as a strategist's card needs it (docs/SQUADS.md §4.4).</summary>
public struct ProductionRuleView
{
	/// <summary>The rule's index in the side's table; its queue entries carry this plus one.</summary>
	public byte Index;

	public ProductionSite Site;

	/// <summary>The unit definition it queues.</summary>
	public byte Kind;

	public int IntervalSeconds;

	/// <summary>The squad 1–8 its units join, or 0.</summary>
	public byte Squad;

	public ProductionStatus Status;

	/// <summary>When it is next due, as a server tick: the card counts down to it without another message.</summary>
	public uint NextTick;

	/// <summary>The peer that last set it; 0 when the message could not name it.</summary>
	public int Setter;
}

/// <summary>
/// Packs <c>ServerProductionState</c> (docs/SQUADS.md §8): the strategist side's standing
/// production, whole, as its strategists' cards draw it. Sent reliably, to strategist peers
/// only, at most at the barracks report's 5 Hz and only when it changed, and whole to a peer
/// that takes the chair. Rules are orders, and orders are not on the wire to the ground force
/// (docs/NETCODE.md §6.3).
///
/// <code>
/// [flags: u8, bit 0 paused] [rules: u8] [reserve: u16]
/// [setters: u8] setters × [peer: i32]
/// rules × [index: u8] [site: u8] [kind: u8] [interval s (bits 0–9) | squad (bits 10–13): u16]
///         [status (bits 0–3) | setter (bits 4–7): u8] [next tick: u32]
/// </code>
///
/// The site byte is the index, with bit 7 set for a training structure. The setter nibble
/// names an entry of the setter table, 15 for none. The header and a rule are the plan's 4 B
/// and 10 B; the setter table adds 1 B and 4 B a distinct setter, of whom there are two at
/// most in a round with two strategists. The next tick is a tick, so the countdown costs
/// nothing on the wire.
///
/// Decoding is total, as every codec here is: a malformed payload returns false and never
/// throws. A rule index twice, a site kind, squad, interval or status that cannot be, and a
/// setter nibble past the table are malformed.
/// </summary>
public static class ProductionStateCodec
{
	public const int HeaderBytes = 4;

	public const int RuleBytes = 10;

	/// <summary>Distinct setters the table names; a sixteenth and later are sent as none.</summary>
	public const int MaxSetters = 15;

	private const byte NoSetter = 0x0F;

	private const byte StructureBit = 0x80;

	private const int IntervalBits = 10;

	private const int IntervalMask = (1 << IntervalBits) - 1;

	public const int MaxRules = ProductionRules.Capacity;

	public static int PayloadBytes(int rules, int setters) => HeaderBytes + 1 + (setters * 4) + (rules * RuleBytes);

	public const int MaxPayloadBytes = HeaderBytes + 1 + (MaxSetters * 4) + (MaxRules * RuleBytes);

	/// <summary>The reserve as the header carries it: the side's, up to <see cref="ushort.MaxValue"/>.</summary>
	public static ushort WireReserve(int reserve) => (ushort)Math.Clamp(reserve, 0, ushort.MaxValue);

	/// <summary>Every active rule of <paramref name="rules"/>, encoded; allocates the payload.</summary>
	public static byte[] Encode(ProductionRules rules)
	{
		Span<byte> scratch = stackalloc byte[MaxPayloadBytes];
		int size = Encode(rules, scratch);
		return scratch[..size].ToArray();
	}

	/// <summary>Returns the number of bytes written, or 0 if <paramref name="into"/> is too small.</summary>
	public static int Encode(ProductionRules rules, Span<byte> into)
	{
		Span<int> setters = stackalloc int[MaxSetters];
		int setterCount = 0;
		int ruleCount = 0;
		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = rules.At(r);
			if (!rule.Active)
			{
				continue;
			}

			ruleCount++;
			if (rule.Setter != 0 && setters[..setterCount].IndexOf(rule.Setter) < 0 && setterCount < MaxSetters)
			{
				setters[setterCount++] = rule.Setter;
			}
		}

		int size = PayloadBytes(ruleCount, setterCount);
		if (into.Length < size)
		{
			return 0;
		}

		into[0] = rules.Paused ? (byte)1 : (byte)0;
		into[1] = (byte)ruleCount;
		BinaryPrimitives.WriteUInt16LittleEndian(into[2..], WireReserve(rules.Reserve));
		into[HeaderBytes] = (byte)setterCount;
		int offset = HeaderBytes + 1;
		for (int i = 0; i < setterCount; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(into[offset..], setters[i]);
			offset += 4;
		}

		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = rules.At(r);
			if (!rule.Active)
			{
				continue;
			}

			int setter = rule.Setter == 0 ? -1 : setters[..setterCount].IndexOf(rule.Setter);
			into[offset] = (byte)r;
			into[offset + 1] = (byte)((rule.Site.Kind == ProductionSiteKind.Structure ? StructureBit : 0)
				| (rule.Site.Index & 0x7F));
			into[offset + 2] = rule.Kind;
			BinaryPrimitives.WriteUInt16LittleEndian(into[(offset + 3)..],
				(ushort)((Math.Clamp(rule.IntervalSeconds, 0, IntervalMask) & IntervalMask)
					| ((rule.Squad & 0x0F) << IntervalBits)));
			into[offset + 5] = (byte)(((byte)rule.Status & 0x0F) | ((setter < 0 ? NoSetter : setter) << 4));
			BinaryPrimitives.WriteUInt32LittleEndian(into[(offset + 6)..], rule.NextTick);
			offset += RuleBytes;
		}

		return size;
	}

	/// <summary>
	/// Reads a payload into <paramref name="into"/>, in the table's order. False, with nothing
	/// to trust in the outputs, for a malformed payload or one with more rules than fit.
	/// </summary>
	public static bool TryDecode(ReadOnlySpan<byte> payload, Span<ProductionRuleView> into, out bool paused,
		out int reserve, out int count)
	{
		paused = false;
		reserve = 0;
		count = 0;
		if (payload.Length < HeaderBytes + 1 || payload[0] > 1)
		{
			return false;
		}

		int rules = payload[1];
		int setters = payload[HeaderBytes];
		if (rules > MaxRules || setters > MaxSetters || into.Length < rules
			|| payload.Length != PayloadBytes(rules, setters))
		{
			return false;
		}

		int tableAt = HeaderBytes + 1;
		int offset = tableAt + (setters * 4);
		uint seen = 0;
		for (int i = 0; i < rules; i++)
		{
			byte index = payload[offset];
			byte site = payload[offset + 1];
			ushort packed = BinaryPrimitives.ReadUInt16LittleEndian(payload[(offset + 3)..]);
			int seconds = packed & IntervalMask;
			int squad = packed >> IntervalBits;
			int status = payload[offset + 5] & 0x0F;
			int setter = payload[offset + 5] >> 4;
			if (index >= MaxRules || (seen & (1u << index)) != 0
				|| seconds < 1 || seconds > ProductionRules.MaxIntervalSeconds
				|| squad > ProductionRules.MaxSquad
				|| status > (int)ProductionStatus.Refused
				|| (setter != NoSetter && setter >= setters))
			{
				return false;
			}

			seen |= 1u << index;
			into[i] = new ProductionRuleView
			{
				Index = index,
				Site = new ProductionSite((site & StructureBit) != 0 ? ProductionSiteKind.Structure
					: ProductionSiteKind.Barracks, (byte)(site & 0x7F)),
				Kind = payload[offset + 2],
				IntervalSeconds = seconds,
				Squad = (byte)squad,
				Status = (ProductionStatus)status,
				NextTick = BinaryPrimitives.ReadUInt32LittleEndian(payload[(offset + 6)..]),
				Setter = setter == NoSetter ? 0
					: BinaryPrimitives.ReadInt32LittleEndian(payload[(tableAt + (setter * 4))..]),
			};
			offset += RuleBytes;
		}

		paused = payload[0] == 1;
		reserve = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
		count = rules;
		return true;
	}
}
