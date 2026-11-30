using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// A platform's parts as tools/blender/rifle.py and pump.py exported them (docs/VIEWMODELS.md §8):
/// each part a mesh, and its named points — sockets, the muzzle, the sights — in its own space. Read
/// once per scene and kept; every assembly shares the meshes.
/// </summary>
public sealed class WeaponPartLibrary
{
	/// <summary>One part: its mesh, its points in its own space, and how many triangles it draws.</summary>
	public sealed class Part
	{
		public Mesh Mesh;
		public readonly Dictionary<string, Transform3D> Points = new();
		public int Triangles;
	}

	private static readonly Dictionary<string, WeaponPartLibrary> Loaded = new();
	private readonly Dictionary<string, Part> _parts = new();

	public string Path { get; }

	public IReadOnlyDictionary<string, Part> Parts => _parts;

	private WeaponPartLibrary(string path) => Path = path;

	/// <summary>The parts scene at <paramref name="path"/>, read the first time it is asked for; null when it will not load.</summary>
	public static WeaponPartLibrary Load(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return null;
		}

		if (Loaded.TryGetValue(path, out WeaponPartLibrary library))
		{
			return library;
		}

		library = null;
		if (ResourceLoader.Exists(path) && GD.Load<PackedScene>(path)?.Instantiate() is Node root)
		{
			library = new WeaponPartLibrary(path);
			library.Read(root);
			root.Free();
		}
		else
		{
			GD.PushWarning($"[weapon] {path} did not load; builds of it are drawn as their receiver's mesh");
		}

		Loaded[path] = library;
		return library;
	}

	public bool TryGet(string name, out Part part) => _parts.TryGetValue(name, out part);

	/// <summary>
	/// Every mesh in the scene is a part, named as the generator named it; its children are its points,
	/// named <c>point__part</c> (Blender's names are unique), the part's name cut off here.
	/// </summary>
	private void Read(Node node)
	{
		if (node is MeshInstance3D mesh && mesh.Mesh != null)
		{
			var part = new Part { Mesh = mesh.Mesh, Triangles = TrianglesOf(mesh.Mesh) };
			foreach (Node child in mesh.GetChildren())
			{
				if (child is Node3D point)
				{
					string name = child.Name.ToString();
					int cut = name.IndexOf("__", System.StringComparison.Ordinal);
					part.Points[cut > 0 ? name[..cut] : name] = point.Transform;
				}
			}

			_parts[mesh.Name.ToString()] = part;
		}

		foreach (Node child in node.GetChildren())
		{
			Read(child);
		}
	}

	/// <summary>Triangles a mesh draws: its surfaces' indices (or vertices, unindexed) by three.</summary>
	public static int TrianglesOf(Mesh mesh)
	{
		int triangles = 0;
		for (int s = 0; s < mesh.GetSurfaceCount(); s++)
		{
			Godot.Collections.Array arrays = mesh.SurfaceGetArrays(s);
			int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
			triangles += indices.Length > 0 ? indices.Length / 3 : arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3;
		}

		return triangles;
	}
}

/// <summary>
/// A build's weapon put together from its parts (docs/LOADOUT_V2.md §11 LR8, docs/VIEWMODELS.md §8):
/// each part a mesh placed by the socket of the part it plugs into, as <see cref="WeaponModel"/> lists
/// them. At rest it is the world model, in the receiver's space (forward −Z, the bore on the axis, the
/// receiver's front face at the origin); held, <see cref="Follow"/> moves each part with the bone of
/// the viewmodel's rig it rides on. Presentation only.
/// </summary>
public partial class WeaponAssembly : Node3D
{
	/// <summary>One placed part: its node, the bone it rides, and where it sits in the weapon's space.</summary>
	public readonly struct Placed
	{
		public readonly MeshInstance3D Node;
		public readonly ModelBone Bone;
		public readonly Transform3D Rest;

		public Placed(MeshInstance3D node, ModelBone bone, Transform3D rest)
		{
			Node = node;
			Bone = bone;
			Rest = rest;
		}
	}

	private readonly List<Placed> _placed = new();
	private readonly Dictionary<ModelBone, int> _bones = new();
	private Transform3D _frame = Transform3D.Identity;
	private Skeleton3D _skeleton;

