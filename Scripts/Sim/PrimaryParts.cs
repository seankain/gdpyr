using System;

namespace Gdpyr.Sim;

/// <summary>
/// A receiver: what a primary is chambered for and how it cycles (docs/LOADOUT_V2.md
/// §4.1, LR-D3). A rifle receiver takes a magazine of three sizes; a pump receiver a
/// tube of two. Every other part only scales what the receiver sets.
/// </summary>
public sealed class ReceiverPart
{
	/// <summary>What a request, a log and the bench call it: <c>556</c>, <c>308</c>, <c>12ga</c>.</summary>
	public string Name { get; init; } = string.Empty;

	/// <summary>What the bench prints: <c>5.56 mm / .223</c>.</summary>
	public string Label { get; init; } = string.Empty;

	/// <summary>Ticks between two shots at 60 Hz, in either fire mode (LR-D26), or a pump's cycle.</summary>
	public int TicksBetweenShots { get; init; } = 1;

	/// <summary>Damage of one round, or of one pellet for buckshot; a HESH round's direct hit.</summary>
	public float Damage { get; init; }

	/// <summary>Projectiles one shot puts out: one, or buckshot's nine (LR-D18).</summary>
	public int Pellets { get; init; } = 1;

	/// <summary>Against a piece's protection class (LR-D9). 0 for 9 mm, buckshot and an explosive round.</summary>
	public float Penetration { get; init; }

	/// <summary>An explosive round, which armour meets at its blast share rather than by penetration.</summary>
	public bool Explosive { get; init; }

	/// <summary>Muzzle velocity with the standard barrel [m/s].</summary>
	public float MuzzleVelocity { get; init; }

	/// <summary>Vertical kick of one shot with the telescoping (rifle) or full (pump) stock and the standard barrel [deg].</summary>
	public float KickDegrees { get; init; }

	/// <summary>How fast the kick comes back once <see cref="Recoil.RecoveryDelayTicks"/> pass without a shot [deg/s].</summary>
	public float RecoveryDegreesPerSecond { get; init; }

	/// <summary>
	/// The sideways kick of shot <c>n</c> as a share of <see cref="Recoil.YawShare"/> × its
	/// vertical kick: eight values in [-1, 1], repeated. Positive turns the shot left, as a
	/// positive yaw does (<see cref="Aim.Direction"/>).
	/// </summary>
	public float[] YawPattern { get; init; } = new float[Recoil.PatternLength];

	/// <summary>The receiver group: upper and lower, or the action [kg].</summary>
	public float WeightKg { get; init; }

	/// <summary>The standard barrel [kg]; the others are a factor of it.</summary>
	public float BarrelWeightKg { get; init; }

	/// <summary>Rounds a magazine holds — standard, extended, drum — or a tube — short, full. 0 for none.</summary>
	public int[] Capacities { get; init; } = Array.Empty<int>();

	/// <summary>One loaded magazine or tube [kg], in <see cref="Capacities"/>' order.</summary>
	public float[] MagazineWeightsKg { get; init; } = Array.Empty<float>();

	/// <summary>A pump's shell carrier: the shells one rig slot holds. 0 for a rifle, whose rig items are its magazines.</summary>
	public int CarrierRounds { get; init; }

	/// <summary>One loaded shell carrier [kg].</summary>
	public float CarrierWeightKg { get; init; }

	/// <summary>A rifle's reload with its standard magazine, or a pump's for one shell [s].</summary>
	public float ReloadSeconds { get; init; }

	/// <summary>Added to the time it takes to raise the sights [s].</summary>
	public float AimSeconds { get; init; }

	/// <summary>The rounds <paramref name="index"/> holds, or 0 for one this receiver does not take.</summary>
	public int Capacity(int index) => index >= 0 && index < Capacities.Length ? Math.Max(Capacities[index], 0) : 0;

	public float MagazineWeightKg(int index) =>
		index >= 0 && index < MagazineWeightsKg.Length ? MathF.Max(MagazineWeightsKg[index], 0f) : 0f;

	public float YawAt(uint shot) => YawPattern.Length == 0 ? 0f : YawPattern[shot % (uint)YawPattern.Length];
}

/// <summary>
/// A barrel (§4.1): scales the receiver's muzzle velocity, kick and barrel weight, adds
/// to the aim time, and sets the aimed cone (a rifle's, LR-D17) or the pellet pattern's
/// half-angle (a pump's, LR-D18).
/// </summary>
public readonly struct BarrelPart
{
	public readonly string Name;
	public readonly float MuzzleVelocityFactor;
	public readonly float WeightFactor;
	public readonly float KickFactor;
	public readonly float AimSeconds;

	/// <summary>A rifle barrel's aimed cone, or a pump barrel's pattern half-angle [deg].</summary>
	public readonly float ConeDegrees;

	public BarrelPart(string name, float muzzleVelocityFactor, float weightFactor, float kickFactor, float aimSeconds,
		float coneDegrees)
	{
		Name = name;
		MuzzleVelocityFactor = muzzleVelocityFactor;
		WeightFactor = weightFactor;
		KickFactor = kickFactor;
		AimSeconds = aimSeconds;
		ConeDegrees = coneDegrees;
	}
}

