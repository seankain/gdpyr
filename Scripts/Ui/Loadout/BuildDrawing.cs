using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// An outline built from moves, lines and quadratic curves, in a drawing's own units — the
/// subset of SVG paths the mockups' art is drawn in (<c>M</c>, <c>L</c>, <c>Q</c>, <c>Z</c>),
/// as calls rather than text so that no number goes through a culture's formatting.
/// </summary>
public sealed class Shape
{
	private const int CurveSteps = 8;

	private readonly List<List<Vector2>> _paths = new();
	private List<Vector2> _current;

	public IReadOnlyList<List<Vector2>> Paths => _paths;

	public static Shape M(float x, float y) => new Shape().Move(x, y);

	public Shape Move(float x, float y)
	{
		_current = new List<Vector2> { new(x, y) };
		_paths.Add(_current);
		return this;
	}

	public Shape L(float x, float y)
	{
		_current.Add(new Vector2(x, y));
		return this;
	}

	public Shape Q(float cx, float cy, float x, float y)
	{
		Vector2 from = _current[^1];
		var control = new Vector2(cx, cy);
		var to = new Vector2(x, y);
		for (int i = 1; i <= CurveSteps; i++)
		{
			float t = (float)i / CurveSteps;
			float u = 1f - t;
			_current.Add((u * u * from) + (2f * u * t * control) + (t * t * to));
		}

		return this;
	}

	/// <summary>Closes the outline; a closed outline is filled as well as stroked.</summary>
	public Shape Z() => this;

	/// <summary>The same outline reflected about <c>x = axis / 2</c>: the body's right side from its left.</summary>
	public Shape Mirrored(float width)
	{
		var mirrored = new Shape();
		foreach (List<Vector2> path in _paths)
		{
			var copy = new List<Vector2>(path.Count);
			foreach (Vector2 point in path)
			{
				copy.Add(new Vector2(width - point.X, point.Y));
			}

			mirrored._paths.Add(copy);
			mirrored._current = copy;
		}

		return mirrored;
	}
}

/// <summary>
/// Draws in a drawing's own units (a mockup's <c>viewBox</c>) on a control's canvas, scaled to
/// fit a rectangle and centred in it, as an SVG with <c>preserveAspectRatio</c> is.
/// </summary>
public sealed class Pen
{
	private readonly CanvasItem _canvas;
	private readonly Vector2 _origin;

	public Pen(CanvasItem canvas, Rect2 box, Vector2 view)
	{
		_canvas = canvas;
		Scale = Math.Max(Math.Min(box.Size.X / Math.Max(view.X, 1f), box.Size.Y / Math.Max(view.Y, 1f)), 0.01f);
		_origin = box.Position + ((box.Size - (view * Scale)) * 0.5f);
	}

	/// <summary>Screen pixels per drawing unit.</summary>
	public float Scale { get; }

	/// <summary>An opacity every colour is drawn at (the tray's ghosts, §7.2).</summary>
	public float Alpha { get; set; } = 1f;

	public Vector2 Map(float x, float y) => _origin + (new Vector2(x, y) * Scale);

	public Vector2 Map(Vector2 point) => _origin + (point * Scale);

	/// <summary>A drawing's point under a point on the control.</summary>
	public Vector2 Unmap(Vector2 point) => (point - _origin) / Scale;

	public Rect2 MapRect(float x, float y, float w, float h) => new(Map(x, y), new Vector2(w, h) * Scale);

	private Color A(Color colour) => new(colour.R, colour.G, colour.B, colour.A * Alpha);

	/// <summary>Fills each closed outline of <paramref name="shape"/> and strokes it.</summary>
	public void Fill(Shape shape, Color fill, Color stroke, float width = 1.4f)
	{
		foreach (List<Vector2> path in shape.Paths)
		{
			if (path.Count < 3)
			{
				continue;
			}

			var points = new Vector2[path.Count];
			for (int i = 0; i < path.Count; i++)
			{
				points[i] = Map(path[i]);
			}

			if (fill.A > 0f && Geometry2D.TriangulatePolygon(points).Length > 0)
			{
				_canvas.DrawColoredPolygon(points, A(fill));
			}

			if (stroke.A > 0f && width > 0f)
			{
				var closed = new Vector2[points.Length + 1];
				points.CopyTo(closed, 0);
				closed[^1] = points[0];
				_canvas.DrawPolyline(closed, A(stroke), Math.Max(width * Scale, 1f), true);
			}
		}
	}

	/// <summary>Strokes <paramref name="shape"/> as open lines (the mockups' <c>.detail</c>).</summary>
	public void Stroke(Shape shape, Color colour, float width = 1.1f)
	{
		foreach (List<Vector2> path in shape.Paths)
		{
			if (path.Count < 2)
			{
				continue;
			}

			var points = new Vector2[path.Count];
			for (int i = 0; i < path.Count; i++)
			{
				points[i] = Map(path[i]);
			}

			_canvas.DrawPolyline(points, A(colour), Math.Max(width * Scale, 1f), true);
		}
	}

	public void Line(float x1, float y1, float x2, float y2, Color colour, float width = 1.1f) =>
		_canvas.DrawLine(Map(x1, y1), Map(x2, y2), A(colour), Math.Max(width * Scale, 1f), true);

	public void Dashed(float x1, float y1, float x2, float y2, Color colour, float width = 1f, float dash = 4f) =>
		_canvas.DrawDashedLine(Map(x1, y1), Map(x2, y2), A(colour), Math.Max(width * Scale, 1f), Math.Max(dash * Scale, 2f));

	/// <summary>A rectangle with rounded corners of <paramref name="radius"/>, filled and stroked.</summary>
	public void Rect(float x, float y, float w, float h, float radius, Color fill, Color stroke, float width = 1.4f)
	{
		if (w <= 0f || h <= 0f)
		{
			return;
		}

		float r = Math.Clamp(radius, 0f, Math.Min(w, h) * 0.5f);
		var shape = new Shape();
		if (r <= 0.01f)
		{
			shape.Move(x, y).L(x + w, y).L(x + w, y + h).L(x, y + h).Z();
		}
		else
		{
			shape.Move(x + r, y).L(x + w - r, y).Q(x + w, y, x + w, y + r).L(x + w, y + h - r)
				.Q(x + w, y + h, x + w - r, y + h).L(x + r, y + h).Q(x, y + h, x, y + h - r).L(x, y + r)
				.Q(x, y, x + r, y).Z();
		}

		Fill(shape, fill, stroke, width);
	}

