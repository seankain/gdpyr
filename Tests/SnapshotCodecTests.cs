using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The per-tick player broadcast (docs/NETCODE.md §7) and its record v4 (docs/LOADOUT_V2.md
/// §10.1, LR-D20, LR3 #120, docs/ARMOUR_LAYERS.md §7): the body as before, the kit — the
/// build, the spare rounds, the grenades, every armour piece and the rig — and the stamina
/// meter, each field at its limits, and any bytes at all decoding to something a reader can
/// sanitize.
/// </summary>
public class SnapshotCodecTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	/// <summary>The automatic rifle with two drums on the chest and the pistol's six magazines.</summary>
	private static readonly PrimaryBuild DrumBuild = PrimaryBuild.Rifle(PrimaryBuild.Receiver556,
		PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);

	private static PlayerSnapshot Sample(int peerId) => new()
	{
		PeerId = peerId,
		Position = new Vector3(12.34f, 4.5f, -67.89f),
		Velocity = new Vector3(-3.25f, 1.5f, 0.75f),
		Yaw = 2.5f,
		Pitch = -0.75f,
		LastInputTick = 4242,
		StateId = 3,
		InputBufferDepth = 4,
		Health = 73,
		Ammo = 17,
		WeaponFlags = Sim.WeaponFlags.Pack(2, reloading: true, Team.GroundForce, Platform.Rifle, FireMode.Auto),
		Build = DrumBuild,
		Reserve = 400,
		PistolReserve = 72,
		Grenades = 4,
		Armour = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All),
		Rig = Rig.Of(2, 0, 6, drums: true),
		Stamina = new StaminaState(31_337, 17),
	};

	[Fact]
	public void Player_IsFortyFiveBytesOnTheWire()
	{
		// docs/NETCODE.md §7 budgets ~30 B per player at 30-60 Hz. M2 spent three of the
		// remaining bytes on health, ammo and weapon flags, the loadout's record v2 three
		// more, record v3 ten more for the whole kit (docs/LOADOUT_V2.md §10.1), and record v4
		// three more for the stamina meter (docs/ARMOUR_LAYERS.md §7).
		Assert.Equal(45, PlayerSnapshot.SizeBytes);
		Assert.Equal(5 + (8 * 45), SnapshotCodec.PayloadBytes(8));
	}

	[Fact]
	public void RoundTrip_PreservesStateWithinQuantizationError()
	{
		var players = new[] { Sample(1), Sample(1234567) };
		byte[] payload = SnapshotCodec.Encode(900, players);

		var into = new PlayerSnapshot[SnapshotCodec.MaxPlayers];
		Assert.True(SnapshotCodec.TryDecode(payload, into, out uint tick, out int count));
		Assert.Equal(900u, tick);
		Assert.Equal(2, count);

		for (int i = 0; i < count; i++)
		{
			Assert.Equal(players[i].PeerId, into[i].PeerId);
			Assert.Equal(players[i].LastInputTick, into[i].LastInputTick);
			Assert.Equal(players[i].StateId, into[i].StateId);
			Assert.Equal(players[i].InputBufferDepth, into[i].InputBufferDepth);
			Assert.Equal(players[i].Health, into[i].Health);
			Assert.Equal(players[i].Ammo, into[i].Ammo);
			Assert.Equal(players[i].WeaponFlags, into[i].WeaponFlags);
			Assert.Equal(DrumBuild, into[i].Build);
			Assert.Equal(400, into[i].Reserve);
			Assert.Equal(72, into[i].PistolReserve);
			Assert.Equal(4, into[i].Grenades);
			AssertArmour(players[i].Armour, into[i].Armour);
			Assert.Equal(players[i].Rig, into[i].Rig);
			Assert.Equal(new StaminaState(31_337, 17), into[i].Stamina);
			Assert.Equal(2, into[i].EquippedSlot);
			Assert.True(into[i].IsReloading);
			Assert.True(into[i].IsAlive);
			Assert.Equal(FireMode.Auto, Sim.WeaponFlags.ModeOf(into[i].WeaponFlags));
			Assert.True((players[i].Position - into[i].Position).Length() < 0.01f);
			Assert.True((players[i].Velocity - into[i].Velocity).Length() < 0.01f);
			Assert.InRange(into[i].Yaw - players[i].Yaw, -1e-4f, 1e-4f);
			Assert.InRange(into[i].Pitch - players[i].Pitch, -1e-4f, 1e-4f);
		}
	}

	[Fact]
	public void RoundTrip_HandlesAnEmptyRoster()
	{
		byte[] payload = SnapshotCodec.Encode(12, ReadOnlySpan<PlayerSnapshot>.Empty);
		Assert.True(SnapshotCodec.TryDecode(payload, new PlayerSnapshot[4], out uint tick, out int count));
		Assert.Equal(12u, tick);
		Assert.Equal(0, count);
	}

	[Fact]
	public void Decode_RejectsAnOversizedPlayerCount()
	{
		var payload = new byte[SnapshotCodec.MaxPayloadBytes];
		payload[4] = 255;
		Assert.False(SnapshotCodec.TryDecode(payload, new PlayerSnapshot[SnapshotCodec.MaxPlayers], out _, out _));
	}

	[Fact]
	public void Decode_RejectsATruncatedPayload()
	{
		byte[] payload = SnapshotCodec.Encode(1, new[] { Sample(1), Sample(2) });
		Assert.False(SnapshotCodec.TryDecode(payload.AsSpan(0, payload.Length - 5), new PlayerSnapshot[4], out _, out _));
	}

	// ---- the kit's fields at their limits ----------------------------------------

	[Fact]
	public void TwoDrums_AreFourHundredRounds_AndTheRecordSaysThem()
	{
		var kit = ArmourLayers.Wear(new LoadoutSelection { Build = DrumBuild, Rig = Rig.Of(2, 0, 0, drums: true) },
			BodyArmourTier.Light);
		Assert.True(Loadout.IsValid(kit, Parts));
		Assert.Equal(400, Loadout.PrimaryReserve(kit, Parts));

		foreach (int reserve in new[] { 0, 1, 200, 399, 400, 511, 512, KitFlags.MaxReserve })
		{
			Assert.Equal(reserve, RoundTrip(new PlayerSnapshot { Build = DrumBuild, Reserve = (ushort)reserve }).Reserve);
		}

		Assert.Equal(1023, KitFlags.MaxReserve);
		Assert.Equal(KitFlags.MaxReserve, RoundTrip(new PlayerSnapshot { Reserve = ushort.MaxValue }).Reserve);
	}

	[Fact]
	public void TenPistolMagazines_Are120Rounds_AndTheRecordSaysThem()
	{
		var kit = new LoadoutSelection { Rig = Rig.Of(0, 0, Rig.Slots) };
		Assert.Equal(120, Loadout.PistolReserve(kit));

		foreach (int rounds in new[] { 0, 1, 12, 24, 119, 120, KitFlags.MaxPistolReserve })
		{
			Assert.Equal(rounds, RoundTrip(new PlayerSnapshot { PistolReserve = (byte)rounds }).PistolReserve);
		}

		Assert.Equal(127, KitFlags.MaxPistolReserve);
		Assert.Equal(KitFlags.MaxPistolReserve, RoundTrip(new PlayerSnapshot { PistolReserve = byte.MaxValue }).PistolReserve);
	}

	[Fact]
	public void TheGrenades_AreThreeBits_AndARigsFourFit()
	{
		for (int grenades = 0; grenades <= KitFlags.MaxGrenades; grenades++)
		{
			Assert.Equal(grenades, RoundTrip(new PlayerSnapshot { Grenades = (byte)grenades }).Grenades);
		}

		Assert.True(Rig.MaxGrenades <= KitFlags.MaxGrenades);
		Assert.Equal(KitFlags.MaxGrenades, RoundTrip(new PlayerSnapshot { Grenades = byte.MaxValue }).Grenades);
	}

	[Fact]
	public void TheSparesThreeFields_NeverReachIntoEachOther()
	{
		Assert.Equal(24 - 4, 10 + 7 + 3);
		foreach (int reserve in new[] { 0, 1, 400, KitFlags.MaxReserve })
		{
			foreach (int pistol in new[] { 0, 1, 120, KitFlags.MaxPistolReserve })
			{
				foreach (int grenades in new[] { 0, 1, 4, KitFlags.MaxGrenades })
				{
					uint spares = KitFlags.PackSpares(reserve, pistol, grenades);
					Assert.Equal(reserve, KitFlags.Reserve(spares));
					Assert.Equal(pistol, KitFlags.PistolReserve(spares));
					Assert.Equal(grenades, KitFlags.Grenades(spares));
					Assert.True(spares < (1u << 20));
				}
			}
		}

		// Clamped to their fields rather than spilling into each other.
		uint over = KitFlags.PackSpares(100_000, 1_000, 99);
		Assert.Equal(KitFlags.MaxReserve, KitFlags.Reserve(over));
		Assert.Equal(KitFlags.MaxPistolReserve, KitFlags.PistolReserve(over));
		Assert.Equal(KitFlags.MaxGrenades, KitFlags.Grenades(over));
		uint under = KitFlags.PackSpares(-1, -5, -2);
		Assert.Equal(0u, under);
	}

	[Fact]
	public void TheHeavyVest_And_TheHeavyHelmet_TravelWhole()
	{
		ArmourSet heavy = ArmourSet.Full(BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.None);
		Assert.Equal(100, heavy.Vest.Points);
		Assert.Equal(60, heavy.Helmet.Points);
		for (int vest = 0; vest <= 100; vest++)
		{
			for (int helmet = 0; helmet <= 60; helmet += 3)
			{
				ArmourSet worn = heavy;
				worn.Vest.Points = vest;
				worn.Helmet.Points = helmet;
				ArmourSet read = RoundTrip(new PlayerSnapshot { Armour = worn }).Armour;
				Assert.Equal(vest, read.Vest.Points);
				Assert.Equal(helmet, read.Helmet.Points);
				Assert.Equal(BodyArmourTier.Heavy, read.Vest.Tier);
				Assert.Equal(BodyArmourTier.Heavy, read.Helmet.Tier);
			}
		}

		Assert.True(KitFlags.MaxVestPoints >= 100);
		Assert.True(KitFlags.MaxHelmetPoints >= 60);
	}

	[Fact]
	public void EveryTierAndModuleCombination_RoundTrips()
	{
		for (int helmet = 0; helmet <= 3; helmet++)
		{
			for (int vest = 0; vest <= 3; vest++)
			{
				for (int modules = 0; modules <= (int)ArmourModules.All; modules++)
				{
					ArmourSet set = ArmourSet.Full((BodyArmourTier)helmet, (BodyArmourTier)vest, (ArmourModules)modules);
					AssertArmour(set, RoundTrip(new PlayerSnapshot { Armour = set }).Armour);

					byte tiers = KitFlags.PackTiers((BodyArmourTier)helmet, (BodyArmourTier)vest, (ArmourModules)modules);
					Assert.Equal((BodyArmourTier)helmet, KitFlags.Helmet(tiers));
					Assert.Equal((BodyArmourTier)vest, KitFlags.Vest(tiers));
					Assert.Equal((ArmourModules)modules, KitFlags.Modules(tiers));
				}
			}
		}
	}

	/// <summary>
	/// A module's points are a level of seven (D32 (a): only the server applies damage): none
	/// and full exactly, anything between never none and never full, and within a seventh.
	/// </summary>
	[Fact]
	public void AModulesPoints_AreSevenths_ExactAtNoneAndFull()
	{
		foreach (int full in new[] { 20, 30, 40 })
		{
			for (int points = 0; points <= full; points++)
			{
				int level = KitFlags.ModuleLevel(points, full);
				int read = KitFlags.ModulePoints(level, full);
				Assert.InRange(level, 0, KitFlags.ModuleLevels);
				Assert.Equal(points == 0, level == 0);
				Assert.Equal(points == full, level == KitFlags.ModuleLevels);
				Assert.Equal(points == 0, read == 0);
				Assert.Equal(points == full, read == full);
				Assert.InRange(Math.Abs(read - points), 0, (full / KitFlags.ModuleLevels) + 1);
			}

			for (int points = 1; points < full; points++)
			{
				Assert.True(KitFlags.ModuleLevel(points, full) <= KitFlags.ModuleLevel(points + 1, full));
			}
		}

		// Each module in its own three bits: wearing one down leaves the others as they were.
		ArmourSet all = ArmourSet.Full(BodyArmourTier.None, BodyArmourTier.None, ArmourModules.All);
		all.Arms.Points = 0;
		all.Legs.Points = 13;
		ArmourSet read2 = RoundTrip(new PlayerSnapshot { Armour = all }).Armour;
		Assert.Equal(20, read2.Neck.Points);
		Assert.Equal(0, read2.Arms.Points);
		Assert.Equal(20, read2.Groin.Points);
		Assert.InRange(read2.Legs.Points, 1, 39);
		Assert.Equal(BodyArmourTier.Light, read2.Arms.Tier);
	}

	[Fact]
	public void EveryValidBuild_RoundTrips_WithItsPlatformInTheWeaponByte()
	{
		int builds = 0;
		foreach (PrimaryBuild build in AllBuilds())
		{
			if (!PrimaryBuild.IsValid(build, Parts))
			{
				continue;
			}

			builds++;
			PlayerSnapshot read = RoundTrip(new PlayerSnapshot
			{
				// A weapon byte that names the wrong platform: the codec writes the build's.
				WeaponFlags = Sim.WeaponFlags.Pack(1, false, Team.GroundForce, Platform.Pump),
				Build = build,
			});
			Assert.Equal(build, read.Build);
			Assert.Equal(build.Platform, Sim.WeaponFlags.PlatformOf(read.WeaponFlags));
			Assert.Equal(1, read.EquippedSlot);
		}

		// 4 receivers × 3 barrels × 3 stocks × 4 optics × 3 magazines × 2 modes, the pump's
		// 2 × 3 × 2 × 2 less the compact barrel over the full tube, and none.
		Assert.Equal((4 * 3 * 3 * 4 * 3 * 2) + (2 * 3 * 2 * 2) - (2 * 2) + 1, builds);
	}

	[Fact]
	public void TheBuildWord_ReservesTheBipodsBit_AndLeavesThePlatformToTheWeaponByte()
	{
		ushort rifle = KitFlags.PackBuild(PrimaryBuild.Rifle(3, 2, 2, 3, 2, FireMode.Semi));
		Assert.Equal(0, rifle & (1 << 10));
		Assert.Equal(0, rifle & 0xF000);
		Assert.NotEqual(0, KitFlags.PackBuild(PrimaryBuild.Default) & (1 << 11));
		Assert.Equal(0, KitFlags.PackBuild(PrimaryBuild.Hesh) & 0xFFE0);
		Assert.Equal(0, KitFlags.PackBuild(PrimaryBuild.None));
	}

	[Fact]
	public void EveryRig_RoundTrips()
	{
		var random = new Random(120);
		for (int i = 0; i < 2_000; i++)
		{
			var rig = new Rig((uint)random.Next(1 << 20));
			Assert.Equal(rig, RoundTrip(new PlayerSnapshot { Rig = rig }).Rig);
		}

		Assert.Equal(Rig.Default, RoundTrip(new PlayerSnapshot { Rig = Rig.Default }).Rig);
		Assert.Equal(new Rig(Rig.Mask), RoundTrip(new PlayerSnapshot { Rig = new Rig(Rig.Mask) }).Rig);
	}

	// ---- hostile bytes -----------------------------------------------------------

	[Fact]
	public void AnyBytes_DecodeWithinTheirFields_ToAKitSanitizeMakesWearable()
	{
		var random = new Random(4242);
		var record = new byte[SnapshotCodec.PayloadBytes(1)];
		var into = new PlayerSnapshot[1];
		for (int i = 0; i < 20_000; i++)
		{
			random.NextBytes(record);
			record[4] = 1;
			Assert.True(SnapshotCodec.TryDecode(record, into, out _, out _));
			PlayerSnapshot p = into[0];

			Assert.InRange(p.Reserve, 0, KitFlags.MaxReserve);
			Assert.InRange(p.PistolReserve, 0, KitFlags.MaxPistolReserve);
			Assert.InRange(p.Grenades, 0, KitFlags.MaxGrenades);
			for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
			{
				BodyArmourState piece = p.Armour[region];
				Assert.InRange(piece.Points, 0, Math.Max(BodyArmour.MaxPoints(region, piece.Tier), 0));
			}

			Assert.Equal(p.Build.Platform, Sim.WeaponFlags.PlatformOf(p.WeaponFlags));
			Assert.InRange(p.EquippedSlot, 0, SimConfig.WeaponSlots - 1);
			Assert.InRange(p.Stamina.Amount, 0, Stamina.Full);
			Assert.InRange(p.Stamina.Rested, 0, Stamina.RestDelayTicks);

			LoadoutSelection kit = Loadout.Sanitize(new LoadoutSelection
			{
				Build = p.Build,
				Helmet = p.Armour.Helmet.Tier,
				Armour = p.Armour.Vest.Tier,
				Modules = p.Armour.Modules,
				Rig = p.Rig,
			}, Parts);
			Assert.Equal(KitRefusal.None, Loadout.Check(kit, Parts));
		}
	}

	[Fact]
	public void EightPlayersAtThirtyHertz_FitTheBandwidthBudget()
	{
		// docs/NETCODE.md §7: downstream per client should stay well inside 25 KB/s with the
		// units beside it; record v3 adds 2.4 KB/s at eight players (D33 (a)), and record v4's
		// stamina meter 0.72 KB/s (docs/ARMOUR_LAYERS.md §7).
		int bytesPerSecond = SnapshotCodec.PayloadBytes(8) * SimConfig.SnapshotRate;
		Assert.InRange(bytesPerSecond, 0, 15_000);
		Assert.Equal(10 * 8 * SimConfig.SnapshotRate,
			((5 + (8 * 42)) * SimConfig.SnapshotRate) - ((5 + (8 * 32)) * SimConfig.SnapshotRate));
		Assert.Equal(3 * 8 * SimConfig.SnapshotRate, bytesPerSecond - ((5 + (8 * 42)) * SimConfig.SnapshotRate));
		Assert.Equal(720, 3 * 8 * SimConfig.SnapshotRate);
	}

	// ---- the stamina meter (docs/ARMOUR_LAYERS.md §7) ------------------------------------

	/// <summary>
	/// The meter is whole on the wire: what is left as a uint16, every value from empty to full,
	/// and its rest in ticks, 0 to 60 — the owning client is corrected to exactly the server's,
	/// so a replayed sprint starts and ends on the tick the server's did.
	/// </summary>
	[Fact]
	public void TheStaminaMeter_RoundTripsWhole_AtEveryAmountAndRest()
	{
		foreach (int amount in new[] { 0, 1, 99, 100, Stamina.MinToStart - 1, Stamina.MinToStart, 59_999, Stamina.Full })
		{
			for (int rested = 0; rested <= Stamina.RestDelayTicks; rested++)
			{
				var meter = new StaminaState(amount, rested);
				Assert.Equal(meter, RoundTrip(new PlayerSnapshot { Stamina = meter }).Stamina);
			}
		}

		Assert.Equal(StaminaState.Full, RoundTrip(new PlayerSnapshot { Stamina = StaminaState.Full }).Stamina);
		Assert.Equal(60, Stamina.RestDelayTicks);
		Assert.True(Stamina.RestDelayTicks <= SnapshotCodec.StaminaRestMask);
		Assert.True(Stamina.Full <= ushort.MaxValue);
	}

	/// <summary>
	/// The last three bytes of a record are the meter: amount low byte first, then the rest with
	/// the top two bits written clear.
	/// </summary>
	[Fact]
	public void TheStaminaMeter_IsTheRecordsLastThreeBytes()
	{
		byte[] payload = SnapshotCodec.Encode(1, new[] { new PlayerSnapshot { PeerId = 7, Stamina = new StaminaState(0x1234, 45) } });
		int at = SnapshotCodec.PayloadBytes(1) - 3;
		Assert.Equal(0x34, payload[at]);
		Assert.Equal(0x12, payload[at + 1]);
		Assert.Equal(45, payload[at + 2]);
	}

	/// <summary>
	/// A hostile record cannot hand a client more than a full meter or a longer rest than the
	/// rule has: any amount past 60 000 reads as full, and the rest's top bits are dropped and
	/// what is left held to 60.
	/// </summary>
	[Theory]
	[InlineData(0xFF, 0xFF, 0xFF, Stamina.Full, Stamina.RestDelayTicks)]
	[InlineData(0x61, 0xEA, 0xC0, Stamina.Full, 0)]     // 60 001, the reserved bits only
	[InlineData(0x60, 0xEA, 0x3F, Stamina.Full, Stamina.RestDelayTicks)] // 60 000, a rest of 63
	[InlineData(0x00, 0x00, 0x7B, 0, 59)]             // the reserved bits dropped
	public void AHostileMeter_ReadsAsOneTheRulesAllow(byte low, byte high, byte rest, int amount, int rested)
	{
		byte[] payload = SnapshotCodec.Encode(1, new[] { new PlayerSnapshot { PeerId = 7 } });
		int at = SnapshotCodec.PayloadBytes(1) - 3;
		payload[at] = low;
		payload[at + 1] = high;
		payload[at + 2] = rest;
		var into = new PlayerSnapshot[1];
		Assert.True(SnapshotCodec.TryDecode(payload, into, out _, out _));
		Assert.Equal(new StaminaState(amount, rested), into[0].Stamina);
	}

	// ---- helpers -----------------------------------------------------------------

	internal static IEnumerable<PrimaryBuild> AllBuilds()
	{
		yield return PrimaryBuild.None;
		for (byte receiver = 0; receiver < 4; receiver++)
		{
			for (byte barrel = 0; barrel < 3; barrel++)
			{
				for (byte stock = 0; stock < 3; stock++)
				{
					for (byte optic = 0; optic < 4; optic++)
					{
						for (byte magazine = 0; magazine < 3; magazine++)
						{
							yield return PrimaryBuild.Rifle(receiver, barrel, stock, optic, magazine, FireMode.Semi);
							yield return PrimaryBuild.Rifle(receiver, barrel, stock, optic, magazine, FireMode.Auto);
						}
					}
				}
			}
		}

		for (byte receiver = 0; receiver < 2; receiver++)
		{
			for (byte barrel = 0; barrel < 3; barrel++)
			{
				for (byte stock = 0; stock < 2; stock++)
				{
					for (byte tube = 0; tube < 2; tube++)
					{
						yield return PrimaryBuild.Pump(receiver, barrel, stock, tube);
					}
				}
			}
		}
	}

	private static PlayerSnapshot RoundTrip(PlayerSnapshot player)
	{
		player.PeerId = 7;
		byte[] payload = SnapshotCodec.Encode(1, new[] { player });
		var into = new PlayerSnapshot[1];
		Assert.True(SnapshotCodec.TryDecode(payload, into, out _, out int count));
		Assert.Equal(1, count);
		return into[0];
	}

	private static void AssertArmour(in ArmourSet expected, in ArmourSet actual)
	{
		for (var region = HitRegion.Head; region <= HitRegion.Legs; region++)
		{
			Assert.Equal(expected[region].Tier, actual[region].Tier);
			Assert.Equal(expected[region].Points, actual[region].Points);
		}
	}
}
