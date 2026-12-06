using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Gdpyr.AgentClient;

/// <summary>Which observation space a frame is in (docs/AGENT_API.md §6).</summary>
public enum GdpyrPolicy
{
	Ground = 0,
	Strategist = 1,
}

/// <summary>What a seat's observation carries, decoded by the schema the server published.</summary>
public sealed class GdpyrObservation
{
	public int Seat;
	public uint Tick;
	public bool Omniscient;
	public bool Unbounded;

	/// <summary>Which layout <see cref="Values"/> is in, derived from how many floats arrived.</summary>
	public GdpyrPolicy Policy;

	public float[] Values = Array.Empty<float>();

	/// <summary>The optional feature planes, or empty when the session did not ask for them.</summary>
	public float[] Planes = Array.Empty<float>();

	/// <summary>
	/// The ground fields beyond the vector, in raw units (docs/LOADOUT.md §9), or empty
	/// when the session did not ask for them at hello.
	/// </summary>
	public float[] Extras = Array.Empty<float>();

	/// <summary>One of the fields beyond the vector, by name, when this observation carries it.</summary>
	public bool TryExtra(GdpyrSchema schema, string name, out float value)
	{
		int at = schema.ExtraOffset(name);
		value = at >= 0 && at < Extras.Length ? Extras[at] : 0f;
		return at >= 0 && at < Extras.Length;
	}

	/// <summary>A named run of the vector, by the schema's field name.</summary>
	public ReadOnlySpan<float> Field(GdpyrSchema schema, string name)
	{
		(int offset, int count) = schema.Field(name, Policy);
		return offset < 0 || offset + count > Values.Length
			? ReadOnlySpan<float>.Empty
			: Values.AsSpan(offset, count);
	}

	public float Scalar(GdpyrSchema schema, string name)
	{
		ReadOnlySpan<float> run = Field(schema, name);
		return run.Length > 0 ? run[0] : 0f;
	}
}

/// <summary>
/// A ground seat's kit, as a scenario or a <c>spawn</c> names it (docs/LOADOUT.md §9):
/// what is sent, not what the server makes of it, which refuses a kit that breaks a
/// loadout rule rather than trimming it.
/// </summary>
public sealed class GdpyrKit
{
	/// <summary>none, dmr, rifle or launcher.</summary>
	public string Primary = "rifle";

	public int Magazines = 5;

	public int Grenades = 3;

	/// <summary>The armour layer: light, medium or heavy (docs/ARMOUR_LAYERS.md §6).</summary>
	public string Armour = "light";

	/// <summary>
	/// The kit in its v2 form (docs/LOADOUT_V2.md §9) as a JSON object — <c>{"build": …,
	/// "armour": …, "rig": […]}</c> — sent in place of the fields above when set.
	/// </summary>
	public string Json;

	public override string ToString() => Json ?? $"{Primary} {Magazines} {Grenades} {Armour}";
}

/// <summary>One command for a strategist seat (docs/AGENT_API.md §7.4).</summary>
public sealed class GdpyrCommand
{
	/// <summary>
	/// One of order, build, cancel, rally, construct, embark, unload, autonomy, autonomy_default,
	/// production, production_paused, production_reserve, squad, disband, squad_order, noop.
	/// </summary>
	public string Cmd = "noop";

	/// <summary>For an order: move, attack, patrol, defend, stop, strike; for a squad_order, move, attack, patrol, defend, stop, take, assault.</summary>
	public string Kind;

	public int[] Units;
	public float[] Target;
	public int TargetOwner;
	public int Barracks;
	public int Tier;

	/// <summary>
	/// For a build, cancel or rally at a structure rather than a barracks: its structure
	/// slot (docs/NETCODE.md §10.8); -1 for a barracks. At an outpost <see cref="Tier"/> names
	/// which of its two units (docs/OUTPOST.md §2).
	/// </summary>
	public int Slot = -1;

	/// <summary>For an embark: the vehicle the units are to get into, by id.</summary>
	public int Vehicle;

	/// <summary>For <c>autonomy</c> and <c>autonomy_default</c>: <c>on</c> or <c>off</c> (docs/TACTICS.md §5.9).</summary>
	public string Mode;

	/// <summary>For a construct: the structure, by the name <c>welcome</c> publishes (docs/AGENT_API.md §7.4).</summary>
	public string Structure;

	/// <summary>For a construct: the way the structure's front faces, in radians.</summary>
	public float Yaw;

	/// <summary>For a <c>production</c> rule: a unit every so many seconds; 0 removes the rule; -1 leaves it out (docs/SQUADS.md §9).</summary>
	public int Every = -1;

	/// <summary>
	/// For a <c>production</c> rule, the squad its units join, 1–8, 0 for none; for a
	/// <c>squad</c> or a <c>disband</c>, the squad, 1–8 (docs/SQUADS.md §9). 0 leaves it out.
	/// </summary>
	public int Squad;

	/// <summary>For a <c>squad_order</c>: the squads, 1–8.</summary>
	public int[] Squads;

	/// <summary>For a <c>squad_order</c>: where a Take or an Assault gathers, <c>[x, z]</c>; null for the server to choose.</summary>
	public float[] Staging;

	/// <summary>For <c>production_paused</c>: pause, or resume.</summary>
	public bool? Paused;

	/// <summary>For <c>production_reserve</c>: the balance below which rules may not spend; -1 leaves it out.</summary>
	public int Points = -1;

	public static GdpyrCommand Build(int barracks, int tier) =>
		new() { Cmd = "build", Barracks = barracks, Tier = tier };

	public static GdpyrCommand Cancel(int barracks) => new() { Cmd = "cancel", Barracks = barracks };

	/// <summary>One <paramref name="tier"/> on the queue of the structure in <paramref name="slot"/>: a tower, a pillbox or an outpost.</summary>
	public static GdpyrCommand Train(int slot, int tier) => new() { Cmd = "build", Slot = slot, Tier = tier };

	public static GdpyrCommand Rally(int barracks, float x, float z) =>
		new() { Cmd = "rally", Barracks = barracks, Target = new[] { x, z } };

	public static GdpyrCommand Order(string kind, int[] units, float x, float z, int targetOwner = 0) =>
		new() { Cmd = "order", Kind = kind, Units = units, Target = new[] { x, z }, TargetOwner = targetOwner };

	/// <summary><paramref name="units"/> walk to <paramref name="vehicle"/> and get in, nearest first, until it is full (docs/VEHICLES.md §10).</summary>
	public static GdpyrCommand Embark(int[] units, int vehicle) => new() { Cmd = "embark", Units = units, Vehicle = vehicle };

	/// <summary>Everybody aboard each of <paramref name="vehicles"/> gets out round it, where it is.</summary>
	public static GdpyrCommand Unload(int[] vehicles) => new() { Cmd = "unload", Units = vehicles };

	/// <summary><paramref name="units"/> use tactics on their own, or do not (<c>on</c>, <c>off</c>; docs/TACTICS.md §5.9).</summary>
	public static GdpyrCommand Autonomy(int[] units, string mode) => new() { Cmd = "autonomy", Units = units, Mode = mode };

	/// <summary>What the side's new units start with.</summary>
	public static GdpyrCommand AutonomyDefault(string mode) => new() { Cmd = "autonomy_default", Mode = mode };

	/// <summary><paramref name="builders"/> go and put <paramref name="structure"/> up at <c>[x, z]</c>, its front facing <paramref name="yaw"/> (docs/NETCODE.md §10.5).</summary>
	public static GdpyrCommand Construct(int[] builders, string structure, float x, float z, float yaw) =>
		new() { Cmd = "construct", Units = builders, Structure = structure, Target = new[] { x, z }, Yaw = yaw };

	/// <summary>
	/// A standing rule at a barracks (docs/SQUADS.md §4, §9): a <paramref name="tier"/> every
	/// <paramref name="every"/> seconds, 0 removing the rule, its units to squad
	/// <paramref name="squad"/> (1–8, 0 for none).
	/// </summary>
	public static GdpyrCommand Production(int barracks, int tier, int every, int squad = 0) =>
		new() { Cmd = "production", Barracks = barracks, Tier = tier, Every = every, Squad = squad };

	/// <summary>A standing rule at the training structure in <paramref name="slot"/>.</summary>
	public static GdpyrCommand ProductionAt(int slot, int tier, int every, int squad = 0) =>
		new() { Cmd = "production", Slot = slot, Tier = tier, Every = every, Squad = squad };

