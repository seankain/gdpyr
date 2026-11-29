using System;
using System.Linq;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Where a weapon locker reaches (docs/LOADOUT.md §4.4, L-D7, L-D8): a metre, flat,
/// from the cabinet's turned 1.2 × 0.5 m footprint — and what it gives there, per rig
/// item (docs/LOADOUT_V2.md §5.3, #125): a magazine or shell carrier every half second, a
/// drum every second, a pistol magazine every half second, a grenade a second and thirty
/// armour points a second, a piece at a time vest first, up to the kit, and nothing for
/// three seconds after a hit.
/// </summary>
public class LockerSupplyTests
{
	/// <summary>The Test map's locker: at (8, 0.5, 11), turned 180° so its racks face −Z, towards the spawn.</summary>
	private static readonly Vector3 TestLocker = new(8f, 0.5f, 11f);

	private const float Precision = 1e-4f;

	[Fact]
	public void TheFootprintIsTheCabinetUnderIt()
	{
		Assert.Equal(1.2f, LockerSupply.CabinetWidthMeters);
		Assert.Equal(0.5f, LockerSupply.CabinetDepthMeters);
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(MathF.PI)]
	public void InsideTheCabinetIsNoDistanceAtAll(float yaw)
	{
		Assert.Equal(0f, LockerSupply.FootprintDistance(TestLocker, TestLocker, yaw));
		Assert.Equal(0f, LockerSupply.FootprintDistance(TestLocker + new Vector3(0.59f, 0f, 0.24f), TestLocker, yaw));
		Assert.Equal(0f, LockerSupply.FootprintDistance(TestLocker + new Vector3(-0.6f, 0f, -0.25f), TestLocker, yaw),
			Precision);
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(MathF.PI)]
	public void TheTestMapsLockerIsAMetreFromItsFaceAndFromItsEnds(float yaw)
	{
		// Turned 180° the rectangle is the same rectangle: both turns measure alike.
		Assert.Equal(1f, LockerSupply.FootprintDistance(new Vector3(8f, 1f, 9.75f), TestLocker, yaw), Precision);
		Assert.Equal(1f, LockerSupply.FootprintDistance(new Vector3(8f, 1f, 12.25f), TestLocker, yaw), Precision);
		Assert.Equal(1f, LockerSupply.FootprintDistance(new Vector3(6.4f, 1f, 11f), TestLocker, yaw), Precision);
		Assert.Equal(1f, LockerSupply.FootprintDistance(new Vector3(9.6f, 1f, 11f), TestLocker, yaw), Precision);
	}

	[Fact]
	public void PointNineNineIsInAndOnePointOhOneIsOut()
	{
		float yaw = MathF.PI;
		float justIn = LockerSupply.FootprintDistance(new Vector3(8f, 1f, 10.75f - 0.99f), TestLocker, yaw);
		float justOut = LockerSupply.FootprintDistance(new Vector3(8f, 1f, 10.75f - 1.01f), TestLocker, yaw);

		Assert.True(LockerSupply.InReach(justIn));
		Assert.False(LockerSupply.InReach(justOut));

		float endIn = LockerSupply.FootprintDistance(new Vector3(8.6f + 0.99f, 1f, 11f), TestLocker, yaw);
		float endOut = LockerSupply.FootprintDistance(new Vector3(8.6f + 1.01f, 1f, 11f), TestLocker, yaw);
		Assert.True(LockerSupply.InReach(endIn));
		Assert.False(LockerSupply.InReach(endOut));
	}

	[Fact]
	public void TheScenariosSeatsStandWhereThePlanSaysTheyDo()
	{
		// locker_launcher_vs_tank's seat, 0.75 m from the face; where it stood before
		// L2, 1.25 m — outside the reach, inside the request's slack; and
		// locker_kit_refused's, 3 m out.
		float yaw = MathF.PI;
		Assert.Equal(0.75f, LockerSupply.FootprintDistance(new Vector3(8f, 1f, 10f), TestLocker, yaw), Precision);
		Assert.Equal(1.25f, LockerSupply.FootprintDistance(new Vector3(8f, 1f, 9.5f), TestLocker, yaw), Precision);
		Assert.Equal(3f, LockerSupply.FootprintDistance(new Vector3(8f, 1f, 7.75f), TestLocker, yaw), Precision);
	}

