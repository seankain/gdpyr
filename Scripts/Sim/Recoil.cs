using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// How a primary's shots stray from where it is pointed (docs/LOADOUT_V2.md §4.5): the
/// kick each shot adds and how fast it comes back (LR-D16), and the cones a shot is
/// pushed about in (LR-D17). <see cref="None"/> — every unit's weapon, every mounted gun,
/// the pistol and the hammer — kicks nothing and leaves the cone to
/// <see cref="WeaponStats.SpreadRadians"/>, so those weapons fire exactly as before.
/// </summary>
public readonly struct RecoilStats
{
	/// <summary>Vertical kick one shot adds [rad].</summary>
	public readonly float KickRadians;

	/// <summary>How much of the kick comes back each tick once recovery has started [rad].</summary>
	public readonly float RecoveryRadiansPerTick;

	/// <summary>The aimed cone's half-angle [rad]: the rifle barrel's (§4.1). 0 aims exactly.</summary>
	public readonly float AimedConeRadians;

	/// <summary>The hip cone's half-angle [rad]: 1.5° × the stock's factor.</summary>
	public readonly float HipConeRadians;

	private readonly float[] _pattern;

	public RecoilStats(float kickRadians, float recoveryRadiansPerTick, float[] yawPattern, float aimedConeRadians,
		float hipConeRadians)
	{
		KickRadians = MathF.Max(kickRadians, 0f);
		RecoveryRadiansPerTick = MathF.Max(recoveryRadiansPerTick, 0f);
		_pattern = yawPattern == null ? null : (float[])yawPattern.Clone();
		AimedConeRadians = MathF.Max(aimedConeRadians, 0f);
		HipConeRadians = MathF.Max(hipConeRadians, 0f);
	}

	/// <summary>No kick and no cone of its own: a weapon that is not a built primary.</summary>
	public static RecoilStats None => default;

	public bool Kicks => KickRadians > 0f;

	/// <summary>Whether this weapon's cones are its own rather than <see cref="WeaponStats.SpreadRadians"/>.</summary>
	public bool HasCones => AimedConeRadians > 0f || HipConeRadians > 0f;

	/// <summary>The pattern's entry for shot <paramref name="shot"/>, counted from the life's first: in [-1, 1].</summary>
	public float PatternAt(uint shot) =>
		_pattern == null || _pattern.Length == 0 ? 0f : _pattern[shot % (uint)_pattern.Length];

	/// <summary>Sideways kick of shot <paramref name="shot"/> [rad]: <c>kick × 0.35 × pattern[n mod 8]</c>.</summary>
	public float YawKick(uint shot) => KickRadians * Recoil.YawShare * PatternAt(shot);
}

/// <summary>
/// The kick (docs/LOADOUT_V2.md §4.5, LR-D16): an offset added to where a shot is aimed,
/// carried in <see cref="WeaponState"/> as the offset the last shot left at
/// (<see cref="WeaponState.KickPitch"/>, <see cref="WeaponState.KickYaw"/>) and the tick
/// it left on (<see cref="WeaponState.LastShotTick"/>).
///
/// The offset at any tick is a closed form of those three and the shot count: the last
/// shot's own kick added to the offset it left at, less what has come back since. Nothing
/// is advanced per tick, so a weapon put away recovers as one in the hands does, and the
/// server, the owning client and a replay all derive the same offset from the same state
/// (docs/NETCODE.md §3.1).
/// </summary>
public static class Recoil
{
	/// <summary>Ticks after a shot before the kick starts to come back.</summary>
	public const int RecoveryDelayTicks = 8;

	/// <summary>Sideways kick as a share of the vertical (§4.5).</summary>
	public const float YawShare = 0.35f;

	/// <summary>Steps in a receiver's yaw pattern before it repeats.</summary>
	public const int PatternLength = 8;

	/// <summary>
	/// Less than this of a kick left counts as none [rad], about 0.00006°: what keeps a
	/// recovery that should end on a tick from ending a tick late on a rounding error.
	/// </summary>
	public const float SettledRadians = 1e-6f;

