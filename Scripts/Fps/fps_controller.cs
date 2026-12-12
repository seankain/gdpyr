using Gdpyr.Characters;
using Gdpyr.Core;
using Gdpyr.Effects;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// The player character. Simulated on a fixed 60 Hz tick from an
/// <see cref="InputFrame"/> and nothing else — no <c>Input</c> reads, no render
/// frame — which is what makes it replayable and therefore predictable
/// (docs/NETCODE.md §3.1).
///
/// The same scene plays three roles:
/// <list type="bullet">
/// <item>on the server, every character is simulated and none is local;</item>
/// <item>on a client, its own character is simulated (predicted) and local, and
/// every other character is a <see cref="ApplyRemoteTransform">remote</see> one
/// driven by interpolated snapshots;</item>
/// <item>offline and on a listen host, one character is both.</item>
/// </list>
/// <see cref="PlayerManager"/> sets the two flags before the node enters the tree
/// and drives <see cref="Simulate"/>; this class never ticks itself.
///
/// It is drawn as a <see cref="HumanoidRig"/> (<see cref="Humanoid"/>), the scene's
/// <c>Body</c>, which reads its pose from here: the movement state, which a client's
/// remote characters take from the snapshot (<see cref="ApplyRemoteMovementState"/>),
/// and the pitch.
/// </summary>
public partial class fps_controller : CharacterBody3D, IHumanoidPoseSource
{
	[Export]
	public float TiltLowerLimit = Mathf.DegToRad(-90);
	[Export]
	public float TiltUpperLimit = Mathf.DegToRad(90);

	[Export]
	public Camera3D camera;
	[Export]
	public AnimationPlayer animationPlayer;
	[Export]
	CollisionObject3D selfCollider;
	[Export]
	public ShapeCast3D headShapeCast;

	/// <summary>
	/// What a hit on the local player shakes the camera with (docs/HURT_FEEDBACK.md §2):
	/// <c>Effects/Hurt/CameraShake.tscn</c>, a child of the camera. Only the local player's
	/// is ever moved.
	/// </summary>
	[ExportGroup("Hurt feedback")]
	[Export]
	public CameraShake HurtShake;

	/// <summary>
	/// What a hit on the local player closes the screen in red with (docs/HURT_FEEDBACK.md
	/// §3): <c>Effects/Hurt/TunnelVision.tscn</c>, in the user interface, which only the local
	/// player's character keeps.
	/// </summary>
	[Export]
	public TunnelVision HurtVision;

	/// <summary>The ground force's colour, which the placeholder capsule was drawn in.</summary>
	private static readonly Color BodyColour = new(0.196078f, 1f, 1f);

	/// <summary>Get the gravity from the project settings to be synced with RigidBody nodes.</summary>
	public float gravity = ProjectSettings.GetSetting("physics/3d/default_gravity").AsSingle();

	/// <summary>The peer this character belongs to. 1 for a server or listen host.</summary>
	public int PeerId { get; set; } = 1;

	/// <summary>
	/// True when this process runs the movement simulation for this character:
	/// always on the server, only for its own character on a client.
	/// </summary>
	public bool IsSimulated { get; set; } = true;

	/// <summary>True for the one character this process draws a first-person view from.</summary>
	public bool IsLocalPlayer { get; set; } = true;

	/// <summary>Absolute look angles, as the last simulated input frame set them.</summary>
	public float Yaw { get; private set; }

	public float Pitch { get; private set; }

	/// <summary>Turn rate in radians per second, for the slide camera tilt.</summary>
	public float YawRate { get; private set; }

	/// <summary>
	/// How much of each movement state's authored speed this character keeps
	/// (docs/IMPLEMENTATION_PLAN.md §M5). Less while carrying a heavy gun or an
	/// ammunition can; 0 while mounted behind a gun; and times what the kit weighs,
	/// 1 for the default kit, between 0.70 and 1.12 for any other
	/// (docs/LOADOUT.md L-D4). Not jump height: a jump sets its upward velocity whole.
	///
	/// Set by <see cref="Net.PlayerManager"/> from
	/// <see cref="EmplacementManager.MoveScaleOf"/> and
	/// <see cref="PlayerCombat.LoadScale"/> immediately before each simulated tick,
	/// on the server and on the owning client alike — which is what keeps the two
	/// predicting the same walk. A replay uses the *current* scale rather than the
	/// one in force on the tick being replayed; a carry or a kit changes a handful of
	/// times a round and a correction of a few centimetres is what reconciliation is
	/// for (docs/NETCODE.md §3.2).
	/// </summary>
	public float MoveSpeedScale { get; set; } = 1f;

