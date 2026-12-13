using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Rts;

/// <summary>
/// One kind of unit, as an editable resource: how tough it is, how fast it walks,
/// how far it sees, what it shoots with and what it costs
/// (docs/IMPLEMENTATION_PLAN.md §M3 — "one class, parameterised by a
/// <c>UnitDefinition</c>").
///
/// This is deliberately the whole of what makes a rifleman different from a tank.
/// The pyrrhic original composed units out of runtime-added capability components
/// (<c>UnitBase</c>/<c>UnitCapability</c>); §1 of the plan rejects that for a
/// greybox, and M5's three tiers are three of these files rather than three class
/// hierarchies.
///
/// A unit shoots with a weapon from the same catalog players use, because a
/// projectile carries one byte naming what launched it and two tables would be two
/// things to keep in step (docs/NETCODE.md §4.2).
/// </summary>
[GlobalClass]
public partial class UnitDefinition : Resource
{
	[Export]
	public StringName Name = "unit";

	[ExportCategory("Economy")]

	/// <summary>Points the strategist pays to put one on the queue.</summary>
	[Export]
	public int Cost = 50;

	/// <summary>Seconds one takes to come out of a barracks, or of the structure that trains it.</summary>
	[Export]
	public float BuildSeconds = 4f;

	/// <summary>
	/// Whether a barracks trains it. False for a unit only a structure trains — the
	/// sniper a sniper tower turns out, the heavy gunner a pillbox does
	/// (<see cref="StructureDefinition.TrainsUnitId"/>, docs/NETCODE.md §10.8): what
	/// makes it worth building the structure, and what keeps the barracks' card the
	/// five things it always was.
	/// </summary>
	[Export]
	public bool TrainedInBarracks = true;

	[ExportCategory("Body")]

	[Export]
	public float MaxHealth = 100f;

	/// <summary>
	/// What fraction of a bullet's damage it takes; explosives always do the whole
	/// (<see cref="Armour"/>). One for anything soft. Zero is armour — the tank's —
	/// which small arms cannot hurt at all, so the launcher is the only answer to it
	/// (docs/NETCODE.md §10.6).
	/// </summary>
	[Export]
	public float BulletDamageScale = 1f;

	/// <summary>True for a unit bullets do nothing to.</summary>
	public bool IsBulletProof => Armour.IsBulletProof(BulletDamageScale);

	/// <summary>
	/// True for a truck or a tank: what an anti-personnel round does only its
	/// <see cref="ProjectileStats.VehicleDamageScale"/> to — a hand grenade a quarter of
	/// itself (docs/NETCODE.md §10.9). Separate from armour on purpose: the technical
	/// and the supply truck are vehicles that a bullet hurts.
	/// </summary>
	[Export]
	public bool IsVehicle;

	/// <summary>
	/// Health it gets back per second while it is resupplied: inside a friendly
	/// barracks' defended ring or a supply truck's reach, and not hit for
	/// <see cref="Resupply.DamageLockoutTicks"/> (docs/HTN_BOTS.md §8, D2). Zero is a
	/// unit that never heals, which is what a file that says nothing gets.
	/// </summary>
	[Export]
	public float RegenPerSecond;

	/// <summary>Ground speed [m/s]. A rifleman jogs; nothing here sprints.</summary>
	[Export]
	public float MoveSpeed = 4.5f;

	/// <summary>Collision and hitbox capsule. The same capsule serves both.</summary>
	[Export]
	public float HeightMeters = 1.8f;

	[Export]
	public float RadiusMeters = 0.4f;

	/// <summary>
	/// Where the muzzle is, above the unit's feet. Shots leave from here and hit
	/// tests start here, so a unit behind a waist-high wall shoots over it.
	/// </summary>
	[Export]
	public float EyeHeightMeters = 1.5f;

	/// <summary>
	/// Its height crouched (docs/TACTICS.md §5.8): the hitbox and collider then, below
	/// a 1.1 m sandbag wall. Zero for a body that cannot crouch, which is what a file
	/// that says nothing gets — a vehicle, an aircraft.
	/// </summary>
	[Export]
	public float CrouchHeightMeters;

	/// <summary>Where its eye is crouched: below the wall it crouches behind, so concealment cuts both ways.</summary>
	[Export]
	public float CrouchEyeHeightMeters;

	/// <summary>
	/// How many units on foot can ride in it (docs/VEHICLES.md V-D1, V-D2): the
	/// technical's four. Zero carries nobody, which is what a file that says nothing
	/// gets. More than <see cref="SimConfig.MaxPassengers"/> is that many.
	/// </summary>
	[Export]
	public int Seats;