	/// <summary>The build it was put together for.</summary>
	public PrimaryBuild Build { get; private set; }

	public IReadOnlyList<Placed> Parts => _placed;

	/// <summary>Triangles the parts draw.</summary>
	public int Triangles { get; private set; }

	/// <summary>The end of the barrel, as the parts are placed.</summary>
	public Node3D Muzzle { get; private set; }

	/// <summary>The optic's rear sight, and the front sight it lines up with (the barrel's post for irons).</summary>
	public Node3D SightRear { get; private set; }

	public Node3D SightFront { get; private set; }

	/// <summary>Where the right hand holds the receiver.</summary>
	public Node3D Grip { get; private set; }

	/// <summary>
	/// <paramref name="build"/> put together from its platform's parts scene; null, with
	/// <paramref name="fault"/> saying why, when a part or a socket it needs is not in the scene.
	/// <paramref name="viewmodel"/> includes the parts only the hands hold (a pump's loose shell).
	/// </summary>
	public static WeaponAssembly Assemble(in PrimaryBuild build, PrimaryParts parts, bool viewmodel, out string fault)
	{
		var list = new List<ModelPart>();
		if (!WeaponModel.TryParts(build, parts, list))
		{
			fault = "no parts for this build";
			return null;
		}

		WeaponPartLibrary library = WeaponPartLibrary.Load(WeaponModel.PartsScene(build.Platform));
		if (library == null)
		{
			fault = $"no parts scene ({WeaponModel.PartsScene(build.Platform)})";
			return null;
		}

		return Assemble(build, list, library, viewmodel, out fault);
	}

