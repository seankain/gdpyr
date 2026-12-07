using System;
using System.Buffers;
using System.Text.Json;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The ground-force observation (docs/AGENT_API.md §6.1).
///
/// The layout is self-describing — a client decodes by the schema <c>welcome</c>
/// publishes, not by this document — so the one failure mode worth ruling out is
/// the schema and the encoder drifting apart.
/// </summary>
public class AgentObservationTests
{
	private static float[] Encode(AgentRoundView round = default, AgentSelfView self = default,
		AgentWeaponView weapon = default, AgentContactView[] contacts = null, float[] rays = null,
		AgentObjectiveView objective = default)
	{
		var into = new float[AgentObservation.Floats];
		int written = AgentObservation.Encode(round, self, weapon,
			contacts ?? Array.Empty<AgentContactView>(), rays ?? Array.Empty<float>(), objective, into);

		Assert.Equal(AgentObservation.Floats, written);
		return into;
	}

	private static float At(float[] values, string field, int index = 0) =>
		values[AgentObservation.OffsetOf(field) + index];

	// ---- the layout --------------------------------------------------------

	[Fact]
	public void TheVectorIsTheBlocksTheDesignNames()
	{
		// 4 round + 20 self + 11 weapon + 88 contacts + 16 rays + 6 objective + 11 kit + 1 stamina.
		// The design sketched a six-state movement one-hot; the shipped FSM has
		// seven, so the self block is 20 and obs-3's vector was 145 rather than 144.
		// LOADOUT.md L8 appended the kit's five (obs-4); LOADOUT_V2.md LR9 made them eleven (obs-5);
		// ARMOUR_LAYERS.md §8 appended the stamina meter (obs-6).
		Assert.Equal(7, AgentObservation.MovementStates);
		Assert.Equal(157, AgentObservation.Floats);
		Assert.Equal(157 * 4, AgentObservation.Bytes);
		Assert.Equal(88, AgentObservation.MaxContacts * AgentObservation.ContactFloats);
	}

	[Fact]
	public void TheSchemaAccountsForEveryFloatExactlyOnce()
	{
		int at = 0;
		foreach (AgentField field in AgentObservation.Fields)
		{
			Assert.Equal(at, field.Offset);
			Assert.True(field.Count > 0, $"{field.Name} is empty");
			at += field.Count;
		}

		Assert.Equal(AgentObservation.Floats, at);
	}

	[Fact]
	public void TheSchemaWelcomePublishesMatchesTheEncoder()
	{
		var buffer = new ArrayBufferWriter<byte>(4096);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteSchema(writer);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement schema = document.RootElement.GetProperty("schema");

		Assert.Equal(AgentProtocol.SchemaVersion, schema.GetProperty("schema_version").GetString());

		JsonElement ground = schema.GetProperty("ground_observation");
		Assert.Equal(AgentObservation.Floats, ground.GetProperty("floats").GetInt32());
		Assert.Equal(AgentObservation.Bytes, ground.GetProperty("bytes").GetInt32());

		int at = 0;
		int fields = 0;
		foreach (JsonElement field in ground.GetProperty("fields").EnumerateArray())
		{
			Assert.Equal(at, field.GetProperty("offset").GetInt32());
			at += field.GetProperty("count").GetInt32();
			fields++;
		}

		Assert.Equal(AgentObservation.Floats, at);
		Assert.Equal(AgentObservation.Fields.Length, fields);
		Assert.Equal(AgentObservation.ContactFloats, AgentJson.ContactFields.Length);
	}

	[Fact]
	public void AnEncoderCursorThatOverranWouldBeCaughtHere()
	{
		// Every documented block starts where the table says it does.
		Assert.Equal(0, AgentObservation.OffsetOf("round.phase"));
		Assert.Equal(4, AgentObservation.OffsetOf("self.position"));
		Assert.Equal(24, AgentObservation.OffsetOf("weapon.slot"));
		Assert.Equal(35, AgentObservation.OffsetOf("contacts"));
		Assert.Equal(123, AgentObservation.OffsetOf("rays"));
		Assert.Equal(139, AgentObservation.OffsetOf("objective.bearing_sin_cos"));
		Assert.Equal(145, AgentObservation.OffsetOf("kit.reserve"));
		Assert.Equal(147, AgentObservation.OffsetOf("kit.grenades"));
		Assert.Equal(148, AgentObservation.OffsetOf("kit.armour.helmet"));
		Assert.Equal(154, AgentObservation.OffsetOf("kit.load_scale"));
		Assert.Equal(155, AgentObservation.OffsetOf("kit.kick"));
		Assert.Equal(-1, AgentObservation.OffsetOf("nothing.at.all"));
	}

	[Fact]
	public void ABufferThatIsTooSmallIsRefusedRatherThanPartiallyWritten()
	{
		var into = new float[AgentObservation.Floats - 1];
		Assert.Equal(0, AgentObservation.Encode(default, default, default,
			Array.Empty<AgentContactView>(), Array.Empty<float>(), default, into));
	}

	// ---- the blocks --------------------------------------------------------

	[Fact]
	public void SecondsRemainingAndTicketsAreFractions()
	{
		float[] values = Encode(round: new AgentRoundView
		{
			Phase = 1,
			SecondsRemaining = 300f,
			SecondsTotal = 1200f,
			GroundTickets = 25,
			StartingGroundTickets = 50,
		});

		Assert.Equal(1f, At(values, "round.phase"));
		Assert.Equal(0.25f, At(values, "round.seconds_remaining"), 4);
		Assert.Equal(0.5f, At(values, "round.ticket_fraction"), 4);
	}

	[Fact]
	public void ARoundThatHasNotStartedDoesNotDivideByZero()
	{
		float[] values = Encode(round: new AgentRoundView { SecondsTotal = 0f, StartingGroundTickets = 0 });

		Assert.Equal(0f, At(values, "round.seconds_remaining"));
		Assert.Equal(0f, At(values, "round.ticket_fraction"));
	}

	[Fact]
	public void TheStepPhaseCountsThroughTheActionRepeat()
	{
		for (uint tick = 0; tick < 8; tick++)
		{
			float[] values = Encode(round: new AgentRoundView { Tick = tick, StepMul = 4 });
			Assert.Equal((tick % 4) / 4f, At(values, "round.step_phase"), 4);
		}
	}

	[Fact]
	public void TheMovementStateIsAOneHot()
	{
		for (byte state = 0; state < AgentObservation.MovementStates; state++)
		{
			float[] values = Encode(self: new AgentSelfView { MovementState = state });
			float sum = 0f;
			for (int i = 0; i < AgentObservation.MovementStates; i++)
			{
				sum += At(values, "self.movement_state", i);
			}

			Assert.Equal(1f, sum, 4);
			Assert.Equal(1f, At(values, "self.movement_state", state));
		}
	}

	[Fact]
	public void AStateIdOutsideTheOneHotLeavesItAllZero()
	{
		float[] values = Encode(self: new AgentSelfView { MovementState = 200 });
		for (int i = 0; i < AgentObservation.MovementStates; i++)
		{
			Assert.Equal(0f, At(values, "self.movement_state", i));
		}
	}