	/// <summary>True for a vehicle other units can get into.</summary>
	public bool CarriesUnits => Seats > 0;

	[ExportCategory("Flight")]

	/// <summary>
	/// The height above the ground it cruises at (docs/VEHICLES.md §4.2, §8.1): the
	/// dropship's fourteen metres. Zero is a unit that does not fly, which is what a
	/// file that says nothing gets. It takes off when it has somewhere to go and lands
	/// when it has nowhere, and moves across the ground only in the air.
	/// </summary>
	[Export]
	public float CruiseAltitudeMeters;

	/// <summary>How fast it climbs [m/s].</summary>
	[Export]
	public float ClimbMetersPerSecond;

	/// <summary>How fast it comes down [m/s].</summary>
	[Export]
	public float DescentMetersPerSecond;

	/// <summary>
	/// Below this height it moves only up and down, so it never slides into a barracks
	/// roof (6.5 m) or a sniper tower's cabin (8.4 m) on its way up or down.
	/// </summary>
	[Export]
	public float ClearAltitudeMeters;

	/// <summary>True for a unit that flies.</summary>
	public bool IsAircraft => CruiseAltitudeMeters > 0f;

	/// <summary>
	/// An aircraft that never lands (docs/OUTPOST.md §3.1): the scout drone. It takes off
	/// as soon as it is out of the door and holds its cruise altitude over wherever it was
	/// last sent, hovering, rather than coming down when it has nowhere to go. Meaningless
	/// for a unit that does not fly.
	/// </summary>
	[Export]
	public bool Hovers;

	[ExportCategory("Senses and weapons")]

	/// <summary>
	/// How far it notices an enemy, and — since M4 — how far the side that owns it
	/// can see at all (docs/NETCODE.md §6.2). It is the lever that makes scouting a
	/// real decision, so different tiers are meant to differ here.
	/// </summary>
	[Export]
	public float SensorRadiusMeters = 45f;

	/// <summary>How far it will shoot from. Kept at or under the sensor: a unit cannot shoot what it cannot see.</summary>
	[Export]
	public float EngageRangeMeters = 40f;

	/// <summary>How far a defending unit strays from its anchor before turning back.</summary>
	[Export]
	public float LeashRadiusMeters = 20f;

	/// <summary>How close to a destination counts as arrived.</summary>
	[Export]
	public float ArrivalRadiusMeters = 1.5f;

	/// <summary>
	/// Index into <c>WeaponCatalog</c>. Units fire the same projectiles players do
	/// (docs/IMPLEMENTATION_PLAN.md §M3).
	/// </summary>
	[Export]
	public int WeaponId = 3;

	/// <summary>
	/// Half-angle of this unit's accuracy cone, in degrees. This is the number that
	/// decides whether twenty riflemen are a threat or a firing squad, and it is a
	/// pure playtest knob.
	/// </summary>
	[Export]
	public float AccuracyConeDegrees = 2.5f;

	/// <summary>
	/// Seconds it keeps firing at the place it last saw its target after losing sight
	/// of it (<see cref="Suppression"/>): the heavy gunner's trait, which is what makes
	/// its long belt suppressive fire rather than only a lot of it — a player who
	/// ducks behind a wall finds the wall still being shot at when they look up. Zero
	/// for everything else, which stops shooting when it stops seeing.
	/// </summary>
	[Export]
	public float SuppressSeconds;

	/// <summary><see cref="SuppressSeconds"/> in ticks; zero for a unit that does not suppress.</summary>
	public int SuppressTicks => WeaponStats.SecondsToTicks(SuppressSeconds);

	/// <summary>
	/// Fire discipline (docs/ENGAGEMENT.md §4.1), under <c>--unit-pacing on</c> and
	/// <c>--bot-ai htn</c>: the fewest and most rounds in one burst. Zero is today's
	/// trigger, held for as long as there is something to fire at, which is what a file
	/// that says nothing gets: the sniper, the operative and the vehicles.
	/// </summary>
	[Export]
	public int BurstRoundsMin;

	/// <inheritdoc cref="BurstRoundsMin"/>
	[Export]
	public int BurstRoundsMax;

	/// <summary>The shortest and longest pause between two bursts [s] (§4.1).</summary>
	[Export]
	public float BurstPauseSecondsMin;

