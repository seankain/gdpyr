using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The pause menu's "Quit to main menu" (docs/LAN.md §4.3), run by <c>scripts/menu-return-checks.sh</c>
/// on a copy of the tree with this file added as an autoload; not part of the game. Three
/// processes, each a phase:
///
/// <list type="bullet">
/// <item><c>practice</c> — a launch with no flags, in a window: the menu's Practice offline, the
/// ground force, Escape and the pause menu's two quits; Quit to main menu brings the menu back with
/// every one of the round's autoloads a new node in the old one's place, the old ones freed, the
/// map gone, nothing paused and nothing of the round left; a second Practice offline plays a round
/// with the first one's players, barracks and lockers, neither doubled nor missing; the
/// strategist's chair leaves the same way.</item>
/// <item><c>host</c> — <c>--listen</c>, headless: a client joins; Quit to main menu shows the menu
/// rather than passing through it, keeps the launch's port and drops the client; the menu's Host…
/// and Start bind that port again, and the client joins the second round; when it leaves, the host
/// sees it go within a second or two rather than when the link times out.</item>
/// <item><c>client</c> — <c>--client</c>, headless: hears the host leave within a second or two;
/// Quit to main menu leaves the server's port behind; the menu's address box joins the host's
/// second round; Quit to main menu again.</item>
/// </list>
///
/// The two headless phases share a file (<c>MENU_RETURN_SYNC</c>) for the wall-clock time each
/// side left at. A window's buttons are clicked; a headless window is never entered by the
/// pointer, so there a button is pressed by its signal. One line per fact, <c>PASS</c> or
/// <c>FAIL</c>; the process exits with the number that failed.
/// </summary>
public partial class MenuReturnChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>How soon the other end must hear a side leave: well inside ENet's five seconds at the least for a link gone silent.</summary>
	private const long HeardWithinMilliseconds = 2500;

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;
	private bool _abort;
	private string _phase;
	private string _sync;

	/// <summary>The port the launch named: the host's own, or the client's server's.</summary>
	private int _launchPort;

	/// <summary>The root's children as this, the last autoload, is readied: the order a new process has, before its scene.</summary>
	private List<string> _rootOrder;

	/// <summary>The tick the last round was entered on, with a character.</summary>
	private uint _enteredAt;

	public override void _Ready()
	{
		_phase = System.Environment.GetEnvironmentVariable("MENU_RETURN_CHECK");
		if (_phase is not ("practice" or "host" or "client"))
		{
			SetPhysicsProcess(false);
			return;
		}

		_sync = System.Environment.GetEnvironmentVariable("MENU_RETURN_SYNC");
		_launchPort = Bootstrap.Options.Port;
		// Up to this node: the root's children are readied together, the main scene among
		// them, once the last autoload is in.
		_rootOrder = GetTree().Root.GetChildren().Take(GetIndex() + 1).Select(child => child.Name.ToString()).ToList();
		ProcessMode = ProcessModeEnum.Always;
		_run = _phase switch
		{
			"practice" => Practice(),
			"host" => Host(),
			_ => Client(),
		};
		GD.Print($"[checks] menu return check: {_phase}");
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = !_abort && _run.MoveNext();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			GD.Print($"[checks] {_phase}: {_facts - _failures} of {_facts} facts hold");
			SetPhysicsProcess(false);
			GetTree().Quit(_failures);
		}
	}

	// ---- practice ------------------------------------------------------------------------

	private IEnumerator<bool> Practice()
	{
		foreach (bool _ in MenuUp("a launch with no flags")) yield return true;
		if (_abort) yield break;

		foreach (bool _ in Push(MenuButton("Practice offline"))) yield return true;
		foreach (bool _ in OnTheGround("the first practice round")) yield return true;
		if (_abort) yield break;

		uint firstEnteredAt = _enteredAt;
		foreach (bool _ in Wait(3 * Second)) yield return true;
		Round first = Round.Now();
		Measured($"the first round, 3 s on the ground: {first}");
		Fact(first.Players > 1 && first.Barracks > 0 && first.Lockers > 0,
			$"the first round has bots, barracks and lockers: {first}");

		foreach (bool _ in LeaveForMenu("the first practice round", LaunchOptions.DefaultPort)) yield return true;
		if (_abort) yield break;

		foreach (bool _ in Push(MenuButton("Practice offline"))) yield return true;
		foreach (bool _ in OnTheGround("the second practice round")) yield return true;
		if (_abort) yield break;

		Fact(_enteredAt <= firstEnteredAt + Second,
			$"its clock starts again: entered on tick {_enteredAt}, the first round on {firstEnteredAt}, which ended on {first.Tick}");
		uint startedAt = NetworkManager.Instance.Tick;
		foreach (bool _ in Wait(3 * Second)) yield return true;
		Round second = Round.Now();
		Measured($"the second round, 3 s on the ground: {second}");
		Fact(second.Players == first.Players && second.Barracks == first.Barracks && second.Lockers == first.Lockers,
			$"the second round has the first one's players, barracks and lockers, none doubled or missing: {second} against {first}");
		Fact(second.Tick >= startedAt + (2 * Second), $"its clock runs: tick {startedAt} to {second.Tick} in 3 s");
		Fact(CombatManager.Instance.Local is { IsAlive: true, Team: Team.GroundForce }, "the player is alive on the ground force");

		// The strategist's chair: the first-person rig is hidden and its pause menu is still Escape's.
		CombatManager.Instance.RequestTeam(Team.Strategist);
		foreach (bool _ in Until(() => CombatManager.Instance?.Local?.Team == Team.Strategist, 20 * Second)) yield return true;
		Fact(!_timedOut, "in the strategist's chair");
		foreach (bool _ in Wait(Second)) yield return true;

		foreach (bool _ in LeaveForMenu("the strategist's chair", LaunchOptions.DefaultPort)) yield return true;
	}

	// ---- a listen host and its client ---------------------------------------------------

	private IEnumerator<bool> Host()
	{
		foreach (bool _ in OnTheGround("the listen host's first round")) yield return true;
		if (_abort) yield break;

		foreach (bool _ in Until(() => PlayerManager.Instance?.RemotePeerCount == 1, 120 * Second)) yield return true;
		Fact(!_timedOut, "the client has joined the first round");
		if (_timedOut) yield break;

		foreach (bool _ in Wait(2 * Second)) yield return true;
		Note("host-left");
		foreach (bool _ in LeaveForMenu("the listen host", _launchPort)) yield return true;
		if (_abort) yield break;

		// Hosted again from the menu, on the port the launch named.
		foreach (bool _ in Push(MenuButton("Host…"))) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		foreach (bool _ in Push(MenuButton("Start"))) yield return true;
		foreach (bool _ in OnTheGround("the listen host's second round, hosted from the menu")) yield return true;
		if (_abort) yield break;

		Fact(NetworkManager.Instance is { IsServer: true, HasStarted: true }, "it is the authority again, on the port it listened on before");

		foreach (bool _ in Until(() => PlayerManager.Instance?.RemotePeerCount == 1, 180 * Second)) yield return true;
		Fact(!_timedOut, "the client has joined the second round");
		if (_timedOut) yield break;

		foreach (bool _ in Until(() => PlayerManager.Instance?.RemotePeerCount == 0, 120 * Second)) yield return true;
		Fact(!_timedOut, "the client has left the second round");
		if (!_timedOut)
		{
			long heard = Heard("client-left");
			Fact(heard >= 0 && heard < HeardWithinMilliseconds,
				$"the client's leaving reaches the host in {heard} ms, not when the link times out");
		}

		foreach (bool _ in Wait(Second)) yield return true;
		Fact(Session.InGame && NetworkManager.Instance is { IsServer: true }, "the host's round goes on without the client");
	}

	private IEnumerator<bool> Client()
	{
		foreach (bool _ in OnTheGround("the client's first round")) yield return true;
		if (_abort) yield break;

		foreach (bool _ in Until(() => NetworkManager.Instance is { Connected: false }, 180 * Second)) yield return true;
		Fact(!_timedOut, "the host's leaving drops the client");
		if (_timedOut) yield break;

		long heard = Heard("host-left");
		Fact(heard >= 0 && heard < HeardWithinMilliseconds, $"the host's leaving reaches the client in {heard} ms, not when the link times out");

		foreach (bool _ in LeaveForMenu("the dropped client", LaunchOptions.DefaultPort)) yield return true;
		if (_abort) yield break;

		// The menu's address box, tried until the host is listening again: each try waits for
		// its answer, which for a port nobody is on yet is the transport giving up.
		bool joined = false;
		for (int attempt = 0; attempt < 30 && !joined; attempt++)
		{
			if (GetTree().CurrentScene is not MainMenu menu || Find<LineEdit>(menu) is not { } address)
			{
				break;
			}

			address.Text = $"127.0.0.1:{_launchPort}";
			foreach (bool _ in Push(MenuButton("Connect"))) yield return true;
			foreach (bool _ in Until(() => Session.InGame || MenuButton("Connect") is { Disabled: false }, 120 * Second)) yield return true;
			joined = Session.InGame;
			if (_timedOut)
			{
				break;
			}

			if (!joined)
			{
				Measured($"try {attempt + 1}: no answer yet");
				foreach (bool _ in Wait(Second)) yield return true;
			}
		}

		Fact(joined, "the menu's address box joins the host's second round");
		if (!joined) yield break;

		foreach (bool _ in OnTheGround("the client's second round")) yield return true;
		if (_abort) yield break;

		Fact(NetworkManager.Instance is { IsClient: true, Connected: true }, "connected to the host again");
		foreach (bool _ in Wait(2 * Second)) yield return true;
		Note("client-left");
		foreach (bool _ in LeaveForMenu("the client, from the second round", LaunchOptions.DefaultPort)) yield return true;
	}

	// ---- the steps ---------------------------------------------------------------------

	private IEnumerable<bool> MenuUp(string what)
	{
		foreach (bool _ in Until(() => GetTree().CurrentScene is MainMenu && MenuButton("Practice offline") != null, 30 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, $"{what}: the main menu is up");
		_abort |= _timedOut;
		foreach (bool _ in Wait(10)) yield return true;
	}

	/// <summary>In a round with a character, then on the ground force and alive, as anybody who has answered the role menu.</summary>
	private IEnumerable<bool> OnTheGround(string what)
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 120 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, $"{what}: in the game, with a character");
		if (_timedOut)
		{
			_abort = true;
			yield break;
		}

		_enteredAt = NetworkManager.Instance?.Tick ?? 0;
		foreach (bool _ in Wait(30)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		CombatManager.Instance.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 30 * Second)) yield return true;
		Fact(!_timedOut, $"{what}: on the ground force, alive");
		_abort |= _timedOut;
	}

	/// <summary>
	/// Escape, the pause menu's Quit to main menu, and everything that should then be true of a
	/// process that has just come back to the menu.
	/// </summary>
	private IEnumerable<bool> LeaveForMenu(string what, int port)
	{
		Window root = GetTree().Root;
		var before = Autoloads.Round.Select(name => root.GetNode(name)).Select(n => (n.Name.ToString(), n.GetInstanceId(), n.GetIndex())).ToList();
		Node world = GetTree().CurrentScene;
		ulong worldId = world?.GetInstanceId() ?? 0;

		foreach (bool _ in Press(Key.Escape)) yield return true;
		PauseMenu pause = Find<PauseMenu>(root);
		Fact(pause is { Visible: true } && GetTree().Paused, $"{what}: Escape brings up the pause menu, paused");
		Button toMenu = pause == null ? null : FindButton(pause, "Quit to main menu");
		Button toDesktop = pause == null ? null : FindButton(pause, "Quit to desktop");
		Fact(toMenu is { Disabled: false } && toDesktop is { Disabled: false }, $"{what}: it offers Quit to main menu and Quit to desktop");
		if (toMenu == null)
		{
			_abort = true;
			yield break;
		}

		foreach (bool _ in Push(toMenu)) yield return true;
		foreach (bool _ in Until(() => GetTree().CurrentScene is MainMenu && MenuButton("Practice offline") != null, 10 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, $"{what}: Quit to main menu brings up the main menu, built rather than passed through");
		if (_timedOut)
		{
			_abort = true;
			yield break;
		}

		foreach (bool _ in Wait(2)) yield return true;

		// The round's autoloads: new nodes, in the old ones' places, under their names.
		for (int i = 0; i < before.Count; i++)
		{
			(string name, ulong id, int index) = before[i];
			Node now = root.GetNodeOrNull(name);
			Fact(now != null && now.GetInstanceId() != id && now.GetIndex() == index && now.Name.ToString() == name,
				$"{what}: /root/{name} is a new node at child {index}, where the old one was: now {(now == null ? "none" : $"#{now.GetIndex()}")}");
			Fact(!GodotObject.IsInstanceIdValid(id), $"{what}: the old {name} is freed");
		}

		Fact(NetworkManager.Instance == root.GetNodeOrNull(nameof(NetworkManager))
			&& CombatManager.Instance == root.GetNodeOrNull(nameof(CombatManager))
			&& UnitManager.Instance == root.GetNodeOrNull(nameof(UnitManager))
			&& EmplacementManager.Instance == root.GetNodeOrNull(nameof(EmplacementManager))
			&& CrewVehicleManager.Instance == root.GetNodeOrNull(nameof(CrewVehicleManager))
			&& PlayerManager.Instance == root.GetNodeOrNull(nameof(PlayerManager)),
			$"{what}: every manager's Instance is its new node");

		List<string> order = RootOrder();
		Fact(order.SequenceEqual(_rootOrder) && root.GetChild(root.GetChildCount() - 1) is MainMenu,
			$"{what}: the root's children are a new process's, then the menu: {string.Join(", ", order)}, {root.GetChild(root.GetChildCount() - 1).Name} (a new process: {string.Join(", ", _rootOrder)})");

		// The map, and nothing of the round.
		Fact(!GodotObject.IsInstanceIdValid(worldId) && GetTree().GetNodesInGroup("player_spawn").Count == 0,
			$"{what}: the map is gone");
		Fact(!GetTree().Paused && Session.Phase == SessionPhase.Menu && Input.MouseMode == Input.MouseModeEnum.Visible && !InputFocus.Menu,
			$"{what}: not paused, the menu's phase, the pointer free: paused {GetTree().Paused}, {Session.Phase}, {Input.MouseMode}");
		Fact(NetworkManager.Instance is { HasStarted: false, Mode: LaunchMode.Offline, Tick: 0, Connected: false }
			&& Multiplayer.MultiplayerPeer is OfflineMultiplayerPeer,
			$"{what}: no link and no clock: {NetworkManager.Instance?.Mode}, tick {NetworkManager.Instance?.Tick}, peer {Multiplayer.MultiplayerPeer?.GetClass()}");
		Fact(PlayerManager.Instance is { PlayerCount: 0, IsSpectating: false, Playback: null, Recorder: null, Bots: null, SpawnPointCount: 0 },
			$"{what}: no players, bots, spawn points or demo");
		Fact(CombatManager.Instance is { Local: null, PlayerCount: 0, LiveProjectiles: 0 } combat && combat.Match.Phase == RoundPhase.Warmup,
			$"{what}: no round, no players and nothing in the air");
		Fact(UnitManager.Instance is { SlotCount: 0, BarracksCount: 0, UnitsProduced: 0 }, $"{what}: no units and no barracks");
		Fact(EmplacementManager.Instance is { LockerCount: 0, MountedGuns: 0, CarriedItems: 0 }, $"{what}: no lockers and no guns");
		Fact(Enumerable.Range(0, SimConfig.MaxCrewVehicles).All(slot => CrewVehicleManager.Instance?.VehicleAt(slot) == null),
			$"{what}: no crew vehicles");
		Fact(Find<PauseMenu>(root) == null && Find<fps_controller>(root) == null, $"{what}: no character and no pause menu");

		// What the menu works from.
		Fact(Bootstrap.Options.Mode == LaunchMode.Offline && Bootstrap.Options.PlayDemo == null && !Bootstrap.Options.Practice
			&& !Bootstrap.Options.Spectate && Bootstrap.Options.Port == port,
			$"{what}: the options are a launch with no flags, on port {port}: {Bootstrap.Options}, port {Bootstrap.Options.Port}");
		Fact(Session.Map.Id == MapCatalog.Default.Id && Session.Host == null && Session.Document == null,
			$"{what}: the catalog's default map and no host settings: {Session.Map}");
		Fact(new[] { "Practice offline", "Host…", "Watch the bots", "Connect", "Quit" }.All(text => MenuButton(text) is { Disabled: false }),
			$"{what}: the menu's buttons are there and on");
	}

	// ---- plumbing ----------------------------------------------------------------------

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} {_phase}: {what}");
	}

	private void Measured(string what) => GD.Print($"[checks] measured {_phase}: {what}");

	private List<string> RootOrder()
	{
		Window root = GetTree().Root;
		var names = new List<string>();
		for (int i = 0; i < root.GetChildCount() - 1; i++)
		{
			names.Add(root.GetChild(i).Name);
		}

		return names;
	}

	private Button MenuButton(string text) => GetTree().CurrentScene is MainMenu menu ? FindButton(menu, text) : null;

	/// <summary>A button pressed: clicked where there is a window to click in, by its signal where there is not.</summary>
	private static IEnumerable<bool> Push(Button button)
	{
		if (button == null)
		{
			yield break;
		}

		if (DisplayServer.GetName() == "headless")
		{
			button.EmitSignal(BaseButton.SignalName.Pressed);
			yield return true;
			yield break;
		}

		Vector2 at = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
		Input.WarpMouse(at);
		Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });
		foreach (bool _ in Wait(2)) yield return true;
		Input.ParseInputEvent(new InputEventMouseButton
		{
			ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at, Factor = 1f, ButtonMask = MouseButtonMask.Left,
		});
		foreach (bool _ in Wait(2)) yield return true;
		Input.ParseInputEvent(new InputEventMouseButton
		{
			ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at, Factor = 1f,
		});
		foreach (bool _ in Wait(3)) yield return true;
	}

	/// <summary>Writes when this side did something, for the other process to measure against.</summary>
	private void Note(string what)
	{
		if (!string.IsNullOrEmpty(_sync))
		{
			File.AppendAllText(_sync, $"{what} {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}\n");
		}
	}

	/// <summary>How long ago the other process noted <paramref name="what"/>, in milliseconds; −1 when it has not.</summary>
	private long Heard(string what)
	{
		if (string.IsNullOrEmpty(_sync) || !File.Exists(_sync))
		{
			return -1;
		}

		long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		foreach (string line in File.ReadAllLines(_sync).Reverse())
		{
			string[] parts = line.Split(' ');
			if (parts.Length == 2 && parts[0] == what && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at))
			{
				return now - at;
			}
		}

		return -1;
	}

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

	/// <summary>A key pressed and released, as a keyboard sends it.</summary>
	private static IEnumerable<bool> Press(Key key)
	{
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });
		yield return true;
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false });
		yield return true;
	}

	private static T Find<T>(Node root) where T : Node
	{
		if (root is T found)
		{
			return found;
		}

		foreach (Node child in root.GetChildren())
		{
			T inside = Find<T>(child);
			if (inside != null)
			{
				return inside;
			}
		}

		return null;
	}

	private static Button FindButton(Node root, string text)
	{
		if (root is Button button && button.Text == text)
		{
			return button;
		}

		foreach (Node child in root.GetChildren())
		{
			Button inside = FindButton(child, text);
			if (inside != null)
			{
				return inside;
			}
		}

		return null;
	}

	/// <summary>What a round has on the field at a moment: what two rounds started the same way should agree on.</summary>
	private readonly record struct Round(int Players, int Barracks, int Lockers, int Units, uint Tick)
	{
		public static Round Now() => new(
			PlayerManager.Instance?.PlayerCount ?? -1,
			UnitManager.Instance?.BarracksCount ?? -1,
			EmplacementManager.Instance?.LockerCount ?? -1,
			UnitManager.Instance?.SlotCount ?? -1,
			NetworkManager.Instance?.Tick ?? 0);

		public override string ToString() =>
			$"{Players} players, {Barracks} barracks, {Lockers} lockers, {Units} units, tick {Tick}";
	}
}
