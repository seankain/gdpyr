using System;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// Hit tokens (docs/ENGAGEMENT.md §4.2), the engine half: once a tick, after the escorts and
/// before any unit moves, every planning unit of a kind in the scheme that fought a player last
/// tick — engaging, with rounds, standing — is handed to <see cref="HitTokens.Assign"/>, and who
/// holds a token is written onto each unit as <see cref="Unit.HitTokenOwnerId"/>.
/// <see cref="ServerFire"/> reads it: a holder aims as before, with its cone's settle; a unit
/// without one aims on the miss ring; and a round at a place is turned off every ground player
/// whose token the unit does not hold. Under <c>--unit-pacing on</c> only.
/// </summary>
public partial class UnitManager
{
	private readonly TokenCandidate[] _tokenCandidates = new TokenCandidate[SimConfig.MaxUnits];
	private readonly Unit[] _tokenUnits = new Unit[SimConfig.MaxUnits];
	private readonly bool[] _tokenHolds = new bool[SimConfig.MaxUnits];

	/// <summary>Who holds a hit token on whom this tick, from last tick's targets.</summary>
	private void AssignHitTokens(uint tick)
	{
		if (!PacesFire)
		{
			return;
		}

		CombatManager combat = CombatManager.Instance;
		int n = 0;
		for (int i = 0; i < _ordered.Count; i++)
		{
			Unit unit = _ordered[i];
			if (n >= _tokenCandidates.Length || !TokenCandidateOf(unit, combat, out float meters))
			{
				ReleaseHitToken(unit, tick);
				continue;
			}

			// Its target changed: the token on the last one goes.
			if (unit.HitTokenOwnerId != unit.TargetOwnerId)
			{
				ReleaseHitToken(unit, tick);
			}

			_tokenUnits[n] = unit;
			_tokenCandidates[n++] = new TokenCandidate
			{
				UnitId = unit.UnitId,
				TargetOwnerId = unit.TargetOwnerId,
				Meters = meters,
				WaitingSinceTick = WaitingSince(unit, tick),
				Held = unit.HitTokenOwnerId != 0,
				HeldFromTick = unit.HitTokenFromTick,
			};
		}

		if (n == 0)
		{
			return;
		}

		HitTokens.Assign(_tokenCandidates.AsSpan(0, n), _planning.Traits.Tokens, tick, _tokenHolds);
		for (int i = 0; i < n; i++)
		{
			Unit unit = _tokenUnits[i];
			if (!_tokenHolds[i])
			{
				ReleaseHitToken(unit, tick);
				continue;
			}

			if (_tokenCandidates[i].Held)
			{
				continue;
			}

			unit.HitTokenOwnerId = _tokenCandidates[i].TargetOwnerId;
			unit.HitTokenFromTick = tick;
		}

		// Each token given, with how many hold one on that player now: counted off the units,
		// not taken from the assignment, so a claim on it checks the assignment.
		for (int i = 0; i < n; i++)
		{
			if (!_tokenHolds[i] || _tokenCandidates[i].Held)
			{
				continue;
			}

			Unit unit = _tokenUnits[i];
			AgentEventBus.Emit(AgentEventKind.HitToken, tick, unit.UnitId, unit.DefinitionId,
				OwnerId.PeerOf(unit.HitTokenOwnerId), HitTokenHolders(unit.HitTokenOwnerId), _tokenCandidates[i].Meters,
				(tick - _tokenCandidates[i].WaitingSinceTick) * SimConfig.TickDelta, d: TokenTaken);
		}
	}

	/// <summary>How many units hold a hit token on <paramref name="playerOwnerId"/>.</summary>
	private int HitTokenHolders(int playerOwnerId)
	{
		int holders = 0;
		for (int j = 0; j < _ordered.Count; j++)
		{
			holders += _ordered[j].HitTokenOwnerId == playerOwnerId ? 1 : 0;
		}

		return holders;
	}

	/// <summary>
	/// Whether a unit may hold a token on its target this tick (§4.2): a planning unit of a kind
	/// in the scheme, on the field, engaging a live player with rounds left, and standing. A unit
	/// crouched between bursts by the cover rhythm is one too (§4.3): it is still in the fight,
	/// and keeps its target; one crouched for anything else is not.
	/// </summary>
	private static bool TokenCandidateOf(Unit unit, CombatManager combat, out float meters)
	{
		meters = 0f;
		if (unit.Plan == null || !unit.IsOnField || !unit.AimTraits.InScheme || unit.State != UnitStateId.Engaging
			|| !unit.HasRounds || (unit.Posture != UnitPosture.Standing && !unit.RhythmDown)
			|| !OwnerId.IsPeer(unit.TargetOwnerId))
		{
			return false;
		}

		PlayerCombat target = combat?.Find(OwnerId.PeerOf(unit.TargetOwnerId));
		if (target?.Character == null || !target.IsAlive)
		{
			return false;
		}

		meters = unit.EyePosition.DistanceTo(target.Character.Hitbox.Center);
		return true;
	}

	/// <summary>
	/// Since when a unit has waited for a token on its target: when it noticed them
	/// (<see cref="FireDisciplineState.NoticedTick"/>), or when it last gave one on them up,
	/// whichever is later.
	/// </summary>
	private static uint WaitingSince(Unit unit, uint tick)
	{
		uint since = unit.Discipline.HasPlayer && unit.Discipline.LastPlayerOwnerId == unit.TargetOwnerId
			? unit.Discipline.NoticedTick
			: tick;
		if (unit.HitTokenReleasedOwnerId == unit.TargetOwnerId && unit.HitTokenReleasedTick > since)
		{
			since = unit.HitTokenReleasedTick;
		}

		return Math.Min(since, tick);
	}

