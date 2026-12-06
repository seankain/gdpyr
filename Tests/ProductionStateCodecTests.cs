using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Standing production on the wire and at the server's door (docs/SQUADS.md §4.3, §8, SQ2):
/// <see cref="ProductionStateCodec"/>, which every strategist's card draws from;
/// <see cref="ProductionRequest"/>, which says what a request is and whether a refusal counts;
/// and <see cref="ProductionRules.HandOver"/>, which keeps a rule acting as a strategist.
/// </summary>
public class ProductionStateCodecTests
{
	private const int Alice = 7;
	private const int Bob = 1_234_567;

	private const byte Rifleman = 0;
	private const byte Tank = 2;
	private const byte Sniper = 5;

	private static readonly ProductionSite Door = ProductionSite.Barracks(0);
	private static readonly ProductionSite Tower = ProductionSite.Structure(17);

	/// <summary>One queue per site and a ledger: enough for a rule to queue, wait and be retagged.</summary>
	private sealed class Side : IProductionSites
	{
		public readonly BuildQueue Barracks = new();
		public readonly BuildQueue Structure = new();
		public readonly ResourceLedger Ledger = new();

		/// <summary>Who each request the rules made was made as.</summary>
		public readonly System.Collections.Generic.List<int> Setters = new();

		public Side(int balance) => Ledger.Reset(balance);

		public int Balance => Ledger.Balance;

		public bool FieldFull => false;

		public bool QueueFull(ProductionSite site) => QueueOf(site).IsFull;

		public int CountOfTag(ProductionSite site, byte tag) => QueueOf(site).CountOfTag(tag);

		public bool TryQueue(ProductionSite site, byte kind, int setter, byte tag)
		{
			Setters.Add(setter);
			return QueueOf(site).TryEnqueue(kind, kind == Tank ? 400 : 50, 4 * SimConfig.TickRate, Ledger, tag);
		}

		public void Retag(ProductionSite site, byte from, byte to) => QueueOf(site).Retag(from, to);

		private BuildQueue QueueOf(ProductionSite site) =>
			site.Kind == ProductionSiteKind.Barracks ? Barracks : Structure;
	}

	/// <summary>Three rules from two setters, one sent to a squad, ticked once so that their statuses differ.</summary>
	private static ProductionRules ThreeRules(Side side)
	{
		var rules = new ProductionRules();
		rules.Set(Door, Rifleman, 10, squad: 2, cost: 50, buildTicks: 4 * SimConfig.TickRate, Alice, tick: 100);
		rules.Set(Door, Tank, 30, squad: 0, cost: 400, buildTicks: 22 * SimConfig.TickRate, Bob, tick: 100);
		rules.Set(Tower, Sniper, 600, squad: 8, cost: 100, buildTicks: 6 * SimConfig.TickRate, Alice, tick: 100);
		rules.SetReserve(25);
		rules.Tick(100, side);
		return rules;
	}

	private static ProductionRuleView[] Decode(byte[] payload, out bool paused, out int reserve)
	{
		var views = new ProductionRuleView[ProductionStateCodec.MaxRules];
		Assert.True(ProductionStateCodec.TryDecode(payload, views, out paused, out reserve, out int count));
		return views.AsSpan(0, count).ToArray();
	}

	// ---- the codec ----------------------------------------------------------------

	[Fact]
	public void RoundTrip_KeepsEveryFieldTheCardDraws()
	{
		var side = new Side(80);
		ProductionRules rules = ThreeRules(side);

		ProductionRuleView[] views = Decode(ProductionStateCodec.Encode(rules), out bool paused, out int reserve);

		Assert.False(paused);
		Assert.Equal(25, reserve);
		Assert.Equal(3, views.Length);
		for (int i = 0; i < views.Length; i++)
		{
			ProductionRule rule = rules.At(views[i].Index);
			Assert.True(rule.Active);
			Assert.Equal(rule.Site, views[i].Site);
			Assert.Equal(rule.Kind, views[i].Kind);
			Assert.Equal(rule.IntervalSeconds, views[i].IntervalSeconds);
			Assert.Equal(rule.Squad, views[i].Squad);
			Assert.Equal(rule.Status, views[i].Status);
			Assert.Equal(rule.NextTick, views[i].NextTick);
			Assert.Equal(rule.Setter, views[i].Setter);
		}

		// The tick decided differently for each, and the message says so: the rifleman
		// queued, the tank waits for points, and the sniper is held back behind it.
		Assert.Equal(ProductionStatus.Queued, views[0].Status);
		Assert.Equal(ProductionStatus.WaitingPoints, views[1].Status);
		Assert.Equal(ProductionStatus.HeldBack, views[2].Status);
		Assert.Equal(ProductionSiteKind.Structure, views[2].Site.Kind);
		Assert.Equal(17, views[2].Site.Index);
		Assert.Equal(100u + (10 * SimConfig.TickRate), views[0].NextTick);
	}

