using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Fire discipline (docs/ENGAGEMENT.md §4.1, §4.6): bursts and pauses within the trait's
/// ranges and seeded, a burst that ends with its target or its magazine, a reload inside
/// a pause, a reaction before the first burst at a player newly seen, and a seeded delay
/// before a unit feels fire. Stepped against the real <see cref="WeaponSim"/> and the
/// rifle's numbers, as <c>UnitManager.ServerFire</c> steps them.
/// </summary>
public class FireDisciplineTests
{
	private const int Unit = -7;
	private const int Player = 3;

	/// <summary>The rifleman of Units/infantry.tres: 3–5 rounds, 0.7–1.3 s, a reaction of 0.3–1.0 s, fire felt after 0.15–0.6 s.</summary>
	private static readonly FireDisciplineTraits Rifleman = new(3, 5, 42, 78, 18, 60, 9, 36);

	/// <summary>Weapons/rifle/rifle.tres: 600 rpm, 30 rounds, 2.2 s.</summary>
	private static readonly WeaponStats Rifle =
		new(FireMode.Auto, WeaponStats.TicksPerShot(600f), magazineSize: 30, reloadTicks: 132, damage: 25f);

	private sealed class Fight
	{
		public readonly List<uint> Shots = new();
		public readonly List<uint> ReloadsBegun = new();
		public readonly List<uint> Down = new();
		public readonly List<uint> Rising = new();
		public readonly List<(uint Tick, FirePhase Phase, uint End)> Pauses = new();
		public FireDisciplineState State;
		public WeaponState Weapon = WeaponState.Ready(3, Rifle);
	}

	/// <summary>
	/// Steps <paramref name="ticks"/> ticks from <paramref name="from"/>: the discipline, then
	/// the weapon with the trigger or the reload it asked for, as <c>ServerFire</c> does. A unit
	/// keeping the cover <paramref name="rhythm"/> is down through a pause, as the engine's
	/// posture puts it before it fires, and a crouched unit pulls no trigger.
	/// </summary>
	private static Fight Run(in FireDisciplineTraits traits, int owner, uint from, int ticks,
		Func<uint, bool> wants, Func<uint, int> target, Fight fight = null, bool rhythm = false)
	{
		fight ??= new Fight();
		for (uint tick = from; tick < from + (uint)ticks; tick++)
		{
			FirePhase before = fight.State.Phase;
			bool down = rhythm && FireDiscipline.Down(fight.State, tick);
			if (down)
			{
				fight.Down.Add(tick);
			}

			FireCall call = FireDiscipline.Step(ref fight.State, traits, owner, tick, wants(tick) && !down, target(tick),
				fight.Weapon.Ammo, int.MaxValue, rhythm);
			if (fight.State.Phase == FirePhase.Rising)
			{
				fight.Rising.Add(tick);
			}

			InputButtons buttons = call == FireCall.Fire ? InputButtons.Fire
				: call == FireCall.Reload && !fight.Weapon.IsReloading ? InputButtons.Reload
				: InputButtons.None;
			var input = new InputContext(InputFrame.Create(tick, 0f, 0f, 0f, 0f, buttons), (ushort)InputButtons.None,
				SimConfig.TickDelta);
			WeaponAction action = WeaponSim.Step(ref fight.Weapon, Rifle, input, tick);
			if (action == WeaponAction.Fire)
			{
				fight.Shots.Add(tick);
				FireDiscipline.Shot(ref fight.State, traits, owner, tick, fight.Weapon.Ammo);
			}
			else if (action == WeaponAction.ReloadStart)
			{
				fight.ReloadsBegun.Add(tick);
			}

			if (fight.State.Phase is FirePhase.Pause or FirePhase.Reacting && fight.State.Phase != before)
			{
				fight.Pauses.Add((tick, fight.State.Phase, fight.State.PhaseEndTick));
			}
		}

		return fight;
	}

