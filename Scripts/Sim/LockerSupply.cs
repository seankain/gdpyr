using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// What the locker's resupply tops up on a player (docs/LOADOUT_V2.md §5.3): the primary's
/// spare rounds, the pistol's, the grenades and every armour piece's points. Copied out of the
/// player's weapons, grenades and armour for <see cref="LockerSupply.Step"/> and back.
/// </summary>
public struct KitState
{
	/// <summary>The primary's spare rounds; -1 for a weapon that reloads forever, which nothing tops up.</summary>
	public int Reserve;

	/// <summary>The pistol's spare rounds (LR-D14); -1 for one that reloads forever.</summary>
	public int PistolReserve;

	public int Grenades;

	/// <summary>The armour worn, a piece over each region, with the points each has left.</summary>
	public ArmourSet Armour;

	public KitState(int reserve, int pistolReserve, int grenades, in ArmourSet armour)
	{
		Reserve = reserve;
		PistolReserve = pistolReserve;
		Grenades = grenades;
		Armour = armour;
	}

	/// <summary>Every armour piece's points together.</summary>
	public readonly int ArmourPoints => Armour.Points;
}

/// <summary>
/// When the resupply may next give each thing (docs/LOADOUT_V2.md §5.3): the earliest tick
/// for the next primary magazine (or shell carrier, or drum), pistol magazine, grenade and
/// handful of armour points. Kept on the player for the life, so stepping out of the reach
/// and back in does not buy an item sooner than the pace allows; the default is "at once".
/// </summary>
public struct SupplyPacing
{
	public uint NextRoundsTick;
	public uint NextPistolTick;
	public uint NextGrenadeTick;
	public uint NextArmourTick;
}

/// <summary>What one <see cref="LockerSupply.Step"/> gave: primary rounds, pistol rounds, grenades and armour points.</summary>
public readonly struct SupplyGiven
{
	public readonly int Rounds;
	public readonly int PistolRounds;
	public readonly int Grenades;
	public readonly int ArmourPoints;

	public SupplyGiven(int rounds, int pistolRounds, int grenades, int armourPoints)
	{
		Rounds = rounds;
		PistolRounds = pistolRounds;
		Grenades = grenades;
		ArmourPoints = armourPoints;
	}

	public bool Any => Rounds > 0 || PistolRounds > 0 || Grenades > 0 || ArmourPoints > 0;
}

/// <summary>
/// Where a weapon locker reaches, and what it gives there (docs/LOADOUT.md §4.4,
/// L-D7, L-D8): a metre, flat, from the cabinet's footprint rather than from its
/// origin, and inside it a player's kit topped up at a pace, and not under fire.
///
/// The cabinet has no collider and a player can stand in it, and from the origin a
/// metre would reach 0.75 m past its front face but only 0.4 m past either end. The
/// footprint is the 1.2 × 0.5 m rectangle under it, turned with its node; the front —
/// the face with the racks — is the node's +Z.
///
/// Engine-free because the server's kit validator, the use key's resolution on both
/// ends of the prediction, a ground bot's walk to the locker and the resupply all
/// measure the same distance, and what the resupply gives is a question for
/// <c>dotnet test</c>.
/// </summary>
public static class LockerSupply
{
	/// <summary>The cabinet along the node's X: its width.</summary>
	public const float CabinetWidthMeters = 1.2f;

	/// <summary>The cabinet along the node's Z: its depth, racks to back.</summary>
	public const float CabinetDepthMeters = 0.5f;

	/// <summary>
	/// How far in front of the racks a bot sent to the locker stands: half its reach,
	/// so a bot that stops a little short is still at it.
	/// </summary>
	public const float StandOffMeters = SimConfig.LockerReachMeters * 0.5f;

	/// <summary>
	/// The flat distance from <paramref name="feet"/> to the footprint of a locker at
	/// <paramref name="origin"/> turned <paramref name="yaw"/> radians about +Y; 0 inside it.
	/// Height is ignored: a locker reaches whoever stands on the floor in front of it.
	/// </summary>
	public static float FootprintDistance(Vector3 feet, Vector3 origin, float yaw)
	{
		float dx = feet.X - origin.X;
		float dz = feet.Z - origin.Z;

		// Into the node's frame: its X axis is (cos, -sin) in world X/Z and its Z axis
		// (sin, cos), which is Godot's rotation about +Y.
		float cos = MathF.Cos(yaw);
		float sin = MathF.Sin(yaw);
		float localX = (dx * cos) - (dz * sin);
		float localZ = (dx * sin) + (dz * cos);

		float outX = MathF.Max(MathF.Abs(localX) - (CabinetWidthMeters * 0.5f), 0f);
		float outZ = MathF.Max(MathF.Abs(localZ) - (CabinetDepthMeters * 0.5f), 0f);
		return MathF.Sqrt((outX * outX) + (outZ * outZ));
	}

