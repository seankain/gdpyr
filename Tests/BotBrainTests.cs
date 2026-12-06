using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

public class BotBrainTests
{
	private const int BotPeerId = BotRoster.FirstPeerId;

	/// <summary>
	/// The shipped profile with the error cone taken out. The cone is tested on its
	/// own; everything else is easier to reason about when the bot aims where it
	/// means to.
	/// </summary>
	private static readonly BotTraits Steady = new(
		turnRateRadians: 4.5f,
		aimConeRadians: 0f,
		aimJitterTicks: 20,
		reactionTicks: 12,
		engageRangeMeters: 70f,
		preferredRangeMeters: 25f,
		sensorRadiusMeters: 80f,
		fireAngleRadians: Spread.ConeFromDegrees(6f),
		strafePeriodTicks: 45);

	private static BotSituation Situation(bool alive = true, float yaw = 0f, float pitch = 0f, float speed = 0f,
		bool hasTarget = false, Vector3 aimDirection = default, float targetDistance = 999f,
		bool targetVisible = false, int ticksOnTarget = 0, bool hasDestination = false,
		Vector3 moveDirection = default, float destinationDistance = 0f, bool stuck = false,
		bool needsReload = false, bool semiAutomatic = false, bool inCover = false, bool reloading = false,
		Vector3 grenadeAim = default) =>
		new(alive, yaw, pitch, speed, hasTarget, aimDirection, targetDistance, targetVisible, ticksOnTarget,
			hasDestination, moveDirection, destinationDistance, stuck, needsReload, semiAutomatic,
			inCover: inCover, reloading: reloading, grenadeAim: grenadeAim);

	// ---- movement axes -----------------------------------------------------

	[Theory]
	[InlineData(0f)]
	[InlineData(1.2f)]
	[InlineData(-2.7f)]
	[InlineData(3.1415f)]
	public void MoveAxes_AreTheInverseOfTheMovementStepsDirection(float yaw)
	{
		// The character will feed these straight back through Movement.Direction, so
		// anything but an exact inverse is a bot that walks at an angle to where it
		// meant to go.
		Vector3 wanted = new Vector3(0.3f, 0f, -0.9f).Normalized();

		Vector3 got = Movement.Direction(BotBrain.MoveAxes(wanted, yaw), yaw);

		Assert.Equal(wanted.X, got.X, precision: 4);
		Assert.Equal(wanted.Z, got.Z, precision: 4);
	}

	[Fact]
	public void MoveAxes_AreNeverLongerThanOne()
	{
		// An axis pair past unit length survives quantization and would buy the bot
		// speed the movement step does not give a player.
		Assert.True(BotBrain.MoveAxes(new Vector3(9f, 0f, -9f), 0.5f).Length() <= 1.0001f);
	}

	[Fact]
	public void MoveAxes_AreZeroForNowhereToGo()
	{
		Assert.Equal(Vector2.Zero, BotBrain.MoveAxes(Vector3.Zero, 1f));
		Assert.Equal(Vector2.Zero, BotBrain.MoveAxes(Vector3.Up, 1f));
	}

	// ---- aiming ------------------------------------------------------------

	[Fact]
	public void Slew_TurnsTheShortWayAndNoFurtherThanItMay()
	{
		Assert.Equal(0.1f, BotBrain.Slew(0f, 1f, 0.1f), precision: 5);
		Assert.Equal(-0.1f, BotBrain.Slew(0f, -1f, 0.1f), precision: 5);

		// Across the wrap: 6.0 rad is a short turn clockwise from 0, not a long one
		// the other way.
		Assert.Equal(-0.1f, BotBrain.Slew(0f, 6f, 0.1f), precision: 5);
	}

