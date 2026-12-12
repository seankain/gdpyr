using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

public partial class PlayerSlidingState : State
{
	[Export]
	public float TiltAmount = 0.09f;
	[Export]
	public float SlideAnimSpeed = 4.0f;

	[Export]
	public ShapeCast3D CrouchShapeCast;

	private int playerSlidingStateAnimTrackIndex = -1;
	private int cameraRotationAnimTrackIndex = -1;

	public override void _Ready()
	{
		var slideAnim = PlayerAnimation.GetAnimation("sliding");
		playerSlidingStateAnimTrackIndex = slideAnim.FindTrack("PlayerStateMachine/PlayerSlidingState:StatePlayerMoveSpeed", Animation.TrackType.Value);
		cameraRotationAnimTrackIndex = slideAnim.FindTrack("CameraController:rotation", Animation.TrackType.Value);
	}

	public override void Enter(State previousState)
	{
		SetTilt(playerController.YawRate);

		// The armour layer's slide (docs/ARMOUR_LAYERS.md §4.2): the light layer's starts a fifth
		// faster than the sprint it comes out of and lasts 1.4 times as long; the heavy layer's
		// is cut to 0.8. The slide keeps the speed it starts at, so both lengthen its distance.
		Mobility mobility = playerController.Mobility;
		Vector3 velocity = playerController.Velocity;
		playerController.Velocity = new Vector3(velocity.X * mobility.SlideBoost, velocity.Y, velocity.Z * mobility.SlideBoost);

		var slideAnim = PlayerAnimation.GetAnimation("sliding");
		slideAnim.TrackSetKeyValue(playerSlidingStateAnimTrackIndex, 0, playerController.Velocity.Length());
		PlayerAnimation.SpeedScale = 1.0f;
		PlayerAnimation.Play("sliding", -1.0, SlideAnimSpeed / Mathf.Max(mobility.SlideLength, 0.1f));
	}

	public override void Tick(in InputContext input, float dt)
	{
		// Not base.Tick: no steering while sliding, so the player cannot change
		// direction mid-slide.
		playerController.ApplyGravity(dt);
		playerController.Move();

		// A slide can end in cover (docs/THIRD_PERSON.md §4.1): the one way out of it before
		// its end hands the body to the crouch.
		if (input.JustPressed(InputButtons.Cover) && playerController.TryTakeCover(input))
		{
			OnStateTransition("PlayerCoverState");
		}
	}

	/// <summary>
	/// Ends the slide's presentation at once, every track where its last key leaves it — the
	/// camera's tilt back to level, its field of view back to the hip's, the head check back
	/// down — without its method track, so <see cref="Finish"/> never hands the body on.
	/// </summary>
	public void Interrupt()
	{
		if (PlayerAnimation.AssignedAnimation != "sliding")
		{
			return;
		}

		PlayerAnimation.Seek(PlayerAnimation.GetAnimation("sliding").Length, true, true);
		PlayerAnimation.Pause();
	}

	/// <summary>Leans the camera into the turn. <paramref name="yawRate"/> is radians per second.</summary>
	public void SetTilt(float yawRate)
	{
		var tilt = Vector3.Zero;
		tilt.Z = (float)Mathf.Clamp(TiltAmount * yawRate, -0.1f, 0.1f);
		if (tilt.Z == 0.0)
		{
			tilt.Z = 0.05f;
		}
		PlayerAnimation.GetAnimation("sliding").TrackSetKeyValue(cameraRotationAnimTrackIndex, 1, tilt);
		PlayerAnimation.GetAnimation("sliding").TrackSetKeyValue(cameraRotationAnimTrackIndex, 2, tilt);
	}

	/// <summary>Called from the "sliding" animation's method track when the slide ends.</summary>
	private void Finish()
	{
		OnStateTransition("PlayerCrouchingState");
	}
}
