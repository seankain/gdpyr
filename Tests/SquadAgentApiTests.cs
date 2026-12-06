using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The squads' agent interface (docs/SQUADS.md §9, SQ7): the six commands and how they parse,
/// the two events and the ninth slot, and the bodies of <c>list_squads</c> and
/// <c>list_production</c>. The parser is the one the server runs (<see cref="AgentCommandParser"/>).
/// </summary>
public class SquadAgentApiTests
{
	private static AgentCommandList Parse(string json)
	{
		var list = new AgentCommandList();
		using JsonDocument document = JsonDocument.Parse(json);
		AgentCommandParser.Parse(list, document.RootElement, new int[64]);
		return list;
	}

	private static JsonDocument Write(Action<Utf8JsonWriter> body)
	{
		var buffer = new ArrayBufferWriter<byte>(1024);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			body(writer);
			writer.WriteEndObject();
		}

		return JsonDocument.Parse(buffer.WrittenMemory);
	}

	// ---- the schema ------------------------------------------------------------------------

	[Fact]
	public void TheSquadCommands_AreAppendedAfterTheAutonomyOnes()
	{
		// Appended, so every older command keeps its number.
		Assert.Equal(10, (int)AgentCommandKind.Production);
		Assert.Equal(11, (int)AgentCommandKind.ProductionPaused);
		Assert.Equal(12, (int)AgentCommandKind.ProductionReserve);
		Assert.Equal(13, (int)AgentCommandKind.Squad);
		Assert.Equal(14, (int)AgentCommandKind.Disband);
		Assert.Equal(15, (int)AgentCommandKind.SquadOrder);
		Assert.Equal(new[] { "autonomy", "autonomy_default" }, AgentJson.CommandNames[8..10]);
		Assert.Equal(
			new[] { "production", "production_paused", "production_reserve", "squad", "disband", "squad_order" },
			AgentJson.CommandNames[10..]);
	}

	[Fact]
	public void TheNameListsAreTheEnumsTheEventsCarryByNumber()
	{
		// A squad_command record carries the kind and the phase by number; the lists the
		// welcome publishes are how a policy reads them.
		for (int i = 0; i < AgentJson.SquadOrderNames.Length; i++)
		{
			Assert.True(AgentJson.TrySquadOrder(AgentJson.SquadOrderNames[i], out SquadCommandKind kind));
			Assert.Equal(i + 1, (int)kind);
			Assert.Equal(AgentJson.SquadOrderNames[i], AgentJson.SquadCommandName(kind));
		}

		Assert.Equal(SquadCommandKind.Assault, (SquadCommandKind)AgentJson.SquadOrderNames.Length);
		Assert.Equal("none", AgentJson.SquadCommandName(SquadCommandKind.None));

		Assert.Equal(new[] { "set", "add", "remove" }, AgentJson.SquadModeNames);
		Assert.True(AgentJson.TrySquadMode("remove", out RosterMode remove));
		Assert.Equal(RosterMode.Remove, remove);

		Assert.Equal(Enum.GetValues<RosterPhase>().Length, AgentJson.SquadPhaseNames.Length);
		Assert.Equal("striking", AgentJson.SquadPhaseName(RosterPhase.Striking));
		Assert.Equal(Enum.GetValues<ProductionStatus>().Length, AgentJson.ProductionStatusNames.Length);
		Assert.Equal("waiting_points", AgentJson.ProductionStatusNames[(int)ProductionStatus.WaitingPoints]);

		Assert.Equal("set", AgentJson.ProductionActNames[AgentEventSchema.ProductionRuleSet]);
		Assert.Equal("changed", AgentJson.ProductionActNames[AgentEventSchema.ProductionRuleChanged]);
		Assert.Equal("removed", AgentJson.ProductionActNames[AgentEventSchema.ProductionRuleRemoved]);
		Assert.Equal("queued", AgentJson.ProductionActNames[AgentEventSchema.ProductionRuleQueued]);
	}

	[Fact]
	public void TheWelcomePublishesTheSquadNames()
	{
		using JsonDocument document = Write(AgentJson.WriteSchema);
		JsonElement action = FindProperty(document.RootElement, "strategist_action");
		Assert.Equal(AgentJson.SquadOrderNames,
			action.GetProperty("squad_orders").EnumerateArray().Select(e => e.GetString()).ToArray());
		Assert.Equal(AgentJson.SquadModeNames,
			action.GetProperty("squad_modes").EnumerateArray().Select(e => e.GetString()).ToArray());
		Assert.Equal(AgentJson.SquadPhaseNames,
			action.GetProperty("squad_phases").EnumerateArray().Select(e => e.GetString()).ToArray());
		Assert.Equal(SquadRoster.SquadCount, action.GetProperty("squads").GetInt32());
		Assert.Contains("squad_order",
			action.GetProperty("commands").EnumerateArray().Select(e => e.GetString()));
	}

	private static JsonElement FindProperty(JsonElement element, string name)
	{
		if (element.ValueKind == JsonValueKind.Object)
		{
			foreach (JsonProperty property in element.EnumerateObject())
			{
				if (property.Name == name)
				{
					return property.Value;
				}

				JsonElement found = FindProperty(property.Value, name);
				if (found.ValueKind != JsonValueKind.Undefined)
				{
					return found;
				}
			}
		}

		return default;
	}

	// ---- the events ------------------------------------------------------------------------

	[Fact]
	public void SquadCommandAndProductionRule_AreAppendedAs45And46_AndProductionRuleIsTheLast()
	{
		Assert.Equal(45, (int)AgentEventKind.SquadCommand);
		Assert.Equal(46, (int)AgentEventKind.ProductionRule);
		Assert.Equal(AgentEventKind.ProductionRule, AgentEventSchema.Last);
		Assert.Equal("squad_command", AgentEventSchema.NameOf(AgentEventKind.SquadCommand));
		Assert.Equal("production_rule", AgentEventSchema.NameOf(AgentEventKind.ProductionRule));
		Assert.Equal(new[] { "peer", "squad", "command", "x", "z", "seconds", "phase", "members", "foreign" },
			AgentEventSchema.FieldsOf(AgentEventKind.SquadCommand).ToArray());
		Assert.Equal(new[] { "peer", "site", "tier", "interval", "squad", "act" },
			AgentEventSchema.FieldsOf(AgentEventKind.ProductionRule).ToArray());
		Assert.Equal("phase", Gdpyr.Playtest.EpisodeMetrics.DefaultFieldOf("squad_command"));
		Assert.Equal("act", Gdpyr.Playtest.EpisodeMetrics.DefaultFieldOf("production_rule"));
	}

	[Fact]
	public void OnlyASquadCommandRecordNamesTheNinthSlot()
	{
		for (byte kind = 0; kind <= (byte)AgentEventSchema.Last; kind++)
		{
			var value = (AgentEventKind)kind;
			int length = AgentEventSchema.FieldsOf(value).Length;
			Assert.Equal(value == AgentEventKind.SquadCommand, length == AgentEventSchema.MaxSlots);
			Assert.Contains(length,
				new[] { AgentEventSchema.BaseSlots, AgentEventSchema.WideSlots, AgentEventSchema.MaxSlots });
		}
	}

	[Fact]
	public void ASquadCommandRecordWritesEveryField_TheForeignCountInTheNinthSlot()
	{
		var buffer = new ArrayBufferWriter<byte>(256);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			AgentJson.WriteEvent(writer, AgentEvent.Make(AgentEventKind.SquadCommand, 1200, 3, 2,
				(int)SquadCommandKind.Take, 40f, 10f, 12.5f, (int)RosterPhase.Striking, 6f, 1));
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		JsonElement root = document.RootElement;
		Assert.Equal("squad_command", root.GetProperty("kind").GetString());
		Assert.Equal(3, root.GetProperty("peer").GetInt32());
		Assert.Equal(2, root.GetProperty("squad").GetInt32());
		Assert.Equal(6, root.GetProperty("command").GetInt32());
		Assert.Equal(40f, root.GetProperty("x").GetSingle());
		Assert.Equal(10f, root.GetProperty("z").GetSingle());
		Assert.Equal(12.5f, root.GetProperty("seconds").GetSingle());
		Assert.Equal(2, root.GetProperty("phase").GetInt32());
		Assert.Equal(6f, root.GetProperty("members").GetSingle());
		Assert.Equal(1, root.GetProperty("foreign").GetInt32());
		Assert.Equal(11, root.EnumerateObject().Count());
	}

	[Fact]
	public void TheNinthSlotIsNotWrittenForAKindThatDoesNotNameIt()
	{
		var buffer = new ArrayBufferWriter<byte>(256);
		using (var writer = new Utf8JsonWriter(buffer))
		{
			AgentJson.WriteEvent(writer, AgentEvent.Make(AgentEventKind.Damage, 7, 1, 2, 3, 4f, 5f, 6f, 7, 8f, 99));
		}

		using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
		Assert.Equal(10, document.RootElement.EnumerateObject().Count());
		Assert.Equal(99, AgentEvent.Make(AgentEventKind.SquadCommand, 1, e: 99).E);
	}

	// ---- the commands ----------------------------------------------------------------------

	[Fact]
	public void AProductionRule_KeepsItsSiteUnitIntervalAndSquad()
	{
		AgentCommand barracks = Assert.Single(Parse(
			"""{"cmd":"production","barracks":1,"tier":0,"every":10,"squad":3}""").Commands.ToArray());
		Assert.Equal(AgentCommandKind.Production, barracks.Kind);
		Assert.False(barracks.AtStructure);
		Assert.Equal(1, barracks.Barracks);
		Assert.Equal(0, barracks.Tier);
		Assert.Equal(10, barracks.Seconds);
		Assert.Equal(3, barracks.Squad);

		AgentCommand structure = Assert.Single(Parse(
			"""{"cmd":"production","slot":2,"tier":5,"every":0}""").Commands.ToArray());
		Assert.True(structure.AtStructure);
		Assert.Equal(2, structure.Slot);
		Assert.Equal(5, structure.Tier);
		Assert.Equal(0, structure.Seconds);
		Assert.Equal(0, structure.Squad);

		// A missing interval is a malformed number the server refuses, not a default.
		Assert.Equal(-1, Assert.Single(Parse("""{"cmd":"production","tier":0}""").Commands.ToArray()).Seconds);
	}

	[Fact]
	public void PauseAndReserve_AreReadAsGiven_AndAPauseWithoutABooleanIsSkipped()
	{
		Assert.True(Assert.Single(Parse("""{"cmd":"production_paused","paused":true}""").Commands.ToArray()).Paused);
		Assert.False(Assert.Single(Parse("""{"cmd":"production_paused","paused":false}""").Commands.ToArray()).Paused);
		Assert.Empty(Parse("""{"cmd":"production_paused"}""").Commands.ToArray());
		Assert.Empty(Parse("""{"cmd":"production_paused","paused":"yes"}""").Commands.ToArray());

		AgentCommand reserve = Assert.Single(Parse("""{"cmd":"production_reserve","points":300}""").Commands.ToArray());
		Assert.Equal(AgentCommandKind.ProductionReserve, reserve.Kind);
		Assert.Equal(300, reserve.Points);
		Assert.Equal(-1, Assert.Single(Parse("""{"cmd":"production_reserve"}""").Commands.ToArray()).Points);
	}

	[Fact]
	public void ASquadCommand_NamesItsSquadOneToEight_AndIsStoredZeroToSeven()
	{
		AgentCommandList list = Parse("""{"cmd":"squad","squad":2,"mode":"add","units":[7,9,11]}""");
		AgentCommand squad = Assert.Single(list.Commands.ToArray());
		Assert.Equal(AgentCommandKind.Squad, squad.Kind);
		Assert.Equal(1, squad.Squad);
		Assert.Equal(RosterMode.Add, squad.Mode);
		Assert.Equal(new[] { 7, 9, 11 }, list.UnitsOf(squad).ToArray());

		// Squad 0 is stored as -1, which the server refuses as a squad that does not exist.
		Assert.Equal(-1, Assert.Single(Parse("""{"cmd":"squad","mode":"set","units":[1]}""").Commands.ToArray()).Squad);

		AgentCommand disband = Assert.Single(Parse("""{"cmd":"disband","squad":8}""").Commands.ToArray());
		Assert.Equal(AgentCommandKind.Disband, disband.Kind);
		Assert.Equal(7, disband.Squad);
	}

	[Fact]
	public void AModeOrAKindTheServerDoesNotKnow_SkipsTheCommand_RatherThanGuessing()
	{
		Assert.Empty(Parse("""{"cmd":"squad","squad":1,"mode":"merge","units":[1]}""").Commands.ToArray());
		Assert.Empty(Parse("""{"cmd":"squad","squad":1,"units":[1]}""").Commands.ToArray());
		Assert.Empty(Parse("""{"cmd":"squad_order","squads":[1],"kind":"flank","target":[1,2]}""").Commands.ToArray());
		Assert.Empty(Parse("""{"cmd":"squad_order","squads":[1],"target":[1,2]}""").Commands.ToArray());
	}

	[Fact]
	public void ASquadOrder_KeepsItsSquadsAsAMask_ItsKindTargetContactAndStaging()
	{
		AgentCommand take = Assert.Single(Parse(
			"""{"cmd":"squad_order","squads":[1,3],"kind":"take","target":[40,10],"staging":[20,5]}""")
			.Commands.ToArray());
		Assert.Equal(AgentCommandKind.SquadOrder, take.Kind);
		Assert.Equal(SquadCommandKind.Take, take.SquadOrder);
		Assert.Equal(0b101, take.Squads);
		Assert.Equal(40f, take.X);
		Assert.Equal(10f, take.Z);
		Assert.True(take.Staged);
		Assert.Equal(20f, take.StagingX);
		Assert.Equal(5f, take.StagingZ);

		AgentCommand assault = Assert.Single(Parse(
			"""{"cmd":"squad_order","squads":8,"kind":"assault","target":[1,2],"target_owner":17}""")
			.Commands.ToArray());
		Assert.Equal(SquadCommandKind.Assault, assault.SquadOrder);
		Assert.Equal(0b1000_0000, assault.Squads);
		Assert.Equal(17, assault.TargetOwnerId);
		Assert.False(assault.Staged);

		AgentCommand stop = Assert.Single(Parse("""{"cmd":"squad_order","squads":[2],"kind":"stop"}""")
			.Commands.ToArray());
		Assert.Equal(SquadCommandKind.Stop, stop.SquadOrder);
		Assert.Equal(0b10, stop.Squads);
	}

	[Theory]
	[InlineData("""{"squads":[0]}""")]
	[InlineData("""{"squads":[1,9]}""")]
	[InlineData("""{"squads":9}""")]
	[InlineData("""{"squads":"1"}""")]
	[InlineData("""{"squads":[1.5]}""")]
	[InlineData("""{}""")]
	public void ASquadOutsideOneToEight_MakesTheOrderNameNoSquad_WhichTheServerRefuses(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);
		Assert.Equal(0, AgentCommandParser.SquadMask(document.RootElement));
	}

	// ---- list_squads and list_production --------------------------------------------------

	[Fact]
	public void ListSquads_WritesAllEight_WithMembersCommandPhaseAndPoints()
	{
		var roster = new SquadRoster();
		roster.Set(0, new[] { new RosterUnit(11), new RosterUnit(12), new RosterUnit(13) }, 3, 100);
		roster.Command(0, new RosterCommand
		{
			Kind = SquadCommandKind.Take,
			Target = new Vector3(40f, 0f, 10f),
			StagingPoint = new Vector3(20f, 0f, 5f),
			HasStaging = true,
		}, 3, 120);
		roster.Detach(12, 4);
		roster.Set(4, new[] { new RosterUnit(21) }, 4, 130);

		using JsonDocument document = Write(writer =>
			AgentJson.WriteSquads(writer, roster, 120 + 3 * SimConfig.TickRate, new ushort[SimConfig.MaxUnits]));
		JsonElement[] squads = document.RootElement.GetProperty("squads").EnumerateArray().ToArray();

		Assert.Equal(SquadRoster.SquadCount, squads.Length);
		Assert.Equal(Enumerable.Range(1, 8), squads.Select(s => s.GetProperty("squad").GetInt32()));

		JsonElement first = squads[0];
		Assert.Equal(3, first.GetProperty("owner").GetInt32());
		Assert.Equal(new[] { 11, 12, 13 }, first.GetProperty("members").EnumerateArray().Select(e => e.GetInt32()));
		Assert.Equal(new[] { 12 }, first.GetProperty("detached").EnumerateArray().Select(e => e.GetInt32()));
		Assert.Equal("take", first.GetProperty("command").GetString());
		Assert.Equal("gathering", first.GetProperty("phase").GetString());
		Assert.Equal(3f, first.GetProperty("seconds").GetSingle());
		Assert.Equal(new[] { 20f, 5f }, first.GetProperty("staging").EnumerateArray().Select(e => e.GetSingle()));
		Assert.Equal(new[] { 40f, 10f }, first.GetProperty("target").EnumerateArray().Select(e => e.GetSingle()));
		Assert.Equal(1, first.GetProperty("foreign").GetInt32());

		// A squad without a command: its members, no phase, and no points.
		JsonElement fifth = squads[4];
		Assert.Equal(4, fifth.GetProperty("owner").GetInt32());
		Assert.Equal(new[] { 21 }, fifth.GetProperty("members").EnumerateArray().Select(e => e.GetInt32()));
		Assert.Equal("none", fifth.GetProperty("command").GetString());
		Assert.Equal("none", fifth.GetProperty("phase").GetString());
		Assert.Equal(JsonValueKind.Null, fifth.GetProperty("staging").ValueKind);
		Assert.Equal(JsonValueKind.Null, fifth.GetProperty("target").ValueKind);
		Assert.Equal(0f, fifth.GetProperty("seconds").GetSingle());
		Assert.Equal(0, squads[7].GetProperty("owner").GetInt32());
	}

	[Fact]
	public void ListProduction_WritesEachRuleWithItsSiteAsACommandNamesIt()
	{
		var rules = new ProductionRules();
		rules.Set(ProductionSite.Barracks(1), 0, 10, 2, 50, 4 * SimConfig.TickRate, 3, 600);
		rules.Set(ProductionSite.Structure(4), 5, 30, 0, 150, 10 * SimConfig.TickRate, 4, 900);
		rules.SetReserve(200);

		using JsonDocument document = Write(writer => AgentJson.WriteProduction(writer, rules, 600));
		JsonElement root = document.RootElement;
		Assert.False(root.GetProperty("paused").GetBoolean());
		Assert.Equal(200, root.GetProperty("reserve").GetInt32());

		JsonElement[] listed = root.GetProperty("rules").EnumerateArray().ToArray();
		Assert.Equal(2, listed.Length);

		JsonElement door = listed[0];
		Assert.Equal(1, door.GetProperty("barracks").GetInt32());
		Assert.False(door.TryGetProperty("slot", out _));
		Assert.Equal(0, door.GetProperty("tier").GetInt32());
		Assert.Equal(10, door.GetProperty("every").GetInt32());
		Assert.Equal(2, door.GetProperty("squad").GetInt32());
		Assert.Equal("pending", door.GetProperty("status").GetString());
		Assert.Equal(600, door.GetProperty("next_tick").GetInt32());
		Assert.Equal(0f, door.GetProperty("next_seconds").GetSingle());
		Assert.Equal(3, door.GetProperty("setter").GetInt32());

		JsonElement tower = listed[1];
		Assert.Equal(4, tower.GetProperty("slot").GetInt32());
		Assert.False(tower.TryGetProperty("barracks", out _));
		Assert.Equal(5, tower.GetProperty("tier").GetInt32());
		Assert.Equal(30, tower.GetProperty("every").GetInt32());
		Assert.Equal(5f, tower.GetProperty("next_seconds").GetSingle());
		Assert.Equal(4, tower.GetProperty("setter").GetInt32());

		rules.SetPaused(true);
		using JsonDocument paused = Write(writer => AgentJson.WriteProduction(writer, rules, 600));
		Assert.True(paused.RootElement.GetProperty("paused").GetBoolean());
		Assert.All(paused.RootElement.GetProperty("rules").EnumerateArray(),
			rule => Assert.Equal("paused", rule.GetProperty("status").GetString()));
	}

	[Fact]
	public void NoRosterAndNoRules_ListNothing_RatherThanFailing()
	{
		using JsonDocument squads = Write(writer => AgentJson.WriteSquads(writer, null, 0, Span<ushort>.Empty));
		Assert.Empty(squads.RootElement.GetProperty("squads").EnumerateArray());

		using JsonDocument production = Write(writer => AgentJson.WriteProduction(writer, null, 0));
		Assert.Empty(production.RootElement.GetProperty("rules").EnumerateArray());
	}
}
