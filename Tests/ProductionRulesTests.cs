using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Standing production's rule table (<see cref="ProductionRules"/>, docs/SQUADS.md §4, SQ1):
/// when a rule is due, what it waits for, and in what order rules queue. The side is real
/// queues and a real ledger; only the scene is missing.
/// </summary>
[Collection(AllocationCollection.Name)]
public class ProductionRulesTests
{
	private const int Setter = 1;

	private const byte Rifleman = 0;
	private const byte Tank = 2;
	private const byte Sniper = 5;

	private const int RiflemanCost = 50;
	private const int RiflemanBuild = 4 * SimConfig.TickRate;
	private const int TankCost = 400;
	private const int TankBuild = 22 * SimConfig.TickRate;

	private static readonly ProductionSite Door = ProductionSite.Barracks(0);
	private static readonly ProductionSite OtherDoor = ProductionSite.Barracks(1);
	private static readonly ProductionSite Tower = ProductionSite.Structure(3);

	/// <summary>A side: a queue per site, one ledger, and a field the finished units stand on.</summary>
	private sealed class Side : IProductionSites
	{
		private readonly BuildQueue[] _barracks = { new(), new(), new(), new() };
		private readonly BuildQueue[] _structures = new BuildQueue[SimConfig.MaxStructures];

		public readonly ResourceLedger Ledger = new();

		/// <summary>Every unit finished, in order: its kind and its tag.</summary>
		public readonly List<(uint tick, byte kind, byte tag)> Built = new();

		/// <summary>Every request the rules made, in order.</summary>
		public readonly List<(uint tick, ProductionSite site, byte kind, int setter, byte tag)> Requests = new();

		public int OnField;

		public bool Refuse;

		/// <summary>When true, every request allocates: the control for the allocation measurement.</summary>
		public bool Allocates;

		public bool Record = true;

		public uint Now;

		public Side(int balance)
		{
			Ledger.Reset(balance);
			for (int i = 0; i < _structures.Length; i++)
			{
				_structures[i] = new BuildQueue();
			}
		}

		public int Balance => Ledger.Balance;

		public bool FieldFull => OnField >= SimConfig.MaxUnits;

		public BuildQueue Queue(ProductionSite site) =>
			site.Kind == ProductionSiteKind.Barracks ? _barracks[site.Index] : _structures[site.Index];

		public bool QueueFull(ProductionSite site) => Queue(site).IsFull;

		public int CountOfTag(ProductionSite site, byte tag) => Queue(site).CountOfTag(tag);

		public bool TryQueue(ProductionSite site, byte kind, int setter, byte tag)
		{
			if (Record)
			{
				Requests.Add((Now, site, kind, setter, tag));
			}

			if (Allocates)
			{
				GC.KeepAlive(new int[4]);
			}

			return !Refuse && Queue(site).TryEnqueue(kind, CostOf(kind), BuildOf(kind), Ledger, tag);
		}

		public void Retag(ProductionSite site, byte from, byte to) => Queue(site).Retag(from, to);

		/// <summary>The server's half of a tick: rules first, then every queue builds (§3).</summary>
		public int Tick(ProductionRules rules, uint tick)
		{
			Now = tick;
			int queued = rules.Tick(tick, this);
			Build(_barracks, tick);
			Build(_structures, tick);
			return queued;
		}

		private void Build(BuildQueue[] queues, uint tick)
		{
			foreach (BuildQueue queue in queues)
			{
				if (queue.Tick(tick, out byte kind, out byte tag))
				{
					OnField++;
					if (Record)
					{
						Built.Add((tick, kind, tag));
					}
				}
			}
		}
	}

	private static int CostOf(byte kind) => kind == Tank ? TankCost : RiflemanCost;

	private static int BuildOf(byte kind) => kind == Tank ? TankBuild : RiflemanBuild;

	private static int Set(ProductionRules rules, ProductionSite site, byte kind, int seconds, uint tick = 0,
		byte squad = 0) => rules.Set(site, kind, seconds, squad, CostOf(kind), BuildOf(kind), Setter, tick);

	private static uint Seconds(double s) => (uint)Math.Round(s * SimConfig.TickRate);

