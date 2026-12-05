using System;
using System.Collections.Generic;
using FluidHTN;
using FluidHTN.Contexts;
using FluidHTN.Debug;
using FluidHTN.Factory;
using FluidHTN.Operators;
using FluidHTN.PrimitiveTasks;
using Gdpyr.Sim.AiDebug;
using Godot;

namespace Gdpyr.Sim.Htn;

/// <summary>
/// The ground bot's facts (docs/HTN_BOTS.md §5.1): one byte each, as FluidHTN stores
/// its world state. Only a change here makes the planner look again (§3.7), so
/// every one is a band, not a measurement.
/// </summary>
public enum GroundFact : byte
{
	/// <summary><see cref="ContactLevel"/>.</summary>
	Contact,

	/// <summary><see cref="Threat"/>.</summary>
	ThreatKind,

	/// <summary><see cref="Arms"/>.</summary>
	Armed,

	/// <summary><see cref="HealthBand"/>.</summary>
	Health,

	/// <summary><see cref="OddsBand"/>.</summary>
	Odds,

	/// <summary>A teammate within <see cref="GroundPlanTraits.AlliesNearMeters"/>.</summary>
	AlliesNear,

	/// <summary><see cref="GroundRole"/>, from the coordinator.</summary>
	Role,

	/// <summary>Inside the capture radius of the node the coordinator assigned.</summary>
	AtZone,

	/// <summary>Inside an enemy barracks' defended ring.</summary>
	InsideDefences,

	/// <summary>Half a magazine or less, and not reloading.</summary>
	MagazineLow,

	/// <summary>The coordinator has given this bot a stale node to look at (Recon).</summary>
	Sweep,

	/// <summary>
	/// <see cref="CoverState"/> against the fight it is in: a spot behind a low wall it
	/// can shoot from, within reach, and whether it is standing in it (docs/COVER.md §5).
	/// </summary>
	Cover,

	/// <summary>
	/// A round of the strategist's side passed within <see cref="NearMiss.Meters"/> of it,
	/// or hit it, in the last <see cref="GroundPlanTraits.SuppressedTicks"/>
	/// (docs/TACTICS.md §5.7). Every tick, from the near-miss pass.
	/// </summary>
	Suppressed,

	/// <summary>
	/// <see cref="AmmoBand"/>: what the primary has left, magazine and spare
	/// (docs/LOADOUT.md §8). On the scan.
	/// </summary>
	Ammo,

	/// <summary>
	/// <see cref="RideState"/>: a crew vehicle it may ride in with a person at the
	/// controls, or the seat it is in (docs/GROUND_VEHICLES.md §10, GV8). Every tick.
	/// </summary>
	Ride,

	Count,
}

/// <summary>What this bot is in contact with.</summary>
public enum ContactLevel : byte
{
	None = 0,

	/// <summary>The team remembers one within <see cref="GroundPlanTraits.InvestigateRadiusMeters"/>, and this bot does not see it.</summary>
	Ghost = 1,

	/// <summary>This bot's own scan found a hostile unit or armed structure.</summary>
	Visible = 2,
}

/// <summary>What the contact is, as far as a weapon cares.</summary>
public enum Threat : byte
{
	/// <summary>Something bullets hurt is among it.</summary>
	Infantry = 0,

	/// <summary>All of it is bullet-proof: a tank, a pillbox, a tower (docs/NETCODE.md §10.6).</summary>
	Armour = 1,
}

public enum Arms : byte
{
	SmallArms = 0,

	/// <summary>A launcher in the large slot.</summary>
	Explosive = 1,
}

public enum HealthBand : byte
{
	/// <summary>At least <see cref="GroundPlanTraits.HealthOkFraction"/>.</summary>
	Ok = 0,

	Hurt = 1,

	/// <summary>Below <see cref="GroundPlanTraits.HealthCriticalFraction"/>.</summary>
	Critical = 2,
}

/// <summary>The health bands both domains share (§5.1, §5.2), with their hysteresis.</summary>
public static class HealthBands
{
	/// <summary>
	/// The band for <paramref name="fraction"/>, held past its edge by
	/// <paramref name="hysteresis"/> once entered, so health sitting on an edge does
	/// not replan every scan (§9).
	/// </summary>
	public static HealthBand Band(float fraction, HealthBand previous, float okFraction, float criticalFraction,
		float hysteresis)
	{
		float critical = criticalFraction + (previous == HealthBand.Critical ? hysteresis : 0f);
		if (fraction < critical)
		{
			return HealthBand.Critical;
		}

		float ok = okFraction + (previous == HealthBand.Ok ? -hysteresis : 0f);
		return fraction >= ok ? HealthBand.Ok : HealthBand.Hurt;
	}
}

/// <summary>What the primary has left (docs/LOADOUT.md §8).</summary>
public enum AmmoBand : byte
{
	/// <summary>A magazine or more spare; or no primary, or one that reloads forever, which no locker tops up.</summary>
	Ok = 0,

	/// <summary>Less than one magazine spare.</summary>
	Low = 1,

	/// <summary>Nothing in the magazine and nothing spare: the pistol is out (L-D14).</summary>
	Dry = 2,

	/// <summary>
	/// Dry, and the pistol too, whose rounds are finite since docs/LOADOUT_V2.md LR-D14:
	/// nothing left to fight with, so the locker comes before any fight (§8).
	/// </summary>
	Spent = 3,
}

/// <summary>The band a primary's rounds are in.</summary>
public static class AmmoBands
{
	/// <summary>
	/// <paramref name="primary"/>'s band, against its <paramref name="magazineSize"/>:
	/// dry with nothing in the magazine, nothing spare and no reload under way — the
	/// same test the brain puts its primary away on — low under one magazine spare,
	/// else ok. An empty slot and an unlimited reserve are ok: neither has anything a
	/// locker can give it.
	/// </summary>
	public static AmmoBand Band(in WeaponState primary, int magazineSize)
	{
		if (primary.IsEmpty || primary.HasUnlimitedReserve)
		{
			return AmmoBand.Ok;
		}

		if (primary.Ammo <= 0 && primary.Reserve == 0 && !primary.IsReloading)
		{
			return AmmoBand.Dry;
		}

		return primary.Reserve < magazineSize ? AmmoBand.Low : AmmoBand.Ok;
	}

	/// <summary>
	/// <see cref="Band(in WeaponState, int)"/>, and <see cref="AmmoBand.Spent"/> when the
	/// primary is dry and so is <paramref name="pistol"/>: nothing in its magazine, nothing
	/// spare and no reload under way (docs/LOADOUT_V2.md LR-D14). A pistol that reloads
	/// forever, or none, is never spent. A kit with no primary is spent when its pistol is.
	/// </summary>
	public static AmmoBand Band(in WeaponState primary, int magazineSize, in WeaponState pistol)
	{
		bool pistolSpent = !pistol.IsEmpty && !pistol.HasUnlimitedReserve && pistol.Ammo <= 0 && pistol.Reserve == 0
			&& !pistol.IsReloading;
		if (pistolSpent && primary.IsEmpty)
		{
			return AmmoBand.Spent;
		}

		AmmoBand band = Band(primary, magazineSize);
		return band == AmmoBand.Dry && pistolSpent ? AmmoBand.Spent : band;
	}
}

