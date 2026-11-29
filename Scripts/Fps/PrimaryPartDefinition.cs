using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// One part of a primary build other than its receiver (docs/LOADOUT_V2.md §4.1, LR-D3): a
/// barrel, a stock or an optic, as <c>Weapons/primary/parts.tres</c> lists them. One class
/// for the three, each reading the fields that kind has; a field a kind does not read is
/// left at its default. Turned into <see cref="BarrelPart"/>, <see cref="StockPart"/> or
/// <see cref="OpticPart"/> by <see cref="PrimaryPartsDefinition.ToParts"/>.
/// </summary>
[GlobalClass]
public partial class PrimaryPartDefinition : Resource
{
	/// <summary>What a request, a log and the bench call it: <c>compact</c>, <c>telescoping</c>, <c>reflex</c>.</summary>
	[Export]
	public string Name = string.Empty;

	/// <summary>A stock's or an optic's weight [kg]. A barrel's is <see cref="WeightFactor"/> of its receiver's.</summary>
	[Export]
	public float WeightKg;

	/// <summary>Added to the time it takes to raise the sights [s]; negative for a part that is quicker.</summary>
	[Export]
	public float AimSeconds;

	[ExportCategory("Barrel")]

	/// <summary>A barrel's muzzle velocity, as a factor of its receiver's standard barrel's.</summary>
	[Export]
	public float MuzzleVelocityFactor = 1f;

	/// <summary>A barrel's weight, as a factor of its receiver's standard barrel's.</summary>
	[Export]
	public float WeightFactor = 1f;

	/// <summary>A rifle barrel's aimed cone, or a pump barrel's pellet pattern half-angle [deg] (LR-D17, LR-D18).</summary>
	[Export]
	public float ConeDegrees;

	[ExportCategory("Barrel and stock")]

	/// <summary>A barrel's or a stock's factor on the receiver's kick.</summary>
	[Export]
	public float KickFactor = 1f;

	[ExportCategory("Stock")]

	/// <summary>A stock's factor on the hip cone (LR-D17).</summary>
	[Export]
	public float HipConeFactor = 1f;

	/// <summary>Whether a pump with this stock raises its sights: a pistol grip alone cannot (§4.1).</summary>
	[Export]
	public bool RaisesSights = true;

	[ExportCategory("Optic")]

	/// <summary>An optic's magnification with the sights all the way up.</summary>
	[Export]
	public float Magnification = 1f;

	/// <summary>An optic looked through as a scope: today's overlay (<c>ScopeOverlay</c>).</summary>
	[Export]
	public bool Scoped;

	/// <summary>An optic drawn as a sight picture, a reticle ring over the view (<c>SightRing</c>, §6.3).</summary>
	[Export]
	public bool SightPicture;

	public BarrelPart ToBarrel() =>
		new(Name ?? string.Empty, MuzzleVelocityFactor, WeightFactor, KickFactor, AimSeconds, ConeDegrees);

	public StockPart ToStock() =>
		new(Name ?? string.Empty, WeightKg, KickFactor, AimSeconds, HipConeFactor, RaisesSights);

	public OpticPart ToOptic() =>
		new(Name ?? string.Empty, WeightKg, Magnification, AimSeconds, Scoped, SightPicture);
}
