using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

public partial class PlayerCrouchingState : State
{
	[Export]
	public ShapeCast3D CrouchShapeCast;

	[Export]
	public float CrouchSpeed;

	public override void Enter(State previousState)
	{
		PlayerAnimation.SpeedScale = 1.0f;

		// Out of a slide, or out of cover already crouched, the body is down: the crouch is
		// held at its end rather than played again from standing.
		if (previousState.Name == "PlayerSlidingState"
			|| (previousState is PlayerCoverState or PlayerCoverPeekState && playerController.CrouchedNow))
		{
			PlayerAnimation.CurrentAnimation = "crouch";
			PlayerAnimation.Seek(1.0, true);
		}
		else
		{
			PlayerAnimation.Play("crouch", -1.0, CrouchSpeed);
		}
	}

	public override void Tick(in InputContext input, float dt)
	{
		base.Tick(input, dt);

		// The cover key with a wall in reach slides the body to it (docs/THIRD_PERSON.md §4.1).
		if (input.JustPressed(InputButtons.Cover) && playerController.TryTakeCover(input))
		{
			OnStateTransition("PlayerCoverState");
			return;
		}

		if (input.JustPressed(InputButtons.Jump) && playerController.IsOnFloor())
		{
			OnStateTransition("PlayerJumpingState");
			return;
		}

		// Standing up used to be a coroutine that resolved on a render frame, which
		// made the transition tick-dependent and therefore unreplayable. It resolves
		// within the tick now — the standing pose, applied on this tick — and the shape
		// cast still keeps the player crouched under anything too low to stand up in.
		// Played backwards instead, the stand-up was paused by the idle state it hands
		// over to, or cut short by walking's animation, and the body stayed crouched
		// until the next crouch (docs/TACTICS.md §5.7).
		if (!input.Held(InputButtons.Crouch) && !CrouchShapeCast.IsColliding())
		{
			PlayerAnimation.Play("crouch");
			PlayerAnimation.Seek(0.0, true);
			OnStateTransition("PlayerIdleState");
		}
	}
}
