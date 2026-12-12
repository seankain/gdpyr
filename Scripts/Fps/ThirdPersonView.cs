using Gdpyr.Core;
using Gdpyr.Effects;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// The local player's over-the-shoulder view (docs/THIRD_PERSON.md §2, §3): a camera of its own,
/// beside and behind the body, which is drawn whole with its kit. Presentation only, as the
/// sights' zoom is (docs/NETCODE.md §4.7): the eye — the body's own camera, where rounds leave
/// from and what every bot looks for — is never moved by it.
///
/// <list type="bullet">
/// <item><b>Over the shoulder</b>, on foot: the camera looks along the player's look, as the
/// sampler has it (<see cref="LocalInputSampler.ViewYaw"/>), from <see cref="ThirdPerson.BoomMeters"/>
/// behind a shoulder, swept so it never passes into a wall. The frame the body is simulated with
/// carries the look from its shot origin to what the reticle covers (<see cref="TryConverge"/>).
/// Irons, a reflex and the pistol zoom this view a little (<see cref="Ads.FovDegrees"/>).</item>
/// <item><b>At the eyepiece</b>: a telescopic optic's raise flies the camera to the eye over its
/// first half and cuts to the eye camera, the first-person scope view as it always was. A seat in
/// a crew vehicle and a mounted gun are first person too.</item>
/// <item><b>Someone else's camera</b> — the strategist's, a drone's, a chase camera — is left
/// alone; the body is drawn, being in their view.</item>
/// </list>
///
/// The camera is placed on the physics frame, where the sampler that reads it runs, and drawn on
/// the render frame from the body as it is drawn there.
/// </summary>
public partial class ThirdPersonView : Node3D
{
	/// <summary>Under the capsule's top, the pivot the shoulder is measured from: about the eyes of the body drawn [m].</summary>
	private const float HeadBelowTopMeters = 0.3f;

	/// <summary>How quickly the pivot follows a crouch, a stand or a step [1/s].</summary>
	private const float HeightFollowRate = 12f;

	/// <summary>How quickly it follows a lean out of cover and back [1/s].</summary>
	private const float LeanFollowRate = 14f;

	/// <summary>How quickly a boom a wall shortened grows back [1/s]; it shortens at once.</summary>
	private const float BoomReturnRate = 6f;

	/// <summary>Crouched behind a low wall, the pivot is held this far over its top, so the view is over it [m].</summary>
	private const float OverCoverMeters = 0.35f;

	/// <summary>A drawn origin further than this from the last frame's is a teleport, not a step [m].</summary>
	private const float SnapMeters = 3f;

	/// <summary>Whether the ground force is drawn over the shoulder (this branch's default) or from the eye: the console's <c>thirdperson</c>.</summary>
	public static bool Enabled { get; private set; } = true;

	/// <summary>The local player's view, while there is one.</summary>
	public static ThirdPersonView Local { get; private set; }

	/// <summary>Whether the local view is over the shoulder this frame: the body drawn, the reticle the camera's middle.</summary>
	public static bool DrawsFromShoulder => Enabled && Local is { _shoulder: true };

	/// <summary>
	/// Whether the line from the shot origin to what the reticle covers runs into the world first,
	/// or cover leaves no shot at all: what the reticle says (docs/THIRD_PERSON.md §3.3).
	/// </summary>
	public static bool ReticleBlocked { get; private set; }

	/// <summary>The over-the-shoulder camera.</summary>
	[Export]
	public Camera3D Camera;

	/// <summary>What a hit on the local player shakes this camera with (docs/HURT_FEEDBACK.md §2), as the eye's has its own.</summary>
	[Export]
	public CameraShake Shake;

	private fps_controller _character;
	private CollisionShape3D _capsule;
	private float _hipFovDegrees = 75f;
	private int _side = 1;

	// The pivot as last drawn, and the camera as last placed for it.
	private float _height;
	private Vector3 _lean;
	private Vector3 _drawnOrigin;
	private bool _placed;
	private Vector3 _shoulderOffset;
	private float _boom = ThirdPerson.BoomMeters;

	private bool _shoulder;
	private bool? _bodyDrawn;

	private SphereShape3D _sphere;
	private PhysicsShapeQueryParameters3D _sweep;
	private PhysicsRayQueryParameters3D _ray;
	private PhysicsRayQueryParameters3D _worldRay;
	private readonly Godot.Collections.Array<Rid> _exclude = new();

