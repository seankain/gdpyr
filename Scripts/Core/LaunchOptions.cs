using System.Collections.Generic;

namespace Gdpyr.Core;

/// <summary>How this process takes part in a session.</summary>
public enum LaunchMode
{
	/// <summary>
	/// No networking. What a build launched with no flags parses as — which now means
	/// the main menu, where the player picks one of the other three or a round on
	/// their own (<see cref="Session"/>) — and the editor default.
	/// </summary>
	Offline,

	/// <summary>Authoritative simulation, no local player. What runs on the EC2 box.</summary>
	Server,

	/// <summary>Connects to a remote authority.</summary>
	Client,

	/// <summary>Authority plus a local player, for solo testing without a second machine.</summary>
	Listen,
}

/// <summary>
/// The parsed command line. Deliberately engine-free so it can be unit-tested
/// without Godot; <see cref="Bootstrap"/> is the only thing that reads the real
/// process arguments.
/// </summary>
public sealed class LaunchOptions
{
	public const int DefaultPort = 7777;
	public const string DefaultHost = "127.0.0.1";

	/// <summary>Where the agent channel binds unless told otherwise (docs/AGENT_API.md §4.1).</summary>
	public const string AgentLoopbackHost = "127.0.0.1";

	/// <summary>The port the design names, and what a bare <c>--agent-api</c> would use if it took no value.</summary>
	public const int DefaultAgentPort = 7900;

	public const string Usage =
		"usage: gdpyr [--server [port]] | [--client <host[:port]>] | [--listen [port]]\n" +
		"             [--bots <ground>[:<strategists>]] | [--no-bots]\n" +
		"             [--bot-ai legacy|htn] [--bot-kits default|role] [--unit-autonomy on|off]\n" +
"             [--unit-pacing on|off]\n" +
		"             [--name <text>] [--no-advertise]\n" +
		"             [--agent-api [host:]port] [--agent-token <token>]\n" +
		"             [--agent-unbounded] [--agent-omniscient]\n" +
		"             [--record <name>] | [--playdemo <name>]\n" +
		"             [--spectate] [--ai-debug | --no-ai-debug]\n" +
		"             [--practice] [--map <map>] | [--edit [name]]\n" +
		"             [--map-upload-token <token>]\n" +
		"  --server [port]         headless authority, no local player (default port 7777)\n" +
		"  --client <host[:port]>  connect to a server\n" +
		"  --listen [port]         authority plus a local player\n" +
		"  --bots <n>[:<m>]        fill each side to n ground and m strategists with bots\n" +
		"  --no-bots               no computer players, whatever the game mode says\n" +
		"  --bot-ai legacy|htn     what computer players decide with; htn by default (docs/HTN_BOTS.md)\n" +
		"  --bot-kits default|role what htn ground bots carry: one for their role, by default, or the default kit (docs/LOADOUT.md)\n" +
		"  --unit-autonomy on|off  whether new units use tactics on their own; on by default (docs/TACTICS.md)\n" +
"  --unit-pacing on|off    whether units pace their fire and spread out; off by default (docs/ENGAGEMENT.md)\n" +
		"  --name <text>           what this server calls itself in the browser (default: the hostname)\n" +
		"  --no-advertise          do not answer LAN discovery; the address still works\n" +
		"  --agent-api [host:]port listen for external policies (docs/AGENT_API.md); loopback by default\n" +
		"  --agent-token <token>   required for a non-loopback agent bind\n" +
		"  --agent-unbounded       lift the turn-rate and APM ceilings; research runs only\n" +
		"  --agent-omniscient      drop the fog for attached seats; labelled as cheating\n" +
		"  --record <name>         record a demo of the round from the first tick (docs/DEMOS.md)\n" +
		"  --playdemo <name>       watch a demo instead of playing; implies no networking\n" +
		"  --spectate              join as a spectator: a free camera and the AI debugger (docs/AI_DEBUG.md)\n" +
		"  --ai-debug              send the bots' plans to spectators; on unless this is a dedicated-server build\n" +
		"  --no-ai-debug           never send them\n" +
		"  --practice              a round on your own, as the menu's Practice offline, with no menu\n" +
		"  --map <map>             play this map, with --server, --listen or --practice: a catalog id, a map's\n" +
		"                          name in user://maps, 8 or more hex digits of its hash, or a path ending .map\n" +
		"  --map-upload-token <t>  with --server: take maps from clients that prove they hold this token, and let\n" +
		"                          them name the next map; 16 characters or more. Off unless given\n" +
		"  --edit [name]           the map editor, on one's own map of that name in user://maps, or a new one\n" +
		"                          by that name; with no name, the editor's list of maps\n" +
		"  (no flags)              the main menu: the servers on this network, or a round on your own\n" +
		"Godot consumes its own arguments first, so these go after a bare `--`:\n" +
		"  gdpyr --headless -- --server 7777 --bots 6:1 --agent-api 7900";

