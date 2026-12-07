using Gdpyr.Fps;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Core;

/// <summary>
/// Every weapon in the game, in a fixed order.
///
/// The order is a protocol constant, not a convenience: a loadout and a projectile
/// spawn both identify a weapon by a single byte (docs/NETCODE.md §4.2, §7), and
/// that byte means nothing unless the server and every client resolve it to the
/// same weapon. Appending is safe; reordering or removing is a wire break that
/// will silently hand someone else's gun to a player.
///
/// A projectile carries the id of the weapon that launched it. One weapon fires
/// one kind of round in this prototype, so a second id space would be two tables
/// to keep in step for no gain.
/// </summary>
public static class WeaponCatalog
{
	/// <summary>Index is the wire id. Do not reorder.</summary>
	private static readonly string[] Paths =
	{
		"res://Weapons/geopick/geopick.tres",   // 0 — hammer, melee
		"res://Weapons/pistol/pistol.tres",     // 1 — sidearm
		"res://Weapons/dmr/dmr.tres",           // 2 — large
		"res://Weapons/rifle/rifle.tres",       // 3 — large
		"res://Weapons/launcher/launcher.tres", // 4 — large
		"res://Weapons/hmg/hmg.tres",           // 5 — technical (M5)
		"res://Weapons/cannon/cannon.tres",     // 6 — tank (M5)
		"res://Weapons/heavy/heavy.tres",       // 7 — deployed emplacement (M5)
		"res://Weapons/turret/turret.tres",     // 8 — barracks gun
		"res://Weapons/mortar/mortar.tres",     // 9 — barracks mortar
		"res://Weapons/marksman/marksman.tres", // 10 — sniper tower, sniper
		"res://Weapons/lmg/lmg.tres",           // 11 — heavy gunner
		"res://Weapons/grenade/grenade.tres",   // 12 — hand grenade, thrown
		"res://Weapons/drone/drone.tres",       // 13 — FPV drone's warhead, a node perk
		"res://Weapons/vehicle_gun/vehicle_gun.tres", // 14 — the 4x4's mounted gun
		"res://Weapons/ram/ram.tres",           // 15 — a crew vehicle running a unit over
		"res://Weapons/mortar_launcher/mortar_launcher.tres", // 16 — the ground force's carried mortar
		"res://Weapons/knife/knife.tres",       // 17 — the operative's knife, melee
		"res://Weapons/suppressed_pistol/suppressed_pistol.tres", // 18 — the operative's pistol
		"res://Weapons/smoke_grenade/smoke_grenade.tres", // 19 — smoke grenade, thrown
		"res://Weapons/scout_charge/scout_charge.tres",   // 20 — the scout drone's charge
		// docs/LOADOUT_V2.md LR-D3: the primaries' receivers, after the 5.56 (the rifle, 3).
		"res://Weapons/rifle_300/rifle_300.tres", // 21 — .300 receiver
		"res://Weapons/rifle_308/rifle_308.tres", // 22 — .308 receiver
		"res://Weapons/rifle_50/rifle_50.tres",   // 23 — .50 receiver
		"res://Weapons/pump_12ga/pump_12ga.tres", // 24 — 12 ga pump receiver
		"res://Weapons/pump_hesh/pump_hesh.tres", // 25 — 2-bore HESH pump receiver
	};

	/// <summary>The barrels, stocks, optics and shared numbers builds are made of (docs/LOADOUT_V2.md §4.1).</summary>
	private const string PartsPath = "res://Weapons/primary/parts.tres";

	public const byte Hammer = 0;
	public const byte Pistol = 1;
	public const byte Dmr = 2;
	public const byte Rifle = 3;
	public const byte Launcher = 4;

	/// <summary>The technical's gun. Not a loadout choice: no player carries one.</summary>
	public const byte Hmg = 5;

	/// <summary>The tank's gun.</summary>
	public const byte Cannon = 6;

	/// <summary>
	/// The heavy gun a ground-force player deploys and mounts
	/// (docs/IMPLEMENTATION_PLAN.md §M5). It fires the technical's round out of a
	/// bigger belt, and it is the one weapon here with no reload at all: its
	/// magazine is its ammunition, and filling it again is a walk back to the spawn
	/// for a can (<see cref="Fps.EmplacementManager"/>).
	/// </summary>
	public const byte Heavy = 7;

	/// <summary>
	/// A barracks' own gun (docs/NETCODE.md §10.4). The technical's round again, out
	/// of a belt with no bottom: a defence that could run dry is one the ground
	/// force waits out from behind a wall, and then the door is theirs.
	/// </summary>
	public const byte Turret = 8;

	/// <summary>
	/// A barracks' mortar. The one round in the catalog fired on a high arc, and the
	/// answer to cover next to the door.
	/// </summary>
	public const byte Mortar = 9;

