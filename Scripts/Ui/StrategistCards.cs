using System;
using Gdpyr.Sim;

namespace Gdpyr.Ui;

/// <summary>What the strategist's command card is up for, chosen by <see cref="StrategistCards.Choose"/>.</summary>
public enum StrategistCardMode : byte
{
	/// <summary>Nothing selected: no card.</summary>
	None = 0,

	/// <summary>A barracks clicked on: its queue, a button per unit it trains.</summary>
	Barracks = 1,

	/// <summary>A finished sniper tower, pillbox or outpost clicked on: its queue, a button per unit it trains.</summary>
	Structure = 2,

	/// <summary>Nothing but builders selected: a button per structure they put up, and the orders.</summary>
	Builders = 3,

	/// <summary>Vehicles that carry units in the selection: who is aboard, unload, and the orders.</summary>
	Vehicles = 4,

	/// <summary>Any other selection of units: the orders, and tactics where they mean anything.</summary>
	Units = 5,
}

/// <summary>
/// The engine-free half of the strategist's command card (<see cref="StrategistHud"/>):
/// which card a selection gets, what its buttons are and which key each one is, and
/// what the next right-click means.
///
/// The card is the one place a new strategist reads the controls from — a button
/// per thing the selection can do, with its key printed on it — so the key list
/// can stay folded away until somebody asks for it (<c>K</c>). Kept apart from the
/// HUD so that "a selection of nothing but builders gets the builder card" and
/// "the card's keys are the input map's keys" are answered by <c>dotnet test</c>
/// rather than by standing a match up.
/// </summary>
public static class StrategistCards
{
	/// <summary>
	/// The orders on the card's order row, in the order their keys sit on the
	/// keyboard. Move is not on it: it is what a right-click does when none is armed.
	/// </summary>
	public static readonly OrderKind[] Orders = { OrderKind.Attack, OrderKind.Patrol, OrderKind.Defend, OrderKind.Stop };

	/// <summary>The key for each of <see cref="Orders"/>, printed on its button: the input map's <c>rts_order_*</c>.</summary>
	public static readonly string[] OrderKeys = { "X", "C", "B", "Z" };

	/// <summary>The structures on the builder card, in the order their keys are.</summary>
	public static readonly byte[] Structures =
		{ StructureKinds.Pillbox, StructureKinds.SandbagWall, StructureKinds.SniperTower, StructureKinds.Outpost };

	/// <summary>The key for each of <see cref="Structures"/>, printed on its button: the input map's <c>rts_place_*</c>.</summary>
	public static readonly string[] StructureKeys = { "5", "6", "7", "O" };

	/// <summary>
	/// The key that arms a strike for the next right-click (docs/OUTPOST.md §3.3): the input
	/// map's <c>rts_order_strike</c>. On the card only while scout drones are selected, and
	/// given only to them.
	/// </summary>
	public const string StrikeKey = "J";

	/// <summary>
	/// The squad commands on the card's order row, after the orders (docs/SQUADS.md §6.2–§6.3, §7):
	/// Take and Assault, which gather at a staging point and go in together.
	/// </summary>
	public static readonly SquadCommandKind[] SquadCommands = { SquadCommandKind.Take, SquadCommandKind.Assault };

	/// <summary>The key for each of <see cref="SquadCommands"/>: the input map's <c>rts_squad_take</c> and <c>rts_squad_assault</c>.</summary>
	public static readonly string[] SquadCommandKeys = { "Y", "N" };

	/// <summary>What the card says of a Take or an Assault under <c>--bot-ai legacy</c>, which strikes at once (§6.7).</summary>
	public const string NoGathering = "no gathering under legacy";

