using System;
using System.Collections.Generic;
using Gdpyr.Sim.Level;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The least change that puts samples on one height (docs/LEVEL_EDITOR.md §6.3, §6.7): a bridge's
/// end landed. h' = clamp(h, level − D, level + D), D the least sum along the collider's edges of
/// the steeper of each edge and the grade over its length. Asserted as properties over seeded
/// terrains, against D worked out here again over every sample, and against §6.3's operator, which
/// keeps to the same limit and so may not move a sample less.
/// </summary>
public class TerrainLeastTests
{
	private static readonly double[] Skirts = { 20, 30, 35, 45 };

	[Fact]
	public void LandedOnALineOfAnchors_TheGroundMovesNoFurtherThanAnyGroundThatMeetsThemWithinTheEdgeLimit()
	{
		const int n = 49;
		var random = new Random(23);
		for (int trial = 0; trial < 40; trial++)
		{
			HeightField before = LevelGround.Noise(n, LevelGround.Uniform(random, 1f, 8f), seed: 300 + trial, LevelGround.Rough);
			before.Round(before.Bounds);
			double grade = LevelGround.Grade(Skirts[random.Next(Skirts.Length)]);
			List<(int X, int Z)> anchors = Line(random, n);
			(int ax, int az) = anchors[random.Next(anchors.Count)];
			float level = HeightField.ToMeters(HeightField.ToSample(before[ax, az] + LevelGround.Uniform(random, -2f, 2f)));

			HeightField field = before.Clone();
			SampleRect touched = TerrainConform.Least(field, anchors, level, (float)grade);
			Assert.Equal(LevelGround.Changed(before, field), touched);

			// 1. On the level at every anchor.
			foreach ((int x, int z) in anchors)
			{
				Assert.Equal(level, field[x, z]);
			}

			// 2. The operator itself, against D over every sample.
			double[] least = Distances(before, anchors, grade);
			for (int i = 0; i < field.Heights.Length; i++)
			{
				LevelGround.Near(Math.Clamp(before.Heights[i], level - least[i], level + least[i]), field.Heights[i], 1e-4);
			}

			// 3. No edge of the collider ends steeper than the steeper of what it was and the grade.
			double worst = LevelGround.WorstEdge(before, field, grade);
			LevelGround.True(worst <= 1e-4, $"trial {trial}: an edge ended {worst} over its limit");

			// 4. No sample moves further than §6.3's operator, with the same anchors, moves it: at this grade, or at a gentler one.
			foreach (double gentler in new[] { grade, grade * 0.5 })
			{
				HeightField pad = before.Clone();
				var targets = new List<ConformAnchor>();
				foreach ((int x, int z) in anchors)
				{
					targets.Add(new ConformAnchor(x, z, level));
				}

				Assert.Equal(ConformResult.Ok, TerrainConform.Apply(pad, targets.ToArray(), (float)gentler, out _));
				for (int i = 0; i < field.Heights.Length; i++)
				{
					double mine = Math.Abs((double)field.Heights[i] - before.Heights[i]);
					double theirs = Math.Abs((double)pad.Heights[i] - before.Heights[i]);
					LevelGround.True(mine <= theirs + 1e-4, $"trial {trial}: sample {i} moved {mine} m, §6.3's {theirs} m");
				}
			}

			// 5. Twice changes nothing; nor does rounding what it touched and doing it again.
			HeightField once = field.Clone();
			Assert.True(TerrainConform.Least(field, anchors, level, (float)grade).IsEmpty);
			Assert.Equal(once.Heights, field.Heights);
			field.Round(touched);
			short[] rounded = field.ToSamples();
			field.Round(TerrainConform.Least(field, anchors, level, (float)grade));
			Assert.Equal(rounded, field.ToSamples());
		}
	}

	[Fact]
	public void AnchorsAlreadyOnTheLevel_MoveNothing()
	{
		HeightField flat = LevelGround.Flat(33, 0.5f);
		Assert.True(TerrainConform.Least(flat, Line(new Random(5), 33), 0.5f, (float)LevelGround.Grade(30)).IsEmpty);
		Assert.All(flat.Heights, h => Assert.Equal(0.5f, h));

		HeightField rough = LevelGround.Noise(33, 6f, seed: 77, LevelGround.Rough);
		rough.Round(rough.Bounds);
		HeightField before = rough.Clone();
		Assert.True(TerrainConform.Least(rough, new[] { (16, 16) }, rough[16, 16], (float)LevelGround.Grade(30)).IsEmpty);
		Assert.Equal(before.Heights, rough.Heights);
	}

	[Fact]
	public void OnLevelGround_ALineRaisedTwoMetres_FallsAtTheGradeEitherSide_AndALineRaisedLessThanItMovesOnlyItself()
	{
		float grade = (float)LevelGround.Grade(30);
		var line = new List<(int X, int Z)>();
		for (int z = 10; z <= 22; z++)
		{
			line.Add((16, z));
		}

		HeightField field = LevelGround.Flat(33, 0f);
		SampleRect touched = TerrainConform.Least(field, line, 2f, grade);
		Assert.Equal(LevelGround.Changed(LevelGround.Flat(33, 0f), field), touched);
		Assert.Equal((13, 19), (touched.MinX, touched.MaxX));
		for (int dx = -5; dx <= 5; dx++)
		{
			LevelGround.Near(Math.Max(0d, 2d - (grade * Math.Abs(dx))), field[16 + dx, 16], 1e-5);
		}

		// Past the line's ends it falls at the grade too, over an edge or the cell's diagonal, whichever is the shorter way.
		LevelGround.Near(2d - grade, field[16, 23], 1e-5);
		LevelGround.Near(2d - (grade * Math.Sqrt(2d)), field[15, 23], 1e-5);

		HeightField low = LevelGround.Flat(33, 0f);
		Assert.Equal(new SampleRect(16, 10, 16, 22), TerrainConform.Least(low, line, 0.5f, grade));
	}

