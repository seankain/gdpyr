using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// A squad spread across its way (docs/ENGAGEMENT.md §4.5, E4): lanes
/// <see cref="Formation.FormationMeters"/> apart across one axis per squad, in the members'
/// order across it, a lead ahead of the squad, and dropped where a box or the leash is.
/// </summary>
public class FormationTests
{
	private static readonly Vector3 Centroid = new(0f, 0f, 0f);

	/// <summary>Sixty metres on, along −Z: the way Godot faces.</summary>
	private static readonly Vector3 Point = new(0f, 0f, -60f);

	private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

	[Theory]
	[InlineData(2)]
	[InlineData(5)]
	[InlineData(9)]
	public void Offsets_AreFormationMetresApart_AcrossTheAxis_CentredOnIt_InRankOrder(int count)
	{
		Vector3 across = Formation.Across(Centroid, Point);
		Assert.Equal(1f, across.Length(), 5);
		Assert.Equal(0f, across.Dot((Point - Centroid).Normalized()), 5);

		Vector3 sum = Vector3.Zero;
		for (int rank = 0; rank < count; rank++)
		{
			Vector3 offset = Formation.Offset(rank, count, Centroid, Point, Formation.FormationMeters);
			Assert.Equal(0f, offset.Dot(Point - Centroid), 3);
			sum += offset;
			if (rank > 0)
			{
				Vector3 previous = Formation.Offset(rank - 1, count, Centroid, Point, Formation.FormationMeters);
				Assert.Equal(Formation.FormationMeters, Flat(offset, previous), 4);
				Assert.True(offset.Dot(across) > previous.Dot(across));
			}
		}

		Assert.Equal(0f, sum.Length(), 3);
	}

	[Fact]
	public void ARankOutsideTheSquad_IsItsNearestEnd()
	{
		// The census counted the squad before a member joined or left: never off the line.
		Assert.Equal(Formation.Offset(4, 5, Centroid, Point, 5f), Formation.Offset(7, 5, Centroid, Point, 5f));
		Assert.Equal(Formation.Offset(0, 5, Centroid, Point, 5f), Formation.Offset(-1, 5, Centroid, Point, 5f));
	}

	[Fact]
	public void OneMember_OrNoAxis_HasNoOffset()
	{
		Assert.Equal(Vector3.Zero, Formation.Offset(0, 1, Centroid, Point, 5f));
		Assert.Equal(Vector3.Zero, Formation.Offset(2, 5, Centroid, Centroid + new Vector3(0.5f, 0f, 0f), 5f));
		Assert.False(Formation.TryLane(Centroid, Centroid, Centroid + new Vector3(0f, 0f, -0.5f), 0, 3, 5f, 10f,
			out _));
	}

	[Fact]
	public void TheLane_IsTheLeadAheadOfTheSquad_OrOfAMemberAheadOfIt_AndStopsAtThePointsLine()
	{
		Vector3 offset = Formation.Offset(0, 3, Centroid, Point, 5f);

		// Behind the centroid, or level with it: the lead ahead of the centroid.
		Assert.True(Formation.TryLane(new Vector3(-2f, 0f, 3f), Centroid, Point, 0, 3, 5f, 10f, out Vector3 lane));
		AssertClose(new Vector3(0f, 0f, -10f) + offset, lane);

		// Ahead of it: the lead ahead of itself, so it never turns back.
		Assert.True(Formation.TryLane(new Vector3(0f, 0f, -6f), Centroid, Point, 0, 3, 5f, 10f, out lane));
		AssertClose(new Vector3(0f, 0f, -16f) + offset, lane);

		// Within the lead of the point's line: on that line, beside the point.
		Assert.True(Formation.TryLane(new Vector3(0f, 0f, -55f), Centroid, Point, 0, 3, 5f, 10f, out lane));
		AssertClose(Point + offset, lane);
	}

