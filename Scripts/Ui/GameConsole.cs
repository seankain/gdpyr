using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gdpyr.Bots;
using Gdpyr.Core;
using Gdpyr.Effects;
using Gdpyr.Net;
using Gdpyr.Sim.AiDebug;
using Gdpyr.Sim.Demo;
using Gdpyr.Ui.Spectator;
using Godot;

namespace Gdpyr.Ui;

/// <summary>
/// The drop-down console, on <c>~</c> (docs/DEMOS.md §3).
///
/// Sixth autoload, and the only one that is not part of the simulation: it exists
/// at the main menu and in the map alike, because <c>playdemo</c> is a thing you
/// ask for before there is a round and <c>record</c> is a thing you ask for during
/// one.
///
/// It owns no commands of its own beyond <c>help</c>, <c>clear</c>, <c>echo</c> and
/// <c>quit</c>. What a command *means* is a
/// <see cref="ConsoleCommandTable"/>, which is engine-free and unit-tested; this
/// is the part with a text box in it.
///
/// <c>~</c> rather than <c>`</c> because <c>`</c> was already the net debug HUD
/// and has been since M1 (docs/NETCODE.md §8). They are the same physical key, and
/// the two actions are matched exactly — with shift and without — so neither
/// steals the other's press.
/// </summary>
public partial class GameConsole : CanvasLayer
{
	/// <summary>Lines kept in the scrollback. Beyond this the oldest go.</summary>
	private const int MaxLines = 400;

	/// <summary>Commands kept for the up arrow.</summary>
	private const int MaxHistory = 64;

	/// <summary>Fraction of the window the panel covers.</summary>
	private const float HeightFraction = 0.45f;

	public static GameConsole Instance { get; private set; }

	private readonly ConsoleCommandTable _commands = new();
	private readonly List<string> _history = new();
	private readonly List<string> _lines = new();

	private Control _root;
	private RichTextLabel _output;
	private LineEdit _entry;

	/// <summary>The one-line replay bar, up only while a demo is playing.</summary>
	private Label _replayBar;

	private int _historyCursor = -1;
	private Input.MouseModeEnum _mouseBefore = Input.MouseModeEnum.Visible;

	/// <summary>True while the console is down. Nothing behind it sees the keyboard.</summary>
	public static bool IsOpen => Instance?._root is { Visible: true };

	/// <summary>
	/// Puts a line in the scrollback from anywhere. Safe before the console exists
	/// and on a dedicated server, where it does not: the line goes to the log
	/// instead, which is the only place anybody would read it.
	/// </summary>
	public static void Print(string text)
	{
		if (Instance?._output == null)
		{
			GD.Print($"[console] {text}");
			return;
		}

		Instance.Append(text);
	}

	public override void _Ready()
	{
		Instance = this;

		// Nothing here is part of a round, and a paused tree still has to be able to
		// take a command.
		ProcessMode = ProcessModeEnum.Always;

		// Above everything: the role menu is layer 3, and a console that opens behind
		// the panel that is waiting for an answer is a console nobody can find.
		Layer = 10;

		if (Bootstrap.IsDedicatedServer)
		{
			// No window to drop anything down over. The demo flags on the command line
			// are how a headless process records (docs/DEMOS.md §4.3).
			SetProcessInput(false);
			return;
		}

		Build();
		RegisterCommands();
		Append("gdpyr console — `help` for what it takes, `~` to close.");
	}

	public override void _ExitTree()
	{
		// The flag is process state and this node is what sets it: going away while
		// the console is down would leave the keyboard blocked for whatever comes
		// next (Scripts/Core/InputFocus.cs).
		InputFocus.EndTextEntry();

		if (Instance == this)
		{
			Instance = null;
		}
	}

	/// <summary>
	/// The replay bar: where the read head is, and at what speed
	/// (docs/DEMOS.md §5.3).
	///
	/// It is here rather than in the net debug HUD because that panel lives in the
	/// local player's interface and a replay has no local player. This layer is the
	/// only thing on screen during playback that this process built.
	/// </summary>
	public override void _Process(double delta)
	{
		if (_replayBar == null)
		{
			return;
		}

		if (PlayerManager.Instance?.Playback is not { } playback)
		{
			_replayBar.Visible = false;
			return;
		}

		_replayBar.Visible = true;
		_replayBar.Text = $"{playback.FileName}   {playback.Seconds:0.0}s   tick {playback.Tick}"
			+ (playback.Speed > 1 ? $"   x{playback.Speed}" : string.Empty)
			+ (playback.Paused ? "   paused" : string.Empty)
			+ (playback.Ended ? "   end" : string.Empty);
	}

	/// <summary>
	/// Handled in <c>_Input</c> rather than <c>_UnhandledInput</c>: the text box has
	/// focus while the console is open and would otherwise eat the key that closes
	/// it. Everything this consumes is marked handled, so nothing below sees it.
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (_root == null)
		{
			return;
		}

		// Exact matching, both here and in the debug HUD: `~` and `` ` `` are the same
		// key with and without shift, and an inexact match would open both.
		if (@event.IsActionPressed("console", exactMatch: true))
		{
			Toggle();
			GetViewport().SetInputAsHandled();
			return;
		}

		if (!_root.Visible || @event is not InputEventKey { Pressed: true, Echo: false } key)
		{
			return;
		}

