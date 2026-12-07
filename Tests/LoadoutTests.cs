using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The loadout's rules (docs/LOADOUT.md §4.1): what a kit may hold, what it weighs,
/// how fast it moves and what it carries spare.
/// </summary>
public class LoadoutTests
{
	// The catalog's ids and §4.1's numbers, as WeaponCatalog loads them from the .tres
	// files; the catalog itself loads resources and is not compiled in here.
	private const byte Hammer = 0;
	private const byte Pistol = 1;
	private const byte Dmr = 2;
	private const byte Rifle = 3;
	private const byte Launcher = 4;
	private static readonly byte[] LargeWeapons = { Dmr, Rifle, Launcher };

	private static readonly CarryStats[] Carry =
	{
		default,                         // hammer: in the base kit
		default,                         // pistol: in the base kit
		new(4.4f, 10, 0.6f),             // DMR
		new(3.6f, 30, 0.5f),             // rifle
		new(6.0f, 2, 0.9f),              // launcher
	};

	private static LoadoutSelection Kit(byte large, int magazines, int grenades,
		BodyArmourTier armour = BodyArmourTier.None) => new()
	{
		Melee = Hammer,
		Sidearm = Pistol,
		Large = large,
		Magazines = (byte)magazines,
		Grenades = (byte)grenades,
		Armour = armour,
	};

	private static LoadoutSelection Default => Kit(Rifle, Loadout.DefaultMagazines, Loadout.DefaultGrenades);

	private static float Reference => Loadout.WeightKg(Default, Carry);

	private static LoadoutSelection Sanitize(LoadoutSelection kit) => Loadout.Sanitize(kit, LargeWeapons, Rifle);

	[Fact]
	public void TheDefaultKitIsARifleFiveMagazinesThreeGrenadesAndNoVest()
	{
		// L-D3, as L0 measured it: five magazines cover the 95th percentile of rifle
		// rounds bots fired in a life (170), and three grenades are today's three.
		Assert.Equal(5, Loadout.DefaultMagazines);
		Assert.Equal(3, Loadout.DefaultGrenades);
		Assert.Equal(9, Loadout.PouchSlots);
		Assert.True(Loadout.DefaultMagazines + Loadout.DefaultGrenades <= Loadout.PouchSlots);
		Assert.Equal(Default, Sanitize(Default));
	}

	[Fact]
	public void TheDefaultKitWeighsNinePointThreeAndMovesAtExactlyOne()
	{
		Assert.Equal(9.3f, Reference, 3);
		Assert.Equal(1f, Loadout.SpeedScale(Reference, Reference));
	}

	[Theory]
	// §4.1's kit table: weight, scale and walk / sprint, to 0.005.
	[InlineData(Loadout.NoPrimary, 0, 0, BodyArmourTier.None, 2.0f, 1.12f, 5.6f, 9.0f)]
	[InlineData(Rifle, 0, 0, BodyArmourTier.None, 5.6f, 1.07f, 5.4f, 8.6f)]
	[InlineData(Rifle, 5, 3, BodyArmourTier.None, 9.3f, 1.00f, 5.0f, 8.0f)]
	[InlineData(Rifle, 9, 0, BodyArmourTier.Light, 13.1f, 0.92f, 4.6f, 7.4f)]
	[InlineData(Rifle, 5, 3, BodyArmourTier.Medium, 15.3f, 0.88f, 4.4f, 7.0f)]
	[InlineData(Dmr, 5, 3, BodyArmourTier.Medium, 16.6f, 0.85f, 4.3f, 6.8f)]
	[InlineData(Rifle, 5, 3, BodyArmourTier.Heavy, 19.3f, 0.80f, 4.0f, 6.4f)]
	[InlineData(Launcher, 9, 0, BodyArmourTier.Heavy, 26.1f, 0.70f, 3.5f, 5.6f)]
	public void TheKitTableHolds(byte large, int magazines, int grenades, BodyArmourTier armour,
		float kg, float scale, float walk, float sprint)
	{
		LoadoutSelection kit = Kit(large, magazines, grenades, armour);
		Assert.Equal(kit, Sanitize(kit));

		float weight = Loadout.WeightKg(kit, Carry);
		float speed = Loadout.SpeedScale(weight, Reference);
		Assert.InRange(weight, kg - 0.005f, kg + 0.005f);
		Assert.InRange(speed, scale - 0.005f, scale + 0.005f);

		// The authored walk and sprint (Scenes/fps_controller.tscn), rounded as the table is.
		Assert.Equal(walk, MathF.Round(5f * speed, 1), 3);
		Assert.Equal(sprint, MathF.Round(8f * speed, 1), 3);
	}

