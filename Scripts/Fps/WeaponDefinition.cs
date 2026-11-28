using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// One weapon: what it looks like in the viewmodel, and what it does.
///
/// Was <c>Weapons</c> before M2, holding only the viewmodel and sway settings the
/// single-player tutorial needed. The combat half added here — fire mode, rate,
/// magazine, reload, and the projectile it launches — is what the simulation
/// reads, via <see cref="ToStats"/>, and it is deliberately expressed in the units
/// a designer tunes in (RPM, seconds, metres) rather than in ticks. The conversion
/// to ticks happens once, in <see cref="WeaponStats"/>, because a weapon's cadence
/// has to be a whole number of ticks to be replayable (docs/NETCODE.md §3.1).
/// </summary>
[GlobalClass]
public partial class WeaponDefinition : Resource
{
	public enum WeaponSlot
	{
		Melee,
		Sidearm,
		Large
	}

	[Export]
	public StringName Name;
	[Export]
	public WeaponSlot Slot;
	[Export]
	[ExportCategory("Weapon Orientation")]
	public Vector3 Position;
	[Export]
	public Vector3 Rotation;

	[Export]
	public Vector3 Scale;

	[Export]
	[ExportCategory("Visual Settings")]
	public Mesh Mesh;
	[Export]
	public bool Shadow;

	/// <summary>
	/// An animated first-person viewmodel, drawn in place of <see cref="Mesh"/>: a scene with an
	/// <c>AnimationPlayer</c> holding <c>idle</c>, <c>fire</c> and <c>reload</c>, and a node named
	/// <c>Muzzle</c> (or starting so) at the end of the barrel (docs/VIEWMODELS.md §3). Authored from the eye, so
	/// <see cref="Position"/> and <see cref="Rotation"/> are offsets from it — zero for one
	/// framed as it should be held. Its <c>aim</c> and <c>aim_fire</c> clips are the sights up,
	/// blended in by how far up they are, so <see cref="AimPosition"/> and
	/// <see cref="AimRotation"/> stay at zero for one that has them. Null draws <see cref="Mesh"/>.
	/// Presentation only.
	/// </summary>
	[Export]
	public PackedScene Viewmodel;

	/// <summary>
	/// The vertical field of view <see cref="Viewmodel"/> was framed at and is drawn at [deg],
	/// whatever the camera's is: the game's is wide enough to make anything held look small and
	/// stretched, and the sights' zoom is the world's and not the hands'.
	/// </summary>
	[Export]
	public float ViewmodelFovDegrees = 55f;

	/// <summary>
	/// Damage a melee swing does. A ranged weapon's damage lives on its
	/// <see cref="Projectile"/>, because that is what actually arrives.
	/// </summary>
	[Export]
	public float DamageAmount;

	[ExportCategory("Combat")]

	[Export]
	public FireMode FireMode = FireMode.Semi;

	/// <summary>
	/// Rate of fire. Quantized to whole ticks by <see cref="WeaponStats.TicksPerShot"/>,
	/// so at 60 Hz the authored value is rounded to the nearest achievable cadence.
	/// </summary>
	[Export]
	public float RoundsPerMinute = 400f;

	/// <summary>Rounds per magazine, or 0 for a weapon with nothing to run out of.</summary>
	[Export]
	public int MagazineSize = 12;

	[Export]
	public float ReloadSeconds = 1.5f;

	/// <summary>True for a weapon resolved as a swing rather than as a projectile.</summary>
	[Export]
	public bool IsMelee;

	/// <summary>Reach of a swing, from the eye.</summary>
	[Export]
	public float MeleeRangeMeters = 2.5f;

	/// <summary>
	/// Sweep radius of a swing. A hammer is a shapecast and not a ray: a melee
	/// attack that has to be aimed like a rifle is a melee attack nobody lands
	/// (docs/IMPLEMENTATION_PLAN.md §M2).
	/// </summary>
	[Export]
	public float MeleeSweepRadiusMeters = 0.35f;

