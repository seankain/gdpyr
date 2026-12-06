using System;

namespace Gdpyr.Sim;

/// <summary>
/// A character's stamina meter as the simulation carries it (docs/ARMOUR_LAYERS.md §3): what is
/// left of it and how long it has rested. Part of the character's simulated state — captured
/// with every predicted tick, restored before a replay and carried on the player record — because
/// whether a sprint may start or must end is decided by it, and the server and the owning client
/// have to decide that alike (docs/NETCODE.md §3.1).
/// </summary>
public struct StaminaState : IEquatable<StaminaState>
{
	/// <summary>What is left, 0 to <see cref="Stamina.Full"/>.</summary>
	public int Amount;

	/// <summary>Ticks since a sprint or a slide last used the meter, up to <see cref="Stamina.RestDelayTicks"/>.</summary>
	public int Rested;

	public StaminaState(int amount, int rested)
	{
		Amount = Math.Clamp(amount, 0, Stamina.Full);
		Rested = Math.Clamp(rested, 0, Stamina.RestDelayTicks);
	}

	/// <summary>A full meter, rested: a new life's.</summary>
	public static StaminaState Full => new(Stamina.Full, Stamina.RestDelayTicks);

	/// <summary>What is left as a share of a full meter, 0 to 1: what the HUD draws.</summary>
	public readonly float Fraction => Math.Clamp(Amount / (float)Stamina.Full, 0f, 1f);

	public readonly bool Equals(StaminaState other) => Amount == other.Amount && Rested == other.Rested;

	public override readonly bool Equals(object obj) => obj is StaminaState other && Equals(other);

	public override readonly int GetHashCode() => HashCode.Combine(Amount, Rested);

	public static bool operator ==(StaminaState left, StaminaState right) => left.Equals(right);

	public static bool operator !=(StaminaState left, StaminaState right) => !left.Equals(right);

	public override readonly string ToString() => $"{Amount}/{Stamina.Full} rested {Rested}";
}

/// <summary>What a tick did with the stamina meter (docs/ARMOUR_LAYERS.md §3.1).</summary>
public enum StaminaUse : byte
{
	/// <summary>Anything but a sprint or a slide: after <see cref="Stamina.RestDelayTicks"/> of it the meter refills.</summary>
	Rest = 0,

	/// <summary>A slide: the meter neither drains nor refills, and the rest starts again.</summary>
	Hold = 1,

	/// <summary>A sprint that is moving: the meter drains by the kit's <see cref="Mobility.StaminaDrain"/>.</summary>
	Drain = 2,
}

/// <summary>
/// The stamina meter's rules (docs/ARMOUR_LAYERS.md §3). Whole numbers, so the server, the owning
/// client and a replay step a meter to the same unit: a full meter is 60 000, a sprint drains
/// <see cref="Mobility.StaminaDrain"/> a tick — 100 for the medium layer at the reference
/// equipment, ten seconds of sprint — and a second of anything else starts it refilling at 250 a
/// tick, four seconds from empty to full. A sprint takes a fifth of the meter to start and ends
/// when it is empty.
/// </summary>
public static class Stamina
{
	/// <summary>A full meter.</summary>
	public const int Full = 60_000;

	/// <summary>What a tick of sprint drains at the reference: the medium layer and the default kit's equipment.</summary>
	public const int BaseDrainPerTick = 100;

	/// <summary>What a rested tick puts back: empty to full in four seconds.</summary>
	public const int RegenPerTick = 250;

	/// <summary>Ticks of rest before the meter starts to refill: a second.</summary>
	public const int RestDelayTicks = SimConfig.TickRate;

	/// <summary>What a sprint needs to start: a fifth of the meter.</summary>
	public const int MinToStart = Full / 5;

	/// <summary>The drain's change per kilogram of equipment over the default kit's, and under it.</summary>
	public const float DrainPerKg = 0.04f;

	/// <summary>The equipment's factor on the drain is kept between these.</summary>
	public const float MinLoadFactor = 0.60f;

	public const float MaxLoadFactor = 2.00f;

	/// <summary>Whether a sprint may start on what is left.</summary>
	public static bool CanStart(in StaminaState stamina) => stamina.Amount >= MinToStart;

	/// <summary>Whether the meter is empty, which ends a sprint.</summary>
	public static bool IsSpent(in StaminaState stamina) => stamina.Amount <= 0;

	/// <summary>
	/// The equipment's factor on the drain (§3.2): 1 at the default kit's equipment, 4 % more for
	/// every kilogram over it and 4 % less for every one under, between 0.60 and 2.00.
	/// </summary>
	public static float LoadFactor(float equipmentKg, float referenceEquipmentKg) =>
		Math.Clamp(1f + (DrainPerKg * (equipmentKg - referenceEquipmentKg)), MinLoadFactor, MaxLoadFactor);