	/// <summary>Splits shots into bursts: a gap longer than the rifle's cadence ends one.</summary>
	private static List<List<uint>> Bursts(List<uint> shots)
	{
		var bursts = new List<List<uint>>();
		for (int i = 0; i < shots.Count; i++)
		{
			if (i == 0 || shots[i] - shots[i - 1] > (uint)Rifle.TicksBetweenShots)
			{
				bursts.Add(new List<uint>());
			}

			bursts[^1].Add(shots[i]);
		}

		return bursts;
	}

	[Fact]
	public void TodaysTrigger_IsWhatNoTraitsGive_FiringEveryCadenceTickItWants()
	{
		Fight fight = Run(FireDisciplineTraits.None, Unit, 1, 60, _ => true, _ => Player);
		Assert.Equal(10, fight.Shots.Count);
		Assert.Equal(FirePhase.Ready, fight.State.Phase);
	}

	[Fact]
	public void EveryBurst_AndEveryPause_IsWithinTheTraitsRange()
	{
		// A place, so no reaction: bursts from the first tick.
		Fight fight = Run(Rifleman, Unit, 1, 60 * 60, _ => true, _ => OwnerId.None);
		List<List<uint>> bursts = Bursts(fight.Shots);
		Assert.True(bursts.Count > 30, $"{bursts.Count} bursts");

		var lengths = new HashSet<int>();
		for (int i = 0; i < bursts.Count; i++)
		{
			// A burst the magazine cut short ends early; every other is 3–5.
			bool cutByMagazine = fight.ReloadsBegun.Exists(t => t > bursts[i][^1] && t <= bursts[i][^1] + 1);
			Assert.True(bursts[i].Count <= Rifleman.BurstRoundsMax, $"burst {i}: {bursts[i].Count}");
			if (!cutByMagazine && i < bursts.Count - 1)
			{
				Assert.True(bursts[i].Count >= Rifleman.BurstRoundsMin, $"burst {i}: {bursts[i].Count}");
				lengths.Add(bursts[i].Count);
			}
		}

		Assert.Equal(new HashSet<int> { 3, 4, 5 }, lengths);

		foreach ((uint tick, FirePhase phase, uint end) in fight.Pauses)
		{
			Assert.Equal(FirePhase.Pause, phase);
			Assert.InRange((int)(end - tick), Rifleman.PauseTicksMin, Rifleman.PauseTicksMax);
		}
	}

	[Fact]
	public void TheSameUnit_PacesTheSameTwice_AndAnotherUnitDifferently()
	{
		List<uint> once = Run(Rifleman, Unit, 1, 600, _ => true, _ => Player).Shots;
		List<uint> again = Run(Rifleman, Unit, 1, 600, _ => true, _ => Player).Shots;
		List<uint> other = Run(Rifleman, Unit - 1, 1, 600, _ => true, _ => Player).Shots;

		Assert.Equal(once, again);
		Assert.NotEqual(once, other);
	}

	[Fact]
	public void TwoUnits_FireBurstsOfDifferentLengths()
	{
		// At a place, so neither reacts: only the bursts' own seeds tell them apart.
		List<int> one = Bursts(Run(Rifleman, Unit, 1, 600, _ => true, _ => OwnerId.None).Shots).ConvertAll(b => b.Count);
		List<int> two = Bursts(Run(Rifleman, Unit - 1, 1, 600, _ => true, _ => OwnerId.None).Shots)
			.ConvertAll(b => b.Count);
		int shared = Math.Min(one.Count, two.Count) - 1;
		Assert.NotEqual(one.GetRange(0, shared), two.GetRange(0, shared));
	}

	[Fact]
	public void ABurst_EndsWithItsTarget_AndThePauseStartsThere()
	{
		// The place goes after the second round of the first burst (rounds at ticks 1 and 7).
		Fight fight = Run(Rifleman, Unit, 1, 10, t => t <= 8, _ => OwnerId.None);
		Assert.Equal(new List<uint> { 1, 7 }, fight.Shots);
		Assert.Equal(FirePhase.Pause, fight.State.Phase);
		Assert.Equal(1u, fight.State.BurstIndex);
		(uint tick, _, uint end) = Assert.Single(fight.Pauses);
		Assert.Equal(9u, tick);
		Assert.InRange((int)(end - tick), Rifleman.PauseTicksMin, Rifleman.PauseTicksMax);

		// Back before the pause is over: it waits for it, then bursts.
		Run(Rifleman, Unit, 10, 200, _ => true, _ => OwnerId.None, fight);
		Assert.True(fight.Shots[2] >= end, $"third round at {fight.Shots[2]}, pause to {end}");
	}

