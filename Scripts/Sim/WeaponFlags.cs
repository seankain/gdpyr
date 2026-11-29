using System;

namespace Gdpyr.Sim;

/// <summary>
/// The equipped slot, the reload state, the player's team, the primary build's platform and
/// the primary's fire mode, packed into the player record's byte 28 (docs/NETCODE.md §7,
/// docs/LOADOUT_V2.md §10.1):
///
/// <code>slot 2 · reloading 1 · team 1 · platform 2 · fire mode 1 · reserved 1</code>
///
/// One byte rather than five fields because it is per player per snapshot at 30 Hz, and
/// because everything in it is either two bits wide or a flag.
///
/// The team bit was M3's addition. It could have been its own reliable message — a player
/// changes side about once a round — but the snapshot is the one thing a client is never
/// wrong about for long, and a missed side-change would leave a strategist's abandoned body
/// being shot at.
///
/// Record v3 (LR-D20) replaced the large weapon's two bits with the build's platform — none,
/// rifle or pump — whose parts are bytes 29–30 (<see cref="KitFlags.PackBuild"/>), and the
/// grenade count's two with the primary's fire mode (LR-D26: semi or auto; a pump has no
/// selector and says semi). The grenades moved to bytes 31–33, three bits, as a rig holds
/// four. A demo written before is refused (<c>DemoFormat.Version</c> 8).
/// </summary>
public static class WeaponFlags
{
	private const int SlotMask = 0b11;
	private const int ReloadingBit = 1 << 2;
	private const int StrategistBit = 1 << 3;
	private const int PlatformShift = 4;
	private const int PlatformMask = 0b11 << PlatformShift;
	private const int AutoBit = 1 << 6;

	/// <param name="platform">The primary build's platform; none for no primary.</param>
	/// <param name="mode">The primary's fire mode: auto sets the bit, anything else leaves it clear.</param>
	public static byte Pack(int slot, bool reloading, Team team, Platform platform = Platform.None,
		FireMode mode = FireMode.Semi)
	{
		int packed = Math.Clamp(slot, 0, SimConfig.WeaponSlots - 1) & SlotMask;
		if (reloading)
		{
			packed |= ReloadingBit;
		}

		if (team == Team.Strategist)
		{
			packed |= StrategistBit;
		}

		packed |= ((int)platform << PlatformShift) & PlatformMask;
		if (mode == FireMode.Auto)
		{
			packed |= AutoBit;
		}

		return (byte)packed;
	}

	public static int Slot(byte flags) => Math.Min(flags & SlotMask, SimConfig.WeaponSlots - 1);

	public static bool IsReloading(byte flags) => (flags & ReloadingBit) != 0;

	public static Team TeamOf(byte flags) => (flags & StrategistBit) != 0 ? Team.Strategist : Team.GroundForce;

	/// <summary>
	/// The primary build's platform, as the two bits say it — including the value no platform
	/// has, which a kit read from it sanitizes (<see cref="PrimaryBuild.Sanitize"/>).
	/// </summary>
	public static Platform PlatformOf(byte flags) => (Platform)((flags & PlatformMask) >> PlatformShift);

	/// <summary>The primary's fire mode: auto or semi (LR-D26). A pump's reads semi and is fired in its own mode.</summary>
	public static FireMode ModeOf(byte flags) => (flags & AutoBit) != 0 ? FireMode.Auto : FireMode.Semi;

	/// <summary><paramref name="flags"/> with its platform bits replaced by <paramref name="platform"/>'s.</summary>
	public static byte WithPlatform(byte flags, Platform platform) =>
		(byte)((flags & ~PlatformMask) | (((int)platform << PlatformShift) & PlatformMask));
}