/// <summary>
/// A ground bot and the crew vehicles (docs/GROUND_VEHICLES.md §10, GV8): bots never drive
/// or fly (GV-D15), but an HTN bot rides with a person — at the gun or in the passenger's
/// seat of a vehicle a person is driving, and out again when the person is.
/// </summary>
public enum RideState : byte
{
	/// <summary>On foot, and no ride on offer.</summary>
	None = 0,

	/// <summary>
	/// On foot, within <see cref="GroundPlanTraits.RideOfferMeters"/> of a vehicle that is
	/// stopped, has a person at the controls and a free gunner's or passenger's seat
	/// (<see cref="CrewSeats.OffersRide"/>).
	/// </summary>
	Offered = 1,

	/// <summary>In a seat, with a person at the controls.</summary>
	Riding = 2,

	/// <summary>In a seat, with nobody at the controls, or a bot: the driver has got out, or died.</summary>
	DriverOut = 3,
}

/// <summary>What the coordinator wants this bot for (§5.1). Humans are never given one.</summary>
public enum GroundRole : byte
{
	Assault = 0,

	/// <summary>Stand on the assigned node, which stops it paying the strategist (M5).</summary>
	Denier = 1,

	/// <summary>Fetch a launcher from the weapon locker: armour is known and too few explosives are in hand.</summary>
	LockerRunner = 2,
}

/// <summary>What a primitive task asks the pilot to do: the operator's name, and the intent's.</summary>
public enum GroundGoal : byte
{
	None = 0,
	LeaveDefences,
	FallBack,
	Reload,
	PathToLocker,
	UseLocker,
	EngageArmour,
	TakeFocusTarget,
	AdvanceWithBuddy,
	Engage,
	InvestigateGhost,
	TakeNode,
	HoldNode,
	SweepZone,
	Standoff,

	/// <summary>To a spot behind cover from the fight, shooting on the way (docs/COVER.md §5).</summary>
	TakeCover,

	/// <summary>In the spot: stand to fire over the wall, crouch behind it to reload.</summary>
	HoldCover,

	/// <summary>
	/// Dry, with nothing in sight: to the locker, and stay in its reach while the
	/// resupply fills the kit (docs/LOADOUT.md §8).
	/// </summary>
	Rearm,

	/// <summary>
	/// A ride on offer and nothing in sight: to the door of the seat it would get, and a
	/// tap of the use key there (docs/GROUND_VEHICLES.md §10, GV8).
	/// </summary>
	BoardVehicle,

	/// <summary>In a seat with a person at the controls: it fights from it, and goes nowhere.</summary>
	Ride,

	/// <summary>In a seat with nobody at the controls: a tap of the use key, until it is out.</summary>
	LeaveVehicle,
}

/// <summary>How the pilot picks where to walk for an intent.</summary>
public enum GroundMove : byte
{
	/// <summary>Nowhere: stand and reload.</summary>
	Stay = 0,

	/// <summary>At the target when there is one, else to <see cref="GroundIntent.Point"/> when there is one.</summary>
	Target,

	/// <summary>To <see cref="GroundIntent.Point"/>, fighting as the brain does on the way: it strafes a target inside its preferred range.</summary>
	Point,

	/// <summary>To <see cref="GroundIntent.Point"/>, and it does not stop to strafe: it shoots on the move.</summary>
	Run,

	/// <summary>Today's behaviour: at the target, else the pilot's own standoff point by the enemy barracks.</summary>
	Standoff,

	/// <summary>
	/// To <see cref="GroundIntent.Point"/>, a spot behind cover, shooting on the move;
	/// once there it stands in it — it does not strafe out from behind its wall — and
	/// crouches to reload (docs/COVER.md §5).
	/// </summary>
	Cover,
}

/// <summary>
/// What the running primitive task wants from the pilot (docs/HTN_BOTS.md §4.2 rule 1):
/// where to go, how, what to prefer shooting, and whether to tap the use key.
/// The engine half — <c>BotPilot</c> — carries it out; nothing here calls the engine.
/// </summary>
public struct GroundIntent
{
	public GroundGoal Goal;

	public GroundMove Move;

	public bool HasPoint;

	public Vector3 Point;

	/// <summary>Shoot this one when the scan can see it and the weapon can hurt it; 0 for the nearest.</summary>
	public int TargetOwnerId;

	/// <summary>
	/// Ask the weapon locker for a launcher kit while the weapon in hand is not an
	/// explosive (docs/LOADOUT.md §8): the pilot sends it through the one validator a
	/// person's request goes through, and says so when it is refused (<see cref="GroundContext.KitRefused"/>).
	/// </summary>
	public bool TakeLauncher;

	/// <summary>
	/// Down behind its wall under fire (docs/TACTICS.md §5.7): crouched in its spot and
	/// holding its fire, until the fire stops or it has been down long enough.
	/// </summary>
	public bool Duck;

	/// <summary>
	/// Tap the use key (docs/GROUND_VEHICLES.md §10, GV8): on foot, to get into the vehicle
	/// in reach; seated, to get out. The pilot taps only when a tap would mean that.
	/// </summary>
	public bool TapUse;
}

