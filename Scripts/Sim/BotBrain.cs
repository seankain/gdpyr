using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// How good a computer player is at its job, and how it behaves while doing it
/// (docs/IMPLEMENTATION_PLAN.md §M3.5).
///
/// Every number here is a playtest knob rather than a constant of the simulation:
/// what a bot is *for* is giving one person something to shoot at, and "are the
/// bots too good" is the first thing anyone will say out loud.
/// </summary>
public readonly struct BotTraits
{
	/// <summary>How fast it can swing its aim [rad/s]. The main difficulty dial.</summary>
	public readonly float TurnRateRadians;

	/// <summary>
	/// Half-angle of the error cone its aim sits inside [rad]. Applied to the *look*
	/// direction rather than to the shot, so a bot misses the way a player does:
	/// by being pointed slightly wrong for a while, not by a round leaving in a
	/// direction it was never aimed in.
	/// </summary>
	public readonly float AimConeRadians;

	/// <summary>Ticks between re-rolls of that error. Longer means smoother, and easier to dodge.</summary>
	public readonly int AimJitterTicks;

	/// <summary>Ticks between acquiring a target and being willing to shoot at it.</summary>
	public readonly int ReactionTicks;

	/// <summary>It will not open fire past this [m], whatever its weapon could reach.</summary>
	public readonly float EngageRangeMeters;

	/// <summary>Closes to about here, then holds and strafes rather than walking into the muzzle [m].</summary>
	public readonly float PreferredRangeMeters;

	/// <summary>How far it notices an enemy [m]. A ground bot's own eyes, not the side's (docs/NETCODE.md §9).</summary>
	public readonly float SensorRadiusMeters;

	/// <summary>How close its aim must be to the target before it pulls the trigger [rad].</summary>
	public readonly float FireAngleRadians;

	/// <summary>Ticks a strafe runs before it can reverse.</summary>
	public readonly int StrafePeriodTicks;

	/// <summary>
	/// How much of its own kick it pulls down against, 0 to 1 (docs/LOADOUT_V2.md §8, D69 (a)):
	/// it aims at the target less this share of the kick the next round leaves with, so each
	/// shot leaves <c>kick × (1 − skill)</c> off for every kick before it — a bot climbs as a
	/// person does, less when skilled.
	/// </summary>
	public readonly float RecoilSkill;

	public BotTraits(float turnRateRadians, float aimConeRadians, int aimJitterTicks, int reactionTicks,
		float engageRangeMeters, float preferredRangeMeters, float sensorRadiusMeters, float fireAngleRadians,
		int strafePeriodTicks, float recoilSkill = DefaultRecoilSkill)
	{
		RecoilSkill = Math.Clamp(recoilSkill, 0f, 1f);
		TurnRateRadians = MathF.Max(turnRateRadians, 0.01f);
		AimConeRadians = MathF.Max(aimConeRadians, 0f);
		AimJitterTicks = Math.Max(aimJitterTicks, 1);
		ReactionTicks = Math.Max(reactionTicks, 0);
		EngageRangeMeters = MathF.Max(engageRangeMeters, 0f);
		PreferredRangeMeters = MathF.Max(preferredRangeMeters, 0f);
		SensorRadiusMeters = MathF.Max(sensorRadiusMeters, 0f);
		FireAngleRadians = MathF.Max(fireAngleRadians, 0f);
		StrafePeriodTicks = Math.Max(strafePeriodTicks, 1);
	}

	/// <summary>
	/// <see cref="RecoilSkill"/> of the profile M3.5 ships: half its climb taken out, as
	/// mediocre as the rest of it. Ten rounds of the default build held in auto leave a
	/// bot 1.35° high rather than 2.7° (LOADOUT_V2 §4.5), under half its 3° aim error.
	/// </summary>
	public const float DefaultRecoilSkill = 0.5f;

	/// <summary>
	/// The one profile M3.5 ships. Deliberately mediocre: it turns at about half the
	/// rate a mouse does, takes a fifth of a second to react, holds its aim three
	/// degrees off centre — which at the infantry's 40 m engagement range is two
	/// metres of miss, so a bot is a threat in a group and an annoyance alone — and
	/// takes out half its own kick.
	/// </summary>
	public static BotTraits Default => new(
		turnRateRadians: 4.5f,
		aimConeRadians: Spread.ConeFromDegrees(3f),
		aimJitterTicks: 20,
		reactionTicks: 12,
		engageRangeMeters: 70f,
		preferredRangeMeters: 25f,
		sensorRadiusMeters: 80f,
		fireAngleRadians: Spread.ConeFromDegrees(6f),
		strafePeriodTicks: 45,
		recoilSkill: DefaultRecoilSkill);
}

