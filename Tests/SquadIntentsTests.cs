using System;
using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Putting a squad's intent onto its units and the board (<see cref="SquadIntents"/>,
/// docs/SQUADS.md §3, SQ0): what <c>BotStrategist.WriteBoard</c> and the unit selection of
/// <c>ApplyIntents</c> did before they were moved out with the issuer as a parameter.
/// </summary>
[Collection(AllocationCollection.Name)]
public class SquadIntentsTests
{
	private const int Issuer = BotRoster.FirstPeerId;
	private const int Other = 1;

	private static readonly Vector3 Target = new(40f, 0f, 10f);
	private static readonly Vector3 StagingPoint = new(0f, 0f, 10f);

	private static readonly StrategistTraits Traits = StrategistTraits.Default;

	private static int Form(SquadBoard board, int issuer, OrderKind kind, Vector3 target, params ushort[] units)
	{
		float[] strengths = new float[units.Length];
		Array.Fill(strengths, 50f);
		return board.Form(100, issuer, kind, target, OwnerId.None, units, strengths);
	}

	private static CommandIntent Intent(SquadPhase phase, SquadMission mission = SquadMission.Attack,
		Vector3? staging = null) => new()
	{
		Goal = phase == SquadPhase.Gathering ? CommandGoal.Stage : CommandGoal.Strike,
		Order = OrderKind.Attack,
		Point = Target,
		TargetOwnerId = OwnerId.None,
		Mission = mission,
		Phase = phase,
		StagingPoint = staging ?? StagingPoint,
	};

	private static IntentUnit Unit(ushort id, OrderKind order, Vector3 target, int owner = OwnerId.None,
		UnitStateId state = UnitStateId.Moving) => new()
	{
		Id = id,
		State = state,
		Order = order,
		OrderTarget = target,
		OrderTargetOwnerId = owner,
	};

	// ---- the board -------------------------------------------------------------------

