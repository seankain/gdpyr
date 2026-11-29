using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The kick in live shooting (docs/LOADOUT_V2.md §4.5, §6.2, LR4, #122): a listen host and one
/// client, each its own headless process, the client behind a relay that delays every datagram
/// 40 ± 10 ms each way and drops a share of them. Run by <c>scripts/kick-checks.sh</c> on a copy
/// of the tree with this file added as an autoload; not part of the game.
///
/// <c>KICK_CHECK</c> names this process's part, and <c>KICK_DIR</c> is the directory the parts
/// keep in step through:
/// <list type="bullet">
/// <item><c>host</c>: the server, with its own player. It stands 30 m from the map's west wall
/// with the default build, raises its sights and holds the trigger for ten rounds; the tenth
/// impact has to land 1.3–1.5 m above the first (§9's <c>recoil_climb</c>: nine kicks, 2.7°).
/// Then it waits for the client.</item>
/// <item><c>client</c>: joins the ground force with the default kit and fires ten-round bursts,
/// the aim moved between them, until its magazines are spent. Every shot the server's spawn
/// adopts is compared by direction: the predicted one against the server's. More than 1 % apart
/// would put the kick on the record (D39 (a)).</item>
/// </list>
///
/// One line per fact, <c>PASS</c> or <c>FAIL</c>, and <c>[checks] measured …</c> lines; each
/// process exits with the number of its facts that failed.
/// </summary>
public partial class KickChecks : Node
{
	private const int Second = SimConfig.TickRate;

	/// <summary>The map's west wall: its face, and where the host stands 30 m off it, on the floor, looking along −X.</summary>
	private const float WallFaceX = -119.5f;

	private static readonly Vector3 Stand = new(WallFaceX + 30f, 0.5f, -60f);

	/// <summary>
	/// Two directions closer than this are one [rad], about 0.00006°: the server's spawn record
	/// carries a direction as two 16-bit angles (<see cref="ProjectileCodec"/>), so the predicted
	/// one is put through the same before they are compared, and the same floats then give 0.
	/// A kick or a cone a shot apart is hundreds of times this.
	/// </summary>
	private const float SameDirection = 1e-6f;

	private string _role;
	private string _dir;
	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;

	private readonly List<Vector3> _impacts = new();
	private readonly List<float> _apart = new();

	public override void _Ready()
	{
		_role = System.Environment.GetEnvironmentVariable("KICK_CHECK");
		_dir = System.Environment.GetEnvironmentVariable("KICK_DIR");
		if (string.IsNullOrEmpty(_role) || string.IsNullOrEmpty(_dir))
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessPhysicsPriority = 1000;
		ProcessMode = ProcessModeEnum.Always;
		_run = _role switch
		{
			"host" => Host(),
			"client" => Client(),
			_ => null,
		};

		if (_run == null)
		{
			GD.PrintErr($"[checks] no such part: {_role}");
			SetPhysicsProcess(false);
			GetTree().Quit(99);
			return;
		}

		GD.Print($"[checks] kick check: {_role}");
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
			GD.Print($"[checks] {_role}: {_facts - _failures} of {_facts} facts hold");
			Mark($"finished-{_role}");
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

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} {_role}: {what}");
	}

	private void Measured(string what) => GD.Print($"[checks] measured {_role}: {what}");

	private static string F(float v, string format = "0.000") => v.ToString(format, CultureInfo.InvariantCulture);

	private void Mark(string name, string content = "")
	{
		File.WriteAllText(Path.Combine(_dir, name), content);
		GD.Print($"[checks] {_role} marks {name}");
	}

	private bool Has(string name) => File.Exists(Path.Combine(_dir, name));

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

	private static IEnumerable<bool> Hold(string action, int ticks)
	{
		Input.ActionPress(action);
		foreach (bool _ in Wait(ticks)) yield return true;
		Input.ActionRelease(action);
		foreach (bool _ in Wait(2)) yield return true;
	}

	/// <summary>This process's input sampler, which the look of every frame it sends comes from.</summary>
	private LocalInputSampler Sampler() => GetTree().Root.FindChild("LocalInputSampler", true, false) as LocalInputSampler;

	private IEnumerable<bool> Join()
	{
		foreach (bool _ in Until(() => Session.InGame && CombatManager.Instance?.Local?.Character != null, 60 * Second))
		{
			yield return true;
		}

		Fact(!_timedOut, "in the game, with a character");
		if (_timedOut)
		{
			yield break;
		}

		foreach (bool _ in Wait(30)) yield return true;
		PlayerCombat local = CombatManager.Instance.Local;
		CombatManager.Instance.RequestTeam(Team.GroundForce);
		foreach (bool _ in Until(() => local.Team == Team.GroundForce && local.IsAlive, 20 * Second)) yield return true;
		Fact(!_timedOut, "on the ground force, alive");
	}

	// ---- the host ----------------------------------------------------------------------

	private IEnumerator<bool> Host()
	{
		foreach (bool _ in Join()) yield return true;
		PlayerCombat local = CombatManager.Instance?.Local;
		if (local is not { IsAlive: true })
		{
			yield break;
		}

		// The default kit, 30 m from the wall, looking square at it (yaw π/2 looks along −X).
		local.Equip(WeaponCatalog.DefaultLoadout);
		const float Yaw = Mathf.Pi / 2f;
		local.Character.Teleport(new Transform3D(Basis.FromEuler(new Vector3(0f, Yaw, 0f)), Stand));
		Sampler()?.Align(Yaw, 0f);
		foreach (bool _ in Wait(Second)) yield return true;
		Fact(local.Loadout.Build == PrimaryBuild.Default && local.Slot == SimConfig.LargeSlot,
			$"the default build up: {WeaponCatalog.Describe(local.Loadout)}");
		Measured($"standing at {local.Character.SimPosition}, eye {local.Character.EyePosition}, aim {local.Character.AimDirection}");

		CombatManager.Instance.HitPublished += OnHit;

		// Sights up — the aimed cone is the standard barrel's 0.10° — then ten rounds held.
		Input.ActionPress("aim");
		foreach (bool _ in Wait(Second / 2)) yield return true;
		Fact(Ads.Progress(local.Aim, local.EquippedAim) >= 1f, "the sights are up");
		int before = local.Weapons[SimConfig.LargeSlot].Ammo;
		foreach (bool _ in Hold("fire", 57)) yield return true;
		Input.ActionRelease("aim");
		int fired = before - local.Weapons[SimConfig.LargeSlot].Ammo;
		foreach (bool _ in Wait(Second)) yield return true;
		CombatManager.Instance.HitPublished -= OnHit;

		Fact(fired == 10, $"ten rounds held: {fired}");
		Measured($"{_impacts.Count} impacts on the wall: {string.Join("; ", _impacts.Select(p => $"({F(p.Y)}, {F(p.Z)})"))}");
		Fact(_impacts.Count == 10, $"ten impacts on the wall: {_impacts.Count}");
		if (_impacts.Count >= 10)
		{
			float climb = _impacts[9].Y - _impacts[0].Y;
			float across = _impacts[9].Z - _impacts[0].Z;
			Measured($"the tenth impact {F(climb)} m above the first, {F(across)} m across (plan: nine kicks, 2.7°, 1.41 m)");
			Fact(climb >= 1.3f && climb <= 1.5f, $"the tenth impact lands 1.3–1.5 m above the first: {F(climb)} m");

			bool rising = true;
			for (int i = 1; i < 10; i++)
			{
				rising &= _impacts[i].Y > _impacts[i - 1].Y - 0.05f;
			}

			Fact(rising, "every impact at or above the one before, within the aimed cone");
		}

		// The client's part, behind the lossy relay.
		Mark("host-ready");
		foreach (bool _ in Until(() => Has("finished-client"), 300 * Second)) yield return true;
		Fact(!_timedOut, "the client finished");
	}

	private void OnHit(ProjectileHit hit, byte definitionId)
	{
		if (definitionId == WeaponCatalog.Rifle && hit.VictimPeerId == 0 && hit.Point.X < WallFaceX + 0.5f)
		{
			_impacts.Add(hit.Point);
		}
	}

	// ---- the client --------------------------------------------------------------------

	private IEnumerator<bool> Client()
	{
		foreach (bool _ in Join()) yield return true;
		PlayerCombat local = CombatManager.Instance?.Local;
		if (local is not { IsAlive: true })
		{
			yield break;
		}

		foreach (bool _ in Until(() => Has("host-ready"), 120 * Second)) yield return true;
		Fact(!_timedOut, "the host is done with its wall");
		Fact(local.Loadout.Build == PrimaryBuild.Default, $"the default build: {WeaponCatalog.Describe(local.Loadout)}");

		CombatManager.Instance.PredictionDirections += OnAdopted;
		LocalInputSampler sampler = Sampler();
		var random = new Random(7);

		// Ten-round bursts with the aim moved between them, and the legs going for half of
		// them, until every magazine is spent; an empty magazine reloads on the next pull.
		int bursts = 0;
		while (bursts < 40 && (local.Weapons[SimConfig.LargeSlot].Ammo > 0 || local.Weapons[SimConfig.LargeSlot].Reserve > 0))
		{
			sampler?.Align(sampler.Yaw + (float)((random.NextDouble() - 0.5) * 0.6),
				Mathf.Clamp((float)((random.NextDouble() - 0.3) * 0.5), -0.4f, 0.4f));
			if (bursts % 2 == 1)
			{
				Input.ActionPress("move_forward");
			}

			foreach (bool _ in Hold("fire", 57)) yield return true;
			Input.ActionRelease("move_forward");
			foreach (bool _ in Wait(local.Weapons[SimConfig.LargeSlot].IsReloading ? 3 * Second : 20)) yield return true;
			bursts++;
		}

		// Every prediction acknowledged.
		foreach (bool _ in Wait(2 * Second)) yield return true;
		CombatManager.Instance.PredictionDirections -= OnAdopted;

		int apart = _apart.Count(a => a > SameDirection);
		float share = _apart.Count == 0 ? 1f : apart / (float)_apart.Count;
		Measured($"{bursts} bursts; {_apart.Count} shots adopted; {apart} left in a different direction"
			+ $" (largest {F(_apart.DefaultIfEmpty(0f).Max() * 180f / Mathf.Pi, "0.000000")}°)");
		Measured($"relay and queue: {NetworkManager.Instance?.Tick} ticks; alive {local.IsAlive}");
		Fact(_apart.Count >= 150, $"most of the 180 rounds were predicted and adopted: {_apart.Count}");
		Fact(share <= 0.01f, $"server and client put {F(share * 100f, "0.00")} % of shots in different directions (≤ 1 % keeps the kick off the record, D39)");
	}

	private void OnAdopted(uint id, uint tick, Vector3 predicted, Vector3 server) =>
		_apart.Add(OnTheWire(predicted).AngleTo(server.Normalized()));

	/// <summary>A direction as the spawn record carries it: its two look angles, quantized (<see cref="ProjectileCodec.EncodeSpawn"/>).</summary>
	private static Vector3 OnTheWire(Vector3 direction)
	{
		Sim.Aim.Angles(direction, out float yaw, out float pitch);
		return Sim.Aim.Direction(Quantize.U16ToYaw(Quantize.YawToU16(yaw)), Quantize.I16ToPitch(Quantize.PitchToI16(pitch)))
			.Normalized();
	}
}
