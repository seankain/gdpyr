using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Sim;
using Gdpyr.Ui.Loadouts;
using Godot;

namespace Gdpyr.Characters;

/// <summary>What a humanoid body's owner tells its rig, every frame the body is drawn.</summary>
public interface IHumanoidPoseSource
{
	/// <summary>The pose as the owner knows it; the rig measures <see cref="BodyPose.GroundSpeed"/> itself.</summary>
	BodyPose ReadPose();
}

/// <summary>
/// The body a ground-force player and a strategist's unit on foot are drawn as: the
/// Universal Animation Library's mannequin (ThirdParty/UniversalAnimationLibrary,
/// Quaternius, CC0), posed by an <see cref="AnimationTree"/> from its clips
/// (Scenes/humanoid.tscn).
///
/// Presentation only. The capsule a body collides with and is hit as is the owner's,
/// and unchanged; the mannequin is scaled to stand as tall as it (<see cref="Fit"/>), so
/// a round aimed at a head finds one. How it is posed is <see cref="BodyAnimator"/>'s,
/// from the owner's <see cref="IHumanoidPoseSource"/> — its parent — and from what
/// happens to it: <see cref="Shoot"/>, <see cref="Throw"/>, <see cref="Die"/>. A
/// dedicated server draws nothing and never keeps one.
///
/// The tree is layered (<see cref="HumanoidBlendTree"/>): the legs walk, run, crouch
/// and jump, and the chest, arms and head over them aim, recoil and throw, so a body
/// can do both at once; <see cref="TorsoAlign"/> keeps the aim on the body's line over
/// a stride that turns the hips. The scene's <c>AnimationPlayer</c> only holds the
/// clips, for the tree to read.
///
/// The library's clips are a pistol's: what aims and fires here is a pistol stance
/// whatever is in the hands, and there is no throw among them, so the throw is the
/// one-handed overhand attack — the right hand goes back over the head and forward
/// and down, which is a throw's arc.
///
/// What the body wears is <see cref="Wear"/>'s (docs/LOADOUT_V2.md §11 LR8, #134): each armour piece
/// as a greybox in its protection class's colour on the bone it covers, the rig's pouches with their
/// items on the chest and the cummerbund, and the primary's build in the right hand.
/// </summary>
public partial class HumanoidRig : Node3D
{
	public const string ScenePath = "res://Scenes/humanoid.tscn";

	/// <summary>The mannequin's height in its own metres: the top of UAL1_Standard.glb's mesh bounds.</summary>
	public const float ModelHeightMeters = 1.83f;

	/// <summary>The bone a chest-worn thing hangs off: the upper spine, about armpit height.</summary>
	private const string ChestBone = "spine_03";

	/// <summary>The bone the arms layer starts at: it and everything off it are the chest, arms and head.</summary>
	private const string UpperBodyBone = "spine_01";

	/// <summary>
	/// One clip as the library names it — the import drops a trailing <c>_Loop</c> and
	/// loops what it dropped it from — how fast it plays, and the ground speed its stride
	/// was authored at [m/s] (from UAL1_Standard_RM.glb's root motion), 0 for one that does
	/// not travel. A character's own clip names the scene it comes from and its name there,
	/// and is made onto the mannequin the first time a body runs with it (<see cref="CharacterClips"/>).
	/// </summary>
	private readonly struct Clip
	{
		public readonly string Name;
		public readonly bool Loop;
		public readonly float Rate;
		public readonly float StrideSpeed;
		public readonly string Source;
		public readonly string SourceClip;

		public Clip(string name, bool loop, float rate = 1f, float strideSpeed = 0f, string source = null,
			string sourceClip = null)
		{
			Name = name;
			Loop = loop;
			Rate = rate;
			StrideSpeed = strideSpeed;
			Source = source;
			SourceClip = sourceClip;
		}
	}

	/// <summary>The cyborg partisan (docs/CHARACTER_MODELS.md): the sniper's body, and where <see cref="BodyClip.Running"/> comes from.</summary>
	public const string PartisanScene = "res://Models/Characters/CyborgPartisan/cyborg_partisan.fbx";

	/// <summary>The cyborg assault: the heavy gunner's body, and where <see cref="BodyClip.RifleCharge"/> comes from.</summary>
	public const string AssaultScene = "res://Models/Characters/CyborgAssault/CyborgAssault.fbx";

	/// <summary>By <see cref="BodyClip"/>, in its order.</summary>
	private static readonly Clip[] Clips =
	{
		new("Idle", loop: true),
		new("Walk", loop: true, strideSpeed: 0.975f),
		new("Jog_Fwd", loop: true, strideSpeed: 5.357f),
		new("Sprint", loop: true, strideSpeed: 8.25f),
		new("Crouch_Idle", loop: true),
		new("Crouch_Fwd", loop: true, strideSpeed: 0.75f),
		new("Jump_Start", loop: false, rate: 1.5f),
		new("Jump", loop: true),
		new("Jump_Land", loop: false, rate: 1.5f),

		// Single-pose clips: looped, so the pose holds however long the aim does.
		new("Pistol_Aim_Neutral", loop: true),
		new("Pistol_Aim_Up", loop: true),
		new("Pistol_Aim_Down", loop: true),
		new("Pistol_Shoot", loop: false),
		new("Sword_Attack", loop: false, rate: 1.4f),
		new("Death01", loop: false),

		// Characters' own runs, made onto the mannequin when a body first runs with one. Their strides are
		// the speed the skin under the character's feet goes back at as it is drawn running, at rate 1,
		// over its legs' length against the mannequin's (docs/CHARACTER_MODELS.md §4.2).
		new($"{CharacterClips.LibraryName}/running", loop: true, strideSpeed: 5.88f, source: PartisanScene,
			sourceClip: "running"),
		new($"{CharacterClips.LibraryName}/Rifle_Charge", loop: true, strideSpeed: 6.74f, source: AssaultScene,
			sourceClip: "Rifle_Charge"),
	};

