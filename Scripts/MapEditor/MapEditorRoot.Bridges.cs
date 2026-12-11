using System.Collections.Generic;
using Gdpyr.Sim;
using Gdpyr.Sim.Level;
using Godot;

namespace Gdpyr.MapEditor;

/// <summary>
/// The bridge tool (docs/LEVEL_EDITOR.md §8.5, §6.7, LE6): pick a section, toggle supports, click.
/// Free connectors are drawn as rings, and the one a section would take is lit; near one, the
/// section's ghost takes the pose that joins it there, by the end that suits the ring — a ramp on
/// along a ramp's slope, down from a level end (<see cref="BridgeRules.JoiningEnd"/>) — or, turned end
/// for end with <c>Tab</c>, by its other end. With none near it floats under the mouse, turned as <c>R</c> turns it:
/// at the height of the last section placed, which <c>PgUp</c> and <c>PgDn</c> move a quarter metre,
/// or, before one is placed, with its −Z end on the ground.
///
/// A placed section is picked by the ray through the mouse, at whatever height it stands. A click on
/// one selects it, unless the mouse is on the lit ring. Dragged, clicked again, or with <c>M</c>, the
/// selected section is picked up and follows the mouse, joining a ring as a new section does, until
/// the drag is let go or a click puts it down; <c>Esc</c> puts it back. Selected, <c>R</c>, <c>PgUp</c>
/// and <c>PgDn</c> turn, raise and lower it where it is, and <c>Del</c> takes it up. Each is one step
/// to undo, and a section moved keeps its place in the file. Every one of these is a command an
/// engine check gives as the panel does.
/// </summary>
public partial class MapEditorRoot
{
	/// <summary>How far along the ray through the mouse a section is picked [m]: as far as the ground is.</summary>
	private const float PickReach = 4000f;

	/// <summary>The section a click places: a span or a ramp.</summary>
	public ushort Section { get; private set; } = PrefabSpecs.BridgeSpan;

	/// <summary>Whether a section placed stands on piers (§6.7).</summary>
	public bool Supports { get; private set; } = true;

	/// <summary><c>Tab</c>: a section joins a connector by the other end from the one that suits it (§6.7); a ramp goes the other way up.</summary>
	public bool EndForEnd { get; private set; }

	/// <summary>The deck's top a floating section is put at [m]: the last section placed's; null for its −Z end on the ground.</summary>
	public float? FloatHeight { get; private set; }

	/// <summary>
	/// What placing the section where the mouse is would do, or putting down there the section being
	/// moved; null while no ghost is shown.
	/// </summary>
	public SectionCheck SectionCheck { get; private set; }

	/// <summary>The section being moved, by its index in the file; −1 for none. It stays where it is until it is put down.</summary>
	public int Held { get; private set; } = -1;

	/// <summary>The placed section the ray through the mouse meets before the ground: what a click selects. −1 for none.</summary>
	public int SectionUnderMouse { get; private set; } = -1;

	private MeshInstance3D _bridgeLines;
	private ImmediateMesh _bridgeMesh;
	private int _sectionChanges = -1;
	private string _sectionAsked;
	private float _heldHeight;
	private float _heldYaw;
	private Vector2 _grab;
	private Vector2? _pressedAt;
	private (Vector3 From, Vector3 Direction)? _pressedRay;
	private int _pressedOn = -1;
	private bool _dragging;

	// ---- commands -------------------------------------------------------------------------------

	/// <summary>Picks the section a click places.</summary>
	public void SelectSection(ushort id)
	{
		if (PrefabSpecs.TryGet(id, out PrefabSpec spec) && spec.Kind == PrefabKind.Bridge)
		{
			Section = id;
			_sectionChanges = -1;
			Say($"{spec.Name}: click to place it; Tab turns it end for end, PgUp and PgDn raise and lower it, U its supports");
			RefreshBridgePanel();
		}
	}

	/// <summary><c>U</c>: supports on or off for the sections placed from now.</summary>
	public void SetSupports(bool on)
	{
		Supports = on;
		_sectionChanges = -1;
		Say(on ? "sections stand on piers" : "sections stand on nothing: free-floating, or on their joints");
		RefreshBridgePanel();
	}

