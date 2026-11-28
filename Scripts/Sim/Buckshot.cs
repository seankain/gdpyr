using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// Buckshot's fixed pattern (docs/LOADOUT_V2.md §4.6, LR-D18): a centre pellet, four at
/// half the pattern's half-angle (0°, 90°, 180°, 270°) and four at its edge (45°, 135°,
/// 225°, 315°). One shot is one spawn record; every peer expands it into the same nine
/// directions, so a pellet needs no seed of its own and the reach is learnable.
///
/// The pattern's centre is the shot's direction after the kick and the cone
/// (<see cref="WeaponSim.FireDirection(in WeaponState, in WeaponStats, in RecoilStats, int, Vector3, float)"/>);
/// the pellets keep their offsets about it. Angles go round from the shot's right
/// towards its up, in the frame <see cref="Spread"/> perturbs a shot in: for a level shot,
/// 0° is the shooter's right and 90° straight up.
/// </summary>
public static class Buckshot
{
	public const int Pellets = 9;

	/// <summary>
	/// Each pellet's offset as a share of the pattern's half-angle, right then up: on a plane
	/// square to the shot at distance <c>d</c>, pellet <c>i</c> lands <c>d · tan(half-angle) ·
	/// offset[i]</c> from the centre.
	/// </summary>
	public static ReadOnlySpan<Vector2> Offsets => new[]
	{
		new Vector2(0f, 0f),
		new Vector2(0.5f, 0f),
		new Vector2(0f, 0.5f),
		new Vector2(-0.5f, 0f),
		new Vector2(0f, -0.5f),
		new Vector2(Diagonal, Diagonal),
		new Vector2(-Diagonal, Diagonal),
		new Vector2(-Diagonal, -Diagonal),
		new Vector2(Diagonal, -Diagonal),
	};

	/// <summary>cos 45° = sin 45°, written once so every peer uses the same float.</summary>
	private const float Diagonal = 0.70710678f;

	/// <summary>
	/// The nine pellets' directions for a shot leaving along <paramref name="centre"/> in a
	/// pattern of half-angle <paramref name="halfAngleRadians"/> (the pump barrel's,
	/// <see cref="PrimaryStats.PatternDegrees"/>). Unit vectors, written into
	/// <paramref name="pellets"/>, which holds at least <see cref="Pellets"/>; the centre
	/// pellet is the shot's own direction. A pure function: no seed, no state.
	/// </summary>
	public static void Expand(Vector3 centre, float halfAngleRadians, Span<Vector3> pellets)
	{
		if (pellets.Length < Pellets)
		{
			throw new ArgumentException($"room for {Pellets} pellets", nameof(pellets));
		}

		if (centre == Vector3.Zero)
		{
			pellets[..Pellets].Fill(Vector3.Zero);
			return;
		}

		Vector3 forward = centre.Normalized();
		Spread.Basis(forward, out Vector3 right, out Vector3 up);
		float spread = MathF.Tan(Math.Clamp(halfAngleRadians, 0f, 1.5f));
		ReadOnlySpan<Vector2> offsets = Offsets;
		pellets[0] = forward;
		for (int i = 1; i < Pellets; i++)
		{
			Vector2 offset = offsets[i] * spread;
			pellets[i] = (forward + (right * offset.X) + (up * offset.Y)).Normalized();
		}
	}

	/// <summary>The nine directions as a new array: <see cref="Expand(Vector3, float, Span{Vector3})"/>.</summary>
	public static Vector3[] Expand(Vector3 centre, float halfAngleRadians)
	{
		var pellets = new Vector3[Pellets];
		Expand(centre, halfAngleRadians, pellets);
		return pellets;
	}
}
