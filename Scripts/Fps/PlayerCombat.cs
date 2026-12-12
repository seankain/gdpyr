using Gdpyr.Core;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Fps;

/// <summary>
/// One player's combat state: health, three weapons, and the record of where their
/// hitbox has been.
///
/// A plain class rather than a node. It outlives a death — the character node is
/// moved on respawn, not rebuilt — and putting it on the character would tie the
/// server's authority over a player's health to a scene it does not otherwise care
/// about.
/// </summary>
public sealed class PlayerCombat
{
	public PlayerCombat(int peerId, fps_controller character)
	{
		PeerId = peerId;
		Character = character;
		Loadout = WeaponCatalog.DefaultLoadout;
		PendingLoadout = Loadout;
		Equip(Loadout);
	}

	public int PeerId { get; }

	public fps_controller Character { get; set; }

	public int Health { get; private set; } = SimConfig.MaxHealth;

	/// <summary>
	/// Which side this player is on (docs/IMPLEMENTATION_PLAN.md §M3).
	///
	/// The server's copy is <see cref="Match.TeamService"/>'s and is mirrored here;
	/// a client's is driven by the team bit in the player snapshot, which is why it
	/// is a plain setter rather than something only the server may write
	/// (docs/NETCODE.md §7).
	/// </summary>
	public Team Team { get; set; } = Team.GroundForce;

	/// <summary>
	/// True while this player has been asked which side they want and has not
	/// answered (<see cref="Match.TeamService.RequireChoice"/>). The server's copy is
	/// the authority and is mirrored here the way <see cref="Team"/> is; a client
	/// sets its own from the request the server sends it.
	///
	/// Nothing new happens to a character while this is true — the player is simply
	/// not alive, which the simulation has meant "keep the look angles and ignore the
	/// rest" since M1. That is the whole reason the role menu needed no third team
	/// and no wire change (docs/IMPLEMENTATION_PLAN.md §M3).
	/// </summary>
	public bool AwaitingRole { get; set; }

	/// <summary>
	/// A strategist has no body on the field. Rather than a second lifecycle for a
	/// character that is present but not playing, they are simply never alive: the
	/// simulation already feeds a character that is not alive nothing but its look
	/// angles, hides it, takes it off the player collision layer and refuses to
	/// damage it. Switching sides is then one assignment in each direction.
	///
	/// A player who has not yet picked a side is not alive either, for the same
	/// reason and by the same mechanism.
	/// </summary>
	public bool IsAlive => !AwaitingRole && Team == Team.GroundForce && Health > 0;

	/// <summary>True for a player who is on the ground and has been killed.</summary>
	public bool IsDowned => !AwaitingRole && Team == Team.GroundForce && Health <= 0;

	/// <summary>The tick a dead player comes back on. Only meaningful while dead.</summary>
	public uint RespawnTick { get; set; }

	/// <summary>Equipped slot: 0 melee, 1 sidearm, 2 large.</summary>
	public int Slot { get; set; }

	/// <summary>
	/// What this life is carrying: the kit it was spawned with, or the one it took at
	/// a weapon locker since (docs/LOADOUT.md §5.3) — a build, an armour set and a rig
	/// since record v3 (docs/LOADOUT_V2.md §10.1). The next life starts from
	/// <see cref="PendingLoadout"/>, which a locker's kit also sets (L-D11). On a
	/// client it is the server's word, read off the player record, which is what its
	/// reserve, its reload and its speed are derived from.
	/// </summary>
	public LoadoutSelection Loadout
	{
		get => _loadout;
		private set
		{
			_loadout = value;
			Primary = WeaponCatalog.StatsOf(value.Build);
			LoadKg = WeaponCatalog.WeightOf(value);
			LoadScale = Sim.Loadout.SpeedScale(LoadKg, WeaponCatalog.ReferenceWeightKg);
			Mobility = WeaponCatalog.MobilityOf(value);
		}
	}