	/// <summary>
	/// The marksman in a sniper tower (docs/NETCODE.md §10.5): the DMR's round, one
	/// every two seconds, from a belt with no bottom. Slow enough that a player who
	/// has been seen has a moment to get behind something, and two hits to a kill.
	/// The sniper a tower trains carries the same gun on foot (docs/NETCODE.md §10.8).
	/// </summary>
	public const byte Marksman = 10;

	/// <summary>
	/// The heavy gunner's belt-fed gun (docs/NETCODE.md §10.8): the rifle's round,
	/// faster than a rifle fires it and a hundred and fifty of them before a reload,
	/// which is sixteen seconds of fire. What the gunner is for is how long it keeps
	/// shooting, not how hard (<see cref="Sim.Suppression"/>).
	/// </summary>
	public const byte Lmg = 11;

	/// <summary>
	/// The hand grenade (docs/NETCODE.md §10.9). Not a slot: it is thrown from the off
	/// hand by its own key, whatever is in the other, by a ground-force player and by
	/// a strategist's unit on foot. Its round is on a fuse and its blast is meant for
	/// people — a quarter of it reaches a vehicle or a structure.
	/// </summary>
	public const byte HandGrenade = 12;

	/// <summary>
	/// The FPV drone (docs/CONTROL_POINTS.md §4): not carried, not a slot. A ground-force
	/// player launches one from their side's stock while it holds a drone node, flies it
	/// by looking, and it goes off on what it hits. Its round is the warhead — what a
	/// direct hit and the blast do, under the armour rule every other explosive is — and
	/// its id is what the kill stream names a drone kill by.
	/// </summary>
	public const byte FpvDrone = 13;

	/// <summary>
	/// The 4x4's mounted gun (docs/GROUND_VEHICLES.md §5.8): the 12.7 mm round out of a
	/// hundred-round box, reloading for ever, as every mounted gun does. Not carried: its
	/// trigger is the gunner's while they are at it.
	/// </summary>
	public const byte VehicleGun = 14;

	/// <summary>
	/// A crew vehicle running one of the strategist's units over (GV-D17). No round and no
	/// slot, as the hammer has no round: it is here so that a unit run over is named on
	/// the event stream, in the server's log and in the kill counts as any other kill is.
	/// </summary>
	public const byte Ram = 15;

	/// <summary>
	/// The mortar launcher a ground-force player carries, deploys and mounts as they do
	/// the heavy gun (<see cref="Fps.MortarLauncher"/>): the barracks mortar's 81 mm shell
	/// on the same arc, laid by where the gunner looks, five rounds to its tube and no
	/// reload. What feeds it is an ammunition can set down within a metre of it, five
	/// rounds a can (<see cref="Sim.EmplacementSim.FeedsFrom"/>). Its shell's direct hit
	/// is the one number that differs from the barracks': three of them destroy a tank.
	/// </summary>
	public const byte MortarLauncher = 16;

	/// <summary>
	/// The operative's knife (docs/OUTPOST.md §4.4): an instant swing with no round, as the
	/// hammer is, that kills a full-health player outright. Not carried by any player.
	/// </summary>
	public const byte Knife = 17;

	/// <summary>
	/// The operative's suppressed pistol (docs/OUTPOST.md §4.4): a subsonic 9 mm round with no
	/// crack, a cough heard a few tens of metres off, and no flash to speak of.
	/// </summary>
	public const byte SuppressedPistol = 18;

	/// <summary>
	/// The smoke grenade (docs/OUTPOST.md §4.3): thrown like the hand grenade, on a short
	/// fuse, and harmless — where it goes off a cloud stands that sight lines do not pass
	/// (<see cref="Sim.SmokeField"/>).
	/// </summary>
	public const byte SmokeGrenade = 19;

	/// <summary>
	/// The scout drone's charge (docs/OUTPOST.md §3.3): never fired. Its round is what the
	/// drone's blast does when the strategist orders it to strike, under the armour rule
	/// every other explosive is.
	/// </summary>
	public const byte ScoutCharge = 20;

	/// <summary>
	/// The .300 receiver (docs/LOADOUT_V2.md §4.1, LR-D3): 514 rpm, 26 damage, penetration 1.5,
	/// the 5.56's magazines. A primary's receiver is a catalog weapon, so the spawn record's
	/// weapon id names the cartridge and the audio, the kill stream and the agent's events key
	/// on it as they do on every other weapon. The 5.56 receiver is <see cref="Rifle"/>.
	/// </summary>
	public const byte Rifle300 = 21;

	/// <summary>The .308 receiver: 120 rpm, 60 damage, penetration 3.0, 10 / 20 / 50. The marksman build's (LR-D26).</summary>
	public const byte Rifle308 = 22;

	/// <summary>The .50 receiver: 60 rpm, 110 damage, penetration 5.0, 5 / 10 / 20.</summary>
	public const byte Rifle50 = 23;

	/// <summary>The 12 ga pump receiver: nine pellets of 12, a 45-tick cycle, a tube of 5 or 8 (LR-D6).</summary>
	public const byte Pump12Gauge = 24;