/// <summary>A stock (§4.1): its weight, and what it does to the kick, the aim time and the hip cone.</summary>
public readonly struct StockPart
{
	public readonly string Name;
	public readonly float WeightKg;
	public readonly float KickFactor;
	public readonly float AimSeconds;
	public readonly float HipConeFactor;

	/// <summary>
	/// Whether a pump with this stock raises its sights. A pistol grip alone cannot: aiming
	/// with it narrows the cone without magnification (§4.1). Every rifle stock can.
	/// </summary>
	public readonly bool RaisesSights;

	public StockPart(string name, float weightKg, float kickFactor, float aimSeconds, float hipConeFactor,
		bool raisesSights = true)
	{
		Name = name;
		WeightKg = weightKg;
		KickFactor = kickFactor;
		AimSeconds = aimSeconds;
		HipConeFactor = hipConeFactor;
		RaisesSights = raisesSights;
	}
}

/// <summary>An optic (§4.1, §6.3): its weight, magnification, aim time, and whether it is looked through as a scope.</summary>
public readonly struct OpticPart
{
	public readonly string Name;
	public readonly float WeightKg;
	public readonly float Magnification;
	public readonly float AimSeconds;

	/// <summary>Drawn as today's scope overlay (<c>ScopeOverlay</c>) rather than raised sights.</summary>
	public readonly bool Scoped;

	/// <summary>
	/// Drawn as a sight picture — a reticle ring over a view that is not blacked out
	/// (§6.3, D41) — rather than raised sights: the medium-range optic.
	/// </summary>
	public readonly bool SightPicture;

	public OpticPart(string name, float weightKg, float magnification, float aimSeconds, bool scoped = false,
		bool sightPicture = false)
	{
		Name = name;
		WeightKg = weightKg;
		Magnification = magnification;
		AimSeconds = aimSeconds;
		Scoped = scoped;
		SightPicture = sightPicture && !scoped;
	}

	/// <summary>What the player looks along with this optic's sights up (§6.3).</summary>
	public AimSight Sight => Scoped ? AimSight.Scope : SightPicture ? AimSight.Ring : AimSight.Irons;
}

/// <summary>
/// The parts table both platforms are built from (docs/LOADOUT_V2.md §4.1, LR-D3). Handed
/// in to <see cref="PrimaryBuild"/>'s functions as data rather than read by them, so
/// <c>dotnet test</c> needs no resources and LR2's <c>Weapons/primary/parts.tres</c> can
/// replace <see cref="Plan"/> without a rule changing.
///
/// The indices into each list are the build's part bytes and so a protocol value once
/// LR3 puts a build on the record: append, never reorder.
/// </summary>
public sealed class PrimaryParts
{
	public ReceiverPart[] RifleReceivers { get; init; } = Array.Empty<ReceiverPart>();
	public ReceiverPart[] PumpReceivers { get; init; } = Array.Empty<ReceiverPart>();
	public BarrelPart[] RifleBarrels { get; init; } = Array.Empty<BarrelPart>();
	public BarrelPart[] PumpBarrels { get; init; } = Array.Empty<BarrelPart>();
	public StockPart[] RifleStocks { get; init; } = Array.Empty<StockPart>();
	public StockPart[] PumpStocks { get; init; } = Array.Empty<StockPart>();
	public OpticPart[] Optics { get; init; } = Array.Empty<OpticPart>();

	/// <summary>Names of a rifle's magazine sizes, by index: standard, extended, drum.</summary>
	public string[] MagazineNames { get; init; } = { "standard", "extended", "drum" };

	/// <summary>Names of a pump's tubes, by index: short, full.</summary>
	public string[] TubeNames { get; init; } = { "short", "full" };

	/// <summary>A rifle's reload with each magazine size, as a factor of its receiver's (§4.1).</summary>
	public float[] ReloadFactors { get; init; } = { 1.00f, 1.15f, 1.60f };

	/// <summary>The time to raise the sights before any part adds to it: today's rifle's [s].</summary>
	public float BaseAimSeconds { get; init; } = 0.18f;

	/// <summary>A pump's sights come up this much slower than a rifle's, before its parts [s].</summary>
	public float PumpAimSeconds { get; init; } = 0.12f;

	/// <summary>A pump's sights when its stock lets them be raised.</summary>
	public float PumpMagnification { get; init; } = 1.10f;

