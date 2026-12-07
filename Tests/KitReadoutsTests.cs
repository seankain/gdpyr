using System.Collections.Generic;
using System.Globalization;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The figures the loadout screen and the HUD print (docs/LOADOUT_V2.md §7, #127, #129, #131),
/// pinned against the issues' "done when" numbers and §4's tables: the Kit tab's mockup kit,
/// the battle rifle on the bench, the drop curve from the round's own file, the 12 ga pattern,
/// the torso hits-to-kill table, the HUD's armour thresholds and rig strip.
/// </summary>
public class KitReadoutsTests
{
	private static readonly EditorCatalog Catalog = EditorCatalog.Plan();
	private static PrimaryParts Parts => Catalog.Parts;

	/// <summary>
	/// The Kit tab mockup's kit (#127): the rifleman preset. It wears the medium layer in place of
	/// the mockup's pieces (docs/ARMOUR_LAYERS.md §5) — the same helmet, vest, collar and groin
	/// plate, and the thigh guards besides.
	/// </summary>
	private static LoadoutSelection Rifleman => LoadoutStore.Seed(0).Kit;

	private static PrimaryBuild BattleRifle => PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelStandard,
		PrimaryBuild.StockTelescoping, PrimaryBuild.OpticMedium, PrimaryBuild.MagazineExtended, FireMode.Semi);

	private static ProjectileParams Round(string name)
	{
		Dictionary<string, string> file = TrainedUnitResourceTests.Resource($"Weapons/projectiles/{name}.tres");
		float Value(string key) => float.Parse(file[key], CultureInfo.InvariantCulture);
		return ProjectileParams.FromGramsAndMillimeters(Value("MassGrams"), Value("RadiusMillimeters"),
			Value("DragCoefficient"));
	}

	// ---- the Kit tab (#127) -----------------------------------------------------------------

	/// <summary>
	/// The mockup's 17.7 kg, 87 %, 4.4 and 7.0 m/s, with the medium layer's thigh guards (2.4 kg)
	/// on: 20.1 kg, 88 % of the 14.2 kg default kit's pace, a 4.4 m/s walk, and a 7.1 m/s sprint —
	/// the medium layer's sprint factor is 1, so the sprint is the weight line's alone. Its
	/// stamina lasts 10.4 s: 96 a tick, the medium layer's drain at 8.9 kg of equipment.
	/// </summary>
	[Fact]
	public void TheMockupsKit_InTheMediumLayer_Reads20Point1Kg_88Percent_4Point4And7Point1()
	{
		var editor = new LoadoutEditor(Catalog);
		editor.Open(EditorMode.TakeNow, Rifleman);
		KitReadout r = editor.Readout;

		Assert.Equal(BodyArmourTier.Medium, ArmourLayers.LayerOf(Rifleman));
		Assert.Equal("20.1", KitReadouts.Fixed(r.WeightKg, 1));
		Assert.Equal("88", KitReadouts.Percent(r.SpeedScale));
		Assert.Equal("4.4", KitReadouts.Fixed(r.WalkSpeed, 1));
		Assert.Equal("7.1", KitReadouts.Fixed(r.SprintSpeed, 1));
		Assert.True(r.CanSlide);
		Assert.Equal(96, r.Mobility.StaminaDrain);
		Assert.Equal("10.4", KitReadouts.Fixed(r.SprintSeconds, 1));
		Assert.Equal(30, r.PrimaryLoaded);
		Assert.Equal(120, r.PrimaryReserve);
		Assert.Equal(24, r.PistolReserve);
		Assert.Equal(2, r.Grenades);
	}

	[Fact]
	public void TheMockupsKit_StacksWeapons5Point6_Ammunition3Point3_Armour11Point2()
	{
		LoadParts load = KitReadouts.Breakdown(Rifleman, Parts);
		Assert.Equal("5.6", KitReadouts.Fixed(load.WeaponsKg, 1));
		Assert.Equal("3.3", KitReadouts.Fixed(load.AmmunitionKg, 1));
		Assert.Equal("11.2", KitReadouts.Fixed(load.ArmourKg, 1));
		Assert.Equal(ArmourLayers.WeightKg(BodyArmourTier.Medium), load.ArmourKg, 4);
		Assert.Equal(Loadout.WeightKg(Rifleman, Parts), load.TotalKg, 4);
	}

	/// <summary>
	/// The default kit wears the light layer (docs/ARMOUR_LAYERS.md §2): its 4.4 kg puts the
	/// reference at 14.2 kg, and the floor, fifteen kilograms on at 2 % a kilogram, at 29.2.
	/// </summary>
	[Fact]
	public void TheLoadBar_MarksTheDefaultKitAndTheSpeedFloor()
	{
		float reference = KitReadouts.DefaultKitKg(Parts);
		Assert.Equal("14.2", KitReadouts.Fixed(reference, 1));
		Assert.Equal("29.2", KitReadouts.Fixed(KitReadouts.FloorKg(reference), 1));
		Assert.Equal(Loadout.MinSpeedScale, Loadout.SpeedScale(KitReadouts.FloorKg(reference), reference), 4);
	}

	/// <summary>
	/// The mockup's 6.7 / 5.2 / 2.1 / 1.0 were drawn over the plan's assumed spread with the
	/// head × 2.5; LR0 measured the spread and re-solved the head to × 2.15 (§11.1), and the
	/// screen reads the rule the server applies. In the medium layer the kit covers the head,
	/// neck, torso, groin and legs — 84 % of the measured hits, the thighs being the most hit
	/// region of all — and the rows are 6.80, 4.96, 1.93 and 1.00.
	/// </summary>
	[Fact]
	public void TheMockupsKit_HitsToKill_InTheMediumLayer()
	{
		var editor = new LoadoutEditor(Catalog);
		editor.Open(EditorMode.TakeNow, Rifleman);
		KitReadout r = editor.Readout;

		Assert.Equal(new[] { "5.56 mm / .223", ".300", ".308", ".50" },
			System.Array.ConvertAll(Catalog.Rounds, round => round.Name));
		Assert.Equal("6.8", KitReadouts.Fixed((float)r.HitsToKill[0], 1));
		Assert.Equal("5.0", KitReadouts.Fixed((float)r.HitsToKill[1], 1));
		Assert.Equal("1.9", KitReadouts.Fixed((float)r.HitsToKill[2], 1));
		Assert.Equal("1.0", KitReadouts.Fixed((float)r.HitsToKill[3], 1));
		Assert.Equal(6.80d, r.HitsToKill[0], 2);
		Assert.Equal(4.96d, r.HitsToKill[1], 2);
		Assert.Equal(1.93d, r.HitsToKill[2], 2);
		Assert.Equal("84", KitReadouts.Percent(r.Coverage));
	}

	[Fact]
	public void HitsGain_IsThePercentOverNoArmour()
	{
		Assert.Equal("+30 %", KitReadouts.HitsGain(5.616, 4.32));
		Assert.Equal("—", KitReadouts.HitsGain(1.0, 1.0));
		Assert.Equal("—", KitReadouts.HitsGain(1.0, 0.0));
	}

	// ---- the bench (#129) -----------------------------------------------------------------

	/// <summary>
	/// The issue's battle rifle: 60 dmg, pen 3.0, 1.60°, 400 m/s, 0.26 s, 2.76 s, 20 rounds,
	/// 5.20 kg. Its 180 rpm predates LR-D26, which put the .308 at the DMR's 120 rpm in both
	/// modes (§3.1, D5); the bench prints the rule the gun fires by.
	/// </summary>
	[Fact]
	public void TheBattleRifle_ReadsAsTheIssueSays_At120Rpm()
	{
		PrimaryStats stats = PrimaryBuild.Stats(BattleRifle, Parts);
		StatRow[] rows = KitReadouts.RifleRows(stats, PrimaryBuild.Stats(PrimaryBuild.Default, Parts), stats,
			FireMode.Semi);
		string[] expected = { "60", "3.0", "120 rpm", "1.60°", "400 m/s", "0.26 s", "2.76 s", "20", "5.20 kg" };
		string[] names = { "Damage", "Penetration", "Fire rate", "Recoil / shot", "Muzzle vel.", "Aim time", "Reload", "Magazine", "Weight" };
		Assert.Equal(names, System.Array.ConvertAll(rows, row => row.Name));
		Assert.Equal(expected, System.Array.ConvertAll(rows, row => row.Text));
		Assert.Equal("semi", rows[2].Note);
	}

	[Fact]
	public void TheStatRows_CompareAgainstTheKitAsOpened()
	{
		PrimaryStats battle = PrimaryBuild.Stats(BattleRifle, Parts);
		PrimaryStats standard = PrimaryBuild.Stats(PrimaryBuild.Default, Parts);
		StatRow[] rows = KitReadouts.RifleRows(battle, standard, battle, FireMode.Semi);

		Assert.Equal("+40", rows[0].Delta(0));
		Assert.Equal("+2.0", rows[1].Delta(1));
		Assert.Equal("+1.30", rows[3].Delta(2));
		Assert.Equal("-10", rows[7].Delta(0));
		Assert.Equal("+1.60", rows[8].Delta(2));
		Assert.Equal(1, rows[0].Compare(standard.RoundDamage, battle.RoundDamage));
		Assert.Equal(-1, rows[3].Compare(standard.KickDegrees, battle.KickDegrees));
		Assert.Equal(-1, rows[8].Compare(standard.WeightKg, battle.WeightKg));
		Assert.False(rows[0].Previewing);

		StatRow[] same = KitReadouts.RifleRows(standard, standard, standard, FireMode.Auto);
		Assert.All(same, row => Assert.Equal(string.Empty, row.Delta(2)));
	}

	[Fact]
	public void TheDropCurve_IsTheIntegratorsOnTheRoundsOwnFile_1Point37mAt200()
	{
		PrimaryStats stats = PrimaryBuild.Stats(BattleRifle, Parts);
		Assert.Equal("1.37", KitReadouts.Fixed(KitReadouts.DropAt(Round("rifle_308"), stats.MuzzleVelocity, 200f), 2));

		// The 5.56 default it is drawn against, and §4.6's table either side.
		Assert.Equal("1.97", KitReadouts.Fixed(KitReadouts.DropAt(Round("rifle_556"), 340f, 200f), 2));
		Assert.Equal("0.32", KitReadouts.Fixed(KitReadouts.DropAt(Round("rifle_308"), 400f, 100f), 2));
		Assert.Equal("3.27", KitReadouts.Fixed(KitReadouts.DropAt(Round("rifle_308"), 400f, 300f), 2));

		var drops = new float[3];
		KitReadouts.DropCurve(Round("rifle_308"), 400f, new[] { 100f, 200f, 300f }, drops);
		Assert.True(drops[0] < drops[1] && drops[1] < drops[2]);
		Assert.Equal(float.PositiveInfinity, KitReadouts.DropAt(Round("rifle_308"), 0f, 100f));
	}

	[Theory]
	[InlineData(PrimaryBuild.BarrelCompact, 9, 3, 2)]
	[InlineData(PrimaryBuild.BarrelStandard, 9, 5, 3)]
	[InlineData(PrimaryBuild.BarrelLong, 9, 9, 5)]
	public void ThePatternPanel_Is4Point6sTable(byte barrel, int at10, int at20, int at30)
	{
		PrimaryBuild build = PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, barrel, PrimaryBuild.StockFull,
			PrimaryBuild.TubeShort);
		float half = PrimaryBuild.Stats(build, Parts).PatternDegrees;
		Assert.Equal(at10, KitReadouts.PelletsOnStanding(half, 10f));
		Assert.Equal(at20, KitReadouts.PelletsOnStanding(half, 20f));
		Assert.Equal(at30, KitReadouts.PelletsOnStanding(half, 30f));
	}

	[Fact]
	public void TheStandardBarrel_HitsWithAllNineTo18Point4m_AndFiveTo26()
	{
		Assert.Equal("18.4", KitReadouts.Fixed(KitReadouts.LastRangeWith(2.2f, 9), 1));
		Assert.Equal("26.0", KitReadouts.Fixed(KitReadouts.LastRangeWith(2.2f, 5), 1));
		Assert.Equal("13.4", KitReadouts.Fixed(KitReadouts.LastRangeWith(3.0f, 9), 1));
		Assert.Equal("35.8", KitReadouts.Fixed(KitReadouts.LastRangeWith(1.6f, 5), 1));
	}

	[Fact]
	public void ThePumpRows_SayNineTimes12_AndThePattern()
	{
		PrimaryStats pump = PrimaryBuild.Stats(PrimaryBuild.DefaultPump, Parts);
		StatRow[] rows = KitReadouts.PumpRows(pump, pump, pump);
		Assert.Equal("9 × 12", rows[0].Text);
		Assert.Equal("108 max", rows[0].Note);
		Assert.Equal("80 rpm", rows[2].Text);
		Assert.Equal("pump, 45 ticks", rows[2].Note);
		Assert.Equal("200 m/s", rows[4].Text);
		Assert.Equal("2.2°", rows[5].Text);
		Assert.Equal("8 shells", rows[7].Text);
		Assert.Equal("3.61 kg", rows[8].Text);

		// Hovering the long barrel (§7.4: → 216).
		PrimaryBuild longGun = PrimaryBuild.DefaultPump;
		longGun.Barrel = PrimaryBuild.BarrelLong;
		StatRow[] hovered = KitReadouts.PumpRows(pump, pump, PrimaryBuild.Stats(longGun, Parts));
		Assert.Equal("216 m/s", hovered[4].PreviewText);
		Assert.Equal("1.6°", hovered[5].PreviewText);
		Assert.Equal("3.97 kg", hovered[8].PreviewText);
		Assert.True(hovered[4].Previewing);
	}

	[Theory]
	[InlineData(60f, 3.0f, 2, 2, 3, 4)]
	[InlineData(20f, 1.0f, 5, 7, 8, 10)]
	[InlineData(26f, 1.5f, 4, 6, 7, 8)]
	[InlineData(110f, 5.0f, 1, 1, 1, 2)]
	public void TorsoHitsToKill_IsSection4Point2sTable(float damage, float penetration, int none, int light,
		int medium, int heavy)
	{
		Assert.Equal(none, KitReadouts.TorsoHitsToKill(BodyArmourTier.None, damage, penetration));
		Assert.Equal(light, KitReadouts.TorsoHitsToKill(BodyArmourTier.Light, damage, penetration));
		Assert.Equal(medium, KitReadouts.TorsoHitsToKill(BodyArmourTier.Medium, damage, penetration));
		Assert.Equal(heavy, KitReadouts.TorsoHitsToKill(BodyArmourTier.Heavy, damage, penetration));
	}

	// ---- the HUD (#131) -------------------------------------------------------------------

	[Theory]
	[InlineData(60, ArmourGauge.Full)]
	[InlineData(40, ArmourGauge.Full)]
	[InlineData(39, ArmourGauge.Worn)]
	[InlineData(38, ArmourGauge.Worn)]
	[InlineData(20, ArmourGauge.Worn)]
	[InlineData(19, ArmourGauge.Low)]
	[InlineData(1, ArmourGauge.Low)]
	[InlineData(0, ArmourGauge.Spent)]
	public void TheDollsThresholds_AreTwoThirdsAndOneThird(int points, ArmourGauge gauge) =>
		Assert.Equal(gauge, KitReadouts.Gauge(HitRegion.Torso, new BodyArmourState(BodyArmourTier.Medium, points)));

	[Fact]
	public void NoPiece_IsUncovered()
	{
		Assert.Equal(ArmourGauge.Uncovered, KitReadouts.Gauge(HitRegion.Arms, default));
		Assert.Equal(ArmourGauge.Worn, KitReadouts.Gauge(HitRegion.Groin, new BodyArmourState(BodyArmourTier.Light, 9)));
	}

	/// <summary>
	/// The HUD mockup's state (#131): the rifleman kit with one chest magazine spent (90 spare
	/// of 120) and one grenade thrown — C1 and W4 hollow, the next reload from C2, magazines
	/// as <c>ceil(reserve / capacity)</c>.
	/// </summary>
	[Fact]
	public void TheMockupsRigStrip_ShowsC1AndW4Spent()
	{
		ushort spent = KitReadouts.SpentSlots(Rifleman, 90, 30, 24, 1);
		Assert.Equal((ushort)((1 << Rig.C1) | (1 << Rig.W4)), spent);
		Assert.Equal(Rig.C2, KitReadouts.NextReloadSlot(Rifleman.Rig, spent));
		Assert.Equal("the chest", KitReadouts.PlaceOf(Rig.C2));
		Assert.Equal(3, KitReadouts.ItemsLeft(90, 30));
		Assert.Equal(3, KitReadouts.ItemsLeft(61, 30));
		Assert.Equal(0, KitReadouts.ItemsLeft(0, 30));

		ushort dry = KitReadouts.SpentSlots(Rifleman, 0, 30, 0, 0);
		Assert.Equal(-1, KitReadouts.NextReloadSlot(Rifleman.Rig, dry));
		Assert.Equal("the cummerbund", KitReadouts.PlaceOf(Rig.W1));
	}

	[Theory]
	[InlineData(4.35f, 1, "4.4")]
	[InlineData(6.96f, 1, "7.0")]
	[InlineData(1.3749f, 2, "1.37")]
	[InlineData(-0.25f, 1, "-0.3")]
	[InlineData(17.7f, 1, "17.7")]
	public void Fixed_RoundsHalvesAwayFromZero_AfterTakingOffFloatNoise(float value, int decimals, string text) =>
		Assert.Equal(text, KitReadouts.Fixed(value, decimals));
}
