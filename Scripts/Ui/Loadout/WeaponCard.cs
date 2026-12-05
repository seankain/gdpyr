using System;
using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The Kit tab's weapons (§7.1, #127): the primary card, drawing the build from its parts and
/// opening the bench (<c>Tab</c>); the secondary card, the pistol and its spare count; and
/// <i>hits to kill</i>, the kit's expected hits against 5.56, .300, .308 and .50 from the rule
/// the server applies (<see cref="BodyArmour.ExpectedHitsToKill"/>), beside no armour's.
/// </summary>
public partial class WeaponCard : VBoxContainer
{
	private readonly LoadoutScreen _screen;
	private Label _platform;
	private Label _primaryWeight;
	private Canvas _gun;
	private readonly BuildRender _render = new();
	private Label _primaryName;
	private Label _primaryParts;
	private Label _primaryStats;
	private Label _pistolLine;
	private GridContainer _hits;
	private Label[] _hitCells;

	public WeaponCard(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 10);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	private static PanelContainer Card(Control parent)
	{
		var card = new PanelContainer();
		card.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(LoadoutStyle.Panel2, LoadoutStyle.Line2, 1, 5, 10f));
		parent.AddChild(card);
		return card;
	}

	private void Build()
	{
		VBoxContainer primary = LoadoutStyle.Column(Card(this), 4);
		HBoxContainer head = LoadoutStyle.Row(primary, 8);
		LoadoutStyle.Heading(head, "Primary", 10);
		var pill = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
		pill.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(Colors.Transparent, LoadoutStyle.Line2, 1, 3, 3f));
		head.AddChild(pill);
		_platform = LoadoutStyle.Label(pill, string.Empty, LoadoutStyle.Muted, 9, mono: true);
		LoadoutStyle.Spacer(head);
		_primaryWeight = LoadoutStyle.Label(head, string.Empty, LoadoutStyle.Text, 10, mono: true);

		_gun = new Canvas(DrawGun, new Vector2(200f, 72f)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_gun.AddChild(_render);
		primary.AddChild(_gun);
		_primaryName = LoadoutStyle.Label(primary, string.Empty, LoadoutStyle.Text, 13);
		_primaryParts = LoadoutStyle.Label(primary, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		_primaryParts.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_primaryStats = LoadoutStyle.Label(primary, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		Button edit = LoadoutStyle.Button(primary, "Edit primary ▸   Tab", () => _screen.SelectTab(EditorTab.Primary), size: 12);
		edit.AddThemeColorOverride("font_color", LoadoutStyle.Accent);

		VBoxContainer secondary = LoadoutStyle.Column(Card(this), 4);
		HBoxContainer secondHead = LoadoutStyle.Row(secondary, 8);
		LoadoutStyle.Heading(secondHead, "Secondary", 10);
		LoadoutStyle.Spacer(secondHead);
		LoadoutStyle.Label(secondHead, "in base kit", LoadoutStyle.Muted, 10);
		HBoxContainer pistolRow = LoadoutStyle.Row(secondary, 10);
		pistolRow.AddChild(new Canvas(c => BuildDrawing.Pistol(new Pen(c, new Rect2(Vector2.Zero, c.Size), BuildDrawing.PistolView)),
			new Vector2(74f, 54f)));
		VBoxContainer pistolText = LoadoutStyle.Column(pistolRow, 2);
		LoadoutStyle.Label(pistolText, "Pistol · 9 mm", LoadoutStyle.Text, 13);
		_pistolLine = LoadoutStyle.Label(pistolText, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		Label note = LoadoutStyle.Label(pistolText, "Spare magazines are rig items: no rig slot, no spare.", LoadoutStyle.Muted, 10);
		note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		note.CustomMinimumSize = new Vector2(150f, 0f);

		VBoxContainer hits = LoadoutStyle.Column(Card(this), 4);
		hits.SizeFlagsVertical = SizeFlags.ExpandFill;
		HBoxContainer hitsHead = LoadoutStyle.Row(hits, 8);
		LoadoutStyle.Heading(hitsHead, "Hits to kill", 10);
		LoadoutStyle.Spacer(hitsHead);
		LoadoutStyle.Label(hitsHead, "expected, all regions", LoadoutStyle.Muted, 10);

		_hits = new GridContainer { Columns = 4 };
		_hits.AddThemeConstantOverride("h_separation", 14);
		_hits.AddThemeConstantOverride("v_separation", 4);
		hits.AddChild(_hits);
		foreach (string column in new[] { "Round", "this kit", "no armour", string.Empty })
		{
			LoadoutStyle.Label(_hits, column, LoadoutStyle.Muted, 10);
		}

		int rounds = _screen.Editor.Catalog.Rounds.Length;
		_hitCells = new Label[rounds * 4];
		for (int i = 0; i < rounds; i++)
		{
			_hitCells[(i * 4) + 0] = LoadoutStyle.Label(_hits, _screen.Editor.Catalog.Rounds[i].Name, LoadoutStyle.Text, 12, mono: true);
			_hitCells[(i * 4) + 1] = LoadoutStyle.Label(_hits, string.Empty, LoadoutStyle.Text, 12, mono: true, align: HorizontalAlignment.Right);
			_hitCells[(i * 4) + 2] = LoadoutStyle.Label(_hits, string.Empty, LoadoutStyle.Muted, 12, mono: true, align: HorizontalAlignment.Right);
			_hitCells[(i * 4) + 3] = LoadoutStyle.Label(_hits, string.Empty, LoadoutStyle.Muted, 11, mono: true, align: HorizontalAlignment.Right);
		}

		Label source = LoadoutStyle.Label(hits, "From the rule the server applies (BodyArmour), over the measured hit spread, so the screen cannot disagree with a fight.",
			LoadoutStyle.Muted, 10);
		source.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		source.CustomMinimumSize = new Vector2(150f, 0f);
	}

	/// <summary>The hits-to-kill table's "this kit" cell for round <paramref name="index"/>, as printed: for the checks.</summary>
	public string HitsText(int index) => _hitCells[(index * 4) + 1].Text;

	public void Refresh()
	{
		LoadoutEditor editor = _screen.Editor;
		LoadoutSelection kit = editor.Kit;
		PrimaryParts parts = editor.Catalog.Parts;
		PrimaryStats stats = editor.PrimaryStats;
		_platform.Text = kit.Build.Platform.ToString().ToUpperInvariant();
		_primaryWeight.Text = kit.Build.HasPrimary ? $"{KitReadouts.Fixed(stats.WeightKg, 2)} kg" : "0 kg";
		ReceiverPart receiver = parts.Receiver(kit.Build.Platform, kit.Build.Receiver);
		if (receiver == null)
		{
			_primaryName.Text = "No primary";
			_primaryParts.Text = "the pistol and the hammer";
			_primaryStats.Text = string.Empty;
		}
		else
		{
			string barrel = parts.Barrels(kit.Build.Platform)[kit.Build.Barrel].Name;
			string stock = parts.Stocks(kit.Build.Platform)[kit.Build.Stock].Name;
			_primaryName.Text = $"{receiver.Label} · {barrel} barrel";
			_primaryParts.Text = kit.Build.Platform == Platform.Rifle
				? $"{stock} stock · {parts.Optics[kit.Build.Optic].Name} · {stats.Capacity}-round · {(kit.Build.StartMode == FireMode.Semi ? "semi" : "auto")}"
				: $"{stock} · {parts.TubeNames[kit.Build.Tube]} tube, {stats.Capacity} shells";
			string damage = stats.Pellets > 1 ? $"{stats.Pellets}×{KitReadouts.Fixed(stats.RoundDamage, 0)}" : KitReadouts.Fixed(stats.RoundDamage, 0);
			_primaryStats.Text = $"dmg {damage}   pen {KitReadouts.Fixed(stats.Penetration, 1)}   {KitReadouts.Fixed(stats.RoundsPerMinute, 0)} rpm   kick {KitReadouts.Fixed(stats.KickDegrees, 2)}°";
		}

		KitReadout readout = editor.Readout;
		_pistolLine.Text = $"{Sim.Loadout.PistolMagazineRounds} loaded + {readout.PistolReserve} spare";

		KitReadout bare = editor.ReadoutOf(new LoadoutSelection { Build = kit.Build, Rig = kit.Rig });
		for (int i = 0; i < editor.Catalog.Rounds.Length; i++)
		{
			double now = readout.HitsToKill[i];
			double none = bare.HitsToKill[i];
			_hitCells[(i * 4) + 1].Text = KitReadouts.Fixed((float)now, 1);
			_hitCells[(i * 4) + 2].Text = KitReadouts.Fixed((float)none, 1);
			_hitCells[(i * 4) + 3].Text = KitReadouts.HitsGain(now, none);
		}

		_gun.QueueRedraw();
	}

	private void DrawGun(Canvas canvas)
	{
		PrimaryBuild build = _screen.Editor.Kit.Build;
		if (!build.HasPrimary)
		{
			return;
		}

		// The bench's render of the models (#129, D57 (b)) in the drawing's frame, else the drawing.
		var pen = new Pen(canvas, new Rect2(Vector2.Zero, canvas.Size), BuildDrawing.GunView);
		Rect2 frame = pen.MapRect(0f, 0f, BuildDrawing.GunView.X, BuildDrawing.GunView.Y);
		var pixels = new Vector2I((int)MathF.Round(frame.Size.X), (int)MathF.Round(frame.Size.Y));
		DrawnFromModels = _render.Show(build, null, pixels);
		if (DrawnFromModels)
		{
			canvas.DrawTextureRect(_render.GetTexture(), new Rect2(frame.Position, pixels), false);
			return;
		}

		BuildDrawing.Gun(pen, build);
	}

	/// <summary>Whether the card's gun was last drawn from its models rather than the 2D drawing.</summary>
	public bool DrawnFromModels { get; private set; }

	/// <summary>The card's modelled render of the build.</summary>
	public BuildRender Render => _render;
}