	/// <summary>
	/// Every key the strategist has, for the list <c>K</c> shows and hides. Folded away
	/// by default: what the selection can do is on the card, with its keys.
	/// </summary>
	public const string KeyList =
		"camera: WASD or the screen edge pan · Space/Ctrl raise/lower · hold RMB and drag to look, Q/E turn · wheel zoom\n"
		+ "select: LMB click or drag · F select all · click the barracks, a finished tower or a pillbox for its queue\n"
		+ "orders: RMB order · X attack-move · C patrol · B defend · Z stop · H tactics auto/direct · U unload\n"
		+ "    RMB an enemy to attack it · RMB a technical (4 seats) or dropship (8) with units selected to board\n"
		+ "squads: Ctrl+1-8 make a squad of the selection · Ctrl+Shift+1-8 add to it · Shift+1-8 select it,\n"
		+ "    twice to look at it · the bar over the card: click select, Shift+click add, double-click look\n"
		+ "    an order to a squad selected whole is its standing order, which the units a rule sends it get;\n"
		+ "    an order to some of its units takes them off it until the squad's next order\n"
		+ "    Y take a control point · N assault a point or an enemy, then RMB: the squads gather out of sight and\n"
		+ "    go in together · Shift+RMB first places where they gather · units not in whole squads go into the lowest free one\n"
		+ "barracks: 1 infantry · 2 technical · 3 tank · 4 builder · 8 supply truck · T dropship · Backspace cancel\n"
		+ "    RMB the ground with nothing selected moves the rally point\n"
		+ "    under each unit: auto queues one every so often while the points last; - + the interval\n"
		+ "    (5 s, Shift 1 s), sq the squad its units join (Shift back); none: the side's pool\n"
		+ "towers and pillboxes: 9 sniper at a sniper tower · 0 heavy gunner at a pillbox\n"
		+ "outposts: - scout drone · = operative\n"
		+ "    scout drones: J then RMB strikes there or the enemy clicked — the drone goes off, once\n"
		+ "builders: 5 pillbox · 6 sandbags · 7 sniper tower · O outpost, then RMB places it (turn the view to turn it)\n"
		+ "    RMB a site or a damaged structure to finish or mend it\n"
		+ "units out of a fight for 3 s heal inside the barracks ring and a supply truck's ring\n"
		+ "    and are filled back up with rounds there at once; out of them, ammo runs out\n"
		+ "map (bottom right): LMB click or drag looks straight down there · MMB or wheel over it zoom in/out\n"
		+ "K hide this list · F1 ground force · F2 strategist";

	/// <summary>
	/// Which card the selection gets. A clicked structure or barracks first — a click
	/// selects one or the other or units, never two — then units: the builder card only
	/// when every one of them is a builder, the vehicle card when any carries units, and
	/// the plain unit card otherwise.
	/// </summary>
	public static StrategistCardMode Choose(bool structureSelected, bool barracksSelected, int selected, int builders,
		int vehicles)
	{
		if (structureSelected)
		{
			return StrategistCardMode.Structure;
		}

		if (barracksSelected)
		{
			return StrategistCardMode.Barracks;
		}

		if (selected <= 0)
		{
			return StrategistCardMode.None;
		}

		if (builders >= selected)
		{
			return StrategistCardMode.Builders;
		}

		return vehicles > 0 ? StrategistCardMode.Vehicles : StrategistCardMode.Units;
	}

	/// <summary>Whether the card has the order row: any card that is up for units rather than a building.</summary>
	public static bool HasOrders(StrategistCardMode mode) =>
		mode is StrategistCardMode.Builders or StrategistCardMode.Vehicles or StrategistCardMode.Units;

	/// <summary>
	/// What an order button arms when pressed: the order, or — pressed again while it is
	/// armed — nothing, so the button is its own way back. The keys are unchanged: <c>X</c>
	/// pressed twice is still attack-move.
	/// </summary>
	public static OrderKind ArmFromCard(OrderKind pending, OrderKind pressed) =>
		pending == pressed ? OrderKind.Move : pressed;

	/// <summary>An order as the card says it.</summary>
	public static string NameOf(OrderKind kind) => kind switch
	{
		OrderKind.Attack => "attack-move",
		OrderKind.Patrol => "patrol",
		OrderKind.Defend => "defend",
		OrderKind.Stop => "stop",
		OrderKind.Strike => "strike",
		_ => "move",
	};

	/// <summary>What the order button says it does, for its tooltip.</summary>
	public static string DescribeOrder(OrderKind kind) => kind switch
	{
		OrderKind.Attack => "attack-move: the next right-click sends them there, fighting anything met on the way",
		OrderKind.Patrol => "patrol: the next right-click has them walk between here and there until told otherwise",
		OrderKind.Defend => "defend: the next right-click has them hold that point and engage anything that comes near",
		OrderKind.Stop => "stop: they drop their order and hold where they are",
		OrderKind.Strike => "strike: the next right-click sends the selected scout drones to dive on that point, or on"
			+ " the enemy clicked, and go off there — once; nothing else ever sets one off",
		_ => "move",
	};

