using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// How many units may hit one player at a time, side-wide (docs/ENGAGEMENT.md §4.2, E-D2): the
/// planner's, on <c>UnitPlanTraits</c>.
/// </summary>
public readonly struct HitTokenTraits
{
	/// <summary>Tokens per player, <i>K</i>.</summary>
	public readonly int PerTarget;

	/// <summary>Tokens per player when a candidate is within <see cref="CloseMeters"/>.</summary>
	public readonly int Close;

	/// <summary>The range inside which <see cref="Close"/> holds rather than <see cref="PerTarget"/>.</summary>
	public readonly float CloseMeters;

	/// <summary>How long a holder keeps its token before a waiting candidate may take it [ticks].</summary>
	public readonly int HoldTicks;

	public HitTokenTraits(int perTarget, int close, float closeMeters, int holdTicks)
	{
		PerTarget = Math.Max(perTarget, 0);
		Close = Math.Max(close, 0);
		CloseMeters = MathF.Max(closeMeters, 0f);
		HoldTicks = Math.Max(holdTicks, 0);
	}

	/// <summary>The tokens one player has, given the nearest of the units that may hold one.</summary>
	public int TokensFor(float nearestMeters) => nearestMeters <= CloseMeters ? Close : PerTarget;
}

/// <summary>
/// How a unit of one kind aims under the token scheme (docs/ENGAGEMENT.md §4.2): the settle
/// and the moving scale of a holder's cone, and the ring a unit without a token aims on. Per
/// kind, on <c>UnitDefinition</c>. A ring of zero is outside the scheme: the sniper and the
/// vehicles (E-D3, E-D8), which aim as they did.
/// </summary>
public readonly struct TokenAimTraits
{
	/// <summary>A holder's cone on its first round at a player newly noticed, as a multiple of its own.</summary>
	public readonly float ColdConeScale;

	/// <summary>How long after that first round the cone takes to fall back to its own [ticks].</summary>
	public readonly int SettleTicks;

	/// <summary>A holder's cone on a tick it walks, as a multiple.</summary>
	public readonly float MovingConeScale;

	/// <summary>The ring's radii across the line of fire, from the chest [m].</summary>
	public readonly float RingInner;

	/// <inheritdoc cref="RingInner"/>
	public readonly float RingOuter;

	/// <summary>How far above the target's feet an aim point on the ring stays at least [m].</summary>
	public readonly float RingFloor;

	/// <summary>How far the offset moves at most from one round of a burst to the next [m].</summary>
	public readonly float RingDrift;

	public TokenAimTraits(float coldConeScale, int settleTicks, float movingConeScale, float ringInner,
		float ringOuter, float ringFloor, float ringDrift)
	{
		ColdConeScale = MathF.Max(coldConeScale, 1f);
		SettleTicks = Math.Max(settleTicks, 0);
		MovingConeScale = MathF.Max(movingConeScale, 1f);
		RingOuter = MathF.Max(ringOuter, 0f);
		RingInner = Math.Clamp(ringInner, 0f, RingOuter);
		RingFloor = MathF.Max(ringFloor, 0f);
		RingDrift = MathF.Max(ringDrift, 0f);
	}

	/// <summary>Whether units of this kind hold tokens and aim on a ring without one.</summary>
	public bool InScheme => RingOuter > 0f;

	/// <summary>Outside the scheme: today's aim.</summary>
	public static TokenAimTraits None => new(1f, 0, 1f, 0f, 0f, 0f, 0f);
}

/// <summary>A unit that may hold a token on a player this tick.</summary>
public struct TokenCandidate
{
	public ushort UnitId;

	/// <summary>The player, as an <see cref="OwnerId"/>.</summary>
	public int TargetOwnerId;

	/// <summary>How far it is from the player [m].</summary>
	public float Meters;

	/// <summary>
	/// The tick it has waited for a token on this player since: when it noticed the player, or
	/// when it last gave a token on them up, whichever is later.
	/// </summary>
	public uint WaitingSinceTick;

	/// <summary>Whether it held a token on this player last tick, and from which tick.</summary>
	public bool Held;

	/// <inheritdoc cref="Held"/>
	public uint HeldFromTick;
}