	/// <summary><c>Tab</c>: a section joins by its other end.</summary>
	public void TurnEndForEnd()
	{
		EndForEnd = !EndForEnd;
		_sectionChanges = -1;
		Say(EndForEnd
			? "end for end: a ramp joins a ring the other way up"
			: "a ramp joins a ring on along a ramp's slope, or down from a level end");
		RefreshBridgePanel();
	}

	/// <summary>
	/// A floating section a quarter metre up (+1) or down (−1): from the last section placed's height,
	/// or else from the height that puts its −Z end on the ground under the mouse.
	/// </summary>
	public void NudgeSection(int direction)
	{
		if (Editing == null)
		{
			return;
		}

		float from = FloatHeight
			?? (Cursor is { } at ? BridgeRules.GroundUnderEnd(Editing.Document.Terrain, Section, at.X, at.Z, GhostYaw) : 0f);
		FloatHeight = MapEditorControls.Nudge(from, direction);
		_sectionChanges = -1;
		Say($"a floating section's deck at {FloatHeight:0.00} m");
		RefreshBridgePanel();
	}

	/// <summary>Sets the height a floating section is put at [m], exactly: what <c>PgUp</c> and <c>PgDn</c> step.</summary>
	public void SetFloatHeight(float? height)
	{
		FloatHeight = height;
		_sectionChanges = -1;
		RefreshBridgePanel();
	}

	/// <summary>
	/// The request a click at (x, z) makes for a new section (§6.7), with the mouse straight over it:
	/// on the nearest free connector within 3 m, or floating there at <see cref="FloatHeight"/> — or
	/// with its −Z end on the ground there — turned to the ghost's yaw.
	/// </summary>
	public PlacementRequest SectionRequestAt(float x, float z, out Connector? target)
	{
		target = null;
		if (Editing == null)
		{
			return default;
		}

		BridgeRules.Down(x, z, out Vector3 from, out Vector3 direction);
		return SectionRequest(from, direction, x, z, out target);
	}

	/// <summary>What placing the section at (x, z) would do, without doing it: the ghost's answer.</summary>
	public SectionCheck GhostSection(float x, float z)
	{
		PlacementRequest request = SectionRequestAt(x, z, out Connector? target);
		return Editing?.CheckSection(request, -1, target);
	}

	/// <summary>Places the section at (x, z), its piers and its landings, as one step, when §6.5 and §6.7 take it.</summary>
	public SectionCheck PlaceSectionAt(float x, float z)
	{
		if (Editing == null)
		{
			return null;
		}

		PlacementRequest request = SectionRequestAt(x, z, out Connector? target);
		return PlaceSection(request, target);
	}

	/// <summary>
	/// Selects the section a ray meets first, before the ground, as a click with the bridge tool does:
	/// its index; −1, and nothing selected, for none.
	/// </summary>
	public int SelectSectionAt(Vector3 from, Vector3 direction)
	{
		if (Editing == null)
		{
			return -1;
		}

		direction = direction.Normalized();
		Vector3? ground = Editing.Document.Terrain.Raycast(from, direction, PickReach, out Vector3 hit) ? hit : null;
		int index = SectionOn(from, direction, ground);
		if (index < 0)
		{
			Select(-1);
			return -1;
		}

		SelectPlaced(index);
		return index;
	}

	/// <summary>
	/// <c>M</c>, or a click on the selected section: it is picked up, to follow the mouse until a click
	/// puts it down (§8.5). False with no section selected, or one held already.
	/// </summary>
	public bool PickUpSelected()
	{
		if (Editing == null || Held >= 0 || !SelectedSection(out _))
		{
			return false;
		}

		PickUp(Selected, MouseRay is { } ray && SectionUnderMouse == Selected ? ray : null);
		return true;
	}

	/// <summary>What putting the section being moved down at (x, z) would do, without doing it: its ghost's answer there.</summary>
	public SectionCheck HeldGhostAt(float x, float z)
	{
		if (Editing == null || Held < 0)
		{
			return null;
		}

		BridgeRules.Down(x, z, out Vector3 from, out Vector3 direction);
		PlacementRequest request = HeldRequest(from, direction, x, z, out Connector? target);
		return Editing.CheckSection(request, Held, target);
	}

