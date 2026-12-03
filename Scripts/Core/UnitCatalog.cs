using Gdpyr.Rts;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Core;

/// <summary>
/// Every unit in the game, in a fixed order.
///
/// The same contract as <see cref="WeaponCatalog"/>, for the same reason: a unit's
/// spawn message names its kind with one byte (docs/NETCODE.md §6.1), and that
/// byte means nothing unless the server and every client resolve it to the same
/// unit. Appending is safe; reordering or removing is a wire break that will
/// silently turn somebody's riflemen into tanks.
///
/// M5's three tiers — Infantry, Technical, Tank (docs/IMPLEMENTATION_PLAN.md §M5)
/// — were two more lines in the table and two more resource files, which is the
/// point of the table; so were the builder, the supply truck, and the two units a
/// structure trains (docs/NETCODE.md §10.8).
/// </summary>
public static class UnitCatalog
{
	/// <summary>Index is the wire id. Do not reorder.</summary>
	private static readonly string[] Paths =
	{
		"res://Units/infantry.tres",  // 0 — T0 rifleman
		"res://Units/technical.tres", // 1 — T1 gun truck
		"res://Units/tank.tres",      // 2 — T2 tank
		"res://Units/builder.tres",   // 3 — builder, not a tier
		"res://Units/supply_truck.tres", // 4 — supply truck, not a tier
		"res://Units/sniper.tres",       // 5 — sniper, trained by a sniper tower
		"res://Units/heavy_gunner.tres", // 6 — heavy gunner, trained by a pillbox
		"res://Units/dropship.tres",     // 7 — dropship, not a tier
		"res://Units/scout_drone.tres",  // 8 — scout drone, trained by an outpost
		"res://Units/operative.tres",    // 9 — operative, trained by an outpost
	};

	public const byte Infantry = 0;

	/// <summary>
	/// T1. Fast, thin, and the only unit that sees appreciably further than it
	/// shoots — which is what makes it a scout rather than a cheaper tank, and the
	/// unit the fog of war argues for (docs/IMPLEMENTATION_PLAN.md §M4, §M5).
	/// </summary>
	public const byte Technical = 1;

	/// <summary>T2. Slow, blind at range, and the only thing on the field that survives being shot at.</summary>
	public const byte Tank = 2;

	/// <summary>
	/// The one unit that fights nothing it can avoid: it puts up pillboxes, sandbag
	/// walls and sniper towers (docs/NETCODE.md §10.5). Not a tier — it is
	/// deliberately absent from <see cref="Tiers"/>, which is what the computer
	/// strategist chooses its army from.
	/// </summary>
	public const byte Builder = 3;

	/// <summary>
	/// The unit other units come to for resupply (docs/HTN_BOTS.md §8, D2): friendly
	/// units inside its reach get health back as they do inside a barracks' ring
	/// (<see cref="Resupply"/>). Not a tier either, for the builder's reason: what it
	/// is for is where it stands, not what it kills.
	/// </summary>
	public const byte SupplyTruck = 4;

	/// <summary>
	/// The sniper tower's marksman on foot (docs/NETCODE.md §10.8): the tower's gun,
	/// a tighter cone than any other unit and the furthest reach, on a body softer
	/// than a rifleman's. Trained only by a finished sniper tower, never by a
	/// barracks (<see cref="UnitDefinition.TrainedInBarracks"/>).
	/// </summary>
	public const byte Sniper = 5;

	/// <summary>
	/// A gunner with a belt-fed gun (<see cref="WeaponCatalog.Lmg"/>) who keeps firing
	/// where a target went to ground (<see cref="UnitDefinition.SuppressSeconds"/>):
	/// suppressive fire. Trained only by a finished pillbox.
	/// </summary>
	public const byte HeavyGunner = 6;

	/// <summary>
	/// The vertical take-off and landing transport (docs/VEHICLES.md §8): eight seats, an
	/// airframe bullets do half to, and no gun — it never picks a target, so an attack or
	/// a defend order is somewhere to fly. It lands whenever it has nowhere to go, to be
	/// boarded or to let its riders out. Trained at the barracks; not a tier, for the
	/// builder's reason, and so no computer strategist ever buys one (V-D9).
	/// </summary>
	public const byte Dropship = 7;

	/// <summary>
	/// The outpost's hovering drone (docs/OUTPOST.md §3): no gun, far eyes from twelve
	/// metres up — what it sees the strategist sees — patrols like anything else, and
	/// carries one charge that goes off only on the strategist's strike order. Trained only
	/// by a finished outpost.
	/// </summary>
	public const byte ScoutDrone = 8;

	/// <summary>
	/// The outpost's close-quarters killer (docs/OUTPOST.md §4): fast, soft, a suppressed
	/// pistol and a knife, and tactics of its own (<see cref="UnitDoctrine.Operative"/>).
	/// Trained only by a finished outpost.
	/// </summary>
	public const byte Operative = 9;

	/// <summary>The three fighting tiers in order, which is the order the strategist's build keys are in.</summary>
	public static readonly byte[] Tiers = { Infantry, Technical, Tank };

	public static UnitDefinition[] Definitions { get; private set; } = System.Array.Empty<UnitDefinition>();

	/// <summary>The brain's view of each unit, parallel to <see cref="Definitions"/>.</summary>
	public static UnitTraits[] Traits { get; private set; } = System.Array.Empty<UnitTraits>();