/// <summary>
/// Everything a bot is allowed to know about one tick. Assembled by the pilot,
/// which is the half that is allowed to touch the engine.
/// </summary>
public readonly struct BotSituation
{
	public readonly bool Alive;

	/// <summary>Where it is looking now, as the last simulated frame left it.</summary>
	public readonly float Yaw;
	public readonly float Pitch;

	/// <summary>Horizontal speed [m/s]. Only the sprint decision reads it (see <see cref="BotBrain.Frame"/>).</summary>
	public readonly float Speed;

	public readonly bool HasTarget;

	/// <summary>Unit vector from the eye to where the target will be when the round arrives.</summary>
	public readonly Vector3 AimDirection;

	public readonly float TargetDistance;

	/// <summary>False when the shot is blocked — by the world, or by somebody on its own side.</summary>
	public readonly bool TargetVisible;

	/// <summary>Ticks this target has been held for, against <see cref="BotTraits.ReactionTicks"/>.</summary>
	public readonly int TicksOnTarget;

	public readonly bool HasDestination;

	/// <summary>Unit vector, world space, towards wherever it is walking.</summary>
	public readonly Vector3 MoveDirection;

	public readonly float DestinationDistance;

	/// <summary>Set by the pilot when the character has stopped making progress.</summary>
	public readonly bool Stuck;

	/// <summary>True when the magazine is worth topping up between fights.</summary>
	public readonly bool NeedsReload;

	/// <summary>
	/// True for a weapon that fires once per pull of the trigger — the DMR and the
	/// launcher (<see cref="FireMode.Semi"/>, <see cref="FireMode.Single"/>). A bot
	/// holding one has to let go between shots, as a player does.
	/// </summary>
	public readonly bool SemiAutomatic;

	/// <summary>
	/// True when the shot is there but must not be taken: a launcher whose blast
	/// would reach a teammate, or the bot itself. Unlike an unseen target, nothing
	/// else changes — the bot holds its ground and strafes as it would anyway, rather
	/// than walking into the thing it is too close to fire at.
	/// </summary>
	public readonly bool HoldFire;

	/// <summary>
	/// True when getting to the destination matters more than holding a range: a bot
	/// leaving a barracks' guns, falling back or running to the weapon locker shoots on
	/// the move instead of stopping to strafe (docs/HTN_BOTS.md §5.1).
	/// </summary>
	public readonly bool KeepMoving;

	/// <summary>
	/// Standing in its spot behind a low wall (docs/COVER.md §5): it does not strafe
	/// out from behind it, it reloads there whenever the fight is out of its sight, and
	/// it crouches below the wall while it does.
	/// </summary>
	public readonly bool InCover;

	/// <summary>The weapon in hand is reloading.</summary>
	public readonly bool Reloading;

	/// <summary>
	/// Where to look to throw a hand grenade at the target, or zero for no throw
	/// (docs/NETCODE.md §10.9). The pilot has decided the throw is worth making and
	/// worked out the arc (<see cref="GrenadeSim.LookFor"/>); the brain looks there,
	/// holds its fire, and presses the key once it is pointed well enough.
	/// </summary>
	public readonly Vector3 GrenadeAim;

	/// <summary>
	/// Down behind its wall under fire (docs/TACTICS.md §5.7): in its spot, it crouches
	/// below the wall as it does to reload, and neither fires nor throws. It keeps looking
	/// where its target is, so it is on it when it rises.
	/// </summary>
	public readonly bool Duck;

	/// <summary>The slot in its hands: the primary's, until it runs dry.</summary>
	public readonly int Slot;

	/// <summary>
	/// Its primary has nothing in the magazine and nothing spare, or it carries none
	/// (docs/LOADOUT.md L-D14). It fights with the pistol, which reloads forever, until
	/// the primary has rounds again.
	/// </summary>
	public readonly bool PrimaryDry;

	/// <summary>
	/// The use key is down this tick (docs/GROUND_VEHICLES.md §10, GV8): the pilot taps it to
	/// get into a vehicle or out of a seat, by <see cref="BotBrain.UseDown"/>.
	/// </summary>
	public readonly bool UseDown;

	/// <summary>
	/// The kick the next round of the weapon in its hands would leave with [rad]: up, and
	/// sideways in <see cref="Aim.Direction"/>'s sense (<see cref="Recoil.Offset"/>,
	/// docs/LOADOUT_V2.md LR-D16). Zero for a weapon that does not kick. The brain aims
	/// against <see cref="BotTraits.RecoilSkill"/> of it (§8).
	/// </summary>
	public readonly float KickPitch;

	public readonly float KickYaw;

	/// <summary>
	/// Between two bursts (<see cref="BotBrain.BurstHolds"/>, §8): an automatic build at
	/// range has fired its burst and lets go of the trigger until the kick is back. It holds
	/// its ground and keeps aiming, as for <see cref="HoldFire"/>.
	/// </summary>
	public readonly bool BurstPause;

	/// <summary>
	/// What is left of its stamina meter, 0 to 1 (docs/ARMOUR_LAYERS.md §3): the sprint decision
	/// lets go of the key when it is spent and presses again only once half is back.
	/// </summary>
	public readonly float Stamina;

	/// <summary>In the sprint state now: a sprint under way is held until the meter is spent.</summary>
	public readonly bool Sprinting;

	public BotSituation(bool alive, float yaw, float pitch, float speed, bool hasTarget, Vector3 aimDirection,
		float targetDistance, bool targetVisible, int ticksOnTarget, bool hasDestination, Vector3 moveDirection,
		float destinationDistance, bool stuck, bool needsReload, bool semiAutomatic = false, bool holdFire = false,
		bool keepMoving = false, bool inCover = false, bool reloading = false,
		Vector3 grenadeAim = default, bool duck = false, int slot = SimConfig.LargeSlot, bool primaryDry = false,
		bool useDown = false, float kickPitch = 0f, float kickYaw = 0f, bool burstPause = false, float stamina = 1f,
		bool sprinting = false)
	{
		KickPitch = kickPitch;
		KickYaw = kickYaw;
		BurstPause = burstPause;
		Stamina = stamina;
		Sprinting = sprinting;
		Alive = alive;
		Yaw = yaw;
		Pitch = pitch;
		Speed = speed;
		HasTarget = hasTarget;
		AimDirection = aimDirection;
		TargetDistance = targetDistance;
		TargetVisible = targetVisible;
		TicksOnTarget = ticksOnTarget;
		HasDestination = hasDestination;
		MoveDirection = moveDirection;
		DestinationDistance = destinationDistance;
		Stuck = stuck;
		NeedsReload = needsReload;
		SemiAutomatic = semiAutomatic;
		HoldFire = holdFire;
		KeepMoving = keepMoving;
		InCover = inCover;
		Reloading = reloading;
		GrenadeAim = grenadeAim;
		Duck = duck;
		Slot = slot;
		PrimaryDry = primaryDry;
		UseDown = useDown;
	}
}

