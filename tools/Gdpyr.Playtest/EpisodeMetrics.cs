using System;
using System.Collections.Generic;

namespace Gdpyr.Playtest;

/// <summary>
/// What one episode produced, in the vocabulary an assertion names
/// (docs/AGENT_API.md §9.1).
///
/// Two streams go in — the events the game emitted, and the observation fields the
/// harness sampled — and named metrics come out: <c>events.kill.count</c>,
/// <c>events.damage.sum</c>, <c>observation.self.health</c>. Both are recorded with
/// the tick they happened on, because a failed assertion that does not say *when*
/// is a failed assertion somebody has to reproduce by hand.
///
/// Deliberately free of both Godot and the protocol client, so the metric
/// vocabulary is answered by <c>dotnet test</c> with no server and no engine.
/// </summary>
public sealed class EpisodeMetrics
{
	/// <summary>An accumulator over one numeric stream.</summary>
	private sealed class Series
	{
		public int Count;
		public double Sum;
		public double Min = double.PositiveInfinity;
		public double Max = double.NegativeInfinity;
		public double Last;

		/// <summary>The value the stream started with: what happened first (docs/GROUND_VEHICLES.md §11).</summary>
		public double First;

		/// <summary>The tick each of those last moved on, so a failure can name one.</summary>
		public uint LastTick;

		public uint FirstTick;

		public uint MinTick;
		public uint MaxTick;

		public void Add(double value, uint tick)
		{
			if (Count == 0)
			{
				First = value;
				FirstTick = tick;
			}

			Count++;
			Sum += value;
			Last = value;
			LastTick = tick;

			if (value < Min)
			{
				Min = value;
				MinTick = tick;
			}

			if (value > Max)
			{
				Max = value;
				MaxTick = tick;
			}
		}
	}

	private readonly Dictionary<string, Series> _series = new(StringComparer.Ordinal);
	private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

	/// <summary>Each seat's peer id by the seat's id, for a condition that names a seat (<c>victim=@heavy</c>).</summary>
	private readonly Dictionary<string, int> _seats = new(StringComparer.Ordinal);

	/// <summary>How many of each event kind arrived, and when the last one did.</summary>
	private readonly Dictionary<string, (int Count, uint LastTick)> _events = new(StringComparer.Ordinal);

	/// <summary>Every event as it arrived, for a filtered metric (<c>events.unit_lost[tier=2].count</c>).</summary>
	private readonly List<(string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields)> _records = new();

	public EpisodeMetrics(int seed) => Seed = seed;

	/// <summary>The seed this episode was labelled with. It does not determine it (docs/AGENT_API.md §3.1).</summary>
	public int Seed { get; }

	/// <summary>The tick the episode was started on.</summary>
	public uint StartTick { get; set; }

	/// <summary>The tick it stopped on.</summary>
	public uint EndTick { get; set; }

	/// <summary>True when the server was running with <c>--agent-omniscient</c>.</summary>
	public bool Omniscient { get; set; }

	/// <summary>True when the server was running with <c>--agent-unbounded</c>.</summary>
	public bool Unbounded { get; set; }

	/// <summary>Every metric name this episode can answer. For a helpful error on a typo.</summary>
	public IEnumerable<string> Names
	{
		get
		{
			foreach (string name in _events.Keys)
			{
				yield return $"events.{name}.count";
			}

			foreach (string name in _series.Keys)
			{
				yield return name;
			}

			foreach (string name in _counters.Keys)
			{
				yield return $"counters.{name}";
			}

			if (_events.ContainsKey("fire_taken"))
			{
				foreach (string name in PacingNames)
				{
					yield return name;
				}
			}
		}
	}