	[Fact]
	public void TheReload_FallsInsideAPause_NotInABurst()
	{
		Fight fight = Run(Rifleman, Unit, 1, 60 * 60, _ => true, _ => OwnerId.None);
		Assert.True(fight.ReloadsBegun.Count >= 3, $"{fight.ReloadsBegun.Count} reloads");

		foreach (uint reload in fight.ReloadsBegun)
		{
			// The last round before it ended a burst, and the reload began in the pause after.
			(uint pauseTick, _, _) = fight.Pauses.FindLast(p => p.Tick <= reload);
			uint lastShot = fight.Shots.FindLast(s => s < reload);
			Assert.True(pauseTick >= lastShot, $"reload at {reload}, last round {lastShot}, pause from {pauseTick}");
		}
	}

	[Fact]
	public void AReload_IsAskedForInAPause_OnlyWhenTheMagazineIsShortOfTheShortestBurst()
	{
		var state = new FireDisciplineState { Phase = FirePhase.Pause, PhaseEndTick = 100 };
		Assert.Equal(FireCall.Reload, FireDiscipline.Step(ref state, Rifleman, Unit, 50, true, 0, 2, int.MaxValue));
		Assert.Equal(FireCall.Hold, FireDiscipline.Step(ref state, Rifleman, Unit, 51, true, 0, 3, int.MaxValue));

		// Nothing more to load: no reload.
		Assert.Equal(FireCall.Hold, FireDiscipline.Step(ref state, Rifleman, Unit, 52, true, 0, 2, 2));
	}

	[Fact]
	public void ANewPlayer_IsReactedTo_BeforeTheFirstRound_WithinTheTraitsRange()
	{
		for (int owner = -1; owner >= -40; owner--)
		{
			Fight fight = Run(Rifleman, owner, 100, 120, _ => true, _ => Player);
			int reaction = (int)(fight.Shots[0] - 100);
			Assert.InRange(reaction, Rifleman.ReactionTicksMin, Rifleman.ReactionTicksMax);
		}
	}

	[Fact]
	public void SixUnitsSeeingOnePlayerOnOneTick_OpenFireOnDifferentTicks()
	{
		var first = new HashSet<uint>();
		for (int owner = -1; owner >= -6; owner--)
		{
			first.Add(Run(Rifleman, owner, 100, 120, _ => true, _ => Player).Shots[0]);
		}

		Assert.True(first.Count >= 5, string.Join(", ", first));
	}

	[Fact]
	public void APlayerLostForAMoment_IsTheSameTarget_AndOneLostLonger_IsNoticedAfresh()
	{
		// Lost for one second (ticks 300–359): no new reaction, so the next burst comes when
		// the pause allows.
		Fight brief = Run(Rifleman, Unit, 1, 600, t => t < 300 || t >= 360, _ => Player);
		Assert.Single(brief.Pauses, p => p.Phase == FirePhase.Reacting);

		// Lost for three: a new reaction when it comes back.
		Fight longer = Run(Rifleman, Unit, 1, 700, t => t < 300 || t >= 480, _ => Player);
		Assert.Equal(2, longer.Pauses.FindAll(p => p.Phase == FirePhase.Reacting).Count);
		uint back = longer.Shots.Find(s => s >= 480);
		Assert.InRange((int)(back - 480), Rifleman.ReactionTicksMin, Rifleman.ReactionTicksMax);
	}

