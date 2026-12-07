using System;

namespace Gdpyr.Sim;

/// <summary>
/// A ground-force player's vest (docs/LOADOUT.md L-D6). Chosen with the kit and
/// carried on the record from L1; what one absorbs is <c>BodyArmour</c>'s, from L3.
/// Named apart from <see cref="Armour"/>, the rule for tanks and structures.
/// </summary>
public enum BodyArmourTier : byte
{
	None = 0,
	Light = 1,
	Medium = 2,
	Heavy = 3,
}

/// <summary>
/// What carrying a weapon costs and what a pouch of its ammunition holds
/// (docs/LOADOUT.md §4.1). Per weapon, authored on its definition and loaded beside
/// its <see cref="WeaponStats"/>, so every process weighs a kit the same.
/// </summary>
public readonly struct CarryStats
{
	/// <summary>The weapon itself, with its first magazine.</summary>
	public readonly float WeightKg;

	/// <summary>Rounds one pouch holds: a magazine, or two launcher grenades. 0 for a weapon with no pouches.</summary>
	public readonly int PouchRounds;

	public readonly float PouchWeightKg;

	public CarryStats(float weightKg, int pouchRounds, float pouchWeightKg)
	{
		WeightKg = MathF.Max(weightKg, 0f);
		PouchRounds = Math.Max(pouchRounds, 0);
		PouchWeightKg = MathF.Max(pouchWeightKg, 0f);
	}
}

/// <summary>
/// The loadout's rules (docs/LOADOUT.md §4.1): what a kit may hold, what it weighs,
/// how fast it lets its carrier move and how many spare rounds it comes with.
///
/// Engine-free, and handed the catalog's numbers rather than reading them, because
/// the server and the owning client both derive a player's speed and reserve from
/// these and they have to agree to the round (docs/NETCODE.md §3.1).
/// </summary>
public static class Loadout
{
	/// <summary>
	/// A large slot with nothing in it: no primary (L-D1). Not a catalog id, and the
	/// one value outside the catalog a sanitized kit may hold.
	/// </summary>
	public const byte NoPrimary = byte.MaxValue;

	/// <summary>
	/// Pouches a kit has, each a reload of the primary or a hand grenade (L-D1). Nine,
	/// so the default kit below keeps today's three grenades with one to spare.
	/// </summary>
	public const int PouchSlots = 9;

	/// <summary>
	/// Spare magazines in the default kit (L-D3): the fewest that cover the 95th
	/// percentile of rifle rounds bots fired in a life, 170 (docs/LOADOUT.md L0).
	/// </summary>
	public const int DefaultMagazines = 5;

	/// <summary>Grenades in the default kit: today's three.</summary>
	public const int DefaultGrenades = SimConfig.MaxGrenades;

	/// <summary>The hammer, the pistol and its magazines, which every kit carries.</summary>
	public const float BaseKitWeightKg = 2f;

	/// <summary>One hand grenade in its pouch.</summary>
	public const float GrenadeWeightKg = 0.4f;

	/// <summary>Speed lost per kilogram over the default kit, and gained per kilogram under it (L-D4).</summary>
	public const float SpeedPerKg = 0.02f;

	public const float MinSpeedScale = 0.70f;
	public const float MaxSpeedScale = 1.12f;

	/// <summary>
	/// The primaries a kit may name, as a request spells them: "none", then the large
	/// weapons in the order <c>WeaponCatalog.LargeWeapons</c> holds them, which is a
	/// protocol constant (docs/NETCODE.md §10.6).
	/// </summary>
	public static readonly string[] PrimaryNames = { "none", "dmr", "rifle", "launcher" };

	/// <summary>
	/// The vests' tiers by name, by <see cref="BodyArmourTier"/>: how a piece is written. A kit
	/// names its armour by layer, which is never none (<see cref="ArmourLayers.Names"/>).
	/// </summary>
	public static readonly string[] ArmourNames = { "none", "light", "medium", "heavy" };

	private static readonly float[] VestWeightsKg = { 0f, 3f, 6f, 10f };