	/// <summary>A dashed rectangle's outline (an empty rig slot, a hovered card).</summary>
	public void DashedRect(float x, float y, float w, float h, Color colour, float width = 1.4f, float dash = 5f)
	{
		Dashed(x, y, x + w, y, colour, width, dash);
		Dashed(x + w, y, x + w, y + h, colour, width, dash);
		Dashed(x + w, y + h, x, y + h, colour, width, dash);
		Dashed(x, y + h, x, y, colour, width, dash);
	}

	public void Ellipse(float cx, float cy, float rx, float ry, Color fill, Color stroke, float width = 1.4f)
	{
		const int steps = 28;
		var shape = new Shape();
		shape.Move(cx + rx, cy);
		for (int i = 1; i < steps; i++)
		{
			float a = i * Mathf.Tau / steps;
			shape.L(cx + (rx * MathF.Cos(a)), cy + (ry * MathF.Sin(a)));
		}

		Fill(shape.Z(), fill, stroke, width);
	}

	public void Circle(float cx, float cy, float r, Color fill, Color stroke, float width = 1.4f) =>
		Ellipse(cx, cy, r, r, fill, stroke, width);

	/// <summary>Text with its baseline at <paramref name="y"/>, anchored left, centre or right at <paramref name="x"/>.</summary>
	public void Text(float x, float y, string text, Color colour, float size, HorizontalAlignment align = HorizontalAlignment.Left,
		bool mono = false)
	{
		Font font = mono ? LoadoutStyle.Mono : LoadoutStyle.Sans;
		int pixels = Math.Max((int)MathF.Round(size * Scale), 6);
		float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, pixels).X;
		Vector2 at = Map(x, y);
		at.X -= align switch
		{
			HorizontalAlignment.Center => width * 0.5f,
			HorizontalAlignment.Right => width,
			_ => 0f,
		};
		_canvas.DrawString(font, at, text, HorizontalAlignment.Left, -1, pixels, A(colour));
	}
}

/// <summary>Where a drawing's callouts point, in its own units (§7.3: a chip and a leader line per part).</summary>
public sealed class BuildAnchors
{
	public readonly Dictionary<BuildPart, Vector2> Parts = new();

	/// <summary>The left and right ends of the gun along the bore.</summary>
	public float Butt;
	public float Muzzle;
}

/// <summary>
/// The primary, its items and the body as the loadout screen draws them: a port of
/// <c>docs/loadout-v2/mockups/art.js</c>, each drawing a function of the build it shows. The bench
/// and the Kit tab's weapon card draw the gun from the #132 / #133 models (<see cref="BuildRender"/>,
/// #129, D57 (b)) and this drawing only when those do not load; the rig, the doll, the pistol and the
/// HUD are drawn here. Bipods are not drawn (D4).
/// </summary>
public static class BuildDrawing
{
	/// <summary>The gun drawings' <c>viewBox</c>, muzzle to the right.</summary>
	public static readonly Vector2 GunView = new(1000f, 360f);

	public static readonly Vector2 PistolView = new(220f, 160f);

	/// <summary>The flattened plate carrier's <c>viewBox</c> (§7.2).</summary>
	public static readonly Vector2 RigView = new(560f, 400f);

	/// <summary>The paper doll's <c>viewBox</c>, front view (§7.1).</summary>
	public static readonly Vector2 BodyView = new(400f, 760f);

	private static readonly Color Selected = LoadoutStyle.Accent;
	private static readonly Color SelectedFill = LoadoutStyle.Hex("3a3123");
	private static readonly Color SelectedDetail = LoadoutStyle.Hex("b9853a");

	private enum Tone
	{
		Part,
		Dark,
		Lite,
		Glass,
	}

	private static Color FillOf(Tone tone, bool selected) => selected ? SelectedFill : tone switch
	{
		Tone.Dark => LoadoutStyle.SteelDark,
		Tone.Lite => LoadoutStyle.Steel2,
		Tone.Glass => LoadoutStyle.Hex("1b2a33"),
		_ => LoadoutStyle.Steel,
	};

	private static void Part(Pen pen, Shape shape, Tone tone, bool selected) =>
		pen.Fill(shape, FillOf(tone, selected),
			selected ? Selected : tone == Tone.Glass ? LoadoutStyle.Hex("4f6d80") : LoadoutStyle.SteelEdge,
			selected ? 2.2f : 1.4f);

	private static void PartRect(Pen pen, float x, float y, float w, float h, float r, Tone tone, bool selected) =>
		pen.Rect(x, y, w, h, r, FillOf(tone, selected),
			selected ? Selected : tone == Tone.Glass ? LoadoutStyle.Hex("4f6d80") : LoadoutStyle.SteelEdge,
			selected ? 2.2f : 1.4f);

	private static void PartCircle(Pen pen, float cx, float cy, float r, Tone tone, bool selected) =>
		pen.Circle(cx, cy, r, FillOf(tone, selected), selected ? Selected : LoadoutStyle.SteelEdge, selected ? 2.2f : 1.4f);

	private static void Detail(Pen pen, Shape shape, bool selected) =>
		pen.Stroke(shape, selected ? SelectedDetail : LoadoutStyle.Detail, 1.1f);

	private static void DetailCircle(Pen pen, float cx, float cy, float r, bool selected) =>
		pen.Circle(cx, cy, r, Colors.Transparent, selected ? SelectedDetail : LoadoutStyle.Detail, 1.1f);

	/// <summary>Draws <paramref name="build"/> in <see cref="GunView"/>'s units, the part <paramref name="selected"/> highlighted.</summary>
	public static BuildAnchors Gun(Pen pen, in PrimaryBuild build, BuildPart? selected = null) =>
		build.Platform switch
		{
			Platform.Rifle => Rifle(pen, build, selected),
			Platform.Pump => Pump(pen, build, selected),
			_ => new BuildAnchors(),
		};

	// ---- the rifle ----------------------------------------------------------------------