	[Fact]
	public void APlayerFiredAtWhereTheyWentToGround_AndSeenAgainWithinTheGap_IsNotNoticedAfresh()
	{
		// A gunner's suppression: the player until 200, the place they went to ground until
		// 260, the player again. No bursts, so every reaction shows and nothing else pauses.
		var reactsOnly = new FireDisciplineTraits(0, 0, 0, 0, Rifleman.ReactionTicksMin, Rifleman.ReactionTicksMax);
		Fight fight = Run(reactsOnly, Unit, 1, 400, _ => true, t => t < 200 || t >= 260 ? Player : OwnerId.None);
		Assert.Single(fight.Pauses, p => p.Phase == FirePhase.Reacting);

		// At the place for longer than the gap: noticed afresh.
		Fight longer = Run(reactsOnly, Unit, 1, 600, _ => true, t => t < 200 || t >= 400 ? Player : OwnerId.None);
		Assert.Equal(2, longer.Pauses.FindAll(p => p.Phase == FirePhase.Reacting).Count);
		Assert.DoesNotContain(longer.Shots, s => s >= 400 && s < 400 + Rifleman.ReactionTicksMin);
	}

	[Fact]
	public void AnotherPlayer_EndsTheBurst_AndIsReactedTo()
	{
		Fight fight = Run(Rifleman, Unit, 1, 400, _ => true, t => t < 200 ? Player : Player + 1);
		Assert.Equal(2, fight.Pauses.FindAll(p => p.Phase == FirePhase.Reacting).Count);
		Assert.DoesNotContain(fight.Shots, s => s >= 200 && s < 200 + Rifleman.ReactionTicksMin);
	}

	[Fact]
	public void ABurst_EndsWhenTheTargetChanges_EvenWithNoReaction()
	{
		// Bursts only. Rounds at 1 and 7 at one player, another from tick 8: the burst ends
		// there, and the next round waits for the pause.
		var burstsOnly = new FireDisciplineTraits(Rifleman.BurstRoundsMin, Rifleman.BurstRoundsMax,
			Rifleman.PauseTicksMin, Rifleman.PauseTicksMax, 0, 0);
		Fight fight = Run(burstsOnly, Unit, 1, 200, _ => true, t => t < 8 ? Player : Player + 1);
		Assert.Equal(new List<uint> { 1, 7 }, fight.Shots.GetRange(0, 2));
		Assert.DoesNotContain(fight.Shots, s => s >= 8 && s < 8 + Rifleman.PauseTicksMin);
	}

	[Fact]
	public void AReaction_WaitsOutALongerPause_AndALongerReaction_OutlastsTheRestOfThePause()
	{
		// Rounds at 1 and 7 at a place, which has no reaction; a player from tick 8 ends the
		// burst there. A 2 s pause and a 0.3 s reaction: the pause decides, the next round at 8 + 120.
		var longPause = new FireDisciplineTraits(3, 5, 120, 120, 18, 18);
		Fight paused = Run(longPause, Unit, 1, 200, _ => true, t => t < 8 ? OwnerId.None : Player);
		Assert.Equal(new List<uint> { 1, 7, 128 }, paused.Shots.GetRange(0, 3));

		// A 0.2 s pause and a 1 s reaction: the reaction decides, the next round at 8 + 60.
		var longReaction = new FireDisciplineTraits(3, 5, 12, 12, 60, 60);
		Fight reacted = Run(longReaction, Unit, 1, 200, _ => true, t => t < 8 ? OwnerId.None : Player);
		Assert.Equal(new List<uint> { 1, 7, 68 }, reacted.Shots.GetRange(0, 3));
	}

	[Fact]
	public void TwoUnits_PauseForDifferentLengths()
	{
		// At a place, so neither reacts: only the pauses' own seeds tell them apart.
		List<int> one = Run(Rifleman, Unit, 1, 1200, _ => true, _ => OwnerId.None).Pauses
			.ConvertAll(p => (int)(p.End - p.Tick));
		List<int> two = Run(Rifleman, Unit - 1, 1, 1200, _ => true, _ => OwnerId.None).Pauses
			.ConvertAll(p => (int)(p.End - p.Tick));
		int shared = Math.Min(one.Count, two.Count);
		Assert.True(shared >= 5, $"{shared} pauses");
		Assert.NotEqual(one.GetRange(0, shared), two.GetRange(0, shared));
	}