	/// <summary>The 2-bore HESH pump receiver: one explosive round, 150 direct and 80 over 3 m, the launcher's job (LR-D6).</summary>
	public const byte PumpHesh = 25;

	/// <summary>
	/// A rifle build's receiver byte → its catalog id, by index (docs/LOADOUT_V2.md §4.1):
	/// 5.56, .300, .308, .50. A protocol constant, as <see cref="LargeWeapons"/> was: the
	/// record and the kit requests name a receiver by its index here (§10.1). Append only.
	/// </summary>
	public static readonly byte[] RifleReceivers = { Rifle, Rifle300, Rifle308, Rifle50 };

	/// <summary>A pump build's receiver byte → its catalog id: 12 ga, 2-bore HESH. Append only.</summary>
	public static readonly byte[] PumpReceivers = { Pump12Gauge, PumpHesh };

	/// <summary>
	/// No primary (docs/LOADOUT.md L-D1): the large slot's id when a kit carries none.
	/// <see cref="Loadout.NoPrimary"/>, which lives in <c>Scripts/Sim</c> so that the
	/// rules testable without the engine can name it.
	/// </summary>
	public const byte None = Loadout.NoPrimary;

	/// <summary>
	/// The primaries the loadout's old form names (docs/LOADOUT.md §4.1, <see cref="Loadout.PrimaryNames"/>):
	/// what the console's <c>loadout</c>, the agent's old <c>loadout</c> form and the old panel
	/// spell a kit with, mapped to builds by <see cref="FromV1"/>. Record v3 names a primary by
	/// its build (docs/LOADOUT_V2.md §10.1), not by its index here.
	/// </summary>
	public static readonly byte[] LargeWeapons = { Dmr, Rifle, Launcher };

	/// <summary>
	/// The old panel's primaries (docs/LOADOUT.md §7.2), kept for what still names a kit in
	/// the old form: none, then the default kit's rifle. The DMR and the launcher are no longer a player's to
	/// choose (docs/LOADOUT_V2.md LR-D2, LR2): the marksman build and the HESH pump take their
	/// jobs, and their ids stay in the catalog for demos, units and the agent's old
	/// <c>loadout</c> form. Presentation only; what a record or a request names a primary by
	/// is <see cref="LargeWeapons"/>.
	/// </summary>
	public static readonly byte[] PanelPrimaries = { None, Rifle };

	public static WeaponDefinition[] Definitions { get; private set; } = System.Array.Empty<WeaponDefinition>();

	/// <summary>The simulation's view of each weapon, parallel to <see cref="Definitions"/>.</summary>
	public static WeaponStats[] Stats { get; private set; } = System.Array.Empty<WeaponStats>();

	/// <summary>Each weapon's projectile, indexed by the *weapon's* id.</summary>
	public static ProjectileStats[] Projectiles { get; private set; } = System.Array.Empty<ProjectileStats>();

	/// <summary>
	/// What raising each weapon's sights does (<see cref="Ads"/>), parallel to
	/// <see cref="Definitions"/>. Local to whoever is holding the weapon — an aim
	/// state never goes on the wire — but read from the same catalog on every
	/// process, so a weapon's optic is the same one everywhere.
	/// </summary>
	public static AimStats[] Aim { get; private set; } = System.Array.Empty<AimStats>();

	/// <summary>
	/// What carrying each weapon costs (docs/LOADOUT.md §4.1), parallel to
	/// <see cref="Definitions"/>. Tuned in the <c>.tres</c> files and loaded on every
	/// process, so a kit weighs the same on the server and on the client wearing it.
	/// </summary>
	public static CarryStats[] Carry { get; private set; } = System.Array.Empty<CarryStats>();

	/// <summary>
	/// What the default kit weighs: L-D4's reference, at which a player moves at the
	/// speeds their movement states author — 14.2 kg since the armour layers made the
	/// default kit's armour the light layer (docs/ARMOUR_LAYERS.md §2). Computed from
	/// <see cref="Parts"/> rather than written down, so the default kit's speed is exactly 1
	/// however the weights are tuned.
	/// </summary>
	public static float ReferenceWeightKg { get; private set; } = Loadout.ReferenceKg(PrimaryParts.Plan);

	/// <summary>
	/// What the default kit's equipment weighs — all but its armour, 9.8 kg: the stamina
	/// drain's reference (docs/ARMOUR_LAYERS.md §3.2), computed as <see cref="ReferenceWeightKg"/> is.
	/// </summary>
	public static float ReferenceEquipmentKg { get; private set; } = Loadout.ReferenceEquipmentKg(PrimaryParts.Plan);

	/// <summary>
	/// The parts table every build is computed from (docs/LOADOUT_V2.md §4.1, LR-D3):
	/// <c>Weapons/primary/parts.tres</c>'s barrels, stocks and optics, with the receivers
	/// read off their catalog weapons (<see cref="WeaponDefinition.ToReceiverPart"/>). The
	/// plan's table (<see cref="PrimaryParts.Plan"/>) until <see cref="Load"/> runs, and if
	/// the file or a receiver is missing, which <see cref="Load"/> reports as an error.
	/// </summary>
	public static PrimaryParts Parts { get; private set; } = PrimaryParts.Plan;