	/// <inheritdoc cref="BurstPauseSecondsMin"/>
	[Export]
	public float BurstPauseSecondsMax;

	/// <summary>
	/// How long it takes to open fire on a player it has newly seen [s] (§4.1): a unit
	/// that sees a player is seen to notice them, and six that see one at once open fire
	/// over most of a second. Zero fires on the tick.
	/// </summary>
	[Export]
	public float ReactionSecondsMin;

	/// <inheritdoc cref="ReactionSecondsMin"/>
	[Export]
	public float ReactionSecondsMax;

	/// <summary>
	/// How long it takes to feel a round that came near it [s] (§4.6): a group near-missed
	/// by one round flinches one after another. Zero feels it on the tick.
	/// </summary>
	[Export]
	public float FireReactionSecondsMin;

	/// <inheritdoc cref="FireReactionSecondsMin"/>
	[Export]
	public float FireReactionSecondsMax;

	/// <summary>How long a player may go unseen before it is noticed afresh [s] (§4.1).</summary>
	[Export]
	public float TargetLostSeconds = 2f;

	/// <summary>
	/// How long it stands before a burst after a pause it spent down behind a low wall [s]
	/// (docs/ENGAGEMENT.md §4.3, the cover rhythm). Zero rises and fires on one tick.
	/// </summary>
	[Export]
	public float RiseSeconds;

	/// <summary>
	/// Hit tokens and the miss ring (docs/ENGAGEMENT.md §4.2), under <c>--unit-pacing on</c> and
	/// <c>--bot-ai htn</c>: a holder's cone on its first round at a player newly noticed, as a
	/// multiple of <see cref="AccuracyConeDegrees"/>, falling to 1 over
	/// <see cref="SettleSeconds"/>. One, the default, is today's cone.
	/// </summary>
	[Export]
	public float ColdConeScale = 1f;

	/// <inheritdoc cref="ColdConeScale"/>
	[Export]
	public float SettleSeconds;

	/// <summary>A holder's cone on a tick it walks, as a multiple (§4.2). One is today's.</summary>
	[Export]
	public float MovingConeScale = 1f;

	/// <summary>
	/// The ring a unit without a hit token aims on, across the line of fire from the chest [m]
	/// (§4.2). Zero, what a file that says nothing gets, is outside the token scheme: the
	/// sniper and the vehicles aim as they did (E-D3, E-D8).
	/// </summary>
	[Export]
	public float MissRingInnerMeters;

	/// <inheritdoc cref="MissRingInnerMeters"/>
	[Export]
	public float MissRingOuterMeters;

	/// <summary>How far above the target's feet a ring aim point stays at least [m] (§4.2).</summary>
	[Export]
	public float MissRingFloorMeters;

	/// <summary>How far the ring offset walks at most from one round of a burst to the next [m] (§4.2).</summary>
	[Export]
	public float MissRingDriftMeters;

	/// <summary>The token scheme's view of this unit (<see cref="TokenAimTraits"/>).</summary>
	public TokenAimTraits ToTokenAim() => new(
		ColdConeScale,
		WeaponStats.SecondsToTicks(SettleSeconds),
		MovingConeScale,
		MissRingInnerMeters,
		MissRingOuterMeters,
		MissRingFloorMeters,
		MissRingDriftMeters);

	/// <summary>The discipline's view of this unit (<see cref="FireDiscipline"/>).</summary>
	public FireDisciplineTraits ToFireDiscipline() => new(
		BurstRoundsMin,
		BurstRoundsMax,
		WeaponStats.SecondsToTicks(BurstPauseSecondsMin),
		WeaponStats.SecondsToTicks(BurstPauseSecondsMax),
		WeaponStats.SecondsToTicks(ReactionSecondsMin),
		WeaponStats.SecondsToTicks(ReactionSecondsMax),
		WeaponStats.SecondsToTicks(FireReactionSecondsMin),
		WeaponStats.SecondsToTicks(FireReactionSecondsMax),
		WeaponStats.SecondsToTicks(TargetLostSeconds),
		WeaponStats.SecondsToTicks(RiseSeconds));

	/// <summary>
	/// Rounds it carries for its weapon (<see cref="Ammunition"/>, docs/NETCODE.md
	/// §10.7): every round that leaves the muzzle spends one, whatever the magazine
	/// says, and inside a friendly supply source's reach — a barracks' ring, a supply
	/// truck's — it is filled back up at once. Out of reach, a unit that has fired them
	/// all stops firing. The tank's thirty main-gun rounds are what send it home. Zero
	/// never runs out, which is what a file that says nothing gets: the dropship, which
	/// has no gun.
	/// </summary>
	[Export]
	public int MaxRounds;

