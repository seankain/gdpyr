using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Gdpyr.AgentClient;

namespace Gdpyr.Playtest;

/// <summary>
/// <c>gdpyr-playtest</c>: run a scenario against a headless server and say
/// whether its claims held (docs/AGENT_API.md §9).
///
/// The whole CI contract is three things: a deterministic exit code, a
/// machine-readable summary on <c>--json</c>, and a trace file that replays.
/// That is what makes it usable from an agent loop — a coding agent with no Godot
/// knowledge adds a scenario file, runs it, and gets back a failed assertion with
/// the tick it failed on.
///
/// Exit codes: <c>0</c> every claim held · <c>1</c> a claim failed · <c>2</c> the
/// harness could not run the scenario.
/// </summary>
public static class Program
{
	private const int ExitPassed = 0;
	private const int ExitFailed = 1;
	private const int ExitHarness = 2;

	public static async Task<int> Main(string[] args)
	{
		var scenarios = new List<string>();
		string godot = Environment.GetEnvironmentVariable("GODOT") ?? "godot";
		string project = Directory.GetCurrentDirectory();
		string traceDirectory = Path.Combine("build", "playtest");
		string token = null;
		string host = "127.0.0.1";
		int port = 7900;
		int gamePort = 7777;
		bool attach = false;
		bool json = false;
		string botAi = null;
		string botKits = null;
		string unitAutonomy = null;
		string unitPacing = null;

		for (int i = 0; i < args.Length; i++)
		{
			switch (args[i])
			{
				case "--godot" when i + 1 < args.Length: godot = args[++i]; break;
				case "--project" when i + 1 < args.Length: project = args[++i]; break;
				case "--trace-dir" when i + 1 < args.Length: traceDirectory = args[++i]; break;
				case "--host" when i + 1 < args.Length: host = args[++i]; break;
				case "--port" when i + 1 < args.Length: port = int.Parse(args[++i]); break;
				case "--game-port" when i + 1 < args.Length: gamePort = int.Parse(args[++i]); break;
				case "--token" when i + 1 < args.Length: token = args[++i]; break;
				case "--bot-ai" when i + 1 < args.Length: botAi = args[++i]; break;
				case "--bot-kits" when i + 1 < args.Length: botKits = args[++i]; break;
				case "--unit-autonomy" when i + 1 < args.Length: unitAutonomy = args[++i]; break;
				case "--unit-pacing" when i + 1 < args.Length: unitPacing = args[++i]; break;
				case "--attach": attach = true; break;
				case "--json": json = true; break;
				case "--help":
				case "-h":
					Console.WriteLine(Usage);
					return ExitPassed;
				default:
					if (args[i].StartsWith("-", StringComparison.Ordinal))
					{
						Console.Error.WriteLine($"gdpyr-playtest: unrecognized argument '{args[i]}'");
						Console.Error.WriteLine(Usage);
						return ExitHarness;
					}

					scenarios.Add(args[i]);
					break;
			}
		}

		if (scenarios.Count == 0)
		{
			Console.Error.WriteLine("gdpyr-playtest: name at least one scenario file");
			Console.Error.WriteLine(Usage);
			return ExitHarness;
		}

		var results = new List<ScenarioResult>();
		int exit = ExitPassed;

		foreach (string path in scenarios)
		{
			ScenarioResult result;
			try
			{
				Scenario scenario = Scenario.Load(path);
				result = await RunAsync(scenario, godot, project, host, port, gamePort, token, attach,
					traceDirectory, botAi, botKits, unitAutonomy, unitPacing).ConfigureAwait(false);
			}
			catch (ScenarioException error)
			{
				result = new ScenarioResult { Error = error.Message };
				result.Scenario = new Scenario { Name = Path.GetFileNameWithoutExtension(path) };
			}
			catch (Exception error)
			{
				result = new ScenarioResult { Error = error.Message };
				result.Scenario = new Scenario { Name = Path.GetFileNameWithoutExtension(path) };
			}

			results.Add(result);

			if (result.Error != null)
			{
				exit = ExitHarness;
			}
			else if (!result.Passed && exit == ExitPassed)
			{
				exit = ExitFailed;
			}

			if (!json)
			{
				Report(result, traceDirectory);
			}
		}

		if (json)
		{
			Console.WriteLine(Json(results, traceDirectory));
		}

		return exit;
	}

