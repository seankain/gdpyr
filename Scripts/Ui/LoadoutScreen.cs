using System;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Sim;
using Gdpyr.Ui.Loadouts;
using Godot;

namespace Gdpyr.Ui;

/// <summary>
/// The loadout screen (docs/LOADOUT_V2.md §7, LR-D1, #126): one screen with three modes — the
/// saved kit from the main menu, the next spawn's kit from the pause menu, <c>L</c> or the
/// death screen's <c>E</c>, and the kit taken now at a weapon locker — and three tabs: Kit
/// (armour, the chest rig, the weapons), Primary (the bench) and Presets. A header with the
/// mode, the tabs, the bench's platform and build, the preset the kit came from and Save
/// as…; a footer with the load, the speed, the ammunition and the mode's action.
///
/// It draws a <see cref="LoadoutEditor"/> and does what the editor says: every rule — what a
/// key does, what is greyed out, what an answer from the locker means, when the screen is no
/// longer wanted or changes mode — is the editor's and tested there. While it is open it
/// holds the keyboard and the pointer (<see cref="InputFocus.Menu"/>: the sampler sends
/// neutral frames) and the game is not paused (D50); Escape closes it, not the game.
///
/// Built in code, as the rest of the HUD is. It lays itself out at 1600 × 900 or more in
/// three columns, and at 1280 × 720 in two (D52); a smaller window scales it down to fit.
/// </summary>
public partial class LoadoutScreen : Control
{
	private const float WideWidth = 1500f;
	private static readonly Vector2 Minimum = new(1280f, 720f);
	private static readonly Vector2 Roomy = new(1600f, 900f);

	private LoadoutEditor _editor;
	private Control _frame;
	private Label _modePill;
	private PanelContainer _modeBox;
	private readonly Button[] _tabs = new Button[3];
	private HBoxContainer _platform;
	private readonly Button[] _platforms = new Button[3];
	private MenuButton _buildPicker;
	private MenuButton _presetPicker;
	private Button _saveAs;
	private Control _kitPage;
	private ScrollContainer _kitScroll;
	private HBoxContainer _kitColumns;
	private VBoxContainer _kitLeft;
	private VBoxContainer _kitMiddle;
	private VBoxContainer _kitRight;
	private LoadoutStyle.SectionParts _armourSection;
	private LoadoutStyle.SectionParts _rigSection;
	private LoadoutStyle.SectionParts _weaponsSection;
	private ArmourDoll _doll;
	private RigView _rig;
	private WeaponCard _weapons;
	private PrimaryBench _bench;
	private PresetsPanel _presets;
	private LoadoutFooter _footer;
	private PanelContainer _saveAsPanel;
	private LineEdit _saveAsName;
	private readonly Button[] _saveAsSlots = new Button[LoadoutEditor.PresetCount];
	private bool _wide = true;
	private bool _laidOut;
	private bool _inGame;

	/// <summary>The screen's scale: how many pixels a unit of its layout takes.</summary>
	public float UiScale { get; private set; } = 1f;

	public LoadoutEditor Editor => _editor;

	public bool IsOpen => _editor is { IsOpen: true };

	/// <summary>The kit tab's three panels, the bench and the footer: for the engine checks.</summary>
	public RigView Rig => _rig;

	public ArmourDoll Doll => _doll;

	public PrimaryBench Bench => _bench;

	public LoadoutFooter Footer => _footer;

	public WeaponCard Weapons => _weapons;

	public PresetsPanel PresetsTab => _presets;

	/// <summary>The header's pickers and the Save as… row: for the checks' pointer.</summary>
	public MenuButton BuildPicker => _buildPicker;

	public MenuButton PresetPicker => _presetPicker;

	public Button SaveAsButton => _saveAs;

	public LineEdit SaveAsName => _saveAsName;

	public Button SaveAsSlot(int index) => _saveAsSlots[index];

	public Button PlatformSegment(Platform platform) => _platforms[(int)platform];

	public Button TabButton(EditorTab tab) => _tabs[(int)tab];

	/// <summary>Scrolls the Kit tab so <paramref name="control"/> is in view, as the wheel would.</summary>
	public void Reveal(Control control) => _kitScroll?.EnsureControlVisible(control);

	/// <summary>The width the layout is drawn at, in its own units.</summary>
	public float LayoutWidth => _frame?.Size.X ?? 0f;