	/// <summary>How each unit flies, parallel to <see cref="Definitions"/>; a cruise altitude of zero for the ones that do not.</summary>
	public static FlightTraits[] FlightTraits { get; private set; } = System.Array.Empty<FlightTraits>();

	/// <summary>How each unit paces its trigger (docs/ENGAGEMENT.md §4.1), parallel to <see cref="Definitions"/>.</summary>
	public static FireDisciplineTraits[] Discipline { get; private set; } = System.Array.Empty<FireDisciplineTraits>();

	/// <summary>How each unit aims under hit tokens (docs/ENGAGEMENT.md §4.2), parallel to <see cref="Definitions"/>.</summary>
	public static TokenAimTraits[] TokenAim { get; private set; } = System.Array.Empty<TokenAimTraits>();

	public static bool IsLoaded { get; private set; }

	public static int Count => Definitions.Length;

	/// <summary>
	/// Loads the catalog. Called once, from the unit manager's <c>_Ready</c>, on
	/// servers and clients alike: a client needs the mesh and the colour, and a
	/// headless server needs the numbers (docs/DEPLOYMENT.md §2).
	/// </summary>
	public static void Load()
	{
		if (IsLoaded)
		{
			return;
		}

		var definitions = new UnitDefinition[Paths.Length];
		var traits = new UnitTraits[Paths.Length];
		var flight = new FlightTraits[Paths.Length];
		var discipline = new FireDisciplineTraits[Paths.Length];
		var tokenAim = new TokenAimTraits[Paths.Length];

		for (int i = 0; i < Paths.Length; i++)
		{
			var definition = GD.Load<UnitDefinition>(Paths[i]);
			if (definition == null)
			{
				// Fatal on purpose, exactly as for a missing weapon: a build that
				// disagrees about what id `i` is will spawn the wrong thing and nobody
				// will be able to account for it.
				GD.PushError($"[rts] unit {i} missing at {Paths[i]}");
				continue;
			}

			definitions[i] = definition;
			traits[i] = definition.ToTraits();
			flight[i] = definition.ToFlightTraits();
			discipline[i] = definition.ToFireDiscipline();
			tokenAim[i] = definition.ToTokenAim();
		}

		Definitions = definitions;
		Traits = traits;
		FlightTraits = flight;
		Discipline = discipline;
		TokenAim = tokenAim;
		IsLoaded = true;
	}

	public static UnitDefinition Definition(byte id) => id < Definitions.Length ? Definitions[id] : null;

	public static UnitTraits TraitsFor(byte id) => id < Traits.Length ? Traits[id] : default;

	public static FlightTraits FlightTraitsFor(byte id) => id < FlightTraits.Length ? FlightTraits[id] : default;

	public static FireDisciplineTraits DisciplineFor(byte id) => id < Discipline.Length ? Discipline[id] : default;

	public static TokenAimTraits TokenAimFor(byte id) => id < TokenAim.Length ? TokenAim[id] : TokenAimTraits.None;

	public static string NameOf(byte id) => Definition(id)?.Name.ToString() ?? $"#{id}";

	public static bool IsBuildable(byte id) => id < Definitions.Length && Definitions[id] != null;

	/// <summary>Whether units of this kind can be sent to put a structure up.</summary>
	public static bool CanConstruct(byte id) => Definition(id)?.CanConstruct ?? false;

	/// <summary>Whether units of this kind resupply the units round them (<see cref="UnitDefinition.SupplyRadiusMeters"/>).</summary>
	public static bool IsSupply(byte id) => Definition(id)?.IsSupply ?? false;

	/// <summary>
	/// How many units ride in one of this kind (<see cref="UnitDefinition.Seats"/>,
	/// docs/VEHICLES.md V-D2), clamped to <see cref="SimConfig.MaxPassengers"/>; 0 for
	/// anything that carries nobody.
	/// </summary>
	public static int SeatsOf(byte id) => Mathf.Clamp(Definition(id)?.Seats ?? 0, 0, SimConfig.MaxPassengers);

	/// <summary>
	/// Whether units of this kind can get into a vehicle (V-D1): anything on foot.
	/// No vehicle carries a vehicle.
	/// </summary>
	public static bool CanRide(byte id) => Definition(id) is { IsVehicle: false };

	/// <summary>
	/// Whether units of this kind fly (<see cref="UnitDefinition.CruiseAltitudeMeters"/>,
	/// docs/VEHICLES.md §8): the dropship.
	/// </summary>
	public static bool IsAircraft(byte id) => Definition(id)?.IsAircraft ?? false;

	/// <summary>Whether a barracks trains units of this kind, rather than only a structure (docs/NETCODE.md §10.8).</summary>
	public static bool IsTrainedInBarracks(byte id) => Definition(id)?.TrainedInBarracks ?? false;

	public static int CostOf(byte id) => Definition(id)?.Cost ?? int.MaxValue;

	/// <summary>
	/// Clamps a unit id that arrived from a client. A strategist picks what to
	/// queue, so "unit 200" is something the server has to answer for
	/// (docs/NETCODE.md §1).
	/// </summary>
	public static bool TrySanitize(byte requested, out byte id)
	{
		id = IsBuildable(requested) ? requested : Infantry;
		return IsBuildable(id);
	}
}