/// <summary>
/// Hit tokens (docs/ENGAGEMENT.md §4.2): at most <i>K</i> units a player whose rounds may hit
/// them, so that six units at a player are no deadlier than two and hits come from one or
/// two directions at a time. Assigned once a tick over fixed arrays, as
/// <see cref="EscortPlan.Assign"/> is; the engine half keeps who held what.
///
/// A holder keeps its token while it is a candidate. Once it has held it for
/// <see cref="HitTokenTraits.HoldTicks"/>, the token passes to a waiting candidate if there
/// is one: the one that has waited longest, then the nearest, then the lowest id. A free
/// token goes the same way. A unit that gave a token up this tick does not take one back on
/// the same tick by a pass, so tokens go round.
/// </summary>
public static class HitTokens
{
	/// <summary>The most candidates one call considers; the rest hold nothing.</summary>
	public const int Capacity = 256;

	/// <summary>
	/// Which candidates hold a token this tick (<paramref name="holds"/>, by index). Returns
	/// how many do.
	/// </summary>
	public static int Assign(ReadOnlySpan<TokenCandidate> candidates, in HitTokenTraits traits, uint tick,
		Span<bool> holds)
	{
		int n = Math.Min(Math.Min(candidates.Length, holds.Length), Capacity);
		holds.Slice(0, n).Clear();
		Span<int> order = stackalloc int[n];
		Span<bool> gave = stackalloc bool[n];
		for (int i = 0; i < n; i++)
		{
			order[i] = i;
		}

		// By player, then the order a token goes in: insertion sort, as n is a few dozen.
		for (int i = 1; i < n; i++)
		{
			int item = order[i];
			int j = i - 1;
			while (j >= 0 && Before(candidates[item], candidates[order[j]]))
			{
				order[j + 1] = order[j];
				j--;
			}

			order[j + 1] = item;
		}

		int total = 0;
		for (int start = 0; start < n;)
		{
			int player = candidates[order[start]].TargetOwnerId;
			int end = start;
			float nearest = float.MaxValue;
			while (end < n && candidates[order[end]].TargetOwnerId == player)
			{
				nearest = MathF.Min(nearest, candidates[order[end]].Meters);
				end++;
			}

			total += AssignOne(candidates, order.Slice(start, end - start), traits.TokensFor(nearest), traits.HoldTicks,
				tick, holds, gave);
			start = end;
		}

		return total;
	}

	/// <summary>One player's tokens, over its candidates in the order a token goes in.</summary>
	private static int AssignOne(ReadOnlySpan<TokenCandidate> candidates, ReadOnlySpan<int> group, int tokens,
		int holdTicks, uint tick, Span<bool> holds, Span<bool> gave)
	{
		// Last tick's holders keep theirs.
		int count = 0;
		foreach (int i in group)
		{
			if (candidates[i].Held)
			{
				holds[i] = true;
				count++;
			}
		}

		// Fewer tokens than holders (the close range left): the newest give theirs up.
		while (count > tokens)
		{
			int newest = -1;
			foreach (int i in group)
			{
				if (holds[i] && (newest < 0 || candidates[i].HeldFromTick > candidates[newest].HeldFromTick
					|| (candidates[i].HeldFromTick == candidates[newest].HeldFromTick
						&& candidates[i].UnitId > candidates[newest].UnitId)))
				{
					newest = i;
				}
			}

			holds[newest] = false;
			count--;
		}

		// A free token goes to the first waiting.
		while (count < tokens && FirstWaiting(group, holds, gave) is var free && free >= 0)
		{
			holds[free] = true;
			count++;
		}

		// A holder past its hold passes its token to the first waiting, the longest-held first.
		Span<bool> done = stackalloc bool[group.Length];
		while (true)
		{
			int expired = -1;
			for (int g = 0; g < group.Length; g++)
			{
				int i = group[g];
				if (!done[g] && holds[i] && candidates[i].Held && tick - candidates[i].HeldFromTick >= (uint)holdTicks
					&& (expired < 0 || candidates[i].HeldFromTick < candidates[group[expired]].HeldFromTick
						|| (candidates[i].HeldFromTick == candidates[group[expired]].HeldFromTick
							&& candidates[i].UnitId < candidates[group[expired]].UnitId)))
				{
					expired = g;
				}
			}

			if (expired < 0)
			{
				break;
			}

			done[expired] = true;
			int waiting = FirstWaiting(group, holds, gave);
			if (waiting < 0)
			{
				break;
			}

			holds[group[expired]] = false;
			gave[group[expired]] = true;
			holds[waiting] = true;
		}

		return count;
	}

