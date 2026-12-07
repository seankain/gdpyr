using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The Kit tab's armour (docs/ARMOUR_LAYERS.md §5): the three layers side by side, each a
/// column of what its pieces weigh, the share of hits they cover, how fast the kit sprints and
/// how far it slides with them on, how long a full stamina meter lasts at a sprint, and the
/// hits it takes to kill against each rifle round — every figure worked out for the kit as it
/// stands with that layer in place of the one it wears, by the read-outs the footer uses
/// (<see cref="LoadoutEditor.ReadoutOf"/>). The worn layer's column is lit; another column's
/// figure is green where it beats the worn layer's and red where it falls short. A click on a
/// layer's heading wears it, <c>V</c> steps to the next, and the pointer over a heading
/// previews it in the footer. Under the table, the body wearing the chosen layer, each piece
/// in its protection class's colour, and the layer's pieces and movement in words.
/// </summary>
public partial class ArmourDoll : VBoxContainer
{
	private readonly LoadoutScreen _screen;
	private readonly Button[] _segments = new Button[ArmourLayers.All.Length];
	private readonly List<Line> _lines = new();
	private Canvas _body;
	private Label _title;
	private Label _pieces;
	private Label _movement;
	private Label _coverage;

	/// <summary>
	/// One row of the table: its name, the figure it reads off a layer's read-out, how that
	/// figure is printed, and whether more of it is better (+1) or worse (−1).
	/// </summary>
	private sealed class Line
	{
		public string Name;
		public Func<BodyArmourTier, KitReadout, float> Figure;
		public Func<float, string> Print;
		public int Sense;
		public Label[] Cells;
	}

	public ArmourDoll(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 10);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	private void Build()
	{
		var table = new GridContainer { Columns = 1 + ArmourLayers.All.Length, MouseFilter = MouseFilterEnum.Pass };
		table.AddThemeConstantOverride("h_separation", 10);
		table.AddThemeConstantOverride("v_separation", 4);
		AddChild(table);

		HBoxContainer corner = LoadoutStyle.Row(table, 6);
		LoadoutStyle.Heading(corner, "Layer", 10);
		LoadoutStyle.Key(corner, "V", 9);
		for (int i = 0; i < ArmourLayers.All.Length; i++)
		{
			BodyArmourTier layer = ArmourLayers.All[i];
			Button segment = LoadoutStyle.Segment(table, ArmourLayers.LabelOf(layer), () => Choose(layer));
			segment.CustomMinimumSize = new Vector2(84f, 26f);
			segment.MouseEntered += () => _screen.Act(_screen.Editor.HoverArmour(layer), footerOnly: true);
			segment.MouseExited += () => _screen.Act(_screen.Editor.ClearHover(), footerOnly: true);
			_segments[i] = segment;
		}

		AddLine(table, "armour", (layer, _) => ArmourLayers.WeightKg(layer), kg => $"{KitReadouts.Fixed(kg, 1)} kg", -1);
		AddLine(table, "covers", (_, r) => r.Coverage, share => $"{KitReadouts.Percent(share)} %", +1);
		AddLine(table, "sprint", (_, r) => r.SprintSpeed, speed => $"{KitReadouts.Fixed(speed, 1)} m/s", +1);
		AddLine(table, "slide", (_, r) => r.SlideMeters, metres => metres > 0f ? $"{KitReadouts.Fixed(metres, 1)} m" : "—", +1);
		AddLine(table, "stamina", (_, r) => r.SprintSeconds, seconds => $"{KitReadouts.Fixed(seconds, 1)} s", +1);
		ReferenceRound[] rounds = _screen.Editor.Catalog.Rounds;
		for (int i = 0; i < rounds.Length; i++)
		{
			int round = i;
			AddLine(table, $"hits · {ShortName(rounds[i].Name)}", (_, r) => (float)r.HitsToKill[round],
				hits => KitReadouts.Fixed(hits, 1), +1);
		}

		var rule = new ColorRect { Color = LoadoutStyle.Line, CustomMinimumSize = new Vector2(0f, 1f), MouseFilter = MouseFilterEnum.Ignore };
		AddChild(rule);

		HBoxContainer below = LoadoutStyle.Row(this, 14);
		below.SizeFlagsVertical = SizeFlags.ExpandFill;
		_body = new Canvas
		{
			Paint = DrawBody,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(150f, 285f),
		};
		below.AddChild(_body);

		VBoxContainer words = LoadoutStyle.Column(below, 6);
		words.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_title = LoadoutStyle.Label(words, string.Empty, LoadoutStyle.Text, 14);
		_pieces = Wrapped(words, LoadoutStyle.Muted, 10, mono: true);
		_movement = Wrapped(words, LoadoutStyle.Text, 11);
		_coverage = Wrapped(words, LoadoutStyle.Muted, 11);

		LoadoutStyle.Heading(words, "Protection class", 10);
		var legend = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
		legend.AddThemeConstantOverride("h_separation", 12);
		legend.AddThemeConstantOverride("v_separation", 4);
		words.AddChild(legend);
		Swatch(legend, LoadoutStyle.Tier1, "1 · rated to 5.56");
		Swatch(legend, LoadoutStyle.Tier2, "2 · to .300");
		Swatch(legend, LoadoutStyle.Tier3, "3 · to .308");
		Swatch(legend, LoadoutStyle.Uniform, "uncovered");
	}

