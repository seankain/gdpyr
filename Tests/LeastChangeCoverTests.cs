using System;
using Gdpyr.Sim.Level;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Cover whose pad meets the ground about it by the least change (docs/LARGE_MAPS.md §5;
/// LEVEL_EDITOR.md §6.3): <see cref="MapObject.LeastChangeFlag"/>. Without it, a pad lays
/// everything steeper than 30° about it back to 30°, as far as max |h − level| / tan 30°; with
/// it, a low wall at the foot of a cliff leaves the cliff. The flag is cover's only, is kept
/// through a turn and a file, and a map without it is what it was.
/// </summary>
public class LeastChangeCoverTests
{
	private const float CliffMeters = 20f;

	/// <summary>Level at 0 m west of x = 6, then a 60° face up to 20 m, rounded to steps.</summary>
	private static MapDocument Cliff()
	{
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		float grade = HeightField.Grade(60f);
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				float h = Math.Clamp((field.WorldX(x) - 6f) * grade, 0f, CliffMeters);
				field[x, z] = HeightField.ToMeters(HeightField.ToSample(h));
			}
		}

		return document;
	}

	private static PlacementCheck Place(MapDocument document, ushort prefab, float x, float z, byte flags, float yaw = 0f)
	{
		PlacementCheck check = PrefabPlacement.Check(document,
			new PlacementRequest(prefab, x, z, yaw, 0f, null, flags));
		if (check.IsOk)
		{
			check.Edit.Apply(document);
		}

		return check;
	}

	private static int Steep(HeightField field) =>
		Gdpyr.MapTool.CanyonGenerator.SteepFaces(field);

	[Fact]
	public void ALowWallAtACliffsFoot_WithTheFlag_LeavesTheCliff_WithoutIt_LaysItBackTo30Degrees()
	{
		// The wall's footprint ends 2.4 m from the foot; its pad, 0.9 m: the face is inside a skirt's reach.
		MapDocument least = Cliff();
		MapDocument skirt = Cliff();
		int before = Steep(least.Terrain);
		Assert.True(before > 0);

		Assert.True(Place(least, PrefabSpecs.CoverLowWall, 3f, 0f, MapObject.LeastChangeFlag, MathF.PI * 0.5f).IsOk);
		Assert.True(Place(skirt, PrefabSpecs.CoverLowWall, 3f, 0f, 0, MathF.PI * 0.5f).IsOk);

		// The skirt cut the face back over its reach: 20 m over tan 30°, 34.6 m along it.
		int afterSkirt = Steep(skirt.Terrain);
		int afterLeast = Steep(least.Terrain);
		Assert.True(before - afterSkirt > 400, $"{before} faces over 40° before, {afterSkirt} after the skirt");

		// The least change moved no sample of the face's top, and took fewer than 2 % of the steep faces.
		Assert.True(before - afterLeast < before / 50, $"{before} faces over 40° before, {afterLeast} after the least change");
		HeightField field = least.Terrain;
		for (int z = 100; z <= 140; z++)
		{
			Assert.Equal(CliffMeters, field[(int)(20f - field.OriginX), z]);
			Assert.Equal(CliffMeters, field[(int)(30f - field.OriginX), z]);
		}

		// Both stand on their pads: level at 0, and the validator finds nothing wrong with either.
		Assert.True(least.Objects[0].LeastChange);
		Assert.False(skirt.Objects[0].LeastChange);
		Assert.DoesNotContain(MapValidator.Validate(least).Issues, i => i.Code == MapIssueCode.OffItsPad);
		Assert.DoesNotContain(MapValidator.Validate(skirt).Issues, i => i.Code == MapIssueCode.OffItsPad);
	}

	[Fact]
	public void TheLeastChange_NeverMovesASampleFurtherThanTheSkirt_OnSeededGround()
	{
		// The skirted pad is ground that meets the anchors within the edge limit, so the least form moves no sample further.
		var random = new Random(41);
		int compared = 0;
		for (int trial = 0; trial < 60; trial++)
		{
			MapDocument document = LevelMaps.Generate(1 + (trial % 4));
			float x = (float)((random.NextDouble() * 200d) - 100d);
			float z = (float)((random.NextDouble() * 200d) - 100d);
			float yaw = (float)(random.NextDouble() * Math.Tau);
			ushort prefab = (trial & 1) == 0 ? PrefabSpecs.CoverLowWall : PrefabSpecs.CoverBlock;
			PlacementCheck withSkirt = PrefabPlacement.Check(document, new PlacementRequest(prefab, x, z, yaw));
			PlacementCheck withLeast = PrefabPlacement.Check(document,
				new PlacementRequest(prefab, x, z, yaw, 0f, null, MapObject.LeastChangeFlag));
			if (!withSkirt.IsOk || !withLeast.IsOk)
			{
				continue;
			}

			compared++;
			Assert.Equal(withSkirt.Level, withLeast.Level);
			MapDocument skirt = document.Clone();
			MapDocument least = document.Clone();
			withSkirt.Edit.Apply(skirt);
			withLeast.Edit.Apply(least);
			float[] was = document.Terrain.Heights;
			for (int i = 0; i < was.Length; i++)
			{
				float movedLeast = MathF.Abs(least.Terrain.Heights[i] - was[i]);
				float movedSkirt = MathF.Abs(skirt.Terrain.Heights[i] - was[i]);
				Assert.True(movedLeast <= movedSkirt + MapLimits.HeightStepMeters,
					$"trial {trial}, sample {i}: the least change moved it {movedLeast} m, the skirt {movedSkirt} m");
			}
		}

		Assert.True(compared >= 20, $"{compared} placements compared");
	}

	[Fact]
	public void AStrokeBesideIt_KeepsItsPadByTheLeastChange_SoTheCliffStillStands()
	{
		MapDocument document = Cliff();
		Assert.True(Place(document, PrefabSpecs.CoverBlock, 2f, 0f, MapObject.LeastChangeFlag).IsOk);
		HeightField before = document.Terrain.Clone();

		// A hill raised over the west edge of the block's pad: the pads it touches are levelled again (§6.5).
		var session = new MapEditSession(document);
		BrushSettings hill = TerrainBrush.Presets[1].Settings;
		hill.RadiusMeters = 6f;
		session.Brush = hill;
		Assert.True(session.BeginStroke(-4f, 0f, lower: false));
		session.StrokeTo(-4f, 0f, 0.25f);
		session.StrokeTo(-4f, 0f, 0.25f);
		Assert.True(session.EndStroke().Step);

		// The pad is level again, and the cliff 4 m east of it was not touched: a skirt would have cut it back 34.6 m.
		Assert.DoesNotContain(MapValidator.Validate(document).Issues, i => i.Code == MapIssueCode.OffItsPad);
		HeightField after = document.Terrain;
		Assert.NotEqual(before.Heights, after.Heights);
		for (int z = 0; z < after.Depth; z++)
		{
			for (int x = (int)(6f - after.OriginX); x < after.Width; x++)
			{
				Assert.Equal(before[x, z], after[x, z]);
			}
		}
	}

	[Fact]
	public void TheFlag_IsCoversOnly_TheToolDropsItElsewhere_AndTheValidatorRefusesItElsewhere()
	{
		MapDocument document = LevelMaps.Empty();
		PlacementCheck pillbox = Place(document, PrefabSpecs.StructurePillbox, 0f, 0f, MapObject.LeastChangeFlag);
		Assert.True(pillbox.IsOk);
		Assert.Equal(0, pillbox.Object.Flags);
		PlacementCheck block = Place(document, PrefabSpecs.CoverBlock, 50f, 0f, MapObject.LeastChangeFlag);
		Assert.True(block.IsOk);
		Assert.Equal(MapObject.LeastChangeFlag, block.Object.Flags);

		// What a hand-made file can say: the flag on a node, and a bit nobody defines.
		MapDocument written = LevelMaps.Generate(1);
		int node = written.Objects.FindIndex(o => o.PrefabId == PrefabSpecs.ResourceNode);
		int cover = written.Objects.FindIndex(o => o.PrefabId == PrefabSpecs.CoverLowWall);
		MapObject n = written.Objects[node];
		MapObject c = written.Objects[cover];
		written.Objects[node] = new MapObject(n.PrefabId, n.X, n.Y, n.Z, n.Yaw, MapObject.LeastChangeFlag, n.Parameters);
		written.Objects[cover] = new MapObject(c.PrefabId, c.X, c.Y, c.Z, c.Yaw, 0x02, c.Parameters);
		MapReport report = MapValidator.Validate(written);
		Assert.Contains(report.Issues, i => i.Code == MapIssueCode.NumberOutOfRange && i.Object == node
			&& i.Message.Contains("only cover"));
		Assert.Contains(report.Issues, i => i.Code == MapIssueCode.NumberOutOfRange && i.Object == cover
			&& i.Message.Contains("does not define"));

		// On cover it is no issue at all: the report is the one the map had without it.
		MapReport plain = MapValidator.Validate(LevelMaps.Generate(1));
		written.Objects[node] = n;
		written.Objects[cover] = new MapObject(c.PrefabId, c.X, c.Y, c.Z, c.Yaw, MapObject.LeastChangeFlag, c.Parameters);
		MapReport flagged = MapValidator.Validate(written);
		Assert.Equal(plain.Errors, flagged.Errors);
		Assert.Equal(plain.Warnings, flagged.Warnings);
	}

	[Fact]
	public void TheFlag_IsKeptThroughATurn_AndThroughTheFile()
	{
		MapDocument document = Cliff();
		var session = new MapEditSession(document);
		Assert.True(session.Place(new PlacementRequest(PrefabSpecs.CoverLowWall, -20f, 10f, 0f, 0f, null,
			MapObject.LeastChangeFlag), out _).IsOk);

		PlacementRequest turn = MapEditSession.RequestFor(document.Objects[0]);
		Assert.Equal(MapObject.LeastChangeFlag, turn.Flags);
		turn.Yaw += MathF.PI / 12f;
		Assert.True(session.Replace(0, turn, out _).IsOk);
		Assert.True(document.Objects[0].LeastChange);

		Assert.True(MapFile.TryRead(MapFile.Write(document), out MapDocument read, out string error), error);
		Assert.True(read.Objects[0].LeastChange);
		Assert.Equal(document.Objects[0], read.Objects[0]);
	}

	[Fact]
	public void AMapWithoutTheFlag_IsPlacedAsItWas_TheHillsAreStillTheGeneratorsSeedThree()
	{
		// The generator places its cover without the flag; BundledMapTests holds its seed 3 to the bundled file.
		MapDocument hills = LevelMaps.Generate(3);
		Assert.All(hills.Objects, o => Assert.Equal(0, o.Flags));
	}
}
