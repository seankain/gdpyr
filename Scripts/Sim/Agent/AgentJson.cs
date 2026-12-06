using System;
using System.Buffers;
using System.Text.Json;

namespace Gdpyr.Sim.Agent;

/// <summary>
/// The JSON half of the control plane (docs/AGENT_API.md §4).
///
/// Written with <see cref="Utf8JsonWriter"/> rather than a serializer: nothing
/// here reflects over a type, so the same code runs in a trimmed export and in
/// the test project, and the bytes a client decodes are the bytes this file
/// spells out.
///
/// The observation schema is **fetched, not compiled**. There is no protobuf
/// toolchain, no code generation, and no version skew that fails silently: a
/// client that does not recognise <see cref="AgentProtocol.SchemaVersion"/>
/// refuses to decode rather than misreading a float.
/// </summary>
public static class AgentJson
{
	/// <summary>
	/// Writes the observation layout: ordered field names, shapes and
	/// normalization bounds, plus the button vocabulary and the event field names.
	/// </summary>
	public static void WriteSchema(Utf8JsonWriter writer)
	{
		writer.WriteStartObject("schema");
		writer.WriteString("schema_version", AgentProtocol.SchemaVersion);
		writer.WriteNumber("protocol_version", AgentProtocol.Version);

		writer.WriteStartObject("ground_observation");
		writer.WriteNumber("floats", AgentObservation.Floats);
		writer.WriteNumber("bytes", AgentObservation.Bytes);
		writer.WriteString("dtype", "float32");
		WriteFields(writer, AgentObservation.Fields);

		writer.WriteStartObject("contacts");
		writer.WriteNumber("max", AgentObservation.MaxContacts);
		writer.WriteNumber("floats_each", AgentObservation.ContactFloats);
		writer.WriteStartArray("fields");
		foreach (string name in ContactFields)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteEndObject();

		writer.WriteStartObject("rays");
		writer.WriteNumber("count", AgentObservation.Rays);
		writer.WriteNumber("half_angle_radians", AgentObservation.RayFanHalfAngleRadians);
		writer.WriteNumber("range_meters", AgentObservation.RayRangeMeters);
		writer.WriteEndObject();

		// Beyond the vector, in raw units (docs/LOADOUT.md §9): in every JSON observation,
		// and after a binary one's vector when the session asked for them at hello.
		writer.WriteStartObject("extras");
		writer.WriteNumber("floats", AgentObservation.ExtraFloats);
		writer.WriteNumber("flag", AgentObservation.ExtrasFlag);
		WriteFields(writer, AgentObservation.ExtraFields);
		writer.WriteEndObject();

		writer.WriteStartObject("scales");
		writer.WriteNumber("position_meters", AgentObservation.PositionScaleMeters);
		writer.WriteNumber("velocity_meters_per_second", AgentObservation.VelocityScaleMetersPerSecond);
		writer.WriteNumber("distance_meters", AgentObservation.DistanceScaleMeters);
		writer.WriteNumber("closing_speed_meters_per_second", AgentObservation.ClosingSpeedScaleMetersPerSecond);
		writer.WriteEndObject();
		writer.WriteEndObject();

		// ---- the strategist's vector (docs/AGENT_API.md §6.2) ----------------
		writer.WriteStartObject("strategist_observation");
		writer.WriteNumber("floats", AgentStrategistObservation.Floats);
		writer.WriteNumber("bytes", AgentStrategistObservation.Bytes);
		writer.WriteString("dtype", "float32");
		WriteFields(writer, AgentStrategistObservation.Fields);

		WriteBlock(writer, "units", AgentStrategistObservation.MaxUnits,
			AgentStrategistObservation.UnitFloats, UnitFields);
		WriteBlock(writer, "barracks", AgentStrategistObservation.MaxBarracks,
			AgentStrategistObservation.BarracksFloats, BarracksFields);
		WriteBlock(writer, "nodes", AgentStrategistObservation.MaxNodes,
			AgentStrategistObservation.NodeFloats, NodeFields);
		WriteBlock(writer, "contacts", AgentStrategistObservation.MaxContacts,
			AgentStrategistObservation.ContactFloats, StrategistContactFields);

		writer.WriteStartObject("scales");
		writer.WriteNumber("position_meters", AgentStrategistObservation.PositionScaleMeters);
		writer.WriteNumber("distance_meters", AgentStrategistObservation.DistanceScaleMeters);
		writer.WriteNumber("points", AgentStrategistObservation.PointsScale);
		writer.WriteNumber("units_lost", AgentStrategistObservation.UnitsLostScale);
		writer.WriteNumber("ghost_age_ticks", AgentStrategistObservation.GhostAgeScaleTicks);
		writer.WriteEndObject();
		writer.WriteEndObject();

		// ---- the optional planes (docs/AGENT_API.md §6.3) --------------------
		writer.WriteStartObject("feature_planes");
		writer.WriteNumber("size", AgentFeaturePlanes.Size);
		writer.WriteNumber("channels", AgentFeaturePlanes.Channels);
		writer.WriteNumber("floats", AgentFeaturePlanes.Floats);
		writer.WriteNumber("bytes", AgentFeaturePlanes.Bytes);
		writer.WriteString("layout", "row_major_channel_last");
		writer.WriteNumber("half_extent_meters", AgentFeaturePlanes.HalfExtentMeters);
		writer.WriteString("policy", "strategist");
		writer.WriteStartArray("channel_names");
		foreach (string name in AgentFeaturePlanes.ChannelNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteEndObject();

		writer.WriteStartObject("ground_action");
		writer.WriteNumber("bytes", AgentActionCodec.GroundSizeBytes);
		writer.WriteStartArray("buttons");
		foreach (string name in AgentActionCodec.ButtonNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteEndObject();

		writer.WriteStartObject("strategist_action");
		writer.WriteStartArray("commands");
		foreach (string name in CommandNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteStartArray("orders");
		foreach (string name in OrderNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteStartArray("structures");
		foreach (string name in StructureNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();

		// The side's squads and their commands (docs/SQUADS.md §9): a squad_order's kinds, a
		// squad command's modes, and the phases a squad_command record and list_squads name by
		// number, each the index in its list (a kind's number is its index plus one).
		writer.WriteStartArray("squad_orders");
		foreach (string name in SquadOrderNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteStartArray("squad_modes");
		foreach (string name in SquadModeNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteStartArray("squad_phases");
		foreach (string name in SquadPhaseNames)
		{
			writer.WriteStringValue(name);
		}
		writer.WriteEndArray();
		writer.WriteNumber("squads", SquadRoster.SquadCount);
		writer.WriteNumber("max_commands", AgentCommandList.MaxCommands);
		writer.WriteEndObject();

		writer.WriteStartObject("events");
		for (byte kind = 0; kind <= (byte)AgentEventSchema.Last; kind++)
		{
			var value = (AgentEventKind)kind;
			writer.WriteStartArray(AgentEventSchema.NameOf(value));
			foreach (string name in AgentEventSchema.FieldsOf(value))
			{
				if (name.Length > 0)
				{
					writer.WriteStringValue(name);
				}
			}
			writer.WriteEndArray();
		}
		writer.WriteEndObject();

		writer.WriteEndObject();
	}

	/// <summary>The per-contact field names, in the order the encoder writes them.</summary>
	public static readonly string[] ContactFields =
	{
		"is_player", "is_unit", "hostile", "bearing_sin", "bearing_cos", "elevation", "distance",
		"closing_speed", "lateral_speed", "health", "ticks_since_seen",
	};

	/// <summary>Per-unit field names in a strategist observation (docs/AGENT_API.md §6.2).</summary>
	public static readonly string[] UnitFields =
	{
		"alive", "tier_infantry", "tier_technical", "tier_tank", "x", "z", "health",
		"order_none", "order_move", "order_attack", "order_patrol", "order_defend",
		"has_target", "target_distance", "autonomy",
	};

	public static readonly string[] BarracksFields =
	{
		"x", "z", "queue_depth", "head_tier", "head_progress", "rally_x", "rally_z",
	};

	public static readonly string[] NodeFields =
	{
		"x", "z", "owner_neutral", "owner_ground", "owner_strategist", "contested", "capture_progress",
		"income_paid",
	};

	public static readonly string[] StrategistContactFields =
	{
		"x", "z", "visible", "ticks_since_seen", "is_player", "is_strategist",
	};

	/// <summary>
	/// Every command a strategist seat may name (docs/AGENT_API.md §7.4): since squads, standing
	/// production and the side's squads too (docs/SQUADS.md §9), appended.
	/// </summary>
	public static readonly string[] CommandNames =
	{
		"order", "build", "cancel", "rally", "noop", "construct", "embark", "unload", "autonomy", "autonomy_default",
		"production", "production_paused", "production_reserve", "squad", "disband", "squad_order",
	};

	/// <summary>
	/// The kinds a <c>squad_order</c> command may name (docs/SQUADS.md §6, §9): name <c>i</c> is
	/// <see cref="SquadCommandKind"/> <c>i + 1</c>, the number a <c>squad_command</c> record and
	/// <c>list_squads</c> carry. The five plain orders share <see cref="OrderKind"/>'s numbers.
	/// </summary>
	public static readonly string[] SquadOrderNames =
		{ "move", "attack", "patrol", "defend", "stop", "take", "assault" };

	/// <summary>What a <c>squad</c> command's <c>mode</c> may be, by <see cref="RosterMode"/>'s number.</summary>
	public static readonly string[] SquadModeNames = { "set", "add", "remove" };

	/// <summary>A Take's or an Assault's phase by <see cref="RosterPhase"/>'s number; a plain order has none.</summary>
	public static readonly string[] SquadPhaseNames = { "none", "gathering", "striking", "holding", "done" };

	/// <summary>
	/// What a <c>production_rule</c> record's <c>act</c> says happened, by number
	/// (<see cref="AgentEventSchema.ProductionRuleSet"/> and on).
	/// </summary>
	public static readonly string[] ProductionActNames = { "set", "changed", "removed", "queued" };

	/// <summary>A <c>squad_order</c> kind by name: false for a name that is not one of the seven, which skips the command.</summary>
	public static bool TrySquadOrder(string name, out SquadCommandKind kind)
	{
		int index = name == null ? -1 : Array.IndexOf(SquadOrderNames, name);
		kind = index < 0 ? SquadCommandKind.None : (SquadCommandKind)(index + 1);
		return index >= 0;
	}

	/// <summary>A <c>squad</c> command's mode by name: false for one that is not set, add or remove, which skips the command.</summary>
	public static bool TrySquadMode(string name, out RosterMode mode)
	{
		int index = name == null ? -1 : Array.IndexOf(SquadModeNames, name);
		mode = index < 0 ? RosterMode.Set : (RosterMode)index;
		return index >= 0;
	}

	/// <summary>A squad command kind's name, as <c>list_squads</c> writes it: <c>none</c> for no standing command.</summary>
	public static string SquadCommandName(SquadCommandKind kind) =>
		kind is >= SquadCommandKind.Move and <= SquadCommandKind.Assault ? SquadOrderNames[(int)kind - 1] : "none";

	/// <summary>A phase's name, as <c>list_squads</c> writes it.</summary>
	public static string SquadPhaseName(RosterPhase phase) =>
		(int)phase < SquadPhaseNames.Length ? SquadPhaseNames[(int)phase] : "none";

	/// <summary>The modes an <c>autonomy</c> or <c>autonomy_default</c> command, or a spawn, may name (docs/TACTICS.md §5.9).</summary>
	public static readonly string[] AutonomyNames = { MicroAutonomyNames.Off, MicroAutonomyNames.On };

	/// <summary>
	/// The structures a <c>construct</c> command may name, in structure-catalog order
	/// (docs/NETCODE.md §10.5). A command may also name one by its index.
	/// </summary>
	public static readonly string[] StructureNames = { "pillbox", "sandbag_wall", "sniper_tower", "outpost" };

	/// <summary>
	/// Every order kind a command may name. <c>stop</c> is a command and never a stored state;
	/// <c>strike</c> is given only to the units of the command that carry a charge — the
	/// scout drone (docs/OUTPOST.md §3.3).
	/// </summary>
	public static readonly string[] OrderNames = { "move", "attack", "patrol", "defend", "stop", "strike" };

	/// <summary>
	/// The crew vehicles by <see cref="CrewVehicleKind"/>, as the <c>vehicle</c> op, a
	/// vehicle spawn and <c>list_vehicles</c> name them (docs/GROUND_VEHICLES.md §11): the
	/// definitions' <c>Name</c>, which <c>CrewVehicleResourceTests</c> holds the kiosk's
	/// names to. An op may also name one by its index.
	/// </summary>
	public static readonly string[] VehicleNames = { "4x4", "helicopter" };

	/// <summary>
	/// The seats by <see cref="SeatRole"/>, as a harness seat placement names them and
	/// <c>list_vehicles</c> reports them: the controls (the 4x4's driver and the
	/// helicopter's pilot alike), the gun, a passenger's.
	/// </summary>
	public static readonly string[] SeatRoleNames = { "driver", "gunner", "passenger" };

	/// <summary>A kiosk line's status by <see cref="KioskStatus"/>, as <c>list_vehicles</c> reports it.</summary>
	public static readonly string[] KioskStatusNames = { "ready", "out", "counting", "disabled" };

	/// <summary>A crew vehicle's kind by name or by index; false for anything else, which the server refuses.</summary>
	public static bool TryParseVehicle(string name, out byte kind)
	{
		for (int i = 0; i < VehicleNames.Length; i++)
		{
			if (name == VehicleNames[i] || name == i.ToString(System.Globalization.CultureInfo.InvariantCulture))
			{
				kind = (byte)i;
				return true;
			}
		}

		kind = byte.MaxValue;
		return false;
	}

	/// <summary>A seat role by name, <c>pilot</c> being the helicopter's word for the controls; false for anything else.</summary>
	public static bool TryParseSeatRole(string name, out SeatRole role)
	{
		for (int i = 0; i < SeatRoleNames.Length; i++)
		{
			if (name == SeatRoleNames[i])
			{
				role = (SeatRole)i;
				return true;
			}
		}

		role = SeatRole.Driver;
		return name == "pilot";
	}

	/// <summary>A crew vehicle's kind as the API spells it; its index for one this build has no name for.</summary>
	public static string VehicleName(byte kind) =>
		kind < VehicleNames.Length ? VehicleNames[kind] : kind.ToString(System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>
	/// One crew vehicle as <c>list_vehicles</c> reports it (docs/GROUND_VEHICLES.md §11), from
	/// the record the wire carries (§7.1), so the op says what a client is told and to the
	/// same resolution: slot, kind, position, yaw, health, speed, destroyed, airborne, and
	/// each seat's role and peer (0 for empty), <paramref name="seats"/> of them.
	/// <paramref name="fromKiosk"/> is whether it counts against its kind's cap.
	/// </summary>
	public static void WriteVehicle(Utf8JsonWriter writer, in CrewVehicleRecord record,
		ReadOnlySpan<CrewSeat> seats, bool fromKiosk)
	{
		writer.WriteStartObject();
		writer.WriteNumber("slot", record.Slot);
		writer.WriteString("type", VehicleName(record.KindId));
		writer.WriteNumber("x", record.Position.X);
		writer.WriteNumber("y", record.Position.Y);
		writer.WriteNumber("z", record.Position.Z);
		writer.WriteNumber("yaw", record.Yaw);
		writer.WriteNumber("health", record.Health);
		writer.WriteNumber("speed", record.Velocity.Length());
		writer.WriteBoolean("destroyed", record.Destroyed);
		writer.WriteBoolean("airborne", record.Airborne);
		writer.WriteBoolean("from_kiosk", fromKiosk);
		writer.WriteStartArray("seats");
		for (int seat = 0; seat < seats.Length && seat < CrewLayout.MaxSeats; seat++)
		{
			writer.WriteStartObject();
			int role = (int)seats[seat].Role;
			writer.WriteString("role", role < SeatRoleNames.Length ? SeatRoleNames[role] : "unknown");
			writer.WriteNumber("peer", record.SeatPeer(seat));
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
		writer.WriteEndObject();
	}

	/// <summary>One kind's line at the kiosk (§7.1), as <c>list_vehicles</c> reports it.</summary>
	public static void WriteKioskLine(Utf8JsonWriter writer, byte kind, in KioskLine line)
	{
		writer.WriteStartObject();
		writer.WriteString("type", VehicleName(kind));
		writer.WriteString("status", (int)line.Status < KioskStatusNames.Length ? KioskStatusNames[(int)line.Status] : "unknown");
		writer.WriteNumber("seconds_left", line.SecondsLeft);
		writer.WriteEndObject();
	}

	/// <summary>
	/// Reads a kit from a request — the <c>spawn</c> op's <c>kit</c>, a scenario seat's —
	/// as <c>{"primary":"rifle","magazines":0,"grenades":3,"armour":"light"}</c>
	/// (docs/LOADOUT.md §9). A field left out is the default kit's: rifle, five
	/// magazines, three grenades, the light armour layer (docs/ARMOUR_LAYERS.md §6). Only
	/// the shapes are checked here; whether the kit keeps the loadout's rules is
	/// <see cref="Loadout.TryParse"/>'s, which is handed what this reads.
	/// </summary>
	public static bool TryReadKit(JsonElement kit, out string primary, out int magazines, out int grenades,
		out string armour, out string error)
	{
		primary = "rifle";
		magazines = Loadout.DefaultMagazines;
		grenades = Loadout.DefaultGrenades;
		armour = ArmourLayers.NameOf(ArmourLayers.Default);
		error = null;

		if (kit.ValueKind != JsonValueKind.Object)
		{
			error = "'kit' is an object";
			return false;
		}

		foreach (JsonProperty field in kit.EnumerateObject())
		{
			switch (field.Name)
			{
				case "primary" when field.Value.ValueKind == JsonValueKind.String:
					primary = field.Value.GetString();
					break;
				case "armour" when field.Value.ValueKind == JsonValueKind.String:
					armour = field.Value.GetString();
					break;
				case "magazines" when field.Value.ValueKind == JsonValueKind.Number
					&& field.Value.TryGetInt32(out int count):
					magazines = count;
					break;
				case "grenades" when field.Value.ValueKind == JsonValueKind.Number
					&& field.Value.TryGetInt32(out int count):
					grenades = count;
					break;
				case "primary" or "armour":
					error = $"'kit.{field.Name}' is a name";
					return false;
				case "magazines" or "grenades":
					error = $"'kit.{field.Name}' is a whole number";
					return false;
				default:
					error = $"'kit' has no field '{field.Name}'; it takes primary, magazines, grenades and armour";
					return false;
			}
		}

		return true;
	}

	// ---- the kit's v2 form (docs/LOADOUT_V2.md §9) -------------------------------

	/// <summary>The helmets a v2 kit may name, by <see cref="BodyArmourTier"/>: none, standard (light), —, heavy.</summary>
	public static readonly string[] HelmetNames = { "none", "standard", null, "heavy" };

	/// <summary>The modules a v2 kit may name, in <see cref="ArmourModules"/>' bit order.</summary>
	public static readonly string[] ModuleNames = { "neck", "arms", "groin", "legs" };

	/// <summary>A rig slot's item as a v2 kit names it, by <see cref="RigItem"/>; null or <c>empty</c> is empty.</summary>
	public static readonly string[] RigItemNames = { "empty", "primary", "pistol", "grenade" };

	/// <summary>
	/// Whether a kit object is in the v2 form (docs/LOADOUT_V2.md §9): it names a <c>build</c>
	/// or a <c>rig</c>, or its <c>armour</c> is an object rather than a layer's name. A kit that
	/// names only its armour layer is the old form's, which reads it the same.
	/// </summary>
	public static bool IsKitV2(JsonElement kit) =>
		kit.ValueKind == JsonValueKind.Object
		&& (kit.TryGetProperty("build", out _) || kit.TryGetProperty("rig", out _)
			|| (kit.TryGetProperty("armour", out JsonElement armour) && armour.ValueKind == JsonValueKind.Object));

	/// <summary>
	/// Reads a kit in the v2 form (docs/LOADOUT_V2.md §9):
	/// <c>{"build": {"platform": "rifle", "receiver": "308", "barrel": "marksman", "stock": "standard",
	/// "optic": "sniper", "magazine": "standard", "mode": "semi"}, "armour": "medium",
	/// "rig": ["primary", …, null]}</c>. Each part is named as <paramref name="parts"/> names it; a
	/// pump takes <c>tube</c> in place of an optic and a magazine. The armour is a layer's name —
	/// light, medium or heavy (docs/ARMOUR_LAYERS.md §6); the pieces object written before the
	/// layers, <c>{"helmet": "standard", "vest": "medium", "modules": ["neck"]}</c>, still reads,
	/// as the pieces it names, which the validator then holds to a layer's. What is left out is
	/// the default kit's (LR-D10): the default build, or the platform's default; the light layer;
	/// the default rig. A rig lists up to ten slots, C1 first.
	///
	/// Only the shape is checked here: a name that is not one, a field that is not a field. A kit
	/// that breaks a loadout rule — a compact pump barrel over the full tube, five grenades,
	/// pieces that are no layer's — is read as asked, for the validator to refuse with its reason
	/// (<see cref="Loadout.Check"/>).
	/// </summary>
	public static bool TryReadKitV2(JsonElement kit, PrimaryParts parts, out LoadoutSelection read, out string error)
	{
		ArgumentNullException.ThrowIfNull(parts);
		read = Loadout.DefaultKit;
		error = null;
		if (kit.ValueKind != JsonValueKind.Object)
		{
			error = "'kit' is an object";
			return false;
		}

		foreach (JsonProperty field in kit.EnumerateObject())
		{
			switch (field.Name)
			{
				case "build":
					if (!TryReadBuild(field.Value, parts, out read.Build, out error))
					{
						return false;
					}

					break;
				case "armour":
					if (!TryReadArmour(field.Value, ref read, out error))
					{
						return false;
					}

					break;
				case "rig":
					if (!TryReadRig(field.Value, out read.Rig, out error))
					{
						return false;
					}

					break;
				default:
					error = $"'kit' has no field '{field.Name}'; in its v2 form it takes build, armour and rig";
					return false;
			}
		}

		return true;
	}

	/// <summary>Writes a kit's v2 form beside the old one (docs/LOADOUT_V2.md §9: the agent's JSON is additive).</summary>
	public static void WriteKitV2(Utf8JsonWriter writer, in LoadoutSelection kit, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		WriteBuild(writer, "build", kit.Build, parts);

		// The layer's name (docs/ARMOUR_LAYERS.md §6): its pieces follow from it.
		writer.WriteString("armour", ArmourLayers.NameOf(ArmourLayers.LayerOf(kit)));

		writer.WriteStartArray("rig");
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			RigItem item = kit.Rig[slot];
			if (item == RigItem.Empty)
			{
				writer.WriteNullValue();
			}
			else
			{
				writer.WriteStringValue(RigItemNames[(int)item]);
			}
		}

		writer.WriteEndArray();
	}

	/// <summary>
	/// A build as an object named <paramref name="name"/>: its platform and each part by the
	/// name <paramref name="parts"/> gives it, as a v2 kit spells it — the platform alone for
	/// no primary.
	/// </summary>
	public static void WriteBuild(Utf8JsonWriter writer, string name, in PrimaryBuild asked, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(parts);
		PrimaryBuild build = PrimaryBuild.Sanitize(asked, parts);
		writer.WriteStartObject(name);
		writer.WriteString("platform", build.Platform switch
		{
			Platform.Rifle => "rifle",
			Platform.Pump => "pump",
			_ => "none",
		});
		ReceiverPart receiver = parts.Receiver(build.Platform, build.Receiver);
		if (receiver != null)
		{
			writer.WriteString("receiver", receiver.Name);
			writer.WriteString("barrel", parts.Barrels(build.Platform)[build.Barrel].Name);
			writer.WriteString("stock", parts.Stocks(build.Platform)[build.Stock].Name);
			if (build.Platform == Platform.Rifle)
			{
				writer.WriteString("optic", parts.Optics[build.Optic].Name);
				writer.WriteString("magazine", NameAt(parts.MagazineNames, build.Magazine));
				writer.WriteString("mode", build.StartMode == FireMode.Semi ? "semi" : "auto");
			}
			else
			{
				writer.WriteString("tube", NameAt(parts.TubeNames, build.Tube));
			}
		}

		writer.WriteEndObject();
	}

	/// <summary>
	/// The kit a ground observation names beside its floats (docs/LOADOUT_V2.md §9,
	/// gdpyr-agent-obs-5): <c>self.build</c>, the build as a v2 kit spells it, and
	/// <c>self.rig</c>, the ten slots' items, C1 first, <c>empty</c> for an empty one. Each
	/// piece's tier, points and full points are extras (<c>self.armour.vest.points</c>, …),
	/// so a binary observation can carry them too.
	/// </summary>
	public static void WriteKitObservation(Utf8JsonWriter writer, in LoadoutSelection kit, PrimaryParts parts)
	{
		WriteBuild(writer, "self.build", kit.Build, parts);
		writer.WriteStartArray("self.rig");
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			writer.WriteStringValue(RigItemNames[Math.Clamp((int)kit.Rig[slot], 0, RigItemNames.Length - 1)]);
		}

		writer.WriteEndArray();
	}

	private static bool TryReadBuild(JsonElement value, PrimaryParts parts, out PrimaryBuild build, out string error)
	{
		build = PrimaryBuild.Default;
		error = null;
		if (value.ValueKind != JsonValueKind.Object)
		{
			error = "'kit.build' is an object";
			return false;
		}

		Platform platform = Platform.Rifle;
		if (value.TryGetProperty("platform", out JsonElement named))
		{
			int index = IndexOfName(named, new[] { "none", "rifle", "pump" });
			if (index < 0)
			{
				error = $"'kit.build.platform' is none, rifle or pump, not {named}";
				return false;
			}

			platform = (Platform)index;
		}

		build = platform switch
		{
			Platform.None => PrimaryBuild.None,
			Platform.Pump => PrimaryBuild.DefaultPump,
			_ => PrimaryBuild.Default,
		};

		foreach (JsonProperty field in value.EnumerateObject())
		{
			if (field.Name == "platform")
			{
				continue;
			}

			if (platform == Platform.None)
			{
				error = $"'kit.build' with no primary has no '{field.Name}'";
				return false;
			}

			string[] names = field.Name switch
			{
				"receiver" => Names(platform == Platform.Pump ? parts.PumpReceivers : parts.RifleReceivers),
				"barrel" => Names(parts.Barrels(platform)),
				"stock" => Names(parts.Stocks(platform)),
				"optic" when platform == Platform.Rifle => Names(parts.Optics),
				"magazine" when platform == Platform.Rifle => parts.MagazineNames,
				"tube" when platform == Platform.Pump => parts.TubeNames,
				"mode" when platform == Platform.Rifle => new[] { "semi", "auto" },
				_ => null,
			};

			if (names == null)
			{
				error = platform == Platform.Rifle
					? $"'kit.build' has no field '{field.Name}'; a rifle takes receiver, barrel, stock, optic, magazine and mode"
					: $"'kit.build' has no field '{field.Name}'; a pump takes receiver, barrel, stock and tube";
				return false;
			}

			int index = IndexOfName(field.Value, names);
			if (index < 0)
			{
				error = $"'kit.build.{field.Name}' is one of {string.Join(", ", names)}, not {field.Value}";
				return false;
			}

			switch (field.Name)
			{
				case "receiver": build.Receiver = (byte)index; break;
				case "barrel": build.Barrel = (byte)index; break;
				case "stock": build.Stock = (byte)index; break;
				case "optic": build.Optic = (byte)index; break;
				case "magazine": build.Magazine = (byte)index; break;
				case "tube": build.Tube = (byte)index; break;
				case "mode": build.StartMode = index == 0 ? FireMode.Semi : FireMode.Auto; break;
			}
		}

		return true;
	}

	private static bool TryReadArmour(JsonElement value, ref LoadoutSelection kit, out string error)
	{
		error = null;
		if (value.ValueKind == JsonValueKind.String)
		{
			// A layer by name (docs/ARMOUR_LAYERS.md §6): the whole of the armour.
			if (!ArmourLayers.TryParse(value.GetString(), out BodyArmourTier layer))
			{
				error = $"'kit.armour' is one of {string.Join(", ", ArmourLayers.Names)}, not {value}";
				return false;
			}

			kit = ArmourLayers.Wear(kit, layer);
			return true;
		}

		if (value.ValueKind != JsonValueKind.Object)
		{
			error = $"'kit.armour' is a layer's name, one of {string.Join(", ", ArmourLayers.Names)}";
			return false;
		}

		// The pieces, as kits were written before the layers: read as named, and held to a
		// layer's by the validator.

		foreach (JsonProperty field in value.EnumerateObject())
		{
			switch (field.Name)
			{
				case "helmet":
				{
					int index = IndexOfName(field.Value, HelmetNames);
					if (index < 0)
					{
						error = $"'kit.armour.helmet' is none, standard or heavy, not {field.Value}";
						return false;
					}

					kit.Helmet = (BodyArmourTier)index;
					break;
				}

				case "vest":
				{
					int index = IndexOfName(field.Value, Loadout.ArmourNames);
					if (index < 0)
					{
						error = $"'kit.armour.vest' is one of {string.Join(", ", Loadout.ArmourNames)}, not {field.Value}";
						return false;
					}

					kit.Armour = (BodyArmourTier)index;
					break;
				}

				case "modules" when field.Value.ValueKind == JsonValueKind.Array:
				{
					var modules = ArmourModules.None;
					foreach (JsonElement module in field.Value.EnumerateArray())
					{
						int index = IndexOfName(module, ModuleNames);
						if (index < 0)
						{
							error = $"'kit.armour.modules' names {string.Join(", ", ModuleNames)}, not {module}";
							return false;
						}

						modules |= (ArmourModules)(1 << index);
					}

					kit.Modules = modules;
					break;
				}

				default:
					error = $"'kit.armour' has no field '{field.Name}' of that type; it takes helmet, vest and a modules array";
					return false;
			}
		}

		return true;
	}

	private static bool TryReadRig(JsonElement value, out Rig rig, out string error)
	{
		rig = Rig.Empty;
		error = null;
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > Rig.Slots)
		{
			error = $"'kit.rig' is an array of up to {Rig.Slots} slots, C1 to C4 then W1 to W6";
			return false;
		}

		int slot = 0;
		foreach (JsonElement item in value.EnumerateArray())
		{
			int index = item.ValueKind == JsonValueKind.Null ? 0 : IndexOfName(item, RigItemNames);
			if (index < 0)
			{
				error = $"'kit.rig' slot {Rig.SlotName(slot)} is one of {string.Join(", ", RigItemNames)} or null, not {item}";
				return false;
			}

			rig[slot++] = (RigItem)index;
		}

		return true;
	}

	private static string[] Names(ReceiverPart[] receivers) => Array.ConvertAll(receivers, r => r.Name);

	private static string[] Names(BarrelPart[] parts) => Array.ConvertAll(parts, p => p.Name);

	private static string[] Names(StockPart[] parts) => Array.ConvertAll(parts, p => p.Name);

	private static string[] Names(OpticPart[] parts) => Array.ConvertAll(parts, p => p.Name);

	private static string NameAt(string[] names, int index) => index >= 0 && index < names.Length ? names[index] : null;

	/// <summary>Where a string names one of <paramref name="names"/>, ignoring case and with <c>_</c> for a space; -1 for none.</summary>
	private static int IndexOfName(JsonElement value, string[] names)
	{
		if (value.ValueKind != JsonValueKind.String)
		{
			return -1;
		}

		string name = value.GetString()?.Replace('_', ' ');
		for (int i = 0; i < names.Length; i++)
		{
			if (names[i] != null && string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>Writes one event as the object docs/AGENT_API.md §8 shows.</summary>
	public static void WriteEvent(Utf8JsonWriter writer, in AgentEvent record)
	{
		writer.WriteStartObject();
		writer.WriteString("kind", AgentEventSchema.NameOf(record.Kind));
		writer.WriteNumber("tick", record.Tick);

		ReadOnlySpan<string> fields = AgentEventSchema.FieldsOf(record.Kind);
		if (fields.Length >= AgentEventSchema.BaseSlots)
		{
			WriteSlot(writer, fields[0], record.A);
			WriteSlot(writer, fields[1], record.B);
			WriteSlot(writer, fields[2], record.C);
			WriteSlot(writer, fields[3], record.X);
			WriteSlot(writer, fields[4], record.Y);
			WriteSlot(writer, fields[5], record.Z);
		}

		if (fields.Length >= AgentEventSchema.WideSlots)
		{
			WriteSlot(writer, fields[6], record.D);
			WriteSlot(writer, fields[7], record.W);
		}

		if (fields.Length >= AgentEventSchema.MaxSlots)
		{
			WriteSlot(writer, fields[8], record.E);
		}

		writer.WriteEndObject();
	}

	/// <summary>
	/// Writes an observation as named fields rather than as an offset into a float
	/// array — what makes a playtest assertion read
	/// <c>observation.self.health</c> (docs/AGENT_API.md §9.2).
	/// </summary>
	public static void WriteObservation(Utf8JsonWriter writer, ReadOnlySpan<float> values) =>
		WriteObservation(writer, AgentObservation.Fields, values);

	/// <summary>
	/// Writes an observation in whichever layout its seat's policy kind uses, with the
	/// fields beyond its vector, when the kind has any, in the same object
	/// (<see cref="AgentObservation.ExtraFields"/>).
	/// </summary>
	public static void WriteObservation(Utf8JsonWriter writer, ReadOnlySpan<AgentField> fields,
		ReadOnlySpan<float> values, ReadOnlySpan<AgentField> extraFields = default,
		ReadOnlySpan<float> extras = default) =>
		WriteObservation(writer, fields, values, extraFields, extras, null, null);

	/// <summary>
	/// A ground observation: <see cref="WriteObservation(Utf8JsonWriter, ReadOnlySpan{AgentField}, ReadOnlySpan{float}, ReadOnlySpan{AgentField}, ReadOnlySpan{float})"/>
	/// with the kit worn named beside the floats (<see cref="WriteKitObservation"/>), when
	/// <paramref name="kit"/> is given.
	/// </summary>
	public static void WriteObservation(Utf8JsonWriter writer, ReadOnlySpan<AgentField> fields,
		ReadOnlySpan<float> values, ReadOnlySpan<AgentField> extraFields, ReadOnlySpan<float> extras,
		LoadoutSelection? kit, PrimaryParts parts)
	{
		writer.WriteStartObject("observation");
		foreach (AgentField field in fields)
		{
			if (field.Offset + field.Count > values.Length)
			{
				break;
			}

			if (field.Count == 1)
			{
				writer.WriteNumber(field.Name, values[field.Offset]);
				continue;
			}

			writer.WriteStartArray(field.Name);
			for (int i = 0; i < field.Count; i++)
			{
				writer.WriteNumberValue(values[field.Offset + i]);
			}
			writer.WriteEndArray();
		}

		// Every extra is one float, so it is named plainly.
		foreach (AgentField field in extraFields)
		{
			if (field.Offset < extras.Length)
			{
				writer.WriteNumber(field.Name, extras[field.Offset]);
			}
		}

		if (kit is { } worn && parts != null)
		{
			WriteKitObservation(writer, worn, parts);
		}

		writer.WriteEndObject();
	}

	/// <summary>
	/// Writes the feature planes as a flat array in the layout the schema publishes
	/// — row major, channel last (docs/AGENT_API.md §6.3).
	///
	/// Flat rather than nested: a JSON observation is what a coding agent reads by
	/// name, and nobody writes a playtest assertion against cell [17][3][1]. A
	/// policy that wants the grid takes the binary lane.
	/// </summary>
	public static void WritePlanes(Utf8JsonWriter writer, ReadOnlySpan<float> grid)
	{
		writer.WriteStartArray("planes");
		for (int i = 0; i < grid.Length; i++)
		{
			writer.WriteNumberValue(grid[i]);
		}

		writer.WriteEndArray();
	}

	private static void WriteFields(Utf8JsonWriter writer, ReadOnlySpan<AgentField> fields)
	{
		writer.WriteStartArray("fields");
		foreach (AgentField field in fields)
		{
			writer.WriteStartObject();
			writer.WriteString("name", field.Name);
			writer.WriteNumber("offset", field.Offset);
			writer.WriteNumber("count", field.Count);
			writer.WriteNumber("min", field.Min);
			writer.WriteNumber("max", field.Max);
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
	}

	/// <summary>One repeated block of a vector: how many records, how wide, and what each float is.</summary>
	private static void WriteBlock(Utf8JsonWriter writer, string name, int max, int floatsEach,
		string[] fields)
	{
		writer.WriteStartObject(name);
		writer.WriteNumber("max", max);
		writer.WriteNumber("floats_each", floatsEach);
		writer.WriteStartArray("fields");
		foreach (string field in fields)
		{
			writer.WriteStringValue(field);
		}

		writer.WriteEndArray();
		writer.WriteEndObject();
	}

	/// <summary>An error frame's body: a machine-readable code and a sentence for a person.</summary>
	public static byte[] Error(string code, string message)
	{
		var buffer = new ArrayBufferWriter<byte>(128);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			writer.WriteString("op", "error");
			writer.WriteString("code", code);
			writer.WriteString("message", message);
			writer.WriteEndObject();
		}

		return buffer.WrittenSpan.ToArray();
	}

	/// <summary>The statuses a rule reports in <c>list_production</c>, by <see cref="ProductionStatus"/>'s number.</summary>
	public static readonly string[] ProductionStatusNames =
	{
		"pending", "queued", "waiting_entry", "waiting_queue", "waiting_field", "waiting_points", "held_back", "paused",
		"refused",
	};

	/// <summary>
	/// The body of <c>list_squads</c> (docs/SQUADS.md §9): every one of the side's eight squads,
	/// numbered 1–8 as on screen, with its owner (0 for nobody), its members' unit ids and which
	/// of them are detached by a direct order, its standing command and phase by name, the
	/// seconds since the command, where it gathers (<c>null</c> without a staging point), its
	/// target (<c>null</c> without a command), the contact it names, and the orders from anybody
	/// else to its attached members since the command. <paramref name="scratch"/> holds one
	/// squad's members while they are written.
	/// </summary>
	public static void WriteSquads(Utf8JsonWriter writer, SquadRoster roster, uint tick, Span<ushort> scratch)
	{
		writer.WriteStartArray("squads");
		for (int s = 0; roster != null && s < SquadRoster.SquadCount; s++)
		{
			RosterSquad squad = roster.At(s);
			RosterCommand command = squad.Command;
			writer.WriteStartObject();
			writer.WriteNumber("squad", s + 1);
			writer.WriteNumber("owner", squad.Owner);

			int members = roster.MembersOf(s, scratch);
			writer.WriteStartArray("members");
			for (int m = 0; m < members; m++)
			{
				writer.WriteNumberValue(scratch[m]);
			}

			writer.WriteEndArray();
			members = roster.MembersOf(s, scratch, RosterFilter.Detached);
			writer.WriteStartArray("detached");
			for (int m = 0; m < members; m++)
			{
				writer.WriteNumberValue(scratch[m]);
			}

			writer.WriteEndArray();
			bool commanded = command.Kind != SquadCommandKind.None;
			writer.WriteString("command", SquadCommandName(command.Kind));
			writer.WriteString("phase", SquadPhaseName(command.Phase));
			writer.WriteNumber("seconds",
				commanded && tick >= command.Tick ? (tick - command.Tick) / (float)SimConfig.TickRate : 0f);
			WritePoint(writer, "staging", commanded && command.HasStaging, command.StagingPoint.X,
				command.StagingPoint.Z);
			WritePoint(writer, "target", commanded, command.Target.X, command.Target.Z);
			writer.WriteNumber("target_owner", commanded ? command.TargetOwnerId : OwnerId.None);
			writer.WriteNumber("foreign", squad.ForeignOrders);
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
	}

	/// <summary>
	/// The body of <c>list_production</c> (docs/SQUADS.md §9): whether the rules are paused, the
	/// reserve, and each rule — its site as a command names it (<c>barracks</c>, or <c>slot</c>
	/// for a training structure), the unit, the interval, the squad (1–8, 0 for none), its status
	/// by name, the tick it is next due and the seconds to it from <paramref name="tick"/>, and the
	/// peer it acts as.
	/// </summary>
	public static void WriteProduction(Utf8JsonWriter writer, ProductionRules rules, uint tick)
	{
		writer.WriteBoolean("paused", rules?.Paused ?? false);
		writer.WriteNumber("reserve", rules?.Reserve ?? 0);
		writer.WriteStartArray("rules");
		for (int r = 0; rules != null && r < ProductionRules.Capacity; r++)
		{
			ProductionRule rule = rules.At(r);
			if (!rule.Active)
			{
				continue;
			}

			writer.WriteStartObject();
			writer.WriteNumber("rule", r);
			writer.WriteNumber(rule.Site.Kind == ProductionSiteKind.Barracks ? "barracks" : "slot", rule.Site.Index);
			writer.WriteNumber("tier", rule.Kind);
			writer.WriteNumber("every", rule.IntervalSeconds);
			writer.WriteNumber("squad", rule.Squad);
			writer.WriteString("status",
				(int)rule.Status < ProductionStatusNames.Length ? ProductionStatusNames[(int)rule.Status] : "pending");
			writer.WriteNumber("next_tick", rule.NextTick);
			writer.WriteNumber("next_seconds",
				rule.NextTick > tick ? (rule.NextTick - tick) / (float)SimConfig.TickRate : 0f);
			writer.WriteNumber("setter", rule.Setter);
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
	}

	/// <summary>An <c>[x, z]</c> pair, or <c>null</c> when there is none.</summary>
	private static void WritePoint(Utf8JsonWriter writer, string name, bool present, float x, float z)
	{
		if (!present)
		{
			writer.WriteNull(name);
			return;
		}

		writer.WriteStartArray(name);
		writer.WriteNumberValue(x);
		writer.WriteNumberValue(z);
		writer.WriteEndArray();
	}

	private static void WriteSlot(Utf8JsonWriter writer, string name, int value)
	{
		if (name.Length > 0)
		{
			writer.WriteNumber(name, value);
		}
	}

	private static void WriteSlot(Utf8JsonWriter writer, string name, float value)
	{
		if (name.Length > 0)
		{
			writer.WriteNumber(name, value);
		}
	}
}
