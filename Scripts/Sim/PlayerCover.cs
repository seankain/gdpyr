using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>How tall the wall a player has taken cover behind is (docs/THIRD_PERSON.md §4.2).</summary>
public enum CoverHeight : byte
{
	/// <summary>No wall to take cover behind.</summary>
	None = 0,

	/// <summary>Hides a crouched body and is fired over standing: the map's 1.2 m walls, a sandbag wall.</summary>
	Low = 1,

	/// <summary>Hides a standing body: a block, a building's wall. Leaned out of at its ends.</summary>
	High = 2,
}

/// <summary>How a body's weapons fire from where it is (docs/THIRD_PERSON.md §5).</summary>
public enum CoverFire : byte
{
	/// <summary>From the eye, along the look: out of cover, sliding in to it, or popped out of it.</summary>
	Open = 0,

	/// <summary>Held over the wall or round its end, unseen: from <see cref="PlayerCover.BlindOrigin"/>, in the blind cone.</summary>
	Blind = 1,

	/// <summary>Behind high cover away from its ends: nowhere to put the muzzle, and the trigger is dead.</summary>
	Blocked = 2,
}

/// <summary>
/// One look at the wall a body is taking cover against, from the rays its character cast this tick
/// (<c>fps_controller.TryHoldCover</c>): which way the wall faces, how far it is, how tall, and
/// where it ends either side. Everything the cover states decide is decided from this and the
/// frame, by <see cref="PlayerCover"/>'s rules, so a tick replayed from the same position decides
/// the same (docs/NETCODE.md §3.2).
///
/// "Right" and "left" are as a body facing the wall has them: <see cref="Tangent"/> runs right.
/// </summary>
public struct CoverContact
{
	/// <summary>Level unit vector out of the wall's face, towards the body.</summary>
	public Vector3 Normal;

	/// <summary>From the body's axis to the face, along −<see cref="Normal"/> [m].</summary>
	public float Distance;

	public CoverHeight Height;

	/// <summary>The wall ends within <see cref="PlayerCover.EdgeStopMeters"/> to the right: no further that way.</summary>
	public bool StopRight;

	/// <inheritdoc cref="StopRight"/>
	public bool StopLeft;

	/// <summary>
	/// The wall's cover ends within <see cref="PlayerCover.EdgeMeters"/> to the right — for high
	/// cover, its high part — so a body can lean out and fire round it that way.
	/// </summary>
	public bool EdgeRight;

	/// <inheritdoc cref="EdgeRight"/>
	public bool EdgeLeft;

	/// <summary>A low wall's top above the floor [m]; for high cover, unused.</summary>
	public float TopMeters;

	/// <summary>How far a lean out to the right is clear before it meets anything [m].</summary>
	public float LeanClearRight;

	/// <inheritdoc cref="LeanClearRight"/>
	public float LeanClearLeft;

	public readonly bool IsCover => Height != CoverHeight.None;

	public readonly bool IsLow => Height == CoverHeight.Low;

	public readonly bool IsHigh => Height == CoverHeight.High;

	/// <summary>Level unit vector along the face, to the right of a body facing the wall.</summary>
	public readonly Vector3 Tangent => PlayerCover.TangentOf(Normal);

	/// <summary>Against the wall: the slide in is over, and the body may peek, lean and blind-fire.</summary>
	public readonly bool Attached => IsCover && Distance <= PlayerCover.AttachMeters + PlayerCover.AttachToleranceMeters;

	/// <summary>Whether there is an end to lean out of, either side.</summary>
	public readonly bool AtEdge => EdgeRight || EdgeLeft;
}

/// <summary>
/// Taking cover (docs/THIRD_PERSON.md §4): the rules the two cover states and the weapons step by,
/// with no engine — the character casts the rays and fills a <see cref="CoverContact"/>, and these
/// say where it goes, whether it may pop up, lean out or blind-fire, and where a round or a grenade
/// leaves from when it does.
///
/// Heights are above the floor the body stands on, not its origin: a crouch lifts the origin
/// 0.3 m (the crouch animation shortens the capsule from the top and the bottom), and the floor is
/// where a wall's height is measured from.
/// </summary>
public static class PlayerCover
{
	/// <summary>How far a wall may be from the body's axis for the cover key to slide it there [m].</summary>
	public const float ReachMeters = 3f;

