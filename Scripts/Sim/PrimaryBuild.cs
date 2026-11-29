using System;

namespace Gdpyr.Sim;

/// <summary>Which primary a build is (docs/LOADOUT_V2.md LR-D2): none, a rifle, or a pump action.</summary>
public enum Platform : byte
{
	None = 0,
	Rifle = 1,
	Pump = 2,
}

/// <summary>Why <see cref="PrimaryBuild.IsValid"/> refuses a build: the first rule it breaks.</summary>
public enum BuildFault : byte
{
	None = 0,
	UnknownPlatform,

	/// <summary>No primary, with a part or a fire mode set.</summary>
	PartsWithoutPrimary,
	UnknownReceiver,
	UnknownBarrel,
	UnknownStock,
	UnknownOptic,

	/// <summary>A magazine index past the receiver's sizes, or one it has no magazine for (a capacity of 0).</summary>
	UnknownMagazine,
	UnknownTube,

	/// <summary>A tube set on a rifle.</summary>
	PumpPartOnRifle,

	/// <summary>An optic or a magazine set on a pump.</summary>
	RiflePartOnPump,

	/// <summary>A compact pump barrel with the full tube: the tube has to fit under the barrel (LR-D6).</summary>
	ShortTubeOnly,

	/// <summary>A rifle not in semi or auto, or a pump not in <see cref="FireMode.Pump"/>.</summary>
	BadFireMode,
}

/// <summary>
/// A primary built from parts (docs/LOADOUT_V2.md §4.1, LR-D2): a platform, then each
/// part as an index into <see cref="PrimaryParts"/>' list for that platform. A rifle
/// uses receiver, barrel, stock, optic and magazine; a pump receiver, barrel, stock and
/// tube; a part the platform does not use is 0. The bipod in the sketch is deferred past
/// LR10 (D4) and has no field.
///
/// <see cref="StartMode"/> is the fire mode a life starts in (LR-D26): semi or auto for a
/// rifle, <see cref="FireMode.Pump"/> for a pump, which has no selector.
/// </summary>
public struct PrimaryBuild : IEquatable<PrimaryBuild>
{
	public const byte Receiver556 = 0;
	public const byte Receiver300 = 1;
	public const byte Receiver308 = 2;
	public const byte Receiver50 = 3;
	public const byte Receiver12Gauge = 0;
	public const byte ReceiverHesh = 1;

	public const byte BarrelCompact = 0;
	public const byte BarrelStandard = 1;

	/// <summary>A rifle's longest barrel.</summary>
	public const byte BarrelMarksman = 2;

	/// <summary>A pump's longest barrel.</summary>
	public const byte BarrelLong = 2;

	public const byte StockNone = 0;
	public const byte StockTelescoping = 1;
	public const byte StockStandard = 2;
	public const byte StockFull = 0;
	public const byte StockPistolGrip = 1;

	public const byte OpticIron = 0;
	public const byte OpticReflex = 1;
	public const byte OpticMedium = 2;
	public const byte OpticSniper = 3;

	public const byte MagazineStandard = 0;
	public const byte MagazineExtended = 1;
	public const byte MagazineDrum = 2;

	public const byte TubeShort = 0;
	public const byte TubeFull = 1;

	public Platform Platform;
	public byte Receiver;
	public byte Barrel;
	public byte Stock;
	public byte Optic;
	public byte Magazine;
	public byte Tube;
	public FireMode StartMode;

	/// <summary>No primary (LR-D2 keeps it a choice).</summary>
	public static PrimaryBuild None => default;

	/// <summary>
	/// The default build, today's rifle (LR-D4): 5.56 · standard barrel · telescoping
	/// stock · reflex · 30, starting in auto as the rifle fires today.
	/// </summary>
	public static PrimaryBuild Default =>
		Rifle(Receiver556, BarrelStandard, StockTelescoping, OpticReflex, MagazineStandard, FireMode.Auto);

	/// <summary>The default pump (§4.1): 12 ga · standard barrel · full stock · full tube.</summary>
	public static PrimaryBuild DefaultPump => Pump(Receiver12Gauge, BarrelStandard, StockFull, TubeFull);

	/// <summary>
	/// The marksman build, which replaces the DMR (§4.1, §8): .308 · marksman barrel · standard
	/// stock · sniper · 10, in semi. What the DMR maps to where the old kit form names it
	/// (§9, the bots' marksman role until LR9).
	/// </summary>
	public static PrimaryBuild Marksman =>
		Rifle(Receiver308, BarrelMarksman, StockStandard, OpticSniper, MagazineStandard, FireMode.Semi);

	/// <summary>
	/// The HESH build, which takes the launcher's job (LR-D6, §8): 2-bore HESH · standard barrel
	/// · full stock · full tube. What the launcher maps to where the old kit form names it.
	/// </summary>
	public static PrimaryBuild Hesh => Pump(ReceiverHesh, BarrelStandard, StockFull, TubeFull);