	[Fact]
	public void APlace_HasNoReaction()
	{
		Fight fight = Run(Rifleman, Unit, 100, 20, _ => true, _ => OwnerId.None);
		Assert.Equal(100u, fight.Shots[0]);
		Assert.DoesNotContain(fight.Pauses, p => p.Phase == FirePhase.Reacting);
	}

	[Fact]
	public void TheRiflemansRate_OverAMinuteWithATargetInSight_IsTheModels()
	{
		// docs/ENGAGEMENT.md §4.1: 5.88 rounds a second today; bursts of 4 with a 1.0 s pause
		// and the reload inside a pause, 2.74 (docs/engagement/fire_model.py). Bursts of 3–5
		// and pauses of 0.7–1.3 s, drawn per unit, come to 2.72 over these twenty.
		double total = 0d;
		const int Units = 20;
		for (int owner = -1; owner >= -Units; owner--)
		{
			total += Run(Rifleman, owner, 1, 60 * 60, _ => true, _ => Player).Shots.Count / 60d;
		}

		Assert.InRange(total / Units, 2.55, 2.85);
		Assert.InRange(Run(FireDisciplineTraits.None, Unit, 1, 60 * 60, _ => true, _ => Player).Shots.Count / 60d,
			5.8, 6.0);
	}

	[Fact]
	public void FireIsFelt_AfterASeededDelayWithinTheTraitsRange_PerUnitAndWindow()
	{
		var delays = new HashSet<int>();
		for (int owner = -1; owner >= -6; owner--)
		{
			int delay = FireDiscipline.FireReactionTicks(Rifleman, owner, 500);
			Assert.InRange(delay, Rifleman.FireReactionTicksMin, Rifleman.FireReactionTicksMax);
			Assert.Equal(delay, FireDiscipline.FireReactionTicks(Rifleman, owner, 500));
			Assert.False(FireDiscipline.FeelsFire(Rifleman, owner, 500, 500 + (uint)delay - 1));
			Assert.True(FireDiscipline.FeelsFire(Rifleman, owner, 500, 500 + (uint)delay));
			delays.Add(delay);
		}

		// Six units near-missed by one round flinch on different ticks.
		Assert.True(delays.Count >= 5, string.Join(", ", delays));

		// No trait: felt on the tick.
		Assert.True(FireDiscipline.FeelsFire(FireDisciplineTraits.None, Unit, 500, 500));
	}

	[Fact]
	public void TheRiflemanAndTheGunner_BurstAsThePlanSays_AndNothingElseDoes()
	{
		// docs/ENGAGEMENT.md §4.1: rifleman 3–5 rounds, 0.7–1.3 s; gunner 6–10, 0.8–1.5 s;
		// a reaction of 0.3–1.0 s, fire felt after 0.15–0.6 s (§4.6); sniper, operative and
		// vehicles nothing, today's trigger.
		Dictionary<string, string> rifleman = TrainedUnitResourceTests.Resource("Units/infantry.tres");
		Assert.Equal((3, 5), (TrainedUnitResourceTests.Int(rifleman, "BurstRoundsMin"),
			TrainedUnitResourceTests.Int(rifleman, "BurstRoundsMax")));
		Assert.Equal((0.7f, 1.3f), (TrainedUnitResourceTests.Float(rifleman, "BurstPauseSecondsMin"),
			TrainedUnitResourceTests.Float(rifleman, "BurstPauseSecondsMax")));

		Dictionary<string, string> gunner = TrainedUnitResourceTests.Resource("Units/heavy_gunner.tres");
		Assert.Equal((6, 10), (TrainedUnitResourceTests.Int(gunner, "BurstRoundsMin"),
			TrainedUnitResourceTests.Int(gunner, "BurstRoundsMax")));
		Assert.Equal((0.8f, 1.5f), (TrainedUnitResourceTests.Float(gunner, "BurstPauseSecondsMin"),
			TrainedUnitResourceTests.Float(gunner, "BurstPauseSecondsMax")));

		foreach (Dictionary<string, string> unit in new[] { rifleman, gunner })
		{
			Assert.Equal((0.3f, 1.0f), (TrainedUnitResourceTests.Float(unit, "ReactionSecondsMin"),
				TrainedUnitResourceTests.Float(unit, "ReactionSecondsMax")));
			Assert.Equal((0.15f, 0.6f), (TrainedUnitResourceTests.Float(unit, "FireReactionSecondsMin"),
				TrainedUnitResourceTests.Float(unit, "FireReactionSecondsMax")));

			// §4.3: up 0.3 s from a pause behind a low wall before the next burst.
			Assert.Equal(0.3f, TrainedUnitResourceTests.Float(unit, "RiseSeconds"));
		}

		foreach (string other in new[] { "sniper", "operative", "technical", "tank", "builder", "supply_truck",
			"dropship", "scout_drone" })
		{
			Dictionary<string, string> unit = TrainedUnitResourceTests.Resource($"Units/{other}.tres");
			Assert.DoesNotContain(unit.Keys, key => key.StartsWith("Burst", StringComparison.Ordinal)
				|| key.Contains("Reaction", StringComparison.Ordinal) || key.StartsWith("Rise", StringComparison.Ordinal));
		}
	}

