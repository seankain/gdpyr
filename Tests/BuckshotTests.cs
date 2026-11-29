using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Buckshot's fixed pattern (docs/LOADOUT_V2.md §4.6, LR-D18, #117): nine pellets, one
/// spawn, expanded the same on every peer with no seed; on a standing player it reaches
/// as §4.6's table (kit_model.py T10) says.
/// </summary>
public class BuckshotTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	// A standing player's hitbox: 1 m wide, 2 m tall, aimed at 1.3 m above the feet.
	private const float HalfWidth = 0.5f;
	private const float Below = 1.3f;
	private const float Above = 0.7f;

	[Fact]
	public void ThePattern_IsACentreFourAtHalfTheConeAndFourAtItsEdge()
	{
		ReadOnlySpan<Vector2> offsets = Buckshot.Offsets;
		Assert.Equal(Buckshot.Pellets, offsets.Length);
		Assert.Equal(Vector2.Zero, offsets[0]);
		for (int i = 1; i <= 4; i++)
		{
			Assert.Equal(0.5f, offsets[i].Length(), 6);
			Assert.Equal((i - 1) * 90f, Normalised(Mathf.RadToDeg(MathF.Atan2(offsets[i].Y, offsets[i].X))), 3);
		}

		for (int i = 5; i <= 8; i++)
		{
			Assert.Equal(1f, offsets[i].Length(), 6);
			Assert.Equal(45f + ((i - 5) * 90f), Normalised(Mathf.RadToDeg(MathF.Atan2(offsets[i].Y, offsets[i].X))), 3);
		}
	}

	[Theory]
	// T10: barrel → pellets on a standing player at 10, 20, 30, 40 m.
	[InlineData(PrimaryBuild.BarrelCompact, 3.0f, 9, 3, 2, 2)]
	[InlineData(PrimaryBuild.BarrelStandard, 2.2f, 9, 5, 3, 2)]
	[InlineData(PrimaryBuild.BarrelLong, 1.6f, 9, 9, 5, 3)]
	public void PelletsOnAStandingPlayer_HoldT10(byte barrel, float degrees, int at10, int at20, int at30, int at40)
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, barrel,
			PrimaryBuild.StockFull, PrimaryBuild.TubeShort), Parts);
		Assert.Equal(degrees, stats.PatternDegrees);
		float half = Mathf.DegToRad(stats.PatternDegrees);
		Assert.Equal(at10, OnTarget(half, 10f));
		Assert.Equal(at20, OnTarget(half, 20f));
		Assert.Equal(at30, OnTarget(half, 30f));
		Assert.Equal(at40, OnTarget(half, 40f));
	}

	[Theory]
	// T10: all nine (108 damage) to, and five or more (60) to [m].
	[InlineData(3.0f, 13.4, 19.0)]
	[InlineData(2.2f, 18.4, 26.0)]
	[InlineData(1.6f, 25.3, 35.8)]
	public void TheReach_HoldsT10(float degrees, double allNine, double fiveOrMore)
	{
		float half = Mathf.DegToRad(degrees);
		Assert.Equal(allNine, LastRangeWith(half, 9), 3);
		Assert.Equal(fiveOrMore, LastRangeWith(half, 5), 3);
	}

	[Fact]
	public void TheStandardBarrel_PutsAllNineIn_To184Metres_For108Damage()
	{
		PrimaryStats stats = PrimaryBuild.Stats(PrimaryBuild.DefaultPump, Parts);
		float half = Mathf.DegToRad(stats.PatternDegrees);
		Assert.Equal(9, OnTarget(half, 18.4f));
		Assert.Equal(108f, OnTarget(half, 18.4f) * stats.RoundDamage);
	}

	[Fact]
	public void TheExpansion_IsDeterministic_AndNeedsNoSeed()
	{
		var random = new Random(117);
		for (int i = 0; i < 500; i++)
		{
			Vector3 centre = Aim.Direction((float)(random.NextDouble() * 6.2), (float)(random.NextDouble() * 2.8) - 1.4f);
			float half = (float)random.NextDouble() * 0.1f;
			Vector3[] a = Buckshot.Expand(centre, half);
			Vector3[] b = Buckshot.Expand(centre, half);
			Assert.Equal(a, b);
			Assert.Equal(centre.Normalized(), a[0]);
		}
	}

	[Fact]
	public void ThePellets_KeepTheirOffsets_WhereverTheCentreGoes()
	{
		float half = Mathf.DegToRad(2.2f);
		float ring = MathF.Atan(0.5f * MathF.Tan(half));
		var random = new Random(1170);
		for (int i = 0; i < 200; i++)
		{
			// The centre after the cone: wherever Spread puts it.
			Vector3 aim = Aim.Direction((float)(random.NextDouble() * 6.2), (float)(random.NextDouble() * 1.6) - 0.8f);
			Vector3 centre = Spread.Apply(aim, Mathf.DegToRad(1.5f), (uint)random.Next());
			Vector3[] pellets = Buckshot.Expand(centre, half);
			for (int p = 1; p <= 4; p++)
			{
				Assert.Equal(ring, centre.AngleTo(pellets[p]), 4);
			}

			for (int p = 5; p <= 8; p++)
			{
				Assert.Equal(half, centre.AngleTo(pellets[p]), 4);
			}

			foreach (Vector3 pellet in pellets)
			{
				Assert.Equal(1f, pellet.Length(), 5);
			}
		}
	}

	[Fact]
	public void ForALevelShot_ZeroDegreesIsTheShootersRight_AndNinetyIsUp()
	{
		Vector3[] pellets = Buckshot.Expand(Aim.Direction(0f, 0f), Mathf.DegToRad(2f));
		Assert.True(pellets[1].X > 0f && MathF.Abs(pellets[1].Y) < 1e-6f);
		Assert.True(pellets[2].Y > 0f && MathF.Abs(pellets[2].X) < 1e-6f);
		Assert.True(pellets[3].X < 0f);
		Assert.True(pellets[4].Y < 0f);
		Assert.True(pellets[5].X > 0f && pellets[5].Y > 0f);
	}

	[Fact]
	public void NoSpread_PutsEveryPelletOnTheCentre()
	{
		Vector3 centre = Aim.Direction(0.3f, 0.1f);
		foreach (Vector3 pellet in Buckshot.Expand(centre, 0f))
		{
			Assert.Equal(centre.Normalized(), pellet);
		}
	}

	[Fact]
	public void ASpanTooSmall_IsRefused() =>
		Assert.Throws<ArgumentException>(() => Buckshot.Expand(Vector3.Forward, 0.01f, new Vector3[8]));

	/// <summary>Pellets of a level shot at a standing player <paramref name="distance"/> away, aimed at 1.3 m.</summary>
	private static int OnTarget(float halfAngle, float distance)
	{
		int hits = 0;
		foreach (Vector3 pellet in Buckshot.Expand(Aim.Direction(0f, 0f), halfAngle))
		{
			// Where the pellet crosses the plane square to the shot at the distance.
			Vector3 at = pellet * (distance / -pellet.Z);
			if (MathF.Abs(at.X) <= HalfWidth && at.Y >= -Below && at.Y <= Above)
			{
				hits++;
			}
		}

		return hits;
	}

	/// <summary>kit_model.py's <c>last_range_with</c>: the last tenth of a metre before fewer than <paramref name="pellets"/> hit.</summary>
	private static double LastRangeWith(float halfAngle, int pellets)
	{
		int tenths = 0;
		while (tenths < 2000 && OnTarget(halfAngle, (tenths + 1) / 10f) >= pellets)
		{
			tenths++;
		}

		return tenths / 10.0;
	}

	private static float Normalised(float degrees) => degrees < -0.001f ? degrees + 360f : degrees;
}
