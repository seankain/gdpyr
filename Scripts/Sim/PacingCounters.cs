using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// One ground player's life under the strategist's unit fire (docs/ENGAGEMENT.md §5 E0):
/// what its units fired at the player, what hit and what went close, how many units had a
/// line to them at once, and how long after the first unit saw them the first round and
/// the first hit came. Counted server-side under <c>--bot-ai htn</c>; it changes nothing
/// a person feels.
/// </summary>
public struct FireTakenLife
{
	/// <summary>The player.</summary>
	public int PeerId;

	/// <summary>The tick the life was first counted on: its key, with <see cref="PeerId"/>.</summary>
	public uint StartTick;

	/// <summary>Unit rounds that struck the player's capsule.</summary>
	public int Hits;

	/// <summary>Unit rounds that passed within <see cref="NearMiss.Meters"/> of the player's axis, or whose blast reached them, and did not hit them.</summary>
	public int NearMisses;

	/// <summary>Unit rounds fired with the player the unit's target: not at a place, and not at somebody else.</summary>
	public int RoundsAt;

	/// <summary>The most units whose target was the player on any one tick.</summary>
	public int MostLines;

	public bool Seen;
	public uint FirstSeenTick;
	public bool Hit;
	public uint FirstHitTick;
	public bool FiredAt;
	public uint FirstRoundTick;

	/// <summary>
	/// Ticks a ground bot spent under fire it reacts to (<c>GroundFact.Suppressed</c>), and of
	/// those the ticks it was down behind its wall (docs/ENGAGEMENT.md §5 E8). Zero for a person.
	/// </summary>
	public int SuppressedTicks;
	public int DuckingTicks;

	/// <summary>Something was counted since the record was last sent.</summary>
	public bool Changed;

	/// <summary>The record has been sent at least once, and when it was last.</summary>
	public bool Sent;
	public uint SentTick;

	public bool Open;

	/// <summary>Whether anything at all was counted: a life no unit saw or fired at is not reported.</summary>
	public readonly bool HasAny => Seen || Hits > 0 || NearMisses > 0 || RoundsAt > 0;

	/// <summary>Seconds from the first unit seeing the player to the first unit hit; -1 with no hit.</summary>
	public readonly float SeenToHitSeconds =>
		Hit && Seen ? (FirstHitTick - FirstSeenTick) / (float)SimConfig.TickRate : -1f;

	/// <summary>Seconds from the first unit seeing the player to the first unit round fired at them; -1 with none.</summary>
	public readonly float SeenToRoundSeconds =>
		FiredAt && Seen ? (FirstRoundTick - FirstSeenTick) / (float)SimConfig.TickRate : -1f;

	public readonly float SuppressedSeconds => SuppressedTicks / (float)SimConfig.TickRate;

	public readonly float DuckingSeconds => DuckingTicks / (float)SimConfig.TickRate;
}

/// <summary>
/// Every ground player's open <see cref="FireTakenLife"/>, and when each is due to be
/// reported (docs/ENGAGEMENT.md §5 E0). A record is cumulative over its life and sent
/// when it has changed, at most every <see cref="SendIntervalTicks"/>, and once more when
/// the life ends: a reader takes the last record of each (peer, life). The harness has no
/// end-of-episode hook, so a life still open when an episode stops is as fresh as its last
/// record, at most <see cref="SendIntervalTicks"/> behind. Fixed-size, nothing allocated
/// after construction.
/// </summary>
public sealed class FireTakenBook
{
	/// <summary>Lives open at once: players on the ground side.</summary>
	public const int Capacity = 64;

	/// <summary>The shortest gap between two records of one life [ticks]: a quarter second.</summary>
	public const int SendIntervalTicks = SimConfig.TickRate / 4;

	private readonly FireTakenLife[] _lives = new FireTakenLife[Capacity];
	private readonly int[] _lines = new int[Capacity];

	/// <summary>Slots there are to walk: every open life is at an index below this.</summary>
	public int Slots => Capacity;

	public ref readonly FireTakenLife At(int slot) => ref _lives[slot];

	/// <summary>Records it could not open a life for, because every slot was taken.</summary>
	public int Overflows { get; private set; }

	public void Clear()
	{
		Array.Clear(_lives);
		Array.Clear(_lines);
		Overflows = 0;
	}