	[Fact]
	public void Aim_TurnsNoFasterThanTheTraitsAllow()
	{
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: true),
			Steady);

		// One tick of turn, not a snap onto the target. Measured as a difference,
		// because the wire's yaw is unsigned: a small turn left comes back as 6.2 rad.
		float turned = Mathf.Abs(Mathf.AngleDifference(0f, frame.YawRadians));

		Assert.InRange(turned, 0f, (Steady.TurnRateRadians * SimConfig.TickDelta) + 0.01f);
	}

	[Fact]
	public void Aim_ConvergesOnTheTargetOverAFewTicks()
	{
		float yaw = 0f;
		float pitch = 0f;

		for (uint tick = 0; tick < 60; tick++)
		{
			InputFrame frame = BotBrain.Frame(tick, BotPeerId,
				Situation(yaw: yaw, pitch: pitch, hasTarget: true, aimDirection: Vector3.Right,
					targetDistance: 30f, targetVisible: true, ticksOnTarget: (int)tick),
				Steady);

			yaw = frame.YawRadians;
			pitch = frame.PitchRadians;
		}

		Aim.Angles(Vector3.Right, out float wantedYaw, out _);
		Assert.Equal(0f, Mathf.AngleDifference(yaw, wantedYaw), precision: 2);
	}

	[Fact]
	public void Aim_FollowsTheWayItIsWalkingWhenThereIsNothingToShoot()
	{
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(yaw: 0f, hasDestination: true, moveDirection: Vector3.Left, destinationDistance: 40f),
			Steady);

		// Left is -X, which is a quarter turn from the -Z it starts facing: it should
		// have begun turning that way rather than staying put.
		Assert.True(frame.YawRadians > 0f);
	}

	[Fact]
	public void Aim_ErrorIsHeldForAWholeJitterWindowRatherThanReRolledPerTick()
	{
		// Per-tick noise averages out over a burst and makes a bot more accurate the
		// longer it fires; a held offset is a bot that is simply mis-tracking.
		var jittery = new BotTraits(turnRateRadians: 100f, aimConeRadians: Spread.ConeFromDegrees(10f),
			aimJitterTicks: 20, reactionTicks: 0, engageRangeMeters: 70f, preferredRangeMeters: 25f,
			sensorRadiusMeters: 80f, fireAngleRadians: Spread.ConeFromDegrees(30f), strafePeriodTicks: 45);

		BotSituation situation = Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 30f,
			targetVisible: true, ticksOnTarget: 30);

		InputFrame first = BotBrain.Frame(0, BotPeerId, situation, jittery);
		InputFrame sameWindow = BotBrain.Frame(19, BotPeerId, situation, jittery);
		InputFrame nextWindow = BotBrain.Frame(20, BotPeerId, situation, jittery);

		Assert.Equal((int)first.Yaw, (int)sameWindow.Yaw);
		Assert.NotEqual((int)first.Yaw, (int)nextWindow.Yaw);
	}

	// ---- the trigger -------------------------------------------------------

	[Fact]
	public void Fire_OnlyOnceItHasBothSeenTheTargetAndTurnedOntoIt()
	{
		BotSituation aimed = Situation(yaw: YawTowards(Vector3.Right), hasTarget: true,
			aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: true, ticksOnTarget: 30);

		Assert.True(BotBrain.ShouldFire(aimed, Steady, aimed.Yaw, aimed.Pitch));
	}

	[Fact]
	public void Fire_WaitsOutTheReactionTime()
	{
		BotSituation fresh = Situation(yaw: YawTowards(Vector3.Right), hasTarget: true,
			aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: true, ticksOnTarget: 1);

		Assert.False(BotBrain.ShouldFire(fresh, Steady, fresh.Yaw, fresh.Pitch));
	}

	[Fact]
	public void Fire_NotWhileTheShotIsBlocked()
	{
		// Visibility is where "a friendly is standing in front of me" ends up
		// (BotPilot.FriendlyInLineOfFire), so this is the friendly-fire guard.
		BotSituation blocked = Situation(yaw: YawTowards(Vector3.Right), hasTarget: true,
			aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: false, ticksOnTarget: 30);

		Assert.False(BotBrain.ShouldFire(blocked, Steady, blocked.Yaw, blocked.Pitch));
	}

	[Fact]
	public void Fire_NotPastItsEngagementRange()
	{
		BotSituation far = Situation(yaw: YawTowards(Vector3.Right), hasTarget: true,
			aimDirection: Vector3.Right, targetDistance: 200f, targetVisible: true, ticksOnTarget: 30);

		Assert.False(BotBrain.ShouldFire(far, Steady, far.Yaw, far.Pitch));
	}

	[Fact]
	public void Fire_NotWhileStillSwingingOntoTheTarget()
	{
		BotSituation turning = Situation(yaw: 0f, hasTarget: true, aimDirection: Vector3.Right,
			targetDistance: 30f, targetVisible: true, ticksOnTarget: 30);

		Assert.False(BotBrain.ShouldFire(turning, Steady, turning.Yaw, turning.Pitch));
	}

	// ---- the rest of the buttons -------------------------------------------

	[Fact]
	public void ADeadBotHoldsItsAnglesAndNothingElse()
	{
		InputFrame frame = BotBrain.Frame(10, BotPeerId,
			Situation(alive: false, yaw: 1.2f, pitch: -0.3f, hasTarget: true, aimDirection: Vector3.Right,
				targetVisible: true, ticksOnTarget: 60, stuck: true),
			Steady);

		Assert.Equal(0, (int)frame.Buttons);
		Assert.Equal(0, (int)frame.MoveX);
		Assert.Equal(0, (int)frame.MoveZ);
		Assert.Equal(1.2f, frame.YawRadians, precision: 2);
	}

	[Fact]
	public void Sprint_OnlyWhenMovingFarWithNothingToShootAt()
	{
		InputFrame running = BotBrain.Frame(0, BotPeerId,
			Situation(speed: 4f, hasDestination: true, moveDirection: Vector3.Forward,
				destinationDistance: 60f),
			Steady);

		Assert.True(running.Held(InputButtons.Sprint));

		// Standing still: sprint is edge-triggered out of the walking state, and a
		// press made while idle is an edge the FSM never sees again.
		InputFrame standing = BotBrain.Frame(0, BotPeerId,
			Situation(speed: 0f, hasDestination: true, moveDirection: Vector3.Forward,
				destinationDistance: 60f),
			Steady);

		Assert.False(standing.Held(InputButtons.Sprint));

		InputFrame fighting = BotBrain.Frame(0, BotPeerId,
			Situation(speed: 4f, hasTarget: true, aimDirection: Vector3.Right, targetDistance: 40f,
				targetVisible: true, hasDestination: true, moveDirection: Vector3.Forward,
				destinationDistance: 60f),
			Steady);

		Assert.False(fighting.Held(InputButtons.Sprint));
	}

	/// <summary>
	/// The stamina meter (docs/ARMOUR_LAYERS.md §3.3): a sprint under way is held until the meter
	/// is spent, then the key is let go — the walking state needs a fresh press to sprint again —
	/// and pressed again only once half the meter is back, not at the fifth a sprint needs to
	/// start, so a winded bot walks a while rather than stuttering.
	/// </summary>
	[Theory]
	[InlineData(true, 1f, true)]
	[InlineData(true, 0.01f, true)]
	[InlineData(true, 0f, false)]
	[InlineData(false, 0f, false)]
	[InlineData(false, 0.2f, false)]
	[InlineData(false, 0.49f, false)]
	[InlineData(false, 0.5f, true)]
	[InlineData(false, 1f, true)]
	public void Sprint_IsHeldWhileTheMeterLasts_AndPressedAgainAtHalf(bool sprinting, float stamina, bool held)
	{
		var situation = new BotSituation(alive: true, yaw: 0f, pitch: 0f, speed: 4f, hasTarget: false,
			aimDirection: default, targetDistance: 999f, targetVisible: false, ticksOnTarget: 0, hasDestination: true,
			moveDirection: Vector3.Forward, destinationDistance: 60f, stuck: false, needsReload: false,
			stamina: stamina, sprinting: sprinting);

		Assert.Equal(held, BotBrain.Frame(0, BotPeerId, situation, Steady).Held(InputButtons.Sprint));
		Assert.Equal(0.5f, BotBrain.SprintResumeFraction);
	}

	[Fact]
	public void Jump_WhenWedged()
	{
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(hasDestination: true, moveDirection: Vector3.Forward, destinationDistance: 30f,
				stuck: true),
			Steady);

		Assert.True(frame.Held(InputButtons.Jump));
	}

	[Fact]
	public void Reload_BetweenFightsAndNotDuringOne()
	{
		InputFrame quiet = BotBrain.Frame(0, BotPeerId, Situation(needsReload: true), Steady);
		Assert.True(quiet.Held(InputButtons.Reload));

		InputFrame engaged = BotBrain.Frame(0, BotPeerId,
			Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: true,
				needsReload: true),
			Steady);

		Assert.False(engaged.Held(InputButtons.Reload));
	}

	// ---- strafing ----------------------------------------------------------

	[Fact]
	public void Strafe_HoldsItsDirectionForAWholePeriod()
	{
		float first = BotBrain.StrafeSign(0, BotPeerId, 45);

		Assert.Equal(first, BotBrain.StrafeSign(44, BotPeerId, 45));
		Assert.Equal(1f, Mathf.Abs(first));
	}

	[Fact]
	public void Strafe_DoesNotHaveEveryBotMirroringEveryOther()
	{
		bool differs = false;
		for (int slot = 1; slot < BotRoster.MaxBots && !differs; slot++)
		{
			differs = BotBrain.StrafeSign(0, BotRoster.PeerIdFor(0), 45)
				!= BotBrain.StrafeSign(0, BotRoster.PeerIdFor(slot), 45);
		}

		Assert.True(differs);
	}

	[Fact]
	public void AtItsPreferredRangeItStrafesAcrossTheTargetRatherThanIntoIt()
	{
		// Standing still in the open while exchanging fire is the single thing that
		// makes a bot read as a target rather than an opponent.
		float yaw = YawTowards(Vector3.Right);
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(yaw: yaw, hasTarget: true, aimDirection: Vector3.Right, targetDistance: 10f,
				targetVisible: true, ticksOnTarget: 30),
			Steady);

		Vector3 world = Movement.Direction(frame.MoveAxes, frame.YawRadians);

		Assert.NotEqual(Vector3.Zero, world);
		Assert.Equal(0f, world.Dot(Vector3.Right), precision: 1);
	}

	// ---- cover (docs/COVER.md §5) --------------------------------------------

	[Fact]
	public void InCoverItHoldsItsSpotRatherThanStrafingOutOfIt()
	{
		float yaw = YawTowards(Vector3.Right);
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(yaw: yaw, hasTarget: true, aimDirection: Vector3.Right, targetDistance: 10f,
				targetVisible: true, ticksOnTarget: 30, inCover: true),
			Steady);

		Assert.Equal(Vector2.Zero, frame.MoveAxes);
		Assert.True(frame.Held(InputButtons.Fire));
		Assert.False(frame.Held(InputButtons.Crouch));
	}

	[Fact]
	public void InCoverItStepsBackIntoItsSpotWhenShovedOff()
	{
		InputFrame frame = BotBrain.Frame(0, BotPeerId,
			Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 10f, targetVisible: true,
				ticksOnTarget: 30, hasDestination: true, moveDirection: Vector3.Back, destinationDistance: 0.8f,
				inCover: true),
			Steady);

		Vector3 world = Movement.Direction(frame.MoveAxes, frame.YawRadians);
		Assert.True(world.Dot(Vector3.Back) > 0.9f);
	}

	[Fact]
	public void InCoverItReloadsWhenTheFightIsOutOfSightAndNotWhileItIsIn()
	{
		InputFrame hidden = BotBrain.Frame(0, BotPeerId,
			Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: false,
				needsReload: true, inCover: true),
			Steady);
		Assert.True(hidden.Held(InputButtons.Reload));

		InputFrame open = BotBrain.Frame(0, BotPeerId,
			Situation(hasTarget: true, aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: false,
				needsReload: true),
			Steady);
		Assert.False(open.Held(InputButtons.Reload));
	}

	[Fact]
	public void InCoverItCrouchesBehindTheWallWhileItReloads()
	{
		InputFrame down = BotBrain.Frame(0, BotPeerId, Situation(inCover: true, reloading: true), Steady);
		Assert.True(down.Held(InputButtons.Crouch));

		InputFrame up = BotBrain.Frame(0, BotPeerId, Situation(inCover: true), Steady);
		Assert.False(up.Held(InputButtons.Crouch));

		InputFrame open = BotBrain.Frame(0, BotPeerId, Situation(reloading: true), Steady);
		Assert.False(open.Held(InputButtons.Crouch));
	}

	// ---- one round per pull ------------------------------------------------

	private static readonly WeaponStats Dmr = new(FireMode.Semi, WeaponStats.TicksPerShot(120f), 10,
		WeaponStats.SecondsToTicks(2.4f), 0f);

	private static readonly WeaponStats Launcher = new(FireMode.Single, WeaponStats.TicksPerShot(40f), 1,
		WeaponStats.SecondsToTicks(2.5f), 0f);

	private static readonly WeaponStats Rifle = new(FireMode.Auto, WeaponStats.TicksPerShot(600f), 30,
		WeaponStats.SecondsToTicks(2.2f), 0f);

	/// <summary>
	/// Rounds a bot sitting on a target fires over <paramref name="ticks"/>, through
	/// the weapon step a player's frames go through.
	/// </summary>
	private static int ShotsOnTarget(in WeaponStats stats, int ticks)
	{
		BotSituation onTarget = Situation(yaw: YawTowards(Vector3.Right), hasTarget: true,
			aimDirection: Vector3.Right, targetDistance: 30f, targetVisible: true, ticksOnTarget: 30,
			semiAutomatic: stats.Mode != FireMode.Auto);

		WeaponState weapon = WeaponState.Ready(0, stats);
		ushort previous = 0;
		int shots = 0;

		for (uint tick = 0; tick < ticks; tick++)
		{
			InputFrame frame = BotBrain.Frame(tick, BotPeerId, onTarget, Steady);
			var input = new InputContext(frame, previous, SimConfig.TickDelta);
			if (WeaponSim.Step(ref weapon, stats, input, tick) == WeaponAction.Fire)
			{
				shots++;
			}
			previous = frame.Buttons;
		}

		return shots;
	}

	[Fact]
	public void ADmrIsFiredAtItsCadenceNotOncePerTarget()
	{
		// A semi-automatic weapon fires on the press. A trigger held down for as long
		// as the bot is on target is one press, and one round — which is what every
		// DMR bot did before it learned to let go.
		Assert.Equal(3, ShotsOnTarget(Dmr, SimConfig.TickRate * 3 / 2));
	}

	[Fact]
	public void ALauncherIsReloadedAndFiredAgain()
	{
		// One round at tick 0; the first pull after its 90-tick cycle starts the
		// reload (WeaponSim: an empty magazine reloads itself on the trigger), which
		// is 150 ticks; the pull after that fires, at 242; and again at 484. Held
		// down, the first round is the only one.
		Assert.Equal(3, ShotsOnTarget(Launcher, 500));
	}

	[Fact]
	public void AnAutomaticIsStillHeldDown()
	{
		// Letting go of an automatic every other tick would halve a rifle's rate of
		// fire at 600 rpm and above.
		Assert.Equal(10, ShotsOnTarget(Rifle, SimConfig.TickRate));
	}

	private static float YawTowards(Vector3 direction)
	{
		Aim.Angles(direction, out float yaw, out _);
		return yaw;
	}

	// ---- hand grenades (docs/NETCODE.md §10.9) ---------------------------------------

	[Fact]
	public void AThrowItIsPointedAt_IsThrown_AndHoldsItsFire()
	{
		// Looking along the arc the pilot worked out, at a target it has reacted to.
		Vector3 arc = GrenadeSim.LookFor(GrenadeSim.ThrowDirection(0f, 0.2f));
		Aim.Angles(arc, out float yaw, out float pitch);
		BotSituation situation = Situation(yaw: yaw, pitch: pitch, hasTarget: true,
			aimDirection: Vector3.Forward, targetDistance: 18f, targetVisible: true, ticksOnTarget: 60,
			grenadeAim: arc);

		var even = (InputButtons)BotBrain.Frame(100, 7, situation, Steady).Buttons;
		var odd = (InputButtons)BotBrain.Frame(101, 7, situation, Steady).Buttons;

		Assert.True(even.HasFlag(InputButtons.Grenade));
		Assert.False(odd.HasFlag(InputButtons.Grenade));
		Assert.False(even.HasFlag(InputButtons.Fire));
		Assert.False(odd.HasFlag(InputButtons.Fire));
	}

	[Fact]
	public void ABotPressesAndReleases_SoAWholeLifesGrenadesGo()
	{
		// The key fires on the press (GrenadeSim.Step): held for good, one grenade a life.
		Vector3 arc = Aim.Direction(0f, 0.25f);
		BotSituation situation = Situation(yaw: 0f, pitch: 0.25f, hasTarget: true, aimDirection: Vector3.Forward,
			targetDistance: 18f, targetVisible: false, ticksOnTarget: 60, grenadeAim: arc);

		GrenadeState grenades = GrenadeState.Full(GrenadeSim.Carried);
		ushort previous = 0;
		for (uint tick = 0; tick < 600; tick++)
		{
			InputFrame frame = BotBrain.Frame(tick, 7, situation, Steady);
			GrenadeSim.Step(ref grenades, new InputContext(frame, previous, SimConfig.TickDelta), tick);
			previous = frame.Buttons;
		}

		Assert.Equal(0, grenades.Count);
	}

	[Fact]
	public void AThrowWaitsForTheBotToReact_AndToBePointedRight()
	{
		Vector3 arc = Aim.Direction(0f, 0.3f);

		BotSituation early = Situation(yaw: 0f, pitch: 0.3f, hasTarget: true, aimDirection: Vector3.Forward,
			targetDistance: 18f, ticksOnTarget: Steady.ReactionTicks - 1, grenadeAim: arc);
		Assert.False(BotBrain.ShouldThrow(early, Steady, 0f, 0.3f));

		BotSituation reacted = Situation(yaw: 0f, pitch: 0.3f, hasTarget: true, aimDirection: Vector3.Forward,
			targetDistance: 18f, ticksOnTarget: Steady.ReactionTicks, grenadeAim: arc);
		Assert.True(BotBrain.ShouldThrow(reacted, Steady, 0f, 0.3f));

		// Still looking level, twenty degrees under the arc.
		Assert.False(BotBrain.ShouldThrow(reacted, Steady, 0f, -0.05f));
	}

	[Fact]
	public void WithNoThrowToMake_ABotShootsAsItAlwaysHas()
	{
		BotSituation situation = Situation(yaw: 0f, pitch: 0f, hasTarget: true, aimDirection: Vector3.Forward,
			targetDistance: 18f, targetVisible: true, ticksOnTarget: 60);

		var buttons = (InputButtons)BotBrain.Frame(100, 7, situation, Steady).Buttons;

		Assert.True(buttons.HasFlag(InputButtons.Fire));
		Assert.False(buttons.HasFlag(InputButtons.Grenade));
	}

	[Fact]
	public void WindingUpAThrow_ABotLooksUpTheArc()
	{
		Vector3 arc = Aim.Direction(0f, 0.35f);
		BotSituation situation = Situation(yaw: 0f, pitch: 0f, hasTarget: true, aimDirection: Vector3.Forward,
			targetDistance: 18f, ticksOnTarget: 60, grenadeAim: arc);

		InputFrame frame = BotBrain.Frame(100, 7, situation, Steady);

		// Turning towards it at the bot's own rate, not snapping to it.
		Assert.True(frame.PitchRadians > 0f);
		Assert.True(frame.PitchRadians <= Steady.TurnRateRadians * SimConfig.TickDelta + 0.001f);
	}

	// ---- a dry primary (docs/LOADOUT.md L-D14) ------------------------------------

	private static BotSituation Armed(int slot, bool primaryDry, bool hasTarget = true) =>
		new(true, 0f, 0f, 0f, hasTarget, Vector3.Forward, 30f, hasTarget, 100, false, default, 0f, false, false,
			slot: slot, primaryDry: primaryDry);

	[Fact]
	public void ADryPrimaryIsPutAwayForThePistol()
	{
		InputFrame frame = BotBrain.Frame(10, 1073741826, Armed(SimConfig.LargeSlot, primaryDry: true), Steady);
		Assert.True(frame.Held(InputButtons.Weapon2));
		Assert.False(frame.Held(InputButtons.Weapon3));

		// Out of a fight as well as in one: an empty rifle is no weapon between fights either.
		frame = BotBrain.Frame(10, 1073741826, Armed(SimConfig.LargeSlot, primaryDry: true, hasTarget: false), Steady);
		Assert.True(frame.Held(InputButtons.Weapon2));
	}

	[Fact]
	public void ThePrimaryComesBackOnceItHasRounds()
	{
		InputFrame frame = BotBrain.Frame(10, 1073741826, Armed(SimConfig.SidearmSlot, primaryDry: false), Steady);
		Assert.True(frame.Held(InputButtons.Weapon3));
		Assert.False(frame.Held(InputButtons.Weapon2));
	}

	[Fact]
	public void ABotWithRoundsOrAlreadyOnThePistolTouchesNoWeaponKey()
	{
		foreach (BotSituation situation in new[]
		{
			Armed(SimConfig.LargeSlot, primaryDry: false),
			Armed(SimConfig.SidearmSlot, primaryDry: true),
		})
		{
			InputFrame frame = BotBrain.Frame(10, 1073741826, situation, Steady);
			Assert.False(frame.Held(InputButtons.Weapon1));
			Assert.False(frame.Held(InputButtons.Weapon2));
			Assert.False(frame.Held(InputButtons.Weapon3));
		}

		// What every existing caller builds: the primary up and not dry.
		Assert.False(BotBrain.Frame(10, 1073741826, Situation(), Steady).Held(InputButtons.Weapon2));
	}

	// ---- the use key (docs/GROUND_VEHICLES.md §10, GV8) ----------------------------

	private static BotSituation Tapping(bool useDown) =>
		new(true, 0f, 0f, 0f, false, Vector3.Zero, 999f, false, 0, false, Vector3.Zero, 0f, false, false,
			useDown: useDown);

	[Fact]
	public void ABotsTapOfTheUseKey_IsATapEveryEightTicks_FirstFourTicksIn_AndNeverAHold()
	{
		const uint since = 1000;
		var tracker = new UseTracker();
		ushort previous = 0;
		int taps = 0;
		int holds = 0;
		uint first = 0;
		for (uint tick = since; tick < since + 64; tick++)
		{
			InputFrame frame = BotBrain.Frame(tick, 1073741826, Tapping(BotBrain.UseDown(tick, since)), Steady);
			UseIntent intent = tracker.Sample(new InputContext(frame, previous, SimConfig.TickDelta));
			previous = frame.Buttons;
			taps += intent == UseIntent.Tap ? 1 : 0;
			holds += intent == UseIntent.Hold ? 1 : 0;
			if (intent == UseIntent.Tap && first == 0)
			{
				first = tick;
			}
		}

		Assert.Equal(8, taps);
		Assert.Equal(0, holds);
		Assert.Equal(since + (uint)BotBrain.UseTapTicks, first);
		Assert.True(BotBrain.UseTapTicks < UseTracker.HoldTicks);
	}

	[Fact]
	public void ABotNotTapping_NeverHasTheUseKeyDown()
	{
		for (uint tick = 0; tick < 64; tick++)
		{
			Assert.False(BotBrain.Frame(tick, 1073741826, Tapping(false), Steady).Held(InputButtons.Use));
		}

		// And a tap asked for from a later tick is not down before it.
		Assert.False(BotBrain.UseDown(99, 100));
		Assert.True(BotBrain.UseDown(100, 100));
	}

	// ---- recoil (docs/LOADOUT_V2.md §8, D69 (a)) -------------------------------

	private static BotTraits Skilled(float skill) => new(
		turnRateRadians: 4.5f,
		aimConeRadians: 0f,
		aimJitterTicks: 20,
		reactionTicks: 12,
		engageRangeMeters: 70f,
		preferredRangeMeters: 25f,
		sensorRadiusMeters: 80f,
		fireAngleRadians: Spread.ConeFromDegrees(6f),
		strafePeriodTicks: 45,
		recoilSkill: skill);

	private static readonly float Degree = MathF.PI / 180f;

	/// <summary>
	/// A bot holding on a target straight ahead at <paramref name="distance"/> with
	/// <paramref name="build"/> for <paramref name="ticks"/>, through the pilot's inputs and the
	/// weapon step a player's frames go through: each round's tick and how far above the target
	/// it left [rad] — the look plus the kick before it (LR-D16), with no cone.
	/// </summary>
	private static List<(uint Tick, float Above)> HoldOn(PrimaryBuild build, float distance, float skill, int ticks)
	{
		PrimaryStats stats = PrimaryBuild.Stats(build, PrimaryParts.Plan);
		WeaponState weapon = WeaponState.Ready(3, stats.Weapon, 500);
		BotTraits traits = Skilled(skill);
		Vector3 target = Vector3.Right;
		float yaw = YawTowards(target);
		float pitch = 0f;
		uint burstStart = 0;
		ushort previous = 0;
		var shots = new List<(uint, float)>();

		for (uint tick = 0; tick < ticks; tick++)
		{
			FireMode mode = WeaponSim.ModeOf(weapon, stats.Weapon);
			Recoil.Offset(weapon, stats.Recoil, tick, out float kickPitch, out float kickYaw);
			bool pause = BotBrain.BurstHolds(weapon, stats.Recoil, mode, distance, tick, ref burstStart);
			var situation = new BotSituation(true, yaw, pitch, 0f, true, target, distance, true, 30, false, default,
				0f, false, false, semiAutomatic: mode != FireMode.Auto, kickPitch: kickPitch, kickYaw: kickYaw,
				burstPause: pause);

			InputFrame frame = BotBrain.Frame(tick, BotPeerId, situation, traits);
			yaw = frame.YawRadians;
			pitch = frame.PitchRadians;
			var input = new InputContext(frame, previous, SimConfig.TickDelta);
			if (WeaponSim.Step(ref weapon, stats.Weapon, stats.Recoil, input, tick) == WeaponAction.Fire)
			{
				// The step that fired left the kick the round went out with in the state.
				Vector3 shot = Recoil.Apply(Aim.Direction(yaw, pitch), weapon.KickPitch, weapon.KickYaw);
				shots.Add((tick, MathF.Asin(Math.Clamp(shot.Y, -1f, 1f))));
			}

			previous = frame.Buttons;
		}

		return shots;
	}

	[Theory]
	[InlineData(0f, 2.70f)]
	[InlineData(0.5f, 1.35f)]
	[InlineData(1f, 0f)]
	public void HeldInAuto_TheTenthRoundClimbsByTheKickItDidNotPullDown(float skill, float climbDegrees)
	{
		// Inside the burst range the default build is held: nine kicks of 0.30° are under the
		// tenth round (§4.5's 2.7°), and the bot takes out its skill's share of them (D69 (a)).
		List<(uint Tick, float Above)> shots = HoldOn(PrimaryBuild.Default, 20f, skill, 60);

		Assert.True(shots.Count >= 10);
		Assert.Equal(0f, shots[0].Above / Degree, 1);
		Assert.InRange(shots[9].Above / Degree, climbDegrees - 0.02f, climbDegrees + 0.02f);
	}

	[Fact]
	public void TheShippedProfile_TakesOutHalfItsKick()
	{
		Assert.Equal(0.5f, BotTraits.Default.RecoilSkill);
		Assert.Equal(BotTraits.DefaultRecoilSkill, BotTraits.Default.RecoilSkill);
	}

	[Fact]
	public void Compensation_TurnsTheAimDownAndBackByTheSkillsShareOfTheKick()
	{
		Vector3 aim = Aim.Direction(0.3f, 0.1f);
		Aim.Angles(BotBrain.Compensate(aim, 2f * Degree, 1f * Degree, 0.5f), out float yaw, out float pitch);

		Assert.Equal(0.3f - (0.5f * Degree), yaw, 5);
		Assert.Equal(0.1f - (1f * Degree), pitch, 5);

		// No skill, or no kick, leaves the aim exactly as it was: a weapon that does not
		// kick has to be aimed as it was before recoil.
		Assert.Equal(aim, BotBrain.Compensate(aim, 2f * Degree, 1f * Degree, 0f));
		Assert.Equal(aim, BotBrain.Compensate(aim, 0f, 0f, 0.5f));
	}

	[Fact]
	public void ABotPullingDownAgainstItsKick_StillFiresAtTheTarget()
	{
		// It points where it means to: below the target by its share of the kick. The trigger
		// is tested against that, so a long burst's pull-down does not stop it firing.
		Vector3 target = Vector3.Right;
		Vector3 meant = BotBrain.Compensate(target, 8f * Degree, 0f, 1f);
		Aim.Angles(meant, out float yaw, out float pitch);
		var situation = new BotSituation(true, yaw, pitch, 0f, true, target, 20f, true, 30, false, default, 0f, false,
			false, kickPitch: 8f * Degree);

		Assert.True(BotBrain.ShouldFire(situation, Skilled(1f), yaw, pitch));
		Assert.False(BotBrain.ShouldFire(situation, Skilled(1f), YawTowards(target), 0f));
	}

	[Theory]
	[InlineData(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping,
		PrimaryBuild.OpticReflex, PrimaryBuild.MagazineStandard, 5)]
	[InlineData(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
		PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum, 6)]
	[InlineData(PrimaryBuild.Receiver300, PrimaryBuild.BarrelCompact, PrimaryBuild.StockNone,
		PrimaryBuild.OpticIron, PrimaryBuild.MagazineStandard, 3)]
	public void ABurstIs_TheRoundsWhoseKickStaysUnderOneAndAHalfDegrees(byte receiver, byte barrel, byte stock,
		byte optic, byte magazine, int rounds)
	{
		// §8: ceil(1.5° / kick) — the default build 0.30°, the drum 0.26°, the CQB carbine 0.74°.
		PrimaryBuild build = PrimaryBuild.Rifle(receiver, barrel, stock, optic, magazine, FireMode.Auto);
		Assert.Equal(rounds, BotBrain.BurstRounds(PrimaryBuild.Stats(build, PrimaryParts.Plan).Recoil.KickRadians));
		Assert.Equal(int.MaxValue, BotBrain.BurstRounds(0f));
	}

	[Fact]
	public void AtRange_TheDefaultBuildFiresBurstsOfFive_AndWaitsForItsKickToComeBack()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Default, PrimaryParts.Plan);
		List<(uint Tick, float Above)> shots = HoldOn(PrimaryBuild.Default, 40f, 0.5f, 120);

		// Bursts: runs of rounds a cycle apart, split by gaps.
		var bursts = new List<List<uint>> { new() { shots[0].Tick } };
		for (int i = 1; i < shots.Count; i++)
		{
			if (shots[i].Tick - shots[i - 1].Tick > (uint)stats.Weapon.TicksBetweenShots)
			{
				bursts.Add(new List<uint>());
			}

			bursts[^1].Add(shots[i].Tick);
		}

		Assert.True(bursts.Count >= 3);
		for (int b = 0; b + 1 < bursts.Count; b++)
		{
			Assert.Equal(5, bursts[b].Count);

			// The next burst waits until the climb of five kicks has come back.
			int settle = Recoil.SettleTicks(5 * stats.Recoil.KickRadians, stats.Recoil);
			Assert.True(bursts[b + 1][0] - bursts[b][^1] >= (uint)settle);
		}

		// So no round of a burst leaves more than its share of four kicks above the target.
		foreach ((uint _, float above) in shots)
		{
			Assert.True(above <= (0.5f * 4f * stats.Recoil.KickRadians) + (0.05f * Degree));
		}
	}

	[Fact]
	public void InsideTheBurstRange_TheDefaultBuildIsHeldForTheWholeMagazine()
	{
		List<(uint Tick, float Above)> shots = HoldOn(PrimaryBuild.Default, 30f, 0.5f, 200);
		Assert.Equal(30, shots.Count);
		Assert.Equal(29u * 6u, shots[^1].Tick - shots[0].Tick);
	}

	[Fact]
	public void TheMarksmanAndThePump_NeverWaitForABurst()
	{
		// Semi and the pump fire a round a pull; only an automatic build bursts (§8).
		foreach (PrimaryBuild build in new[] { PrimaryBuild.Marksman, PrimaryBuild.Hesh, PrimaryBuild.DefaultPump })
		{
			PrimaryStats stats = PrimaryBuild.Stats(build, PrimaryParts.Plan);
			var weapon = WeaponState.Ready(3, stats.Weapon, 50);
			uint start = 0;
			for (uint tick = 0; tick < 600; tick += 3)
			{
				Assert.False(BotBrain.BurstHolds(weapon, stats.Recoil, WeaponSim.ModeOf(weapon, stats.Weapon), 60f,
					tick, ref start));
				weapon.ShotIndex++;
				weapon.LastShotTick = tick;
			}
		}
	}

	[Fact]
	public void ABurstCountsFromWhereTheKickWasLastBack_AndANewLifeStartsAnother()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Default, PrimaryParts.Plan);
		var weapon = WeaponState.Ready(3, stats.Weapon, 150);
		uint start = 0;
		// Five rounds held at range: the burst is spent until the kick is back.
		uint tick = 0;
		for (; weapon.ShotIndex < 5; tick++)
		{
			Assert.False(BotBrain.BurstHolds(weapon, stats.Recoil, FireMode.Auto, 40f, tick, ref start));
			var input = new InputContext(InputFrame.Create(tick, 0f, 0f, 0f, 0f, InputButtons.Fire),
				(ushort)InputButtons.Fire, SimConfig.TickDelta);
			WeaponSim.Step(ref weapon, stats.Weapon, stats.Recoil, input, tick);
		}

		Assert.True(BotBrain.BurstHolds(weapon, stats.Recoil, FireMode.Auto, 40f, tick, ref start));

		// A fresh weapon — a respawn, or a locker's new build — counts from its own first round.
		WeaponState fresh = WeaponState.Ready(3, stats.Weapon, 150);
		Assert.False(BotBrain.BurstHolds(fresh, stats.Recoil, FireMode.Auto, 40f, tick, ref start));
		Assert.Equal(0u, start);
	}
}