	private void AddLine(GridContainer table, string name, Func<BodyArmourTier, KitReadout, float> figure,
		Func<float, string> print, int sense)
	{
		var line = new Line { Name = name, Figure = figure, Print = print, Sense = sense, Cells = new Label[ArmourLayers.All.Length] };
		LoadoutStyle.Label(table, name, LoadoutStyle.Muted, 11);
		for (int i = 0; i < line.Cells.Length; i++)
		{
			line.Cells[i] = LoadoutStyle.Label(table, string.Empty, LoadoutStyle.Muted, 12, mono: true, align: HorizontalAlignment.Center);
		}

		_lines.Add(line);
	}

	private static Label Wrapped(Control parent, Color colour, int size, bool mono = false)
	{
		Label label = LoadoutStyle.Label(parent, string.Empty, colour, size, mono);
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		label.CustomMinimumSize = new Vector2(180f, 0f);
		return label;
	}

	private static void Swatch(Control row, Color colour, string text)
	{
		HBoxContainer pair = LoadoutStyle.Row(row, 4);
		pair.AddChild(new ColorRect
		{
			Color = colour,
			CustomMinimumSize = new Vector2(9f, 9f),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Ignore,
		});
		LoadoutStyle.Label(pair, text, LoadoutStyle.Muted, 10);
	}

	/// <summary>A round's name up to its first alternative: <c>5.56 mm / .223</c> → <c>5.56 mm</c>.</summary>
	private static string ShortName(string name)
	{
		int slash = name.IndexOf(" / ", StringComparison.Ordinal);
		return slash > 0 ? name[..slash] : name;
	}

	private void Choose(BodyArmourTier layer) => _screen.Act(_screen.Editor.ChooseArmour(layer));

	/// <summary>A layer's heading: for the checks' pointer.</summary>
	public Button SegmentFor(BodyArmourTier layer) =>
		ArmourLayers.IsLayer(layer) ? _segments[ArmourLayers.IndexOf(layer)] : null;

	/// <summary>A cell of the table as printed — <c>CellText("sprint", BodyArmourTier.Light)</c> — for the checks; null for no such row.</summary>
	public string CellText(string row, BodyArmourTier layer)
	{
		foreach (Line line in _lines)
		{
			if (line.Name == row && ArmourLayers.IsLayer(layer))
			{
				return line.Cells[ArmourLayers.IndexOf(layer)].Text;
			}
		}

		return null;
	}

	/// <summary>The panel heading's weight: the worn layer's pieces.</summary>
	public string WeightText => $"{KitReadouts.Fixed(ArmourLayers.WeightKg(ArmourLayers.LayerOf(_screen.Editor.Kit)), 1)} kg";