	/// <summary>Whether the layout is in three columns (wide) or two (D52).</summary>
	public bool Wide => _wide;

	/// <summary>Raised when the screen closes, for whoever opened it.</summary>
	public event Action Closed;

	public override void _Ready()
	{
		Visible = false;
		MouseFilter = MouseFilterEnum.Stop;
		ProcessMode = ProcessModeEnum.Always;
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		Theme = GD.Load<Theme>("res://Ui/theme.tres");
		Resized += Layout;
	}

	public override void _ExitTree()
	{
		// The flag is process state and this node is what sets it, as the console's is.
		if (IsOpen && _inGame)
		{
			InputFocus.EndMenu();
		}
	}

	// ---- opening and closing -------------------------------------------------------------

	/// <summary>
	/// Opens on <paramref name="kit"/> in <paramref name="mode"/>: the saved kit from the main
	/// menu, the next spawn's or the one carried in a game. Nothing if it is already up or
	/// this process draws nothing.
	/// </summary>
	public void Open(EditorMode mode, LoadoutSelection kit, byte team, EditorCatalog catalog, bool inGame)
	{
		if (IsOpen || Bootstrap.IsDedicatedServer)
		{
			return;
		}

		if (_editor == null)
		{
			_editor = new LoadoutEditor(catalog ?? WeaponCatalog.EditorCatalogFor());
			Build();
		}

		SavedLoadouts saved = LoadoutLibrary.Saved;
		_editor.LoadPresets(saved.Presets, saved.Names);
		_editor.Open(mode, kit, team);
		_inGame = inGame;
		Visible = true;
		_saveAsPanel.Visible = false;
		if (_inGame)
		{
			InputFocus.BeginMenu();
		}

		Input.MouseMode = Input.MouseModeEnum.Visible;
		Layout();
		Redraw();
	}

	/// <summary>The locker's answer to the kit this screen asked for (<c>ServerKitResult</c>).</summary>
	public void Answer(KitRefusal refusal)
	{
		if (!IsOpen)
		{
			return;
		}

		LoadoutSelection asked = _editor.Kit;
		EditorOutcome outcome = _editor.Answer(refusal);
		if (outcome == EditorOutcome.Close)
		{
			// A kit taken is also the next spawn's (L-D11), and so the one kept.
			LoadoutLibrary.SaveCurrent(asked);
		}

		Act(outcome);
	}

	/// <summary>
	/// Called once a tick by the HUD with where the player stands: the editor closes the screen
	/// or changes its mode (LR-D23), and a pointer something else captured is put right.
	/// </summary>
	public void Refresh(in EditorSituation situation)
	{
		if (!IsOpen)
		{
			return;
		}

		EditorOutcome outcome = _editor.Refresh(situation);
		if (outcome != EditorOutcome.None)
		{
			Act(outcome);
		}

		if (IsOpen && !InputFocus.TextEntry && Input.MouseMode != Input.MouseModeEnum.Visible)
		{
			Input.MouseMode = Input.MouseModeEnum.Visible;
		}
	}

	/// <summary>Closes the screen as Escape does.</summary>
	public void Close() => Act(_editor?.Apply(EditorAction.Close) ?? EditorOutcome.None);

	private void Shut()
	{
		_editor?.Close();
		_presets?.CancelRename();
		Visible = false;
		if (_inGame)
		{
			InputFocus.EndMenu();
			CombatManager combat = CombatManager.Instance;
			if (combat is { LocalAwaitingRole: false, Local: { Team: Team.GroundForce } local } && !InputFocus.TextEntry
				&& !GetTree().Paused)
			{
				local.Character?.EnterFirstPerson();
			}
		}

		Closed?.Invoke();
	}

	// ---- actions --------------------------------------------------------------------------

	/// <summary>A key's or a button's action, through the editor.</summary>
	public void Apply(EditorAction action)
	{
		if (!IsOpen)
		{
			return;
		}

		HitRegion? region = ArmourDoll.RegionOf(action);
		if (region != null)
		{
			_doll.Highlight(region);
		}

		Act(_editor.Apply(action));
	}

	public void SelectTab(EditorTab tab) => Act(_editor.SelectTab(tab));