/// <summary>
/// A ground-force bot's tick, as a pure function of its situation
/// (docs/IMPLEMENTATION_PLAN.md §M3.5).
///
/// It produces an <see cref="InputFrame"/> and nothing else. That is the whole
/// trick: a bot is a player whose frames come from here instead of from a socket,
/// so it moves through the same movement FSM, fires through the same
/// <see cref="WeaponSim"/>, dies to the same projectiles and costs the same ticket
/// — and no code downstream of <c>PlayerManager</c> has to know it exists.
///
/// Engine-free and stateless for the same reason <see cref="UnitBrain"/> is:
/// "why did the bot walk into a wall and not shoot" should be answerable from a
/// test. What state a bot has — what it is shooting at, how long it has been
/// stuck — lives in the pilot, which passes it in.
/// </summary>
public static class BotBrain
{
	/// <summary>
	/// Distinguishes this use of <see cref="Spread.Seed"/> from a weapon's, which is
	/// keyed on a real definition id. Past the catalog's ceiling, so the two spaces
	/// cannot collide.
	/// </summary>
	private const byte AimSeedSalt = SimConfig.MaxWeaponDefinitions + 1;

	private const byte StrafeSeedSalt = SimConfig.MaxWeaponDefinitions + 2;

	/// <summary>Below this speed the character is standing still, and sprint would be an edge it never sees.</summary>
	private const float SprintMinSpeed = 1.5f;

