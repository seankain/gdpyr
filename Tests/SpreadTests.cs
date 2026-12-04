using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

public class SpreadTests
{
	private static readonly Vector3 Forward = new(0f, 0f, -1f);

	private static float AngleBetween(Vector3 a, Vector3 b) =>
		MathF.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1f, 1f));

	[Fact]
	public void AConeOfZeroChangesNothing()
	{
		// M2's four weapons all author 0 degrees, so this is the path every existing
		// shot takes (docs/IMPLEMENTATION_PLAN.md §7).
		Assert.Equal(Forward, Spread.Apply(Forward, 0f, seed: 12345u));
	}

	[Fact]
	public void TheResultIsAUnitVectorInsideTheCone()
	{
		float cone = Spread.ConeFromDegrees(3f);

		for (uint shot = 0; shot < 2000; shot++)
		{
			Vector3 result = Spread.Apply(Forward, cone, Spread.Seed(7, 3, shot));

			Assert.Equal(1f, result.Length(), 3);
			Assert.True(AngleBetween(Forward, result) <= cone + 1e-4f,
				$"shot {shot} left the cone");
		}
	}

	[Fact]
	public void TheSameShotAlwaysGoesTheSameWay()
	{
		// The whole point: the server, the shooter's client and every other client
		// derive this independently and must agree (docs/NETCODE.md §4.3).
		uint seed = Spread.Seed(ownerId: 4, definitionId: 2, shotIndex: 91);
		Vector3 first = Spread.Apply(Forward, Spread.ConeFromDegrees(5f), seed);

		for (int i = 0; i < 1000; i++)
		{
			Assert.Equal(first, Spread.Apply(Forward, Spread.ConeFromDegrees(5f), seed));
		}
	}

	[Fact]
	public void ConsecutiveShotsGoDifferentWays()
	{
		float cone = Spread.ConeFromDegrees(4f);
		Vector3 a = Spread.Apply(Forward, cone, Spread.Seed(1, 3, 10));
		Vector3 b = Spread.Apply(Forward, cone, Spread.Seed(1, 3, 11));

		Assert.NotEqual(a, b);
	}

	[Fact]
	public void DifferentShootersWithTheSameShotIndexDiffer()
	{
		// Otherwise a firing line of twenty units would put every round of a volley
		// down the same line.
		float cone = Spread.ConeFromDegrees(4f);
		Vector3 a = Spread.Apply(Forward, cone, Spread.Seed(-1, 3, 5));
		Vector3 b = Spread.Apply(Forward, cone, Spread.Seed(-2, 3, 5));

		Assert.NotEqual(a, b);
	}

	[Fact]
	public void ShotsFillTheConeRatherThanPilingIntoTheMiddle()
	{
		// Uniform over the spherical cap means E[1 - cos θ] is half of (1 - cos cone).
		// Sampling the angle uniformly instead would make a wide cone behave like a
		// narrow one, which is the bug this test exists to catch.
		float cone = Spread.ConeFromDegrees(10f);
		float expected = (1f - MathF.Cos(cone)) * 0.5f;

		double total = 0;
		const int Samples = 20000;
		for (uint shot = 0; shot < Samples; shot++)
		{
			Vector3 result = Spread.Apply(Forward, cone, Spread.Seed(3, 1, shot));
			total += 1f - Forward.Dot(result);
		}

		double mean = total / Samples;
		Assert.InRange(mean, expected * 0.9, expected * 1.1);
	}

	[Fact]
	public void AVerticalShotDoesNotDegenerate()
	{
		// The cone's frame is built from a reference vector, and Up is useless as one
		// when the shot is already up.
		float cone = Spread.ConeFromDegrees(6f);

		foreach (Vector3 direction in new[] { Vector3.Up, Vector3.Down })
		{
			Vector3 result = Spread.Apply(direction, cone, Spread.Seed(9, 0, 3));

			Assert.Equal(1f, result.Length(), 3);
			Assert.True(AngleBetween(direction, result) <= cone + 1e-4f);
		}
	}

	[Fact]
	public void AZeroDirectionStaysZero()
	{
		Assert.Equal(Vector3.Zero, Spread.Apply(Vector3.Zero, Spread.ConeFromDegrees(5f), 1u));
	}

	[Fact]
	public void DegreesConvertToRadiansAndClamp()
	{
		Assert.Equal(0f, Spread.ConeFromDegrees(0f));
		Assert.Equal(0f, Spread.ConeFromDegrees(-3f));
		Assert.Equal(MathF.PI / 180f, Spread.ConeFromDegrees(1f), 6);
		Assert.Equal(MathF.PI / 2f, Spread.ConeFromDegrees(400f), 6);
	}

	// ---- the miss ring (docs/ENGAGEMENT.md §4.2) ----------------------------------

	/// <summary>The rifleman's: a ring of 0.7–1.6 m above a 0.4 m floor, walking at most 0.15 m a round.</summary>
	private static readonly TokenAimTraits Ring = new(2f, 90, 2f, 0.7f, 1.6f, 0.4f, 0.15f);

	private static readonly float RiflemanCone = Spread.ConeFromDegrees(2.5f);

	[Fact]
	public void TheRing_IsUniformOverTheAnnulus()
	{
		int n = 20_000;
		double squares = 0d;
		int[] quadrants = new int[4];
		for (uint i = 0; i < n; i++)
		{
			Vector2 offset = Spread.Ring(0.7f, 1.6f, i * 2_654_435_761u);
			float r = offset.Length();
			Assert.InRange(r, 0.7f - 1e-5f, 1.6f + 1e-5f);
			squares += r * r;
			quadrants[(offset.X >= 0f ? 0 : 1) + (offset.Y >= 0f ? 0 : 2)]++;
		}

		// Uniform over the area: r² is uniform between the radii' squares.
		Assert.InRange(squares / n, ((0.49 + 2.56) / 2d) - 0.015, ((0.49 + 2.56) / 2d) + 0.015);
		Assert.All(quadrants, q => Assert.InRange(q, n / 4 - 300, n / 4 + 300));
		Assert.Equal(Vector2.Zero, Spread.Ring(0.7f, 0f, 5u));
	}

	[Fact]
	public void TheOffset_IsDrawnOnceABurst_AndWalksAtMostTheDrift_InsideTheRing()
	{
		var state = new MissRingState();
		uint shot = 0;
		var firsts = new System.Collections.Generic.HashSet<Vector2>();
		for (uint burst = 0; burst < 200; burst++)
		{
			Vector2 previous = MissRing.Next(ref state, Ring, -3, burst, shot++);
			Assert.True(firsts.Add(previous));
			Assert.Equal(Spread.Ring(0.7f, 1.6f, Spread.Seed(-3, MissRing.RingSalt, burst)), previous);
			for (int round = 1; round < 5; round++)
			{
				Vector2 offset = MissRing.Next(ref state, Ring, -3, burst, shot++);
				Assert.InRange(offset.Length(), 0.7f - 1e-5f, 1.6f + 1e-5f);
				// At most the drift; put back onto the inner circle, a step lengthens by under 1 %.
				Assert.True(offset.DistanceTo(previous) <= 0.15f * 1.01f, $"burst {burst}: {offset.DistanceTo(previous)}");
				Assert.NotEqual(previous, offset);
				previous = offset;
			}
		}

		// The same unit, burst and rounds: the same offsets.
		var again = new MissRingState();
		var replay = new MissRingState();
		for (uint s = 0; s < 20; s++)
		{
			Assert.Equal(MissRing.Next(ref again, Ring, -9, s / 4, s), MissRing.Next(ref replay, Ring, -9, s / 4, s));
		}
	}

	[Fact]
	public void TheGuard_LeavesNoRoundCrossingItsTargetsCapsule_Over10000Seeds_At5To45m()
	{
		// Any bearing, ground 1 m higher or lower, the target standing, crouched or sliding,
		// moving (its capsule led up to 0.3 m), and the rifleman's cone or the gunner's.
		int turned = 0;
		var state = new MissRingState();
		for (uint i = 0; i < 10_000; i++)
		{
			uint seed = Spread.Seed(-2, 203, i);
			float d = 5f + (Spread.Unit(seed) * 40f);
			float bearing = Spread.Unit(seed ^ 0x1111u) * MathF.Tau;
			float height = new[] { 2f, 1.2f, 1f }[(int)(Spread.Unit(seed ^ 0x2222u) * 3f)];
			float ground = (Spread.Unit(seed ^ 0x3333u) * 2f) - 1f;
			Vector3 lead = new Vector3(Spread.Signed(seed ^ 0x4444u), 0f, Spread.Signed(seed ^ 0x5555u)) * 0.2f;
			float cone = Spread.Unit(seed ^ 0x6666u) < 0.5f ? RiflemanCone : Spread.ConeFromDegrees(3f);

			var muzzle = new Vector3(0f, 1.5f, 0f);
			var feet = new Vector3(d * MathF.Cos(bearing), ground, d * MathF.Sin(bearing));
			HitCapsule now = HitCapsule.FromFeet(feet, height, 0.5f);
			HitCapsule led = HitCapsule.FromFeet(feet + lead, height, 0.5f);
			Vector2 offset = MissRing.Next(ref state, Ring, -2, i / 4, i);
			uint coneSeed = Spread.Seed(-2, 3, i);

			Vector3 direction = MissRing.Aim(muzzle, led.Center, feet.Y, offset, Ring.RingFloor, led,
				new Vector2(lead.X, lead.Z).Length(), 0f, cone, coneSeed);
			float length = muzzle.DistanceTo(led.Center) + 0.3f + MissRing.GuardPastMeters;
			Assert.False(Hitbox.SegmentIntersects(led, muzzle, muzzle + (direction * length), 0f, out _), $"seed {i}");
			Assert.False(Hitbox.SegmentIntersects(now, muzzle, muzzle + (direction * length), 0f, out _), $"seed {i}");

			Vector3 unguarded = Spread.Apply(
				(MissRing.Point(muzzle, led.Center, feet.Y, offset, Ring.RingFloor) - muzzle).Normalized(), cone, coneSeed);
			turned += Hitbox.SegmentIntersects(led, muzzle, muzzle + (unguarded * length), 0f, out _) ? 1 : 0;
		}

		// The guard had work to do: the cone carries a fifth or so of the ring back onto the body.
		Assert.InRange(turned, 1_000, 3_000);
	}

	[Fact]
	public void TheGuard_LeavesNoRoundStrikingItsTarget_FlownAsItFalls_Over10000Seeds_At5To45m()
	{
		// The rifleman's round (Weapons/projectiles/rifle_556.tres) flown tick by tick through the
		// integrator and tested chord by chord, as the server does. Guarded for its fall, none
		// strikes; guarded as a straight line, some (40 of the 10,000) drop onto the head they
		// were aimed over.
		ProjectileParams round = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		const float speed = 340f;
		int fellOn = 0;
		var state = new MissRingState();
		var straight = new MissRingState();
		for (uint i = 0; i < 10_000; i++)
		{
			uint seed = Spread.Seed(-3, 203, i);
			float d = 5f + (Spread.Unit(seed) * 40f);
			float bearing = Spread.Unit(seed ^ 0x1111u) * MathF.Tau;
			float height = new[] { 2f, 1.2f, 1f }[(int)(Spread.Unit(seed ^ 0x2222u) * 3f)];
			float ground = (Spread.Unit(seed ^ 0x3333u) * 2f) - 1f;
			uint coneSeed = Spread.Seed(-3, 3, i);

			var muzzle = new Vector3(0f, 1.5f, 0f);
			var feet = new Vector3(d * MathF.Cos(bearing), ground, d * MathF.Sin(bearing));
			HitCapsule body = HitCapsule.FromFeet(feet, height, 0.5f);
			float drop = MissRing.DropOver(round, speed, muzzle, body, 0f);
			Assert.InRange(drop, 0f, 0.15f);

			Vector2 offset = MissRing.Next(ref state, Ring, -3, i / 4, i);
			Vector3 guarded = MissRing.Aim(muzzle, body.Center, feet.Y, offset, Ring.RingFloor, body, 0f, drop,
				RiflemanCone, coneSeed);
			Assert.False(Strikes(round, speed, muzzle, guarded, body, d + 2f), $"seed {i}");

			Vector2 asBefore = MissRing.Next(ref straight, Ring, -3, i / 4, i);
			Vector3 line = MissRing.Aim(muzzle, body.Center, feet.Y, asBefore, Ring.RingFloor, body, 0f, 0f,
				RiflemanCone, coneSeed);
			fellOn += Strikes(round, speed, muzzle, line, body, d + 2f) ? 1 : 0;
		}

		Assert.InRange(fellOn, 10, 200);
	}

	[Fact]
	public void TheRoundsDrop_IsTheIntegratorsByTheCapsulesFarSide_AndNoneForOneThatDoesNotGetThere()
	{
		ProjectileParams round = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		var muzzle = new Vector3(0f, 1.5f, 0f);
		HitCapsule body = HitCapsule.FromFeet(new Vector3(0f, 0f, -38.5f), 2f, 0.5f);

		// 39 m: about 7 cm at 340 m/s, a little more than drag-free (0.0644 m).
		Assert.Equal(KitReadouts.DropAt(round, 340f, 39f), MissRing.DropOver(round, 340f, muzzle, body, 0f));
		Assert.InRange(MissRing.DropOver(round, 340f, muzzle, body, 0f), 0.0645f, 0.075f);
		Assert.Equal(KitReadouts.DropAt(round, 340f, 39.3f), MissRing.DropOver(round, 340f, muzzle, body, 0.3f));
		Assert.Equal(0f, MissRing.DropOver(round, 0f, muzzle, body, 0f));

		HitCapsule guarded = MissRing.Guarded(body, 0.07f);
		Assert.Equal(body.Bottom, guarded.Bottom);
		Assert.Equal(body.Top + new Vector3(0f, 0.07f, 0f), guarded.Top);
		Assert.Equal(body.Radius, guarded.Radius);
	}

	[Fact]
	public void ThePlaceGuard_LeavesNoRoundStrikingAPlayer_AtAPlaceMisjudgedAlongTheLineToThem_Over10000Seeds()
	{
		// A place is where a player was reckoned to be: on the line to them at half to one and
		// a half times their range, up to 1 m off it; a second player stands 2-8 m from the
		// first, but not within 1.5 m of the unit. Flown as it falls, no guarded round strikes
		// either; unguarded, many do.
		ProjectileParams round = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		const float speed = 340f;
		Span<HitCapsule> bodies = stackalloc HitCapsule[2];
		int unguarded = 0;
		int turned = 0;
		for (uint i = 0; i < 10_000; i++)
		{
			uint seed = Spread.Seed(-4, 203, i);
			float d = 5f + (Spread.Unit(seed) * 40f);
			float bearing = Spread.Unit(seed ^ 0x1111u) * MathF.Tau;
			float height = new[] { 2f, 1.2f, 1f }[(int)(Spread.Unit(seed ^ 0x2222u) * 3f)];
			float cone = Spread.Unit(seed ^ 0x6666u) < 0.5f ? RiflemanCone : Spread.ConeFromDegrees(3f);
			var muzzle = new Vector3(0f, 1.5f, 0f);
			var feet = new Vector3(d * MathF.Cos(bearing), 0f, d * MathF.Sin(bearing));
			bodies[0] = HitCapsule.FromFeet(feet, height, 0.5f);
			float apart = 2f + (Spread.Unit(seed ^ 0x7777u) * 6f);
			float turn = Spread.Unit(seed ^ 0x8888u) * MathF.Tau;
			bodies[1] = HitCapsule.FromFeet(feet + new Vector3(apart * MathF.Cos(turn), 0f, apart * MathF.Sin(turn)),
				2f, 0.5f);

			// Nobody stands where the unit does.
			if (new Vector2(bodies[1].Center.X, bodies[1].Center.Z).Length() < 1.5f)
			{
				continue;
			}

			Vector3 place = muzzle + ((bodies[0].Center - muzzle) * (0.5f + Spread.Unit(seed ^ 0x9999u)))
				+ (new Vector3(Spread.Signed(seed ^ 0xAAAAu), Spread.Signed(seed ^ 0xBBBBu) * 0.5f,
					Spread.Signed(seed ^ 0xCCCCu)) * 0.7f);
			Vector3 aimed = Spread.Apply((place - muzzle).Normalized(), cone, Spread.Seed(-4, 3, i));
			Vector3 guarded = MissRing.GuardPlace(muzzle, aimed, bodies, round, speed);
			float range = d + apart + 2f;

			Assert.False(Strikes(round, speed, muzzle, guarded, bodies[0], range), $"seed {i}");
			Assert.False(Strikes(round, speed, muzzle, guarded, bodies[1], range), $"seed {i}");
			unguarded += Strikes(round, speed, muzzle, aimed, bodies[0], range)
				|| Strikes(round, speed, muzzle, aimed, bodies[1], range) ? 1 : 0;
			turned += guarded != aimed ? 1 : 0;
		}

		// 3,323 unguarded strike one of the two; the guard turns 5,502.
		Assert.InRange(unguarded, 2_500, 4_500);
		Assert.InRange(turned, unguarded, 7_000);
	}

	[Fact]
	public void ThePlaceGuard_LeavesARoundPassingWellClear_Alone_AndGuardsNobodyItIsNotGiven()
	{
		ProjectileParams round = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		var muzzle = new Vector3(0f, 1.5f, 0f);
		HitCapsule body = HitCapsule.FromFeet(new Vector3(20f, 0f, 0f), 2f, 0.5f);

		Vector3 wide = (new Vector3(20f, 1f, 3f) - muzzle).Normalized();
		Assert.Equal(wide, MissRing.GuardPlace(muzzle, wide, stackalloc HitCapsule[] { body }, round, 340f));

		// 3 m over the head, and 1.2 m: no fall or slope brings either down onto them.
		Vector3 over = (new Vector3(20f, 5f, 0f) - muzzle).Normalized();
		Assert.Equal(over, MissRing.GuardPlace(muzzle, over, stackalloc HitCapsule[] { body }, round, 340f));
		Vector3 justOver = (new Vector3(20f, 3.2f, 0f) - muzzle).Normalized();
		Assert.Equal(justOver, MissRing.GuardPlace(muzzle, justOver, stackalloc HitCapsule[] { body }, round, 340f));

		Vector3 at = (body.Center - muzzle).Normalized();
		Assert.Equal(at, MissRing.GuardPlace(muzzle, at, ReadOnlySpan<HitCapsule>.Empty, round, 340f));
		Assert.NotEqual(at, MissRing.GuardPlace(muzzle, at, stackalloc HitCapsule[] { body }, round, 340f));

		// At the chest, 0.1 m to one side: turned to pass 0.7 m from the axis on that side,
		// keeping its slope.
		Vector3 close = (new Vector3(20f, 1f, -0.1f) - muzzle).Normalized();
		Vector3 turned = MissRing.GuardPlace(muzzle, close, stackalloc HitCapsule[] { body }, round, 340f);
		float heading = MathF.Atan2(turned.Z, turned.X);
		Assert.InRange(20f * MathF.Sin(-heading), 0.69f, 0.71f);
		Assert.Equal(close.Y, turned.Y, 5);
	}

	[Fact]
	public void ThePlaceGuard_AllowsForTheFall_WhereItIsMoreThanTheClearance()
	{
		// At 100 m a rifle round falls about half a metre: aimed 0.3 m over the head, it lands on
		// it. Within the clearance alone it would pass for a miss.
		ProjectileParams round = ProjectileParams.FromGramsAndMillimeters(4f, 2.8f, 0.295f);
		var muzzle = new Vector3(0f, 1.5f, 0f);
		HitCapsule body = HitCapsule.FromFeet(new Vector3(100f, 0f, 0f), 2f, 0.5f);
		Assert.InRange(MissRing.DropOver(round, 340f, muzzle, body, 0f), 0.45f, 0.6f);

		Vector3 over = (new Vector3(100f, body.Top.Y + body.Radius + 0.3f, 0f) - muzzle).Normalized();
		Assert.True(Strikes(round, 340f, muzzle, over, body, 102f));

		Vector3 guarded = MissRing.GuardPlace(muzzle, over, stackalloc HitCapsule[] { body }, round, 340f);
		Assert.NotEqual(over, guarded);
		Assert.False(Strikes(round, 340f, muzzle, guarded, body, 102f));
	}

	/// <summary>Whether a round fired along <paramref name="direction"/> strikes <paramref name="body"/> before passing <paramref name="range"/>.</summary>
	private static bool Strikes(in ProjectileParams round, float speed, Vector3 muzzle, Vector3 direction,
		in HitCapsule body, float range)
	{
		Vector3 position = muzzle;
		Vector3 velocity = direction * speed;
		for (int tick = 0; tick < 60; tick++)
		{
			Vector3 from = position;
			Ballistics.Integrate(SimConfig.TickDelta, SimConfig.ProjectileSubSteps, ref position, ref velocity, round);
			if (Hitbox.SegmentIntersects(body, from, position, 0f, out _))
			{
				return true;
			}

			if (new Vector2(position.X - muzzle.X, position.Z - muzzle.Z).Length() > range)
			{
				return false;
			}
		}

		return false;
	}

	[Fact]
	public void TheGuard_LeavesARoundThatMisses_Alone_AndTurnsOneThatHits_ToItsSide()
	{
		var muzzle = new Vector3(0f, 1.5f, 0f);
		HitCapsule capsule = HitCapsule.FromFeet(new Vector3(20f, 0f, 0f), 2f, 0.5f);

		Vector3 wide = (new Vector3(20f, 1f, 1.2f) - muzzle).Normalized();
		Assert.Equal(wide, Hitbox.Deflect(capsule, muzzle, wide, 21f, 0.2f));

		// At the chest, 0.1 m to one side: turned to pass 0.7 m from the axis on that side.
		Vector3 close = (new Vector3(20f, 1f, -0.1f) - muzzle).Normalized();
		Vector3 turned = Hitbox.Deflect(capsule, muzzle, close, 21f, 0.2f);
		Assert.False(Hitbox.SegmentIntersects(capsule, muzzle, muzzle + (turned * 21f), 0f, out _));
		float across = turned.Z * (20f / turned.X);
		Assert.InRange(across, -0.71f, -0.69f);
		Assert.Equal(1.5f + (close.Y * 20f / close.X), 1.5f + (turned.Y * 20f / turned.X), 2);
	}

	[Fact]
	public void TheAimPoint_IsTheChestMovedAcrossTheLineOfFireAndUp_NeverBelowTheFloor()
	{
		var muzzle = new Vector3(0f, 1.5f, 0f);
		var chest = new Vector3(0f, 1.2f, -20f);

		// Across is horizontal and square to the line of fire; up is up.
		Vector3 point = MissRing.Point(muzzle, chest, 0.2f, new Vector2(1f, 0.5f), 0.4f);
		Assert.Equal(1.7f, point.Y, 5);
		Assert.Equal(-20f, point.Z, 5);
		Assert.Equal(1f, MathF.Abs(point.X), 5);

		// An offset that would put it below 0.4 m over the feet stops there: a strike by the feet.
		Assert.Equal(0.6f, MissRing.Point(muzzle, chest, 0.2f, new Vector2(0.2f, -1.5f), 0.4f).Y, 5);
	}

	[Fact]
	public void TheShareOfRingRoundsPassingWithinNearMissOfTheAxis_MatchesTheModel()
	{
		// docs/engagement/fire_model.py, the guarded ring in bursts of 3–5 walking 0.15 m a round:
		// near misses 0.843 of rounds at 15 m and 0.633 at 30 m, no hits. Without the guard,
		// 0.19 hits at both.
		foreach ((float d, double near) in new[] { (15f, 0.843), (30f, 0.633) })
		{
			(double hits, double nearShare) = Shares(d, guard: true);
			Assert.Equal(0d, hits);
			Assert.InRange(nearShare, near - 0.03, near + 0.03);

			(double unguardedHits, _) = Shares(d, guard: false);
			Assert.InRange(unguardedHits, 0.16, 0.22);
		}
	}

	/// <summary>
	/// 10 000 rounds from the muzzle at 1.5 m at a standing player <paramref name="d"/> metres
	/// down the x axis, in bursts of 3–5, as <c>fire_model.py</c> measures them: hits, and rounds
	/// passing within NearMiss's 1.5 m of the capsule's axis where they cross the body's plane,
	/// not counting those that met the ground first.
	/// </summary>
	private static (double Hits, double Near) Shares(float d, bool guard)
	{
		const int Rounds = 10_000;
		const int Owner = -11;
		var muzzle = new Vector3(0f, 1.5f, 0f);
		HitCapsule capsule = HitCapsule.FromFeet(new Vector3(d, 0f, 0f), 2f, 0.5f);
		var state = new MissRingState();
		int hits = 0;
		int near = 0;
		uint shot = 0;
		for (uint burst = 0; shot < Rounds; burst++)
		{
			int length = FireDiscipline.Draw(3, 5, Spread.Seed(Owner, FireDiscipline.BurstSalt, burst));
			for (int k = 0; k < length && shot < Rounds; k++, shot++)
			{
				Vector2 offset = MissRing.Next(ref state, Ring, Owner, burst, shot);
				uint coneSeed = Spread.Seed(Owner, 3, shot);
				Vector3 direction = guard
					? MissRing.Aim(muzzle, capsule.Center, 0f, offset, Ring.RingFloor, capsule, 0f, 0f, RiflemanCone,
						coneSeed)
					: Spread.Apply((MissRing.Point(muzzle, capsule.Center, 0f, offset, Ring.RingFloor) - muzzle).Normalized(),
						RiflemanCone, coneSeed);

				float t = d / direction.X;
				float y = 1.5f + (direction.Y * t);
				float z = direction.Z * t;
				if (y < 0f)
				{
					continue;
				}

				if (Hitbox.SegmentIntersects(capsule, muzzle, muzzle + (direction * (d + 1f)), 0f, out _))
				{
					hits++;
					continue;
				}

				float axis = MathF.Sqrt(MathF.Pow(y - Math.Clamp(y, 0.5f, 1.5f), 2f) + (z * z));
				near += axis <= 1.5f ? 1 : 0;
			}
		}

		return (hits / (double)Rounds, near / (double)Rounds);
	}
}
