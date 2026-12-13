using System;
using System.Collections.Generic;
using System.Linq;
using Gdpyr.MapTool;
using Gdpyr.Sim.Level;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The canyon generator (docs/LARGE_MAPS.md §4): a map made only through the editor's own
/// commands — brush strokes, ramps and placements on a <see cref="MapEditSession"/> — so
/// whatever it makes, an author at the editor could have made. Each seed tried plays; the
/// same seed is the same file; its cover is scattered over the floor and the plateau and
/// keeps the cliffs it stands under.
/// </summary>
public class CanyonGeneratorTests
{
	private static readonly Dictionary<int, CanyonGenerator.Result> Made = new();

	private static CanyonGenerator.Result Make(int seed)
	{
		lock (Made)
		{
			if (!Made.TryGetValue(seed, out CanyonGenerator.Result result))
			{
				result = CanyonGenerator.Generate(seed, "Canyon", 1_700_000_000, "test");
				Made[seed] = result;
			}

			return result;
		}
	}

	public static IEnumerable<object[]> Seeds() => new[] { 1, 2, 6, 9 }.Select(s => new object[] { s });

	[Theory]
	[MemberData(nameof(Seeds))]
	public void EverySeedTried_Plays_WithNoWarnings_AndReadsBackFromItsFileAsItWasWritten(int seed)
	{
		MapDocument document = Make(seed).Document;
		MapReport report = MapValidator.Validate(document);
		Assert.True(report.IsPlayable, string.Join("\n", report.Issues));
		Assert.Equal(0, report.Warnings);

		byte[] file = MapFile.Write(document);
		Assert.True(file.Length <= MapLimits.MaxFileBytes);
		Assert.True(MapFile.TryRead(file, out MapDocument read, out string error), error);
		Assert.Equal(file, MapFile.Write(read));
	}

	[Theory]
	[MemberData(nameof(Seeds))]
	public void ItIsACanyon_AFloor14MetresDown_UnderAPlateau_WithSideCanyonsAndAWayOut(int seed)
	{
		CanyonGenerator.Result result = Make(seed);
		HeightField field = result.Document.Terrain;
		CanyonGenerator.Network network = result.Network;

		// The floor is dug to its level along the main canyon, and the plateau stands about 8 m.
		int onFloor = network.Main.Count(p => field.Sample(p.X, p.Y) <= CanyonGenerator.FloorMeters + 1f);
		Assert.True(onFloor >= network.Main.Count * 3 / 4, $"{onFloor} of {network.Main.Count} points on the floor");
		float plateau = Median(field.Heights.Where(h => h > 0f).ToArray());
		Assert.InRange(plateau, CanyonGenerator.PlateauMeters - 2f, CanyonGenerator.PlateauMeters + 4f);

		// Walls steeper than anything walkable, side canyons, and ramps or side canyons up.
		Assert.True(HeightField.Degrees(field.SteepestFace()) > 60f);
		Assert.True(network.Sides.Count >= 2);
		Assert.True(result.Ramps >= 1);
		Assert.True(network.Buttes.Count >= 2);
	}

	[Theory]
	[MemberData(nameof(Seeds))]
	public void ItsCoverIsSporadic_OnTheFloorAndThePlateau_AllOfItKeepingTheGroundAboutIt(int seed)
	{
		CanyonGenerator.Result result = Make(seed);
		MapDocument document = result.Document;
		MapObject[] cover = document.Objects
			.Where(o => o.PrefabId is PrefabSpecs.CoverLowWall or PrefabSpecs.CoverBlock).ToArray();

		Assert.Equal(CanyonGenerator.MaxCover, cover.Length);
		Assert.Equal(result.Cover, cover.Length);
		Assert.All(cover, o => Assert.Equal(MapObject.LeastChangeFlag, o.Flags));
		Assert.All(document.Objects.Where(o => !cover.Contains(o)), o => Assert.Equal(0, o.Flags));

		// Some down in the canyon, some up on the plateau; no two pieces closer than their pads allow.
		int down = cover.Count(o => o.Position.Y < CanyonGenerator.FloorMeters + 3f);
		int up = cover.Count(o => o.Position.Y > 0f);
		Assert.True(down >= 20, $"{down} pieces on the floor");
		Assert.True(up >= 20, $"{up} pieces on the plateau");

		// Furnished, the map keeps at least two thirds of the faces over 40° it was carved with.
		Assert.True(result.SteepFacesFurnished * 3 >= result.SteepFacesCarved * 2,
			$"{result.SteepFacesFurnished} of {result.SteepFacesCarved} steep faces kept");
		Assert.Equal(result.SteepFacesFurnished, CanyonGenerator.SteepFaces(document.Terrain));
	}