	/// <summary>The hip cone with a factor-1 stock (LR-D17) [deg].</summary>
	public float HipConeDegrees { get; init; } = 1.5f;

	public float ReloadFactor(int magazine) =>
		magazine >= 0 && magazine < ReloadFactors.Length ? ReloadFactors[magazine] : 1f;

	public ReceiverPart Receiver(Platform platform, int index)
	{
		ReceiverPart[] list = platform == Platform.Pump ? PumpReceivers : RifleReceivers;
		return platform != Platform.None && index >= 0 && index < list.Length ? list[index] : null;
	}

	public BarrelPart[] Barrels(Platform platform) => platform == Platform.Pump ? PumpBarrels : RifleBarrels;

	public StockPart[] Stocks(Platform platform) => platform == Platform.Pump ? PumpStocks : RifleStocks;

	/// <summary>
	/// The muzzle velocity factor a shot's build byte names (<see cref="ProjectileSpawn.Barrel"/>):
	/// 1 for 0, a shot that is not a build's, and for a platform or barrel this table has not
	/// got; else that barrel's of <paramref name="platform"/>. What every peer flies a build's
	/// round at, from the spawn record alone (docs/LOADOUT_V2.md §6.1).
	/// </summary>
	public float MuzzleVelocityFactor(Platform platform, byte spawnBarrel)
	{
		if (platform == Platform.None || spawnBarrel == 0)
		{
			return 1f;
		}

		BarrelPart[] barrels = Barrels(platform);
		int index = spawnBarrel - 1;
		return index < barrels.Length && float.IsFinite(barrels[index].MuzzleVelocityFactor)
			&& barrels[index].MuzzleVelocityFactor > 0f
			? barrels[index].MuzzleVelocityFactor
			: 1f;
	}

	/// <summary>
	/// The half-angle of the buckshot pattern a shot's build byte names [rad] (LR-D18): the
	/// pump barrel's cone (§4.6) — 0 for 0, a shot that is not a build's, and for any platform
	/// but the pump or a barrel this table has not got. What every peer expands a pattern shot's
	/// nine pellets with, from the spawn record alone (docs/LOADOUT_V2.md §6.1).
	/// </summary>
	public float PatternRadians(Platform platform, byte spawnBarrel)
	{
		if (platform != Platform.Pump || spawnBarrel == 0)
		{
			return 0f;
		}

		BarrelPart[] barrels = Barrels(platform);
		int index = spawnBarrel - 1;
		return index < barrels.Length && float.IsFinite(barrels[index].ConeDegrees) && barrels[index].ConeDegrees > 0f
			? barrels[index].ConeDegrees * (MathF.PI / 180f)
			: 0f;
	}