	[Fact]
	public void TheScaleStopsAtTheCapAndTheFloor()
	{
		Assert.Equal(Loadout.MaxSpeedScale, Loadout.SpeedScale(0f, Reference));
		Assert.Equal(Loadout.MinSpeedScale, Loadout.SpeedScale(100f, Reference));
		Assert.Equal(1.12f, Loadout.MaxSpeedScale);
		Assert.Equal(0.70f, Loadout.MinSpeedScale);
	}

	[Fact]
	public void EveryComponentWeighsSomethingAndSlowsTheCarrier()
	{
		LoadoutSelection light = Kit(Rifle, 2, 1);
		float before = Loadout.WeightKg(light, Carry);

		foreach (LoadoutSelection heavier in new[]
		{
			Kit(Rifle, 3, 1), Kit(Rifle, 2, 2), Kit(Rifle, 2, 1, BodyArmourTier.Light),
			Kit(Dmr, 2, 1), Kit(Launcher, 2, 1),
		})
		{
			float weight = Loadout.WeightKg(heavier, Carry);
			Assert.True(weight > before, $"{heavier.Large}/{heavier.Magazines}/{heavier.Grenades}/{heavier.Armour}");
			Assert.True(Loadout.SpeedScale(weight, Reference) < Loadout.SpeedScale(before, Reference));
		}

		Assert.True(Loadout.VestWeightKg(BodyArmourTier.Light) < Loadout.VestWeightKg(BodyArmourTier.Medium));
		Assert.True(Loadout.VestWeightKg(BodyArmourTier.Medium) < Loadout.VestWeightKg(BodyArmourTier.Heavy));
	}

	[Fact]
	public void AReserveIsAPouchsRoundsForEveryMagazinePouch()
	{
		Assert.Equal(150, Loadout.ReserveFor(Default, Carry[Rifle]));
		Assert.Equal(50, Loadout.ReserveFor(Kit(Dmr, 5, 3), Carry[Dmr]));
		Assert.Equal(10, Loadout.ReserveFor(Kit(Launcher, 5, 3), Carry[Launcher]));
		Assert.Equal(0, Loadout.ReserveFor(Kit(Rifle, 0, 3), Carry[Rifle]));
		Assert.Equal(270, Loadout.ReserveFor(Kit(Rifle, 9, 0), Carry[Rifle]));
		Assert.Equal(0, Loadout.ReserveFor(Kit(Loadout.NoPrimary, 0, 3), default));
	}

	[Fact]
	public void SanitizeMakesAnUnknownPrimaryTheRifleAndKeepsNoPrimary()
	{
		Assert.Equal(Rifle, Sanitize(Kit(200, 2, 1)).Large);
		Assert.Equal(Rifle, Sanitize(Kit(Pistol, 2, 1)).Large);
		Assert.Equal(Loadout.NoPrimary, Sanitize(Kit(Loadout.NoPrimary, 0, 1)).Large);
		Assert.Equal(Launcher, Sanitize(Kit(Launcher, 2, 1)).Large);
	}

	[Fact]
	public void SanitizeGivesNoPrimaryNoMagazines()
	{
		LoadoutSelection kit = Sanitize(Kit(Loadout.NoPrimary, 6, 2));
		Assert.Equal(0, kit.Magazines);
		Assert.Equal(2, kit.Grenades);
	}

	[Fact]
	public void SanitizeKeepsGrenadesFirstWhenThePouchesOverflow()
	{
		LoadoutSelection kit = Sanitize(Kit(Rifle, 9, 3));
		Assert.Equal(3, kit.Grenades);
		Assert.Equal(6, kit.Magazines);
		Assert.Equal(3, Sanitize(Kit(Rifle, 0, 200)).Grenades);
	}

	[Fact]
	public void SanitizeMakesAnUnknownVestNone()
	{
		Assert.Equal(BodyArmourTier.None, Sanitize(Kit(Rifle, 1, 1, (BodyArmourTier)7)).Armour);
		Assert.Equal(BodyArmourTier.Heavy, Sanitize(Kit(Rifle, 1, 1, BodyArmourTier.Heavy)).Armour);
	}

