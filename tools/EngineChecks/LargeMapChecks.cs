using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Gdpyr.Core;
using Gdpyr.Level;
using Gdpyr.Rts;
using Gdpyr.Sim.Level;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// What a larger field costs the engine (docs/LARGE_MAPS.md §3): the game's own terrain
/// node built from a field of any odd size, its collider entered in the physics space, rays
/// against it, and the navigation bake, as the one region a round bakes now and as tiles.
/// Run headless by <c>scripts/large-map-checks.sh</c> as the main scene of a copy of the tree;
/// not part of the game.
///
/// <list type="bullet">
/// <item><c>LARGE_FILE</c>, <c>LARGE_SAMPLES</c>: little-endian int16 heights at 1/256 m, a
/// side of samples 1 m apart (<c>gdpyr-map canyon-terrain</c>).</item>
/// <item><c>LARGE_COLLIDER</c>: <c>trimesh</c>, the game's (a <c>ConcavePolygonShape3D</c>
/// for each 16 × 16 cells), or <c>heightmap</c>, a <c>HeightMapShape3D</c> for each.</item>
/// <item><c>LARGE_DRAW</c>: 1 builds the meshes as a client does (headless: their arrays,
/// not the GPU's copy).</item>
/// <item><c>LARGE_BAKE</c>: any of <c>single</c> and <c>tiles</c>, comma-separated;
/// <c>LARGE_TILE</c> the tile's side [m] (128).</item>
/// </list>
///
/// One <c>[large] measured …</c> line a measure, <c>[large] PASS</c> or <c>FAIL</c> a fact;
/// the process exits with the number of facts that failed.
/// </summary>
public partial class LargeMapChecks : Node3D
{
	private const float BorderMeters = 2f;
	private const int DownRays = 20_000;
	private const int LongRays = 2_000;
	private const float LongRayMeters = 300f;
	private const int PathPairs = 200;

	private IEnumerator<bool> _run;
	private int _failures;
	private readonly Dictionary<int, List<(Vector3 From, Vector3 To, Vector3 End)>> _singlePaths = new();
	private HeightField _field;
	private string _collider;

	public override void _Ready()
	{
		_run = Run();
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = _run.MoveNext();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[large] FAIL the check threw: {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			SetPhysicsProcess(false);
			GD.Print($"[large] done: {_failures} facts failed");
			GetTree().Quit(_failures);
		}
	}