	[Fact]
	public void TheSameSeed_IsTheSameFile_AndAnotherSeedIsAnotherMap()
	{
		byte[] once = MapFile.Write(Make(6).Document);
		byte[] again = MapFile.Write(CanyonGenerator.Generate(6, "Canyon", 1_700_000_000, "test").Document);
		Assert.Equal(once, again);

		HeightField a = Make(6).Document.Terrain;
		HeightField b = Make(1).Document.Terrain;
		Assert.NotEqual(a.Heights, b.Heights);
	}

	[Fact]
	public void TheTerrainAlone_CarvesOnAnyOddSize_AndStaysInsideTheHeightLimits()
	{
		CanyonGenerator.Result result = CanyonGenerator.Terrain(6, 321);
		HeightField field = result.Document.Terrain;
		Assert.Equal(321, field.Width);
		Assert.Equal(321, field.Depth);
		Assert.Empty(result.Document.Objects);
		Assert.All(field.Heights, h => Assert.InRange(h, MapLimits.MinHeightMeters, MapLimits.MaxHeightMeters));
		Assert.True(HeightField.Degrees(field.SteepestFace()) > 60f);
		Assert.True(result.Network.Sides.Count >= 2);
	}

	// ---- the large field (docs/LARGE_MAPS.md §8) -------------------------------------------------

	private static readonly Dictionary<int, CanyonGenerator.Result> MadeLarge = new();

	private static CanyonGenerator.Result MakeLarge(int seed)
	{
		lock (MadeLarge)
		{
			if (!MadeLarge.TryGetValue(seed, out CanyonGenerator.Result result))
			{
				result = CanyonGenerator.Generate(seed, "Canyon", 1_700_000_000, "test", MapLimits.LargeTerrainSamples);
				MadeLarge[seed] = result;
			}

			return result;
		}
	}

	public static IEnumerable<object[]> LargeSeeds() => new[] { 1, 6 }.Select(s => new object[] { s });

	[Theory]
	[MemberData(nameof(LargeSeeds))]
	public void OnTheLargeField_EverySeedTried_Plays_WithNoWarnings_AndReadsBack(int seed)
	{
		MapDocument document = MakeLarge(seed).Document;
		Assert.Equal(MapLimits.LargeTerrainSamples, document.Terrain.Width);
		MapReport report = MapValidator.Validate(document);
		Assert.True(report.IsPlayable, string.Join("\n", report.Issues));
		Assert.Equal(0, report.Warnings);

		byte[] file = MapFile.Write(document);
		Assert.True(file.Length <= MapFile.MaxMapBytes);
		Assert.True(MapFile.TryRead(file, out MapDocument read, out string error), error);
		Assert.Equal(file, MapFile.Write(read));
	}

