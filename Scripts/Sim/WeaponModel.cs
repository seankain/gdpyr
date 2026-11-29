using System;
using System.Collections.Generic;

namespace Gdpyr.Sim;

/// <summary>
/// The bone of a viewmodel's rig a part rides on (docs/VIEWMODELS.md §8): the weapon, or a part a
/// clip moves on its own — a rifle's magazine in its reload, a pump's forend in its cycle and the
/// shell its reload carries in. A world model has no bones: every part sits where its socket puts it.
/// </summary>
public enum ModelBone : byte
{
	Weapon,
	Magazine,
	Forend,
	Shell,
}

/// <summary>
/// One part of a build's model (docs/LOADOUT_V2.md §11 LR8): a node of the platform's parts scene,
/// plugged into a socket of a part placed before it. The receiver comes first and has no parent: its
/// origin is the weapon's.
/// </summary>
public readonly struct ModelPart
{
	/// <summary>The part's node in the parts scene: <c>barrel_556_standard</c>.</summary>
	public readonly string Node;

	/// <summary>The index of the part it plugs into, in the same list; -1 for the receiver.</summary>
	public readonly int Parent;

	/// <summary>The parent's socket it plugs into: <c>socket_barrel</c>; empty for the receiver.</summary>
	public readonly string Socket;

	public readonly ModelBone Bone;

	/// <summary>Drawn only in the hands: the shell a pump's reload carries, which a world model leaves out.</summary>
	public readonly bool ViewmodelOnly;

	public ModelPart(string node, int parent, string socket, ModelBone bone = ModelBone.Weapon, bool viewmodelOnly = false)
	{
		Node = node;
		Parent = parent;
		Socket = socket;
		Bone = bone;
		ViewmodelOnly = viewmodelOnly;
	}

	public override string ToString() => Parent < 0 ? Node : $"{Node} on {Socket}";
}

/// <summary>
/// Which parts a build is drawn from, and where each plugs in (docs/LOADOUT_V2.md §11 LR8, #132,
/// #133): the names tools/blender/rifle.py and tools/blender/pump.py give the meshes, made from the
/// parts table's own names, so this knows which parts exist and nothing of the rules. Whether a build
/// can be put together is the models' to say: a part is missing, or the socket it needs is — a
/// compact pump barrel has no ring for the full tube, as the rules give it none (LR-D6). The engine
/// checks (<c>tools/EngineChecks/RifleModelChecks.cs</c>, <c>PumpModelChecks.cs</c>) hold every
/// build the rules accept to assembling, and the one they refuse to not.
///
/// Engine-free: <c>Scripts/Fps/WeaponAssembly.cs</c> reads the scenes.
/// </summary>
public static class WeaponModel
{
	public const string RiflePartsScene = "res://Models/Weapons/rifle/rifle_parts.glb";
	public const string PumpPartsScene = "res://Models/Weapons/pump/pump_parts.glb";

	/// <summary>
	/// Triangles one assembled build may draw, the weapon alone (D64 (a): about the launcher's 1,234,
	/// so 1,200–2,000). The arms are the arms': 1,200 more in the hands.
	/// </summary>
	public const int TriangleBudget = 2000;

	public const string SocketBarrel = "socket_barrel";
	public const string SocketStock = "socket_stock";
	public const string SocketOptic = "socket_optic";
	public const string SocketMagazine = "socket_magazine";
	public const string SocketFrontSight = "socket_front_sight";
	public const string SocketForend = "socket_forend";
	public const string SocketShell = "socket_shell";

	/// <summary>A pump barrel's ring for a tube of this name: <c>socket_tube_full</c>.</summary>
	public static string SocketTube(string tube) => "socket_tube_" + Slug(tube);

	/// <summary>The point at the end of a barrel.</summary>
	public const string Muzzle = "muzzle";

	/// <summary>The rear and front sights' points, on an optic (and on the iron sight's front post).</summary>
	public const string SightRear = "sight_rear";

	public const string SightFront = "sight_front";

	/// <summary>Where the right hand holds a receiver: what a body's hand carries it by.</summary>
	public const string Grip = "grip";

	/// <summary>A part's name as the meshes are named: lower case, spaces as underscores (<c>pistol_grip</c>).</summary>
	public static string Slug(string name) => (name ?? string.Empty).Trim().Replace(' ', '_').ToLowerInvariant();

	/// <summary>The parts scene a platform's builds are drawn from; null for no primary.</summary>
	public static string PartsScene(Platform platform) => platform switch
	{
		Platform.Rifle => RiflePartsScene,
		Platform.Pump => PumpPartsScene,
		_ => null,
	};

	/// <summary>
	/// The viewmodel rig a build is held in: the arms and the clips for its receiver
	/// (<c>rifle_556_fp.glb</c>, <c>pump_hesh_fp.glb</c>); null for no primary or an unknown receiver.
	/// </summary>
	public static string ViewmodelScene(in PrimaryBuild build, PrimaryParts parts)
	{
		ReceiverPart receiver = parts?.Receiver(build.Platform, build.Receiver);
		if (receiver == null)
		{
			return null;
		}

		string kind = build.Platform == Platform.Pump ? "pump" : "rifle";
		return $"res://Models/Weapons/{kind}/{kind}_{Slug(receiver.Name)}_fp.glb";
	}

	/// <summary>Every receiver's rig, rifles then pumps: what a process that draws a viewmodel loads ahead.</summary>
	public static IEnumerable<string> ViewmodelScenes(PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		for (int r = 0; r < parts.RifleReceivers.Length; r++)
		{
			yield return ViewmodelScene(PrimaryBuild.Rifle((byte)r, 0, 0, 0, 0), parts);
		}

		for (int r = 0; r < parts.PumpReceivers.Length; r++)
		{
			yield return ViewmodelScene(PrimaryBuild.Pump((byte)r, 0, 0, 0), parts);
		}
	}

