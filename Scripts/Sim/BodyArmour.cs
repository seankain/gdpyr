using System;

namespace Gdpyr.Sim;

/// <summary>
/// A vest as it is worn: its tier and the points it has left (docs/LOADOUT.md §4.3).
/// Full at a spawn and when a different vest is taken at a locker (L-D10); worn down
/// by <see cref="BodyArmour.Absorb"/>; carried on the player record, seven bits of
/// points and the kit byte's two of tier (§6.1).
/// </summary>
public struct BodyArmourState
{
	public BodyArmourTier Tier;

	/// <summary>Points left, 0 to the tier's <see cref="BodyArmour.MaxPoints"/>. At 0 the vest does nothing.</summary>
	public int Points;

	public BodyArmourState(BodyArmourTier tier, int points)
	{
		Tier = tier;
		Points = Math.Clamp(points, 0, BodyArmour.MaxPoints(tier));
	}

	/// <summary>
	/// The piece over <paramref name="region"/> (docs/LOADOUT_V2.md LR-D7) with
	/// <paramref name="points"/> left, up to what that piece holds full.
	/// </summary>
	public BodyArmourState(HitRegion region, BodyArmourTier tier, int points)
	{
		Tier = tier;
		Points = Math.Clamp(points, 0, BodyArmour.MaxPoints(region, tier));
	}

	/// <summary>A vest of <paramref name="tier"/> with every point it has: none for no vest.</summary>
	public static BodyArmourState Full(BodyArmourTier tier) => new(tier, BodyArmour.MaxPoints(tier));

	/// <summary>The piece of <paramref name="tier"/> over <paramref name="region"/> with every point it has.</summary>
	public static BodyArmourState Full(HitRegion region, BodyArmourTier tier) =>
		new(region, tier, BodyArmour.MaxPoints(region, tier));
}

/// <summary>
/// The four armour modules (docs/LOADOUT_V2.md LR-D7), each on or off: a bit apiece, as the
/// v3 record carries them (§10.1).
/// </summary>
[Flags]
public enum ArmourModules : byte
{
	None = 0,
	Neck = 1 << 0,
	Arms = 1 << 1,
	Groin = 1 << 2,
	Legs = 1 << 3,
	All = Neck | Arms | Groin | Legs,
}

/// <summary>
/// The armour a player wears, a piece over each region (docs/LOADOUT_V2.md §4.2, LR-D7):
/// helmet over the head, vest over the torso, and the neck collar, arm guards, groin plate
/// and thigh guards. Each is a <see cref="BodyArmourState"/> whose tier is the piece's
/// protection class: a standard helmet and every module are <see cref="BodyArmourTier.Light"/>
/// (class 1), a heavy helmet <see cref="BodyArmourTier.Heavy"/> (class 3); a vest's tier is
/// today's. <see cref="BodyArmourTier.None"/> is no piece.
/// </summary>
public struct ArmourSet
{
	public BodyArmourState Helmet;
	public BodyArmourState Vest;
	public BodyArmourState Neck;
	public BodyArmourState Arms;
	public BodyArmourState Groin;
	public BodyArmourState Legs;

	/// <summary>
	/// Every piece full: a helmet and a vest of the tiers given and the modules that are on.
	/// A tier a region has no piece of (a medium helmet) is none, as <see cref="BodyArmour.HasPiece"/> says.
	/// </summary>
	public static ArmourSet Full(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules) => new()
	{
		Helmet = BodyArmourState.Full(HitRegion.Head, BodyArmour.HasPiece(HitRegion.Head, helmet) ? helmet : BodyArmourTier.None),
		Vest = BodyArmourState.Full(HitRegion.Torso, BodyArmour.HasPiece(HitRegion.Torso, vest) ? vest : BodyArmourTier.None),
		Neck = Module(HitRegion.Neck, modules, ArmourModules.Neck),
		Arms = Module(HitRegion.Arms, modules, ArmourModules.Arms),
		Groin = Module(HitRegion.Groin, modules, ArmourModules.Groin),
		Legs = Module(HitRegion.Legs, modules, ArmourModules.Legs),
	};