	[Fact]
	public void RoundTrip_PausedAndEmpty()
	{
		var rules = new ProductionRules();
		rules.SetPaused(true);

		byte[] payload = ProductionStateCodec.Encode(rules);

		Assert.Equal(ProductionStateCodec.PayloadBytes(0, 0), payload.Length);
		Assert.Empty(Decode(payload, out bool paused, out int reserve));
		Assert.True(paused);
		Assert.Equal(0, reserve);
	}

	[Fact]
	public void Size_IsFourBytesAndTenARule_AndATableOfSetters()
	{
		var side = new Side(80);
		ProductionRules rules = ThreeRules(side);

		Assert.Equal(4 + 1 + (2 * 4) + (3 * 10), ProductionStateCodec.Encode(rules).Length);

		// A full table from the two strategists of a round.
		var full = new ProductionRules();
		for (int b = 0; b < 4; b++)
		{
			for (byte kind = 0; kind < 8; kind++)
			{
				full.Set(ProductionSite.Barracks(b), kind, 20, 0, 50, 60, b % 2 == 0 ? Alice : Bob, 0);
			}
		}

		Assert.Equal(ProductionRules.Capacity, full.Count);
		Assert.Equal(4 + 1 + 8 + (32 * 10), ProductionStateCodec.Encode(full).Length);
		Assert.True(ProductionStateCodec.MaxPayloadBytes >= ProductionStateCodec.Encode(full).Length);
	}

	[Fact]
	public void SixteenSetters_TheSixteenthIsSentAsNone()
	{
		var rules = new ProductionRules();
		for (int i = 0; i < 16; i++)
		{
			rules.Set(ProductionSite.Barracks(i / 8), (byte)(i % 8), 20, 0, 50, 60, setter: 100 + i, tick: 0);
		}

		ProductionRuleView[] views = Decode(ProductionStateCodec.Encode(rules), out _, out _);

		Assert.Equal(16, views.Length);
		for (int i = 0; i < 15; i++)
		{
			Assert.Equal(100 + i, views[i].Setter);
		}

		Assert.Equal(0, views[15].Setter);
	}

	[Fact]
	public void Reserve_IsCappedAtWhatTheHeaderCarries()
	{
		var rules = new ProductionRules();
		rules.SetReserve(1_000_000);

		Assert.Equal(ProductionRules.MaxReserve, rules.Reserve);
		Decode(ProductionStateCodec.Encode(rules), out _, out int reserve);
		Assert.Equal(ushort.MaxValue, reserve);
	}

	[Fact]
	public void Encode_IntoTooSmall_WritesNothing()
	{
		ProductionRules rules = ThreeRules(new Side(80));
		Span<byte> small = stackalloc byte[10];
		Assert.Equal(0, ProductionStateCodec.Encode(rules, small));
	}

	[Fact]
	public void Decode_IntoTooSmall_IsRefused()
	{
		byte[] payload = ProductionStateCodec.Encode(ThreeRules(new Side(80)));
		Assert.False(ProductionStateCodec.TryDecode(payload, new ProductionRuleView[2], out _, out _, out int count));
		Assert.Equal(0, count);
	}

	[Fact]
	public void Decode_EveryTruncationAndOneByteTooMany_AreRefused()
	{
		byte[] payload = ProductionStateCodec.Encode(ThreeRules(new Side(80)));
		var views = new ProductionRuleView[ProductionStateCodec.MaxRules];
		for (int length = 0; length < payload.Length; length++)
		{
			Assert.False(ProductionStateCodec.TryDecode(payload.AsSpan(0, length), views, out _, out _, out _));
		}

		byte[] longer = new byte[payload.Length + 1];
		payload.CopyTo(longer, 0);
		Assert.False(ProductionStateCodec.TryDecode(longer, views, out _, out _, out _));
	}