	/// <summary>
	/// The kick a shot fired on <paramref name="tick"/> would leave at: the offset the last
	/// shot left at plus that shot's own kick, each recovered toward zero at the
	/// receiver's rate for every tick past <see cref="RecoveryDelayTicks"/> since it. Zero
	/// before the first shot of a life. What the camera draws on that tick.
	/// </summary>
	public static void Offset(in WeaponState state, in RecoilStats recoil, uint tick, out float pitch, out float yaw)
	{
		if (state.ShotIndex == 0)
		{
			pitch = 0f;
			yaw = 0f;
			return;
		}

		uint last = state.ShotIndex - 1;
		pitch = state.KickPitch + recoil.KickRadians;
		yaw = state.KickYaw + recoil.YawKick(last);

		long since = (long)tick - state.LastShotTick;
		long recovering = since - RecoveryDelayTicks;
		if (recovering <= 0 || recoil.RecoveryRadiansPerTick <= 0f)
		{
			return;
		}

		float back = recoil.RecoveryRadiansPerTick * recovering;
		pitch = TowardZero(pitch, back);
		yaw = TowardZero(yaw, back);
	}

	/// <summary>
	/// What firing on <paramref name="tick"/> does to the kick: the shot leaves at the
	/// offset accumulated before it, which becomes the state's, and its own kick is added
	/// on the next read. Called by <see cref="WeaponSim.Step"/> before it counts the shot.
	/// </summary>
	public static void Fire(ref WeaponState state, in RecoilStats recoil, uint tick)
	{
		Offset(state, recoil, tick, out float pitch, out float yaw);
		state.KickPitch = pitch;
		state.KickYaw = yaw;
		state.LastShotTick = tick;
	}

	/// <summary>
	/// <paramref name="aim"/> turned by a kick: up by <paramref name="pitch"/> and by
	/// <paramref name="yaw"/> in <see cref="Aim.Direction"/>'s sense. No kick returns the
	/// aim untouched — a round trip through the angles would not be bit-exact, and a weapon
	/// that does not kick has to fire exactly as it did.
	/// </summary>
	public static Vector3 Apply(Vector3 aim, float pitch, float yaw)
	{
		if ((pitch == 0f && yaw == 0f) || aim == Vector3.Zero)
		{
			return aim;
		}

		Aim.Angles(aim, out float aimYaw, out float aimPitch);
		const float Limit = 1.55f;
		return Aim.Direction(aimYaw + yaw, Math.Clamp(aimPitch + pitch, -Limit, Limit));
	}

	/// <summary>
	/// The cone a shot is pushed about in, from the hip cone at <paramref name="aimed"/> 0 to
	/// the aimed cone at 1 (<see cref="Ads.Progress"/>). A weapon without cones of its own
	/// keeps <see cref="WeaponStats.SpreadRadians"/>.
	/// </summary>
	public static float Cone(in RecoilStats recoil, in WeaponStats stats, float aimed)
	{
		if (!recoil.HasCones)
		{
			return stats.SpreadRadians;
		}

		float t = Math.Clamp(aimed, 0f, 1f);
		return recoil.HipConeRadians + ((recoil.AimedConeRadians - recoil.HipConeRadians) * t);
	}

	/// <summary>Ticks from a shot until its kick has fully come back: the delay, then the climb at the recovery rate.</summary>
	public static int SettleTicks(float kickRadians, in RecoilStats recoil) =>
		recoil.RecoveryRadiansPerTick <= 0f
			? int.MaxValue
			: RecoveryDelayTicks + (int)MathF.Ceiling((kickRadians - SettledRadians) / recoil.RecoveryRadiansPerTick);

	private static float TowardZero(float value, float by)
	{
		float left = MathF.Abs(value) - by;
		return left <= SettledRadians ? 0f : MathF.CopySign(left, value);
	}
}
