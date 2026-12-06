using System;
using System.Globalization;
using Godot;

namespace Gdpyr.Sim;

/// <summary>Which way a figure on the bench is better (§7.3): more damage, less recoil.</summary>
public enum StatSense : byte
{
	HigherBetter = 0,
	LowerBetter,

	/// <summary>Neither: a choice, such as the fire mode.</summary>
	Neutral,
}

/// <summary>
/// One row of the bench's stats column (§7.3, D58): the figure for the kit, the kit as the
/// screen opened on it and the option under the pointer, as text and as a share of the
/// bar. The screen draws it and nothing else.
/// </summary>
public readonly struct StatRow
{
	public readonly string Name;
	public readonly float Value;
	public readonly float Opened;
	public readonly float Preview;
	public readonly string Text;
	public readonly string OpenedText;
	public readonly string PreviewText;
	public readonly StatSense Sense;

	/// <summary>The bar's full length in the figure's units: the largest any build has.</summary>
	public readonly float Scale;

	/// <summary>A short note after the value: <c>semi</c>, <c>108 max</c>, <c>pump, 45 ticks</c>.</summary>
	public readonly string Note;

	public StatRow(string name, float value, float opened, float preview, string text, string openedText,
		string previewText, StatSense sense, float scale, string note = "")
	{
		Name = name;
		Value = value;
		Opened = opened;
		Preview = preview;
		Text = text;
		OpenedText = openedText;
		PreviewText = previewText;
		Sense = sense;
		Scale = scale > 0f ? scale : 1f;
		Note = note ?? string.Empty;
	}

	public float Fraction => Math.Clamp(Value / Scale, 0f, 1f);

	public float OpenedFraction => Math.Clamp(Opened / Scale, 0f, 1f);

	/// <summary>The figure moved since the screen opened (its text differs).</summary>
	public bool Changed => Text != OpenedText;

	/// <summary>The hovered option would change the figure.</summary>
	public bool Previewing => PreviewText != Text;

	/// <summary>Whether going from <paramref name="from"/> to <paramref name="to"/> is better (1), worse (-1) or neither (0).</summary>
	public int Compare(float from, float to)
	{
		if (Sense == StatSense.Neutral || MathF.Abs(to - from) < 1e-4f)
		{
			return 0;
		}

		bool higher = to > from;
		return higher == (Sense == StatSense.HigherBetter) ? 1 : -1;
	}

	/// <summary>The change since the screen opened as the row prints it: <c>+40</c>, <c>-10</c>, <c>+0.08</c>; empty for none.</summary>
	public string Delta(int decimals)
	{
		if (!Changed)
		{
			return string.Empty;
		}

		float delta = Value - Opened;
		string text = KitReadouts.Fixed(MathF.Abs(delta), decimals);
		return (delta >= 0f ? "+" : "-") + text;
	}
}

/// <summary>What a kit weighs, by what the load bar stacks (§7.1): weapons, ammunition and armour [kg].</summary>
public readonly struct LoadParts
{
	public readonly float WeaponsKg;
	public readonly float AmmunitionKg;
	public readonly float ArmourKg;

	public LoadParts(float weaponsKg, float ammunitionKg, float armourKg)
	{
		WeaponsKg = weaponsKg;
		AmmunitionKg = ammunitionKg;
		ArmourKg = armourKg;
	}

	public float TotalKg => WeaponsKg + AmmunitionKg + ArmourKg;
}

/// <summary>How a piece of armour is drawn on the HUD's doll (§7.6, D62).</summary>
public enum ArmourGauge : byte
{
	/// <summary>No piece over the region: drawn dark.</summary>
	Uncovered = 0,

	/// <summary>Worn and at 0 points: outlined.</summary>
	Spent,

	/// <summary>Under a third of its points: red.</summary>
	Low,

	/// <summary>Under two thirds: amber.</summary>
	Worn,

	/// <summary>Two thirds or more: its protection class's colour.</summary>
	Full,
}

/// <summary>
/// The numbers the loadout screen and the HUD print (docs/LOADOUT_V2.md §7, §7.6), each from
/// the rule the simulation applies — <see cref="PrimaryBuild.Stats"/>, <see cref="Loadout"/>,
/// <see cref="BodyArmour"/>, <see cref="Ballistics"/>, <see cref="Buckshot"/>, <see cref="Rig"/> —
/// so the screen cannot disagree with a fight. Engine-free: <c>dotnet test</c> pins every
/// figure the issues name (#127, #129, #131) without a window.
/// </summary>
public static class KitReadouts
{
	/// <summary>The ranges the drop curve is drawn over [m].</summary>
	public const float DropRangeMeters = 300f;

