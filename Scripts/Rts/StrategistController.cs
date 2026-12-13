using System;
using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// The strategist's half of the game: a camera over the map, a box select and five
/// orders (docs/IMPLEMENTATION_PLAN.md §M3).
///
/// Entirely client-side and entirely presentation. Nothing here simulates
/// anything — it turns clicks into the two requests the server accepts, an order
/// and a build, and shows the marker immediately because 100–250 ms of command
/// latency is what an RTS feels like and there is nothing to predict
/// (docs/IMPLEMENTATION_PLAN.md §2, docs/NETCODE.md §6.3).
///
/// It lives on the render frame, like the viewmodel and the pause menu, and for
/// the same reason: the simulation may not read <c>Input</c> or <c>_Process</c>
/// (docs/IMPLEMENTATION_PLAN.md §3), and a camera is not the simulation.
/// </summary>
public partial class StrategistController : Node3D
{
	/// <summary>Metres above the ground the camera is kept between, however it is flown there.</summary>
	private const float MinHeight = 4f;
	private const float MaxHeight = 120f;

	/// <summary>Metres the wheel moves the camera along its view, per notch.</summary>
	private const float ZoomStep = 8f;

	/// <summary>How far back along its view the camera starts from the map's anchor.</summary>
	private const float StartDistance = 55f;

	/// <summary>
	/// Metres per second at <see cref="ReferenceHeight"/>. Panning and lifting scale
	/// with height, or the high view crawls.
	/// </summary>
	private const float PanSpeed = 22f;

	private const float LiftSpeed = 12f;

	/// <summary>
	/// The height the speeds are tuned at: where the old orbit rig's closest zoom
	/// put the camera, so a pan covers the same ground per second it always did.
	/// </summary>
	private const float ReferenceHeight = 12f;

	private const float RotateSpeed = 2.2f;

	/// <summary>Radians per pixel while the right button is dragged. The demo camera's, near enough.</summary>
	private const float LookSensitivity = 0.003f;

	/// <summary>
	/// How far below the horizon the view may be tipped: from nearly level to
	/// straight down, which is where a click on the map puts it. Never above it — a
	/// strategist looking at the sky has no map to click on.
	/// </summary>
	private static readonly float MinPitch = Mathf.DegToRad(5f);
	private static readonly float MaxPitch = Mathf.DegToRad(90f);

	/// <summary>Pixels from the window edge that start an edge scroll.</summary>
	private const float EdgeScrollMargin = 12f;

	/// <summary>Pixels of mouse travel below which a press-and-release is a click, not a drag.</summary>
	private const float ClickThresholdPixels = 6f;

	/// <summary>Pixels from the cursor a unit or player may be and still count as under it.</summary>
	private const float PickRadiusPixels = 36f;

	/// <summary>How far the ground cursor ray is willing to travel.</summary>
	private const float CursorRayLength = 4000f;

	/// <summary>
	/// Colliders that bound a map and are not part of it: a cursor ray passes through them
	/// (<see cref="CursorHit"/>). Bodies, units, vehicles and rounds still stop at them.
	/// </summary>
	public const string MapBoundsGroup = "map_bounds";

	/// <summary>Bounds a cursor ray may pass through before it gives up: a body each, and a ray leaves a field through at most two walls.</summary>
	private const int MaxBoundsPassed = 4;

	/// <summary>
	/// A vehicle's pick radius over its size on screen: a little more than the body, so
	/// a click on the edge of a truck is a click on the truck and not on the rifleman
	/// beside it (docs/VEHICLES.md §7).
	/// </summary>
	private const float VehiclePickScale = 1.25f;

	/// <summary>Milliseconds a notice — a vehicle that was full — is shown at the top of the screen.</summary>
	private const ulong NoticeMilliseconds = 1500;

	/// <summary>What the HUD's notice line says, until <see cref="_noticeUntilMs"/>.</summary>
	private string _notice;
	private ulong _noticeUntilMs;

	private readonly List<Unit> _selected = new();

	/// <summary>
	/// The squads the selection is exactly, a bit per squad 0–7: made with Shift+n, the bar or
	/// Ctrl+n, and not changed since but for the dead and riders dropping out of it
	/// (docs/SQUADS.md §7). An order to it is a squad command; 0 for any other selection,
	/// whose orders are direct and detach the squad members they reach (SQ-D5).
	/// </summary>
	private byte _selectedSquads;

	/// <summary>
	/// The Take (Y) or Assault (N) armed for the next right-click (docs/SQUADS.md §7); None for
	/// none. Armed beside no order: the right-click that sends it is not a move.
	/// </summary>
	private SquadCommandKind _armedCommand;

	/// <summary>Where a Shift+right-click put the armed command's staging point (SQ-D7), if one did.</summary>
	private Vector3 _chosenStaging;
	private bool _hasChosenStaging;

	// The squad keys (docs/SQUADS.md §7, SQ-D8), by squad 0–7, each read with an exact match so
	// that Ctrl+Shift+1 is not also Ctrl+1, Shift+1 or the 1 that queues a rifleman. Named here
	// one by one, as every rts_* action is (Tests/StrategistCardTests.cs).
	private static readonly string[] SquadSetActions =
	{
		"rts_squad_set_1", "rts_squad_set_2", "rts_squad_set_3", "rts_squad_set_4",
		"rts_squad_set_5", "rts_squad_set_6", "rts_squad_set_7", "rts_squad_set_8",
	};

	private static readonly string[] SquadAddActions =
	{
		"rts_squad_add_1", "rts_squad_add_2", "rts_squad_add_3", "rts_squad_add_4",
		"rts_squad_add_5", "rts_squad_add_6", "rts_squad_add_7", "rts_squad_add_8",
	};

	private static readonly string[] SquadSelectActions =
	{
		"rts_squad_select_1", "rts_squad_select_2", "rts_squad_select_3", "rts_squad_select_4",
		"rts_squad_select_5", "rts_squad_select_6", "rts_squad_select_7", "rts_squad_select_8",
	};

	private enum SquadKey
	{
		Set,
		Add,
		Select,
	}

	/// <summary>The squad last selected by key or by the bar, and when, for the double press that centres on it.</summary>
	private int _lastSquadPress = -1;
	private double _lastSquadPressAt;

	/// <summary>
	/// Ctrl is both the camera's lower (crouch) and the squad keys' modifier. The height the
	/// camera had when Ctrl went down, which a Ctrl+digit chord puts back, and whether the Ctrl
	/// still held is a chord's, which the lift ignores until it is released (docs/SQUADS.md §7).
	/// </summary>
	private float _heightAtCrouch;
	private bool _crouchIsChord;

	/// <summary>Rebuilt every simulation tick and handed to the overlay to draw.</summary>
	private readonly List<SelectionOverlay.Contact> _contacts = new();

	private Camera3D _camera;
	private StrategistHud _hud;

	/// <summary>
	/// Where the camera is. It flies: WASD across the map, Space and Ctrl up and
	/// down, and the right button held turns it where it stands.
	/// </summary>
	private Vector3 _position;

	/// <summary>What <see cref="MinHeight"/> and <see cref="MaxHeight"/> are measured from: the anchor's height.</summary>
	private float _groundY;

	private float _yaw;

	/// <summary>Radians below the horizon. Larger looks further down.</summary>
	private float _pitch = Mathf.DegToRad(55f);

	private Vector2 _dragFrom;
	private bool _dragging;

	/// <summary>The right button is down: an order if it comes back up where it went down, a turn if it is dragged.</summary>
	private bool _rightHeld;

	/// <summary>The right button has been dragged far enough to be turning the view rather than giving an order.</summary>
	private bool _turning;

	/// <summary>The left button went down on the map and has not come up: the camera follows the pointer across it.</summary>
	private bool _mapHeld;

	/// <summary>Scratch for the corners of the ground the camera sees, handed to the map every frame.</summary>
	private readonly Vector2[] _viewCorners = new Vector2[4];

	/// <summary>Where the right button went down. The pointer is put back here when a turn ends.</summary>
	private Vector2 _rightFrom;

	/// <summary>
	/// The barracks the strategist clicked on, or -1. While one is selected the HUD
	/// shows what it can train, and the build keys and the rally point mean it.
	/// </summary>
	private int _selectedBarracks = -1;

	/// <summary>
	/// The slot of the sniper tower or pillbox the strategist clicked on, or -1
	/// (docs/NETCODE.md §10.8). While one is selected the card is its queue, the card's
	/// buttons and Backspace mean it, and a right-click with no units sets its rally point.
	/// </summary>
	private int _selectedStructure = -1;

	/// <summary>What the next right-click means. Reset to Move after each order is given.</summary>
	private OrderKind _pendingOrder = OrderKind.Move;

	/// <summary>No structure armed: the next right-click is an order.</summary>
	private const byte NotPlacing = byte.MaxValue;

	/// <summary>
	/// The structure the next right-click puts up, or <see cref="NotPlacing"/>
	/// (docs/NETCODE.md §10.5). Armed by 5/6/7 the way X/C/B arm an order, and spent
	/// by one placement for the same reason: a key that stayed armed would turn the
	/// next move order into a pillbox.
	/// </summary>
	private byte _placing = NotPlacing;

