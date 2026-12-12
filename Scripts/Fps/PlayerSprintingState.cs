using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

public partial class PlayerSprintingState : State
{
	[Export]
	public float TopAnimationSpeed = 1.6f;

	public override void Enter(State previousState)
	{
		PlayerAnimation.Play("sprinting", 0.5, 1.0f);
	}

	/// <summary>The armour layer's sprint (docs/ARMOUR_LAYERS.md §4.1): light 1.10, medium 1.00, heavy 0.85.</summary>
	protected override float SpeedFactor => playerController.Mobility.SprintFactor;

	public override void Tick(in InputContext input, float dt)
	{
		base.Tick(input, dt);
		SetAnimatonSpeed(playerController.Velocity.Length());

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

		if (input.JustPressed(InputButtons.Crouch) && playerController.Velocity.Length() > 6)
		{
			OnStateTransition("PlayerSlidingState");
			return;
		}

		// An empty stamina meter ends the sprint as letting go of the key does
		// (docs/ARMOUR_LAYERS.md §3.1); a new one takes a fresh press and a fifth of the meter.
		if (input.JustReleased(InputButtons.Sprint) || Stamina.IsSpent(playerController.Stamina))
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
