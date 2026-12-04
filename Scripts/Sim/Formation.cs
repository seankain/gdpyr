using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// A squad on the move, spread across its way (docs/ENGAGEMENT.md §4.5, E4): one axis per
/// squad, from its census centroid to the point it walks to, and each member on a lane of
/// its own parallel to it, <see cref="FormationMeters"/> from the next, in the members'
/// order across the axis (<see cref="Htn.SquadCensus.AcrossRank"/>). A member walks to the
/// point on its lane <see cref="LeadMeters"/> beyond whichever is further on of itself and
/// the centroid, so the squad spreads in its first steps, not at the end of its walk.
/// Pure and engine-free; the engine hands it the census and walks the unit to the result.
/// </summary>
public static class Formation
{
	/// <summary>How far apart neighbouring lanes are (§4.5).</summary>
	public const float FormationMeters = 5f;

	/// <summary>How far ahead along the axis a member's point on its lane is.</summary>
	public const float LeadMeters = 10f;

	/// <summary>A squad nearer the point than this has no axis to spread across.</summary>
	public const float MinAxisMeters = 1f;

	/// <summary>
	/// How far a squad-mate's claimed cover spot keeps a member's off
	/// (<see cref="CoverQuery.SquadSeparationMeters"/>, §4.5): a round's near miss reaches
	/// units within 1.5 m of it, so at 4 m a member reacts to rounds aimed at it, not at a
	/// neighbour.
	/// </summary>
	public const float CoverSeparationMeters = 4f;

	/// <summary>How many of one squad stand behind one box at most (<see cref="CoverQuery.SquadPerBox"/>).</summary>
	public const int CoverPerBox = 2;

	/// <summary>How far apart across the axis a squad's open bound points are (§4.5): its drill's <c>OpenRankMeters</c>, paced.</summary>
	public const float OpenRankMeters = 5f;

	/// <summary>The flat unit vector across the axis from <paramref name="from"/> to <paramref name="to"/>, to its right; zero for no axis.</summary>
	public static Vector3 Across(Vector3 from, Vector3 to)
	{
		Vector3 axis = Axis(from, to, out float length);
		return length < MinAxisMeters ? Vector3.Zero : new Vector3(-axis.Z, 0f, axis.X);
	}

	/// <summary>
	/// Rank <paramref name="rank"/> of <paramref name="count"/>'s offset from the axis
	/// (from <paramref name="from"/> to <paramref name="to"/>): across it,
	/// <paramref name="spacing"/> from the next rank, the ranks centred on the axis, rank 0
	/// furthest to the left. Zero for no axis or one member.
	/// </summary>
	public static Vector3 Offset(int rank, int count, Vector3 from, Vector3 to, float spacing)
	{
		if (count < 2)
		{
			return Vector3.Zero;
		}

		rank = Math.Clamp(rank, 0, count - 1);
		return Across(from, to) * ((rank - ((count - 1) * 0.5f)) * MathF.Max(spacing, 0f));
	}

	/// <summary>
	/// The point a member walks to on its lane: across the axis by its
	/// <see cref="Offset"/>, and along it <paramref name="lead"/> beyond whichever is
	/// further on of <paramref name="self"/> and <paramref name="centroid"/>, never past the
	/// line across <paramref name="shared"/>. False when the squad has no axis.
	/// </summary>
	public static bool TryLane(Vector3 self, Vector3 centroid, Vector3 shared, int rank, int count, float spacing,
		float lead, out Vector3 lane)
	{
		Vector3 axis = Axis(centroid, shared, out float length);
		if (length < MinAxisMeters)
		{
			lane = shared;
			return false;
		}

		float selfLeft = Along(self, shared, axis);
		float left = MathF.Max(MathF.Min(selfLeft, length) - MathF.Max(lead, 0f), 0f);
		lane = shared - (axis * left) + Offset(rank, count, centroid, shared, spacing);
		lane.Y = shared.Y;
		return true;
	}

	/// <summary>
	/// Where a member walks (§4.5): its lane, to the line across <paramref name="shared"/>;
	/// but a member with a place of its own at the end (<paramref name="own"/>, not the
	/// shared point: a post on the point it takes) goes to that place once it is within
	/// <paramref name="lead"/> of that line. False, with <paramref name="own"/>, when the
	/// squad has no axis.
	/// </summary>
	public static bool TryPlace(Vector3 self, Vector3 centroid, Vector3 shared, Vector3 own, int rank, int count,
		float spacing, float lead, out Vector3 at)
	{
		if (!TryLane(self, centroid, shared, rank, count, spacing, lead, out at))
		{
			at = own;
			return false;
		}

		if (FlatSquared(own, shared) > 1e-6f && Along(self, shared, Axis(centroid, shared, out _)) <= lead)
		{
			at = own;
			return false;
		}

		return true;
	}

	/// <summary>
	/// Whether a point on a lane may be walked to: not inside a cover box, with a body's
	/// <paramref name="bodyRadiusMeters"/> round it, and for a unit on a leash
	/// (<paramref name="leashed"/>) within <paramref name="leashMeters"/> of its anchor.
	/// A point that may not is dropped, and the member walks to the shared point as before.
	/// </summary>
	public static bool Allows(Vector3 at, CoverBoard cover, float bodyRadiusMeters, bool leashed, Vector3 anchor,
		float leashMeters)
	{
		if (cover != null && cover.IsInside(at, bodyRadiusMeters))
		{
			return false;
		}

		return !leashed || FlatSquared(at, anchor) <= leashMeters * leashMeters;
	}

	/// <summary>
	/// Where a member waits at its squad's staging point (§4.5, E5): post <paramref name="rank"/>
	/// of <paramref name="count"/> on a ring round <paramref name="staging"/>,
	/// <paramref name="spacing"/> apart round it and at least half that from the point, the
	/// first post towards <paramref name="facing"/>, as a defended ring's
	/// (<see cref="Htn.DefendPosts"/>); never wider than <paramref name="maxRadius"/>, so a
	/// squad on its posts still counts as assembled. One member waits on the point.
	/// </summary>
	public static Vector3 StagingPost(Vector3 staging, Vector3 facing, int rank, int count, float spacing,
		float maxRadius)
	{
		float radius = Htn.DefendPosts.Radius(count, spacing, spacing * 0.5f, maxRadius);
		return Htn.DefendPosts.Post(staging, rank, count, Htn.DefendPosts.Bearing(staging, facing), radius);
	}

	/// <summary>How far <paramref name="self"/> still is from the line across <paramref name="shared"/>, along the axis.</summary>
	private static float Along(Vector3 self, Vector3 shared, Vector3 axis)
	{
		Vector3 d = shared - self;
		d.Y = 0f;
		return d.Dot(axis);
	}

	private static Vector3 Axis(Vector3 from, Vector3 to, out float length)
	{
		Vector3 d = to - from;
		d.Y = 0f;
		length = d.Length();
		return length > 1e-6f ? d / length : Vector3.Zero;
	}

	private static float FlatSquared(Vector3 a, Vector3 b)
	{
		float x = a.X - b.X;
		float z = a.Z - b.Z;
		return (x * x) + (z * z);
	}
}