	/// <summary>
	/// Half-angle of the accuracy cone, in degrees. Zero for everything M2 shipped:
	/// those four were tuned without one, and widening them is a playtest decision
	/// rather than a side effect of M3 needing cones for units
	/// (docs/IMPLEMENTATION_PLAN.md §7).
	/// </summary>
	[Export]
	public float SpreadDegrees;

	/// <summary>What this weapon launches. Null for melee.</summary>
	[Export]
	public ProjectileDefinition Projectile;

	[ExportCategory("Optics")]

	/// <summary>
	/// How much the view is magnified with the sights all the way up. 1 — the
	/// default — is a weapon that does not aim at all, which is what the mounted
	/// guns and the hammer are: a player pressing the aim button with one of those
	/// up gets nothing, rather than a magnification of one applied to everything.
	///
	/// A magnification rather than an aimed field of view, so that the number means
	/// the same thing whatever FOV the camera is carried at
	/// (<see cref="Ads.FovDegrees"/>).
	/// </summary>
	[Export]
	public float AimMagnification = 1f;

	/// <summary>
	/// Time from the hip to fully aimed, and back. Quantized to whole ticks by
	/// <see cref="WeaponStats.SecondsToTicks"/> for the reason the rate of fire is:
	/// a raise that is not a whole number of ticks cannot be reproduced from the
	/// recorded frames.
	/// </summary>
	[Export]
	public float AimSeconds = 0.2f;

	/// <summary>
	/// True for a weapon aimed through an optic. The scope's surround takes the
	/// screen once it is most of the way up and the viewmodel goes with it; a weapon
	/// with this false simply brings its own sights into the middle of the screen.
	/// </summary>
	[Export]
	public bool Scoped;

	/// <summary>
	/// Where the viewmodel is held with the sights up, in the same camera-relative
	/// space <see cref="Position"/> is authored in. Presentation only, like
	/// <see cref="Position"/> itself.
	/// </summary>
	[Export]
	public Vector3 AimPosition;

	/// <summary>The viewmodel's rotation with the sights up [rad], as <see cref="Rotation"/> is.</summary>
	[Export]
	public Vector3 AimRotation;

	[ExportCategory("Carrying")]

	/// <summary>
	/// What the weapon weighs with its first magazine [kg] (docs/LOADOUT.md §4.1).
	/// Only a primary's is counted: the hammer and the pistol are the base kit, which
	/// every kit carries.
	/// </summary>
	[Export]
	public float CarryWeightKg;

	/// <summary>Rounds one pouch of spare ammunition holds: a magazine, or two launcher grenades. 0 for none.</summary>
	[Export]
	public int PouchRounds;

	[Export]
	public float PouchWeightKg;

	[ExportCategory("Receiver")]

	/// <summary>
	/// What a request, a log and the bench call this weapon as a primary's receiver
	/// (docs/LOADOUT_V2.md LR-D3): <c>556</c>, <c>300</c>, <c>308</c>, <c>50</c>, <c>12ga</c>,
	/// <c>hesh</c>. Empty for a weapon that is not one. A receiver is the cartridge and the
	/// action; every other part of a build only scales what it sets, and the numbers it
	/// sets are this definition's: the cadence (<see cref="RoundsPerMinute"/>), the reload
	/// with the standard magazine or of one shell (<see cref="ReloadSeconds"/>), and the
	/// round's damage, penetration, muzzle velocity and blast (<see cref="Projectile"/>).
	/// The rest of this definition — its mode, magazine, sights and carry — is its
	/// reference build's (<c>WeaponCatalog.ReferenceBuild</c>), so that a demo, a unit or an
	/// old request naming the id gets the gun the build would be.
	/// </summary>
	[Export]
	public string ReceiverName = string.Empty;

	/// <summary>What the bench prints: <c>5.56 mm / .223</c>.</summary>
	[Export]
	public string ReceiverLabel = string.Empty;