	/// <summary>
	/// How the kit lets this character move beyond <see cref="MoveSpeedScale"/>
	/// (docs/ARMOUR_LAYERS.md §4): the sprint speed its armour layer allows, how a slide starts
	/// and how long it lasts, and the stamina a tick of sprint drains. Set by
	/// <see cref="Net.PlayerManager"/> from <see cref="PlayerCombat.Mobility"/> beside the speed
	/// scale, immediately before each simulated tick, on the server and the owning client
	/// alike; a replay uses the current one, as it does the scale.
	/// </summary>
	public Mobility Mobility { get; set; } = Mobility.Default;

	/// <summary>
	/// The stamina meter as the last simulated tick left it (docs/ARMOUR_LAYERS.md §3): drained
	/// by a moving sprint, held by a slide, refilled after a second of anything else. Captured
	/// and restored with the body (<see cref="CaptureState"/>), and full at a spawn
	/// (<see cref="RefillStamina"/>).
	/// </summary>
	public StaminaState Stamina => _stamina;

	/// <summary>
	/// The authoritative (or predicted) position. Not the same as
	/// <c>GlobalPosition</c>, which carries the decaying visual correction offset.
	/// </summary>
	public Vector3 SimPosition => _simPosition;

	/// <summary>
	/// In a crew vehicle's seat (docs/GROUND_VEHICLES.md §6.3): off every collision layer
	/// and mask, as a corpse is, its movement states not run, and pinned to the seat by
	/// <see cref="PinToSeat"/> each tick after the vehicles step. Set and cleared by
	/// <see cref="CrewVehicleManager"/> alone.
	/// </summary>
	public bool IsSeated { get; private set; }

	/// <summary>
	/// A movement state's authored speed [m/s], before <see cref="MoveSpeedScale"/>
	/// (Scenes/fps_controller.tscn): what the loadout panel scales by a kit's weight to
	/// say how fast it walks and sprints (docs/LOADOUT.md §7.2). 0 for a state this
	/// character does not have.
	/// </summary>
	public float AuthoredSpeed(string state) =>
		GetNodeOrNull<State>($"PlayerStateMachine/{state}")?.StatePlayerMoveSpeed ?? 0f;

	/// <summary>
	/// How long the authored slide lasts [s], before the armour layer's
	/// <see cref="Mobility.SlideLength"/> (docs/ARMOUR_LAYERS.md §4.2): the <c>sliding</c>
	/// animation's length over the sliding state's play speed, 5 / 4 in the scene. 0 for a
	/// character without one.
	/// </summary>
	public float AuthoredSlideSeconds()
	{
		var sliding = GetNodeOrNull<PlayerSlidingState>("PlayerStateMachine/PlayerSlidingState");
		Animation animation = sliding?.PlayerAnimation?.GetAnimation("sliding");
		return animation != null && sliding.SlideAnimSpeed > 0f ? (float)animation.Length / sliding.SlideAnimSpeed : 0f;
	}

	public byte StateId => _stateMachine?.CurrentStateId ?? (byte)0;

	public string StateName => _stateMachine?.CurrentState?.Name ?? string.Empty;

	/// <summary>On a ladder (docs/LADDERS.md §4): what a bot steers by, and what the body is drawn as.</summary>
	public bool IsClimbing => _stateMachine?.CurrentState is PlayerClimbingState;

	/// <summary>In the sprint state: what a bot holds its sprint by until the stamina meter ends it (docs/ARMOUR_LAYERS.md §3.3).</summary>
	public bool IsSprinting => _stateMachine?.CurrentState is PlayerSprintingState;

	/// <summary>
	/// The body this character is drawn as; null on a dedicated server, which draws
	/// nothing. The character looked out of draws only its shadow.
	/// </summary>
	public HumanoidRig Humanoid => _body;

	/// <summary>
	/// The first-person weapon this character's camera holds; null for anyone but the
	/// local player, whose rig is the only one kept (<see cref="ConfigureForRole"/>), and
	/// on a dedicated server. Where the local player's own muzzle effects are drawn from
	/// (docs/MUZZLE_EFFECTS.md §2.2).
	/// </summary>
	public WeaponInit Viewmodel =>
		_viewmodel != null && IsInstanceValid(_viewmodel) && _viewmodel.IsInsideTree()
			? _viewmodel
			: _viewmodel = GetNodeOrNull<WeaponInit>("CameraController/Camera3D/WeaponRig/Weapon");

	private WeaponInit _viewmodel;

