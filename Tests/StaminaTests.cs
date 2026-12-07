using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The stamina meter (Scripts/Sim/Stamina.cs, docs/ARMOUR_LAYERS.md §3): a sprint drains it at a
/// rate graded by the armour layer and the weight of the rest of the kit, a slide holds it,
/// anything else refills it after a second's rest; a sprint needs a fifth of it to start and
/// ends when it is empty. And a kit's <see cref="Mobility"/>, which carries the layer's factors
/// and the drain to the character.
/// </summary>
public class StaminaTests
{
	private const float Reference = 9.8f;

	[Fact]
	public void TheMeter_IsSixtyThousand_TenSecondsOfReferenceSprint()
	{
		Assert.Equal(60_000, Stamina.Full);
		Assert.Equal(100, Stamina.BaseDrainPerTick);
		Assert.Equal(600, Stamina.SprintTicks(Stamina.Full, Stamina.BaseDrainPerTick));
		Assert.Equal(60, SimConfig.TickRate);
		Assert.Equal(SimConfig.TickRate, Stamina.RestDelayTicks);
		Assert.Equal(12_000, Stamina.MinToStart);
		Assert.Equal(250, Stamina.RegenPerTick);
	}

	// ---- the drain's gradient (§3.2) -----------------------------------------------------

	[Theory]
	[InlineData(9.8f, 1.00f)]
	[InlineData(10.8f, 1.04f)]
	[InlineData(8.8f, 0.96f)]
	[InlineData(19.8f, 1.40f)]
	[InlineData(2.0f, 0.688f)]
	[InlineData(-1.0f, 0.60f)]   // the floor
	[InlineData(0.0f, 0.608f)]
	[InlineData(34.8f, 2.00f)]   // the ceiling
	[InlineData(100f, 2.00f)]
	public void TheLoadFactor_IsFourPercentAKilogram_Between060And200(float equipmentKg, float factor)
	{
		Assert.Equal(factor, Stamina.LoadFactor(equipmentKg, Reference), 4);
	}

	/// <summary>
	/// The drain a tick, rounded: the reference 100 × the layer's factor × the equipment's.
	/// The default kit's equipment is 9.8 kg; a stripped kit's 2.0; a juggernaut's 15.4; the
	/// v1 launcher with nine shells 17.9.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, 9.8f, 70)]
	[InlineData(BodyArmourTier.Medium, 9.8f, 100)]
	[InlineData(BodyArmourTier.Heavy, 9.8f, 160)]
	[InlineData(BodyArmourTier.Light, 2.0f, 48)]
	[InlineData(BodyArmourTier.Heavy, 15.4f, 196)]
	[InlineData(BodyArmourTier.Heavy, 17.9f, 212)]
	[InlineData(BodyArmourTier.Medium, 8.9f, 96)]
	[InlineData(BodyArmourTier.Medium, 12.95f, 113)]
	[InlineData(BodyArmourTier.Light, 8.9f, 67)]
	[InlineData(BodyArmourTier.Heavy, 1000f, 320)]
	[InlineData(BodyArmourTier.Light, -1000f, 42)]
	public void TheDrain_IsTheLayersFactorTimesTheEquipments(BodyArmourTier layer, float equipmentKg, int drain)
	{
		Assert.Equal(drain, Stamina.DrainPerTick(layer, equipmentKg, Reference));
	}

	[Fact]
	public void TheDrain_RisesOnAGradient_WithTheLayerAndWithTheLoad()
	{
		for (float kg = 0f; kg <= 40f; kg += 0.5f)
		{
			int light = Stamina.DrainPerTick(BodyArmourTier.Light, kg, Reference);
			int medium = Stamina.DrainPerTick(BodyArmourTier.Medium, kg, Reference);
			int heavy = Stamina.DrainPerTick(BodyArmourTier.Heavy, kg, Reference);
			Assert.True(light < medium && medium < heavy, $"{kg} kg: {light} {medium} {heavy}");

			foreach (BodyArmourTier layer in ArmourLayers.All)
			{
				Assert.True(Stamina.DrainPerTick(layer, kg + 0.5f, Reference) >= Stamina.DrainPerTick(layer, kg, Reference));
			}
		}

		// Inside the factor's range every kilogram drains more, in every layer.
		foreach (BodyArmourTier layer in ArmourLayers.All)
		{
			for (float kg = 0.5f; kg < 34f; kg += 1f)
			{
				Assert.True(Stamina.DrainPerTick(layer, kg + 1f, Reference) > Stamina.DrainPerTick(layer, kg, Reference));
			}
		}
	}

