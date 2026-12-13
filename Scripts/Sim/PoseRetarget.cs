using System;
using System.Collections.Generic;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// A skeleton at rest, as <see cref="PoseRetarget"/> reads it: each bone's parent and its rest in
/// its parent's space, and where the skeleton stands in the frame it shares with the skeleton it is
/// retargeted to or from — the body's own, Y up, the ground at Y = 0. Engine-free.
/// </summary>
public sealed class SkeletonRest
{
	private readonly int[] _parents;
	private readonly Transform3D[] _rests;
	private readonly Transform3D[] _globals;
	private readonly int[] _order;

	/// <param name="parents">Each bone's parent, by index; −1 for a bone at the top of the skeleton.</param>
	/// <param name="rests">Each bone's rest, in its parent's space.</param>
	/// <param name="placement">The skeleton in the shared frame.</param>
	public SkeletonRest(IReadOnlyList<int> parents, IReadOnlyList<Transform3D> rests, Transform3D placement)
	{
		if (parents.Count != rests.Count)
		{
			throw new ArgumentException($"{parents.Count} parents for {rests.Count} rests");
		}

		_parents = new int[parents.Count];
		_rests = new Transform3D[rests.Count];
		for (int i = 0; i < _parents.Length; i++)
		{
			_parents[i] = parents[i];
			_rests[i] = rests[i];
		}

		Placement = placement;
		_order = ParentFirst(_parents);
		_globals = new Transform3D[_parents.Length];
		foreach (int bone in _order)
		{
			int parent = _parents[bone];
			_globals[bone] = (parent < 0 ? placement : _globals[parent]) * _rests[bone];
		}
	}

	public int Count => _parents.Length;

	/// <summary>The skeleton in the shared frame.</summary>
	public Transform3D Placement { get; }

	/// <summary>Every bone, each after its parent.</summary>
	public IReadOnlyList<int> Order => _order;

	public int Parent(int bone) => _parents[bone];

	/// <summary>The bone's rest in its parent's space.</summary>
	public Transform3D Rest(int bone) => _rests[bone];

	/// <summary>The bone's rest in the shared frame.</summary>
	public Transform3D GlobalRest(int bone) => _globals[bone];

	/// <summary>The bones in an order that has each after its parent; throws on a loop or a parent out of range.</summary>
	public static int[] ParentFirst(IReadOnlyList<int> parents)
	{
		var order = new List<int>(parents.Count);
		var state = new byte[parents.Count];
		for (int i = 0; i < parents.Count; i++)
		{
			Visit(i);
		}

		return order.ToArray();

		void Visit(int bone)
		{
			if (state[bone] == 2)
			{
				return;
			}

			if (state[bone] == 1)
			{
				throw new ArgumentException($"bone {bone} is its own ancestor");
			}

			state[bone] = 1;
			int parent = parents[bone];
			if (parent >= parents.Count)
			{
				throw new ArgumentException($"bone {bone}'s parent {parent} is out of range");
			}

			if (parent >= 0)
			{
				Visit(parent);
			}

			state[bone] = 2;
			order.Add(bone);
		}
	}
}

/// <summary>
/// Poses one humanoid skeleton as another is posed (docs/CHARACTER_MODELS.md §3): the bones of the
/// <see cref="HumanoidSlot"/>s, between two rigs that name, proportion and rest them differently.
/// Engine-free; the rig runs it every frame from the mannequin to a character's skeleton, and once
/// per key to bring a character's own clip onto the mannequin.
///
/// Each slot's bone turns, in the shared frame, by as much as the source's bone has turned from its
/// rest: so a skeleton resting in an A-pose and one resting in a T-pose would differ by the angle
/// between their rests in every pose. That difference is taken out once, here: each target bone's
/// rest is turned, by the shortest arc, to point where the source's bone points at rest — the
/// direction from it to the next bone along its chain (<see cref="HumanoidBones.Tip"/>). A bone at the
/// end of a chain, with nothing to point at, is turned as its parent's is, keeping its rest against
/// it. Bones that are no slot's — fingers, end bones, a root — stay at their rest.
///
/// Positions are the target's own, so its proportions are kept, but for the hips': they move as far
/// from their rest as the source's do, scaled by the ratio of the two skeletons' leg lengths
/// (<see cref="MotionScale"/>), so a crouch or a run's bob is as deep for the legs that make it.
/// </summary>
public sealed class PoseRetarget
{
	private const float MinLength = 1e-6f;