	/// <summary>
	/// The buttons the *previous* simulated tick saw. Read before
	/// <see cref="Simulate"/> to build the <see cref="InputContext"/> that combat
	/// needs, so that movement and weapons agree about which presses were edges
	/// (docs/NETCODE.md §3.1).
	/// </summary>
	public ushort PreviousButtons => _previousButtons;

	/// <summary>Where a shot leaves from, and where this character's view starts.</summary>
	public Vector3 EyePosition => camera != null ? camera.GlobalPosition : GlobalPosition + Vector3.Up;

	/// <summary>The direction this character is looking, from the angles the simulation holds.</summary>
	public Vector3 AimDirection => Aim.Direction(Yaw, Pitch);

	/// <summary>
	/// This character's damageable volume right now, read from the collision shape
	/// rather than from constants: crouching and sliding animate the capsule, and a
	/// hitbox that ignored that would let a sliding player be shot in the head they
	/// no longer have there.
	/// </summary>
	public HitCapsule Hitbox
	{
		get
		{
			// In a crew vehicle's seat the body is the seat's capsule, placed on the hull as
			// it stands this tick (docs/GROUND_VEHICLES.md §6.3).
			if (IsSeated)
			{
				return _seatHitbox;
			}

			if (_collisionShape?.Shape is not CapsuleShape3D capsule)
			{
				return HitCapsule.FromFeet(SimPosition + _lean, 2f, 0.5f);
			}

			// The shape's own origin is animated along with its height, so the capsule
			// is built from where the shape actually is, not from the character's feet.
			// A lean out of high cover carries the whole capsule with the eye
			// (docs/THIRD_PERSON.md §4.4).
			Vector3 center = SimPosition + _collisionShape.Position + _lean;
			float axis = Mathf.Max(capsule.Height - (2f * capsule.Radius), 0f) * 0.5f;
			return new HitCapsule(center - new Vector3(0f, axis, 0f), center + new Vector3(0f, axis, 0f),
				capsule.Radius);
		}
	}

	/// <summary>
	/// The origin a hit's region is read against (<see cref="HitRegions"/>): the body's, carried
	/// with the hitbox by a lean out of high cover, so a round in the chest of a body leaned
	/// round a corner is not read as a hit on its arm (docs/THIRD_PERSON.md §4.4).
	/// </summary>
	public Vector3 HitOrigin => _simPosition + _lean;

	private StateMachine _stateMachine;
	private CollisionShape3D _collisionShape;
	private Vector3 _simPosition;
	private Vector3 _visualOffset;
	private ushort _previousButtons;
	private StaminaState _stamina = StaminaState.Full;
	private bool _deadPresentation;
	private bool _corpse;
	private bool _fogHidden;
	private HumanoidRig _body;
	private HitCapsule _seatHitbox;

	/// <summary>The local player's over-the-shoulder view (docs/THIRD_PERSON.md §2); null on every other character.</summary>
	private ThirdPersonView _thirdPerson;

	/// <summary>Whether the local body is drawn whole, for a camera outside it, or only casts its shadow, for the eye's.</summary>
	private bool _localBodyDrawn;

	/// <summary>The kit the local body's shadow setting was last laid over; a kit put on since has meshes it has not reached.</summary>
	private BodyKit _shadowedKit;

	private bool _kitShadowed;

	public override void _Ready()
	{
		_stateMachine = GetNode<StateMachine>("PlayerStateMachine");
		_collisionShape = GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
		_body = GetNodeOrNull<HumanoidRig>("Body");
		if (Bootstrap.IsDedicatedServer && _body != null)
		{
			_body.QueueFree();
			_body = null;
		}

		_body?.Fit((_collisionShape?.Shape as CapsuleShape3D)?.Height ?? 2f);
		_body?.Tint(BodyColour);
		headShapeCast.AddException(selfCollider);

		// Crouching and sliding animate the collision capsule, so the animation has
		// to advance on the simulation tick. Left on the render frame it would make
		// the server's hitbox depend on the server's framerate.
		animationPlayer.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Physics;

		MakeMutatedResourcesUnique();
		ConfigureForRole();

		_simPosition = GlobalPosition;
		ApplyLook(Rotation.Y, 0f);
	}

	/// <summary>
	/// Renders the decaying correction offset. The simulation is never touched from
	/// here: a reconciliation correction is applied to the state immediately and
	/// only *shown* gradually, so the camera never snaps (docs/NETCODE.md §3.2).
	/// </summary>
	public override void _Process(double delta)
	{
		// A corpse is drawn until it has finished falling, and then goes as a body did.
		if (_corpse && _body is not { IsDying: true })
		{
			_corpse = false;
			ApplyPresentation();
		}

		PresentCoverBody(delta);

		if (_visualOffset == Vector3.Zero)
		{
			return;
		}

		_visualOffset *= Mathf.Pow(0.5f, (float)delta / SimConfig.VisualErrorHalfLifeSeconds);
		if (_visualOffset.LengthSquared() < 1e-8f)
		{
			_visualOffset = Vector3.Zero;
		}
		GlobalPosition = _simPosition + _visualOffset;
	}