	/// <summary>The range the curve marks and prints the drop at [m] (§7.3: <c>1.37 m</c>).</summary>
	public const float DropMarkMeters = 200f;

	/// <summary>The ranges the pump's pattern panel draws (§7.4) [m].</summary>
	public static ReadOnlySpan<float> PatternRanges => new[] { 10f, 20f, 30f };

	/// <summary>
	/// The builds §4.1 names, for the bench's build picker (§7.3: <c>BUILD Battle rifle ▾</c>):
	/// each rifle and pump row of the plan's tables, and no primary.
	/// </summary>
	public static readonly (string Name, PrimaryBuild Build)[] NamedBuilds =
	{
		("Default rifle", PrimaryBuild.Default),
		("Carbine, CQB", PrimaryBuild.Rifle(PrimaryBuild.Receiver300, PrimaryBuild.BarrelCompact, PrimaryBuild.StockNone,
			PrimaryBuild.OpticIron, PrimaryBuild.MagazineStandard)),
		("Automatic rifle, drum", PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum)),
		("Marksman", PrimaryBuild.Marksman),
		("Battle rifle", PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockTelescoping, PrimaryBuild.OpticMedium, PrimaryBuild.MagazineExtended, FireMode.Semi)),
		("Anti-materiel", PrimaryBuild.Rifle(PrimaryBuild.Receiver50, PrimaryBuild.BarrelMarksman, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticSniper, PrimaryBuild.MagazineStandard, FireMode.Semi)),
		("Breacher", PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact, PrimaryBuild.StockPistolGrip,
			PrimaryBuild.TubeShort)),
		("Default pump", PrimaryBuild.DefaultPump),
		("Long gun", PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelLong, PrimaryBuild.StockFull,
			PrimaryBuild.TubeFull)),
		("HESH", PrimaryBuild.Hesh),
		("HESH, short", PrimaryBuild.Pump(PrimaryBuild.ReceiverHesh, PrimaryBuild.BarrelCompact, PrimaryBuild.StockFull,
			PrimaryBuild.TubeShort)),
		("No primary", PrimaryBuild.None),
	};

	/// <summary>The name <see cref="NamedBuilds"/> gives a build, or <c>custom</c>. A rifle's start mode is not part of the name.</summary>
	public static string BuildName(in PrimaryBuild build)
	{
		PrimaryBuild key = build;
		foreach ((string name, PrimaryBuild named) in NamedBuilds)
		{
			PrimaryBuild candidate = named;
			if (key.Platform == Platform.Rifle)
			{
				candidate.StartMode = key.StartMode;
			}

			if (candidate == key)
			{
				return name;
			}
		}

		return "custom";
	}

	/// <summary>A standing player's hitbox, as the pattern panel draws it: 1 m wide, 2 m tall, aimed at 1.3 m (§4.6).</summary>
	public const float HitboxHalfWidth = 0.5f;
	public const float HitboxHeight = 2f;
	public const float PatternAimHeight = 1.3f;

	// ---- formatting ----------------------------------------------------------------------

	/// <summary>
	/// <paramref name="value"/> to <paramref name="decimals"/> places, halves away from zero,
	/// after a rounding to six places that takes off a float's representation error — so
	/// 5 m/s × 0.87 prints 4.4, as the plan's tables do, and not 4.3.
	/// </summary>
	public static string Fixed(float value, int decimals)
	{
		double cleaned = Math.Round((double)value, 6, MidpointRounding.AwayFromZero);
		double rounded = Math.Round(cleaned, Math.Max(decimals, 0), MidpointRounding.AwayFromZero);
		return rounded.ToString("F" + Math.Max(decimals, 0), CultureInfo.InvariantCulture);
	}

	/// <summary>A speed scale as a whole percentage: 0.87 → <c>87</c>.</summary>
	public static string Percent(float scale) => Fixed(scale * 100f, 0);

	// ---- the load (§7.1) -----------------------------------------------------------------

	/// <summary>The default kit's weight on the load bar: the speed line's reference (LR-D19).</summary>
	public static float DefaultKitKg(PrimaryParts parts) => Loadout.ReferenceKg(parts);

	/// <summary>Where the speed line meets its floor [kg]: 29.2 kg against the default kit's 14.2 (LR-D19, docs/ARMOUR_LAYERS.md §2).</summary>
	public static float FloorKg(float referenceKg) =>
		referenceKg + ((1f - Loadout.MinSpeedScale) / Loadout.SpeedPerKg);

	/// <summary>
	/// A kit's weight as the load bar stacks it: weapons (the base kit's hammer and loaded
	/// pistol, and the build loaded), ammunition (the rig's items) and armour (every piece).
	/// Sums to <see cref="Loadout.WeightKg(in LoadoutSelection, PrimaryParts)"/>.
	/// </summary>
	public static LoadParts Breakdown(in LoadoutSelection kit, PrimaryParts parts)
	{
		PrimaryStats primary = PrimaryBuild.Stats(kit.Build, parts);
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
		float ammunition = (counts.Primary * primary.Carry.PouchWeightKg) + (counts.Pistol * Loadout.PistolMagazineWeightKg)
			+ (counts.Grenades * Loadout.GrenadeWeightKg);
		return new LoadParts(Loadout.BaseKitWeightKg + primary.WeightKg, ammunition, Loadout.ArmourOf(kit).WeightKg);
	}

	// ---- the bench's stats column (§7.3, §7.4) ------------------------------------------

	/// <summary>
	/// The rifle bench's rows, in the mockup's order: damage, penetration, fire rate, recoil,
	/// muzzle velocity, aim time, reload, magazine, weight. <paramref name="preview"/> is the
	/// build with the hovered option, or the build itself.
	/// </summary>
	public static StatRow[] RifleRows(in PrimaryStats now, in PrimaryStats opened, in PrimaryStats preview,
		FireMode mode)
	{
		return new[]
		{
			Row("Damage", now.RoundDamage, opened.RoundDamage, preview.RoundDamage, 0, string.Empty, StatSense.HigherBetter, 110f),
			Row("Penetration", now.Penetration, opened.Penetration, preview.Penetration, 1, string.Empty, StatSense.HigherBetter, 5f),
			Row("Fire rate", Rpm(now), Rpm(opened), Rpm(preview), 0, " rpm", StatSense.HigherBetter, 600f,
				mode == FireMode.Semi ? "semi" : "auto"),
			Row("Recoil / shot", now.KickDegrees, opened.KickDegrees, preview.KickDegrees, 2, "°", StatSense.LowerBetter, 8f),
			Row("Muzzle vel.", now.MuzzleVelocity, opened.MuzzleVelocity, preview.MuzzleVelocity, 0, " m/s",
				StatSense.HigherBetter, 500f),
			Row("Aim time", now.AimSeconds, opened.AimSeconds, preview.AimSeconds, 2, " s", StatSense.LowerBetter, 0.6f),
			Row("Reload", now.ReloadSeconds, opened.ReloadSeconds, preview.ReloadSeconds, 2, " s", StatSense.LowerBetter, 5.2f),
			Row("Magazine", now.Capacity, opened.Capacity, preview.Capacity, 0, string.Empty, StatSense.HigherBetter, 200f),
			Row("Weight", now.WeightKg, opened.WeightKg, preview.WeightKg, 2, " kg", StatSense.LowerBetter, 12f),
		};
	}

	/// <summary>
	/// The pump bench's rows (§7.4): damage (pellets × each), penetration, fire rate, recoil,
	/// muzzle velocity, the pattern's half-angle, aim time, the tube and weight.
	/// </summary>
	public static StatRow[] PumpRows(in PrimaryStats now, in PrimaryStats opened, in PrimaryStats preview)
	{
		string Damage(in PrimaryStats s) => s.Pellets > 1 ? $"{s.Pellets} × {Fixed(s.RoundDamage, 0)}" : Fixed(s.RoundDamage, 0);
		float Total(in PrimaryStats s) => s.RoundDamage * Math.Max(s.Pellets, 1);
		string damageNote = now.Explosive ? "explosive" : now.Pellets > 1 ? $"{Fixed(Total(now), 0)} max" : string.Empty;
		return new[]
		{
			new StatRow("Damage", Total(now), Total(opened), Total(preview), Damage(now), Damage(opened), Damage(preview),
				StatSense.HigherBetter, 150f, damageNote),
			Row("Penetration", now.Penetration, opened.Penetration, preview.Penetration, 1, string.Empty, StatSense.HigherBetter, 5f,
				now.Explosive ? "a blast's half share" : now.Penetration <= 0f ? "a vest takes its full share" : string.Empty),
			Row("Fire rate", Rpm(now), Rpm(opened), Rpm(preview), 0, " rpm", StatSense.HigherBetter, 120f,
				$"pump, {now.Weapon.TicksBetweenShots} ticks"),
			Row("Recoil / shot", now.KickDegrees, opened.KickDegrees, preview.KickDegrees, 2, "°", StatSense.LowerBetter, 10f),
			Row("Muzzle vel.", now.MuzzleVelocity, opened.MuzzleVelocity, preview.MuzzleVelocity, 0, " m/s",
				StatSense.HigherBetter, 250f),
			Row("Pattern", now.PatternDegrees, opened.PatternDegrees, preview.PatternDegrees, 1, "°", StatSense.LowerBetter, 3.5f),
			Row("Aim time", now.AimSeconds, opened.AimSeconds, preview.AimSeconds, 2, " s", StatSense.LowerBetter, 0.6f),
			Row("Tube", now.Capacity, opened.Capacity, preview.Capacity, 0, " shells", StatSense.HigherBetter, 8f),
			Row("Weight", now.WeightKg, opened.WeightKg, preview.WeightKg, 2, " kg", StatSense.LowerBetter, 8f),
		};
	}

	private static float Rpm(in PrimaryStats stats) => stats.IsEmpty ? 0f : stats.RoundsPerMinute;

	private static StatRow Row(string name, float now, float opened, float preview, int decimals, string unit,
		StatSense sense, float scale, string note = "") =>
		new(name, now, opened, preview, Fixed(now, decimals) + unit, Fixed(opened, decimals) + unit,
			Fixed(preview, decimals) + unit, sense, scale, note);

	// ---- the drop curve (§7.3) ------------------------------------------------------------

	/// <summary>
	/// How far a round fired level falls below the bore line by <paramref name="range"/> [m]:
	/// the integrator every peer flies it by (<see cref="Ballistics.Integrate"/>), at the tick
	/// rate in <see cref="SimConfig.ProjectileSubSteps"/> sub-steps, interpolated to the range
	/// as <c>kit_model.py</c>'s <c>flight</c> is. Infinite for a round that never gets there.
	/// </summary>
	public static float DropAt(in ProjectileParams round, float muzzleVelocity, float range)
	{
		Span<float> drop = stackalloc float[1];
		DropCurve(round, muzzleVelocity, stackalloc float[] { range }, drop);
		return drop[0];
	}

	/// <summary>The drop at each of <paramref name="ranges"/> (ascending) into <paramref name="drops"/>.</summary>
	public static void DropCurve(in ProjectileParams round, float muzzleVelocity, ReadOnlySpan<float> ranges,
		Span<float> drops)
	{
		drops[..ranges.Length].Fill(float.PositiveInfinity);
		if (muzzleVelocity <= 0f || ranges.Length == 0)
		{
			return;
		}

		float dt = 1f / SimConfig.TickRate;
		float h = dt / SimConfig.ProjectileSubSteps;
		Vector3 position = Vector3.Zero;
		Vector3 velocity = new(muzzleVelocity, 0f, 0f);
		int next = 0;
		for (float t = 0f; t < 8f && next < ranges.Length; t += h)
		{
			Vector3 before = position;
			Ballistics.Step(h, position, velocity, round, Vector3.Zero, out position, out velocity);
			while (next < ranges.Length && position.X >= ranges[next])
			{
				float f = (ranges[next] - before.X) / MathF.Max(position.X - before.X, 1e-6f);
				drops[next] = -(before.Y + (f * (position.Y - before.Y)));
				next++;
			}

			if (velocity.X <= 1f)
			{
				break;
			}
		}
	}

	// ---- the pattern panel (§7.4) ----------------------------------------------------------

	/// <summary>
	/// Where pellet <paramref name="index"/> of the fixed pattern lands at <paramref name="distance"/>,
	/// right then up of the aim point [m], for a barrel of <paramref name="halfAngleDegrees"/>
	/// (<see cref="Buckshot.Offsets"/>, LR-D18).
	/// </summary>
	public static Vector2 PelletAt(int index, float halfAngleDegrees, float distance) =>
		Buckshot.Offsets[index] * (distance * MathF.Tan(halfAngleDegrees * (MathF.PI / 180f)));

	/// <summary>Whether a point right and up of the aim lands on a standing player's 1 × 2 m hitbox aimed at 1.3 m.</summary>
	public static bool OnStanding(Vector2 point) =>
		MathF.Abs(point.X) <= HitboxHalfWidth && point.Y >= -PatternAimHeight
		&& point.Y <= HitboxHeight - PatternAimHeight;

	/// <summary>Pellets of the fixed pattern on a standing player at <paramref name="distance"/> (§4.6's table).</summary>
	public static int PelletsOnStanding(float halfAngleDegrees, float distance)
	{
		int hits = 0;
		for (int i = 0; i < Buckshot.Pellets; i++)
		{
			if (OnStanding(PelletAt(i, halfAngleDegrees, distance)))
			{
				hits++;
			}
		}

		return hits;
	}

	/// <summary>The furthest range, to 0.1 m, at which at least <paramref name="pellets"/> land (§4.6: all 9 to 18.4 m).</summary>
	public static float LastRangeWith(float halfAngleDegrees, int pellets)
	{
		int tenths = 0;
		while (tenths < 2000 && PelletsOnStanding(halfAngleDegrees, (tenths + 1) * 0.1f) >= pellets)
		{
			tenths++;
		}

		return tenths * 0.1f;
	}

	// ---- hits to kill (§7.1, §7.3) --------------------------------------------------------

	/// <summary>Torso hits of a round that kill a still player in a full vest of <paramref name="vest"/> (§4.2's table).</summary>
	public static int TorsoHitsToKill(BodyArmourTier vest, float damage, float penetration, bool explosive = false) =>
		BodyArmour.HitsToKill(ArmourSet.Full(BodyArmourTier.None, vest, ArmourModules.None), HitRegion.Torso, damage,
			penetration, explosive);

	/// <summary>
	/// The share by which <paramref name="kit"/>'s expected hits exceed <paramref name="bare"/>'s,
	/// as the Kit tab prints it: <c>+43 %</c>; <c>—</c> for none.
	/// </summary>
	public static string HitsGain(double kit, double bare)
	{
		if (bare <= 0d || Math.Abs(kit - bare) < 0.005d)
		{
			return "—";
		}

		double gain = ((kit / bare) - 1d) * 100d;
		return $"{(gain >= 0d ? "+" : "-")}{Fixed((float)Math.Abs(gain), 0)} %";
	}

	// ---- the HUD (§7.6) ---------------------------------------------------------------------

	/// <summary>
	/// How the HUD draws a piece (D62): its class colour at two thirds of its points or more,
	/// amber under two thirds, red under one third, outlined at 0, dark with no piece.
	/// </summary>
	public static ArmourGauge Gauge(HitRegion region, in BodyArmourState piece)
	{
		if (piece.Tier == BodyArmourTier.None)
		{
			return ArmourGauge.Uncovered;
		}

		int max = BodyArmour.MaxPoints(region, piece.Tier);
		if (max <= 0)
		{
			return ArmourGauge.Uncovered;
		}

		if (piece.Points <= 0)
		{
			return ArmourGauge.Spent;
		}

		if (piece.Points * 3 < max)
		{
			return ArmourGauge.Low;
		}

		return piece.Points * 3 < max * 2 ? ArmourGauge.Worn : ArmourGauge.Full;
	}

	/// <summary>Spares left of a pool of rounds (LR-D15, D17): <c>ceil(reserve / rounds per item)</c>.</summary>
	public static int ItemsLeft(int reserve, int roundsPerItem) =>
		roundsPerItem <= 0 || reserve <= 0 ? 0 : (reserve + roundsPerItem - 1) / roundsPerItem;

	/// <summary>
	/// The rig's spent slots as the HUD's strip draws them hollow (§7.6), from what is left:
	/// the primary's spare rounds, the pistol's and the grenades (<see cref="Rig.Spent"/>).
	/// </summary>
	public static ushort SpentSlots(in LoadoutSelection kit, int primaryReserve, int primaryPerItem, int pistolReserve,
		int grenades) =>
		Rig.Spent(kit.Rig, kit.Build, ItemsLeft(primaryReserve, primaryPerItem),
			ItemsLeft(pistolReserve, Loadout.PistolMagazineRounds), grenades);

	/// <summary>
	/// The slot the next reload of the primary takes its spare from (§7.6's reload prompt): the
	/// first unspent primary item in consumption order; -1 for none left.
	/// </summary>
	public static int NextReloadSlot(in Rig rig, ushort spent)
	{
		foreach (int slot in Rig.ConsumptionOrder)
		{
			if (rig[slot] == RigItem.Primary && (spent & (1 << slot)) == 0)
			{
				return slot;
			}
		}

		return -1;
	}

	/// <summary><c>the chest</c> or <c>the cummerbund</c>, for the reload prompt.</summary>
	public static string PlaceOf(int slot) => Rig.IsChest(slot) ? "the chest" : "the cummerbund";
}
