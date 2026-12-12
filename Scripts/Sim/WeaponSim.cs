using System;

namespace Gdpyr.Sim;

/// <summary>How a weapon responds to the trigger.</summary>
public enum FireMode : byte
{
	/// <summary>One round per trigger pull.</summary>
	Semi,

	/// <summary>Fires for as long as the trigger is held.</summary>
	Auto,

	/// <summary>
	/// One round, then a cycle before the next: a single-shot launcher or a bolt
	/// gun. Mechanically a <see cref="Semi"/> weapon with a magazine of one, whose
	/// reload is the cycling.
	/// </summary>
	Single,

	/// <summary>
	/// A pump action (docs/LOADOUT_V2.md §4.7, LR-D6): one round a pull, then the
	/// receiver's cycle before the next. Its reload moves one shell at a time from the
	/// reserve until the tube is full or the reserve is empty, and a pull of the trigger
	/// ends it after the shell going in.
	/// </summary>
	Pump,
}

/// <summary>What one weapon does, in ticks and rounds rather than seconds and RPM.</summary>
public readonly struct WeaponStats
{
	public readonly FireMode Mode;

	/// <summary>Minimum ticks between two shots. Never below one: the tick is the floor on rate of fire.</summary>
	public readonly int TicksBetweenShots;

	/// <summary>Rounds per magazine, or 0 for a weapon that does not consume ammunition.</summary>
	public readonly int MagazineSize;

	public readonly int ReloadTicks;

	/// <summary>Damage to an unarmoured target at the point of impact.</summary>
	public readonly float Damage;

	/// <summary>
	/// True for a weapon resolved as an instantaneous swing rather than as a
	/// projectile. The sim treats the two identically; only the resolution differs.
	/// </summary>
	public readonly bool IsMelee;

	/// <summary>Reach of a melee swing [m]. Zero for everything else.</summary>
	public readonly float RangeMeters;

	/// <summary>Sweep radius of a melee swing [m]: a hammer is a shapecast, not a ray.</summary>
	public readonly float SweepRadiusMeters;

	/// <summary>
	/// Half-angle of the accuracy cone [rad], or 0 for a weapon that puts every
	/// round exactly where it was pointed (docs/IMPLEMENTATION_PLAN.md §7).
	///
	/// Zero for all four of M2's weapons on purpose: they were tuned without a cone
	/// and widening them is a playtest decision, not a side effect of the mechanism
	/// arriving. Units carry theirs on <c>UnitDefinition</c>, which is what M3
	/// actually needed it for.
	/// </summary>
	public readonly float SpreadRadians;

	/// <summary>
	/// A selector between semi and auto (docs/LOADOUT_V2.md LR-D26): every rifle build has
	/// one. <see cref="Mode"/> is then the mode a life starts in, and the mode it fires in is
	/// <see cref="WeaponState.Mode"/>, which <see cref="WeaponSim.SwitchFireMode"/> changes.
	/// </summary>
	public readonly bool SelectFire;

	public WeaponStats(FireMode mode, int ticksBetweenShots, int magazineSize, int reloadTicks, float damage,
		bool isMelee = false, float rangeMeters = 0f, float sweepRadiusMeters = 0f, float spreadRadians = 0f,
		bool selectFire = false)
	{
		Mode = mode;
		TicksBetweenShots = Math.Max(ticksBetweenShots, 1);
		MagazineSize = Math.Max(magazineSize, 0);
		ReloadTicks = Math.Max(reloadTicks, 0);
		Damage = damage;
		IsMelee = isMelee;
		RangeMeters = rangeMeters;
		SweepRadiusMeters = sweepRadiusMeters;
		SpreadRadians = MathF.Max(spreadRadians, 0f);
		SelectFire = selectFire;
	}

	/// <summary>True for a weapon with no magazine to run dry, such as the hammer.</summary>
	public bool HasUnlimitedAmmo => MagazineSize == 0;

	/// <summary>
	/// Rate of fire as a whole number of ticks. Rounding here rather than carrying a
	/// fractional accumulator is deliberate: a weapon's cadence has to be a function
	/// of the tick index alone, or a replayed tick could produce a shot the original
	/// did not. The cost is that authored RPM is quantized — at 60 Hz, 600 RPM is
	/// exact and 700 RPM becomes 720.
	/// </summary>
	public static int TicksPerShot(float roundsPerMinute) =>
		roundsPerMinute <= 0f ? 1 : Math.Max(1, (int)MathF.Round(SimConfig.TickRate * 60f / roundsPerMinute));

	public static int SecondsToTicks(float seconds) =>
		seconds <= 0f ? 0 : Math.Max(1, (int)MathF.Round(seconds * SimConfig.TickRate));
}

