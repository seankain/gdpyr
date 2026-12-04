using System;

namespace Gdpyr.Sim;

/// <summary>
/// How one kind of unit paces its trigger (docs/ENGAGEMENT.md §4.1, §4.6): bursts of
/// <see cref="BurstRoundsMin"/>–<see cref="BurstRoundsMax"/> rounds with a pause of
/// <see cref="PauseTicksMin"/>–<see cref="PauseTicksMax"/> between them; a reaction of
/// <see cref="ReactionTicksMin"/>–<see cref="ReactionTicksMax"/> before the first burst at a
/// player it has newly seen; and a delay of <see cref="FireReactionTicksMin"/>–
/// <see cref="FireReactionTicksMax"/> before it feels a round that came near it.
///
/// Zero is today's trigger in each part: no bursts hold it down for as long as there is
/// something to fire at, no reaction fires on the tick a target is seen, and no delay feels
/// fire on the tick it comes. A <c>UnitDefinition</c> that says nothing gets all three.
/// </summary>
public readonly struct FireDisciplineTraits
{
	/// <summary>How long a target may be gone before it is a new one again [ticks]: 2 s.</summary>
	public const int DefaultLostTicks = 2 * SimConfig.TickRate;

	public readonly int BurstRoundsMin;
	public readonly int BurstRoundsMax;
	public readonly int PauseTicksMin;
	public readonly int PauseTicksMax;
	public readonly int ReactionTicksMin;
	public readonly int ReactionTicksMax;
	public readonly int FireReactionTicksMin;
	public readonly int FireReactionTicksMax;

	/// <summary>
	/// How long a player may go unseen before seeing them again starts a new reaction
	/// [ticks]: a target a unit loses behind a wall for a moment is the same target, one it
	/// has not had for longer is noticed afresh.
	/// </summary>
	public readonly int LostTicks;

	/// <summary>
	/// How long a unit that was down behind a low wall through its pause stands before its
	/// next burst [ticks] (docs/ENGAGEMENT.md §4.3, the cover rhythm): the player sees it come
	/// up before it fires. Zero rises and fires on one tick.
	/// </summary>
	public readonly int RiseTicks;

	public FireDisciplineTraits(int burstRoundsMin, int burstRoundsMax, int pauseTicksMin, int pauseTicksMax,
		int reactionTicksMin, int reactionTicksMax, int fireReactionTicksMin = 0, int fireReactionTicksMax = 0,
		int lostTicks = DefaultLostTicks, int riseTicks = 0)
	{
		BurstRoundsMax = Math.Max(burstRoundsMax, 0);
		BurstRoundsMin = Math.Clamp(burstRoundsMin, BurstRoundsMax > 0 ? 1 : 0, BurstRoundsMax);
		PauseTicksMax = Math.Max(pauseTicksMax, 0);
		PauseTicksMin = Math.Clamp(pauseTicksMin, 0, PauseTicksMax);
		ReactionTicksMax = Math.Max(reactionTicksMax, 0);
		ReactionTicksMin = Math.Clamp(reactionTicksMin, 0, ReactionTicksMax);
		FireReactionTicksMax = Math.Max(fireReactionTicksMax, 0);
		FireReactionTicksMin = Math.Clamp(fireReactionTicksMin, 0, FireReactionTicksMax);
		LostTicks = Math.Max(lostTicks, 0);
		RiseTicks = Math.Max(riseTicks, 0);
	}

	/// <summary>It fires in bursts: a burst of at least one round.</summary>
	public bool Bursts => BurstRoundsMax > 0;

	/// <summary>It takes a moment to open fire on a player it has newly seen.</summary>
	public bool Reacts => ReactionTicksMax > 0;

	/// <summary>It takes a moment to feel a round that came near it.</summary>
	public bool ReactsToFire => FireReactionTicksMax > 0;

	/// <summary>It stands a moment before a burst after a pause it was down for (§4.3).</summary>
	public bool Rises => RiseTicks > 0;

	/// <summary>Today's trigger: no bursts, no reaction, no delay.</summary>
	public static FireDisciplineTraits None => default;
}

/// <summary>Where a unit is in its discipline.</summary>
public enum FirePhase : byte
{
	/// <summary>Free to start a burst the moment it has something to fire at.</summary>
	Ready = 0,

