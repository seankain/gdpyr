using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Level;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The large map (docs/LARGE_MAPS.md §8): 513 samples a side, walls at ±256 m and a round's
/// pieces inside ±250 m. Read, written, validated, placed on and drawn on with roads as a
/// standard map is, with its own numbers; every other size keeps the standard map's.
/// </summary>
public class LargeMapTests
{
	private static MapDocument Large(float height = 0f)
	{
		var document = new MapDocument(new HeightField(MapLimits.LargeTerrainSamples, MapLimits.LargeTerrainSamples))
		{
			Id = new Guid("fedcba9876543210fedcba9876543210"),
			Name = "large",
			PrefabCatalogCount = PrefabSpecs.Count,
		};
		Array.Fill(document.Terrain.Heights, height);
		return document;
	}

	private static PlacementCheck Place(MapDocument document, ushort prefab, float x, float z)
	{
		PlacementCheck check = PrefabPlacement.Check(document, new PlacementRequest(prefab, x, z, 0f));
		if (check.IsOk)
		{
			check.Edit.Apply(document);
		}

		return check;
	}

	[Fact]
	public void TheTwoSizes_AndTheSquaresTheyHold()
	{
		Assert.True(MapLimits.IsTerrainSize(241));
		Assert.True(MapLimits.IsTerrainSize(513));
		foreach (int other in new[] { 0, 81, 240, 257, 501, 512, 1025, 2049 })
		{
			Assert.False(MapLimits.IsTerrainSize(other));
		}

		Assert.Equal(120f, MapLimits.FieldHalf(241));
		Assert.Equal(115f, MapLimits.PlayHalf(241));
		Assert.Equal(256f, MapLimits.FieldHalf(513));
		Assert.Equal(250f, MapLimits.PlayHalf(513));

		// Any other size, which no file or validator takes, keeps the standard numbers, as before there were two.
		Assert.Equal(120f, MapLimits.FieldHalf(81));
		Assert.Equal(115f, MapLimits.PlayHalf(81));

		// 512 m between the walls at 1 m a sample: 32 of the collider's 16-cell shapes a side, where
		// 500 m (501 samples) is not a whole number of them.
		Assert.Equal(2f * MapLimits.LargeFieldHalfMeters,
			(MapLimits.LargeTerrainSamples - 1) * MapLimits.TerrainSpacingMillimeters / 1000f);
		Assert.Equal(0, (MapLimits.LargeTerrainSamples - 1) % 16);
		Assert.NotEqual(0, 500 % 16);

		// 500 m × 500 m to play in, all of it inside what a position can be on the wire.
		Assert.Equal(500f, 2f * MapLimits.LargePlayHalfMeters);
		Assert.True(MapLimits.LargeFieldHalfMeters < SimConfig.MaxPositionMeters);
		Assert.Equal(MapLimits.LargePlayHalfMeters, PlayField.MaxHalfMeters);
		Assert.Equal(MapLimits.MaxTerrainSamples, MapLimits.LargeTerrainSamples);
	}

