using System;
using System.Buffers.Binary;

namespace Gdpyr.Sim;

/// <summary>
/// Packs the per-tick player snapshot broadcast (docs/NETCODE.md §7): a tick
/// index, a count, then one fixed-size record per player. Positions and
/// velocities go out as int16 centimetres and angles as 16-bit fixed point, which
/// is what keeps a 60 Hz broadcast to 8 players inside ~15 KB/s.
///
/// Like <see cref="InputCodec"/>, decoding is total: a client must not be able to
/// be crashed by a malformed datagram either.
/// </summary>
public static class SnapshotCodec
{
	/// <summary>Matches <c>TransportFactory.MaxClients</c>; bounds the decode buffer.</summary>
	public const int MaxPlayers = 16;

	public const int HeaderBytes = 5;

	public const int MaxPayloadBytes = HeaderBytes + MaxPlayers * PlayerSnapshot.SizeBytes;

	public static int PayloadBytes(int playerCount) => HeaderBytes + playerCount * PlayerSnapshot.SizeBytes;

	public static byte[] Encode(uint tick, ReadOnlySpan<PlayerSnapshot> players)
	{
		var payload = new byte[PayloadBytes(Math.Min(players.Length, MaxPlayers))];
		Encode(tick, players, payload);
		return payload;
	}

	/// <summary>Returns the number of bytes written, or 0 if <paramref name="into"/> is too small.</summary>
	public static int Encode(uint tick, ReadOnlySpan<PlayerSnapshot> players, Span<byte> into)
	{
		int count = Math.Min(players.Length, MaxPlayers);
		int size = PayloadBytes(count);
		if (into.Length < size)
		{
			return 0;
		}

		BinaryPrimitives.WriteUInt32LittleEndian(into, tick);
		into[4] = (byte)count;

		int offset = HeaderBytes;
		for (int i = 0; i < count; i++)
		{
			ref readonly PlayerSnapshot p = ref players[i];
			BinaryPrimitives.WriteInt32LittleEndian(into[offset..], p.PeerId);
			WriteVector(into[(offset + 4)..], p.Position);
			WriteVector(into[(offset + 10)..], p.Velocity);
			BinaryPrimitives.WriteUInt16LittleEndian(into[(offset + 16)..], Quantize.YawToU16(p.Yaw));
			BinaryPrimitives.WriteInt16LittleEndian(into[(offset + 18)..], Quantize.PitchToI16(p.Pitch));
			BinaryPrimitives.WriteUInt32LittleEndian(into[(offset + 20)..], p.LastInputTick);
			into[offset + 24] = p.StateId;
			into[offset + 25] = p.InputBufferDepth;
			into[offset + 26] = p.Health;
			into[offset + 27] = p.Ammo;
			WriteKit(into[(offset + 28)..], p);
			WriteStamina(into[(offset + 42)..], p.Stamina);
			offset += PlayerSnapshot.SizeBytes;
		}
		return size;
	}

	public static bool TryDecode(ReadOnlySpan<byte> payload, Span<PlayerSnapshot> into, out uint tick, out int count)
	{
		tick = 0;
		count = 0;
		if (payload.Length < HeaderBytes)
		{
			return false;
		}

		tick = BinaryPrimitives.ReadUInt32LittleEndian(payload);
		int players = payload[4];
		if (players > MaxPlayers || payload.Length < PayloadBytes(players) || into.Length < players)
		{
			return false;
		}

		int offset = HeaderBytes;
		for (int i = 0; i < players; i++)
		{
			into[i] = new PlayerSnapshot
			{
				PeerId = BinaryPrimitives.ReadInt32LittleEndian(payload[offset..]),
				Position = ReadVector(payload[(offset + 4)..]),
				Velocity = ReadVector(payload[(offset + 10)..]),
				Yaw = Quantize.U16ToYaw(BinaryPrimitives.ReadUInt16LittleEndian(payload[(offset + 16)..])),
				Pitch = Quantize.I16ToPitch(BinaryPrimitives.ReadInt16LittleEndian(payload[(offset + 18)..])),
				LastInputTick = BinaryPrimitives.ReadUInt32LittleEndian(payload[(offset + 20)..]),
				StateId = payload[offset + 24],
				InputBufferDepth = payload[offset + 25],
				Health = payload[offset + 26],
				Ammo = payload[offset + 27],
			};
			ReadKit(payload[(offset + 28)..], ref into[i]);
			into[i].Stamina = ReadStamina(payload[(offset + 42)..]);
			offset += PlayerSnapshot.SizeBytes;
		}

		count = players;
		return true;
	}