	// ---- The cover rhythm (docs/ENGAGEMENT.md §4.3) -----------------------------------

	/// <summary>The rifleman's, with its 0.3 s rise.</summary>
	private static readonly FireDisciplineTraits Rising = new(Rifleman.BurstRoundsMin, Rifleman.BurstRoundsMax,
		Rifleman.PauseTicksMin, Rifleman.PauseTicksMax, Rifleman.ReactionTicksMin, Rifleman.ReactionTicksMax,
		Rifleman.FireReactionTicksMin, Rifleman.FireReactionTicksMax, riseTicks: 18);

	[Fact]
	public void InTheRhythm_ThePauseIsSpentDown_AndItStandsItsRise_BeforeEveryBurst()
	{
		Fight fight = Run(Rising, Unit, 1, 60 * 20, _ => true, _ => Player, rhythm: true);
		List<List<uint>> bursts = Bursts(fight.Shots);
		Assert.True(bursts.Count >= 10, $"{bursts.Count} bursts");

		// Every pause after a burst is down from its first tick to its end, and the next burst's
		// first round is the rise later, or when a reload begun in the pause is done: no round
		// is fired down.
		var pauses = fight.Pauses.FindAll(p => p.Phase == FirePhase.Pause);
		Assert.True(pauses.Count >= 10, $"{pauses.Count} pauses");
		foreach ((uint start, _, uint end) in pauses.FindAll(p => p.End <= 60 * 20))
		{
			for (uint t = start + 1; t < end; t++)
			{
				Assert.Contains(t, fight.Down);
			}

			Assert.DoesNotContain(end, fight.Down);
			uint next = fight.Shots.Find(s => s > start);
			if (next != 0 && !fight.ReloadsBegun.Exists(r => r >= start && r < next))
			{
				Assert.Equal(end + (uint)Rising.RiseTicks, next);
				for (uint t = end; t < next; t++)
				{
					Assert.Contains(t, fight.Rising);
				}
			}
		}

		Assert.DoesNotContain(fight.Shots, s => fight.Down.Contains(s));
	}

	[Fact]
	public void TheRiflemansRate_InTheRhythm_IsTheModels_AndItIsDownForMostOfTheFight()
	{
		// docs/ENGAGEMENT.md §4.3: the rise lengthens the cycle, so a unit in the rhythm fires
		// fewer rounds than §4.1's 2.72 over these twenty, and is shown well under half the time.
		double rate = 0d, down = 0d;
		const int Units = 20;
		const int Ticks = 60 * 60;
		for (int owner = -1; owner >= -Units; owner--)
		{
			Fight fight = Run(Rising, owner, 1, Ticks, _ => true, _ => Player, rhythm: true);
			rate += fight.Shots.Count / 60d;
			down += fight.Down.Count / (double)Ticks;
		}

		Assert.InRange(rate / Units, 2.25, 2.42);
		Assert.InRange(down / Units, 0.5, 0.7);
	}