	/// <summary>Has newly seen a player and has not opened fire yet.</summary>
	Reacting = 1,

	/// <summary>Holding the trigger, with <see cref="FireDisciplineState.RoundsLeft"/> to go.</summary>
	Burst = 2,

	/// <summary>Between bursts, until <see cref="FireDisciplineState.PhaseEndTick"/>.</summary>
	Pause = 3,

	/// <summary>
	/// Up from a pause it spent down behind a low wall (docs/ENGAGEMENT.md §4.3): standing,
	/// not firing, until <see cref="FireDisciplineState.PhaseEndTick"/>.
	/// </summary>
	Rising = 4,
}

/// <summary>What the discipline asks of the weapon this tick.</summary>
public enum FireCall : byte
{
	Hold = 0,
	Fire = 1,

	/// <summary>Not firing, and the magazine is too low for the next burst: reload now, inside the pause.</summary>
	Reload = 2,
}

/// <summary>One unit's discipline, server-side, for its life. Default is ready, having seen nobody.</summary>
public struct FireDisciplineState
{
	public FirePhase Phase;

	/// <summary>Rounds still to fire in this burst.</summary>
	public int RoundsLeft;

	/// <summary>The tick the reaction or the pause ends.</summary>
	public uint PhaseEndTick;

	/// <summary>Bursts it has finished this life: with the unit, the seed of the next burst's length and pause.</summary>
	public uint BurstIndex;

	/// <summary>What it last had to fire at, as an <see cref="OwnerId"/>; 0 for a place.</summary>
	public int TargetOwnerId;

	/// <summary>The last player it had to fire at, and the last tick it did.</summary>
	public int LastPlayerOwnerId;

	/// <inheritdoc cref="LastPlayerOwnerId"/>
	public uint LastPlayerTick;

	/// <summary>Whether it has had a player to fire at this life, so <see cref="LastPlayerTick"/> means something.</summary>
	public bool HasPlayer;

	/// <summary>The tick it noticed <see cref="LastPlayerOwnerId"/> afresh: how long it has had them (§4.2's tokens).</summary>
	public uint NoticedTick;

	/// <summary>
	/// It has noticed a player afresh and fired no round at them yet: the next is its first,
	/// at the cold cone (docs/ENGAGEMENT.md §4.2's settle).
	/// </summary>
	public bool AwaitingFirstRound;

	/// <summary>The tick of its first round at the player it last noticed afresh, which the settle runs from.</summary>
	public uint FirstRoundTick;
}

/// <summary>
/// Fire discipline (docs/ENGAGEMENT.md §4.1, §4.6), as pure functions over a
/// <see cref="FireDisciplineState"/>, in the way <see cref="Suppression"/> is over its
/// memory. The engine asks <see cref="Step"/> every tick before it steps the weapon,
/// pulls the trigger only on <see cref="FireCall.Fire"/>, and tells
/// <see cref="Shot"/> each round that leaves.
///
/// A burst starts when the unit is ready and has something to fire at, and ends at its
/// count, when the magazine runs dry, or when the target goes — out of sight, or another
/// one taken; the pause starts when it ends. A player newly seen — another than the last
/// it fired at, or the same one after <see cref="FireDisciplineTraits.LostTicks"/> without
/// them — starts a reaction before the first burst at them, or lengthens the pause it falls
/// in. A place to fire at (owner 0) bursts the same and has no reaction: the unit already
/// knows where it fires. So a gunner that keeps firing where a player went to ground and
/// sees them again within the gap does not notice them afresh.
///
/// Seeded, not random (§3 rule 3): a burst's length and the pause after it from the
/// unit and the burst's index; a reaction from the unit and the tick it saw the player;
/// a delay in feeling fire from the unit and the tick the fire's window opened. So a
/// scenario replays the same and the debugger can say why a unit paused.
/// </summary>
public static class FireDiscipline
{
	// Salts of their own, after the weapons' ids and the bots' (BotBrain, BotPilot,
	// GroundCoordinator use MaxWeaponDefinitions + 1 to + 4).
	internal const byte BurstSalt = SimConfig.MaxWeaponDefinitions + 5;
	internal const byte PauseSalt = SimConfig.MaxWeaponDefinitions + 6;
	internal const byte ReactionSalt = SimConfig.MaxWeaponDefinitions + 7;
	internal const byte FireReactionSalt = SimConfig.MaxWeaponDefinitions + 8;

