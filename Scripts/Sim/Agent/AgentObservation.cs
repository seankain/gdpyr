using System;
using Godot;

namespace Gdpyr.Sim.Agent;

/// <summary>The round, as a seat is allowed to see it.</summary>
public struct AgentRoundView
{
	/// <summary><see cref="RoundPhase"/>.</summary>
	public byte Phase;

	public float SecondsRemaining;
	public float SecondsTotal;
	public int GroundTickets;
	public int StartingGroundTickets;

	/// <summary>The server tick this observation was taken on.</summary>
	public uint Tick;

	/// <summary>The seat's action repeat, so a policy can align its own clock (docs/AGENT_API.md §5.3).</summary>
	public int StepMul;
}

/// <summary>The character the seat is driving.</summary>
public struct AgentSelfView
{
	public Vector3 Position;
	public Vector3 Velocity;
	public float Yaw;
	public float Pitch;
	public bool Grounded;

	/// <summary><c>fps_controller.StateId</c> — an index into the movement FSM.</summary>
	public byte MovementState;

	public int Health;
	public bool Alive;

	/// <summary>
	/// The carry's scale times the kit's (docs/LOADOUT.md §5.5). Clamped to 1 in the
	/// vector as it always was, so a kit lighter than the default reads 1 there;
	/// <see cref="LoadScale"/> says by how much.
	/// </summary>
	public float MoveSpeedScale;

	/// <summary>Hand grenades left (docs/LOADOUT.md §9). An extra, and over three the vector's <c>kit.grenades</c>.</summary>
	public int Grenades;

	/// <summary>The vest's points left (docs/LOADOUT.md §4.3), 0 with none. An extra; over <see cref="ArmourMax"/> the vector's <c>kit.armour</c>.</summary>
	public int Armour;

	/// <summary>What the vest has when full: its tier's points, 0 with none. An extra.</summary>
	public int ArmourMax;

	/// <summary>The vest, <see cref="BodyArmourTier"/>: 0 none to 3 heavy. An extra, and over three the vector's <c>kit.armour_tier</c>.</summary>
	public int ArmourTier;

	/// <summary>What the kit weighs [kg] (docs/LOADOUT.md §4.1). An extra.</summary>
	public float LoadKg;

	/// <summary>
	/// The share of its speeds the kit leaves the seat (L-D4): 1 for the default kit,
	/// 0.70 to 1.12 for any. The kit's factor alone, where <see cref="MoveSpeedScale"/> is
	/// the product with the carry's. An extra, and over 1.12 the vector's <c>kit.load_scale</c>.
	/// </summary>
	public float LoadScale;

	/// <summary>
	/// The primary's spare rounds, whatever is in the hands: 0 with no primary. Over
	/// <see cref="PrimaryReserveMax"/> the vector's <c>kit.reserve</c>.
	/// </summary>
	public int PrimaryReserve;

	/// <summary>What the kit's pouches hold for the primary when full: 0 with no primary or no pouches.</summary>
	public int PrimaryReserveMax;

	/// <summary>
	/// The pistol's spare rounds (docs/LOADOUT_V2.md LR-D14), whatever is in the hands; -1 for
	/// a pistol that reloads forever. Over <see cref="PistolReserveMax"/> the vector's
	/// <c>kit.pistol_reserve</c>.
	/// </summary>
	public int PistolReserve;

	/// <summary>What the rig's pistol magazines hold when full: 12 each, 0 with none.</summary>
	public int PistolReserveMax;

	/// <summary>
	/// Every piece worn, its tier and the points it has left (docs/LOADOUT_V2.md §4.2): the
	/// vector's six <c>kit.armour.*</c> fractions and the extras' <c>self.armour.*</c>.
	/// <see cref="Armour"/>, <see cref="ArmourMax"/> and <see cref="ArmourTier"/> are its vest's.
	/// </summary>
	public ArmourSet Pieces;

	/// <summary>
	/// The kit worn (docs/LOADOUT_V2.md §9): its build, armour tiers and rig, which a JSON
	/// observation names as <c>self.build</c> and <c>self.rig</c>. Not in the vector.
	/// </summary>
	public LoadoutSelection Kit;

