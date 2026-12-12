using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// The ground force's over-the-shoulder view (docs/THIRD_PERSON.md §2, §3): where the camera
/// sits, which sights take the player to the eyepiece, and how a frame's look is turned so a
/// round leaves its shot origin for the point under the reticle.
///
/// Nothing here is simulated. The camera is a client's own, as the sights' zoom always was
/// (docs/NETCODE.md §4.7), and the one thing it changes about the simulation is the look a
/// frame carries: the angles from where the round leaves to what the reticle covers, worked
/// out at the sampler (<see cref="Converge"/>), with the walk turned so it still goes where
/// the camera faces (<see cref="TurnMoveAxes"/>). The server, the bots and every replay go on
/// reading one look per frame, as they always have.
/// </summary>
public static class ThirdPerson
{
	/// <summary>How far across the look the camera's line of sight runs from the eye [m].</summary>
	public const float ShoulderMeters = 0.6f;

	/// <summary>How far above the eye it runs [m]: the head sits a little under the reticle.</summary>
	public const float RiseMeters = 0.2f;

	/// <summary>How far back along the look the camera sits from the shoulder [m], before a wall shortens it.</summary>
	public const float BoomMeters = 2.6f;

	/// <summary>The radius of the sphere the camera's boom and shoulder are swept with, so its near plane stays out of walls [m].</summary>
	public const float CameraRadiusMeters = 0.2f;

	/// <summary>
	/// How far into a telescopic optic's raise the view cuts to the eye (<see cref="AtEyepiece"/>):
	/// the camera flies from the shoulder to the eye over the raise up to here, and the eyepiece's
	/// surround fades in from just after it (<c>ScopeOverlay.FadeInAt</c>, 0.55).
	/// </summary>
	public const float EyepieceAtProgress = 0.5f;

	/// <summary>
	/// A point under the reticle closer than this to the shot origin is not converged on: the
	/// look keeps the camera's direction [m]. Pressed against a wall, the angles to its face
	/// would swing with every centimetre the camera moves.
	/// </summary>
	public const float MinConvergeMeters = 1.5f;

	/// <summary>
	/// The most the frame's look is turned off the camera's, in yaw and in pitch [rad]: about 20°.
	/// At 1.5 m the shoulder's 0.6 m is 22°; past it a body would be drawn twisted against its
	/// own walk.
	/// </summary>
	public const float MaxConvergeRadians = 0.35f;

	/// <summary>How far down the camera's line of sight the aim point is when it meets nothing [m].</summary>
	public const float FarMeters = 1000f;

	/// <summary>
	/// Whether raising <paramref name="stats"/>' sights takes the view to the eye: a telescopic
	/// optic — the sniper scope and the medium sight, the two that magnify past a reflex — does;
	/// irons, a reflex, the pump's full stock and the pistol zoom the shoulder view a little
	/// instead, and an unsighted pump only braces (docs/THIRD_PERSON.md §3).
	/// </summary>
	public static bool UsesEyepiece(in AimStats stats) =>
		stats.CanAim && stats.Sight is AimSight.Scope or AimSight.Ring;

	/// <summary>
	/// How far the camera has come from the shoulder towards the eye, 0 at the hip and 1 at the
	/// cut (<see cref="EyepieceAtProgress"/>); always 0 for sights that stay over the shoulder.
	/// </summary>
	public static float FlyIn(in AimStats stats, float progress) =>
		UsesEyepiece(stats) ? Math.Clamp(progress / EyepieceAtProgress, 0f, 1f) : 0f;

	/// <summary>Whether the view is at the eye, the eyepiece's, at <paramref name="progress"/> into the raise.</summary>
	public static bool AtEyepiece(in AimStats stats, float progress) =>
		UsesEyepiece(stats) && progress >= EyepieceAtProgress;