	public static bool IsLoaded { get; private set; }

	public static int Count => Definitions.Length;

	/// <summary>
	/// Loads the catalog. Called once, from the combat manager's <c>_Ready</c>;
	/// resource loading on a dedicated server is fine — headless Godot substitutes
	/// placeholder meshes for the stripped visuals and the numbers survive
	/// (docs/DEPLOYMENT.md §2).
	/// </summary>
	public static void Load()
	{
		if (IsLoaded)
		{
			return;
		}

		if (LargeWeapons.Length > SimConfig.LargeWeaponChoices)
		{
			// The snapshot has two bits for which one a player carries; a choice past
			// them would be carried and never reported.
			GD.PushError($"[combat] {LargeWeapons.Length} large weapons; the snapshot can name"
				+ $" {SimConfig.LargeWeaponChoices}");
		}

		var definitions = new WeaponDefinition[Paths.Length];
		var stats = new WeaponStats[Paths.Length];
		var projectiles = new ProjectileStats[Paths.Length];
		var aim = new AimStats[Paths.Length];
		var carry = new CarryStats[Paths.Length];

		for (int i = 0; i < Paths.Length; i++)
		{
			var definition = GD.Load<WeaponDefinition>(Paths[i]);
			if (definition == null)
			{
				// Fatal on purpose. A missing weapon means this build disagrees with
				// every other build about what id `i` is, and a shot fired from it would
				// arrive somewhere nobody can account for.
				GD.PushError($"[combat] weapon {i} missing at {Paths[i]}");
				continue;
			}

			definitions[i] = definition;
			stats[i] = definition.ToStats();
			projectiles[i] = definition.Projectile?.ToStats() ?? default;
			aim[i] = definition.ToAimStats();
			carry[i] = definition.ToCarryStats();
		}

		Definitions = definitions;
		Stats = stats;
		Projectiles = projectiles;
		Aim = aim;
		Carry = carry;
		Parts = LoadParts(definitions);
		ReferenceWeightKg = Loadout.ReferenceKg(Parts);
		ReferenceEquipmentKg = Loadout.ReferenceEquipmentKg(Parts);
		IsLoaded = true;

		foreach (byte id in Receivers())
		{
			string mismatch = ReferenceMismatch(id);
			if (mismatch != null)
			{
				// Not fatal: the build is what a player fires. But the id's own numbers are
				// what a demo, a unit or an old request naming it gets, and those should be
				// the gun the build is.
				GD.PushError($"[combat] receiver {id} ({NameOf(id)}) is not its reference build: {mismatch}");
			}
		}
	}

	/// <summary>
	/// The parts table from <see cref="PartsPath"/> and the receivers' definitions; the
	/// plan's table, with an error, when either is missing or broken.
	/// </summary>
	private static PrimaryParts LoadParts(WeaponDefinition[] definitions)
	{
		var table = GD.Load<PrimaryPartsDefinition>(PartsPath);
		string problem = table == null ? $"missing at {PartsPath}" : table.Problem();
		ReceiverPart[] rifles = ReceiversOf(RifleReceivers, definitions, ref problem);
		ReceiverPart[] pumps = ReceiversOf(PumpReceivers, definitions, ref problem);
		if (problem != null)
		{
			GD.PushError($"[combat] primary parts: {problem}; building from the plan's table");
			return PrimaryParts.Plan;
		}

		return table.ToParts(rifles, pumps);
	}

	private static ReceiverPart[] ReceiversOf(byte[] ids, WeaponDefinition[] definitions, ref string problem)
	{
		var parts = new ReceiverPart[ids.Length];
		for (int i = 0; i < ids.Length; i++)
		{
			parts[i] = ids[i] < definitions.Length ? definitions[ids[i]]?.ToReceiverPart() : null;
			if (parts[i] == null)
			{
				problem ??= $"weapon {ids[i]} is not a receiver";
			}
		}

		return parts;
	}

	/// <summary>Every receiver's catalog id: the rifle's, then the pump's.</summary>
	public static System.Collections.Generic.IEnumerable<byte> Receivers()
	{
		foreach (byte id in RifleReceivers)
		{
			yield return id;
		}

		foreach (byte id in PumpReceivers)
		{
			yield return id;
		}
	}

	/// <summary>Which platform a weapon is a receiver of; none for any other weapon.</summary>
	public static Platform PlatformOf(byte id) =>
		Loadout.IndexOf(id, RifleReceivers) >= 0 ? Platform.Rifle
		: Loadout.IndexOf(id, PumpReceivers) >= 0 ? Platform.Pump
		: Platform.None;

