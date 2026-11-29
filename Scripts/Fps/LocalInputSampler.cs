using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// The one place the simulation is allowed to touch the <c>Input</c> singleton:
/// the boundary where device state becomes an <see cref="InputFrame"/>
/// (docs/NETCODE.md §3.1). Everything downstream — prediction, replay, the
/// server — works from the recorded frames alone.
///
/// The combat buttons M1 reserved on the wire (fire, aim, reload, melee) are
/// sampled from M2 on, the use bit from M5, when heavy guns gave it something
/// to mean (docs/IMPLEMENTATION_PLAN.md §M5), and the grenade bit since hand
/// grenades (docs/NETCODE.md §10.9); nothing else about the boundary changed.
///
/// Look angles are accumulated here and sent as absolute, already-quantized
/// values. Absolute, because replaying a delta would apply it again; quantized,
/// because the client must predict with exactly the angle the server will
/// simulate.
/// </summary>
public partial class LocalInputSampler : Node
{
	/// <summary>
	/// Radians per pixel of mouse motion, per tick. The pre-M1 controller turned by
	/// (delta × sensitivity × frame time), so turn rate depended on framerate;
	/// scaling by the fixed tick delta keeps the tuned feel and drops the
	/// dependency.
	/// </summary>
	[Export]
	public float MouseSensitivity = 0.1f;

	public float Yaw { get; private set; }

	public float Pitch { get; private set; }

	/// <summary>Mouse motion accumulated since the last sample, in pixels.</summary>
	private Vector2 _mouseDelta;

	/// <summary>
	/// Buttons still down from while the game was not listening — the key that closed a
	/// panel — kept out of the frames until they are let go.
	/// </summary>
	private ButtonLatch _latch;

	private bool _enabled;

	/// <summary>The driven 4x4's heading at the last sample, while there was one (docs/GROUND_VEHICLES.md §8.4).</summary>
	private float _hullYaw;

	private bool _followingHull;

	public override void _Ready()
	{
		// A dedicated server has no device to sample and no window to capture.
		_enabled = !Bootstrap.IsDedicatedServer;
		SetProcessUnhandledInput(_enabled);

		// Motion has to keep accumulating while the tree is paused so that unpausing
		// does not deliver a frame's worth of backlog as one enormous turn.
		ProcessMode = ProcessModeEnum.Always;
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventMouseMotion motion && Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			_mouseDelta += motion.Relative;
		}
	}

	/// <summary>Points the sampler at a character's spawn orientation.</summary>
	public void Align(float yaw, float pitch)
	{
		Yaw = yaw;
		Pitch = pitch;
		_mouseDelta = Vector2.Zero;
	}

	public InputFrame Sample(uint tick)
	{
		// Driving the 4x4, the look turns with the truck, so the chase camera stays behind
		// it however the player steers: the hull's turn since the last sample is added to
		// the yaw before the mouse's. The device end of the boundary, as the zoom's scale
		// is — the truck's step never reads the look (docs/GROUND_VEHICLES.md §8.4).
		if (CrewSeatView.TryDrivenHullYaw(out float hullYaw))
		{
			if (_followingHull)
			{
				Yaw += Mathf.AngleDifference(_hullYaw, hullYaw);
			}

			_hullYaw = hullYaw;
			_followingHull = true;
		}
		else
		{
			_followingHull = false;
		}

		// Paused means neutral input, not "no input frame": the server keeps
		// simulating either way, and a missing frame reads to it as packet loss. The
		// console counts as paused for the same reason it counts as anything: the
		// keys are being typed at a text box, and Input.IsActionPressed cannot tell
		// (Scripts/Core/InputFocus.cs). The loadout panel counts too: it holds the
		// player still while its keys mean panel things (docs/LOADOUT.md L-D12).
		if (!_enabled || GetTree().Paused || InputFocus.TextEntry || InputFocus.Menu)
		{
			_mouseDelta = Vector2.Zero;
			_latch.Away();
			return InputFrame.Create(tick, 0f, 0f, Yaw, Pitch, InputButtons.None);
		}

		// Zoom and turn rate move together (Ads.LookScale): sampled at the hip's
		// radians per pixel, a four-power scope sweeps four times as much of what the
		// player can see, which makes the magnification worse than useless. This is
		// the device end of the boundary and the right side of it — what the
		// simulation gets is still an absolute, quantized angle, and the sights the
		// scale comes from were themselves advanced from a recorded frame.
		float lookScale = LocalAim.LookScale;

		Yaw -= _mouseDelta.X * MouseSensitivity * lookScale * SimConfig.TickDelta;
		Pitch = Mathf.Clamp(Pitch - (_mouseDelta.Y * MouseSensitivity * lookScale * SimConfig.TickDelta),
			-Quantize.HalfPi, Quantize.HalfPi);
		_mouseDelta = Vector2.Zero;

		Vector2 axes = Input.GetVector("move_left", "move_right", "move_forward", "move_backward");

		InputButtons buttons = InputButtons.None;
		if (Input.IsActionPressed("jump")) { buttons |= InputButtons.Jump; }
		if (Input.IsActionPressed("crouch")) { buttons |= InputButtons.Crouch; }
		if (Input.IsActionPressed("sprint")) { buttons |= InputButtons.Sprint; }
		if (Input.IsActionPressed("fire")) { buttons |= InputButtons.Fire; }
		if (Input.IsActionPressed("aim")) { buttons |= InputButtons.Ads; }
		if (Input.IsActionPressed("reload")) { buttons |= InputButtons.Reload; }
		if (Input.IsActionPressed("melee")) { buttons |= InputButtons.Melee; }
		if (Input.IsActionPressed("use")) { buttons |= InputButtons.Use; }
		if (Input.IsActionPressed("weapon_melee")) { buttons |= InputButtons.Weapon1; }
		if (Input.IsActionPressed("weapon_sidearm")) { buttons |= InputButtons.Weapon2; }
		if (Input.IsActionPressed("weapon_large")) { buttons |= InputButtons.Weapon3; }
		if (Input.IsActionPressed("throw_grenade")) { buttons |= InputButtons.Grenade; }
		if (Input.IsActionPressed("fpv_drone")) { buttons |= InputButtons.Drone; }
		if (Input.IsActionPressed("fire_mode")) { buttons |= InputButtons.FireMode; }

		// What was pressed for the menu that just closed stays the menu's until it is
		// let go: otherwise the E that closed the locker's panel would be a use tap that
		// opens it again.
		buttons = _latch.Filter(buttons);

		InputFrame frame = InputFrame.Create(tick, axes.X, axes.Y, Yaw, Pitch, buttons);

		// Predict with the quantized angles, not the raw ones: otherwise every tick
		// mispredicts by the rounding error.
		Yaw = frame.YawRadians;
		Pitch = frame.PitchRadians;
		return frame;
	}
}