	/// <summary>The piece over <paramref name="region"/>.</summary>
	public readonly BodyArmourState this[HitRegion region] => region switch
	{
		HitRegion.Head => Helmet,
		HitRegion.Neck => Neck,
		HitRegion.Torso => Vest,
		HitRegion.Arms => Arms,
		HitRegion.Groin => Groin,
		HitRegion.Legs => Legs,
		_ => default,
	};

	/// <summary>The piece over <paramref name="region"/>, to wear down in place.</summary>
	public static ref BodyArmourState Piece(ref ArmourSet set, HitRegion region)
	{
		switch (region)
		{
			case HitRegion.Head: return ref set.Helmet;
			case HitRegion.Neck: return ref set.Neck;
			case HitRegion.Arms: return ref set.Arms;
			case HitRegion.Groin: return ref set.Groin;
			case HitRegion.Legs: return ref set.Legs;
			default: return ref set.Vest;
		}
	}

	/// <summary>The modules that are on.</summary>
	public readonly ArmourModules Modules =>
		(Neck.Tier != BodyArmourTier.None ? ArmourModules.Neck : 0)
		| (Arms.Tier != BodyArmourTier.None ? ArmourModules.Arms : 0)
		| (Groin.Tier != BodyArmourTier.None ? ArmourModules.Groin : 0)
		| (Legs.Tier != BodyArmourTier.None ? ArmourModules.Legs : 0);

	/// <summary>What the pieces weigh [kg] (§4.2).</summary>
	public readonly float WeightKg
	{
		get
		{
			float kg = 0f;
			for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
			{
				kg += BodyArmour.WeightKg(region, this[region].Tier);
			}

			return kg;
		}
	}

	/// <summary>Every piece's points together: what a hit wears down and the locker puts back.</summary>
	public readonly int Points
	{
		get
		{
			int points = 0;
			for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
			{
				points += Math.Max(this[region].Points, 0);
			}

			return points;
		}
	}

	/// <summary>
	/// The points <paramref name="after"/> has lost against <paramref name="before"/>, counting
	/// only pieces still of the same tier: a piece swapped at a locker is a new piece, not a
	/// hit. What a client reads a hit off from two records (docs/HURT_FEEDBACK.md §4).
	/// </summary>
	public static int PointsLost(in ArmourSet before, in ArmourSet after)
	{
		int lost = 0;
		for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
		{
			BodyArmourState was = before[region];
			BodyArmourState now = after[region];
			if (was.Tier == now.Tier && now.Points < was.Points)
			{
				lost += was.Points - now.Points;
			}
		}

		return lost;
	}

	private static BodyArmourState Module(HitRegion region, ArmourModules modules, ArmourModules module) =>
		BodyArmourState.Full(region, (modules & module) != 0 ? BodyArmourTier.Light : BodyArmourTier.None);
}

/// <summary>
/// What a vest does to a hit on a ground-force player (docs/LOADOUT.md L-D6, §4.3):
/// it takes its share of each bullet or swing — light 35 %, medium 50 %, heavy 65 % —
/// and half that share of a blast, up to the points it has left, and what it takes
/// comes off those points. At zero it does nothing until a weapon locker resupplies
/// it (<see cref="LockerSupply.Step"/>).
///
/// The Counter-Strike model, which a player already understands. Named apart from
/// <see cref="Armour"/>, the rule for tanks and structures, which scales what bullets
/// do and never wears out. "Explosive" is the round's, as it is there
/// (<see cref="ProjectileStats.IsExplosive"/>): a grenade's direct impact and its
/// blast are both explosive, a swing is not.
///
/// Engine-free and a pure function of its arguments: the server is the only process
/// that applies damage, but the locker panel reads its hits-to-kill off the same
/// rule (§7.2), so the two cannot disagree.
/// </summary>
public static class BodyArmour
{
	private static readonly float[] Shares = { 0f, 0.35f, 0.50f, 0.65f };
	private static readonly int[] Points = { 0, 35, 60, 100 };

