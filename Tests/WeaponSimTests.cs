using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

public class WeaponSimTests
{
	private static WeaponStats Pistol() =>
		new(FireMode.Semi, WeaponStats.TicksPerShot(400f), magazineSize: 12, reloadTicks: 90, damage: 25f);

	private static WeaponStats Rifle() =>
		new(FireMode.Auto, WeaponStats.TicksPerShot(600f), magazineSize: 30, reloadTicks: 120, damage: 20f);

	private static WeaponStats Launcher() =>
		new(FireMode.Single, WeaponStats.TicksPerShot(60f), magazineSize: 1, reloadTicks: 150, damage: 90f);

	private static WeaponStats Hammer() =>
		new(FireMode.Semi, WeaponStats.TicksPerShot(60f), magazineSize: 0, reloadTicks: 0, damage: 75f,
			isMelee: true, rangeMeters: 2.5f, sweepRadiusMeters: 0.35f);

	private static InputContext Input(InputButtons held, InputButtons previous = InputButtons.None) =>
		new(InputFrame.Create(0, 0f, 0f, 0f, 0f, held), (ushort)previous, SimConfig.TickDelta);

	/// <summary>Holds the trigger from <paramref name="fromTick"/> and counts the shots.</summary>
	private static int FireFor(ref WeaponState state, in WeaponStats stats, uint fromTick, int ticks,
		bool holdTrigger = true)
	{
		int shots = 0;
		InputButtons previous = InputButtons.None;
		for (int i = 0; i < ticks; i++)
		{
			InputButtons held = holdTrigger || i == 0 ? InputButtons.Fire : InputButtons.None;
			if (WeaponSim.Step(ref state, stats, Input(held, previous), fromTick + (uint)i) == WeaponAction.Fire)
			{
				shots++;
			}
			previous = held;
		}
		return shots;
	}

	[Fact]
	public void RpmBecomesAWholeNumberOfTicks()
	{
		// 600 RPM is 10 rounds a second, which is a shot every 6 ticks at 60 Hz.
		Assert.Equal(6, WeaponStats.TicksPerShot(600f));
		Assert.Equal(9, WeaponStats.TicksPerShot(400f));

		// Never zero, whatever nonsense a resource carries: a weapon that fires on
		// every tick would empty a magazine in a fifth of a second, but one that
		// fires infinitely often inside a tick is a divide by zero.
		Assert.Equal(1, WeaponStats.TicksPerShot(0f));
		Assert.Equal(1, WeaponStats.TicksPerShot(-100f));
		Assert.Equal(1, WeaponStats.TicksPerShot(100_000f));
	}