	/// <summary>
	/// Puts the section being moved down at (x, z), or on the free connector nearest there, as one step:
	/// as a click with the mouse straight over (x, z) does.
	/// </summary>
	public SectionCheck PutDownAt(float x, float z)
	{
		if (Editing == null || Held < 0)
		{
			return null;
		}

		BridgeRules.Down(x, z, out Vector3 from, out Vector3 direction);
		PlacementRequest request = HeldRequest(from, direction, x, z, out Connector? target);
		return PutDown(request, target);
	}

	/// <summary><c>Esc</c> or the right button: the section being moved is put back where it was, and stays selected.</summary>
	public void DropHeld()
	{
		if (Held < 0)
		{
			return;
		}

		int index = Held;
		ForgetHeld();
		_sectionChanges = -1;
		Say($"{NameOf(index)} {index} put back where it was");
		RefreshBridgePanel();
	}

	/// <summary>
	/// <c>R</c> (+1) and <c>Shift+R</c> (−1), to the next 15° step: the section being moved, about the
	/// point the mouse holds it by; else the selected section where it is, as one step; else a floating
	/// section's ghost. The check of the selected section turned, or null.
	/// </summary>
	public SectionCheck TurnSection(int direction)
	{
		if (Editing == null)
		{
			return null;
		}

		if (Held >= 0)
		{
			float was = _heldYaw;
			_heldYaw = MapEditorControls.Turn(_heldYaw, direction);
			Vector3 grab = new Vector3(_grab.X, 0f, _grab.Y).Rotated(Vector3.Up, _heldYaw - was);
			_grab = new Vector2(grab.X, grab.Z);
			Say($"moving {NameOf(Held)} {Held}: turned to {Mathf.RadToDeg(_heldYaw):0}°");
			return null;
		}

		if (SelectedSection(out MapObject placed))
		{
			PlacementRequest request = MapEditSession.RequestFor(placed);
			request.Yaw = MapEditorControls.Turn(request.Yaw, direction);
			return ReplaceSection(request, $"turned to {Mathf.RadToDeg(request.Yaw):0}°");
		}

		GhostYaw = MapEditorControls.Turn(GhostYaw, direction);
		_sectionChanges = -1;
		Say($"a floating section turned to {Mathf.RadToDeg(GhostYaw):0}°");
		return null;
	}

	/// <summary>
	/// <c>PgUp</c> (+1) and <c>PgDn</c> (−1), a quarter metre: the section being moved; else the selected
	/// section where it is, as one step; else a floating section. The check of the selected section
	/// raised or lowered, or null.
	/// </summary>
	public SectionCheck RaiseSection(int direction)
	{
		if (Editing == null)
		{
			return null;
		}

		if (Held >= 0)
		{
			_heldHeight = MapEditorControls.Nudge(_heldHeight, direction);
			Say($"moving {NameOf(Held)} {Held}: deck at {_heldHeight:0.00} m");
			return null;
		}

		if (SelectedSection(out MapObject placed))
		{
			PlacementRequest request = MapEditSession.RequestFor(placed);
			request.Height = MapEditorControls.Nudge(request.Height, direction);
			if (Quantize.MetersToI16(request.Height) == placed.Y)
			{
				Say($"{NameOf(Selected)} {Selected} is at the height limit");
				return null;
			}

			return ReplaceSection(request, $"{(direction > 0 ? "raised" : "lowered")} to {request.Height:0.00} m");
		}

		NudgeSection(direction);
		return null;
	}

	// ---- the click and the drag ------------------------------------------------------------------

	/// <summary>
	/// A button with the bridge tool (§8.5), as <see cref="MapEditorControls.ClickOf"/> has it: the
	/// section being moved put down; the section under the mouse selected, or picked up when it is the
	/// one selected; the selection dropped; or the section placed. The right button puts the section
	/// being moved back, or drops the selection.
	/// </summary>
	private void PressBridge(bool right)
	{
		if (right)
		{
			if (Held >= 0)
			{
				DropHeld();
			}
			else
			{
				Select(-1);
			}

			return;
		}

		bool holding = Held >= 0;
		PlacementRequest request;
		Connector? target;
		bool aimed = holding ? AimHeld(out request, out target) : AimNew(out request, out target);
		int over = holding ? -1 : SectionOnMouse();
		switch (MapEditorControls.ClickOf(holding, over, Selected, RingPlan(target)))
		{
			case BridgeClick.PutDown:
				if (aimed)
				{
					PutDown(request, target);
				}

				break;
			case BridgeClick.Select:
				SelectPlaced(over);
				Arm(over);
				break;
			case BridgeClick.PickUp:
				PickUp(over, MouseRay);
				Arm(-1);
				break;
			case BridgeClick.Deselect:
				Select(-1);
				break;
			default:
				if (aimed)
				{
					PlaceSection(request, target);
				}

				break;
		}
	}