	private readonly struct Frame
	{
		public readonly float X0, X1, Top, Mid, Bot, Bore, Brake;

		public Frame(float x0, float x1, float top, float mid, float bot, float bore, float brake)
		{
			X0 = x0;
			X1 = x1;
			Top = top;
			Mid = mid;
			Bot = bot;
			Bore = bore;
			Brake = brake;
		}
	}

	public static BuildAnchors Rifle(Pen pen, in PrimaryBuild build, BuildPart? selected = null)
	{
		Frame f = build.Receiver switch
		{
			PrimaryBuild.Receiver300 => new Frame(280, 470, 120, 150, 180, 10, 22),
			PrimaryBuild.Receiver308 => new Frame(272, 482, 116, 150, 186, 12, 30),
			PrimaryBuild.Receiver50 => new Frame(252, 500, 106, 150, 196, 16, 46),
			_ => new Frame(280, 470, 120, 150, 180, 9, 26),
		};

		bool fifty = build.Receiver == PrimaryBuild.Receiver50;
		bool intermediate = build.Receiver is PrimaryBuild.Receiver556 or PrimaryBuild.Receiver300;
		float x0 = f.X0, x1 = f.X1, top = f.Top, mid = f.Mid, bot = f.Bot;
		float hgEnd = build.Barrel switch
		{
			PrimaryBuild.BarrelCompact => x1 + 140,
			PrimaryBuild.BarrelMarksman => x1 + 245,
			_ => x1 + 215,
		};
		float bEnd = build.Barrel switch
		{
			PrimaryBuild.BarrelCompact => 720,
			PrimaryBuild.BarrelMarksman => 905,
			_ => 812,
		} + (fifty ? 25 : 0);
		const float boreY = 136f;
		float railY = top - 10;

		// Stock.
		bool st = selected == BuildPart.Stock;
		switch (build.Stock)
		{
			case PrimaryBuild.StockTelescoping:
				PartRect(pen, x0 - 100, 128, 102, 17, 3, Tone.Dark, st);
				Part(pen, Shape.M(x0 - 72, 122).L(x0 - 160, 116).L(x0 - 172, 116).L(x0 - 172, 206).L(x0 - 158, 206)
					.L(x0 - 118, 162).L(x0 - 72, 152).Z(), Tone.Part, st);
				PartRect(pen, x0 - 184, 110, 14, 102, 4, Tone.Dark, st);
				Detail(pen, Shape.M(x0 - 150, 130).L(x0 - 90, 132).Move(x0 - 150, 142).L(x0 - 100, 143), st);
				PartRect(pen, x0 - 112, 152, 10, 16, 2, Tone.Lite, st);
				break;
			case PrimaryBuild.StockStandard:
				Part(pen, Shape.M(x0 + 2, 122).L(x0 - 196, 116).L(x0 - 204, 210).L(x0 - 150, 204).L(x0 + 2, bot - 6).Z(),
					Tone.Part, st);
				PartRect(pen, x0 - 214, 112, 14, 102, 4, Tone.Dark, st);
				Detail(pen, Shape.M(x0 - 180, 128).L(x0 - 20, 130).Move(x0 - 150, 196).Q(x0 - 90, 170, x0 - 10, bot - 12), st);
				break;
			default:
				PartRect(pen, x0 - 30, 126, 32, 20, 5, Tone.Dark, st);
				PartCircle(pen, x0 - 30, 136, 6, Tone.Lite, st);
				break;
		}

		// Barrel and handguard.
		bool bt = selected == BuildPart.Barrel;
		float bh = f.Bore;
		PartRect(pen, hgEnd - 4, boreY - (bh / 2), bEnd - hgEnd - f.Brake + 4, bh, 2, Tone.Dark, bt);
		PartRect(pen, bEnd - f.Brake, boreY - (bh / 2) - 5, f.Brake, bh + 10, 3, Tone.Lite, bt);
		int ports = fifty ? 5 : 3;
		for (int i = 1; i < ports; i++)
		{
			float x = bEnd - f.Brake + (i * (f.Brake / ports));
			Detail(pen, Shape.M(x, boreY - (bh / 2) - 3).L(x, boreY + (bh / 2) + 3), bt);
		}

		Part(pen, Shape.M(x1 - 2, top + 2).L(hgEnd, top + 4).L(hgEnd, mid + 12).L(x1 - 2, mid + 12).Z(), Tone.Part, bt);
		for (float x = x1 + 22; x < hgEnd - 20; x += 34)
		{
			PartRect(pen, x, top + 16, 20, 9, 4, Tone.Dark, bt);
			PartRect(pen, x, mid - 6, 20, 9, 4, Tone.Dark, bt);
		}

		// Receiver: upper, lower, grip, trigger guard, magwell.
		bool rt = selected == BuildPart.Receiver;
		Part(pen, Shape.M(x0, top).L(x1, top).L(x1, mid).L(x0, mid).Z(), Tone.Lite, rt);
		Part(pen, Shape.M(x0 + 4, mid).L(x1 - 6, mid).L(x1 - 14, bot).L(x0 + 110, bot).L(x0 + 104, bot + 4)
			.L(x0 + 60, bot + 2).L(x0 + 10, bot - 4).Z(), Tone.Part, rt);
		Part(pen, Shape.M(x0 + 18, bot - 2).L(x0 + 58, bot - 2).L(x0 + 44, bot + 82).Q(x0 + 40, bot + 90, x0 + 30, bot + 88)
			.L(x0 + 8, bot + 84).Q(x0 + 2, bot + 80, x0 + 4, bot + 72).Z(), Tone.Dark, rt);
		Detail(pen, Shape.M(x0 + 60, bot).L(x0 + 60, bot + 22).Q(x0 + 62, bot + 30, x0 + 76, bot + 30).L(x0 + 106, bot + 30)
			.L(x0 + 108, bot), rt || selected == BuildPart.FireMode);
		Detail(pen, Shape.M(x0 + 72, bot + 2).Q(x0 + 78, bot + 12, x0 + 74, bot + 22), rt || selected == BuildPart.FireMode);
		Part(pen, Shape.M(x0 + 106, bot - 4).L(x0 + 168, bot - 4).L(x0 + 164, bot + 18).L(x0 + 110, bot + 18).Z(), Tone.Part, rt);
		PartRect(pen, x0 + 110, top + 8, (x1 - x0) * 0.34f, (mid - top) * 0.45f, 2, Tone.Dark, rt);
		PartRect(pen, x0 - 4, top + 4, 16, 9, 2, Tone.Dark, rt);
		DetailCircle(pen, x0 + 26, mid + 12, 4, rt || selected == BuildPart.FireMode);
		DetailCircle(pen, x1 - 40, mid + 10, 3, rt);

		// The rail along the top.
		PartRect(pen, x0 + 6, railY, hgEnd - x0 - 14, 10, 1, Tone.Dark, false);
		for (float x = x0 + 10; x < hgEnd - 12; x += 9)
		{
			pen.Rect(x, railY - 3, 5, 4, 0, LoadoutStyle.Hex("3c464e"), Colors.Transparent, 0f);
		}

		// Magazine.
		bool mt = selected == BuildPart.Magazine;
		float mw0 = x0 + 110, mw1 = x0 + 164, mTop = bot + 18;
		float length = build.Receiver switch
		{
			PrimaryBuild.Receiver308 => build.Magazine switch { PrimaryBuild.MagazineExtended => 94, PrimaryBuild.MagazineDrum => 58, _ => 58 },
			PrimaryBuild.Receiver50 => build.Magazine switch { PrimaryBuild.MagazineExtended => 82, PrimaryBuild.MagazineDrum => 62, _ => 54 },
			_ => build.Magazine switch { PrimaryBuild.MagazineExtended => 132, PrimaryBuild.MagazineDrum => 64, _ => 104 },
		};
		float curve = intermediate ? 0.2f : 0.06f;
		if (build.Magazine == PrimaryBuild.MagazineDrum)
		{
			float cx = ((mw0 + mw1) / 2) + 4;
			PartRect(pen, mw0 + 6, mTop - 2, mw1 - mw0 - 12, 26, 2, Tone.Part, mt);
			PartCircle(pen, cx, mTop + 24 + length, length, Tone.Part, mt);
			DetailCircle(pen, cx, mTop + 24 + length, length * 0.68f, mt);
			PartCircle(pen, cx, mTop + 24 + length, length * 0.2f, Tone.Lite, mt);
		}
		else
		{
			float w = build.Magazine == PrimaryBuild.MagazineExtended && intermediate ? 10 : 0;
			float a = mw0 + 6, b = mw1 - 6 + w, dx = length * curve;
			Part(pen, Shape.M(a, mTop - 2).L(b - w, mTop - 2).L(b, mTop + 14).L(b + dx, mTop + length - 6)
				.Q(b + dx, mTop + length, b + dx - 6, mTop + length).L(a + dx + 6, mTop + length)
				.Q(a + dx, mTop + length, a + dx, mTop + length - 6).Z(), Tone.Part, mt);
			PartRect(pen, a + dx - 3, mTop + length - 4, b - a + 6, 9, 3, Tone.Dark, mt);
			for (int i = 1; i <= 2; i++)
			{
				float share = 0.32f * i;
				Detail(pen, Shape.M(a + 8 + (dx * share), mTop + (length * share))
					.L(b - 8 + (dx * share), mTop + (length * share) + 2), mt);
			}
		}

		// Optic.
		bool ot = selected == BuildPart.Optic;
		switch (build.Optic)
		{
			case PrimaryBuild.OpticIron:
				Part(pen, Shape.M(x0 + 20, railY).L(x0 + 54, railY).L(x0 + 50, railY - 14).L(x0 + 26, railY - 14).Z(), Tone.Part, ot);
				PartRect(pen, x0 + 32, railY - 30, 12, 17, 2, Tone.Lite, ot);
				pen.Circle(x0 + 38, railY - 22, 3, LoadoutStyle.Bg, Colors.Transparent, 0f);
				Part(pen, Shape.M(hgEnd - 34, railY).L(hgEnd - 8, railY).L(hgEnd - 14, railY - 14).L(hgEnd - 28, railY - 14).Z(),
					Tone.Part, ot);
				PartRect(pen, hgEnd - 24, railY - 32, 5, 19, 0, Tone.Lite, ot);
				break;
			case PrimaryBuild.OpticReflex:
			{
				float ox = x0 + 72;
				PartRect(pen, ox, railY - 10, 66, 10, 2, Tone.Part, ot);
				Part(pen, Shape.M(ox + 4, railY - 10).L(ox + 4, railY - 42).Q(ox + 4, railY - 50, ox + 14, railY - 50)
					.L(ox + 54, railY - 50).Q(ox + 64, railY - 50, ox + 64, railY - 40).L(ox + 64, railY - 10).Z(), Tone.Lite, ot);
				PartRect(pen, ox + 12, railY - 43, 44, 26, 3, Tone.Glass, false);
				pen.Circle(ox + 34, railY - 30, 2.6f, LoadoutStyle.Hex("ff5a4a"), Colors.Transparent, 0f);
				break;
			}

			case PrimaryBuild.OpticMedium:
			{
				float ox = x0 + 44;
				PartRect(pen, ox + 18, railY - 10, 96, 10, 2, Tone.Part, ot);
				PartRect(pen, ox + 10, railY - 36, 118, 26, 5, Tone.Lite, ot);
				Part(pen, Shape.M(ox + 118, railY - 40).L(ox + 150, railY - 46).L(ox + 150, railY - 2).L(ox + 118, railY - 6).Z(),
					Tone.Part, ot);
				PartRect(pen, ox - 6, railY - 40, 18, 34, 4, Tone.Part, ot);
				PartRect(pen, ox + 50, railY - 46, 26, 10, 2, Tone.Dark, ot);
				pen.Circle(ox + 150, railY - 24, 2, new Color(LoadoutStyle.Hex("7ad0ff"), 0.6f), Colors.Transparent, 0f);
				break;
			}

			default:
			{
				float ox = x0 + 8;
				PartRect(pen, ox + 70, railY - 14, 16, 14, 2, Tone.Dark, ot);
				PartRect(pen, ox + 186, railY - 14, 16, 14, 2, Tone.Dark, ot);
				PartRect(pen, ox + 20, railY - 34, 230, 20, 8, Tone.Lite, ot);
				Part(pen, Shape.M(ox + 222, railY - 34).L(ox + 288, railY - 50).L(ox + 288, railY + 2).L(ox + 222, railY - 14).Z(),
					Tone.Part, ot);
				Part(pen, Shape.M(ox + 30, railY - 34).L(ox - 22, railY - 44).L(ox - 22, railY - 4).L(ox + 30, railY - 14).Z(),
					Tone.Part, ot);
				PartRect(pen, ox + 114, railY - 54, 24, 22, 3, Tone.Part, ot);
				PartRect(pen, ox + 110, railY - 60, 32, 8, 3, Tone.Dark, ot);
				PartCircle(pen, ox + 126, railY - 24, 9, Tone.Part, ot);
				break;
			}
		}

		var anchors = new BuildAnchors
		{
			Butt = build.Stock switch
			{
				PrimaryBuild.StockNone => x0 - 36,
				PrimaryBuild.StockTelescoping => x0 - 184,
				_ => x0 - 214,
			},
			Muzzle = bEnd,
		};
		anchors.Parts[BuildPart.Stock] = build.Stock == PrimaryBuild.StockNone ? new Vector2(x0 - 26, 128) : new Vector2(x0 - 130, 120);
		anchors.Parts[BuildPart.Receiver] = new Vector2(x0 + 70, top + 6);
		anchors.Parts[BuildPart.Optic] = build.Optic == PrimaryBuild.OpticIron ? new Vector2(x0 + 38, railY - 30) : new Vector2(x0 + 110, railY - 44);
		anchors.Parts[BuildPart.Barrel] = new Vector2((hgEnd + bEnd) / 2, boreY - (bh / 2));
		anchors.Parts[BuildPart.Magazine] = build.Magazine == PrimaryBuild.MagazineDrum
			? new Vector2(mw1 + (length * 0.7f), mTop + 24 + (length * 1.4f))
			: new Vector2(mw1 + (length * curve), mTop + (length * 0.8f));
		anchors.Parts[BuildPart.FireMode] = new Vector2(x0 + 26, mid + 12);
		return anchors;
	}

