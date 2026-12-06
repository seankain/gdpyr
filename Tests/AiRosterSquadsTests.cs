using System;
using Gdpyr.Sim;
using Gdpyr.Sim.AiDebug;
using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// A person's Take and Assault in the AI debugger (<see cref="AiRosterSquads"/>, docs/SQUADS.md
/// §6.2–§6.3, SQ6): listed as squads under the owner's peer, with the squad domain's plan, and
/// inspected from the roster's contexts.
/// </summary>
public class AiRosterSquadsTests
{
	private const int Person = 5;
	private const int Other = 9;

	private static readonly Vector3 Node = new(100f, 0f, 0f);
	private static readonly Vector3 Staging = new(40f, 0f, 0f);

	private sealed class Rig
	{
		public readonly SquadRoster Roster = new();
		public readonly CommanderPlanning Planning = new(CommanderTraits.Default);
		public readonly SquadCommands Commands;
		public readonly ContactMemory Contacts = new(8, 1, 10);
		private readonly ushort[] _ids = new ushort[SimConfig.MaxUnits];

		public Rig(bool legacy = false) => Commands = new SquadCommands(legacy ? null : Planning, RosterTraits.Default);

		public void Put(int squad, int owner, params ushort[] ids)
		{
			var units = new RosterUnit[ids.Length];
			for (int i = 0; i < ids.Length; i++)
			{
				units[i] = new RosterUnit(ids[i]);
			}

			Roster.Set(squad, units, owner, 1);
		}

		public void Command(byte squads, SquadCommandKind kind, int owner, int contact = OwnerId.None) =>
			Roster.Command(squads, new RosterCommand
			{
				Kind = kind,
				Target = Node,
				TargetOwnerId = contact,
				StagingPoint = Staging,
				HasStaging = true,
			}, owner, 2, _ids);

		/// <summary>One decision for <paramref name="lead"/>'s group, its members far from the staging point.</summary>
		public void Decide(int lead)
		{
			Span<CommandMember> members = stackalloc CommandMember[SimConfig.MaxUnits];
			int count = 0;
			byte group = Roster.GroupOf(lead);
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				if (!SquadRoster.Names(group, s))
				{
					continue;
				}

				int n = Roster.MembersOf(s, _ids, RosterFilter.Attached);
				for (int m = 0; m < n; m++)
				{
					members[count++] = new CommandMember
					{
						Unit = new IntentUnit { Id = _ids[m], State = UnitStateId.Moving },
						Position = new Vector3(-60f, 0f, 0f),
						Counted = true,
					};
				}
			}