	/// <summary>
	/// The selection's ammunition, for the card's status line (<see cref="Ammunition"/>):
	/// <c>ammo 24/30</c> for one unit that can run out, and for several the share they
	/// have left between them — each unit's share, averaged, so a rifleman's two hundred
	/// rounds do not drown a tank's thirty — and how many have none. Empty when nothing
	/// selected can run out: a dropship has no gun.
	/// </summary>
	/// <param name="limited">Selected units that can run out.</param>
	/// <param name="rounds">The rounds they have left, between them.</param>
	/// <param name="fullRounds">The rounds they carry full, between them.</param>
	/// <param name="fractionSum">Each one's share left (<see cref="Ammunition.Fraction"/>), added up.</param>
	/// <param name="empty">How many of them have none left.</param>
	public static string AmmoReadout(int limited, int rounds, int fullRounds, float fractionSum, int empty)
	{
		if (limited <= 0)
		{
			return string.Empty;
		}

		if (limited == 1)
		{
			return empty > 0 ? $"ammo 0/{fullRounds} · out" : $"ammo {rounds}/{fullRounds}";
		}

		int percent = (int)MathF.Round(Math.Clamp(fractionSum / limited, 0f, 1f) * 100f);
		return empty > 0 ? $"ammo {percent}% · {empty} out" : $"ammo {percent}%";
	}

	/// <summary>
	/// The card's footer: what the next right-click does. <paramref name="placing"/> is the
	/// armed structure's name, or null when none is armed.
	/// </summary>
	public static string RightClick(StrategistCardMode mode, OrderKind pending, string placing)
	{
		if (!string.IsNullOrEmpty(placing) && mode is StrategistCardMode.Builders or StrategistCardMode.Units
			or StrategistCardMode.Vehicles)
		{
			return $"right-click: place the {placing} · turn the view to turn it";
		}

		return mode switch
		{
			StrategistCardMode.Barracks or StrategistCardMode.Structure => "right-click the ground: rally point",
			StrategistCardMode.Builders when pending == OrderKind.Move => "right-click: move · on a site: build or mend it",
			StrategistCardMode.Vehicles when pending == OrderKind.Move => "right-click: drive there",
			StrategistCardMode.None => string.Empty,
			_ when pending == OrderKind.Strike => "right-click: strike there · on an enemy: strike them",
			_ => $"right-click: {NameOf(pending)}",
		};
	}

	/// <summary>
	/// What a Take or an Assault button arms when pressed (§7): the command, or — pressed again
	/// while it is armed — nothing, as an order button does.
	/// </summary>
	public static SquadCommandKind ArmCommandFromCard(SquadCommandKind armed, SquadCommandKind pressed) =>
		armed == pressed ? SquadCommandKind.None : pressed;

	/// <summary>A Take or an Assault as the card says it.</summary>
	public static string NameOf(SquadCommandKind kind) => kind switch
	{
		SquadCommandKind.Take => "take",
		SquadCommandKind.Assault => "assault",
		_ => string.Empty,
	};

	/// <summary>What the Take or Assault button says it does, for its tooltip; under legacy, that it does not gather.</summary>
	public static string DescribeSquadCommand(SquadCommandKind kind, bool gathers)
	{
		string text = kind switch
		{
			SquadCommandKind.Take => "take: the next right-click on a control point sends the selected squads to gather out of"
				+ " its sight, go in together and hold it",
			SquadCommandKind.Assault => "assault: the next right-click on a point or an enemy sends the selected squads to"
				+ " gather out of sight and go in together; once the enemy is gone or the point is quiet, they defend there",
			_ => string.Empty,
		};
		return text.Length == 0 || gathers
			? text + (text.Length > 0 ? " · Shift+right-click first places where they gather" : string.Empty)
			: $"{text} · {NoGathering}: they go straight in";
	}

	/// <summary>
	/// The card's footer while a Take or an Assault is armed: what the next right-click does, and
	/// the staging point — to place with Shift, placed, or, under legacy, none.
	/// </summary>
	public static string RightClick(SquadCommandKind armed, bool stagingChosen, bool gathers)
	{
		string what = armed == SquadCommandKind.Take
			? "right-click a control point: take it"
			: "right-click: assault there · on an enemy: assault them";
		string staging = !gathers
			? NoGathering
			: stagingChosen
				? "staging point placed"
				: "Shift+right-click: place the staging point";
		return $"{what} · {staging}";
	}