	private static PackedScene _scene;

	/// <summary>Whether the clip table's characters have been worked out ahead (<see cref="PrepareCharacters"/>).</summary>
	private static bool _charactersPrepared;

	/// <summary>The one graph every body plays, built from the first body's skeleton (<see cref="HumanoidBlendTree"/>).</summary>
	private static AnimationNodeBlendTree _blendTree;

	/// <summary>A material pair per colour, so every rifleman of one kind draws with the same two.</summary>
	private static readonly Dictionary<Color, (StandardMaterial3D Main, StandardMaterial3D Joints)> Paints = new();

	private AnimationPlayer _player;
	private AnimationTree _tree;
	private TorsoAlign _torso;
	private IHumanoidPoseSource _source;
	private BodyAnimator _animator;
	private readonly string[] _names = new string[Clips.Length];
	private BodyClip _legsShown;
	private bool _legsStarted;
	private int _legsSerial;
	private int _armsSerial;
	private GroundSpeedMeter _meter;
	private BoneAttachment3D _chest;
	private float _scale = 1f;

	/// <summary>What <see cref="Wear"/> last drew; and the nodes it drew it with, by name.</summary>
	private BodyKit _worn;
	private bool _wearing;
	private readonly Dictionary<string, Node3D> _kit = new();
	private readonly Dictionary<string, BoneAttachment3D> _bones = new();
	private WeaponAssembly _carried;

	/// <summary>Where a dead body faces, in the world: a dead player keeps turning their view, and their corpse does not.</summary>
	private Basis _deathBasis;

	/// <summary>The character drawn in place of the mannequin, and what poses it (<see cref="Embody"/>).</summary>
	private Node3D _character;

	private CharacterRetarget _retarget;

	/// <summary>How long the drawn legs are against the mannequin's, which a stride's speed was measured on (<see cref="PoseRetarget.MotionScale"/>).</summary>
	private float _strideRatio = 1f;

	/// <summary>A fresh body, not yet in the tree.</summary>
	public static HumanoidRig Instantiate()
	{
		_scene ??= GD.Load<PackedScene>(ScenePath);
		return _scene.Instantiate<HumanoidRig>();
	}

	/// <summary>Dead, and still falling: a corpse its owner keeps drawing until this is false.</summary>
	public bool IsDying => _animator?.IsDying ?? false;

	public override void _Ready()
	{
		_player = GetNode<AnimationPlayer>("AnimationPlayer");
		_tree = GetNode<AnimationTree>("AnimationTree");
		if (!AdoptImportedLibrary() || FindSkeleton() is not { } skeleton)
		{
			_tree.Active = false;
			return;
		}

		ResolveClips();

		// A library, not a player: the tree plays the clips.
		_player.Active = false;

		Node model = GetNode("Model");
		string skeletonPath = model.GetPathTo(skeleton).ToString();
		_blendTree ??= HumanoidBlendTree.Build(clip => _names[(int)clip] ?? Clips[(int)clip].Name,
			UpperBodyTracks(skeleton, skeletonPath));
		_tree.TreeRoot = _blendTree;
		_tree.AnimPlayer = _tree.GetPathTo(_player);

		_tree.Set(HumanoidBlendTree.RecoilDeltaAmount, 1f);
		foreach (BodyClip clip in System.Enum.GetValues<BodyClip>())
		{
			_tree.Set(HumanoidBlendTree.Speed(clip), Clips[(int)clip].Rate);
		}

		int spine = skeleton.FindBone(UpperBodyBone);
		_torso = new TorsoAlign { Name = "TorsoAlign" };
		_torso.Configure(skeleton, spine, TorsoAlign.PoseRotation(AnimationOf(BodyClip.Aim), skeletonPath, skeleton,
			spine >= 0 ? skeleton.GetBoneParent(spine) : -1));
		skeleton.AddChild(_torso);

		// The weapons a body may carry, read once, with the first body: not the first time a pump is
		// seen in a firefight (docs/LOADOUT_V2.md §11.9).
		WeaponPartLibrary.Load(WeaponModel.RiflePartsScene);
		WeaponPartLibrary.Load(WeaponModel.PumpPartsScene);

		// And the characters units are drawn as: not the first time a sniper or a heavy gunner is built
		// (docs/CHARACTER_MODELS.md §5). A dedicated server draws no body.
		if (!Bootstrap.IsDedicatedServer)
		{
			PrepareCharacters(skeleton, GetNode<Node3D>("Model"));
		}

		_animator = new BodyAnimator(new BodyClipTimes(Seconds(BodyClip.JumpStart), Seconds(BodyClip.Land),
			Seconds(BodyClip.Shoot), Seconds(BodyClip.Throw), Seconds(BodyClip.Death)));
		_source = GetParent() as IHumanoidPoseSource;
		_meter = new GroundSpeedMeter(1f / Engine.PhysicsTicksPerSecond, GlobalPosition, Engine.GetPhysicsFrames());
		_tree.Active = true;
		Pose(default);
	}

	public override void _Process(double delta)
	{
		if (_animator == null)
		{
			return;
		}

		float dt = (float)delta;
		if (_animator.IsDead)
		{
			GlobalBasis = _deathBasis;
		}

		// A hidden body — a rider, a fogged player, the dead — poses for nobody.
		bool visible = IsVisibleInTree();
		if (_tree.Active != visible)
		{
			_tree.Active = visible;
		}

		// Measured by the ticks that have run, not by the frame: the body moves on the tick.
		ulong tick = Engine.GetPhysicsFrames();
		if (!visible)
		{
			_meter.Track(GlobalPosition, tick);
			return;
		}

		// A body with no owner to ask stands — and still falls when it is killed.
		BodyPose pose = _source?.ReadPose() ?? default;
		pose.GroundSpeed = _meter.Observe(GlobalPosition, tick);
		Pose(_animator.Step(pose, dt));
	}

