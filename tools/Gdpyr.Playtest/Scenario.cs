using System;
using System.Collections.Generic;
using System.Text.Json;
using Gdpyr.AgentClient;

namespace Gdpyr.Playtest;

/// <summary>A scenario file that could not be read, with a sentence saying why.</summary>
public sealed class ScenarioException : Exception
{
	public ScenarioException(string message) : base(message)
	{
	}
}

/// <summary>
/// One step of a scripted seat: what to do, and for how many ticks. A ground seat's
/// step is input — a move, a look, buttons — held for its ticks, and may ask for a kit
/// (<see cref="Loadout"/>); a strategist seat's is <see cref="Commands"/>. A kit and
/// commands are sent once, on the step's first tick (docs/VEHICLES.md §11).
/// </summary>
public struct ScriptStep
{
	public int Ticks;
	public float MoveX;
	public float MoveZ;

	/// <summary>Look deltas, in radians per decision. Clamped server-side to the turn-rate ceiling.</summary>
	public float DeltaYaw;

	public float DeltaPitch;

	/// <summary>Button names, as §7.2 spells them.</summary>
	public string[] Buttons;

	/// <summary>True when the step said anything about a move, a look or buttons: a ground seat's input.</summary>
	public bool HasInput;

	/// <summary>A strategist seat's commands, naming units by spawn label. Null for a ground seat's step.</summary>
	public ScriptCommand[] Commands;

	/// <summary>
	/// A ground seat's kit, asked for once, on the step's first tick (docs/LOADOUT.md §9):
	/// at the locker it stands at, or for its next spawn, by <see cref="LoadoutWhen"/>.
	/// Null for none.
	/// </summary>
	public GdpyrKit Loadout;

	/// <summary><c>locker</c> or <c>spawn</c>, as the <c>loadout</c> op takes it.</summary>
	public string LoadoutWhen;

	/// <summary>
	/// A ground seat's request at the vehicle kiosk (docs/GROUND_VEHICLES.md §11): the kind
	/// to ask for, <c>4x4</c> or <c>helicopter</c>, once, on the step's first tick, as the
	/// <c>vehicle</c> op takes it. Null for none.
	/// </summary>
	public string Vehicle;

	/// <summary>
	/// A point of the map, <c>[x, y, z]</c>, a ground seat keeps its eye on for the step's
	/// ticks (<see cref="ScriptAim"/>), in place of a <c>look</c>'s deltas; null for none.
	/// </summary>
	public float[] LookAt;
}

/// <summary>
/// One command a scripted strategist seat sends (docs/VEHICLES.md §11): an
/// <c>embark</c>, an <c>unload</c>, an <c>order</c>, an <c>autonomy</c>, a
/// <c>construct</c>, and since squads a <c>production</c> rule, a <c>squad</c> and a
/// <c>squad_order</c> (docs/SQUADS.md §9), naming units by the labels their spawns gave
/// them — a scenario cannot know the ids the server will hand out.
/// </summary>
public sealed class ScriptCommand
{
	/// <summary>The names the step type knows.</summary>
	public static readonly string[] Names =
	{
		"embark", "unload", "order", "autonomy", "autonomy_default", "construct", "train", "production", "squad",
		"squad_order",
	};

	/// <summary>
	/// The units a <c>production</c> rule may name, as a spawn names them: name <c>i</c> is catalog
	/// id <c>i</c>. <c>rifleman</c> is <c>infantry</c>'s other name, as it is for a spawn.
	/// </summary>
	public static readonly string[] ProducedUnits =
	{
		"infantry", "technical", "tank", "builder", "supply_truck", "sniper", "heavy_gunner", "dropship",
		"scout_drone", "operative",
	};

	/// <summary>The modes a <c>squad</c> command names (docs/SQUADS.md §9).</summary>
	public static readonly string[] SquadModes = { "set", "add", "remove" };

	/// <summary>The kinds a <c>squad_order</c> names (docs/SQUADS.md §6).</summary>
	public static readonly string[] SquadKinds = { "move", "attack", "patrol", "defend", "stop", "take", "assault" };

	/// <summary>The catalog id of a <see cref="ProducedUnits"/> name, or of <c>rifleman</c>; -1 for anything else.</summary>
	public static int ProducedTier(string unit) =>
		unit == "rifleman" ? 0 : unit == null ? -1 : Array.IndexOf(ProducedUnits, unit);

	/// <summary>The modes an <c>autonomy</c> or <c>autonomy_default</c> command names (docs/TACTICS.md §5.9).</summary>
	public static readonly string[] Modes = { "on", "off" };

	/// <summary>The order kinds an <c>order</c> may name, as the control plane spells them.</summary>
	public static readonly string[] OrderKinds = { "move", "attack", "patrol", "defend", "stop", "strike" };

	/// <summary>The structures a <c>construct</c> may name, as <c>welcome</c> publishes them (docs/AGENT_API.md §7.4).</summary>
	public static readonly string[] Structures = { "pillbox", "sandbag_wall", "sniper_tower", "outpost" };

	/// <summary>The units a <c>train</c> may name at a structure, as a spawn names them (docs/OUTPOST.md §2).</summary>
	public static readonly string[] Trained = { "sniper", "heavy_gunner", "scout_drone", "operative" };

	/// <summary>The catalog id of each of <see cref="Trained"/>.</summary>
	public static readonly int[] TrainedIds = { 5, 6, 8, 9 };

	public string Cmd = "order";

	/// <summary>For an order: one of <see cref="OrderKinds"/>.</summary>
	public string Kind = "move";

	/// <summary>Spawn labels: the units to embark or to order, or the vehicles to unload.</summary>
	public string[] Units = Array.Empty<string>();

	/// <summary>For an embark: the spawn label of the vehicle to get into.</summary>
	public string Vehicle;

	/// <summary>For an order or a construct: where, as <c>[x, z]</c>.</summary>
	public float[] Target = Array.Empty<float>();

	/// <summary>For a construct: one of <see cref="Structures"/>.</summary>
	public string Structure;

	/// <summary>For a construct: the way the structure's front faces, in radians.</summary>
	public float Yaw;

	/// <summary>For <c>autonomy</c> and <c>autonomy_default</c>: one of <see cref="Modes"/>.</summary>
	public string Mode;

	/// <summary>
	/// For a <c>train</c>: the structure slot to train at — structures a scenario places
	/// take slots in the order they are listed, from 0 — and the unit, one of <see cref="Trained"/>.
	/// </summary>
	public int Slot = -1;

	/// <inheritdoc cref="Slot"/>
	public string Unit;

	/// <summary>For a <c>production</c> rule at a barracks: which one. A <see cref="Slot"/> of 0 or more names a training structure instead.</summary>
	public int Barracks;

	/// <summary>For a <c>production</c> rule: a unit every so many seconds; 0 removes the rule.</summary>
	public int Every = -1;

	/// <summary>For a <c>production</c> rule, the squad its units join, 1–8, 0 for none; for a <c>squad</c> command, the squad, 1–8.</summary>
	public int Squad;

	/// <summary>For a <c>squad_order</c>: the squads, 1–8.</summary>
	public int[] Squads = Array.Empty<int>();

	/// <summary>For a <c>squad_order</c>: where a Take or an Assault gathers, <c>[x, z]</c>; empty for the server to choose.</summary>
	public float[] Staging = Array.Empty<float>();
}

/// <summary>
/// A scripted seat's program (docs/AGENT_API.md §9.1).
///
/// A list of steps walked in order and, by default, repeated — so
/// "hold still and fire" is two lines rather than twelve hundred. A script is
/// deliberately not a policy: it exists so that a scenario can put the game in a
/// known situation, and the interesting assertions are about what the *game* did
/// with it.
/// </summary>
public sealed class ScenarioScript
{
	public ScenarioScript(IReadOnlyList<ScriptStep> steps, bool repeat)
	{
		Steps = steps ?? Array.Empty<ScriptStep>();
		Repeat = repeat;

		int total = 0;
		for (int i = 0; i < Steps.Count; i++)
		{
			total += Math.Max(Steps[i].Ticks, 1);
		}

		TotalTicks = total;
	}

