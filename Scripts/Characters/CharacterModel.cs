using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Characters;

/// <summary>
/// A rigged humanoid scene a body is drawn as in place of the mannequin (docs/CHARACTER_MODELS.md):
/// its skeleton, how tall it stands, where it stands in the rig, and its skeleton as
/// <see cref="PoseRetarget"/> reads it.
/// </summary>
public static class CharacterModel
{
	/// <summary>The first skeleton under <paramref name="node"/>, or null.</summary>
	public static Skeleton3D FindSkeleton(Node node)
	{
		if (node is Skeleton3D own)
		{
			return own;
		}

		foreach (Node found in node.FindChildren("*", nameof(Skeleton3D), true, false))
		{
			if (found is Skeleton3D skeleton)
			{
				return skeleton;
			}
		}

		return null;
	}

	public static string[] BoneNames(Skeleton3D skeleton)
	{
		var names = new string[skeleton.GetBoneCount()];
		for (int b = 0; b < names.Length; b++)
		{
			names[b] = skeleton.GetBoneName(b);
		}

		return names;
	}

	/// <summary><paramref name="skeleton"/> at rest, standing at <paramref name="placement"/> in the shared frame.</summary>
	public static SkeletonRest Describe(Skeleton3D skeleton, Transform3D placement)
	{
		int count = skeleton.GetBoneCount();
		var parents = new int[count];
		var rests = new Transform3D[count];
		for (int b = 0; b < count; b++)
		{
			parents[b] = skeleton.GetBoneParent(b);
			rests[b] = skeleton.GetBoneRest(b);
		}

		return new SkeletonRest(parents, rests, placement);
	}

	/// <summary><paramref name="node"/>'s transform in <paramref name="ancestor"/>'s space, from the local ones; works out of the tree.</summary>
	public static Transform3D Between(Node3D ancestor, Node3D node)
	{
		Transform3D t = Transform3D.Identity;
		for (Node at = node; at != null && at != ancestor; at = at.GetParent())
		{
			if (at is Node3D n)
			{
				t = n.Transform * t;
			}
		}

		return t;
	}

	/// <summary>
	/// What the meshes under <paramref name="root"/> cover, in its space, with <paramref name="skeleton"/>'s
	/// bones at <paramref name="poses"/> (each bone's transform in the skeleton's space); null with none.
	/// A mesh skinned to the skeleton is each vertex where its bones put it — not its node's transform
	/// of its bounds, which an FBX's binds undo, and which a turned bind would make a box bigger than
	/// the mesh — and any other mesh is its bounds where its node puts them.
	/// </summary>
	public static Aabb? SkinnedBounds(Node3D root, Skeleton3D skeleton, IReadOnlyList<Transform3D> poses)
	{
		Aabb? bounds = null;
		void Add(Aabb box) => bounds = bounds is { } soFar ? soFar.Merge(box) : box;

		Transform3D toRoot = Between(root, skeleton);
		foreach (Node node in root.FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			if (node is not MeshInstance3D { Mesh: { } mesh } instance)
			{
				continue;
			}

			if (instance.Skin is not { } skin || skin.GetBindCount() == 0
				|| instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton) != skeleton)
			{
				Add(Between(root, instance) * mesh.GetAabb());
				continue;
			}

			var binds = new Transform3D[skin.GetBindCount()];
			for (int i = 0; i < binds.Length; i++)
			{
				int bone = skin.GetBindBone(i);
				if (bone < 0)
				{
					bone = skeleton.FindBone(skin.GetBindName(i));
				}

				binds[i] = toRoot * (bone >= 0 ? poses[bone] : Transform3D.Identity) * skin.GetBindPose(i);
			}

			for (int s = 0; s < mesh.GetSurfaceCount(); s++)
			{
				Godot.Collections.Array arrays = mesh.SurfaceGetArrays(s);
				Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
				int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
				float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
				int per = vertices.Length > 0 && weights.Length == bones.Length ? bones.Length / vertices.Length : 0;
				if (per == 0)
				{
					Add(Between(root, instance) * mesh.GetAabb());
					continue;
				}

				Vector3 low = Vector3.One * float.PositiveInfinity;
				Vector3 high = Vector3.One * float.NegativeInfinity;
				for (int v = 0; v < vertices.Length; v++)
				{
					Vector3 at = Vector3.Zero;
					for (int k = v * per; k < (v + 1) * per; k++)
					{
						if (weights[k] > 0f && bones[k] < binds.Length)
						{
							at += (binds[bones[k]] * vertices[v]) * weights[k];
						}
					}

					low = low.Min(at);
					high = high.Max(at);
				}

				if (vertices.Length > 0)
				{
					Add(new Aabb(low, high - low));
				}
			}
		}