	/// <summary>The share of a bullet or a swing a vest of <paramref name="tier"/> takes; 0 for none or a tier this build does not have.</summary>
	public static float Share(BodyArmourTier tier) => (byte)tier < Shares.Length ? Shares[(byte)tier] : 0f;

	/// <summary>The points a full vest of <paramref name="tier"/> has; 0 for none or a tier this build does not have.</summary>
	public static int MaxPoints(BodyArmourTier tier) => (byte)tier < Points.Length ? Points[(byte)tier] : 0;

	/// <summary>A blast is taken at this fraction of a vest's share.</summary>
	public const float ExplosiveShareScale = 0.5f;

	/// <summary>
	/// Takes a hit on <paramref name="vest"/> and returns what is left of it for the
	/// player's health. The vest takes <c>damage × share</c> — halved for an explosive —
	/// rounded to a whole point, a half point to the vest, and no more than it has
	/// left. Never negative, and never more than <paramref name="damage"/>: what the
	/// vest takes plus what it returns is the hit.
	/// </summary>
	public static float Absorb(ref BodyArmourState vest, float damage, bool explosive)
	{
		if (damage <= 0f)
		{
			return 0f;
		}

		float share = Share(vest.Tier) * (explosive ? ExplosiveShareScale : 1f);
		int wanted = (int)MathF.Round(damage * share, MidpointRounding.AwayFromZero);
		int absorbed = Math.Clamp(wanted, 0, Math.Max(vest.Points, 0));
		vest.Points -= absorbed;
		return MathF.Max(damage - absorbed, 0f);
	}

	/// <summary>
	/// Hits of <paramref name="damage"/> that kill a player from <paramref name="health"/>
	/// in a full vest of <paramref name="tier"/>, each hit's remainder rounded to whole
	/// health as <c>PlayerCombat.ApplyDamage</c> rounds it. What the locker panel shows
	/// against a rifle (§7.2) and what <c>BodyArmourTests</c> pins §4.3's table with.
	/// 0 for a hit that does nothing; capped at <paramref name="health"/> hits, which
	/// one point of health a hit reaches.
	/// </summary>
	public static int HitsToKill(BodyArmourTier tier, float damage, bool explosive, int health = SimConfig.MaxHealth)
	{
		if (damage <= 0f || health <= 0)
		{
			return 0;
		}

		BodyArmourState vest = BodyArmourState.Full(tier);
		int left = health;
		for (int hits = 1; hits <= health; hits++)
		{
			left -= (int)MathF.Round(Absorb(ref vest, damage, explosive));
			if (left <= 0)
			{
				return hits;
			}
		}

		return 0;
	}

	// ---- armour by region (docs/LOADOUT_V2.md §4.2, LR-D7–LR-D9) -----------------

	/// <summary>Share of a piece's protection lost per class a round's penetration is above it (LR-D9).</summary>
	public const float PenetrationSlope = 0.4f;

	// By region (HitRegion's order), then tier (None, Light, Medium, Heavy): §4.2's pieces.
	// A zero share is no piece: helmets come standard (light) or heavy; modules only light.
	private static readonly float[,] RegionShares =
	{
		{ 0f, 0.50f, 0f, 0.70f }, // head: standard, heavy helmet
		{ 0f, 0.40f, 0f, 0f }, // neck collar
		{ 0f, 0.35f, 0.50f, 0.65f }, // torso: today's vests
		{ 0f, 0.40f, 0f, 0f }, // arm guards
		{ 0f, 0.40f, 0f, 0f }, // groin plate
		{ 0f, 0.40f, 0f, 0f }, // thigh guards
	};

	private static readonly int[,] RegionPoints =
	{
		{ 0, 30, 0, 60 },
		{ 0, 20, 0, 0 },
		{ 0, 35, 60, 100 },
		{ 0, 30, 0, 0 },
		{ 0, 20, 0, 0 },
		{ 0, 40, 0, 0 },
	};

	private static readonly float[,] RegionWeightsKg =
	{
		{ 0f, 1.4f, 0f, 3.0f },
		{ 0f, 0.6f, 0f, 0f },
		{ 0f, 3.0f, 6.0f, 10.0f },
		{ 0f, 1.6f, 0f, 0f },
		{ 0f, 0.8f, 0f, 0f },
		{ 0f, 2.4f, 0f, 0f },
	};