	// ---- the pump -----------------------------------------------------------------------

	public static BuildAnchors Pump(Pen pen, in PrimaryBuild build, BuildPart? selected = null)
	{
		bool hesh = build.Receiver == PrimaryBuild.ReceiverHesh;
		float x0 = hesh ? 290 : 300, x1 = hesh ? 492 : 470;
		float top = hesh ? 104 : 116, bot = hesh ? 184 : 172;
		float bTop = hesh ? 108 : 120, bH = hesh ? 30 : 15;
		float bEnd = build.Barrel switch
		{
			PrimaryBuild.BarrelCompact => 700,
			PrimaryBuild.BarrelLong => 922,
			_ => 822,
		};
		float tTop = bTop + bH + 2, tH = hesh ? 28 : 16;
		bool full = build.Tube == PrimaryBuild.TubeFull;
		float tEnd = hesh ? (full ? 742 : 622) : (full ? 774 : 642);

		bool st = selected == BuildPart.Stock;
		if (build.Stock == PrimaryBuild.StockFull)
		{
			Part(pen, Shape.M(x0 + 2, top + 8).L(x0 - 70, top + 18).L(x0 - 196, top + 22).L(x0 - 204, top + 104)
				.L(x0 - 150, top + 98).L(x0 - 60, bot - 6).L(x0 + 2, bot - 4).Z(), Tone.Part, st);
			PartRect(pen, x0 - 216, top + 16, 14, 94, 4, Tone.Dark, st);
			Detail(pen, Shape.M(x0 - 180, top + 36).L(x0 - 40, top + 30).Move(x0 - 150, top + 86).Q(x0 - 90, top + 70, x0 - 20, bot - 16), st);
		}
		else
		{
			PartRect(pen, x0 - 14, top + 12, 18, bot - top - 24, 5, Tone.Dark, st);
			Part(pen, Shape.M(x0 + 4, bot - 6).L(x0 + 44, bot - 6).L(x0 + 30, bot + 84).Q(x0 + 26, bot + 92, x0 + 16, bot + 90)
				.L(x0 - 8, bot + 84).Q(x0 - 14, bot + 80, x0 - 12, bot + 70).Z(), Tone.Part, st);
		}

		bool bt = selected == BuildPart.Barrel;
		PartRect(pen, x1 - 4, bTop, bEnd - x1 + 4, bH, 3, Tone.Dark, bt);
		PartRect(pen, x1, bTop - 4, bEnd - x1 - 6, 4, 1, Tone.Lite, bt);
		PartCircle(pen, bEnd - 8, bTop - 6, 3, Tone.Lite, bt);
		PartRect(pen, bEnd - 10, bTop - 2, 12, bH + 4, 2, Tone.Part, bt);

		bool tt = selected == BuildPart.Tube;
		PartRect(pen, x1 - 4, tTop, tEnd - x1 + 4, tH, tH / 2, Tone.Part, tt);
		PartRect(pen, tEnd - 12, tTop - 3, 14, tH + 6, 4, Tone.Lite, tt);
		for (float x = x1 + 170; x < tEnd - 24; x += 26)
		{
			DetailCircle(pen, x, tTop + (tH / 2), 1.6f, tt);
		}

		float f0 = x1 + 40, f1 = x1 + 156;
		PartRect(pen, f0, tTop - 6, f1 - f0, tH + 14, 6, Tone.Part, false);
		for (float x = f0 + 10; x < f1 - 6; x += 12)
		{
			Detail(pen, Shape.M(x, tTop - 2).L(x, tTop + tH + 4), false);
		}

		bool rt = selected == BuildPart.Receiver;
		Part(pen, Shape.M(x0, top + 10).Q(x0, top, x0 + 12, top).L(x1, top).L(x1, bot).L(x0 + 10, bot).Q(x0, bot, x0, bot - 10).Z(),
			Tone.Lite, rt);
		PartRect(pen, x0 + 60, top + 12, (x1 - x0) * 0.42f, (bot - top) * 0.32f, 3, Tone.Dark, rt);
		Detail(pen, Shape.M(x0 + 70, bot).L(x0 + 70, bot + 22).Q(x0 + 72, bot + 30, x0 + 86, bot + 30).L(x0 + 124, bot + 30)
			.L(x0 + 126, bot), rt);
		Detail(pen, Shape.M(x0 + 84, bot + 2).Q(x0 + 90, bot + 12, x0 + 86, bot + 22), rt);
		PartRect(pen, x0 + 130, bot - 12, x1 - x0 - 150, 8, 2, Tone.Dark, rt);

		var anchors = new BuildAnchors
		{
			Butt = build.Stock == PrimaryBuild.StockFull ? x0 - 216 : x0 - 14,
			Muzzle = bEnd + 2,
		};
		anchors.Parts[BuildPart.Stock] = build.Stock == PrimaryBuild.StockFull ? new Vector2(x0 - 120, top + 20) : new Vector2(x0 + 20, bot + 60);
		anchors.Parts[BuildPart.Receiver] = new Vector2(x0 + 100, top);
		anchors.Parts[BuildPart.Barrel] = new Vector2(((x1 + bEnd) / 2) + 60, bTop - 4);
		anchors.Parts[BuildPart.Tube] = new Vector2(tEnd - 40, tTop + tH);
		return anchors;
	}