	/// <summary>
	/// Whether squad <paramref name="view"/>'s staging point is marked, in the world and on the
	/// minimap (docs/SQUADS.md §7): while its Take or Assault is gathering there.
	/// </summary>
	public static bool ShowsStaging(in SquadView view) =>
		view.Kind is SquadCommandKind.Take or SquadCommandKind.Assault && view.HasStaging
		&& view.Phase == RosterPhase.Gathering;

	/// <summary>
	/// Whether squad <paramref name="view"/>'s target is marked: from the command until an Assault
	/// is done — then it is a Defend there, as any other (§6.3).
	/// </summary>
	public static bool ShowsTarget(in SquadView view) =>
		view.Kind is SquadCommandKind.Take or SquadCommandKind.Assault
		&& view.Phase is RosterPhase.Gathering or RosterPhase.Striking or RosterPhase.Holding;

	/// <summary>
	/// The squads a Take or an Assault is given to (docs/SQUADS.md §7): the whole squads
	/// selected; else the lowest squad that is free — no members, no owner, no command, as
	/// <paramref name="taken"/> says, a bit per squad — into which the selection goes first
	/// (<paramref name="formInto"/>). 0 with nothing selected, or no squad free, when nothing is sent.
	/// </summary>
	public static byte PlannedSquads(byte selectedSquads, int selected, byte taken, out int formInto)
	{
		formInto = -1;
		if (selected <= 0)
		{
			return 0;
		}

		if (selectedSquads != 0)
		{
			return selectedSquads;
		}

		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (!SquadRoster.Names(taken, s))
			{
				formInto = s;
				return SquadRoster.MaskOf(s);
			}
		}

