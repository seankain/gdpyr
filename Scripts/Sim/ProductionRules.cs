using System;

namespace Gdpyr.Sim;

/// <summary>What makes a rule's units: a barracks, or a structure that trains (docs/NETCODE.md §10.8).</summary>
public enum ProductionSiteKind : byte
{
	Barracks = 0,
	Structure = 1,
}

/// <summary>
/// Where a production rule queues (docs/SQUADS.md §4.1): a barracks by its index, as
/// <c>ClientQueueUnit</c> names it, or a training structure by its slot, as <c>ClientTrain</c> does.
/// </summary>
public readonly struct ProductionSite : IEquatable<ProductionSite>
{
	public ProductionSite(ProductionSiteKind kind, byte index)
	{
		Kind = kind;
		Index = index;
	}

	public ProductionSiteKind Kind { get; }

	public byte Index { get; }

	public static ProductionSite Barracks(int index) => new(ProductionSiteKind.Barracks, (byte)index);

	public static ProductionSite Structure(int slot) => new(ProductionSiteKind.Structure, (byte)slot);

	public bool Equals(ProductionSite other) => Kind == other.Kind && Index == other.Index;

	public override bool Equals(object obj) => obj is ProductionSite other && Equals(other);

	public override int GetHashCode() => ((int)Kind << 8) | Index;

	public static bool operator ==(ProductionSite a, ProductionSite b) => a.Equals(b);

	public static bool operator !=(ProductionSite a, ProductionSite b) => !a.Equals(b);

	public override string ToString() => Kind == ProductionSiteKind.Barracks ? $"barracks {Index}" : $"structure {Index}";
}

/// <summary>What a rule did the last time it was due (docs/SQUADS.md §4.1); the card's text.</summary>
public enum ProductionStatus : byte
{
	/// <summary>Set, and not yet due since.</summary>
	Pending = 0,

	/// <summary>Queued a unit; counting down to the next.</summary>
	Queued = 1,

	/// <summary>Due, with its last unit still on the queue: one entry a rule at a time.</summary>
	WaitingEntry = 2,

	/// <summary>Due, and the site's queue is full.</summary>
	WaitingQueue = 3,

	/// <summary>Due, and the field holds <see cref="SimConfig.MaxUnits"/>.</summary>
	WaitingField = 4,

	/// <summary>Due, and its cost would take the balance below the reserve.</summary>
	WaitingPoints = 5,

	/// <summary>Due, behind a rule due before it that is waiting for points (SQ-D3).</summary>
	HeldBack = 6,

	/// <summary>The side's rules are paused.</summary>
	Paused = 7,

	/// <summary>The server's check refused the request; it is asked again an interval later.</summary>
	Refused = 8,
}

/// <summary>One standing-production rule (docs/SQUADS.md §4.1).</summary>
public struct ProductionRule
{
	public bool Active;

	public ProductionSite Site;

	/// <summary>The unit definition it queues.</summary>
	public byte Kind;

	/// <summary>Ticks between the units it queues: whole seconds, from the build time to <see cref="ProductionRules.MaxIntervalSeconds"/>.</summary>
	public int IntervalTicks;

	/// <summary>The squad 1–8 its units join, or 0 for none (§5.3).</summary>
	public byte Squad;

	/// <summary>When it is next due.</summary>
	public uint NextTick;

	/// <summary>When it last queued a unit; meaningful when <see cref="HasQueued"/>.</summary>
	public uint QueuedTick;

	public bool HasQueued;

	/// <summary>The peer that last set it. The rule's requests are made as this peer (§4.3).</summary>
	public int Setter;

	public ProductionStatus Status;

	/// <summary>The unit's cost, for the reserve; set with the rule from the catalog.</summary>
	public int Cost;

	/// <summary>The unit's build time, the floor of the interval.</summary>
	public int BuildTicks;

	public readonly int IntervalSeconds => IntervalTicks / SimConfig.TickRate;
}

/// <summary>
/// The side the rules queue on, as the engine half sees it: its balance, its queues and
/// the field. <see cref="TryQueue"/> is the same request a click makes (<c>ApplyBuild</c> or
/// <c>ApplyTrain</c>), made as the rule's setter, with the rule's tag on the entry.
/// </summary>
public interface IProductionSites
{
	/// <summary>The side's points now.</summary>
	int Balance { get; }