	/// <summary>Metres past which a bot with nothing to shoot at runs rather than walks.</summary>
	private const float SprintDistanceMeters = 12f;

	/// <summary>
	/// The share of its stamina meter a bot that is not sprinting waits for before it presses
	/// sprint again (docs/ARMOUR_LAYERS.md §3.3): half, so a winded bot walks while the meter
	/// refills rather than starting a sprint the fifth a press needs would end at once.
	/// </summary>
	public const float SprintResumeFraction = 0.5f;

	/// <summary>
	/// Ticks a bot's tap of the use key is held, and then let go for (docs/GROUND_VEHICLES.md
	/// §10, GV8): a tap is resolved on the release (<see cref="UseTracker"/>), so one is
	/// made every <c>2 ×</c> this, each far short of <see cref="UseTracker.HoldTicks"/>.
	/// </summary>
	public const int UseTapTicks = 4;

	/// <summary>
	/// Whether a bot tapping the use key since <paramref name="sinceTick"/> has it down on
	/// <paramref name="tick"/>: down for <see cref="UseTapTicks"/>, up for as many, and again.
	/// The first tap lands on the first release, <see cref="UseTapTicks"/> ticks in.
	/// </summary>
	public static bool UseDown(uint tick, uint sinceTick) =>
		tick >= sinceTick && ((tick - sinceTick) / (uint)UseTapTicks) % 2u == 0u;

	/// <summary>
	/// One tick of intent. <paramref name="peerId"/> seeds the aim error and the
	/// strafe, so two bots standing in the same place do not move or miss
	/// identically.
	/// </summary>
	public static InputFrame Frame(uint tick, int peerId, in BotSituation situation, in BotTraits traits)
	{
		if (!situation.Alive)
		{
			// The same frame a dead player's client is recorded with: it keeps its
			// angles and loses everything else (see InputFrame.LookOnly).
			return InputFrame.Neutral(tick, situation.Yaw, situation.Pitch);
		}

		Vector3 look = LookDirection(tick, peerId, situation, traits);
		Aim.Angles(look, out float wantedYaw, out float wantedPitch);

		float step = traits.TurnRateRadians * SimConfig.TickDelta;
		float yaw = Slew(situation.Yaw, wantedYaw, step);
		float pitch = Mathf.Clamp(Slew(situation.Pitch, wantedPitch, step), -Quantize.HalfPi, Quantize.HalfPi);

		Vector2 axes = MoveAxes(WalkDirection(tick, peerId, situation, traits), yaw);

		InputButtons buttons = Buttons(tick, situation, traits, yaw, pitch);

		return InputFrame.Create(tick, axes.X, axes.Y, yaw, pitch, buttons);
	}

	/// <summary>
	/// Where it wants to be looking: at the target, with its error cone applied, or
	/// else along the way it is walking.
	///
	/// The error is re-rolled every <see cref="BotTraits.AimJitterTicks"/> rather
	/// than every tick. Per-tick noise averages out over a burst and makes a bot
	/// *more* accurate the longer it fires; a held offset is what a player who has
	/// mis-tracked a target actually does.
	/// </summary>
	private static Vector3 LookDirection(uint tick, int peerId, in BotSituation situation, in BotTraits traits)
	{
		// A throw is aimed above the target, along the arc the pilot worked out, and
		// missed by the same held error a shot is. A shot is aimed against the kick it will
		// leave with; a throw kicks nothing.
		Vector3 aim = situation.GrenadeAim != Vector3.Zero ? situation.GrenadeAim : ShotAim(situation, traits);
		if (situation.HasTarget && aim != Vector3.Zero)
		{
			uint bucket = tick / (uint)traits.AimJitterTicks;
			return Spread.Apply(aim, traits.AimConeRadians, Spread.Seed(peerId, AimSeedSalt, bucket));
		}

		if (situation.HasDestination && situation.MoveDirection != Vector3.Zero)
		{
			Vector3 flat = situation.MoveDirection;
			flat.Y = 0f;
			if (flat.LengthSquared() > 0.0001f)
			{
				return flat.Normalized();
			}
		}

		return Aim.Direction(situation.Yaw, 0f);
	}