/// <summary>
/// One weapon's mutable state. A struct, and small: it is copied per tick, and on
/// a client it is copied again every time the HUD asks what it holds.
/// </summary>
public struct WeaponState
{
	/// <summary>Index into the weapon catalog. A protocol value, not a pointer.</summary>
	public byte DefinitionId;

	public short Ammo;

	/// <summary>The earliest tick this weapon may fire on.</summary>
	public uint NextFireTick;

	/// <summary>The tick a reload in progress completes on, or 0 when none is.</summary>
	public uint ReloadEndTick;

	/// <summary>
	/// Rounds this weapon has fired this life. Not a statistic: it is half the seed
	/// of the accuracy cone (<see cref="Spread.Seed"/>), which is why it is
	/// incremented inside the deterministic weapon step rather than by whoever is
	/// counting. The owning client and the server run the same step over the same
	/// inputs, so they agree on it without it ever going on the wire.
	/// </summary>
	public uint ShotIndex;

	/// <summary>
	/// Spare rounds a reload draws from (docs/LOADOUT.md L-D2), or -1 for a weapon
	/// that reloads forever: the pistol, every unit's weapon and every mounted gun. A
	/// player's primary is the one weapon with a bottom to its pouches.
	/// </summary>
	public short Reserve;

	/// <summary>
	/// The kick the last shot left at [rad]: up, and sideways in <see cref="Aim.Direction"/>'s
	/// sense (docs/LOADOUT_V2.md §4.5). <see cref="Recoil.Offset"/> adds that shot's own kick
	/// and what has come back since; <see cref="WeaponSim.FireDirection(in WeaponState, in WeaponStats, in RecoilStats, int, Godot.Vector3, float)"/>
	/// adds this to the aim. 0 for a weapon that does not kick. Not on the wire: the owning
	/// client derives it from the inputs it predicts, as it does <see cref="ShotIndex"/> (§6.2).
	/// </summary>
	public float KickPitch;

	/// <inheritdoc cref="KickPitch"/>
	public float KickYaw;

	/// <summary>The tick the last shot of a kicking weapon left on; recovery waits <see cref="Recoil.RecoveryDelayTicks"/> after it.</summary>
	public uint LastShotTick;

	/// <summary>
	/// The mode a select-fire weapon fires in (LR-D26): semi or auto, from
	/// <see cref="WeaponStats.Mode"/> when the weapon is readied. Ignored for a weapon
	/// without a selector, which fires in its stats' mode.
	/// </summary>
	public FireMode Mode;

	/// <summary>A pump's trigger was pulled during its reload: the reload ends after the shell going in (§4.7).</summary>
	public bool StopReload;

	public readonly bool IsReloading => ReloadEndTick != 0;

	/// <summary>A slot with nothing in it: the large slot of a kit with no primary.</summary>
	public readonly bool IsEmpty => DefinitionId == Loadout.NoPrimary;

	public readonly bool HasUnlimitedReserve => Reserve < 0;

