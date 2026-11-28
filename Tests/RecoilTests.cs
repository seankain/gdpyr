using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Recoil and cones (docs/LOADOUT_V2.md §4.5, LR-D16, LR-D17, #116): a shot leaves at the
/// kick accumulated before it and adds its own; recovery waits eight ticks; cones come
/// from the barrel and the stock; the step stays a pure function, and units do not kick.
/// </summary>
public class RecoilTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;
	private const int Owner = 7;
	private const float Degree = MathF.PI / 180f;

	private static readonly PrimaryBuild Default = PrimaryBuild.Default;
	private static readonly PrimaryBuild Carbine = PrimaryBuild.Rifle(PrimaryBuild.Receiver300,
		PrimaryBuild.BarrelCompact, PrimaryBuild.StockNone, PrimaryBuild.OpticIron, PrimaryBuild.MagazineStandard);
	private static readonly PrimaryBuild DrumRifle = PrimaryBuild.Rifle(PrimaryBuild.Receiver556,
		PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);
	private static readonly PrimaryBuild Marksman = PrimaryBuild.Rifle(PrimaryBuild.Receiver308,
		PrimaryBuild.BarrelMarksman, PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper,
		PrimaryBuild.MagazineStandard);
	private static readonly PrimaryBuild Battle = PrimaryBuild.Rifle(PrimaryBuild.Receiver308,
		PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping, PrimaryBuild.OpticMedium,
		PrimaryBuild.MagazineExtended);
	private static readonly PrimaryBuild AntiMateriel = PrimaryBuild.Rifle(PrimaryBuild.Receiver50,
		PrimaryBuild.BarrelMarksman, PrimaryBuild.StockStandard, PrimaryBuild.OpticSniper,
		PrimaryBuild.MagazineStandard);

	public static TheoryData<string, PrimaryBuild, float, float, float> KickTable => new()
	{
		// T11: kick a shot [deg], climb after ten rounds held in auto with no pull-down [deg], settles in [s].
		{ "default", Default, 0.30f, 3.0f, 0.18f },
		{ "carbine, CQB", Carbine, 0.74f, 7.4f, 0.26f },
		{ "automatic rifle, drum", DrumRifle, 0.255f, 2.55f, 0.18f },
		{ "marksman", Marksman, 1.25f, 1.25f, 0.29f },
		{ "battle rifle", Battle, 1.60f, 1.60f, 0.33f },
		{ "anti-materiel", AntiMateriel, 3.52f, 3.52f, 0.52f },
	};

	[Theory]
	[MemberData(nameof(KickTable))]
	public void TheKickTableHolds(string name, PrimaryBuild build, float kick, float climb, float settles)
	{
		PrimaryStats stats = PrimaryBuild.Stats(build, Parts);
		Assert.Equal(kick, stats.KickDegrees, 0.005f);
		Assert.Equal(stats.KickDegrees * Degree, stats.Recoil.KickRadians, 6);

		// Held in auto for ten rounds: what the eleventh would leave at.
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		List<(uint Tick, float Pitch)> shots = Burst(ref state, stats, rounds: 10);
		Assert.Equal(10, shots.Count);
		Recoil.Offset(state, stats.Recoil, shots[^1].Tick, out float pitch, out _);
		Assert.True(MathF.Abs(climb - (pitch / Degree)) <= 0.01f, $"{name}: {pitch / Degree}°");

		int settleTicks = Recoil.SettleTicks(stats.Recoil.KickRadians, stats.Recoil);
		Assert.InRange(settleTicks / (float)SimConfig.TickRate, settles - (1f / 60f), settles + (1f / 60f));
	}

	[Fact]
	public void TheTenthRoundOfABurst_CarriesNineKicks()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Default, Parts);
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		List<(uint Tick, float Pitch)> shots = Burst(ref state, stats, rounds: 10);

		for (int i = 0; i < shots.Count; i++)
		{
			Assert.Equal(i * 0.30f, shots[i].Pitch / Degree, 4);
		}

		// 2.7°, which is 1.41 m above the point of aim at 30 m.
		float tenth = shots[9].Pitch;
		Assert.Equal(2.7f, tenth / Degree, 4);
		Assert.Equal(1.41f, 30f * MathF.Tan(tenth), 2);
	}

	[Fact]
	public void TheShotLeaves_AtTheAimPlusTheKickBeforeIt()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Default, Parts);

		// The cones away, so the direction is the aim and the kick alone.
		var noCones = new RecoilStats(stats.Recoil.KickRadians, stats.Recoil.RecoveryRadiansPerTick,
			Parts.RifleReceivers[0].YawPattern, 0f, 0f);
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		Vector3 aim = Aim.Direction(0.4f, -0.1f);
		InputButtons previous = InputButtons.None;
		int fired = 0;
		for (uint tick = 0; fired < 5; tick++)
		{
			if (WeaponSim.Step(ref state, stats.Weapon, noCones, Input(InputButtons.Fire, previous), tick)
				== WeaponAction.Fire)
			{
				Vector3 direction = WeaponSim.FireDirection(state, stats.Weapon, noCones, Owner, aim, 1f);
				Aim.Angles(direction, out float yaw, out float pitch);
				Assert.Equal(-0.1f + state.KickPitch, pitch, 5);
				Assert.Equal(0.4f + state.KickYaw, yaw, 5);
				Assert.Equal(fired * 0.30f * Degree, state.KickPitch, 6);
				fired++;
			}

			previous = InputButtons.Fire;
		}
	}

	[Fact]
	public void Yaw_FollowsTheReceiversFixedPattern()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Carbine, Parts);
		float[] pattern = Parts.RifleReceivers[PrimaryBuild.Receiver300].YawPattern;
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		var yaws = new List<float>();
		InputButtons previous = InputButtons.None;
		for (uint tick = 0; yaws.Count < 20; tick++)
		{
			if (WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(InputButtons.Fire, previous), tick)
				== WeaponAction.Fire)
			{
				yaws.Add(state.KickYaw);
			}

			previous = InputButtons.Fire;
		}

		// Shot n leaves at the sum of the sideways kicks before it: kick × 0.35 × pattern[i mod 8].
		float sum = 0f;
		for (int n = 0; n < yaws.Count; n++)
		{
			Assert.Equal(sum, yaws[n], 5);
			Assert.Equal(stats.Recoil.KickRadians * Recoil.YawShare * pattern[n % 8], stats.Recoil.YawKick((uint)n), 6);
			sum += stats.Recoil.YawKick((uint)n);
		}

		Assert.Equal(Recoil.PatternLength, pattern.Length);
	}

	[Theory]
	[InlineData(FireMode.Auto)]
	[InlineData(FireMode.Semi)]
	public void SlowBuilds_SettleBeforeTheirNextShot(FireMode mode)
	{
		foreach (PrimaryBuild build in new[] { Marksman, Battle, AntiMateriel })
		{
			PrimaryBuild selected = build;
			selected.StartMode = mode;
			PrimaryStats stats = PrimaryBuild.Stats(selected, Parts);
			Assert.True(Recoil.SettleTicks(stats.Recoil.KickRadians, stats.Recoil) <= stats.Weapon.TicksBetweenShots);

			// Pulled at every tick the cadence allows: every shot leaves with no kick on it.
			WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
			int fired = 0;
			for (uint tick = 0; fired < 5; tick++)
			{
				InputButtons held = tick % 2 == 0 ? InputButtons.Fire : InputButtons.None;
				InputButtons previous = tick % 2 == 0 ? InputButtons.None : InputButtons.Fire;
				if (WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(held, previous), tick) == WeaponAction.Fire)
				{
					Assert.Equal(0f, state.KickPitch);
					Assert.Equal(0f, state.KickYaw);
					fired++;
				}
			}
		}
	}

	[Fact]
	public void Recovery_WaitsEightTicks_ThenReachesZeroAtTheReceiversRate()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Default, Parts);
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		const uint Shot = 100;
		Assert.Equal(WeaponAction.Fire,
			WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(InputButtons.Fire), Shot));

		float kick = stats.Recoil.KickRadians;
		for (uint after = 0; after <= Recoil.RecoveryDelayTicks; after++)
		{
			Recoil.Offset(state, stats.Recoil, Shot + after, out float pitch, out _);
			Assert.Equal(kick, pitch);
		}

		// 6°/s is 0.1° a tick: 0.3° is back three ticks later.
		float rate = stats.Recoil.RecoveryRadiansPerTick;
		Assert.Equal(0.1f * Degree, rate, 6);
		Recoil.Offset(state, stats.Recoil, Shot + 9, out float one, out _);
		Recoil.Offset(state, stats.Recoil, Shot + 10, out float two, out _);
		Recoil.Offset(state, stats.Recoil, Shot + 11, out float three, out float yaw);
		Assert.Equal(kick - rate, one, 6);
		Assert.Equal(kick - (2 * rate), two, 6);
		Assert.True(two > 0f);
		Assert.Equal(0f, three);
		Assert.Equal(0f, yaw);
		Assert.Equal(11, Recoil.SettleTicks(kick, stats.Recoil));

		Recoil.Offset(state, stats.Recoil, Shot + 1000, out float later, out _);
		Assert.Equal(0f, later);
	}

	[Fact]
	public void ABurstAfterThePause_StartsFromWhatIsLeft()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Default, Parts);
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		List<(uint Tick, float Pitch)> burst = Burst(ref state, stats, rounds: 5);
		uint last = burst[^1].Tick;

		// Five kicks are 1.5°; ten ticks after the last shot two have come back (0.2°).
		uint next = last + 10;
		Assert.Equal(WeaponAction.Fire,
			WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(InputButtons.Fire), next));
		Assert.Equal(1.3f, state.KickPitch / Degree, 4);
	}

	[Fact]
	public void TheStep_IsAPureFunctionOfItsArguments()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Carbine, Parts);
		Vector3[] first = Directions(stats, aimed: 0.5f);
		Vector3[] second = Directions(stats, aimed: 0.5f);
		Assert.Equal(first.Length, second.Length);
		for (int i = 0; i < first.Length; i++)
		{
			// Bit for bit: the server and the owning client draw the same line.
			Assert.Equal(first[i], second[i]);
		}
	}

	[Fact]
	public void UnitsWeapons_DoNotKick_AndFireExactlyAsBefore()
	{
		var lmg = new WeaponStats(FireMode.Auto, 6, 100, 240, 0f, spreadRadians: 1.2f * Degree);
		WeaponState withoutRecoil = WeaponState.Ready(9, lmg);
		WeaponState withNone = WeaponState.Ready(9, lmg);
		Vector3 aim = Aim.Direction(1.1f, 0.05f);
		InputButtons previous = InputButtons.None;
		for (uint tick = 0; tick < 120; tick++)
		{
			InputContext input = Input(InputButtons.Fire, previous);
			WeaponAction a = WeaponSim.Step(ref withoutRecoil, lmg, input, tick);
			WeaponAction b = WeaponSim.Step(ref withNone, lmg, RecoilStats.None, input, tick);
			Assert.Equal(a, b);
			Assert.Equal(withoutRecoil, withNone);
			Assert.Equal(0f, withNone.KickPitch);
			Assert.Equal(0u, withNone.LastShotTick);
			if (a == WeaponAction.Fire)
			{
				Assert.Equal(WeaponSim.FireDirection(withoutRecoil, lmg, Owner, aim),
					WeaponSim.FireDirection(withNone, lmg, RecoilStats.None, Owner, aim, 0.7f));
			}

			previous = InputButtons.Fire;
		}
	}

	[Fact]
	public void NoKick_LeavesTheAimUntouched()
	{
		Vector3 aim = new Vector3(0.3f, -0.2f, -0.93f).Normalized();
		Assert.Equal(aim, Recoil.Apply(aim, 0f, 0f));
		Assert.Equal(Vector3.Zero, Recoil.Apply(Vector3.Zero, 0.1f, 0.1f));
	}

	[Fact]
	public void TheCone_IsTheBarrelsAimed_AndTheStocksAtTheHip()
	{
		PrimaryStats stats = PrimaryBuild.Stats(Default, Parts);
		Assert.Equal(0.10f * Degree, Recoil.Cone(stats.Recoil, stats.Weapon, aimed: 1f), 6);
		Assert.Equal(1.5f * Degree, Recoil.Cone(stats.Recoil, stats.Weapon, aimed: 0f), 6);
		Assert.Equal(0.80f * Degree, Recoil.Cone(stats.Recoil, stats.Weapon, aimed: 0.5f), 6);

		// A weapon without cones of its own keeps its authored one.
		var unit = new WeaponStats(FireMode.Auto, 6, 30, 120, 0f, spreadRadians: 0.02f);
		Assert.Equal(0.02f, Recoil.Cone(RecoilStats.None, unit, 1f));
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(1f)]
	public void EveryShot_LandsInsideItsCone_AboutTheKickedAim(float aimed)
	{
		PrimaryStats stats = PrimaryBuild.Stats(Carbine, Parts);
		float cone = Recoil.Cone(stats.Recoil, stats.Weapon, aimed);
		WeaponState state = WeaponState.Ready(3, stats.Weapon, -1);
		Vector3 aim = Aim.Direction(-0.7f, 0.2f);
		float widest = 0f;
		InputButtons previous = InputButtons.None;
		for (uint tick = 0; tick < 2000; tick++)
		{
			if (WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(InputButtons.Fire, previous), tick)
				!= WeaponAction.Fire)
			{
				previous = InputButtons.Fire;
				continue;
			}

			// Every 7 ticks for 2000 ticks is far past 30 rounds: reloads are unlimited here.
			Vector3 kicked = Recoil.Apply(aim, state.KickPitch, state.KickYaw);
			Vector3 shot = WeaponSim.FireDirection(state, stats.Weapon, stats.Recoil, Owner, aim, aimed);
			float off = kicked.AngleTo(shot);
			Assert.True(off <= cone + 1e-5f, $"{off / Degree}° > {cone / Degree}°");
			widest = MathF.Max(widest, off);
			previous = InputButtons.Fire;
		}

		Assert.True(widest > cone * 0.5f);
	}

	// ---- helpers ------------------------------------------------------------------

	private static InputContext Input(InputButtons held, InputButtons previous = InputButtons.None) =>
		new(InputFrame.Create(0, 0f, 0f, 0f, 0f, held), (ushort)previous, SimConfig.TickDelta);

	/// <summary>Holds the trigger from tick 0 until <paramref name="rounds"/> have fired: each shot's tick and the kick it left at.</summary>
	private static List<(uint Tick, float Pitch)> Burst(ref WeaponState state, in PrimaryStats stats, int rounds)
	{
		var shots = new List<(uint, float)>();
		InputButtons previous = InputButtons.None;
		for (uint tick = 0; shots.Count < rounds && tick < 10_000; tick++)
		{
			if (WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(InputButtons.Fire, previous), tick)
				== WeaponAction.Fire)
			{
				shots.Add((tick, state.KickPitch));
			}

			previous = InputButtons.Fire;
		}

		return shots;
	}

	private static Vector3[] Directions(in PrimaryStats stats, float aimed)
	{
		WeaponState state = WeaponState.Ready(3, stats.Weapon, 300);
		var directions = new List<Vector3>();
		Vector3 aim = Aim.Direction(2.0f, 0.1f);
		InputButtons previous = InputButtons.None;
		for (uint tick = 0; tick < 600; tick++)
		{
			// Bursts of half a second with pauses between, so recovery is in it too.
			InputButtons held = tick % 50 < 30 ? InputButtons.Fire : InputButtons.None;
			if (WeaponSim.Step(ref state, stats.Weapon, stats.Recoil, Input(held, previous), tick) == WeaponAction.Fire)
			{
				directions.Add(WeaponSim.FireDirection(state, stats.Weapon, stats.Recoil, Owner, aim, aimed));
			}

			previous = held;
		}

		return directions.ToArray();
	}
}