	/// <summary>
	/// The world direction it walks in. A bot that has closed to its preferred range
	/// strafes across its target instead of continuing into it — standing still in
	/// the open while exchanging fire is the single thing that makes a bot read as a
	/// target rather than an opponent.
	/// </summary>
	private static Vector3 WalkDirection(uint tick, int peerId, in BotSituation situation, in BotTraits traits)
	{
		// In cover the wall is the defence, not the strafe: it stays behind it, and
		// only walks to step back into its spot.
		if (situation.InCover)
		{
			if (!situation.HasDestination)
			{
				return Vector3.Zero;
			}

			Vector3 back = situation.MoveDirection;
			back.Y = 0f;
			return back.LengthSquared() < 0.0001f ? Vector3.Zero : back.Normalized();
		}

		if (situation.HasTarget && situation.TargetVisible && !situation.KeepMoving
			&& situation.TargetDistance <= traits.PreferredRangeMeters)
		{
			Vector3 forward = situation.AimDirection;
			forward.Y = 0f;
			if (forward.LengthSquared() < 0.0001f)
			{
				return Vector3.Zero;
			}

			forward = forward.Normalized();
			Vector3 right = new Vector3(-forward.Z, 0f, forward.X);
			return right * StrafeSign(tick, peerId, traits.StrafePeriodTicks);
		}

		if (!situation.HasDestination)
		{
			return Vector3.Zero;
		}

		Vector3 move = situation.MoveDirection;
		move.Y = 0f;
		return move.LengthSquared() < 0.0001f ? Vector3.Zero : move.Normalized();
	}

	/// <summary>
	/// Which way a bot sidesteps this tick: +1 or -1, held for a whole strafe period
	/// and seeded so that two bots in the same firefight do not mirror each other.
	/// </summary>
	public static float StrafeSign(uint tick, int peerId, int periodTicks)
	{
		uint bucket = tick / (uint)Math.Max(periodTicks, 1);
		return (Spread.Seed(peerId, StrafeSeedSalt, bucket) & 1u) == 0u ? 1f : -1f;
	}

	/// <summary>
	/// A world direction expressed in the axes an <see cref="InputFrame"/> carries:
	/// the exact inverse of <see cref="Movement.Direction"/>, which is what the
	/// character will do with them a moment later.
	/// </summary>
	public static Vector2 MoveAxes(Vector3 worldDirection, float yaw)
	{
		worldDirection.Y = 0f;
		if (worldDirection.LengthSquared() < 0.0001f)
		{
			return Vector2.Zero;
		}

		Vector3 local = Basis.FromEuler(new Vector3(0f, yaw, 0f)).Inverse() * worldDirection.Normalized();
		var axes = new Vector2(local.X, local.Z);
		return axes.LengthSquared() > 1f ? axes.Normalized() : axes;
	}

	/// <summary>
	/// Turns <paramref name="current"/> towards <paramref name="wanted"/> by at most
	/// <paramref name="maxStep"/>, the short way round.
	/// </summary>
	public static float Slew(float current, float wanted, float maxStep)
	{
		float difference = Mathf.AngleDifference(current, wanted);
		return current + Mathf.Clamp(difference, -maxStep, maxStep);
	}