	/// <summary>
	/// The catalog id of a build's receiver: what its shots are fired as (LR-D3). <see cref="None"/>
	/// for no primary, or a receiver byte this build has no weapon for.
	/// </summary>
	public static byte ReceiverOf(in PrimaryBuild build)
	{
		byte[] ids = build.Platform switch
		{
			Platform.Rifle => RifleReceivers,
			Platform.Pump => PumpReceivers,
			_ => System.Array.Empty<byte>(),
		};
		return build.Receiver < ids.Length ? ids[build.Receiver] : None;
	}

	/// <summary>
	/// The build a receiver's own definition describes (docs/LOADOUT_V2.md LR-D3): a rifle's
	/// with the standard barrel, the telescoping stock, the reflex sight and the standard
	/// magazine, starting in the definition's mode; a pump's with the standard barrel, the
	/// full stock and the full tube. For the 5.56 that is the default build, today's rifle
	/// (LR-D4). <see cref="PrimaryBuild.None"/> for a weapon that is not a receiver.
	/// </summary>
	public static PrimaryBuild ReferenceBuild(byte id)
	{
		int rifle = Loadout.IndexOf(id, RifleReceivers);
		if (rifle >= 0)
		{
			FireMode mode = Definition(id)?.FireMode == FireMode.Semi ? FireMode.Semi : FireMode.Auto;
			return PrimaryBuild.Rifle((byte)rifle, PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping,
				PrimaryBuild.OpticReflex, PrimaryBuild.MagazineStandard, mode);
		}

		int pump = Loadout.IndexOf(id, PumpReceivers);
		return pump >= 0
			? PrimaryBuild.Pump((byte)pump, PrimaryBuild.BarrelStandard, PrimaryBuild.StockFull, PrimaryBuild.TubeFull)
			: PrimaryBuild.None;
	}

	/// <summary>
	/// How a receiver's own numbers differ from its reference build's as <see cref="Parts"/>
	/// computes it — mode, cadence, magazine, reload, sights, carry and muzzle velocity — or
	/// null when they agree. For the 5.56 this is LR2's "the default build's stats from the
	/// catalog equal <c>rifle.tres</c>", checked at every load.
	/// </summary>
	public static string ReferenceMismatch(byte id)
	{
		WeaponDefinition definition = Definition(id);
		PrimaryBuild build = ReferenceBuild(id);
		if (definition == null || !build.HasPrimary)
		{
			return "not a receiver";
		}

		PrimaryStats built = PrimaryBuild.Stats(build, Parts);
		WeaponStats own = definition.ToStats();
		AimStats aim = definition.ToAimStats();
		CarryStats carry = definition.ToCarryStats();
		const float Kg = 0.005f;
		var wrong = new System.Collections.Generic.List<string>();
		if (own.Mode != built.Weapon.Mode) { wrong.Add($"mode {own.Mode} ≠ {built.Weapon.Mode}"); }
		if (own.TicksBetweenShots != built.Weapon.TicksBetweenShots) { wrong.Add($"cadence {own.TicksBetweenShots} ≠ {built.Weapon.TicksBetweenShots} ticks"); }
		if (own.MagazineSize != built.Weapon.MagazineSize) { wrong.Add($"magazine {own.MagazineSize} ≠ {built.Weapon.MagazineSize}"); }
		if (own.ReloadTicks != built.Weapon.ReloadTicks) { wrong.Add($"reload {own.ReloadTicks} ≠ {built.Weapon.ReloadTicks} ticks"); }
		if (!Mathf.IsEqualApprox(aim.Magnification, built.Aim.Magnification)) { wrong.Add($"magnification {aim.Magnification} ≠ {built.Aim.Magnification}"); }
		if (aim.RaiseTicks != built.Aim.RaiseTicks) { wrong.Add($"aim {aim.RaiseTicks} ≠ {built.Aim.RaiseTicks} ticks"); }
		if (aim.IsScoped != built.Aim.IsScoped) { wrong.Add("scope"); }
		if (Mathf.Abs(carry.WeightKg - built.Carry.WeightKg) > Kg) { wrong.Add($"{carry.WeightKg} ≠ {built.Carry.WeightKg} kg"); }
		if (carry.PouchRounds != built.Carry.PouchRounds) { wrong.Add($"{carry.PouchRounds} ≠ {built.Carry.PouchRounds} rounds a spare"); }
		if (Mathf.Abs(carry.PouchWeightKg - built.Carry.PouchWeightKg) > Kg) { wrong.Add($"a spare {carry.PouchWeightKg} ≠ {built.Carry.PouchWeightKg} kg"); }
		if (!Mathf.IsEqualApprox(RoundFor(id).MuzzleVelocity, built.MuzzleVelocity)) { wrong.Add($"{RoundFor(id).MuzzleVelocity} ≠ {built.MuzzleVelocity} m/s"); }
		return wrong.Count == 0 ? null : string.Join(", ", wrong);
	}

	/// <summary>What a build is (§4.1): its weapon, carry, recoil and sights, computed from <see cref="Parts"/>.</summary>
	public static PrimaryStats StatsOf(in PrimaryBuild build) => PrimaryBuild.Stats(build, Parts);