	/// <summary>Stands the mannequin as tall as <paramref name="heightMeters"/>: its owner's standing capsule.</summary>
	public void Fit(float heightMeters)
	{
		_scale = heightMeters / ModelHeightMeters;
		Scale = Vector3.One * _scale;

		// The weapon carried is its own size whatever the body's: put it on again at this scale.
		if (_carried != null && FindSkeleton() is { } skeleton && GetNodeOrNull<Node3D>("Model") is { } model)
		{
			Carry(skeleton, Between(model, skeleton));
		}
	}

	/// <summary>Paints the body <paramref name="color"/> and its joints a darker shade of it.</summary>
	public void Tint(Color color)
	{
		if (!Paints.TryGetValue(color, out var paint))
		{
			paint = (Paint(color), Paint(color.Darkened(0.55f)));
			Paints[color] = paint;
		}

		foreach (MeshInstance3D mesh in Meshes())
		{
			// A character is drawn in its own textures.
			if (_character != null && _character.IsAncestorOf(mesh))
			{
				continue;
			}

			for (int i = 0; i < mesh.GetSurfaceOverrideMaterialCount(); i++)
			{
				string name = mesh.Mesh.SurfaceGetMaterial(i)?.ResourceName ?? string.Empty;
				bool joints = name == "M_Joints" || (name.Length == 0 && i > 0);
				mesh.SetSurfaceOverrideMaterial(i, joints ? paint.Joints : paint.Main);
			}
		}
	}

	/// <summary>The character drawn in place of the mannequin (<see cref="Embody"/>); null for the mannequin.</summary>
	public Node3D Character => _character;

	/// <summary>What poses <see cref="Character"/>'s skeleton; null for the mannequin.</summary>
	public CharacterRetarget Retarget => _retarget;

	/// <summary>How long the drawn legs are against the mannequin's, hip to ankle: 1 for the mannequin.</summary>
	public float StrideRatio => _strideRatio;

	/// <summary>The ground speed <paramref name="clip"/>'s stride was authored at, on the mannequin [m/s]; 0 for one that does not travel.</summary>
	public static float StrideSpeedOf(BodyClip clip) => Clips[(int)clip].StrideSpeed;

	/// <summary>
	/// Draws the body as <paramref name="scene"/> in place of the mannequin (docs/CHARACTER_MODELS.md):
	/// a rigged humanoid whose skeleton is named as one of the rigs <see cref="HumanoidBones"/> knows. It
	/// stands where the mannequin stands, turned as it is — both face +Z as imported — scaled to its
	/// height as it stands (<see cref="CharacterModel.Stance"/>), so <see cref="Fit"/> stands it as tall as
	/// the body's capsule, and with its soles on the mannequin's ground; its skeleton is posed every
	/// frame as the mannequin's is (<see cref="CharacterRetarget"/>); and the mannequin is hidden, but
	/// still animated, as the body everything else reads. False, the mannequin kept, for a scene it
	/// cannot pose, and for a body already drawn as one.
	/// </summary>
	public bool Embody(PackedScene scene)
	{
		if (_character != null || scene == null || _animator == null || FindSkeleton() is not { } skeleton
			|| GetNodeOrNull<Node3D>("Model") is not { } model)
		{
			return false;
		}

		var character = scene.Instantiate<Node3D>();
		Skeleton3D target = CharacterModel.FindSkeleton(character);
		int[] targetSlots = target == null ? null : CharacterModel.Slots(target, scene.ResourcePath);
		int[] sourceSlots = CharacterModel.Slots(skeleton, ScenePath);
		string key = string.IsNullOrEmpty(scene.ResourcePath) ? null : scene.ResourcePath;
		Aabb? stance = target == null || targetSlots == null || sourceSlots == null ? null
			: CharacterModel.Stance(key, character, target, targetSlots, skeleton, sourceSlots,
				CharacterModel.Between(model, skeleton));
		if (stance is not { } standing)
		{
			GD.PushWarning($"[humanoid] {scene.ResourcePath}: no humanoid skeleton and mesh to draw the body as");
			character.Free();
			return false;
		}

		// Its own player goes: the mannequin's tree poses it, through the retarget. And its skeleton
		// starts from its rest: an import leaves it in the first pose of its clip, which may move bones
		// the retarget never sets — the partisan's thighs sit a centimetre off their rests — when the
		// retarget sets the slots' rotations and the hips' position and counts on every other bone
		// being at its rest.
		if (character.FindChild("AnimationPlayer", true, false) is AnimationPlayer imported)
		{
			imported.GetParent().RemoveChild(imported);
			imported.Free();
		}

		target.ResetBonePoses();

		character.Name = "Character";
		character.Transform = CharacterModel.Placement(model.Transform, standing, ModelHeightMeters);
		AddChild(character);

		var retarget = new PoseRetarget(CharacterModel.Describe(skeleton, CharacterModel.Between(this, skeleton)), sourceSlots,
			CharacterModel.Describe(target, CharacterModel.Between(this, target)), targetSlots);
		// On the ground as the mannequin is on it: each rig's contacts, from its meshes at rest.
		retarget.StandOn(CharacterModel.Contacts(ScenePath, model, skeleton, sourceSlots, CharacterModel.GlobalRests(skeleton)),
			CharacterModel.Contacts(key, character, target, targetSlots, CharacterModel.GlobalRests(target)));
		_retarget = new CharacterRetarget { Name = "CharacterRetarget" };
		_retarget.Configure(skeleton, target, retarget);
		skeleton.AddChild(_retarget);

		_strideRatio = retarget.MotionScale;
		foreach (Node node in model.FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			((MeshInstance3D)node).Visible = false;
		}

		_character = character;
		return true;
	}

