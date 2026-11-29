using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Which region a hit is (docs/LOADOUT_V2.md §4.2, LR-D8, D9 as signed off in #111): the
/// height above the body's origin against the mannequin's joints for the pose, and the
/// offset across its facing against the upper-arm joints.
/// </summary>
public class HitRegionTests
{
	private const float Below = 0.001f;

	public static TheoryData<HitPose> Poses => new()
	{
		HitPose.Standing, HitPose.Crouched, HitPose.Sliding, HitPose.Airborne, HitPose.Seated, HitPose.Climbing,
	};

	[Theory]
	[MemberData(nameof(Poses))]
	public void EachBand_RunsFromItsJointUpToTheNext(HitPose pose)
	{
		BoneBands bands = HitRegions.BandsFor(pose);
		Assert.Equal(HitRegion.Head, HitRegions.Of(pose, bands.Head, 0f));
		Assert.Equal(HitRegion.Head, HitRegions.Of(pose, 2.5f, 0f));
		Assert.Equal(HitRegion.Neck, HitRegions.Of(pose, bands.Head - Below, 0f));
		Assert.Equal(HitRegion.Neck, HitRegions.Of(pose, bands.Neck, 0f));
		Assert.Equal(HitRegion.Torso, HitRegions.Of(pose, bands.Neck - Below, 0f));
		Assert.Equal(HitRegion.Torso, HitRegions.Of(pose, bands.Chest, 0f));
		Assert.Equal(HitRegion.Groin, HitRegions.Of(pose, bands.Chest - Below, 0f));
		Assert.Equal(HitRegion.Groin, HitRegions.Of(pose, bands.Hips, 0f));
		Assert.Equal(HitRegion.Legs, HitRegions.Of(pose, bands.Hips - Below, 0f));
		Assert.Equal(HitRegion.Legs, HitRegions.Of(pose, 0f, 0f));
	}

	[Theory]
	[MemberData(nameof(Poses))]
	public void AtTorsoHeight_BeyondTheUpperArmJoints_IsAnArm_EitherSide(HitPose pose)
	{
		BoneBands bands = HitRegions.BandsFor(pose);
		float chest = (bands.Chest + bands.Neck) * 0.5f;
		Assert.Equal(HitRegion.Torso, HitRegions.Of(pose, chest, bands.Shoulder - Below));
		Assert.Equal(HitRegion.Arms, HitRegions.Of(pose, chest, bands.Shoulder));
		Assert.Equal(HitRegion.Arms, HitRegions.Of(pose, chest, -bands.Shoulder));
		Assert.Equal(HitRegion.Arms, HitRegions.Of(pose, chest, 0.5f));

		// Only at torso height: beside the head is the head, beside the hips the groin.
		Assert.Equal(HitRegion.Head, HitRegions.Of(pose, bands.Head + 0.05f, 0.45f));
		Assert.Equal(HitRegion.Groin, HitRegions.Of(pose, bands.Hips + 0.05f, 0.45f));
	}

	[Fact]
	public void TheBands_AreTheMannequinsJoints_PerPose()
	{
		// §4.2's table, from scripts/bone-band-checks.sh.
		Assert.Equal(new BoneBands(1.575f, 1.502f, 1.079f, 0.951f, 0.192f), HitRegions.Standing);
		Assert.Equal(new BoneBands(1.032f, 0.995f, 0.657f, 0.530f, 0.213f), HitRegions.Crouched);
		Assert.Equal(new BoneBands(1.647f, 1.565f, 1.100f, 0.980f, 0.199f), HitRegions.Airborne);

		// A slide and a seat are drawn as the crouch, a ladder as standing.
		Assert.Equal(HitRegions.Crouched, HitRegions.BandsFor(HitPose.Sliding));
		Assert.Equal(HitRegions.Crouched, HitRegions.BandsFor(HitPose.Seated));
		Assert.Equal(HitRegions.Standing, HitRegions.BandsFor(HitPose.Climbing));
	}

	[Fact]
	public void TheSameHeight_IsADifferentRegion_StandingCrouchedAndSliding()
	{
		// 1.2 m: a standing body's chest, a crouched or sliding one's head.
		Assert.Equal(HitRegion.Torso, HitRegions.Of(HitPose.Standing, 1.2f, 0f));
		Assert.Equal(HitRegion.Head, HitRegions.Of(HitPose.Crouched, 1.2f, 0f));
		Assert.Equal(HitRegion.Head, HitRegions.Of(HitPose.Sliding, 1.2f, 0f));

		// 0.8 m: standing legs, crouched torso.
		Assert.Equal(HitRegion.Legs, HitRegions.Of(HitPose.Standing, 0.8f, 0f));
		Assert.Equal(HitRegion.Torso, HitRegions.Of(HitPose.Crouched, 0.8f, 0f));
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(90f)]
	[InlineData(180f)]
	public void Arms_AreAcrossTheVictimsFacing_NotAlongIt(float facingDegrees)
	{
		float yaw = Mathf.DegToRad(facingDegrees);
		var origin = new Vector3(12f, 3f, -7f);
		HitCapsule capsule = HitCapsule.FromFeet(origin, 2f, 0.5f);
		Vector3 forward = Aim.Direction(yaw, 0f);
		Vector3 right = new(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
		Vector3 chest = origin + new Vector3(0f, 1.3f, 0f);

		HitRegion At(Vector3 point) => HitRegions.Of(capsule, origin, yaw, point, HitPose.Standing);

		Assert.Equal(HitRegion.Arms, At(chest + (right * 0.35f)));
		Assert.Equal(HitRegion.Arms, At(chest - (right * 0.35f)));
		Assert.Equal(HitRegion.Torso, At(chest + (right * 0.1f)));

		// The same 0.35 m in front of or behind the body is the torso.
		Assert.Equal(HitRegion.Torso, At(chest + (forward * 0.35f)));
		Assert.Equal(HitRegion.Torso, At(chest - (forward * 0.35f)));
	}

	[Fact]
	public void OnlyTheHeadAndNeck_Multiply()
	{
		Assert.Equal(2.15f, HitRegions.Multiplier(HitRegion.Head));
		Assert.Equal(HitRegions.HeadMultiplier, HitRegions.Multiplier(HitRegion.Head));
		Assert.Equal(1.5f, HitRegions.Multiplier(HitRegion.Neck));
		Assert.Equal(1f, HitRegions.Multiplier(HitRegion.Torso));
		Assert.Equal(1f, HitRegions.Multiplier(HitRegion.Arms));
		Assert.Equal(1f, HitRegions.Multiplier(HitRegion.Groin));
		Assert.Equal(1f, HitRegions.Multiplier(HitRegion.Legs));
	}

	[Fact]
	public void TheMeasuredSpread_IsLR0s()
	{
		ReadOnlySpan<float> spread = HitRegions.MeasuredSpread;
		Assert.Equal(HitRegions.Count, spread.Length);
		float[] expected = { 0.193f, 0.038f, 0.110f, 0.156f, 0.060f, 0.444f };
		float sum = 0f;
		for (int i = 0; i < spread.Length; i++)
		{
			Assert.Equal(expected[i], spread[i], 3);
			sum += spread[i];
		}

		Assert.Equal(1f, sum, 5);
	}

	[Fact]
	public void TheRegion_IsAPureFunctionOfItsArguments()
	{
		var random = new Random(114);
		for (int i = 0; i < 2000; i++)
		{
			var pose = (HitPose)random.Next(6);
			float height = (float)random.NextDouble() * 2.2f;
			float lateral = ((float)random.NextDouble() - 0.5f) * 1.2f;
			Assert.Equal(HitRegions.Of(pose, height, lateral), HitRegions.Of(pose, height, lateral));
			Assert.Equal(HitRegions.Of(pose, height, lateral), HitRegions.Of(pose, height, -lateral));
		}
	}
}
