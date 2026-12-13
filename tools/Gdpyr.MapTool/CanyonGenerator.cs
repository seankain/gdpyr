using System;
using System.Collections.Generic;
using Gdpyr.Sim.Level;
using Godot;

namespace Gdpyr.MapTool;

/// <summary>
/// A canyon map, made through the map editor's own commands (docs/LARGE_MAPS.md §4): every
/// change to the ground is a stroke of one of the terrain tool's presets or a ramp between two
/// clicks, and every object is placed by the prefab tool's command, on a
/// <see cref="MapEditSession"/> — what the editor's mouse drives. The file is an ordinary
/// editor map: it opens in the editor with its strokes on the undo list's tail, and can be
/// edited further by hand.
///
/// The ground: a plateau about <see cref="PlateauMeters"/> high, raised with the Plain brush
/// and uneven by a seeded noise; a main canyon across the field from west to east, dug with
/// the Cliff 60° brush to <see cref="FloorMeters"/> and its floor made flat with the Level
/// brush; side canyons off it, dug with a 45° brush, whose floors climb from the main floor to
/// the plateau; ramps from the main floor up its walls (the exits); rock pillars on the floor;
/// buttes on the plateau. The water is at the lowest the ground may go, so nothing is under it.
///
/// On it, MAPS.md §2.3's layout as <see cref="MapGenerator"/> has it — the spawn line, the
/// locker and the kiosk in the south-west, the barracks in the north-east with its door to the
/// south — three nodes, one in a basin on the canyon floor and one on each plateau; the
/// strategist's pillbox, sandbag wall and a sniper tower on the north rim; and cover put down
/// sporadically: low walls and blocks on the canyon floor, on the plateau and round the nodes,
/// each where the prefab tool takes it and at least <see cref="CoverSpacingMeters"/> from the
/// next.
///
/// <see cref="Generate"/> makes a playable map on either field a map may be: the standard
/// 241 samples or the large 513 (docs/LARGE_MAPS.md §8). On the large one the sites are as far
/// from the middle for its size — the bases' layout about them unchanged — and the canyon has
/// more side canyons, exits, pillars and buttes, five nodes and up to <see cref="LargeMaxCover"/>
/// pieces of cover. <see cref="Terrain"/> makes the same ground on a field of any size, with the
/// features' count scaled to the field and their size kept: what docs/LARGE_MAPS.md measures a
/// 2 km field with.
///
/// The same seed, name, time and size give the same document, and in one build the same bytes.
/// </summary>
public static class CanyonGenerator
{
	/// <summary>The plateau's mean height [m].</summary>
	public const float PlateauMeters = 8f;

	/// <summary>The main canyon's floor [m]: 2 m over the water, which is sand (§6.4).</summary>
	public const float FloorMeters = -14f;

	/// <summary>The water [m]: the lowest the ground may go, so no ground is under it.</summary>
	public const float WaterMeters = MapLimits.MinHeightMeters;

	/// <summary>The main canyon's walls [degrees]: over the 40° that is walkable (LE-D23).</summary>
	public const float MainWallDegrees = 60f;

	/// <summary>The brush the main canyon is dug with [m]: deep enough at 60° for the plateau's highest ground.</summary>
	public const float MainRadiusMeters = 22f;

	/// <summary>The radius the main canyon's floor is levelled with [m].</summary>
	public const float FloorRadiusMeters = 9f;

	/// <summary>The side canyons' walls [degrees].</summary>
	public const float SideWallDegrees = 45f;

	/// <summary>The brush the side canyons are dug with [m]: at 45°, 20 m deep under its rim.</summary>
	public const float SideRadiusMeters = 22f;

	/// <summary>How steeply an exit climbs from the floor to the plateau [degrees]: under the 4x4's 20° (LE-D24).</summary>
	public const float ExitDegrees = 17f;

	/// <summary>An exit's angle off the canyon's line [degrees].</summary>
	public const float ExitAngleDegrees = 70f;

	/// <summary>An exit's width [m]: the ramp's ring, twice the brush's radius.</summary>
	public const float ExitWidthMeters = 8f;

	/// <summary>The fewest metres between two pieces of cover on a canyon floor or round a node.</summary>
	public const float CoverSpacingMeters = 9f;

	/// <summary>The fewest metres between a piece of cover on the plateau and any other.</summary>
	public const float PlateauSpacingMeters = 16f;

	/// <summary>The most cover the generator puts on the canyon floors of a standard map.</summary>
	public const int FloorCover = 34;

	/// <summary>The most cover the generator puts down on a standard map: under the validator's 96 (§6.9).</summary>
	public const int MaxCover = 72;

	/// <summary>The most cover on the canyon floors of a large map.</summary>
	public const int LargeFloorCover = 44;

	/// <summary>The most cover on a large map: the validator's 96 (§6.9), the cover board's capacity.</summary>
	public const int LargeMaxCover = 96;

	/// <summary>Nodes on a large map: the basin's and two on each plateau.</summary>
	public const int LargeNodes = 5;

	/// <summary>Where the barracks stands on a standard map: MapGenerator's.</summary>
	public static readonly Vector2 BarracksSite = new(90f, -90f);

	/// <summary>The middle of the ground force's base on a standard map: MapGenerator's spawn line, locker and kiosk.</summary>
	public static readonly Vector2 BaseSite = new(-78f, 88f);

	/// <summary>The barracks' site on a field <paramref name="half"/> from its middle to its edge: as far out for its size.</summary>
	public static Vector2 BarracksSiteFor(float half) => BarracksSite * (half / MapLimits.FieldHalfMeters);

	/// <summary>The base's middle on a field <paramref name="half"/> from its middle to its edge.</summary>
	public static Vector2 BaseSiteFor(float half) => BaseSite * (half / MapLimits.FieldHalfMeters);