	[Fact]
	public void SanitizeSurvivesEveryByte()
	{
		// Kits arrive from clients: whatever the bytes, the result is one this build
		// can spawn, and sanitizing it again changes nothing.
		var random = new Random(4);
		for (int i = 0; i < 2000; i++)
		{
			LoadoutSelection kit = Sanitize(new LoadoutSelection
			{
				Melee = Hammer,
				Sidearm = Pistol,
				Large = (byte)random.Next(256),
				Magazines = (byte)random.Next(256),
				Grenades = (byte)random.Next(256),
				Armour = (BodyArmourTier)random.Next(256),
			});

			Assert.True(kit.Large == Loadout.NoPrimary || Array.IndexOf(LargeWeapons, kit.Large) >= 0);
			Assert.True(kit.Magazines + kit.Grenades <= Loadout.PouchSlots);
			Assert.True(kit.Grenades <= SimConfig.MaxGrenades);
			Assert.True(kit.Armour <= BodyArmourTier.Heavy);
			Assert.True(kit.HasPrimary || kit.Magazines == 0);
			Assert.Equal(kit, Sanitize(kit));
		}
	}

	[Fact]
	public void AKitIsParsedFromItsNames()
	{
		Assert.True(Loadout.TryParse("launcher", 3, 2, "medium", LargeWeapons, out LoadoutSelection kit, out _));
		Assert.Equal(Launcher, kit.Large);
		Assert.Equal(3, kit.Magazines);
		Assert.Equal(2, kit.Grenades);
		Assert.Equal(BodyArmourTier.Medium, kit.Armour);

		// No armour named is the default layer (docs/ARMOUR_LAYERS.md §6): a kit always wears one.
		Assert.True(Loadout.TryParse("none", 0, 0, null, LargeWeapons, out kit, out _));
		Assert.Equal(Loadout.NoPrimary, kit.Large);
		Assert.Equal(ArmourLayers.Default, kit.Armour);
		Assert.Equal(BodyArmourTier.Light, kit.Armour);

		Assert.True(Loadout.TryParse("DMR", 9, 0, "heavy", LargeWeapons, out kit, out _));
		Assert.Equal(Dmr, kit.Large);
	}

	[Theory]
	[InlineData("shotgun", 1, 1, "light", "primary")]
	[InlineData("rifle", 1, 1, "kevlar", "armour")]
	[InlineData("rifle", 1, 1, "none", "armour")] // the old form's no vest is no longer a kit
	[InlineData("rifle", 1, 4, "light", "grenades")]
	[InlineData("rifle", -1, 1, "light", "pouches")]
	[InlineData("rifle", 7, 3, "light", "pouches")]
	[InlineData("none", 1, 0, "light", "no primary")]
	public void AKitThatBreaksARuleIsRefusedSayingWhich(string primary, int magazines, int grenades, string armour,
		string says)
	{
		Assert.False(Loadout.TryParse(primary, magazines, grenades, armour, LargeWeapons, out _, out string error));
		Assert.Contains(says, error);
	}

	[Fact]
	public void TheNamesFollowTheLargeWeaponsOrder()
	{
		// "none", then WeaponCatalog.LargeWeapons' protocol order (DMR, rifle, launcher).
		for (int i = 0; i < LargeWeapons.Length; i++)
		{
			Assert.True(Loadout.TryParse(Loadout.PrimaryNames[i + 1], 0, 0, "light", LargeWeapons,
				out LoadoutSelection kit, out _));
			Assert.Equal(LargeWeapons[i], kit.Large);
		}

		// The pieces' tiers by name, and the three a kit may name (docs/ARMOUR_LAYERS.md §6).
		Assert.Equal(new[] { "none", "light", "medium", "heavy" }, Loadout.ArmourNames);
		Assert.Equal(new[] { "light", "medium", "heavy" }, ArmourLayers.Names);
	}

	// ---- a kit taken at a locker (§5.3, L-D10) ----------------------------

	private static readonly WeaponStats RifleStats = new(FireMode.Auto, 6, magazineSize: 30, reloadTicks: 120, damage: 20f);
	private static readonly WeaponStats LauncherStats = new(FireMode.Semi, 60, magazineSize: 1, reloadTicks: 150, damage: 40f);