	/// <summary>Projectiles one shot puts out: one, or buckshot's nine (LR-D18).</summary>
	[Export]
	public int Pellets = 1;

	/// <summary>Vertical kick of one shot with the telescoping (rifle) or full (pump) stock and the standard barrel [deg] (§4.5).</summary>
	[Export]
	public float KickDegrees;

	/// <summary>How fast the kick comes back once the shooting stops [deg/s].</summary>
	[Export]
	public float KickRecoveryDegreesPerSecond;

	/// <summary>The sideways kick of shot <c>n</c>, as a share of its vertical kick's sideways part: eight values in [-1, 1], repeated.</summary>
	[Export]
	public float[] KickYawPattern = System.Array.Empty<float>();

	/// <summary>The receiver group: upper and lower, or the action [kg].</summary>
	[Export]
	public float ReceiverWeightKg;

	/// <summary>The standard barrel [kg]; a compact or long one is a factor of it (parts.tres).</summary>
	[Export]
	public float BarrelWeightKg;

	/// <summary>
	/// Rounds a magazine holds — standard, extended, drum — or a pump's tube — short, full
	/// (LR-D5, LR-D6). Empty for a weapon that is not a receiver. The index is the build's
	/// magazine or tube byte, a protocol value: append, never reorder.
	/// </summary>
	[Export]
	public int[] Capacities = System.Array.Empty<int>();

	/// <summary>One loaded magazine or tube [kg], in <see cref="Capacities"/>' order.</summary>
	[Export]
	public float[] CapacityWeightsKg = System.Array.Empty<float>();

	/// <summary>A pump's shell carrier: the shells one rig slot holds. 0 for a rifle, whose rig items are its magazines.</summary>
	[Export]
	public int CarrierRounds;

	/// <summary>One loaded shell carrier [kg].</summary>
	[Export]
	public float CarrierWeightKg;

	/// <summary>What this receiver adds to the time it takes to raise the sights, before the other parts [s].</summary>
	[Export]
	public float ReceiverAimSeconds;

	/// <summary>Whether this weapon is a primary's receiver: it has magazine or tube sizes.</summary>
	public bool IsReceiver => Capacities is { Length: > 0 };

	/// <summary>
	/// This weapon as a receiver (docs/LOADOUT_V2.md LR-D3), for <see cref="PrimaryParts"/>:
	/// its own receiver numbers and its round's damage, penetration, muzzle velocity and
	/// blast. Null for a weapon that is not one, or one with no round.
	/// </summary>
	public ReceiverPart ToReceiverPart()
	{
		if (!IsReceiver || Projectile == null)
		{
			return null;
		}

		ProjectileStats round = Projectile.ToStats();
		return new ReceiverPart
		{
			Name = ReceiverName ?? string.Empty,
			Label = ReceiverLabel ?? string.Empty,
			TicksBetweenShots = WeaponStats.TicksPerShot(RoundsPerMinute),
			Damage = round.Damage,
			Pellets = Mathf.Max(Pellets, 1),
			Penetration = round.IsExplosive ? 0f : round.Penetration,
			Explosive = round.IsExplosive,
			MuzzleVelocity = round.MuzzleVelocity,
			KickDegrees = KickDegrees,
			RecoveryDegreesPerSecond = KickRecoveryDegreesPerSecond,
			YawPattern = (float[])(KickYawPattern ?? System.Array.Empty<float>()).Clone(),
			WeightKg = ReceiverWeightKg,
			BarrelWeightKg = BarrelWeightKg,
			Capacities = (int[])Capacities.Clone(),
			MagazineWeightsKg = (float[])(CapacityWeightsKg ?? System.Array.Empty<float>()).Clone(),
			CarrierRounds = CarrierRounds,
			CarrierWeightKg = CarrierWeightKg,
			ReloadSeconds = ReloadSeconds,
			AimSeconds = ReceiverAimSeconds,
		};
	}