	public override void _Ready()
	{
		// Only the character a process looks out of has one; every other character's is
		// freed as it is set up for its role (fps_controller.ConfigureForRole).
		_character = GetParent() as fps_controller;
		if (_character is not { IsLocalPlayer: true } || Camera == null || Bootstrap.IsDedicatedServer)
		{
			_character = null;
			SetProcess(false);
			SetPhysicsProcess(false);
			return;
		}

		_capsule = _character.GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
		TopLevel = true;
		_hipFovDegrees = _character.camera?.Fov ?? Camera.Fov;
		Camera.Fov = _hipFovDegrees;
		Local = this;
		_exclude.Add(_character.GetRid());
	}

	public override void _ExitTree()
	{
		if (Local == this)
		{
			Local = null;
			ReticleBlocked = false;
		}
	}

	/// <summary>
	/// Over the shoulder or from the eye (the console's <c>thirdperson</c>). Off puts the eye camera
	/// up and the body back to its shadow at once; on, the next frame puts the shoulder up.
	/// </summary>
	public static void SetEnabled(bool enabled)
	{
		Enabled = enabled;
		if (Local is { } view && !enabled)
		{
			view._shoulder = false;
			ReticleBlocked = false;
			if (view.Camera.Current && view._character.camera != null)
			{
				view._character.camera.Current = true;
			}

			view.DrawBody(false);
		}
	}

	/// <summary>
	/// The character's view handed back to this process — the role menu closed, a seat or a
	/// drone left (<see cref="fps_controller.EnterFirstPerson"/>): the shoulder camera up at once,
	/// so no frame is drawn from the eye on the way. The next frame puts the eye up instead if the
	/// sights are at an eyepiece.
	/// </summary>
	public void TakeView()
	{
		if (!Enabled || Camera == null)
		{
			return;
		}

		Camera.Current = true;
	}

	/// <summary>A hit's shake on this camera too (<see cref="fps_controller.PresentHurt"/>).</summary>
	public void Hurt(float severity)
	{
		if (Shake != null && IsInstanceValid(Shake))
		{
			Shake.Hurt(severity);
		}
	}

	public void ClearHurt()
	{
		if (Shake != null && IsInstanceValid(Shake))
		{
			Shake.Clear();
		}
	}

	/// <summary>
	/// The look the local frame carries for a camera look of (<paramref name="viewYaw"/>,
	/// <paramref name="viewPitch"/>): from the body's shot origin — its eye, or a blind round's
	/// origin in cover — to the point under the reticle, held near the camera's look
	/// (<see cref="ThirdPerson.Converge"/>). False, with the look unchanged, unless the view is
	/// over the shoulder of a body on foot. Called by the sampler, on the physics frame.
	/// </summary>
	public static bool TryConverge(float viewYaw, float viewPitch, out float yaw, out float pitch)
	{
		yaw = viewYaw;
		pitch = viewPitch;
		if (!DrawsFromShoulder || Local is not { } view || view._character is not { } character || character.IsSeated
			|| view.GetWorld3D()?.DirectSpaceState is not { } space)
		{
			ReticleBlocked = false;
			return false;
		}

		Vector3 forward = Aim.Direction(viewYaw, viewPitch);
		Vector3 pivot = view.Pivot();
		Vector3 cameraAt = view.CameraAt(space, pivot, viewYaw, viewPitch, out _, out _);
		Vector3 start = ThirdPerson.SightStart(cameraAt, forward, character.EyePosition);
		Vector3 point = view.AimPoint(space, start, forward);

		Vector3 origin = character.ShotOrigin;
		ThirdPerson.Converge(origin, point, viewYaw, viewPitch, out yaw, out pitch);

		// What the round would meet first, along the look the frame now carries.
		Vector3 line = Aim.Direction(yaw, pitch) * origin.DistanceTo(point);
		ReticleBlocked = character.CoverFire == CoverFire.Blocked
			|| (line.Length() > 0.5f && view.WorldBetween(space, origin, origin + (line * 0.97f)));
		return true;
	}

	public override void _PhysicsProcess(double delta)
	{
		if (!Enabled || _character == null || GetWorld3D()?.DirectSpaceState is not { } space)
		{
			return;
		}

		// The camera's place for the look the sampler holds now, swept against the world: what
		// the render frame draws from, and what the next sample measures its reticle from.
		ViewAngles(out float yaw, out float pitch);
		CameraAt(space, Pivot(), yaw, pitch, out _shoulderOffset, out float boom);
		_boom = boom < _boom ? boom : Mathf.Lerp(_boom, boom, 1f - Mathf.Exp(-BoomReturnRate * (float)delta));
	}

