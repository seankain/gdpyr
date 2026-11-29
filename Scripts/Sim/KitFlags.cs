using System;

namespace Gdpyr.Sim;

/// <summary>
/// The kit's fields of the player record v3 (docs/LOADOUT_V2.md §10.1, LR-D20): bytes 29–41,
/// after the weapon byte, which carries the build's platform and the primary's fire mode
/// (<see cref="WeaponFlags"/>). With them the record is the whole kit — the build, the armour
/// set and the rig — and what is left of it: the primary's and the pistol's spare rounds,
/// the grenades and each armour piece's points. The owning client derives its reserve, its
/// reload, its HUD and its speed from these (L-D13), and a demo's playback its speed.
///
/// <code>
/// 29–30  build: rifle — receiver 2 · barrel 2 · stock 2 · optic 2 · magazine 2 · reserved 1 (the bipod) · start mode 1
///               pump  — receiver 1 · barrel 2 · stock 1 · tube 1
///               bits 12–13 the platform in a kit request (KitCodec); 0 on the record, whose byte 28 has it
/// 31–33  primary reserve 10 · pistol reserve 7 · grenades 3 · reserved 4
/// 34     armour tiers: helmet 2 · vest 2 · modules 4
/// 35–38  points: vest 7 · helmet 6 · neck, arms, groin, legs 3 each, in sevenths of full · reserved 7
/// 39–41  rig: ten slots × 2 bits · reserved 4
/// </code>
///
/// The plan's "eighths" for a module's points cannot say both none and full in three bits;
/// the field is sevenths, exact at none and at full (<see cref="ModuleLevel"/>). Only the
/// server applies damage, so a client only draws these.
///
/// Every reader is total: any bytes decode to some kit, which whoever uses it sanitizes.
/// </summary>
public static class KitFlags
{
	// ---- the build word ---------------------------------------------------------

	private const int PlatformShift = 12;
	private const int RifleStartModeBit = 1 << 11;

	/// <summary>
	/// A build's parts as 16 bits, without its platform (the record's byte 28 has it):
	/// two bits each of receiver, barrel, stock, optic and magazine and the start mode at
	/// bit 11 for a rifle; receiver 1, barrel 2, stock 1 and tube 1 for a pump; 0 for none.
	/// Each part is masked to its field, so a part past it — never a sanitized build's — is cut.
	/// </summary>
	public static ushort PackBuild(in PrimaryBuild build) => build.Platform switch
	{
		Platform.Rifle => (ushort)((build.Receiver & 3) | ((build.Barrel & 3) << 2) | ((build.Stock & 3) << 4)
			| ((build.Optic & 3) << 6) | ((build.Magazine & 3) << 8)
			| (build.StartMode == FireMode.Auto ? RifleStartModeBit : 0)),
		Platform.Pump => (ushort)((build.Receiver & 1) | ((build.Barrel & 3) << 1) | ((build.Stock & 1) << 3)
			| ((build.Tube & 1) << 4)),
		_ => 0,
	};

	/// <summary>
	/// The build <paramref name="bits"/> says on <paramref name="platform"/>: the inverse of
	/// <see cref="PackBuild"/>. A pump starts in its own mode; no primary has no parts. A
	/// platform this build does not know keeps its value, for the validator to refuse.
	/// </summary>
	public static PrimaryBuild UnpackBuild(Platform platform, ushort bits) => platform switch
	{
		Platform.None => PrimaryBuild.None,
		Platform.Rifle => PrimaryBuild.Rifle((byte)(bits & 3), (byte)((bits >> 2) & 3), (byte)((bits >> 4) & 3),
			(byte)((bits >> 6) & 3), (byte)((bits >> 8) & 3), (bits & RifleStartModeBit) != 0 ? FireMode.Auto : FireMode.Semi),
		Platform.Pump => PrimaryBuild.Pump((byte)(bits & 1), (byte)((bits >> 1) & 3), (byte)((bits >> 3) & 1),
			(byte)((bits >> 4) & 1)),
		_ => new PrimaryBuild { Platform = platform },
	};

	/// <summary>A build with its platform in bits 12–13, as a kit request carries it (<see cref="KitCodec"/>).</summary>
	public static ushort PackBuildWithPlatform(in PrimaryBuild build) =>
		(ushort)(PackBuild(build) | (((int)build.Platform & 3) << PlatformShift));

	/// <summary>The inverse of <see cref="PackBuildWithPlatform"/>.</summary>
	public static PrimaryBuild UnpackBuildWithPlatform(ushort bits) =>
		UnpackBuild((Platform)((bits >> PlatformShift) & 3), bits);

	// ---- spare rounds and grenades ---------------------------------------------

	private const int ReserveBits = 10;
	private const int PistolBits = 7;
	private const int GrenadeBits = 3;

	/// <summary>The most primary spare rounds the record can say: ten bits. Two drums are 400.</summary>
	public const int MaxReserve = (1 << ReserveBits) - 1;

	/// <summary>The most pistol spare rounds the record can say: seven bits. Ten pistol magazines are 120.</summary>
	public const int MaxPistolReserve = (1 << PistolBits) - 1;

	/// <summary>The most grenades the record can say: three bits. A rig holds four (<see cref="Rig.MaxGrenades"/>).</summary>
	public const int MaxGrenades = (1 << GrenadeBits) - 1;