	[Fact]
	public void AMetreFromTheOriginIsNotAMetreFromTheCabinet()
	{
		// What measuring from the footprint is for: from the origin a metre reached
		// 0.75 m past the face and only 0.4 m past an end.
		float yaw = 0f;
		Assert.Equal(0.4f, LockerSupply.FootprintDistance(TestLocker + new Vector3(1f, 0f, 0f), TestLocker, yaw),
			Precision);
		Assert.Equal(0.75f, LockerSupply.FootprintDistance(TestLocker + new Vector3(0f, 0f, 1f), TestLocker, yaw),
			Precision);
	}

	[Fact]
	public void TheCornerIsMeasuredToTheCorner()
	{
		Vector3 feet = TestLocker + new Vector3(0.6f + 0.3f, 0f, 0.25f + 0.4f);
		Assert.Equal(0.5f, LockerSupply.FootprintDistance(feet, TestLocker, 0f), Precision);
	}

	[Fact]
	public void AQuarterTurnTurnsTheFootprint()
	{
		// Turned 90° the long side runs along world Z: a metre off the end in X is now
		// only 0.75 m off its face.
		float quarter = MathF.PI * 0.5f;
		Assert.Equal(0.75f, LockerSupply.FootprintDistance(TestLocker + new Vector3(1f, 0f, 0f), TestLocker, quarter),
			Precision);
		Assert.Equal(0.4f, LockerSupply.FootprintDistance(TestLocker + new Vector3(0f, 0f, 1f), TestLocker, quarter),
			Precision);
	}

	[Fact]
	public void HeightIsIgnored()
	{
		Assert.Equal(
			LockerSupply.FootprintDistance(new Vector3(8f, 0f, 9f), TestLocker, MathF.PI),
			LockerSupply.FootprintDistance(new Vector3(8f, 5f, 9f), TestLocker, MathF.PI));
	}

	[Fact]
	public void TheStandPointIsInFrontOfTheRacksAndInReach()
	{
		// The Test map's locker faces −Z, towards the spawn.
		Vector3 stand = LockerSupply.StandPoint(TestLocker, MathF.PI);
		Assert.Equal(8f, stand.X, Precision);
		Assert.Equal(11f - 0.25f - LockerSupply.StandOffMeters, stand.Z, Precision);
		Assert.Equal(TestLocker.Y, stand.Y);

		float distance = LockerSupply.FootprintDistance(stand, TestLocker, MathF.PI);
		Assert.Equal(LockerSupply.StandOffMeters, distance, Precision);
		Assert.True(LockerSupply.InReach(distance));

		// Unturned, it is on +Z.
		Assert.True(LockerSupply.StandPoint(TestLocker, 0f).Z > TestLocker.Z);
	}

	// ---- the floor ring ----------------------------------------------------

	[Theory]
	[InlineData(1f, 6)]
	[InlineData(0.9f, 6)]
	[InlineData(1.1f, 1)]
	public void TheRingIsDrawnWhereTheReachEnds(float offset, int segments)
	{
		Vector3[] outline = LockerSupply.ReachOutline(offset, segments);
		Assert.Equal(4 * (segments + 1), outline.Length);

		// Every point, and the middle of every chord between two that are a side apart,
		// is the offset from the footprint: the ring is the reach's edge, not a circle.
		for (int i = 0; i < outline.Length; i++)
		{
			Vector3 a = outline[i];
			Vector3 b = outline[(i + 1) % outline.Length];
			Assert.Equal(0f, a.Y);
			Assert.Equal(offset, LockerSupply.FootprintDistance(a, Vector3.Zero, 0f), 1e-4f);
			if (i % (segments + 1) == segments)
			{
				Assert.Equal(offset, LockerSupply.FootprintDistance((a + b) * 0.5f, Vector3.Zero, 0f), 1e-4f);
			}
		}
	}

	[Fact]
	public void TheRingAtTheReachIsOnTheEdgeOfIt()
	{
		foreach (Vector3 point in LockerSupply.ReachOutline(SimConfig.LockerReachMeters, 8))
		{
			Assert.True(LockerSupply.InReach(LockerSupply.FootprintDistance(point * 0.999f, Vector3.Zero, 0f)));
			Assert.False(LockerSupply.InReach(LockerSupply.FootprintDistance(point * 1.01f, Vector3.Zero, 0f)));
		}
	}