	/// <summary>
	/// One tick: whether to hold the trigger, pull it, or reload.
	/// </summary>
	/// <param name="wantsFire">It has something to fire at and would pull the trigger today.</param>
	/// <param name="targetOwnerId">What, as an <see cref="OwnerId"/>; 0 for a place.</param>
	/// <param name="magazine">Rounds in its magazine.</param>
	/// <param name="carried">Rounds it carries in all, the magazine's included; <see cref="int.MaxValue"/> for no limit.</param>
	/// <param name="rhythm">
	/// It keeps the cover rhythm this tick (§4.3): down behind a low wall through the pause, so
	/// a pause that ends is followed by <see cref="FireDisciplineTraits.RiseTicks"/> standing.
	/// </param>
	public static FireCall Step(ref FireDisciplineState state, in FireDisciplineTraits traits, int ownerId, uint tick,
		bool wantsFire, int targetOwnerId, int magazine, int carried, bool rhythm = false)
	{
		if (wantsFire)
		{
			Want(ref state, traits, ownerId, tick, targetOwnerId);
		}
		else if (state.Phase == FirePhase.Burst)
		{
			// The target went: the burst ends here.
			Pause(ref state, traits, ownerId, tick);
		}

		// Up from a pause spent down: it stands before it fires.
		if (state.Phase == FirePhase.Pause && tick >= state.PhaseEndTick && rhythm && traits.Rises)
		{
			state.Phase = FirePhase.Rising;
			state.PhaseEndTick = tick + (uint)traits.RiseTicks;
		}

		if (state.Phase is FirePhase.Reacting or FirePhase.Pause or FirePhase.Rising && tick >= state.PhaseEndTick)
		{
			state.Phase = FirePhase.Ready;
		}

		if (state.Phase is FirePhase.Reacting or FirePhase.Pause or FirePhase.Rising)
		{
			return ReloadsNow(traits, magazine, carried) ? FireCall.Reload : FireCall.Hold;
		}

		if (!wantsFire)
		{
			return FireCall.Hold;
		}

		if (state.Phase == FirePhase.Ready && traits.Bursts)
		{
			state.Phase = FirePhase.Burst;
			state.RoundsLeft = Draw(traits.BurstRoundsMin, traits.BurstRoundsMax,
				Spread.Seed(ownerId, BurstSalt, state.BurstIndex));
		}

		return FireCall.Fire;
	}

	/// <summary>
	/// A round left the muzzle. The burst ends at its count, or with the magazine
	/// (<paramref name="magazineAfter"/>, what is left in it): an empty one is reloaded in
	/// the pause, not mid-burst. The first round at a player newly noticed starts the settle
	/// (<see cref="FireDisciplineState.FirstRoundTick"/>).
	/// </summary>
	public static void Shot(ref FireDisciplineState state, in FireDisciplineTraits traits, int ownerId, uint tick,
		int magazineAfter)
	{
		// The settle runs from the first round at a player newly noticed (§4.2).
		if (state.AwaitingFirstRound && OwnerId.IsPeer(state.TargetOwnerId))
		{
			state.AwaitingFirstRound = false;
			state.FirstRoundTick = tick;
		}

		if (state.Phase != FirePhase.Burst)
		{
			return;
		}

		state.RoundsLeft--;
		if (state.RoundsLeft <= 0 || magazineAfter <= 0)
		{
			Pause(ref state, traits, ownerId, tick);
		}
	}

	/// <summary>
	/// How long after the first round of a window of fire (<see cref="FireMemory"/>) a
	/// unit feels it [ticks] (§4.6): units near-missed by one round flinch one after
	/// another, not on its tick.
	/// </summary>
	public static int FireReactionTicks(in FireDisciplineTraits traits, int ownerId, uint windowFirstTick) =>
		traits.ReactsToFire
			? Draw(traits.FireReactionTicksMin, traits.FireReactionTicksMax,
				Spread.Seed(ownerId, FireReactionSalt, windowFirstTick))
			: 0;