	/// <summary>
	/// The per-episode summary of the ground players' lives under unit fire
	/// (docs/ENGAGEMENT.md §5 E0), from the last <c>fire_taken</c> record of each (peer, life):
	/// lives counted; unit hits, near misses and rounds fired at them, summed; hits per round
	/// at them and near misses per hit; the most units with a line to one player; and the
	/// seconds from first seen to the first round at them and to the first hit, over the lives
	/// that had one. And from the last <c>unit_fire</c> record of each unit: the units' rate of
	/// fire — every round they fired over every second they had the trigger to pull — the
	/// shares of their engaging seconds they spent crouched and in cover, and of the units that
	/// died, how many, their mean rounds fired, and how many died dry. And from the last
	/// <c>cover_rhythm</c> record of each unit (§4.3): the seconds the units fought keeping the
	/// cover rhythm, the share of those they were crouched, and how many times a plan left its
	/// task while its unit was down in a pause.
	/// </summary>
	public static readonly string[] PacingNames =
	{
		"pacing.lives", "pacing.hits", "pacing.near_misses", "pacing.rounds_at", "pacing.hits_per_round",
		"pacing.near_misses_per_hit", "pacing.most_lines",
		"pacing.seen_to_hit.mean", "pacing.seen_to_hit.min", "pacing.seen_to_hit.max",
		"pacing.seen_to_round.mean", "pacing.seen_to_round.min", "pacing.seen_to_round.max",
		"pacing.fire_rate", "pacing.crouched_share", "pacing.cover_share", "pacing.unit_deaths",
		"pacing.rounds_per_life", "pacing.dry_at_death",
		"pacing.rhythm_seconds", "pacing.rhythm_share", "pacing.left_down",
	};

	/// <summary>
	/// The field an <c>events.&lt;kind&gt;.&lt;agg&gt;</c> shorthand aggregates, per
	/// event kind.
	///
	/// The shorthand exists because the design's own example writes
	/// <c>events.damage.sum</c> rather than <c>events.damage.amount.sum</c>, and one
	/// documented table is better than either a magic guess or an example that does
	/// not work. Anything not in this table has to be named in full.
	/// </summary>
	public static string DefaultFieldOf(string kind) => kind switch
	{
		"damage" => "amount",
		"kill" => "distance",
		"unit_built" or "unit_lost" => "tier",
		"node_captured" => "owner",
		"round_end" => "outcome",
		"round_start" => "seed",
		"squad_task" => "goal",
		"contact_spotted" => "observer",
		"node_contested" => "ticks",
		"unit_embarked" or "unit_disembarked" => "tier",
		"dropship_landed" => "aboard",
		"grenade_thrown" => "hidden",
		"unit_task" => "goal",
		"squad_drill" => "phase",
		"kit" => "primary",
		"resupply" => "rounds",
		"vehicle_requested" => "refusal",
		"vehicle_spawned" => "type",
		"vehicle_entered" or "vehicle_exited" => "seat",
		"vehicle_damaged" => "dealt",
		"vehicle_destroyed" => "weapon",
		"vehicle_rammed" => "speed",
		"unit_strike" => "killed",
		"operative" => "phase",
		"covering_fire" => "tier",
		"fire_taken" => "hits",
		"grenade_volley" => "grenades",
		"squad_spacing" => "largest_group",
		"unit_fire" => "rounds_fired",
		"ammo_trip" => "rounds",
		"fire_felt" => "delay",
		"hit_token" => "holders",
		"drill_cover" => "fired",
		"cover_rhythm" => "crouched_seconds",
		"unit_dry" => "rounds_fired",
		"squad_refill" => "dry",
		"ground_suppressed" => "suppressed_seconds",
		"squad_command" => "phase",
		"production_rule" => "act",
		_ => null,
	};

	/// <summary>Records one event off the stream (docs/AGENT_API.md §8).</summary>
	public void Event(string kind, uint tick, IReadOnlyDictionary<string, double> fields)
	{
		if (string.IsNullOrEmpty(kind))
		{
			return;
		}

		_events.TryGetValue(kind, out (int Count, uint LastTick) seen);
		_events[kind] = (seen.Count + 1, tick);
		_records.Add((kind, tick, fields));

		if (fields == null)
		{
			return;
		}

		foreach (KeyValuePair<string, double> field in fields)
		{
			Track($"events.{kind}.{field.Key}").Add(field.Value, tick);
		}
	}

	/// <summary>Records one observation field, by the name the schema publishes.</summary>
	public void Sample(string field, uint tick, double value) =>
		Track($"observation.{field}").Add(value, tick);

