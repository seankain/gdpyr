using System;
using System.Globalization;
using System.Text.Json;

namespace Gdpyr.Sim.Agent;

/// <summary>
/// A strategist action's commands, read off the control plane into a seat's
/// <see cref="AgentCommandList"/> (docs/AGENT_API.md §7.4). Engine-free, so the parsing a
/// policy's JSON gets is the parsing the tests hold.
///
/// **Total and forgiving in one direction only.** A <c>cmd</c> the schema does not name is
/// skipped, the way an unknown button name is, and so is a <c>mode</c> or a squad order's
/// <c>kind</c> it does not name: a policy built against a newer schema must degrade, not
/// disconnect (<c>AgentActionCodec.ButtonFromName</c>). Everything that is named is passed on
/// whole, numbers out of range included, for the server's checks — the ones a person's request
/// gets — to refuse and count in <c>UnitManager.RejectedOrders</c>.
/// </summary>
public static class AgentCommandParser
{
	/// <summary>
	/// Reads one command object into <paramref name="list"/>. The unit ids it names are read
	/// into <paramref name="unitScratch"/> first, which the list copies from; ids past its
	/// length are dropped.
	/// </summary>
	public static void Parse(AgentCommandList list, JsonElement element, Span<int> unitScratch)
	{
		if (list == null || element.ValueKind != JsonValueKind.Object)
		{
			return;
		}

		string kind = Text(element, "cmd", "noop");
		Point(element, "target", out float x, out float z);
		int slot = Int(element, "slot", -1);

		var command = new AgentCommand
		{
			Barracks = Int(element, "barracks", 0),
			AtStructure = slot >= 0,
			Slot = slot,
			Tier = (byte)Math.Clamp(Int(element, "tier", 0), 0, byte.MaxValue),
			TargetOwnerId = Int(element, "target_owner", OwnerId.None),
			X = x,
			Z = z,
		};

		switch (kind)
		{
			case "order":
				command.Order = (byte)OrderFromName(Text(element, "kind", "move"));
				list.AddOrder(command, UnitIds(element, unitScratch));
				break;

			case "build":
				command.Kind = AgentCommandKind.Build;
				list.Add(command);
				break;

			case "cancel":
				command.Kind = AgentCommandKind.Cancel;
				list.Add(command);
				break;

			case "rally":
				command.Kind = AgentCommandKind.Rally;
				list.Add(command);
				break;

			case "construct":
				// The builders to send, the structure by name or index, where, and
				// which way it faces (docs/NETCODE.md §10.5).
				command.Kind = AgentCommandKind.Construct;
				command.Structure = StructureKind(Text(element, "structure", "pillbox"));
				command.Yaw = element.TryGetProperty("yaw", out JsonElement yaw) && yaw.TryGetDouble(out double radians)
					? (float)radians
					: 0f;
				list.AddWithUnits(command, UnitIds(element, unitScratch));
				break;

			case "embark":
				// The passengers, and the vehicle they are to get into (docs/VEHICLES.md §10).
				command.Kind = AgentCommandKind.Embark;
				command.Vehicle = Int(element, "vehicle", 0);
				list.AddWithUnits(command, UnitIds(element, unitScratch));
				break;

			case "unload":
				// The vehicles, in "units", as every other command names units.
				command.Kind = AgentCommandKind.Unload;
				list.AddWithUnits(command, UnitIds(element, unitScratch));
				break;

			// Micro-autonomy (docs/TACTICS.md §5.9). A mode the server does not know is
			// skipped, as an unknown command is, rather than read as one it does.
			case "autonomy" when MicroAutonomyNames.TryParse(Text(element, "mode", null), out MicroAutonomy mode):
				command.Kind = AgentCommandKind.Autonomy;
				command.Autonomy = mode;
				list.AddWithUnits(command, UnitIds(element, unitScratch));
				break;

			case "autonomy_default" when MicroAutonomyNames.TryParse(Text(element, "mode", null),
				out MicroAutonomy mode):
				command.Kind = AgentCommandKind.AutonomyDefault;
				command.Autonomy = mode;
				list.Add(command);
				break;

			// Standing production (docs/SQUADS.md §4, §9): a unit every so many seconds at a
			// barracks or, with "slot", a training structure, its units to a squad (1-8, 0
			// none). A missing "every" is -1, which the server refuses as a malformed number.
			case "production":
				command.Kind = AgentCommandKind.Production;
				command.Seconds = Int(element, "every", -1);
				command.Squad = Int(element, "squad", 0);
				list.Add(command);
				break;

			// Without a true or a false to set, there is nothing to ask for: skipped.
			case "production_paused" when Bool(element, "paused", out bool paused):
				command.Kind = AgentCommandKind.ProductionPaused;
				command.Paused = paused;
				list.Add(command);
				break;

			case "production_reserve":
				command.Kind = AgentCommandKind.ProductionReserve;
				command.Points = Int(element, "points", -1);
				list.Add(command);
				break;

			// The side's squads (docs/SQUADS.md §5, §9), numbered 1-8 here as on screen and 0-7
			// on the roster. A mode the server does not know skips the command.
			case "squad" when AgentJson.TrySquadMode(Text(element, "mode", null), out RosterMode mode):
				command.Kind = AgentCommandKind.Squad;
				command.Squad = Int(element, "squad", 0) - 1;
				command.Mode = mode;
				list.AddWithUnits(command, UnitIds(element, unitScratch));
				break;

			case "disband":
				command.Kind = AgentCommandKind.Disband;
				command.Squad = Int(element, "squad", 0) - 1;
				list.Add(command);
				break;

			// A squad command (docs/SQUADS.md §6): a kind the server does not know skips the
			// command, rather than being read as a move. A staging point is the one placed;
			// without one, a Take or an Assault computes its own.
			case "squad_order" when AgentJson.TrySquadOrder(Text(element, "kind", null), out SquadCommandKind order):
				command.Kind = AgentCommandKind.SquadOrder;
				command.SquadOrder = order;
				command.Squads = SquadMask(element);
				command.Staged = Point(element, "staging", out command.StagingX, out command.StagingZ);
				list.Add(command);
				break;

			case "noop":
				command.Kind = AgentCommandKind.Noop;
				list.Add(command);
				break;

			default:
				// Unknown names are ignored rather than rejected, the same way an
				// unknown button name is: a policy built against a newer schema must
				// degrade, not disconnect (AgentActionCodec.ButtonFromName).
				break;
		}
	}