	/// <summary>
	/// The plan's table (§4.1, <c>docs/loadout-v2/kit_model.py</c> T1–T3), signed off in #111
	/// as LR1's starting values: magazines by receiver (D3), the parts' modifiers (D7), and no
	/// bipod (D4, deferred past LR10). LR10 tunes them. The yaw patterns are LR1's own: the
	/// plan fixes their share of the kick (0.35) and their length (8), not their values.
	/// </summary>
	public static PrimaryParts Plan { get; } = new()
	{
		RifleReceivers = new[]
		{
			new ReceiverPart
			{
				Name = "556", Label = "5.56 mm / .223", TicksBetweenShots = 6, Damage = 20f, Penetration = 1.0f,
				MuzzleVelocity = 340f, KickDegrees = 0.30f, RecoveryDegreesPerSecond = 6f,
				YawPattern = new[] { 0.2f, 0.5f, -0.3f, 0.6f, -0.2f, 0.4f, -0.6f, 0.3f },
				WeightKg = 1.7f, BarrelWeightKg = 0.9f, Capacities = new[] { 30, 60, 200 },
				MagazineWeightsKg = new[] { 0.5f, 1.0f, 3.3f }, ReloadSeconds = 2.2f, AimSeconds = 0f,
			},
			new ReceiverPart
			{
				Name = "300", Label = ".300", TicksBetweenShots = 7, Damage = 26f, Penetration = 1.5f,
				MuzzleVelocity = 260f, KickDegrees = 0.42f, RecoveryDegreesPerSecond = 6f,
				YawPattern = new[] { -0.3f, 0.6f, 0.4f, -0.5f, 0.7f, -0.2f, 0.5f, -0.4f },
				WeightKg = 1.7f, BarrelWeightKg = 0.9f, Capacities = new[] { 30, 60, 200 },
				MagazineWeightsKg = new[] { 0.6f, 1.2f, 3.9f }, ReloadSeconds = 2.2f, AimSeconds = 0f,
			},
			new ReceiverPart
			{
				Name = "308", Label = ".308", TicksBetweenShots = 30, Damage = 60f, Penetration = 3.0f,
				MuzzleVelocity = 400f, KickDegrees = 1.60f, RecoveryDegreesPerSecond = 8f,
				YawPattern = new[] { 0.5f, -0.4f, 0.6f, -0.6f, 0.3f, 0.5f, -0.5f, 0.4f },
				WeightKg = 2.1f, BarrelWeightKg = 1.2f, Capacities = new[] { 10, 20, 50 },
				MagazineWeightsKg = new[] { 0.6f, 1.1f, 2.4f }, ReloadSeconds = 2.4f, AimSeconds = 0.02f,
			},
			new ReceiverPart
			{
				Name = "50", Label = ".50", TicksBetweenShots = 60, Damage = 110f, Penetration = 5.0f,
				MuzzleVelocity = 450f, KickDegrees = 4.50f, RecoveryDegreesPerSecond = 9f,
				YawPattern = new[] { 0.6f, -0.5f, 0.4f, -0.6f, 0.5f, -0.4f, 0.6f, -0.3f },
				WeightKg = 5.2f, BarrelWeightKg = 2.4f, Capacities = new[] { 5, 10, 20 },
				MagazineWeightsKg = new[] { 0.8f, 1.4f, 2.7f }, ReloadSeconds = 3.2f, AimSeconds = 0.12f,
			},
		},
		PumpReceivers = new[]
		{
			new ReceiverPart
			{
				Name = "12ga", Label = "12 ga buckshot", TicksBetweenShots = 45, Damage = 12f, Pellets = 9,
				Penetration = 0f, MuzzleVelocity = 200f, KickDegrees = 3.0f, RecoveryDegreesPerSecond = 7f,
				YawPattern = new[] { 0.4f, -0.4f, 0.5f, -0.5f, 0.3f, -0.3f, 0.4f, -0.4f },
				WeightKg = 1.6f, BarrelWeightKg = 0.8f, Capacities = new[] { 5, 8 },
				MagazineWeightsKg = new[] { 0.38f, 0.61f }, CarrierRounds = 6, CarrierWeightKg = 0.30f,
				ReloadSeconds = 0.45f, AimSeconds = 0f,
			},
			new ReceiverPart
			{
				Name = "hesh", Label = "2-bore HESH", TicksBetweenShots = 90, Damage = 150f, Explosive = true,
				Penetration = 0f, MuzzleVelocity = 150f, KickDegrees = 7.0f, RecoveryDegreesPerSecond = 6f,
				YawPattern = new[] { 0.3f, -0.3f, 0.4f, -0.4f, 0.3f, -0.3f, 0.4f, -0.4f },
				WeightKg = 3.4f, BarrelWeightKg = 1.6f, Capacities = new[] { 1, 2 },
				MagazineWeightsKg = new[] { 0.60f, 1.05f }, CarrierRounds = 2, CarrierWeightKg = 1.00f,
				ReloadSeconds = 1.25f, AimSeconds = 0.08f,
			},
		},
		RifleBarrels = new[]
		{
			new BarrelPart("compact", 0.88f, 0.67f, 1.10f, -0.02f, 0.25f),
			new BarrelPart("standard", 1.00f, 1.00f, 1.00f, 0.00f, 0.10f),
			new BarrelPart("marksman", 1.10f, 1.45f, 0.92f, 0.03f, 0.03f),
		},
		PumpBarrels = new[]
		{
			new BarrelPart("compact", 0.90f, 0.67f, 1.10f, -0.02f, 3.0f),
			new BarrelPart("standard", 1.00f, 1.00f, 1.00f, 0.00f, 2.2f),
			new BarrelPart("long", 1.08f, 1.45f, 0.95f, 0.03f, 1.6f),
		},
		RifleStocks = new[]
		{
			new StockPart("none", 0.0f, 1.60f, -0.03f, 1.30f),
			new StockPart("telescoping", 0.3f, 1.00f, 0.00f, 1.00f),
			new StockPart("standard", 0.6f, 0.85f, 0.02f, 1.10f),
		},
		PumpStocks = new[]
		{
			new StockPart("full", 0.6f, 1.00f, 0.00f, 1.00f),
			new StockPart("pistol grip", 0.2f, 1.80f, -0.06f, 1.40f, raisesSights: false),
		},
		Optics = new[]
		{
			new OpticPart("iron", 0.0f, 1.10f, 0.00f),
			new OpticPart("reflex", 0.2f, 1.25f, 0.00f),
			new OpticPart("medium", 0.5f, 2.50f, 0.06f, sightPicture: true),
			new OpticPart("sniper", 0.6f, 4.00f, 0.14f, scoped: true),
		},
	};
}