	/// <summary>The body's capsule radius (Scenes/fps_controller.tscn's default capsule).</summary>
	public const float BodyRadiusMeters = 0.5f;

	/// <summary>Between the capsule and the face once in cover [m]: close, never touching.</summary>
	public const float GapMeters = 0.05f;

	/// <summary>From the body's axis to the face once in cover [m].</summary>
	public const float AttachMeters = BodyRadiusMeters + GapMeters;

	/// <summary>How far past <see cref="AttachMeters"/> still counts as against the wall [m].</summary>
	public const float AttachToleranceMeters = 0.08f;

	/// <summary>The slide in to the wall [m/s]: three metres in under half a second.</summary>
	public const float SlideInMetersPerSecond = 7f;

	/// <summary>Along a low wall, crouched [m/s]: the crouch's own speed.</summary>
	public const float LowMoveMetersPerSecond = 2f;

	/// <summary>Along a high wall, standing against it [m/s].</summary>
	public const float HighMoveMetersPerSecond = 2.5f;

	/// <summary>
	/// A wall must reach this high above the floor to be cover at all [m]: the cover board's
	/// own floor for a box worth planning for (<see cref="CoverBoard.MinHeightMeters"/>).
	/// </summary>
	public const float MinProbeMeters = 0.9f;

	/// <summary>
	/// A wall that reaches this high is high cover [m]: a standing eye, 1.5 m, does not clear it
	/// by the 0.15 m a shot over a wall needs (<see cref="CoverBoard.FireClearanceMeters"/>).
	/// Under it, the wall is low: crouched behind, fired over standing.
	/// </summary>
	public const float HighProbeMeters = 1.35f;

	/// <summary>The body stops sliding with its axis this far inside the wall's end [m].</summary>
	public const float EdgeStopMeters = 0.35f;

	/// <summary>
	/// An end of the wall's cover within this of the axis is an edge to lean out of and fire round
	/// [m]: always true once a slide has stopped at <see cref="EdgeStopMeters"/>.
	/// </summary>
	public const float EdgeMeters = 0.45f;

	/// <summary>
	/// How far a lean out of high cover carries the eye and the upper body across the face [m]:
	/// from at most <see cref="EdgeMeters"/> inside the end to 0.35 m past it.
	/// </summary>
	public const float LeanMeters = 0.8f;

	/// <summary>What a lean keeps back from whatever stops it [m].</summary>
	public const float LeanClearanceMeters = 0.15f;

	/// <summary>A lean shorter than this, for want of room, is no lean: the body stays in cover [m].</summary>
	public const float MinLeanMeters = 0.45f;

	/// <summary>A walk this squarely away from the wall (the dot of the walk with the face's normal) leaves cover.</summary>
	public const float AwayDot = 0.7f;

	/// <summary>A surface whose normal leans further from level than this (|y|) is a floor, a roof or a ramp, not a wall.</summary>
	public const float MaxWallNormalY = 0.3f;

	/// <summary>A blind round over a low wall leaves this far above its top [m].</summary>
	public const float OverTopMeters = 0.15f;

	/// <summary>A grenade over a low wall leaves this far above its top [m].</summary>
	public const float ThrowOverTopMeters = 0.35f;

	/// <summary>How far over the face a blind round or a grenade leaves, so it starts above the wall and not beside it [m].</summary>
	public const float OverFaceMeters = 0.1f;

	/// <summary>Round the end of high cover, a blind round leaves from shoulder height [m].</summary>
	public const float ShoulderMeters = 1.35f;

	/// <summary>Round the end of high cover, a grenade leaves from head height [m].</summary>
	public const float HeadMeters = 1.5f;

	/// <summary>
	/// The cone a blind round leaves in, at least [rad]: 6°, four times the hip's 1.5°. Fired
	/// with the weapon held over the wall or round its end, unseen down any sight.
	/// </summary>
	public const float BlindConeRadians = 0.10471976f;

	/// <summary>Level unit vector along a face with <paramref name="normal"/>, to the right of a body facing it.</summary>
	public static Vector3 TangentOf(Vector3 normal) => new(normal.Z, 0f, -normal.X);

	/// <summary>Whether a surface with <paramref name="hitNormal"/> is a wall a body can put its back to.</summary>
	public static bool IsWall(Vector3 hitNormal) =>
		hitNormal != Vector3.Zero && MathF.Abs(hitNormal.Normalized().Y) <= MaxWallNormalY;

