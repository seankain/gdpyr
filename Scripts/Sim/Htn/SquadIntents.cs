using System;
using Godot;

namespace Gdpyr.Sim.Htn;

/// <summary>
/// One unit a <see cref="CommandIntent"/> may be put onto, as the engine half reads it: what
/// it is doing and the order it is under. The engine half passes only units the issuer may
/// order: alive, on the field and not claimed by anybody else.
/// </summary>
public struct IntentUnit
{
	public ushort Id;

	public UnitStateId State;

	public OrderKind Order;

	/// <summary>The order's target (<see cref="UnitOrder.Target"/>).</summary>
	public Vector3 OrderTarget;

	/// <summary>The contact the order names (<see cref="UnitOrder.TargetOwnerId"/>).</summary>
	public int OrderTargetOwnerId;
}

/// <summary>
/// Puts a squad's <see cref="CommandIntent"/> onto its units and onto the
/// <see cref="SquadBoard"/> they read (docs/HTN_BOTS.md §4.3, §5.2): which units need the
/// intent's order, and, once the order has gone out, the mission and the phase with its
/// staging point. The issuer is a parameter, so the computer strategist and a person's
/// squads (docs/SQUADS.md §6.6) put intents on in the same way.
///
/// In this order: <see cref="Select"/> the units, issue the order to them through the
/// server's request, then <see cref="WriteBoard"/>. The order forms the board squad the
/// board write then finds.
///
/// Engine-free, deterministic and allocation-free after construction.
/// </summary>
public sealed class SquadIntents
{
	/// <summary>The board squads written on this call, so each is written once.</summary>
	private readonly bool[] _written;

	public SquadIntents(int boardSquads = SquadBoard.DefaultSquads)
	{
		_written = new bool[Math.Max(boardSquads, 1)];
	}

	/// <summary>
	/// Whether <paramref name="unit"/> needs the intent's order: it is under another kind of
	/// order, or its target has drifted from the intent's point
	/// (<see cref="StrategistBrain.NeedsOrder"/>), or, for an attack, it names another contact.
	/// </summary>
	public static bool NeedsOrder(in CommandIntent intent, in IntentUnit unit, in StrategistTraits traits)
	{
		float drift = unit.OrderTarget.DistanceTo(intent.Point);
		bool named = intent.Order == OrderKind.Attack && unit.OrderTargetOwnerId != intent.TargetOwnerId;
		return named || StrategistBrain.NeedsOrder(unit.State, unit.Order, intent.Order, drift, traits);
	}

	/// <summary>
	/// Writes into <paramref name="batch"/> the ids of the <paramref name="units"/> that need
	/// the intent's order, as many as fit, and returns how many: one batch for the squad.
	/// Nothing for an intent with no goal.
	/// </summary>
	public static int Select(in CommandIntent intent, ReadOnlySpan<IntentUnit> units, in StrategistTraits traits,
		Span<int> batch)
	{
		if (intent.Goal == CommandGoal.None)
		{
			return 0;
		}

		int count = 0;
		for (int i = 0; i < units.Length && count < batch.Length; i++)
		{
			if (NeedsOrder(intent, units[i], traits))
			{
				batch[count++] = units[i].Id;
			}
		}

		return count;
	}

	/// <summary>
	/// The mission and phase onto every board squad that one of <paramref name="members"/> is
	/// in and that <paramref name="issuer"/> formed; a board squad of anybody else's is left
	/// alone. Gathering stages the squad, and stages it again only when the staging point has
	/// moved more than <see cref="SquadBoard.MergeRadiusMeters"/>; falling back sets the phase;
	/// anything else takes a gathering or falling-back squad to moving, and leaves moving and
	/// engaged to the census (§5.2). Returns how many board squads were written.
	/// </summary>
	public int WriteBoard(SquadBoard board, int issuer, ReadOnlySpan<ushort> members, in CommandIntent intent)
	{
		Array.Clear(_written);
		int written = 0;
		for (int m = 0; m < members.Length; m++)
		{
			int b = board.SquadOf(members[m]);
			if (b < 0 || b >= _written.Length || _written[b] || board.At(b).Issuer != issuer)
			{
				continue;
			}

			_written[b] = true;
			written++;
			Squad squad = board.At(b);
			board.SetMission(b, intent.Mission);

			switch (intent.Phase)
			{
				case SquadPhase.Gathering:
					if (squad.Phase != SquadPhase.Gathering || !squad.HasStaging
						|| squad.StagingPoint.DistanceTo(intent.StagingPoint) > SquadBoard.MergeRadiusMeters)
					{
						board.Stage(b, intent.StagingPoint);
					}

					break;

				case SquadPhase.FallingBack:
					board.SetPhase(b, SquadPhase.FallingBack);
					break;

				default:
					// Moving and engaged are the census's to move between (§5.2).
					if (squad.Phase is SquadPhase.Gathering or SquadPhase.FallingBack)
					{
						board.SetPhase(b, SquadPhase.Moving);
					}

					break;
			}
		}

		return written;
	}
}