	// ---- the resupply (docs/LOADOUT_V2.md §5.3, #125) ------------------------

	private static readonly CarryStats Rifle = new(3.6f, 30, 0.5f);
	private static readonly CarryStats Drum = new(6.7f, 200, 3.3f);
	private static readonly CarryStats HeshCarrier = new(6.65f, 2, 1.0f);

	/// <summary>
	/// A kit: the default build with <paramref name="magazines"/> magazines, the grenades and
	/// pistol magazines on the rig as <see cref="Rig.Of(int, int, int, bool)"/> lays them, a
	/// vest, a helmet and modules.
	/// </summary>
	private static LoadoutSelection Kit(int magazines = 5, int grenades = 3, int pistol = 2,
		BodyArmourTier vest = BodyArmourTier.Medium, BodyArmourTier helmet = BodyArmourTier.None,
		ArmourModules modules = ArmourModules.None, PrimaryBuild? build = null)
	{
		PrimaryBuild worn = build ?? PrimaryBuild.Default;
		return new LoadoutSelection
		{
			Build = worn,
			Armour = vest,
			Helmet = helmet,
			Modules = modules,
			Rig = Rig.Of(worn.HasPrimary ? magazines : 0, grenades, pistol, worn.HasDrum),
		};
	}

	/// <summary>What a player wearing <paramref name="kit"/> carries: these spares and grenades, every armour piece at <paramref name="points"/> (capped at full).</summary>
	private static KitState Carrying(in LoadoutSelection kit, int reserve, int pistol, int grenades, int points)
	{
		ArmourSet armour = Loadout.ArmourOf(kit);
		for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
		{
			ref BodyArmourState piece = ref ArmourSet.Piece(ref armour, region);
			piece.Points = Math.Min(piece.Points, points);
		}

		return new KitState(reserve, pistol, grenades, armour);
	}

	/// <summary>A kit carried full but for what is given.</summary>
	private static KitState Full(in LoadoutSelection kit, in CarryStats primary) => LockerSupply.Ceiling(kit, primary);

	/// <summary>Steps a player standing at the locker from <paramref name="from"/> for <paramref name="ticks"/>, summing what it gave.</summary>
	private static (int Rounds, int Pistol, int Grenades, int Points) Stand(ref KitState kit, ref SupplyPacing pacing,
		in LoadoutSelection loadout, in CarryStats primary, uint from, int ticks, uint lastDamagedTick = 0)
	{
		int rounds = 0, pistol = 0, grenades = 0, points = 0;
		for (uint t = from; t < from + ticks; t++)
		{
			SupplyGiven given = LockerSupply.Step(ref kit, ref pacing, loadout, primary, t, lastDamagedTick);
			rounds += given.Rounds;
			pistol += given.PistolRounds;
			grenades += given.Grenades;
			points += given.ArmourPoints;
		}

		return (rounds, pistol, grenades, points);
	}

	[Fact]
	public void ThePaceIsThePlans()
	{
		Assert.Equal(30, LockerSupply.PouchIntervalTicks);
		Assert.Equal(60, LockerSupply.DrumIntervalTicks);
		Assert.Equal(30, LockerSupply.PistolIntervalTicks);
		Assert.Equal(60, LockerSupply.GrenadeIntervalTicks);
		Assert.Equal(30, LockerSupply.ArmourPerSecond);
		Assert.Equal(6, LockerSupply.ArmourIntervalTicks);
		Assert.Equal(3, LockerSupply.ArmourPerGrant);
		Assert.Equal(180, Resupply.DamageLockoutTicks);
		Assert.Equal(new[] { HitRegion.Torso, HitRegion.Head, HitRegion.Neck, HitRegion.Groin, HitRegion.Arms, HitRegion.Legs },
			LockerSupply.ArmourOrder.ToArray());
	}

	[Fact]
	public void AMagazineComesAtOnceAndTheNextHalfASecondLater()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Reserve = 60;
		var pacing = default(SupplyPacing);