	/// <summary>Whether the field holds as many units as it can.</summary>
	bool FieldFull { get; }

	/// <summary>Whether <paramref name="site"/>'s queue is full.</summary>
	bool QueueFull(ProductionSite site);

	/// <summary>How many entries on <paramref name="site"/>'s queue carry <paramref name="tag"/>.</summary>
	int CountOfTag(ProductionSite site, byte tag);

	/// <summary>Queues one <paramref name="kind"/> at <paramref name="site"/> as <paramref name="setter"/>, tagged; whether it was queued and charged.</summary>
	bool TryQueue(ProductionSite site, byte kind, int setter, byte tag);

	/// <summary>Gives <paramref name="site"/>'s entries tagged <paramref name="from"/> the tag <paramref name="to"/>.</summary>
	void Retag(ProductionSite site, byte from, byte to);
}

/// <summary>
/// A side's standing production (docs/SQUADS.md §4): which barracks or structure queues
/// which unit every how many seconds, while the points last, and whether its units join a
/// squad. The side's two strategists share it (SQ-D4).
///
/// Each tick, the rules that are due are taken oldest due first, then by index (SQ-D3).
/// A rule waits while its last unit is still on the queue, while the queue or the field is
/// full, and while its cost would take the balance below the reserve (SQ-D2). A rule
/// waiting for points holds back every rule due after it, so that an expensive rule saves
/// up rather than being starved by a cheap one. A wait delays a unit and never skips one;
/// the next interval counts from when the unit was queued (SQ-D1).
///
/// The table decides; the engine half queues through <see cref="IProductionSites"/>.
/// Engine-free, deterministic and allocation-free after construction.
/// </summary>
public sealed class ProductionRules
{
	/// <summary>Rules a side may have: every barracks kind at every barracks (4 × 6), and 8 for structures.</summary>
	public const int Capacity = 32;

	public const int MaxIntervalSeconds = 600;

	/// <summary>The interval a new rule is offered, unless the unit takes longer to build.</summary>
	public const int DefaultIntervalSeconds = 20;

	/// <summary>The highest squad a rule may send its units to; squads are 1–8 on screen.</summary>
	public const int MaxSquad = 8;

	/// <summary>The highest reserve: what <c>ServerProductionState</c> carries in its two bytes.</summary>
	public const int MaxReserve = ushort.MaxValue;

	private readonly ProductionRule[] _rules = new ProductionRule[Capacity];

	/// <summary>The rules due on this tick, in the order they are taken. Reused every tick.</summary>
	private readonly int[] _due = new int[Capacity];

	/// <summary>Rules in the table.</summary>
	public int Count { get; private set; }

	/// <summary>Whether a new rule would be refused: <see cref="Capacity"/> are set.</summary>
	public bool IsFull => Count >= Capacity;

	/// <summary>Whether every rule is stopped, with its settings kept.</summary>
	public bool Paused { get; private set; }

	/// <summary>The balance below which rules may not spend (SQ-D2).</summary>
	public int Reserve { get; private set; }

	/// <summary>Units queued by rules since the table was last cleared. For the debug HUD.</summary>
	public int QueuedCount { get; private set; }

	/// <summary>Requests the server's checks refused. Anything but 0 is a bug in the engine half.</summary>
	public int Refusals { get; private set; }

	/// <summary>Bumped on every change worth sending to the strategists' cards.</summary>
	public uint Version { get; private set; }

	public ProductionRule At(int rule) => rule >= 0 && rule < Capacity ? _rules[rule] : default;

	/// <summary>The tag a rule's entries carry on a queue: its index plus one, so that 0 is an entry queued by hand.</summary>
	public static byte TagOf(int rule) => (byte)(rule + 1);

	/// <summary>The rule a tag names, or -1 for 0 (by hand) and for a tag no rule can carry.</summary>
	public static int RuleOf(byte tag) => tag >= 1 && tag <= Capacity ? tag - 1 : -1;

	/// <summary>The shortest interval for a unit: its build time, rounded up to whole seconds, and at least a second.</summary>
	public static int MinIntervalSeconds(int buildTicks) =>
		Math.Clamp((Math.Max(buildTicks, 0) + SimConfig.TickRate - 1) / SimConfig.TickRate, 1, MaxIntervalSeconds);