	/// <summary>An offline launch: what you get with no flags, and the value used after a parse failure.</summary>
	public static readonly LaunchOptions Offline = new();

	public LaunchMode Mode { get; private init; } = LaunchMode.Offline;

	/// <summary>Only meaningful for <see cref="LaunchMode.Client"/>.</summary>
	public string Host { get; private init; } = DefaultHost;

	public int Port { get; private init; } = DefaultPort;

	/// <summary>
	/// Ground-force players to keep filled with computer players, humans included
	/// (docs/IMPLEMENTATION_PLAN.md §M3.5). Null means "whatever the game mode
	/// says", which is the difference between a flag that was not given and a flag
	/// that was given as zero.
	/// </summary>
	public int? GroundBots { get; private init; }

	/// <summary>Strategists to keep filled. See <see cref="GroundBots"/>.</summary>
	public int? StrategistBots { get; private init; }

	/// <summary>
	/// What the computer players decide with (docs/HTN_BOTS.md §4.2 rule 6). Null
	/// means "whatever the game mode says", as with <see cref="GroundBots"/>.
	/// </summary>
	public Gdpyr.Sim.BotAi? BotAi { get; private init; }

	/// <summary>
	/// What ground bots carry besides their primary (docs/LOADOUT.md §8). Null means
	/// "whatever the game mode says", as with <see cref="BotAi"/>.
	/// </summary>
	public Gdpyr.Sim.BotKits? BotKits { get; private init; }

	/// <summary>
	/// Whether the strategist side's new units start with micro-autonomy on
	/// (docs/TACTICS.md §5.9). Null means "whatever the game mode says", as with
	/// <see cref="BotAi"/>. A strategist changes it in game, per unit and for new units.
	/// </summary>
	public Gdpyr.Sim.MicroAutonomy? UnitAutonomy { get; private init; }

	/// <summary>
	/// Whether the strategist side's units pace their fire, spacing and ammunition
	/// (docs/ENGAGEMENT.md §4). Null means "whatever the game mode says", as with
	/// <see cref="UnitAutonomy"/>. One setting for the server, under <c>--bot-ai htn</c> only.
	/// </summary>
	public Gdpyr.Sim.UnitPacing? UnitPacing { get; private init; }

	/// <summary>
	/// What this server calls itself in another machine's server browser
	/// (docs/LAN.md §4). Null means "the machine's own name", which is resolved where
	/// the environment is — <c>ServerAdvertiser.DefaultName</c> — rather than here,
	/// so that this class stays engine-free and a parse stays a pure function.
	/// </summary>
	public string ServerName { get; private init; }

	/// <summary>
	/// Whether this process answers LAN discovery queries while it is a server.
	/// On by default: a host nobody can find is the problem the browser exists to
	/// solve. <c>--no-advertise</c> turns it off without changing anything else —
	/// the address still works, because discovery is a convenience and not the
	/// transport.
	///
	/// It is not restricted to a server mode: a process launched with no flags picks
	/// its mode in the main menu, and may end up hosting from there.
	/// </summary>
	public bool Advertise { get; private init; } = true;

	/// <summary>
	/// Port the agent control channel listens on, or null when it was not asked for
	/// (docs/AGENT_API.md §4). The socket can spawn players, issue orders and reset
	/// rounds, so it is off unless it is named and the deploy unit never names it.
	/// </summary>
	public int? AgentPort { get; private init; }

	/// <summary>Address the agent channel binds. Loopback unless a bare <c>--agent-api</c> was given an address.</summary>
	public string AgentHost { get; private init; } = AgentLoopbackHost;

	/// <summary>Shared secret the first frame of an agent session must carry. Null for an unauthenticated loopback bind.</summary>
	public string AgentToken { get; private init; }

	/// <summary>Lifts the turn-rate and APM ceilings an attached seat plays under (docs/AGENT_API.md §7.3).</summary>
	public bool AgentUnbounded { get; private init; }

	/// <summary>Drops the fog for attached seats. Stamped into every observation and every trace.</summary>
	public bool AgentOmniscient { get; private init; }

	/// <summary>
	/// A demo to record from the first tick, or null (docs/DEMOS.md §4.3). This is
	/// how a dedicated server records: it has no console to type <c>record</c> into
	/// and no window to open one in.
	/// </summary>
	public string RecordDemo { get; private init; }