	// ---- the pistol and the rig's items -----------------------------------------------

	public static void Pistol(Pen pen)
	{
		Part(pen, Shape.M(30, 30).L(190, 30).L(190, 62).L(30, 62).Z(), Tone.Lite, false);
		Part(pen, Shape.M(40, 62).L(120, 62).L(118, 74).L(84, 76).L(74, 140).Q(72, 148, 62, 148).L(44, 146).Q(36, 144, 38, 134).Z(),
			Tone.Part, false);
		Detail(pen, Shape.M(84, 64).L(84, 80).Q(86, 88, 98, 88).L(116, 88).L(118, 62), false);
		PartRect(pen, 186, 38, 8, 18, 2, Tone.Dark, false);
		Detail(pen, Shape.M(60, 40).L(120, 40).Move(60, 48).L(120, 48), false);
	}

	/// <summary>How a rig item looks for a build: a rifle magazine of its size, a drum, a shell carrier, a pistol magazine, a grenade.</summary>
	public enum ItemLook : byte
	{
		None = 0,
		Magazine,
		LongMagazine,
		ShortMagazine,
		Drum,
		Shells,
		Hesh,
		PistolMagazine,
		Grenade,
	}

	public static ItemLook LookOf(RigItem item, in PrimaryBuild build)
	{
		switch (item)
		{
			case RigItem.Pistol:
				return ItemLook.PistolMagazine;
			case RigItem.Grenade:
				return ItemLook.Grenade;
			case RigItem.Primary when build.Platform == Platform.Pump:
				return build.Receiver == PrimaryBuild.ReceiverHesh ? ItemLook.Hesh : ItemLook.Shells;
			case RigItem.Primary when build.HasDrum:
				return ItemLook.Drum;
			case RigItem.Primary when build.Receiver is PrimaryBuild.Receiver308 or PrimaryBuild.Receiver50:
				return ItemLook.ShortMagazine;
			case RigItem.Primary when build.Magazine == PrimaryBuild.MagazineExtended:
				return ItemLook.LongMagazine;
			case RigItem.Primary:
				return ItemLook.Magazine;
			default:
				return ItemLook.None;
		}
	}