	/// <summary>
	/// One simulation tick. Deterministic given the same starting state and frame:
	/// the client replays this over stored inputs on every correction, and it has to
	/// land where the server did.
	/// </summary>
	public void Simulate(in InputFrame frame)
	{
		if (!IsSimulated)
		{
			return;
		}

		float dt = SimConfig.TickDelta;

		// Physics must run from the exact simulated position; the visual offset is
		// re-applied afterwards so it never feeds back into the simulation.
		GlobalPosition = _simPosition;

		float previousYaw = Yaw;
		ApplyLook(frame.YawRadians, frame.PitchRadians);
		YawRate = Mathf.AngleDifference(previousYaw, Yaw) / dt;

		// Seated, the body goes where the seat does (CrewVehicleManager pins it after the
		// vehicles step) and the movement states are not run: it neither walks nor falls.
		// The look is still the frame's, and so are the buttons the next tick's edges are
		// measured from — the use key is how a seated player gets out
		// (docs/GROUND_VEHICLES.md §6.3).
		if (IsSeated)
		{
			// A seat is a rest for the legs (docs/ARMOUR_LAYERS.md §3.1).
			_stamina = Sim.Stamina.Step(_stamina, StaminaUse.Rest, Mobility.StaminaDrain);
			if (_lean != Vector3.Zero)
			{
				ApplyLean(Vector3.Zero);
			}

			_previousButtons = frame.Buttons;
			GlobalPosition = _simPosition + _visualOffset;
			return;
		}

		// The meter is stepped by what the tick was spent doing: the state that ran it, not
		// the one it may have handed over to (docs/ARMOUR_LAYERS.md §3.1).
		State ran = _stateMachine.CurrentState;
		_leanThisTick = false;
		_stateMachine.Tick(new InputContext(frame, _previousButtons, dt), dt);
		_stamina = Sim.Stamina.Step(_stamina, StaminaUseOf(ran, frame), Mobility.StaminaDrain);

		// A lean lasts as long as the peek state sets it, tick by tick: any other state, a
		// rewind into one included, ends it here (docs/THIRD_PERSON.md §4.4).
		if (!_leanThisTick && _lean != Vector3.Zero)
		{
			ApplyLean(Vector3.Zero);
		}

		_previousButtons = frame.Buttons;
		_simPosition = GlobalPosition;
		GlobalPosition = _simPosition + _visualOffset;
	}

	/// <summary>
	/// What a tick in <paramref name="state"/> does to the stamina meter (docs/ARMOUR_LAYERS.md
	/// §3.1): a sprint with the walk keys down drains it, a slide holds it, anything else rests.
	/// </summary>
	public static StaminaUse StaminaUseOf(State state, in InputFrame frame) => state switch
	{
		PlayerSprintingState when frame.MoveX != 0 || frame.MoveZ != 0 => StaminaUse.Drain,
		PlayerSlidingState => StaminaUse.Hold,
		_ => StaminaUse.Rest,
	};

	/// <summary>A full meter, rested: what a new life starts with (<see cref="Net.PlayerManager.TeleportToSpawn"/>).</summary>
	public void RefillStamina() => _stamina = StaminaState.Full;

	/// <summary>
	/// Moves the character bodily, as a respawn does. Velocity is cleared and the
	/// visual offset dropped: this is a teleport, and smoothing it would drag the
	/// camera across the map (docs/NETCODE.md §3.2).
	/// </summary>
	public void Teleport(Transform3D transform)
	{
		_visualOffset = Vector3.Zero;
		_simPosition = transform.Origin;
		GlobalPosition = transform.Origin;
		Velocity = Vector3.Zero;
		ApplyLook(transform.Basis.GetEuler().Y, 0f);
		ClearCover();
	}