	/// <summary>A unit round struck <paramref name="peerId"/>.</summary>
	public void NoteHit(int peerId, uint tick)
	{
		int slot = Open(peerId, tick);
		if (slot < 0)
		{
			return;
		}

		ref FireTakenLife life = ref _lives[slot];
		life.Hits++;
		if (!life.Hit)
		{
			life.Hit = true;
			life.FirstHitTick = tick;
		}

		// A hit from a unit that had no line to them — a round at a place, or at somebody
		// else — is the moment they were first under a unit's fire.
		SeeAt(ref life, tick);
		life.Changed = true;
	}

	/// <summary>A unit round went close by <paramref name="peerId"/> and did not hit them.</summary>
	public void NoteNearMiss(int peerId, uint tick)
	{
		int slot = Open(peerId, tick);
		if (slot < 0)
		{
			return;
		}

		_lives[slot].NearMisses++;
		_lives[slot].Changed = true;
	}

	/// <summary>A unit fired a round with <paramref name="peerId"/> its target.</summary>
	public void NoteRound(int peerId, uint tick)
	{
		int slot = Open(peerId, tick);
		if (slot < 0)
		{
			return;
		}

		ref FireTakenLife life = ref _lives[slot];
		life.RoundsAt++;
		if (!life.FiredAt)
		{
			life.FiredAt = true;
			life.FirstRoundTick = tick;
		}

		SeeAt(ref life, tick);
		life.Changed = true;
	}

	/// <summary>
	/// A ground bot's plan holds <c>GroundFact.Suppressed</c> on this tick, and it is
	/// <paramref name="ducking"/> behind its wall or not (docs/ENGAGEMENT.md §5 E8). Counted on
	/// the player's open life only: fire before any unit saw them or fired near them is not
	/// the units'.
	/// </summary>
	public void NoteSuppressed(int peerId, bool ducking)
	{
		for (int i = 0; i < Capacity; i++)
		{
			if (_lives[i].Open && _lives[i].PeerId == peerId)
			{
				_lives[i].SuppressedTicks++;
				_lives[i].DuckingTicks += ducking ? 1 : 0;
				_lives[i].Changed = true;
				return;
			}
		}
	}

	/// <summary>Starts a tick's count of units with a line to each player.</summary>
	public void BeginLines() => Array.Clear(_lines);

	/// <summary>One unit's target this tick is <paramref name="peerId"/>, from its last scan.</summary>
	public void AddLine(int peerId, uint tick)
	{
		int slot = Open(peerId, tick);
		if (slot >= 0)
		{
			_lines[slot]++;
		}
	}

	/// <summary>Folds the tick's count into each life: the first tick seen, and the most at once.</summary>
	public void EndLines(uint tick)
	{
		for (int i = 0; i < Capacity; i++)
		{
			if (!_lives[i].Open || _lines[i] == 0)
			{
				continue;
			}

			ref FireTakenLife life = ref _lives[i];
			if (!life.Seen)
			{
				SeeAt(ref life, tick);
				life.Changed = true;
			}

			if (_lines[i] > life.MostLines)
			{
				life.MostLines = _lines[i];
				life.Changed = true;
			}
		}
	}

	/// <summary>
	/// Whether slot <paramref name="slot"/>'s life is due to be reported on
	/// <paramref name="tick"/>, and the record if so. A life whose player is no longer
	/// <paramref name="alive"/> is closed: its final record is sent if anything was ever
	/// counted for it, and the slot is free again.
	/// </summary>
	public bool TakeDue(int slot, uint tick, bool alive, out FireTakenLife record)
	{
		record = default;
		ref FireTakenLife life = ref _lives[slot];
		if (!life.Open)
		{
			return false;
		}

		if (!alive)
		{
			record = life;
			bool report = life.HasAny && (life.Changed || !life.Sent);
			life = default;
			return report;
		}

		if (!life.Changed || !life.HasAny || (life.Sent && tick - life.SentTick < SendIntervalTicks))
		{
			return false;
		}

		life.Changed = false;
		life.Sent = true;
		life.SentTick = tick;
		record = life;
		return true;
	}

	private static void SeeAt(ref FireTakenLife life, uint tick)
	{
		if (!life.Seen)
		{
			life.Seen = true;
			life.FirstSeenTick = tick;
		}
	}