	/// <summary>
	/// What the legs show where the body runs (<see cref="BodyAnimator.RunClip"/>): <see cref="BodyClip.Run"/>,
	/// or a character's own run, made onto the mannequin the first time a body asks for it. One that
	/// cannot be made shows <see cref="BodyClip.Run"/>.
	/// </summary>
	public BodyClip RunClip
	{
		get => _animator?.RunClip ?? BodyClip.Run;
		set
		{
			if (_animator != null)
			{
				_animator.RunClip = BodyAnimator.IsRun(value) && HasClip(value) ? value : BodyClip.Run;
			}
		}
	}

	/// <summary>
	/// Works out, once, what drawing a body as one of the characters whose runs are in the clip table
	/// takes that is the same for every body: the character's run made onto the mannequin
	/// (<see cref="CharacterClips"/>), how it stands (<see cref="CharacterModel.Stance"/>), and its contacts
	/// and the mannequin's (<see cref="CharacterModel.Contacts"/>). <see cref="Embody"/> and
	/// <see cref="RunClip"/> then find them made: made on the frame the first sniper was built, they
	/// stalled it for about 0.2 s.
	/// </summary>
	private static void PrepareCharacters(Skeleton3D skeleton, Node3D model)
	{
		if (_charactersPrepared)
		{
			return;
		}

		_charactersPrepared = true;
		if (CharacterModel.Slots(skeleton, ScenePath) is not { } mannequinSlots)
		{
			return;
		}

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var made = new List<string>();
		CharacterModel.Contacts(ScenePath, model, skeleton, mannequinSlots, CharacterModel.GlobalRests(skeleton));
		foreach (Clip entry in Clips)
		{
			if (entry.Source == null || ResourceLoader.Load<PackedScene>(entry.Source) is not { } scene)
			{
				continue;
			}

			CharacterClips.Ensure(entry.Name[(CharacterClips.LibraryName.Length + 1)..], entry.Source, entry.SourceClip,
				skeleton, model);
			var character = scene.Instantiate<Node3D>();
			if (CharacterModel.FindSkeleton(character) is { } target && CharacterModel.Slots(target, entry.Source) is { } slots)
			{
				// Keyed as Embody keys them, by the scene's path.
				CharacterModel.Stance(scene.ResourcePath, character, target, slots, skeleton, mannequinSlots,
					CharacterModel.Between(model, skeleton));
				CharacterModel.Contacts(scene.ResourcePath, character, target, slots, CharacterModel.GlobalRests(target));
			}

			character.Free();
			made.Add(entry.Name);
		}

		GD.Print($"[humanoid] characters worked out ahead, with the first body, in {watch.Elapsed.TotalMilliseconds:0} ms:"
			+ $" {string.Join(", ", made)}");
	}

	/// <summary>Whether the body's player has <paramref name="clip"/>, making a character's own onto the mannequin if it is one.</summary>
	private bool HasClip(BodyClip clip)
	{
		if (_names[(int)clip] != null)
		{
			return true;
		}

		Clip entry = Clips[(int)clip];
		if (entry.Source == null || FindSkeleton() is not { } skeleton || GetNodeOrNull<Node3D>("Model") is not { } model
			|| !CharacterClips.Ensure(entry.Name[(CharacterClips.LibraryName.Length + 1)..], entry.Source, entry.SourceClip,
				skeleton, model))
		{
			return false;
		}

		if (!_player.HasAnimationLibrary(CharacterClips.LibraryName))
		{
			_player.AddAnimationLibrary(CharacterClips.LibraryName, CharacterClips.Library);
		}

		if (!_player.HasAnimation(entry.Name))
		{
			return false;
		}

		_names[(int)clip] = entry.Name;
		return true;
	}

	/// <summary>Whether the body casts a shadow, is drawn and casts one, or only casts one — a first-person body.</summary>
	public void SetShadowCasting(GeometryInstance3D.ShadowCastingSetting setting)
	{
		foreach (MeshInstance3D mesh in Meshes())
		{
			mesh.CastShadow = setting;
		}
	}

	/// <summary>A node that moves with the upper chest, for a vest; the rig itself when the skeleton cannot be found.</summary>
	public Node3D Chest
	{
		get
		{
			if (_chest != null)
			{
				return _chest;
			}

			if (FindSkeleton() is { } skeleton)
			{
				_chest = new BoneAttachment3D { Name = "Chest", BoneName = ChestBone };
				skeleton.AddChild(_chest);
				return _chest;
			}

			return this;
		}
	}

	/// <summary>A round fired: the arms up and the recoil over whatever the legs are doing, and the aim kept up for a moment after.</summary>
	public void Shoot() => _animator?.Shoot();

	/// <summary>A grenade thrown, by the arms, over whatever the legs are doing.</summary>
	public void Throw() => _animator?.Throw();

	public void Die()
	{
		if (_animator == null || _animator.IsDead)
		{
			return;
		}

		_animator.Die();
		_deathBasis = GlobalBasis;
		_tree.Set(HumanoidBlendTree.DeathSeekRequest, 0.0);
	}

	/// <summary>Back on its feet at once: a respawn is a teleport, and so is its pose.</summary>
	public void Revive()
	{
		if (_animator == null)
		{
			return;
		}

		bool wasDead = _animator.IsDead;
		_animator.Revive();
		_meter.Reset(GlobalPosition, Engine.GetPhysicsFrames());
		if (wasDead)
		{
			Basis = Basis.Identity.Scaled(Vector3.One * _scale);
			_tree.Set(HumanoidBlendTree.RecoilRequest, (int)AnimationNodeOneShot.OneShotRequest.Abort);
			_tree.Set(HumanoidBlendTree.ThrowRequest, (int)AnimationNodeOneShot.OneShotRequest.Abort);
			Pose(default);
		}
	}