	/// <summary>
	/// What <see cref="Loadout"/>'s build is (docs/LOADOUT_V2.md §4.1): the weapon the large
	/// slot is stepped as — mode, cadence, magazine, reload — its sights and its carry,
	/// computed from the catalog's parts once per kit rather than per tick. The receiver's
	/// catalog id names the gun on the wire; its numbers are these.
	/// </summary>
	public PrimaryStats Primary { get; private set; }

	private LoadoutSelection _loadout;

	/// <summary>
	/// What <see cref="Loadout"/> weighs [kg]: the kit as taken, not as spent (L-D5), so
	/// it changes where the kit does — a spawn, a locker, and on a client the record —
	/// and nowhere else.
	/// </summary>
	public float LoadKg { get; private set; }

	/// <summary>
	/// The share of their movement states' speeds this kit lets the player keep (L-D4),
	/// 1 for the default kit; multiplied by the carry's scale before every simulated
	/// tick, on the server and the owning client alike (docs/LOADOUT.md §5.5).
	/// </summary>
	public float LoadScale { get; private set; } = 1f;

	/// <summary>
	/// How this kit lets the player move beyond <see cref="LoadScale"/> (docs/ARMOUR_LAYERS.md
	/// §4): its armour layer's sprint and slide, and the stamina a tick of sprint drains for the
	/// layer and the equipment. Changes where the kit does, and is handed to the character before
	/// every simulated tick, on the server and the owning client alike.
	/// </summary>
	public Mobility Mobility { get; private set; } = Mobility.Default;

	/// <summary>The loadout the next spawn will use, as the player has asked for it.</summary>
	public LoadoutSelection PendingLoadout { get; set; }

	public readonly WeaponState[] Weapons = new WeaponState[SimConfig.WeaponSlots];

	/// <summary>
	/// Hand grenades this life (docs/NETCODE.md §10.9): the kit's grenade pouches at
	/// every spawn (docs/LOADOUT.md L-D1), thrown by their own key whatever slot is up.
	/// Stepped from the recorded frames on the server and the owning client alike, as
	/// a weapon is.
	/// </summary>
	public GrenadeState Grenades;

	/// <summary>
	/// The armour this life is wearing, a piece over each region, and the points each has
	/// left (docs/LOADOUT_V2.md §4.2, LR-D7): full at every spawn, and at a locker for a
	/// piece changed (LR-D22). Server-side it is the authority; a client's is the record's,
	/// which carries the vest's and the helmet's points whole and the modules' to a seventh
	/// (§10.1) — nothing on a client predicts damage.
	/// </summary>
	public ArmourSet Armour;

	/// <summary>
	/// The vest: the torso's piece of <see cref="Armour"/>, which every hit wears down until
	/// hits have regions (LR4) — today's rule (<see cref="BodyArmour.Absorb(ref BodyArmourState, float, bool)"/>).
	/// </summary>
	public ref BodyArmourState Vest => ref Armour.Vest;

	/// <summary>
	/// How far up this player's sights are (<see cref="Ads"/>). Advanced by the same
	/// pure step on the server and on the owning client, from the same recorded
	/// frames, so it needs no room in the snapshot: nobody but the player behind them
	/// can see their own sights, and the one process that draws them is the one that
	/// sampled the button.
	/// </summary>
	public AimState Aim;

	/// <summary>Where this player's hitbox has been (docs/NETCODE.md §5). Server-side.</summary>
	public readonly HitboxHistory History = new();

	/// <summary>
	/// Server-side: the look angles and buttons of this player's latest frame, before a
	/// pilot's body is given a look-only one (docs/CONTROL_POINTS.md §4). What steers
	/// and detonates their drone on the tick the drones fly.
	/// </summary>
	public float DroneYaw;

	public float DronePitch;

	public ushort DroneButtons;

	/// <summary>Server-side: the tick this player's last drone stopped flying, 0 for never — the relaunch lockout.</summary>
	public uint DroneEndedTick;

	/// <summary>
	/// The use key, as a tap or a hold (docs/IMPLEMENTATION_PLAN.md §M5). On the
	/// authority it decides emplacement transitions, the one player action here that is
	/// not predicted (<see cref="EmplacementManager.ServerUse"/>). On the owning client
	/// it is stepped over the same predicted frames for one thing only: a tap at a
	/// weapon locker opens its panel there (<see cref="EmplacementManager.PredictUse"/>,
	/// docs/LOADOUT.md §7.2). A process steps one player's tracker one way or the other,
	/// never both.
	/// </summary>
	public UseTracker Use;