	/// <summary>
	/// Puts a character into or out of its dead presentation: hidden, and off the
	/// player collision layer so a corpse is not an invisible wall for the living to
	/// walk into.
	///
	/// The server and the owning client both call this — the client on the health
	/// byte in a snapshot — so the collision they each simulate agrees, a round trip
	/// apart, and reconciliation closes the gap.
	///
	/// <paramref name="killed"/> is a death rather than a player taken off the field
	/// for the role menu or the strategist's chair: the body falls, drawn and solid to
	/// nothing, and is hidden once it is down. Not the body a process looks out of,
	/// whose view is not of itself.
	/// </summary>
	public void SetDeadPresentation(bool dead, bool killed = false)
	{
		_deadPresentation = dead;
		CollisionLayer = dead || IsSeated ? 0u : CollisionLayers.Players;

		if (!dead)
		{
			_corpse = false;
			_body?.Revive();
		}
		else if (killed && _body != null)
		{
			_body.Die();

			// Seen from over the shoulder, the local body falls as anyone else's does.
			_corpse = !IsLocalPlayer || ThirdPersonView.DrawsFromShoulder;
		}

		// A killing blow's hurt is left to fade over the death screen; a new life, or a
		// player taken off the field for the role menu or the strategist's chair, starts
		// with a clear view (docs/HURT_FEEDBACK.md §4).
		if (!dead || !killed)
		{
			ClearHurt();
		}

		ApplyPresentation();
	}

	/// <summary>
	/// What a hit feels like to the person looking out of this character
	/// (docs/HURT_FEEDBACK.md): the camera shakes and the screen's edge closes in red, both
	/// by <paramref name="severity"/>, 0 to 1 (<see cref="HurtFeedback.Severity"/>). How
	/// either looks is its scene's, in <c>Effects/Hurt/</c>.
	///
	/// Presentation only, on this screen only: nothing else has a camera anyone looks out
	/// of, and a dedicated server draws nothing. Called by the combat manager where the
	/// local player's health or vest is seen to fall — the authority's own damage on a
	/// listen host or offline, the player record on a client — and by the console's
	/// <c>hurt</c>.
	/// </summary>
	public void PresentHurt(float severity)
	{
		if (!IsLocalPlayer || Bootstrap.IsDedicatedServer || severity <= 0f)
		{
			return;
		}

		if (HurtShake != null && IsInstanceValid(HurtShake))
		{
			HurtShake.Hurt(severity);
		}

		_thirdPerson?.Hurt(severity);

		if (HurtVision != null && IsInstanceValid(HurtVision))
		{
			HurtVision.Hurt(severity);
		}
	}

	/// <summary>Stops any hurt feedback at once, and gives the camera back to the look.</summary>
	public void ClearHurt()
	{
		if (HurtShake != null && IsInstanceValid(HurtShake))
		{
			HurtShake.Clear();
		}

		_thirdPerson?.ClearHurt();

		if (HurtVision != null && IsInstanceValid(HurtVision))
		{
			HurtVision.Clear();
		}
	}

	/// <summary>
	/// Takes a character off a local strategist's screen because the fog says they
	/// cannot see it (docs/IMPLEMENTATION_PLAN.md §M4).
	///
	/// Presentation only, and only ever set on a process that is not simulating this
	/// character for real: on a client the records stop arriving and this hides the
	/// body they would have moved; on a listen host it is the whole of the fog. The
	/// collision layer is deliberately left alone — being invisible to the commander
	/// is not the same as not being there, and a round fired at a hidden player must
	/// still hit them.
	/// </summary>
	public void SetFogHidden(bool hidden)
	{
		if (_fogHidden == hidden)
		{
			return;
		}

		_fogHidden = hidden;
		ApplyPresentation();
	}

	/// <summary>
	/// Draws the kit another player wears and carries (docs/LOADOUT_V2.md §11 LR8, #134): every armour
	/// piece in its protection class, the rig's pouches with their items, the primary's build in the
	/// hand — <see cref="HumanoidRig.Wear"/>. From the kit, which the record carries to every client
	/// (D66 (a): everyone sees everyone's armour), so each draws what the server says, within a
	/// snapshot of a change; the primary is in the hands while <paramref name="primaryInHands"/> (the
	/// large slot up), else slung. Presentation only: never on the character a process looks out of
	/// from its eye, whose body is not in its view, nor on a dedicated server, which draws nothing.
	/// Seen over the shoulder (<see cref="ThirdPersonView"/>), the local body wears its kit too, and
	/// whatever the kit adds takes the body's shadow setting. It replaces the vest band of
	/// docs/LOADOUT.md §7.5.
	/// </summary>
	public void SetKitPresentation(in BodyKit kit, bool primaryInHands)
	{
		if ((IsLocalPlayer && !ThirdPersonView.Enabled) || Bootstrap.IsDedicatedServer || _body == null)
		{
			return;
		}

		_body.Wear(kit);
		_body.PrimaryInHands = primaryInHands;
		if (IsLocalPlayer && (!_kitShadowed || _shadowedKit != kit))
		{
			_kitShadowed = true;
			_shadowedKit = kit;
			_body.SetShadowCasting(_localBodyDrawn
				? GeometryInstance3D.ShadowCastingSetting.On
				: GeometryInstance3D.ShadowCastingSetting.ShadowsOnly);
		}
	}

