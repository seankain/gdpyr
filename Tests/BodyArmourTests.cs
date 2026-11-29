using System.Collections.Generic;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What a vest does to a hit (docs/LOADOUT.md L-D6, §4.3): its share of a bullet or a
/// swing, half that of a blast, up to the points it has left.
/// </summary>
public class BodyArmourTests
{
	// The rounds of §4.3's table, as the .tres files author them: the rifle's and the
	// heavy gunner's LMG's 5.56, the turret's, pillbox's and technical's 12.7, the
	// DMR's, marksman's and sniper's 7.62, and a hand grenade's 140 at 3 m of its 7.
	private const float Rifle = 20f;
	private const float HeavyRound = 45f;
	private const float Dmr = 60f;
	private const float HandGrenadeAt3m = 140f * (1f - (3f / 7f));

	[Theory]
	// §4.3: hits to kill a still player from full health and a full vest.
	[InlineData(Rifle, false, 5, 7, 8, 10)]
	[InlineData(HeavyRound, false, 3, 3, 4, 5)]
	[InlineData(Dmr, false, 2, 3, 3, 4)]
	[InlineData(HandGrenadeAt3m, true, 2, 2, 2, 2)]
	public void TheHitsToKillTableHolds(float damage, bool explosive, int none, int light, int medium, int heavy)
	{
		Assert.Equal(none, BodyArmour.HitsToKill(BodyArmourTier.None, damage, explosive));
		Assert.Equal(light, BodyArmour.HitsToKill(BodyArmourTier.Light, damage, explosive));
		Assert.Equal(medium, BodyArmour.HitsToKill(BodyArmourTier.Medium, damage, explosive));
		Assert.Equal(heavy, BodyArmour.HitsToKill(BodyArmourTier.Heavy, damage, explosive));
	}

	[Theory]
	// The table's rounds are the ones the game fires, so the table cannot drift from them.
	[InlineData("rifle_556", Rifle)]
	[InlineData("hmg_127", HeavyRound)]
	[InlineData("dmr_762", Dmr)]
	public void TheTablesRoundsAreTheAuthoredOnes(string projectile, float damage) =>
		Assert.Equal(damage, TrainedUnitResourceTests.Float(
			TrainedUnitResourceTests.Resource($"Weapons/projectiles/{projectile}.tres"), "Damage"));

	[Fact]
	public void AHandGrenadesBlastIsEightyAtThreeMetres()
	{
		Dictionary<string, string> file = TrainedUnitResourceTests.Resource("Weapons/projectiles/hand_grenade.tres");
		var grenade = new ProjectileStats(default, 18f, 0f, TrainedUnitResourceTests.Float(file, "ExplosionRadiusMeters"),
			TrainedUnitResourceTests.Float(file, "ExplosionDamage"));
		Assert.True(grenade.IsExplosive);
		Assert.Equal(HandGrenadeAt3m, grenade.SplashDamageAt(3f), 3);
		Assert.Equal(80f, HandGrenadeAt3m, 3);
	}

	[Theory]
	[InlineData(BodyArmourTier.None, 0f, 0)]
	[InlineData(BodyArmourTier.Light, 0.35f, 35)]
	[InlineData(BodyArmourTier.Medium, 0.50f, 60)]
	[InlineData(BodyArmourTier.Heavy, 0.65f, 100)]
	public void EachTierHasItsShareAndItsPoints(BodyArmourTier tier, float share, int points)
	{
		Assert.Equal(share, BodyArmour.Share(tier));
		Assert.Equal(points, BodyArmour.MaxPoints(tier));
		Assert.Equal(new BodyArmourState(tier, points), BodyArmourState.Full(tier));
	}

	[Fact]
	public void EveryVestsPointsFitTheRecord()
	{
		for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
		{
			Assert.InRange(BodyArmour.MaxPoints(tier), 0, KitFlags.MaxArmourPoints);
		}
	}

	[Fact]
	public void AVestTakesItsShareAndTheRestReachesHealth()
	{
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.Medium);
		Assert.Equal(10f, BodyArmour.Absorb(ref vest, Rifle, explosive: false));
		Assert.Equal(50, vest.Points);