	[Fact]
	public void ABankSteeperThanTheSkirt_IsRaisedByTheLevelDownItsFace_NotGradedBack_AndTheBedAndTheGroundBehindAreLeft()
	{
		// Level ground at 0 m, a bank at 45° down to a bed at −8 m for |x| ≤ 10: the river of BridgeRulesTests.
		const int n = 49;
		var field = new HeightField(n, n);
		for (int z = 0; z < n; z++)
		{
			for (int x = 0; x < n; x++)
			{
				field[x, z] = -Math.Clamp(18f - MathF.Abs(field.WorldX(x)), 0f, 8f);
			}
		}

		HeightField before = field.Clone();
		var end = new List<(int X, int Z)>();
		for (int z = 21; z <= 27; z++)
		{
			end.Add((6, z));
		}

		// An end a quarter metre over the bank's top, at x = −18 m. Down the face, the samples in line with the end are raised a
		// quarter metre to the bed, and so are those the collider's diagonals (x + 1, z − 1) reach from it, each of which would
		// otherwise be steeper than it was: column x from row 27 − x to row 27. No other sample moves.
		float grade = (float)LevelGround.Grade(30);
		SampleRect touched = TerrainConform.Least(field, end, 0.25f, grade);
		Assert.Equal(new SampleRect(6, 13, 14, 27), touched);
		int moved = 0;
		for (int z = 0; z < n; z++)
		{
			for (int x = 0; x < n; x++)
			{
				bool raised = x >= 6 && x <= 14 && z >= 27 - x && z <= 27;
				moved += raised ? 1 : 0;
				LevelGround.Near(raised ? before[x, z] + 0.25f : before[x, z], field[x, z], 1e-5);
			}
		}

		Assert.Equal(7 + 8 + 9 + 10 + 11 + 12 + 13 + 14 + 15, moved);
		Assert.True(LevelGround.WorstEdge(before, field, grade) <= 1e-4);

		// §6.3's operator, with the same anchors, grades the bank back to 30°: metres where this moves a quarter.
		HeightField graded = before.Clone();
		var anchors = new List<ConformAnchor>();
		foreach ((int x, int z) in end)
		{
			anchors.Add(new ConformAnchor(x, z, 0.25f));
		}

		Assert.Equal(ConformResult.Ok, TerrainConform.Apply(graded, anchors.ToArray(), grade, out _));
		Assert.True(graded[12, 24] - before[12, 24] > 2f, $"{graded[12, 24]}");
		LevelGround.Near(0.25, field[12, 24] - before[12, 24], 1e-5);
	}

	[Fact]
	public void AnchorsOffTheField_AreLeftOut_AndASkirtOfNoGradeIsNotOne()
	{
		HeightField field = LevelGround.Flat(17, 0f);
		Assert.True(TerrainConform.Least(field, new[] { (-1, 3), (17, 3), (3, 40) }, 4f, 0.5f).IsEmpty);
		Assert.Throws<ArgumentOutOfRangeException>(() => TerrainConform.Least(field, new[] { (3, 3) }, 4f, 0f));
	}

	// ---- shapes, and the definition written out again ------------------------------------------

	/// <summary>The samples nearest a line across the field, somewhere in its middle, every half metre along it.</summary>
	private static List<(int X, int Z)> Line(Random random, int n)
	{
		double x0 = LevelGround.Uniform(random, 8f, n - 9f);
		double z0 = LevelGround.Uniform(random, 8f, n - 9f);
		double angle = LevelGround.Uniform(random, 0f, MathF.PI);
		double length = LevelGround.Uniform(random, 2f, 10f);
		var seen = new HashSet<(int, int)>();
		var line = new List<(int X, int Z)>();
		for (double s = 0d; s <= length; s += 0.5)
		{
			var at = ((int)Math.Round(x0 + (s * Math.Cos(angle))), (int)Math.Round(z0 + (s * Math.Sin(angle))));
			if (seen.Add(at))
			{
				line.Add(at);
			}
		}

		return line;
	}

	/// <summary>D at every sample: the least sum, over the collider's edges from an anchor, of each edge's steepness or the grade over its length.</summary>
	private static double[] Distances(HeightField field, List<(int X, int Z)> anchors, double grade)
	{
		int width = field.Width;
		var least = new double[field.Heights.Length];
		Array.Fill(least, double.PositiveInfinity);
		var queue = new PriorityQueue<int, double>();
		foreach ((int x, int z) in anchors)
		{
			least[(z * width) + x] = 0d;
			queue.Enqueue((z * width) + x, 0d);
		}

		(int Dx, int Dz, double Run)[] edges =
		{
			(1, 0, 1d), (-1, 0, 1d), (0, 1, 1d), (0, -1, 1d), (-1, 1, Math.Sqrt(2d)), (1, -1, Math.Sqrt(2d)),
		};
		while (queue.TryDequeue(out int i, out double d))
		{
			if (d > least[i])
			{
				continue;
			}

			int x = i % width;
			int z = i / width;
			foreach ((int dx, int dz, double run) in edges)
			{
				int nx = x + dx;
				int nz = z + dz;
				if (nx < 0 || nz < 0 || nx >= width || nz >= field.Depth)
				{
					continue;
				}

				int j = (nz * width) + nx;
				double through = d + Math.Max(Math.Abs((double)field.Heights[j] - field.Heights[i]), grade * run);
				if (through < least[j])
				{
					least[j] = through;
					queue.Enqueue(j, through);
				}
			}
		}

		return least;
	}
}