/// <summary>
/// The thresholds the ground planner bands its facts at and gives up at
/// (docs/HTN_BOTS.md §9, "bots become too good": every one is a knob).
/// </summary>
public readonly struct GroundPlanTraits
{
	public readonly float HealthOkFraction;
	public readonly float HealthCriticalFraction;

	/// <summary>Added to a band's edge once the band is entered, so health sitting on an edge does not replan every scan.</summary>
	public readonly float HealthHysteresis;

	public readonly float AlliesNearMeters;

	/// <summary>How far a teammate may drift before "allies near" is dropped once it is held.</summary>
	public readonly float AlliesNearHoldMeters;

	/// <summary>How far away a remembered contact is still this bot's business.</summary>
	public readonly float InvestigateRadiusMeters;

	/// <summary>
	/// How close to the locker's footprint counts as at it (<see cref="LockerSupply.FootprintDistance"/>):
	/// inside <see cref="SimConfig.LockerReachMeters"/>, so a kit asked for from there is taken. The bot
	/// walks to <see cref="LockerSupply.StandPoint"/>, nearer than this, and is at the locker on the way.
	/// </summary>
	public readonly float LockerArriveMeters;

	/// <summary>How long a walk to the locker may take before the trip is given up.</summary>
	public readonly int PathToLockerTimeoutTicks;

	/// <summary>How long a bot at the locker may wait for a launcher in its hands before the trip is given up (§3.4, P4: the give-up fact).</summary>
	public readonly int UseLockerTimeoutTicks;

	/// <summary>How far the buddy may be before advancing with it means walking to it first.</summary>
	public readonly float BuddyLeashMeters;

	/// <summary>How far from where it stands a bot in a fight looks for a spot behind cover (docs/COVER.md §5).</summary>
	public readonly float CoverSearchMeters;

	/// <summary>A spot nearer the threat than this is not walked to: that fight is already at the wall.</summary>
	public readonly float CoverMinThreatMeters;

	/// <summary>A spot further from the threat than this is out of the fight.</summary>
	public readonly float CoverMaxThreatMeters;

	/// <summary>How long after a round came near it a bot is suppressed (docs/TACTICS.md §5.7).</summary>
	public readonly int SuppressedTicks;

	/// <summary>
	/// How long a suppressed bot stays down behind its wall, from when it goes down: then it
	/// rises and fights whatever is still coming, until the fire has stopped long enough to
	/// end the suppression.
	/// </summary>
	public readonly int SuppressedMaxTicks;

	/// <summary>
	/// How long a dry bot stays at the locker for its kit to fill (docs/LOADOUT.md §8),
	/// from when it gets there; it leaves sooner once the resupply has nothing more to give.
	/// </summary>
	public readonly int RearmStayTicks;

	/// <summary>How long a walk to rearm that took too long keeps the bot from trying again (§3.4, P4).</summary>
	public readonly int RearmRetryTicks;

	/// <summary>How near a stopped vehicle with a person at the controls must be for a ride to be on offer (GV8).</summary>
	public readonly float RideOfferMeters;

	/// <summary>How long a walk to a vehicle and the taps at its door may take before the ride is given up (§3.4, P4).</summary>
	public readonly int BoardTimeoutTicks;

	/// <summary>How long a ride given up on keeps the bot from trying again.</summary>
	public readonly int BoardRetryTicks;

	public GroundPlanTraits(float healthOkFraction, float healthCriticalFraction, float healthHysteresis,
		float alliesNearMeters, float alliesNearHoldMeters, float investigateRadiusMeters, float lockerArriveMeters,
		int pathToLockerTimeoutTicks, int useLockerTimeoutTicks, float buddyLeashMeters,
		float coverSearchMeters = 25f, float coverMinThreatMeters = 8f, float coverMaxThreatMeters = 55f,
		int suppressedTicks = SimConfig.TickRate * 3 / 2, int suppressedMaxTicks = SimConfig.TickRate * 3,
		int rearmStayTicks = SimConfig.TickRate * 6, int rearmRetryTicks = SimConfig.TickRate * 30,
		float rideOfferMeters = 15f, int boardTimeoutTicks = SimConfig.TickRate * 8,
		int boardRetryTicks = SimConfig.TickRate * 15)
	{
		HealthOkFraction = healthOkFraction;
		HealthCriticalFraction = healthCriticalFraction;
		HealthHysteresis = MathF.Max(healthHysteresis, 0f);
		AlliesNearMeters = MathF.Max(alliesNearMeters, 0f);
		AlliesNearHoldMeters = MathF.Max(alliesNearHoldMeters, AlliesNearMeters);
		InvestigateRadiusMeters = MathF.Max(investigateRadiusMeters, 0f);
		LockerArriveMeters = MathF.Max(lockerArriveMeters, 0f);
		PathToLockerTimeoutTicks = Math.Max(pathToLockerTimeoutTicks, 1);
		UseLockerTimeoutTicks = Math.Max(useLockerTimeoutTicks, 1);
		BuddyLeashMeters = MathF.Max(buddyLeashMeters, 0f);
		CoverSearchMeters = MathF.Max(coverSearchMeters, 0f);
		CoverMinThreatMeters = MathF.Max(coverMinThreatMeters, 0f);
		CoverMaxThreatMeters = MathF.Max(coverMaxThreatMeters, CoverMinThreatMeters);
		SuppressedTicks = Math.Max(suppressedTicks, 0);
		SuppressedMaxTicks = Math.Max(suppressedMaxTicks, 0);
		RearmStayTicks = Math.Max(rearmStayTicks, 1);
		RearmRetryTicks = Math.Max(rearmRetryTicks, 0);
		RideOfferMeters = MathF.Max(rideOfferMeters, 0f);
		BoardTimeoutTicks = Math.Max(boardTimeoutTicks, 1);
		BoardRetryTicks = Math.Max(boardRetryTicks, 0);
	}

	/// <summary>
	/// §5.1's numbers. A bot is at the locker 0.8 m from its footprint, inside the
	/// metre a kit is taken from (docs/LOADOUT.md L-D8); it gets two seconds there for
	/// the launcher to be in its hands — the kit is taken on the tick it asks, and the
	/// pistol, if that was out, put away for it after — and thirty seconds of walking,
	/// the length of the map at a jog. A dry bot stays six seconds at most for its kit
	/// to fill — five pouches take two, a heavy vest from nothing 3.3 — and after a walk
	/// that timed out waits thirty before trying again (docs/LOADOUT.md §8). Cover is looked
	/// for within 25 m, between 8 m and 55 m of the fight (docs/COVER.md §5). A round
	/// suppresses for 1.5 s after it, and a bot stays down for 3 s of it at most
	/// (docs/TACTICS.md §5.7). A ride is on offer within 15 m (docs/GROUND_VEHICLES.md §10);
	/// getting in may take eight seconds — fifteen metres at a walk is four — and one given
	/// up on is not tried again for fifteen.
	/// </summary>
	public static GroundPlanTraits Default => new(
		healthOkFraction: 0.6f,
		healthCriticalFraction: 0.3f,
		healthHysteresis: 0.05f,
		alliesNearMeters: 15f,
		alliesNearHoldMeters: 18f,
		investigateRadiusMeters: 100f,
		lockerArriveMeters: 0.8f,
		pathToLockerTimeoutTicks: SimConfig.TickRate * 30,
		useLockerTimeoutTicks: SimConfig.TickRate * 2,
		buddyLeashMeters: 12f,
		coverSearchMeters: 25f,
		coverMinThreatMeters: 8f,
		coverMaxThreatMeters: 55f,
		suppressedTicks: SimConfig.TickRate * 3 / 2,
		suppressedMaxTicks: SimConfig.TickRate * 3,
		rearmStayTicks: SimConfig.TickRate * 6,
		rearmRetryTicks: SimConfig.TickRate * 30);
}

/// <summary>
/// One scan's worth of what a ground bot knows, before it is banded into facts.
/// Filled by the pilot out of its own <c>GroundSensor</c> scan, the team's
/// <see cref="ContactMemory"/>, a <see cref="Neighbourhood"/> survey and its own body.
/// </summary>
public struct GroundSense
{
	/// <summary>Hostile units and armed structures this bot's own scan found.</summary>
	public int VisibleHostiles;

	/// <summary>Of those, the ones bullets hurt.</summary>
	public int VisibleSoft;

	/// <summary>
	/// The team remembers a contact within <see cref="GroundPlanTraits.InvestigateRadiusMeters"/>
	/// this bot's scan did not find. Only read when nothing is visible.
	/// </summary>
	public bool Remembered;

	/// <summary>Of what the team remembers there, something bullets hurt.</summary>
	public bool RememberedSoft;

	public bool Explosive;

	public float HealthFraction;

	public OddsBand Odds;

	/// <summary><see cref="float.MaxValue"/> with nobody in range.</summary>
	public float NearestFriendMeters;

	public bool AtZone;

	public bool InsideDefences;

	public bool MagazineLow;

	/// <summary>Where it stands against the fight it is in, as the pilot's cover search banded it.</summary>
	public CoverState Cover;

	/// <summary>The primary's rounds (<see cref="AmmoBands.Band"/>).</summary>
	public AmmoBand Ammo;
}

/// <summary>
/// One ground bot's planning context: its facts, the places and ids its operators
/// steer by, and the intent the running operator last wrote (docs/HTN_BOTS.md §4.2).
///
/// The pilot writes the knowledge — facts on its ten-tick scan, position every tick,
/// assignments when the coordinator hands them out — and reads <see cref="Intent"/>.
/// Operators are functions of this context and nothing else, so what a bot does in
/// a situation is a question for <c>dotnet test</c>.
/// </summary>
public sealed class GroundContext : BaseContext
{
	private readonly byte[] _facts = new byte[(int)GroundFact.Count];

