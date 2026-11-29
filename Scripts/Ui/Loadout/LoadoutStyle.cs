using System;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The loadout screen's look (docs/LOADOUT_V2.md §7): the mockups' palette
/// (<c>docs/loadout-v2/mockups/style.css</c>), the protection classes' colours, and the
/// handful of widgets every panel is built from — a panel with a heading, a chip, a
/// segmented choice, a toggle, a key cap and a button that never takes the keyboard's focus
/// (the screen's keys are its own table, <see cref="LoadoutEditor.ActionOf"/>). Built in code
/// on <c>Ui/theme.tres</c>, as the rest of the HUD is.
/// </summary>
public static class LoadoutStyle
{
	public static readonly Color Bg = Hex("0e1113");
	public static readonly Color Bg2 = Hex("121619");
	public static readonly Color Panel = Hex("161b1f");
	public static readonly Color Panel2 = Hex("1b2126");
	public static readonly Color Panel3 = Hex("222a30");
	public static readonly Color Line = Hex("2b343b");
	public static readonly Color Line2 = Hex("38434c");
	public static readonly Color Text = Hex("dfe4e7");
	public static readonly Color Muted = Hex("8b979f");
	public static readonly Color Faint = Hex("5d6870");
	public static readonly Color Accent = Hex("e2a344");
	public static readonly Color AccentDim = Hex("6b5129");
	public static readonly Color AccentBg = Hex("2a2219");
	public static readonly Color AccentInk = Hex("1b1408");
	public static readonly Color Good = Hex("72c48f");
	public static readonly Color GoodBg = Hex("1a2a20");
	public static readonly Color Bad = Hex("e2705f");
	public static readonly Color BadBg = Hex("2d1b18");
	public static readonly Color Info = Hex("72aede");

	/// <summary>Protection class 1 (light vest, standard helmet, every module): khaki, as remote players' vest bands (LOADOUT.md §7.5).</summary>
	public static readonly Color Tier1 = Hex("b9a77a");

	/// <summary>Class 2 (medium vest): olive.</summary>
	public static readonly Color Tier2 = Hex("7f8c5c");

	/// <summary>Class 3 (heavy vest, heavy helmet): charcoal.</summary>
	public static readonly Color Tier3 = Hex("59616a");

	/// <summary>The uniform: what a region with no piece over it is drawn as.</summary>
	public static readonly Color Uniform = Hex("363e37");

	public static readonly Color Steel = Hex("2c3338");
	public static readonly Color Steel2 = Hex("3a434a");
	public static readonly Color SteelEdge = Hex("56636d");
	public static readonly Color SteelDark = Hex("23292d");
	public static readonly Color Detail = Hex("59656e");
	public static readonly Color Brass = Hex("c9a54a");

	/// <summary>The weapons, ammunition and armour shares of the load bar (§7.1).</summary>
	public static readonly Color LoadWeapons = Hex("9aa8ad");
	public static readonly Color LoadAmmunition = Hex("c9a54a");
	public static readonly Color LoadArmour = Hex("7f8c5c");

	private static Font _mono;

	/// <summary>The numbers' font: a monospaced system font where there is one, else the theme's.</summary>
	public static Font Mono => _mono ??= new SystemFont
	{
		FontNames = new[] { "JetBrains Mono", "DejaVu Sans Mono", "Menlo", "Consolas", "Liberation Mono", "monospace" },
	};

	public static Font Sans => ThemeDB.FallbackFont;

	public static Color Hex(string rgb) => Color.FromHtml(rgb);

	/// <summary>A protection class's colour (LR-D9): 1 khaki, 2 olive, 3 charcoal.</summary>
	public static Color TierColour(BodyArmourTier tier) => tier switch
	{
		BodyArmourTier.Light => Tier1,
		BodyArmourTier.Medium => Tier2,
		BodyArmourTier.Heavy => Tier3,
		_ => Uniform,
	};

	/// <summary>Better is green, worse red, the same muted.</summary>
	public static Color Verdict(int better) => better > 0 ? Good : better < 0 ? Bad : Muted;

	// ---- style boxes -------------------------------------------------------------------