	/// <summary>
	/// The buttons for this tick, with the aim already slewed — the trigger has to
	/// be decided from where the bot *is* pointed after turning, not from where it
	/// wanted to point.
	/// </summary>
	private static InputButtons Buttons(uint tick, in BotSituation situation, in BotTraits traits,
		float yaw, float pitch)
	{
		InputButtons buttons = InputButtons.None;

		if (situation.GrenadeAim != Vector3.Zero)
		{
			// Winding up a throw, it holds its fire: it is looking above the target.
			// The key fires on the press, so it is let go of on odd ticks, as a
			// semi-automatic trigger is.
			if (ShouldThrow(situation, traits, yaw, pitch) && (tick & 1u) == 0u)
			{
				buttons |= InputButtons.Grenade;
			}
		}
		else if (ShouldFire(situation, traits, yaw, pitch))
		{
			// A weapon that fires on the press needs the trigger let go of between
			// rounds, or the first round is the only one: pressed on even ticks and
			// released on odd ones is a press every other tick, which is faster than
			// anything here cycles, so the weapon's own cadence is still what paces
			// it. An empty launcher reloads on the next press (WeaponSim.Step), so this
			// is also what gets its second grenade into the tube.
			if (!situation.SemiAutomatic || (tick & 1u) == 0u)
			{
				buttons |= InputButtons.Fire;
			}
		}
		else if (situation.NeedsReload && (!situation.HasTarget || (situation.InCover && !situation.TargetVisible)))
		{
			// Between fights only: a reload started with something in the open is how
			// a bot dies holding an empty rifle. An empty magazine under fire reloads
			// itself through WeaponSim, which is the behaviour a player would get.
			// Behind a wall, a fight it cannot see this tick is between fights.
			buttons |= InputButtons.Reload;
		}

		if (situation.InCover && (situation.Reloading || situation.Duck))
		{
			// Down behind the wall while the magazine goes in, or while the fire keeps it
			// there: a crouched body behind one is hidden from whoever is in front of it
			// (docs/NETCODE.md §10.5, docs/TACTICS.md §5.7). Released when the reload is
			// done or the fire lets it up, which stands it back up to fire.
			buttons |= InputButtons.Crouch;
		}

		// A dry primary is put away for the pistol, under either AI, and taken out again
		// once it has rounds — a locker's new kit, or a resupply (docs/LOADOUT.md
		// L-D14). The key is edge-triggered, so holding it while the slot is wrong is a
		// press on the first tick and nothing after.
		if (situation.Slot == SimConfig.LargeSlot && situation.PrimaryDry)
		{
			buttons |= InputButtons.Weapon2;
		}
		else if (situation.Slot == SimConfig.SidearmSlot && !situation.PrimaryDry)
		{
			buttons |= InputButtons.Weapon3;
		}

		if (situation.UseDown)
		{
			buttons |= InputButtons.Use;
		}

		if (situation.Stuck)
		{
			// A jump clears the kerb or the crate the character is pressed against.
			// The pilot also turns the bot away when this persists; between the two,
			// nothing stays wedged for more than a second or so.
			buttons |= InputButtons.Jump;
		}

		// Sprint is edge-triggered out of the walking state (PlayerWalkingState), so
		// it is only held once the character is definitely moving — held from a
		// standstill, the press happens while idle and the edge is never seen again.
		// A sprint under way is held until the stamina meter ends it; after that the key is
		// let go until half the meter is back, so the next press is an edge the walking
		// state sees with enough to start on (docs/ARMOUR_LAYERS.md §3.3).
		if (!situation.HasTarget && situation.HasDestination && situation.Speed > SprintMinSpeed
			&& situation.DestinationDistance > SprintDistanceMeters
			&& (situation.Sprinting ? situation.Stamina > 0f : situation.Stamina >= SprintResumeFraction))
		{
			buttons |= InputButtons.Sprint;
		}

		return buttons;
	}

	/// <summary>
	/// Whether to let a grenade go: a target held long enough to have reacted to, and
	/// the arc the pilot worked out near enough to the middle of the screen. Unlike a
	/// shot it needs no clear line — a target behind a wall is what it is for.
	/// </summary>
	public static bool ShouldThrow(in BotSituation situation, in BotTraits traits, float yaw, float pitch)
	{
		if (!situation.HasTarget || situation.GrenadeAim == Vector3.Zero || situation.Duck
			|| situation.TicksOnTarget < traits.ReactionTicks)
		{
			return false;
		}

		return Aim.Direction(yaw, pitch).Dot(situation.GrenadeAim) >= MathF.Cos(traits.FireAngleRadians);
	}

