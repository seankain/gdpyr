using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Taking cover (<see cref="PlayerCover"/>): what a wall is, the slide in and along it, where it
/// stops, when a body may pop up or lean out, and where a blind round or a grenade leaves from.
/// The walls here face +Z, so a body in cover faces −Z (yaw 0) and its right is +X.
/// </summary>
public class PlayerCoverTests
{
	private const float Dt = SimConfig.TickDelta;

	private static CoverContact Wall(CoverHeight height, float distance = PlayerCover.AttachMeters) => new()
	{
		Normal = Vector3.Back,
		Distance = distance,
		Height = height,
		TopMeters = height == CoverHeight.Low ? 1.2f : 0f,
		LeanClearRight = 2f,
		LeanClearLeft = 2f,
	};

	private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f)
	{
		Assert.True((expected - actual).Length() <= tolerance, $"expected {expected}, got {actual}");
	}

	// ---- what a wall is ----------------------------------------------------

	[Theory]
	[InlineData(0f, 0f, 1f)]
	[InlineData(1f, 0f, 0f)]
	[InlineData(-0.6f, 0f, 0.8f)]
	[InlineData(0.8f, 0f, -0.6f)]
	public void TheTangentRunsToTheRightOfABodyFacingTheWall(float x, float y, float z)
	{
		var normal = new Vector3(x, y, z);
		Aim.Angles(-normal, out float facing, out _);

		Near(ThirdPerson.Right(facing), PlayerCover.TangentOf(normal));
	}

	[Fact]
	public void UprightFacesAreWallsAndFloorsAreNot()
	{
		Assert.True(PlayerCover.IsWall(Vector3.Back));
		Assert.True(PlayerCover.IsWall(new Vector3(1f, 0.2f, 0f)));
		Assert.False(PlayerCover.IsWall(Vector3.Up));
		Assert.False(PlayerCover.IsWall(new Vector3(0.5f, 0.85f, 0f)));
		Assert.False(PlayerCover.IsWall(Vector3.Zero));
	}

	[Fact]
	public void TheLevelPartOfAFaceIsAUnitVector()
	{
		Near(Vector3.Right, PlayerCover.Level(new Vector3(2f, 0.4f, 0f)));
		Assert.Equal(Vector3.Zero, PlayerCover.Level(Vector3.Up));
	}

	[Fact]
	public void TwoRaysTellLowFromHigh()
	{
		Assert.Equal(CoverHeight.None, PlayerCover.Classify(false, false));
		Assert.Equal(CoverHeight.None, PlayerCover.Classify(false, true));
		Assert.Equal(CoverHeight.Low, PlayerCover.Classify(true, false));
		Assert.Equal(CoverHeight.High, PlayerCover.Classify(true, true));
	}

	[Fact]
	public void TheProbeHeightsAgreeWithTheBotsCoverBoard()
	{
		Assert.Equal(CoverBoard.MinHeightMeters, PlayerCover.MinProbeMeters);

		// A standing eye (1.5 m) clears a low wall by at least the board's fire clearance.
		Assert.True(PlayerCover.HighProbeMeters <= 1.5f - CoverBoard.FireClearanceMeters + 1e-5f);
	}

	[Fact]
	public void AttachedMeansAgainstTheFace()
	{
		Assert.True(Wall(CoverHeight.Low).Attached);
		Assert.True(Wall(CoverHeight.Low, PlayerCover.AttachMeters + PlayerCover.AttachToleranceMeters).Attached);
		Assert.False(Wall(CoverHeight.Low, PlayerCover.AttachMeters + PlayerCover.AttachToleranceMeters + 0.01f).Attached);
		Assert.False(Wall(CoverHeight.None).Attached);
	}

	// ---- the slide in and along --------------------------------------------

	[Fact]
	public void AFarWallIsSlidToAtTheSlideInSpeed()
	{
		Vector3 velocity = PlayerCover.Velocity(Wall(CoverHeight.High, 2.5f), Vector3.Zero, 1f, Dt, slide: true);

		Near(new Vector3(0f, 0f, -PlayerCover.SlideInMetersPerSecond), velocity);
	}

	[Fact]
	public void TheSlideInStopsAtTheAttachDistanceWithoutOvershooting()
	{
		const float gap = 0.05f;
		Vector3 velocity = PlayerCover.Velocity(Wall(CoverHeight.High, PlayerCover.AttachMeters + gap), Vector3.Zero,
			1f, Dt, slide: true);

		Assert.Equal(-gap, velocity.Z * Dt, 5);
		Assert.Equal(Vector3.Zero, PlayerCover.Velocity(Wall(CoverHeight.High), Vector3.Zero, 1f, Dt, slide: true));
	}

	[Fact]
	public void TooCloseIsEasedBackOut()
	{
		Vector3 velocity = PlayerCover.Velocity(Wall(CoverHeight.Low, PlayerCover.AttachMeters - 0.03f), Vector3.Zero,
			1f, Dt, slide: true);

		Assert.True(velocity.Z > 0f);
	}

	[Fact]
	public void TheSlideInCoversTheReachInUnderHalfASecond()
	{
		float distance = PlayerCover.ReachMeters;
		int ticks = 0;
		while (distance > PlayerCover.AttachMeters + 1e-4f && ticks < 120)
		{
			Vector3 velocity = PlayerCover.Velocity(Wall(CoverHeight.High, distance), Vector3.Zero, 1f, Dt, slide: true);
			distance += velocity.Z * Dt;
			ticks++;
		}

		Assert.True(ticks <= SimConfig.TickRate / 2, $"{ticks} ticks");
		Assert.Equal(PlayerCover.AttachMeters, distance, 4);
	}

	[Fact]
	public void TheWalkMovesTheBodyAlongTheFaceAtCoverSpeed()
	{
		Near(new Vector3(PlayerCover.HighMoveMetersPerSecond, 0f, 0f),
			PlayerCover.Velocity(Wall(CoverHeight.High), Vector3.Right, 1f, Dt, slide: true));
		Near(new Vector3(-PlayerCover.LowMoveMetersPerSecond, 0f, 0f),
			PlayerCover.Velocity(Wall(CoverHeight.Low), Vector3.Left, 1f, Dt, slide: true));

		// The kit's weight scales it, as it does every other gait.
		Near(new Vector3(PlayerCover.HighMoveMetersPerSecond * 0.8f, 0f, 0f),
			PlayerCover.Velocity(Wall(CoverHeight.High), Vector3.Right, 0.8f, Dt, slide: true));
	}

	[Fact]
	public void OnlyTheWalksShareAlongTheFaceMoves()
	{
		Vector3 wish = new Vector3(1f, 0f, -1f).Normalized();
		Vector3 velocity = PlayerCover.Velocity(Wall(CoverHeight.High), wish, 1f, Dt, slide: true);

		Assert.Equal(wish.X * PlayerCover.HighMoveMetersPerSecond, velocity.X, 5);
		Assert.Equal(0f, velocity.Z, 5);
	}

	[Fact]
	public void TheBodyStopsAtTheWallsEnd()
	{
		CoverContact contact = Wall(CoverHeight.High);
		contact.StopRight = true;

		Assert.Equal(Vector3.Zero, PlayerCover.Velocity(contact, Vector3.Right, 1f, Dt, slide: true));
		Assert.True(PlayerCover.Velocity(contact, Vector3.Left, 1f, Dt, slide: true).X < 0f);
	}

	[Fact]
	public void PeekingOrLeaningOnlyHolds()
	{
		Assert.Equal(Vector3.Zero, PlayerCover.Velocity(Wall(CoverHeight.Low), Vector3.Right, 1f, Dt, slide: false));
	}

	[Fact]
	public void WalkingSquarelyAwayLeavesCover()
	{
		CoverContact contact = Wall(CoverHeight.Low);

		Assert.True(PlayerCover.WalksAway(contact, Vector3.Back));
		Assert.True(PlayerCover.WalksAway(contact, new Vector3(0.6f, 0f, 0.8f)));
		Assert.False(PlayerCover.WalksAway(contact, new Vector3(0.8f, 0f, 0.6f)));
		Assert.False(PlayerCover.WalksAway(contact, Vector3.Forward));
		Assert.False(PlayerCover.WalksAway(contact, Vector3.Zero));
	}

	// ---- peeking and leaning -----------------------------------------------

	[Fact]
	public void LowCoverPeeksByStandingWhenThereIsRoom()
	{
		Assert.True(PlayerCover.MayPeek(Wall(CoverHeight.Low), roomToStand: true));
		Assert.False(PlayerCover.MayPeek(Wall(CoverHeight.Low), roomToStand: false));
		Assert.False(PlayerCover.MayPeek(Wall(CoverHeight.Low, 1.5f), roomToStand: true));
	}

	[Fact]
	public void HighCoverPeeksOnlyAtAnEndWithRoomToLean()
	{
		CoverContact contact = Wall(CoverHeight.High);
		Assert.False(PlayerCover.MayPeek(contact, roomToStand: true));

		contact.EdgeRight = true;
		Assert.True(PlayerCover.MayPeek(contact, roomToStand: false));

		contact.LeanClearRight = PlayerCover.MinLeanMeters - 0.01f;
		Assert.False(PlayerCover.MayPeek(contact, roomToStand: true));
	}

	[Fact]
	public void TheLeanGoesOutOfTheOnlyEndInReach()
	{
		CoverContact contact = Wall(CoverHeight.High);
		Assert.Equal(0, PlayerCover.LeanSide(contact, 0f));

		contact.EdgeLeft = true;
		Assert.Equal(-1, PlayerCover.LeanSide(contact, 0f));

		contact.EdgeLeft = false;
		contact.EdgeRight = true;
		Assert.Equal(1, PlayerCover.LeanSide(contact, 0f));
	}

	[Fact]
	public void ANarrowPillarIsLeanedRoundTheSideTheLookFaces()
	{
		CoverContact contact = Wall(CoverHeight.High);
		contact.EdgeRight = true;
		contact.EdgeLeft = true;

		Assert.Equal(1, PlayerCover.LeanSide(contact, 0f));
		Assert.Equal(1, PlayerCover.LeanSide(contact, -0.5f));
		Assert.Equal(-1, PlayerCover.LeanSide(contact, 0.5f));

		// No room on the side looked at: the other side.
		contact.LeanClearLeft = 0.2f;
		Assert.Equal(1, PlayerCover.LeanSide(contact, 0.5f));
	}

	[Fact]
	public void TheLeanIsCutShortByWhatIsInTheWay()
	{
		CoverContact contact = Wall(CoverHeight.High);
		Assert.Equal(PlayerCover.LeanMeters, PlayerCover.LeanReach(contact, 1));

		contact.LeanClearLeft = 0.7f;
		Assert.Equal(0.7f - PlayerCover.LeanClearanceMeters, PlayerCover.LeanReach(contact, -1), 5);

		contact.LeanClearLeft = 0.1f;
		Assert.Equal(0f, PlayerCover.LeanReach(contact, -1));
		Assert.Equal(0f, PlayerCover.LeanReach(contact, 0));
	}

	[Fact]
	public void TheLeanOffsetRunsAlongTheFace()
	{
		CoverContact contact = Wall(CoverHeight.High);

		Near(new Vector3(PlayerCover.LeanMeters, 0f, 0f), PlayerCover.LeanOffset(contact, 1));
		Near(new Vector3(-PlayerCover.LeanMeters, 0f, 0f), PlayerCover.LeanOffset(contact, -1));
		Assert.Equal(Vector3.Zero, PlayerCover.LeanOffset(contact, 0));
	}

	[Fact]
	public void ALeanFromTheStopReachesPastTheWallsEnd()
	{
		// Stopped EdgeStopMeters inside the end, a full lean puts the eye this far past it.
		Assert.True(PlayerCover.LeanMeters - PlayerCover.EdgeMeters >= 0.3f);
		Assert.True(PlayerCover.EdgeMeters > PlayerCover.EdgeStopMeters);
	}

	// ---- blind fire and grenades -------------------------------------------

	[Fact]
	public void BlindFireIsOverALowWallOrRoundTheEndOfAHighOne()
	{
		Assert.True(PlayerCover.MayBlindFire(Wall(CoverHeight.Low)));
		Assert.False(PlayerCover.MayBlindFire(Wall(CoverHeight.Low, 1.4f)));
		Assert.False(PlayerCover.MayBlindFire(Wall(CoverHeight.None)));

		CoverContact high = Wall(CoverHeight.High);
		Assert.False(PlayerCover.MayBlindFire(high));
		Assert.False(PlayerCover.MayThrow(high));

		high.EdgeLeft = true;
		Assert.True(PlayerCover.MayBlindFire(high));
		Assert.True(PlayerCover.MayThrow(high));
	}

	[Fact]
	public void ABlindRoundOverALowWallLeavesAboveItsTop()
	{
		CoverContact contact = Wall(CoverHeight.Low);
		var floor = new Vector3(3f, 0.5f, 2f);

		Vector3 origin = PlayerCover.BlindOrigin(contact, floor, 0f);

		Near(new Vector3(3f, 0.5f + 1.2f + PlayerCover.OverTopMeters,
			2f - PlayerCover.AttachMeters - PlayerCover.OverFaceMeters), origin);
	}

	[Fact]
	public void AGrenadeOverALowWallLeavesHigherThanABlindRound()
	{
		CoverContact contact = Wall(CoverHeight.Low);

		Vector3 grenade = PlayerCover.ThrowOrigin(contact, Vector3.Zero, 0f);
		Vector3 round = PlayerCover.BlindOrigin(contact, Vector3.Zero, 0f);

		Assert.Equal(1.2f + PlayerCover.ThrowOverTopMeters, grenade.Y, 5);
		Assert.True(grenade.Y > round.Y);
		Assert.Equal(round.Z, grenade.Z, 5);
	}

	[Fact]
	public void RoundTheEndOfHighCoverTheOriginsAreOutAlongTheLean()
	{
		CoverContact contact = Wall(CoverHeight.High);
		contact.EdgeRight = true;

		Near(new Vector3(PlayerCover.LeanMeters, PlayerCover.ShoulderMeters, 0f),
			PlayerCover.BlindOrigin(contact, Vector3.Zero, 0f));
		Near(new Vector3(PlayerCover.LeanMeters, PlayerCover.HeadMeters, 0f),
			PlayerCover.ThrowOrigin(contact, Vector3.Zero, 0f));
	}

	[Fact]
	public void OutOfCoverSlidingInOrPoppedOutTheWeaponFiresInTheOpen()
	{
		CoverContact low = Wall(CoverHeight.Low);

		Assert.Equal(CoverFire.Open, PlayerCover.Fire(false, false, low));
		Assert.Equal(CoverFire.Open, PlayerCover.Fire(true, true, low));
		Assert.Equal(CoverFire.Open, PlayerCover.Fire(true, false, Wall(CoverHeight.Low, 2f)));
	}

	[Fact]
	public void AgainstTheWallTheWeaponFiresBlindOrNotAtAll()
	{
		Assert.Equal(CoverFire.Blind, PlayerCover.Fire(true, false, Wall(CoverHeight.Low)));

		CoverContact high = Wall(CoverHeight.High);
		Assert.Equal(CoverFire.Blocked, PlayerCover.Fire(true, false, high));

		high.EdgeRight = true;
		Assert.Equal(CoverFire.Blind, PlayerCover.Fire(true, false, high));
	}

	[Fact]
	public void BehindHighCoverTheTriggerAndTheThrowAreDead()
	{
		const ushort held = (ushort)(InputButtons.Fire | InputButtons.Grenade | InputButtons.Ads | InputButtons.Reload);

		Assert.Equal(held, PlayerCover.WeaponButtons(held, CoverFire.Open, melee: false));
		Assert.Equal(held, PlayerCover.WeaponButtons(held, CoverFire.Blind, melee: false));
		Assert.Equal((ushort)(InputButtons.Ads | InputButtons.Reload),
			PlayerCover.WeaponButtons(held, CoverFire.Blocked, melee: false));

		// A swing hits whatever is in front, the wall included.
		Assert.Equal((ushort)(InputButtons.Fire | InputButtons.Ads | InputButtons.Reload),
			PlayerCover.WeaponButtons(held, CoverFire.Blocked, melee: true));
	}

	[Fact]
	public void ABlindRoundLeavesInsideTheBlindConeAboutTheKickedAim()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Default, PrimaryParts.Plan);
		float cone = PlayerCover.BlindCone(Recoil.Cone(stats.Recoil, stats.Weapon, 0f));
		Assert.True(cone >= PlayerCover.BlindConeRadians);

		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		Vector3 aim = Aim.Direction(0.4f, 0.1f);
		float widest = 0f;
		for (int shot = 0; shot < 400; shot++)
		{
			state.ShotIndex = (uint)shot;
			Vector3 kicked = Recoil.Apply(aim, state.KickPitch, state.KickYaw);
			float off = kicked.AngleTo(WeaponSim.BlindFireDirection(state, stats.Weapon, stats.Recoil, 7, aim));
			Assert.True(off <= cone + 1e-5f, $"{off} > {cone}");
			widest = MathF.Max(widest, off);
		}

		// Wider than an aimed round can go: the cone is used, not just allowed.
		Assert.True(widest > Recoil.Cone(stats.Recoil, stats.Weapon, 1f));
	}

	[Fact]
	public void BlindRoundsSpreadAtLeastTheBlindCone()
	{
		Assert.Equal(PlayerCover.BlindConeRadians, PlayerCover.BlindCone(0.02f));
		Assert.Equal(0.2f, PlayerCover.BlindCone(0.2f));
		Assert.Equal(6f, PlayerCover.BlindConeRadians * 180f / MathF.PI, 3);
	}
}
