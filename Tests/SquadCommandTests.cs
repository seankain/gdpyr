using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// A person's Take and Assault (<see cref="SquadCommands"/>, docs/SQUADS.md §6.2–§6.7, SQ6):
/// the commander's squad domain run over the roster's squads, the gathering and its count,
/// several squads together, the offset attack point, an assault's end, and legacy's form.
/// </summary>
[Collection(AllocationCollection.Name)]
public class SquadCommandTests
{
	private const int Person = 1;
	private const int Ground = 7;

	private static readonly CommanderTraits Commander = CommanderTraits.Default;
	private static readonly RosterTraits Roster = RosterTraits.Default;

	private static readonly Vector3 Node = new(100f, 0f, 0f);
	private static readonly Vector3 Staging = new(40f, 0f, 0f);
	private static readonly Vector3 Far = new(-60f, 0f, 0f);

	/// <summary>
	/// A roster, the executor and a side's memory, run as the engine half runs them: each tick,
	/// a squad with nothing running is released, and each group's lead that is due decides,
	/// with its attached members as they stand.
	/// </summary>
	private sealed class Rig
	{
		public readonly SquadRoster Squads = new();
		public readonly SquadCommands Commands;
		public readonly ContactMemory Contacts = new(16, 1, 10);
		public readonly Vector3[] Position = new Vector3[256];
		public readonly bool[] Support = new bool[256];
		public readonly bool[] Riding = new bool[256];
		public bool ContactGone;
		public bool NodeHeld;
		public uint Tick = 1000;

		private readonly CommandMember[] _members = new CommandMember[SimConfig.MaxUnits];
		private readonly ushort[] _ids = new ushort[SimConfig.MaxUnits];

		public Rig(bool legacy = false) =>
			Commands = new SquadCommands(legacy ? null : new CommanderPlanning(Commander), Roster);

		public void Put(int squad, Vector3 at, params ushort[] ids)
		{
			var units = new RosterUnit[ids.Length];
			for (int i = 0; i < ids.Length; i++)
			{
				units[i] = new RosterUnit(ids[i]);
				Position[ids[i]] = at;
			}

			Squads.Add(squad, units, Person, Tick);
		}

		public void Command(byte squads, SquadCommandKind kind, Vector3? target = null, int contact = OwnerId.None,
			Vector3? staging = null) =>
			Squads.Command(squads, new RosterCommand
			{
				Kind = kind,
				Target = target ?? Node,
				TargetOwnerId = contact,
				StagingPoint = staging ?? Staging,
				HasStaging = true,
			}, Person, Tick, _ids);

		public void Step()
		{
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				if (!Squads.At(s).Command.Runs)
				{
					Commands.Release(s);
					continue;
				}

				if (Squads.LeadOf(s) != s || !Commands.Due(Squads, s, Tick))
				{
					continue;
				}

				int count = Collect(s);
				Commands.Decide(Squads, s, Tick, _members.AsSpan(0, count), new CommandSenses
				{
					Contacts = Contacts,
					ContactGone = ContactGone,
					NodeHeld = NodeHeld,
				});
			}

			Tick++;
		}

		public void Run(int ticks)
		{
			for (int i = 0; i < ticks; i++)
			{
				Step();
			}
		}

		/// <summary>Runs until <paramref name="squad"/>'s phase is <paramref name="phase"/>; how many ticks it took, or -1 within <paramref name="limit"/>.</summary>
		public int RunUntil(int squad, RosterPhase phase, int limit)
		{
			for (int i = 0; i < limit; i++)
			{
				if (Phase(squad) == phase)
				{
					return i;
				}

				Step();
			}

			return Phase(squad) == phase ? limit : -1;
		}

		public RosterPhase Phase(int squad) => Squads.At(squad).Command.Phase;

		public CommandGoal Goal(int squad) => Commands.IntentOf(squad).Goal;

		public void See(int ownerId, Vector3 at) => Contacts.Observe(Tick, 0, new KnownContact
		{
			OwnerId = ownerId,
			Kind = ContactKind.Player,
			Position = at,
			HealthFraction = 1f,
		});