	[Fact]
	public void ALargeMap_IsWrittenAndReadBack_SampleForSample()
	{
		MapDocument document = Large();
		HeightField field = document.Terrain;
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				field[x, z] = HeightField.ToMeters(HeightField.ToSample(10f * MathF.Sin(x * 0.05f) * MathF.Cos(z * 0.031f)));
			}
		}

		byte[] file = MapFile.Write(document);
		Assert.True(MapFile.TryRead(file, out MapDocument read, out string error), error);
		Assert.Equal(MapLimits.LargeTerrainSamples, read.Terrain.Width);
		Assert.Equal(MapLimits.LargeTerrainSamples, read.Terrain.Depth);
		Assert.Equal(field.Heights, read.Terrain.Heights);
		Assert.Equal(file, MapFile.Write(read));
	}

	[Fact]
	public void GroundThatDoesNotShrink_StaysUnderTheBoundOnTerr_AndIsRead()
	{
		// Every sample a random height in LE-D4: the predictor's residuals hardly deflate at all.
		MapDocument document = Large();
		var random = new Random(1);
		for (int i = 0; i < document.Terrain.Heights.Length; i++)
		{
			document.Terrain.Heights[i] = HeightField.ToMeters((short)random.Next(MapLimits.MinHeightSample, MapLimits.MaxHeightSample + 1));
		}

		byte[] file = MapFile.Write(document);
		int terrain = LevelMaps.Chunks(file)[1].Payload.Length;
		Assert.True(terrain > MapFile.MaxRawHeightBytes * 0.95, $"TERR is {terrain} B");
		Assert.True(terrain <= MapFile.MaxTerrainBytes, $"TERR is {terrain} B, over {MapFile.MaxTerrainBytes}");
		Assert.True(file.Length <= MapFile.MaxMapBytes && file.Length <= MapLimits.MaxFileBytes, $"{file.Length} B");
		Assert.True(MapFile.TryRead(file, out MapDocument read, out string error), error);
		Assert.Equal(document.Terrain.Heights, read.Terrain.Heights);
	}

	[Fact]
	public void TheValidator_TakesTheLargeTerrain_ButNoOtherSize()
	{
		Assert.DoesNotContain(MapValidator.Validate(Large()).Issues, issue => issue.Message.Contains("the terrain is"));

		MapReport report = MapValidator.Validate(new MapDocument(new HeightField(257, 257)));
		Assert.Contains(report.Issues, issue => issue.Code == MapIssueCode.NumberOutOfRange
			&& issue.Message.Contains("the terrain is 257 × 257 samples, not 241 × 241 or 513 × 513"));
	}

	[Fact]
	public void OnALargeMap_ABoxStaysInside256m_ARoundPieceInside250m_ANodesDiscOnTheField()
	{
		MapDocument document = Large();
		Assert.True(Place(document, PrefabSpecs.CoverBlock, 254.4f, 0f).IsOk);
		Assert.Equal(PrefabPlacementResult.OutOfBounds, Place(document, PrefabSpecs.CoverBlock, 254.6f, 0f).Result);

		Assert.True(Place(document, PrefabSpecs.AmmoCan, -249.9f, 0f).IsOk);
		Assert.Equal(PrefabPlacementResult.OutOfBounds, Place(document, PrefabSpecs.AmmoCan, -250.1f, 0f).Result);
		Assert.Equal(PrefabPlacementResult.OutOfBounds, Place(document, PrefabSpecs.StrategistAnchor, 0f, 250.5f).Result);

		Assert.True(Place(document, PrefabSpecs.ResourceNode, 0f, 245.9f).IsOk);
		Assert.Equal(PrefabPlacementResult.OutOfBounds, Place(document, PrefabSpecs.ResourceNode, 0f, -246.1f).Result);

		// What the prefab tool took, the validator does not call off the map.
		Assert.False(MapValidator.Validate(document).Has(MapIssueCode.OutOfBounds));

		// The same can at 200 m is off a standard map, as it always was.
		MapDocument standard = LevelMaps.Empty();
		Assert.Equal(PrefabPlacementResult.OutOfBounds, Place(standard, PrefabSpecs.AmmoCan, 200f, 0f).Result);
	}

	[Fact]
	public void ARoad_IsOnTheFieldOfItsOwnMap()
	{
		Vector2[] points = { new(0f, 0f), new(200f, 0f) };
		Assert.Equal(RoadResult.Malformed, RoadPath.Of(points, 6f, 0.10f).Shape);
		Assert.Equal(RoadResult.Ok, RoadPath.Of(points, 6f, 0.10f, MapLimits.LargeFieldHalfMeters).Shape);
		Assert.Equal(RoadResult.Malformed,
			RoadPath.Of(new Vector2[] { new(0f, 0f), new(256.1f, 0f) }, 6f, 0.10f, MapLimits.LargeFieldHalfMeters).Shape);

		// The editor's check and the validator, on a large map's document.
		MapDocument document = Large(2f);
		MapRoad road = RoadPath.Record(points, 6f, 0.10f);
		Assert.Equal(RoadResult.Ok, RoadPath.Check(document, road).Result);
		document.Roads.Add(road);
		Assert.DoesNotContain(MapValidator.Validate(document).Issues, issue => issue.Message.Contains("off the field"));

		var past = new MapRoad(MapRoad.StyleDirt, 60, 100, new[] { new RoadPoint(0, 0), new RoadPoint(25_700, 0) });
		Assert.Equal(RoadResult.Malformed, RoadPath.Check(document, past).Result);
		document.Roads.Add(past);
		Assert.Contains(MapValidator.Validate(document).Issues, issue => issue.Code == MapIssueCode.NumberOutOfRange
			&& issue.Message == "road 1 has a point off the field");
	}
}

/// <summary>
/// <see cref="PlayField"/> is one value for the process, so the test that changes it runs alone,
/// after the parallel tests, as <see cref="AllocationCollection"/>'s do.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PlayFieldCollection
{
	public const string Name = "play field";
}

[Collection(PlayFieldCollection.Name)]
public class PlayFieldTests
{
	[Fact]
	public void ALargeMapsSquare_HoldsExitSlotsVehiclesAndDrones_AndTheDefaultComesBack()
	{
		Assert.Equal(Cargo.FieldHalfExtentMeters, PlayField.HalfMeters);
		var far = new Vector3(200f, 0f, -200f);
		Assert.False(Cargo.InField(far));
		Assert.True(DroneSim.OutOfBounds(far + new Vector3(0f, 10f, 0f), PlayField.HalfMeters));
		try
		{
			PlayField.Use(MapLimits.LargePlayHalfMeters);
			Assert.True(Cargo.InField(far));
			Assert.False(Cargo.InField(new Vector3(250.1f, 0f, 0f)));
			Assert.Equal(250f, CrewField.HalfExtentMeters);
			Assert.Equal(new Vector3(250f, 0f, -250f), CrewField.Clamp(new Vector3(300f, 0f, -300f)));

			// At the edge and driving out: stopped there. Driving back in: let go.
			Assert.Equal(0f, CrewField.Limit(new Vector3(250f, 0f, 0f), new Vector3(10f, 0f, 0f), 0.1f).X);
			Assert.Equal(-10f, CrewField.Limit(new Vector3(250f, 0f, 0f), new Vector3(-10f, 0f, 0f), 0.1f).X);
			Assert.False(DroneSim.OutOfBounds(far + new Vector3(0f, 10f, 0f), PlayField.HalfMeters));
		}
		finally
		{
			PlayField.Reset();
		}

		Assert.Equal(Cargo.FieldHalfExtentMeters, PlayField.HalfMeters);
		Assert.Equal(new Vector3(115f, 0f, -115f), CrewField.Clamp(new Vector3(300f, 0f, -300f)));
		Assert.Throws<ArgumentOutOfRangeException>(() => PlayField.Use(100f));
		Assert.Throws<ArgumentOutOfRangeException>(() => PlayField.Use(250.5f));
		Assert.Throws<ArgumentOutOfRangeException>(() => PlayField.Use(float.NaN));
		Assert.Equal(Cargo.FieldHalfExtentMeters, PlayField.HalfMeters);
	}
}