	/// <summary>Whether <paramref name="region"/> has a piece of <paramref name="tier"/>; none is always a choice.</summary>
	public static bool HasPiece(HitRegion region, BodyArmourTier tier) =>
		tier == BodyArmourTier.None || Lookup(RegionShares, region, tier) > 0f;

	/// <summary>The share of a bullet the piece of <paramref name="tier"/> over <paramref name="region"/> takes before penetration.</summary>
	public static float Share(HitRegion region, BodyArmourTier tier) => Lookup(RegionShares, region, tier);

	/// <summary>The points that piece has full; 0 for no piece.</summary>
	public static int MaxPoints(HitRegion region, BodyArmourTier tier) =>
		(uint)region < HitRegions.Count && (byte)tier <= (byte)BodyArmourTier.Heavy
			? RegionPoints[(int)region, (int)tier]
			: 0;

	/// <summary>What that piece weighs [kg].</summary>
	public static float WeightKg(HitRegion region, BodyArmourTier tier) => Lookup(RegionWeightsKg, region, tier);

	/// <summary>A piece's protection class (LR-D9): its tier — light 1, medium 2, heavy 3.</summary>
	public static int ProtectionClass(BodyArmourTier tier) => (int)tier;

	/// <summary>
	/// The share of a piece's protection a round keeps (LR-D9):
	/// <c>clamp(1 − 0.4 × (penetration − class), 0, 1)</c>. Never above 1: a round that
	/// penetrates less than the class meets the piece at its full share, not more.
	/// </summary>
	public static float PenetrationFactor(float penetration, int protectionClass) =>
		Math.Clamp(1f - (PenetrationSlope * MathF.Max(0f, penetration - protectionClass)), 0f, 1f);

	/// <summary>
	/// Takes a hit on <paramref name="region"/> and returns what reaches the player's health
	/// (§4.2): the damage times the region's multiplier (<see cref="HitRegions.Multiplier"/>),
	/// then the covering piece's share — kept by <see cref="PenetrationFactor"/>, or halved
	/// for an explosive whatever its penetration — under today's rounding and points rule
	/// (<see cref="Absorb(ref BodyArmourState, float, bool)"/>). The piece's points go down
	/// by what it takes. A region without a piece, or a piece at 0 points, takes nothing.
	/// </summary>
	public static float Absorb(ref ArmourSet set, HitRegion region, float damage, float penetration, bool explosive)
	{
		if (damage <= 0f)
		{
			return 0f;
		}

		float hit = damage * HitRegions.Multiplier(region);
		ref BodyArmourState piece = ref ArmourSet.Piece(ref set, region);
		float share = Share(region, piece.Tier) * (explosive
			? ExplosiveShareScale
			: PenetrationFactor(penetration, ProtectionClass(piece.Tier)));
		int wanted = (int)MathF.Round(hit * share, MidpointRounding.AwayFromZero);
		int absorbed = Math.Clamp(wanted, 0, Math.Max(piece.Points, 0));
		piece.Points -= absorbed;
		return MathF.Max(hit - absorbed, 0f);
	}

	/// <summary>
	/// Hits of <paramref name="damage"/> on <paramref name="region"/> alone that kill a player
	/// from <paramref name="health"/> wearing <paramref name="armour"/> as it is (a copy is worn
	/// down, not it), each hit's remainder rounded to whole health as <c>PlayerCombat</c> does.
	/// 0 for a hit that does nothing; at most <paramref name="health"/> hits.
	/// </summary>
	public static int HitsToKill(in ArmourSet armour, HitRegion region, float damage, float penetration,
		bool explosive = false, int health = SimConfig.MaxHealth)
	{
		if (damage <= 0f || health <= 0)
		{
			return 0;
		}

		ArmourSet worn = armour;
		int left = health;
		for (int hits = 1; hits <= health; hits++)
		{
			left -= (int)MathF.Round(Absorb(ref worn, region, damage, penetration, explosive));
			if (left <= 0)
			{
				return hits;
			}
		}

		return 0;
	}