	/// <summary>The slot of <paramref name="peerId"/>'s open life, opened on <paramref name="tick"/> when it has none; -1 when full.</summary>
	private int Open(int peerId, uint tick)
	{
		int free = -1;
		for (int i = 0; i < Capacity; i++)
		{
			if (_lives[i].Open)
			{
				if (_lives[i].PeerId == peerId)
				{
					return i;
				}
			}
			else if (free < 0)
			{
				free = i;
			}
		}

		if (free < 0)
		{
			Overflows++;
			return -1;
		}

		_lives[free] = new FireTakenLife { Open = true, PeerId = peerId, StartTick = tick };
		_lines[free] = 0;
		return free;
	}
}

/// <summary>
/// What one unit has fired this life, and for how long it had the trigger to pull
/// (docs/ENGAGEMENT.md §5 E0, <c>unit_fire</c>): rounds over trigger time is its rate of fire,
/// 5.88 rounds a second for today's rifleman (§2.1). With it, how long it fought — engaging —
/// and how much of that it spent crouched and in cover, the measures of §4.3 and E6.
/// Cumulative, and reported when it has changed at most every <see cref="SendIntervalTicks"/>,
/// and at death.
/// </summary>
public struct UnitFireTally
{
	/// <summary>The shortest gap between two records of one unit [ticks]: a second.</summary>
	public const int SendIntervalTicks = SimConfig.TickRate;

	public int RoundsFired;

	/// <summary>Ticks it had something to fire at, engaging, standing, with rounds: the trigger as it was before docs/ENGAGEMENT.md.</summary>
	public int TriggerTicks;

	/// <summary>Ticks it was engaging, on the field.</summary>
	public int EngagedTicks;

	/// <summary>Of <see cref="EngagedTicks"/>, those it was crouched.</summary>
	public int CrouchedTicks;

	/// <summary>Of <see cref="EngagedTicks"/>, those it stood in a cover spot that still hid it from the threat.</summary>
	public int CoverTicks;

	/// <summary>
	/// Of <see cref="EngagedTicks"/>, those it kept the cover rhythm (docs/ENGAGEMENT.md §4.3):
	/// in a spot behind a low wall under a task that keeps it, under <c>--unit-pacing on</c>.
	/// </summary>
	public int RhythmTicks;

	/// <summary>Of <see cref="RhythmTicks"/>, those it was crouched.</summary>
	public int RhythmCrouchedTicks;

	/// <summary>How many times its plan left its task while it was down in a pause by the rhythm, its last target alive.</summary>
	public int LeftDown;

	public bool Changed;
	public bool Sent;
	public uint SentTick;

	/// <summary>It was dry when last asked (<see cref="WentDry"/>).</summary>
	public bool Dry;

	public readonly float TriggerSeconds => TriggerTicks / (float)SimConfig.TickRate;

	public readonly float EngagedSeconds => EngagedTicks / (float)SimConfig.TickRate;

	public readonly float CrouchedSeconds => CrouchedTicks / (float)SimConfig.TickRate;

	public readonly float CoverSeconds => CoverTicks / (float)SimConfig.TickRate;

	public readonly float RhythmSeconds => RhythmTicks / (float)SimConfig.TickRate;

	public readonly float RhythmCrouchedSeconds => RhythmCrouchedTicks / (float)SimConfig.TickRate;

	/// <summary>It has kept the rhythm, or left its task down: a <c>cover_rhythm</c> record is due with its <c>unit_fire</c>.</summary>
	public readonly bool KeptRhythm => RhythmTicks > 0 || LeftDown > 0;

	public void Fired()
	{
		RoundsFired++;
		Changed = true;
	}

	public void Trigger()
	{
		TriggerTicks++;
		Changed = true;
	}

	/// <summary>A tick it was engaging: crouched or not, in cover or not, keeping the cover rhythm or not.</summary>
	public void Engaged(bool crouched, bool inCover, bool rhythm = false)
	{
		EngagedTicks++;
		CrouchedTicks += crouched ? 1 : 0;
		CoverTicks += inCover ? 1 : 0;
		RhythmTicks += rhythm ? 1 : 0;
		RhythmCrouchedTicks += rhythm && crouched ? 1 : 0;
		Changed = true;
	}