	[Fact]
	public void AutoFiresAtItsRateWhileHeld()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);

		// One second of held trigger at 600 RPM: the first tick fires, then every
		// sixth after it.
		int shots = FireFor(ref state, stats, 0, 60);

		Assert.Equal(10, shots);
		Assert.Equal(20, state.Ammo);
	}

	[Fact]
	public void SemiFiresOncePerPull()
	{
		WeaponStats stats = Pistol();
		WeaponState state = WeaponState.Ready(1, stats);

		int shots = FireFor(ref state, stats, 0, 60);

		Assert.Equal(1, shots);
		Assert.Equal(11, state.Ammo);
	}

	[Fact]
	public void SemiCannotOutrunItsRateOfFire()
	{
		WeaponStats stats = Pistol();
		WeaponState state = WeaponState.Ready(1, stats);
		int shots = 0;

		// Trigger pulled on every other tick — faster than the weapon cycles.
		for (uint tick = 0; tick < 60; tick++)
		{
			InputButtons held = tick % 2 == 0 ? InputButtons.Fire : InputButtons.None;
			InputButtons previous = tick % 2 == 0 ? InputButtons.None : InputButtons.Fire;
			if (WeaponSim.Step(ref state, stats, Input(held, previous), tick) == WeaponAction.Fire)
			{
				shots++;
			}
		}

		// 9 ticks per shot, and the trigger is only up on even ticks, so the shots
		// land on 0, 10, 20, 30, 40 and 50: six in a second, not the thirty a player
		// mashing the key asked for.
		Assert.Equal(6, shots);
	}

	[Fact]
	public void MagazineRunsDryAndReloads()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);

		int shots = FireFor(ref state, stats, 0, 30 * 6);
		Assert.Equal(30, shots);
		Assert.Equal(0, state.Ammo);

		// The next trigger pull on an empty magazine starts a reload rather than
		// clicking, and nothing fires while it runs.
		Assert.Equal(WeaponAction.ReloadStart,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire, InputButtons.Fire), 200));
		Assert.True(state.IsReloading);
		Assert.Equal(0, FireFor(ref state, stats, 201, stats.ReloadTicks - 1));

		Assert.Equal(WeaponAction.ReloadFinish,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire, InputButtons.Fire), 200 + (uint)stats.ReloadTicks));
		Assert.Equal(30, state.Ammo);
	}

	[Fact]
	public void ReloadDoesNotFireOnItsLastTick()
	{
		// A held trigger that fires on the same tick the magazine seats would make a
		// reload finish half a shot early, and differently on a client that replayed
		// the tick.
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);
		state.Ammo = 0;

		WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 100);
		uint finishTick = state.ReloadEndTick;

		Assert.Equal(WeaponAction.ReloadFinish,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire, InputButtons.Fire), finishTick));
		Assert.Equal(WeaponAction.Fire,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire, InputButtons.Fire), finishTick + 1));
	}

	[Fact]
	public void ManualReloadIsIgnoredOnAFullMagazine()
	{
		WeaponStats stats = Pistol();
		WeaponState state = WeaponState.Ready(1, stats);

		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), 10));
		Assert.False(state.IsReloading);
	}

	[Fact]
	public void ManualReloadTopsUpAPartialMagazine()
	{
		WeaponStats stats = Pistol();
		WeaponState state = WeaponState.Ready(1, stats);
		state.Ammo = 4;

		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), 10));
		Assert.Equal(WeaponAction.ReloadFinish,
			WeaponSim.Step(ref state, stats, Input(InputButtons.None), 10 + (uint)stats.ReloadTicks));
		Assert.Equal(12, state.Ammo);
	}

	[Fact]
	public void SingleShotCyclesBetweenRounds()
	{
		WeaponStats stats = Launcher();
		WeaponState state = WeaponState.Ready(4, stats);

		Assert.Equal(WeaponAction.Fire, WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 0));
		Assert.Equal(0, state.Ammo);

		// Pulling again cycles the launcher; the shot comes after the reload.
		Assert.Equal(WeaponAction.ReloadStart,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 60));
		Assert.Equal(WeaponAction.ReloadFinish,
			WeaponSim.Step(ref state, stats, Input(InputButtons.None), 60 + (uint)stats.ReloadTicks));
		Assert.Equal(1, state.Ammo);
	}

	[Fact]
	public void MeleeNeverRunsOutOfAmmunition()
	{
		WeaponStats stats = Hammer();
		WeaponState state = WeaponState.Ready(0, stats);

		int swings = FireFor(ref state, stats, 0, 600, holdTrigger: false);

		Assert.Equal(1, swings);
		Assert.Equal(0, state.Ammo);
		Assert.True(stats.HasUnlimitedAmmo);
	}

	[Fact]
	public void WeaponWithoutAReloadDryFires()
	{
		// A magazine that cannot be refilled is the one case where the trigger does
		// nothing at all, and it should say so rather than silently doing nothing.
		var stats = new WeaponStats(FireMode.Semi, 6, magazineSize: 1, reloadTicks: 0, damage: 10f);
		WeaponState state = WeaponState.Ready(7, stats);

		Assert.Equal(WeaponAction.Fire, WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 0));
		Assert.Equal(WeaponAction.DryFire,
			WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 60));
	}

	[Fact]
	public void SameInputsProduceTheSameShots()
	{
		// The client predicts a tracer by running exactly this function on exactly
		// this frame (docs/NETCODE.md §4.3); if it drifted from the server's copy the
		// prediction would be worse than useless.
		WeaponStats stats = Rifle();
		WeaponState a = WeaponState.Ready(3, stats);
		WeaponState b = WeaponState.Ready(3, stats);

		int shotsA = FireFor(ref a, stats, 500, 300);
		int shotsB = FireFor(ref b, stats, 500, 300);

		Assert.Equal(shotsA, shotsB);
		Assert.Equal(a.Ammo, b.Ammo);
		Assert.Equal(a.NextFireTick, b.NextFireTick);
		Assert.Equal(a.ReloadEndTick, b.ReloadEndTick);
	}

	[Fact]
	public void SlotSelectionIsEdgeTriggered()
	{
		Assert.Equal(1, WeaponSim.SelectSlot(0, Input(InputButtons.Weapon2)));
		Assert.Equal(2, WeaponSim.SelectSlot(0, Input(InputButtons.Weapon3)));
		Assert.Equal(0, WeaponSim.SelectSlot(0, Input(InputButtons.Weapon1)));

		// Held, not pressed: a key held across a tick boundary must not re-select,
		// or a replayed tick and the original would disagree.
		Assert.Equal(2, WeaponSim.SelectSlot(2, Input(InputButtons.Weapon2, InputButtons.Weapon2)));

		Assert.Equal(1, WeaponSim.SelectSlot(1, Input(InputButtons.None)));
	}

	[Fact]
	public void LoadoutIndexesBySlot()
	{
		var loadout = new LoadoutSelection { Melee = 0, Sidearm = 1, Large = 4 };

		Assert.Equal(0, loadout[0]);
		Assert.Equal(1, loadout[1]);
		Assert.Equal(4, loadout[2]);
	}

	[Fact]
	public void SecondsToTicksRoundsToAWholeTick()
	{
		Assert.Equal(60, WeaponStats.SecondsToTicks(1f));
		Assert.Equal(90, WeaponStats.SecondsToTicks(1.5f));
		Assert.Equal(0, WeaponStats.SecondsToTicks(0f));
		Assert.Equal(1, WeaponStats.SecondsToTicks(0.001f));
	}

	[Fact]
	public void WeaponFlagsRoundTrip()
	{
		foreach (Team team in new[] { Team.GroundForce, Team.Strategist })
		{
			for (int slot = 0; slot < SimConfig.WeaponSlots; slot++)
			{
				byte packed = WeaponFlags.Pack(slot, reloading: true, team);
				Assert.Equal(slot, WeaponFlags.Slot(packed));
				Assert.True(WeaponFlags.IsReloading(packed));
				Assert.Equal(team, WeaponFlags.TeamOf(packed));

				packed = WeaponFlags.Pack(slot, reloading: false, team);
				Assert.Equal(slot, WeaponFlags.Slot(packed));
				Assert.False(WeaponFlags.IsReloading(packed));
				Assert.Equal(team, WeaponFlags.TeamOf(packed));
			}
		}

		// A byte off the wire carries whatever a hostile client put in it.
		Assert.InRange(WeaponFlags.Slot(0xFF), 0, SimConfig.WeaponSlots - 1);
	}

	[Fact]
	public void WeaponFlagsCarryThePlatformAndTheFireMode()
	{
		// Record v3's half of the byte (docs/LOADOUT_V2.md §10.1): the build's platform and
		// the primary's fire mode, alongside everything else it already said.
		foreach (Platform platform in new[] { Platform.None, Platform.Rifle, Platform.Pump })
		{
			foreach (FireMode mode in new[] { FireMode.Semi, FireMode.Auto })
			{
				byte packed = WeaponFlags.Pack(1, reloading: true, Team.Strategist, platform, mode);
				Assert.Equal(platform, WeaponFlags.PlatformOf(packed));
				Assert.Equal(mode, WeaponFlags.ModeOf(packed));
				Assert.Equal(1, WeaponFlags.Slot(packed));
				Assert.True(WeaponFlags.IsReloading(packed));
				Assert.Equal(Team.Strategist, WeaponFlags.TeamOf(packed));
				Assert.Equal(0, packed & 0x80);
			}
		}

		// A pump says semi: it has no selector, and fires in its own mode.
		Assert.Equal(FireMode.Semi, WeaponFlags.ModeOf(WeaponFlags.Pack(2, false, Team.GroundForce, Platform.Pump, FireMode.Pump)));
	}

	[Fact]
	public void WeaponFlagsWithNoPlatformSayNoPrimary()
	{
		Assert.Equal(Platform.None, WeaponFlags.PlatformOf(WeaponFlags.Pack(2, reloading: false, Team.GroundForce)));
		Assert.Equal(Platform.None, WeaponFlags.PlatformOf(0));

		// The two bits' fourth value is no platform this build has; a kit read from it is sanitized.
		Assert.Equal((Platform)3, WeaponFlags.PlatformOf(0x30));
		Assert.Equal(PrimaryBuild.Default, PrimaryBuild.Sanitize(new PrimaryBuild { Platform = (Platform)3 }, PrimaryParts.Plan));

		byte flags = WeaponFlags.Pack(2, true, Team.GroundForce, Platform.Rifle, FireMode.Auto);
		Assert.Equal(Platform.Pump, WeaponFlags.PlatformOf(WeaponFlags.WithPlatform(flags, Platform.Pump)));
		Assert.Equal(flags & 0xCF, WeaponFlags.WithPlatform(flags, Platform.Pump) & 0xCF);
	}

	[Fact]
	public void WeaponFlagsFromBeforeTheLockerStillReadTheSame()
	{
		// Bits 0-3 are where they always were, so an old byte decodes to the same slot,
		// reload and side it always did.
		byte old = WeaponFlags.Pack(2, reloading: true, Team.Strategist);
		byte now = WeaponFlags.Pack(2, reloading: true, Team.Strategist, Platform.Pump, FireMode.Auto);
		Assert.Equal(old, (byte)(now & 0x0F));
	}

	// ---- the accuracy cone's seed (docs/IMPLEMENTATION_PLAN.md §7) ---------

	[Fact]
	public void EveryRoundFiredAdvancesTheShotIndex()
	{
		// The shot index is half the seed of the accuracy cone, so it has to count
		// rounds and not ticks.
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);

		int shots = FireFor(ref state, stats, 0, 60);

		Assert.Equal(shots, (int)state.ShotIndex);
	}

	[Fact]
	public void ADryTriggerDoesNotAdvanceTheShotIndex()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);

		WeaponSim.Step(ref state, stats, Input(InputButtons.None), 0);

		Assert.Equal(0u, state.ShotIndex);
	}

	[Fact]
	public void AFreshWeaponStartsItsShotIndexAtZero()
	{
		// A respawn re-arms every slot, so each life's first round is seeded the same
		// way — which is fine, because the seed also carries who fired it.
		WeaponState state = WeaponState.Ready(3, Rifle());

		Assert.Equal(0u, state.ShotIndex);
	}

	[Fact]
	public void TwoProcessesRunningTheSameInputsAgreeOnEveryShotDirection()
	{
		// This is the property the whole predicted-tracer arrangement rests on: the
		// server and the owning client step the identical weapon over the identical
		// frames, so they derive the identical cone offsets without exchanging a byte
		// (docs/NETCODE.md §4.3).
		var stats = new WeaponStats(FireMode.Auto, WeaponStats.TicksPerShot(600f), magazineSize: 30,
			reloadTicks: 120, damage: 20f, spreadRadians: Spread.ConeFromDegrees(3f));

		WeaponState server = WeaponState.Ready(3, stats);
		WeaponState client = WeaponState.Ready(3, stats);
		var aim = new Godot.Vector3(0f, 0f, -1f);

		InputButtons previous = InputButtons.None;
		int compared = 0;

		for (uint tick = 0; tick < 120; tick++)
		{
			InputContext input = Input(InputButtons.Fire, previous);

			WeaponAction serverAction = WeaponSim.Step(ref server, stats, input, tick);
			WeaponAction clientAction = WeaponSim.Step(ref client, stats, input, tick);
			Assert.Equal(serverAction, clientAction);

			if (serverAction == WeaponAction.Fire)
			{
				Assert.Equal(WeaponSim.FireDirection(server, stats, ownerId: 5, aim),
					WeaponSim.FireDirection(client, stats, ownerId: 5, aim));
				compared++;
			}

			previous = InputButtons.Fire;
		}

		Assert.True(compared > 10, "the weapon never fired, so nothing was compared");
	}

	// ---- finite primary ammunition (docs/LOADOUT.md §4.2) ----------------------

	/// <summary>Steps a reload through to its end, from a press of the key on <paramref name="tick"/>.</summary>
	private static WeaponAction ReloadThrough(ref WeaponState state, in WeaponStats stats, uint tick)
	{
		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), tick));
		return WeaponSim.Step(ref state, stats, Input(InputButtons.None, InputButtons.Reload),
			tick + (uint)stats.ReloadTicks);
	}

	[Fact]
	public void AReloadTakesItsRoundsFromTheReserve()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats, reserve: 90);
		Assert.Equal(10, FireFor(ref state, stats, fromTick: 0, ticks: 60));
		Assert.Equal(20, state.Ammo);

		Assert.Equal(WeaponAction.ReloadFinish, ReloadThrough(ref state, stats, 100));
		Assert.Equal(30, state.Ammo);
		Assert.Equal(80, state.Reserve);
	}

	[Fact]
	public void APartialReloadIsWhatTheReserveHas()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats, reserve: 7);
		state.Ammo = 0;

		Assert.Equal(WeaponAction.ReloadFinish, ReloadThrough(ref state, stats, 10));
		Assert.Equal(7, state.Ammo);
		Assert.Equal(0, state.Reserve);
	}

	[Fact]
	public void WithNothingSpareThereIsNoReloadAndTheTriggerDryFires()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats, reserve: 0);
		Assert.Equal(30, FireFor(ref state, stats, fromTick: 0, ticks: 600));
		Assert.Equal(0, state.Ammo);

		// The key does nothing, and the trigger clicks rather than reloading itself.
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), 700));
		Assert.Equal(WeaponAction.DryFire, WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 701));
		Assert.False(state.IsReloading);

		// A magazine with rounds in it and nothing spare does not reload either.
		WeaponState partial = WeaponState.Ready(3, stats, reserve: 0);
		partial.Ammo = 12;
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref partial, stats, Input(InputButtons.Reload), 5));
	}

	[Fact]
	public void TheLauncherCyclesOneRoundOfItsReserveEachShot()
	{
		WeaponStats stats = Launcher();
		WeaponState state = WeaponState.Ready(4, stats, reserve: 2);
		int shots = 0;
		InputButtons previous = InputButtons.None;

		// Pressed again every tick it can be: fire, cycle, fire, cycle, fire, then a click.
		for (uint tick = 0; tick < 2000; tick++)
		{
			InputButtons held = tick % 2 == 0 ? InputButtons.Fire : InputButtons.None;
			if (WeaponSim.Step(ref state, stats, Input(held, previous), tick) == WeaponAction.Fire)
			{
				shots++;
			}

			previous = held;
		}

		Assert.Equal(3, shots);
		Assert.Equal(0, state.Reserve);
		Assert.Equal(0, state.Ammo);
	}

	[Fact]
	public void AnUnlimitedReserveReloadsForever()
	{
		// A unit's weapon, the pistol and every mounted gun: what Ready gives by default.
		WeaponStats stats = Pistol();
		WeaponState state = WeaponState.Ready(1, stats);
		Assert.Equal(-1, state.Reserve);
		Assert.True(state.HasUnlimitedReserve);

		for (int i = 0; i < 20; i++)
		{
			state.Ammo = 0;
			Assert.Equal(WeaponAction.ReloadFinish, ReloadThrough(ref state, stats, (uint)(1000 * (i + 1))));
			Assert.Equal(12, state.Ammo);
			Assert.Equal(-1, state.Reserve);
		}
	}

	[Fact]
	public void AnEmptySlotDoesNothingAndCannotBeSelected()
	{
		WeaponState empty = WeaponState.Empty;
		Assert.True(empty.IsEmpty);

		// Its stats are the default ones, which read as a weapon with nothing to run dry.
		WeaponStats none = default;
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref empty, none, Input(InputButtons.Fire), 1));
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref empty, none, Input(InputButtons.Reload), 2));

		const int NoLarge = 0b011;
		Assert.Equal(1, WeaponSim.SelectSlot(1, Input(InputButtons.Weapon3), NoLarge));
		Assert.Equal(0, WeaponSim.SelectSlot(1, Input(InputButtons.Weapon1), NoLarge));
		Assert.Equal(2, WeaponSim.SelectSlot(1, Input(InputButtons.Weapon3)));
	}

	[Fact]
	public void AFiniteReserveIsStillAPureFunctionOfItsArguments()
	{
		WeaponStats stats = Rifle();
		WeaponState a = WeaponState.Ready(3, stats, reserve: 45);
		WeaponState b = WeaponState.Ready(3, stats, reserve: 45);
		InputButtons previous = InputButtons.None;

		for (uint tick = 0; tick < 1500; tick++)
		{
			InputButtons held = tick % 400 == 399 ? InputButtons.Reload : InputButtons.Fire;
			InputContext input = Input(held, previous);
			Assert.Equal(WeaponSim.Step(ref a, stats, input, tick), WeaponSim.Step(ref b, stats, input, tick));
			previous = held;
		}

		Assert.Equal(a.Ammo, b.Ammo);
		Assert.Equal(a.Reserve, b.Reserve);
		Assert.Equal(0, a.Reserve);
	}

	[Fact]
	public void AWeaponWithNoConeShootsExactlyWhereItIsPointed()
	{
		// All four of M2's weapons author zero degrees, so this is the path every
		// existing shot takes.
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);
		var aim = new Godot.Vector3(0f, 0.25f, -1f).Normalized();

		WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 0);

		Assert.Equal(aim, WeaponSim.FireDirection(state, stats, ownerId: 5, aim));
	}

	// ---- select fire (docs/LOADOUT_V2.md LR-D26) --------------------------------------

	private static WeaponStats SelectFire(FireMode start, int ticks = 6) =>
		new(start, ticks, magazineSize: 30, reloadTicks: 132, damage: 0f, selectFire: true);

	[Fact]
	public void ASelectFireWeapon_StartsInItsStatsMode_AndTheSelectorSwitchesIt()
	{
		WeaponStats stats = SelectFire(FireMode.Auto);
		WeaponState state = WeaponState.Ready(3, stats);
		Assert.Equal(FireMode.Auto, WeaponSim.ModeOf(state, stats));
		Assert.Equal(10, FireFor(ref state, stats, 0, 60));

		Assert.True(WeaponSim.SwitchFireMode(ref state, stats));
		Assert.Equal(FireMode.Semi, WeaponSim.ModeOf(state, stats));
		Assert.Equal(1, FireFor(ref state, stats, 100, 60));

		Assert.True(WeaponSim.SwitchFireMode(ref state, stats));
		Assert.Equal(FireMode.Auto, WeaponSim.ModeOf(state, stats));
	}

	[Fact]
	public void InSemi_ASelectFireWeapon_FiresAtMostAtItsCadence()
	{
		// The .308 at 30 ticks (LR-D26): presses every other tick for a second fire twice.
		WeaponStats stats = SelectFire(FireMode.Semi, ticks: 30);
		WeaponState state = WeaponState.Ready(3, stats);
		int shots = 0;
		for (uint tick = 0; tick < 60; tick++)
		{
			InputButtons held = tick % 2 == 0 ? InputButtons.Fire : InputButtons.None;
			InputButtons previous = tick % 2 == 0 ? InputButtons.None : InputButtons.Fire;
			if (WeaponSim.Step(ref state, stats, Input(held, previous), tick) == WeaponAction.Fire)
			{
				shots++;
			}
		}

		Assert.Equal(2, shots);

		// And held in auto, the same two.
		WeaponState auto = WeaponState.Ready(3, SelectFire(FireMode.Auto, ticks: 30));
		Assert.Equal(2, FireFor(ref auto, SelectFire(FireMode.Auto, ticks: 30), 0, 60));
	}

	[Fact]
	public void AWeaponWithoutASelector_IgnoresIt()
	{
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats);
		WeaponState before = state;
		Assert.False(WeaponSim.SwitchFireMode(ref state, stats));
		Assert.Equal(before, state);

		// A selected mode on a weapon without a selector is not the one it fires in.
		state.Mode = FireMode.Semi;
		Assert.Equal(FireMode.Auto, WeaponSim.ModeOf(state, stats));
		Assert.False(WeaponSim.SwitchFireMode(ref state, Pump()));
	}

	[Fact]
	public void TheFireModeKey_SwitchesTheSelectorOnItsPress_AndDoesNothingElseThatTick()
	{
		// LR4 (#122): the fire_mode action is a button on the frame, stepped where the trigger
		// is, so the server and the owning client move the selector on the same tick.
		Assert.Equal(1 << 13, (int)InputButtons.FireMode);
		WeaponStats stats = SelectFire(FireMode.Semi, ticks: 30);
		WeaponState state = WeaponState.Ready(22, stats);

		Assert.Equal(WeaponAction.SwitchMode,
			WeaponSim.Step(ref state, stats, Input(InputButtons.FireMode | InputButtons.Fire), 10));
		Assert.Equal(FireMode.Auto, WeaponSim.ModeOf(state, stats));
		Assert.Equal(stats.MagazineSize, state.Ammo);

		// Held, it is not pressed again.
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, stats,
			Input(InputButtons.FireMode, InputButtons.FireMode), 11));
		Assert.Equal(FireMode.Auto, WeaponSim.ModeOf(state, stats));

		// The battle rifle's .308 held in auto: a round every 30 ticks (select_fire.json).
		Assert.Equal(2, FireFor(ref state, stats, 12, 60));
	}

	[Fact]
	public void TheFireModeKey_IsIgnoredByAWeaponWithoutASelector()
	{
		foreach (WeaponStats stats in new[] { Rifle(), Pistol(), Pump() })
		{
			WeaponState state = WeaponState.Ready(3, stats);
			WeaponState before = state;
			Assert.NotEqual(WeaponAction.SwitchMode, WeaponSim.Step(ref state, stats, Input(InputButtons.FireMode), 5));
			Assert.Equal(before.Mode, state.Mode);
		}
	}

	// ---- the pump (docs/LOADOUT_V2.md §4.7, LR-D6) ------------------------------------

	/// <summary>The default pump: 12 ga, an 8-shell tube, a 45-tick cycle and a shell every 27 ticks (0.45 s).</summary>
	private static WeaponStats Pump() => PrimaryBuild.Stats(PrimaryBuild.DefaultPump, PrimaryParts.Plan).Weapon;

	private static WeaponStats Hesh() => PrimaryBuild.Stats(
		PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, PrimaryBuild.BarrelStandard, PrimaryBuild.StockFull,
			PrimaryBuild.TubeFull), PrimaryParts.Plan).Weapon;

	[Fact]
	public void APump_FiresOnceAPull_ThenCycles_80RpmFor12Gauge_40ForHesh()
	{
		WeaponStats pump = Pump();
		Assert.Equal(FireMode.Pump, pump.Mode);
		Assert.Equal(45, pump.TicksBetweenShots);
		Assert.Equal(80f, SimConfig.TickRate * 60f / pump.TicksBetweenShots);
		Assert.Equal(90, Hesh().TicksBetweenShots);
		Assert.Equal(40f, SimConfig.TickRate * 60f / Hesh().TicksBetweenShots);

		// Held: one shot, not one a cycle.
		WeaponState state = WeaponState.Ready(20, pump, reserve: 12);
		Assert.Equal(1, FireFor(ref state, pump, 0, 120));

		// Pulled every other tick: a shot on the first pull once each 45-tick cycle is over.
		state = WeaponState.Ready(20, pump, reserve: 12);
		var fired = new System.Collections.Generic.List<uint>();
		for (uint tick = 0; tick < 200; tick++)
		{
			InputButtons held = tick % 2 == 0 ? InputButtons.Fire : InputButtons.None;
			InputButtons previous = tick % 2 == 0 ? InputButtons.None : InputButtons.Fire;
			if (WeaponSim.Step(ref state, pump, Input(held, previous), tick) == WeaponAction.Fire)
			{
				fired.Add(tick);
			}
		}

		Assert.Equal(new uint[] { 0, 46, 92, 138, 184 }, fired.ToArray());
	}

	/// <summary>Steps a pump's reload from a press of the key on <paramref name="tick"/> until it finishes, pulling the trigger on <paramref name="pullAt"/>.</summary>
	private static (int Shells, uint Finished) LoadShells(ref WeaponState state, in WeaponStats stats, uint tick,
		uint pullAt = uint.MaxValue)
	{
		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), tick));
		int shells = 0;
		InputButtons previous = InputButtons.Reload;
		for (uint t = tick + 1; t < tick + 2000; t++)
		{
			InputButtons held = t == pullAt ? InputButtons.Fire : InputButtons.None;
			short before = state.Ammo;
			WeaponAction action = WeaponSim.Step(ref state, stats, Input(held, previous), t);
			Assert.InRange(state.Ammo, (short)0, (short)stats.MagazineSize);
			shells += state.Ammo - before;
			previous = held;
			if (action == WeaponAction.ReloadFinish)
			{
				return (shells, t);
			}

			Assert.True(action is WeaponAction.None or WeaponAction.ReloadShell, action.ToString());
		}

		throw new Xunit.Sdk.XunitException("the reload never finished");
	}

	[Fact]
	public void APumpReload_MovesOneShellAtATime_UntilTheTubeIsFull()
	{
		WeaponStats pump = Pump();
		WeaponState state = WeaponState.Ready(20, pump, reserve: 24);
		state.Ammo = 3;
		(int shells, uint finished) = LoadShells(ref state, pump, 100);

		Assert.Equal(5, shells);
		Assert.Equal(8, state.Ammo);
		Assert.Equal(19, state.Reserve);
		Assert.Equal(100u + (5u * (uint)pump.ReloadTicks), finished);
		Assert.Equal(27, pump.ReloadTicks);
		Assert.False(state.IsReloading);
	}

	[Fact]
	public void APumpReload_ReportsEachShell()
	{
		WeaponStats pump = Pump();
		WeaponState state = WeaponState.Ready(20, pump, reserve: 24);
		state.Ammo = 6;
		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, pump, Input(InputButtons.Reload), 0));
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, pump, Input(InputButtons.None), 26));
		Assert.Equal(WeaponAction.ReloadShell, WeaponSim.Step(ref state, pump, Input(InputButtons.None), 27));
		Assert.Equal(7, state.Ammo);
		Assert.Equal(WeaponAction.ReloadFinish, WeaponSim.Step(ref state, pump, Input(InputButtons.None), 54));
		Assert.Equal(8, state.Ammo);
	}

	[Fact]
	public void PullingTheTrigger_EndsThePumpsReload_AfterTheShellGoingIn()
	{
		WeaponStats pump = Pump();
		WeaponState state = WeaponState.Ready(20, pump, reserve: 24);
		state.Ammo = 0;

		// Pulled half-way through the third shell: that shell goes in, and the reload ends.
		(int shells, uint finished) = LoadShells(ref state, pump, 0, pullAt: (2 * 27) + 10);
		Assert.Equal(3, shells);
		Assert.Equal(3, state.Ammo);
		Assert.Equal(21, state.Reserve);
		Assert.Equal(81u, finished);

		// The next pull fires.
		Assert.Equal(WeaponAction.Fire, WeaponSim.Step(ref state, pump, Input(InputButtons.Fire), finished + 1));
		Assert.Equal(2, state.Ammo);
	}

	[Fact]
	public void AnEmptyReserve_StopsThePumpsReload()
	{
		WeaponStats pump = Pump();
		WeaponState state = WeaponState.Ready(20, pump, reserve: 2);
		state.Ammo = 1;
		(int shells, _) = LoadShells(ref state, pump, 0);
		Assert.Equal(2, shells);
		Assert.Equal(3, state.Ammo);
		Assert.Equal(0, state.Reserve);

		// Nothing to load: the key does nothing, and an empty tube clicks.
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, pump, Input(InputButtons.Reload), 500));
		state.Ammo = 0;
		Assert.Equal(WeaponAction.DryFire, WeaponSim.Step(ref state, pump, Input(InputButtons.Fire), 600));
	}

	[Fact]
	public void ThePumpsTube_NeverHoldsMoreThanItsCapacity()
	{
		WeaponStats hesh = Hesh();
		Assert.Equal(2, hesh.MagazineSize);
		Assert.Equal(75, hesh.ReloadTicks);
		WeaponState state = WeaponState.Ready(21, hesh, reserve: 6);

		// A full tube does not reload.
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, hesh, Input(InputButtons.Reload), 0));

		// An empty one, pulled on, starts loading by itself and stops at two.
		state.Ammo = 0;
		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, hesh, Input(InputButtons.Fire), 10));
		short most = 0;
		for (uint tick = 11; tick < 400; tick++)
		{
			WeaponSim.Step(ref state, hesh, Input(InputButtons.None), tick);
			most = System.Math.Max(most, state.Ammo);
		}

		Assert.Equal(2, most);
		Assert.Equal(2, state.Ammo);
		Assert.Equal(4, state.Reserve);
	}

	[Fact]
	public void AMagazineReload_IsUnchangedByThePump()
	{
		// A rifle's trigger during its reload does not end it: the magazine goes in whole.
		WeaponStats stats = Rifle();
		WeaponState state = WeaponState.Ready(3, stats, reserve: 90);
		state.Ammo = 5;
		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, stats, Input(InputButtons.Reload), 0));
		Assert.Equal(WeaponAction.None, WeaponSim.Step(ref state, stats, Input(InputButtons.Fire), 10));
		Assert.Equal(WeaponAction.ReloadFinish,
			WeaponSim.Step(ref state, stats, Input(InputButtons.None, InputButtons.Fire), (uint)stats.ReloadTicks));
		Assert.Equal(30, state.Ammo);
		Assert.Equal(65, state.Reserve);
	}
}
