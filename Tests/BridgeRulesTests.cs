using System;
using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Gdpyr.Sim.Level;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Bridges (docs/LEVEL_EDITOR.md §6.7, LE6): a section put on a free connector takes the pose
/// that puts one of its own on it, the same point and the opposite heading, by either end; one
/// with no connector near floats where it is put; supports stand a pier under every end not
/// joined to a section with one there, from the deck's underside to half a metre under the
/// lowest ground beneath it; an end near the ground is landed; a road's end is a connector like
/// any other, and a road joined to a section is pinned to its deck.
/// </summary>
public sealed class BridgeRulesTests
{
	/// <summary>Level ground at 0 m and a river across x = 0: its bed at −8 m for |x| ≤ 10, its banks at 45° to |x| = 18.</summary>
	private static MapDocument River()
	{
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				field[x, z] = -Math.Clamp(18f - MathF.Abs(field.WorldX(x)), 0f, 8f);
			}
		}

		field.Round(field.Bounds);
		return document;
	}

	private const float East = MathF.PI / 2f;

	private static PlacementRequest Span(float x, float z, float yaw, float height, bool supports) =>
		BridgeRules.Float(PrefabSpecs.BridgeSpan, x, z, yaw, height, supports);

	private static void Near(Vector3 expected, Vector3 actual, float within = 0.01f) =>
		Assert.True((expected - actual).Length() <= within, $"{actual} is not within {within} m of {expected}");

	// ---- connectors -----------------------------------------------------------------------------------

	[Fact]
	public void ASection_HasAConnectorAtEachEnd_AtTheDecksTop_HeadingOut()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeRamp, new Vector3(10f, 2f, -5f), East));
		List<Connector> connectors = BridgeRules.Connectors(document);
		Assert.Equal(2, connectors.Count);
		Near(new Vector3(4f, 2f, -5f), connectors[0].Point);
		Near(new Vector3(16f, 3.5f, -5f), connectors[1].Point);
		Assert.Equal(-1f, connectors[0].Direction.X, 3);
		Assert.Equal(1f, connectors[1].Direction.X, 3);
		Assert.Equal(2, BridgeRules.Free(document).Count);
	}

	[Theory]
	[InlineData(PrefabSpecs.BridgeSpan, 0, 0f)]
	[InlineData(PrefabSpecs.BridgeSpan, 1, 0f)]
	[InlineData(PrefabSpecs.BridgeRamp, 0, 1.5f)]
	[InlineData(PrefabSpecs.BridgeRamp, 1, -1.5f)]
	public void ASectionPutOnAConnector_SharesItsPoint_HeadsTheOtherWay_AndRisesAsItsEndSays(ushort id, int which,
		float rise)
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 3f, 0f), 0.4f));
		Connector target = BridgeRules.Connectors(document)[1];
		PlacementRequest request = BridgeRules.Attach(id, which, target, false);
		MapObject placed = MapObject.At(id, new Vector3(request.X, request.Height, request.Z), request.Yaw);
		Vector3 joined = BridgeRules.EndPoint(placed, which);
		Vector3 far = BridgeRules.EndPoint(placed, 1 - which);
		Near(target.Point, joined);
		Assert.Equal(rise, far.Y - joined.Y, 2);

		// Its connector at the joint heads back into the section it joins: the two are one joint, and neither is free.
		document.Objects.Add(placed);
		List<Connector> all = BridgeRules.Connectors(document);
		Connector mine = all.Single(c => c.Object == 1 && c.End == which);
		Assert.Equal(-target.Direction.X, mine.Direction.X, 3);
		Assert.Equal(-target.Direction.Y, mine.Direction.Y, 3);
		Assert.True(BridgeRules.IsJoined(mine, all));
		Assert.Equal(2, BridgeRules.Free(document).Count);
		Assert.DoesNotContain(MapValidator.Validate(document).Issues,
			i => i.Code == MapIssueCode.OpenBridgeEnd && (i.Where - joined).Length() < 0.5f);
	}

	[Fact]
	public void TwoSectionsEndsAtOnePointInPlan_ButAMetreApartInHeight_AreNotJoined()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 3f, 0f), East));
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(12f, 4f, 0f), East));
		Assert.Equal(4, BridgeRules.Free(document).Count);
		document.Objects[1] = MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(12f, 3.05f, 0f), East);
		Assert.Equal(2, BridgeRules.Free(document).Count);
	}

	[Fact]
	public void ASectionsJoinedEnd_IsNotLanded_ThoughItIsNearTheGround()
	{
		// A span a quarter metre over level ground lands both its ends; one put on its free end lands only its own other end.
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		SectionCheck first = session.PlaceSection(Span(0f, 0f, East, 0.25f, false), -1, out _);
		Assert.Equal(2, first.Landed);
		Connector end = BridgeRules.Free(document).Single(c => c.End == 1);
		SectionCheck second = session.PlaceSection(BridgeRules.Attach(PrefabSpecs.BridgeSpan, 0, end, false), -1, out _, end);
		Assert.True(second.IsOk);
		Assert.Equal(1, second.Landed);
	}

	[Fact]
	public void ARampPutOnLevelGround_MovesNoGround_ItsLowEndFlush_AndItsHighEndLeftToBeJoined()
	{
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		short[] before = document.Terrain.ToSamples();
		SectionCheck ramp = session.PlaceSection(BridgeRules.Float(PrefabSpecs.BridgeRamp, 0f, 0f, East, 0f, true), -1, out _);
		Assert.True(ramp.IsOk, ramp.Result.ToString());
		Assert.Equal(1, ramp.Landed);
		Assert.Equal(0f, ramp.MovedMeters);
		Assert.True(ramp.Placement.Edit.Rect.IsEmpty);
		Assert.Equal(before, document.Terrain.ToSamples());

		// Its high end, 1.5 m up, is no mound: it is open until a section is put on it, and that one moves no ground either.
		Assert.True(MapValidator.Validate(document).TryGet(MapIssueCode.OpenBridgeEnd, out MapIssue open));
		Near(new Vector3(6f, 1.5f, 0f), open.Where);
		Connector high = BridgeRules.Free(document).Single(c => c.End == 1);
		SectionCheck span = session.PlaceSection(BridgeRules.Attach(PrefabSpecs.BridgeSpan, 0, high, true), -1, out _, high);
		Assert.True(span.IsOk, span.Result.ToString());
		Assert.Equal(0, span.Landed);
		Assert.Equal(before, document.Terrain.ToSamples());
	}

	[Fact]
	public void AFloatingSectionAtTheGroundUnderItsMinusZEnd_SitsOnASlopeItsOwnGrade_WithNoGroundMoved()
	{
		// Ground rising 1 in 8 to the east, a ramp's own grade.
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				field[x, z] = 0.125f * field.WorldX(x);
			}
		}

		field.Round(field.Bounds);
		float height = BridgeRules.GroundUnderEnd(field, PrefabSpecs.BridgeRamp, 20f, 5f, East);
		Assert.Equal(1.75f, height, 4);
		SectionCheck ramp = BridgeRules.Check(document, BridgeRules.Float(PrefabSpecs.BridgeRamp, 20f, 5f, East, height, false));
		Assert.True(ramp.IsOk, ramp.Result.ToString());
		Assert.Equal(2, ramp.Landed);
		Assert.Equal(0f, ramp.MovedMeters);
		Assert.True(ramp.Placement.Edit.Rect.IsEmpty);

		// At the ground under its middle instead, both its ends are three quarters of a metre up: neither is landed.
		SectionCheck middle = BridgeRules.Check(document, BridgeRules.Float(PrefabSpecs.BridgeRamp, 20f, 5f, East, field.Sample(20f, 5f), false));
		Assert.Equal(0, middle.Landed);
	}

	[Fact]
	public void ACursorWithin3MetresOfAFreeConnector_SnapsToIt_AndOneFurtherFloats()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 3f, 0f), East));
		PlacementRequest snapped = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, 8.5f, 1.5f, 1f, 9f, false, -1,
			out Connector? target);
		Assert.NotNull(target);
		Assert.Equal(12f, snapped.X, 2);
		Assert.Equal(0f, snapped.Z, 2);
		Assert.Equal(3f, snapped.Height, 2);
		Assert.Equal(East, snapped.Yaw, 3);

		PlacementRequest floating = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, 10f, 1.5f, 1f, 9f, false, -1,
			out target);
		Assert.Null(target);
		Assert.Equal(10f, floating.X);
		Assert.Equal(9f, floating.Height);
		Assert.Equal(1f, floating.Yaw);
	}

	/// <summary>The section a snap asks for, as it would be stored, and the rise from its end at the connector to its other end [m].</summary>
	private static float SnappedRise(MapDocument document, ushort id, bool endForEnd, in Connector ring, bool supports,
		out SectionCheck check)
	{
		PlacementRequest request = BridgeRules.Snap(document, id, endForEnd, ring.Point.X, ring.Point.Z, 0f, 0f, supports, -1,
			out Connector? target);
		Assert.NotNull(target);
		Near(ring.Point, target.Value.Point);
		check = BridgeRules.Check(document, request, -1, target);
		Assert.True(check.IsOk, check.Result.ToString());
		Near(ring.Point, BridgeRules.EndPoint(check.Placement.Object, BridgeRules.JoiningEnd(document, id, ring, endForEnd)));
		return BridgeRules.RiseFrom(check.Placement.Object, ring);
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(1, false)]
	[InlineData(0, true)]
	[InlineData(1, true)]
	public void ARampSnappedToEitherEndOfASpanAboveTheGround_GoesDownFromIt_AndEndForEndUp(int spanEnd, bool supports)
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(BridgeRules.Check(document, Span(0f, 0f, East, 3f, supports)).Placement.Object);
		Connector ring = BridgeRules.Free(document).Single(c => c.End == spanEnd);
		Assert.Equal(-1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, ring, supports, out SectionCheck down), 2);
		Assert.Equal(1, BridgeRules.JoiningEnd(document, PrefabSpecs.BridgeRamp, ring, false));
		Assert.Equal(0, down.Landed);
		Assert.Equal(1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, true, ring, supports, out _), 2);
		Assert.Equal(0, BridgeRules.JoiningEnd(document, PrefabSpecs.BridgeRamp, ring, true));

		// Both ends of the span take a ramp down: a bridge from the ground and back to it, its ends 1.5 m up, open.
		document.Objects.Add(down.Placement.Object);
		Connector other = BridgeRules.Free(document).Single(c => c.Object == 0);
		Assert.Equal(-1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, other, supports, out SectionCheck second), 2);
		document.Objects.Add(second.Placement.Object);
		List<Connector> free = BridgeRules.Free(document);
		Assert.Equal(2, free.Count);
		Assert.All(free, c => Assert.Equal(1.5f, c.Point.Y, 2));
		Assert.All(free, c => Assert.Equal(0, c.End));
	}

	[Fact]
	public void ARampSnappedToARamp_CarriesOnItsSlope_UpFromItsHighEnd_DownFromItsLowEnd()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeRamp, new Vector3(0f, 3f, 0f), East));
		Connector low = BridgeRules.Free(document).Single(c => c.End == 0);
		Connector high = BridgeRules.Free(document).Single(c => c.End == 1);
		Assert.Equal(-1.5f, BridgeRules.RiseTo(document, low), 3);
		Assert.Equal(1.5f, BridgeRules.RiseTo(document, high), 3);
		Assert.Equal(1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, high, false, out _), 2);
		Assert.Equal(-1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, low, false, out _), 2);
		Assert.Equal(-1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, true, high, false, out _), 2);
		Assert.Equal(1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, true, low, false, out _), 2);
	}

	[Fact]
	public void ARampSnappedToALevelEndOnTheGround_GoesUp_NotUnderIt()
	{
		// A span flush with level ground: a ramp down would end 1.5 m under it, past a landing's reach.
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 0f, 0f), East));
		Connector ring = BridgeRules.Free(document).Single(c => c.End == 1);
		Assert.Equal(0f, BridgeRules.RiseTo(document, ring));
		Assert.Equal(1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, ring, false, out _), 2);

		// A span 1 m up: down ends half a metre under the ground, which a landing reaches; 0.9 m up ends 0.6 m under, which it does not.
		document.Objects[0] = MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 1f, 0f), East);
		ring = BridgeRules.Free(document).Single(c => c.End == 1);
		Assert.Equal(-1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, ring, false, out SectionCheck landed), 2);
		Assert.Equal(1, landed.Landed);
		document.Objects[0] = MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 0.9f, 0f), East);
		ring = BridgeRules.Free(document).Single(c => c.End == 1);
		Assert.Equal(1.5f, SnappedRise(document, PrefabSpecs.BridgeRamp, false, ring, false, out _), 2);
	}

	[Fact]
	public void ASpanSnapped_JoinsByItsMinusZEnd_OrEndForEndByItsPlusZEnd_WhereverItIs()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeRamp, new Vector3(0f, 3f, 0f), East));
		foreach (Connector ring in BridgeRules.Free(document))
		{
			Assert.Equal(0, BridgeRules.JoiningEnd(document, PrefabSpecs.BridgeSpan, ring, false));
			Assert.Equal(1, BridgeRules.JoiningEnd(document, PrefabSpecs.BridgeSpan, ring, true));
			Assert.Equal(0f, SnappedRise(document, PrefabSpecs.BridgeSpan, false, ring, false, out _), 2);
		}
	}

	// ---- three spans over a river -------------------------------------------------------------------------

	/// <summary>Three spans with supports, each put on the last's free end as the bridge tool puts them: 36 m from bank to bank.</summary>
	private static (MapEditSession Session, List<SectionCheck> Checks) ThreeSpans(MapDocument document)
	{
		var session = new MapEditSession(document);
		var checks = new List<SectionCheck>
		{
			session.PlaceSection(Span(-12f, 0f, East, 0f, true), -1, out _),
		};
		for (int k = 1; k < 3; k++)
		{
			PlacementRequest next = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, -18f + (12f * k), 0.5f, 0f, 0f, true, -1,
				out Connector? target);
			checks.Add(session.PlaceSection(next, -1, out _, target));
		}

		return (session, checks);
	}

	[Fact]
	public void ThreeSpansOverARiver_StandOnFourPiers_TheirEndsLandedOnTheBanks_WithNoEndOpen()
	{
		MapDocument document = River();
		(MapEditSession session, List<SectionCheck> checks) = ThreeSpans(document);
		Assert.All(checks, c => Assert.True(c.IsOk, c.Result.ToString()));
		Assert.Equal(new[] { 2, 1, 1 }, checks.Select(c => c.Piers));
		Assert.Equal(new[] { 1, 0, 1 }, checks.Select(c => c.Landed));
		Assert.Null(checks[0].Target);
		Assert.NotNull(checks[1].Target);

		HeightField field = document.Terrain;
		for (int i = 0; i < 3; i++)
		{
			MapObject section = document.Objects[i];
			Near(new Vector3(-12f + (12f * i), 0f, 0f), section.Position);
			for (int end = 0; end < 2; end++)
			{
				int length = section.Parameter(end == 0 ? PrefabSpecs.PierBackKey : PrefabSpecs.PierFrontKey, 0);
				if (length == 0)
				{
					continue;
				}

				// Its top at the deck's underside; its foot at least half a metre under the lowest ground beneath it, by no more than a
				// centimetre — less the hundredth of a millimetre PierCentimeters leaves for a float's rounding (the west bank's
				// edge under the first pier samples at -1.2000008 m).
				float top = BridgeRules.EndPoint(section, end).Y - PrefabSpecs.DeckThicknessMeters;
				float foot = top - (length / 100f);
				float lowest = BridgeRules.LowestUnder(field, BridgeRules.PierFootprint(section, end));
				Assert.InRange(lowest - foot, BridgeRules.PierFootMeters - 1e-5f, BridgeRules.PierFootMeters + 0.0101f);
			}
		}

		// No pier at the two joints the first and second spans stood theirs on.
		Assert.Equal(new[] { true, true, false, true, false, true },
			document.Objects.SelectMany(o => new[] { o.Parameter(PrefabSpecs.PierBackKey, 0) > 0, o.Parameter(PrefabSpecs.PierFrontKey, 0) > 0 }));

		// The banks meet the decks flush as they were: the two landed ends moved no ground, and the banks,
		// steeper than the skirt, and the river's middle are as they were.
		Assert.Equal(0f, field.Sample(-18f, 0f), 2);
		Assert.Equal(0f, field.Sample(18f, 0f), 2);
		Assert.Equal(new[] { 0f, 0f, 0f }, checks.Select(c => c.MovedMeters));
		Assert.Equal(River().Terrain.ToSamples(), field.ToSamples());
		Assert.Equal(-6f, field.Sample(-12f, 0f));
		Assert.Equal(-8f, field.Sample(0f, 0f));
		MapReport report = MapValidator.Validate(document);
		Assert.False(report.Has(MapIssueCode.OpenBridgeEnd));
		Assert.False(report.Has(MapIssueCode.InTheWay));
		Assert.Equal(3, session.History.UndoCount);
	}

	[Fact]
	public void SupportsOff_StandsNoPier_AndAnOpenEndIsWarnedOf()
	{
		MapDocument document = River();
		var session = new MapEditSession(document);
		SectionCheck check = session.PlaceSection(Span(-12f, 0f, East, 0f, false), -1, out _);
		Assert.True(check.IsOk);
		Assert.Equal(0, check.Piers);
		Assert.Empty(document.Objects[0].Parameters.ToArray());
		Assert.True(MapValidator.Validate(document).TryGet(MapIssueCode.OpenBridgeEnd, out MapIssue issue));
		Near(new Vector3(-6f, 0f, 0f), issue.Where);
	}

	[Fact]
	public void APierInAnotherObjectsBox_IsInTheWay_AndSupportsOffIsTheAnswer()
	{
		// A span 4 m over level ground, a cover block under its +Z end; the block is 3 m tall and the deck's underside at 3.4 m.
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		Assert.True(session.Place(new PlacementRequest(PrefabSpecs.CoverBlock, 0f, 5.4f, 0f), out _).IsOk);
		SectionCheck with = session.CheckSection(Span(0f, 0f, 0f, 4f, true));
		Assert.Equal(PrefabPlacementResult.InTheWay, with.Result);
		Assert.Equal(0, with.Placement.Other);
		Assert.Equal(2, with.Piers);
		SectionCheck without = session.CheckSection(Span(0f, 0f, 0f, 4f, false));
		Assert.True(without.IsOk, without.Result.ToString());
		Assert.Equal(0, without.Landed);
	}

	[Fact]
	public void APierLongerThanAFileHolds_IsOffTheMap()
	{
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		Array.Fill(field.Heights, MapLimits.MinHeightMeters);
		var session = new MapEditSession(document);
		SectionCheck ramp = session.CheckSection(BridgeRules.Float(PrefabSpecs.BridgeRamp, 0f, 0f, 0f, MapLimits.MaxHeightMeters, true));
		Assert.Equal(PrefabPlacementResult.OutOfBounds, ramp.Result);
		SectionCheck span = session.CheckSection(Span(0f, 0f, 0f, MapLimits.MaxHeightMeters, true));
		Assert.True(span.IsOk, span.Result.ToString());
		Assert.Equal(7990, span.Placement.Object.Parameter(PrefabSpecs.PierFrontKey, 0));
	}

	[Fact]
	public void AnEndLandedBetweenTwoStoredSteps_IsOnTheNearerStep_AndLandingItAgainMovesNothing()
	{
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		PlacementRequest request = Span(0f, 0f, 0f, 0.13f, false);
		SectionCheck first = session.PlaceSection(request, -1, out _);
		Assert.True(first.IsOk, first.Result.ToString());
		Assert.Equal(2, first.Landed);

		// 0.13 m is 33.28 of the ground's 1/256 m steps: the lines across the ends are on the 33rd, the nearer.
		Assert.Equal(33f / 256f, document.Terrain.Sample(0f, -6f));
		Assert.Equal(33f / 256f, document.Terrain.Sample(2.5f, 6f));
		Assert.Equal(33f / 256f, first.MovedMeters);

		// The same section placed again where it is: its ends meet the ground as it was landed, and no sample is in the edit.
		SectionCheck again = BridgeRules.Check(document, request, 0);
		Assert.True(again.IsOk, again.Result.ToString());
		Assert.Equal(2, again.Landed);
		Assert.Equal(0f, again.MovedMeters);
		Assert.True(again.Placement.Edit.Rect.IsEmpty, again.Placement.Edit.Rect.ToString());
	}

	[Fact]
	public void AnEndNearTheGround_IsLandedFlush_ByTheLeastChange_AndOneFarFromItIsNot()
	{
		MapDocument document = River();
		HeightField was = document.Terrain.Clone();
		var session = new MapEditSession(document);

		// Its −Z end a quarter metre over the bank's top, its +Z end over the bed.
		SectionCheck check = session.PlaceSection(Span(-12f, 0f, East, 0.25f, false), -1, out EditOutcome outcome);
		Assert.True(check.IsOk);
		Assert.Equal(1, check.Landed);
		Assert.Equal(0.25f, check.MovedMeters);
		Assert.False(outcome.Changed.IsEmpty);

		// The ground along the line across the deck's end is the deck's top.
		HeightField field = document.Terrain;
		for (float z = -3f; z <= 3f; z += 0.25f)
		{
			Assert.Equal(0.25f, field.Sample(-18f, z), 4);
		}

		// The bank under the deck is raised by the quarter down its face, not graded back to the skirt;
		// the bed, and the ground behind the end and beside it, are as they were.
		Assert.Equal(-6f + 0.25f, field.Sample(-12f, 0f), 4);
		Assert.Equal(-8f, field.Sample(-6f, 0f));
		Assert.Equal(0f, field.Sample(-19f, 0f));
		Assert.Equal(0f, field.Sample(-18f, 4f));
		Assert.True(LevelGround.WorstEdge(was, field, TerrainConform.SkirtGrade) <= 1e-4);
		Assert.Equal(1, MapValidator.Validate(document).Issues.Count(i => i.Code == MapIssueCode.OpenBridgeEnd));

		// An end 2 m over the bank's top is further than the bake climbs: not landed, no ground moved, and open.
		MapDocument high = River();
		var other = new MapEditSession(high);
		SectionCheck far = other.PlaceSection(Span(-12f, 0f, East, 2f, false), -1, out _);
		Assert.True(far.IsOk);
		Assert.Equal(0, far.Landed);
		Assert.True(far.Placement.Edit.Rect.IsEmpty);
		Assert.Equal(River().Terrain.ToSamples(), high.Terrain.ToSamples());
		Assert.Equal(2, MapValidator.Validate(high).Issues.Count(i => i.Code == MapIssueCode.OpenBridgeEnd));
	}

	[Fact]
	public void ALandedEndsPier_GoesUnderTheGroundAsLanded_NotAsItWas()
	{
		// The same span with supports: its −Z end's landing raises the bank's face under that end's pier a quarter metre.
		MapDocument document = River();
		HeightField was = document.Terrain.Clone();
		var session = new MapEditSession(document);
		SectionCheck check = session.PlaceSection(Span(-12f, 0f, East, 0.25f, true), -1, out _);
		Assert.True(check.IsOk);
		Assert.Equal(1, check.Landed);
		Assert.Equal(2, check.Piers);

		// From the deck's underside at −0.35 m to 0.5 m under the face's lowest beneath it, −0.95 m as landed: 1.10 m.
		// On the face as it was, −1.20 m, it would be 1.35 m.
		MapObject placed = document.Objects[^1];
		Assert.Equal(110, placed.Parameter(PrefabSpecs.PierBackKey, 0));
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, placed, 0), placed.Parameter(PrefabSpecs.PierBackKey, 0));
		Assert.Equal(135, BridgeRules.PierCentimeters(was, placed, 0));

		// The +Z end's, over the bed, which the landing leaves.
		Assert.Equal(BridgeRules.PierCentimeters(was, placed, 1), placed.Parameter(PrefabSpecs.PierFrontKey, 0));
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, placed, 1), placed.Parameter(PrefabSpecs.PierFrontKey, 0));
	}

	[Fact]
	public void AnEndsLine_HangsFromTheCornersOfTheTrianglesItCrosses_AndALineAlongALaneFromThatLaneAlone()
	{
		HeightField field = LevelMaps.Empty().Terrain;

		// Along the lane x = −18 m: its seven samples from z = −3 m to 3 m.
		var along = new Connector(new Vector3(-18f, 0f, 0f), 3f * MathF.PI / 2f, 0, -1, 0);
		Assert.Equal(Enumerable.Range(117, 7).Select(z => (102, z)), BridgeRules.EndSamples(field, along).OrderBy(s => s.Z));

		// Half a metre off it, between two lanes: both.
		var between = new Connector(new Vector3(-17.5f, 0f, 0f), 3f * MathF.PI / 2f, 0, -1, 0);
		Assert.Equal(14, BridgeRules.EndSamples(field, between).Count);

		// At any turn, the ground along the line is the deck's top once those are; and each is needed.
		var random = new Random(3);
		for (int trial = 0; trial < 50; trial++)
		{
			HeightField ground = LevelGround.Noise(64, 3f, seed: 40 + trial, LevelGround.Rough);
			ground.Round(ground.Bounds);
			var end = new Connector(new Vector3(LevelGround.Uniform(random, -10f, 10f), 2f, LevelGround.Uniform(random, -10f, 10f)),
				LevelGround.Uniform(random, 0f, 2f * MathF.PI), 0, -1, 0);
			List<(int X, int Z)> samples = BridgeRules.EndSamples(ground, end);
			foreach ((int x, int z) in samples)
			{
				ground[x, z] = 2f;
			}

			List<Vector2> line = Corners(ground, end);
			Assert.All(line, p => Assert.InRange(ground.Sample(p.X, p.Y), 2f - 1e-3f, 2f + 1e-3f));

			// A corner left off moves the ground somewhere along the line.
			(int lx, int lz) = samples[random.Next(samples.Count)];
			ground[lx, lz] = 5f;
			float most = line.Max(p => ground.Sample(p.X, p.Y) - 2f);
			Assert.True(most > 2.9e-4f, $"trial {trial}: ({lx}, {lz}) holds no share of the line: {most}");
		}
	}

	/// <summary>
	/// Where the line across an end's deck crosses a lane of samples or a cell's diagonal, and its two
	/// ends: the ground along it is straight between two of these, so it is at its most and least at them.
	/// </summary>
	private static List<Vector2> Corners(HeightField field, in Connector end)
	{
		Vector2 across = new(end.Direction.Y, -end.Direction.X);
		double ax = end.Point.X - field.OriginX - (across.X * 3d);
		double az = end.Point.Z - field.OriginZ - (across.Y * 3d);
		double dx = across.X * 6d;
		double dz = across.Y * 6d;
		var ts = new List<double> { 0d, 1d };
		void Cross(double from, double rate)
		{
			if (Math.Abs(rate) < 1e-12)
			{
				return;
			}

			for (double k = Math.Ceiling(Math.Min(from, from + rate)); k <= Math.Floor(Math.Max(from, from + rate)); k++)
			{
				ts.Add((k - from) / rate);
			}
		}

		Cross(ax, dx);
		Cross(az, dz);
		Cross(ax + az, dx + dz);
		return ts.Select(t => new Vector2((float)(ax + (dx * t) + field.OriginX), (float)(az + (dz * t) + field.OriginZ))).ToList();
	}

	[Fact]
	public void ALandingThatWouldMoveAPad_DisturbsItsNeighbour_AndAFlushEndDoesNot()
	{
		// A weapon locker on the west bank's top: its level ground reaches x = −18 m, where the span's end is.
		MapDocument document = River();
		var session = new MapEditSession(document);
		Assert.True(session.Place(new PlacementRequest(PrefabSpecs.WeaponLocker, -21f, 0f, 0f), out _).IsOk);
		SectionCheck check = session.CheckSection(Span(-12f, 0f, East, 0.25f, false));
		Assert.Equal(PrefabPlacementResult.DisturbsNeighbour, check.Result);
		Assert.Equal(0, check.Placement.Other);
		SectionCheck flush = session.CheckSection(Span(-12f, 0f, East, 0f, false));
		Assert.True(flush.IsOk, flush.Result.ToString());
		Assert.Equal(1, flush.Landed);
	}

	[Fact]
	public void TakingUpTheSectionThatHeldAJointsPier_GivesItsNeighbourOne_InTheSameStep()
	{
		MapDocument document = River();
		(MapEditSession session, _) = ThreeSpans(document);
		List<MapObject> before = document.Objects.ToList();
		Assert.Equal(0, document.Objects[1].Parameter(PrefabSpecs.PierBackKey, 0));

		Assert.True(session.TakeUp(0, out EditOutcome outcome));
		Assert.True(outcome.ObjectsChanged);
		Assert.Equal(2, document.Objects.Count);
		MapObject neighbour = document.Objects[0];
		Assert.Equal(before[1].Position, neighbour.Position);
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, neighbour, 0), neighbour.Parameter(PrefabSpecs.PierBackKey, 0));
		Assert.True(neighbour.Parameter(PrefabSpecs.PierBackKey, 0) > 700);
		Assert.Equal(before[1].Parameter(PrefabSpecs.PierFrontKey, 0), neighbour.Parameter(PrefabSpecs.PierFrontKey, 0));

		Assert.True(session.Undo(out _));
		Assert.Equal(before, document.Objects);
	}

	// ---- moving a section and picking one ---------------------------------------------------------------------

	[Fact]
	public void ASectionMoved_KeepsItsPlaceInTheFile_HasItsPiersWorkedOutWhereItGoes_AsOneStep()
	{
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(Span(0f, 0f, East, 4f, true), -1, out _).IsOk);
		Assert.True(session.Place(new PlacementRequest(PrefabSpecs.CoverBlock, 30f, 30f, 0f), out _).IsOk);
		MapObject before = document.Objects[0];

		SectionCheck moved = session.PlaceSection(Span(0f, -40f, 0f, 6f, true), 0, out EditOutcome outcome);
		Assert.True(moved.IsOk, moved.Result.ToString());
		Assert.True(outcome.ObjectsChanged);
		Assert.Equal(2, document.Objects.Count);
		Assert.Equal(PrefabSpecs.CoverBlock, document.Objects[1].PrefabId);
		MapObject after = document.Objects[0];
		Near(new Vector3(0f, 6f, -40f), after.Position);
		Assert.Equal(590, after.Parameter(PrefabSpecs.PierBackKey, 0));
		Assert.Equal(3, session.History.UndoCount);

		Assert.True(session.Undo(out _));
		Assert.Equal(before, document.Objects[0]);
		Assert.Equal(2, document.Objects.Count);
	}

	[Fact]
	public void MovingTheSectionAJointStoodOn_GivesItsNeighbourAPierThere_InTheSameStep()
	{
		MapDocument document = River();
		(MapEditSession session, _) = ThreeSpans(document);
		List<MapObject> before = document.Objects.ToList();
		Assert.Equal(0, document.Objects[1].Parameter(PrefabSpecs.PierBackKey, 0));

		// The first span, which holds the pier the second's west end stands on, moved 40 m north.
		SectionCheck moved = session.PlaceSection(Span(-12f, 40f, East, 0f, true), 0, out _);
		Assert.True(moved.IsOk, moved.Result.ToString());
		MapObject neighbour = document.Objects[1];
		Assert.Equal(before[1].Position, neighbour.Position);
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, neighbour, 0), neighbour.Parameter(PrefabSpecs.PierBackKey, 0));
		Assert.True(neighbour.Parameter(PrefabSpecs.PierBackKey, 0) > 700);
		Assert.Equal(before[1].Parameter(PrefabSpecs.PierFrontKey, 0), neighbour.Parameter(PrefabSpecs.PierFrontKey, 0));
		Assert.Equal(before[2], document.Objects[2]);

		// One step: undone, all three as they were.
		Assert.True(session.Undo(out _));
		Assert.Equal(before, document.Objects);

		// Turned where it stands, the joint is left as well, and the neighbour stands on a pier of its own.
		PlacementRequest turned = MapEditSession.RequestFor(document.Objects[0]);
		turned.Yaw = 0f;
		Assert.True(session.Replace(0, turned, out _).IsOk);
		Assert.True(document.Objects[1].Parameter(PrefabSpecs.PierBackKey, 0) > 700);
	}

	[Fact]
	public void ASectionBeingMoved_SnapsToTheEndsItWasJoinedTo_NotToItsOwn()
	{
		MapDocument document = River();
		ThreeSpans(document);
		List<Connector> free = BridgeRules.Free(document, 1);
		Assert.Equal(4, free.Count);
		Assert.DoesNotContain(free, c => c.Object == 1);

		// Brought back near the joint it left, it takes the pose it had.
		PlacementRequest back = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, -5f, 0.5f, 0f, 0f, true, 1, out Connector? target);
		Assert.Equal(0, target?.Object);
		Near(document.Objects[1].Position, new Vector3(back.X, back.Height, back.Z));
		Assert.Equal(document.Objects[1].YawRadians, back.Yaw, 3);
	}

	[Fact]
	public void ARay_PicksTheSectionItMeetsFirst_ByItsDeckRailsOrPiers_AtTheHeightItStands()
	{
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(Span(0f, 0f, East, 8f, true), -1, out _).IsOk);
		Assert.True(session.PlaceSection(Span(0f, -20f, East, 8f, true), -1, out _).IsOk);

		// From 30 m south of the first deck's middle and 30 m over it, looking at it: it is picked, where the
		// ground under the mouse is 8 m beyond it, under nothing.
		var eye = new Vector3(0f, 38f, 30f);
		Vector3 look = new Vector3(0f, 8f, 0f) - eye;
		Assert.Equal(0, BridgeRules.PickSection(document, eye, look, 4000f, out float distance));
		Assert.True(distance <= look.Length() + 1e-3f, $"{distance}");
		Assert.True(document.Terrain.Raycast(eye, look, 4000f, out Vector3 ground));
		Assert.Equal(-8f, ground.Z, 3);
		Assert.Equal(-1, MapEditSession.Pick(document, ground.X, ground.Z));

		// Level with the ground from the south, at a pier's foot: the pier.
		Assert.Equal(0, BridgeRules.PickSection(document, new Vector3(-5.4f, 1f, 40f), Vector3.Forward, 4000f, out _));
		Assert.Equal(-1, BridgeRules.PickSection(document, new Vector3(-8f, 1f, 40f), Vector3.Forward, 4000f, out _));

		// Of two in a line, the nearer; and none past the reach given, which is how far off the ground is.
		Assert.Equal(1, BridgeRules.PickSection(document, new Vector3(0f, 8.5f, -60f), Vector3.Back, 4000f, out _));
		Assert.Equal(-1, BridgeRules.PickSection(document, eye, look, 20f, out _));
	}

	[Fact]
	public void ARay_SnapsToTheFreeConnectorWhereItCrossesThatConnectorsLevel()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(0f, 8f, 0f), East));
		List<Connector> free = BridgeRules.Free(document);

		// At 45° onto the +Z end, 8 m up: the ray meets the ground 8 m beyond it, too far for the plan's rule.
		var eye = new Vector3(6f, 38f, 30f);
		Vector3 look = new Vector3(6f, 8f, 0f) - eye;
		Assert.True(BridgeRules.Nearest(free, eye, look, BridgeRules.SnapMeters, out Connector found));
		Assert.Equal(1, found.End);
		Assert.True(document.Terrain.Raycast(eye, look, 4000f, out Vector3 ground));
		Assert.False(BridgeRules.Nearest(free, ground.X, ground.Z, BridgeRules.SnapMeters, out _));
		PlacementRequest snapped = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, eye, look, ground.X, ground.Z, 0f, 0f, false, -1,
			out Connector? target);
		Assert.Equal(1, target?.End);
		Assert.Equal(12f, snapped.X, 2);

		// Straight down, it is the plan's rule; from over a connector looking up, it never crosses its level.
		BridgeRules.Down(7f, 1f, out Vector3 from, out Vector3 direction);
		Assert.True(BridgeRules.Nearest(free, from, direction, BridgeRules.SnapMeters, out Connector plan));
		Assert.Equal(1, plan.End);
		Assert.False(BridgeRules.Nearest(free, new Vector3(6f, 20f, 0f), Vector3.Up, BridgeRules.SnapMeters, out _));
	}

	// ---- roads and bridges ---------------------------------------------------------------------------------

	[Fact]
	public void ARoadDrawnFromADecksEnd_IsPinnedToIt_AndASectionPutOnARoadsEndTakesItsHeightAndHeading()
	{
		MapDocument document = River();
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(Span(-12f, 0f, East, 1.5f, true), -1, out _).IsOk);

		// From the section's −Z end, west and down the bank's level ground at 10 %.
		MapRoad road = RoadPath.Record(new[] { new Vector2(-18f, 0f), new Vector2(-70f, 0f) }, 6f, 0.10f);
		RoadCheck check = session.ApplyRoad(road, -1, out _);
		Assert.True(check.IsOk, check.Result.ToString());
		Assert.Equal(0, check.StartJoin?.Object);
		Assert.Null(check.EndJoin);
		Assert.Equal(1.5f, check.Path.Profile[0]);
		HeightField field = document.Terrain;
		Assert.Equal(1.5f, field.Sample(-18.25f, 0f), 1);
		Assert.True(MathF.Abs(field.Sample(-18.25f, 0f) - 1.5f) <= 0.03f);

		// The road's far end is a connector: a section put there joins it at the ground's height, heading on west.
		Assert.Contains(BridgeRules.Free(document), c => c.Road == 0 && c.End == 1);
		PlacementRequest onRoad = BridgeRules.Snap(document, PrefabSpecs.BridgeSpan, false, -69f, 1f, 0f, 0f, false, -1,
			out Connector? target);
		Assert.Equal(0, target?.Road);
		var section = MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(onRoad.X, onRoad.Height, onRoad.Z), onRoad.Yaw);
		Near(new Vector3(-70f, field.Sample(-70f, 0f), 0f), BridgeRules.EndPoint(section, 0), 0.02f);
		Assert.Equal(-1f, BridgeRules.EndPoint(section, 1).X - BridgeRules.EndPoint(section, 0).X > 0f ? 1f : -1f);

		// The section's end the road starts at is joined, not open.
		Assert.DoesNotContain(MapValidator.Validate(document).Issues,
			i => i.Code == MapIssueCode.OpenBridgeEnd && (i.Where - new Vector3(-18f, 1.5f, 0f)).Length() < 0.5f);
	}

	[Fact]
	public void TwoEndsOfARoadJoinedToDecksTooFarApartInHeight_AreTooSteepToJoin()
	{
		MapDocument document = LevelMaps.Empty();
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(-30f, 0f, 0f), East));
		document.Objects.Add(MapObject.At(PrefabSpecs.BridgeSpan, new Vector3(30f, 5f, 0f), East));
		RoadCheck check = RoadPath.Check(document, RoadPath.Record(new[] { new Vector2(-24f, 0f), new Vector2(24f, 0f) }, 6f, 0.10f));
		Assert.Equal(RoadResult.TooSteepToJoin, check.Result);
		Assert.Equal(5f / 48f, check.Path.JoinGrade, 3);
	}
}
public sealed class BridgePierKeepingTests
{
	[Fact]
	public void APierStoodOnGroundAStrokeMovedAfterwards_IsGivenItsLengthAgain_InTheStrokesStep()
	{
		// A span 6 m over level ground, on two piers; a mound raised under its +Z end.
		MapDocument document = LevelMaps.Empty();
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(BridgeRules.Float(PrefabSpecs.BridgeSpan, 0f, 0f, 0f, 6f, true), -1, out _).IsOk);
		MapObject before = document.Objects[0];
		Assert.Equal(590, before.Parameter(PrefabSpecs.PierFrontKey, 0));

