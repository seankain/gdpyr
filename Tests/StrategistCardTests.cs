using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Gdpyr.Sim;
using Gdpyr.Ui;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The strategist's command card (<see cref="StrategistCards"/>): which card a selection
/// gets, that its buttons print the keys the input map really has, and that every key
/// the strategist had before the card took the key list's place is still bound to the
/// same action. The engine is the only thing that reads the input map, so the last two
/// read its text, as <see cref="VehicleControlsTests"/> does.
/// </summary>
public class StrategistCardTests
{
	// ---- which card --------------------------------------------------------------

	[Fact]
	public void NothingSelected_HasNoCard()
	{
		Assert.Equal(StrategistCardMode.None, StrategistCards.Choose(false, false, selected: 0, builders: 0, vehicles: 0));
	}

	[Fact]
	public void OnlyBuilders_GetTheBuilderCard()
	{
		Assert.Equal(StrategistCardMode.Builders, StrategistCards.Choose(false, false, selected: 1, builders: 1, vehicles: 0));
		Assert.Equal(StrategistCardMode.Builders, StrategistCards.Choose(false, false, selected: 4, builders: 4, vehicles: 0));
	}

	[Fact]
	public void BuildersWithAnythingElse_GetTheCardForTheRest()
	{
		Assert.Equal(StrategistCardMode.Units, StrategistCards.Choose(false, false, selected: 3, builders: 2, vehicles: 0));
		Assert.Equal(StrategistCardMode.Vehicles, StrategistCards.Choose(false, false, selected: 3, builders: 2, vehicles: 1));
	}

	[Fact]
	public void UnitsAndVehicles_GetTheirCards()
	{
		Assert.Equal(StrategistCardMode.Units, StrategistCards.Choose(false, false, selected: 5, builders: 0, vehicles: 0));
		Assert.Equal(StrategistCardMode.Vehicles, StrategistCards.Choose(false, false, selected: 1, builders: 0, vehicles: 1));
		Assert.Equal(StrategistCardMode.Vehicles, StrategistCards.Choose(false, false, selected: 6, builders: 0, vehicles: 1));
	}

	[Fact]
	public void AClickedBuilding_WinsOverEverythingElse()
	{
		Assert.Equal(StrategistCardMode.Barracks, StrategistCards.Choose(false, true, selected: 0, builders: 0, vehicles: 0));
		Assert.Equal(StrategistCardMode.Structure, StrategistCards.Choose(true, false, selected: 0, builders: 0, vehicles: 0));
		Assert.Equal(StrategistCardMode.Structure, StrategistCards.Choose(true, true, selected: 2, builders: 2, vehicles: 0));
		Assert.Equal(StrategistCardMode.Barracks, StrategistCards.Choose(false, true, selected: 2, builders: 2, vehicles: 0));
	}

	[Theory]
	[InlineData(StrategistCardMode.None, false)]
	[InlineData(StrategistCardMode.Barracks, false)]
	[InlineData(StrategistCardMode.Structure, false)]
	[InlineData(StrategistCardMode.Builders, true)]
	[InlineData(StrategistCardMode.Vehicles, true)]
	[InlineData(StrategistCardMode.Units, true)]
	public void OnlyCardsForUnits_HaveTheOrderRow(StrategistCardMode mode, bool orders)
	{
		Assert.Equal(orders, StrategistCards.HasOrders(mode));
	}

	// ---- what the buttons do -------------------------------------------------------

	[Fact]
	public void AnOrderButton_Arms_AndPressedAgain_PutsItAway()
	{
		Assert.Equal(OrderKind.Attack, StrategistCards.ArmFromCard(OrderKind.Move, OrderKind.Attack));
		Assert.Equal(OrderKind.Move, StrategistCards.ArmFromCard(OrderKind.Attack, OrderKind.Attack));
		Assert.Equal(OrderKind.Patrol, StrategistCards.ArmFromCard(OrderKind.Attack, OrderKind.Patrol));
	}