	/// <summary>Records a harness counter: pilot fallbacks, rejected orders, and the like.</summary>
	public void Counter(string name, int value) => _counters[name] = value;

	/// <summary>
	/// Names a seat's peer id, so an event filter can say <c>victim=@heavy</c> rather
	/// than a number the server chose when the seat attached.
	/// </summary>
	public void Seat(string id, int peerId)
	{
		if (!string.IsNullOrEmpty(id))
		{
			_seats[id] = peerId;
		}
	}

	/// <summary>
	/// Resolves a metric name to a number and the tick it last moved on. False when
	/// nothing in this episode answers to that name — which is a failed assertion
	/// rather than a zero, because a typo that silently reads as zero is an
	/// assertion that passes for the wrong reason.
	/// </summary>
	public bool TryValue(string metric, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;

		if (string.IsNullOrWhiteSpace(metric))
		{
			return false;
		}

		switch (metric)
		{
			case "round.ticks":
				value = EndTick >= StartTick ? EndTick - StartTick : 0d;
				return true;

			case "round.seconds":
				value = (EndTick >= StartTick ? EndTick - StartTick : 0d) / 60d;
				return true;
		}

		// events.<kind>[<field><op><value>,…].<rest> is the same vocabulary over the
		// events that match every condition.
		if (metric.StartsWith("events.", StringComparison.Ordinal) && metric.IndexOf('[') > 0)
		{
			return TryFiltered(metric, out value, out tick);
		}

		// events.<kind>.count is the number of events, not the last one's value, so it
		// is answered before anything reaches the series table.
		if (metric.StartsWith("events.", StringComparison.Ordinal)
			&& metric.EndsWith(".count", StringComparison.Ordinal))
		{
			string counted = metric[7..^6];
			if (_events.TryGetValue(counted, out (int Count, uint LastTick) seen))
			{
				value = seen.Count;
				tick = seen.LastTick;
				return true;
			}

			// An event kind that never fired has a count, and it is zero. A name that
			// is not an event kind falls through to the general path below, where
			// events.kill.distance.count is still the number of samples.
			if (AgentEventKinds.Contains(counted))
			{
				value = 0d;
				return true;
			}
		}

		if (metric.StartsWith("pacing.", StringComparison.Ordinal))
		{
			return TryPacing(metric, out value, out tick);
		}

		if (metric.StartsWith("counters.", StringComparison.Ordinal))
		{
			if (!_counters.TryGetValue(metric[9..], out int counter))
			{
				return false;
			}

			value = counter;
			return true;
		}

		// A bare name is the stream's last value; a trailing aggregate names one of
		// the ones the vocabulary has: count, sum, mean, min, max, last and first.
		if (TryRead(metric, "last", out value, out tick))
		{
			return true;
		}

		int dot = metric.LastIndexOf('.');
		if (dot <= 0)
		{
			return false;
		}

		string aggregate = metric[(dot + 1)..];
		string name = metric[..dot];

		if (!IsAggregate(aggregate))
		{
			return false;
		}

		if (aggregate == "distinct")
		{
			return TryDistinct(name, out value, out tick);
		}

		if (TryRead(name, aggregate, out value, out tick))
		{
			return true;
		}

		// events.<kind>.<agg> is shorthand for the kind's own field.
		if (!name.StartsWith("events.", StringComparison.Ordinal))
		{
			return false;
		}

		string kind = name[7..];
		string field = DefaultFieldOf(kind);
		if (field != null && TryRead($"events.{kind}.{field}", aggregate, out value, out tick))
		{
			return true;
		}

		// An event kind that never fired reads zero: "no kills this round" is a fact
		// about the round, not a typo — and so does one of its fields, named in full.
		// An observation field that answers to nothing still fails, because that one
		// *is* a typo — the harness samples every field the schema publishes, so a
		// name it does not know is a name that does not exist.
		value = 0d;
		tick = EndTick;
		int split = kind.IndexOf('.');
		if (split > 0 && AgentEventFields.TryGetValue(kind[..split], out string[] fields))
		{
			return Array.IndexOf(fields, kind[(split + 1)..]) >= 0;
		}

		return AgentEventKinds.Contains(kind);
	}

