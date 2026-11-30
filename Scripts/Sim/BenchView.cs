using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>
/// How the loadout bench draws a build from its models (docs/LOADOUT_V2.md §7.3, #129, D57 (b)): the
/// weapon's right side, square on, the muzzle (−Z) to the right and +Y up, as the 2D drawing it
/// replaces lays it out. A platform is framed once, by the box every build of it fills, so a longer
/// barrel or a drum draws longer or deeper rather than the camera zooming to fit it. Engine-free, so
/// the framing and where a part's leader line lands are answered by <c>dotnet test</c>; the
/// <c>SubViewport</c> that renders it is <c>Scripts/Ui/Loadout/BuildRender.cs</c>.
/// </summary>
public readonly struct BenchView
{
	/// <summary>The space left round the platform's box, as a share of it on each side.</summary>
	public const float Margin = 0.06f;

	/// <summary>The point of the weapon's space at the picture's centre.</summary>
	public readonly Vector3 Centre;

	/// <summary>Metres across the picture (along −Z), and up it (along +Y).</summary>
	public readonly float Width;

	public readonly float Height;

	/// <summary>The picture's size in pixels.</summary>
	public readonly Vector2 Pixels;

	private BenchView(Vector3 centre, float width, float height, Vector2 pixels)
	{
		Centre = centre;
		Width = width;
		Height = height;
		Pixels = pixels;
	}

	/// <summary>
	/// The view that fits <paramref name="bounds"/>, the box in the weapon's space every build of a
	/// platform fills, into a picture of <paramref name="pixels"/> with <see cref="Margin"/> round it:
	/// as wide as the box is long or, for a picture too flat for its height, as wide as its height needs.
	/// </summary>
	public static BenchView Frame(Aabb bounds, Vector2 pixels)
	{
		pixels = new Vector2(MathF.Max(pixels.X, 1f), MathF.Max(pixels.Y, 1f));
		float aspect = pixels.X / pixels.Y;
		float grow = 1f + (2f * Margin);
		float width = MathF.Max(MathF.Max(bounds.Size.Z * grow, bounds.Size.Y * grow * aspect), 1e-3f);
		return new BenchView(bounds.GetCenter(), width, width / aspect, pixels);
	}

	/// <summary>A point of the weapon's space on the picture, in pixels from its top left.</summary>
	public Vector2 Project(Vector3 point) => new(
		((Centre.Z - point.Z) / Width * Pixels.X) + (Pixels.X * 0.5f),
		((Centre.Y - point.Y) / Height * Pixels.Y) + (Pixels.Y * 0.5f));

	/// <summary>
	/// The part of the bench a model part is chosen by (§7.3, §7.4), by the names
	/// <see cref="WeaponModel.TryParts"/> gives them; null for none. The iron sight's post is the
	/// optic's, as the aperture is; a pump's forend moves with its receiver's action.
	/// </summary>
	public static BuildPart? PartOf(string node)
	{
		if (string.IsNullOrEmpty(node))
		{
			return null;
		}

		if (node.StartsWith("receiver_", StringComparison.Ordinal) || node.StartsWith("forend_", StringComparison.Ordinal))
		{
			return BuildPart.Receiver;
		}

		if (node.StartsWith("barrel_", StringComparison.Ordinal))
		{
			return BuildPart.Barrel;
		}

		if (node.StartsWith("stock_", StringComparison.Ordinal))
		{
			return BuildPart.Stock;
		}

		if (node.StartsWith("optic_", StringComparison.Ordinal) || node == "front_sight")
		{
			return BuildPart.Optic;
		}

		if (node.StartsWith("magazine_", StringComparison.Ordinal))
		{
			return BuildPart.Magazine;
		}

		return node.StartsWith("tube_", StringComparison.Ordinal) ? BuildPart.Tube : null;
	}
}