	/// <summary>
	/// What a tick of sprint drains (§3.2): the reference drain × the layer's factor × the
	/// equipment's, rounded, and never less than one.
	/// </summary>
	public static int DrainPerTick(BodyArmourTier layer, float equipmentKg, float referenceEquipmentKg) =>
		Math.Max(1, (int)MathF.Round(BaseDrainPerTick * ArmourLayers.DrainFactor(layer)
			* LoadFactor(equipmentKg, referenceEquipmentKg), MidpointRounding.AwayFromZero));

	/// <summary>
	/// One tick of the meter (§3.1): a moving sprint drains <paramref name="drainPerTick"/> and a
	/// slide holds, both starting the rest again; anything else rests, and after
	/// <see cref="RestDelayTicks"/> of rest refills <see cref="RegenPerTick"/> a tick.
	/// </summary>
	public static StaminaState Step(in StaminaState stamina, StaminaUse use, int drainPerTick)
	{
		switch (use)
		{
			case StaminaUse.Drain:
				return new StaminaState(stamina.Amount - Math.Max(drainPerTick, 1), 0);
			case StaminaUse.Hold:
				return new StaminaState(stamina.Amount, 0);
			default:
				int amount = stamina.Rested >= RestDelayTicks ? stamina.Amount + RegenPerTick : stamina.Amount;
				return new StaminaState(amount, stamina.Rested + 1);
		}
	}

	/// <summary>Ticks a sprint lasts from <paramref name="amount"/> at <paramref name="drainPerTick"/>: what the loadout screen says in seconds.</summary>
	public static int SprintTicks(int amount, int drainPerTick) =>
		(Math.Max(amount, 0) + Math.Max(drainPerTick, 1) - 1) / Math.Max(drainPerTick, 1);
}

/// <summary>
/// How a kit lets its carrier move beyond the weight line (docs/ARMOUR_LAYERS.md §4): the sprint
/// speed its armour layer allows, how its slide starts and how long it lasts, and what a tick of
/// sprint drains from the stamina meter. Derived from the kit alone — its layer and what the rest
/// of it weighs — so the server and the owning client hold the same one, as they hold the same
/// <see cref="Loadout.SpeedScale"/>; set on the character before each simulated tick.
/// </summary>
public readonly struct Mobility : IEquatable<Mobility>
{
	/// <summary>The layer it is for.</summary>
	public readonly BodyArmourTier Layer;

	/// <summary>× the sprint state's authored speed: <see cref="ArmourLayers.SprintFactor"/>.</summary>
	public readonly float SprintFactor;

	/// <summary>× the speed a slide starts at: <see cref="ArmourLayers.SlideBoost"/>.</summary>
	public readonly float SlideBoost;

	/// <summary>× the authored slide's length in time: <see cref="ArmourLayers.SlideLength"/>.</summary>
	public readonly float SlideLength;

	/// <summary>Stamina a tick of sprint drains: <see cref="Stamina.DrainPerTick"/>.</summary>
	public readonly int StaminaDrain;

	public Mobility(BodyArmourTier layer, int staminaDrain)
	{
		Layer = ArmourLayers.IsLayer(layer) ? layer : ArmourLayers.Default;
		SprintFactor = ArmourLayers.SprintFactor(Layer);
		SlideBoost = ArmourLayers.SlideBoost(Layer);
		SlideLength = ArmourLayers.SlideLength(Layer);
		StaminaDrain = Math.Max(staminaDrain, 1);
	}

	/// <summary>
	/// The default kit's: the light layer at the reference equipment. What a character moves
	/// with before anything has set its kit's.
	/// </summary>
	public static Mobility Default { get; } = Of(ArmourLayers.Default, 0f, 0f);

	/// <summary>A kit's mobility from its layer and its equipment's weight against the default kit's [kg].</summary>
	public static Mobility Of(BodyArmourTier layer, float equipmentKg, float referenceEquipmentKg) =>
		new(layer, Stamina.DrainPerTick(layer, equipmentKg, referenceEquipmentKg));

	public bool Equals(Mobility other) =>
		Layer == other.Layer && StaminaDrain == other.StaminaDrain && SprintFactor.Equals(other.SprintFactor)
		&& SlideBoost.Equals(other.SlideBoost) && SlideLength.Equals(other.SlideLength);

	public override bool Equals(object obj) => obj is Mobility other && Equals(other);

	public override int GetHashCode() => HashCode.Combine(Layer, StaminaDrain, SprintFactor, SlideBoost, SlideLength);

	public static bool operator ==(Mobility left, Mobility right) => left.Equals(right);

	public static bool operator !=(Mobility left, Mobility right) => !left.Equals(right);

	public override string ToString() =>
		$"{ArmourLayers.NameOf(Layer)}: sprint ×{SprintFactor:0.00}, slide ×{SlideBoost:0.00} for ×{SlideLength:0.00}, drain {StaminaDrain}/tick";
}