	/// <summary>Whether a footprint distance is within the locker's reach (L-D8).</summary>
	public static bool InReach(float distance) => distance <= SimConfig.LockerReachMeters;

	/// <summary>
	/// Where to stand to use a locker: <see cref="StandOffMeters"/> in front of its
	/// racks, on its centre line, at the origin's height.
	/// </summary>
	public static Vector3 StandPoint(Vector3 origin, float yaw)
	{
		float ahead = (CabinetDepthMeters * 0.5f) + StandOffMeters;
		return new Vector3(origin.X + (MathF.Sin(yaw) * ahead), origin.Y, origin.Z + (MathF.Cos(yaw) * ahead));
	}

	/// <summary>
	/// The line <paramref name="offsetMeters"/> out from the footprint all round, in the
	/// locker's own frame (X along the cabinet, Z through it, Y 0): the four sides, and a
	/// quarter circle of that radius round each corner in <paramref name="cornerSegments"/>
	/// chords. What the floor ring is drawn along (§7.5), so the ring is where the reach
	/// is. A closed loop of four times <c>cornerSegments + 1</c> points, the last joining
	/// the first.
	/// </summary>
	public static Vector3[] ReachOutline(float offsetMeters, int cornerSegments)
	{
		int segments = Math.Max(cornerSegments, 1);
		float halfWidth = CabinetWidthMeters * 0.5f;
		float halfDepth = CabinetDepthMeters * 0.5f;
		float radius = MathF.Max(offsetMeters, 0f);

		// Corners in turn round +Y, each sweeping its own quarter: +X+Z from +X to +Z,
		// then −X+Z, −X−Z and +X−Z. A side is the chord from one corner's last point to
		// the next corner's first, which share an angle.
		var points = new Vector3[4 * (segments + 1)];
		for (int corner = 0; corner < 4; corner++)
		{
			float cx = corner is 0 or 3 ? halfWidth : -halfWidth;
			float cz = corner is 0 or 1 ? halfDepth : -halfDepth;
			for (int i = 0; i <= segments; i++)
			{
				float angle = (corner + (i / (float)segments)) * (MathF.PI * 0.5f);
				points[(corner * (segments + 1)) + i] =
					new Vector3(cx + (MathF.Cos(angle) * radius), 0f, cz + (MathF.Sin(angle) * radius));
			}
		}

		return points;
	}

	// ---- resupply (L-D7; docs/LOADOUT_V2.md §5.3, LR-D21, #125) --------------

	/// <summary>Ticks between two primary magazines or shell carriers: half a second.</summary>
	public const int PouchIntervalTicks = SimConfig.TickRate / 2;

	/// <summary>Ticks between two drums: a second, twice a magazine's — a drum is two chest slots' worth.</summary>
	public const int DrumIntervalTicks = SimConfig.TickRate;

	/// <summary>Ticks between two pistol magazines: half a second.</summary>
	public const int PistolIntervalTicks = SimConfig.TickRate / 2;

	/// <summary>Ticks between two grenades: a second.</summary>
	public const int GrenadeIntervalTicks = SimConfig.TickRate;

	/// <summary>Armour points a second, across the pieces in <see cref="ArmourOrder"/>.</summary>
	public const int ArmourPerSecond = 30;

	/// <summary>
	/// Ticks between two handfuls of armour points: a tenth of a second. A tick's worth
	/// of thirty a second is half a point, and points are whole; given as three every
	/// six ticks, the armour still fills smoothly, and the event stream carries ten
	/// records a second for it rather than thirty.
	/// </summary>
	public const int ArmourIntervalTicks = SimConfig.TickRate / 10;

	/// <summary>Armour points one grant gives: <see cref="ArmourPerSecond"/> over the grants a second holds.</summary>
	public const int ArmourPerGrant = ArmourPerSecond * ArmourIntervalTicks / SimConfig.TickRate;

	/// <summary>
	/// The order the armour is filled in (§5.3, D48 (a)): the vest, then the helmet, the neck
	/// collar, the groin plate, the arm guards and the thigh guards — one piece at a time, a
	/// grant that fills one going on into the next.
	/// </summary>
	public static ReadOnlySpan<HitRegion> ArmourOrder => new[]
	{
		HitRegion.Torso, HitRegion.Head, HitRegion.Neck, HitRegion.Groin, HitRegion.Arms, HitRegion.Legs,
	};

