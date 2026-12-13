using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Characters;

/// <summary>
/// Poses a character's skeleton as the mannequin's is posed, every frame (docs/CHARACTER_MODELS.md §3):
/// a modifier on the mannequin's skeleton, after <see cref="TorsoAlign"/>, so what it reads is the
/// pose the tree left with the torso turned onto the aim. What it writes is the character's
/// skeleton's own pose, which nothing else sets: its imported player is gone.
///
/// The mannequin stays the body that is animated, kitted and measured; the character is only what
/// is drawn of it.
/// </summary>
public partial class CharacterRetarget : SkeletonModifier3D
{
	private Skeleton3D _target;
	private PoseRetarget _retarget;
	private Quaternion[] _source;
	private Vector3[] _positions;
	private Quaternion[] _posed;

	/// <summary>The character's skeleton this poses.</summary>
	public Skeleton3D Target => _target;

	/// <summary>How the mannequin's pose becomes <paramref name="target"/>'s.</summary>
	public void Configure(Skeleton3D source, Skeleton3D target, PoseRetarget retarget)
	{
		_target = target;
		_retarget = retarget;
		_source = new Quaternion[source.GetBoneCount()];
		_positions = new Vector3[source.GetBoneCount()];
		_posed = new Quaternion[target.GetBoneCount()];
	}

	public override void _ProcessModificationWithDelta(double delta)
	{
		if (_retarget == null || GetSkeleton() is not { } skeleton || !IsInstanceValid(_target))
		{
			return;
		}

		foreach (int bone in _retarget.SourceBones)
		{
			_source[bone] = skeleton.GetBonePoseRotation(bone);
			_positions[bone] = skeleton.GetBonePosePosition(bone);
		}

		Vector3 hips = _retarget.Transfer(_source, _positions[_retarget.SourceHips], _posed, default, _positions);
		foreach (int bone in _retarget.PosedBones)
		{
			_target.SetBonePoseRotation(bone, _posed[bone]);
		}

		_target.SetBonePosePosition(_retarget.TargetHips, hips);
	}
}