	private readonly SkeletonRest _source;
	private readonly SkeletonRest _target;

	/// <summary>By target bone: the source bone that poses it, −1 for one left at rest.</summary>
	private readonly int[] _sourceOf;

	/// <summary>The source bones a pose is read from: the slots' and their ancestors, each after its parent.</summary>
	private readonly int[] _sourceBones;

	/// <summary>The target bones a pose is written to: the slots', each after its parent.</summary>
	private readonly int[] _posedBones;

	private readonly Quaternion _sourcePlacement;
	private readonly Quaternion _targetPlacement;

	/// <summary>By source bone: the inverse of its rest rotation in the shared frame.</summary>
	private readonly Quaternion[] _sourceRestInverse;

	/// <summary>By target bone: its rest rotation in the shared frame, turned to point as the source's bone does at rest.</summary>
	private readonly Quaternion[] _targetAligned;

	/// <summary>By target bone: its rest rotation in its parent's space.</summary>
	private readonly Quaternion[] _targetRestLocal;

	private readonly Quaternion[] _sourceGlobal;
	private readonly Quaternion[] _targetGlobal;

	private readonly int _sourceHips;
	private readonly int _targetHips;

	/// <summary>The source hips' ancestors, from the top of the skeleton down.</summary>
	private readonly int[] _sourceHipsAncestors;

	private readonly Vector3 _sourceHipsRest;
	private readonly Vector3 _targetHipsRest;
	private readonly Transform3D _targetHipsParentInverse;

	/// <param name="sourceSlots">The source bone of each <see cref="HumanoidSlot"/>, by slot (<see cref="HumanoidBones.TryMatch"/>).</param>
	/// <param name="targetSlots">The target bone of each slot.</param>
	public PoseRetarget(SkeletonRest source, IReadOnlyList<int> sourceSlots, SkeletonRest target,
		IReadOnlyList<int> targetSlots)
	{
		if (sourceSlots.Count != HumanoidBones.SlotCount || targetSlots.Count != HumanoidBones.SlotCount)
		{
			throw new ArgumentException($"a bone for each of the {HumanoidBones.SlotCount} slots");
		}

		_source = source;
		_target = target;
		_sourcePlacement = Rotation(source.Placement);
		_targetPlacement = Rotation(target.Placement);

		Quaternion[] sourceRest = RestRotations(source, _sourcePlacement);
		Quaternion[] targetRest = RestRotations(target, _targetPlacement);

		_sourceOf = new int[target.Count];
		Array.Fill(_sourceOf, -1);
		_sourceRestInverse = new Quaternion[source.Count];
		_targetAligned = new Quaternion[target.Count];
		_targetRestLocal = new Quaternion[target.Count];
		for (int b = 0; b < target.Count; b++)
		{
			_targetRestLocal[b] = Rotation(target.Rest(b));
		}

		// Slots are numbered parent first, so a chain's end finds its parent's turn already made.
		var align = new Quaternion[HumanoidBones.SlotCount];
		for (int slot = 0; slot < HumanoidBones.SlotCount; slot++)
		{
			int s = sourceSlots[slot];
			int t = targetSlots[slot];
			if (s < 0 || s >= source.Count || t < 0 || t >= target.Count)
			{
				throw new ArgumentException($"slot {(HumanoidSlot)slot} has no bone");
			}

			align[slot] = Alignment((HumanoidSlot)slot, sourceSlots, targetSlots, align);
			_sourceOf[t] = s;
			_sourceRestInverse[s] = sourceRest[s].Inverse();
			_targetAligned[t] = (align[slot] * targetRest[t]).Normalized();
		}

		_sourceHips = sourceSlots[(int)HumanoidSlot.Hips];
		_targetHips = targetSlots[(int)HumanoidSlot.Hips];

		var needed = new bool[source.Count];
		for (int slot = 0; slot < HumanoidBones.SlotCount; slot++)
		{
			for (int b = sourceSlots[slot]; b >= 0 && !needed[b]; b = source.Parent(b))
			{
				needed[b] = true;
			}
		}

		var sourceBones = new List<int>();
		foreach (int b in source.Order)
		{
			if (needed[b])
			{
				sourceBones.Add(b);
			}
		}

		_sourceBones = sourceBones.ToArray();

		var posed = new List<int>();
		foreach (int b in target.Order)
		{
			if (_sourceOf[b] >= 0)
			{
				posed.Add(b);
			}
		}

		_posedBones = posed.ToArray();

		var ancestors = new List<int>();
		for (int b = source.Parent(_sourceHips); b >= 0; b = source.Parent(b))
		{
			ancestors.Insert(0, b);
		}

		_sourceHipsAncestors = ancestors.ToArray();
		_sourceHipsRest = source.GlobalRest(_sourceHips).Origin;
		_targetHipsRest = target.GlobalRest(_targetHips).Origin;
		int targetHipsParent = target.Parent(_targetHips);
		_targetHipsParentInverse = (targetHipsParent < 0 ? target.Placement : target.GlobalRest(targetHipsParent)).AffineInverse();
		float sourceLegs = LegLength(source, sourceSlots);
		MotionScale = sourceLegs > MinLength ? LegLength(target, targetSlots) / sourceLegs : 1f;

		_sourceGlobal = new Quaternion[source.Count];
		_targetGlobal = new Quaternion[target.Count];
	}