	/// <summary>
	/// Does what the editor said: draws again, saves, asks the server, closes. With
	/// <paramref name="footerOnly"/>, a preview: only the footer and the stats move.
	/// </summary>
	public void Act(EditorOutcome outcome, bool footerOnly = false)
	{
		switch (outcome)
		{
			case EditorOutcome.None:
				return;

			case EditorOutcome.Edited when footerOnly:
				RefreshFooter();
				return;

			case EditorOutcome.Edited:
				Redraw();
				return;

			case EditorOutcome.Save:
				LoadoutLibrary.SaveCurrent(_editor.Kit);
				Redraw();
				return;

			case EditorOutcome.SetNextSpawn:
				LoadoutLibrary.SaveCurrent(_editor.Kit);
				CombatManager.Instance?.RequestLoadout(_editor.Kit);
				Shut();
				return;

			case EditorOutcome.AskLocker:
				// Drawn first: on the authority the answer comes back inside the request and
				// may already have closed the screen when it returns.
				Redraw();
				CombatManager.Instance?.RequestLockerKit(_editor.Kit);
				return;

			case EditorOutcome.PresetsChanged:
				LoadoutLibrary.SavePresets(_editor.Presets, _editor.PresetNames);
				Redraw();
				return;

			case EditorOutcome.RenamePreset:
				if (_editor.Tab != EditorTab.Presets)
				{
					_editor.SelectTab(EditorTab.Presets);
				}

				Redraw();
				_presets.BeginRename(_editor.PresetFocus);
				return;

			case EditorOutcome.Close:
				Shut();
				return;
		}
	}

	/// <summary>
	/// The screen's keys (D55), in <c>_Input</c> ahead of the pause menu, so that Escape closes
	/// the screen and not the game. Only keys the editor has a meaning for are taken, none while
	/// the console or a preset's name field is typing; the loadout action (<c>L</c>) closes it.
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (!IsOpen || InputFocus.TextEntry || @event is not InputEventKey { Pressed: true } key)
		{
			return;
		}

		if (_presets.Renaming || GetViewport().GuiGetFocusOwner() is LineEdit)
		{
			if (key.Keycode == Key.Escape && !key.Echo)
			{
				_presets.CancelRename();
				_saveAsPanel.Visible = false;
				GetViewport().SetInputAsHandled();
			}

			return;
		}

		if (_saveAsPanel.Visible && key.Keycode == Key.Escape)
		{
			_saveAsPanel.Visible = false;
			GetViewport().SetInputAsHandled();
			return;
		}

		if (_inGame && !key.Echo && @event.IsActionPressed("loadout"))
		{
			GetViewport().SetInputAsHandled();
			Close();
			return;
		}

		EditorAction action = _editor.ActionOf(key.Keycode);
		bool repeats = action is EditorAction.FocusNext or EditorAction.FocusPrevious or EditorAction.PreviousOption
			or EditorAction.NextOption or EditorAction.PresetNext or EditorAction.PresetPrevious;
		if (action == EditorAction.None || (key.Echo && !repeats))
		{
			return;
		}