	public static PrimaryBuild Rifle(byte receiver, byte barrel, byte stock, byte optic, byte magazine,
		FireMode mode = FireMode.Auto) => new()
	{
		Platform = Platform.Rifle,
		Receiver = receiver,
		Barrel = barrel,
		Stock = stock,
		Optic = optic,
		Magazine = magazine,
		StartMode = mode,
	};

	public static PrimaryBuild Pump(byte receiver, byte barrel, byte stock, byte tube) => new()
	{
		Platform = Platform.Pump,
		Receiver = receiver,
		Barrel = barrel,
		Stock = stock,
		Tube = tube,
		StartMode = FireMode.Pump,
	};

	public readonly bool HasPrimary => Platform != Platform.None;

	/// <summary>A rifle with a drum: whose magazines take a chest pair each on the rig (LR-D11).</summary>
	public readonly bool HasDrum => Platform == Platform.Rifle && Magazine == MagazineDrum;

	/// <summary>The first rule <paramref name="build"/> breaks against <paramref name="parts"/>, or <see cref="BuildFault.None"/>.</summary>
	public static BuildFault Check(in PrimaryBuild build, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		switch (build.Platform)
		{
			case Platform.None:
				return build == None ? BuildFault.None : BuildFault.PartsWithoutPrimary;

			case Platform.Rifle:
			{
				ReceiverPart receiver = parts.Receiver(Platform.Rifle, build.Receiver);
				if (receiver == null) { return BuildFault.UnknownReceiver; }
				if (build.Barrel >= parts.RifleBarrels.Length) { return BuildFault.UnknownBarrel; }
				if (build.Stock >= parts.RifleStocks.Length) { return BuildFault.UnknownStock; }
				if (build.Optic >= parts.Optics.Length) { return BuildFault.UnknownOptic; }
				if (receiver.Capacity(build.Magazine) <= 0) { return BuildFault.UnknownMagazine; }
				if (build.Tube != 0) { return BuildFault.PumpPartOnRifle; }
				return build.StartMode is FireMode.Semi or FireMode.Auto ? BuildFault.None : BuildFault.BadFireMode;
			}

			case Platform.Pump:
			{
				ReceiverPart receiver = parts.Receiver(Platform.Pump, build.Receiver);
				if (receiver == null) { return BuildFault.UnknownReceiver; }
				if (build.Barrel >= parts.PumpBarrels.Length) { return BuildFault.UnknownBarrel; }
				if (build.Stock >= parts.PumpStocks.Length) { return BuildFault.UnknownStock; }
				if (receiver.Capacity(build.Tube) <= 0) { return BuildFault.UnknownTube; }
				if (build.Optic != 0 || build.Magazine != 0) { return BuildFault.RiflePartOnPump; }
				if (build.Barrel == BarrelCompact && build.Tube != TubeShort) { return BuildFault.ShortTubeOnly; }
				return build.StartMode == FireMode.Pump ? BuildFault.None : BuildFault.BadFireMode;
			}

			default:
				return BuildFault.UnknownPlatform;
		}
	}

	/// <summary>Whether <see cref="Sanitize"/> would leave <paramref name="build"/> as it is: what a locker and the editor ask.</summary>
	public static bool IsValid(in PrimaryBuild build, PrimaryParts parts) => Check(build, parts) == BuildFault.None;

	/// <summary>
	/// <paramref name="build"/> trimmed to one that <see cref="IsValid"/> accepts. A platform
	/// this build does not know is the default build; a part past its list is the default
	/// build's (or the first); a part the platform does not use is 0; a magazine size the
	/// receiver lacks is the standard one; a compact pump barrel takes the short tube; the
	/// fire mode is auto on a rifle that has neither semi nor auto, and the pump's own on a
	/// pump. Clients send builds, so hostile bytes are expected here.
	/// </summary>
	public static PrimaryBuild Sanitize(PrimaryBuild build, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		switch (build.Platform)
		{
			case Platform.None:
				return None;

			case Platform.Rifle:
			{
				PrimaryBuild fallback = Default;
				build.Receiver = Within(build.Receiver, parts.RifleReceivers.Length, fallback.Receiver);
				build.Barrel = Within(build.Barrel, parts.RifleBarrels.Length, fallback.Barrel);
				build.Stock = Within(build.Stock, parts.RifleStocks.Length, fallback.Stock);
				build.Optic = Within(build.Optic, parts.Optics.Length, fallback.Optic);
				ReceiverPart receiver = parts.Receiver(Platform.Rifle, build.Receiver);
				if (receiver == null || receiver.Capacity(build.Magazine) <= 0)
				{
					build.Magazine = MagazineStandard;
				}

				build.Tube = 0;
				if (build.StartMode is not (FireMode.Semi or FireMode.Auto))
				{
					build.StartMode = FireMode.Auto;
				}

				return build;
			}

			case Platform.Pump:
			{
				PrimaryBuild fallback = DefaultPump;
				build.Receiver = Within(build.Receiver, parts.PumpReceivers.Length, fallback.Receiver);
				build.Barrel = Within(build.Barrel, parts.PumpBarrels.Length, fallback.Barrel);
				build.Stock = Within(build.Stock, parts.PumpStocks.Length, fallback.Stock);
				ReceiverPart receiver = parts.Receiver(Platform.Pump, build.Receiver);
				if (receiver == null || receiver.Capacity(build.Tube) <= 0)
				{
					build.Tube = fallback.Tube;
				}

				if (build.Barrel == BarrelCompact)
				{
					build.Tube = TubeShort;
				}

				build.Optic = 0;
				build.Magazine = 0;
				build.StartMode = FireMode.Pump;
				return build;
			}

			default:
				return Default;
		}
	}