	[ExportCategory("Sound")]

	/// <summary>
	/// Which placeholder firing it plays until it has a recording of its own
	/// (docs/AUDIO.md §1): <see cref="ShotKind.None"/> for a weapon that fires nothing
	/// from a muzzle — the hammer, the hand grenade, the drone, the ram. Presentation
	/// only, and never on the wire.
	/// </summary>
	[Export]
	public ShotKind Shot;

	/// <summary>
	/// The recording firing it plays, in place of the <see cref="Shot"/> placeholder
	/// (docs/AUDIO.md §4). Any <see cref="AudioStream"/> — a WAV or an Ogg, or an
	/// <c>AudioStreamRandomizer</c> over several takes. Mono: it is played in 3D at the
	/// muzzle for everyone else, and at the ear for whoever fired it. Null plays the
	/// placeholder; how far a shot carries and how loud it is are still its
	/// <see cref="Shot"/> kind's, so a weapon given a recording keeps a kind other than
	/// none — one left at none plays nothing.
	/// </summary>
	[Export]
	public AudioStream ShotSound;

	[ExportCategory("Muzzle")]

	/// <summary>
	/// Where the end of the barrel is on <see cref="Mesh"/>, in the mesh's own space (a
	/// <see cref="Viewmodel"/> carries its own, as a node named <c>Muzzle</c>…): where
	/// the local player's own muzzle flash and smoke are drawn from, and the case thrown
	/// from behind (docs/MUZZLE_EFFECTS.md §2.2). Zero takes it from the mesh's bounds —
	/// the face the camera looks out of, three quarters of the way up it — which is right
	/// for a greybox box and wants setting for a modelled weapon whose bore is elsewhere.
	/// What a weapon's shot draws is its <see cref="Shot"/> kind's; presentation only.
	/// </summary>
	[Export]
	public Vector3 ViewmodelMuzzle;

	[ExportCategory("WeaponSway")]
	[Export]
	public Vector2 SwayMin = new Vector2(-20,20);
	[ExportCategory("WeaponSway")]
	[Export]
	public Vector2 SwayMax = new Vector2(-20,20);
	[ExportCategory("WeaponSway")]
	[Export]
	public float SwayAmountPosition = 0.1f;
	[ExportCategory("WeaponSway")]
	[Export]
	public float SwayAmountRotation = 30.0f;

	[ExportCategory("WeaponSway")]
	[Export]
	public float IdleSwayAdjustment = 10.0f;

	[ExportCategory("WeaponSway")]
	[Export]
	public float IdleSwayRotationStrength = 300.0f;

	[ExportCategory("WeaponSway")]
	[Export]
	public float RandomSwayAmount = 5.0f;

	/// <summary>
	/// What raising this weapon's sights does, in ticks and magnification
	/// (<see cref="Ads"/>). A melee weapon has nothing to raise whatever else is
	/// authored on it, and so does anything left at a magnification of one.
	/// </summary>
	public AimStats ToAimStats() =>
		IsMelee || AimMagnification <= 1f
			? AimStats.None
			: new AimStats(AimMagnification, WeaponStats.SecondsToTicks(AimSeconds), Scoped);

	/// <summary>What carrying this weapon and its pouches costs (docs/LOADOUT.md §4.1).</summary>
	public CarryStats ToCarryStats() => new(CarryWeightKg, PouchRounds, PouchWeightKg);

	/// <summary>The simulation's view of this weapon: everything in ticks and rounds.</summary>
	public WeaponStats ToStats() => new(
		FireMode,
		WeaponStats.TicksPerShot(RoundsPerMinute),
		MagazineSize,
		WeaponStats.SecondsToTicks(ReloadSeconds),
		DamageAmount,
		IsMelee,
		MeleeRangeMeters,
		MeleeSweepRadiusMeters,
		Spread.ConeFromDegrees(SpreadDegrees));
}