			Commands.Decide(Roster, lead, 10, members[..count], new CommandSenses { Contacts = Contacts });
		}
	}

	[Fact]
	public void TheOwners_AreThePeersWithARunningTakeOrAssault_LowestFirst_Once()
	{
		var rig = new Rig();
		rig.Put(0, Other, 1);
		rig.Put(1, Person, 2);
		rig.Put(2, Person, 3);
		rig.Put(3, Person + 1, 4);
		rig.Command(SquadRoster.MaskOf(0), SquadCommandKind.Assault, Other);
		rig.Command((byte)(SquadRoster.MaskOf(1) | SquadRoster.MaskOf(2)), SquadCommandKind.Take, Person);
		rig.Command(SquadRoster.MaskOf(3), SquadCommandKind.Defend, Person + 1);

		Span<int> owners = stackalloc int[SquadRoster.SquadCount];
		int count = AiRosterSquads.Owners(rig.Roster, owners);
		Assert.Equal(new[] { Person, Other }, owners[..count].ToArray());
	}

	[Fact]
	public void APersonsTake_IsAPersonRow_UnderTheirPeer_WithTheStagePlan()
	{
		var rig = new Rig();
		rig.Put(1, Person, 11, 12, 13);
		rig.Put(4, Person, 14);
		rig.Command((byte)(SquadRoster.MaskOf(1) | SquadRoster.MaskOf(4)), SquadCommandKind.Take, Person);
		rig.Decide(1);

		AiCommander commander = AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, rig.Planning.Map,
			s => new Vector3(s, 0f, 0f));
		Assert.NotNull(commander);
		Assert.Equal(Person, commander.PeerId);
		Assert.Equal(new byte[] { 1, 4 }, commander.Squads.ConvertAll(s => s.Slot).ToArray());

		AiSquad row = commander.Squad(1);
		Assert.Equal(AiSquadFlags.Person | AiSquadFlags.Combined, row.Flags);
		Assert.Equal((byte)SquadCommandKind.Take, row.Role);
		Assert.Equal((byte)CommandTask.Attack, row.Task);
		Assert.Equal((byte)CommandTarget.Zone, row.Target);
		Assert.Equal((byte)CommandGoal.Stage, row.Goal);
		Assert.Equal((byte)SquadPhase.Gathering, row.Phase);
		Assert.Equal(new ushort[] { 11, 12, 13 }, row.Members.ToArray());
		Assert.Equal(Node, row.TaskPoint);
		Assert.Equal(Staging, row.StagingPoint);
		Assert.Equal(new Vector3(1f, 0f, 0f), row.Centroid);
		Assert.True(row.Trace.HasPlan);
		Assert.Contains("Stage", HtnText.Plan(rig.Planning.Map, row.Trace, HtnTextStyle.Plain));

		Assert.True(SquadText.IsRoster(commander));
		string table = SquadText.Table(commander, HtnTextStyle.Plain);
		Assert.Contains($"peer {Person}'s squads: 2 take/assault", table);
		Assert.Contains("take", table);
		Assert.Equal("T", SquadText.RoleLetter(row));
		Assert.Equal("point", SquadText.Target(row));
	}

	[Fact]
	public void AnAssaultOnAnEnemy_NamesThem_AndADoneAssault_IsADefend()
	{
		var rig = new Rig();
		rig.Contacts.Observe(10, 0, new KnownContact
		{
			OwnerId = OwnerId.ForPeer(Other),
			Kind = ContactKind.Player,
			Position = Node,
			HealthFraction = 1f,
		});
		rig.Put(0, Person, 21);
		rig.Command(SquadRoster.MaskOf(0), SquadCommandKind.Assault, Person, contact: OwnerId.ForPeer(Other));
		rig.Decide(0);

		AiSquad row = AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, rig.Planning.Map, null).Squad(0);
		Assert.Equal((byte)CommandTarget.Contact, row.Target);
		Assert.Equal(OwnerId.ForPeer(Other), row.TargetOwnerId);
		Assert.Equal("assault", SquadText.RoleName(row));
		Assert.Equal(AiSquadFlags.Person, row.Flags);

		Assert.True(rig.Roster.Finish(0, Node));
		row = AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, rig.Planning.Map, null).Squad(0);
		Assert.Equal((byte)CommandTask.Defend, row.Task);
		Assert.Equal(AiSquadFlags.Person | AiSquadFlags.Ready, row.Flags);
	}

	[Fact]
	public void APlainOrder_OrAnotherPeersSquad_HasNoRowAndNoInspection()
	{
		var rig = new Rig();
		rig.Put(0, Person, 31);
		rig.Command(SquadRoster.MaskOf(0), SquadCommandKind.Attack, Person);
		Assert.Null(AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, rig.Planning.Map, null));
		Assert.Null(AiRosterSquads.Inspect(rig.Roster, rig.Commands, Person, 0, rig.Planning.Map, Vector3.Zero));

		rig.Command(SquadRoster.MaskOf(0), SquadCommandKind.Take, Person);
		Assert.Null(AiRosterSquads.Inspect(rig.Roster, rig.Commands, Other, 0, rig.Planning.Map, Vector3.Zero));
		Assert.Null(AiRosterSquads.Inspect(rig.Roster, rig.Commands, Person, 8, rig.Planning.Map, Vector3.Zero));
		Assert.Null(AiRosterSquads.Commander(rig.Roster, rig.Commands, 0, rig.Planning.Map, null));
	}

	[Fact]
	public void Inspecting_APersonsSquad_ShowsItsPlan_StagingAndTarget()
	{
		var rig = new Rig();
		rig.Put(2, Person, 41, 42);
		rig.Command(SquadRoster.MaskOf(2), SquadCommandKind.Take, Person);
		rig.Decide(2);

		AiInspect inspect = AiRosterSquads.Inspect(rig.Roster, rig.Commands, Person, 2, rig.Planning.Map,
			new Vector3(-60f, 0f, 0f));
		Assert.NotNull(inspect);
		Assert.Equal(AiEntityRef.Squad(Person, 2), inspect.Ref);
		Assert.True(inspect.Planning);
		Assert.Equal((byte)CommandGoal.Stage, inspect.Goal);
		Assert.True(inspect.Trace.HasPlan);
		Assert.Contains(inspect.Markers, m => m.Key == AiMarkerKey.Staging && m.Point == Staging);
		Assert.Contains(inspect.Markers, m => m.Key == AiMarkerKey.Squad && m.Point == new Vector3(-60f, 0f, 0f));
	}

	[Fact]
	public void UnderLegacy_ThereIsARow_ButNoPlan()
	{
		var rig = new Rig(legacy: true);
		rig.Put(0, Person, 51);
		rig.Command(SquadRoster.MaskOf(0), SquadCommandKind.Assault, Person);
		rig.Decide(0);

		AiSquad row = AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, map: null, null).Squad(0);
		Assert.False(row.Trace.HasPlan);
		Assert.Equal((byte)CommandGoal.Strike, row.Goal);

		AiInspect inspect = AiRosterSquads.Inspect(rig.Roster, rig.Commands, Person, 0, map: null, Vector3.Zero);
		Assert.False(inspect.Planning);
	}

	[Fact]
	public void ARosterRow_SurvivesTheWire()
	{
		var rig = new Rig();
		rig.Put(3, Person, 61, 62);
		rig.Command(SquadRoster.MaskOf(3), SquadCommandKind.Take, Person);
		rig.Decide(3);

		var frame = new AiDebugFrame { Tick = 10 };
		frame.Commanders.Add(AiRosterSquads.Commander(rig.Roster, rig.Commands, Person, rig.Planning.Map, null));
		Assert.True(AiDebugCodec.TryDecodeFrame(AiDebugCodec.EncodeFrame(frame), out AiDebugFrame decoded));

		AiSquad row = decoded.Commander(Person).Squad(3);
		Assert.Equal(AiSquadFlags.Person, row.Flags & AiSquadFlags.Person);
		Assert.Equal((byte)SquadCommandKind.Take, row.Role);
		Assert.Equal(new ushort[] { 61, 62 }, row.Members.ToArray());
		Assert.True(SquadText.IsRoster(decoded.Commander(Person)));
	}
}
