using System;

namespace Gdpyr.Sim;

/// <summary>
/// The square this process's round is played in (docs/LARGE_MAPS.md §8): exit slots,
/// landing spots and aircraft destinations are kept inside ±<see cref="HalfMeters"/>,
/// crew vehicles are held in it and a drone past it is lost. Every map plays in
/// ±<see cref="Cargo.FieldHalfExtentMeters"/> but a large data map, which sets its own
/// when it is built (<c>LevelRoot</c>) and puts the default back when it leaves the tree.
///
/// One value for the process rather than an argument of every step: the server and its
/// clients build the same map from the same file, so each holds the same value, and the
/// steps that read it (<see cref="CrewField"/>) keep the signatures replays and tests use.
/// </summary>
public static class PlayField
{
	/// <summary>The largest square a map may set [m]: a large map's (Gdpyr.Sim.Level.MapLimits.LargePlayHalfMeters).</summary>
	public const float MaxHalfMeters = 250f;

	/// <summary>Half the side of the square [m].</summary>
	public static float HalfMeters { get; private set; } = Cargo.FieldHalfExtentMeters;

	/// <summary>Plays in ±<paramref name="halfMeters"/>, from <see cref="Cargo.FieldHalfExtentMeters"/> to <see cref="MaxHalfMeters"/>.</summary>
	public static void Use(float halfMeters)
	{
		if (!(halfMeters >= Cargo.FieldHalfExtentMeters && halfMeters <= MaxHalfMeters))
		{
			throw new ArgumentOutOfRangeException(nameof(halfMeters), halfMeters,
				$"a play field is ±{Cargo.FieldHalfExtentMeters:0} to ±{MaxHalfMeters:0} m");
		}

		HalfMeters = halfMeters;
	}

	/// <summary>Back to ±<see cref="Cargo.FieldHalfExtentMeters"/>.</summary>
	public static void Reset() => HalfMeters = Cargo.FieldHalfExtentMeters;
}
