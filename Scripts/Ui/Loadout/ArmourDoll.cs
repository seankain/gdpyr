using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The Kit tab's armour (§7.1, #127): a front-view figure with a chip per piece and a leader
/// line from the chip to its region. The helmet and the vest are segmented choices; the
/// neck, arm, groin and thigh pieces toggles. Each piece is drawn in its protection class's
/// colour; a region with no piece stays the uniform's. Under it, the classes and the share
/// of hits the kit covers. Every chip has a key (<see cref="LoadoutEditor.ActionOf"/>):
/// <c>H</c>, <c>V</c>, <c>N</c>, <c>A</c>, <c>G</c>, <c>T</c>.
/// </summary>
public partial class ArmourDoll : VBoxContainer
{
	private static readonly HitRegion[] Left = { HitRegion.Head, HitRegion.Neck, HitRegion.Arms };
	private static readonly HitRegion[] Right = { HitRegion.Torso, HitRegion.Groin, HitRegion.Legs };

	private readonly LoadoutScreen _screen;
	private readonly Dictionary<HitRegion, Chip> _chips = new();
	private Control _figure;
	private Canvas _body;
	private Canvas _leads;
	private Label _coverage;
	private HitRegion? _selected;

	private sealed class Chip
	{
		public PanelContainer Frame;
		public Label Weight;
		public Label Value;
		public Label Detail;
		public Button[] Segments;
		public Button Toggle;
	}

	public ArmourDoll(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 8);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	/// <summary>The region the last key or click acted on, outlined on the body and its chip.</summary>
	public void Highlight(HitRegion? region)
	{
		_selected = region;
		Refresh();
	}

	private void Build()
	{
		_figure = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(500f, 420f) };
		AddChild(_figure);

		var row = new HBoxContainer();
		row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		row.AddThemeConstantOverride("separation", 6);
		_figure.AddChild(row);

		// Over the figure, under nothing: a leader line ends on the piece it names.
		_leads = new Canvas { Paint = DrawLeads };
		_leads.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_figure.AddChild(_leads);
		row.SortChildren += _leads.QueueRedraw;

		VBoxContainer left = Side(row);
		_body = new Canvas
		{
			Paint = DrawBody,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(150f, 300f),
		};
		row.AddChild(_body);
		VBoxContainer right = Side(row);

		foreach (HitRegion region in Left)
		{
			_chips[region] = NewChip(left, region);
		}

		foreach (HitRegion region in Right)
		{
			_chips[region] = NewChip(right, region);
		}

		var rule = new ColorRect { Color = LoadoutStyle.Line, CustomMinimumSize = new Vector2(0f, 1f), MouseFilter = MouseFilterEnum.Ignore };
		AddChild(rule);

		HBoxContainer legend = LoadoutStyle.Row(this, 12);
		LoadoutStyle.Heading(legend, "Protection class", 10);
		Swatch(legend, LoadoutStyle.Tier1, "1 · rated to 5.56");
		Swatch(legend, LoadoutStyle.Tier2, "2 · to .300");
		Swatch(legend, LoadoutStyle.Tier3, "3 · to .308");
		Swatch(legend, LoadoutStyle.Uniform, "uncovered");