	/// <summary>
	/// The stamina meter (docs/ARMOUR_LAYERS.md §3): over <see cref="Stamina.Full"/> the vector's
	/// <c>kit.stamina</c>; raw, the extras' <c>self.stamina</c>. A sprint starts at a fifth of it
	/// and ends when it is empty.
	/// </summary>
	public StaminaState Stamina;

	/// <summary>What a tick of sprint drains from <see cref="Stamina"/> for this kit: the extras' <c>self.stamina_drain</c>.</summary>
	public int StaminaDrain;
}

/// <summary>What the seat is holding.</summary>
public struct AgentWeaponView
{
	public int Slot;
	public int Ammo;
	public int MagazineSize;

	/// <summary>True for the weapons whose magazine is not counted (melee, a mounted gun's belt).</summary>
	public bool UnlimitedAmmo;

	/// <summary>0 when not reloading, otherwise how far through the reload it is.</summary>
	public float ReloadProgress;

	public bool CanFire;
	public bool Ads;
	public bool CarryingGun;
	public bool MountedOnGun;

	/// <summary>
	/// Spare rounds for the weapon in the hands, or -1 for one that reloads forever. An extra:
	/// the vector's <c>kit.reserve</c> is the primary's, <see cref="AgentSelfView.PrimaryReserve"/>.
	/// </summary>
	public int Reserve;

	/// <summary>What the kit's pouches hold for it when full, or -1 for unlimited. An extra.</summary>
	public int ReserveMax;

	/// <summary>
	/// The kick the next round of the weapon in the hands would leave with, up [rad]: the
	/// climb the camera draws (docs/LOADOUT_V2.md LR-D16), 0 for a weapon that does not kick.
	/// Over <see cref="AgentObservation.KickScaleRadians"/> the vector's <c>kit.kick</c>; in
	/// degrees the extras' <c>weapon.kick</c>.
	/// </summary>
	public float KickRadians;

	/// <summary>What one round of the weapon in the hands kicks [rad]: the build's (§4.5), 0 for none. An extra, in degrees.</summary>
	public float KickPerShotRadians;
}

/// <summary>
/// One thing the seat's own eyes have acquired. Bearings are relative to where
/// the character is looking, which is the frame a policy acts in.
/// </summary>
public struct AgentContactView
{
	public bool IsPlayer;
	public bool Hostile;

	/// <summary>Radians, relative to the seat's yaw, positive to the left.</summary>
	public float Bearing;

	/// <summary>Radians above the horizon.</summary>
	public float Elevation;

	public float DistanceMeters;

	/// <summary>Metres per second along the line of sight, positive closing.</summary>
	public float ClosingSpeed;

	/// <summary>Metres per second across the line of sight.</summary>
	public float LateralSpeed;

	public float HealthFraction;
	public int TicksSinceSeen;
}

/// <summary>What the seat is walking towards, and how the map is going.</summary>
public struct AgentObjectiveView
{
	public bool Known;

	/// <summary>Radians to the nearest enemy barracks, relative to the seat's yaw.</summary>
	public float Bearing;

	public float DistanceMeters;
	public int GroundNodes;
	public int StrategistNodes;
	public int ContestedNodes;
}

/// <summary>One named run of floats in the observation vector.</summary>
public readonly struct AgentField
{
	public readonly string Name;
	public readonly int Offset;
	public readonly int Count;
	public readonly float Min;
	public readonly float Max;

	public AgentField(string name, int offset, int count, float min, float max)
	{
		Name = name;
		Offset = offset;
		Count = count;
		Min = min;
		Max = max;
	}
}

/// <summary>
/// The ground-force observation: what an egocentric policy is handed every
/// decision (docs/AGENT_API.md §6.1).
///
/// The layout is a table rather than a run of magic offsets, and the encoder
/// writes through a cursor that the table indexes — so the schema <c>welcome</c>
/// publishes and the bytes the encoder produces cannot drift apart, which is the
/// one failure mode a self-describing binary format has to rule out
/// (`Tests/AgentObservationTests.cs`).
///
/// Everything here is engine-free. The filtering — what this seat's eyes have
/// actually acquired — happens before the view structs are filled, in the game's
/// own acquisition rather than in a second implementation of it.
/// </summary>
public static class AgentObservation
{
	/// <summary>Contacts carried, nearest first, zero-padded (docs/AGENT_API.md §6.1).</summary>
	public const int MaxContacts = 8;