	[Fact]
	public void MembersAbreast_WalkToLanesThatNeverCross()
	{
		// Nine abreast and bunched, ranked by the census across the axis. Lanes are parallel,
		// so they never cross; walks onto them from a line abreast keep their order, so they
		// do not either. (From different depths a walk onto a lane can cross a neighbour's
		// walk: the order is across the axis, not along it.)
		var census = new SquadCensus();
		Vector3[] at =
		{
			new(-31f, 0f, 0f), new(-30.5f, 0f, 0f), new(-29f, 0f, 0f), new(-30f, 0f, 0f), new(-28f, 0f, 0f),
			new(-32f, 0f, 0f), new(-33f, 0f, 0f), new(-27.5f, 0f, 0f), new(-29.5f, 0f, 0f),
		};
		var point = new Vector3(-30f, 0f, -62f);
		census.Begin();
		for (int i = 0; i < at.Length; i++)
		{
			census.Add(0, (ushort)(i + 1), at[i], false, OwnerId.None);
		}

		Vector3 centroid = census.CentroidOf(0);
		Vector3 across = Formation.Across(centroid, point);
		var lanes = new Vector3[at.Length];
		for (int i = 0; i < at.Length; i++)
		{
			int rank = census.AcrossRank(0, (ushort)(i + 1), across);
			Assert.True(Formation.TryLane(at[i], centroid, point, rank, at.Length, Formation.FormationMeters,
				Formation.LeadMeters, out lanes[i]));
		}

		for (int i = 0; i < at.Length; i++)
		{
			for (int j = 0; j < at.Length; j++)
			{
				if (i == j)
				{
					continue;
				}

				// The order across the axis is kept: neighbours stay neighbours.
				if (at[i].Dot(across) < at[j].Dot(across))
				{
					Assert.True(lanes[i].Dot(across) < lanes[j].Dot(across));
				}

				Assert.True(Flat(lanes[i], lanes[j]) >= Formation.FormationMeters - 1e-3f);
				Assert.False(Cross(at[i], lanes[i], at[j], lanes[j]), $"{i} and {j} cross");
			}
		}
	}

	[Fact]
	public void AMemberWithAPostOfItsOwn_GoesToItWithinTheLeadOfThePointsLine_AndOthersKeepTheirLane()
	{
		var post = new Vector3(3f, 0f, -58f);
		Assert.True(Formation.TryPlace(new Vector3(0f, 0f, -20f), Centroid, Point, post, 0, 3, 5f, 10f, out Vector3 at));
		Assert.NotEqual(post, at);

		Assert.False(Formation.TryPlace(new Vector3(0f, 0f, -51f), Centroid, Point, post, 0, 3, 5f, 10f, out at));
		Assert.Equal(post, at);

		// Its own place the shared point: its lane, to the end.
		Assert.True(Formation.TryPlace(new Vector3(0f, 0f, -51f), Centroid, Point, Point, 0, 3, 5f, 10f, out at));
		AssertClose(Point + Formation.Offset(0, 3, Centroid, Point, 5f), at);

		// No axis: its own place.
		Assert.False(Formation.TryPlace(Centroid, Centroid, Centroid, post, 0, 3, 5f, 10f, out at));
		Assert.Equal(post, at);
	}

	[Fact]
	public void APointInsideABox_OrOutsideTheLeash_IsDropped()
	{
		var cover = new CoverBoard();
		Assert.Equal(0, cover.AddLevel(new Vector3(10f, 0.6f, 0f), 0f, new Vector3(4f, 1.2f, 0.8f)));

		Assert.False(Formation.Allows(new Vector3(10f, 0f, 0f), cover, 0.4f, false, Vector3.Zero, 0f));
		Assert.False(Formation.Allows(new Vector3(12.3f, 0f, 0f), cover, 0.4f, false, Vector3.Zero, 0f));
		Assert.True(Formation.Allows(new Vector3(12.5f, 0f, 0f), cover, 0.4f, false, Vector3.Zero, 0f));

		Assert.True(Formation.Allows(new Vector3(0f, 0f, 20f), cover, 0.4f, true, Vector3.Zero, 20f));
		Assert.False(Formation.Allows(new Vector3(0f, 0f, 20.5f), cover, 0.4f, true, Vector3.Zero, 20f));
		Assert.True(Formation.Allows(new Vector3(0f, 0f, 20.5f), null, 0.4f, false, Vector3.Zero, 20f));
	}

	[Fact]
	public void TheAcrossRank_CountsSquadMatesFurtherAgainstTheAxis_TiesToTheLowerId()
	{
		var census = new SquadCensus();
		census.Begin();
		census.Add(0, 5, new Vector3(3f, 0f, 0f), false, OwnerId.None);
		census.Add(0, 2, new Vector3(-3f, 0f, 9f), false, OwnerId.None);
		census.Add(0, 7, new Vector3(3f, 0f, -4f), false, OwnerId.None);
		census.Add(1, 3, new Vector3(-50f, 0f, 0f), false, OwnerId.None);

		Vector3 across = Vector3.Right;
		Assert.Equal(0, census.AcrossRank(0, 2, across));
		Assert.Equal(1, census.AcrossRank(0, 5, across));
		Assert.Equal(2, census.AcrossRank(0, 7, across));
		Assert.Equal(0, census.AcrossRank(1, 3, across));
		Assert.Equal(-1, census.AcrossRank(0, 3, across));
		Assert.Equal(-1, census.AcrossRank(0, 9, across));

		// The other way across, the other order; the tie still to the lower id.
		Assert.Equal(2, census.AcrossRank(0, 2, Vector3.Left));
		Assert.Equal(0, census.AcrossRank(0, 5, Vector3.Left));
		Assert.Equal(1, census.AcrossRank(0, 7, Vector3.Left));
	}