	/// <summary>
	/// The clip with the sights up (docs/VIEWMODELS.md §8): a rifle's is its optic's own,
	/// <c>aim_reflex</c>, which puts that optic's line on the line of sight; a pump has one sight.
	/// </summary>
	public static string AimClip(in PrimaryBuild build, PrimaryParts parts) =>
		build.Platform == Platform.Rifle && parts != null && build.Optic < parts.Optics.Length
			? "aim_" + Slug(parts.Optics[build.Optic].Name)
			: "aim";

	/// <summary>A round from the sights: <c>aim_fire_reflex</c>, or a pump's <c>aim_fire</c>.</summary>
	public static string AimFireClip(in PrimaryBuild build, PrimaryParts parts) =>
		build.Platform == Platform.Rifle && parts != null && build.Optic < parts.Optics.Length
			? "aim_fire_" + Slug(parts.Optics[build.Optic].Name)
			: "aim_fire";

	/// <summary>
	/// The parts <paramref name="build"/> is drawn from, receiver first, each after the part it plugs
	/// into, into <paramref name="into"/> (cleared first). False, and nothing listed, for no primary or a
	/// part index the table has not got. It lists what the build names, valid or not: a compact pump
	/// barrel with the full tube lists the tube on the barrel's <c>socket_tube_full</c>, which the model
	/// does not have.
	/// </summary>
	public static bool TryParts(in PrimaryBuild build, PrimaryParts parts, List<ModelPart> into)
	{
		ArgumentNullException.ThrowIfNull(into);
		into.Clear();
		if (parts == null)
		{
			return false;
		}

		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		if (receiver == null || build.Barrel >= parts.Barrels(build.Platform).Length
			|| build.Stock >= parts.Stocks(build.Platform).Length)
		{
			return false;
		}

		string r = Slug(receiver.Name);
		string barrel = $"barrel_{r}_{Slug(parts.Barrels(build.Platform)[build.Barrel].Name)}";
		string stock = "stock_" + Slug(parts.Stocks(build.Platform)[build.Stock].Name);
		switch (build.Platform)
		{
			case Platform.Rifle:
			{
				if (build.Optic >= parts.Optics.Length || build.Magazine >= parts.MagazineNames.Length)
				{
					return false;
				}

				string optic = Slug(parts.Optics[build.Optic].Name);
				into.Add(new ModelPart("receiver_" + r, -1, string.Empty));
				into.Add(new ModelPart(barrel, 0, SocketBarrel));
				into.Add(new ModelPart(stock, 0, SocketStock));
				into.Add(new ModelPart("optic_" + optic, 0, SocketOptic));
				into.Add(new ModelPart($"magazine_{r}_{Slug(parts.MagazineNames[build.Magazine])}", 0, SocketMagazine,
					ModelBone.Magazine));

				// Iron sights are two parts: the aperture on the rail, and a post on the barrel.
				if (build.Optic == PrimaryBuild.OpticIron)
				{
					into.Add(new ModelPart("front_sight", 1, SocketFrontSight));
				}

				return true;
			}

			case Platform.Pump:
			{
				if (build.Tube >= parts.TubeNames.Length)
				{
					return false;
				}

				string tube = parts.TubeNames[build.Tube];
				into.Add(new ModelPart("receiver_" + r, -1, string.Empty));
				into.Add(new ModelPart(barrel, 0, SocketBarrel));
				into.Add(new ModelPart(stock, 0, SocketStock));

				// The tube hangs off the barrel's ring for it, its front there and its back at the receiver.
				into.Add(new ModelPart($"tube_{r}_{Slug(tube)}", 1, SocketTube(tube)));
				into.Add(new ModelPart("forend_" + r, 0, SocketForend, ModelBone.Forend));
				into.Add(new ModelPart("shell_" + r, 0, SocketShell, ModelBone.Shell, viewmodelOnly: true));
				return true;
			}

			default:
				return false;
		}
	}

	/// <summary>
	/// Every build of <paramref name="platform"/> the parts table can name, valid or not: what the
	/// engine checks assemble. A rifle's start mode does not change its model, so each is listed once, in auto.
	/// </summary>
	public static IEnumerable<PrimaryBuild> Every(Platform platform, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		if (platform == Platform.Rifle)
		{
			for (int r = 0; r < parts.RifleReceivers.Length; r++)
			for (int b = 0; b < parts.RifleBarrels.Length; b++)
			for (int s = 0; s < parts.RifleStocks.Length; s++)
			for (int o = 0; o < parts.Optics.Length; o++)
			for (int m = 0; m < parts.MagazineNames.Length; m++)
			{
				yield return PrimaryBuild.Rifle((byte)r, (byte)b, (byte)s, (byte)o, (byte)m);
			}
		}
		else if (platform == Platform.Pump)
		{
			for (int r = 0; r < parts.PumpReceivers.Length; r++)
			for (int b = 0; b < parts.PumpBarrels.Length; b++)
			for (int s = 0; s < parts.PumpStocks.Length; s++)
			for (int t = 0; t < parts.TubeNames.Length; t++)
			{
				yield return PrimaryBuild.Pump((byte)r, (byte)b, (byte)s, (byte)t);
			}
		}
	}

	/// <summary>
	/// A build as its model is: the same parts draw the same weapon, whatever mode it starts in. What a
	/// viewmodel is kept by, so a change of selector does not make another.
	/// </summary>
	public static PrimaryBuild ModelKey(in PrimaryBuild build)
	{
		PrimaryBuild key = build;
		key.StartMode = default;
		return key;
	}
}
