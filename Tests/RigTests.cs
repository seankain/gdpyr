using System;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The chest rig (docs/LOADOUT_V2.md §4.3, LR-D11–LR-D13, #115): any slot takes any one
/// item, a drum takes a chest pair, at most four grenades; spares follow the build; a
/// fixed consumption order.
/// </summary>
public class RigTests
{
	private const RigItem E = RigItem.Empty;
	private const RigItem P = RigItem.Primary;
	private const RigItem M = RigItem.Pistol;
	private const RigItem G = RigItem.Grenade;

	private static readonly PrimaryBuild Rifle = PrimaryBuild.Default;
	private static readonly PrimaryBuild Pump = PrimaryBuild.DefaultPump;

	private static readonly PrimaryBuild Drum = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
		PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);

	private static readonly PrimaryBuild Battle = PrimaryBuild.Rifle(PrimaryBuild.Receiver308,
		PrimaryBuild.BarrelStandard, PrimaryBuild.StockTelescoping, PrimaryBuild.OpticMedium,
		PrimaryBuild.MagazineExtended);

	[Fact]
	public void TenSlots_FourOnTheChest_SixOnTheCummerbund()
	{
		Assert.Equal(10, Rig.Slots);
		Assert.Equal(Rig.ChestSlots + Rig.CummerbundSlots, Rig.Slots);
		Assert.Equal(new[] { "C1", "C2", "C3", "C4", "W1", "W2", "W3", "W4", "W5", "W6" },
			Array.ConvertAll(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, Rig.SlotName));
		Assert.Equal(Rig.C2, Rig.PairOf(Rig.C1));
		Assert.Equal(Rig.C1, Rig.PairOf(Rig.C2));
		Assert.Equal(Rig.C4, Rig.PairOf(Rig.C3));
		Assert.Equal(-1, Rig.PairOf(Rig.W1));
		Assert.Equal(20, 2 * Rig.Slots);
		Assert.Equal(0xFFFFFu, Rig.Mask);
	}

	[Fact]
	public void TheDefaultRig_IsFiveMagazinesThreeGrenadesAndTwoPistolMagazines()
	{
		Assert.Equal(Rig.Of(P, P, P, P, P, G, G, G, M, M), Rig.Default);
		RigCounts counts = Rig.Counts(Rig.Default, Rifle);
		Assert.Equal(5, counts.Primary);
		Assert.Equal(2, counts.Pistol);
		Assert.Equal(3, counts.Grenades);
		Assert.True(Rig.Fits(Rig.Default, Rifle));
	}

	[Theory]
	[InlineData(RigItem.Primary)]
	[InlineData(RigItem.Pistol)]
	[InlineData(RigItem.Grenade)]
	public void AnySlot_TakesAnyOneItem(RigItem item)
	{
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			var rig = Rig.Empty;
			rig[slot] = item;
			Assert.Equal(item, rig[slot]);
			Assert.Equal(1, rig.Count(item));
			Assert.True(Rig.Fits(rig, Rifle), $"{item} in {Rig.SlotName(slot)}");
			Assert.True(Rig.Fits(rig, Pump), $"{item} in {Rig.SlotName(slot)}");
		}
	}

	[Fact]
	public void TenOfAnySpare_Fit()
	{
		Rig magazines = Rig.Of(P, P, P, P, P, P, P, P, P, P);
		Assert.True(Rig.Fits(magazines, Rifle));
		Assert.Equal(10, Rig.Counts(magazines, Rifle).Primary);
		Assert.Equal(10, Rig.Counts(magazines, Pump).Primary);
		Assert.True(Rig.Fits(Rig.Of(M, M, M, M, M, M, M, M, M, M), Rifle));
	}

	[Theory]
	[InlineData(new[] { P, P, E, E }, true, 1)]
	[InlineData(new[] { E, E, P, P }, true, 1)]
	[InlineData(new[] { P, P, P, P }, true, 2)]
	[InlineData(new[] { P, E, E, E }, false, 0)]
	[InlineData(new[] { E, P, P, E }, false, 0)] // C2+C3: side by side, but not a pair
	public void ADrum_TakesAChestPair(RigItem[] chest, bool fits, int drums)
	{
		Rig rig = Rig.Of(chest);
		Assert.Equal(fits ? RigFault.None : RigFault.DrumOutsideChestPair, Rig.Check(rig, Drum));
		Assert.Equal(drums, Rig.Counts(rig, Drum).Primary);
	}

	[Fact]
	public void ADrum_OnTheCummerbund_IsRefused_AndThereAreAtMostTwo()
	{
		Assert.Equal(RigFault.DrumOutsideChestPair, Rig.Check(Rig.Of(E, E, E, E, P, P), Drum));
		Rig full = Rig.Of(P, P, P, P, M, M, G, G, G, G);
		Assert.True(Rig.Fits(full, Drum));
		Assert.Equal(Rig.MaxDrums, Rig.Counts(full, Drum).Primary);
	}

	[Fact]
	public void FourGrenades_Fit_AndAFifthIsRefused()
	{
		Assert.True(Rig.Fits(Rig.Of(E, E, E, E, G, G, G, G), Rifle));
		Assert.Equal(RigFault.TooManyGrenades, Rig.Check(Rig.Of(G, E, E, E, G, G, G, G), Rifle));
		Assert.Equal(RigFault.TooManyGrenades, Rig.Check(Rig.Of(G, G, G, G, G, G, G, G, G, G), PrimaryBuild.None));
	}

	[Fact]
	public void NoPrimary_CarriesNoSpares()
	{
		Assert.Equal(RigFault.PrimaryWithoutPrimary, Rig.Check(Rig.Default, PrimaryBuild.None));
		Assert.True(Rig.Fits(Rig.Of(E, E, E, E, E, G, G, G, M, M), PrimaryBuild.None));
		Assert.Equal(0, Rig.Counts(Rig.Default, PrimaryBuild.None).Primary);
	}

	// ---- spares follow the build (LR-D12) --------------------------------------------

	[Fact]
	public void From556Thirty_To308Twenty_ConvertsInPlace()
	{
		Rig rig = Rig.Convert(Rig.Default, Rifle, Battle, out int emptied);
		Assert.Equal(Rig.Default, rig);
		Assert.Equal(0, emptied);
		Assert.Equal(5, Rig.Counts(rig, Battle).Primary);
	}

	[Fact]
	public void FromThirty_ToADrum_PairsTheChest_AndEmptiesTheRest_WithACount()
	{
		Rig rig = Rig.Convert(Rig.Default, Rifle, Drum, out int emptied);
		Assert.Equal(Rig.Of(P, P, P, P, E, G, G, G, M, M), rig);
		Assert.Equal(1, emptied);
		Assert.True(Rig.Fits(rig, Drum));
		Assert.Equal(2, Rig.Counts(rig, Drum).Primary);
	}

	[Fact]
	public void ToADrum_ASpareWhosePartnerIsTaken_IsEmptied_AndOneBesideAnEmptySlotGrowsIntoIt()
	{
		Rig rig = Rig.Convert(Rig.Of(P, G, P, E, P, P), Rifle, Drum, out int emptied);
		Assert.Equal(Rig.Of(E, G, P, P, E, E), rig);
		Assert.Equal(3, emptied);
		Assert.True(Rig.Fits(rig, Drum));
	}

	[Fact]
	public void FromADrum_EachDrumIsTwoMagazines()
	{
		Rig drums = Rig.Of(P, P, P, P, M, M, G, G);
		Rig rig = Rig.Convert(drums, Drum, Rifle, out int emptied);
		Assert.Equal(drums, rig);
		Assert.Equal(0, emptied);
		Assert.Equal(4, Rig.Counts(rig, Rifle).Primary);
	}

	[Fact]
	public void FromRifle_ToPump_MagazinesBecomeShellCarriers()
	{
		Rig rig = Rig.Convert(Rig.Default, Rifle, Pump, out int emptied);
		Assert.Equal(Rig.Default, rig);
		Assert.Equal(0, emptied);
		Assert.Equal(5, Rig.Counts(rig, Pump).Primary);
	}

	[Fact]
	public void ToNoPrimary_EverySpareIsEmptied()
	{
		Rig rig = Rig.Convert(Rig.Default, Rifle, PrimaryBuild.None, out int emptied);
		Assert.Equal(Rig.Of(E, E, E, E, E, G, G, G, M, M), rig);
		Assert.Equal(5, emptied);

		Rig.Convert(Rig.Of(P, P, P, P), Drum, PrimaryBuild.None, out int drums);
		Assert.Equal(2, drums);
	}

	[Fact]
	public void AConvertedRig_AlwaysFitsItsBuild()
	{
		PrimaryBuild[] builds = { PrimaryBuild.None, Rifle, Drum, Battle, Pump };
		var random = new Random(115);
		for (int i = 0; i < 5000; i++)
		{
			// Any rig that fits the old build, so that what Convert sees is one a kit could have.
			PrimaryBuild from = builds[random.Next(builds.Length)];
			PrimaryBuild to = builds[random.Next(builds.Length)];
			Rig rig = Rig.Sanitize(new Rig((uint)random.Next()), from);
			Rig converted = Rig.Convert(rig, from, to, out int emptied);
			Assert.True(Rig.Fits(converted, to), $"{rig} {from} → {converted} {to}");
			Assert.InRange(emptied, 0, Rig.Slots);
			Assert.Equal(rig.Count(RigItem.Grenade), converted.Count(RigItem.Grenade));
			Assert.Equal(rig.Count(RigItem.Pistol), converted.Count(RigItem.Pistol));
		}
	}

	[Fact]
	public void HostileBits_AreTrimmedToARigThatFits_AndAFittingRigIsLeftAlone()
	{
		PrimaryBuild[] builds = { PrimaryBuild.None, Rifle, Drum, Pump };
		var random = new Random(1150);
		for (int i = 0; i < 20_000; i++)
		{
			var rig = new Rig((uint)random.Next() | ((uint)random.Next() << 16));
			Assert.Equal(0u, rig.Bits & ~Rig.Mask);
			foreach (PrimaryBuild build in builds)
			{
				Rig sane = Rig.Sanitize(rig, build);
				Assert.True(Rig.Fits(sane, build), $"{rig} → {sane}");
				Assert.Equal(sane, Rig.Sanitize(sane, build));
				Assert.Equal(Rig.Fits(rig, build), sane == rig);
			}
		}
	}

	// ---- the consumption order (§4.3) ------------------------------------------------

	[Fact]
	public void Spares_AreSpentChestLeftToRight_ThenTheCummerbund()
	{
		// Two of five magazines used, one of two pistol magazines, one of three grenades.
		ushort spent = Rig.Spent(Rig.Default, Rifle, primaryLeft: 3, pistolLeft: 1, grenadesLeft: 2);
		Assert.Equal(Bits(Rig.C1, Rig.C2, Rig.W5, Rig.W2), spent);

		// All five: the chest, then W1.
		Assert.Equal(Bits(Rig.C1, Rig.C2, Rig.C3, Rig.C4, Rig.W1), Rig.Spent(Rig.Default, Rifle, 0, 2, 3));
		Assert.Equal(0, Rig.Spent(Rig.Default, Rifle, 5, 2, 3));
	}

	[Fact]
	public void ADrum_IsSpentInBothItsSlots()
	{
		Rig rig = Rig.Of(P, P, P, P);
		Assert.Equal(Bits(Rig.C1, Rig.C2), Rig.Spent(rig, Drum, primaryLeft: 1, 0, 0));
		Assert.Equal(Bits(Rig.C1, Rig.C2, Rig.C3, Rig.C4), Rig.Spent(rig, Drum, primaryLeft: 0, 0, 0));
	}

	[Fact]
	public void TheOrder_IsFixed_SoTheSameCountsSpendTheSameSlots()
	{
		Rig rig = Rig.Of(M, P, G, P, P, M, G, P, E, P);
		for (int left = 0; left <= 5; left++)
		{
			Assert.Equal(Rig.Spent(rig, Rifle, left, 1, 1), Rig.Spent(rig, Rifle, left, 1, 1));
		}

		Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, Rig.ConsumptionOrder.ToArray());
		Assert.Equal(Bits(Rig.C2, Rig.C4, Rig.C1, Rig.C3), Rig.Spent(rig, Rifle, 3, 1, 1));
	}

	[Fact]
	public void WherePrimarySparesSit_DoesNotChangeTheReloadWeightOrRounds()
	{
		// LR-D13 as signed off: placement is cosmetic. Five magazines on the chest and W1,
		// all on the cummerbund, or mixed.
		Rig[] rigs =
		{
			Rig.Of(P, P, P, P, P, G, G, G, M, M),
			Rig.Of(G, G, G, M, P, P, P, P, P, M),
			Rig.Of(P, G, P, M, G, P, G, P, M, P),
		};

		PrimaryParts parts = PrimaryParts.Plan;
		int reload = PrimaryBuild.Stats(Rifle, parts).Weapon.ReloadTicks;
		foreach (Rig rig in rigs)
		{
			LoadoutSelection kit = Loadout.DefaultKit;
			kit.Rig = rig;
			Assert.True(Loadout.IsValid(kit, parts));
			Assert.Equal(reload, PrimaryBuild.Stats(kit.Build, parts).Weapon.ReloadTicks);
			Assert.Equal(Loadout.WeightKg(Loadout.DefaultKit, parts), Loadout.WeightKg(kit, parts));
			Assert.Equal(150, Loadout.PrimaryReserve(kit, parts));
			Assert.Equal(24, Loadout.PistolReserve(kit));
		}
	}

	[Fact]
	public void ARig_IsAValue()
	{
		Rig a = Rig.Default;
		Rig b = a;
		b[Rig.W6] = RigItem.Grenade;
		Assert.NotEqual(a, b);
		Assert.Equal(RigItem.Pistol, a[Rig.W6]);
		Assert.Equal(Rig.Default.GetHashCode(), Rig.Of(P, P, P, P, P, G, G, G, M, M).GetHashCode());
		Assert.Equal(RigItem.Empty, a[Rig.Slots]);
		Assert.Equal("▣▣▣▣|▣◆◆◆▪▪", Rig.Default.ToString());
	}

	private static ushort Bits(params int[] slots)
	{
		int bits = 0;
		foreach (int slot in slots)
		{
			bits |= 1 << slot;
		}

		return (ushort)bits;
	}
}
