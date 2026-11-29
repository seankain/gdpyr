using System;
using System.Buffers.Binary;

namespace Gdpyr.Sim;

/// <summary>
/// A whole kit as the two kit requests carry it (docs/LOADOUT_V2.md §10.2, LR-D21):
/// <c>ClientSelectLoadout</c> for the next spawn and <c>ClientLockerLoadout</c> at a locker.
///
/// <code>
/// 0–1  build: KitFlags.PackBuild, the platform in bits 12–13
/// 2    armour tiers: helmet 2 · vest 2 · modules 4
/// 3–5  rig: ten slots × 2 bits · reserved 4
/// </code>
///
/// Six bytes, the record's own fields (<see cref="KitFlags"/>) with the platform the record
/// keeps in its weapon byte. Decoding is total and faithful: any six bytes are some kit, a
/// broken one included, which the server's validator then refuses and says why
/// (<see cref="Loadout.Check"/>) — a request is never trimmed into a kit nobody asked for.
/// </summary>
public static class KitCodec
{
	public const int SizeBytes = 6;

	public static byte[] Encode(in LoadoutSelection kit)
	{
		var payload = new byte[SizeBytes];
		Encode(kit, payload);
		return payload;
	}

	/// <summary>Returns the bytes written, or 0 if <paramref name="into"/> is too small.</summary>
	public static int Encode(in LoadoutSelection kit, Span<byte> into)
	{
		if (into.Length < SizeBytes)
		{
			return 0;
		}

		BinaryPrimitives.WriteUInt16LittleEndian(into, KitFlags.PackBuildWithPlatform(kit.Build));
		into[2] = KitFlags.PackTiers(kit.Helmet, kit.Armour, kit.Modules);
		uint rig = kit.Rig.Bits;
		into[3] = (byte)rig;
		into[4] = (byte)(rig >> 8);
		into[5] = (byte)(rig >> 16);
		return SizeBytes;
	}

	/// <summary>
	/// The kit <paramref name="payload"/> asks for: its build, helmet, vest, modules and rig,
	/// and nothing else set. False only for a payload too short to be one.
	/// </summary>
	public static bool TryDecode(ReadOnlySpan<byte> payload, out LoadoutSelection kit)
	{
		kit = default;
		if (payload.Length < SizeBytes)
		{
			return false;
		}

		byte tiers = payload[2];
		kit = new LoadoutSelection
		{
			Build = KitFlags.UnpackBuildWithPlatform(BinaryPrimitives.ReadUInt16LittleEndian(payload)),
			Helmet = KitFlags.Helmet(tiers),
			Armour = KitFlags.Vest(tiers),
			Modules = KitFlags.Modules(tiers),
			Rig = new Rig(payload[3] | ((uint)payload[4] << 8) | ((uint)payload[5] << 16)),
		};
		return true;
	}
}