	private const float DabSeconds = MapEditSession.DabSeconds;

	/// <summary>The main canyon's centreline and its side canyons', each a point a metre or two apart, west or junction first.</summary>
	public sealed class Network
	{
		public List<Vector2> Main { get; } = new();

		public List<List<Vector2>> Sides { get; } = new();

		/// <summary>Where each exit leaves the floor and where it reaches the plateau.</summary>
		public List<(Vector2 Foot, Vector2 Top)> Exits { get; } = new();

		/// <summary>The buttes' middles.</summary>
		public List<Vector2> Buttes { get; } = new();

		/// <summary>The basin in the main canyon a node stands in.</summary>
		public Vector2 Basin { get; set; }
	}

	/// <summary>What one run made, for the tool to print and the tests to hold.</summary>
	public sealed class Result
	{
		public MapDocument Document { get; init; }

		public Network Network { get; init; }

		public int Strokes { get; set; }

		public int Dabs { get; set; }

		public int Ramps { get; set; }

		public int RampsRefused { get; set; }

		public int Cover { get; set; }

		public int CoverRefused { get; set; }

		/// <summary>Faces over 40° once the ground was carved, before anything was placed.</summary>
		public int SteepFacesCarved { get; set; }

		/// <summary>Faces over 40° once everything was placed: what the pads left of the cliffs.</summary>
		public int SteepFacesFurnished { get; set; }
	}

	/// <summary>
	/// A playable canyon map on a field of <paramref name="samples"/> a side — 241, or 513 for a
	/// large map: the ground, a round's pieces and the cover.
	/// </summary>
	public static Result Generate(int seed, string name = null, long unixSeconds = 0, string author = "",
		int samples = MapLimits.TerrainSamples)
	{
		if (!MapLimits.IsTerrainSize(samples))
		{
			throw new ArgumentOutOfRangeException(nameof(samples), samples,
				$"a map is {MapLimits.TerrainSamples} or {MapLimits.LargeTerrainSamples} samples a side");
		}

		var random = new Random(seed);
		MapDocument document = MapDocument.Create(Lineage(random), name ?? $"canyon-{seed}", unixSeconds);
		if (samples != MapLimits.TerrainSamples)
		{
			document = new MapDocument(new HeightField(samples, samples))
			{
				Id = document.Id,
				Name = document.Name,
				CreatedUnixSeconds = document.CreatedUnixSeconds,
				ModifiedUnixSeconds = document.ModifiedUnixSeconds,
				PrefabCatalogCount = document.PrefabCatalogCount,
				Bands = document.Bands,
			};
		}

		var session = new MapEditSession(document);
		if (!session.TrySetText(document.Name, author ?? string.Empty,
				$"A canyon made by gdpyr-map canyon from seed {seed}, through the map editor's commands.", out string error))
		{
			throw new ArgumentException(error, nameof(name));
		}

		Result result = Carve(session, random, MapLimits.FieldHalf(samples), playable: true);
		Furnish(session, random, result);
		result.SteepFacesFurnished = SteepFaces(document.Terrain);
		return result;
	}

	/// <summary>
	/// The ground alone, on a field of <paramref name="samples"/> a side 1 m apart: what
	/// docs/LARGE_MAPS.md builds a 2 km collider, mesh and navigation mesh from. Its network is
	/// scaled to the field: the main canyon meanders wider and the side canyons, exits, pillars
	/// and buttes are as many to the square metre as on the 241-sample field.
	/// </summary>
	public static Result Terrain(int seed, int samples)
	{
		if (samples < 81 || (samples & 1) == 0)
		{
			throw new ArgumentOutOfRangeException(nameof(samples), "an odd number of samples, 81 or more");
		}

		var random = new Random(seed);
		var document = new MapDocument(new HeightField(samples, samples))
		{
			Id = Lineage(random),
			Name = $"canyon-{seed}-{samples}",
			PrefabCatalogCount = PrefabSpecs.Count,
		};
		var session = new MapEditSession(document);
		return Carve(session, random, (samples - 1) * 0.5f, playable: false);
	}

	private static Guid Lineage(Random random)
	{
		var guid = new byte[16];
		random.NextBytes(guid);
		guid[7] = (byte)((guid[7] & 0x0F) | 0x40);
		guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
		return new Guid(guid);
	}

	// ---- the ground ------------------------------------------------------------------------

	private static Result Carve(MapEditSession session, Random random, float half, bool playable)
	{
		var result = new Result { Document = session.Document, Network = new Network() };
		var bands = BandSettings.Default;
		bands.WaterLevelMeters = WaterMeters;
		bands.SandTopMeters = 3.5f;
		bands.MudTopMeters = 8f;
		bands.GrassTopMeters = 28f;
		session.SetBands(MapBands.From(bands));

		RaisePlateau(session, random, half, result);
		Network network = result.Network;
		MainLine(network.Main, random, half, playable);
		DigMain(session, network.Main, result);
		network.Basin = network.Main[ClosestIndex(network.Main, 0f)];
		Level(session, network.Basin, 20f, 0.7f, 3, result);

		int sides = Math.Max(2, (int)MathF.Round(half / 55f));
		for (int i = 0; i < sides; i++)
		{
			List<Vector2> side = SideLine(network, random, half, i, sides, playable);
			if (side != null)
			{
				network.Sides.Add(side);
				DigSide(session, side, result);
			}
		}

		Exits(session, network, random, half, playable, result);
		Pillars(session, network, random, half, result);
		Buttes(session, network, random, half, playable, result);
		result.SteepFacesCarved = SteepFaces(session.Document.Terrain);
		return result;
	}

