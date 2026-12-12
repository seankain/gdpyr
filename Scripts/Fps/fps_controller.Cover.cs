using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// Taking cover (docs/THIRD_PERSON.md §4): the rays the two cover states cast to find and hold a
/// wall, the posture and the lean they put the body in, and where its weapons fire from. The rules
/// themselves are <see cref="PlayerCover"/>'s, engine-free; this half casts the rays and moves the
/// nodes.
///
/// As a ladder is (docs/LADDERS.md §4), the wall is found again every tick from where the body is,
/// never remembered: a rewind restores what the cover states need by restoring the position and
/// the state (docs/NETCODE.md §3.2). The one thing kept between ticks is which way the wall faced
/// (<see cref="_coverNormal"/>), and only as a hint for the first ray: a body whose hint is stale
/// or missing — a rewind into cover, a remote body — looks round for the nearest wall instead.
/// </summary>
public partial class fps_controller
{
	/// <summary>The rays reach this much past the face they are looking for [m].</summary>
	private const float CoverProbeSlackMeters = 0.3f;

	/// <summary>How far round the body the search without a hint looks for the wall it is against [m].</summary>
	private const float CoverSearchMeters = PlayerCover.AttachMeters + 0.4f;

	/// <summary>Directions that search tries, evenly round the body.</summary>
	private const int CoverSearchRays = 8;

	/// <summary>A face whose level normal is within this of the hint (the dot) is the same wall.</summary>
	private const float SameWallDot = 0.7f;

	/// <summary>A face turned further from the way the body looked or walked than this (the dot with it) is not the wall asked for.</summary>
	private const float FacingDot = -0.5f;

	/// <summary>How deep behind the face the ray that finds a low wall's top comes down [m].</summary>
	private const float TopDepthMeters = 0.05f;

	/// <summary>The heights a lean's room is measured at, above the floor [m]: the legs and the head of a standing capsule.</summary>
	private static readonly float[] LeanBandsMeters = { 0.5f, 1.6f };

	/// <summary>The crouch animation's capsule heights, standing and crouched (Scenes/fps_controller.tscn).</summary>
	private const float StandingHeightMeters = 2f;

	private const float CrouchedHeightMeters = 1.2f;

	/// <summary>How quickly the body drawn turns to face the wall in cover, and back [1/s].</summary>
	private const float CoverTurnRate = 12f;

	/// <summary>Which way the wall faced at the last look: a hint for the next tick's first ray, never a decision.</summary>
	private Vector3 _coverNormal;

	/// <summary>The wall as this tick's rays found it.</summary>
	private CoverContact _cover;

	/// <summary>The lean on the eye, the hitbox and the body drawn this tick [m, world].</summary>
	private Vector3 _lean;

	/// <summary>Whether this tick's state set the lean; one that did not ends it.</summary>
	private bool _leanThisTick;

	/// <summary>The eye camera's own position before a lean moved it, put back when the lean ends.</summary>
	private Vector3 _cameraRest;

	/// <summary>The drawn body's turn off the look towards the wall in cover [rad].</summary>
	private float _coverTurn;

	private PhysicsRayQueryParameters3D _coverRay;

	/// <summary>In either cover state: sliding in to a wall, against it, or popped out of it.</summary>
	public bool InCover => _stateMachine?.CurrentState is PlayerCoverState or PlayerCoverPeekState;

	/// <summary>Popped out of cover: stood up over a low wall, or leaned round the end of a high one.</summary>
	public bool IsPeeking => _stateMachine?.CurrentState is PlayerCoverPeekState;

	/// <summary>The wall as this tick's rays found it; nothing out of cover.</summary>
	public CoverContact Cover => InCover ? _cover : default;

	/// <summary>Crouched against a low wall: in cover, not popped out.</summary>
	public bool CoverCrouched => _stateMachine?.CurrentState is PlayerCoverState && _cover.IsLow && _cover.Attached;

	/// <summary>The lean this tick puts on the eye, the hitbox and the body drawn [m, world]; zero but leaning out of high cover.</summary>
	public Vector3 Lean => _lean;

	/// <summary>How this body's weapons fire this tick (<see cref="PlayerCover.Fire"/>).</summary>
	public CoverFire CoverFire => PlayerCover.Fire(InCover, IsPeeking, _cover);