		return bounds;
	}

	/// <summary>Each bone's transform in <paramref name="skeleton"/>'s space, from each one's local rotation and position, at its rest's scale.</summary>
	public static Transform3D[] GlobalPoses(Skeleton3D skeleton, IReadOnlyList<Quaternion> rotations, IReadOnlyList<Vector3> positions)
	{
		int count = skeleton.GetBoneCount();
		var parents = new int[count];
		for (int b = 0; b < count; b++)
		{
			parents[b] = skeleton.GetBoneParent(b);
		}

		var global = new Transform3D[count];
		foreach (int bone in SkeletonRest.ParentFirst(parents))
		{
			var local = new Transform3D(new Basis(rotations[bone]) * Basis.FromScale(skeleton.GetBoneRest(bone).Basis.Scale),
				positions[bone]);
			global[bone] = parents[bone] < 0 ? local : global[parents[bone]] * local;
		}

		return global;
	}

	/// <summary>Each bone's transform in <paramref name="skeleton"/>'s space at rest.</summary>
	public static Transform3D[] GlobalRests(Skeleton3D skeleton)
	{
		var global = new Transform3D[skeleton.GetBoneCount()];
		for (int b = 0; b < global.Length; b++)
		{
			global[b] = skeleton.GetBoneGlobalRest(b);
		}

		return global;
	}

	/// <summary>Each bone's transform in <paramref name="skeleton"/>'s space as it is posed now.</summary>
	public static Transform3D[] GlobalPoses(Skeleton3D skeleton)
	{
		var global = new Transform3D[skeleton.GetBoneCount()];
		for (int b = 0; b < global.Length; b++)
		{
			global[b] = skeleton.GetBoneGlobalPose(b);
		}

		return global;
	}

	private static readonly Dictionary<string, PoseRetarget.Contact[]> BodyContacts = new();

	/// <summary>How near the furthest a vertex is, in a direction, to be part of a flat patch facing it [m].</summary>
	private const float Flat = 0.002f;

	/// <summary>How near two contacts are, at most, to be kept as one [m].</summary>
	private const float SameContact = 0.001f;

	/// <summary>
	/// The directions a bone's contacts are its furthest vertices in: the 146 points of the octahedron's
	/// lattice <c>|x| + |y| + |z| = 6</c>, on the unit sphere. No direction is further than 12.7° from one
	/// of them, and down, up and the four level ones are among them.
	/// </summary>
	private static readonly Vector3[] Directions = Lattice(6);

	private static Vector3[] Lattice(int n)
	{
		var directions = new List<Vector3>();
		for (int x = -n; x <= n; x++)
		{
			for (int y = -n; y <= n; y++)
			{
				int z = n - Mathf.Abs(x) - Mathf.Abs(y);
				if (z < 0)
				{
					continue;
				}

				directions.Add(new Vector3(x, y, z).Normalized());
				if (z > 0)
				{
					directions.Add(new Vector3(x, y, -z).Normalized());
				}
			}
		}

		return directions.ToArray();
	}

	/// <summary>
	/// The points <paramref name="skeleton"/>'s body comes down on the ground by (docs/CHARACTER_MODELS.md
	/// §3.1): vertices of the meshes under <paramref name="root"/> skinned to it, with its bones at
	/// <paramref name="poses"/>, each carried as skinning carries it — by its bones and their weights —
	/// but for a bone that is neither a slot's nor an ancestor of one, a finger or a twist, whose share
	/// goes to its nearest ancestor that is. Of the vertices most weighted to each bone, the contacts are
	/// those furthest out in each of <see cref="Directions"/>, and, where several are within 2 mm of
	/// furthest — a flat sole, set down — the ends of those too, so that a flat patch's corners are among
	/// them and not only one of its vertices. However a bone is turned, its lowest vertex is then within a
	/// few millimetres of its lowest contact: under a sole as it rolls, a shoulder or a hip lying down.
	/// None for a skeleton no mesh is skinned to. Worked out once per <paramref name="key"/>.
	/// </summary>
	public static PoseRetarget.Contact[] Contacts(string key, Node3D root, Skeleton3D skeleton, int[] slots,
		IReadOnlyList<Transform3D> poses)
	{
		if (key != null && BodyContacts.TryGetValue(key, out PoseRetarget.Contact[] known))
		{
			return known;
		}

		int count = skeleton.GetBoneCount();
		var keptAs = new int[count];
		var kept = new bool[count];
		foreach (int slot in slots)
		{
			for (int b = slot; b >= 0 && !kept[b]; b = skeleton.GetBoneParent(b))
			{
				kept[b] = true;
			}
		}

		var unpose = new Transform3D[count];
		for (int b = 0; b < count; b++)
		{
			int to = b;
			while (to >= 0 && !kept[to])
			{
				to = skeleton.GetBoneParent(to);
			}

			keptAs[b] = to;
			unpose[b] = poses[b].AffineInverse();
		}

		// By the bone it is most weighted to: each vertex in the root's space, where up and level are, in
		// the skeleton's, and its bones and weights.
		var clouds = new SortedDictionary<int, List<(Vector3 Up, Vector3 Own, int[] Bones, float[] Weights)>>();
		Transform3D toRoot = Between(root, skeleton);
		var bonesOf = new List<int>();
		var weightsOf = new List<float>();
		foreach (Node node in root.FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			if (node is not MeshInstance3D { Mesh: { } mesh, Skin: { } skin } instance || skin.GetBindCount() == 0
				|| instance.GetNodeOrNull<Skeleton3D>(instance.Skeleton) != skeleton)
			{
				continue;
			}

			var bindBones = new int[skin.GetBindCount()];
			var binds = new Transform3D[bindBones.Length];
			for (int i = 0; i < binds.Length; i++)
			{
				int bone = skin.GetBindBone(i);
				bindBones[i] = bone >= 0 ? bone : skeleton.FindBone(skin.GetBindName(i));
				binds[i] = (bindBones[i] >= 0 ? poses[bindBones[i]] : Transform3D.Identity) * skin.GetBindPose(i);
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
					Vector3 own = Vector3.Zero;
					bonesOf.Clear();
					weightsOf.Clear();
					for (int k = v * per; k < (v + 1) * per; k++)
					{
						if (weights[k] <= 0f || bones[k] >= binds.Length || bindBones[bones[k]] < 0)
						{
							continue;
						}

						own += (binds[bones[k]] * vertices[v]) * weights[k];
						int carrier = keptAs[bindBones[bones[k]]];
						if (carrier < 0)
						{
							continue;
						}

						int already = bonesOf.IndexOf(carrier);
						if (already >= 0)
						{
							weightsOf[already] += weights[k];
						}
						else
						{
							bonesOf.Add(carrier);
							weightsOf.Add(weights[k]);
						}
					}

					if (bonesOf.Count == 0)
					{
						continue;
					}

					int heaviest = bonesOf[weightsOf.IndexOf(weightsOf.Max())];
					if (!clouds.TryGetValue(heaviest, out List<(Vector3 Up, Vector3 Own, int[] Bones, float[] Weights)> cloud))
					{
						clouds[heaviest] = cloud = new List<(Vector3 Up, Vector3 Own, int[] Bones, float[] Weights)>();
					}

					cloud.Add((toRoot * own, own, bonesOf.ToArray(), weightsOf.ToArray()));
				}
			}
		}

		var contacts = new List<PoseRetarget.Contact>();
		var chosen = new List<Vector3>();
		var flat = new List<int>();
		var ends = new Vector3[8];
		foreach (List<(Vector3 Up, Vector3 Own, int[] Bones, float[] Weights)> cloud in clouds.Values)
		{
			chosen.Clear();
			void Choose(int v)
			{
				(Vector3 up, Vector3 own, int[] bones, float[] weights) = cloud[v];
				foreach (Vector3 c in chosen)
				{
					if (c.DistanceSquaredTo(up) < SameContact * SameContact)
					{
						return;
					}
				}

				chosen.Add(up);
				var points = new Vector3[bones.Length];
				for (int k = 0; k < bones.Length; k++)
				{
					points[k] = unpose[bones[k]] * own;
				}

				contacts.Add(new PoseRetarget.Contact(bones, weights, points));
			}

			foreach (Vector3 d in Directions)
			{
				float furthest = float.NegativeInfinity;
				int at = -1;
				for (int v = 0; v < cloud.Count; v++)
				{
					float reach = cloud[v].Up.Dot(d);
					if (reach > furthest)
					{
						furthest = reach;
						at = v;
					}
				}

				Choose(at);

				flat.Clear();
				for (int v = 0; v < cloud.Count; v++)
				{
					if (cloud[v].Up.Dot(d) >= furthest - Flat)
					{
						flat.Add(v);
					}
				}

				if (flat.Count < 2)
				{
					continue;
				}

				// The flat patch's ends: its furthest vertices along eight ways across it, 45° apart.
				Vector3 across = (Mathf.Abs(d.Y) > 0.9f ? Vector3.Forward : Vector3.Up).Cross(d).Normalized();
				Vector3 other = d.Cross(across);
				for (int e = 0; e < ends.Length; e++)
				{
					float angle = e * Mathf.Pi / 4f;
					ends[e] = (across * Mathf.Cos(angle)) + (other * Mathf.Sin(angle));
				}

				foreach (Vector3 way in ends)
				{
					float most = float.NegativeInfinity;
					int end = -1;
					foreach (int v in flat)
					{
						float along = cloud[v].Up.Dot(way);
						if (along > most)
						{
							most = along;
							end = v;
						}
					}

					Choose(end);
				}
			}
		}

		PoseRetarget.Contact[] found = contacts.ToArray();
		if (key != null)
		{
			BodyContacts[key] = found;
		}

		return found;
	}

	private static readonly Dictionary<string, Aabb> Stances = new();

	/// <summary>
	/// How <paramref name="character"/> stands as a body stands it (docs/CHARACTER_MODELS.md §2): what its
	/// meshes cover, in its own space, with each of <paramref name="target"/>'s bones turned to point as the
	/// mannequin's do at rest (<see cref="PoseRetarget"/> from the mannequin at rest) and its hips where its
	/// own rest puts them. Its height is the character's, standing; its bottom is where its soles are then,
	/// against its own scene's ground — which a rig's rest need not stand on, nor stand straight on.
	/// <paramref name="mannequinPlacement"/> is the mannequin's skeleton in a frame turned as the character's
	/// scene is: both face +Z as imported. Worked out once per <paramref name="key"/>, the scene's path.
	/// </summary>
	public static Aabb? Stance(string key, Node3D character, Skeleton3D target, int[] targetSlots, Skeleton3D mannequin,
		int[] mannequinSlots, Transform3D mannequinPlacement)
	{
		if (key != null && Stances.TryGetValue(key, out Aabb known))
		{
			return known;
		}

		var retarget = new PoseRetarget(Describe(mannequin, mannequinPlacement), mannequinSlots,
			Describe(target, Between(character, target)), targetSlots);
		var atRest = new Quaternion[mannequin.GetBoneCount()];
		for (int b = 0; b < atRest.Length; b++)
		{
			atRest[b] = mannequin.GetBoneRest(b).Basis.GetRotationQuaternion();
		}

		int count = target.GetBoneCount();
		var posed = new Quaternion[count];
		Vector3 hips = retarget.Transfer(atRest, mannequin.GetBoneRest(retarget.SourceHips).Origin, posed);
		var rotations = new Quaternion[count];
		var positions = new Vector3[count];
		for (int b = 0; b < count; b++)
		{
			Transform3D rest = target.GetBoneRest(b);
			rotations[b] = rest.Basis.GetRotationQuaternion();
			positions[b] = rest.Origin;
		}

		foreach (int bone in retarget.PosedBones)
		{
			rotations[bone] = posed[bone];
		}

		positions[retarget.TargetHips] = hips;
		Aabb? stance = SkinnedBounds(character, target, GlobalPoses(target, rotations, positions));
		if (key != null && stance is { } found)
		{
			Stances[key] = found;
		}

		return stance;
	}

	/// <summary>
	/// Where a character that stands as <paramref name="stance"/> (<see cref="Stance"/>, in its own space)
	/// goes in the rig: turned as the mannequin is (<paramref name="mannequin"/>, the transform of the rig's
	/// <c>Model</c>), as both face +Z as imported; scaled to stand as tall as the mannequin's
	/// <paramref name="mannequinHeight"/>, which <see cref="HumanoidRig.Fit"/> scales to the body's; and
	/// raised, or lowered, to stand its soles on the mannequin's ground.
	/// </summary>
	public static Transform3D Placement(Transform3D mannequin, Aabb stance, float mannequinHeight)
	{
		float scale = stance.Size.Y > 1e-3f ? mannequinHeight / stance.Size.Y : 1f;
		Basis basis = mannequin.Basis.Scaled(Vector3.One * scale);
		return new Transform3D(basis, mannequin.Origin - (basis * new Vector3(0f, stance.Position.Y, 0f)));
	}

	/// <summary>The slots of <paramref name="skeleton"/>'s bones, or null for a skeleton no naming matches.</summary>
	public static int[] Slots(Skeleton3D skeleton, string what)
	{
		string[] names = BoneNames(skeleton);
		if (HumanoidBones.TryMatch(names, out int[] slots, out _))
		{
			return slots;
		}

		GD.PushWarning($"[character] {what}: no rig whose bones it names ({string.Join(", ", Head(names, 8))}…)");
		return null;
	}

	private static IEnumerable<string> Head(string[] names, int count)
	{
		for (int i = 0; i < names.Length && i < count; i++)
		{
			yield return names[i];
		}
	}
}