	[Fact]
	public void AKitSanitizeWouldLeaveAloneIsValid()
	{
		Assert.True(Loadout.IsValid(Default, LargeWeapons));
		Assert.True(Loadout.IsValid(Kit(Loadout.NoPrimary, 0, 3, BodyArmourTier.Heavy), LargeWeapons));
		Assert.True(Loadout.IsValid(Kit(Launcher, 9, 0), LargeWeapons));

		// The melee and sidearm slots are not the asker's to choose, so a request that
		// left them zero is still the kit it names.
		Assert.True(Loadout.IsValid(new LoadoutSelection { Large = Dmr, Magazines = 2, Grenades = 1 }, LargeWeapons));
	}

	[Fact]
	public void AKitSanitizeWouldTrimIsNotValid()
	{
		Assert.False(Loadout.IsValid(Kit(Hammer, 1, 1), LargeWeapons));          // not a large weapon
		Assert.False(Loadout.IsValid(Kit(200, 0, 0), LargeWeapons));             // not a weapon
		Assert.False(Loadout.IsValid(Kit(Rifle, 7, 3), LargeWeapons));           // ten pouches
		Assert.False(Loadout.IsValid(Kit(Rifle, 0, 4), LargeWeapons));           // four grenades
		Assert.False(Loadout.IsValid(Kit(Loadout.NoPrimary, 1, 0), LargeWeapons)); // magazines for nothing
		Assert.False(Loadout.IsValid(Kit(Rifle, 1, 1, (BodyArmourTier)4), LargeWeapons));
	}

	[Fact]
	public void ALargeWeaponIsFoundByItsPlaceInTheList()
	{
		Assert.Equal(0, Loadout.IndexOf(Dmr, LargeWeapons));
		Assert.Equal(2, Loadout.IndexOf(Launcher, LargeWeapons));
		Assert.Equal(-1, Loadout.IndexOf(Pistol, LargeWeapons));
		Assert.Equal(-1, Loadout.IndexOf(Loadout.NoPrimary, LargeWeapons));
	}

	[Fact]
	public void ADifferentPrimaryComesFullWithFullPouches()
	{
		WeaponState rifle = WeaponState.Ready(Rifle, RifleStats, 150);
		rifle.Ammo = 4;
		rifle.Reserve = 20;

		WeaponState launcher = Loadout.RefitPrimary(rifle, Kit(Launcher, 3, 0), LauncherStats, Carry[Launcher]);

		Assert.Equal(Launcher, launcher.DefinitionId);
		Assert.Equal(1, launcher.Ammo);
		Assert.Equal(6, launcher.Reserve);
		Assert.False(launcher.IsReloading);
	}

	[Fact]
	public void TheSamePrimaryKeepsItsMagazineAndItsSpareRounds()
	{
		WeaponState rifle = WeaponState.Ready(Rifle, RifleStats, 150);
		rifle.Ammo = 4;
		rifle.Reserve = 20;
		rifle.ShotIndex = 26;

		// More pouches come empty: nothing is refilled by asking.
		WeaponState kept = Loadout.RefitPrimary(rifle, Kit(Rifle, 9, 0), RifleStats, Carry[Rifle]);
		Assert.Equal(4, kept.Ammo);
		Assert.Equal(20, kept.Reserve);
		Assert.Equal(26u, kept.ShotIndex);

		// Fewer lose what no longer fits.
		rifle.Reserve = 150;
		kept = Loadout.RefitPrimary(rifle, Kit(Rifle, 2, 3), RifleStats, Carry[Rifle]);
		Assert.Equal(4, kept.Ammo);
		Assert.Equal(60, kept.Reserve);
	}

	[Fact]
	public void NoPrimaryEmptiesTheSlotAndAPrimaryFillsAnEmptyOne()
	{
		WeaponState rifle = WeaponState.Ready(Rifle, RifleStats, 150);
		Assert.True(Loadout.RefitPrimary(rifle, Kit(Loadout.NoPrimary, 0, 3), RifleStats, Carry[Rifle]).IsEmpty);

		WeaponState taken = Loadout.RefitPrimary(WeaponState.Empty, Kit(Rifle, 2, 0), RifleStats, Carry[Rifle]);
		Assert.Equal(Rifle, taken.DefinitionId);
		Assert.Equal(30, taken.Ammo);
		Assert.Equal(60, taken.Reserve);

		Assert.True(Loadout.RefitPrimary(WeaponState.Empty, Kit(Loadout.NoPrimary, 0, 0), RifleStats, default).IsEmpty);
	}