		_coverage = LoadoutStyle.Label(this, string.Empty, LoadoutStyle.Muted, 11);
		_coverage.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_coverage.CustomMinimumSize = new Vector2(300f, 0f);
	}

	private static VBoxContainer Side(HBoxContainer row)
	{
		var column = new VBoxContainer { CustomMinimumSize = new Vector2(168f, 0f), Alignment = BoxContainer.AlignmentMode.Center };
		column.AddThemeConstantOverride("separation", 14);
		row.AddChild(column);
		return column;
	}

	private static void Swatch(HBoxContainer row, Color colour, string text)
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

	private Chip NewChip(VBoxContainer parent, HitRegion region)
	{
		var chip = new Chip { Frame = new PanelContainer() };
		chip.Frame.AddThemeStyleboxOverride("panel", LoadoutStyle.Chip(false));
		chip.Frame.MouseEntered += () => Hover(region, true);
		chip.Frame.MouseExited += () => Hover(region, false);
		parent.AddChild(chip.Frame);

		VBoxContainer column = LoadoutStyle.Column(chip.Frame, 2);
		HBoxContainer title = LoadoutStyle.Row(column, 6);
		LoadoutStyle.Heading(title, PieceTitle(region), 10);
		LoadoutStyle.Key(title, KeyOf(region), 9);
		LoadoutStyle.Spacer(title);
		chip.Weight = LoadoutStyle.Label(title, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		chip.Value = LoadoutStyle.Label(column, string.Empty, LoadoutStyle.Text, 14);
		chip.Detail = LoadoutStyle.Label(column, string.Empty, LoadoutStyle.Muted, 10, mono: true);

		if (region is HitRegion.Head or HitRegion.Torso)
		{
			BodyArmourTier[] tiers = region == HitRegion.Head
				? new[] { BodyArmourTier.None, BodyArmourTier.Light, BodyArmourTier.Heavy }
				: new[] { BodyArmourTier.None, BodyArmourTier.Light, BodyArmourTier.Medium, BodyArmourTier.Heavy };
			HBoxContainer segments = LoadoutStyle.Row(column, 3);
			segments.MouseFilter = MouseFilterEnum.Pass;
			chip.Segments = new Button[tiers.Length];
			for (int i = 0; i < tiers.Length; i++)
			{
				BodyArmourTier tier = tiers[i];
				chip.Segments[i] = LoadoutStyle.Segment(segments, TierLabel(region, tier), () => Choose(region, tier));
				chip.Segments[i].SetMeta("tier", (int)tier);
			}
		}
		else
		{
			chip.Toggle = new Button
			{
				Flat = true,
				FocusMode = FocusModeEnum.None,
				Alignment = HorizontalAlignment.Left,
				MouseDefaultCursorShape = CursorShape.PointingHand,
			};
			chip.Toggle.AddThemeFontSizeOverride("font_size", 11);
			chip.Toggle.Pressed += () => Toggle(region);
			column.AddChild(chip.Toggle);
		}

		return chip;
	}

	private void Hover(HitRegion region, bool inside)
	{
		if (inside)
		{
			_selected = region;
		}
		else if (_selected == region)
		{
			_selected = null;
		}

		Refresh();
	}

	private void Choose(HitRegion region, BodyArmourTier tier)
	{
		_selected = region;
		LoadoutEditor editor = _screen.Editor;
		EditorOutcome outcome = region == HitRegion.Head ? editor.ChooseHelmet(tier) : editor.ChooseVest(tier);
		_screen.Act(outcome == EditorOutcome.None ? EditorOutcome.Edited : outcome);
	}

	private void Toggle(HitRegion region)
	{
		_selected = region;
		_screen.Act(_screen.Editor.ToggleModule(ModuleOf(region)));
	}

	/// <summary>The helmet's or the vest's segment for <paramref name="tier"/>: for the checks' pointer.</summary>
	public Button SegmentFor(HitRegion region, BodyArmourTier tier)
	{
		if (!_chips.TryGetValue(region, out Chip chip) || chip.Segments == null)
		{
			return null;
		}

		foreach (Button segment in chip.Segments)
		{
			if ((int)segment.GetMeta("tier") == (int)tier)
			{
				return segment;
			}
		}

		return null;
	}

	/// <summary>A module's toggle: for the checks' pointer.</summary>
	public Button ToggleFor(HitRegion region) => _chips.TryGetValue(region, out Chip chip) ? chip.Toggle : null;

	/// <summary>The module bit a region's toggle sets.</summary>
	public static ArmourModules ModuleOf(HitRegion region) => region switch
	{
		HitRegion.Neck => ArmourModules.Neck,
		HitRegion.Arms => ArmourModules.Arms,
		HitRegion.Groin => ArmourModules.Groin,
		HitRegion.Legs => ArmourModules.Legs,
		_ => ArmourModules.None,
	};

	/// <summary>The region a key's action is about, to outline it.</summary>
	public static HitRegion? RegionOf(EditorAction action) => action switch
	{
		EditorAction.CycleHelmet => HitRegion.Head,
		EditorAction.CycleVest => HitRegion.Torso,
		EditorAction.ToggleNeck => HitRegion.Neck,
		EditorAction.ToggleArms => HitRegion.Arms,
		EditorAction.ToggleGroin => HitRegion.Groin,
		EditorAction.ToggleLegs => HitRegion.Legs,
		_ => null,
	};

	private static string PieceTitle(HitRegion region) => region switch
	{
		HitRegion.Head => "Helmet",
		HitRegion.Torso => "Vest",
		HitRegion.Legs => "Legs",
		_ => region.ToString(),
	};

	private static string KeyOf(HitRegion region) => region switch
	{
		HitRegion.Head => "H",
		HitRegion.Torso => "V",
		HitRegion.Neck => "N",
		HitRegion.Arms => "A",
		HitRegion.Groin => "G",
		_ => "T",
	};

	private static string TierLabel(HitRegion region, BodyArmourTier tier) => tier switch
	{
		BodyArmourTier.None => "none",
		BodyArmourTier.Light => region == HitRegion.Head ? "std" : "light",
		BodyArmourTier.Medium => "med",
		_ => "heavy",
	};

	/// <summary>A piece's name: <c>Standard</c>, <c>Medium</c>, <c>Collar</c>, <c>Plate</c>.</summary>
	public static string PieceName(HitRegion region, BodyArmourTier tier) => tier == BodyArmourTier.None ? "uncovered" : region switch
	{
		HitRegion.Head => tier == BodyArmourTier.Heavy ? "Heavy" : "Standard",
		HitRegion.Torso => tier switch { BodyArmourTier.Light => "Light", BodyArmourTier.Medium => "Medium", _ => "Heavy" },
		HitRegion.Neck => "Collar",
		HitRegion.Arms => "Guards, pair",
		HitRegion.Groin => "Plate",
		_ => "Thigh guards",
	};

	public void Refresh()
	{
		LoadoutSelection kit = _screen.Editor.Kit;
		ArmourSet armour = Sim.Loadout.ArmourOf(kit);
		foreach ((HitRegion region, Chip chip) in _chips)
		{
			BodyArmourState piece = armour[region];
			BodyArmourTier tier = piece.Tier;
			bool worn = tier != BodyArmourTier.None;
			chip.Frame.AddThemeStyleboxOverride("panel", LoadoutStyle.Chip(_selected == region));
			chip.Value.Text = PieceName(region, tier);
			chip.Value.AddThemeColorOverride("font_color", worn ? LoadoutStyle.Text : LoadoutStyle.Muted);
			chip.Detail.Text = worn
				? $"prot {BodyArmour.ProtectionClass(tier)} · {BodyArmour.Share(region, tier) * 100f:0}% · {BodyArmour.MaxPoints(region, tier)} pts"
				: "—";

			if (chip.Segments != null)
			{
				chip.Weight.Text = worn ? $"{KitReadouts.Fixed(BodyArmour.WeightKg(region, tier), 1)} kg" : "0 kg";
				foreach (Button segment in chip.Segments)
				{
					LoadoutStyle.SetSegment(segment, (int)segment.GetMeta("tier") == (int)tier);
				}
			}
			else
			{
				float kg = BodyArmour.WeightKg(region, BodyArmourTier.Light);
				chip.Weight.Text = worn ? $"{KitReadouts.Fixed(kg, 1)} kg" : $"+{KitReadouts.Fixed(kg, 1)} kg";
				chip.Toggle.Text = worn ? "◉  fitted" : "○  add module";
				chip.Toggle.AddThemeColorOverride("font_color", worn ? LoadoutStyle.Accent : LoadoutStyle.Muted);
				chip.Toggle.AddThemeColorOverride("font_hover_color", LoadoutStyle.Text);
			}
		}

		KitReadout readout = _screen.Editor.Readout;
		var covered = new List<string>(6);
		foreach (HitRegion region in new[] { HitRegion.Head, HitRegion.Neck, HitRegion.Torso, HitRegion.Arms, HitRegion.Groin, HitRegion.Legs })
		{
			if (armour[region].Tier != BodyArmourTier.None)
			{
				covered.Add(region == HitRegion.Legs ? "thighs" : region.ToString().ToLowerInvariant());
			}
		}

		_coverage.Text = covered.Count == 0
			? "No armour: every hit lands on the uniform. A round above a piece's class keeps less of its share."
			: $"Covers {Join(covered)}: {KitReadouts.Percent(readout.Coverage)} % of hits on the measured spread (§4.2). "
				+ "A round above a piece's class keeps less of its share: .50 goes through everything but a heavy plate.";
		_body.QueueRedraw();
		_leads.QueueRedraw();
	}

	private static string Join(List<string> items) =>
		items.Count == 1 ? items[0] : $"{string.Join(", ", items.GetRange(0, items.Count - 1))} and {items[^1]}";

	/// <summary>The panel heading's weight: every piece worn.</summary>
	public string WeightText => $"{KitReadouts.Fixed(Sim.Loadout.ArmourOf(_screen.Editor.Kit).WeightKg, 1)} kg";

	private Pen BodyPen() => new(_body, new Rect2(Vector2.Zero, _body.Size), BuildDrawing.BodyView);

	private void DrawBody(Canvas canvas)
	{
		LoadoutSelection kit = _screen.Editor.Kit;
		BuildDrawing.Body(BodyPen(), kit.Helmet, kit.Armour, kit.Modules, _selected);
	}

	private void DrawLeads(Canvas canvas)
	{
		if (_body.Size.X <= 0f)
		{
			return;
		}

		Transform2D toLeads = canvas.GetGlobalTransform().AffineInverse();
		Pen pen = BodyPen();
		foreach ((HitRegion region, Chip chip) in _chips)
		{
			bool left = System.Array.IndexOf(Left, region) >= 0;
			Rect2 rect = chip.Frame.GetRect();
			Vector2 edge = new(left ? rect.End.X : rect.Position.X, rect.Position.Y + (rect.Size.Y * 0.4f));
			Vector2 from = toLeads * (chip.Frame.GetParent<Control>().GetGlobalTransform() * edge);
			Vector2 to = toLeads * (_body.GetGlobalTransform() * pen.Map(BuildDrawing.BodyAnchor(region)));
			bool selected = _selected == region;
			Color colour = selected ? LoadoutStyle.Accent : LoadoutStyle.Line2;
			canvas.DrawLine(from, to, colour, selected ? 1.6f : 1.2f, true);
			canvas.DrawCircle(to, selected ? 4f : 3f, colour);
		}
	}
}
