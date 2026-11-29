using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What an animated viewmodel shows (Scripts/Sim/ViewmodelAnimation.cs), from states the weapon
/// step itself produces: the launcher's fire clip from the tick its round left and for as long
/// as the clip is, its reload placed by where the drawn tick is in the reload's span, the reload
/// over the recoil, nothing for a weapon just drawn or a count that went back to zero; and where
/// the camera has to draw a muzzle flash for it to sit on a barrel drawn at another field of view.
/// </summary>
public class ViewmodelAnimationTests
{
	private const byte LauncherId = 6;
	private const float FireSeconds = 0.6f;

	/// <summary>The launcher as Weapons/launcher/launcher.tres has it: 40 RPM, one round, 2.5 s to reload.</summary>
	private static readonly WeaponStats Launcher =
		new(FireMode.Single, WeaponStats.TicksPerShot(40f), magazineSize: 1, reloadTicks: WeaponStats.SecondsToTicks(2.5f),
			damage: 0f);

	private static InputContext Pull(bool held, bool wasHeld) =>
		new(InputFrame.Create(0, 0f, 0f, 0f, 0f, held ? InputButtons.Fire : InputButtons.None),
			(ushort)(wasHeld ? InputButtons.Fire : InputButtons.None), SimConfig.TickDelta);

	private static WeaponState Loaded() => WeaponState.Ready(LauncherId, Launcher, reserve: 4);

	/// <summary>Pulls the trigger on <paramref name="tick"/>, the step the server and the owner both run.</summary>
	private static WeaponAction PullOn(ref WeaponState state, uint tick) =>
		WeaponSim.Step(ref state, Launcher, Pull(held: true, wasHeld: false), tick);

	[Fact]
	public void AWeaponJustDrawn_IsIdle()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();

		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Launcher, 10.0, FireSeconds).Clip);
	}

	[Fact]
	public void AWeaponDrawnWithRoundsAlreadyFired_DoesNotPlayItsRecoil()
	{
		WeaponState state = Loaded();
		Assert.Equal(WeaponAction.Fire, PullOn(ref state, 100));

		var animator = new ViewmodelAnimator();
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Launcher, 100.5, FireSeconds).Clip);
	}

	[Fact]
	public void AShot_PlaysTheFireClipFromItsOwnTick()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();
		animator.Step(state, Launcher, 99.0, FireSeconds);

		Assert.Equal(WeaponAction.Fire, PullOn(ref state, 100));

		// Seen a few ticks late, as a slow frame would: the clip is where the shot has got to.
		ViewmodelFrame frame = animator.Step(state, Launcher, 106.0, FireSeconds);
		Assert.Equal(ViewmodelClip.Fire, frame.Clip);
		Assert.Equal(6.0 / SimConfig.TickRate / FireSeconds, frame.Progress, 4);
	}

	[Fact]
	public void TheFireClip_EndsWhenItsLengthHasPassed()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();
		animator.Step(state, Launcher, 99.0, FireSeconds);
		PullOn(ref state, 100);

		double justBefore = 100 + FireSeconds * SimConfig.TickRate - 0.5;
		Assert.Equal(ViewmodelClip.Fire, animator.Step(state, Launcher, justBefore, FireSeconds).Clip);
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Launcher, justBefore + 1.0, FireSeconds).Clip);
	}

	[Fact]
	public void TheReload_IsPlacedByWhereTheDrawnTickIsInIt()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();
		animator.Step(state, Launcher, 99.0, FireSeconds);
		PullOn(ref state, 100);

		// The launcher reloads itself on the next pull, once its cadence allows one.
		uint next = state.NextFireTick;
		Assert.Equal(WeaponAction.ReloadStart, PullOn(ref state, next));
		Assert.True(state.IsReloading);

		Assert.Equal(0f, animator.Step(state, Launcher, next, FireSeconds).Progress, 4);
		ViewmodelFrame half = animator.Step(state, Launcher, next + Launcher.ReloadTicks / 2.0, FireSeconds);
		Assert.Equal(ViewmodelClip.Reload, half.Clip);
		Assert.Equal(0.5f, half.Progress, 4);
		Assert.Equal(1f, animator.Step(state, Launcher, state.ReloadEndTick + 3.0, FireSeconds).Progress, 4);
	}

	[Fact]
	public void TheReload_IsShownOverTheRecoil()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();
		animator.Step(state, Launcher, 99.0, FireSeconds);
		PullOn(ref state, 100);

		// A reload begun while the shot's clip would still be running.
		state.ReloadEndTick = 101 + (uint)Launcher.ReloadTicks;

		Assert.Equal(ViewmodelClip.Reload, animator.Step(state, Launcher, 102.0, FireSeconds).Clip);
	}

	[Fact]
	public void ARespawnedWeapon_IsNotFiredByItsCountStartingAgain()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = Loaded();
		animator.Step(state, Launcher, 99.0, FireSeconds);
		PullOn(ref state, 100);
		animator.Step(state, Launcher, 200.0, FireSeconds);

		state = Loaded();
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Launcher, 201.0, FireSeconds).Clip);
	}

	[Fact]
	public void SwitchingWeapons_AdoptsTheOtherWeaponsCountSilently()
	{
		var animator = new ViewmodelAnimator();
		WeaponState launcher = Loaded();
		animator.Step(launcher, Launcher, 99.0, FireSeconds);

		WeaponState other = WeaponState.Ready(1, Launcher);
		other.ShotIndex = 7;
		Assert.Equal(ViewmodelClip.Idle, animator.Step(other, Launcher, 100.0, FireSeconds).Clip);
	}

	[Theory]
	[InlineData(75f, 55f, 1.4740f)]
	[InlineData(55f, 55f, 1f)]
	[InlineData(65.1929f, 55f, 1.2284f)] // the launcher's sights up: 75 degrees magnified 1.2 times (Ads.FovDegrees)
	public void TheSpread_IsTheRatioOfTheHalfAnglesTangents(float camera, float viewmodel, float expected)
	{
		Assert.Equal(expected, ViewmodelOptics.Spread(camera, viewmodel), 3);
	}

	[Theory]
	[InlineData(0f, 55f)]
	[InlineData(75f, 0f)]
	[InlineData(180f, 55f)]
	public void ANonsenseFieldOfView_SpreadsNothing(float camera, float viewmodel)
	{
		Assert.Equal(1f, ViewmodelOptics.Spread(camera, viewmodel));
	}

	[Fact]
	public void TheSpread_PutsAPointWhereTheOtherLensDrawsIt()
	{
		// A point 0.2 m right of the line of sight, 0.7 m ahead, as each lens puts it on screen.
		float viewmodel = 55f;
		float camera = 75f;
		float x = 0.2f;
		float z = 0.7f;
		float drawn = x / z / MathF.Tan(viewmodel * MathF.PI / 360f);
		float moved = x * ViewmodelOptics.Spread(camera, viewmodel) / z / MathF.Tan(camera * MathF.PI / 360f);
		Assert.Equal(drawn, moved, 5);
	}
}