	/// <summary>
	/// What a build is (§4.1), computed from its parts: the weapon's stats as the
	/// simulation steps them, what it weighs and what one rig item of its ammunition holds,
	/// its recoil and cones, its sights, and the round's muzzle velocity, damage and
	/// penetration. A build <see cref="IsValid"/> refuses is sanitized first; no primary is
	/// <see cref="PrimaryStats.Empty"/>.
	/// </summary>
	public static PrimaryStats Stats(PrimaryBuild build, PrimaryParts parts)
	{
		build = Sanitize(build, parts);
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		if (receiver == null)
		{
			return PrimaryStats.Empty;
		}

		BarrelPart barrel = parts.Barrels(build.Platform)[build.Barrel];
		StockPart stock = parts.Stocks(build.Platform)[build.Stock];
		float kickDegrees = receiver.KickDegrees * stock.KickFactor * barrel.KickFactor;
		float hipCone = parts.HipConeDegrees * stock.HipConeFactor;
		float barrelKg = receiver.BarrelWeightKg * barrel.WeightFactor;

		bool rifle = build.Platform == Platform.Rifle;
		int size = rifle ? build.Magazine : build.Tube;
		int capacity = receiver.Capacity(size);
		float weightKg;
		float aimSeconds;
		float reloadSeconds;
		float magnification;
		AimSight sight;
		float aimedCone;
		float pattern;
		CarryStats carry;
		if (rifle)
		{
			OpticPart optic = parts.Optics[build.Optic];
			weightKg = receiver.WeightKg + barrelKg + stock.WeightKg + optic.WeightKg + receiver.MagazineWeightKg(size);
			aimSeconds = parts.BaseAimSeconds + receiver.AimSeconds + barrel.AimSeconds + stock.AimSeconds
				+ optic.AimSeconds;
			reloadSeconds = receiver.ReloadSeconds * parts.ReloadFactor(size);
			magnification = optic.Magnification;
			sight = optic.Sight;
			aimedCone = barrel.ConeDegrees;
			pattern = 0f;
			carry = new CarryStats(weightKg, capacity, receiver.MagazineWeightKg(size));
		}
		else
		{
			weightKg = receiver.WeightKg + barrelKg + stock.WeightKg + receiver.MagazineWeightKg(size);
			aimSeconds = parts.BaseAimSeconds + parts.PumpAimSeconds + receiver.AimSeconds + barrel.AimSeconds
				+ stock.AimSeconds;
			reloadSeconds = receiver.ReloadSeconds;
			// A pistol grip alone raises no sights (§6.3, D42): aiming braces it, narrowing the
			// cone over the aim time, and magnifies nothing.
			magnification = stock.RaisesSights ? parts.PumpMagnification : 1f;
			sight = stock.RaisesSights ? AimSight.Irons : AimSight.Unsighted;

			// The pattern is the pump's spread when aimed: its centre goes through no cone
			// of its own, so the pellets land where §4.6's table puts them (LR-D18).
			aimedCone = 0f;
			pattern = barrel.ConeDegrees;
			carry = new CarryStats(weightKg, receiver.CarrierRounds, receiver.CarrierWeightKg);
		}

		var weapon = new WeaponStats(build.StartMode, receiver.TicksBetweenShots, capacity,
			WeaponStats.SecondsToTicks(reloadSeconds), damage: 0f, selectFire: rifle);
		var recoil = new RecoilStats(Radians(kickDegrees),
			Radians(receiver.RecoveryDegreesPerSecond) / SimConfig.TickRate, receiver.YawPattern, Radians(aimedCone),
			Radians(hipCone));

		return new PrimaryStats
		{
			Platform = build.Platform,
			Weapon = weapon,
			Carry = carry,
			Recoil = recoil,
			Aim = new AimStats(magnification, WeaponStats.SecondsToTicks(aimSeconds), sight),
			MuzzleVelocity = receiver.MuzzleVelocity * barrel.MuzzleVelocityFactor,
			AimSeconds = aimSeconds,
			ReloadSeconds = reloadSeconds,
			KickDegrees = kickDegrees,
			Magnification = magnification,
			RoundDamage = receiver.Damage,
			Pellets = Math.Max(receiver.Pellets, 1),
			Penetration = receiver.Penetration,
			Explosive = receiver.Explosive,
			PatternDegrees = pattern,
		};
	}