	[Fact]
	public void YawIsCarriedAsSinAndCos_SoTheWrapIsNotADiscontinuity()
	{
		float[] values = Encode(self: new AgentSelfView { Yaw = 0.0001f });
		float[] wrapped = Encode(self: new AgentSelfView { Yaw = Quantize.TwoPi - 0.0001f });

		Assert.Equal(At(values, "self.yaw_sin_cos", 1), At(wrapped, "self.yaw_sin_cos", 1), 3);
		Assert.Equal(-At(wrapped, "self.yaw_sin_cos"), At(values, "self.yaw_sin_cos"), 3);
	}

	[Fact]
	public void PositionAndVelocityAreNormalizedAndClamped()
	{
		float[] values = Encode(self: new AgentSelfView
		{
			Position = new Vector3(AgentObservation.PositionScaleMeters * 4f, 0f, -128f),
			Velocity = new Vector3(0f, -1000f, 0f),
		});

		Assert.Equal(1f, At(values, "self.position"), 4);
		Assert.Equal(-0.5f, At(values, "self.position", 2), 4);
		Assert.Equal(-1f, At(values, "self.velocity", 1), 4);
	}

	[Fact]
	public void HealthIsAFractionOfTheMaximum()
	{
		float[] values = Encode(self: new AgentSelfView { Health = SimConfig.MaxHealth / 2, Alive = true });

		Assert.Equal(0.5f, At(values, "self.health"), 4);
		Assert.Equal(1f, At(values, "self.alive"));
	}

	[Fact]
	public void AWeaponWithNoMagazineReadsFullRatherThanDividingByZero()
	{
		float[] values = Encode(weapon: new AgentWeaponView { MagazineSize = 0, UnlimitedAmmo = true });

		Assert.Equal(1f, At(values, "weapon.magazine"), 4);
		Assert.Equal(1f, At(values, "weapon.unlimited"));
		Assert.Equal(0f, At(values, "weapon.shots_since_reload"), 4);
	}

	[Fact]
	public void ShotsSinceReloadIsWhatIsMissingFromTheMagazine()
	{
		float[] values = Encode(weapon: new AgentWeaponView { Ammo = 6, MagazineSize = 30 });

		Assert.Equal(0.2f, At(values, "weapon.magazine"), 4);
		Assert.Equal(0.8f, At(values, "weapon.shots_since_reload"), 4);
	}

	[Fact]
	public void TheWeaponSlotIsAOneHotOverTheSlotsThatExist()
	{
		for (int slot = 0; slot < SimConfig.WeaponSlots; slot++)
		{
			float[] values = Encode(weapon: new AgentWeaponView { Slot = slot });
			Assert.Equal(1f, At(values, "weapon.slot", slot));
		}
	}

	// ---- contacts ----------------------------------------------------------

	[Fact]
	public void ContactsAreCarriedInOrderAndZeroPadded()
	{
		var contacts = new[]
		{
			new AgentContactView { IsPlayer = true, Hostile = true, DistanceMeters = 10f, HealthFraction = 1f },
			new AgentContactView { IsPlayer = false, Hostile = false, DistanceMeters = 20f },
		};

		float[] values = Encode(contacts: contacts);
		int at = AgentObservation.OffsetOf("contacts");

		Assert.Equal(1f, values[at + 0]);
		Assert.Equal(0f, values[at + 1]);
		Assert.Equal(1f, values[at + 2]);
		Assert.Equal(10f / AgentObservation.DistanceScaleMeters, values[at + 6], 4);

		int second = at + AgentObservation.ContactFloats;
		Assert.Equal(0f, values[second + 0]);
		Assert.Equal(1f, values[second + 1]);
		Assert.Equal(0f, values[second + 2]);

		// Everything past the second record is zero, so the tensor shape never
		// changes mid-episode.
		for (int i = at + (2 * AgentObservation.ContactFloats);
			i < at + (AgentObservation.MaxContacts * AgentObservation.ContactFloats); i++)
		{
			Assert.Equal(0f, values[i]);
		}
	}

	[Fact]
	public void MoreContactsThanFitAreTruncatedRatherThanOverrunning()
	{
		var contacts = new AgentContactView[AgentObservation.MaxContacts * 3];
		for (int i = 0; i < contacts.Length; i++)
		{
			contacts[i] = new AgentContactView { DistanceMeters = i };
		}

		float[] values = Encode(contacts: contacts);
		int last = AgentObservation.OffsetOf("contacts")
			+ ((AgentObservation.MaxContacts - 1) * AgentObservation.ContactFloats);

		Assert.Equal((AgentObservation.MaxContacts - 1) / AgentObservation.DistanceScaleMeters,
			values[last + 6], 4);
	}

	[Fact]
	public void RaysAreClampedIntoZeroToOneAndPaddedClear()
	{
		float[] values = Encode(rays: new[] { -1f, 0.5f, 7f });
		int at = AgentObservation.OffsetOf("rays");

		Assert.Equal(0f, values[at + 0]);
		Assert.Equal(0.5f, values[at + 1], 4);
		Assert.Equal(1f, values[at + 2]);
		Assert.Equal(0f, values[at + 3]);
	}

	[Fact]
	public void AnUnknownObjectiveIsZeroRatherThanAFalseBearing()
	{
		float[] values = Encode(objective: new AgentObjectiveView
		{
			Known = false,
			Bearing = 1f,
			DistanceMeters = 50f,
			GroundNodes = 2,
			StrategistNodes = 4,
			ContestedNodes = 1,
		});

		Assert.Equal(0f, At(values, "objective.bearing_sin_cos"));
		Assert.Equal(0f, At(values, "objective.bearing_sin_cos", 1));
		Assert.Equal(0f, At(values, "objective.distance"));

		// The node counts are the map's, not the objective's, and survive.
		Assert.Equal(2f / SimConfig.MaxResourceNodes, At(values, "objective.ground_nodes"), 4);
		Assert.Equal(4f / SimConfig.MaxResourceNodes, At(values, "objective.strategist_nodes"), 4);
		Assert.Equal(1f / SimConfig.MaxResourceNodes, At(values, "objective.contested_nodes"), 4);
	}

	[Fact]
	public void EveryFloatStaysInsideThePublishedBounds()
	{
		var contacts = new[]
		{
			new AgentContactView
			{
				IsPlayer = true,
				Hostile = true,
				Bearing = 9f,
				Elevation = 9f,
				DistanceMeters = 1e6f,
				ClosingSpeed = -1e6f,
				LateralSpeed = 1e6f,
				HealthFraction = 7f,
				TicksSinceSeen = 100_000,
			},
		};

		float[] values = Encode(
			round: new AgentRoundView { Phase = 2, SecondsRemaining = 1e6f, SecondsTotal = 1f },
			self: new AgentSelfView
			{
				Position = new Vector3(1e6f, -1e6f, 1e6f),
				Velocity = new Vector3(-1e6f, 1e6f, -1e6f),
				Pitch = 9f,
				MoveSpeedScale = 9f,
				Health = 1_000,
				Grenades = 900,
				Armour = 900,
				ArmourMax = 1,
				ArmourTier = 9,
				LoadScale = 9f,
				PrimaryReserve = 900,
				PrimaryReserveMax = 30,
			},
			weapon: new AgentWeaponView { Ammo = 900, MagazineSize = 30, ReloadProgress = 9f },
			contacts: contacts,
			rays: new[] { -5f },
			objective: new AgentObjectiveView { Known = true, DistanceMeters = 1e6f, GroundNodes = 900 });

		foreach (AgentField field in AgentObservation.Fields)
		{
			for (int i = 0; i < field.Count; i++)
			{
				float value = values[field.Offset + i];
				Assert.True(float.IsFinite(value), $"{field.Name}[{i}] is not finite");
				Assert.InRange(value, field.Min, field.Max);
			}
		}
	}

