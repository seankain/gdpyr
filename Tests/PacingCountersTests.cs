using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The engagement pacing counters of docs/ENGAGEMENT.md §5 E0: a ground player's life under
/// unit fire, grenade volleys, and a squad's spacing at contact.
/// </summary>
public class PacingCountersTests
{
	private const int Peer = 7;

	// ---- FireTakenBook ------------------------------------------------------

	[Fact]
	public void ALife_CountsHitsNearMissesAndRoundsAt_AndReportsThemCumulatively()
	{
		var book = new FireTakenBook();
		book.NoteRound(Peer, 100);
		book.NoteRound(Peer, 106);
		book.NoteNearMiss(Peer, 101);
		book.NoteHit(Peer, 108);

		int slot = SlotOf(book, Peer);
		Assert.True(book.TakeDue(slot, 110, alive: true, out FireTakenLife record));
		Assert.Equal(2, record.RoundsAt);
		Assert.Equal(1, record.NearMisses);
		Assert.Equal(1, record.Hits);
		Assert.Equal(100u, record.StartTick);

		book.NoteHit(Peer, 112);
		Assert.False(book.TakeDue(slot, 112, alive: true, out _));
		Assert.True(book.TakeDue(slot, 110 + FireTakenBook.SendIntervalTicks, alive: true, out record));
		Assert.Equal(2, record.Hits);
	}

	[Fact]
	public void ABotsTimeSuppressed_AndDucking_IsCountedOnItsOpenLife_AndMakesTheRecordDue()
	{
		// docs/ENGAGEMENT.md §5 E8: ground_suppressed. Before any unit fire, nothing is opened.
		var book = new FireTakenBook();
		book.NoteSuppressed(Peer, ducking: true);
		Assert.Equal(-1, FindSlot(book, Peer));

		book.NoteNearMiss(Peer, 10);
		int slot = SlotOf(book, Peer);
		Assert.True(book.TakeDue(slot, 10, alive: true, out _));

		book.NoteSuppressed(Peer, ducking: false);
		book.NoteSuppressed(Peer, ducking: true);
		book.NoteSuppressed(Peer + 1, ducking: true);
		Assert.Equal(-1, FindSlot(book, Peer + 1));

		Assert.True(book.TakeDue(slot, 10 + FireTakenBook.SendIntervalTicks, alive: true, out FireTakenLife record));
		Assert.Equal(2, record.SuppressedTicks);
		Assert.Equal(1, record.DuckingTicks);
		Assert.Equal(2f / SimConfig.TickRate, record.SuppressedSeconds, 5);
		Assert.Equal(1f / SimConfig.TickRate, record.DuckingSeconds, 5);
		Assert.Equal(1, record.NearMisses);
	}

	[Fact]
	public void ARecord_IsSentOnlyWhenSomethingChanged_AtMostEveryInterval()
	{
		var book = new FireTakenBook();
		book.NoteNearMiss(Peer, 10);
		int slot = SlotOf(book, Peer);

		Assert.True(book.TakeDue(slot, 10, alive: true, out _));
		Assert.False(book.TakeDue(slot, 11, alive: true, out _));

		// Nothing new: nothing to send, however long it has been.
		Assert.False(book.TakeDue(slot, 10 + (FireTakenBook.SendIntervalTicks * 4), alive: true, out _));

		book.NoteNearMiss(Peer, 20);
		Assert.False(book.TakeDue(slot, 10 + FireTakenBook.SendIntervalTicks - 1, alive: true, out _));
		Assert.True(book.TakeDue(slot, 10 + FireTakenBook.SendIntervalTicks, alive: true, out FireTakenLife record));
		Assert.Equal(2, record.NearMisses);
	}