	/// <summary>
	/// How far back this player's shots are compensated, in ticks. Derived from the
	/// RTT their client reports and clamped hard, because that number is a claim and
	/// not a measurement (docs/NETCODE.md §4.3).
	/// </summary>
	public int LagCompensationTicks { get; set; }

	public int Kills { get; set; }

	public int Deaths { get; set; }

	/// <summary>Shots this player's weapons have fired. For the net HUD.</summary>
	public int ShotsFired { get; set; }

	/// <summary>
	/// Server-side: rounds the large slot has fired this life, reported as a kill's
	/// <c>rounds_fired</c> (docs/LOADOUT.md L0, which sizes the default kit's spare
	/// magazines from it). Reset at every spawn and not by a locker's kit: the life
	/// spending them is the same one.
	/// </summary>
	public int PrimaryRoundsThisLife { get; set; }

	/// <summary>
	/// Server-side: the tick this player last took a kit at a locker, 0 for never — what
	/// holds them to one a quarter-second (<see cref="KitRequest.MinIntervalTicks"/>).
	/// </summary>
	public uint LastKitTick { get; set; }

	/// <summary>
	/// The tick anything last hurt this player, a hit the vest took whole included; 0
	/// for never this life. What the locker's resupply waits out (docs/LOADOUT.md L-D7,
	/// <see cref="Resupply.DamageLockoutTicks"/>). Never replicated: the server sets it
	/// in its damage; a client sets its own player's when the record shows health or
	/// the vest's points falling, a one-way trip late, for the HUD's resupply prompt
	/// and nothing else.
	/// </summary>
	public uint LastDamagedTick { get; set; }

	/// <summary>
	/// Server-side: when the locker's resupply may next give this player rounds, a
	/// grenade and armour points (<see cref="LockerSupply.Step"/>). For the life: a
	/// spawn starts it afresh, and leaving the reach does not.
	/// </summary>
	public SupplyPacing Supply;

	/// <summary>
	/// Server-side: a ground bot that plans, which perceives the strategist's fire
	/// (docs/TACTICS.md §5.7). Set by the bot director; false for a person, who is
	/// suppressed by rounds and nothing else, and for a legacy bot, which plans nothing.
	/// </summary>
	public bool PerceivesFire { get; set; }

	/// <summary>
	/// Server-side, for a player that <see cref="PerceivesFire"/>: the last tick a round of
	/// the strategist's side passed within <see cref="NearMiss.Meters"/> of it or hit it, or
	/// one's blast reached it; 0 for never this life. Never replicated.
	/// </summary>
	public uint LastFiredUponTick { get; set; }

	/// <summary>
	/// Client-side only: the last tick on which this client predicted a weapon
	/// event. The server's ammo count is a round trip old, so applying it to a
	/// weapon that has fired since would make the HUD count backwards.
	/// </summary>
	public uint LastPredictedWeaponTick { get; set; }

	/// <summary>
	/// Client-side only: the last tick this client predicted a throw on, for the reason
	/// <see cref="LastPredictedWeaponTick"/> exists — the snapshot's grenade count is a
	/// round trip old.
	/// </summary>
	public uint LastPredictedThrowTick { get; set; }

	public ref WeaponState Equipped => ref Weapons[Slot];

	public byte EquippedDefinitionId => Weapons[Slot].DefinitionId;

	/// <summary>
	/// The equipped weapon as the simulation steps it: the build's (<see cref="Primary"/>) in
	/// the large slot, the catalog's for the hammer and the pistol. The server and the owning
	/// client read the same kit, so they step the same gun.
	/// </summary>
	public WeaponStats EquippedStats => IsPrimaryUp ? Primary.Weapon : WeaponCatalog.StatsFor(EquippedDefinitionId);