		session.Brush = TerrainBrush.Presets[1].Settings;
		Assert.True(session.BeginStroke(0f, 5.4f, false));
		for (int frame = 0; frame < 30; frame++)
		{
			session.StrokeTo(0f, 5.4f, MapEditSession.DabSeconds);
		}

		EditOutcome stroke = session.EndStroke();
		Assert.True(stroke.Step && stroke.ObjectsChanged);
		MapObject after = document.Objects[0];
		int front = after.Parameter(PrefabSpecs.PierFrontKey, 0);
		Assert.True(front < 590, $"{front}");
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, after, 1), front);
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, after, 0), after.Parameter(PrefabSpecs.PierBackKey, 0));

		// One step: undone, the ground and the pier both as they were.
		Assert.True(session.Undo(out EditOutcome undone) && undone.ObjectsChanged);
		Assert.Equal(before, document.Objects[0]);
		Assert.Equal(0f, document.Terrain.Sample(0f, 5.4f));
	}

	[Fact]
	public void APierUnderAPadPlacedBesideIt_IsGivenItsLengthAgain_InThePlacementsStep()
	{
		// A span 6 m over a slope; a weapon locker levelled beside its +Z pier cuts and fills under it.
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				field[x, z] = 0.1f * field.WorldX(x);
			}
		}

		field.Round(field.Bounds);
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(BridgeRules.Float(PrefabSpecs.BridgeSpan, 0f, 0f, 0f, 6f, true), -1, out _).IsOk);
		PlacementCheck locker = session.Place(new PlacementRequest(PrefabSpecs.WeaponLocker, 2.6f, 5.4f, 0f), out EditOutcome outcome);
		Assert.True(locker.IsOk, locker.Result.ToString());
		Assert.True(outcome.ObjectsChanged);
		MapObject section = document.Objects[0];
		Assert.Equal(BridgeRules.PierCentimeters(document.Terrain, section, 1), section.Parameter(PrefabSpecs.PierFrontKey, 0));
}

	[Fact]
	public void ASectionTurnedWhereItIs_HasItsPiersWorkedOutAgain()
	{
		// A span on piers over a slope, turned a quarter where it is: its piers stand on other ground now.
		MapDocument document = LevelMaps.Empty();
		HeightField field = document.Terrain;
		for (int z = 0; z < field.Depth; z++)
		{
			for (int x = 0; x < field.Width; x++)
			{
				field[x, z] = 0.2f * field.WorldX(x);
			}
		}

		field.Round(field.Bounds);
		var session = new MapEditSession(document);
		Assert.True(session.PlaceSection(BridgeRules.Float(PrefabSpecs.BridgeSpan, 0f, 0f, 0f, 6f, true), -1, out _).IsOk);
		MapObject before = document.Objects[0];
		PlacementRequest turned = MapEditSession.RequestFor(before);
		turned.Yaw = MathF.PI / 2f;
		Assert.True(session.Replace(0, turned, out _).IsOk);
		MapObject after = document.Objects[0];
		for (int end = 0; end < 2; end++)
		{
			byte key = end == 0 ? PrefabSpecs.PierBackKey : PrefabSpecs.PierFrontKey;
			Assert.Equal(BridgeRules.PierCentimeters(field, after, end), after.Parameter(key, 0));
		}

		Assert.NotEqual(before.Parameter(PrefabSpecs.PierBackKey, 0), after.Parameter(PrefabSpecs.PierBackKey, 0));
	}
}