	// ---- the strategist's vector (docs/AGENT_API.md §6.2) -----------------

	private static float[] EncodeStrategist(AgentStrategistRoundView round = default,
		AgentUnitView[] units = null, AgentBarracksView[] barracks = null, AgentNodeView[] nodes = null,
		AgentStrategistContactView[] contacts = null)
	{
		var into = new float[AgentStrategistObservation.Floats];
		int written = AgentStrategistObservation.Encode(round,
			units ?? Array.Empty<AgentUnitView>(),
			barracks ?? Array.Empty<AgentBarracksView>(),
			nodes ?? Array.Empty<AgentNodeView>(),
			contacts ?? Array.Empty<AgentStrategistContactView>(), into);

		Assert.Equal(AgentStrategistObservation.Floats, written);
		return into;
	}

	private static float StrategistAt(float[] values, string field, int index = 0) =>
		values[AgentStrategistObservation.OffsetOf(field) + index];

	[Fact]
	public void TheStrategistVectorIsTheBlocksTheDesignNames()
	{
		// 8 round + 64x15 units + 4x7 barracks + 8x8 nodes + 16x6 contacts.
		Assert.Equal(960, AgentStrategistObservation.MaxUnits * AgentStrategistObservation.UnitFloats);
		Assert.Equal(28, AgentStrategistObservation.MaxBarracks * AgentStrategistObservation.BarracksFloats);
		Assert.Equal(64, AgentStrategistObservation.MaxNodes * AgentStrategistObservation.NodeFloats);
		Assert.Equal(96, AgentStrategistObservation.MaxContacts * AgentStrategistObservation.ContactFloats);
		Assert.Equal(1156, AgentStrategistObservation.Floats);
		Assert.Equal(1156 * 4, AgentStrategistObservation.Bytes);

		// The unit block is the whole field cap and the contact block the whole
		// roster, so the tensor shape never changes mid-episode.
		Assert.Equal(SimConfig.MaxUnits, AgentStrategistObservation.MaxUnits);
		Assert.Equal(SnapshotCodec.MaxPlayers, AgentStrategistObservation.MaxContacts);
	}

	[Fact]
	public void TheStrategistSchemaAccountsForEveryFloatExactlyOnce()
	{
		int at = 0;
		foreach (AgentField field in AgentStrategistObservation.Fields)
		{
			Assert.Equal(at, field.Offset);
			Assert.True(field.Count > 0, $"{field.Name} is empty");
			at += field.Count;
		}

		Assert.Equal(AgentStrategistObservation.Floats, at);
		Assert.Equal(-1, AgentStrategistObservation.OffsetOf("nothing.at.all"));
	}

	[Fact]
	public void TheSchemaWelcomePublishesMatchesTheStrategistEncoder()
	{
		var buffer = new ArrayBufferWriter<byte>(16384);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteSchema(writer);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement schema = document.RootElement.GetProperty("schema");
		JsonElement strategist = schema.GetProperty("strategist_observation");

		Assert.Equal(AgentStrategistObservation.Floats, strategist.GetProperty("floats").GetInt32());
		Assert.Equal(AgentStrategistObservation.Bytes, strategist.GetProperty("bytes").GetInt32());

		int at = 0;
		int fields = 0;
		foreach (JsonElement field in strategist.GetProperty("fields").EnumerateArray())
		{
			Assert.Equal(at, field.GetProperty("offset").GetInt32());
			at += field.GetProperty("count").GetInt32();
			fields++;
		}

		Assert.Equal(AgentStrategistObservation.Floats, at);
		Assert.Equal(AgentStrategistObservation.Fields.Length, fields);

		// Every repeated block names each of its floats, so a client reads a record
		// by field rather than by counting.
		Assert.Equal(AgentStrategistObservation.UnitFloats, AgentJson.UnitFields.Length);
		Assert.Equal(AgentStrategistObservation.BarracksFloats, AgentJson.BarracksFields.Length);
		Assert.Equal(AgentStrategistObservation.NodeFloats, AgentJson.NodeFields.Length);
		Assert.Equal(AgentStrategistObservation.ContactFloats, AgentJson.StrategistContactFields.Length);
		Assert.Equal(AgentStrategistObservation.UnitFloats,
			strategist.GetProperty("units").GetProperty("floats_each").GetInt32());
	}

	[Fact]
	public void AStrategistBufferThatIsTooSmallIsRefusedRatherThanPartiallyWritten()
	{
		var into = new float[AgentStrategistObservation.Floats - 1];
		Assert.Equal(0, AgentStrategistObservation.Encode(default, Array.Empty<AgentUnitView>(),
			Array.Empty<AgentBarracksView>(), Array.Empty<AgentNodeView>(),
			Array.Empty<AgentStrategistContactView>(), into));
	}

	[Fact]
	public void AUnitCarriesItsTierAndItsOrderAsOneHots()
	{
		var units = new[]
		{
			new AgentUnitView
			{
				Alive = true,
				Tier = 2,
				X = 128f,
				Z = -128f,
				HealthFraction = 0.5f,
				Order = (byte)OrderKind.Attack,
				HasTarget = true,
				TargetDistanceMeters = 64f,
			},
		};

		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");

		Assert.Equal(1f, values[at + 0]);
		Assert.Equal(0f, values[at + 1]);
		Assert.Equal(0f, values[at + 2]);
		Assert.Equal(1f, values[at + 3]);
		Assert.Equal(0.5f, values[at + 4], 4);
		Assert.Equal(-0.5f, values[at + 5], 4);
		Assert.Equal(0.5f, values[at + 6], 4);

		// none, move, attack, patrol, defend — attack is the third.
		Assert.Equal(0f, values[at + 7]);
		Assert.Equal(0f, values[at + 8]);
		Assert.Equal(1f, values[at + 9]);
		Assert.Equal(1f, values[at + 12]);
		Assert.Equal(0.5f, values[at + 13], 4);
		Assert.Equal(0f, values[at + 14]);
	}

	[Fact]
	public void AUnitCarriesItsMicroAutonomy_InTheLastFloatOfItsRecord()
	{
		// docs/TACTICS.md §5.9, obs-3: what the selection card shows, per unit.
		var units = new[]
		{
			new AgentUnitView { Alive = true, Autonomous = true },
			new AgentUnitView { Alive = true, Autonomous = false },
		};

		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");
		int field = Array.IndexOf(AgentJson.UnitFields, "autonomy");

		Assert.Equal(AgentStrategistObservation.UnitFloats - 1, field);
		Assert.Equal(1f, values[at + field]);
		Assert.Equal(0f, values[at + AgentStrategistObservation.UnitFloats + field]);
		Assert.Equal(1f, values[at + AgentStrategistObservation.UnitFloats]);
	}

	[Fact]
	public void StopIsNeverStoredAndFallsOutsideTheOrderOneHot()
	{
		// UnitOrder says so: a unit told to stop ends up holding None. An order byte
		// past the one-hot leaves it all zero rather than writing into the next unit.
		var units = new[] { new AgentUnitView { Order = (byte)OrderKind.Stop } };
		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");

		for (int i = 0; i < AgentStrategistObservation.OrderKinds; i++)
		{
			Assert.Equal(0f, values[at + 7 + i]);
		}
	}

