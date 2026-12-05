using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// How the bench frames a build's models and where a part's leader line lands (Scripts/Sim/BenchView.cs,
/// docs/LOADOUT_V2.md §7.3, #129, D57 (b)): the muzzle to the right, +Y up, the platform's box inside the
/// picture with its margin, and every model part a build is drawn from chosen by one of the bench's parts.
/// That the render draws them is the engine check's (LoadoutScreenChecks, <c>menu</c>).
/// </summary>
public class BenchViewTests
{
	private static readonly Aabb RifleBox = new(new Vector3(-0.04f, -0.2f, -1.1f), new Vector3(0.08f, 0.4f, 1.6f));

	[Fact]
	public void TheMuzzleIsDrawnRight_AndUpIsUp()
	{
		BenchView view = BenchView.Frame(RifleBox, new Vector2(1000f, 360f));

		Vector2 muzzle = view.Project(new Vector3(0f, 0f, -1.1f));
		Vector2 butt = view.Project(new Vector3(0f, 0f, 0.5f));
		Vector2 top = view.Project(new Vector3(0f, 0.2f, 0f));
		Vector2 bottom = view.Project(new Vector3(0f, -0.2f, 0f));

		Assert.True(muzzle.X > butt.X);
		Assert.True(top.Y < bottom.Y);
	}

	[Fact]
	public void ThePlatformsBox_FitsInsideThePicture_WithItsMarginOnTheLongSide()
	{
		var pixels = new Vector2(1000f, 360f);
		BenchView view = BenchView.Frame(RifleBox, pixels);

		Vector2 muzzle = view.Project(RifleBox.Position);
		Vector2 butt = view.Project(RifleBox.End);
		float margin = pixels.X * BenchView.Margin / (1f + (2f * BenchView.Margin));

		Assert.Equal(pixels.X - margin, muzzle.X, 2);
		Assert.Equal(margin, butt.X, 2);
		Assert.InRange(butt.Y, 0f, pixels.Y);
		Assert.InRange(muzzle.Y, 0f, pixels.Y);
		Assert.Equal(view.Width / view.Height, pixels.X / pixels.Y, 4);
	}

	[Fact]
	public void APictureTooFlatForTheBox_IsFramedByItsHeight()
	{
		var pixels = new Vector2(1000f, 100f);
		BenchView view = BenchView.Frame(RifleBox, pixels);

		Vector2 top = view.Project(RifleBox.End);
		Vector2 bottom = view.Project(RifleBox.Position);

		Assert.True(top.Y > 0f && bottom.Y < pixels.Y);
		Assert.Equal(RifleBox.Size.Y * (1f + (2f * BenchView.Margin)), view.Height, 4);
	}

	[Fact]
	public void TheCentre_IsThePicturesCentre()
	{
		var pixels = new Vector2(640f, 230f);
		BenchView view = BenchView.Frame(RifleBox, pixels);

		Vector2 centre = view.Project(RifleBox.GetCenter());

		Assert.Equal(320f, centre.X, 3);
		Assert.Equal(115f, centre.Y, 3);
	}

	[Fact]
	public void ADegeneratePicture_StillProjects()
	{
		BenchView view = BenchView.Frame(new Aabb(Vector3.Zero, Vector3.Zero), Vector2.Zero);

		Vector2 at = view.Project(Vector3.Zero);

		Assert.False(float.IsNaN(at.X) || float.IsNaN(at.Y));
	}

	[Theory]
	[InlineData("receiver_556", BuildPart.Receiver)]
	[InlineData("forend_hesh", BuildPart.Receiver)]
	[InlineData("barrel_308_marksman", BuildPart.Barrel)]
	[InlineData("stock_pistol_grip", BuildPart.Stock)]
	[InlineData("optic_sniper", BuildPart.Optic)]
	[InlineData("front_sight", BuildPart.Optic)]
	[InlineData("magazine_50_drum", BuildPart.Magazine)]
	[InlineData("tube_12ga_full", BuildPart.Tube)]
	public void EachModelPart_IsChosenByItsBenchPart(string node, BuildPart part) =>
		Assert.Equal(part, BenchView.PartOf(node));

	[Theory]
	[InlineData("shell_12ga")]
	[InlineData("")]
	[InlineData(null)]
	[InlineData("muzzle")]
	public void WhatTheBenchDoesNotChoose_IsNoPart(string node) => Assert.Null(BenchView.PartOf(node));

	[Fact]
	public void EveryPartOfEveryBuild_IsChosenByAPartOnItsPlatformsBench()
	{
		PrimaryParts parts = PrimaryParts.Plan;
		var list = new List<ModelPart>();
		foreach (Platform platform in new[] { Platform.Rifle, Platform.Pump })
		{
			BuildPart[] bench = platform == Platform.Rifle
				? new[] { BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Optic, BuildPart.Magazine }
				: new[] { BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Tube };
			foreach (PrimaryBuild build in WeaponModel.Every(platform, parts))
			{
				Assert.True(WeaponModel.TryParts(build, parts, list));
				foreach (ModelPart part in list)
				{
					if (part.ViewmodelOnly)
					{
						continue;
					}

					BuildPart? of = BenchView.PartOf(part.Node);
					Assert.True(of.HasValue && System.Array.IndexOf(bench, of.Value) >= 0, $"{part.Node} on the {platform} bench");
				}
			}
		}
	}
}