	/// <summary>Floats per contact record.</summary>
	public const int ContactFloats = 11;

	/// <summary>Rays in the horizontal fan.</summary>
	public const int Rays = 16;

	/// <summary>Half-width of the ray fan [rad]: ±60° about the look direction.</summary>
	public const float RayFanHalfAngleRadians = 1.0471976f;

	/// <summary>How far a ray is cast before it reports clear [m].</summary>
	public const float RayRangeMeters = 40f;

	/// <summary>
	/// Movement states in the FSM, and the width of the one-hot that carries them.
	///
	/// The design sketched six; the shipped FSM has seven (idle, walking,
	/// sprinting, crouching, sliding, jumping, falling), so the self block is 20
	/// floats and the vector is 145 rather than 144. Recorded rather than rounded,
	/// because a client decodes by the published schema and not by the document.
	/// </summary>
	public const int MovementStates = 7;

	// ---- normalization bounds, published with the schema -------------------

	/// <summary>Half-extent the map's coordinates are divided by.</summary>
	public const float PositionScaleMeters = 256f;

	public const float VelocityScaleMetersPerSecond = 16f;

	/// <summary>Contact and objective distances are divided by this and clamped.</summary>
	public const float DistanceScaleMeters = 128f;

	public const float ClosingSpeedScaleMetersPerSecond = 24f;

	/// <summary>
	/// Where <c>self.load_kg</c> is clamped [kg]: past the heaviest kit §4.1's weights
	/// make, 26.1 kg, with room for the <c>.tres</c> files to be tuned.
	/// </summary>
	public const float MaxLoadKg = 40f;

	/// <summary>
	/// What <c>kit.kick</c> is divided by [rad]: 5° (docs/LOADOUT_V2.md §9). Seventeen rounds of
	/// the default build held without pulling down; the vector holds anything past it at 1.
	/// </summary>
	public static readonly float KickScaleRadians = 5f * MathF.PI / 180f;

	/// <summary>Where <c>weapon.kick</c> and <c>weapon.kick_per_shot</c> are clamped [°].</summary>
	public const float MaxKickDegrees = 90f;

	/// <summary>
	/// The armour pieces, in the order the vector's <c>kit.armour.*</c> and the extras'
	/// <c>self.armour.*</c> carry them, by the region each covers (§4.2).
	/// </summary>
	public static readonly HitRegion[] ArmourOrder =
		{ HitRegion.Head, HitRegion.Torso, HitRegion.Neck, HitRegion.Arms, HitRegion.Groin, HitRegion.Legs };

	/// <summary>Each piece's name in a field, by <see cref="ArmourOrder"/>.</summary>
	public static readonly string[] ArmourNames = { "helmet", "vest", "neck", "arms", "groin", "legs" };

	private static readonly AgentField[] Table = Build();

	/// <summary>Floats in one ground observation.</summary>
	public static int Floats { get; } = Total(Table);

	/// <summary>Bytes in one ground observation, packed float32.</summary>
	public static int Bytes => Floats * sizeof(float);

	/// <summary>The layout, in order. This is what <c>welcome</c> publishes.</summary>
	public static ReadOnlySpan<AgentField> Fields => Table;

	private static readonly AgentField[] ExtraTable = BuildExtras();

