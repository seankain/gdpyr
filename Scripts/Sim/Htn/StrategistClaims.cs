namespace Gdpyr.Sim.Htn;

/// <summary>
/// Who has the say over a unit, as a computer strategist asks it before ordering one
/// (docs/HTN_BOTS.md §8, D1; docs/SQUADS.md §5.2). Engine-free, so that every case is a test.
/// </summary>
public static class StrategistClaims
{
	/// <summary>
	/// Whether somebody other than the asking computer strategist has the say over a unit.
	///
	/// <list type="bullet">
	/// <item>A unit in a squad owned by a person or a policy is theirs for as long as it is in
	/// that squad, whoever ordered it last and however long ago: a rule's units, which nobody
	/// has ordered, included (<paramref name="inSquad"/>; SQUADS.md §5.2).</item>
	/// <item>Otherwise a unit nobody ordered (issuer 0: fresh from a queue, or placed), or the
	/// asker ordered, is the asker's.</item>
	/// <item>A unit another computer strategist ordered last is that one's, for as long as it
	/// is the last to have ordered it (<paramref name="issuerIsBot"/>).</item>
	/// <item>A unit a person or a policy ordered is theirs for <paramref name="claimTicks"/>
	/// after the order.</item>
	/// </list>
	/// </summary>
	/// <param name="issuer">The peer that last ordered the unit, 0 for none.</param>
	/// <param name="self">The computer strategist asking.</param>
	/// <param name="issuerIsBot">The issuer is a computer strategist, with no policy on its seat.</param>
	/// <param name="inSquad">The unit is in a roster squad whose owner is a person or a policy other than the asker.</param>
	public static bool IsClaimed(int issuer, int self, uint orderTick, uint tick, int claimTicks, bool issuerIsBot,
		bool inSquad)
	{
		if (inSquad)
		{
			return true;
		}

		if (issuer == 0 || issuer == self)
		{
			return false;
		}

		return issuerIsBot || tick - orderTick < (uint)claimTicks;
	}
}