	private static int FirstWaiting(ReadOnlySpan<int> group, ReadOnlySpan<bool> holds, ReadOnlySpan<bool> gave)
	{
		foreach (int i in group)
		{
			if (!holds[i] && !gave[i])
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>By player; then the longest waiting, the nearest, the lowest id.</summary>
	private static bool Before(in TokenCandidate a, in TokenCandidate b)
	{
		if (a.TargetOwnerId != b.TargetOwnerId)
		{
			return a.TargetOwnerId < b.TargetOwnerId;
		}

		if (a.WaitingSinceTick != b.WaitingSinceTick)
		{
			return a.WaitingSinceTick < b.WaitingSinceTick;
		}

		if (a.Meters != b.Meters)
		{
			return a.Meters < b.Meters;
		}

		return a.UnitId < b.UnitId;
	}
}

/// <summary>
/// A holder's cone (docs/ENGAGEMENT.md §4.2): wider on its first round at a player newly
/// noticed, settling to its own over <see cref="TokenAimTraits.SettleTicks"/>, and wider on
/// any tick it walks.
/// </summary>
public static class TokenAim
{
	/// <summary>The speed over the ground above which a unit walks [m/s].</summary>
	public const float WalkingMetersPerSecond = 0.5f;

	/// <param name="awaitingFirstRound">No round yet at the player: the next is the first (<see cref="FireDisciplineState.AwaitingFirstRound"/>).</param>
	/// <param name="firstRoundTick">The tick of the first round at the player (<see cref="FireDisciplineState.FirstRoundTick"/>).</param>
	public static float ConeScale(in TokenAimTraits traits, bool awaitingFirstRound, uint firstRoundTick, uint tick,
		bool walking)
	{
		float settled = awaitingFirstRound ? 0f
			: traits.SettleTicks <= 0 || tick - firstRoundTick >= (uint)traits.SettleTicks ? 1f
			: (tick - firstRoundTick) / (float)traits.SettleTicks;
		float scale = traits.ColdConeScale + ((1f - traits.ColdConeScale) * settled);
		return walking ? scale * traits.MovingConeScale : scale;
	}

	/// <summary>Whether a horizontal speed is walking.</summary>
	public static bool Walking(Vector3 velocity) =>
		(velocity.X * velocity.X) + (velocity.Z * velocity.Z) > WalkingMetersPerSecond * WalkingMetersPerSecond;
}

/// <summary>Where a unit without a token aims, across the line of fire, this burst.</summary>
public struct MissRingState
{
	/// <summary>The burst the offset was drawn for.</summary>
	public uint Burst;

	/// <summary>The offset: across the line of fire, and up [m].</summary>
	public Vector2 Offset;

	/// <summary>Whether <see cref="Offset"/> has been drawn this life.</summary>
	public bool Drawn;
}

/// <summary>
/// The miss ring (docs/ENGAGEMENT.md §4.2): a unit without a hit token aims at the chest
/// moved by an offset on a ring across the line of fire, no lower than a floor above the
/// feet; drawn once a burst and walked a little each round after; then its cone; then the
/// guard (<see cref="Hitbox.Deflect"/>), so that no such round crosses its target's capsule.
/// The guard tests a straight line and a round falls below it, so the capsule it tests has
/// its top raised by the fall (<see cref="Guarded"/>): a round aimed just over a head would
/// otherwise drop into it. Another player in its way is hit as any other.
/// </summary>
public static class MissRing
{
	// Salts of their own, after FireDiscipline's (MaxWeaponDefinitions + 5 to + 8).
	internal const byte RingSalt = SimConfig.MaxWeaponDefinitions + 9;
	internal const byte DriftSalt = SimConfig.MaxWeaponDefinitions + 10;

	/// <summary>How far outside the capsule the guard turns a round [m].</summary>
	public const float GuardClearanceMeters = 0.2f;

	/// <summary>How far past the target the guard checks a round's segment [m].</summary>
	public const float GuardPastMeters = 1f;

	/// <summary>The most bodies <see cref="GuardPlace"/> turns a round off.</summary>
	public const int MaxGuardedBodies = 64;

	/// <summary>
	/// How far over a body a round at a place may pass for <see cref="GuardPlace"/> still to
	/// work out its fall [m]. A rifle round falls this far below its line only beyond about
	/// 190 m.
	/// </summary>
	public const float PlaceNearMeters = 2f;

	/// <summary>
	/// This round's offset: on the first round of <paramref name="burst"/>, drawn over the
	/// ring from the unit and the burst; after it, the last round's moved by a step of at most
	/// <see cref="TokenAimTraits.RingDrift"/>, from the unit and the weapon's round, and put
	/// back onto the ring along its bearing if the step left it. Putting it back onto the
	/// inner circle can lengthen a step by a fraction of a percent at most (the drift is a
	/// tenth of the inner radius).
	/// </summary>
	public static Vector2 Next(ref MissRingState state, in TokenAimTraits traits, int ownerId, uint burst,
		uint shotIndex)
	{
		if (!state.Drawn || state.Burst != burst)
		{
			state.Drawn = true;
			state.Burst = burst;
			state.Offset = Spread.Ring(traits.RingInner, traits.RingOuter, Spread.Seed(ownerId, RingSalt, burst));
			return state.Offset;
		}

		Vector3 drift = Spread.Disc(traits.RingDrift, Spread.Seed(ownerId, DriftSalt, shotIndex));
		state.Offset = IntoRing(state.Offset + new Vector2(drift.X, drift.Z), traits.RingInner, traits.RingOuter);
		return state.Offset;
	}

	/// <summary>
	/// The direction of a round from <paramref name="muzzle"/> at a player whose chest is
	/// <paramref name="chest"/> and whose capsule is <paramref name="capsule"/>: the chest moved
	/// by <paramref name="offset"/> across the line of fire and up, no lower than
	/// <paramref name="floor"/> above <paramref name="feetY"/>; then the cone; then the guard,
	/// which keeps it <see cref="GuardClearanceMeters"/> outside the capsule grown by
	/// <paramref name="grow"/>: the lead's length, so that it is clear of where the player is
	/// now as well as of where the lead puts them; and with its top raised by
	/// <paramref name="drop"/>, how far the round falls below its line by the capsule
	/// (<see cref="DropOver"/>).
	/// </summary>
	public static Vector3 Aim(Vector3 muzzle, Vector3 chest, float feetY, Vector2 offset, float floor,
		in HitCapsule capsule, float grow, float drop, float coneRadians, uint coneSeed)
	{
		Vector3 point = Point(muzzle, chest, feetY, offset, floor);
		Vector3 direction = Spread.Apply((point - muzzle).Normalized(), coneRadians, coneSeed);
		HitCapsule guarded = Guarded(capsule, drop);
		float length = muzzle.DistanceTo(guarded.Center) + MathF.Max(grow, 0f) + GuardPastMeters;
		return Hitbox.Deflect(guarded, muzzle, direction, length, GuardClearanceMeters, grow);
	}

	/// <summary>
	/// A round at a place turned off each of <paramref name="bodies"/> its path would strike, as a
	/// ring round is off its target. A place is a guess at a player — where fire came from,
	/// misjudged along the line to them (docs/TACTICS.md §4.1), or a drill's threat point — so a
	/// round at it goes on into a player behind it or in front of it.
	///
	/// Turned about the vertical through the muzzle, so it keeps its slope. Each body its line
	/// could strike at that slope — within its capsule's height, the top raised by the round's
	/// fall (<see cref="Guarded"/>) — rules out the headings that pass within
	/// <see cref="GuardClearanceMeters"/> of its capsule; the round is turned to the nearer end of
	/// the run of ruled-out headings it is in. Turning it off one body at a time would not do: two
	/// players side by side, with the round between them, would turn it back and forth.
	/// </summary>
	public static Vector3 GuardPlace(Vector3 muzzle, Vector3 direction, ReadOnlySpan<HitCapsule> bodies,
		in ProjectileParams round, float muzzleVelocity)
	{
		float flat = new Vector2(direction.X, direction.Z).Length();
		if (flat < 1e-6f || bodies.Length == 0)
		{
			return direction;
		}

		float heading = MathF.Atan2(direction.Z, direction.X);
		float slope = direction.Y / flat;
		int n = Math.Min(bodies.Length, MaxGuardedBodies);
		Span<float> lo = stackalloc float[n];
		Span<float> hi = stackalloc float[n];
		int count = 0;
		for (int i = 0; i < n; i++)
		{
			HitCapsule body = bodies[i];
			Vector3 centre = body.Center;
			float dx = centre.X - muzzle.X;
			float dz = centre.Z - muzzle.Z;
			float range = MathF.Sqrt((dx * dx) + (dz * dz));
			float want = body.Radius + GuardClearanceMeters;

			// Where the line is at the body's range, at any heading; over or under it by more than
			// the capsule's ends, the slope across its depth and the round's fall can make up.
			float height = muzzle.Y + (slope * range);
			float slack = want + (MathF.Abs(slope) * body.Radius);
			if (height < body.Bottom.Y - slack || height > body.Top.Y + slack + PlaceNearMeters)
			{
				continue;
			}

			// The fall is worked out only for a line that passes over the body, and within
			// PlaceNearMeters of it.
			if (height > body.Top.Y + slack
				&& height > body.Top.Y + DropOver(round, muzzleVelocity, muzzle, body, 0f) + slack)
			{
				continue;
			}

			float bearing = Wrap(MathF.Atan2(dz, dx) - heading);
			float half = range > want ? MathF.Asin(want / range) : MathF.PI * 0.5f;
			lo[count] = bearing - half;
			hi[count] = bearing + half;
			count++;
		}

		// The run of overlapping ruled-out headings the round's own is in.
		float from = 0f;
		float to = 0f;
		bool inside = false;
		for (bool grew = true; grew;)
		{
			grew = false;
			for (int i = 0; i < count; i++)
			{
				bool joins = inside ? lo[i] <= to && hi[i] >= from : lo[i] < 0f && hi[i] > 0f;
				if (joins && (!inside || lo[i] < from || hi[i] > to))
				{
					from = inside ? MathF.Min(from, lo[i]) : lo[i];
					to = inside ? MathF.Max(to, hi[i]) : hi[i];
					inside = true;
					grew = true;
				}
			}
		}

		if (!inside)
		{
			return direction;
		}

		float turn = -from < to ? from : to;
		float cos = MathF.Cos(turn);
		float sin = MathF.Sin(turn);
		return new Vector3((direction.X * cos) - (direction.Z * sin), direction.Y, (direction.X * sin) + (direction.Z * cos));
	}

	/// <summary>An angle wrapped into (-π, π].</summary>
	private static float Wrap(float radians)
	{
		float a = radians % MathF.Tau;
		return a > MathF.PI ? a - MathF.Tau : a <= -MathF.PI ? a + MathF.Tau : a;
	}

	/// <summary>
	/// <paramref name="capsule"/> with its top raised by <paramref name="drop"/>: what a round's
	/// straight line has to clear for its path, which falls by up to that much below the line
	/// by the capsule, to clear the capsule itself.
	/// </summary>
	public static HitCapsule Guarded(in HitCapsule capsule, float drop) =>
		new(capsule.Bottom, capsule.Top + new Vector3(0f, MathF.Max(drop, 0f), 0f), capsule.Radius);

	/// <summary>
	/// How far <paramref name="round"/>, fired at <paramref name="muzzleVelocity"/> from
	/// <paramref name="muzzle"/>, has fallen below its line by the far side of
	/// <paramref name="capsule"/> grown by <paramref name="grow"/>: by the integrator every peer
	/// flies it by (<see cref="KitReadouts.DropAt"/>), for a level shot. Zero for a round that
	/// does not get that far, which cannot hit it.
	/// </summary>
	public static float DropOver(in ProjectileParams round, float muzzleVelocity, Vector3 muzzle,
		in HitCapsule capsule, float grow)
	{
		Vector3 centre = capsule.Center;
		float range = new Vector2(centre.X - muzzle.X, centre.Z - muzzle.Z).Length() + capsule.Radius
			+ MathF.Max(grow, 0f);
		float drop = KitReadouts.DropAt(round, muzzleVelocity, range);
		return float.IsFinite(drop) ? MathF.Max(drop, 0f) : 0f;
	}

	/// <summary>
	/// The aim point: <paramref name="chest"/> moved by <paramref name="offset"/> across the
	/// line of fire from <paramref name="muzzle"/> (horizontal) and up, no lower than
	/// <paramref name="floor"/> above <paramref name="feetY"/>.
	/// </summary>
	public static Vector3 Point(Vector3 muzzle, Vector3 chest, float feetY, Vector2 offset, float floor)
	{
		Vector3 flat = new(chest.X - muzzle.X, 0f, chest.Z - muzzle.Z);
		Vector3 across = flat.LengthSquared() > 1e-6f ? new Vector3(-flat.Z, 0f, flat.X).Normalized() : Vector3.Right;
		Vector3 point = chest + (across * offset.X) + (Vector3.Up * offset.Y);
		point.Y = MathF.Max(point.Y, feetY + floor);
		return point;
	}

	/// <summary>An offset moved onto the ring along its own bearing: out to the inner radius, in to the outer.</summary>
	public static Vector2 IntoRing(Vector2 offset, float inner, float outer)
	{
		float r = offset.Length();
		if (r < 1e-6f)
		{
			return new Vector2(inner, 0f);
		}

		float clamped = Math.Clamp(r, inner, outer);
		return clamped == r ? offset : offset * (clamped / r);
	}
}