	/// <summary>Scratch for the client's own guess at whether a site is clear. Rebuilt per frame while placing.</summary>
	private readonly Footprint[] _footprints = new Footprint[SimConfig.MaxStructures];
	private readonly Vector3[] _doors = new Vector3[SimConfig.MaxBarracks];

	public override void _Ready()
	{
		// The camera stops when the pause menu is up, unlike the netcode: this is the
		// player's view, and a view that keeps panning behind a menu is a view that
		// has moved when they come back.
		ProcessMode = ProcessModeEnum.Pausable;

		BuildRig();

		_hud = new StrategistHud { Name = "StrategistHud" };
		AddChild(_hud);
		_hud.Overlay.Attach(_camera);
		_hud.BuildPressed += CardBuild;
		_hud.PlacePressed += ArmPlacement;
		_hud.OrderPressed += CardOrder;
		_hud.SquadCommandPressed += ArmCommand;
		_hud.CancelPressed += CancelUnit;
		_hud.UnloadPressed += UnloadSelected;
		_hud.TacticsPressed += ToggleTactics;
		_hud.TacticsDefaultPressed += ToggleTacticsDefault;

		// Standing production (docs/SQUADS.md §4.4): the card's rule rows and the production line.
		_hud.ProductionRequested += (site, kind, seconds, squad) =>
			UnitManager.Instance?.RequestProduction(site, kind, seconds, squad);
		_hud.ProductionPauseRequested += paused => UnitManager.Instance?.RequestProductionPaused(paused);
		_hud.ProductionReserveRequested += points => UnitManager.Instance?.RequestProductionReserve(points);

		// The squad bar (docs/SQUADS.md §7): a click selects, Shift+click adds, a double click centres.
		_hud.SquadPressed += PressSquad;
		_hud.Minimap.MapEvent += OnMapEvent;
		_hud.Minimap.Track(_selected);
		_hud.Minimap.Survey(_groundY, Gdpyr.Level.LevelRoot.FieldHalfMeters);

		// A strategist needs a pointer. The first-person rig takes the mouse back when
		// this node goes away (fps_controller.EnterFirstPerson).
		Input.MouseMode = Input.MouseModeEnum.Visible;
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;

		ReleasePointer();
		Pan(dt);
		Rotate(dt);
		KeepOverTheGround();

		_camera.GlobalTransform = new Transform3D(Look, _position);

		if (_dragging)
		{
			_hud.Overlay.SetDrag(true, _dragFrom, GetViewport().GetMousePosition());
		}

		UpdateGhost();
		UpdateMapView();
	}

	/// <summary>Called once per simulation tick by the combat manager, which owns this node.</summary>
	public void Refresh(uint tick)
	{
		PruneSelection();

		if (_selectedBarracks >= 0 && UnitManager.Instance?.BarracksAt(_selectedBarracks) == null)
		{
			SelectBarracks(-1);
		}

		Team side = CombatManager.Instance?.Local?.Team ?? Team.Strategist;
		if (_selectedStructure >= 0 && !IsTrainer(UnitManager.Instance?.StructureAt(_selectedStructure), side))
		{
			// Knocked down, or the slot is somebody else's now.
			SelectStructure(-1);
		}

		if (CombatManager.Instance is { } combat)
		{
			RefreshContacts(combat, tick);
			_hud.Refresh(combat.Match, UnitManager.Instance, tick, Summarize(), _pendingOrder, _placing,
				combat.Economy, BuildTarget, _selectedBarracks >= 0, SelectedStructure);
		}
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton button)
		{
			HandleMouse(button);
			return;
		}

		if (@event.IsActionPressed("rts_map_zoom")) { ZoomMapAtCursor(); }
		else if (@event.IsActionPressed("rts_order_attack")) { Arm(OrderKind.Attack); }
		else if (@event.IsActionPressed("rts_order_patrol")) { Arm(OrderKind.Patrol); }
		else if (@event.IsActionPressed("rts_order_defend")) { Arm(OrderKind.Defend); }
		else if (@event.IsActionPressed("rts_order_stop")) { Stop(); }
		// Y and N match exactly: a Take or an Assault is armed by the bare key alone.
		else if (@event.IsActionPressed("rts_squad_take", exactMatch: true)) { ArmCommand(SquadCommandKind.Take); }
		else if (@event.IsActionPressed("rts_squad_assault", exactMatch: true)) { ArmCommand(SquadCommandKind.Assault); }
		else if (@event.IsActionPressed("rts_select_all")) { SelectAll(); }
		else if (IsSquadKey(@event, out int squad, out SquadKey key)) { SquadKeyPressed(squad, key); }
		// The digits 1–8 match exactly, as the debug HUD's and the console's keys do: a
		// chord on them is a squad key (docs/SQUADS.md §7), and an inexact match would
		// queue a unit or arm a placement under Ctrl or Shift as well.
		else if (@event.IsActionPressed("rts_build_infantry", exactMatch: true)) { QueueUnit(UnitCatalog.Infantry); }
		else if (@event.IsActionPressed("rts_build_technical", exactMatch: true)) { QueueUnit(UnitCatalog.Technical); }
		else if (@event.IsActionPressed("rts_build_tank", exactMatch: true)) { QueueUnit(UnitCatalog.Tank); }
		else if (@event.IsActionPressed("rts_build_builder", exactMatch: true)) { QueueUnit(UnitCatalog.Builder); }
		else if (@event.IsActionPressed("rts_build_supply", exactMatch: true)) { QueueUnit(UnitCatalog.SupplyTruck); }
		else if (@event.IsActionPressed("rts_build_dropship")) { QueueUnit(UnitCatalog.Dropship); }
		else if (@event.IsActionPressed("rts_build_sniper")) { Train(UnitCatalog.Sniper); }
		else if (@event.IsActionPressed("rts_build_gunner")) { Train(UnitCatalog.HeavyGunner); }
		else if (@event.IsActionPressed("rts_build_scout_drone")) { Train(UnitCatalog.ScoutDrone); }
		else if (@event.IsActionPressed("rts_build_operative")) { Train(UnitCatalog.Operative); }
		else if (@event.IsActionPressed("rts_place_outpost")) { ArmPlacement(StructureKinds.Outpost); }
		else if (@event.IsActionPressed("rts_order_strike")) { ArmStrike(); }
		else if (@event.IsActionPressed("rts_place_pillbox", exactMatch: true)) { ArmPlacement(StructureKinds.Pillbox); }
		else if (@event.IsActionPressed("rts_place_sandbags", exactMatch: true)) { ArmPlacement(StructureKinds.SandbagWall); }
		else if (@event.IsActionPressed("rts_place_tower", exactMatch: true)) { ArmPlacement(StructureKinds.SniperTower); }
		else if (@event.IsActionPressed("rts_cancel_build")) { CancelUnit(); }
		else if (@event.IsActionPressed("rts_unload")) { UnloadSelected(); }
		else if (@event.IsActionPressed("rts_toggle_tactics")) { ToggleTactics(); }
		else if (@event.IsActionPressed("rts_toggle_keys")) { _hud.ToggleKeys(); }
		else
		{
			return;
		}

