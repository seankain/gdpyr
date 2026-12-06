using System;
using Godot;

namespace Gdpyr.Sim.Htn;

/// <summary>
/// The numbers a person's Take and Assault run on that are not the commander's (docs/SQUADS.md
/// §6.3, §6.5, §6.6). The gathering's numbers — staging 60 m short, assembled at 80 % within
/// 12 m, given up after 30 s — are <see cref="CommanderTraits"/>'.
/// </summary>
public readonly struct RosterTraits
{
	/// <summary>How near its point an assault's striking members are to have reached it, and how near it a remembered contact keeps it going.</summary>
	public readonly float DoneMeters;

	/// <summary>The share of its striking members that has to have been within <see cref="DoneMeters"/> of the point.</summary>
	public readonly float DoneShare;

	/// <summary>How long, after that, the side has to remember no contact within <see cref="DoneMeters"/> of the point.</summary>
	public readonly int QuietTicks;

	/// <summary>How often a squad's planner decides, on its own tick (tick mod this = squad), as the drill staggers its squads.</summary>
	public readonly int DecideIntervalTicks;

	/// <summary>
	/// How far a second command's attack point is kept from every running one of the same
	/// person's (§6.5), so the board does not take the two for one order:
	/// <see cref="SquadBoard.MergeRadiusMeters"/> plus <see cref="Commander.AttackPointMarginMeters"/>.
	/// </summary>
	public readonly float SpacingMeters;

	/// <summary>How far inside a node's capture radius an offset attack point stays (<see cref="Commander.AttackPointInsideMeters"/>).</summary>
	public readonly float InsideMeters;

	public RosterTraits(float doneMeters, float doneShare, int quietTicks, int decideIntervalTicks,
		float spacingMeters, float insideMeters)
	{
		DoneMeters = MathF.Max(doneMeters, 0f);
		DoneShare = Math.Clamp(doneShare, 0f, 1f);
		QuietTicks = Math.Max(quietTicks, 0);
		DecideIntervalTicks = Math.Max(decideIntervalTicks, 1);
		SpacingMeters = MathF.Max(spacingMeters, 0.1f);
		InsideMeters = MathF.Max(insideMeters, 0f);
	}

	/// <summary>§6.3's 25 m and 10 s at 80 %; a decision every 10 ticks; points 2.5 m apart, 1 m inside a node.</summary>
	public static RosterTraits Default => new(
		doneMeters: 25f,
		doneShare: 0.8f,
		quietTicks: SimConfig.TickRate * 10,
		decideIntervalTicks: 10,
		spacingMeters: SquadBoard.MergeRadiusMeters + Commander.AttackPointMarginMeters,
		insideMeters: Commander.AttackPointInsideMeters);
}

/// <summary>
/// One member of a running Take or Assault, as the engine half reads it: attached to its
/// squad's command, alive and on the field (not riding). Detached members and riders are not
/// passed at all (docs/SQUADS.md §6.2).
/// </summary>
public struct CommandMember
{
	/// <summary>What it is doing and the order it is under, for <see cref="SquadIntents.Select"/>.</summary>
	public IntentUnit Unit;

	public Vector3 Position;

	/// <summary>In its squad when the command was given (<see cref="SquadRoster.IsCounted"/>): the gathering counts it.</summary>
	public bool Counted;

	/// <summary>A builder or a supply truck: it goes to the staging point and stays there (§6.2).</summary>
	public bool Support;
}

/// <summary>What the side knows that a running command's end depends on (§6.3), read by the engine half.</summary>
public struct CommandSenses
{
	/// <summary>The side's memory of the other side: live contacts and ghosts.</summary>
	public ContactMemory Contacts;

	/// <summary>The contact an assault names is dead or gone from the match.</summary>
	public bool ContactGone;

	/// <summary>A Take's node is the side's: the strike is holding it.</summary>
	public bool NodeHeld;
}

