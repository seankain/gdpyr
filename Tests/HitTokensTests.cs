using System;
using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Hit tokens (docs/ENGAGEMENT.md §4.2): never more than <i>K</i> holders a player and every
/// free token taken; a holder keeps its token for the hold time and then passes it to the
/// candidate that has waited longest, then the nearest, then the lowest id; the same holders
/// whatever order the candidates come in. And the holder's cone: cold on the first round at a
/// player newly noticed, settling to its own, wider on the walk.
/// </summary>
public class HitTokensTests
{
	private const int HoldTicks = 3 * SimConfig.TickRate;
	private static readonly HitTokenTraits Two = new(2, 2, 12f, HoldTicks);
	private static readonly HitTokenTraits One = new(1, 1, 12f, HoldTicks);

	/// <summary>One unit's view of a player this tick: whom, how far, since when it has had them.</summary>
	private readonly record struct Sight(ushort Unit, int Player, float Meters, uint Noticed);

	/// <summary>
	/// The engine half's bookkeeping (<c>UnitManager.AssignHitTokens</c>): who held what from
	/// when, and when each unit last gave a token on a player up, from which a candidate's wait
	/// runs.
	/// </summary>
	private sealed class Side
	{
		private readonly HitTokenTraits _traits;
		private readonly Dictionary<ushort, (int Player, uint From)> _held = new();
		private readonly Dictionary<ushort, (int Player, uint Tick)> _released = new();

		public Side(HitTokenTraits traits) => _traits = traits;

		public Dictionary<ushort, int> Holders => _held.ToDictionary(h => h.Key, h => h.Value.Player);

		public Dictionary<ushort, int> Step(uint tick, IReadOnlyList<Sight> sights)
		{
			foreach (ushort unit in _held.Keys.ToList())
			{
				if (!sights.Any(s => s.Unit == unit && s.Player == _held[unit].Player))
				{
					Release(unit, tick);
				}
			}

			var candidates = new TokenCandidate[sights.Count];
			for (int i = 0; i < sights.Count; i++)
			{
				Sight s = sights[i];
				uint since = s.Noticed;
				if (_released.TryGetValue(s.Unit, out var gave) && gave.Player == s.Player && gave.Tick > since)
				{
					since = gave.Tick;
				}

				bool held = _held.TryGetValue(s.Unit, out var h);
				candidates[i] = new TokenCandidate
				{
					UnitId = s.Unit,
					TargetOwnerId = s.Player,
					Meters = s.Meters,
					WaitingSinceTick = since,
					Held = held,
					HeldFromTick = held ? h.From : 0,
				};
			}

			var holds = new bool[sights.Count];
			int count = HitTokens.Assign(candidates, _traits, tick, holds);
			Assert.Equal(holds.Count(b => b), count);
			for (int i = 0; i < sights.Count; i++)
			{
				if (!holds[i])
				{
					Release(sights[i].Unit, tick);
				}
				else if (!candidates[i].Held)
				{
					_held[sights[i].Unit] = (sights[i].Player, tick);
				}
			}

			return Holders;
		}

		private void Release(ushort unit, uint tick)
		{
			if (_held.Remove(unit, out var h))
			{
				_released[unit] = (h.Player, tick);
			}
		}
	}

	[Fact]
	public void NeverMoreThanKHolders_APlayer_AndEveryFreeTokenTaken()
	{
		// Twelve units, three players, over a minute: each unit's player, range and whether it
		// is a candidate at all change every half second or so, seeded.
		foreach (HitTokenTraits traits in new[] { Two, One, new HitTokenTraits(2, 3, 12f, HoldTicks) })
		{
			var side = new Side(traits);
			var noticed = new Dictionary<(ushort, int), uint>();
			int changes = 0;
			Dictionary<ushort, int> last = new();
			for (uint tick = 1; tick <= 60 * SimConfig.TickRate; tick++)
			{
				var sights = new List<Sight>();
				for (ushort unit = 1; unit <= 12; unit++)
				{
					uint epoch = (tick + unit * 7u) / 25u;
					uint seed = Spread.Seed(-unit, 200, epoch);
					if (Spread.Unit(seed) < 0.25f)
					{
						continue;
					}

					int player = 1 + (int)(Spread.Unit(seed ^ 0x9E37u) * 3f);
					float meters = 6f + (Spread.Unit(seed ^ 0x7F4Au) * 34f);
					if (!noticed.ContainsKey(((ushort)unit, player)))
					{
						noticed[((ushort)unit, player)] = tick;
					}

					sights.Add(new Sight(unit, player, meters, noticed[((ushort)unit, player)]));
				}

				Dictionary<ushort, int> holders = side.Step(tick, sights);
				foreach (IGrouping<int, Sight> player in sights.GroupBy(s => s.Player))
				{
					int k = traits.TokensFor(player.Min(s => s.Meters));
					int held = holders.Count(h => h.Value == player.Key);
					Assert.True(held <= k, $"tick {tick}, player {player.Key}: {held} holders, K {k}");
					Assert.Equal(Math.Min(k, player.Count()), held);
				}

				Assert.All(holders, h => Assert.Contains(sights, s => s.Unit == h.Key && s.Player == h.Value));
				changes += holders.OrderBy(h => h.Key).SequenceEqual(last.OrderBy(h => h.Key)) ? 0 : 1;
				last = holders;
			}

			Assert.True(changes > 100, $"{changes} ticks changed holders");
		}
	}