	/// <summary>Every rule stops, keeping its settings, or starts again.</summary>
	public static GdpyrCommand ProductionPaused(bool paused) => new() { Cmd = "production_paused", Paused = paused };

	/// <summary>The balance below which rules may not spend.</summary>
	public static GdpyrCommand ProductionReserve(int points) => new() { Cmd = "production_reserve", Points = points };

	/// <summary>Squad <paramref name="squad"/> (1–8) is set to <paramref name="units"/>, or they are added or taken out: <c>set</c>, <c>add</c>, <c>remove</c>.</summary>
	public static GdpyrCommand SquadMembers(int squad, string mode, int[] units) =>
		new() { Cmd = "squad", Squad = squad, Mode = mode, Units = units };

	/// <summary>Squad <paramref name="squad"/> (1–8) is emptied and its command dropped.</summary>
	public static GdpyrCommand Disband(int squad) => new() { Cmd = "disband", Squad = squad };

	/// <summary>
	/// A command for <paramref name="squads"/> (1–8): <c>move</c>, <c>attack</c>, <c>patrol</c>,
	/// <c>defend</c>, <c>stop</c>, <c>take</c> or <c>assault</c> at <c>[x, z]</c>, with the contact
	/// an attack or an assault names, and where a Take or an Assault gathers, if placed
	/// (docs/SQUADS.md §6, §9).
	/// </summary>
	public static GdpyrCommand SquadOrder(int[] squads, string kind, float x, float z, int targetOwner = 0,
		float[] staging = null) =>
		new()
		{
			Cmd = "squad_order", Squads = squads, Kind = kind, Target = new[] { x, z }, TargetOwner = targetOwner,
			Staging = staging,
		};
}

/// <summary>
/// One unit a strategist seat commands (docs/AGENT_API.md §7.5).
///
/// The observation carries a unit's tier, position, health and order and no id,
/// and an <c>order</c> command names ids — so a policy that wants to move a
/// particular unit needs this call to join the two. Slot <em>i</em> of a
/// <c>list_units</c> reply is slot <em>i</em> of the observation's unit block.
/// </summary>
public sealed class GdpyrUnit
{
	/// <summary>The id an order names.</summary>
	public int Id;

	/// <summary>Catalog tier: 0 infantry, 1 technical, 2 tank.</summary>
	public int Tier;

	/// <summary>False for a corpse the reaper has not taken yet. It still holds its slot.</summary>
	public bool Alive;

	public float X;

	public float Z;

	/// <summary>Health as a fraction of this tier's maximum.</summary>
	public float Health;

	/// <summary><c>OrderKind</c> as stored: 0 none, 1 move, 2 attack, 3 patrol, 4 defend, 6 build, 7 embark, 8 unload.</summary>
	public int Order;

	/// <summary>The vehicle this unit is riding in, by id; 0 on foot (docs/VEHICLES.md §10). A rider is listed at its vehicle's position.</summary>
	public int RidingIn;

	/// <summary>How many units this one can carry; 0 for anything that carries nobody.</summary>
	public int Seats;

	/// <summary>How many are riding in it now.</summary>
	public int Aboard;

	/// <summary>Height above the map's origin: an aircraft's altitude, and a unit on a roof's.</summary>
	public float Y;

	/// <summary>The squad it is in, 1–8 as on screen; 0 for none, and from a server that predates squads (docs/SQUADS.md §9).</summary>
	public int Squad;

	public bool IsRiding => RidingIn != 0;
}

/// <summary>One of the side's eight squads as <c>list_squads</c> reports it (docs/SQUADS.md §9).</summary>
public sealed class GdpyrSquad
{
	/// <summary>1–8, as on screen and as every command names it.</summary>
	public int Number;

	/// <summary>The peer whose squad it is; 0 for nobody.</summary>
	public int Owner;

	public int[] Members = Array.Empty<int>();

	/// <summary>The members a direct order has detached from the squad's command since it was given.</summary>
	public int[] Detached = Array.Empty<int>();

	/// <summary>The standing command: <c>none</c>, <c>move</c>, <c>attack</c>, <c>patrol</c>, <c>defend</c>, <c>take</c> or <c>assault</c>.</summary>
	public string Command = "none";

	/// <summary>A Take's or an Assault's phase: <c>gathering</c>, <c>striking</c>, <c>holding</c>, <c>done</c>; <c>none</c> otherwise.</summary>
	public string Phase = "none";

	/// <summary>Seconds since the command was given.</summary>
	public float Seconds;

	/// <summary>Where a Take or an Assault gathers, <c>[x, z]</c>; null without one.</summary>
	public float[] Staging;

	/// <summary>Where the command points, <c>[x, z]</c>; null without one.</summary>
	public float[] Target;

	public int TargetOwner;

	/// <summary>Orders from anybody but the owner to its attached members since the command.</summary>
	public int Foreign;
}

/// <summary>One standing production rule as <c>list_production</c> reports it (docs/SQUADS.md §4, §9).</summary>
public sealed class GdpyrProductionRule
{
	public int Rule;

	/// <summary>The barracks it queues at; -1 for a training structure.</summary>
	public int Barracks = -1;

	/// <summary>The training structure's slot; -1 for a barracks.</summary>
	public int Slot = -1;

	public int Tier;

	/// <summary>Its interval [s].</summary>
	public int Every;

	/// <summary>The squad its units join, 1–8; 0 for none.</summary>
	public int Squad;

	/// <summary>What it is doing: <c>queued</c>, <c>waiting_points</c>, <c>paused</c> and so on.</summary>
	public string Status = "pending";

	public uint NextTick;

	public float NextSeconds;

	/// <summary>The peer it acts as.</summary>
	public int Setter;
}

/// <summary>The side's standing production as <c>list_production</c> reports it.</summary>
public sealed class GdpyrProduction
{
	public bool Paused;

	public int Reserve;

	public List<GdpyrProductionRule> Rules = new();
}

/// <summary>
/// One crew vehicle as <c>list_vehicles</c> reports it (docs/GROUND_VEHICLES.md §11): the
/// ground force's 4x4 or helicopter, by its slot on the wire, 0–3.
/// </summary>
public sealed class GdpyrVehicle
{
	/// <summary>Its slot: what a seat placement and every <c>vehicle_*</c> event name it by.</summary>
	public int Slot;

	/// <summary><c>4x4</c> or <c>helicopter</c>.</summary>
	public string Type = string.Empty;

	public float X;

	public float Y;

	public float Z;

	/// <summary>Heading [rad], in the look convention.</summary>
	public float Yaw;

	public float Health;

	/// <summary>[m/s]</summary>
	public float Speed;

	public bool Destroyed;

	/// <summary>A helicopter off the ground.</summary>
	public bool Airborne;

	/// <summary>Whether it came from the kiosk, and so counts against its kind's cap.</summary>
	public bool FromKiosk;

	/// <summary>Each seat's role — <c>driver</c>, <c>gunner</c>, <c>passenger</c> — in seat order.</summary>
	public string[] Roles = Array.Empty<string>();

	/// <summary>Who sits in each seat, by peer id; 0 for empty.</summary>
	public int[] Peers = Array.Empty<int>();
}

/// <summary>One kind's line at the vehicle kiosk: <c>ready</c>, <c>out</c>, <c>counting</c> (with the seconds left) or <c>disabled</c>.</summary>
public sealed class GdpyrKioskLine
{
	public string Type = string.Empty;

	public string Status = string.Empty;

	public int SecondsLeft;
}

/// <summary>What a <c>step</c> said about one attached seat (docs/AGENT_API.md §5.2).</summary>
public sealed class GdpyrSeatStatus
{
	public int Seat;
	public bool Alive;

	/// <summary>Ticks this seat's bot had to cover for, because the policy had not acted.</summary>
	public int PilotFallbacks;
}

/// <summary>One record off the event stream (docs/AGENT_API.md §8).</summary>
public sealed class GdpyrEvent
{
	public string Kind = string.Empty;
	public uint Tick;
	public readonly Dictionary<string, double> Fields = new();

	public double Get(string name) => Fields.TryGetValue(name, out double value) ? value : 0d;

	public override string ToString() => $"{Kind}@{Tick}";
}

/// <summary>
/// One repeated record block of the strategist vector — units, barracks, nodes,
/// contacts (docs/AGENT_API.md §6.2).
///
/// Fetched like everything else the schema carries: where the block starts, how
/// many records it holds, how wide one record is, and what the floats of a record
/// are called. A client that reads <c>"x"</c> out of unit 3 therefore cannot
/// disagree with the server about where unit 3's x is.
/// </summary>
public sealed class GdpyrBlock
{
	private readonly Dictionary<string, int> _fields = new();

