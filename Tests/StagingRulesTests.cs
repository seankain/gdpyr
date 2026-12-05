using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Where a squad gathers before an attack (<see cref="StagingRules"/>, docs/SQUADS.md §6.4):
/// the commander's rule as a function of its traits, so a person's squads stage where the
/// commander's do.
/// </summary>
public class StagingRulesTests
{
	private static readonly CommanderTraits Traits = CommanderTraits.Default;

	private static readonly Vector3 Target = new(100f, 0f, 50f);

	[Fact]
	public void AFarSquad_StagesSixtyMetresShort_OnItsOwnSide_AtItsHeight()
	{
		var centroid = new Vector3(100f, 3f, -150f);

		Vector3 point = StagingRules.Point(Traits, Target, centroid);

		Assert.Equal(60f, Traits.StagingMeters);
		Assert.Equal(100f, point.X, 3);
		Assert.Equal(-10f, point.Z, 3);
		Assert.Equal(3f, point.Y);
	}

	[Fact]
	public void ASquadAlreadyWithinStagingAndAssemblyDistance_StagesWhereItStands()
	{
		// 60 m + 12 m: a squad this near would walk away from the target to stage.
		var near = Target + new Vector3(0f, 0f, -(Traits.StagingMeters + Traits.AssembleMeters));
		var beyond = Target + new Vector3(0f, 0f, -(Traits.StagingMeters + Traits.AssembleMeters + 0.5f));

		Assert.Equal(near, StagingRules.Point(Traits, Target, near));
		Assert.NotEqual(beyond, StagingRules.Point(Traits, Target, beyond));
	}

	[Fact]
	public void HeightIsNotDistance()
	{
		// A squad 70 m above the target and level with it is on it, not 70 m off.
		var above = Target + new Vector3(0f, 70f, 0f);
		Assert.Equal(above, StagingRules.Point(Traits, Target, above));
	}

	[Fact]
	public void TheCommandersStaging_IsTheRule()
	{
		var planning = new CommanderPlanning(Traits);
		var commander = new Commander(planning, new ThreatWeights(50f, 400f, 400f, 100f, 1f));
		Vector3[] centroids =
		{
			new(0f, 0f, 0f), new(100f, 2f, -20f), new(-300f, 1f, 400f), Target, new(170f, 0f, 50f),
		};

		foreach (Vector3 centroid in centroids)
		{
			Assert.Equal(StagingRules.Point(Traits, Target, centroid), commander.Staging(Target, centroid));
		}
	}
}
