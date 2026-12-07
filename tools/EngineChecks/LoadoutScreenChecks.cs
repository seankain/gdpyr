using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Gdpyr.Ui.Loadouts;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The loadout screen and the HUD in the game (docs/LOADOUT_V2.md §7, #126–#131), run by
/// <c>scripts/loadout-screen-checks.sh</c> on a copy of the tree with this file added as an
/// autoload; not part of the game. Three processes, each a phase, on one kit file
/// (<c>GDPYR_LOADOUTS</c>):
///
/// <list type="bullet">
/// <item><c>menu</c> — the main menu over a corrupt file: start-up is not blocked; the Loadout
/// button opens the screen on the saved kit; the Kit tab's mockup kit — in the medium armour
/// layer (docs/ARMOUR_LAYERS.md §5) — is built by keys and again by mouse and reads 20.1 kg, 88 %,
/// 4.4 / 7.1 m/s, 10.4 s of stamina; a layer previews under the pointer; the rig's three drag states; a
/// build change's conversion message; every rifle and pump option by keys and by mouse; the
/// battle rifle's figures; the 12 ga pattern; a refused option says why; presets kept,
/// renamed and saved as; the file written.</item>
/// <item><c>restart</c> — a new process on that file: the presets survived; Practice
/// offline, the ground force, and the first spawn is the kit saved in the menu.</item>
/// <item><c>listen</c> — a listen host on <c>Test.tscn</c>: <c>L</c>, the pause menu's row, the
/// death screen's <c>E</c> and the locker's <c>E</c> open the screen in their modes; Escape
/// closes it, not the game; leaving and entering the locker's reach switches the mode and
/// keeps the edits; take-now applies and closes, a refusal stays with its reason; death,
/// a side change close it as the editor says; the HUD's doll, rig strip, ammunition corner,
/// prompts and load line in the mockup's state.</item>
/// </list>
///
/// Every input is a key or a mouse event through <c>Input.ParseInputEvent</c>, as a keyboard
/// and a mouse would send them. With <c>LOADOUT_SHOTS</c> naming a directory and a display to
/// draw on, it saves screenshots there. One line per fact, <c>PASS</c> or <c>FAIL</c>; the
/// process exits with the number that failed.
/// </summary>
public partial class LoadoutScreenChecks : Node
{
	private const int Second = SimConfig.TickRate;

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;
	private string _shots;
	private string _phase;

	public override void _Ready()
	{
		_phase = System.Environment.GetEnvironmentVariable("LOADOUT_CHECK");
		if (_phase is not ("menu" or "restart" or "listen" or "hud-host" or "hud-client"))
		{
			SetPhysicsProcess(false);
			return;
		}

		_shots = System.Environment.GetEnvironmentVariable("LOADOUT_SHOTS");
		ProcessMode = ProcessModeEnum.Always;
		_run = _phase switch
		{
			"menu" => Menu(),
			"restart" => Restart(),
			"hud-host" => HudHost(),
			"hud-client" => HudClient(),
			_ => Listen(),
		};
		GD.Print($"[checks] loadout screen check: {_phase}");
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
			GD.Print($"[checks] {_phase}: {_facts - _failures} of {_facts} facts hold");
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

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} {_phase}: {what}");
	}

	private void Measured(string what) => GD.Print($"[checks] measured {_phase}: {what}");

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

	/// <summary>A key pressed and released, as a keyboard sends it (keycode, physical keycode and the character).</summary>
	private static IEnumerable<bool> Press(Key key, long unicode = 0)
	{
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = unicode, Pressed = true });
		yield return true;
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = unicode, Pressed = false });
		yield return true;
	}

	private static IEnumerable<bool> Type(string text)
	{
		foreach (char c in text)
		{
			Key key = char.IsLetter(c) ? (Key)char.ToUpperInvariant(c) : c == ' ' ? Key.Space : Key.Unknown;
			foreach (bool _ in Press(key, c)) yield return true;
		}
	}

	/// <summary>
	/// The pointer to <paramref name="at"/>, window pixels: the display's own pointer is warped there,
	/// so the window sees it enter and the control under it hovered, as a mouse would make it.
	/// </summary>
	private static void Move(Vector2 at, MouseButtonMask held = 0)
	{
		// The display's own pointer goes too: a drag's target is tested where it is.
		Input.WarpMouse(at);

		// The motion's relative part is what a drag's threshold is measured by.
		Input.ParseInputEvent(new InputEventMouseMotion
		{
			Position = at,
			GlobalPosition = at,
			Relative = at - _pointer,
			ScreenRelative = at - _pointer,
			ButtonMask = held,
		});
		_pointer = at;
	}

	private static Vector2 _pointer;

	private static void Button(MouseButton button, Vector2 at, bool pressed) =>
		Input.ParseInputEvent(new InputEventMouseButton
		{
			ButtonIndex = button,
			Pressed = pressed,
			Position = at,
			GlobalPosition = at,
			Factor = 1f,
			ButtonMask = pressed ? (button == MouseButton.Right ? MouseButtonMask.Right : MouseButtonMask.Left) : 0,
		});

	/// <summary>A press and a release where <paramref name="at"/> is, as a click.</summary>
	private static IEnumerable<bool> Click(Vector2 at, MouseButton button = MouseButton.Left)
	{
		Move(at);
		foreach (bool _ in Wait(2)) yield return true;
		Button(button, at, true);
		foreach (bool _ in Wait(2)) yield return true;
		Button(button, at, false);
		foreach (bool _ in Wait(3)) yield return true;
	}

	private static IEnumerable<bool> Click(Control control, MouseButton button = MouseButton.Left) => Click(Centre(control), button);

	/// <summary>A control's centre in window pixels.</summary>
	private static Vector2 Centre(Control control) => control.GetGlobalTransformWithCanvas() * (control.Size * 0.5f);

	/// <summary>A point of a control in window pixels.</summary>
	private static Vector2 At(Control control, Vector2 local) => control.GetGlobalTransformWithCanvas() * local;

	/// <summary>Presses at <paramref name="from"/>, carries the pointer to <paramref name="to"/> in steps, and holds it there.</summary>
	private static IEnumerable<bool> DragTo(Vector2 from, Vector2 to)
	{
		Move(from);
		foreach (bool _ in Wait(2)) yield return true;
		Button(MouseButton.Left, from, true);
		yield return true;
		for (int i = 1; i <= 8; i++)
		{
			Move(from.Lerp(to, i / 8f), MouseButtonMask.Left);
			yield return true;
		}

		Move(to + new Vector2(1f, 0f), MouseButtonMask.Left);
		foreach (bool _ in Wait(3)) yield return true;
	}

	/// <summary>Carries what is being dragged on from <paramref name="from"/> to <paramref name="to"/>, the button still held.</summary>
	private static IEnumerable<bool> CarryTo(Vector2 from, Vector2 to)
	{
		for (int i = 1; i <= 8; i++)
		{
			Move(from.Lerp(to, i / 8f), MouseButtonMask.Left);
			yield return true;
		}

		Move(to + new Vector2(1f, 0f), MouseButtonMask.Left);
		foreach (bool _ in Wait(3)) yield return true;
	}

	private static IEnumerable<bool> Release(Vector2 at)
	{
		Button(MouseButton.Left, at, false);
		foreach (bool _ in Wait(3)) yield return true;
	}

	/// <summary>Saves the screen once what has just changed has been drawn: the viewport's picture is a frame behind.</summary>
	private IEnumerable<bool> ShotAfterDraw(string name)
	{
		if (string.IsNullOrEmpty(_shots))
		{
			yield break;
		}

		foreach (bool _ in Wait(3)) yield return true;
		Shot(name);
	}

	/// <summary>Saves what the screen shows as <paramref name="name"/>.png, when there is a display and somewhere to put it.</summary>
	private void Shot(string name)
	{
		if (string.IsNullOrEmpty(_shots) || DisplayServer.GetName() == "headless")
		{
			return;
		}

		Image image = GetViewport().GetTexture()?.GetImage();
		if (image == null || image.IsEmpty())
		{
			Measured($"no picture for {name}");
			return;
		}

		string path = System.IO.Path.Combine(_shots, $"{name}.png");
		image.SavePng(path);
		Measured($"saved {path}");
	}

	private static string F(float v, string format = "0.00") => v.ToString(format, CultureInfo.InvariantCulture);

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

	/// <summary>The kit's choices, without the catalog's ids.</summary>
	private static bool SameKit(in LoadoutSelection a, in LoadoutSelection b)
	{
		LoadoutSelection x = Loadout.Sanitize(a, WeaponCatalog.Parts);
		LoadoutSelection y = Loadout.Sanitize(b, WeaponCatalog.Parts);
		return x.Build == y.Build && x.Rig == y.Rig && x.Helmet == y.Helmet && x.Armour == y.Armour && x.Modules == y.Modules;
	}

	private static string Kit(in LoadoutSelection kit) => WeaponCatalog.Describe(WeaponCatalog.Sanitize(kit));

	// ---- menu --------------------------------------------------------------------------

	private IEnumerator<bool> Menu()
	{
		foreach (bool _ in Until(() => GetTree().CurrentScene is MainMenu menu && FindButton(menu, "Loadout") != null, 30 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "the main menu is up over a corrupt loadouts.cfg: start-up is not blocked");
		if (_timedOut)
		{
			yield break;
		}

		var menu = (MainMenu)GetTree().CurrentScene;
		Fact(LoadoutLibrary.Notes.Count == 1 && LoadoutLibrary.Notes[0].Contains("default kit", StringComparison.Ordinal),
			$"the corrupt file is a log line and the default kit: {string.Join(" | ", LoadoutLibrary.Notes)}");
		Fact(SameKit(LoadoutLibrary.Current, Loadout.DefaultKit), "the current kit is the default kit");

		// The main menu's entry: the saved kit.
		Button loadoutButton = FindButton(menu, "Loadout");
		foreach (bool _ in Wait(10)) yield return true;
		Move(Centre(loadoutButton));
		foreach (bool _ in Wait(2)) yield return true;
		foreach (bool _ in Click(loadoutButton)) yield return true;
		LoadoutScreen screen = menu.LoadoutScreen;
		Fact(screen is { IsOpen: true } && screen.Editor.Mode == EditorMode.SavedKit,
			$"the menu's Loadout opens the screen on the saved kit: {screen?.Editor?.Mode}");
		if (screen is not { IsOpen: true })
		{
			yield break;
		}

		LoadoutEditor editor = screen.Editor;
		Vector2 window = GetViewport().GetVisibleRect().Size;
		Measured($"window {F(window.X, "0")} × {F(window.Y, "0")}, layout {F(screen.LayoutWidth, "0")} wide at × {F(screen.UiScale)}");
		Fact(!screen.Wide && screen.LayoutWidth <= 1300f, $"at {F(window.X, "0")} × {F(window.Y, "0")} the Kit tab stacks into two columns");
		Fact(screen.Footer.Confirm.Text.StartsWith("SAVE", StringComparison.Ordinal), $"the mode's action is Save: {screen.Footer.Confirm.Text}");

		// The Kit tab's mockup kit by keys (#127): the medium layer (docs/ARMOUR_LAYERS.md §5), one
		// V from the default kit's light; W1 W2 pistol, W3 empty, W5 a grenade, W6 empty.
		LoadoutSelection rifleman = LoadoutStore.Seed(0).Kit;
		Fact(ArmourLayers.LayerOf(editor.Kit) == BodyArmourTier.Light, $"the saved kit is the default's light layer: {Kit(editor.Kit)}");
		foreach (bool _ in Press(Key.V)) yield return true;
		Fact(ArmourLayers.LayerOf(editor.Kit) == BodyArmourTier.Medium && ArmourLayers.IsWorn(editor.Kit),
			$"V: the medium layer, whole — {ArmourLayers.DescribePieces(editor.Kit.Helmet, editor.Kit.Armour, editor.Kit.Modules)}");

		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Key2)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Key2)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Delete)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Key3)) yield return true;
		foreach (bool _ in Press(Key.Right)) yield return true;
		foreach (bool _ in Press(Key.Delete)) yield return true;
		Fact(SameKit(editor.Kit, rifleman), $"the mockup's kit built by keys: {Kit(editor.Kit)}");
		Fact(screen.Footer.LoadText == "20.1 kg", $"the footer reads {screen.Footer.LoadText}");
		Fact(screen.Footer.SpeedText == "88 %" && screen.Footer.SpeedSideText == "4.4 / 7.1 m/s",
			$"and {screen.Footer.SpeedText}, {screen.Footer.SpeedSideText}, {screen.Footer.SlideText}");
		Fact(screen.Footer.StaminaText == "stamina 10.4 s of sprint", $"and {screen.Footer.StaminaText}");
		string[] hits = { screen.Weapons.HitsText(0), screen.Weapons.HitsText(1), screen.Weapons.HitsText(2), screen.Weapons.HitsText(3) };
		Fact(string.Join(" / ", hits) == "6.8 / 5.0 / 1.9 / 1.0",
			$"hits to kill {string.Join(" / ", hits)} (the medium layer on §4.2's measured spread)");
		foreach (bool _ in ShotAfterDraw("01-kit-tab")) yield return true;

		// The layer table compares the three on this kit: light 13.3 kg, medium 20.1, heavy 27.3 —
		// the sprint from the weight line and the layer's factor, the stamina from the layer's drain.
		Fact(screen.Doll.CellText("sprint", BodyArmourTier.Light) == "9.0 m/s"
			&& screen.Doll.CellText("sprint", BodyArmourTier.Medium) == "7.1 m/s"
			&& screen.Doll.CellText("sprint", BodyArmourTier.Heavy) == "5.0 m/s",
			$"the layers' sprint: {screen.Doll.CellText("sprint", BodyArmourTier.Light)}, "
			+ $"{screen.Doll.CellText("sprint", BodyArmourTier.Medium)}, {screen.Doll.CellText("sprint", BodyArmourTier.Heavy)}");
		Fact(screen.Doll.CellText("stamina", BodyArmourTier.Light) == "14.9 s"
			&& screen.Doll.CellText("stamina", BodyArmourTier.Medium) == "10.4 s"
			&& screen.Doll.CellText("stamina", BodyArmourTier.Heavy) == "6.5 s",
			$"the layers' stamina: {screen.Doll.CellText("stamina", BodyArmourTier.Light)}, "
			+ $"{screen.Doll.CellText("stamina", BodyArmourTier.Medium)}, {screen.Doll.CellText("stamina", BodyArmourTier.Heavy)}");

		// The pointer over a layer previews the kit wearing it, in the footer; off it, the preview goes.
		Move(Centre(screen.Doll.SegmentFor(BodyArmourTier.Heavy)));
		foreach (bool _ in Wait(3)) yield return true;
		Fact(editor.Preview is { } heavier && ArmourLayers.LayerOf(heavier) == BodyArmourTier.Heavy
			&& screen.Footer.StaminaText.Contains("→", StringComparison.Ordinal),
			$"the pointer over HEAVY previews it: {screen.Footer.LoadText}, {screen.Footer.StaminaText}");
		Move(Centre(screen.Footer.Confirm));
		foreach (bool _ in Wait(3)) yield return true;
		Fact(editor.Preview == null && SameKit(editor.Kit, rifleman), "off the layers, the preview goes and the kit is as it was");

		// The same by mouse: back to the default kit, then the layer's segment, the tray and right-clicks.
		foreach (bool _ in Press(Key.D)) yield return true;
		Fact(SameKit(editor.Kit, Loadout.DefaultKit), "D is the default kit");
		foreach (bool _ in Click(screen.Doll.SegmentFor(BodyArmourTier.Medium))) yield return true;
		Fact(ArmourLayers.LayerOf(editor.Kit) == BodyArmourTier.Medium && ArmourLayers.IsWorn(editor.Kit),
			$"the MEDIUM segment by mouse wears the medium layer whole: {editor.Kit.Armour}, {editor.Kit.Modules}");

		RigCarrier carrier = screen.Rig.Carrier;
		Vector2 Slot(int slot) => At(carrier, carrier.SlotCentre(slot));
		Vector2 Tray(RigItem item) => Centre(screen.Rig.TrayCardFor(item));

		// At 1280 × 720 the Kit tab scrolls; the tray is brought into view as the wheel would.
		screen.Reveal(screen.Rig.TrayCardFor(RigItem.Grenade));
		foreach (bool _ in Wait(3)) yield return true;
		Measured($"the carrier at {carrier.GetGlobalRect()}, the tray's grenade at {screen.Rig.TrayCardFor(RigItem.Grenade).GetGlobalRect()}");

		// State 3 of the rig mockup: a pistol magazine dropped on W1's magazine swaps it out.
		foreach (bool _ in DragTo(Tray(RigItem.Pistol), Slot(Rig.W1))) yield return true;
		Fact(editor.Preview is { } swap && swap.Rig[Rig.W1] == RigItem.Pistol && GetViewport().GuiIsDragging(),
			"dragging a pistol magazine over a full W1: the footer previews the swap");
		string preview = screen.Footer.LoadText;
		foreach (bool _ in ShotAfterDraw("02-rig-swap")) yield return true;
		foreach (bool _ in Release(Slot(Rig.W1))) yield return true;
		Fact(editor.Kit.Rig[Rig.W1] == RigItem.Pistol && editor.Message.Contains("returned to the tray", StringComparison.Ordinal),
			$"the drop swaps, and the magazine returns to the tray: {editor.Message} (footer while dragging: {preview})");
		foreach (bool _ in DragTo(Tray(RigItem.Pistol), Slot(Rig.W2))) yield return true;
		foreach (bool _ in Release(Slot(Rig.W2))) yield return true;
		foreach (bool _ in Click(Slot(Rig.W3), MouseButton.Right)) yield return true;
		foreach (bool _ in DragTo(Tray(RigItem.Grenade), Slot(Rig.W5))) yield return true;
		foreach (bool _ in Release(Slot(Rig.W5))) yield return true;
		foreach (bool _ in Click(Slot(Rig.W6), MouseButton.Right)) yield return true;
		Fact(SameKit(editor.Kit, rifleman), $"the mockup's kit built by mouse: {Kit(editor.Kit)}");

		// State 1: a rifle magazine dragged lights every empty slot, and the footer previews the drop.
		foreach (bool _ in DragTo(Tray(RigItem.Primary), Slot(Rig.W3))) yield return true;
		SlotTarget empty = editor.Target(RigItem.Primary, Rig.W6);
		Fact(GetViewport().GuiIsDragging() && editor.Preview is { } added && added.Rig[Rig.W3] == RigItem.Primary && empty.Ok,
			$"dragging a magazine over W3 previews {screen.Footer.LoadText}, {screen.Footer.SpeedText}; W6 takes it too");
		foreach (bool _ in ShotAfterDraw("03-rig-magazine")) yield return true;
		foreach (bool _ in Release(Slot(Rig.W3))) yield return true;
		Fact(editor.Kit.Rig[Rig.W3] == RigItem.Primary, "dropped on W3");
		foreach (bool _ in Press(Key.Backspace)) yield return true;

		// A build change converts the rig and says so (LR-D12): the drum build in the footer's words.
		LoadoutSelection beforeDrum = editor.Kit;
		PrimaryBuild drum = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);
		screen.Act(editor.ChooseBuild(PrimaryBuild.Default));
		screen.Act(editor.Apply(EditorAction.DefaultRig));
		int named = Array.FindIndex(KitReadouts.NamedBuilds, b => b.Name == "Automatic rifle, drum");
		screen.BuildPicker.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, named);
		foreach (bool _ in Wait(3)) yield return true;
		Fact(editor.Kit.Build.HasDrum && screen.Footer.StatusText.Contains("1 magazine removed: drums go in chest pairs", StringComparison.Ordinal),
			$"the build picker's drum converts the rig and the footer says: {screen.Footer.StatusText}");

		// State 2: a drum refuses the cummerbund with its reason, and takes a free pair as one.
		foreach (bool _ in Click(Slot(Rig.C3), MouseButton.Right)) yield return true;
		foreach (bool _ in DragTo(Tray(RigItem.Primary), Slot(Rig.W2))) yield return true;
		SlotTarget refused = editor.Target(RigItem.Primary, Rig.W2);
		Fact(editor.Preview == null && !refused.Ok && refused.Reason == "drums go in chest pairs",
			$"a drum over W2 is refused: {refused.Reason}");
		foreach (bool _ in ShotAfterDraw("04-rig-drum-refused")) yield return true;
		foreach (bool _ in CarryTo(Slot(Rig.W2), Slot(Rig.C4))) yield return true;
		SlotTarget pair = editor.Target(RigItem.Primary, Rig.C4);
		Fact(pair.Ok && pair.First == Rig.C3 && pair.Last == Rig.C4 && editor.Preview is { } both
			&& both.Rig[Rig.C3] == RigItem.Primary && both.Rig[Rig.C4] == RigItem.Primary, "over C4 it takes C3+C4 as one");
		foreach (bool _ in ShotAfterDraw("05-rig-drum-pair")) yield return true;
		foreach (bool _ in Release(Slot(Rig.C4))) yield return true;
		Fact(Rig.Counts(editor.Kit.Rig, editor.Kit.Build).Primary == 2 && !editor.TrayAvailable(RigItem.Primary, out _),
			"two drums placed; the tray's drum card greys out");
		screen.Act(editor.ChooseBuild(beforeDrum.Build));
		screen.Act(editor.Apply(EditorAction.Revert));
		Fact(SameKit(editor.Kit, editor.Opened), "Backspace reverts to the kit as opened");

		// The bench (#129): Tab, the battle rifle from the build picker, its figures.
		foreach (bool _ in Press(Key.Tab)) yield return true;
		Fact(editor.Tab == EditorTab.Primary, "Tab opens the bench");
		named = Array.FindIndex(KitReadouts.NamedBuilds, b => b.Name == "Battle rifle");
		screen.BuildPicker.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, named);
		foreach (bool _ in Wait(3)) yield return true;
		string figures = string.Join(", ", Array.ConvertAll(screen.Bench.Rows, row => row.Text));
		Fact(figures == "60, 3.0, 120 rpm, 1.60°, 400 m/s, 0.26 s, 2.76 s, 20, 5.20 kg",
			$"the battle rifle reads {figures} (120 rpm: LR-D26 put the .308 at the DMR's rate; the issue's 180 predates it)");
		Fact(F(screen.Bench.MarkedDrop()) == "1.37", $"and drops {F(screen.Bench.MarkedDrop())} m at 200 m");
		foreach (bool _ in Wait(3)) yield return true;
		foreach (bool fact in RenderFacts(screen, "the battle rifle")) yield return fact;

		// A longer barrel draws longer: the frame is the platform's, not the build's (D57 (b)).
		float muzzleBefore = MuzzleOnPicture(screen.Bench.Stage.Render);
		screen.Act(editor.Choose(BuildPart.Barrel, PrimaryBuild.BarrelMarksman));
		foreach (bool _ in Wait(3)) yield return true;
		float muzzleAfter = MuzzleOnPicture(screen.Bench.Stage.Render);
		Fact(screen.Bench.Stage.DrawnFromModels && muzzleAfter > muzzleBefore + 5f,
			$"the marksman barrel draws the muzzle further right: {F(muzzleBefore, "0")} → {F(muzzleAfter, "0")} px");
		screen.Act(editor.Choose(BuildPart.Barrel, PrimaryBuild.BarrelStandard));
		foreach (bool _ in Wait(3)) yield return true;
		foreach (bool _ in ShotAfterDraw("06-rifle-bench")) yield return true;

		// Every rifle option by keys: Q / E over the parts, the arrows over the options.
		var reached = new Dictionary<BuildPart, HashSet<int>>();
		foreach (bool _ in EveryOptionByKeys(editor, reached)) yield return true;
		Fact(AllReached(editor, Platform.Rifle, reached, out string missed), $"every rifle option picked by keys{missed}");

		// And by mouse: a part's chip, then each card.
		reached.Clear();
		foreach (bool _ in EveryOptionByMouse(screen, Platform.Rifle, reached)) yield return true;
		Fact(AllReached(editor, Platform.Rifle, reached, out missed), $"every rifle option picked by mouse{missed}");

		// The pump: the header's switch, by mouse.
		foreach (bool _ in Click(screen.PlatformSegment(Platform.Pump))) yield return true;
		Fact(editor.Kit.Build == PrimaryBuild.DefaultPump, $"the header's PUMP: {PrimaryBuild.Describe(editor.Kit.Build, WeaponCatalog.Parts)}");
		int[] pattern = screen.Bench.PatternHits();
		Fact(string.Join(" / ", pattern) == "9 / 5 / 3", $"the standard 12 ga's pattern panel: {string.Join(" / ", pattern)} at 10, 20, 30 m");

		// Hovering the long barrel previews it (§7.4: → 216).
		screen.Act(editor.FocusPart(BuildPart.Barrel));
		foreach (bool _ in Wait(2)) yield return true;
		Vector2 longCard = At(screen.Bench.Picker, screen.Bench.Picker.CardRect(PrimaryBuild.BarrelLong).GetCenter());
		Move(longCard);
		foreach (bool _ in Wait(3)) yield return true;
		StatRow velocity = Array.Find(screen.Bench.Rows, row => row.Name == "Muzzle vel.");
		Fact(velocity.PreviewText == "216 m/s" && editor.Kit.Build.Barrel == PrimaryBuild.BarrelStandard,
			$"hovering the long barrel previews {velocity.PreviewText} and fits nothing");
		foreach (bool _ in ShotAfterDraw("07-pump-bench")) yield return true;
		Move(Vector2.Zero);
		foreach (bool _ in Wait(2)) yield return true;

		reached.Clear();
		foreach (bool _ in EveryOptionByKeys(editor, reached)) yield return true;
		Fact(AllReached(editor, Platform.Pump, reached, out missed), $"every pump option picked by keys{missed}");
		reached.Clear();
		foreach (bool _ in EveryOptionByMouse(screen, Platform.Pump, reached)) yield return true;
		Fact(AllReached(editor, Platform.Pump, reached, out missed), $"every pump option picked by mouse{missed}");

		// A refused combination says why: with the compact barrel, the full tube is "short tube only".
		screen.Act(editor.Choose(BuildPart.Barrel, PrimaryBuild.BarrelCompact));
		screen.Act(editor.FocusPart(BuildPart.Tube));
		foreach (bool _ in Wait(2)) yield return true;
		OptionState full = editor.Option(BuildPart.Tube, PrimaryBuild.TubeFull);
		PrimaryBuild compact = editor.Kit.Build;
		foreach (bool _ in Click(At(screen.Bench.Picker, screen.Bench.Picker.CardRect(PrimaryBuild.TubeFull).GetCenter()))) yield return true;
		Fact(!full.Enabled && full.Note == "short tube only" && editor.Kit.Build == compact && compact.Tube == PrimaryBuild.TubeShort,
			$"the compact barrel's full tube cannot be fitted, and its card says why: {full.Note}");
		screen.Act(editor.FocusPart(BuildPart.Receiver));
		screen.Act(editor.Choose(BuildPart.Receiver, PrimaryBuild.ReceiverHesh));
		Fact(editor.Option(BuildPart.Receiver, PrimaryBuild.ReceiverHesh).Fitted, "the HESH receiver fits");
		foreach (bool _ in Wait(3)) yield return true;
		foreach (bool fact in RenderFacts(screen, "the short HESH pump")) yield return fact;
		foreach (bool _ in ShotAfterDraw("08-pump-hesh")) yield return true;

		// Presets (#130): the Presets tab by Tab, the focused row kept by S, renamed by F2 and typing.
		screen.Act(editor.Apply(EditorAction.Revert));
		foreach (bool _ in Press(Key.Tab)) yield return true;
		Fact(editor.Tab == EditorTab.Presets, "Tab again: the Presets tab");
		foreach (bool _ in Press(Key.Down)) yield return true;
		foreach (bool _ in Press(Key.Down)) yield return true;
		LoadoutSelection kept = editor.Kit;
		foreach (bool _ in Press(Key.S)) yield return true;
		Fact(editor.Presets[2] == kept, "S keeps the kit as the focused preset (3)");
		foreach (bool _ in Press(Key.F2)) yield return true;
		Fact(screen.PresetsTab.Renaming, "F2 opens the name field");
		foreach (bool _ in Type("Armoured run")) yield return true;
		foreach (bool _ in Press(Key.Enter)) yield return true;
		Fact(editor.PresetNames[2] == "Armoured run" && editor.Kit == kept,
			$"typed and Enter: preset 3 is {editor.PresetNames[2]}; the keys typed did not edit the kit");
		foreach (bool _ in ShotAfterDraw("09-presets")) yield return true;

		// Save as… in the header: a name and a slot, by mouse.
		foreach (bool _ in Click(screen.SaveAsButton)) yield return true;
		foreach (bool _ in Type("Scout")) yield return true;
		foreach (bool _ in Click(screen.SaveAsSlot(3))) yield return true;
		Fact(editor.PresetNames[3] == "Scout" && editor.Presets[3] == editor.Kit && editor.ActivePreset == 3,
			$"Save as… keeps the kit as preset 4, Scout: {editor.PresetNames[3]}");

		// The rifleman preset from the header's picker, Save, and the file says it.
		screen.PresetPicker.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 0);
		foreach (bool _ in Wait(2)) yield return true;
		foreach (bool _ in Press(Key.Enter)) yield return true;
		Fact(SameKit(LoadoutLibrary.Current, rifleman), $"Enter saves the rifleman preset as the current kit: {Kit(LoadoutLibrary.Current)}");
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(FileAccess.GetFileAsString(LoadoutLibrary.Path), WeaponCatalog.Parts, notes);
		Fact(notes.Count == 0 && SameKit(read.Current, rifleman) && read.Names[2] == "Armoured run" && read.Names[3] == "Scout",
			$"{LoadoutLibrary.Path} holds the current kit and the presets: {string.Join(", ", read.Names)}");
		var config = new ConfigFile();
		Error loaded = config.Load(LoadoutLibrary.Path);
		Fact(loaded == Error.Ok && (int)config.GetValue("loadouts", "version") == LoadoutStore.Version
			&& (string)config.GetValue("preset_3", "name") == "Armoured run",
			$"Godot's ConfigFile reads it too: {loaded}");

		foreach (bool _ in Press(Key.Escape)) yield return true;
		Fact(!screen.IsOpen && GetTree().CurrentScene == menu, "Escape closes the screen and leaves the menu as it was");
	}

	/// <summary>
	/// The bench draws <paramref name="what"/> from its models (#129, D57 (b)): the parts the build
	/// names, rendered (some of the picture is gun and most is not), every chip's leader line ending on
	/// the gun, the focused part tinted — and the Kit tab's card draws the same models.
	/// </summary>
	private IEnumerable<bool> RenderFacts(LoadoutScreen screen, string what)
	{
		LoadoutEditor editor = screen.Editor;
		BenchStage stage = screen.Bench.Stage;
		BuildRender render = stage.Render;
		PrimaryBuild build = editor.Kit.Build;
		Fact(stage.DrawnFromModels && render.Assembly != null, $"{what} is drawn from its models, not the 2D drawing");
		if (render.Assembly == null)
		{
			yield break;
		}

		var list = new List<ModelPart>();
		WeaponModel.TryParts(build, WeaponCatalog.Parts, list);
		string want = string.Join(" + ", list.Where(p => !p.ViewmodelOnly).Select(p => p.Node));
		string drawn = string.Join(" + ", render.Assembly.Parts.Select(p => p.Node.Name.ToString()));
		Fact(drawn == want, $"its parts: {drawn}");

		Image picture = render.GetTexture()?.GetImage();
		if (picture == null || picture.IsEmpty())
		{
			Fact(DisplayServer.GetName() == "headless", "the render has a picture");
			yield break;
		}

		int gun = 0;
		for (int y = 0; y < picture.GetHeight(); y += 2)
		{
			for (int x = 0; x < picture.GetWidth(); x += 2)
			{
				gun += picture.GetPixel(x, y).A > 0.5f ? 1 : 0;
			}
		}

		float share = gun / (float)(((picture.GetWidth() + 1) / 2) * ((picture.GetHeight() + 1) / 2));
		Fact(share > 0.04f && share < 0.6f, $"the render is {F(share * 100f, "0.0")} % gun, {picture.GetWidth()} × {picture.GetHeight()} px");

		var off = new List<string>();
		int lines = 0;
		foreach (BuildPart part in Parts(build.Platform))
		{
			if (!stage.TryAnchor(part, out Vector2 at))
			{
				off.Add($"{part} has no line");
				continue;
			}

			lines++;
			Vector2 pixel = at - stage.GunRect.Position;
			if (!OnGun(picture, pixel))
			{
				off.Add($"{part} at ({F(pixel.X, "0")}, {F(pixel.Y, "0")})");
			}
		}

		Fact(off.Count == 0, $"each of {lines} chips' leader lines ends on the gun{(off.Count == 0 ? string.Empty : ": " + string.Join(", ", off))}");
		Fact(render.Tinted == editor.FocusedPart, $"the focused part ({editor.FocusedPart}) is tinted: {render.Tinted}");

		screen.SelectTab(EditorTab.Kit);
		foreach (bool _ in Wait(4)) yield return true;
		Fact(screen.Weapons.DrawnFromModels && screen.Weapons.Render.Assembly is { } card
				&& string.Join(" + ", card.Parts.Select(p => p.Node.Name.ToString())) == want,
			"the Kit tab's primary card draws the same models");
		foreach (bool _ in ShotAfterDraw(what == "the battle rifle" ? "06b-kit-card" : "08b-kit-card")) yield return true;
		screen.SelectTab(EditorTab.Primary);
		foreach (bool _ in Wait(4)) yield return true;
	}

	/// <summary>Whether a pixel of the render, or one within 3 px of it, is gun.</summary>
	private static bool OnGun(Image picture, Vector2 pixel)
	{
		for (int dy = -3; dy <= 3; dy++)
		{
			for (int dx = -3; dx <= 3; dx++)
			{
				int x = (int)MathF.Round(pixel.X) + dx;
				int y = (int)MathF.Round(pixel.Y) + dy;
				if (x >= 0 && y >= 0 && x < picture.GetWidth() && y < picture.GetHeight() && picture.GetPixel(x, y).A > 0.5f)
				{
					return true;
				}
			}
		}

		return false;
	}

	/// <summary>Where the render puts the muzzle across its picture, in pixels.</summary>
	private static float MuzzleOnPicture(BuildRender render)
	{
		if (render.Assembly?.Muzzle is not { } muzzle || muzzle.GetParent() is not Node3D barrel)
		{
			return float.NaN;
		}

		return render.View.Project(barrel.Transform * muzzle.Position).X;
	}

	private IEnumerable<bool> EveryOptionByKeys(LoadoutEditor editor, Dictionary<BuildPart, HashSet<int>> reached)
	{
		// To the first part, then each part in turn: right to the last option, left back to the first.
		for (int i = 0; i < 8; i++)
		{
			foreach (bool _ in Press(Key.Q)) yield return true;
		}

		Platform platform = editor.Kit.Build.Platform;
		for (int part = 0; part < editor.Parts.Length; part++)
		{
			BuildPart focused = editor.FocusedPart;
			if (focused != BuildPart.Platform)
			{
				// Right to the last option, left to the first, then back to where it was, so a part
				// that limits another (a compact pump barrel, the tube) leaves it as it found it.
				int start = editor.Current(focused);
				Record(reached, focused, start);
				for (int step = 0; step < 6; step++)
				{
					foreach (bool _ in Press(Key.Right)) yield return true;
					Record(reached, focused, editor.Current(focused));
				}

				for (int step = 0; step < 6; step++)
				{
					foreach (bool _ in Press(Key.Left)) yield return true;
					Record(reached, focused, editor.Current(focused));
				}

				for (int step = 0; step < start; step++)
				{
					foreach (bool _ in Press(Key.Right)) yield return true;
				}
			}

			if (editor.Kit.Build.Platform != platform)
			{
				yield break;
			}

			foreach (bool _ in Press(Key.E)) yield return true;
		}
	}

	private IEnumerable<bool> EveryOptionByMouse(LoadoutScreen screen, Platform platform, Dictionary<BuildPart, HashSet<int>> reached)
	{
		LoadoutEditor editor = screen.Editor;
		foreach (BuildPart part in Parts(platform))
		{
			foreach (bool _ in Click(At(screen.Bench.Stage, screen.Bench.Stage.ChipCentre(part)))) yield return true;
			if (editor.FocusedPart != part)
			{
				continue;
			}

			for (int option = 0; option < editor.OptionCount(part); option++)
			{
				foreach (bool _ in Click(At(screen.Bench.Picker, screen.Bench.Picker.CardRect(option).GetCenter()))) yield return true;
				Record(reached, part, editor.Current(part));
			}
		}
	}

	private static BuildPart[] Parts(Platform platform) => platform == Platform.Rifle
		? new[] { BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Optic, BuildPart.Magazine, BuildPart.FireMode }
		: new[] { BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Tube };

	private static void Record(Dictionary<BuildPart, HashSet<int>> reached, BuildPart part, int option)
	{
		if (!reached.TryGetValue(part, out HashSet<int> set))
		{
			reached[part] = set = new HashSet<int>();
		}

		set.Add(option);
	}

	/// <summary>Every option of every part of <paramref name="platform"/> was fitted at some point.</summary>
	private static bool AllReached(LoadoutEditor editor, Platform platform, Dictionary<BuildPart, HashSet<int>> reached, out string missed)
	{
		var missing = new List<string>();
		PrimaryParts parts = WeaponCatalog.Parts;
		foreach (BuildPart part in Parts(platform))
		{
			int count = part switch
			{
				BuildPart.Receiver => platform == Platform.Rifle ? parts.RifleReceivers.Length : parts.PumpReceivers.Length,
				BuildPart.Barrel => parts.Barrels(platform).Length,
				BuildPart.Stock => parts.Stocks(platform).Length,
				BuildPart.Optic => parts.Optics.Length,
				BuildPart.Magazine => parts.MagazineNames.Length,
				BuildPart.Tube => parts.TubeNames.Length,
				_ => 2,
			};
			for (int i = 0; i < count; i++)
			{
				if (!reached.TryGetValue(part, out HashSet<int> set) || !set.Contains(i))
				{
					missing.Add($"{part} {i}");
				}
			}
		}

		missed = missing.Count == 0 ? $" ({reached.Values.Count} parts)" : $"; missed {string.Join(", ", missing)}";
		return missing.Count == 0;
	}

	// ---- restart -------------------------------------------------------------------------

	private IEnumerator<bool> Restart()
	{
		foreach (bool _ in Until(() => GetTree().CurrentScene is MainMenu menu && FindButton(menu, "Practice offline") != null, 30 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "the main menu is up again");
		if (_timedOut)
		{
			yield break;
		}

		LoadoutSelection rifleman = LoadoutStore.Seed(0).Kit;
		SavedLoadouts saved = LoadoutLibrary.Saved;
		Fact(LoadoutLibrary.Notes.Count == 0, $"the file the last process wrote reads with nothing to say: {string.Join(" | ", LoadoutLibrary.Notes)}");
		Fact(saved.Names[2] == "Armoured run" && saved.Names[3] == "Scout" && SameKit(saved.Current, rifleman),
			$"the presets and the current kit survived the restart: {string.Join(", ", saved.Names)}; {Kit(saved.Current)}");

		var menu = (MainMenu)GetTree().CurrentScene;
		Button practice = FindButton(menu, "Practice offline");
		foreach (bool _ in Wait(10)) yield return true;
		Move(Centre(practice));
		foreach (bool _ in Wait(3)) yield return true;
		foreach (bool _ in Click(practice)) yield return true;
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "Practice offline: in the game");
		if (_timedOut)
		{
			yield break;
		}

		PlayerCombat local = CombatManager.Instance.Local;
		foreach (bool _ in Until(() => CombatManager.Instance.LocalAwaitingRole, 10 * Second)) yield return true;
		Fact(!_timedOut && !local.IsAlive, "the role menu asks for a side, nobody spawned yet");

		Button ground = FindButton(GetTree().Root, "Ground force  (F1)");
		if (ground != null)
		{
			foreach (bool _ in Click(ground)) yield return true;
		}
		else
		{
			CombatManager.Instance.RequestTeam(Team.GroundForce);
		}

		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 30 * Second)) yield return true;
		Fact(!_timedOut, "the ground force, alive");
		Fact(SameKit(local.Loadout, rifleman),
			$"the first spawn after joining wears the kit built in the main menu: {Kit(local.Loadout)}");
		foreach (bool _ in Wait(30)) yield return true;
		foreach (bool _ in ShotAfterDraw("13-first-spawn-hud")) yield return true;
	}

	// ---- listen --------------------------------------------------------------------------

	private static readonly MethodInfo DamageMethod = typeof(CombatManager).GetMethod("Damage",
		BindingFlags.NonPublic | BindingFlags.Instance, null,
		new[] { typeof(PlayerCombat), typeof(float), typeof(bool), typeof(PlayerCombat), typeof(int), typeof(byte), typeof(uint),
			typeof(HitRegion), typeof(float) }, null);

	/// <summary>A hit on the server's own damage path: the region, the armour, the death if it kills.</summary>
	private static void Hit(PlayerCombat victim, float amount, HitRegion region)
	{
		uint tick = NetworkManager.Instance?.Tick ?? 0;
		DamageMethod.Invoke(CombatManager.Instance, new object[] { victim, amount, false, null, 0, (byte)0, tick, region, 1f });
	}

	private static T Private<T>(object target, string field) =>
		(T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

	private IEnumerator<bool> Listen()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "a listen host, in the game");
		if (_timedOut)
		{
			yield break;
		}

		foreach (bool _ in Wait(30)) yield return true;
		CombatManager manager = CombatManager.Instance;
		PlayerCombat local = manager.Local;
		manager.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;
		Fact(!_timedOut, "on the ground force, alive");

		CombatHud hud = Find<CombatHud>(GetTree().Root);
		LoadoutScreen screen = hud?.Screen;
		PauseMenu pause = Find<PauseMenu>(GetTree().Root);
		EmplacementManager lockers = EmplacementManager.Instance;
		Fact(screen != null && pause != null && lockers != null && lockers.LockerCount > 0, "the HUD, its screen, the pause menu and a locker");
		if (screen == null || pause == null || lockers == null || lockers.LockerCount == 0)
		{
			yield break;
		}

		// L: the next spawn's kit, the game not paused, the player held still.
		local.Character.Teleport(new Transform3D(Basis.Identity, new Vector3(0f, 1f, 0f)));
		foreach (bool _ in Wait(20)) yield return true;
		foreach (bool _ in Press(Key.L)) yield return true;
		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.NextSpawn && InputFocus.Menu && !GetTree().Paused
			&& Input.MouseMode == Input.MouseModeEnum.Visible,
			$"L opens the screen in next-spawn mode, holding input, the pointer released, not paused: {screen.Editor?.Mode}");
		Fact(screen.Footer.Confirm.Text.StartsWith("SAVE FOR NEXT SPAWN", StringComparison.Ordinal), $"its action: {screen.Footer.Confirm.Text}");
		foreach (bool _ in Press(Key.Escape)) yield return true;
		Fact(!screen.IsOpen && !GetTree().Paused && !pause.Visible && !InputFocus.Menu, "Escape closes the screen, not the game");

		// The pause menu's row.
		foreach (bool _ in Press(Key.Escape)) yield return true;
		Fact(pause.Visible && GetTree().Paused, "Escape again: the pause menu, paused");
		Button row = FindButton(pause, "Loadout   L");
		Fact(row is { Disabled: false }, "the pause menu has a Loadout row");
		if (row != null)
		{
			foreach (bool _ in Click(row)) yield return true;
		}

		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.NextSpawn && !GetTree().Paused && !pause.Visible,
			"its Loadout row opens the screen in next-spawn mode and unpauses");
		foreach (bool _ in Press(Key.Escape)) yield return true;

		// The locker's E: take-now.
		lockers.TryNearestLocker(local.Character.SimPosition, out Vector3 locker, out float lockerYaw);
		var forward = new Vector3(-Mathf.Sin(lockerYaw), 0f, -Mathf.Cos(lockerYaw));
		Vector3 atLocker = Vector3.Zero;
		bool reached = false;
		foreach (float ahead in new[] { 0.7f, -0.7f, 0.9f, -0.9f })
		{
			atLocker = locker + (forward * ahead) + new Vector3(0f, 0.2f, 0f);
			local.Character.Teleport(new Transform3D(Basis.Identity, atLocker));
			foreach (bool _ in Wait(20)) yield return true;
			if (LockerSupply.InReach(lockers.LockerDistance(local.Character.SimPosition)))
			{
				reached = true;
				break;
			}
		}

		Fact(reached, $"standing at the locker: {F(lockers.LockerDistance(local.Character.SimPosition))} m from its footprint");
		Vector3 away = atLocker + (forward * 3.5f);
		foreach (bool _ in Press(Key.E)) yield return true;
		foreach (bool _ in Until(() => screen.IsOpen, 30)) yield return true;
		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.TakeNow, $"the locker's E opens the screen in take-now mode: {screen.Editor?.Mode}");
		Fact(screen.Footer.Confirm.Text.StartsWith("TAKE KIT", StringComparison.Ordinal), $"its action: {screen.Footer.Confirm.Text}");
		BodyArmourTier worn = ArmourLayers.LayerOf(local.Loadout);
		foreach (bool _ in Press(Key.V)) yield return true;
		LoadoutSelection edited = screen.Editor.Kit;
		BodyArmourTier next = LoadoutEditor.NextLayer(worn);
		Fact(ArmourLayers.LayerOf(edited) == next && ArmourLayers.LayerOf(local.Loadout) == worn,
			$"V: the {ArmourLayers.NameOf(next)} layer, not yet taken (wearing {ArmourLayers.NameOf(worn)})");

		// Out of reach and back with the screen open: the mode follows, the edit stays (LR-D23).
		local.Character.Teleport(new Transform3D(Basis.Identity, away));
		foreach (bool _ in Until(() => screen.Editor.Mode == EditorMode.NextSpawn, 60)) yield return true;
		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.NextSpawn && screen.Editor.Kit == edited,
			$"out of reach: next-spawn mode, the edit kept — {screen.Footer.StatusText}");
		local.Character.Teleport(new Transform3D(Basis.Identity, atLocker));
		foreach (bool _ in Until(() => screen.Editor.Mode == EditorMode.TakeNow, 60)) yield return true;
		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.TakeNow && screen.Editor.Kit == edited,
			$"back in reach: take-now again, the edit kept — {screen.Footer.StatusText}");
		foreach (bool _ in ShotAfterDraw("10-take-now")) yield return true;

		// Take-now applies and closes; a second kit within the quarter-second is refused and says why.
		foreach (bool _ in Press(Key.Enter)) yield return true;
		Fact(!screen.IsOpen && ArmourLayers.LayerOf(local.Loadout) == next && local.Mobility.Layer == next,
			$"Enter takes the kit and closes, and the layer moves the player: {Kit(local.Loadout)}; {local.Mobility}");
		hud.OpenLocker(local);
		foreach (bool _ in Press(Key.V)) yield return true;
		foreach (bool _ in Press(Key.Enter)) yield return true;
		Fact(screen.IsOpen && screen.Editor.LastRefusal == KitRefusal.TooSoon
			&& screen.Footer.StatusText.Contains("too_soon", StringComparison.Ordinal),
			$"a refusal shows its reason and leaves the screen open: {screen.Footer.StatusText}");
		foreach (bool _ in ShotAfterDraw("11-refused")) yield return true;
		foreach (bool _ in Wait(20)) yield return true;
		foreach (bool _ in Press(Key.Enter)) yield return true;
		Fact(!screen.IsOpen && ArmourLayers.LayerOf(local.Loadout) == LoadoutEditor.NextLayer(next), "asked again a moment later: taken");

		// Death closes take-now (D51) …
		foreach (bool _ in Press(Key.E)) yield return true;
		foreach (bool _ in Until(() => screen.IsOpen, 30)) yield return true;
		Hit(local, 500f, HitRegion.Head);
		foreach (bool _ in Wait(3)) yield return true;
		Fact(local.IsDowned && !screen.IsOpen, "death closes the screen in take-now mode");

		// … and the death screen's E opens next-spawn, which a respawn does not close.
		Label notice = Private<Label>(hud, "_notice");
		Fact(notice != null && notice.Text.Contains("next spawn:", StringComparison.Ordinal) && notice.Text.Contains("[E] edit", StringComparison.Ordinal),
			$"the death screen's line: {notice?.Text.Replace('\n', ' ')}");
		foreach (bool _ in Press(Key.E)) yield return true;
		Fact(screen.IsOpen && screen.Editor.Mode == EditorMode.NextSpawn, "the death screen's E: next-spawn mode");
		foreach (bool _ in Until(() => local.IsAlive, 20 * Second)) yield return true;
		Fact(local.IsAlive && screen.IsOpen, "the respawn leaves it open");
		local.Character.Teleport(new Transform3D(Basis.Identity, away));
		foreach (bool _ in Wait(10)) yield return true;

		// A side change closes it.
		manager.RequestTeam(Team.Strategist);
		foreach (bool _ in Wait(10)) yield return true;
		Fact(!screen.IsOpen, "a side change closes it");
		manager.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;

		// The HUD (#131) in the mockup's state: the rifleman kit, HP 72, vest 38/60, groin 9/20,
		// one chest magazine spent, one grenade thrown.
		local.Character.Teleport(new Transform3D(Basis.Identity, atLocker));
		foreach (bool _ in Wait(20)) yield return true;
		hud.OpenLocker(local);
		foreach (bool _ in Wait(2)) yield return true;
		screen.PresetPicker.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 0);
		foreach (bool _ in Wait(20)) yield return true;
		foreach (bool _ in Press(Key.Enter)) yield return true;
		LoadoutSelection rifleman = LoadoutStore.Seed(0).Kit;
		Fact(!screen.IsOpen && SameKit(local.Loadout, rifleman), $"the rifleman preset taken at the locker: {Kit(local.Loadout)}");
		local.Character.Teleport(new Transform3D(Basis.Identity, away));
		foreach (bool _ in Wait(20)) yield return true;

		local.ApplyDamage(28f);
		local.Armour.Vest.Points = 38;
		local.Armour.Groin.Points = 9;
		local.Weapons[SimConfig.LargeSlot].Reserve = 90;
		local.Grenades.Count = 1;
		foreach (bool _ in Wait(3)) yield return true;
		ushort spent = HudAmmoPanel.SpentOf(local);
		Fact(spent == (ushort)((1 << Rig.C1) | (1 << Rig.W4)), $"the rig strip draws C1 and W4 hollow: {Convert.ToString(spent, 2).PadLeft(10, '0')}");
		ArmourSet armour = local.Armour;
		string gauges = string.Join(", ", Array.ConvertAll(new[] { HitRegion.Head, HitRegion.Neck, HitRegion.Torso, HitRegion.Groin, HitRegion.Arms, HitRegion.Legs },
			r => $"{r} {KitReadouts.Gauge(r, armour[r])}"));
		Fact(gauges == "Head Full, Neck Full, Torso Worn, Groin Worn, Arms Uncovered, Legs Full",
			$"the doll, the medium layer's thigh guards on: {gauges}; HP {local.Health}");
		Label status = Private<Label>(hud, "_status");
		Fact(local.Health == 72 && status != null && status.Text.StartsWith("load 20.1 kg · 88 %", StringComparison.Ordinal),
			$"the load line: {status?.Text.Replace('\n', ' ')}");
		string title = HudAmmoPanel.WeaponTitle(local);
		string chips = string.Join(" ", HudAmmoPanel.ChipsOf(local));
		Fact(title == "5.56 · RIFLE" && chips == "AUTO REFLEX", $"the ammunition corner: {title} [{chips}] {local.Equipped.Ammo} / {local.Equipped.Reserve}");
		foreach (bool _ in ShotAfterDraw("12-hud")) yield return true;

		// A hit moves the doll on the tick it lands: two 20s on the torso take the vest under a third.
		Hit(local, 20f, HitRegion.Torso);
		Hit(local, 20f, HitRegion.Torso);
		Fact(KitReadouts.Gauge(HitRegion.Torso, local.Armour.Vest) == ArmourGauge.Low,
			$"two torso hits: the vest {local.Armour.Vest.Points}/60 is drawn red");

		// The reload prompt names the slot the spare comes from (D13: no time added).
		local.Weapons[SimConfig.LargeSlot].Ammo = 10;
		foreach (bool _ in Press(Key.R)) yield return true;
		foreach (bool _ in Wait(2)) yield return true;
		Label prompt = Private<Label>(hud, "_prompt");
		Fact(prompt != null && prompt.Text.Contains("reloading · from the chest, C2", StringComparison.Ordinal),
			$"the reload prompt: {prompt?.Text.Replace('\n', ' ')}");
		foreach (bool _ in ShotAfterDraw("14-reload-prompt")) yield return true;

		// At the locker after the lockout, the resupply line names what it fills.
		foreach (bool _ in Wait(4 * Second)) yield return true;
		local.Character.Teleport(new Transform3D(Basis.Identity, atLocker));
		foreach (bool _ in Until(() => prompt.Text.Contains("resupplying", StringComparison.Ordinal), 2 * Second)) yield return true;
		Fact(prompt.Text.Contains("resupplying —", StringComparison.Ordinal) && prompt.Text.Contains("magazines", StringComparison.Ordinal),
			$"the resupply line names the items: {prompt.Text.Replace('\n', ' ')}");
		foreach (bool _ in ShotAfterDraw("15-resupply")) yield return true;

		// The debug HUD's kit row.
		Ui.Debug debug = Find<Ui.Debug>(GetTree().Root);
		if (debug != null)
		{
			debug.Visible = true;
			foreach (bool _ in Wait(3)) yield return true;
			Dictionary<string, Label> labels = Private<Dictionary<string, Label>>(debug, "_labels");
			string kit = labels != null && labels.TryGetValue("kit", out Label k) ? k.Text : string.Empty;
			string locker2 = labels != null && labels.TryGetValue("locker", out Label l) ? l.Text : string.Empty;
			Fact(kit.Contains("1 rifle", StringComparison.Ordinal) && kit.Contains("mean load", StringComparison.Ordinal)
				&& locker2.Contains("kits taken", StringComparison.Ordinal), $"the debug HUD's kit row: {kit} | {locker2}");
			debug.Visible = false;
		}
		else
		{
			Fact(false, "the debug HUD is in the tree");
		}
	}

	// ---- the doll on a client: within a snapshot of the hit ------------------------------

	/// <summary>The file the host writes its hits to and the client reads them from: one line a hit, <c>utc-ms points</c>.</summary>
	private static string HitsFile => System.Environment.GetEnvironmentVariable("LOADOUT_HITS");

	private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

	private IEnumerator<bool> HudHost()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local != null, 60 * Second)) yield return true;
		CombatManager manager = CombatManager.Instance;
		PlayerCombat client = null;
		foreach (bool _ in Until(() =>
		{
			for (int i = 0; i < manager.PlayerCount; i++)
			{
				PlayerCombat p = manager.PlayerAt(i);
				if (p != null && p != manager.Local && p.IsAlive && p.Team == Team.GroundForce)
				{
					client = p;
					return true;
				}
			}

			return false;
		}, 300 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut && client != null, "a client on the ground force, alive");
		if (client == null)
		{
			yield break;
		}

		client.Armour = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Heavy, ArmourModules.None);
		foreach (bool _ in Wait(2 * Second)) yield return true;
		for (int hit = 0; hit < 6; hit++)
		{
			Hit(client, 20f, HitRegion.Torso);
			System.IO.File.AppendAllText(HitsFile, $"{NowMs} {client.Armour.Vest.Points} {NetworkManager.Instance.Tick}\n");
			Measured($"hit {hit + 1}: vest {client.Armour.Vest.Points}/100 at tick {NetworkManager.Instance.Tick}");
			foreach (bool _ in Wait(Second)) yield return true;
		}

		Fact(client.Armour.Vest.Points < 100, "six torso hits on the client's heavy vest");
		foreach (bool _ in Wait(3 * Second)) yield return true;
	}

	private IEnumerator<bool> HudClient()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null
			&& NetworkManager.Instance is { Connected: true }, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "connected, in the game");
		foreach (bool _ in Wait(30)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		CombatManager.Instance.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;
		Fact(!_timedOut, "on the ground force, alive");
		CombatHud hud = Find<CombatHud>(GetTree().Root);
		HudArmourPanel doll = hud != null ? Find<HudArmourPanel>(hud) : null;

		// What the doll draws is the record's armour, every snapshot: watch it per frame, with the
		// server tick of the newest snapshot applied when it changes.
		FieldInfo newest = typeof(PlayerManager).GetField("_newestSnapshotTick", BindingFlags.NonPublic | BindingFlags.Instance);
		var seen = new List<(long At, int Points, uint Tick)>();
		int last = local.Armour.Vest.Points;
		long deadline = NowMs + (30 * 1000);
		while (seen.Count < 6 && NowMs < deadline)
		{
			int points = local.Armour.Vest.Points;
			if (points != last && local.Armour.Vest.Tier == BodyArmourTier.Heavy && points < 100)
			{
				uint tick = (uint)(newest?.GetValue(PlayerManager.Instance) ?? 0u);
				seen.Add((NowMs, points, tick));
				Measured($"the doll's vest {points}/100, {KitReadouts.Gauge(HitRegion.Torso, local.Armour.Vest)}, from the snapshot of tick {tick}");
			}

			last = points;
			yield return true;
		}

		Fact(doll != null && doll.Combat == local, "the HUD's doll draws the local player");
		string[] lines = System.IO.File.Exists(HitsFile) ? System.IO.File.ReadAllLines(HitsFile) : Array.Empty<string>();
		var delays = new List<long>();
		var ticks = new List<long>();
		foreach ((long at, int points, uint tick) in seen)
		{
			foreach (string line in lines)
			{
				string[] parts = line.Split(' ');
				if (parts.Length == 3 && int.Parse(parts[1], CultureInfo.InvariantCulture) == points)
				{
					delays.Add(at - long.Parse(parts[0], CultureInfo.InvariantCulture));
					ticks.Add(tick - long.Parse(parts[2], CultureInfo.InvariantCulture));
					break;
				}
			}
		}

		Measured($"from the hit to the doll, wall clock: {string.Join(", ", delays)} ms (a snapshot is {1000 / SimConfig.SnapshotRate} ms, a frame {1000 / SimConfig.TickRate})");
		Fact(ticks.Count >= 5 && ticks.All(t => t >= 0 && t <= SimConfig.SnapshotIntervalTicks),
			$"each hit is on the doll from the first snapshot after it: the snapshot's tick less the hit's, {string.Join(", ", ticks)} "
			+ $"(a snapshot every {SimConfig.SnapshotIntervalTicks} ticks), over {ticks.Count} hits");
	}
}