	/// <summary>Sets the tree's parameters from <paramref name="mix"/>, and starts what began since the last frame.</summary>
	private void Pose(in BodyMix mix)
	{
		// The legs change clip when they are told to; a push-off or a landing begun
		// again while it shows is played again from the top.
		bool begunAgain = _animator.LegsSerial != _legsSerial && _animator.IsLegsActing
			&& mix.Legs == _animator.LegsAction && mix.Legs == _legsShown;
		_legsSerial = _animator.LegsSerial;
		if (!_legsStarted || mix.Legs != _legsShown || begunAgain)
		{
			_tree.Set(HumanoidBlendTree.LegsRequest, HumanoidBlendTree.LegsInput(mix.Legs));
			_legsShown = mix.Legs;
			_legsStarted = true;
		}

		// A stride measured on the mannequin covers less ground on shorter drawn legs.
		Clip legs = Clips[(int)mix.Legs];
		_tree.Set(HumanoidBlendTree.Speed(mix.Legs),
			legs.Rate * BodyAnimator.StrideScale(_meter.Speed, legs.StrideSpeed * _strideRatio));

		// A recoil or a throw that began, if it is still running: a body that fired while
		// hidden does not recoil when it is next seen.
		if (_animator.ArmsSerial != _armsSerial)
		{
			_armsSerial = _animator.ArmsSerial;
			if (_animator.IsArmsActing)
			{
				_tree.Set(_animator.ArmsAction == BodyClip.Throw ? HumanoidBlendTree.ThrowRequest
					: HumanoidBlendTree.RecoilRequest, (int)AnimationNodeOneShot.OneShotRequest.Fire);
			}
		}

		_tree.Set(HumanoidBlendTree.ArmsAmount, mix.Arms);
		_tree.Set(HumanoidBlendTree.AimPitchAmount, mix.AimBlend);
		_tree.Set(HumanoidBlendTree.DeathAmount, mix.Death);
		_torso.Weight = mix.Arms * (1f - mix.Death);
	}

	/// <summary>
	/// The imported scene brings its own player with the clips in it. Its library moves to
	/// this rig's player, which the scene points at the mannequin and the tree reads from,
	/// and the imported one goes: one player per body, and the one the rig was written against.
	/// </summary>
	private bool AdoptImportedLibrary()
	{
		Node model = GetNodeOrNull("Model");
		if (model?.FindChild("AnimationPlayer", false, false) is not AnimationPlayer imported)
		{
			GD.PushWarning($"[humanoid] {ScenePath}: no imported AnimationPlayer under Model; the body will not animate");
			return false;
		}

		foreach (StringName name in imported.GetAnimationLibraryList())
		{
			AnimationLibrary library = imported.GetAnimationLibrary(name);
			imported.RemoveAnimationLibrary(name);
			if (!_player.HasAnimationLibrary(name))
			{
				_player.AddAnimationLibrary(name, library);
			}
		}

		imported.Stop();
		model.RemoveChild(imported);
		imported.QueueFree();
		return true;
	}

	private void ResolveClips()
	{
		if (Clips.Length != System.Enum.GetValues<BodyClip>().Length)
		{
			GD.PushError("[humanoid] the clip table and BodyClip have drifted apart");
		}

		for (int i = 0; i < Clips.Length; i++)
		{
			Clip clip = Clips[i];

			// A character's own clip is made when a body first runs with it (HasClip).
			if (clip.Source != null)
			{
				continue;
			}

			string found = _player.HasAnimation(clip.Name) ? clip.Name
				: _player.HasAnimation(clip.Name + "_Loop") ? clip.Name + "_Loop"
				: null;
			if (found == null)
			{
				GD.PushWarning($"[humanoid] no clip named {clip.Name} for {(BodyClip)i}");
				continue;
			}

			_names[i] = found;

			// The import already loops what it named a loop; the aim poses are looped here.
			_player.GetAnimation(found).LoopMode = clip.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
		}
	}

	/// <summary>The clip, or null for one the library does not have.</summary>
	private Animation AnimationOf(BodyClip clip)
	{
		string name = _names[(int)clip];
		return name == null ? null : _player.GetAnimation(name);
	}

	/// <summary>How long a clip runs as played [s]; 0 for one the library does not have.</summary>
	private float Seconds(BodyClip clip) =>
		AnimationOf(clip) is { } animation ? (float)animation.Length / Clips[(int)clip].Rate : 0f;

	/// <summary>The tracks of the arms layer: <see cref="UpperBodyBone"/> and every bone off it, as the clips address them.</summary>
	private static List<NodePath> UpperBodyTracks(Skeleton3D skeleton, string skeletonPath)
	{
		var paths = new List<NodePath>();
		int root = skeleton.FindBone(UpperBodyBone);
		if (root < 0)
		{
			GD.PushWarning($"[humanoid] no bone named {UpperBodyBone}; the arms will not layer over the legs");
			return paths;
		}

		var open = new Stack<int>();
		open.Push(root);
		while (open.Count > 0)
		{
			int bone = open.Pop();
			paths.Add(new NodePath($"{skeletonPath}:{skeleton.GetBoneName(bone)}"));
			foreach (int child in skeleton.GetBoneChildren(bone))
			{
				open.Push(child);
			}
		}

		return paths;
	}

	private IEnumerable<MeshInstance3D> Meshes()
	{
		foreach (Node node in FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			if (node is MeshInstance3D mesh && mesh.Mesh != null)
			{
				yield return mesh;
			}
		}
	}

