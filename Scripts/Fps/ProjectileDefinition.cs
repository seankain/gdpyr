using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// What a weapon launches: a projectile's mass, size, drag and muzzle velocity,
/// plus what it does on arrival.
///
/// Separate from <see cref="WeaponDefinition"/> because the simulation addresses
/// projectiles by their own byte id on the wire (docs/NETCODE.md §4.2) and because
/// ballistics are tuned against the table in docs/NETCODE.md §4.4, which is about
/// rounds and not about the guns that fire them.
///
/// Every number here is a gameplay knob. Muzzle velocity especially: at realistic
/// speeds the travel time this whole system exists to model is invisible, so
/// expect to run 200–400 m/s rather than 940 (docs/NETCODE.md §4.4).
/// </summary>
[GlobalClass]
public partial class ProjectileDefinition : Resource
{
	[Export]
	public StringName Name;

	[ExportCategory("Ballistics")]

	[Export]
	public float MassGrams = 4f;

	[Export]
	public float RadiusMillimeters = 2.8f;

	/// <summary>
	/// The dimensionless C_d of the drag equation. The pyrrhic implementation this
	/// was ported from passed a G1 ballistic coefficient in here, which is a
	/// different quantity and silently mis-scales drag; see
	/// <see cref="ProjectileParams"/>.
	/// </summary>
	[Export]
	public float DragCoefficient = 0.295f;

	[Export]
	public float MuzzleVelocity = 400f;

	[Export]
	public float LifetimeSeconds = SimConfig.MaxProjectileLifetimeSeconds;

	[ExportCategory("Damage")]

	[Export]
	public float Damage = 25f;

	/// <summary>Blast radius, or 0 for a round that only damages what it strikes.</summary>
	[Export]
	public float ExplosionRadiusMeters;

	[Export]
	public float ExplosionDamage;

	/// <summary>
	/// The projectile's own radius for hit tests. A bullet is a ray; a grenade has a
	/// body, and testing one as a ray makes it pass through a shoulder.
	/// </summary>
	[Export]
	public float SweepRadiusMeters;

	/// <summary>
	/// True for a round on a fuse — the hand grenade (docs/NETCODE.md §10.9). It stops
	/// where it lands instead of going off, and detonates when
	/// <see cref="LifetimeSeconds"/> runs out, which is then its fuse.
	/// </summary>
	[Export]
	public bool Fused;

	/// <summary>
	/// Share of its damage — direct and blast — a vehicle takes, on top of the
	/// vehicle's own armour. One for everything but the anti-personnel hand grenade.
	/// </summary>
	[Export]
	public float VehicleDamageScale = 1f;

	/// <summary>The same share for a structure.</summary>
	[Export]
	public float StructureDamageScale = 1f;

	/// <summary>
	/// A direct hit's damage on a crew vehicle — the ground force's 4x4 or helicopter — in
	/// place of <see cref="Damage"/>, when above zero (docs/GROUND_VEHICLES.md GV-D10). The
	/// tank's round sets it high enough to destroy either; its blast is unchanged.
	/// </summary>
	[Export]
	public float VehicleImpactDamage;

	/// <summary>
	/// Against body armour's protection classes (docs/LOADOUT_V2.md LR-D9, §4.6): 1, the
	/// default, for every round that existed before builds, so the units' 5.56 and 7.62 meet
	/// armour as they did; a build's round carries its receiver's — .300 1.5, .308 3.0,
	/// .50 5.0, buckshot and HESH 0. A blast ignores it.
	/// </summary>
	[Export]
	public float Penetration = ProjectileStats.DefaultPenetration;

	[ExportCategory("Tracer")]

	[Export]
	public Color TracerColor = new(1f, 0.85f, 0.4f);

	[Export]
	public float TracerLengthMeters = 1.2f;

	[Export]
	public float TracerRadiusMeters = 0.03f;

	[ExportCategory("Explosion")]

	/// <summary>
	/// What its going off looks like (docs/EFFECTS.md §2.1): presentation only, and
	/// never on the wire. <see cref="ExplosionKind.None"/> for a round that only stops;
	/// a round that explodes and names none is drawn as
	/// <see cref="Explosions.Unidentified"/>.
	/// </summary>
	[Export]
	public ExplosionKind Explosion;

	/// <summary>
	/// Whether it lets out a smoke cloud where its fuse runs out (docs/OUTPOST.md §4.3):
	/// the smoke grenade. The cloud's size and how long it stands are
	/// <see cref="SmokeRules"/>'s, one rule for every peer and the tests.
	/// </summary>
	[Export]
	public bool MakesSmoke;

	[ExportCategory("Sound")]

	/// <summary>
	/// Which placeholder it plays going past the listener until it has a recording of
	/// its own (docs/AUDIO.md §2): <see cref="FlybyKind.None"/> for a round nobody hears
	/// go by — a thrown grenade, a drone's warhead. Presentation only, and never on the wire.
	/// </summary>
	[Export]
	public FlybyKind Flyby;

	/// <summary>
	/// The recording it plays going past, in place of the <see cref="Flyby"/> placeholder
	/// (docs/AUDIO.md §4): mono, played in 3D where the round came closest. Null plays the
	/// placeholder; how near a round has to come to be heard is still its
	/// <see cref="Flyby"/> kind's, so a round given a recording keeps a kind other than none.
	/// </summary>
	[Export]
	public AudioStream FlybySound;

	public ProjectileStats ToStats() => new(
		ProjectileParams.FromGramsAndMillimeters(MassGrams, RadiusMillimeters, DragCoefficient),
		MuzzleVelocity,
		Damage,
		ExplosionRadiusMeters,
		ExplosionDamage,
		LifetimeSeconds,
		SweepRadiusMeters,
		Fused,
		VehicleDamageScale,
		StructureDamageScale,
		VehicleImpactDamage,
		MakesSmoke,
		Penetration);
}