	[Fact]
	public void PlacingCostsNothing()
	{
		var census = new SquadCensus();
		var cover = new CoverBoard();
		cover.AddLevel(new Vector3(10f, 0.6f, 0f), 0f, new Vector3(4f, 1.2f, 0.8f));
		Run();
		long before = GC.GetAllocatedBytesForCurrentThread();
		Run();
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

		void Run()
		{
			census.Begin();
			for (int i = 1; i <= 12; i++)
			{
				census.Add(i % 3, (ushort)i, new Vector3(i, 0f, -i), false, OwnerId.None);
			}

			for (int i = 1; i <= 12; i++)
			{
				Vector3 across = Formation.Across(census.CentroidOf(i % 3), Point);
				int rank = census.AcrossRank(i % 3, (ushort)i, across);
				Formation.TryPlace(new Vector3(i, 0f, -i), census.CentroidOf(i % 3), Point, Point, rank, 4, 5f, 10f,
					out Vector3 at);
				Formation.Allows(at, cover, 0.4f, true, Vector3.Zero, 40f);
			}
		}
	}

	// ---- staging posts (E5) --------------------------------------------------------

	[Fact]
	public void AtItsStagingPoint_ASquadWaitsOnARing_FiveMetresApartRoundIt_TheFirstTowardsItsAttack()
	{
		var staging = new Vector3(10f, 2f, -40f);
		Vector3 attack = staging + new Vector3(0f, 0f, -60f);
		Vector3[] posts = new Vector3[4];
		for (int rank = 0; rank < 4; rank++)
		{
			posts[rank] = Formation.StagingPost(staging, attack, rank, 4, 5f, 10f);
			Assert.Equal(staging.Y, posts[rank].Y, 4);
		}

		// Four on a ring of 4 × 5 m round, all at one radius.
		float radius = 4f * 5f / MathF.Tau;
		Assert.All(posts, post => Assert.Equal(radius, Flat(post, staging), 3));
		AssertClose(staging + new Vector3(0f, 0f, -radius), posts[0]);
		for (int i = 0; i < 4; i++)
		{
			for (int j = i + 1; j < 4; j++)
			{
				Assert.True(Flat(posts[i], posts[j]) > 4f, $"posts {i} and {j} are {Flat(posts[i], posts[j])} m apart");
			}
		}
	}

	[Fact]
	public void TwoWaitFiveMetresApart_OneOnThePoint_AndFifteenNoWiderThanTheMost()
	{
		var staging = new Vector3(0f, 0f, 0f);
		var attack = new Vector3(0f, 0f, -60f);

		Assert.Equal(5f, Flat(Formation.StagingPost(staging, attack, 0, 2, 5f, 10f),
			Formation.StagingPost(staging, attack, 1, 2, 5f, 10f)), 3);
		AssertClose(staging, Formation.StagingPost(staging, attack, 0, 1, 5f, 10f));

		// Fifteen 5 m apart would stand on a ring of 11.9 m: no wider than 10 m, inside the
		// commander's 12 m with a unit's arrival to spare.
		for (int rank = 0; rank < 15; rank++)
		{
			Assert.Equal(10f, Flat(Formation.StagingPost(staging, attack, rank, 15, 5f, 10f), staging), 3);
		}
	}

	private static void AssertClose(Vector3 expected, Vector3 actual)
	{
		Assert.True(Flat(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");
		Assert.Equal(expected.Y, actual.Y, 4);
	}

	/// <summary>Whether two flat segments cross.</summary>
	private static bool Cross(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
	{
		static float Side(Vector3 p, Vector3 q, Vector3 r) => ((q.X - p.X) * (r.Z - p.Z)) - ((q.Z - p.Z) * (r.X - p.X));
		float d1 = Side(c, d, a);
		float d2 = Side(c, d, b);
		float d3 = Side(a, b, c);
		float d4 = Side(a, b, d);
		return ((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f));
	}
}