/// <summary>
/// The executor of a person's Take and Assault (docs/SQUADS.md §6.6, SQ-D9): the commander's
/// squad domain (<see cref="CommanderDomain"/>), one <see cref="CommandContext"/> per roster
/// squad, each built once with <see cref="CommanderPlanning.CreateContext"/>, so planning
/// allocates nothing.
///
/// A running command is <see cref="CommandTask.Attack"/>: stage, <c>PausePlan</c>, strike. The
/// staging point is fixed when the command is given; the squad is assembled when
/// <see cref="CommanderTraits.AssembleShare"/> of its counted members on the field are within
/// <see cref="CommanderTraits.AssembleMeters"/> of it, and the domain strikes after
/// <see cref="CommanderTraits.StageMaxTicks"/> whatever has arrived. An assault that is done is
/// <see cref="CommandTask.Defend"/> at the point it ended. The executor never senses
/// <see cref="CommandFact.FallingBack"/> or <see cref="CommandFact.Depleted"/>: a person's squad
/// neither retreats nor refills on its own (SQ-D10). It plans nothing for a squad without a
/// Take or an Assault running: the bottom branch, Hold, would send it to a reserve point.
///
/// Squads commanded together (<see cref="RosterCommand.Group"/>) decide together, on the tick
/// of the lowest of them, which leads: one count over all their members, the same facts in
/// every one of their contexts, and so one phase and one intent (§6.5).
///
/// Under <c>--bot-ai legacy</c> (no planning, §6.7), a command strikes at once, and an assault
/// that is done defends where it ended.
///
/// The roster's phases are written here. The engine half gives the intent's order to the
/// members that need it, as the squad's owner, and writes the board through
/// <see cref="SquadIntents"/>. Engine-free, deterministic and allocation-free after
/// construction.
/// </summary>
public sealed class SquadCommands
{
	private readonly CommanderPlanning _planning;
	private readonly CommanderTraits _commander;
	private readonly CommandContext[] _contexts;
	private readonly CommandIntent[] _intents = new CommandIntent[SquadRoster.SquadCount];

	// The command each squad's context was last bound to: a new one is a new plan.
	private readonly bool[] _bound = new bool[SquadRoster.SquadCount];
	private readonly uint[] _boundTick = new uint[SquadRoster.SquadCount];
	private readonly SquadCommandKind[] _boundKind = new SquadCommandKind[SquadRoster.SquadCount];

	// A point assault's end (§6.3), kept by the group's lead: reached, and quiet since when.
	private readonly bool[] _reached = new bool[SquadRoster.SquadCount];
	private readonly uint[] _quietFrom = new uint[SquadRoster.SquadCount];

	/// <param name="planning">The commander's planning, shared; null under legacy, which plans nothing.</param>
	public SquadCommands(CommanderPlanning planning, in RosterTraits traits)
	{
		_planning = planning;
		_commander = planning?.Traits ?? CommanderTraits.Default;
		Traits = traits;
		if (planning != null)
		{
			_contexts = new CommandContext[SquadRoster.SquadCount];
			for (int s = 0; s < _contexts.Length; s++)
			{
				_contexts[s] = planning.CreateContext();
			}
		}
	}

	public RosterTraits Traits { get; }

	/// <summary>The gathering's numbers: the commander's.</summary>
	public CommanderTraits CommanderTraits => _commander;

	/// <summary>Whether commands gather: false under legacy.</summary>
	public bool Plans => _planning != null;

	/// <summary>Decisions made this round, over every squad.</summary>
	public int Decisions { get; private set; }

	/// <summary>Squad <paramref name="squad"/>'s planning context, for the debugger; null under legacy.</summary>
	public CommandContext ContextOf(int squad) =>
		_contexts != null && SquadRoster.IsSquad(squad) ? _contexts[squad] : null;

	/// <summary>What squad <paramref name="squad"/>'s last decision asked of its striking members. None for a squad with nothing running.</summary>
	public CommandIntent IntentOf(int squad) => SquadRoster.IsSquad(squad) ? _intents[squad] : default;

	/// <summary>Whether squad <paramref name="squad"/> has a plan bound to a running command.</summary>
	public bool IsBound(int squad) => SquadRoster.IsSquad(squad) && _bound[squad];