	[Fact]
	public void ADeath_SendsTheFinalRecordAtOnce_AndTheNextLifeStartsFromNothing()
	{
		var book = new FireTakenBook();
		book.NoteHit(Peer, 50);
		int slot = SlotOf(book, Peer);
		Assert.True(book.TakeDue(slot, 50, alive: true, out _));

		book.NoteHit(Peer, 52);
		Assert.True(book.TakeDue(slot, 53, alive: false, out FireTakenLife final));
		Assert.Equal(2, final.Hits);
		Assert.Equal(50u, final.StartTick);
		Assert.False(book.At(slot).Open);

		book.NoteNearMiss(Peer, 400);
		FireTakenLife next = book.At(SlotOf(book, Peer));
		Assert.Equal(400u, next.StartTick);
		Assert.Equal(0, next.Hits);
		Assert.Equal(1, next.NearMisses);
	}

	[Fact]
	public void ALifeNothingCountedFor_IsNeverReported()
	{
		var book = new FireTakenBook();
		book.BeginLines();
		book.EndLines(5);

		for (int slot = 0; slot < book.Slots; slot++)
		{
			Assert.False(book.TakeDue(slot, 5, alive: false, out _));
		}
	}

	[Fact]
	public void Lines_SetTheFirstTickSeen_AndTheMostAtOnce()
	{
		var book = new FireTakenBook();
		book.BeginLines();
		book.AddLine(Peer, 60);
		book.AddLine(Peer, 60);
		book.EndLines(60);

		book.BeginLines();
		book.AddLine(Peer, 61);
		book.AddLine(Peer, 61);
		book.AddLine(Peer, 61);
		book.AddLine(Peer + 1, 61);
		book.EndLines(61);

		book.BeginLines();
		book.AddLine(Peer, 62);
		book.EndLines(62);

		FireTakenLife life = book.At(SlotOf(book, Peer));
		Assert.Equal(3, life.MostLines);
		Assert.True(life.Seen);
		Assert.Equal(60u, life.FirstSeenTick);
		Assert.Equal(1, book.At(SlotOf(book, Peer + 1)).MostLines);
	}

	[Fact]
	public void SeenToHit_AndSeenToRound_AreSecondsFromTheFirstLine()
	{
		var book = new FireTakenBook();
		book.BeginLines();
		book.AddLine(Peer, 600);
		book.EndLines(600);
		book.NoteRound(Peer, 630);
		book.NoteHit(Peer, 720);

		FireTakenLife life = book.At(SlotOf(book, Peer));
		Assert.Equal(0.5f, life.SeenToRoundSeconds, 3);
		Assert.Equal(2f, life.SeenToHitSeconds, 3);
	}

	[Fact]
	public void AHitWithNoLineFirst_IsSeenOnItsOwnTick()
	{
		var book = new FireTakenBook();
		book.NoteNearMiss(Peer, 10);
		book.NoteHit(Peer, 30);

		FireTakenLife life = book.At(SlotOf(book, Peer));
		Assert.Equal(30u, life.FirstSeenTick);
		Assert.Equal(0f, life.SeenToHitSeconds);
		Assert.Equal(-1f, life.SeenToRoundSeconds);
	}

	[Fact]
	public void AFullBook_CountsWhatItCannotOpen()
	{
		var book = new FireTakenBook();
		for (int peer = 1; peer <= FireTakenBook.Capacity; peer++)
		{
			book.NoteNearMiss(peer, 1);
		}

		book.NoteNearMiss(FireTakenBook.Capacity + 1, 1);
		Assert.Equal(1, book.Overflows);
	}

	private static int SlotOf(FireTakenBook book, int peer)
	{
		int slot = FindSlot(book, peer);
		return slot >= 0 ? slot : throw new InvalidOperationException($"no open life for {peer}");
	}

	private static int FindSlot(FireTakenBook book, int peer)
	{
		for (int slot = 0; slot < book.Slots; slot++)
		{
			if (book.At(slot).Open && book.At(slot).PeerId == peer)
			{
				return slot;
			}
		}

		return -1;
	}

	// ---- UnitFireTally ------------------------------------------------------