	public override void _Process(double delta)
	{
		if (!Enabled || _character == null)
		{
			return;
		}

		Camera3D eye = _character.camera;
		Camera3D current = GetViewport()?.GetCamera3D();
		if (current != Camera && current != eye)
		{
			// The strategist's, a drone's, a chase camera: theirs to draw, and the body is in it.
			_shoulder = false;
			ReticleBlocked = false;
			DrawBody(true);
			return;
		}

		if (InputFocus.TextEntry || InputFocus.Menu || GetTree().Paused)
		{
			// Keys are the console's or a menu's: nothing to swap shoulders with.
		}
		else if (Input.IsActionJustPressed("shoulder_swap"))
		{
			_side = -_side;
		}

		float dt = (float)delta;
		FollowPivot(dt);

		bool aiming = LocalAim.TryRead(out AimStats stats, out float progress);
		if (!aiming)
		{
			progress = 0f;
		}

		bool mounted = EmplacementManager.Instance is { } emplacements
			&& emplacements.TryMounted(_character.PeerId, out _);
		if (_character.IsSeated || mounted || (aiming && ThirdPerson.AtEyepiece(stats, progress)))
		{
			if (eye != null && !eye.Current)
			{
				eye.Current = true;
			}

			_shoulder = false;
			DrawBody(false);
			return;
		}

		ViewAngles(out float yaw, out float pitch);
		float fly = aiming ? ThirdPerson.FlyIn(stats, progress) : 0f;

		// The shoulder camera, flown towards the eye — and turned towards the look the body
		// carries — over a telescopic optic's raise, so the cut to the eyepiece is not a jump.
		Vector3 pivot = DrawnPivot();
		Vector3 shoulder = pivot + _shoulderOffset;
		Vector3 cameraAt = shoulder - (Aim.Direction(yaw, pitch) * _boom);
		if (fly > 0f && eye != null)
		{
			cameraAt = cameraAt.Lerp(eye.GlobalPosition, fly);
			yaw += Mathf.AngleDifference(yaw, _character.Yaw) * fly;
			pitch = Mathf.Lerp(pitch, _character.Pitch, fly);
		}

		// The kick holds the view off the aim as the eye's does (AimZoom.Kick): the reticle is
		// where the next round goes.
		float kickPitch = 0f;
		float kickYaw = 0f;
		CombatManager.Instance?.Local?.EquippedKick(NetworkManager.Instance?.Tick ?? 0u, out kickPitch, out kickYaw);

		Camera.GlobalTransform = new Transform3D(
			Basis.FromEuler(new Vector3(Mathf.Clamp(pitch + kickPitch, -1.55f, 1.55f), yaw + kickYaw, 0f)), cameraAt);
		Camera.Fov = aiming && progress > 0f ? Ads.FovDegrees(_hipFovDegrees, stats, progress) : _hipFovDegrees;

		if (!Camera.Current)
		{
			Camera.Current = true;
		}

		_shoulder = true;
		DrawBody(true);
	}

	/// <summary>The look the camera follows: the sampler's, or the body's where there is no sampler.</summary>
	private void ViewAngles(out float yaw, out float pitch)
	{
		if (LocalInputSampler.HasView)
		{
			yaw = LocalInputSampler.ViewYaw;
			pitch = LocalInputSampler.ViewPitch;
			return;
		}

		yaw = _character.Yaw;
		pitch = _character.Pitch;
	}

	/// <summary>
	/// The camera for a look from <paramref name="pivot"/>: the shoulder — beside and above the
	/// pivot, on the side the player chose or the side a high wall's edge is on — swept out from
	/// the pivot, then the boom swept back from it.
	/// </summary>
	private Vector3 CameraAt(PhysicsDirectSpaceState3D space, Vector3 pivot, float yaw, float pitch,
		out Vector3 shoulderOffset, out float boom)
	{
		Vector3 shoulder = Sweep(space, pivot, ThirdPerson.Shoulder(pivot, yaw, Side(yaw)));
		Vector3 back = ThirdPerson.CameraAt(shoulder, yaw, pitch, ThirdPerson.BoomMeters);
		Vector3 cameraAt = Sweep(space, shoulder, back);
		shoulderOffset = shoulder - pivot;
		boom = shoulder.DistanceTo(cameraAt);
		return cameraAt;
	}