	public IReadOnlyList<ScriptStep> Steps { get; }

	public bool Repeat { get; }

	/// <summary>Ticks one pass through the script takes.</summary>
	public int TotalTicks { get; }

	/// <summary>
	/// The step that starts on <paramref name="elapsed"/>, if one does: what a strategist
	/// seat's commands are sent on, once each — on every pass for a script that repeats,
	/// and never again after the last step for one that does not.
	/// </summary>
	public bool TryEnter(int elapsed, out ScriptStep step)
	{
		step = default;
		if (Steps.Count == 0 || TotalTicks <= 0 || elapsed < 0 || (!Repeat && elapsed >= TotalTicks))
		{
			return false;
		}

		elapsed %= TotalTicks;
		int at = 0;
		for (int i = 0; i < Steps.Count && at <= elapsed; i++)
		{
			if (at == elapsed)
			{
				step = Steps[i];
				return true;
			}

			at += Math.Max(Steps[i].Ticks, 1);
		}

		return false;
	}

	/// <summary>The step in force on <paramref name="elapsed"/> ticks since the episode started.</summary>
	public bool TryStep(int elapsed, out ScriptStep step)
	{
		step = default;
		if (Steps.Count == 0 || TotalTicks <= 0)
		{
			return false;
		}

		if (elapsed >= TotalTicks)
		{
			if (!Repeat)
			{
				// A script that has run out holds still rather than repeating: a policy
				// that stops deciding falls back to its bot, and a scenario that meant
				// that should say so with a step.
				step = new ScriptStep { Ticks = 1 };
				return true;
			}

			elapsed %= TotalTicks;
		}

		int at = 0;
		for (int i = 0; i < Steps.Count; i++)
		{
			at += Math.Max(Steps[i].Ticks, 1);
			if (elapsed < at)
			{
				step = Steps[i];
				return true;
			}
		}

		step = Steps[^1];
		return true;
	}
}

/// <summary>One seat a scenario attaches.</summary>
public sealed class ScenarioSeat
{
	/// <summary>The name spawns refer to this seat by. Defaults to <c>agent0</c>, <c>agent1</c>, …</summary>
	public string Id = string.Empty;

	public string Team = "ground";

	public string Policy = "ground";

	public int StepMul;

	public ScenarioScript Script;

	/// <summary>
	/// The kit a ground seat spawns and respawns with (docs/LOADOUT.md §9), sent with
	/// its <c>spawn</c>; null for the seat's own, the default kit but for its primary.
	/// </summary>
	public GdpyrKit Kit;

	/// <summary>Filled in by the runner once the server has said which peer id this is.</summary>
	public int PeerId;
}

/// <summary>
/// The loadout limits a scenario's <c>kit</c> is checked against before a server is
/// started, so a typo fails at parse time rather than as a refusal mid-run. The
/// game's own are <c>Loadout</c>'s and <c>SimConfig</c>'s, which the harness does not
/// compile; <c>ScenarioTests</c> pins these to them.
/// </summary>
public static class ScenarioKit
{
	public static readonly string[] Primaries = { "none", "dmr", "rifle", "launcher" };

	/// <summary>The armour layers a kit names (docs/ARMOUR_LAYERS.md §6): <c>ArmourLayers.Names</c>.</summary>
	public static readonly string[] Armours = { "light", "medium", "heavy" };

	/// <summary>Where a script step's <c>loadout</c> takes its kit: at a locker, or for the next spawn.</summary>
	public static readonly string[] Whens = { "locker", "spawn" };

	/// <summary>
	/// What the server may answer a <c>loadout</c> with instead of taking it
	/// (docs/LOADOUT.md §6.2): each is a counter, <c>counters.loadouts_refused.&lt;code&gt;</c>.
	/// </summary>
	public static readonly string[] Refusals =
	{
		"dead", "not_at_locker", "mounted", "carrying", "invalid", "too_soon", "seated", "bad_build", "rig_full",
	};

	public const int PouchSlots = 9;

	public const int MaxGrenades = 3;
}

/// <summary>
/// The crew vehicles a scenario may put down and seat its seats in, and what the kiosk may
/// answer a request with (docs/GROUND_VEHICLES.md §11), checked before a server is started.
/// The game's own are <c>Vehicles/*.tres</c>' and <c>KioskRules</c>', which the harness does
/// not compile; <c>ScenarioTests</c> pins these to them.
/// </summary>
public static class ScenarioVehicles
{
	/// <summary>Each kind as the agent API names it, by <c>CrewVehicleKind</c>.</summary>
	public static readonly string[] Kinds = { "4x4", "helicopter" };

	/// <summary>Each kind's full health: what a spawn's <c>health</c> may be at most.</summary>
	public static readonly float[] MaxHealth = { 600f, 450f };

	/// <summary>Each kind's seats, by role, in seat order. <c>pilot</c> is the helicopter's word for <c>driver</c>.</summary>
	public static readonly string[][] Roles =
	{
		new[] { "driver", "gunner", "passenger" },
		new[] { "driver", "passenger", "passenger" },
	};

	/// <summary>
	/// What the kiosk may answer a step's <c>vehicle</c> with instead of the vehicle: each is a
	/// counter, <c>counters.vehicles_refused.&lt;code&gt;</c>.
	/// </summary>
	public static readonly string[] Refusals =
	{
		"dead", "not_ground", "not_at_kiosk", "seated", "mounted", "carrying", "piloting", "invalid", "out",
		"not_ready", "pad_blocked", "too_soon",
	};

	/// <summary>A kind's index by name; −1 for none.</summary>
	public static int KindOf(string name) => Array.IndexOf(Kinds, name);

	/// <summary>A role as the server reads it: <c>pilot</c> is <c>driver</c>.</summary>
	public static string Role(string named) => named == "pilot" ? "driver" : named;
}

/// <summary>Something a scenario puts on the map before the clock starts.</summary>
public sealed class ScenarioSpawn
{
	/// <summary>The seat to place, by its scenario id. Null for a unit spawn.</summary>
	public string Peer;

	/// <summary>The unit tier to place. Null for a seat placement.</summary>
	public string Unit;

	/// <summary>
	/// A structure to place, finished and free — <c>pillbox</c>, <c>sandbag_wall</c>,
	/// <c>sniper_tower</c> (docs/NETCODE.md §10.5). Null for anything else.
	/// </summary>
	public string Structure;

	/// <summary>Which way a structure faces [rad]: its front, and for a wall its broad side, towards +Z at 0.</summary>
	public float Yaw;

	public string Team = "strategist";

	public string Order = "none";

	/// <summary>
	/// A unit spawn's micro-autonomy, <c>on</c> or <c>off</c> (docs/TACTICS.md §5.9); null
	/// for the side's default for new units.
	/// </summary>
	public string Autonomy;

	public float[] At = { 0f, 0f, 0f };

	public float[] Look = { 0f, 0f };

	/// <summary>
	/// A unit spawn's label (docs/VEHICLES.md §11): what a later spawn's <see cref="Aboard"/>
	/// and a strategist script's commands name it by. Null for none.
	/// </summary>
	public string Id;

	/// <summary>
	/// The label of an earlier unit spawn — a vehicle — this unit starts aboard. Placed
	/// where the vehicle is, and seated by the server directly; null to stand at
	/// <see cref="At"/>.
	/// </summary>
	public string Aboard;

	/// <summary>
	/// For a spawn <see cref="Aboard"/>: the strategist seat that loaded it, by its
	/// scenario id, which the vehicle's cargo then answers to; for a spawn into a
	/// <see cref="Squad"/>, the strategist seat it joins as. Null for the scenario's only
	/// strategist seat.
	/// </summary>
	public string Seat;

