using System;
using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Which bone of a rig is which humanoid slot (Scripts/Sim/HumanoidBones.cs), for the three rigs the
/// game draws: the mannequin's names, Meshy's and Mixamo's — as the imported skeletons list them
/// (docs/CHARACTER_MODELS.md §2).
/// </summary>
public class HumanoidBonesTests
{
	/// <summary>UAL1_Standard.glb's skeleton as Godot imports it, fingers and leaves included, in its order.</summary>
	public static readonly string[] Mannequin =
	{
		"root", "pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "Head", "clavicle_l", "upperarm_l",
		"lowerarm_l", "hand_l", "index_01_l", "index_02_l", "index_03_l", "index_04_leaf_l", "middle_01_l",
		"middle_02_l", "middle_03_l", "middle_04_leaf_l", "pinky_01_l", "pinky_02_l", "pinky_03_l", "pinky_04_leaf_l",
		"ring_01_l", "ring_02_l", "ring_03_l", "ring_04_leaf_l", "thumb_01_l", "thumb_02_l", "thumb_03_l",
		"thumb_04_leaf_l", "clavicle_r", "upperarm_r", "lowerarm_r", "hand_r", "index_01_r", "index_02_r",
		"index_03_r", "index_04_leaf_r", "middle_01_r", "middle_02_r", "middle_03_r", "middle_04_leaf_r",
		"pinky_01_r", "pinky_02_r", "pinky_03_r", "pinky_04_leaf_r", "ring_01_r", "ring_02_r", "ring_03_r",
		"ring_04_leaf_r", "thumb_01_r", "thumb_02_r", "thumb_03_r", "thumb_04_leaf_r", "thigh_l", "calf_l",
		"foot_l", "ball_l", "ball_leaf_l", "thigh_r", "calf_r", "foot_r", "ball_r", "ball_leaf_r",
	};

	/// <summary>cyborg_partisan.fbx's skeleton as Godot imports it, in its order.</summary>
	public static readonly string[] Partisan =
	{
		"Hips", "Spine02", "Spine01", "Spine", "neck", "Head", "head_end", "headfront", "LeftShoulder", "LeftArm",
		"LeftForeArm", "LeftHand", "RightShoulder", "RightArm", "RightForeArm", "RightHand", "LeftUpLeg", "LeftLeg",
		"LeftFoot", "LeftToeBase", "RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
	};

	/// <summary>CyborgAssault.fbx's skeleton as Godot imports it: the colon of <c>mixamorig:</c> made an underscore.</summary>
	public static readonly string[] Assault =
	{
		"mixamorig_Hips", "mixamorig_Spine", "mixamorig_Spine1", "mixamorig_Spine2", "mixamorig_Neck",
		"mixamorig_Head", "mixamorig_HeadTop_End", "headfront", "mixamorig_LeftShoulder", "mixamorig_LeftArm",
		"mixamorig_LeftForeArm", "mixamorig_LeftHand", "mixamorig_RightShoulder", "mixamorig_RightArm",
		"mixamorig_RightForeArm", "mixamorig_RightHand", "mixamorig_LeftUpLeg", "mixamorig_LeftLeg",
		"mixamorig_LeftFoot", "mixamorig_LeftToeBase", "mixamorig_RightUpLeg", "mixamorig_RightLeg",
		"mixamorig_RightFoot", "mixamorig_RightToeBase",
	};

	[Fact]
	public void TheMannequin_IsMatched_FingersAndRootLeftOut()
	{
		Assert.True(HumanoidBones.TryMatch(Mannequin, out int[] slots, out SkeletonNaming naming));
		Assert.Equal(SkeletonNaming.Ual, naming);
		Assert.Equal("pelvis", Mannequin[slots[(int)HumanoidSlot.Hips]]);
		Assert.Equal("spine_03", Mannequin[slots[(int)HumanoidSlot.UpperChest]]);
		Assert.Equal("hand_r", Mannequin[slots[(int)HumanoidSlot.RightHand]]);
		Assert.Equal("ball_l", Mannequin[slots[(int)HumanoidSlot.LeftToes]]);
		Assert.DoesNotContain(Array.IndexOf(Mannequin, "root"), slots);
		Assert.DoesNotContain(Array.IndexOf(Mannequin, "index_01_l"), slots);
	}

	[Fact]
	public void ThePartisan_IsMeshy_ItsSpineNumberedDownFromTheChest()
	{
		Assert.True(HumanoidBones.TryMatch(Partisan, out int[] slots, out SkeletonNaming naming));
		Assert.Equal(SkeletonNaming.Meshy, naming);

		// Hips → Spine02 → Spine01 → Spine: the lowest spine bone is Spine02.
		Assert.Equal("Spine02", Partisan[slots[(int)HumanoidSlot.Spine]]);
		Assert.Equal("Spine01", Partisan[slots[(int)HumanoidSlot.Chest]]);
		Assert.Equal("Spine", Partisan[slots[(int)HumanoidSlot.UpperChest]]);
		Assert.Equal("neck", Partisan[slots[(int)HumanoidSlot.Neck]]);
		Assert.Equal("LeftArm", Partisan[slots[(int)HumanoidSlot.LeftUpperArm]]);
		Assert.Equal("RightToeBase", Partisan[slots[(int)HumanoidSlot.RightToes]]);
	}