	/// <summary>The left button went down on a section: moved <see cref="MapEditorControls.DragPixels"/> before it is let go, it drags.</summary>
	private void Arm(int section)
	{
		_pressedAt = GetViewport().GetMousePosition();
		_pressedRay = MouseRay;
		_pressedOn = section;
		_dragging = false;
	}

	/// <summary>
	/// Each frame, with the left button held since it went down on a section: once the mouse has moved
	/// <see cref="MapEditorControls.DragPixels"/>, the selected section is picked up by the point the
	/// button took, and follows. A button let go outside the window sends no release here.
	/// </summary>
	private void TrackBridgeDrag()
	{
		if (_pressedAt is not { } pressed)
		{
			return;
		}

		if (Tool != EditorTool.Bridges || !Input.IsMouseButtonPressed(MouseButton.Left))
		{
			ReleaseBridge();
			return;
		}

		if (_dragging || GetViewport().GetMousePosition().DistanceTo(pressed) < MapEditorControls.DragPixels)
		{
			return;
		}

		if (Held < 0 && _pressedOn >= 0 && _pressedOn == Selected)
		{
			PickUp(_pressedOn, _pressedRay);
		}

		_dragging = Held >= 0;
	}

	/// <summary>The left button let go with the bridge tool: a section dragged is put down where it is.</summary>
	private void ReleaseBridge()
	{
		bool dragged = _dragging && Held >= 0;
		_pressedAt = null;
		_pressedRay = null;
		_pressedOn = -1;
		_dragging = false;
		if (dragged && AimHeld(out PlacementRequest request, out Connector? target))
		{
			PutDown(request, target);
		}
	}

	/// <summary>Section <paramref name="index"/> selected and held: by the point where <paramref name="ray"/> crosses its deck's level, or else by its own point.</summary>
	private void PickUp(int index, (Vector3 From, Vector3 Direction)? ray)
	{
		if (Selected != index)
		{
			Select(index);
		}

		MapObject placed = Editing.Document.Objects[index];
		Held = index;
		_heldHeight = placed.Position.Y;
		_heldYaw = placed.YawRadians;
		_grab = ray is { } r && BridgeRules.Crosses(r.From, r.Direction, _heldHeight, out Vector3 at)
			? new Vector2(placed.Position.X - at.X, placed.Position.Z - at.Z)
			: Vector2.Zero;
		_sectionChanges = -1;
		Say($"moving {NameOf(index)} {index}: click, or let the button go, to put it down; Esc puts it back");
		RefreshBridgePanel();
	}

	/// <summary>
	/// The section being moved put down as asked, as one step that keeps its place in the file; refused,
	/// it is still held. Put down where it was, it is put back, and no step is taken.
	/// </summary>
	private SectionCheck PutDown(in PlacementRequest request, Connector? target)
	{
		int index = Held;
		MapObject was = Editing.Document.Objects[index];
		PrefabSpec spec = PrefabSpecs.Get(was.PrefabId);
		if (Unmoved(was, request))
		{
			SectionCheck same = Editing.CheckSection(request, index, target);
			DropHeld();
			return same;
		}

		SectionCheck check = Editing.PlaceSection(request, index, out EditOutcome outcome, target);
		if (check.IsOk)
		{
			Apply(outcome);
			Select(index);
			Say($"moved {spec.Name} {index}: {MapEditorControls.SectionGhost(spec, check, check.Placement.Object.Position.Y)}");
		}
		else
		{
			Say($"{spec.Name} {index} not moved: {MapEditorControls.SectionGhost(spec, check, request.Height)}; Esc puts it back");
		}

		RefreshBridgePanel();
		return check;
	}