	private IEnumerator<bool> Run()
	{
		string file = System.Environment.GetEnvironmentVariable("LARGE_FILE");
		int samples = int.Parse(System.Environment.GetEnvironmentVariable("LARGE_SAMPLES") ?? "241");
		_collider = System.Environment.GetEnvironmentVariable("LARGE_COLLIDER") ?? "trimesh";
		bool draws = System.Environment.GetEnvironmentVariable("LARGE_DRAW") == "1";
		string bakes = System.Environment.GetEnvironmentVariable("LARGE_BAKE") ?? string.Empty;
		float tile = float.Parse(System.Environment.GetEnvironmentVariable("LARGE_TILE") ?? "128",
			System.Globalization.CultureInfo.InvariantCulture);
		string name = $"{samples - 1} m";

		long rssStart = Rss();
		byte[] bytes = File.ReadAllBytes(file);
		short[] heights = MemoryMarshal.Cast<byte, short>(bytes).ToArray();
		_field = HeightField.FromSamples(heights, samples, samples);
		var document = new MapDocument(_field);
		MapBands bands = MapBands.NewMap;
		bands.WaterLevel = MapLimits.MinHeightSample;
		document.Bands = bands;
		long cells = (long)(samples - 1) * (samples - 1);
		Measured(name, $"field {samples} x {samples} samples, {cells:N0} cells, {2 * cells:N0} triangles; RSS {Mb(rssStart)} MB before");
		yield return true;

		// The collider, and the meshes if drawn: built, then entered in the tree (the physics space's copy).
		long start = Stopwatch.GetTimestamp();
		Node3D ground;
		int shapes;
		if (_collider == "heightmap")
		{
			ground = HeightmapCollider(_field, out shapes);
			if (draws)
			{
				GD.Print("[large] the heightmap collider is built alone: LARGE_DRAW is the trimesh node's");
			}
		}
		else
		{
			var terrain = new TerrainNode { Name = "Terrain" };
			terrain.Build(document, draws);
			terrain.AddToGroup("navmesh");
			ground = terrain;
			shapes = terrain.ShapeCount;
		}

		double built = Ms(start);
		start = Stopwatch.GetTimestamp();
		AddChild(ground);
		double entered = Ms(start);
		yield return true;
		yield return true;
		long rssBuilt = Rss();
		Measured(name, $"{_collider} collider, {shapes:N0} shapes{(draws && _collider != "heightmap" ? " and meshes" : string.Empty)}: "
			+ $"built in {built:0} ms, entered in {entered:0} ms; RSS {Mb(rssBuilt)} MB, {Mb(rssBuilt - rssStart)} MB for the ground");

		// Rays straight down at random points, against the field's own Sample; then long level rays a body high.
		PhysicsDirectSpaceState3D space = GetWorld3D().DirectSpaceState;
		var random = new Random(17);
		float half = (samples - 1) * 0.5f - 1f;
		int missed = 0;
		float worst = 0f;
		start = Stopwatch.GetTimestamp();
		for (int i = 0; i < DownRays; i++)
		{
			float x = (float)((random.NextDouble() * 2d * half) - half);
			float z = (float)((random.NextDouble() * 2d * half) - half);
			var query = PhysicsRayQueryParameters3D.Create(new Vector3(x, 100f, z), new Vector3(x, -30f, z), CollisionLayers.World);
			Godot.Collections.Dictionary hit = space.IntersectRay(query);
			if (hit.Count == 0)
			{
				missed++;
				continue;
			}

			worst = MathF.Max(worst, MathF.Abs(((Vector3)hit["position"]).Y - _field.Sample(x, z)));
		}

		double down = Ms(start) * 1000d / DownRays;
		Fact(name, missed == 0 && worst < 0.02f, $"{DownRays:N0} rays straight down: {missed} missed; worst {worst * 100f:0.00} cm off Sample");
		int blocked = 0;
		start = Stopwatch.GetTimestamp();
		for (int i = 0; i < LongRays; i++)
		{
			float x = (float)((random.NextDouble() * 2d * half) - half);
			float z = (float)((random.NextDouble() * 2d * half) - half);
			float heading = (float)(random.NextDouble() * Math.Tau);
			var from = new Vector3(x, _field.Sample(x, z) + 1.6f, z);
			Vector3 to = from + (new Vector3(MathF.Cos(heading), 0f, MathF.Sin(heading)) * LongRayMeters);
			var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.World);
			blocked += space.IntersectRay(query).Count > 0 ? 1 : 0;
		}

		double level = Ms(start) * 1000d / LongRays;
		Measured(name, $"rays: {down:0.0} µs straight down, {level:0.0} µs {LongRayMeters:0} m level a body high ({100 * blocked / LongRays} % stopped)");
		yield return true;

