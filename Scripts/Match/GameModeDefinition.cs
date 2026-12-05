using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Match;

/// <summary>
/// The round's tuning, as an editable resource.
///
/// Ported from <c>pyrrhic/Assets/Scripts/Game/GameMode.cs</c> — a
/// <c>ScriptableObject</c> with the same three numbers — with <c>BootLives</c>
/// renamed to what it actually is in this design: a shared pool of respawns for
/// the whole ground team, not lives per player.
///
/// <see cref="StrategistTickets"/> is carried but unused until the strategist
/// exists (M3/M5); it is here so the round's tuning lives in one resource rather
/// than accumulating a second one later.
/// </summary>
[GlobalClass]
public partial class GameModeDefinition : Resource
{
	/// <summary>Respawns the ground team shares. At zero the round ends.</summary>
	[Export]
	public int GroundForceTickets = 50;

	/// <summary>The strategist's starting points. Unused in M2.</summary>
	[Export]
	public int StrategistTickets = 1000;

	/// <summary>
	/// Points the strategist is paid every <see cref="StrategistBaselineIntervalSeconds"/>
	/// for the whole of a live round, whatever it holds (<see cref="BaselineIncome"/>).
	/// 10 every 5 s is 120 a minute: a four-rifleman wave about every hundred seconds
	/// with every node lost. A node pays 300 a minute on top. Zero turns it off.
	/// </summary>
	[Export]
	public int StrategistBaselineIncome = 10;

	[Export]
	public float StrategistBaselineIntervalSeconds = 5f;

	[Export]
	public int RoundDurationMinutes = 20;

	[Export]
	public float RespawnSeconds = 3f;

	/// <summary>
	/// Seconds between a round ending and the next one starting. A playtest that
	/// needs someone to press a key between rounds gets fewer rounds per session.
	/// </summary>
	[Export]
	public float IntermissionSeconds = 10f;

	[ExportCategory("Computer players")]

	/// <summary>
	/// Ground-force players to keep on the field, humans included: computer players
	/// make up the difference while anybody is connected
	/// (docs/IMPLEMENTATION_PLAN.md §M3.5). Six, because the round is 6v2 and the
	/// point of the feature is that one person can see what a 6v2 plays like.
	/// Zero turns ground bots off.
	/// </summary>
	[Export]
	public int BotGroundForce = 6;

	/// <summary>
	/// Strategists to keep filled the same way. One, not two: both strategists
	/// command the same pool of units out of the same barracks, so a second
	/// computer one would add orders rather than opposition.
	/// </summary>
	[Export]
	public int BotStrategists = 1;

	/// <summary>
	/// What the computer players decide with (docs/HTN_BOTS.md §4.2 rule 6);
	/// <c>--bot-ai</c> overrides it. HTN from H6. Legacy stays selectable for ever,
	/// and the training and evaluation scripts pin it: the legacy bots are what
	/// trained policies are measured against (§8, D5).
	/// </summary>
	[Export]
	public BotAi BotAi = BotAiNames.Default;

	/// <summary>
	/// What ground bots carry besides their roster slot's primary (docs/LOADOUT.md §8):
	/// the default kit's pouches and no vest, or a kit for the primary's role — the
	/// default since L7. Under <c>htn</c> only; <c>--bot-kits</c> overrides it.
	/// </summary>
	[Export]
	public BotKits BotKits = BotKitNames.Fallback;

	/// <summary>
	/// Whether the strategist side's new units start with micro-autonomy on
	/// (docs/TACTICS.md §5.9); <c>--unit-autonomy</c> overrides it, and a strategist
	/// changes it in game. On since the tactics were measured (T8); off is how a round
	/// played before them.
	/// </summary>
	[Export]
	public MicroAutonomy UnitAutonomy = MicroAutonomyNames.Default;

	/// <summary>
	/// Whether the strategist side's units pace their fire, spacing and ammunition
	/// (docs/ENGAGEMENT.md §4), under <c>--bot-ai htn</c>; <c>--unit-pacing</c> overrides
	/// it. Off: E8 measured on against it and kept off (docs/ENGAGEMENT.md §5, E8).
	/// </summary>
	[Export]
	public UnitPacing UnitPacing = UnitPacingNames.Default;

	/// <summary>The two baseline numbers above, in ticks.</summary>
	public BaselineIncome StrategistBaseline =>
		new(StrategistBaselineIncome, WeaponStats.SecondsToTicks(StrategistBaselineIntervalSeconds));
}