	public void Refresh()
	{
		LoadoutEditor editor = _screen.Editor;
		LoadoutSelection kit = editor.Kit;
		BodyArmourTier worn = ArmourLayers.LayerOf(kit);
		int chosen = ArmourLayers.IndexOf(worn);
		var readouts = new KitReadout[ArmourLayers.All.Length];
		for (int i = 0; i < readouts.Length; i++)
		{
			readouts[i] = editor.ReadoutOf(ArmourLayers.Wear(kit, ArmourLayers.All[i]));
			LoadoutStyle.SetSegment(_segments[i], i == chosen);
		}

		foreach (Line line in _lines)
		{
			float wornFigure = line.Figure(worn, readouts[chosen]);
			string wornText = line.Print(wornFigure);
			for (int i = 0; i < readouts.Length; i++)
			{
				float figure = line.Figure(ArmourLayers.All[i], readouts[i]);
				string text = line.Print(figure);
				line.Cells[i].Text = text;
				int better = i == chosen || text == wornText ? 0 : Math.Sign(figure - wornFigure) * line.Sense;
				line.Cells[i].AddThemeColorOverride("font_color", i == chosen ? LoadoutStyle.Text : LoadoutStyle.Verdict(better));
			}
		}

		KitReadout readout = readouts[chosen];
		_title.Text = $"{ArmourLayers.LabelOf(worn)} · {KitReadouts.Fixed(ArmourLayers.WeightKg(worn), 1)} kg";
		_pieces.Text = ArmourLayers.DescribePieces(worn);
		_movement.Text = MovementText(worn, kit, editor);
		_coverage.Text = $"Covers {Covered(kit)}: {KitReadouts.Percent(readout.Coverage)} % of hits on the measured spread. "
			+ "A round above a piece's class keeps less of its share: .50 goes through everything but a heavy plate.";
		_body.QueueRedraw();
	}

	/// <summary>
	/// The layer's movement in words: its sprint, slide and drain factors against the medium
	/// layer's, and the drain the kit's equipment adds on top (§3.2).
	/// </summary>
	private static string MovementText(BodyArmourTier layer, in LoadoutSelection kit, LoadoutEditor editor)
	{
		EditorCatalog catalog = editor.Catalog;
		float equipment = Sim.Loadout.EquipmentKg(kit, catalog.Parts);
		float load = Stamina.LoadFactor(equipment, catalog.ReferenceEquipmentKg);
		return $"Sprint × {KitReadouts.Fixed(ArmourLayers.SprintFactor(layer), 2)} · slide speed × {KitReadouts.Fixed(ArmourLayers.SlideBoost(layer), 2)}"
			+ $" · slide time × {KitReadouts.Fixed(ArmourLayers.SlideLength(layer), 2)} · stamina drain × {KitReadouts.Fixed(ArmourLayers.DrainFactor(layer), 2)},"
			+ $" and × {KitReadouts.Fixed(load, 2)} for {KitReadouts.Fixed(equipment, 1)} kg of equipment"
			+ $" (the default kit carries {KitReadouts.Fixed(catalog.ReferenceEquipmentKg, 1)} kg).";
	}

	/// <summary>The regions the kit's pieces cover, in words: <c>head and torso</c>.</summary>
	private static string Covered(in LoadoutSelection kit)
	{
		ArmourSet armour = Sim.Loadout.ArmourOf(kit);
		var covered = new List<string>(HitRegions.Count);
		foreach (HitRegion region in new[] { HitRegion.Head, HitRegion.Neck, HitRegion.Torso, HitRegion.Arms, HitRegion.Groin, HitRegion.Legs })
		{
			if (armour[region].Tier != BodyArmourTier.None)
			{
				covered.Add(region == HitRegion.Legs ? "thighs" : region.ToString().ToLowerInvariant());
			}
		}

		return covered.Count switch
		{
			0 => "nothing",
			1 => covered[0],
			_ => $"{string.Join(", ", covered.GetRange(0, covered.Count - 1))} and {covered[^1]}",
		};
	}

	private void DrawBody(Canvas canvas)
	{
		LoadoutSelection kit = _screen.Editor.Kit;
		BuildDrawing.Body(new Pen(canvas, new Rect2(Vector2.Zero, canvas.Size), BuildDrawing.BodyView), kit.Helmet, kit.Armour, kit.Modules);
	}
}
