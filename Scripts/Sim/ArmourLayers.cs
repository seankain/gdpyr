using System;

namespace Gdpyr.Sim;

/// <summary>
/// The armour a kit chooses (docs/ARMOUR_LAYERS.md §2): one of three layers — light, medium or
/// heavy — each a fixed set of the pieces <see cref="BodyArmour"/> resolves a hit against. A
/// layer is named by the tier of its vest, and the vest's tier is how a kit carries it
/// (<see cref="LoadoutSelection.Armour"/>): the helmet and the modules follow from it, so a kit
/// names one word where it used to name six pieces.
///
/// <list type="table">
/// <item><term>light</term><description>standard helmet, light vest — 4.4 kg; the fastest sprint, the longest slide, the slowest drain on the stamina meter</description></item>
/// <item><term>medium</term><description>standard helmet, medium vest, neck collar, groin plate, thigh guards — 11.2 kg; the reference</description></item>
/// <item><term>heavy</term><description>heavy helmet, heavy vest, every module — 18.4 kg; the slowest sprint, the shortest slide, the fastest drain</description></item>
/// </list>
///
/// The pieces stay what a hit is resolved against, what the player record carries and what a
/// body is drawn wearing; only the choosing is three. Engine-free, as the rest of the loadout's
/// rules are: the server, the owning client and every bot derive a character's movement from it.
/// </summary>
public static class ArmourLayers
{
	/// <summary>The layer a kit wears when nothing says otherwise: the default kit's.</summary>
	public const BodyArmourTier Default = BodyArmourTier.Light;

	/// <summary>The layers, lightest first.</summary>
	public static readonly BodyArmourTier[] All = { BodyArmourTier.Light, BodyArmourTier.Medium, BodyArmourTier.Heavy };

	/// <summary>The layers as a kit spells them, in <see cref="All"/>'s order.</summary>
	public static readonly string[] Names = { "light", "medium", "heavy" };

	/// <summary>The layers as the loadout screen and the HUD write them, in <see cref="All"/>'s order.</summary>
	public static readonly string[] Labels = { "LIGHT", "MEDIUM", "HEAVY" };

	// Per layer, in All's order (§4). Medium is the reference every factor is measured from.
	private static readonly float[] SprintFactors = { 1.10f, 1.00f, 0.85f };
	private static readonly float[] SlideBoosts = { 1.20f, 1.00f, 1.00f };
	private static readonly float[] SlideLengths = { 1.40f, 1.00f, 0.80f };
	private static readonly float[] DrainFactors = { 0.70f, 1.00f, 1.60f };

	/// <summary>Whether <paramref name="tier"/> names a layer: light, medium or heavy, not none.</summary>
	public static bool IsLayer(BodyArmourTier tier) =>
		tier is BodyArmourTier.Light or BodyArmourTier.Medium or BodyArmourTier.Heavy;

	/// <summary>Where <paramref name="layer"/> is in <see cref="All"/>; the default's place for anything that is not a layer.</summary>
	public static int IndexOf(BodyArmourTier layer) => IsLayer(layer) ? (int)layer - 1 : (int)Default - 1;

	/// <summary>The helmet a layer wears: the heavy layer's is heavy, the others' standard.</summary>
	public static BodyArmourTier HelmetOf(BodyArmourTier layer) =>
		layer == BodyArmourTier.Heavy ? BodyArmourTier.Heavy : BodyArmourTier.Light;

	/// <summary>The modules a layer wears: none for light; the collar, groin plate and thigh guards for medium; all four for heavy.</summary>
	public static ArmourModules ModulesOf(BodyArmourTier layer) => layer switch
	{
		BodyArmourTier.Medium => ArmourModules.Neck | ArmourModules.Groin | ArmourModules.Legs,
		BodyArmourTier.Heavy => ArmourModules.All,
		_ => ArmourModules.None,
	};

	/// <summary>
	/// <paramref name="kit"/> wearing <paramref name="layer"/>: its helmet, vest and modules set
	/// to the layer's, everything else as it was. Anything that is not a layer wears the default.
	/// </summary>
	public static LoadoutSelection Wear(LoadoutSelection kit, BodyArmourTier layer)
	{
		BodyArmourTier worn = IsLayer(layer) ? layer : Default;
		kit.Armour = worn;
		kit.Helmet = HelmetOf(worn);
		kit.Modules = ModulesOf(worn);
		return kit;
	}

	/// <summary>Whether a kit's helmet, vest and modules are exactly one layer's (§2): what the validator asks.</summary>
	public static bool IsWorn(in LoadoutSelection kit) =>
		IsLayer(kit.Armour) && kit.Helmet == HelmetOf(kit.Armour) && kit.Modules == ModulesOf(kit.Armour);

