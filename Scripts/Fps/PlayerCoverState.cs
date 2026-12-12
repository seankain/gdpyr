using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// In cover (docs/THIRD_PERSON.md §4): slid in to a wall and held against it. Entered from idle,
/// walking, sprinting, a crouch and a slide when the cover key is pressed with a wall in reach
/// (<see cref="fps_controller.TryTakeCover"/>).
///
/// No steering: <see cref="PlayerCover.Velocity"/> sets the level velocity from the wall and the
/// walk — in to the face at the slide-in speed until against it, then along it by the walk's
/// share of it, stopping short of either end — and gravity and the collide-and-slide do the rest.
/// Against a low wall the body crouches behind it; against a high one it stands. Holding aim pops
/// it out (<see cref="PlayerCoverPeekState"/>) where it can: up over a low wall, or round the end
/// of a high one. Fired without aiming, a round goes over or round blind (<see cref="CoverFire.Blind"/>).
///
/// The wall is found again every tick (<see cref="fps_controller.TryHoldCover"/>), so a rewind
/// restores this state by restoring the position (docs/NETCODE.md §3.2). Left by the cover key, a
/// jump, a sprint, a walk squarely away from the wall, or losing it. One of the FSM's last two
/// children, after climbing, so the states before them keep the indices snapshots, demos and
/// the agent observation already give them.
/// </summary>
public partial class PlayerCoverState : State
{
	public override void Enter(State previousState)
	{
		PlayerAnimation.SpeedScale = 1.0f;

		// A slide taken into cover ends here: its pose is kept as far as its last key leaves it,
		// and its end — which hands the body to the crouch — never comes.
		if (previousState is PlayerSlidingState sliding)
		{
			sliding.Interrupt();
		}

		// Crouched or standing as it came; the wall decides once the body is against it.
		if (previousState is PlayerCrouchingState or PlayerSlidingState)
		{
			playerController.SnapCrouch(true);
		}
		else if (previousState is not PlayerCoverPeekState)
		{
			PlayerAnimation.Pause();
		}
	}

	public override void Tick(in InputContext input, float dt)
	{
		if (!playerController.TryHoldCover(out CoverContact contact))
		{
			// Walked off its end, or the wall is gone: the ground has the body from here.
			base.Tick(input, dt);
			OnStateTransition(playerController.CoverLost(input));
			return;
		}

		string leave = playerController.CoverLeave(input, contact);
		if (leave != null)
		{
			base.Tick(input, dt);
			OnStateTransition(leave);
			return;
		}

		playerController.MoveInCover(contact, playerController.WishDirection(input.MoveAxes), dt, slide: true);

		// Against the wall, the body takes the posture its height asks for: down behind a low
		// one, up behind a high one where there is room overhead.
		if (contact.Attached)
		{
			if (contact.IsLow)
			{
				playerController.SnapCrouch(true);
			}
			else if (playerController.RoomToStand)
			{
				playerController.SnapCrouch(false);
			}
		}

		if (input.Held(InputButtons.Ads) && PlayerCover.MayPeek(contact, playerController.RoomToStand))
		{
			OnStateTransition("PlayerCoverPeekState");
		}
	}
}