	/// <summary>
	/// The local body drawn whole, with its kit, for a camera outside it — over the shoulder, or
	/// anyone else's — and the viewmodel put away; or, for the eye's camera, only its shadow cast and
	/// the viewmodel out. Called by <see cref="ThirdPersonView"/> as the view changes.
	/// </summary>
	public void SetLocalBodyDrawn(bool drawn)
	{
		if (!IsLocalPlayer || Bootstrap.IsDedicatedServer)
		{
			return;
		}

		_localBodyDrawn = drawn;
		_body?.SetShadowCasting(drawn
			? GeometryInstance3D.ShadowCastingSetting.On
			: GeometryInstance3D.ShadowCastingSetting.ShadowsOnly);

		if (GetNodeOrNull<Node3D>("CameraController/Camera3D/WeaponRig") is { } rig)
		{
			rig.Visible = !drawn;
		}
	}

	/// <summary>
	/// The one place <see cref="Node3D.Visible"/> is decided. Two reasons to hide a
	/// character — it is dead, and it is out of sight — and either of them setting
	/// the flag on its own would make the other one's state depend on the order they
	/// arrived in. A death is drawn until the body is down.
	/// </summary>
	private void ApplyPresentation() => Visible = (!_deadPresentation || _corpse) && !_fogHidden;

	/// <summary>What the body is doing for a hit's region (docs/LOADOUT_V2.md LR0): from the movement state.</summary>
	public HitPose HitPose => IsSeated ? HitPose.Seated : _stateMachine?.CurrentState switch
	{
		PlayerSlidingState => HitPose.Sliding,
		PlayerCrouchingState => HitPose.Crouched,
		PlayerJumpingState or PlayerFallingState => HitPose.Airborne,
		PlayerClimbingState => HitPose.Climbing,
		PlayerCoverState when _cover.IsLow && _cover.Attached => HitPose.Crouched,
		_ => HitPose.Standing,
	};

	/// <summary>The body's pose (<see cref="HumanoidRig"/>): from the movement state, and where the eyes point.</summary>
	public BodyPose ReadPose()
	{
		State state = _stateMachine?.CurrentState;

		// Seated is drawn as the crouch until a sitting clip is chosen
		// (docs/GROUND_VEHICLES.md §6.7); whatever state the body got in from is held, not shown.
		if (IsSeated)
		{
			return new BodyPose { Crouched = true, AimPitch = Pitch };
		}

		return new BodyPose
		{
			Crouched = state is PlayerCrouchingState or PlayerSlidingState || CoverCrouched,
			Airborne = state is PlayerJumpingState or PlayerFallingState,
			Jumped = state is PlayerJumpingState,
			Sprinting = state is PlayerSprintingState,
			Aiming = state is PlayerCoverPeekState,
			AimPitch = Pitch,
		};
	}

	/// <summary>
	/// Takes the camera and the mouse back for the character's own view: over the shoulder
	/// (<see cref="ThirdPersonView"/>) on foot while that view is on, else the eye's.
	///
	/// A player who goes up to the strategist's chair and comes back down again is
	/// the same character node throughout (docs/IMPLEMENTATION_PLAN.md §M3), so
	/// <see cref="ConfigureForRole"/>'s one-shot setup at spawn is not enough on its
	/// own — this is the half of it that has to be repeatable.
	/// </summary>
	public void EnterFirstPerson()
	{
		if (!IsLocalPlayer || Bootstrap.IsDedicatedServer)
		{
			return;
		}

		Input.MouseMode = Input.MouseModeEnum.Captured;
		TakeOwnView();
	}

	/// <summary>The shoulder camera up for a body on foot while it is on, else the eye's; the next frame corrects it for sights at an eyepiece.</summary>
	private void TakeOwnView()
	{
		if (_thirdPerson != null && ThirdPersonView.Enabled && !IsSeated)
		{
			_thirdPerson.TakeView();
		}
		else if (camera != null)
		{
			camera.Current = true;
		}
	}

	/// <summary>Places a remote character from an interpolated snapshot (docs/NETCODE.md §3.3).</summary>
	public void ApplyRemoteTransform(Vector3 position, float yaw, float pitch)
	{
		_simPosition = position;
		GlobalPosition = position;
		ApplyLook(yaw, pitch);
		RefreshRemoteCover();
	}