	/// <summary>
	/// What it carries full, as <see cref="Ammunition"/> counts it: <see cref="MaxRounds"/>,
	/// or <see cref="Ammunition.Unlimited"/>.
	/// </summary>
	public int FullRounds => Ammunition.Full(MaxRounds);

	/// <summary>
	/// Rounds it carries under <c>--unit-pacing on</c> (docs/ENGAGEMENT.md §4.4, E-D5): with
	/// bursts a load lasts longer, so the paced side carries less, and a squad that has fired
	/// it is pulled back to a truck by its commander. The rifleman carries three magazines, the
	/// heavy gunner two belts. Zero carries <see cref="MaxRounds"/>, as every other kind does.
	/// </summary>
	[Export]
	public int PacedMaxRounds;

	/// <summary>What it carries full, paced or not (<see cref="PacedMaxRounds"/>).</summary>
	public int FullRoundsFor(bool paced) => Ammunition.FullFor(MaxRounds, PacedMaxRounds, paced);

	/// <summary>
	/// Hand grenades it carries for its life (docs/NETCODE.md §10.9): three for anything
	/// on foot, which is what a file that says nothing gets, and none for a vehicle,
	/// whose crew does not lean out to throw one. It throws at a target in throwing
	/// range that is behind something or standing still (<see cref="GrenadeSim"/>).
	/// </summary>
	[Export]
	public int Grenades = GrenadeSim.Carried;

	/// <summary>
	/// Smoke grenades it carries for its life (docs/OUTPOST.md §4.3): the operative's, thrown
	/// over open ground it has to cross. None for everything else, which is what a file that
	/// says nothing gets. Separate from <see cref="Grenades"/>, which kill.
	/// </summary>
	[Export]
	public int SmokeGrenades;

	/// <summary>
	/// The catalog weapon it stabs with when its quarry is within that weapon's reach, or -1
	/// for none (docs/OUTPOST.md §4.4): the operative's knife. An instant swing, as a
	/// player's melee is, besides the gun in <see cref="WeaponId"/>.
	/// </summary>
	[Export]
	public int MeleeWeaponId = -1;

	/// <summary>True for a unit that carries a knife.</summary>
	public bool HasMelee => MeleeWeaponId >= 0 && MeleeWeaponId < SimConfig.MaxWeaponDefinitions;

	public byte MeleeWeaponDefinitionId => (byte)Mathf.Clamp(MeleeWeaponId, 0, SimConfig.MaxWeaponDefinitions - 1);

	/// <summary>
	/// The catalog round it carries as a charge, or -1 for none (docs/OUTPOST.md §3.3): the
	/// scout drone's. It goes off only on the strategist's <see cref="OrderKind.Strike"/>,
	/// and takes the drone with it.
	/// </summary>
	[Export]
	public int StrikeWeaponId = -1;

	/// <summary>True for a unit that can be ordered to strike.</summary>
	public bool CanStrike => StrikeWeaponId >= 0 && StrikeWeaponId < SimConfig.MaxWeaponDefinitions;

	public byte StrikeWeaponDefinitionId => (byte)Mathf.Clamp(StrikeWeaponId, 0, SimConfig.MaxWeaponDefinitions - 1);

	/// <summary>
	/// Whether it answers an operative's call for covering fire, and counts as covering
	/// fire when it shoots near an operative's quarry (docs/OUTPOST.md §4.5): the rifleman,
	/// the tank and the heavy gunner.
	/// </summary>
	[Export]
	public bool GivesCoveringFire;

	/// <summary>
	/// Whether it can put up structures (docs/NETCODE.md §10.5). The builder's one
	/// trait: a flag rather than a tier, because what makes a builder different is
	/// what it may be ordered to do, not how hard it is to kill.
	/// </summary>
	[Export]
	public bool CanConstruct;

	/// <summary>
	/// How far round it, measured flat, friendly units are resupplied
	/// (<see cref="Resupply"/>): the supply truck's one trait, as building is the
	/// builder's. Zero for everything else. It does not resupply itself.
	/// </summary>
	[Export]
	public float SupplyRadiusMeters;

	/// <summary>True for a unit other units come to for resupply.</summary>
	public bool IsSupply => SupplyRadiusMeters > 0f;

