using System;
using System.Collections.Generic;
using System.Linq;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// A side's eight squads (<see cref="SquadRoster"/>, docs/SQUADS.md §5, SQ3): who is in which,
/// the standing command, who is detached by a direct order, who joined after the command,
/// and whose squad it is.
/// </summary>
[Collection(AllocationCollection.Name)]
public class SquadRosterTests
{
	private const int Person = 1;
	private const int Policy = 2;

	private static readonly Vector3 Node = new(40f, 0f, 10f);

	private static RosterUnit[] Units(params ushort[] ids) => ids.Select(id => new RosterUnit(id)).ToArray();

	private static ushort[] Members(SquadRoster roster, int squad, RosterFilter filter = RosterFilter.All)
	{
		var into = new ushort[SimConfig.MaxUnits];
		return into.AsSpan(0, roster.MembersOf(squad, into, filter)).ToArray();
	}

	private static RosterCommand Order(SquadCommandKind kind, Vector3? at = null, int contact = OwnerId.None) => new()
	{
		Kind = kind,
		Target = at ?? Node,
		TargetOwnerId = contact,
	};

	// ---- membership ---------------------------------------------------------------------

	[Fact]
	public void AUnitIsInOneSquadAtMost_SettingOrAddingItElsewhereMovesIt()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);

		Assert.Equal(1, roster.Add(1, Units(12), Person, 110));
		Assert.Equal(1, roster.Set(2, Units(13), Person, 120));

		Assert.Equal(new ushort[] { 11 }, Members(roster, 0));
		Assert.Equal(new ushort[] { 12 }, Members(roster, 1));
		Assert.Equal(new ushort[] { 13 }, Members(roster, 2));
		Assert.Equal(1, roster.At(0).Members);
		Assert.Equal(3, roster.MemberCount);
		Assert.Equal(2, roster.SquadOf(13));
	}

	[Fact]
	public void Set_MakesTheMembersExactlyTheUnits_AndAMemberThatStaysKeepsItsPlace()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Defend), Person, 105);
		roster.Detach(12, Person);

		Assert.Equal(1, roster.Set(0, Units(12, 14), Person, 200));

		Assert.Equal(new ushort[] { 12, 14 }, Members(roster, 0));
		Assert.Equal(-1, roster.SquadOf(11));
		Assert.True(roster.TryJoinedTick(12, out uint joined));
		Assert.Equal(100u, joined);
		Assert.True(roster.IsDetached(12));
		Assert.Equal(SquadCommandKind.Defend, roster.At(0).Command.Kind);
	}

	[Fact]
	public void Add_PutsUnitsIn_AndTakesNobodyOut()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 100);

		Assert.Equal(2, roster.Add(0, Units(11, 12, 13), Person, 110));

		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0));
		Assert.Equal(3, roster.At(0).Members);
	}

	[Fact]
	public void Remove_TakesOutOnlyThisSquadsMembers()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Set(1, Units(13), Person, 100);

		Assert.Equal(1, roster.Remove(0, Units(12, 13, 99)));

		Assert.Equal(new ushort[] { 11 }, Members(roster, 0));
		Assert.Equal(1, roster.SquadOf(13));
	}

	[Fact]
	public void Apply_IsSetAddOrRemove()
	{
		var roster = new SquadRoster();
		Assert.Equal(2, roster.Apply(3, RosterMode.Set, Units(11, 12), Person, 1));
		Assert.Equal(1, roster.Apply(3, RosterMode.Add, Units(13), Person, 2));
		Assert.Equal(2, roster.Apply(3, RosterMode.Remove, Units(11, 13), Person, 3));
		Assert.Equal(-1, roster.Apply(3, (RosterMode)7, Units(14), Person, 4));
		Assert.Equal(new ushort[] { 12 }, Members(roster, 3));
	}

	[Fact]
	public void Disband_EmptiesTheSquad_AndForgetsItsOwnerAndCommand()
	{
		var roster = new SquadRoster();
		roster.Set(4, Units(11, 12), Person, 100);
		roster.Command(4, Order(SquadCommandKind.Attack), Person, 110);

		Assert.True(roster.Disband(4));

		Assert.Empty(Members(roster, 4));
		Assert.Equal(default, roster.At(4));
		Assert.Equal(-1, roster.SquadOf(11));
		Assert.Equal(0, roster.MemberCount);
	}

	[Fact]
	public void AUnitThatDiesOrIsFreed_LeavesItsSquad_WhichKeepsItsCommand()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Defend), Person, 110);

		Assert.True(roster.Leave(11));
		Assert.True(roster.Leave(12));
		Assert.False(roster.Leave(12));

		Assert.Equal(0, roster.At(0).Members);
		Assert.Equal(Person, roster.At(0).Owner);
		Assert.Equal(SquadCommandKind.Defend, roster.At(0).Command.Kind);
	}

	[Fact]
	public void AnAircraft_IsNeverInASquad_AndIsSkippedWithoutCounting()
	{
		var roster = new SquadRoster();
		RosterUnit[] units = { new(11), new(12, aircraft: true), new(13) };

		Assert.Equal(2, roster.Set(0, units, Person, 100));
		Assert.Equal(0, roster.Add(1, new[] { new RosterUnit(12, aircraft: true) }, Person, 110));

		Assert.Equal(-1, roster.SquadOf(12));
		Assert.Equal(0, roster.Overflows);
		Assert.Equal(0, roster.At(1).Members);
		Assert.Equal(0, roster.At(1).Owner);
	}

	[Fact]
	public void IdZero_AndAUnitNamedTwice_AreOneOrNone()
	{
		var roster = new SquadRoster();
		Assert.Equal(1, roster.Set(0, Units(0, 11, 11), Person, 100));
		Assert.Equal(1, roster.At(0).Members);
		Assert.Equal(-1, roster.SquadOf(0));
	}

	[Fact]
	public void ASquadThatDoesNotExist_IsRefused()
	{
		var roster = new SquadRoster();
		foreach (int squad in new[] { -1, SquadRoster.SquadCount, 255 })
		{
			Assert.Equal(-1, roster.Set(squad, Units(11), Person, 1));
			Assert.Equal(-1, roster.Add(squad, Units(11), Person, 1));
			Assert.Equal(-1, roster.Remove(squad, Units(11)));
			Assert.False(roster.Disband(squad));
			Assert.False(roster.Command(squad, Order(SquadCommandKind.Move), Person, 1));
			Assert.False(roster.SetPhase(squad, RosterPhase.Striking));
		}

		Assert.Equal(0, roster.MemberCount);
	}

	[Fact]
	public void AFullMembershipTable_RefusesTheRest_AndCountsThem()
	{
		var roster = new SquadRoster(members: 2);
		Assert.Equal(2, roster.Set(0, Units(11, 12, 13), Person, 1));
		Assert.Equal(1, roster.Overflows);
		Assert.Equal(-1, roster.SquadOf(13));
	}

	// ---- the command, and who is under it ---------------------------------------------------

	[Fact]
	public void ADirectOrder_DetachesTheMember_UntilTheSquadsNextCommand()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Attack), Person, 110);

		Assert.True(roster.Detach(12, Person));
		Assert.False(roster.Detach(12, Person));

		// Still a member, and selected with the squad; not under its command.
		Assert.Equal(0, roster.SquadOf(12));
		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0));
		Assert.Equal(new ushort[] { 11, 13 }, Members(roster, 0, RosterFilter.Attached));
		Assert.Equal(1, roster.At(0).Detached);

		roster.Command(0, Order(SquadCommandKind.Defend), Person, 200);

		Assert.False(roster.IsDetached(12));
		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0, RosterFilter.Attached));
		Assert.Equal(0, roster.At(0).Detached);
	}

	[Fact]
	public void ADetachedMemberThatLeaves_IsNoLongerCountedDetached()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Detach(12, Person);

		roster.Set(1, Units(12), Person, 110);

		Assert.Equal(0, roster.At(0).Detached);
		Assert.False(roster.IsDetached(12));
		Assert.False(roster.Detach(99, Person));
	}

	[Fact]
	public void AnOrderFromAnybodyButTheOwner_IsForeign()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Defend), Person, 110);

		roster.Detach(11, Person);
		roster.Detach(12, BotRoster.FirstPeerId);
		roster.Detach(13, Policy);

		Assert.Equal(2, roster.At(0).ForeignOrders);

		roster.Command(0, Order(SquadCommandKind.Defend), Person, 200);
		Assert.Equal(0, roster.At(0).ForeignOrders);
	}

	[Fact]
	public void AMemberThatJoinsAfterTheCommand_IsNotCountedInItsGathering()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Take), Person, 100);
		roster.Add(0, Units(13), Person, 101);

		Assert.Equal(new ushort[] { 11, 12 }, Members(roster, 0, RosterFilter.Counted));
		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0, RosterFilter.Attached));
		Assert.True(roster.IsCounted(11));
		Assert.False(roster.IsCounted(13));

		// The next command counts it.
		roster.Command(0, Order(SquadCommandKind.Take), Person, 150);
		Assert.True(roster.IsCounted(13));
	}

	[Fact]
	public void ADetachedMember_IsNotCountedInTheGathering()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Assault), Person, 110);
		roster.Detach(12, Person);

		Assert.Equal(new ushort[] { 11 }, Members(roster, 0, RosterFilter.Counted));
	}

	[Fact]
	public void TheStandingCommand_IsKept_AndAStopClearsIt()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 100);
		var at = new Vector3(5f, 0f, 6f);

		Assert.True(roster.Command(0, Order(SquadCommandKind.Patrol, at), Person, 110));
		RosterCommand command = roster.At(0).Command;
		Assert.Equal(SquadCommandKind.Patrol, command.Kind);
		Assert.Equal(at, command.Target);
		Assert.Equal(110u, command.Tick);
		Assert.True(roster.At(0).HasCommand);

		Assert.True(roster.Command(0, Order(SquadCommandKind.Stop), Person, 120));
		Assert.Equal(SquadCommandKind.None, roster.At(0).Command.Kind);
		Assert.False(roster.At(0).HasCommand);
		Assert.Equal(Person, roster.At(0).Owner);
	}

	[Theory]
	[InlineData(SquadCommandKind.Move, RosterPhase.None)]
	[InlineData(SquadCommandKind.Attack, RosterPhase.None)]
	[InlineData(SquadCommandKind.Patrol, RosterPhase.None)]
	[InlineData(SquadCommandKind.Defend, RosterPhase.None)]
	[InlineData(SquadCommandKind.Take, RosterPhase.Gathering)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Gathering)]
	public void APlainOrderHasNoPhase_AndTakeAndAssaultStartGathering(SquadCommandKind kind, RosterPhase phase)
	{
		var roster = new SquadRoster();
		RosterCommand command = Order(kind);
		command.StagingPoint = new Vector3(1f, 0f, 1f);
		command.HasStaging = true;
		roster.Command(0, command, Person, 1);

		Assert.Equal(phase, roster.At(0).Command.Phase);
		Assert.Equal(phase != RosterPhase.None, roster.At(0).Command.HasStaging);
	}

	[Fact]
	public void ATakeGivenStriking_StartsStriking_AndOnlyATakeOrAssaultHasAPhaseToSet()
	{
		var roster = new SquadRoster();
		RosterCommand legacy = Order(SquadCommandKind.Take);
		legacy.Phase = RosterPhase.Striking;
		roster.Command(0, legacy, Person, 1);
		Assert.Equal(RosterPhase.Striking, roster.At(0).Command.Phase);

		Assert.True(roster.SetPhase(0, RosterPhase.Holding));
		Assert.Equal(RosterPhase.Holding, roster.At(0).Command.Phase);

		roster.Command(1, Order(SquadCommandKind.Move), Person, 1);
		Assert.False(roster.SetPhase(1, RosterPhase.Striking));
		Assert.Equal(RosterPhase.None, roster.At(1).Command.Phase);
	}

	[Fact]
	public void ACommandOfNoKind_OrPastAssault_IsRefused()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 1);
		Assert.False(roster.Command(0, Order(SquadCommandKind.None), Policy, 2));
		Assert.False(roster.Command(0, Order((SquadCommandKind)8), Policy, 2));
		Assert.Equal(Person, roster.At(0).Owner);
	}

	// ---- whose squad -------------------------------------------------------------------------

	[Fact]
	public void TheOwner_IsTheLastToCommand_OrTheFirstToFormIt()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 1);
		Assert.Equal(Person, roster.At(0).Owner);

		roster.Add(0, Units(12), Policy, 2);
		Assert.Equal(Person, roster.At(0).Owner);

		roster.Command(0, Order(SquadCommandKind.Defend), Policy, 3);
		Assert.Equal(Policy, roster.At(0).Owner);
	}

	[Fact]
	public void AnOwnerLeavingTheChair_HandsTheirSquadsToTheOtherStrategist()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 1);
		roster.Command(0, Order(SquadCommandKind.Attack), Person, 2);
		roster.Set(1, Units(12), Policy, 1);

		Assert.Equal(1, roster.HandOver(Person, Policy));

		Assert.Equal(Policy, roster.At(0).Owner);
		Assert.Equal(SquadCommandKind.Attack, roster.At(0).Command.Kind);
		Assert.Equal(Policy, roster.At(1).Owner);
	}

	[Fact]
	public void WithNobodyLeftInAChair_SquadsKeepTheirMembers_AndLoseOwnerAndCommand()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 1);
		roster.Command(0, Order(SquadCommandKind.Take), Person, 2);

		Assert.Equal(1, roster.HandOver(Person, 0));

		Assert.Equal(0, roster.At(0).Owner);
		Assert.False(roster.At(0).HasCommand);
		Assert.Equal(2, roster.At(0).Members);
		Assert.Equal(0, roster.HandOver(0, Policy));
		Assert.Equal(0, roster.HandOver(Policy, Policy));
	}

	[Fact]
	public void ANewRound_ClearsTheRoster()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 1);
		roster.Command(0, Order(SquadCommandKind.Defend), Person, 2);

		roster.Clear();

		Assert.Equal(0, roster.MemberCount);
		Assert.Equal(-1, roster.SquadOf(11));
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			Assert.Equal(default, roster.At(s));
		}
	}

	[Fact]
	public void EveryChange_BumpsTheVersion_AndANoOpDoesNot()
	{
		var roster = new SquadRoster();
		uint v = roster.Version;
		roster.Set(0, Units(11), Person, 1);
		Assert.NotEqual(v, v = roster.Version);
		roster.Add(0, Units(11), Person, 2);
		Assert.Equal(v, roster.Version);
		roster.Set(0, Units(), Person, 3);
		Assert.NotEqual(v, v = roster.Version);
		roster.Remove(0, Units(11));
		Assert.Equal(v, roster.Version);
		roster.Command(0, Order(SquadCommandKind.Take), Person, 4);
		Assert.NotEqual(v, v = roster.Version);
		roster.SetPhase(0, RosterPhase.Gathering);
		Assert.Equal(v, roster.Version);
		roster.SetPhase(0, RosterPhase.Striking);
		Assert.NotEqual(v, roster.Version);
	}

	// ---- squad commands and reinforcement (SQ5) -----------------------------------------

	[Fact]
	public void ACommandToSeveralSquads_IsEachOnesStandingCommand_AndListsTheirMembersForOneOrder()
	{
		var roster = new SquadRoster();
		roster.Set(1, Units(11, 12), Person, 100);
		roster.Set(2, Units(21), Person, 100);
		roster.Set(4, Units(41), Person, 100);
		var into = new ushort[SimConfig.MaxUnits];
		var at = new Vector3(5f, 0f, 6f);

		int count = roster.Command((byte)(SquadRoster.MaskOf(1) | SquadRoster.MaskOf(2)),
			Order(SquadCommandKind.Defend, at), Policy, 110, into);

		Assert.Equal(new ushort[] { 11, 12, 21 }, into.AsSpan(0, count).ToArray());
		for (int s = 1; s <= 2; s++)
		{
			Assert.Equal(SquadCommandKind.Defend, roster.At(s).Command.Kind);
			Assert.Equal(at, roster.At(s).Command.Target);
			Assert.Equal(110u, roster.At(s).Command.Tick);
			Assert.Equal(Policy, roster.At(s).Owner);
		}

		Assert.False(roster.At(4).HasCommand);
		Assert.Equal(Person, roster.At(4).Owner);
	}

	[Fact]
	public void ASquadCommand_ReattachesEveryMember_AndOrdersThemAll()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Move), Person, 110);
		roster.Detach(12, Person);
		var into = new ushort[SimConfig.MaxUnits];

		int count = roster.Command(SquadRoster.MaskOf(0), Order(SquadCommandKind.Attack), Person, 120, into);

		Assert.Equal(new ushort[] { 11, 12, 13 }, into.AsSpan(0, count).ToArray());
		Assert.False(roster.IsDetached(12));
		Assert.Equal(0, roster.At(0).Detached);
	}

	[Fact]
	public void ADirectOrderBetweenSquadCommands_KeepsTheMemberOutOfTheirOrders()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12, 13), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Defend), Person, 110);

		Assert.True(roster.Detach(12, Person));

		Assert.Equal(new ushort[] { 11, 13 }, Members(roster, 0, RosterFilter.Attached));
		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0));
		Assert.Equal(SquadCommandKind.Defend, roster.At(0).Command.Kind);
		Assert.Equal(0, roster.At(0).ForeignOrders);
	}

	[Fact]
	public void AStopToSquads_ListsTheirMembers_AndClearsTheStandingCommand()
	{
		var roster = new SquadRoster();
		roster.Set(3, Units(31, 32), Person, 100);
		roster.Command(3, Order(SquadCommandKind.Patrol), Person, 110);
		var into = new ushort[SimConfig.MaxUnits];

		int count = roster.Command(SquadRoster.MaskOf(3), Order(SquadCommandKind.Stop), Person, 120, into);

		Assert.Equal(2, count);
		Assert.False(roster.At(3).HasCommand);
		Assert.False(SquadRoster.TryReinforcement(roster.At(3).Command, out _, out _, out _));
	}

	[Fact]
	public void ACommandToSquads_OfNoKindOrPastAssault_IsRefused_AndChangesNothing()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11), Person, 100);
		uint version = roster.Version;
		var into = new ushort[SimConfig.MaxUnits];

		Assert.Equal(-1, roster.Command(SquadRoster.MaskOf(0), Order(SquadCommandKind.None), Policy, 110, into));
		Assert.Equal(-1, roster.Command(SquadRoster.MaskOf(0), Order((SquadCommandKind)8), Policy, 110, into));

		Assert.Equal(version, roster.Version);
		Assert.Equal(Person, roster.At(0).Owner);
		Assert.False(roster.At(0).HasCommand);
	}

	[Fact]
	public void AnEmptySquad_TakesACommand_AndKeepsItForItsReinforcements()
	{
		var roster = new SquadRoster();
		var into = new ushort[SimConfig.MaxUnits];

		Assert.Equal(0, roster.Command(SquadRoster.MaskOf(5), Order(SquadCommandKind.Defend), Person, 110, into));
		Assert.Equal(SquadCommandKind.Defend, roster.At(5).Command.Kind);

		Assert.True(roster.Join(5, new RosterUnit(51), Policy, 200));
		Assert.True(SquadRoster.TryReinforcement(roster.At(5).Command, out OrderKind kind, out Vector3 target, out _));
		Assert.Equal(OrderKind.Defend, kind);
		Assert.Equal(Node, target);
		Assert.Equal(Person, roster.At(5).Owner);
	}

	[Fact]
	public void ARulesUnit_JoinsTheSquad_AsTheSetterWhenItHasNoOwner_AndAnAircraftDoesNot()
	{
		var roster = new SquadRoster();

		Assert.True(roster.Join(2, new RosterUnit(21), Policy, 100));
		Assert.Equal(Policy, roster.At(2).Owner);
		Assert.Equal(2, roster.SquadOf(21));

		Assert.True(roster.Join(2, new RosterUnit(22), Person, 110));
		Assert.Equal(Policy, roster.At(2).Owner);

		Assert.False(roster.Join(2, new RosterUnit(23, aircraft: true), Person, 120));
		Assert.Equal(-1, roster.SquadOf(23));
		Assert.False(roster.Join(SquadRoster.SquadCount, new RosterUnit(24), Person, 120));
		Assert.False(roster.Join(2, new RosterUnit(21), Person, 130));
	}

	[Fact]
	public void AReinforcement_IsNotCountedInTheGatheringOfTheCommandItJoinedAfter()
	{
		var roster = new SquadRoster();
		roster.Set(0, Units(11, 12), Person, 100);
		roster.Command(0, Order(SquadCommandKind.Take), Person, 110);

		roster.Join(0, new RosterUnit(13), Person, 140);

		Assert.Equal(new ushort[] { 11, 12 }, Members(roster, 0, RosterFilter.Counted));
		Assert.Equal(new ushort[] { 11, 12, 13 }, Members(roster, 0, RosterFilter.Attached));
	}

	/// <summary>The routing table of docs/SQUADS.md §5.3: the standing command, and what a unit a rule sends the squad gets.</summary>
	[Theory]
	[InlineData(SquadCommandKind.Move, RosterPhase.None, OrderKind.Move, false)]
	[InlineData(SquadCommandKind.Attack, RosterPhase.None, OrderKind.Attack, true)]
	[InlineData(SquadCommandKind.Patrol, RosterPhase.None, OrderKind.Patrol, false)]
	[InlineData(SquadCommandKind.Defend, RosterPhase.None, OrderKind.Defend, false)]
	[InlineData(SquadCommandKind.Take, RosterPhase.Gathering, OrderKind.Attack, false)]
	[InlineData(SquadCommandKind.Take, RosterPhase.Striking, OrderKind.Attack, false)]
	[InlineData(SquadCommandKind.Take, RosterPhase.Holding, OrderKind.Attack, false)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Gathering, OrderKind.Attack, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Striking, OrderKind.Attack, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Done, OrderKind.Defend, false)]
	public void AReinforcement_GetsTheStandingCommandsOrder(SquadCommandKind command, RosterPhase phase,
		OrderKind expected, bool namesContact)
	{
		const int contact = 1234;
		var at = new Vector3(12f, 0f, -7f);
		var standing = new RosterCommand { Kind = command, Target = at, TargetOwnerId = contact, Phase = phase };

		Assert.True(SquadRoster.TryReinforcement(standing, out OrderKind kind, out Vector3 target, out int owner));

		Assert.Equal(expected, kind);
		Assert.Equal(at, target);
		Assert.Equal(namesContact ? contact : OwnerId.None, owner);
		Assert.True(UnitOrder.IsIssuable((byte)kind));
	}

	[Theory]
	[InlineData(SquadCommandKind.None)]
	[InlineData(SquadCommandKind.Stop)]
	public void WithNoStandingCommand_AReinforcementKeepsTheMoveToTheRallyPoint(SquadCommandKind command)
	{
		var standing = new RosterCommand { Kind = command, Target = Node };

		Assert.False(SquadRoster.TryReinforcement(standing, out OrderKind kind, out _, out _));
		Assert.Equal(OrderKind.None, kind);
	}

	[Fact]
	public void ThePlainCommands_CarryOrderKindsNumbers()
	{
		Assert.Equal((byte)OrderKind.Move, (byte)SquadCommandKind.Move);
		Assert.Equal((byte)OrderKind.Attack, (byte)SquadCommandKind.Attack);
		Assert.Equal((byte)OrderKind.Patrol, (byte)SquadCommandKind.Patrol);
		Assert.Equal((byte)OrderKind.Defend, (byte)SquadCommandKind.Defend);
		Assert.Equal((byte)OrderKind.Stop, (byte)SquadCommandKind.Stop);
	}

	[Theory]
	[InlineData(true, 0b0000_0010, 1, SquadCommandVerdict.Plain)]
	[InlineData(true, 0b1000_0001, 5, SquadCommandVerdict.Plain)]
	[InlineData(true, 0b0000_0001, 6, SquadCommandVerdict.Planned)]
	[InlineData(true, 0b0000_0001, 7, SquadCommandVerdict.Planned)]
	[InlineData(false, 0b0000_0001, 1, SquadCommandVerdict.NotStrategist)]
	[InlineData(true, 0, 1, SquadCommandVerdict.NoSquad)]
	[InlineData(true, 0b0000_0001, 0, SquadCommandVerdict.NoKind)]
	[InlineData(true, 0b0000_0001, 8, SquadCommandVerdict.NoKind)]
	[InlineData(true, 0b0000_0001, 255, SquadCommandVerdict.NoKind)]
	public void ASquadCommandRequest_IsChecked_AsAnOrderIs(bool strategist, byte squads, byte kind,
		SquadCommandVerdict expected)
	{
		SquadCommandVerdict verdict = SquadCommandRequest.Check(strategist, squads, kind);

		Assert.Equal(expected, verdict);
		Assert.Equal(expected is not (SquadCommandVerdict.Plain or SquadCommandVerdict.Planned),
			SquadCommandRequest.Counts(verdict));
	}

	[Fact]
	public void TheMask_NamesEachOfTheEightSquads()
	{
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			Assert.True(SquadRoster.Names(SquadRoster.MaskOf(s), s));
			Assert.False(SquadRoster.Names(SquadRoster.MaskOf(s), (s + 1) % SquadRoster.SquadCount));
		}

		Assert.Equal(0, SquadRoster.MaskOf(SquadRoster.SquadCount));
		Assert.Equal(0, SquadRoster.MaskOf(-1));
		Assert.False(SquadRoster.Names(0xFF, SquadRoster.SquadCount));
	}

	// ---- determinism and allocation ----------------------------------------------------

	/// <summary>
	/// 64 units joining, moving between and leaving the eight squads, detached and commanded,
	/// over <paramref name="ticks"/>; what every squad holds after each tick folded into a list
	/// when <paramref name="trace"/> is given.
	/// </summary>
	private static void Churn(SquadRoster roster, RosterUnit[] one, ushort[] scratch, uint from, int ticks,
		List<int> trace = null, bool allocate = false)
	{
		for (uint t = from; t < from + (uint)ticks; t++)
		{
			ushort unit = (ushort)(1 + ((t * 37) % SimConfig.MaxUnits));
			int squad = (int)((t * 11) % SquadRoster.SquadCount);
			one[0] = new RosterUnit(unit, aircraft: t % 53 == 0);
			switch (t % 7)
			{
				case 0:
					roster.Add(squad, one, Person, t);
					break;
				case 1:
					// A rule's unit joining, and the order its squad's standing command gives it.
					roster.Join(squad, one[0], Policy, t);
					SquadRoster.TryReinforcement(roster.At(squad).Command, out _, out _, out _);
					break;
				case 2:
					roster.Set(squad, one, Policy, t);
					break;
				case 3:
					roster.Leave(unit);
					break;
				case 4:
					roster.Detach(unit, (int)(t % 3));
					break;
				case 5 when t % 2 == 0:
					roster.Command(squad, Order((SquadCommandKind)(1 + (t % 7)), new Vector3(t % 13, 0f, 0f)),
						Person, t);
					break;
				case 5:
					// A command to several squads at once, listing their members for one order.
					roster.Command((byte)((t * 29) & 0xFF), Order((SquadCommandKind)(1 + (t % 5))), Policy, t, scratch);
					break;
				default:
					roster.Remove(squad, one);
					roster.SetPhase(squad, RosterPhase.Striking);
					break;
			}

			if (allocate)
			{
				GC.KeepAlive(new RosterUnit[1]);
			}

			if (trace != null)
			{
				for (int s = 0; s < SquadRoster.SquadCount; s++)
				{
					int counted = roster.MembersOf(s, scratch, RosterFilter.Counted);
					trace.Add(roster.MembersOf(s, scratch) * 1000 + counted * 10 + roster.At(s).Detached);
				}
			}
		}
	}

	[Fact]
	public void TwoRuns_AreEqual()
	{
		var a = new List<int>();
		var b = new List<int>();
		Churn(new SquadRoster(), new RosterUnit[1], new ushort[SimConfig.MaxUnits], 0, 7_200, a);
		Churn(new SquadRoster(), new RosterUnit[1], new ushort[SimConfig.MaxUnits], 0, 7_200, b);

		Assert.Equal(a, b);
		Assert.Contains(a, x => x >= 3000);
	}

	[Fact]
	public void SixtyFourUnits_Over36000TicksOfJoinsAndLeaves_AllocateNothing()
	{
		var roster = new SquadRoster();
		var one = new RosterUnit[1];
		var scratch = new ushort[SimConfig.MaxUnits];
		for (ushort id = 1; id <= SimConfig.MaxUnits; id++)
		{
			one[0] = new RosterUnit(id);
			roster.Add(id % SquadRoster.SquadCount, one, Person, 0);
		}

		Assert.Equal(SimConfig.MaxUnits, roster.MemberCount);
		Churn(roster, one, scratch, 1, 600);

		long before = GC.GetAllocatedBytesForCurrentThread();
		Churn(roster, one, scratch, 601, 36_000);
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
		Assert.Equal(0, roster.Overflows);

		// The measurement can fail: the same churn, allocating once a tick.
		before = GC.GetAllocatedBytesForCurrentThread();
		Churn(roster, one, scratch, 36_601, 600, allocate: true);
		Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0);
	}
}