	private static async Task<ScenarioResult> RunAsync(Scenario scenario, string godot, string project,
		string host, int port, int gamePort, string token, bool attach, string traceDirectory, string botAi,
		string botKits, string unitAutonomy, string unitPacing)
	{
		ServerProcess server = null;

		// The command line wins over the scenario, so one file's claims can be checked
		// against either bot AI, and with the units' tactics on or off.
		string wanted = botAi ?? scenario.BotAi;
		string wantedKits = botKits ?? scenario.BotKits;
		string wantedAutonomy = unitAutonomy ?? scenario.UnitAutonomy;
		string wantedPacing = unitPacing ?? scenario.UnitPacing;
		try
		{
			if (!attach)
			{
				Directory.CreateDirectory(traceDirectory);
				server = await ServerProcess.StartAsync(godot, project, port, gamePort, scenario.GroundBots,
					scenario.StrategistBots,
					Path.Combine(traceDirectory, $"server-{port}.log"), wanted, wantedAutonomy, wantedKits, scenario.Map,
					wantedPacing).ConfigureAwait(false);
			}

			// The extras, so a scenario can read observation.weapon.reserve (docs/LOADOUT.md §9).
			using GdpyrConnection connection = await GdpyrConnection.ConnectAsync(host, port, token, extras: true)
				.ConfigureAwait(false);

			// A claim about one bot AI checked against the other is not a result about
			// either: said, rather than run (docs/HTN_BOTS.md §6, H6).
			if (wanted != null && connection.BotAi != wanted)
			{
				return new ScenarioResult
				{
					Scenario = scenario,
					BotAi = connection.BotAi,
					Error = $"this server's bots decide with {connection.BotAi}, and the run asks for {wanted}",
				};
			}

			// A scenario that names its map is checked against the map the server says it plays
			// (docs/LEVEL_EDITOR.md §9.6): a claim about the hills played on the greybox is not one.
			// A map that is not the catalog's has no id to say — one's own, which a scenario names as
			// --map takes it, by its name in the library (§9.5) — and is held to its name instead.
			bool playsIt = string.IsNullOrEmpty(connection.MapId)
				? connection.MapName == scenario.Map
				: connection.MapId == scenario.Map;
			if (scenario.Map != null && !playsIt)
			{
				string plays = connection.MapId == null ? "(not said)"
					: connection.MapId.Length > 0 ? connection.MapId
					: connection.MapName;
				return new ScenarioResult
				{
					Scenario = scenario,
					BotAi = connection.BotAi,
					Error = $"this server plays map '{plays}', and the scenario names '{scenario.Map}'",
				};
			}

			// Likewise a claim about one bot kit against a server whose bots carry the other
			// (docs/LOADOUT.md §8).
			if (wantedKits != null && connection.BotKits != wantedKits)
			{
				return new ScenarioResult
				{
					Scenario = scenario,
					BotAi = connection.BotAi,
					BotKits = connection.BotKits,
					Error = $"this server's ground bots carry {connection.BotKits} kits, and the run asks for {wantedKits}",
				};
			}

			// Likewise a claim about the tactics against a server whose units start without
			// them, or the other way round (docs/TACTICS.md §5.9).
			if (wantedAutonomy != null && connection.UnitAutonomy != wantedAutonomy)
			{
				return new ScenarioResult
				{
					Scenario = scenario,
					BotAi = connection.BotAi,
					UnitAutonomy = connection.UnitAutonomy,
					Error = $"this server's new units start with micro-autonomy {connection.UnitAutonomy},"
						+ $" and the run asks for {wantedAutonomy}",
				};
			}

			// Likewise a claim about the engagement pacing against a server running the other
			// (docs/ENGAGEMENT.md §5).
			if (wantedPacing != null && connection.UnitPacing != wantedPacing)
			{
				return new ScenarioResult
				{
					Scenario = scenario,
					BotAi = connection.BotAi,
					UnitAutonomy = connection.UnitAutonomy,
					UnitPacing = connection.UnitPacing,
					Error = $"this server's units pace their fire {connection.UnitPacing},"
						+ $" and the run asks for {wantedPacing}",
				};
			}

			var runner = new Runner(connection, traceDirectory);
			return await runner.RunAsync(scenario).ConfigureAwait(false);
		}
		finally
		{
			server?.Dispose();
		}
	}

	// ---- output ------------------------------------------------------------

	private static void Report(ScenarioResult result, string traceDirectory)
	{
		string name = result.Scenario?.Name ?? "scenario";
		string dots = new('.', Math.Max(2, 34 - name.Length));

		if (result.Error != null)
		{
			Console.WriteLine($"{name} {dots} ERROR");
			Console.WriteLine($"  {result.Error}");
			return;
		}

		double simSeconds = result.Ticks / 60d;
		Console.WriteLine($"{name} {dots} {(result.Passed ? "PASS" : "FAIL")}"
			+ $"  ({result.Ticks:N0} ticks, {simSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s sim,"
			+ $" {result.WallSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s wall,"
			+ $" {result.Episodes.Count} seed{(result.Episodes.Count == 1 ? string.Empty : "s")},"
			+ $" bot ai {result.BotAi}, bot kits {result.BotKits}, unit autonomy {result.UnitAutonomy},"
			+ $" unit pacing {result.UnitPacing})");

		foreach (AssertionResult assertion in result.Assertions)
		{
			string claim = assertion.Assertion.ToString();
			string pad = new(' ', Math.Max(1, 44 - claim.Length));

			if (assertion.Error != null)
			{
				Console.WriteLine($"  {claim}{pad}{assertion.Error}");
				continue;
			}

			Console.WriteLine($"  {claim}{pad}{assertion.Observed}"
				+ (assertion.Passed ? "  ok" : $"  FAILED at tick {assertion.Tick} (seed {assertion.Seed})"));
		}

		if (!result.Passed)
		{
			Console.WriteLine($"  traces: {traceDirectory}");
		}
	}