	/// <summary>
	/// The layer a kit wears: its vest's tier, which names it. A kit with no vest — one written
	/// before the layers — reads as the default, the layer <see cref="Loadout.Sanitize(LoadoutSelection, PrimaryParts)"/> trims it to.
	/// </summary>
	public static BodyArmourTier LayerOf(in LoadoutSelection kit) => IsLayer(kit.Armour) ? kit.Armour : Default;

	/// <summary>The layer a set of pieces is: its vest's tier, kept when the vest is spent; the default for no vest.</summary>
	public static BodyArmourTier LayerOf(in ArmourSet armour) => IsLayer(armour.Vest.Tier) ? armour.Vest.Tier : Default;

	/// <summary>A layer as a kit spells it: <c>light</c>, <c>medium</c> or <c>heavy</c>.</summary>
	public static string NameOf(BodyArmourTier layer) => Names[IndexOf(layer)];

	/// <summary>A layer as the screen writes it: <c>LIGHT</c>, <c>MEDIUM</c> or <c>HEAVY</c>.</summary>
	public static string LabelOf(BodyArmourTier layer) => Labels[IndexOf(layer)];

	/// <summary>Reads a layer's name, any case. False for anything else, <c>none</c> included.</summary>
	public static bool TryParse(string name, out BodyArmourTier layer)
	{
		int index = Array.IndexOf(Names, name?.ToLowerInvariant());
		layer = index >= 0 ? All[index] : Default;
		return index >= 0;
	}

	/// <summary>
	/// Pieces in words, for a note or a log: <c>standard helmet · medium vest · neck · groin · legs</c>,
	/// or <c>no armour</c>. What a kit written before the layers wore.
	/// </summary>
	public static string DescribePieces(BodyArmourTier helmet, BodyArmourTier vest, ArmourModules modules)
	{
		var parts = new System.Collections.Generic.List<string>(6);
		if (helmet != BodyArmourTier.None)
		{
			parts.Add(helmet == BodyArmourTier.Heavy ? "heavy helmet" : "standard helmet");
		}

		if (vest != BodyArmourTier.None)
		{
			parts.Add((int)vest < Loadout.ArmourNames.Length ? $"{Loadout.ArmourNames[(int)vest]} vest" : "vest");
		}

		string[] moduleNames = { "neck", "arms", "groin", "legs" };
		for (int i = 0; i < moduleNames.Length; i++)
		{
			if (((int)modules & (1 << i)) != 0)
			{
				parts.Add(moduleNames[i]);
			}
		}

		return parts.Count > 0 ? string.Join(" · ", parts) : "no armour";
	}

	/// <summary>A layer's pieces in words: <c>standard helmet · light vest</c>.</summary>
	public static string DescribePieces(BodyArmourTier layer) =>
		DescribePieces(HelmetOf(IsLayer(layer) ? layer : Default), IsLayer(layer) ? layer : Default,
			ModulesOf(IsLayer(layer) ? layer : Default));

	/// <summary>Every piece of a layer, full: what a kit wearing it puts on at a spawn.</summary>
	public static ArmourSet ArmourOf(BodyArmourTier layer)
	{
		BodyArmourTier worn = IsLayer(layer) ? layer : Default;
		return ArmourSet.Full(HelmetOf(worn), worn, ModulesOf(worn));
	}

	/// <summary>What a layer's pieces weigh [kg]: 4.4, 11.2 and 18.4.</summary>
	public static float WeightKg(BodyArmourTier layer) => ArmourOf(layer).WeightKg;

	/// <summary>
	/// The sprint speed a layer allows, as a share of the sprint state's authored speed (§4.1):
	/// light 1.10, medium 1.00, heavy 0.85. On top of the weight line
	/// (<see cref="Loadout.SpeedScale"/>), which every movement state is scaled by.
	/// </summary>
	public static float SprintFactor(BodyArmourTier layer) => SprintFactors[IndexOf(layer)];

	/// <summary>What a slide multiplies the speed it starts at by (§4.2): light 1.20, medium and heavy 1.00.</summary>
	public static float SlideBoost(BodyArmourTier layer) => SlideBoosts[IndexOf(layer)];

	/// <summary>How long a slide lasts, as a share of the authored slide (§4.2): light 1.40, medium 1.00, heavy 0.80.</summary>
	public static float SlideLength(BodyArmourTier layer) => SlideLengths[IndexOf(layer)];

	/// <summary>How fast a sprint drains the stamina meter, as a share of the reference drain (§3.2): light 0.70, medium 1.00, heavy 1.60.</summary>
	public static float DrainFactor(BodyArmourTier layer) => DrainFactors[IndexOf(layer)];
}