	private Skeleton3D FindSkeleton()
	{
		foreach (Node node in FindChildren("*", nameof(Skeleton3D), true, false))
		{
			if (node is Skeleton3D skeleton)
			{
				return skeleton;
			}
		}

		return null;
	}

	// ---- the kit worn (docs/LOADOUT_V2.md §11 LR8, #134) ------------------------------------

	/// <summary>What the body was last told to wear.</summary>
	public BodyKit Worn => _worn;

	/// <summary>The nodes drawing it, by name: <c>Kit_Helmet</c>, <c>Kit_Pouch_C1</c>, <c>Kit_Primary</c>.</summary>
	public IReadOnlyDictionary<string, Node3D> KitNodes => _kit;

	/// <summary>The primary in the right hand, put together from its build; null with none.</summary>
	public WeaponAssembly Carried => _carried;

	/// <summary>A material per protection class (1–3), the webbing's and the items'.</summary>
	private static readonly Dictionary<Color, StandardMaterial3D> KitPaints = new();

	/// <summary>
	/// Draws <paramref name="kit"/> on the body, replacing what it wore (D67 (a): greybox pieces in
	/// their protection classes' colours, as the HUD's doll draws them): the helmet and the vest, the
	/// neck collar, the arm guards, the groin plate and the thigh guards, each on the bone it covers;
	/// the rig's pouches, C1–C4 across the chest and W1–W6 round the cummerbund (W1–W3 on the left),
	/// each with its item; and the primary's build in the right hand (docs/VIEWMODELS.md §8). The
	/// same kit again changes nothing. Placed in the mannequin's own metres from its bones' rest, so
	/// they crouch, run and fall with it.
	/// </summary>
	public void Wear(in BodyKit kit)
	{
		if (_wearing && kit == _worn)
		{
			return;
		}

		_worn = kit;
		_wearing = true;
		foreach (Node3D node in _kit.Values)
		{
			node.QueueFree();
		}

		_kit.Clear();
		_carried = null;
		if (FindSkeleton() is not { } skeleton || GetNodeOrNull<Node3D>("Model") is not { } model)
		{
			return;
		}

		Transform3D toModel = Between(model, skeleton);

		// Armour. The mannequin faces +Z in its own space, its left is +X; head at 1.57 m, 1.83 m tall.
		foreach (BodyPiece piece in BodyKit.Pieces)
		{
			int protection = kit.ClassOf(piece);
			if (protection > 0)
			{
				PutPiece(skeleton, toModel, piece, protection, kit.TierOf(piece));
			}
		}

		// The rig, on the vest's front if there is one, else on the chest.
		float front = kit.Vest == BodyArmourTier.None ? 0.13f : VestFront(kit.Vest);
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			if (kit.HasPouch(slot))
			{
				PutPouch(skeleton, toModel, slot, kit.Pouch(slot), front);
			}
		}

