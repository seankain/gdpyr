namespace Gdpyr.Sim;

/// <summary>
/// Whether the strategist's units pace their fire, spacing and ammunition by
/// docs/ENGAGEMENT.md §4: bursts and reaction time, hit tokens and the miss ring,
/// grenade rationing, spacing, fire teams, the cover rhythm and the smaller load.
/// One switch for the server, not per unit: off is the behaviour the plan was written
/// against (<c>715beb5</c>), so a scenario can run with it and without it, as
/// <c>--unit-autonomy</c> was for docs/TACTICS.md T0–T8. Every phase's traits keep a
/// value that reproduces off, so a part can be turned off again as a data change.
/// Only under <c>--bot-ai htn</c>: legacy never reads it (§3 rule 1).
/// </summary>
public enum UnitPacing : byte
{
	/// <summary>Units fire, throw and move as before docs/ENGAGEMENT.md.</summary>
	Off = 0,

	/// <summary>The engagement pacing of docs/ENGAGEMENT.md §4.</summary>
	On = 1,
}

/// <summary>The spellings <c>--unit-pacing</c>, a game mode's <c>UnitPacing</c> and a scenario take.</summary>
public static class UnitPacingNames
{
	public const string Off = "off";
	public const string On = "on";

	/// <summary>
	/// What the server runs when neither <c>--unit-pacing</c> nor the game mode says: off.
	/// docs/ENGAGEMENT.md E8 measured on against it and kept off: under on, three scenarios
	/// fail claims they pass off (§5, E8, "The gate").
	/// </summary>
	public const UnitPacing Default = UnitPacing.Off;

	/// <summary><c>--unit-pacing</c>, else the game mode's, else <see cref="Default"/>.</summary>
	public static UnitPacing Resolve(UnitPacing? option, UnitPacing? gameMode) => option ?? gameMode ?? Default;

	public static bool TryParse(string text, out UnitPacing pacing)
	{
		switch (text?.Trim().ToLowerInvariant())
		{
			case On:
				pacing = UnitPacing.On;
				return true;
			case Off:
				pacing = UnitPacing.Off;
				return true;
			default:
				pacing = UnitPacing.Off;
				return false;
		}
	}

	public static string Name(UnitPacing pacing) => pacing == UnitPacing.On ? On : Off;
}