	/// <summary>Whether a request puts a section where it stands, as the file holds it.</summary>
	private static bool Unmoved(MapObject placed, in PlacementRequest request) =>
		Quantize.MetersToI16(request.X) == placed.X && Quantize.MetersToI16(request.Z) == placed.Z
		&& Quantize.MetersToI16(request.Height) == placed.Y && Quantize.YawToU16(request.Yaw) == placed.Yaw;

	/// <summary>Places a new section as asked, its piers and its landings, as one step, when §6.5 and §6.7 take it.</summary>
	private SectionCheck PlaceSection(in PlacementRequest request, Connector? target)
	{
		SectionCheck check = Editing.PlaceSection(request, -1, out EditOutcome outcome, target);
		PrefabSpec spec = PrefabSpecs.Get(request.PrefabId);
		if (check.IsOk)
		{
			Apply(outcome);
			MapObject placed = check.Placement.Object;
			FloatHeight = placed.Position.Y;
			Say($"placed {spec.Name} {Editing.Document.Objects.Count - 1}: {MapEditorControls.SectionGhost(spec, check, placed.Position.Y)}");
		}
		else
		{
			Say(MapEditorControls.SectionGhost(spec, check, request.Height));
		}

		RefreshBridgePanel();
		return check;
	}

	/// <summary>The selected section placed again as asked — turned or raised where it is — as one step that keeps its place in the file.</summary>
	private SectionCheck ReplaceSection(in PlacementRequest request, string what)
	{
		int index = Selected;
		PrefabSpec spec = PrefabSpecs.Get(request.PrefabId);
		SectionCheck check = Editing.PlaceSection(request, index, out EditOutcome outcome);
		if (check.IsOk)
		{
			Apply(outcome);
			Select(index);
			Say($"{spec.Name} {index} {what}: {MapEditorControls.SectionGhost(spec, check, check.Placement.Object.Position.Y)}");
		}
		else
		{
			Say($"{spec.Name} {index} not {what}: {MapEditorControls.SectionGhost(spec, check, request.Height)}");
		}

		RefreshBridgePanel();
		return check;
	}

	/// <summary>Drops the section being moved and any drag, saying nothing: the map, the tool or the selection changed under it.</summary>
	private void ForgetHeld()
	{
		Held = -1;
		_grab = Vector2.Zero;
		_pressedAt = null;
		_pressedRay = null;
		_pressedOn = -1;
		_dragging = false;
	}

	// ---- where the mouse is -------------------------------------------------------------------------

	/// <summary>A new section's request, from a ray and the point it floats at: on the free connector nearest the ray within 3 m, else floating at (x, z).</summary>
	private PlacementRequest SectionRequest(Vector3 from, Vector3 direction, float x, float z, out Connector? target)
	{
		float height = FloatHeight ?? BridgeRules.GroundUnderEnd(Editing.Document.Terrain, Section, x, z, GhostYaw);
		return BridgeRules.Snap(Editing.Document, Section, EndForEnd, from, direction, x, z, GhostYaw, height, Supports, -1, out target);
	}

	/// <summary>
	/// The section being moved's request, as a new section's: on the free connector nearest the ray —
	/// those its own leave free among them — or floating at (x, z), at the height and yaw it is held at,
	/// with its own supports.
	/// </summary>
	private PlacementRequest HeldRequest(Vector3 from, Vector3 direction, float x, float z, out Connector? target)
	{
		MapObject placed = Editing.Document.Objects[Held];
		bool supports = PrefabSpecs.Get(placed.PrefabId).ValueOf(placed, PrefabSpecs.SupportsKey) != 0;
		return BridgeRules.Snap(Editing.Document, placed.PrefabId, EndForEnd, from, direction, x, z, _heldYaw, _heldHeight, supports,
			Held, out target);
	}

	/// <summary>The request the mouse makes for a new section; false with the mouse over neither the ground nor the section's level.</summary>
	private bool AimNew(out PlacementRequest request, out Connector? target)
	{
		request = default;
		target = null;
		if (MouseRay is not { } ray || !Under(ray, FloatHeight, out Vector2 at))
		{
			return false;
		}

		request = SectionRequest(ray.From, ray.Direction, at.X, at.Y, out target);
		return true;
	}

