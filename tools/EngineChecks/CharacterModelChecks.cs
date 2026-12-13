using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Gdpyr.Characters;
using Gdpyr.Core;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The characters a body is drawn as in place of the mannequin (docs/CHARACTER_MODELS.md), run by
/// <c>scripts/character-model-checks.sh</c> on a copy of the tree with this file added as an
/// autoload; not part of the game.
///
/// Clips (§4): each character's run is made onto the mannequin with the first body, before any body
/// runs with it (§5); it loops and runs in place, and the mannequin's soles come down to the ground
/// over it as the character's do over its own.
///
/// Rigs (§2, §3): a body drawn as each character (the cyborg partisan, the cyborg assault), fitted
/// to a unit's 1.8 m capsule, is drawn as the character and not the mannequin, and stands as tall as
/// the capsule with its soles on the ground, facing -Z. In every pose — standing, running with the
/// character's own run, crouched, aiming, in the air, dying — each of its bones points where the
/// mannequin's does; standing, running, crouched and aiming its soles reach the ground and not
/// through it. Its run's stride speed in the rig's clip table, at its legs' length, is the speed the
/// skin under its feet goes back at as it is drawn running (§4.2); and running at its unit's speed,
/// that skin keeps pace with the ground.
///
/// Units: a sniper and a heavy gunner placed by a listen host are drawn as the cyborg partisan and
/// the cyborg assault and run with their runs; a rifleman is still the mannequin.
///
/// Soles are the lowest vertex of a skinned mesh, each vertex where its bones put it
/// (<see cref="CharacterModel.SkinnedBounds"/>). One line per fact, <c>PASS</c> or <c>FAIL</c>, and
/// <c>measured</c> lines; the process exits with the number that failed.
/// </summary>
public partial class CharacterModelChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>A sniper's and a heavy gunner's standing capsule (Units/sniper.tres, Units/heavy_gunner.tres).</summary>
	private const float UnitHeight = 1.8f;

	/// <summary>How far from the ground a sole may be and still stand on it [m].</summary>
	private const float Ground = 0.03f;

	/// <summary>Open floor (the model checks' site).</summary>
	private static readonly Vector3 Site = new(40f, 0.6f, 50f);

	private readonly struct Character
	{
		public readonly string Name;
		public readonly string Scene;
		public readonly BodyClip Run;
		public readonly string Clip;
		public readonly float Length;
		public readonly float Speed;
		public readonly byte Unit;
		public readonly string UnitName;

		public Character(string name, string scene, BodyClip run, string clip, float length, float speed, byte unit,
			string unitName)
		{
			Name = name;
			Scene = scene;
			Run = run;
			Clip = clip;
			Length = length;
			Speed = speed;
			Unit = unit;
			UnitName = unitName;
		}
	}

	/// <summary>Each character, the clip of its own that is a run, how long that is in its file, and its unit and that unit's speed.</summary>
	private static readonly Character[] Characters =
	{
		new("cyborg partisan", HumanoidRig.PartisanScene, BodyClip.Running, "running", 0.633f, 4.5f, UnitCatalog.Sniper,
			"sniper"),
		new("cyborg assault", HumanoidRig.AssaultScene, BodyClip.RifleCharge, "Rifle_Charge", 0.5f, 3.6f,
			UnitCatalog.HeavyGunner, "heavy gunner"),
	};

	/// <summary>The mannequin's own strides, by the names its library gives them.</summary>
	private static readonly (BodyClip Clip, string Name)[] OwnStrides =
	{
		(BodyClip.Walk, "Walk"), (BodyClip.Run, "Jog_Fwd"), (BodyClip.Sprint, "Sprint"), (BodyClip.CrouchWalk, "Crouch_Fwd"),
	};

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;

	public override void _Ready()
	{
		if (System.Environment.GetEnvironmentVariable("CHARACTER_MODEL_CHECK") != "run")
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		GD.Print("[checks] character model check");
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

	private IEnumerable<bool> Run()
	{
		foreach (bool _ in Until(() => Session.InGame && UnitManager.Instance != null, 60 * Second)) yield return true;
		foreach (bool _ in Wait(Second)) yield return true;

		foreach (bool _ in Clips()) yield return true;
		for (int i = 0; i < Characters.Length; i++)
		{
			foreach (bool _ in Rig(Characters[i], Site + new Vector3(-30f, 0f, i * 10f))) yield return true;
		}

		foreach (bool _ in Units()) yield return true;
	}

	// ---- clips -------------------------------------------------------------------------

	private static int Bodies(Node node)
	{
		int count = node is HumanoidRig ? 1 : 0;
		foreach (Node child in node.GetChildren())
		{
			count += Bodies(child);
		}

		return count;
	}

	private IEnumerable<bool> Clips()
	{
		// The first body works out the characters ahead (HumanoidRig.PrepareCharacters): timed against the
		// next, which finds them made.
		int before = Bodies(GetTree().Root);
		var holder = new PoseSource { Name = "ClipBody", Position = Site + new Vector3(-40f, 0f, 0f) };
		GetTree().Root.AddChild(holder);
		var readying = System.Diagnostics.Stopwatch.StartNew();
		HumanoidRig rig = HumanoidRig.Instantiate();
		rig.Name = "Body";
		holder.AddChild(rig);
		double firstMs = readying.Elapsed.TotalMilliseconds;
		var next = new PoseSource { Name = "NextBody", Position = Site + new Vector3(-40f, 0f, 5f) };
		GetTree().Root.AddChild(next);
		readying.Restart();
		HumanoidRig nextRig = HumanoidRig.Instantiate();
		nextRig.Name = "Body";
		next.AddChild(nextRig);
		double nextMs = readying.Elapsed.TotalMilliseconds;
		Measured($"the check's first body readied in {F((float)firstMs, "0")} ms ({before} bodies before it), the next in"
			+ $" {F((float)nextMs, "0")} ms");
		Fact(Characters.All(c => CharacterClips.Library.HasAnimation(c.Clip)),
			"the characters' runs are made with the first body, before any body is drawn as a character or runs with one ("
			+ string.Join(", ", Characters.Select(c => $"{CharacterClips.LibraryName}/{c.Clip}")) + ")");
		next.QueueFree();
		yield return true;

		Skeleton3D skeleton = MannequinSkeleton(rig);
		var player = rig.GetNode<AnimationPlayer>("AnimationPlayer");
		var model = rig.GetNode<Node3D>("Model");
		Transform3D toRig = CharacterModel.Between(rig, skeleton);

		// The stride measure on the mannequin's own strides, beside the speed their root motion goes:
		// printed, as a check on the measure, which a clip that does not slide gives as its root's.
		var feet = new Feet(model, skeleton, CharacterModel.Slots(skeleton, "the mannequin"));
		foreach ((BodyClip clip, string name) in OwnStrides)
		{
			Animation own = player.HasAnimation(name) ? player.GetAnimation(name)
				: player.HasAnimation(name + "_Loop") ? player.GetAnimation(name + "_Loop") : null;
			if (own != null)
			{
				float paced = Stride(own, skeleton, feet, toRig, out float bearing);
				Measured($"the mannequin's {name}: the skin under its feet goes back at {F(paced, "0.000")} m/s while it bears"
					+ $" ({F(bearing * 100f, "0")}% of the time); its root motion goes {F(HumanoidRig.StrideSpeedOf(clip), "0.000")} m/s");
			}
		}

		// The characters' runs, as a body that runs with one plays them.
		foreach (Character c in Characters)
		{
			rig.RunClip = c.Run;
			Fact(rig.RunClip == c.Run && CharacterClips.Library.HasAnimation(c.Clip)
				&& player.HasAnimation($"{CharacterClips.LibraryName}/{c.Clip}"),
				$"the {c.Name}'s {c.Clip} is made onto the mannequin, as {CharacterClips.LibraryName}/{c.Clip}, for {c.Run}");
			if (!CharacterClips.Library.HasAnimation(c.Clip))
			{
				continue;
			}

			Animation made = CharacterClips.Library.GetAnimation(c.Clip);
			Fact(made.LoopMode == Animation.LoopModeEnum.Linear && Mathf.Abs(made.Length - c.Length) < 0.01f,
				$"{c.Clip}: it loops, and is as long as in its file ({F(made.Length, "0.000")} s; {F(c.Length, "0.000")} s)");

			int hips = made.FindTrack($"{model.GetPathTo(skeleton)}:pelvis", Animation.TrackType.Position3D);
			Vector3 first = made.PositionTrackInterpolate(hips, 0.0);
			Vector3 last = made.PositionTrackInterpolate(hips, made.Length);
			float wander = 0f;
			for (int k = 0; k < made.TrackGetKeyCount(hips); k++)
			{
				Vector3 moved = toRig.Basis * (made.TrackGetKeyValue(hips, k).AsVector3() - first);
				wander = Mathf.Max(wander, new Vector2(moved.X, moved.Z).Length());
			}

			Vector3 travel = toRig.Basis * (last - first);
			Fact(new Vector2(travel.X, travel.Z).Length() < 0.001f && wander < 0.25f,
				$"{c.Clip}: in place, its hips end where they start ({F(new Vector2(travel.X, travel.Z).Length() * 1000f, "0.0")} mm),"
				+ $" and never stray more than {F(wander, "0.000")} m from it");

			Measured($"{c.Clip}: its first and last frames differ by up to {F(Seam(made), "0.0")}° at a bone");

			// Grounded: the mannequin's soles come down to the ground over it, as the character's do over its
			// own — read at three times the poses the rig reads them at to bring them there.
			float lowest = LowestSole(made, model, skeleton, SoleSamples);
			float itsOwn = OwnLowest(c);
			Measured($"{c.Clip}: the mannequin's soles come down to {F(lowest, "0.000")} m over it;"
				+ $" the {c.Name}'s to {F(itsOwn, "0.000")} m over its own");
			Fact(Mathf.Abs(lowest) < Ground,
				$"{c.Clip}: the mannequin's soles come down to the ground over it, and not through it ({F(lowest, "0.000")} m at the lowest)");

			float stride = Stride(made, skeleton, feet, toRig, out float madeBearing);
			Measured($"{c.Clip}: on the mannequin, the skin under its feet goes back at {F(stride, "0.000")} m/s while it bears"
				+ $" ({F(madeBearing * 100f, "0")}% of the time), at rate 1");
		}

		holder.QueueFree();
	}

	/// <summary>Poses a stride is read at over its clip, played at rate 1.</summary>
	private const int StrideSamples = 720;

	/// <summary>
	/// How near the lowest any foot comes a foot's lowest vertex is, at most, to bear on the ground [m]:
	/// generous, as a clip's planted foot can rise a few centimetres before it leaves, and the swing that
	/// comes in under it is outvoted (<see cref="NoSlip"/>).
	/// </summary>
	private const float Bearing = 0.03f;

	/// <summary>
	/// The vertices of the meshes under a root skinned to a skeleton that are most weighted to each foot
	/// or its toes, by foot, and where a pose of the skeleton puts them: each where its bones put it, as
	/// it is drawn.
	/// </summary>
	private sealed class Feet
	{
		private readonly List<(Vector3 Vertex, int[] Bones, Transform3D[] Binds, float[] Weights)>[] _sides = { new(), new() };

		public Feet(Node3D root, Skeleton3D skeleton, int[] slots)
		{
			var feet = new[]
			{
				(slots[(int)HumanoidSlot.LeftFoot], slots[(int)HumanoidSlot.LeftToes]),
				(slots[(int)HumanoidSlot.RightFoot], slots[(int)HumanoidSlot.RightToes]),
			};
			foreach (MeshInstance3D instance in MeshesUnder(root))
			{
				if (instance is not { Mesh: { } mesh, Skin: { } skin } || skin.GetBindCount() == 0
					|| instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton) != skeleton)
				{
					continue;
				}

				var bindBones = new int[skin.GetBindCount()];
				for (int i = 0; i < bindBones.Length; i++)
				{
					int bone = skin.GetBindBone(i);
					bindBones[i] = bone >= 0 ? bone : skeleton.FindBone(skin.GetBindName(i));
				}

				for (int s = 0; s < mesh.GetSurfaceCount(); s++)
				{
					Godot.Collections.Array arrays = mesh.SurfaceGetArrays(s);
					Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
					int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
					float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
					int per = vertices.Length > 0 && weights.Length == bones.Length ? bones.Length / vertices.Length : 0;
					for (int v = 0; per > 0 && v < vertices.Length; v++)
					{
						var carriers = new List<(int Bone, Transform3D Bind, float Weight)>();
						for (int k = v * per; k < (v + 1) * per; k++)
						{
							if (weights[k] > 0f && bones[k] < bindBones.Length && bindBones[bones[k]] >= 0)
							{
								carriers.Add((bindBones[bones[k]], skin.GetBindPose(bones[k]), weights[k]));
							}
						}

						if (carriers.Count == 0)
						{
							continue;
						}

						int heaviest = carriers.MaxBy(x => x.Weight).Bone;
						for (int f = 0; f < feet.Length; f++)
						{
							if (heaviest == feet[f].Item1 || heaviest == feet[f].Item2)
							{
								_sides[f].Add((vertices[v], carriers.Select(x => x.Bone).ToArray(),
									carriers.Select(x => x.Bind).ToArray(), carriers.Select(x => x.Weight).ToArray()));
							}
						}
					}
				}
			}
		}

		/// <summary>
		/// Each foot's vertices with the skeleton's bones at <paramref name="globals"/>, each bone's in the
		/// skeleton's space, in the space <paramref name="toSpace"/> takes the skeleton's to.
		/// </summary>
		public Vector3[][] Pose(IReadOnlyList<Transform3D> globals, Transform3D toSpace)
		{
			var posed = new Vector3[_sides.Length][];
			for (int f = 0; f < _sides.Length; f++)
			{
				posed[f] = new Vector3[_sides[f].Count];
				for (int v = 0; v < posed[f].Length; v++)
				{
					(Vector3 vertex, int[] bones, Transform3D[] binds, float[] weights) = _sides[f][v];
					Vector3 at = Vector3.Zero;
					for (int k = 0; k < bones.Length; k++)
					{
						at += (globals[bones[k]] * binds[k] * vertex) * weights[k];
					}

					posed[f][v] = toSpace * at;
				}
			}

			return posed;
		}
	}

	/// <summary>
	/// How fast the skin under the feet goes back while it bears on the ground [m/s], over poses
	/// <paramref name="dt"/> apart (<see cref="Feet.Pose"/>) in a frame that faces -Z, Y up (§4.2): at
	/// each pose, each foot's lowest vertex, if it is within <see cref="Bearing"/> of the lowest any foot
	/// comes over them all, and the speed that vertex — the same one — goes back at to the next pose; the
	/// median of those speeds. Skin bearing on the ground does not slide on it, so it goes back as fast as
	/// the body goes on; no clip holds one speed through a stance, and the median is the speed that leaves
	/// the least sliding in all — on the mannequin's walk and crouched walk it is their root motion's to
	/// within 1% and 6%. The share of a foot's poses it bears in, by <paramref name="share"/>.
	/// </summary>
	private static float NoSlip(List<Vector3[][]> poses, float dt, out float share)
	{
		float ground = float.PositiveInfinity;
		foreach (Vector3[][] pose in poses)
		{
			foreach (Vector3[] foot in pose)
			{
				foreach (Vector3 vertex in foot)
				{
					ground = Mathf.Min(ground, vertex.Y);
				}
			}
		}

		var speeds = new List<float>();
		int steps = 0;
		for (int i = 0; i + 1 < poses.Count; i++)
		{
			for (int f = 0; f < poses[i].Length; f++)
			{
				Vector3[] foot = poses[i][f];
				if (foot.Length == 0)
				{
					continue;
				}

				steps++;
				int lowest = 0;
				for (int v = 1; v < foot.Length; v++)
				{
					if (foot[v].Y < foot[lowest].Y)
					{
						lowest = v;
					}
				}

				if (foot[lowest].Y < ground + Bearing)
				{
					speeds.Add((poses[i + 1][f][lowest].Z - foot[lowest].Z) / dt);
				}
			}
		}

		share = steps > 0 ? (float)speeds.Count / steps : 0f;
		if (speeds.Count == 0)
		{
			return 0f;
		}

		speeds.Sort();
		int middle = speeds.Count / 2;
		return speeds.Count % 2 == 1 ? speeds[middle] : 0.5f * (speeds[middle - 1] + speeds[middle]);
	}

	/// <summary>The speed the skin under the mannequin's feet goes back at over <paramref name="animation"/> at rate 1 (<see cref="NoSlip"/>).</summary>
	private static float Stride(Animation animation, Skeleton3D skeleton, Feet feet, Transform3D toRig, out float share)
	{
		float dt = animation.Length / StrideSamples;
		var clip = new ClipPose(animation, skeleton);
		var poses = new List<Vector3[][]>(StrideSamples + 1);
		for (int i = 0; i <= StrideSamples; i++)
		{
			poses.Add(feet.Pose(clip.At(i * dt), toRig));
		}

		return NoSlip(poses, dt, out share);
	}

	/// <summary>How low the character's soles come over its own clip, in its own scene.</summary>
	private static float OwnLowest(Character c)
	{
		var character = GD.Load<PackedScene>(c.Scene).Instantiate<Node3D>();
		try
		{
			Skeleton3D skeleton = CharacterModel.FindSkeleton(character);
			var player = character.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
			Animation clip = player == null ? null : CharacterClips.FindClip(player, c.Clip);
			return skeleton == null || clip == null ? float.NaN
				: LowestSole(clip, character, skeleton, SoleSamples);
		}
		finally
		{
			character.Free();
		}
	}

	/// <summary>How many poses of a clip its soles are read at.</summary>
	private const int SoleSamples = 96;

	/// <summary>
	/// How low the soles of the meshes under <paramref name="root"/> come over <paramref name="animation"/>
	/// as it poses <paramref name="skeleton"/>, in <paramref name="root"/>'s space: the lowest vertex, at
	/// <paramref name="samples"/> poses evenly over it. NaN for a skeleton with no mesh.
	/// </summary>
	private static float LowestSole(Animation animation, Node3D root, Skeleton3D skeleton, int samples)
	{
		var poses = new ClipPose(animation, skeleton);
		float lowest = float.NaN;
		for (int i = 0; i < samples; i++)
		{
			if (CharacterModel.SkinnedBounds(root, skeleton, poses.At(animation.Length * i / samples)) is { } box
				&& !(box.Position.Y >= lowest))
			{
				lowest = box.Position.Y;
			}
		}

		return lowest;
	}

	/// <summary>
	/// A clip's poses of a skeleton out of the tree, where a skeleton does not pose itself: each bone's
	/// transform in the skeleton's space at a time, a bone the clip has no track for at its rest. The
	/// clip's tracks are matched to bones by name, whatever path they take to the skeleton.
	/// </summary>
	private sealed class ClipPose
	{
		private readonly Animation _animation;
		private readonly Skeleton3D _skeleton;
		private readonly List<(int Track, int Bone, bool Rotation)> _tracks = new();
		private readonly Quaternion[] _rotations;
		private readonly Vector3[] _positions;

		/// <summary>The last pose read: each bone's rotation and position in its parent's space.</summary>
		public Quaternion[] Rotations => _rotations;

		public Vector3[] Positions => _positions;

		public ClipPose(Animation animation, Skeleton3D skeleton)
		{
			_animation = animation;
			_skeleton = skeleton;
			_rotations = new Quaternion[skeleton.GetBoneCount()];
			_positions = new Vector3[skeleton.GetBoneCount()];
			for (int t = 0; t < animation.GetTrackCount(); t++)
			{
				string path = animation.TrackGetPath(t).ToString();
				int bone = skeleton.FindBone(path[(path.LastIndexOf(':') + 1)..]);
				Animation.TrackType type = animation.TrackGetType(t);
				if (bone >= 0 && type is Animation.TrackType.Rotation3D or Animation.TrackType.Position3D)
				{
					_tracks.Add((t, bone, type == Animation.TrackType.Rotation3D));
				}
			}
		}

		/// <summary>Each bone's transform in the skeleton's space at <paramref name="time"/>.</summary>
		public Transform3D[] At(double time)
		{
			for (int b = 0; b < _rotations.Length; b++)
			{
				Transform3D rest = _skeleton.GetBoneRest(b);
				_rotations[b] = rest.Basis.GetRotationQuaternion();
				_positions[b] = rest.Origin;
			}

			foreach ((int track, int bone, bool rotation) in _tracks)
			{
				if (rotation)
				{
					_rotations[bone] = _animation.RotationTrackInterpolate(track, time);
				}
				else
				{
					_positions[bone] = _animation.PositionTrackInterpolate(track, time);
				}
			}

			return CharacterModel.GlobalPoses(_skeleton, _rotations, _positions);
		}
	}

	/// <summary>The most any rotation track turns between the clip's first frame and its last [°].</summary>
	private static float Seam(Animation animation)
	{
		float most = 0f;
		for (int t = 0; t < animation.GetTrackCount(); t++)
		{
			if (animation.TrackGetType(t) != Animation.TrackType.Rotation3D)
			{
				continue;
			}

			Quaternion first = animation.RotationTrackInterpolate(t, 0.0);
			Quaternion last = animation.RotationTrackInterpolate(t, animation.Length);
			most = Mathf.Max(most, Mathf.RadToDeg(first.AngleTo(last)));
		}

		return most;
	}

	// ---- a body drawn as a character ---------------------------------------------------

	private readonly struct Case
	{
		public readonly string Name;
		public readonly BodyPose Pose;
		public readonly float Speed;
		public readonly bool Dies;
		public readonly bool Grounded;

		public Case(string name, BodyPose pose, float speed, bool grounded, bool dies = false)
		{
			Name = name;
			Pose = pose;
			Speed = speed;
			Grounded = grounded;
			Dies = dies;
		}
	}

	private IEnumerable<bool> Rig(Character c, Vector3 at)
	{
		var source = new PoseSource { Name = $"{c.Run}Body", Position = at };
		HumanoidRig rig = HumanoidRig.Instantiate();
		rig.Name = "Body";
		source.AddChild(rig);
		GetTree().Root.AddChild(source);

		var embodying = System.Diagnostics.Stopwatch.StartNew();
		bool embodied = rig.Embody(GD.Load<PackedScene>(c.Scene));
		rig.RunClip = c.Run;
		double firstMs = embodying.Elapsed.TotalMilliseconds;

		// What a body costs, readied and drawn as it, against one left the mannequin.
		var spare = new PoseSource { Name = $"{c.Run}Spare", Position = at + new Vector3(0f, 0f, 5f) };
		GetTree().Root.AddChild(spare);
		embodying.Restart();
		HumanoidRig plain = HumanoidRig.Instantiate();
		spare.AddChild(plain);
		double plainMs = embodying.Elapsed.TotalMilliseconds;
		var another = new PoseSource { Name = $"{c.Run}Another", Position = at + new Vector3(0f, 0f, -5f) };
		GetTree().Root.AddChild(another);
		embodying.Restart();
		HumanoidRig second = HumanoidRig.Instantiate();
		another.AddChild(second);
		second.Embody(GD.Load<PackedScene>(c.Scene));
		second.RunClip = c.Run;
		double secondMs = embodying.Elapsed.TotalMilliseconds;
		Measured($"{c.Name}: the first body drawn as it in {F((float)firstMs, "0.0")} ms, from Embody to RunClip; a body readied and"
			+ $" drawn as it in {F((float)secondMs, "0.0")} ms, one readied as the mannequin in {F((float)plainMs, "0.0")} ms");
		spare.QueueFree();
		another.QueueFree();
		rig.Fit(UnitHeight);
		Fact(embodied && rig.Character != null && rig.Retarget?.Target != null && rig.RunClip == c.Run,
			$"a body is drawn as the {c.Name} ({c.Scene}), and runs with {c.Run}");
		if (!embodied || rig.Retarget?.Target == null)
		{
			source.QueueFree();
			yield break;
		}

		var model = rig.GetNode<Node3D>("Model");
		Skeleton3D mannequin = MannequinSkeleton(rig);
		Skeleton3D drawn = rig.Retarget.Target;
		int[] mannequinSlots = CharacterModel.Slots(mannequin, "the mannequin");
		int[] drawnSlots = CharacterModel.Slots(drawn, c.Name);
		var tree = rig.GetNode<AnimationTree>("AnimationTree");

		List<MeshInstance3D> hidden = MeshesUnder(model);
		List<MeshInstance3D> shown = MeshesUnder(rig.Character);
		Fact(hidden.Count > 0 && hidden.All(m => !m.Visible) && shown.Count > 0 && shown.All(m => m.IsVisibleInTree()),
			$"the mannequin's {hidden.Count} meshes are hidden and the {c.Name}'s {shown.Count} drawn");

		// As it stands: in its own space, then where the rig puts it.
		Aabb stance = CharacterModel.Stance(c.Scene, rig.Character, drawn, drawnSlots, mannequin, mannequinSlots,
			CharacterModel.Between(model, mannequin)).GetValueOrDefault();
		Aabb atRest = CharacterModel.SkinnedBounds(rig.Character, drawn, CharacterModel.GlobalRests(drawn)).GetValueOrDefault();
		Measured($"{c.Name}, in its own scene: at its rest from {F(atRest.Position.Y, "0.000")} to {F(atRest.End.Y, "0.000")} m;"
			+ $" standing as a body stands it from {F(stance.Position.Y, "0.000")} to {F(stance.End.Y, "0.000")} m");
		Aabb standing = rig.Character.GlobalTransform * stance;
		float top = standing.End.Y - at.Y;
		float bottom = standing.Position.Y - at.Y;
		Fact(Mathf.Abs(top - UnitHeight) < 0.01f && Mathf.Abs(bottom) < 0.01f,
			$"{c.Name}: standing as a body stands it, it is {F(top - bottom, "0.000")} m tall, the capsule's {F(UnitHeight)} m,"
			+ $" its soles at {F(bottom, "0.000")} m");
		Measured($"{c.Name}: legs {F(rig.StrideRatio, "0.000")} of the mannequin's, hip to ankle");

		// What each rig is put on the ground by, and what that costs: worked out afresh, not from the rig's cache.
		var watch = System.Diagnostics.Stopwatch.StartNew();
		PoseRetarget.Contact[] underContacts = CharacterModel.Contacts(null, model, mannequin, mannequinSlots,
			CharacterModel.GlobalRests(mannequin));
		double underMs = watch.Elapsed.TotalMilliseconds;
		watch.Restart();
		PoseRetarget.Contact[] drawnContacts = CharacterModel.Contacts(null, rig.Character, drawn, drawnSlots,
			CharacterModel.GlobalRests(drawn));
		double drawnMs = watch.Elapsed.TotalMilliseconds;
		var timed = new PoseRetarget(CharacterModel.Describe(mannequin, CharacterModel.Between(rig, mannequin)), mannequinSlots,
			CharacterModel.Describe(drawn, CharacterModel.Between(rig, drawn)), drawnSlots);
		var restRotations = new Quaternion[mannequin.GetBoneCount()];
		for (int b = 0; b < restRotations.Length; b++)
		{
			restRotations[b] = mannequin.GetBoneRest(b).Basis.GetRotationQuaternion();
		}

		var posedRotations = new Quaternion[drawn.GetBoneCount()];
		Vector3 hipsRest = mannequin.GetBoneRest(timed.SourceHips).Origin;
		const int transfers = 2000;
		double PerTransfer()
		{
			watch.Restart();
			for (int i = 0; i < transfers; i++)
			{
				timed.Transfer(restRotations, hipsRest, posedRotations);
			}

			return watch.Elapsed.TotalMilliseconds * 1000.0 / transfers;
		}

		double bare = PerTransfer();
		timed.StandOn(underContacts, drawnContacts);
		double stood = PerTransfer();
		Measured($"{c.Name}: {drawnContacts.Length} contacts on {drawnContacts.Select(k => k.Bone).Distinct().Count()} bones,"
			+ $" worked out in {F((float)drawnMs, "0")} ms; the mannequin's {underContacts.Length} on"
			+ $" {underContacts.Select(k => k.Bone).Distinct().Count()}, in {F((float)underMs, "0")} ms; a pose transferred in"
			+ $" {F((float)bare, "0.0")} µs, {F((float)stood, "0.0")} µs put on the ground by them");

		// Its run as it is drawn running it at rate 1: posed from the mannequin's as the rig poses it.
		if (CharacterClips.Library.HasAnimation(c.Clip))
		{
			Animation made = CharacterClips.Library.GetAnimation(c.Clip);
			var drawnFeet = new Feet(rig.Character, drawn, drawnSlots);
			var mannequinFeet = new Feet(model, mannequin, mannequinSlots);
			float dt = made.Length / StrideSamples;
			var clip = new ClipPose(made, mannequin);
			var drawnSteps = new List<Vector3[][]>(StrideSamples + 1);
			var mannequinSteps = new List<Vector3[][]>(StrideSamples + 1);
			var positions = new Vector3[drawn.GetBoneCount()];
			Transform3D drawnToRig = CharacterModel.Between(rig, drawn);
			Transform3D mannequinToRig = CharacterModel.Between(rig, mannequin);
			for (int i = 0; i <= StrideSamples; i++)
			{
				mannequinSteps.Add(mannequinFeet.Pose(clip.At(i * dt), mannequinToRig));
				Vector3 hips = timed.Transfer(clip.Rotations, clip.Positions[timed.SourceHips], posedRotations, default,
					clip.Positions);
				for (int b = 0; b < positions.Length; b++)
				{
					positions[b] = drawn.GetBoneRest(b).Origin;
				}

				positions[timed.TargetHips] = hips;
				drawnSteps.Add(drawnFeet.Pose(CharacterModel.GlobalPoses(drawn, posedRotations, positions), drawnToRig));
			}

			float drawnStride = NoSlip(drawnSteps, dt, out float drawnBearing);
			float mannequinStride = NoSlip(mannequinSteps, dt, out _);
			float table = HumanoidRig.StrideSpeedOf(c.Run);
			Measured($"{c.Name} running {c.Clip} at rate 1: the skin under its feet goes back at {F(drawnStride, "0.000")} m/s"
				+ $" while it bears ({F(drawnBearing * 100f, "0")}% of the time), the mannequin's under it at {F(mannequinStride, "0.000")} m/s;"
				+ $" its legs {F(rig.StrideRatio, "0.000")} of the mannequin's, so {F(drawnStride / rig.StrideRatio, "0.000")} m/s at the mannequin's");
			Fact(Mathf.Abs((table * rig.StrideRatio / drawnStride) - 1f) < 0.03f,
				$"{c.Name}: the stride speed the table gives {c.Run}, {F(table, "0.000")} m/s, at its legs' length is the speed the skin"
				+ $" under its feet goes back at as it is drawn, within 3% ({F(table * rig.StrideRatio, "0.000")} against {F(drawnStride, "0.000")} m/s)");
		}

		var probe = new Probe(source, model, mannequin, mannequinSlots, rig.Character, drawn, drawnSlots,
			CharacterModel.Contacts(HumanoidRig.ScenePath, model, mannequin, mannequinSlots, CharacterModel.GlobalRests(mannequin)),
			CharacterModel.Contacts(c.Scene, rig.Character, drawn, drawnSlots, CharacterModel.GlobalRests(drawn)));
		mannequin.SkeletonUpdated += probe.Sample;
		var cases = new[]
		{
			new Case("standing", default, 0f, grounded: true),
			new Case("running", default, c.Speed, grounded: true),
			new Case("crouched", new BodyPose { Crouched = true }, 0f, grounded: true),
			new Case("crouched-moving", new BodyPose { Crouched = true }, 1f, grounded: true),
			new Case("aiming", new BodyPose { Aiming = true }, 0f, grounded: true),
			new Case("aiming-running", new BodyPose { Aiming = true }, c.Speed, grounded: true),
			new Case("airborne", new BodyPose { Airborne = true }, 0f, grounded: false),
			new Case("dying", default, 0f, grounded: false, dies: true),
		};

		foreach (Case pose in cases)
		{
			source.Pose = pose.Pose;
			source.Speed = pose.Speed;
			if (pose.Dies)
			{
				rig.Die();
			}

			foreach (bool _ in Wait(Second * 3 / 2)) yield return true;
			probe.Begin();
			string legs = string.Empty;
			float rate = 0f;
			for (int i = 0; i < 2 * Second; i++)
			{
				yield return true;
				legs = tree.Get(HumanoidBlendTree.LegsState).AsString();
				rate = tree.Get(HumanoidBlendTree.Speed(c.Run)).AsSingle();
			}

			probe.End();
			Measured($"{c.Name} {pose.Name}: {probe.Frames} frames, legs {legs}; bones off the mannequin's by up to"
				+ $" {F(probe.WorstDegrees, "0.00")}° ({probe.WorstSlot}); soles {F(probe.LowestSole, "0.000")}–{F(probe.HighestSole, "0.000")} m,"
				+ $" the mannequin's {F(probe.MannequinLowestSole, "0.000")}–{F(probe.MannequinHighestSole, "0.000")} m;"
				+ $" top {F(probe.Top, "0.000")} m, the mannequin's {F(probe.MannequinTop, "0.000")} m;"
				+ $" its soles over its lowest contact by {F(probe.DrawnGap.Low, "0.000")}–{F(probe.DrawnGap.High, "0.000")} m,"
				+ $" the mannequin's by {F(probe.MannequinGap.Low, "0.000")}–{F(probe.MannequinGap.High, "0.000")} m");
			Fact(probe.Frames > Second && probe.WorstDegrees < 1f,
				$"{c.Name} {pose.Name}: each bone points as the mannequin's does, to within {F(probe.WorstDegrees, "0.00")}°");
			if (pose.Grounded)
			{
				Fact(probe.Soled > 0 && Mathf.Abs(probe.LowestSole) < Ground,
					$"{c.Name} {pose.Name}: its soles reach the ground and not through it ({F(probe.LowestSole, "0.000")} m at the lowest)");
			}

			switch (pose.Name)
			{
				case "standing":
					Fact(probe.RightOfLeft > 0.1f && probe.ToesAhead > 0.05f && probe.HeadAboveHips > 0.4f,
						$"{c.Name} standing: faces -Z, its right hip {F(probe.RightOfLeft, "0.000")} m to +X of its left,"
						+ $" its toes {F(probe.ToesAhead, "0.000")} m ahead of its ankles, its head {F(probe.HeadAboveHips, "0.000")} m over its hips");
					Fact(probe.HighestSole < Ground,
						$"{c.Name} standing: it stays on the ground ({F(probe.HighestSole, "0.000")} m at the highest)");
					break;
				case "running":
					Measured($"{c.Name} running at {F(c.Speed)} m/s: {c.Run} plays at {F(rate, "0.000")}; the skin under its feet goes"
						+ $" back at {F(probe.Stride, "0.000")} m/s while it bears ({F(probe.Bearing * 100f, "0")}% of the time);"
						+ $" the mannequin's under it at {F(probe.MannequinStride, "0.000")} m/s");
					Fact(legs == HumanoidBlendTree.LegsInput(c.Run),
						$"{c.Name} running at {F(c.Speed)} m/s: the legs show {c.Run} ({legs})");
					Fact(Mathf.Abs((probe.Stride / c.Speed) - 1f) < 0.05f,
						$"{c.Name} running at {F(c.Speed)} m/s: the skin under its feet goes back as fast as it goes, within 5%,"
						+ $" so does not slide ({F(probe.Stride, "0.000")} m/s)");
					break;
				case "aiming-running":
					Fact(legs == HumanoidBlendTree.LegsInput(c.Run),
						$"{c.Name} aiming as it runs: the legs still show {c.Run} ({legs})");
					break;
			}
		}

		mannequin.SkeletonUpdated -= probe.Sample;
		source.QueueFree();
		yield return true;
	}

	/// <summary>
	/// What the mannequin's skeleton and the character's are posed as, read each time the mannequin's
	/// is updated: after its modifiers ran, the retarget among them, and before its pose is put back to
	/// the tree's — the one moment both are what is drawn.
	/// </summary>
	private sealed class Probe
	{
		/// <summary>Skinning both meshes every frame is slow: their soles are read every few.</summary>
		private const int SoleEvery = 3;

		private readonly Node3D _body;
		private readonly Node3D _model;
		private readonly Skeleton3D _mannequin;
		private readonly int[] _mannequinSlots;
		private readonly Node3D _character;
		private readonly Skeleton3D _drawn;
		private readonly int[] _drawnSlots;
		private bool _on;
		private readonly Feet _drawnFeet;
		private readonly Feet _mannequinFeet;
		private readonly List<Vector3[][]> _drawnSteps = new();
		private readonly List<Vector3[][]> _mannequinSteps = new();
		private readonly PoseRetarget.Contact[] _mannequinContacts;
		private readonly PoseRetarget.Contact[] _drawnContacts;

		public int Frames;
		public (float Low, float High) DrawnGap;
		public (float Low, float High) MannequinGap;
		public int Soled;
		public float WorstDegrees;
		public string WorstSlot = "-";
		public float LowestSole;
		public float HighestSole;
		public float Top;
		public float MannequinLowestSole;
		public float MannequinHighestSole;
		public float MannequinTop;
		public float RightOfLeft;
		public float ToesAhead;
		public float HeadAboveHips;
		public float Stride;
		public float Bearing;
		public float MannequinStride;

		public Probe(Node3D body, Node3D model, Skeleton3D mannequin, int[] mannequinSlots, Node3D character, Skeleton3D drawn,
			int[] drawnSlots, PoseRetarget.Contact[] mannequinContacts, PoseRetarget.Contact[] drawnContacts)
		{
			_mannequinContacts = mannequinContacts;
			_drawnContacts = drawnContacts;
			_drawnFeet = new Feet(character, drawn, drawnSlots);
			_mannequinFeet = new Feet(model, mannequin, mannequinSlots);
			_body = body;
			_model = model;
			_mannequin = mannequin;
			_mannequinSlots = mannequinSlots;
			_character = character;
			_drawn = drawn;
			_drawnSlots = drawnSlots;
		}

		public void Begin()
		{
			_on = true;
			Frames = 0;
			Soled = 0;
			WorstDegrees = 0f;
			WorstSlot = "-";
			LowestSole = MannequinLowestSole = float.PositiveInfinity;
			HighestSole = MannequinHighestSole = Top = MannequinTop = float.NegativeInfinity;
			DrawnGap = MannequinGap = (float.PositiveInfinity, float.NegativeInfinity);
			_drawnSteps.Clear();
			_mannequinSteps.Clear();
		}

		public void End()
		{
			_on = false;
			Stride = NoSlip(_drawnSteps, SimConfig.TickDelta, out Bearing);
			MannequinStride = NoSlip(_mannequinSteps, SimConfig.TickDelta, out _);
		}

		/// <summary>The height in the world of the lowest of <paramref name="contacts"/>, each where its bones put it as posed now.</summary>
		private static float LowestContact(Skeleton3D skeleton, PoseRetarget.Contact[] contacts)
		{
			float lowest = float.PositiveInfinity;
			Transform3D[] globals = CharacterModel.GlobalPoses(skeleton);
			foreach (PoseRetarget.Contact contact in contacts)
			{
				lowest = Mathf.Min(lowest, (skeleton.GlobalTransform * contact.At(globals)).Y);
			}

			return lowest;
		}

		public void Sample()
		{
			if (!_on)
			{
				return;
			}

			Frames++;
			Vector3 origin = _body.GlobalPosition;
			Vector3 M(int slot) => _mannequin.GlobalTransform * _mannequin.GetBoneGlobalPose(_mannequinSlots[slot]).Origin;
			Vector3 D(int slot) => _drawn.GlobalTransform * _drawn.GetBoneGlobalPose(_drawnSlots[slot]).Origin;

			for (int s = 0; s < HumanoidBones.SlotCount; s++)
			{
				if (HumanoidBones.Tip((HumanoidSlot)s) is not { } tip)
				{
					continue;
				}

				float degrees = Mathf.RadToDeg((M((int)tip) - M(s)).AngleTo(D((int)tip) - D(s)));
				if (degrees > WorstDegrees)
				{
					WorstDegrees = degrees;
					WorstSlot = ((HumanoidSlot)s).ToString();
				}
			}

			if (Frames % SoleEvery == 0
				&& CharacterModel.SkinnedBounds(_character, _drawn, CharacterModel.GlobalPoses(_drawn)) is { } drawnBox
				&& CharacterModel.SkinnedBounds(_model, _mannequin, CharacterModel.GlobalPoses(_mannequin)) is { } mannequinBox)
			{
				Soled++;
				Aabb d = _character.GlobalTransform * drawnBox;
				Aabb m = _model.GlobalTransform * mannequinBox;
				LowestSole = Mathf.Min(LowestSole, d.Position.Y - origin.Y);
				HighestSole = Mathf.Max(HighestSole, d.Position.Y - origin.Y);
				Top = Mathf.Max(Top, d.End.Y - origin.Y);
				MannequinLowestSole = Mathf.Min(MannequinLowestSole, m.Position.Y - origin.Y);
				MannequinHighestSole = Mathf.Max(MannequinHighestSole, m.Position.Y - origin.Y);
				MannequinTop = Mathf.Max(MannequinTop, m.End.Y - origin.Y);
				float drawnGap = d.Position.Y - LowestContact(_drawn, _drawnContacts);
				float mannequinGap = m.Position.Y - LowestContact(_mannequin, _mannequinContacts);
				DrawnGap = (Mathf.Min(DrawnGap.Low, drawnGap), Mathf.Max(DrawnGap.High, drawnGap));
				MannequinGap = (Mathf.Min(MannequinGap.Low, mannequinGap), Mathf.Max(MannequinGap.High, mannequinGap));
			}

			// The feet's skin, every frame, in a frame that goes with the body.
			var unmove = new Transform3D(Basis.Identity, -origin);
			_drawnSteps.Add(_drawnFeet.Pose(CharacterModel.GlobalPoses(_drawn), unmove * _drawn.GlobalTransform));
			_mannequinSteps.Add(_mannequinFeet.Pose(CharacterModel.GlobalPoses(_mannequin), unmove * _mannequin.GlobalTransform));

			RightOfLeft = D((int)HumanoidSlot.RightUpperLeg).X - D((int)HumanoidSlot.LeftUpperLeg).X;
			ToesAhead = Mathf.Min(D((int)HumanoidSlot.LeftFoot).Z - D((int)HumanoidSlot.LeftToes).Z,
				D((int)HumanoidSlot.RightFoot).Z - D((int)HumanoidSlot.RightToes).Z);
			HeadAboveHips = D((int)HumanoidSlot.Head).Y - D((int)HumanoidSlot.Hips).Y;
		}
	}

	// ---- units ---------------------------------------------------------------------------

	private IEnumerable<bool> Units()
	{
		UnitManager units = UnitManager.Instance;
		var placed = new List<(Character Kind, Unit Unit)>();
		for (int i = 0; i < Characters.Length; i++)
		{
			ushort id = units.ServerPlaceUnit(Characters[i].Unit, Site + new Vector3(i * 6f, 0f, 0f), Team.Strategist, OrderKind.None);
			units.ServerSetPlacedAutonomy(id, MicroAutonomy.Off);
			placed.Add((Characters[i], units.Find(id)));
		}

		ushort riflemanId = units.ServerPlaceUnit(UnitCatalog.Infantry, Site + new Vector3(Characters.Length * 6f, 0f, 0f),
			Team.Strategist, OrderKind.None);
		units.ServerSetPlacedAutonomy(riflemanId, MicroAutonomy.Off);
		Unit rifleman = units.Find(riflemanId);
		foreach (bool _ in Wait(Second)) yield return true;

		foreach ((Character c, Unit unit) in placed)
		{
			HumanoidRig body = unit?.Humanoid;
			Fact(body?.Character is { } drawn && drawn.SceneFilePath == c.Scene && body.RunClip == c.Run
				&& MeshesUnder(body.GetNode("Model")).All(m => !m.Visible),
				$"a placed {c.UnitName} is drawn as the {c.Name} ({body?.Character?.SceneFilePath ?? "the mannequin"}),"
				+ $" runs with {body?.RunClip}, and its mannequin is hidden");
		}

		Fact(rifleman?.Humanoid is { Character: null, RunClip: BodyClip.Run } riflemanBody
			&& MeshesUnder(riflemanBody.GetNode("Model")).Any(m => m.Visible),
			"a placed rifleman is still drawn as the mannequin, and runs with Run");

		// Sent off, at their own speeds, the legs show their runs.
		var shows = new Dictionary<Unit, int>();
		var running = new Dictionary<Unit, int>();
		foreach ((Character _, Unit unit) in placed)
		{
			if (unit != null)
			{
				Vector3 to = unit.GlobalPosition + new Vector3(0f, 0f, -25f);
				unit.Order = new UnitOrder { Kind = OrderKind.Move, Target = to, Anchor = to, TargetOwnerId = OwnerId.None };
				shows[unit] = 0;
				running[unit] = 0;
			}
		}

		for (int i = 0; i < 4 * Second; i++)
		{
			yield return true;
			foreach ((Character c, Unit unit) in placed)
			{
				if (unit?.Humanoid == null || new Vector2(unit.Velocity.X, unit.Velocity.Z).Length() < BodyAnimator.RunSpeed + 0.3f)
				{
					continue;
				}

				running[unit]++;
				if (unit.Humanoid.GetNode<AnimationTree>("AnimationTree").Get(HumanoidBlendTree.LegsState).AsString()
					== HumanoidBlendTree.LegsInput(c.Run))
				{
					shows[unit]++;
				}
			}
		}

		foreach ((Character c, Unit unit) in placed)
		{
			if (unit != null)
			{
				Fact(running[unit] > Second && shows[unit] >= running[unit] - (Second / 4),
					$"a {c.UnitName} sent off at {F(c.Speed)} m/s shows {c.Run} ({shows[unit]} of {running[unit]} ticks at a run)");
			}
		}

		units.ClearUnits();
	}

	// ---- plumbing ----------------------------------------------------------------------

	private static Skeleton3D MannequinSkeleton(HumanoidRig rig) => CharacterModel.FindSkeleton(rig.GetNode("Model"));

	private static List<MeshInstance3D> MeshesUnder(Node node) =>
		node.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>().Where(m => m.Mesh != null).ToList();

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")}: {what}");
	}

	private static void Measured(string what) => GD.Print($"[checks] measured: {what}");

	private static string F(float v, string format = "0.00") => v.ToString(format, CultureInfo.InvariantCulture);

	private static IEnumerable<bool> Wait(int ticks)
	{
		for (int i = 0; i < ticks; i++)
		{
			yield return true;
		}
	}

	private static IEnumerable<bool> Until(Func<bool> condition, int maxTicks)
	{
		for (int n = 0; !condition() && n < maxTicks; n++)
		{
			yield return true;
		}
	}
}

/// <summary>The body a rig is posed by: it says the pose, and moves at the speed asked so the legs stride.</summary>
public partial class PoseSource : Node3D, IHumanoidPoseSource
{
	public BodyPose Pose;
	public float Speed;

	public BodyPose ReadPose() => Pose;

	public override void _PhysicsProcess(double delta)
	{
		// Forward is -Z, as a body at yaw 0 faces; nothing is in the way of a node that is not a body.
		Position += new Vector3(0f, 0f, -Speed * (float)delta);
	}
}
