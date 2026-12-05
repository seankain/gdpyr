using Gdpyr.Sim;
using Gdpyr.Sim.Htn;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Who has the say over a unit when a computer strategist asks (<see cref="StrategistClaims"/>):
/// each case of docs/HTN_BOTS.md §8 D1, and the squad case of docs/SQUADS.md §5.2.
/// </summary>
public class StrategistClaimsTests
{
	private const int Bot = 0x4000_0001;
	private const int OtherBot = 0x4000_0002;
	private const int Person = 7;
	private const int ClaimTicks = 30 * SimConfig.TickRate;
	private const uint Ordered = 1_000;

	private static bool Claimed(int issuer, uint tick, bool issuerIsBot = false, bool inSquad = false) =>
		StrategistClaims.IsClaimed(issuer, Bot, Ordered, tick, ClaimTicks, issuerIsBot, inSquad);

	[Fact]
	public void AUnitNobodyOrdered_IsTheBots()
	{
		Assert.False(Claimed(0, Ordered));
		Assert.False(Claimed(0, Ordered + (100 * ClaimTicks)));
	}

	[Fact]
	public void AUnitTheBotOrdered_IsTheBots()
	{
		Assert.False(Claimed(Bot, Ordered));
		Assert.False(Claimed(Bot, Ordered, issuerIsBot: true));
	}

	[Fact]
	public void APersonsOrder_ClaimsTheUnitForThirtySeconds_AndNoLonger()
	{
		Assert.True(Claimed(Person, Ordered));
		Assert.True(Claimed(Person, Ordered + ClaimTicks - 1));
		Assert.False(Claimed(Person, Ordered + ClaimTicks));
		Assert.False(Claimed(Person, Ordered + (10 * ClaimTicks)));
	}

	[Fact]
	public void AnotherBotsOrder_ClaimsTheUnitForAsLongAsItIsTheLast()
	{
		Assert.True(Claimed(OtherBot, Ordered, issuerIsBot: true));
		Assert.True(Claimed(OtherBot, Ordered + (100 * ClaimTicks), issuerIsBot: true));
	}

	[Fact]
	public void APolicysOrder_IsAPersons_ThirtySeconds()
	{
		// A seat a policy drives is a bot peer with the policy attached: the caller says not a bot.
		Assert.True(Claimed(OtherBot, Ordered + ClaimTicks - 1, issuerIsBot: false));
		Assert.False(Claimed(OtherBot, Ordered + ClaimTicks, issuerIsBot: false));
	}

	[Fact]
	public void AUnitInAPersonsSquad_IsClaimedForAsLongAsItIsInIt_WhoeverOrderedIt()
	{
		uint later = Ordered + (100 * ClaimTicks);

		// A rule's unit: nobody ordered it, and it went straight into the squad.
		Assert.True(Claimed(0, later, inSquad: true));

		// The person's last order was long ago.
		Assert.True(Claimed(Person, later, inSquad: true));

		// Even one the bot ordered before the unit joined.
		Assert.True(Claimed(Bot, later, inSquad: true));
	}

	[Fact]
	public void WrappedTicks_StillCountFromTheOrder()
	{
		uint ordered = uint.MaxValue - 10;
		Assert.True(StrategistClaims.IsClaimed(Person, Bot, ordered, 5, ClaimTicks, false, false));
		Assert.False(StrategistClaims.IsClaimed(Person, Bot, ordered, (uint)(ClaimTicks - 11) + 5, ClaimTicks,
			false, false));
	}
}