	// ---- when a rule is due -------------------------------------------------------------

	[Fact]
	public void ANewRule_IsDueAtOnce_ThenAtItsInterval_AndNotBefore()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		int r = Set(rules, Door, Rifleman, 10, tick: 100);

		for (uint t = 100; t < 100 + Seconds(10) * 3; t++)
		{
			side.Tick(rules, t);
		}

		Assert.Equal(new uint[] { 100, 100 + Seconds(10), 100 + Seconds(10) * 2 },
			side.Requests.ConvertAll(q => q.tick).ToArray());
		Assert.Equal(100 + Seconds(10) * 3, rules.At(r).NextTick);
		Assert.Equal(ProductionStatus.Queued, rules.At(r).Status);
	}

	[Fact]
	public void ARiflemanEveryTenSeconds_IsTwelveInTwoMinutes_WithPointsToSpare()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		Set(rules, Door, Rifleman, 10);

		for (uint t = 0; t < Seconds(120); t++)
		{
			side.Tick(rules, t);
		}

		Assert.Equal(12, side.Built.Count);
		Assert.All(side.Built, b => Assert.Equal(ProductionRules.TagOf(0), b.tag));
		Assert.Equal(12, rules.QueuedCount);
		Assert.Equal(10_000 - (12 * RiflemanCost), side.Ledger.Balance);
	}

	[Fact]
	public void OneEntryPerRule_ARuleNeverStacksBehindABusyQueue()
	{
		// A tank queued by hand holds the head for 22 s; the rule's rifleman waits behind it,
		// and the rule, due again every 4 s, queues no second one until the first is out.
		var rules = new ProductionRules();
		var side = new Side(10_000);
		Assert.True(side.Queue(Door).TryEnqueue(Tank, TankCost, TankBuild, side.Ledger));
		int r = Set(rules, Door, Rifleman, 4);
		byte tag = ProductionRules.TagOf(r);

		bool sawWaiting = false;
		for (uint t = 0; t < Seconds(30); t++)
		{
			side.Tick(rules, t);
			Assert.InRange(side.Queue(Door).CountOfTag(tag), 0, 1);
			sawWaiting |= rules.At(r).Status == ProductionStatus.WaitingEntry;
		}

		Assert.True(sawWaiting);

		// The tank at 22 s, then the rule's first rifleman, started on the next tick; the rule's
		// second was queued on the tick after the first was out, not stacked behind it at 4 s.
		Assert.Equal((Seconds(22), Tank, (byte)0), side.Built[0]);
		Assert.Equal(Seconds(22) + 1 + RiflemanBuild, side.Built[1].tick);
		Assert.Equal(tag, side.Built[1].tag);
		Assert.Equal(side.Built[1].tick + 1, side.Requests[1].tick);
	}

	// ---- points --------------------------------------------------------------------------

	[Fact]
	public void WaitingForPoints_DelaysAUnit_AndTheNextIntervalCountsFromTheQueueing()
	{
		var rules = new ProductionRules();
		var side = new Side(0);
		int r = Set(rules, Door, Rifleman, 10);

		for (uint t = 0; t < 100; t++)
		{
			side.Tick(rules, t);
		}

		Assert.Empty(side.Requests);
		Assert.Equal(ProductionStatus.WaitingPoints, rules.At(r).Status);

		side.Ledger.Add(RiflemanCost);
		side.Tick(rules, 100);

		Assert.Single(side.Requests);
		Assert.Equal(100u, side.Requests[0].tick);
		Assert.Equal(100 + Seconds(10), rules.At(r).NextTick);
	}

	[Fact]
	public void ShortOfPoints_NoUnitIsSkipped()
	{
		// Baseline income only (10 every 5 s) from nothing, a rifleman every 10 s: one unit
		// each time 50 points are there, never two at once to catch up.
		var rules = new ProductionRules();
		var side = new Side(0);
		Set(rules, Door, Rifleman, 10);

		for (uint t = 0; t < Seconds(120); t++)
		{
			if (t > 0 && t % Seconds(5) == 0)
			{
				side.Ledger.Add(10);
			}

			side.Tick(rules, t);
		}

		Assert.Equal(4, side.Requests.Count);
		for (int i = 1; i < side.Requests.Count; i++)
		{
			Assert.True(side.Requests[i].tick - side.Requests[i - 1].tick >= Seconds(10));
		}
	}

	[Fact]
	public void TheReserve_IsLeftOnTheLedger()
	{
		var rules = new ProductionRules();
		var side = new Side(100);
		rules.SetReserve(80);
		int r = Set(rules, Door, Rifleman, 10);

		side.Tick(rules, 0);
		Assert.Empty(side.Requests);
		Assert.Equal(ProductionStatus.WaitingPoints, rules.At(r).Status);

		side.Ledger.Add(29);
		side.Tick(rules, 1);
		Assert.Empty(side.Requests);

		side.Ledger.Add(1);
		side.Tick(rules, 2);
		Assert.Single(side.Requests);
		Assert.Equal(80, side.Ledger.Balance);
	}

	[Fact]
	public void TheReserve_IsNeverNegative()
	{
		var rules = new ProductionRules();
		rules.SetReserve(-50);
		Assert.Equal(0, rules.Reserve);
	}

	[Fact]
	public void TheOldestDueRule_GoesFirst_AndATieGoesToTheLowerIndex()
	{
		var rules = new ProductionRules();
		var side = new Side(RiflemanCost);
		int late = Set(rules, Door, Rifleman, 10, tick: 50);
		int early = Set(rules, OtherDoor, Rifleman, 10, tick: 20);

		side.Tick(rules, 60);

		Assert.Single(side.Requests);
		Assert.Equal(OtherDoor, side.Requests[0].site);
		Assert.Equal(ProductionStatus.Queued, rules.At(early).Status);
		Assert.Equal(ProductionStatus.WaitingPoints, rules.At(late).Status);

		var tie = new ProductionRules();
		var tied = new Side(RiflemanCost);
		Set(tie, OtherDoor, Rifleman, 10, tick: 20);
		Set(tie, Door, Rifleman, 10, tick: 20);
		tied.Tick(tie, 20);
		Assert.Equal(OtherDoor, Assert.Single(tied.Requests).site);
	}

	[Fact]
	public void ARuleShortOfPoints_HoldsBackTheRulesDueAfterIt()
	{
		// The tank is due first and saves up; the cheaper rifleman, due after it, does not
		// spend what the tank is saving (SQ-D3).
		var rules = new ProductionRules();
		var side = new Side(100);
		int tank = Set(rules, Door, Tank, 30, tick: 0);
		int rifleman = Set(rules, OtherDoor, Rifleman, 10, tick: 1);

		for (uint t = 1; t < 10; t++)
		{
			side.Tick(rules, t);
		}

		Assert.Empty(side.Requests);
		Assert.Equal(ProductionStatus.WaitingPoints, rules.At(tank).Status);
		Assert.Equal(ProductionStatus.HeldBack, rules.At(rifleman).Status);

		side.Ledger.Add(TankCost + RiflemanCost - 100);
		side.Tick(rules, 10);

		Assert.Equal(new[] { Tank, Rifleman }, side.Requests.ConvertAll(q => q.kind).ToArray());
		Assert.Equal(0, side.Ledger.Balance);
	}

	[Fact]
	public void ARuleWaitingForRoom_DoesNotHoldBackTheRest()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		int full = Set(rules, Door, Rifleman, 10, tick: 0);
		int open = Set(rules, OtherDoor, Rifleman, 10, tick: 1);
		while (!side.Queue(Door).IsFull)
		{
			side.Queue(Door).TryEnqueue(Tank, TankCost, TankBuild, side.Ledger);
		}

		side.Tick(rules, 1);

		Assert.Equal(ProductionStatus.WaitingQueue, rules.At(full).Status);
		Assert.Equal(ProductionStatus.Queued, rules.At(open).Status);
		Assert.Equal(OtherDoor, Assert.Single(side.Requests).site);
	}

	[Fact]
	public void AFullField_IsWaitedFor()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000) { OnField = SimConfig.MaxUnits };
		int r = Set(rules, Door, Rifleman, 10);

		side.Tick(rules, 0);
		Assert.Empty(side.Requests);
		Assert.Equal(ProductionStatus.WaitingField, rules.At(r).Status);
		Assert.Equal(1, rules.WaitingCount);

		side.OnField--;
		side.Tick(rules, 1);
		Assert.Single(side.Requests);
		Assert.Equal(0, rules.WaitingCount);
	}

	// ---- pause --------------------------------------------------------------------------

	[Fact]
	public void Pause_StopsEveryRule_AndKeepsTheirSettings()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		int r = Set(rules, Door, Rifleman, 10, squad: 3);
		rules.SetPaused(true);

		for (uint t = 0; t < Seconds(30); t++)
		{
			side.Tick(rules, t);
		}

		Assert.Empty(side.Requests);
		Assert.Equal(ProductionStatus.Paused, rules.At(r).Status);
		Assert.Equal(Seconds(10), (uint)rules.At(r).IntervalTicks);
		Assert.Equal(3, rules.At(r).Squad);

		// One unit when the pause ends, not the three it missed.
		rules.SetPaused(false);
		Assert.Equal(ProductionStatus.Pending, rules.At(r).Status);
		side.Tick(rules, Seconds(30));
		side.Tick(rules, Seconds(30) + 1);
		Assert.Single(side.Requests);
	}

	[Fact]
	public void ARuleSetWhilePaused_IsPaused()
	{
		var rules = new ProductionRules();
		rules.SetPaused(true);
		Assert.Equal(ProductionStatus.Paused, rules.At(Set(rules, Door, Rifleman, 10)).Status);
	}

	// ---- the interval -------------------------------------------------------------------

	[Theory]
	[InlineData(0, RiflemanBuild, 4)]
	[InlineData(1, RiflemanBuild, 4)]
	[InlineData(4, RiflemanBuild, 4)]
	[InlineData(10, RiflemanBuild, 10)]
	[InlineData(600, RiflemanBuild, 600)]
	[InlineData(601, RiflemanBuild, 600)]
	[InlineData(-5, RiflemanBuild, 4)]
	[InlineData(5, TankBuild, 22)]
	[InlineData(5, (4 * SimConfig.TickRate) + 1, 5)]
	[InlineData(5, 0, 5)]
	[InlineData(0, 0, 1)]
	public void TheIntervalIsWholeSeconds_FromTheBuildTimeRoundedUp_To600(int seconds, int buildTicks, int expected)
	{
		Assert.Equal(expected, ProductionRules.ClampIntervalSeconds(seconds, buildTicks));
	}

	[Fact]
	public void TheDefaultInterval_IsTwentySeconds_OrTheBuildTime()
	{
		Assert.Equal(20, ProductionRules.DefaultSeconds(RiflemanBuild));
		Assert.Equal(22, ProductionRules.DefaultSeconds(TankBuild));
	}

	[Fact]
	public void ARuleSetBelowItsBuildTime_IsSetToIt()
	{
		var rules = new ProductionRules();
		int r = Set(rules, Door, Tank, 5);
		Assert.Equal(22, rules.At(r).IntervalSeconds);
	}

	// ---- the table ------------------------------------------------------------------------

	[Fact]
	public void OneRulePerSiteAndKind_SettingItAgainChangesIt_AndKeepsItsPlace()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		int r = Set(rules, Door, Rifleman, 20);
		side.Tick(rules, 0);
		Assert.Equal(Seconds(20), rules.At(r).NextTick);

		Assert.Equal(r, rules.Set(Door, Rifleman, 10, 2, RiflemanCost, RiflemanBuild, setter: 2, tick: 30));

		Assert.Equal(1, rules.Count);
		Assert.Equal(Seconds(10), rules.At(r).NextTick);
		Assert.Equal(2, rules.At(r).Squad);
		Assert.Equal(2, rules.At(r).Setter);

		// Another kind at the same site, or the same kind elsewhere, is another rule.
		Assert.NotEqual(r, Set(rules, Door, Tank, 30));
		Assert.NotEqual(r, Set(rules, Tower, Rifleman, 30));
		Assert.Equal(3, rules.Count);
	}

	[Fact]
	public void TheTableHoldsThirtyTwo_AndRefusesTheThirtyThird()
	{
		var rules = new ProductionRules();
		for (int i = 0; i < ProductionRules.Capacity; i++)
		{
			Assert.Equal(i, Set(rules, ProductionSite.Structure(i), Sniper, 30));
		}

		Assert.Equal(-1, Set(rules, Door, Rifleman, 30));
		Assert.Equal(ProductionRules.Capacity, rules.Count);
	}

	[Fact]
	public void ASquadPastEight_IsRefused()
	{
		var rules = new ProductionRules();
		Assert.Equal(-1, Set(rules, Door, Rifleman, 10, squad: 9));
		Assert.NotEqual(-1, Set(rules, Door, Rifleman, 10, squad: 8));
	}

	[Fact]
	public void ARemovedSitesRules_Go_AndOnlyThose()
	{
		var rules = new ProductionRules();
		Set(rules, Tower, Sniper, 30);
		Set(rules, Tower, Rifleman, 30);
		int kept = Set(rules, Door, Rifleman, 30);

		Assert.Equal(2, rules.RemoveSite(Tower));

		Assert.Equal(1, rules.Count);
		Assert.Equal(-1, rules.Find(Tower, Sniper));
		Assert.Equal(kept, rules.Find(Door, Rifleman));
	}

	[Fact]
	public void ARemovedRulesEntry_IsRetaggedZero_AndFinishesAsQueuedByHand()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		int r = Set(rules, Door, Rifleman, 10);
		byte tag = ProductionRules.TagOf(r);
		side.Tick(rules, 0);
		Assert.Equal(1, side.Queue(Door).CountOfTag(tag));

		Assert.True(rules.Remove(r, side));

		Assert.Equal(0, side.Queue(Door).CountOfTag(tag));
		Assert.Equal(1, side.Queue(Door).CountOfTag(0));
		Assert.False(rules.Remove(r, side));

		for (uint t = 1; t <= RiflemanBuild; t++)
		{
			side.Tick(rules, t);
		}

		Assert.Equal((byte)0, Assert.Single(side.Built).tag);
	}

	[Fact]
	public void ANewRound_ClearsTheTable()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		Set(rules, Door, Rifleman, 10);
		rules.SetPaused(true);
		rules.SetReserve(300);
		rules.SetPaused(false);
		side.Tick(rules, 0);

		rules.Clear();

		Assert.Equal(0, rules.Count);
		Assert.False(rules.Paused);
		Assert.Equal(0, rules.Reserve);
		Assert.Equal(0, rules.QueuedCount);
		Assert.Equal(-1, rules.Find(Door, Rifleman));
	}

	[Fact]
	public void ARefusedRequest_IsCounted_AndAskedAgainAnIntervalLater()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000) { Refuse = true };
		int r = Set(rules, Door, Rifleman, 10);

		side.Tick(rules, 0);
		side.Tick(rules, 1);

		Assert.Single(side.Requests);
		Assert.Equal(ProductionStatus.Refused, rules.At(r).Status);
		Assert.Equal(1, rules.Refusals);
		Assert.Equal(Seconds(10), rules.At(r).NextTick);
	}

	[Fact]
	public void TheRequestIsMadeAsTheSetter_WithTheRulesTag()
	{
		var rules = new ProductionRules();
		var side = new Side(10_000);
		Set(rules, Door, Rifleman, 10);
		int r = rules.Set(Tower, Sniper, 30, 0, RiflemanCost, RiflemanBuild, setter: 7, tick: 0);

		side.Tick(rules, 0);

		var request = side.Requests.Find(q => q.site == Tower);
		Assert.Equal(7, request.setter);
		Assert.Equal(Sniper, request.kind);
		Assert.Equal(ProductionRules.TagOf(r), request.tag);
		Assert.Equal(r, ProductionRules.RuleOf(request.tag));
		Assert.Equal(-1, ProductionRules.RuleOf(0));
		Assert.Equal(-1, ProductionRules.RuleOf(ProductionRules.Capacity + 1));
	}

	[Fact]
	public void EveryChange_BumpsTheVersion_AndAWaitThatGoesOnDoesNot()
	{
		var rules = new ProductionRules();
		var side = new Side(0);
		uint v = rules.Version;
		Set(rules, Door, Rifleman, 10);
		Assert.NotEqual(v, v = rules.Version);
		side.Tick(rules, 0);
		Assert.NotEqual(v, v = rules.Version);
		side.Tick(rules, 1);
		Assert.Equal(v, rules.Version);
		rules.SetReserve(10);
		Assert.NotEqual(v, v = rules.Version);
		rules.SetReserve(10);
		Assert.Equal(v, rules.Version);
		rules.SetPaused(true);
		Assert.NotEqual(v, rules.Version);
	}

	// ---- determinism and allocation ----------------------------------------------------

	/// <summary>
	/// The 32 rules the table holds: six kinds at each of four barracks and eight structures,
	/// on intervals from 4 to 31 s, a reserve, income now and then, and a site lost and set
	/// again; <paramref name="ticks"/> of it.
	/// </summary>
	private static (ProductionRules rules, Side side) Run(int ticks, Side side = null)
	{
		var rules = new ProductionRules();
		side ??= new Side(2_000);
		rules.SetReserve(100);
		for (int b = 0; b < 4; b++)
		{
			for (byte k = 0; k < 6; k++)
			{
				rules.Set(ProductionSite.Barracks(b), k, 4 + (b * 6) + k, (byte)(k % 9), CostOf(k), BuildOf(k), Setter, 0);
			}
		}

		for (int s = 0; s < 8; s++)
		{
			rules.Set(ProductionSite.Structure(s), Sniper, 10 + s, 0, 75, 8 * SimConfig.TickRate, Setter, 0);
		}

		Assert.Equal(ProductionRules.Capacity, rules.Count);
		Tick(rules, side, 0, ticks);
		return (rules, side);
	}

	private static void Tick(ProductionRules rules, Side side, int from, int ticks)
	{
		for (int t = from; t < from + ticks; t++)
		{
			uint tick = (uint)t;
			if (tick % Seconds(5) == 0)
			{
				side.Ledger.Add(120);
			}

			if (tick % Seconds(30) == 0)
			{
				// Units die too: the field does not only fill.
				side.OnField = Math.Max(side.OnField - 10, 0);
			}

			if (tick % Seconds(97) == 0)
			{
				rules.RemoveSite(ProductionSite.Structure(3));
				rules.Set(ProductionSite.Structure(3), Sniper, 13, 0, 75, 8 * SimConfig.TickRate, Setter, tick);
			}

			side.Tick(rules, tick);
		}
	}

	[Fact]
	public void TwoRuns_AreEqual()
	{
		(ProductionRules a, Side sideA) = Run((int)Seconds(600));
		(ProductionRules b, Side sideB) = Run((int)Seconds(600));

		Assert.True(sideA.Requests.Count > 100);
		Assert.Equal(sideA.Requests, sideB.Requests);
		Assert.Equal(sideA.Built, sideB.Built);
		Assert.Equal(a.QueuedCount, b.QueuedCount);
		Assert.Equal(sideA.Ledger.Balance, sideB.Ledger.Balance);
		for (int r = 0; r < ProductionRules.Capacity; r++)
		{
			Assert.Equal(a.At(r), b.At(r));
		}
	}

	[Fact]
	public void ThirtyTwoRules_Over36000Ticks_AllocateNothing()
	{
		var side = new Side(2_000) { Record = false };
		(ProductionRules rules, _) = Run((int)Seconds(10), side);

		long before = GC.GetAllocatedBytesForCurrentThread();
		Tick(rules, side, (int)Seconds(10), 36_000);
		long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.True(rules.QueuedCount > 100);
		Assert.Equal(0, bytes);

		// The measurement can fail: the same run, with a side whose request allocates.
		side.Allocates = true;
		before = GC.GetAllocatedBytesForCurrentThread();
		Tick(rules, side, (int)Seconds(10) + 36_000, 3_600);
		Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0);
	}
}
