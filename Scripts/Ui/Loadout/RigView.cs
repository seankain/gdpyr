using System;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The chest rig on the Kit tab (§7.2, #128): the ten slots on a flattened plate carrier, the
/// tray of items under it, the quick fills and the keys. Dragging an item lights every slot
/// that takes it and refuses the rest in red with the reason; a drum takes a free chest pair
/// as one; a drop on a full slot swaps, the displaced item returning to the tray; right-click
/// or <c>Del</c> empties a slot. While dragging, the footer previews the load and speed the
/// drop would leave. Every rule is <see cref="LoadoutEditor"/>'s; this draws it.
/// </summary>
public partial class RigView : VBoxContainer
{
	/// <summary>Drag data: a tray item is its <see cref="RigItem"/>; a slot's item is this plus the slot.</summary>
	public const int SlotDrag = 100;

	private readonly LoadoutScreen _screen;
	private RigCarrier _carrier;
	private readonly TrayCard[] _tray = new TrayCard[3];
	private Button _fillChest;
	private Button _defaultRig;
	private Button _emptyRig;

	public RigView(LoadoutScreen screen)
	{
		_screen = screen;
		AddThemeConstantOverride("separation", 8);
		SizeFlagsVertical = SizeFlags.ExpandFill;
		Build();
	}

	public LoadoutScreen Screen => _screen;

	public RigCarrier Carrier => _carrier;

	/// <summary>The tray's card for <paramref name="item"/>: for the checks' pointer.</summary>
	public TrayCard TrayCardFor(RigItem item) => Array.Find(_tray, card => card.Item == item);

	private void Build()
	{
		_carrier = new RigCarrier(this)
		{
			CustomMinimumSize = new Vector2(330f, 236f),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		AddChild(_carrier);

		Label hint = LoadoutStyle.Label(this,
			"Spares are used chest first, C1–C4 then W1–W6; where one sits changes only which slot the HUD shows spent.",
			LoadoutStyle.Muted, 10);
		hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		hint.CustomMinimumSize = new Vector2(300f, 0f);

		HBoxContainer itemsHead = LoadoutStyle.Row(this, 6);
		LoadoutStyle.Heading(itemsHead, "Items", 10);
		LoadoutStyle.Label(itemsHead, "drag onto a slot, or click to put one in the focused slot", LoadoutStyle.Faint, 10);

		HBoxContainer tray = LoadoutStyle.Row(this, 8);
		tray.MouseFilter = MouseFilterEnum.Pass;
		RigItem[] items = { RigItem.Primary, RigItem.Pistol, RigItem.Grenade };
		for (int i = 0; i < items.Length; i++)
		{
			_tray[i] = new TrayCard(this, items[i])
			{
				CustomMinimumSize = new Vector2(100f, 84f),
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			tray.AddChild(_tray[i]);
		}

		HBoxContainer fills = LoadoutStyle.Row(this, 8);
		fills.MouseFilter = MouseFilterEnum.Pass;
		_fillChest = LoadoutStyle.Button(fills, "Fill chest  F", () => _screen.Apply(EditorAction.FillChest), size: 12);
		_defaultRig = LoadoutStyle.Button(fills, "Default rig  R", () => _screen.Apply(EditorAction.DefaultRig), size: 12);
		_emptyRig = LoadoutStyle.Button(fills, "Empty rig  X", () => _screen.Apply(EditorAction.EmptyRig), size: 12);

		Label keys = LoadoutStyle.Label(this,
			"drag: place · right-click: empty a slot · ←↑→↓: move between slots · 1 2 3: put a magazine, pistol magazine or "
			+ "grenade in the focused slot · Del: empty it. A drum takes two chest slots side by side; spare magazines are "
			+ "always the primary's current type.", LoadoutStyle.Muted, 10);
		keys.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		keys.CustomMinimumSize = new Vector2(300f, 0f);
	}

	/// <summary>The heading's count: <c>8 / 10 slots</c>.</summary>
	public string SlotsText
	{
		get
		{
			Rig rig = _screen.Editor.Kit.Rig;
			return $"{Rig.Slots - rig.Count(RigItem.Empty)} / {Rig.Slots} slots";
		}
	}

	public void Refresh()
	{
		LoadoutEditor editor = _screen.Editor;
		_fillChest.Disabled = !editor.IsEnabled(EditorAction.FillChest);
		_defaultRig.Disabled = !editor.IsEnabled(EditorAction.DefaultRig);
		_emptyRig.Disabled = !editor.IsEnabled(EditorAction.EmptyRig);
		_fillChest.Text = editor.Kit.Build.HasDrum ? "Fill chest with drums  F" : "Fill chest with mags  F";
		_carrier.QueueRedraw();
		foreach (TrayCard card in _tray)
		{
			card.Refresh();
		}
	}

	/// <summary>A drag began somewhere: every slot lights for it.</summary>
	public void DragStarted() => _carrier.QueueRedraw();

	/// <summary>A drag ended, dropped or not: the previews go and the slots go back.</summary>
	public void DragEnded()
	{
		_carrier.ClearHover();
		if (_screen.Editor.ClearHover() != EditorOutcome.None)
		{
			_screen.RefreshFooter();
		}

		_carrier.QueueRedraw();
	}

	/// <summary>Reads a drag's data: an item from the tray, or the slot an item is dragged from (-1 for none).</summary>
	public static bool TryReadDrag(Variant data, out RigItem item, out int from, LoadoutEditor editor)
	{
		item = RigItem.Empty;
		from = -1;
		if (data.VariantType != Variant.Type.Int)
		{
			return false;
		}

		int value = data.AsInt32();
		if (value >= SlotDrag && value < SlotDrag + Rig.Slots)
		{
			from = value - SlotDrag;
			item = editor.Kit.Rig[from];
			return item != RigItem.Empty;
		}

		if (value is >= (int)RigItem.Primary and <= (int)RigItem.Grenade)
		{
			item = (RigItem)value;
			return true;
		}

		return false;
	}

	/// <summary>A control that draws one item, for the pointer to carry while dragging.</summary>
	public Control DragPreview(RigItem item)
	{
		PrimaryBuild build = _screen.Editor.Kit.Build;
		BuildDrawing.ItemLook look = BuildDrawing.LookOf(item, build);
		bool drum = look == BuildDrawing.ItemLook.Drum;
		var size = new Vector2(drum ? 110f : 56f, drum ? 90f : 112f) * _screen.UiScale;
		var holder = new Control { MouseFilter = MouseFilterEnum.Ignore };
		var canvas = new Canvas(c =>
		{
			var pen = new Pen(c, new Rect2(Vector2.Zero, c.Size), new Vector2(drum ? 110f : 56f, drum ? 90f : 112f));
			pen.Rect(1, 1, (drum ? 110f : 56f) - 2, (drum ? 90f : 112f) - 2, 6, new Color(LoadoutStyle.AccentBg, 0.85f), LoadoutStyle.Accent, 2f);
			BuildDrawing.Item(pen, look, 0, 8, drum ? 110f : 56f, (drum ? 90f : 112f) - 10);
		}, size)
		{
			Size = size,
			Position = -size * 0.5f,
		};
		holder.AddChild(canvas);
		return holder;
	}
}

/// <summary>The plate carrier and its ten slots (§7.2), drawn from <see cref="BuildDrawing.Carrier"/>.</summary>
public partial class RigCarrier : Control
{
	/// <summary>The carrier's tallest [px of the layout]: the tray and the quick fills stay in view under it at 1280 × 720.</summary>
	public const float MaxHeight = 290f;

	private readonly RigView _view;
	private int _hoverSlot = -1;
	private int _pointerSlot = -1;

	public RigCarrier(RigView view)
	{
		_view = view;
		MouseFilter = MouseFilterEnum.Stop;
		Resized += () =>
		{
			// As tall as the carrier is at this width, and no taller than leaves the tray and the
			// quick fills in view at 1280 × 720: the drawing keeps its aspect inside it.
			float height = Mathf.Min(Mathf.Round(Size.X * BuildDrawing.RigView.Y / BuildDrawing.RigView.X), MaxHeight);
			if (Mathf.Abs(CustomMinimumSize.Y - height) > 1f)
			{
				CustomMinimumSize = new Vector2(CustomMinimumSize.X, Mathf.Max(height, 200f));
			}

			QueueRedraw();
		};
		MouseExited += () =>
		{
			_pointerSlot = -1;
			QueueRedraw();
		};
	}

	private LoadoutEditor Editor => _view.Screen.Editor;

	private Pen PenFor() => new(this, new Rect2(Vector2.Zero, Size), BuildDrawing.RigView);

	public void ClearHover()
	{
		_hoverSlot = -1;
		QueueRedraw();
	}

	/// <summary>The slot under a point on this control, or -1.</summary>
	public int SlotAt(Vector2 point)
	{
		Vector2 local = PenFor().Unmap(point);
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			if (BuildDrawing.SlotBox(slot).Grow(3f).HasPoint(local))
			{
				return slot;
			}
		}

		return -1;
	}

	/// <summary>A slot's centre on this control, for the checks' pointer.</summary>
	public Vector2 SlotCentre(int slot) => PenFor().Map(BuildDrawing.SlotBox(slot).GetCenter());

	public override void _GuiInput(InputEvent @event)
	{
		switch (@event)
		{
			case InputEventMouseMotion motion:
			{
				int slot = SlotAt(motion.Position);
				if (slot != _pointerSlot)
				{
					_pointerSlot = slot;
					QueueRedraw();
				}

				break;
			}

			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } right:
			{
				int slot = SlotAt(right.Position);
				if (slot >= 0)
				{
					AcceptEvent();
					_view.Screen.Act(Editor.EmptySlot(slot));
				}

				break;
			}

			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } left:
			{
				int slot = SlotAt(left.Position);
				if (slot >= 0)
				{
					_view.Screen.Act(Editor.FocusSlot(slot));
				}

				break;
			}
		}
	}

	public override Variant _GetDragData(Vector2 atPosition)
	{
		int slot = SlotAt(atPosition);
		if (slot < 0 || Editor.Kit.Rig[slot] == RigItem.Empty)
		{
			return default;
		}

		// A drum is lifted by its pair's first slot, so it moves pair to pair.
		if (Editor.Kit.Build.HasDrum && Editor.Kit.Rig[slot] == RigItem.Primary && Rig.IsChest(slot))
		{
			slot &= ~1;
		}

		SetDragPreview(_view.DragPreview(Editor.Kit.Rig[slot]));
		_view.DragStarted();
		return RigView.SlotDrag + slot;
	}

	public override bool _CanDropData(Vector2 atPosition, Variant data)
	{
		if (!RigView.TryReadDrag(data, out RigItem item, out int from, Editor))
		{
			return false;
		}

		int slot = SlotAt(atPosition);
		if (slot != _hoverSlot)
		{
			_hoverSlot = slot;
			EditorOutcome preview = slot < 0 ? Editor.ClearHover()
				: from >= 0 ? Editor.HoverMove(from, slot)
				: Editor.HoverPlace(item, slot);
			if (preview != EditorOutcome.None)
			{
				_view.Screen.RefreshFooter();
			}

			QueueRedraw();
		}

		return slot >= 0 && Editor.Preview != null;
	}

	public override void _DropData(Vector2 atPosition, Variant data)
	{
		if (!RigView.TryReadDrag(data, out RigItem item, out int from, Editor))
		{
			return;
		}

		int slot = SlotAt(atPosition);
		_hoverSlot = -1;
		Editor.ClearHover();
		_view.Screen.Act(from >= 0 ? Editor.Move(from, slot) : Editor.Place(item, slot));
	}

	public override void _Notification(int what)
	{
		if (what == NotificationDragEnd)
		{
			_view.DragEnded();
		}
	}

	/// <summary>What the pointer carries now, if anything: from the tray or a slot.</summary>
	private bool Dragging(out RigItem item, out int from)
	{
		item = RigItem.Empty;
		from = -1;
		Viewport viewport = GetViewport();
		return viewport != null && viewport.GuiIsDragging()
			&& RigView.TryReadDrag(viewport.GuiGetDragData(), out item, out from, Editor);
	}

	public override void _Draw()
	{
		Pen pen = PenFor();
		LoadoutEditor editor = Editor;
		LoadoutSelection kit = editor.Kit;
		BuildDrawing.Carrier(pen);
		bool dragging = Dragging(out RigItem item, out int from);
		SlotTarget hovered = dragging && _hoverSlot >= 0
			? (from >= 0 ? MoveTarget(from, _hoverSlot, item) : editor.Target(item, _hoverSlot))
			: default;

		bool drum = kit.Build.HasDrum;
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			RigItem held = kit.Rig[slot];
			bool drumHere = drum && held == RigItem.Primary && Rig.IsChest(slot);
			if (drumHere && (slot & 1) == 1)
			{
				continue;
			}

			Rect2 box = BuildDrawing.SlotBox(slot);
			if (drumHere)
			{
				box.Size = new Vector2((box.Size.X * 2) + 6, box.Size.Y);
			}

			Color stroke = held != RigItem.Empty ? LoadoutStyle.Hex("5f6d62") : LoadoutStyle.Hex("4c5852");
			Color fill = held != RigItem.Empty ? LoadoutStyle.Hex("2c352a") : new Color(0.08f, 0.09f, 0.09f, 0.6f);
			float width = 1.4f;
			bool dashed = held == RigItem.Empty;
			if (dragging)
			{
				SlotTarget target = from >= 0 ? MoveTarget(from, slot, item) : editor.Target(item, slot);
				bool inHover = hovered.Ok && slot >= hovered.First && slot <= hovered.Last;
				if (inHover || (_hoverSlot == slot && hovered.Ok))
				{
					stroke = LoadoutStyle.Accent;
					fill = new Color(LoadoutStyle.Accent, 0.16f);
					width = 2.2f;
					dashed = false;
				}
				else if (!target.Ok)
				{
					stroke = LoadoutStyle.Bad;
					fill = new Color(LoadoutStyle.Bad, 0.12f);
					width = 2.2f;
					dashed = false;
				}
				else if (held == RigItem.Empty)
				{
					stroke = LoadoutStyle.Good;
					fill = new Color(LoadoutStyle.Good, 0.12f);
					width = 2.2f;
					dashed = false;
				}
			}

			if (dashed)
			{
				pen.Rect(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y, 6, fill, Colors.Transparent, 0f);
				pen.DashedRect(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y, stroke, 1.4f);
			}
			else
			{
				pen.Rect(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y, 6, fill, stroke, width);
			}

			pen.Rect(box.Position.X + 3, box.Position.Y + 3, box.Size.X - 6, 12, 3,
				held != RigItem.Empty ? LoadoutStyle.Hex("3a4536") : Colors.Transparent, Colors.Transparent, 0f);
			if (held != RigItem.Empty)
			{
				bool lifted = dragging && from >= 0 && (slot == from || (drumHere && slot == (from & ~1)));
				pen.Alpha = lifted ? 0.35f : 1f;
				BuildDrawing.Item(pen, BuildDrawing.LookOf(held, kit.Build), box.Position.X, box.Position.Y + 10, box.Size.X, box.Size.Y - 10);
				pen.Alpha = 1f;
				string count = CountOf(held, kit.Build);
				if (count.Length > 0)
				{
					pen.Text(box.GetCenter().X, box.End.Y - 4, count, LoadoutStyle.Hex("cfd6da"), 10.5f, HorizontalAlignment.Center, mono: true);
				}
			}
			else if (!dragging)
			{
				pen.Text(box.GetCenter().X, box.GetCenter().Y + 6, "+", LoadoutStyle.Hex("4f5c55"), 20, HorizontalAlignment.Center);
			}

			string label = drumHere ? $"{Rig.SlotName(slot)}+{Rig.SlotName(slot + 1)}" : Rig.SlotName(slot);
			pen.Text(box.Position.X + 5, box.Position.Y + 12, label, LoadoutStyle.Hex("7f8c84"), 9, mono: true);

			bool focused = _view.Screen.Editor.Tab == EditorTab.Kit && (editor.Focus == slot || (drumHere && editor.Focus == slot + 1));
			if (focused)
			{
				pen.DashedRect(box.Position.X - 3, box.Position.Y - 3, box.Size.X + 6, box.Size.Y + 6, LoadoutStyle.Accent, 1.6f, 4f);
			}
			else if (!dragging && _pointerSlot == slot)
			{
				pen.DashedRect(box.Position.X - 2, box.Position.Y - 2, box.Size.X + 4, box.Size.Y + 4, LoadoutStyle.Muted, 1.2f, 4f);
			}
		}

		if (dragging && _hoverSlot >= 0)
		{
			DrawTip(pen, _hoverSlot, hovered, item, from);
		}
	}

	/// <summary>A move's target: as a drop from the tray, but a grenade moved never counts against the four it is one of.</summary>
	private SlotTarget MoveTarget(int from, int slot, RigItem item)
	{
		SlotTarget target = Editor.Target(item, slot);
		if (!target.Ok && item == RigItem.Grenade && Editor.Kit.Rig[from] == RigItem.Grenade)
		{
			return new SlotTarget(true, string.Empty, slot, slot);
		}

		return target;
	}

	/// <summary>The rounds an item holds, printed under it: <c>30</c>, <c>12</c>, <c>200</c>; nothing for a grenade.</summary>
	public static string CountOf(RigItem item, in PrimaryBuild build)
	{
		switch (item)
		{
			case RigItem.Pistol:
				return Sim.Loadout.PistolMagazineRounds.ToString(System.Globalization.CultureInfo.InvariantCulture);
			case RigItem.Primary:
				int rounds = PrimaryBuild.Stats(build, Gdpyr.Core.WeaponCatalog.Parts).Carry.PouchRounds;
				return rounds > 0 ? rounds.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
			default:
				return string.Empty;
		}
	}

	private void DrawTip(Pen pen, int slot, SlotTarget target, RigItem item, int from)
	{
		LoadoutSelection kit = Editor.Kit;
		string name = Rig.SlotName(slot);
		string text;
		if (!target.Ok)
		{
			text = $"{name} · {target.Reason}";
		}
		else
		{
			RigItem there = kit.Rig[slot];
			bool swap = there != RigItem.Empty && !(from >= 0 && (slot == from || (kit.Build.HasDrum && (slot & ~1) == (from & ~1))));
			if (swap)
			{
				text = $"{name} · swap: the {LoadoutEditor.ItemNameOf(there, kit.Build)} goes back to the tray";
			}
			else if (item == RigItem.Primary)
			{
				float reload = PrimaryBuild.Stats(kit.Build, Gdpyr.Core.WeaponCatalog.Parts).ReloadSeconds;
				text = $"{name} · {(Rig.IsChest(slot) ? "chest" : "cummerbund")} · reloads in {KitReadouts.Fixed(reload, 1)} s";
			}
			else
			{
				text = $"{name} · {LoadoutEditor.ItemNameOf(item, kit.Build)}";
			}
		}

		Rect2 box = BuildDrawing.SlotBox(target.Ok ? target.First : slot);
		float width = Mathf.Clamp(text.Length * 6.6f + 24f, 120f, 360f);
		float x = Mathf.Clamp(box.GetCenter().X - (width * 0.5f), 4f, BuildDrawing.RigView.X - width - 4f);
		float y = Mathf.Max(box.Position.Y - 34f, 2f);
		Color tone = target.Ok ? LoadoutStyle.Accent : LoadoutStyle.Bad;
		pen.Rect(x, y, width, 26, 4, LoadoutStyle.Hex("2a1f14"), tone, 1.2f);
		pen.Text(x + 12, y + 17, text, target.Ok ? LoadoutStyle.Hex("f3d9a8") : LoadoutStyle.Hex("f5c4bb"), 11.5f);
	}
}

