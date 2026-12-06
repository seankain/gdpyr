using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Gdpyr.AgentClient;

namespace Gdpyr.Playtest;

/// <summary>What running one scenario came to.</summary>
public sealed class ScenarioResult
{
	public Scenario Scenario;
	public List<EpisodeMetrics> Episodes = new();
	public List<AssertionResult> Assertions = new();

	/// <summary>Set when the harness could not run the scenario at all. Exit code 2.</summary>
	public string Error;

	public double WallSeconds;

	/// <summary>What the server's bots decided with, as its <c>welcome</c> said.</summary>
	public string BotAi;

	/// <summary>What the server's ground bots carried, as its <c>welcome</c> said (docs/LOADOUT.md §8).</summary>
	public string BotKits;

	/// <summary>What the strategist side's new units started with, as its <c>welcome</c> said (docs/TACTICS.md §5.9).</summary>
	public string UnitAutonomy;

	/// <summary>Whether the server's units paced their fire, as its <c>welcome</c> said (docs/ENGAGEMENT.md §5).</summary>
	public string UnitPacing;

	public int Ticks;

	public bool Passed
	{
		get
		{
			if (Error != null)
			{
				return false;
			}

			for (int i = 0; i < Assertions.Count; i++)
			{
				if (!Assertions[i].Passed)
				{
					return false;
				}
			}

			return true;
		}
	}
}

/// <summary>
/// Runs a scenario against a headless gdpyr server and evaluates its claims
/// (docs/AGENT_API.md §9).
///
/// **It is synchronous.** <c>reset → step(n) → observe → assert</c>, with no
/// sleeps and no polling: stepped mode (§5.2) is what buys that, and wall-clock
/// waits in a test are how a suite becomes flaky.
///
/// **It fails with a trace.** Every episode writes <c>trace-&lt;seed&gt;.jsonl</c>
/// — every action, every event, and the <c>state_hash</c> once a second — so a
/// failed assertion names the tick it failed on and a file that replays it.
/// </summary>
public sealed class Runner
{
	/// <summary>Ticks between two <c>state_hash</c> probes written to the trace: one a second.</summary>
	private const int HashIntervalTicks = 60;

	private readonly GdpyrConnection _connection;
	private readonly string _traceDirectory;