	/// <summary>
	/// The Plain brush, widened to its largest and held at every point of a 40 m grid that
	/// reaches a step past the field, a row a stroke, for as long as a seeded value noise says:
	/// two rounds, the second sized from what the first raised.
	/// </summary>
	private static void RaisePlateau(MapEditSession session, Random random, float half, Result result)
	{
		BrushSettings brush = Preset("Plain");
		brush.RadiusMeters = BrushSettings.MaxRadiusMeters;
		brush.Core = 0.5f;
		brush.RateMetersPerSecond = BrushSettings.MaxRateMetersPerSecond;
		session.Brush = brush;

		const float Grid = 40f;
		ValueNoise noise = new(random, 3);
		int steps = (int)MathF.Ceiling(half / Grid) + 1;
		const int FirstDabs = 6;
		float gained = 0f;
		for (int round = 0; round < 2; round++)
		{
			float dabs = round == 0 ? FirstDabs : FirstDabs * (PlateauMeters - gained) / MathF.Max(gained, 0.1f);
			for (int row = -steps; row <= steps; row++)
			{
				float z = row * Grid;
				bool begun = false;
				for (int column = -steps; column <= steps; column++)
				{
					float x = column * Grid;
					float scale = 1f + (0.7f * noise.At(x / (2f * half) + 0.5f, z / (2f * half) + 0.5f));
					int count = Math.Max(0, (int)MathF.Round(dabs * scale));
					if (count == 0)
					{
						continue;
					}

					if (!begun)
					{
						session.BeginStroke(x, z, lower: false);
						result.Dabs++;
						count--;
						begun = true;
					}

					result.Dabs += Dwell(session, x, z, count);
				}

				if (begun)
				{
					session.EndStroke();
					result.Strokes++;
				}
			}

			gained = Mean(session.Document.Terrain);
		}
	}

	/// <summary>
	/// West to east: a long meander as wide as a fifth of the field and a short one of 7 m, a
	/// point every 1.5 m. On the playable field it keeps 20 m off the base's side of the middle
	/// west of x = −40 and off the barracks' side east of x = 40 — on a large field, those
	/// numbers scaled as the sites are.
	/// </summary>
	private static void MainLine(List<Vector2> line, Random random, float half, bool playable)
	{
		float a1 = 0.18f * half;
		float l1 = 1.9f * half;
		const float A2 = 7f;
		const float L2 = 80f;
		float limit = (0.3f * half) + 6f;
		for (int tries = 0; ; tries++)
		{
			float p1 = (float)(random.NextDouble() * Math.Tau);
			float p2 = (float)(random.NextDouble() * Math.Tau);
			float offset = -((a1 * MathF.Sin(p1)) + (A2 * MathF.Sin(p2)));
			line.Clear();
			float widest = 0f;
			for (float x = -half; x <= half; x += 1.5f)
			{
				float z = offset + (a1 * MathF.Sin((MathF.Tau * x / l1) + p1)) + (A2 * MathF.Sin((MathF.Tau * x / L2) + p2));
				widest = MathF.Max(widest, MathF.Abs(z));
				float scale = half / MapLimits.FieldHalfMeters;
				if (playable && ((x < -40f * scale && z > 20f * scale) || (x > 40f * scale && z < -20f * scale)))
				{
					widest = float.PositiveInfinity;
				}

				line.Add(new Vector2(x, z));
			}

			if (widest <= limit || tries > 2000)
			{
				return;
			}
		}
	}

	/// <summary>
	/// Cliff 60°, widened to <see cref="MainRadiusMeters"/> and at its fastest, lowered along
	/// the line and held at each point until the ground there is down to the floor; then the
	/// Level brush along it, begun on the floor, for a floor about 12 m across.
	/// </summary>
	private static void DigMain(MapEditSession session, List<Vector2> line, Result result)
	{
		BrushSettings brush = Preset("Cliff 60°");
		brush.RadiusMeters = MainRadiusMeters;
		brush.RateMetersPerSecond = BrushSettings.MaxRateMetersPerSecond;
		session.Brush = brush;
		DigTo(session, line, _ => FloorMeters, result);

		BrushSettings level = Preset("Level");
		level.RadiusMeters = FloorRadiusMeters;
		level.Core = 0.55f;
		level.Strength = 1f;
		session.Brush = level;
		LevelAlong(session, line, result);
	}

	/// <summary>
	/// A side canyon: from a point on the main canyon at a seeded angle off it, meandering, to
	/// the field's edge or a seeded length; on the playable field, kept clear of the bases.
	/// Null when no try keeps clear.
	/// </summary>
	private static List<Vector2> SideLine(Network network, Random random, float half, int index, int count, bool playable)
	{
		for (int tries = 0; tries < 60; tries++)
		{
			// Junctions spread along the main canyon, a seeded share of a slot each; alternately north and south.
			float slot = (index + 0.25f + (0.5f * (float)random.NextDouble())) / count;
			int at = Math.Clamp((int)(slot * (network.Main.Count - 1)), 1, network.Main.Count - 2);
			Vector2 start = network.Main[at];
			Vector2 along = (network.Main[at + 1] - network.Main[at - 1]).Normalized();
			float side = (index & 1) == 0 ? -1f : 1f;
			float angle = (0.35f + (0.5f * (float)random.NextDouble())) * MathF.PI * 0.5f;
			Vector2 heading = Toward(random.Next(2) == 0 ? along : -along, angle, side);

			float length = MathF.Min((0.45f + (0.45f * (float)random.NextDouble())) * half, 600f);
			float wiggle = (float)(random.NextDouble() * Math.Tau);
			var line = new List<Vector2>();
			bool clear = true;
			for (float s = 0f; s <= length; s += 1.5f)
			{
				Vector2 normal = new(-heading.Y, heading.X);
				Vector2 point = start + (heading * s) + (normal * (6f * MathF.Sin((s / 45f) + wiggle)) * MathF.Min(1f, s / 30f));
				if (MathF.Abs(point.X) > half || MathF.Abs(point.Y) > half)
				{
					break;
				}

				if (playable && (point.DistanceTo(BarracksSiteFor(half)) < 55f || point.DistanceTo(BaseSiteFor(half)) < 55f))
				{
					clear = false;
					break;
				}

				line.Add(point);
			}

			if (clear && line.Count * 1.5f >= 70f)
			{
				return line;
			}
		}

		return null;
	}