	/// <summary>
	/// How far the target's hips move for a metre of the source's: the ratio of their legs' lengths
	/// (<see cref="LegLength"/>). The hips rise and fall as the legs fold — a crouch, a stride, a fall —
	/// so it is the legs that say how far, and not how high the hips bone sits, which rigs put at
	/// different places on the pelvis.
	/// </summary>
	public float MotionScale { get; }

	/// <summary>The legs' length at rest in the shared frame, hip to knee to ankle; the mean of the two.</summary>
	public static float LegLength(SkeletonRest skeleton, IReadOnlyList<int> slots)
	{
		float Leg(HumanoidSlot hip, HumanoidSlot knee, HumanoidSlot ankle)
		{
			Vector3 h = skeleton.GlobalRest(slots[(int)hip]).Origin;
			Vector3 k = skeleton.GlobalRest(slots[(int)knee]).Origin;
			return h.DistanceTo(k) + k.DistanceTo(skeleton.GlobalRest(slots[(int)ankle]).Origin);
		}

		return 0.5f * (Leg(HumanoidSlot.LeftUpperLeg, HumanoidSlot.LeftLowerLeg, HumanoidSlot.LeftFoot)
			+ Leg(HumanoidSlot.RightUpperLeg, HumanoidSlot.RightLowerLeg, HumanoidSlot.RightFoot));
	}

	public int SourceHips => _sourceHips;

	public int TargetHips => _targetHips;

	/// <summary>The source bones whose rotations <see cref="Transfer"/> reads: the slots' and their ancestors.</summary>
	public IReadOnlyList<int> SourceBones => _sourceBones;

	/// <summary>The target bones <see cref="Transfer"/> poses, each after its parent; every other one it leaves at rest.</summary>
	public IReadOnlyList<int> PosedBones => _posedBones;

