using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// A platform's modular weapon as drawn (docs/LOADOUT_V2.md §11 LR8, docs/VIEWMODELS.md §8): the parts
/// scenes tools/blender/rifle.py and pump.py write, put together by <see cref="WeaponAssembly"/> and held
/// by the receivers' rigs. Run by <c>scripts/rifle-model-checks.sh</c> and
/// <c>scripts/pump-model-checks.sh</c> on a copy of the tree with this file and
/// <see cref="RifleModelChecks"/> or <see cref="PumpModelChecks"/> added as an autoload; not part of the game.
///
/// <c>parts</c>, on a listen host before anything is played: every build the parts table can name is put
/// together — those the rules accept without a missing part or socket and within
/// <see cref="WeaponModel.TriangleBudget"/>, as <c>TankModelChecks</c> holds the tank to its pieces;
/// those they refuse (the compact pump barrel with the full tube) not at all; every receiver's rig loads
/// with its bones and clips; and with the sights up, every optic's rear and front sights — on every
/// barrel, for the iron sight's post and the pump's bead — are on the line of sight.
///
/// <c>play</c>, on the same host: the local player takes builds at the locker as the authority takes a
/// kit, and the viewmodel follows the simulation — drawn by the build's rig and parts, not the mesh;
/// the shot (or the pump's cycle, the forend back and forward), the reload (a magazine out and in, or
/// a pump's shells one clip a shell, and stopped by a pull after the shell in hand), the sights.
/// With <c>WEAPON_MODEL_SHOTS</c> and a display it photographs them.
///
/// One line per fact, <c>PASS</c> or <c>FAIL</c>; the process exits with the number that failed.
/// </summary>
public abstract partial class WeaponModelChecks : Node
{
	private const int Second = SimConfig.TickRate;
	private static readonly Vector3 Site = new(40f, 0.6f, 50f);

	/// <summary>How far off the line of sight a sight may be with the sights up [deg].</summary>
	private const float AimToleranceDegrees = 0.05f;

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;
	private string _shots;
	private string _role;

	protected abstract Platform Platform { get; }

	protected abstract string EnvironmentName { get; }