	/// <summary>Each field that cannot be, written into a good payload: malformed, every one.</summary>
	[Theory]
	[InlineData("paused flag 2")]
	[InlineData("33 rules")]
	[InlineData("16 setters")]
	[InlineData("index 32")]
	[InlineData("index twice")]
	[InlineData("interval 0")]
	[InlineData("interval 601")]
	[InlineData("squad 9")]
	[InlineData("status 9")]
	[InlineData("setter past the table")]
	public void Decode_FieldsThatCannotBe_AreRefused(string what)
	{
		byte[] payload = ProductionStateCodec.Encode(ThreeRules(new Side(80)));
		int first = 4 + 1 + (2 * 4);
		int second = first + 10;
		switch (what)
		{
			case "paused flag 2":
				payload[0] = 2;
				break;
			case "33 rules":
				payload[1] = 33;
				break;
			case "16 setters":
				payload[4] = 16;
				break;
			case "index 32":
				payload[first] = 32;
				break;
			case "index twice":
				payload[second] = payload[first];
				break;
			case "interval 0":
				payload[first + 3] = 0;
				payload[first + 4] &= 0xFC;
				break;
			case "interval 601":
				payload[first + 3] = 601 & 0xFF;
				payload[first + 4] = (byte)((payload[first + 4] & 0xFC) | (601 >> 8));
				break;
			case "squad 9":
				payload[first + 4] = (byte)((payload[first + 4] & 0x03) | (9 << 2));
				break;
			case "status 9":
				payload[first + 5] = (byte)((payload[first + 5] & 0xF0) | 9);
				break;
			case "setter past the table":
				payload[first + 5] = (byte)((payload[first + 5] & 0x0F) | (2 << 4));
				break;
		}

		Assert.False(ProductionStateCodec.TryDecode(payload, new ProductionRuleView[ProductionStateCodec.MaxRules],
			out _, out _, out _));
	}

	[Fact]
	public void Decode_IsTotal_OnNoiseAndOnFlippedBits()
	{
		var random = new Random(160);
		var views = new ProductionRuleView[ProductionStateCodec.MaxRules];
		for (int i = 0; i < 20_000; i++)
		{
			byte[] noise = new byte[random.Next(0, ProductionStateCodec.MaxPayloadBytes + 8)];
			random.NextBytes(noise);
			ProductionStateCodec.TryDecode(noise, views, out _, out _, out _);
		}

		byte[] payload = ProductionStateCodec.Encode(ThreeRules(new Side(80)));
		for (int i = 0; i < payload.Length * 8; i++)
		{
			byte[] flipped = (byte[])payload.Clone();
			flipped[i / 8] ^= (byte)(1 << (i % 8));
			if (ProductionStateCodec.TryDecode(flipped, views, out _, out _, out int count))
			{
				Assert.InRange(count, 0, ProductionStateCodec.MaxRules);
			}
		}
	}

	// ---- the request's checks ---------------------------------------------------

	[Theory]
	[InlineData(false, true, true, 0, 10, false, false, ProductionVerdict.NotStrategist, true)]
	[InlineData(true, false, true, 0, 10, false, false, ProductionVerdict.NoSite, true)]
	[InlineData(true, true, true, 9, 10, false, false, ProductionVerdict.NoSquad, true)]
	[InlineData(true, true, false, 0, 10, false, false, ProductionVerdict.NotMade, true)]
	[InlineData(true, true, false, 0, 0, true, false, ProductionVerdict.NotMade, true)]
	[InlineData(true, true, true, 0, 0, true, false, ProductionVerdict.Removed, false)]
	[InlineData(true, true, true, 0, 0, false, false, ProductionVerdict.NoRule, false)]
	[InlineData(true, true, true, 0, 10, false, true, ProductionVerdict.TableFull, false)]
	[InlineData(true, true, true, 8, 10, true, true, ProductionVerdict.Set, false)]
	[InlineData(true, true, true, 0, 10, false, false, ProductionVerdict.Set, false)]
	public void Check_SaysWhatARequestIs_AndWhetherARefusalCounts(bool strategist, bool site, bool makes, byte squad,
		int seconds, bool exists, bool full, ProductionVerdict expected, bool counts)
	{
		ProductionVerdict verdict = ProductionRequest.Check(strategist, site, makes, squad, seconds, exists, full);
		Assert.Equal(expected, verdict);
		Assert.Equal(counts, ProductionRequest.Counts(verdict));
	}