	public GdpyrBlock(string name, int offset, int max, int floatsEach, IEnumerable<string> fields)
	{
		Name = name;
		Offset = offset;
		Max = max;
		FloatsEach = floatsEach;

		int index = 0;
		foreach (string field in fields)
		{
			if (!string.IsNullOrEmpty(field))
			{
				_fields[field] = index;
			}

			index++;
		}
	}

	public string Name { get; }

	/// <summary>Where the block starts in the vector.</summary>
	public int Offset { get; }

	/// <summary>Records carried, zero-padded, so the tensor shape never changes mid-episode.</summary>
	public int Max { get; }

	public int FloatsEach { get; }

	/// <summary>Where a named float sits inside one record, or -1.</summary>
	public int IndexOf(string field) => _fields.TryGetValue(field, out int at) ? at : -1;

	/// <summary>One record's named float, or 0 when this schema does not carry it.</summary>
	public float Value(float[] values, int record, string field)
	{
		int at = IndexOf(field);
		if (values == null || at < 0 || record < 0 || record >= Max)
		{
			return 0f;
		}

		int index = Offset + (record * FloatsEach) + at;
		return index >= 0 && index < values.Length ? values[index] : 0f;
	}
}

/// <summary>
/// The observation layout, as <c>welcome</c> published it.
///
/// Fetched rather than compiled (docs/AGENT_API.md §4): the client is told the
/// field names, offsets, shapes and bounds at the handshake, so adding a float to
/// the observation is a server change and not a coordinated release.
/// </summary>
public sealed class GdpyrSchema
{
	private readonly Dictionary<string, (int Offset, int Count)> _fields = new();
	private readonly Dictionary<string, (int Offset, int Count)> _strategistFields = new();
	private readonly Dictionary<string, GdpyrBlock> _blocks = new();

	public string Version = string.Empty;

	/// <summary>Floats in a ground observation.</summary>
	public int Floats;

	public int Bytes;

	/// <summary>Floats in a strategist observation, or 0 on a server that publishes none.</summary>
	public int StrategistFloats;

	/// <summary>Floats in one feature-plane grid, or 0 when the server publishes no planes.</summary>
	public int PlaneFloats;

	public int PlaneSize;

	public int PlaneChannels;

	/// <summary>Floats in a ground observation's extras, or 0 on a server that publishes none.</summary>
	public int ExtraFloats;

	/// <summary>The bit of a packed observation's flags that says the extras follow.</summary>
	public int ExtrasFlag = 8;

	private readonly Dictionary<string, int> _extras = new();

	/// <summary>The fields beyond the ground vector (docs/LOADOUT.md §9), by name.</summary>
	public IReadOnlyCollection<string> ExtraNames => _extras.Keys;

	/// <summary>Where a field beyond the vector sits among the extras, or -1.</summary>
	public int ExtraOffset(string name) => _extras.TryGetValue(name, out int at) ? at : -1;

	internal void AddExtra(string name, int offset) => _extras[name] = offset;

	public int TickRate = 60;

	/// <summary>
	/// Meters a normalized position of 1.0 is worth: the half-extent the encoder
	/// divides by (docs/AGENT_API.md §6.2). Published with the schema rather than
	/// compiled in, because a map that outgrew it would otherwise silently halve
	/// every distance a policy reasons about.
	/// </summary>
	public float PositionScaleMeters = 256f;

	public IReadOnlyCollection<string> Names => _fields.Keys;

	public IReadOnlyCollection<string> StrategistNames => _strategistFields.Keys;

	public (int Offset, int Count) Field(string name) => Field(name, GdpyrPolicy.Ground);

	public (int Offset, int Count) Field(string name, GdpyrPolicy policy)
	{
		Dictionary<string, (int Offset, int Count)> table =
			policy == GdpyrPolicy.Strategist ? _strategistFields : _fields;

		return table.TryGetValue(name, out (int, int) found) ? found : (-1, 0);
	}

	/// <summary>How many floats a vector in this space carries.</summary>
	public int FloatsFor(GdpyrPolicy policy) =>
		policy == GdpyrPolicy.Strategist ? StrategistFloats : Floats;

	internal void Add(string name, int offset, int count) => _fields[name] = (offset, count);

	internal void AddStrategist(string name, int offset, int count) =>
		_strategistFields[name] = (offset, count);

	/// <summary>A repeated record block of the strategist vector, or null.</summary>
	public GdpyrBlock Block(string name) => _blocks.TryGetValue(name, out GdpyrBlock found) ? found : null;

	internal void AddBlock(string name, GdpyrBlock block) => _blocks[name] = block;
}

/// <summary>
/// A connection to a gdpyr server's agent channel (docs/AGENT_API.md).
///
/// Small on purpose. The protocol is length-prefixed frames with a JSON control
/// plane and packed float32 observations, and it is meant to be usable without a
/// client library at all; this one exists so that a .NET trainer or a scripted
/// playtest does not have to write the same eighty lines again.
///
/// Not thread-safe: one connection belongs to one loop.
/// </summary>
public sealed class GdpyrConnection : IDisposable
{
	private readonly TcpClient _client;
	private readonly NetworkStream _stream;
	private readonly Queue<GdpyrObservation> _observations = new();
	private readonly Queue<GdpyrEvent> _events = new();

	/// <summary>
	/// The first tick an event may be from to be queued: one past the last <c>reset</c>. What
	/// the reset itself emitted — the last round's <c>round_end</c>, everybody it unseated from
	/// a crew vehicle (docs/GROUND_VEHICLES.md §12, GV7) — is stamped with the reset's tick and
	/// pushed after its answer, and belongs to the episode that ended.
	/// </summary>
	private uint _eventsFrom;

	/// <summary>Pushed observations held before the oldest is dropped.</summary>
	private const int MaxQueuedObservations = 64;

	/// <summary>Events held before the oldest is dropped. Two full rings of the server's own log.</summary>
	private const int MaxQueuedEvents = 4096;

	private readonly List<GdpyrSeatStatus> _lastStep = new();

	/// <summary>The strategist vector's record blocks, in the order §6.2 lists them.</summary>
	private static readonly string[] StrategistBlocks = { "units", "barracks", "nodes", "contacts" };

	private byte[] _buffer = new byte[1 << 16];
	private int _length;
	private uint _correlation = 1;

	private GdpyrConnection(TcpClient client)
	{
		_client = client;
		_client.NoDelay = true;
		_stream = client.GetStream();
	}

	public GdpyrSchema Schema { get; private set; } = new();

	/// <summary>True when the server was started with <c>--agent-omniscient</c>. A result obtained under it is not a result about this game.</summary>
	public bool Omniscient { get; private set; }

	/// <summary>True when the server was started with <c>--agent-unbounded</c>.</summary>
	public bool Unbounded { get; private set; }

	/// <summary>The turn-rate ceiling an attached seat plays under [rad/s]. 0 when unbounded.</summary>
	public float TurnRateRadians { get; private set; }

	/// <summary>Ticks a seat may go without an action before its bot takes over.</summary>
	public int GraceTicks { get; private set; }

	/// <summary>
	/// What the server's bots decide with, <c>legacy</c> or <c>htn</c>
	/// (docs/HTN_BOTS.md §8, D5): the opponent, and the teammates, a policy plays
	/// beside. A server that does not say predates H6, whose default was legacy.
	/// </summary>
	public string BotAi { get; private set; } = LegacyBotAi;

	/// <summary>The bot AI a server from before H6 ran, which is what one that does not say is taken to run.</summary>
	public const string LegacyBotAi = "legacy";

	/// <summary>
	/// What the strategist side's new units start with, <c>on</c> or <c>off</c>
	/// (docs/TACTICS.md §5.9). A server that does not say predates it, and its units had
	/// no tactics: <c>off</c>.
	/// </summary>
	public string UnitAutonomy { get; private set; } = "off";

	/// <summary>
	/// Whether the strategist side's units pace their fire, spacing and ammunition,
	/// <c>on</c> or <c>off</c> (docs/ENGAGEMENT.md §5). A server that does not say predates
	/// it, and its units did not: <c>off</c>.
	/// </summary>
	public string UnitPacing { get; private set; } = "off";

	/// <summary>
	/// What the server's ground bots carry besides their primary, <c>default</c> or
	/// <c>role</c> (docs/LOADOUT.md §8). A server that does not say predates the role
	/// kits, and its bots carried the default kit.
	/// </summary>
	public string BotKits { get; private set; } = "default";

