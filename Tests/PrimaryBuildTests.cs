using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Primaries built from parts (docs/LOADOUT_V2.md §4.1, LR-D2–LR-D6, #113): the default
/// build is today's rifle, the plan's build tables hold, every invalid combination is
/// refused and trimmed, and every stat moves one way along each part.
/// </summary>
public class PrimaryBuildTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	private const byte R556 = PrimaryBuild.Receiver556;
	private const byte R300 = PrimaryBuild.Receiver300;
	private const byte R308 = PrimaryBuild.Receiver308;
	private const byte R50 = PrimaryBuild.Receiver50;
	private const byte Compact = PrimaryBuild.BarrelCompact;
	private const byte Standard = PrimaryBuild.BarrelStandard;
	private const byte Marksman = PrimaryBuild.BarrelMarksman;
	private const byte Long = PrimaryBuild.BarrelLong;
	private const byte NoStock = PrimaryBuild.StockNone;
	private const byte Telescoping = PrimaryBuild.StockTelescoping;
	private const byte StandardStock = PrimaryBuild.StockStandard;
	private const byte Full = PrimaryBuild.StockFull;
	private const byte PistolGrip = PrimaryBuild.StockPistolGrip;
	private const byte Iron = PrimaryBuild.OpticIron;
	private const byte Reflex = PrimaryBuild.OpticReflex;
	private const byte Medium = PrimaryBuild.OpticMedium;
	private const byte Sniper = PrimaryBuild.OpticSniper;
	private const byte Mag = PrimaryBuild.MagazineStandard;
	private const byte Extended = PrimaryBuild.MagazineExtended;
	private const byte Drum = PrimaryBuild.MagazineDrum;
	private const byte Short = PrimaryBuild.TubeShort;
	private const byte FullTube = PrimaryBuild.TubeFull;

	private const double Tolerance = 0.005;

	// ---- the default build is today's rifle (LR-D4) ------------------------------

	[Fact]
	public void TheDefaultBuild_IsTheRifleResource_FieldForField()
	{
		Dictionary<string, string> rifle = TrainedUnitResourceTests.Resource("Weapons/rifle/rifle.tres");
		Dictionary<string, string> round = TrainedUnitResourceTests.Resource("Weapons/projectiles/rifle_556.tres");
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Default, Parts);

		Assert.Equal((FireMode)TrainedUnitResourceTests.Int(rifle, "FireMode"), stats.Weapon.Mode);
		Assert.Equal(WeaponStats.TicksPerShot(TrainedUnitResourceTests.Float(rifle, "RoundsPerMinute")),
			stats.Weapon.TicksBetweenShots);
		Assert.Equal(TrainedUnitResourceTests.Int(rifle, "MagazineSize"), stats.Weapon.MagazineSize);
		Assert.Equal(WeaponStats.SecondsToTicks(TrainedUnitResourceTests.Float(rifle, "ReloadSeconds")),
			stats.Weapon.ReloadTicks);
		Assert.Equal(TrainedUnitResourceTests.Float(rifle, "DamageAmount"), stats.Weapon.Damage);
		Assert.Equal(0f, stats.Weapon.SpreadRadians);
		Assert.False(stats.Weapon.IsMelee);

		Assert.Equal(TrainedUnitResourceTests.Float(rifle, "CarryWeightKg"), stats.Carry.WeightKg, Tolerance);
		Assert.Equal(TrainedUnitResourceTests.Int(rifle, "PouchRounds"), stats.Carry.PouchRounds);
		Assert.Equal(TrainedUnitResourceTests.Float(rifle, "PouchWeightKg"), stats.Carry.PouchWeightKg, Tolerance);

		Assert.Equal(TrainedUnitResourceTests.Float(rifle, "AimMagnification"), stats.Aim.Magnification);
		Assert.Equal(WeaponStats.SecondsToTicks(TrainedUnitResourceTests.Float(rifle, "AimSeconds")), stats.Aim.RaiseTicks);
		Assert.False(stats.Aim.IsScoped);

		Assert.Equal(TrainedUnitResourceTests.Float(round, "Damage"), stats.RoundDamage);
		Assert.Equal(TrainedUnitResourceTests.Float(round, "MuzzleVelocity"), stats.MuzzleVelocity, Tolerance);
	}

	[Fact]
	public void TheDefaultBuild_InTheIssuesNumbers()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Default, Parts);
		Assert.Equal(3.60, stats.WeightKg, Tolerance);
		Assert.Equal(6, stats.Weapon.TicksBetweenShots);
		Assert.Equal(30, stats.Capacity);
		Assert.Equal(2.2, stats.ReloadSeconds, Tolerance);
		Assert.Equal(20f, stats.RoundDamage);
		Assert.Equal(1.25f, stats.Magnification);
		Assert.Equal(0.18, stats.AimSeconds, Tolerance);

		// 5.56 at 1.0 leaves every vest against the rifle as it is today (LR-D9).
		Assert.Equal(1.0f, stats.Penetration);
		Assert.Equal("5.56 mm / .223 · standard · telescoping stock · reflex · 30",
			PrimaryBuild.Describe(PrimaryBuild.Default, Parts));
	}

	// ---- the plan's tables (§4.1; kit_model.py T1–T3) -----------------------------

	[Theory]
	// receiver, ticks, rpm, damage, penetration, MV, kick, magazines, receiver kg (T1)
	[InlineData(R556, 6, 600, 20f, 1.0f, 340f, 0.30f, 30, 60, 200, 1.7f)]
	[InlineData(R300, 7, 514, 26f, 1.5f, 260f, 0.42f, 30, 60, 200, 1.7f)]
	[InlineData(R308, 30, 120, 60f, 3.0f, 400f, 1.60f, 10, 20, 50, 2.1f)]
	[InlineData(R50, 60, 60, 110f, 5.0f, 450f, 4.50f, 5, 10, 20, 5.2f)]
	public void RifleReceivers_HoldT1(byte receiver, int ticks, int rpm, float damage, float penetration, float muzzle,
		float kick, int standard, int extended, int drum, float kg)
	{
		ReceiverPart part = Parts.RifleReceivers[receiver];
		Assert.Equal(ticks, part.TicksBetweenShots);
		Assert.Equal(damage, part.Damage);
		Assert.Equal(penetration, part.Penetration);
		Assert.Equal(muzzle, part.MuzzleVelocity);
		Assert.Equal(kick, part.KickDegrees);
		Assert.Equal(new[] { standard, extended, drum }, part.Capacities);
		Assert.Equal(kg, part.WeightKg);

		PrimaryStats stats = PrimaryBuild.Stats(
			PrimaryBuild.Rifle(receiver, Standard, Telescoping, Reflex, Mag), Parts);
		Assert.Equal(rpm, MathF.Round(stats.RoundsPerMinute));
		Assert.Equal(kick, stats.KickDegrees, Tolerance);
		Assert.Equal(muzzle, stats.MuzzleVelocity, Tolerance);
	}

	[Theory]
	// T2: receiver, barrel, stock, optic, magazine → kg, magazine, MV, kick, aim, reload
	[InlineData(R556, Standard, Telescoping, Reflex, Mag, 3.60, 30, 340.0, 0.30, 0.18, 2.20)] // default
	[InlineData(R300, Compact, NoStock, Iron, Mag, 2.90, 30, 228.8, 0.7392, 0.13, 2.20)] // carbine, CQB
	[InlineData(R556, Standard, StandardStock, Reflex, Drum, 6.70, 200, 340.0, 0.255, 0.20, 3.52)] // drum
	[InlineData(R308, Marksman, StandardStock, Sniper, Mag, 5.64, 10, 440.0, 1.2512, 0.39, 2.40)] // marksman
	[InlineData(R308, Standard, Telescoping, Medium, Extended, 5.20, 20, 400.0, 1.60, 0.26, 2.76)] // battle rifle
	[InlineData(R50, Marksman, StandardStock, Sniper, Mag, 10.68, 5, 495.0, 3.519, 0.49, 3.20)] // anti-materiel
	public void RifleBuilds_HoldT2(byte receiver, byte barrel, byte stock, byte optic, byte magazine, double kg,
		int capacity, double muzzle, double kick, double aim, double reload)
	{
		PrimaryBuild build = PrimaryBuild.Rifle(receiver, barrel, stock, optic, magazine);
		Assert.True(PrimaryBuild.IsValid(build, Parts));
		PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
		Assert.Equal(kg, stats.WeightKg, Tolerance);
		Assert.Equal(capacity, stats.Capacity);
		Assert.Equal(muzzle, stats.MuzzleVelocity, Tolerance);
		Assert.Equal(kick, stats.KickDegrees, Tolerance);
		Assert.Equal(aim, stats.AimSeconds, Tolerance);
		Assert.Equal(reload, stats.ReloadSeconds, Tolerance);
		Assert.Equal(WeaponStats.SecondsToTicks((float)reload), stats.Weapon.ReloadTicks);
		Assert.Equal(WeaponStats.SecondsToTicks((float)aim), stats.Aim.RaiseTicks);
	}

	[Theory]
	// T3: receiver, barrel, stock, tube → kg, tube, rpm, MV, kick
	[InlineData(PrimaryBuild.Receiver12Gauge, Compact, PistolGrip, Short, 2.716, 5, 80, 180.0, 5.94)] // breacher
	[InlineData(PrimaryBuild.Receiver12Gauge, Standard, Full, FullTube, 3.61, 8, 80, 200.0, 3.0)] // default pump
	[InlineData(PrimaryBuild.Receiver12Gauge, Long, Full, FullTube, 3.97, 8, 80, 216.0, 2.85)] // long gun
	[InlineData(PrimaryBuild.ReceiverHesh, Standard, Full, FullTube, 6.65, 2, 40, 150.0, 7.0)] // HESH
	[InlineData(PrimaryBuild.ReceiverHesh, Compact, Full, Short, 5.672, 1, 40, 135.0, 7.7)] // HESH, short
	public void PumpBuilds_HoldT3(byte receiver, byte barrel, byte stock, byte tube, double kg, int capacity, int rpm,
		double muzzle, double kick)
	{
		PrimaryBuild build = PrimaryBuild.Pump(receiver, barrel, stock, tube);
		Assert.True(PrimaryBuild.IsValid(build, Parts));
		PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
		Assert.Equal(kg, stats.WeightKg, Tolerance);
		Assert.Equal(capacity, stats.Capacity);
		Assert.Equal(rpm, MathF.Round(stats.RoundsPerMinute));
		Assert.Equal(muzzle, stats.MuzzleVelocity, Tolerance);
		Assert.Equal(kick, stats.KickDegrees, Tolerance);
		Assert.Equal(FireMode.Pump, stats.Weapon.Mode);
		Assert.False(stats.Weapon.SelectFire);
	}

	[Fact]
	public void TheDefaultPump_FiresNinePelletsOfTwelve_AtPenetrationZero()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.DefaultPump, Parts);
		Assert.Equal(9, stats.Pellets);
		Assert.Equal(12f, stats.RoundDamage);
		Assert.Equal(0f, stats.Penetration);
		Assert.False(stats.Explosive);
		Assert.Equal(2.2f, stats.PatternDegrees);

		// A shell is loaded every 0.45 s; a carrier holds six (§4.3).
		Assert.Equal(WeaponStats.SecondsToTicks(0.45f), stats.Weapon.ReloadTicks);
		Assert.Equal(6, stats.Carry.PouchRounds);
		Assert.Equal(0.30f, stats.Carry.PouchWeightKg, Tolerance);
	}

	[Fact]
	public void Hesh_IsOneExplosiveRound_ReloadedAShellEvery125Seconds()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, Standard, Full, FullTube),
			Parts);
		Assert.Equal(1, stats.Pellets);
		Assert.True(stats.Explosive);
		Assert.Equal(150f, stats.RoundDamage);
		Assert.Equal(90, stats.Weapon.TicksBetweenShots);
		Assert.Equal(WeaponStats.SecondsToTicks(1.25f), stats.Weapon.ReloadTicks);
		Assert.Equal(2, stats.Carry.PouchRounds);
	}

	[Theory]
	// A rifle magazine scales its receiver's reload by × 1.00 / 1.15 / 1.60.
	[InlineData(R556, Mag, 2.2)]
	[InlineData(R556, Extended, 2.53)]
	[InlineData(R556, Drum, 3.52)]
	[InlineData(R50, Drum, 5.12)]
	public void TheMagazine_ScalesTheReload(byte receiver, byte magazine, double seconds) =>
		Assert.Equal(seconds, PrimaryBuild.Stats(PrimaryBuild.Rifle(receiver, Standard, Telescoping, Reflex, magazine),
			Parts).ReloadSeconds, Tolerance);

	[Fact]
	public void AimTime_IsAdditiveToTheBase()
	{
		// Carbine: compact −0.02, no stock −0.03, iron 0, on the 0.18 base.
		Assert.Equal(0.13, PrimaryBuild.Stats(PrimaryBuild.Rifle(R300, Compact, NoStock, Iron, Mag), Parts).AimSeconds,
			Tolerance);

		// Every part's addition, summed, is what the build adds to 0.18.
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (build.Platform != Platform.Rifle)
			{
				continue;
			}

			float parts = Parts.RifleReceivers[build.Receiver].AimSeconds + Parts.RifleBarrels[build.Barrel].AimSeconds
				+ Parts.RifleStocks[build.Stock].AimSeconds + Parts.Optics[build.Optic].AimSeconds;
			Assert.Equal(0.18f + parts, PrimaryBuild.Stats(build, Parts).AimSeconds, 5);
		}
	}

	[Fact]
	public void BarrelStockAndKick_ScaleTheReceiversKick_AndTheBarrelTheMuzzleVelocity()
	{
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (!build.HasPrimary)
			{
				continue;
			}

			ReceiverPart receiver = Parts.Receiver(build.Platform, build.Receiver);
			BarrelPart barrel = Parts.Barrels(build.Platform)[build.Barrel];
			StockPart stock = Parts.Stocks(build.Platform)[build.Stock];
			PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
			Assert.Equal(receiver.KickDegrees * stock.KickFactor * barrel.KickFactor, stats.KickDegrees, 5);
			Assert.Equal(receiver.MuzzleVelocity * barrel.MuzzleVelocityFactor, stats.MuzzleVelocity, 3);
			Assert.Equal(stats.KickDegrees * MathF.PI / 180f, stats.Recoil.KickRadians, 6);
		}
	}

	[Fact]
	public void SelectFire_EveryRifleHasASelector_AndStartsInTheBuildsMode()
	{
		PrimaryStats semi = PrimaryBuild.Stats(PrimaryBuild.Rifle(R308, Marksman, StandardStock, Sniper, Mag,
			FireMode.Semi), Parts);
		Assert.True(semi.Weapon.SelectFire);
		Assert.Equal(FireMode.Semi, semi.Weapon.Mode);

		// The .308 fires at the DMR's 120 rpm in either mode (LR-D26).
		Assert.Equal(30, semi.Weapon.TicksBetweenShots);
		Assert.Equal(FireMode.Auto, PrimaryBuild.Stats(PrimaryBuild.Default, Parts).Weapon.Mode);
	}

	[Fact]
	public void Cones_AimedByTheBarrel_HipByTheStock()
	{
		static float Degrees(float radians) => radians * 180f / MathF.PI;

		Assert.Equal(0.25f, Degrees(PrimaryBuild.Stats(PrimaryBuild.Rifle(R556, Compact, Telescoping, Reflex, Mag), Parts)
			.Recoil.AimedConeRadians), 4);
		Assert.Equal(0.10f, Degrees(PrimaryBuild.Stats(PrimaryBuild.Default, Parts).Recoil.AimedConeRadians), 4);
		Assert.Equal(0.03f, Degrees(PrimaryBuild.Stats(PrimaryBuild.Rifle(R556, Marksman, Telescoping, Reflex, Mag), Parts)
			.Recoil.AimedConeRadians), 4);
		Assert.Equal(1.5f, Degrees(PrimaryBuild.Stats(PrimaryBuild.Default, Parts).Recoil.HipConeRadians), 4);
		Assert.Equal(1.95f, Degrees(PrimaryBuild.Stats(PrimaryBuild.Rifle(R556, Standard, NoStock, Reflex, Mag), Parts)
			.Recoil.HipConeRadians), 4);
	}

	[Fact]
	public void APistolGrip_CannotRaiseSights()
	{
		Assert.Equal(1f, PrimaryBuild.Stats(PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, Compact, PistolGrip, Short),
			Parts).Magnification);
		Assert.Equal(1.10f, PrimaryBuild.Stats(PrimaryBuild.DefaultPump, Parts).Magnification);
	}

	// ---- what is refused, and what it is trimmed to --------------------------------

	[Fact]
	public void ACompactPumpBarrel_TakesOnlyTheShortTube()
	{
		PrimaryBuild build = PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, Compact, Full, FullTube);
		Assert.Equal(BuildFault.ShortTubeOnly, PrimaryBuild.Check(build, Parts));
		Assert.False(PrimaryBuild.IsValid(build, Parts));

		PrimaryBuild sane = PrimaryBuild.Sanitize(build, Parts);
		Assert.Equal(Short, sane.Tube);
		Assert.Equal(Compact, sane.Barrel);
		Assert.True(PrimaryBuild.IsValid(sane, Parts));
	}

	[Theory]
	[InlineData(Reflex, 0)]
	[InlineData(0, Extended)]
	[InlineData(Sniper, Drum)]
	public void RifleParts_OnAPump_AreRefused_AndTrimmedOff(byte optic, byte magazine)
	{
		PrimaryBuild build = PrimaryBuild.DefaultPump;
		build.Optic = optic;
		build.Magazine = magazine;
		Assert.Equal(BuildFault.RiflePartOnPump, PrimaryBuild.Check(build, Parts));
		Assert.Equal(PrimaryBuild.DefaultPump, PrimaryBuild.Sanitize(build, Parts));
	}

	[Fact]
	public void ATube_OnARifle_IsRefused_AndTrimmedOff()
	{
		PrimaryBuild build = PrimaryBuild.Default;
		build.Tube = FullTube;
		Assert.Equal(BuildFault.PumpPartOnRifle, PrimaryBuild.Check(build, Parts));
		Assert.Equal(PrimaryBuild.Default, PrimaryBuild.Sanitize(build, Parts));
	}

	[Theory]
	[InlineData(Platform.Rifle, 4, Standard, Telescoping, Reflex, Mag, BuildFault.UnknownReceiver)]
	[InlineData(Platform.Rifle, R556, 3, Telescoping, Reflex, Mag, BuildFault.UnknownBarrel)]
	[InlineData(Platform.Rifle, R556, Standard, 3, Reflex, Mag, BuildFault.UnknownStock)]
	[InlineData(Platform.Rifle, R556, Standard, Telescoping, 4, Mag, BuildFault.UnknownOptic)]
	[InlineData(Platform.Rifle, R556, Standard, Telescoping, Reflex, 3, BuildFault.UnknownMagazine)]
	[InlineData(Platform.Pump, 2, Standard, Full, 0, 0, BuildFault.UnknownReceiver)]
	[InlineData(Platform.Pump, 0, 3, Full, 0, 0, BuildFault.UnknownBarrel)]
	[InlineData(Platform.Pump, 0, Standard, 2, 0, 0, BuildFault.UnknownStock)]
	public void OutOfRangeParts_AreRefused_AndTrimmedToTheDefaults(Platform platform, byte receiver, byte barrel,
		byte stock, byte optic, byte magazine, BuildFault fault)
	{
		var build = new PrimaryBuild
		{
			Platform = platform,
			Receiver = receiver,
			Barrel = barrel,
			Stock = stock,
			Optic = optic,
			Magazine = magazine,
			Tube = platform == Platform.Pump ? FullTube : (byte)0,
			StartMode = platform == Platform.Pump ? FireMode.Pump : FireMode.Auto,
		};
		Assert.Equal(fault, PrimaryBuild.Check(build, Parts));
		Assert.Equal(platform == Platform.Pump ? PrimaryBuild.DefaultPump : PrimaryBuild.Default,
			PrimaryBuild.Sanitize(build, Parts));
	}

	[Fact]
	public void ADrum_OnAReceiverWithoutOne_IsRefused_AndTrimmedToTheStandardMagazine()
	{
		var parts = new PrimaryParts
		{
			RifleReceivers = new[]
			{
				new ReceiverPart { Name = "bolt", TicksBetweenShots = 60, Capacities = new[] { 5, 10, 0 },
					MagazineWeightsKg = new[] { 0.3f, 0.5f, 0f } },
			},
			RifleBarrels = Parts.RifleBarrels,
			RifleStocks = Parts.RifleStocks,
			Optics = Parts.Optics,
		};
		PrimaryBuild build = PrimaryBuild.Rifle(0, Standard, Telescoping, Reflex, Drum);
		Assert.Equal(BuildFault.UnknownMagazine, PrimaryBuild.Check(build, parts));
		Assert.Equal(Mag, PrimaryBuild.Sanitize(build, parts).Magazine);
	}

	[Fact]
	public void TheFireMode_IsSemiOrAutoOnARifle_AndThePumpsOnAPump()
	{
		PrimaryBuild rifle = PrimaryBuild.Default;
		rifle.StartMode = FireMode.Single;
		Assert.Equal(BuildFault.BadFireMode, PrimaryBuild.Check(rifle, Parts));
		Assert.Equal(FireMode.Auto, PrimaryBuild.Sanitize(rifle, Parts).StartMode);

		PrimaryBuild pump = PrimaryBuild.DefaultPump;
		pump.StartMode = FireMode.Auto;
		Assert.Equal(BuildFault.BadFireMode, PrimaryBuild.Check(pump, Parts));
		Assert.Equal(FireMode.Pump, PrimaryBuild.Sanitize(pump, Parts).StartMode);
	}

	[Fact]
	public void NoPrimary_CarriesNoParts()
	{
		Assert.True(PrimaryBuild.IsValid(PrimaryBuild.None, Parts));
		PrimaryBuild build = PrimaryBuild.None;
		build.Optic = Sniper;
		Assert.Equal(BuildFault.PartsWithoutPrimary, PrimaryBuild.Check(build, Parts));
		Assert.Equal(PrimaryBuild.None, PrimaryBuild.Sanitize(build, Parts));
		Assert.True(PrimaryBuild.Stats(PrimaryBuild.None, Parts).IsEmpty);
		Assert.Equal(0f, PrimaryBuild.Stats(PrimaryBuild.None, Parts).WeightKg);
	}

	[Fact]
	public void AnUnknownPlatform_IsRefused_AndBecomesTheDefaultBuild()
	{
		var build = new PrimaryBuild { Platform = (Platform)3 };
		Assert.Equal(BuildFault.UnknownPlatform, PrimaryBuild.Check(build, Parts));
		Assert.Equal(PrimaryBuild.Default, PrimaryBuild.Sanitize(build, Parts));
	}

	[Fact]
	public void HostileBytes_AreAlwaysTrimmedToAValidBuild_AndAValidBuildIsLeftAlone()
	{
		var random = new Random(113);
		var bytes = new byte[8];
		for (int i = 0; i < 20_000; i++)
		{
			random.NextBytes(bytes);
			var build = new PrimaryBuild
			{
				// Mostly the three platforms, so the parts' rules are reached; sometimes not.
				Platform = (Platform)(bytes[0] % 4 == 3 ? bytes[0] : bytes[0] % 3),
				Receiver = Small(bytes[1]),
				Barrel = Small(bytes[2]),
				Stock = Small(bytes[3]),
				Optic = Small(bytes[4]),
				Magazine = Small(bytes[5]),
				Tube = Small(bytes[6]),
				StartMode = (FireMode)(bytes[7] % 8 == 7 ? bytes[7] : bytes[7] % 5),
			};

			PrimaryBuild sane = PrimaryBuild.Sanitize(build, Parts);
			Assert.True(PrimaryBuild.IsValid(sane, Parts), $"{build} → {sane}");
			Assert.Equal(sane, PrimaryBuild.Sanitize(sane, Parts));
			Assert.Equal(PrimaryBuild.IsValid(build, Parts), sane == build);
			_ = PrimaryBuild.Stats(build, Parts);
		}

		static byte Small(byte b) => b % 4 == 3 ? b : (byte)(b % 5);
	}

	[Fact]
	public void EveryValidBuild_IsLeftAlone_AndHasStats()
	{
		int rifles = 0;
		int pumps = 0;
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			Assert.Equal(build, PrimaryBuild.Sanitize(build, Parts));
			PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
			if (build.Platform == Platform.Rifle) { rifles++; }
			if (build.Platform == Platform.Pump) { pumps++; }
			if (build.HasPrimary)
			{
				Assert.True(stats.WeightKg > 0f);
				Assert.True(stats.Capacity > 0);
				Assert.True(stats.Carry.PouchRounds > 0);
				Assert.True(stats.Recoil.Kicks);
			}
		}

		// 4 receivers × 3 barrels × 3 stocks × 4 optics × 3 magazines × 2 modes; and the
		// pump's 2 × 3 × 2 × 2 less the two compact-barrel full tubes.
		Assert.Equal(864, rifles);
		Assert.Equal(20, pumps);
	}

	// ---- each stat moves one way along each part ------------------------------------

	[Fact]
	public void RifleBarrel_CompactToMarksman_IsFasterHeavierSlowerToAimKicksLessAndConesTighter()
	{
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (build.Platform != Platform.Rifle || build.Barrel != Compact)
			{
				continue;
			}

			AssertAlong(build, (b, i) => { b.Barrel = i; return b; }, Parts.RifleBarrels.Length,
				up: new Func<PrimaryStats, float>[] { s => s.MuzzleVelocity, s => s.WeightKg, s => s.AimSeconds },
				down: new Func<PrimaryStats, float>[] { s => s.KickDegrees, s => s.Recoil.AimedConeRadians });
		}
	}

	[Fact]
	public void RifleStock_NoneToStandard_IsHeavierSlowerToAimAndKicksLess()
	{
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (build.Platform != Platform.Rifle || build.Stock != NoStock)
			{
				continue;
			}

			AssertAlong(build, (b, i) => { b.Stock = i; return b; }, Parts.RifleStocks.Length,
				up: new Func<PrimaryStats, float>[] { s => s.WeightKg, s => s.AimSeconds },
				down: new Func<PrimaryStats, float>[] { s => s.KickDegrees });
		}
	}

	[Fact]
	public void Optic_IronToSniper_IsHeavierAndMagnifiesMore_AndNeverQuickerToAim()
	{
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (build.Platform != Platform.Rifle || build.Optic != Iron)
			{
				continue;
			}

			AssertAlong(build, (b, i) => { b.Optic = i; return b; }, Parts.Optics.Length,
				up: new Func<PrimaryStats, float>[] { s => s.WeightKg, s => s.Magnification },
				down: Array.Empty<Func<PrimaryStats, float>>());
			for (byte optic = 1; optic < Parts.Optics.Length; optic++)
			{
				PrimaryBuild before = build;
				before.Optic = (byte)(optic - 1);
				PrimaryBuild after = build;
				after.Optic = optic;
				Assert.True(PrimaryBuild.Stats(after, Parts).AimSeconds >= PrimaryBuild.Stats(before, Parts).AimSeconds);
			}
		}
	}

	[Fact]
	public void Magazine_StandardToDrum_HoldsMoreWeighsMoreAndReloadsSlower()
	{
		foreach (PrimaryBuild build in AllValidBuilds())
		{
			if (build.Platform != Platform.Rifle || build.Magazine != Mag)
			{
				continue;
			}

			AssertAlong(build, (b, i) => { b.Magazine = i; return b; }, 3,
				up: new Func<PrimaryStats, float>[]
				{
					s => s.Capacity, s => s.WeightKg, s => s.ReloadSeconds, s => s.Carry.PouchWeightKg,
				},
				down: Array.Empty<Func<PrimaryStats, float>>());
		}
	}

	[Fact]
	public void PumpBarrel_CompactToLong_IsFasterHeavierSlowerToAimKicksLessAndPatternsTighter()
	{
		foreach (byte receiver in new[] { PrimaryBuild.Receiver12Gauge, PrimaryBuild.ReceiverHesh })
		{
			foreach (byte stock in new[] { Full, PistolGrip })
			{
				// The short tube, which every barrel takes.
				AssertAlong(PrimaryBuild.Pump(receiver, Compact, stock, Short), (b, i) => { b.Barrel = i; return b; },
					Parts.PumpBarrels.Length,
					up: new Func<PrimaryStats, float>[] { s => s.MuzzleVelocity, s => s.WeightKg, s => s.AimSeconds },
					down: new Func<PrimaryStats, float>[] { s => s.KickDegrees, s => s.PatternDegrees });
			}
		}
	}

	[Fact]
	public void PumpTube_ShortToFull_HoldsMoreAndWeighsMore_AndAPistolGripIsLighterQuickerAndKicksMore()
	{
		foreach (byte receiver in new[] { PrimaryBuild.Receiver12Gauge, PrimaryBuild.ReceiverHesh })
		{
			AssertAlong(PrimaryBuild.Pump(receiver, Standard, Full, Short), (b, i) => { b.Tube = i; return b; }, 2,
				up: new Func<PrimaryStats, float>[] { s => s.Capacity, s => s.WeightKg },
				down: Array.Empty<Func<PrimaryStats, float>>());
			AssertAlong(PrimaryBuild.Pump(receiver, Standard, Full, FullTube), (b, i) => { b.Stock = i; return b; }, 2,
				up: new Func<PrimaryStats, float>[] { s => s.KickDegrees, s => s.Recoil.HipConeRadians },
				down: new Func<PrimaryStats, float>[] { s => s.WeightKg, s => s.AimSeconds });
		}
	}

	/// <summary>
	/// Steps one part of <paramref name="start"/> through its <paramref name="count"/> options
	/// in order and asserts each stat in <paramref name="up"/> rises, and each in
	/// <paramref name="down"/> falls, at every step.
	/// </summary>
	private static void AssertAlong(PrimaryBuild start, Func<PrimaryBuild, byte, PrimaryBuild> with, int count,
		Func<PrimaryStats, float>[] up, Func<PrimaryStats, float>[] down)
	{
		PrimaryStats previous = default;
		for (byte i = 0; i < count; i++)
		{
			PrimaryBuild build = with(start, i);
			Assert.True(PrimaryBuild.IsValid(build, Parts), build.ToString());
			PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
			if (i > 0)
			{
				foreach (Func<PrimaryStats, float> stat in up)
				{
					Assert.True(stat(stats) > stat(previous), $"{build}: {stat(previous)} → {stat(stats)}");
				}

				foreach (Func<PrimaryStats, float> stat in down)
				{
					Assert.True(stat(stats) < stat(previous), $"{build}: {stat(previous)} → {stat(stats)}");
				}
			}

			previous = stats;
		}
	}

	/// <summary>Every build <see cref="PrimaryBuild.IsValid"/> accepts against the plan's parts, no primary first.</summary>
	internal static IEnumerable<PrimaryBuild> AllValidBuilds()
	{
		yield return PrimaryBuild.None;
		for (byte r = 0; r < Parts.RifleReceivers.Length; r++)
		for (byte b = 0; b < Parts.RifleBarrels.Length; b++)
		for (byte s = 0; s < Parts.RifleStocks.Length; s++)
		for (byte o = 0; o < Parts.Optics.Length; o++)
		for (byte m = 0; m < 3; m++)
		{
			yield return PrimaryBuild.Rifle(r, b, s, o, m, FireMode.Semi);
			yield return PrimaryBuild.Rifle(r, b, s, o, m, FireMode.Auto);
		}

		for (byte r = 0; r < Parts.PumpReceivers.Length; r++)
		for (byte b = 0; b < Parts.PumpBarrels.Length; b++)
		for (byte s = 0; s < Parts.PumpStocks.Length; s++)
		for (byte t = 0; t < 2; t++)
		{
			PrimaryBuild pump = PrimaryBuild.Pump(r, b, s, t);
			if (PrimaryBuild.IsValid(pump, Parts))
			{
				yield return pump;
			}
		}
	}
}