	/// <summary>
	/// The mean number of hits of a round that kill a player from <paramref name="health"/>
	/// wearing <paramref name="armour"/>, when each hit lands on a region with the probability
	/// <paramref name="spread"/> gives it (in <see cref="HitRegion"/>'s order; it need not sum
	/// to 1) — the kit's expected hits to kill (§4.2, §7.1), over LR0's measured spread
	/// (<see cref="HitRegions.MeasuredSpread"/>) unless told otherwise.
	///
	/// Exact rather than sampled: a hit's damage depends only on how many hits its own region
	/// has taken before (its piece's points), so the dead-or-alive after <c>n</c> hits is a
	/// sum over how the <c>n</c> hits fall across the regions, which a table over regions,
	/// hit counts and damage taken adds up. Deterministic, and the plan's Monte Carlo
	/// (<c>kit_model.py</c> T7) agrees with it to its sampling error.
	/// </summary>
	public static double ExpectedHitsToKill(in ArmourSet armour, ReadOnlySpan<float> spread, float damage,
		float penetration, bool explosive = false, int health = SimConfig.MaxHealth, int maxHits = 400)
	{
		if (damage <= 0f || health <= 0 || spread.Length < HitRegions.Count)
		{
			return 0d;
		}

		double total = 0d;
		for (int i = 0; i < HitRegions.Count; i++)
		{
			total += MathF.Max(spread[i], 0f);
		}

		if (total <= 0d)
		{
			return 0d;
		}

		// What c hits on each region alone do, for c = 0 until they reach the health. A
		// region's damage depends only on how many hits it has taken, so these are fixed.
		var cumulative = new int[HitRegions.Count][];
		int most = 0;
		for (int r = 0; r < HitRegions.Count; r++)
		{
			if (MathF.Max(spread[r], 0f) <= 0f)
			{
				continue;
			}

			ArmourSet worn = armour;
			var dealt = new System.Collections.Generic.List<int> { 0 };
			while (dealt.Count <= maxHits && dealt[^1] < health)
			{
				dealt.Add(dealt[^1] + (int)MathF.Round(Absorb(ref worn, (HitRegion)r, damage, penetration, explosive)));
			}

			cumulative[r] = dealt.ToArray();
			most += dealt.Count - 1;
		}

		// No life takes more hits than every region's own count before it kills.
		most = Math.Min(most, maxHits);

		// alive[n, d]: the probability that the first n hits did d damage in all (d < health),
		// counting only the regions folded in so far.
		var alive = new double[most + 1, health];
		alive[0, 0] = 1d;
		for (int r = 0; r < HitRegions.Count; r++)
		{
			int[] dealt = cumulative[r];
			if (dealt == null)
			{
				continue;
			}

			double p = MathF.Max(spread[r], 0f) / total;
			var next = new double[most + 1, health];
			for (int n = 0; n <= most; n++)
			{
				for (int d = 0; d < health; d++)
				{
					double before = alive[n, d];
					if (before == 0d)
					{
						continue;
					}

					// C(n + c, c) · p^c, built up as c grows.
					double weight = 1d;
					for (int c = 0; c < dealt.Length && n + c <= most; c++)
					{
						if (c > 0)
						{
							weight *= p * (n + c) / c;
						}

						int sum = d + dealt[c];
						if (sum >= health)
						{
							break;
						}

						next[n + c, sum] += before * weight;
					}
				}
			}

			alive = next;
		}

		// E[hits] = Σ over n ≥ 0 of P(still alive after n hits).
		double expected = 0d;
		for (int n = 0; n <= most; n++)
		{
			for (int d = 0; d < health; d++)
			{
				expected += alive[n, d];
			}
		}

		return expected;
	}

	private static float Lookup(float[,] table, HitRegion region, BodyArmourTier tier) =>
		(uint)region < HitRegions.Count && (byte)tier <= (byte)BodyArmourTier.Heavy ? table[(int)region, (int)tier] : 0f;
}