	[Fact]
	public void AHolder_KeepsItsTokenForTheHoldTime_ThenItPassesToTheLongestWaiting()
	{
		// One token, three units on one player from tick 100, who noticed them at 0, 20 and 50.
		var side = new Side(One);
		var sights = new[]
		{
			new Sight(1, 5, 20f, 0), new Sight(2, 5, 20f, 50), new Sight(3, 5, 20f, 20),
		};
		var holder = new List<ushort>();
		for (uint tick = 100; tick < 100 + (4 * HoldTicks); tick++)
		{
			Dictionary<ushort, int> holders = side.Step(tick, sights);
			Assert.Single(holders);
			holder.Add(holders.Keys.Single());
		}

		// The first noticed holds it for 3 s; then the one that has waited longest (noticed at
		// 20, not 50); then the last; then the first again, which has waited since it gave it up.
		ushort[] expected = { 1, 3, 2, 1 };
		for (int stint = 0; stint < 4; stint++)
		{
			Assert.All(holder.GetRange(stint * HoldTicks, HoldTicks), h => Assert.Equal(expected[stint], h));
		}
	}

	[Fact]
	public void TwoHoldsEndingOnOneTick_WithOneWaiting_OnePasses_AndTheOtherKeeps()
	{
		// Two tokens, three units: 1 and 2 take them on one tick, 3 waits. When both holds end,
		// the first holder passes to 3; the second has nobody waiting but the unit that has
		// just given its token up, and keeps its own.
		var side = new Side(Two);
		var sights = new[] { new Sight(1, 6, 20f, 0), new Sight(2, 6, 20f, 1), new Sight(3, 6, 20f, 2) };
		Assert.Equal(new ushort[] { 1, 2 }, side.Step(10, sights).Keys.OrderBy(u => u));
		Assert.Equal(new ushort[] { 2, 3 }, side.Step(10 + HoldTicks, sights).Keys.OrderBy(u => u));

		// 2's hold is long over and 1 has waited since: it takes 2's token on the next tick.
		Assert.Equal(new ushort[] { 1, 3 }, side.Step(11 + HoldTicks, sights).Keys.OrderBy(u => u));
	}

	[Fact]
	public void AHolderAlone_KeepsItsTokenPastTheHoldTime()
	{
		var side = new Side(One);
		for (uint tick = 1; tick < 4 * HoldTicks; tick++)
		{
			Assert.Equal(new Dictionary<ushort, int> { [4] = 9 }, side.Step(tick, new[] { new Sight(4, 9, 15f, 1) }));
		}
	}

	[Fact]
	public void BetweenTheEquallyWaiting_TheNearest_ThenTheLowestId()
	{
		var candidates = new[]
		{
			new TokenCandidate { UnitId = 5, TargetOwnerId = 2, Meters = 20f, WaitingSinceTick = 10 },
			new TokenCandidate { UnitId = 9, TargetOwnerId = 2, Meters = 10f, WaitingSinceTick = 10 },
			new TokenCandidate { UnitId = 7, TargetOwnerId = 2, Meters = 10f, WaitingSinceTick = 10 },
		};
		var holds = new bool[3];
		HitTokens.Assign(candidates, One, 11, holds);
		Assert.Equal(new[] { false, false, true }, holds);

		candidates[0].WaitingSinceTick = 9;
		HitTokens.Assign(candidates, One, 11, holds);
		Assert.Equal(new[] { true, false, false }, holds);
	}

