using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// One player's authoritative state at a server tick (docs/NETCODE.md §7), record v4
/// (docs/LOADOUT_V2.md §10.1, docs/ARMOUR_LAYERS.md §7).
///
/// <see cref="LastInputTick"/> is the acknowledgement the whole prediction scheme
/// turns on: it tells the owning client which of its inputs this state already
/// contains, and therefore which ones to replay.
/// </summary>
public struct PlayerSnapshot
{
	/// <summary>
	/// Bytes on the wire: 4 + 6 + 6 + 2 + 2 + 4 + 1 + 1 + 1 + 1 + 1 for the body and the
	/// weapon byte; since record v3 (LR-D20) 13 for the kit (<see cref="KitFlags"/>): the
	/// build 2, the spare rounds and grenades 3, the armour tiers 1 and points 4, the rig 3;
	/// and since record v4 3 for the stamina meter: what is left 2 and its rest 1.
	/// </summary>
	public const int SizeBytes = 45;

	public int PeerId;
	public Vector3 Position;
	public Vector3 Velocity;
	public float Yaw;
	public float Pitch;

	/// <summary>The last input from this peer the server has consumed.</summary>
	public uint LastInputTick;

	public byte StateId;

	/// <summary>
	/// How many of this peer's inputs the server still has buffered. The client
	/// steers its input clock by this (docs/NETCODE.md §2); other peers ignore it.
	/// </summary>
	public byte InputBufferDepth;

	/// <summary>
	/// Hit points, 0 for dead. Carried in the snapshot rather than as its own
	/// reliable message because it is small, because it is the one fact a client
	/// must never be wrong about for long, and because a snapshot that is always
	/// right is self-healing where a missed event is not.
	/// </summary>
	public byte Health;

	/// <summary>Rounds in the equipped weapon's magazine, for the owner's HUD.</summary>
	public byte Ammo;

	/// <summary>
	/// Equipped slot, reload state, team and the primary's fire mode, packed (see
	/// <see cref="Sim.WeaponFlags"/>). Its platform bits are <see cref="Build"/>'s: the codec
	/// writes those from the build, and a decoded record's build is read from them.
	/// </summary>
	public byte WeaponFlags;

	/// <summary>The primary as a build (LR-D2); none for no primary. Its start mode is the life's, its current mode <see cref="WeaponFlags"/>'.</summary>
	public PrimaryBuild Build;

	/// <summary>The primary's spare rounds, for the owner's HUD and prediction; up to <see cref="KitFlags.MaxReserve"/>.</summary>
	public ushort Reserve;

	/// <summary>The pistol's spare rounds (LR-D14); up to <see cref="KitFlags.MaxPistolReserve"/>.</summary>
	public byte PistolReserve;

	/// <summary>Hand grenades left; up to <see cref="KitFlags.MaxGrenades"/>.</summary>
	public byte Grenades;

	/// <summary>
	/// Each armour piece worn and its points (LR-D7): the vest's and the helmet's whole, each
	/// module's to a seventh of full (<see cref="KitFlags.ModuleLevel"/>).
	/// </summary>
	public ArmourSet Armour;

	/// <summary>The chest rig's ten slots (LR-D11), as taken; what of it is spent the counts above say.</summary>
	public Rig Rig;

	/// <summary>
	/// The stamina meter and its rest (docs/ARMOUR_LAYERS.md §3), whole: part of the character's
	/// simulated state, which the owning client predicts and is corrected to, and what its HUD
	/// draws. Everyone else's is carried too, as the rest of the record is.
	/// </summary>
	public StaminaState Stamina;

	public readonly bool IsAlive => Health > 0;

	public readonly int EquippedSlot => Sim.WeaponFlags.Slot(WeaponFlags);

	public readonly bool IsReloading => Sim.WeaponFlags.IsReloading(WeaponFlags);

	public readonly CharacterState ToCharacterState() => new()
	{
		Tick = LastInputTick,
		Position = Position,
		Velocity = Velocity,
		Yaw = Yaw,
		Pitch = Pitch,
		StateId = StateId,
		Stamina = Stamina,
	};
}