	/// <summary>
	/// A demo to watch instead of playing a round, or null. Implies no networking:
	/// a replay is a file being read, and there is nobody on the other end of it.
	/// </summary>
	public string PlayDemo { get; private init; }

	public bool HasAgentApi => AgentPort.HasValue;

	/// <summary>
	/// Join as a spectator rather than a player (docs/AI_DEBUG.md §2): no character, a
	/// free camera, and the AI debugger. Needs a local player to be one instead of.
	/// </summary>
	public bool Spectate { get; private init; }

	/// <summary>
	/// Whether this authority sends its bots' plans to the spectators who ask
	/// (docs/AI_DEBUG.md §6). <c>--ai-debug</c> or <c>--no-ai-debug</c>, else on for every
	/// build but a dedicated-server export: the box with a public address does not hand
	/// out what its strategist is about to do unless it is told to. A process that is its
	/// own authority — a listen host or an offline round — reads its own bots' plans
	/// either way: they are in its memory, not on a wire.
	/// </summary>
	public bool AiDebug { get; private init; } = true;

	/// <summary>
	/// A round on one's own from the command line: what the main menu's "Practice
	/// offline" does, with no menu (docs/LEVEL_EDITOR.md §8.7). The mode is
	/// <see cref="LaunchMode.Offline"/>; this is what says to play rather than show the menu.
	/// </summary>
	public bool Practice { get; private init; }

	/// <summary>
	/// The map to play, as it was typed, or null for the catalog's default
	/// (docs/LEVEL_EDITOR.md §9.5): a catalog id, a library name, 8 or more hex digits of
	/// a hash, or a path ending <c>.map</c>. Its syntax is checked here
	/// (<see cref="Gdpyr.Sim.Level.MapNames.TryParseReference"/>); what it names is
	/// <c>MapLibrary</c>'s to find, and a reference that names nothing is fatal there.
	/// </summary>
	public string MapReference { get; private init; }

	/// <summary>
	/// The secret a client proves it holds before this server takes a map from it, or lets it name
	/// the next one (docs/LEVEL_EDITOR.md §9.5, LE-D18): <c>--map-upload-token</c>. Null, and the
	/// server takes no map from anyone, unless it was given: the upload is write access to a box
	/// with a public address, and the deploy unit never names it. Only for
	/// <see cref="LaunchMode.Server"/>. Never printed.
	/// </summary>
	public string MapUploadToken { get; private init; }

	/// <summary>
	/// The map editor, from the command line (docs/LEVEL_EDITOR.md §8.1): <c>--edit</c>, with
	/// no menu. The mode is <see cref="LaunchMode.Offline"/>; nothing is played.
	/// </summary>
	public bool Edit { get; private init; }

	/// <summary>
	/// The map <c>--edit</c> opens, a library name (<see cref="Gdpyr.Sim.Level.MapNames.TryParseName"/>):
	/// one's own map of that name, or a new one by it. Null for the editor's list of maps.
	/// </summary>
	public string EditName { get; private init; }

	/// <summary>Null when parsing succeeded; a one-line diagnostic otherwise.</summary>
	public string Error { get; private init; }

	public bool IsServer => Mode is LaunchMode.Server or LaunchMode.Listen;

	public bool HasLocalPlayer => Mode is LaunchMode.Client or LaunchMode.Listen or LaunchMode.Offline;

	/// <summary>
	/// The options the main menu works from once the player has left a round for it
	/// (docs/LAN.md §4.3): what a launch with no flags parses to, with every setting that
	/// configures a round kept.
	///
	/// A command line says two kinds of thing. Some say what this launch does: the mode
	/// and its address, a demo to watch or to record, a spectator's seat, a practice round,
	/// its map, the agent channel, the map editor. Those have been done — the round they
	/// opened is the one that has just been left — and the menu chooses what comes next.
	/// The rest say how this process plays whatever it plays: its bots, what they decide
	/// with and carry, the units' autonomy and pacing, the AI debugger, the name it
	/// answers discovery with and whether it answers at all. Those hold for the next
	/// round as they did for the first.
	///
	/// The port is the one value of the first kind that is kept, and only for a launch
	/// that listened on it: the port a host was told to use is where its menu hosts
	/// again. A client's was its server's, and the menu hosts on the default.
	/// </summary>
	public LaunchOptions ForMenu() => new()
	{
		Mode = LaunchMode.Offline,
		Port = IsServer ? Port : DefaultPort,
		GroundBots = GroundBots,
		StrategistBots = StrategistBots,
		BotAi = BotAi,
		BotKits = BotKits,
		UnitAutonomy = UnitAutonomy,
		UnitPacing = UnitPacing,
		ServerName = ServerName,
		Advertise = Advertise,
		AiDebug = AiDebug,
	};