	/// <summary>A build in one line: <c>5.56 mm / .223 · standard · telescoping stock · reflex · 30</c>.</summary>
	public static string Describe(PrimaryBuild build, PrimaryParts parts)
	{
		build = Sanitize(build, parts);
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		if (receiver == null)
		{
			return "no primary";
		}

		string barrel = parts.Barrels(build.Platform)[build.Barrel].Name;
		string stock = parts.Stocks(build.Platform)[build.Stock].Name;
		return build.Platform == Platform.Rifle
			? $"{receiver.Label} · {barrel} · {stock} stock · {parts.Optics[build.Optic].Name} · {receiver.Capacity(build.Magazine)}"
			: $"{receiver.Label} · {barrel} barrel · {stock} · {receiver.Capacity(build.Tube)}-round tube";
	}

	public readonly bool Equals(PrimaryBuild other) =>
		Platform == other.Platform && Receiver == other.Receiver && Barrel == other.Barrel && Stock == other.Stock
		&& Optic == other.Optic && Magazine == other.Magazine && Tube == other.Tube && StartMode == other.StartMode;

	public override readonly bool Equals(object obj) => obj is PrimaryBuild other && Equals(other);

	public override readonly int GetHashCode() =>
		HashCode.Combine(Platform, Receiver, Barrel, Stock, Optic, Magazine, Tube, StartMode);

	public static bool operator ==(PrimaryBuild a, PrimaryBuild b) => a.Equals(b);

	public static bool operator !=(PrimaryBuild a, PrimaryBuild b) => !a.Equals(b);

	public override readonly string ToString() =>
		$"{Platform} r{Receiver} b{Barrel} s{Stock} o{Optic} m{Magazine} t{Tube} {StartMode}";

	private static byte Within(byte index, int count, byte fallback) =>
		index < count ? index : fallback < count ? fallback : (byte)0;

	private static float Radians(float degrees) => degrees * (MathF.PI / 180f);
}

/// <summary>
/// What a build is, as <see cref="PrimaryBuild.Stats"/> computes it: the four things the
/// simulation already reads a weapon as — <see cref="WeaponStats"/>, <see cref="CarryStats"/>,
/// <see cref="AimStats"/>, and now <see cref="RecoilStats"/> — and the round's numbers,
/// which LR2's projectiles carry.
/// </summary>
public readonly struct PrimaryStats
{
	public Platform Platform { get; init; }

	/// <summary>
	/// Mode, cadence, magazine and reload, as a <c>.tres</c> weapon's <c>ToStats</c> gives
	/// them. Its damage is 0 and its cone 0, as a projectile weapon's are: the round carries
	/// the damage, and <see cref="Recoil"/> the cones.
	/// </summary>
	public WeaponStats Weapon { get; init; }

	/// <summary>The gun loaded, and what one rig item of its ammunition — a magazine or a shell carrier — holds and weighs.</summary>
	public CarryStats Carry { get; init; }

	public RecoilStats Recoil { get; init; }

	public AimStats Aim { get; init; }

	/// <summary>The round's muzzle velocity: the receiver's × the barrel's factor [m/s].</summary>
	public float MuzzleVelocity { get; init; }

	public float AimSeconds { get; init; }

	/// <summary>A rifle's full reload, or a pump's for one shell [s].</summary>
	public float ReloadSeconds { get; init; }

	public float KickDegrees { get; init; }

	public float Magnification { get; init; }

	/// <summary>Damage of one round, or of one pellet.</summary>
	public float RoundDamage { get; init; }

	public int Pellets { get; init; }

	public float Penetration { get; init; }

	public bool Explosive { get; init; }

	/// <summary>A pump barrel's pellet pattern half-angle [deg] (LR-D18); 0 for a rifle.</summary>
	public float PatternDegrees { get; init; }

	public static PrimaryStats Empty => new() { Weapon = default, Carry = default, Pellets = 0 };

	public bool IsEmpty => Platform == Platform.None;

	public int Capacity => Weapon.MagazineSize;

	public float WeightKg => Carry.WeightKg;

	public float RoundsPerMinute => SimConfig.TickRate * 60f / Weapon.TicksBetweenShots;
}
