using System;
using Godot;
using Gdpyr.Sim.Htn;

namespace Gdpyr.Sim.AiDebug;

/// <summary>
/// The Takes and Assaults on the roster (docs/SQUADS.md §6.2–§6.3) as the AI debugger shows
/// them: a commander row per peer that owns one that runs, beside the computer strategists',
/// each running squad a row read from the roster and from the context
/// <see cref="SquadCommands"/> plans it with — the squad domain's plan, Stage, PausePlan and
/// Strike, and its facts. Rows carry <see cref="AiSquadFlags.Person"/>, and their role is the
/// command (<see cref="SquadCommandKind"/>), not a <see cref="CommandRole"/>.
///
/// Built only while a spectator watches, a few times a second: off the planners' path, so it
/// builds fresh objects as the rest of the publisher does.
/// </summary>
public static class AiRosterSquads
{
	/// <summary>
	/// The peers that own a squad whose Take or Assault runs, lowest first, written to
	/// <paramref name="into"/>; how many. A squad of an owner with no peer (0) is not listed.
	/// </summary>
	public static int Owners(SquadRoster roster, Span<int> into)
	{
		int count = 0;
		for (int s = 0; roster != null && s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = roster.At(s);
			if (squad.Owner == 0 || !squad.Command.Runs || into.Slice(0, count).Contains(squad.Owner))
			{
				continue;
			}

			int at = count;
			while (at > 0 && into[at - 1] > squad.Owner)
			{
				into[at] = into[at - 1];
				at--;
			}

			into[at] = squad.Owner;
			if (++count == into.Length)
			{
				break;
			}
		}

		return count;
	}

	/// <summary>
	/// Peer <paramref name="peer"/>'s running squads as one commander row, or null with none.
	/// <paramref name="centroidOf"/> gives each squad's middle on the field: the roster has no
	/// positions. <paramref name="map"/> is the squad domain's, or null under <c>--bot-ai legacy</c>,
	/// when there is no plan to trace.
	/// </summary>
	public static AiCommander Commander(SquadRoster roster, SquadCommands commands, int peer, HtnDomainMap map,
		Func<int, Vector3> centroidOf)
	{
		if (roster == null || peer == 0)
		{
			return null;
		}

		AiCommander commander = null;
		Span<ushort> members = stackalloc ushort[AiDebugCodec.MaxMembers];
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = roster.At(s);
			if (squad.Owner != peer || !squad.Command.Runs)
			{
				continue;
			}

			commander ??= new AiCommander { PeerId = peer };
			if (commander.Squads.Count < AiDebugCodec.MaxSquads)
			{
				commander.Squads.Add(Row(roster, commands, s, map, centroidOf?.Invoke(s) ?? Vector3.Zero, members));
			}
		}

		return commander;
	}

	/// <summary>
	/// Squad <paramref name="squad"/>'s row: the command as its role, Attack until an Assault is
	/// done and Defend after (§6.3), the last decision's goal, order and board phase, its attached
	/// members, and its plan when there is one.
	/// </summary>
	public static AiSquad Row(SquadRoster roster, SquadCommands commands, int squad, HtnDomainMap map,
		Vector3 centroid, Span<ushort> scratch)
	{
		RosterSquad state = roster.At(squad);
		RosterCommand command = state.Command;
		CommandIntent intent = commands?.IntentOf(squad) ?? default;
		CommandContext context = commands?.ContextOf(squad);
		bool struck = command.Phase is RosterPhase.Striking or RosterPhase.Holding or RosterPhase.Done;

		var row = new AiSquad
		{
			Slot = (byte)squad,
			Role = (byte)command.Kind,
			Task = (byte)(command.Phase == RosterPhase.Done ? CommandTask.Defend : CommandTask.Attack),
			Target = (byte)(command.TargetOwnerId != OwnerId.None
				? CommandTarget.Contact
				: command.Kind == SquadCommandKind.Take ? CommandTarget.Zone : CommandTarget.None),
			Goal = (byte)intent.Goal,
			Order = (byte)intent.Order,
			Phase = (byte)intent.Phase,
			Flags = AiSquadFlags.Person
				| (struck ? AiSquadFlags.Ready : AiSquadFlags.None)
				| (System.Numerics.BitOperations.PopCount(roster.GroupOf(squad)) > 1
					? AiSquadFlags.Combined
					: AiSquadFlags.None),
			TargetOwnerId = command.TargetOwnerId,
			Centroid = centroid,
			TaskPoint = command.Target,
			StagingPoint = command.StagingPoint,
			OrderPoint = intent.Point,
		};

		int members = roster.MembersOf(squad, scratch, RosterFilter.Attached);
		for (int i = 0; i < members && i < AiDebugCodec.MaxMembers; i++)
		{
			row.Members.Add(scratch[i]);
		}

		row.Strength = members;
		row.FullStrength = state.Members;
		if (map != null && context != null)
		{
			HtnTracer.Capture(map, context, context.History, row.Trace);
		}

		return row;
	}

	/// <summary>
	/// What the inspector shows for a person's squad <paramref name="squad"/> of peer
	/// <paramref name="peer"/>: its plan, goal, staging and target. Null when it is not that
	/// peer's, or nothing it was told runs.
	/// </summary>
	public static AiInspect Inspect(SquadRoster roster, SquadCommands commands, int peer, int squad,
		HtnDomainMap map, Vector3 centroid)
	{
		if (roster == null || !SquadRoster.IsSquad(squad))
		{
			return null;
		}

		RosterSquad state = roster.At(squad);
		if (state.Owner != peer || peer == 0 || !state.Command.Runs)
		{
			return null;
		}

		CommandIntent intent = commands?.IntentOf(squad) ?? default;
		CommandContext context = commands?.ContextOf(squad);
		var inspect = new AiInspect
		{
			Ref = AiEntityRef.Squad(peer, squad),
			Planning = map != null && context != null,
			Goal = (byte)intent.Goal,
		};

		if (inspect.Planning)
		{
			HtnTracer.Capture(map, context, context.History, inspect.Trace);
		}

		inspect.Add(AiMarkerKey.Squad, centroid);
		inspect.Add(AiMarkerKey.Intent, intent.Goal != CommandGoal.None ? intent.Point : state.Command.Target);
		if (state.Command.HasStaging && state.Command.Phase == RosterPhase.Gathering)
		{
			inspect.Add(AiMarkerKey.Staging, state.Command.StagingPoint);
		}

		inspect.Add(AiValueKey.Order, (int)intent.Order);
		inspect.Add(AiValueKey.Target, state.Command.TargetOwnerId);
		return inspect;
	}
}