		foreach (string bake in bakes.Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			IEnumerator<bool> part = bake == "single" ? Single(name) : Tiles(name, tile);
			while (part.MoveNext())
			{
				yield return true;
			}
		}
	}

	/// <summary>The bake as a round has it: one region over the whole field, from every chunk's triangles.</summary>
	private IEnumerator<bool> Single(string name)
	{
		long rss = Rss();
		long start = Stopwatch.GetTimestamp();
		NavigationMesh mesh = Configured(Bounds(_field.Bounds));
		var source = new NavigationMeshSourceGeometryData3D();
		Add(source, 0, 0, ChunksAcross - 1, ChunksAcross - 1);
		double parsed = Ms(start);
		start = Stopwatch.GetTimestamp();
		NavigationServer3D.BakeFromSourceGeometryData(mesh, source);
		double baked = Ms(start);
		long rssAfter = Rss();
		int vertices = mesh.GetVertices().Length;
		Fact(name, vertices > 0, $"one region: source {parsed:0} ms, bake {baked:0} ms; {vertices:N0} vertices, "
			+ $"{mesh.GetPolygonCount():N0} polygons; RSS {Mb(rss)} → {Mb(rssAfter)} MB, peak {Mb(Peak())} MB");
		yield return true;
		if (vertices == 0)
		{
			yield break;
		}

		var region = new NavigationRegion3D { Name = "Single", NavigationMesh = mesh };
		AddChild(region);
		IEnumerator<bool> paths = Paths(name, "one region");
		while (paths.MoveNext())
		{
			yield return true;
		}

		region.QueueFree();
		yield return true;
		yield return true;
	}

	/// <summary>
	/// Tiles <paramref name="tile"/> m a side, each baked from the chunks it reaches with a
	/// <see cref="BorderMeters"/> border, as regions of the same map, which joins them at
	/// their edges.
	/// </summary>
	private IEnumerator<bool> Tiles(string name, float tile)
	{
		long rss = Rss();
		int cellsAcross = _field.Width - 1;
		int across = (int)MathF.Ceiling(cellsAcross / tile);
		var regions = new List<NavigationRegion3D>();
		double sourceMs = 0d, bakeMs = 0d, slowest = 0d;
		long vertices = 0, polygons = 0;
		int empty = 0;
		for (int tz = 0; tz < across; tz++)
		{
			for (int tx = 0; tx < across; tx++)
			{
				int minX = (int)(tx * tile), minZ = (int)(tz * tile);
				int maxX = Math.Min(cellsAcross, (int)((tx + 1) * tile)), maxZ = Math.Min(cellsAcross, (int)((tz + 1) * tile));
				long start = Stopwatch.GetTimestamp();
				var bounds = new SampleRect(minX, minZ, maxX, maxZ);
				NavigationMesh mesh = Configured(Bounds(bounds), BorderMeters);
				var source = new NavigationMeshSourceGeometryData3D();
				int reach = (int)MathF.Ceiling(BorderMeters + 1f);
				Add(source, Math.Max(0, (minX - reach) / TerrainNode.ChunkCells), Math.Max(0, (minZ - reach) / TerrainNode.ChunkCells),
					Math.Min(ChunksAcross - 1, (maxX + reach) / TerrainNode.ChunkCells), Math.Min(ChunksAcross - 1, (maxZ + reach) / TerrainNode.ChunkCells));
				double s = Ms(start);
				start = Stopwatch.GetTimestamp();
				NavigationServer3D.BakeFromSourceGeometryData(mesh, source);
				double b = Ms(start);
				sourceMs += s;
				bakeMs += b;
				slowest = Math.Max(slowest, s + b);
				int v = mesh.GetVertices().Length;
				vertices += v;
				polygons += mesh.GetPolygonCount();
				empty += v == 0 ? 1 : 0;
				var region = new NavigationRegion3D { Name = $"Tile_{tx}_{tz}", NavigationMesh = mesh };
				AddChild(region);
				regions.Add(region);
			}

			yield return true;
		}

		int count = across * across;
		Fact(name, empty == 0, $"{count} tiles of {tile:0} m: source {sourceMs:0} ms, bake {bakeMs:0} ms in all, slowest tile {slowest:0} ms; "
			+ $"{vertices:N0} vertices, {polygons:N0} polygons; {empty} empty; RSS {Mb(rss)} → {Mb(Rss())} MB, peak {Mb(Peak())} MB");
		IEnumerator<bool> paths = Paths(name, $"{count} tiles");
		while (paths.MoveNext())
		{
			yield return true;
		}

		foreach (NavigationRegion3D region in regions)
		{
			region.QueueFree();
		}

		yield return true;
		yield return true;
	}

	/// <summary>
	/// Paths between the same seeded pairs of walkable points, whatever the regions: how many
	/// end where they were asked to, and what a query costs. The canyon's buttes and its floor
	/// away from a way up are not reached from everywhere, so the count is compared, not held to all.
	/// </summary>
	private IEnumerator<bool> Paths(string name, string regions)
	{
		// The map takes its regions at a sync of its own, which may run over several frames:
		// wait for two iterations after the one the regions were added in.
		// The first iteration to end may have begun before the last region was added; the second
		// began after, and is the whole cost of taking them all.
		Rid map = GetWorld3D().NavigationMap;
		long iteration = NavigationServer3D.MapGetIterationId(map);
		long synced = Stopwatch.GetTimestamp();
		int frames = 0;
		double first = double.NaN;
		while (NavigationServer3D.MapGetIterationId(map) < iteration + 2 && frames < 18_000)
		{
			if (double.IsNaN(first) && NavigationServer3D.MapGetIterationId(map) > iteration)
			{
				first = Ms(synced);
			}

			frames++;
			yield return true;
		}

		double total = Ms(synced);
		Measured(name, $"{regions}: the map synced in {frames} frames, {total:0} ms: the first iteration ended at {first:0} ms, "
			+ $"the next, all of it after the regions were in, took {total - first:0} ms");

		// Each pair asked twice: at the search limit a unit's NavigationAgent3D and the editor's deep
		// check use (the engine's default), and with none.
		int defaultLimit = new NavigationPathQueryParameters3D().PathSearchMaxPolygons;
		foreach (int limit in new[] { defaultLimit, 0 })
		{
			int empty = 0;
			float longestPath = 0f;
			var random = new Random(23);
			float half = (_field.Width - 1) * 0.5f - 4f;
			int reached = 0, asked = 0;
			double longest = 0d;
			var ends = new List<(Vector3 From, Vector3 To, Vector3 End)>();
			var query = new NavigationPathQueryParameters3D { Map = map, PathSearchMaxPolygons = limit };
			var result = new NavigationPathQueryResult3D();
			long start = Stopwatch.GetTimestamp();
			while (asked < PathPairs)
			{
				Vector3 from = Walkable(random, half);
				Vector3 to = Walkable(random, half);
				if (from.DistanceTo(to) < (_field.Width - 1) * 0.25f)
				{
					continue;
				}

				asked++;
				query.StartPosition = from;
				query.TargetPosition = to;
				long one = Stopwatch.GetTimestamp();
				NavigationServer3D.QueryPath(query, result);
				Vector3[] path = result.Path;
				longest = Math.Max(longest, Ms(one));
				empty += path.Length == 0 ? 1 : 0;
				float length = 0f;
				for (int i = 1; i < path.Length; i++)
				{
					length += path[i].DistanceTo(path[i - 1]);
				}

				longestPath = MathF.Max(longestPath, length);
				ends.Add((from, to, path.Length > 0 ? path[^1] : new Vector3(float.NaN, 0f, 0f)));
				if (Reached(ends[^1]))
				{
					reached++;
				}
			}

			string searched = limit > 0 ? $"searching at most {limit:N0} polygons" : "searching without a limit";
			Measured(name, $"{regions}, {searched}: {reached} of {PathPairs} paths, each over a quarter of the field or longer, end at their target; "
				+ $"{empty} empty; the longest {longestPath:0} m; {Ms(start) / PathPairs:0.00} ms a query on average, {longest:0.0} ms the slowest");

			// The pairs whose answer differs from the one region's, and how far each end is from a tile's edge.
			if (!_singlePaths.TryGetValue(limit, out List<(Vector3 From, Vector3 To, Vector3 End)> single))
			{
				_singlePaths[limit] = ends;
				yield return true;
				continue;
			}

			int differ = 0;
			for (int i = 0; i < ends.Count; i++)
			{
				if (Reached(ends[i]) != Reached(single[i]))
				{
					differ++;
					Measured(name, $"{regions}, {searched}: pair {i} from {Plan(ends[i].From)} to {Plan(ends[i].To)} is "
						+ $"{(Reached(ends[i]) ? "reached" : "not reached")} here, {(Reached(single[i]) ? "reached" : "not reached")} "
						+ $"by one region; here its path ends at {Plan(ends[i].End)}, {Seam(ends[i].End):0.0} m from a tile's edge");
				}
			}

			Measured(name, $"{regions}, {searched}: {differ} of {PathPairs} pairs answered otherwise than by one region");
			yield return true;
		}
	}

	private static bool Reached((Vector3 From, Vector3 To, Vector3 End) pair) =>
		float.IsFinite(pair.End.X) && new Vector2(pair.End.X - pair.To.X, pair.End.Z - pair.To.Z).Length() < 1.5f;

	private static string Plan(Vector3 at) => $"({at.X:0.0}, {at.Y:0.0}, {at.Z:0.0})";

	/// <summary>How far a point is from the nearest tile edge, in plan [m].</summary>
	private float Seam(Vector3 at)
	{
		float tile = float.Parse(System.Environment.GetEnvironmentVariable("LARGE_TILE") ?? "128",
			System.Globalization.CultureInfo.InvariantCulture);
		float x = at.X - _field.OriginX, z = at.Z - _field.OriginZ;
		float dx = MathF.Abs(x - (MathF.Round(x / tile) * tile));
		float dz = MathF.Abs(z - (MathF.Round(z / tile) * tile));
		return MathF.Min(dx, dz);
	}

	private Vector3 Walkable(Random random, float half)
	{
		while (true)
		{
			float x = (float)((random.NextDouble() * 2d * half) - half);
			float z = (float)((random.NextDouble() * 2d * half) - half);
			int sx = (int)MathF.Round(x - _field.OriginX), sz = (int)MathF.Round(z - _field.OriginZ);
			if (_field.SlopeDegrees(sx, sz) < 15f)
			{
				return new Vector3(x, _field.Sample(x, z), z);
			}
		}
	}

	private int ChunksAcross => (_field.Width - 1) / TerrainNode.ChunkCells;

	private void Add(NavigationMeshSourceGeometryData3D source, int minX, int minZ, int maxX, int maxZ)
	{
		for (int cz = minZ; cz <= maxZ; cz++)
		{
			for (int cx = minX; cx <= maxX; cx++)
			{
				source.AddFaces(TerrainNode.ChunkFaces(_field, cx, cz), Transform3D.Identity);
			}
		}
	}

	private Aabb Bounds(in SampleRect samples) => new(
		new Vector3(_field.WorldX(samples.MinX), MapLimits.MinHeightMeters - 2f, _field.WorldZ(samples.MinZ)),
		new Vector3(samples.MaxX - samples.MinX, MapLimits.MaxHeightMeters - MapLimits.MinHeightMeters + 44f, samples.MaxZ - samples.MinZ));

	/// <summary>The round's bake settings (<c>UnitManager.ConfigureBake</c>, a data map), over <paramref name="bounds"/>.</summary>
	private static NavigationMesh Configured(Aabb bounds, float border = 0f)
	{
		var mesh = new NavigationMesh();
		UnitManager.ConfigureBake(mesh, true, float.NegativeInfinity);
		mesh.FilterBakingAabb = border > 0f ? bounds.Grow(border) : bounds;
		mesh.BorderSize = border;
		return mesh;
	}

	/// <summary>A <see cref="HeightMapShape3D"/> for each 16 × 16 cells, where the game has a trimesh.</summary>
	private static Node3D HeightmapCollider(HeightField field, out int shapes)
	{
		var body = new StaticBody3D { Name = "Heightmap", CollisionLayer = CollisionLayers.World, CollisionMask = 0 };
		body.AddToGroup("navmesh");
		const int Side = TerrainNode.ChunkCells + 1;
		int across = (field.Width - 1) / TerrainNode.ChunkCells;
		shapes = 0;
		for (int cz = 0; cz < across; cz++)
		{
			for (int cx = 0; cx < across; cx++)
			{
				var data = new float[Side * Side];
				for (int z = 0; z < Side; z++)
				{
					for (int x = 0; x < Side; x++)
					{
						data[(z * Side) + x] = field[(cx * TerrainNode.ChunkCells) + x, (cz * TerrainNode.ChunkCells) + z];
					}
				}

				var shape = new HeightMapShape3D { MapWidth = Side, MapDepth = Side, MapData = data };
				float x0 = field.WorldX(cx * TerrainNode.ChunkCells) + (TerrainNode.ChunkCells * 0.5f);
				float z0 = field.WorldZ(cz * TerrainNode.ChunkCells) + (TerrainNode.ChunkCells * 0.5f);
				body.AddChild(new CollisionShape3D { Shape = shape, Position = new Vector3(x0, 0f, z0) });
				shapes++;
			}
		}

		return body;
	}

	private void Fact(string name, bool ok, string what)
	{
		GD.Print($"[large] {(ok ? "PASS" : "FAIL")} {name}: {what}");
		_failures += ok ? 0 : 1;
	}

	private static void Measured(string name, string what) => GD.Print($"[large] measured {name}: {what}");

	private static double Ms(long since) => (Stopwatch.GetTimestamp() - since) * 1000d / Stopwatch.Frequency;

	private static long Mb(long kb) => kb / 1024;

	private static long Rss() => Status("VmRSS:");

	private static long Peak() => Status("VmHWM:");

	/// <summary>A line of /proc/self/status [kB]; 0 where there is none.</summary>
	private static long Status(string key)
	{
		foreach (string line in File.ReadLines("/proc/self/status"))
		{
			if (line.StartsWith(key, StringComparison.Ordinal))
			{
				return long.Parse(line[key.Length..].Trim().Split(' ')[0]);
			}
		}

		return 0;
	}
}
