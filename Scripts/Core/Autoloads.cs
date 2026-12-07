using System.Collections.Generic;

namespace Gdpyr.Core;

/// <summary>
/// The autoloads in project.godot, by how long each one lives (docs/LAN.md §4.3).
///
/// The simulation is run by autoloads, which outlast every scene change, so changing scene
/// does not leave a round: the roster, the clock, the prediction ledger, the round, the
/// economy and the units are fields of these nodes and of the nodes under them. Leaving a
/// round for the main menu (<see cref="RoundExit"/>) replaces every node named in
/// <see cref="Round"/> with a new one built from the same script, so the next round starts
/// from what a new process starts from. The ones in <see cref="Process"/> hold nothing of a
/// round and are kept.
///
/// Engine-free, so that a test can hold project.godot to it (Tests/MenuReturnTests.cs): an
/// autoload added there has to be put in one list or the other.
/// </summary>
public static class Autoloads
{
	/// <summary>The command line and the console: kept for the life of the process.</summary>
	public static readonly IReadOnlyList<string> Process = new[] { "Bootstrap", "GameConsole" };

	/// <summary>
	/// The round's, replaced when a round is left for the menu: in project.godot's order,
	/// which is the order they are built in and the order each one's <c>_Ready</c> expects
	/// (CombatManager, UnitManager, EmplacementManager and PlayerManager subscribe to
	/// NetworkManager's events in theirs).
	/// </summary>
	public static readonly IReadOnlyList<string> Round = new[]
	{
		"NetworkManager",
		"CombatManager",
		"UnitManager",
		"EmplacementManager",
		"CrewVehicleManager",
		"PlayerManager",
	};
}
