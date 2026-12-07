using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The primaries as catalog resources (docs/LOADOUT_V2.md §4.1, §4.6, LR-D3, LR2 #119): each
/// receiver is a weapon whose file carries the plan's numbers and whose own numbers are its
/// reference build's; <c>Weapons/primary/parts.tres</c> is the plan's parts table; the new
/// rounds carry their penetration, and the units' rounds are untouched. Read from the files,
/// as the catalog reads them, so a value changed in one place and not the other fails here.
/// </summary>
public class PrimaryCatalogTests
{
	private static readonly PrimaryParts Plan = PrimaryParts.Plan;

	private const float Tolerance = 1e-5f;

	/// <summary>The receivers by build order, as <c>WeaponCatalog.RifleReceivers</c> and <c>PumpReceivers</c> name them.</summary>
	private static readonly string[] RifleFiles =
	{
		"Weapons/rifle/rifle.tres", "Weapons/rifle_300/rifle_300.tres", "Weapons/rifle_308/rifle_308.tres",
		"Weapons/rifle_50/rifle_50.tres",
	};

	private static readonly string[] PumpFiles = { "Weapons/pump_12ga/pump_12ga.tres", "Weapons/pump_hesh/pump_hesh.tres" };

	// ---- the catalog's ids -------------------------------------------------------

	[Fact]
	public void TheReceivers_AreAppendedAsIds21To25_AfterTheRifle()
	{
		Assert.Equal("res://Weapons/rifle/rifle.tres", TrainedUnitResourceTests.WeaponPath(3));
		for (int i = 1; i < RifleFiles.Length; i++)
		{
			Assert.Equal("res://" + RifleFiles[i], TrainedUnitResourceTests.WeaponPath(20 + i));
		}

		Assert.Equal("res://" + PumpFiles[0], TrainedUnitResourceTests.WeaponPath(24));
		Assert.Equal("res://" + PumpFiles[1], TrainedUnitResourceTests.WeaponPath(25));

		string catalog = File.ReadAllText(TrainedUnitResourceTests.Repo("Scripts/Core/WeaponCatalog.cs"));
		Assert.Contains("public const byte Rifle300 = 21;", catalog);
		Assert.Contains("public const byte Rifle308 = 22;", catalog);
		Assert.Contains("public const byte Rifle50 = 23;", catalog);
		Assert.Contains("public const byte Pump12Gauge = 24;", catalog);
		Assert.Contains("public const byte PumpHesh = 25;", catalog);
		Assert.Contains("RifleReceivers = { Rifle, Rifle300, Rifle308, Rifle50 };", catalog);
		Assert.Contains("PumpReceivers = { Pump12Gauge, PumpHesh };", catalog);

		// LR2: the DMR and the launcher keep their ids and leave the panel.
		Assert.Equal("res://Weapons/dmr/dmr.tres", TrainedUnitResourceTests.WeaponPath(2));
		Assert.Equal("res://Weapons/launcher/launcher.tres", TrainedUnitResourceTests.WeaponPath(4));
		Assert.Contains("PanelPrimaries = { None, Rifle };", catalog);
	}

	// ---- receivers ---------------------------------------------------------------

	public static IEnumerable<object[]> Receivers()
	{
		for (int i = 0; i < RifleFiles.Length; i++)
		{
			yield return new object[] { RifleFiles[i], (int)Platform.Rifle, i };
		}

		for (int i = 0; i < PumpFiles.Length; i++)
		{
			yield return new object[] { PumpFiles[i], (int)Platform.Pump, i };
		}
	}

	[Theory]
	[MemberData(nameof(Receivers))]
	public void EachReceiverFile_CarriesThePlansReceiver(string file, int platform, int index)
	{
		ReceiverPart plan = Plan.Receiver((Platform)platform, index);
		ReceiverPart read = ReadReceiver(file);

		Assert.Equal(plan.Name, read.Name);
		Assert.Equal(plan.Label, read.Label);
		Assert.Equal(plan.TicksBetweenShots, read.TicksBetweenShots);
		Assert.Equal(plan.Damage, read.Damage);
		Assert.Equal(plan.Pellets, read.Pellets);
		Assert.Equal(plan.Penetration, read.Penetration);
		Assert.Equal(plan.Explosive, read.Explosive);
		Assert.Equal(plan.MuzzleVelocity, read.MuzzleVelocity);
		Assert.Equal(plan.KickDegrees, read.KickDegrees, Tolerance);
		Assert.Equal(plan.RecoveryDegreesPerSecond, read.RecoveryDegreesPerSecond, Tolerance);
		Assert.Equal(plan.YawPattern, read.YawPattern);
		Assert.Equal(plan.WeightKg, read.WeightKg, Tolerance);
		Assert.Equal(plan.BarrelWeightKg, read.BarrelWeightKg, Tolerance);
		Assert.Equal(plan.Capacities, read.Capacities);
		Assert.Equal(plan.MagazineWeightsKg, read.MagazineWeightsKg);
		Assert.Equal(plan.CarrierRounds, read.CarrierRounds);
		Assert.Equal(plan.CarrierWeightKg, read.CarrierWeightKg, Tolerance);
		Assert.Equal(plan.ReloadSeconds, read.ReloadSeconds, Tolerance);
		Assert.Equal(plan.AimSeconds, read.AimSeconds, Tolerance);
	}

	/// <summary>
	/// A receiver's own numbers are its reference build's (<c>WeaponCatalog.ReferenceBuild</c>):
	/// standard barrel, telescoping stock, reflex, standard magazine for a rifle; standard
	/// barrel, full stock, full tube for a pump. What the catalog checks at every load, and for
	/// the 5.56 the issue's "the default build's stats from the catalog equal <c>rifle.tres</c>".
	/// </summary>
	[Theory]
	[MemberData(nameof(Receivers))]
	public void EachReceiversOwnNumbers_AreItsReferenceBuilds(string file, int platform, int index)
	{
		Dictionary<string, string> weapon = TrainedUnitResourceTests.Resource(file);
		var mode = (FireMode)TrainedUnitResourceTests.Int(weapon, "FireMode");
		PrimaryBuild build = (Platform)platform == Platform.Rifle
			? PrimaryBuild.Rifle((byte)index, PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping,
				PrimaryBuild.OpticReflex, PrimaryBuild.MagazineStandard, mode == FireMode.Semi ? FireMode.Semi : FireMode.Auto)
			: PrimaryBuild.Pump((byte)index, PrimaryBuild.BarrelStandard, PrimaryBuild.StockFull, PrimaryBuild.TubeFull);
		PrimaryStats stats = PrimaryBuild.Stats(build, Plan);

		Assert.Equal(stats.Weapon.Mode, mode);
		Assert.Equal(stats.Weapon.TicksBetweenShots,
			WeaponStats.TicksPerShot(TrainedUnitResourceTests.Float(weapon, "RoundsPerMinute")));
		Assert.Equal(stats.Weapon.MagazineSize, TrainedUnitResourceTests.Int(weapon, "MagazineSize"));
		Assert.Equal(stats.Weapon.ReloadTicks,
			WeaponStats.SecondsToTicks(TrainedUnitResourceTests.Float(weapon, "ReloadSeconds")));
		Assert.Equal(stats.Aim.Magnification, TrainedUnitResourceTests.Float(weapon, "AimMagnification"), Tolerance);
		Assert.Equal(stats.Aim.RaiseTicks, WeaponStats.SecondsToTicks(TrainedUnitResourceTests.Float(weapon, "AimSeconds")));
		Assert.Equal(stats.Aim.IsScoped, weapon.TryGetValue("Scoped", out string scoped) && scoped == "true");
		Assert.Equal(stats.Carry.WeightKg, TrainedUnitResourceTests.Float(weapon, "CarryWeightKg"), 0.005);
		Assert.Equal(stats.Carry.PouchRounds, TrainedUnitResourceTests.Int(weapon, "PouchRounds"));
		Assert.Equal(stats.Carry.PouchWeightKg, TrainedUnitResourceTests.Float(weapon, "PouchWeightKg"), 0.005);
		Assert.Equal(stats.MuzzleVelocity, TrainedUnitResourceTests.Float(RoundOf(file), "MuzzleVelocity"), Tolerance);
		Assert.Equal("2", weapon["Slot"]);
	}

	[Fact]
	public void TheDefaultBuild_IsTheRifles_ReferenceBuild()
	{
		Assert.Equal(PrimaryBuild.Default,
			PrimaryBuild.Rifle(0, PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping, PrimaryBuild.OpticReflex,
				PrimaryBuild.MagazineStandard, (FireMode)TrainedUnitResourceTests.Int(
					TrainedUnitResourceTests.Resource(RifleFiles[0]), "FireMode")));
	}

	// ---- the parts table ---------------------------------------------------------

	[Fact]
	public void ThePartsResource_IsThePlansTable()
	{
		TresFile parts = TresFile.Read("Weapons/primary/parts.tres");
		Dictionary<string, string> table = parts.Resource;

		AssertBarrels(Plan.RifleBarrels, parts.List("RifleBarrels"));
		AssertBarrels(Plan.PumpBarrels, parts.List("PumpBarrels"));
		AssertStocks(Plan.RifleStocks, parts.List("RifleStocks"));
		AssertStocks(Plan.PumpStocks, parts.List("PumpStocks"));

		List<Dictionary<string, string>> optics = parts.List("Optics");
		Assert.Equal(Plan.Optics.Length, optics.Count);
		for (int i = 0; i < optics.Count; i++)
		{
			Assert.Equal(Plan.Optics[i].Name, Text(optics[i], "Name"));
			Assert.Equal(Plan.Optics[i].WeightKg, Number(optics[i], "WeightKg", 0f), Tolerance);
			Assert.Equal(Plan.Optics[i].Magnification, Number(optics[i], "Magnification", 1f), Tolerance);
			Assert.Equal(Plan.Optics[i].AimSeconds, Number(optics[i], "AimSeconds", 0f), Tolerance);
			Assert.Equal(Plan.Optics[i].Scoped, Flag(optics[i], "Scoped", false));
			Assert.Equal(Plan.Optics[i].SightPicture, Flag(optics[i], "SightPicture", false));
		}

		Assert.Equal(Plan.MagazineNames, Strings(table["MagazineNames"]));
		Assert.Equal(Plan.TubeNames, Strings(table["TubeNames"]));
		Assert.Equal(Plan.ReloadFactors, Floats(table["ReloadFactors"]));
		Assert.Equal(Plan.BaseAimSeconds, Number(table, "BaseAimSeconds", float.NaN), Tolerance);
		Assert.Equal(Plan.PumpAimSeconds, Number(table, "PumpAimSeconds", float.NaN), Tolerance);
		Assert.Equal(Plan.PumpMagnification, Number(table, "PumpMagnification", float.NaN), Tolerance);
		Assert.Equal(Plan.HipConeDegrees, Number(table, "HipConeDegrees", float.NaN), Tolerance);
	}

	/// <summary>
	/// The plan's build tables (§4.1, T1–T3) from the files rather than from <see cref="PrimaryParts.Plan"/>:
	/// what the catalog will compute at load.
	/// </summary>
	[Fact]
	public void TheBuildTables_FromTheFiles()
	{
		PrimaryParts files = FromFiles();
		Assert.Equal(3.60, PrimaryBuild.Stats(PrimaryBuild.Default, files).WeightKg, 0.005);
		Assert.Equal(5.64, PrimaryBuild.Stats(PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelMarksman,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper, PrimaryBuild.MagazineStandard), files).WeightKg, 0.005);
		Assert.Equal(10.68, PrimaryBuild.Stats(PrimaryBuild.Rifle(PrimaryBuild.Receiver50, PrimaryBuild.BarrelMarksman,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper, PrimaryBuild.MagazineStandard), files).WeightKg, 0.005);
		Assert.Equal(6.70, PrimaryBuild.Stats(PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum), files).WeightKg, 0.005);
		Assert.Equal(2.72, PrimaryBuild.Stats(PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact,
			PrimaryBuild.StockPistolGrip, PrimaryBuild.TubeShort), files).WeightKg, 0.005);
		Assert.Equal(6.65, PrimaryBuild.Stats(PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockFull, PrimaryBuild.TubeFull), files).WeightKg, 0.005);
		// The default kit in the light layer (docs/ARMOUR_LAYERS.md §2): 9.8 kg of equipment and 4.4 of armour.
		Assert.Equal(14.2, Loadout.ReferenceKg(files), 0.005);
		Assert.Equal(9.8, Loadout.ReferenceEquipmentKg(files), 0.005);
	}

	// ---- projectiles -------------------------------------------------------------

	[Theory]
	[InlineData("rifle_300", 1.5f, 26f, 260f)]
	[InlineData("rifle_308", 3.0f, 60f, 400f)]
	[InlineData("rifle_50", 5.0f, 110f, 450f)]
	[InlineData("buckshot_12", 0.0f, 12f, 200f)]
	[InlineData("hesh_2bore", 0.0f, 150f, 150f)]
	public void TheNewRounds_CarryTheirPenetration(string round, float penetration, float damage, float muzzleVelocity)
	{
		Dictionary<string, string> file = TrainedUnitResourceTests.Resource($"Weapons/projectiles/{round}.tres");
		Assert.Equal($"&\"{round}\"", file["Name"]);
		Assert.Equal(penetration, TrainedUnitResourceTests.Float(file, "Penetration"));
		Assert.Equal(damage, TrainedUnitResourceTests.Float(file, "Damage"));
		Assert.Equal(muzzleVelocity, TrainedUnitResourceTests.Float(file, "MuzzleVelocity"));
	}

	[Fact]
	public void The308Round_HasTheDmrRoundsBallistics()
	{
		Dictionary<string, string> dmr = TrainedUnitResourceTests.Resource("Weapons/projectiles/dmr_762.tres");
		Dictionary<string, string> rifle = TrainedUnitResourceTests.Resource("Weapons/projectiles/rifle_308.tres");
		foreach (string key in new[] { "MassGrams", "RadiusMillimeters", "DragCoefficient", "MuzzleVelocity", "LifetimeSeconds", "Damage" })
		{
			Assert.Equal(dmr[key], rifle[key]);
		}
	}

	[Fact]
	public void TheHeshRound_Is150Direct_And80Over3m()
	{
		Dictionary<string, string> hesh = TrainedUnitResourceTests.Resource("Weapons/projectiles/hesh_2bore.tres");
		Assert.Equal(150f, TrainedUnitResourceTests.Float(hesh, "Damage"));
		Assert.Equal(3f, TrainedUnitResourceTests.Float(hesh, "ExplosionRadiusMeters"));
		Assert.Equal(80f, TrainedUnitResourceTests.Float(hesh, "ExplosionDamage"));
		Assert.Equal("2", hesh["Explosion"]);
	}

	/// <summary>
	/// The units' rounds meet armour as they did (D29 (a), §4.6): every round that existed
	/// before builds names no penetration and so takes the default, 1.0. The LMG fires
	/// <c>rifle_556</c> and the unit marksman <c>dmr_762</c>; neither file changed.
	/// </summary>
	[Fact]
	public void EveryOlderRound_NamesNoPenetration_AndSoMeetsArmourAsBefore()
	{
		string[] builds = { "rifle_300.tres", "rifle_308.tres", "rifle_50.tres", "buckshot_12.tres", "hesh_2bore.tres" };
		string folder = Path.GetDirectoryName(TrainedUnitResourceTests.Repo("Weapons/projectiles/rifle_556.tres"));
		foreach (string path in Directory.GetFiles(folder, "*.tres"))
		{
			if (!builds.Contains(Path.GetFileName(path)))
			{
				Assert.DoesNotContain("Penetration", File.ReadAllText(path));
			}
		}

		Assert.Equal("res://Weapons/projectiles/rifle_556.tres", ProjectileOf("Weapons/lmg/lmg.tres"));
		Assert.Equal("res://Weapons/projectiles/dmr_762.tres", ProjectileOf("Weapons/marksman/marksman.tres"));
		Assert.Equal(1f, ProjectileStats.DefaultPenetration);
	}

	[Fact]
	public void ARoundsPenetration_DefaultsTo1_AndIsNeverNegative()
	{
		var physics = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		Assert.Equal(1f, new ProjectileStats(physics, 340f, 20f).Penetration);
		Assert.Equal(3f, new ProjectileStats(physics, 400f, 60f, penetration: 3f).Penetration);
		Assert.Equal(0f, new ProjectileStats(physics, 400f, 60f, penetration: -2f).Penetration);
		Assert.Equal(1f, new ProjectileStats(physics, 400f, 60f, penetration: float.NaN).Penetration);
	}

	// ---- reading the files -------------------------------------------------------

	/// <summary>The parts table built from the files alone, as the catalog builds it.</summary>
	internal static PrimaryParts FromFiles()
	{
		TresFile parts = TresFile.Read("Weapons/primary/parts.tres");
		return new PrimaryParts
		{
			RifleReceivers = RifleFiles.Select(ReadReceiver).ToArray(),
			PumpReceivers = PumpFiles.Select(ReadReceiver).ToArray(),
			RifleBarrels = parts.List("RifleBarrels").Select(Barrel).ToArray(),
			PumpBarrels = parts.List("PumpBarrels").Select(Barrel).ToArray(),
			RifleStocks = parts.List("RifleStocks").Select(Stock).ToArray(),
			PumpStocks = parts.List("PumpStocks").Select(Stock).ToArray(),
			Optics = parts.List("Optics").Select(o => new OpticPart(Text(o, "Name"), Number(o, "WeightKg", 0f),
				Number(o, "Magnification", 1f), Number(o, "AimSeconds", 0f), Flag(o, "Scoped", false),
				Flag(o, "SightPicture", false))).ToArray(),
			MagazineNames = Strings(parts.Resource["MagazineNames"]),
			TubeNames = Strings(parts.Resource["TubeNames"]),
			ReloadFactors = Floats(parts.Resource["ReloadFactors"]),
			BaseAimSeconds = Number(parts.Resource, "BaseAimSeconds", float.NaN),
			PumpAimSeconds = Number(parts.Resource, "PumpAimSeconds", float.NaN),
			PumpMagnification = Number(parts.Resource, "PumpMagnification", float.NaN),
			HipConeDegrees = Number(parts.Resource, "HipConeDegrees", float.NaN),
		};
	}

	/// <summary>A receiver as <c>WeaponDefinition.ToReceiverPart</c> reads one: its own fields and its round's.</summary>
	private static ReceiverPart ReadReceiver(string file)
	{
		Dictionary<string, string> weapon = TrainedUnitResourceTests.Resource(file);
		Dictionary<string, string> round = TrainedUnitResourceTests.Resource(RoundOf(file)["__path"]);
		bool explosive = Number(round, "ExplosionRadiusMeters", 0f) > 0f && Number(round, "ExplosionDamage", 0f) != 0f;
		return new ReceiverPart
		{
			Name = Text(weapon, "ReceiverName"),
			Label = Text(weapon, "ReceiverLabel"),
			TicksBetweenShots = WeaponStats.TicksPerShot(TrainedUnitResourceTests.Float(weapon, "RoundsPerMinute")),
			Damage = TrainedUnitResourceTests.Float(round, "Damage"),
			Pellets = (int)Number(weapon, "Pellets", 1f),
			Penetration = explosive ? 0f : Number(round, "Penetration", ProjectileStats.DefaultPenetration),
			Explosive = explosive,
			MuzzleVelocity = TrainedUnitResourceTests.Float(round, "MuzzleVelocity"),
			KickDegrees = Number(weapon, "KickDegrees", 0f),
			RecoveryDegreesPerSecond = Number(weapon, "KickRecoveryDegreesPerSecond", 0f),
			YawPattern = Floats(weapon["KickYawPattern"]),
			WeightKg = Number(weapon, "ReceiverWeightKg", 0f),
			BarrelWeightKg = Number(weapon, "BarrelWeightKg", 0f),
			Capacities = Floats(weapon["Capacities"]).Select(c => (int)c).ToArray(),
			MagazineWeightsKg = Floats(weapon["CapacityWeightsKg"]),
			CarrierRounds = (int)Number(weapon, "CarrierRounds", 0f),
			CarrierWeightKg = Number(weapon, "CarrierWeightKg", 0f),
			ReloadSeconds = TrainedUnitResourceTests.Float(weapon, "ReloadSeconds"),
			AimSeconds = Number(weapon, "ReceiverAimSeconds", 0f),
		};
	}

	/// <summary>The round a weapon file names, with its repository path under <c>__path</c>.</summary>
	private static Dictionary<string, string> RoundOf(string weaponFile)
	{
		string path = ProjectileOf(weaponFile)["res://".Length..];
		Dictionary<string, string> round = TrainedUnitResourceTests.Resource(path);
		round["__path"] = path;
		return round;
	}

	private static string ProjectileOf(string weaponFile)
	{
		System.Text.RegularExpressions.Match match = Regex.Match(File.ReadAllText(TrainedUnitResourceTests.Repo(weaponFile)),
			"ext_resource type=\"Resource\" path=\"(res://Weapons/projectiles/[^\"]+)\"");
		Assert.True(match.Success, $"{weaponFile} names no round");
		return match.Groups[1].Value;
	}

	private static BarrelPart Barrel(Dictionary<string, string> b) => new(Text(b, "Name"),
		Number(b, "MuzzleVelocityFactor", 1f), Number(b, "WeightFactor", 1f), Number(b, "KickFactor", 1f),
		Number(b, "AimSeconds", 0f), Number(b, "ConeDegrees", 0f));

	private static StockPart Stock(Dictionary<string, string> s) => new(Text(s, "Name"), Number(s, "WeightKg", 0f),
		Number(s, "KickFactor", 1f), Number(s, "AimSeconds", 0f), Number(s, "HipConeFactor", 1f),
		Flag(s, "RaisesSights", true));

	private static void AssertBarrels(BarrelPart[] plan, List<Dictionary<string, string>> read)
	{
		Assert.Equal(plan.Length, read.Count);
		for (int i = 0; i < plan.Length; i++)
		{
			BarrelPart b = Barrel(read[i]);
			Assert.Equal(plan[i].Name, b.Name);
			Assert.Equal(plan[i].MuzzleVelocityFactor, b.MuzzleVelocityFactor, Tolerance);
			Assert.Equal(plan[i].WeightFactor, b.WeightFactor, Tolerance);
			Assert.Equal(plan[i].KickFactor, b.KickFactor, Tolerance);
			Assert.Equal(plan[i].AimSeconds, b.AimSeconds, Tolerance);
			Assert.Equal(plan[i].ConeDegrees, b.ConeDegrees, Tolerance);
		}
	}

	private static void AssertStocks(StockPart[] plan, List<Dictionary<string, string>> read)
	{
		Assert.Equal(plan.Length, read.Count);
		for (int i = 0; i < plan.Length; i++)
		{
			StockPart s = Stock(read[i]);
			Assert.Equal(plan[i].Name, s.Name);
			Assert.Equal(plan[i].WeightKg, s.WeightKg, Tolerance);
			Assert.Equal(plan[i].KickFactor, s.KickFactor, Tolerance);
			Assert.Equal(plan[i].AimSeconds, s.AimSeconds, Tolerance);
			Assert.Equal(plan[i].HipConeFactor, s.HipConeFactor, Tolerance);
			Assert.Equal(plan[i].RaisesSights, s.RaisesSights);
		}
	}

	private static string Text(Dictionary<string, string> values, string key)
	{
		string raw = values[key];
		return raw.StartsWith("&\"", StringComparison.Ordinal) ? raw[2..^1] : raw.Trim('"');
	}

	private static float Number(Dictionary<string, string> values, string key, float fallback) =>
		values.TryGetValue(key, out string raw) ? float.Parse(raw, CultureInfo.InvariantCulture) : fallback;

	private static bool Flag(Dictionary<string, string> values, string key, bool fallback) =>
		values.TryGetValue(key, out string raw) ? raw == "true" : fallback;

	/// <summary>The numbers inside <c>PackedFloat32Array(…)</c> or <c>PackedInt32Array(…)</c>.</summary>
	private static float[] Floats(string packed) => Inside(packed).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();

	private static string[] Strings(string packed) => Inside(packed).Select(v => v.Trim('"')).ToArray();

	private static IEnumerable<string> Inside(string packed)
	{
		int open = packed.IndexOf('(');
		string body = packed[(open + 1)..packed.LastIndexOf(')')];
		return body.Length == 0 ? Array.Empty<string>() : body.Split(',').Select(v => v.Trim());
	}

	/// <summary>A <c>.tres</c> with sub-resources: each section's <c>key = value</c> lines, by id.</summary>
	private sealed class TresFile
	{
		private readonly Dictionary<string, Dictionary<string, string>> _subResources = new();

		public Dictionary<string, string> Resource { get; } = new();

		public static TresFile Read(string path)
		{
			var file = new TresFile();
			Dictionary<string, string> section = null;
			foreach (string line in File.ReadAllLines(TrainedUnitResourceTests.Repo(path)))
			{
				if (line.StartsWith('['))
				{
					System.Text.RegularExpressions.Match sub = Regex.Match(line, "^\\[sub_resource [^\\]]*id=\"([^\"]+)\"");
					section = line == "[resource]" ? file.Resource
						: sub.Success ? file._subResources[sub.Groups[1].Value] = new Dictionary<string, string>()
						: null;
					continue;
				}

				int equals = line.IndexOf(" = ", StringComparison.Ordinal);
				if (section != null && equals > 0)
				{
					section[line[..equals]] = line[(equals + 3)..];
				}
			}

			return file;
		}

		/// <summary>The sub-resources a typed array in <c>[resource]</c> names, in order.</summary>
		public List<Dictionary<string, string>> List(string key) =>
			Regex.Matches(Resource[key], "SubResource\\(\"([^\"]+)\"\\)")
				.Select(m => _subResources[m.Groups[1].Value])
				.ToList();
	}
}