	/// <param name="reserve">Spare rounds, or -1 — the default — for unlimited reloads.</param>
	public static WeaponState Ready(byte definitionId, in WeaponStats stats, int reserve = -1) => new()
	{
		DefinitionId = definitionId,
		Ammo = (short)stats.MagazineSize,
		NextFireTick = 0,
		ReloadEndTick = 0,
		ShotIndex = 0,
		Reserve = (short)Math.Clamp(reserve, -1, short.MaxValue),
		Mode = stats.Mode,
	};

	/// <summary>Nothing in the slot: it never fires, never reloads and cannot be selected.</summary>
	public static WeaponState Empty => new() { DefinitionId = Loadout.NoPrimary };
}

/// <summary>What a weapon did on one tick.</summary>
public enum WeaponAction : byte
{
	None,
	Fire,
	ReloadStart,
	ReloadFinish,

	/// <summary>The trigger was pulled on an empty magazine with no reload possible.</summary>
	DryFire,

	/// <summary>A pump's shell went into the tube, and its reload goes on with the next (§4.7).</summary>
	ReloadShell,

	/// <summary>
	/// The selector moved between semi and auto (LR-D26), on a press of
	/// <see cref="InputButtons.FireMode"/>. A weapon event like a reload: the owning client
	/// predicts it, so the record's mode waits for the frame to be acknowledged.
	/// </summary>
	SwitchMode,
}

/// <summary>
/// The firing half of the character simulation: a pure function of
/// (state, stats, input, tick), for exactly the reason movement is
/// (docs/NETCODE.md §3.1).
///
/// The server is the only authority on whether a shot happened — it runs this over
/// the inputs it received — but the owning client runs the identical function on
/// the identical frame, which is what lets it put a tracer and an ammo count on
/// screen on the same tick it pulled the trigger, without waiting a round trip
/// (docs/NETCODE.md §4.3).
///
/// Everything that could make the two disagree is kept out: no wall-clock time, no
/// random spread, no <c>Input</c>.
/// </summary>
public static class WeaponSim
{
	/// <summary>
	/// Advances one weapon by a tick and reports what it did. The caller turns a
	/// <see cref="WeaponAction.Fire"/> into a projectile or a swing; this function
	/// knows nothing about either.
	/// </summary>
	public static WeaponAction Step(ref WeaponState state, in WeaponStats stats, in InputContext input, uint tick) =>
		Step(ref state, stats, RecoilStats.None, input, tick);

