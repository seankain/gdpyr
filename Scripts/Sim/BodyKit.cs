using System;

namespace Gdpyr.Sim;

/// <summary>An armour piece as a body wears it (docs/LOADOUT_V2.md LR-D7, §11 LR8): one per region, two for a pair.</summary>
public enum BodyPiece : byte
{
	Helmet,
	Vest,
	Neck,
	ArmLeft,
	ArmRight,
	Groin,
	ThighLeft,
	ThighRight,
}

/// <summary>What a pouch of the chest rig is drawn holding (docs/LOADOUT_V2.md §4.3).</summary>
public enum PouchItem : byte
{
	None,

	/// <summary>A rifle magazine.</summary>
	Magazine,

	/// <summary>A drum: one across both slots of a chest pair, drawn on the first.</summary>
	Drum,

	/// <summary>The second slot of a chest pair a drum spans: drawn as part of the drum.</summary>
	DrumSpan,

	/// <summary>A pump's shell carrier.</summary>
	ShellCarrier,

	PistolMagazine,
	Grenade,
}

/// <summary>
/// What a player's body wears and carries (docs/LOADOUT_V2.md §11 LR8, #134): the helmet, the vest and
/// the modules in their protection classes, the rig's pouches with their items, and the primary's
/// build. From the kit — on a client and in a demo the v3 record's (§10.1) — so every client draws
/// every player's armour as the server says it (D66 (a)). Drawn by tier, not by points left: armour
/// that breaks visibly is not in this plan (§13). Engine-free; <c>HumanoidRig.Wear</c> draws it.
/// </summary>
public readonly struct BodyKit : IEquatable<BodyKit>
{
	public readonly BodyArmourTier Helmet;
	public readonly BodyArmourTier Vest;
	public readonly ArmourModules Modules;
	public readonly Rig Rig;

	/// <summary>The primary as its model is (<see cref="WeaponModel.ModelKey"/>); <see cref="PrimaryBuild.None"/> for none.</summary>
	public readonly PrimaryBuild Build;

	public BodyKit(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules, Rig rig, PrimaryBuild build)
	{
		Helmet = BodyArmour.HasPiece(HitRegion.Head, helmet) ? helmet : BodyArmourTier.None;
		Vest = vest;
		Modules = modules & ArmourModules.All;
		Rig = rig;
		Build = WeaponModel.ModelKey(build);
	}

	/// <summary>A kit as worn: what a spawn, a locker or a record makes it.</summary>
	public static BodyKit Of(in LoadoutSelection kit) => new(kit.Helmet, kit.Armour, kit.Modules, kit.Rig, kit.Build);

	/// <summary>Nothing worn, nothing carried.</summary>
	public static BodyKit Bare => default;

	public static readonly BodyPiece[] Pieces =
	{
		BodyPiece.Helmet, BodyPiece.Vest, BodyPiece.Neck, BodyPiece.ArmLeft, BodyPiece.ArmRight, BodyPiece.Groin,
		BodyPiece.ThighLeft, BodyPiece.ThighRight,
	};

	/// <summary>The region a piece covers.</summary>
	public static HitRegion RegionOf(BodyPiece piece) => piece switch
	{
		BodyPiece.Helmet => HitRegion.Head,
		BodyPiece.Vest => HitRegion.Torso,
		BodyPiece.Neck => HitRegion.Neck,
		BodyPiece.ArmLeft or BodyPiece.ArmRight => HitRegion.Arms,
		BodyPiece.Groin => HitRegion.Groin,
		_ => HitRegion.Legs,
	};

	/// <summary>
	/// The tier a piece is worn at — its protection class (LR-D9: a standard helmet and every module 1,
	/// a medium vest 2, a heavy vest and helmet 3) — or <see cref="BodyArmourTier.None"/> for none.
	/// </summary>
	public BodyArmourTier TierOf(BodyPiece piece) => piece switch
	{
		BodyPiece.Helmet => Helmet,
		BodyPiece.Vest => Vest,
		BodyPiece.Neck => Has(ArmourModules.Neck),
		BodyPiece.ArmLeft or BodyPiece.ArmRight => Has(ArmourModules.Arms),
		BodyPiece.Groin => Has(ArmourModules.Groin),
		_ => Has(ArmourModules.Legs),
	};

	/// <summary>The protection class a piece is drawn in: 0 for none, else 1–3 (<see cref="BodyArmour.ProtectionClass"/>).</summary>
	public int ClassOf(BodyPiece piece) => BodyArmour.ProtectionClass(TierOf(piece));

	private BodyArmourTier Has(ArmourModules module) => (Modules & module) != 0 ? BodyArmourTier.Light : BodyArmourTier.None;

	/// <summary>What slot <paramref name="slot"/> of the rig is drawn holding: a primary spare as the build's kind.</summary>
	public PouchItem Pouch(int slot)
	{
		switch (Rig[slot])
		{
			case RigItem.Primary:
				if (Build.Platform == Platform.Pump)
				{
					return PouchItem.ShellCarrier;
				}

				if (Build.HasDrum)
				{
					// A drum fills both slots of its chest pair; the pair's first draws it.
					return Rig.IsChest(slot) && (slot & 1) == 1 && Rig[slot ^ 1] == RigItem.Primary
						? PouchItem.DrumSpan
						: PouchItem.Drum;
				}

				return PouchItem.Magazine;
			case RigItem.Pistol:
				return PouchItem.PistolMagazine;
			case RigItem.Grenade:
				return PouchItem.Grenade;
			default:
				return PouchItem.None;
		}
	}

	/// <summary>Whether a pouch is drawn in slot <paramref name="slot"/>: any item but the second half of a drum.</summary>
	public bool HasPouch(int slot) => Pouch(slot) is not (PouchItem.None or PouchItem.DrumSpan);

	public bool Equals(BodyKit other) =>
		Helmet == other.Helmet && Vest == other.Vest && Modules == other.Modules && Rig == other.Rig && Build == other.Build;

	public override bool Equals(object obj) => obj is BodyKit other && Equals(other);

	public override int GetHashCode() => HashCode.Combine(Helmet, Vest, Modules, Rig, Build);

	public static bool operator ==(BodyKit a, BodyKit b) => a.Equals(b);

	public static bool operator !=(BodyKit a, BodyKit b) => !a.Equals(b);

	public override string ToString()
	{
		var pieces = new System.Text.StringBuilder();
		foreach (BodyPiece piece in Pieces)
		{
			int c = ClassOf(piece);
			if (c > 0)
			{
				pieces.Append(pieces.Length > 0 ? " " : "").Append(piece).Append(':').Append(c);
			}
		}

		return $"{(pieces.Length > 0 ? pieces.ToString() : "no armour")} · rig {Rig} · {Build.Platform}";
	}
}