	/// <summary>
	/// Where a round fired this tick leaves from: the eye, or for a blind round over the wall's top
	/// or round its end (<see cref="PlayerCover.BlindOrigin"/>).
	/// </summary>
	public Vector3 ShotOrigin => CoverFire == CoverFire.Blind
		? PlayerCover.BlindOrigin(_cover, FloorUnder(_simPosition), Yaw)
		: EyePosition;

	/// <summary>Where a grenade thrown this tick leaves from: the eye, or over the wall or round its end (<see cref="PlayerCover.ThrowOrigin"/>).</summary>
	public Vector3 GrenadeOrigin => CoverFire == CoverFire.Blind
		? PlayerCover.ThrowOrigin(_cover, FloorUnder(_simPosition), Yaw)
		: EyePosition;

	/// <summary>Whatever the capsule's height, not standing: crouched, part way down or up, or in a slide's pose.</summary>
	public bool CrouchedNow =>
		_collisionShape?.Shape is CapsuleShape3D capsule && capsule.Height < StandingHeightMeters - 0.1f;

	/// <summary>Nothing overhead to stop the body standing up: the crouch's own test.</summary>
	public bool RoomToStand => headShapeCast == null || !headShapeCast.IsColliding();

	/// <summary>
	/// Whether the cover key would take a wall now the way the body looks, for the prompt
	/// (<see cref="Gdpyr.Ui.CombatHud.CoverLine"/>): the rays of <see cref="TryTakeCover"/>, and the hint they
	/// leave put back, so asking changes nothing the next tick does.
	/// </summary>
	public bool CoverInReach()
	{
		if (InCover || IsSeated || !IsOnFloor() || GetWorld3D()?.DirectSpaceState is not { } space)
		{
			return false;
		}

		Vector3 hint = _coverNormal;
		Vector3 low = FloorUnder(space, _simPosition) + (Vector3.Up * PlayerCover.MinProbeMeters);
		bool found = TryFace(space, low, Aim.Direction(Yaw, 0f));
		_coverNormal = hint;
		return found;
	}

	/// <summary>
	/// Whether the cover key takes a wall this tick: one in reach the way the body is walking, or
	/// else the way it looks, square enough on to it, with the wall there square to its face too —
	/// the slide in goes square to the face. On the ground only. True remembers the face's normal
	/// for <see cref="TryHoldCover"/>'s first ray and hands the body to <see cref="PlayerCoverState"/>.
	/// </summary>
	public bool TryTakeCover(in InputContext input)
	{
		if (IsSeated || !IsOnFloor() || GetWorld3D()?.DirectSpaceState is not { } space)
		{
			return false;
		}

		Vector3 low = FloorUnder(space, GlobalPosition) + (Vector3.Up * PlayerCover.MinProbeMeters);
		return TryFace(space, low, WishDirection(input.MoveAxes)) || TryFace(space, low, Aim.Direction(Yaw, 0f));
	}

	/// <summary>
	/// The wall the body is in cover against, looked at again from where it is now: false once there
	/// is none — it has been walked off the end of, or the body is somewhere else.
	/// </summary>
	public bool TryHoldCover(out CoverContact contact)
	{
		if (GetWorld3D()?.DirectSpaceState is not { } space || !ProbeCover(space, GlobalPosition, _coverNormal, out contact))
		{
			contact = default;
			_cover = default;
			return false;
		}

		_coverNormal = contact.Normal;
		_cover = contact;
		return true;
	}

	/// <summary>
	/// The level velocity in cover this tick (<see cref="PlayerCover.Velocity"/>) with gravity, and
	/// the collide-and-slide: along the face by the walk, in to it until against it, and held there.
	/// </summary>
	public void MoveInCover(in CoverContact contact, Vector3 wish, float dt, bool slide)
	{
		Vector3 level = PlayerCover.Velocity(contact, wish, MoveSpeedScale, dt, slide);
		ApplyGravity(dt);
		Velocity = new Vector3(level.X, Velocity.Y, level.Z);
		Move();
	}