	/// <summary>
	/// The squads a <c>squad_order</c> names, numbered 1–8, as a bit per squad 0–7: an array of
	/// numbers, or one number. A number outside 1–8 makes the command name no squad, which the
	/// server refuses and counts, as it does a malformed unit id.
	/// </summary>
	public static byte SquadMask(JsonElement element)
	{
		if (!element.TryGetProperty("squads", out JsonElement squads))
		{
			return 0;
		}

		if (squads.ValueKind == JsonValueKind.Number)
		{
			return squads.TryGetInt32(out int one) && one >= 1 && one <= SquadRoster.SquadCount
				? SquadRoster.MaskOf(one - 1)
				: (byte)0;
		}

		if (squads.ValueKind != JsonValueKind.Array)
		{
			return 0;
		}

		byte mask = 0;
		foreach (JsonElement value in squads.EnumerateArray())
		{
			if (!value.TryGetInt32(out int number) || number < 1 || number > SquadRoster.SquadCount)
			{
				return 0;
			}

			mask |= SquadRoster.MaskOf(number - 1);
		}

		return mask;
	}

	/// <summary>
	/// Order names as the control plane spells them. <c>stop</c> is a command and
	/// never a stored state, which <see cref="UnitOrder"/> already knows.
	/// </summary>
	public static OrderKind OrderFromName(string name) => name switch
	{
		"move" => OrderKind.Move,
		"attack" => OrderKind.Attack,
		"patrol" => OrderKind.Patrol,
		"defend" => OrderKind.Defend,
		"stop" => OrderKind.Stop,
		"strike" => OrderKind.Strike,
		_ => OrderKind.Move,
	};

	/// <summary>
	/// A structure by the name the schema publishes, or by catalog index; 255 for
	/// anything else, which the server refuses rather than guessing at.
	/// </summary>
	public static byte StructureKind(string name)
	{
		for (int i = 0; i < AgentJson.StructureNames.Length; i++)
		{
			if (name == AgentJson.StructureNames[i] || name == i.ToString(CultureInfo.InvariantCulture))
			{
				return (byte)i;
			}
		}

		return byte.MaxValue;
	}

	/// <summary>
	/// An <c>[x, z]</c> or <c>[x, y, z]</c> array: the ground plane, however the caller wrote it.
	/// False, and the origin, when there is none.
	/// </summary>
	public static bool Point(JsonElement root, string name, out float x, out float z)
	{
		x = 0f;
		z = 0f;

		if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
		{
			return false;
		}

		int length = value.GetArrayLength();
		if (length >= 3)
		{
			x = (float)value[0].GetDouble();
			z = (float)value[2].GetDouble();
			return true;
		}

		if (length == 2)
		{
			x = (float)value[0].GetDouble();
			z = (float)value[1].GetDouble();
			return true;
		}

		return false;
	}

	/// <summary>The unit ids a command names, read into <paramref name="scratch"/>.</summary>
	private static ReadOnlySpan<int> UnitIds(JsonElement element, Span<int> scratch)
	{
		if (!element.TryGetProperty("units", out JsonElement units) || units.ValueKind != JsonValueKind.Array)
		{
			return ReadOnlySpan<int>.Empty;
		}

		int count = 0;
		foreach (JsonElement id in units.EnumerateArray())
		{
			if (count >= scratch.Length)
			{
				break;
			}

			if (id.TryGetInt32(out int value))
			{
				scratch[count++] = value;
			}
		}

		return scratch[..count];
	}

	private static bool Bool(JsonElement root, string name, out bool value)
	{
		value = false;
		if (!root.TryGetProperty(name, out JsonElement element)
			|| element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
		{
			return false;
		}

		value = element.GetBoolean();
		return true;
	}

	private static string Text(JsonElement root, string name, string fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: fallback;

	private static int Int(JsonElement root, string name, int fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed)
			? parsed
			: fallback;
}
