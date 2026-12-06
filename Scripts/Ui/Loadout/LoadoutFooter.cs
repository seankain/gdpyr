using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The screen's footer (§7.1, #127): the load as a bar stacked by weapons, ammunition and
/// armour, with the default kit (14.2 kg) and the speed floor (29.2 kg) marked; the speed
/// as a share and as walk and sprint, how far a slide carries or that the kit is too heavy to
/// slide, and how many seconds of sprint a full stamina meter holds (docs/ARMOUR_LAYERS.md §3);
/// the ammunition; the footer's message (a conversion, a refusal); and the mode's actions.
/// While an option is hovered or an item dragged it previews the kit that would leave:
/// <c>17.7 → 18.2 kg</c>.
/// </summary>
public partial class LoadoutFooter : PanelContainer
{
	/// <summary>The load bar's full length [kg]: room for the floor and the heaviest kits past it.</summary>
	public const float BarKg = 35f;

	private readonly LoadoutScreen _screen;
	private Label _marks;
	private Label _loadBig;
	private Label _loadSide;
	private Label _speedBig;
	private Label _speedSide;
	private Label _slide;
	private Label _stamina;
	private Label _ammo;
	private Label _ammoSecond;
	private Label _status;
	private Label _confirmNote;
	private Button _revert;
	private Button _default;
	private Button _confirm;
	private Canvas _bar;
	private KitReadout _now;
	private KitReadout _opened;
	private KitReadout _preview;
	private LoadParts _parts;
	private LoadParts _previewParts;

	public LoadoutFooter(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeStyleboxOverride("panel", LoadoutStyle.Box(LoadoutStyle.Panel, LoadoutStyle.Line, 1, 6));
		CustomMinimumSize = new Vector2(0f, 84f);
		Build();
	}

	public Button Confirm => _confirm;

	/// <summary>What the footer prints, cell by cell: for the checks.</summary>
	public string LoadText => _loadBig.Text;

	public string LoadSideText => _loadSide.Text;

	public string SpeedText => _speedBig.Text;

	public string SpeedSideText => _speedSide.Text;

	public string SlideText => _slide.Text;

	public string StaminaText => _stamina.Text;

	public string AmmoText => $"{_ammo.Text}\n{_ammoSecond.Text}";

	public string StatusText => _status.Text;

	private void Build()
	{
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 0);
		AddChild(row);