	/// <summary>
	/// <see cref="Step(ref WeaponState, in WeaponStats, in InputContext, uint)"/> for a
	/// weapon that kicks (docs/LOADOUT_V2.md §4.5): a shot also moves the kick on
	/// (<see cref="Recoil.Fire"/>). With <see cref="RecoilStats.None"/> — every unit's and
	/// mounted weapon — the state is left exactly as the step without recoil leaves it.
	/// </summary>
	public static WeaponAction Step(ref WeaponState state, in WeaponStats stats, in RecoilStats recoil,
		in InputContext input, uint tick)
	{
		if (state.IsEmpty)
		{
			// Belt and braces: the slot cannot be selected (SelectSlot), and an empty
			// slot's stats are the default ones, which read as a weapon with no magazine
			// to run dry.
			return WeaponAction.None;
		}

		// The selector, on its key's press (LR-D26): a tick that moves it does nothing else,
		// and a weapon without one ignores the key, as a unit's and a mounted gun's do.
		if (input.JustPressed(InputButtons.FireMode) && SwitchFireMode(ref state, stats))
		{
			return WeaponAction.SwitchMode;
		}

		if (state.IsReloading && stats.Mode == FireMode.Pump)
		{
			return StepShells(ref state, stats, input, tick);
		}

		if (state.IsReloading)
		{
			if (tick < state.ReloadEndTick)
			{
				return WeaponAction.None;
			}

			// A finite reserve gives what it has, up to a full magazine (L-D2).
			int moved = stats.MagazineSize - state.Ammo;
			if (!state.HasUnlimitedReserve)
			{
				moved = Math.Min(moved, (int)state.Reserve);
				state.Reserve -= (short)moved;
			}

			state.Ammo += (short)moved;
			state.ReloadEndTick = 0;

			// The round that just finished chambering cannot also be fired this tick;
			// without this a held trigger fires on the reload's last tick.
			state.NextFireTick = Math.Max(state.NextFireTick, tick + 1);
			return WeaponAction.ReloadFinish;
		}

		if (input.JustPressed(InputButtons.Reload) && CanReload(state, stats))
		{
			return BeginReload(ref state, stats, tick);
		}

		bool wantsToFire = ModeOf(state, stats) == FireMode.Auto
			? input.Held(InputButtons.Fire)
			: input.JustPressed(InputButtons.Fire);

		if (!wantsToFire || tick < state.NextFireTick)
		{
			return WeaponAction.None;
		}

		if (!stats.HasUnlimitedAmmo && state.Ammo <= 0)
		{
			// An empty magazine reloads itself rather than clicking: for a
			// single-shot launcher this *is* the cycling, and for everything else it
			// is what a player would have pressed next anyway.
			return CanReload(state, stats) ? BeginReload(ref state, stats, tick) : WeaponAction.DryFire;
		}

		if (!stats.HasUnlimitedAmmo)
		{
			state.Ammo--;
		}
		state.NextFireTick = tick + (uint)stats.TicksBetweenShots;
		if (recoil.Kicks)
		{
			// Before the count: the shot leaves at the kick accumulated before it, and
			// the kick it adds is the one Recoil.Offset reads off the new count.
			Recoil.Fire(ref state, recoil, tick);
		}

		state.ShotIndex++;
		return WeaponAction.Fire;
	}

	/// <summary>The mode a weapon fires in: the selected one for a select-fire weapon (LR-D26), else its stats'.</summary>
	public static FireMode ModeOf(in WeaponState state, in WeaponStats stats) =>
		stats.SelectFire && state.Mode is FireMode.Semi or FireMode.Auto ? state.Mode : stats.Mode;

	/// <summary>
	/// The selector (LR-D26): semi to auto and back, on a weapon that has one. False, and
	/// nothing changed, for any other. A function of the state alone, so a replayed press
	/// selects what the original did; the <c>fire_mode</c> action that calls it is LR4's.
	/// </summary>
	public static bool SwitchFireMode(ref WeaponState state, in WeaponStats stats)
	{
		if (!stats.SelectFire || state.IsEmpty)
		{
			return false;
		}

		state.Mode = ModeOf(state, stats) == FireMode.Auto ? FireMode.Semi : FireMode.Auto;
		return true;
	}

	/// <summary>
	/// The direction a shot actually leaves in, given where it was aimed. Call it
	/// with the state <see cref="Step"/> just returned <see cref="WeaponAction.Fire"/>
	/// from, so that <see cref="WeaponState.ShotIndex"/> names this round and not the
	/// last one — the server and the owning client both do, and that is what makes
	/// their two tracers the same line (docs/NETCODE.md §4.3).
	/// </summary>
	public static Godot.Vector3 FireDirection(in WeaponState state, in WeaponStats stats, int ownerId,
		Godot.Vector3 aim) =>
		Spread.Apply(aim, stats.SpreadRadians, Spread.Seed(ownerId, state.DefinitionId, state.ShotIndex));