	/// <summary>
	/// The 45° brush lowered along a side canyon, held at each point until the ground is down
	/// to a floor that climbs evenly from the main canyon's to the ground at the side canyon's
	/// far end: a way out of the main canyon between walls no one climbs.
	/// </summary>
	private static void DigSide(MapEditSession session, List<Vector2> line, Result result)
	{
		BrushSettings brush = Preset("Mound 30°");
		brush.GradeDegrees = SideWallDegrees;
		brush.RadiusMeters = SideRadiusMeters;
		brush.RateMetersPerSecond = BrushSettings.MaxRateMetersPerSecond;
		session.Brush = brush;
		Vector2 end = line[^1];
		float top = session.Document.Terrain.Sample(end.X, end.Y);
		DigTo(session, line, i => FloorMeters + ((top - FloorMeters) * i / (float)(line.Count - 1)), result);
	}

	/// <summary>
	/// Exits: ramps 8 m wide from the main floor up to the plateau at no more than
	/// <see cref="ExitDegrees"/>, <see cref="ExitAngleDegrees"/> off the canyon's line and long
	/// enough for the ground at their top end, which goes whichever way along the canyon keeps it
	/// further from the bases. Two on the standard field, one up each wall, 60 m or more either
	/// side of the basin, and on the large one more every 130 m out from those; on a field that
	/// is not played on, one in 200 m of canyon, up alternate walls.
	///
	/// At that angle a ramp is under the wall beside it from 9 m up its length, so the ramp tool
	/// cuts it into the wall: at 40° it stood over the floor for 17 m and its skirt filled the
	/// canyon. Cut, its 30° skirt still lays the main canyon's wall back to 30° for up to 38 m
	/// either side of its foot, which is why there are few, and none near the basin.
	/// </summary>
	private static void Exits(MapEditSession session, Network network, Random random, float half, bool playable,
		Result result)
	{
		BrushSettings ramp = Preset("Ramp");
		ramp.RadiusMeters = ExitWidthMeters * 0.5f;
		session.Brush = ramp;
		HeightField field = session.Document.Terrain;
		float grade = MathF.Tan(ExitDegrees * MathF.PI / 180f);
		float turn = ExitAngleDegrees * MathF.PI / 180f;

		var feet = new List<(float X, float Side)>();
		if (playable)
		{
			// South wall west of the basin, for the base; north wall east of it, for the barracks.
			// On a large field, further out every 130 m while there is canyon 60 m past them: up
			// the other wall each time, so that both walls have a way up either side of the basin.
			feet.Add((network.Basin.X - 62f, 1f));
			feet.Add((network.Basin.X + 62f, -1f));
			for (int k = 1; network.Basin.X - 62f - (130f * k) > -half + 60f; k++)
			{
				feet.Add((network.Basin.X - 62f - (130f * k), (k & 1) == 0 ? 1f : -1f));
			}

			for (int k = 1; network.Basin.X + 62f + (130f * k) < half - 60f; k++)
			{
				feet.Add((network.Basin.X + 62f + (130f * k), (k & 1) == 0 ? -1f : 1f));
			}
		}
		else
		{
			int k = 0;
			for (float x = -half + 100f; x < half - 60f; x += 200f)
			{
				if (MathF.Abs(x - network.Basin.X) >= 60f)
				{
					feet.Add((x, (k++ & 1) == 0 ? 1f : -1f));
				}
			}
		}

		foreach ((float x, float side) in feet)
		{
			int at = ClosestIndex(network.Main, x);
			Vector2 foot = network.Main[at];

			// The canyon's way over 50 m, not the short meander's: that tilts the line by up to 30°.
			Vector2 along = (network.Main[Math.Min(at + 17, network.Main.Count - 1)] - network.Main[Math.Max(at - 17, 0)]).Normalized();
			Vector2 bestTop = default;
			float bestClear = float.NegativeInfinity;
			foreach (Vector2 way in new[] { along, -along })
			{
				Vector2 heading = Toward(way, turn, side);
				for (float length = (PlateauMeters - FloorMeters) / grade; length < 160f; length *= 1.05f)
				{
					Vector2 top = foot + (heading * length);
					if (MathF.Abs(top.X) > half - 6f || MathF.Abs(top.Y) > half - 6f)
					{
						break;
					}

					// Long enough for the ground that is there, not the plateau's mean.
					if ((field.Sample(top.X, top.Y) - field.Sample(foot.X, foot.Y)) / length > grade)
					{
						continue;
					}

					float clear = playable
						? MathF.Min(top.DistanceTo(BarracksSiteFor(half)) - 45f, top.DistanceTo(BaseSiteFor(half)) - 36f)
						: (float)random.NextDouble();
					clear = MathF.Min(clear, SegmentDistance(foot, top, network.Basin) - 40f);
					if (clear > 0f && clear > bestClear)
					{
						bestClear = clear;
						bestTop = top;
					}

					break;
				}
			}

			if (bestClear == float.NegativeInfinity)
			{
				continue;
			}

			if (session.Ramp(foot.X, foot.Y, bestTop.X, bestTop.Y, out _) == RampResult.Ok)
			{
				network.Exits.Add((foot, bestTop));
				result.Ramps++;
			}
			else
			{
				result.RampsRefused++;
			}
		}
	}