	/// <summary>
	/// Takes a remote character's movement state from a snapshot, for its body to be
	/// drawn crouching, sprinting or in the air. Without <c>Enter</c>, as a rewind is
	/// (<see cref="StateMachine.ForceState"/>): the state is shown, never stepped. Taken
	/// as the record arrives, so about the interpolation delay ahead of the position
	/// drawn with it — a tenth of a second early to crouch.
	/// </summary>
	public void ApplyRemoteMovementState(byte stateId)
	{
		if (!IsSimulated)
		{
			_stateMachine?.ForceState(stateId);
			RefreshRemoteCover();
		}
	}

	public CharacterState CaptureState(uint tick) => new()
	{
		Tick = tick,
		Position = _simPosition,
		Velocity = Velocity,
		Yaw = Yaw,
		Pitch = Pitch,
		StateId = StateId,
		Stamina = _stamina,
		OnFloor = IsOnFloor(),
	};

	/// <summary>
	/// Rewinds to an authoritative state before a replay. Position *and* velocity
	/// are both restored — restoring position alone is the classic source of
	/// reconciliation drift (docs/NETCODE.md §3.2) — and so is the stamina meter, which
	/// decides whether the replayed ticks sprint (docs/ARMOUR_LAYERS.md §7).
	/// </summary>
	public void RestoreState(in CharacterState state)
	{
		_simPosition = state.Position;
		GlobalPosition = state.Position + _visualOffset;
		Velocity = state.Velocity;
		ApplyLook(state.Yaw, state.Pitch);
		_stateMachine.ForceState(state.StateId);
		_stamina = state.Stamina;
	}

	/// <summary>
	/// Turns a correction into a visual offset that decays away, given where the
	/// character was being drawn before the correction. Anything past
	/// <see cref="SimConfig.MaxSmoothedErrorMeters"/> is shown immediately: that is
	/// a teleport or a respawn, not a misprediction to hide.
	/// </summary>
	public void AbsorbVisualError(Vector3 renderPositionBeforeCorrection)
	{
		Vector3 error = renderPositionBeforeCorrection - _simPosition;
		_visualOffset = error.Length() > SimConfig.MaxSmoothedErrorMeters ? Vector3.Zero : error;
		GlobalPosition = _simPosition + _visualOffset;
	}

	// ---- a crew vehicle's seat (docs/GROUND_VEHICLES.md §6.3) ---------------

	/// <summary>
	/// Into a seat: off the players' layer and every mask, so a body that is wherever the
	/// seat is pushes nothing and is pushed by nothing; the correction offset dropped,
	/// because a seat is a place to be put, not a walk to smooth. The movement state the
	/// body got in from is held, and resumes when it gets out.
	/// </summary>
	public void SetSeated(bool seated)
	{
		IsSeated = seated;
		_visualOffset = Vector3.Zero;

		if (seated)
		{
			ClearCover();
			CollisionLayer = 0u;
			CollisionMask = 0u;
			return;
		}

		CollisionLayer = _deadPresentation ? 0u : CollisionLayers.Players;
		CollisionMask = CollisionLayers.CharacterMask;
		_seatHitbox = default;
	}

	/// <summary>
	/// Where the seat is this tick: the body placed so its eye is at
	/// <paramref name="eye"/>, moving at <paramref name="velocity"/> — what a unit leads it
	/// by — with <paramref name="seatCapsule"/> as its hitbox.
	/// </summary>
	public void PinToSeat(Vector3 eye, Vector3 velocity, in HitCapsule seatCapsule)
	{
		_seatHitbox = seatCapsule;

		// The eye is the camera, wherever this body's animation has it: measured, so the
		// pin needs no copy of the scene's numbers.
		GlobalPosition = _simPosition;
		Vector3 eyeOffset = camera != null ? camera.GlobalPosition - GlobalPosition : Vector3.Up * 1.5f;

		_simPosition = eye - eyeOffset;
		GlobalPosition = _simPosition + _visualOffset;
		Velocity = velocity;
	}

	/// <summary>
	/// Out of the seat, standing at <paramref name="feet"/>: back on its layer — unless it
	/// is a corpse, which falls from where it sat — and colliding again, looking where it
	/// looked. A placement, not a walk: nothing to smooth.
	/// </summary>
	public void LeaveSeat(Vector3 feet, Vector3 velocity)
	{
		SetSeated(false);
		_simPosition = feet;
		GlobalPosition = feet;
		Velocity = velocity;
	}

	// ---- movement, called by the FSM states --------------------------------

	public void ApplyGravity(float dt) => Velocity = Movement.ApplyGravity(Velocity, gravity, dt);

	public void ApplyMove(Vector2 moveAxes, float speed, float deceleration, float acceleration) =>
		Velocity = Movement.ApplyMove(Velocity, moveAxes, Yaw,
			new MoveParams(speed * MoveSpeedScale, acceleration, deceleration));

