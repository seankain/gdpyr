using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Sim.Demo;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The kit on the wire (docs/LOADOUT_V2.md LR3, #120): a listen host and one client, each its
/// own headless process, the client behind a relay that delays every datagram 40 ± 10 ms each
/// way. Run by <c>scripts/loadout-wire-checks.sh</c> on a copy of the tree with this file added
/// as an autoload; not part of the game.
///
/// <c>LOADOUT_WIRE_CHECK</c> names this process's part, and <c>LOADOUT_WIRE_DIR</c> is the
/// directory the parts keep in step through:
/// <list type="bullet">
/// <item><c>client</c>: joins the ground force and asks for a kit no old form could say — the
/// automatic rifle with two drums (400 spare rounds), four pistol magazines, two grenades, a
/// standard helmet, a light vest and the neck collar — through the widened next-spawn request.
/// Then plays a minute: bursts and reloads of the drum, the pistol emptied and reloaded from
/// its magazines, a grenade, walking and sprinting. Every tick it writes what it predicts —
/// the input tick, both reserves, the grenades, the kit's speed scale, the body's, the rig, the
/// build, the magazine and the stamina meter (docs/ARMOUR_LAYERS.md §7) — to <c>client.csv</c>.</item>
/// <item><c>host</c>: the server. Checks the request arrived whole, equips it as a spawn would,
/// and every tick writes the same for the client's player, against the input tick it has
/// consumed, to <c>host.csv</c>. When the client is done, compares the two by input tick. The
/// minute is recorded into a demo, version 9, which a copy with its version byte set to 8
/// does not open, saying why.</item>
/// <item><c>playback</c>: <c>--playdemo</c> of that demo. The journal re-simulates the client's
/// walk at the speed its v4 record's kit allows, every keyframe.</item>
/// </list>
///
/// One line per fact, <c>PASS</c> or <c>FAIL</c>, and <c>[checks] measured …</c> lines; each
/// process exits with the number of its facts that failed.
/// </summary>
public partial class LoadoutWireChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>The minute of play the issue asks for.</summary>
	private const int PlayTicks = 60 * Second;

	private const string DemoName = "lr3-wire";

	private string _role;
	private string _dir;
	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;
	private StreamWriter _log;
	private int _watched;

	/// <summary>
	/// The kit the client asks for (docs/LOADOUT_V2.md §4.3): what the record has to carry whole.
	/// Its armour is the medium layer (docs/ARMOUR_LAYERS.md §2), which has pieces in five regions.
	/// </summary>
	internal static LoadoutSelection AskedKit()
	{
		var rig = Rig.Of(2, 0, 0, drums: true);
		rig[Rig.W1] = RigItem.Pistol;
		rig[Rig.W2] = RigItem.Pistol;
		rig[Rig.W3] = RigItem.Pistol;
		rig[Rig.W4] = RigItem.Pistol;
		rig[Rig.W5] = RigItem.Grenade;
		rig[Rig.W6] = RigItem.Grenade;
		return ArmourLayers.Wear(new LoadoutSelection
		{
			Build = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
				PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum, FireMode.Auto),
			Rig = rig,
		}, BodyArmourTier.Medium);
	}

	public override void _Ready()
	{
		_role = System.Environment.GetEnvironmentVariable("LOADOUT_WIRE_CHECK");
		_dir = System.Environment.GetEnvironmentVariable("LOADOUT_WIRE_DIR");
		if (string.IsNullOrEmpty(_role) || string.IsNullOrEmpty(_dir))
		{
			SetPhysicsProcess(false);
			return;
		}

		// After the game's own nodes, so a sample is the state this tick left.
		ProcessPhysicsPriority = 1000;
		ProcessMode = ProcessModeEnum.Always;
		_run = _role switch
		{
			"host" => Host(),
			"client" => Client(),
			"playback" => Playback(),
			_ => null,
		};

		if (_run == null)
		{
			GD.PrintErr($"[checks] no such part: {_role}");
			SetPhysicsProcess(false);
			GetTree().Quit(99);
			return;
		}

		GD.Print($"[checks] loadout wire check: {_role}");
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = _run.MoveNext();
			if (_log != null)
			{
				Sample();
			}
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			_log?.Dispose();
			_log = null;
			GD.Print($"[checks] {_role}: {_facts - _failures} of {_facts} facts hold");
			Mark($"finished-{_role}");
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

	private static string F(float v, string format = "0.000") => v.ToString(format, CultureInfo.InvariantCulture);

	private void Mark(string name, string content = "")
	{
		File.WriteAllText(Path.Combine(_dir, name), content);
		GD.Print($"[checks] {_role} marks {name}");
	}

	private bool Has(string name) => File.Exists(Path.Combine(_dir, name));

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

	private static IEnumerable<bool> Hold(string action, int ticks)
	{
		Input.ActionPress(action);
		foreach (bool _ in Wait(ticks)) yield return true;
		Input.ActionRelease(action);
		foreach (bool _ in Wait(2)) yield return true;
	}

	private static IEnumerable<bool> Tap(string action) => Hold(action, 4);

	/// <summary>The input tick the server has consumed of a peer's, read by reflection as CrewVehicleNetChecks reads its queue.</summary>
	private static uint AckOf(int peerId)
	{
		var players = (System.Collections.IDictionary)typeof(PlayerManager)
			.GetField("_players", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			.GetValue(PlayerManager.Instance);
		object player = players[peerId];
		var queue = (ServerInputQueue)player.GetType().GetField("Queue").GetValue(player);
		return queue?.AckTick ?? 0;
	}

	/// <summary>A remote client's jitter buffer: what the server consumed of its frames, and how.</summary>
	private static string QueueStats(int peerId)
	{
		var players = (System.Collections.IDictionary)typeof(PlayerManager)
			.GetField("_players", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			.GetValue(PlayerManager.Instance);
		object player = players[peerId];
		var queue = (ServerInputQueue)player.GetType().GetField("Queue").GetValue(player);
		return queue == null ? "none"
			: $"starved {queue.Starvations}, discarded {queue.Discards}, resynced {queue.Resyncs}, duplicates {queue.Duplicates}, depth {queue.Depth}";
	}

	/// <summary>
	/// One line of what this process holds for the watched player after this tick: the input
	/// tick it stands for, the primary's and the pistol's spare rounds, the grenades, the kit's
	/// speed scale and the body's, the rig, the build, the magazine and the stamina meter.
	/// </summary>
	private void Sample()
	{
		PlayerCombat combat = CombatManager.Instance?.Find(_watched);
		if (combat?.Character == null)
		{
			return;
		}

		uint tick = _role == "host" ? AckOf(_watched) : NetworkManager.Instance.Clock.InputTick;
		WeaponState primary = combat.Weapons[SimConfig.LargeSlot];
		_log.WriteLine(string.Join(",",
			tick.ToString(CultureInfo.InvariantCulture),
			primary.Reserve.ToString(CultureInfo.InvariantCulture),
			combat.Weapons[SimConfig.SidearmSlot].Reserve.ToString(CultureInfo.InvariantCulture),
			combat.Grenades.Count.ToString(CultureInfo.InvariantCulture),
			F(combat.LoadScale, "0.0000"),
			F(combat.Character.MoveSpeedScale, "0.0000"),
			combat.Loadout.Rig.Bits.ToString(CultureInfo.InvariantCulture),
			KitFlags.PackBuildWithPlatform(combat.Loadout.Build).ToString(CultureInfo.InvariantCulture),
			primary.Ammo.ToString(CultureInfo.InvariantCulture),
			combat.Character.Stamina.Amount.ToString(CultureInfo.InvariantCulture)));
	}

	private void StartLog(string name)
	{
		_log = new StreamWriter(Path.Combine(_dir, name), append: false, Encoding.ASCII);
	}

	// ---- the client --------------------------------------------------------------------

	private IEnumerator<bool> Client()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null
			&& NetworkManager.Instance is { Connected: true }, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "connected, in the game, with a character");
		if (_timedOut)
		{
			yield break;
		}

		foreach (bool _ in Wait(30)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		CombatManager.Instance.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;
		Fact(!_timedOut, "on the ground force, alive");
		_watched = local.PeerId;

		// The widened next-spawn request (docs/LOADOUT_V2.md §10.2): the whole kit.
		LoadoutSelection asked = AskedKit();
		CombatManager.Instance.RequestLoadout(asked);
		Mark("client.peer", local.PeerId.ToString(CultureInfo.InvariantCulture));
		foreach (bool _ in Until(() => Has("equipped"), 30 * Second)) yield return true;
		Fact(!_timedOut, "the host equipped the kit asked for");

		// The record brings it: the build, the rig, the armour, and what they come with.
		foreach (bool _ in Until(() => local.Loadout.Build == asked.Build && local.Loadout.Rig == asked.Rig
			&& local.Weapons[SimConfig.LargeSlot].Reserve == 400, 10 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, $"the record v4 says the kit: {WeaponCatalog.Describe(local.Loadout)}");
		Fact(local.Weapons[SimConfig.LargeSlot].Reserve == 400 && local.Weapons[SimConfig.LargeSlot].Ammo == 200,
			$"two drums spare and one loaded: {local.Weapons[SimConfig.LargeSlot].Ammo} + {local.Weapons[SimConfig.LargeSlot].Reserve}");
		Fact(local.Weapons[SimConfig.SidearmSlot].Reserve == 48, $"four pistol magazines spare: {local.Weapons[SimConfig.SidearmSlot].Reserve}");
		Fact(local.Grenades.Count == 2, $"two grenades: {local.Grenades.Count}");
		Fact(local.Armour.Helmet.Tier == BodyArmourTier.Light && local.Armour.Vest.Tier == BodyArmourTier.Medium
			&& local.Armour.Vest.Points == 60 && local.Armour.Neck.Points == 20 && local.Armour.Groin.Points == 20
			&& local.Armour.Legs.Points == 40 && local.Armour.Arms.Tier == BodyArmourTier.None,
			$"the medium layer — a standard helmet, a medium vest, the collar, the groin plate and the thigh guards — full: "
			+ $"{local.Armour.Helmet.Points}, {local.Armour.Vest.Points}, {local.Armour.Neck.Points}, {local.Armour.Groin.Points}, {local.Armour.Legs.Points}");
		Mobility expectedMobility = WeaponCatalog.MobilityOf(asked);
		Fact(local.Mobility == expectedMobility && local.Mobility.Layer == BodyArmourTier.Medium,
			$"the medium layer's sprint and stamina drain: {local.Mobility} (expected {expectedMobility})");
		float expectedScale = Loadout.SpeedScale(Loadout.WeightKg(asked, WeaponCatalog.Parts), WeaponCatalog.ReferenceWeightKg);
		Fact(Mathf.IsEqualApprox(local.LoadScale, expectedScale) && local.LoadScale < 1f,
			$"the speed its v2 weight allows: {F(local.LoadKg, "0.00")} kg, {F(local.LoadScale)} (expected {F(expectedScale)})");

		foreach (bool _ in Wait(Second)) yield return true;
		StartLog("client.csv");
		Mark("playing");
		ulong start = Engine.GetPhysicsFrames();

		// A minute: the drum in bursts and reloads, the pistol emptied and reloaded twice, a
		// grenade, and the legs going the whole while — walking, then sprinting.
		Input.ActionPress("move_forward");
		for (int round = 0; round < 3; round++)
		{
			foreach (bool _ in Hold("fire", 3 * Second)) yield return true;
			foreach (bool _ in Wait(Second / 2)) yield return true;
			foreach (bool _ in Tap("reload")) yield return true;
			foreach (bool _ in Wait(4 * Second)) yield return true;
			Input.ActionPress("sprint");
			foreach (bool _ in Wait(2 * Second)) yield return true;
			Input.ActionRelease("sprint");
		}

		foreach (bool _ in Tap("weapon_sidearm")) yield return true;
		foreach (bool _ in Wait(Second)) yield return true;
		for (int magazine = 0; magazine < 2; magazine++)
		{
			for (int shot = 0; shot < 14; shot++)
			{
				foreach (bool _ in Tap("fire")) yield return true;
				foreach (bool _ in Wait(6)) yield return true;
			}

			foreach (bool _ in Tap("reload")) yield return true;
			foreach (bool _ in Wait(2 * Second)) yield return true;
		}

		Measured($"after the pistol: {local.Weapons[SimConfig.LargeSlot].Ammo} + {local.Weapons[SimConfig.LargeSlot].Reserve} rifle,"
			+ $" {local.Weapons[SimConfig.SidearmSlot].Ammo} + {local.Weapons[SimConfig.SidearmSlot].Reserve} pistol");
		Fact(local.Weapons[SimConfig.LargeSlot].Reserve < 400 && local.Weapons[SimConfig.SidearmSlot].Reserve < 48,
			"the minute spent rifle and pistol spares");

		// A grenade thrown standing still and walked away from, backwards: one off the rig.
		Input.ActionRelease("move_forward");
		foreach (bool _ in Wait(Second)) yield return true;
		foreach (bool _ in Tap("throw_grenade")) yield return true;
		Input.ActionPress("move_backward");
		foreach (bool _ in Wait(3 * Second)) yield return true;
		Input.ActionRelease("move_backward");
		Fact(local.Grenades.Count == 1 && local.IsAlive, $"one grenade thrown, and walked away from: {local.Grenades.Count} left");
		foreach (bool _ in Tap("weapon_large")) yield return true;
		foreach (bool _ in Wait(Second)) yield return true;
		foreach (bool _ in Hold("fire", 2 * Second)) yield return true;

		// Walking first: a sprint starts on a press the walking state sees, and from standing
		// the first tick of a walk is still the idle state's. Held to the end of the minute, the
		// sprint empties the stamina meter and ends there (docs/ARMOUR_LAYERS.md §3.1).
		Input.ActionPress("move_forward");
		foreach (bool _ in Wait(Second / 4)) yield return true;
		Input.ActionPress("sprint");
		while (Engine.GetPhysicsFrames() - start < PlayTicks)
		{
			yield return true;
		}

		Input.ActionRelease("sprint");
		Input.ActionRelease("move_forward");

		// Settle: every prediction acknowledged.
		foreach (bool _ in Wait(2 * Second)) yield return true;
		_log.Dispose();
		_log = null;
		Measured($"after the minute: {local.Weapons[SimConfig.LargeSlot].Ammo} + {local.Weapons[SimConfig.LargeSlot].Reserve} rifle,"
			+ $" {local.Weapons[SimConfig.SidearmSlot].Ammo} + {local.Weapons[SimConfig.SidearmSlot].Reserve} pistol, {local.Grenades.Count} grenades,"
			+ $" alive {local.IsAlive}");
		Mark("played");
		foreach (bool _ in Until(() => Has("finished-host"), 60 * Second)) yield return true;
	}

	// ---- the host ----------------------------------------------------------------------

	private IEnumerator<bool> Host()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance != null, 60 * Second)) yield return true;
		foreach (bool _ in Until(() => Has("client.peer"), 180 * Second)) yield return true;
		Fact(!_timedOut, "the client is in");
		if (_timedOut)
		{
			yield break;
		}

		_watched = int.Parse(File.ReadAllText(Path.Combine(_dir, "client.peer")), CultureInfo.InvariantCulture);
		PlayerCombat player = CombatManager.Instance.Find(_watched);
		LoadoutSelection asked = AskedKit();
		foreach (bool _ in Until(() => player.PendingLoadout.Build == asked.Build, 10 * Second)) yield return true;
		LoadoutSelection pending = player.PendingLoadout;
		Fact(!_timedOut && pending.Build == asked.Build && pending.Rig == asked.Rig && pending.Helmet == asked.Helmet
			&& pending.Armour == asked.Armour && pending.Modules == asked.Modules,
			$"ClientSelectLoadout carried the whole kit: {WeaponCatalog.Describe(pending)}");

		// As a spawn would equip it, now rather than after a death; the minute into a demo.
		Console($"record {DemoName}");
		Fact(PlayerManager.Instance.Recorder != null, "the console's record starts a demo");
		player.Equip(pending);
		Mark("equipped");
		foreach (bool _ in Until(() => Has("playing"), 20 * Second)) yield return true;
		StartLog("host.csv");
		foreach (bool _ in Until(() => Has("played"), 120 * Second)) yield return true;
		Fact(!_timedOut, "the client played its minute");
		_log.Dispose();
		_log = null;
		Console("stoprecord");
		RecordedDemo(player);
		Measured($"the host's view after it: {player.Weapons[SimConfig.LargeSlot].Ammo} + {player.Weapons[SimConfig.LargeSlot].Reserve} rifle,"
			+ $" {player.Weapons[SimConfig.SidearmSlot].Ammo} + {player.Weapons[SimConfig.SidearmSlot].Reserve} pistol, {player.Grenades.Count} grenades");
		Measured($"the client's input queue: {QueueStats(_watched)}");

		Compare();
	}

	private static void Console(string line)
	{
		System.Reflection.MethodInfo submit = typeof(GameConsole).GetMethod("Submit",
			System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
		submit.Invoke(GameConsole.Instance, new object[] { line });
	}

	/// <summary>
	/// The demo the minute went into: version 9, player records 45 bytes (docs/ARMOUR_LAYERS.md
	/// §7); the same bytes with the version 8 do not open, saying why (D34 (a)). Leaves the peer
	/// and the speed its kit allows for the playback.
	/// </summary>
	private void RecordedDemo(PlayerCombat player)
	{
		string file = DemoFiles.Resolve(DemoName, out _, out string error);
		DemoSummary summary = default;
		bool read = false;
		using (Stream stream = file == null ? null : DemoFiles.TryOpen(file, out error))
		{
			read = stream != null && DemoSummary.TryRead(stream, out summary, out error);
		}

		Fact(read && summary.Header.Version == 9 && DemoFormat.Version == 9 && summary.PlayerSnapshots > 0,
			$"the minute is a version-9 demo ({(read ? $"version {summary.Header.Version}, {summary.PlayerSnapshots} player records" : error)})");

		byte[] bytes = file == null ? Array.Empty<byte>() : File.ReadAllBytes(file);
		if (bytes.Length > DemoFormat.MagicBytes)
		{
			bytes[DemoFormat.MagicBytes] = 8;
		}

		using var old = new MemoryStream(bytes);
		bool opened = DemoReader.TryOpen(old, out DemoReader reader, out string reason);
		reader?.Dispose();
		Fact(!opened && reason == "demo format version 8; this build reads 9", $"a version-8 demo is refused: {reason}");

		Mark("demo", string.Join(",", _watched.ToString(CultureInfo.InvariantCulture),
			player.LoadScale.ToString("R", CultureInfo.InvariantCulture)));
	}

	// ---- the playback ------------------------------------------------------------------

	private static DemoPlayback PlaybackOf() =>
		typeof(PlayerManager).GetField("_playback", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			?.GetValue(PlayerManager.Instance) as DemoPlayback;

	/// <summary>A body the playback put up, by peer, read as <see cref="AckOf"/> reads a queue.</summary>
	private static fps_controller BodyOf(int peerId)
	{
		var players = (System.Collections.IDictionary)typeof(PlayerManager)
			.GetField("_players", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
			.GetValue(PlayerManager.Instance);
		object player = players.Contains(peerId) ? players[peerId] : null;
		return player?.GetType().GetField("Character").GetValue(player) as fps_controller;
	}

	private IEnumerator<bool> Playback()
	{
		string[] demo = File.ReadAllText(Path.Combine(_dir, "demo")).Split(',');
		int peer = int.Parse(demo[0], CultureInfo.InvariantCulture);
		float expected = float.Parse(demo[1], CultureInfo.InvariantCulture);
		foreach (bool _ in Until(() => PlaybackOf() != null, 20 * Second)) yield return true;
		DemoPlayback playback = PlaybackOf();
		Fact(playback != null && playback.Simulated, $"--playdemo plays {DemoName}, a journal");
		if (playback == null)
		{
			yield break;
		}

		int samples = 0;
		int wrong = 0;
		float seen = float.NaN;
		while (PlaybackOf() is { Ended: false })
		{
			fps_controller body = BodyOf(peer);
			if (body != null && playback.Tick > playback.Header.StartTick + Second)
			{
				samples++;
				seen = body.MoveSpeedScale;
				if (!Mathf.IsEqualApprox(body.MoveSpeedScale, expected))
				{
					wrong++;
				}
			}

			yield return true;
		}

		Fact(samples > PlayTicks / 2 && wrong == 0,
			$"the journal walks the client at its kit's speed, {F(expected)}, from the v3 record: {samples} ticks, {wrong} otherwise (last {F(seen)})");
	}

	/// <summary>
	/// The two logs, by input tick: for each tick both hold, the host's state after consuming
	/// that frame against the client's after predicting it. The last line for a tick wins on
	/// each side (a server tick that consumed nothing new repeats its ack).
	/// </summary>
	private void Compare()
	{
		Dictionary<uint, string[]> host = Read("host.csv");
		Dictionary<uint, string[]> client = Read("client.csv");
		uint[] both = host.Keys.Where(client.ContainsKey).OrderBy(t => t).ToArray();
		Measured($"{host.Count} host ticks, {client.Count} client ticks, {both.Length} in both");
		Fact(both.Length >= PlayTicks * 3 / 4, $"most of the minute is in both logs ({both.Length} ticks)");

		string[] names = { "tick", "rifle reserve", "pistol reserve", "grenades", "kit speed scale", "body speed scale", "rig", "build", "magazine",
			"stamina meter" };
		float minScale = both.Length == 0 ? 0f : both.Min(t => float.Parse(host[t][5], CultureInfo.InvariantCulture));
		float maxScale = both.Length == 0 ? 0f : both.Max(t => float.Parse(host[t][5], CultureInfo.InvariantCulture));
		Measured($"the body's speed scale over the minute: {F(minScale)} to {F(maxScale)}");
		int reserves = both.Select(t => host[t][1]).Distinct().Count();
		int pistol = both.Select(t => host[t][2]).Distinct().Count();
		Measured($"{reserves} rifle reserves and {pistol} pistol reserves seen");
		Fact(reserves >= 3 && pistol >= 2, "the reserves moved during the minute");

		// The sprints spend the stamina meter and the walks between refill it (docs/ARMOUR_LAYERS.md
		// §3); the last sprint, held to the end of the minute, empties it.
		int leastStamina = both.Length == 0 ? -1 : both.Min(t => int.Parse(host[t][9], CultureInfo.InvariantCulture));
		int staminas = both.Select(t => host[t][9]).Distinct().Count();
		Measured($"the stamina meter over the minute: {staminas} values, the least {leastStamina}");
		Fact(staminas >= 100 && leastStamina == 0, "the sprints spent the stamina meter, the last to empty");

		for (int i = 1; i < names.Length; i++)
		{
			// Where the two differ, in runs of consecutive ticks: a correction the client is
			// told of a round trip late — a frame the server did not get in time, a respawn —
			// is a run; a disagreement the record cannot settle never ends.
			var runs = new List<(uint From, int Length)>();
			int length = 0;
			uint from = 0;
			foreach (uint tick in both)
			{
				if (host[tick][i] != client[tick][i])
				{
					from = length == 0 ? tick : from;
					length++;
				}
				else if (length > 0)
				{
					runs.Add((from, length));
					length = 0;
				}
			}

			bool settled = length == 0;
			if (length > 0)
			{
				runs.Add((from, length));
			}

			int ticks = runs.Sum(r => r.Length);
			int longest = runs.Count == 0 ? 0 : runs.Max(r => r.Length);
			string detail = runs.Count == 0 ? "at every tick both hold"
				: $"but for {ticks} of {both.Length} ticks, in {runs.Count} run(s) of at most {longest}"
					+ $" ({string.Join("; ", runs.Select(r => $"from {r.From}: host {host[r.From][i]}, client {client[r.From][i]}"))})";
			if (i >= 4 && i <= 7)
			{
				// The kit and the speed it allows change only when the server says so; here never.
				Fact(runs.Count == 0, $"host and client agree on the {names[i]} {detail}");
			}
			else
			{
				Fact(settled && longest <= MaxCorrectionTicks,
					$"host and client agree on the {names[i]} {detail}{(settled ? string.Empty : ", and still differ at the end")}");
			}
		}
	}

	/// <summary>
	/// The longest a client may be told late of a change it did not predict: a round trip
	/// through the relay (2 × (40 + 10) ms) and the server's input buffer, with room — half a second.
	/// </summary>
	private const int MaxCorrectionTicks = Second / 2;

	private Dictionary<uint, string[]> Read(string name)
	{
		var rows = new Dictionary<uint, string[]>();
		foreach (string line in File.ReadAllLines(Path.Combine(_dir, name)))
		{
			string[] fields = line.Split(',');
			if (fields.Length == 10 && uint.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint tick)
				&& tick != 0)
			{
				rows[tick] = fields;
			}
		}

		return rows;
	}
}