		// The primary: in the right hand while it is up, else slung across the back.
		if (kit.Build.HasPrimary && WeaponAssembly.ForKit(kit.Build, viewmodel: false) is { } weapon)
		{
			weapon.Name = "Kit_Primary";
			_kit[weapon.Name] = weapon;
			_carried = weapon;
			_slung = !_primaryInHands;
			Carry(skeleton, toModel);
		}
	}

	/// <summary>
	/// Whether the primary is in the hands (the large slot up, as the record says) or slung across the
	/// back; the body keeps drawing it either way.
	/// </summary>
	public bool PrimaryInHands
	{
		get => _primaryInHands;
		set
		{
			_primaryInHands = value;
			if (_carried != null && _slung == value && FindSkeleton() is { } skeleton && GetNodeOrNull<Node3D>("Model") is { } model)
			{
				_slung = !value;
				Carry(skeleton, Between(model, skeleton));
			}
		}
	}

	private bool _primaryInHands = true;
	private bool _slung;

	/// <summary>Puts the carried weapon in the right hand, or across the back, at its own size whatever the body's.</summary>
	private void Carry(Skeleton3D skeleton, Transform3D toModel)
	{
		Transform3D gripInWeapon = GripOf(_carried);
		Transform3D unscaled = Transform3D.Identity.Scaled(Vector3.One / _scale);
		_carried.GetParent()?.RemoveChild(_carried);
		if (!_slung)
		{
			// In the hand bone's axes: +Y runs out along the hand, +X is the back of it (up, aiming),
			// so the weapon's forward (−Z) is the bone's +Y and its up the bone's +X.
			var basis = new Basis(new Vector3(0f, 0f, -1f), new Vector3(1f, 0f, 0f), new Vector3(0f, -1f, 0f));
			_carried.Transform = new Transform3D(basis, new Vector3(-0.015f, 0.065f, 0f)) * unscaled * gripInWeapon.AffineInverse();
			Attachment(skeleton, "hand_r").AddChild(_carried);
			return;
		}

		// Across the back, the muzzle up over the left shoulder, the weapon's top away from the body.
		int spine = skeleton.FindBone("spine_03");
		if (spine < 0)
		{
			return;
		}

		Vector3 forward = new Vector3(0.45f, 0.89f, 0f).Normalized();
		var up = new Vector3(0f, 0f, -1f);
		Vector3 z = -forward;
		Vector3 x = up.Cross(z).Normalized();
		var onBack = new Transform3D(new Basis(x, up, z), new Vector3(0f, 1.27f, -0.20f));
		Transform3D rest = toModel * skeleton.GetBoneGlobalRest(spine);
		_carried.Transform = rest.AffineInverse() * onBack * unscaled * gripInWeapon.AffineInverse();
		Attachment(skeleton, "spine_03").AddChild(_carried);
	}

	/// <summary>Where the right hand holds a weapon, in the weapon's space: its receiver's grip, else the origin.</summary>
	private static Transform3D GripOf(WeaponAssembly weapon)
	{
		if (weapon.Grip == null)
		{
			return Transform3D.Identity;
		}

		Transform3D t = weapon.Grip.Transform;
		for (Node at = weapon.Grip.GetParent(); at is Node3D n && at != weapon; at = at.GetParent())
		{
			t = n.Transform * t;
		}

		return new Transform3D(Basis.Identity, t.Origin);
	}

	/// <summary>The front face of a vest of <paramref name="tier"/> [m, the mannequin's +Z].</summary>
	private static float VestFront(BodyArmourTier tier) => -0.016f + VestSize(tier).Z * 0.5f;

	private static Vector3 VestSize(BodyArmourTier tier) => tier switch
	{
		BodyArmourTier.Heavy => new Vector3(0.40f, 0.34f, 0.33f),
		BodyArmourTier.Medium => new Vector3(0.39f, 0.31f, 0.32f),
		_ => new Vector3(0.38f, 0.28f, 0.31f),
	};

	private void PutPiece(Skeleton3D skeleton, Transform3D toModel, BodyPiece piece, int protection, BodyArmourTier tier)
	{
		StandardMaterial3D paint = KitPaint(protection switch
		{
			1 => LoadoutStyle.Tier1,
			2 => LoadoutStyle.Tier2,
			_ => LoadoutStyle.Tier3,
		});
		string name = "Kit_" + piece;
		Node3D node;
		switch (piece)
		{
			case BodyPiece.Helmet:
			{
				bool heavy = tier == BodyArmourTier.Heavy;
				node = Put(skeleton, toModel, "Head", name,
					new SphereMesh { Radius = heavy ? 0.124f : 0.116f, Height = heavy ? 0.20f : 0.17f, RadialSegments = 12, Rings = 6 },
					new Transform3D(Basis.Identity, new Vector3(0f, heavy ? 1.762f : 1.765f, -0.01f)), paint);
				if (heavy)
				{
					foreach (float x in new[] { -0.105f, 0.105f })
					{
						Child(node, new BoxMesh { Size = new Vector3(0.025f, 0.09f, 0.11f) },
							new Transform3D(Basis.Identity, new Vector3(x, -0.07f, 0.0f)), paint);
					}

					Child(node, new BoxMesh { Size = new Vector3(0.17f, 0.03f, 0.025f) },
						new Transform3D(Basis.Identity, new Vector3(0f, -0.045f, 0.115f)), paint);
				}

				break;
			}

			case BodyPiece.Vest:
			{
				Vector3 size = VestSize(tier);
				node = Put(skeleton, toModel, "spine_03", name, new BoxMesh { Size = size },
					new Transform3D(Basis.Identity, new Vector3(0f, 1.30f, -0.016f)), paint);
				foreach (float x in new[] { -0.11f, 0.11f })
				{
					// The shoulder straps, over the top.
					Child(node, new BoxMesh { Size = new Vector3(0.05f, 0.05f, size.Z * 0.9f) },
						new Transform3D(Basis.Identity, new Vector3(x, size.Y * 0.5f + 0.02f, 0f)), paint);
				}

				break;
			}

			case BodyPiece.Neck:
				node = Put(skeleton, toModel, "neck_01", name,
					new CylinderMesh { TopRadius = 0.085f, BottomRadius = 0.105f, Height = 0.07f, RadialSegments = 12, Rings = 1 },
					new Transform3D(Basis.Identity, new Vector3(0f, 1.505f, -0.02f)), paint);
				break;

			case BodyPiece.ArmLeft:
			case BodyPiece.ArmRight:
			{
				float side = piece == BodyPiece.ArmLeft ? 1f : -1f;
				node = Put(skeleton, toModel, piece == BodyPiece.ArmLeft ? "upperarm_l" : "upperarm_r", name,
					new CylinderMesh { TopRadius = 0.074f, BottomRadius = 0.078f, Height = 0.18f, RadialSegments = 10, Rings = 1 },
					new Transform3D(new Basis(Vector3.Back, Mathf.Pi * 0.5f), new Vector3(side * 0.31f, 1.44f, -0.065f)), paint);
				break;
			}

			case BodyPiece.Groin:
				node = Put(skeleton, toModel, "pelvis", name, new BoxMesh { Size = new Vector3(0.19f, 0.17f, 0.03f) },
					new Transform3D(new Basis(Vector3.Right, -0.12f), new Vector3(0f, 0.84f, 0.118f)), paint);
				break;

			default:
			{
				float side = piece == BodyPiece.ThighLeft ? 1f : -1f;
				node = Put(skeleton, toModel, piece == BodyPiece.ThighLeft ? "thigh_l" : "thigh_r", name,
					new CylinderMesh { TopRadius = 0.092f, BottomRadius = 0.084f, Height = 0.20f, RadialSegments = 10, Rings = 1 },
					new Transform3D(Basis.Identity, new Vector3(side * 0.089f, 0.76f, 0.012f)), paint);
				break;
			}
		}

		node?.SetMeta("class", protection);
	}

	private void PutPouch(Skeleton3D skeleton, Transform3D toModel, int slot, PouchItem item, float front)
	{
		StandardMaterial3D webbing = KitPaint(LoadoutStyle.Hex("2a3127"));
		string name = "Kit_Pouch_" + Rig.SlotName(slot);
		Node3D node;
		if (Rig.IsChest(slot))
		{
			// C1 on the wearer's left (+X), C4 on the right; a drum across its pair.
			float x = 0.105f - (slot * 0.07f);
			if (item == PouchItem.Drum)
			{
				x -= 0.035f;
			}

			float width = item == PouchItem.Drum ? 0.13f : 0.062f;
			node = Put(skeleton, toModel, "spine_03", name, new BoxMesh { Size = new Vector3(width, 0.10f, 0.04f) },
				new Transform3D(Basis.Identity, new Vector3(x, 1.235f, front + 0.02f)), webbing);
		}
		else
		{
			// W1–W3 on the left from the back round to the front, W4–W6 on the right from the front round to the back.
			int w = slot - Rig.ChestSlots;
			float side = w < 3 ? 1f : -1f;
			float along = w < 3 ? (w - 1) : -(w - 4);
			float angle = side * (Mathf.Pi * 0.5f - (along * 0.55f));
			var outward = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
			Vector3 at = new Vector3(outward.X * 0.155f, 1.07f, 0.01f + (outward.Z * 0.125f));
			node = Put(skeleton, toModel, "spine_01", name, new BoxMesh { Size = new Vector3(0.045f, 0.085f, 0.035f) },
				new Transform3D(new Basis(Vector3.Up, angle), at), webbing);
		}

		node.SetMeta("item", (int)item);
		AddItem(node, item);
	}

	/// <summary>What sticks out of a pouch's top, in the pouch's own space (its front +Z).</summary>
	private static void AddItem(Node3D pouch, PouchItem item)
	{
		var box = pouch is MeshInstance3D { Mesh: BoxMesh b } ? b.Size : new Vector3(0.06f, 0.1f, 0.04f);
		float top = box.Y * 0.5f;
		switch (item)
		{
			case PouchItem.Magazine:
				Child(pouch, new BoxMesh { Size = new Vector3(box.X * 0.65f, 0.035f, 0.022f) },
					new Transform3D(Basis.Identity, new Vector3(0f, top + 0.012f, 0f)), KitPaint(LoadoutStyle.Hex("3b444b")));
				break;
			case PouchItem.Drum:
				Child(pouch, new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = 0.035f, RadialSegments = 12, Rings = 1 },
					new Transform3D(new Basis(Vector3.Right, Mathf.Pi * 0.5f), new Vector3(0f, 0.01f, box.Z * 0.5f + 0.018f)),
					KitPaint(LoadoutStyle.Hex("3b444b")));
				break;
			case PouchItem.ShellCarrier:
				Child(pouch, new BoxMesh { Size = new Vector3(box.X * 0.8f, 0.02f, 0.03f) },
					new Transform3D(Basis.Identity, new Vector3(0f, top + 0.008f, 0f)), KitPaint(LoadoutStyle.Hex("b02c24")));
				break;
			case PouchItem.PistolMagazine:
				Child(pouch, new BoxMesh { Size = new Vector3(box.X * 0.45f, 0.025f, 0.016f) },
					new Transform3D(Basis.Identity, new Vector3(0f, top + 0.009f, 0f)), KitPaint(LoadoutStyle.Hex("353d43")));
				break;
			case PouchItem.Grenade:
				Child(pouch, new SphereMesh { Radius = 0.026f, Height = 0.052f, RadialSegments = 8, Rings = 4 },
					new Transform3D(Basis.Identity, new Vector3(0f, top + 0.016f, 0f)), KitPaint(LoadoutStyle.Hex("55613f")));
				break;
		}
	}

	/// <summary>A piece on <paramref name="bone"/>, placed where <paramref name="atRest"/> puts it in the mannequin's own space at rest.</summary>
	private Node3D Put(Skeleton3D skeleton, Transform3D toModel, string bone, string name, Mesh mesh, Transform3D atRest,
		Material paint)
	{
		int b = skeleton.FindBone(bone);
		if (b < 0)
		{
			GD.PushWarning($"[humanoid] no bone named {bone} for {name}");
			return null;
		}

		Transform3D rest = toModel * skeleton.GetBoneGlobalRest(b);
		var node = new MeshInstance3D { Name = name, Mesh = mesh, MaterialOverride = paint, Transform = rest.AffineInverse() * atRest };
		Attachment(skeleton, bone).AddChild(node);
		_kit[name] = node;
		return node;
	}

	private static MeshInstance3D Child(Node3D parent, Mesh mesh, Transform3D at, Material paint)
	{
		if (parent == null)
		{
			return null;
		}

		var node = new MeshInstance3D { Mesh = mesh, MaterialOverride = paint, Transform = at };
		parent.AddChild(node);
		return node;
	}

	/// <summary>A node that follows <paramref name="bone"/>, made the first time it is asked for.</summary>
	private BoneAttachment3D Attachment(Skeleton3D skeleton, string bone)
	{
		if (!_bones.TryGetValue(bone, out BoneAttachment3D attachment))
		{
			attachment = new BoneAttachment3D { Name = "Kit_" + bone, BoneName = bone };
			skeleton.AddChild(attachment);
			_bones[bone] = attachment;
		}

		return attachment;
	}

	/// <summary><paramref name="node"/>'s transform in <paramref name="ancestor"/>'s space, from the local ones.</summary>
	private static Transform3D Between(Node3D ancestor, Node3D node)
	{
		Transform3D t = Transform3D.Identity;
		for (Node at = node; at != null && at != ancestor; at = at.GetParent())
		{
			if (at is Node3D n)
			{
				t = n.Transform * t;
			}
		}

		return t;
	}

	private static StandardMaterial3D KitPaint(Color color)
	{
		if (!KitPaints.TryGetValue(color, out StandardMaterial3D paint))
		{
			paint = new StandardMaterial3D { AlbedoColor = color, Roughness = 0.8f };
			KitPaints[color] = paint;
		}

		return paint;
	}

	private static StandardMaterial3D Paint(Color color) => new()
	{
		AlbedoColor = color,
		Roughness = 0.5f,

		// As the asset's own materials are: double-sided.
		CullMode = BaseMaterial3D.CullModeEnum.Disabled,
	};
}