	[Fact]
	public void TheDrain_IsNeverLessThanOne()
	{
		Assert.True(Stamina.DrainPerTick(BodyArmourTier.Light, float.MinValue, Reference) >= 1);
		Assert.Equal(new StaminaState(Stamina.Full - 1, 0), Stamina.Step(StaminaState.Full, StaminaUse.Drain, 0));
		Assert.Equal(new StaminaState(Stamina.Full - 1, 0), Stamina.Step(StaminaState.Full, StaminaUse.Drain, -40));
	}

	// ---- one tick of the meter (§3.1) ----------------------------------------------------

	[Fact]
	public void ASprintTick_Drains_AndStartsTheRestAgain()
	{
		StaminaState after = Stamina.Step(new StaminaState(1000, 37), StaminaUse.Drain, 100);
		Assert.Equal(new StaminaState(900, 0), after);

		// Never below empty.
		Assert.Equal(new StaminaState(0, 0), Stamina.Step(new StaminaState(40, 0), StaminaUse.Drain, 100));
		Assert.Equal(new StaminaState(0, 0), Stamina.Step(new StaminaState(0, 0), StaminaUse.Drain, 100));
	}

	[Fact]
	public void ASlideTick_Holds_AndStartsTheRestAgain()
	{
		Assert.Equal(new StaminaState(5000, 0), Stamina.Step(new StaminaState(5000, Stamina.RestDelayTicks), StaminaUse.Hold, 100));
		Assert.Equal(new StaminaState(0, 0), Stamina.Step(new StaminaState(0, 12), StaminaUse.Hold, 100));
	}

	[Fact]
	public void RestingTicks_RefillAfterASecond_AtTwoHundredAndFiftyATick()
	{
		var meter = new StaminaState(0, 0);
		for (int tick = 1; tick <= Stamina.RestDelayTicks; tick++)
		{
			meter = Stamina.Step(meter, StaminaUse.Rest, 100);
			Assert.Equal(0, meter.Amount);
			Assert.Equal(tick, meter.Rested);
		}

		meter = Stamina.Step(meter, StaminaUse.Rest, 100);
		Assert.Equal(250, meter.Amount);
		Assert.Equal(Stamina.RestDelayTicks, meter.Rested);

		// Empty to full: a second's rest and four seconds of refill.
		meter = new StaminaState(0, 0);
		int ticks = 0;
		while (meter.Amount < Stamina.Full)
		{
			meter = Stamina.Step(meter, StaminaUse.Rest, 100);
			ticks++;
		}

		Assert.Equal(60 + 240, ticks);
		Assert.Equal(StaminaState.Full, meter);
		Assert.Equal(StaminaState.Full, Stamina.Step(meter, StaminaUse.Rest, 100));
	}

	[Fact]
	public void ASprintNeedsAFifth_AndEndsWhenTheMeterIsEmpty()
	{
		Assert.False(Stamina.CanStart(new StaminaState(Stamina.MinToStart - 1, 60)));
		Assert.True(Stamina.CanStart(new StaminaState(Stamina.MinToStart, 0)));
		Assert.True(Stamina.CanStart(StaminaState.Full));
		Assert.True(Stamina.IsSpent(new StaminaState(0, 0)));
		Assert.False(Stamina.IsSpent(new StaminaState(1, 0)));

		// After a spent sprint, the walk back to a fifth: a second's rest and 48 ticks of refill.
		var meter = new StaminaState(0, 0);
		int ticks = 0;
		while (!Stamina.CanStart(meter))
		{
			meter = Stamina.Step(meter, StaminaUse.Rest, 100);
			ticks++;
		}

		Assert.Equal(60 + 48, ticks);
	}

	/// <summary>
	/// A full meter's sprint, tick by tick, on the default kit's equipment: light 14.3 s, medium
	/// 10 s, heavy 6.25 s — what the loadout screen prints from <see cref="Stamina.SprintTicks"/>.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, 858)]
	[InlineData(BodyArmourTier.Medium, 600)]
	[InlineData(BodyArmourTier.Heavy, 375)]
	public void AFullMetersSprint_LastsAsTheScreenSays(BodyArmourTier layer, int ticks)
	{
		int drain = Stamina.DrainPerTick(layer, Reference, Reference);
		StaminaState meter = StaminaState.Full;
		int sprinted = 0;
		while (!Stamina.IsSpent(meter))
		{
			meter = Stamina.Step(meter, StaminaUse.Drain, drain);
			sprinted++;
		}

		Assert.Equal(ticks, sprinted);
		Assert.Equal(ticks, Stamina.SprintTicks(Stamina.Full, drain));
	}