	public override string ToString()
	{
		string mode = Mode switch
		{
			LaunchMode.Client => $"{Mode} -> {Host}:{Port}",
			LaunchMode.Server or LaunchMode.Listen => $"{Mode} on port {Port}",
			_ => Mode.ToString(),
		};

		if (GroundBots is not null || StrategistBots is not null)
		{
			mode += $" | bots {Describe(GroundBots)} ground, {Describe(StrategistBots)} strategist";
		}

		if (BotAi is { } ai)
		{
			mode += $" | bot ai {Gdpyr.Sim.BotAiNames.Name(ai)}";
		}

		if (BotKits is { } kits)
		{
			mode += $" | bot kits {Gdpyr.Sim.BotKitNames.Name(kits)}";
		}

		if (UnitAutonomy is { } autonomy)
		{
			mode += $" | unit autonomy {Gdpyr.Sim.MicroAutonomyNames.Name(autonomy)}";
		}

		if (UnitPacing is { } pacing)
		{
			mode += $" | unit pacing {Gdpyr.Sim.UnitPacingNames.Name(pacing)}";
		}

		if (ServerName != null)
		{
			mode += $" | name '{ServerName}'";
		}

		if (!Advertise)
		{
			mode += " | not advertised";
		}

		if (RecordDemo != null)
		{
			mode += $" | recording {RecordDemo}";
		}

		if (PlayDemo != null)
		{
			mode += $" | playing {PlayDemo}";
		}

		if (Spectate)
		{
			mode += " | spectating";
		}

		if (!AiDebug)
		{
			mode += " | no ai debug";
		}

		if (Practice)
		{
			mode += " | practice";
		}

		if (MapReference != null)
		{
			mode += $" | map {MapReference}";
		}

		if (MapUploadToken != null)
		{
			mode += " | map uploads (token)";
		}

		if (Edit)
		{
			mode += EditName != null ? $" | editing {EditName}" : " | editing";
		}

		if (AgentPort is { } agentPort)
		{
			mode += $" | agent api {AgentHost}:{agentPort}"
				+ (AgentToken != null ? " (token)" : string.Empty)
				+ (AgentUnbounded ? " unbounded" : string.Empty)
				+ (AgentOmniscient ? " omniscient" : string.Empty);
		}

		return mode;
	}

	private static string Describe(int? count) => count?.ToString() ?? "default";