	private static AgentField[] BuildExtras()
	{
		var fields = new System.Collections.Generic.List<AgentField>
		{
			new("self.grenades", 0, 1, 0f, Rig.MaxGrenades),
			new("weapon.reserve", 1, 1, -1f, KitFlags.MaxReserve),
			new("weapon.reserve_max", 2, 1, -1f, KitFlags.MaxReserve),
			new("self.armour", 3, 1, 0f, KitFlags.MaxArmourPoints),
			new("self.armour_max", 4, 1, 0f, KitFlags.MaxArmourPoints),
			new("self.armour_tier", 5, 1, 0f, (float)BodyArmourTier.Heavy),
			new("self.load_kg", 6, 1, 0f, MaxLoadKg),
			new("self.load_scale", 7, 1, Loadout.MinSpeedScale, Loadout.MaxSpeedScale),

			// gdpyr-agent-obs-5 (docs/LOADOUT_V2.md §9): appended, so every extra before them
			// keeps its offset. The pistol's rounds, every piece of armour, the kick.
			new("self.pistol_reserve", 8, 1, -1f, KitFlags.MaxPistolReserve),
			new("self.pistol_reserve_max", 9, 1, 0f, KitFlags.MaxPistolReserve),
			new("weapon.kick", 10, 1, 0f, MaxKickDegrees),
			new("weapon.kick_per_shot", 11, 1, 0f, MaxKickDegrees),
		};

		for (int i = 0; i < ArmourNames.Length; i++)
		{
			int at = fields.Count;
			fields.Add(new AgentField($"self.armour.{ArmourNames[i]}.tier", at, 1, 0f, (float)BodyArmourTier.Heavy));
			fields.Add(new AgentField($"self.armour.{ArmourNames[i]}.points", at + 1, 1, 0f, KitFlags.MaxArmourPoints));
			fields.Add(new AgentField($"self.armour.{ArmourNames[i]}.max", at + 2, 1, 0f, KitFlags.MaxArmourPoints));
		}

		// gdpyr-agent-obs-6 (docs/ARMOUR_LAYERS.md §8): appended, so every extra before them keeps
		// its offset. The armour layer, the stamina meter and what a tick of sprint drains from it.
		int after = fields.Count;
		fields.Add(new AgentField("self.armour_layer", after, 1, (float)BodyArmourTier.Light, (float)BodyArmourTier.Heavy));
		fields.Add(new AgentField("self.stamina", after + 1, 1, 0f, Sim.Stamina.Full));
		fields.Add(new AgentField("self.stamina_drain", after + 2, 1, 1f, MaxStaminaDrain));
		return fields.ToArray();
	}

	/// <summary>
	/// The most a tick of sprint can drain: the heavy layer's factor at the equipment's ceiling
	/// (docs/ARMOUR_LAYERS.md §3.2), where the extras' <c>self.stamina_drain</c> is clamped. A
	/// property rather than a field: the extras' table, built before any field below it, reads it.
	/// </summary>
	public static int MaxStaminaDrain => Sim.Stamina.DrainPerTick(BodyArmourTier.Heavy, float.MaxValue, 0f);

	/// <summary>
	/// Fields beyond the vector, in raw units rather than normalized (docs/LOADOUT.md
	/// §9, L-D15). Every JSON observation carries them by name; a binary one only when
	/// its session asked at <c>hello</c> (<c>"extras": true</c>), after the vector and
	/// any planes, with bit 3 of the frame's flags set. Since <c>gdpyr-agent-obs-4</c>
	/// the vector's kit block carries the kit they describe, normalized; these stay,
	/// raw, for the harness and for a client that wants the numbers. Offsets are into
	/// the extras, not the vector.
	/// </summary>
	public static ReadOnlySpan<AgentField> ExtraFields => ExtraTable;

	/// <summary>Floats in the extras.</summary>
	public static int ExtraFloats { get; } = Total(ExtraTable);

	/// <summary>The bit of a binary observation's flags that says the extras follow.</summary>
	public const ushort ExtrasFlag = 8;

