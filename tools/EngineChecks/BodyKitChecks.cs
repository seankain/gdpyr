using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Gdpyr.Characters;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The kit on the third-person body (docs/LOADOUT_V2.md §11 LR8, #134: <c>HumanoidRig.Wear</c>), run
/// by <c>scripts/body-kit-checks.sh</c> on a copy of the tree with this file added as an autoload; not
/// part of the game. <c>BODY_KIT_CHECK</c> names the part, <c>BODY_KIT_DIR</c> the directory they share:
/// <list type="bullet">
/// <item><c>host</c>: a listen host (real time) and its own player on the ground force. A client
/// joins; the host records a demo, and gives the client's player kits as the locker's validator
/// gives them (<c>PlayerCombat.ApplyKit</c>) — on the listen host, the client's body wears each
/// exactly: every armour piece in its protection class, every pouch with its item, the build in
/// its hand — and gives its own player kits, the tick of each written down for the client.</item>
/// <item><c>client</c>: the client watches the host's body, drawn from the v3 record, and each kit
/// is on it from the first snapshot at or after the tick the host changed it.</item>
/// <item><c>playback</c>: the demo played back (<c>--playdemo</c>): both bodies wear each kit the
/// recording had, after each change.</item>
/// <item><c>look</c>: a listen host draws three bodies in front of its camera in three kits; with
/// <c>BODY_KIT_SHOTS</c> and a display it photographs them.</item>
/// </list>
/// One line per fact, <c>PASS</c> or <c>FAIL</c>; the process exits with the number that failed.
/// </summary>
public partial class BodyKitChecks : Node
{
	private const int Second = SimConfig.TickRate;
	private const string DemoName = "lr8-body-kit";

	private string _role;
	private string _dir;
	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;

	public override void _Ready()
	{
		_role = System.Environment.GetEnvironmentVariable("BODY_KIT_CHECK");
		_dir = System.Environment.GetEnvironmentVariable("BODY_KIT_DIR");
		_run = _role switch
		{
			"host" when !string.IsNullOrEmpty(_dir) => Host().GetEnumerator(),
			"client" when !string.IsNullOrEmpty(_dir) => Client().GetEnumerator(),
			"playback" when !string.IsNullOrEmpty(_dir) => Playback().GetEnumerator(),
			"look" => Look().GetEnumerator(),
			_ => null,
		};

		if (_run == null)
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		GD.Print($"[checks] body kit check: {_role}");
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
			GD.Print($"[checks] {_role}: {_facts - _failures} of {_facts} facts hold");
			if (!string.IsNullOrEmpty(_dir))
			{
				File.WriteAllText(Path.Combine(_dir, "finished-" + _role), "");
			}

			SetPhysicsProcess(false);
			GetTree().Quit(_failures);
		}
	}

	// ---- plumbing ----------------------------------------------------------------------

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} {_role}: {what}");
	}

	private void Measured(string what) => GD.Print($"[checks] measured {_role}: {what}");

	private static IEnumerable<bool> Wait(int ticks)
	{
		for (int i = 0; i < ticks; i++)
		{
			yield return true;
		}
	}

	private IEnumerable<bool> Until(Func<bool> condition, int maxTicks)
	{
		_timedOut = false;
		int n = 0;
		while (!condition())
		{
			if (n++ >= maxTicks)
			{
				_timedOut = true;
				yield break;
			}

			yield return true;
		}
	}

	private string FilePath(string name) => Path.Combine(_dir, name);

	private static void Console(string line)
	{
		MethodInfo submit = typeof(GameConsole).GetMethod("Submit", BindingFlags.NonPublic | BindingFlags.Instance);
		submit.Invoke(GameConsole.Instance, new object[] { line });
	}

	private static DemoPlayback Playing =>
		typeof(PlayerManager).GetField("_playback", BindingFlags.NonPublic | BindingFlags.Instance)
			?.GetValue(PlayerManager.Instance) as DemoPlayback;

	private static uint NewestSnapshotTick =>
		(uint)(typeof(PlayerManager).GetField("_newestSnapshotTick", BindingFlags.NonPublic | BindingFlags.Instance)
			?.GetValue(PlayerManager.Instance) ?? 0u);

	/// <summary>What a body is drawing, read off its nodes: each piece and its class, each pouch and its item, the build in the hand.</summary>
	private static string Drawn(HumanoidRig body)
	{
		if (body == null)
		{
			return "(no body)";
		}

		var parts = new List<string>();
		foreach (KeyValuePair<string, Node3D> node in body.KitNodes.OrderBy(n => n.Key, StringComparer.Ordinal))
		{
			if (!GodotObject.IsInstanceValid(node.Value) || node.Value.IsQueuedForDeletion())
			{
				continue;
			}

			if (node.Value.HasMeta("class"))
			{
				parts.Add($"{node.Key[4..]}:{node.Value.GetMeta("class").AsInt32()}");
			}
			else if (node.Value.HasMeta("item"))
			{
				parts.Add($"{node.Key["Kit_Pouch_".Length..]}:{(PouchItem)node.Value.GetMeta("item").AsInt32()}");
			}
		}

		WeaponAssembly carried = body.Carried;
		parts.Add(carried != null && GodotObject.IsInstanceValid(carried)
			? $"hand:{Build(carried.Build)}"
			: "hand:none");
		return string.Join(" ", parts);
	}

	/// <summary>What a body should be drawing for <paramref name="kit"/>, in <see cref="Drawn"/>'s words.</summary>
	private static string Expected(in BodyKit kit)
	{
		var parts = new List<string>();
		foreach (BodyPiece piece in BodyKit.Pieces.OrderBy(p => p.ToString(), StringComparer.Ordinal))
		{
			if (kit.ClassOf(piece) > 0)
			{
				parts.Add($"{piece}:{kit.ClassOf(piece)}");
			}
		}

		var pouches = new List<string>();
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			if (kit.HasPouch(slot))
			{
				pouches.Add($"{Rig.SlotName(slot)}:{kit.Pouch(slot)}");
			}
		}

		// Drawn sorts node names: Kit_<Piece> and Kit_Pouch_<slot> together.
		var all = parts.Select(p => ("Kit_" + p.Split(':')[0], p))
			.Concat(pouches.Select(p => ("Kit_Pouch_" + p.Split(':')[0], p)))
			.OrderBy(p => p.Item1, StringComparer.Ordinal)
			.Select(p => p.Item2)
			.ToList();
		all.Add(kit.Build.HasPrimary ? $"hand:{Build(kit.Build)}" : "hand:none");
		return string.Join(" ", all);
	}

	private static string Build(in PrimaryBuild b) =>
		b.Platform == Platform.None ? "none" : $"{b.Platform}/{b.Receiver}/{b.Barrel}/{b.Stock}/{b.Optic}/{b.Magazine}/{b.Tube}";

	/// <summary>The three kits each player is given in turn: armour pieces and classes, rigs and builds that differ in every part.</summary>
	private static LoadoutSelection[] Kits()
	{
		LoadoutSelection heavy = Loadout.DefaultKit;
		heavy.Build = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticMedium, PrimaryBuild.MagazineDrum);
		heavy.Helmet = BodyArmourTier.Heavy;
		heavy.Armour = BodyArmourTier.Heavy;
		heavy.Modules = ArmourModules.All;
		heavy.Rig = Rig.Of(RigItem.Primary, RigItem.Primary, RigItem.Grenade, RigItem.Grenade, RigItem.Pistol, RigItem.Empty,
			RigItem.Empty, RigItem.Empty, RigItem.Empty, RigItem.Pistol);

		LoadoutSelection hesh = Loadout.DefaultKit;
		hesh.Build = PrimaryBuild.Hesh;
		hesh.Helmet = BodyArmourTier.None;
		hesh.Armour = BodyArmourTier.Medium;
		hesh.Modules = ArmourModules.Groin | ArmourModules.Neck;
		hesh.Rig = Rig.Of(RigItem.Primary, RigItem.Primary, RigItem.Primary, RigItem.Empty, RigItem.Grenade);

		LoadoutSelection marksman = Loadout.DefaultKit;
		marksman.Build = PrimaryBuild.Marksman;
		marksman.Helmet = BodyArmourTier.Light;
		marksman.Armour = BodyArmourTier.Light;
		marksman.Modules = ArmourModules.Arms | ArmourModules.Legs;
		return new[] { heavy, hesh, marksman };
	}

	private static HumanoidRig BodyOf(PlayerCombat combat) => combat?.Character?.Humanoid;

	// ---- host ------------------------------------------------------------------------

	private IEnumerable<bool> Host()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 60 * Second)) yield return true;
		CombatManager manager = CombatManager.Instance;
		PlayerCombat me = manager.Local;
		manager.RequestTeam(Team.GroundForce);
		PlayerCombat client = null;
		foreach (bool _ in Until(() =>
		{
			for (int i = 0; i < manager.PlayerCount; i++)
			{
				PlayerCombat p = manager.PlayerAt(i);
				if (p != null && p != me && p.IsAlive && p.Team == Team.GroundForce)
				{
					client = p;
					return me.IsAlive;
				}
			}

			return false;
		}, 300 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut && client != null, "the host and a client on the ground force, alive");
		if (client == null)
		{
			yield break;
		}

		foreach (bool _ in Wait(Second)) yield return true;
		Fact(Drawn(BodyOf(client)) == Expected(BodyKit.Of(client.Loadout)),
			$"the client's body wears its spawn kit on the host: {Drawn(BodyOf(client))}");

		Console($"record {DemoName}");
		Fact(PlayerManager.Instance.Recorder != null, "the console's record starts a demo");
		foreach (bool _ in Wait(Second)) yield return true;

		var changes = new List<string>();
		LoadoutSelection[] kits = Kits();
		for (int i = 0; i < kits.Length; i++)
		{
			// The client's kit, as the locker's validator applies it; drawn by the host within a frame.
			client.ApplyKit(kits[i]);
			uint at = NetworkManager.Instance.Tick;
			changes.Add($"{at} {client.PeerId} {i}");
			foreach (bool _ in Wait(3)) yield return true;
			BodyKit want = BodyKit.Of(client.Loadout);
			string drawn = Drawn(BodyOf(client));
			Fact(drawn == Expected(want), $"kit {i + 1} on the client's body, on the listen host: {drawn}"
				+ (drawn == Expected(want) ? "" : $" (expected {Expected(want)})"));

			if (i == 0)
			{
				CarriedInHand(BodyOf(client));
			}

			// The host's own, which only the client draws.
			me.ApplyKit(kits[(i + 1) % kits.Length]);
			at = NetworkManager.Instance.Tick;
			changes.Add($"{at} {me.PeerId} {(i + 1) % kits.Length}");
			File.AppendAllText(FilePath("host-changes"), $"{at} {(i + 1) % kits.Length}\n");
			Measured($"the host took kit {(i + 1) % kits.Length + 1} at tick {at}");
			foreach (bool _ in Wait(2 * Second)) yield return true;
		}

		Console("stoprecord");
		Fact(PlayerManager.Instance.Recorder == null, "the console's stoprecord closes the demo");
		File.WriteAllLines(FilePath("changes"), changes);
		File.WriteAllText(FilePath("host-done"), "");
		foreach (bool _ in Until(() => File.Exists(FilePath("finished-client")), 60 * Second)) yield return true;
	}

	/// <summary>The build in the body's right hand: its weapon's origin by the wrist.</summary>
	private void CarriedInHand(HumanoidRig body)
	{
		Skeleton3D skeleton = body?.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
		int hand = skeleton?.FindBone("hand_r") ?? -1;
		if (hand < 0 || body.Carried == null)
		{
			Fact(false, "the build is carried in the right hand");
			return;
		}

		Vector3 handAt = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(hand).Origin;
		float apart = handAt.DistanceTo(body.Carried.GlobalPosition);
		Fact(apart < 0.5f && body.Carried.GetParent() is BoneAttachment3D { BoneName: "hand_r" },
			$"the build is carried in the right hand while it is up (its origin {apart:0.00} m from the wrist)");
	}

	// ---- client ----------------------------------------------------------------------

	private IEnumerable<bool> Client()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null
			&& NetworkManager.Instance is { Connected: true }, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "connected, in the game");
		foreach (bool _ in Wait(30)) yield return true;
		CombatManager manager = CombatManager.Instance;
		PlayerCombat local = manager.Local;
		manager.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;
		Fact(!_timedOut, "on the ground force, alive");

		PlayerCombat host = null;
		foreach (bool _ in Until(() =>
		{
			for (int i = 0; i < manager.PlayerCount; i++)
			{
				PlayerCombat p = manager.PlayerAt(i);
				if (p != null && p != local && p.IsAlive)
				{
					host = p;
					return true;
				}
			}

			return false;
		}, 20 * Second))
		{
			yield return true;
		}

		Fact(host != null, "the host's player is here");
		if (host == null)
		{
			yield break;
		}

		// Every frame: when the record's kit for the host changes, the newest snapshot's tick; when what
		// its body draws changes, how many frames after.
		var seen = new List<(string Drawn, uint Tick, int Frames)>();
		BodyKit recorded = BodyKit.Of(host.Loadout);
		string last = Drawn(BodyOf(host));
		Measured($"the host's body at the start: {last}");
		uint recordTick = 0;
		int recordFrame = -1;
		int frames = 0;
		while (seen.Count < 3 && frames++ < 40 * Second)
		{
			BodyKit now = BodyKit.Of(host.Loadout);
			if (now != recorded)
			{
				recorded = now;
				recordTick = NewestSnapshotTick;
				recordFrame = frames;
			}

			string drawn = Drawn(BodyOf(host));
			if (drawn != last)
			{
				seen.Add((drawn, recordTick, frames - recordFrame));
				last = drawn;
			}

			yield return true;
		}

		foreach (bool _ in Until(() => File.Exists(FilePath("host-done")), 60 * Second)) yield return true;
		string[] changes = File.Exists(FilePath("host-changes")) ? File.ReadAllLines(FilePath("host-changes")) : Array.Empty<string>();
		LoadoutSelection[] kits = Kits();
		var lags = new List<long>();
		var late = new List<int>();
		int matched = 0;
		for (int i = 0; i < Math.Min(seen.Count, changes.Length); i++)
		{
			string[] parts = changes[i].Split(' ');
			uint at = uint.Parse(parts[0], CultureInfo.InvariantCulture);
			int kit = int.Parse(parts[1], CultureInfo.InvariantCulture);
			string want = Expected(BodyKit.Of(WeaponCatalog.Sanitize(kits[kit])));
			matched += seen[i].Drawn == want ? 1 : 0;
			lags.Add((long)seen[i].Tick - at);
			late.Add(seen[i].Frames);
			Measured($"the host's kit {kit + 1}, changed at tick {at}: in the record from the snapshot of tick {seen[i].Tick}, "
				+ $"on the body {seen[i].Frames} frame(s) later: {seen[i].Drawn}" + (seen[i].Drawn == want ? "" : $" (expected {want})"));
		}

		Fact(seen.Count == 3 && matched == 3, $"the host's body wears each of its three kits on the client, from the record ({matched} of {seen.Count})");
		Fact(lags.Count == 3 && lags.All(l => l >= 0 && l <= SimConfig.SnapshotIntervalTicks) && late.All(f => f >= 0 && f <= 1),
			$"each from the first snapshot at or after the change: the snapshot's tick less the change's, {string.Join(", ", lags)} "
			+ $"(a snapshot every {SimConfig.SnapshotIntervalTicks} ticks); on the body {string.Join(", ", late)} frame(s) after the record");
	}

	// ---- playback --------------------------------------------------------------------

	private IEnumerable<bool> Playback()
	{
		string[] changes = File.Exists(FilePath("changes")) ? File.ReadAllLines(FilePath("changes")) : Array.Empty<string>();
		Fact(changes.Length == 6, $"the host's record of the six kit changes is read ({changes.Length})");
		foreach (bool _ in Until(() => Playing != null, 60 * Second)) yield return true;
		Fact(Playing != null, $"--playdemo plays {DemoName}");
		if (Playing == null)
		{
			yield break;
		}

		LoadoutSelection[] kits = Kits();
		var due = changes.Select(line => line.Split(' '))
			.Select(p => (Tick: uint.Parse(p[0], CultureInfo.InvariantCulture), Peer: int.Parse(p[1], CultureInfo.InvariantCulture),
				Kit: int.Parse(p[2], CultureInfo.InvariantCulture)))
			.ToList();
		int seen = 0;
		var lines = new List<string>();
		foreach ((uint tick, int peer, int kit) in due)
		{
			// A little after the change: the next snapshot in the file carries it.
			uint check = tick + (uint)(SimConfig.SnapshotIntervalTicks * 3);
			foreach (bool _ in Until(() => Playing is not { } p || p.Ended || p.Tick >= check, 60 * Second)) yield return true;
			fps_controller puppet = PlayerManager.Instance.CharacterOf(peer);
			string drawn = Drawn(puppet?.Humanoid);
			string want = Expected(BodyKit.Of(WeaponCatalog.Sanitize(kits[kit])));
			seen += drawn == want ? 1 : 0;
			lines.Add($"peer {peer} at tick {check}: {drawn}{(drawn == want ? "" : $" (expected {want})")}");
			Measured(lines[^1]);
		}

		Fact(due.Count > 0 && seen == due.Count,
			$"played back, each body wears each kit the recording had, a few ticks after each change ({seen} of {due.Count})");
	}

	// ---- look ------------------------------------------------------------------------

	private IEnumerable<bool> Look()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 60 * Second)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		CombatManager.Instance.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.IsAlive, 10 * Second)) yield return true;
		fps_controller me = local.Character;
		var site = new Vector3(40f, 0.6f, 50f);
		me.Teleport(new Transform3D(Basis.Identity, site));
		PlayerManager.Instance.GetNode<LocalInputSampler>("LocalInputSampler").Align(0f, -0.08f);
		foreach (bool _ in Wait(10)) yield return true;

		LoadoutSelection[] kits = Kits();
		var bodies = new List<HumanoidRig>();
		var expected = new List<string>();
		for (int i = 0; i < 3; i++)
		{
			// Ahead of the camera, facing it, a metre and a half apart, aiming.
			var source = new BodyKitPoseSource { Name = $"LookBody{i}" };
			GetTree().Root.AddChild(source);
			source.GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi + ((i - 1) * 0.5f)),
				site + new Vector3((i - 1) * 1.25f, -0.6f, -3.4f));
			HumanoidRig body = HumanoidRig.Instantiate();
			body.Name = "Body";
			source.AddChild(body);
			body.Fit(2f);
			BodyKit kit = BodyKit.Of(WeaponCatalog.Sanitize(kits[i]));
			body.Wear(kit);
			bodies.Add(body);
			expected.Add(Expected(kit));
		}

		foreach (bool _ in Wait(30)) yield return true;
		int matched = bodies.Zip(expected).Count(p => Drawn(p.First) == p.Second);
		Fact(matched == 3, $"three bodies in front of the camera wear their three kits ({matched} of 3)");
		foreach (HumanoidRig body in bodies)
		{
			Measured($"{body.GetParent().Name}: {Drawn(body)}");
		}

		string shots = System.Environment.GetEnvironmentVariable("BODY_KIT_SHOTS");
		if (!string.IsNullOrEmpty(shots) && DisplayServer.GetName() != "headless")
		{
			foreach (bool _ in Wait(20)) yield return true;
			Image image = GetViewport().GetTexture()?.GetImage();
			if (image != null && !image.IsEmpty())
			{
				string path = Path.Combine(shots, "body-kits.png");
				image.SavePng(path);
				Measured($"saved {path}");
			}
		}
	}
}

/// <summary>A body that stands still, aiming: what <see cref="BodyKitChecks"/>' <c>look</c> part draws its kits on.</summary>
public partial class BodyKitPoseSource : Node3D, IHumanoidPoseSource
{
	public BodyPose ReadPose() => new() { Aiming = true };
}