	/// <summary>Draws an item in the <paramref name="w"/> × <paramref name="h"/> box at (<paramref name="x"/>, <paramref name="y"/>), in the pen's units.</summary>
	public static void Item(Pen pen, ItemLook look, float x, float y, float w, float h)
	{
		float cx = x + (w / 2);
		Color body = LoadoutStyle.Hex("3b444b");
		Color edge = LoadoutStyle.Hex("6a7882");
		Color foot = LoadoutStyle.Hex("2a3035");
		switch (look)
		{
			case ItemLook.Magazine:
			case ItemLook.LongMagazine:
			case ItemLook.ShortMagazine:
			{
				float ww = look == ItemLook.LongMagazine ? w * 0.62f : w * 0.46f;
				float hh = look == ItemLook.ShortMagazine ? h * 0.62f : h * 0.8f;
				float lx = cx - (ww / 2), ty = y + h - hh - 6;
				pen.Fill(Shape.M(lx, ty).L(lx + ww, ty).L(lx + ww + (ww * 0.18f), ty + hh).L(lx + (ww * 0.18f), ty + hh).Z(), body, edge, 1.2f);
				pen.Rect(lx + (ww * 0.12f), ty + hh - 4, ww * 1.06f, 7, 2, foot, edge, 1f);
				pen.Rect(lx + 3, ty - 5, ww - 6, 6, 1, LoadoutStyle.Brass, Colors.Transparent, 0f);
				break;
			}

			case ItemLook.PistolMagazine:
			{
				float ww = w * 0.3f, hh = h * 0.5f, lx = cx - (ww / 2), ty = y + h - hh - 8;
				pen.Rect(lx, ty, ww, hh, 2, LoadoutStyle.Hex("353d43"), edge, 1.2f);
				pen.Rect(lx - 2, ty + hh - 4, ww + 4, 6, 2, foot, edge, 1f);
				pen.Rect(lx + 3, ty - 4, ww - 6, 5, 1, LoadoutStyle.Brass, Colors.Transparent, 0f);
				break;
			}

			case ItemLook.Grenade:
			{
				float r = Math.Min(w, h) * 0.26f, cy = y + h - r - 10;
				pen.Circle(cx, cy, r, LoadoutStyle.Hex("55613f"), LoadoutStyle.Hex("8b9a66"), 1.2f);
				pen.Rect(cx - (r * 0.35f), cy - r - 9, r * 0.7f, 10, 2, LoadoutStyle.Hex("6b7480"), LoadoutStyle.Hex("8b97a0"), 1f);
				pen.Stroke(Shape.M(cx + (r * 0.35f), cy - r - 6).Q(cx + (r * 1.2f), cy - r, cx + (r * 0.9f), cy), LoadoutStyle.Hex("8b97a0"), 3f);
				pen.Circle(cx - (r * 0.55f), cy - r - 4, 4, Colors.Transparent, LoadoutStyle.Brass, 1.5f);
				break;
			}

			case ItemLook.Shells:
			{
				const int n = 6;
				float sw = Math.Min(w * 0.12f, 9f), gap = 2f, total = (n * sw) + ((n - 1) * gap);
				float lx = cx - (total / 2), hh = h * 0.42f, ty = y + h - hh - 10;
				pen.Rect(lx - 5, ty + (hh * 0.35f), total + 10, hh * 0.4f, 3, foot, LoadoutStyle.Hex("55616a"), 1f);
				for (int i = 0; i < n; i++)
				{
					pen.Rect(lx + (i * (sw + gap)), ty, sw, hh, 2, LoadoutStyle.Hex("b5443a"), Colors.Transparent, 0f);
					pen.Rect(lx + (i * (sw + gap)), ty + hh - 6, sw, 6, 0, LoadoutStyle.Brass, Colors.Transparent, 0f);
				}

				break;
			}

			case ItemLook.Hesh:
			{
				float sw = w * 0.22f, hh = h * 0.6f, ty = y + h - hh - 8;
				for (int i = 0; i < 2; i++)
				{
					float lx = cx - sw - 2 + (i * (sw + 4));
					pen.Rect(lx, ty, sw, hh, sw / 2.4f, LoadoutStyle.Hex("7d7046"), Colors.Transparent, 0f);
					pen.Rect(lx, ty + hh - 10, sw, 10, 2, LoadoutStyle.Brass, Colors.Transparent, 0f);
				}

				break;
			}

			case ItemLook.Drum:
			{
				float r = Math.Min(w / 2, h) * 0.44f, cy = y + (h / 2) + 4;
				pen.Circle(cx, cy, r, body, edge, 1.4f);
				pen.Circle(cx, cy, r * 0.66f, Colors.Transparent, LoadoutStyle.SteelEdge, 1f);
				pen.Circle(cx, cy, r * 0.18f, LoadoutStyle.SteelEdge, Colors.Transparent, 0f);
				pen.Rect(cx - 10, cy - r - 12, 20, 14, 2, LoadoutStyle.Brass, Colors.Transparent, 0f);
				break;
			}
		}
	}