	/// <summary>The request the mouse makes for the section being moved, held by the point it was taken by; false with none held.</summary>
	private bool AimHeld(out PlacementRequest request, out Connector? target)
	{
		request = default;
		target = null;
		if (Held < 0 || MouseRay is not { } ray || !Under(ray, _heldHeight, out Vector2 at))
		{
			return false;
		}

		at += _grab;
		request = HeldRequest(ray.From, ray.Direction, at.X, at.Y, out target);
		return true;
	}

	/// <summary>
	/// Where a section under the mouse floats, in plan: where the ray crosses its deck's level, when it
	/// does before it meets the ground — so that the ghost is under the mouse at its height — or else
	/// where it meets the ground.
	/// </summary>
	private bool Under((Vector3 From, Vector3 Direction) ray, float? height, out Vector2 at)
	{
		if (height is float level && BridgeRules.Crosses(ray.From, ray.Direction, level, out Vector3 crossing)
			&& (Cursor is not { } ground || crossing.DistanceSquaredTo(ray.From) <= ground.DistanceSquaredTo(ray.From)))
		{
			at = new Vector2(crossing.X, crossing.Z);
			return true;
		}

		at = Cursor is { } hit ? new Vector2(hit.X, hit.Z) : default;
		return Cursor != null;
	}

	/// <summary>How far, in plan at its level, the ray through the mouse passes from the connector a section would join [m]; infinite for none.</summary>
	private float RingPlan(Connector? target)
	{
		if (target is not { } ring || MouseRay is not { } ray || !BridgeRules.Crosses(ray.From, ray.Direction, ring.Point.Y, out Vector3 at))
		{
			return float.PositiveInfinity;
		}

		return new Vector2(at.X - ring.Point.X, at.Z - ring.Point.Z).Length();
	}

	/// <summary>The section a ray meets first, before <paramref name="ground"/>, where it meets the ground; −1 for none.</summary>
	private int SectionOn(Vector3 from, Vector3 direction, Vector3? ground)
	{
		int picked = BridgeRules.PickSection(Editing.Document, from, direction, PickReach, out float distance);
		return picked >= 0 && ground is { } hit && hit.DistanceTo(from) < distance ? -1 : picked;
	}

	private int SectionOnMouse() => MouseRay is { } ray ? SectionOn(ray.From, ray.Direction, Cursor) : -1;

	/// <summary>Whether the selection is a bridge section: the one placed there.</summary>
	private bool SelectedSection(out MapObject placed)
	{
		placed = null;
		if (Editing == null || Selected < 0 || Selected >= Editing.Document.Objects.Count)
		{
			return false;
		}

		placed = Editing.Document.Objects[Selected];
		return PrefabSpecs.TryGet(placed.PrefabId, out PrefabSpec spec) && spec.Kind == PrefabKind.Bridge;
	}

	/// <summary>Selects a placed section, and says what can be done with it.</summary>
	private void SelectPlaced(int index)
	{
		Select(index);
		MapObject placed = Editing.Document.Objects[index];
		Say(MapEditorControls.SectionSelected(PrefabSpecs.Get(placed.PrefabId), index, placed));
	}

	private string NameOf(int index) => PrefabSpecs.Get(Editing.Document.Objects[index].PrefabId).Name;

	// ---- the ghost and the rings, drawn ----------------------------------------------------------------

