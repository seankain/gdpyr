using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui;

/// <summary>
/// The medium-range optic's sight picture (docs/LOADOUT_V2.md §6.3, D41 (a)): a reticle ring
/// with a centre dot and short stadia over the view, which — unlike the sniper's
/// <see cref="ScopeOverlay"/> — is not blacked out round it. Fades in over the last part of
/// the raise, as the scope's surround does, so the hip reticle and this never both stand.
///
/// Presentation only, from the local player's sights (<see cref="LocalAim"/>), which the
/// simulation advanced from the recorded frames; nothing here feeds it.
/// </summary>
public partial class SightRing : Control
{
	/// <summary>Raise progress from which the ring starts to show; full at the top of the raise.</summary>
	[Export]
	public float FadeInAt = 0.5f;

	/// <summary>The ring's radius as a share of the screen's shorter side.</summary>
	[Export]
	public float RingRadius = 0.07f;

	[Export]
	public Color RingColor = new(0.08f, 0.08f, 0.08f, 0.9f);

	[Export]
	public Color DotColor = new(0.85f, 0.15f, 0.1f, 1f);

	private const int ArcSegments = 72;

	private float _opacity;
	private Vector2 _drawnSize;

	public override void _Ready()
	{
		// Never in the way of a click, as the scope overlay is not.
		MouseFilter = MouseFilterEnum.Ignore;
		Visible = false;
		SetProcess(!Bootstrap.IsDedicatedServer);
	}

	public override void _Process(double delta)
	{
		float opacity = Opacity();
		if (Mathf.IsEqualApprox(opacity, _opacity) && _drawnSize == Size)
		{
			return;
		}

		_opacity = opacity;
		_drawnSize = Size;
		Visible = opacity > 0f;
		QueueRedraw();
	}

	public override void _Draw()
	{
		if (_opacity <= 0f)
		{
			return;
		}

		Vector2 centre = Size * 0.5f;
		float radius = Mathf.Min(Size.X, Size.Y) * RingRadius;
		if (radius <= 0f)
		{
			return;
		}

		Color ring = Fade(RingColor);
		float width = Mathf.Max(radius * 0.035f, 1.5f);
		DrawArc(centre, radius, 0f, Mathf.Tau, ArcSegments, ring, width, true);

		// Four stadia from the ring inwards, leaving the middle clear for the dot.
		float inner = radius * 0.55f;
		DrawLine(centre - new Vector2(radius, 0f), centre - new Vector2(inner, 0f), ring, width, true);
		DrawLine(centre + new Vector2(inner, 0f), centre + new Vector2(radius, 0f), ring, width, true);
		DrawLine(centre - new Vector2(0f, radius), centre - new Vector2(0f, inner), ring, width, true);
		DrawLine(centre + new Vector2(0f, inner), centre + new Vector2(0f, radius), ring, width, true);

		DrawCircle(centre, Mathf.Max(radius * 0.045f, 1.5f), Fade(DotColor));
	}

	private float Opacity()
	{
		if (!LocalAim.TryRead(out AimStats stats, out float progress) || stats.Sight != AimSight.Ring)
		{
			return 0f;
		}

		float fadeIn = Mathf.Clamp(FadeInAt, 0f, 0.99f);
		return Mathf.Clamp((progress - fadeIn) / (1f - fadeIn), 0f, 1f);
	}

	private Color Fade(Color color) => new(color.R, color.G, color.B, color.A * _opacity);
}