	public uint Tick { get; private set; }

	/// <summary>
	/// The map the server plays, as <c>welcome</c> named it (docs/LEVEL_EDITOR.md §9.6): its catalog
	/// id, empty for a data map that is not the catalog's. Null from a server that predates it.
	/// </summary>
	public string MapId { get; private set; }

	/// <summary>The map's name, as <c>welcome</c> named it; null from a server that predates it.</summary>
	public string MapName { get; private set; }

	/// <summary>A data map's SHA-256, lower-case hex; null for a scene map or from a server that predates it.</summary>
	public string MapHash { get; private set; }

	/// <summary>What the last <c>step</c> reported about the seats this session holds.</summary>
	public IReadOnlyList<GdpyrSeatStatus> LastStep => _lastStep;

	/// <summary>
	/// Connects and completes the handshake. <paramref name="extras"/> asks for the
	/// ground fields beyond the vector in every packed observation (docs/LOADOUT.md §9),
	/// which the playtest harness reads and a policy trained on the vector has no use for.
	/// </summary>
	public static async Task<GdpyrConnection> ConnectAsync(string host = "127.0.0.1", int port = 7900,
		string token = null, CancellationToken cancel = default, bool extras = false)
	{
		var client = new TcpClient();
		await client.ConnectAsync(host, port, cancel).ConfigureAwait(false);

		var connection = new GdpyrConnection(client);
		await connection.HelloAsync(token, extras, cancel).ConfigureAwait(false);
		return connection;
	}

	private async Task HelloAsync(string token, bool extras, CancellationToken cancel)
	{
		JsonElement welcome = await RequestAsync(writer =>
		{
			writer.WriteString("op", "hello");
			writer.WriteNumber("protocol", AgentProtocol.Version);
			writer.WriteString("observations", "binary");
			if (extras)
			{
				writer.WriteBoolean("extras", true);
			}

			if (token != null)
			{
				writer.WriteString("token", token);
			}
		}, cancel).ConfigureAwait(false);

		Omniscient = welcome.TryGetProperty("omniscient", out JsonElement omniscient) && omniscient.GetBoolean();
		Unbounded = welcome.TryGetProperty("unbounded", out JsonElement unbounded) && unbounded.GetBoolean();
		TurnRateRadians = welcome.TryGetProperty("turn_rate_radians", out JsonElement turn)
			? turn.GetSingle()
			: 0f;
		GraceTicks = welcome.TryGetProperty("grace_ticks", out JsonElement grace) ? grace.GetInt32() : 30;
		BotAi = welcome.TryGetProperty("bot_ai", out JsonElement botAi) && botAi.ValueKind == JsonValueKind.String
			? botAi.GetString()
			: LegacyBotAi;
		UnitAutonomy = welcome.TryGetProperty("unit_autonomy", out JsonElement autonomy)
			&& autonomy.ValueKind == JsonValueKind.String
				? autonomy.GetString()
				: "off";
		UnitPacing = welcome.TryGetProperty("unit_pacing", out JsonElement pacing)
			&& pacing.ValueKind == JsonValueKind.String
				? pacing.GetString()
				: "off";
		BotKits = welcome.TryGetProperty("bot_kits", out JsonElement kits) && kits.ValueKind == JsonValueKind.String
			? kits.GetString()
			: "default";
		Tick = welcome.TryGetProperty("tick", out JsonElement tick) ? tick.GetUInt32() : 0;
		if (welcome.TryGetProperty("map", out JsonElement map) && map.ValueKind == JsonValueKind.Object)
		{
			MapId = Text(map, "id");
			MapName = Text(map, "name");
			MapHash = Text(map, "hash");
		}

		Schema = ReadSchema(welcome);
	}

	private static string Text(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static GdpyrSchema ReadSchema(JsonElement welcome)
	{
		JsonElement schema = welcome.GetProperty("schema");
		string version = schema.GetProperty("schema_version").GetString();

		// A client that does not recognise the schema version refuses to decode
		// rather than misreading a float (docs/AGENT_API.md §4).
		if (version != AgentProtocol.SchemaVersion)
		{
			throw new InvalidOperationException(
				$"server publishes observation schema '{version}'; this client speaks"
				+ $" '{AgentProtocol.SchemaVersion}'. Rebuild the client against the server's gdpyr.");
		}

		var read = new GdpyrSchema
		{
			Version = version,
			TickRate = welcome.TryGetProperty("tick_rate", out JsonElement rate) ? rate.GetInt32() : 60,
		};

		JsonElement ground = schema.GetProperty("ground_observation");
		read.Floats = ground.GetProperty("floats").GetInt32();
		read.Bytes = ground.GetProperty("bytes").GetInt32();

		foreach (JsonElement field in ground.GetProperty("fields").EnumerateArray())
		{
			read.Add(field.GetProperty("name").GetString(), field.GetProperty("offset").GetInt32(),
				field.GetProperty("count").GetInt32());
		}

		// The fields beyond the vector, which a server from before L1 does not publish.
		if (ground.TryGetProperty("extras", out JsonElement extras))
		{
			read.ExtraFloats = extras.GetProperty("floats").GetInt32();
			read.ExtrasFlag = extras.TryGetProperty("flag", out JsonElement flag) ? flag.GetInt32() : 8;
			foreach (JsonElement field in extras.GetProperty("fields").EnumerateArray())
			{
				read.AddExtra(field.GetProperty("name").GetString(), field.GetProperty("offset").GetInt32());
			}
		}

		if (schema.TryGetProperty("strategist_observation", out JsonElement strategist))
		{
			read.StrategistFloats = strategist.GetProperty("floats").GetInt32();
			foreach (JsonElement field in strategist.GetProperty("fields").EnumerateArray())
			{
				read.AddStrategist(field.GetProperty("name").GetString(),
					field.GetProperty("offset").GetInt32(), field.GetProperty("count").GetInt32());
			}

			// The record blocks, so a policy can read "the x of unit 3" by name
			// rather than by arithmetic it agreed with the server about in a comment.
			foreach (string name in StrategistBlocks)
			{
				if (!strategist.TryGetProperty(name, out JsonElement described))
				{
					continue;
				}

				var fields = new List<string>();
				if (described.TryGetProperty("fields", out JsonElement named)
					&& named.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement field in named.EnumerateArray())
					{
						fields.Add(field.GetString());
					}
				}

				(int offset, int _) = read.Field(name, GdpyrPolicy.Strategist);
				read.AddBlock(name, new GdpyrBlock(name, offset,
					described.GetProperty("max").GetInt32(),
					described.GetProperty("floats_each").GetInt32(), fields));
			}

			if (strategist.TryGetProperty("scales", out JsonElement scales)
				&& scales.TryGetProperty("position_meters", out JsonElement position))
			{
				read.PositionScaleMeters = position.GetSingle();
			}
		}

		if (schema.TryGetProperty("feature_planes", out JsonElement planes))
		{
			read.PlaneFloats = planes.GetProperty("floats").GetInt32();
			read.PlaneSize = planes.GetProperty("size").GetInt32();
			read.PlaneChannels = planes.GetProperty("channels").GetInt32();
		}

		return read;
	}

	// ---- operations --------------------------------------------------------

