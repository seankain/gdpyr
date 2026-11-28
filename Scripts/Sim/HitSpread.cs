using System;
using System.Globalization;
using System.Text;
using Godot;

namespace Gdpyr.Sim;

/// <summary>What a body was doing when a round struck it: what picks the bone bands it is read against (docs/LOADOUT_V2.md LR-D8, D9).</summary>
public enum HitPose : byte
{
	/// <summary>On its feet: idle, walking, running or sprinting.</summary>
	Standing = 0,

	/// <summary>Crouched, still or moving.</summary>
	Crouched = 1,

	/// <summary>Sliding: drawn as the crouch, its capsule shorter than standing and taller than crouched.</summary>
	Sliding = 2,

	/// <summary>Jumping or falling.</summary>
	Airborne = 3,

	/// <summary>In a crew vehicle's seat, hit as the seat's capsule.</summary>
	Seated = 4,

	/// <summary>On a ladder.</summary>
	Climbing = 5,
}

/// <summary>Who fired the round that struck a player.</summary>
public enum HitShooter : byte
{
	/// <summary>A ground-force player: a person, a bot or an agent seat.</summary>
	Player = 0,

	/// <summary>A strategist's unit, a mounted gun or anything else without a player behind it.</summary>
	Unit = 1,
}

/// <summary>
/// Where one round struck a player, in the body's own frame (docs/LOADOUT_V2.md §11 LR0).
///
/// Heights and offsets are in metres from the body's origin — the character's floor
/// point, where the drawn mannequin stands — rather than as fractions of the capsule,
/// because the capsule is animated (crouching moves its centre below the origin) and
/// the region a hit lands in is a question about the body as drawn. The capsule is
/// kept beside them, so a band in capsule fractions can be read from the same sample.
/// </summary>
public readonly struct HitSample
{
	/// <summary>Height above the body's origin [m].</summary>
	public readonly float Height;

	/// <summary>Offset across the body's facing [m]; positive is the body's right.</summary>
	public readonly float Lateral;

	/// <summary>Offset along the body's facing [m]; positive is in front of the body.</summary>
	public readonly float Forward;

	/// <summary>The capsule's lowest and highest points above the origin [m], and its radius.</summary>
	public readonly float CapsuleLow, CapsuleHigh, Radius;

	public readonly HitPose Pose;
	public readonly HitShooter Shooter;

	/// <summary>The weapon the round came from, as the damage record names it.</summary>
	public readonly byte Weapon;

	public HitSample(float height, float lateral, float forward, float capsuleLow, float capsuleHigh, float radius,
		HitPose pose, HitShooter shooter, byte weapon)
	{
		Height = height;
		Lateral = lateral;
		Forward = forward;
		CapsuleLow = capsuleLow;
		CapsuleHigh = capsuleHigh;
		Radius = radius;
		Pose = pose;
		Shooter = shooter;
		Weapon = weapon;
	}

	/// <summary>
	/// The sample for a round that struck <paramref name="capsule"/> at <paramref name="point"/>,
	/// the body standing at <paramref name="origin"/> and facing <paramref name="yaw"/>
	/// (<see cref="Aim.Direction"/>'s convention: 0 faces −Z, and the right is +X).
	/// </summary>
	public static HitSample Of(in HitCapsule capsule, Vector3 origin, float yaw, Vector3 point, HitPose pose,
		HitShooter shooter, byte weapon)
	{
		Vector3 forward = new(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
		Vector3 right = new(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
		Vector3 local = point - origin;
		float low = MathF.Min(capsule.Bottom.Y, capsule.Top.Y) - capsule.Radius - origin.Y;
		float high = MathF.Max(capsule.Bottom.Y, capsule.Top.Y) + capsule.Radius - origin.Y;
		return new HitSample(local.Y, local.Dot(right), local.Dot(forward), low, high, capsule.Radius, pose,
			shooter, weapon);
	}

	/// <summary>Where the hit is along the capsule's height: 0 at its lowest point, 1 at its highest.</summary>
	public float CapsuleFraction
	{
		get
		{
			float span = CapsuleHigh - CapsuleLow;
			return span > 0f ? Math.Clamp((Height - CapsuleLow) / span, 0f, 1f) : 0f;
		}
	}

	/// <summary>The offset across the facing as a share of the radius: 0 on the axis, 1 at the side.</summary>
	public float LateralFraction => Radius > 0f ? Math.Clamp(MathF.Abs(Lateral) / Radius, 0f, 1f) : 0f;

	/// <summary>One line of the hit log: the fields in declaration order, invariant culture.</summary>
	public string ToJson(uint tick, int victim) => string.Format(CultureInfo.InvariantCulture,
		"{{\"kind\":\"hit\",\"tick\":{0},\"victim\":{1},\"h\":{2:0.###},\"lat\":{3:0.###},\"fwd\":{4:0.###},"
		+ "\"lo\":{5:0.###},\"hi\":{6:0.###},\"r\":{7:0.###},\"pose\":\"{8}\",\"shooter\":\"{9}\",\"weapon\":{10}}}",
		tick, victim, Height, Lateral, Forward, CapsuleLow, CapsuleHigh, Radius, Pose.ToString().ToLowerInvariant(),
		Shooter.ToString().ToLowerInvariant(), Weapon);
}

/// <summary>
/// The debug counter LR0 asks for (docs/LOADOUT_V2.md §11, D1): every round that strikes a
/// player, binned by who fired it, the pose, a tenth of the capsule's height and whether it
/// was in the outer 45 % of the radius. Cheap enough to keep on in every round — a few
/// hundred integers — so the spread can be read from play with people as well as from
/// bot-only rounds; the server prints it at each round's end.
/// </summary>
public sealed class HitSpreadCounter
{
	/// <summary>Height bins: tenths of the capsule.</summary>
	public const int HeightBins = 10;

	/// <summary>The share of the radius beyond which a hit counts as outer (LR-D8's arm rule).</summary>
	public const float OuterFraction = 0.55f;

	private static readonly int Shooters = Enum.GetValues<HitShooter>().Length;
	private static readonly int Poses = Enum.GetValues<HitPose>().Length;

	private readonly int[] _bins = new int[Shooters * Poses * HeightBins * 2];

	public int Total { get; private set; }

	public void Record(in HitSample sample)
	{
		int bin = Math.Min((int)(sample.CapsuleFraction * HeightBins), HeightBins - 1);
		int outer = sample.LateralFraction > OuterFraction ? 1 : 0;
		_bins[Index(sample.Shooter, sample.Pose, bin, outer)]++;
		Total++;
	}

	/// <summary>Hits counted in one bin.</summary>
	public int Count(HitShooter shooter, HitPose pose, int heightBin, bool outer) =>
		heightBin < 0 || heightBin >= HeightBins ? 0 : _bins[Index(shooter, pose, heightBin, outer ? 1 : 0)];

	/// <summary>Hits counted for one shooter in one pose.</summary>
	public int Count(HitShooter shooter, HitPose pose)
	{
		int n = 0;
		for (int bin = 0; bin < HeightBins; bin++)
		{
			n += Count(shooter, pose, bin, false) + Count(shooter, pose, bin, true);
		}

		return n;
	}

	public void Clear()
	{
		Array.Clear(_bins);
		Total = 0;
	}

	/// <summary>
	/// One line per shooter and pose that has hits: its count, then each height tenth from the
	/// feet up as inner+outer.
	/// </summary>
	public string Summary()
	{
		var text = new StringBuilder();
		text.Append(CultureInfo.InvariantCulture, $"hit spread: {Total} hits");
		foreach (HitShooter shooter in Enum.GetValues<HitShooter>())
		{
			foreach (HitPose pose in Enum.GetValues<HitPose>())
			{
				int n = Count(shooter, pose);
				if (n == 0)
				{
					continue;
				}

				text.Append(CultureInfo.InvariantCulture,
					$"\n  {shooter.ToString().ToLowerInvariant()} · {pose.ToString().ToLowerInvariant()} {n}:");
				for (int bin = 0; bin < HeightBins; bin++)
				{
					text.Append(CultureInfo.InvariantCulture,
						$" {Count(shooter, pose, bin, false)}+{Count(shooter, pose, bin, true)}");
				}
			}
		}

		return text.ToString();
	}

	private static int Index(HitShooter shooter, HitPose pose, int heightBin, int outer) =>
		((((int)shooter * Poses) + (int)pose) * HeightBins + heightBin) * 2 + outer;
}
