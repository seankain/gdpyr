using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Which parts a build is drawn from (Scripts/Sim/WeaponModel.cs, docs/LOADOUT_V2.md §11 LR8): the
/// names tools/blender/rifle.py and pump.py give the meshes, made from the parts table's own names;
/// each part after the one it plugs into; the rig and the sights' clip a build is held with. Whether
/// the scenes have every part and socket is the engine checks' (RifleModelChecks, PumpModelChecks).
/// </summary>
public class WeaponModelTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	private static List<ModelPart> PartsOf(in PrimaryBuild build)
	{
		var list = new List<ModelPart>();
		Assert.True(WeaponModel.TryParts(build, Parts, list));
		return list;
	}

	[Fact]
	public void TheDefaultBuild_IsItsFiveParts()
	{
		List<ModelPart> parts = PartsOf(PrimaryBuild.Default);

		Assert.Equal(new[] { "receiver_556", "barrel_556_standard", "stock_telescoping", "optic_reflex", "magazine_556_standard" },
			parts.Select(p => p.Node));
		Assert.Equal(-1, parts[0].Parent);
		Assert.All(parts.Skip(1), p => Assert.Equal(0, p.Parent));
		Assert.Equal(new[] { "", "socket_barrel", "socket_stock", "socket_optic", "socket_magazine" }, parts.Select(p => p.Socket));
		Assert.Equal(ModelBone.Magazine, parts[4].Bone);
		Assert.All(parts.Take(4), p => Assert.Equal(ModelBone.Weapon, p.Bone));
	}

	[Fact]
	public void IronSights_AddAPostOnTheBarrel()
	{
		List<ModelPart> parts = PartsOf(PrimaryBuild.Rifle(PrimaryBuild.Receiver300, PrimaryBuild.BarrelCompact,
			PrimaryBuild.StockNone, PrimaryBuild.OpticIron, PrimaryBuild.MagazineStandard));

		Assert.Equal("optic_iron", parts[3].Node);
		ModelPart post = parts[^1];
		Assert.Equal("front_sight", post.Node);
		Assert.Equal("barrel_300_compact", parts[post.Parent].Node);
		Assert.Equal("socket_front_sight", post.Socket);
		Assert.Equal("stock_none", parts[2].Node);
	}

	[Fact]
	public void TheMarksmanBuild_NamesTheReceiversOwnBarrelAndMagazine()
	{
		List<ModelPart> parts = PartsOf(PrimaryBuild.Marksman);

		Assert.Equal(new[] { "receiver_308", "barrel_308_marksman", "stock_standard", "optic_sniper", "magazine_308_standard" },
			parts.Select(p => p.Node));
		Assert.Equal("aim_sniper", WeaponModel.AimClip(PrimaryBuild.Marksman, Parts));
		Assert.Equal("aim_fire_sniper", WeaponModel.AimFireClip(PrimaryBuild.Marksman, Parts));
		Assert.Equal("res://Models/Weapons/rifle/rifle_308_fp.glb", WeaponModel.ViewmodelScene(PrimaryBuild.Marksman, Parts));
	}

	[Fact]
	public void APump_HangsItsTubeOnTheBarrelsRingForIt()
	{
		List<ModelPart> parts = PartsOf(PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelLong,
			PrimaryBuild.StockPistolGrip, PrimaryBuild.TubeShort));

		Assert.Equal(new[] { "receiver_12ga", "barrel_12ga_long", "stock_pistol_grip", "tube_12ga_short", "forend_12ga", "shell_12ga" },
			parts.Select(p => p.Node));
		Assert.Equal(1, parts[3].Parent);
		Assert.Equal("socket_tube_short", parts[3].Socket);
		Assert.Equal(ModelBone.Forend, parts[4].Bone);
		Assert.Equal(ModelBone.Shell, parts[5].Bone);
		Assert.True(parts[5].ViewmodelOnly);
		Assert.Equal("aim", WeaponModel.AimClip(PrimaryBuild.DefaultPump, Parts));
		Assert.Equal("res://Models/Weapons/pump/pump_hesh_fp.glb", WeaponModel.ViewmodelScene(PrimaryBuild.Hesh, Parts));
	}

	[Fact]
	public void TheCompactBarrelWithTheFullTube_AsksForASocketTheRulesGiveItNone()
	{
		var build = PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, PrimaryBuild.BarrelCompact, PrimaryBuild.StockFull,
			PrimaryBuild.TubeFull);
		Assert.Equal(BuildFault.ShortTubeOnly, PrimaryBuild.Check(build, Parts));

		List<ModelPart> parts = PartsOf(build);
		Assert.Equal("barrel_hesh_compact", parts[parts[3].Parent].Node);
		Assert.Equal("socket_tube_full", parts[3].Socket);
	}

	[Fact]
	public void EveryBuild_IsListedOnce_ReceiverFirst_EachAfterItsParent()
	{
		var rifles = WeaponModel.Every(Platform.Rifle, Parts).ToList();
		var pumps = WeaponModel.Every(Platform.Pump, Parts).ToList();
		Assert.Equal(4 * 3 * 3 * 4 * 3, rifles.Count);
		Assert.Equal(2 * 3 * 2 * 2, pumps.Count);
		Assert.Equal(432, rifles.Count(b => PrimaryBuild.IsValid(b, Parts)));
		Assert.Equal(20, pumps.Count(b => PrimaryBuild.IsValid(b, Parts)));

		var names = new HashSet<string>();
		foreach (PrimaryBuild build in rifles.Concat(pumps))
		{
			List<ModelPart> parts = PartsOf(build);
			Assert.Equal(-1, parts[0].Parent);
			for (int i = 1; i < parts.Count; i++)
			{
				Assert.InRange(parts[i].Parent, 0, i - 1);
				Assert.StartsWith("socket_", parts[i].Socket);
			}

			names.UnionWith(parts.Select(p => p.Node));
		}

		// Four receivers, three barrels and three magazines a receiver, three stocks, four optics and
		// the post; two pump receivers, three barrels and two tubes a receiver, two stocks, a forend
		// and a shell a receiver.
		Assert.Equal(4 + 12 + 12 + 3 + 4 + 1 + 2 + 6 + 4 + 2 + 2 + 2, names.Count);
	}

	[Fact]
	public void NoPrimaryOrAnUnknownPart_HasNoModel()
	{
		var list = new List<ModelPart> { new("x", -1, "") };
		Assert.False(WeaponModel.TryParts(PrimaryBuild.None, Parts, list));
		Assert.Empty(list);
		var unknown = PrimaryBuild.Default;
		unknown.Optic = 9;
		Assert.False(WeaponModel.TryParts(unknown, Parts, list));
		Assert.Null(WeaponModel.ViewmodelScene(PrimaryBuild.None, Parts));
	}

	[Fact]
	public void EveryReceiversRig_IsListedOnce()
	{
		Assert.Equal(new[]
		{
			"res://Models/Weapons/rifle/rifle_556_fp.glb", "res://Models/Weapons/rifle/rifle_300_fp.glb",
			"res://Models/Weapons/rifle/rifle_308_fp.glb", "res://Models/Weapons/rifle/rifle_50_fp.glb",
			"res://Models/Weapons/pump/pump_12ga_fp.glb", "res://Models/Weapons/pump/pump_hesh_fp.glb",
		}, WeaponModel.ViewmodelScenes(Parts));
	}

	[Fact]
	public void TheModelKey_IgnoresTheStartMode()
	{
		var semi = PrimaryBuild.Default;
		semi.StartMode = FireMode.Semi;
		Assert.Equal(WeaponModel.ModelKey(PrimaryBuild.Default), WeaponModel.ModelKey(semi));
	}
}