	/// <summary>The tick it first went down in this suppression, behind its wall; <see cref="uint.MaxValue"/> for not yet.</summary>
	private uint _downSince = uint.MaxValue;

	/// <summary>The tick this rearm reached the locker; <see cref="uint.MaxValue"/> for not yet.</summary>
	private uint _rearmArrivedTick = uint.MaxValue;

	/// <summary>A rearm was given up on and the planner has not yet been told the wait is over.</summary>
	private bool _rearmBarred;

	/// <summary>A ride was given up on and the planner has not yet been told the wait is over.</summary>
	private bool _boardBarred;

	public GroundContext(IFactory factory, in GroundPlanTraits traits)
	{
		Factory = factory;
		Traits = traits;
	}

	public override IFactory Factory { get; protected set; }
	public override IPlannerState PlannerState { get; protected set; } = new DefaultPlannerState();
	public override List<string> MTRDebug { get; set; }
	public override List<string> LastMTRDebug { get; set; }
	public override bool DebugMTR => false;
	public override Queue<IBaseDecompositionLogEntry> DecompositionLog { get; set; }
	public override bool LogDecomposition => false;
	public override byte[] WorldState => _facts;

	public GroundPlanTraits Traits { get; }

	/// <summary>What the running operator asked for. <see cref="GroundGoal.None"/> between tasks.</summary>
	public GroundIntent Intent;

	// ---- knowledge, written by the pilot -----------------------------------

	public uint Tick;

	/// <summary>Where the bot's feet are, every tick.</summary>
	public Vector3 Position;

	/// <summary>What is in its hands now, every tick. <see cref="GroundFact.Armed"/> is the same thing as a fact.</summary>
	public bool Explosive;

	/// <summary>The edge of the enemy barracks' ring straight out from the bot.</summary>
	public Vector3 ExitPoint;

	/// <summary>The nearest teammates' centroid, else the spawn.</summary>
	public Vector3 FallbackPoint;

	/// <summary>The nearest weapon locker: its origin, and which way its racks face (<see cref="LockerSupply"/>).</summary>
	public bool HasLocker;
	public Vector3 LockerPoint;
	public float LockerYaw;

	/// <summary>
	/// Set by the pilot when the launcher kit it asked the locker for was refused
	/// (docs/LOADOUT.md §8): the trip is given up, as a timeout gives it up.
	/// </summary>
	public bool KitRefused;

	/// <summary>
	/// Its kit holds spare rounds for the primary, which a locker's resupply can put back
	/// (docs/LOADOUT.md §8): a kit with no magazine pouches has nothing to rearm. On the scan.
	/// </summary>
	public bool KitHoldsSpares;

	/// <summary>The resupply has nothing more to give it: rounds, grenades and vest as full as its kit holds. Every tick.</summary>
	public bool KitFull;

	/// <summary>A rearm was given up on: none is planned before this tick.</summary>
	public uint RearmRetryTick;

	/// <summary>Rearms given up on: walks to the locker that took too long, or no locker. For the debugger.</summary>
	public int FailedRearms;

	/// <summary>The remembered contact to walk to: the nearest one worth investigating.</summary>
	public Vector3 GhostPoint;

	/// <summary>The nearest known bullet-proof contact, for a launcher with nothing in sight.</summary>
	public bool HasArmourPoint;
	public Vector3 ArmourPoint;

	// ---- assignments, written by the coordinator ---------------------------

	/// <summary>The node this bot denies: where it stands on it. Only with <see cref="GroundRole.Denier"/>.</summary>
	public bool HasZone;
	public Vector3 ZonePoint;

	/// <summary>The stale node to look at. Only while <see cref="GroundFact.Sweep"/> holds.</summary>
	public Vector3 SweepPoint;

	/// <summary>The coordinator's focus target for this bot's contact cluster; 0 for none.</summary>
	public int FocusOwnerId;

	public bool HasBuddy;
	public Vector3 BuddyPoint;

	/// <summary>Its spot behind cover from the fight it is in (docs/COVER.md §5). Only with <see cref="HasCoverPoint"/>.</summary>
	public bool HasCoverPoint;
	public Vector3 CoverPoint;

	/// <summary>Trips to the locker given up on, for the coordinator's give-up rule (§3.4, P4).</summary>
	public int FailedLockerTrips;

	/// <summary>The tick the running operator started on.</summary>
	public uint GoalStartTick;

	// ---- a ride (docs/GROUND_VEHICLES.md §10, GV8), written by the pilot every tick ----

	/// <summary>Where to stand to get in: the door of the seat a tap would give it. Only while a ride is on offer.</summary>
	public Vector3 RidePoint;

	/// <summary>A tap of the use key where it stands would get it into the ride: the hull in reach, and nothing nearer.</summary>
	public bool RideInReach;

	/// <summary>A ride was given up on: none is boarded before this tick.</summary>
	public uint BoardRetryTick;

	/// <summary>Rides given up on: a walk to a vehicle, and taps at its door, that took too long. For the debugger.</summary>
	public int FailedBoards;

	/// <summary>What its planner has done lately, for the spectator's debugger (docs/AI_DEBUG.md §3.3). Null for a context made outside <see cref="GroundPlanning"/>.</summary>
	public HtnHistory History { get; internal set; }

	public byte Get(GroundFact fact) => GetState((int)fact);

	public bool Is(GroundFact fact) => GetState((int)fact) != 0;

	/// <summary>What a sensor writes. Marks the context dirty only when the value changes.</summary>
	public void Sense(GroundFact fact, byte value) => SetState((int)fact, value, true, EffectType.Permanent);

	public void Sense(GroundFact fact, bool value) => Sense(fact, value ? (byte)1 : (byte)0);

	public void SetRole(GroundRole role) => Sense(GroundFact.Role, (byte)role);

	/// <summary>
	/// Being suppressed (docs/TACTICS.md §5.7), every tick: within
	/// <see cref="GroundPlanTraits.SuppressedTicks"/> of the last round of the strategist's
	/// side that came near it, from the near-miss pass; 0 for none this life.
	/// </summary>
	public void SenseSuppressed(uint lastRoundTick)
	{
		bool suppressed = lastRoundTick != 0 && Tick >= lastRoundTick
			&& Tick - lastRoundTick <= (uint)Traits.SuppressedTicks;
		if (!suppressed)
		{
			_downSince = uint.MaxValue;
		}

		Sense(GroundFact.Suppressed, suppressed);
	}

	/// <summary>
	/// Whether a bot in its spot stays down this tick: suppressed, and down for less than
	/// <see cref="GroundPlanTraits.SuppressedMaxTicks"/> of this suppression — the clock
	/// starts the first tick it is down, not when the fire began, so a bot that ran to its
	/// spot under fire still gets its three seconds there. Past that it rises regardless,
	/// until a lull ends the suppression. Idempotent within a tick.
	/// </summary>
	private bool StaysDown()
	{
		if (!Is(GroundFact.Suppressed))
		{
			return false;
		}

		if (_downSince == uint.MaxValue)
		{
			_downSince = Tick;
		}

		return Tick - _downSince < (uint)Traits.SuppressedMaxTicks;
	}

