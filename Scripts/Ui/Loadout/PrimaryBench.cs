using System;
using System.Collections.Generic;
using System.Globalization;
using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The Primary tab (§7.3, §7.4, #129): the build drawn from its parts with a chip and a leader
/// line per part; the focused part's picker along the bottom, one card per option with the
/// numbers that option changes, the hovered one previewed in the stats; and the stats column,
/// each figure against the kit as opened (D58), with the drop curve against the 5.56 default
/// from the integrator and torso hits to kill against each vest — or, for the pump, the tube,
/// the pattern panel at 10, 20 and 30 m and the other receiver's job. Clicking a part or
/// pressing <c>Q</c> / <c>E</c> opens its picker; the arrows choose. The platform switch and
/// the build picker sit in the screen's header.
/// </summary>
public partial class PrimaryBench : HBoxContainer
{
	private readonly LoadoutScreen _screen;
	private BenchStage _stage;
	private PickerRow _picker;
	private Label _stageTitle;
	private Label _stageNote;
	private Label _stageRight;
	private Label _pickerTitle;
	private Label _pickerNote;
	private Label _statsRight;
	private Canvas _rows;
	private VBoxContainer _rifleExtras;
	private VBoxContainer _pumpExtras;
	private Canvas _drop;
	private Label _dropLegend;
	private GridContainer _torso;
	private Label[] _torsoCells;
	private Label _penetrationNote;
	private Canvas _pattern;
	private Label _patternTitle;
	private Label _otherTitle;
	private Label _otherLines;
	private Label _otherNote;
	private StatRow[] _statRows = Array.Empty<StatRow>();

	public PrimaryBench(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 12);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	public BenchStage Stage => _stage;

	public PickerRow Picker => _picker;

	/// <summary>The stats column's rows as drawn: for the checks.</summary>
	public StatRow[] Rows => _statRows;

	/// <summary>
	/// The pattern panel's pellets on a standing player at 10, 20 and 30 m, as it draws them
	/// (§7.4): for the checks. Empty for a build without a pattern.
	/// </summary>
	public int[] PatternHits()
	{
		PrimaryStats stats = PrimaryBuild.Stats((Editor.Preview ?? Editor.Kit).Build, Editor.Catalog.Parts);
		if (stats.Explosive || stats.PatternDegrees <= 0f)
		{
			return Array.Empty<int>();
		}

		ReadOnlySpan<float> ranges = KitReadouts.PatternRanges;
		var hits = new int[ranges.Length];
		for (int i = 0; i < ranges.Length; i++)
		{
			hits[i] = KitReadouts.PelletsOnStanding(stats.PatternDegrees, ranges[i]);
		}

		return hits;
	}

	/// <summary>The drop the curve marks at 200 m [m], as it prints it: for the checks.</summary>
	public float MarkedDrop()
	{
		PrimaryBuild build = Editor.Kit.Build;
		return build.Platform != Platform.Rifle ? float.NaN
			: KitReadouts.DropAt(WeaponCatalog.RoundOf(build).Physics, Editor.PrimaryStats.MuzzleVelocity, KitReadouts.DropMarkMeters);
	}

	private LoadoutEditor Editor => _screen.Editor;

	private void Build()
	{
		VBoxContainer left = LoadoutStyle.Column(this, 12);
		left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		left.SizeFlagsStretchRatio = 2.4f;
		left.MouseFilter = MouseFilterEnum.Pass;

		LoadoutStyle.SectionParts stage = LoadoutStyle.Section(left, "Rifle", string.Empty);
		stage.Frame.SizeFlagsStretchRatio = 2.2f;
		_stageTitle = stage.Title;
		_stageNote = stage.Subtitle;
		_stageRight = stage.Right;
		_stage = new BenchStage(this)
		{
			SizeFlagsVertical = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(460f, 220f),
		};
		stage.Content.AddChild(_stage);

		LoadoutStyle.SectionParts picker = LoadoutStyle.Section(left, "Receiver", string.Empty);
		_pickerTitle = picker.Title;
		_pickerNote = picker.Subtitle;
		picker.Right.Text = "Q E: part · ← →: option · click: fit";
		_picker = new PickerRow(this) { CustomMinimumSize = new Vector2(460f, 112f), SizeFlagsVertical = SizeFlags.ExpandFill };
		picker.Content.AddChild(_picker);

		LoadoutStyle.SectionParts statsParts = LoadoutStyle.Section(this, "Stats", "against the kit as opened", 6f);
		statsParts.Frame.CustomMinimumSize = new Vector2(340f, 0f);
		_statsRight = statsParts.Right;

		// The column scrolls rather than push the bench past the footer: at 1280 × 720 the pump's
		// pattern panel and the other receiver's card are taller than the room there is.
		var scroll = new ScrollContainer
		{
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		statsParts.Content.AddChild(scroll);
		VBoxContainer stats = LoadoutStyle.Column(scroll, 6);
		stats.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		stats.MouseFilter = MouseFilterEnum.Pass;
		_rows = new Canvas(DrawRows, new Vector2(300f, 9 * 24f)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		stats.AddChild(_rows);

		_rifleExtras = LoadoutStyle.Column(stats, 6);
		HBoxContainer dropHead = LoadoutStyle.Row(_rifleExtras, 6);
		LoadoutStyle.Heading(dropHead, "Drop below the bore", 10);
		LoadoutStyle.Spacer(dropHead);
		_dropLegend = LoadoutStyle.Label(dropHead, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		_drop = new Canvas(DrawDrop, new Vector2(300f, 120f)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_rifleExtras.AddChild(_drop);
		Label integrator = LoadoutStyle.Label(_rifleExtras, "The integrator every peer runs (Ballistics.Step), fired level; no zeroing.",
			LoadoutStyle.Muted, 10);
		integrator.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		integrator.CustomMinimumSize = new Vector2(280f, 0f);

		LoadoutStyle.Heading(_rifleExtras, "Torso hits to kill, full vest", 10);
		_torso = new GridContainer { Columns = 5 };
		_torso.AddThemeConstantOverride("h_separation", 16);
		_torso.AddThemeConstantOverride("v_separation", 2);
		_rifleExtras.AddChild(_torso);
		foreach (string heading in new[] { "Round", "none", "light", "medium", "heavy" })
		{
			LoadoutStyle.Label(_torso, heading, LoadoutStyle.Muted, 10, align: HorizontalAlignment.Right);
		}

		_torsoCells = new Label[10];
		for (int i = 0; i < _torsoCells.Length; i++)
		{
			_torsoCells[i] = LoadoutStyle.Label(_torso, string.Empty, LoadoutStyle.Text, 12, mono: true, align: HorizontalAlignment.Right);
		}

		_penetrationNote = LoadoutStyle.Label(_rifleExtras, string.Empty, LoadoutStyle.Muted, 10);
		_penetrationNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_penetrationNote.CustomMinimumSize = new Vector2(280f, 0f);

		_pumpExtras = LoadoutStyle.Column(stats, 6);
		HBoxContainer patternHead = LoadoutStyle.Row(_pumpExtras, 6);
		LoadoutStyle.Heading(patternHead, "Pattern on a standing player", 10);
		LoadoutStyle.Spacer(patternHead);
		_patternTitle = LoadoutStyle.Label(patternHead, string.Empty, LoadoutStyle.Muted, 10, mono: true);
		_pattern = new Canvas(DrawPattern, new Vector2(300f, 150f)) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_pumpExtras.AddChild(_pattern);
		Label hitbox = LoadoutStyle.Label(_pumpExtras,
			"Hitbox 1 × 2 m, aimed at the chest. The same nine-pellet pattern every shot — centre, four at half the cone, four at its edge — so the reach is learnable and no seed crosses the wire.",
			LoadoutStyle.Muted, 10);
		hitbox.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		hitbox.CustomMinimumSize = new Vector2(280f, 0f);

		var other = new PanelContainer();
		other.AddThemeStyleboxOverride("panel", LoadoutStyle.Box(LoadoutStyle.Panel2, LoadoutStyle.Line2, 1, 5, 9f));
		_pumpExtras.AddChild(other);
		VBoxContainer otherColumn = LoadoutStyle.Column(other, 4);
		_otherTitle = LoadoutStyle.Label(otherColumn, string.Empty, LoadoutStyle.Muted, 10);
		_otherLines = LoadoutStyle.Label(otherColumn, string.Empty, LoadoutStyle.Text, 11, mono: true);
		_otherNote = LoadoutStyle.Label(otherColumn, string.Empty, LoadoutStyle.Muted, 10);
		_otherNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_otherNote.CustomMinimumSize = new Vector2(260f, 0f);
	}

	public void Refresh()
	{
		LoadoutEditor editor = Editor;
		PrimaryBuild build = editor.Kit.Build;
		PrimaryParts parts = editor.Catalog.Parts;
		bool pump = build.Platform == Platform.Pump;
		_stageTitle.Text = build.Platform switch
		{
			Platform.Rifle => "RIFLE",
			Platform.Pump => "PUMP ACTION",
			_ => "NO PRIMARY",
		};
		_stageNote.Text = build.Platform switch
		{
			Platform.Rifle => "click a part, or Q E to step through them",
			Platform.Pump => "replaces the launcher as the second core primary",
			_ => "the pistol and the hammer; choose a platform above",
		};
		_stageRight.Text = build.HasPrimary ? $"{KitReadouts.Fixed(editor.PrimaryStats.WeightKg, 2)} kg" : string.Empty;

		BuildPart focused = editor.FocusedPart;
		_pickerTitle.Text = PartTitle(focused, build.Platform).ToUpperInvariant();
		_pickerNote.Text = PartPurpose(focused, build.Platform);

		PrimaryStats now = editor.PrimaryStats;
		PrimaryStats opened = PrimaryBuild.Stats(editor.Opened.Build, parts);
		PrimaryStats preview = PrimaryBuild.Stats((editor.Preview ?? editor.Kit).Build, parts);
		if (opened.Platform != now.Platform)
		{
			opened = now;
		}

		if (preview.Platform != now.Platform)
		{
			preview = now;
		}

		_statRows = build.Platform switch
		{
			Platform.Rifle => KitReadouts.RifleRows(now, opened, preview, build.StartMode),
			Platform.Pump => KitReadouts.PumpRows(now, opened, preview),
			_ => Array.Empty<StatRow>(),
		};
		_rows.CustomMinimumSize = new Vector2(300f, Math.Max(_statRows.Length, 1) * 24f);
		_statsRight.Text = editor.Preview != null && editor.Preview.Value.Build != build
			? $"hovering: {HoveredName()}"
			: pump ? (parts.Receiver(Platform.Pump, build.Receiver)?.Label ?? string.Empty) : "5.56 default";

		_rifleExtras.Visible = build.Platform == Platform.Rifle;
		_pumpExtras.Visible = pump;
		if (build.Platform == Platform.Rifle)
		{
			RefreshRifle(now, parts);
		}
		else if (pump)
		{
			RefreshPump(build, now, parts);
		}

		_stage.QueueRedraw();
		_picker.QueueRedraw();
		_rows.QueueRedraw();
		_drop.QueueRedraw();
		_pattern.QueueRedraw();
	}

	private string HoveredName()
	{
		int hovered = _picker.Hovered;
		return hovered >= 0 ? Editor.Option(Editor.FocusedPart, hovered).Name : "—";
	}

	private void RefreshRifle(in PrimaryStats now, PrimaryParts parts)
	{
		PrimaryBuild build = Editor.Kit.Build;
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		ReceiverPart standard = parts.RifleReceivers[PrimaryBuild.Receiver556];
		_dropLegend.Text = $"— {receiver?.Label} · {KitReadouts.Fixed(now.MuzzleVelocity, 0)}   ┄ 5.56 · {KitReadouts.Fixed(standard.MuzzleVelocity, 0)}";

		(string name, float damage, float pen, bool accent)[] rounds =
		{
			(receiver?.Label ?? "—", now.RoundDamage, now.Penetration, true),
			(standard.Label, standard.Damage, standard.Penetration, false),
		};
		BodyArmourTier[] vests = { BodyArmourTier.None, BodyArmourTier.Light, BodyArmourTier.Medium, BodyArmourTier.Heavy };
		for (int r = 0; r < 2; r++)
		{
			_torsoCells[r * 5].Text = rounds[r].name.Replace(" mm / .223", string.Empty);
			_torsoCells[r * 5].AddThemeColorOverride("font_color", rounds[r].accent ? LoadoutStyle.Accent : LoadoutStyle.Muted);
			for (int v = 0; v < vests.Length; v++)
			{
				_torsoCells[(r * 5) + 1 + v].Text = KitReadouts.TorsoHitsToKill(vests[v], rounds[r].damage, rounds[r].pen)
					.ToString(CultureInfo.InvariantCulture);
			}
		}

		float light = BodyArmour.PenetrationFactor(now.Penetration, 1);
		float medium = BodyArmour.PenetrationFactor(now.Penetration, 2);
		float heavy = BodyArmour.PenetrationFactor(now.Penetration, 3);
		_penetrationNote.Text = light >= 1f
			? $"Penetration {KitReadouts.Fixed(now.Penetration, 1)} meets every vest at its full share."
			: $"Penetration {KitReadouts.Fixed(now.Penetration, 1)} keeps {KitReadouts.Percent(light)} % of a light vest's share, "
				+ $"{KitReadouts.Percent(medium)} % of a medium's and {KitReadouts.Percent(heavy)} % of a heavy's.";
	}

	private void RefreshPump(in PrimaryBuild build, in PrimaryStats now, PrimaryParts parts)
	{
		BarrelPart barrel = parts.PumpBarrels[build.Barrel];
		_patternTitle.Text = now.Explosive ? "one explosive round" : $"{barrel.Name} · {KitReadouts.Fixed(now.PatternDegrees, 1)}°";

		bool hesh = build.Receiver == PrimaryBuild.ReceiverHesh;
		ReceiverPart other = parts.PumpReceivers[hesh ? PrimaryBuild.Receiver12Gauge : PrimaryBuild.ReceiverHesh];
		PrimaryBuild otherBuild = hesh ? PrimaryBuild.DefaultPump : PrimaryBuild.Hesh;
		PrimaryStats otherStats = PrimaryBuild.Stats(otherBuild, parts);
		_otherTitle.Text = hesh ? $"OTHER RECEIVER · {other.Label.ToUpperInvariant()}" : $"OTHER RECEIVER · {other.Label.ToUpperInvariant()}   [ANTI-ARMOUR]";
		if (hesh)
		{
			_otherLines.Text = $"{other.Pellets} × {KitReadouts.Fixed(other.Damage, 0)} pellets · pen 0\n"
				+ $"tube {other.Capacity(0)} / {other.Capacity(1)} · {KitReadouts.Fixed(otherStats.RoundsPerMinute, 0)} rpm · {KitReadouts.Fixed(otherStats.WeightKg, 2)} kg";
			_otherNote.Text = "The room clearer: nine pellets a shot, nothing to tanks, pillboxes or towers.";
		}
		else
		{
			ProjectileStats round = WeaponCatalog.RoundOf(PrimaryBuild.Hesh);
			ProjectileStats launcher = WeaponCatalog.RoundFor(WeaponCatalog.Launcher);
			float heshDrop = KitReadouts.DropAt(round.Physics, otherStats.MuzzleVelocity, 50f);
			float launcherDrop = KitReadouts.DropAt(launcher.Physics, launcher.MuzzleVelocity, 50f);
			_otherLines.Text = $"{KitReadouts.Fixed(other.Damage, 0)} direct · {KitReadouts.Fixed(round.ExplosionDamage, 0)} blast in "
				+ $"{KitReadouts.Fixed(round.ExplosionRadiusMeters, 0)} m · explosive\n"
				+ $"tube {other.Capacity(0)} / {other.Capacity(1)} · {KitReadouts.Fixed(otherStats.RoundsPerMinute, 0)} rpm · {KitReadouts.Fixed(otherStats.WeightKg, 2)} kg built standard";
			_otherNote.Text = "The launcher's job: hurts tanks, pillboxes and towers, which bullets cannot. "
				+ $"Flatter than the 40 mm: {KitReadouts.Fixed(heshDrop, 2)} m drop at 50 m against {KitReadouts.Fixed(launcherDrop, 2)}.";
		}
	}

	// ---- the stats column's drawings --------------------------------------------------------

	private void DrawRows(Canvas canvas)
	{
		// Clear of the column's scroll bar.
		float width = canvas.Size.X - 12f;
		const float rowHeight = 24f;
		Font sans = LoadoutStyle.Sans;
		Font mono = LoadoutStyle.Mono;
		float nameWidth = 96f;
		float valueWidth = 112f;
		float barX = nameWidth;
		float barW = Math.Max(width - nameWidth - valueWidth - 8f, 30f);
		for (int i = 0; i < _statRows.Length; i++)
		{
			StatRow row = _statRows[i];
			float y = i * rowHeight;
			float mid = y + (rowHeight * 0.5f);
			canvas.DrawString(sans, new Vector2(0f, mid + 4f), row.Name, HorizontalAlignment.Left, nameWidth, 12, LoadoutStyle.Muted);

			int verdict = row.Compare(row.Opened, row.Value);
			Color bar = verdict > 0 ? LoadoutStyle.Good : verdict < 0 ? LoadoutStyle.Bad : new Color(LoadoutStyle.Text, 0.75f);
			canvas.DrawRect(new Rect2(barX, mid - 3f, barW, 6f), LoadoutStyle.Panel3);
			canvas.DrawRect(new Rect2(barX, mid - 3f, barW * row.Fraction, 6f), bar);
			if (row.Previewing)
			{
				float to = barW * Math.Clamp(row.Preview / row.Scale, 0f, 1f);
				canvas.DrawRect(new Rect2(barX + to - 1f, mid - 5f, 3f, 10f), LoadoutStyle.Accent);
			}

			float tick = barX + (barW * row.OpenedFraction);
			canvas.DrawLine(new Vector2(tick, mid - 6f), new Vector2(tick, mid + 6f), LoadoutStyle.Muted, 2f);

			string value = row.Text;
			string extra;
			Color extraColour;
			if (row.Previewing)
			{
				extra = $"→ {row.PreviewText.Split(' ')[0]}";
				extraColour = LoadoutStyle.Verdict(row.Compare(row.Value, row.Preview));
			}
			else
			{
				extra = row.Delta(Decimals(row));
				extraColour = LoadoutStyle.Verdict(verdict);
			}

			if (extra.Length == 0 && row.Note.Length > 0 && row.Name == "Fire rate")
			{
				extra = row.Note;
				extraColour = LoadoutStyle.Good;
			}

			float extraW = extra.Length > 0 ? mono.GetStringSize(extra, HorizontalAlignment.Left, -1, 10).X + 4f : 0f;
			canvas.DrawString(mono, new Vector2(width - valueWidth, mid + 4f), value, HorizontalAlignment.Right,
				valueWidth - extraW, 12, LoadoutStyle.Text);
			if (extraW > 0f)
			{
				canvas.DrawString(mono, new Vector2(width - extraW + 2f, mid + 4f), extra, HorizontalAlignment.Left, -1, 10, extraColour);
			}
		}
	}

	private static int Decimals(in StatRow row)
	{
		int dot = row.Text.IndexOf('.');
		if (dot < 0)
		{
			return 0;
		}

		int digits = 0;
		for (int i = dot + 1; i < row.Text.Length && char.IsDigit(row.Text[i]); i++)
		{
			digits++;
		}

		return digits;
	}

	private void DrawDrop(Canvas canvas)
	{
		PrimaryBuild build = Editor.Kit.Build;
		if (build.Platform != Platform.Rifle)
		{
			return;
		}

		PrimaryStats now = Editor.PrimaryStats;
		ProjectileStats round = WeaponCatalog.RoundOf(build);
		ProjectileStats standard = WeaponCatalog.RoundFor(WeaponCatalog.Rifle);
		const int samples = 31;
		var ranges = new float[samples];
		for (int i = 0; i < samples; i++)
		{
			ranges[i] = i * (KitReadouts.DropRangeMeters / (samples - 1));
		}

		var drops = new float[samples];
		var baseline = new float[samples];
		KitReadouts.DropCurve(round.Physics, now.MuzzleVelocity, ranges, drops);
		KitReadouts.DropCurve(standard.Physics, PrimaryBuild.Stats(PrimaryBuild.Default, Editor.Catalog.Parts).MuzzleVelocity,
			ranges, baseline);
		drops[0] = 0f;
		baseline[0] = 0f;
		float most = Math.Max(Finite(drops[^1]), Finite(baseline[^1]));
		float yMax = Math.Clamp(MathF.Ceiling(most), 3f, 12f);

		Font mono = LoadoutStyle.Mono;
		var plot = new Rect2(22f, 6f, Math.Max(canvas.Size.X - 30f, 40f), Math.Max(canvas.Size.Y - 22f, 30f));
		for (int m = 0; m <= (int)yMax; m++)
		{
			float y = plot.Position.Y + (plot.Size.Y * (m / yMax));
			canvas.DrawLine(new Vector2(plot.Position.X, y), new Vector2(plot.End.X, y), new Color(LoadoutStyle.Line, 0.6f), 1f);
			if (yMax <= 6f || m % 2 == 0)
			{
				canvas.DrawString(mono, new Vector2(0f, y + 4f), m.ToString(CultureInfo.InvariantCulture), HorizontalAlignment.Right, 16, 9,
					LoadoutStyle.Faint);
			}
		}

		for (int r = 0; r <= 3; r++)
		{
			float x = plot.Position.X + (plot.Size.X * (r / 3f));
			canvas.DrawString(mono, new Vector2(x - 14f, plot.End.Y + 13f), $"{r * 100} m", HorizontalAlignment.Left, -1, 9, LoadoutStyle.Faint);
		}

		Vector2 At(int i, float[] curve) => new(plot.Position.X + (plot.Size.X * (ranges[i] / KitReadouts.DropRangeMeters)),
			plot.Position.Y + (plot.Size.Y * Math.Clamp(Finite(curve[i]) / yMax, 0f, 1f)));

		for (int i = 1; i < samples; i++)
		{
			if (i % 2 == 1)
			{
				canvas.DrawLine(At(i - 1, baseline), At(i, baseline), LoadoutStyle.Muted, 1.4f, true);
			}

			canvas.DrawLine(At(i - 1, drops), At(i, drops), LoadoutStyle.Accent, 2f, true);
		}

		int mark = (int)MathF.Round(KitReadouts.DropMarkMeters / (KitReadouts.DropRangeMeters / (samples - 1)));
		Vector2 own = At(mark, drops);
		Vector2 base5 = At(mark, baseline);
		canvas.DrawCircle(own, 3.5f, LoadoutStyle.Accent);
		canvas.DrawCircle(base5, 3f, LoadoutStyle.Muted);
		float ownDrop = KitReadouts.DropAt(round.Physics, now.MuzzleVelocity, KitReadouts.DropMarkMeters);
		float baseDrop = KitReadouts.DropAt(standard.Physics, PrimaryBuild.Stats(PrimaryBuild.Default, Editor.Catalog.Parts).MuzzleVelocity,
			KitReadouts.DropMarkMeters);
		canvas.DrawString(mono, own + new Vector2(6f, -6f), $"{KitReadouts.Fixed(ownDrop, 2)} m", HorizontalAlignment.Left, -1, 10, LoadoutStyle.Accent);
		canvas.DrawString(mono, base5 + new Vector2(6f, 12f), $"{KitReadouts.Fixed(baseDrop, 2)} m", HorizontalAlignment.Left, -1, 10, LoadoutStyle.Muted);
	}

	private static float Finite(float value) => float.IsFinite(value) ? value : 0f;

	private void DrawPattern(Canvas canvas)
	{
		PrimaryBuild build = Editor.Kit.Build;
		if (build.Platform != Platform.Pump)
		{
			return;
		}

		PrimaryStats stats = PrimaryBuild.Stats((Editor.Preview ?? Editor.Kit).Build, Editor.Catalog.Parts);
		Font sans = LoadoutStyle.Sans;
		Font mono = LoadoutStyle.Mono;
		if (stats.Explosive || stats.PatternDegrees <= 0f)
		{
			canvas.DrawString(sans, new Vector2(0f, 40f), "One explosive round a shot: no pattern. It lands where it is aimed,", HorizontalAlignment.Left, canvas.Size.X, 11, LoadoutStyle.Muted);
			canvas.DrawString(sans, new Vector2(0f, 58f), "and its blast reaches round cover.", HorizontalAlignment.Left, canvas.Size.X, 11, LoadoutStyle.Muted);
			return;
		}

		float columnW = canvas.Size.X / 3f;
		float metres = Math.Min((canvas.Size.Y - 44f) / 2.6f, columnW / 2.6f);
		ReadOnlySpan<float> ranges = KitReadouts.PatternRanges;
		for (int c = 0; c < ranges.Length; c++)
		{
			float cx = (c + 0.5f) * columnW;
			float aimY = 14f + (1.2f * metres) + (0.7f * metres);
			canvas.DrawString(sans, new Vector2(cx - 14f, 11f), $"{ranges[c]:0} m", HorizontalAlignment.Left, -1, 10, LoadoutStyle.Muted);

			// The 1 × 2 m hitbox, its top 0.7 m above the aim point.
			var box = new Rect2(cx - (0.5f * metres), aimY - (0.7f * metres), metres, 2f * metres);
			canvas.DrawStyleBox(LoadoutStyle.Box(LoadoutStyle.Panel3, LoadoutStyle.Line2, 1, (int)(0.5f * metres)), box);
			int hits = 0;
			for (int p = 0; p < Buckshot.Pellets; p++)
			{
				Vector2 at = KitReadouts.PelletAt(p, stats.PatternDegrees, ranges[c]);
				bool on = KitReadouts.OnStanding(at);
				hits += on ? 1 : 0;
				var point = new Vector2(cx + (at.X * metres), aimY - (at.Y * metres));
				point.X = Math.Clamp(point.X, (c * columnW) + 3f, ((c + 1) * columnW) - 3f);
				point.Y = Math.Clamp(point.Y, 16f, canvas.Size.Y - 34f);
				canvas.DrawCircle(point, 3.2f, on ? LoadoutStyle.Good : LoadoutStyle.Bad);
			}

			canvas.DrawString(mono, new Vector2(cx - 20f, canvas.Size.Y - 16f), $"{hits} / {Buckshot.Pellets}", HorizontalAlignment.Left, -1, 13, LoadoutStyle.Text);
			canvas.DrawString(mono, new Vector2(cx - 24f, canvas.Size.Y - 2f), $"{KitReadouts.Fixed(hits * stats.RoundDamage, 0)} dmg", HorizontalAlignment.Left, -1, 10, LoadoutStyle.Muted);
		}
	}

	// ---- what a part and an option say ------------------------------------------------------

	public static string PartTitle(BuildPart part, Platform platform) => part switch
	{
		BuildPart.Platform => "Platform",
		BuildPart.FireMode => "Fire mode",
		BuildPart.Tube => "Tube",
		_ => part.ToString(),
	};

	private static string PartPurpose(BuildPart part, Platform platform) => part switch
	{
		BuildPart.Platform => "rifle, pump action or none: the pistol alone",
		BuildPart.Receiver when platform == Platform.Pump => "12 ga buckshot for rooms, or 2-bore HESH for armour",
		BuildPart.Receiver => "sets the cartridge: damage, penetration, rate, recoil and what a magazine holds",
		BuildPart.Barrel when platform == Platform.Pump => "sets velocity and the pattern's spread: how far the gun reaches",
		BuildPart.Barrel => "sets velocity, the aimed cone and some of the recoil",
		BuildPart.Stock => "trades recoil and the hip cone against weight and aim time",
		BuildPart.Optic => "magnification and how long the sights take to come up",
		BuildPart.Magazine => "rounds before a reload; a drum takes a chest pair on the rig",
		BuildPart.Tube => "shells loaded, one at a time; the compact barrel takes only the short tube",
		BuildPart.FireMode => "the mode a life starts in; B switches it in play",
		_ => string.Empty,
	};

	/// <summary>An option's card: its title, a line under it, the figures that option changes and a note.</summary>
	public readonly struct Card
	{
		public readonly string Title;
		public readonly string Sub;
		public readonly (string Label, string Value)[] Figures;
		public readonly string Note;

		public Card(string title, string sub, (string, string)[] figures, string note)
		{
			Title = title;
			Sub = sub;
			Figures = figures;
			Note = note ?? string.Empty;
		}
	}

	public Card CardFor(BuildPart part, int index)
	{
		LoadoutEditor editor = Editor;
		PrimaryParts parts = editor.Catalog.Parts;
		PrimaryBuild build = editor.Kit.Build;
		PrimaryBuild with = PrimaryBuild.Sanitize(LoadoutEditor.BuildWith(build, part, index), parts);
		PrimaryStats stats = PrimaryBuild.Stats(with, parts);
		string F(float value, int decimals) => KitReadouts.Fixed(value, decimals);
		string Signed(float value, int decimals) => (value >= 0f ? "+" : "-") + F(Math.Abs(value), decimals);
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		switch (part)
		{
			case BuildPart.Platform:
				return index switch
				{
					1 => new Card("Rifle", "5.56 · .300 · .308 · .50", new[] { ("default", "5.56 · 30"), ("kg", F(stats.WeightKg, 2)) }, "Built from receiver, barrel, stock, optic and magazine."),
					2 => new Card("Pump", "12 ga or 2-bore HESH", new[] { ("default", "12 ga · 8"), ("kg", F(stats.WeightKg, 2)) }, "Takes the launcher's place; shells load one at a time."),
					_ => new Card("None", "pistol and hammer", new[] { ("kg", "0") }, "The lightest kit: a pistol and its magazines."),
				};

			case BuildPart.Receiver when build.Platform == Platform.Rifle:
			{
				ReceiverPart r = parts.RifleReceivers[index];
				string caps = $"{r.Capacity(0)} / {r.Capacity(1)} / {r.Capacity(2)}";
				return new Card(r.Label, $"semi / auto · {F(stats.RoundsPerMinute, 0)} rpm",
					new[] { ("damage", F(r.Damage, 0)), ("pen.", F(r.Penetration, 1)), ("kick", $"{F(r.KickDegrees, 2)}°"),
						("receiver", $"{F(r.WeightKg, 1)} kg"), ("magazines", caps) }, string.Empty);
			}

			case BuildPart.Receiver:
			{
				ReceiverPart r = parts.PumpReceivers[index];
				return r.Explosive
					? new Card(r.Label, $"{F(r.Damage, 0)} direct · {F(stats.RoundsPerMinute, 0)} rpm",
						new[] { ("tube", $"{r.Capacity(0)} / {r.Capacity(1)}"), ("receiver", $"{F(r.WeightKg, 1)} kg"), ("built", $"{F(stats.WeightKg, 2)} kg") },
						"ANTI-ARMOUR: hurts tanks, pillboxes and towers, which bullets cannot.")
					: new Card(r.Label, $"{r.Pellets} × {F(r.Damage, 0)} dmg · {F(stats.RoundsPerMinute, 0)} rpm pump",
						new[] { ("tube", $"{r.Capacity(0)} / {r.Capacity(1)}"), ("receiver", $"{F(r.WeightKg, 1)} kg"), ("built", $"{F(stats.WeightKg, 2)} kg") },
						"Buckshot: nine pellets in a fixed pattern; nothing to armour.");
			}

			case BuildPart.Barrel when build.Platform == Platform.Pump:
			{
				BarrelPart b = parts.PumpBarrels[index];
				float all = KitReadouts.LastRangeWith(b.ConeDegrees, Buckshot.Pellets);
				float most = KitReadouts.LastRangeWith(b.ConeDegrees, 5);
				bool hesh = build.Receiver == PrimaryBuild.ReceiverHesh;
				return new Card(Capital(b.Name), $"{F(stats.MuzzleVelocity, 0)} m/s · pattern {F(b.ConeDegrees, 1)}°",
					hesh
						? new[] { ("aim", $"{Signed(b.AimSeconds, 2)} s"), ("kick", $"×{F(b.KickFactor, 2)}"), ("barrel", $"{F((receiver?.BarrelWeightKg ?? 0f) * b.WeightFactor, 2)} kg") }
						: new[] { ("all 9 hit", $"to {F(all, 1)} m"), ("5+ hit", $"to {F(most, 1)} m"), ("barrel", $"{F((receiver?.BarrelWeightKg ?? 0f) * b.WeightFactor, 2)} kg") },
					index switch
					{
						PrimaryBuild.BarrelCompact => "Fastest to aim; one-shot kills inside a room.",
						PrimaryBuild.BarrelLong => "Reaches across a road; slowest to swing.",
						_ => $"One-shot to {F(all, 0)} m on a standing player.",
					});
			}

			case BuildPart.Barrel:
			{
				BarrelPart b = parts.RifleBarrels[index];
				return new Card(Capital(b.Name), $"{F(stats.MuzzleVelocity, 0)} m/s · cone {F(b.ConeDegrees, 2)}°",
					new[] { ("kick", $"×{F(b.KickFactor, 2)}"), ("aim", $"{Signed(b.AimSeconds, 2)} s"),
						("barrel", $"{F((receiver?.BarrelWeightKg ?? 0f) * b.WeightFactor, 2)} kg") }, string.Empty);
			}

			case BuildPart.Stock:
			{
				StockPart s = parts.Stocks(build.Platform)[index];
				string sights = build.Platform == Platform.Pump ? (s.RaisesSights ? "aims" : "no sights: aiming braces it") : string.Empty;
				return new Card(Capital(s.Name), $"recoil ×{F(s.KickFactor, 2)} · aim {Signed(s.AimSeconds, 2)} s",
					new[] { ("kick", $"{F(stats.KickDegrees, 2)}°"), ("hip cone", $"×{F(s.HipConeFactor, 1)}"), ("stock", $"{F(s.WeightKg, 1)} kg") },
					sights);
			}

			case BuildPart.Optic:
			{
				OpticPart o = parts.Optics[index];
				string sight = o.Scoped ? "scope" : o.SightPicture ? "sight picture" : index == PrimaryBuild.OpticReflex ? "reflex dot" : "irons";
				return new Card($"{Capital(o.Name)} · {F(o.Magnification, 2).TrimEnd('0').TrimEnd('.')}×", sight,
					new[] { ("aim", $"+{F(o.AimSeconds, 2)} s"), ("to aim", $"{F(stats.AimSeconds, 2)} s"), ("optic", $"{F(o.WeightKg, 1)} kg") },
					string.Empty);
			}

			case BuildPart.Magazine:
			{
				int capacity = receiver?.Capacity(index) ?? 0;
				return new Card($"{Capital(parts.MagazineNames[index])} · {capacity}", $"reload {F(stats.ReloadSeconds, 2)} s",
					new[] { ("rounds", capacity.ToString(CultureInfo.InvariantCulture)), ("reload ×", F(parts.ReloadFactor(index), 2)),
						("loaded", $"{F(receiver?.MagazineWeightKg(index) ?? 0f, 1)} kg") },
					index == PrimaryBuild.MagazineDrum ? "A drum takes a chest pair on the rig: two at most." : string.Empty);
			}

			case BuildPart.Tube:
			{
				int capacity = receiver?.Capacity(index) ?? 0;
				return new Card($"{Capital(parts.TubeNames[index])} · {capacity} shells", $"{F(receiver?.ReloadSeconds ?? 0f, 2)} s a shell",
					new[] { ("shells", capacity.ToString(CultureInfo.InvariantCulture)), ("loaded", $"{F(receiver?.MagazineWeightKg(index) ?? 0f, 2)} kg") },
					index == PrimaryBuild.TubeFull ? "Not under the compact barrel." : string.Empty);
			}

			case BuildPart.FireMode:
				return new Card(index == 0 ? "Semi" : "Auto", index == 0 ? "one round a pull" : "holds fire at the receiver's rate",
					new[] { ("rate", $"{F(PrimaryBuild.Stats(build, parts).RoundsPerMinute, 0)} rpm"), ("switch", "B") },
					"The mode a life starts in; B switches it in play.");
		}

		return new Card(string.Empty, string.Empty, Array.Empty<(string, string)>(), string.Empty);
	}

	private static string Capital(string text) =>
		string.IsNullOrEmpty(text) ? string.Empty : char.ToUpperInvariant(text[0]) + text[1..];
}

/// <summary>The bench's stage (§7.3): the build drawn from its parts, a chip and a leader line per part.</summary>
public partial class BenchStage : Control
{
	private static readonly Vector2 View = new(1000f, 540f);
	private readonly PrimaryBench _bench;
	private readonly Dictionary<BuildPart, Rect2> _chips = new();
	private readonly BuildRender _render = new();
	private Dictionary<BuildPart, Vector2> _anchors = new();
	private BuildPart? _hover;

	public BenchStage(PrimaryBench bench)
	{
		_bench = bench;
		AddChild(_render);
		MouseFilter = MouseFilterEnum.Stop;
		Resized += QueueRedraw;
		MouseExited += () =>
		{
			_hover = null;
			QueueRedraw();
		};
	}

	private LoadoutScreen Screen => _benchScreen ??= FindScreen();

	private LoadoutScreen _benchScreen;

	private LoadoutScreen FindScreen()
	{
		Node node = this;
		while (node != null && node is not LoadoutScreen)
		{
			node = node.GetParent();
		}

		return node as LoadoutScreen;
	}

	private Pen StagePen() => new(this, new Rect2(Vector2.Zero, Size), View);

	/// <summary>Where each chip is on the stage, by platform, in the stage's units.</summary>
	private static IEnumerable<(BuildPart Part, Rect2 Box)> ChipLayout(Platform platform)
	{
		if (platform == Platform.Rifle)
		{
			yield return (BuildPart.Stock, new Rect2(20, 6, 260, 80));
			yield return (BuildPart.Optic, new Rect2(360, 6, 260, 80));
			yield return (BuildPart.Barrel, new Rect2(720, 6, 260, 80));
			yield return (BuildPart.Receiver, new Rect2(20, 452, 260, 80));
			yield return (BuildPart.Magazine, new Rect2(360, 452, 260, 80));
			yield return (BuildPart.FireMode, new Rect2(720, 452, 260, 80));
		}
		else if (platform == Platform.Pump)
		{
			yield return (BuildPart.Stock, new Rect2(20, 6, 260, 80));
			yield return (BuildPart.Receiver, new Rect2(360, 6, 260, 80));
			yield return (BuildPart.Barrel, new Rect2(720, 6, 260, 80));
			yield return (BuildPart.Tube, new Rect2(640, 452, 280, 80));
		}
	}

	/// <summary>A chip's centre on this control, for the checks' pointer.</summary>
	public Vector2 ChipCentre(BuildPart part) =>
		_chips.TryGetValue(part, out Rect2 box) ? box.GetCenter() : new Vector2(-1f, -1f);

	/// <summary>The modelled render of the build (D57 (b)).</summary>
	public BuildRender Render => _render;

	/// <summary>Whether the last draw showed the build from its models rather than the 2D drawing.</summary>
	public bool DrawnFromModels { get; private set; }

	/// <summary>Where the gun was drawn on this control at the last draw.</summary>
	public Rect2 GunRect { get; private set; }

	/// <summary>Where a part's leader line met the gun at the last draw, on this control.</summary>
	public bool TryAnchor(BuildPart part, out Vector2 at) => _anchors.TryGetValue(part, out at);

	public override void _GuiInput(InputEvent @event)
	{
		if (Screen == null)
		{
			return;
		}

		BuildPart? under = PartAt(@event is InputEventMouse mouse ? mouse.Position : Vector2.Zero);
		switch (@event)
		{
			case InputEventMouseMotion:
				if (under != _hover)
				{
					_hover = under;
					QueueRedraw();
				}

				break;
			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } when under is { } part:
				AcceptEvent();
				Screen.Act(Screen.Editor.FocusPart(part));
				break;
		}
	}

	private BuildPart? PartAt(Vector2 point)
	{
		foreach ((BuildPart part, Rect2 box) in _chips)
		{
			if (box.HasPoint(point))
			{
				return part;
			}
		}

		BuildPart? nearest = null;
		float best = 40f * StagePen().Scale;
		foreach ((BuildPart part, Vector2 anchor) in _anchors)
		{
			float distance = anchor.DistanceTo(point);
			if (distance < best)
			{
				best = distance;
				nearest = part;
			}
		}

		return nearest;
	}

	public override void _Draw()
	{
		if (Screen == null)
		{
			return;
		}

		LoadoutEditor editor = Screen.Editor;
		PrimaryBuild build = editor.Kit.Build;
		Pen stage = StagePen();
		_chips.Clear();
		_anchors = new Dictionary<BuildPart, Vector2>();
		if (!build.HasPrimary)
		{
			stage.Text(500, 260, "No primary: the pistol and the hammer.", LoadoutStyle.Muted, 22, HorizontalAlignment.Center);
			stage.Text(500, 296, "Pick RIFLE or PUMP above, or Q / E to the platform and the arrows.", LoadoutStyle.Faint, 16,
				HorizontalAlignment.Center);
			return;
		}

		Rect2 gunBox = stage.MapRect(0, 84, 1000, 360);
		BuildPart focused = editor.FocusedPart;

		// The #132 / #133 models when they put the build together (D57 (b)), else the 2D drawing.
		var pixels = new Vector2I((int)MathF.Round(gunBox.Size.X), (int)MathF.Round(gunBox.Size.Y));
		DrawnFromModels = _render.Show(build, focused, pixels);
		GunRect = gunBox;
		var anchorsAt = new Dictionary<BuildPart, Vector2>();
		if (DrawnFromModels)
		{
			DrawTextureRect(_render.GetTexture(), new Rect2(gunBox.Position, pixels), false);
			foreach ((BuildPart part, Rect2 _) in ChipLayout(build.Platform))
			{
				if (_render.TryAnchor(part, out Vector2 pixel))
				{
					anchorsAt[part] = gunBox.Position + pixel;
				}
			}
		}
		else
		{
			var gun = new Pen(this, gunBox, BuildDrawing.GunView);
			BuildAnchors anchors = BuildDrawing.Gun(gun, build, focused);
			foreach ((BuildPart part, Vector2 anchor) in anchors.Parts)
			{
				anchorsAt[part] = gun.Map(anchor);
			}
		}

		if (build.Platform == Platform.Pump)
		{
			DrawTube(stage, build, editor.Catalog.Parts);
		}

		foreach ((BuildPart part, Rect2 box) in ChipLayout(build.Platform))
		{
			Rect2 screen = stage.MapRect(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y);
			_chips[part] = screen;
			if (!anchorsAt.TryGetValue(part, out Vector2 at))
			{
				continue;
			}

			_anchors[part] = at;
			bool selected = part == focused;
			Color lead = selected ? LoadoutStyle.Accent : LoadoutStyle.Line2;
			bool above = box.Position.Y < 200;
			Vector2 from = new(Math.Clamp(at.X, screen.Position.X + 16f, screen.End.X - 16f), above ? screen.End.Y : screen.Position.Y);
			DrawLine(from, at, lead, selected ? 1.6f : 1.2f, true);
			DrawCircle(at, selected ? 4.5f : 3.5f, lead);
			DrawChip(stage, part, box, selected, _hover == part);
		}
	}

	private void DrawChip(Pen stage, BuildPart part, Rect2 box, bool selected, bool hover)
	{
		LoadoutEditor editor = Screen.Editor;
		int current = editor.Current(part);
		PrimaryBench.Card card = _bench.CardFor(part, Math.Max(current, 0));
		Color border = selected ? LoadoutStyle.Accent : hover ? LoadoutStyle.Muted : LoadoutStyle.Line2;
		stage.Rect(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y, 6, selected ? LoadoutStyle.Hex("201c16") : LoadoutStyle.Panel2,
			border, selected ? 2f : 1.2f);
		float x = box.Position.X + 14, y = box.Position.Y;
		stage.Text(x, y + 22, PrimaryBench.PartTitle(part, editor.Kit.Build.Platform).ToUpperInvariant(), LoadoutStyle.Muted, 13);
		stage.Text(box.End.X - 12, y + 22, PartWeight(part), LoadoutStyle.Muted, 13, HorizontalAlignment.Right, mono: true);
		stage.Text(x, y + 48, card.Title, LoadoutStyle.Text, 19);
		stage.Text(x, y + 70, card.Sub, LoadoutStyle.Muted, 13, mono: true);
	}

	private string PartWeight(BuildPart part)
	{
		LoadoutEditor editor = Screen.Editor;
		PrimaryParts parts = editor.Catalog.Parts;
		PrimaryBuild build = editor.Kit.Build;
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		float kg = part switch
		{
			BuildPart.Receiver => receiver?.WeightKg ?? 0f,
			BuildPart.Barrel => (receiver?.BarrelWeightKg ?? 0f) * parts.Barrels(build.Platform)[build.Barrel].WeightFactor,
			BuildPart.Stock => parts.Stocks(build.Platform)[build.Stock].WeightKg,
			BuildPart.Optic => parts.Optics[build.Optic].WeightKg,
			BuildPart.Magazine => receiver?.MagazineWeightKg(build.Magazine) ?? 0f,
			BuildPart.Tube => receiver?.MagazineWeightKg(build.Tube) ?? 0f,
			_ => -1f,
		};
		return part == BuildPart.FireMode ? "B" : kg < 0f ? string.Empty : $"{KitReadouts.Fixed(kg, 2)} kg";
	}

	/// <summary>The pump's tube with its shells drawn out (§7.4), and the compact barrel's rule.</summary>
	private void DrawTube(Pen stage, in PrimaryBuild build, PrimaryParts parts)
	{
		ReceiverPart receiver = parts.Receiver(Platform.Pump, build.Receiver);
		if (receiver == null)
		{
			return;
		}

		int capacity = receiver.Capacity(build.Tube);
		bool hesh = build.Receiver == PrimaryBuild.ReceiverHesh;
		stage.Text(20, 446, "IN THE TUBE", LoadoutStyle.Muted, 13);
		float x = 20;
		for (int i = 0; i < capacity; i++)
		{
			float w = hesh ? 26 : 16;
			stage.Rect(x, 456, w, 36, 2, hesh ? LoadoutStyle.Hex("7d7046") : LoadoutStyle.Hex("b5443a"), Colors.Transparent, 0f);
			stage.Rect(x, 482, w, 10, 0, LoadoutStyle.Brass, Colors.Transparent, 0f);
			x += w + 6;
		}

		stage.Text(Math.Max(x + 12, 220), 470, $"{capacity} {(hesh ? "rounds" : "shells")}, loaded one at a time:", LoadoutStyle.Muted, 13);
		stage.Text(Math.Max(x + 12, 220), 488, $"{KitReadouts.Fixed(receiver.ReloadSeconds, 2)} s each; a pull stops the reload.", LoadoutStyle.Muted, 13);
		if (build.Barrel == PrimaryBuild.BarrelCompact)
		{
			stage.Rect(20, 504, 600, 30, 4, LoadoutStyle.AccentBg, LoadoutStyle.AccentDim, 1f);
			stage.Circle(36, 519, 4, LoadoutStyle.Bad, Colors.Transparent, 0f);
			stage.Text(48, 524, "The compact barrel is too short for the full tube: it takes only the short tube.", LoadoutStyle.Text, 13);
		}
	}
}

/// <summary>The picker along the bench's foot (§7.3): one card per option of the focused part; hovering previews it.</summary>
public partial class PickerRow : Control
{
	private readonly PrimaryBench _bench;
	private int _hovered = -1;

	public PickerRow(PrimaryBench bench)
	{
		_bench = bench;
		MouseFilter = MouseFilterEnum.Stop;
		Resized += QueueRedraw;
		MouseExited += () =>
		{
			_hovered = -1;
			Screen?.Act(Screen.Editor.ClearHover(), footerOnly: true);
			QueueRedraw();
		};
	}

	public int Hovered => _hovered;

	private LoadoutScreen _screen;

	private LoadoutScreen Screen
	{
		get
		{
			if (_screen == null)
			{
				Node node = this;
				while (node != null && node is not LoadoutScreen)
				{
					node = node.GetParent();
				}

				_screen = node as LoadoutScreen;
			}

			return _screen;
		}
	}

	private int Count => Screen?.Editor.OptionCount(Screen.Editor.FocusedPart) ?? 0;

	/// <summary>Option <paramref name="index"/>'s card on this control.</summary>
	public Rect2 CardRect(int index)
	{
		int count = Math.Max(Count, 1);
		const float gap = 10f;
		float w = (Size.X - (gap * (count - 1))) / count;
		return new Rect2(index * (w + gap), 0f, w, Size.Y);
	}

	private int CardAt(Vector2 point)
	{
		for (int i = 0; i < Count; i++)
		{
			if (CardRect(i).HasPoint(point))
			{
				return i;
			}
		}

		return -1;
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (Screen == null)
		{
			return;
		}

		LoadoutEditor editor = Screen.Editor;
		switch (@event)
		{
			case InputEventMouseMotion motion:
			{
				int card = CardAt(motion.Position);
				if (card != _hovered)
				{
					_hovered = card;
					EditorOutcome outcome = card >= 0 ? editor.Hover(editor.FocusedPart, card) : editor.ClearHover();
					Screen.Act(outcome, footerOnly: false);
					QueueRedraw();
				}

				break;
			}

			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click:
			{
				int card = CardAt(click.Position);
				if (card >= 0)
				{
					AcceptEvent();
					_hovered = -1;
					Screen.Act(editor.Choose(editor.FocusedPart, card));
				}

				break;
			}
		}
	}

	public override void _Draw()
	{
		if (Screen == null)
		{
			return;
		}

		LoadoutEditor editor = Screen.Editor;
		BuildPart part = editor.FocusedPart;
		Font sans = LoadoutStyle.Sans;
		Font mono = LoadoutStyle.Mono;
		for (int i = 0; i < Count; i++)
		{
			Rect2 box = CardRect(i);
			OptionState option = editor.Option(part, i);
			PrimaryBench.Card card = _bench.CardFor(part, i);
			bool hover = i == _hovered && option.Enabled;
			Color border = option.Fitted ? LoadoutStyle.Accent : hover ? LoadoutStyle.Text : LoadoutStyle.Line2;
			Color bg = option.Fitted ? LoadoutStyle.Hex("201c16") : LoadoutStyle.Panel2;
			DrawStyleBox(LoadoutStyle.Box(bg, border, option.Fitted ? 2 : 1, 5), box);
			float alpha = option.Enabled || option.Fitted ? 1f : 0.45f;
			float x = box.Position.X + 12f, y = box.Position.Y;
			float inner = box.Size.X - 24f;
			DrawString(sans, new Vector2(x, y + 24f), card.Title, HorizontalAlignment.Left, inner - 70f, 15, new Color(LoadoutStyle.Text, alpha));
			DrawString(mono, new Vector2(x, y + 40f), card.Sub, HorizontalAlignment.Left, inner, 10, new Color(LoadoutStyle.Muted, alpha));

			string badge = option.Fitted ? "FITTED" : !option.Enabled && option.Note.Length > 0 ? option.Note.ToUpperInvariant()
				: option.Note.Length > 0 ? option.Note.Split(':')[0].ToUpperInvariant() : string.Empty;
			if (badge.Length > 0)
			{
				float bw = mono.GetStringSize(badge, HorizontalAlignment.Left, -1, 9).X + 10f;
				var badgeBox = new Rect2(box.End.X - bw - 8f, y + 10f, bw, 16f);
				Color tone = option.Fitted ? LoadoutStyle.Accent : option.Enabled ? LoadoutStyle.Accent : LoadoutStyle.Bad;
				DrawStyleBox(LoadoutStyle.Box(Colors.Transparent, tone, 1, 3), badgeBox);
				DrawString(mono, badgeBox.Position + new Vector2(5f, 12f), badge, HorizontalAlignment.Left, -1, 9, tone);
			}

			int columns = Math.Min(card.Figures.Length, 3);
			if (columns > 0)
			{
				float columnW = inner / columns;
				for (int f = 0; f < card.Figures.Length; f++)
				{
					int row = f / 3, column = f % 3;
					float fx = x + (column * columnW);
					float fy = y + 58f + (row * 32f);
					if (fy + 20f > box.End.Y - (card.Note.Length > 0 ? 14f : 2f))
					{
						break;
					}

					DrawString(sans, new Vector2(fx, fy), card.Figures[f].Label, HorizontalAlignment.Left, columnW - 4f, 10, new Color(LoadoutStyle.Muted, alpha));
					DrawString(mono, new Vector2(fx, fy + 15f), card.Figures[f].Value, HorizontalAlignment.Left, columnW - 4f, 12, new Color(LoadoutStyle.Text, alpha));
				}
			}

			if (card.Note.Length > 0 && box.Size.Y > 100f)
			{
				DrawString(sans, new Vector2(x, box.End.Y - 8f), card.Note, HorizontalAlignment.Left, inner, 10,
					new Color(card.Note.StartsWith("ANTI-ARMOUR", StringComparison.Ordinal) ? LoadoutStyle.Accent : LoadoutStyle.Muted, alpha));
			}
		}
	}
}