	/// <summary>What carrying a build and one rig item of its ammunition costs (docs/LOADOUT_V2.md §4.3); nothing for no primary.</summary>
	public static CarryStats CarryFor(in PrimaryBuild build) => StatsOf(build).Carry;

	public static WeaponDefinition Definition(byte id) =>
		id < Definitions.Length ? Definitions[id] : null;

	public static WeaponStats StatsFor(byte id) => id < Stats.Length ? Stats[id] : default;

	/// <summary>The round a weapon fires; default for an id this build does not have, or a swing.</summary>
	public static ProjectileStats RoundFor(byte id) => id < Projectiles.Length ? Projectiles[id] : default;

	/// <summary>
	/// What a weapon's round looks like going off (docs/EFFECTS.md §2.1); none for one
	/// that does not, a swing, or an id this build does not have. Presentation only.
	/// </summary>
	public static ExplosionKind ExplosionOf(byte id) => Definition(id)?.Projectile?.Explosion ?? ExplosionKind.None;

	/// <summary>
	/// What firing a weapon sounds like (docs/AUDIO.md §1); none for a weapon that fires
	/// nothing from a muzzle, or an id this build does not have. Presentation only.
	/// </summary>
	public static ShotKind ShotOf(byte id) => Definition(id)?.Shot ?? ShotKind.None;

	/// <summary>
	/// What a weapon's round sounds like going past the listener (docs/AUDIO.md §2); none
	/// for a round nobody hears go by, a swing, or an id this build does not have.
	/// </summary>
	public static FlybyKind FlybyOf(byte id) => Definition(id)?.Projectile?.Flyby ?? FlybyKind.None;

	/// <summary>
	/// What raising this weapon's sights does. <see cref="AimStats.None"/> for an id
	/// this build does not have, which is the same answer as "there is nothing to
	/// raise" and keeps the caller from having to ask twice.
	/// </summary>
	public static AimStats AimFor(byte id) => id < Aim.Length ? Aim[id] : AimStats.None;

	/// <summary>What carrying a weapon costs; nothing for an id this build does not have, or for no primary.</summary>
	public static CarryStats CarryFor(byte id) => id < Carry.Length ? Carry[id] : default;

	public static string NameOf(byte id) =>
		id == None ? "—" : Definition(id)?.Name.ToString() ?? $"#{id}";

	/// <summary>
	/// Clamps a kit to one this build can spawn (docs/LOADOUT_V2.md §4, LR-D21): its build,
	/// armour and rig trimmed by <see cref="Loadout.Sanitize(LoadoutSelection, PrimaryParts)"/>,
	/// the hammer and the pistol in their slots, and the old form's fields filled in from the
	/// rest — <see cref="LoadoutSelection.Large"/> the build's receiver's id, the magazines and
	/// grenades the rig's — so that whatever still reads a kit by them (the resupply, the bots,
	/// the agent's obs-4) reads the kit worn. Kits arrive from clients, so hostile bytes are
	/// the server's to answer for; a kit in the old form is mapped first (<see cref="FromV1"/>).
	/// </summary>
	public static LoadoutSelection Sanitize(LoadoutSelection loadout)
	{
		LoadoutSelection kit = Loadout.Sanitize(loadout, Parts);
		kit.Melee = Hammer;
		kit.Sidearm = Pistol;
		kit.Large = kit.Build.HasPrimary ? ReceiverOf(kit.Build) : None;
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
		kit.Magazines = (byte)counts.Primary;
		kit.Grenades = (byte)counts.Grenades;
		return kit;
	}

	/// <summary>
	/// The build the old kit form's primary stands for (docs/LOADOUT_V2.md §9): the rifle the
	/// default build, the DMR the marksman build, the launcher the HESH pump, a receiver its
	/// reference build, none none; anything else the default build, as the old form's
	/// sanitizer made an unknown primary the rifle.
	/// </summary>
	public static PrimaryBuild BuildForV1(byte large) => large switch
	{
		None => PrimaryBuild.None,
		Rifle => PrimaryBuild.Default,
		Dmr => PrimaryBuild.Marksman,
		Launcher => PrimaryBuild.Hesh,
		_ => PlatformOf(large) != Platform.None ? ReferenceBuild(large) : PrimaryBuild.Default,
	};

	/// <summary>
	/// A kit in the old form — a primary by id, magazines, grenades, a vest — as the v2 kit
	/// the game wears (<see cref="Loadout.FromV1"/>), sanitized: what the console's
	/// <c>loadout</c>, the agent's <c>loadout</c> op in its old form, the bots' kits and the old
	/// panel ask in until their v2 forms (LR6, LR9).
	/// </summary>
	public static LoadoutSelection FromV1(in LoadoutSelection v1) =>
		Sanitize(Loadout.FromV1(Loadout.Sanitize(v1, LargeWeapons, Rifle), BuildForV1(v1.Large)));