	private static string Json(List<ScenarioResult> results, string traceDirectory)
	{
		var buffer = new ArrayBufferWriter<byte>(4096);
		using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
		{
			writer.WriteStartObject();
			writer.WriteString("trace_dir", traceDirectory);
			writer.WriteStartArray("scenarios");

			foreach (ScenarioResult result in results)
			{
				writer.WriteStartObject();
				writer.WriteString("name", result.Scenario?.Name ?? "scenario");
				writer.WriteBoolean("passed", result.Passed);
				writer.WriteNumber("ticks", result.Ticks);
				writer.WriteNumber("wall_seconds", Math.Round(result.WallSeconds, 3));
				if (result.BotAi != null)
				{
					writer.WriteString("bot_ai", result.BotAi);
				}

				if (result.BotKits != null)
				{
					writer.WriteString("bot_kits", result.BotKits);
				}

				if (result.UnitAutonomy != null)
				{
					writer.WriteString("unit_autonomy", result.UnitAutonomy);
				}

				if (result.UnitPacing != null)
				{
					writer.WriteString("unit_pacing", result.UnitPacing);
				}

				if (result.Error != null)
				{
					writer.WriteString("error", result.Error);
				}

				writer.WriteStartArray("seeds");
				foreach (EpisodeMetrics episode in result.Episodes)
				{
					writer.WriteNumberValue(episode.Seed);
				}

				writer.WriteEndArray();

				writer.WriteStartArray("assertions");
				foreach (AssertionResult assertion in result.Assertions)
				{
					writer.WriteStartObject();
					writer.WriteString("claim", assertion.Assertion.ToString());
					writer.WriteString("metric", assertion.Assertion.Metric);
					if (assertion.Assertion.RelativeTo != null)
					{
						writer.WriteString("relative_to", assertion.Assertion.RelativeTo);
					}

					writer.WriteString("op", Assertion.Symbol(assertion.Assertion.Op));
					writer.WriteBoolean("passed", assertion.Passed);
					writer.WriteString("observed", assertion.Observed);
					writer.WriteNumber("tick", assertion.Tick);
					writer.WriteNumber("seed", assertion.Seed);
					if (assertion.Error != null)
					{
						writer.WriteString("error", assertion.Error);
					}

					writer.WriteEndObject();
				}

				writer.WriteEndArray();
				writer.WriteEndObject();
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	private const string Usage = """
		gdpyr-playtest — run a scenario against a headless gdpyr server (docs/AGENT_API.md §9)

		  gdpyr-playtest <scenario.json> [more.json ...] [options]

		  --godot <path>       Godot .NET binary to start the server with (default $GODOT, then 'godot')
		  --project <dir>      the gdpyr project directory (default: the working directory)
		  --attach             use a server that is already listening rather than starting one
		  --host <host>        agent channel host (default 127.0.0.1)
		  --port <port>        agent channel port (default 7900)
		  --game-port <port>   the server's own UDP port (default 7777)
		  --token <token>      agent token, when the server was started with one
		  --bot-ai <ai>        what the server's bots decide with, legacy or htn: overrides a scenario's
		                       own bot_ai; with neither, the server's default
		  --bot-kits <kits>    what the server's htn ground bots carry, default or role (docs/LOADOUT.md
		                       §8): overrides a scenario's own bot_kits; with neither, the server's default
		  --unit-autonomy <m>  what the strategist's new units start with, on or off (docs/TACTICS.md
		                       §5.9): overrides a scenario's own unit_autonomy; with neither, the
		                       server's default
		  --unit-pacing <m>    whether the strategist's units pace their fire and spread out, on or off
		                       (docs/ENGAGEMENT.md §5): overrides a scenario's own unit_pacing; with
		                       neither, the server's default
		  --trace-dir <dir>    where traces and server logs go (default build/playtest)
		  --json               print a machine-readable summary instead of the human one

		Exit codes: 0 every claim held · 1 a claim failed · 2 the harness could not run it.
		""";
}