	/// <summary>
	/// Which state the walk, the jump, the sprint or the cover key take the body to out of cover this
	/// tick, or null to stay: a fall; the cover key again; a jump or a sprint, standing up first; a
	/// walk squarely away from the wall. A crouched body stands where there is room and the crouch
	/// key is not held, and stays crouched where not.
	/// </summary>
	public string CoverLeave(in InputContext input, in CoverContact contact)
	{
		bool onFloor = IsOnFloor();
		if (Velocity.Y < -3f && !onFloor)
		{
			return "PlayerFallingState";
		}

		if (input.JustPressed(InputButtons.Cover))
		{
			return StandOrCrouch(input, "PlayerIdleState");
		}

		if (input.JustPressed(InputButtons.Jump) && onFloor && StandUp())
		{
			return "PlayerJumpingState";
		}

		if (input.JustPressed(InputButtons.Sprint) && Sim.Stamina.CanStart(_stamina) && StandUp())
		{
			return "PlayerSprintingState";
		}

		return PlayerCover.WalksAway(contact, WishDirection(input.MoveAxes))
			? StandOrCrouch(input, "PlayerWalkingState")
			: null;
	}

	/// <summary>Where the body goes when the wall is gone from under its hands: a fall, or the ground.</summary>
	public string CoverLost(in InputContext input) =>
		!IsOnFloor() && Velocity.Y < -3f ? "PlayerFallingState" : StandOrCrouch(input, "PlayerIdleState");

	/// <summary>
	/// Crouched or standing at once, as the crouch's own stand-up is (<see cref="PlayerCrouchingState"/>):
	/// the crouch animation put at its end or its start and held there. Nothing if the capsule is
	/// already that tall.
	/// </summary>
	public void SnapCrouch(bool crouched)
	{
		float height = (_collisionShape?.Shape as CapsuleShape3D)?.Height ?? StandingHeightMeters;
		float target = crouched ? CrouchedHeightMeters : StandingHeightMeters;
		if (Mathf.Abs(height - target) < 0.05f && animationPlayer.AssignedAnimation != "sliding")
		{
			return;
		}

		animationPlayer.SpeedScale = 1f;
		animationPlayer.Play("crouch");
		animationPlayer.Seek(crouched ? 1.0 : 0.0, true);
		animationPlayer.Pause();
	}

	/// <summary>The lean the peek state puts on the body this tick; a tick that sets none ends it (<see cref="Simulate"/>).</summary>
	public void SetLean(Vector3 lean)
	{
		_leanThisTick = true;
		ApplyLean(lean);
	}

	/// <summary>
	/// The lean on the eye — the camera, which is where rounds leave from and every bot and unit
	/// looks for the body's head — and on the body drawn. The hitbox reads it as it is asked
	/// (<see cref="Hitbox"/>). Turned into each node's own frame, so it is put on again whenever
	/// the look turns.
	/// </summary>
	private void ApplyLean(Vector3 lean)
	{
		bool was = _lean != Vector3.Zero;
		bool now = lean != Vector3.Zero;
		_lean = lean;

		if (camera != null && camera.GetParent() is Node3D controller)
		{
			if (now && !was)
			{
				_cameraRest = camera.Position;
			}

			if (now)
			{
				camera.Position = _cameraRest + (controller.GlobalBasis.Inverse() * lean);
			}
			else if (was)
			{
				camera.Position = _cameraRest;
			}
		}

		if (_body != null)
		{
			_body.Position = now ? Basis.Inverse() * lean : Vector3.Zero;
		}
	}

	/// <summary>Out of cover at once, as a teleport or a seat puts a body: no hint, no lean.</summary>
	private void ClearCover()
	{
		_coverNormal = Vector3.Zero;
		_cover = default;
		_leanThisTick = false;
		ApplyLean(Vector3.Zero);
	}

	/// <summary>
	/// A remote body in cover, drawn as its owner's own process has it: its wall found by the same
	/// rays from the position the snapshot gave it, crouched behind a low one and leaned round the
	/// end of a high one by the same rules. Presentation only: the server's hitbox has the lean from
	/// its own simulation.
	/// </summary>
	private void RefreshRemoteCover()
	{
		if (IsSimulated)
		{
			return;
		}

		if (!InCover || GetWorld3D()?.DirectSpaceState is not { } space
			|| !ProbeCover(space, _simPosition, _coverNormal, out CoverContact contact))
		{
			_cover = default;
			if (_lean != Vector3.Zero)
			{
				ApplyLean(Vector3.Zero);
			}

			return;
		}

		_coverNormal = contact.Normal;
		_cover = contact;
		ApplyLean(IsPeeking && contact.IsHigh && contact.Attached
			? PlayerCover.LeanOffset(contact, PlayerCover.LeanSide(contact, Yaw))
			: Vector3.Zero);
	}