	public GroundRole Role => (GroundRole)Get(GroundFact.Role);

	/// <summary>
	/// Bands one scan into facts (§5.1's table), each against the band it was in
	/// last time where there is hysteresis to apply.
	/// </summary>
	public void Encode(in GroundSense sense)
	{
		ContactLevel contact = sense.VisibleHostiles > 0 ? ContactLevel.Visible
			: sense.Remembered ? ContactLevel.Ghost
			: ContactLevel.None;
		Sense(GroundFact.Contact, (byte)contact);

		// Armour only when nothing in the contact is soft: a rifleman facing a tank and
		// the infantry beside it has a fight it can have.
		bool soft = contact == ContactLevel.Visible ? sense.VisibleSoft > 0 : sense.RememberedSoft;
		Sense(GroundFact.ThreatKind, (byte)(contact != ContactLevel.None && !soft ? Threat.Armour : Threat.Infantry));

		Sense(GroundFact.Armed, (byte)(sense.Explosive ? Arms.Explosive : Arms.SmallArms));
		Sense(GroundFact.Health, (byte)Band(sense.HealthFraction, (HealthBand)Get(GroundFact.Health), Traits));
		Sense(GroundFact.Odds, (byte)sense.Odds);

		float allies = Is(GroundFact.AlliesNear) ? Traits.AlliesNearHoldMeters : Traits.AlliesNearMeters;
		Sense(GroundFact.AlliesNear, sense.NearestFriendMeters <= allies);

		Sense(GroundFact.AtZone, sense.AtZone && HasZone);
		Sense(GroundFact.InsideDefences, sense.InsideDefences);
		Sense(GroundFact.MagazineLow, sense.MagazineLow);
		Sense(GroundFact.Cover, (byte)sense.Cover);
		Sense(GroundFact.Ammo, (byte)sense.Ammo);

		// The wait after a given-up rearm is no fact, so its end is said to the planner
		// here, once (§3.7): without it a bot standing off with nothing changing around
		// it would never look again.
		if (_rearmBarred && Tick >= RearmRetryTick)
		{
			_rearmBarred = false;
			IsDirty = true;
		}
	}

	/// <summary>
	/// Whether a rearm may be planned: a locker to go to, a kit whose spare rounds a
	/// resupply puts back, and no wait after one given up on (§3.4, P4).
	/// </summary>
	public bool CanRearm => HasLocker && KitHoldsSpares && Tick >= RearmRetryTick;

	/// <summary>Whether a ride may be boarded: no wait after one given up on (§3.4, P4).</summary>
	public bool CanBoard => Tick >= BoardRetryTick;

	/// <summary>
	/// Where it stands with the crew vehicles (docs/GROUND_VEHICLES.md §10, GV8), every
	/// tick: a seat changes hands on any tick, and a driver gets out on any. The end of the
	/// wait after a ride given up on is said to the planner here, once, as a rearm's is on
	/// the scan.
	/// </summary>
	public void SenseRide(RideState state)
	{
		Sense(GroundFact.Ride, (byte)state);
		if (_boardBarred && Tick >= BoardRetryTick)
		{
			_boardBarred = false;
			IsDirty = true;
		}
	}

	/// <summary>The health band for a fraction, held past its edge by <see cref="GroundPlanTraits.HealthHysteresis"/> once entered.</summary>
	public static HealthBand Band(float fraction, HealthBand previous, in GroundPlanTraits traits) =>
		HealthBands.Band(fraction, previous, traits.HealthOkFraction, traits.HealthCriticalFraction,
			traits.HealthHysteresis);

	// ---- operators ---------------------------------------------------------

	/// <summary>Starts an operator: the intent is new, and so is its clock.</summary>
	public TaskStatus Begin(GroundGoal goal)
	{
		GoalStartTick = Tick;
		_rearmArrivedTick = uint.MaxValue;
		return Perform(goal);
	}

	/// <summary>Ends one, whether it was stopped, aborted or replaced: the pilot is asked for nothing.</summary>
	public void End() => Intent = default;

	/// <summary>
	/// One tick of an operator. Writes the intent and reports whether the goal has
	/// finished. Idempotent — FluidHTN can run an operator twice in one tick (#21,
	/// §3.2) — because all it does is write the same intent from the same context.
	/// </summary>
	public TaskStatus Perform(GroundGoal goal)
	{
		Intent = new GroundIntent { Goal = goal };
		uint running = Tick >= GoalStartTick ? Tick - GoalStartTick : 0u;

		switch (goal)
		{
			case GroundGoal.LeaveDefences:
				return Walk(GroundMove.Run, ExitPoint);

			case GroundGoal.FallBack:
				return Walk(GroundMove.Run, FallbackPoint);

			case GroundGoal.Reload:
				Intent.Move = GroundMove.Stay;
				return TaskStatus.Continue;

			case GroundGoal.PathToLocker:
				if (!HasLocker || running > (uint)Traits.PathToLockerTimeoutTicks)
				{
					return GiveUpLockerTrip();
				}

				// A refusal from an earlier trip is not this one's.
				KitRefused = false;
				Walk(GroundMove.Run, LockerSupply.StandPoint(LockerPoint, LockerYaw));
				return AtLocker ? TaskStatus.Success : TaskStatus.Continue;

			case GroundGoal.UseLocker:
				if (!HasLocker)
				{
					return GiveUpLockerTrip();
				}

				Walk(GroundMove.Point, LockerSupply.StandPoint(LockerPoint, LockerYaw));
				if (Explosive)
				{
					// What the kit handed over is the scan's to say, but the hands are
					// the bot's own: the fact is set here so the next task's condition
					// sees it this tick.
					Sense(GroundFact.Armed, (byte)Arms.Explosive);
					return TaskStatus.Success;
				}

				if (KitRefused || running > (uint)Traits.UseLockerTimeoutTicks)
				{
					KitRefused = false;
					return GiveUpLockerTrip();
				}

				Intent.TakeLauncher = true;
				return TaskStatus.Continue;

			case GroundGoal.EngageArmour:
				Intent.Move = GroundMove.Target;
				Intent.HasPoint = HasArmourPoint;
				Intent.Point = ArmourPoint;
				return TaskStatus.Continue;

			case GroundGoal.TakeFocusTarget:
				// One tick: it names the target, and AdvanceWithBuddy fights it.
				Intent.Move = GroundMove.Target;
				Intent.TargetOwnerId = FocusOwnerId;
				return TaskStatus.Success;

			case GroundGoal.AdvanceWithBuddy:
				Intent.TargetOwnerId = FocusOwnerId;
				if (HasBuddy && Flat(Position, BuddyPoint) > Traits.BuddyLeashMeters)
				{
					return Walk(GroundMove.Point, BuddyPoint);
				}

				Intent.Move = GroundMove.Target;
				return TaskStatus.Continue;

			case GroundGoal.Engage:
				Intent.Move = GroundMove.Target;
				Intent.TargetOwnerId = FocusOwnerId;
				return TaskStatus.Continue;

			case GroundGoal.InvestigateGhost:
				Intent.Move = GroundMove.Target;
				Intent.HasPoint = true;
				Intent.Point = GhostPoint;
				return TaskStatus.Continue;

			case GroundGoal.TakeNode:
				if (!HasZone)
				{
					return TaskStatus.Failure;
				}

				Walk(GroundMove.Run, ZonePoint);
				return Is(GroundFact.AtZone) ? TaskStatus.Success : TaskStatus.Continue;

			case GroundGoal.HoldNode:
				if (!HasZone)
				{
					return TaskStatus.Failure;
				}

				return Walk(GroundMove.Point, ZonePoint);

			case GroundGoal.SweepZone:
				return Walk(GroundMove.Point, SweepPoint);

			case GroundGoal.Standoff:
				Intent.Move = GroundMove.Standoff;
				return TaskStatus.Continue;

			case GroundGoal.TakeCover:
				if (!HasCoverPoint)
				{
					return TaskStatus.Failure;
				}

				Intent.TargetOwnerId = FocusOwnerId;
				Walk(GroundMove.Cover, CoverPoint);
				return Get(GroundFact.Cover) == (byte)CoverState.In ? TaskStatus.Success : TaskStatus.Continue;

			case GroundGoal.HoldCover:
				if (!HasCoverPoint)
				{
					return TaskStatus.Failure;
				}

				// Down behind the wall while the fire keeps it there (docs/TACTICS.md §5.7):
				// holding cover is only ever in the spot.
				Intent.TargetOwnerId = FocusOwnerId;
				Intent.Duck = StaysDown();
				return Walk(GroundMove.Cover, CoverPoint);

			case GroundGoal.Rearm:
				return Rearm(running);

			case GroundGoal.BoardVehicle:
				// To the door of the seat it would get, and a tap of the key there. In, the
				// fact is Riding and the executing condition ends this (GV8).
				if (running > (uint)Traits.BoardTimeoutTicks)
				{
					return GiveUpBoard();
				}

				Walk(GroundMove.Point, RidePoint);
				Intent.TapUse = RideInReach;
				return TaskStatus.Continue;

			case GroundGoal.Ride:
				// Its movement goals are the vehicle's: it fights from the seat with its own
				// aim and fire, at the focus target when it has one.
				Intent.Move = GroundMove.Stay;
				Intent.TargetOwnerId = FocusOwnerId;
				return TaskStatus.Continue;

			case GroundGoal.LeaveVehicle:
				// Tapped until it is out: an exit with nowhere clear, or a helicopter too high,
				// keeps it in its seat, as it keeps a person (§6.3).
				Intent.Move = GroundMove.Stay;
				Intent.TapUse = true;
				return TaskStatus.Continue;

			default:
				return TaskStatus.Failure;
		}
	}