	/// <summary><see cref="Assemble(in PrimaryBuild, PrimaryParts, bool, out string)"/> from a list and a library already read.</summary>
	public static WeaponAssembly Assemble(in PrimaryBuild build, IReadOnlyList<ModelPart> list, WeaponPartLibrary library,
		bool viewmodel, out string fault)
	{
		var rest = new Transform3D[list.Count];
		var meshes = new WeaponPartLibrary.Part[list.Count];
		if (!TryRest(list, library, rest, meshes, out fault))
		{
			return null;
		}

		var assembly = new WeaponAssembly { Name = "Weapon", Build = build };
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].ViewmodelOnly && !viewmodel)
			{
				continue;
			}

			var node = new MeshInstance3D { Name = list[i].Node, Mesh = meshes[i].Mesh, Transform = rest[i] };
			assembly.AddChild(node);
			assembly._placed.Add(new Placed(node, list[i].Bone, rest[i]));
			if (!list[i].ViewmodelOnly)
			{
				assembly.Triangles += meshes[i].Triangles;
			}

			foreach (KeyValuePair<string, Transform3D> point in meshes[i].Points)
			{
				Node3D marker = point.Key switch
				{
					WeaponModel.Muzzle or WeaponModel.SightRear or WeaponModel.SightFront or WeaponModel.Grip =>
						new Node3D { Name = point.Key, Transform = point.Value },
					_ => null,
				};
				if (marker == null)
				{
					continue;
				}

				node.AddChild(marker);
				switch (point.Key)
				{
					case WeaponModel.Muzzle:
						assembly.Muzzle = marker;
						break;
					case WeaponModel.SightRear:
						assembly.SightRear = marker;
						break;
					case WeaponModel.SightFront:
						// The iron sight's post is on the barrel, and comes after the aperture.
						assembly.SightFront = marker;
						break;
					case WeaponModel.Grip:
						assembly.Grip = marker;
						break;
				}
			}
		}

		fault = null;
		return assembly;
	}

	/// <summary>
	/// Where each part of <paramref name="list"/> sits at rest in the weapon's space, and its mesh: each
	/// placed by the socket of the part it plugs into. False, with <paramref name="fault"/> saying why,
	/// when a part or a socket is not in <paramref name="library"/>.
	/// </summary>
	private static bool TryRest(IReadOnlyList<ModelPart> list, WeaponPartLibrary library, Transform3D[] rest,
		WeaponPartLibrary.Part[] meshes, out string fault)
	{
		for (int i = 0; i < list.Count; i++)
		{
			ModelPart part = list[i];
			if (!library.TryGet(part.Node, out meshes[i]))
			{
				fault = $"no part named {part.Node}";
				return false;
			}

			if (part.Parent < 0)
			{
				rest[i] = Transform3D.Identity;
				continue;
			}

			if (part.Parent >= i || !meshes[part.Parent].Points.TryGetValue(part.Socket, out Transform3D socket))
			{
				fault = $"{list[part.Parent < i && part.Parent >= 0 ? part.Parent : 0].Node} has no {part.Socket} for {part.Node}";
				return false;
			}

			rest[i] = rest[part.Parent] * socket;
		}

		fault = null;
		return true;
	}

	/// <summary>
	/// The box the world model of <paramref name="build"/> fills at rest, in the weapon's space, without
	/// putting it together: what the loadout bench frames its platform's builds by (#129, D57 (b)).
	/// False when the build has no model.
	/// </summary>
	public static bool TryRestBounds(in PrimaryBuild build, PrimaryParts parts, out Aabb bounds)
	{
		bounds = default;
		var list = new List<ModelPart>();
		WeaponPartLibrary library;
		if (!WeaponModel.TryParts(build, parts, list) || (library = WeaponPartLibrary.Load(WeaponModel.PartsScene(build.Platform))) == null)
		{
			return false;
		}

		var rest = new Transform3D[list.Count];
		var meshes = new WeaponPartLibrary.Part[list.Count];
		if (!TryRest(list, library, rest, meshes, out _))
		{
			return false;
		}

		bool any = false;
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].ViewmodelOnly)
			{
				continue;
			}

			Aabb box = rest[i] * meshes[i].Mesh.GetAabb();
			bounds = any ? bounds.Merge(box) : box;
			any = true;
		}

		return any;
	}

	/// <summary>
	/// Hangs the parts on a viewmodel's bones: <paramref name="skeleton"/> is the rig's, which this
	/// assembly is a child of, and <paramref name="frame"/> where the bones' rest holds the weapon, in
	/// the skeleton's space (the rig's <c>WeaponFrame</c>). A part whose bone the rig has not got rides the weapon's.
	/// </summary>
	public void Hold(Skeleton3D skeleton, Transform3D frame)
	{
		_skeleton = skeleton;
		_frame = frame;
		_bones.Clear();
		foreach (ModelBone bone in System.Enum.GetValues<ModelBone>())
		{
			int index = skeleton.FindBone(bone.ToString());
			if (index >= 0)
			{
				_bones[bone] = index;
			}
		}
	}

	/// <summary>
	/// Each part where its bone's pose puts it: the bone's move from its rest, applied to the part's
	/// place in the weapon at rest. A bone scaled to nothing — a magazine thrown away, a shell not yet
	/// in the hand — hides its part.
	/// </summary>
	public void Follow()
	{
		if (_skeleton == null || !_bones.TryGetValue(ModelBone.Weapon, out int weaponBone))
		{
			return;
		}

		foreach (Placed placed in _placed)
		{
			int bone = _bones.TryGetValue(placed.Bone, out int b) ? b : weaponBone;
			Transform3D moved = _skeleton.GetBoneGlobalPose(bone) * _skeleton.GetBoneGlobalRest(bone).AffineInverse();
			if (Mathf.Abs(moved.Basis.Determinant()) < 1e-6f)
			{
				placed.Node.Visible = false;
				continue;
			}

			placed.Node.Visible = true;
			placed.Node.Transform = moved * _frame * placed.Rest;
		}
	}

	/// <summary>
	/// The weapon's parts at rest, drawn with every surface's shadow as asked: what a body carries in
	/// its hands (docs/LOADOUT_V2.md §11 LR8, #134).
	/// </summary>
	public void SetShadowCasting(GeometryInstance3D.ShadowCastingSetting setting)
	{
		foreach (Placed placed in _placed)
		{
			placed.Node.CastShadow = setting;
		}
	}

	/// <summary>The build a player's kit draws as, from the catalog's parts; null when it cannot be (no primary, no models).</summary>
	public static WeaponAssembly ForKit(in PrimaryBuild build, bool viewmodel) =>
		build.HasPrimary && !Bootstrap.IsDedicatedServer
			? Assemble(build, WeaponCatalog.Parts, viewmodel, out _)
			: null;
}