	[Theory]
	[InlineData(OrderKind.Embark)]
	[InlineData(OrderKind.Unload)]
	public void TheVehicleOrders_FallOutsideTheOrderOneHot_AsBuildDoes(OrderKind order)
	{
		// docs/VEHICLES.md §10: the vehicles added no float; a policy that wants transport
		// state reads list_units.
		var units = new[] { new AgentUnitView { Alive = true, Order = (byte)order } };
		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");

		for (int i = 0; i < AgentStrategistObservation.OrderKinds; i++)
		{
			Assert.Equal(0f, values[at + 7 + i]);
		}

		Assert.Equal(0f, values[at + AgentStrategistObservation.UnitFloats]);
	}

	[Fact]
	public void AKindPastTheTiers_LeavesTheTierOneHotZero()
	{
		// The dropship will be id 7, as the builder (3) to the heavy gunner (6) have no tier bit.
		var units = new[] { new AgentUnitView { Alive = true, Tier = 7 } };
		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");

		Assert.Equal(1f, values[at + 0]);
		Assert.Equal(0f, values[at + 1]);
		Assert.Equal(0f, values[at + 2]);
		Assert.Equal(0f, values[at + 3]);
	}

	[Fact]
	public void MoreUnitsThanFitAreTruncatedRatherThanOverrunning()
	{
		var units = new AgentUnitView[AgentStrategistObservation.MaxUnits * 2];
		for (int i = 0; i < units.Length; i++)
		{
			units[i] = new AgentUnitView { Alive = true };
		}

		float[] values = EncodeStrategist(units: units);
		int at = AgentStrategistObservation.OffsetOf("units");
		int last = at + ((AgentStrategistObservation.MaxUnits - 1) * AgentStrategistObservation.UnitFloats);

		Assert.Equal(1f, values[last]);
		Assert.Equal(AgentStrategistObservation.OffsetOf("barracks"),
			at + (AgentStrategistObservation.MaxUnits * AgentStrategistObservation.UnitFloats));
	}

	[Fact]
	public void ABarracksCarriesItsQueueAndItsRally()
	{
		var barracks = new[]
		{
			new AgentBarracksView
			{
				X = -256f,
				Z = 256f,
				QueueDepth = SimConfig.MaxBuildQueue,
				HeadTier = 1,
				HeadProgress = 0.25f,
				RallyX = 64f,
				RallyZ = -64f,
			},
		};

		float[] values = EncodeStrategist(barracks: barracks);
		int at = AgentStrategistObservation.OffsetOf("barracks");

		Assert.Equal(-1f, values[at + 0], 4);
		Assert.Equal(1f, values[at + 1], 4);
		Assert.Equal(1f, values[at + 2], 4);
		Assert.Equal(0.5f, values[at + 3], 4);
		Assert.Equal(0.25f, values[at + 4], 4);
		Assert.Equal(0.25f, values[at + 5], 4);
		Assert.Equal(-0.25f, values[at + 6], 4);
	}

	[Fact]
	public void ANodeCarriesWhoHoldsItAsAOneHot()
	{
		var nodes = new[]
		{
			new AgentNodeView
			{
				Owner = (byte)NodeHolder.Strategist,
				Contested = true,
				CaptureProgress = 0.5f,
				IncomePaid = 400,
			},
		};

		float[] values = EncodeStrategist(nodes: nodes);
		int at = AgentStrategistObservation.OffsetOf("nodes");

		Assert.Equal(0f, values[at + 2]);
		Assert.Equal(0f, values[at + 3]);
		Assert.Equal(1f, values[at + 4]);
		Assert.Equal(1f, values[at + 5]);
		Assert.Equal(0.5f, values[at + 6], 4);
		Assert.Equal(400f / AgentStrategistObservation.PointsScale, values[at + 7], 4);
	}

	// ---- fog parity (docs/AGENT_API.md §6.2) ------------------------------

	/// <summary>
	/// The engine half of the strategist view reads <c>VisibilityService</c>: a peer
	/// is carried when <c>TryContact</c> has a record for it — the same answer
	/// <c>IsVisibleTo</c> writes into a human strategist's snapshot, and the same one
	/// their HUD draws a ghost from. What is engine-free, and therefore checked here,
	/// is the rule that turns those answers into the vector: a peer nobody has ever
	/// seen is not in it, one that was seen and lost is a ghost with its age, and
	/// live contacts sort ahead of ghosts.
	/// </summary>
	private static AgentStrategistContactView Contact(bool known, bool visible, int age = 0,
		float x = 0f, Team team = Team.GroundForce) =>
		new()
		{
			Known = known,
			Visible = visible,
			TicksSinceSeen = age,
			X = x,
			IsPlayer = true,
			Team = (byte)team,
		};

	[Fact]
	public void APeerNobodyHasEverSeenIsNotInTheVector()
	{
		var candidates = new[]
		{
			Contact(known: false, visible: false, x: 10f),
			Contact(known: true, visible: true, x: 20f),
		};

		var selected = new AgentStrategistContactView[AgentStrategistObservation.MaxContacts];
		Assert.Equal(1, AgentStrategistObservation.SelectContacts(candidates, selected));
		Assert.Equal(20f, selected[0].X);

		// And the encoder agrees, in case a caller hands it a raw list.
		float[] values = EncodeStrategist(contacts: candidates);
		int at = AgentStrategistObservation.OffsetOf("contacts");
		Assert.Equal(20f / AgentStrategistObservation.PositionScaleMeters, values[at], 4);
		Assert.Equal(1f, values[at + 2]);
	}

	[Fact]
	public void ALostContactIsAGhostWithItsAgeRatherThanADisappearance()
	{
		var candidates = new[] { Contact(known: true, visible: false, age: SimConfig.TickRate * 4, x: 30f) };
		float[] values = EncodeStrategist(contacts: candidates);
		int at = AgentStrategistObservation.OffsetOf("contacts");

		Assert.Equal(30f / AgentStrategistObservation.PositionScaleMeters, values[at], 4);
		Assert.Equal(0f, values[at + 2]);
		Assert.Equal(SimConfig.TickRate * 4f / AgentStrategistObservation.GhostAgeScaleTicks,
			values[at + 3], 4);
	}

	[Fact]
	public void LiveContactsSortAheadOfGhostsAndGhostsSortByAge()
	{
		var candidates = new[]
		{
			Contact(known: true, visible: false, age: 600, x: 1f),
			Contact(known: true, visible: false, age: 60, x: 2f),
			Contact(known: true, visible: true, x: 3f),
		};

		var selected = new AgentStrategistContactView[AgentStrategistObservation.MaxContacts];
		Assert.Equal(3, AgentStrategistObservation.SelectContacts(candidates, selected));

		Assert.Equal(3f, selected[0].X);
		Assert.Equal(2f, selected[1].X);
		Assert.Equal(1f, selected[2].X);
	}

	[Fact]
	public void TheSidesOwnPeersAreCarriedAndFlagged()
	{
		var candidates = new[]
		{
			Contact(known: true, visible: true, x: 5f, team: Team.Strategist),
			Contact(known: true, visible: true, x: 6f),
		};

		float[] values = EncodeStrategist(contacts: candidates);
		int at = AgentStrategistObservation.OffsetOf("contacts");

		Assert.Equal(1f, values[at + 5]);
		Assert.Equal(0f, values[at + AgentStrategistObservation.ContactFloats + 5]);
	}