	/// <summary>Writes the extras. Returns the floats written, or 0 when <paramref name="into"/> is too small.</summary>
	public static int EncodeExtras(in AgentSelfView self, in AgentWeaponView weapon, Span<float> into)
	{
		if (into.Length < ExtraFloats)
		{
			return 0;
		}

		into[0] = Math.Clamp(self.Grenades, 0, Rig.MaxGrenades);
		into[1] = Math.Clamp(weapon.Reserve, -1, KitFlags.MaxReserve);
		into[2] = Math.Clamp(weapon.ReserveMax, -1, KitFlags.MaxReserve);
		into[3] = Math.Clamp(self.Armour, 0, KitFlags.MaxArmourPoints);
		into[4] = Math.Clamp(self.ArmourMax, 0, KitFlags.MaxArmourPoints);
		into[5] = Math.Clamp(self.ArmourTier, 0, (int)BodyArmourTier.Heavy);
		into[6] = Math.Clamp(self.LoadKg, 0f, MaxLoadKg);
		into[7] = Math.Clamp(self.LoadScale, Loadout.MinSpeedScale, Loadout.MaxSpeedScale);
		into[8] = Math.Clamp(self.PistolReserve, -1, KitFlags.MaxPistolReserve);
		into[9] = Math.Clamp(self.PistolReserveMax, 0, KitFlags.MaxPistolReserve);
		into[10] = Math.Clamp(weapon.KickRadians * 180f / MathF.PI, 0f, MaxKickDegrees);
		into[11] = Math.Clamp(weapon.KickPerShotRadians * 180f / MathF.PI, 0f, MaxKickDegrees);

		int at = 12;
		for (int i = 0; i < ArmourOrder.Length; i++)
		{
			BodyArmourState piece = self.Pieces[ArmourOrder[i]];
			into[at++] = Math.Clamp((int)piece.Tier, 0, (int)BodyArmourTier.Heavy);
			into[at++] = Math.Clamp(piece.Points, 0, KitFlags.MaxArmourPoints);
			into[at++] = Math.Clamp(BodyArmour.MaxPoints(ArmourOrder[i], piece.Tier), 0, KitFlags.MaxArmourPoints);
		}

		into[at++] = (int)ArmourLayers.LayerOf(self.Kit);
		into[at++] = Math.Clamp(self.Stamina.Amount, 0, Sim.Stamina.Full);
		into[at++] = Math.Clamp(self.StaminaDrain, 1, MaxStaminaDrain);
		return ExtraFloats;
	}

	/// <summary>
	/// A piece's points as a share of its tier's full points (§4.2): 0 for no piece, so a
	/// spent piece and none read alike — the extras' <c>self.armour.*.tier</c> tells them apart.
	/// </summary>
	public static float ArmourFraction(in BodyArmourState piece, HitRegion region)
	{
		int max = BodyArmour.MaxPoints(region, piece.Tier);
		return max > 0 ? Math.Clamp(piece.Points / (float)max, 0f, 1f) : 0f;
	}

	/// <summary>Where a named run starts, or -1. For tests and for readable assertions.</summary>
	public static int OffsetOf(string name)
	{
		for (int i = 0; i < Table.Length; i++)
		{
			if (Table[i].Name == name)
			{
				return Table[i].Offset;
			}
		}

		return -1;
	}

	private static AgentField[] Build()
	{
		int at = 0;
		AgentField Next(string name, int count, float min, float max)
		{
			var field = new AgentField(name, at, count, min, max);
			at += count;
			return field;
		}

		return new[]
		{
			// Round
			Next("round.phase", 1, 0f, 3f),
			Next("round.seconds_remaining", 1, 0f, 1f),
			Next("round.ticket_fraction", 1, 0f, 1f),
			Next("round.step_phase", 1, 0f, 1f),

			// Self
			Next("self.position", 3, -1f, 1f),
			Next("self.velocity", 3, -1f, 1f),
			Next("self.yaw_sin_cos", 2, -1f, 1f),
			Next("self.pitch", 1, -1f, 1f),
			Next("self.grounded", 1, 0f, 1f),
			Next("self.movement_state", MovementStates, 0f, 1f),
			Next("self.health", 1, 0f, 1f),
			Next("self.alive", 1, 0f, 1f),
			Next("self.move_speed_scale", 1, 0f, 1f),

			// Weapon
			Next("weapon.slot", 3, 0f, 1f),
			Next("weapon.magazine", 1, 0f, 1f),
			Next("weapon.unlimited", 1, 0f, 1f),
			Next("weapon.reload_progress", 1, 0f, 1f),
			Next("weapon.can_fire", 1, 0f, 1f),
			Next("weapon.ads", 1, 0f, 1f),
			Next("weapon.carrying_gun", 1, 0f, 1f),
			Next("weapon.mounted", 1, 0f, 1f),
			Next("weapon.shots_since_reload", 1, 0f, 1f),

			// Contacts
			Next("contacts", MaxContacts * ContactFloats, -1f, 1f),

			// Rays
			Next("rays", Rays, 0f, 1f),

			// Objective
			Next("objective.bearing_sin_cos", 2, -1f, 1f),
			Next("objective.distance", 1, 0f, 1f),
			Next("objective.ground_nodes", 1, 0f, 1f),
			Next("objective.strategist_nodes", 1, 0f, 1f),
			Next("objective.contested_nodes", 1, 0f, 1f),

			// Kit (docs/LOADOUT_V2.md §9, gdpyr-agent-obs-5): eleven floats in place of obs-4's
			// five, at the end, so every float before it keeps the offset obs-3 gave it.
			Next("kit.reserve", 1, 0f, 1f),
			Next("kit.pistol_reserve", 1, 0f, 1f),
			Next("kit.grenades", 1, 0f, 1f),
			Next("kit.armour.helmet", 1, 0f, 1f),
			Next("kit.armour.vest", 1, 0f, 1f),
			Next("kit.armour.neck", 1, 0f, 1f),
			Next("kit.armour.arms", 1, 0f, 1f),
			Next("kit.armour.groin", 1, 0f, 1f),
			Next("kit.armour.legs", 1, 0f, 1f),
			Next("kit.load_scale", 1, Loadout.MinSpeedScale / Loadout.MaxSpeedScale, 1f),
			Next("kit.kick", 1, 0f, 1f),

			// Stamina (docs/ARMOUR_LAYERS.md §8, gdpyr-agent-obs-6): one float after the kit
			// block, so every float before it keeps the offset obs-5 gave it.
			Next("kit.stamina", 1, 0f, 1f),
		};
	}