	/// <summary>The level part of <paramref name="normal"/>, as a unit vector; zero for a level surface.</summary>
	public static Vector3 Level(Vector3 normal)
	{
		var level = new Vector3(normal.X, 0f, normal.Z);
		return level.LengthSquared() > 1e-8f ? level.Normalized() : Vector3.Zero;
	}

	/// <summary>
	/// The wall's height from two rays at its face: one at <see cref="MinProbeMeters"/> and one at
	/// <see cref="HighProbeMeters"/>. A wall the low ray misses is not cover, whatever the high one met.
	/// </summary>
	public static CoverHeight Classify(bool minHit, bool highHit) =>
		!minHit ? CoverHeight.None : highHit ? CoverHeight.High : CoverHeight.Low;

	/// <summary>How fast a body moves along <paramref name="contact"/>'s wall [m/s], before the kit's scale.</summary>
	public static float MoveSpeed(in CoverContact contact) =>
		contact.IsLow ? LowMoveMetersPerSecond : HighMoveMetersPerSecond;

	/// <summary>Whether <paramref name="wish"/>, the walk asked for, leaves the wall: squarely away from its face.</summary>
	public static bool WalksAway(in CoverContact contact, Vector3 wish) =>
		wish != Vector3.Zero && wish.Dot(contact.Normal) >= AwayDot;

	/// <summary>
	/// The level velocity a body in cover moves at this tick [m/s]: along the face by the walk's
	/// share of it, stopped short of either end (<see cref="CoverContact.StopRight"/>), and in to
	/// the face at up to <see cref="SlideInMetersPerSecond"/> until it is
	/// <see cref="AttachMeters"/> from it — the slide in, then holding there. A body that may
	/// not move along it (<paramref name="slide"/> false: peeking, leaning) only holds.
	/// </summary>
	public static Vector3 Velocity(in CoverContact contact, Vector3 wish, float moveScale, float dt, bool slide)
	{
		Vector3 tangent = contact.Tangent;
		Vector3 velocity = Vector3.Zero;

		if (slide && wish != Vector3.Zero)
		{
			float along = wish.Dot(tangent);
			if ((along > 0f && contact.StopRight) || (along < 0f && contact.StopLeft))
			{
				along = 0f;
			}

			velocity += tangent * (along * MoveSpeed(contact) * MathF.Max(moveScale, 0f));
		}

		float gap = contact.Distance - AttachMeters;
		float inward = dt > 0f ? Math.Clamp(gap / dt, -SlideInMetersPerSecond, SlideInMetersPerSecond) : 0f;
		velocity -= contact.Normal * inward;
		return velocity;
	}

	/// <summary>
	/// Whether aiming pops the body out of <paramref name="contact"/>'s cover: up over a low wall
	/// when there is room overhead to stand (<paramref name="roomToStand"/>), out round an end of a
	/// high one when there is one to lean out of with room for the lean.
	/// </summary>
	public static bool MayPeek(in CoverContact contact, bool roomToStand) =>
		contact.Attached && (contact.IsLow ? roomToStand : contact.IsHigh && LeanSide(contact, 0f) != 0);

	/// <summary>
	/// Which end of high cover a lean goes out of: +1 right, −1 left, 0 none. The only end in
	/// reach, with room to lean; with both — a pillar narrower than a body — the one the look
	/// (<paramref name="yaw"/>) is turned towards, right when it is square on.
	/// </summary>
	public static int LeanSide(in CoverContact contact, float yaw)
	{
		bool right = contact.EdgeRight && contact.LeanClearRight >= MinLeanMeters;
		bool left = contact.EdgeLeft && contact.LeanClearLeft >= MinLeanMeters;
		if (right && left)
		{
			return Aim.Direction(yaw, 0f).Dot(contact.Tangent) < 0f ? -1 : 1;
		}

		return right ? 1 : left ? -1 : 0;
	}

	/// <summary>
	/// How far a lean to <paramref name="side"/> carries the eye and upper body [m]:
	/// <see cref="LeanMeters"/>, or less where something is in the way.
	/// </summary>
	public static float LeanReach(in CoverContact contact, int side)
	{
		float clear = side > 0 ? contact.LeanClearRight : side < 0 ? contact.LeanClearLeft : 0f;
		return Math.Clamp(clear - LeanClearanceMeters, 0f, LeanMeters);
	}