	/// <summary>
	/// The body drawn turned to face the wall while in cover and not popped out, and back to the
	/// look otherwise. Presentation, on the render frame: the character's own facing is the look's.
	/// </summary>
	private void PresentCoverBody(double delta)
	{
		// A falling body holds the basis it died with (HumanoidRig.Die).
		if (_body == null || _body.IsDying)
		{
			return;
		}

		float target = 0f;
		if (InCover && !IsPeeking && _cover.IsCover && !_deadPresentation)
		{
			Aim.Angles(-_cover.Normal, out float faceYaw, out _);
			target = Mathf.AngleDifference(Yaw, faceYaw);
		}

		if (_coverTurn == target)
		{
			return;
		}

		_coverTurn = Mathf.Abs(Mathf.AngleDifference(_coverTurn, target)) < 1e-3f
			? target
			: Mathf.LerpAngle(_coverTurn, target, 1f - Mathf.Exp(-CoverTurnRate * (float)delta));
		Vector3 rotation = _body.Rotation;
		_body.Rotation = new Vector3(rotation.X, _coverTurn, rotation.Z);
	}

	// ---- the rays --------------------------------------------------------------

	private bool TryFace(PhysicsDirectSpaceState3D space, Vector3 low, Vector3 direction)
	{
		if (direction == Vector3.Zero
			|| !CoverRay(space, low, low + (direction * PlayerCover.ReachMeters), out _, out Vector3 hitNormal)
			|| !PlayerCover.IsWall(hitNormal))
		{
			return false;
		}

		Vector3 normal = PlayerCover.Level(hitNormal);
		if (normal.Dot(direction) > FacingDot
			|| !WallAlong(space, low, -normal, PlayerCover.ReachMeters + CoverProbeSlackMeters, out Vector3 square, out _)
			|| square.Dot(normal) < SameWallDot)
		{
			return false;
		}

		_coverNormal = square;
		return true;
	}

	/// <summary>Every ray of one look at a wall, from a body at <paramref name="origin"/>, into a <see cref="CoverContact"/>.</summary>
	private bool ProbeCover(PhysicsDirectSpaceState3D space, Vector3 origin, Vector3 hint, out CoverContact contact)
	{
		contact = default;
		Vector3 floor = FloorUnder(space, origin);
		Vector3 low = floor + (Vector3.Up * PlayerCover.MinProbeMeters);
		if (!FindWall(space, low, hint, out Vector3 normal, out float distance))
		{
			return false;
		}

		Vector3 tangent = PlayerCover.TangentOf(normal);
		float reach = distance + CoverProbeSlackMeters;
		Vector3 high = floor + (Vector3.Up * PlayerCover.HighProbeMeters);

		contact.Normal = normal;
		contact.Distance = distance;
		contact.Height = PlayerCover.Classify(true, Hits(space, high, normal, reach));
		contact.StopRight = !Hits(space, low + (tangent * PlayerCover.EdgeStopMeters), normal, reach);
		contact.StopLeft = !Hits(space, low - (tangent * PlayerCover.EdgeStopMeters), normal, reach);

		// High cover's ends are where its high part ends; a low wall's are where it does.
		Vector3 band = contact.IsHigh ? high : low;
		contact.EdgeRight = !Hits(space, band + (tangent * PlayerCover.EdgeMeters), normal, reach);
		contact.EdgeLeft = !Hits(space, band - (tangent * PlayerCover.EdgeMeters), normal, reach);

		if (contact.IsLow)
		{
			Vector3 behind = floor - (normal * (distance + TopDepthMeters));
			contact.TopMeters = CoverRay(space, behind + (Vector3.Up * (PlayerCover.HighProbeMeters + 0.1f)),
				behind + (Vector3.Up * (PlayerCover.MinProbeMeters - 0.2f)), out Vector3 top, out _)
				? top.Y - floor.Y
				: PlayerCover.HighProbeMeters;
		}
		else
		{
			contact.LeanClearRight = contact.EdgeRight ? LeanRoom(space, floor, tangent) : 0f;
			contact.LeanClearLeft = contact.EdgeLeft ? LeanRoom(space, floor, -tangent) : 0f;
		}

		return true;
	}