	[Fact]
	public void AHolderThatIsNoLongerACandidate_LosesItsToken_ToTheNextAtOnce()
	{
		var side = new Side(One);
		var both = new[] { new Sight(1, 3, 20f, 0), new Sight(2, 3, 20f, 5) };
		Assert.Equal(1, side.Step(10, both).Keys.Single());
		Assert.Equal(2, side.Step(11, new[] { both[1] }).Keys.Single());

		// Back a tick later, it waits: the token is the other's for its hold.
		Assert.Equal(2, side.Step(12, both).Keys.Single());
	}

	[Fact]
	public void TheHolders_AreTheSame_WhateverOrderTheCandidatesComeIn()
	{
		var candidates = new List<TokenCandidate>();
		for (ushort unit = 1; unit <= 16; unit++)
		{
			uint seed = Spread.Seed(-unit, 201, 0);
			candidates.Add(new TokenCandidate
			{
				UnitId = unit,
				TargetOwnerId = 1 + (unit % 3),
				Meters = 5f + (Spread.Unit(seed) * 30f),
				WaitingSinceTick = (uint)(Spread.Unit(seed ^ 1u) * 4f),
				Held = unit % 5 == 0,
				HeldFromTick = (uint)(Spread.Unit(seed ^ 2u) * 300f),
			});
		}

		HashSet<ushort> Holding(IReadOnlyList<TokenCandidate> order)
		{
			var holds = new bool[order.Count];
			HitTokens.Assign(order.ToArray(), Two, 400, holds);
			return order.Where((c, i) => holds[i]).Select(c => c.UnitId).ToHashSet();
		}

		HashSet<ushort> first = Holding(candidates);
		Assert.Equal(6, first.Count);
		for (int shuffle = 0; shuffle < 50; shuffle++)
		{
			List<TokenCandidate> order = candidates
				.OrderBy(c => Spread.Seed(c.UnitId, 202, (uint)shuffle)).ToList();
			Assert.Equal(first, Holding(order));
		}
	}

	[Fact]
	public void InsideTheCloseRange_TheCloseCountHolds_AndOutside_TheNewestGiveTheirsUp()
	{
		var traits = new HitTokenTraits(2, 3, 12f, HoldTicks);
		var side = new Side(traits);
		Sight[] far = Enumerable.Range(1, 5).Select(u => new Sight((ushort)u, 4, 20f, (uint)u)).ToArray();
		Assert.Equal(new ushort[] { 1, 2 }, side.Step(10, far).Keys.OrderBy(u => u));

		Sight[] close = far.Select(s => s.Unit == 5 ? s with { Meters = 11f } : s).ToArray();
		Assert.Equal(new ushort[] { 1, 2, 3 }, side.Step(11, close).Keys.OrderBy(u => u));

		Assert.Equal(new ushort[] { 1, 2 }, side.Step(12, far).Keys.OrderBy(u => u));
	}

	[Fact]
	public void TheDefault_IsTwoTokensAtEveryRange_HeldForThreeSeconds()
	{
		// E-D2: K = 2, the close range's equal to it; E8 found no reason to raise it.
		HitTokenTraits traits = Gdpyr.Sim.Htn.UnitPlanTraits.Default.Tokens;
		Assert.Equal(2, traits.TokensFor(30f));
		Assert.Equal(2, traits.TokensFor(5f));
		Assert.Equal(12f, traits.CloseMeters);
		Assert.Equal(3 * SimConfig.TickRate, traits.HoldTicks);
	}

	// ---- the settle ------------------------------------------------------------

	private static readonly TokenAimTraits Rifleman = new(2f, 90, 2f, 0.7f, 1.6f, 0.4f, 0.15f);

	[Fact]
	public void AHoldersCone_IsDoubleOnItsFirstRound_AndSettlesToItsOwnOverASecondAndAHalf()
	{
		Assert.Equal(2f, TokenAim.ConeScale(Rifleman, true, 0, 500, walking: false));
		Assert.Equal(2f, TokenAim.ConeScale(Rifleman, false, 500, 500, walking: false));
		Assert.Equal(1.5f, TokenAim.ConeScale(Rifleman, false, 500, 545, walking: false), 4);
		Assert.Equal(1f, TokenAim.ConeScale(Rifleman, false, 500, 590, walking: false));
		Assert.Equal(1f, TokenAim.ConeScale(Rifleman, false, 500, 9000, walking: false));

		// Walking doubles it, settled or not.
		Assert.Equal(2f, TokenAim.ConeScale(Rifleman, false, 500, 590, walking: true));
		Assert.Equal(4f, TokenAim.ConeScale(Rifleman, true, 0, 500, walking: true));

		// A kind outside the scheme: today's cone.
		Assert.Equal(1f, TokenAim.ConeScale(TokenAimTraits.None, true, 0, 500, walking: true));
	}