	[Fact]
	public void AUnitsTally_IsSentWhenItChanges_AtMostEverySecond()
	{
		var tally = default(UnitFireTally);
		Assert.False(tally.TakeDue(10));

		tally.Trigger();
		tally.Fired();
		Assert.True(tally.TakeDue(10));
		Assert.Equal(1, tally.RoundsFired);
		Assert.Equal(1f / 60f, tally.TriggerSeconds, 5);

		tally.Fired();
		Assert.False(tally.TakeDue(10 + UnitFireTally.SendIntervalTicks - 1));
		Assert.True(tally.TakeDue(10 + UnitFireTally.SendIntervalTicks));
		Assert.False(tally.TakeDue(10 + (UnitFireTally.SendIntervalTicks * 3)));
		Assert.Equal(2, tally.RoundsFired);
	}

	[Fact]
	public void AUnitsTally_CountsTheTicksItFought_AndOfThoseCrouchedAndInCover()
	{
		var tally = default(UnitFireTally);
		tally.Engaged(crouched: false, inCover: false);
		tally.Engaged(crouched: true, inCover: true);
		tally.Engaged(crouched: true, inCover: false);
		tally.Engaged(crouched: false, inCover: true);

		Assert.Equal(4, tally.EngagedTicks);
		Assert.Equal(2, tally.CrouchedTicks);
		Assert.Equal(2, tally.CoverTicks);
		Assert.Equal(4f / 60f, tally.EngagedSeconds, 5);
		Assert.True(tally.TakeDue(0));
		Assert.Equal(0, tally.RhythmTicks);
		Assert.False(tally.KeptRhythm);
	}

	[Fact]
	public void AUnitsTally_CountsTheTicksItKeptTheRhythm_AndOfThoseCrouched()
	{
		// docs/ENGAGEMENT.md §4.3: the share of the fight from a low wall spent down.
		var tally = default(UnitFireTally);
		tally.Engaged(crouched: true, inCover: true, rhythm: true);
		tally.Engaged(crouched: false, inCover: true, rhythm: true);
		tally.Engaged(crouched: true, inCover: true, rhythm: false);
		tally.Engaged(crouched: true, inCover: true, rhythm: true);

		Assert.Equal(4, tally.EngagedTicks);
		Assert.Equal(3, tally.CrouchedTicks);
		Assert.Equal(3, tally.RhythmTicks);
		Assert.Equal(2, tally.RhythmCrouchedTicks);
		Assert.Equal(3f / 60f, tally.RhythmSeconds, 5);
		Assert.Equal(2f / 60f, tally.RhythmCrouchedSeconds, 5);
		Assert.True(tally.KeptRhythm);
	}

	[Fact]
	public void AUnitsTally_CountsEachTimeItsPlanLeftItsTaskDown_AndSendsIt()
	{
		var tally = default(UnitFireTally);
		Assert.True(tally.TakeDue(0) is false);
		tally.LeftWhileDown();
		Assert.Equal(1, tally.LeftDown);
		Assert.True(tally.KeptRhythm);
		Assert.True(tally.TakeDue(0));
	}

	// ---- GrenadeVolleys -----------------------------------------------------

	[Fact]
	public void TwoGrenadesWithinTheWindow_AreAVolley_AndTwoApartAreNot()
	{
		var volleys = new GrenadeVolleys();
		Assert.Equal(1, volleys.Land(Peer, 100));
		Assert.Equal(2, volleys.Land(Peer, 100 + GrenadeVolleys.WindowTicks));
		Assert.Equal(2, volleys.Land(Peer, 100 + (2 * GrenadeVolleys.WindowTicks)));
		Assert.Equal(1, volleys.Land(Peer, 100 + (3 * GrenadeVolleys.WindowTicks) + 1));
	}

	[Fact]
	public void AVolley_CountsEveryGrenadeInTheWindow_PerPlayer()
	{
		var volleys = new GrenadeVolleys();
		Assert.Equal(1, volleys.Land(Peer, 10));
		Assert.Equal(1, volleys.Land(Peer + 1, 11));
		Assert.Equal(2, volleys.Land(Peer, 12));
		Assert.Equal(3, volleys.Land(Peer, 14));
		Assert.Equal(2, volleys.Land(Peer + 1, 15));
	}

	// ---- SquadSpacing -------------------------------------------------------