		SupplyGiven first = LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 1000, 0);
		Assert.Equal(30, first.Rounds);
		Assert.Equal(90, kit.Reserve);

		for (uint t = 1001; t < 1030; t++)
		{
			Assert.Equal(0, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, t, 0).Rounds);
		}

		Assert.Equal(30, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 1030, 0).Rounds);
		Assert.Equal(120, kit.Reserve);
	}

	[Fact]
	public void ThreeEmptyMagazinesAreFullASecondAfterArriving()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Reserve = 60;
		var pacing = default(SupplyPacing);
		Assert.Equal(90, Stand(ref kit, ref pacing, loadout, Rifle, 500, 61).Rounds);
		Assert.Equal(150, kit.Reserve);

		// One tick short of that second, the third has not come.
		kit = Full(loadout, Rifle);
		kit.Reserve = 60;
		pacing = default;
		Assert.Equal(60, Stand(ref kit, ref pacing, loadout, Rifle, 500, 60).Rounds);
	}

	[Fact]
	public void ADrumComesEverySecond()
	{
		LoadoutSelection loadout = Kit(magazines: 2, grenades: 0, pistol: 0,
			build: PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
				PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum));
		KitState kit = Full(loadout, Drum);
		Assert.Equal(400, kit.Reserve);
		kit.Reserve = 0;
		var pacing = default(SupplyPacing);

		Assert.Equal(200, LockerSupply.Step(ref kit, ref pacing, loadout, Drum, 0, 0).Rounds);

		// Half a second is a magazine's pace, not a drum's.
		Assert.Equal(0, Stand(ref kit, ref pacing, loadout, Drum, 1, 59).Rounds);
		Assert.Equal(200, LockerSupply.Step(ref kit, ref pacing, loadout, Drum, 60, 0).Rounds);
		Assert.Equal(400, kit.Reserve);
	}

	[Fact]
	public void APistolMagazineEveryHalfSecond()
	{
		LoadoutSelection loadout = Kit(pistol: 2);
		KitState kit = Full(loadout, Rifle);
		Assert.Equal(24, kit.PistolReserve);
		kit.PistolReserve = 0;
		var pacing = default(SupplyPacing);

		SupplyGiven first = LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 300, 0);
		Assert.Equal(12, first.PistolRounds);
		Assert.Equal(0, first.Rounds);
		Assert.Equal(0, Stand(ref kit, ref pacing, loadout, Rifle, 301, 29).Pistol);
		Assert.Equal(12, Stand(ref kit, ref pacing, loadout, Rifle, 330, 300).Pistol);
		Assert.Equal(24, kit.PistolReserve);
	}

	[Fact]
	public void AShellCarrierIsItsRounds()
	{
		LoadoutSelection loadout = Kit(magazines: 3, grenades: 0, pistol: 0, build: PrimaryBuild.Hesh);
		KitState kit = Full(loadout, HeshCarrier);
		Assert.Equal(6, kit.Reserve);
		kit.Reserve = 0;
		var pacing = default(SupplyPacing);
		Assert.Equal(2, LockerSupply.Step(ref kit, ref pacing, loadout, HeshCarrier, 0, 0).Rounds);
		Assert.Equal(4, Stand(ref kit, ref pacing, loadout, HeshCarrier, 1, 600).Rounds);
		Assert.Equal(6, kit.Reserve);
	}

	[Fact]
	public void AGrenadeASecond()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Grenades = 0;
		var pacing = default(SupplyPacing);
		Assert.Equal(1, Stand(ref kit, ref pacing, loadout, Rifle, 200, 1).Grenades);
		Assert.Equal(0, Stand(ref kit, ref pacing, loadout, Rifle, 201, 59).Grenades);
		Assert.Equal(2, Stand(ref kit, ref pacing, loadout, Rifle, 260, 61).Grenades);
		Assert.Equal(3, kit.Grenades);
	}

	[Fact]
	public void ThirtyArmourPointsASecond()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Carrying(loadout, 150, 24, 3, 0);
		var pacing = default(SupplyPacing);
		Assert.Equal(30, Stand(ref kit, ref pacing, loadout, Rifle, 0, 60).Points);

		// A medium vest from nothing is full on its twentieth handful, 114 ticks after
		// its first.
		kit = Carrying(loadout, 150, 24, 3, 0);
		pacing = default;
		Assert.Equal(57, Stand(ref kit, ref pacing, loadout, Rifle, 0, 114).Points);
		Assert.Equal(60, Stand(ref kit, ref pacing, loadout, Rifle, 114, 1).Points + 57);
		Assert.Equal(60, kit.Armour.Vest.Points);
	}

	[Fact]
	public void TheArmourFillsAPieceAtATimeVestFirst()
	{
		// Every piece: medium vest 60, standard helmet 30, neck 20, groin 20, arms 30, legs 40.
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light, modules: ArmourModules.All);
		KitState kit = Carrying(loadout, 150, 24, 3, 0);
		var pacing = default(SupplyPacing);

		// Two seconds: the vest is full, and nothing else has had a point.
		Assert.Equal(60, Stand(ref kit, ref pacing, loadout, Rifle, 0, 120).Points);
		Assert.Equal(60, kit.Armour.Vest.Points);
		Assert.Equal(0, kit.Armour.Helmet.Points);

		// Then the helmet, the neck, the groin, the arms and the legs, in that order.
		Assert.Equal(30, Stand(ref kit, ref pacing, loadout, Rifle, 120, 60).Points);
		Assert.Equal(30, kit.Armour.Helmet.Points);
		Assert.Equal(0, kit.Armour.Neck.Points);
		Assert.Equal(42, Stand(ref kit, ref pacing, loadout, Rifle, 180, 80).Points);
		Assert.Equal((20, 20, 2, 0), (kit.Armour.Neck.Points, kit.Armour.Groin.Points, kit.Armour.Arms.Points,
			kit.Armour.Legs.Points));
		Assert.Equal(68, Stand(ref kit, ref pacing, loadout, Rifle, 260, 600).Points);
		Assert.Equal(200, kit.ArmourPoints);
		Assert.False(LockerSupply.NeedsAnything(kit, loadout, Rifle));
	}

	[Fact]
	public void AHandfulThatFillsAPieceGoesOnIntoTheNext()
	{
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light);
		KitState kit = Full(loadout, Rifle);
		kit.Armour.Vest.Points = 59;
		kit.Armour.Helmet.Points = 10;
		var pacing = default(SupplyPacing);

		Assert.Equal(3, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 0, 0).ArmourPoints);
		Assert.Equal(60, kit.Armour.Vest.Points);
		Assert.Equal(12, kit.Armour.Helmet.Points);
	}

	[Fact]
	public void APieceIsOnlyFilledAsWhatItIs()
	{
		// A worn piece of another tier than the kit's — which a kit change never leaves, but the
		// step does not rely on — is neither filled nor counted short.
		LoadoutSelection loadout = Kit(vest: BodyArmourTier.Heavy);
		KitState kit = Full(loadout, Rifle);
		kit.Armour.Vest = new BodyArmourState(HitRegion.Torso, BodyArmourTier.Light, 0);
		var pacing = default(SupplyPacing);
		Assert.Equal(0, Stand(ref kit, ref pacing, loadout, Rifle, 0, 120).Points);
		Assert.Equal(0, kit.Armour.Vest.Points);
		Assert.Equal(0, LockerSupply.ArmourShort(kit.Armour, Loadout.ArmourOf(loadout)));
	}

	[Fact]
	public void SteppingOutAndBackDoesNotBuyAMagazineSooner()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Reserve = 0;
		var pacing = default(SupplyPacing);
		Assert.Equal(30, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 100, 0).Rounds);

		// Out of reach for a fifth of a second — nobody steps it — and back in.
		Assert.Equal(0, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 112, 0).Rounds);
		Assert.Equal(30, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 130, 0).Rounds);

		// Away longer than the pace, the next one is due the moment they are back.
		Assert.Equal(30, LockerSupply.Step(ref kit, ref pacing, loadout, Rifle, 400, 0).Rounds);
	}

	[Fact]
	public void NothingForThreeSecondsAfterAHit()
	{
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light);
		KitState kit = Carrying(loadout, 0, 0, 0, 0);
		KitState before = kit;
		var pacing = default(SupplyPacing);
		const uint Hit = 1000;

		var during = Stand(ref kit, ref pacing, loadout, Rifle, Hit, Resupply.DamageLockoutTicks, Hit);
		Assert.Equal((0, 0, 0, 0), during);
		Assert.Equal(before, kit);

		SupplyGiven after = LockerSupply.Step(ref kit, ref pacing, loadout, Rifle,
			Hit + Resupply.DamageLockoutTicks, Hit);
		Assert.Equal(30, after.Rounds);
		Assert.Equal(12, after.PistolRounds);
		Assert.Equal(1, after.Grenades);
		Assert.Equal(3, after.ArmourPoints);
	}

	[Fact]
	public void TheLockoutIsTheUnitsRule()
	{
		Assert.False(LockerSupply.IsLockedOut(500, 0));
		Assert.True(LockerSupply.IsLockedOut(500, 500));
		Assert.True(LockerSupply.IsLockedOut(500 + 179, 500));
		Assert.False(LockerSupply.IsLockedOut(500 + 180, 500));
	}

	[Fact]
	public void SinceHurtIsMinusOneForNever()
	{
		Assert.Equal(-1, LockerSupply.TicksSinceHurt(500, 0));
		Assert.Equal(0, LockerSupply.TicksSinceHurt(500, 500));
		Assert.Equal(180, LockerSupply.TicksSinceHurt(680, 500));
		Assert.Equal(-1, LockerSupply.TicksSinceHurt(400, 500));
	}

	[Fact]
	public void NeverPastTheKit()
	{
		// Ten rounds short of five magazines: the magazine tops it up by ten, not thirty; the
		// pistol by six; the vest by five.
		LoadoutSelection loadout = Kit();
		KitState full = Full(loadout, Rifle);
		KitState kit = Carrying(loadout, 140, 18, 3, 55);
		var pacing = default(SupplyPacing);
		Assert.Equal((10, 6, 0, 5), Stand(ref kit, ref pacing, loadout, Rifle, 0, 600));
		Assert.Equal(full, kit);

		// A rig with two grenades stops at two; one with three magazines at 90; one pistol magazine at 12.
		loadout = Kit(magazines: 3, grenades: 2, pistol: 1);
		kit = Carrying(loadout, 0, 0, 0, 0);
		pacing = default;
		Stand(ref kit, ref pacing, loadout, Rifle, 0, 600);
		Assert.Equal((90, 12, 2, 60), (kit.Reserve, kit.PistolReserve, kit.Grenades, kit.ArmourPoints));
	}

	[Fact]
	public void NeverTakesAnythingAway()
	{
		// More than the kit holds — which a kit change trims, but the step does not
		// rely on — is left alone.
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Reserve = 200;
		kit.PistolReserve = 60;
		kit.Grenades = 4;
		KitState before = kit;
		var pacing = default(SupplyPacing);
		Assert.Equal((0, 0, 0, 0), Stand(ref kit, ref pacing, loadout, Rifle, 0, 120));
		Assert.Equal(before, kit);
	}

	[Fact]
	public void NothingForNoArmourNoPrimaryOrAnEmptyRig()
	{
		LoadoutSelection bare = Kit(grenades: 0, pistol: 0, vest: BodyArmourTier.None, build: PrimaryBuild.None);
		KitState kit = Carrying(bare, 0, 0, 0, 0);
		var pacing = default(SupplyPacing);
		Assert.Equal((0, 0, 0, 0), Stand(ref kit, ref pacing, bare, default, 0, 600));
		Assert.False(LockerSupply.NeedsAnything(kit, bare, default));

		// A rifle with no magazines on the rig has no reserve to fill either.
		LoadoutSelection empty = Kit(magazines: 0, grenades: 0, pistol: 0, vest: BodyArmourTier.None);
		kit = Carrying(empty, 0, 0, 0, 0);
		pacing = default;
		Assert.Equal((0, 0, 0, 0), Stand(ref kit, ref pacing, empty, Rifle, 0, 600));
	}

	[Fact]
	public void AWeaponThatReloadsForeverIsLeftAlone()
	{
		LoadoutSelection loadout = Kit();
		KitState kit = Full(loadout, Rifle);
		kit.Reserve = -1;
		kit.PistolReserve = -1;
		var pacing = default(SupplyPacing);
		Assert.Equal((0, 0, 0, 0), Stand(ref kit, ref pacing, loadout, Rifle, 0, 120));
		Assert.Equal((-1, -1), (kit.Reserve, kit.PistolReserve));
		Assert.False(LockerSupply.NeedsAnything(kit, loadout, Rifle));
	}

	[Fact]
	public void TheCeilingIsTheKitsAndNeedsAnythingReadsIt()
	{
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light, modules: ArmourModules.Neck);
		KitState full = LockerSupply.Ceiling(loadout, Rifle);
		Assert.Equal((150, 24, 3), (full.Reserve, full.PistolReserve, full.Grenades));
		Assert.Equal((60, 30, 20, 0), (full.Armour.Vest.Points, full.Armour.Helmet.Points, full.Armour.Neck.Points,
			full.Armour.Legs.Points));
		Assert.Equal(0, LockerSupply.Ceiling(Kit(build: PrimaryBuild.None), default).Reserve);

		Assert.False(LockerSupply.NeedsAnything(full, loadout, Rifle));
		KitState less = full;
		less.Reserve--;
		Assert.True(LockerSupply.NeedsAnything(less, loadout, Rifle));
		less = full;
		less.PistolReserve--;
		Assert.True(LockerSupply.NeedsAnything(less, loadout, Rifle));
		less = full;
		less.Grenades--;
		Assert.True(LockerSupply.NeedsAnything(less, loadout, Rifle));
		less = full;
		less.Armour.Neck.Points--;
		Assert.True(LockerSupply.NeedsAnything(less, loadout, Rifle));
	}

	[Fact]
	public void ThePromptNamesWhatIsFillingInTheOrderItFills()
	{
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light);
		KitState kit = Full(loadout, Rifle);
		Assert.Empty(LockerSupply.Filling(kit, loadout, Rifle));

		kit.Reserve = 95;
		kit.PistolReserve = 12;
		kit.Grenades = 2;
		kit.Armour.Vest.Points = 40;
		kit.Armour.Helmet.Points = 12;
		Assert.Equal(new[] { "magazines 3/5", "pistol magazines 1/2", "grenades 2/3", "vest 40/60", "helmet 12/30" },
			LockerSupply.Filling(kit, loadout, Rifle));

		// Only what is short is named.
		kit = Full(loadout, Rifle);
		kit.Armour.Helmet.Points = 0;
		Assert.Equal(new[] { "helmet 0/30" }, LockerSupply.Filling(kit, loadout, Rifle));
	}

	[Fact]
	public void ASparesNameIsTheBuildsItem()
	{
		Assert.Equal("magazines", LockerSupply.PrimaryItemName(PrimaryBuild.Default));
		Assert.Equal("drums", LockerSupply.PrimaryItemName(PrimaryBuild.Rifle(PrimaryBuild.Receiver556,
			PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum)));
		Assert.Equal("shell carriers", LockerSupply.PrimaryItemName(PrimaryBuild.Hesh));
		Assert.Equal("shell carriers", LockerSupply.PrimaryItemName(PrimaryBuild.DefaultPump));
		Assert.Equal(new[] { "helmet", "neck collar", "vest", "arm guards", "groin plate", "thigh guards" },
			new[] { HitRegion.Head, HitRegion.Neck, HitRegion.Torso, HitRegion.Arms, HitRegion.Groin, HitRegion.Legs }
				.Select(LockerSupply.PieceName).ToArray());
	}

	[Fact]
	public void TheStepIsAPureFunctionOfItsArguments()
	{
		LoadoutSelection loadout = Kit(helmet: BodyArmourTier.Light, modules: ArmourModules.All);
		KitState a = Carrying(loadout, 30, 0, 1, 10);
		KitState b = a;
		var pa = default(SupplyPacing);
		var pb = default(SupplyPacing);
		for (uint t = 0; t < 300; t++)
		{
			SupplyGiven ga = LockerSupply.Step(ref a, ref pa, loadout, Rifle, t, 0);
			SupplyGiven gb = LockerSupply.Step(ref b, ref pb, loadout, Rifle, t, 0);
			Assert.Equal((ga.Rounds, ga.PistolRounds, ga.Grenades, ga.ArmourPoints),
				(gb.Rounds, gb.PistolRounds, gb.Grenades, gb.ArmourPoints));
			Assert.Equal(ga.Any, ga.Rounds + ga.PistolRounds + ga.Grenades + ga.ArmourPoints > 0);
		}

		Assert.Equal(a, b);
		Assert.Equal(pa, pb);
	}
}