	/// <summary>
	/// Poses the target as the source is posed. <paramref name="sourceRotations"/> are the source's
	/// bones' rotations in their parents' space, by index (only <see cref="SourceBones"/> are read);
	/// <paramref name="sourceHips"/> is the source hips' position in its parent's space. Fills
	/// <paramref name="targetRotations"/> for every target bone — the rest rotation for one that is
	/// no slot's — and returns the target hips' position in its parent's space.
	/// <paramref name="hipsShift"/> is taken off the source hips' travel first, in the shared frame:
	/// a clip's forward travel, to run it in place (<see cref="InPlaceShift"/>). Given contacts
	/// (<see cref="StandOn"/>), the target's hips are then raised or lowered to put it on the ground as
	/// the source is, which settles their height whatever the travel's; where the source's contacts are
	/// is read from <paramref name="sourcePositions"/>, each source bone's position in its parent's
	/// space, by index, if given — for a clip that moves bones other than the hips, as the partisan's
	/// moves its thighs — and from the source's rests if not. The target's bones but its hips are at
	/// their rests' positions.
	/// </summary>
	public Vector3 Transfer(ReadOnlySpan<Quaternion> sourceRotations, Vector3 sourceHips, Span<Quaternion> targetRotations,
		Vector3 hipsShift = default, ReadOnlySpan<Vector3> sourcePositions = default)
	{
		foreach (int b in _sourceBones)
		{
			int parent = _source.Parent(b);
			_sourceGlobal[b] = ((parent < 0 ? _sourcePlacement : _sourceGlobal[parent]) * sourceRotations[b]).Normalized();
		}

		foreach (int b in _target.Order)
		{
			int parent = _target.Parent(b);
			Quaternion above = parent < 0 ? _targetPlacement : _targetGlobal[parent];
			int s = _sourceOf[b];
			Quaternion global = s >= 0
				? (_sourceGlobal[s] * _sourceRestInverse[s] * _targetAligned[b]).Normalized()
				: (above * _targetRestLocal[b]).Normalized();
			_targetGlobal[b] = global;
			targetRotations[b] = (above.Inverse() * global).Normalized();
		}

		Vector3 moved = SourceHipsPosition(sourceRotations, sourceHips) - _sourceHipsRest - hipsShift;
		Vector3 hips = _targetHipsRest + (moved * MotionScale);
		if (!_sourceFooting.IsEmpty && !_targetFooting.IsEmpty)
		{
			// Down on the ground as the source is: the lowest contacts as high off it, in proportion.
			float under = Lowest(_source, _sourceFooting, sourceRotations, sourcePositions, _sourceHips, sourceHips);
			float drawn = Lowest(_target, _targetFooting, targetRotations, default, _targetHips, _targetHipsParentInverse * hips);
			hips.Y += (under * MotionScale) - drawn;
		}

		return _targetHipsParentInverse * hips;
	}

	/// <summary>
	/// A point of a skeleton's skin its body can come down on the ground by — a heel, a toe, a shoulder
	/// blade, an elbow — carried as skinning carries a vertex: by each of up to a few bones, with its
	/// weight and the point in that bone's space, in the skeleton's units; where it is, posed, is the
	/// weighted sum of where each bone puts its point. A vertex at a joint, weighted to the bones either
	/// side, so goes where it is drawn, not where one of them alone would take it.
	/// </summary>
	public readonly struct Contact
	{
		private readonly int[] _bones;
		private readonly float[] _weights;
		private readonly Vector3[] _points;

		/// <summary>A point fixed to one bone, in its space.</summary>
		public Contact(int bone, Vector3 point)
			: this(new[] { bone }, new[] { 1f }, new[] { point })
		{
		}

		/// <summary>
		/// A point carried by <paramref name="bones"/>, each with its point in its space, by
		/// <paramref name="weights"/>: none negative, and scaled here to sum to 1, as skinning has them.
		/// </summary>
		public Contact(IReadOnlyList<int> bones, IReadOnlyList<float> weights, IReadOnlyList<Vector3> points)
		{
			if (bones.Count == 0 || bones.Count != weights.Count || bones.Count != points.Count)
			{
				throw new ArgumentException($"{bones.Count} bones, {weights.Count} weights and {points.Count} points");
			}

			float sum = 0f;
			foreach (float weight in weights)
			{
				if (!(weight >= 0f))
				{
					throw new ArgumentException($"a weight of {weight}");
				}

				sum += weight;
			}

			if (!(sum > 0f))
			{
				throw new ArgumentException("weights that sum to nothing");
			}

			// The heaviest first: the bone a contact is counted under.
			var order = new int[bones.Count];
			for (int i = 0; i < order.Length; i++)
			{
				order[i] = i;
			}

			Array.Sort(order, (a, b) => weights[b].CompareTo(weights[a]));
			_bones = new int[order.Length];
			_weights = new float[order.Length];
			_points = new Vector3[order.Length];
			for (int i = 0; i < order.Length; i++)
			{
				_bones[i] = bones[order[i]];
				_weights[i] = weights[order[i]] / sum;
				_points[i] = points[order[i]];
			}
		}

		/// <summary>The bone it is most weighted to.</summary>
		public int Bone => _bones[0];

		public IReadOnlyList<int> Bones => _bones;

		public IReadOnlyList<float> Weights => _weights;

		public IReadOnlyList<Vector3> Points => _points;

		/// <summary>Where it is with each bone at <paramref name="globals"/>, by bone: each bone's point where it puts it, weighted.</summary>
		public Vector3 At(IReadOnlyList<Transform3D> globals)
		{
			Vector3 at = Vector3.Zero;
			for (int k = 0; k < _bones.Length; k++)
			{
				at += (globals[_bones[k]] * _points[k]) * _weights[k];
			}

			return at;
		}
	}

