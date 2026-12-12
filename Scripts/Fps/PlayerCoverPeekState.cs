using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// Popped out of cover to aim (docs/THIRD_PERSON.md §4.4): stood up over a low wall, or leaned
/// round the end of a high one — the eye, the hitbox and the body drawn carried out along the face
/// by <see cref="PlayerCover.LeanOffset"/>, as far as there is room. Rounds leave from the eye, as
/// they do in the open. Entered from <see cref="PlayerCoverState"/> while aim is held and
/// <see cref="PlayerCover.MayPeek"/> allows it; back to it when aim is let go, or the wall no
/// longer allows it.
///
/// The body holds its place on the wall: no walking along it while popped out. The lean is set
/// again every tick from the wall the rays find (<see cref="fps_controller.SetLean"/>), and a tick
/// that sets none ends it, so a rewind needs nothing this state remembers (docs/NETCODE.md §3.2).
/// The last of this FSM's children.
/// </summary>
public partial class PlayerCoverPeekState : State
{
	public override void Enter(State previousState)
	{
		PlayerAnimation.SpeedScale = 1.0f;

		// Up over a low wall at once, as the crouch's own stand-up is; MayPeek has seen the room.
		playerController.SnapCrouch(false);
	}

	public override void Tick(in InputContext input, float dt)
	{
		if (!playerController.TryHoldCover(out CoverContact contact))
		{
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

		playerController.MoveInCover(contact, Vector3.Zero, dt, slide: false);

		int side = contact.IsHigh ? PlayerCover.LeanSide(contact, playerController.Yaw) : 0;
		bool held = input.Held(InputButtons.Ads) && contact.Attached && (contact.IsLow || side != 0);
		if (!held)
		{
			OnStateTransition("PlayerCoverState");
			return;
		}

		if (side != 0)
		{
			playerController.SetLean(PlayerCover.LeanOffset(contact, side));
		}
	}
}