	[Fact]
	public void WritesTheMission()
	{
		var board = new SquadBoard();
		int b = Form(board, Issuer, OrderKind.Move, Target, 11, 12);
		Assert.Equal(SquadMission.None, board.At(b).Mission);

		new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11, 12 },
			Intent(SquadPhase.Moving, SquadMission.Retreat));

		Assert.Equal(SquadMission.Retreat, board.At(b).Mission);
	}

	[Fact]
	public void Gathering_StagesTheSquad()
	{
		var board = new SquadBoard();
		int b = Form(board, Issuer, OrderKind.Attack, Target, 11);

		new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11 }, Intent(SquadPhase.Gathering));

		Assert.Equal(SquadPhase.Gathering, board.At(b).Phase);
		Assert.True(board.At(b).HasStaging);
		Assert.Equal(StagingPoint, board.At(b).StagingPoint);
	}

	[Theory]
	[InlineData(1.9f, false)]
	[InlineData(2.0f, false)]
	[InlineData(2.1f, true)]
	[InlineData(10f, true)]
	public void AGatheringSquad_IsStagedAgainOnlyWhenThePointMovedMoreThanTwoMetres(float moved, bool restaged)
	{
		var board = new SquadBoard();
		var intents = new SquadIntents();
		int b = Form(board, Issuer, OrderKind.Attack, Target, 11);
		intents.WriteBoard(board, Issuer, new ushort[] { 11 }, Intent(SquadPhase.Gathering));

		Vector3 next = StagingPoint + new Vector3(moved, 0f, 0f);
		intents.WriteBoard(board, Issuer, new ushort[] { 11 }, Intent(SquadPhase.Gathering, staging: next));

		Assert.Equal(SquadPhase.Gathering, board.At(b).Phase);
		Assert.Equal(restaged ? next : StagingPoint, board.At(b).StagingPoint);
	}

	[Theory]
	[InlineData(SquadPhase.Moving)]
	[InlineData(SquadPhase.Engaged)]
	[InlineData(SquadPhase.FallingBack)]
	public void ASquadNotGathering_IsStagedWhateverThePoint(SquadPhase phase)
	{
		var board = new SquadBoard();
		int b = Form(board, Issuer, OrderKind.Attack, Target, 11);
		board.Stage(b, StagingPoint);
		board.SetPhase(b, phase);

		new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11 }, Intent(SquadPhase.Gathering));

		Assert.Equal(SquadPhase.Gathering, board.At(b).Phase);
	}

	[Theory]
	[InlineData(SquadPhase.Gathering, SquadPhase.Moving)]
	[InlineData(SquadPhase.FallingBack, SquadPhase.Moving)]
	[InlineData(SquadPhase.Moving, SquadPhase.Moving)]
	[InlineData(SquadPhase.Engaged, SquadPhase.Engaged)]
	public void AMovingIntent_EndsGatheringAndFallingBack_AndLeavesTheCensusItsPhases(SquadPhase from, SquadPhase to)
	{
		var board = new SquadBoard();
		int b = Form(board, Issuer, OrderKind.Attack, Target, 11);
		board.Stage(b, StagingPoint);
		board.SetPhase(b, from);

		new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11 }, Intent(SquadPhase.Moving));

		Assert.Equal(to, board.At(b).Phase);
	}

	[Fact]
	public void AFallingBackIntent_SetsFallingBack()
	{
		var board = new SquadBoard();
		int b = Form(board, Issuer, OrderKind.Move, Target, 11);

		new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11 },
			Intent(SquadPhase.FallingBack, SquadMission.Retreat));

		Assert.Equal(SquadPhase.FallingBack, board.At(b).Phase);
		Assert.Equal(SquadMission.Retreat, board.At(b).Mission);
	}

	[Fact]
	public void OnlyTheIssuersBoardSquadsAreWritten()
	{
		var board = new SquadBoard();
		int mine = Form(board, Issuer, OrderKind.Attack, Target, 11, 12);
		int theirs = Form(board, Other, OrderKind.Attack, Target, 13);
		int otherBot = Form(board, Issuer + 1, OrderKind.Attack, Target, 14);

		int written = new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11, 12, 13, 14 },
			Intent(SquadPhase.Gathering, SquadMission.Recon));

		Assert.Equal(1, written);
		Assert.Equal(SquadPhase.Gathering, board.At(mine).Phase);
		Assert.Equal(SquadMission.Recon, board.At(mine).Mission);
		foreach (int b in new[] { theirs, otherBot })
		{
			Assert.Equal(SquadPhase.Moving, board.At(b).Phase);
			Assert.Equal(SquadMission.Attack, board.At(b).Mission);
			Assert.False(board.At(b).HasStaging);
		}
	}

	[Fact]
	public void EachBoardSquadIsWrittenOnce_AndMembersInNoBoardSquadAreSkipped()
	{
		var board = new SquadBoard();
		int a = Form(board, Issuer, OrderKind.Attack, Target, 11, 12);
		int b = Form(board, Issuer, OrderKind.Attack, Target + new Vector3(20f, 0f, 0f), 13);

		int written = new SquadIntents().WriteBoard(board, Issuer, new ushort[] { 11, 12, 13, 99 },
			Intent(SquadPhase.Gathering));

		Assert.Equal(2, written);
		Assert.Equal(SquadPhase.Gathering, board.At(a).Phase);
		Assert.Equal(SquadPhase.Gathering, board.At(b).Phase);
	}

	[Fact]
	public void BoardSlotsPastTheEighth_AreWritten()
	{
		// The board holds sixteen (docs/SQUADS.md §10): a slot the old eight-wide array
		// could not mark is written like any other.
		var board = new SquadBoard();
		for (int s = 0; s < SquadBoard.DefaultSquads; s++)
		{
			Form(board, Other, OrderKind.Move, new Vector3(s * 10f, 0f, 0f), (ushort)(100 + s));
		}

		int last = board.SquadOf((ushort)(100 + SquadBoard.DefaultSquads - 1));
		Assert.Equal(SquadBoard.DefaultSquads - 1, last);

		new SquadIntents().WriteBoard(board, Other, new ushort[] { (ushort)(100 + SquadBoard.DefaultSquads - 1) },
			Intent(SquadPhase.Gathering));

		Assert.Equal(SquadPhase.Gathering, board.At(last).Phase);
		Assert.Equal(0, board.Evictions);
	}

	// ---- the units -------------------------------------------------------------------

	[Fact]
	public void AUnitUnderTheIntentsOrder_IsLeftAlone()
	{
		CommandIntent intent = Intent(SquadPhase.Moving);
		Assert.False(SquadIntents.NeedsOrder(intent, Unit(11, OrderKind.Attack, Target), Traits));
		Assert.False(SquadIntents.NeedsOrder(intent,
			Unit(11, OrderKind.Attack, Target + new Vector3(Traits.ReorderRadiusMeters, 0f, 0f)), Traits));
	}

	[Fact]
	public void AUnitUnderAnotherKind_OrDriftedPastTheReorderRadius_NeedsTheOrder()
	{
		CommandIntent intent = Intent(SquadPhase.Moving);
		Assert.True(SquadIntents.NeedsOrder(intent, Unit(11, OrderKind.Defend, Target), Traits));
		Assert.True(SquadIntents.NeedsOrder(intent,
			Unit(11, OrderKind.Attack, Target + new Vector3(Traits.ReorderRadiusMeters + 0.5f, 0f, 0f)), Traits));
	}

	[Fact]
	public void AnAttackNamingAnotherContact_NeedsTheOrder()
	{
		CommandIntent intent = Intent(SquadPhase.Moving);
		intent.TargetOwnerId = 7;
		Assert.True(SquadIntents.NeedsOrder(intent, Unit(11, OrderKind.Attack, Target, owner: OwnerId.None), Traits));
		Assert.False(SquadIntents.NeedsOrder(intent, Unit(11, OrderKind.Attack, Target, owner: 7), Traits));

		// A defend names nobody: the contact is not compared.
		intent.Order = OrderKind.Defend;
		Assert.False(SquadIntents.NeedsOrder(intent, Unit(11, OrderKind.Defend, Target, owner: 7), Traits));
	}

	[Fact]
	public void ADeadUnit_IsNeverOrdered()
	{
		Assert.False(SquadIntents.NeedsOrder(Intent(SquadPhase.Moving),
			Unit(11, OrderKind.Defend, Vector3.Zero, state: UnitStateId.Dead), Traits));
	}

	[Fact]
	public void Select_BatchesTheUnitsThatNeedTheOrder_InOrder()
	{
		IntentUnit[] units =
		{
			Unit(11, OrderKind.Attack, Target),
			Unit(12, OrderKind.Defend, Target),
			Unit(13, OrderKind.Attack, Target + new Vector3(30f, 0f, 0f)),
			Unit(14, OrderKind.Move, Target, state: UnitStateId.Dead),
			Unit(15, OrderKind.None, Vector3.Zero),
		};
		int[] batch = new int[SimConfig.MaxUnits];

		int count = SquadIntents.Select(Intent(SquadPhase.Moving), units, Traits, batch);

		Assert.Equal(new[] { 12, 13, 15 }, batch.AsSpan(0, count).ToArray());
	}

	[Fact]
	public void Select_WithNoGoal_OrNoRoom_BatchesNothingPastWhatFits()
	{
		IntentUnit[] units = { Unit(11, OrderKind.Defend, Target), Unit(12, OrderKind.Defend, Target) };

		CommandIntent none = Intent(SquadPhase.Moving);
		none.Goal = CommandGoal.None;
		Assert.Equal(0, SquadIntents.Select(none, units, Traits, new int[4]));

		int[] one = new int[1];
		Assert.Equal(1, SquadIntents.Select(Intent(SquadPhase.Moving), units, Traits, one));
		Assert.Equal(11, one[0]);
	}

	// ---- determinism and allocation ----------------------------------------------------

	[Fact]
	public void SelectAndWriteBoard_AllocateNothing()
	{
		var board = new SquadBoard();
		var intents = new SquadIntents();
		var members = new ushort[SimConfig.MaxUnits];
		var units = new IntentUnit[SimConfig.MaxUnits];
		var strengths = new float[SimConfig.MaxUnits];
		var batch = new int[SimConfig.MaxUnits];
		for (int i = 0; i < members.Length; i++)
		{
			members[i] = (ushort)(i + 1);
			units[i] = Unit(members[i], (OrderKind)(1 + (i % 4)), new Vector3(i, 0f, 0f));
			strengths[i] = 50f;
		}

		Run();
		long before = GC.GetAllocatedBytesForCurrentThread();
		Run();
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

		// The measurement can fail: boxing one intent is counted.
		before = GC.GetAllocatedBytesForCurrentThread();
		object boxed = Intent(SquadPhase.Moving);
		Assert.NotNull(boxed);
		Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0);

		void Run()
		{
			for (uint t = 0; t < 2_000; t++)
			{
				int start = (int)(t % 48);
				int issuer = (int)(t % 3) == 0 ? Other : Issuer;
				board.Form(t, issuer, OrderKind.Attack, new Vector3(t % 5 * 10f, 0f, 0f), OwnerId.None,
					members.AsSpan(start, 16), strengths.AsSpan(start, 16));
				CommandIntent intent = Intent(t % 4 == 0 ? SquadPhase.Gathering : SquadPhase.Moving,
					staging: new Vector3(t % 7, 0f, 0f));
				SquadIntents.Select(intent, units.AsSpan(start, 16), Traits, batch);
				intents.WriteBoard(board, Issuer, members.AsSpan(start, 16), intent);
			}
		}
	}
}