	/// <summary>
	/// Parses the user portion of the command line — what Godot hands back from
	/// <c>OS.GetCmdlineUserArgs()</c>, i.e. everything after a bare <c>--</c>.
	/// Never throws: a bad command line comes back as an options object with
	/// <see cref="Error"/> set.
	/// </summary>
	/// <param name="args">Arguments, without the executable name.</param>
	/// <param name="dedicatedServer">
	/// True when running a dedicated-server export. Such a build with no mode flag
	/// defaults to <see cref="LaunchMode.Server"/> rather than offline, so a missing
	/// systemd argument cannot silently produce a server that never listens.
	/// </param>
	public static LaunchOptions Parse(IReadOnlyList<string> args, bool dedicatedServer = false)
	{
		LaunchMode? mode = null;
		string host = DefaultHost;
		int port = DefaultPort;
		int? groundBots = null;
		int? strategistBots = null;
		bool botsRefused = false;
		Gdpyr.Sim.BotAi? botAi = null;
		Gdpyr.Sim.BotKits? botKits = null;
		Gdpyr.Sim.MicroAutonomy? unitAutonomy = null;
		Gdpyr.Sim.UnitPacing? unitPacing = null;
		string serverName = null;
		bool advertise = true;
		int? agentPort = null;
		string agentHost = AgentLoopbackHost;
		string agentToken = null;
		bool agentUnbounded = false;
		bool agentOmniscient = false;
		string recordDemo = null;
		string playDemo = null;
		bool spectate = false;
		bool? aiDebug = null;
		bool practice = false;
		string mapReference = null;
		string mapUploadToken = null;
		bool edit = false;
		string editName = null;

		args ??= System.Array.Empty<string>();

		for (int i = 0; i < args.Count; i++)
		{
			string arg = args[i];
			if (string.IsNullOrWhiteSpace(arg))
			{
				continue;
			}

			switch (arg)
			{
				case "--server":
				case "--listen":
				{
					var requested = arg == "--server" ? LaunchMode.Server : LaunchMode.Listen;
					if (mode is { } already)
					{
						return Failure($"conflicting mode flags: {already} and {requested}");
					}
					mode = requested;

					// The port is optional: `--server` alone means the default port.
					if (TryTakeValue(args, ref i, out string value))
					{
						if (!TryParsePort(value, out port))
						{
							return Failure($"{arg}: '{value}' is not a port in 1-65535");
						}
					}
					break;
				}

				case "--client":
				{
					if (mode is { } conflicting)
					{
						return Failure($"conflicting mode flags: {conflicting} and {LaunchMode.Client}");
					}
					mode = LaunchMode.Client;

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--client needs an address, e.g. --client 203.0.113.10:7777");
					}
					if (!TryParseEndpoint(value, out host, out port, out string error))
					{
						return Failure($"--client: {error}");
					}
					break;
				}

				case "--bots":
				{
					if (botsRefused)
					{
						return Failure("conflicting bot flags: --no-bots and --bots");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--bots needs a count, e.g. --bots 6:1");
					}

					// Only what was named is overridden: `--bots 6` leaves the number of
					// strategists to the game mode rather than silently zeroing it.
					if (!TryParseBots(value, ref groundBots, ref strategistBots, out string error))
					{
						return Failure($"--bots: {error}");
					}
					break;
				}

				case "--bot-ai":
				{
					if (botAi.HasValue)
					{
						return Failure("--bot-ai given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--bot-ai needs legacy or htn, e.g. --bot-ai htn");
					}

					if (!Gdpyr.Sim.BotAiNames.TryParse(value, out Gdpyr.Sim.BotAi parsed))
					{
						return Failure($"--bot-ai: '{value}' is not legacy or htn");
					}

					botAi = parsed;
					break;
				}

				case "--bot-kits":
				{
					if (botKits.HasValue)
					{
						return Failure("--bot-kits given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--bot-kits needs default or role, e.g. --bot-kits role");
					}

					if (!Gdpyr.Sim.BotKitNames.TryParse(value, out Gdpyr.Sim.BotKits parsed))
					{
						return Failure($"--bot-kits: '{value}' is not default or role");
					}

					botKits = parsed;
					break;
				}

				case "--unit-autonomy":
				{
					if (unitAutonomy.HasValue)
					{
						return Failure("--unit-autonomy given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--unit-autonomy needs on or off, e.g. --unit-autonomy on");
					}

					if (!Gdpyr.Sim.MicroAutonomyNames.TryParse(value, out Gdpyr.Sim.MicroAutonomy parsed))
					{
						return Failure($"--unit-autonomy: '{value}' is not on or off");
					}

					unitAutonomy = parsed;
					break;
				}

				case "--unit-pacing":
				{
					if (unitPacing.HasValue)
					{
						return Failure("--unit-pacing given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--unit-pacing needs on or off, e.g. --unit-pacing on");
					}

					if (!Gdpyr.Sim.UnitPacingNames.TryParse(value, out Gdpyr.Sim.UnitPacing parsed))
					{
						return Failure($"--unit-pacing: '{value}' is not on or off");
					}

					unitPacing = parsed;
					break;
				}

				case "--name":
				{
					if (serverName != null)
					{
						return Failure("--name given twice");
					}

					if (!TryTakeValue(args, ref i, out string value) || string.IsNullOrWhiteSpace(value))
					{
						return Failure("--name needs a name, e.g. --name \"the kitchen box\"");
					}

					serverName = value.Trim();
					break;
				}

				case "--no-advertise":
					advertise = false;
					break;

				case "--record":
				{
					if (recordDemo != null)
					{
						return Failure("--record given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--record needs a name, e.g. --record game.demo");
					}

					if (!Gdpyr.Sim.Demo.DemoFormat.TryParseName(value, out recordDemo, out string error))
					{
						return Failure($"--record: {error}");
					}
					break;
				}

				case "--playdemo":
				{
					if (playDemo != null)
					{
						return Failure("--playdemo given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--playdemo needs a name, e.g. --playdemo game.demo");
					}

					if (!Gdpyr.Sim.Demo.DemoFormat.TryParseName(value, out playDemo, out string error))
					{
						return Failure($"--playdemo: {error}");
					}
					break;
				}

				case "--agent-api":
				{
					if (agentPort.HasValue)
					{
						return Failure("--agent-api given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure($"--agent-api needs a port, e.g. --agent-api {DefaultAgentPort}");
					}

					if (!TryParseAgentEndpoint(value, out agentHost, out int parsed, out string error))
					{
						return Failure($"--agent-api: {error}");
					}
					agentPort = parsed;
					break;
				}

				case "--agent-token":
				{
					if (!TryTakeValue(args, ref i, out string value) || string.IsNullOrWhiteSpace(value))
					{
						return Failure("--agent-token needs a token");
					}
					agentToken = value;
					break;
				}

				case "--agent-unbounded":
					agentUnbounded = true;
					break;

				case "--agent-omniscient":
					agentOmniscient = true;
					break;

				case "--spectate":
					spectate = true;
					break;

				case "--practice":
				{
					if (practice)
					{
						return Failure("--practice given twice");
					}

					practice = true;
					break;
				}

				case "--map":
				{
					if (mapReference != null)
					{
						return Failure("--map given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--map needs a map, e.g. --map greybox");
					}

					if (!Gdpyr.Sim.Level.MapNames.TryParseReference(value, out mapReference, out _, out string error))
					{
						return Failure($"--map: {error}");
					}
					break;
				}

				case "--map-upload-token":
				{
					if (mapUploadToken != null)
					{
						return Failure("--map-upload-token given twice");
					}

					if (!TryTakeValue(args, ref i, out string value))
					{
						return Failure("--map-upload-token needs a token");
					}

					if (!Gdpyr.Sim.Level.MapProof.IsToken(value, out string error))
					{
						return Failure($"--map-upload-token: {error}");
					}

					mapUploadToken = value;
					break;
				}

				case "--edit":
				{
					if (edit)
					{
						return Failure("--edit given twice");
					}

					edit = true;

					// The name is optional: `--edit` alone is the editor's list of maps.
					if (TryTakeValue(args, ref i, out string value)
						&& !Gdpyr.Sim.Level.MapNames.TryParseName(value, out editName, out string error))
					{
						return Failure($"--edit: {error}");
					}
					break;
				}

				case "--ai-debug":
				case "--no-ai-debug":
				{
					bool on = arg == "--ai-debug";
					if (aiDebug is { } given && given != on)
					{
						return Failure("conflicting flags: --ai-debug and --no-ai-debug");
					}

					aiDebug = on;
					break;
				}

				case "--no-bots":
				{
					if (groundBots.HasValue || strategistBots.HasValue)
					{
						return Failure("conflicting bot flags: --bots and --no-bots");
					}

					botsRefused = true;
					groundBots = 0;
					strategistBots = 0;
					break;
				}

				default:
					return Failure($"unrecognized argument '{arg}'");
			}
		}

		if (playDemo != null)
		{
			// Watching is not playing. A demo is read out of a file with no authority,
			// no peers and nobody to be, so a mode flag alongside it is a contradiction
			// rather than a combination (docs/DEMOS.md §5.1).
			if (mode is { } playing)
			{
				return Failure($"--playdemo cannot be combined with {playing}: a demo is watched, not played");
			}

			if (recordDemo != null)
			{
				return Failure("--playdemo and --record are opposites");
			}

			if (dedicatedServer)
			{
				return Failure("--playdemo needs somewhere to draw; a dedicated server has no window");
			}
		}

		if (practice)
		{
			// A round on one's own: offline, with a local player, and no menu.
			if (mode is { } other)
			{
				return Failure($"conflicting mode flags: --practice and {other}");
			}

			if (playDemo != null)
			{
				return Failure("--practice and --playdemo: a demo is watched, not played");
			}

			if (dedicatedServer)
			{
				return Failure("--practice needs somebody to play: a dedicated server has no window; use --server");
			}
		}

		if (edit)
		{
			// The editor is somebody at a screen making a map: it plays nothing, joins
			// nothing and serves nothing (docs/LEVEL_EDITOR.md §8.1). Its Test plays the map
			// in a second process, which has a command line of its own (LE-D19).
			if (mode is { } other)
			{
				return Failure($"conflicting mode flags: --edit and {other}");
			}

			if (dedicatedServer)
			{
				return Failure("--edit needs somebody at a screen: a dedicated server has no window");
			}

			string beside = practice ? "--practice" : playDemo != null ? "--playdemo" : recordDemo != null ? "--record"
				: mapReference != null ? "--map" : spectate ? "--spectate" : null;
			if (beside != null)
			{
				return Failure($"--edit and {beside}: the editor plays nothing; its Test plays the map it saved");
			}
		}

		mode ??= dedicatedServer ? LaunchMode.Server : LaunchMode.Offline;

		if (mapReference != null)
		{
			// The map is the authority's to choose. A client plays the one its server
			// names (docs/LAN.md §3.4), and the menu has a picker of its own.
			if (mode == LaunchMode.Client)
			{
				return Failure("--map: a client plays the map its server names; give --map to the server");
			}

			if (mode == LaunchMode.Offline && !practice)
			{
				return Failure("--map needs --server, --listen or --practice");
			}
		}

		if (mapUploadToken != null && mode != LaunchMode.Server)
		{
			// A map is taken, and the next one named, by the dedicated server: the process that
			// can exit for its supervisor to start it on another map (docs/LEVEL_EDITOR.md §9.5).
			// A listen host's map is picked in its menu, the next one after Quit to main menu
			// (docs/LAN.md §4.3).
			return Failure("--map-upload-token needs --server: it is the dedicated server that takes a map");
		}

		if (spectate)
		{
			// A spectator is a person who is not playing; a headless authority and a demo
			// have nobody there to be one (docs/AI_DEBUG.md §2).
			if (mode == LaunchMode.Server)
			{
				return Failure("--spectate needs somebody watching: use it with --client, --listen or offline, not --server");
			}

			if (playDemo != null)
			{
				return Failure("--spectate and --playdemo: a demo is already watched from outside it");
			}
		}

		if (agentPort.HasValue)
		{
			// The agent socket takes a seat in the round, so there has to be a round on
			// this side of the wire to take a seat in.
			if (mode is not (LaunchMode.Server or LaunchMode.Listen))
			{
				return Failure("--agent-api needs --server or --listen: it drives the authority, not a client");
			}

			// A non-loopback bind without a token is fatal, the same way a server that
			// cannot bind its UDP port is fatal. The socket can spawn players, issue
			// orders and reset rounds, and the box in docs/DEPLOYMENT.md has a public
			// address (docs/AGENT_API.md §4.1).
			if (!IsLoopback(agentHost) && string.IsNullOrWhiteSpace(agentToken))
			{
				return Failure($"--agent-api {agentHost}:{agentPort} is not loopback and has no --agent-token;"
					+ " refusing to expose the agent channel");
			}
		}
		else if (agentToken != null || agentUnbounded || agentOmniscient)
		{
			return Failure("--agent-token, --agent-unbounded and --agent-omniscient need --agent-api");
		}

		return new LaunchOptions
		{
			Mode = mode.Value,
			Host = host,
			Port = port,
			GroundBots = groundBots,
			StrategistBots = strategistBots,
			BotAi = botAi,
			BotKits = botKits,
			UnitAutonomy = unitAutonomy,
			UnitPacing = unitPacing,
			ServerName = serverName,
			Advertise = advertise,
			AgentPort = agentPort,
			AgentHost = agentHost,
			AgentToken = agentToken,
			AgentUnbounded = agentUnbounded,
			AgentOmniscient = agentOmniscient,
			RecordDemo = recordDemo,
			PlayDemo = playDemo,
			Spectate = spectate,
			AiDebug = aiDebug ?? !dedicatedServer,
			Practice = practice,
			MapReference = mapReference,
			MapUploadToken = mapUploadToken,
			Edit = edit,
			EditName = editName,
		};
	}