	/// <summary>
	/// A strategist unit spawn's squad, 1–8 (docs/SQUADS.md §9): it starts a member, joined
	/// as <see cref="Seat"/>'s strategist, who owns the squad then unless somebody already
	/// did. 0 for none.
	/// </summary>
	public int Squad;

	/// <summary>
	/// A crew vehicle to put down (docs/GROUND_VEHICLES.md §11), <c>4x4</c> or
	/// <c>helicopter</c>, free and outside the kiosk's cap: <see cref="At"/> the ground it
	/// stands on — a helicopter's skids, hovering when off the ground — <see cref="Yaw"/> its
	/// heading in the look convention. Null for anything else.
	/// </summary>
	public string Vehicle;

	/// <summary>A crew vehicle spawn's health; 0 for its kind's full health.</summary>
	public float Health;

	/// <summary>
	/// For a seat placement: the label of an earlier crew vehicle spawn whose seat it starts
	/// in — <c>"seat": {"vehicle": "truck", "role": "gunner"}</c> — seated by the server
	/// directly; null to stand at <see cref="At"/>.
	/// </summary>
	public string SeatVehicle;

	/// <summary>For a seat placement in a vehicle: <c>driver</c> (or <c>pilot</c>), <c>gunner</c> or <c>passenger</c>.</summary>
	public string SeatRole;

	/// <summary>Whether the spawn said where (<c>at</c>) and which way (<c>look</c>): a seat in a vehicle needs neither.</summary>
	public bool HasAt;

	public bool HasLook;
}

/// <summary>
/// A scenario: the seed sweep, the roster, what to put on the map, what to script,
/// and what to claim about the result (docs/AGENT_API.md §9.1).
///
/// It is data. Authoring one needs no Godot install and no C#; only running one
/// needs the headless server. Parsing is total — every malformed field is a
/// <see cref="ScenarioException"/> with a sentence, because exit code 2 is
/// supposed to mean "the harness could not run this", and a stack trace is not an
/// explanation.
/// </summary>
public sealed class Scenario
{
	/// <summary>Ticks of round to run when a scenario does not say. Twenty seconds.</summary>
	public const int DefaultDurationTicks = 1200;

	public string Name = "scenario";

	/// <summary>Where the file was read from, so a script path can be resolved beside it.</summary>
	public string Path = string.Empty;

	/// <summary>The seeds to run. One episode each (docs/AGENT_API.md §3.1: a seed labels an episode).</summary>
	public int[] Seeds = { 0 };

	public int DurationTicks = DefaultDurationTicks;

	/// <summary>
	/// Ticks to run before the episode's metrics start counting: enough for the
	/// backfill to settle, so the first seed does not play alone while the rest
	/// play against a full roster.
	/// </summary>
	public int WarmupTicks = 60;

	public int GroundBots = 1;

	public int StrategistBots;

	/// <summary>
	/// What the server's bots should decide with, <c>legacy</c> or <c>htn</c>
	/// (docs/HTN_BOTS.md §4.2 rule 6); null for the server's default. A scenario
	/// that makes a claim about one bot AI names it; <c>--bot-ai</c> on the command
	/// line overrides it, which is how the same claim is checked against the other.
	/// </summary>
	public string BotAi;

	/// <summary>
	/// What the server's htn ground bots carry, <c>default</c> or <c>role</c>
	/// (docs/LOADOUT.md §8); null for the server's default. <c>--bot-kits</c> on the
	/// command line overrides it, which is how one file's claims are checked in either.
	/// </summary>
	public string BotKits;

	/// <summary>
	/// What the strategist side's new units start with, <c>on</c> or <c>off</c>
	/// (docs/TACTICS.md §5.9); null for the server's default. A scenario that makes a
	/// claim about the tactics names it; <c>--unit-autonomy</c> on the command line
	/// overrides it, which is how the same claim is checked without them.
	/// </summary>
	public string UnitAutonomy;

	/// <summary>
	/// Whether the strategist side's units pace their fire, spacing and ammunition,
	/// <c>on</c> or <c>off</c> (docs/ENGAGEMENT.md §5); null for the server's default.
	/// <c>--unit-pacing</c> on the command line overrides it, which is how one file's
	/// claims are checked with the pacing and without it.
	/// </summary>
	public string UnitPacing;

	/// <summary>
	/// The map the server plays, a catalog id, passed as <c>--map</c>
	/// (docs/LEVEL_EDITOR.md §9.6); null for the catalog's default, the greybox. A name
	/// only: whether the server's build has it is the server's to say, and it says so by
	/// refusing to start.
	/// </summary>
	public string Map;

	/// <summary>
	/// The strategist's balance at the start of each episode, in place of the game mode's,
	/// sent with the <c>reset</c> (docs/AGENT_API.md §9.1); -1 for the game mode's. What a claim
	/// about production short of points starts from, rather than a script spending it down.
	/// </summary>
	public int StrategistPoints = -1;

	public List<ScenarioSeat> Seats = new();

	public List<ScenarioSpawn> Spawns = new();

	public List<Assertion> Assertions = new();

	/// <summary>True when any claim is about who won (docs/AGENT_API.md §6.4).</summary>
	public bool ClaimsAWin
	{
		get
		{
			for (int i = 0; i < Assertions.Count; i++)
			{
				if (Assertions[i].IsWinClaim)
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>A catalog id as a map's name is spelled (docs/LEVEL_EDITOR.md §9.1): a-z, 0-9, _ and -, 1–48, not starting with -.</summary>
	public static bool IsMapId(string text)
	{
		if (string.IsNullOrEmpty(text) || text.Length > 48 || text[0] == '-')
		{
			return false;
		}

		foreach (char c in text)
		{
			if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-'))
			{
				return false;
			}
		}

		return true;
	}

	public static Scenario Load(string path)
	{
		string text;
		try
		{
			text = System.IO.File.ReadAllText(path);
		}
		catch (Exception error)
		{
			throw new ScenarioException($"cannot read '{path}': {error.Message}");
		}

		Scenario scenario = Parse(text, path);
		scenario.Path = path;
		return scenario;
	}

	public static Scenario Parse(string json, string path = "")
	{
		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(json, new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip,
			});
		}
		catch (JsonException error)
		{
			throw new ScenarioException($"'{path}' is not valid JSON: {error.Message}");
		}

		using (document)
		{
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				throw new ScenarioException($"'{path}' is not a scenario object");
			}

			var scenario = new Scenario
			{
				Path = path,
				Name = Text(root, "name", System.IO.Path.GetFileNameWithoutExtension(path)),
				DurationTicks = Math.Max(Int(root, "duration_ticks", DefaultDurationTicks), 1),
				WarmupTicks = Math.Max(Int(root, "warmup_ticks", 60), 0),
				Seeds = ReadSeeds(root),
			};

			if (root.TryGetProperty("roster", out JsonElement roster) && roster.ValueKind == JsonValueKind.Object)
			{
				scenario.GroundBots = Math.Max(Int(roster, "ground", 1), 0);
				scenario.StrategistBots = Math.Max(Int(roster, "strategists", 0), 0);
			}

			if (root.TryGetProperty("bot_ai", out JsonElement botAi))
			{
				string named = botAi.ValueKind == JsonValueKind.String ? botAi.GetString() : null;
				if (named is not ("legacy" or "htn"))
				{
					throw new ScenarioException($"'{scenario.Name}': 'bot_ai' is \"legacy\" or \"htn\"");
				}

				scenario.BotAi = named;
			}

			if (root.TryGetProperty("bot_kits", out JsonElement botKits))
			{
				string named = botKits.ValueKind == JsonValueKind.String ? botKits.GetString() : null;
				if (named is not ("default" or "role"))
				{
					throw new ScenarioException($"'{scenario.Name}': 'bot_kits' is \"default\" or \"role\"");
				}

				scenario.BotKits = named;
			}

			if (root.TryGetProperty("unit_autonomy", out JsonElement unitAutonomy))
			{
				string named = unitAutonomy.ValueKind == JsonValueKind.String ? unitAutonomy.GetString() : null;
				if (Array.IndexOf(ScriptCommand.Modes, named) < 0)
				{
					throw new ScenarioException($"'{scenario.Name}': 'unit_autonomy' is \"on\" or \"off\"");
				}

				scenario.UnitAutonomy = named;
			}

			if (root.TryGetProperty("unit_pacing", out JsonElement unitPacing))
			{
				string named = unitPacing.ValueKind == JsonValueKind.String ? unitPacing.GetString() : null;
				if (named is not ("on" or "off"))
				{
					throw new ScenarioException($"'{scenario.Name}': 'unit_pacing' is \"on\" or \"off\"");
				}

				scenario.UnitPacing = named;
			}

			if (root.TryGetProperty("map", out JsonElement map))
			{
				string named = map.ValueKind == JsonValueKind.String ? map.GetString() : null;
				if (!IsMapId(named))
				{
					throw new ScenarioException(
						$"'{scenario.Name}': 'map' is a catalog id: a-z, 0-9, _ and -, at most 48 of them");
				}

				scenario.Map = named;
			}

			if (root.TryGetProperty("strategist_points", out JsonElement points))
			{
				if (!points.TryGetInt32(out int balance) || balance < 0)
				{
					throw new ScenarioException(
						$"'{scenario.Name}': 'strategist_points' is the strategist's starting balance, 0 or more");
				}

				scenario.StrategistPoints = balance;
			}

			ReadSeats(scenario, root);
			ReadSpawns(scenario, root);
			CheckLabels(scenario);
			ReadAssertions(scenario, root);

			if (scenario.Assertions.Count == 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}' claims nothing: a scenario with no assertions cannot fail,"
					+ " and a test that cannot fail is not one");
			}