	/// <summary>
	/// Whether to pull the trigger: something visible, in range, held long enough to
	/// have reacted to, and near enough to the middle of the screen.
	/// </summary>
	public static bool ShouldFire(in BotSituation situation, in BotTraits traits, float yaw, float pitch)
	{
		if (!situation.HasTarget || !situation.TargetVisible || situation.HoldFire || situation.Duck
			|| situation.BurstPause || situation.AimDirection == Vector3.Zero)
		{
			return false;
		}

		if (situation.TargetDistance > traits.EngageRangeMeters || situation.TicksOnTarget < traits.ReactionTicks)
		{
			return false;
		}

		// Against the *ideal* direction, not the jittered one: the cone is what makes
		// the bot miss, and testing the trigger against it too would make it hold
		// fire until it happened to be aimed correctly — which is a better shot, not
		// a worse one. Ideal less the kick it pulls against, which is where it means
		// to point.
		float alignment = Aim.Direction(yaw, pitch).Dot(ShotAim(situation, traits));
		return alignment >= MathF.Cos(traits.FireAngleRadians);
	}

	// ---- recoil (docs/LOADOUT_V2.md §8, D69 (a)) ---------------------------------

	/// <summary>
	/// The climb an automatic build's burst at range is held to [rad]: 1.5°. A burst is
	/// <see cref="BurstRounds"/> rounds, so the kick the last one leaves with, uncorrected,
	/// stays under it — five rounds of the default build's 0.30°.
	/// </summary>
	public static readonly float BurstClimbRadians = 1.5f * MathF.PI / 180f;

	/// <summary>Past this [m] an automatic build fires bursts; inside it, held, pulling down against the kick.</summary>
	public const float BurstRangeMeters = 30f;

	/// <summary>
	/// Where to point to put the next round on <see cref="BotSituation.AimDirection"/>: that
	/// direction less <see cref="BotTraits.RecoilSkill"/> of the kick the round will leave
	/// with (<see cref="BotSituation.KickPitch"/>, <see cref="BotSituation.KickYaw"/>). What is
	/// left, <c>(1 − skill)</c> of the kick, is the bot's error. Untouched with no kick.
	/// </summary>
	public static Vector3 ShotAim(in BotSituation situation, in BotTraits traits) =>
		Compensate(situation.AimDirection, situation.KickPitch, situation.KickYaw, traits.RecoilSkill);

	/// <summary><paramref name="aim"/> turned against <paramref name="skill"/> of a kick: down by its share of the pitch, back by its share of the yaw.</summary>
	public static Vector3 Compensate(Vector3 aim, float kickPitch, float kickYaw, float skill) =>
		skill <= 0f ? aim : Recoil.Apply(aim, -kickPitch * skill, -kickYaw * skill);

	/// <summary>
	/// Rounds in a burst of a build kicking <paramref name="kickRadians"/> a shot:
	/// <c>ceil(1.5° / kick)</c> — 5 for the default build's 0.30°, 6 for the drum's 0.26°, 3
	/// for the carbine's 0.74° (§4.5). No limit for a weapon that does not kick.
	/// </summary>
	public static int BurstRounds(float kickRadians) =>
		kickRadians <= 0f ? int.MaxValue : Math.Max(1, (int)MathF.Ceiling((BurstClimbRadians / kickRadians) - 1e-4f));

	/// <summary>
	/// Whether an automatic build's trigger is let go of between bursts (§8): held, at more
	/// than <see cref="BurstRangeMeters"/>, once <see cref="BurstRounds"/> rounds have been
	/// fired since the kick was last fully back, and until it is back again. A semi-automatic
	/// or pump build, a weapon that does not kick and a target inside the range never wait.
	///
	/// <paramref name="burstStartShot"/> is the pilot's: the shot index the current burst began
	/// at, moved up to the weapon's whenever the kick is back (or a new weapon or life has
	/// counted from zero), so the count is of rounds fired since it last was.
	/// </summary>
	public static bool BurstHolds(in WeaponState weapon, in RecoilStats recoil, FireMode mode, float distance,
		uint tick, ref uint burstStartShot)
	{
		if (!recoil.Kicks || mode != FireMode.Auto || weapon.ShotIndex < burstStartShot)
		{
			burstStartShot = weapon.ShotIndex;
			return false;
		}

		Recoil.Offset(weapon, recoil, tick, out float pitch, out float yaw);
		if (MathF.Abs(pitch) <= Recoil.SettledRadians && MathF.Abs(yaw) <= Recoil.SettledRadians)
		{
			burstStartShot = weapon.ShotIndex;
			return false;
		}

		if (distance <= BurstRangeMeters)
		{
			return false;
		}

		return weapon.ShotIndex - burstStartShot >= (uint)BurstRounds(recoil.KickRadians);
	}
}
