using Gdpyr.Core;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// The first-person camera, plus what a weapon does to it: a scope narrows the field of
/// view while the sights are up (<see cref="Ads"/>), and a build's kick holds the view off
/// the aim by the offset its next round would leave at (docs/LOADOUT_V2.md LR-D16, D40):
/// the player sees where it goes and pulls down against it.
///
/// Rendering-only work on the render frame, like the viewmodel's sway and the
/// correction offset the character is drawn with (docs/NETCODE.md §3.1). Nothing
/// here feeds the simulation — the progress it reads was advanced by the
/// simulation from the recorded input frame — and nothing here is anyone else's
/// business: a player's own optic is not on the wire and not on anybody else's
/// screen.
///
/// The hip field of view is whatever the scene was authored with, captured once.
/// While the sights are down this script does not touch <see cref="Camera3D.Fov"/>
/// at all, which is what leaves the slide animation's FOV kick alone; it writes
/// the hip value back exactly once on the way down so that a raise interrupted
/// part-way cannot leave the camera a fraction of a degree off.
/// </summary>
public partial class AimZoom : Camera3D
{
	/// <summary>The steepest the kicked view is drawn at, as <see cref="Recoil.Apply"/> clamps a kicked shot.</summary>
	private const float KickedPitchLimit = 1.55f;

	private float _hipFovDegrees = 75f;
	private bool _zoomed;
	private bool _kicked;
	private fps_controller _character;

	public override void _Ready()
	{
		_hipFovDegrees = Fov;

		// One camera per process draws a first-person view, and a dedicated server
		// draws none (docs/DEPLOYMENT.md §2). Every other character's camera is in the
		// tree and is not current; it has no sights of its own to answer for.
		_character = OwningCharacter();
		SetProcess(!Bootstrap.IsDedicatedServer && _character is { IsLocalPlayer: true });
	}

	public override void _Process(double delta)
	{
		Kick();
		Zoom();
	}

	/// <summary>
	/// The view turned by the equipped weapon's kick at the last simulated tick
	/// (<see cref="PlayerCombat.EquippedKick"/>): what the simulation added to the shot it
	/// fires next, not the input's look, which the character's own pitch keeps — so the
	/// look the player sends stays theirs, and pulling down is what brings the view back.
	/// The character writes the unkicked view each tick it simulates; this redraws it kicked
	/// on every frame, and once more unkicked when the kick has come back.
	/// </summary>
	private void Kick()
	{
		PlayerCombat local = CombatManager.Instance?.Local;
		float pitch = 0f;
		float yaw = 0f;
		local?.EquippedKick(NetworkManager.Instance?.Tick ?? 0u, out pitch, out yaw);

		bool kicked = pitch != 0f || yaw != 0f;
		if (!kicked && !_kicked)
		{
			return;
		}

		_kicked = kicked;
		float drawn = Mathf.Clamp((_character?.Pitch ?? 0f) + pitch, -KickedPitchLimit, KickedPitchLimit);
		Basis = Basis.FromEuler(new Vector3(drawn, yaw, 0f));
	}

	private void Zoom()
	{
		if (!LocalAim.TryRead(out AimStats stats, out float progress) || progress <= 0f)
		{
			if (_zoomed)
			{
				Fov = _hipFovDegrees;
				_zoomed = false;
			}
			return;
		}

		_zoomed = true;
		Fov = Ads.FovDegrees(_hipFovDegrees, stats, progress);
	}

	/// <summary>
	/// The character this camera belongs to. Walked rather than exported because the
	/// camera sits under a controller node the crouch and slide animations move, and
	/// a node path would have to be kept in step with that.
	/// </summary>
	private fps_controller OwningCharacter()
	{
		for (Node node = GetParent(); node != null; node = node.GetParent())
		{
			if (node is fps_controller character)
			{
				return character;
			}
		}
		return null;
	}
}