		return 0;
	}

	/// <summary>The seconds −/+ on a rule's row step the interval by: 5, or 1 with Shift (docs/SQUADS.md §4.4).</summary>
	public static int RuleStepSeconds(bool fine) => fine ? 1 : 5;

	/// <summary>The squad a rule's squad button goes to next: none, 1–8, none again; back with Shift.</summary>
	public static byte NextRuleSquad(byte squad, bool back)
	{
		int squads = ProductionRules.MaxSquad + 1;
		int current = Math.Min((int)squad, ProductionRules.MaxSquad);
		return (byte)((current + (back ? squads - 1 : 1)) % squads);
	}

	/// <summary>
	/// A production rule's status as the card's rule row says it (docs/SQUADS.md §4.4):
	/// <c>auto every 20 s → squad 2 · next 0:07</c>, <c>auto every 20 s · waiting: points (400,
	/// have 230)</c>, <c>auto every 20 s · waiting: queue full</c>, <c>auto paused</c>. The HUD
	/// breaks it into lines at the arrow and the dots, to fit under the unit's button.
	/// </summary>
	/// <param name="secondsToNext">Whole seconds until the rule is next due; 0 or less when it is due.</param>
	/// <param name="cost">The unit's cost.</param>
	/// <param name="reserve">The side's reserve, which the rule may not spend into.</param>
	/// <param name="balance">The side's points.</param>
	public static string RuleStatus(int intervalSeconds, byte squad, ProductionStatus status, bool paused,
		int secondsToNext, int cost, int reserve, int balance)
	{
		if (paused || status == ProductionStatus.Paused)
		{
			return "auto paused";
		}

		// A rule naming no squad feeds the side's pool: its units have no issuer, and a
		// computer strategist sharing the side orders them (docs/SQUADS.md §5.3).
		string head = $"auto every {intervalSeconds} s → " + (squad > 0 ? $"squad {squad}" : "pool");
		string tail = status switch
		{
			ProductionStatus.WaitingEntry => "waiting: last unit",
			ProductionStatus.WaitingQueue => "waiting: queue full",
			ProductionStatus.WaitingField => "waiting: field full",
			ProductionStatus.WaitingPoints => reserve > 0
				? $"waiting: points ({cost} + {reserve} kept, have {balance})"
				: $"waiting: points ({cost}, have {balance})",
			ProductionStatus.HeldBack => "waiting: another rule",
			ProductionStatus.Refused => "refused",
			_ => $"next {Math.Max(secondsToNext, 0) / 60}:{Math.Max(secondsToNext, 0) % 60:00}",
		};
		return $"{head} · {tail}";
	}

	/// <summary>How soon a second Shift+n, or a second click on a squad's button, centres the camera on it (SQ-D8).</summary>
	public const double DoublePressSeconds = 0.4;

	/// <summary>Whether selecting <paramref name="squad"/> at <paramref name="seconds"/> is the second of a double press.</summary>
	public static bool IsDoublePress(int squad, int lastSquad, double seconds, double lastSeconds) =>
		squad >= 0 && squad == lastSquad && seconds - lastSeconds >= 0 && seconds - lastSeconds <= DoublePressSeconds;

	/// <summary>A squad's standing command and its phase as the squad bar says them: <c>take · gathering</c>.</summary>
	public static string SquadCommand(SquadCommandKind kind, RosterPhase phase)
	{
		string command = kind switch
		{
			SquadCommandKind.Move => "move",
			SquadCommandKind.Attack => "attack",
			SquadCommandKind.Patrol => "patrol",
			SquadCommandKind.Defend => "defend",
			SquadCommandKind.Take => "take",
			SquadCommandKind.Assault => "assault",
			_ => string.Empty,
		};
		string stage = phase switch
		{
			RosterPhase.Gathering => "gathering",
			RosterPhase.Striking => "striking",
			RosterPhase.Holding => "holding",
			RosterPhase.Done => "done",
			_ => string.Empty,
		};
		return command.Length == 0 || stage.Length == 0 ? command : $"{command} · {stage}";
	}

	/// <summary>
	/// The squads a selection is exactly, a bit per squad 0–7, after Shift+n or a click on the
	/// bar selects squad <paramref name="squad"/> (docs/SQUADS.md §7). Selected alone, it is that
	/// squad. Added (Shift+click) to a selection that was whole squads, or to nothing, it is one
	/// more of them; added to any other selection, the selection is not whole squads.
	/// </summary>
	public static byte SquadsAfterSelect(byte squads, int squad, bool add, bool hadSelection)
	{
		byte bit = SquadRoster.MaskOf(squad);
		if (!add)
		{
			return bit;
		}

		return squads != 0 || !hadSelection ? (byte)(squads | bit) : (byte)0;
	}

	/// <summary>
	/// The squads a selection is exactly after Ctrl+n or Ctrl+Shift+n: Ctrl+n makes squad n of
	/// it, so it is squad n, unless an aircraft in it stays out (§5.1). Ctrl+Shift+n adds it to
	/// whoever is in squad n already, so it is not whole squads.
	/// </summary>
	public static byte SquadsAfterForming(int squad, bool set, bool aircraftSelected) =>
		set && !aircraftSelected ? SquadRoster.MaskOf(squad) : (byte)0;

	/// <summary>
	/// Whether an order to the selection is a squad command (docs/SQUADS.md §6.1, §7): the
	/// selection is whole squads, it has units, and the order is one of the five plain ones.
	/// Any other order is a direct order, which detaches the squad members it reaches (SQ-D5);
	/// a strike is the drone's, and goes to the selection as before.
	/// </summary>
	public static bool IsSquadOrder(byte squads, int selected, OrderKind kind) =>
		squads != 0 && selected > 0 && SquadCommandRequest.IsPlain((byte)kind);

	/// <summary>
	/// The card's title for a selection of whole squads: <c>Squad 2 · 6</c>, <c>Squads 2 + 3 · 11</c>.
	/// Empty for a selection that is not whole squads.
	/// </summary>
	public static string SquadsTitle(byte squads, int selected)
	{
		if (squads == 0)
		{
			return string.Empty;
		}

		var text = new System.Text.StringBuilder(24);
		int named = 0;
		for (int s = 0; s < SquadRoster.SquadCount; s++)
		{
			if (SquadRoster.Names(squads, s))
			{
				text.Append(named++ == 0 ? string.Empty : " + ").Append(s + 1);
			}
		}

		return $"{(named == 1 ? "Squad" : "Squads")} {text} · {selected}";
	}

	/// <summary>
	/// A squad's button on the bar (docs/SQUADS.md §7): its number on screen (1–8), its members
	/// on the field, and its command and phase: <c>3 · 6 · take · gathering</c>.
	/// </summary>
	public static string SquadLabel(int squad, int onField, SquadCommandKind kind, RosterPhase phase)
	{
		string command = SquadCommand(kind, phase);
		return $"{squad + 1} · {onField}" + (command.Length > 0 ? $" · {command}" : string.Empty);
	}
}