	/// <summary>
	/// Rock pillars on the main floor: Cliff 60° at 6.5 m — whose rim holds its tip under 5.9 m
	/// over level ground — raised until it is 4.5 m over the floor, one in about 50 m of canyon.
	/// </summary>
	private static void Pillars(MapEditSession session, Network network, Random random, float half, Result result)
	{
		BrushSettings brush = Preset("Cliff 60°");
		brush.RadiusMeters = 6.5f;
		brush.RateMetersPerSecond = BrushSettings.MaxRateMetersPerSecond;
		session.Brush = brush;
		int count = Math.Max(3, (int)MathF.Round(network.Main.Count * 1.5f / 50f));
		for (int i = 0; i < count; i++)
		{
			int at = random.Next(4, network.Main.Count - 4);
			Vector2 along = (network.Main[at + 2] - network.Main[at - 2]).Normalized();
			Vector2 point = network.Main[at] + (new Vector2(-along.Y, along.X) * (((float)random.NextDouble() * 6f) - 3f));
			if (point.DistanceTo(network.Basin) < 26f || NearExit(network, point, 10f) || MathF.Abs(point.X) > half - 8f)
			{
				continue;
			}

			session.BeginStroke(point.X, point.Y, lower: false);
			result.Dabs++;
			result.Dabs += DwellUntil(session, point, h => h >= FloorMeters + 4.5f, 60);
			session.EndStroke();
			result.Strokes++;
		}
	}

	/// <summary>Buttes on the plateau: the Bluff brush at 18 m raised 6 m, one in about 5,000 m² of field, clear of the canyons and the sites.</summary>
	private static void Buttes(MapEditSession session, Network network, Random random, float half, bool playable,
		Result result)
	{
		BrushSettings brush = Preset("Bluff");
		brush.RadiusMeters = 18f;
		brush.Core = 0.75f;
		brush.RateMetersPerSecond = 4f;
		session.Brush = brush;
		int count = Math.Max(3, (int)MathF.Round(4f * half * half / 20000f));
		var placed = new List<Vector2>();
		for (int tries = 0; placed.Count < count && tries < count * 40; tries++)
		{
			var point = new Vector2((float)((random.NextDouble() * 2d) - 1d) * (half - 20f),
				(float)((random.NextDouble() * 2d) - 1d) * (half - 20f));
			if (DistanceToNetwork(network, point) < 42f || NearExit(network, point, 28f)
				|| (playable && (point.DistanceTo(BarracksSiteFor(half)) < 50f || point.DistanceTo(BaseSiteFor(half)) < 60f
					|| (MathF.Abs(point.Y - network.Basin.Y) < 50f && MathF.Abs(point.X) < 40f))))
			{
				continue;
			}

			bool apart = true;
			foreach (Vector2 other in placed)
			{
				apart &= other.DistanceTo(point) > 60f;
			}

			if (!apart)
			{
				continue;
			}

			float start = session.Document.Terrain.Sample(point.X, point.Y);
			session.BeginStroke(point.X, point.Y, lower: false);
			result.Dabs++;
			result.Dabs += DwellUntil(session, point, h => h >= start + 6f, 80);
			session.EndStroke();
			result.Strokes++;
			placed.Add(point);
			network.Buttes.Add(point);
		}
	}

	// ---- a round's pieces and the cover ------------------------------------------------------

