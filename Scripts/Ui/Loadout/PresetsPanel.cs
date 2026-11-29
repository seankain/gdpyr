using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The Presets tab (LR-D24, #130): the four named kits kept in <c>user://loadouts.cfg</c>, each
/// with what it is, what it weighs and the speed it leaves; load one, keep the kit as one,
/// rename or delete one. The arrows move between rows, Space loads, <c>S</c> keeps, <c>F2</c>
/// renames and <c>Del</c> deletes (<see cref="LoadoutEditor.ActionOf"/>).
/// </summary>
public partial class PresetsPanel : VBoxContainer
{
	private readonly LoadoutScreen _screen;
	private readonly Row[] _rows = new Row[LoadoutEditor.PresetCount];
	private Label _current;
	private Label _file;
	private int _renaming = -1;

	private sealed class Row
	{
		public PanelContainer Frame;
		public Label Name;
		public LineEdit Edit;
		public Label Kit;
		public Label Load;
		public Button Use;
		public Button Store;
		public Button Rename;
		public Button Delete;
	}

	public PresetsPanel(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 10);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	/// <summary>Whether a preset's name is being typed: the screen leaves the keys to the field.</summary>
	public bool Renaming => _renaming >= 0;

	private void Build()
	{
		VBoxContainer section = LoadoutStyle.Section(this, "Presets", "four named kits, kept between games", out Label right);
		right.Text = "↑ ↓ row · Space load · S keep · F2 rename · Del delete";

		var currentCard = new PanelContainer();
		currentCard.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(LoadoutStyle.Panel2, LoadoutStyle.Line, 1, 5, 10f));
		section.AddChild(currentCard);
		VBoxContainer currentColumn = LoadoutStyle.Column(currentCard, 2);
		LoadoutStyle.Heading(currentColumn, "The kit on the screen", 10);
		_current = LoadoutStyle.Label(currentColumn, string.Empty, LoadoutStyle.Text, 12, mono: true);
		_current.AutowrapMode = TextServer.AutowrapMode.WordSmart;

		for (int i = 0; i < _rows.Length; i++)
		{
			_rows[i] = NewRow(section, i);
		}

		_file = LoadoutStyle.Label(section, string.Empty, LoadoutStyle.Muted, 10);
		_file.AutowrapMode = TextServer.AutowrapMode.WordSmart;
	}

	private Row NewRow(VBoxContainer parent, int index)
	{
		var row = new Row { Frame = new PanelContainer() };
		row.Frame.GuiInput += e =>
		{
			if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
			{
				_screen.Act(_screen.Editor.FocusPreset(index));
			}
		};
		parent.AddChild(row.Frame);

		HBoxContainer line = LoadoutStyle.Row(row.Frame, 12);
		line.MouseFilter = MouseFilterEnum.Pass;
		LoadoutStyle.Key(line, (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), 11);

		VBoxContainer text = LoadoutStyle.Column(line, 2);
		text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		row.Name = LoadoutStyle.Label(text, string.Empty, LoadoutStyle.Text, 15);
		row.Edit = new LineEdit
		{
			Visible = false,
			MaxLength = LoadoutEditor.PresetNameLength,
			CustomMinimumSize = new Vector2(220f, 0f),
			SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
		};
		row.Edit.TextSubmitted += name => FinishRename(index, name);
		row.Edit.FocusExited += () =>
		{
			if (_renaming == index)
			{
				FinishRename(index, row.Edit.Text);
			}
		};
		text.AddChild(row.Edit);
		row.Kit = LoadoutStyle.Label(text, string.Empty, LoadoutStyle.Muted, 11, mono: true);
		row.Kit.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		row.Kit.CustomMinimumSize = new Vector2(300f, 0f);

		row.Load = LoadoutStyle.Label(line, string.Empty, LoadoutStyle.Text, 12, mono: true, align: HorizontalAlignment.Right);
		row.Load.CustomMinimumSize = new Vector2(120f, 0f);
		row.Use = LoadoutStyle.Button(line, "Load  Space", () => _screen.Act(_screen.Editor.UsePreset(index)), size: 12);
		row.Store = LoadoutStyle.Button(line, "Keep here  S", () => _screen.Act(_screen.Editor.StorePreset(index)), size: 12);
		row.Rename = LoadoutStyle.Button(line, "Rename  F2", () => BeginRename(index), size: 12);
		row.Delete = LoadoutStyle.Button(line, "Delete  Del", () => _screen.Act(_screen.Editor.DeletePreset(index)), size: 12);
		foreach (Button button in new[] { row.Use, row.Store, row.Rename, row.Delete })
		{
			button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		}

		return row;
	}

	/// <summary>Shows the name field of <paramref name="index"/>, the name selected.</summary>
	public void BeginRename(int index)
	{
		if ((uint)index >= _rows.Length)
		{
			return;
		}

		_screen.Editor.FocusPreset(index);
		_renaming = index;
		Row row = _rows[index];
		row.Edit.Text = _screen.Editor.PresetNames[index];
		row.Name.Visible = false;
		row.Edit.Visible = true;
		row.Edit.GrabFocus();
		row.Edit.SelectAll();
		Refresh();
	}

	/// <summary>Leaves the name field: Enter or a click elsewhere keeps the name, Escape what it was.</summary>
	public void CancelRename()
	{
		if (_renaming < 0)
		{
			return;
		}

		Row row = _rows[_renaming];
		_renaming = -1;
		row.Edit.Visible = false;
		row.Name.Visible = true;
		row.Edit.ReleaseFocus();
		Refresh();
	}

	private void FinishRename(int index, string name)
	{
		if (_renaming != index)
		{
			return;
		}

		CancelRename();
		_screen.Act(_screen.Editor.RenamePreset(index, name));
	}

	public void Refresh()
	{
		LoadoutEditor editor = _screen.Editor;
		LoadoutSelection kit = editor.Kit;
		KitReadout now = editor.Readout;
		_current.Text = $"{WeaponCatalog.Describe(WeaponCatalog.Sanitize(kit))}\n{KitReadouts.Fixed(now.WeightKg, 1)} kg · {KitReadouts.Percent(now.SpeedScale)} %"
			+ (editor.ActivePreset >= 0 ? $" · from {editor.PresetNames[editor.ActivePreset]}{(editor.PresetEdited ? ", edited" : string.Empty)}" : string.Empty);
		for (int i = 0; i < _rows.Length; i++)
		{
			Row row = _rows[i];
			LoadoutSelection preset = editor.Presets[i];
			KitReadout readout = editor.ReadoutOf(preset);
			bool focused = editor.PresetFocus == i;
			bool active = editor.ActivePreset == i;
			row.Frame.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(active ? LoadoutStyle.Hex("201c16") : LoadoutStyle.Panel2,
				focused ? LoadoutStyle.Accent : LoadoutStyle.Line2, focused ? 2 : 1, 5, 10f));
			row.Name.Text = editor.PresetNames[i] + (active ? (editor.PresetEdited ? "   · on the screen, edited" : "   · on the screen") : string.Empty);
			row.Kit.Text = WeaponCatalog.Describe(WeaponCatalog.Sanitize(preset));
			row.Load.Text = $"{KitReadouts.Fixed(readout.WeightKg, 1)} kg · {KitReadouts.Percent(readout.SpeedScale)} %";
			row.Use.Disabled = preset == kit;
			row.Store.Disabled = preset == kit;
			row.Delete.Disabled = preset == editor.Catalog.DefaultKit && editor.PresetNames[i] == LoadoutEditor.DefaultPresetName(i);
		}

		_file.Text = $"Kept in {LoadoutLibrary.Path}, with the current kit, which joining a side sends as your first spawn's.";
		foreach (string note in LoadoutLibrary.Notes)
		{
			_file.Text += $"\n{note}";
		}
	}
}