	/// <summary>A vest's weight [kg]; nothing for no vest, or for a tier this build does not have.</summary>
	public static float VestWeightKg(BodyArmourTier tier) =>
		(byte)tier < VestWeightsKg.Length ? VestWeightsKg[(byte)tier] : 0f;

	/// <summary>
	/// Clamps a kit to one this build can spawn (§4.1). A primary that is not a large
	/// weapon becomes <paramref name="unknownLarge"/> — the rifle, as before L1 — and
	/// <see cref="NoPrimary"/> is kept; no primary carries no magazines; at most
	/// <see cref="SimConfig.MaxGrenades"/> grenades; magazines are trimmed before
	/// grenades to fit <see cref="PouchSlots"/>; a vest this build has no tier for is
	/// none. The melee and sidearm slots are the caller's, as the catalog's ids are.
	/// </summary>
	public static LoadoutSelection Sanitize(LoadoutSelection kit, ReadOnlySpan<byte> largeWeapons, byte unknownLarge)
	{
		if (kit.Large != NoPrimary && IndexOf(kit.Large, largeWeapons) < 0)
		{
			kit.Large = unknownLarge;
		}

		kit.Grenades = (byte)Math.Min((int)kit.Grenades, SimConfig.MaxGrenades);
		kit.Magazines = kit.Large == NoPrimary
			? (byte)0
			: (byte)Math.Min((int)kit.Magazines, PouchSlots - kit.Grenades);

		if (kit.Armour > BodyArmourTier.Heavy)
		{
			kit.Armour = BodyArmourTier.None;
		}

		return kit;
	}

	/// <summary>
	/// Whether <see cref="Sanitize"/> would leave a kit's choices as they are — the
	/// primary, the pouches and the vest — which is what a locker asks of a request
	/// rather than trimming it (docs/LOADOUT.md §5.3): a kit the asker did not mean is
	/// worse than a refusal that says why. The melee and sidearm slots are not the
	/// asker's to choose and are not compared.
	/// </summary>
	public static bool IsValid(in LoadoutSelection kit, ReadOnlySpan<byte> largeWeapons)
	{
		// An unknown primary is sanitized to none here, never to itself, so it is unequal.
		LoadoutSelection sane = Sanitize(kit, largeWeapons, NoPrimary);
		return sane.Large == kit.Large && sane.Magazines == kit.Magazines && sane.Grenades == kit.Grenades
			&& sane.Armour == kit.Armour;
	}