	[Fact]
	public void TheLargestGroup_IsBySingleLinkage_SoALineOfUnitsFourMetresApartIsOneGroup()
	{
		Vector3[] line = { new(0, 0, 0), new(4, 0, 0), new(8, 0, 0), new(12, 0, 0), new(30, 0, 0) };
		Assert.Equal(4, SquadSpacing.LargestGroup(line, SquadSpacing.GroupMeters, new int[line.Length]));
	}

	[Fact]
	public void TheLargestGroup_OfUnitsSixMetresApart_IsOne_AndOfNobody_IsNothing()
	{
		Vector3[] spread = { new(0, 0, 0), new(6, 0, 0), new(0, 0, 6), new(6, 0, 6) };
		Assert.Equal(1, SquadSpacing.LargestGroup(spread, SquadSpacing.GroupMeters, new int[spread.Length]));
		Assert.Equal(0, SquadSpacing.LargestGroup(ReadOnlySpan<Vector3>.Empty, SquadSpacing.GroupMeters,
			Span<int>.Empty));
	}

	[Fact]
	public void TheLargestGroup_JoinsTwoClustersALinkBridges_AndIgnoresHeight()
	{
		// Two pairs, joined through a middle member; one member is up a floor but within 5 m flat.
		Vector3[] at = { new(0, 0, 0), new(3, 3, 0), new(7, 0, 0), new(11, 0, 0), new(40, 0, 0), new(43, 0, 0) };
		Assert.Equal(4, SquadSpacing.LargestGroup(at, SquadSpacing.GroupMeters, new int[at.Length]));
	}

	[Fact]
	public void MeanNearest_IsOverTheEngagedOnly_ToAnyOtherMember()
	{
		Vector3[] at = { new(0, 0, 0), new(3, 0, 0), new(0, 0, 10) };
		bool[] engaged = { true, false, true };

		// Member 0: 3 m to member 1; member 2: 10 m to member 0.
		Assert.Equal(6.5f, SquadSpacing.MeanNearest(at, engaged), 3);
	}

	[Fact]
	public void MeanNearest_WithNoneEngaged_OrAlone_IsMinusOne()
	{
		Assert.Equal(-1f, SquadSpacing.MeanNearest(new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0) },
			new[] { false, false }));
		Assert.Equal(-1f, SquadSpacing.MeanNearest(new[] { new Vector3(0, 0, 0) }, new[] { true }));
	}

	// ---- SquadContactBook ---------------------------------------------------

	[Fact]
	public void ASquad_IsSampledOnItsFirstContact_ThenEverySecondWhileEngaged()
	{
		var book = new SquadContactBook(4);
		Assert.False(book.Due(1, 5, engaging: false, 100, out _));
		Assert.True(book.Due(1, 5, engaging: true, 101, out bool first));
		Assert.True(first);
		Assert.False(book.Due(1, 5, engaging: true, 102, out _));
		Assert.True(book.Due(1, 5, engaging: true, 101 + SquadContactBook.SampleIntervalTicks, out first));
		Assert.False(first);

		// Out of contact and back: not a first contact again.
		Assert.False(book.Due(1, 5, engaging: false, 400, out _));
		Assert.True(book.Due(1, 5, engaging: true, 401, out first));
		Assert.False(first);
	}

	[Fact]
	public void ARecycledSlot_IsANewSquad_WithAFirstContactOfItsOwn()
	{
		var book = new SquadContactBook(4);
		Assert.True(book.Due(2, 5, engaging: true, 100, out bool first));
		Assert.True(first);
		Assert.True(book.Due(2, 900, engaging: true, 1000, out first));
		Assert.True(first);
	}

	[Fact]
	public void AUnitsTally_SaysItWentDry_OnceARun_AndAgainAfterAFill()
	{
		// docs/ENGAGEMENT.md §4.4: unit_dry, once each time a unit runs dry.
		var tally = new UnitFireTally();
		Assert.False(tally.WentDry(false));
		Assert.True(tally.WentDry(true));
		Assert.False(tally.WentDry(true));
		Assert.False(tally.WentDry(false));
		Assert.True(tally.WentDry(true));
	}
}