	[Fact]
	public void OutOfTheRhythm_OrWithNoRise_ItFiresAsItDidBefore()
	{
		List<uint> before = Run(Rifleman, Unit, 1, 1200, _ => true, _ => Player).Shots;
		Assert.Equal(before, Run(Rising, Unit, 1, 1200, _ => true, _ => Player).Shots);

		// No rise: down through the pause, and up and firing on the tick it ends.
		Fight noRise = Run(Rifleman, Unit, 1, 1200, _ => true, _ => Player, rhythm: true);
		Assert.Equal(before, noRise.Shots);
		Assert.NotEmpty(noRise.Down);
		Assert.Empty(noRise.Rising);
	}

	[Fact]
	public void Down_IsAPauseThatHasNotEnded_AndNothingElse()
	{
		var state = new FireDisciplineState { Phase = FirePhase.Pause, PhaseEndTick = 100 };
		Assert.True(FireDiscipline.Down(state, 99));
		Assert.False(FireDiscipline.Down(state, 100));
		foreach (FirePhase phase in new[] { FirePhase.Ready, FirePhase.Reacting, FirePhase.Burst, FirePhase.Rising })
		{
			Assert.False(FireDiscipline.Down(new FireDisciplineState { Phase = phase, PhaseEndTick = 100 }, 50));
		}
	}

	[Fact]
	public void TheTarget_IsKeptWithoutLooking_OnlyWhileDownByTheRhythm_AndThePauseLasts()
	{
		// docs/ENGAGEMENT.md §4.3, T4's loop: a crouched eye does not see over its wall.
		var state = new FireDisciplineState { Phase = FirePhase.Pause, PhaseEndTick = 100 };
		Assert.True(FireDiscipline.KeepsTarget(true, state, 99));
		Assert.False(FireDiscipline.KeepsTarget(true, state, 100));
		Assert.False(FireDiscipline.KeepsTarget(false, state, 99));
		Assert.False(FireDiscipline.KeepsTarget(true, new FireDisciplineState { Phase = FirePhase.Rising, PhaseEndTick = 100 }, 99));
	}

	[Fact]
	public void APlayerNewlySeenWhileRising_IsReactedTo_WhenTheReactionOutlastsTheRise()
	{
		var shortReaction = new FireDisciplineTraits(3, 5, 42, 42, 6, 6, riseTicks: 18);
		var state = new FireDisciplineState { Phase = FirePhase.Rising, PhaseEndTick = 118 };
		Assert.Equal(FireCall.Hold, FireDiscipline.Step(ref state, shortReaction, Unit, 100, true, Player, 30, 300, true));
		Assert.Equal((FirePhase.Rising, 118u), (state.Phase, state.PhaseEndTick));

		var longReaction = new FireDisciplineTraits(3, 5, 42, 42, 60, 60, riseTicks: 18);
		state = new FireDisciplineState { Phase = FirePhase.Rising, PhaseEndTick = 118 };
		Assert.Equal(FireCall.Hold, FireDiscipline.Step(ref state, longReaction, Unit, 100, true, Player, 30, 300, true));
		Assert.Equal((FirePhase.Reacting, 160u), (state.Phase, state.PhaseEndTick));
	}

	[Fact]
	public void TheTraits_KeepTheirRangesInOrder()
	{
		var traits = new FireDisciplineTraits(6, 2, 50, 10, -5, 30, 40, 20, -1);
		Assert.Equal(2, traits.BurstRoundsMax);
		Assert.Equal(2, traits.BurstRoundsMin);
		Assert.Equal(10, traits.PauseTicksMin);
		Assert.Equal(0, traits.ReactionTicksMin);
		Assert.Equal(20, traits.FireReactionTicksMin);
		Assert.Equal(0, traits.LostTicks);
		Assert.Equal(0, new FireDisciplineTraits(3, 5, 0, 0, 0, 0, riseTicks: -4).RiseTicks);
		Assert.False(new FireDisciplineTraits(3, 5, 0, 0, 0, 0).Rises);
		Assert.True(new FireDisciplineTraits(3, 5, 0, 0, 0, 0, riseTicks: 1).Rises);

		// A burst of at least one round whenever there are bursts.
		Assert.Equal(1, new FireDisciplineTraits(0, 4, 0, 0, 0, 0).BurstRoundsMin);
	}
}