	/// <summary>What raising the equipped weapon's sights does: the build's optic in the large slot (§6.3).</summary>
	public AimStats EquippedAim => IsPrimaryUp ? Primary.Aim : WeaponCatalog.AimFor(EquippedDefinitionId);

	/// <summary>
	/// How the equipped weapon kicks and the cones it fires through (docs/LOADOUT_V2.md §4.5,
	/// §6.1): the build's in the large slot; nothing for the pistol and the hammer, which fire
	/// as they always have.
	/// </summary>
	public RecoilStats EquippedRecoil => IsPrimaryUp ? Primary.Recoil : RecoilStats.None;

	/// <summary>
	/// The direction a shot the equipped weapon has just fired leaves in (§6.1): the aim, plus
	/// the kick accumulated before it (LR-D16), then the cone for how far the sights are up
	/// (LR-D17), seeded from the shot's index. Called with the state the step that fired just
	/// left, on the server and the owning client alike, over the same frames — so the two put
	/// the round on the same line (§6.2).
	/// </summary>
	public Vector3 ShotDirection(Vector3 aim, bool blind = false)
	{
		// Blind from cover (docs/THIRD_PERSON.md §5): the hip's cone or wider, whatever the
		// sights were doing.
		if (blind)
		{
			return WeaponSim.BlindFireDirection(Equipped, EquippedStats, EquippedRecoil, PeerId, aim);
		}

		AimStats sights = EquippedAim;
		return WeaponSim.FireDirection(Equipped, EquippedStats, EquippedRecoil, PeerId, aim,
			Ads.Progress(Aim, sights));
	}

	/// <summary>
	/// The kick the equipped weapon holds the view off its aim by on <paramref name="tick"/>
	/// [rad]: up, and sideways in <see cref="Sim.Aim.Direction"/>'s sense (LR-D16). What the
	/// local camera is drawn with — the line the next round leaves along, before its cone — and
	/// 0 for a weapon that does not kick.
	/// </summary>
	public void EquippedKick(uint tick, out float pitch, out float yaw)
	{
		RecoilStats recoil = EquippedRecoil;
		if (!recoil.Kicks || !IsAlive)
		{
			pitch = 0f;
			yaw = 0f;
			return;
		}

		Recoil.Offset(Equipped, recoil, tick, out pitch, out yaw);
	}

	/// <summary>
	/// The equipped round's speed at the muzzle [m/s]: a build's is its barrel's
	/// (docs/LOADOUT_V2.md §6.1), anything else's its round's.
	/// </summary>
	public float EquippedMuzzleVelocity => IsPrimaryUp
		? Primary.MuzzleVelocity
		: WeaponCatalog.RoundFor(EquippedDefinitionId).MuzzleVelocity;

	/// <summary>
	/// The build byte a shot of the equipped weapon goes on the wire with (§10.2): the
	/// build's barrel and, for buckshot, the pattern flag; nothing for the pistol or the hammer.
	/// </summary>
	public void EquippedShot(out byte barrel, out bool pattern)
	{
		if (IsPrimaryUp)
		{
			ProjectileSpawn.ForBuild(Loadout.Build, Primary.Pellets, out barrel, out pattern);
			return;
		}

		barrel = 0;
		pattern = false;
	}

	/// <summary>
	/// The large slot is in the hands, holding the build's receiver. Anything else put in it —
	/// an engine check handing over a weapon no kit carries — is the catalog's weapon.
	/// </summary>
	private bool IsPrimaryUp => Slot == SimConfig.LargeSlot && Loadout.Build.HasPrimary
		&& Weapons[SimConfig.LargeSlot].DefinitionId == Loadout.Large;

	/// <summary>
	/// A bit per slot that holds a weapon, for <see cref="WeaponSim.SelectSlot"/>: all
	/// three, or the hammer and the pistol with no primary. From the kit, which the
	/// server and the owning client both know.
	/// </summary>
	public int OccupiedSlots =>
		Weapons[SimConfig.LargeSlot].IsEmpty ? WeaponSim.AllSlots & ~(1 << SimConfig.LargeSlot) : WeaponSim.AllSlots;

