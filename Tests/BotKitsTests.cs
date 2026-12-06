using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What a ground bot carries (docs/LOADOUT_V2.md §8, D68 (a), D70 (a)): its roster slot's
/// role's build, in the role's kit or in the default kit — what each role holds, weighs
/// and lets it move at, against the plan's table (§4.4, T8 of <c>kit_model.py</c>).
/// </summary>
public class BotKitsTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	private static float Reference => Loadout.ReferenceKg(Parts);

	/// <summary>
	/// §4.4's role kits, each in an armour layer (docs/ARMOUR_LAYERS.md §5): the rifleman and the
	/// marksman light, for the sprint and the slide, anti-armour medium. Against the 14.2 kg
	/// default kit the rifleman is a little quicker, the marksman a little slower and anti-armour
	/// a fifth slower, and each drains its stamina as its layer and its equipment say.
	/// </summary>
	[Theory]
	[InlineData(BotRole.Rifleman, 4, 2, 2, BodyArmourTier.Light, 13.30f, 1.02f, 120, 67)]
	[InlineData(BotRole.Marksman, 5, 1, 2, BodyArmourTier.Light, 15.94f, 0.97f, 50, 75)]
	[InlineData(BotRole.AntiArmour, 3, 2, 2, BodyArmourTier.Medium, 24.15f, 0.80f, 6, 113)]
	public void EachRole_CarriesItsPlannedKit(BotRole role, int spares, int grenades, int pistol, BodyArmourTier layer,
		float kg, float scale, int spareRounds, int drain)
	{
		LoadoutSelection kit = BotKitNames.KitFor(BotKits.Role, role, Loadout.DefaultKit);
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);

		Assert.Equal(BotKitNames.BuildOf(role), kit.Build);
		Assert.Equal(spares, counts.Primary);
		Assert.Equal(grenades, counts.Grenades);
		Assert.Equal(pistol, counts.Pistol);
		Assert.Equal(layer, ArmourLayers.LayerOf(kit));
		Assert.Equal(ArmourLayers.Wear(kit, layer), kit);

		// The weight to 0.005 kg, the scale to two decimals.
		float weight = Loadout.WeightKg(kit, Parts);
		Assert.InRange(weight, kg - 0.005f, kg + 0.005f);
		Assert.Equal(scale, MathF.Round(Loadout.SpeedScale(weight, Reference), 2), 3);
		Assert.Equal(spareRounds, Loadout.PrimaryReserve(kit, Parts));
		Assert.Equal(drain, Loadout.MobilityOf(kit, Parts, Loadout.ReferenceEquipmentKg(Parts)).StaminaDrain);

		// A kit the locker's validator would take as it is, so a bot is never in one a
		// person could not choose.
		Assert.Equal(KitRefusal.None, Loadout.Check(kit, Parts));
	}

	[Fact]
	public void TheBuilds_AreTheDefaultTheMarksmanAndTheHeshPump()
	{
		Assert.Equal(PrimaryBuild.Default, BotKitNames.BuildOf(BotRole.Rifleman));
		Assert.Equal(PrimaryBuild.Marksman, BotKitNames.BuildOf(BotRole.Marksman));
		Assert.Equal(PrimaryBuild.Hesh, BotKitNames.BuildOf(BotRole.AntiArmour));

		// The marksman fires semi and the HESH pump has no selector: only the rifleman's build
		// fires bursts (§8).
		Assert.Equal(FireMode.Semi, PrimaryBuild.Marksman.StartMode);
		Assert.Equal(FireMode.Auto, PrimaryBuild.Default.StartMode);
		Assert.True(PrimaryBuild.Stats(PrimaryBuild.Hesh, Parts).Explosive);
	}

	[Fact]
	public void TheHeaviestRoleKit_IsAboveTheSpeedFloor()
	{
		// docs/LOADOUT.md L4: a scenario whose claims wait on ground bots walking is sized
		// for the floor, 0.70; anti-armour's 24.2 kg, 0.80, is the slowest a bot is in either.
		foreach (BotRole role in Enum.GetValues<BotRole>())
		{
			LoadoutSelection kit = BotKitNames.KitFor(BotKits.Role, role, Loadout.DefaultKit);
			Assert.True(Loadout.SpeedScale(Loadout.WeightKg(kit, Parts), Reference) > Loadout.MinSpeedScale);
		}
	}

	[Theory]
	[InlineData(BotRole.Rifleman)]
	[InlineData(BotRole.Marksman)]
	[InlineData(BotRole.AntiArmour)]
	public void TheDefaultKits_AreTheDefaultKitWithTheRolesBuild(BotRole role)
	{
		// What a legacy bot carries (D70 (a)): the default rig and the default kit's light
		// layer, the spares converted where they sit — five magazines, or five shell carriers.
		LoadoutSelection kit = BotKitNames.KitFor(BotKits.Default, role, Loadout.DefaultKit);

		Assert.Equal(BotKitNames.BuildOf(role), kit.Build);
		Assert.Equal(Loadout.DefaultKit.Rig, kit.Rig);
		Assert.Equal(BodyArmourTier.Light, kit.Helmet);
		Assert.Equal(BodyArmourTier.Light, kit.Armour);
		Assert.Equal(ArmourModules.None, kit.Modules);
		Assert.Equal(KitRefusal.None, Loadout.Check(kit, Parts));
	}

	[Fact]
	public void TheDefaultKits_AreWhatTheOldFormGaveLegacyBots()
	{
		// Before LR9 the director handed legacy bots the default kit's pouches with the slot's
		// old primary, mapped by the old form (Loadout.FromV1): LR9 changes none of them.
		var v1 = new LoadoutSelection { Magazines = Loadout.DefaultMagazines, Grenades = Loadout.DefaultGrenades };
		foreach (BotRole role in Enum.GetValues<BotRole>())
		{
			LoadoutSelection old = Loadout.FromV1(v1, BotKitNames.BuildOf(role));
			LoadoutSelection now = BotKitNames.KitFor(BotKits.Default, role, Loadout.DefaultKit);
			Assert.Equal(old.Rig, now.Rig);
			Assert.Equal(old.Helmet, now.Helmet);
			Assert.Equal(old.Armour, now.Armour);
			Assert.Equal(old.Build, now.Build);
		}
	}

	[Fact]
	public void EveryRolesKit_IsADifferentTradeFromTheDefault()
	{
		// Each carries fewer spares and grenades than the default rig's eight, and anti-armour
		// wears the medium layer. Nothing here is the default kit under another name.
		foreach (BotRole role in Enum.GetValues<BotRole>())
		{
			LoadoutSelection kit = BotKitNames.KitFor(BotKits.Role, role, Loadout.DefaultKit);
			Assert.NotEqual(BotKitNames.KitFor(BotKits.Default, role, Loadout.DefaultKit), kit);
			RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
			Assert.True(counts.Primary + counts.Grenades < 8);
		}
	}

	[Theory]
	[InlineData(0, BotRole.Rifleman)]
	[InlineData(1, BotRole.Marksman)]
	[InlineData(2, BotRole.AntiArmour)]
	[InlineData(3, BotRole.Marksman)]
	[InlineData(4, BotRole.Rifleman)]
	[InlineData(5, BotRole.AntiArmour)]
	public void SixRosterSlots_AreTwoOfEachRole(int slot, BotRole role)
	{
		Assert.Equal(role, BotKitNames.RoleOf(slot));
	}

	[Fact]
	public void TheLockerRunner_AsksForTheAntiArmourKit()
	{
		Assert.Equal(BotKitNames.RoleKit(BotRole.AntiArmour), BotKitNames.RunnerKit(BotKits.Role, Loadout.DefaultKit));
		Assert.Equal(PrimaryBuild.Hesh, BotKitNames.RunnerKit(BotKits.Default, Loadout.DefaultKit).Build);
	}

	[Fact]
	public void EachRole_HasAName()
	{
		Assert.Equal("rifleman", BotKitNames.Name(BotRole.Rifleman));
		Assert.Equal("marksman", BotKitNames.Name(BotRole.Marksman));
		Assert.Equal("anti-armour", BotKitNames.Name(BotRole.AntiArmour));
	}
}