	[Theory]
	[InlineData(0, 100, 0)]
	[InlineData(-5, 100, 0)]
	[InlineData(1, 100, 1)]
	[InlineData(100, 100, 1)]
	[InlineData(101, 100, 2)]
	[InlineData(60_000, 70, 858)]
	[InlineData(500, 0, 500)]
	public void SprintTicks_IsTheTicksToEmpty_RoundedUp(int amount, int drain, int ticks)
	{
		Assert.Equal(ticks, Stamina.SprintTicks(amount, drain));
	}

	// ---- the state ----------------------------------------------------------------------

	[Fact]
	public void TheState_IsHeldToItsRange()
	{
		Assert.Equal(new StaminaState(Stamina.Full, Stamina.RestDelayTicks), new StaminaState(int.MaxValue, int.MaxValue));
		Assert.Equal(new StaminaState(0, 0), new StaminaState(int.MinValue, -3));
		Assert.Equal(new StaminaState(Stamina.Full, Stamina.RestDelayTicks), StaminaState.Full);
		Assert.Equal(1f, StaminaState.Full.Fraction);
		Assert.Equal(0.5f, new StaminaState(30_000, 0).Fraction);
		Assert.Equal(0f, default(StaminaState).Fraction);
		Assert.NotEqual(new StaminaState(100, 1), new StaminaState(100, 2));
		Assert.Equal(new StaminaState(100, 1).GetHashCode(), new StaminaState(100, 1).GetHashCode());
		Assert.Equal("30000/60000 rested 4", new StaminaState(30_000, 4).ToString());
	}

	// ---- a kit's mobility (§4) ----------------------------------------------------------

	[Fact]
	public void AKitsMobility_IsItsLayersFactors_AndItsDrain()
	{
		Mobility light = Mobility.Of(BodyArmourTier.Light, Reference, Reference);
		Assert.Equal(BodyArmourTier.Light, light.Layer);
		Assert.Equal(1.10f, light.SprintFactor);
		Assert.Equal(1.20f, light.SlideBoost);
		Assert.Equal(1.40f, light.SlideLength);
		Assert.Equal(70, light.StaminaDrain);

		Mobility heavy = Mobility.Of(BodyArmourTier.Heavy, 15.4f, Reference);
		Assert.Equal(0.85f, heavy.SprintFactor);
		Assert.Equal(1.00f, heavy.SlideBoost);
		Assert.Equal(0.80f, heavy.SlideLength);
		Assert.Equal(196, heavy.StaminaDrain);

		Assert.Equal(light, Mobility.Default);
		Assert.NotEqual(light, heavy);
		Assert.StartsWith("light: sprint ×1", light.ToString());
		Assert.EndsWith("drain 70/tick", light.ToString());
	}

	[Fact]
	public void AMobilityForNoLayer_IsTheDefaultLayers_AndItsDrainAtLeastOne()
	{
		var none = new Mobility(BodyArmourTier.None, 0);
		Assert.Equal(ArmourLayers.Default, none.Layer);
		Assert.Equal(ArmourLayers.SprintFactor(ArmourLayers.Default), none.SprintFactor);
		Assert.Equal(1, none.StaminaDrain);
	}

	[Fact]
	public void AKitsMobility_FollowsFromTheKit()
	{
		PrimaryParts parts = PrimaryParts.Plan;
		float reference = Loadout.ReferenceEquipmentKg(parts);
		Assert.Equal(Mobility.Default, Loadout.MobilityOf(Loadout.DefaultKit, parts, reference));

		LoadoutSelection heavy = ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Heavy);
		Assert.Equal(Mobility.Of(BodyArmourTier.Heavy, reference, reference), Loadout.MobilityOf(heavy, parts, reference));

		// More equipment in the same layer drains more; the armour itself is the layer's factor, not the load's.
		LoadoutSelection laden = heavy;
		laden.Rig = Rig.Of(6, 4, 0);
		Assert.True(Loadout.MobilityOf(laden, parts, reference).StaminaDrain > Loadout.MobilityOf(heavy, parts, reference).StaminaDrain);
		Assert.Equal(Loadout.EquipmentKg(heavy, parts), Loadout.EquipmentKg(Loadout.DefaultKit, parts), 4);
	}
}
