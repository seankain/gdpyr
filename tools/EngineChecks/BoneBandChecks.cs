using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Gdpyr.Characters;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The bone heights a hit's region is read against (docs/LOADOUT_V2.md LR-D8, decision D9:
/// bands from the humanoid's bones, per pose), run by <c>scripts/bone-band-checks.sh</c> on a
/// copy of the tree with this file added as an autoload; not part of the game.
///
/// The mannequin a player is drawn as (<see cref="HumanoidRig"/>, fitted to the 2 m standing
/// capsule as <c>fps_controller</c> fits it) is posed as each <see cref="HitPose"/> is drawn —
/// standing still and walking, sprinting, crouched still and moving, in the air — with the
/// arms down and raised to aim, and each named bone's position is printed above the body's
/// origin (its feet) and across and along its facing, as the minimum, mean and maximum over
/// one second. A slide and a seat are drawn as the crouch (<c>fps_controller.ReadPose</c>),
/// so the crouch's numbers are theirs.
///
/// One line per bone per pose, <c>[checks] bone ...</c>, and two facts: the standing
/// mannequin's top is the capsule's 2 m, and its head is above its pelvis in every pose.
/// </summary>
public partial class BoneBandChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>The capsule a ground player stands in (Scenes/fps_controller.tscn).</summary>
	private const float StandingHeight = 2f;

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;

	public override void _Ready()
	{
		if (System.Environment.GetEnvironmentVariable("BONE_BAND_CHECK") != "run")
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		GD.Print("[checks] bone band check");
		_run = Run().GetEnumerator();
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = _run.MoveNext();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			GD.Print($"[checks] {_facts - _failures} of {_facts} facts hold");
			SetPhysicsProcess(false);
			GetTree().Quit(_failures);
		}
	}

	private readonly struct Case
	{
		public readonly string Name;
		public readonly BodyPose Pose;
		public readonly float Speed;

		public Case(string name, BodyPose pose, float speed)
		{
			Name = name;
			Pose = pose;
			Speed = speed;
		}
	}

	private static IEnumerable<Case> Cases()
	{
		foreach (bool aiming in new[] { false, true })
		{
			string arms = aiming ? "aim" : "down";
			yield return new Case($"standing-still-{arms}", new BodyPose { Aiming = aiming }, 0f);
			yield return new Case($"standing-walk-{arms}", new BodyPose { Aiming = aiming }, 5f);
			yield return new Case($"standing-sprint-{arms}", new BodyPose { Aiming = aiming, Sprinting = true }, 8f);
			yield return new Case($"crouched-still-{arms}", new BodyPose { Aiming = aiming, Crouched = true }, 0f);
			yield return new Case($"crouched-move-{arms}", new BodyPose { Aiming = aiming, Crouched = true }, 2.5f);
			yield return new Case($"airborne-{arms}", new BodyPose { Aiming = aiming, Airborne = true }, 0f);
		}
	}

	private IEnumerable<bool> Run()
	{
		var source = new BoneBandPoseSource { Name = "BoneBandBody" };
		HumanoidRig rig = HumanoidRig.Instantiate();
		rig.Name = "Body";
		source.AddChild(rig);
		GetTree().Root.AddChild(source);
		rig.Fit(StandingHeight);

		for (int i = 0; i < 10; i++)
		{
			yield return true;
		}

		Skeleton3D skeleton = rig.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
		if (skeleton == null)
		{
			Fact(false, "the mannequin has a skeleton");
			yield break;
		}

		GD.Print($"[checks] bones: {string.Join(' ', Enumerable.Range(0, skeleton.GetBoneCount()).Select(skeleton.GetBoneName))}");

		foreach (Case c in Cases())
		{
			source.Pose = c.Pose;
			source.Speed = c.Speed;
			for (int i = 0; i < Second * 2; i++)
			{
				yield return true;
			}

			int n = skeleton.GetBoneCount();
			var low = new Vector3[n];
			var high = new Vector3[n];
			var sum = new Vector3[n];
			float meshTop = float.NegativeInfinity;
			for (int b = 0; b < n; b++)
			{
				low[b] = Vector3.One * float.PositiveInfinity;
				high[b] = Vector3.One * float.NegativeInfinity;
			}

			for (int frame = 0; frame < Second; frame++)
			{
				yield return true;
				Vector3 origin = source.GlobalPosition;
				for (int b = 0; b < n; b++)
				{
					Vector3 world = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(b).Origin - origin;

					// The body's own frame: up, across its facing (+X is the right when it faces −Z),
					// and along it (in front positive).
					var local = new Vector3(world.X, world.Y, -world.Z);
					low[b] = low[b].Min(local);
					high[b] = high[b].Max(local);
					sum[b] += local;
				}

				foreach (MeshInstance3D mesh in rig.FindChildren("*", nameof(MeshInstance3D), true, false)
					.OfType<MeshInstance3D>())
				{
					Aabb box = mesh.GlobalTransform * mesh.GetAabb();
					meshTop = MathF.Max(meshTop, box.End.Y - origin.Y);
				}
			}

			for (int b = 0; b < n; b++)
			{
				Vector3 mean = sum[b] / Second;
				GD.Print($"[checks] bone {c.Name} {skeleton.GetBoneName(b)}"
					+ $" up {F(low[b].Y)} {F(mean.Y)} {F(high[b].Y)}"
					+ $" across {F(low[b].X)} {F(mean.X)} {F(high[b].X)}"
					+ $" along {F(low[b].Z)} {F(mean.Z)} {F(high[b].Z)}");
			}

			GD.Print($"[checks] bone {c.Name} mesh-top up {F(meshTop)}");

			int head = skeleton.FindBone("Head");
			int pelvis = skeleton.FindBone("pelvis");
			if (head >= 0 && pelvis >= 0)
			{
				Fact(sum[head].Y > sum[pelvis].Y, $"{c.Name}: the head is above the pelvis");
			}

			if (c.Name == "standing-still-down")
			{
				Fact(MathF.Abs(meshTop - StandingHeight) < 0.1f,
					$"standing, the mannequin's top is the capsule's {F(StandingHeight)} m (measured {F(meshTop)})");
			}
		}
	}

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")}: {what}");
	}

	private static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
}

/// <summary>The body the mannequin is posed by: it says the pose, and moves at the speed asked so the legs stride.</summary>
public partial class BoneBandPoseSource : Node3D, IHumanoidPoseSource
{
	public BodyPose Pose;
	public float Speed;

	public BodyPose ReadPose() => Pose;

	public override void _PhysicsProcess(double delta)
	{
		// Forward is −Z, as a body at yaw 0 faces; the body is far from anything, so it never arrives.
		Position += new Vector3(0f, 0f, -Speed * (float)delta);
	}
}