		private int Collect(int lead)
		{
			byte group = Squads.GroupOf(lead);
			int count = 0;
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				if (!SquadRoster.Names(group, s))
				{
					continue;
				}

				int members = Squads.MembersOf(s, _ids, RosterFilter.Attached);
				for (int m = 0; m < members; m++)
				{
					ushort id = _ids[m];
					if (Riding[id])
					{
						continue;
					}

					_members[count++] = new CommandMember
					{
						Unit = new IntentUnit { Id = id, State = UnitStateId.Moving },
						Position = Position[id],
						Counted = Squads.IsCounted(id),
						Support = Support[id],
					};
				}
			}

			return count;
		}
	}

	// ---- fact vector → plan, through CommanderDomain --------------------------------------

	[Fact]
	public void Take_IsAnAttackTask_StagedThenStruck_NamingNoContact()
	{
		var rig = new Rig();
		rig.Put(0, Far, 11, 12, 13, 14, 15);
		rig.Command(0b1, SquadCommandKind.Take);
		rig.Step();

		CommandContext context = rig.Commands.ContextOf(0);
		Assert.Equal((byte)CommandTask.Attack, context.Get(CommandFact.Task));
		Assert.False(context.Is(CommandFact.FallingBack));
		Assert.False(context.Is(CommandFact.Depleted));
		CommandIntent stage = rig.Commands.IntentOf(0);
		Assert.Equal(CommandGoal.Stage, stage.Goal);
		Assert.Equal(OrderKind.Attack, stage.Order);
		Assert.Equal(Node, stage.Point);
		Assert.Equal(OwnerId.None, stage.TargetOwnerId);
		Assert.Equal(SquadPhase.Gathering, stage.Phase);
		Assert.Equal(Staging, stage.StagingPoint);
		Assert.Equal(RosterPhase.Gathering, rig.Phase(0));

		for (ushort id = 11; id <= 15; id++)
		{
			rig.Position[id] = Staging;
		}

		Assert.InRange(rig.RunUntil(0, RosterPhase.Striking, 2 * Roster.DecideIntervalTicks), 1, 20);
		CommandIntent strike = rig.Commands.IntentOf(0);
		Assert.Equal(CommandGoal.Strike, strike.Goal);
		Assert.Equal(OrderKind.Attack, strike.Order);
		Assert.Equal(Node, strike.Point);
		Assert.Equal(OwnerId.None, strike.TargetOwnerId);
		Assert.Equal(SquadPhase.Moving, strike.Phase);
	}

	[Fact]
	public void Take_OnANodeTheSideHolds_IsHolding_WhileTheSameOrderHoldsIt()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12);
		rig.Command(0b1, SquadCommandKind.Take);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		rig.NodeHeld = true;
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Holding, 20));
		Assert.Equal(CommandGoal.Strike, rig.Goal(0));
		Assert.Equal(OrderKind.Attack, rig.Commands.IntentOf(0).Order);
	}

	[Fact]
	public void Assault_OnAContact_NamesIt_AndOnAPoint_NamesNone()
	{
		var rig = new Rig();
		rig.See(OwnerId.ForPeer(Ground), Node);
		rig.Put(0, Far, 11, 12);
		rig.Put(1, Far, 21, 22);
		rig.Command(0b01, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		rig.Command(0b10, SquadCommandKind.Assault, new Vector3(0f, 0f, 90f));
		rig.Step();
		rig.Run(Roster.DecideIntervalTicks);

		Assert.Equal((byte)CommandTask.Attack, rig.Commands.ContextOf(0).Get(CommandFact.Task));
		Assert.Equal(CommandGoal.Stage, rig.Goal(0));
		Assert.Equal(OwnerId.ForPeer(Ground), rig.Commands.IntentOf(0).TargetOwnerId);
		Assert.Equal(CommandGoal.Stage, rig.Goal(1));
		Assert.Equal(OwnerId.None, rig.Commands.IntentOf(1).TargetOwnerId);
		Assert.Equal(new Vector3(0f, 0f, 90f), rig.Commands.IntentOf(1).Point);
	}

	[Fact]
	public void AnAssaultThatIsDone_IsADefendTask_Reinforcing_ThePoint()
	{
		var rig = new Rig();
		rig.Put(0, Node, 11, 12);
		rig.Command(0b1, SquadCommandKind.Assault, Node, staging: Node);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Done, Roster.QuietTicks + 200));

		CommandContext context = rig.Commands.ContextOf(0);
		rig.Run(Roster.DecideIntervalTicks);
		Assert.Equal((byte)CommandTask.Defend, context.Get(CommandFact.Task));
		CommandIntent intent = rig.Commands.IntentOf(0);
		Assert.Equal(CommandGoal.Reinforce, intent.Goal);
		Assert.Equal(OrderKind.Defend, intent.Order);
		Assert.Equal(Node, intent.Point);
		Assert.Equal(SquadMission.DefendZone, intent.Mission);
		Assert.Equal(SquadCommandKind.Assault, rig.Squads.At(0).Command.Kind);
		Assert.True(SquadRoster.TryReinforcement(rig.Squads.At(0).Command, out OrderKind kind, out Vector3 target, out _));
		Assert.Equal(OrderKind.Defend, kind);
		Assert.Equal(Node, target);
	}

	// ---- the gathering ---------------------------------------------------------------------

	[Fact]
	public void TheStrike_StartsAtEightyPercent_AndNotBefore()
	{
		var rig = new Rig();
		rig.Put(0, Far, 11, 12, 13, 14, 15);
		rig.Command(0b1, SquadCommandKind.Take);
		rig.Position[11] = rig.Position[12] = rig.Position[13] = Staging;

		// 3 of 5 is 60 %: it waits, well short of the 30 s give-up.
		rig.Run(Commander.StageMaxTicks / 2);
		Assert.Equal(RosterPhase.Gathering, rig.Phase(0));
		Assert.Equal(CommandGoal.Stage, rig.Goal(0));

		// 4 of 5, within 12 m: it strikes within two decisions.
		rig.Position[14] = Staging + new Vector3(0f, 0f, Commander.AssembleMeters - 0.5f);
		Assert.InRange(rig.RunUntil(0, RosterPhase.Striking, 2 * Roster.DecideIntervalTicks), 1,
			2 * Roster.DecideIntervalTicks);
	}

	[Fact]
	public void AMemberJustOutside12m_IsNotPresent()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12, 13);
		rig.Put(0, Staging + new Vector3(Commander.AssembleMeters + 0.5f, 0f, 0f), 14, 15);
		rig.Command(0b1, SquadCommandKind.Take);

		rig.Run(Commander.StageMaxTicks / 2);
		Assert.Equal(RosterPhase.Gathering, rig.Phase(0));
	}

	[Fact]
	public void TheStrike_StartsAfter30s_WithWhoeverHasArrived_AndNotBefore()
	{
		var rig = new Rig();
		rig.Put(0, Far, 11, 12, 13, 14, 15);
		rig.Command(0b1, SquadCommandKind.Take);

		int ticks = rig.RunUntil(0, RosterPhase.Striking, Commander.StageMaxTicks + (3 * Roster.DecideIntervalTicks));
		Assert.InRange(ticks, Commander.StageMaxTicks, Commander.StageMaxTicks + (3 * Roster.DecideIntervalTicks));
	}

	[Fact]
	public void MembersThatJoinedAfterTheCommand_AreNotCounted()
	{
		// Two counted members at the staging point, three newcomers far off: it strikes.
		var joinedFar = new Rig();
		joinedFar.Put(0, Staging, 11, 12);
		joinedFar.Command(0b1, SquadCommandKind.Take);
		joinedFar.Tick += 5;
		joinedFar.Put(0, Far, 13, 14, 15);
		Assert.False(joinedFar.Squads.IsCounted(13));
		Assert.NotEqual(-1, joinedFar.RunUntil(0, RosterPhase.Striking, 3 * Roster.DecideIntervalTicks));

		// The other way round: the newcomers at the staging point do not make it assembled.
		var joinedNear = new Rig();
		joinedNear.Put(0, Far, 11, 12);
		joinedNear.Command(0b1, SquadCommandKind.Take);
		joinedNear.Tick += 5;
		joinedNear.Put(0, Staging, 13, 14, 15);
		joinedNear.Run(Commander.StageMaxTicks / 2);
		Assert.Equal(RosterPhase.Gathering, joinedNear.Phase(0));
	}

	[Fact]
	public void RidersAndDetachedMembers_AreNotCounted()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12);
		rig.Put(0, Far, 13, 14);
		rig.Riding[13] = true;
		rig.Command(0b1, SquadCommandKind.Take);
		rig.Squads.Detach(14, Person);

		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 3 * Roster.DecideIntervalTicks));
	}

	[Fact]
	public void SeveralSquads_ShareOneCount_AndStrikeTogether()
	{
		var rig = new Rig();
		rig.Put(1, Staging, 21, 22, 23, 24);
		rig.Put(4, Far, 51, 52, 53, 54);
		rig.Command(0b1_0010, SquadCommandKind.Take);
		Assert.Equal(0b1_0010, rig.Squads.GroupOf(4));
		Assert.Equal(1, rig.Squads.LeadOf(4));

		// Squad 1 is all there, squad 4 is not: half of the group, so neither goes.
		rig.Run(Commander.StageMaxTicks / 2);
		Assert.Equal(RosterPhase.Gathering, rig.Phase(1));
		Assert.Equal(RosterPhase.Gathering, rig.Phase(4));

		for (ushort id = 51; id <= 54; id++)
		{
			rig.Position[id] = Staging;
		}

		for (int i = 0; i < 3 * Roster.DecideIntervalTicks && rig.Phase(1) == RosterPhase.Gathering; i++)
		{
			Assert.Equal(rig.Phase(1), rig.Phase(4));
			rig.Step();
		}

		Assert.Equal(RosterPhase.Striking, rig.Phase(1));
		Assert.Equal(RosterPhase.Striking, rig.Phase(4));
		Assert.Equal(rig.Commands.IntentOf(1).Goal, rig.Commands.IntentOf(4).Goal);
		Assert.Equal(rig.Commands.IntentOf(1).Point, rig.Commands.IntentOf(4).Point);
	}

	[Fact]
	public void ASquadCommandedApart_LeavesTheGroup_AndTheRestCarryOnWithoutGatheringAgain()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12);
		rig.Put(1, Staging, 21, 22);
		rig.Command(0b11, SquadCommandKind.Take);
		Assert.NotEqual(-1, rig.RunUntil(1, RosterPhase.Striking, 40));

		rig.Command(0b01, SquadCommandKind.Take, new Vector3(0f, 0f, 200f), staging: new Vector3(0f, 0f, 140f));
		Assert.Equal(0b10, rig.Squads.GroupOf(1));
		Assert.Equal(1, rig.Squads.LeadOf(1));

		rig.Run(5 * Roster.DecideIntervalTicks);
		Assert.Equal(RosterPhase.Striking, rig.Phase(1));
		Assert.Equal(CommandGoal.Strike, rig.Goal(1));
		Assert.Equal(RosterPhase.Gathering, rig.Phase(0));
	}

	[Fact]
	public void BuildersAndTrucks_MoveToTheStagingPoint_AndStayThere()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12, 13);
		rig.Support[13] = true;
		rig.Command(0b1, SquadCommandKind.Take);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		CommandIntent support = SquadCommands.SupportIntent(rig.Squads.At(0).Command, rig.Commands.IntentOf(0));
		Assert.Equal(OrderKind.Move, support.Order);
		Assert.Equal(Staging, support.Point);
		Assert.Equal(SquadPhase.Moving, support.Phase);
		Assert.NotEqual(CommandGoal.None, support.Goal);
	}

	// ---- the attack point (§6.5) ----------------------------------------------------------

	[Fact]
	public void ASecondCommandsAttackPoint_Is2_5mOff_AndInsideTheNode()
	{
		const float radius = 10f;
		Vector3 point = SquadCommands.AttackPoint(Roster, Node, Far, Node, radius, new[] { Node });

		Assert.Equal(2.5f, Roster.SpacingMeters, 3);
		Assert.True(Flat(point, Node) >= Roster.SpacingMeters - 1e-3f);
		Assert.True(Flat(point, Node) <= radius - Roster.InsideMeters + 1e-3f);
		Assert.Equal(Node.Y, point.Y);
		// On the side the squad comes from.
		Assert.True(point.X < Node.X);
	}

	[Fact]
	public void AFirstCommand_KeepsItsPoint()
	{
		Assert.Equal(Node, SquadCommands.AttackPoint(Roster, Node, Far, Node, 10f, ReadOnlySpan<Vector3>.Empty));
		Assert.Equal(Node, SquadCommands.AttackPoint(Roster, Node, Far, Node, 10f,
			new[] { Node + new Vector3(0f, 0f, 3f) }));
	}

	[Fact]
	public void ATenMetreNode_HasRoomForMoreThanTwentyAttackPoints()
	{
		var running = new List<Vector3> { Node };
		for (int i = 0; i < 24; i++)
		{
			Vector3 point = SquadCommands.AttackPoint(Roster, Node, Far, Node, 10f, running.ToArray());
			Assert.True(Flat(point, Node) <= 10f - Roster.InsideMeters + 1e-3f);
			foreach (Vector3 other in running)
			{
				Assert.True(Flat(point, other) >= Roster.SpacingMeters - 1e-3f, $"point {i} is {Flat(point, other)} m from another");
			}

			running.Add(point);
		}
	}

	[Fact]
	public void OffANode_TheAttackPointMovesOutAsFarAsItNeeds()
	{
		Vector3 open = new(0f, 3f, 300f);
		Vector3 point = SquadCommands.AttackPoint(Roster, open, Far, open, 0f, new[] { open });
		Assert.InRange(Flat(point, open), Roster.SpacingMeters - 1e-3f, Roster.SpacingMeters + 1e-3f);
		Assert.Equal(open.Y, point.Y);
	}

	// ---- an assault's end (§6.3) ----------------------------------------------------------

	[Fact]
	public void AnAssaultOnAContact_EndsWhenItIsDead_AndDefendsWhereItWasLastRemembered()
	{
		var rig = new Rig();
		Vector3 seen = Node + new Vector3(4f, 0f, 3f);
		rig.See(OwnerId.ForPeer(Ground), seen);
		rig.Put(0, Staging, 11, 12);
		rig.Command(0b1, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		rig.See(OwnerId.ForPeer(Ground), seen);
		rig.ContactGone = true;
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Done, 2 * Roster.DecideIntervalTicks));
		Assert.Equal(seen, rig.Squads.At(0).Command.Target);
		rig.Run(Roster.DecideIntervalTicks);
		Assert.Equal(OrderKind.Defend, rig.Commands.IntentOf(0).Order);
		Assert.Equal(seen, rig.Commands.IntentOf(0).Point);
	}

	[Fact]
	public void AnAssaultOnAContact_EndsWhenTheSideForgetsIt()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12);
		rig.Command(0b1, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		uint seen = rig.Tick;
		rig.See(OwnerId.ForPeer(Ground), Node);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		// Remembered for its lifetime after it was last seen, and not two decisions longer.
		rig.Run((int)(seen + (uint)rig.Contacts.LifetimeTicks - rig.Tick) - 1);
		Assert.Equal(RosterPhase.Striking, rig.Phase(0));
		Assert.InRange(rig.RunUntil(0, RosterPhase.Done, 3 * Roster.DecideIntervalTicks), 1,
			3 * Roster.DecideIntervalTicks);
		Assert.Equal(Node, rig.Squads.At(0).Command.Target);
	}

	[Fact]
	public void AnAssaultOnAContact_GoesOnWhileItIsRemembered()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12);
		rig.Command(0b1, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		for (int i = 0; i < Roster.QuietTicks * 2; i++)
		{
			rig.See(OwnerId.ForPeer(Ground), Node);
			rig.Step();
		}

		Assert.Equal(RosterPhase.Striking, rig.Phase(0));
	}

	[Fact]
	public void AnAssaultOnAPoint_EndsWhenItIsQuiet_10sAfterItWasReached()
	{
		var rig = new Rig();
		rig.Put(0, Staging, 11, 12, 13, 14, 15);
		rig.Command(0b1, SquadCommandKind.Assault, Node);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		// 3 of 5 within 25 m is not reached, however long.
		rig.Position[11] = rig.Position[12] = rig.Position[13] = Node;
		rig.Run(Roster.QuietTicks * 2);
		Assert.Equal(RosterPhase.Striking, rig.Phase(0));

		// 4 of 5: reached on the next decision, done 10 s after it, not before.
		rig.Position[14] = Node + new Vector3(Roster.DoneMeters - 0.5f, 0f, 0f);
		rig.Run(Roster.DecideIntervalTicks);
		rig.Run(Roster.QuietTicks - (2 * Roster.DecideIntervalTicks));
		Assert.Equal(RosterPhase.Striking, rig.Phase(0));
		Assert.InRange(rig.RunUntil(0, RosterPhase.Done, 3 * Roster.DecideIntervalTicks), 1,
			3 * Roster.DecideIntervalTicks);
		Assert.Equal(Node, rig.Squads.At(0).Command.Target);
	}

	[Fact]
	public void AnAssaultOnAPoint_DoesNotEnd_WithAContactRememberedWithin25m()
	{
		var rig = new Rig();
		rig.Put(0, Node, 11, 12);
		rig.Command(0b1, SquadCommandKind.Assault, Node, staging: Node);
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Striking, 40));

		Vector3 near = Node + new Vector3(0f, 0f, Roster.DoneMeters - 1f);
		for (int i = 0; i < Roster.QuietTicks * 3; i++)
		{
			if (i % 60 == 0)
			{
				rig.See(OwnerId.ForPeer(Ground), near);
			}

			rig.Step();
		}

		Assert.Equal(RosterPhase.Striking, rig.Phase(0));

		// A contact further out does not hold it.
		rig.See(OwnerId.ForPeer(Ground), Node + new Vector3(0f, 0f, Roster.DoneMeters + 5f));
		Assert.NotEqual(-1, rig.RunUntil(0, RosterPhase.Done, Roster.QuietTicks + rig.Contacts.LifetimeTicks));
	}

	[Fact]
	public void ATake_NeverEnds()
	{
		var rig = new Rig();
		rig.Put(0, Node, 11, 12);
		rig.Command(0b1, SquadCommandKind.Take, staging: Node);
		rig.NodeHeld = true;
		rig.Run(Roster.QuietTicks * 3);
		Assert.Equal(RosterPhase.Holding, rig.Phase(0));
		Assert.Equal(CommandGoal.Strike, rig.Goal(0));
	}

	// ---- what the roster never does (SQ-D10) and plain orders ------------------------------

	[Fact]
	public void TheRoster_NeverSetsFallingBackOrDepleted_AndNeverRetreatsRefillsOrHolds()
	{
		var rig = new Rig();
		rig.Put(0, Far, 11, 12, 13, 14);
		rig.Put(1, Node, 21, 22);
		rig.Command(0b01, SquadCommandKind.Take);
		rig.Command(0b10, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		rig.See(OwnerId.ForPeer(Ground), Node);
		for (int i = 0; i < Commander.StageMaxTicks * 2; i++)
		{
			if (i == Commander.StageMaxTicks)
			{
				rig.ContactGone = true;
			}

			rig.Step();
			for (int s = 0; s < 2; s++)
			{
				CommandContext context = rig.Commands.ContextOf(s);
				Assert.False(context.Is(CommandFact.FallingBack));
				Assert.False(context.Is(CommandFact.Depleted));
				Assert.DoesNotContain(rig.Goal(s), new[] { CommandGoal.FallBack, CommandGoal.Refill, CommandGoal.Hold });
			}
		}

		Assert.Equal(RosterPhase.Striking, rig.Phase(0));
		Assert.Equal(RosterPhase.Done, rig.Phase(1));
	}

	[Fact]
	public void ThereIsNoPlan_ForASquadWithAPlainOrder()
	{
		var rig = new Rig();
		rig.Put(0, Far, 11, 12);
		rig.Command(0b1, SquadCommandKind.Defend);
		rig.Run(3 * Roster.DecideIntervalTicks);

		CommandContext context = rig.Commands.ContextOf(0);
		Assert.Equal(CommandGoal.None, rig.Goal(0));
		Assert.False(rig.Commands.IsBound(0));
		Assert.Null(context.PlannerState.CurrentTask);
		Assert.Empty(context.PlannerState.Plan);
		Assert.Equal(0, rig.Commands.Decisions);

		// A Take, then a plain order: the plan is dropped.
		rig.Command(0b1, SquadCommandKind.Take);
		rig.Step();
		Assert.True(rig.Commands.IsBound(0));
		Assert.Equal(CommandGoal.Stage, rig.Goal(0));
		rig.Command(0b1, SquadCommandKind.Move, Far);
		rig.Step();
		Assert.False(rig.Commands.IsBound(0));
		Assert.Equal(CommandGoal.None, rig.Goal(0));
		Assert.Null(context.PlannerState.CurrentTask);
		Assert.Empty(context.PlannerState.Plan);
	}

	[Fact]
	public void ASquadDecides_EveryTenTicks_OnItsOwnTick()
	{
		var rig = new Rig();
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			rig.Put(s, Far, (ushort)(10 + s));
			rig.Command(SquadRoster.MaskOf(s), SquadCommandKind.Take);
		}

		rig.Step();
		Assert.Equal(SquadRoster.SquadCount, rig.Commands.Decisions);

		var decided = new int[Roster.DecideIntervalTicks];
		for (int i = 0; i < 10 * Roster.DecideIntervalTicks; i++)
		{
			int before = rig.Commands.Decisions;
			uint tick = rig.Tick;
			rig.Step();
			decided[tick % Roster.DecideIntervalTicks] += rig.Commands.Decisions - before;
		}

		for (int t = 0; t < Roster.DecideIntervalTicks; t++)
		{
			Assert.Equal(t < SquadRoster.SquadCount ? 10 : 0, decided[t]);
		}
	}

	// ---- legacy (§6.7) -------------------------------------------------------------------

	[Fact]
	public void UnderLegacy_TheStrikesOrderIsGivenAtOnce_AndADoneAssaultDefends()
	{
		var rig = new Rig(legacy: true);
		Assert.False(rig.Commands.Plans);
		Assert.Null(rig.Commands.ContextOf(0));
		rig.Put(0, Far, 11, 12);
		rig.Command(0b1, SquadCommandKind.Take);
		rig.Step();
		Assert.Equal(RosterPhase.Striking, rig.Phase(0));
		Assert.Equal(OrderKind.Attack, rig.Commands.IntentOf(0).Order);
		Assert.Equal(OwnerId.None, rig.Commands.IntentOf(0).TargetOwnerId);
		Assert.Equal(SquadPhase.Moving, rig.Commands.IntentOf(0).Phase);

		rig.Put(1, Node, 21, 22);
		rig.See(OwnerId.ForPeer(Ground), Node);
		rig.Command(0b10, SquadCommandKind.Assault, Node, OwnerId.ForPeer(Ground));
		rig.Step();
		Assert.Equal(RosterPhase.Striking, rig.Phase(1));
		Assert.Equal(OwnerId.ForPeer(Ground), rig.Commands.IntentOf(1).TargetOwnerId);

		rig.ContactGone = true;
		Assert.NotEqual(-1, rig.RunUntil(1, RosterPhase.Done, 2 * Roster.DecideIntervalTicks));
		rig.Run(Roster.DecideIntervalTicks);
		Assert.Equal(OrderKind.Defend, rig.Commands.IntentOf(1).Order);
		Assert.Equal(Node, rig.Commands.IntentOf(1).Point);
	}

	// ---- allocation and determinism --------------------------------------------------------

	/// <summary>
	/// Eight squads of eight under Take and Assault, re-commanded in turn: members walk to the
	/// staging point while gathering and to the target while striking, and a contact comes and
	/// goes. Returns a running hash of every phase and intent.
	/// </summary>
	private static long Churn(Rig rig, int from, int ticks, bool allocate = false)
	{
		long hash = 17;
		for (int i = from; i < from + ticks; i++)
		{
			int s = i / 600 % SquadRoster.SquadCount;
			if (i % 600 == 0)
			{
				SquadCommandKind kind = (i / 600 % 3) switch
				{
					0 => SquadCommandKind.Take,
					1 => SquadCommandKind.Assault,
					_ => SquadCommandKind.Defend,
				};
				var target = new Vector3(100f + (s * 10f), 0f, (i / 600 % 5) * 20f);
				rig.Command(s % 2 == 0 ? (byte)(SquadRoster.MaskOf(s) | SquadRoster.MaskOf((s + 1) % 8)) : SquadRoster.MaskOf(s),
					kind, target, i / 600 % 4 == 1 ? OwnerId.ForPeer(Ground) : OwnerId.None, target - new Vector3(60f, 0f, 0f));
			}

			if (i % 120 == 0 && i / 120 % 3 != 0)
			{
				rig.See(OwnerId.ForPeer(Ground), new Vector3(100f, 0f, i % 7 * 5f));
			}

			rig.ContactGone = i % 1800 > 1500;
			rig.NodeHeld = i % 900 > 450;
			for (int squad = 0; squad < SquadRoster.SquadCount; squad++)
			{
				RosterCommand command = rig.Squads.At(squad).Command;
				Vector3 goal = command.Phase == RosterPhase.Gathering ? command.StagingPoint : command.Target;
				for (int m = 0; m < 8; m++)
				{
					ushort id = (ushort)(1 + (squad * 8) + m);
					Vector3 to = goal - rig.Position[id];
					rig.Position[id] += to.Length() > 0.2f ? to.Normalized() * (0.15f + (m * 0.01f)) : to;
				}
			}

			if (allocate)
			{
				_ = new object();
			}

			rig.Step();
			for (int squad = 0; squad < SquadRoster.SquadCount; squad++)
			{
				CommandIntent intent = rig.Commands.IntentOf(squad);
				hash = (hash * 31) + (long)rig.Phase(squad);
				hash = (hash * 31) + (long)intent.Goal;
				hash = (hash * 31) + (long)intent.Order;
				hash = (hash * 31) + (long)(intent.Point.X * 100f);
			}
		}

		return hash;
	}

	private static Rig ChurnRig()
	{
		var rig = new Rig();
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			for (int m = 0; m < 8; m++)
			{
				rig.Put(s, new Vector3(-50f + (m * 7f), 0f, s * 9f), (ushort)(1 + (s * 8) + m));
			}
		}

		rig.Support[8] = true;
		return rig;
	}

	[Fact]
	public void EightSquads_Over36000Ticks_AllocateNothing()
	{
		Rig rig = ChurnRig();
		Churn(rig, 0, 9_600);

		long before = GC.GetAllocatedBytesForCurrentThread();
		Churn(rig, 9_600, 36_000);
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
		Assert.Equal(0, rig.Squads.Overflows);

		// The measurement can fail: the same churn, allocating once a tick.
		before = GC.GetAllocatedBytesForCurrentThread();
		Churn(rig, 45_600, 600, allocate: true);
		Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0);
	}

	[Fact]
	public void TwoRuns_AreEqual()
	{
		long first = Churn(ChurnRig(), 0, 12_000);
		long second = Churn(ChurnRig(), 0, 12_000);
		Assert.Equal(first, second);
		Assert.NotEqual(17, first);
	}

	[Fact]
	public void TheChurn_ReachesEveryPhase()
	{
		Rig rig = ChurnRig();
		var seen = new HashSet<RosterPhase>();
		for (int i = 0; i < 12_000; i += 10)
		{
			Churn(rig, i, 10);
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				seen.Add(rig.Phase(s));
			}
		}

		Assert.Equal(new HashSet<RosterPhase>
		{
			RosterPhase.None, RosterPhase.Gathering, RosterPhase.Striking, RosterPhase.Holding, RosterPhase.Done,
		}, seen);
	}

	private static float Flat(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return MathF.Sqrt((x * x) + (z * z));
	}
}