	/// <summary>
	/// How it fights when it has the say (docs/TACTICS.md §3): a rifleman, which is
	/// what a file that says nothing gets; the squad's gunner; a marksman; or none, for
	/// a builder, a vehicle or a truck, which keeps the behaviour it has.
	/// </summary>
	[Export]
	public UnitDoctrine Doctrine = UnitDoctrine.Rifleman;

	/// <summary>
	/// Whether its gun is on a turret that turns free of its hull (docs/UNIT_MODELS.md §3): the
	/// tank's. Its hull then faces the way it is moving and its turret what it is shooting at,
	/// and the unit snapshot carries the turret's yaw. False for everything else, which turns
	/// whole to face its target, and is what a file that says nothing gets. Where its shots
	/// come from and go is the same either way.
	/// </summary>
	[Export]
	public bool HasTurret;

	/// <summary>
	/// Whether its body faces the way it is moving rather than what it is shooting at
	/// (docs/UNIT_MODELS.md §7.3): the supply truck's, drawn as a truck with a front and a back,
	/// which turned whole to its target would be drawn driving sideways. It keeps the way it
	/// faces when it stops. A turreted unit's hull does this whatever this says
	/// (<see cref="HasTurret"/>). False for everything else, and what a file that says nothing
	/// gets. Cosmetic, as facing is: where its shots come from and go is the same either way.
	/// </summary>
	[Export]
	public bool FacesTravel;

	[ExportCategory("Presentation")]

	[Export]
	public Color Color = new(0.85f, 0.25f, 0.2f);

	/// <summary>
	/// A model a vehicle is drawn as in place of its capsule (docs/UNIT_MODELS.md §2, §7): the
	/// tank's <c>Models/Vehicles/tank/tank.glb</c>, the supply truck's
	/// <c>Models/Vehicles/supply_truck/supply_truck.glb</c>. Its origin is the unit's feet and it
	/// faces -Z, as a unit at yaw 0 does; a node in it named <c>Turret</c> is turned to the turret's yaw. Null
	/// draws the capsule. Drawn only: what it collides with and is hit as stays the capsule.
	/// </summary>
	[Export]
	public PackedScene Model;

	/// <summary>
	/// A character a unit on foot is drawn as in place of the mannequin (docs/CHARACTER_MODELS.md): a
	/// rigged humanoid whose skeleton is named as the mannequin's, Meshy's or Mixamo's — the sniper's
	/// cyborg partisan, the heavy gunner's cyborg assault. Posed as the mannequin is, by the same tree,
	/// and as tall as its capsule; drawn in its own textures, so <see cref="Color"/> no longer paints the
	/// body. Null draws the mannequin in <see cref="Color"/>. Drawn only, as <see cref="Model"/> is.
	/// </summary>
	[Export]
	public PackedScene BodyModel;

	/// <summary>
	/// What its body shows where it runs (<see cref="BodyAnimator.RunClip"/>): the mannequin's run,
	/// <see cref="BodyClip.Run"/>, which is what a file that says nothing gets; or a character's own,
	/// <see cref="BodyClip.Running"/> or <see cref="BodyClip.RifleCharge"/>.
	/// </summary>
	[Export]
	public BodyClip RunClip = BodyClip.Run;

	public byte WeaponDefinitionId => (byte)Mathf.Clamp(WeaponId, 0, SimConfig.MaxWeaponDefinitions - 1);

	/// <summary>Its body, standing and crouched (docs/TACTICS.md §5.8).</summary>
	public UnitBody ToBody() =>
		new(HeightMeters, RadiusMeters, EyeHeightMeters, CrouchHeightMeters, CrouchEyeHeightMeters);

	/// <summary>The brain's view of this unit: four radii and how it fights.</summary>
	public UnitTraits ToTraits() => new(
		SensorRadiusMeters,
		Mathf.Min(EngageRangeMeters, SensorRadiusMeters),
		ArrivalRadiusMeters,
		LeashRadiusMeters,
		Doctrine);

	/// <summary>The phase machine's view of how it flies (<see cref="Flight"/>); a cruise altitude of zero for a unit that does not.</summary>
	public FlightTraits ToFlightTraits() => new(
		CruiseAltitudeMeters,
		ClimbMetersPerSecond,
		DescentMetersPerSecond,
		ClearAltitudeMeters);

	public float AccuracyConeRadians => Spread.ConeFromDegrees(AccuracyConeDegrees);

	public int BuildTicks => Mathf.Max(WeaponStats.SecondsToTicks(BuildSeconds), 1);
}