	/// <summary>
	/// Whether the group <paramref name="lead"/> leads decides on <paramref name="tick"/>: on its
	/// first tick after the command, then on its own tick, every
	/// <see cref="RosterTraits.DecideIntervalTicks"/>.
	/// </summary>
	public bool Due(SquadRoster roster, int lead, uint tick)
	{
		RosterCommand command = roster.At(lead).Command;
		if (!command.Runs)
		{
			return false;
		}

		if (!_bound[lead] || _boundTick[lead] != command.Tick || _boundKind[lead] != command.Kind)
		{
			return true;
		}

		return tick % (uint)Traits.DecideIntervalTicks == (uint)lead % (uint)Traits.DecideIntervalTicks;
	}

	/// <summary>
	/// Drops squad <paramref name="squad"/>'s plan: its command is a plain order, a stop, or
	/// none, or it was disbanded or handed to nobody. Nothing for a squad with no plan.
	/// </summary>
	public void Release(int squad)
	{
		if (!SquadRoster.IsSquad(squad) || !_bound[squad])
		{
			return;
		}

		_bound[squad] = false;
		_intents[squad] = default;
		_reached[squad] = false;
		if (_contexts != null)
		{
			_planning.Reset(_contexts[squad]);
			_contexts[squad].Clear();
		}
	}

	/// <summary>A new round: no plans, and the count at 0.</summary>
	public void Clear()
	{
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			Release(s);
		}