	[Fact]
	public void TheFooter_SaysWhatTheNextRightClickDoes()
	{
		Assert.Equal("right-click: move · on a site: build or mend it",
			StrategistCards.RightClick(StrategistCardMode.Builders, OrderKind.Move, null));
		Assert.Equal("right-click: attack-move", StrategistCards.RightClick(StrategistCardMode.Builders, OrderKind.Attack, null));
		Assert.Equal("right-click: place the pillbox · turn the view to turn it",
			StrategistCards.RightClick(StrategistCardMode.Builders, OrderKind.Move, "pillbox"));
		Assert.Equal("right-click: place the sandbag wall · turn the view to turn it",
			StrategistCards.RightClick(StrategistCardMode.Units, OrderKind.Move, "sandbag wall"));
		Assert.Equal("right-click: drive there", StrategistCards.RightClick(StrategistCardMode.Vehicles, OrderKind.Move, null));
		Assert.Equal("right-click: patrol", StrategistCards.RightClick(StrategistCardMode.Units, OrderKind.Patrol, null));
		Assert.Equal("right-click the ground: rally point",
			StrategistCards.RightClick(StrategistCardMode.Barracks, OrderKind.Move, null));
		Assert.Equal("right-click the ground: rally point",
			StrategistCards.RightClick(StrategistCardMode.Structure, OrderKind.Move, "pillbox"));
		Assert.Equal(string.Empty, StrategistCards.RightClick(StrategistCardMode.None, OrderKind.Move, null));
	}

	[Fact]
	public void TheBuilderCard_OffersEveryStructure_Once()
	{
		Assert.Equal(StructureKinds.Count, StrategistCards.Structures.Length);
		Assert.Equal(StrategistCards.Structures.Length, StrategistCards.StructureKeys.Length);
		for (byte kind = 0; kind < StructureKinds.Count; kind++)
		{
			Assert.Single(StrategistCards.Structures, s => s == kind);
		}
	}

	// ---- the keys ----------------------------------------------------------------

	[Fact]
	public void TheCardsKeys_AreTheInputMapsKeys()
	{
		Dictionary<string, int> keys = Keys();

		string[] orders = { "rts_order_attack", "rts_order_patrol", "rts_order_defend", "rts_order_stop" };
		Assert.Equal(orders.Length, StrategistCards.Orders.Length);
		Assert.Equal(orders.Length, StrategistCards.OrderKeys.Length);
		for (int i = 0; i < orders.Length; i++)
		{
			Assert.Equal(StrategistCards.OrderKeys[i][0], (char)keys[orders[i]]);
		}

		var places = new Dictionary<byte, string>
		{
			[StructureKinds.Pillbox] = "rts_place_pillbox",
			[StructureKinds.SandbagWall] = "rts_place_sandbags",
			[StructureKinds.SniperTower] = "rts_place_tower",
			[StructureKinds.Outpost] = "rts_place_outpost",
		};
		for (int i = 0; i < StrategistCards.Structures.Length; i++)
		{
			Assert.Equal(StrategistCards.StructureKeys[i][0], (char)keys[places[StrategistCards.Structures[i]]]);
		}
	}

	/// <summary>
	/// Every strategist key as it was when the key list was always on screen. The card
	/// was to take the list's place without taking a key away or moving one.
	/// </summary>
	[Fact]
	public void EveryStrategistKey_IsWhereItWas()
	{
		var before = new Dictionary<string, int>
		{
			["rts_rotate_left"] = 'Q',
			["rts_rotate_right"] = 'E',
			["rts_order_attack"] = 'X',
			["rts_order_patrol"] = 'C',
			["rts_order_defend"] = 'B',
			["rts_order_stop"] = 'Z',
			["rts_select_all"] = 'F',
			["rts_build_infantry"] = '1',
			["rts_build_technical"] = '2',
			["rts_build_tank"] = '3',
			["rts_cancel_build"] = 4194308, // Backspace
			["rts_build_builder"] = '4',
			["rts_place_pillbox"] = '5',
			["rts_place_sandbags"] = '6',
			["rts_place_tower"] = '7',
			["rts_build_supply"] = '8',
			["rts_build_sniper"] = '9',
			["rts_build_gunner"] = '0',
			["rts_unload"] = 'U',
			["rts_toggle_tactics"] = 'H',
			["rts_build_dropship"] = 'T',
		};

		Dictionary<string, int> keys = Keys();
		foreach ((string action, int key) in before)
		{
			Assert.True(keys.TryGetValue(action, out int now), $"{action} is gone from the input map");
			Assert.Equal(key, now);
		}

		// And the controller still reads every one of them, the mouse's included.
		string controller = File.ReadAllText(Repo("Scripts/Rts/StrategistController.cs"));
		foreach (System.Text.RegularExpressions.Match action in Regex.Matches(File.ReadAllText(Repo("project.godot")), @"^(rts_\w+)=\{", RegexOptions.Multiline))
		{
			Assert.Contains($"\"{action.Groups[1].Value}\"", controller);
		}
	}

