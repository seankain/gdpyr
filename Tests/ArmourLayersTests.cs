using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The three armour layers a kit chooses from (Scripts/Sim/ArmourLayers.cs,
/// docs/ARMOUR_LAYERS.md §2, §4): what each wears, weighs and spells, and what each does to the
/// sprint, the slide and the stamina drain — light quickest, heavy slowest.
/// </summary>
public class ArmourLayersTests
{
	[Fact]
	public void ThereAreThreeLayers_LightMediumHeavy_LightTheDefault()
	{
		Assert.Equal(new[] { BodyArmourTier.Light, BodyArmourTier.Medium, BodyArmourTier.Heavy }, ArmourLayers.All);
		Assert.Equal(new[] { "light", "medium", "heavy" }, ArmourLayers.Names);
		Assert.Equal(new[] { "LIGHT", "MEDIUM", "HEAVY" }, ArmourLayers.Labels);
		Assert.Equal(BodyArmourTier.Light, ArmourLayers.Default);

		Assert.False(ArmourLayers.IsLayer(BodyArmourTier.None));
		Assert.False(ArmourLayers.IsLayer((BodyArmourTier)4));
		for (int i = 0; i < ArmourLayers.All.Length; i++)
		{
			Assert.True(ArmourLayers.IsLayer(ArmourLayers.All[i]));
			Assert.Equal(i, ArmourLayers.IndexOf(ArmourLayers.All[i]));
			Assert.Equal(ArmourLayers.Names[i], ArmourLayers.NameOf(ArmourLayers.All[i]));
			Assert.Equal(ArmourLayers.Labels[i], ArmourLayers.LabelOf(ArmourLayers.All[i]));
		}

		// Anything that is not a layer reads as the default.
		Assert.Equal("light", ArmourLayers.NameOf(BodyArmourTier.None));
		Assert.Equal("light", ArmourLayers.NameOf((BodyArmourTier)200));
	}

	[Theory]
	[InlineData("light", BodyArmourTier.Light)]
	[InlineData("Medium", BodyArmourTier.Medium)]
	[InlineData("HEAVY", BodyArmourTier.Heavy)]
	public void ALayer_IsReadByItsName_InAnyCase(string name, BodyArmourTier layer)
	{
		Assert.True(ArmourLayers.TryParse(name, out BodyArmourTier read));
		Assert.Equal(layer, read);
	}

	[Theory]
	[InlineData("none")]
	[InlineData("")]
	[InlineData(null)]
	[InlineData("plate")]
	[InlineData("light ")]
	public void AnythingElse_IsNotALayer(string name)
	{
		Assert.False(ArmourLayers.TryParse(name, out BodyArmourTier read));
		Assert.Equal(ArmourLayers.Default, read);
	}

	/// <summary>
	/// What each layer wears (§2): light a standard helmet and a light vest; medium a standard
	/// helmet, a medium vest, the collar, the groin plate and the thigh guards; heavy the heavy
	/// helmet, the heavy vest and every module. Each covers what the one before it covers, and more.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.None, 4.4f)]
	[InlineData(BodyArmourTier.Medium, BodyArmourTier.Light, ArmourModules.Neck | ArmourModules.Groin | ArmourModules.Legs, 11.2f)]
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All, 18.4f)]
	public void EachLayer_WearsItsPieces_AndWeighsThem(BodyArmourTier layer, BodyArmourTier helmet,
		ArmourModules modules, float kg)
	{
		Assert.Equal(helmet, ArmourLayers.HelmetOf(layer));
		Assert.Equal(modules, ArmourLayers.ModulesOf(layer));
		Assert.Equal(kg, ArmourLayers.WeightKg(layer), 4);

		ArmourSet pieces = ArmourLayers.ArmourOf(layer);
		Assert.Equal(helmet, pieces.Helmet.Tier);
		Assert.Equal(layer, pieces.Vest.Tier);
		Assert.Equal(modules, pieces.Modules);
		Assert.Equal(BodyArmour.MaxPoints(HitRegion.Torso, layer), pieces.Vest.Points);
		Assert.Equal(BodyArmour.MaxPoints(HitRegion.Head, helmet), pieces.Helmet.Points);
	}

	[Fact]
	public void EachLayer_CoversWhatTheOneBeforeItCovers_AndWeighsMore()
	{
		for (int i = 1; i < ArmourLayers.All.Length; i++)
		{
			BodyArmourTier lighter = ArmourLayers.All[i - 1];
			BodyArmourTier heavier = ArmourLayers.All[i];
			Assert.Equal(ArmourLayers.ModulesOf(lighter), ArmourLayers.ModulesOf(lighter) & ArmourLayers.ModulesOf(heavier));
			Assert.True(ArmourLayers.WeightKg(heavier) > ArmourLayers.WeightKg(lighter));
			Assert.True(ArmourLayers.HelmetOf(heavier) >= ArmourLayers.HelmetOf(lighter));
		}
	}

	[Fact]
	public void WearingALayer_SetsItsPieces_AndLeavesTheRestOfTheKit()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Rig = Rig.Of(2, 1, 2);
		kit.Build = PrimaryBuild.Marksman;

		foreach (BodyArmourTier layer in ArmourLayers.All)
		{
			LoadoutSelection worn = ArmourLayers.Wear(kit, layer);
			Assert.Equal(layer, worn.Armour);
			Assert.Equal(ArmourLayers.HelmetOf(layer), worn.Helmet);
			Assert.Equal(ArmourLayers.ModulesOf(layer), worn.Modules);
			Assert.Equal(kit.Rig, worn.Rig);
			Assert.Equal(kit.Build, worn.Build);
			Assert.True(ArmourLayers.IsWorn(worn));
			Assert.Equal(layer, ArmourLayers.LayerOf(worn));
		}

		// Anything that is not a layer wears the default.
		Assert.Equal(ArmourLayers.Wear(kit, ArmourLayers.Default), ArmourLayers.Wear(kit, BodyArmourTier.None));
		Assert.Equal(ArmourLayers.Wear(kit, ArmourLayers.Default), ArmourLayers.Wear(kit, (BodyArmourTier)9));
	}

	[Fact]
	public void PiecesThatAreNoLayers_AreNotWorn_AndReadAsTheirVestsLayer()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Modules = ArmourModules.Neck;
		Assert.False(ArmourLayers.IsWorn(kit));
		Assert.Equal(BodyArmourTier.Light, ArmourLayers.LayerOf(kit));

		kit = ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Heavy);
		kit.Helmet = BodyArmourTier.Light;
		Assert.False(ArmourLayers.IsWorn(kit));
		Assert.Equal(BodyArmourTier.Heavy, ArmourLayers.LayerOf(kit));

		// No vest — a kit written before the layers — is the default layer.
		kit.Armour = BodyArmourTier.None;
		Assert.False(ArmourLayers.IsWorn(kit));
		Assert.Equal(ArmourLayers.Default, ArmourLayers.LayerOf(kit));
	}

	[Fact]
	public void ASetsLayer_IsItsVestsTier_KeptWhenTheVestIsSpent()
	{
		ArmourSet set = ArmourLayers.ArmourOf(BodyArmourTier.Medium);
		Assert.Equal(BodyArmourTier.Medium, ArmourLayers.LayerOf(set));
		set.Vest.Points = 0;
		Assert.Equal(BodyArmourTier.Medium, ArmourLayers.LayerOf(set));
		Assert.Equal(ArmourLayers.Default, ArmourLayers.LayerOf(default(ArmourSet)));
	}

	[Fact]
	public void TheirPieces_AreSaidInWords()
	{
		Assert.Equal("standard helmet · light vest", ArmourLayers.DescribePieces(BodyArmourTier.Light));
		Assert.Equal("standard helmet · medium vest · neck · groin · legs", ArmourLayers.DescribePieces(BodyArmourTier.Medium));
		Assert.Equal("heavy helmet · heavy vest · neck · arms · groin · legs", ArmourLayers.DescribePieces(BodyArmourTier.Heavy));
		Assert.Equal("no armour", ArmourLayers.DescribePieces(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None));
		Assert.Equal("standard helmet", ArmourLayers.DescribePieces(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None));
	}

	/// <summary>
	/// §4: light sprints 10 % over the authored speed, starts a slide 20 % faster and slides 40 %
	/// longer, and drains the meter 30 % slower; medium is the reference; heavy sprints 15 % under
	/// it, slides a fifth shorter and drains 60 % faster.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, 1.10f, 1.20f, 1.40f, 0.70f)]
	[InlineData(BodyArmourTier.Medium, 1.00f, 1.00f, 1.00f, 1.00f)]
	[InlineData(BodyArmourTier.Heavy, 0.85f, 1.00f, 0.80f, 1.60f)]
	public void EachLayer_MovesAsSection4Says(BodyArmourTier layer, float sprint, float boost, float length, float drain)
	{
		Assert.Equal(sprint, ArmourLayers.SprintFactor(layer));
		Assert.Equal(boost, ArmourLayers.SlideBoost(layer));
		Assert.Equal(length, ArmourLayers.SlideLength(layer));
		Assert.Equal(drain, ArmourLayers.DrainFactor(layer));
	}

	[Fact]
	public void TheLighterTheLayer_TheFasterTheSprint_TheLongerTheSlide_TheSlowerTheDrain()
	{
		for (int i = 1; i < ArmourLayers.All.Length; i++)
		{
			BodyArmourTier lighter = ArmourLayers.All[i - 1];
			BodyArmourTier heavier = ArmourLayers.All[i];
			Assert.True(ArmourLayers.SprintFactor(lighter) > ArmourLayers.SprintFactor(heavier));
			Assert.True(ArmourLayers.SlideBoost(lighter) >= ArmourLayers.SlideBoost(heavier));
			Assert.True(ArmourLayers.SlideLength(lighter) > ArmourLayers.SlideLength(heavier));
			Assert.True(ArmourLayers.DrainFactor(lighter) < ArmourLayers.DrainFactor(heavier));
		}

		// The light layer's bonuses are each a tenth or more; the heavy layer's sprint is slower.
		Assert.True(ArmourLayers.SprintFactor(BodyArmourTier.Light) >= 1.10f);
		Assert.True(ArmourLayers.SlideBoost(BodyArmourTier.Light) * ArmourLayers.SlideLength(BodyArmourTier.Light) >= 1.5f);
		Assert.True(ArmourLayers.SprintFactor(BodyArmourTier.Heavy) < 1f);
	}

	/// <summary>
	/// The authored sprint (8 m/s) on the default kit's equipment in each layer: light 8.8 m/s,
	/// medium 6.9, heavy 4.9 — the weight line and the layer's factor together — and the slide
	/// each of them starts, which the heavy layer, under the slide's 6 m/s, does not.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, 8.8f, true)]
	[InlineData(BodyArmourTier.Medium, 6.912f, true)]
	[InlineData(BodyArmourTier.Heavy, 4.896f, false)]
	public void OnTheDefaultKit_EachLayersSprint(BodyArmourTier layer, float sprint, bool slides)
	{
		PrimaryParts parts = PrimaryParts.Plan;
		LoadoutSelection kit = ArmourLayers.Wear(Loadout.DefaultKit, layer);
		float scale = Loadout.SpeedScale(Loadout.WeightKg(kit, parts), Loadout.ReferenceKg(parts));
		float speed = 8f * scale * ArmourLayers.SprintFactor(layer);
		Assert.Equal(sprint, speed, 3);
		Assert.Equal(slides, speed > 6f);
	}

	/// <summary>
	/// No heavy kit slides with the authored speeds (docs/ARMOUR_LAYERS.md §4.2): the lightest
	/// one — no primary, an empty rig, 2.0 kg of equipment and 18.4 kg of armour — sprints at
	/// 8 × 0.876 × 0.85 = 5.957 m/s, under the 6 m/s a slide needs. Pinned because it is close:
	/// 0.3 kg less of it would slide.
	/// </summary>
	[Fact]
	public void NoHeavyKit_Slides_TheLightestSprintsUnderTheSlidesSixMetresASecond()
	{
		PrimaryParts parts = PrimaryParts.Plan;
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Build = PrimaryBuild.None;
		kit.Rig = Rig.Empty;
		kit = ArmourLayers.Wear(kit, BodyArmourTier.Heavy);

		Assert.Equal(KitRefusal.None, Loadout.Check(kit, parts));
		Assert.Equal(2.0f, Loadout.EquipmentKg(kit, parts), 3);
		Assert.Equal(20.4f, Loadout.WeightKg(kit, parts), 3);

		float speed = 8f * Loadout.SpeedScale(Loadout.WeightKg(kit, parts), Loadout.ReferenceKg(parts))
			* ArmourLayers.SprintFactor(BodyArmourTier.Heavy);
		Assert.Equal(5.957f, speed, 3);
		Assert.True(speed < 6f);
	}

	/// <summary>
	/// Every light kit slides (docs/ARMOUR_LAYERS.md §4.2): its slowest sprint, at the weight
	/// line's floor, is 8 × 0.70 × 1.10 = 6.16 m/s, over the 6 m/s a slide needs.
	/// </summary>
	[Fact]
	public void EveryLightKit_Slides_EvenAtTheWeightLinesFloor()
	{
		float slowest = 8f * Loadout.MinSpeedScale * ArmourLayers.SprintFactor(BodyArmourTier.Light);
		Assert.Equal(6.16f, slowest, 3);
		Assert.True(slowest > 6f);
	}

	[Fact]
	public void TheDefaultKitsLayer_IsLight()
	{
		Assert.Equal(BodyArmourTier.Light, ArmourLayers.LayerOf(Loadout.DefaultKit));
		Assert.True(ArmourLayers.IsWorn(Loadout.DefaultKit));
		Assert.Equal(Array.IndexOf(ArmourLayers.All, ArmourLayers.Default), ArmourLayers.IndexOf(ArmourLayers.Default));
	}
}