	/// <summary>
	/// Whether an address is one only this machine can reach. The test is textual
	/// rather than a DNS lookup on purpose: a start-up refusal must not depend on a
	/// resolver, and anything it cannot recognise is treated as public, which is the
	/// safe direction to be wrong in.
	/// </summary>
	public static bool IsLoopback(string host)
	{
		if (string.IsNullOrWhiteSpace(host))
		{
			return false;
		}

		host = host.Trim();
		return host is "localhost" or "::1" or "[::1]" or "0:0:0:0:0:0:0:1"
			|| host.StartsWith("127.", System.StringComparison.Ordinal);
	}

	/// <summary>
	/// Parses the agent channel's <c>port</c> or <c>host:port</c>. A bare number is
	/// a port on loopback, which is what makes <c>--agent-api 7900</c> the safe
	/// spelling and the one every example uses.
	/// </summary>
	private static bool TryParseAgentEndpoint(string text, out string host, out int port, out string error)
	{
		host = AgentLoopbackHost;
		port = DefaultAgentPort;
		error = null;

		text = text?.Trim();
		if (string.IsNullOrEmpty(text))
		{
			error = "empty address";
			return false;
		}

		if (TryParsePort(text, out port))
		{
			return true;
		}

		if (!TryParseEndpoint(text, out host, out port, out error))
		{
			return false;
		}

		// TryParseEndpoint defaults a missing port to the *game's* port, which would
		// put the agent channel on top of the UDP listener's number by accident.
		if (text.IndexOf(':') < 0 || text.EndsWith("]", System.StringComparison.Ordinal))
		{
			error = $"'{text}' has no port, e.g. --agent-api {host}:{DefaultAgentPort}";
			return false;
		}

		return true;
	}

