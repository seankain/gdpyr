using System;
using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The primary drawn from its modelled parts (docs/LOADOUT_V2.md §7.3, #129, D57 (b)): the
/// <c>tools/blender/rifle.py</c> and <c>pump.py</c> parts put together as a body carries them
/// (<see cref="WeaponAssembly"/>), in a world of their own, under an orthographic camera on the
/// weapon's right side (<see cref="BenchView"/>), into a texture the bench and the Kit tab's weapon
/// card draw where the 2D drawing went. The focused part is tinted. A build whose models do not load
/// is not drawn here, and its control draws <see cref="BuildDrawing"/> in its place.
/// </summary>
public partial class BuildRender : SubViewport
{
	/// <summary>The box every build of a platform fills at rest, null for a platform with no models; read once.</summary>
	private static readonly Dictionary<Platform, Aabb?> Frames = new();

	private readonly Camera3D _camera;
	private readonly StandardMaterial3D _tint;
	private readonly Dictionary<BuildPart, Aabb> _bounds = new();
	private WeaponAssembly _assembly;
	private PrimaryBuild _shown;
	private bool _hasShown;
	private BuildPart? _tinted;
	private Vector3 _grip;
	private bool _hasGrip;

	public BuildRender()
	{
		Name = "BuildRender";
		OwnWorld3D = true;
		TransparentBg = true;
		Msaa3D = Msaa.Msaa4X;
		RenderTargetUpdateMode = UpdateMode.WhenParentVisible;
		Size = new Vector2I((int)BuildDrawing.GunView.X, (int)BuildDrawing.GunView.Y);

		// Looking along −X at the weapon's right side: the camera's right is −Z, the muzzle's way.
		_camera = new Camera3D
		{
			Name = "Camera",
			Projection = Camera3D.ProjectionType.Orthogonal,
			KeepAspect = Camera3D.KeepAspectEnum.Width,
			Near = 0.05f,
			Far = 20f,
			Rotation = new Vector3(0f, Mathf.Pi * 0.5f, 0f),
			Current = true,
		};
		AddChild(_camera);

		AddChild(new WorldEnvironment
		{
			Name = "Environment",
			Environment = new Godot.Environment
			{
				BackgroundMode = Godot.Environment.BGMode.ClearColor,
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = new Color(0.62f, 0.64f, 0.70f),
				AmbientLightEnergy = 0.85f,
			},
		});

		// A key light from above, in front and on the camera's side, and a weak fill from below behind.
		AddChild(new DirectionalLight3D
		{
			Name = "Key",
			LightEnergy = 1.1f,
			Basis = Basis.LookingAt(new Vector3(-1f, -0.9f, -0.35f).Normalized(), Vector3.Up),
		});
		AddChild(new DirectionalLight3D
		{
			Name = "Fill",
			LightEnergy = 0.35f,
			Basis = Basis.LookingAt(new Vector3(-0.5f, 0.4f, 0.8f).Normalized(), Vector3.Up),
		});

		Color accent = LoadoutStyle.Accent;
		_tint = new StandardMaterial3D
		{
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			AlbedoColor = new Color(accent.R, accent.G, accent.B, 0.45f),
		};
	}

	/// <summary>The weapon being drawn; null when none is.</summary>
	public WeaponAssembly Assembly => _assembly;

	/// <summary>How the weapon's space lands on the picture.</summary>
	public BenchView View { get; private set; }

	/// <summary>The part tinted as focused, if any.</summary>
	public BuildPart? Tinted => _tinted;

	/// <summary>
	/// Draws <paramref name="build"/> at <paramref name="pixels"/>, <paramref name="focused"/> tinted:
	/// puts it together when its model is not the one drawn. False when it cannot be drawn from its
	/// models — no primary, a dedicated server, or a part or the parts scene missing — and the caller
	/// draws it in 2D.
	/// </summary>
	public bool Show(in PrimaryBuild build, BuildPart? focused, Vector2I pixels)
	{
		if (!build.HasPrimary || Bootstrap.IsDedicatedServer)
		{
			return false;
		}

		pixels = new Vector2I(Math.Max(pixels.X, 16), Math.Max(pixels.Y, 16));
		if (Size != pixels)
		{
			Size = pixels;
		}

		PrimaryBuild key = WeaponModel.ModelKey(build);
		if (!_hasShown || key != _shown)
		{
			Put(build, key);
		}

		if (_assembly == null || FrameOf(build.Platform) is not { } frame)
		{
			return false;
		}

		View = BenchView.Frame(frame, pixels);
		_camera.Size = View.Width;
		_camera.Position = new Vector3(View.Centre.X + 3f, View.Centre.Y, View.Centre.Z);
		Tint(focused);
		return true;
	}

	/// <summary>
	/// Where <paramref name="part"/>'s leader line lands on the picture, in its pixels: the middle of
	/// the parts it chooses; for the fire mode, the selector over the grip.
	/// </summary>
	public bool TryAnchor(BuildPart part, out Vector2 pixel)
	{
		if (_assembly != null && part == BuildPart.FireMode && _hasGrip)
		{
			pixel = View.Project(_grip + new Vector3(0f, 0.035f, 0f));
			return true;
		}

		if (_assembly != null && _bounds.TryGetValue(part, out Aabb box))
		{
			pixel = View.Project(box.GetCenter());
			return true;
		}

		pixel = default;
		return false;
	}

	private void Put(in PrimaryBuild build, in PrimaryBuild key)
	{
		_assembly?.QueueFree();
		_assembly = null;
		_bounds.Clear();
		_tinted = null;
		_hasGrip = false;
		_hasShown = true;
		_shown = key;

		_assembly = WeaponAssembly.Assemble(build, WeaponCatalog.Parts, viewmodel: false, out string fault);
		if (_assembly == null)
		{
			GD.PushWarning($"[loadout] the bench draws {PrimaryBuild.Describe(build, WeaponCatalog.Parts)} in 2D: {fault}");
			return;
		}

		AddChild(_assembly);
		foreach (WeaponAssembly.Placed placed in _assembly.Parts)
		{
			if (BenchView.PartOf(placed.Node.Name) is not { } part || placed.Node.Mesh == null)
			{
				continue;
			}

			Aabb box = placed.Rest * placed.Node.Mesh.GetAabb();
			_bounds[part] = _bounds.TryGetValue(part, out Aabb so) ? so.Merge(box) : box;
		}

		if (_assembly.Grip is { } grip && grip.GetParent() is Node3D holder)
		{
			_grip = holder.Transform * grip.Position;
			_hasGrip = true;
		}
	}

	private void Tint(BuildPart? focused)
	{
		if (focused == _tinted)
		{
			return;
		}

		_tinted = focused;
		foreach (WeaponAssembly.Placed placed in _assembly.Parts)
		{
			placed.Node.MaterialOverlay = focused.HasValue && BenchView.PartOf(placed.Node.Name) == focused ? _tint : null;
		}
	}

	/// <summary>The box every build of <paramref name="platform"/> the models put together fills: one frame for all of them.</summary>
	private static Aabb? FrameOf(Platform platform)
	{
		if (Frames.TryGetValue(platform, out Aabb? frame))
		{
			return frame;
		}

		frame = null;
		foreach (PrimaryBuild build in WeaponModel.Every(platform, WeaponCatalog.Parts))
		{
			if (WeaponAssembly.TryRestBounds(build, WeaponCatalog.Parts, out Aabb box))
			{
				frame = frame is { } so ? so.Merge(box) : box;
			}
		}

		Frames[platform] = frame;
		return frame;
	}
}