	// ---- the rig ----------------------------------------------------------------------

	/// <summary>Each slot's box on the flattened carrier, C1–C4 then W1–W6, in <see cref="RigView"/>'s units.</summary>
	public static Rect2 SlotBox(int slot)
	{
		if (Rig.IsChest(slot))
		{
			return new Rect2(160 + (slot * 62), 112, 56, 128);
		}

		int w = slot - Rig.ChestSlots;
		return w < 3 ? new Rect2(20 + (w * 46), 260, 42, 96) : new Rect2(404 + ((w - 3) * 46), 260, 42, 96);
	}

	/// <summary>The plate carrier, flattened: straps, the front plate and the cummerbund, with their labels (§7.2).</summary>
	public static void Carrier(Pen pen)
	{
		Color webbing = LoadoutStyle.Hex("2a3127");
		Color seam = LoadoutStyle.Hex("4a5644");
		pen.Fill(Shape.M(150, 8).L(196, 8).L(206, 104).L(156, 104).Z(), webbing, seam);
		pen.Fill(Shape.M(410, 8).L(364, 8).L(354, 104).L(404, 104).Z(), webbing, seam);
		pen.Fill(Shape.M(8, 250).Q(140, 232, 280, 236).Q(420, 232, 552, 250).L(552, 366).Q(420, 352, 280, 356).Q(140, 352, 8, 366).Z(),
			LoadoutStyle.Hex("283023"), seam);
		pen.Fill(Shape.M(140, 100).Q(280, 86, 420, 100).L(428, 300).Q(280, 316, 132, 300).Z(), LoadoutStyle.Hex("313a2c"),
			LoadoutStyle.Hex("55644d"), 1.6f);
		pen.Dashed(150, 252, 410, 252, seam, 1f, 4f);
		for (int i = 0; i < 6; i++)
		{
			pen.Line(148 + (i * 52), 262, 148 + (i * 52), 292, LoadoutStyle.Hex("3f4a39"), 5f);
		}

		Color label = LoadoutStyle.Hex("6d7a73");
		pen.Text(280, 288, "PLATE CARRIER", LoadoutStyle.Hex("55644d"), 11, HorizontalAlignment.Center);
		pen.Text(81, 386, "CUMMERBUND · LEFT", label, 11, HorizontalAlignment.Center);
		pen.Text(479, 386, "CUMMERBUND · RIGHT", label, 11, HorizontalAlignment.Center);
		pen.Text(280, 34, "CHEST · BETWEEN THE STRAPS", label, 11, HorizontalAlignment.Center);
	}

	// ---- the body -----------------------------------------------------------------------

	/// <summary>Where each region's callout points on the body, in <see cref="BodyView"/>'s units.</summary>
	public static Vector2 BodyAnchor(HitRegion region) => region switch
	{
		HitRegion.Head => new Vector2(222, 56),
		HitRegion.Neck => new Vector2(214, 140),
		HitRegion.Arms => new Vector2(116, 220),
		HitRegion.Torso => new Vector2(236, 236),
		HitRegion.Groin => new Vector2(214, 358),
		_ => new Vector2(178, 450),
	};