/// <summary>
/// A pump's viewmodel (docs/LOADOUT_V2.md §11 LR8, #133): the shot and its cycle placed by where the
/// drawn tick is between the shot and the tick the action lets the next go, and the reload a shell
/// at a time — a clip per shell, and a pull that stops the reload stopping it after the shell in hand.
/// Every state from the weapon step itself; nothing kept but what the animator keeps.
/// </summary>
public class PumpViewmodelAnimationTests
{
	private const byte PumpId = 24;
	private const float FireSeconds = 0.4f;

	/// <summary>The 12 ga as PrimaryParts.Plan has it with the full tube: 80 rpm (45 ticks), 8 shells, 0.45 s a shell.</summary>
	private static readonly WeaponStats Pump =
		new(FireMode.Pump, 45, magazineSize: 8, reloadTicks: WeaponStats.SecondsToTicks(0.45f), damage: 12f);

	private static InputContext Press(InputButtons buttons, InputButtons was = InputButtons.None) =>
		new(InputFrame.Create(0, 0f, 0f, 0f, 0f, buttons), (ushort)was, SimConfig.TickDelta);

	[Fact]
	public void AShot_PlaysTheCycleOverTheActionsOwnTicks()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = WeaponState.Ready(PumpId, Pump, reserve: 12);
		animator.Step(state, Pump, 99.0, FireSeconds);

		Assert.Equal(WeaponAction.Fire, WeaponSim.Step(ref state, Pump, Press(InputButtons.Fire), 100));

		ViewmodelFrame start = animator.Step(state, Pump, 100.0, FireSeconds);
		Assert.Equal(ViewmodelClip.Cycle, start.Clip);
		Assert.Equal(0f, start.Progress, 4);

		// Halfway through the 45 ticks, whatever the fire clip's length: the forend is where the action is.
		ViewmodelFrame half = animator.Step(state, Pump, 122.5, FireSeconds);
		Assert.Equal(ViewmodelClip.Cycle, half.Clip);
		Assert.Equal(0.5f, half.Progress, 4);

