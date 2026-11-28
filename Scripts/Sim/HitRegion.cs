using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// Where on the body a round landed (docs/LOADOUT_V2.md §4.2, LR-D8): what picks the
/// armour piece that meets it and the damage multiplier it takes. The order is the
/// armour set's and, from LR3, the record's.
/// </summary>
public enum HitRegion : byte
{
	Head = 0,
	Neck = 1,
	Torso = 2,

	/// <summary>Either arm: a torso-height hit beyond the upper-arm joints across the body's facing.</summary>
	Arms = 3,
	Groin = 4,

	/// <summary>Either leg, below the hip joints.</summary>
	Legs = 5,
}

/// <summary>
/// The joint heights one pose's regions are read against (§4.2, D9): above the body's
/// origin — its floor point — and, for the upper-arm joints, across its facing [m].
/// </summary>
public readonly struct BoneBands
{
	/// <summary>The <c>Head</c> joint, the base of the skull: above it is the head.</summary>
	public readonly float Head;

	/// <summary><c>neck_01</c>: from here to <see cref="Head"/> is the neck.</summary>
	public readonly float Neck;

	/// <summary><c>spine_01</c>: from here to <see cref="Neck"/> is the torso, or an arm.</summary>
	public readonly float Chest;

	/// <summary>The hip joints (<c>thigh_l</c>, <c>thigh_r</c>): from here to <see cref="Chest"/> is the groin; below, the legs.</summary>
	public readonly float Hips;

	/// <summary>The upper-arm joints' offset either side of the body's axis: a torso-height hit beyond it is an arm.</summary>
	public readonly float Shoulder;

	public BoneBands(float head, float neck, float chest, float hips, float shoulder)
	{
		Head = head;
		Neck = neck;
		Chest = chest;
		Hips = hips;
		Shoulder = shoulder;
	}
}

/// <summary>
/// Which region a hit is (§4.2, LR-D8, D9 as signed off in #111): the hit's height above
/// the body's origin read against the mannequin's joint heights for the pose it is in,
/// and its offset across the body's facing against the upper-arm joints. Engine-free: the
/// heights are a table, measured once from the mannequin by <c>scripts/bone-band-checks.sh</c>
/// (the mean over each pose's variants), not read off a skeleton.
///
/// The mannequin is narrower than the 1 m capsule a round is tested against, so a hit in
/// the capsule's outer half at chest height is an arm and one beside the head is the head.
/// </summary>
public static class HitRegions
{
	public const int Count = 6;

	/// <summary>
	/// The head's damage multiplier: LR0's re-solve on the measured spread (#112, D2), the
	/// value whose default-kit 5.56 hits to kill is closest to 5.00, ties to the larger.
	/// The one place it is written; #112's counter may move it again.
	/// </summary>
	public const float HeadMultiplier = 2.15f;

	public const float NeckMultiplier = 1.5f;

	/// <summary>Standing — idle, walking, sprinting — and on a ladder.</summary>
	public static readonly BoneBands Standing = new(1.575f, 1.502f, 1.079f, 0.951f, 0.192f);

	/// <summary>Crouched still or moving, and so a slide and a seat, which are drawn as the crouch.</summary>
	public static readonly BoneBands Crouched = new(1.032f, 0.995f, 0.657f, 0.530f, 0.213f);

	/// <summary>Jumping or falling.</summary>
	public static readonly BoneBands Airborne = new(1.647f, 1.565f, 1.100f, 0.980f, 0.199f);

	/// <summary>
	/// LR0's measured spread (§11.1): where 4,407 unit 5.56 hits on players landed over
	/// twenty bot-only rounds, by region in <see cref="HitRegion"/>'s order. What the
	/// screen's expected hits to kill is computed over (<see cref="BodyArmour.ExpectedHitsToKill"/>).
	/// </summary>
	public static ReadOnlySpan<float> MeasuredSpread => new[]
	{
		852f / 4407f, 167f / 4407f, 483f / 4407f, 686f / 4407f, 263f / 4407f, 1956f / 4407f,
	};

	/// <summary>The damage multiplier for a region (LR-D8): head and neck; every other region 1.</summary>
	public static float Multiplier(HitRegion region) => region switch
	{
		HitRegion.Head => HeadMultiplier,
		HitRegion.Neck => NeckMultiplier,
		_ => 1f,
	};

	/// <summary>The joint heights a hit in <paramref name="pose"/> is read against.</summary>
	public static BoneBands BandsFor(HitPose pose) => pose switch
	{
		HitPose.Crouched or HitPose.Sliding or HitPose.Seated => Crouched,
		HitPose.Airborne => Airborne,
		_ => Standing,
	};

	/// <summary>
	/// The region of a hit <paramref name="height"/> above the body's origin and
	/// <paramref name="lateral"/> across its facing (either side), in <paramref name="pose"/>:
	/// head above the <c>Head</c> joint, neck from <c>neck_01</c>, torso from <c>spine_01</c>
	/// — an arm beyond the upper-arm joints — groin from the hip joints, legs below them.
	/// A height exactly on a joint is the band above it.
	/// </summary>
	public static HitRegion Of(HitPose pose, float height, float lateral)
	{
		BoneBands bands = BandsFor(pose);
		if (height >= bands.Head)
		{
			return HitRegion.Head;
		}

		if (height >= bands.Neck)
		{
			return HitRegion.Neck;
		}

		if (height >= bands.Chest)
		{
			return MathF.Abs(lateral) >= bands.Shoulder ? HitRegion.Arms : HitRegion.Torso;
		}

		return height >= bands.Hips ? HitRegion.Groin : HitRegion.Legs;
	}

	/// <summary>The region of a hit LR0's instrument has put in the body's frame.</summary>
	public static HitRegion Of(in HitSample sample) => Of(sample.Pose, sample.Height, sample.Lateral);

	/// <summary>
	/// The region of a round that struck <paramref name="capsule"/> at <paramref name="point"/>,
	/// the body standing at <paramref name="origin"/>, facing <paramref name="yaw"/>
	/// (<see cref="Aim.Direction"/>'s convention) in <paramref name="pose"/>: what the server
	/// has for a round's contact that tick (§5.1).
	/// </summary>
	public static HitRegion Of(in HitCapsule capsule, Vector3 origin, float yaw, Vector3 point, HitPose pose) =>
		Of(HitSample.Of(capsule, origin, yaw, point, pose, HitShooter.Unit, 0));
}