	[Fact]
	public void MoreContactsThanTheRosterHoldsAreTruncated()
	{
		var candidates = new AgentStrategistContactView[AgentStrategistObservation.MaxContacts * 2];
		for (int i = 0; i < candidates.Length; i++)
		{
			candidates[i] = Contact(known: true, visible: true, x: i);
		}

		var selected = new AgentStrategistContactView[AgentStrategistObservation.MaxContacts];
		Assert.Equal(AgentStrategistObservation.MaxContacts,
			AgentStrategistObservation.SelectContacts(candidates, selected));
	}

	[Fact]
	public void EveryStrategistFloatStaysInsideThePublishedBounds()
	{
		var units = new[]
		{
			new AgentUnitView
			{
				Alive = true,
				Tier = 200,
				X = 1e6f,
				Z = -1e6f,
				HealthFraction = 9f,
				Order = 200,
				TargetDistanceMeters = 1e6f,
			},
		};

		var barracks = new[]
		{
			new AgentBarracksView
			{
				X = -1e6f,
				Z = 1e6f,
				QueueDepth = 10_000,
				HeadTier = 200,
				HeadProgress = 9f,
				RallyX = 1e6f,
				RallyZ = -1e6f,
			},
		};

		var nodes = new[]
		{
			new AgentNodeView { Owner = 200, CaptureProgress = 9f, IncomePaid = 1_000_000, X = 1e6f },
		};

		var contacts = new[] { Contact(known: true, visible: true, age: 1_000_000, x: 1e6f) };

		float[] values = EncodeStrategist(
			round: new AgentStrategistRoundView
			{
				Phase = 3,
				SecondsRemaining = 1e6f,
				SecondsTotal = 1f,
				Points = 1_000_000,
				IncomePaid = 1_000_000,
				GroundTickets = 500,
				StartingGroundTickets = 50,
				LiveUnits = 10_000,
				QueuedUnits = 10_000,
				UnitsLost = 1_000_000,
			},
			units: units, barracks: barracks, nodes: nodes, contacts: contacts);

		foreach (AgentField field in AgentStrategistObservation.Fields)
		{
			for (int i = 0; i < field.Count; i++)
			{
				float value = values[field.Offset + i];
				Assert.True(float.IsFinite(value), $"{field.Name}[{i}] is not finite");
				Assert.InRange(value, field.Min, field.Max);
			}
		}
	}

	[Fact]
	public void AStrategistObservationReadsBackByNameToo()
	{
		float[] values = EncodeStrategist(round: new AgentStrategistRoundView
		{
			Points = 2000,
			LiveUnits = 32,
		});

		var buffer = new ArrayBufferWriter<byte>(65536);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteObservation(writer, AgentStrategistObservation.Fields, values);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement observation = document.RootElement.GetProperty("observation");

		Assert.Equal(0.5f, observation.GetProperty("round.points").GetSingle(), 4);
		Assert.Equal(0.5f, observation.GetProperty("round.live_units").GetSingle(), 4);
		Assert.Equal(AgentStrategistObservation.MaxUnits * AgentStrategistObservation.UnitFloats,
			observation.GetProperty("units").GetArrayLength());
	}

	// ---- the optional feature planes (docs/AGENT_API.md §6.3) -------------

	[Fact]
	public void TheGridIsThirtyTwoSquareByFourChannels()
	{
		Assert.Equal(32, AgentFeaturePlanes.Size);
		Assert.Equal(4, AgentFeaturePlanes.Channels);
		Assert.Equal(4096, AgentFeaturePlanes.Floats);
		Assert.Equal(16384, AgentFeaturePlanes.Bytes);
		Assert.Equal(AgentFeaturePlanes.Channels, AgentFeaturePlanes.ChannelNames.Length);
	}

	[Fact]
	public void TheGridCoversTheMapAndRefusesWhatIsOffIt()
	{
		Assert.True(AgentFeaturePlanes.TryCell(0f, 0f, out int row, out int column));
		Assert.Equal(AgentFeaturePlanes.Size / 2, row);
		Assert.Equal(AgentFeaturePlanes.Size / 2, column);

		// A unit that has fallen off the map is not standing on the edge of it.
		Assert.False(AgentFeaturePlanes.TryCell(AgentFeaturePlanes.HalfExtentMeters * 2f, 0f, out _, out _));
		Assert.False(AgentFeaturePlanes.TryCell(0f, -AgentFeaturePlanes.HalfExtentMeters * 2f, out _, out _));
	}

	[Fact]
	public void ScatterSaturatesRatherThanRunningAway()
	{
		var grid = new float[AgentFeaturePlanes.Floats];
		for (int i = 0; i < 100; i++)
		{
			AgentFeaturePlanes.Scatter(grid, AgentFeaturePlanes.OwnUnits, 0f, 0f);
		}

		AgentFeaturePlanes.TryCell(0f, 0f, out int row, out int column);
		Assert.Equal(1f, grid[AgentFeaturePlanes.Index(row, column, AgentFeaturePlanes.OwnUnits)]);
	}

	[Fact]
	public void ClearingTheGridKeepsThePassabilityTheMapProbeWrote()
	{
		var grid = new float[AgentFeaturePlanes.Floats];
		AgentFeaturePlanes.Set(grid, AgentFeaturePlanes.Passability, 0f, 0f, 1f);
		AgentFeaturePlanes.Scatter(grid, AgentFeaturePlanes.OwnUnits, 0f, 0f);
		AgentFeaturePlanes.ClearDynamic(grid);

		AgentFeaturePlanes.TryCell(0f, 0f, out int row, out int column);
		Assert.Equal(1f, grid[AgentFeaturePlanes.Index(row, column, AgentFeaturePlanes.Passability)]);
		Assert.Equal(0f, grid[AgentFeaturePlanes.Index(row, column, AgentFeaturePlanes.OwnUnits)]);
	}

	[Fact]
	public void NodeOwnershipIsOneOrderedChannelRatherThanThreeSparseOnes()
	{
		Assert.Equal(0f, AgentFeaturePlanes.OwnershipValue((byte)NodeHolder.Neutral));
		Assert.Equal(0.5f, AgentFeaturePlanes.OwnershipValue((byte)NodeHolder.GroundForce));
		Assert.Equal(1f, AgentFeaturePlanes.OwnershipValue((byte)NodeHolder.Strategist));
	}

	[Fact]
	public void JsonObservationsReadBackByName()
	{
		float[] values = Encode(self: new AgentSelfView { Health = SimConfig.MaxHealth, Alive = true });

		var buffer = new ArrayBufferWriter<byte>(8192);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteObservation(writer, values);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement observation = document.RootElement.GetProperty("observation");

		// This is the shape a playtest assertion reads: observation.self.health.
		Assert.Equal(1f, observation.GetProperty("self.health").GetSingle(), 4);
		Assert.Equal(AgentObservation.MovementStates,
			observation.GetProperty("self.movement_state").GetArrayLength());
	}

	// ---- the fields beyond the vector (docs/LOADOUT.md §9) ----------------------

