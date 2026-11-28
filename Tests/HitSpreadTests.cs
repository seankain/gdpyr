using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// LR0's instrument (docs/LOADOUT_V2.md §11): where a round struck a player, in the body's
/// own frame, and the counter that bins it.
/// </summary>
public class HitSpreadTests
{
	private static readonly Vector3 Origin = new(10f, 2f, -4f);

	/// <summary>The standing capsule: 2 m tall, radius 0.5, its origin at the feet.</summary>
	private static HitCapsule Standing => HitCapsule.FromFeet(Origin, 2f, 0.5f);

	[Fact]
	public void AHitIsMeasuredFromTheOrigin_AndAlongTheCapsule()
	{
		HitSample sample = HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(0f, 1.5f, -0.5f),
			HitPose.Standing, HitShooter.Player, 1);

		Assert.Equal(1.5f, sample.Height, 4);
		Assert.Equal(0f, sample.CapsuleLow, 4);
		Assert.Equal(2f, sample.CapsuleHigh, 4);
		Assert.Equal(0.75f, sample.CapsuleFraction, 4);
	}

	[Theory]
	[InlineData(0f, 1f, 0f, 1f, 0f)]                    // facing −Z: +X is the right
	[InlineData(0f, 0f, -1f, 0f, 1f)]                   // and −Z is in front
	[InlineData(MathF.PI / 2f, 0f, -1f, 1f, 0f)]        // turned to face −X: −Z is now the right
	[InlineData(MathF.PI / 2f, -1f, 0f, 0f, 1f)]        // and −X is in front
	[InlineData(MathF.PI, -1f, 0f, 1f, 0f)]             // facing +Z: −X is the right
	public void LateralAndForward_FollowTheVictimsFacing(float yaw, float dx, float dz, float lateral, float forward)
	{
		HitSample sample = HitSample.Of(Standing, Origin, yaw, Origin + new Vector3(dx, 1f, dz), HitPose.Standing,
			HitShooter.Unit, 2);

		Assert.Equal(lateral, sample.Lateral, 4);
		Assert.Equal(forward, sample.Forward, 4);
	}

	[Fact]
	public void ACrouchedCapsuleBelowTheOrigin_IsMeasuredAsItIs()
	{
		// The crouch animation centres its 1.2 m capsule 0.3 m above the origin, so its lowest
		// point is below it: the sample keeps that rather than assuming the capsule starts at the feet.
		var crouched = new HitCapsule(Origin + new Vector3(0f, 0.2f, 0f), Origin + new Vector3(0f, 0.4f, 0f), 0.5f);
		HitSample sample = HitSample.Of(crouched, Origin, 0f, Origin + new Vector3(0f, 0.6f, 0f), HitPose.Crouched,
			HitShooter.Player, 1);

		Assert.Equal(-0.3f, sample.CapsuleLow, 4);
		Assert.Equal(0.9f, sample.CapsuleHigh, 4);
		Assert.Equal(0.75f, sample.CapsuleFraction, 4);
	}

	[Theory]
	[InlineData(0.2f, 0.4f)]
	[InlineData(-0.5f, 1f)]
	[InlineData(0.9f, 1f)]
	public void TheLateralFraction_IsAShareOfTheRadius_EitherSide(float lateral, float expected)
	{
		HitSample sample = HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(lateral, 1f, 0f),
			HitPose.Standing, HitShooter.Player, 1);

		Assert.Equal(expected, sample.LateralFraction, 4);
	}

	[Fact]
	public void TheCounter_BinsByShooterPoseHeightAndSide()
	{
		var counter = new HitSpreadCounter();
		counter.Record(HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(0f, 1.95f, 0f), HitPose.Standing,
			HitShooter.Player, 1));
		counter.Record(HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(0.45f, 1.2f, 0f), HitPose.Standing,
			HitShooter.Player, 1));
		counter.Record(HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(0.1f, 1.2f, 0f), HitPose.Crouched,
			HitShooter.Unit, 3));

		Assert.Equal(3, counter.Total);
		Assert.Equal(1, counter.Count(HitShooter.Player, HitPose.Standing, 9, outer: false));
		Assert.Equal(1, counter.Count(HitShooter.Player, HitPose.Standing, 6, outer: true));
		Assert.Equal(1, counter.Count(HitShooter.Unit, HitPose.Crouched, 6, outer: false));
		Assert.Equal(2, counter.Count(HitShooter.Player, HitPose.Standing));
		Assert.Equal(0, counter.Count(HitShooter.Unit, HitPose.Standing));
		Assert.Contains("player · standing 2:", counter.Summary());
		Assert.Contains("unit · crouched 1:", counter.Summary());

		counter.Clear();
		Assert.Equal(0, counter.Total);
		Assert.Equal(0, counter.Count(HitShooter.Player, HitPose.Standing));
	}

	[Fact]
	public void TheLogLine_IsInvariantCultureJson()
	{
		HitSample sample = HitSample.Of(Standing, Origin, 0f, Origin + new Vector3(0.25f, 1.5f, -0.4f),
			HitPose.Airborne, HitShooter.Player, 4);

		Assert.Equal("{\"kind\":\"hit\",\"tick\":120,\"victim\":3,\"h\":1.5,\"lat\":0.25,\"fwd\":0.4,\"lo\":0,"
			+ "\"hi\":2,\"r\":0.5,\"pose\":\"airborne\",\"shooter\":\"player\",\"weapon\":4}", sample.ToJson(120, 3));
	}
}