	/// <summary>A unit gives its token up, and says so on the stream, so a trace shows who held one when.</summary>
	private void ReleaseHitToken(Unit unit, uint tick)
	{
		if (unit.HitTokenOwnerId == 0)
		{
			return;
		}

		int player = unit.HitTokenOwnerId;
		unit.HitTokenReleasedOwnerId = player;
		unit.HitTokenReleasedTick = tick;
		unit.HitTokenOwnerId = 0;
		AgentEventBus.Emit(AgentEventKind.HitToken, tick, unit.UnitId, unit.DefinitionId, OwnerId.PeerOf(player),
			HitTokenHolders(player), -1f, 0f, d: TokenGivenUp);
	}

	/// <summary>
	/// A unit's bullet hit a ground player (§4.2). From a planning unit of a kind in the scheme,
	/// under the switch, that held no token on them — nor gave one on them up within <see cref="TokenFlightTicks"/>, the
	/// round's flight — it is said on the stream (<c>hit_token</c>, act 2), so a scenario can claim
	/// there are none. Called from the pacing counters, which see every unit round's hit.
	/// </summary>
	public void NoteTokenlessHit(int ownerId, PlayerCombat player, uint tick)
	{
		if (!PacesFire || !OwnerId.IsUnit(ownerId) || Find(OwnerId.UnitOf(ownerId)) is not { } unit || unit.Plan == null
			|| !unit.AimTraits.InScheme)
		{
			return;
		}

		int owner = OwnerId.ForPeer(player.PeerId);
		if (unit.HitTokenOwnerId == owner
			|| (unit.HitTokenReleasedOwnerId == owner && tick - unit.HitTokenReleasedTick <= TokenFlightTicks))
		{
			return;
		}

		float meters = player.Character != null ? unit.EyePosition.DistanceTo(player.Character.Hitbox.Center) : -1f;
		AgentEventBus.Emit(AgentEventKind.HitToken, tick, unit.UnitId, unit.DefinitionId, player.PeerId,
			HitTokenHolders(owner), meters, 0f, d: TokenlessHit);
	}

	/// <summary>The longest a rifle round is in the air inside a unit's engage range [ticks]: a token given up in it still counts.</summary>
	public const int TokenFlightTicks = 10;

	/// <summary><c>hit_token</c>'s act: a token taken, one given up, a hit without one.</summary>
	public const int TokenTaken = 1;

	/// <inheritdoc cref="TokenTaken"/>
	public const int TokenGivenUp = 0;

	/// <inheritdoc cref="TokenTaken"/>
	public const int TokenlessHit = 2;

	/// <summary>
	/// Where a planning unit of a kind in the scheme sends a round at a player (§4.2): a holder
	/// along its aim, its cone scaled by the settle and by walking; any other on the miss ring,
	/// guarded off the player's capsule where the lead puts it. A round at a place is aimed as
	/// before and guarded off every living ground player whose token the unit does not hold
	/// (<see cref="MissRing.GuardPlace"/>). Null for a unit outside the scheme, and for a target
	/// that is gone.
	/// </summary>
	private static Vector3? TokenAimOf(Unit unit, CombatManager combat, uint tick, int owner, Vector3 muzzle,
		Vector3 aim, Vector3 lead, Vector3 targetPoint, in ProjectileStats round, float cone, uint coneSeed)
	{
		if (!unit.AimTraits.InScheme)
		{
			return null;
		}

		if (!OwnerId.IsPeer(unit.TargetOwnerId))
		{
			Span<HitCapsule> bodies = stackalloc HitCapsule[MissRing.MaxGuardedBodies];
			int count = 0;
			for (int i = 0; i < combat.PlayerCount && count < bodies.Length; i++)
			{
				PlayerCombat player = combat.PlayerAt(i);
				if (player?.Character != null && player.IsAlive && player.Team == Team.GroundForce
					&& unit.HitTokenOwnerId != OwnerId.ForPeer(player.PeerId))
				{
					bodies[count++] = player.Character.Hitbox;
				}
			}

			return MissRing.GuardPlace(muzzle, Spread.Apply(aim, cone, coneSeed), bodies[..count], round.Physics,
				round.MuzzleVelocity);
		}

		PlayerCombat target = combat.Find(OwnerId.PeerOf(unit.TargetOwnerId));
		if (target?.Character == null)
		{
			return null;
		}

		TokenAimTraits traits = unit.AimTraits;
		if (unit.HitTokenOwnerId == unit.TargetOwnerId)
		{
			float scale = TokenAim.ConeScale(traits, unit.Discipline.AwaitingFirstRound, unit.Discipline.FirstRoundTick,
				tick, TokenAim.Walking(unit.Velocity));
			return Spread.Apply(aim, cone * scale, coneSeed);
		}

		// The ring about the chest where the lead puts it, and the guard against the capsule
		// there, grown by the lead so a round is clear of where the player is now as well.
		HitCapsule body = target.Character.Hitbox;
		Vector3 led = lead - targetPoint;
		var capsule = new HitCapsule(body.Bottom + led, body.Top + led, body.Radius);
		float grow = new Vector2(led.X, led.Z).Length();
		Vector2 offset = MissRing.Next(ref unit.Ring, traits, owner, unit.Discipline.BurstIndex, unit.Weapon.ShotIndex);
		return MissRing.Aim(muzzle, capsule.Center, capsule.Bottom.Y - capsule.Radius, offset, traits.RingFloor,
			capsule, grow, MissRing.DropOver(round.Physics, round.MuzzleVelocity, muzzle, capsule, grow), cone, coneSeed);
	}
}