	/// <summary>
	/// This episode's unit spawns by their labels: the ids the server gave them, which a
	/// strategist script's commands and a later spawn's <c>aboard</c> name them by
	/// (docs/VEHICLES.md §11).
	/// </summary>
	private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);

	/// <summary>A script step's kits this episode that the server took, and that it refused (docs/LOADOUT.md §9).</summary>
	private int _loadoutsApplied;
	private readonly Dictionary<string, int> _loadoutsRefused = new(StringComparer.Ordinal);

	/// <summary>This episode's crew vehicle spawns by their labels: the slots the server put them in (docs/GROUND_VEHICLES.md §11).</summary>
	private readonly Dictionary<string, int> _vehicleSlots = new(StringComparer.Ordinal);

	/// <summary>A script step's kiosk requests this episode that were taken, and that were refused.</summary>
	private int _vehiclesTaken;
	private readonly Dictionary<string, int> _vehiclesRefused = new(StringComparer.Ordinal);

	/// <summary>
	/// Each ground seat's eye as its last two observations put it, with their ticks: what a
	/// step's <c>look_at</c> aims from (<see cref="ScriptAim"/>).
	/// </summary>
	private readonly Dictionary<int, (uint Tick, float[] Eye, uint PreviousTick, float[] Previous)> _eyes = new();

	public Runner(GdpyrConnection connection, string traceDirectory)
	{
		_connection = connection;
		_traceDirectory = traceDirectory;
	}

	public async Task<ScenarioResult> RunAsync(Scenario scenario, CancellationToken cancel = default)
	{
		var result = new ScenarioResult
		{
			Scenario = scenario,
			BotAi = _connection.BotAi,
			BotKits = _connection.BotKits,
			UnitAutonomy = _connection.UnitAutonomy,
			UnitPacing = _connection.UnitPacing,
		};
		long started = DateTime.UtcNow.Ticks;

		// A result obtained by cheating is not a result about this game
		// (docs/AGENT_API.md §6.4).
		if (_connection.Omniscient && scenario.ClaimsAWin)
		{
			result.Error = "this server is running with --agent-omniscient, and this scenario asserts a win."
				+ " A win obtained by dropping the fog is not a result about this game (§6.4)";
			return result;
		}

		try
		{
			await _connection.ConfigureAsync(stepped: true, cancel: cancel).ConfigureAwait(false);
			await AttachAsync(scenario, cancel).ConfigureAwait(false);

			foreach (int seed in scenario.Seeds)
			{
				result.Episodes.Add(await EpisodeAsync(scenario, seed, cancel).ConfigureAwait(false));
				result.Ticks += scenario.DurationTicks;
			}

			await DetachAsync(scenario, cancel).ConfigureAwait(false);
		}
		catch (Exception error)
		{
			result.Error = error.Message;
			return result;
		}

		foreach (Assertion assertion in scenario.Assertions)
		{
			result.Assertions.Add(AssertionEvaluator.Evaluate(assertion, result.Episodes));
		}

		result.WallSeconds = (DateTime.UtcNow.Ticks - started) / (double)TimeSpan.TicksPerSecond;
		return result;
	}

	// ---- seats -------------------------------------------------------------

	private async Task AttachAsync(Scenario scenario, CancellationToken cancel)
	{
		foreach (ScenarioSeat seat in scenario.Seats)
		{
			seat.PeerId = seat.Policy == "strategist"
				? await _connection.AttachStrategistAsync(seat.StepMul > 0 ? seat.StepMul : 30, cancel: cancel)
					.ConfigureAwait(false)
				: await _connection.AttachGroundAsync(seat.StepMul > 0 ? seat.StepMul : 4, cancel: cancel)
					.ConfigureAwait(false);
		}
	}

	private async Task DetachAsync(Scenario scenario, CancellationToken cancel)
	{
		foreach (ScenarioSeat seat in scenario.Seats)
		{
			if (seat.PeerId != 0)
			{
				await _connection.DetachAsync(seat.PeerId, cancel).ConfigureAwait(false);
			}
		}
	}

	// ---- one episode -------------------------------------------------------

	private async Task<EpisodeMetrics> EpisodeAsync(Scenario scenario, int seed, CancellationToken cancel)
	{
		var metrics = new EpisodeMetrics(seed)
		{
			Omniscient = _connection.Omniscient,
			Unbounded = _connection.Unbounded,
		};

		foreach (ScenarioSeat seat in scenario.Seats)
		{
			metrics.Seat(seat.Id, seat.PeerId);
		}

		Directory.CreateDirectory(_traceDirectory);
		string tracePath = Path.Combine(_traceDirectory,
			$"trace-{Sanitize(scenario.Name)}-{seed}.jsonl");

		using var trace = new StreamWriter(tracePath, append: false, Encoding.UTF8);
		Trace(trace, 0, "scenario", writer =>
		{
			writer.WriteString("name", scenario.Name);
			writer.WriteNumber("seed", seed);
			writer.WriteNumber("duration_ticks", scenario.DurationTicks);

			// Both research flags are in the trace, always, so a recorded run can never
			// be read as an ordinary one (docs/AGENT_API.md §6.4, §7.3).
			writer.WriteBoolean("omniscient", _connection.Omniscient);
			writer.WriteBoolean("unbounded", _connection.Unbounded);

			// And what the bots decided with, so a trace says which opponent it is
			// about (docs/HTN_BOTS.md §8, D5).
			writer.WriteString("bot_ai", _connection.BotAi);
			writer.WriteString("bot_kits", _connection.BotKits);
			writer.WriteString("unit_autonomy", _connection.UnitAutonomy);
			writer.WriteString("unit_pacing", _connection.UnitPacing);
		});

		// A scenario that sets the strategist's starting balance sends it with the reset, so the
		// round it starts begins from it (docs/AGENT_API.md §9.1).
		await _connection.ResetAsync(seed, cancel, scenario.StrategistPoints).ConfigureAwait(false);
		_loadoutsApplied = 0;
		_loadoutsRefused.Clear();
		_vehiclesTaken = 0;
		_vehiclesRefused.Clear();
		_eyes.Clear();

		// The backfill settles before the clock starts, so the first seed does not
		// play alone while the rest play against a full roster.
		if (scenario.WarmupTicks > 0)
		{
			await StepAsync(scenario, 0, scenario.WarmupTicks, metrics, trace, commanding: false, cancel)
				.ConfigureAwait(false);
		}

		await SpawnAsync(scenario, trace, cancel).ConfigureAwait(false);

		metrics.StartTick = _connection.Tick;
		await StepAsync(scenario, 0, scenario.DurationTicks, metrics, trace, commanding: true, cancel)
			.ConfigureAwait(false);
		metrics.EndTick = _connection.Tick;

		// One more read: the last step's observations and events are still in flight
		// when its acknowledgement lands.
		await CollectAsync(scenario, metrics, trace, cancel).ConfigureAwait(false);

		int fallbacks = 0;
		foreach (GdpyrSeatStatus seat in _connection.LastStep)
		{
			fallbacks += seat.PilotFallbacks;
		}

		// A scenario that cares whether its own script actually drove the seat can say
		// so: a fallback is a tick a bot played instead (docs/AGENT_API.md §2.1).
		metrics.Counter("pilot_fallbacks", fallbacks);
		metrics.Counter("seeds", scenario.Seeds.Length);

		// What a script's kit requests came to: a refusal is an answer a scenario can
		// claim, not a harness failure (docs/LOADOUT.md §9).
		metrics.Counter("loadouts_applied", _loadoutsApplied);
		int refused = 0;
		foreach (int count in _loadoutsRefused.Values)
		{
			refused += count;
		}

		metrics.Counter("loadouts_refused", refused);
		foreach (string code in ScenarioKit.Refusals)
		{
			metrics.Counter($"loadouts_refused.{code}", _loadoutsRefused.GetValueOrDefault(code));
		}

		// And what a script's kiosk requests came to (docs/GROUND_VEHICLES.md §11).
		metrics.Counter("vehicles_taken", _vehiclesTaken);
		int vehiclesRefused = 0;
		foreach (int count in _vehiclesRefused.Values)
		{
			vehiclesRefused += count;
		}

		metrics.Counter("vehicles_refused", vehiclesRefused);
		foreach (string code in ScenarioVehicles.Refusals)
		{
			metrics.Counter($"vehicles_refused.{code}", _vehiclesRefused.GetValueOrDefault(code));
		}

		trace.Flush();
		return metrics;
	}

	/// <summary>
	/// Steps the simulation, submitting each scripted seat's action for every tick
	/// and reading back whatever the server pushed.
	///
	/// One tick at a time rather than a batch: the point of the harness is that a
	/// scenario can say what happened on which tick, and a step of 600 would make
	/// every metric's tick the last one.
	///
	/// <paramref name="commanding"/> is false for the warmup, before anything is
	/// spawned: a scripted strategist seat then only takes its seat, and its commands,
	/// which name spawns, wait for the episode.
	/// </summary>
	private async Task StepAsync(Scenario scenario, int from, int ticks, EpisodeMetrics metrics,
		StreamWriter trace, bool commanding, CancellationToken cancel)
	{
		for (int i = 0; i < ticks; i++)
		{
			int elapsed = from + i;
			foreach (ScenarioSeat seat in scenario.Seats)
			{
				await LoadoutAsync(seat, elapsed, commanding, trace, cancel).ConfigureAwait(false);
				await VehicleAsync(seat, elapsed, commanding, trace, cancel).ConfigureAwait(false);
				Act(seat, elapsed, commanding, trace);
			}

			bool truncated = await _connection.StepAsync(1, cancel).ConfigureAwait(false);
			await CollectAsync(scenario, metrics, trace, cancel).ConfigureAwait(false);

			if (truncated)
			{
				throw new InvalidOperationException(
					$"the server truncated the episode at tick {_connection.Tick}: it stopped stepping");
			}

			if (elapsed % HashIntervalTicks == 0)
			{
				string hash = await _connection.StateHashAsync(cancel).ConfigureAwait(false);
				Trace(trace, _connection.Tick, "state_hash", writer => writer.WriteString("hash", hash));
			}
		}
	}

	private void Act(ScenarioSeat seat, int elapsed, bool commanding, StreamWriter trace)
	{
		if (seat.PeerId == 0 || seat.Script == null)
		{
			return;
		}

		if (seat.Policy == "strategist")
		{
			Command(seat, elapsed, commanding, trace);
			return;
		}

		if (!seat.Script.TryStep(elapsed, out ScriptStep step))
		{
			return;
		}

		var action = new AgentGroundAction
		{
			MoveX = step.MoveX,
			MoveZ = step.MoveZ,
			DeltaYaw = step.DeltaYaw,
			DeltaPitch = step.DeltaPitch,
			Buttons = Buttons(step.Buttons),
		};

		// A step that looks at a point: the absolute look from where the seat's own
		// observations put its eye, led to the tick this action is stepped on. Before the
		// seat has been observed twice it holds its look.
		if (step.LookAt != null && _eyes.TryGetValue(seat.PeerId, out var eye)
			&& ScriptAim.Toward(eye.Eye, eye.Previous, (int)(eye.Tick - eye.PreviousTick),
				(int)(_connection.Tick + 1 - eye.Tick), step.LookAt, out float yaw, out float pitch))
		{
			action.LookIsAbsolute = true;
			action.DeltaYaw = yaw;
			action.DeltaPitch = pitch;
		}

		_connection.Act(seat.PeerId, action);

		Trace(trace, _connection.Tick, "action", writer =>
		{
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteStartArray("move");
			writer.WriteNumberValue(step.MoveX);
			writer.WriteNumberValue(step.MoveZ);
			writer.WriteEndArray();
			writer.WriteNumber("dyaw", step.DeltaYaw);
			writer.WriteNumber("dpitch", step.DeltaPitch);
			writer.WriteNumber("buttons", (ushort)action.Buttons);
			if (action.LookIsAbsolute)
			{
				writer.WriteNumber("yaw", action.DeltaYaw);
				writer.WriteNumber("pitch", action.DeltaPitch);
			}
		});
	}

	/// <summary>
	/// A scripted ground seat's request at the vehicle kiosk (docs/GROUND_VEHICLES.md §11): on
	/// the first tick of a step that names a kind, asked once, before that tick's action, and
	/// answered before the tick is stepped. A refusal is an answer a scenario can claim.
	/// </summary>
	private async Task VehicleAsync(ScenarioSeat seat, int elapsed, bool commanding, StreamWriter trace,
		CancellationToken cancel)
	{
		if (!commanding || seat.PeerId == 0 || seat.Script == null || seat.Policy != "ground"
			|| !seat.Script.TryEnter(elapsed, out ScriptStep step) || step.Vehicle == null)
		{
			return;
		}

		string answer = await _connection.RequestVehicleAsync(seat.PeerId, step.Vehicle, cancel).ConfigureAwait(false);
		if (answer == "taken")
		{
			_vehiclesTaken++;
		}
		else
		{
			_vehiclesRefused[answer] = _vehiclesRefused.GetValueOrDefault(answer) + 1;
		}

		Trace(trace, _connection.Tick, "vehicle", writer =>
		{
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteString("type", step.Vehicle);
			writer.WriteString("answer", answer);
		});
	}

	/// <summary>
	/// A scripted ground seat's kit (docs/LOADOUT.md §9): on the first tick of a step that
	/// names one, asked for once, before that tick's action, and answered before the
	/// tick is stepped — so the kit is in hand on the tick the step starts. Not in the
	/// warmup, before the seat has been put where the scenario wants it.
	/// </summary>
	private async Task LoadoutAsync(ScenarioSeat seat, int elapsed, bool commanding, StreamWriter trace,
		CancellationToken cancel)
	{
		if (!commanding || seat.PeerId == 0 || seat.Script == null || seat.Policy != "ground"
			|| !seat.Script.TryEnter(elapsed, out ScriptStep step) || step.Loadout == null)
		{
			return;
		}

		string answer = await _connection.LoadoutAsync(seat.PeerId, step.Loadout, step.LoadoutWhen, cancel)
			.ConfigureAwait(false);
		if (answer == "applied")
		{
			_loadoutsApplied++;
		}
		else
		{
			_loadoutsRefused[answer] = _loadoutsRefused.GetValueOrDefault(answer) + 1;
		}

		Trace(trace, _connection.Tick, "loadout", writer =>
		{
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteString("when", step.LoadoutWhen);
			writer.WriteString("kit", step.Loadout.ToString());
			writer.WriteString("answer", answer);
		});
	}

	/// <summary>
	/// A scripted strategist seat's tick (docs/VEHICLES.md §11): on the first tick of each
	/// of its steps, that step's commands, with the labels turned into the ids this
	/// episode's spawns were given. In the warmup it sends one empty list, on its first
	/// tick: an attached stepped seat that has acted once is the policy's from then on
	/// (docs/AGENT_API.md §2.1), so its bot never plays — and never orders the units the
	/// script is about to.
	/// </summary>
	private void Command(ScenarioSeat seat, int elapsed, bool commanding, StreamWriter trace)
	{
		if (!commanding)
		{
			if (elapsed == 0)
			{
				_connection.ActCommands(seat.PeerId, Array.Empty<GdpyrCommand>());
			}

			return;
		}

		if (!seat.Script.TryEnter(elapsed, out ScriptStep step))
		{
			return;
		}

		var commands = new List<GdpyrCommand>();
		foreach (ScriptCommand command in step.Commands ?? Array.Empty<ScriptCommand>())
		{
			commands.Add(command.Cmd switch
			{
				"embark" => GdpyrCommand.Embark(Ids(command.Units), Id(command.Vehicle)),
				"unload" => GdpyrCommand.Unload(Ids(command.Units)),
				"autonomy" => GdpyrCommand.Autonomy(Ids(command.Units), command.Mode),
				"autonomy_default" => GdpyrCommand.AutonomyDefault(command.Mode),
				"construct" => GdpyrCommand.Construct(Ids(command.Units), command.Structure, command.Target[0],
					command.Target[1], command.Yaw),
				"train" => GdpyrCommand.Train(command.Slot,
					ScriptCommand.TrainedIds[Array.IndexOf(ScriptCommand.Trained, command.Unit)]),
				"production" => command.Slot >= 0
					? GdpyrCommand.ProductionAt(command.Slot, ScriptCommand.ProducedTier(command.Unit), command.Every,
						command.Squad)
					: GdpyrCommand.Production(command.Barracks, ScriptCommand.ProducedTier(command.Unit), command.Every,
						command.Squad),
				"squad" => GdpyrCommand.SquadMembers(command.Squad, command.Mode, Ids(command.Units)),
				"squad_order" => GdpyrCommand.SquadOrder(command.Squads, command.Kind,
					command.Target.Length > 0 ? command.Target[0] : 0f,
					command.Target.Length > 1 ? command.Target[1] : 0f,
					staging: command.Staging.Length == 2 ? command.Staging : null),
				_ => GdpyrCommand.Order(command.Kind, Ids(command.Units),
					command.Target.Length > 0 ? command.Target[0] : 0f,
					command.Target.Length > 1 ? command.Target[1] : 0f),
			});
		}

		_connection.ActCommands(seat.PeerId, commands);

		Trace(trace, _connection.Tick, "commands", writer =>
		{
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteStartArray("commands");
			foreach (GdpyrCommand command in commands)
			{
				writer.WriteStartObject();
				writer.WriteString("cmd", command.Cmd);
				if (command.Kind != null)
				{
					writer.WriteString("kind", command.Kind);
				}

				writer.WriteStartArray("units");
				foreach (int unit in command.Units ?? Array.Empty<int>())
				{
					writer.WriteNumberValue(unit);
				}

				writer.WriteEndArray();
				if (command.Vehicle != 0)
				{
					writer.WriteNumber("vehicle", command.Vehicle);
				}

				if (command.Structure != null)
				{
					writer.WriteString("structure", command.Structure);
				}

				if (command.Squad != 0)
				{
					writer.WriteNumber("squad", command.Squad);
				}

				if (command.Squads != null)
				{
					writer.WriteStartArray("squads");
					foreach (int squad in command.Squads)
					{
						writer.WriteNumberValue(squad);
					}

					writer.WriteEndArray();
				}

				if (command.Every >= 0)
				{
					writer.WriteNumber("every", command.Every);
				}

				writer.WriteEndObject();
			}

			writer.WriteEndArray();
		});
	}

	private int[] Ids(string[] labels)
	{
		var ids = new int[labels.Length];
		for (int i = 0; i < labels.Length; i++)
		{
			ids[i] = Id(labels[i]);
		}

		return ids;
	}

	/// <summary>The id the server gave the spawn with this label. The parser checked the label exists; a spawn that failed has thrown already.</summary>
	private int Id(string label) =>
		label != null && _labels.TryGetValue(label, out int id)
			? id
			: throw new ScenarioException($"no unit spawn labelled '{label}' is on the field this episode");

	/// <summary>Drains what the step produced into the metrics and the trace.</summary>
	private async Task CollectAsync(Scenario scenario, EpisodeMetrics metrics, StreamWriter trace,
		CancellationToken cancel)
	{
		// The server writes the step's acknowledgement first and then one observation
		// per seat, so the frames this step produced are usually still on the socket
		// when the acknowledgement lands. Anything not yet arrived is picked up by the
		// next step's read loop, one tick later, which no metric minds.
		await _connection.PollAsync(cancel).ConfigureAwait(false);

		foreach (GdpyrEvent record in _connection.DrainEvents())
		{
			metrics.Event(record.Kind, record.Tick, record.Fields);
			Trace(trace, record.Tick, "event", writer =>
			{
				// Not "kind": Trace already wrote that for the trace line itself, and a
				// duplicate key is a JSON document a strict reader throws on rather than
				// one it merges (AgentEventSchema says the same thing about the wire).
				writer.WriteString("event", record.Kind);
				foreach (KeyValuePair<string, double> field in record.Fields)
				{
					writer.WriteNumber(field.Key, field.Value);
				}
			});
		}

		while (_connection.TryDequeueObservation(out GdpyrObservation observation))
		{
			Sample(scenario, metrics, observation);
		}
	}

	/// <summary>
	/// Records every field of an observation under its published name, so an
	/// assertion reads <c>observation.self.health</c> rather than offset 37 of a
	/// float array (docs/AGENT_API.md §9.2).
	///
	/// The bare name is the scenario's first seat; every seat is also recorded under
	/// its scenario id, so a two-seat scenario can say which one it means.
	/// </summary>
	private void Sample(Scenario scenario, EpisodeMetrics metrics, GdpyrObservation observation)
	{
		string id = null;
		bool primary = false;

		for (int i = 0; i < scenario.Seats.Count; i++)
		{
			if (scenario.Seats[i].PeerId != observation.Seat)
			{
				continue;
			}

			id = scenario.Seats[i].Id;
			primary = i == 0;
			break;
		}

		IReadOnlyCollection<string> names = observation.Policy == GdpyrPolicy.Strategist
			? _connection.Schema.StrategistNames
			: _connection.Schema.Names;

		if (observation.Policy == GdpyrPolicy.Ground)
		{
			Observe(observation);
		}

		// The ground fields beyond the vector, in raw units (docs/LOADOUT.md §9): one
		// float each, named plainly.
		if (observation.Policy == GdpyrPolicy.Ground)
		{
			foreach (string name in _connection.Schema.ExtraNames)
			{
				if (!observation.TryExtra(_connection.Schema, name, out float value))
				{
					continue;
				}

				if (primary)
				{
					metrics.Sample(name, observation.Tick, value);
				}

				if (id != null)
				{
					metrics.Sample($"{id}.{name}", observation.Tick, value);
				}
			}
		}

		foreach (string name in names)
		{
			ReadOnlySpan<float> run = observation.Field(_connection.Schema, name);
			for (int i = 0; i < run.Length; i++)
			{
				// A field that is one float is named plainly; a run is named plainly for
				// its first element and by index for the rest, so a claim about the
				// nearest contact's distance reads observation.contacts.6 rather than an
				// offset into an array a scenario author has to count out.
				string element = i == 0 ? name : $"{name}.{i}";

				if (primary)
				{
					metrics.Sample(element, observation.Tick, run[i]);
				}

				if (id != null)
				{
					metrics.Sample($"{id}.{element}", observation.Tick, run[i]);
				}
			}
		}
	}

	/// <summary>Where a ground seat's eye is, from its observation's position, kept with the one before for <c>look_at</c>.</summary>
	private void Observe(GdpyrObservation observation)
	{
		ReadOnlySpan<float> position = observation.Field(_connection.Schema, "self.position");
		if (position.Length < 3)
		{
			return;
		}

		float scale = _connection.Schema.PositionScaleMeters;
		float[] eye = { position[0] * scale, (position[1] * scale) + ScriptAim.EyeHeightMeters, position[2] * scale };
		_eyes[observation.Seat] = _eyes.TryGetValue(observation.Seat, out var was) && was.Tick < observation.Tick
			? (observation.Tick, eye, was.Tick, was.Eye)
			: (observation.Tick, eye, observation.Tick, eye);
	}

	// ---- scripted spawns ---------------------------------------------------

	private async Task SpawnAsync(Scenario scenario, StreamWriter trace, CancellationToken cancel)
	{
		_labels.Clear();
		_vehicleSlots.Clear();

		// A seat with a kit and nowhere to be put is equipped where it stands; one that
		// has a spawn below takes its kit with it (docs/LOADOUT.md §9).
		foreach (ScenarioSeat kitted in scenario.Seats)
		{
			if (kitted.Kit == null || HasSpawn(scenario, kitted.Id))
			{
				continue;
			}

			await _connection.SpawnSeatAsync(kitted.PeerId, null, cancel: cancel, kit: kitted.Kit)
				.ConfigureAwait(false);
			Trace(trace, _connection.Tick, "spawn", writer =>
			{
				writer.WriteString("peer", kitted.Id);
				writer.WriteNumber("seat", kitted.PeerId);
				writer.WriteString("kit", kitted.Kit.ToString());
			});
		}

		foreach (ScenarioSpawn spawn in scenario.Spawns)
		{
			if (spawn.Vehicle != null)
			{
				// A crew vehicle, free and outside the kiosk's cap (docs/GROUND_VEHICLES.md §11).
				int slot = await _connection.SpawnVehicleAsync(spawn.Vehicle, spawn.At, spawn.Yaw, spawn.Health, cancel)
					.ConfigureAwait(false);
				if (spawn.Id != null)
				{
					_vehicleSlots[spawn.Id] = slot;
				}

				Trace(trace, _connection.Tick, "spawn", writer =>
				{
					writer.WriteString("vehicle", spawn.Vehicle);
					writer.WriteNumber("slot", slot);
					if (spawn.Id != null)
					{
						writer.WriteString("label", spawn.Id);
					}

					writer.WriteNumber("yaw", spawn.Yaw);
					writer.WriteNumber("health", spawn.Health);
					WriteVector(writer, "at", spawn.At);
				});
				continue;
			}

			if (spawn.Structure != null)
			{
				int slot = await _connection.SpawnStructureAsync(spawn.Structure, spawn.Team, spawn.At, spawn.Yaw,
					cancel).ConfigureAwait(false);

				Trace(trace, _connection.Tick, "spawn", writer =>
				{
					writer.WriteString("structure", spawn.Structure);
					writer.WriteString("team", spawn.Team);
					writer.WriteNumber("slot", slot);
					writer.WriteNumber("yaw", spawn.Yaw);
					WriteVector(writer, "at", spawn.At);
				});
				continue;
			}

			if (spawn.Unit != null)
			{
				// Aboard an earlier spawn: placed in it by the server, loaded by the strategist
				// seat the parser found for it (docs/VEHICLES.md §11).
				// A spawn into a squad joins it as the strategist seat the parser found for it,
				// who owns the squad from then (docs/SQUADS.md §9).
				int vehicle = spawn.Aboard != null ? Id(spawn.Aboard) : 0;
				int loader = spawn.Aboard != null || spawn.Squad != 0 ? Scenario.LoaderOf(scenario, spawn)?.PeerId ?? 0 : 0;
				int unit = spawn.Aboard != null
					? await _connection.SpawnAboardAsync(spawn.Unit, spawn.Team, vehicle, loader, cancel, spawn.Autonomy)
						.ConfigureAwait(false)
					: await _connection.SpawnUnitAsync(spawn.Unit, spawn.Team, spawn.At, spawn.Order, cancel,
						spawn.Autonomy, spawn.Squad, loader).ConfigureAwait(false);

				if (spawn.Id != null)
				{
					_labels[spawn.Id] = unit;
				}

				Trace(trace, _connection.Tick, "spawn", writer =>
				{
					writer.WriteString("unit", spawn.Unit);
					writer.WriteString("team", spawn.Team);
					writer.WriteNumber("id", unit);
					if (spawn.Id != null)
					{
						writer.WriteString("label", spawn.Id);
					}

					if (vehicle != 0)
					{
						writer.WriteNumber("aboard", vehicle);
						writer.WriteNumber("loader", loader);
					}
					else
					{
						WriteVector(writer, "at", spawn.At);
					}
				});
				continue;
			}

			ScenarioSeat seat = Seat(scenario, spawn.Peer);
			if (seat == null)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a spawn places '{spawn.Peer}', and no seat has that id");
			}

			// In a crew vehicle's seat (docs/GROUND_VEHICLES.md §11): put where the vehicle was put
			// and looking the way it faces, unless the spawn says otherwise, then seated. A pilot's
			// look is the heading the helicopter turns to.
			ScenarioSpawn sitsIn = spawn.SeatVehicle != null ? Scenario.FindSpawn(scenario, spawn.SeatVehicle) : null;
			int vehicleSlot = sitsIn != null ? _vehicleSlots.GetValueOrDefault(spawn.SeatVehicle, -1) : -1;
			float[] at = spawn.HasAt || sitsIn == null ? spawn.At : sitsIn.At;
			float yaw = spawn.HasLook || sitsIn == null ? (spawn.Look is { Length: > 0 } ? spawn.Look[0] : 0f) : sitsIn.Yaw;
			float pitch = spawn.HasLook && spawn.Look is { Length: > 1 } ? spawn.Look[1] : 0f;
			string role = spawn.SeatRole != null ? ScenarioVehicles.Role(spawn.SeatRole) : null;
			await _connection.SpawnSeatAsync(seat.PeerId, at, yaw, pitch, cancel, seat.Kit, vehicleSlot, role)
				.ConfigureAwait(false);

			Trace(trace, _connection.Tick, "spawn", writer =>
			{
				writer.WriteString("peer", seat.Id);
				writer.WriteNumber("seat", seat.PeerId);
				WriteVector(writer, "at", at);
				writer.WriteNumber("yaw", yaw);
				writer.WriteNumber("pitch", pitch);
				if (seat.Kit != null)
				{
					writer.WriteString("kit", seat.Kit.ToString());
				}

				if (vehicleSlot >= 0)
				{
					writer.WriteNumber("vehicle", vehicleSlot);
					writer.WriteString("role", role);
				}
			});
		}
	}

	private static void WriteVector(Utf8JsonWriter writer, string name, float[] values)
	{
		writer.WriteStartArray(name);
		for (int i = 0; values != null && i < values.Length; i++)
		{
			writer.WriteNumberValue(values[i]);
		}

		writer.WriteEndArray();
	}

	private static bool HasSpawn(Scenario scenario, string seatId)
	{
		foreach (ScenarioSpawn spawn in scenario.Spawns)
		{
			if (spawn.Peer != null && spawn.Peer == seatId)
			{
				return true;
			}
		}

		return false;
	}

	private static ScenarioSeat Seat(Scenario scenario, string id)
	{
		for (int i = 0; i < scenario.Seats.Count; i++)
		{
			if (scenario.Seats[i].Id == id)
			{
				return scenario.Seats[i];
			}
		}

		return null;
	}

	// ---- plumbing ----------------------------------------------------------

	private static AgentButtons Buttons(string[] names)
	{
		AgentButtons held = AgentButtons.None;
		for (int i = 0; names != null && i < names.Length; i++)
		{
			held |= names[i] switch
			{
				"jump" => AgentButtons.Jump,
				"crouch" => AgentButtons.Crouch,
				"sprint" => AgentButtons.Sprint,
				"fire" => AgentButtons.Fire,
				"ads" => AgentButtons.Ads,
				"reload" => AgentButtons.Reload,
				"use" => AgentButtons.Use,
				"melee" => AgentButtons.Melee,
				"weapon1" => AgentButtons.Weapon1,
				"weapon2" => AgentButtons.Weapon2,
				"weapon3" => AgentButtons.Weapon3,
				"grenade" => AgentButtons.Grenade,
				"drone" => AgentButtons.Drone,
				"fire_mode" => AgentButtons.FireMode,
				_ => AgentButtons.None,
			};
		}

		return held;
	}

	private static void Trace(StreamWriter trace, uint tick, string kind, Action<Utf8JsonWriter> write)
	{
		var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			writer.WriteNumber("t", tick);
			writer.WriteString("kind", kind);
			write(writer);
			writer.WriteEndObject();
		}

		trace.WriteLine(Encoding.UTF8.GetString(buffer.WrittenSpan));
	}

	private static string Sanitize(string name)
	{
		var clean = new StringBuilder(name.Length);
		foreach (char character in name)
		{
			clean.Append(char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-');
		}

		return clean.ToString();
	}

	/// <summary>Formats a number the way an assertion line prints one.</summary>
	public static string Format(double value) =>
		value.ToString("0.###", CultureInfo.InvariantCulture);
}