	/// <summary>
	/// A kit as the old form would say it, for whatever still shows or answers in that form —
	/// the old panel, the agent's kit echo, the AI debugger: the primary as the old choice
	/// whose job its build has (a .308 or .50 the DMR, a pump the launcher, any other rifle the
	/// rifle), the rig's spares and grenades as pouches, the vest.
	/// </summary>
	public static LoadoutSelection ToV1(in LoadoutSelection kit)
	{
		LoadoutSelection v1 = kit;
		v1.Large = kit.Build.Platform switch
		{
			Platform.None => None,
			Platform.Pump => Launcher,
			_ => kit.Build.Receiver is PrimaryBuild.Receiver308 or PrimaryBuild.Receiver50 ? Dmr : Rifle,
		};
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
		v1.Grenades = (byte)System.Math.Min(counts.Grenades, SimConfig.MaxGrenades);
		v1.Magazines = (byte)System.Math.Min(counts.Primary, Loadout.PouchSlots - v1.Grenades);
		return Loadout.Sanitize(v1, LargeWeapons, Rifle);
	}

	/// <summary>
	/// <paramref name="kit"/> with <paramref name="build"/> for its primary: its rig's spares
	/// converted to the build's where they sit (<see cref="Rig.Convert"/>, LR-D12), the rest
	/// as it was. A bot's locker run asks for the HESH pump so; an agent seat keeps its bot's
	/// primary over the default kit so.
	/// </summary>
	public static LoadoutSelection WithBuild(in LoadoutSelection kit, in PrimaryBuild build)
	{
		LoadoutSelection with = kit;
		with.Build = build;
		with.Rig = Rig.Convert(kit.Rig, kit.Build, build, out _);
		return Sanitize(with);
	}

	/// <summary>
	/// Reads a kit spelt out by name in the old form — <c>rifle 5 3 light</c>, <c>dmr</c>,
	/// <c>launcher</c> — into the v2 kit this build spawns (<see cref="FromV1"/>), or says which
	/// rule it breaks (<see cref="Loadout.TryParse"/>). The armour is a layer's name
	/// (docs/ARMOUR_LAYERS.md §6); <c>none</c> is refused.
	/// </summary>
	public static bool TryParseKit(string primary, int magazines, int grenades, string armour,
		out LoadoutSelection kit, out string error)
	{
		if (!Loadout.TryParse(primary, magazines, grenades, armour, LargeWeapons, out kit, out error))
		{
			return false;
		}

		kit = FromV1(kit);
		return true;
	}

	/// <summary>Why a kit cannot be taken as it stands (<see cref="Loadout.Check"/>): a bad build, a rig that does not fit, armour that is not one of the three layers; none when it can.</summary>
	public static KitRefusal KitFault(in LoadoutSelection kit) => Loadout.Check(kit, Parts);

	/// <summary>Whether a kit's choices are already ones this build can spawn.</summary>
	public static bool IsValidKit(in LoadoutSelection kit) => KitFault(kit) == KitRefusal.None;

	/// <summary>What a kit weighs [kg] (docs/LOADOUT_V2.md §4.4): its build, its rig's items and its armour.</summary>
	public static float WeightOf(in LoadoutSelection kit) => Loadout.WeightKg(kit, Parts);

	/// <summary>
	/// The speed a kit allows, against the default kit's (L-D4, LR-D19): the factor every
	/// movement state's speed is multiplied by, beside what the player carries in
	/// their arms (docs/LOADOUT.md §5.5).
	/// </summary>
	public static float SpeedScaleOf(in LoadoutSelection kit) => Loadout.SpeedScale(WeightOf(kit), ReferenceWeightKg);

	/// <summary>
	/// How a kit lets its carrier move beyond the weight line (docs/ARMOUR_LAYERS.md §4): its
	/// layer's sprint and slide, and the stamina a sprint drains for its layer and its equipment.
	/// </summary>
	public static Mobility MobilityOf(in LoadoutSelection kit) => Loadout.MobilityOf(kit, Parts, ReferenceEquipmentKg);

	/// <summary>
	/// The kit a player record v4 says (docs/LOADOUT_V2.md §10.1): its build, its armour
	/// pieces and its rig. What a client's prediction and a demo's playback both weigh and arm
	/// from, so neither needs more than the record.
	/// </summary>
	public static LoadoutSelection RecordedKit(in PlayerSnapshot record) => Sanitize(new LoadoutSelection
	{
		Build = record.Build,
		Helmet = record.Armour.Helmet.Tier,
		Armour = record.Armour.Vest.Tier,
		Modules = record.Armour.Modules,
		Rig = record.Rig,
	});

	/// <summary>
	/// A build's round's muzzle velocity factor for a spawn's build byte (docs/LOADOUT_V2.md
	/// §6.1): its barrel's, on the platform the weapon is a receiver of; 1 for any other shot.
	/// </summary>
	public static float MuzzleScaleOf(byte definitionId, byte spawnBarrel) =>
		Parts.MuzzleVelocityFactor(PlatformOf(definitionId), spawnBarrel);

