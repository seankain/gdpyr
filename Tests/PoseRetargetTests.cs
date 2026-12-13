using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Posing one humanoid skeleton as another is posed (Scripts/Sim/PoseRetarget.cs,
/// docs/CHARACTER_MODELS.md §3), on made-up skeletons that differ the ways the mannequin and the
/// Meshy rigs do: bones whose local axes point anywhere, other proportions, a skeleton placed under a
/// scaled and turned node, and one resting in a T-pose against one resting in an A-pose. What is
/// asserted is what can be seen: each bone points where the source's does, and the hips rise and
/// fall in proportion.
/// </summary>
public class PoseRetargetTests
{
	private const float DirectionTolerance = 0.5f * Mathf.Pi / 180f;

	/// <summary>A skeleton made up for a test: a humanoid's bones in the shared frame, and its own extra bones.</summary>
	private sealed class Rig
	{
		public readonly List<string> Names = new();
		public readonly List<int> Parents = new();

		/// <summary>Each bone's rest position and axes in the shared frame.</summary>
		public readonly List<Vector3> At = new();

		public readonly List<Quaternion> Axes = new();

		public readonly int[] Slots = new int[HumanoidBones.SlotCount];
		public Transform3D Placement = Transform3D.Identity;

		public int Add(string name, int parent, Vector3 at, Quaternion axes)
		{
			Names.Add(name);
			Parents.Add(parent);
			At.Add(at);
			Axes.Add(axes);
			return Names.Count - 1;
		}

		public int Slot(HumanoidSlot slot, int parent, Vector3 at, Quaternion axes)
		{
			int bone = Add(slot.ToString(), parent, at, axes);
			Slots[(int)slot] = bone;
			return bone;
		}

		/// <summary>
		/// The skeleton as an importer gives it: each rest rigid and in its parent's space, in the
		/// skeleton's own units — centimetres under a node that scales them to metres, as an FBX has
		/// them — and the skeleton under <see cref="Placement"/>.
		/// </summary>
		public SkeletonRest Rest()
		{
			Transform3D unplace = Placement.AffineInverse();
			Quaternion unturn = Placement.Basis.GetRotationQuaternion().Normalized().Inverse();
			var own = new Transform3D[Names.Count];
			for (int b = 0; b < Names.Count; b++)
			{
				own[b] = new Transform3D(new Basis((unturn * Axes[b]).Normalized()), unplace * At[b]);
			}

			var rests = new Transform3D[Names.Count];
			for (int b = 0; b < Names.Count; b++)
			{
				rests[b] = Parents[b] < 0 ? own[b] : own[Parents[b]].AffineInverse() * own[b];
			}

			return new SkeletonRest(Parents, rests, Placement);
		}
	}

	/// <summary>
	/// A humanoid facing +Z, left +X, its feet on Y = 0: arms <paramref name="armDown"/> radians below
	/// the horizontal, every bone's axes turned at random, and — as the mannequin has — a root above
	/// the hips and fingers on the hands, which are no slot's.
	/// </summary>
	private static Rig Humanoid(Random random, float hips, float armDown, float limb, bool extras)
	{
		var rig = new Rig();
		Quaternion Axes() => RandomRotation(random, Mathf.Pi);

		int root = extras ? rig.Add("root", -1, Vector3.Zero, Axes()) : -1;
		int h = rig.Slot(HumanoidSlot.Hips, root, new Vector3(0f, hips, 0.02f), Axes());
		float s = hips * 0.14f;
		int spine = rig.Slot(HumanoidSlot.Spine, h, new Vector3(0f, hips + s, 0f), Axes());
		int chest = rig.Slot(HumanoidSlot.Chest, spine, new Vector3(0f, hips + (2 * s), -0.01f), Axes());
		int upper = rig.Slot(HumanoidSlot.UpperChest, chest, new Vector3(0f, hips + (3 * s), -0.01f), Axes());
		float neckY = hips + (4 * s);
		int neck = rig.Slot(HumanoidSlot.Neck, upper, new Vector3(0f, neckY, 0f), Axes());
		rig.Slot(HumanoidSlot.Head, neck, new Vector3(0f, neckY + (s * 0.6f), 0.02f), Axes());

		foreach (float side in new[] { 1f, -1f })
		{
			bool left = side > 0f;
			var arm = new Vector3(side * Mathf.Cos(armDown), -Mathf.Sin(armDown), 0f);
			Vector3 shoulderAt = new(side * 0.03f, neckY - (s * 0.3f), 0.03f);
			Vector3 upperAt = shoulderAt + new Vector3(side * 0.15f, 0f, -0.04f);
			Vector3 lowerAt = upperAt + (arm * limb * 0.28f);
			Vector3 handAt = lowerAt + (arm * limb * 0.27f);
			int shoulder = rig.Slot(left ? HumanoidSlot.LeftShoulder : HumanoidSlot.RightShoulder, upper, shoulderAt, Axes());
			int upperArm = rig.Slot(left ? HumanoidSlot.LeftUpperArm : HumanoidSlot.RightUpperArm, shoulder, upperAt, Axes());
			int lowerArm = rig.Slot(left ? HumanoidSlot.LeftLowerArm : HumanoidSlot.RightLowerArm, upperArm, lowerAt, Axes());
			int hand = rig.Slot(left ? HumanoidSlot.LeftHand : HumanoidSlot.RightHand, lowerArm, handAt, Axes());
			if (extras)
			{
				rig.Add(left ? "finger_l" : "finger_r", hand, handAt + (arm * 0.1f), Axes());
			}

			Vector3 thighAt = new(side * 0.09f, hips - 0.05f, 0.02f);
			float leg = (hips - 0.05f - 0.1f) * 0.5f;
			Vector3 calfAt = thighAt + new Vector3(side * 0.01f, -leg, 0.01f);
			Vector3 footAt = calfAt + new Vector3(0f, -leg, -0.03f);
			Vector3 toesAt = footAt + new Vector3(0f, -0.09f, 0.13f);
			int thigh = rig.Slot(left ? HumanoidSlot.LeftUpperLeg : HumanoidSlot.RightUpperLeg, h, thighAt, Axes());
			int calf = rig.Slot(left ? HumanoidSlot.LeftLowerLeg : HumanoidSlot.RightLowerLeg, thigh, calfAt, Axes());
			int foot = rig.Slot(left ? HumanoidSlot.LeftFoot : HumanoidSlot.RightFoot, calf, footAt, Axes());
			rig.Slot(left ? HumanoidSlot.LeftToes : HumanoidSlot.RightToes, foot, toesAt, Axes());
		}

		return rig;
	}

	private static Quaternion RandomRotation(Random random, float maxAngle)
	{
		var axis = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f,
			(float)random.NextDouble() - 0.5f);
		if (axis.Length() < 1e-3f)
		{
			axis = Vector3.Up;
		}

		return new Quaternion(axis.Normalized(), ((float)random.NextDouble() * 2f - 1f) * maxAngle).Normalized();
	}

	/// <summary>Every bone at its rest rotation.</summary>
	private static Quaternion[] RestPose(SkeletonRest skeleton)
	{
		var pose = new Quaternion[skeleton.Count];
		for (int b = 0; b < skeleton.Count; b++)
		{
			pose[b] = skeleton.Rest(b).Basis.GetRotationQuaternion().Normalized();
		}

		return pose;
	}

	/// <summary>Each slot's bone turned at random from its rest, as far as <paramref name="maxAngle"/>.</summary>
	private static Quaternion[] RandomPose(Random random, SkeletonRest skeleton, int[] slots, float maxAngle)
	{
		Quaternion[] pose = RestPose(skeleton);
		foreach (int bone in slots)
		{
			pose[bone] = (pose[bone] * RandomRotation(random, maxAngle)).Normalized();
		}

		return pose;
	}

	/// <summary>Where each bone is in the shared frame, posed: rest positions, but the hips' given.</summary>
	private static Vector3[] Positions(SkeletonRest skeleton, Quaternion[] pose, int hips, Vector3 hipsAt)
	{
		var globals = new Transform3D[skeleton.Count];
		var positions = new Vector3[skeleton.Count];
		foreach (int b in skeleton.Order)
		{
			int parent = skeleton.Parent(b);
			Vector3 at = b == hips ? hipsAt : skeleton.Rest(b).Origin;
			globals[b] = (parent < 0 ? skeleton.Placement : globals[parent]) * new Transform3D(new Basis(pose[b]), at);
			positions[b] = globals[b].Origin;
		}

		return positions;
	}

	/// <summary>The way <paramref name="slot"/>'s bone points: towards its tip's.</summary>
	private static Vector3 Pointing(Vector3[] positions, int[] slots, HumanoidSlot slot) =>
		(positions[slots[(int)HumanoidBones.Tip(slot)!.Value]] - positions[slots[(int)slot]]).Normalized();

	private static void AssertPointsAlike(Vector3[] source, int[] sourceSlots, Vector3[] target, int[] targetSlots)
	{
		foreach (HumanoidSlot slot in Enum.GetValues<HumanoidSlot>())
		{
			if (HumanoidBones.Tip(slot) == null)
			{
				continue;
			}

			float angle = Pointing(source, sourceSlots, slot).AngleTo(Pointing(target, targetSlots, slot));
			Assert.True(angle < DirectionTolerance, $"{slot} points {Mathf.RadToDeg(angle):F2}° off the source's");
		}
	}

	/// <summary>The mannequin's case: a T-pose, a root and fingers, placed as Godot places a glTF's skeleton.</summary>
	private static Rig Mannequin(Random random) => Humanoid(random, hips: 0.92f, armDown: 0f, limb: 1f, extras: true);

	/// <summary>
	/// A Meshy rig's case: an A-pose, longer legs and shorter arms, no extras, and the skeleton under a
	/// node that turns it from Z-up and scales centimetres to metres, as the assault's FBX is.
	/// </summary>
	private static Rig Character(Random random)
	{
		Rig rig = Humanoid(random, hips: 1.04f, armDown: 0.7f, limb: 0.82f, extras: false);
		rig.Placement = new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2f).Scaled(Vector3.One * 0.01f), Vector3.Zero);
		return rig;
	}

	[Fact]
	public void ASkeleton_RetargetedToItself_HasTheSourcesPose()
	{
		var random = new Random(1);
		Rig rig = Mannequin(random);
		SkeletonRest rest = rig.Rest();
		var retarget = new PoseRetarget(rest, rig.Slots, rest, rig.Slots);
		Assert.Equal(1f, retarget.MotionScale, 5);

		for (int trial = 0; trial < 20; trial++)
		{
			Quaternion[] pose = RandomPose(random, rest, rig.Slots, 1.2f);
			Vector3 hips = rest.Rest(rig.Slots[0]).Origin + new Vector3(0.05f, -0.2f, 0.1f);
			var result = new Quaternion[rest.Count];
			Vector3 moved = retarget.Transfer(pose, hips, result);
			foreach (int bone in rig.Slots)
			{
				Assert.True(pose[bone].AngleTo(result[bone]) < 1e-3f, $"{rig.Names[bone]} off by {pose[bone].AngleTo(result[bone])}");
			}

			Assert.True((moved - hips).Length() < 1e-4f);
		}
	}

	[Fact]
	public void AtRest_AnAPoseTakesATPosesSilhouette_AndBack()
	{
		var random = new Random(2);
		Rig tPose = Mannequin(random);
		Rig aPose = Character(random);
		foreach ((Rig source, Rig target) in new[] { (tPose, aPose), (aPose, tPose) })
		{
			SkeletonRest from = source.Rest();
			SkeletonRest to = target.Rest();
			var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
			Quaternion[] pose = RestPose(from);
			int hips = source.Slots[0];
			var result = new Quaternion[to.Count];
			Vector3 targetHips = retarget.Transfer(pose, from.Rest(hips).Origin, result);

			AssertPointsAlike(Positions(from, pose, hips, from.Rest(hips).Origin), source.Slots,
				Positions(to, result, target.Slots[0], targetHips), target.Slots);

			// The hips are where the target's rest has them.
			Assert.True((targetHips - to.Rest(target.Slots[0]).Origin).Length() < 1e-4f * to.Rest(target.Slots[0]).Origin.Length());
		}
	}

	[Fact]
	public void EveryBone_PointsWhereTheSourcesPoints_InAnyPose()
	{
		var random = new Random(3);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
		var result = new Quaternion[to.Count];
		int hips = source.Slots[0];

		for (int trial = 0; trial < 50; trial++)
		{
			Quaternion[] pose = RandomPose(random, from, source.Slots, 1.0f);
			Vector3 hipsAt = from.Rest(hips).Origin;
			Vector3 targetHips = retarget.Transfer(pose, hipsAt, result);
			AssertPointsAlike(Positions(from, pose, hips, hipsAt), source.Slots,
				Positions(to, result, target.Slots[0], targetHips), target.Slots);
		}
	}

	[Fact]
	public void ArmsLoweredFromATPose_HangStraightDown_OnAnAPose()
	{
		var random = new Random(4);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);

		// Each upper arm turned 90° down about the body's forward axis, in the shared frame.
		Quaternion[] pose = RestPose(from);
		foreach ((HumanoidSlot slot, float side) in new[] { (HumanoidSlot.LeftUpperArm, 1f), (HumanoidSlot.RightUpperArm, -1f) })
		{
			int bone = source.Slots[(int)slot];
			Quaternion parentGlobal = Global(from, pose, from.Parent(bone));
			var down = new Quaternion(Vector3.Back, -side * Mathf.Pi / 2f);

			// local' = parent⁻¹ · down · parent · local: the bone turned in the shared frame.
			pose[bone] = (parentGlobal.Inverse() * down * parentGlobal * pose[bone]).Normalized();
		}

		var result = new Quaternion[to.Count];
		Vector3 targetHips = retarget.Transfer(pose, from.Rest(source.Slots[0]).Origin, result);
		Vector3[] at = Positions(to, result, target.Slots[0], targetHips);
		foreach (HumanoidSlot slot in new[] { HumanoidSlot.LeftUpperArm, HumanoidSlot.LeftLowerArm, HumanoidSlot.RightUpperArm, HumanoidSlot.RightLowerArm })
		{
			float angle = Pointing(at, target.Slots, slot).AngleTo(Vector3.Down);
			Assert.True(angle < DirectionTolerance, $"{slot} is {Mathf.RadToDeg(angle):F2}° off straight down");
		}
	}

	[Fact]
	public void TheHips_Move_ByTheRatioOfTheLegLengths()
	{
		var random = new Random(5);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);

		// Hip to knee to ankle, as each rig was made in the shared frame; the two sides are alike.
		static float Leg(Rig rig) =>
			rig.At[rig.Slots[(int)HumanoidSlot.LeftUpperLeg]].DistanceTo(rig.At[rig.Slots[(int)HumanoidSlot.LeftLowerLeg]])
			+ rig.At[rig.Slots[(int)HumanoidSlot.LeftLowerLeg]].DistanceTo(rig.At[rig.Slots[(int)HumanoidSlot.LeftFoot]]);
		Assert.Equal(Leg(target) / Leg(source), retarget.MotionScale, 4);
		Assert.Equal(Leg(source), PoseRetarget.LegLength(from, source.Slots), 4);

		// Not the ratio of the hips' heights: both rigs' hips bones sit as far above their hip joints, and
		// their ankles as far off the ground, so the legs' ratio is another.
		Assert.True(Mathf.Abs(retarget.MotionScale - (1.04f / 0.92f)) > 0.01f);

		// The source's hips 0.3 down and 0.1 forward in the shared frame, through its root.
		int hips = source.Slots[0];
		Transform3D parent = from.GlobalRest(from.Parent(hips));
		Vector3 sharedRest = from.GlobalRest(hips).Origin;
		Vector3 local = parent.AffineInverse() * (sharedRest + new Vector3(0f, -0.3f, 0.1f));
		var result = new Quaternion[to.Count];
		Vector3 targetHips = retarget.Transfer(RestPose(from), local, result);

		// The character's hips are at the top of its skeleton: their parent's space is the skeleton's.
		Assert.Equal(-1, to.Parent(target.Slots[0]));
		Vector3 moved = to.Placement * targetHips - to.GlobalRest(target.Slots[0]).Origin;
		Assert.True((moved - (new Vector3(0f, -0.3f, 0.1f) * retarget.MotionScale)).Length() < 1e-4f, $"moved {moved}");
	}

	[Fact]
	public void AShiftTakenOffTheHips_ComesOffBeforeTheScale()
	{
		var random = new Random(6);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);

		int hips = source.Slots[0];
		Transform3D parent = from.GlobalRest(from.Parent(hips));
		Vector3 local = parent.AffineInverse() * (from.GlobalRest(hips).Origin + new Vector3(0f, 0.05f, 1.5f));
		var result = new Quaternion[to.Count];
		Vector3 targetHips = retarget.Transfer(RestPose(from), local, result, hipsShift: new Vector3(0f, 0f, 1.5f));

		Vector3 moved = to.Placement * targetHips - to.GlobalRest(target.Slots[0]).Origin;
		Assert.True((moved - new Vector3(0f, 0.05f * retarget.MotionScale, 0f)).Length() < 1e-4f, $"moved {moved}");
	}

	[Fact]
	public void BonesOfNoSlot_StayAtRest_AndTheHeadKeepsItsRestOnTheNeck()
	{
		var random = new Random(7);
		Rig source = Character(random);
		Rig target = Mannequin(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
		var result = new Quaternion[to.Count];
		retarget.Transfer(RestPose(from), from.Rest(source.Slots[0]).Origin, result);

		foreach (string name in new[] { "root", "finger_l", "finger_r" })
		{
			int bone = target.Names.IndexOf(name);
			Assert.True(result[bone].AngleTo(to.Rest(bone).Basis.GetRotationQuaternion()) < 1e-4f, $"{name} moved");
			Assert.DoesNotContain(bone, retarget.PosedBones);
		}

		// The head has no tip: turned as the neck is, its rotation on the neck is its rest's.
		int head = target.Slots[(int)HumanoidSlot.Head];
		Assert.True(result[head].AngleTo(to.Rest(head).Basis.GetRotationQuaternion()) < 1e-4f);
		Assert.Equal(HumanoidBones.SlotCount, retarget.PosedBones.Count);
	}

	[Fact]
	public void TheSourceBonesRead_AreTheSlotsAndTheirAncestors()
	{
		var random = new Random(8);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		var retarget = new PoseRetarget(source.Rest(), source.Slots, target.Rest(), target.Slots);
		var read = new HashSet<int>(retarget.SourceBones);
		Assert.Contains(source.Names.IndexOf("root"), read);
		Assert.DoesNotContain(source.Names.IndexOf("finger_l"), read);
		foreach (int bone in source.Slots)
		{
			Assert.Contains(bone, read);
		}
	}

	[Fact]
	public void StoodOnItsSoles_TheTarget_IsAsHighOffTheGroundAsTheSource_InProportion()
	{
		var random = new Random(9);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
		PoseRetarget.Contact[] under = Soles(source, from);
		PoseRetarget.Contact[] drawn = Soles(target, to);
		retarget.StandOn(under, drawn);

		int hips = source.Slots[0];
		Transform3D parent = from.GlobalRest(from.Parent(hips));
		for (int i = 0; i < 20; i++)
		{
			Quaternion[] pose = RandomPose(random, from, source.Slots, 0.6f);
			Vector3 shared = from.GlobalRest(hips).Origin
				+ new Vector3(Between(random, -0.1f, 0.1f), Between(random, -0.4f, 0.3f), Between(random, -0.1f, 0.1f));
			Vector3 local = parent.AffineInverse() * shared;
			var result = new Quaternion[to.Count];
			Vector3 targetHips = retarget.Transfer(pose, local, result);

			float sourceLow = Lowest(Globals(from, pose, hips, local), under);
			float targetLow = Lowest(Globals(to, result, target.Slots[0], targetHips), drawn);
			Assert.Equal(sourceLow * retarget.MotionScale, targetLow, 4);
		}
	}

	[Fact]
	public void ASourcePlantedOnTheGround_PlantsTheTarget_WhereItsHipsTravelAloneWouldNot()
	{
		var random = new Random(10);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		// Feet unlike the source's, as two rigs' are: a heel reaching further back behind the ankle.
		PoseRetarget.Contact[] under = Soles(source, from);
		PoseRetarget.Contact[] drawn = Soles(target, to, heelBack: 0.12f);

		// A crouch of sorts: the hips well down, and lowered on until the source's lowest sole is on the ground.
		int hips = source.Slots[0];
		Transform3D parent = from.GlobalRest(from.Parent(hips));
		Quaternion[] pose = RandomPose(random, from, source.Slots, 0.5f);
		Vector3 shared = from.GlobalRest(hips).Origin + new Vector3(0f, -0.25f, 0f);
		float low = Lowest(Globals(from, pose, hips, parent.AffineInverse() * shared), under);
		Vector3 local = parent.AffineInverse() * (shared - new Vector3(0f, low, 0f));
		Assert.Equal(0f, Lowest(Globals(from, pose, hips, local), under), 4);

		var result = new Quaternion[to.Count];
		var loose = new PoseRetarget(from, source.Slots, to, target.Slots);
		float alone = Lowest(Globals(to, result, target.Slots[0], loose.Transfer(pose, local, result)), drawn);

		var planted = new PoseRetarget(from, source.Slots, to, target.Slots);
		planted.StandOn(under, drawn);
		float stood = Lowest(Globals(to, result, target.Slots[0], planted.Transfer(pose, local, result)), drawn);

		Assert.Equal(0f, stood, 4);
		Assert.True(Mathf.Abs(alone) > 0.005f, $"its hips' travel alone left the target's soles at {alone}");
	}

	[Fact]
	public void ContactsAllOverTheBody_WhicheverIsLowest_AreAsHighOffTheGround_InProportion()
	{
		var random = new Random(12);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		PoseRetarget.Contact[] under = Scattered(random, source, from);
		PoseRetarget.Contact[] drawn = Scattered(random, target, to);
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
		retarget.StandOn(under, drawn);

		int hips = source.Slots[0];
		Transform3D parent = from.GlobalRest(from.Parent(hips));
		var feet = new HashSet<int>();
		foreach (HumanoidSlot slot in new[] { HumanoidSlot.LeftFoot, HumanoidSlot.LeftToes, HumanoidSlot.RightFoot, HumanoidSlot.RightToes })
		{
			feet.Add(source.Slots[(int)slot]);
		}

		int offItsFeet = 0;
		const int poses = 40;
		for (int i = 0; i < poses; i++)
		{
			// Turned every way, the hips with the rest: lying, on its head, folded up.
			Quaternion[] pose = RandomPose(random, from, source.Slots, Mathf.Pi);
			Vector3 local = parent.AffineInverse()
				* (from.GlobalRest(hips).Origin + new Vector3(0f, Between(random, -0.6f, 0.2f), 0f));
			var result = new Quaternion[to.Count];
			Vector3 targetHips = retarget.Transfer(pose, local, result);

			Transform3D[] globals = Globals(from, pose, hips, local);
			float sourceLow = Lowest(globals, under);
			float targetLow = Lowest(Globals(to, result, target.Slots[0], targetHips), drawn);
			Assert.Equal(sourceLow * retarget.MotionScale, targetLow, 4);

			foreach (PoseRetarget.Contact contact in under)
			{
				if (Lowest(globals, new[] { contact }) == sourceLow && !feet.Contains(contact.Bone))
				{
					offItsFeet++;
					break;
				}
			}
		}

		// Not the soles' case over again: many of these poses have something else lowest.
		Assert.True(offItsFeet >= poses / 4, $"the source's lowest contact was off its feet in {offItsFeet} of {poses} poses");
	}

	/// <summary>
	/// A dozen contacts round each slot's bone, as far as 10 cm from it: every other one carried in part
	/// by the bone's parent too, by a weight at random, as a vertex at a joint is; each bone's point where
	/// the contact is at rest, in that bone's space.
	/// </summary>
	private static PoseRetarget.Contact[] Scattered(Random random, Rig rig, SkeletonRest rest)
	{
		var contacts = new List<PoseRetarget.Contact>();
		foreach (int bone in rig.Slots)
		{
			for (int i = 0; i < 12; i++)
			{
				var off = new Vector3(Between(random, -1f, 1f), Between(random, -1f, 1f), Between(random, -1f, 1f));
				Vector3 at = rig.At[bone] + (off.Normalized() * Between(random, 0f, 0.1f));
				int parent = rig.Parents[bone];
				if (i % 2 == 1 && parent >= 0)
				{
					float weight = Between(random, 0.2f, 0.8f);
					contacts.Add(new PoseRetarget.Contact(new[] { bone, parent }, new[] { weight, 1f - weight },
						new[] { rest.GlobalRest(bone).AffineInverse() * at, rest.GlobalRest(parent).AffineInverse() * at }));
				}
				else
				{
					contacts.Add(new PoseRetarget.Contact(bone, rest.GlobalRest(bone).AffineInverse() * at));
				}
			}
		}

		return contacts.ToArray();
	}

	[Fact]
	public void AContact_IsWhereItsBonesPutIt_Weighted_ItsWeightsMadeToSumToOne()
	{
		var contact = new PoseRetarget.Contact(new[] { 3, 7 }, new[] { 1f, 3f },
			new[] { new Vector3(1f, 0f, 0f), new Vector3(0f, 2f, 0f) });
		Assert.Equal(7, contact.Bone);
		Assert.Equal(0.75f, contact.Weights[0], 6);
		Assert.Equal(0.25f, contact.Weights[1], 6);

		var globals = new Transform3D[8];
		Array.Fill(globals, Transform3D.Identity);
		globals[3] = new Transform3D(Basis.Identity, new Vector3(0f, 0f, 4f));
		globals[7] = new Transform3D(new Basis(Vector3.Forward, Mathf.Pi / 2f), Vector3.Zero);
		Vector3 expected = (0.75f * (globals[7] * new Vector3(0f, 2f, 0f))) + (0.25f * new Vector3(1f, 0f, 4f));
		Assert.True(contact.At(globals).DistanceTo(expected) < 1e-5f, $"{contact.At(globals)} against {expected}");

		Assert.Throws<ArgumentException>(() => new PoseRetarget.Contact(new[] { 1, 2 }, new[] { 1f, -0.5f },
			new[] { Vector3.Zero, Vector3.Zero }));
		Assert.Throws<ArgumentException>(() => new PoseRetarget.Contact(new[] { 1 }, new[] { 0f }, new[] { Vector3.Zero }));
	}

	[Fact]
	public void BonesTheSourceMoves_OtherThanItsHips_AreReadFromItsPositions_WhenGiven()
	{
		var random = new Random(13);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		SkeletonRest from = source.Rest();
		SkeletonRest to = target.Rest();
		PoseRetarget.Contact[] under = Soles(source, from);
		PoseRetarget.Contact[] drawn = Soles(target, to);
		var retarget = new PoseRetarget(from, source.Slots, to, target.Slots);
		retarget.StandOn(under, drawn);

		int hips = source.Slots[0];
		Quaternion[] pose = RandomPose(random, from, source.Slots, 0.4f);
		Vector3 local = from.Rest(hips).Origin;

		// Both thighs 3 cm down the hips from their rests, as a clip can move them.
		var positions = new Vector3[from.Count];
		for (int b = 0; b < from.Count; b++)
		{
			positions[b] = from.Rest(b).Origin;
		}

		foreach (HumanoidSlot slot in new[] { HumanoidSlot.LeftUpperLeg, HumanoidSlot.RightUpperLeg })
		{
			int thigh = source.Slots[(int)slot];
			positions[thigh] += from.GlobalRest(hips).Basis.Inverse() * new Vector3(0f, -0.03f, 0f);
		}

		var result = new Quaternion[to.Count];
		float sourceLow = Lowest(Globals(from, pose, hips, local, positions), under);
		Vector3 read = retarget.Transfer(pose, local, result, default, positions);
		float targetLow = Lowest(Globals(to, result, target.Slots[0], read), drawn);
		Assert.Equal(sourceLow * retarget.MotionScale, targetLow, 4);

		Vector3 unread = retarget.Transfer(pose, local, result);
		float atRests = Lowest(Globals(to, result, target.Slots[0], unread), drawn);
		Assert.True(Mathf.Abs(atRests - (sourceLow * retarget.MotionScale)) > 0.01f,
			$"with its thighs at their rests the target's soles are at {atRests}, against {sourceLow * retarget.MotionScale}");
	}

	[Fact]
	public void AContact_OnABoneTheSourceIsNotReadBy_IsRefused()
	{
		var random = new Random(11);
		Rig source = Mannequin(random);
		Rig target = Character(random);
		var retarget = new PoseRetarget(source.Rest(), source.Slots, target.Rest(), target.Slots);
		int finger = source.Names.IndexOf("finger_l");
		Assert.True(finger >= 0);
		Assert.Throws<ArgumentException>(() => retarget.StandOn(
			new[] { new PoseRetarget.Contact(finger, Vector3.Zero) }, Soles(target, target.Rest())));
	}

	/// <summary>A contact under each heel and toe, on the ground at rest, <paramref name="heelBack"/> behind the ankle and a little ahead of the toe: each in its bone's space.</summary>
	private static PoseRetarget.Contact[] Soles(Rig rig, SkeletonRest rest, float heelBack = 0.04f)
	{
		var contacts = new List<PoseRetarget.Contact>();
		foreach (HumanoidSlot slot in new[] { HumanoidSlot.LeftFoot, HumanoidSlot.LeftToes, HumanoidSlot.RightFoot, HumanoidSlot.RightToes })
		{
			int bone = rig.Slots[(int)slot];
			Vector3 at = rig.At[bone];
			bool heel = slot is HumanoidSlot.LeftFoot or HumanoidSlot.RightFoot;
			var ground = new Vector3(at.X, 0f, at.Z + (heel ? -heelBack : 0.03f));
			contacts.Add(new PoseRetarget.Contact(bone, rest.GlobalRest(bone).AffineInverse() * ground));
		}

		return contacts.ToArray();
	}

	/// <summary>Each bone's transform in the shared frame, posed: rest positions, or <paramref name="positions"/>, but the hips' given.</summary>
	private static Transform3D[] Globals(SkeletonRest skeleton, Quaternion[] pose, int hips, Vector3 hipsAt,
		Vector3[] positions = null)
	{
		var globals = new Transform3D[skeleton.Count];
		foreach (int b in skeleton.Order)
		{
			int parent = skeleton.Parent(b);
			Vector3 at = b == hips ? hipsAt : positions?[b] ?? skeleton.Rest(b).Origin;
			globals[b] = (parent < 0 ? skeleton.Placement : globals[parent]) * new Transform3D(new Basis(pose[b]), at);
		}

		return globals;
	}

	/// <summary>Worked out apart from the retarget: each part of each contact where its bone puts it, weighted.</summary>
	private static float Lowest(Transform3D[] globals, PoseRetarget.Contact[] contacts)
	{
		float lowest = float.PositiveInfinity;
		foreach (PoseRetarget.Contact contact in contacts)
		{
			float height = 0f;
			for (int k = 0; k < contact.Bones.Count; k++)
			{
				height += contact.Weights[k] * (globals[contact.Bones[k]] * contact.Points[k]).Y;
			}

			lowest = Mathf.Min(lowest, height);
		}

		return lowest;
	}

	private static float Between(Random random, float low, float high) => low + ((float)random.NextDouble() * (high - low));

	[Fact]
	public void InPlaceShift_TakesTheLevelTravelOffEvenly()
	{
		var start = new Vector3(0f, 0.84f, 0.06f);
		var end = new Vector3(0.01f, 0.86f, 3.18f);
		Assert.Equal(Vector3.Zero, PoseRetarget.InPlaceShift(start, end, 0f, 0.5f));
		Vector3 half = PoseRetarget.InPlaceShift(start, end, 0.25f, 0.5f);
		Assert.Equal(0f, half.Y);
		Assert.True((half - new Vector3(0.005f, 0f, 1.56f)).Length() < 1e-5f);
		Assert.True((PoseRetarget.InPlaceShift(start, end, 0.5f, 0.5f) - new Vector3(0.01f, 0f, 3.12f)).Length() < 1e-5f);
		Assert.Equal(Vector3.Zero, PoseRetarget.InPlaceShift(start, end, 0.3f, 0f));
	}

	[Fact]
	public void ParentFirst_PutsEveryBoneAfterItsParent_AndRefusesALoop()
	{
		int[] parents = { 3, -1, 1, 1, 2, 0 };
		int[] order = SkeletonRest.ParentFirst(parents);
		Assert.Equal(parents.Length, order.Length);
		var seen = new HashSet<int>();
		foreach (int bone in order)
		{
			Assert.True(parents[bone] < 0 || seen.Contains(parents[bone]), $"bone {bone} before its parent");
			seen.Add(bone);
		}

		Assert.Throws<ArgumentException>(() => SkeletonRest.ParentFirst(new[] { 1, 2, 0 }));
		Assert.Throws<ArgumentException>(() => SkeletonRest.ParentFirst(new[] { -1, 5 }));
	}

	/// <summary>A bone's rotation in the shared frame, posed.</summary>
	private static Quaternion Global(SkeletonRest skeleton, Quaternion[] pose, int bone)
	{
		Quaternion rotation = Quaternion.Identity;
		for (int b = bone; b >= 0; b = skeleton.Parent(b))
		{
			rotation = pose[b] * rotation;
		}

		return (skeleton.Placement.Basis.GetRotationQuaternion() * rotation).Normalized();
	}
}