	private static void Furnish(MapEditSession session, Random random, Result result)
	{
		Network network = result.Network;
		HeightField field = session.Document.Terrain;
		float half = MapLimits.FieldHalf(field.Width);
		bool large = field.Width == MapLimits.LargeTerrainSamples;
		int floorCover = large ? LargeFloorCover : FloorCover;
		int maxCover = large ? LargeMaxCover : MaxCover;

		// The sites as far out for the field's size; the base's pieces and the barracks' kept
		// where MapGenerator has them about their site.
		Vector2 barracks = BarracksSiteFor(half);
		Vector2 home = BaseSiteFor(half);

		// The sites made level first, as a person would with the Level brush before placing.
		Level(session, home, 40f, 0.85f, 3, result);
		Level(session, barracks, 40f, 0.8f, 3, result);

		var nodes = new List<Vector2>
		{
			network.Basin,
			PlateauNode(session, network, random, north: true, half, null),
			PlateauNode(session, network, random, north: false, half, null),
		};

		// On a large field two more, one on each plateau, 120 m or more from the others.
		for (int i = 0; large && nodes.Count < LargeNodes; i++)
		{
			nodes.Add(PlateauNode(session, network, random, north: (i & 1) == 0, half, nodes));
		}

		for (int i = 1; i < nodes.Count; i++)
		{
			Level(session, nodes[i], 16f, 0.8f, 3, result);
		}

		Place(session, PrefabSpecs.Barracks, barracks.X, barracks.Y, MathF.PI);
		Place(session, PrefabSpecs.SpawnLine, home.X - 12f, home.Y + 2f, 0f);
		Place(session, PrefabSpecs.WeaponLocker, home.X - 12f, home.Y + 8f, MathF.PI);
		Place(session, PrefabSpecs.VehicleKiosk, home.X + 16f, home.Y + 4f, MathF.PI);
		Place(session, PrefabSpecs.ResourceNode, nodes[0].X, nodes[0].Y, 0f);
		Place(session, PrefabSpecs.ResourceNode, nodes[1].X, nodes[1].Y, 0f,
			new[] { new MapParameter(PrefabSpecs.NodePerkKey, (int)Gdpyr.Sim.NodePerk.Drone) });
		for (int i = 2; i < nodes.Count; i++)
		{
			Place(session, PrefabSpecs.ResourceNode, nodes[i].X, nodes[i].Y, 0f);
		}

		Place(session, PrefabSpecs.StrategistAnchor, barracks.X - 30f, barracks.Y + 30f, 0f);
		Place(session, PrefabSpecs.HeavyGun, home.X - 2f, home.Y - 13f, MathF.PI);
		Place(session, PrefabSpecs.MortarLauncher, home.X - 22f, home.Y - 13f, MathF.PI);
		Place(session, PrefabSpecs.AmmoCan, home.X - 8f, home.Y + 8f, 0f);
		Place(session, PrefabSpecs.AmmoCan, home.X - 16f, home.Y + 8f, 0f);
		Place(session, PrefabSpecs.StructurePillbox, barracks.X - 12f, barracks.Y + 24f, MathF.PI);
		Place(session, PrefabSpecs.StructureSandbagWall, barracks.X - 20f, barracks.Y + 14f, MathF.PI * 0.5f);
		RimTower(session, network, random);

		var cover = new List<Vector2>();
		foreach (Vector2 node in nodes)
		{
			for (int i = 0; i < 4; i++)
			{
				TryCover(session, random, network, cover, i < 3 ? PrefabSpecs.CoverLowWall : PrefabSpecs.CoverBlock,
					node, 12f, 22f, maxCover, result);
			}
		}

		// Sporadic, on the canyon floors: a point of a canyon's line the seed picks, up to 4.5 m
		// either side of it, where the prefab tool takes it and 9 m from the next.
		var lines = new List<List<Vector2>> { network.Main };
		lines.AddRange(network.Sides);
		int onFloors = 0;
		for (int tries = 0; onFloors < floorCover && result.Cover < maxCover && tries < 2000; tries++)
		{
			List<Vector2> line = lines[random.Next(lines.Count)];
			int at = random.Next(2, line.Count - 2);
			Vector2 along = (line[at + 2] - line[at - 2]).Normalized();
			Vector2 point = line[at] + (new Vector2(-along.Y, along.X) * (((float)random.NextDouble() * 9f) - 4.5f));
			if (MathF.Abs(point.X) > half - 6f || MathF.Abs(point.Y) > half - 6f)
			{
				continue;
			}

			ushort prefab = random.NextDouble() < 0.65 ? PrefabSpecs.CoverLowWall : PrefabSpecs.CoverBlock;

			// A low wall across the canyon, give or take 30°: cover from fire along it, with the floor open beside it.
			float yaw = MathF.Atan2(along.X, along.Y) + ((float)(random.NextDouble() - 0.5) * MathF.PI / 3f);
			onFloors += TryCoverAt(session, network, cover, prefab, point, yaw, CoverSpacingMeters, maxCover, result) ? 1 : 0;
		}

		// Sporadic, on the plateau: anywhere the seed picks that is plateau ground, not a butte's
		// top and not the base, kept further apart, until the cover is all down.
		for (int tries = 0; result.Cover < maxCover && tries < 4000; tries++)
		{
			var point = new Vector2((float)((random.NextDouble() * 2d) - 1d) * (half - 6f),
				(float)((random.NextDouble() * 2d) - 1d) * (half - 6f));
			if (field.Sample(point.X, point.Y) < PlateauMeters - 8f || point.DistanceTo(home) < 30f
				|| network.Buttes.Exists(b => b.DistanceTo(point) < 20f))
			{
				continue;
			}

			ushort prefab = random.NextDouble() < 0.55 ? PrefabSpecs.CoverLowWall : PrefabSpecs.CoverBlock;
			TryCoverAt(session, network, cover, prefab, point, random.Next(24) * (MathF.PI / 12f), PlateauSpacingMeters, maxCover, result);
		}
	}

	/// <summary>
	/// A node on the plateau north or south of the canyon: away from it, the barracks' ring, the
	/// base and the side canyons, and 120 m or more from each of <paramref name="apart"/>.
	/// </summary>
	private static Vector2 PlateauNode(MapEditSession session, Network network, Random random, bool north, float fieldHalf,
		List<Vector2> apart)
	{
		float half = MapLimits.PlayHalf(session.Document.Terrain.Width) - 15f;
		Vector2 barracks = BarracksSiteFor(fieldHalf);
		Vector2 home = BaseSiteFor(fieldHalf);
		for (int tries = 0; tries < 20_000; tries++)
		{
			var point = new Vector2((float)((random.NextDouble() * 2d) - 1d) * half, (float)((random.NextDouble() * 2d) - 1d) * half);
			int at = ClosestIndex(network.Main, point.X);
			bool rightSide = north ? point.Y < network.Main[at].Y - 45f : point.Y > network.Main[at].Y + 45f;
			if (!rightSide || DistanceToNetwork(network, point) < 32f || NearExit(network, point, 24f)
				|| point.DistanceTo(barracks) < PrefabSpecs.BarracksDefendedRadiusMeters + 8f
				|| point.DistanceTo(home) < 55f || point.DistanceTo(network.Basin) < 50f
				|| (apart != null && apart.Exists(other => other.DistanceTo(point) < 120f)))
			{
				continue;
			}

			// Ground that is plateau, not a butte's side, where the node's pad with its 30° skirt
			// stays within 6 m of the disc: not near enough a wall to lay it back.
			float height = session.Document.Terrain.Sample(point.X, point.Y);
			if (MathF.Abs(height - PlateauMeters) > 5f
				|| !Local(session, session.Check(new PlacementRequest(PrefabSpecs.ResourceNode, point.X, point.Y, 0f)), 6f))
			{
				continue;
			}

			return point;
		}

		throw new InvalidOperationException($"no site for the {(north ? "north" : "south")} node");
	}