	/// <summary>
	/// Whether a player last hurt on <paramref name="lastDamagedTick"/> (0 for never)
	/// gets nothing at a locker on <paramref name="tick"/>: anything that hurt them in
	/// the last three seconds, as a unit's resupply waits (<see cref="Resupply.DamageLockoutTicks"/>).
	/// </summary>
	public static bool IsLockedOut(uint tick, uint lastDamagedTick) =>
		!Resupply.CanHeal(tick, lastDamagedTick, Resupply.DamageLockoutTicks);

	/// <summary>Ticks since a player was last hurt, -1 for never this life: a resupply record's <c>since_hurt</c>.</summary>
	public static int TicksSinceHurt(uint tick, uint lastDamagedTick) =>
		lastDamagedTick == 0 || tick < lastDamagedTick ? -1 : (int)Math.Min(tick - lastDamagedTick, int.MaxValue);

	/// <summary>
	/// The most each part of <paramref name="loadout"/> holds — what the resupply tops up to: the
	/// rig's primary items' rounds (<paramref name="primary"/>'s per item), its pistol magazines'
	/// rounds, its grenades, and every armour piece full.
	/// </summary>
	public static KitState Ceiling(in LoadoutSelection loadout, in CarryStats primary) => new(
		loadout.Build.HasPrimary ? Rig.Counts(loadout.Rig, loadout.Build).Primary * primary.PouchRounds : 0,
		Loadout.PistolReserve(loadout),
		Math.Min(Loadout.GrenadesOf(loadout), Rig.MaxGrenades),
		Loadout.ArmourOf(loadout));

	/// <summary>Whether anything the resupply gives is short of what <paramref name="loadout"/> holds.</summary>
	public static bool NeedsAnything(in KitState kit, in LoadoutSelection loadout, in CarryStats primary)
	{
		KitState full = Ceiling(loadout, primary);
		return Short(kit.Reserve, full.Reserve) || Short(kit.PistolReserve, full.PistolReserve)
			|| kit.Grenades < full.Grenades || ArmourShort(kit.Armour, full.Armour) > 0;
	}

	/// <summary>
	/// One tick of resupply for a living player in a locker's reach (§5.3, D48): per rig item,
	/// the next primary magazine or shell carrier's rounds once <see cref="PouchIntervalTicks"/>
	/// have passed since the last — a drum's once <see cref="DrumIntervalTicks"/> have — the next
	/// pistol magazine's every <see cref="PistolIntervalTicks"/>, one grenade every
	/// <see cref="GrenadeIntervalTicks"/>, and <see cref="ArmourPerGrant"/> armour points every
	/// <see cref="ArmourIntervalTicks"/>, into the pieces in <see cref="ArmourOrder"/>; each the
	/// moment it falls short and is due, so a player who walks up with three magazines spent
	/// has the first at once and the third a second later. Never past what
	/// <paramref name="loadout"/> holds, never taking anything away, nothing for a weapon that
	/// reloads forever, nothing for a piece not worn, and nothing at all while
	/// <see cref="IsLockedOut"/>. Health is not resupplied. The magazine in the gun is not
	/// either: an item's rounds go to the reserve, as an item picked up would.
	///
	/// Returns what it gave, for the server's counters and the <c>resupply</c> record.
	/// </summary>
	public static SupplyGiven Step(ref KitState kit, ref SupplyPacing pacing, in LoadoutSelection loadout,
		in CarryStats primary, uint tick, uint lastDamagedTick)
	{
		if (IsLockedOut(tick, lastDamagedTick))
		{
			return default;
		}

		KitState full = Ceiling(loadout, primary);

		int rounds = 0;
		if (Short(kit.Reserve, full.Reserve) && tick >= pacing.NextRoundsTick)
		{
			rounds = Math.Min(Math.Max(primary.PouchRounds, 1), full.Reserve - kit.Reserve);
			kit.Reserve += rounds;
			pacing.NextRoundsTick = tick + (uint)(loadout.Build.HasDrum ? DrumIntervalTicks : PouchIntervalTicks);
		}

		int pistol = 0;
		if (Short(kit.PistolReserve, full.PistolReserve) && tick >= pacing.NextPistolTick)
		{
			pistol = Math.Min(Loadout.PistolMagazineRounds, full.PistolReserve - kit.PistolReserve);
			kit.PistolReserve += pistol;
			pacing.NextPistolTick = tick + PistolIntervalTicks;
		}

		int grenades = 0;
		if (kit.Grenades < full.Grenades && tick >= pacing.NextGrenadeTick)
		{
			grenades = 1;
			kit.Grenades++;
			pacing.NextGrenadeTick = tick + GrenadeIntervalTicks;
		}

		int points = 0;
		if (ArmourShort(kit.Armour, full.Armour) > 0 && tick >= pacing.NextArmourTick)
		{
			points = FillArmour(ref kit.Armour, full.Armour, ArmourPerGrant);
			pacing.NextArmourTick = tick + ArmourIntervalTicks;
		}

		return new SupplyGiven(rounds, pistol, grenades, points);
	}