	/// <summary>
	/// Arms every slot from a kit (docs/LOADOUT.md §5.1, docs/LOADOUT_V2.md §4.3): the
	/// build with a full magazine or tube and its rig's spares as the reserve, the pistol
	/// with a full magazine and the rig's pistol magazines (LR-D14), the rig's grenades,
	/// every armour piece full, and the primary up — or the pistol, when the kit has none.
	/// </summary>
	public void Equip(LoadoutSelection loadout)
	{
		Loadout = WeaponCatalog.Sanitize(loadout);
		Weapons[0] = WeaponState.Ready(Loadout.Melee, WeaponCatalog.StatsFor(Loadout.Melee));
		Weapons[SimConfig.SidearmSlot] = Sim.Loadout.ArmSidearm(Loadout.Sidearm, WeaponCatalog.StatsFor(Loadout.Sidearm),
			Loadout);

		ArmLarge();

		// Sights come down with the weapons they were on: a life starts at the hip.
		Aim = default;

		// A life starts with its rig's grenades, as it does with full magazines.
		Grenades = GrenadeState.Full(Sim.Loadout.GrenadesOf(Loadout));
		Armour = Sim.Loadout.ArmourOf(Loadout);
		Supply = default;
		PrimaryRoundsThisLife = 0;

		// Spawning with the large weapon up is what a player wants every time; the
		// alternative is a keypress at the start of every life. With none, the pistol.
		Slot = Loadout.HasPrimary ? SimConfig.LargeSlot : SimConfig.SidearmSlot;
	}

	/// <summary>
	/// Takes a kit at a weapon locker (docs/LOADOUT.md L-D10): only what changed is
	/// re-equipped. A different primary comes with a full magazine and full pouches;
	/// the same one keeps its magazine and spare rounds, losing what fewer pouches no
	/// longer hold; grenades are kept up to the kit's grenade pouches; a different
	/// vest is full, and the same one keeps the points it has left. A pouch added
	/// is empty until the locker's resupply fills it (<see cref="TakeResupply"/>), so
	/// asking under fire refills nothing — and asking for the vest already worn refills
	/// nothing either. The hammer, the pistol, and which slot is in the player's hands
	/// are left alone — a player who walked up with the pistol out is still holding
	/// it — unless the primary in them is given up, when the pistol comes up.
	///
	/// Server-side: the validator's to call (<c>CombatManager.TryApplyLockerKit</c>).
	/// A client learns the result from the player record, as it learns a respawn's.
	/// </summary>
	public void ApplyKit(LoadoutSelection kit)
	{
		PrimaryBuild was = Loadout.Build;
		Loadout = WeaponCatalog.Sanitize(kit);

		// LR-D22: the same receiver and magazine keep their rounds; a different one comes full.
		Weapons[SimConfig.LargeSlot] = Sim.Loadout.RefitPrimary(Weapons[SimConfig.LargeSlot], was, Loadout,
			Loadout.Large, WeaponCatalog.Parts);
		Weapons[SimConfig.SidearmSlot] = Sim.Loadout.RefitSidearm(Weapons[SimConfig.SidearmSlot], Loadout);
		Grenades.Count = Sim.Loadout.RefitGrenadesV2(Grenades.Count, Loadout);
		Armour = Sim.Loadout.RefitArmour(Armour, Loadout);

		if (was != Loadout.Build)
		{
			HandOverLarge();
		}
	}

	/// <summary>
	/// What the locker's resupply would top up, as this player carries it now
	/// (docs/LOADOUT_V2.md §5.3): the primary's spare rounds (none with no primary), the
	/// pistol's, the grenades and every armour piece's points.
	/// </summary>
	public KitState Carried => new(
		Weapons[SimConfig.LargeSlot].IsEmpty ? 0 : Weapons[SimConfig.LargeSlot].Reserve,
		Weapons[SimConfig.SidearmSlot].Reserve,
		Grenades.Count,
		Armour);