	[Fact]
	public void TheSettle_RunsFromTheFirstRoundAtAPlayerNoticedAfresh_AsTheReactionDoes()
	{
		var traits = new FireDisciplineTraits(3, 5, 42, 78, 18, 60);
		var state = new FireDisciplineState();
		const int Owner = -4;

		FireDiscipline.Step(ref state, traits, Owner, 100, true, 3, 30, 210);
		Assert.True(state.AwaitingFirstRound);
		Assert.Equal(100u, state.NoticedTick);

		// The first round leaves when the reaction is over.
		uint tick = 100;
		while (FireDiscipline.Step(ref state, traits, Owner, ++tick, true, 3, 30, 210) != FireCall.Fire)
		{
		}

		FireDiscipline.Shot(ref state, traits, Owner, tick, 29);
		Assert.False(state.AwaitingFirstRound);
		Assert.Equal(tick, state.FirstRoundTick);
		uint first = tick;

		// Lost for a second and back: the same player, not noticed afresh, still settling.
		FireDiscipline.Step(ref state, traits, Owner, tick + 60, true, 3, 29, 209);
		Assert.False(state.AwaitingFirstRound);
		Assert.Equal(100u, state.NoticedTick);

		// Lost for longer than TargetLostSeconds: noticed afresh, and the next round is cold.
		FireDiscipline.Step(ref state, traits, Owner, tick + 60 + 121, true, 3, 29, 209);
		Assert.True(state.AwaitingFirstRound);
		Assert.Equal(tick + 60 + 121, state.NoticedTick);
		Assert.Equal(first, state.FirstRoundTick);

		// A place is no player: its rounds do not start a settle.
		var place = new FireDisciplineState();
		FireDiscipline.Step(ref place, traits, Owner, 10, true, OwnerId.None, 30, 210);
		FireDiscipline.Shot(ref place, traits, Owner, 10, 29);
		Assert.False(place.AwaitingFirstRound);
		Assert.Equal(0u, place.FirstRoundTick);
	}

	[Fact]
	public void TheRiflemanAndTheGunner_AreInTheScheme_AndNothingElseIs()
	{
		// docs/ENGAGEMENT.md §4.2: cold 2.0 settling over 1.5 s, 2.0 walking, a ring of
		// 0.7–1.6 m above a 0.4 m floor, walking at most 0.15 m a round. E-D3, E-D8: the
		// sniper and the vehicles are outside it.
		foreach (string kind in new[] { "infantry", "heavy_gunner" })
		{
			Dictionary<string, string> unit = TrainedUnitResourceTests.Resource($"Units/{kind}.tres");
			Assert.Equal(2f, TrainedUnitResourceTests.Float(unit, "ColdConeScale"));
			Assert.Equal(1.5f, TrainedUnitResourceTests.Float(unit, "SettleSeconds"));
			Assert.Equal(2f, TrainedUnitResourceTests.Float(unit, "MovingConeScale"));
			Assert.Equal((0.7f, 1.6f), (TrainedUnitResourceTests.Float(unit, "MissRingInnerMeters"),
				TrainedUnitResourceTests.Float(unit, "MissRingOuterMeters")));
			Assert.Equal(0.4f, TrainedUnitResourceTests.Float(unit, "MissRingFloorMeters"));
			Assert.Equal(0.15f, TrainedUnitResourceTests.Float(unit, "MissRingDriftMeters"));
		}

		foreach (string other in new[] { "sniper", "operative", "technical", "tank", "builder", "supply_truck",
			"dropship", "scout_drone" })
		{
			Dictionary<string, string> unit = TrainedUnitResourceTests.Resource($"Units/{other}.tres");
			Assert.DoesNotContain(unit.Keys, key => key.StartsWith("MissRing", StringComparison.Ordinal)
				|| key.Contains("ConeScale", StringComparison.Ordinal) || key == "SettleSeconds");
		}

		Assert.False(TokenAimTraits.None.InScheme);
		Assert.False(new TokenAimTraits(2f, 90, 2f, 0.7f, 0f, 0.4f, 0.15f).InScheme);
	}
}
