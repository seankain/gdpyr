using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The over-the-shoulder view's rules (<see cref="ThirdPerson"/>): which sights go to the
/// eyepiece, where the camera sits, and the convergence that turns a frame's look so a round
/// leaves its shot origin for the point under the reticle while the walk still follows the camera.
/// </summary>
public class ThirdPersonTests
{
	private static readonly AimStats Scope = new(magnification: 4f, raiseTicks: 20, AimSight.Scope);
	private static readonly AimStats Ring = new(magnification: 2.5f, raiseTicks: 16, AimSight.Ring);
	private static readonly AimStats Reflex = new(magnification: 1.25f, raiseTicks: 12, AimSight.Irons);
	private static readonly AimStats Unsighted = new(magnification: 1f, raiseTicks: 10, AimSight.Unsighted);

	private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f)
	{
		Assert.True((expected - actual).Length() <= tolerance, $"expected {expected}, got {actual}");
	}

	/// <summary>How far <paramref name="point"/> is from the ray from <paramref name="origin"/> at the given look.</summary>
	private static float Miss(Vector3 origin, float yaw, float pitch, Vector3 point)
	{
		Vector3 direction = Aim.Direction(yaw, pitch);
		Vector3 toPoint = point - origin;
		return (toPoint - (direction * toPoint.Dot(direction))).Length();
	}

	// ---- which sights go to the eye ----------------------------------------

	[Fact]
	public void TelescopicOpticsTakeTheViewToTheEyepiece()
	{
		Assert.True(ThirdPerson.UsesEyepiece(Scope));
		Assert.True(ThirdPerson.UsesEyepiece(Ring));
	}

	[Fact]
	public void IronsReflexAndUnsightedStayOverTheShoulder()
	{
		Assert.False(ThirdPerson.UsesEyepiece(Reflex));
		Assert.False(ThirdPerson.UsesEyepiece(Unsighted));
		Assert.False(ThirdPerson.UsesEyepiece(AimStats.None));
	}

	[Fact]
	public void TheRealOpticTableSplitsAtTheReflex()
	{
		PrimaryParts parts = PrimaryParts.Plan;
		foreach (OpticPart optic in parts.Optics)
		{
			var stats = new AimStats(optic.Magnification, 10, optic.Sight);
			bool telescopic = optic.Scoped || optic.SightPicture;
			Assert.Equal(telescopic, ThirdPerson.UsesEyepiece(stats));
		}
	}

	[Fact]
	public void TheCameraFliesToTheEyeOverTheFirstHalfOfATelescopicRaise()
	{
		Assert.Equal(0f, ThirdPerson.FlyIn(Scope, 0f));
		Assert.Equal(0.5f, ThirdPerson.FlyIn(Scope, 0.25f), 5);
		Assert.Equal(1f, ThirdPerson.FlyIn(Scope, ThirdPerson.EyepieceAtProgress));
		Assert.Equal(1f, ThirdPerson.FlyIn(Scope, 1f));

		Assert.False(ThirdPerson.AtEyepiece(Scope, 0.49f));
		Assert.True(ThirdPerson.AtEyepiece(Scope, 0.5f));
		Assert.True(ThirdPerson.AtEyepiece(Ring, 1f));
	}

	[Fact]
	public void ShoulderSightsNeverFlyIn()
	{
		foreach (float progress in new[] { 0f, 0.3f, 0.5f, 1f })
		{
			Assert.Equal(0f, ThirdPerson.FlyIn(Reflex, progress));
			Assert.False(ThirdPerson.AtEyepiece(Reflex, progress));
			Assert.False(ThirdPerson.AtEyepiece(Unsighted, progress));
		}
	}

	[Fact]
	public void TheCutToTheEyeComesBeforeTheScopeSurroundFadesIn()
	{
		// ScopeOverlay.FadeInAt: the surround must not be drawn over the shoulder view.
		Assert.True(ThirdPerson.EyepieceAtProgress < 0.55f);
	}

	// ---- where the camera sits ---------------------------------------------

	[Theory]
	[InlineData(0f)]
	[InlineData(0.7f)]
	[InlineData(-2.4f)]
	[InlineData(3.1f)]
	public void RightIsLevelAndSquareToTheLook(float yaw)
	{
		Vector3 right = ThirdPerson.Right(yaw);
		Vector3 forward = Aim.Direction(yaw, 0f);

		Assert.Equal(0f, right.Y);
		Assert.Equal(1f, right.Length(), 5);
		Assert.Equal(0f, right.Dot(forward), 5);
		Near(forward.Cross(Vector3.Up), right);
	}

	[Fact]
	public void TheShoulderIsBesideAndAboveTheEye()
	{
		var eye = new Vector3(4f, 1.5f, -2f);

		Near(eye + new Vector3(ThirdPerson.ShoulderMeters, ThirdPerson.RiseMeters, 0f), ThirdPerson.Shoulder(eye, 0f, 1));
		Near(eye + new Vector3(-ThirdPerson.ShoulderMeters, ThirdPerson.RiseMeters, 0f), ThirdPerson.Shoulder(eye, 0f, -1));
		Near(ThirdPerson.Shoulder(eye, 0f, 1), ThirdPerson.Shoulder(eye, 0f, 0));
	}

	[Fact]
	public void TheCameraSitsBehindTheShoulderAlongTheLook()
	{
		var shoulder = new Vector3(1f, 2f, 3f);
		const float yaw = 0.4f;
		const float pitch = -0.3f;

		Vector3 camera = ThirdPerson.CameraAt(shoulder, yaw, pitch, ThirdPerson.BoomMeters);

		Assert.Equal(ThirdPerson.BoomMeters, camera.DistanceTo(shoulder), 4);
		Near(Aim.Direction(yaw, pitch), (shoulder - camera).Normalized());
	}

	[Fact]
	public void TheSightLineIsMeasuredFromWhereItPassesTheBody()
	{
		var camera = new Vector3(0.6f, 1.7f, 2.6f);
		Vector3 forward = Vector3.Forward;
		var eye = new Vector3(0f, 1.5f, 0f);

		Near(new Vector3(0.6f, 1.7f, 0f), ThirdPerson.SightStart(camera, forward, eye));

		// A camera already past the eye measures from itself.
		Near(camera, ThirdPerson.SightStart(camera, Vector3.Back, eye));
	}

	// ---- convergence -------------------------------------------------------

	[Fact]
	public void TheConvergedLookGoesFromTheShotOriginThroughTheReticlePoint()
	{
		var eye = new Vector3(0f, 1.5f, 0f);
		const float viewYaw = 0.2f;
		const float viewPitch = 0.05f;
		Vector3 camera = ThirdPerson.CameraAt(ThirdPerson.Shoulder(eye, viewYaw, 1), viewYaw, viewPitch,
			ThirdPerson.BoomMeters);
		Vector3 point = camera + (Aim.Direction(viewYaw, viewPitch) * 40f);

		ThirdPerson.Converge(eye, point, viewYaw, viewPitch, out float yaw, out float pitch);

		Assert.True(Miss(eye, yaw, pitch, point) < 1e-3f);

		// The reticle is right of the eye: the look turns right (negative yaw) and up a little.
		Assert.True(yaw < viewYaw);
		Assert.True(pitch > viewPitch);
	}

	[Fact]
	public void APointTooCloseKeepsTheCameraLook()
	{
		var eye = new Vector3(0f, 1.5f, 0f);
		Vector3 point = eye + new Vector3(0.9f, 0.2f, -0.8f);

		ThirdPerson.Converge(eye, point, 0.3f, -0.1f, out float yaw, out float pitch);

		Assert.Equal(0.3f, yaw);
		Assert.Equal(-0.1f, pitch);
	}

	[Fact]
	public void TheTurnOffTheCameraLookIsHeld()
	{
		var eye = Vector3.Zero;

		// A point square to the right and well above: both turns are held to the limit.
		ThirdPerson.Converge(eye, new Vector3(10f, 10f, 0f), 0f, 0f, out float yaw, out float pitch);

		Assert.Equal(-ThirdPerson.MaxConvergeRadians, yaw, 5);
		Assert.Equal(ThirdPerson.MaxConvergeRadians, pitch, 5);
	}

	[Fact]
	public void ConvergenceTakesTheShortWayRoundTheYawWrap()
	{
		var eye = Vector3.Zero;
		const float viewYaw = 3.1f;
		Vector3 point = Aim.Direction(-3.1f, 0f) * 30f;

		ThirdPerson.Converge(eye, point, viewYaw, 0f, out float yaw, out float pitch);

		Assert.Equal(viewYaw + ((2f * MathF.PI) - 6.2f), yaw, 4);
		Assert.True(Miss(eye, yaw, pitch, point) < 1e-3f);

		// And survives the wire: the yaw is wrapped by the quantizer, not clamped.
		float wire = Quantize.U16ToYaw(Quantize.YawToU16(yaw));
		Assert.True(Miss(eye, wire, pitch, point) < 0.01f);
	}

	[Fact]
	public void ConvergedPitchNeverPassesVertical()
	{
		ThirdPerson.Converge(Vector3.Zero, new Vector3(0f, 100f, -1f), 0f, 1.5f, out _, out float pitch);

		Assert.True(pitch <= Quantize.HalfPi);
	}

	// ---- the walk follows the camera ---------------------------------------

	public static TheoryData<float, float> Turns => new()
	{
		{ 0f, 0f },
		{ 0.5f, 0.5f - ThirdPerson.MaxConvergeRadians },
		{ 0.5f, 0.5f + ThirdPerson.MaxConvergeRadians },
		{ -1.2f, -1.05f },
		{ 3.1f, -3.05f },
		{ -3.1f, 3.0f },
	};

	[Theory]
	[MemberData(nameof(Turns))]
	public void TurnedWalkKeysGoWhereTheCameraFaces(float viewYaw, float aimYaw)
	{
		Vector2[] keys =
		{
			new(0f, -1f), new(0f, 1f), new(-1f, 0f), new(1f, 0f),
			new Vector2(1f, -1f).Normalized(), new Vector2(-1f, 1f).Normalized(), new(0.3f, -0.4f),
		};

		foreach (Vector2 axes in keys)
		{
			Vector2 turned = ThirdPerson.TurnMoveAxes(axes, viewYaw, aimYaw);
			Near(Movement.Direction(axes, viewYaw), Movement.Direction(turned, aimYaw), 1e-4f);
			Assert.Equal(axes.Length(), turned.Length(), 4);
		}
	}

	[Theory]
	[MemberData(nameof(Turns))]
	public void TurnedWalkKeysSurviveTheWire(float viewYaw, float aimYaw)
	{
		var axes = new Vector2(1f, -1f).Normalized();
		Vector2 turned = ThirdPerson.TurnMoveAxes(axes, viewYaw, aimYaw);
		InputFrame frame = InputFrame.Create(0u, turned.X, turned.Y, aimYaw, 0f, InputButtons.None);

		Vector3 sent = Movement.Direction(frame.MoveAxes, frame.YawRadians);
		Vector3 meant = Movement.Direction(axes, viewYaw);

		// One byte per axis: within a degree.
		Assert.True(sent.AngleTo(meant) < 0.0175f, $"{sent} vs {meant}");
	}

	[Fact]
	public void NoKeysStayNoKeys()
	{
		Assert.Equal(Vector2.Zero, ThirdPerson.TurnMoveAxes(Vector2.Zero, 0.2f, -0.1f));
	}

	[Fact]
	public void AnOverlongWalkStaysOnTheWire()
	{
		Vector2 turned = ThirdPerson.TurnMoveAxes(new Vector2(1f, -1f), 0f, ThirdPerson.MaxConvergeRadians);

		Assert.InRange(turned.X, -1f, 1f);
		Assert.InRange(turned.Y, -1f, 1f);
	}
}