	/// <summary>
	/// One of <see cref="PacingNames"/>. A ratio with nothing under it — hits per round with
	/// no round fired at anybody — answers to nothing, as a typo does, rather than reading 0.
	/// </summary>
	private bool TryPacing(string metric, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;
		if (Array.IndexOf(PacingNames, metric) < 0)
		{
			return false;
		}

		if (metric is "pacing.fire_rate" or "pacing.crouched_share" or "pacing.cover_share" or "pacing.unit_deaths"
			or "pacing.rounds_per_life" or "pacing.dry_at_death")
		{
			return TryUnitFire(metric, out value, out tick);
		}

		if (metric is "pacing.rhythm_seconds" or "pacing.rhythm_share" or "pacing.left_down")
		{
			return TryCoverRhythm(metric, out value, out tick);
		}

		var last = new Dictionary<(double Peer, double Life), IReadOnlyDictionary<string, double>>();
		foreach ((string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields) record in _records)
		{
			if (record.Kind == "fire_taken" && record.Fields != null
				&& record.Fields.TryGetValue("peer", out double peer) && record.Fields.TryGetValue("life", out double life))
			{
				last[(peer, life)] = record.Fields;
				tick = record.Tick;
			}
		}

		double hits = 0d, nearMisses = 0d, roundsAt = 0d, mostLines = 0d;
		var seenToHit = new Series();
		var seenToRound = new Series();
		foreach (IReadOnlyDictionary<string, double> fields in last.Values)
		{
			hits += fields.GetValueOrDefault("hits");
			nearMisses += fields.GetValueOrDefault("near_misses");
			roundsAt += fields.GetValueOrDefault("rounds_at");
			mostLines = Math.Max(mostLines, fields.GetValueOrDefault("most_lines"));
			if (fields.TryGetValue("seen_to_hit", out double toHit) && toHit >= 0d)
			{
				seenToHit.Add(toHit, tick);
			}

			if (fields.TryGetValue("seen_to_round", out double toRound) && toRound >= 0d)
			{
				seenToRound.Add(toRound, tick);
			}
		}

		switch (metric)
		{
			case "pacing.lives":
				value = last.Count;
				return true;
			case "pacing.hits":
				value = hits;
				return true;
			case "pacing.near_misses":
				value = nearMisses;
				return true;
			case "pacing.rounds_at":
				value = roundsAt;
				return true;
			case "pacing.most_lines":
				value = mostLines;
				return true;
			case "pacing.hits_per_round":
				value = roundsAt > 0d ? hits / roundsAt : 0d;
				return roundsAt > 0d;
			case "pacing.near_misses_per_hit":
				value = hits > 0d ? nearMisses / hits : 0d;
				return hits > 0d;
		}

		Series series = metric.StartsWith("pacing.seen_to_hit.", StringComparison.Ordinal) ? seenToHit : seenToRound;
		if (series.Count == 0)
		{
			return false;
		}

		value = metric[(metric.LastIndexOf('.') + 1)..] switch
		{
			"mean" => series.Sum / series.Count,
			"min" => series.Min,
			_ => series.Max,
		};
		return true;
	}