	[Fact]
	public void TheEightDigitKeys_MatchExactly()
	{
		// Ctrl, Ctrl+Shift and Shift with 1–8 are the squad keys (docs/SQUADS.md §7, SQ-D8): an
		// inexact match would also queue a unit or arm a placement. The digit row's 9 and 0, and
		// every other key, stay inexact: no chord is on them.
		var digits = new SortedSet<string>();
		foreach ((string action, (int key, bool shift, bool ctrl)) in Chords())
		{
			if (key >= '1' && key <= '8' && !shift && !ctrl)
			{
				digits.Add(action);
			}
		}

		Assert.Equal(
			new SortedSet<string>
			{
				"rts_build_infantry", "rts_build_technical", "rts_build_tank", "rts_build_builder", "rts_build_supply",
				"rts_place_pillbox", "rts_place_sandbags", "rts_place_tower",
			},
			digits);

		string controller = File.ReadAllText(Repo("Scripts/Rts/StrategistController.cs"));
		foreach (string action in digits)
		{
			Assert.Contains($"IsActionPressed(\"{action}\", exactMatch: true)", controller);
			Assert.DoesNotContain($"IsActionPressed(\"{action}\")", controller);
			Assert.DoesNotContain($"IsActionJustPressed(\"{action}\")", controller);
		}
	}