	[Fact]
	public void AWeaponThatReloadsForeverStaysThatWay()
	{
		// Not a player's primary today, but the sentinel is never turned into a count.
		WeaponState unlimited = WeaponState.Ready(Rifle, RifleStats);
		Assert.Equal(-1, Loadout.RefitPrimary(unlimited, Kit(Rifle, 0, 0), RifleStats, Carry[Rifle]).Reserve);
	}

	[Theory]
	[InlineData(3, 3, 3)]
	[InlineData(3, 1, 1)] // fewer grenade pouches lose the grenades that no longer fit
	[InlineData(1, 3, 1)] // more come empty
	[InlineData(0, 0, 0)]
	public void GrenadesAreKeptUpToTheKitsPouches(int carried, int pouches, int kept)
	{
		Assert.Equal(kept, Loadout.RefitGrenades((byte)carried, Kit(Rifle, 0, pouches)));
	}

	[Fact]
	public void TheSameVestKeepsWhatItHasLeft()
	{
		// Asking for the vest already worn refills nothing: that is the resupply's (L5).
		var worn = new BodyArmourState(BodyArmourTier.Medium, 12);
		Assert.Equal(worn, Loadout.RefitVest(worn, Kit(Rifle, 5, 3, BodyArmourTier.Medium)));

		var spent = new BodyArmourState(BodyArmourTier.Heavy, 0);
		Assert.Equal(spent, Loadout.RefitVest(spent, Kit(Rifle, 5, 3, BodyArmourTier.Heavy)));
	}