	/// <summary>The <c>unit_fire</c> half of <see cref="PacingNames"/>, from each unit's last record.</summary>
	private bool TryUnitFire(string metric, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;
		var last = new Dictionary<double, IReadOnlyDictionary<string, double>>();
		foreach ((string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields) record in _records)
		{
			if (record.Kind == "unit_fire" && record.Fields != null && record.Fields.TryGetValue("unit", out double unit))
			{
				last[unit] = record.Fields;
				tick = record.Tick;
			}
		}

		double rounds = 0d, seconds = 0d, engaged = 0d, crouched = 0d, cover = 0d;
		double deaths = 0d, roundsOfDead = 0d, dry = 0d;
		foreach (IReadOnlyDictionary<string, double> fields in last.Values)
		{
			rounds += fields.GetValueOrDefault("rounds_fired");
			seconds += fields.GetValueOrDefault("trigger_seconds");
			engaged += fields.GetValueOrDefault("engaged_seconds");
			crouched += fields.GetValueOrDefault("crouched_seconds");
			cover += fields.GetValueOrDefault("cover_seconds");

			// end: 0 alive, 1 dead, 2 dead and dry.
			double end = fields.GetValueOrDefault("end");
			if (end > 0d)
			{
				deaths++;
				roundsOfDead += fields.GetValueOrDefault("rounds_fired");
				dry += end > 1d ? 1d : 0d;
			}
		}

		switch (metric)
		{
			case "pacing.fire_rate":
				value = seconds > 0d ? rounds / seconds : 0d;
				return seconds > 0d;
			case "pacing.crouched_share":
				value = engaged > 0d ? crouched / engaged : 0d;
				return engaged > 0d;
			case "pacing.cover_share":
				value = engaged > 0d ? cover / engaged : 0d;
				return engaged > 0d;
			case "pacing.unit_deaths":
				value = deaths;
				return true;
			case "pacing.dry_at_death":
				value = dry;
				return true;
			default:
				value = deaths > 0d ? roundsOfDead / deaths : 0d;
				return deaths > 0d;
		}
	}

	/// <summary>
	/// The <c>cover_rhythm</c> half of <see cref="PacingNames"/>, from each unit's last record. A
	/// share with no second kept in the rhythm answers to nothing.
	/// </summary>
	private bool TryCoverRhythm(string metric, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;
		var last = new Dictionary<double, IReadOnlyDictionary<string, double>>();
		foreach ((string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields) record in _records)
		{
			if (record.Kind == "cover_rhythm" && record.Fields != null && record.Fields.TryGetValue("unit", out double unit))
			{
				last[unit] = record.Fields;
				tick = record.Tick;
			}
		}

		double seconds = 0d, crouched = 0d, leftDown = 0d;
		foreach (IReadOnlyDictionary<string, double> fields in last.Values)
		{
			seconds += fields.GetValueOrDefault("rhythm_seconds");
			crouched += fields.GetValueOrDefault("crouched_seconds");
			leftDown += fields.GetValueOrDefault("left_down");
		}

		switch (metric)
		{
			case "pacing.rhythm_seconds":
				value = seconds;
				return true;
			case "pacing.left_down":
				value = leftDown;
				return true;
			default:
				value = seconds > 0d ? crouched / seconds : 0d;
				return seconds > 0d;
		}
	}

	/// <summary>
	/// <c>events.&lt;kind&gt;[.&lt;field&gt;].distinct</c>: how many different values the field
	/// took over every record of the kind; the kind's own field when none is named. Nothing
	/// recorded reads zero, as a count does; a kind or field nothing answers to fails, and so
	/// does any name that is not an event's.
	/// </summary>
	private bool TryDistinct(string name, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;
		if (!name.StartsWith("events.", StringComparison.Ordinal))
		{
			return false;
		}

		string rest = name[7..];
		int split = rest.IndexOf('.');
		string kind = split < 0 ? rest : rest[..split];
		string field = split < 0 ? DefaultFieldOf(kind) : rest[(split + 1)..];
		if (field == null || !AgentEventFields.TryGetValue(kind, out string[] known) || Array.IndexOf(known, field) < 0)
		{
			return false;
		}

		var seen = new HashSet<double>();
		foreach ((string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields) record in _records)
		{
			if (record.Kind == kind && record.Fields != null && record.Fields.TryGetValue(field, out double sample))
			{
				seen.Add(sample);
				tick = record.Tick;
			}
		}

		value = seen.Count;
		return true;
	}

	/// <summary>
	/// The aggregates a metric can end in. <c>distinct</c> — how many different values a field
	/// took, so "units near-missed by one round start reacting on different ticks" can be
	/// said (docs/ENGAGEMENT.md §5 E1) — is the events' only: an observation series fails it.
	/// </summary>
	private static bool IsAggregate(string name) =>
		name is "count" or "sum" or "mean" or "min" or "max" or "last" or "first" or "distinct";