		vest = BodyArmourState.Full(BodyArmourTier.Heavy);
		Assert.Equal(7f, BodyArmour.Absorb(ref vest, Rifle, explosive: false));
		Assert.Equal(87, vest.Points);
	}

	[Fact]
	public void ABlastIsTakenAtHalfTheShare()
	{
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.Medium);
		Assert.Equal(60f, BodyArmour.Absorb(ref vest, 80f, explosive: true));
		Assert.Equal(40, vest.Points);

		BodyArmourState bullet = BodyArmourState.Full(BodyArmourTier.Medium);
		Assert.Equal(40f, BodyArmour.Absorb(ref bullet, 80f, explosive: false));
		Assert.Equal(20, bullet.Points);
	}

	[Fact]
	public void AVestNeverTakesMoreThanItHasLeft()
	{
		var vest = new BodyArmourState(BodyArmourTier.Heavy, 9);
		Assert.Equal(11f, BodyArmour.Absorb(ref vest, Rifle, explosive: false));
		Assert.Equal(0, vest.Points);
	}

	[Fact]
	public void AVestWithNoPointsLeftTakesNothing()
	{
		var vest = new BodyArmourState(BodyArmourTier.Heavy, 0);
		Assert.Equal(Rifle, BodyArmour.Absorb(ref vest, Rifle, explosive: false));
		Assert.Equal(Dmr, BodyArmour.Absorb(ref vest, Dmr, explosive: false));
		Assert.Equal(0, vest.Points);
	}

	[Fact]
	public void NoVestTakesNothing()
	{
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.None);
		Assert.Equal(Rifle, BodyArmour.Absorb(ref vest, Rifle, explosive: false));
		Assert.Equal(0, vest.Points);
	}

	[Fact]
	public void AHalfPointGoesToTheVest()
	{
		// 45 × 0.5 = 22.5: the vest takes 23, not the 22 rounding to even would give it.
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.Medium);
		Assert.Equal(22f, BodyArmour.Absorb(ref vest, HeavyRound, explosive: false));
		Assert.Equal(37, vest.Points);
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(-20f)]
	public void NothingOrLessIsNothing(float damage)
	{
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.Heavy);
		Assert.Equal(0f, BodyArmour.Absorb(ref vest, damage, explosive: false));
		Assert.Equal(0f, BodyArmour.Absorb(ref vest, damage, explosive: true));
		Assert.Equal(100, vest.Points);
		Assert.Equal(0, BodyArmour.HitsToKill(BodyArmourTier.Heavy, damage, explosive: false));
	}

	[Theory]
	[InlineData(0.4f)]
	[InlineData(1f)]
	[InlineData(Rifle)]
	[InlineData(HeavyRound)]
	[InlineData(Dmr)]
	[InlineData(500f)]
	public void WhatTheVestTakesAndWhatItReturnsAreTheHit(float damage)
	{
		for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
		{
			foreach (bool explosive in new[] { false, true })
			{
				BodyArmourState vest = BodyArmourState.Full(tier);
				int before = vest.Points;
				float health = BodyArmour.Absorb(ref vest, damage, explosive);

				Assert.InRange(health, 0f, damage);
				Assert.InRange(vest.Points, 0, before);
				Assert.Equal(damage, health + (before - vest.Points), 3);
			}
		}
	}

	[Fact]
	public void AVestThatWouldTakeAWholeHitStillLeavesItsShareOfTheRest()
	{
		// A hit smaller than a point rounds to nothing for the vest, and reaches health whole.
		BodyArmourState vest = BodyArmourState.Full(BodyArmourTier.Light);
		Assert.Equal(1f, BodyArmour.Absorb(ref vest, 1f, explosive: false));
		Assert.Equal(35, vest.Points);
	}

	[Fact]
	public void AStateIsClampedToItsTiersPoints()
	{
		Assert.Equal(35, new BodyArmourState(BodyArmourTier.Light, 200).Points);
		Assert.Equal(0, new BodyArmourState(BodyArmourTier.Heavy, -5).Points);
		Assert.Equal(0, new BodyArmourState(BodyArmourTier.None, 50).Points);
		Assert.Equal(0, new BodyArmourState((BodyArmourTier)7, 50).Points);
		Assert.Equal(0f, BodyArmour.Share((BodyArmourTier)7));
	}

	[Fact]
	public void TheSameHitsOnTheSameVestCostTheSame()
	{
		BodyArmourState a = BodyArmourState.Full(BodyArmourTier.Heavy);
		BodyArmourState b = BodyArmourState.Full(BodyArmourTier.Heavy);
		float[] hits = { Rifle, 63.7f, HeavyRound, 12.25f, Dmr };
		for (int i = 0; i < hits.Length; i++)
		{
			bool explosive = i % 2 == 1;
			Assert.Equal(BodyArmour.Absorb(ref a, hits[i], explosive), BodyArmour.Absorb(ref b, hits[i], explosive));
			Assert.Equal(a.Points, b.Points);
		}
	}

	[Fact]
	public void AHeavierVestNeverDiesSooner()
	{
		foreach (float damage in new[] { 5f, Rifle, 25f, HeavyRound, Dmr, 80f, 90f, 140f })
		{
			foreach (bool explosive in new[] { false, true })
			{
				int previous = 0;
				for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
				{
					int hits = BodyArmour.HitsToKill(tier, damage, explosive);
					Assert.True(hits >= previous, $"{damage} {explosive} {tier}");
					previous = hits;
				}
			}
		}
	}

	// ---- armour by region (docs/LOADOUT_V2.md §4.2, LR-D7–LR-D9, #114) -------------

	private static readonly ArmourSet Bare = ArmourSet.Full(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None);

	[Theory]
	// T4: region, tier → class, share, points, kg
	[InlineData(HitRegion.Head, BodyArmourTier.Light, 1, 0.50f, 30, 1.4f)] // standard helmet
	[InlineData(HitRegion.Head, BodyArmourTier.Heavy, 3, 0.70f, 60, 3.0f)] // heavy helmet
	[InlineData(HitRegion.Torso, BodyArmourTier.Light, 1, 0.35f, 35, 3.0f)]
	[InlineData(HitRegion.Torso, BodyArmourTier.Medium, 2, 0.50f, 60, 6.0f)]
	[InlineData(HitRegion.Torso, BodyArmourTier.Heavy, 3, 0.65f, 100, 10.0f)]
	[InlineData(HitRegion.Neck, BodyArmourTier.Light, 1, 0.40f, 20, 0.6f)] // neck collar
	[InlineData(HitRegion.Arms, BodyArmourTier.Light, 1, 0.40f, 30, 1.6f)] // arm guards
	[InlineData(HitRegion.Groin, BodyArmourTier.Light, 1, 0.40f, 20, 0.8f)] // groin plate
	[InlineData(HitRegion.Legs, BodyArmourTier.Light, 1, 0.40f, 40, 2.4f)] // thigh guards
	public void EachPiece_HasItsClassSharePointsAndWeight(HitRegion region, BodyArmourTier tier, int protection,
		float share, int points, float kg)
	{
		Assert.True(BodyArmour.HasPiece(region, tier));
		Assert.Equal(protection, BodyArmour.ProtectionClass(tier));
		Assert.Equal(share, BodyArmour.Share(region, tier));
		Assert.Equal(points, BodyArmour.MaxPoints(region, tier));
		Assert.Equal(kg, BodyArmour.WeightKg(region, tier));
		Assert.Equal(points, BodyArmourState.Full(region, tier).Points);
		Assert.Equal(points, new BodyArmourState(region, tier, 500).Points);
	}

	[Theory]
	[InlineData(HitRegion.Head, BodyArmourTier.Medium)]
	[InlineData(HitRegion.Neck, BodyArmourTier.Heavy)]
	[InlineData(HitRegion.Legs, BodyArmourTier.Medium)]
	[InlineData(HitRegion.Torso, (BodyArmourTier)4)]
	public void ATierARegionHasNoPieceOf_IsNoPiece(HitRegion region, BodyArmourTier tier)
	{
		Assert.False(BodyArmour.HasPiece(region, tier));
		Assert.Equal(0f, BodyArmour.Share(region, tier));
		Assert.Equal(0, BodyArmour.MaxPoints(region, tier));
		Assert.Equal(0f, BodyArmour.WeightKg(region, tier));
	}

	[Fact]
	public void TheVestTable_IsTodaysVest()
	{
		for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
		{
			Assert.Equal(BodyArmour.Share(tier), BodyArmour.Share(HitRegion.Torso, tier));
			Assert.Equal(BodyArmour.MaxPoints(tier), BodyArmour.MaxPoints(HitRegion.Torso, tier));
			Assert.Equal(Loadout.VestWeightKg(tier), BodyArmour.WeightKg(HitRegion.Torso, tier));
		}
	}

	[Theory]
	// T5: penetration → share kept against class 1, 2, 3
	[InlineData(0.0f, 1.00f, 1.00f, 1.00f)] // 9 mm, 12 ga pellet
	[InlineData(1.0f, 1.00f, 1.00f, 1.00f)] // 5.56
	[InlineData(1.5f, 0.80f, 1.00f, 1.00f)] // .300
	[InlineData(3.0f, 0.20f, 0.60f, 1.00f)] // .308
	[InlineData(5.0f, 0.00f, 0.00f, 0.20f)] // .50
	public void ThePenetrationFactorTableHolds(float penetration, float class1, float class2, float class3)
	{
		Assert.Equal(class1, BodyArmour.PenetrationFactor(penetration, 1), 5);
		Assert.Equal(class2, BodyArmour.PenetrationFactor(penetration, 2), 5);
		Assert.Equal(class3, BodyArmour.PenetrationFactor(penetration, 3), 5);
	}

	[Fact]
	public void Penetration_NeverRaisesAShare()
	{
		for (float penetration = -2f; penetration <= 8f; penetration += 0.25f)
		{
			for (int protection = 0; protection <= 3; protection++)
			{
				float factor = BodyArmour.PenetrationFactor(penetration, protection);
				Assert.InRange(factor, 0f, 1f);
				if (penetration <= protection)
				{
					Assert.Equal(1f, factor);
				}
			}
		}

		// More penetration never takes less off the piece's share.
		for (int protection = 1; protection <= 3; protection++)
		{
			float previous = 1f;
			for (float penetration = 0f; penetration <= 6f; penetration += 0.5f)
			{
				float factor = BodyArmour.PenetrationFactor(penetration, protection);
				Assert.True(factor <= previous);
				previous = factor;
			}
		}
	}

	[Fact]
	public void BlastsIgnorePenetration_AtTodaysHalfShare()
	{
		foreach (float penetration in new[] { 0f, 1f, 3f, 5f, 9f })
		{
			ArmourSet set = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Medium, ArmourModules.All);
			Assert.Equal(60f, BodyArmour.Absorb(ref set, HitRegion.Torso, 80f, penetration, explosive: true));
			Assert.Equal(40, set.Vest.Points);
		}
	}

	[Fact]
	public void APieceAtZeroPoints_AbsorbsNothing()
	{
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All);
		for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
		{
			ArmourSet.Piece(ref set, region).Points = 0;
			float hit = Rifle * HitRegions.Multiplier(region);
			Assert.Equal(hit, BodyArmour.Absorb(ref set, region, Rifle, 1f, explosive: false), 4);
			Assert.Equal(hit, BodyArmour.Absorb(ref set, region, Rifle, 1f, explosive: true), 4);
			Assert.Equal(0, set[region].Points);
		}
	}

	[Fact]
	public void AHit_WearsOnlyThePieceOverItsRegion_AfterTheRegionsMultiplier()
	{
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.All);

		// 20 × 2.15 = 43 on a standard helmet: 43 × 0.5 = 21.5, a half point to the helmet.
		Assert.Equal(21f, BodyArmour.Absorb(ref set, HitRegion.Head, Rifle, 1f, explosive: false), 4);
		Assert.Equal(8, set.Helmet.Points);
		Assert.Equal(60, set.Vest.Points);
		Assert.Equal(20, set.Neck.Points);

		// 20 × 1.5 = 30 on the collar: 12 to it, 18 through.
		Assert.Equal(18f, BodyArmour.Absorb(ref set, HitRegion.Neck, Rifle, 1f, explosive: false), 4);
		Assert.Equal(8, set.Neck.Points);

		// Bare regions take the multiplied hit whole.
		ArmourSet bare = Bare;
		Assert.Equal(43f, BodyArmour.Absorb(ref bare, HitRegion.Head, Rifle, 1f, explosive: false), 4);
	}

	[Theory]
	[InlineData(BodyArmourTier.None)]
	[InlineData(BodyArmourTier.Light)]
	[InlineData(BodyArmourTier.Medium)]
	[InlineData(BodyArmourTier.Heavy)]
	public void TheTorso_AtPenetrationUpToItsClass_IsTodaysVest(BodyArmourTier tier)
	{
		foreach (float damage in new[] { 0.4f, 14f, Rifle, HeavyRound, Dmr, 140f })
		{
			foreach (bool explosive in new[] { false, true })
			{
				BodyArmourState vest = BodyArmourState.Full(tier);
				ArmourSet set = ArmourSet.Full(BodyArmourTier.None, tier, ArmourModules.None);
				for (int hit = 0; hit < 6; hit++)
				{
					Assert.Equal(BodyArmour.Absorb(ref vest, damage, explosive),
						BodyArmour.Absorb(ref set, HitRegion.Torso, damage, 1f, explosive));
					Assert.Equal(vest.Points, set.Vest.Points);
				}
			}
		}
	}

	[Theory]
	// T6: torso hits to kill a still player in a full vest, with penetration (§4.2).
	[InlineData(14f, 0f, 8, 10, 12, 15)] // pistol 9 mm
	[InlineData(20f, 1f, 5, 7, 8, 10)] // 5.56: LOADOUT §4.3's row, unchanged
	[InlineData(26f, 1.5f, 4, 6, 7, 8)] // .300
	[InlineData(60f, 3f, 2, 2, 3, 4)] // .308
	[InlineData(110f, 5f, 1, 1, 1, 2)] // .50
	public void TheTorsoHitsToKillTableHolds(float damage, float penetration, int none, int light, int medium, int heavy)
	{
		int[] expected = { none, light, medium, heavy };
		for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
		{
			ArmourSet set = ArmourSet.Full(BodyArmourTier.None, tier, ArmourModules.None);
			Assert.Equal(expected[(int)tier], BodyArmour.HitsToKill(set, HitRegion.Torso, damage, penetration));
		}
	}

	[Fact]
	public void The556Row_IsLoadoutsTable()
	{
		for (var tier = BodyArmourTier.None; tier <= BodyArmourTier.Heavy; tier++)
		{
			Assert.Equal(BodyArmour.HitsToKill(tier, Rifle, explosive: false),
				BodyArmour.HitsToKill(ArmourSet.Full(BodyArmourTier.None, tier, ArmourModules.None), HitRegion.Torso,
					Rifle, 1f));
		}
	}

	[Theory]
	// 5.56 on one region alone: bare, the default kit (standard helmet) and the heaviest
	// kit. Heavy helmet: 43 × 0.7 → 30 off the first two hits (13 through each), then 43s.
	// Arm guards: 8 off each of three hits, the last 6, then 20s: 12, 24, 36, 50, 70, 90, 110.
	[InlineData(HitRegion.Head, 3, 4, 4)]
	[InlineData(HitRegion.Neck, 4, 4, 4)]
	[InlineData(HitRegion.Torso, 5, 5, 10)]
	[InlineData(HitRegion.Arms, 5, 5, 7)]
	[InlineData(HitRegion.Groin, 5, 5, 6)]
	[InlineData(HitRegion.Legs, 5, 5, 7)]
	public void HitsToKill_PerRegion(HitRegion region, int bare, int defaultKit, int heaviest)
	{
		Assert.Equal(bare, BodyArmour.HitsToKill(Bare, region, Rifle, 1f));
		Assert.Equal(defaultKit, BodyArmour.HitsToKill(
			ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None), region, Rifle, 1f));
		Assert.Equal(heaviest, BodyArmour.HitsToKill(
			ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All), region, Rifle, 1f));
	}

	[Fact]
	public void HitsToKill_DoesNotWearTheSetItIsGiven_AndIsTheSameEveryTime()
	{
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All);
		ArmourSet before = set;
		int first = BodyArmour.HitsToKill(set, HitRegion.Torso, Rifle, 1f);
		Assert.Equal(first, BodyArmour.HitsToKill(set, HitRegion.Torso, Rifle, 1f));
		Assert.Equal(before, set);
		Assert.Equal(0, BodyArmour.HitsToKill(set, HitRegion.Torso, 0f, 1f));
	}

	[Theory]
	// T7: expected hits to kill over LR0's measured spread — helmet, vest, modules, then
	// 5.56, .300, .308, .50 — as kit_model.py's Monte Carlo prints them (to 0.01).
	[InlineData(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None, 4.32, 3.48, 1.81, 1.00)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None, 4.95, 3.90, 1.81, 1.00)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.None, 5.28, 4.08, 1.81, 1.00)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.Neck | ArmourModules.Groin,
		5.61, 4.33, 1.83, 1.00)]
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All, 8.48, 6.10, 2.22, 1.11)]
	public void ExpectedHitsToKill_HoldsT7(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules,
		double r556, double r300, double r308, double r50)
	{
		ArmourSet set = ArmourSet.Full(helmet, vest, modules);
		Assert.Equal(r556, BodyArmour.ExpectedHitsToKill(set, HitRegions.MeasuredSpread, 20f, 1.0f), 0.01);
		Assert.Equal(r300, BodyArmour.ExpectedHitsToKill(set, HitRegions.MeasuredSpread, 26f, 1.5f), 0.01);
		Assert.Equal(r308, BodyArmour.ExpectedHitsToKill(set, HitRegions.MeasuredSpread, 60f, 3.0f), 0.01);
		Assert.Equal(r50, BodyArmour.ExpectedHitsToKill(set, HitRegions.MeasuredSpread, 110f, 5.0f), 0.01);
	}

	[Fact]
	public void TheDefaultKit_IsInsideLR0sTarget()
	{
		// LR0 (#112): head × 2.15 holds the default kit at 5.0 ± 0.1 expected rifle hits.
		double expected = BodyArmour.ExpectedHitsToKill(
			ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None), HitRegions.MeasuredSpread,
			Rifle, 1f);
		Assert.InRange(expected, 4.9, 5.1);
		Assert.Equal(4.954, expected, 0.002);
	}

	[Theory]
	[InlineData(HitRegion.Head)]
	[InlineData(HitRegion.Torso)]
	[InlineData(HitRegion.Legs)]
	public void ExpectedHitsToKill_OnOneRegion_IsThatRegionsHitsToKill(HitRegion only)
	{
		var spread = new float[HitRegions.Count];
		spread[(int)only] = 1f;
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Medium, ArmourModules.All);
		foreach ((float damage, float penetration) in new[] { (14f, 0f), (Rifle, 1f), (Dmr, 3f), (110f, 5f) })
		{
			Assert.Equal(BodyArmour.HitsToKill(set, only, damage, penetration),
				BodyArmour.ExpectedHitsToKill(set, spread, damage, penetration), 9);
		}
	}

	[Fact]
	public void ExpectedHitsToKill_IsDeterministic_AndMoreArmourNeverDiesSooner()
	{
		ArmourSet light = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.None);
		ArmourSet heavy = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All);
		double a = BodyArmour.ExpectedHitsToKill(light, HitRegions.MeasuredSpread, Rifle, 1f);
		Assert.Equal(a, BodyArmour.ExpectedHitsToKill(light, HitRegions.MeasuredSpread, Rifle, 1f));
		Assert.True(BodyArmour.ExpectedHitsToKill(heavy, HitRegions.MeasuredSpread, Rifle, 1f) > a);
	}

	[Theory]
	// T7's weights: the pieces worn.
	[InlineData(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None, 0.0f)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.None, 1.4f)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.None, 4.4f)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.Neck | ArmourModules.Groin, 8.8f)]
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All, 18.4f)]
	public void ASetWeighsItsPieces(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules, float kg)
	{
		ArmourSet set = ArmourSet.Full(helmet, vest, modules);
		Assert.Equal(kg, set.WeightKg, 4);
		Assert.Equal(modules, set.Modules);
	}

	[Fact]
	public void ASetWithATierItsRegionLacks_HasNoPieceThere()
	{
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Medium, (BodyArmourTier)9, ArmourModules.All);
		Assert.Equal(BodyArmourTier.None, set.Helmet.Tier);
		Assert.Equal(BodyArmourTier.None, set.Vest.Tier);
		Assert.Equal(0, set.Helmet.Points);
	}
	// ---- what a client reads a hit off (docs/HURT_FEEDBACK.md §4, #121) ----------------

	[Fact]
	public void TheSetsPoints_AreEveryPiecesTogether()
	{
		ArmourSet set = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Medium, ArmourModules.All);
		Assert.Equal(60 + 60 + 20 + 30 + 20 + 40, set.Points);
		Assert.Equal(0, default(ArmourSet).Points);
	}

	[Fact]
	public void PointsLost_CountsOnlyPiecesStillWorn()
	{
		ArmourSet before = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.Legs);
		ArmourSet after = before;
		after.Helmet.Points -= 7;
		after.Legs.Points -= 3;
		Assert.Equal(10, ArmourSet.PointsLost(before, after));

		// A vest swapped at a locker is a new vest, not a hit; points coming back are not one either.
		after.Vest = BodyArmourState.Full(HitRegion.Torso, BodyArmourTier.Light);
		after.Helmet.Points = before.Helmet.Points;
		Assert.Equal(3, ArmourSet.PointsLost(before, after));
	}
}