	[Theory]
	[MemberData(nameof(LargeSeeds))]
	public void OnTheLargeField_ItIsTheSameCanyon_SpreadOverTheField_WithFiveNodesAndAllTheCover(int seed)
	{
		CanyonGenerator.Result result = MakeLarge(seed);
		MapDocument document = result.Document;
		HeightField field = document.Terrain;
		CanyonGenerator.Network network = result.Network;

		int onFloor = network.Main.Count(p => field.Sample(p.X, p.Y) <= CanyonGenerator.FloorMeters + 1f);
		Assert.True(onFloor >= network.Main.Count * 3 / 4, $"{onFloor} of {network.Main.Count} points on the floor");
		Assert.True(HeightField.Degrees(field.SteepestFace()) > 60f);
		Assert.True(network.Sides.Count >= 4, $"{network.Sides.Count} side canyons");
		Assert.True(result.Ramps >= 3, $"{result.Ramps} ramps");

		// The sites as far out for the field's size, and the base's pieces about theirs as on the standard field.
		Vector2 barracks = CanyonGenerator.BarracksSiteFor(MapLimits.LargeFieldHalfMeters);
		Vector2 home = CanyonGenerator.BaseSiteFor(MapLimits.LargeFieldHalfMeters);
		Assert.Equal(192f, barracks.X, 3);
		Assert.Equal(-192f, barracks.Y, 3);
		MapObject spawn = document.Objects.Single(o => o.PrefabId == PrefabSpecs.SpawnLine);
		Assert.Equal(home.X - 12f, spawn.Position.X, 1);
		Assert.Equal(home.Y + 2f, spawn.Position.Z, 1);

		// Five nodes, none nearer another than the basin's 50 m; every round's piece inside ±250 m
		// and some of them past the standard field's ±115 m.
		Vector2[] nodes = document.Objects.Where(o => o.PrefabId == PrefabSpecs.ResourceNode)
			.Select(o => new Vector2(o.Position.X, o.Position.Z)).ToArray();
		Assert.Equal(CanyonGenerator.LargeNodes, nodes.Length);
		for (int i = 0; i < nodes.Length; i++)
		{
			for (int j = i + 1; j < nodes.Length; j++)
			{
				Assert.True(nodes[i].DistanceTo(nodes[j]) >= 50f, $"nodes {i} and {j} are {nodes[i].DistanceTo(nodes[j]):0} m apart");
			}
		}

		MapObject[] pieces = document.Objects.Where(o => PrefabSpecs.Get(o.PrefabId).IsRoundPiece).ToArray();
		Assert.All(pieces, o => Assert.True(MathF.Abs(o.Position.X) <= MapLimits.LargePlayHalfMeters
			&& MathF.Abs(o.Position.Z) <= MapLimits.LargePlayHalfMeters));
		Assert.Contains(pieces, o => MathF.Max(MathF.Abs(o.Position.X), MathF.Abs(o.Position.Z)) > MapLimits.PlayHalfMeters);

		MapObject[] cover = document.Objects
			.Where(o => o.PrefabId is PrefabSpecs.CoverLowWall or PrefabSpecs.CoverBlock).ToArray();
		Assert.Equal(CanyonGenerator.LargeMaxCover, cover.Length);
		Assert.All(cover, o => Assert.Equal(MapObject.LeastChangeFlag, o.Flags));
		Assert.True(cover.Count(o => o.Position.Y < CanyonGenerator.FloorMeters + 3f) >= 20);
		Assert.True(cover.Count(o => o.Position.Y > 0f) >= 30);
		Assert.True(result.SteepFacesFurnished * 3 >= result.SteepFacesCarved * 2,
			$"{result.SteepFacesFurnished} of {result.SteepFacesCarved} steep faces kept");
	}

	[Fact]
	public void TheStandardCanyon_IsByteForByteWhatItWasBeforeTheLargeField()
	{
		// Seed 6 on 241 samples was the bundled canyon until the large field (docs/LARGE_MAPS.md §8):
		// parametrising the generator by the field's size left that output as it was.
		byte[] file = MapFile.Write(CanyonGenerator.Generate(6, "Canyon").Document);
		Assert.Equal("b735204202c106e80e573f49992e71f62721963a33c6224a29f8611c5b01dd7c", MapFile.HashHex(file));
	}

	[Fact]
	public void OnlyTheTwoSizesAMapMayBe_AreGenerated()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => CanyonGenerator.Generate(6, samples: 321));
	}

	private static float Median(float[] values)
	{
		Array.Sort(values);
		return values[values.Length / 2];
	}
}