	/// <summary>The wall: along the hint where it still finds one, or else the nearest round the body.</summary>
	private bool FindWall(PhysicsDirectSpaceState3D space, Vector3 low, Vector3 hint, out Vector3 normal, out float distance)
	{
		if (hint != Vector3.Zero
			&& WallAlong(space, low, -hint, PlayerCover.ReachMeters + CoverProbeSlackMeters, out normal, out distance)
			&& normal.Dot(hint) >= SameWallDot)
		{
			return true;
		}

		bool found = false;
		normal = Vector3.Zero;
		distance = float.MaxValue;
		for (int i = 0; i < CoverSearchRays; i++)
		{
			float angle = i * Mathf.Tau / CoverSearchRays;
			var direction = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
			if (WallAlong(space, low, direction, CoverSearchMeters, out Vector3 n, out float d) && d < distance)
			{
				normal = n;
				distance = d;
				found = true;
			}
		}

		if (!found)
		{
			distance = 0f;
		}

		return found;
	}

	/// <summary>A wall the ray from <paramref name="from"/> along <paramref name="direction"/> meets, and how far its face is from the body's axis.</summary>
	private bool WallAlong(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 direction, float length,
		out Vector3 normal, out float distance)
	{
		normal = Vector3.Zero;
		distance = 0f;
		if (!CoverRay(space, from, from + (direction * length), out Vector3 point, out Vector3 hitNormal)
			|| !PlayerCover.IsWall(hitNormal))
		{
			return false;
		}

		normal = PlayerCover.Level(hitNormal);
		distance = (from - point).Dot(normal);
		return distance > 0f;
	}

	/// <summary>Whether the ray from <paramref name="from"/> into a face with <paramref name="normal"/> meets anything within <paramref name="reach"/>.</summary>
	private bool Hits(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 normal, float reach) =>
		CoverRay(space, from, from - (normal * reach), out _, out _);

	/// <summary>How far a lean along <paramref name="direction"/> is clear, at the legs and the head.</summary>
	private float LeanRoom(PhysicsDirectSpaceState3D space, Vector3 floor, Vector3 direction)
	{
		float clear = PlayerCover.LeanMeters + PlayerCover.LeanClearanceMeters;
		foreach (float height in LeanBandsMeters)
		{
			Vector3 from = floor + (Vector3.Up * height);
			if (CoverRay(space, from, from + (direction * clear), out Vector3 point, out _))
			{
				clear = Mathf.Min(clear, from.DistanceTo(point));
			}
		}

		return clear;
	}

	/// <summary>
	/// The floor under the body's axis, where cover heights are measured from: a ray down from just
	/// above the capsule's lowest point, so a remote body — whose capsule no crouch animation
	/// shortens — finds the same floor its owner does. The capsule's lowest point where the ray
	/// meets nothing.
	/// </summary>
	private Vector3 FloorUnder(PhysicsDirectSpaceState3D space, Vector3 origin)
	{
		float bottom = origin.Y;
		if (_collisionShape?.Shape is CapsuleShape3D capsule)
		{
			bottom += _collisionShape.Position.Y - (capsule.Height * 0.5f);
		}

		var from = new Vector3(origin.X, bottom + 0.5f, origin.Z);
		return space != null && CoverRay(space, from, from + (Vector3.Down * 1.5f), out Vector3 floor, out _)
			? new Vector3(origin.X, floor.Y, origin.Z)
			: new Vector3(origin.X, bottom, origin.Z);
	}

	private Vector3 FloorUnder(Vector3 origin) => FloorUnder(GetWorld3D()?.DirectSpaceState, origin);

	/// <summary>One world-layer ray through the one cached query.</summary>
	private bool CoverRay(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, out Vector3 point, out Vector3 normal)
	{
		_coverRay ??= new PhysicsRayQueryParameters3D { CollisionMask = CollisionLayers.World };
		_coverRay.From = from;
		_coverRay.To = to;

		Godot.Collections.Dictionary hit = space.IntersectRay(_coverRay);
		if (hit.Count == 0)
		{
			point = to;
			normal = Vector3.Zero;
			return false;
		}

		point = hit["position"].AsVector3();
		normal = hit["normal"].AsVector3();
		return true;
	}

	private string StandOrCrouch(in InputContext input, string standing)
	{
		if (!CrouchedNow)
		{
			return standing;
		}

		if (input.Held(InputButtons.Crouch) || !RoomToStand)
		{
			return "PlayerCrouchingState";
		}

		SnapCrouch(false);
		return standing;
	}

	private bool StandUp()
	{
		if (!CrouchedNow)
		{
			return true;
		}

		if (!RoomToStand)
		{
			return false;
		}

		SnapCrouch(false);
		return true;
	}
}