		switch (key.Keycode)
		{
			case Key.Escape:
				Close();
				GetViewport().SetInputAsHandled();
				break;

			case Key.Up:
				Recall(1);
				GetViewport().SetInputAsHandled();
				break;

			case Key.Down:
				Recall(-1);
				GetViewport().SetInputAsHandled();
				break;

			case Key.Tab:
				Complete();
				GetViewport().SetInputAsHandled();
				break;
		}
	}

	public void Toggle()
	{
		if (_root.Visible)
		{
			Close();
		}
		else
		{
			Open();
		}
	}

	private void Open()
	{
		_mouseBefore = Input.MouseMode;
		_root.Visible = true;
		Input.MouseMode = Input.MouseModeEnum.Visible;

		// The pollers stop reading the device while this is set: typing `record` must
		// not also reload the weapon (see Core/InputFocus.cs).
		InputFocus.BeginTextEntry();

		_entry.Clear();
		_entry.GrabFocus();
		_historyCursor = -1;
	}

	private void Close()
	{
		_root.Visible = false;
		_entry.ReleaseFocus();
		InputFocus.EndTextEntry();
		Input.MouseMode = _mouseBefore;
	}

	private void Submit(string line)
	{
		_entry.Clear();
		_historyCursor = -1;

		if (string.IsNullOrWhiteSpace(line))
		{
			return;
		}

		Append($"> {line}");
		Remember(line);

		ConsoleResult result = _commands.Execute(line);
		for (int i = 0; i < result.Lines.Count; i++)
		{
			Append(result.Ok ? result.Lines[i] : $"[color=#ff9c7a]{Escape(result.Lines[i])}[/color]", raw: true);
		}
	}

	private void Remember(string line)
	{
		if (_history.Count == 0 || _history[^1] != line)
		{
			_history.Add(line);
		}

		if (_history.Count > MaxHistory)
		{
			_history.RemoveAt(0);
		}
	}

	private void Recall(int direction)
	{
		if (_history.Count == 0)
		{
			return;
		}

		_historyCursor = Math.Clamp(_historyCursor + direction, -1, _history.Count - 1);
		_entry.Text = _historyCursor < 0 ? string.Empty : _history[^(_historyCursor + 1)];
		_entry.CaretColumn = _entry.Text.Length;
	}

	private void Complete()
	{
		IReadOnlyList<string> matches = _commands.Complete(_entry.Text);
		if (matches.Count == 0)
		{
			return;
		}

		if (matches.Count == 1)
		{
			_entry.Text = matches[0] + " ";
			_entry.CaretColumn = _entry.Text.Length;
			return;
		}

		Append(string.Join("  ", matches));
	}

	private void Append(string text, bool raw = false)
	{
		_lines.Add(raw ? text : Escape(text));
		if (_lines.Count > MaxLines)
		{
			_lines.RemoveRange(0, _lines.Count - MaxLines);
		}

		if (_output == null)
		{
			return;
		}

		_output.Text = string.Join("\n", _lines);
		// Scrolled after the text is in, not before: the line count is what decides
		// where the bottom is.
		_output.ScrollToLine(Math.Max(_output.GetLineCount() - 1, 0));
	}

	/// <summary>
	/// Text a command produced is text, not markup. A demo called
	/// <c>[b]whatever</c> must not turn the rest of the scrollback bold.
	/// </summary>
	private static string Escape(string text) => text?.Replace("[", "[lb]") ?? string.Empty;

	// ---- the commands ------------------------------------------------------

	private void RegisterCommands()
	{
		_commands.Register("help", "help [command]", "what these do", Help);

		_commands.Register("record", "record <name>",
			"start writing a demo of this round, e.g. `record game.demo`", Record);

		_commands.Register("stoprecord", "stoprecord", "close the demo being recorded", StopRecord);

		_commands.Register("mark", "mark <text>", "put a note in the demo at this tick", Mark);

		_commands.Register("demos", "demos", "what is in the demo folder", ListDemos);

		_commands.Register("demoinfo", "demoinfo <name>", "what is in one, without playing it", DemoInfo);

		_commands.Register("playdemo", "playdemo <name>", "watch one", PlayDemo);

		_commands.Register("stopdemo", "stopdemo", "stop watching", StopDemo);

		_commands.Register("demospeed", "demospeed <1-8>", "recorded ticks per frame", DemoSpeed);

		_commands.Register("demopause", "demopause", "hold the read head where it is", DemoPause);

		_commands.Register("demofollow", "demofollow [peer]", "sit on a player's shoulder; no peer frees the camera",
			DemoFollow);

		// The AI debugger (docs/AI_DEBUG.md §7). The authority reads its own planners
		// directly; a client reads them only while spectating, from what it was sent.
		_commands.Register("spectate", "spectate", "watch instead of play: a free camera and the AI debugger (F3)",
			_ => SetSpectating(true));

		_commands.Register("play", "play", "stop spectating, and pick a side", _ => SetSpectating(false));

		_commands.Register("ai_tree", "ai_tree <ground|unit|squad|drill>", "print an HTN domain as a tree, with its conditions",
			AiTree);

		_commands.Register("ai_plan", $"ai_plan [{AiTargets.Usage}]",
			"print a bot's, unit's or squad's plan; with nothing, the one the spectator's panel shows", AiPlan);

		_commands.Register("ai_squads", "ai_squads", "print each computer strategist's commander, squad by squad",
			AiSquads);

		_commands.Register("ai_select", $"ai_select <{AiTargets.Usage}>", "inspect one in the spectator's panel",
			AiSelect);

		// The next spawn's kit, as the death screen's panel sets it (docs/LOADOUT.md
		// §7.3), for a kit spelt out rather than clicked. A kit at the locker is the
		// locker panel's, on E: the console's `kit` went with L6.
		_commands.Register("loadout", "loadout [<primary> <magazines> <grenades> [armour]]",
			"the next spawn's kit: primary none|dmr|rifle|launcher, armour light|medium|heavy", Loadout);

		// A look at what an explosion is drawn as, without a fight to make one
		// (docs/EFFECTS.md §5): this peer only, nothing to the simulation.
		_commands.Register("explode", ExplodeUsage, "draw an explosion where the camera looks, on this screen only",
			Explode);

		// A listen to what a weapon or a round going past sounds like, without a fight
		// (docs/AUDIO.md §5): this peer only, nothing to the simulation.
		_commands.Register("sound", SoundUsage,
			"play a weapon's shot ahead of the camera (own: at the ear), or a round going past it", Sound);

		// A look at a weapon's muzzle flash, smoke and spent case without a fight, and how far
		// from the camera they are drawn (docs/MUZZLE_EFFECTS.md §5): this peer only.
		_commands.Register("muzzle", MuzzleUsage,
			"draw a weapon's muzzle effects 3 m ahead (own: from your own weapon), or show or set how far they are drawn",
			Muzzle);

		// What a hit on you looks and feels like, without being shot (docs/HURT_FEEDBACK.md
		// §5): this screen only, nothing to the simulation. For tuning the effects' scenes.
		_commands.Register("hurt", HurtUsage,
			"shake the camera and close the red tunnel in as a hit of that severity would, or clear them", Hurt);

		// The ground force's view over the shoulder or from the eye, to compare the two
		// (docs/THIRD_PERSON.md §2.4): this screen only, nothing to the simulation but the
		// look the next frames carry.
		_commands.Register("thirdperson", ThirdPersonUsage,
			"draw your character over the shoulder (on) or from the eye (off); no argument says which", ThirdPerson);

		// A crew vehicle in front of you, offline or on a listen host, for driving one
		// before the kiosk hands them out (docs/GROUND_VEHICLES.md §12, GV2).
		_commands.Register("vehicle", "vehicle <4x4|helicopter|clear>",
			"put a 4x4 or a helicopter in front of you, or take every one away", Vehicle);

		// The vehicle kiosk's request from anywhere (docs/GROUND_VEHICLES.md §6.6): the
		// panel's own path to the one validator, so every refusal it gives can be met — the
		// ones the panel's reach and its neutral frames keep a person from.
		_commands.Register("kiosk", "kiosk <4x4|helicopter>",
			"ask the vehicle kiosk for one, wherever you are: it answers or says why not", Kiosk);

		_commands.Register("clear", "clear", "empty the scrollback", _ =>
		{
			_lines.Clear();
			if (_output != null)
			{
				_output.Text = string.Empty;
			}
			return ConsoleResult.Done();
		});

		_commands.Register("echo", "echo <text>", "say it back", args => ConsoleResult.Say(string.Join(" ", args)));

		_commands.Register("quit", "quit", "leave the game", _ =>
		{
			GetTree().Quit();
			return ConsoleResult.Done();
		});
	}

	private static ConsoleResult Loadout(IReadOnlyList<string> args)
	{
		if (Match.CombatManager.Instance is not { Local: { } local } combat)
		{
			return ConsoleResult.Failed("no player to equip");
		}

		if (args.Count == 0)
		{
			return ConsoleResult.Say(KitLine(local.PendingLoadout));
		}

		if (args.Count < 3 || args.Count > 4
			|| !int.TryParse(args[1], out int magazines) || !int.TryParse(args[2], out int grenades))
		{
			return ConsoleResult.Failed("loadout <primary> <magazines> <grenades> [armour]");
		}

		if (!WeaponCatalog.TryParseKit(args[0], magazines, grenades, args.Count > 3 ? args[3] : null,
			out Sim.LoadoutSelection kit, out string error))
		{
			return ConsoleResult.Failed(error);
		}

		combat.RequestLoadout(kit);
		return ConsoleResult.Say(KitLine(local.PendingLoadout));
	}

	private static ConsoleResult Vehicle(IReadOnlyList<string> args)
	{
		if (args.Count != 1)
		{
			return ConsoleResult.Failed("vehicle <4x4|helicopter|clear>");
		}

		if (Fps.CrewVehicleManager.Instance is not { } crew)
		{
			return ConsoleResult.Failed("no crew vehicles in this process");
		}

		if (string.Equals(args[0], "clear", StringComparison.OrdinalIgnoreCase))
		{
			if (Net.NetworkManager.Instance is not { IsClient: false })
			{
				return ConsoleResult.Failed("vehicles are the server's: offline or on a listen host");
			}

			int count = crew.Count;
			crew.ClearAll();
			return ConsoleResult.Say($"{count} removed");
		}

		byte kind = byte.MaxValue;
		for (byte id = 0; id < CrewVehicleCatalog.Count; id++)
		{
			if (string.Equals(args[0], CrewVehicleCatalog.NameOf(id), StringComparison.OrdinalIgnoreCase))
			{
				kind = id;
			}
		}

		if (kind == byte.MaxValue)
		{
			return ConsoleResult.Failed("vehicle <4x4|helicopter|clear>");
		}

		return crew.SpawnInFrontOf(Match.CombatManager.Instance?.Local, kind, out string message)
			? ConsoleResult.Say(message)
			: ConsoleResult.Failed(message);
	}

	private static ConsoleResult Kiosk(IReadOnlyList<string> args)
	{
		if (args.Count != 1 || !TryParseVehicleKind(args[0], out byte kind))
		{
			return ConsoleResult.Failed("kiosk <4x4|helicopter>");
		}

		if (Fps.CrewVehicleManager.Instance is not { } crew || Match.CombatManager.Instance?.Local == null)
		{
			return ConsoleResult.Failed("no player to ask for one");
		}

		// The authority answers on the spot and a client a round trip later; either way
		// CombatManager.AnswerKiosk prints the answer to this scrollback.
		return crew.RequestVehicle(kind, out _)
			? ConsoleResult.Done()
			: ConsoleResult.Say($"asked the kiosk for a {CrewVehicleCatalog.NameOf(kind)}");
	}

	private static bool TryParseVehicleKind(string text, out byte kind)
	{
		for (byte id = 0; id < CrewVehicleCatalog.Count; id++)
		{
			if (string.Equals(text, CrewVehicleCatalog.NameOf(id), StringComparison.OrdinalIgnoreCase))
			{
				kind = id;
				return true;
			}
		}

		kind = byte.MaxValue;
		return false;
	}

	private static readonly string ExplodeUsage =
		$"explode <{string.Join('|', Array.ConvertAll(Sim.Explosions.Drawn, Sim.Explosions.NameOf))}>";

	/// <summary>How far the camera's line is followed for somewhere to put a previewed explosion [m].</summary>
	private const float ExplodeRangeMeters = 80f;

	/// <summary>Where a previewed explosion goes when the camera's line meets nothing [m].</summary>
	private const float ExplodeFallbackMeters = 12f;

	private ConsoleResult Explode(IReadOnlyList<string> args)
	{
		if (args.Count != 1 || !Sim.Explosions.TryParse(args[0], out Sim.ExplosionKind kind))
		{
			return ConsoleResult.Failed(ExplodeUsage);
		}

		if (ExplosionEffects.Instance is not { } effects || GetViewport().GetCamera3D() is not { } camera)
		{
			return ConsoleResult.Failed("nothing is drawing explosions: join or host a round first");
		}

		Vector3 from = camera.GlobalPosition;
		Vector3 forward = -camera.GlobalBasis.Z;
		Vector3 point = from + (forward * ExplodeFallbackMeters);
		Godot.Collections.Dictionary hit = camera.GetWorld3D().DirectSpaceState.IntersectRay(
			PhysicsRayQueryParameters3D.Create(from, from + (forward * ExplodeRangeMeters), CollisionLayers.World));
		if (hit.Count > 0)
		{
			point = hit["position"].AsVector3();
		}

		// A wreck's preview is a tank's, standing where the camera looks.
		if (kind == Sim.ExplosionKind.Vehicle && UnitCatalog.Definition(UnitCatalog.Tank) is { } tank)
		{
			effects.SpawnWreck(point, tank.HeightMeters, tank.RadiusMeters, tank.Color);
			return ConsoleResult.Say($"tank wreck at ({point.X:0.0}, {point.Y:0.0}, {point.Z:0.0})");
		}

		// A round's preview shows its blast's reach as the round's own would.
		float reach = 0f;
		for (byte id = 0; id < WeaponCatalog.Count; id++)
		{
			if (WeaponCatalog.ExplosionOf(id) == kind)
			{
				reach = WeaponCatalog.RoundFor(id).ExplosionRadiusMeters;
				break;
			}
		}

		effects.Spawn(kind, point, reach);
		return ConsoleResult.Say($"{Sim.Explosions.NameOf(kind)} at ({point.X:0.0}, {point.Y:0.0}, {point.Z:0.0})");
	}

	private static readonly string SoundUsage =
		$"sound <weapon> [own] | sound flyby <{string.Join('|', Array.ConvertAll(Sim.WeaponSounds.Flybys, Sim.WeaponSounds.NameOf))}>";

	/// <summary>How far ahead of the camera a previewed shot is fired from [m].</summary>
	private const float SoundShotMeters = 20f;

	/// <summary>How far to the camera's right a previewed round goes past [m].</summary>
	private const float SoundFlybyMeters = 2f;

	private ConsoleResult Sound(IReadOnlyList<string> args)
	{
		if (WeaponAudio.Instance is not { } sounds || GetViewport().GetCamera3D() is not { } camera)
		{
			return ConsoleResult.Failed("nothing is playing weapon sounds: join or host a round first");
		}

		Vector3 ear = camera.GlobalPosition;
		if (args.Count == 2 && string.Equals(args[0], "flyby", StringComparison.OrdinalIgnoreCase))
		{
			if (!Sim.WeaponSounds.TryParse(args[1], out Sim.FlybyKind flyby))
			{
				return ConsoleResult.Failed(SoundUsage);
			}

			sounds.PlayFlyby(flyby, null, ear + (camera.GlobalBasis.X * SoundFlybyMeters));
			return ConsoleResult.Say($"{Sim.WeaponSounds.NameOf(flyby)} going past, {SoundFlybyMeters:0} m to the right");
		}

		if (!TryParseShotWeapon(args, out byte id, out bool own, out string names))
		{
			return ConsoleResult.Failed(names.Length == 0 ? SoundUsage : $"{SoundUsage}; weapons: {names}");
		}

		string name = WeaponCatalog.NameOf(id);
		Vector3 muzzle = ear + (-camera.GlobalBasis.Z * SoundShotMeters);
		sounds.PlayShot(id, own ? ear : muzzle, own);
		string source = WeaponCatalog.Definition(id)?.ShotSound != null
			? "its recording"
			: $"placeholder {Sim.WeaponSounds.NameOf(WeaponCatalog.ShotOf(id))}";
		return ConsoleResult.Say(own
			? $"{name}: your own shot ({source})"
			: $"{name}: a shot {SoundShotMeters:0} m ahead ({source})");
	}

	/// <summary>
	/// A weapon that fires something from a muzzle, named by <paramref name="args"/> — its
	/// name can be more than one word ("mortar launcher"): taken whole, or with underscores
	/// for its spaces — and whether "own" follows it. False with no weapon named, and
	/// <paramref name="names"/> empty; false with a name that is none of them, and
	/// <paramref name="names"/> every one that is, as typed.
	/// </summary>
	private static bool TryParseShotWeapon(IReadOnlyList<string> args, out byte weapon, out bool own, out string names)
	{
		weapon = 0;
		names = string.Empty;
		own = args.Count >= 2 && string.Equals(args[^1], "own", StringComparison.OrdinalIgnoreCase);
		if (args.Count < 1 || (own && args.Count < 2))
		{
			return false;
		}

		string wanted = string.Join('_', own ? args.Take(args.Count - 1) : args);
		var typed = new List<string>();
		for (byte id = 0; id < WeaponCatalog.Count; id++)
		{
			if (WeaponCatalog.ShotOf(id) == Sim.ShotKind.None)
			{
				continue;
			}

			string name = WeaponCatalog.NameOf(id).Replace(' ', '_');
			if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
			{
				weapon = id;
				return true;
			}

			typed.Add(name);
		}

		names = string.Join(' ', typed);
		return false;
	}

	private const string MuzzleUsage = "muzzle <weapon> [own] | muzzle range [<flash> <smoke> <cases>]";

	/// <summary>How far ahead of the camera a previewed shot's muzzle is [m]: inside every part's default reach.</summary>
	private const float MuzzlePreviewMeters = 3f;

	private ConsoleResult Muzzle(IReadOnlyList<string> args)
	{
		if (MuzzleEffects.Instance is not { } muzzles || GetViewport().GetCamera3D() is not { } camera)
		{
			return ConsoleResult.Failed("nothing is drawing muzzle effects: join or host a round first");
		}

		if (args.Count >= 1 && string.Equals(args[0], "range", StringComparison.OrdinalIgnoreCase))
		{
			if (args.Count == 4)
			{
				if (!TryMeters(args[1], out float flash) || !TryMeters(args[2], out float smoke)
					|| !TryMeters(args[3], out float cases))
				{
					return ConsoleResult.Failed(MuzzleUsage);
				}

				muzzles.Ranges = new Sim.MuzzleRanges(flash, smoke, cases);
			}
			else if (args.Count != 1)
			{
				return ConsoleResult.Failed(MuzzleUsage);
			}

			Sim.MuzzleRanges ranges = muzzles.Ranges;
			return ConsoleResult.Say($"muzzle effects for others' shots: flash within {ranges.FlashMeters:0.#} m,"
				+ $" smoke {ranges.SmokeMeters:0.#} m, cases {ranges.CasingMeters:0.#} m; your own always");
		}

		if (!TryParseShotWeapon(args, out byte id, out bool own, out string names))
		{
			return ConsoleResult.Failed(names.Length == 0 ? MuzzleUsage : $"{MuzzleUsage}; weapons: {names}");
		}

		Sim.ShotKind kind = WeaponCatalog.ShotOf(id);
		Sim.MuzzleParts parts;
		if (own && Match.CombatManager.Instance?.Local?.Character?.Viewmodel is { } viewmodel
			&& viewmodel.TryGetMuzzle(out Vector3 barrel, out Vector3 forward))
		{
			parts = muzzles.Emit(kind, barrel, forward, viewmodel, Vector3.Zero, own: true);
		}
		else
		{
			// Side on, across the view from left to right, where all of it can be seen.
			Vector3 muzzle = camera.GlobalPosition + (-camera.GlobalBasis.Z * MuzzlePreviewMeters);
			parts = muzzles.Emit(kind, muzzle, camera.GlobalBasis.X, null, Vector3.Zero, own);
		}

		return ConsoleResult.Say($"{WeaponCatalog.NameOf(id)}: {(own ? "your own shot" : $"a shot {MuzzlePreviewMeters:0} m ahead")}"
			+ $" ({DescribeParts(parts)})");
	}

	private const string HurtUsage = "hurt <severity 0-1>|clear";

	private const string ThirdPersonUsage = "thirdperson [on|off]";

	/// <summary>The console's <c>thirdperson</c> (docs/THIRD_PERSON.md §2.4): the view over the shoulder, or the eye's.</summary>
	private static ConsoleResult ThirdPerson(IReadOnlyList<string> args)
	{
		if (args.Count > 1 || (args.Count == 1 && args[0] is not ("on" or "off")))
		{
			return ConsoleResult.Failed(ThirdPersonUsage);
		}

		if (args.Count == 1)
		{
			Fps.ThirdPersonView.SetEnabled(args[0] == "on");
		}

		return ConsoleResult.Say(Fps.ThirdPersonView.Enabled ? "third person: over the shoulder" : "third person: off, from the eye");
	}

	/// <summary>
	/// The console's <c>hurt</c> (docs/HURT_FEEDBACK.md §5): the local player's camera shake
	/// and tunnel vision, as a hit of the severity given would draw them — 0.2 a rifle round,
	/// 0.6 a DMR's, 1 a killing blow — and what they went to, read back off the effects.
	/// </summary>
	private static ConsoleResult Hurt(IReadOnlyList<string> args)
	{
		if (args.Count != 1)
		{
			return ConsoleResult.Failed(HurtUsage);
		}

		if (Match.CombatManager.Instance?.Local?.Character is not { IsLocalPlayer: true } character)
		{
			return ConsoleResult.Failed("no character to feel it: join or host a round first");
		}

		if (args[0] == "clear")
		{
			character.ClearHurt();
			return ConsoleResult.Done();
		}

		if (!float.TryParse(args[0], System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture, out float severity)
			|| !float.IsFinite(severity) || severity <= 0f || severity > 1f)
		{
			return ConsoleResult.Failed(HurtUsage);
		}

		character.PresentHurt(severity);
		TunnelVision vision = character.HurtVision;
		CameraShake shake = character.HurtShake;
		var invariant = System.Globalization.CultureInfo.InvariantCulture;
		string tunnel = vision != null
			? string.Create(invariant, $"{vision.Level:0.00} for {vision.Seconds:0.0} s")
			: "none";
		string trauma = shake != null ? string.Create(invariant, $"{shake.Trauma:0.00} trauma") : "none";
		return ConsoleResult.Say(string.Create(invariant, $"hurt {severity:0.00}: tunnel {tunnel}, shake {trauma}"));
	}

	private static bool TryMeters(string text, out float meters) =>
		float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
			out meters) && float.IsFinite(meters) && meters >= 0f;

	private static string DescribeParts(Sim.MuzzleParts parts)
	{
		if (parts == Sim.MuzzleParts.None)
		{
			return "nothing drawn";
		}

		var drawn = new List<string>(3);
		if ((parts & Sim.MuzzleParts.Flash) != 0)
		{
			drawn.Add("flash");
		}

		if ((parts & Sim.MuzzleParts.Smoke) != 0)
		{
			drawn.Add("smoke");
		}

		if ((parts & Sim.MuzzleParts.Casing) != 0)
		{
			drawn.Add("case");
		}

		return string.Join(", ", drawn);
	}

	private static string KitLine(in Sim.LoadoutSelection kit) => $"next spawn: {WeaponCatalog.DescribeWithLoad(kit)}";

	private ConsoleResult Help(IReadOnlyList<string> args)
	{
		if (args.Count == 0)
		{
			var lines = new List<string>(_commands.Count + 1) { "commands:" };
			lines.AddRange(_commands.Describe());
			return new ConsoleResult(true, lines);
		}

		if (!_commands.TryGet(args[0], out ConsoleCommand command))
		{
			return ConsoleResult.Failed($"no command called '{args[0]}'");
		}

		return ConsoleResult.Say($"  {command.Usage}", $"  {command.Help}");
	}

	private static ConsoleResult Record(IReadOnlyList<string> args)
	{
		if (args.Count != 1)
		{
			return ConsoleResult.Failed("usage: record <name>");
		}

		if (PlayerManager.Instance is not { } players)
		{
			return ConsoleResult.Failed("there is no round to record");
		}

		return players.StartRecording(args[0], out string message)
			? ConsoleResult.Say(message)
			: ConsoleResult.Failed(message);
	}

	private static ConsoleResult StopRecord(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance is not { } players)
		{
			return ConsoleResult.Failed("not recording");
		}

		return players.StopRecording(out string message) ? ConsoleResult.Say(message) : ConsoleResult.Failed(message);
	}

	private static ConsoleResult Mark(IReadOnlyList<string> args)
	{
		if (args.Count == 0)
		{
			return ConsoleResult.Failed("usage: mark <text>");
		}

		if (PlayerManager.Instance is not { } players)
		{
			return ConsoleResult.Failed("not recording");
		}

		return players.Mark(string.Join(" ", args), out string message)
			? ConsoleResult.Say(message)
			: ConsoleResult.Failed(message);
	}

	private static ConsoleResult ListDemos(IReadOnlyList<string> args)
	{
		IReadOnlyList<FileInfo> files = DemoFiles.List();
		if (files.Count == 0)
		{
			return ConsoleResult.Say($"nothing in {DemoFiles.Root}");
		}

		var lines = new List<string>(files.Count + 1) { DemoFiles.Root + ":" };
		for (int i = 0; i < files.Count; i++)
		{
			lines.Add($"  {files[i].Name,-32} {DemoRecorder.FormatBytes(files[i].Length),10}"
				+ $"  {files[i].LastWriteTime:yyyy-MM-dd HH:mm}");
		}

		return new ConsoleResult(true, lines);
	}

	private static ConsoleResult DemoInfo(IReadOnlyList<string> args)
	{
		if (args.Count != 1)
		{
			return ConsoleResult.Failed("usage: demoinfo <name>");
		}

		string path = DemoFiles.Resolve(args[0], out string fileName, out string error);
		if (path == null)
		{
			return ConsoleResult.Failed(error);
		}

		if (!File.Exists(path))
		{
			return ConsoleResult.Failed($"no demo called '{fileName}'");
		}

		Stream stream = DemoFiles.TryOpen(path, out error);
		if (stream == null)
		{
			return ConsoleResult.Failed(error);
		}

		using (stream)
		{
			if (!DemoSummary.TryRead(stream, out DemoSummary summary, out error))
			{
				return ConsoleResult.Failed($"{fileName}: {error}");
			}

			var lines = new List<string> { fileName + ":" };
			lines.AddRange(summary.Describe());
			return new ConsoleResult(true, lines);
		}
	}

	private static ConsoleResult PlayDemo(IReadOnlyList<string> args)
	{
		if (args.Count != 1)
		{
			return ConsoleResult.Failed("usage: playdemo <name>");
		}

		if (Session.InGame && PlayerManager.Instance is { IsDemoSession: false })
		{
			// A live round is not torn down by loading a file: the roster, the clock and
			// the prediction ledger are all built around this process's place in it, and
			// only the pause menu's Quit to main menu rebuilds them (Core.RoundExit,
			// docs/LAN.md §4.3). A map this process opened to watch demos in has none
			// of that, so a second demo goes straight over the first.
			return ConsoleResult.Failed("quit to the main menu to watch a demo");
		}

		NetworkManager.Instance?.PlayOffline();

		if (!PlayerManager.BeginPlaybackOf(args[0], out string message))
		{
			return ConsoleResult.Failed(message);
		}

		if (!Session.InGame)
		{
			// Deferred, because a scene cannot be changed from inside the signal of a
			// widget belonging to the scene that is going away — which is exactly where
			// this is, having been typed into a text box (see MainMenu.EnterWorld).
			Callable.From(EnterWorld).CallDeferred();
		}

		return ConsoleResult.Say(message, "`demofollow <peer>` to ride along, WASD to fly, `~` to close this.");
	}

	/// <summary>The scene change <c>playdemo</c> defers when it is run from the main menu.</summary>
	private static void EnterWorld()
	{
		SceneTree tree = Instance?.GetTree();
		if (tree == null)
		{
			return;
		}

		Error loaded = tree.ChangeSceneToFile(Session.WorldScenePath);
		if (loaded != Error.Ok)
		{
			Print($"could not load {Session.WorldScenePath}: {loaded}");
		}
	}

	private static ConsoleResult StopDemo(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance is not { } players)
		{
			return ConsoleResult.Failed("no demo is playing");
		}

		return players.StopPlayback(out string message) ? ConsoleResult.Say(message) : ConsoleResult.Failed(message);
	}

	private static ConsoleResult DemoSpeed(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance?.Playback is not { } playback)
		{
			return ConsoleResult.Failed("no demo is playing");
		}

		if (args.Count == 0)
		{
			return ConsoleResult.Say($"x{playback.Speed}");
		}

		if (!int.TryParse(args[0], out int speed) || speed < 1 || speed > DemoPlayback.MaxSpeed)
		{
			return ConsoleResult.Failed($"usage: demospeed <1-{DemoPlayback.MaxSpeed}>");
		}

		playback.Speed = speed;
		return ConsoleResult.Say($"x{playback.Speed}");
	}

	private static ConsoleResult DemoPause(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance?.Playback is not { } playback)
		{
			return ConsoleResult.Failed("no demo is playing");
		}

		playback.Paused = !playback.Paused;
		return ConsoleResult.Say(playback.Paused ? $"held at tick {playback.Tick}" : "running");
	}

	private static ConsoleResult DemoFollow(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance is not { IsPlayingDemo: true } players)
		{
			return ConsoleResult.Failed("no demo is playing");
		}

		int peerId = 0;
		if (args.Count > 0 && (!int.TryParse(args[0], out peerId) || peerId <= 0))
		{
			return ConsoleResult.Failed("usage: demofollow [peer]");
		}

		if (peerId != 0 && !players.HasPlayer(peerId))
		{
			return ConsoleResult.Failed($"peer {peerId} is not on the field right now");
		}

		players.FollowInDemo(peerId);
		return ConsoleResult.Say(peerId == 0 ? "free camera" : $"following peer {peerId}");
	}

	// ---- the AI debugger (docs/AI_DEBUG.md §7) -------------------------------

	private static ConsoleResult SetSpectating(bool watch)
	{
		if (PlayerManager.Instance is not { } players || !Session.InGame || players.IsPlayingDemo)
		{
			return ConsoleResult.Failed("there is no round to watch");
		}

		if (players.IsSpectating == watch)
		{
			return ConsoleResult.Say(watch ? "already spectating" : "not spectating");
		}

		players.RequestSpectate(watch);
		return ConsoleResult.Done();
	}

	private static ConsoleResult AiTree(IReadOnlyList<string> args)
	{
		if (args.Count != 1 || !HtnDomains.TryParse(args[0], out HtnDomainKind kind))
		{
			return ConsoleResult.Failed("usage: ai_tree <ground|unit|squad|drill>");
		}

		HtnDomainMap map = HtnDomains.For(kind);
		string tree = HtnText.Tree(map, null, HtnTextStyle.Plain, new HtnTreeOptions { Conditions = true });
		return Lines($"{map.Name}: {map.Count} tasks, {map.Conditions.Count} conditions, signature {map.Signature:x8}\n{tree}");
	}

	private static ConsoleResult AiPlan(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance is not { } players || !Session.InGame)
		{
			return ConsoleResult.Failed("there is no round");
		}

		AiEntityRef target;
		if (args.Count == 0)
		{
			target = SpectatorView.Instance?.Shown ?? default;
			if (!target.IsValid)
			{
				return ConsoleResult.Failed($"usage: ai_plan <{AiTargets.Usage}>, or select something while spectating");
			}
		}
		else if (!AiTargets.TryParse(args, out target, out string error))
		{
			return ConsoleResult.Failed(error);
		}

		// The authority has the planners in its own memory: nothing to wait for.
		if (players.AiPublisher is { } publisher)
		{
			target = FirstStrategistsSquad(target, publisher);
			if (publisher.Inspect(target) is not { } inspect)
			{
				return ConsoleResult.Failed($"{target} is not on the field");
			}

			AiDebugFrame frame = publisher.Build(NetworkManager.Instance?.Tick ?? 0, null);
			return Lines(AiDebugText.Describe(inspect, frame, HtnTextStyle.Plain));
		}

		if (!players.IsSpectating)
		{
			return ConsoleResult.Failed("a client sees the bots' plans only while spectating: 'spectate' first");
		}

		if (!players.SpectatorAiDebug)
		{
			return ConsoleResult.Failed("this server does not send its bots' plans: it was started without --ai-debug");
		}

		if (players.AiFrame?.Find(target) is { } found)
		{
			return Lines(AiDebugText.Describe(found, players.AiFrame, HtnTextStyle.Plain));
		}

		SpectatorView.Instance?.PrintWhenReady(target);
		return ConsoleResult.Say($"asked for {target}; it prints when the next frame brings it");
	}

	private static ConsoleResult AiSquads(IReadOnlyList<string> args)
	{
		if (PlayerManager.Instance is not { } players || !Session.InGame)
		{
			return ConsoleResult.Failed("there is no round");
		}

		AiDebugFrame frame;
		if (players.AiPublisher is { } publisher)
		{
			var watch = new AiWatch { Flags = AiWatchFlags.Commander };
			frame = publisher.Build(NetworkManager.Instance?.Tick ?? 0, watch);
		}
		else if (players.IsSpectating)
		{
			frame = players.AiFrame;
			if (frame == null || frame.Commanders.Count == 0)
			{
				SpectatorView.Instance?.SetStrategist(true);
				return ConsoleResult.Say("asked for the commanders: run it again in a moment");
			}
		}
		else
		{
			return ConsoleResult.Failed("a client sees the bots' plans only while spectating: 'spectate' first");
		}

		if (frame.Commanders.Count == 0)
		{
			return ConsoleResult.Say(frame.BotAi == Sim.BotAi.Legacy
				? "the bots run --bot-ai legacy: there is no commander"
				: "no computer strategist is in a seat");
		}

		var text = new System.Text.StringBuilder();
		foreach (AiCommander commander in frame.Commanders)
		{
			if (text.Length > 0)
			{
				text.Append("\n\n");
			}

			text.Append(SquadText.Table(commander, HtnTextStyle.Plain));
		}

		return Lines(text.ToString());
	}

	private static ConsoleResult AiSelect(IReadOnlyList<string> args)
	{
		if (SpectatorView.Instance is not { } view)
		{
			return ConsoleResult.Failed("only a spectator has a selection: 'spectate' first");
		}

		if (!AiTargets.TryParse(args, out AiEntityRef target, out string error))
		{
			return ConsoleResult.Failed(error);
		}

		if (target.Kind == AiEntityKind.Squad)
		{
			view.ShowSquad(target);
		}
		else
		{
			view.Select(target, add: true);
		}

		return ConsoleResult.Say($"inspecting {target}");
	}

	/// <summary>"squad 2" with no strategist named is the first computer strategist's.</summary>
	private static AiEntityRef FirstStrategistsSquad(AiEntityRef target, AiDebugPublisher publisher)
	{
		if (target.Kind != AiEntityKind.Squad || target.Id != AiTargets.FirstStrategist)
		{
			return target;
		}

		var strategists = new List<int>();
		publisher.CollectStrategists(strategists);
		return strategists.Count > 0 ? AiEntityRef.Squad(strategists[0], target.Slot) : target;
	}

	private static ConsoleResult Lines(string text) => new(true, text.Split('\n'));

	// ---- the widget --------------------------------------------------------

	private void Build()
	{
		// Anchored by hand rather than from a preset: the panel is the top fraction of
		// the window at every size, and a preset would leave offsets behind that the
		// fractional bottom anchor then fights with.
		_root = new Control
		{
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Stop,
			AnchorLeft = 0f,
			AnchorTop = 0f,
			AnchorRight = 1f,
			AnchorBottom = HeightFraction,
			OffsetLeft = 0f,
			OffsetTop = 0f,
			OffsetRight = 0f,
			OffsetBottom = 0f,
		};
		AddChild(_root);

		var panel = new PanelContainer();
		panel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		var style = new StyleBoxFlat
		{
			BgColor = new Color(0.04f, 0.05f, 0.07f, 0.92f),
			BorderColor = new Color(0.35f, 0.45f, 0.55f, 0.9f),
			BorderWidthBottom = 2,
		};
		panel.AddThemeStyleboxOverride("panel", style);
		_root.AddChild(panel);

		var margin = new MarginContainer();
		foreach (string side in new[] { "left", "right", "top", "bottom" })
		{
			margin.AddThemeConstantOverride($"margin_{side}", 12);
		}
		panel.AddChild(margin);

		var column = new VBoxContainer();
		margin.AddChild(column);

		_output = new RichTextLabel
		{
			BbcodeEnabled = true,
			ScrollFollowing = true,
			SizeFlagsVertical = Control.SizeFlags.ExpandFill,
			FocusMode = Control.FocusModeEnum.None,
		};

		// Monospaced, so that the AI debugger's trees and tables line up
		// (docs/AI_DEBUG.md §7).
		_output.AddThemeFontOverride("normal_font", new SystemFont
		{
			FontNames = new[] { "DejaVu Sans Mono", "Consolas", "Menlo", "Liberation Mono", "Courier New", "monospace" },
		});
		column.AddChild(_output);

		_entry = new LineEdit
		{
			PlaceholderText = "record game.demo",
			CaretBlink = true,
		};
		_entry.TextSubmitted += Submit;
		column.AddChild(_entry);

		// Anything queued by Print() before the widget existed.
		if (_lines.Count > 0)
		{
			_output.Text = string.Join("\n", _lines);
		}

		BuildReplayBar();
	}

	private void BuildReplayBar()
	{
		_replayBar = new Label
		{
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			HorizontalAlignment = HorizontalAlignment.Right,
			AnchorLeft = 0f,
			AnchorTop = 0f,
			AnchorRight = 1f,
			AnchorBottom = 0f,
			OffsetLeft = 0f,
			OffsetTop = 8f,
			OffsetRight = -16f,
			OffsetBottom = 32f,
		};

		// Drawn over the map, which is whatever colour the map is: an outline is what
		// keeps one line of white text readable without a panel behind it.
		_replayBar.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.8f));
		_replayBar.AddThemeConstantOverride("outline_size", 4);
		AddChild(_replayBar);
	}
}