	/// <summary>
	/// Claims a ground seat, spawning a bot when the side has none free
	/// (docs/AGENT_API.md §2.2). Returns the seat's peer id.
	/// </summary>
	/// <param name="kit">The kit the seat starts every episode with (docs/LOADOUT.md §9), or null for its bot's.</param>
	public async Task<int> AttachGroundAsync(int stepMul = 4, int peerId = 0,
		CancellationToken cancel = default, GdpyrKit kit = null)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "attach");
			writer.WriteString("team", "ground");
			writer.WriteString("policy", "ground");
			writer.WriteNumber("step_mul", stepMul);
			if (peerId != 0)
			{
				writer.WriteNumber("peer_id", peerId);
			}

			WriteKit(writer, kit);
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("seat").GetInt32();
	}

	/// <summary>
	/// Claims a strategist seat (docs/AGENT_API.md §2.2, §7.4). Returns its peer id.
	///
	/// The team is implied: there is no strategist seat on the ground force.
	/// </summary>
	public async Task<int> AttachStrategistAsync(int stepMul = 30, int peerId = 0,
		CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "attach");
			writer.WriteString("team", "strategist");
			writer.WriteString("policy", "strategist");
			writer.WriteNumber("step_mul", stepMul);
			if (peerId != 0)
			{
				writer.WriteNumber("peer_id", peerId);
			}
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("seat").GetInt32();
	}

	/// <summary>
	/// Submits one strategist decision: a list of commands applied in order, rate
	/// limited server-side by the APM cap (docs/AGENT_API.md §7.3, §7.4).
	///
	/// Fire-and-forget, like a ground action. A command that names units the seat
	/// does not own is refused by the same check a person's order gets and counted
	/// in <c>UnitManager.RejectedOrders</c>, so a policy emitting garbage shows up
	/// rather than silently doing nothing.
	/// </summary>
	public void ActCommands(int seat, IEnumerable<GdpyrCommand> commands, uint tick = 0) =>
		Write(AgentFrameKind.Request, 0, Body(writer =>
		{
			writer.WriteString("op", "act");
			writer.WriteNumber("seat", seat);
			writer.WriteNumber("tick", tick);
			writer.WriteStartObject("action");
			writer.WriteStartArray("commands");
			foreach (GdpyrCommand command in commands)
			{
				WriteCommand(writer, command);
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
		}));

	private static void WriteCommand(Utf8JsonWriter writer, GdpyrCommand command)
	{
		writer.WriteStartObject();
		writer.WriteString("cmd", command.Cmd ?? "noop");

		if (command.Kind != null)
		{
			writer.WriteString("kind", command.Kind);
		}

		if (command.Units != null)
		{
			writer.WriteStartArray("units");
			foreach (int unit in command.Units)
			{
				writer.WriteNumberValue(unit);
			}

			writer.WriteEndArray();
		}

		if (command.Target != null)
		{
			writer.WriteStartArray("target");
			foreach (float value in command.Target)
			{
				writer.WriteNumberValue(value);
			}

			writer.WriteEndArray();
		}

		if (command.TargetOwner != 0)
		{
			writer.WriteNumber("target_owner", command.TargetOwner);
		}

		if (command.Vehicle != 0)
		{
			writer.WriteNumber("vehicle", command.Vehicle);
		}

		if (command.Mode != null)
		{
			writer.WriteString("mode", command.Mode);
		}

		if (command.Structure != null)
		{
			writer.WriteString("structure", command.Structure);
			writer.WriteNumber("yaw", command.Yaw);
		}

		if (command.Slot >= 0)
		{
			writer.WriteNumber("slot", command.Slot);
		}

		// Standing production and the side's squads (docs/SQUADS.md §9).
		if (command.Every >= 0)
		{
			writer.WriteNumber("every", command.Every);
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

		if (command.Staging != null)
		{
			writer.WriteStartArray("staging");
			foreach (float value in command.Staging)
			{
				writer.WriteNumberValue(value);
			}

			writer.WriteEndArray();
		}

		if (command.Paused is { } paused)
		{
			writer.WriteBoolean("paused", paused);
		}

		if (command.Points >= 0)
		{
			writer.WriteNumber("points", command.Points);
		}

		writer.WriteNumber("barracks", command.Barracks);
		writer.WriteNumber("tier", command.Tier);
		writer.WriteEndObject();
	}

	/// <summary>
	/// The units a strategist seat commands, in the order its observation carries
	/// them (docs/AGENT_API.md §7.5).
	///
	/// One round trip per decision, which at a strategist's 2 Hz is nothing, and it
	/// is the only way to turn "the unit in slot 3" — which is what the observation
	/// speaks — into the id an <c>order</c> names.
	/// </summary>
	public async Task<List<GdpyrUnit>> ListUnitsAsync(int seat, CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "list_units");
			writer.WriteNumber("seat", seat);
		}, cancel).ConfigureAwait(false);

		var units = new List<GdpyrUnit>();
		if (!response.TryGetProperty("units", out JsonElement array)
			|| array.ValueKind != JsonValueKind.Array)
		{
			return units;
		}

		foreach (JsonElement element in array.EnumerateArray())
		{
			units.Add(new GdpyrUnit
			{
				Id = Whole(element, "id"),
				Tier = Whole(element, "tier"),
				Alive = element.TryGetProperty("alive", out JsonElement alive)
					&& alive.ValueKind == JsonValueKind.True,
				X = Real(element, "x"),
				Z = Real(element, "z"),
				Health = Real(element, "health"),
				Order = Whole(element, "order"),

				// Absent from a server that predates the vehicles, and read as zero there:
				// nobody riding, nothing with seats.
				RidingIn = Whole(element, "riding_in"),
				Seats = Whole(element, "seats"),
				Aboard = Whole(element, "aboard"),
				Y = Real(element, "y"),
				Squad = Whole(element, "squad"),
			});
		}

		return units;
	}

	/// <summary>
	/// The side's eight squads (docs/SQUADS.md §9), numbered 1–8: their owners, members,
	/// standing commands and phases. Control-plane state, read as <c>list_units</c> is.
	/// </summary>
	public async Task<List<GdpyrSquad>> ListSquadsAsync(int seat, CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "list_squads");
			writer.WriteNumber("seat", seat);
		}, cancel).ConfigureAwait(false);

		var squads = new List<GdpyrSquad>();
		if (!response.TryGetProperty("squads", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
		{
			return squads;
		}

		foreach (JsonElement element in array.EnumerateArray())
		{
			squads.Add(new GdpyrSquad
			{
				Number = Whole(element, "squad"),
				Owner = Whole(element, "owner"),
				Members = Wholes(element, "members"),
				Detached = Wholes(element, "detached"),
				Command = element.TryGetProperty("command", out JsonElement command)
					&& command.ValueKind == JsonValueKind.String ? command.GetString() : "none",
				Phase = element.TryGetProperty("phase", out JsonElement phase)
					&& phase.ValueKind == JsonValueKind.String ? phase.GetString() : "none",
				Seconds = Real(element, "seconds"),
				Staging = Reals(element, "staging"),
				Target = Reals(element, "target"),
				TargetOwner = Whole(element, "target_owner"),
				Foreign = Whole(element, "foreign"),
			});
		}

		return squads;
	}

	/// <summary>The side's standing production (docs/SQUADS.md §4, §9): the pause, the reserve and each rule.</summary>
	public async Task<GdpyrProduction> ListProductionAsync(int seat, CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "list_production");
			writer.WriteNumber("seat", seat);
		}, cancel).ConfigureAwait(false);

		var production = new GdpyrProduction
		{
			Paused = response.TryGetProperty("paused", out JsonElement paused) && paused.ValueKind == JsonValueKind.True,
			Reserve = Whole(response, "reserve"),
		};
		if (!response.TryGetProperty("rules", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
		{
			return production;
		}

		foreach (JsonElement element in array.EnumerateArray())
		{
			production.Rules.Add(new GdpyrProductionRule
			{
				Rule = Whole(element, "rule"),
				Barracks = element.TryGetProperty("barracks", out _) ? Whole(element, "barracks") : -1,
				Slot = element.TryGetProperty("slot", out _) ? Whole(element, "slot") : -1,
				Tier = Whole(element, "tier"),
				Every = Whole(element, "every"),
				Squad = Whole(element, "squad"),
				Status = element.TryGetProperty("status", out JsonElement status)
					&& status.ValueKind == JsonValueKind.String ? status.GetString() : "pending",
				NextTick = element.TryGetProperty("next_tick", out JsonElement next) && next.TryGetUInt32(out uint at)
					? at
					: 0,
				NextSeconds = Real(element, "next_seconds"),
				Setter = Whole(element, "setter"),
			});
		}

		return production;
	}

	private static int[] Wholes(JsonElement element, string name)
	{
		if (!element.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<int>();
		}

		var values = new int[array.GetArrayLength()];
		int i = 0;
		foreach (JsonElement value in array.EnumerateArray())
		{
			values[i++] = value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
		}

		return values;
	}

	/// <summary>A number array, or null where the field is null or missing.</summary>
	private static float[] Reals(JsonElement element, string name)
	{
		if (!element.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
		{
			return null;
		}

		var values = new float[array.GetArrayLength()];
		int i = 0;
		foreach (JsonElement value in array.EnumerateArray())
		{
			values[i++] = value.ValueKind == JsonValueKind.Number ? value.GetSingle() : 0f;
		}

		return values;
	}

	private static int Whole(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
			? value.GetInt32()
			: 0;

	private static float Real(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
			? value.GetSingle()
			: 0f;

	/// <summary>
	/// Places one of this session's seats, or a unit, where a scenario asked for it
	/// (docs/AGENT_API.md §9.1). Scenario plumbing, not something a policy uses.
	/// </summary>
	/// <param name="at">Where to put the seat, or null to leave it where it is and only equip <paramref name="kit"/>.</param>
	/// <param name="kit">The kit to equip and respawn with (docs/LOADOUT.md §9), or null to keep the seat's.</param>
	/// <param name="vehicle">A crew vehicle's slot to seat it in (docs/GROUND_VEHICLES.md §11), or −1 for none.</param>
	/// <param name="role">The seat in <paramref name="vehicle"/>: <c>driver</c>, <c>gunner</c> or <c>passenger</c>.</param>
	public Task SpawnSeatAsync(int seat, float[] at, float yaw = 0f, float pitch = 0f,
		CancellationToken cancel = default, GdpyrKit kit = null, int vehicle = -1, string role = null) =>
		RequestAsync(writer =>
		{
			writer.WriteString("op", "spawn");
			writer.WriteNumber("seat", seat);
			if (at != null)
			{
				WriteVector(writer, "at", at);
				writer.WriteStartArray("look");
				writer.WriteNumberValue(yaw);
				writer.WriteNumberValue(pitch);
				writer.WriteEndArray();
			}

			WriteKit(writer, kit);
			if (vehicle >= 0)
			{
				writer.WriteStartObject("vehicle_seat");
				writer.WriteNumber("vehicle", vehicle);
				writer.WriteString("role", role ?? "driver");
				writer.WriteEndObject();
			}
		}, cancel);

	/// <summary>
	/// Puts a crew vehicle on the field for a scenario (docs/GROUND_VEHICLES.md §11), free and
	/// outside the kiosk's cap: <paramref name="kind"/> <c>4x4</c> or <c>helicopter</c>,
	/// <paramref name="at"/> the ground it stands on (a helicopter's skids, hovering when off
	/// the ground), <paramref name="health"/> 0 for full. Returns its slot; the server refuses
	/// one with nowhere to stand.
	/// </summary>
	public async Task<int> SpawnVehicleAsync(string kind, float[] at, float yaw = 0f, float health = 0f,
		CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "spawn");
			writer.WriteString("vehicle", kind ?? "4x4");
			WriteVector(writer, "at", at);
			writer.WriteNumber("yaw", yaw);
			if (health > 0f)
			{
				writer.WriteNumber("health", health);
			}
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("vehicle").GetInt32();
	}

	/// <summary>
	/// Asks the vehicle kiosk for a crew vehicle for one of this session's ground seats
	/// (docs/GROUND_VEHICLES.md §11), through the validator a person's panel goes through.
	/// Returns <c>taken</c>, or the refusal's code — <c>dead</c>, <c>not_ground</c>,
	/// <c>not_at_kiosk</c>, <c>seated</c>, <c>mounted</c>, <c>carrying</c>, <c>piloting</c>,
	/// <c>invalid</c>, <c>out</c>, <c>not_ready</c>, <c>pad_blocked</c>, <c>too_soon</c> —
	/// which is an answer, not an error.
	/// </summary>
	public async Task<string> RequestVehicleAsync(int seat, string kind, CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "vehicle");
			writer.WriteNumber("seat", seat);
			writer.WriteString("kind", kind ?? "4x4");
		}, cancel).ConfigureAwait(false);

		return response.TryGetProperty("answer", out JsonElement answer) && answer.ValueKind == JsonValueKind.String
			? answer.GetString()
			: "unknown";
	}

	/// <summary>
	/// Every crew vehicle on the field and each kind's line at the kiosk
	/// (docs/GROUND_VEHICLES.md §11). Named for a strategist seat this session holds, only
	/// what its side sees; with <paramref name="seat"/> 0, every one.
	/// </summary>
	public async Task<(List<GdpyrVehicle> Vehicles, List<GdpyrKioskLine> Kiosk)> ListVehiclesAsync(int seat = 0,
		CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "list_vehicles");
			if (seat != 0)
			{
				writer.WriteNumber("seat", seat);
			}
		}, cancel).ConfigureAwait(false);

		return ReadVehicles(response);
	}

	/// <summary>A <c>vehicles</c> answer, read: what <see cref="ListVehiclesAsync"/> returns. Total: anything missing reads empty.</summary>
	public static (List<GdpyrVehicle> Vehicles, List<GdpyrKioskLine> Kiosk) ReadVehicles(JsonElement response)
	{
		var vehicles = new List<GdpyrVehicle>();
		var kiosk = new List<GdpyrKioskLine>();
		if (response.ValueKind != JsonValueKind.Object)
		{
			return (vehicles, kiosk);
		}

		if (response.TryGetProperty("vehicles", out JsonElement array) && array.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement element in array.EnumerateArray())
			{
				var roles = new List<string>();
				var peers = new List<int>();
				if (element.TryGetProperty("seats", out JsonElement seats) && seats.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement seat in seats.EnumerateArray())
					{
						roles.Add(seat.TryGetProperty("role", out JsonElement role) && role.ValueKind == JsonValueKind.String
							? role.GetString()
							: string.Empty);
						peers.Add(Whole(seat, "peer"));
					}
				}

				vehicles.Add(new GdpyrVehicle
				{
					Slot = Whole(element, "slot"),
					Type = element.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
						? type.GetString()
						: string.Empty,
					X = Real(element, "x"),
					Y = Real(element, "y"),
					Z = Real(element, "z"),
					Yaw = Real(element, "yaw"),
					Health = Real(element, "health"),
					Speed = Real(element, "speed"),
					Destroyed = element.TryGetProperty("destroyed", out JsonElement destroyed)
						&& destroyed.ValueKind == JsonValueKind.True,
					Airborne = element.TryGetProperty("airborne", out JsonElement airborne)
						&& airborne.ValueKind == JsonValueKind.True,
					FromKiosk = element.TryGetProperty("from_kiosk", out JsonElement fromKiosk)
						&& fromKiosk.ValueKind == JsonValueKind.True,
					Roles = roles.ToArray(),
					Peers = peers.ToArray(),
				});
			}
		}

		if (response.TryGetProperty("kiosk", out JsonElement lines) && lines.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement element in lines.EnumerateArray())
			{
				kiosk.Add(new GdpyrKioskLine
				{
					Type = element.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
						? type.GetString()
						: string.Empty,
					Status = element.TryGetProperty("status", out JsonElement status)
						&& status.ValueKind == JsonValueKind.String
							? status.GetString()
							: string.Empty,
					SecondsLeft = Whole(element, "seconds_left"),
				});
			}
		}

		return (vehicles, kiosk);
	}

	/// <summary>
	/// Asks for a kit for one of this session's ground seats (docs/LOADOUT.md §9): taken
	/// at the weapon locker it stands at (<paramref name="when"/> <c>"locker"</c>), through
	/// the validator a person's request goes through, or kept for its next spawn
	/// (<c>"spawn"</c>). Returns <c>"applied"</c>, or the refusal's code — <c>dead</c>,
	/// <c>not_at_locker</c>, <c>mounted</c>, <c>carrying</c>, <c>invalid</c>,
	/// <c>too_soon</c> — which is an answer, not an error. A kit that is not one throws.
	/// </summary>
	public async Task<string> LoadoutAsync(int seat, GdpyrKit kit, string when = "locker",
		CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "loadout");
			writer.WriteNumber("seat", seat);
			writer.WriteString("when", when);
			WriteKit(writer, kit ?? new GdpyrKit());
		}, cancel).ConfigureAwait(false);

		return response.TryGetProperty("applied", out JsonElement applied) && applied.ValueKind == JsonValueKind.True
			? "applied"
			: response.TryGetProperty("refusal", out JsonElement refusal) && refusal.ValueKind == JsonValueKind.String
				? refusal.GetString()
				: "unknown";
	}

	/// <summary>A kit as the server reads one (<c>AgentJson.TryReadKit</c>); nothing for null.</summary>
	internal static void WriteKit(Utf8JsonWriter writer, GdpyrKit kit)
	{
		if (kit == null)
		{
			return;
		}

		if (kit.Json != null)
		{
			writer.WritePropertyName("kit");
			writer.WriteRawValue(kit.Json);
			return;
		}

		writer.WriteStartObject("kit");
		writer.WriteString("primary", kit.Primary);
		writer.WriteNumber("magazines", kit.Magazines);
		writer.WriteNumber("grenades", kit.Grenades);
		writer.WriteString("armour", kit.Armour);
		writer.WriteEndObject();
	}

	/// <summary>Puts a unit on the field for a scenario. Returns its unit id.</summary>
	/// <param name="squad">The squad, 1–8, it starts in (docs/SQUADS.md §9); 0 for none.</param>
	/// <param name="squadSeat">For a squad: the strategist seat this session holds that it joins as, the squad's owner if it had none.</param>
	public async Task<int> SpawnUnitAsync(string unit, string team, float[] at, string order = "none",
		CancellationToken cancel = default, string autonomy = null, int squad = 0, int squadSeat = 0)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "spawn");
			writer.WriteString("unit", unit ?? "infantry");
			writer.WriteString("team", team ?? "strategist");
			writer.WriteString("order", order ?? "none");
			WriteVector(writer, "at", at);

			// The unit's micro-autonomy; left out, the side's default (docs/TACTICS.md §5.9).
			if (autonomy != null)
			{
				writer.WriteString("autonomy", autonomy);
			}

			if (squad != 0)
			{
				writer.WriteNumber("squad", squad);
				writer.WriteNumber("seat", squadSeat);
			}
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("unit").GetInt32();
	}

	/// <summary>
	/// Puts a unit on the field already aboard a vehicle, for a scenario
	/// (docs/VEHICLES.md §11): where <paramref name="vehicle"/> is, seated by the
	/// server, with <paramref name="loaderSeat"/> — a strategist seat this session holds —
	/// as the one its cargo answers to. Returns its unit id; the server refuses a vehicle
	/// that is not one, is full, or is the other side's.
	/// </summary>
	public async Task<int> SpawnAboardAsync(string unit, string team, int vehicle, int loaderSeat,
		CancellationToken cancel = default, string autonomy = null)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "spawn");
			writer.WriteString("unit", unit ?? "infantry");
			writer.WriteString("team", team ?? "strategist");
			writer.WriteString("order", "none");
			writer.WriteNumber("aboard", vehicle);
			writer.WriteNumber("seat", loaderSeat);
			if (autonomy != null)
			{
				writer.WriteString("autonomy", autonomy);
			}
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("unit").GetInt32();
	}

	/// <summary>
	/// Puts a finished structure on the map, free (docs/AGENT_API.md §9.1): a
	/// pillbox, a sandbag wall or a sniper tower, by name or by catalog index.
	/// Returns its slot; the server refuses one that does not fit where it was put.
	/// </summary>
	public async Task<int> SpawnStructureAsync(string structure, string team, float[] at, float yaw,
		CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "spawn");
			writer.WriteString("structure", structure ?? "pillbox");
			writer.WriteString("team", team ?? "strategist");
			writer.WriteNumber("yaw", yaw);
			WriteVector(writer, "at", at);
		}, cancel).ConfigureAwait(false);

		return response.GetProperty("structure").GetInt32();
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

	public Task DetachAsync(int seat, CancellationToken cancel = default) =>
		RequestAsync(writer =>
		{
			writer.WriteString("op", "detach");
			writer.WriteNumber("seat", seat);
		}, cancel);

	/// <summary>Switches this session between real time and stepped (docs/AGENT_API.md §5).</summary>
	public Task ConfigureAsync(bool stepped, int stepTimeoutMilliseconds = 10_000,
		bool featurePlanes = false, CancellationToken cancel = default) =>
		RequestAsync(writer =>
		{
			writer.WriteString("op", "config");
			writer.WriteString("mode", stepped ? "stepped" : "realtime");
			writer.WriteNumber("step_timeout_ms", stepTimeoutMilliseconds);
			writer.WriteBoolean("feature_planes", featurePlanes);
		}, cancel);

	/// <summary>
	/// Submits one seat's decision. Fire-and-forget: a trainer at 15 Hz per seat
	/// does not want an acknowledgement per action.
	/// </summary>
	public void Act(int seat, in AgentGroundAction action, uint tick = 0) =>
		Write(AgentFrameKind.Observation, 0, action.Pack(seat, tick));

	/// <summary>Advances the simulation by <paramref name="ticks"/>. Stepped mode only.</summary>
	public async Task<bool> StepAsync(int ticks = 1, CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "step");
			writer.WriteNumber("n", ticks);
		}, cancel).ConfigureAwait(false);

		Tick = response.GetProperty("tick").GetUInt32();

		_lastStep.Clear();
		if (response.TryGetProperty("seats", out JsonElement seats) && seats.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement seat in seats.EnumerateArray())
			{
				_lastStep.Add(new GdpyrSeatStatus
				{
					Seat = seat.TryGetProperty("seat", out JsonElement id) ? id.GetInt32() : 0,
					Alive = seat.TryGetProperty("alive", out JsonElement alive) && alive.GetBoolean(),
					PilotFallbacks = seat.TryGetProperty("pilot_fallbacks", out JsonElement fallbacks)
						? fallbacks.GetInt32()
						: 0,
				});
			}
		}

		return response.TryGetProperty("truncated", out JsonElement truncated) && truncated.GetBoolean();
	}

	/// <summary>
	/// Ends the round now and starts a fresh one (docs/AGENT_API.md §7.1), the strategist's
	/// balance at <paramref name="strategistPoints"/> when it is 0 or more, else the game mode's
	/// (§9.1). Scenario plumbing, the balance: a policy's episodes start as rounds do.
	/// </summary>
	public async Task ResetAsync(int seed = 0, CancellationToken cancel = default, int strategistPoints = -1)
	{
		JsonElement response = await RequestAsync(writer =>
		{
			writer.WriteString("op", "reset");
			writer.WriteNumber("seed", seed);
			if (strategistPoints >= 0)
			{
				writer.WriteNumber("strategist_points", strategistPoints);
			}
		}, cancel).ConfigureAwait(false);

		_observations.Clear();
		_events.Clear();
		if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("tick", out JsonElement tick)
			&& tick.TryGetUInt32(out uint resetTick))
		{
			_eventsFrom = resetTick + 1;
		}
	}

	/// <summary>A hash of the tick's simulation state, for measuring divergence (docs/AGENT_API.md §3).</summary>
	public async Task<string> StateHashAsync(CancellationToken cancel = default)
	{
		JsonElement response = await RequestAsync(writer => writer.WriteString("op", "state_hash"), cancel)
			.ConfigureAwait(false);

		return response.GetProperty("hash").GetString();
	}

	/// <summary>Asks for one seat's observation now, rather than waiting for the pushed one.</summary>
	public async Task<GdpyrObservation> ObserveAsync(int seat, CancellationToken cancel = default)
	{
		uint correlation = _correlation++;
		Write(AgentFrameKind.Request, correlation, Body(writer =>
		{
			writer.WriteString("op", "observe");
			writer.WriteNumber("seat", seat);
		}));

		while (true)
		{
			(AgentFrameKind kind, uint echoed, byte[] body) = await ReadFrameAsync(cancel).ConfigureAwait(false);
			if (kind == AgentFrameKind.Observation && echoed == correlation)
			{
				return DecodeObservation(body);
			}

			if (kind == AgentFrameKind.Error && echoed == correlation)
			{
				throw Failure(body);
			}

			Park(kind, body);
		}
	}

	/// <summary>The next pushed observation, blocking until one arrives.</summary>
	public async Task<GdpyrObservation> NextObservationAsync(CancellationToken cancel = default)
	{
		while (_observations.Count == 0)
		{
			(AgentFrameKind kind, uint _, byte[] body) = await ReadFrameAsync(cancel).ConfigureAwait(false);
			Park(kind, body);
		}

		return _observations.Dequeue();
	}

	/// <summary>
	/// The next pushed observation, or false when none has arrived. The non-blocking
	/// half of <see cref="NextObservationAsync"/>, for a loop that steps the
	/// simulation itself and reads back whatever that produced.
	/// </summary>
	public bool TryDequeueObservation(out GdpyrObservation observation)
	{
		if (_observations.Count == 0)
		{
			observation = null;
			return false;
		}

		observation = _observations.Dequeue();
		return true;
	}

	/// <summary>Everything on the event stream that has arrived and not yet been read.</summary>
	public IEnumerable<GdpyrEvent> DrainEvents()
	{
		while (_events.Count > 0)
		{
			yield return _events.Dequeue();
		}
	}

	/// <summary>
	/// Reads whatever has arrived without blocking, so events and observations queue
	/// up.
	///
	/// It files every frame already in the read buffer first and only then asks the
	/// socket, and it never asks the socket for a frame that has not arrived. The
	/// obvious spelling — <c>while (DataAvailable || TryDecodeBuffered(out _, …))</c>
	/// — is wrong, and quietly: <see cref="TryDecodeBuffered"/> *consumes* the frame
	/// it decodes, so testing it in a condition and discarding the result drops a
	/// frame and then blocks for the next one.
	/// </summary>
	public async Task PollAsync(CancellationToken cancel = default)
	{
		while (true)
		{
			if (TryDecodeBuffered(out AgentFrameKind kind, out uint _, out byte[] body))
			{
				Park(kind, body);
				continue;
			}

			if (!_stream.DataAvailable)
			{
				return;
			}

			await FillAsync(cancel).ConfigureAwait(false);
		}
	}

	public void Dispose()
	{
		try
		{
			Write(AgentFrameKind.Request, 0, Body(writer => writer.WriteString("op", "quit")));
		}
		catch (Exception)
		{
			// The socket is already gone; the server releases the seats either way.
		}

		_client.Dispose();
	}

	// ---- plumbing ----------------------------------------------------------

	private async Task<JsonElement> RequestAsync(Action<Utf8JsonWriter> write, CancellationToken cancel)
	{
		uint correlation = _correlation++;
		Write(AgentFrameKind.Request, correlation, Body(write));

		while (true)
		{
			(AgentFrameKind kind, uint echoed, byte[] body) = await ReadFrameAsync(cancel).ConfigureAwait(false);
			if (echoed == correlation && kind == AgentFrameKind.Response)
			{
				return JsonDocument.Parse(body).RootElement.Clone();
			}

			if (echoed == correlation && kind == AgentFrameKind.Error)
			{
				throw Failure(body);
			}

			Park(kind, body);
		}
	}

	/// <summary>Files an unsolicited frame so a request's reply is not lost behind it.</summary>
	private void Park(AgentFrameKind kind, byte[] body)
	{
		switch (kind)
		{
			case AgentFrameKind.Observation:
				// The server also pushes an observation on every decision tick. A client
				// that asks for its own with `observe` never reads those, so the queue is
				// bounded rather than allowed to grow for twenty minutes.
				while (_observations.Count >= MaxQueuedObservations)
				{
					_observations.Dequeue();
				}

				_observations.Enqueue(DecodeObservation(body));
				break;

			case AgentFrameKind.Event:
				ReadEvents(body);
				break;

			case AgentFrameKind.Error:
				// An unsolicited error is the server telling the session something went
				// wrong outside a request — a step timeout, or a human connecting into a
				// stepped round. Loud, because both change what the episode means.
				Console.Error.WriteLine($"[gdpyr] {Encoding.UTF8.GetString(body)}");
				break;
		}
	}

	private void ReadEvents(byte[] body)
	{
		using JsonDocument document = JsonDocument.Parse(body);
		if (!document.RootElement.TryGetProperty("events", out JsonElement events))
		{
			return;
		}

		foreach (JsonElement element in events.EnumerateArray())
		{
			var record = new GdpyrEvent();
			foreach (JsonProperty property in element.EnumerateObject())
			{
				// Read by value kind rather than by name: a server that ever emits a
				// numeric field called "kind" would otherwise take the client down with
				// an exception rather than being ignored.
				if (property.Name == "kind" && property.Value.ValueKind == JsonValueKind.String)
				{
					record.Kind = property.Value.GetString();
				}
				else if (property.Name == "tick" && property.Value.ValueKind == JsonValueKind.Number)
				{
					record.Tick = property.Value.GetUInt32();
				}
				else if (property.Value.ValueKind == JsonValueKind.Number)
				{
					record.Fields[property.Name] = property.Value.GetDouble();
				}
			}

			if (record.Tick < _eventsFrom)
			{
				continue;
			}

			while (_events.Count >= MaxQueuedEvents)
			{
				_events.Dequeue();
			}

			_events.Enqueue(record);
		}
	}

	/// <summary>
	/// Decodes one packed observation.
	///
	/// Which of the two vectors arrived is read off the frame rather than tracked
	/// per seat: the header says whether the planes are attached (bit 2), and what
	/// is left over matches exactly one of the two float counts the schema
	/// published. A frame that matches neither is a frame this client refuses to
	/// guess at, which is the same posture the schema version takes
	/// (docs/AGENT_API.md §4).
	/// </summary>
	private GdpyrObservation DecodeObservation(byte[] body)
	{
		const int header = 12;
		if (body.Length < header + 4)
		{
			throw new InvalidOperationException($"observation is {body.Length} bytes; it carries no vector");
		}

		int seat = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body);
		ushort flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4));
		uint tick = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8));

		bool planes = (flags & 4) != 0;
		bool extras = Schema.ExtraFloats > 0 && (flags & Schema.ExtrasFlag) != 0;
		int total = (body.Length - header) / 4;
		int planeFloats = planes ? Schema.PlaneFloats : 0;
		int extraFloats = extras ? Schema.ExtraFloats : 0;
		int vector = total - planeFloats - extraFloats;

		GdpyrPolicy policy;
		if (vector == Schema.Floats)
		{
			policy = GdpyrPolicy.Ground;
		}
		else if (Schema.StrategistFloats > 0 && vector == Schema.StrategistFloats)
		{
			policy = GdpyrPolicy.Strategist;
		}
		else
		{
			throw new InvalidOperationException(
				$"observation carries {vector} floats; the schema publishes {Schema.Floats} for a ground"
				+ $" seat and {Schema.StrategistFloats} for a strategist");
		}

		var values = new float[vector];
		for (int i = 0; i < values.Length; i++)
		{
			values[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(
				body.AsSpan(header + (i * 4)));
		}

		var grid = new float[planeFloats];
		for (int i = 0; i < grid.Length; i++)
		{
			grid[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(
				body.AsSpan(header + ((vector + i) * 4)));
		}

		var extra = new float[extraFloats];
		for (int i = 0; i < extra.Length; i++)
		{
			extra[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(
				body.AsSpan(header + ((vector + planeFloats + i) * 4)));
		}

		Tick = tick;
		return new GdpyrObservation
		{
			Seat = seat,
			Tick = tick,
			Omniscient = (flags & 1) != 0,
			Unbounded = (flags & 2) != 0,
			Policy = policy,
			Values = values,
			Planes = grid,
			Extras = extra,
		};
	}

	private static InvalidOperationException Failure(byte[] body)
	{
		using JsonDocument document = JsonDocument.Parse(body);
		JsonElement root = document.RootElement;
		string code = root.TryGetProperty("code", out JsonElement value) ? value.GetString() : "error";
		string message = root.TryGetProperty("message", out JsonElement text) ? text.GetString() : string.Empty;
		return new InvalidOperationException($"{code}: {message}");
	}

	private static byte[] Body(Action<Utf8JsonWriter> write)
	{
		var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			write(writer);
			writer.WriteEndObject();
		}

		return buffer.WrittenSpan.ToArray();
	}

	private void Write(AgentFrameKind kind, uint correlation, ReadOnlySpan<byte> body)
	{
		byte[] frame = AgentProtocol.Encode(kind, correlation, body);
		_stream.Write(frame, 0, frame.Length);
	}

	private async Task<(AgentFrameKind Kind, uint Correlation, byte[] Body)> ReadFrameAsync(
		CancellationToken cancel)
	{
		while (true)
		{
			if (TryDecodeBuffered(out AgentFrameKind kind, out uint correlation, out byte[] body))
			{
				return (kind, correlation, body);
			}

			await FillAsync(cancel).ConfigureAwait(false);
		}
	}

	/// <summary>One read into the buffer, growing it first when it is full.</summary>
	private async Task FillAsync(CancellationToken cancel)
	{
		if (_length == _buffer.Length)
		{
			Array.Resize(ref _buffer, Math.Min(_buffer.Length * 2, AgentProtocol.MaxFrameBytes));
		}

		int read = await _stream
			.ReadAsync(_buffer.AsMemory(_length, _buffer.Length - _length), cancel)
			.ConfigureAwait(false);

		if (read <= 0)
		{
			throw new InvalidOperationException("the gdpyr agent channel closed");
		}

		_length += read;
	}

	private bool TryDecodeBuffered(out AgentFrameKind kind, out uint correlation, out byte[] body)
	{
		body = null;
		if (!AgentProtocol.TryDecode(_buffer.AsSpan(0, _length), out kind, out correlation, out int offset,
			out int length, out int consumed, out bool fatal))
		{
			if (fatal)
			{
				throw new InvalidOperationException("the gdpyr agent channel sent an undecodable frame");
			}

			return false;
		}

		body = _buffer.AsSpan(offset, length).ToArray();
		Buffer.BlockCopy(_buffer, consumed, _buffer, 0, _length - consumed);
		_length -= consumed;
		return true;
	}
}