	private Footing _sourceFooting = Footing.None;
	private Footing _targetFooting = Footing.None;

	/// <summary>
	/// Puts the target on the ground as the source is on it: from now on <see cref="Transfer"/> raises or
	/// lowers the target's hips so that the lowest of its <paramref name="target"/> contacts is as high
	/// off the ground — Y = 0 in the shared frame — as the lowest of the source's
	/// <paramref name="source"/> contacts, scaled by <see cref="MotionScale"/>. A planted sole stays
	/// planted, one off the ground is off it in proportion, and a body lying down lies on it, whatever
	/// the two rigs make of their hips' heights, of the feet under their ankles or of their builds.
	/// With either list empty, the hips move by the scaled travel alone. The source's contacts must be
	/// carried by <see cref="SourceBones"/> alone.
	/// </summary>
	public void StandOn(IReadOnlyList<Contact> source, IReadOnlyList<Contact> target)
	{
		_sourceFooting = new Footing(Checked(source, _source, b => Array.IndexOf(_sourceBones, b) >= 0), _source);
		_targetFooting = new Footing(Checked(target, _target, _ => true), _target);
	}

	private static Contact[] Checked(IReadOnlyList<Contact> contacts, SkeletonRest skeleton, Func<int, bool> read)
	{
		var list = new Contact[contacts?.Count ?? 0];
		for (int i = 0; i < list.Length; i++)
		{
			Contact contact = contacts[i];
			foreach (int bone in contact.Bones)
			{
				if (bone < 0 || bone >= skeleton.Count || !read(bone))
				{
					throw new ArgumentException($"a contact carried by bone {bone}, which is not read");
				}
			}

			list[i] = contact;
		}

		return list;
	}

	/// <summary>
	/// A skeleton's contacts, flattened and grouped by the bone each is most weighted to, with spheres
	/// that bound how low a group's can come before any of them is worked out — so that of a whole body's
	/// contacts, a pose works out only those of the few bones nearest the ground. A contact is a weighted
	/// mean of points its bones carry, so it is no lower than the lowest of them: a group is bounded by a
	/// sphere for each bone that carries any of its points, round those points. Holds the room one pose
	/// is worked out in.
	/// </summary>
	private sealed class Footing
	{
		public static readonly Footing None = new(Array.Empty<Contact>(), null);

		/// <summary>Group g's contacts are <c>ContactStart[g]</c> up to <c>ContactStart[g + 1]</c>; its spheres, <c>SphereStart[g]</c> up to <c>SphereStart[g + 1]</c>.</summary>
		public readonly int[] ContactStart;

		public readonly int[] SphereStart;

		/// <summary>By sphere: the bone whose points it is round, its centre in that bone's space, and its radius.</summary>
		public readonly int[] SphereBone;

		public readonly Vector3[] SphereCentre;
		public readonly float[] SphereRadius;

		/// <summary>Contact c's parts are <c>PartStart[c]</c> up to <c>PartStart[c + 1]</c>: by part, its bone, weight and point.</summary>
		public readonly int[] PartStart;

		public readonly int[] PartBone;
		public readonly float[] PartWeight;
		public readonly Vector3[] PartPoint;

		/// <summary>The parts' bones and their ancestors, each after its parent: the bones a pose is composed down.</summary>
		public readonly int[] Chain;

		/// <summary>One pose's: each bone's transform in the shared frame, by bone; each group's lowest reach, and the groups in its order.</summary>
		public readonly Transform3D[] Globals;

		public readonly float[] Bottoms;
		public readonly int[] Order;