	/// <summary>Its plan left its task while it was down in a pause by the cover rhythm.</summary>
	public void LeftWhileDown()
	{
		LeftDown++;
		Changed = true;
	}

	/// <summary>
	/// Whether it ran dry since it was last asked (docs/ENGAGEMENT.md §4.4): dry now and not
	/// then. Filled up, it can run dry again.
	/// </summary>
	public bool WentDry(bool dry)
	{
		bool went = dry && !Dry;
		Dry = dry;
		return went;
	}

	/// <summary>Whether a record is due on <paramref name="tick"/> while the unit lives; marks it sent if so.</summary>
	public bool TakeDue(uint tick)
	{
		if (!Changed || (Sent && tick - SentTick < SendIntervalTicks))
		{
			return false;
		}

		Changed = false;
		Sent = true;
		SentTick = tick;
		return true;
	}
}

/// <summary>
/// Grenade volleys (docs/ENGAGEMENT.md §5 E0): two or more unit grenades coming to rest
/// within <see cref="RadiusMeters"/> of one ground player within <see cref="WindowTicks"/>.
/// The engine finds the players near where a grenade lay; this keeps, per player, when the
/// last few did. Fixed-size.
/// </summary>
public sealed class GrenadeVolleys
{
	/// <summary>How near a player a grenade has to come to rest to count [m].</summary>
	public const float RadiusMeters = 6f;

	/// <summary>How close together in time two grenades have to land to be one volley [ticks]: 2 s.</summary>
	public const int WindowTicks = 2 * SimConfig.TickRate;

	public const int Players = 64;

	/// <summary>Landings remembered per player: more than a window can hold from one squad.</summary>
	public const int Depth = 8;

	private readonly int[] _peers = new int[Players];
	private readonly uint[] _ticks = new uint[Players * Depth];
	private readonly int[] _counts = new int[Players];
	private readonly int[] _heads = new int[Players];

	public void Clear()
	{
		Array.Clear(_peers);
		Array.Clear(_ticks);
		Array.Clear(_counts);
		Array.Clear(_heads);
	}

	/// <summary>
	/// A unit grenade came to rest within <see cref="RadiusMeters"/> of
	/// <paramref name="peerId"/> on <paramref name="tick"/>: how many have, this one
	/// included, in the <see cref="WindowTicks"/> up to it. Two or more is a volley.
	/// </summary>
	public int Land(int peerId, uint tick)
	{
		int row = Row(peerId);
		if (row < 0)
		{
			return 1;
		}

		int count = 1;
		int held = Math.Min(_counts[row], Depth);
		for (int i = 0; i < held; i++)
		{
			uint landed = _ticks[(row * Depth) + i];
			if (tick >= landed && tick - landed <= WindowTicks)
			{
				count++;
			}
		}

		_ticks[(row * Depth) + _heads[row]] = tick;
		_heads[row] = (_heads[row] + 1) % Depth;
		_counts[row]++;
		return count;
	}

	private int Row(int peerId)
	{
		int free = -1;
		for (int i = 0; i < Players; i++)
		{
			if (_peers[i] == peerId)
			{
				return i;
			}

			if (_peers[i] == 0 && free < 0)
			{
				free = i;
			}
		}

		if (free >= 0)
		{
			_peers[free] = peerId;
		}

		return free;
	}
}

/// <summary>
/// How a squad stands while it fights (docs/ENGAGEMENT.md §5 E0): the largest group of its
/// members within <see cref="GroupMeters"/> of each other, and the mean distance from each
/// member that is engaging to its nearest squad-mate. Distances are flat (x, z), as
/// spacing on the map is. Pure.
/// </summary>
public static class SquadSpacing
{
	/// <summary>Two members this near are in one group [m].</summary>
	public const float GroupMeters = 5f;