	/// <summary>
	/// The direction a built primary's shot leaves in (docs/LOADOUT_V2.md §4.5): the aim,
	/// plus the kick accumulated before the shot (<see cref="WeaponState.KickPitch"/>,
	/// <see cref="WeaponState.KickYaw"/>), then pushed about inside the cone for how far
	/// the sights are up — <paramref name="aimed"/>, 0 at the hip and 1 aimed
	/// (<see cref="Ads.Progress"/>) — seeded as every cone is (<see cref="Spread.Seed"/>).
	/// With <see cref="RecoilStats.None"/> it is the overload without recoil.
	/// </summary>
	public static Godot.Vector3 FireDirection(in WeaponState state, in WeaponStats stats, in RecoilStats recoil,
		int ownerId, Godot.Vector3 aim, float aimed) =>
		Spread.Apply(Recoil.Apply(aim, state.KickPitch, state.KickYaw), Recoil.Cone(recoil, stats, aimed),
			Spread.Seed(ownerId, state.DefinitionId, state.ShotIndex));

	/// <summary>
	/// The direction a blind round leaves in from cover (docs/THIRD_PERSON.md §5): the aim plus
	/// the kick, as any shot's, pushed about in the hip cone widened to at least
	/// <see cref="PlayerCover.BlindConeRadians"/> — whatever the sights were doing, nobody is
	/// looking down them — seeded as every cone is, so the owning client's tracer goes where the
	/// server's round does.
	/// </summary>
	public static Godot.Vector3 BlindFireDirection(in WeaponState state, in WeaponStats stats, in RecoilStats recoil,
		int ownerId, Godot.Vector3 aim) =>
		Spread.Apply(Recoil.Apply(aim, state.KickPitch, state.KickYaw),
			PlayerCover.BlindCone(Recoil.Cone(recoil, stats, 0f)),
			Spread.Seed(ownerId, state.DefinitionId, state.ShotIndex));

	/// <summary>Every slot holds something: what <see cref="SelectSlot"/> assumes when not told otherwise.</summary>
	public const int AllSlots = (1 << SimConfig.WeaponSlots) - 1;

	/// <summary>
	/// The slot the character has switched to, from the weapon keys. Edge-triggered
	/// off the recorded frame rather than the device, so a replay picks the same
	/// weapon the original tick did.
	///
	/// <paramref name="occupied"/> has a bit per slot that holds a weapon; a key for an
	/// empty one does nothing (docs/LOADOUT.md §4.2). The mask comes from the kit,
	/// which the server and the owning client both know, so both ignore the same key.
	/// </summary>
	public static int SelectSlot(int currentSlot, in InputContext input, int occupied = AllSlots)
	{
		if (input.JustPressed(InputButtons.Weapon1) && (occupied & 1) != 0) { return 0; }
		if (input.JustPressed(InputButtons.Weapon2) && (occupied & 2) != 0) { return 1; }
		if (input.JustPressed(InputButtons.Weapon3) && (occupied & 4) != 0) { return 2; }
		return currentSlot;
	}

	private static bool CanReload(in WeaponState state, in WeaponStats stats) =>
		!stats.HasUnlimitedAmmo && stats.ReloadTicks > 0 && state.Ammo < stats.MagazineSize
		&& state.Reserve != 0;

	private static WeaponAction BeginReload(ref WeaponState state, in WeaponStats stats, uint tick)
	{
		state.ReloadEndTick = tick + (uint)stats.ReloadTicks;
		state.StopReload = false;
		return WeaponAction.ReloadStart;
	}

	/// <summary>
	/// A pump's reload (§4.7): every <see cref="WeaponStats.ReloadTicks"/> one shell goes
	/// from the reserve into the tube, until the tube is full, the reserve is empty, or the
	/// trigger has been pulled since the shell going in started — which then finishes,
	/// and the next pull fires.
	/// </summary>
	private static WeaponAction StepShells(ref WeaponState state, in WeaponStats stats, in InputContext input, uint tick)
	{
		if (input.JustPressed(InputButtons.Fire))
		{
			state.StopReload = true;
		}

		if (tick < state.ReloadEndTick)
		{
			return WeaponAction.None;
		}

		if (state.Ammo < stats.MagazineSize && state.Reserve != 0)
		{
			state.Ammo++;
			if (!state.HasUnlimitedReserve)
			{
				state.Reserve--;
			}
		}

		if (state.Ammo >= stats.MagazineSize || state.Reserve == 0 || state.StopReload)
		{
			state.ReloadEndTick = 0;
			state.StopReload = false;

			// As a magazine's: the shell that has just gone in is not also fired this tick.
			state.NextFireTick = Math.Max(state.NextFireTick, tick + 1);
			return WeaponAction.ReloadFinish;
		}

		state.ReloadEndTick = tick + (uint)stats.ReloadTicks;
		return WeaponAction.ReloadShell;
	}
}