		public Footing(Contact[] contacts, SkeletonRest skeleton)
		{
			var groups = new SortedDictionary<int, List<Contact>>();
			int parts = 0;
			foreach (Contact contact in contacts)
			{
				if (!groups.TryGetValue(contact.Bone, out List<Contact> group))
				{
					groups[contact.Bone] = group = new List<Contact>();
				}

				group.Add(contact);
				parts += contact.Bones.Count;
			}

			ContactStart = new int[groups.Count + 1];
			SphereStart = new int[groups.Count + 1];
			PartStart = new int[contacts.Length + 1];
			PartBone = new int[parts];
			PartWeight = new float[parts];
			PartPoint = new Vector3[parts];
			var sphereBone = new List<int>();
			var sphereCentre = new List<Vector3>();
			var sphereRadius = new List<float>();
			int g = 0;
			int c = 0;
			int part = 0;
			foreach (List<Contact> group in groups.Values)
			{
				ContactStart[g] = c;
				SphereStart[g] = sphereBone.Count;
				var round = new SortedDictionary<int, List<Vector3>>();
				foreach (Contact contact in group)
				{
					PartStart[c++] = part;
					for (int k = 0; k < contact.Bones.Count; k++)
					{
						PartBone[part] = contact.Bones[k];
						PartWeight[part] = contact.Weights[k];
						PartPoint[part] = contact.Points[k];
						part++;
						if (!round.TryGetValue(contact.Bones[k], out List<Vector3> points))
						{
							round[contact.Bones[k]] = points = new List<Vector3>();
						}

						points.Add(contact.Points[k]);
					}
				}

				foreach ((int bone, List<Vector3> points) in round)
				{
					Vector3 low = points[0];
					Vector3 high = points[0];
					foreach (Vector3 point in points)
					{
						low = low.Min(point);
						high = high.Max(point);
					}

					Vector3 centre = (low + high) * 0.5f;
					float radius = 0f;
					foreach (Vector3 point in points)
					{
						radius = Math.Max(radius, centre.DistanceTo(point));
					}

					sphereBone.Add(bone);
					sphereCentre.Add(centre);
					sphereRadius.Add(radius);
				}

				g++;
			}

			ContactStart[g] = c;
			SphereStart[g] = sphereBone.Count;
			PartStart[c] = part;
			SphereBone = sphereBone.ToArray();
			SphereCentre = sphereCentre.ToArray();
			SphereRadius = sphereRadius.ToArray();

			int count = skeleton?.Count ?? 0;
			var needed = new bool[count];
			foreach (int bone in PartBone)
			{
				for (int b = bone; b >= 0 && !needed[b]; b = skeleton.Parent(b))
				{
					needed[b] = true;
				}
			}

			var chain = new List<int>();
			for (int i = 0; i < count; i++)
			{
				int b = skeleton.Order[i];
				if (needed[b])
				{
					chain.Add(b);
				}
			}

			Chain = chain.ToArray();
			Globals = new Transform3D[count];
			Bottoms = new float[groups.Count];
			Order = new int[groups.Count];
		}

		public bool IsEmpty => PartBone.Length == 0;
	}

	/// <summary>
	/// The height in the shared frame of the lowest of <paramref name="footing"/>'s contacts, posed by
	/// <paramref name="rotations"/> (each bone's in its parent's space) with the hips at
	/// <paramref name="hipsLocal"/> in their parent's space, and every other bone at its position in
	/// <paramref name="positions"/>, or its rest's with none given.
	/// </summary>
	private static float Lowest(SkeletonRest skeleton, Footing footing, ReadOnlySpan<Quaternion> rotations,
		ReadOnlySpan<Vector3> positions, int hips, Vector3 hipsLocal)
	{
		Transform3D[] globals = footing.Globals;
		foreach (int b in footing.Chain)
		{
			int parent = skeleton.Parent(b);
			Vector3 at = b == hips ? hipsLocal : positions.IsEmpty ? skeleton.Rest(b).Origin : positions[b];
			var local = new Transform3D(new Basis(rotations[b]), at);
			globals[b] = (parent < 0 ? skeleton.Placement : globals[parent]) * local;
		}

		// A point's height is the second row of its bone's transform dotted with it, plus the origin's:
		// none of a sphere's points comes lower than its centre's less its radius times that row's length.
		int groups = footing.Order.Length;
		for (int g = 0; g < groups; g++)
		{
			float bottom = float.PositiveInfinity;
			for (int s = footing.SphereStart[g]; s < footing.SphereStart[g + 1]; s++)
			{
				Transform3D frame = globals[footing.SphereBone[s]];
				Vector3 up = frame.Basis.Row1;
				bottom = Math.Min(bottom,
					up.Dot(footing.SphereCentre[s]) + frame.Origin.Y - (footing.SphereRadius[s] * up.Length()));
			}

			footing.Bottoms[g] = bottom;
			footing.Order[g] = g;
		}

		// Nearest the ground first, until a group cannot come as low as a contact already found.
		Array.Sort(footing.Bottoms, footing.Order, 0, groups);
		float lowest = float.PositiveInfinity;
		for (int i = 0; i < groups && footing.Bottoms[i] < lowest; i++)
		{
			int g = footing.Order[i];
			for (int c = footing.ContactStart[g]; c < footing.ContactStart[g + 1]; c++)
			{
				float height = 0f;
				for (int k = footing.PartStart[c]; k < footing.PartStart[c + 1]; k++)
				{
					Transform3D frame = globals[footing.PartBone[k]];
					height += footing.PartWeight[k] * (frame.Basis.Row1.Dot(footing.PartPoint[k]) + frame.Origin.Y);
				}

				lowest = Math.Min(lowest, height);
			}
		}

		return lowest;
	}