	[Fact]
	public void SiteKind_OnlyBarracksAndStructure()
	{
		Assert.True(ProductionRequest.IsSiteKind(0));
		Assert.True(ProductionRequest.IsSiteKind(1));
		Assert.False(ProductionRequest.IsSiteKind(2));
		Assert.False(ProductionRequest.IsSiteKind(255));
	}

	[Fact]
	public void StructureMakes_IsExact_WhereAClickIsNot()
	{
		const byte gunner = 6;
		const byte drone = 8;
		const byte operative = 9;

		// A pillbox trains heavy gunners only. A click that names a rifleman there still
		// gets a heavy gunner; a rule that names one is refused, because it names what it queues.
		Assert.True(StructureTraining.TryChoose(gunner, gunner, 1, Rifleman, out byte clicked));
		Assert.Equal(gunner, clicked);
		Assert.False(ProductionRequest.StructureMakes(gunner, gunner, 1, Rifleman));
		Assert.True(ProductionRequest.StructureMakes(gunner, gunner, 1, gunner));

		// The outpost trains two.
		Assert.True(ProductionRequest.StructureMakes(drone, operative, 2, drone));
		Assert.True(ProductionRequest.StructureMakes(drone, operative, 2, operative));
		Assert.False(ProductionRequest.StructureMakes(drone, operative, 2, Rifleman));

		// A structure that trains nothing makes nothing.
		Assert.False(ProductionRequest.StructureMakes(0, 0, 0, 0));
	}

	// ---- whose rules (SQ-D4) ---------------------------------------------------

	[Fact]
	public void HandOver_ToTheOtherStrategist_KeepsTheRulesAndTheirPlace()
	{
		var side = new Side(80);
		ProductionRules rules = ThreeRules(side);
		ProductionRule before = rules.At(0);

		Assert.Equal(2, rules.HandOver(Alice, Bob, side));

		Assert.Equal(3, rules.Count);
		for (int r = 0; r < 3; r++)
		{
			Assert.Equal(Bob, rules.At(r).Setter);
		}

		Assert.Equal(before.NextTick, rules.At(0).NextTick);
		Assert.Equal(before.Status, rules.At(0).Status);

		// The rules now act as their new setter.
		uint due = rules.At(0).NextTick;
		side.Barracks.Clear();
		side.Ledger.Reset(10_000);
		side.Setters.Clear();
		rules.Tick(due, side);
		Assert.Equal(1, side.Barracks.CountOfTag(ProductionRules.TagOf(0)));
		Assert.Equal(3, side.Setters.Count);
		Assert.All(side.Setters, setter => Assert.Equal(Bob, setter));
	}

	[Fact]
	public void HandOver_ToNobody_RemovesTheRules_AndTheirEntriesFinishAsByHand()
	{
		var side = new Side(80);
		ProductionRules rules = ThreeRules(side);
		uint version = rules.Version;
		Assert.Equal(1, side.Barracks.CountOfTag(ProductionRules.TagOf(0)));

		Assert.Equal(2, rules.HandOver(Alice, 0, side));

		Assert.Equal(1, rules.Count);
		Assert.False(rules.At(0).Active);
		Assert.False(rules.At(2).Active);
		Assert.Equal(Bob, rules.At(1).Setter);
		Assert.Equal(0, side.Barracks.CountOfTag(ProductionRules.TagOf(0)));
		Assert.Equal(1, side.Barracks.CountOfTag(0));
		Assert.True(rules.Version > version);

		// Bob leaves too, and nobody is left: every rule is gone.
		Assert.Equal(1, rules.HandOver(Bob, 0, side));
		Assert.Equal(0, rules.Count);
	}

	[Fact]
	public void HandOver_FromNobodyOrToTheSame_ChangesNothing()
	{
		var side = new Side(80);
		ProductionRules rules = ThreeRules(side);
		uint version = rules.Version;

		Assert.Equal(0, rules.HandOver(0, Bob, side));
		Assert.Equal(0, rules.HandOver(Alice, Alice, side));
		Assert.Equal(0, rules.HandOver(99, Bob, side));
		Assert.Equal(version, rules.Version);
	}
}