	[Fact]
	public void TheKitRidesBesideTheVectorRawAndInItNormalized()
	{
		// L1's, L3's and L4's fields are extras; L8 appended five of them, normalized, to the
		// vector (obs-4); LR9 made the vector's eleven and appended the pistol's, the kick and
		// every piece to the extras (obs-5); the armour layers appended the stamina meter to the
		// vector and the layer, the meter and its drain to the extras (obs-6). The extras before
		// them stay where they were.
		Assert.Equal(157, AgentObservation.Floats);
		Assert.Equal("gdpyr-agent-obs-6", AgentProtocol.SchemaVersion);
		Assert.Equal(33, AgentObservation.ExtraFloats);

		var names = new System.Collections.Generic.List<string>();
		foreach (AgentField field in AgentObservation.ExtraFields)
		{
			names.Add(field.Name);
			Assert.Equal(1, field.Count);
			Assert.Equal(names.Count - 1, field.Offset);
			Assert.Equal(-1, AgentObservation.OffsetOf(field.Name));
		}

		// Appended in the order the phases added them, so an offset a client learned stays put.
		Assert.Equal(new[]
		{
			"self.grenades", "weapon.reserve", "weapon.reserve_max", "self.armour", "self.armour_max",
			"self.armour_tier", "self.load_kg", "self.load_scale",
			"self.pistol_reserve", "self.pistol_reserve_max", "weapon.kick", "weapon.kick_per_shot",
			"self.armour.helmet.tier", "self.armour.helmet.points", "self.armour.helmet.max",
			"self.armour.vest.tier", "self.armour.vest.points", "self.armour.vest.max",
			"self.armour.neck.tier", "self.armour.neck.points", "self.armour.neck.max",
			"self.armour.arms.tier", "self.armour.arms.points", "self.armour.arms.max",
			"self.armour.groin.tier", "self.armour.groin.points", "self.armour.groin.max",
			"self.armour.legs.tier", "self.armour.legs.points", "self.armour.legs.max",
			"self.armour_layer", "self.stamina", "self.stamina_drain",
		}, names);
	}

	[Fact]
	public void TheExtrasAreInRawUnits()
	{
		var self = new AgentSelfView
		{
			Grenades = 2, Armour = 47, ArmourMax = 60, ArmourTier = 2, LoadKg = 15.3f, LoadScale = 0.88f,
		};
		var weapon = new AgentWeaponView { Reserve = 120, ReserveMax = 150 };
		var into = new float[AgentObservation.ExtraFloats];
		Assert.Equal(AgentObservation.ExtraFloats, AgentObservation.EncodeExtras(self, weapon, into));
		Assert.Equal(new[] { 2f, 120f, 150f, 47f, 60f, 2f, 15.3f, 0.88f }, into[..8]);

		// No vest is nothing at all, not a vest with no points left.
		AgentObservation.EncodeExtras(new AgentSelfView { Grenades = 2 }, weapon, into);
		Assert.Equal(new[] { 0f, 0f, 0f }, into[3..6]);

		// The vest's fields are held to what the record can say, as the reserve's are.
		AgentObservation.EncodeExtras(new AgentSelfView { Armour = 900, ArmourMax = 900, ArmourTier = 9 }, weapon, into);
		Assert.Equal(new[] { 127f, 127f, 3f }, into[3..6]);

		// The load's scale is held to L-D4's cap and floor, where the speed line is; its
		// weight to the schema's bound.
		AgentObservation.EncodeExtras(new AgentSelfView { LoadKg = 900f, LoadScale = 5f }, weapon, into);
		Assert.Equal(new[] { AgentObservation.MaxLoadKg, 1.12f }, into[6..8]);
		AgentObservation.EncodeExtras(new AgentSelfView { LoadKg = -1f, LoadScale = 0f }, weapon, into);
		Assert.Equal(new[] { 0f, 0.70f }, into[6..8]);

		// A weapon that reloads forever says so.
		weapon = new AgentWeaponView { Reserve = -1, ReserveMax = -1 };
		AgentObservation.EncodeExtras(self, weapon, into);
		Assert.Equal(-1f, into[1]);
		Assert.Equal(-1f, into[2]);

		// Four grenades are a rig's most (LR-D11), not the old pouches' three.
		AgentObservation.EncodeExtras(new AgentSelfView { Grenades = 4 }, weapon, into);
		Assert.Equal(4f, into[0]);

		Assert.Equal(0, AgentObservation.EncodeExtras(self, weapon, new float[AgentObservation.ExtraFloats - 1]));
	}

	[Fact]
	public void TheObs5Extras_AreThePistolsRounds_TheKickInDegrees_AndEveryPiece()
	{
		// The rifleman's kit: standard helmet worn to 18, light vest full; the pistol 12 of 24
		// spare; the default build two rounds into a burst.
		ArmourSet pieces = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.Neck);
		pieces.Helmet.Points = 18;
		var self = new AgentSelfView { PistolReserve = 12, PistolReserveMax = 24, Pieces = pieces };
		var weapon = new AgentWeaponView { KickRadians = 0.6f * MathF.PI / 180f, KickPerShotRadians = 0.3f * MathF.PI / 180f };
		var into = new float[AgentObservation.ExtraFloats];
		AgentObservation.EncodeExtras(self, weapon, into);

		Assert.Equal(12f, into[8]);
		Assert.Equal(24f, into[9]);
		Assert.Equal(0.6f, into[10], 4);
		Assert.Equal(0.3f, into[11], 4);

		// tier, points, full — helmet, vest, neck, arms, groin, legs.
		Assert.Equal(new[]
		{
			1f, 18f, 30f,
			1f, 35f, 35f,
			1f, 20f, 20f,
			0f, 0f, 0f,
			0f, 0f, 0f,
			0f, 0f, 0f,
		}, into[12..30]);