	[Fact]
	public void TheAssault_IsMixamo_WhetherItsPrefixHasAColonOrAnUnderscore()
	{
		Assert.True(HumanoidBones.TryMatch(Assault, out int[] slots, out SkeletonNaming naming));
		Assert.Equal(SkeletonNaming.Mixamo, naming);
		Assert.Equal("mixamorig_Spine", Assault[slots[(int)HumanoidSlot.Spine]]);
		Assert.Equal("mixamorig_Spine2", Assault[slots[(int)HumanoidSlot.UpperChest]]);

		string[] colons = Assault.Select(b => b.Replace("mixamorig_", "mixamorig:")).ToArray();
		Assert.True(HumanoidBones.TryMatch(colons, out int[] again, out naming));
		Assert.Equal(SkeletonNaming.Mixamo, naming);
		Assert.Equal(slots, again);
	}

	[Fact]
	public void ASkeletonMissingAnySlot_IsNotMatched()
	{
		foreach (string[] rig in new[] { Mannequin, Partisan, Assault })
		{
			Assert.True(HumanoidBones.TryMatch(rig, out int[] slots, out _));
			foreach (int bone in slots)
			{
				var without = rig.Where((_, i) => i != bone).ToArray();
				Assert.False(HumanoidBones.TryMatch(without, out _, out _), $"matched without {rig[bone]}");
			}
		}
	}

	[Fact]
	public void EverySlot_HasOneBone_AndNoBoneTwoSlots()
	{
		foreach (string[] rig in new[] { Mannequin, Partisan, Assault })
		{
			Assert.True(HumanoidBones.TryMatch(rig, out int[] slots, out _));
			Assert.Equal(HumanoidBones.SlotCount, slots.Length);
			Assert.Equal(slots.Length, slots.Distinct().Count());
		}
	}

	[Fact]
	public void Slots_AreNumberedParentFirst_AndATipHangsOffItsSlot()
	{
		foreach (HumanoidSlot slot in Enum.GetValues<HumanoidSlot>())
		{
			if (HumanoidBones.Parent(slot) is { } parent)
			{
				Assert.True(parent < slot, $"{slot}'s parent {parent} comes after it");
			}
			else
			{
				Assert.Equal(HumanoidSlot.Hips, slot);
			}

			if (HumanoidBones.Tip(slot) is { } tip)
			{
				Assert.Equal(slot, HumanoidBones.Parent(tip));
			}
		}
	}

	/// <summary>The slots' bones are each other's parents in every rig, as the slots say they are.</summary>
	[Fact]
	public void TheSlotTree_IsTheRigsTree()
	{
		var parents = new Dictionary<string, string>
		{
			["Spine02"] = "Hips", ["Spine01"] = "Spine02", ["Spine"] = "Spine01", ["neck"] = "Spine", ["Head"] = "neck",
			["LeftShoulder"] = "Spine", ["LeftArm"] = "LeftShoulder", ["LeftForeArm"] = "LeftArm", ["LeftHand"] = "LeftForeArm",
			["RightShoulder"] = "Spine", ["RightArm"] = "RightShoulder", ["RightForeArm"] = "RightArm",
			["RightHand"] = "RightForeArm", ["LeftUpLeg"] = "Hips", ["LeftLeg"] = "LeftUpLeg", ["LeftFoot"] = "LeftLeg",
			["LeftToeBase"] = "LeftFoot", ["RightUpLeg"] = "Hips", ["RightLeg"] = "RightUpLeg", ["RightFoot"] = "RightLeg",
			["RightToeBase"] = "RightFoot",
		};

		foreach (HumanoidSlot slot in Enum.GetValues<HumanoidSlot>())
		{
			if (HumanoidBones.Parent(slot) is { } parent)
			{
				Assert.Equal(HumanoidBones.BoneName(SkeletonNaming.Meshy, parent),
					parents[HumanoidBones.BoneName(SkeletonNaming.Meshy, slot)]);
			}
		}
	}

	[Theory]
	[InlineData("mixamorig:Hips", "Hips")]
	[InlineData("mixamorig_LeftHand", "LeftHand")]
	[InlineData("mixamorig", "mixamorig")]
	[InlineData("pelvis", "pelvis")]
	[InlineData("headfront", "headfront")]
	public void Unprefixed_TakesOffMixamosPrefixOnly(string bone, string expected)
	{
		Assert.Equal(expected, HumanoidBones.Unprefixed(bone));
	}
}