		Decisions = 0;
	}

	/// <summary>
	/// One decision for the group <paramref name="lead"/> leads (§6.6): an assault's end, then
	/// the plan of every squad in the group with the same facts, then the phase onto the roster.
	/// <paramref name="members"/> are the group's attached members on the field. Returns the
	/// intent for its striking members; <see cref="SupportIntent"/> is its builders' and trucks'.
	/// Nothing for a squad that does not lead a running command.
	/// </summary>
	public CommandIntent Decide(SquadRoster roster, int lead, uint tick, ReadOnlySpan<CommandMember> members,
		in CommandSenses senses)
	{
		byte group = roster.GroupOf(lead);
		if (group == 0 || roster.LeadOf(lead) != lead)
		{
			return default;
		}

		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (SquadRoster.Names(group, s))
			{
				Bind(s, roster.At(s).Command);
			}
		}

		Decisions++;
		RosterCommand command = roster.At(lead).Command;
		if (command.Kind == SquadCommandKind.Assault && command.Phase != RosterPhase.Done
			&& Ended(lead, command, tick, members, senses, out Vector3 at))
		{
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				if (SquadRoster.Names(group, s))
				{
					roster.Finish(s, at);
				}
			}

			command = roster.At(lead).Command;
		}

		CommandIntent intent;
		RosterPhase phase;
		if (_contexts == null)
		{
			// Legacy (§6.7): no gathering, the strike's order at once.
			intent = LegacyIntent(command);
			phase = command.Phase == RosterPhase.Done ? RosterPhase.Done : Striking(command, senses);
		}
		else
		{
			// Once striking it stays assembled, whoever has left the staging point: a plan made
			// again stages and strikes at once rather than gathering a second time.
			bool assembled = command.Phase is RosterPhase.Striking or RosterPhase.Holding
				|| Assembled(command, members);
			intent = default;
			for (int s = 0; s < SquadRoster.SquadCount; s++)
			{
				if (!SquadRoster.Names(group, s))
				{
					continue;
				}

				CommandContext context = _contexts[s];
				context.Tick = tick;
				context.TaskPoint = command.Target;
				context.TaskOwnerId = command.Phase == RosterPhase.Done ? OwnerId.None : command.TargetOwnerId;
				context.StagingPoint = command.HasStaging ? command.StagingPoint : command.Target;
				context.Assembled = assembled;
				context.Sense(CommandFact.Task,
					(byte)(command.Phase == RosterPhase.Done ? CommandTask.Defend : CommandTask.Attack));
				context.Sense(CommandFact.FallingBack, false);
				context.Sense(CommandFact.Depleted, false);
				context.Sense(CommandFact.Engaged, false);
				_planning.Planner.Tick(_planning.Domain, context);
				if (s == lead)
				{
					intent = context.Intent;
				}
			}

			phase = intent.Goal switch
			{
				CommandGoal.Stage => RosterPhase.Gathering,
				CommandGoal.Strike => Striking(command, senses),
				CommandGoal.Reinforce => RosterPhase.Done,
				// Between the stage and the strike (the plan's pause): as it was.
				_ => command.Phase,
			};
		}

		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (SquadRoster.Names(group, s))
			{
				_intents[s] = intent;
				if (command.Phase != RosterPhase.Done)
				{
					roster.SetPhase(s, phase);
				}
			}
		}

		return intent;
	}

	/// <summary>
	/// What a running command asks of its builders and supply trucks (§6.2): a move to the
	/// staging point, where they stay. An assault that is done is the squad's Defend, theirs too.
	/// </summary>
	public static CommandIntent SupportIntent(in RosterCommand command, in CommandIntent strike)
	{
		if (command.Phase == RosterPhase.Done)
		{
			return strike;
		}

		return new CommandIntent
		{
			Goal = CommandGoal.Station,
			Order = OrderKind.Move,
			Point = command.HasStaging ? command.StagingPoint : command.Target,
			TargetOwnerId = OwnerId.None,
			Mission = SquadMission.None,
			Phase = SquadPhase.Moving,
		};
	}

	/// <summary>
	/// Whether <see cref="CommanderTraits.AssembleShare"/> of the counted members on the field are
	/// within <see cref="CommanderTraits.AssembleMeters"/> of the staging point (§6.2). Members that
	/// joined after the command are not counted; riders and detached members are not passed.
	/// </summary>
	public bool Assembled(in RosterCommand command, ReadOnlySpan<CommandMember> members)
	{
		Vector3 staging = command.HasStaging ? command.StagingPoint : command.Target;
		int counted = 0;
		int present = 0;
		for (int i = 0; i < members.Length; i++)
		{
			if (!members[i].Counted)
			{
				continue;
			}

			counted++;
			present += Flat(members[i].Position, staging) <= _commander.AssembleMeters ? 1 : 0;
		}

		return counted > 0 && present >= MathF.Ceiling(_commander.AssembleShare * counted);
	}

	/// <summary>
	/// Where a command's attack goes (§6.5): <paramref name="target"/>, unless one of the same
	/// person's running attack points is within <see cref="RosterTraits.SpacingMeters"/> of it,
	/// which the board would merge with it. Then the first point on rings round the target,
	/// <see cref="RosterTraits.SpacingMeters"/> apart and starting towards
	/// <paramref name="approach"/>, that is that far from every running point and, on a node
	/// (<paramref name="nodeRadius"/> above 0), at least <see cref="RosterTraits.InsideMeters"/>
	/// inside it. The target itself when there is no such point.
	/// </summary>
	public static Vector3 AttackPoint(in RosterTraits traits, Vector3 target, Vector3 approach, Vector3 nodeCentre,
		float nodeRadius, ReadOnlySpan<Vector3> running)
	{
		float spacing = traits.SpacingMeters;
		if (Clear(target, running, spacing))
		{
			return target;
		}

		Vector3 towards = approach - target;
		float start = MathF.Atan2(towards.Z, towards.X);
		float reach = nodeRadius > 0f ? nodeRadius - traits.InsideMeters : float.MaxValue;
		for (int ring = 1; ring <= MaxRings; ring++)
		{
			float radius = spacing * ring;
			int count = Math.Max(6, (int)MathF.Floor(2f * MathF.PI * radius / spacing));
			for (int k = 0; k < count; k++)
			{
				float angle = start + (2f * MathF.PI * k / count);
				var candidate = new Vector3(target.X + (MathF.Cos(angle) * radius), target.Y,
					target.Z + (MathF.Sin(angle) * radius));
				if (Flat(candidate, nodeCentre) <= reach && Clear(candidate, running, spacing))
				{
					return candidate;
				}
			}
		}

		return target;
	}

	/// <summary>Rings <see cref="AttackPoint"/> tries: 20 m out, past any node's pad.</summary>
	public const int MaxRings = 8;

	/// <summary>The order the strike gives under legacy, and an assault that is done.</summary>
	public static CommandIntent LegacyIntent(in RosterCommand command) => command.Phase == RosterPhase.Done
		? new CommandIntent
		{
			Goal = CommandGoal.Reinforce,
			Order = OrderKind.Defend,
			Point = command.Target,
			TargetOwnerId = OwnerId.None,
			Mission = SquadMission.DefendZone,
			Phase = SquadPhase.Moving,
		}
		: new CommandIntent
		{
			Goal = CommandGoal.Strike,
			Order = OrderKind.Attack,
			Point = command.Target,
			TargetOwnerId = command.TargetOwnerId,
			Mission = SquadMission.Attack,
			Phase = SquadPhase.Moving,
		};

	/// <summary>A new command is a new plan: the context is cleared and its end forgotten.</summary>
	private void Bind(int squad, in RosterCommand command)
	{
		if (_bound[squad] && _boundTick[squad] == command.Tick && _boundKind[squad] == command.Kind)
		{
			return;
		}

		Release(squad);
		_bound[squad] = true;
		_boundTick[squad] = command.Tick;
		_boundKind[squad] = command.Kind;
	}

	/// <summary>
	/// Whether an assault is done (§6.3). A contact: dead, or no longer remembered, which is how
	/// the commander drops an attack on one too; it is defended where it was last remembered. A
	/// point, once striking: <see cref="RosterTraits.DoneShare"/> of the striking members have
	/// been within <see cref="RosterTraits.DoneMeters"/> of it and, since then, the side has
	/// remembered no contact that near it for <see cref="RosterTraits.QuietTicks"/>.
	/// </summary>
	private bool Ended(int lead, in RosterCommand command, uint tick, ReadOnlySpan<CommandMember> members,
		in CommandSenses senses, out Vector3 at)
	{
		at = command.Target;
		ContactMemory contacts = senses.Contacts;
		if (command.TargetOwnerId != OwnerId.None)
		{
			int index = contacts?.IndexOf(command.TargetOwnerId) ?? -1;
			bool remembered = index >= 0 && contacts.IsRemembered(index, tick);
			if (remembered)
			{
				at = contacts.At(index).Position;
			}

			return senses.ContactGone || !remembered;
		}

		if (command.Phase != RosterPhase.Striking)
		{
			return false;
		}

		if (!_reached[lead])
		{
			int striking = 0;
			int near = 0;
			for (int i = 0; i < members.Length; i++)
			{
				if (members[i].Support)
				{
					continue;
				}

				striking++;
				near += Flat(members[i].Position, command.Target) <= Traits.DoneMeters ? 1 : 0;
			}

			if (striking == 0 || near < MathF.Ceiling(Traits.DoneShare * striking))
			{
				return false;
			}

			_reached[lead] = true;
			_quietFrom[lead] = tick;
		}

		for (int i = 0; contacts != null && i < contacts.Count; i++)
		{
			if (contacts.IsRemembered(i, tick) && Flat(contacts.At(i).Position, command.Target) <= Traits.DoneMeters)
			{
				_quietFrom[lead] = tick;
				return false;
			}
		}

		return tick - _quietFrom[lead] >= (uint)Traits.QuietTicks;
	}

	/// <summary>A Take whose node is the side's is holding it; any other strike is striking.</summary>
	private static RosterPhase Striking(in RosterCommand command, in CommandSenses senses) =>
		command.Kind == SquadCommandKind.Take && senses.NodeHeld ? RosterPhase.Holding : RosterPhase.Striking;

	private static bool Clear(Vector3 point, ReadOnlySpan<Vector3> running, float spacing)
	{
		for (int i = 0; i < running.Length; i++)
		{
			if (Flat(point, running[i]) < spacing - 1e-3f)
			{
				return false;
			}
		}

		return true;
	}

	private static float Flat(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return MathF.Sqrt((x * x) + (z * z));
	}
}