		VBoxContainer load = Cell(row, 300f);
		HBoxContainer loadHead = LoadoutStyle.Row(load);
		LoadoutStyle.Heading(loadHead, "Load");
		LoadoutStyle.Spacer(loadHead);
		_marks = LoadoutStyle.Label(loadHead, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		HBoxContainer loadLine = LoadoutStyle.Row(load, 10);
		_loadBig = LoadoutStyle.Label(loadLine, string.Empty, LoadoutStyle.Text, 22, mono: true);
		_loadSide = LoadoutStyle.Label(loadLine, string.Empty, LoadoutStyle.Muted, 11);
		_bar = new Canvas(DrawBar, new Vector2(240f, 10f)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		load.AddChild(_bar);

		VBoxContainer speed = Cell(row, 200f);
		LoadoutStyle.Heading(speed, "Speed");
		HBoxContainer speedLine = LoadoutStyle.Row(speed, 10);
		_speedBig = LoadoutStyle.Label(speedLine, string.Empty, LoadoutStyle.Text, 22, mono: true);
		_speedSide = LoadoutStyle.Label(speedLine, string.Empty, LoadoutStyle.Muted, 12, mono: true);
		_slide = LoadoutStyle.Label(speed, string.Empty, LoadoutStyle.Muted, 11);
		_stamina = LoadoutStyle.Label(speed, string.Empty, LoadoutStyle.Muted, 11);

		VBoxContainer ammo = Cell(row, 230f);
		LoadoutStyle.Heading(ammo, "Ammunition");
		_ammo = LoadoutStyle.Label(ammo, string.Empty, LoadoutStyle.Text, 12, mono: true);
		_ammoSecond = LoadoutStyle.Label(ammo, string.Empty, LoadoutStyle.Text, 12, mono: true);

		VBoxContainer actions = Cell(row, 0f, last: true);
		actions.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_status = LoadoutStyle.Label(actions, string.Empty, LoadoutStyle.Muted, 11);
		_status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_status.HorizontalAlignment = HorizontalAlignment.Right;
		_status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_status.CustomMinimumSize = new Vector2(160f, 0f);

		HBoxContainer buttons = LoadoutStyle.Row(actions, 8);
		LoadoutStyle.Spacer(buttons);
		_revert = LoadoutStyle.Button(buttons, "Revert  ⌫", () => _screen.Apply(EditorAction.Revert));
		_default = LoadoutStyle.Button(buttons, "Default  D", () => _screen.Apply(EditorAction.Default));
		_confirm = LoadoutStyle.Button(buttons, string.Empty, () => _screen.Apply(EditorAction.Confirm), primary: true, size: 14);
		_confirmNote = LoadoutStyle.Label(actions, string.Empty, LoadoutStyle.Muted, 10, align: HorizontalAlignment.Right);
		_confirmNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;

		// Never wider than the cell: a long line here would widen the whole page past the window.
		_confirmNote.ClipText = true;
		_status.ClipText = false;
	}

	private static VBoxContainer Cell(HBoxContainer row, float width, bool last = false)
	{
		var margin = new MarginContainer { CustomMinimumSize = new Vector2(width, 0f) };
		margin.AddThemeConstantOverride("margin_left", 14);
		margin.AddThemeConstantOverride("margin_right", 14);
		margin.AddThemeConstantOverride("margin_top", 8);
		margin.AddThemeConstantOverride("margin_bottom", 8);
		row.AddChild(margin);
		if (last)
		{
			margin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		}
		else
		{
			var rule = new ColorRect { Color = LoadoutStyle.Line, CustomMinimumSize = new Vector2(1f, 0f), MouseFilter = MouseFilterEnum.Ignore };
			row.AddChild(rule);
			row.MoveChild(rule, row.GetChildCount() - 1);
		}

		var column = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
		column.AddThemeConstantOverride("separation", 4);
		margin.AddChild(column);
		return column;
	}

	/// <summary>Reads the editor again: what the kit weighs and leaves, what it carries, and the mode's actions.</summary>
	public void Refresh()
	{
		LoadoutEditor editor = _screen.Editor;
		PrimaryParts parts = editor.Catalog.Parts;
		_now = editor.Readout;
		_opened = editor.OpenedReadout;
		_preview = editor.PreviewReadout;
		_parts = KitReadouts.Breakdown(editor.Kit, parts);
		_previewParts = KitReadouts.Breakdown(editor.Preview ?? editor.Kit, parts);
		bool previewing = editor.Preview != null;

		float reference = editor.Catalog.ReferenceKg;
		_marks.Text =
			$"default {KitReadouts.Fixed(reference, 1)} · speed floor {KitReadouts.Fixed(KitReadouts.FloorKg(reference), 1)} kg";

		_loadBig.Text = previewing
			? $"{KitReadouts.Fixed(_now.WeightKg, 1)} → {KitReadouts.Fixed(_preview.WeightKg, 1)} kg"
			: $"{KitReadouts.Fixed(_now.WeightKg, 1)} kg";
		float delta = _now.WeightKg - _opened.WeightKg;
		_loadSide.Text = previewing ? string.Empty
			: KitReadouts.Fixed(delta, 1) is "0.0" or "-0.0"
				? $"weapons {KitReadouts.Fixed(_parts.WeaponsKg, 1)} · ammo {KitReadouts.Fixed(_parts.AmmunitionKg, 1)} · armour {KitReadouts.Fixed(_parts.ArmourKg, 1)}"
				: $"{(delta > 0f ? "+" : "-")}{KitReadouts.Fixed(System.Math.Abs(delta), 1)} vs opened";
		_loadSide.AddThemeColorOverride("font_color", previewing || KitReadouts.Fixed(delta, 1) is "0.0" or "-0.0"
			? LoadoutStyle.Muted
			: LoadoutStyle.Verdict(delta > 0f ? -1 : 1));

		_speedBig.Text = previewing && KitReadouts.Percent(_preview.SpeedScale) != KitReadouts.Percent(_now.SpeedScale)
			? $"{KitReadouts.Percent(_now.SpeedScale)} → {KitReadouts.Percent(_preview.SpeedScale)} %"
			: $"{KitReadouts.Percent(_now.SpeedScale)} %";
		KitReadout shown = previewing ? _preview : _now;
		_speedSide.Text = $"{KitReadouts.Fixed(shown.WalkSpeed, 1)} / {KitReadouts.Fixed(shown.SprintSpeed, 1)} m/s";
		_slide.Text = shown.CanSlide ? $"✓ slides {KitReadouts.Fixed(shown.SlideMeters, 1)} m" : "✗ too heavy to slide";
		_slide.AddThemeColorOverride("font_color", shown.CanSlide ? LoadoutStyle.Muted : LoadoutStyle.Bad);
		string seconds = KitReadouts.Fixed(_now.SprintSeconds, 1);
		string previewSeconds = KitReadouts.Fixed(_preview.SprintSeconds, 1);
		_stamina.Text = previewing && previewSeconds != seconds
			? $"stamina {seconds} → {previewSeconds} s of sprint"
			: $"stamina {seconds} s of sprint";

		LoadoutSelection kit = editor.Kit;
		string round = PrimaryShortName(kit.Build, parts);
		string pistol = $"pistol {Sim.Loadout.PistolMagazineRounds} + {_now.PistolReserve}";
		_ammo.Text = kit.Build.HasPrimary ? $"{round} {_now.PrimaryLoaded} + {_now.PrimaryReserve} · {pistol}" : $"no primary · {pistol}";
		_ammoSecond.Text = $"grenades {_now.Grenades} of {Rig.MaxGrenades}";

		_status.Text = editor.StatusLine;
		_status.AddThemeColorOverride("font_color", editor.LastRefusal != KitRefusal.None ? LoadoutStyle.Bad : LoadoutStyle.Accent);

		_revert.Disabled = !editor.IsEnabled(EditorAction.Revert);
		_default.Disabled = !editor.IsEnabled(EditorAction.Default);
		_confirm.Disabled = !editor.IsEnabled(EditorAction.Confirm);
		_confirm.Text = $"{editor.ConfirmLabel.ToUpperInvariant()}  ⏎";
		_confirmNote.Text = editor.Mode switch
		{
			EditorMode.SavedKit => "kept between games; sent when you join a side",
			EditorMode.NextSpawn => "not at a locker: taken when you next spawn",
			_ => "and kept for the next spawn",
		};
		_bar.QueueRedraw();
	}

	/// <summary>How the ammunition line names the primary's rounds: <c>rifle</c>, <c>.308</c>, <c>12 ga</c>.</summary>
	public static string PrimaryShortName(in PrimaryBuild build, PrimaryParts parts)
	{
		if (!build.HasPrimary)
		{
			return "no primary";
		}

		if (build.Platform == Platform.Pump)
		{
			return build.Receiver == PrimaryBuild.ReceiverHesh ? "HESH" : "12 ga";
		}

		return build.Receiver == PrimaryBuild.Receiver556 ? "rifle" : parts.Receiver(build.Platform, build.Receiver)?.Label ?? "rifle";
	}

	private void DrawBar(Canvas canvas)
	{
		Vector2 size = canvas.Size;
		float h = 8f;
		float y = (size.Y - h) * 0.5f;
		canvas.DrawRect(new Rect2(0f, y, size.X, h), LoadoutStyle.Panel3);
		LoadParts parts = _screen.Editor.Preview != null ? _previewParts : _parts;
		float x = 0f;
		void Segment(float kg, Color colour)
		{
			float w = size.X * Mathf.Clamp(kg / BarKg, 0f, 1f);
			w = Mathf.Min(w, size.X - x);
			if (w > 0f)
			{
				canvas.DrawRect(new Rect2(x, y, w, h), colour);
				x += w;
			}
		}

		Segment(parts.WeaponsKg, LoadoutStyle.LoadWeapons);
		Segment(parts.AmmunitionKg, LoadoutStyle.LoadAmmunition);
		Segment(parts.ArmourKg, LoadoutStyle.LoadArmour);
		if (_screen.Editor.Preview != null)
		{
			float now = size.X * Mathf.Clamp(_parts.TotalKg / BarKg, 0f, 1f);
			canvas.DrawLine(new Vector2(now, y - 3f), new Vector2(now, y + h + 3f), LoadoutStyle.Accent, 2f);
		}

		float reference = _screen.Editor.Catalog.ReferenceKg;
		float defaultX = size.X * Mathf.Clamp(reference / BarKg, 0f, 1f);
		float floorX = size.X * Mathf.Clamp(KitReadouts.FloorKg(reference) / BarKg, 0f, 1f);
		canvas.DrawLine(new Vector2(defaultX, y - 4f), new Vector2(defaultX, y + h + 4f), LoadoutStyle.Text, 2f);
		canvas.DrawLine(new Vector2(floorX, y - 4f), new Vector2(floorX, y + h + 4f), LoadoutStyle.Bad, 2f);
	}
}