	/// <summary>
	/// Every event kind the game emits (docs/AGENT_API.md §8), so that
	/// <c>events.kill.count</c> is zero in a round with no kills and a typo is
	/// still a failure rather than a silent zero.
	/// </summary>
	public static readonly HashSet<string> AgentEventKinds = new(StringComparer.Ordinal)
	{
		"round_start", "round_end", "kill", "damage", "unit_built", "unit_lost", "node_captured",
		"seat_attached", "seat_released", "structure_placed", "structure_built", "structure_lost",
		"squad_task", "contact_spotted", "node_contested", "unit_embarked", "unit_disembarked", "dropship_landed",
		"grenade_thrown", "unit_task", "squad_drill", "kit", "resupply",
		"vehicle_requested", "vehicle_spawned", "vehicle_entered", "vehicle_exited", "vehicle_damaged",
		"vehicle_destroyed", "vehicle_rammed", "unit_strike", "operative", "covering_fire",
		"fire_taken", "grenade_volley", "squad_spacing", "unit_fire", "ammo_trip", "fire_felt", "hit_token",
		"drill_cover", "cover_rhythm", "unit_dry", "squad_refill", "ground_suppressed", "squad_command",
		"production_rule",
	};

	/// <summary>
	/// The fields each kind carries, as the game's event schema names them, so that a
	/// filter or an aggregate over a field the kind does not have is a typo rather
	/// than a zero — which it would otherwise read as when no event matched.
	/// </summary>
	public static readonly Dictionary<string, string[]> AgentEventFields = new(StringComparer.Ordinal)
	{
		["round_start"] = new[] { "seed", "ground_tickets", "strategist_points", "duration_minutes" },
		["round_end"] = new[] { "outcome", "ground_tickets", "units_lost", "duration_minutes", "units_built" },
		["kill"] = new[] { "attacker", "victim", "weapon", "distance", "rounds_fired" },
		["damage"] = new[] { "attacker", "victim", "weapon", "amount", "remaining", "absorbed", "region", "penetration" },
		["unit_built"] = new[] { "unit", "tier", "barracks", "x", "z" },
		["unit_lost"] = new[] { "unit", "tier", "killer", "x", "z" },
		["node_captured"] = new[] { "node", "owner", "claimant", "x", "z" },
		["seat_attached"] = new[] { "seat", "policy", "step_mul" },
		["seat_released"] = new[] { "seat", "policy", "reason" },
		["structure_placed"] = new[] { "structure", "type", "builders", "x", "z" },
		["structure_built"] = new[] { "structure", "type", "x", "z" },
		["structure_lost"] = new[] { "structure", "type", "killer", "x", "z" },
		["squad_task"] = new[] { "strategist", "squad", "goal", "x", "z" },
		["contact_spotted"] = new[] { "peer", "observer", "first", "x", "z" },
		["node_contested"] = new[] { "node", "owner", "contested", "ticks" },
		["unit_embarked"] = new[] { "unit", "vehicle", "tier", "x", "z" },
		["unit_disembarked"] = new[] { "unit", "vehicle", "tier", "x", "z" },
		["dropship_landed"] = new[] { "unit", "aboard", "x", "z" },
		["grenade_thrown"] = new[] { "thrower", "tier", "hidden", "x", "z" },
		["unit_task"] = new[] { "unit", "tier", "goal", "x", "z" },
		["squad_drill"] = new[] { "squad", "phase", "elements", "x", "z" },
		["kit"] = new[] { "peer", "primary", "armour", "magazines", "grenades" },
		["resupply"] = new[] { "peer", "rounds", "grenades", "armour", "since_hurt", "pistol" },
		["vehicle_requested"] = new[] { "peer", "type", "refusal" },
		["vehicle_spawned"] = new[] { "vehicle", "type", "peer", "x", "z" },
		["vehicle_entered"] = new[] { "peer", "vehicle", "seat" },
		["vehicle_exited"] = new[] { "peer", "vehicle", "seat", "x", "z" },
		["vehicle_damaged"] = new[] { "attacker", "vehicle", "weapon", "dealt", "health" },
		["vehicle_destroyed"] = new[] { "attacker", "vehicle", "weapon", "x", "z" },
		["vehicle_rammed"] = new[] { "vehicle", "unit", "killer", "speed", "x", "z" },
		["unit_strike"] = new[] { "unit", "end", "killed", "x", "z" },
		["operative"] = new[] { "unit", "phase", "act", "x", "z" },
		["covering_fire"] = new[] { "unit", "tier", "x", "z" },
		["fire_taken"] = new[]
			{ "peer", "hits", "near_misses", "seen_to_hit", "seen_to_round", "most_lines", "rounds_at", "life" },
		["grenade_volley"] = new[] { "peer", "grenades", "x", "z" },
		["squad_spacing"] = new[] { "squad", "members", "largest_group", "nearest", "engaged", "first" },
		["unit_fire"] = new[]
		{
			"unit", "tier", "rounds_fired", "trigger_seconds", "engaged_seconds", "crouched_seconds", "end",
			"cover_seconds",
		},
		["ammo_trip"] = new[] { "unit", "tier", "rounds", "x", "z" },
		["fire_felt"] = new[] { "unit", "tier", "fire", "delay", "x", "z" },
		["hit_token"] = new[] { "unit", "tier", "peer", "holders", "meters", "waited", "act" },
		["drill_cover"] = new[] { "squad", "serial", "holders", "fired", "over", "covering" },
		["cover_rhythm"] = new[] { "unit", "tier", "left_down", "rhythm_seconds", "crouched_seconds" },
		["unit_dry"] = new[] { "unit", "tier", "full", "rounds_fired", "x", "z" },
		["squad_refill"] = new[] { "strategist", "squad", "members", "dry", "share" },
		["ground_suppressed"] = new[] { "peer", "suppressed_seconds", "ducking_seconds", "life" },
		["squad_command"] = new[] { "peer", "squad", "command", "x", "z", "seconds", "phase", "members", "foreign" },
		["production_rule"] = new[] { "peer", "site", "tier", "interval", "squad", "act" },
	};