	/// <summary><paramref name="seconds"/> clamped to the unit's build time and <see cref="MaxIntervalSeconds"/>.</summary>
	public static int ClampIntervalSeconds(int seconds, int buildTicks) =>
		Math.Clamp(seconds, MinIntervalSeconds(buildTicks), MaxIntervalSeconds);

	/// <summary>The interval a new rule is offered: <see cref="DefaultIntervalSeconds"/>, or the build time when that is longer.</summary>
	public static int DefaultSeconds(int buildTicks) => ClampIntervalSeconds(DefaultIntervalSeconds, buildTicks);

	/// <summary>The rule for <paramref name="kind"/> at <paramref name="site"/>, or -1.</summary>
	public int Find(ProductionSite site, byte kind)
	{
		for (int r = 0; r < Capacity; r++)
		{
			if (_rules[r].Active && _rules[r].Site == site && _rules[r].Kind == kind)
			{
				return r;
			}
		}

		return -1;
	}

	/// <summary>
	/// Sets the rule for <paramref name="kind"/> at <paramref name="site"/>, or changes it, as
	/// <paramref name="setter"/>, and returns its index. A new rule is due at once. A changed
	/// rule keeps its place: it is next due an interval, the new one, after it last queued.
	/// -1 when the table is full or <paramref name="squad"/> is past <see cref="MaxSquad"/>.
	/// </summary>
	public int Set(ProductionSite site, byte kind, int seconds, byte squad, int cost, int buildTicks, int setter,
		uint tick)
	{
		if (squad > MaxSquad)
		{
			return -1;
		}

		int r = Find(site, kind);
		if (r < 0)
		{
			r = FreeSlot();
			if (r < 0)
			{
				return -1;
			}

			_rules[r] = new ProductionRule
			{
				Active = true,
				Site = site,
				Kind = kind,
				NextTick = tick,
				Status = Paused ? ProductionStatus.Paused : ProductionStatus.Pending,
			};
			Count++;
		}

		ref ProductionRule rule = ref _rules[r];
		rule.IntervalTicks = ClampIntervalSeconds(seconds, buildTicks) * SimConfig.TickRate;
		rule.Squad = squad;
		rule.Setter = setter;
		rule.Cost = Math.Max(cost, 0);
		rule.BuildTicks = Math.Max(buildTicks, 0);
		if (rule.HasQueued)
		{
			rule.NextTick = rule.QueuedTick + (uint)rule.IntervalTicks;
		}

		Version++;
		return r;
	}

	/// <summary>
	/// Removes a rule. Its entry on the queue, if it has one, is retagged 0 and finishes as a
	/// unit queued by hand (§4.2). False for a rule not in the table.
	/// </summary>
	public bool Remove(int rule, IProductionSites sites)
	{
		if (rule < 0 || rule >= Capacity || !_rules[rule].Active)
		{
			return false;
		}

		sites?.Retag(_rules[rule].Site, TagOf(rule), 0);
		_rules[rule] = default;
		Count--;
		Version++;
		return true;
	}

	/// <summary>
	/// Removes every rule at a site that is gone. Its queue went with it and was refunded,
	/// so nothing is retagged. Returns how many rules went.
	/// </summary>
	public int RemoveSite(ProductionSite site)
	{
		int removed = 0;
		for (int r = 0; r < Capacity; r++)
		{
			if (_rules[r].Active && _rules[r].Site == site)
			{
				_rules[r] = default;
				Count--;
				removed++;
			}
		}

		if (removed > 0)
		{
			Version++;
		}

		return removed;
	}

	/// <summary>
	/// Stops every rule, or starts them again. A rule that came due while paused is due at
	/// once when the pause ends; it queues one unit, not the ones it missed.
	/// </summary>
	public void SetPaused(bool paused)
	{
		if (Paused == paused)
		{
			return;
		}

		Paused = paused;
		for (int r = 0; r < Capacity; r++)
		{
			ref ProductionRule rule = ref _rules[r];
			if (rule.Active)
			{
				rule.Status = paused ? ProductionStatus.Paused
					: rule.HasQueued ? ProductionStatus.Queued : ProductionStatus.Pending;
			}
		}

		Version++;
	}

