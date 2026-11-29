using Gdpyr.Sim;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The pump's models (#133, docs/LOADOUT_V2.md §11 LR8): every build the rules accept put together from
/// tools/blender/pump.py's parts, and the compact barrel with the full tube not at all; both receivers'
/// rigs; the bead on the line of sight; the cycle and the shell-by-shell reload in play, from
/// <c>ViewmodelAnimation</c>. The checks are <see cref="WeaponModelChecks"/>'; run by
/// <c>scripts/pump-model-checks.sh</c>.
/// </summary>
public partial class PumpModelChecks : WeaponModelChecks
{
	protected override Platform Platform => Platform.Pump;

	protected override string EnvironmentName => "PUMP_MODEL_CHECK";
}