	/// <summary>
	/// A metric over the events of one kind that match every condition in the
	/// brackets: <c>events.node_captured[owner=1,claimant=2].count</c> is how many
	/// strategist nodes the ground force took, <c>events.unit_lost[tier=2].count</c>
	/// how many tanks died. A condition is a field, one of <c>=</c> <c>!=</c>
	/// <c>&lt;</c> <c>&lt;=</c> <c>&gt;</c> <c>&gt;=</c>, and a number — or
	/// <c>@</c> and a seat's id, which is that seat's peer id:
	/// <c>events.damage[victim=@heavy].count</c> is the hits one seat took. What follows
	/// the brackets is what follows a kind anywhere else — <c>count</c>, an
	/// aggregate of the kind's own field, or a field and an aggregate. Nothing
	/// matching reads zero, as a kind that never fired does; a kind, a field, a seat
	/// or an operator nothing answers to fails.
	/// </summary>
	private bool TryFiltered(string metric, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;

		int open = metric.IndexOf('[');
		int close = metric.IndexOf(']', open + 1);
		if (close < 0 || close + 2 > metric.Length || metric[close + 1] != '.')
		{
			return false;
		}

		string kind = metric[7..open];
		if (!AgentEventFields.TryGetValue(kind, out string[] known))
		{
			return false;
		}

		string[] terms = metric[(open + 1)..close].Split(',');
		var conditions = new (string Field, string Op, double Value)[terms.Length];
		for (int i = 0; i < terms.Length; i++)
		{
			if (!TryCondition(terms[i], known, out conditions[i]))
			{
				return false;
			}
		}

		string rest = metric[(close + 2)..];
		string field;
		string aggregate;
		if (rest == "count")
		{
			field = null;
			aggregate = "count";
		}
		else if (IsAggregate(rest))
		{
			field = DefaultFieldOf(kind);
			aggregate = rest;
			if (field == null)
			{
				return false;
			}
		}
		else
		{
			int dot = rest.LastIndexOf('.');
			field = dot < 0 ? rest : rest[..dot];
			aggregate = dot < 0 ? "last" : rest[(dot + 1)..];
		}

		if (!IsAggregate(aggregate) || (field != null && Array.IndexOf(known, field) < 0))
		{
			return false;
		}

		var series = new Series();
		HashSet<double> distinct = aggregate == "distinct" ? new HashSet<double>() : null;
		int matched = 0;
		uint matchedTick = EndTick;
		foreach ((string Kind, uint Tick, IReadOnlyDictionary<string, double> Fields) record in _records)
		{
			if (record.Kind != kind || !Matches(record.Fields, conditions))
			{
				continue;
			}

			matched++;
			matchedTick = record.Tick;
			if (field != null && record.Fields != null && record.Fields.TryGetValue(field, out double sample))
			{
				series.Add(sample, record.Tick);
				distinct?.Add(sample);
			}
		}

		if (field == null)
		{
			value = matched;
			tick = matchedTick;
			return true;
		}

		if (series.Count == 0)
		{
			return true;
		}

		value = aggregate switch
		{
			"count" => series.Count,
			"sum" => series.Sum,
			"mean" => series.Sum / series.Count,
			"min" => series.Min,
			"max" => series.Max,
			"first" => series.First,
			"distinct" => distinct.Count,
			_ => series.Last,
		};
		tick = aggregate switch
		{
			"min" => series.MinTick,
			"max" => series.MaxTick,
			"first" => series.FirstTick,
			_ => series.LastTick,
		};
		return true;
	}