	public override void _Ready()
	{
		_role = System.Environment.GetEnvironmentVariable(EnvironmentName);
		if (_role != "listen")
		{
			SetPhysicsProcess(false);
			return;
		}

		_shots = System.Environment.GetEnvironmentVariable("WEAPON_MODEL_SHOTS");
		ProcessMode = ProcessModeEnum.Always;

		// The viewmodel in play is the first-person view's (docs/THIRD_PERSON.md §2.4).
		ThirdPersonView.SetEnabled(false);
		_run = Run().GetEnumerator();
		GD.Print($"[checks] {Platform.ToString().ToLowerInvariant()} model check: listen");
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
			GD.Print($"[checks] listen: {_facts - _failures} of {_facts} facts hold");
			SetPhysicsProcess(false);
			GetTree().Quit(_failures);
		}
	}

	// ---- plumbing ----------------------------------------------------------------------

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} listen: {what}");
	}

	private static void Measured(string what) => GD.Print($"[checks] measured listen: {what}");

	private static string F(float v, string format = "0.000") => v.ToString(format, CultureInfo.InvariantCulture);

	private static string V(Vector3 v) => $"({F(v.X)}, {F(v.Y)}, {F(v.Z)})";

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

	private static IEnumerable<bool> Press(string action, int ticks)
	{
		Input.ActionPress(action);
		foreach (bool _ in Wait(ticks)) yield return true;
		Input.ActionRelease(action);
	}

	private static LocalInputSampler Sampler => PlayerManager.Instance.GetNode<LocalInputSampler>("LocalInputSampler");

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

		string path = System.IO.Path.Combine(_shots, $"{name}.png");
		image.SavePng(path);
		Measured($"saved {path}");
	}

	private static string Describe(in PrimaryBuild build)
	{
		PrimaryParts parts = WeaponCatalog.Parts;
		var list = new List<ModelPart>();
		return WeaponModel.TryParts(build, parts, list)
			? string.Join(" + ", list.Where(p => !p.ViewmodelOnly).Select(p => p.Node))
			: "(no parts)";
	}

	private static IEnumerable<MeshInstance3D> Meshes(Node node)
	{
		if (node is MeshInstance3D mesh)
		{
			yield return mesh;
		}

		foreach (Node child in node.GetChildren())
		{
			foreach (MeshInstance3D m in Meshes(child))
			{
				yield return m;
			}
		}
	}

	/// <summary>How far off the line of sight a point the eye looks down −Z at is [deg].</summary>
	private static float OffAxis(Vector3 p) => Mathf.RadToDeg(Mathf.Atan2(new Vector2(p.X, p.Y).Length(), -p.Z));

	/// <summary>How far a bone has moved from its rest [m].</summary>
	private static float Moved(Skeleton3D skeleton, string bone)
	{
		int i = skeleton.FindBone(bone);
		return i < 0 ? float.NaN : skeleton.GetBonePosePosition(i).DistanceTo(skeleton.GetBoneRest(i).Origin);
	}

	private static float BoneScale(Skeleton3D skeleton, string bone)
	{
		int i = skeleton.FindBone(bone);
		return i < 0 ? float.NaN : skeleton.GetBonePoseScale(i).X;
	}

	// ---- the check ---------------------------------------------------------------------

	private IEnumerable<bool> Run()
	{
		while (!Session.InGame || CombatManager.Instance?.Local?.Character == null)
		{
			yield return true;
		}

		foreach (bool _ in Wait(20)) yield return true;
		foreach (bool _ in Parts()) yield return true;
		foreach (bool _ in Play()) yield return true;
	}

	/// <summary>The models alone: parts, every build, the rigs, the sights.</summary>
	private IEnumerable<bool> Parts()
	{
		PrimaryParts table = WeaponCatalog.Parts;
		string path = WeaponModel.PartsScene(Platform);
		WeaponPartLibrary library = WeaponPartLibrary.Load(path);
		Fact(library != null && library.Parts.Count > 0, $"the parts scene loads ({path}: {library?.Parts.Count ?? 0} parts)");
		if (library == null)
		{
			yield break;
		}

		foreach (KeyValuePair<string, WeaponPartLibrary.Part> part in library.Parts.OrderBy(p => p.Key, StringComparer.Ordinal))
		{
			Measured($"part {part.Key}: {part.Value.Triangles} triangles, points {string.Join(" ", part.Value.Points.Keys.OrderBy(k => k, StringComparer.Ordinal))}");
		}

		// Every build the parts table can name: the valid ones assemble within budget, the others do not.
		var list = new List<ModelPart>();
		int valid = 0, assembled = 0, refused = 0, refusedAssembled = 0, overBudget = 0, noMuzzle = 0, noSights = 0;
		int most = 0, least = int.MaxValue;
		PrimaryBuild mostBuild = default, leastBuild = default;
		var faults = new List<string>();
		var refusals = new List<string>();
		foreach (PrimaryBuild build in WeaponModel.Every(Platform, table))
		{
			bool ok = PrimaryBuild.IsValid(build, table);
			WeaponModel.TryParts(build, table, list);
			WeaponAssembly assembly = WeaponAssembly.Assemble(build, list, library, viewmodel: false, out string fault);
			if (ok)
			{
				valid++;
				if (assembly == null)
				{
					faults.Add($"{Describe(build)}: {fault}");
				}
				else
				{
					assembled++;
					overBudget += assembly.Triangles > WeaponModel.TriangleBudget ? 1 : 0;
					noMuzzle += assembly.Muzzle == null ? 1 : 0;
					noSights += assembly.SightRear == null || assembly.SightFront == null ? 1 : 0;
					if (assembly.Triangles > most)
					{
						most = assembly.Triangles;
						mostBuild = build;
					}

					if (assembly.Triangles < least)
					{
						least = assembly.Triangles;
						leastBuild = build;
					}
				}
			}
			else
			{
				refused++;
				refusedAssembled += assembly != null ? 1 : 0;
				refusals.Add($"{PrimaryBuild.Check(build, table)}: {fault ?? "assembled"}");
			}

			assembly?.Free();
		}

		Fact(valid > 0 && assembled == valid,
			$"every build the rules accept assembles without a missing part or socket ({assembled} of {valid})"
			+ (faults.Count > 0 ? "; " + string.Join("; ", faults.Take(5)) : ""));
		Fact(overBudget == 0 && most <= WeaponModel.TriangleBudget,
			$"each within the budget of {WeaponModel.TriangleBudget} triangles (the most {most}: {Describe(mostBuild)}; "
			+ $"the fewest {least}: {Describe(leastBuild)})");
		Fact(noMuzzle == 0 && noSights == 0, $"each has a muzzle and both sights ({noMuzzle} without a muzzle, {noSights} without sights)");
		if (Platform == Platform.Pump)
		{
			Fact(refused > 0 && refusedAssembled == 0,
				$"no build the rules refuse assembles ({refusedAssembled} of {refused}: {string.Join("; ", refusals.Distinct())})");
		}
		else
		{
			Fact(refused == 0, $"the rules refuse no rifle the table can name ({refused})");
		}

		// Every receiver's rig: its bones, its clips, where its weapon rests.
		ReceiverPart[] receivers = Platform == Platform.Pump ? table.PumpReceivers : table.RifleReceivers;
		string[] bones = Platform == Platform.Pump ? new[] { "Weapon", "Forend", "Shell", "Palm.L", "Palm.R" }
			: new[] { "Weapon", "Magazine", "Palm.L", "Palm.R" };
		var clips = new List<string> { "idle", "reload" };
		if (Platform == Platform.Pump)
		{
			clips.AddRange(new[] { "cycle", "aim", "aim_cycle" });
		}
		else
		{
			clips.Add("fire");
			foreach (OpticPart optic in table.Optics)
			{
				clips.Add("aim_" + WeaponModel.Slug(optic.Name));
				clips.Add("aim_fire_" + WeaponModel.Slug(optic.Name));
			}
		}

		for (int r = 0; r < receivers.Length; r++)
		{
			PrimaryBuild build = Platform == Platform.Pump ? PrimaryBuild.Pump((byte)r, 1, 0, 1) : PrimaryBuild.Rifle((byte)r, 1, 1, 1, 0);
			string rig = WeaponModel.ViewmodelScene(build, table);
			Node3D root = ResourceLoader.Exists(rig) ? GD.Load<PackedScene>(rig)?.Instantiate() as Node3D : null;
			Skeleton3D skeleton = root?.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
			AnimationPlayer player = root?.FindChildren("*", nameof(AnimationPlayer), true, false).OfType<AnimationPlayer>().FirstOrDefault();
			Node frame = root?.FindChild("WeaponFrame*", true, false);
			string[] missingBones = bones.Where(b => skeleton == null || skeleton.FindBone(b) < 0).ToArray();
			string[] missingClips = clips.Where(c => player == null || !player.HasAnimation(c)).ToArray();
			Fact(skeleton != null && frame != null && missingBones.Length == 0 && missingClips.Length == 0,
				$"{receivers[r].Name}'s rig ({rig}): {skeleton?.GetBoneCount() ?? 0} bones, {clips.Count - missingClips.Length} of {clips.Count} clips, its weapon frame"
				+ (missingBones.Length > 0 ? "; no bone " + string.Join(", ", missingBones) : "")
				+ (missingClips.Length > 0 ? "; no clip " + string.Join(", ", missingClips) : ""));
			root?.Free();
		}

		// With the sights up, every optic's sights on the line of sight, held by its receiver's rig.
		var holder = new Node3D { Name = "SightsCheck" };
		GetTree().Root.AddChild(holder);
		var off = new List<string>();
		int cases = 0;
		float worst = 0f;
		foreach (PrimaryBuild build in SightCases(table))
		{
			cases++;
			WeaponAssembly assembly = WeaponAssembly.Assemble(build, table, viewmodel: true, out string fault);
			string rig = WeaponModel.ViewmodelScene(build, table);
			AnimatedViewmodel view = assembly == null ? null
				: AnimatedViewmodel.Instantiate(GD.Load<PackedScene>(rig), 55f, assembly, WeaponModel.AimClip(build, table),
					WeaponModel.AimFireClip(build, table));
			if (view == null)
			{
				off.Add($"{Describe(build)}: {fault ?? "no rig"}");
				continue;
			}

			holder.AddChild(view.Root);
			PrimaryStats stats = WeaponCatalog.StatsOf(build);
			view.Draw(WeaponState.Ready(WeaponCatalog.ReceiverOf(build), stats.Weapon, 0), stats.Weapon, 0.0, 1.0, 1f);
			Vector3 rear = view.Root.GlobalTransform.AffineInverse() * assembly.SightRear.GlobalPosition;
			Vector3 front = view.Root.GlobalTransform.AffineInverse() * assembly.SightFront.GlobalPosition;
			float a = Mathf.Max(OffAxis(rear), OffAxis(front));
			worst = Mathf.Max(worst, a);
			string line = $"{Describe(build)} [{view.AimClip}]: rear {V(rear)}, front {V(front)}, {F(a, "0.0000")}°";
			Measured("sights up: " + line);
			if (a > AimToleranceDegrees || view.AimWeight < 0.999f || rear.Z <= front.Z)
			{
				off.Add(line);
			}

			view.Root.QueueFree();
		}

		holder.QueueFree();
		Fact(cases > 0 && off.Count == 0,
			$"with the sights up, every optic's rear and front sights are on the line of sight, within {AimToleranceDegrees}° "
			+ $"({cases} builds; the worst {F(worst, "0.0000")}°)" + (off.Count > 0 ? "; off: " + string.Join("; ", off) : ""));
		yield return true;
	}

	/// <summary>
	/// The builds the sights are checked on: every receiver with every optic, and the iron sight — whose
	/// post is on the barrel — on every barrel; a pump's bead is on every barrel too.
	/// </summary>
	private IEnumerable<PrimaryBuild> SightCases(PrimaryParts table)
	{
		if (Platform == Platform.Pump)
		{
			for (int r = 0; r < table.PumpReceivers.Length; r++)
			for (int b = 0; b < table.PumpBarrels.Length; b++)
			{
				yield return PrimaryBuild.Pump((byte)r, (byte)b, PrimaryBuild.StockFull, PrimaryBuild.TubeShort);
			}

			yield break;
		}

		for (int r = 0; r < table.RifleReceivers.Length; r++)
		{
			for (int o = 0; o < table.Optics.Length; o++)
			{
				yield return PrimaryBuild.Rifle((byte)r, PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping, (byte)o, 0);
			}

			yield return PrimaryBuild.Rifle((byte)r, PrimaryBuild.BarrelCompact, PrimaryBuild.StockNone, PrimaryBuild.OpticIron, 0);
			yield return PrimaryBuild.Rifle((byte)r, PrimaryBuild.BarrelMarksman, PrimaryBuild.StockStandard, PrimaryBuild.OpticIron, 0);
		}
	}

	/// <summary>Gives the local player a build as a locker gives a kit, and brings it up.</summary>
	private IEnumerable<bool> Take(PlayerCombat local, PrimaryBuild build)
	{
		LoadoutSelection kit = WeaponCatalog.WithBuild(local.Loadout, build);
		local.ApplyKit(kit);
		local.Slot = SimConfig.LargeSlot;
		foreach (bool _ in Wait(20)) yield return true;
	}

	private IEnumerable<bool> Play()
	{
		PlayerCombat local = CombatManager.Instance.Local;
		if (local.AwaitingRole || local.Team != Team.GroundForce)
		{
			CombatManager.Instance.RequestTeam(Team.GroundForce);
		}

		foreach (bool _ in Until(() => local.IsAlive && local.Team == Team.GroundForce, 10 * Second)) yield return true;
		Fact(!_timedOut, "the listen host's player is alive on the ground force");
		fps_controller me = local.Character;
		WeaponInit view = me.Viewmodel;
		Camera3D camera = me.GetViewport().GetCamera3D();
		me.Teleport(new Transform3D(Basis.Identity, Site));
		Sampler.Align(0f, -0.05f);

		PrimaryBuild first = Platform == Platform.Pump ? PrimaryBuild.DefaultPump : PrimaryBuild.Default;
		foreach (bool _ in Take(local, first)) yield return true;
		AnimatedViewmodel animated = view.Animated;
		Fact(animated?.Assembly != null && animated.Root.IsVisibleInTree() && !view.WeaponMesh.Visible
			&& animated.Assembly.Build == WeaponModel.ModelKey(local.Loadout.Build),
			$"the build in the hands is drawn by its receiver's rig and its parts, not the mesh ({Describe(local.Loadout.Build)}; "
			+ $"{animated?.Root.GetPath()})");
		if (animated?.Assembly == null)
		{
			yield break;
		}

		int surfaces = 0, overridden = 0, shadowed = 0;
		foreach (MeshInstance3D mesh in Meshes(animated.Root))
		{
			shadowed += mesh.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off ? 1 : 0;
			for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); i++)
			{
				surfaces++;
				if (mesh.GetSurfaceOverrideMaterial(i) is BaseMaterial3D { UseFovOverride: true, UseZClipScale: true } m
					&& Mathf.IsEqualApprox(m.FovOverride, animated.FovDegrees))
				{
					overridden++;
				}
			}
		}

		Fact(surfaces > 0 && overridden == surfaces && shadowed == 0,
			$"every surface, arms and parts, is drawn at {F(animated.FovDegrees, "0")}° and pulled in from walls, none casts a shadow ({overridden} of {surfaces}; {shadowed} casting)");
		Vector3 muzzle = camera.GlobalTransform.AffineInverse() * animated.Muzzle.GlobalPosition;
		Fact(animated.Muzzle != null && muzzle.Z < -0.4f && muzzle.X > 0f && muzzle.Y < 0f,
			$"held, the muzzle is ahead, right and below the eye ({V(muzzle)})");
		Fact(animated.Clip == "idle", $"held, it idles ({animated.Clip})");
		Shot($"{Platform.ToString().ToLowerInvariant()}-hip");

		if (Platform == Platform.Pump)
		{
			foreach (bool _ in PlayPump(local, view)) yield return true;
		}
		else
		{
			foreach (bool _ in PlayRifle(local, view)) yield return true;
		}

		foreach (bool _ in Optics(local, camera)) yield return true;
	}

	/// <summary>
	/// Each optic at its magnification and aim time in play (docs/LOADOUT_V2.md §6.3, #123, D41, D42):
	/// from the hip to full aim with the aim held, the ticks the sights take against the build's aim
	/// time, the camera's field of view against the hip's as a magnification against the optic's, and
	/// what is drawn over the view — the scope for the sniper sight, the ring for the medium one,
	/// neither for irons and the reflex, and for a pistol-grip pump the hip reticle, nothing magnified.
	/// </summary>
	private IEnumerable<bool> Optics(PlayerCombat local, Camera3D camera)
	{
		var builds = new List<(string Name, PrimaryBuild Build)>();
		if (Platform == Platform.Rifle)
		{
			foreach (byte optic in new[] { PrimaryBuild.OpticIron, PrimaryBuild.OpticReflex, PrimaryBuild.OpticMedium, PrimaryBuild.OpticSniper })
			{
				builds.Add(($"5.56 with the {WeaponCatalog.Parts.Optics[optic].Name} sight", PrimaryBuild.Rifle(PrimaryBuild.Receiver556,
					PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping, optic, PrimaryBuild.MagazineStandard)));
			}

			builds.Add(("the marksman build", PrimaryBuild.Marksman));
		}
		else
		{
			builds.Add(("the default pump", PrimaryBuild.DefaultPump));
			builds.Add(("a pistol-grip pump", PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact,
				PrimaryBuild.StockPistolGrip, PrimaryBuild.TubeShort)));
		}

		Input.ActionRelease("aim");
		foreach ((string name, PrimaryBuild build) in builds)
		{
			foreach (bool _ in Take(local, build)) yield return true;
			foreach (bool _ in Until(() => LocalAim.Progress <= 0f, 2 * Second)) yield return true;
			foreach (bool _ in Wait(3)) yield return true;
			float hip = camera.Fov;
			PrimaryStats stats = PrimaryBuild.Stats(build, WeaponCatalog.Parts);
			int want = WeaponStats.SecondsToTicks(stats.AimSeconds);

			Input.ActionPress("aim");
			int ticks = 0;
			foreach (bool _ in Until(() =>
					{
						ticks++;
						return LocalAim.Progress >= 1f;
					}, 2 * Second))
			{
				yield return true;
			}

			bool raised = !_timedOut;
			foreach (bool _ in Wait(3)) yield return true;
			float fov = camera.Fov;
			float magnification = Mathf.Tan(Mathf.DegToRad(hip) * 0.5f) / Mathf.Tan(Mathf.DegToRad(fov) * 0.5f);
			Node root = GetTree().Root;
			ScopeOverlay scope = Find<ScopeOverlay>(root);
			SightRing ring = Find<SightRing>(root);
			Reticle reticle = Find<Reticle>(root);
			string drawn = string.Join(" + ", new[]
			{
				scope?.Visible == true ? "scope" : null,
				ring?.Visible == true ? "ring" : null,
				reticle?.Visible == true ? "hip reticle" : null,
			}.Where(s => s != null).DefaultIfEmpty("nothing"));
			string expected = stats.Aim.Sight switch
			{
				AimSight.Scope => "scope",
				AimSight.Ring => "ring",
				AimSight.Unsighted => "hip reticle",
				_ => "nothing",
			};
			bool overlays = scope != null && ring != null && reticle != null;
			Fact(raised && Math.Abs(ticks - want) <= 1 && Math.Abs(magnification - stats.Magnification) < 0.01f
					&& (!overlays || drawn == expected),
				$"{name} aims at {F(magnification, "0.00")}× (the optic's {F(stats.Magnification, "0.00")}×) in {ticks} ticks "
				+ $"({F(ticks / (float)SimConfig.TickRate, "0.00")} s; the build's {F(stats.AimSeconds, "0.00")} s, {want} ticks); "
				+ $"field of view {F(hip, "0.0")}° → {F(fov, "0.0")}°; over the view: {drawn}{(overlays ? string.Empty : " (no HUD)")}");
			Shot($"{Platform.ToString().ToLowerInvariant()}-optic-{WeaponModel.Slug(name)}");

			Input.ActionRelease("aim");
			foreach (bool _ in Until(() => LocalAim.Progress <= 0f, 2 * Second)) yield return true;
			foreach (bool _ in Wait(3)) yield return true;
			Fact(!_timedOut && Mathf.IsEqualApprox(camera.Fov, hip), $"and back at the hip, {F(camera.Fov, "0.0")}°");
		}
	}

	private static T Find<T>(Node root) where T : Node
	{
		if (root is T found)
		{
			return found;
		}

		foreach (Node child in root.GetChildren())
		{
			if (Find<T>(child) is { } inside)
			{
				return inside;
			}
		}

		return null;
	}

	private IEnumerable<bool> PlayRifle(PlayerCombat local, WeaponInit view)
	{
		AnimatedViewmodel animated = view.Animated;
		Skeleton3D skeleton = animated.Skeleton;

		// A round: the fire clip from its tick.
		uint shots = local.Equipped.ShotIndex;
		Input.ActionPress("fire");
		foreach (bool _ in Until(() => local.Equipped.ShotIndex > shots, Second)) yield return true;
		foreach (bool _ in Wait(1)) yield return true;
		Input.ActionRelease("fire");
		Fact(local.Equipped.ShotIndex > shots && animated.Clip == "fire", $"a round plays the fire clip ({animated.Clip})");
		foreach (bool _ in Wait(Second)) yield return true;
		Fact(animated.Clip == "idle", $"and it settles ({animated.Clip})");

		// The reload: the magazine out of the well, hidden for the swap, and back in.
		foreach (bool _ in Press("reload", 4)) yield return true;
		int reloadTicks = local.EquippedStats.ReloadTicks;
		float most = 0f;
		bool hidden = false;
		var samples = new List<string>();
		for (int t = 0; t < reloadTicks + 10; t++)
		{
			yield return true;
			if (animated.Clip == "reload")
			{
				most = Mathf.Max(most, Moved(skeleton, "Magazine"));
				hidden |= BoneScale(skeleton, "Magazine") < 0.01f;
				if (t % 20 == 0)
				{
					samples.Add($"{F(Moved(skeleton, "Magazine"), "0.00")} m");
					if (t == 20)
					{
						Shot("rifle-reload");
					}
				}
			}
		}

		Measured($"the magazine from the well through the reload: {string.Join(", ", samples)}");
		Fact(most > 0.05f && hidden, $"the reload takes the magazine out (as far as {F(most, "0.00")} m) and swaps it out of sight");
		foreach (bool _ in Wait(10)) yield return true;
		Fact(animated.Clip == "idle" && Moved(skeleton, "Magazine") < 0.001f && local.Equipped.Ammo == local.EquippedStats.MagazineSize,
			$"at its end the magazine is home and the weapon idles ({animated.Clip}, {local.Equipped.Ammo} in it)");

		// The sights: the optic's own clip, its line on the line of sight in play.
		foreach (bool _ in Aimed(local, animated)) yield return true;

		// A build taken at the locker: the .50's rig, its parts.
		var anti = PrimaryBuild.Rifle(PrimaryBuild.Receiver50, PrimaryBuild.BarrelMarksman, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticMedium, PrimaryBuild.MagazineDrum);
		foreach (bool _ in Take(local, anti)) yield return true;
		AnimatedViewmodel fifty = view.Animated;
		Fact(fifty != null && fifty != animated && fifty.Assembly?.Build == WeaponModel.ModelKey(anti) && !animated.Root.Visible,
			$"a build taken at the locker is drawn by its own rig and parts ({Describe(anti)}), the last one put away");
		Shot("rifle-50-hip");
		foreach (bool _ in Aimed(local, fifty)) yield return true;
	}

	/// <summary>The sights up in play: the build's aim clip, fully over, its sights on the line of sight.</summary>
	private IEnumerable<bool> Aimed(PlayerCombat local, AnimatedViewmodel animated)
	{
		Input.ActionPress("aim");
		foreach (bool _ in Until(() => animated.AimWeight >= 0.999f, 2 * Second)) yield return true;
		foreach (bool _ in Wait(2)) yield return true;
		Camera3D camera = local.Character.GetViewport().GetCamera3D();
		Vector3 rear = camera.GlobalTransform.AffineInverse() * animated.Assembly.SightRear.GlobalPosition;
		Vector3 front = camera.GlobalTransform.AffineInverse() * animated.Assembly.SightFront.GlobalPosition;
		float a = Mathf.Max(OffAxis(rear), OffAxis(front));
		Fact(!_timedOut && a <= AimToleranceDegrees,
			$"with the sights up ({animated.AimClip}, {F(animated.AimWeight, "0.00")}) its sights are on the line of sight: rear {V(rear)}, front {V(front)}, {F(a, "0.0000")}° off");
		string receiver = WeaponCatalog.Parts.Receiver(animated.Assembly.Build.Platform, animated.Assembly.Build.Receiver)?.Name;
		Shot($"{Platform.ToString().ToLowerInvariant()}-{receiver}-{animated.AimClip}");
		Input.ActionRelease("aim");
		foreach (bool _ in Until(() => animated.AimWeight <= 0.001f, 2 * Second)) yield return true;
	}

	private IEnumerable<bool> PlayPump(PlayerCombat local, WeaponInit view)
	{
		AnimatedViewmodel animated = view.Animated;
		Skeleton3D skeleton = animated.Skeleton;
		int cycle = local.EquippedStats.TicksBetweenShots;

		// The shot and its cycle: the forend back and forward over the action's ticks.
		uint shots = local.Equipped.ShotIndex;
		foreach (bool _ in Press("fire", 3)) yield return true;
		float back = 0f;
		int cycleTicks = 0;
		for (int t = 0; t < cycle + 12; t++)
		{
			yield return true;
			if (animated.Clip == "cycle")
			{
				cycleTicks++;
				back = Mathf.Max(back, Moved(skeleton, "Forend"));
				if (t == (cycle * 2) / 5)
				{
					Shot("pump-cycle");
				}
			}
		}

		Fact(local.Equipped.ShotIndex > shots && back > 0.05f && Math.Abs(cycleTicks + 3 - cycle) <= 3,
			$"a shot plays the cycle over the action's {cycle} ticks ({cycleTicks + 3} drawn), the forend back {F(back, "0.000")} m and home ({F(Moved(skeleton, "Forend"), "0.000")} m)");
		Fact(animated.Clip == "idle" && Moved(skeleton, "Forend") < 0.001f, $"and it idles after ({animated.Clip})");

		// The reload: a clip a shell. Empty the tube a little, then load and count the clip's starts.
		foreach (bool _ in Press("fire", 3)) yield return true;
		foreach (bool _ in Wait(cycle + 4)) yield return true;
		int before = local.Equipped.Ammo;
		foreach (bool _ in Press("reload", 3)) yield return true;
		int starts = 0, shown = 0;
		float last = 1f;
		foreach (bool _ in Until(() =>
				{
					if (animated.Clip == "reload")
					{
						float p = local.Equipped.IsReloading
							? 1f - (float)(local.Equipped.ReloadEndTick - (double)NetworkManager.Instance.Tick) / local.EquippedStats.ReloadTicks
							: 1f;
						if (p < last - 0.5f || starts == 0)
						{
							starts++;
						}

						last = p;
						shown += BoneScale(skeleton, "Shell") > 0.99f ? 1 : 0;
					}

					return !local.Equipped.IsReloading && starts > 0;
				}, 10 * Second))
		{
			yield return true;
		}

		int loaded = local.Equipped.Ammo - before;
		Fact(!_timedOut && loaded >= 2 && starts == loaded && shown > 0,
			$"the reload plays the shell's clip once a shell ({starts} clips for {loaded} shells, {before} → {local.Equipped.Ammo}; the shell in the hand for {shown} ticks)");

		// A pull during the reload ends it after the shell in hand; the next pull cycles.
		foreach (bool _ in Press("fire", 3)) yield return true;
		foreach (bool _ in Wait(cycle + 4)) yield return true;
		foreach (bool _ in Press("fire", 3)) yield return true;
		foreach (bool _ in Wait(cycle + 4)) yield return true;
		before = local.Equipped.Ammo;
		foreach (bool _ in Press("reload", 3)) yield return true;
		foreach (bool _ in Wait(local.EquippedStats.ReloadTicks / 3)) yield return true;
		foreach (bool _ in Press("fire", 3)) yield return true;
		foreach (bool _ in Until(() => !local.Equipped.IsReloading, 3 * Second)) yield return true;
		int afterStop = local.Equipped.Ammo;
		uint shotIndex = local.Equipped.ShotIndex;
		foreach (bool _ in Wait(2)) yield return true;
		foreach (bool _ in Press("fire", 3)) yield return true;
		foreach (bool _ in Wait(4)) yield return true;
		Fact(afterStop == before + 1 && local.Equipped.ShotIndex > shotIndex && animated.Clip == "cycle",
			$"a pull during the reload stops it after the shell in hand ({before} → {afterStop}); the next pull plays the cycle ({animated.Clip})");
		foreach (bool _ in Wait(cycle + 4)) yield return true;

		// The sights, with the full stock.
		foreach (bool _ in Aimed(local, animated)) yield return true;

		// A pistol grip alone is braced, not raised (D42): its sights' clip stays down.
		var braced = PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact, PrimaryBuild.StockPistolGrip,
			PrimaryBuild.TubeShort);
		foreach (bool _ in Take(local, braced)) yield return true;
		AnimatedViewmodel grip = view.Animated;
		Input.ActionPress("aim");
		foreach (bool _ in Wait(Second)) yield return true;
		Fact(grip?.Assembly?.Build == WeaponModel.ModelKey(braced) && grip.AimWeight <= 0.001f && LocalAim.Progress > 0.9f,
			$"a pistol grip alone is braced, not raised: the aim is up ({F(LocalAim.Progress, "0.00")}) and the sights' clip is not ({F(grip?.AimWeight ?? -1f, "0.00")})");
		Shot("pump-pistol-grip-braced");
		Input.ActionRelease("aim");
		foreach (bool _ in Wait(20)) yield return true;

		// The HESH receiver: its own rig, its cycle twice as long.
		foreach (bool _ in Take(local, PrimaryBuild.Hesh)) yield return true;
		AnimatedViewmodel hesh = view.Animated;
		Fact(hesh?.Assembly?.Build == WeaponModel.ModelKey(PrimaryBuild.Hesh) && hesh != animated,
			$"the HESH build is drawn by its own rig and parts ({Describe(PrimaryBuild.Hesh)})");
		Shot("pump-hesh-hip");
		int heshCycle = local.EquippedStats.TicksBetweenShots;
		foreach (bool _ in Press("fire", 3)) yield return true;
		int heshTicks = 3;
		foreach (bool _ in Until(() =>
				{
					heshTicks += hesh.Clip == "cycle" ? 1 : 0;
					return hesh.Clip != "cycle" && heshTicks > 3;
				}, 3 * Second))
		{
			yield return true;
		}

		Fact(Math.Abs(heshTicks - heshCycle) <= 3, $"its cycle runs its own {heshCycle} ticks ({heshTicks} drawn)");
		foreach (bool _ in Aimed(local, hesh)) yield return true;
	}
}