	/// <summary>
	/// One tick at a weapon locker (docs/LOADOUT.md L-D7, docs/LOADOUT_V2.md §5.3): steps the
	/// resupply over what this player carries, up to their kit, and writes back what it gave.
	/// Server-side — the resupply pass's to call, for a living player in a locker's reach —
	/// and the record carries the result to every client: the reserves under the owner's
	/// acknowledgement guard, as a reload's, the grenades under the throw's, the armour whole.
	/// </summary>
	public SupplyGiven TakeResupply(uint tick)
	{
		KitState kit = Carried;
		SupplyGiven given = LockerSupply.Step(ref kit, ref Supply, Loadout, Primary.Carry, tick, LastDamagedTick);

		if (given.Rounds > 0)
		{
			Weapons[SimConfig.LargeSlot].Reserve = (short)kit.Reserve;
		}

		if (given.PistolRounds > 0)
		{
			Weapons[SimConfig.SidearmSlot].Reserve = (short)kit.PistolReserve;
		}

		if (given.Grenades > 0)
		{
			Grenades.Count = (byte)kit.Grenades;
		}

		if (given.ArmourPoints > 0)
		{
			Armour = kit.Armour;
		}

		return given;
	}

	/// <summary>
	/// Fills the large slot from <see cref="Loadout"/>: its primary, full, or nothing.
	/// The sights come down with a weapon taken out of the hands, and a player left
	/// holding an empty slot is handed the pistol.
	/// </summary>
	private void ArmLarge()
	{
		Weapons[SimConfig.LargeSlot] = Loadout.Build.HasPrimary
			? WeaponState.Ready(Loadout.Large, Primary.Weapon, Sim.Loadout.PrimaryReserve(Loadout, WeaponCatalog.Parts))
			: WeaponState.Empty;
		HandOverLarge();
	}

	/// <summary>What changing the weapon in the large slot does to the hands holding it.</summary>
	private void HandOverLarge()
	{
		if (Slot == SimConfig.LargeSlot)
		{
			// The sights come down with the weapon they were on, as at a respawn.
			Aim = default;
			if (!Loadout.HasPrimary)
			{
				Slot = SimConfig.SidearmSlot;
			}
		}
	}

	/// <summary>Returns true when this damage was the killing blow.</summary>
	public bool ApplyDamage(float amount)
	{
		if (!IsAlive || amount <= 0f)
		{
			return false;
		}

		Health = Mathf.Max(0, Health - Mathf.RoundToInt(amount));
		return !IsAlive;
	}

	public void Kill()
	{
		Health = 0;
		Deaths++;
	}

	/// <summary>
	/// Takes this player off the field until they pick a side. Server-side, and the
	/// one thing the role menu does to the simulation.
	///
	/// The health goes to zero as well as the flag, because that is what the rest of
	/// the network already reads: a snapshot carries health and not intentions, so
	/// every other client hides the body through the path a death goes through. No
	/// ticket is charged — nobody killed them (docs/NETCODE.md §7).
	/// </summary>
	public void HoldForRoleChoice()
	{
		AwaitingRole = true;
		Health = 0;
	}

	/// <summary>Brings the player back with a full magazine and whatever they chose next.</summary>
	public void Respawn()
	{
		Health = SimConfig.MaxHealth;
		LastFiredUponTick = 0;
		LastDamagedTick = 0;
		Equip(PendingLoadout);
	}