	/// <summary>
	/// Where the source's hips are in the shared frame, posed: their position in their parent's space
	/// carried up through their ancestors' rotations and rest positions.
	/// </summary>
	public Vector3 SourceHipsPosition(ReadOnlySpan<Quaternion> sourceRotations, Vector3 sourceHips)
	{
		Transform3D frame = _source.Placement;
		foreach (int b in _sourceHipsAncestors)
		{
			frame *= new Transform3D(new Basis(sourceRotations[b]), _source.Rest(b).Origin);
		}

		return frame * sourceHips;
	}

	/// <summary>
	/// What to take off a looped clip's hips at <paramref name="time"/> so it runs in place: the
	/// level travel from <paramref name="hipsAtStart"/> to <paramref name="hipsAtEnd"/> over its
	/// <paramref name="length"/>, spread evenly through it. The rise and fall, and any sway that
	/// comes back, are kept.
	/// </summary>
	public static Vector3 InPlaceShift(Vector3 hipsAtStart, Vector3 hipsAtEnd, float time, float length)
	{
		if (length <= 0f)
		{
			return Vector3.Zero;
		}

		Vector3 travel = hipsAtEnd - hipsAtStart;
		travel.Y = 0f;
		return travel * Math.Clamp(time / length, 0f, 1f);
	}

	/// <summary>
	/// The turn that brings the target's rest bone in <paramref name="slot"/> to point where the
	/// source's does at rest; its parent slot's for the end of a chain or a bone of no length.
	/// </summary>
	private Quaternion Alignment(HumanoidSlot slot, IReadOnlyList<int> sourceSlots, IReadOnlyList<int> targetSlots,
		Quaternion[] made)
	{
		if (HumanoidBones.Tip(slot) is { } tip)
		{
			Vector3 from = _target.GlobalRest(targetSlots[(int)tip]).Origin - _target.GlobalRest(targetSlots[(int)slot]).Origin;
			Vector3 to = _source.GlobalRest(sourceSlots[(int)tip]).Origin - _source.GlobalRest(sourceSlots[(int)slot]).Origin;
			if (from.Length() > MinLength && to.Length() > MinLength)
			{
				return new Quaternion(from.Normalized(), to.Normalized()).Normalized();
			}
		}

		return HumanoidBones.Parent(slot) is { } parent ? made[(int)parent] : Quaternion.Identity;
	}

	/// <summary>Every bone's rest rotation in the shared frame, composed down from the placement's.</summary>
	private static Quaternion[] RestRotations(SkeletonRest skeleton, Quaternion placement)
	{
		var rotations = new Quaternion[skeleton.Count];
		foreach (int b in skeleton.Order)
		{
			int parent = skeleton.Parent(b);
			rotations[b] = ((parent < 0 ? placement : rotations[parent]) * Rotation(skeleton.Rest(b))).Normalized();
		}

		return rotations;
	}

	/// <summary>A transform's rotation, whatever uniform scale it carries.</summary>
	private static Quaternion Rotation(Transform3D transform) => transform.Basis.GetRotationQuaternion().Normalized();
}
