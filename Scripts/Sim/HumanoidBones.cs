using System;
using System.Collections.Generic;

namespace Gdpyr.Sim;

/// <summary>
/// The bones a humanoid body is posed by, whatever a rig names them (docs/CHARACTER_MODELS.md §3):
/// the hips, three bones of spine, the neck and head, and each arm and leg from the shoulder or hip
/// to the hand or toes. Fingers, a root and end bones are not slots: a pose transferred between
/// two skeletons moves these and leaves the rest of each skeleton at rest.
/// </summary>
public enum HumanoidSlot : byte
{
	Hips,
	Spine,
	Chest,
	UpperChest,
	Neck,
	Head,
	LeftShoulder,
	LeftUpperArm,
	LeftLowerArm,
	LeftHand,
	RightShoulder,
	RightUpperArm,
	RightLowerArm,
	RightHand,
	LeftUpperLeg,
	LeftLowerLeg,
	LeftFoot,
	LeftToes,
	RightUpperLeg,
	RightLowerLeg,
	RightFoot,
	RightToes,
}

/// <summary>The rigs whose bone names <see cref="HumanoidBones"/> knows.</summary>
public enum SkeletonNaming : byte
{
	/// <summary>The Universal Animation Library's mannequin (ThirdParty/UniversalAnimationLibrary): <c>pelvis</c>, <c>spine_01</c>, <c>upperarm_l</c>.</summary>
	Ual,

	/// <summary>
	/// Meshy's auto-rig as exported by default: <c>Hips</c>, then <c>Spine02</c>, <c>Spine01</c>, <c>Spine</c>
	/// from the hips up — the reverse of Mixamo's order — <c>neck</c>, <c>LeftArm</c>, <c>LeftUpLeg</c>.
	/// </summary>
	Meshy,

	/// <summary>
	/// Mixamo's names, which Meshy also exports: <c>mixamorig:Hips</c>, then <c>Spine</c>, <c>Spine1</c>,
	/// <c>Spine2</c> from the hips up. Godot's importer makes the colon an underscore; either matches.
	/// </summary>
	Mixamo,
}

/// <summary>
/// Which bone of a skeleton is which <see cref="HumanoidSlot"/>, for the rigs this game draws, and
/// what a slot's bone points at. Engine-free: a skeleton is its bones' names.
/// </summary>
public static class HumanoidBones
{
	public static readonly int SlotCount = Enum.GetValues<HumanoidSlot>().Length;

	private static readonly string[] UalNames =
	{
		"pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "Head",
		"clavicle_l", "upperarm_l", "lowerarm_l", "hand_l",
		"clavicle_r", "upperarm_r", "lowerarm_r", "hand_r",
		"thigh_l", "calf_l", "foot_l", "ball_l",
		"thigh_r", "calf_r", "foot_r", "ball_r",
	};

	private static readonly string[] MeshyNames =
	{
		"Hips", "Spine02", "Spine01", "Spine", "neck", "Head",
		"LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand",
		"RightShoulder", "RightArm", "RightForeArm", "RightHand",
		"LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
		"RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
	};

	private static readonly string[] MixamoNames =
	{
		"Hips", "Spine", "Spine1", "Spine2", "Neck", "Head",
		"LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand",
		"RightShoulder", "RightArm", "RightForeArm", "RightHand",
		"LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
		"RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
	};

	/// <summary>The prefix Mixamo puts on every bone, before a colon or, once imported, an underscore.</summary>
	private const string MixamoPrefix = "mixamorig";

	/// <summary>The bone <paramref name="slot"/> is in a rig named as <paramref name="naming"/> has it, without a prefix.</summary>
	public static string BoneName(SkeletonNaming naming, HumanoidSlot slot) => naming switch
	{
		SkeletonNaming.Ual => UalNames[(int)slot],
		SkeletonNaming.Meshy => MeshyNames[(int)slot],
		_ => MixamoNames[(int)slot],
	};