	/// <summary>
	/// Client-side: takes the server's word, from its player record v3 (docs/LOADOUT_V2.md
	/// §10.1), for health, side, the kit — build, armour and rig — the ammunition, the
	/// primary's and the pistol's spare rounds, the fire mode and the grenades.
	/// <paramref name="ackTick"/> is the record's acknowledged input tick.
	/// </summary>
	public void ApplyAuthoritative(in PlayerSnapshot record, uint ackTick, bool isLocal)
	{
		Health = record.Health;
		byte flags = record.WeaponFlags;
		Team = WeaponFlags.TeamOf(flags);

		// The kit is the server's to say, and it is said in every snapshot, so a kit
		// taken at a locker — or a respawn with a different choice — reaches the owner's
		// prediction however many packets were lost on the way — and with it the gun it
		// steps and the speed it predicts its walk at (docs/LOADOUT.md §7.1). A changed build
		// is refitted as the server refits it (LR-D22) before the ammunition below lands in it.
		LoadoutSelection recorded = WeaponCatalog.RecordedKit(record);
		PrimaryBuild was = Loadout.Build;
		if (recorded.Build != was || Weapons[SimConfig.LargeSlot].DefinitionId != recorded.Large)
		{
			Loadout = recorded;
			Weapons[SimConfig.LargeSlot] = Sim.Loadout.RefitPrimary(Weapons[SimConfig.LargeSlot], was, Loadout,
				Loadout.Large, WeaponCatalog.Parts);
			HandOverLarge();
		}
		else if (recorded != Loadout)
		{
			Loadout = recorded;
		}

		// Whole, every snapshot, for everyone: only the server applies damage, so there
		// is no prediction for the armour's points to wait on, as health has none.
		Armour = record.Armour;

		int slot = WeaponFlags.Slot(flags);

		// The owner predicts its own throws, so the server's count waits until it
		// accounts for every one of them, as the magazine's does below.
		if (!isLocal || ackTick >= LastPredictedThrowTick)
		{
			Grenades.Count = record.Grenades;
		}

		if (!isLocal)
		{
			// A remote player's weapon is only ever the server's to say, and its
			// magazine is nobody else's business — the snapshot's ammo byte is for the
			// owner's HUD.
			Slot = slot;
			return;
		}

		// The owner predicts its own weapon, so the server's count is only applied
		// once it accounts for everything predicted locally. Otherwise every shot
		// would show the round it just spent coming back. The reserves are predicted
		// the same way, by the reloads the owner steps itself (docs/LOADOUT.md §7.1), and
		// so is the selector (LR-D26).
		if (ackTick >= LastPredictedWeaponTick)
		{
			Slot = slot;
			if (!Weapons[slot].IsEmpty)
			{
				Weapons[slot].Ammo = record.Ammo;
			}

			ref WeaponState primary = ref Weapons[SimConfig.LargeSlot];
			if (!primary.IsEmpty)
			{
				primary.Reserve = (short)record.Reserve;
				if (Primary.Weapon.SelectFire)
				{
					primary.Mode = WeaponFlags.ModeOf(flags);
				}
			}

			if (!Weapons[SimConfig.SidearmSlot].HasUnlimitedReserve)
			{
				Weapons[SimConfig.SidearmSlot].Reserve = record.PistolReserve;
			}
		}
	}

	/// <summary>
	/// The weapon byte and the kit's fields of this player's record v3 (docs/LOADOUT_V2.md
	/// §10.1): the slot, the reload, the side, the build and its fire mode, the spare rounds,
	/// the grenades, the armour and the rig, each clamped to its field.
	/// </summary>
	public void WriteRecord(ref PlayerSnapshot record)
	{
		WeaponState primary = Weapons[SimConfig.LargeSlot];
		FireMode mode = primary.IsEmpty ? FireMode.Semi : WeaponSim.ModeOf(primary, Primary.Weapon);
		record.Health = SnapshotHealth;
		record.Ammo = SnapshotAmmo;
		record.WeaponFlags = WeaponFlags.Pack(Slot, Weapons[Slot].IsReloading, Team, Loadout.Build.Platform, mode);
		record.Build = Loadout.Build;
		record.Reserve = (ushort)Mathf.Clamp(primary.IsEmpty ? 0 : primary.Reserve, 0, KitFlags.MaxReserve);
		record.PistolReserve = (byte)Mathf.Clamp(Weapons[SimConfig.SidearmSlot].Reserve, 0, KitFlags.MaxPistolReserve);
		record.Grenades = (byte)Mathf.Clamp(Grenades.Count, 0, KitFlags.MaxGrenades);
		record.Armour = Armour;
		record.Rig = Loadout.Rig;
	}

	public byte SnapshotAmmo => (byte)Mathf.Clamp(Weapons[Slot].Ammo, 0, byte.MaxValue);

	public byte SnapshotHealth => (byte)Mathf.Clamp(Health, 0, byte.MaxValue);
}
