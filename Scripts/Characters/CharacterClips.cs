using System;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Characters;

/// <summary>
/// A character's own clips, brought onto the mannequin so the one tree every body plays can play
/// them (docs/CHARACTER_MODELS.md §4): each key of the clip as it poses the character, retargeted
/// onto the mannequin's skeleton (<see cref="PoseRetarget"/>), the hips' forward travel taken out so
/// it runs in place, as the mannequin's own runs do, and the mannequin put on the ground as the
/// character is on its own at every key (<see cref="PoseRetarget.StandOn"/>): its lowest point as high
/// off it, in proportion. Made once, the first time a body asks for one, into <see cref="Library"/>,
/// which every body that runs with one shares.
/// </summary>
public static class CharacterClips
{
	/// <summary>The library the clips are in, on a body's player: a clip <c>running</c> plays as <c>characters/running</c>.</summary>
	public const string LibraryName = "characters";

	/// <summary>The clips made so far, shared by every body.</summary>
	public static AnimationLibrary Library { get; } = new();

	/// <summary>
	/// Makes <paramref name="name"/> in <see cref="Library"/> from the clip <paramref name="clip"/> of the
	/// character scene <paramref name="scenePath"/>, unless it is there; true if it is there after.
	/// <paramref name="mannequin"/> is the mannequin's skeleton and <paramref name="model"/> the node
	/// the body's player animates from, which the clip's tracks are paths from.
	/// </summary>
	public static bool Ensure(string name, string scenePath, string clip, Skeleton3D mannequin, Node3D model)
	{
		if (Library.HasAnimation(name))
		{
			return true;
		}

		if (ResourceLoader.Load<PackedScene>(scenePath) is not { } scene)
		{
			GD.PushWarning($"[character] no scene at {scenePath} for the clip {name}");
			return false;
		}

		var character = scene.Instantiate<Node3D>();
		try
		{
			Animation made = Make(character, scenePath, clip, mannequin, model);
			if (made == null)
			{
				return false;
			}

			Library.AddAnimation(name, made);
			return true;
		}
		finally
		{
			character.Free();
		}
	}

	/// <summary>The clip of <paramref name="clip"/>'s name in <paramref name="player"/>: by its whole name, or one of the <c>|</c>-separated parts an FBX exporter names a take with.</summary>
	public static Animation FindClip(AnimationPlayer player, string clip)
	{
		foreach (StringName listed in player.GetAnimationList())
		{
			string full = listed;
			if (full == clip || Array.IndexOf(full.Split('|'), clip) >= 0)
			{
				return player.GetAnimation(listed);
			}
		}

		return null;
	}

	private static Animation Make(Node3D character, string scenePath, string clip, Skeleton3D mannequin, Node3D model)
	{
		Skeleton3D skeleton = CharacterModel.FindSkeleton(character);
		var player = character.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
		Animation source = player == null ? null : FindClip(player, clip);
		if (skeleton == null || source == null)
		{
			GD.PushWarning($"[character] {scenePath}: no {(skeleton == null ? "skeleton" : $"clip named {clip}")}");
			return null;
		}

		int[] sourceSlots = CharacterModel.Slots(skeleton, scenePath);
		int[] targetSlots = CharacterModel.Slots(mannequin, "the mannequin");
		if (sourceSlots == null || targetSlots == null)
		{
			return null;
		}

		// Each skeleton in its own scene's space: both face +Z as imported, so the frame is shared
		// without the rig's turn.
		var retarget = new PoseRetarget(
			CharacterModel.Describe(skeleton, CharacterModel.Between(character, skeleton)), sourceSlots,
			CharacterModel.Describe(mannequin, CharacterModel.Between(model, mannequin)), targetSlots);

		// The mannequin on the ground as the character is on its own, its ground its scene's.
		retarget.StandOn(CharacterModel.Contacts(scenePath, character, skeleton, sourceSlots, CharacterModel.GlobalRests(skeleton)),
			CharacterModel.Contacts(HumanoidRig.ScenePath, model, mannequin, targetSlots, CharacterModel.GlobalRests(mannequin)));

		int count = skeleton.GetBoneCount();
		var rotationTrack = new int[count];
		var positionTrack = new int[count];
		Array.Fill(rotationTrack, -1);
		Array.Fill(positionTrack, -1);
		for (int t = 0; t < source.GetTrackCount(); t++)
		{
			string path = source.TrackGetPath(t).ToString();
			int colon = path.LastIndexOf(':');
			int bone = colon < 0 ? -1 : skeleton.FindBone(path[(colon + 1)..]);
			if (bone < 0)
			{
				continue;
			}

			Animation.TrackType type = source.TrackGetType(t);
			if (type == Animation.TrackType.Rotation3D)
			{
				rotationTrack[bone] = t;
			}
			else if (type == Animation.TrackType.Position3D)
			{
				positionTrack[bone] = t;
			}
		}

		var rotations = new Quaternion[count];
		var positions = new Vector3[count];
		Vector3 Pose(double time)
		{
			// A bone with no track holds its rest: the importer drops the tracks that never leave it.
			for (int b = 0; b < count; b++)
			{
				Transform3D rest = skeleton.GetBoneRest(b);
				rotations[b] = rotationTrack[b] >= 0
					? source.RotationTrackInterpolate(rotationTrack[b], time) : rest.Basis.GetRotationQuaternion();
				positions[b] = positionTrack[b] >= 0 ? source.PositionTrackInterpolate(positionTrack[b], time) : rest.Origin;
			}

			return positions[retarget.SourceHips];
		}

		float length = source.Length;
		float step = source.Step > 0f ? source.Step : 1f / 30f;
		Vector3 hipsAtStart = Pose(0.0);
		Vector3 start = retarget.SourceHipsPosition(rotations, hipsAtStart);
		Vector3 hipsAtEnd = Pose(length);
		Vector3 end = retarget.SourceHipsPosition(rotations, hipsAtEnd);

		string prefix = model.GetPathTo(mannequin).ToString();
		var made = new Animation { Length = length, Step = step, LoopMode = Animation.LoopModeEnum.Linear };
		var tracks = new int[retarget.PosedBones.Count];
		for (int i = 0; i < tracks.Length; i++)
		{
			tracks[i] = made.AddTrack(Animation.TrackType.Rotation3D);
			made.TrackSetPath(tracks[i], $"{prefix}:{mannequin.GetBoneName(retarget.PosedBones[i])}");
		}

		int hips = made.AddTrack(Animation.TrackType.Position3D);
		made.TrackSetPath(hips, $"{prefix}:{mannequin.GetBoneName(retarget.TargetHips)}");

		var posed = new Quaternion[mannequin.GetBoneCount()];
		int frames = Math.Max(1, Mathf.RoundToInt(length / step));
		for (int f = 0; f <= frames; f++)
		{
			float time = Math.Min(f * step, length);
			Vector3 at = Pose(time);
			Vector3 hipsAt = retarget.Transfer(rotations, at, posed, PoseRetarget.InPlaceShift(start, end, time, length), positions);
			for (int i = 0; i < tracks.Length; i++)
			{
				made.RotationTrackInsertKey(tracks[i], time, posed[retarget.PosedBones[i]]);
			}

			made.PositionTrackInsertKey(hips, time, hipsAt);
		}

		return made;
	}
}
