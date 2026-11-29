using Gdpyr.Sim;

namespace Gdpyr.EngineChecks;

/// <summary>
/// The rifle's models (#132, docs/LOADOUT_V2.md §11 LR8): every build the rules accept put together
/// from tools/blender/rifle.py's parts within the triangle budget, every receiver's rig, every optic's
/// sights on the line of sight, and the viewmodel in play. The checks are <see cref="WeaponModelChecks"/>';
/// run by <c>scripts/rifle-model-checks.sh</c>.
/// </summary>
public partial class RifleModelChecks : WeaponModelChecks
{
	protected override Platform Platform => Platform.Rifle;

	protected override string EnvironmentName => "RIFLE_MODEL_CHECK";
}
