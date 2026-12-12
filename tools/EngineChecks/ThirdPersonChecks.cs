using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The view over the shoulder and cover in the game (docs/THIRD_PERSON.md §7), run by
/// <c>scripts/third-person-checks.sh</c> on a copy of the tree with this file added as an
/// autoload; not part of the game.
///
/// Every process builds the same range, out of the way above the map: a floor, a long high wall
/// with free ends, a low wall, a block near and a backstop far.
///
/// listen: a listen host at <c>--fixed-fps 60</c>, its own player through the input map. The
/// shoulder camera draws, behind and to the right, the body whole and the viewmodel put away; the
/// look the frames carry goes from the shot origin through the point under the reticle, near and
/// far; the shoulder swaps; a wall behind shortens the boom; a reflex zooms the view a little and
/// keeps it over the shoulder; a scope flies the camera to the eye and cuts to the eye camera, the
/// look carried over the cut. Cover: the key slides the body to a wall and holds it there; in the
/// middle of a high wall the trigger and the throw are dead; along it to its end, a lean out past
/// it with the aim held, the eye and the hitbox carried out, and blind rounds from past its end;
/// behind a low wall a crouch, the aim held stands up over it, blind rounds and a grenade from over
/// its top; the key again and a walk away leave it. The console's <c>thirdperson</c> turns the
/// view to the eye and back. With <c>TP_SHOTS</c> and a display: screenshots.
///
/// server, client: a dedicated server puts a client's player in front of the long wall near its
/// end; the client takes cover, leans out, fires blind, walks along it and leaves it, predicted;
/// the server has the player where the client does, in the state it does, and the corrections
/// are counted.
///
/// One line per fact, <c>PASS</c> or <c>FAIL</c>, and <c>[checks] measured …</c> lines; the
/// process exits with the number of its facts that failed.
/// </summary>
public partial class ThirdPersonChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>The range's floor, high above the map [m].</summary>
	private static readonly Vector3 O = new(0f, 60f, 0f);

	/// <summary>The long high wall: 12 m along x, 3 m high, its face at z = −5.8 towards +z, its ends at x = ±6.</summary>
	private static readonly Vector3 LongWallCenter = O + new Vector3(0f, 1.5f, -6f);

	private static readonly Vector3 LongWallSize = new(12f, 3f, 0.4f);

	/// <summary>The low wall: 4 m along x, 1 m high, its face at z = −5.8 towards +z.</summary>
	private static readonly Vector3 LowWallCenter = O + new Vector3(14f, 0.5f, -6f);

	private static readonly Vector3 LowWallSize = new(4f, 1f, 0.4f);

	private const float FaceZ = -5.8f;
	private const float LowTop = 1f;

	private string _role;
	private string _dir;
	private string _shots;
	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;

	public override void _Ready()
	{
		_role = System.Environment.GetEnvironmentVariable("TP_CHECK");
		_dir = System.Environment.GetEnvironmentVariable("TP_DIR");
		_shots = System.Environment.GetEnvironmentVariable("TP_SHOTS");
		_run = _role switch
		{
			"listen" => Listen(),
			"server" when !string.IsNullOrEmpty(_dir) => Server(),
			"client" when !string.IsNullOrEmpty(_dir) => Client(),
			_ => null,
		};

		if (_run == null)
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		BuildRange();
		GD.Print($"[checks] third-person check: {_role}");
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = _run.MoveNext();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			ReleaseAll();
			GD.Print($"[checks] {_role}: {_facts - _failures} of {_facts} facts hold");
			Mark($"finished-{_role}");
			SetPhysicsProcess(false);
			LetGo();
			GetTree().Quit(_failures);
		}
	}

	/// <summary>
	/// The range freed, and every C# object already let go of finalized, before the quit, while
	/// the runtime is there to take them: one finalized after it has gone aborts the process as
	/// it exits (docs/LEVEL_EDITOR.md, "crashes as it exits").
	/// </summary>
	private void LetGo()
	{
		foreach (Node child in GetChildren())
		{
			child.Free();
		}

		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
	}

	// ---- plumbing ----------------------------------------------------------------------

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} {_role}: {what}");
	}

	private void Measured(string what) => GD.Print($"[checks] measured {_role}: {what}");

	private static string F(float v, string format = "0.00") => v.ToString(format, CultureInfo.InvariantCulture);

	private static string V(Vector3 v) => $"({F(v.X)}, {F(v.Y)}, {F(v.Z)})";

	private void Mark(string name, string content = "")
	{
		if (!string.IsNullOrEmpty(_dir))
		{
			File.WriteAllText(Path.Combine(_dir, name), content);
		}
	}

	private bool Has(string name) => File.Exists(Path.Combine(_dir, name));

	private string Read(string name) => File.ReadAllText(Path.Combine(_dir, name));

	private static IEnumerable<bool> Wait(int ticks)
	{
		for (int i = 0; i < ticks; i++)
		{
			yield return true;
		}
	}

	private IEnumerable<bool> Until(Func<bool> condition, int maxTicks)
	{
		_timedOut = false;
		int n = 0;
		while (!condition())
		{
			if (n++ >= maxTicks)
			{
				_timedOut = true;
				yield break;
			}

			yield return true;
		}
	}

	private static readonly string[] Actions =
	{
		"move_forward", "move_backward", "move_left", "move_right", "jump", "aim", "fire", "cover", "throw_grenade",
		"shoulder_swap", "crouch",
	};

	private static void ReleaseAll()
	{
		foreach (string action in Actions)
		{
			Input.ActionRelease(action);
		}
	}

	private static IEnumerable<bool> Tap(string action)
	{
		Input.ActionPress(action);
		foreach (bool _ in Wait(4)) yield return true;
		Input.ActionRelease(action);
		foreach (bool _ in Wait(2)) yield return true;
	}

	private static LocalInputSampler Sampler => PlayerManager.Instance.GetNode<LocalInputSampler>("LocalInputSampler");

	private static float YawAlong(Vector3 direction)
	{
		Aim.Angles(new Vector3(direction.X, 0f, direction.Z), out float yaw, out _);
		return yaw;
	}

	private static void Face(Vector3 direction, float pitch = 0f) => Sampler.Align(YawAlong(direction), pitch);

	private static void Put(fps_controller me, Vector3 at, Vector3 facing)
	{
		ReleaseAll();
		float yaw = YawAlong(facing);
		me.Teleport(new Transform3D(new Basis(Vector3.Up, yaw), at));
		Sampler.Align(yaw, 0f);
	}

	private IEnumerable<bool> Onto(Team team)
	{
		while (!Session.InGame || CombatManager.Instance?.Local?.Character == null)
		{
			yield return true;
		}

		foreach (bool _ in Wait(30)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		if (local.AwaitingRole || local.Team != team)
		{
			CombatManager.Instance.RequestTeam(team);
		}

		foreach (bool _ in Until(() => local.IsAlive && local.Team == team, 20 * Second)) yield return true;
	}

	/// <summary>Saves what the screen shows, when there is a display and somewhere to put it.</summary>
	private void Shot(string name)
	{
		if (string.IsNullOrEmpty(_shots) || DisplayServer.GetName() == "headless")
		{
			return;
		}

		Image image = GetViewport().GetTexture()?.GetImage();
		if (image == null || image.IsEmpty())
		{
			Measured($"no picture for {name}");
			return;
		}

		string path = Path.Combine(_shots, $"{name}.png");
		image.SavePng(path);
		Measured($"saved {path}");
	}

	/// <summary>The range: static boxes on the world layer, under this node, so in the world every ray and the body see.</summary>
	private void BuildRange()
	{
		Box("RangeFloor", O + new Vector3(0f, -0.5f, 0f), new Vector3(60f, 1f, 60f), new Color(0.45f, 0.45f, 0.42f));
		Box("RangeLongWall", LongWallCenter, LongWallSize, new Color(0.62f, 0.55f, 0.45f));
		Box("RangeLowWall", LowWallCenter, LowWallSize, new Color(0.55f, 0.6f, 0.5f));
		Box("RangeNear", O + new Vector3(-10f, 1f, 4f), new Vector3(2f, 2f, 0.4f), new Color(0.5f, 0.5f, 0.65f));
		Box("RangeBackstop", O + new Vector3(0f, 3f, 20f), new Vector3(40f, 6f, 0.4f), new Color(0.6f, 0.6f, 0.6f));
	}

	private void Box(string name, Vector3 center, Vector3 size, Color color)
	{
		var body = new StaticBody3D { Name = name, CollisionLayer = CollisionLayers.World, CollisionMask = 0 };
		body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
		body.AddChild(new MeshInstance3D
		{
			Mesh = new BoxMesh { Size = size },
			MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
		});
		AddChild(body);
		body.GlobalPosition = center;
	}

	private static Camera3D ShoulderCamera => ThirdPersonView.Local?.Camera;

	private static Node3D WeaponRig(fps_controller me) => me.GetNodeOrNull<Node3D>("CameraController/Camera3D/WeaponRig");

	private static CanvasItem ReticleOf(fps_controller me) => me.GetNodeOrNull<CanvasItem>("UserInterface/Reticle");

	/// <summary>Whether every mesh of the body is drawn with <paramref name="setting"/>.</summary>
	private static bool BodyCasts(fps_controller me, GeometryInstance3D.ShadowCastingSetting setting, out int meshes)
	{
		meshes = 0;
		if (me.Humanoid == null)
		{
			return false;
		}

		foreach (Node node in me.Humanoid.FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			if (node is MeshInstance3D { Mesh: not null } mesh && !mesh.IsQueuedForDeletion())
			{
				meshes++;
				if (mesh.CastShadow != setting)
				{
					return false;
				}
			}
		}

		return meshes > 0;
	}

	/// <summary>The camera's place off the body's origin: back along the look, across it, and up [m].</summary>
	private static void CameraOffset(fps_controller me, out float back, out float across, out float up)
	{
		Camera3D camera = ShoulderCamera;
		Vector3 rel = camera.GlobalPosition - me.GlobalPosition;
		float yaw = LocalInputSampler.ViewYaw;
		Vector3 forward = Aim.Direction(yaw, 0f);
		back = -rel.Dot(forward);
		across = rel.Dot(ThirdPerson.Right(yaw));
		up = rel.Y;
	}

	/// <summary>Where the middle of the shoulder camera's picture falls on the world, or null.</summary>
	private Vector3? UnderReticle()
	{
		Camera3D camera = ShoulderCamera;
		PhysicsDirectSpaceState3D space = camera?.GetWorld3D()?.DirectSpaceState;
		if (space == null)
		{
			return null;
		}

		Vector3 from = camera.GlobalPosition;
		Vector3 to = from + (-camera.GlobalBasis.Z * 200f);
		var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.World);
		Godot.Collections.Dictionary hit = space.IntersectRay(query);
		return hit.Count > 0 ? hit["position"].AsVector3() : null;
	}

	/// <summary>How far <paramref name="point"/> is off the line a round would leave down: from the shot origin along the look.</summary>
	private static float OffTheLook(fps_controller me, Vector3 point)
	{
		Vector3 origin = me.ShotOrigin;
		Vector3 direction = me.AimDirection;
		Vector3 to = point - origin;
		return (to - (direction * to.Dot(direction))).Length();
	}

	private static float AngleBetween(Vector3 a, Vector3 b) => Mathf.RadToDeg(a.Normalized().AngleTo(b.Normalized()));

	// ---- listen --------------------------------------------------------------------------

	private IEnumerator<bool> Listen()
	{
		foreach (bool _ in Onto(Team.GroundForce)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		Fact(!_timedOut && local.IsAlive, "the listen host's player is alive on the ground force");
		fps_controller me = local.Character;
		if (_timedOut || me == null)
		{
			yield break;
		}

		local.Equip(WeaponCatalog.DefaultLoadout);
		local.Slot = SimConfig.LargeSlot;
		foreach (bool _ in Wait(20)) yield return true;

		foreach (bool _ in Camera(local, me)) yield return true;
		foreach (bool _ in Sights(local, me)) yield return true;
		foreach (bool _ in HighCover(local, me)) yield return true;
		foreach (bool _ in LowCover(local, me)) yield return true;
		foreach (bool _ in Console(me)) yield return true;
	}

	private IEnumerable<bool> Camera(PlayerCombat local, fps_controller me)
	{
		Put(me, O + new Vector3(0f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(2 * Second)) yield return true;

		Camera3D camera = ShoulderCamera;
		Fact(camera != null && camera.Current && ThirdPersonView.DrawsFromShoulder,
			"the shoulder camera is the one drawing");
		bool drawn = BodyCasts(me, GeometryInstance3D.ShadowCastingSetting.On, out int meshes);
		Fact(drawn && WeaponRig(me) is { Visible: false },
			$"the body is drawn whole ({meshes} meshes) and the viewmodel is put away");
		if (camera == null)
		{
			yield break;
		}

		CameraOffset(me, out float back, out float across, out float up);
		Fact(Mathf.Abs(back - ThirdPerson.BoomMeters) < 0.1f && Mathf.Abs(across - ThirdPerson.ShoulderMeters) < 0.05f
			&& Mathf.Abs(up - (2f - 0.3f + ThirdPerson.RiseMeters)) < 0.1f,
			$"it is {F(back)} m behind the body, {F(across)} m to its right and {F(up)} m up");
		Shot("over-the-shoulder");

		// Far: the backstop, 19.8 m out.
		foreach (bool _ in Wait(10)) yield return true;
		Vector3? far = UnderReticle();
		float farMiss = far is { } f ? OffTheLook(me, f) : float.NaN;
		float farTurn = AngleBetween(me.AimDirection, -camera.GlobalBasis.Z);
		Fact(far.HasValue && farMiss < 0.03f && farTurn > 0.5f,
			$"far: the look the frames carry goes from the shot origin through the point under the reticle"
			+ $" ({F(farMiss * 100f, "0.0")} cm off it, {F(farTurn)}° off the camera's look) at {(far.HasValue ? V(far.Value) : "nothing")}");

		// Near: a block 3.8 m out.
		Put(me, O + new Vector3(-10f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(Second)) yield return true;
		Vector3? near = UnderReticle();
		float nearMiss = near is { } n ? OffTheLook(me, n) : float.NaN;
		float nearTurn = AngleBetween(me.AimDirection, -camera.GlobalBasis.Z);
		Fact(near.HasValue && nearMiss < 0.03f && nearTurn > farTurn,
			$"near: through the point under the reticle too ({F(nearMiss * 100f, "0.0")} cm off it, {F(nearTurn)}° off the"
			+ $" camera's look) at {(near.HasValue ? V(near.Value) : "nothing")}");
		Fact(!ThirdPersonView.ReticleBlocked, "nothing between the shot origin and the block: the reticle is not marked blocked");

		// The shoulder swaps, and swaps back.
		Put(me, O + new Vector3(0f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(Second)) yield return true;
		foreach (bool _ in Tap("shoulder_swap")) yield return true;
		foreach (bool _ in Wait(Second / 2)) yield return true;
		CameraOffset(me, out _, out float left, out _);
		foreach (bool _ in Tap("shoulder_swap")) yield return true;
		foreach (bool _ in Wait(Second / 2)) yield return true;
		CameraOffset(me, out _, out float right, out _);
		Fact(Mathf.Abs(left + ThirdPerson.ShoulderMeters) < 0.05f && Mathf.Abs(right - ThirdPerson.ShoulderMeters) < 0.05f,
			$"the shoulder key swaps it to the left ({F(left)} m) and back ({F(right)} m)");

		// A wall 0.8 m behind: the boom stops short of it.
		Put(me, O + new Vector3(0f, 0.05f, FaceZ + 0.8f), Vector3.Back);
		foreach (bool _ in Wait(Second / 2)) yield return true;
		CameraOffset(me, out float shortBack, out _, out _);
		float cameraZ = camera.GlobalPosition.Z;
		Fact(cameraZ > FaceZ + 0.1f && shortBack < 1.2f,
			$"with a wall 0.8 m behind the boom stops short of it: {F(shortBack)} m back, {F(cameraZ - FaceZ)} m off the wall");
		Shot("wall-behind");

		Put(me, O + new Vector3(0f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(2 * Second)) yield return true;
		CameraOffset(me, out float grown, out _, out _);
		Fact(Mathf.Abs(grown - ThirdPerson.BoomMeters) < 0.1f, $"clear of it, the boom grows back: {F(grown)} m");
	}

	private IEnumerable<bool> Sights(PlayerCombat local, fps_controller me)
	{
		Put(me, O + new Vector3(0f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(Second)) yield return true;
		Camera3D camera = ShoulderCamera;
		if (camera == null)
		{
			yield break;
		}

		float hip = camera.Fov;

		// The default build's reflex: a little zoom, over the shoulder still.
		Input.ActionPress("aim");
		foreach (bool _ in Wait(Second)) yield return true;
		bool read = LocalAim.TryRead(out AimStats stats, out float progress);
		float expected = read ? Ads.FovDegrees(hip, stats, progress) : hip;
		Fact(read && stats.Sight == AimSight.Irons && progress >= 1f && camera.Current && ThirdPersonView.DrawsFromShoulder
			&& Mathf.Abs(camera.Fov - expected) < 0.2f && camera.Fov < hip - 5f && camera.Fov > hip - 20f,
			$"a reflex raised keeps the view over the shoulder and zooms it a little: {F(hip, "0.0")}° to {F(camera.Fov, "0.0")}°"
			+ $" ({stats.Sight}, {F(progress)})");
		Fact(ReticleOf(me) is { Visible: true }, "with it raised the reticle stays up over the shoulder");
		Shot("reflex-raised");
		Input.ActionRelease("aim");
		foreach (bool _ in Wait(Second)) yield return true;
		Fact(Mathf.Abs(camera.Fov - hip) < 0.01f, $"lowered, the view is back at {F(camera.Fov, "0.0")}°");

		// Each telescopic optic: flown to the eye, cut to the eye camera, the look carried over.
		foreach ((byte optic, string name) in new[] { (PrimaryBuild.OpticMedium, "medium"), (PrimaryBuild.OpticSniper, "sniper") })
		{
			PrimaryBuild build = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
				PrimaryBuild.StockTelescoping, optic, PrimaryBuild.MagazineStandard);
			local.ApplyKit(WeaponCatalog.WithBuild(local.Loadout, build));
			local.Slot = SimConfig.LargeSlot;
			foreach (bool _ in Wait(20)) yield return true;

			float startGap = camera.GlobalPosition.DistanceTo(me.EyePosition);
			float closest = startGap;
			float yawBefore = me.Yaw;
			float pitchBefore = me.Pitch;
			float yawAtCut = float.NaN;
			float yawAfterCut = float.NaN;
			bool wasShoulder = true;
			int afterCut = -1;
			Input.ActionPress("aim");
			foreach (bool _ in Until(() =>
			{
				if (ThirdPersonView.DrawsFromShoulder)
				{
					closest = Mathf.Min(closest, camera.GlobalPosition.DistanceTo(me.EyePosition));
					yawAtCut = me.Yaw;
				}
				else if (wasShoulder)
				{
					wasShoulder = false;
					afterCut = 0;
				}

				if (afterCut >= 0 && ++afterCut == 3)
				{
					yawAfterCut = me.Yaw;
				}

				return LocalAim.TryRead(out _, out float p) && p >= 1f && afterCut > 3;
			}, 3 * Second)) yield return true;

			LocalAim.TryRead(out AimStats scoped, out _);
			Fact(!_timedOut && ThirdPerson.UsesEyepiece(scoped) && me.camera.Current && !ThirdPersonView.DrawsFromShoulder,
				$"{name} ({scoped.Sight}): raised, the eye camera draws the scope's view");
			Fact(closest < startGap * 0.6f,
				$"{name}: before the cut the shoulder camera flies towards the eye ({F(startGap)} m to {F(closest)} m)");
			Fact(BodyCasts(me, GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, out _) && WeaponRig(me) is { Visible: true },
				$"{name}: at the eyepiece the body only casts its shadow and the viewmodel is out");
			float jump = Mathf.Abs(Mathf.AngleDifference(yawAtCut, yawAfterCut));
			Measured($"{name}: the look {F(Mathf.RadToDeg(Mathf.AngleDifference(yawBefore, yawAtCut)), "0.000")}° from the"
				+ $" hip to the cut; pitch {F(Mathf.RadToDeg(me.Pitch - pitchBefore), "0.000")}°");
			Fact(jump < 0.002f, $"{name}: the look carries over the cut without a jump ({F(Mathf.RadToDeg(jump), "0.000")}°)");
			Shot($"scope-{name}");

			Input.ActionRelease("aim");
			foreach (bool _ in Until(() => ThirdPersonView.DrawsFromShoulder && camera.Current, 2 * Second)) yield return true;
			Fact(!_timedOut, $"{name}: lowered, the view is over the shoulder again");
		}

		local.ApplyKit(WeaponCatalog.DefaultLoadout);
		local.Slot = SimConfig.LargeSlot;
		foreach (bool _ in Wait(20)) yield return true;
	}

	/// <summary>Takes cover from <paramref name="at"/>, facing the wall at z = −5.8.</summary>
	private IEnumerable<bool> TakeCover(fps_controller me, Vector3 at, string what)
	{
		Put(me, at, Vector3.Forward);
		foreach (bool _ in Wait(Second / 2)) yield return true;
		Fact(CombatHud.CoverLine(CombatManager.Instance.Local) == "[C] take cover",
			$"{what}: {F(at.Z - O.Z - FaceZ)} m from the wall, the prompt offers it");

		uint start = NetworkManager.Instance.Tick;
		foreach (bool _ in Tap("cover")) yield return true;
		foreach (bool _ in Until(() => me.InCover && me.Cover.Attached, Second)) yield return true;
		float seconds = (NetworkManager.Instance.Tick - start) / (float)Second;
		foreach (bool _ in Wait(10)) yield return true;
		float off = me.SimPosition.Z - (O.Z + FaceZ);
		Fact(!_timedOut && me.InCover && Mathf.Abs(off - PlayerCover.AttachMeters) < PlayerCover.AttachToleranceMeters,
			$"{what}: the cover key slides the body to the wall in {F(seconds)} s and holds it {F(off)} m off its face"
			+ $" ({me.StateName})");
	}

	private IEnumerable<bool> HighCover(PlayerCombat local, fps_controller me)
	{
		Vector3 middle = O + new Vector3(0f, 0.05f, FaceZ + 2.3f);
		foreach (bool _ in TakeCover(me, middle, "high wall")) yield return true;
		CoverContact cover = me.Cover;
		Fact(cover.IsHigh && me.CoverFire == CoverFire.Blocked && !me.CrouchedNow,
			$"in the middle of the high wall: high cover, standing, no shot ({cover.Height}, {me.CoverFire})");
		Fact(CombatHud.CoverLine(local).Contains("no shot"), $"the prompt says so: \"{CombatHud.CoverLine(local)}\"");

		int shots = local.ShotsFired;
		short ammo = local.Weapons[SimConfig.LargeSlot].Ammo;
		Input.ActionPress("fire");
		foreach (bool _ in Wait(20)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.ShotsFired == shots && local.Weapons[SimConfig.LargeSlot].Ammo == ammo,
			$"the trigger there fires nothing ({local.ShotsFired - shots} shots, {ammo} rounds kept)");
		Fact(ThirdPersonView.ReticleBlocked, "and the reticle is marked blocked");

		if (local.Grenades.Count == 0)
		{
			local.Grenades = GrenadeState.Full(2);
		}

		uint thrown = local.Grenades.Thrown;
		foreach (bool _ in Tap("throw_grenade")) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		Fact(local.Grenades.Thrown == thrown, "nor does the throw");

		Input.ActionPress("aim");
		foreach (bool _ in Wait(20)) yield return true;
		Fact(!me.IsPeeking && me.InCover, $"with no end in reach the aim does not pop out of it ({me.StateName})");
		Input.ActionRelease("aim");
		Shot("high-cover-middle");

		// Along the wall to its end, and no further.
		Input.ActionPress("move_right");
		foreach (bool _ in Wait(4 * Second)) yield return true;
		Input.ActionRelease("move_right");
		foreach (bool _ in Wait(10)) yield return true;
		float x = me.SimPosition.X - O.X;
		cover = me.Cover;
		Fact(me.InCover && cover.Attached && x > 5.3f && x < 6f - 0.3f,
			$"along it the body goes to its end and stops at x = {F(x)} (the end at 6), still in cover ({me.StateName})");
		Fact(cover.EdgeRight && me.CoverFire == CoverFire.Blind && PlayerCover.LeanSide(cover, me.Yaw) == 1,
			$"at the end: an edge to lean out of, blind fire ({me.CoverFire}, lean room {F(cover.LeanClearRight)} m)");

		// Popped out: leaned past the end, the eye and the hitbox with it.
		Vector3 eye = me.EyePosition;
		Vector3 hit = (me.Hitbox.Bottom + me.Hitbox.Top) * 0.5f;
		Input.ActionPress("aim");
		foreach (bool _ in Until(() => me.IsPeeking && me.Lean != Vector3.Zero, Second)) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		Vector3 lean = me.Lean;
		Vector3 eyeMoved = me.EyePosition - eye;
		Vector3 hitMoved = ((me.Hitbox.Bottom + me.Hitbox.Top) * 0.5f) - hit;
		Fact(!_timedOut && Mathf.Abs(lean.X - PlayerCover.LeanMeters) < 0.02f && Mathf.Abs(lean.Z) < 0.01f,
			$"the aim held leans it out past the end: {V(lean)} ({me.StateName})");
		Fact(eyeMoved.DistanceTo(lean) < 0.02f && hitMoved.DistanceTo(lean) < 0.02f && me.EyePosition.X - O.X > 6f,
			$"the eye ({V(eyeMoved)}) and the hitbox ({V(hitMoved)}) go out with it, the eye past the end at x = {F(me.EyePosition.X - O.X)}");
		shots = local.ShotsFired;
		Input.ActionPress("fire");
		foreach (bool _ in Wait(10)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.ShotsFired > shots && me.CoverFire == CoverFire.Open,
			$"leaned out, it fires aimed from the eye ({local.ShotsFired - shots} shots, {me.CoverFire})");
		Shot("high-cover-lean");

		Input.ActionRelease("aim");
		foreach (bool _ in Until(() => !me.IsPeeking && me.Lean == Vector3.Zero, Second)) yield return true;
		Fact(!_timedOut && me.InCover, $"let go, it is back behind the wall, the lean gone ({me.StateName})");

		// Blind round the end.
		foreach (bool _ in Wait(10)) yield return true;
		Vector3 origin = me.ShotOrigin;
		shots = local.ShotsFired;
		Input.ActionPress("fire");
		foreach (bool _ in Wait(10)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.ShotsFired > shots && origin.X - O.X > 6.1f && Mathf.Abs(origin.Y - O.Y - PlayerCover.ShoulderMeters) < 0.05f,
			$"not aiming, the trigger fires blind round the end, from {V(origin - O)} ({local.ShotsFired - shots} shots)");

		thrown = local.Grenades.Thrown;
		Vector3 throwFrom = me.GrenadeOrigin;
		foreach (bool _ in Tap("throw_grenade")) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		Fact(local.Grenades.Thrown == thrown + 1 && throwFrom.X - O.X > 6.1f,
			$"and a grenade goes round it, from {V(throwFrom - O)}");

		// Out of it: the key again.
		foreach (bool _ in Tap("cover")) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		Fact(!me.InCover && me.Lean == Vector3.Zero, $"the cover key again leaves it ({me.StateName})");
		foreach (bool _ in Wait(4 * Second)) yield return true;
		Fact(local.IsAlive, "the grenade went off away from the body");
	}

	private IEnumerable<bool> LowCover(PlayerCombat local, fps_controller me)
	{
		Vector3 at = O + new Vector3(14f, 0.05f, FaceZ + 2.3f);
		foreach (bool _ in TakeCover(me, at, "low wall")) yield return true;
		CoverContact cover = me.Cover;
		Fact(cover.IsLow && Mathf.Abs(cover.TopMeters - LowTop) < 0.03f && me.CoverCrouched && me.CrouchedNow
			&& me.HitPose == HitPose.Crouched,
			$"behind the low wall: low cover, its top at {F(cover.TopMeters)} m, the body crouched ({me.HitPose})");
		Fact(CombatHud.CoverLine(local).StartsWith("low cover"), $"the prompt: \"{CombatHud.CoverLine(local)}\"");
		Fact(ShoulderCamera is { } camera && camera.GlobalPosition.Y - O.Y > LowTop + 0.3f,
			$"the camera looks over the wall from {F((ShoulderCamera?.GlobalPosition.Y ?? 0f) - O.Y)} m");
		Shot("low-cover");

		Vector3 origin = me.ShotOrigin;
		int shots = local.ShotsFired;
		Input.ActionPress("fire");
		foreach (bool _ in Wait(10)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.ShotsFired > shots && me.CoverFire == CoverFire.Blind
			&& Mathf.Abs(origin.Y - O.Y - (LowTop + PlayerCover.OverTopMeters)) < 0.03f && origin.Z - O.Z < FaceZ,
			$"the trigger fires blind over it, from {V(origin - O)} ({local.ShotsFired - shots} shots)");

		Input.ActionPress("aim");
		foreach (bool _ in Until(() => me.IsPeeking && !me.CrouchedNow, Second)) yield return true;
		Fact(!_timedOut && me.EyePosition.Y - O.Y > LowTop + 0.3f,
			$"the aim held stands it up over the wall, the eye at {F(me.EyePosition.Y - O.Y)} m ({me.StateName})");
		Shot("low-cover-risen");
		Input.ActionRelease("aim");
		foreach (bool _ in Until(() => !me.IsPeeking && me.CoverCrouched, Second)) yield return true;
		Fact(!_timedOut, $"let go, it crouches behind it again ({me.StateName})");

		if (local.Grenades.Count == 0)
		{
			local.Grenades = GrenadeState.Full(1);
		}

		foreach (bool _ in Wait(Second)) yield return true;
		uint thrown = local.Grenades.Thrown;
		Vector3 throwFrom = me.GrenadeOrigin;
		foreach (bool _ in Tap("throw_grenade")) yield return true;
		foreach (bool _ in Wait(10)) yield return true;
		Fact(local.Grenades.Thrown == thrown + 1
			&& Mathf.Abs(throwFrom.Y - O.Y - (LowTop + PlayerCover.ThrowOverTopMeters)) < 0.03f,
			$"a grenade goes over its top, from {V(throwFrom - O)}");

		// A walk squarely away leaves it.
		Input.ActionPress("move_backward");
		foreach (bool _ in Until(() => !me.InCover, Second)) yield return true;
		Input.ActionRelease("move_backward");
		Fact(!_timedOut, $"walking away from the wall leaves it ({me.StateName})");
		foreach (bool _ in Wait(4 * Second)) yield return true;
		Fact(local.IsAlive, "the grenade went off away from the body");
	}

	private IEnumerable<bool> Console(fps_controller me)
	{
		Put(me, O + new Vector3(0f, 0.05f, 0f), Vector3.Back);
		foreach (bool _ in Wait(Second / 2)) yield return true;
		ThirdPersonView.SetEnabled(false);
		foreach (bool _ in Wait(10)) yield return true;
		Fact(me.camera.Current && !ThirdPersonView.DrawsFromShoulder
			&& BodyCasts(me, GeometryInstance3D.ShadowCastingSetting.ShadowsOnly, out _) && WeaponRig(me) is { Visible: true },
			"thirdperson off: the eye camera draws, the body only casts its shadow, the viewmodel is out");
		Shot("first-person");
		ThirdPersonView.SetEnabled(true);
		foreach (bool _ in Wait(10)) yield return true;
		Fact(ShoulderCamera is { Current: true } && ThirdPersonView.DrawsFromShoulder
			&& BodyCasts(me, GeometryInstance3D.ShadowCastingSetting.On, out _),
			"thirdperson on: over the shoulder again");
	}

	// ---- server, client ------------------------------------------------------------------

	/// <summary>Where the server puts the client's player: in front of the long wall, near its +x end.</summary>
	private static readonly Vector3 NetStart = O + new Vector3(4.2f, 0.05f, FaceZ + 2.3f);

	private static readonly string[] NetStops = { "in-cover", "leaned", "blind", "along", "left" };

	private IEnumerator<bool> Server()
	{
		foreach (bool _ in Until(() => Has("client.peer"), 120 * Second)) yield return true;
		int peer = int.TryParse(Read("client.peer").Trim(), out int p) ? p : 0;
		PlayerCombat client = null;
		foreach (bool _ in Until(() => (client = CombatManager.Instance?.Find(peer)) is { IsAlive: true, Character: not null },
			60 * Second)) yield return true;
		Fact(!_timedOut, $"the client's player {peer} is on the field");
		if (_timedOut)
		{
			yield break;
		}

		int starvedBefore = Starvations(peer);
		client.Character.Teleport(new Transform3D(new Basis(Vector3.Up, YawAlong(Vector3.Forward)), NetStart));
		Mark("placed");

		foreach (string stop in NetStops)
		{
			foreach (bool _ in Until(() => Has(stop), 60 * Second)) yield return true;
			if (_timedOut)
			{
				Fact(false, $"the client reports {stop}");
				yield break;
			}

			foreach (bool _ in Wait(20)) yield return true;
			string[] theirs = Read(stop).Trim().Split(' ');
			Vector3 at = ParseVector(string.Join(' ', theirs, 0, 3));
			byte state = byte.Parse(theirs[3], CultureInfo.InvariantCulture);
			fps_controller body = client.Character;
			Fact(body.SimPosition.DistanceTo(at) < 0.02f && body.StateId == state,
				$"{stop}: the server has the client's player where the client does ({V(body.SimPosition)} and {V(at)}),"
				+ $" in the state it does ({body.StateName}, {body.StateId} and {state})");
			Mark($"{stop}-checked");
		}

		int starved = Starvations(peer) - starvedBefore;
		Measured($"the client's input ran out {starved} times");
		Mark("starved", starved.ToString(CultureInfo.InvariantCulture));
		foreach (bool _ in Until(() => Has("finished-client"), 60 * Second)) yield return true;
	}

	/// <summary>How many ticks the server has stepped <paramref name="peer"/> on a repeated frame.</summary>
	private static int Starvations(int peer)
	{
		var players = typeof(PlayerManager).GetField("_players",
			System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(PlayerManager.Instance)
			as System.Collections.IDictionary;
		object player = players?[peer];
		var queue = player?.GetType().GetField("Queue")?.GetValue(player) as ServerInputQueue;
		return queue?.Starvations ?? -1;
	}

	private IEnumerator<bool> Client()
	{
		foreach (bool _ in Onto(Team.GroundForce)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		Fact(!_timedOut && local.IsAlive, "the client's player is alive on the ground force");
		fps_controller me = local.Character;
		if (me == null)
		{
			yield break;
		}

		Mark("client.peer", NetworkManager.Instance.LocalPeerId.ToString(CultureInfo.InvariantCulture));
		foreach (bool _ in Until(() => Has("placed") && Flat(me.SimPosition - NetStart) < 0.3f, 30 * Second))
			yield return true;
		Fact(!_timedOut, $"the server puts it in front of the long wall ({V(me.SimPosition)})");
		Face(Vector3.Forward);
		foreach (bool _ in Wait((2 * Second) + 10)) yield return true;

		NetStats stats = NetworkManager.Instance.Stats;
		long mispredictedBefore = stats.TotalMispredictions;
		float worst = 0f;
		long seen = mispredictedBefore;
		void Note()
		{
			worst = Mathf.Max(worst, stats.MaxErrorMeters);
			if (stats.TotalMispredictions != seen)
			{
				seen = stats.TotalMispredictions;
				Measured($"a misprediction at tick {NetworkManager.Instance.Tick}: {me.StateName} at {V(me.SimPosition - O)}");
			}
		}

		IEnumerable<bool> Report(string stop)
		{
			foreach (bool _ in Wait(10)) yield return true;
			Mark(stop, $"{Format(me.SimPosition)} {me.StateId.ToString(CultureInfo.InvariantCulture)}");
			foreach (bool _ in Until(() => { Note(); return Has($"{stop}-checked"); }, 10 * Second)) yield return true;
		}

		foreach (bool _ in Tap("cover")) yield return true;
		foreach (bool _ in Until(() => { Note(); return me.InCover && me.Cover.Attached; }, Second)) yield return true;
		Fact(!_timedOut, $"predicted, the cover key slides it to the wall ({me.StateName})");
		foreach (bool _ in Report("in-cover")) yield return true;

		// Along to the end, then leaned out of it.
		Input.ActionPress("move_right");
		foreach (bool _ in Until(() => { Note(); return false; }, 2 * Second)) yield return true;
		Input.ActionRelease("move_right");
		Input.ActionPress("aim");
		foreach (bool _ in Until(() => { Note(); return me.IsPeeking && me.Lean != Vector3.Zero; }, Second)) yield return true;
		Fact(!_timedOut, $"at the end it leans out of it, predicted ({V(me.Lean)})");
		foreach (bool _ in Report("leaned")) yield return true;
		Input.ActionRelease("aim");

		foreach (bool _ in Until(() => { Note(); return !me.IsPeeking; }, Second)) yield return true;
		int shots = local.ShotsFired;
		Input.ActionPress("fire");
		foreach (bool _ in Until(() => { Note(); return false; }, 15)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.ShotsFired > shots, $"it fires blind round the end ({local.ShotsFired - shots} shots predicted)");
		foreach (bool _ in Report("blind")) yield return true;

		Input.ActionPress("move_left");
		foreach (bool _ in Until(() => { Note(); return false; }, Second)) yield return true;
		Input.ActionRelease("move_left");
		Fact(me.InCover, $"walked back along it, still in cover at {V(me.SimPosition - O)}");
		foreach (bool _ in Report("along")) yield return true;

		foreach (bool _ in Tap("cover")) yield return true;
		foreach (bool _ in Until(() => { Note(); return !me.InCover; }, Second)) yield return true;
		Fact(!_timedOut, $"and leaves it with the key ({me.StateName})");
		foreach (bool _ in Report("left")) yield return true;

		long mispredicted = stats.TotalMispredictions - mispredictedBefore;
		foreach (bool _ in Until(() => Has("starved"), 10 * Second)) yield return true;
		int starved = Has("starved") && int.TryParse(Read("starved"), out int n) ? n : -1;
		Measured($"in and out of cover: {mispredicted} mispredictions, worst error {F(worst * 100f, "0.0")} cm;"
			+ $" the server ran short of this client's input {starved} times");
		Fact(starved >= 0 && mispredicted <= starved,
			$"the server's records agree with the prediction in cover: {mispredicted} mispredictions,"
			+ $" no more than the {starved} ticks the server had no input for");
	}

	private static float Flat(Vector3 v) => new Vector2(v.X, v.Z).Length();

	private static string Format(Vector3 v) =>
		string.Join(' ', v.X.ToString("R", CultureInfo.InvariantCulture), v.Y.ToString("R", CultureInfo.InvariantCulture),
			v.Z.ToString("R", CultureInfo.InvariantCulture));

	private static Vector3 ParseVector(string text)
	{
		string[] parts = text.Trim().Split(' ');
		return parts.Length == 3
			? new Vector3(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture),
				float.Parse(parts[2], CultureInfo.InvariantCulture))
			: Vector3.Inf;
	}
}