	/// <summary>The offset a lean to <paramref name="side"/> puts on the eye and the hitbox, in the world.</summary>
	public static Vector3 LeanOffset(in CoverContact contact, int side) =>
		side == 0 ? Vector3.Zero : contact.Tangent * (side * LeanReach(contact, side));

	/// <summary>
	/// Whether a round can be blind-fired from <paramref name="contact"/>'s cover, held over a low
	/// wall anywhere along it or round an end of a high one. Elsewhere behind high cover there is
	/// nowhere to put the muzzle, and the trigger is dead.
	/// </summary>
	public static bool MayBlindFire(in CoverContact contact) =>
		contact.Attached && (contact.IsLow || (contact.IsHigh && LeanSide(contact, 0f) != 0));

	/// <summary>Whether a grenade can be thrown from <paramref name="contact"/>'s cover: where a blind round could be fired.</summary>
	public static bool MayThrow(in CoverContact contact) => MayBlindFire(contact);

	/// <summary>
	/// How a body fires this tick: in the open unless it is in cover (<paramref name="inCover"/>),
	/// against the wall and not popped out of it (<paramref name="peeking"/>); then blind where
	/// it may be, and not at all where it may not. The same answer serves a grenade, which leaves
	/// from <see cref="ThrowOrigin"/> where a blind round would leave from <see cref="BlindOrigin"/>.
	/// </summary>
	public static CoverFire Fire(bool inCover, bool peeking, in CoverContact contact) =>
		!inCover || peeking || !contact.Attached ? CoverFire.Open
		: MayBlindFire(contact) ? CoverFire.Blind
		: CoverFire.Blocked;

	/// <summary>
	/// Where a blind round leaves from: over a low wall's top at the body's place along it, or
	/// round the end of high cover at shoulder height. <paramref name="floor"/> is the floor under
	/// the body's axis; <paramref name="yaw"/> picks the end of a narrow pillar.
	/// </summary>
	public static Vector3 BlindOrigin(in CoverContact contact, Vector3 floor, float yaw) =>
		contact.IsLow
			? OverTop(contact, floor, OverTopMeters)
			: Round(contact, floor, yaw, ShoulderMeters);

	/// <summary>Where a grenade leaves from in cover: higher over a low wall's top, or round an end of high cover at head height.</summary>
	public static Vector3 ThrowOrigin(in CoverContact contact, Vector3 floor, float yaw) =>
		contact.IsLow
			? OverTop(contact, floor, ThrowOverTopMeters)
			: Round(contact, floor, yaw, HeadMeters);

	/// <summary>
	/// The buttons a body's weapons see this tick for <paramref name="fire"/>: all of them, but
	/// behind high cover away from its ends (<see cref="CoverFire.Blocked"/>), where the trigger and
	/// the throw are dead — not a swing (<paramref name="melee"/>), which hits whatever is in front.
	/// The edges stay measured against the buttons the frame held: a trigger held into the open
	/// fires a semi-automatic weapon on its next press, as one held through a reload does.
	/// </summary>
	public static ushort WeaponButtons(ushort buttons, CoverFire fire, bool melee) =>
		fire != CoverFire.Blocked
			? buttons
			: (ushort)(buttons & ~(ushort)((melee ? InputButtons.None : InputButtons.Fire) | InputButtons.Grenade));

	/// <summary>The cone a blind round leaves in: the weapon's at the hip, and never tighter than <see cref="BlindConeRadians"/>.</summary>
	public static float BlindCone(float coneRadians) => MathF.Max(coneRadians, BlindConeRadians);

	private static Vector3 OverTop(in CoverContact contact, Vector3 floor, float above)
	{
		Vector3 face = floor - (contact.Normal * (contact.Distance + OverFaceMeters));
		return new Vector3(face.X, floor.Y + contact.TopMeters + above, face.Z);
	}

	private static Vector3 Round(in CoverContact contact, Vector3 floor, float yaw, float height)
	{
		int side = LeanSide(contact, yaw);
		Vector3 across = contact.Tangent * (side * LeanReach(contact, side));
		return floor + across + (Vector3.Up * height);
	}
}