	/// <summary>
	/// Up to <paramref name="points"/> armour points into <paramref name="worn"/>, a piece at a
	/// time in <see cref="ArmourOrder"/>, none past <paramref name="full"/>'s, and none into a
	/// piece whose tier is not the kit's — a piece is only ever filled as what it is. The points
	/// given.
	/// </summary>
	public static int FillArmour(ref ArmourSet worn, in ArmourSet full, int points)
	{
		int given = 0;
		foreach (HitRegion region in ArmourOrder)
		{
			if (given >= points)
			{
				break;
			}

			ref BodyArmourState piece = ref ArmourSet.Piece(ref worn, region);
			BodyArmourState ceiling = full[region];
			if (piece.Tier != ceiling.Tier || piece.Points >= ceiling.Points)
			{
				continue;
			}

			int add = Math.Min(points - given, ceiling.Points - Math.Max(piece.Points, 0));
			piece.Points = Math.Max(piece.Points, 0) + add;
			given += add;
		}

		return given;
	}

	/// <summary>The armour points <paramref name="worn"/> is short of <paramref name="full"/>, over the pieces worn as the kit has them.</summary>
	public static int ArmourShort(in ArmourSet worn, in ArmourSet full)
	{
		int missing = 0;
		foreach (HitRegion region in ArmourOrder)
		{
			BodyArmourState piece = worn[region];
			BodyArmourState ceiling = full[region];
			if (piece.Tier == ceiling.Tier && piece.Points < ceiling.Points)
			{
				missing += ceiling.Points - Math.Max(piece.Points, 0);
			}
		}

		return missing;
	}

	/// <summary>
	/// What the resupply is filling, item by item, for the HUD's prompt (§5.3): each part of
	/// <paramref name="loadout"/> that <paramref name="kit"/> is short of, named, with what is
	/// carried and what the kit holds — <c>magazines 3/5</c>, <c>pistol magazines 1/2</c>,
	/// <c>grenades 2/3</c>, <c>vest 40/60</c>, <c>helmet 12/30</c> — in the order they are
	/// filled. Primary and pistol items count those full. Empty when nothing is short.
	/// </summary>
	public static string[] Filling(in KitState kit, in LoadoutSelection loadout, in CarryStats primary)
	{
		KitState full = Ceiling(loadout, primary);
		var parts = new System.Collections.Generic.List<string>(4);

		int perItem = Math.Max(primary.PouchRounds, 1);
		if (Short(kit.Reserve, full.Reserve))
		{
			parts.Add($"{PrimaryItemName(loadout.Build)} {kit.Reserve / perItem}/{full.Reserve / perItem}");
		}

		if (Short(kit.PistolReserve, full.PistolReserve))
		{
			parts.Add($"pistol magazines {kit.PistolReserve / Loadout.PistolMagazineRounds}/"
				+ $"{full.PistolReserve / Loadout.PistolMagazineRounds}");
		}

		if (kit.Grenades < full.Grenades)
		{
			parts.Add($"grenades {kit.Grenades}/{full.Grenades}");
		}

		foreach (HitRegion region in ArmourOrder)
		{
			BodyArmourState piece = kit.Armour[region];
			BodyArmourState ceiling = full.Armour[region];
			if (piece.Tier == ceiling.Tier && piece.Points < ceiling.Points)
			{
				parts.Add($"{PieceName(region)} {Math.Max(piece.Points, 0)}/{ceiling.Points}");
			}
		}

		return parts.ToArray();
	}

	/// <summary>What one of a build's spares is called: a magazine, a drum, or a pump's shell carrier.</summary>
	public static string PrimaryItemName(in PrimaryBuild build) =>
		build.Platform == Platform.Pump ? "shell carriers" : build.HasDrum ? "drums" : "magazines";

	/// <summary>The armour piece over a region, by name (§4.2).</summary>
	public static string PieceName(HitRegion region) => region switch
	{
		HitRegion.Head => "helmet",
		HitRegion.Neck => "neck collar",
		HitRegion.Torso => "vest",
		HitRegion.Arms => "arm guards",
		HitRegion.Groin => "groin plate",
		HitRegion.Legs => "thigh guards",
		_ => "armour",
	};

	/// <summary>A finite count short of its ceiling; a count of -1 reloads forever and is never short.</summary>
	private static bool Short(int carried, int full) => carried >= 0 && carried < full;
}