	/// <summary>The shoulder the camera is over: the end of high cover that can be leaned out of, else the player's choice.</summary>
	private int Side(float yaw)
	{
		CoverContact cover = _character.Cover;
		int edge = cover.IsHigh && cover.Attached ? PlayerCover.LeanSide(cover, yaw) : 0;
		return edge != 0 ? edge : _side;
	}

	/// <summary>The pivot as the simulation has the body now: the eyes of the capsule, raised over a low wall in cover, carried by a lean.</summary>
	private Vector3 Pivot() => _character.SimPosition + (Vector3.Up * PivotHeight()) + _character.Lean;

	/// <summary>The pivot as the render frame draws the body: its drawn origin, the height and the lean followed smoothly.</summary>
	private Vector3 DrawnPivot() => _drawnOrigin + (Vector3.Up * _height) + _lean;

	private void FollowPivot(float dt)
	{
		Vector3 origin = _character.GlobalPosition;
		float height = PivotHeight();
		Vector3 lean = _character.Lean;
		if (!_placed || origin.DistanceTo(_drawnOrigin) > SnapMeters)
		{
			_height = height;
			_lean = lean;
			_placed = true;
		}
		else
		{
			_height = Mathf.Lerp(_height, height, 1f - Mathf.Exp(-HeightFollowRate * dt));
			_lean = _lean.Lerp(lean, 1f - Mathf.Exp(-LeanFollowRate * dt));
		}

		_drawnOrigin = origin;
	}

	/// <summary>
	/// Above the body's origin: the capsule's top less a head, or over the top of a low wall it is
	/// crouched behind. Measured up from the capsule's lowest point — the floor under a body on it,
	/// which a crouch lifts the origin off — so it follows the capsule the simulation has, and not
	/// the eye camera's node, which the animations place (docs/VIEWMODELS.md §7).
	/// </summary>
	private float PivotHeight()
	{
		float feet = 0f;
		float tall = 2f;
		if (_capsule is { Shape: CapsuleShape3D capsule })
		{
			feet = _capsule.Position.Y - (capsule.Height * 0.5f);
			tall = capsule.Height;
		}

		float head = tall - HeadBelowTopMeters;
		CoverContact cover = _character.Cover;
		if (cover.IsLow)
		{
			head = Mathf.Max(head, cover.TopMeters + OverCoverMeters);
		}

		return feet + head;
	}

	/// <summary>What the reticle covers: the first thing along the camera's line from the body on, or a point far down it.</summary>
	private Vector3 AimPoint(PhysicsDirectSpaceState3D space, Vector3 start, Vector3 forward)
	{
		_ray ??= new PhysicsRayQueryParameters3D
		{
			CollisionMask = CollisionLayers.World | CollisionLayers.Players | CollisionLayers.Units
				| CollisionLayers.Vehicles,
			Exclude = _exclude,
		};
		_ray.From = start;
		_ray.To = start + (forward * ThirdPerson.FarMeters);
		Godot.Collections.Dictionary hit = space.IntersectRay(_ray);
		return hit.Count > 0 ? hit["position"].AsVector3() : _ray.To;
	}

	private bool WorldBetween(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
	{
		// One query kept, as the others are: this runs on every physics frame.
		_worldRay ??= new PhysicsRayQueryParameters3D { CollisionMask = CollisionLayers.World };
		_worldRay.From = from;
		_worldRay.To = to;
		return space.IntersectRay(_worldRay).Count > 0;
	}

	/// <summary>A sphere the camera's size moved from <paramref name="from"/> towards <paramref name="to"/>, as far as it goes clear.</summary>
	private Vector3 Sweep(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
	{
		Vector3 motion = to - from;
		if (space == null || motion.LengthSquared() < 1e-8f)
		{
			return to;
		}

		_sphere ??= new SphereShape3D { Radius = ThirdPerson.CameraRadiusMeters };
		_sweep ??= new PhysicsShapeQueryParameters3D
		{
			Shape = _sphere,
			CollisionMask = CollisionLayers.World | CollisionLayers.Vehicles,
		};
		_sweep.Transform = new Transform3D(Basis.Identity, from);
		_sweep.Motion = motion;
		float[] fractions = space.CastMotion(_sweep);
		float safe = fractions.Length > 0 ? Mathf.Clamp(fractions[0], 0f, 1f) : 1f;
		return from + (motion * safe);
	}

	private void DrawBody(bool drawn)
	{
		if (_bodyDrawn == drawn)
		{
			return;
		}

		_bodyDrawn = drawn;
		_character.SetLocalBodyDrawn(drawn);
	}
}