	[Theory]
	[InlineData(BodyArmourTier.Medium, BodyArmourTier.Heavy)]
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Light)]
	[InlineData(BodyArmourTier.None, BodyArmourTier.Light)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.None)]
	public void ADifferentVestComesFull(BodyArmourTier worn, BodyArmourTier taken)
	{
		var vest = new BodyArmourState(worn, 1);
		Assert.Equal(BodyArmourState.Full(taken), Loadout.RefitVest(vest, Kit(Rifle, 5, 3, taken)));
	}

	// ---- loadout v2: build, armour set and rig (docs/LOADOUT_V2.md §4.3, §4.4, #115) --

	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	private const RigItem E = RigItem.Empty;
	private const RigItem P = RigItem.Primary;
	private const RigItem M = RigItem.Pistol;
	private const RigItem G = RigItem.Grenade;

	private const float WalkSpeed = 5f;
	private const float SprintSpeed = 8f;
	private const float SlideMinSpeed = 6f;

	private static LoadoutSelection KitV2(PrimaryBuild build, Rig rig, BodyArmourTier helmet, BodyArmourTier vest,
		ArmourModules modules = ArmourModules.None) => new()
	{
		Build = build,
		Rig = rig,
		Helmet = helmet,
		Armour = vest,
		Modules = modules,
	};

	/// <summary>A v2 kit wearing an armour layer (docs/ARMOUR_LAYERS.md §2).</summary>
	private static LoadoutSelection KitV2(PrimaryBuild build, Rig rig, BodyArmourTier layer) =>
		ArmourLayers.Wear(new LoadoutSelection { Build = build, Rig = rig }, layer);

	public static TheoryData<string, LoadoutSelection, double, double, bool, int, int> KitTable => new()
	{
		// T8's kits, each in an armour layer (docs/ARMOUR_LAYERS.md §5): kit, kg, speed scale,
		// slides, spare rounds, and stamina drained a tick of sprint.
		{ "stripped: pistol only", KitV2(PrimaryBuild.None, Rig.Empty, BodyArmourTier.Light),
			6.4, 1.12, true, 0, 48 },
		{ "default", Loadout.DefaultKit, 14.2, 1.00, true, 150, 70 },
		{ "rifleman", KitV2(PrimaryBuild.Default, Rig.Of(P, P, P, P, G, G, M, M), BodyArmourTier.Light),
			13.3, 1.018, true, 120, 67 },
		{ "marksman", KitV2(PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelMarksman,
				PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper, PrimaryBuild.MagazineStandard, FireMode.Semi),
			Rig.Of(P, P, P, P, P, G, M, M), BodyArmourTier.Light), 15.94, 0.9652, true, 50, 75 },
		{ "breacher", KitV2(PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact,
				PrimaryBuild.StockPistolGrip, PrimaryBuild.TubeShort), Rig.Of(P, P, P, P, G, G, G, G, M, M),
			BodyArmourTier.Heavy), 26.416, 0.7557, false, 24, 149 },
		{ "anti-armour", KitV2(PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, PrimaryBuild.BarrelStandard,
				PrimaryBuild.StockFull, PrimaryBuild.TubeFull), Rig.Of(P, P, P, E, G, G, M, M), BodyArmourTier.Medium),
			24.15, 0.801, true, 6, 113 },
		{ "automatic rifle, two drums", KitV2(PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
				PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum),
			Rig.Of(P, P, P, P, M, M, G, G), BodyArmourTier.Medium), 27.8, 0.728, false, 400, 127 },
		{ "juggernaut", KitV2(PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelStandard,
				PrimaryBuild.StockStandard, PrimaryBuild.OpticMedium, PrimaryBuild.MagazineExtended),
			Rig.Of(P, P, P, P, P, P, G, G, M, M), BodyArmourTier.Heavy), 33.8, 0.70, false, 120, 196 },
		{ "anti-materiel", KitV2(PrimaryBuild.Rifle(PrimaryBuild.Receiver50, PrimaryBuild.BarrelMarksman,
				PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper, PrimaryBuild.MagazineStandard),
			Rig.Of(P, P, P, P, P, P, G, G, M, M), BodyArmourTier.Light), 23.18, 0.8204, true, 30, 95 },
	};

	/// <summary>
	/// The weight line, then the layer (docs/ARMOUR_LAYERS.md §4.1): a kit slides when its sprint —
	/// the authored 8 m/s × the speed scale × the layer's sprint factor — is over the slide's 6 m/s.
	/// </summary>
	[Theory]
	[MemberData(nameof(KitTable))]
	public void TheWeightAndSpeedTableHolds(string name, LoadoutSelection kit, double kg, double scale, bool slides,
		int spare, int drain)
	{
		Assert.True(Loadout.IsValid(kit, Parts), name);
		float weight = Loadout.WeightKg(kit, Parts);
		float speed = Loadout.SpeedScale(weight, Loadout.ReferenceKg(Parts));
		Mobility mobility = Loadout.MobilityOf(kit, Parts, Loadout.ReferenceEquipmentKg(Parts));
		Assert.Equal(kg, weight, 0.005);
		Assert.Equal(scale, speed, 0.001);
		Assert.Equal(slides, SprintSpeed * speed * mobility.SprintFactor > SlideMinSpeed);
		Assert.Equal(spare, Loadout.PrimaryReserve(kit, Parts));
		Assert.Equal(drain, mobility.StaminaDrain);
	}

	/// <summary>
	/// The default kit wears the light layer (docs/ARMOUR_LAYERS.md §2) — a standard helmet and a
	/// light vest — so it is 14.2 kg, of which 9.8 kg is equipment: the speed line's reference and
	/// the stamina drain's.
	/// </summary>
	[Fact]
	public void TheDefaultKit_Is142Kilograms_InTheLightLayer_AndExactlyTheSpeedReference()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		Assert.True(Loadout.IsValid(kit, Parts));
		Assert.Equal(PrimaryBuild.Default, kit.Build);
		Assert.Equal(BodyArmourTier.Light, kit.Helmet);
		Assert.Equal(BodyArmourTier.Light, kit.Armour);
		Assert.Equal(ArmourModules.None, kit.Modules);
		Assert.Equal(Rig.Default, kit.Rig);
		Assert.Equal(ArmourLayers.Default, ArmourLayers.LayerOf(kit));

		Assert.Equal(14.2f, Loadout.ReferenceKg(Parts), 4);
		Assert.Equal(9.8f, Loadout.ReferenceEquipmentKg(Parts), 4);
		Assert.Equal(Mobility.Default, Loadout.MobilityOf(kit, Parts, Loadout.ReferenceEquipmentKg(Parts)));
		Assert.Equal(1f, Loadout.SpeedScale(Loadout.WeightKg(kit, Parts), Loadout.ReferenceKg(Parts)));
		Assert.Equal(WalkSpeed, WalkSpeed * Loadout.SpeedScale(Loadout.WeightKg(kit, Parts), Loadout.ReferenceKg(Parts)));

		// 30 loaded + 150 spare rifle rounds, 12 + 24 pistol, three grenades.
		Assert.Equal(150, Loadout.PrimaryReserve(kit, Parts));
		Assert.Equal(24, Loadout.PistolReserve(kit));
		Assert.Equal(3, Loadout.GrenadesOf(kit));
	}

	[Fact]
	public void TheSpeedLine_KeepsItsSlope_AndReachesTheFloorAt292Kilograms()
	{
		float reference = Loadout.ReferenceKg(Parts);
		Assert.Equal(0.70f, Loadout.SpeedScale(29.2f, reference), 4);
		Assert.True(Loadout.SpeedScale(29.0f, reference) > Loadout.MinSpeedScale);
		Assert.Equal(Loadout.MinSpeedScale, Loadout.SpeedScale(40f, reference));
		Assert.Equal(0.98f, Loadout.SpeedScale(reference + 1f, reference), 4);
		Assert.Equal(Loadout.MaxSpeedScale, Loadout.SpeedScale(Loadout.BaseKitWeightKg, reference));
	}

	[Fact]
	public void TheWeight_IsEachPartOfTheKit()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		float baseKit = Loadout.WeightKg(KitV2(PrimaryBuild.None, Rig.Empty, BodyArmourTier.None, BodyArmourTier.None),
			Parts);
		Assert.Equal(Loadout.BaseKitWeightKg, baseKit);

		// The build 3.6, five magazines 2.5, two pistol magazines 0.5, three grenades 1.2: the
		// equipment. The light layer's standard helmet 1.4 and light vest 3.0: the armour.
		Assert.Equal(2f + 3.6f + 2.5f + 0.5f + 1.2f, Loadout.EquipmentKg(kit, Parts), 4);
		Assert.Equal(2f + 3.6f + 2.5f + 0.5f + 1.2f + 1.4f + 3.0f, Loadout.WeightKg(kit, Parts), 4);

		kit.Rig[Rig.W6] = RigItem.Grenade;
		Assert.Equal(14.2f - 0.25f + 0.4f, Loadout.WeightKg(kit, Parts), 4);
		Assert.Equal(9.8f - 0.25f + 0.4f, Loadout.EquipmentKg(kit, Parts), 4);

		// A layer adds its pieces to the weight and nothing to the equipment.
		foreach (BodyArmourTier layer in ArmourLayers.All)
		{
			LoadoutSelection worn = ArmourLayers.Wear(Loadout.DefaultKit, layer);
			Assert.Equal(9.8f, Loadout.EquipmentKg(worn, Parts), 4);
			Assert.Equal(9.8f + ArmourLayers.WeightKg(layer), Loadout.WeightKg(worn, Parts), 4);
		}
	}

	[Fact]
	public void ThePistolsReserve_IsTwelveAPistolMagazine()
	{
		const byte PistolId = 1;
		var pistol = new WeaponStats(FireMode.Semi, 9, 12, 84, 0f);
		for (int magazines = 0; magazines <= Rig.Slots; magazines++)
		{
			LoadoutSelection kit = KitV2(PrimaryBuild.None, Rig.Empty, BodyArmourTier.None, BodyArmourTier.None);
			for (int slot = 0; slot < magazines; slot++)
			{
				kit.Rig[slot] = RigItem.Pistol;
			}

			Assert.Equal(12 * magazines, Loadout.PistolReserve(kit));
			WeaponState armed = Loadout.ArmSidearm(PistolId, pistol, kit);
			Assert.Equal(12, armed.Ammo);
			Assert.Equal(12 * magazines, armed.Reserve);
			Assert.False(armed.HasUnlimitedReserve);
		}
	}

	[Fact]
	public void UnitAndMountedWeapons_KeepTheUnlimitedReserve()
	{
		// Ready's default, which every unit's weapon and mounted gun is armed with.
		var gun = new WeaponStats(FireMode.Auto, 6, 30, 132, 0f);
		Assert.True(WeaponState.Ready(7, gun).HasUnlimitedReserve);
		Assert.Equal(-1, WeaponState.Ready(7, gun).Reserve);
	}

	[Fact]
	public void APrimary_IsArmedFromItsBuild_WithTheRigsSpares()
	{
		WeaponState rifle = Loadout.ArmPrimary(3, Loadout.DefaultKit, Parts);
		Assert.Equal(3, rifle.DefinitionId);
		Assert.Equal(30, rifle.Ammo);
		Assert.Equal(150, rifle.Reserve);
		Assert.Equal(FireMode.Auto, rifle.Mode);

		LoadoutSelection none = Loadout.DefaultKit;
		none.Build = PrimaryBuild.None;
		Assert.True(Loadout.ArmPrimary(3, none, Parts).IsEmpty);
	}

	[Fact]
	public void SanitizeV2_TrimsTheBuildTheRigAndTheArmour()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Build.Optic = 200;
		kit.Helmet = BodyArmourTier.Medium;
		kit.Armour = (BodyArmourTier)6;
		kit.Modules = (ArmourModules)0xFF;
		kit.Rig = Rig.Of(G, G, G, G, G, P, P, M, M, M);
		Assert.False(Loadout.IsValid(kit, Parts));

		// A vest that is not a layer is the default layer, worn whole (docs/ARMOUR_LAYERS.md §2).
		LoadoutSelection sane = Loadout.Sanitize(kit, Parts);
		Assert.True(Loadout.IsValid(sane, Parts));
		Assert.Equal(PrimaryBuild.Default.Optic, sane.Build.Optic);
		Assert.Equal(BodyArmourTier.Light, sane.Helmet);
		Assert.Equal(BodyArmourTier.Light, sane.Armour);
		Assert.Equal(ArmourModules.None, sane.Modules);
		Assert.Equal(Rig.Of(G, G, G, G, E, P, P, M, M, M), sane.Rig);
		Assert.Equal(Loadout.DefaultKit, Loadout.Sanitize(Loadout.DefaultKit, Parts));
	}

	/// <summary>
	/// A kit's armour is exactly one layer (docs/ARMOUR_LAYERS.md §2): the validator refuses any
	/// other set of pieces, and sanitizing wears the layer the vest names, whole — the pieces a
	/// kit written before the layers had are replaced by its vest's layer.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None, BodyArmourTier.Light)]      // the old default: no vest
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.Neck, BodyArmourTier.Medium)]   // a medium vest without its modules
	[InlineData(BodyArmourTier.None, BodyArmourTier.Heavy, ArmourModules.None, BodyArmourTier.Heavy)]     // a heavy vest without its helmet
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Light, ArmourModules.All, BodyArmourTier.Light)]     // a light vest with everything else
	[InlineData(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None, BodyArmourTier.Light)]      // nothing at all
	public void ArmourThatIsNotALayer_IsRefused_AndSanitizedToItsVestsLayer(BodyArmourTier helmet,
		BodyArmourTier vest, ArmourModules modules, BodyArmourTier layer)
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Helmet = helmet;
		kit.Armour = vest;
		kit.Modules = modules;
		Assert.False(Loadout.IsValid(kit, Parts));
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));

		LoadoutSelection sane = Loadout.Sanitize(kit, Parts);
		Assert.Equal(ArmourLayers.Wear(Loadout.DefaultKit, layer), sane);
		Assert.Equal(KitRefusal.None, Loadout.Check(sane, Parts));
	}

	[Fact]
	public void EachLayer_WornWhole_IsAValidKit()
	{
		foreach (BodyArmourTier layer in ArmourLayers.All)
		{
			LoadoutSelection kit = ArmourLayers.Wear(Loadout.DefaultKit, layer);
			Assert.True(Loadout.IsValid(kit, Parts), ArmourLayers.NameOf(layer));
			Assert.Equal(kit, Loadout.Sanitize(kit, Parts));
			Assert.Equal(layer, ArmourLayers.LayerOf(kit));
		}
	}

	[Fact]
	public void TheV2Fields_TakePartInAKitsEquality()
	{
		LoadoutSelection a = Loadout.DefaultKit;
		LoadoutSelection b = a;
		b.Rig[Rig.W6] = RigItem.Empty;
		Assert.NotEqual(a, b);
		b = a;
		b.Modules = ArmourModules.Neck;
		Assert.NotEqual(a, b);
		b = a;
		b.Build.Stock = PrimaryBuild.StockStandard;
		Assert.NotEqual(a, b);
		Assert.Equal(Loadout.DefaultKit, a);
		Assert.Equal(Loadout.DefaultKit.GetHashCode(), a.GetHashCode());
	}
}