	/// <summary>Sets the balance below which rules may not spend; never below 0 nor above <see cref="MaxReserve"/>.</summary>
	public void SetReserve(int points)
	{
		points = Math.Clamp(points, 0, MaxReserve);
		if (Reserve != points)
		{
			Reserve = points;
			Version++;
		}
	}

	/// <summary>
	/// Hands the rules <paramref name="from"/> last set to <paramref name="to"/>, when
	/// <paramref name="from"/> is no longer a person or a policy in a strategist seat (§4.3,
	/// SQ-D4). With nobody to hand them to (0), they are removed, and their entries on the
	/// queues finish as units queued by hand. Returns how many rules changed hands or went.
	/// </summary>
	public int HandOver(int from, int to, IProductionSites sites)
	{
		if (from == 0 || from == to)
		{
			return 0;
		}

		int handed = 0;
		for (int r = 0; r < Capacity; r++)
		{
			if (!_rules[r].Active || _rules[r].Setter != from)
			{
				continue;
			}

			if (to == 0)
			{
				Remove(r, sites);
			}
			else
			{
				_rules[r].Setter = to;
			}

			handed++;
		}

		if (handed > 0)
		{
			Version++;
		}

		return handed;
	}

	/// <summary>
	/// A new round: no rules, no pause, no reserve, and the counters at 0. Nothing is retagged:
	/// the round's start empties the queues (<c>UnitManager.ClearUnits</c>).
	/// </summary>
	public void Clear()
	{
		Array.Clear(_rules);
		Count = 0;
		Paused = false;
		Reserve = 0;
		QueuedCount = 0;
		Refusals = 0;
		Version++;
	}

	/// <summary>Rules that are due and waiting for anything: their entry, room, points or another rule.</summary>
	public int WaitingCount
	{
		get
		{
			int waiting = 0;
			for (int r = 0; r < Capacity; r++)
			{
				bool waits = _rules[r].Status is ProductionStatus.WaitingEntry or ProductionStatus.WaitingQueue
					or ProductionStatus.WaitingField or ProductionStatus.WaitingPoints or ProductionStatus.HeldBack;
				waiting += _rules[r].Active && waits ? 1 : 0;
			}

			return waiting;
		}
	}

	/// <summary>
	/// One tick: every rule that is due, oldest due first, queues its unit or says what it is
	/// waiting for (§4.2). Returns how many units were queued.
	/// </summary>
	public int Tick(uint tick, IProductionSites sites)
	{
		if (Count == 0 || Paused || sites == null)
		{
			return 0;
		}

		int due = CollectDue(tick);
		int queued = 0;
		bool shortOfPoints = false;
		for (int i = 0; i < due; i++)
		{
			int r = _due[i];
			ref ProductionRule rule = ref _rules[r];
			if (shortOfPoints)
			{
				SetStatus(ref rule, ProductionStatus.HeldBack);
				continue;
			}

			byte tag = TagOf(r);
			if (sites.CountOfTag(rule.Site, tag) > 0)
			{
				SetStatus(ref rule, ProductionStatus.WaitingEntry);
				continue;
			}

			if (sites.QueueFull(rule.Site))
			{
				SetStatus(ref rule, ProductionStatus.WaitingQueue);
				continue;
			}

			if (sites.FieldFull)
			{
				SetStatus(ref rule, ProductionStatus.WaitingField);
				continue;
			}

			if ((long)sites.Balance - rule.Cost < Reserve)
			{
				SetStatus(ref rule, ProductionStatus.WaitingPoints);
				shortOfPoints = true;
				continue;
			}

			rule.NextTick = tick + (uint)rule.IntervalTicks;
			Version++;
			if (!sites.TryQueue(rule.Site, rule.Kind, rule.Setter, tag))
			{
				rule.Status = ProductionStatus.Refused;
				Refusals++;
				continue;
			}

			rule.QueuedTick = tick;
			rule.HasQueued = true;
			rule.Status = ProductionStatus.Queued;
			QueuedCount++;
			queued++;
		}

		return queued;
	}