	/// <summary>
	/// Parses an address a person typed — the main menu's box — with exactly the
	/// rules <c>--client</c> uses. Two spellings of "where is the server" that
	/// disagreed about IPv6 or about a missing port would be one spelling too many,
	/// so this is the same parser and not a second one.
	/// </summary>
	public static bool TryParseAddress(string text, out string host, out int port, out string error) =>
		TryParseEndpoint(text, out host, out port, out error);

	private static LaunchOptions Failure(string error) => new() { Error = error };

	/// <summary>
	/// Consumes the next argument as this flag's value when there is one and it is
	/// not itself a flag. Advances <paramref name="i"/> only when it consumes.
	/// </summary>
	private static bool TryTakeValue(IReadOnlyList<string> args, ref int i, out string value)
	{
		if (i + 1 < args.Count && !args[i + 1].StartsWith("--"))
		{
			value = args[++i];
			return true;
		}
		value = null;
		return false;
	}

	private static bool TryParsePort(string text, out int port) =>
		int.TryParse(text, out port) && port is > 0 and <= 65535;

	/// <summary>
	/// Parses <c>n</c> or <c>n:m</c> — how many players each side should be filled
	/// to, humans included. The ceiling is the bot id band, which is the roster's
	/// ceiling too (<see cref="Gdpyr.Sim.BotRoster.MaxBots"/>); the director clamps
	/// the strategists again against the real cap, because that is a rule of the
	/// game rather than of the command line.
	/// </summary>
	private static bool TryParseBots(string text, ref int? ground, ref int? strategists, out string error)
	{
		error = null;
		text = text.Trim();

		int colon = text.IndexOf(':');
		string first = colon < 0 ? text : text[..colon];
		string second = colon < 0 ? null : text[(colon + 1)..];

		if (second != null && second.IndexOf(':') >= 0)
		{
			error = $"'{text}' is not <ground> or <ground>:<strategists>";
			return false;
		}

		if (!TryParseCount(first, out int groundCount, out error))
		{
			return false;
		}
		ground = groundCount;

		if (second == null)
		{
			return true;
		}

		if (!TryParseCount(second, out int strategistCount, out error))
		{
			return false;
		}
		strategists = strategistCount;
		return true;
	}