	/// <summary>
	/// The front-view body (§7.1): the uniform, then each piece the kit wears in its class's
	/// colour, the region <paramref name="selected"/> outlined in the accent. With
	/// <paramref name="regionFill"/>, the HUD's doll (§7.6): only the regions, each in the
	/// colour it gives.
	/// </summary>
	public static void Body(Pen pen, BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules,
		HitRegion? selected = null, Func<HitRegion, Color?> regionFill = null, Func<HitRegion, Color?> regionStroke = null)
	{
		Color body = LoadoutStyle.Uniform;
		Color edge = LoadoutStyle.Hex("4b564c");
		Color dark = LoadoutStyle.Hex("262c28");
		Color Fill(HitRegion region, Color fallback) => regionFill?.Invoke(region) ?? fallback;
		Color Edge(HitRegion region) => regionStroke?.Invoke(region) ?? edge;
		float Width(HitRegion region) => regionStroke?.Invoke(region) != null ? 3f : 1.4f;

		Shape armL = Shape.M(138, 166).L(116, 172).L(102, 290).L(128, 293).L(142, 206).Z();
		Shape foreL = Shape.M(102, 290).L(128, 293).L(124, 402).L(100, 400).Z();
		Shape thighL = Shape.M(142, 378).L(198, 378).L(194, 540).L(150, 540).Z();
		Shape shinL = Shape.M(150, 540).L(194, 540).L(188, 690).L(156, 690).Z();
		Shape bootL = Shape.M(152, 686).L(192, 686).L(196, 728).L(138, 728).Q(136, 712, 152, 706).Z();
		foreach (Shape limb in new[] { armL, foreL })
		{
			pen.Fill(limb, Fill(HitRegion.Arms, body), Edge(HitRegion.Arms), Width(HitRegion.Arms));
			pen.Fill(limb.Mirrored(400), Fill(HitRegion.Arms, body), Edge(HitRegion.Arms), Width(HitRegion.Arms));
		}

		pen.Ellipse(111, 418, 13, 18, dark, edge);
		pen.Ellipse(289, 418, 13, 18, dark, edge);
		foreach (Shape leg in new[] { thighL, shinL })
		{
			pen.Fill(leg, Fill(HitRegion.Legs, body), Edge(HitRegion.Legs), Width(HitRegion.Legs));
			pen.Fill(leg.Mirrored(400), Fill(HitRegion.Legs, body), Edge(HitRegion.Legs), Width(HitRegion.Legs));
		}

		pen.Fill(bootL, dark, edge);
		pen.Fill(bootL.Mirrored(400), dark, edge);
		pen.Rect(148, 522, 48, 40, 12, dark, edge);
		pen.Rect(204, 522, 48, 40, 12, dark, edge);
		pen.Fill(Shape.M(144, 326).L(256, 326).L(262, 384).L(138, 384).Z(), Fill(HitRegion.Groin, body), Edge(HitRegion.Groin),
			Width(HitRegion.Groin));
		pen.Fill(Shape.M(134, 164).Q(200, 146, 266, 164).L(270, 198).L(258, 330).L(142, 330).L(130, 198).Z(),
			Fill(HitRegion.Torso, body), Edge(HitRegion.Torso), Width(HitRegion.Torso));
		pen.Rect(186, 118, 28, 36, 6, Fill(HitRegion.Neck, body), Edge(HitRegion.Neck), Width(HitRegion.Neck));
		pen.Ellipse(200, 88, 32, 38, Fill(HitRegion.Head, LoadoutStyle.Hex("2f3631")), Edge(HitRegion.Head), Width(HitRegion.Head));
		pen.Rect(172, 80, 56, 16, 7, LoadoutStyle.Hex("1d2326"), LoadoutStyle.SteelEdge);
		pen.Rect(176, 83, 22, 10, 4, LoadoutStyle.Hex("3b5361"), Colors.Transparent, 0f);
		pen.Rect(202, 83, 22, 10, 4, LoadoutStyle.Hex("3b5361"), Colors.Transparent, 0f);
		pen.Fill(Shape.M(134, 330).L(266, 330).L(266, 344).L(134, 344).Z(), LoadoutStyle.Hex("2a302b"), Colors.Transparent, 0f);
		pen.Rect(190, 331, 20, 12, 2, LoadoutStyle.Hex("4a5158"), LoadoutStyle.Hex("2a302b"));
		if (regionFill != null)
		{
			return;
		}

		Color ink = LoadoutStyle.Hex("1d2220");
		void Piece(Shape shape, BodyArmourTier tier, HitRegion region)
		{
			bool on = selected == region;
			pen.Fill(shape, LoadoutStyle.TierColour(tier), on ? LoadoutStyle.Accent : ink, on ? 2.4f : 1.4f);
		}

		if ((modules & ArmourModules.Legs) != 0)
		{
			Shape guard = Shape.M(144, 394).L(198, 394).L(194, 498).L(150, 498).Z();
			Piece(guard, BodyArmourTier.Light, HitRegion.Legs);
			Piece(guard.Mirrored(400), BodyArmourTier.Light, HitRegion.Legs);
		}

		if ((modules & ArmourModules.Arms) != 0)
		{
			Shape guard = Shape.M(136, 174).L(116, 178).L(108, 252).L(134, 256).L(142, 206).Z();
			Piece(guard, BodyArmourTier.Light, HitRegion.Arms);
			Piece(guard.Mirrored(400), BodyArmourTier.Light, HitRegion.Arms);
		}

		if ((modules & ArmourModules.Groin) != 0)
		{
			Piece(Shape.M(170, 334).L(230, 334).L(224, 384).Q(200, 398, 176, 384).Z(), BodyArmourTier.Light, HitRegion.Groin);
		}

		if (vest != BodyArmourTier.None)
		{
			Piece(vest == BodyArmourTier.Light
				? Shape.M(150, 168).L(250, 168).L(254, 306).L(146, 306).Z()
				: Shape.M(146, 162).Q(200, 152, 254, 162).L(262, 322).L(138, 322).Z(), vest, HitRegion.Torso);
			if (vest == BodyArmourTier.Heavy)
			{
				Piece(Shape.M(156, 322).L(244, 322).L(236, 356).L(164, 356).Z(), vest, HitRegion.Torso);
			}

			pen.Stroke(Shape.M(160, 190).L(240, 190).Move(160, 214).L(240, 214), new Color(ink, 0.5f), 1.2f);
		}

		if ((modules & ArmourModules.Neck) != 0)
		{
			Piece(Shape.M(174, 128).L(226, 128).L(236, 162).L(164, 162).Z(), BodyArmourTier.Light, HitRegion.Neck);
		}

		if (helmet == BodyArmourTier.Light)
		{
			Piece(Shape.M(161, 100).Q(156, 46, 200, 42).Q(244, 46, 239, 100).L(229, 100).Q(227, 78, 200, 76).Q(173, 78, 171, 100).Z(),
				BodyArmourTier.Light, HitRegion.Head);
			pen.Rect(190, 50, 20, 12, 2, LoadoutStyle.Hex("2a3035"), ink);
			pen.Stroke(Shape.M(168, 70).Q(200, 58, 232, 70), new Color(ink, 0.45f));
		}
		else if (helmet == BodyArmourTier.Heavy)
		{
			Piece(Shape.M(156, 98).Q(154, 38, 200, 36).Q(246, 38, 244, 98).L(248, 106).L(152, 106).Z(), BodyArmourTier.Heavy,
				HitRegion.Head);
			pen.Ellipse(158, 98, 10, 16, LoadoutStyle.Hex("4a5158"), ink);
			pen.Ellipse(242, 98, 10, 16, LoadoutStyle.Hex("4a5158"), ink);
			pen.Rect(166, 72, 68, 34, 8, new Color(LoadoutStyle.Hex("26343d"), 0.85f), ink);
		}
	}
}