	private bool AtLocker => LockerSupply.FootprintDistance(Position, LockerPoint, LockerYaw) <= Traits.LockerArriveMeters;

	private TaskStatus Walk(GroundMove move, Vector3 point)
	{
		Intent.Move = move;
		Intent.HasPoint = true;
		Intent.Point = point;
		return TaskStatus.Continue;
	}

	private TaskStatus GiveUpLockerTrip()
	{
		FailedLockerTrips++;
		return TaskStatus.Failure;
	}

	/// <summary>
	/// A dry bot's trip to the locker (docs/LOADOUT.md §8): runs to stand in front of its
	/// racks, and once it is at the locker stays there — the resupply pass fills the kit
	/// of anyone in its reach, so there is nothing to ask for — until the kit is full or
	/// <see cref="GroundPlanTraits.RearmStayTicks"/> have passed since it arrived. Being
	/// shoved off its spot does not start the stay again. A walk that takes longer than
	/// <see cref="GroundPlanTraits.PathToLockerTimeoutTicks"/> is given up on.
	/// </summary>
	private TaskStatus Rearm(uint running)
	{
		if (!HasLocker)
		{
			return GiveUpRearm();
		}

		Vector3 stand = LockerSupply.StandPoint(LockerPoint, LockerYaw);
		if (_rearmArrivedTick == uint.MaxValue)
		{
			if (!AtLocker)
			{
				return running > (uint)Traits.PathToLockerTimeoutTicks ? GiveUpRearm() : Walk(GroundMove.Run, stand);
			}

			_rearmArrivedTick = Tick;
		}

		Walk(GroundMove.Point, stand);
		return KitFull || Tick - _rearmArrivedTick >= (uint)Traits.RearmStayTicks
			? TaskStatus.Success
			: TaskStatus.Continue;
	}

	/// <summary>A ride given up on: none is boarded for <see cref="GroundPlanTraits.BoardRetryTicks"/> (§3.4, P4).</summary>
	private TaskStatus GiveUpBoard()
	{
		FailedBoards++;
		BoardRetryTick = Tick + (uint)Traits.BoardRetryTicks;
		_boardBarred = true;
		return TaskStatus.Failure;
	}

	/// <summary>A rearm given up on: none is planned for <see cref="GroundPlanTraits.RearmRetryTicks"/> (§3.4, P4).</summary>
	private TaskStatus GiveUpRearm()
	{
		FailedRearms++;
		RearmRetryTick = Tick + (uint)Traits.RearmRetryTicks;
		_rearmBarred = true;
		return TaskStatus.Failure;
	}

	private static float Flat(Vector3 a, Vector3 b)
	{
		Vector3 d = a - b;
		d.Y = 0f;
		return d.Length();
	}
}

/// <summary>
/// FluidHTN's builder, extended with the vocabulary the domain is written in
/// (FluidHTN README, "Extending the Domain Builder"; docs/HTN_BOTS.md §3.3). Every
/// lambda is made once, when the domain is built.
/// </summary>
public sealed class GroundDomainBuilder : BaseDomainBuilder<GroundDomainBuilder, GroundContext>
{
	private readonly bool _executingConditions;

	/// <param name="executingConditions">
	/// False leaves every <see cref="While"/> out, which is how a test shows what an
	/// operator without one does after its premise goes (§3.4, P3).
	/// </param>
	public GroundDomainBuilder(string name, IFactory factory, bool executingConditions = true)
		: base(name, factory) => _executingConditions = executingConditions;

	public GroundDomainBuilder If<TValue>(GroundFact fact, TValue value) where TValue : struct, Enum
	{
		byte wanted = Convert.ToByte(value);
		return Condition($"{fact}={value}", c => c.Get(fact) == wanted);
	}

	public GroundDomainBuilder IfNot<TValue>(GroundFact fact, TValue value) where TValue : struct, Enum
	{
		byte unwanted = Convert.ToByte(value);
		return Condition($"{fact}!={value}", c => c.Get(fact) != unwanted);
	}

	public GroundDomainBuilder If(GroundFact fact, bool value = true)
	{
		byte wanted = value ? (byte)1 : (byte)0;
		return Condition($"{fact}={value}", c => c.Get(fact) == wanted);
	}

	/// <summary>
	/// Executing condition: checked before every operator update; the task fails, and
	/// the planner replans, the tick it stops holding (§3.4, P3).
	/// </summary>
	public GroundDomainBuilder While<TValue>(GroundFact fact, TValue value) where TValue : struct, Enum
	{
		if (!_executingConditions)
		{
			return this;
		}

		byte wanted = Convert.ToByte(value);
		return ExecutingCondition($"while {fact}={value}", c => c.Get(fact) == wanted);
	}

	public GroundDomainBuilder WhileNot<TValue>(GroundFact fact, TValue value) where TValue : struct, Enum
	{
		if (!_executingConditions)
		{
			return this;
		}

		byte unwanted = Convert.ToByte(value);
		return ExecutingCondition($"while {fact}!={value}", c => c.Get(fact) != unwanted);
	}

