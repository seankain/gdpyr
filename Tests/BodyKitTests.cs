using System.Linq;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What a player's body wears and carries (Scripts/Sim/BodyKit.cs, docs/LOADOUT_V2.md §11 LR8, #134):
/// each armour piece in its protection class from the kit, the rig's pouches as their items — a
/// primary spare as the build's kind, a drum once across its chest pair — and the build as its model.
/// </summary>
public class BodyKitTests
{
	/// <summary>The default kit wears the light layer (docs/ARMOUR_LAYERS.md §2): a standard helmet and a light vest.</summary>
	[Fact]
	public void TheDefaultKit_WearsTheLightLayer_AStandardHelmetAndALightVest()
	{
		BodyKit body = BodyKit.Of(Loadout.DefaultKit);

		Assert.Equal(1, body.ClassOf(BodyPiece.Helmet));
		Assert.Equal(1, body.ClassOf(BodyPiece.Vest));
		Assert.All(BodyKit.Pieces.Where(p => p is not (BodyPiece.Helmet or BodyPiece.Vest)),
			p => Assert.Equal(0, body.ClassOf(p)));
		Assert.Equal(PrimaryBuild.Default.Platform, body.Build.Platform);
	}

	/// <summary>
	/// Each layer is drawn as the pieces it is (docs/ARMOUR_LAYERS.md §2): medium adds the
	/// collar, the groin plate and both thigh guards to a medium vest; heavy is the heavy helmet,
	/// the heavy vest and every module.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, 1, 1, new BodyPiece[0])]
	[InlineData(BodyArmourTier.Medium, 1, 2, new[] { BodyPiece.Neck, BodyPiece.Groin, BodyPiece.ThighLeft, BodyPiece.ThighRight })]
	[InlineData(BodyArmourTier.Heavy, 3, 3, new[] { BodyPiece.Neck, BodyPiece.ArmLeft, BodyPiece.ArmRight, BodyPiece.Groin,
		BodyPiece.ThighLeft, BodyPiece.ThighRight })]
	public void EachLayer_IsDrawnAsItsPieces(BodyArmourTier layer, int helmet, int vest, BodyPiece[] modules)
	{
		BodyKit body = BodyKit.Of(ArmourLayers.Wear(Loadout.DefaultKit, layer));

		Assert.Equal(helmet, body.ClassOf(BodyPiece.Helmet));
		Assert.Equal(vest, body.ClassOf(BodyPiece.Vest));
		Assert.All(BodyKit.Pieces.Where(p => p is not (BodyPiece.Helmet or BodyPiece.Vest)),
			p => Assert.Equal(modules.Contains(p) ? 1 : 0, body.ClassOf(p)));
	}

	[Fact]
	public void EachPiece_IsDrawnInItsProtectionClass()
	{
		var kit = Loadout.DefaultKit;
		kit.Helmet = BodyArmourTier.Heavy;
		kit.Armour = BodyArmourTier.Medium;
		kit.Modules = ArmourModules.All;
		BodyKit body = BodyKit.Of(kit);

		Assert.Equal(3, body.ClassOf(BodyPiece.Helmet));
		Assert.Equal(2, body.ClassOf(BodyPiece.Vest));
		foreach (BodyPiece module in new[] { BodyPiece.Neck, BodyPiece.ArmLeft, BodyPiece.ArmRight, BodyPiece.Groin,
			BodyPiece.ThighLeft, BodyPiece.ThighRight })
		{
			Assert.Equal(1, body.ClassOf(module));
		}

		Assert.Equal(HitRegion.Arms, BodyKit.RegionOf(BodyPiece.ArmRight));
		Assert.Equal(HitRegion.Legs, BodyKit.RegionOf(BodyPiece.ThighLeft));

		kit.Modules = ArmourModules.Groin;
		body = BodyKit.Of(kit);
		Assert.Equal(1, body.ClassOf(BodyPiece.Groin));
		Assert.Equal(0, body.ClassOf(BodyPiece.ArmLeft));
		Assert.Equal(0, body.ClassOf(BodyPiece.Neck));
	}

	[Fact]
	public void AHelmetTierThereIsNoHelmetOf_IsNone()
	{
		Assert.Equal(0, new BodyKit(BodyArmourTier.Medium, BodyArmourTier.None, 0, Rig.Empty, PrimaryBuild.None)
			.ClassOf(BodyPiece.Helmet));
	}

	[Fact]
	public void TheDefaultRig_IsFiveMagazinesThreeGrenadesTwoPistolMagazines()
	{
		BodyKit body = BodyKit.Of(Loadout.DefaultKit);
		PouchItem[] pouches = Enumerable.Range(0, Rig.Slots).Select(body.Pouch).ToArray();

		Assert.Equal(new[] { PouchItem.Magazine, PouchItem.Magazine, PouchItem.Magazine, PouchItem.Magazine, PouchItem.Magazine,
			PouchItem.Grenade, PouchItem.Grenade, PouchItem.Grenade, PouchItem.PistolMagazine, PouchItem.PistolMagazine }, pouches);
		Assert.True(Enumerable.Range(0, Rig.Slots).All(body.HasPouch));
	}

	[Fact]
	public void ADrum_IsOnePouchAcrossItsChestPair()
	{
		var kit = WeaponKit(PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticMedium, PrimaryBuild.MagazineDrum), Rig.Of(RigItem.Primary, RigItem.Primary, RigItem.Grenade));
		BodyKit body = BodyKit.Of(kit);

		Assert.Equal(PouchItem.Drum, body.Pouch(Rig.C1));
		Assert.Equal(PouchItem.DrumSpan, body.Pouch(Rig.C2));
		Assert.True(body.HasPouch(Rig.C1));
		Assert.False(body.HasPouch(Rig.C2));
		Assert.Equal(PouchItem.Grenade, body.Pouch(Rig.C3));
		Assert.False(body.HasPouch(Rig.C4));
	}

	[Fact]
	public void APumpsSpares_AreShellCarriers()
	{
		BodyKit body = BodyKit.Of(WeaponKit(PrimaryBuild.Hesh, Rig.Of(RigItem.Primary, RigItem.Empty, RigItem.Primary)));

		Assert.Equal(PouchItem.ShellCarrier, body.Pouch(Rig.C1));
		Assert.Equal(PouchItem.None, body.Pouch(Rig.C2));
		Assert.Equal(PouchItem.ShellCarrier, body.Pouch(Rig.C3));
	}

	[Fact]
	public void TheSameKitInAnotherStartMode_IsTheSameBody()
	{
		var semi = Loadout.DefaultKit;
		semi.Build.StartMode = FireMode.Semi;

		Assert.Equal(BodyKit.Of(Loadout.DefaultKit), BodyKit.Of(semi));
		Assert.NotEqual(BodyKit.Of(Loadout.DefaultKit), BodyKit.Of(WeaponKit(PrimaryBuild.Marksman, Loadout.DefaultKit.Rig)));
		Assert.NotEqual(BodyKit.Bare, BodyKit.Of(Loadout.DefaultKit));
	}

	private static LoadoutSelection WeaponKit(PrimaryBuild build, Rig rig)
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Build = build;
		kit.Rig = rig;
		return kit;
	}
}