	/// <summary>Where <paramref name="id"/> is in <paramref name="largeWeapons"/>, or -1.</summary>
	public static int IndexOf(byte id, ReadOnlySpan<byte> largeWeapons)
	{
		for (int i = 0; i < largeWeapons.Length; i++)
		{
			if (largeWeapons[i] == id)
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>
	/// What a kit taken at a locker leaves in the large slot (L-D10): a different
	/// primary comes with a full magazine and full pouches, as at a spawn; the same one
	/// keeps its magazine and its spare rounds — fewer pouches lose what no longer
	/// fits, and more come empty, left to the locker's resupply. Opening the panel under
	/// fire then cannot refill what the resupply's lockout would have refused.
	/// </summary>
	public static WeaponState RefitPrimary(in WeaponState carried, in LoadoutSelection kit, in WeaponStats stats,
		in CarryStats carry)
	{
		if (!kit.HasPrimary)
		{
			return WeaponState.Empty;
		}

		if (carried.DefinitionId != kit.Large)
		{
			return WeaponState.Ready(kit.Large, stats, ReserveFor(kit, carry));
		}

		WeaponState kept = carried;
		if (!kept.HasUnlimitedReserve)
		{
			kept.Reserve = (short)Math.Min((int)kept.Reserve, ReserveFor(kit, carry));
		}

		return kept;
	}

	/// <summary>
	/// The grenades a kit taken at a locker leaves: those carried, up to its grenade
	/// pouches. A pouch added is empty until resupplied, as a magazine's is (L-D10).
	/// </summary>
	public static byte RefitGrenades(byte carried, in LoadoutSelection kit) => Math.Min(carried, kit.Grenades);

	/// <summary>
	/// The vest a kit taken at a locker leaves (L-D10): a different one full, as at a
	/// spawn; the same one with the points it has left, which only the resupply puts
	/// back (<see cref="LockerSupply.Step"/>). Taking off a vest and putting it back on is two kits and two tiers,
	/// and so a full vest — as walking away from the locker and back is not.
	/// </summary>
	public static BodyArmourState RefitVest(in BodyArmourState worn, in LoadoutSelection kit) =>
		worn.Tier == kit.Armour ? new BodyArmourState(worn.Tier, worn.Points) : BodyArmourState.Full(kit.Armour);

	/// <summary>
	/// What a kit weighs [kg]: the base kit, the primary and its pouches, the grenades
	/// and the vest. <paramref name="carry"/> is indexed by weapon id, as the catalog is.
	/// </summary>
	public static float WeightKg(in LoadoutSelection kit, ReadOnlySpan<CarryStats> carry)
	{
		float kg = BaseKitWeightKg + (kit.Grenades * GrenadeWeightKg) + VestWeightKg(kit.Armour);
		if (kit.Large != NoPrimary && kit.Large < carry.Length)
		{
			CarryStats primary = carry[kit.Large];
			kg += primary.WeightKg + (kit.Magazines * primary.PouchWeightKg);
		}

		return kg;
	}

	/// <summary>
	/// L-D4's line: 1 at the default kit's weight, 2 % faster for every kilogram under
	/// it and 2 % slower for every one over, between 0.70 and 1.12. The reference is
	/// handed in rather than written down, so that the default kit is exactly 1 however
	/// the weights are tuned.
	/// </summary>
	public static float SpeedScale(float weightKg, float referenceKg) =>
		Math.Clamp(1f + (SpeedPerKg * (referenceKg - weightKg)), MinSpeedScale, MaxSpeedScale);

	/// <summary>The spare rounds a kit's primary starts with: a pouch's rounds for each magazine pouch.</summary>
	public static int ReserveFor(in LoadoutSelection kit, in CarryStats primary) =>
		kit.Large == NoPrimary ? 0 : kit.Magazines * primary.PouchRounds;

	// ---- loadout v2 (docs/LOADOUT_V2.md §4.3, §4.4, LR-D10–LR-D14, #115) ------------
	// The kit as a build, an armour set and a rig. These read LoadoutSelection's v2 fields
	// only; the v1 rules above stay what the game runs on until LR3 (#120).

	/// <summary>Rounds in one pistol magazine, loaded or spare (LR-D14).</summary>
	public const int PistolMagazineRounds = 12;

	/// <summary>One loaded pistol magazine on the rig [kg].</summary>
	public const float PistolMagazineWeightKg = 0.25f;

	/// <summary>Pistol magazines in the default rig (LR-D10): W5 and W6.</summary>
	public const int DefaultPistolMagazines = 2;

	/// <summary>
	/// The default kit (LR-D10, docs/ARMOUR_LAYERS.md §2): the default build, the light armour
	/// layer — a standard helmet and a light vest — and the default rig: 14.2 kg, the speed
	/// line's reference, of which 9.8 kg is equipment, the stamina drain's. The v1 fields and the
	/// melee and sidearm ids are left at zero: they are the catalog's, which this does not know.
	/// </summary>
	public static LoadoutSelection DefaultKit => ArmourLayers.Wear(new LoadoutSelection
	{
		Build = PrimaryBuild.Default,
		Rig = Rig.Default,
	}, ArmourLayers.Default);

	/// <summary>The armour a kit puts on at a spawn: every piece full.</summary>
	public static ArmourSet ArmourOf(in LoadoutSelection kit) => ArmourSet.Full(kit.Helmet, kit.Armour, kit.Modules);

	/// <summary>
	/// Why a kit's v2 choices cannot be worn, or none (docs/LOADOUT_V2.md §5.2, LR-D21): a build
	/// <see cref="PrimaryBuild.IsValid"/> refuses is <see cref="KitRefusal.BadBuild"/>; a rig that
	/// does not fit it <see cref="KitRefusal.RigFull"/>; armour that is not exactly one of the
	/// three layers (<see cref="ArmourLayers.IsWorn"/>, docs/ARMOUR_LAYERS.md §2) — no vest, a
	/// helmet or a module the layer does not wear — <see cref="KitRefusal.Invalid"/>. The one
	/// validator a person's screen, a bot and an agent are all held to.
	/// </summary>
	public static KitRefusal Check(in LoadoutSelection kit, PrimaryParts parts)
	{
		if (!PrimaryBuild.IsValid(kit.Build, parts))
		{
			return KitRefusal.BadBuild;
		}

		if (!Rig.Fits(kit.Rig, kit.Build))
		{
			return KitRefusal.RigFull;
		}

		return ArmourLayers.IsWorn(kit) ? KitRefusal.None : KitRefusal.Invalid;
	}

	/// <summary>
	/// A kit in the old form — a primary, so many magazines and grenades, a vest — as a v2 kit
	/// (docs/LOADOUT_V2.md §9): <paramref name="build"/> for the primary, the magazines,
	/// grenades and the default kit's two pistol magazines laid on the rig in that order
	/// (<see cref="Rig.Of"/>), and the armour layer the vest names (docs/ARMOUR_LAYERS.md §6) —
	/// the default, light, for no vest. What the console, the agent's old <c>loadout</c> form,
	/// the bots' role kits and the old panel ask in, until their v2 forms (LR6, LR9).
	/// </summary>
	public static LoadoutSelection FromV1(in LoadoutSelection v1, in PrimaryBuild build) => ArmourLayers.Wear(
		new LoadoutSelection
		{
			Melee = v1.Melee,
			Sidearm = v1.Sidearm,
			Build = build,
			Rig = Rig.Of(build.HasPrimary ? v1.Magazines : 0, v1.Grenades, DefaultPistolMagazines, build.HasDrum),
		},
		ArmourLayers.LayerOf(v1));

	/// <summary>
	/// What the primary is after a kit is taken at a locker (LR-D22): the same receiver with
	/// the same magazine or tube keeps its magazine and its spare rounds, losing what fewer
	/// spares no longer hold — more come empty, left to the resupply; a different one comes
	/// full, as at a spawn; none is nothing. <paramref name="definitionId"/> is the new build's
	/// receiver's catalog id.
	/// </summary>
	public static WeaponState RefitPrimary(in WeaponState carried, in PrimaryBuild was, in LoadoutSelection kit,
		byte definitionId, PrimaryParts parts)
	{
		if (!kit.Build.HasPrimary)
		{
			return WeaponState.Empty;
		}

		PrimaryStats stats = PrimaryBuild.Stats(kit.Build, parts);
		int reserve = PrimaryReserve(kit, parts);
		bool same = !carried.IsEmpty && carried.DefinitionId == definitionId && was.Platform == kit.Build.Platform
			&& was.Receiver == kit.Build.Receiver && PrimaryBuild.Stats(was, parts).Capacity == stats.Capacity;
		if (!same)
		{
			return WeaponState.Ready(definitionId, stats.Weapon, reserve);
		}

		WeaponState kept = carried;
		kept.Ammo = (short)Math.Min((int)kept.Ammo, stats.Capacity);
		if (!kept.HasUnlimitedReserve)
		{
			kept.Reserve = (short)Math.Min((int)kept.Reserve, reserve);
		}

		return kept;
	}

	/// <summary>The pistol after a kit is taken (LR-D22): its magazine kept, its spare rounds up to the new rig's pistol magazines.</summary>
	public static WeaponState RefitSidearm(in WeaponState carried, in LoadoutSelection kit)
	{
		WeaponState kept = carried;
		if (!kept.HasUnlimitedReserve)
		{
			kept.Reserve = (short)Math.Min((int)kept.Reserve, PistolReserve(kit));
		}

		return kept;
	}

	/// <summary>The grenades after a kit is taken: those carried, up to the new rig's.</summary>
	public static byte RefitGrenadesV2(byte carried, in LoadoutSelection kit) =>
		(byte)Math.Min((int)carried, GrenadesOf(kit));

	/// <summary>
	/// The armour after a kit is taken (LR-D22): a piece kept keeps its points, which only the
	/// resupply puts back; a piece changed or added comes full; a piece taken off is gone.
	/// </summary>
	public static ArmourSet RefitArmour(in ArmourSet worn, in LoadoutSelection kit)
	{
		ArmourSet full = ArmourOf(kit);
		ArmourSet kept = full;
		for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
		{
			BodyArmourState was = worn[region];
			if (was.Tier == full[region].Tier)
			{
				ArmourSet.Piece(ref kept, region) = new BodyArmourState(region, was.Tier, was.Points);
			}
		}

		return kept;
	}

	/// <summary>Whether a kit's v2 choices can be worn: the build valid, the rig fitting it, the armour one of the three layers.</summary>
	public static bool IsValid(in LoadoutSelection kit, PrimaryParts parts) =>
		PrimaryBuild.IsValid(kit.Build, parts) && Rig.Fits(kit.Rig, kit.Build) && ArmourLayers.IsWorn(kit);

	/// <summary>
	/// A kit's v2 choices trimmed to ones that can be worn: the build sanitized, the rig
	/// trimmed to fit it (<see cref="Rig.Sanitize"/>), and the armour the layer its vest names —
	/// the light layer for no vest (<see cref="ArmourLayers.LayerOf(in LoadoutSelection)"/>),
	/// with that layer's helmet and modules whatever the kit had. The v1 fields are left as they are.
	/// </summary>
	public static LoadoutSelection Sanitize(LoadoutSelection kit, PrimaryParts parts)
	{
		kit.Build = PrimaryBuild.Sanitize(kit.Build, parts);
		kit.Rig = Rig.Sanitize(kit.Rig, kit.Build);
		return ArmourLayers.Wear(kit, ArmourLayers.LayerOf(kit));
	}

	/// <summary>
	/// What a kit weighs [kg] (§4.4): its equipment (<see cref="EquipmentKg"/>) and its armour
	/// pieces. Where an item sits on the rig does not change it.
	/// </summary>
	public static float WeightKg(in LoadoutSelection kit, PrimaryParts parts) =>
		EquipmentKg(kit, parts) + ArmourOf(kit).WeightKg;

	/// <summary>
	/// What a kit's equipment weighs [kg] (docs/ARMOUR_LAYERS.md §3.2): everything but the
	/// armour — the base kit, the build loaded, each primary spare (a magazine, a drum or a shell
	/// carrier), each pistol magazine and each grenade. What the stamina drain is graded by,
	/// beside the layer.
	/// </summary>
	public static float EquipmentKg(in LoadoutSelection kit, PrimaryParts parts)
	{
		PrimaryStats primary = PrimaryBuild.Stats(kit.Build, parts);
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
		return BaseKitWeightKg + primary.WeightKg + (counts.Primary * primary.Carry.PouchWeightKg)
			+ (counts.Pistol * PistolMagazineWeightKg) + (counts.Grenades * GrenadeWeightKg);
	}

	/// <summary>The default kit's weight: the speed line's reference (LR-D19), computed so the default kit is exactly 1.</summary>
	public static float ReferenceKg(PrimaryParts parts) => WeightKg(DefaultKit, parts);

	/// <summary>The default kit's equipment: the stamina drain's reference, computed so the default kit's equipment factor is exactly 1.</summary>
	public static float ReferenceEquipmentKg(PrimaryParts parts) => EquipmentKg(DefaultKit, parts);

	/// <summary>
	/// How a kit lets its carrier move beyond the weight line (docs/ARMOUR_LAYERS.md §4): its
	/// layer's sprint and slide, and the stamina a tick of sprint drains for its layer and its
	/// equipment against <paramref name="referenceEquipmentKg"/>.
	/// </summary>
	public static Mobility MobilityOf(in LoadoutSelection kit, PrimaryParts parts, float referenceEquipmentKg) =>
		Mobility.Of(ArmourLayers.LayerOf(kit), EquipmentKg(kit, parts), referenceEquipmentKg);

	/// <summary>The primary's spare rounds when full: its spares on the rig × what one holds (LR-D15: a pool).</summary>
	public static int PrimaryReserve(in LoadoutSelection kit, PrimaryParts parts) =>
		kit.Build.HasPrimary
			? Rig.Counts(kit.Rig, kit.Build).Primary * PrimaryBuild.Stats(kit.Build, parts).Carry.PouchRounds
			: 0;

	/// <summary>
	/// The pistol's spare rounds (LR-D14): twelve for each pistol magazine on the rig, on top
	/// of the twelve loaded. A unit's weapon, a mounted gun and the hammer keep the
	/// unlimited reserve (<see cref="WeaponState.Ready"/>'s -1); only a player's pistol is
	/// armed from this.
	/// </summary>
	public static int PistolReserve(in LoadoutSelection kit) => kit.Rig.Count(RigItem.Pistol) * PistolMagazineRounds;

	/// <summary>The grenades a life starts with: the rig's.</summary>
	public static int GrenadesOf(in LoadoutSelection kit) => kit.Rig.Count(RigItem.Grenade);

	/// <summary>A player's pistol at a spawn: a loaded magazine and the rig's spares (LR-D14).</summary>
	public static WeaponState ArmSidearm(byte pistol, in WeaponStats stats, in LoadoutSelection kit) =>
		WeaponState.Ready(pistol, stats, PistolReserve(kit));

	/// <summary>
	/// A player's primary at a spawn: the build's stats, a full magazine or tube, and the
	/// rig's spares as the reserve. <paramref name="definitionId"/> is the receiver's catalog
	/// id, which LR2 (#119) assigns.
	/// </summary>
	public static WeaponState ArmPrimary(byte definitionId, in LoadoutSelection kit, PrimaryParts parts) =>
		kit.Build.HasPrimary
			? WeaponState.Ready(definitionId, PrimaryBuild.Stats(kit.Build, parts).Weapon, PrimaryReserve(kit, parts))
			: WeaponState.Empty;

	/// <summary>
	/// Reads a kit spelt out — by a console line, a scenario or an agent's request —
	/// into a selection, refusing rather than trimming one that breaks a rule, so that
	/// whoever asked is told which. <paramref name="largeWeapons"/> is the catalog's
	/// large weapons, in <see cref="PrimaryNames"/>' order after "none".
	/// </summary>
	public static bool TryParse(string primary, int magazines, int grenades, string armour,
		ReadOnlySpan<byte> largeWeapons, out LoadoutSelection kit, out string error)
	{
		kit = default;
		int choice = Array.IndexOf(PrimaryNames, primary?.ToLowerInvariant());
		if (choice < 0 || choice > largeWeapons.Length)
		{
			error = $"primary is {string.Join(", ", PrimaryNames)}, not '{primary}'";
			return false;
		}

		// The armour is a layer (docs/ARMOUR_LAYERS.md §6): light, medium or heavy. The old
		// form's "none" is no longer a kit, and is refused rather than read as one.
		if (!ArmourLayers.TryParse(armour ?? ArmourLayers.NameOf(ArmourLayers.Default), out BodyArmourTier layer))
		{
			error = $"armour is {string.Join(", ", ArmourLayers.Names)}, not '{armour}'";
			return false;
		}

		if (grenades < 0 || grenades > SimConfig.MaxGrenades)
		{
			error = $"grenades is 0 to {SimConfig.MaxGrenades}, not {grenades}";
			return false;
		}

		if (magazines < 0 || magazines + grenades > PouchSlots)
		{
			error = $"{magazines} magazines and {grenades} grenades do not fit {PouchSlots} pouches";
			return false;
		}

		if (choice == 0 && magazines > 0)
		{
			error = "no primary carries no magazines";
			return false;
		}

		kit = new LoadoutSelection
		{
			Large = choice == 0 ? NoPrimary : largeWeapons[choice - 1],
			Magazines = (byte)magazines,
			Grenades = (byte)grenades,
			Armour = layer,
		};
		error = null;
		return true;
	}
}