	/// <summary>
	/// The size of the largest group among <paramref name="at"/> by single linkage: two
	/// members are in one group when a chain of members, each within
	/// <paramref name="meters"/> of the next, joins them — so a line of units 4 m apart is
	/// one group. <paramref name="scratch"/> holds at least as many entries as
	/// <paramref name="at"/>. 0 for nobody.
	/// </summary>
	public static int LargestGroup(ReadOnlySpan<Vector3> at, float meters, Span<int> scratch)
	{
		int n = at.Length;
		if (n == 0)
		{
			return 0;
		}

		Span<int> parent = scratch[..n];
		for (int i = 0; i < n; i++)
		{
			parent[i] = i;
		}

		float limit = meters * meters;
		for (int i = 0; i < n; i++)
		{
			for (int j = i + 1; j < n; j++)
			{
				if (FlatSquared(at[i], at[j]) <= limit)
				{
					int a = Root(parent, i);
					int b = Root(parent, j);
					if (a != b)
					{
						parent[Math.Max(a, b)] = Math.Min(a, b);
					}
				}
			}
		}

		// Every member pointed straight at its root, then each root's members counted.
		for (int i = 0; i < n; i++)
		{
			parent[i] = Root(parent, i);
		}

		int largest = 0;
		for (int i = 0; i < n; i++)
		{
			if (parent[i] != i)
			{
				continue;
			}

			int size = 0;
			for (int j = 0; j < n; j++)
			{
				size += parent[j] == i ? 1 : 0;
			}

			largest = Math.Max(largest, size);
		}

		return largest;
	}

	/// <summary>
	/// The mean, over the members that are <paramref name="engaged"/>, of the flat distance
	/// to their nearest other member; -1 when no member is engaging or nobody has a
	/// squad-mate.
	/// </summary>
	public static float MeanNearest(ReadOnlySpan<Vector3> at, ReadOnlySpan<bool> engaged)
	{
		if (at.Length < 2)
		{
			return -1f;
		}

		float sum = 0f;
		int counted = 0;
		for (int i = 0; i < at.Length; i++)
		{
			if (!engaged[i])
			{
				continue;
			}

			float nearest = float.MaxValue;
			for (int j = 0; j < at.Length; j++)
			{
				if (j != i)
				{
					nearest = MathF.Min(nearest, FlatSquared(at[i], at[j]));
				}
			}

			sum += MathF.Sqrt(nearest);
			counted++;
		}

		return counted > 0 ? sum / counted : -1f;
	}

	private static int Root(Span<int> parent, int i)
	{
		while (parent[i] != i)
		{
			parent[i] = parent[parent[i]];
			i = parent[i];
		}

		return i;
	}

	private static float FlatSquared(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return (x * x) + (z * z);
	}
}

/// <summary>
/// When each board squad's spacing is sampled (docs/ENGAGEMENT.md §5 E0): on the first tick
/// any of its members is engaging — its first contact — and then every
/// <see cref="SampleIntervalTicks"/> while any is. A squad is its slot and the tick it
/// formed, so a slot the board recycles is a new squad. Fixed-size.
/// </summary>
public sealed class SquadContactBook
{
	/// <summary>Between two samples of one squad in contact [ticks]: a second.</summary>
	public const int SampleIntervalTicks = SimConfig.TickRate;

	private readonly uint[] _formed;
	private readonly bool[] _known;
	private readonly bool[] _contacted;
	private readonly uint[] _next;

	public SquadContactBook(int squads)
	{
		_formed = new uint[squads];
		_known = new bool[squads];
		_contacted = new bool[squads];
		_next = new uint[squads];
	}

	public void Clear()
	{
		Array.Clear(_formed);
		Array.Clear(_known);
		Array.Clear(_contacted);
		Array.Clear(_next);
	}

	/// <summary>
	/// Whether squad <paramref name="squad"/>, formed on <paramref name="formedTick"/>, is
	/// sampled on <paramref name="tick"/>, given whether any member is
	/// <paramref name="engaging"/>; <paramref name="first"/> is true on its first contact.
	/// </summary>
	public bool Due(int squad, uint formedTick, bool engaging, uint tick, out bool first)
	{
		first = false;
		if (squad < 0 || squad >= _formed.Length)
		{
			return false;
		}

		if (!_known[squad] || _formed[squad] != formedTick)
		{
			_known[squad] = true;
			_formed[squad] = formedTick;
			_contacted[squad] = false;
			_next[squad] = 0;
		}

		if (!engaging)
		{
			return false;
		}

		if (!_contacted[squad])
		{
			_contacted[squad] = true;
			_next[squad] = tick + SampleIntervalTicks;
			first = true;
			return true;
		}

		if (tick < _next[squad])
		{
			return false;
		}

		_next[squad] = tick + SampleIntervalTicks;
		return true;
	}
}