	private static bool TryParseCount(string text, out int count, out string error)
	{
		error = null;
		if (int.TryParse(text, out count) && count >= 0 && count <= Gdpyr.Sim.BotRoster.MaxBots)
		{
			return true;
		}

		error = $"'{text}' is not a count in 0-{Gdpyr.Sim.BotRoster.MaxBots}";
		return false;
	}

	/// <summary>
	/// Parses <c>host</c>, <c>host:port</c>, <c>[v6]</c> or <c>[v6]:port</c>. A bare
	/// IPv6 literal (more than one colon, no brackets) is treated as a host with the
	/// default port, since there is no unambiguous port to split off.
	/// </summary>
	private static bool TryParseEndpoint(string text, out string host, out int port, out string error)
	{
		host = DefaultHost;
		port = DefaultPort;
		error = null;

		if (string.IsNullOrWhiteSpace(text))
		{
			error = "empty address";
			return false;
		}

		text = text.Trim();

		if (text.StartsWith('['))
		{
			int close = text.IndexOf(']');
			if (close < 0)
			{
				error = $"'{text}' is missing a closing ']'";
				return false;
			}

			host = text[1..close];
			string rest = text[(close + 1)..];
			if (rest.Length == 0)
			{
				return HostNotEmpty(host, ref error);
			}
			if (rest[0] != ':')
			{
				error = $"'{text}' has trailing characters after ']'";
				return false;
			}
			if (!TryParsePort(rest[1..], out port))
			{
				error = $"'{rest[1..]}' is not a port in 1-65535";
				return false;
			}
			return HostNotEmpty(host, ref error);
		}

		int lastColon = text.LastIndexOf(':');
		bool looksLikeBareIpv6 = text.IndexOf(':') != lastColon;

		if (lastColon < 0 || looksLikeBareIpv6)
		{
			host = text;
			return HostNotEmpty(host, ref error);
		}

		host = text[..lastColon];
		if (!TryParsePort(text[(lastColon + 1)..], out port))
		{
			error = $"'{text[(lastColon + 1)..]}' is not a port in 1-65535";
			return false;
		}
		return HostNotEmpty(host, ref error);
	}

	private static bool HostNotEmpty(string host, ref string error)
	{
		if (string.IsNullOrWhiteSpace(host))
		{
			error = "empty host";
			return false;
		}
		return true;
	}
}