	private void BuildBridgeLines()
	{
		_bridgeMesh = new ImmediateMesh();
		_bridgeLines = new MeshInstance3D
		{
			Name = "Connectors",
			Mesh = _bridgeMesh,
			MaterialOverride = new StandardMaterial3D
			{
				ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
				VertexColorUseAsAlbedo = true,
				NoDepthTest = true,
			},
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		AddChild(_bridgeLines);
	}

	/// <summary>
	/// The free connectors as rings, the one a click would join lit; and the ghost of what a click would
	/// place or put down — its deck, rails and piers — green, or red with §6.5's answer, asked again only
	/// when the request or the map changes. With the mouse over a section a click would select, no
	/// ghost: the panel says so.
	/// </summary>
	private void UpdateSectionGhost()
	{
		_bridgeMesh.ClearSurfaces();
		if (Tool != EditorTool.Bridges || Editing == null)
		{
			SectionCheck = null;
			SectionUnderMouse = -1;
			return;
		}

		bool holding = Held >= 0;
		List<Connector> free = BridgeRules.Free(Editing.Document, Held);
		SectionUnderMouse = holding ? -1 : SectionOnMouse();
		PlacementRequest request;
		Connector? target;
		bool aimed = holding ? AimHeld(out request, out target) : AimNew(out request, out target);
		BridgeClick click = MapEditorControls.ClickOf(holding, SectionUnderMouse, Selected, RingPlan(target));
		bool shown = aimed && click is BridgeClick.Place or BridgeClick.PutDown;
		DrawConnectorRings(_bridgeMesh, free, shown ? target : null);
		if (!shown)
		{
			_ghost.Visible = false;
			SectionCheck = null;
			SayWithoutGhost(click);
			return;
		}

		string asked = $"{request.PrefabId} {request.X} {request.Z} {request.Yaw} {request.Height} {request.Parameters?.Length ?? 0} {Held}"
			+ $" {target?.Point}";
		bool again = asked != _sectionAsked || _sectionChanges != Editing.Changes || SectionCheck == null;
		if (again)
		{
			_sectionAsked = asked;
			_sectionChanges = Editing.Changes;
			SectionCheck = Editing.CheckSection(request, Held, target);
		}

		MapObject placed = SectionCheck.Placement?.Object;
		if (placed == null)
		{
			_ghost.Visible = false;
			return;
		}

		if (again || _ghostShown != ushort.MaxValue)
		{
			DrawSectionBoxes(_ghost, placed, SectionCheck.IsOk ? _ghostOk : _ghostRefused);
		}

		// The prefab tool draws its own boxes again when it is next used.
		_ghostShown = ushort.MaxValue;
		_ghost.Transform = new Transform3D(new Basis(Vector3.Up, placed.YawRadians), placed.Position);
		_ghost.Visible = true;
		PrefabSpec spec = PrefabSpecs.Get(placed.PrefabId);
		_sectionLabel.Text = holding
			? MapEditorControls.HeldGhost(spec, Held, SectionCheck, placed.Position.Y)
			: MapEditorControls.SectionGhost(spec, SectionCheck, placed.Position.Y);
		_sectionLabel.Modulate = SectionCheck.IsOk ? Colors.White : new Color(1f, 0.55f, 0.5f);
	}

	/// <summary>The panel's line with no ghost shown: the section being moved, the section a click would select, or the one selected.</summary>
	private void SayWithoutGhost(BridgeClick click)
	{
		if (Held >= 0)
		{
			_sectionLabel.Text = MapEditorControls.HeldGhost(PrefabSpecs.Get(Editing.Document.Objects[Held].PrefabId), Held, null, _heldHeight);
		}
		else if (click == BridgeClick.Select)
		{
			MapObject over = Editing.Document.Objects[SectionUnderMouse];
			_sectionLabel.Text = MapEditorControls.SectionToSelect(PrefabSpecs.Get(over.PrefabId), SectionUnderMouse);
		}
		else if (SelectedSection(out MapObject placed))
		{
			_sectionLabel.Text = MapEditorControls.SectionSelected(PrefabSpecs.Get(placed.PrefabId), Selected, placed);
		}
		else
		{
			return;
		}

		_sectionLabel.Modulate = Colors.White;
	}

	/// <summary>A section's boxes — its deck, rails and piers, as it is stored — as meshes under <paramref name="parent"/>, in the section's own frame.</summary>
	private static void DrawSectionBoxes(Node3D parent, MapObject placed, Material look)
	{
		foreach (Node child in parent.GetChildren())
		{
			parent.RemoveChild(child);
			child.QueueFree();
		}

		var pose = new StructurePose(placed.Position, placed.YawRadians);
		foreach (PlacedBox box in PrefabSpecs.BoxesOf(placed))
		{
			Vector3 centre = pose.ToLocal(new Vector3(box.Plan.Center.X, (box.Bottom + box.Top) * 0.5f, box.Plan.Center.Z));
			parent.AddChild(new MeshInstance3D
			{
				Position = centre,
				Mesh = new BoxMesh { Size = new Vector3(box.Plan.HalfWidth * 2f, box.Top - box.Bottom, box.Plan.HalfDepth * 2f) },
				MaterialOverride = look,
				CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			});
		}
	}
}