	/// <summary>
	/// The half-angle a pattern shot's nine pellets spread over [rad] (docs/LOADOUT_V2.md LR-D18):
	/// its pump barrel's, from the spawn's build byte; 0 for anything that is not a pump's shot.
	/// </summary>
	public static float PatternRadiansOf(byte definitionId, byte spawnBarrel) =>
		Parts.PatternRadians(PlatformOf(definitionId), spawnBarrel);

	/// <summary>The authored walk and sprint [m/s] where no character is at hand to read them from: the main menu's screen.</summary>
	public const float AuthoredWalk = 5f;

	public const float AuthoredSprint = 8f;

	/// <summary>A slide needs a sprint faster than this [m/s] (§4.4: 5.9 m/s does not slide, 6.1 does).</summary>
	public const float SlideMinSpeed = 6f;

	/// <summary>
	/// The numbers the loadout screen reads off (<see cref="LoadoutEditor"/>, #126), from this
	/// catalog: the parts the simulation builds a primary from, the default kit it arms, and
	/// the four rifle receivers' rounds — damage and penetration from their files — for the
	/// Kit tab's hits to kill (§7.1). The authored walk and sprint are the character's
	/// (<c>fps_controller.AuthoredSpeed</c>), or the scene's 5 and 8 m/s from the main menu.
	/// </summary>
	public static EditorCatalog EditorCatalogFor(float walkSpeed = AuthoredWalk, float sprintSpeed = AuthoredSprint,
		float slideSeconds = EditorCatalog.PlanSlideSeconds)
	{
		var rounds = new ReferenceRound[Parts.RifleReceivers.Length];
		for (int i = 0; i < rounds.Length; i++)
		{
			ReceiverPart receiver = Parts.RifleReceivers[i];
			rounds[i] = new ReferenceRound(receiver.Label, receiver.Damage, receiver.Penetration);
		}

		return new EditorCatalog(Parts, DefaultLoadout, walkSpeed > 0f ? walkSpeed : AuthoredWalk,
			sprintSpeed > 0f ? sprintSpeed : AuthoredSprint, SlideMinSpeed, rounds, slideSeconds: slideSeconds);
	}

	/// <summary>The round a build fires (its receiver's), for the bench's drop curve; the 5.56's for no primary.</summary>
	public static ProjectileStats RoundOf(in PrimaryBuild build) =>
		RoundFor(build.HasPrimary ? ReceiverOf(build) : Rifle);

	/// <summary>
	/// A kit in one line, for a log, the console or a death screen:
	/// <c>5.56 mm / .223 · standard · telescoping stock · reflex · 30 · 5 mags · 3 grenades · 2 pistol mags · light armour</c>.
	/// </summary>
	public static string Describe(in LoadoutSelection kit)
	{
		RigCounts counts = Rig.Counts(kit.Rig, kit.Build);
		return PrimaryBuild.Describe(kit.Build, Parts)
			+ (kit.Build.HasPrimary ? $" · {Many(counts.Primary, kit.Build.HasDrum ? "drum" : kit.Build.Platform == Platform.Pump ? "carrier" : "mag")}" : string.Empty)
			+ $" · {Many(counts.Grenades, "grenade")} · {Many(counts.Pistol, "pistol mag")}"
			+ $" · {ArmourLayers.NameOf(ArmourLayers.LayerOf(kit))} armour";
	}

	private static string Many(int n, string what) => $"{n} {what}{(n == 1 ? string.Empty : "s")}";

	/// <summary>
	/// A kit, what it weighs and the speed it leaves, for the console and the death
	/// screen (docs/LOADOUT.md §7.3): <c>… · 14.2 kg · 100 %</c>.
	/// </summary>
	public static string DescribeWithLoad(in LoadoutSelection kit) =>
		$"{Describe(kit)} · {WeightOf(kit):0.0} kg · {SpeedScaleOf(kit) * 100f:0} %";

	public static bool IsLargeWeapon(byte id) => LargeChoiceOf(id) >= 0;

	/// <summary>Where a large weapon is in <see cref="LargeWeapons"/>, or -1 for anything else.</summary>
	public static int LargeChoiceOf(byte id) => Loadout.IndexOf(id, LargeWeapons);

	/// <summary>
	/// The large weapon at an index in <see cref="LargeWeapons"/>, as a snapshot
	/// names it. False for an index this build has no weapon at.
	/// </summary>
	public static bool TryLargeWeaponAt(int choice, out byte id)
	{
		bool known = choice >= 0 && choice < LargeWeapons.Length;
		id = known ? LargeWeapons[choice] : Rifle;
		return known;
	}

	/// <summary>
	/// The kit a player who has not chosen one spawns with, every bot's but for its
	/// primary, and every agent seat's (docs/LOADOUT_V2.md LR-D10): the default build, four
	/// magazines on the chest and one on the cummerbund, three grenades, two pistol magazines,
	/// and the light armour layer — 14.2 kg, the speed line's reference (docs/ARMOUR_LAYERS.md §2).
	/// </summary>
	public static LoadoutSelection DefaultLoadout => Sanitize(Loadout.DefaultKit);
}