		Assert.Equal(ViewmodelClip.Cycle, animator.Step(state, Pump, 144.9, FireSeconds).Clip);
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Pump, 145.0, FireSeconds).Clip);
	}

	[Fact]
	public void TheHeshCycle_IsTwiceAsLong()
	{
		var hesh = new WeaponStats(FireMode.Pump, 90, magazineSize: 2, reloadTicks: WeaponStats.SecondsToTicks(1.25f),
			damage: 150f);
		var animator = new ViewmodelAnimator();
		WeaponState state = WeaponState.Ready(25, hesh, reserve: 2);
		animator.Step(state, hesh, 99.0, FireSeconds);
		WeaponSim.Step(ref state, hesh, Press(InputButtons.Fire), 100);

		Assert.Equal(0.5f, animator.Step(state, hesh, 145.0, FireSeconds).Progress, 4);
	}

	[Fact]
	public void TheReload_PlaysOneShellsClipPerShell()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = WeaponState.Ready(PumpId, Pump, reserve: 12);
		state.Ammo = 5;
		animator.Step(state, Pump, 99.0, FireSeconds);

		Assert.Equal(WeaponAction.ReloadStart, WeaponSim.Step(ref state, Pump, Press(InputButtons.Reload), 100));
		int shell = Pump.ReloadTicks;

		// Each shell's span runs the clip from its start to its end, then the next starts it again.
		for (int i = 0; i < 3; i++)
		{
			uint start = (uint)(100 + i * shell);
			ViewmodelFrame begun = animator.Step(state, Pump, start, FireSeconds);
			Assert.Equal(ViewmodelClip.Reload, begun.Clip);
			Assert.Equal(0f, begun.Progress, 4);
			Assert.Equal(0.5f, animator.Step(state, Pump, start + shell / 2.0, FireSeconds).Progress, 4);

			WeaponAction action = WeaponAction.None;
			for (uint t = start + 1; t <= start + (uint)shell; t++)
			{
				action = WeaponSim.Step(ref state, Pump, Press(InputButtons.None), t);
			}

			Assert.Equal(i < 2 ? WeaponAction.ReloadShell : WeaponAction.ReloadFinish, action);
		}

		Assert.Equal(8, state.Ammo);
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Pump, 100 + 3 * shell + 0.5, FireSeconds).Clip);
	}

	[Fact]
	public void APullDuringTheReload_EndsItAfterTheShellInHand_AndTheNextPullCycles()
	{
		var animator = new ViewmodelAnimator();
		WeaponState state = WeaponState.Ready(PumpId, Pump, reserve: 12);
		state.Ammo = 4;
		animator.Step(state, Pump, 99.0, FireSeconds);
		WeaponSim.Step(ref state, Pump, Press(InputButtons.Reload), 100);
		int shell = Pump.ReloadTicks;

		// A pull a third of the way into the first shell: the shell's clip plays out, and no other.
		WeaponSim.Step(ref state, Pump, Press(InputButtons.Fire), 100 + (uint)(shell / 3));
		Assert.Equal(ViewmodelClip.Reload, animator.Step(state, Pump, 100 + shell * 0.9, FireSeconds).Clip);
		WeaponAction action = WeaponAction.None;
		uint t = 101 + (uint)(shell / 3);
		for (; t <= 100 + (uint)shell; t++)
		{
			action = WeaponSim.Step(ref state, Pump, Press(InputButtons.None, InputButtons.Fire), t);
		}

		Assert.Equal(WeaponAction.ReloadFinish, action);
		Assert.Equal(5, state.Ammo);
		Assert.Equal(ViewmodelClip.Idle, animator.Step(state, Pump, t + 0.5, FireSeconds).Clip);

		Assert.Equal(WeaponAction.Fire, WeaponSim.Step(ref state, Pump, Press(InputButtons.Fire), t + 1));
		Assert.Equal(ViewmodelClip.Cycle, animator.Step(state, Pump, t + 2.0, FireSeconds).Clip);
	}

	[Fact]
	public void ARifle_StillPlaysItsFireClip()
	{
		var rifle = new WeaponStats(FireMode.Auto, 6, magazineSize: 30, reloadTicks: 132, damage: 20f, selectFire: true);
		var animator = new ViewmodelAnimator();
		WeaponState state = WeaponState.Ready(3, rifle, reserve: 90);
		animator.Step(state, rifle, 99.0, FireSeconds);
		WeaponSim.Step(ref state, rifle, Press(InputButtons.Fire), 100);

		Assert.Equal(ViewmodelClip.Fire, animator.Step(state, rifle, 101.0, FireSeconds).Clip);
	}
}