	/// <summary>
	/// A sniper tower north of the basin, as near the canyon as its pad lets it stand: the first
	/// spot, nearest first, whose pad and 30° skirt stay within 6 m of it — nearer, the skirt
	/// would fill the canyon below it.
	/// </summary>
	private static void RimTower(MapEditSession session, Network network, Random random)
	{
		for (float back = 26f; back <= 90f; back += 4f)
		{
			for (int tries = 0; tries < 12; tries++)
			{
				float x = network.Basin.X + (float)((random.NextDouble() * 60d) - 30d);
				int at = ClosestIndex(network.Main, x);
				var point = new Vector2(x, network.Main[at].Y - back);
				if (NearExit(network, point, 10f) || DistanceToNetwork(network, point) < back - 2f)
				{
					continue;
				}

				var request = new PlacementRequest(PrefabSpecs.StructureSniperTower, point.X, point.Y, 0f);
				if (Local(session, session.Check(request), 6f) && session.Place(request, out _).IsOk)
				{
					return;
				}
			}
		}
	}

	/// <summary>Whether a placement the prefab tool takes changes no ground further than <paramref name="slack"/> past its pad.</summary>
	private static bool Local(MapEditSession session, PlacementCheck check, float slack)
	{
		if (!check.IsOk)
		{
			return false;
		}

		if (!PrefabSpecs.TryGetPadArea(check.Object, out PadArea area) || check.Edit.Rect.IsEmpty)
		{
			return true;
		}

		SampleRect allowed = area.Bounds(session.Document.Terrain, TerrainConform.PadMarginMeters).Grown((int)MathF.Ceiling(slack));
		return allowed.Intersect(check.Edit.Rect) == check.Edit.Rect;
	}

	private static bool TryCover(MapEditSession session, Random random, Network network, List<Vector2> cover, ushort prefab,
		Vector2 centre, float near, float far, int maxCover, Result result)
	{
		for (int tries = 0; tries < 40; tries++)
		{
			float angle = (float)(random.NextDouble() * Math.Tau);
			float distance = near + ((float)random.NextDouble() * (far - near));
			var point = centre + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * distance);
			if (TryCoverAt(session, network, cover, prefab, point, random.Next(24) * (MathF.PI / 12f), CoverSpacingMeters, maxCover,
					result))
			{
				return true;
			}
		}

