using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

public partial class PlayerWalkingState : State
{
	[Export]
	public float TopAnimationSpeed = 2.2f;

	public override void Enter(State previousState)
	{
		PlayerAnimation.Play("walking", -1.0, 1.0f);
	}

	public override void Tick(in InputContext input, float dt)
	{
		base.Tick(input, dt);

		// A ladder walked into is taken before anything else is decided (docs/LADDERS.md §4.1).
		if (playerController.TryGrabLadder(input))
		{
			OnStateTransition("PlayerClimbingState");
			return;
		}

		// The cover key with a wall in reach slides the body to it (docs/THIRD_PERSON.md §4.1).
		if (input.JustPressed(InputButtons.Cover) && playerController.TryTakeCover(input))
		{
			OnStateTransition("PlayerCoverState");
			return;
		}

		// A sprint takes a fifth of the stamina meter to start (docs/ARMOUR_LAYERS.md §3.1): a
		// press with less is a press that does nothing.
		if (input.JustPressed(InputButtons.Sprint) && Stamina.CanStart(playerController.Stamina))
		{
			OnStateTransition("PlayerSprintingState");
			return;
		}

		if (playerController.Velocity.Y < -3.0 && !playerController.IsOnFloor())
		{
			OnStateTransition("PlayerFallingState");
			return;
		}

		if (input.JustPressed(InputButtons.Jump) && playerController.IsOnFloor())
		{
			OnStateTransition("PlayerJumpingState");
			return;
		}

		if (input.JustPressed(InputButtons.Crouch))
		{
			OnStateTransition("PlayerCrouchingState");
			return;
		}

		if (playerController.Velocity.Length() == 0.0)
		{
			OnStateTransition("PlayerIdleState");
		}
	}

	public void SetAnimatonSpeed(float speed)
	{
		var alpha = Mathf.Remap(speed, 0.0, StatePlayerMoveSpeed, 0.0, 1.0);
		PlayerAnimation.SpeedScale = (float)Mathf.Lerp(0.0, TopAnimationSpeed, alpha);
	}
}