	/// <summary>The level unit vector to the right of a look at <paramref name="yaw"/>, in <see cref="Aim.Direction"/>'s convention.</summary>
	public static Vector3 Right(float yaw) => new(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));

	/// <summary>
	/// The shoulder: where the camera's line of sight starts, beside and above the eye —
	/// <paramref name="side"/> +1 for the right shoulder, −1 for the left.
	/// </summary>
	public static Vector3 Shoulder(Vector3 eye, float yaw, int side, float shoulderMeters = ShoulderMeters,
		float riseMeters = RiseMeters) =>
		eye + (Right(yaw) * (Math.Sign(side == 0 ? 1 : side) * shoulderMeters)) + (Vector3.Up * riseMeters);

	/// <summary>The camera, <paramref name="boomMeters"/> back from the shoulder along the look.</summary>
	public static Vector3 CameraAt(Vector3 shoulder, float yaw, float pitch, float boomMeters) =>
		shoulder - (Aim.Direction(yaw, pitch) * boomMeters);

	/// <summary>
	/// The look a frame carries so that a round from <paramref name="origin"/> goes through
	/// <paramref name="point"/>, the point under the reticle: the angles of the line between them,
	/// held to within <see cref="MaxConvergeRadians"/> of the camera's look
	/// (<paramref name="viewYaw"/>, <paramref name="viewPitch"/>) in each of yaw and pitch. A point
	/// nearer than <see cref="MinConvergeMeters"/> keeps the camera's look.
	/// </summary>
	public static void Converge(Vector3 origin, Vector3 point, float viewYaw, float viewPitch, out float yaw,
		out float pitch)
	{
		Vector3 line = point - origin;
		if (!(line.Length() >= MinConvergeMeters))
		{
			yaw = viewYaw;
			pitch = viewPitch;
			return;
		}

		Aim.Angles(line, out float lineYaw, out float linePitch);
		float yawOff = Math.Clamp(Mathf.AngleDifference(viewYaw, lineYaw), -MaxConvergeRadians, MaxConvergeRadians);
		yaw = viewYaw + yawOff;
		pitch = Math.Clamp(viewPitch + Math.Clamp(linePitch - viewPitch, -MaxConvergeRadians, MaxConvergeRadians),
			-Quantize.HalfPi, Quantize.HalfPi);
	}

	/// <summary>
	/// The walk keys turned so that, read against <paramref name="aimYaw"/> — the yaw the frame
	/// carries — they ask for the direction they would against <paramref name="viewYaw"/>, the
	/// camera's: <c>Movement.Direction(TurnMoveAxes(a, v, y), y) == Movement.Direction(a, v)</c>.
	/// The camera faces where the walk goes whatever the convergence did to the look.
	/// </summary>
	public static Vector2 TurnMoveAxes(Vector2 axes, float viewYaw, float aimYaw)
	{
		if (axes == Vector2.Zero)
		{
			return axes;
		}

		float turn = Mathf.AngleDifference(aimYaw, viewYaw);
		float cos = MathF.Cos(turn);
		float sin = MathF.Sin(turn);

		// Basis.FromEuler(0, θ, 0) * (x, 0, z) = (x cos θ + z sin θ, 0, −x sin θ + z cos θ).
		var turned = new Vector2((axes.X * cos) + (axes.Y * sin), (-axes.X * sin) + (axes.Y * cos));

		// Quantized per axis to a byte (InputFrame.MoveX/MoveZ): a diagonal turned keeps its
		// length, and no axis may leave [-1, 1].
		return new Vector2(Math.Clamp(turned.X, -1f, 1f), Math.Clamp(turned.Y, -1f, 1f));
	}

	/// <summary>
	/// The point the line of sight from <paramref name="cameraAt"/> along <paramref name="forward"/>
	/// should be measured from: where it passes the body (<paramref name="eye"/>), so a pillar
	/// between the camera and the player is never what the reticle is on.
	/// </summary>
	public static Vector3 SightStart(Vector3 cameraAt, Vector3 forward, Vector3 eye)
	{
		float along = (eye - cameraAt).Dot(forward);
		return along > 0f ? cameraAt + (forward * along) : cameraAt;
	}
}