	private static int Total(AgentField[] table)
	{
		int total = 0;
		for (int i = 0; i < table.Length; i++)
		{
			total += table[i].Count;
		}

		return total;
	}

	/// <summary>
	/// Writes one ground observation. Returns the floats written, or 0 when
	/// <paramref name="into"/> is too small.
	///
	/// <paramref name="contacts"/> is expected nearest-first and is truncated at
	/// <see cref="MaxContacts"/>; <paramref name="rays"/> carries normalized hit
	/// distances and is zero-filled when the caller has none. Both are padded with
	/// zeros so the tensor shape never changes mid-episode.
	/// </summary>
	public static int Encode(in AgentRoundView round, in AgentSelfView self, in AgentWeaponView weapon,
		ReadOnlySpan<AgentContactView> contacts, ReadOnlySpan<float> rays, in AgentObjectiveView objective,
		Span<float> into)
	{
		if (into.Length < Floats)
		{
			return 0;
		}

		into[..Floats].Clear();
		int at = 0;

		// ---- round ----------------------------------------------------------
		into[at++] = round.Phase;
		into[at++] = round.SecondsTotal > 0f
			? Math.Clamp(round.SecondsRemaining / round.SecondsTotal, 0f, 1f)
			: 0f;
		into[at++] = round.StartingGroundTickets > 0
			? Math.Clamp(round.GroundTickets / (float)round.StartingGroundTickets, 0f, 1f)
			: 0f;
		into[at++] = round.StepMul > 1 ? (round.Tick % (uint)round.StepMul) / (float)round.StepMul : 0f;

		// ---- self -----------------------------------------------------------
		into[at++] = Normalize(self.Position.X, PositionScaleMeters);
		into[at++] = Normalize(self.Position.Y, PositionScaleMeters);
		into[at++] = Normalize(self.Position.Z, PositionScaleMeters);
		into[at++] = Normalize(self.Velocity.X, VelocityScaleMetersPerSecond);
		into[at++] = Normalize(self.Velocity.Y, VelocityScaleMetersPerSecond);
		into[at++] = Normalize(self.Velocity.Z, VelocityScaleMetersPerSecond);
		into[at++] = MathF.Sin(self.Yaw);
		into[at++] = MathF.Cos(self.Yaw);
		into[at++] = Math.Clamp(self.Pitch / Quantize.HalfPi, -1f, 1f);
		into[at++] = self.Grounded ? 1f : 0f;

		if (self.MovementState < MovementStates)
		{
			into[at + self.MovementState] = 1f;
		}
		at += MovementStates;

		into[at++] = Math.Clamp(self.Health / (float)SimConfig.MaxHealth, 0f, 1f);
		into[at++] = self.Alive ? 1f : 0f;
		into[at++] = Math.Clamp(self.MoveSpeedScale, 0f, 1f);

		// ---- weapon ---------------------------------------------------------
		if (weapon.Slot is >= 0 and < SimConfig.WeaponSlots)
		{
			into[at + weapon.Slot] = 1f;
		}
		at += SimConfig.WeaponSlots;

		float magazine = weapon.MagazineSize > 0
			? Math.Clamp(weapon.Ammo / (float)weapon.MagazineSize, 0f, 1f)
			: 1f;
		into[at++] = magazine;
		into[at++] = weapon.UnlimitedAmmo ? 1f : 0f;
		into[at++] = Math.Clamp(weapon.ReloadProgress, 0f, 1f);
		into[at++] = weapon.CanFire ? 1f : 0f;
		into[at++] = weapon.Ads ? 1f : 0f;
		into[at++] = weapon.CarryingGun ? 1f : 0f;
		into[at++] = weapon.MountedOnGun ? 1f : 0f;
		into[at++] = 1f - magazine;

		// ---- contacts -------------------------------------------------------
		int carried = Math.Min(contacts.Length, MaxContacts);
		for (int i = 0; i < carried; i++)
		{
			ref readonly AgentContactView contact = ref contacts[i];
			int slot = at + (i * ContactFloats);
			into[slot + 0] = contact.IsPlayer ? 1f : 0f;
			into[slot + 1] = contact.IsPlayer ? 0f : 1f;
			into[slot + 2] = contact.Hostile ? 1f : 0f;
			into[slot + 3] = MathF.Sin(contact.Bearing);
			into[slot + 4] = MathF.Cos(contact.Bearing);
			into[slot + 5] = Math.Clamp(contact.Elevation / Quantize.HalfPi, -1f, 1f);
			into[slot + 6] = Normalize(contact.DistanceMeters, DistanceScaleMeters);
			into[slot + 7] = Normalize(contact.ClosingSpeed, ClosingSpeedScaleMetersPerSecond);
			into[slot + 8] = Normalize(contact.LateralSpeed, ClosingSpeedScaleMetersPerSecond);
			into[slot + 9] = Math.Clamp(contact.HealthFraction, 0f, 1f);
			into[slot + 10] = Math.Clamp(contact.TicksSinceSeen / (float)SimConfig.TickRate, 0f, 1f);
		}
		at += MaxContacts * ContactFloats;

		// ---- rays -----------------------------------------------------------
		int cast = Math.Min(rays.Length, Rays);
		for (int i = 0; i < cast; i++)
		{
			into[at + i] = Math.Clamp(rays[i], 0f, 1f);
		}
		at += Rays;

		// ---- objective ------------------------------------------------------
		into[at++] = objective.Known ? MathF.Sin(objective.Bearing) : 0f;
		into[at++] = objective.Known ? MathF.Cos(objective.Bearing) : 0f;
		into[at++] = objective.Known ? Normalize(objective.DistanceMeters, DistanceScaleMeters) : 0f;
		into[at++] = Math.Clamp(objective.GroundNodes / (float)SimConfig.MaxResourceNodes, 0f, 1f);
		into[at++] = Math.Clamp(objective.StrategistNodes / (float)SimConfig.MaxResourceNodes, 0f, 1f);
		into[at++] = Math.Clamp(objective.ContestedNodes / (float)SimConfig.MaxResourceNodes, 0f, 1f);

		// ---- kit ------------------------------------------------------------
		// The primary's reserve and the pistol's, not the hand's: each says whether that
		// weapon is worth going back to whatever is up.
		into[at++] = self.PrimaryReserveMax > 0
			? Math.Clamp(self.PrimaryReserve / (float)self.PrimaryReserveMax, 0f, 1f)
			: 0f;
		into[at++] = self.PistolReserveMax > 0
			? Math.Clamp(self.PistolReserve / (float)self.PistolReserveMax, 0f, 1f)
			: 0f;
		into[at++] = Math.Clamp(self.Grenades / (float)Rig.MaxGrenades, 0f, 1f);
		for (int i = 0; i < ArmourOrder.Length; i++)
		{
			into[at++] = ArmourFraction(self.Pieces[ArmourOrder[i]], ArmourOrder[i]);
		}

		into[at++] = Math.Clamp(self.LoadScale, Loadout.MinSpeedScale, Loadout.MaxSpeedScale)
			/ Loadout.MaxSpeedScale;
		into[at++] = Math.Clamp(weapon.KickRadians / KickScaleRadians, 0f, 1f);
		into[at++] = self.Stamina.Fraction;

		return at;
	}

	private static float Normalize(float value, float scale) => Math.Clamp(value / scale, -1f, 1f);
}
