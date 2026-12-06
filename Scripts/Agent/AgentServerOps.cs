using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gdpyr.Bots;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Godot;

namespace Gdpyr.Agent;

/// <summary>
/// The control plane: what each <c>op</c> does (docs/AGENT_API.md §7).
///
/// Split from the transport half so the socket bookkeeping and the game calls
/// read separately. Every op that changes the world goes through a server-side
/// entry point a client's RPC already goes through, which is what keeps an
/// agent's order behind the identical ownership and fairness checks a person's
/// is.
/// </summary>
public sealed partial class AgentServer
{
	private void Dispatch(AgentSession session, AgentFrameKind kind, uint correlation, ReadOnlySpan<byte> body,
		uint tick)
	{
		// Kind 3 is the packed-binary lane in both directions: an observation from
		// the server, a packed action from the agent (docs/AGENT_API.md §4, §7.2).
		if (kind == AgentFrameKind.Observation)
		{
			ActBinary(session, correlation, body, tick);
			return;
		}

		if (kind != AgentFrameKind.Request)
		{
			session.SendError(correlation, "bad_frame", $"a client may not send frame kind {kind}");
			return;
		}

		JsonDocument document;
		try
		{
			document = JsonDocument.Parse(body.ToArray());
		}
		catch (JsonException error)
		{
			session.SendError(correlation, "bad_json", error.Message);
			return;
		}

		using (document)
		{
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("op", out JsonElement opValue)
				|| opValue.ValueKind != JsonValueKind.String)
			{
				session.SendError(correlation, "bad_request", "every request needs a string 'op'");
				return;
			}

			string op = opValue.GetString();
			if (!session.Authenticated && op != "hello")
			{
				session.SendError(correlation, "unauthenticated", "say hello first");
				return;
			}

			switch (op)
			{
				case "hello": Hello(session, correlation, root, tick); break;
				case "config": Config(session, correlation, root); break;
				case "list_seats": ListSeats(session, correlation); break;
				case "list_units": ListUnits(session, correlation, root); break;
				case "list_squads": ListSquads(session, correlation, root, tick); break;
				case "list_production": ListProduction(session, correlation, root, tick); break;
				case "attach": Attach(session, correlation, root, tick); break;
				case "detach": Detach(session, correlation, root); break;
				case "act": Act(session, correlation, root, tick); break;
				case "observe": Observe(session, correlation, root, tick); break;
				case "step": Step(session, correlation, root, tick); break;
				case "reset": Reset(session, correlation, root, tick); break;
				case "spawn": Spawn(session, correlation, root, tick); break;
				case "loadout": TakeLoadout(session, correlation, root, tick); break;
				case "vehicle": RequestVehicle(session, correlation, root, tick); break;
				case "list_vehicles": ListVehicles(session, correlation, root, tick); break;
				case "events": Events(session, correlation, root); break;
				case "state_hash": StateHash(session, correlation, tick); break;
				case "quit": session.Close(); break;
				default: session.SendError(correlation, "unknown_op", $"no op '{op}'"); break;
			}
		}
	}

	// ---- handshake ---------------------------------------------------------

	private void Hello(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		int protocol = Int(root, "protocol", AgentProtocol.Version);
		if (protocol != AgentProtocol.Version)
		{
			session.SendError(correlation, "protocol_mismatch",
				$"server speaks protocol {AgentProtocol.Version}, client asked for {protocol}");
			session.Close();
			return;
		}

		if (_token != null && !TokenMatches(Text(root, "token")))
		{
			session.SendError(correlation, "bad_token", "token rejected");
			session.Close();
			return;
		}

		session.BinaryObservations = Text(root, "observations", "binary") != "json";
		session.ObservationExtras = root.TryGetProperty("extras", out JsonElement extras)
			&& extras.ValueKind == JsonValueKind.True;
		session.Authenticated = true;

		CombatManager combat = CombatManager.Instance;
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "welcome");
			writer.WriteNumber("protocol", AgentProtocol.Version);
			writer.WriteNumber("tick_rate", SimConfig.TickRate);
			writer.WriteNumber("tick", tick);
			writer.WriteNumber("seed", combat?.RoundSeed ?? 0);
			writer.WriteString("build", Engine.GetVersionInfo()["string"].AsString());
			writer.WriteString("observations", session.BinaryObservations ? "binary" : "json");
			writer.WriteBoolean("extras", session.ObservationExtras);
			writer.WriteString("mode", session.Stepped ? "stepped" : "realtime");

			// Both research flags are stamped into the handshake, so a trace can never
			// be read as an ordinary round (docs/AGENT_API.md §6.4, §7.3).
			writer.WriteBoolean("unbounded", Limits.Unbounded);
			writer.WriteBoolean("omniscient", Limits.Omniscient);
			writer.WriteNumber("turn_rate_radians", Limits.Unbounded ? 0f : Limits.TurnRateRadians);
			writer.WriteNumber("commands_per_second", Limits.Unbounded ? 0 : Limits.CommandsPerSecond);
			writer.WriteNumber("grace_ticks", AgentSeatBook.DefaultGraceTicks);

			// What the backfill bots decide with, so a trainer can record which bot a
			// policy was trained and evaluated against (docs/HTN_BOTS.md §8, D5).
			if (PlayerManager.Instance?.Bots is { } bots)
			{
				writer.WriteString("bot_ai", BotAiNames.Name(bots.Ai));

				// And what the ground bots carry, so a claim about a kit is checked against
				// the server it ran on (docs/LOADOUT.md §8).
				writer.WriteString("bot_kits", BotKitNames.Name(bots.Kits));
			}

			// What the strategist side's new units start with (docs/TACTICS.md §5.9), so a
			// scenario's claim about the tactics is checked against the server it ran on.
			if (UnitManager.Instance is { } units)
			{
				writer.WriteString("unit_autonomy", MicroAutonomyNames.Name(units.AutonomyDefault));

				// And whether they pace their fire (docs/ENGAGEMENT.md §5), for the same reason.
				writer.WriteString("unit_pacing", UnitPacingNames.Name(units.Pacing));
			}

			// The map the round is on (docs/LEVEL_EDITOR.md §9.6): its catalog id, empty for a data map
			// that is not the catalog's; its name; and a data map's SHA-256, null for a scene map.
			MapInfo map = Session.Map;
			writer.WriteStartObject("map");
			writer.WriteString("id", map.Id ?? string.Empty);
			writer.WriteString("name", map.IsData && Session.Document != null ? Session.Document.Name : map.Name);
			if (map.IsData)
			{
				writer.WriteString("hash", map.Hash);
			}
			else
			{
				writer.WriteNull("hash");
			}

			writer.WriteEndObject();

			AgentJson.WriteSchema(writer);
		});

		GD.Print($"[agent] session {session.Id} said hello"
			+ $" | observations {(session.BinaryObservations ? "binary" : "json")}");
	}

	private bool TokenMatches(string offered)
	{
		if (offered == null)
		{
			return false;
		}

		byte[] bytes = Encoding.UTF8.GetBytes(offered);
		return CryptographicOperations.FixedTimeEquals(bytes, _token);
	}

	private void Config(AgentSession session, uint correlation, JsonElement root)
	{
		string mode = Text(root, "mode");
		if (mode == "stepped")
		{
			if (HumanConnected())
			{
				session.SendError(correlation, "human_connected",
					"stepped mode cannot engage while a human peer is connected: their clock would resync"
					+ " and the round would be unplayable");
				return;
			}

			session.Stepped = true;
			session.PendingSteps = 0;
		}
		else if (mode == "realtime")
		{
			session.Stepped = false;
			session.PendingSteps = 0;
		}
		else if (mode != null)
		{
			session.SendError(correlation, "bad_request", "mode is 'realtime' or 'stepped'");
			return;
		}

		if (root.TryGetProperty("step_timeout_ms", out JsonElement timeout) && timeout.TryGetInt32(out int ms))
		{
			session.StepTimeoutMilliseconds = Math.Clamp(ms, 100, 600_000);
		}

		string observations = Text(root, "observations");
		if (observations != null)
		{
			session.BinaryObservations = observations != "json";
		}

		if (root.TryGetProperty("feature_planes", out JsonElement planes)
			&& planes.ValueKind is JsonValueKind.True or JsonValueKind.False)
		{
			session.FeaturePlanes = planes.GetBoolean();
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "config");
			writer.WriteString("mode", session.Stepped ? "stepped" : "realtime");
			writer.WriteNumber("step_timeout_ms", session.StepTimeoutMilliseconds);
			writer.WriteString("observations", session.BinaryObservations ? "binary" : "json");
			writer.WriteBoolean("feature_planes", session.FeaturePlanes);
		});
	}

	// ---- seats -------------------------------------------------------------

	private void ListSeats(AgentSession session, uint correlation)
	{
		CombatManager combat = CombatManager.Instance;
		BotDirector bots = PlayerManager.Instance?.Bots;

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "seats");
			writer.WriteStartArray("seats");
			for (int i = 0; combat != null && i < combat.PlayerCount; i++)
			{
				PlayerCombat player = combat.PlayerAt(i);
				if (player == null)
				{
					continue;
				}

				AgentSeatController controller = ControllerOf(player.PeerId, bots);
				writer.WriteStartObject();
				writer.WriteNumber("peer", player.PeerId);
				writer.WriteString("team", player.Team == Team.Strategist ? "strategist" : "ground");
				writer.WriteString("controller", controller.ToString().ToLowerInvariant());
				writer.WriteBoolean("alive", player.IsAlive);
				if (_book.TryGet(player.PeerId, out AgentSeat seat))
				{
					writer.WriteNumber("session", seat.SessionId);
					writer.WriteNumber("step_mul", seat.StepMul);
				}
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
		});
	}

	/// <summary>
	/// The units a strategist seat commands, in the order its observation carries
	/// them (docs/AGENT_API.md §7.5).
	///
	/// The strategist vector carries a unit's tier, position, health and order and
	/// no id (§6.2) — an id is not a number a policy has any use for as an input —
	/// while an <c>order</c> command names ids (§7.4). This is the one call that
	/// joins the two: slot <em>i</em> here is slot <em>i</em> of the observation's
	/// unit block, because both walk <c>UnitManager</c> in registry order and
	/// filter on the same team.
	///
	/// It is bounded by ownership rather than by sight, which costs the fog
	/// nothing: every unit on the field belongs to the strategist, so this is a
	/// seat reading its own army — the thing a human strategist's client draws
	/// without asking. A ground seat is refused.
	/// </summary>
	private void ListUnits(AgentSession session, uint correlation, JsonElement root)
	{
		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		if (seat.Kind != AgentPolicyKind.Strategist)
		{
			session.SendError(correlation, "wrong_policy",
				$"seat {peerId} is a ground seat; it commands no units");
			return;
		}

		CombatManager combat = CombatManager.Instance;
		PlayerCombat player = combat?.Find(peerId);
		UnitManager units = UnitManager.Instance;
		if (player == null || units == null)
		{
			session.SendError(correlation, "no_round", "this process is not running a round");
			return;
		}

		Team team = player.Team;
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "units");
			writer.WriteNumber("seat", peerId);
			writer.WriteStartArray("units");
			for (int i = 0; i < units.SlotCount; i++)
			{
				Unit unit = units.UnitAt(i);
				if (unit == null || unit.Team != team)
				{
					continue;
				}

				// A corpse is carried until the reaper takes it, flagged dead, for the
				// reason the observation carries one: a policy that saw a unit vanish a
				// tick before its unit_lost would have to infer the loss from a hole.
				float maxHealth = unit.Definition?.MaxHealth ?? 100f;
				writer.WriteStartObject();
				writer.WriteNumber("id", (int)unit.UnitId);
				writer.WriteNumber("tier", (int)unit.DefinitionId);
				writer.WriteBoolean("alive", unit.IsAlive);
				writer.WriteNumber("x", unit.GlobalPosition.X);
				writer.WriteNumber("z", unit.GlobalPosition.Z);
				writer.WriteNumber("health", maxHealth > 0f ? unit.Health / maxHealth : 0f);
				writer.WriteNumber("order", (int)unit.Order.Kind);

				// docs/VEHICLES.md §10: the vehicle a passenger is in (0 on foot) — a rider is
				// listed where its vehicle is — a vehicle's seats and how many are aboard, and
				// the height, which an aircraft makes worth knowing.
				writer.WriteNumber("riding_in", (int)unit.RidingIn);
				writer.WriteNumber("seats", unit.Cargo?.Seats ?? 0);
				writer.WriteNumber("aboard", unit.AboardCount);
				writer.WriteNumber("y", unit.GlobalPosition.Y);

				// docs/SQUADS.md §9: the squad it is in, 1-8 as on screen, 0 for none.
				writer.WriteNumber("squad", units.Roster.SquadOf(unit.UnitId) + 1);
				writer.WriteEndObject();
			}

			writer.WriteEndArray();
		});
	}

	/// <summary>
	/// The side's eight squads (docs/SQUADS.md §9): control-plane state a policy reads as it
	/// reads <c>list_units</c>, and with the same checks — a strategist seat this session
	/// holds. The roster is the side's, shared by its two strategists (SQ-D6).
	/// </summary>
	private void ListSquads(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		if (!TryStrategistSeat(session, correlation, root, out int peerId, out UnitManager units))
		{
			return;
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "squads");
			writer.WriteNumber("seat", peerId);
			AgentJson.WriteSquads(writer, units.Roster, tick, _squadScratch);
		});
	}

	/// <summary>The side's standing production (docs/SQUADS.md §4, §9): the pause, the reserve and the rules.</summary>
	private void ListProduction(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		if (!TryStrategistSeat(session, correlation, root, out int peerId, out UnitManager units))
		{
			return;
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "production");
			writer.WriteNumber("seat", peerId);
			AgentJson.WriteProduction(writer, units.Production, tick);
		});
	}

	/// <summary>
	/// The checks <c>list_units</c> makes, for an op that reads the strategist side's state: the
	/// seat is this session's, a strategist's, and there is a round. False, with the error sent,
	/// otherwise.
	/// </summary>
	private bool TryStrategistSeat(AgentSession session, uint correlation, JsonElement root, out int peerId,
		out UnitManager units)
	{
		peerId = Int(root, "seat", 0);
		units = UnitManager.Instance;
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return false;
		}

		if (seat.Kind != AgentPolicyKind.Strategist)
		{
			session.SendError(correlation, "wrong_policy",
				$"seat {peerId} is a ground seat; it commands no squads");
			return false;
		}

		if (CombatManager.Instance?.Find(peerId) == null || units == null)
		{
			session.SendError(correlation, "no_round", "this process is not running a round");
			return false;
		}

		return true;
	}

	private AgentSeatController ControllerOf(int peerId, BotDirector bots)
	{
		if (_book.IsAttached(peerId))
		{
			return AgentSeatController.Agent;
		}

		return bots != null && bots.IsBot(peerId) ? AgentSeatController.Bot : AgentSeatController.Human;
	}

	/// <summary>
	/// Claims a seat by team and policy kind, spawning a bot when the side has room
	/// (docs/AGENT_API.md §2.2). A caller may name a <c>peer_id</c> to re-attach to
	/// a seat it held before a reconnect.
	/// </summary>
	private void Attach(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		BotDirector bots = PlayerManager.Instance?.Bots;
		if (bots == null)
		{
			session.SendError(correlation, "no_roster", "this process has no bot roster to attach to");
			return;
		}

		string policyText = Text(root, "policy", "ground");
		AgentPolicyKind policy = policyText == "strategist"
			? AgentPolicyKind.Strategist
			: AgentPolicyKind.Ground;

		// A strategist policy sits in a strategist's chair. The team is implied by
		// the policy kind rather than asked for twice, because the two cannot
		// disagree: there is no strategist seat on the ground force.
		Team team = policy == AgentPolicyKind.Strategist || Text(root, "team", "ground") == "strategist"
			? Team.Strategist
			: Team.GroundForce;
		int requested = Int(root, "peer_id", 0);
		int stepMul = Int(root, "step_mul", AgentSeatBook.DefaultStepMul(policy));

		// The kit the seat starts every episode with (docs/LOADOUT.md §9), when the
		// attach names one: checked before the seat is taken, so a refusal takes nothing.
		LoadoutSelection kit = default;
		bool kitted = root.TryGetProperty("kit", out JsonElement asked);
		if (kitted && !ReadKit(session, correlation, asked, team, out kit))
		{
			return;
		}

		int peerId = requested != 0 ? requested : FreeBotSeat(bots, team);
		if (peerId == 0)
		{
			session.SendError(correlation, "no_free_seat",
				$"no bot seat free on {team} and the roster has no room for another");
			return;
		}

		AgentSeatController controller = ControllerOf(peerId, bots);
		AgentSeat seat = _book.Attach(peerId, controller, policy, session.Id, stepMul, tick,
			out AgentAttachRefusal refusal);

		if (seat == null)
		{
			session.SendError(correlation, refusal switch
			{
				AgentAttachRefusal.SeatIsHuman => "seat_is_human",
				AgentAttachRefusal.SeatIsTaken => "seat_is_taken",
				_ => "no_free_seat",
			}, $"seat {peerId} refused: {refusal}");
			return;
		}

		session.HoldSeat(peerId);
		_events.Emit(AgentEvent.Make(AgentEventKind.SeatAttached, tick, peerId, (int)policy, seat.StepMul));

		PlayerCombat player = CombatManager.Instance?.Find(peerId);
		if (kitted && player != null)
		{
			player.PendingLoadout = kit;
			player.Equip(kit);
			GD.Print($"[agent] seat {peerId} equipped {WeaponCatalog.Describe(kit)}");
		}

		if (team == Team.GroundForce && player != null)
		{
			// A seat attached with no kit of its own keeps its bot's primary and takes the
			// default kit's pouches and vest, whatever the bots carry (docs/LOADOUT.md L-D3,
			// §8): a policy's body is not a role's, and its episodes start alike under
			// either --bot-kits. Its next spawn is in it; this life ends at the reset.
			if (!kitted)
			{
				player.PendingLoadout = WeaponCatalog.WithBuild(WeaponCatalog.DefaultLoadout, player.PendingLoadout.Build);
			}

			seat.Kit = player.PendingLoadout;
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "attached");
			writer.WriteNumber("seat", peerId);
			writer.WriteString("policy", policyText);
			writer.WriteString("team", team == Team.Strategist ? "strategist" : "ground");
			writer.WriteNumber("step_mul", seat.StepMul);
			writer.WriteNumber("attached_tick", tick);
			if (seat.Kit is { } carried)
			{
				WriteKit(writer, carried);
			}
		});

		GD.Print($"[agent] session {session.Id} attached to {BotRoster.NameOf(peerId)}"
			+ $" | step_mul {seat.StepMul}");
	}

	/// <summary>
	/// A bot seat on <paramref name="team"/> nobody has claimed, or a fresh one when
	/// the side is under its target and the roster has room.
	/// </summary>
	private int FreeBotSeat(BotDirector bots, Team team)
	{
		CombatManager combat = CombatManager.Instance;
		for (int i = 0; combat != null && i < combat.PlayerCount; i++)
		{
			PlayerCombat player = combat.PlayerAt(i);
			if (player == null || player.Team != team || !bots.IsBot(player.PeerId)
				|| _book.IsAttached(player.PeerId))
			{
				continue;
			}

			return player.PeerId;
		}

		return bots.SpawnSeat(team);
	}

	private void Detach(AgentSession session, uint correlation, JsonElement root)
	{
		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		ReleaseSeat(peerId, "detach");
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "detached");
			writer.WriteNumber("seat", peerId);
		});
	}

	// ---- actions -----------------------------------------------------------

	/// <summary>
	/// One or more packed ground actions in a single kind-3 frame
	/// (docs/AGENT_API.md §7.2). Silent on success: a trainer at 15 Hz per seat does
	/// not want an acknowledgement per action.
	/// </summary>
	private void ActBinary(AgentSession session, uint correlation, ReadOnlySpan<byte> body, uint tick)
	{
		if (!session.Authenticated)
		{
			session.SendError(correlation, "unauthenticated", "say hello first");
			return;
		}

		int at = 0;
		while (at + AgentActionCodec.GroundSizeBytes <= body.Length)
		{
			if (!AgentActionCodec.TryDecodeGround(body[at..], out int peerId, out uint actionTick,
				out AgentGroundAction action))
			{
				session.SendError(correlation, "bad_action", "packed action did not decode");
				return;
			}

			Submit(session, correlation, peerId, actionTick == 0 ? tick : actionTick, action);
			at += AgentActionCodec.GroundSizeBytes;
		}
	}

	private void Act(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		int peerId = Int(root, "seat", 0);
		uint actionTick = (uint)Math.Max(Int(root, "tick", (int)tick), 0);

		if (!root.TryGetProperty("action", out JsonElement action) || action.ValueKind != JsonValueKind.Object)
		{
			session.SendError(correlation, "bad_request", "act needs an 'action' object");
			return;
		}

		if (action.TryGetProperty("commands", out JsonElement commands))
		{
			ActCommands(session, correlation, peerId, actionTick, commands);
			return;
		}

		var parsed = new AgentGroundAction();
		if (action.TryGetProperty("move", out JsonElement move) && move.ValueKind == JsonValueKind.Array
			&& move.GetArrayLength() >= 2)
		{
			parsed.MoveX = (float)move[0].GetDouble();
			parsed.MoveZ = (float)move[1].GetDouble();
		}

		if (action.TryGetProperty("look", out JsonElement look) && look.ValueKind == JsonValueKind.Object)
		{
			if (look.TryGetProperty("dyaw", out JsonElement dyaw))
			{
				parsed.LookIsDelta = true;
				parsed.Yaw = (float)dyaw.GetDouble();
				parsed.Pitch = look.TryGetProperty("dpitch", out JsonElement dpitch)
					? (float)dpitch.GetDouble()
					: 0f;
			}
			else if (look.TryGetProperty("yaw", out JsonElement yaw))
			{
				parsed.Yaw = (float)yaw.GetDouble();
				parsed.Pitch = look.TryGetProperty("pitch", out JsonElement pitch)
					? (float)pitch.GetDouble()
					: 0f;
			}
		}

		if (action.TryGetProperty("buttons", out JsonElement buttons) && buttons.ValueKind == JsonValueKind.Array)
		{
			ushort held = 0;
			foreach (JsonElement button in buttons.EnumerateArray())
			{
				if (button.ValueKind == JsonValueKind.String)
				{
					held |= (ushort)AgentActionCodec.ButtonFromName(button.GetString());
				}
			}

			parsed.Buttons = held;
		}

		Submit(session, correlation, peerId, actionTick, parsed);
	}

	/// <summary>
	/// A strategist seat's decision: a list of commands applied in order, rate
	/// limited by the APM cap when the tick runs them (docs/AGENT_API.md §7.4).
	///
	/// Parsing is total. A command the schema does not name, a barracks index that
	/// does not exist, a unit the seat does not own — none of them is an error here:
	/// the first is skipped, and the other two are refused by the same
	/// <c>ApplyOrder</c> / <c>ApplyBuild</c> a client's RPC lands in, and counted in
	/// <c>UnitManager.RejectedOrders</c>. A policy emitting garbage shows up on the
	/// debug HUD rather than disconnecting itself.
	/// </summary>
	private void ActCommands(AgentSession session, uint correlation, int peerId, uint actionTick,
		JsonElement commands)
	{
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		if (seat.Kind != AgentPolicyKind.Strategist || seat.Commands == null)
		{
			session.SendError(correlation, "wrong_policy",
				$"seat {peerId} is a ground seat; send an InputFrame action rather than commands");
			return;
		}

		if (commands.ValueKind != JsonValueKind.Array)
		{
			session.SendError(correlation, "bad_request", "'commands' is an array");
			return;
		}

		AgentCommandList list = seat.Commands;
		list.Clear();

		foreach (JsonElement element in commands.EnumerateArray())
		{
			if (element.ValueKind != JsonValueKind.Object)
			{
				continue;
			}

			ParseCommand(list, element);
		}

		seat.SubmitCommands(actionTick);
	}

	/// <summary>
	/// One command off the wire into the seat's list, by <see cref="AgentCommandParser"/>, which
	/// is engine-free so that the tests hold the parsing a policy's JSON gets.
	/// </summary>
	private void ParseCommand(AgentCommandList list, JsonElement element) =>
		AgentCommandParser.Parse(list, element, _unitIdScratch);

	/// <summary>Order names as the control plane spells them (<see cref="AgentCommandParser.OrderFromName"/>).</summary>
	private static OrderKind OrderFromName(string name) => AgentCommandParser.OrderFromName(name);

	/// <summary>An <c>[x, z]</c> or <c>[x, y, z]</c> array: the ground plane, however the caller wrote it.</summary>
	private static void Point(JsonElement root, string name, out float x, out float z) =>
		AgentCommandParser.Point(root, name, out x, out z);

	private void Submit(AgentSession session, uint correlation, int peerId, uint actionTick,
		in AgentGroundAction action)
	{
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		seat.Submit(actionTick, action);
	}

	// ---- observations ------------------------------------------------------

	private void Observe(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		if (!Encode(seat, tick))
		{
			session.SendError(correlation, "no_character", $"seat {peerId} has no character this tick");
			return;
		}

		SendObservation(session, correlation, seat, tick, AgentFrameKind.Response);
	}

	/// <summary>
	/// The buffer this seat's observation is written into: one per observation
	/// space, and the space is the seat's policy kind (docs/AGENT_API.md §6).
	/// </summary>
	private float[] BufferFor(AgentSeat seat) =>
		seat.Kind == AgentPolicyKind.Strategist ? _strategistObservation : _groundObservation;

	private bool Encode(AgentSeat seat, uint tick) =>
		seat.Kind == AgentPolicyKind.Strategist
			? _strategistView.Encode(seat.PeerId, tick, seat.StepMul, Limits, _strategistObservation)
			: _groundView.Encode(seat.PeerId, tick, seat.StepMul, Limits, _groundObservation, _groundExtras);

	/// <summary>
	/// Whether this frame carries the ground fields beyond the vector: always as JSON,
	/// and packed only when the session asked (docs/LOADOUT.md §9).
	/// </summary>
	private static bool ExtrasFor(AgentSession session, AgentSeat seat) =>
		seat.Kind != AgentPolicyKind.Strategist && (session.ObservationExtras || !session.BinaryObservations);

	/// <summary>
	/// Whether this frame carries the feature planes: the session asked for them and
	/// the seat is one they mean anything for (docs/AGENT_API.md §6.3).
	/// </summary>
	private bool PlanesFor(AgentSession session, AgentSeat seat) =>
		session.FeaturePlanes && seat.Kind == AgentPolicyKind.Strategist;

	private void SendObservation(AgentSession session, uint correlation, AgentSeat seat, uint tick,
		AgentFrameKind kind)
	{
		float[] values = BufferFor(seat);
		int floats = seat.Kind == AgentPolicyKind.Strategist
			? AgentStrategistObservation.Floats
			: AgentObservation.Floats;

		bool planes = PlanesFor(session, seat) && _planes.Fill(seat.PeerId, tick, Limits);
		bool extras = ExtrasFor(session, seat);

		if (session.BinaryObservations)
		{
			// seat (i32) · flags (u16) · reserved (u16) · tick (u32) · floats, so a
			// decoder never has to pair an observation with a separate envelope to know
			// whose it is. The seat is a peer id and peer ids are ints, so the field is
			// as wide as one (see AgentActionCodec.GroundSizeBytes).
			//
			// Bit 2 of the flags says the planes follow the vector in the same frame,
			// so a decoder that asked for them and a server that could not build them
			// cannot disagree about where the floats end. Bit 3 says the extras follow
			// those, for a session that asked for them (AgentObservation.ExtraFields).
			int header = 12;
			int planeFloats = planes ? AgentFeaturePlanes.Floats : 0;
			int total = floats + planeFloats + (extras ? AgentObservation.ExtraFloats : 0);
			int size = header + (total * sizeof(float));
			if (_observationBytes.Length < size)
			{
				_observationBytes = new byte[size];
			}

			Span<byte> frame = _observationBytes.AsSpan(0, size);
			BinaryPrimitives.WriteInt32LittleEndian(frame, seat.PeerId);
			BinaryPrimitives.WriteUInt16LittleEndian(frame[4..], (ushort)((Limits.Omniscient ? 1 : 0)
				| (Limits.Unbounded ? 2 : 0) | (planes ? 4 : 0) | (extras ? AgentObservation.ExtrasFlag : 0)));
			BinaryPrimitives.WriteUInt16LittleEndian(frame[6..], 0);
			BinaryPrimitives.WriteUInt32LittleEndian(frame[8..], tick);

			for (int i = 0; i < floats; i++)
			{
				BinaryPrimitives.WriteSingleLittleEndian(frame[(header + (i * 4))..], values[i]);
			}

			if (planes)
			{
				ReadOnlySpan<float> grid = _planes.Grid;
				for (int i = 0; i < AgentFeaturePlanes.Floats; i++)
				{
					BinaryPrimitives.WriteSingleLittleEndian(
						frame[(header + ((floats + i) * 4))..], grid[i]);
				}
			}

			if (extras)
			{
				for (int i = 0; i < AgentObservation.ExtraFloats; i++)
				{
					BinaryPrimitives.WriteSingleLittleEndian(
						frame[(header + ((floats + planeFloats + i) * 4))..], _groundExtras[i]);
				}
			}

			session.Send(kind == AgentFrameKind.Response ? AgentFrameKind.Observation : kind, correlation, frame);
			return;
		}

		session.SendJson(kind, correlation, writer =>
		{
			writer.WriteString("op", "observation");
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteString("policy", seat.Kind == AgentPolicyKind.Strategist ? "strategist" : "ground");
			writer.WriteNumber("tick", tick);
			writer.WriteBoolean("omniscient", Limits.Omniscient);
			writer.WriteBoolean("unbounded", Limits.Unbounded);

			if (seat.Kind == AgentPolicyKind.Strategist)
			{
				AgentJson.WriteObservation(writer, AgentStrategistObservation.Fields, values);
			}
			else
			{
				AgentJson.WriteObservation(writer, AgentObservation.Fields, values, AgentObservation.ExtraFields,
					_groundExtras, _groundView.LastKit, WeaponCatalog.Parts);
			}

			if (planes)
			{
				AgentJson.WritePlanes(writer, _planes.Grid);
			}
		});
	}

	/// <summary>Pushes an observation for every seat whose decision tick this is (docs/AGENT_API.md §5.3).</summary>
	private void PushObservations(AgentSession session, uint tick)
	{
		for (int i = 0; i < session.Seats.Count; i++)
		{
			if (!_book.TryGet(session.Seats[i], out AgentSeat seat) || !seat.IsDecisionTick(tick))
			{
				continue;
			}

			if (Encode(seat, tick))
			{
				SendObservation(session, 0, seat, tick, AgentFrameKind.Observation);
			}
		}
	}

	// ---- stepping ----------------------------------------------------------

	private void Step(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		if (!session.Stepped)
		{
			session.SendError(correlation, "not_stepped", "send config {mode:'stepped'} before step");
			return;
		}

		if (session.StepOutstanding)
		{
			session.SendError(correlation, "step_outstanding", "one step at a time");
			return;
		}

		int ticks = Math.Clamp(Int(root, "n", 1), 1, SimConfig.TickRate * 60);
		session.PendingSteps = ticks;
		session.StepOutstanding = true;
		session.StepCorrelation = correlation;
	}

	private void SendStepResponse(AgentSession session, uint tick)
	{
		session.SendJson(AgentFrameKind.Response, session.StepCorrelation, writer =>
		{
			writer.WriteString("op", "step");
			writer.WriteNumber("tick", tick);
			writer.WriteBoolean("truncated", false);
			writer.WriteStartArray("seats");
			for (int i = 0; i < session.Seats.Count; i++)
			{
				if (!_book.TryGet(session.Seats[i], out AgentSeat seat))
				{
					continue;
				}

				writer.WriteStartObject();
				writer.WriteNumber("seat", seat.PeerId);
				writer.WriteBoolean("alive", CombatManager.Instance?.IsAlive(seat.PeerId) ?? false);
				writer.WriteNumber("pilot_fallbacks", seat.PilotFallbacks);
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
		});

		// The observations follow the acknowledgement, one frame per seat, in the
		// format this session asked for. A trainer reads the step, then reads one
		// observation per seat it holds.
		for (int i = 0; i < session.Seats.Count; i++)
		{
			if (_book.TryGet(session.Seats[i], out AgentSeat seat) && Encode(seat, tick))
			{
				SendObservation(session, 0, seat, tick, AgentFrameKind.Observation);
			}
		}
	}

	// ---- episodes ----------------------------------------------------------

	private void Reset(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		CombatManager combat = CombatManager.Instance;
		if (combat == null)
		{
			session.SendError(correlation, "no_round", "this process is not running a round");
			return;
		}

		combat.RoundSeed = Int(root, "seed", combat.RoundSeed);

		// The strategist's starting balance for the episode, when the scenario names one
		// (docs/AGENT_API.md §9.1): a claim about production short of points starts from 0
		// rather than spending the balance down in a script. Otherwise the game mode's.
		int points = Int(root, "strategist_points", -1);
		combat.NextRoundStrategistPoints = Math.Max(points, -1);

		// Every attached ground seat starts the episode in its own kit, not in one it
		// took at a locker last episode, which is also its next spawn's (docs/LOADOUT.md
		// §9, L-D11): episodes start alike (docs/AGENT_API.md §7.1).
		foreach (AgentSeat seat in _book.Seats)
		{
			if (seat.Kit is { } kit && combat.Find(seat.PeerId) is { } player)
			{
				player.PendingLoadout = kit;
			}
		}

		combat.ServerResetRound(tick);

		// The passability plane is the map's and is probed once; a reset is the one
		// moment the map could have changed under it (docs/AGENT_API.md §6.3).
		_planes.Invalidate();

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "reset");
			writer.WriteNumber("tick", tick);
			writer.WriteNumber("seed", combat.RoundSeed);
			if (points >= 0)
			{
				writer.WriteNumber("strategist_points", points);
			}
		});
	}

	/// <summary>
	/// Puts a character or a unit where a scenario asked for one
	/// (docs/AGENT_API.md §9.1).
	///
	/// This exists for the playtest harness and for nothing else: "a rifleman at
	/// 100 m hits a stationary target ≥ 60% of 50 shots" is not a claim anybody can
	/// make by waiting for a round to produce that situation. It is refused unless
	/// the caller holds the seat it is moving, and a unit spawn is charged to
	/// nobody — a scenario is a laboratory, not a round.
	/// </summary>
	private void Spawn(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		Point(root, "at", out float x, out float z);
		float y = root.TryGetProperty("at", out JsonElement at) && at.ValueKind == JsonValueKind.Array
			&& at.GetArrayLength() >= 3
			? (float)at[1].GetDouble()
			: 0f;

		var where = new Vector3(x, y, z);

		if (root.TryGetProperty("structure", out JsonElement _))
		{
			SpawnStructure(session, correlation, root, where);
			return;
		}

		if (root.TryGetProperty("vehicle", out JsonElement _))
		{
			SpawnVehicle(session, correlation, root, where);
			return;
		}

		if (root.TryGetProperty("unit", out JsonElement _))
		{
			UnitManager units = UnitManager.Instance;
			if (units == null)
			{
				session.SendError(correlation, "no_round", "this process has no unit manager");
				return;
			}

			byte tier = UnitTier(Text(root, "unit", "infantry"));
			Team team = Text(root, "team", "strategist") == "ground" ? Team.GroundForce : Team.Strategist;

			// "none" is a scenario's way of saying "stand there", which is the whole
			// point of a scripted spawn; OrderFromName's fallback is move, which is not.
			string ordered = Text(root, "order", "none");
			OrderKind order = ordered == "none" ? OrderKind.None : OrderFromName(ordered);

			// The unit's micro-autonomy, when the spawn names one; else the side's default
			// for new units (docs/TACTICS.md §5.9).
			string autonomyName = Text(root, "autonomy", null);
			MicroAutonomy autonomy = MicroAutonomy.Off;
			if (autonomyName != null && !MicroAutonomyNames.TryParse(autonomyName, out autonomy))
			{
				session.SendError(correlation, "bad_request", $"'autonomy' is on or off, not '{autonomyName}'");
				return;
			}

			// A unit that starts aboard a vehicle (docs/VEHICLES.md §11) is placed where the
			// vehicle is and seated by the server, loaded by the seat the scenario names.
			int aboard = Int(root, "aboard", 0);
			Unit vehicle = aboard > 0 && aboard <= ushort.MaxValue ? units.Find((ushort)aboard) : null;
			if (aboard != 0 && vehicle == null)
			{
				session.SendError(correlation, "not_boarded", $"no unit {aboard} to start aboard");
				return;
			}

			ushort unitId = units.ServerPlaceUnit(tier, vehicle?.GlobalPosition ?? where, team, order);
			if (unitId == 0)
			{
				session.SendError(correlation, "unit_pool_full",
					$"no room on the field for another unit ({SimConfig.MaxUnits})");
				return;
			}

			if (vehicle != null && units.ServerSeatPlaced(unitId, vehicle.UnitId, Int(root, "seat", 0)) is { } refused)
			{
				session.SendError(correlation, "not_boarded", refused);
				return;
			}

			if (autonomyName != null)
			{
				units.ServerSetPlacedAutonomy(unitId, autonomy);
			}

			// In a squad from the start (docs/SQUADS.md §9), 1-8 as on screen: joined as the
			// strategist seat it answers to, one this session holds, who owns the squad then
			// unless somebody already did.
			int squad = Int(root, "squad", 0);
			if (squad != 0)
			{
				int owner = Int(root, "seat", 0);
				if (!_book.TryGet(owner, out AgentSeat ownerSeat) || ownerSeat.SessionId != session.Id
					|| ownerSeat.Kind != AgentPolicyKind.Strategist)
				{
					session.SendError(correlation, "not_attached",
						$"a unit spawned into a squad answers to a strategist seat this session holds, not {owner}");
					return;
				}

				if (units.ServerJoinPlacedSquad(unitId, squad - 1, owner) is { } notJoined)
				{
					session.SendError(correlation, "not_joined", notJoined);
					return;
				}
			}

			session.SendJson(AgentFrameKind.Response, correlation, writer =>
			{
				writer.WriteString("op", "spawned");
				writer.WriteNumber("unit", unitId);
				writer.WriteNumber("tier", tier);
				writer.WriteString("team", team == Team.Strategist ? "strategist" : "ground");
				if (vehicle != null)
				{
					writer.WriteNumber("aboard", vehicle.UnitId);
				}

				if (squad != 0)
				{
					writer.WriteNumber("squad", squad);
				}
			});
			return;
		}

		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		fps_controller character = PlayerManager.Instance?.CharacterOf(seat.PeerId);
		if (character == null)
		{
			session.SendError(correlation, "no_character", $"seat {peerId} has no character this tick");
			return;
		}

		// The seat's kit, when the spawn names one (docs/LOADOUT.md §9): equipped now and
		// taken again at every respawn. Harness-only, like the rest of this op, and
		// refused whole rather than trimmed, so a scenario says what it means.
		PlayerCombat player = CombatManager.Instance?.Find(seat.PeerId);
		LoadoutSelection kit = default;
		bool kitted = root.TryGetProperty("kit", out JsonElement asked);
		if (kitted)
		{
			if (!ReadKit(session, correlation, asked, player?.Team ?? Team.GroundForce, out kit))
			{
				return;
			}

			if (player == null)
			{
				session.SendError(correlation, "no_character", $"seat {peerId} has no combat state to equip");
				return;
			}

			player.PendingLoadout = kit;
			player.Equip(kit);
			seat.Kit = kit;
			GD.Print($"[agent] seat {seat.PeerId} equipped {WeaponCatalog.Describe(kit)}");
		}

		// A spawn that names no place only equips; one that does is a placement.
		if (root.TryGetProperty("at", out JsonElement _))
		{
			Point(root, "look", out float yaw, out float pitch);

			// Teleport clears the velocity and the visual offset, which is what a
			// placement is; the second call is only there because the look angles are set
			// through the same public entry point a remote character's are.
			character.Teleport(new Transform3D(Basis.Identity, where));
			character.ApplyRemoteTransform(where, yaw, pitch);
		}

		// In a crew vehicle's seat, when the spawn names one (docs/GROUND_VEHICLES.md §11):
		// seated by the server directly, as a unit is put aboard. Harness-only, like the
		// rest of this op; a policy gets in with the use key, as a person does.
		int seatedIn = -1;
		SeatRole role = SeatRole.Driver;
		if (root.TryGetProperty("vehicle_seat", out JsonElement placed))
		{
			if (!ReadVehicleSeat(session, correlation, placed, out seatedIn, out role))
			{
				return;
			}

			if (CrewVehicleManager.Instance?.ServerSeatPlaced(seat.PeerId, seatedIn, role) is { } notSeated)
			{
				session.SendError(correlation, "not_seated", notSeated);
				return;
			}
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "spawned");
			writer.WriteNumber("seat", seat.PeerId);
			writer.WriteNumber("tick", tick);
			if (kitted)
			{
				WriteKit(writer, kit);
			}

			if (seatedIn >= 0)
			{
				writer.WriteNumber("vehicle", seatedIn);
				writer.WriteString("role", AgentJson.SeatRoleNames[(int)role]);
			}
		});
	}

	/// <summary>
	/// A seat placement's <c>vehicle_seat</c>: <c>{"vehicle": 0, "role": "gunner"}</c>, the
	/// vehicle by its slot and the seat by its role. False when an error was sent.
	/// </summary>
	private static bool ReadVehicleSeat(AgentSession session, uint correlation, JsonElement placed, out int slot,
		out SeatRole role)
	{
		slot = -1;
		role = SeatRole.Driver;
		if (placed.ValueKind != JsonValueKind.Object || !placed.TryGetProperty("vehicle", out JsonElement value)
			|| !value.TryGetInt32(out slot) || slot < 0 || slot >= SimConfig.MaxCrewVehicles)
		{
			session.SendError(correlation, "bad_request",
				$"'vehicle_seat' is {{\"vehicle\": <slot 0-{SimConfig.MaxCrewVehicles - 1}>, \"role\": <role>}}");
			return false;
		}

		string named = Text(placed, "role", null);
		if (!AgentJson.TryParseSeatRole(named, out role))
		{
			session.SendError(correlation, "bad_request",
				$"a seat's 'role' is one of {string.Join(", ", AgentJson.SeatRoleNames)}, not '{named ?? "nothing"}'");
			return false;
		}

		return true;
	}

	/// <summary>
	/// A crew vehicle's kind in a request: a name the API publishes (<see cref="AgentJson.VehicleNames"/>)
	/// or a number, which goes to the validator as it is — so a kind this build has none of
	/// is the kiosk's own <c>invalid</c>, as a person's console gets it. False when an error was sent.
	/// </summary>
	private static bool ReadVehicleKind(AgentSession session, uint correlation, JsonElement root, string name,
		out byte kind)
	{
		kind = byte.MaxValue;
		if (root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
			&& value.TryGetByte(out kind))
		{
			return true;
		}

		string named = Text(root, name, null);
		if (AgentJson.TryParseVehicle(named, out kind))
		{
			return true;
		}

		session.SendError(correlation, "bad_request",
			$"'{name}' is one of {string.Join(", ", AgentJson.VehicleNames)}, or a kind's number; not '{named ?? "nothing"}'");
		return false;
	}

	/// <summary>
	/// Puts a crew vehicle on the field for a scenario (docs/GROUND_VEHICLES.md §11),
	/// free and outside the kiosk's cap: <c>{"op":"spawn","vehicle":"4x4","at":[x,y,z],"yaw":0,"health":600}</c>,
	/// <c>y</c> the ground it stands on — or, for a helicopter, its skids' height, hovering
	/// when that is off the ground. The structure spawn's twin, and as narrow.
	/// </summary>
	private void SpawnVehicle(AgentSession session, uint correlation, JsonElement root, Vector3 where)
	{
		CrewVehicleManager vehicles = CrewVehicleManager.Instance;
		if (vehicles == null)
		{
			session.SendError(correlation, "no_round", "this process has no crew vehicles");
			return;
		}

		if (!ReadVehicleKind(session, correlation, root, "vehicle", out byte kind))
		{
			return;
		}

		CrewVehicleDefinition definition = CrewVehicleCatalog.Definition(kind);
		float yaw = root.TryGetProperty("yaw", out JsonElement turned) && turned.TryGetDouble(out double read)
			? (float)read
			: 0f;
		float health = root.TryGetProperty("health", out JsonElement healthValue)
			&& healthValue.TryGetDouble(out double asked)
				? (float)asked
				: definition?.MaxHealth ?? 0f;

		int slot = vehicles.ServerPlaceVehicle(kind, where, yaw, health, out string refused);
		if (slot < 0)
		{
			session.SendError(correlation, "vehicle_refused", refused);
			return;
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "spawned");
			writer.WriteNumber("vehicle", slot);
			writer.WriteString("type", AgentJson.VehicleName(kind));
			writer.WriteNumber("health", health);
		});
	}

	/// <summary>
	/// A crew vehicle asked for at the kiosk by one of this session's ground seats
	/// (docs/GROUND_VEHICLES.md §11): <c>{"op":"vehicle","seat":3,"kind":"4x4"}</c>, through
	/// <c>KioskRules.Check</c> and onto its pad by the one door a person's panel goes through
	/// (<c>CrewVehicleManager.TryRequest</c>), paced and refused alike, and a
	/// <c>vehicle_requested</c> event either way. The answer is <c>taken</c>, with the slot it
	/// took, or the refusal's code — an answer, not an error, as the <c>loadout</c> op's is.
	/// </summary>
	private void RequestVehicle(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		if (!ReadVehicleKind(session, correlation, root, "kind", out byte kind))
		{
			return;
		}

		CrewVehicleManager vehicles = CrewVehicleManager.Instance;
		PlayerCombat player = CombatManager.Instance?.Find(peerId);
		if (vehicles == null || player == null)
		{
			session.SendError(correlation, "no_character", $"seat {peerId} has no combat state to ask with");
			return;
		}

		bool taken = vehicles.TryRequest(player, kind, tick, out KioskRefusal refusal, out int slot);
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "vehicle");
			writer.WriteNumber("seat", peerId);
			writer.WriteNumber("tick", tick);
			writer.WriteString("type", AgentJson.VehicleName(kind));
			writer.WriteBoolean("taken", taken);
			writer.WriteString("answer", KioskRules.CodeOf(refusal));
			if (taken)
			{
				writer.WriteNumber("vehicle", slot);
			}
		});
	}

	/// <summary>
	/// Every crew vehicle on the field, and each kind's line at the kiosk
	/// (docs/GROUND_VEHICLES.md §11): slot, kind, position, yaw, health, speed, its seats'
	/// peers, destroyed — as the vehicle record carries them (§7.1). Named for a strategist
	/// seat this session holds, only what that side sees (GV-D14), unless the server is
	/// omniscient; otherwise every one, which is the control plane's view, as
	/// <c>state_hash</c>'s and <c>spawn</c>'s are.
	/// </summary>
	private void ListVehicles(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		CombatManager combat = CombatManager.Instance;
		int peerId = Int(root, "seat", 0);
		bool fogged = false;
		if (peerId != 0)
		{
			if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
			{
				session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
				return;
			}

			fogged = combat?.TeamOf(peerId) == Team.Strategist && !Limits.Omniscient;
		}

		CrewVehicleManager vehicles = CrewVehicleManager.Instance;
		VisibilityService fog = combat?.Visibility;
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "vehicles");
			writer.WriteNumber("tick", tick);
			writer.WriteStartArray("vehicles");
			for (int slot = 0; vehicles != null && slot < SimConfig.MaxCrewVehicles; slot++)
			{
				CrewVehicle vehicle = vehicles.VehicleAt(slot);
				if (vehicle == null || (fogged && fog != null && !fog.IsVehicleVisible(slot)))
				{
					continue;
				}

				AgentJson.WriteVehicle(writer, vehicle.ToRecord(), vehicle.Seats, vehicle.FromKiosk);
			}

			writer.WriteEndArray();
			writer.WriteStartArray("kiosk");
			for (byte kind = 0; vehicles != null && kind < CrewVehicleCodec.Kinds; kind++)
			{
				AgentJson.WriteKioskLine(writer, kind, vehicles.KioskLineAt(kind, tick));
			}

			writer.WriteEndArray();
		});
	}

	/// <summary>
	/// A kit for one of this session's ground seats (docs/LOADOUT.md §9): taken at the
	/// locker it is standing at — <c>"when": "locker"</c>, the default — through the
	/// validator a person's request and a bot's go through (§5.3), or kept for its next
	/// spawn (<c>"spawn"</c>). Whether it was taken is the answer, not an error: a
	/// refusal comes back as <c>"applied": false</c> with §6.2's code, as a person's
	/// panel would show it. A kit that is not one — the wrong shape, a rule broken — is
	/// refused before anything is asked, with why.
	/// </summary>
	private void TakeLoadout(AgentSession session, uint correlation, JsonElement root, uint tick)
	{
		int peerId = Int(root, "seat", 0);
		if (!_book.TryGet(peerId, out AgentSeat seat) || seat.SessionId != session.Id)
		{
			session.SendError(correlation, "not_attached", $"this session does not hold seat {peerId}");
			return;
		}

		string when = Text(root, "when", "locker");
		if (when is not ("locker" or "spawn"))
		{
			session.SendError(correlation, "bad_request", $"'when' is \"locker\" or \"spawn\", not '{when}'");
			return;
		}

		if (!root.TryGetProperty("kit", out JsonElement asked))
		{
			session.SendError(correlation, "bad_request", "'loadout' names its 'kit'");
			return;
		}

		CombatManager combat = CombatManager.Instance;
		PlayerCombat player = combat?.Find(peerId);
		if (!ReadKit(session, correlation, asked, player?.Team ?? Team.GroundForce, out LoadoutSelection kit,
			refuseFaults: false))
		{
			return;
		}

		if (player == null)
		{
			session.SendError(correlation, "no_character", $"seat {peerId} has no combat state to equip");
			return;
		}

		KitRefusal refusal = KitRefusal.None;
		if (when == "spawn")
		{
			// The validator's rule for the build and the rig (docs/LOADOUT_V2.md §5.2), as at a
			// locker; the rest of a locker's — reach, hands, pace — is not a spawn's.
			refusal = WeaponCatalog.KitFault(kit);
			if (refusal == KitRefusal.None)
			{
				player.PendingLoadout = kit;
			}
		}
		else
		{
			combat.TryApplyLockerKit(player, kit, tick, out refusal);
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "loadout");
			writer.WriteNumber("seat", peerId);
			writer.WriteNumber("tick", tick);
			writer.WriteString("when", when);
			writer.WriteBoolean("applied", refusal == KitRefusal.None);
			if (refusal != KitRefusal.None)
			{
				writer.WriteString("refusal", KitRequest.CodeOf(refusal));
			}

			WriteKit(writer, kit);
		});
	}

	/// <summary>
	/// A kit spelt out in a request, read and checked against the loadout's rules: a
	/// shape that is not a kit is <c>bad_request</c>, a rule broken is <c>invalid</c>
	/// with which, and a strategist has none to carry. False when an error was sent.
	/// </summary>
	private static bool ReadKit(AgentSession session, uint correlation, JsonElement asked, Team team,
		out LoadoutSelection kit, bool refuseFaults = true)
	{
		kit = default;
		if (team != Team.GroundForce)
		{
			session.SendError(correlation, "bad_request", "a strategist carries no kit");
			return false;
		}

		// The v2 form (docs/LOADOUT_V2.md §9): a build, armour and a rig, read as asked. A kit
		// that breaks a rule is refused with the validator's own code — bad_build, rig_full,
		// invalid — here, or, at a locker, by the locker (refuseFaults false), as a person's is.
		if (AgentJson.IsKitV2(asked))
		{
			if (!AgentJson.TryReadKitV2(asked, WeaponCatalog.Parts, out kit, out string wrong))
			{
				session.SendError(correlation, "bad_request", wrong);
				return false;
			}

			KitRefusal fault = WeaponCatalog.KitFault(kit);
			if (fault != KitRefusal.None && refuseFaults)
			{
				session.SendError(correlation, KitRequest.CodeOf(fault), $"the kit breaks a loadout rule: {KitRequest.CodeOf(fault)}");
				return false;
			}

			if (fault == KitRefusal.None)
			{
				kit = WeaponCatalog.Sanitize(kit);
			}

			return true;
		}

		if (!AgentJson.TryReadKit(asked, out string primary, out int magazines, out int grenades,
			out string armour, out string shape))
		{
			session.SendError(correlation, "bad_request", shape);
			return false;
		}

		if (!WeaponCatalog.TryParseKit(primary, magazines, grenades, armour, out kit, out string broken))
		{
			session.SendError(correlation, "invalid", broken);
			return false;
		}

		return true;
	}

	/// <summary>
	/// A kit as a request spells one: <c>kit</c> in the old form — names for the primary and
	/// the vest, counts for the pouches (docs/AGENT_API.md) — and, additively, <c>kit_v2</c>
	/// in the v2 form, the build, armour and rig worn (docs/LOADOUT_V2.md §9).
	/// </summary>
	private static void WriteKit(Utf8JsonWriter writer, in LoadoutSelection worn)
	{
		LoadoutSelection kit = WeaponCatalog.ToV1(worn);
		writer.WriteStartObject("kit");
		writer.WriteString("primary", kit.HasPrimary ? WeaponCatalog.NameOf(kit.Large) : Loadout.PrimaryNames[0]);
		writer.WriteNumber("magazines", kit.Magazines);
		writer.WriteNumber("grenades", kit.Grenades);
		writer.WriteString("armour", ArmourLayers.NameOf(ArmourLayers.LayerOf(worn)));
		writer.WriteEndObject();

		writer.WriteStartObject("kit_v2");
		AgentJson.WriteKitV2(writer, worn, WeaponCatalog.Parts);
		writer.WriteEndObject();
	}

	/// <summary>A unit tier by name, or by catalog index when a scenario wrote a number.</summary>
	private static byte UnitTier(string name) => name switch
	{
		"infantry" or "rifleman" or "0" => UnitCatalog.Infantry,
		"technical" or "1" => UnitCatalog.Technical,
		"tank" or "2" => UnitCatalog.Tank,
		"builder" or "3" => UnitCatalog.Builder,
		"supply_truck" or "4" => UnitCatalog.SupplyTruck,
		"sniper" or "5" => UnitCatalog.Sniper,
		"heavy_gunner" or "6" => UnitCatalog.HeavyGunner,
		"dropship" or "7" => UnitCatalog.Dropship,
		"scout_drone" or "8" => UnitCatalog.ScoutDrone,
		"operative" or "9" => UnitCatalog.Operative,
		_ => UnitCatalog.Infantry,
	};

	/// <summary>A structure by the name the schema publishes, or by catalog index; 255 for anything else.</summary>
	private static byte StructureKind(string name) => AgentCommandParser.StructureKind(name);

	/// <summary>
	/// Puts a finished structure on the map for a scenario, free and without a
	/// builder (docs/AGENT_API.md §9.1, docs/NETCODE.md §10.5). The structure half
	/// of the unit spawn above, and as narrow.
	/// </summary>
	private void SpawnStructure(AgentSession session, uint correlation, JsonElement root, Vector3 where)
	{
		UnitManager units = UnitManager.Instance;
		if (units == null)
		{
			session.SendError(correlation, "no_round", "this process has no unit manager");
			return;
		}

		string name = Text(root, "structure", "pillbox");
		byte kind = StructureKind(name);
		Team team = Text(root, "team", "strategist") == "ground" ? Team.GroundForce : Team.Strategist;
		float yaw = root.TryGetProperty("yaw", out JsonElement value) && value.TryGetDouble(out double read)
			? (float)read
			: 0f;

		int slot = units.ServerPlaceStructure(kind, where, yaw, team, out PlacementResult result);
		if (slot < 0)
		{
			session.SendError(correlation, "structure_refused",
				$"no {name} at ({where.X:0.#}, {where.Z:0.#}): {StructurePlacement.Describe(result)}");
			return;
		}

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "spawned");
			writer.WriteNumber("structure", slot);
			writer.WriteNumber("owner", OwnerId.ForStructure(slot));
			writer.WriteString("kind", AgentJson.StructureNames[kind]);
			writer.WriteString("team", team == Team.Strategist ? "strategist" : "ground");
		});
	}

	private void Events(AgentSession session, uint correlation, JsonElement root)
	{
		ulong cursor = root.TryGetProperty("since", out JsonElement since) && since.TryGetUInt64(out ulong value)
			? value
			: session.EventCursor;

		int count = _events.Since(cursor, _drain, out ulong next, out ulong lost);
		AgentEvent[] drained = _drain;

		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "events");
			writer.WriteNumber("next", next);
			writer.WriteNumber("lost", lost);
			writer.WriteStartArray("events");
			for (int i = 0; i < count; i++)
			{
				AgentJson.WriteEvent(writer, drained[i]);
			}
			writer.WriteEndArray();
		});
	}

	/// <summary>Drains the stream to this session as unsolicited kind-4 frames.</summary>
	private void PushEvents(AgentSession session)
	{
		while (true)
		{
			int count = _events.Since(session.EventCursor, _drain, out ulong next, out ulong lost);
			if (count == 0)
			{
				session.EventCursor = next;
				return;
			}

			AgentEvent[] drained = _drain;
			session.SendJson(AgentFrameKind.Event, 0, writer =>
			{
				writer.WriteString("op", "events");
				writer.WriteNumber("next", next);
				writer.WriteNumber("lost", lost);
				writer.WriteStartArray("events");
				for (int i = 0; i < count; i++)
				{
					AgentJson.WriteEvent(writer, drained[i]);
				}
				writer.WriteEndArray();
			});

			session.EventCursor = next;
			if (session.Closed)
			{
				return;
			}
		}
	}

	/// <summary>
	/// A hash of the tick's simulation state (docs/AGENT_API.md §3).
	///
	/// It exists to *measure* divergence rather than to promise there is none:
	/// <c>Scripts/Sim</c> is reproducible, <c>MoveAndSlide()</c> and
	/// <c>NavigationAgent3D</c> are not, and the tick at which two seeded episodes
	/// part company is the number that decides how tightly an assertion may be
	/// written.
	/// </summary>
	private void StateHash(AgentSession session, uint correlation, uint tick)
	{
		AgentStateHash hash = AgentStateHash.Start();
		CombatManager combat = CombatManager.Instance;
		UnitManager units = UnitManager.Instance;

		if (combat != null)
		{
			hash.Add((int)combat.Match.Phase);
			hash.Add(combat.Match.GroundTickets);
			hash.Add(combat.Match.StrategistPoints);

			for (int i = 0; i < combat.PlayerCount; i++)
			{
				PlayerCombat player = combat.PlayerAt(i);
				if (player?.Character == null)
				{
					continue;
				}

				hash.Add(player.PeerId);
				hash.Add(player.Health);
				hash.Add(player.Equipped.Ammo);
				hash.Add(player.Character.StateId);
				hash.AddPosition(player.Character.SimPosition);
				hash.AddVelocity(player.Character.Velocity);
				hash.Add(player.Character.Yaw, 0.0001f);
				hash.Add(player.Character.Pitch, 0.0001f);
			}
		}

		for (int i = 0; units != null && i < units.SlotCount; i++)
		{
			Unit unit = units.UnitAt(i);
			if (unit == null)
			{
				continue;
			}

			hash.Add(unit.UnitId);
			hash.Add(unit.Health, 0.01f);
			hash.Add((int)unit.Order.Kind);
			hash.Add((int)unit.RidingIn);
			hash.AddPosition(unit.GlobalPosition);
		}

		// The crew vehicles and who sits in them (docs/GROUND_VEHICLES.md §11).
		CrewVehicleManager vehicles = CrewVehicleManager.Instance;
		for (int slot = 0; vehicles != null && slot < SimConfig.MaxCrewVehicles; slot++)
		{
			if (vehicles.VehicleAt(slot) is { } vehicle)
			{
				hash.Add(vehicle.ToRecord());
			}
		}

		ulong value = hash.Value;
		session.SendJson(AgentFrameKind.Response, correlation, writer =>
		{
			writer.WriteString("op", "state_hash");
			writer.WriteNumber("tick", tick);
			writer.WriteString("hash", value.ToString("x16"));
		});
	}

	// ---- json helpers ------------------------------------------------------

	private static string Text(JsonElement root, string name, string fallback = null) =>
		root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: fallback;

	private static int Int(JsonElement root, string name, int fallback) =>
		root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed)
			? parsed
			: fallback;
}