	/// <summary>
	/// The slot whose bone <paramref name="slot"/>'s bone points at, at rest: the next one along its
	/// chain. Null for the end of a chain — the head, a hand, the toes — whose direction is not
	/// measured against another bone.
	/// </summary>
	public static HumanoidSlot? Tip(HumanoidSlot slot) => slot switch
	{
		HumanoidSlot.Hips => HumanoidSlot.Spine,
		HumanoidSlot.Spine => HumanoidSlot.Chest,
		HumanoidSlot.Chest => HumanoidSlot.UpperChest,
		HumanoidSlot.UpperChest => HumanoidSlot.Neck,
		HumanoidSlot.Neck => HumanoidSlot.Head,
		HumanoidSlot.LeftShoulder => HumanoidSlot.LeftUpperArm,
		HumanoidSlot.LeftUpperArm => HumanoidSlot.LeftLowerArm,
		HumanoidSlot.LeftLowerArm => HumanoidSlot.LeftHand,
		HumanoidSlot.RightShoulder => HumanoidSlot.RightUpperArm,
		HumanoidSlot.RightUpperArm => HumanoidSlot.RightLowerArm,
		HumanoidSlot.RightLowerArm => HumanoidSlot.RightHand,
		HumanoidSlot.LeftUpperLeg => HumanoidSlot.LeftLowerLeg,
		HumanoidSlot.LeftLowerLeg => HumanoidSlot.LeftFoot,
		HumanoidSlot.LeftFoot => HumanoidSlot.LeftToes,
		HumanoidSlot.RightUpperLeg => HumanoidSlot.RightLowerLeg,
		HumanoidSlot.RightLowerLeg => HumanoidSlot.RightFoot,
		HumanoidSlot.RightFoot => HumanoidSlot.RightToes,
		_ => null,
	};

	/// <summary>The slot <paramref name="slot"/> hangs off; null for the hips.</summary>
	public static HumanoidSlot? Parent(HumanoidSlot slot) => slot switch
	{
		HumanoidSlot.Hips => null,
		HumanoidSlot.Spine => HumanoidSlot.Hips,
		HumanoidSlot.Chest => HumanoidSlot.Spine,
		HumanoidSlot.UpperChest => HumanoidSlot.Chest,
		HumanoidSlot.Neck => HumanoidSlot.UpperChest,
		HumanoidSlot.Head => HumanoidSlot.Neck,
		HumanoidSlot.LeftShoulder or HumanoidSlot.RightShoulder => HumanoidSlot.UpperChest,
		HumanoidSlot.LeftUpperLeg or HumanoidSlot.RightUpperLeg => HumanoidSlot.Hips,
		_ => slot - 1,
	};

	/// <summary>
	/// The name of a bone with any rig prefix taken off: <c>mixamorig:Hips</c> and
	/// <c>mixamorig_Hips</c> are <c>Hips</c>.
	/// </summary>
	public static string Unprefixed(string bone)
	{
		if (bone.StartsWith(MixamoPrefix, StringComparison.Ordinal) && bone.Length > MixamoPrefix.Length
			&& (bone[MixamoPrefix.Length] == ':' || bone[MixamoPrefix.Length] == '_'))
		{
			return bone.Substring(MixamoPrefix.Length + 1);
		}

		return bone;
	}

	/// <summary>
	/// Which of <paramref name="bones"/> — a skeleton's bone names, by index — is each slot's
	/// (<paramref name="slots"/>, by <see cref="HumanoidSlot"/>), and how the rig names them. False
	/// for a skeleton in which no naming finds every slot: a body is posed whole or not at all.
	/// No skeleton matches two namings: Meshy's and Mixamo's share <c>Hips</c> and <c>Spine</c>, but
	/// each has spine and neck names the other lacks.
	/// </summary>
	public static bool TryMatch(IReadOnlyList<string> bones, out int[] slots, out SkeletonNaming naming)
	{
		var index = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int i = 0; i < bones.Count; i++)
		{
			index.TryAdd(Unprefixed(bones[i]), i);
		}

		foreach (SkeletonNaming candidate in Enum.GetValues<SkeletonNaming>())
		{
			var found = new int[SlotCount];
			var complete = true;
			for (int s = 0; s < SlotCount && complete; s++)
			{
				complete = index.TryGetValue(BoneName(candidate, (HumanoidSlot)s), out found[s]);
			}

			if (complete)
			{
				slots = found;
				naming = candidate;
				return true;
			}
		}

		slots = null;
		naming = default;
		return false;
	}
}
