using System;
using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The primaries as catalog resources (docs/LOADOUT_V2.md LR2, #119), run by
/// <c>scripts/primary-catalog-checks.sh</c> on a copy of the tree with this file added as an
/// autoload; not part of the game.
///
/// After a headless boot has loaded the catalog: every receiver is a weapon at its id with
/// its round; <c>Weapons/primary/parts.tres</c> loaded and is the plan's table; every
/// receiver's own numbers are its reference build's — for the 5.56, the default build's
/// stats from the catalog equal <c>rifle.tres</c>; the units' LMG and marksman fire the
/// rounds they did, at penetration 1.0; and the DMR and the launcher keep their ids and leave
/// the panel. The script also fails on any error the boot logged.
/// </summary>
public partial class PrimaryCatalogChecks : Node
{
	private int _failures;
	private int _facts;
	private int _frames;

	public override void _Ready()
	{
		if (System.Environment.GetEnvironmentVariable("PRIMARY_CATALOG_CHECK") != "run")
		{
			SetProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		GD.Print("[checks] primary catalog check");
	}

	public override void _Process(double delta)
	{
		// A few frames in, so the combat manager's _Ready has loaded the catalog as a boot does.
		if (++_frames < 30)
		{
			return;
		}

		SetProcess(false);
		try
		{
			Run();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
		}

		GD.Print($"[checks] {_facts - _failures} of {_facts} facts hold");
		GetTree().Quit(_failures);
	}

	private void Run()
	{
		Fact(WeaponCatalog.IsLoaded, "the catalog is loaded");
		Fact(WeaponCatalog.Count == 26, $"26 weapons ({WeaponCatalog.Count})");

		foreach (byte id in WeaponCatalog.Receivers())
		{
			WeaponDefinition definition = WeaponCatalog.Definition(id);
			Fact(definition is { IsReceiver: true }, $"weapon {id} ({WeaponCatalog.NameOf(id)}) is a receiver");
			Fact(definition?.Projectile != null, $"weapon {id} has a round ({definition?.Projectile?.Name})");
			string mismatch = WeaponCatalog.ReferenceMismatch(id);
			Fact(mismatch == null, $"weapon {id} ({WeaponCatalog.NameOf(id)}) is its reference build"
				+ (mismatch == null ? string.Empty : $": {mismatch}"));
		}

		var table = GD.Load<PrimaryPartsDefinition>("res://Weapons/primary/parts.tres");
		Fact(table != null && table.Problem() == null, $"parts.tres loads whole{(table == null ? ": missing" : table.Problem() is { } problem ? $": {problem}" : string.Empty)}");
		Fact(!ReferenceEquals(WeaponCatalog.Parts, PrimaryParts.Plan), "the catalog built its parts from the files");
		SameTable(WeaponCatalog.Parts, PrimaryParts.Plan);

		// LR-D4: the default build is today's rifle, from the catalog.
		PrimaryStats built = WeaponCatalog.StatsOf(PrimaryBuild.Default);
		WeaponStats rifle = WeaponCatalog.StatsFor(WeaponCatalog.Rifle);
		CarryStats carry = WeaponCatalog.Definition(WeaponCatalog.Rifle).ToCarryStats();
		AimStats aim = WeaponCatalog.AimFor(WeaponCatalog.Rifle);
		Fact(WeaponCatalog.ReceiverOf(PrimaryBuild.Default) == WeaponCatalog.Rifle, "the default build fires as the rifle (3)");
		Fact(built.Weapon.Mode == rifle.Mode && built.Weapon.TicksBetweenShots == rifle.TicksBetweenShots
			&& built.Weapon.MagazineSize == rifle.MagazineSize && built.Weapon.ReloadTicks == rifle.ReloadTicks,
			$"default build: {built.Weapon.Mode} {built.Weapon.TicksBetweenShots}t {built.Weapon.MagazineSize} rds"
			+ $" {built.Weapon.ReloadTicks}t = rifle.tres {rifle.Mode} {rifle.TicksBetweenShots}t {rifle.MagazineSize} rds {rifle.ReloadTicks}t");
		Fact(Mathf.Abs(built.Carry.WeightKg - carry.WeightKg) < 0.005f && built.Carry.PouchRounds == carry.PouchRounds
			&& Mathf.Abs(built.Carry.PouchWeightKg - carry.PouchWeightKg) < 0.005f,
			$"default build carry {built.Carry.WeightKg:0.00} kg, {built.Carry.PouchRounds} a spare = rifle.tres {carry.WeightKg:0.00} kg");
		Fact(Mathf.IsEqualApprox(built.Aim.Magnification, aim.Magnification) && built.Aim.RaiseTicks == aim.RaiseTicks,
			$"default build sights {built.Aim.Magnification}× in {built.Aim.RaiseTicks}t = rifle.tres");
		Fact(Mathf.IsEqualApprox(built.MuzzleVelocity, WeaponCatalog.RoundFor(WeaponCatalog.Rifle).MuzzleVelocity)
			&& built.RoundDamage == WeaponCatalog.RoundFor(WeaponCatalog.Rifle).Damage,
			$"default build round {built.MuzzleVelocity} m/s, {built.RoundDamage} = rifle_556");
		Fact(Mathf.Abs(Loadout.ReferenceKg(WeaponCatalog.Parts) - 14.2f) < 0.005f,
			$"the default kit, in the light armour layer, weighs {Loadout.ReferenceKg(WeaponCatalog.Parts):0.00} kg (14.2)");
		Fact(Mathf.Abs(WeaponCatalog.ReferenceEquipmentKg - 9.8f) < 0.005f,
			$"of which its equipment, the stamina drain's reference, is {WeaponCatalog.ReferenceEquipmentKg:0.00} kg (9.8)");

		// D29 (a): the units' rounds are what they were.
		Fact(WeaponCatalog.Definition(WeaponCatalog.Lmg).Projectile.ResourcePath == "res://Weapons/projectiles/rifle_556.tres"
			&& WeaponCatalog.RoundFor(WeaponCatalog.Lmg).Penetration == 1f, "the LMG fires rifle_556 at penetration 1.0");
		Fact(WeaponCatalog.Definition(WeaponCatalog.Marksman).Projectile.ResourcePath == "res://Weapons/projectiles/dmr_762.tres"
			&& WeaponCatalog.RoundFor(WeaponCatalog.Marksman).Penetration == 1f
			&& WeaponCatalog.RoundFor(WeaponCatalog.Marksman).Damage == 60f, "the unit marksman fires dmr_762, 60, at penetration 1.0");
		Fact(WeaponCatalog.RoundFor(WeaponCatalog.Rifle308).Penetration == 3f
			&& WeaponCatalog.RoundFor(WeaponCatalog.Rifle50).Penetration == 5f
			&& WeaponCatalog.RoundFor(WeaponCatalog.Rifle300).Penetration == 1.5f
			&& WeaponCatalog.RoundFor(WeaponCatalog.Pump12Gauge).Penetration == 0f, "the receivers' rounds penetrate 1.5, 3, 5 and 0");
		Fact(WeaponCatalog.RoundFor(WeaponCatalog.PumpHesh).IsExplosive, "the HESH round is explosive");

		// D28 (a): the DMR and the launcher stay in the catalog, out of the panel.
		Fact(WeaponCatalog.NameOf(WeaponCatalog.Dmr) == "dmr" && WeaponCatalog.NameOf(WeaponCatalog.Launcher) == "launcher",
			"the DMR and the launcher keep ids 2 and 4");
		Fact(Array.IndexOf(WeaponCatalog.PanelPrimaries, WeaponCatalog.Dmr) < 0
			&& Array.IndexOf(WeaponCatalog.PanelPrimaries, WeaponCatalog.Launcher) < 0, "neither is in the panel");
	}

	private void SameTable(PrimaryParts loaded, PrimaryParts plan)
	{
		bool same = loaded.RifleReceivers.Length == plan.RifleReceivers.Length
			&& loaded.PumpReceivers.Length == plan.PumpReceivers.Length
			&& loaded.RifleBarrels.Length == plan.RifleBarrels.Length && loaded.PumpBarrels.Length == plan.PumpBarrels.Length
			&& loaded.RifleStocks.Length == plan.RifleStocks.Length && loaded.PumpStocks.Length == plan.PumpStocks.Length
			&& loaded.Optics.Length == plan.Optics.Length;
		Fact(same, "the loaded table has the plan's parts, list for list");
		if (!same)
		{
			return;
		}

		var differences = new List<string>();
		for (int i = 0; i < plan.RifleReceivers.Length + plan.PumpReceivers.Length; i++)
		{
			Platform platform = i < plan.RifleReceivers.Length ? Platform.Rifle : Platform.Pump;
			int index = platform == Platform.Rifle ? i : i - plan.RifleReceivers.Length;
			ReceiverPart a = loaded.Receiver(platform, index);
			ReceiverPart b = plan.Receiver(platform, index);
			if (a.Name != b.Name || a.TicksBetweenShots != b.TicksBetweenShots || a.Damage != b.Damage
				|| a.Pellets != b.Pellets || a.Penetration != b.Penetration || a.Explosive != b.Explosive
				|| !Near(a.MuzzleVelocity, b.MuzzleVelocity) || !Near(a.KickDegrees, b.KickDegrees)
				|| !Near(a.WeightKg, b.WeightKg) || !Near(a.BarrelWeightKg, b.BarrelWeightKg)
				|| string.Join(",", a.Capacities) != string.Join(",", b.Capacities)
				|| a.CarrierRounds != b.CarrierRounds || !Near(a.ReloadSeconds, b.ReloadSeconds)
				|| !Near(a.AimSeconds, b.AimSeconds) || a.YawPattern.Length != b.YawPattern.Length)
			{
				differences.Add(b.Name);
			}
		}

		for (int i = 0; i < plan.RifleBarrels.Length; i++)
		{
			if (!Near(loaded.RifleBarrels[i].MuzzleVelocityFactor, plan.RifleBarrels[i].MuzzleVelocityFactor)
				|| !Near(loaded.RifleBarrels[i].ConeDegrees, plan.RifleBarrels[i].ConeDegrees))
			{
				differences.Add($"rifle barrel {i}");
			}
		}

		for (int i = 0; i < plan.Optics.Length; i++)
		{
			if (!Near(loaded.Optics[i].Magnification, plan.Optics[i].Magnification) || loaded.Optics[i].Scoped != plan.Optics[i].Scoped
				|| loaded.Optics[i].SightPicture != plan.Optics[i].SightPicture)
			{
				differences.Add($"optic {i}");
			}
		}

		Fact(differences.Count == 0, "every receiver and part is the plan's" + (differences.Count == 0
			? string.Empty : $": {string.Join(", ", differences)} differ"));
	}

	private static bool Near(float a, float b) => Mathf.Abs(a - b) < 1e-4f;

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "ok  " : "FAIL")} {what}");
	}
}