	[Fact]
	public void TheKeyListKeyIsK_AndNothingElseIsOnIt()
	{
		Dictionary<string, int> keys = Keys();
		Assert.Equal('K', keys["rts_toggle_keys"]);
		Assert.Single(Regex.Matches(File.ReadAllText(Repo("project.godot")), @"""physical_keycode"":75\b"));
		Assert.Contains("K hide this list", StrategistCards.KeyList);
	}

	[Fact]
	public void TheKeyList_NamesEveryCardKey()
	{
		foreach (string key in StrategistCards.OrderKeys)
		{
			Assert.Contains($"{key} ", StrategistCards.KeyList);
		}

		foreach (string key in StrategistCards.StructureKeys)
		{
			Assert.Contains($"{key} ", StrategistCards.KeyList);
		}
	}

	// ---- the squad keys (docs/SQUADS.md §7, SQ-D8) -------------------------------

	[Fact]
	public void TheSquadKeys_AreCtrlCtrlShiftAndShift_OnTheDigitsOneToEight()
	{
		Dictionary<string, (int key, bool shift, bool ctrl)> chords = Chords();
		for (int n = 1; n <= 8; n++)
		{
			Assert.Equal(('0' + n, false, true), chords[$"rts_squad_set_{n}"]);
			Assert.Equal(('0' + n, true, true), chords[$"rts_squad_add_{n}"]);
			Assert.Equal(('0' + n, true, false), chords[$"rts_squad_select_{n}"]);
		}

		// No other action is on any of those chords, nor on a plain digit beside its build or place key.
		var seen = new HashSet<(int, bool, bool)>();
		foreach ((string action, (int key, bool shift, bool ctrl) chord) in chords)
		{
			Assert.True(seen.Add(chord), $"{action} shares its key and modifiers with another action");
		}
	}

	[Fact]
	public void TheSquadKeys_AreReadExactly_AndEachIsNamedInTheController()
	{
		string controller = File.ReadAllText(Repo("Scripts/Rts/StrategistController.cs"));
		for (int n = 1; n <= 8; n++)
		{
			Assert.Contains($"\"rts_squad_set_{n}\"", controller);
			Assert.Contains($"\"rts_squad_add_{n}\"", controller);
			Assert.Contains($"\"rts_squad_select_{n}\"", controller);
		}

		// The three tables are read with an exact match: Ctrl+Shift+1 is not also Ctrl+1 or Shift+1.
		Assert.Contains("IsActionPressed(SquadSetActions[n], exactMatch: true)", controller);
		Assert.Contains("IsActionPressed(SquadAddActions[n], exactMatch: true)", controller);
		Assert.Contains("IsActionPressed(SquadSelectActions[n], exactMatch: true)", controller);
	}

	[Fact]
	public void TheKeyList_NamesTheSquadKeys()
	{
		Assert.Contains("Ctrl+1-8", StrategistCards.KeyList);
		Assert.Contains("Ctrl+Shift+1-8", StrategistCards.KeyList);
		Assert.Contains("Shift+1-8", StrategistCards.KeyList);
	}

	// ---- Take and Assault (docs/SQUADS.md §6.2–§6.3, §7) ----------------------------

	[Fact]
	public void TakeIsY_AndAssaultIsN_BareKeys_ReadExactly()
	{
		Dictionary<string, (int key, bool shift, bool ctrl)> chords = Chords();
		Assert.Equal(('Y', false, false), chords["rts_squad_take"]);
		Assert.Equal(('N', false, false), chords["rts_squad_assault"]);
		Assert.Equal(new[] { SquadCommandKind.Take, SquadCommandKind.Assault }, StrategistCards.SquadCommands);
		Assert.Equal(new[] { "Y", "N" }, StrategistCards.SquadCommandKeys);

		string controller = File.ReadAllText(Repo("Scripts/Rts/StrategistController.cs"));
		Assert.Contains("IsActionPressed(\"rts_squad_take\", exactMatch: true)", controller);
		Assert.Contains("IsActionPressed(\"rts_squad_assault\", exactMatch: true)", controller);
	}

	[Fact]
	public void TheKeyList_NamesTakeAndAssault_AndShiftForTheStagingPoint()
	{
		Assert.Contains("Y take a control point", StrategistCards.KeyList);
		Assert.Contains("N assault a point or an enemy", StrategistCards.KeyList);
		Assert.Contains("Shift+RMB first places where they gather", StrategistCards.KeyList);
		Assert.Contains("lowest free one", StrategistCards.KeyList);
	}

	[Fact]
	public void ATakeOrAssaultButton_Arms_AndPressedAgain_PutsItAway()
	{
		Assert.Equal(SquadCommandKind.Take, StrategistCards.ArmCommandFromCard(SquadCommandKind.None, SquadCommandKind.Take));
		Assert.Equal(SquadCommandKind.None, StrategistCards.ArmCommandFromCard(SquadCommandKind.Take, SquadCommandKind.Take));
		Assert.Equal(SquadCommandKind.Assault,
			StrategistCards.ArmCommandFromCard(SquadCommandKind.Take, SquadCommandKind.Assault));
	}

	[Fact]
	public void TheFooter_WhileATakeOrAssaultIsArmed_SaysWhereTheStagingPointIs()
	{
		Assert.Equal("right-click a control point: take it · Shift+right-click: place the staging point",
			StrategistCards.RightClick(SquadCommandKind.Take, stagingChosen: false, gathers: true));
		Assert.Equal("right-click: assault there · on an enemy: assault them · staging point placed",
			StrategistCards.RightClick(SquadCommandKind.Assault, stagingChosen: true, gathers: true));
		Assert.Equal("right-click a control point: take it · no gathering under legacy",
			StrategistCards.RightClick(SquadCommandKind.Take, stagingChosen: true, gathers: false));
	}

	[Fact]
	public void TheButtons_SayUnderLegacyThatTheyDoNotGather()
	{
		foreach (SquadCommandKind kind in StrategistCards.SquadCommands)
		{
			Assert.DoesNotContain(StrategistCards.NoGathering, StrategistCards.DescribeSquadCommand(kind, gathers: true));
			Assert.Contains("Shift+right-click", StrategistCards.DescribeSquadCommand(kind, gathers: true));
			Assert.Contains(StrategistCards.NoGathering, StrategistCards.DescribeSquadCommand(kind, gathers: false));
		}

		Assert.Equal("no gathering under legacy", StrategistCards.NoGathering);
	}

	[Fact]
	public void ATakeOrAssault_GoesToTheWholeSquadsSelected()
	{
		byte squads = (byte)(SquadRoster.MaskOf(1) | SquadRoster.MaskOf(4));
		Assert.Equal(squads, StrategistCards.PlannedSquads(squads, 9, taken: 0xFF, out int formInto));
		Assert.Equal(-1, formInto);
	}

	[Fact]
	public void ASelectionThatIsNotWholeSquads_GoesIntoTheLowestFreeSquadFirst()
	{
		byte taken = (byte)(SquadRoster.MaskOf(0) | SquadRoster.MaskOf(1) | SquadRoster.MaskOf(3));
		Assert.Equal(SquadRoster.MaskOf(2), StrategistCards.PlannedSquads(0, 5, taken, out int formInto));
		Assert.Equal(2, formInto);

		Assert.Equal(SquadRoster.MaskOf(0), StrategistCards.PlannedSquads(0, 1, 0, out formInto));
		Assert.Equal(0, formInto);
	}

	[Fact]
	public void WithNoSquadFree_OrNothingSelected_NothingIsSent()
	{
		Assert.Equal(0, StrategistCards.PlannedSquads(0, 6, 0xFF, out int formInto));
		Assert.Equal(-1, formInto);
		Assert.Equal(0, StrategistCards.PlannedSquads(SquadRoster.MaskOf(2), 0, 0, out formInto));
		Assert.Equal(-1, formInto);
	}

	[Theory]
	[InlineData(SquadCommandKind.Take, RosterPhase.Gathering, true, true, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Gathering, true, true, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Gathering, false, false, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Striking, true, false, true)]
	[InlineData(SquadCommandKind.Take, RosterPhase.Holding, true, false, true)]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Done, true, false, false)]
	[InlineData(SquadCommandKind.Attack, RosterPhase.None, false, false, false)]
	[InlineData(SquadCommandKind.Take, RosterPhase.None, true, false, false)]
	public void TheMarkers_ShowTheStagingPointWhileGathering_AndTheTargetUntilDone(SquadCommandKind kind,
		RosterPhase phase, bool hasStaging, bool staging, bool target)
	{
		var view = new SquadView { Kind = kind, Phase = phase, HasStaging = hasStaging };
		Assert.Equal(staging, StrategistCards.ShowsStaging(view));
		Assert.Equal(target, StrategistCards.ShowsTarget(view));
	}

	[Fact]
	public void ASecondSelectWithinTheWindow_CentresTheCamera()
	{
		Assert.False(StrategistCards.IsDoublePress(squad: 0, lastSquad: -1, seconds: 0.1, lastSeconds: 0.0));
		Assert.True(StrategistCards.IsDoublePress(0, 0, 10.3, 10.0));
		Assert.True(StrategistCards.IsDoublePress(0, 0, StrategistCards.DoublePressSeconds, 0.0));
		Assert.False(StrategistCards.IsDoublePress(0, 0, StrategistCards.DoublePressSeconds + 0.01, 0.0));
		Assert.False(StrategistCards.IsDoublePress(0, 0, 9.9, 10.0));
		Assert.False(StrategistCards.IsDoublePress(1, 0, 10.1, 10.0));
		Assert.Equal(0.4, StrategistCards.DoublePressSeconds);
	}

	[Theory]
	[InlineData(SquadCommandKind.None, RosterPhase.None, 0, "")]
	[InlineData(SquadCommandKind.Defend, RosterPhase.None, 5, "defend")]
	[InlineData(SquadCommandKind.Take, RosterPhase.Gathering, 6, "take · gathering")]
	[InlineData(SquadCommandKind.Take, RosterPhase.Striking, 6, "take · striking")]
	[InlineData(SquadCommandKind.Take, RosterPhase.Holding, 6, "take · holding")]
	[InlineData(SquadCommandKind.Assault, RosterPhase.Done, 4, "assault · done")]
	public void ASquadButton_SaysItsCommandAndPhase(SquadCommandKind kind, RosterPhase phase, int members,
		string command)
	{
		Assert.Equal(command, StrategistCards.SquadCommand(kind, phase));
		string label = StrategistCards.SquadLabel(2, members, kind, phase);
		Assert.StartsWith($"3 · {members}", label);
		if (command.Length > 0)
		{
			Assert.EndsWith(command, label);
		}
	}

	// ---- whole squads and squad orders (docs/SQUADS.md §6.1, §7, SQ5) ---------------------

	[Fact]
	public void SelectingASquad_MakesTheSelectionThatSquad_WhateverItWas()
	{
		Assert.Equal(0b0000_0100, StrategistCards.SquadsAfterSelect(0, 2, add: false, hadSelection: true));
		Assert.Equal(0b0000_0100, StrategistCards.SquadsAfterSelect(0b1000_0001, 2, add: false, hadSelection: true));
		Assert.Equal(0b1000_0000, StrategistCards.SquadsAfterSelect(0, 7, add: false, hadSelection: false));
	}

	[Fact]
	public void AddingASquad_ToWholeSquadsOrToNothing_IsWholeSquads_AndToAnythingElseIsNot()
	{
		Assert.Equal(0b0000_0110, StrategistCards.SquadsAfterSelect(0b0000_0010, 2, add: true, hadSelection: true));
		Assert.Equal(0b0000_0100, StrategistCards.SquadsAfterSelect(0, 2, add: true, hadSelection: false));
		Assert.Equal(0, StrategistCards.SquadsAfterSelect(0, 2, add: true, hadSelection: true));
		Assert.Equal(0b0000_0010, StrategistCards.SquadsAfterSelect(0b0000_0010, 1, add: true, hadSelection: true));
	}

	[Fact]
	public void MakingASquadOfTheSelection_MakesItThatSquad_AndAddingToOneDoesNot()
	{
		Assert.Equal(0b0000_1000, StrategistCards.SquadsAfterForming(3, set: true, aircraftSelected: false));
		Assert.Equal(0, StrategistCards.SquadsAfterForming(3, set: true, aircraftSelected: true));
		Assert.Equal(0, StrategistCards.SquadsAfterForming(3, set: false, aircraftSelected: false));
	}

	[Theory]
	[InlineData(OrderKind.Move, true)]
	[InlineData(OrderKind.Attack, true)]
	[InlineData(OrderKind.Patrol, true)]
	[InlineData(OrderKind.Defend, true)]
	[InlineData(OrderKind.Stop, true)]
	[InlineData(OrderKind.Strike, false)]
	[InlineData(OrderKind.Embark, false)]
	[InlineData(OrderKind.Build, false)]
	public void AnOrderToWholeSquads_IsASquadCommand_WhenItIsOneOfTheFivePlainOrders(OrderKind kind, bool squad)
	{
		Assert.Equal(squad, StrategistCards.IsSquadOrder(0b0000_0010, 6, kind));
		Assert.False(StrategistCards.IsSquadOrder(0, 6, kind));
		Assert.False(StrategistCards.IsSquadOrder(0b0000_0010, 0, kind));
	}

	[Fact]
	public void TheCard_NamesTheWholeSquadsSelected()
	{
		Assert.Equal("Squad 2 · 6", StrategistCards.SquadsTitle(0b0000_0010, 6));
		Assert.Equal("Squads 2 + 3 · 11", StrategistCards.SquadsTitle(0b0000_0110, 11));
		Assert.Equal("Squads 1 + 8 · 3", StrategistCards.SquadsTitle(0b1000_0001, 3));
		Assert.Equal(string.Empty, StrategistCards.SquadsTitle(0, 4));
	}

	[Fact]
	public void TheKeyList_SaysWhatAnOrderToASquadDoes_AndWhereARuleWithNoSquadSendsItsUnits()
	{
		Assert.Contains("an order to a squad selected whole is its standing order", StrategistCards.KeyList);
		Assert.Contains("an order to some of its units takes them off it", StrategistCards.KeyList);
		Assert.Contains("none: the side's pool", StrategistCards.KeyList);
	}

	/// <summary>Each <c>rts_*</c> action's first key, with whether it wants Shift and Ctrl.</summary>
	private static Dictionary<string, (int key, bool shift, bool ctrl)> Chords()
	{
		var chords = new Dictionary<string, (int, bool, bool)>();
		string project = File.ReadAllText(Repo("project.godot"));
		foreach (System.Text.RegularExpressions.Match action in Regex.Matches(project,
			@"^(rts_\w+)=\{[^}]*?""shift_pressed"":(true|false),""ctrl_pressed"":(true|false)[^}]*?""physical_keycode"":(\d+)",
			RegexOptions.Multiline))
		{
			chords[action.Groups[1].Value] = (int.Parse(action.Groups[4].Value), action.Groups[2].Value == "true",
				action.Groups[3].Value == "true");
		}

		return chords;
	}

	/// <summary>Each <c>rts_*</c> action in the input map that is on a key, and its physical keycode.</summary>
	private static Dictionary<string, int> Keys()
	{
		var keys = new Dictionary<string, int>();
		string project = File.ReadAllText(Repo("project.godot"));
		foreach (System.Text.RegularExpressions.Match action in Regex.Matches(project, @"^(rts_\w+)=\{[^}]*?""physical_keycode"":(\d+)", RegexOptions.Multiline))
		{
			keys[action.Groups[1].Value] = int.Parse(action.Groups[2].Value);
		}

		return keys;
	}

	private static string Repo(string relative)
	{
		for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
		{
			string candidate = Path.Combine(at.FullName, relative);
			if (File.Exists(candidate) && File.Exists(Path.Combine(at.FullName, "project.godot")))
			{
				return candidate;
			}
		}

		throw new InvalidOperationException($"no {relative} above {AppContext.BaseDirectory}");
	}

	// ---- a production rule's row (docs/SQUADS.md §4.4) --------------------------

	[Theory]
	[InlineData(20, 2, ProductionStatus.Queued, false, 7, "auto every 20 s → squad 2 · next 0:07")]
	[InlineData(90, 0, ProductionStatus.Queued, false, 75, "auto every 90 s → pool · next 1:15")]
	[InlineData(20, 0, ProductionStatus.Pending, false, -3, "auto every 20 s → pool · next 0:00")]
	[InlineData(20, 0, ProductionStatus.WaitingQueue, false, 0, "auto every 20 s → pool · waiting: queue full")]
	[InlineData(20, 0, ProductionStatus.WaitingField, false, 0, "auto every 20 s → pool · waiting: field full")]
	[InlineData(20, 0, ProductionStatus.WaitingEntry, false, 0, "auto every 20 s → pool · waiting: last unit")]
	[InlineData(20, 0, ProductionStatus.HeldBack, false, 0, "auto every 20 s → pool · waiting: another rule")]
	[InlineData(20, 0, ProductionStatus.Refused, false, 0, "auto every 20 s → pool · refused")]
	[InlineData(20, 3, ProductionStatus.Queued, true, 4, "auto paused")]
	[InlineData(20, 3, ProductionStatus.Paused, false, 4, "auto paused")]
	public void ARulesRow_SaysWhatItDoesAndWhatItWaitsFor(int seconds, byte squad, ProductionStatus status, bool paused,
		int toNext, string expected)
	{
		Assert.Equal(expected, StrategistCards.RuleStatus(seconds, squad, status, paused, toNext, 50, 0, 1000));
	}

	[Fact]
	public void ARuleShortOfPoints_SaysWhatItNeedsAndWhatThereIs()
	{
		Assert.Equal("auto every 20 s → pool · waiting: points (400, have 230)",
			StrategistCards.RuleStatus(20, 0, ProductionStatus.WaitingPoints, false, 0, 400, 0, 230));
		Assert.Equal("auto every 20 s → pool · waiting: points (400 + 100 kept, have 230)",
			StrategistCards.RuleStatus(20, 0, ProductionStatus.WaitingPoints, false, 0, 400, 100, 230));
	}

	[Fact]
	public void ARulesSquadButton_GoesRoundNoneAndOneToEight_BothWays()
	{
		byte squad = 0;
		for (int i = 1; i <= 8; i++)
		{
			squad = StrategistCards.NextRuleSquad(squad, back: false);
			Assert.Equal(i, squad);
		}

		Assert.Equal(0, StrategistCards.NextRuleSquad(8, back: false));
		Assert.Equal(8, StrategistCards.NextRuleSquad(0, back: true));
		Assert.Equal(1, StrategistCards.NextRuleSquad(2, back: true));
		Assert.Equal(0, StrategistCards.NextRuleSquad(200, back: false));
	}

	[Fact]
	public void ARulesInterval_StepsByFive_OrOneWithShift()
	{
		Assert.Equal(5, StrategistCards.RuleStepSeconds(fine: false));
		Assert.Equal(1, StrategistCards.RuleStepSeconds(fine: true));
	}
}