		// A pistol that reloads forever says so; a kick is never down.
		AgentObservation.EncodeExtras(new AgentSelfView { PistolReserve = -1 },
			new AgentWeaponView { KickRadians = -1f }, into);
		Assert.Equal(-1f, into[8]);
		Assert.Equal(0f, into[10]);
	}

	[Fact]
	public void AJsonObservationNamesTheExtrasAndTheSchemaPublishesThem()
	{
		var values = new float[AgentObservation.Floats];
		float[] extras = { 3f, 0f, 150f, 35f, 100f, 3f, 26.1f, 0.70f };

		var buffer = new ArrayBufferWriter<byte>(16384);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteObservation(writer, AgentObservation.Fields, values, AgentObservation.ExtraFields, extras);
			writer.WriteEndObject();
		}

		using (JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory))
		{
			JsonElement observation = document.RootElement.GetProperty("observation");
			Assert.Equal(3f, observation.GetProperty("self.grenades").GetSingle());
			Assert.Equal(0f, observation.GetProperty("weapon.reserve").GetSingle());
			Assert.Equal(150f, observation.GetProperty("weapon.reserve_max").GetSingle());
			Assert.Equal(35f, observation.GetProperty("self.armour").GetSingle());
			Assert.Equal(100f, observation.GetProperty("self.armour_max").GetSingle());
			Assert.Equal(3f, observation.GetProperty("self.armour_tier").GetSingle());
			Assert.Equal(26.1f, observation.GetProperty("self.load_kg").GetSingle());
			Assert.Equal(0.70f, observation.GetProperty("self.load_scale").GetSingle());
			Assert.True(observation.TryGetProperty("weapon.magazine", out _));
		}

		var schema = new ArrayBufferWriter<byte>(65536);
		using (var writer = new Utf8JsonWriter(schema))
		{
			writer.WriteStartObject();
			AgentJson.WriteSchema(writer);
			writer.WriteEndObject();
		}

		using JsonDocument published = JsonDocument.Parse(schema.WrittenMemory);
		JsonElement block = published.RootElement.GetProperty("schema").GetProperty("ground_observation")
			.GetProperty("extras");
		Assert.Equal(AgentObservation.ExtraFloats, block.GetProperty("floats").GetInt32());
		Assert.Equal(AgentObservation.ExtrasFlag, block.GetProperty("flag").GetInt32());
		Assert.Equal("weapon.reserve", block.GetProperty("fields")[1].GetProperty("name").GetString());
		Assert.Equal(1, block.GetProperty("fields")[1].GetProperty("offset").GetInt32());

		// The load's scale publishes L-D4's floor and cap as its range.
		JsonElement load = block.GetProperty("fields")[7];
		Assert.Equal("self.load_scale", load.GetProperty("name").GetString());
		Assert.Equal(0.70f, load.GetProperty("min").GetSingle());
		Assert.Equal(1.12f, load.GetProperty("max").GetSingle());
	}

	// ---- the vector's kit block (docs/LOADOUT_V2.md §9, obs-5) --------------------

	[Fact]
	public void TheKitBlockIsAppended_SoObs3sOffsetsStand()
	{
		var names = new System.Collections.Generic.List<string>();
		int at = AgentObservation.OffsetOf("kit.reserve");
		foreach (AgentField field in AgentObservation.Fields)
		{
			if (field.Offset >= at)
			{
				names.Add(field.Name);
				Assert.Equal(1, field.Count);
			}
		}

		// §9's eleven, in its order: reserve, pistol reserve, grenades / 4, six armour
		// fractions, load scale, kick / 5°; then obs-6's stamina meter (docs/ARMOUR_LAYERS.md §8).
		Assert.Equal(new[]
		{
			"kit.reserve", "kit.pistol_reserve", "kit.grenades", "kit.armour.helmet", "kit.armour.vest",
			"kit.armour.neck", "kit.armour.arms", "kit.armour.groin", "kit.armour.legs", "kit.load_scale", "kit.kick",
			"kit.stamina",
		}, names);
		Assert.Equal(AgentObservation.Floats - 12, at);
		Assert.Equal(145, at);
		Assert.Equal(156, AgentObservation.OffsetOf("kit.stamina"));
	}

	// ---- the stamina meter (docs/ARMOUR_LAYERS.md §8, obs-6) -----------------------------

	/// <summary>
	/// The vector carries the meter over full; the extras carry the layer (1 light, 2 medium,
	/// 3 heavy), the meter raw and what a tick of sprint drains from it — what an agent needs to
	/// know how long a sprint it starts can last.
	/// </summary>
	[Fact]
	public void TheObs6Fields_AreTheLayer_TheMeter_AndItsDrain()
	{
		var self = new AgentSelfView
		{
			Kit = ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Heavy),
			Stamina = new StaminaState(15_000, 3),
			StaminaDrain = 160,
		};
		float[] values = Encode(self: self);
		Assert.Equal(0.25f, At(values, "kit.stamina"), 5);

		var into = new float[AgentObservation.ExtraFloats];
		AgentObservation.EncodeExtras(self, default, into);
		Assert.Equal(new[] { 3f, 15_000f, 160f }, into[30..33]);

		// A full meter is 1 in the vector; a kit that names no layer reads as the default's.
		values = Encode(self: new AgentSelfView { Stamina = StaminaState.Full, StaminaDrain = 70 });
		Assert.Equal(1f, At(values, "kit.stamina"));
		AgentObservation.EncodeExtras(new AgentSelfView { Stamina = StaminaState.Full, StaminaDrain = 70 }, default, into);
		Assert.Equal(new[] { (float)ArmourLayers.Default, 60_000f, 70f }, into[30..33]);

		// The drain is held to the rule's range: never below one a tick, never past the heavy
		// layer's at the equipment's ceiling.
		Assert.Equal(320, AgentObservation.MaxStaminaDrain);
		AgentObservation.EncodeExtras(new AgentSelfView { StaminaDrain = 0 }, default, into);
		Assert.Equal(1f, into[32]);
		AgentObservation.EncodeExtras(new AgentSelfView { StaminaDrain = 100_000 }, default, into);
		Assert.Equal(320f, into[32]);
	}

	[Fact]
	public void TheSchema_PublishesTheObs6FieldsRanges()
	{
		AgentField stamina = Array.Find(AgentObservation.ExtraFields.ToArray(), field => field.Name == "self.stamina");
		Assert.Equal(31, stamina.Offset);
		Assert.Equal(0f, stamina.Min);
		Assert.Equal((float)Stamina.Full, stamina.Max);

		AgentField layer = Array.Find(AgentObservation.ExtraFields.ToArray(), field => field.Name == "self.armour_layer");
		Assert.Equal(30, layer.Offset);
		Assert.Equal(1f, layer.Min);
		Assert.Equal(3f, layer.Max);

		AgentField drain = Array.Find(AgentObservation.ExtraFields.ToArray(), field => field.Name == "self.stamina_drain");
		Assert.Equal(32, drain.Offset);
		Assert.Equal(1f, drain.Min);
		Assert.Equal((float)AgentObservation.MaxStaminaDrain, drain.Max);
	}

	[Fact]
	public void TheKitBlockIsTheKitNormalized()
	{
		// The rifleman's kit: 4 of 5 magazines left, 12 of 24 pistol rounds, 2 grenades, the
		// light vest at 21 of 35, the helmet full, an arm guard pair at 15 of 30, two kicks up.
		ArmourSet pieces = ArmourSet.Full(BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.Arms);
		pieces.Vest.Points = 21;
		pieces.Arms.Points = 15;
		float[] values = Encode(self: new AgentSelfView
		{
			Grenades = 2, LoadScale = 0.88f, PrimaryReserve = 120, PrimaryReserveMax = 150,
			PistolReserve = 12, PistolReserveMax = 24, Pieces = pieces,
		}, weapon: new AgentWeaponView { KickRadians = 0.6f * MathF.PI / 180f });

		Assert.Equal(0.8f, At(values, "kit.reserve"), 5);
		Assert.Equal(0.5f, At(values, "kit.pistol_reserve"), 5);
		Assert.Equal(0.5f, At(values, "kit.grenades"), 5);
		Assert.Equal(1f, At(values, "kit.armour.helmet"), 5);
		Assert.Equal(0.6f, At(values, "kit.armour.vest"), 5);
		Assert.Equal(0f, At(values, "kit.armour.neck"));
		Assert.Equal(0.5f, At(values, "kit.armour.arms"), 5);
		Assert.Equal(0f, At(values, "kit.armour.groin"));
		Assert.Equal(0f, At(values, "kit.armour.legs"));
		Assert.Equal(0.88f / 1.12f, At(values, "kit.load_scale"), 5);
		Assert.Equal(0.12f, At(values, "kit.kick"), 5);

		// The vector's move-speed scale is still the product, clamped to 1: the kit's
		// own scale is where a lighter kit than the default shows.
		values = Encode(self: new AgentSelfView { MoveSpeedScale = 1.12f, LoadScale = 1.12f });
		Assert.Equal(1f, At(values, "self.move_speed_scale"));
		Assert.Equal(1f, At(values, "kit.load_scale"));
		values = Encode(self: new AgentSelfView { MoveSpeedScale = 1f, LoadScale = 1f });
		Assert.Equal(1f / 1.12f, At(values, "kit.load_scale"), 5);

		// Past 5° the kick is held at 1; four grenades are full.
		values = Encode(self: new AgentSelfView { Grenades = 4 }, weapon: new AgentWeaponView { KickRadians = 1f });
		Assert.Equal(1f, At(values, "kit.kick"));
		Assert.Equal(1f, At(values, "kit.grenades"));
	}

	[Fact]
	public void ThePistolsReserve_IsItsOwnWhateverIsInTheHands_AndNothingWithNoMagazines()
	{
		float[] values = Encode(self: new AgentSelfView { PistolReserve = 24, PistolReserveMax = 24 },
			weapon: new AgentWeaponView { Slot = SimConfig.LargeSlot });
		Assert.Equal(1f, At(values, "kit.pistol_reserve"));

		// No pistol magazines on the rig, or a pistol that reloads forever: nothing to count.
		values = Encode(self: new AgentSelfView { PistolReserve = 0, PistolReserveMax = 0 });
		Assert.Equal(0f, At(values, "kit.pistol_reserve"));
		values = Encode(self: new AgentSelfView { PistolReserve = -1, PistolReserveMax = 24 });
		Assert.Equal(0f, At(values, "kit.pistol_reserve"));
	}

	[Fact]
	public void TheReserveIsThePrimarysWhateverIsInTheHands()
	{
		// The pistol up, which reloads forever, and the primary with 60 of its 150: the
		// block says whether the primary is worth going back to.
		float[] values = Encode(
			self: new AgentSelfView { PrimaryReserve = 60, PrimaryReserveMax = 150 },
			weapon: new AgentWeaponView { Slot = SimConfig.SidearmSlot, Reserve = -1, ReserveMax = -1 });
		Assert.Equal(0.4f, At(values, "kit.reserve"), 5);

		// Dry is zero, with the pistol up or the primary.
		values = Encode(self: new AgentSelfView { PrimaryReserve = 0, PrimaryReserveMax = 150 },
			weapon: new AgentWeaponView { Reserve = -1, ReserveMax = -1 });
		Assert.Equal(0f, At(values, "kit.reserve"));

		// No primary, or a primary with no pouches, has nothing spare and never will:
		// empty, not a division by zero.
		values = Encode(self: new AgentSelfView { PrimaryReserve = 0, PrimaryReserveMax = 0 });
		Assert.Equal(0f, At(values, "kit.reserve"));

		// More than the kit holds is full.
		values = Encode(self: new AgentSelfView { PrimaryReserve = 270, PrimaryReserveMax = 150 });
		Assert.Equal(1f, At(values, "kit.reserve"));
	}

	[Fact]
	public void NoPieceIsZero_AsIsAPieceWithNoPointsLeft_AndTheExtrasTellThemApart()
	{
		float[] values = Encode(self: new AgentSelfView { Pieces = default });
		Assert.Equal(0f, At(values, "kit.armour.vest"));

		// A spent heavy vest: no points, still the tier — in the extras — and still its weight.
		ArmourSet spent = ArmourSet.Full(BodyArmourTier.None, BodyArmourTier.Heavy, ArmourModules.None);
		spent.Vest.Points = 0;
		values = Encode(self: new AgentSelfView { Pieces = spent });
		Assert.Equal(0f, At(values, "kit.armour.vest"));

		var extras = new float[AgentObservation.ExtraFloats];
		AgentObservation.EncodeExtras(new AgentSelfView { Pieces = spent }, default, extras);
		Assert.Equal(new[] { 3f, 0f, 100f }, extras[15..18]);
	}

	[Fact]
	public void TheLoadScaleIsHeldToTheSpeedLinesCapAndFloor()
	{
		AgentField field = default;
		foreach (AgentField candidate in AgentObservation.Fields)
		{
			if (candidate.Name == "kit.load_scale")
			{
				field = candidate;
			}
		}

		float[] values = Encode(self: new AgentSelfView { LoadScale = 0f });
		Assert.Equal(field.Min, At(values, "kit.load_scale"));
		Assert.Equal(0.625f, field.Min, 5);
		values = Encode(self: new AgentSelfView { LoadScale = 5f });
		Assert.Equal(field.Max, At(values, "kit.load_scale"));
	}

	[Fact]
	public void AJsonObservationNamesTheKitBlockBesideTheExtras()
	{
		var values = new float[AgentObservation.Floats];
		AgentObservation.Encode(default,
			new AgentSelfView { Grenades = 4, LoadScale = 1f, PrimaryReserve = 150, PrimaryReserveMax = 150 },
			new AgentWeaponView { Reserve = 150, ReserveMax = 150 }, Array.Empty<AgentContactView>(),
			Array.Empty<float>(), default, values);
		var extras = new float[AgentObservation.ExtraFloats];
		AgentObservation.EncodeExtras(new AgentSelfView { Grenades = 4 }, new AgentWeaponView { Reserve = 150 }, extras);

		var buffer = new ArrayBufferWriter<byte>(16384);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteObservation(writer, AgentObservation.Fields, values, AgentObservation.ExtraFields, extras);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement observation = document.RootElement.GetProperty("observation");
		Assert.Equal(1f, observation.GetProperty("kit.grenades").GetSingle());
		Assert.Equal(1f, observation.GetProperty("kit.reserve").GetSingle());
		Assert.Equal(4f, observation.GetProperty("self.grenades").GetSingle());
		Assert.Equal(150f, observation.GetProperty("weapon.reserve").GetSingle());

		// Without a kit, no kit is named: a strategist's, or a test's, observation.
		Assert.False(observation.TryGetProperty("self.build", out _));
	}

	[Fact]
	public void AJsonObservationNamesTheBuildAndTheRig()
	{
		// docs/LOADOUT_V2.md §9: self.build as a v2 kit spells it, self.rig as ten item names.
		LoadoutSelection kit = BotKitNames.RoleKit(BotRole.Marksman);
		var values = new float[AgentObservation.Floats];
		var extras = new float[AgentObservation.ExtraFloats];

		var buffer = new ArrayBufferWriter<byte>(16384);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			AgentJson.WriteObservation(writer, AgentObservation.Fields, values, AgentObservation.ExtraFields, extras,
				kit, PrimaryParts.Plan);
			writer.WriteEndObject();
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement observation = document.RootElement.GetProperty("observation");
		JsonElement build = observation.GetProperty("self.build");
		Assert.Equal("rifle", build.GetProperty("platform").GetString());
		Assert.Equal("308", build.GetProperty("receiver").GetString());
		Assert.Equal("marksman", build.GetProperty("barrel").GetString());
		Assert.Equal("standard", build.GetProperty("stock").GetString());
		Assert.Equal("sniper", build.GetProperty("optic").GetString());
		Assert.Equal("standard", build.GetProperty("magazine").GetString());
		Assert.Equal("semi", build.GetProperty("mode").GetString());

		var rig = new System.Collections.Generic.List<string>();
		foreach (JsonElement item in observation.GetProperty("self.rig").EnumerateArray())
		{
			rig.Add(item.GetString());
		}

		Assert.Equal(new[]
		{
			"primary", "primary", "primary", "primary", "primary", "grenade", "pistol", "pistol", "empty", "empty",
		}, rig);

		// The build reads back as the kit form reads it, so a policy can ask for what it wears.
		using JsonDocument again = JsonDocument.Parse($"{{\"build\": {build.GetRawText()}}}");
		Assert.True(AgentJson.TryReadKitV2(again.RootElement, PrimaryParts.Plan, out LoadoutSelection read, out _));
		Assert.Equal(kit.Build, read.Build);
	}
}