	public static StyleBoxFlat Box(Color bg, Color border, int borderWidth = 1, int radius = 5, float pad = 0f)
	{
		var box = new StyleBoxFlat
		{
			BgColor = bg,
			BorderColor = border,
			BorderWidthLeft = borderWidth,
			BorderWidthTop = borderWidth,
			BorderWidthRight = borderWidth,
			BorderWidthBottom = borderWidth,
			CornerRadiusTopLeft = radius,
			CornerRadiusTopRight = radius,
			CornerRadiusBottomLeft = radius,
			CornerRadiusBottomRight = radius,
			AntiAliasing = true,
		};
		box.SetContentMarginAll(pad);
		return box;
	}

	// ---- widgets ------------------------------------------------------------------------

	public static Label Label(Control parent, string text, Color colour, int size = 13, bool mono = false,
		HorizontalAlignment align = HorizontalAlignment.Left)
	{
		var label = new Label
		{
			Text = text,
			HorizontalAlignment = align,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		label.AddThemeColorOverride("font_color", colour);
		label.AddThemeFontSizeOverride("font_size", size);
		if (mono)
		{
			label.AddThemeFontOverride("font", Mono);
		}

		parent?.AddChild(label);
		return label;
	}

	/// <summary>A panel's small-caps heading: <c>ARMOUR  helmet · vest · modules      8.8 kg</c>.</summary>
	public static Label Heading(Control parent, string text, int size = 11) => Label(parent, text.ToUpperInvariant(), Muted, size);

	/// <summary>
	/// A button the mouse presses and the keyboard never focuses: the screen's keys are its
	/// own table, and a focused button would also take Space, Enter and the arrows.
	/// </summary>
	public static Button Button(Control parent, string text, Action pressed, bool primary = false, int size = 13)
	{
		var button = new Button
		{
			Text = text,
			FocusMode = Control.FocusModeEnum.None,
			MouseDefaultCursorShape = Control.CursorShape.PointingHand,
		};
		Paint(button, primary);
		button.AddThemeFontSizeOverride("font_size", size);
		if (pressed != null)
		{
			button.Pressed += pressed;
		}

		parent?.AddChild(button);
		return button;
	}

	/// <summary>Colours a button as the mockups' <c>.btn</c> or <c>.btn.primary</c>.</summary>
	public static void Paint(Button button, bool primary)
	{
		Color bg = primary ? Accent : Panel2;
		Color border = primary ? Accent : Line2;
		Color ink = primary ? AccentInk : Text;
		button.AddThemeStyleboxOverride("normal", Box(bg, border, 1, 4, 8f));
		button.AddThemeStyleboxOverride("hover", Box(primary ? bg.Lightened(0.08f) : Panel3, primary ? border : Muted, 1, 4, 8f));
		button.AddThemeStyleboxOverride("pressed", Box(primary ? bg.Darkened(0.1f) : Panel3, Accent, 1, 4, 8f));
		button.AddThemeStyleboxOverride("disabled", Box(primary ? AccentDim : Panel, Line, 1, 4, 8f));
		button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
		button.AddThemeColorOverride("font_color", ink);
		button.AddThemeColorOverride("font_hover_color", ink);
		button.AddThemeColorOverride("font_pressed_color", ink);
		button.AddThemeColorOverride("font_disabled_color", primary ? Hex("3d2c10") : Faint);
	}

	/// <summary>
	/// One option of a segmented choice (the mockups' <c>.seg span</c>): accent when chosen,
	/// dimmed when it cannot be chosen.
	/// </summary>
	public static Button Segment(Control parent, string text, Action pressed)
	{
		var button = new Button
		{
			Text = text.ToUpperInvariant(),
			FocusMode = Control.FocusModeEnum.None,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			MouseDefaultCursorShape = Control.CursorShape.PointingHand,
		};
		button.AddThemeFontSizeOverride("font_size", 10);
		button.Pressed += pressed;
		SetSegment(button, false);
		parent?.AddChild(button);
		return button;
	}

	public static void SetSegment(Button button, bool on)
	{
		Color bg = on ? Accent : Panel3;
		button.AddThemeStyleboxOverride("normal", Box(bg, bg, 0, 3, 3f));
		button.AddThemeStyleboxOverride("hover", Box(on ? bg : Line2, on ? bg : Line2, 0, 3, 3f));
		button.AddThemeStyleboxOverride("pressed", Box(Accent, Accent, 0, 3, 3f));
		button.AddThemeStyleboxOverride("disabled", Box(on ? bg : Panel, Panel, 0, 3, 3f));
		button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
		Color ink = on ? AccentInk : Muted;
		button.AddThemeColorOverride("font_color", ink);
		button.AddThemeColorOverride("font_hover_color", on ? AccentInk : Text);
		button.AddThemeColorOverride("font_pressed_color", AccentInk);
		button.AddThemeColorOverride("font_disabled_color", on ? AccentInk : Faint);
	}

	/// <summary>A key cap: <c>ENTER</c>, <c>Q</c>, <c>⌫</c>.</summary>
	public static PanelContainer Key(Control parent, string key, int size = 10)
	{
		var cap = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
		cap.AddThemeStyleboxOverride("panel", Box(Panel3, Line2, 1, 3, 2f));
		Label(cap, key, Text, size, mono: true, align: HorizontalAlignment.Center);
		parent?.AddChild(cap);
		return cap;
	}

	/// <summary>A panel built by <see cref="Section"/>: its frame, its heading's three labels and the box its content goes in.</summary>
	public sealed class SectionParts
	{
		public PanelContainer Frame;
		public Label Title;
		public Label Subtitle;
		public Label Right;
		public VBoxContainer Content;
	}

	/// <summary>A panel with the mockups' heading bar; returns the box its content goes in.</summary>
	public static VBoxContainer Section(Control parent, string title, string subtitle, out Label right,
		float separation = 8f)
	{
		SectionParts parts = Section(parent, title, subtitle, separation);
		right = parts.Right;
		return parts.Content;
	}

	/// <summary>A panel with the mockups' heading bar: <c>ARMOUR  helmet · vest · modules      8.8 kg</c>.</summary>
	public static SectionParts Section(Control parent, string title, string subtitle, float separation = 8f)
	{
		var parts = new SectionParts();
		var frame = new PanelContainer
		{
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			SizeFlagsVertical = Control.SizeFlags.ExpandFill,
		};
		frame.AddThemeStyleboxOverride("panel", Box(Panel, Line, 1, 6));
		parent?.AddChild(frame);
		parts.Frame = frame;

		var column = new VBoxContainer();
		column.AddThemeConstantOverride("separation", 0);
		frame.AddChild(column);

		var head = new MarginContainer();
		head.AddThemeConstantOverride("margin_left", 14);
		head.AddThemeConstantOverride("margin_right", 14);
		head.AddThemeConstantOverride("margin_top", 8);
		head.AddThemeConstantOverride("margin_bottom", 8);
		column.AddChild(head);

		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 10);
		head.AddChild(row);
		parts.Title = Label(row, title.ToUpperInvariant(), Text, 11);
		parts.Subtitle = Label(row, subtitle ?? string.Empty, Faint, 11, mono: true);
		parts.Subtitle.ClipText = true;
		parts.Subtitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		parts.Right = Label(row, string.Empty, Text, 11, mono: true, align: HorizontalAlignment.Right);

		var rule = new ColorRect { Color = Line, CustomMinimumSize = new Vector2(0f, 1f), MouseFilter = Control.MouseFilterEnum.Ignore };
		column.AddChild(rule);

		var body = new MarginContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		body.AddThemeConstantOverride("margin_left", 12);
		body.AddThemeConstantOverride("margin_right", 12);
		body.AddThemeConstantOverride("margin_top", 10);
		body.AddThemeConstantOverride("margin_bottom", 10);
		column.AddChild(body);

		var content = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		content.AddThemeConstantOverride("separation", (int)separation);
		body.AddChild(content);
		parts.Content = content;
		return parts;
	}

	/// <summary>A flat card: the mockups' <c>.chip</c>, accent-bordered when selected.</summary>
	public static StyleBoxFlat Chip(bool selected, bool dashed = false) =>
		selected ? Box(Hex("201c16"), Accent, 1, 5, 9f) : Box(Panel2, dashed ? Faint : Line2, 1, 5, 9f);

	public static HBoxContainer Row(Control parent, int separation = 8)
	{
		var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		row.AddThemeConstantOverride("separation", separation);
		parent?.AddChild(row);
		return row;
	}

	public static VBoxContainer Column(Control parent, int separation = 6)
	{
		var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		column.AddThemeConstantOverride("separation", separation);
		parent?.AddChild(column);
		return column;
	}

	public static Control Spacer(Control parent, bool horizontal = true)
	{
		var spacer = new Control
		{
			MouseFilter = Control.MouseFilterEnum.Ignore,
			SizeFlagsHorizontal = horizontal ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
			SizeFlagsVertical = horizontal ? Control.SizeFlags.Fill : Control.SizeFlags.ExpandFill,
		};
		parent?.AddChild(spacer);
		return spacer;
	}
}