	/// <summary>
	/// Bytes 28–41 of a record (docs/LOADOUT_V2.md §10.1): the weapon byte with the build's
	/// platform in it, then the kit (<see cref="KitFlags"/>), little endian throughout.
	/// </summary>
	private static void WriteKit(Span<byte> into, in PlayerSnapshot p)
	{
		into[0] = WeaponFlags.WithPlatform(p.WeaponFlags, p.Build.Platform);
		BinaryPrimitives.WriteUInt16LittleEndian(into[1..], KitFlags.PackBuild(p.Build));
		WriteUInt24(into[3..], KitFlags.PackSpares(p.Reserve, p.PistolReserve, p.Grenades));
		into[6] = KitFlags.TiersOf(p.Armour);
		BinaryPrimitives.WriteUInt32LittleEndian(into[7..], KitFlags.PackPoints(p.Armour));
		WriteUInt24(into[11..], p.Rig.Bits);
	}

	private static void ReadKit(ReadOnlySpan<byte> from, ref PlayerSnapshot p)
	{
		p.WeaponFlags = from[0];
		p.Build = KitFlags.UnpackBuild(WeaponFlags.PlatformOf(from[0]), BinaryPrimitives.ReadUInt16LittleEndian(from[1..]));
		uint spares = ReadUInt24(from[3..]);
		p.Reserve = (ushort)KitFlags.Reserve(spares);
		p.PistolReserve = (byte)KitFlags.PistolReserve(spares);
		p.Grenades = (byte)KitFlags.Grenades(spares);
		p.Armour = KitFlags.UnpackArmour(from[6], BinaryPrimitives.ReadUInt32LittleEndian(from[7..]));
		p.Rig = new Rig(ReadUInt24(from[11..]));
	}

	/// <summary>The low six bits of byte 44: the meter's rest in ticks, 0 to 60. The top two are reserved, and written clear.</summary>
	public const byte StaminaRestMask = 0x3F;

	/// <summary>
	/// Bytes 42–44 of a record v4 (docs/ARMOUR_LAYERS.md §7): what is left of the stamina meter,
	/// a uint16 of 0 to 60 000, then its rest in ticks in byte 44's low six bits.
	/// </summary>
	private static void WriteStamina(Span<byte> into, in StaminaState stamina)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(into, (ushort)Math.Clamp(stamina.Amount, 0, Stamina.Full));
		into[2] = (byte)(Math.Clamp(stamina.Rested, 0, Stamina.RestDelayTicks) & StaminaRestMask);
	}

	/// <summary>A record's meter; a value past full is full, as a hostile datagram's would be.</summary>
	private static StaminaState ReadStamina(ReadOnlySpan<byte> from) =>
		new(BinaryPrimitives.ReadUInt16LittleEndian(from), from[2] & StaminaRestMask);

	private static void WriteUInt24(Span<byte> into, uint value)
	{
		into[0] = (byte)value;
		into[1] = (byte)(value >> 8);
		into[2] = (byte)(value >> 16);
	}

	private static uint ReadUInt24(ReadOnlySpan<byte> from) => from[0] | ((uint)from[1] << 8) | ((uint)from[2] << 16);

	private static void WriteVector(Span<byte> into, Godot.Vector3 v)
	{
		BinaryPrimitives.WriteInt16LittleEndian(into, Quantize.MetersToI16(v.X));
		BinaryPrimitives.WriteInt16LittleEndian(into[2..], Quantize.MetersToI16(v.Y));
		BinaryPrimitives.WriteInt16LittleEndian(into[4..], Quantize.MetersToI16(v.Z));
	}

	private static Godot.Vector3 ReadVector(ReadOnlySpan<byte> from) => new(
		Quantize.I16ToMeters(BinaryPrimitives.ReadInt16LittleEndian(from)),
		Quantize.I16ToMeters(BinaryPrimitives.ReadInt16LittleEndian(from[2..])),
		Quantize.I16ToMeters(BinaryPrimitives.ReadInt16LittleEndian(from[4..])));
}