			return scenario;
		}
	}

	private static int[] ReadSeeds(JsonElement root)
	{
		if (root.TryGetProperty("seeds", out JsonElement seeds) && seeds.ValueKind == JsonValueKind.Array)
		{
			var read = new List<int>();
			foreach (JsonElement seed in seeds.EnumerateArray())
			{
				if (seed.TryGetInt32(out int value))
				{
					read.Add(value);
				}
			}

			if (read.Count > 0)
			{
				return read.ToArray();
			}
		}

		return new[] { Int(root, "seed", 0) };
	}

	private static void ReadSeats(Scenario scenario, JsonElement root)
	{
		if (!root.TryGetProperty("seats", out JsonElement seats) || seats.ValueKind != JsonValueKind.Array)
		{
			return;
		}

		int index = 0;
		foreach (JsonElement element in seats.EnumerateArray())
		{
			if (element.ValueKind != JsonValueKind.Object)
			{
				throw new ScenarioException($"'{scenario.Name}': every entry in 'seats' is an object");
			}

			var seat = new ScenarioSeat
			{
				Id = Text(element, "id", $"agent{index}"),
				Team = Text(element, "team", "ground"),
				Policy = Text(element, "policy", "ground"),
				StepMul = Int(element, "step_mul", 0),
			};

			if (seat.Policy is not ("ground" or "strategist"))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': seat '{seat.Id}' has policy '{seat.Policy}';"
					+ " it is 'ground' or 'strategist'");
			}

			seat.Script = ReadScript(scenario, element);
			seat.Kit = ReadKit(scenario, seat, element);
			CheckScriptFits(scenario, seat);
			scenario.Seats.Add(seat);
			index++;
		}
	}

	/// <summary>
	/// A seat's <c>kit</c>: <c>{"primary":"rifle","magazines":0,"grenades":0,"armour":"none"}</c>,
	/// any field left out being the default kit's. Refused here when it names a primary
	/// or a vest there is none of, or does not fit the pouches.
	/// </summary>
	private static GdpyrKit ReadKit(Scenario scenario, ScenarioSeat seat, JsonElement element)
	{
		if (!element.TryGetProperty("kit", out JsonElement kit))
		{
			return null;
		}

		string where = $"'{scenario.Name}': seat '{seat.Id}'";
		if (seat.Policy != "ground")
		{
			throw new ScenarioException($"{where} is a strategist, and a strategist carries no kit");
		}

		return ReadKitObject(where, kit);
	}

	/// <summary>
	/// A kit object, a seat's or a step's <c>loadout</c>'s, checked against the game's
	/// limits (<see cref="ScenarioKit"/>); <paramref name="where"/> says whose, for the error.
	/// </summary>
	private static GdpyrKit ReadKitObject(string where, JsonElement kit)
	{
		if (kit.ValueKind != JsonValueKind.Object)
		{
			throw new ScenarioException($"{where} has a 'kit' that is not an object");
		}

		// The v2 form (docs/LOADOUT_V2.md §9): a build, armour and a rig, sent as written. Its
		// names are the server's to check — it answers a bad one as a bad_request, and a kit
		// that breaks a rule with the rule's own refusal, which a scenario may claim.
		if (kit.TryGetProperty("build", out _) || kit.TryGetProperty("rig", out _)
			|| (kit.TryGetProperty("armour", out JsonElement armour) && armour.ValueKind == JsonValueKind.Object))
		{
			foreach (JsonProperty field in kit.EnumerateObject())
			{
				if (field.Name is not ("build" or "armour" or "rig"))
				{
					throw new ScenarioException($"{where}: a v2 kit takes build, armour and rig, not '{field.Name}'");
				}
			}

			return new GdpyrKit { Json = kit.GetRawText() };
		}

		var read = new GdpyrKit();
		foreach (JsonProperty field in kit.EnumerateObject())
		{
			switch (field.Name)
			{
				case "primary" when field.Value.ValueKind == JsonValueKind.String:
					read.Primary = field.Value.GetString();
					break;
				case "armour" when field.Value.ValueKind == JsonValueKind.String:
					read.Armour = field.Value.GetString();
					break;
				case "magazines" when field.Value.ValueKind == JsonValueKind.Number
					&& field.Value.TryGetInt32(out int magazines):
					read.Magazines = magazines;
					break;
				case "grenades" when field.Value.ValueKind == JsonValueKind.Number
					&& field.Value.TryGetInt32(out int grenades):
					read.Grenades = grenades;
					break;
				default:
					throw new ScenarioException($"{where}: kit field '{field.Name}' is not primary, magazines,"
						+ " grenades or armour, or has the wrong type");
			}
		}

		if (Array.IndexOf(ScenarioKit.Primaries, read.Primary) < 0)
		{
			throw new ScenarioException($"{where}: kit primary '{read.Primary}' is not one of"
				+ $" {string.Join(", ", ScenarioKit.Primaries)}");
		}

		if (Array.IndexOf(ScenarioKit.Armours, read.Armour) < 0)
		{
			throw new ScenarioException($"{where}: kit armour '{read.Armour}' is not one of"
				+ $" {string.Join(", ", ScenarioKit.Armours)}");
		}

		if (read.Grenades < 0 || read.Grenades > ScenarioKit.MaxGrenades || read.Magazines < 0
			|| read.Magazines + read.Grenades > ScenarioKit.PouchSlots)
		{
			throw new ScenarioException($"{where}: a kit of {read.Magazines} magazines and {read.Grenades}"
				+ $" grenades does not fit {ScenarioKit.PouchSlots} pouches of which {ScenarioKit.MaxGrenades}"
				+ " may be grenades");
		}

		if (read.Primary == "none" && read.Magazines > 0)
		{
			throw new ScenarioException($"{where}: a kit with no primary carries no magazines");
		}

		return read;
	}

	private static ScenarioScript ReadScript(Scenario scenario, JsonElement seat)
	{
		if (!seat.TryGetProperty("script", out JsonElement script))
		{
			return null;
		}

		if (script.ValueKind == JsonValueKind.String)
		{
			string named = script.GetString();
			string directory = System.IO.Path.GetDirectoryName(scenario.Path) ?? ".";
			string resolved = System.IO.Path.Combine(directory, named);
			if (!System.IO.File.Exists(resolved) && !named.EndsWith(".json", StringComparison.Ordinal))
			{
				resolved += ".json";
			}

			if (!System.IO.File.Exists(resolved))
			{
				throw new ScenarioException($"'{scenario.Name}': no script at '{resolved}'");
			}

			try
			{
				using JsonDocument document = JsonDocument.Parse(System.IO.File.ReadAllText(resolved),
					new JsonDocumentOptions { AllowTrailingCommas = true });
				return ParseScript(scenario, document.RootElement);
			}
			catch (JsonException error)
			{
				throw new ScenarioException($"'{resolved}' is not valid JSON: {error.Message}");
			}
		}

		return ParseScript(scenario, script);
	}

	/// <summary>A script is an array of steps, or an object with <c>steps</c> and <c>repeat</c>.</summary>
	public static ScenarioScript ParseScript(Scenario scenario, JsonElement element)
	{
		bool repeat = true;
		JsonElement steps = element;

		if (element.ValueKind == JsonValueKind.Object)
		{
			repeat = !element.TryGetProperty("repeat", out JsonElement value)
				|| value.ValueKind != JsonValueKind.False;

			if (!element.TryGetProperty("steps", out steps))
			{
				throw new ScenarioException($"'{scenario.Name}': a script object needs 'steps'");
			}
		}

		if (steps.ValueKind != JsonValueKind.Array)
		{
			throw new ScenarioException($"'{scenario.Name}': a script is an array of steps");
		}

		var read = new List<ScriptStep>();
		foreach (JsonElement step in steps.EnumerateArray())
		{
			if (step.ValueKind != JsonValueKind.Object)
			{
				throw new ScenarioException($"'{scenario.Name}': every script step is an object");
			}

			var parsed = new ScriptStep
			{
				Ticks = Math.Max(Int(step, "ticks", 1), 1),
				HasInput = step.TryGetProperty("move", out _) || step.TryGetProperty("look", out _)
					|| step.TryGetProperty("buttons", out _) || step.TryGetProperty("look_at", out _),
				Commands = ReadCommands(scenario, step),
			};

			ReadLoadout(scenario, step, ref parsed);
			ReadVehicleStep(scenario, step, ref parsed);

			if (step.TryGetProperty("move", out JsonElement move) && move.ValueKind == JsonValueKind.Array
				&& move.GetArrayLength() >= 2)
			{
				parsed.MoveX = (float)move[0].GetDouble();
				parsed.MoveZ = (float)move[1].GetDouble();
			}

			if (step.TryGetProperty("look", out JsonElement look) && look.ValueKind == JsonValueKind.Object)
			{
				parsed.DeltaYaw = (float)Number(look, "dyaw", 0d);
				parsed.DeltaPitch = (float)Number(look, "dpitch", 0d);
			}

			if (step.TryGetProperty("buttons", out JsonElement buttons)
				&& buttons.ValueKind == JsonValueKind.Array)
			{
				var names = new List<string>();
				foreach (JsonElement button in buttons.EnumerateArray())
				{
					if (button.ValueKind == JsonValueKind.String)
					{
						names.Add(button.GetString());
					}
				}

				parsed.Buttons = names.ToArray();
			}

			read.Add(parsed);
		}

		return new ScenarioScript(read, repeat);
	}

	/// <summary>
	/// A ground step's <c>vehicle</c> — a kind to ask the kiosk for — and <c>look_at</c>, a
	/// point to keep the eye on (docs/GROUND_VEHICLES.md §11). A step looks by deltas or at a
	/// point, not both.
	/// </summary>
	private static void ReadVehicleStep(Scenario scenario, JsonElement step, ref ScriptStep parsed)
	{
		if (step.TryGetProperty("vehicle", out JsonElement vehicle))
		{
			parsed.Vehicle = vehicle.ValueKind == JsonValueKind.String ? vehicle.GetString() : null;
			if (ScenarioVehicles.KindOf(parsed.Vehicle) < 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a step's 'vehicle' is the kind to ask the kiosk for, one of"
					+ $" {string.Join(", ", ScenarioVehicles.Kinds)}");
			}
		}

		if (!step.TryGetProperty("look_at", out JsonElement _))
		{
			return;
		}

		parsed.LookAt = Numbers(step, "look_at", null);
		if (parsed.LookAt is not { Length: 3 })
		{
			throw new ScenarioException($"'{scenario.Name}': a step's 'look_at' is a point of the map, [x, y, z]");
		}

		if (step.TryGetProperty("look", out JsonElement _))
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a step looks by 'look', its deltas, or at 'look_at', a point; not both");
		}
	}

	/// <summary>
	/// A ground step's <c>loadout</c>, as the op takes it (docs/LOADOUT.md §9):
	/// <c>{"kit": {...}, "when": "locker"}</c>, <c>when</c> defaulting to the locker.
	/// </summary>
	private static void ReadLoadout(Scenario scenario, JsonElement step, ref ScriptStep parsed)
	{
		if (!step.TryGetProperty("loadout", out JsonElement loadout))
		{
			return;
		}

		string where = $"'{scenario.Name}': a step's 'loadout'";
		if (loadout.ValueKind != JsonValueKind.Object || !loadout.TryGetProperty("kit", out JsonElement kit))
		{
			throw new ScenarioException($"{where} is an object naming its 'kit', and 'when' it is taken");
		}

		foreach (JsonProperty field in loadout.EnumerateObject())
		{
			if (field.Name is not ("kit" or "when"))
			{
				throw new ScenarioException($"{where} has no field '{field.Name}'; it takes 'kit' and 'when'");
			}
		}

		parsed.Loadout = ReadKitObject(where, kit);
		parsed.LoadoutWhen = Text(loadout, "when", ScenarioKit.Whens[0]);
		if (Array.IndexOf(ScenarioKit.Whens, parsed.LoadoutWhen) < 0)
		{
			throw new ScenarioException($"{where}: 'when' is one of {string.Join(", ", ScenarioKit.Whens)},"
				+ $" not '{parsed.LoadoutWhen}'");
		}
	}

	/// <summary>A strategist step's <c>commands</c>, each checked for what its kind needs; null when the step has none.</summary>
	private static ScriptCommand[] ReadCommands(Scenario scenario, JsonElement step)
	{
		if (!step.TryGetProperty("commands", out JsonElement commands))
		{
			return null;
		}

		if (commands.ValueKind != JsonValueKind.Array)
		{
			throw new ScenarioException($"'{scenario.Name}': a step's 'commands' is an array");
		}

		var read = new List<ScriptCommand>();
		foreach (JsonElement element in commands.EnumerateArray())
		{
			if (element.ValueKind != JsonValueKind.Object)
			{
				throw new ScenarioException($"'{scenario.Name}': every command in a step is an object");
			}

			var command = new ScriptCommand
			{
				Cmd = Text(element, "cmd", null),
				Kind = Text(element, "kind", "move"),
				Units = Labels(scenario, element, "units"),
				Vehicle = Text(element, "vehicle", null),
				Target = Numbers(element, "target", Array.Empty<float>()),
				Mode = Text(element, "mode", null),
				Structure = Text(element, "structure", null),
				Yaw = (float)Number(element, "yaw", 0.0),
				Slot = (int)Number(element, "slot", -1.0),
				Unit = Text(element, "unit", null),
				Barracks = (int)Number(element, "barracks", 0.0),
				Every = (int)Number(element, "every", -1.0),
				Squad = (int)Number(element, "squad", 0.0),
				Squads = Squads(scenario, element),
				Staging = Numbers(element, "staging", Array.Empty<float>()),
			};

			if (Array.IndexOf(ScriptCommand.Names, command.Cmd) < 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a step's command is one of {string.Join(", ", ScriptCommand.Names)},"
					+ $" not '{command.Cmd ?? "nothing"}'");
			}

			if (command.Cmd == "train")
			{
				if (command.Slot < 0 || Array.IndexOf(ScriptCommand.Trained, command.Unit) < 0)
				{
					throw new ScenarioException(
						$"'{scenario.Name}': a 'train' command names a structure 'slot' and a 'unit', one of"
						+ $" {string.Join(", ", ScriptCommand.Trained)}");
				}

				read.Add(command);
				continue;
			}

			if (command.Cmd is "production" or "squad_order")
			{
				CheckProductionOrSquadOrder(scenario, command);
				read.Add(command);
				continue;
			}

			// The side's default for new units names no units; everything else does.
			if (command.Units.Length == 0 && command.Cmd != "autonomy_default")
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a '{command.Cmd}' command names its units by spawn label, in 'units'");
			}

			if (command.Cmd is "autonomy" or "autonomy_default" && Array.IndexOf(ScriptCommand.Modes, command.Mode) < 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': an '{command.Cmd}' command's 'mode' is \"on\" or \"off\"");
			}

			if (command.Cmd == "squad"
				&& (command.Squad < 1 || command.Squad > 8 || Array.IndexOf(ScriptCommand.SquadModes, command.Mode) < 0))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a 'squad' command names its 'squad', 1-8, and a 'mode', one of"
					+ $" {string.Join(", ", ScriptCommand.SquadModes)}");
			}

			if (command.Cmd == "embark" && command.Vehicle == null)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': an 'embark' command names the vehicle to get into, by spawn label, in 'vehicle'");
			}

			if (command.Cmd == "construct"
				&& (Array.IndexOf(ScriptCommand.Structures, command.Structure) < 0 || command.Target.Length < 2))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a 'construct' command names its 'structure', one of"
					+ $" {string.Join(", ", ScriptCommand.Structures)}, and a 'target' of [x, z]");
			}

			if (command.Cmd == "order")
			{
				if (Array.IndexOf(ScriptCommand.OrderKinds, command.Kind) < 0)
				{
					throw new ScenarioException(
						$"'{scenario.Name}': an order's 'kind' is one of {string.Join(", ", ScriptCommand.OrderKinds)}");
				}

				if (command.Kind != "stop" && command.Target.Length < 2)
				{
					throw new ScenarioException(
						$"'{scenario.Name}': a '{command.Kind}' order needs a 'target' of [x, z]");
				}
			}

			read.Add(command);
		}

		return read.ToArray();
	}

	/// <summary>
	/// A <c>production</c> rule (docs/SQUADS.md §9): a unit a site makes, by name, every so many
	/// seconds, 0 removing it, at a barracks or a structure slot, to a squad 1–8 or none. A
	/// <c>squad_order</c>: squads 1–8, a kind, and a target unless it is a stop; a staging point
	/// is <c>[x, z]</c> when given. Neither names units.
	/// </summary>
	private static void CheckProductionOrSquadOrder(Scenario scenario, ScriptCommand command)
	{
		if (command.Units.Length > 0)
		{
			throw new ScenarioException($"'{scenario.Name}': a '{command.Cmd}' command names no 'units'");
		}

		if (command.Cmd == "production")
		{
			if (ScriptCommand.ProducedTier(command.Unit) < 0 || command.Every < 0 || command.Squad < 0
				|| command.Squad > 8 || command.Barracks < 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a 'production' command names a 'unit', one of"
					+ $" {string.Join(", ", ScriptCommand.ProducedUnits)} (or rifleman), 'every' in seconds (0 removes"
					+ " the rule), a 'barracks' or a structure 'slot', and optionally a 'squad', 1-8");
			}

			return;
		}

		if (command.Squads.Length == 0 || Array.IndexOf(ScriptCommand.SquadKinds, command.Kind) < 0
			|| (command.Kind != "stop" && command.Target.Length < 2)
			|| (command.Staging.Length != 0 && command.Staging.Length != 2))
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a 'squad_order' names its 'squads', 1-8, a 'kind', one of"
				+ $" {string.Join(", ", ScriptCommand.SquadKinds)}, a 'target' of [x, z] unless it is a stop,"
				+ " and optionally a 'staging' of [x, z]");
		}
	}

	/// <summary>A <c>squad_order</c>'s squads: an array of numbers, 1–8.</summary>
	private static int[] Squads(Scenario scenario, JsonElement element)
	{
		if (!element.TryGetProperty("squads", out JsonElement value))
		{
			return Array.Empty<int>();
		}

		if (value.ValueKind != JsonValueKind.Array)
		{
			throw new ScenarioException($"'{scenario.Name}': a command's 'squads' is an array of squads, 1-8");
		}

		var read = new List<int>();
		foreach (JsonElement squad in value.EnumerateArray())
		{
			if (!squad.TryGetInt32(out int number) || number < 1 || number > 8)
			{
				throw new ScenarioException($"'{scenario.Name}': a command's 'squads' are numbers 1-8");
			}

			read.Add(number);
		}

		return read.ToArray();
	}

	/// <summary>
	/// A script drives its seat the only way the seat can be driven: a ground seat by
	/// input, a strategist seat by commands. The other kind of step would do nothing,
	/// silently, which is a scenario that tests less than it says.
	/// </summary>
	private static void CheckScriptFits(Scenario scenario, ScenarioSeat seat)
	{
		if (seat.Script == null)
		{
			return;
		}

		bool strategist = seat.Policy == "strategist";
		foreach (ScriptStep step in seat.Script.Steps)
		{
			if (strategist && (step.HasInput || step.Loadout != null || step.Vehicle != null))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': seat '{seat.Id}' is a strategist; its script's steps carry 'commands',"
					+ " not 'move', 'look', 'look_at', 'buttons', 'loadout' or 'vehicle'");
			}

			if (!strategist && step.Commands != null)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': seat '{seat.Id}' is a ground seat; only a strategist seat's script carries 'commands'");
			}
		}
	}

	/// <summary>
	/// Every label a strategist script names is a unit spawn's (docs/VEHICLES.md §11) —
	/// checked here, not when the command would have been sent, so a typo is exit 2
	/// before a server is started rather than a command that finds nobody half a round in.
	/// </summary>
	private static void CheckLabels(Scenario scenario)
	{
		var labels = new HashSet<string>(StringComparer.Ordinal);
		foreach (ScenarioSpawn spawn in scenario.Spawns)
		{
			// A crew vehicle's label is a seat placement's to name, not a strategist's command's.
			if (spawn.Id != null && spawn.Unit != null)
			{
				labels.Add(spawn.Id);
			}
		}

		foreach (ScenarioSeat seat in scenario.Seats)
		{
			for (int i = 0; seat.Script != null && i < seat.Script.Steps.Count; i++)
			{
				ScriptCommand[] commands = seat.Script.Steps[i].Commands;
				for (int c = 0; commands != null && c < commands.Length; c++)
				{
					foreach (string unit in commands[c].Units)
					{
						RequireLabel(scenario, labels, unit, commands[c].Cmd);
					}

					if (commands[c].Vehicle != null)
					{
						RequireLabel(scenario, labels, commands[c].Vehicle, commands[c].Cmd);
					}
				}
			}
		}
	}

	private static void RequireLabel(Scenario scenario, HashSet<string> labels, string label, string command)
	{
		if (!labels.Contains(label))
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a '{command}' command names '{label}', and no unit spawn has that 'id'");
		}
	}

	/// <summary>An array of strings: spawn labels. Anything that is not a string is a mistake worth a sentence.</summary>
	private static string[] Labels(Scenario scenario, JsonElement element, string name)
	{
		if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<string>();
		}

		var read = new List<string>();
		foreach (JsonElement label in value.EnumerateArray())
		{
			if (label.ValueKind != JsonValueKind.String)
			{
				throw new ScenarioException($"'{scenario.Name}': a command's '{name}' are spawn labels, which are strings");
			}

			read.Add(label.GetString());
		}

		return read.ToArray();
	}

	private static void ReadSpawns(Scenario scenario, JsonElement root)
	{
		if (!root.TryGetProperty("spawns", out JsonElement spawns) || spawns.ValueKind != JsonValueKind.Array)
		{
			return;
		}

		foreach (JsonElement element in spawns.EnumerateArray())
		{
			if (element.ValueKind != JsonValueKind.Object)
			{
				throw new ScenarioException($"'{scenario.Name}': every entry in 'spawns' is an object");
			}

			var spawn = new ScenarioSpawn
			{
				Peer = Text(element, "peer", null),
				Unit = Text(element, "unit", null),
				Structure = Text(element, "structure", null),
				Yaw = (float)Number(element, "yaw", 0.0),
				Team = Text(element, "team", "strategist"),
				Order = Text(element, "order", "none"),
				Autonomy = Text(element, "autonomy", null),
				At = Numbers(element, "at", new[] { 0f, 0f, 0f }),
				Look = Numbers(element, "look", new[] { 0f, 0f }),
				Id = Text(element, "id", null),
				Aboard = Text(element, "aboard", null),
				Seat = Text(element, "seat", null),
				Vehicle = Text(element, "vehicle", null),
				Health = (float)Number(element, "health", 0.0),
				Squad = (int)Number(element, "squad", 0.0),
				HasAt = element.TryGetProperty("at", out _),
				HasLook = element.TryGetProperty("look", out _),
			};

			int named = (spawn.Peer != null ? 1 : 0) + (spawn.Unit != null ? 1 : 0) + (spawn.Structure != null ? 1 : 0)
				+ (spawn.Vehicle != null ? 1 : 0);
			if (named != 1)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a spawn names exactly one of a 'peer' (a seat to place), a 'unit',"
					+ " a 'structure' or a 'vehicle'");
			}

			if (element.TryGetProperty("health", out JsonElement health)
				&& (spawn.Vehicle == null || !health.TryGetDouble(out double given) || given <= 0d))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': only a vehicle spawn takes a 'health', and it is above 0");
			}

			ReadSeatInVehicle(scenario, element, spawn);
			CheckCrewVehicle(scenario, spawn);

			if (spawn.Autonomy != null && (spawn.Unit == null || Array.IndexOf(ScriptCommand.Modes, spawn.Autonomy) < 0))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a spawn's 'autonomy' is \"on\" or \"off\", and only a unit has one");
			}

			CheckVehicleFields(scenario, spawn);
			CheckSquadField(scenario, element, spawn);
			scenario.Spawns.Add(spawn);
		}
	}

	/// <summary>
	/// A spawn's <c>squad</c> (docs/SQUADS.md §9): a strategist unit's, 1–8, and it needs a
	/// strategist seat to join as — the one its <c>seat</c> names, or the scenario's only one —
	/// who owns the squad from then, so the side's computer strategist leaves its members alone.
	/// </summary>
	private static void CheckSquadField(Scenario scenario, JsonElement element, ScenarioSpawn spawn)
	{
		if (!element.TryGetProperty("squad", out _))
		{
			return;
		}

		if (spawn.Unit == null || spawn.Team != "strategist" || spawn.Squad < 1 || spawn.Squad > 8)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a spawn's 'squad' is a strategist unit's, 1-8");
		}

		if (LoaderOf(scenario, spawn) == null)
		{
			throw new ScenarioException(spawn.Seat != null
				? $"'{scenario.Name}': a spawn joins its squad as seat '{spawn.Seat}', and no strategist seat has that id"
				: $"'{scenario.Name}': a spawn starts in squad {spawn.Squad}, and there is not exactly one strategist"
					+ " seat for it to join as; attach one, or name it in the spawn's 'seat'");
		}
	}

	/// <summary>
	/// A spawn's label and what it starts aboard (docs/VEHICLES.md §11). A label is a unit
	/// spawn's and unique. <c>aboard</c> names an earlier unit spawn — earlier, because the
	/// vehicle has to be on the field to be got into — that is not itself aboard
	/// anything, and needs a strategist seat for the cargo to answer to: one a vehicle's
	/// loader has gone is unloaded on its first tick (§5.3), so a scenario with nobody to
	/// load it would test the orphan rule and nothing else.
	/// </summary>
	private static void CheckVehicleFields(Scenario scenario, ScenarioSpawn spawn)
	{
		if (((spawn.Aboard != null || spawn.Seat != null) && spawn.Unit == null)
			|| (spawn.Id != null && spawn.Unit == null && spawn.Vehicle == null))
		{
			throw new ScenarioException(
				$"'{scenario.Name}': only a unit spawn takes an 'aboard' or a strategist 'seat', and only a unit"
				+ " or a vehicle spawn an 'id'");
		}

		if (spawn.Id != null && FindSpawn(scenario, spawn.Id) != null)
		{
			throw new ScenarioException($"'{scenario.Name}': two spawns have the id '{spawn.Id}'");
		}

		if (spawn.Seat != null && spawn.Aboard == null && spawn.Squad == 0)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a spawn's 'seat' is the strategist seat that loaded it or that it joins its squad"
				+ " as, and it is aboard nothing and in no squad");
		}

		if (spawn.Aboard == null)
		{
			return;
		}

		ScenarioSpawn vehicle = FindSpawn(scenario, spawn.Aboard);
		if (vehicle == null || vehicle.Unit == null || spawn.Aboard == spawn.Id)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a spawn starts aboard '{spawn.Aboard}', which is not the 'id' of an earlier unit spawn");
		}

		if (vehicle.Aboard != null)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': '{spawn.Aboard}' is itself aboard '{vehicle.Aboard}'; nothing rides in a passenger");
		}

		if (LoaderOf(scenario, spawn) == null)
		{
			throw new ScenarioException(spawn.Seat != null
				? $"'{scenario.Name}': a spawn is loaded by seat '{spawn.Seat}', and no strategist seat has that id"
				: $"'{scenario.Name}': a spawn starts aboard '{spawn.Aboard}', and there is not exactly one strategist"
					+ " seat for its cargo to answer to; attach one, or name it in the spawn's 'seat'");
		}
	}

	/// <summary>
	/// A seat placement's <c>seat</c>: <c>{"vehicle": "truck", "role": "gunner"}</c>, the crew
	/// vehicle by an earlier vehicle spawn's label (docs/GROUND_VEHICLES.md §11). A unit
	/// spawn's <c>seat</c> is a strategist seat's id, a string, and is read with the unit.
	/// </summary>
	private static void ReadSeatInVehicle(Scenario scenario, JsonElement element, ScenarioSpawn spawn)
	{
		if (!element.TryGetProperty("seat", out JsonElement seat) || seat.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		string where = $"'{scenario.Name}': a spawn's 'seat'";
		if (spawn.Peer == null)
		{
			throw new ScenarioException($"{where} in a vehicle is a seat placement's: only a 'peer' sits in one");
		}

		foreach (JsonProperty field in seat.EnumerateObject())
		{
			if (field.Name is not ("vehicle" or "role"))
			{
				throw new ScenarioException($"{where} has no field '{field.Name}'; it takes 'vehicle' and 'role'");
			}
		}

		spawn.SeatVehicle = Text(seat, "vehicle", null);
		spawn.SeatRole = Text(seat, "role", null);
		if (spawn.SeatVehicle == null || spawn.SeatRole == null)
		{
			throw new ScenarioException(
				$"{where} is {{\"vehicle\": <a vehicle spawn's id>, \"role\": <driver, gunner or passenger>}}");
		}
	}

	/// <summary>
	/// A crew vehicle spawn's kind and health, and a seat placement's vehicle and role
	/// (docs/GROUND_VEHICLES.md §11): the vehicle an earlier vehicle spawn's — earlier, because
	/// it has to be on the field to be sat in — the role one its kind has, and no seat sat in
	/// twice.
	/// </summary>
	private static void CheckCrewVehicle(Scenario scenario, ScenarioSpawn spawn)
	{
		if (spawn.Vehicle != null)
		{
			int kind = ScenarioVehicles.KindOf(spawn.Vehicle);
			if (kind < 0)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a vehicle spawn's 'vehicle' is one of {string.Join(", ", ScenarioVehicles.Kinds)},"
					+ $" not '{spawn.Vehicle}'");
			}

			if (spawn.Health > ScenarioVehicles.MaxHealth[kind])
			{
				throw new ScenarioException(
					$"'{scenario.Name}': a {spawn.Vehicle}'s 'health' is above 0 and at most"
					+ $" {ScenarioVehicles.MaxHealth[kind]:0}; left out, it is full");
			}
		}

		if (spawn.SeatVehicle == null)
		{
			return;
		}

		ScenarioSpawn vehicle = FindSpawn(scenario, spawn.SeatVehicle);
		if (vehicle?.Vehicle == null)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': a seat is in '{spawn.SeatVehicle}', which is not the 'id' of an earlier vehicle spawn");
		}

		string[] roles = ScenarioVehicles.Roles[ScenarioVehicles.KindOf(vehicle.Vehicle)];
		string role = ScenarioVehicles.Role(spawn.SeatRole);
		if (Array.IndexOf(roles, role) < 0)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': the {vehicle.Vehicle} has no '{spawn.SeatRole}' seat; its seats are"
				+ $" {string.Join(", ", roles)}");
		}

		int seats = 0;
		int taken = 0;
		foreach (string each in roles)
		{
			seats += each == role ? 1 : 0;
		}

		foreach (ScenarioSpawn earlier in scenario.Spawns)
		{
			if (earlier.SeatVehicle == spawn.SeatVehicle && ScenarioVehicles.Role(earlier.SeatRole) == role)
			{
				taken++;
			}
		}

		if (taken >= seats)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': two spawns sit in '{spawn.SeatVehicle}''s {role} seat, and it has {seats}");
		}
	}

	/// <summary>The earlier spawn with this label — a unit's or a crew vehicle's — or null.</summary>
	public static ScenarioSpawn FindSpawn(Scenario scenario, string id)
	{
		foreach (ScenarioSpawn spawn in scenario.Spawns)
		{
			if (spawn.Id == id)
			{
				return spawn;
			}
		}

		return null;
	}

	/// <summary>
	/// The strategist seat a spawn aboard a vehicle was loaded by, or a spawn into a squad joins
	/// as: the one its <c>seat</c> names, or the scenario's only strategist seat; null when that
	/// is nobody.
	/// </summary>
	public static ScenarioSeat LoaderOf(Scenario scenario, ScenarioSpawn spawn)
	{
		ScenarioSeat only = null;
		int strategists = 0;
		foreach (ScenarioSeat seat in scenario.Seats)
		{
			if (seat.Policy != "strategist")
			{
				continue;
			}

			if (spawn.Seat != null && seat.Id == spawn.Seat)
			{
				return seat;
			}

			only = seat;
			strategists++;
		}

		return spawn.Seat == null && strategists == 1 ? only : null;
	}

	private static void ReadAssertions(Scenario scenario, JsonElement root)
	{
		if (!root.TryGetProperty("assert", out JsonElement asserts) || asserts.ValueKind != JsonValueKind.Array)
		{
			return;
		}

		foreach (JsonElement element in asserts.EnumerateArray())
		{
			scenario.Assertions.Add(ReadAssertion(scenario, element));
		}
	}

	private static Assertion ReadAssertion(Scenario scenario, JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object)
		{
			throw new ScenarioException($"'{scenario.Name}': every entry in 'assert' is an object");
		}

		string metric = Text(element, "metric", null);
		if (string.IsNullOrWhiteSpace(metric))
		{
			throw new ScenarioException($"'{scenario.Name}': every assertion names a 'metric'");
		}

		string opName = Text(element, "op", ">=");
		AssertionOp? op = AssertionEvaluator.ParseOp(opName);
		if (op == null)
		{
			throw new ScenarioException(
				$"'{scenario.Name}': no operator '{opName}'. The vocabulary is ==, !=, <, <=, >, >=,"
				+ " between, percentile and over_seeds — and deliberately nothing that names a tick"
				+ " (docs/AGENT_API.md §3)");
		}

		var assertion = new Assertion
		{
			Metric = metric,
			Op = op.Value,
			Percentile = Number(element, "p", 50d),
			Fraction = Number(element, "fraction", 1d),
			Tolerance = Number(element, "tolerance", 1e-4d),
		};

		if (element.TryGetProperty("relative_to", out JsonElement relative))
		{
			string reference = relative.ValueKind == JsonValueKind.String ? relative.GetString() : null;
			if (string.IsNullOrWhiteSpace(reference))
			{
				throw new ScenarioException(
					$"'{scenario.Name}': '{metric}' has a 'relative_to' that names no metric");
			}

			assertion.RelativeTo = reference;
		}

		if (element.TryGetProperty("cmp", out JsonElement cmp) && cmp.ValueKind == JsonValueKind.String)
		{
			AssertionOp? comparison = AssertionEvaluator.ParseOp(cmp.GetString());
			if (comparison == null || comparison.Value is AssertionOp.Between or AssertionOp.Percentile
				or AssertionOp.OverSeeds)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': '{cmp.GetString()}' is not a comparison a distributional"
					+ " operator can apply");
			}

			assertion.Comparison = comparison.Value;
		}

		if (assertion.Op == AssertionOp.Between)
		{
			float[] range = Numbers(element, "value", null);
			if (range == null || range.Length < 2)
			{
				throw new ScenarioException(
					$"'{scenario.Name}': 'between' takes a two-element value, e.g. [100, 400]");
			}

			assertion.Range = new double[] { range[0], range[1] };
			if (assertion.Range[0] > assertion.Range[1])
			{
				throw new ScenarioException($"'{scenario.Name}': 'between' has its bounds the wrong way round");
			}
		}
		else
		{
			if (!element.TryGetProperty("value", out JsonElement value) || !value.TryGetDouble(out double number))
			{
				throw new ScenarioException($"'{scenario.Name}': '{metric}' needs a numeric 'value'");
			}

			assertion.Value = number;
		}

		if (assertion.Op == AssertionOp.OverSeeds && (assertion.Fraction <= 0d || assertion.Fraction > 1d))
		{
			throw new ScenarioException(
				$"'{scenario.Name}': 'over_seeds' takes a fraction in (0,1], not {assertion.Fraction}");
		}

		return assertion;
	}

	// ---- json helpers ------------------------------------------------------

	private static string Text(JsonElement root, string name, string fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: fallback;

	private static int Int(JsonElement root, string name, int fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed)
			? parsed
			: fallback;

	private static double Number(JsonElement root, string name, double fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.TryGetDouble(out double parsed)
			? parsed
			: fallback;

	private static float[] Numbers(JsonElement root, string name, float[] fallback)
	{
		if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
		{
			return fallback;
		}

		var read = new float[value.GetArrayLength()];
		int at = 0;
		foreach (JsonElement element in value.EnumerateArray())
		{
			read[at++] = element.TryGetDouble(out double parsed) ? (float)parsed : 0f;
		}

		return read;
	}
}