	public GroundDomainBuilder While(GroundFact fact, bool value = true)
	{
		if (!_executingConditions)
		{
			return this;
		}

		byte wanted = value ? (byte)1 : (byte)0;
		return ExecutingCondition($"while {fact}={value}", c => c.Get(fact) == wanted);
	}

	/// <summary>
	/// A primitive task whose operator asks the pilot for <paramref name="goal"/>.
	/// Set directly rather than through <c>Do</c>, which takes no abort callback: an
	/// operator ended by a failed executing condition must clear its intent too
	/// (§3.7).
	/// </summary>
	public GroundDomainBuilder Act(GroundGoal goal)
	{
		Action(goal.ToString());
		if (Pointer is IPrimitiveTask task)
		{
			task.SetOperator(new FuncOperator<GroundContext>(
				c => c.Perform(goal),
				start: c => c.Begin(goal),
				funcStop: c => c.End(),
				funcAborted: c => c.End()));
		}

		return this;
	}

	/// <summary>
	/// A fight it can see, or fire coming at it (docs/TACTICS.md §5.7): suppressed, a bot
	/// with a spot goes to it even when what is firing is out of its sight.
	/// </summary>
	public GroundDomainBuilder IfVisibleOrSuppressed() =>
		Condition("Contact=Visible or Suppressed",
			c => c.Get(GroundFact.Contact) == (byte)ContactLevel.Visible || c.Is(GroundFact.Suppressed));

	/// <summary>
	/// In contact, live or a ghost, or fire coming at it (docs/TACTICS.md §5.7): a bot down
	/// behind its wall long enough for the team to forget who is firing is still being
	/// fired at, and its wall is still the place to be.
	/// </summary>
	public GroundDomainBuilder IfInContactOrSuppressed() => Condition("Contact!=None or Suppressed", InContactOrSuppressed);

	/// <summary>Executing condition: as <see cref="IfInContactOrSuppressed"/>, every tick.</summary>
	public GroundDomainBuilder WhileInContactOrSuppressed() =>
		_executingConditions ? ExecutingCondition("while Contact!=None or Suppressed", InContactOrSuppressed) : this;

	private static bool InContactOrSuppressed(GroundContext c) =>
		c.Get(GroundFact.Contact) != (byte)ContactLevel.None || c.Is(GroundFact.Suppressed);

	/// <summary><see cref="GroundContext.CanRearm"/>: a locker, spare rounds in the kit to put back, and no wait after a give-up.</summary>
	public GroundDomainBuilder IfCanRearm() => Condition("can rearm", c => c.CanRearm);

	/// <summary><see cref="GroundContext.CanBoard"/>: no wait after a ride given up on.</summary>
	public GroundDomainBuilder IfCanBoard() => Condition("can board", c => c.CanBoard);

	/// <summary>A predicted outcome: true while planning, forgotten before execution; a scan has to make it true.</summary>
	public GroundDomainBuilder Predict<TValue>(GroundFact fact, TValue value) where TValue : struct, Enum
	{
		byte predicted = Convert.ToByte(value);
		return Effect($"{fact}:={value}", EffectType.PlanOnly, (c, type) => c.SetState((int)fact, predicted, false, type));
	}

	public GroundDomainBuilder Predict(GroundFact fact, bool value)
	{
		byte predicted = value ? (byte)1 : (byte)0;
		return Effect($"{fact}:={value}", EffectType.PlanOnly, (c, type) => c.SetState((int)fact, predicted, false, type));
	}
}