	private bool TryCondition(string term, string[] known, out (string Field, string Op, double Value) condition)
	{
		condition = default;
		int at = term.IndexOfAny(new[] { '=', '!', '<', '>' });
		if (at <= 0)
		{
			return false;
		}

		int length = at + 1 < term.Length && term[at + 1] == '=' ? 2 : 1;
		string op = term.Substring(at, length);
		string field = term[..at].Trim();
		string operand = term[(at + length)..].Trim();
		if (op is not ("=" or "!=" or "<" or "<=" or ">" or ">=") || Array.IndexOf(known, field) < 0)
		{
			return false;
		}

		double wanted;
		if (operand.StartsWith('@'))
		{
			if (!_seats.TryGetValue(operand[1..], out int peer))
			{
				return false;
			}

			wanted = peer;
		}
		else if (!double.TryParse(operand, System.Globalization.NumberStyles.Float,
			System.Globalization.CultureInfo.InvariantCulture, out wanted))
		{
			return false;
		}

		condition = (field, op, wanted);
		return true;
	}

	private static bool Matches(IReadOnlyDictionary<string, double> fields,
		(string Field, string Op, double Value)[] conditions)
	{
		for (int i = 0; i < conditions.Length; i++)
		{
			(string field, string op, double wanted) = conditions[i];
			if (fields == null || !fields.TryGetValue(field, out double actual))
			{
				return false;
			}

			bool holds = op switch
			{
				"=" => actual == wanted,
				"!=" => actual != wanted,
				"<" => actual < wanted,
				"<=" => actual <= wanted,
				">" => actual > wanted,
				_ => actual >= wanted,
			};

			if (!holds)
			{
				return false;
			}
		}

		return true;
	}

	private bool TryRead(string name, string aggregate, out double value, out uint tick)
	{
		value = 0d;
		tick = EndTick;

		if (!_series.TryGetValue(name, out Series series) || series.Count == 0)
		{
			return false;
		}

		switch (aggregate)
		{
			case "count":
				value = series.Count;
				tick = series.LastTick;
				return true;

			case "sum":
				value = series.Sum;
				tick = series.LastTick;
				return true;

			case "mean":
				value = series.Sum / series.Count;
				tick = series.LastTick;
				return true;

			case "min":
				value = series.Min;
				tick = series.MinTick;
				return true;

			case "max":
				value = series.Max;
				tick = series.MaxTick;
				return true;

			case "first":
				value = series.First;
				tick = series.FirstTick;
				return true;

			case "distinct":
				// The events' only (IsAggregate).
				return false;

			default:
				value = series.Last;
				tick = series.LastTick;
				return true;
		}
	}

	private Series Track(string name)
	{
		if (!_series.TryGetValue(name, out Series found))
		{
			found = new Series();
			_series[name] = found;
		}

		return found;
	}
}