/// <summary>
/// A ground-force player's kit (docs/LOADOUT.md L-D1): three weapons as catalog ids,
/// the pouches and the vest. Chosen before a spawn (docs/IMPLEMENTATION_PLAN.md §M2)
/// — a menu mid-life would make every firefight a menu. The one exception is the
/// large weapon, which a weapon locker at the spawn swaps (docs/NETCODE.md §10.6): a
/// walk back, not a keypress, and so not something done in a firefight.
/// </summary>
public struct LoadoutSelection : IEquatable<LoadoutSelection>
{
	public byte Melee;
	public byte Sidearm;

	/// <summary>The primary, or <see cref="Loadout.NoPrimary"/>.</summary>
	public byte Large;

	/// <summary>Pouches holding a reload of the primary.</summary>
	public byte Magazines;

	/// <summary>Pouches holding a hand grenade, and so the grenades a life starts with.</summary>
	public byte Grenades;

	/// <summary>
	/// The armour layer (docs/ARMOUR_LAYERS.md §2), named by its vest's tier — light, medium
	/// or heavy — and the vest itself, the piece over the torso. The helmet and the modules
	/// below are the layer's (<see cref="ArmourLayers.Wear"/>); a kit whose are not is refused.
	/// </summary>
	public BodyArmourTier Armour;

	// ---- loadout v2 (docs/LOADOUT_V2.md §4.3, #115) ---------------------------------
	// The build, the rest of the armour set and the rig. Only the v2 rules read them
	// (Loadout's overloads taking PrimaryParts, LoadoutEditor); the record, the requests and
	// the spawn still read Large, Magazines and Grenades until LR3 (#120) moves them across.

	/// <summary>The primary as a build (LR-D2); <see cref="PrimaryBuild.None"/> for no primary.</summary>
	public PrimaryBuild Build;

	/// <summary>The helmet (LR-D7): standard (<see cref="BodyArmourTier.Light"/>), or heavy for the heavy layer.</summary>
	public BodyArmourTier Helmet;

	/// <summary>The armour modules worn (LR-D7): the layer's (<see cref="ArmourLayers.ModulesOf"/>).</summary>
	public ArmourModules Modules;

	/// <summary>The chest rig's ten slots (LR-D11).</summary>
	public Rig Rig;

	public readonly byte this[int slot] => slot switch
	{
		0 => Melee,
		1 => Sidearm,
		_ => Large,
	};

	public readonly bool HasPrimary => Large != Loadout.NoPrimary;

	public readonly bool Equals(LoadoutSelection other) =>
		Melee == other.Melee && Sidearm == other.Sidearm && Large == other.Large
		&& Magazines == other.Magazines && Grenades == other.Grenades && Armour == other.Armour
		&& Build == other.Build && Helmet == other.Helmet && Modules == other.Modules && Rig == other.Rig;

	public override readonly bool Equals(object obj) => obj is LoadoutSelection other && Equals(other);

	public override readonly int GetHashCode() =>
		HashCode.Combine(HashCode.Combine(Melee, Sidearm, Large, Magazines, Grenades, Armour), Build, Helmet, Modules, Rig);

	public static bool operator ==(LoadoutSelection a, LoadoutSelection b) => a.Equals(b);

	public static bool operator !=(LoadoutSelection a, LoadoutSelection b) => !a.Equals(b);
}
