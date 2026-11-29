using System;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// A control drawn by a delegate: the load bar, a stat's bar, the drop curve, the pattern
/// panel. Asks to be drawn again whenever it is resized.
/// </summary>
public partial class Canvas : Control
{
	public Canvas()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		Resized += QueueRedraw;
	}

	public Canvas(Action<Canvas> paint, Vector2 minimum) : this()
	{
		Paint = paint;
		CustomMinimumSize = minimum;
	}

	public Action<Canvas> Paint { get; set; }

	public override void _Draw() => Paint?.Invoke(this);
}