		GetViewport().SetInputAsHandled();
	}

	/// <summary>
	/// Mouse motion while the right button is held, which turns the view once it has
	/// travelled far enough not to be a click.
	///
	/// Read here rather than in <c>_UnhandledInput</c> so the HUD cannot swallow a
	/// turn that starts over it, and consumed, so the hidden character's look angles
	/// do not follow the camera round (<see cref="LocalInputSampler"/> reads what
	/// is left).
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (!_rightHeld || @event is not InputEventMouseMotion motion)
		{
			return;
		}

		if (!_turning)
		{
			if (motion.Position.DistanceTo(_rightFrom) < ClickThresholdPixels)
			{
				return;
			}

			BeginTurn();
		}

		_yaw -= motion.Relative.X * LookSensitivity;
		_pitch = Mathf.Clamp(_pitch + (motion.Relative.Y * LookSensitivity), MinPitch, MaxPitch);
		GetViewport().SetInputAsHandled();
	}

	// ---- the map (Scripts/Ui/Minimap.cs) --------------------------------------

	/// <summary>
	/// A mouse event on the map, in map pixels. The left button, clicked or dragged, puts the
	/// camera over that point looking straight down; the zoom input and the wheel zoom the map,
	/// not the camera, about the point under the pointer. Anything else on the map — the right
	/// button among them — does nothing: the map has stopped it from reaching the world.
	/// </summary>
	private void OnMapEvent(InputEvent @event)
	{
		Minimap map = _hud.Minimap;

		if (@event is InputEventMouseMotion motion)
		{
			if (_mapHeld)
			{
				LookDownAt(map.WorldAt(motion.Position));
			}

			return;
		}

		if (@event is not InputEventMouseButton button)
		{
			return;
		}

		if (button.IsAction("rts_select"))
		{
			_mapHeld = button.Pressed;
			if (button.Pressed)
			{
				LookDownAt(map.WorldAt(button.Position));
			}

			return;
		}

		if (!button.Pressed)
		{
			return;
		}

		if (button.IsAction("rts_map_zoom")) { map.View.CycleZoom(button.Position, map.MapSize); }
		else if (button.IsAction("rts_zoom_in")) { map.View.ZoomBy(1, button.Position, map.MapSize); }
		else if (button.IsAction("rts_zoom_out")) { map.View.ZoomBy(-1, button.Position, map.MapSize); }
	}

	/// <summary>
	/// The zoom input when it is not on the mouse, so the map never saw it: it zooms the map
	/// if the pointer is over the map, and does nothing anywhere else.
	/// </summary>
	private void ZoomMapAtCursor()
	{
		Minimap map = _hud.Minimap;
		Vector2 at = GetViewport().GetMousePosition() - map.GlobalPosition;
		if (new Rect2(Vector2.Zero, map.MapSize).HasPoint(at))
		{
			map.View.CycleZoom(at, map.MapSize);
		}
	}

	/// <summary>
	/// The camera to straight over <paramref name="point"/>, <c>(x, z)</c>, looking straight
	/// down, at the height it was. Its yaw is kept: the top of the screen stays whichever way
	/// the strategist had turned it.
	/// </summary>
	private void LookDownAt(Vector2 point)
	{
		_position.X = point.X;
		_position.Z = point.Y;
		_pitch = MaxPitch;
		KeepOverTheGround();
		_camera.GlobalTransform = new Transform3D(Look, _position);
	}

	/// <summary>
	/// Hands the map the ground the camera sees — where the rays through the screen's corners
	/// meet the anchor's plane, or the field's width out along them where they never do — and
	/// the point at its middle, which the map keeps in view when zoomed in. Not while the
	/// left button is held on the map: the map stays put under a drag across it.
	/// </summary>
	private void UpdateMapView()
	{
		if (_mapHeld && (Gdpyr.Core.InputFocus.TextEntry || !Input.IsActionPressed("rts_select")))
		{
			// The release went somewhere else: the console, or another window.
			_mapHeld = false;
		}

		Minimap map = _hud.Minimap;
		Vector2 screen = GetViewport().GetVisibleRect().Size;
		float reach = 2f * map.View.FieldHalf;

		_viewCorners[0] = GroundAt(Vector2.Zero, reach);
		_viewCorners[1] = GroundAt(new Vector2(screen.X, 0f), reach);
		_viewCorners[2] = GroundAt(screen, reach);
		_viewCorners[3] = GroundAt(new Vector2(0f, screen.Y), reach);
		map.SetView(_viewCorners, GroundAt(screen * 0.5f, reach), follow: !_mapHeld);
	}

	private Vector2 GroundAt(Vector2 screen, float reach) =>
		MinimapView.GroundPoint(_camera.ProjectRayOrigin(screen), _camera.ProjectRayNormal(screen), _groundY, reach);

	// ---- contacts (docs/IMPLEMENTATION_PLAN.md §M4) -------------------------

	/// <summary>
	/// What the strategist knows about the enemy (docs/IMPLEMENTATION_PLAN.md §M4).
	///
	/// Two sources for one list, because the fog reaches a client and the authority
	/// by different routes. A client is simply not sent the records, so its evidence
	/// is a record that has stopped arriving and its last known position is where
	/// the body froze. A listen host has the true state in hand and has to be told
	/// what to pretend not to know, so it reads the same
	/// <see cref="VisibilityService"/> the filter is built from
	/// (docs/NETCODE.md §6.2).
	/// </summary>
	private void RefreshContacts(CombatManager combat, uint tick)
	{
		_contacts.Clear();

		Team team = combat.Local?.Team ?? Team.Strategist;

		for (int i = 0; i < combat.PlayerCount; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);

			// A player the strategist last saw die is not a contact: their client was
			// told the health byte before it lost them, so the corpse is knowledge and
			// not a guess.
			if (player?.Character == null || player.Team == team || !player.IsAlive)
			{
				continue;
			}

			if (!TryContact(combat, player, tick, out Vector3 position, out float age))
			{
				continue;
			}

			float fade = Fog.GhostAlpha(age);
			if (fade <= 0f)
			{
				continue;
			}

			_contacts.Add(new SelectionOverlay.Contact(position, fade, !Fog.IsLost(age)));
		}

		_hud.Overlay.SetContacts(_contacts);
	}

	/// <summary>
	/// Where this player was last seen and how long ago, from whichever of the two
	/// routes this process has. False when it has never been seen at all.
	/// </summary>
	private static bool TryContact(CombatManager combat, PlayerCombat player, uint tick, out Vector3 position,
		out float ageTicks)
	{
		if (NetworkManager.Instance is { IsClient: true })
		{
			// The records stopped: the body is frozen where the last one put it.
			position = player.Character.SimPosition;
			ageTicks = PlayerManager.Instance?.SnapshotAgeTicks(player.PeerId) ?? float.MaxValue;
			return ageTicks < float.MaxValue;
		}

		position = Vector3.Zero;
		ageTicks = float.MaxValue;
		return combat.Visibility != null && combat.Visibility.TryContact(player.PeerId, tick, out position,
			out ageTicks);
	}

	// ---- camera ------------------------------------------------------------

	private void BuildRig()
	{
		_camera = new Camera3D { Name = "StrategistCamera", Far = 2000f };
		AddChild(_camera);
		_camera.Current = true;

		// Starts looking down at the map's anchor if it has one, and at the origin
		// otherwise, from where the old orbit rig put it.
		Vector3 focus = Vector3.Zero;
		foreach (Node node in GetTree().GetNodesInGroup("strategist_anchor"))
		{
			if (node is Node3D anchor)
			{
				focus = anchor.GlobalPosition;
				break;
			}
		}

		_groundY = focus.Y;
		_position = focus - (Look * Vector3.Forward * StartDistance);
		_camera.GlobalTransform = new Transform3D(Look, _position);
	}

	/// <summary>The camera's orientation: turned by the yaw, then tipped down by the pitch.</summary>
	private Basis Look => Basis.FromEuler(new Vector3(-_pitch, _yaw, 0f));

	private float Height => _position.Y - _groundY;

	private void Pan(float dt)
	{
		if (Gdpyr.Core.InputFocus.TextEntry)
		{
			// Typing a demo's name into the console must not pan the map
			// (Scripts/Core/InputFocus.cs).
			return;
		}

		Vector2 axes = Input.GetVector("move_left", "move_right", "move_forward", "move_backward");
		axes += EdgeScroll();

		// Space and Ctrl, as on the demo camera (Scripts/Ui/DemoCamera.cs). A
		// strategist's character is never alive, so the jump and crouch it is also
		// sent do nothing.
		// Ctrl held for a squad key does not lower it (docs/SQUADS.md §7): the height it had
		// when Ctrl went down is kept for SquadKeyPressed to put back, and once a chord has
		// used Ctrl it is not the camera's again until it is released.
		bool crouch = Input.IsActionPressed("crouch");
		if (Input.IsActionJustPressed("crouch"))
		{
			_heightAtCrouch = _position.Y;
		}

		if (!crouch)
		{
			_crouchIsChord = false;
		}

		float lift = (Input.IsActionPressed("jump") ? 1f : 0f) - (crouch && !_crouchIsChord ? 1f : 0f);

		if (axes == Vector2.Zero && lift == 0f)
		{
			return;
		}

		// Panning is relative to where the camera is pointed, not to the world: a
		// rotated view whose WASD still walks north is unusable. It stays level
		// whatever the pitch, and its height is Space and Ctrl's to change, over the
		// ground under it however the ground rises (KeepOverTheGround).
		float scale = Mathf.Max(Height, MinHeight) / ReferenceHeight * dt;
		Vector3 forward = new Vector3(-Mathf.Sin(_yaw), 0f, -Mathf.Cos(_yaw));
		Vector3 right = new Vector3(Mathf.Cos(_yaw), 0f, -Mathf.Sin(_yaw));

		_position += ((right * axes.X) + (forward * -axes.Y)) * PanSpeed * scale;
		_position.Y = Mathf.Clamp(_position.Y + (lift * LiftSpeed * scale), _groundY + MinHeight,
			_groundY + MaxHeight);
	}

	/// <summary>
	/// Holds the camera <see cref="MinHeight"/> over the ground under it, wherever the
	/// anchor's height leaves it (docs/LEVEL_EDITOR.md §7.4): the limits are measured from
	/// the anchor, and on a data map a hill can be higher than the anchor by more than that.
	/// </summary>
	private void KeepOverTheGround()
	{
		PhysicsDirectSpaceState3D space = GetWorld3D()?.DirectSpaceState;
		if (space == null)
		{
			return;
		}

		var down = PhysicsRayQueryParameters3D.Create(_position + (Vector3.Up * MaxHeight),
			_position - (Vector3.Up * MaxHeight), CollisionLayers.World);
		Godot.Collections.Dictionary hit = space.IntersectRay(down);
		if (hit.Count > 0)
		{
			_position.Y = Mathf.Max(_position.Y, hit["position"].AsVector3().Y + MinHeight);
		}
	}

	/// <summary>
	/// The wheel: moves the camera along its view, and stops at the height limits
	/// rather than sliding along them, so a notch never moves the picture sideways.
	/// </summary>
	private void Zoom(float metres)
	{
		Vector3 forward = Look * Vector3.Forward;

		// Never zero: the view is at least MinPitch below the horizon.
		float height = Height;
		float climb = Mathf.Clamp(height + (forward.Y * metres), MinHeight, MaxHeight) - height;
		_position += forward * (climb / forward.Y);
	}

	/// <summary>Screen edges as a second pan axis. Ignored while dragging out a selection box or turning.</summary>
	private Vector2 EdgeScroll()
	{
		if (_dragging || _turning)
		{
			return Vector2.Zero;
		}

		Vector2 size = GetViewport().GetVisibleRect().Size;
		Vector2 mouse = GetViewport().GetMousePosition();

		if (mouse.X < 0f || mouse.Y < 0f || mouse.X > size.X || mouse.Y > size.Y)
		{
			return Vector2.Zero;
		}

		var scroll = Vector2.Zero;
		if (mouse.X <= EdgeScrollMargin) { scroll.X -= 1f; }
		if (mouse.X >= size.X - EdgeScrollMargin) { scroll.X += 1f; }

		// Screen Y grows downwards and the pan axis is forward-positive-up, so the
		// top edge is -Y here exactly as `move_forward` is.
		if (mouse.Y <= EdgeScrollMargin) { scroll.Y -= 1f; }
		if (mouse.Y >= size.Y - EdgeScrollMargin) { scroll.Y += 1f; }

		return scroll;
	}

	private void Rotate(float dt)
	{
		if (Gdpyr.Core.InputFocus.TextEntry)
		{
			return;
		}

		if (Input.IsActionPressed("rts_rotate_left")) { _yaw += RotateSpeed * dt; }
		if (Input.IsActionPressed("rts_rotate_right")) { _yaw -= RotateSpeed * dt; }
	}

	/// <summary>
	/// The right button has been dragged: from here until it comes up it turns the
	/// view, and the pointer is captured so the turn is not stopped by the edge of
	/// the window.
	/// </summary>
	private void BeginTurn()
	{
		_turning = true;
		Input.MouseMode = Input.MouseModeEnum.Captured;
	}

	/// <summary>Lets go of the right button, and puts the pointer back where it went down if it was turning.</summary>
	private void EndTurn()
	{
		_rightHeld = false;
		if (!_turning)
		{
			return;
		}

		_turning = false;
		Input.MouseMode = Input.MouseModeEnum.Visible;
		GetViewport().WarpMouse(_rightFrom);
	}

	/// <summary>
	/// Keeps the pointer this view's. A turn whose release never arrived — the pause
	/// menu or the console took it, or the window lost focus — is ended here. And
	/// the pointer is freed whenever this is not turning, because the pause menu
	/// hands it back captured, which is right for the first-person rig and wrong for
	/// a map.
	/// </summary>
	private void ReleasePointer()
	{
		if (_rightHeld && (Gdpyr.Core.InputFocus.TextEntry || !Input.IsActionPressed("rts_command")))
		{
			EndTurn();
		}

		if (!_turning && Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			Input.MouseMode = Input.MouseModeEnum.Visible;
		}
	}

	/// <summary>
	/// Where the pointer is for picking and placing. While the view turns the
	/// pointer is captured and its position means nothing, so it is where the
	/// button went down — which is where it will be put back.
	/// </summary>
	private Vector2 Cursor => _turning ? _rightFrom : GetViewport().GetMousePosition();

	// ---- mouse -------------------------------------------------------------

	private void HandleMouse(InputEventMouseButton button)
	{
		if (button.IsAction("rts_zoom_in") && button.Pressed)
		{
			Zoom(ZoomStep);
			GetViewport().SetInputAsHandled();
			return;
		}

		if (button.IsAction("rts_zoom_out") && button.Pressed)
		{
			Zoom(-ZoomStep);
			GetViewport().SetInputAsHandled();
			return;
		}

		if (button.IsAction("rts_select"))
		{
			if (button.Pressed)
			{
				_dragFrom = button.Position;
				_dragging = true;
			}
			else if (_dragging)
			{
				_dragging = false;
				_hud.Overlay.SetDrag(false, Vector2.Zero, Vector2.Zero);
				FinishSelection(_dragFrom, button.Position);
			}

			GetViewport().SetInputAsHandled();
			return;
		}

		// The right button is both the order and the turn, told apart the way a click
		// is told from a box select: by whether it moved. So the order goes on the
		// release, not the press, or every turn would start by moving the selection.
		if (button.IsAction("rts_command"))
		{
			if (button.Pressed)
			{
				_rightHeld = true;
				_rightFrom = button.Position;
			}
			else if (_rightHeld)
			{
				bool clicked = !_turning;
				EndTurn();
				if (clicked)
				{
					CommandAtCursor(button.ShiftPressed);
				}
			}

			GetViewport().SetInputAsHandled();
		}
	}

	private void FinishSelection(Vector2 from, Vector2 to)
	{
		_selected.Clear();
		_selectedSquads = 0;
		int barracks = -1;
		int structure = -1;

		UnitManager units = UnitManager.Instance;
		Team team = CombatManager.Instance?.Local?.Team ?? Team.Strategist;

		if (units != null)
		{
			if (from.DistanceTo(to) < ClickThresholdPixels)
			{
				// A vehicle by its size on screen first, so selecting a truck again lands
				// on the truck and not on a rifleman who just got out of it.
				Unit single = PickVehicle(to, team, out _) ?? PickUnit(to, team);
				if (single != null)
				{
					_selected.Add(single);
				}
				else
				{
					// Units first, because they stand in front of the door; the building
					// behind them is what a click that finds none of them meant — a
					// barracks, or a structure that trains something.
					barracks = PickBarracks(to, team);
					structure = barracks < 0 ? PickTrainer(to, team) : -1;
				}
			}
			else
			{
				Rect2 rect = new Rect2(from, to - from).Abs();
				for (int i = 0; i < units.SlotCount; i++)
				{
					Unit unit = units.UnitAt(i);
					if (IsSelectable(unit, team) && TryScreen(unit.GlobalPosition, out Vector2 screen)
						&& rect.HasPoint(screen))
					{
						_selected.Add(unit);
					}
				}
			}
		}

		_hud.Overlay.SetSelection(_selected);
		SelectBarracks(barracks);
		SelectStructure(structure);
	}

	// ---- squads (docs/SQUADS.md §5, §7) ------------------------------------------

	/// <summary>Whether the event is one of the 24 squad keys: which squad (0–7), and which key.</summary>
	private static bool IsSquadKey(InputEvent @event, out int squad, out SquadKey key)
	{
		for (int n = 0; n < SquadSetActions.Length; n++)
		{
			if (@event.IsActionPressed(SquadSetActions[n], exactMatch: true))
			{
				(squad, key) = (n, SquadKey.Set);
				return true;
			}

			if (@event.IsActionPressed(SquadAddActions[n], exactMatch: true))
			{
				(squad, key) = (n, SquadKey.Add);
				return true;
			}

			if (@event.IsActionPressed(SquadSelectActions[n], exactMatch: true))
			{
				(squad, key) = (n, SquadKey.Select);
				return true;
			}
		}

		(squad, key) = (-1, SquadKey.Select);
		return false;
	}

	private void SquadKeyPressed(int squad, SquadKey key)
	{
		if (key == SquadKey.Select)
		{
			PressSquad(squad, add: false);
			return;
		}

		// Ctrl is down: the camera goes back to the height it had before Ctrl lowered it,
		// and stays there while Ctrl is held for this chord or the next.
		if (Input.IsActionPressed("crouch"))
		{
			_crouchIsChord = true;
			_position.Y = _heightAtCrouch;
			KeepOverTheGround();
			_camera.GlobalTransform = new Transform3D(Look, _position);
		}

		PruneSelection();
		if (UnitManager.Instance is not { } units || (key == SquadKey.Add && _selected.Count == 0))
		{
			return;
		}

		var ids = new int[_selected.Count];
		bool aircraft = false;
		for (int i = 0; i < ids.Length; i++)
		{
			ids[i] = _selected[i].UnitId;
			aircraft |= _selected[i].IsAircraft;
		}

		units.RequestSquadMembers(squad, key == SquadKey.Set ? RosterMode.Set : RosterMode.Add, ids);
		_selectedSquads = StrategistCards.SquadsAfterForming(squad, key == SquadKey.Set, aircraft);
		ShowNotice(key == SquadKey.Set
			? $"squad {squad + 1}: {ids.Length} unit{(ids.Length == 1 ? string.Empty : "s")}"
			: $"squad {squad + 1}: {ids.Length} added");
	}

	/// <summary>
	/// Shift+n or a click on the squad bar: selects squad <paramref name="squad"/>'s members
	/// on the field, or adds them to the selection; the second press within
	/// <see cref="StrategistCards.DoublePressSeconds"/> centres the camera on them.
	/// </summary>
	private void PressSquad(int squad, bool add)
	{
		double now = Time.GetTicksMsec() / 1000.0;
		bool twice = StrategistCards.IsDoublePress(squad, _lastSquadPress, now, _lastSquadPressAt);
		_lastSquadPress = twice ? -1 : squad;
		_lastSquadPressAt = now;

		SelectSquad(squad, add);
		if (twice && UnitManager.Instance is { } units && units.TrySquadCentroid(squad, out Vector3 centroid, out _))
		{
			CentreOn(centroid);
		}
	}

	private void SelectSquad(int squad, bool add)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null || !units.TrySquad(squad, out SquadView view))
		{
			return;
		}

		PruneSelection();
		_selectedSquads = StrategistCards.SquadsAfterSelect(_selectedSquads, squad, add, _selected.Count > 0);
		if (!add)
		{
			_selected.Clear();
			SelectBarracks(-1);
			SelectStructure(-1);
		}

		Team team = CombatManager.Instance?.Local?.Team ?? Team.Strategist;
		ReadOnlySpan<ushort> members = units.SquadMembers(view);
		for (int i = 0; i < members.Length; i++)
		{
			Unit unit = units.Find(members[i]);
			if (IsSelectable(unit, team) && !_selected.Contains(unit))
			{
				_selected.Add(unit);
			}
		}

		_hud.Overlay.SetSelection(_selected);
	}

	/// <summary>
	/// The camera moved level until <paramref name="point"/> is in the middle of the screen,
	/// at the height, pitch and yaw it had.
	/// </summary>
	private void CentreOn(Vector3 point)
	{
		Vector3 forward = Look * Vector3.Forward;
		float down = Mathf.Max(-forward.Y, Mathf.Sin(MinPitch));
		float along = Mathf.Max(_position.Y - point.Y, 0f) / down;
		_position.X = point.X - (forward.X * along);
		_position.Z = point.Z - (forward.Z * along);
		KeepOverTheGround();
		_camera.GlobalTransform = new Transform3D(Look, _position);
	}

	private void SelectAll()
	{
		_selected.Clear();
		_selectedSquads = 0;
		SelectBarracks(-1);
		SelectStructure(-1);

		UnitManager units = UnitManager.Instance;
		Team team = CombatManager.Instance?.Local?.Team ?? Team.Strategist;

		for (int i = 0; units != null && i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (IsSelectable(unit, team))
			{
				_selected.Add(unit);
			}
		}

		_hud.Overlay.SetSelection(_selected);
	}

	/// <summary>
	/// A right-click. Move by default; an enemy under the cursor turns it into an
	/// attack on that enemy, which is what a right-click means in every RTS anyone
	/// has played.
	/// </summary>
	private void CommandAtCursor(bool shift)
	{
		// An armed structure first: the click needs a ground point and places it.
		if (_placing != NotPlacing)
		{
			if (TryGroundPoint(out Vector3 site))
			{
				PlaceAtCursor(site);
			}

			return;
		}

		// An armed Take or Assault next: the click names its point, or with Shift its staging.
		if (_armedCommand != SquadCommandKind.None)
		{
			CommandSquadsAtCursor(shift);
			return;
		}

		// Units onto a vehicle of their own, before the ground: getting in needs only the
		// cursor and the vehicle on screen (docs/VEHICLES.md §7).
		if (TryEmbarkAtCursor())
		{
			return;
		}

		if (!TryGroundPoint(out Vector3 point))
		{
			return;
		}

		// Builders right-clicked onto one of their own side's structures go and work
		// on it: finish it if it is a site, mend it if it is hurt.
		if (TryAssistAtCursor())
		{
			return;
		}

		OrderKind kind = _pendingOrder;
		int targetOwnerId = OwnerId.None;

		PlayerCombat enemy = PickEnemyPlayer(Cursor, out Vector3 lastKnown);
		if (enemy != null)
		{
			// A strike on an enemy is a strike at them, not an attack (docs/OUTPOST.md §3.3).
			kind = kind == OrderKind.Strike ? OrderKind.Strike : OrderKind.Attack;
			targetOwnerId = OwnerId.ForPeer(enemy.PeerId);

			// Where they were last seen, not where they are: the order carries the
			// strategist's knowledge, and the units walk to it and look for whoever it
			// named when they get there (UnitManager.AcquireTarget).
			point = lastKnown;
		}

		IssueOrder(kind, point, targetOwnerId);
	}

	private void IssueOrder(OrderKind kind, Vector3 point, int targetOwnerId)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null)
		{
			return;
		}

		PruneSelection();

		if (_selected.Count == 0)
		{
			// No units selected: a right-click on the ground moves the rally point, so
			// that queueing twenty riflemen and pointing them somewhere is two clicks
			// rather than two clicks per rifleman. The selected structure's or barracks'
			// if there is one, which is how every RTS sets a rally point.
			if (kind != OrderKind.Stop)
			{
				if (_selectedStructure >= 0)
				{
					units.RequestTrainingRally(_selectedStructure, point);
				}
				else
				{
					units.RequestRally(BuildTarget, point);
				}

				_hud.Overlay.FlashOrder(point, OrderKind.Move);
			}
			return;
		}

		// Whole squads: the order is their standing command, given to their members on the
		// server's roster, and to the units a rule sends them (docs/SQUADS.md §6.1, §5.3).
		if (StrategistCards.IsSquadOrder(_selectedSquads, _selected.Count, kind))
		{
			units.RequestSquadCommand(_selectedSquads, (SquadCommandKind)kind, point, targetOwnerId);
			_hud.Overlay.FlashOrder(point, kind);
			_pendingOrder = OrderKind.Move;
			return;
		}

		var ids = new int[_selected.Count];
		for (int i = 0; i < _selected.Count; i++)
		{
			ids[i] = _selected[i].UnitId;
		}

		units.RequestOrder(ids, kind, point, targetOwnerId);
		_hud.Overlay.FlashOrder(point, kind);

		// One order per modifier press: leaving attack-move armed is how a retreat
		// becomes a charge.
		_pendingOrder = OrderKind.Move;
	}

	// ---- barracks ------------------------------------------------------------

	/// <summary>
	/// The barracks the build keys, the HUD's buttons and the rally point mean: the
	/// selected one, or the first, which is what they meant before one could be
	/// selected.
	/// </summary>
	private int BuildTarget => _selectedBarracks >= 0 ? _selectedBarracks : 0;

	private void QueueUnit(byte definitionId) => UnitManager.Instance?.RequestBuild(BuildTarget, definitionId);

	/// <summary>Backspace and the card's cancel: the selected structure's last unit, else the barracks'.</summary>
	private void CancelUnit()
	{
		if (_selectedStructure >= 0)
		{
			UnitManager.Instance?.RequestCancelTrain(_selectedStructure);
			return;
		}

		UnitManager.Instance?.RequestCancelBuild(BuildTarget);
	}

	/// <summary>A button on the card: trained where the card is up for — the selected structure, else the barracks.</summary>
	private void CardBuild(byte definitionId)
	{
		if (_selectedStructure >= 0)
		{
			Train(definitionId);
			return;
		}

		QueueUnit(definitionId);
	}

	private void SelectBarracks(int index)
	{
		_selectedBarracks = index;
		_hud.Overlay.SetSelectedBarracks(UnitManager.Instance?.BarracksAt(index));
	}

	// ---- structures that train (docs/NETCODE.md §10.8) -----------------------------

	/// <summary>The selected sniper tower or pillbox, or null.</summary>
	private Structure SelectedStructure =>
		_selectedStructure >= 0 ? UnitManager.Instance?.StructureAt(_selectedStructure) : null;

	private void SelectStructure(int slot)
	{
		_selectedStructure = slot;
		_hud.Overlay.SetSelectedStructure(SelectedStructure);
	}

	/// <summary>
	/// Queues one <paramref name="definitionId"/> at a structure that trains it: the
	/// selected one if it does, else whichever of this side's has the shortest queue —
	/// so 9 means "a sniper, from a tower" without a click on the tower first. Nothing
	/// when no finished structure trains it; the server would refuse it anyway.
	/// </summary>
	private void Train(byte definitionId)
	{
		UnitManager units = UnitManager.Instance;
		Team team = CombatManager.Instance?.Local?.Team ?? Team.Strategist;
		if (units == null)
		{
			return;
		}

		if (SelectedStructure is { } selected && IsTrainer(selected, team) && selected.CanTrain(definitionId))
		{
			units.RequestTrain(selected.Slot, definitionId);
			return;
		}

		Structure best = null;
		for (int i = 0; i < SimConfig.MaxStructures; i++)
		{
			Structure structure = units.StructureAt(i);
			if (IsTrainer(structure, team) && structure.CanTrain(definitionId)
				&& (best == null || structure.TrainingQueued < best.TrainingQueued))
			{
				best = structure;
			}
		}

		if (best != null)
		{
			units.RequestTrain(best.Slot, definitionId);
		}
	}

	/// <summary>A finished, standing structure of <paramref name="team"/>'s that trains something.</summary>
	private static bool IsTrainer(Structure structure, Team team) =>
		structure != null && IsInstanceValid(structure) && !structure.IsDestroyed && structure.IsBuilt
		&& structure.Team == team && structure.Trains;

	/// <summary>
	/// The slot of <paramref name="team"/>'s training structure under the cursor, or
	/// -1: what a ray hits first, as for a barracks, else the nearest on screen — a
	/// tower is thin, and its cabin is a long way above the ground it stands on.
	/// </summary>
	private int PickTrainer(Vector2 screen, Team team)
	{
		if (TryWorldHit(screen, out _, out Node collider))
		{
			for (Node node = collider; node != null; node = node.GetParent())
			{
				if (node is Structure hit)
				{
					return IsTrainer(hit, team) ? hit.Slot : -1;
				}
			}
		}

		Structure near = PickStructure(screen, team, trainersOnly: true);
		return near != null ? near.Slot : -1;
	}

	// ---- builders (docs/NETCODE.md §10.5) -------------------------------------

	/// <summary>Arms an order for the next right-click, which disarms any structure and any Take or Assault.</summary>
	private void Arm(OrderKind kind)
	{
		_pendingOrder = kind;
		_placing = NotPlacing;
		DisarmCommand();
	}

	// ---- Take and Assault (docs/SQUADS.md §6.2–§6.3, §7) ------------------------

	/// <summary>
	/// <c>Y</c>, <c>N</c> and their buttons on the card: arms a Take or an Assault for the next
	/// right-click, or puts it away pressed again. Nothing with nothing selected.
	/// </summary>
	private void ArmCommand(SquadCommandKind kind)
	{
		PruneSelection();
		SquadCommandKind armed = StrategistCards.ArmCommandFromCard(_armedCommand, kind);
		if (armed != SquadCommandKind.None && _selected.Count == 0)
		{
			return;
		}

		_pendingOrder = OrderKind.Move;
		_placing = NotPlacing;
		DisarmCommand();
		_armedCommand = armed;
	}

	private void DisarmCommand()
	{
		_armedCommand = SquadCommandKind.None;
		_hasChosenStaging = false;
		_chosenStaging = Vector3.Zero;
	}

	/// <summary>
	/// The right-click on an armed Take or Assault. With Shift it places the staging point and
	/// stays armed (SQ-D7). Else a Take needs a control point under the cursor, and an Assault
	/// is on the enemy under it — where they were last seen — or on the ground; the selection
	/// goes to the whole squads it is, or first into the lowest free squad (§7), and the server
	/// plans the rest. The server snaps a Take to the node's middle and moves any staging
	/// point to ground units can stand on.
	/// </summary>
	private void CommandSquadsAtCursor(bool shift)
	{
		UnitManager units = UnitManager.Instance;
		PruneSelection();
		if (units == null || _selected.Count == 0)
		{
			DisarmCommand();
			return;
		}

		if (!TryGroundPoint(out Vector3 point))
		{
			return;
		}

		if (shift)
		{
			_chosenStaging = point;
			_hasChosenStaging = true;
			_hud.Overlay.FlashOrder(point, OrderKind.Move);
			ShowNotice(units.SquadCommandsGather ? "staging point placed" : StrategistCards.NoGathering);
			return;
		}

		int targetOwnerId = OwnerId.None;
		if (_armedCommand == SquadCommandKind.Take)
		{
			if (UnitManager.NodeCovering(point) is not { } node)
			{
				// Stay armed: another click, on a control point, is all it takes.
				ShowNotice("not a control point");
				return;
			}

			point = node.GlobalPosition;
		}
		else if (PickEnemyPlayer(Cursor, out Vector3 lastKnown) is { } enemy)
		{
			targetOwnerId = OwnerId.ForPeer(enemy.PeerId);
			point = lastKnown;
		}

		byte taken = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (units.TrySquad(s, out _))
			{
				taken |= SquadRoster.MaskOf(s);
			}
		}

		byte squads = StrategistCards.PlannedSquads(_selectedSquads, _selected.Count, taken, out int formInto);
		if (squads == 0)
		{
			ShowNotice("no free squad: disband one or select whole squads");
			DisarmCommand();
			return;
		}

		if (formInto >= 0)
		{
			var ids = new int[_selected.Count];
			bool aircraft = false;
			for (int i = 0; i < ids.Length; i++)
			{
				ids[i] = _selected[i].UnitId;
				aircraft |= _selected[i].IsAircraft;
			}

			// Sent first and on the same reliable channel, so the server has the squad
			// before the command that names it.
			units.RequestSquadMembers(formInto, RosterMode.Set, ids);
			_selectedSquads = StrategistCards.SquadsAfterForming(formInto, true, aircraft);
		}

		units.RequestSquadCommand(squads, _armedCommand, point, targetOwnerId, _hasChosenStaging, _chosenStaging);
		_hud.Overlay.FlashOrder(point, OrderKind.Attack);
		ShowNotice($"{StrategistCards.SquadsTitle(squads, _selected.Count)}: {StrategistCards.NameOf(_armedCommand)}");
		DisarmCommand();
	}

	/// <summary>
	/// <c>J</c> and the card's strike (docs/OUTPOST.md §3.3): arms a strike for the next
	/// right-click while a scout drone is selected, and puts it away pressed again. Nothing
	/// with no drone selected — a strike given to riflemen would be refused anyway.
	/// </summary>
	private void ArmStrike()
	{
		PruneSelection();
		bool drones = false;
		for (int i = 0; i < _selected.Count && !drones; i++)
		{
			drones = _selected[i].Definition is { CanStrike: true };
		}

		if (!drones && _pendingOrder != OrderKind.Strike)
		{
			return;
		}

		Arm(StrategistCards.ArmFromCard(_pendingOrder, OrderKind.Strike));
	}

	/// <summary><c>Z</c> and the card's stop: puts any structure, Take or Assault away and clears the selection's orders.</summary>
	private void Stop()
	{
		_placing = NotPlacing;
		DisarmCommand();
		IssueOrder(OrderKind.Stop, Vector3.Zero, OwnerId.None);
	}

	/// <summary>
	/// An order button on the card: what its key does, except that pressing the armed
	/// one again puts it away (<see cref="StrategistCards.ArmFromCard"/>). Stop is given
	/// at once, as <c>Z</c> is.
	/// </summary>
	private void CardOrder(OrderKind kind)
	{
		if (kind == OrderKind.Stop)
		{
			Stop();
			return;
		}

		Arm(StrategistCards.ArmFromCard(_pendingOrder, kind));
	}

	/// <summary>
	/// Arms a structure for the next right-click. The same key — or its button on the
	/// builder card — again puts it away, which is the only way out of placement
	/// besides Z, an order key and a placement.
	/// </summary>
	private void ArmPlacement(byte kind)
	{
		_placing = _placing == kind ? NotPlacing : kind;
		_pendingOrder = OrderKind.Move;
		DisarmCommand();
	}

	/// <summary>
	/// Sends the selected builders to put the armed structure up at
	/// <paramref name="point"/>, facing the way the camera is turned: a wall lies
	/// across the screen, so turning the view is how one is turned. Everything
	/// else about whether it fits is the server's to say.
	/// </summary>
	private void PlaceAtCursor(Vector3 point)
	{
		int[] builders = SelectedBuilderIds();
		if (builders.Length == 0)
		{
			// Nothing to build it with: stay armed, so selecting a builder and
			// clicking again is all it takes.
			return;
		}

		UnitManager.Instance?.RequestConstruct(builders, _placing, point, _yaw);
		_hud.Overlay.FlashOrder(point, OrderKind.Defend);
		_placing = NotPlacing;
	}

	/// <summary>Builders in the selection, onto a site or a hurt structure of their own side under the cursor.</summary>
	private bool TryAssistAtCursor()
	{
		PruneSelection();
		if (CountSelectedBuilders() == 0)
		{
			return false;
		}

		Structure structure = PickAssist(Cursor, out _);
		if (structure == null)
		{
			return false;
		}

		UnitManager.Instance?.RequestAssist(SelectedBuilderIds(), structure.Slot);
		_hud.Overlay.FlashOrder(structure.Pose.Base, OrderKind.Defend);
		return true;
	}

	/// <summary>The structure of the side's under the cursor that builders would go and work on: a site, or one that is hurt.</summary>
	private Structure PickAssist(Vector2 screen, out float distance)
	{
		Structure structure = PickStructure(screen, CombatManager.Instance?.Local?.Team ?? Team.Strategist,
			out distance);
		return structure == null || (structure.IsBuilt && structure.Health >= structure.MaxHealth) ? null : structure;
	}

	private int CountSelectedBuilders()
	{
		int count = 0;
		for (int i = 0; i < _selected.Count; i++)
		{
			Unit unit = _selected[i];
			if (unit != null && IsInstanceValid(unit) && unit.IsOnField && UnitCatalog.CanConstruct(unit.DefinitionId))
			{
				count++;
			}
		}
		return count;
	}

	private int[] SelectedBuilderIds()
	{
		var ids = new int[CountSelectedBuilders()];
		int at = 0;
		for (int i = 0; i < _selected.Count && at < ids.Length; i++)
		{
			Unit unit = _selected[i];
			if (unit != null && IsInstanceValid(unit) && unit.IsOnField && UnitCatalog.CanConstruct(unit.DefinitionId))
			{
				ids[at++] = unit.UnitId;
			}
		}
		return ids;
	}

	/// <summary>
	/// Draws the armed structure where the cursor is, green where the flat rules
	/// allow it and red where they do not. A guess: the server also asks the world
	/// whether anything is in the way and whether a builder can walk there, which a
	/// client could answer only with a navigation mesh it does not have.
	/// </summary>
	private void UpdateGhost()
	{
		if (_placing == NotPlacing || _dragging || !TryGroundPoint(out Vector3 point))
		{
			_hud.Overlay.SetGhost(false, default, false);
			return;
		}

		StructureShape shape = StructureCatalog.ShapeOf(_placing);
		Footprint ghost = new StructurePose(point, _yaw).FootprintOf(shape);

		UnitManager units = UnitManager.Instance;
		int existing = 0;
		for (int i = 0; units != null && i < SimConfig.MaxStructures; i++)
		{
			if (units.StructureAt(i) is { IsDestroyed: false } structure)
			{
				_footprints[existing++] = structure.Footprint;
			}
		}

		int doors = 0;
		for (int i = 0; units != null && i < units.BarracksCount && doors < _doors.Length; i++)
		{
			_doors[doors++] = units.BarracksAt(i).SpawnPosition;
		}

		bool clear = StructurePlacement.Check(ghost, _footprints.AsSpan(0, existing), _doors.AsSpan(0, doors))
			== PlacementResult.Ok;
		bool affordable = CombatManager.Instance is not { } combat
			|| combat.Match.StrategistPoints >= StructureCatalog.CostOf(_placing);

		_hud.Overlay.SetGhost(true, ghost, clear && affordable && CountSelectedBuilders() > 0);
	}

	/// <summary>
	/// The structure of <paramref name="team"/>'s under the cursor, if any; with
	/// <paramref name="trainersOnly"/>, only a finished one that trains something.
	/// </summary>
	private Structure PickStructure(Vector2 screen, Team team, bool trainersOnly = false) =>
		PickStructure(screen, team, out _, trainersOnly);

	/// <inheritdoc cref="PickStructure(Vector2, Team, bool)"/>
	private Structure PickStructure(Vector2 screen, Team team, out float bestDistance, bool trainersOnly = false)
	{
		UnitManager units = UnitManager.Instance;
		Structure best = null;
		bestDistance = PickRadiusPixels * 1.5f;

		for (int i = 0; units != null && i < SimConfig.MaxStructures; i++)
		{
			Structure structure = units.StructureAt(i);
			if (structure == null || !IsInstanceValid(structure) || structure.IsDestroyed || structure.Team != team
				|| (trainersOnly && !IsTrainer(structure, team)) || !TryScreen(structure.AimPoint, out Vector2 at))
			{
				continue;
			}

			float distance = at.DistanceTo(screen);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = structure;
			}
		}

		return best;
	}

	// ---- vehicles that carry units (docs/VEHICLES.md §7) ------------------------

	/// <summary>
	/// A right-click on a vehicle of the side's with units selected: those that can ride
	/// go and get in, and the vehicle becomes the selection, so the next right-click on
	/// the ground drives it — it waits for them first (V-D3). Only with no order armed —
	/// X, C or B mean a ground order — and only when the vehicle is nearer the cursor than
	/// any enemy, and than any structure the selected builders would go to. A vehicle the
	/// client can see is full is not asked: the click flashes a cross and says so (V-D4).
	/// A selection of nothing but vehicles falls through to an order.
	/// </summary>
	private bool TryEmbarkAtCursor()
	{
		if (_pendingOrder != OrderKind.Move)
		{
			return false;
		}

		PruneSelection();
		Team team = CombatManager.Instance?.Local?.Team ?? Team.Strategist;
		Unit vehicle = PickVehicle(Cursor, team, out float distance);
		if (vehicle == null || CountRiders(vehicle) == 0)
		{
			return false;
		}

		if ((PickEnemyPlayer(Cursor, out _, out float enemy) != null && enemy <= distance)
			|| (CountSelectedBuilders() > 0 && PickAssist(Cursor, out float structure) != null && structure <= distance))
		{
			return false;
		}

		string name = UnitCatalog.NameOf(vehicle.DefinitionId).Replace('_', ' ');
		if (vehicle.AboardCount >= vehicle.Cargo.Seats)
		{
			_hud.Overlay.FlashRefused(vehicle.GlobalPosition);
			ShowNotice($"{name} {vehicle.UnitId} is full");
			return true;
		}

		var ids = new int[CountRiders(vehicle)];
		int at = 0;
		for (int i = 0; i < _selected.Count && at < ids.Length; i++)
		{
			if (CanRide(_selected[i], vehicle))
			{
				ids[at++] = _selected[i].UnitId;
			}
		}

		UnitManager.Instance?.RequestEmbark(ids, vehicle.UnitId);
		_hud.Overlay.FlashOrder(vehicle.GlobalPosition, OrderKind.Embark);

		// The vehicle is what the next click is about; without this the boarders would
		// drop out of the selection one by one and the next right-click would move the
		// rally point.
		_selected.Clear();
		_selected.Add(vehicle);
		_selectedSquads = 0;
		_hud.Overlay.SetSelection(_selected);
		SelectBarracks(-1);
		SelectStructure(-1);
		_pendingOrder = OrderKind.Move;
		return true;
	}

	/// <summary>
	/// Switches the selection's micro-autonomy (docs/TACTICS.md §5.9): to direct when every
	/// unit in it that has tactics is on, else on. Only those units: a builder, a vehicle
	/// or a truck has nothing to switch.
	/// </summary>
	private void ToggleTactics()
	{
		PruneSelection();
		StrategistHud.SelectionSummary summary = Summarize();
		if (summary.Tactical == 0 || UnitManager.Instance is not { } units)
		{
			return;
		}

		var ids = new int[summary.Tactical];
		int at = 0;
		for (int i = 0; i < _selected.Count && at < ids.Length; i++)
		{
			if (HasTactics(_selected[i]))
			{
				ids[at++] = _selected[i].UnitId;
			}
		}

		MicroAutonomy mode = MicroAutonomyNames.Toggle(summary.Tactical, summary.Autonomous);
		units.RequestAutonomy(ids, mode);
		ShowNotice($"tactics {(mode == MicroAutonomy.On ? "auto" : "direct")} for {ids.Length}");
	}

	/// <summary>Switches what the side's new units start with.</summary>
	private void ToggleTacticsDefault()
	{
		if (UnitManager.Instance is { } units)
		{
			units.RequestAutonomyDefault(units.AutonomyDefault == MicroAutonomy.On ? MicroAutonomy.Off : MicroAutonomy.On);
		}
	}

	/// <summary>A unit whose micro-autonomy means anything: one with a doctrine.</summary>
	private static bool HasTactics(Unit unit) =>
		unit?.Definition is { } definition && definition.Doctrine != UnitDoctrine.None;

	/// <summary>U and the card's button: every selected vehicle with anybody aboard lets them out where it is (V-D5).</summary>
	private void UnloadSelected()
	{
		PruneSelection();
		int count = 0;
		for (int i = 0; i < _selected.Count; i++)
		{
			count += _selected[i] is { HasSeats: true, AboardCount: > 0 } ? 1 : 0;
		}

		if (count == 0)
		{
			return;
		}

		var ids = new int[count];
		int at = 0;
		for (int i = 0; i < _selected.Count && at < ids.Length; i++)
		{
			if (_selected[i] is { HasSeats: true, AboardCount: > 0 } vehicle)
			{
				ids[at++] = vehicle.UnitId;
				_hud.Overlay.FlashOrder(vehicle.GlobalPosition, OrderKind.Unload);
			}
		}

		UnitManager.Instance?.RequestUnload(ids);
	}

	/// <summary>The selected units that can get into <paramref name="vehicle"/>: on foot, of a kind that rides, and not the vehicle.</summary>
	private int CountRiders(Unit vehicle)
	{
		int count = 0;
		for (int i = 0; i < _selected.Count; i++)
		{
			count += CanRide(_selected[i], vehicle) ? 1 : 0;
		}

		return count;
	}

	private static bool CanRide(Unit unit, Unit vehicle) =>
		unit != null && unit != vehicle && IsInstanceValid(unit) && unit.IsOnField
		&& UnitCatalog.CanRide(unit.DefinitionId);

	/// <summary>
	/// The nearest of the side's vehicles that carry units whose size on screen the
	/// cursor is inside, and how far from its middle, in pixels. By its size rather than
	/// <see cref="PickUnit"/>'s fixed round a metre up, which a rifleman beside a truck
	/// would win and the top of a tall hull would miss.
	/// </summary>
	private Unit PickVehicle(Vector2 screen, Team team, out float bestDistance)
	{
		UnitManager units = UnitManager.Instance;
		Unit best = null;
		bestDistance = float.MaxValue;

		for (int i = 0; units != null && _camera != null && i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (!IsSelectable(unit, team) || !unit.HasSeats)
			{
				continue;
			}

			float height = unit.Definition?.HeightMeters ?? 2f;
			float extent = Mathf.Max(unit.Definition?.RadiusMeters ?? 1f, height * 0.5f);
			Vector3 middle = unit.GlobalPosition + (Vector3.Up * (height * 0.5f));
			if (!TryScreen(middle, out Vector2 at) || !TryScreen(middle + (_camera.GlobalBasis.X * extent), out Vector2 edge))
			{
				continue;
			}

			float radius = Mathf.Max(at.DistanceTo(edge) * VehiclePickScale, PickRadiusPixels * 0.5f);
			float distance = at.DistanceTo(screen);
			if (distance <= radius && distance < bestDistance)
			{
				bestDistance = distance;
				best = unit;
			}
		}

		return best;
	}

	/// <summary>
	/// The selection, as the HUD's card needs it: how many, how many of them are builders,
	/// the vehicles in it, who is aboard them, and the rounds they have left — as the last
	/// <c>ServerAmmoState</c> said (<see cref="Ammunition"/>).
	/// </summary>
	private StrategistHud.SelectionSummary Summarize()
	{
		var summary = new StrategistHud.SelectionSummary
		{
			Count = _selected.Count,
			Squads = _selectedSquads,
			ArmedCommand = _armedCommand,
			StagingChosen = _hasChosenStaging,
			UnitName = _selected.Count == 1 && _selected[0] != null ? UnitCatalog.NameOf(_selected[0].DefinitionId) : null,
			Notice = Time.GetTicksMsec() < _noticeUntilMs ? _notice : null,
		};

		for (int i = 0; i < _selected.Count; i++)
		{
			if (_selected[i] != null && UnitCatalog.CanConstruct(_selected[i].DefinitionId))
			{
				summary.Builders++;
			}

			if (_selected[i] is { Definition.CanStrike: true })
			{
				summary.Strikers++;
			}

			if (HasTactics(_selected[i]))
			{
				summary.Tactical++;
				summary.Autonomous += _selected[i].Autonomy == MicroAutonomy.On ? 1 : 0;
			}

			if (_selected[i] is { } armed && Ammunition.IsLimited(armed.FullRounds))
			{
				summary.AmmoLimited++;
				summary.Rounds += Math.Max(armed.Rounds, 0);
				summary.FullRounds += armed.FullRounds;
				summary.AmmoFractionSum += Ammunition.Fraction(armed.Rounds, armed.FullRounds);
				summary.OutOfRounds += armed.HasRounds ? 0 : 1;
			}

			if (_selected[i] is not { HasSeats: true } vehicle)
			{
				continue;
			}

			summary.Vehicles++;
			summary.Aboard += vehicle.AboardCount;
			summary.Seats += vehicle.Cargo.Seats;
			summary.CannotLand |= vehicle.CannotLand;
			summary.VehicleName = UnitCatalog.NameOf(vehicle.DefinitionId);
		}

		return summary;
	}

	private void ShowNotice(string text)
	{
		_notice = text;
		_noticeUntilMs = Time.GetTicksMsec() + NoticeMilliseconds;
	}

	// ---- picking -----------------------------------------------------------

	/// <summary>A unit of the side's on the field. A rider is not: it is selected by selecting its vehicle (docs/VEHICLES.md §7).</summary>
	private static bool IsSelectable(Unit unit, Team team) =>
		unit != null && IsInstanceValid(unit) && unit.IsOnField && unit.Team == team;

	/// <summary>
	/// The index of <paramref name="team"/>'s barracks under the cursor, or -1. A ray
	/// against the world rather than a distance on screen, because a barracks is a
	/// building that can be clicked anywhere on, not a point.
	/// </summary>
	private int PickBarracks(Vector2 screen, Team team)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null || !TryWorldHit(screen, out _, out Node collider))
		{
			return -1;
		}

		for (Node node = collider; node != null; node = node.GetParent())
		{
			if (node is not Barracks barracks)
			{
				continue;
			}

			for (int i = 0; barracks.Team == team && i < units.BarracksCount; i++)
			{
				if (units.BarracksAt(i) == barracks)
				{
					return i;
				}
			}

			return -1;
		}

		return -1;
	}

	private Unit PickUnit(Vector2 screen, Team team)
	{
		UnitManager units = UnitManager.Instance;
		Unit best = null;
		float bestDistance = PickRadiusPixels;

		for (int i = 0; units != null && i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (!IsSelectable(unit, team) || !TryScreen(unit.GlobalPosition + Vector3.Up, out Vector2 at))
			{
				continue;
			}

			float distance = at.DistanceTo(screen);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = unit;
			}
		}

		return best;
	}

	/// <summary>
	/// The enemy under the cursor, if the strategist still has any idea where one
	/// is. It picks from the same contacts the markers are drawn from rather than
	/// from the roster, so a player whose ghost has faded cannot be right-clicked
	/// where their body happens to be (docs/IMPLEMENTATION_PLAN.md §M4).
	/// </summary>
	private PlayerCombat PickEnemyPlayer(Vector2 screen, out Vector3 lastKnown) =>
		PickEnemyPlayer(screen, out lastKnown, out _);

	/// <inheritdoc cref="PickEnemyPlayer(Vector2, out Vector3)"/>
	private PlayerCombat PickEnemyPlayer(Vector2 screen, out Vector3 lastKnown, out float bestDistance)
	{
		CombatManager combat = CombatManager.Instance;
		Team team = combat?.Local?.Team ?? Team.Strategist;
		uint tick = NetworkManager.Instance?.Tick ?? 0;
		PlayerCombat best = null;
		bestDistance = PickRadiusPixels;
		lastKnown = Vector3.Zero;

		for (int i = 0; combat != null && i < combat.PlayerCount; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);
			if (player?.Character == null || !player.IsAlive || player.Team == team)
			{
				continue;
			}

			if (!TryContact(combat, player, tick, out Vector3 position, out float age)
				|| Fog.IsForgotten(age))
			{
				continue;
			}

			if (!TryScreen(position + Vector3.Up, out Vector2 at))
			{
				continue;
			}

			float distance = at.DistanceTo(screen);
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = player;
				lastKnown = position;
			}
		}

		return best;
	}

	private bool TryScreen(Vector3 world, out Vector2 screen)
	{
		screen = Vector2.Zero;
		if (_camera == null || _camera.IsPositionBehind(world))
		{
			return false;
		}

		screen = _camera.UnprojectPosition(world);
		return true;
	}

	/// <summary>
	/// Where the cursor is on the ground. The world geometry first, so a click on a
	/// roof orders units to the roof rather than to the floor below it; the ground
	/// plane as a fallback, so a click on the sky still resolves to somewhere.
	/// </summary>
	private bool TryGroundPoint(out Vector3 point)
	{
		point = Vector3.Zero;
		if (_camera == null)
		{
			return false;
		}

		Vector2 mouse = Cursor;
		if (TryWorldHit(mouse, out point, out _))
		{
			return true;
		}

		Vector3 from = _camera.ProjectRayOrigin(mouse);
		Vector3 direction = _camera.ProjectRayNormal(mouse);
		// Nothing hit: the plane through the anchor, which is the ground the camera's limits
		// are measured from (docs/LEVEL_EDITOR.md §7.4), not y = 0, which on a data map can be
		// metres under it or over it.
		Vector3? plane = new Plane(Vector3.Up, _groundY).IntersectsRay(from, direction);
		if (plane is { } ground)
		{
			point = ground;
			return true;
		}

		return false;
	}

	/// <summary>The world geometry under a point on the screen, and the body it belongs to.</summary>
	private bool TryWorldHit(Vector2 screen, out Vector3 point, out Node collider)
	{
		point = Vector3.Zero;
		collider = null;

		PhysicsDirectSpaceState3D space = GetWorld3D()?.DirectSpaceState;
		if (_camera == null || space == null)
		{
			return false;
		}

		Vector3 from = _camera.ProjectRayOrigin(screen);
		Vector3 direction = _camera.ProjectRayNormal(screen);
		return CursorHit(space, from, from + (direction * CursorRayLength), out point, out collider);
	}

	/// <summary>
	/// What a cursor ray from <paramref name="from"/> to <paramref name="to"/> lands on: the
	/// first world collider, passing through any in <see cref="MapBoundsGroup"/>.
	///
	/// A map's bounds are walls nobody sees and nobody means to click on. Gully's stand at
	/// ±100 m and rise to 110 m, 40 m over the plateaus, so a camera pulled back past one
	/// and looking in at 45° or lower put every click on the far ground on the wall
	/// (docs/MAPS.md §3.2): a move to the node sent units to the map's edge instead, and a
	/// structure was asked for on the wall's face. One more cast per bound the ray passes,
	/// and none for a ray that meets none.
	/// </summary>
	public static bool CursorHit(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, out Vector3 point,
		out Node collider)
	{
		point = Vector3.Zero;
		collider = null;

		var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.World);
		for (int pass = 0; pass < MaxBoundsPassed; pass++)
		{
			Godot.Collections.Dictionary hit = space.IntersectRay(query);
			if (hit.Count == 0)
			{
				return false;
			}

			Node node = hit["collider"].AsGodotObject() as Node;
			if (node == null || !node.IsInGroup(MapBoundsGroup))
			{
				point = hit["position"].AsVector3();
				collider = node;
				return true;
			}

			Godot.Collections.Array<Rid> exclude = query.Exclude;
			exclude.Add(hit["rid"].AsRid());
			query.Exclude = exclude;
		}

		return false;
	}

	/// <summary>
	/// Drops units that have died or been freed. Selections are held across ticks
	/// and units are freed from under them, so every consumer has to assume the list
	/// is stale.
	/// </summary>
	private void PruneSelection()
	{
		bool changed = false;
		for (int i = _selected.Count - 1; i >= 0; i--)
		{
			Unit unit = _selected[i];
			if (unit == null || !IsInstanceValid(unit) || !unit.IsOnField)
			{
				_selected.RemoveAt(i);
				changed = true;
			}
		}

		if (changed)
		{
			_hud?.Overlay.SetSelection(_selected);
		}
	}
}