/// <summary>One card of the tray (§7.2): an item, what one weighs, how many the rig holds; greyed out when none more fits.</summary>
public partial class TrayCard : Control
{
	private readonly RigView _view;
	private readonly RigItem _item;
	private bool _hover;

	public TrayCard(RigView view, RigItem item)
	{
		_view = view;
		_item = item;
		MouseFilter = MouseFilterEnum.Stop;
		MouseDefaultCursorShape = CursorShape.Drag;
		Resized += QueueRedraw;
		MouseEntered += () =>
		{
			_hover = true;
			QueueRedraw();
		};
		MouseExited += () =>
		{
			_hover = false;
			QueueRedraw();
		};
	}

	public RigItem Item => _item;

	private LoadoutEditor Editor => _view.Screen.Editor;

	public void Refresh() => QueueRedraw();

	public override void _GuiInput(InputEvent @event)
	{
		// A click puts one in the focused slot: the key's action, for the mouse.
		if (@event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } && !GetViewport().GuiIsDragging())
		{
			_view.Screen.Act(Editor.Place(_item, Editor.Focus));
		}
	}

	public override Variant _GetDragData(Vector2 atPosition)
	{
		if (!Editor.TrayAvailable(_item, out _))
		{
			return default;
		}

		SetDragPreview(_view.DragPreview(_item));
		_view.DragStarted();
		return (int)_item;
	}

	/// <summary>A slot's item dropped on the tray goes back to it: the slot empties.</summary>
	public override bool _CanDropData(Vector2 atPosition, Variant data) =>
		RigView.TryReadDrag(data, out _, out int from, Editor) && from >= 0;

	public override void _DropData(Vector2 atPosition, Variant data)
	{
		if (RigView.TryReadDrag(data, out _, out int from, Editor) && from >= 0)
		{
			_view.Screen.Act(Editor.EmptySlot(from));
		}
	}

	public override void _Draw()
	{
		LoadoutSelection kit = Editor.Kit;
		bool available = Editor.TrayAvailable(_item, out string reason);
		var view = new Vector2(180f, 160f);
		var pen = new Pen(this, new Rect2(Vector2.Zero, Size), view);
		pen.Rect(1, 1, view.X - 2, view.Y - 2, 5, LoadoutStyle.Panel2, _hover && available ? LoadoutStyle.Accent : LoadoutStyle.Line2, 1.2f);
		pen.Alpha = available ? 1f : 0.4f;
		pen.Text(12, 22, Title(kit.Build), LoadoutStyle.Muted, 12);
		for (int i = 0; i < 3; i++)
		{
			for (int j = 0; j < 2; j++)
			{
				pen.Circle(160 + (j * 6), 14 + (i * 6), 1.3f, LoadoutStyle.Faint, Colors.Transparent, 0f);
			}
		}

		BuildDrawing.ItemLook look = BuildDrawing.LookOf(_item, kit.Build);
		if (look != BuildDrawing.ItemLook.None)
		{
			bool wide = look == BuildDrawing.ItemLook.Drum;
			BuildDrawing.Item(pen, look, wide ? 40 : 60, 32, wide ? 100 : 60, 92);
		}

		int count = _item == RigItem.Primary ? Rig.Counts(kit.Rig, kit.Build).Primary : kit.Rig.Count(_item);
		pen.Text(166, 58, $"×{count}", LoadoutStyle.Text, 16, HorizontalAlignment.Right, mono: true);
		pen.Text(12, 148, available ? Caption(kit.Build) : reason, available ? LoadoutStyle.Muted : LoadoutStyle.Bad, 11, mono: true);
		pen.Alpha = 1f;
	}

	private string Title(in PrimaryBuild build) => _item switch
	{
		RigItem.Pistol => "PISTOL MAG",
		RigItem.Grenade => "FRAG",
		_ when !build.HasPrimary => "PRIMARY",
		_ when build.Platform == Platform.Pump => build.Receiver == PrimaryBuild.ReceiverHesh ? "HESH ROUNDS" : "SHELL CARRIER",
		_ when build.HasDrum => "DRUM",
		_ => "RIFLE MAG",
	};

	private string Caption(in PrimaryBuild build)
	{
		switch (_item)
		{
			case RigItem.Pistol:
				return $"9 mm · {Sim.Loadout.PistolMagazineRounds}   {KitReadouts.Fixed(Sim.Loadout.PistolMagazineWeightKg, 2)} kg";
			case RigItem.Grenade:
				return $"max {Rig.MaxGrenades}   {KitReadouts.Fixed(Sim.Loadout.GrenadeWeightKg, 1)} kg";
			default:
				if (!build.HasPrimary)
				{
					return "no primary";
				}

				CarryStats carry = PrimaryBuild.Stats(build, Gdpyr.Core.WeaponCatalog.Parts).Carry;
				string round = LoadoutFooter.PrimaryShortName(build, Gdpyr.Core.WeaponCatalog.Parts);
				return $"{round} · {carry.PouchRounds}   {KitReadouts.Fixed(carry.PouchWeightKg, 2)} kg";
		}
	}
}
