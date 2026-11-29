using System;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// The parts table both primary platforms are built from (docs/LOADOUT_V2.md §4.1, LR-D3),
/// as a resource: <c>Weapons/primary/parts.tres</c>. It holds the barrels, the stocks, the
/// optics and the numbers every build shares; the receivers are catalog weapons
/// (<see cref="WeaponDefinition.ToReceiverPart"/>), which <c>WeaponCatalog</c> hands in, so
/// <see cref="ToParts"/> is the whole <see cref="PrimaryParts"/> the rules read.
///
/// The index of each part in its list is the build's byte for it and so a protocol value
/// once a build is on the record (§10.1): append, never reorder.
/// </summary>
[GlobalClass]
public partial class PrimaryPartsDefinition : Resource
{
	[ExportCategory("Rifle")]

	/// <summary>Compact, standard, marksman.</summary>
	[Export]
	public Godot.Collections.Array<PrimaryPartDefinition> RifleBarrels = new();

	/// <summary>None, telescoping, standard.</summary>
	[Export]
	public Godot.Collections.Array<PrimaryPartDefinition> RifleStocks = new();

	/// <summary>Iron, reflex, medium, sniper.</summary>
	[Export]
	public Godot.Collections.Array<PrimaryPartDefinition> Optics = new();

	/// <summary>Names of a rifle's magazine sizes, by index: standard, extended, drum.</summary>
	[Export]
	public string[] MagazineNames = { "standard", "extended", "drum" };

	/// <summary>A rifle's reload with each magazine size, as a factor of its receiver's.</summary>
	[Export]
	public float[] ReloadFactors = { 1.00f, 1.15f, 1.60f };

	/// <summary>The hip cone with a factor-1 stock (LR-D17) [deg].</summary>
	[Export]
	public float HipConeDegrees = 1.5f;

	[ExportCategory("Pump")]

	/// <summary>Compact, standard, long.</summary>
	[Export]
	public Godot.Collections.Array<PrimaryPartDefinition> PumpBarrels = new();

	/// <summary>Full, pistol grip.</summary>
	[Export]
	public Godot.Collections.Array<PrimaryPartDefinition> PumpStocks = new();

	/// <summary>Names of a pump's tubes, by index: short, full.</summary>
	[Export]
	public string[] TubeNames = { "short", "full" };

	/// <summary>A pump's sights come up this much slower than a rifle's, before its parts [s].</summary>
	[Export]
	public float PumpAimSeconds = 0.12f;

	/// <summary>A pump's sights when its stock lets them be raised.</summary>
	[Export]
	public float PumpMagnification = 1.10f;

	[ExportCategory("Both")]

	/// <summary>The time to raise the sights before any part adds to it: today's rifle's [s].</summary>
	[Export]
	public float BaseAimSeconds = 0.18f;

	/// <summary>
	/// The table, with the receivers the catalog found for each platform in build order.
	/// A list with a null in it — a part the file lost — is left out whole rather than
	/// shifted, and <see cref="Problem"/> says so.
	/// </summary>
	public PrimaryParts ToParts(ReceiverPart[] rifleReceivers, ReceiverPart[] pumpReceivers) => new()
	{
		RifleReceivers = rifleReceivers ?? Array.Empty<ReceiverPart>(),
		PumpReceivers = pumpReceivers ?? Array.Empty<ReceiverPart>(),
		RifleBarrels = Map(RifleBarrels, part => part.ToBarrel()),
		PumpBarrels = Map(PumpBarrels, part => part.ToBarrel()),
		RifleStocks = Map(RifleStocks, part => part.ToStock()),
		PumpStocks = Map(PumpStocks, part => part.ToStock()),
		Optics = Map(Optics, part => part.ToOptic()),
		MagazineNames = (string[])(MagazineNames ?? Array.Empty<string>()).Clone(),
		TubeNames = (string[])(TubeNames ?? Array.Empty<string>()).Clone(),
		ReloadFactors = (float[])(ReloadFactors ?? Array.Empty<float>()).Clone(),
		BaseAimSeconds = BaseAimSeconds,
		PumpAimSeconds = PumpAimSeconds,
		PumpMagnification = PumpMagnification,
		HipConeDegrees = HipConeDegrees,
	};

	/// <summary>What is wrong with this table, or null: an empty list, or a part missing from one.</summary>
	public string Problem()
	{
		foreach ((string name, Godot.Collections.Array<PrimaryPartDefinition> list) in new[]
		{
			("RifleBarrels", RifleBarrels), ("RifleStocks", RifleStocks), ("Optics", Optics),
			("PumpBarrels", PumpBarrels), ("PumpStocks", PumpStocks),
		})
		{
			if (list == null || list.Count == 0)
			{
				return $"{name} is empty";
			}

			foreach (PrimaryPartDefinition part in list)
			{
				if (part == null)
				{
					return $"{name} has a part missing";
				}
			}
		}

		return ReloadFactors == null || MagazineNames == null || ReloadFactors.Length < MagazineNames.Length
			? "a magazine size has no reload factor"
			: null;
	}

	private static T[] Map<T>(Godot.Collections.Array<PrimaryPartDefinition> list, Func<PrimaryPartDefinition, T> map)
	{
		if (list == null)
		{
			return Array.Empty<T>();
		}

		var parts = new T[list.Count];
		for (int i = 0; i < parts.Length; i++)
		{
			if (list[i] == null)
			{
				return Array.Empty<T>();
			}

			parts[i] = map(list[i]);
		}

		return parts;
	}
}