		GetViewport().SetInputAsHandled();
		Apply(action);
	}

	// ---- drawing --------------------------------------------------------------------------

	/// <summary>Reads the editor again everywhere: the header, the tab on show and the footer.</summary>
	public void Redraw()
	{
		if (_editor == null || _frame == null)
		{
			return;
		}

		EditorTab tab = _editor.Tab;
		for (int i = 0; i < _tabs.Length; i++)
		{
			PaintTab(_tabs[i], (int)tab == i);
		}

		_modePill.Text = _editor.Mode switch
		{
			EditorMode.SavedKit => "SAVED KIT",
			EditorMode.NextSpawn => "NEXT SPAWN",
			_ => "WEAPON LOCKER · TAKE NOW",
		};
		Color tone = _editor.Mode switch
		{
			EditorMode.SavedKit => LoadoutStyle.Good,
			EditorMode.NextSpawn => LoadoutStyle.Info,
			_ => LoadoutStyle.Accent,
		};
		_modePill.AddThemeColorOverride("font_color", tone);
		_modeBox.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(new Color(tone, 0.08f), new Color(tone, 0.45f), 1, 3, 5f));

		PrimaryBuild build = _editor.Kit.Build;
		_platform.Visible = tab == EditorTab.Primary;
		_buildPicker.Visible = tab == EditorTab.Primary;

		// Two columns are 1280 wide: the bench's switch and picker take the preset picker's room.
		_presetPicker.Visible = _wide || tab != EditorTab.Primary;
		for (int i = 0; i < _platforms.Length; i++)
		{
			LoadoutStyle.SetSegment(_platforms[i], (int)build.Platform == i);
		}

		_buildPicker.Text = $"BUILD   {KitReadouts.BuildName(build)}  ▾";
		int active = _editor.ActivePreset;
		_presetPicker.Text = active >= 0
			? $"PRESET   {_editor.PresetNames[active]}{(_editor.PresetEdited ? "  · edited" : string.Empty)}  ▾"
			: "PRESET   —  ▾";
		PopupMenu presets = _presetPicker.GetPopup();
		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			presets.SetItemText(i, $"{i + 1}   {_editor.PresetNames[i]}");
			_saveAsSlots[i].Text = $"{i + 1}  {_editor.PresetNames[i]}";
		}

		_kitPage.Visible = tab == EditorTab.Kit;
		_bench.Visible = tab == EditorTab.Primary;
		_presets.Visible = tab == EditorTab.Presets;

		switch (tab)
		{
			case EditorTab.Kit:
				_armourSection.Right.Text = _doll.WeightText;
				_rigSection.Right.Text = _rig.SlotsText;
				_doll.Refresh();
				_rig.Refresh();
				_weapons.Refresh();
				break;
			case EditorTab.Primary:
				_bench.Refresh();
				break;
			default:
				_presets.Refresh();
				break;
		}

		_footer.Refresh();
	}

	/// <summary>A preview moved (a hovered option, a dragged item): only the footer and the bench's stats follow it.</summary>
	public void RefreshFooter()
	{
		if (_editor == null || _frame == null)
		{
			return;
		}

		_footer.Refresh();
		if (_editor.Tab == EditorTab.Primary)
		{
			_bench.Refresh();
		}
	}

	private static void PaintTab(Button tab, bool on)
	{
		var under = new StyleBoxFlat
		{
			BgColor = Colors.Transparent,
			BorderColor = on ? LoadoutStyle.Accent : Colors.Transparent,
			BorderWidthBottom = 3,
		};
		under.SetContentMarginAll(10f);
		tab.AddThemeStyleboxOverride("normal", under);
		tab.AddThemeStyleboxOverride("hover", under);
		tab.AddThemeStyleboxOverride("pressed", under);
		tab.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
		Color ink = on ? LoadoutStyle.Text : LoadoutStyle.Muted;
		tab.AddThemeColorOverride("font_color", ink);
		tab.AddThemeColorOverride("font_hover_color", LoadoutStyle.Text);
		tab.AddThemeColorOverride("font_pressed_color", LoadoutStyle.Text);
	}

	// ---- layout ---------------------------------------------------------------------------

	/// <summary>
	/// Fits the screen to the window: at 1600 × 900 or more it is scaled up to fill it in three
	/// columns; under that it is laid out at the window's size, in two columns below
	/// <see cref="WideWidth"/>, scaled down below 1280 × 720 to fit (D52).
	/// </summary>
	private void Layout()
	{
		if (_frame == null)
		{
			return;
		}

		Vector2 window = Size;
		if (window.X <= 0f || window.Y <= 0f)
		{
			return;
		}

		float scale = window.X >= Roomy.X && window.Y >= Roomy.Y
			? Math.Min(window.X / Roomy.X, window.Y / Roomy.Y)
			: Math.Clamp(Math.Min(Math.Min(window.X / Minimum.X, window.Y / Minimum.Y), 1f), 0.5f, 1f);
		UiScale = scale;
		_frame.Scale = new Vector2(scale, scale);
		_frame.Position = Vector2.Zero;
		_frame.Size = window / scale;
		SetWide(_frame.Size.X >= WideWidth);
	}

	/// <summary>Three columns — armour, rig, weapons — or two, with the weapons under the armour.</summary>
	private void SetWide(bool wide)
	{
		if (_laidOut && wide == _wide)
		{
			return;
		}

		_laidOut = true;
		_wide = wide;
		Node parent = _weaponsSection.Frame.GetParent();
		parent?.RemoveChild(_weaponsSection.Frame);
		(wide ? _kitRight : _kitLeft).AddChild(_weaponsSection.Frame);
		_kitRight.Visible = wide;
		_weaponsSection.Frame.SizeFlagsVertical = wide ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin;
		_kitScroll.VerticalScrollMode = wide ? ScrollContainer.ScrollMode.Disabled : ScrollContainer.ScrollMode.Auto;
	}

	private void Build()
	{
		var background = new ColorRect { Color = new Color(LoadoutStyle.Bg, 0.97f), MouseFilter = MouseFilterEnum.Stop };
		background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(background);

		_frame = new Control { MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_frame);

		var page = new VBoxContainer();
		page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		page.AddThemeConstantOverride("separation", 0);
		_frame.AddChild(page);

		BuildHeader(page);

		var bodyMargin = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		bodyMargin.AddThemeConstantOverride("margin_left", 16);
		bodyMargin.AddThemeConstantOverride("margin_right", 16);
		bodyMargin.AddThemeConstantOverride("margin_top", 12);
		bodyMargin.AddThemeConstantOverride("margin_bottom", 10);
		page.AddChild(bodyMargin);

		var body = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
		bodyMargin.AddChild(body);

		BuildKitPage(body);

		_bench = new PrimaryBench(this);
		_bench.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		body.AddChild(_bench);

		_presets = new PresetsPanel(this);
		_presets.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		body.AddChild(_presets);

		var footMargin = new MarginContainer();
		footMargin.AddThemeConstantOverride("margin_left", 16);
		footMargin.AddThemeConstantOverride("margin_right", 16);
		footMargin.AddThemeConstantOverride("margin_bottom", 12);
		page.AddChild(footMargin);
		_footer = new LoadoutFooter(this);
		footMargin.AddChild(_footer);

		BuildSaveAs();
		Layout();
	}

	private void BuildHeader(VBoxContainer page)
	{
		var header = new PanelContainer { CustomMinimumSize = new Vector2(0f, 56f) };
		var bar = new StyleBoxFlat
		{
			BgColor = new Color(LoadoutStyle.Bg, 0.95f),
			BorderColor = LoadoutStyle.Line,
			BorderWidthBottom = 1,
		};
		bar.SetContentMarginAll(0f);
		bar.ContentMarginLeft = 20f;
		bar.ContentMarginRight = 20f;
		header.AddThemeStyleboxOverride("panel", bar);
		page.AddChild(header);

		HBoxContainer row = LoadoutStyle.Row(header, 12);
		row.MouseFilter = MouseFilterEnum.Pass;
		LoadoutStyle.Label(row, "LOADOUT", LoadoutStyle.Text, 18);

		_modeBox = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
		row.AddChild(_modeBox);
		_modePill = LoadoutStyle.Label(_modeBox, string.Empty, LoadoutStyle.Accent, 11, mono: true);

		HBoxContainer tabs = LoadoutStyle.Row(row, 4);
		tabs.MouseFilter = MouseFilterEnum.Pass;
		string[] names = { "KIT", "PRIMARY   Tab", "PRESETS" };
		for (int i = 0; i < _tabs.Length; i++)
		{
			var tab = (EditorTab)i;
			_tabs[i] = new Button { Text = names[i], FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
			_tabs[i].AddThemeFontSizeOverride("font_size", 13);
			_tabs[i].Pressed += () => SelectTab(tab);
			tabs.AddChild(_tabs[i]);
		}

		LoadoutStyle.Spacer(row);

		_platform = LoadoutStyle.Row(row, 2);
		_platform.MouseFilter = MouseFilterEnum.Pass;
		_platform.CustomMinimumSize = new Vector2(156f, 0f);
		_platform.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		string[] platforms = { "none", "rifle", "pump" };
		for (int i = 0; i < _platforms.Length; i++)
		{
			int index = i;
			_platforms[i] = LoadoutStyle.Segment(_platform, platforms[i], () => Act(_editor.Choose(BuildPart.Platform, index)));
			_platforms[i].AddThemeFontSizeOverride("font_size", 12);
		}

		_buildPicker = Picker(row);
		_buildPicker.CustomMinimumSize = new Vector2(196f, 0f);
		_buildPicker.ClipText = true;
		PopupMenu builds = _buildPicker.GetPopup();
		for (int i = 0; i < KitReadouts.NamedBuilds.Length; i++)
		{
			builds.AddItem(KitReadouts.NamedBuilds[i].Name, i);
		}

		builds.IdPressed += id => Act(_editor.ChooseBuild(KitReadouts.NamedBuilds[(int)id].Build));

		_presetPicker = Picker(row);
		PopupMenu presets = _presetPicker.GetPopup();
		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			presets.AddItem(LoadoutEditor.DefaultPresetName(i), i);
		}

		presets.IdPressed += id => Act(_editor.UsePreset((int)id));

		_saveAs = LoadoutStyle.Button(row, "Save as…", OpenSaveAs);
		_saveAs.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		Button close = LoadoutStyle.Button(row, "Close   Esc", () => Apply(EditorAction.Close));
		close.SizeFlagsVertical = SizeFlags.ShrinkCenter;
	}

	private static MenuButton Picker(HBoxContainer row)
	{
		var picker = new MenuButton
		{
			FocusMode = FocusModeEnum.None,
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			Flat = false,
			MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		LoadoutStyle.Paint(picker, false);
		picker.AddThemeFontSizeOverride("font_size", 12);
		row.AddChild(picker);
		return picker;
	}

	private void BuildKitPage(Control body)
	{
		_kitPage = new Control();
		_kitPage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		body.AddChild(_kitPage);

		_kitScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		_kitScroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_kitPage.AddChild(_kitScroll);

		_kitColumns = new HBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		_kitColumns.AddThemeConstantOverride("separation", 12);
		_kitScroll.AddChild(_kitColumns);

		_kitLeft = Column(_kitColumns, 1.25f);
		_kitMiddle = Column(_kitColumns, 1f);
		_kitRight = Column(_kitColumns, 0.75f);

		_armourSection = LoadoutStyle.Section(_kitLeft, "Armour", "helmet · vest · modules");
		_doll = new ArmourDoll(this);
		_armourSection.Content.AddChild(_doll);

		_rigSection = LoadoutStyle.Section(_kitMiddle, "Chest rig", "4 chest · 6 cummerbund");
		_rig = new RigView(this);
		_rigSection.Content.AddChild(_rig);

		_weaponsSection = LoadoutStyle.Section(_kitRight, "Weapons", string.Empty);
		_weapons = new WeaponCard(this);
		_weaponsSection.Content.AddChild(_weapons);
	}

	private static VBoxContainer Column(HBoxContainer row, float ratio)
	{
		var column = new VBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = ratio,
		};
		column.AddThemeConstantOverride("separation", 12);
		row.AddChild(column);
		return column;
	}

	// ---- Save as… --------------------------------------------------------------------------

	private void BuildSaveAs()
	{
		_saveAsPanel = new PanelContainer { Visible = false };
		_saveAsPanel.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(LoadoutStyle.Panel2, LoadoutStyle.Accent, 1, 6, 14f));
		_saveAsPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
		_saveAsPanel.Position = new Vector2(-560f, 60f);
		_frame.AddChild(_saveAsPanel);

		VBoxContainer column = LoadoutStyle.Column(_saveAsPanel, 8);
		LoadoutStyle.Heading(column, "Save the kit as a preset");
		_saveAsName = new LineEdit
		{
			PlaceholderText = "a name, or leave it as the slot's",
			MaxLength = LoadoutEditor.PresetNameLength,
			CustomMinimumSize = new Vector2(320f, 0f),
		};
		column.AddChild(_saveAsName);
		HBoxContainer slots = LoadoutStyle.Row(column, 6);
		slots.MouseFilter = MouseFilterEnum.Pass;
		for (int i = 0; i < _saveAsSlots.Length; i++)
		{
			int index = i;
			_saveAsSlots[i] = LoadoutStyle.Button(slots, string.Empty, () => SaveAs(index), size: 12);
		}

		LoadoutStyle.Button(column, "Cancel   Esc", () => _saveAsPanel.Visible = false, size: 12);
	}

	private void OpenSaveAs()
	{
		if (!IsOpen)
		{
			return;
		}

		_saveAsPanel.Visible = !_saveAsPanel.Visible;
		_saveAsPanel.Position = new Vector2(_frame.Size.X - 580f, 60f);
		_saveAsName.Text = string.Empty;
		if (_saveAsPanel.Visible)
		{
			_saveAsName.GrabFocus();
		}
	}

	private void SaveAs(int index)
	{
		string name = _saveAsName.Text;
		_saveAsName.ReleaseFocus();
		_saveAsPanel.Visible = false;
		Act(_editor.StorePreset(index, name));
	}
}
