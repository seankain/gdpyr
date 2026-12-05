using Godot;

namespace Gdpyr.Sim.Htn;

/// <summary>
/// Where a squad gathers before it attacks (docs/HTN_BOTS.md §5.3; docs/SQUADS.md §6.4): the
/// commander's rule, as a function of its traits alone, so that a person's Take and Assault
/// stage where the commander's attacks do. Engine-free and allocation-free.
/// </summary>
public static class StagingRules
{
	/// <summary>
	/// <see cref="CommanderTraits.StagingMeters"/> short of <paramref name="target"/> on the
	/// side <paramref name="centroid"/> comes from, past what the target's eyes reach, at the
	/// centroid's height; the centroid itself when it is already within
	/// <see cref="CommanderTraits.StagingMeters"/> plus <see cref="CommanderTraits.AssembleMeters"/>
	/// of the target, on the ground.
	/// </summary>
	public static Vector3 Point(in CommanderTraits traits, Vector3 target, Vector3 centroid)
	{
		Vector3 away = centroid - target;
		away.Y = 0f;
		float distance = away.Length();
		if (distance <= traits.StagingMeters + traits.AssembleMeters)
		{
			return centroid;
		}

		Vector3 point = target + (away / distance * traits.StagingMeters);
		point.Y = centroid.Y;
		return point;
	}
}