	/// <summary>The rules due on <paramref name="tick"/> into <see cref="_due"/>, by next tick and then index.</summary>
	private int CollectDue(uint tick)
	{
		int due = 0;
		for (int r = 0; r < Capacity; r++)
		{
			if (!_rules[r].Active || tick < _rules[r].NextTick)
			{
				continue;
			}

			// Insertion in order: a rule goes after every rule due no later than it, so equal
			// next ticks keep the order of their indices.
			int at = due;
			while (at > 0 && _rules[_due[at - 1]].NextTick > _rules[r].NextTick)
			{
				_due[at] = _due[at - 1];
				at--;
			}

			_due[at] = r;
			due++;
		}

		return due;
	}

	private void SetStatus(ref ProductionRule rule, ProductionStatus status)
	{
		if (rule.Status != status)
		{
			rule.Status = status;
			Version++;
		}
	}

	private int FreeSlot()
	{
		for (int r = 0; r < Capacity; r++)
		{
			if (!_rules[r].Active)
			{
				return r;
			}
		}

		return -1;
	}
}

/// <summary>What the server makes of a strategist's production request (docs/SQUADS.md §8).</summary>
public enum ProductionVerdict : byte
{
	/// <summary>The rule is set, or changed.</summary>
	Set = 0,

	/// <summary>Seconds 0, and the rule was there: it is removed.</summary>
	Removed = 1,

	/// <summary>The sender is not a strategist. Counted.</summary>
	NotStrategist = 2,

	/// <summary>The site does not exist, is not the side's, or cannot train. Counted.</summary>
	NoSite = 3,

	/// <summary>The site does not make the kind. Counted.</summary>
	NotMade = 4,

	/// <summary>A squad past 8. Counted.</summary>
	NoSquad = 5,

	/// <summary>A 33rd rule, from a card that had not yet heard of the 32nd. Not counted: a race.</summary>
	TableFull = 6,

	/// <summary>Seconds 0 for a rule that is not there: the other strategist removed it a moment ago. Not counted.</summary>
	NoRule = 7,
}

/// <summary>
/// The checks a production request gets (docs/SQUADS.md §8), in the order <c>ClientIssueOrder</c>
/// makes them: the sender, then the site, the squad and the kind, each a number a client chose;
/// then what can change within a round trip, which is skipped without counting. The engine half
/// answers the questions about the scene and applies the verdict.
/// </summary>
public static class ProductionRequest
{
	/// <summary>Whether a refusal counts in <c>RejectedOrders</c>: something an honest client never sends.</summary>
	public static bool Counts(ProductionVerdict verdict) => verdict is ProductionVerdict.NotStrategist
		or ProductionVerdict.NoSite or ProductionVerdict.NotMade or ProductionVerdict.NoSquad;

	/// <summary>A site kind byte off the wire that names one.</summary>
	public static bool IsSiteKind(byte kind) => kind <= (byte)ProductionSiteKind.Structure;

	/// <summary>
	/// Whether a structure that trains <paramref name="kinds"/> kinds, <paramref name="first"/> and
	/// <paramref name="second"/>, makes <paramref name="kind"/>. Exact, unlike a click's
	/// <see cref="StructureTraining.TryChoose"/>, which reads any kind as the one a single-kind
	/// structure trains: a rule names what it queues.
	/// </summary>
	public static bool StructureMakes(byte first, byte second, int kinds, byte kind) =>
		kinds >= 1 && (kind == first || (kinds >= 2 && kind == second));

	public static ProductionVerdict Check(bool strategist, bool siteValid, bool makesKind, byte squad, int seconds,
		bool ruleExists, bool tableFull)
	{
		if (!strategist)
		{
			return ProductionVerdict.NotStrategist;
		}

		if (!siteValid)
		{
			return ProductionVerdict.NoSite;
		}

		if (squad > ProductionRules.MaxSquad)
		{
			return ProductionVerdict.NoSquad;
		}

		if (!makesKind)
		{
			return ProductionVerdict.NotMade;
		}

		if (seconds <= 0)
		{
			return ruleExists ? ProductionVerdict.Removed : ProductionVerdict.NoRule;
		}

		return !ruleExists && tableFull ? ProductionVerdict.TableFull : ProductionVerdict.Set;
	}
}