	/// <summary>
	/// Whether a unit has felt the fire of a window that opened at
	/// <paramref name="windowFirstTick"/> by <paramref name="tick"/>.
	/// </summary>
	public static bool FeelsFire(in FireDisciplineTraits traits, int ownerId, uint windowFirstTick, uint tick) =>
		tick >= windowFirstTick && tick - windowFirstTick >= (uint)FireReactionTicks(traits, ownerId, windowFirstTick);

	/// <summary>
	/// In a pause that has not ended (§4.3): a unit keeping the cover rhythm is down behind
	/// its low wall through it, and stands when it ends.
	/// </summary>
	public static bool Down(in FireDisciplineState state, uint tick) =>
		state.Phase == FirePhase.Pause && tick < state.PhaseEndTick;

	/// <summary>
	/// Whether a unit keeps its target without looking (§4.3): it was down behind its wall by
	/// the cover rhythm (<paramref name="down"/>, last tick's) and the pause has not ended. A
	/// crouched eye does not see over the wall it hides behind; a scan from it would lose the
	/// target and end the fight from cover in every pause (docs/TACTICS.md §5.3's loop).
	/// </summary>
	public static bool KeepsTarget(bool down, in FireDisciplineState state, uint tick) => down && Down(state, tick);

	/// <summary>An integer uniformly in [<paramref name="min"/>, <paramref name="max"/>], from the seed.</summary>
	internal static int Draw(int min, int max, uint seed)
	{
		if (max <= min)
		{
			return min;
		}

		int span = max - min + 1;
		return min + Math.Min((int)(Spread.Unit(seed) * span), span - 1);
	}

	/// <summary>Has something to fire at this tick: a player newly seen starts a reaction.</summary>
	private static void Want(ref FireDisciplineState state, in FireDisciplineTraits traits, int ownerId, uint tick,
		int targetOwnerId)
	{
		// Another target: a burst at the last one ends.
		if (state.TargetOwnerId != targetOwnerId && state.Phase == FirePhase.Burst)
		{
			Pause(ref state, traits, ownerId, tick);
		}

		state.TargetOwnerId = targetOwnerId;
		if (!OwnerId.IsPeer(targetOwnerId))
		{
			return;
		}

		bool noticed = state.HasPlayer && state.LastPlayerOwnerId == targetOwnerId
			&& tick - state.LastPlayerTick <= (uint)traits.LostTicks;
		state.HasPlayer = true;
		state.LastPlayerOwnerId = targetOwnerId;
		state.LastPlayerTick = tick;
		if (!noticed)
		{
			state.NoticedTick = tick;
			state.AwaitingFirstRound = true;
		}

		if (noticed || !traits.Reacts)
		{
			return;
		}

		uint reacted = tick + (uint)Draw(traits.ReactionTicksMin, traits.ReactionTicksMax,
			Spread.Seed(ownerId, ReactionSalt, tick));
		bool pausing = state.Phase is FirePhase.Pause or FirePhase.Reacting or FirePhase.Rising
			&& state.PhaseEndTick > reacted;
		state.PhaseEndTick = pausing ? state.PhaseEndTick : reacted;
		state.Phase = state.Phase is FirePhase.Pause or FirePhase.Rising && pausing ? state.Phase : FirePhase.Reacting;
	}

	/// <summary>The burst is over: a seeded pause, and the next burst's index.</summary>
	private static void Pause(ref FireDisciplineState state, in FireDisciplineTraits traits, int ownerId, uint tick)
	{
		state.Phase = FirePhase.Pause;
		state.RoundsLeft = 0;
		state.PhaseEndTick = tick + (uint)Draw(traits.PauseTicksMin, traits.PauseTicksMax,
			Spread.Seed(ownerId, PauseSalt, state.BurstIndex));
		state.BurstIndex++;
	}

	/// <summary>
	/// Reload in the pause when the magazine is short of the shortest burst and a reload
	/// would bring more rounds into it than it has.
	/// </summary>
	private static bool ReloadsNow(in FireDisciplineTraits traits, int magazine, int carried) =>
		traits.Bursts && magazine < traits.BurstRoundsMin && carried > magazine;
}