	/// <summary>Bytes 31–33 as one 24-bit value, each count clamped to its field.</summary>
	public static uint PackSpares(int reserve, int pistolReserve, int grenades) =>
		(uint)Math.Clamp(reserve, 0, MaxReserve)
		| ((uint)Math.Clamp(pistolReserve, 0, MaxPistolReserve) << ReserveBits)
		| ((uint)Math.Clamp(grenades, 0, MaxGrenades) << (ReserveBits + PistolBits));

	public static int Reserve(uint spares) => (int)(spares & MaxReserve);

	public static int PistolReserve(uint spares) => (int)((spares >> ReserveBits) & MaxPistolReserve);

	public static int Grenades(uint spares) => (int)((spares >> (ReserveBits + PistolBits)) & MaxGrenades);

	// ---- armour ------------------------------------------------------------------

	/// <summary>Byte 34: the helmet's tier, the vest's and the modules worn.</summary>
	public static byte PackTiers(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules) =>
		(byte)(((int)helmet & 3) | (((int)vest & 3) << 2) | (((int)modules & 0xF) << 4));

	public static BodyArmourTier Helmet(byte tiers) => (BodyArmourTier)(tiers & 3);

	public static BodyArmourTier Vest(byte tiers) => (BodyArmourTier)((tiers >> 2) & 3);

	public static ArmourModules Modules(byte tiers) => (ArmourModules)((tiers >> 4) & 0xF);

	/// <summary>The most vest points the record can say: seven bits. The heavy vest has 100.</summary>
	public const int MaxVestPoints = (1 << 7) - 1;

	/// <summary>The most points the record says for the vest, which obs-4's armour fields are normalised by.</summary>
	public const int MaxArmourPoints = MaxVestPoints;

	/// <summary>The most helmet points the record can say: six bits. The heavy helmet has 60.</summary>
	public const int MaxHelmetPoints = (1 << 6) - 1;

	/// <summary>A module's points on the record are a level from 0 (none) to this (full).</summary>
	public const int ModuleLevels = 7;

	/// <summary>
	/// A module's points as a level of <see cref="ModuleLevels"/>: 0 only with none left,
	/// <see cref="ModuleLevels"/> only when full, and in between the fraction rounded up,
	/// at most one short of full — so a spent piece and a full one are told exactly.
	/// </summary>
	public static int ModuleLevel(int points, int full)
	{
		if (full <= 0 || points <= 0)
		{
			return 0;
		}

		if (points >= full)
		{
			return ModuleLevels;
		}

		int level = (int)Math.Ceiling(points * (double)ModuleLevels / full);
		return Math.Clamp(level, 1, ModuleLevels - 1);
	}

	/// <summary>The points a level stands for: none, full, or the level's share of full rounded.</summary>
	public static int ModulePoints(int level, int full)
	{
		if (full <= 0 || level <= 0)
		{
			return 0;
		}

		return level >= ModuleLevels ? full : (int)Math.Round(level * (double)full / ModuleLevels, MidpointRounding.AwayFromZero);
	}

	/// <summary>Bytes 35–38 as one 32-bit value: the vest's and the helmet's points whole, each module's as a level.</summary>
	public static uint PackPoints(in ArmourSet armour)
	{
		uint packed = (uint)Math.Clamp(armour.Vest.Points, 0, MaxVestPoints)
			| ((uint)Math.Clamp(armour.Helmet.Points, 0, MaxHelmetPoints) << 7);
		int shift = 13;
		foreach (HitRegion region in ModuleRegions)
		{
			BodyArmourState piece = armour[region];
			packed |= (uint)ModuleLevel(piece.Points, BodyArmour.MaxPoints(region, piece.Tier)) << shift;
			shift += 3;
		}

		return packed;
	}

	/// <summary>
	/// The armour set the record says: the pieces <paramref name="tiers"/> names, each with
	/// the points <paramref name="points"/> gives it, clamped to what that piece holds.
	/// </summary>
	public static ArmourSet UnpackArmour(byte tiers, uint points)
	{
		ArmourModules modules = Modules(tiers);
		var armour = new ArmourSet
		{
			Helmet = new BodyArmourState(HitRegion.Head, Helmet(tiers), (int)((points >> 7) & MaxHelmetPoints)),
			Vest = new BodyArmourState(HitRegion.Torso, Vest(tiers), (int)(points & MaxVestPoints)),
		};

		int shift = 13;
		foreach (HitRegion region in ModuleRegions)
		{
			BodyArmourTier tier = (modules & ModuleOf(region)) != 0 ? BodyArmourTier.Light : BodyArmourTier.None;
			int level = (int)((points >> shift) & 7);
			ArmourSet.Piece(ref armour, region) =
				new BodyArmourState(region, tier, ModulePoints(level, BodyArmour.MaxPoints(region, tier)));
			shift += 3;
		}

		return armour;
	}

	/// <summary>Byte 34 for an armour set as worn.</summary>
	public static byte TiersOf(in ArmourSet armour) => PackTiers(armour.Helmet.Tier, armour.Vest.Tier, armour.Modules);

	/// <summary>The modules in the record's order: neck, arms, groin, legs.</summary>
	private static readonly HitRegion[] ModuleRegions = { HitRegion.Neck, HitRegion.Arms, HitRegion.Groin, HitRegion.Legs };

	private static ArmourModules ModuleOf(HitRegion region) => region switch
	{
		HitRegion.Neck => ArmourModules.Neck,
		HitRegion.Arms => ArmourModules.Arms,
		HitRegion.Groin => ArmourModules.Groin,
		HitRegion.Legs => ArmourModules.Legs,
		_ => ArmourModules.None,
	};
}