/// <summary>
/// docs/HTN_BOTS.md §5.1 as FluidHTN code: the ground bot's domain, built once and
/// shared by every ground bot (§3.4, P6). Selectors are in priority order; the first
/// method whose conditions hold wins, and a higher one pre-empts a running plan when
/// a fact changes (P2) while a lower one never does (P3) — so every operator that
/// runs until something changes has an executing condition for its premise.
/// </summary>
public static class GroundDomain
{
	public static Domain<GroundContext> Build(IFactory factory, bool executingConditions = true) =>
		new GroundDomainBuilder("ground", factory, executingConditions)
			// In a seat, before everything (docs/GROUND_VEHICLES.md §10, GV8): a seated body
			// goes nowhere on its own legs, so no other branch has anything to give it. It
			// fights from the seat while a person drives, and gets out when the person does.
			.Select("ride")
				.Sequence("get out")
					.If(GroundFact.Ride, RideState.DriverOut)
					.Act(GroundGoal.LeaveVehicle).While(GroundFact.Ride, RideState.DriverOut).End()
				.End()
				.Sequence("ride along")
					.If(GroundFact.Ride, RideState.Riding)
					.Act(GroundGoal.Ride).While(GroundFact.Ride, RideState.Riding).End()
				.End()
			.End()
			.Select("retreat")
				.Sequence("leave defences")
					.If(GroundFact.InsideDefences)
					.Act(GroundGoal.LeaveDefences).While(GroundFact.InsideDefences).End()
				.End()
				.Sequence("fall back to allies")
					.If(GroundFact.Health, HealthBand.Critical)
					.If(GroundFact.Odds, OddsBand.Outnumbered)
					.Act(GroundGoal.FallBack).While(GroundFact.Odds, OddsBand.Outnumbered).End()
				.End()
			.End()
			.Select("resupply")
				.Sequence("rearm for armour")
					.If(GroundFact.Role, GroundRole.LockerRunner)
					.If(GroundFact.ThreatKind, Threat.Armour)
					.If(GroundFact.Armed, Arms.SmallArms)
					.IfNot(GroundFact.Contact, ContactLevel.None)
					.Act(GroundGoal.PathToLocker).While(GroundFact.Role, GroundRole.LockerRunner).End()
					.Act(GroundGoal.UseLocker).While(GroundFact.Role, GroundRole.LockerRunner)
						.Predict(GroundFact.Armed, Arms.Explosive).End()
					// Only plannable through the prediction above (§3.4, P4).
					.Act(GroundGoal.EngageArmour).If(GroundFact.Armed, Arms.Explosive)
						.While(GroundFact.Armed, Arms.Explosive).WhileNot(GroundFact.Contact, ContactLevel.None)
						.While(GroundFact.ThreatKind, Threat.Armour).End()
				.End()
				.Sequence("reload")
					.IfNot(GroundFact.Contact, ContactLevel.Visible)
					.If(GroundFact.MagazineLow)
					.Act(GroundGoal.Reload).While(GroundFact.MagazineLow)
						.WhileNot(GroundFact.Contact, ContactLevel.Visible).End()
				.End()
				// Nothing left at all, the pistol's rounds spent too (docs/LOADOUT_V2.md LR-D14,
				// §8): to the locker whatever is in sight, since there is nothing to fight it
				// with, and in its reach until the kit is full or the stay is up — shooting
				// at what it sees once the first magazine is in.
				.Sequence("rearm, nothing left")
					.If(GroundFact.Ammo, AmmoBand.Spent)
					.IfCanRearm()
					.Act(GroundGoal.Rearm).End()
				.End()
				// Dry, with the pistol out, and nothing in sight or firing at it: back to the
				// locker (docs/LOADOUT.md L-D14, §8). A fight it can see is the pistol's, and
				// stops the walk; a ghost does not, or with the team remembering something
				// most of the time a dry bot would hardly ever go.
				.Sequence("rearm")
					.If(GroundFact.Ammo, AmmoBand.Dry)
					.IfNot(GroundFact.Contact, ContactLevel.Visible)
					.If(GroundFact.Suppressed, false)
					.IfCanRearm()
					.Act(GroundGoal.Rearm).WhileNot(GroundFact.Contact, ContactLevel.Visible)
						.While(GroundFact.Suppressed, false).End()
				.End()
			.End()
			// A person stopped beside it with a seat free, and nothing in sight or firing at it:
			// in, gunner first (docs/GROUND_VEHICLES.md §10, GV8). After the retreat and the
			// trips to the locker, which a ride would only take it away from; before the attack,
			// whose ghosts — with the team remembering something most of the time — would
			// otherwise keep it on foot; and before its role, which a person stopping for it
			// overrides.
			.Select("board")
				.Sequence("board a ride")
					.If(GroundFact.Ride, RideState.Offered)
					.IfNot(GroundFact.Contact, ContactLevel.Visible)
					.If(GroundFact.Suppressed, false)
					.IfCanBoard()
					.Act(GroundGoal.BoardVehicle).While(GroundFact.Ride, RideState.Offered)
						.WhileNot(GroundFact.Contact, ContactLevel.Visible).While(GroundFact.Suppressed, false).End()
				.End()
			.End()
			// In contact, or under fire from what it has lost track of: the second reaches only
			// "fight from cover", the one branch that needs no contact in sight.
			.Select("attack")
				.IfInContactOrSuppressed()
				.Sequence("engage armour")
					.If(GroundFact.ThreatKind, Threat.Armour)
					.Act(GroundGoal.EngageArmour).If(GroundFact.Armed, Arms.Explosive)
						.While(GroundFact.Armed, Arms.Explosive).WhileNot(GroundFact.Contact, ContactLevel.None)
						.While(GroundFact.ThreatKind, Threat.Armour).End()
				.End()
				// Before the fights in the open: a bot with a low wall within reach of a
				// fight it can see walks to it and fights from behind it, and keeps doing
				// so while the fight lasts — a ghost included, which is what a contact is
				// while it crouches to reload (docs/COVER.md §5). Fire coming at it does the
				// same for one it cannot see, from a spot it kept (docs/TACTICS.md §5.7).
				.Sequence("fight from cover")
					.If(GroundFact.ThreatKind, Threat.Infantry)
					.IfVisibleOrSuppressed()
					.IfNot(GroundFact.Cover, CoverState.None)
					.Act(GroundGoal.TakeCover).WhileNot(GroundFact.Cover, CoverState.None)
						.WhileInContactOrSuppressed().While(GroundFact.ThreatKind, Threat.Infantry)
						.Predict(GroundFact.Cover, CoverState.In).End()
					.Act(GroundGoal.HoldCover).If(GroundFact.Cover, CoverState.In).While(GroundFact.Cover, CoverState.In)
						.WhileInContactOrSuppressed().While(GroundFact.ThreatKind, Threat.Infantry).End()
				.End()
				.Sequence("press with allies")
					.If(GroundFact.ThreatKind, Threat.Infantry)
					.If(GroundFact.Contact, ContactLevel.Visible)
					.If(GroundFact.AlliesNear)
					.IfNot(GroundFact.Odds, OddsBand.Outnumbered)
					.Act(GroundGoal.TakeFocusTarget).End()
					.Act(GroundGoal.AdvanceWithBuddy).While(GroundFact.AlliesNear)
						.While(GroundFact.Contact, ContactLevel.Visible).While(GroundFact.ThreatKind, Threat.Infantry)
						.WhileNot(GroundFact.Odds, OddsBand.Outnumbered).End()
				.End()
				.Sequence("engage")
					.If(GroundFact.ThreatKind, Threat.Infantry)
					.If(GroundFact.Contact, ContactLevel.Visible)
					.Act(GroundGoal.Engage).While(GroundFact.Contact, ContactLevel.Visible)
						.While(GroundFact.ThreatKind, Threat.Infantry).End()
				.End()
				// Infantry only: a rifleman sent to a tank's last-known position has
				// nothing to do when it gets there, and a launcher has "engage armour".
				// Not for a denier: a ghost is not a fight, and with the team remembering
				// something most of the time a denier that chased them never reached its
				// node (docs/HTN_BOTS.md §6, H2).
				.Sequence("investigate ghost")
					.If(GroundFact.Contact, ContactLevel.Ghost)
					.If(GroundFact.ThreatKind, Threat.Infantry)
					.IfNot(GroundFact.Role, GroundRole.Denier)
					.Act(GroundGoal.InvestigateGhost).While(GroundFact.Contact, ContactLevel.Ghost)
						.While(GroundFact.ThreatKind, Threat.Infantry).End()
				.End()
			.End()
			.Select("defend zone")
				.If(GroundFact.Role, GroundRole.Denier)
				.Sequence("hold node")
					.If(GroundFact.AtZone)
					.Act(GroundGoal.HoldNode).While(GroundFact.AtZone).While(GroundFact.Role, GroundRole.Denier).End()
				.End()
				.Sequence("take node")
					.Act(GroundGoal.TakeNode).While(GroundFact.Role, GroundRole.Denier).Predict(GroundFact.AtZone, true).End()
					.Act(GroundGoal.HoldNode).If(GroundFact.AtZone).While(GroundFact.AtZone)
						.While(GroundFact.Role, GroundRole.Denier).End()
				.End()
			.End()
			.Select("recon")
				.Sequence("sweep stalest zone")
					.If(GroundFact.Sweep)
					.Act(GroundGoal.SweepZone).While(GroundFact.Sweep).End()
				.End()
				.Sequence("standoff")
					.Act(GroundGoal.Standoff).End()
				.End()
			.End()
			.Build();
}

/// <summary>
/// What every ground bot plans with: one domain, one planner and one pooled factory,
/// shared (§3.4, P6 — safe because the server tick is single-threaded), and a
/// context per bot made from them.
/// </summary>
public sealed class GroundPlanning
{
	public GroundPlanning(in GroundPlanTraits traits, IFactory factory = null)
	{
		Factory = factory ?? new PooledHtnFactory();
		Traits = traits;
		Domain = GroundDomain.Build(Factory);
		Map = HtnDomainMap.Build(HtnDomainKind.Ground, Domain);
	}

	public IFactory Factory { get; }

	public GroundPlanTraits Traits { get; }

	public Domain<GroundContext> Domain { get; }

	/// <summary>The domain numbered for the debugger (docs/AI_DEBUG.md §3.1): what a task index on the wire means.</summary>
	public HtnDomainMap Map { get; }

	public Planner<GroundContext> Planner { get; } = new();

	public GroundContext CreateContext()
	{
		var context = new GroundContext(Factory, Traits);
		context.Init();
		context.History = new HtnHistory();
		context.History.Attach(context.PlannerState, Map, () => context.Tick);
		return context;
	}

	/// <summary>One tick: replans if a fact changed or the plan ended, then runs the current operator.</summary>
	public void Tick(GroundContext context) => Planner.Tick(Domain, context);

	/// <summary>Drops the plan, stopping its operator: for a bot that has died.</summary>
	public void Reset(GroundContext context)
	{
		Planner.Reset(context);
		context.History?.RecordReset();
	}
}