	/// <summary>
	/// Sets upward velocity rather than adding to it: a replayed tick must produce
	/// the same jump as the original, however many times it is replayed.
	/// </summary>
	public void ApplyJump(float jumpVelocity) => Velocity = Movement.ApplyJump(Velocity, jumpVelocity);

	public void Move() => MoveAndSlide();

	/// <summary>The level unit direction the walk asks for this tick, or zero: the input turned by the look.</summary>
	public Vector3 WishDirection(Vector2 moveAxes) => Movement.Direction(moveAxes, Yaw);

	/// <summary>
	/// Whether the walk takes a ladder this tick (docs/LADDERS.md §4.1): squarely into one in
	/// reach from below, on the ground or coming down — not on the way up from a jump — or
	/// squarely off the landing at its top. Asked by the walking states after they move, before
	/// their own transitions; true hands the body to <see cref="PlayerClimbingState"/>.
	/// </summary>
	public bool TryGrabLadder(in InputContext input)
	{
		System.ReadOnlySpan<LadderSpan> ladders = Ladder.All;
		if (ladders.IsEmpty)
		{
			return false;
		}

		bool onFloor = IsOnFloor();
		bool rising = !onFloor && Velocity.Y > 0f;
		return Ladders.TryGrab(ladders, GlobalPosition, WishDirection(input.MoveAxes), onFloor, rising, out _);
	}

	/// <summary>The ladder the body is on, found from its feet; false once it is off every one.</summary>
	public bool TryHoldLadder(out LadderSpan ladder)
	{
		System.ReadOnlySpan<LadderSpan> ladders = Ladder.All;
		int index = Ladders.Holding(ladders, GlobalPosition);
		ladder = index >= 0 ? ladders[index] : default;
		return index >= 0;
	}

	private void ApplyLook(float yaw, float pitch)
	{
		Yaw = yaw;
		Pitch = Mathf.Clamp(pitch, TiltLowerLimit, TiltUpperLimit);
		Basis = Basis.FromEuler(new Vector3(0f, Yaw, 0f));
		if (camera != null)
		{
			camera.Basis = Basis.FromEuler(new Vector3(Pitch, 0f, 0f));
		}
	}

	/// <summary>
	/// Sub-resources of a PackedScene are shared by every instance of it, and this
	/// scene mutates two of them: the crouch and slide animations resize the
	/// collision capsule, and the slide state writes its own move speed into the
	/// animation's keys. Shared, one player crouching would shrink everyone's
	/// hitbox. Nothing below M1 noticed, because there was only ever one character.
	/// </summary>
	private void MakeMutatedResourcesUnique()
	{
		var collisionShape = GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
		if (collisionShape?.Shape != null)
		{
			collisionShape.Shape = (Shape3D)collisionShape.Shape.Duplicate(true);
		}

		var libraries = new Godot.Collections.Array<StringName>(animationPlayer.GetAnimationLibraryList());
		foreach (StringName libraryName in libraries)
		{
			AnimationLibrary library = animationPlayer.GetAnimationLibrary(libraryName);
			if (library == null)
			{
				continue;
			}

			animationPlayer.RemoveAnimationLibrary(libraryName);
			animationPlayer.AddAnimationLibrary(libraryName, (AnimationLibrary)library.Duplicate(true));
		}
	}

	/// <summary>
	/// The player scene carries a whole first-person rig — camera, HUD, pause menu,
	/// viewmodel. Exactly one character per process may own it, and a dedicated
	/// server owns none (docs/DEPLOYMENT.md §2).
	/// </summary>
	private void ConfigureForRole()
	{
		if (IsLocalPlayer && !Bootstrap.IsDedicatedServer)
		{
			Input.MouseMode = Input.MouseModeEnum.Captured;
			_thirdPerson = GetNodeOrNull<ThirdPersonView>("ThirdPersonView");
			TakeOwnView();

			// The eye camera is in the head: the body it looks out of casts its shadow and
			// is not drawn, or every view would start inside a skull. The view over the
			// shoulder draws it whole from its first frame (SetLocalBodyDrawn).
			_body?.SetShadowCasting(GeometryInstance3D.ShadowCastingSetting.ShadowsOnly);
			return;
		}

		GetNodeOrNull("ThirdPersonView")?.QueueFree();
		GetNodeOrNull("UserInterface")?.QueueFree();
		GetNodeOrNull("WeaponViewport")?.QueueFree();
		GetNodeOrNull("CameraController/Camera3D/WeaponRig")?.QueueFree();
		if (camera != null)
		{
			camera.Current = false;
		}
	}
}