		return false;
	}

	private static bool TryCoverAt(MapEditSession session, Network network, List<Vector2> cover, ushort prefab, Vector2 point,
		float yaw, float spacing, int maxCover, Result result)
	{
		if (result.Cover >= maxCover || NearExit(network, point, 6f))
		{
			return false;
		}

		foreach (Vector2 other in cover)
		{
			if (other.DistanceTo(point) < spacing)
			{
				return false;
			}
		}

		// With the least-change flag: its pad meets the canyon's wall without laying it back (docs/LARGE_MAPS.md §5).
		PlacementCheck check = session.Place(new PlacementRequest(prefab, point.X, point.Y, yaw, 0f, null, MapObject.LeastChangeFlag),
			out _);
		if (!check.IsOk)
		{
			result.CoverRefused++;
			return false;
		}

		cover.Add(point);
		result.Cover++;
		return true;
	}

	private static void Place(MapEditSession session, ushort prefab, float x, float z, float yaw, MapParameter[] parameters = null)
	{
		PlacementCheck check = session.Place(new PlacementRequest(prefab, x, z, yaw, 0f, parameters), out _);
		if (!check.IsOk)
		{
			throw new InvalidOperationException($"the prefab tool refused {PrefabSpecs.Get(prefab).Name} at ({x}, {z}): {check}");
		}
	}

	// ---- strokes -------------------------------------------------------------------------------

	private static BrushSettings Preset(string name)
	{
		foreach (BrushPreset preset in TerrainBrush.Presets)
		{
			if (preset.Name == name)
			{
				return preset.Settings;
			}
		}

		throw new ArgumentException($"no brush preset '{name}'", nameof(name));
	}

	/// <summary>The button held still at (x, z) for <paramref name="dabs"/> dabs.</summary>
	private static int Dwell(MapEditSession session, float x, float z, int dabs)
	{
		for (int i = 0; i < dabs; i++)
		{
			session.StrokeTo(x, z, DabSeconds);
		}

		return dabs;
	}

	/// <summary>The button held still at a point until the ground under it passes the test, or <paramref name="most"/> dabs.</summary>
	private static int DwellUntil(MapEditSession session, Vector2 point, Func<float, bool> done, int most)
	{
		int dabs = 0;
		while (dabs < most && !done(session.Document.Terrain.Sample(point.X, point.Y)))
		{
			session.StrokeTo(point.X, point.Y, DabSeconds);
			dabs++;
		}

		return dabs;
	}

	/// <summary>
	/// The brush as set, lowered along a line, held at every second point until the ground is
	/// down to the floor <paramref name="floor"/> gives for that point; a stroke for each 90 m
	/// of line, so that no step kept for undo spans the field.
	/// </summary>
	private static void DigTo(MapEditSession session, List<Vector2> line, Func<int, float> floor, Result result)
	{
		const int PerStroke = 60;
		for (int from = 0; from < line.Count; from += PerStroke)
		{
			int to = Math.Min(line.Count, from + PerStroke + 1);
			session.BeginStroke(line[from].X, line[from].Y, lower: true);
			result.Dabs++;
			for (int i = from; i < to; i += 2)
			{
				float target = floor(i);
				result.Dabs += DwellUntil(session, line[i], h => h <= target + 0.05f, 200);
			}

			session.EndStroke();
			result.Strokes++;
		}
	}

	/// <summary>
	/// The brush as set (a level) along a line, begun at the point whose ground is nearest the
	/// floor — which is the height it levels to — then a dab a point from one end to the other, twice over.
	/// </summary>
	private static void LevelAlong(MapEditSession session, List<Vector2> line, Result result)
	{
		HeightField field = session.Document.Terrain;
		int start = 0;
		for (int i = 1; i < line.Count; i++)
		{
			if (MathF.Abs(field.Sample(line[i].X, line[i].Y) - FloorMeters) < MathF.Abs(field.Sample(line[start].X, line[start].Y) - FloorMeters))
			{
				start = i;
			}
		}

		for (int pass = 0; pass < 2; pass++)
		{
			session.BeginStroke(line[start].X, line[start].Y, lower: false);
			result.Dabs++;
			for (int i = 0; i < line.Count; i++)
			{
				session.StrokeTo(line[i].X, line[i].Y, DabSeconds);
				result.Dabs++;
			}

			session.EndStroke();
			result.Strokes++;
		}
	}

	/// <summary>The Level brush at a point, at a radius and core, full strength, for a few dabs: a site made level at the height under it.</summary>
	private static void Level(MapEditSession session, Vector2 at, float radius, float core, int dabs, Result result)
	{
		BrushSettings level = Preset("Level");
		level.RadiusMeters = radius;
		level.Core = core;
		level.Strength = 1f;
		session.Brush = level;
		session.BeginStroke(at.X, at.Y, lower: false);
		result.Dabs += 1 + Dwell(session, at.X, at.Y, dabs - 1);
		session.EndStroke();
		result.Strokes++;
	}

	/// <summary>The collider's faces steeper than the 40° that is walkable (LE-D23): how much cliff there is.</summary>
	public static int SteepFaces(HeightField field)
	{
		float limit = HeightField.Grade(MapLimits.WalkableSlopeDegrees);
		int steep = 0;
		for (int z = 0; z + 1 < field.Depth; z++)
		{
			for (int x = 0; x + 1 < field.Width; x++)
			{
				steep += (field.FaceGrade(x, z, false) > limit ? 1 : 0) + (field.FaceGrade(x, z, true) > limit ? 1 : 0);
			}
		}

		return steep;
	}

	// ---- geometry ------------------------------------------------------------------------------

	/// <summary><paramref name="direction"/> turned by <paramref name="angle"/> one way or the other: the way whose z has the sign of <paramref name="side"/>.</summary>
	private static Vector2 Toward(Vector2 direction, float angle, float side)
	{
		Vector2 one = direction.Rotated(angle);
		return MathF.Sign(one.Y) == MathF.Sign(side) ? one : direction.Rotated(-angle);
	}

	/// <summary>The index of the main line's point nearest in x: the line is a function of x.</summary>
	private static int ClosestIndex(List<Vector2> line, float x)
	{
		float first = line[0].X;
		float step = line.Count > 1 ? line[1].X - first : 1f;
		return Math.Clamp((int)MathF.Round((x - first) / step), 0, line.Count - 1);
	}

	private static float DistanceToNetwork(Network network, Vector2 point)
	{
		float nearest = DistanceTo(network.Main, point);
		foreach (List<Vector2> side in network.Sides)
		{
			nearest = MathF.Min(nearest, DistanceTo(side, point));
		}

		return nearest;
	}

	private static float DistanceTo(List<Vector2> line, Vector2 point)
	{
		float nearest = float.MaxValue;
		foreach (Vector2 each in line)
		{
			nearest = MathF.Min(nearest, each.DistanceSquaredTo(point));
		}

		return MathF.Sqrt(nearest);
	}

	/// <summary>How far a point is from the segment between two others.</summary>
	private static float SegmentDistance(Vector2 from, Vector2 to, Vector2 point)
	{
		Vector2 along = to - from;
		float t = Math.Clamp((point - from).Dot(along) / along.LengthSquared(), 0f, 1f);
		return (from + (along * t)).DistanceTo(point);
	}

	/// <summary>Whether a point is within <paramref name="reach"/> of an exit's centreline.</summary>
	private static bool NearExit(Network network, Vector2 point, float reach)
	{
		foreach ((Vector2 foot, Vector2 top) in network.Exits)
		{
			if (SegmentDistance(foot, top, point) < reach + (ExitWidthMeters * 0.5f))
			{
				return true;
			}
		}

		return false;
	}

	private static float Mean(HeightField field)
	{
		double sum = 0d;
		foreach (float h in field.Heights)
		{
			sum += h;
		}

		return (float)(sum / field.Heights.Length);
	}

	/// <summary>Seeded value noise on a lattice of <c>cells</c> over the unit square, from −1 to 1, smoothstepped between knots.</summary>
	private sealed class ValueNoise
	{
		private readonly int _cells;
		private readonly float[] _knots;

		public ValueNoise(Random random, int cells)
		{
			_cells = cells;
			_knots = new float[(cells + 2) * (cells + 2)];
			for (int i = 0; i < _knots.Length; i++)
			{
				_knots[i] = (float)((random.NextDouble() * 2d) - 1d);
			}
		}

		public float At(float u, float v)
		{
			float fx = Math.Clamp(u, 0f, 1f) * _cells;
			float fz = Math.Clamp(v, 0f, 1f) * _cells;
			int lx = Math.Min((int)fx, _cells);
			int lz = Math.Min((int)fz, _cells);
			float sx = Smooth(fx - lx);
			float sz = Smooth(fz - lz);
			int i = (lz * (_cells + 2)) + lx;
			float near = _knots[i] + ((_knots[i + 1] - _knots[i]) * sx);
			float far = _knots[i + _cells + 2] + ((_knots[i + _cells + 3] - _knots[i + _cells + 2]) * sx);
			return near + ((far - near) * sz);
		}

		private static float Smooth(float t) => t * t * (3f - (2f * t));
	}
}
