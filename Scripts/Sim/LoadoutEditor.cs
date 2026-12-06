using System;
using Godot;

namespace Gdpyr.Sim;

/// <summary>What the loadout screen is editing a kit for (docs/LOADOUT_V2.md §7.5, LR-D1).</summary>
public enum EditorMode : byte
{
	/// <summary>From the main menu: the kit kept in <c>user://loadouts.cfg</c>. Nothing is sent.</summary>
	SavedKit = 0,

	/// <summary>From the pause menu, <c>L</c> or the death screen: the next spawn's kit.</summary>
	NextSpawn = 1,

	/// <summary>Within a weapon locker's reach: taken now, through the locker's validator.</summary>
	TakeNow = 2,
}

/// <summary>The screen's tabs (LR-D1).</summary>
public enum EditorTab : byte
{
	Kit = 0,
	Primary = 1,
	Presets = 2,
}

/// <summary>What the screen has to do after an action, an answer or a tick's situation.</summary>
public enum EditorOutcome : byte
{
	/// <summary>Nothing changed: the action was disabled or asked for what already is.</summary>
	None = 0,

	/// <summary>The kit, the mode, the focus or the footer changed; draw it again.</summary>
	Edited,

	/// <summary>Write <see cref="LoadoutEditor.Kit"/> to the saved kit (saved-kit mode). The screen stays open.</summary>
	Save,

	/// <summary>Send the kit as the next spawn's, and close (next-spawn mode).</summary>
	SetNextSpawn,

	/// <summary>Send the kit to the locker and wait for <see cref="LoadoutEditor.Answer"/> (take-now mode).</summary>
	AskLocker,

	/// <summary>Write <see cref="LoadoutEditor.Presets"/> to the saved presets.</summary>
	PresetsChanged,

	Close,

	/// <summary>Ask for a new name for <see cref="LoadoutEditor.PresetFocus"/> (the Presets tab's <c>F2</c>).</summary>
	RenamePreset,
}

/// <summary>One thing a key or a button asks of the screen.</summary>
public enum EditorAction : byte
{
	None = 0,

	/// <summary>The mode's action: Save, Save for next spawn, or Take kit.</summary>
	Confirm,

	/// <summary>Back to the kit as the screen opened on it.</summary>
	Revert,

	/// <summary>The default kit (LR-D10).</summary>
	Default,
	Close,
	NextTab,

	// The rig (§7.2, D55): the focus moves over C1–C4 then W1–W6.
	FocusPrevious,
	FocusNext,
	PlacePrimary,
	PlacePistol,
	PlaceGrenade,
	EmptySlot,

	// The quick fills (D56).
	FillChest,
	DefaultRig,
	EmptyRig,

	// The bench (§7.3): Q / E step between parts, left / right between a part's options.
	PreviousPart,
	NextPart,
	PreviousOption,
	NextOption,

	/// <summary>
	/// The armour on the Kit tab (docs/ARMOUR_LAYERS.md §5): the next layer, light → medium →
	/// heavy → light. A click on a layer's segment chooses it outright.
	/// </summary>
	CycleArmour,

	// The Presets tab (LR-D24, #130): up / down move the focus over the four presets.
	PresetPrevious,
	PresetNext,

	/// <summary>The focused preset becomes the kit being edited.</summary>
	LoadPreset,

	/// <summary>The kit being edited is kept as the focused preset (Save as…).</summary>
	StorePreset,

	/// <summary>The focused preset goes back to the default kit and its default name.</summary>
	DeletePreset,
	RenamePreset,
}

/// <summary>A part of a build the bench offers a choice of (§7.3, §7.4).</summary>
public enum BuildPart : byte
{
	Platform = 0,
	Receiver,
	Barrel,
	Stock,
	Optic,
	Magazine,
	Tube,

	/// <summary>The mode a rifle's life starts in (LR-D26).</summary>
	FireMode,
}

/// <summary>What a tick of play says about whether the screen is still wanted, and in which mode.</summary>
public readonly struct EditorSituation
{
	public readonly bool Alive;
	public readonly bool GroundForce;
	public readonly bool AwaitingRole;
	public readonly bool RoundEnded;

	/// <summary>Flat distance to the nearest locker's footprint; infinite on a map without one.</summary>
	public readonly float LockerDistance;

	/// <summary>The side the player is on: a change closes the screen.</summary>
	public readonly byte Team;

	public EditorSituation(bool alive, bool groundForce, bool awaitingRole, bool roundEnded, float lockerDistance,
		byte team)
	{
		Alive = alive;
		GroundForce = groundForce;
		AwaitingRole = awaitingRole;
		RoundEnded = roundEnded;
		LockerDistance = lockerDistance;
		Team = team;
	}
}

/// <summary>An option on the bench, as its card is drawn (D25: shown disabled, with the reason).</summary>
public readonly struct OptionState
{
	public readonly string Name;
	public readonly bool Enabled;

	/// <summary>The option the build has now.</summary>
	public readonly bool Fitted;

	/// <summary>Why it is disabled, or what choosing it also does; empty for neither.</summary>
	public readonly string Note;

	public OptionState(string name, bool enabled, bool fitted, string note)
	{
		Name = name;
		Enabled = enabled;
		Fitted = fitted;
		Note = note ?? string.Empty;
	}
}

/// <summary>Whether an item dragged over a slot may be dropped there (§7.2), and which slots the drop fills.</summary>
public readonly struct SlotTarget
{
	public readonly bool Ok;

	/// <summary>Why the drop is refused, drawn in red over the slot; empty when it is ok.</summary>
	public readonly string Reason;

	/// <summary>The slots the item would fill: one, or a drum's chest pair.</summary>
	public readonly int First;
	public readonly int Last;

	public SlotTarget(bool ok, string reason, int first, int last)
	{
		Ok = ok;
		Reason = reason ?? string.Empty;
		First = first;
		Last = last;
	}

	public static SlotTarget Refused(string reason, int slot) => new(false, reason, slot, slot);
}

/// <summary>A round the screen shows expected hits to kill against (§7.1).</summary>
public readonly struct ReferenceRound
{
	public readonly string Name;
	public readonly float Damage;
	public readonly float Penetration;

	public ReferenceRound(string name, float damage, float penetration)
	{
		Name = name;
		Damage = damage;
		Penetration = penetration;
	}
}

/// <summary>The screen's read-outs for one kit (§7.1), every one from #113–#115's functions.</summary>
public readonly struct KitReadout
{
	public float WeightKg { get; init; }
	public float SpeedScale { get; init; }
	public float WalkSpeed { get; init; }

	/// <summary>The authored sprint × the weight line × the layer's sprint factor (docs/ARMOUR_LAYERS.md §4.1) [m/s].</summary>
	public float SprintSpeed { get; init; }
	public bool CanSlide { get; init; }

	/// <summary>
	/// How far a slide out of <see cref="SprintSpeed"/> carries [m] (docs/ARMOUR_LAYERS.md §4.2):
	/// the sprint × the layer's slide boost × the authored slide's seconds × the layer's slide
	/// length; 0 for a kit too heavy to slide.
	/// </summary>
	public float SlideMeters { get; init; }

	/// <summary>The armour layer, and how it lets the kit move (§4): its sprint and slide factors and its stamina drain.</summary>
	public Mobility Mobility { get; init; }

	/// <summary>Seconds of sprint a full stamina meter lasts at <see cref="Mobility.StaminaDrain"/> (§3).</summary>
	public float SprintSeconds { get; init; }

	/// <summary>Rounds the primary holds loaded: its magazine or tube; 0 for no primary.</summary>
	public int PrimaryLoaded { get; init; }
	public int PrimaryReserve { get; init; }
	public int PistolReserve { get; init; }
	public int Grenades { get; init; }

	/// <summary>The share of hits, over the spread, that land on a region with a piece over it.</summary>
	public float Coverage { get; init; }

	/// <summary>Expected hits to kill against each of the catalog's <see cref="EditorCatalog.Rounds"/>.</summary>
	public double[] HitsToKill { get; init; }
}

/// <summary>
/// The numbers the screen reads, handed in: the parts table, the default kit, the authored
/// movement speeds and the rounds hits-to-kill is shown against. Built from the same
/// catalog the simulation arms kits from, so the screen cannot disagree with a fight.
/// </summary>
public sealed class EditorCatalog
{
	public EditorCatalog(PrimaryParts parts, LoadoutSelection defaultKit, float walkSpeed, float sprintSpeed,
		float slideMinSpeed, ReferenceRound[] rounds, float[] spread = null, float slideSeconds = PlanSlideSeconds)
	{
		Parts = parts ?? throw new ArgumentNullException(nameof(parts));
		DefaultKit = Loadout.Sanitize(defaultKit, parts);
		ReferenceKg = Loadout.WeightKg(DefaultKit, parts);
		ReferenceEquipmentKg = Loadout.EquipmentKg(DefaultKit, parts);
		WalkSpeed = walkSpeed;
		SprintSpeed = sprintSpeed;
		SlideMinSpeed = slideMinSpeed;
		SlideSeconds = slideSeconds > 0f ? slideSeconds : PlanSlideSeconds;
		Rounds = rounds ?? Array.Empty<ReferenceRound>();
		Spread = spread ?? HitRegions.MeasuredSpread.ToArray();
	}

	/// <summary>The authored slide's length [s]: the scene's <c>sliding</c> animation, 5 s played at 4 (docs/ARMOUR_LAYERS.md §4.2).</summary>
	public const float PlanSlideSeconds = 1.25f;

	public PrimaryParts Parts { get; }
	public LoadoutSelection DefaultKit { get; }

	/// <summary>What the default kit weighs: the speed line's reference (LR-D19).</summary>
	public float ReferenceKg { get; }

	/// <summary>What the default kit's equipment weighs: the stamina drain's reference (docs/ARMOUR_LAYERS.md §3.2).</summary>
	public float ReferenceEquipmentKg { get; }
	public float WalkSpeed { get; }
	public float SprintSpeed { get; }

	/// <summary>A slide needs a sprint faster than this [m/s].</summary>
	public float SlideMinSpeed { get; }

	/// <summary>How long a slide lasts before the armour layer's <see cref="Mobility.SlideLength"/> [s].</summary>
	public float SlideSeconds { get; }
	public ReferenceRound[] Rounds { get; }
	public float[] Spread { get; }

	/// <summary>
	/// The plan's catalog (§4): <see cref="PrimaryParts.Plan"/>, <see cref="Loadout.DefaultKit"/>,
	/// walk 5 and sprint 8 m/s, a slide above 6 m/s, and hits to kill against the four rifle
	/// receivers' rounds.
	/// </summary>
	public static EditorCatalog Plan(PrimaryParts parts = null)
	{
		parts ??= PrimaryParts.Plan;
		var rounds = new ReferenceRound[parts.RifleReceivers.Length];
		for (int i = 0; i < rounds.Length; i++)
		{
			ReceiverPart receiver = parts.RifleReceivers[i];
			rounds[i] = new ReferenceRound(receiver.Label, receiver.Damage, receiver.Penetration);
		}

		return new EditorCatalog(parts, Loadout.DefaultKit, 5f, 8f, 6f, rounds);
	}
}

/// <summary>
/// The loadout screen's model (docs/LOADOUT_V2.md §7, LR-D1, LR-D12, LR-D23, #118): the kit
/// being edited, the mode and the tab, the bench's part choices with a hover preview, the
/// rig's drag targets, placing, swapping, emptying, quick fills and keyboard focus, the
/// footer's messages, and the read-outs. The screen — <c>Scripts/Ui/LoadoutScreen.cs</c>,
/// #126 — draws this and nothing else; every rule is a question <c>dotnet test</c> answers
/// without a window.
///
/// The kit it holds is always one the validator accepts: every edit goes through
/// <see cref="Loadout.Sanitize(LoadoutSelection, PrimaryParts)"/>, and a build change
/// converts the rig (<see cref="Rig.Convert"/>), so <see cref="PrimaryBuild.IsValid"/> and
/// <see cref="Rig.Fits"/> hold after every action.
///
/// It replaced <c>LoadoutDraft</c>, and the screen replaced the v1 panel that drew it (#126).
/// The presets' names, the preset the kit came from and the Presets tab's focus are here
/// too (#130), as is every key the screen has (D55): the widgets only draw and forward.
/// </summary>
public sealed class LoadoutEditor
{
	public const int PresetCount = 4;

	/// <summary>The longest name a preset keeps (D59): it has to fit the header's picker.</summary>
	public const int PresetNameLength = 24;

	private static readonly BuildPart[] RifleParts =
	{
		BuildPart.Platform, BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Optic,
		BuildPart.Magazine, BuildPart.FireMode,
	};

	private static readonly BuildPart[] PumpParts =
	{
		BuildPart.Platform, BuildPart.Receiver, BuildPart.Barrel, BuildPart.Stock, BuildPart.Tube,
	};

	private static readonly BuildPart[] NoParts = { BuildPart.Platform };

	private readonly EditorCatalog _catalog;
	private readonly LoadoutSelection[] _presets = new LoadoutSelection[PresetCount];
	private readonly string[] _presetNames = new string[PresetCount];
	private byte _team;

	public LoadoutEditor(EditorCatalog catalog)
	{
		_catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
		Kit = catalog.DefaultKit;
		Opened = Kit;
		for (int i = 0; i < PresetCount; i++)
		{
			_presets[i] = Kit;
			_presetNames[i] = DefaultPresetName(i);
		}
	}

	/// <summary>What an unnamed or deleted preset is called: <c>Preset 1</c> to <c>Preset 4</c>.</summary>
	public static string DefaultPresetName(int index) => $"Preset {index + 1}";

	/// <summary>
	/// A name as a preset keeps it: printable characters only, trimmed, at most
	/// <see cref="PresetNameLength"/> long; empty for one with nothing printable left.
	/// </summary>
	public static string CleanPresetName(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return string.Empty;
		}

		var kept = new System.Text.StringBuilder(Math.Min(name.Length, PresetNameLength));
		foreach (char c in name)
		{
			if (!char.IsControl(c) && !char.IsSurrogate(c))
			{
				kept.Append(c);
			}
		}

		string clean = kept.ToString().Trim();
		return clean.Length <= PresetNameLength ? clean : clean[..PresetNameLength].TrimEnd();
	}

	public EditorCatalog Catalog => _catalog;

	public bool IsOpen { get; private set; }

	public EditorMode Mode { get; private set; }

	public EditorTab Tab { get; private set; }

	/// <summary>The kit being edited: always valid.</summary>
	public LoadoutSelection Kit { get; private set; }

	/// <summary>The kit as the screen opened on it: what <see cref="EditorAction.Revert"/> goes back to and the stats compare against (D58).</summary>
	public LoadoutSelection Opened { get; private set; }

	/// <summary>A take-now kit has been sent and its answer has not come back.</summary>
	public bool Awaiting { get; private set; }

	public KitRefusal LastRefusal { get; private set; }

	/// <summary>The footer's last message: a conversion, a refusal, a mode change. Empty for none.</summary>
	public string Message { get; private set; } = string.Empty;

	/// <summary>The rig slot the keyboard acts on, C1 (0) to W6 (9).</summary>
	public int Focus { get; private set; }

	private BuildPart _focusedPart = BuildPart.Receiver;

	/// <summary>The bench's part the keyboard acts on: always one the build's platform has.</summary>
	public BuildPart FocusedPart
	{
		get => PartIndex(_focusedPart) >= 0 ? _focusedPart : Parts[Math.Min(1, Parts.Length - 1)];
		private set => _focusedPart = value;
	}

	/// <summary>The kit with the option under the pointer chosen, while one is hovered (§7.4: <c>→ 216</c>).</summary>
	public LoadoutSelection? Preview { get; private set; }

	/// <summary>The four named presets (LR-D24), each a valid kit.</summary>
	public ReadOnlySpan<LoadoutSelection> Presets => _presets;

	/// <summary>The presets' names, in <see cref="Presets"/>' order: never empty.</summary>
	public ReadOnlySpan<string> PresetNames => _presetNames;

	/// <summary>The preset row the Presets tab's keys act on.</summary>
	public int PresetFocus { get; private set; }

	/// <summary>
	/// The preset the kit came from or was last kept as, for the header's picker
	/// (<c>PRESET Rifleman · edited</c>); -1 for none.
	/// </summary>
	public int ActivePreset { get; private set; } = -1;

	/// <summary>The kit came from <see cref="ActivePreset"/> and has been changed since.</summary>
	public bool PresetEdited => ActivePreset >= 0 && _presets[ActivePreset] != Kit;

	// ---- opening, closing and the mode ----------------------------------------------

	/// <summary>
	/// Opens on <paramref name="kit"/> — the saved kit, the next spawn's, or what the player
	/// carries — trimmed to one the rules allow, for a player on <paramref name="team"/>.
	/// </summary>
	public void Open(EditorMode mode, LoadoutSelection kit, byte team = 0)
	{
		IsOpen = true;
		Mode = mode;
		Tab = EditorTab.Kit;
		Kit = Sane(kit);
		Opened = Kit;
		_team = team;
		Awaiting = false;
		LastRefusal = KitRefusal.None;
		Message = string.Empty;
		Focus = Rig.C1;
		FocusedPart = BuildPart.Receiver;
		Preview = null;
		ActivePreset = MatchingPreset(Kit);
	}

	public void Close()
	{
		IsOpen = false;
		Awaiting = false;
		Preview = null;
	}

	/// <summary>
	/// Replaces the presets, as read from the saved file; each is trimmed to a valid kit, and
	/// a name left out or with nothing printable in it is the slot's default.
	/// </summary>
	public void LoadPresets(ReadOnlySpan<LoadoutSelection> presets, ReadOnlySpan<string> names = default)
	{
		for (int i = 0; i < PresetCount; i++)
		{
			_presets[i] = i < presets.Length ? Sane(presets[i]) : _catalog.DefaultKit;
			string name = i < names.Length ? CleanPresetName(names[i]) : string.Empty;
			_presetNames[i] = name.Length > 0 ? name : DefaultPresetName(i);
		}

		ActivePreset = IsOpen ? MatchingPreset(Kit) : -1;
	}

	/// <summary>Renames preset <paramref name="index"/>; an empty name gives it back its default.</summary>
	public EditorOutcome RenamePreset(int index, string name)
	{
		if ((uint)index >= PresetCount)
		{
			return EditorOutcome.None;
		}

		string clean = CleanPresetName(name);
		if (clean.Length == 0)
		{
			clean = DefaultPresetName(index);
		}

		if (clean == _presetNames[index])
		{
			return EditorOutcome.None;
		}

		_presetNames[index] = clean;
		Message = $"preset {index + 1} is {clean}";
		return EditorOutcome.PresetsChanged;
	}

	/// <summary>Puts preset <paramref name="index"/> back to the default kit and its default name.</summary>
	public EditorOutcome DeletePreset(int index)
	{
		if (!IsOpen || (uint)index >= PresetCount
			|| (_presets[index] == _catalog.DefaultKit && _presetNames[index] == DefaultPresetName(index)))
		{
			return EditorOutcome.None;
		}

		string was = _presetNames[index];
		_presets[index] = _catalog.DefaultKit;
		_presetNames[index] = DefaultPresetName(index);
		if (ActivePreset == index)
		{
			ActivePreset = -1;
		}

		Message = $"{was} deleted";
		return EditorOutcome.PresetsChanged;
	}

	/// <summary>A click on a preset's row: the Presets tab's keys act on it.</summary>
	public EditorOutcome FocusPreset(int index)
	{
		if (!IsOpen || (uint)index >= PresetCount || index == PresetFocus)
		{
			return EditorOutcome.None;
		}

		PresetFocus = index;
		return EditorOutcome.Edited;
	}

	private int MatchingPreset(in LoadoutSelection kit)
	{
		for (int i = 0; i < PresetCount; i++)
		{
			if (_presets[i] == kit)
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>
	/// What a tick of play does to the open screen (§7.5, LR-D23, D51): the side changing,
	/// the round ending, the role menu or a strategist's chair closes it; in take-now mode,
	/// death closes it and leaving the locker's reach switches it to next-spawn, keeping the
	/// edits; in next-spawn mode, a living player in reach switches it to take-now. The
	/// saved kit is edited outside a game and is never moved.
	/// </summary>
	public EditorOutcome Refresh(in EditorSituation situation)
	{
		if (!IsOpen || Mode == EditorMode.SavedKit)
		{
			return EditorOutcome.None;
		}

		if (!situation.GroundForce || situation.AwaitingRole || situation.RoundEnded || situation.Team != _team)
		{
			Close();
			return EditorOutcome.Close;
		}

		bool inReach = situation.Alive && LockerSupply.InReach(situation.LockerDistance);
		if (Mode == EditorMode.TakeNow)
		{
			if (!situation.Alive)
			{
				Close();
				return EditorOutcome.Close;
			}

			if (!inReach)
			{
				Mode = EditorMode.NextSpawn;
				Awaiting = false;
				LastRefusal = KitRefusal.None;
				Message = "out of the locker's reach: the kit is for the next spawn";
				return EditorOutcome.Edited;
			}

			return EditorOutcome.None;
		}

		if (inReach)
		{
			Mode = EditorMode.TakeNow;
			Message = "at a locker: the kit can be taken now";
			return EditorOutcome.Edited;
		}

		return EditorOutcome.None;
	}

	/// <summary>
	/// The locker's answer to a take-now kit: taken closes the screen; a refusal goes in the
	/// footer and the screen stays, the kit as it was. An answer nothing is waiting for is ignored.
	/// </summary>
	public EditorOutcome Answer(KitRefusal refusal)
	{
		if (!IsOpen || !Awaiting)
		{
			return EditorOutcome.None;
		}

		Awaiting = false;
		if (refusal == KitRefusal.None)
		{
			Close();
			return EditorOutcome.Close;
		}

		LastRefusal = refusal;
		Message = $"refused ({KitRequest.CodeOf(refusal)}): {Explain(refusal)}";
		return EditorOutcome.Edited;
	}

	// ---- keys and actions ---------------------------------------------------------------

	/// <summary>
	/// The screen's keys (D55): on the Kit tab arrows move the rig's focus, <c>1</c> / <c>2</c> /
	/// <c>3</c> put a primary magazine, a pistol magazine or a grenade in it, <c>Del</c>
	/// empties it, <c>F</c> fills the chest, <c>R</c> is the default rig and <c>X</c> empties
	/// it; <c>H</c> and <c>V</c> step the helmet and the vest and <c>N</c>, <c>A</c>, <c>G</c>,
	/// <c>T</c> put the neck, arm, groin and thigh pieces on or off. On the Primary tab
	/// <c>Q</c> / <c>E</c> step between parts and the arrows between options. On the Presets
	/// tab the arrows move between presets, Space loads one, <c>S</c> keeps the kit as it,
	/// <c>F2</c> renames it and <c>Del</c> deletes it. Everywhere, Enter is the mode's action,
	/// Backspace reverts, <c>D</c> is the default kit, Tab the next tab and Escape closes.
	/// </summary>
	public EditorAction ActionOf(Key key)
	{
		switch (key)
		{
			case Key.Enter or Key.KpEnter: return EditorAction.Confirm;
			case Key.Backspace: return EditorAction.Revert;
			case Key.D: return EditorAction.Default;
			case Key.Escape: return EditorAction.Close;
			case Key.Tab: return EditorAction.NextTab;
		}

		if (Tab == EditorTab.Primary)
		{
			return key switch
			{
				Key.Q => EditorAction.PreviousPart,
				Key.E => EditorAction.NextPart,
				Key.Left or Key.Up => EditorAction.PreviousOption,
				Key.Right or Key.Down => EditorAction.NextOption,
				_ => EditorAction.None,
			};
		}

		if (Tab == EditorTab.Kit)
		{
			return key switch
			{
				Key.Left or Key.Up => EditorAction.FocusPrevious,
				Key.Right or Key.Down => EditorAction.FocusNext,
				Key.Key1 or Key.Kp1 => EditorAction.PlacePrimary,
				Key.Key2 or Key.Kp2 => EditorAction.PlacePistol,
				Key.Key3 or Key.Kp3 => EditorAction.PlaceGrenade,
				Key.Delete => EditorAction.EmptySlot,
				Key.F => EditorAction.FillChest,
				Key.R => EditorAction.DefaultRig,
				Key.X => EditorAction.EmptyRig,
				Key.V => EditorAction.CycleArmour,
				_ => EditorAction.None,
			};
		}

		return key switch
		{
			Key.Up or Key.Left => EditorAction.PresetPrevious,
			Key.Down or Key.Right => EditorAction.PresetNext,
			Key.Space => EditorAction.LoadPreset,
			Key.S => EditorAction.StorePreset,
			Key.F2 => EditorAction.RenamePreset,
			Key.Delete => EditorAction.DeletePreset,
			_ => EditorAction.None,
		};
	}

	/// <summary>The layer after <paramref name="layer"/>: light, medium, heavy, light.</summary>
	public static BodyArmourTier NextLayer(BodyArmourTier layer) =>
		ArmourLayers.All[(ArmourLayers.IndexOf(layer) + 1) % ArmourLayers.All.Length];

	/// <summary>Whether an action would do anything now: what the screen greys out.</summary>
	public bool IsEnabled(EditorAction action)
	{
		if (!IsOpen)
		{
			return false;
		}

		LoadoutSelection kit = Kit;
		return action switch
		{
			EditorAction.Confirm => !Awaiting,
			EditorAction.Revert => kit != Opened,
			EditorAction.Default => kit != _catalog.DefaultKit,
			EditorAction.Close or EditorAction.NextTab => true,
			EditorAction.FocusPrevious => Focus > 0,
			EditorAction.FocusNext => Focus < Rig.Slots - 1,
			EditorAction.PlacePrimary => Placed(RigItem.Primary, Focus) is { } primary && primary != kit.Rig,
			EditorAction.PlacePistol => Placed(RigItem.Pistol, Focus) is { } pistol && pistol != kit.Rig,
			EditorAction.PlaceGrenade => Placed(RigItem.Grenade, Focus) is { } grenade && grenade != kit.Rig,
			EditorAction.EmptySlot => kit.Rig[Focus] != RigItem.Empty,
			EditorAction.FillChest => ChestFull(kit) != kit.Rig && kit.Build.HasPrimary,
			EditorAction.DefaultRig => Converted(Rig.Default, out _) != kit.Rig,
			EditorAction.EmptyRig => kit.Rig != Rig.Empty,
			EditorAction.PreviousPart => PartIndex(FocusedPart) > 0,
			EditorAction.NextPart => PartIndex(FocusedPart) < Parts.Length - 1,
			EditorAction.PreviousOption => StepOption(-1) >= 0,
			EditorAction.NextOption => StepOption(+1) >= 0,
			EditorAction.CycleArmour => true,
			EditorAction.PresetPrevious => PresetFocus > 0,
			EditorAction.PresetNext => PresetFocus < PresetCount - 1,
			EditorAction.LoadPreset => _presets[PresetFocus] != kit,
			EditorAction.StorePreset => _presets[PresetFocus] != kit,
			EditorAction.DeletePreset => _presets[PresetFocus] != _catalog.DefaultKit
				|| _presetNames[PresetFocus] != DefaultPresetName(PresetFocus),
			EditorAction.RenamePreset => true,
			_ => false,
		};
	}

	/// <summary>Does what a key or a button asks, if it is enabled, and says what the screen has to do next.</summary>
	public EditorOutcome Apply(EditorAction action)
	{
		if (!IsEnabled(action))
		{
			return EditorOutcome.None;
		}

		switch (action)
		{
			case EditorAction.Confirm:
				return Confirm();
			case EditorAction.Revert:
				return Edit(Opened, "back to the kit as it was");
			case EditorAction.Default:
				return Edit(_catalog.DefaultKit, "the default kit");
			case EditorAction.Close:
				Close();
				return EditorOutcome.Close;
			case EditorAction.NextTab:
				return SelectTab((EditorTab)(((int)Tab + 1) % 3));
			case EditorAction.FocusPrevious:
				Focus--;
				return EditorOutcome.Edited;
			case EditorAction.FocusNext:
				Focus++;
				return EditorOutcome.Edited;
			case EditorAction.PlacePrimary:
				return Place(RigItem.Primary, Focus);
			case EditorAction.PlacePistol:
				return Place(RigItem.Pistol, Focus);
			case EditorAction.PlaceGrenade:
				return Place(RigItem.Grenade, Focus);
			case EditorAction.EmptySlot:
				return EmptySlot(Focus);
			case EditorAction.FillChest:
				return EditRig(ChestFull(Kit), "chest full of magazines");
			case EditorAction.DefaultRig:
			{
				Rig rig = Converted(Rig.Default, out int emptied);
				return EditRig(rig, emptied > 0 ? $"default rig; {Removed(emptied, Kit.Build)}" : "default rig");
			}

			case EditorAction.EmptyRig:
				return EditRig(Rig.Empty, "rig emptied");
			case EditorAction.PreviousPart:
				FocusedPart = Parts[PartIndex(FocusedPart) - 1];
				return EditorOutcome.Edited;
			case EditorAction.NextPart:
				FocusedPart = Parts[PartIndex(FocusedPart) + 1];
				return EditorOutcome.Edited;
			case EditorAction.PreviousOption:
				return Choose(FocusedPart, StepOption(-1));
			case EditorAction.NextOption:
				return Choose(FocusedPart, StepOption(+1));
			case EditorAction.CycleArmour:
				return ChooseArmour(NextLayer(ArmourLayers.LayerOf(Kit)));
			case EditorAction.PresetPrevious:
				PresetFocus--;
				return EditorOutcome.Edited;
			case EditorAction.PresetNext:
				PresetFocus++;
				return EditorOutcome.Edited;
			case EditorAction.LoadPreset:
				return UsePreset(PresetFocus);
			case EditorAction.StorePreset:
				return StorePreset(PresetFocus);
			case EditorAction.DeletePreset:
				return DeletePreset(PresetFocus);
			case EditorAction.RenamePreset:
				return EditorOutcome.RenamePreset;
		}

		return EditorOutcome.None;
	}

	public EditorOutcome SelectTab(EditorTab tab)
	{
		if (!IsOpen || tab > EditorTab.Presets || tab == Tab)
		{
			return EditorOutcome.None;
		}

		Tab = tab;
		Preview = null;
		return EditorOutcome.Edited;
	}

	/// <summary>A click on a rig slot: the keyboard's focus follows the pointer.</summary>
	public EditorOutcome FocusSlot(int slot)
	{
		if (!IsOpen || (uint)slot >= Rig.Slots || slot == Focus)
		{
			return EditorOutcome.None;
		}

		Focus = slot;
		return EditorOutcome.Edited;
	}

	/// <summary>The label of the mode's action: Save, Save for next spawn, Take kit.</summary>
	public string ConfirmLabel => Mode switch
	{
		EditorMode.SavedKit => "Save",
		EditorMode.NextSpawn => "Save for next spawn",
		_ => "Take kit",
	};

	public string Title => Mode switch
	{
		EditorMode.SavedKit => "LOADOUT",
		EditorMode.NextSpawn => "LOADOUT · NEXT SPAWN",
		_ => "LOADOUT · WEAPON LOCKER",
	};

	// ---- armour (docs/ARMOUR_LAYERS.md §5) ---------------------------------------------

	/// <summary>Whether <paramref name="layer"/> is a layer the kit is not already wearing.</summary>
	public bool CanChooseArmour(BodyArmourTier layer) =>
		IsOpen && ArmourLayers.IsLayer(layer) && layer != ArmourLayers.LayerOf(Kit);

	/// <summary>The kit wearing <paramref name="layer"/>: its helmet, vest and modules, all at once.</summary>
	public EditorOutcome ChooseArmour(BodyArmourTier layer)
	{
		if (!CanChooseArmour(layer))
		{
			return EditorOutcome.None;
		}

		return Edit(ArmourLayers.Wear(Kit, layer), $"{ArmourLayers.NameOf(layer)} armour");
	}

	/// <summary>
	/// The pointer over a layer: the read-outs preview the kit wearing it, as they do a part on
	/// the bench (<see cref="Hover(BuildPart, int)"/>). The layer the kit wears previews nothing.
	/// </summary>
	public EditorOutcome HoverArmour(BodyArmourTier layer)
	{
		if (!CanChooseArmour(layer))
		{
			return ClearHover();
		}

		LoadoutSelection preview = ArmourLayers.Wear(Kit, layer);
		if (Preview is { } shown && shown == preview)
		{
			return EditorOutcome.None;
		}

		Preview = preview;
		return EditorOutcome.Edited;
	}

	// ---- the bench (§7.3, §7.4) --------------------------------------------------------

	/// <summary>The parts the bench shows for the build's platform, in the order Q / E step through them.</summary>
	public ReadOnlySpan<BuildPart> Parts => Kit.Build.Platform switch
	{
		Platform.Rifle => RifleParts,
		Platform.Pump => PumpParts,
		_ => NoParts,
	};

	/// <summary>How many options <paramref name="part"/> has for the build's platform; 0 for a part it does not use.</summary>
	public int OptionCount(BuildPart part)
	{
		PrimaryParts parts = _catalog.Parts;
		Platform platform = Kit.Build.Platform;
		return part switch
		{
			BuildPart.Platform => 3,
			BuildPart.Receiver when platform == Platform.Rifle => parts.RifleReceivers.Length,
			BuildPart.Receiver when platform == Platform.Pump => parts.PumpReceivers.Length,
			BuildPart.Barrel when platform != Platform.None => parts.Barrels(platform).Length,
			BuildPart.Stock when platform != Platform.None => parts.Stocks(platform).Length,
			BuildPart.Optic when platform == Platform.Rifle => parts.Optics.Length,
			BuildPart.Magazine when platform == Platform.Rifle => parts.MagazineNames.Length,
			BuildPart.Tube when platform == Platform.Pump => parts.TubeNames.Length,
			BuildPart.FireMode when platform == Platform.Rifle => 2,
			_ => 0,
		};
	}

	/// <summary>
	/// An option's card (D25): its name; disabled with the reason when the build cannot take
	/// it — <c>short tube only</c>, <c>no drum for this receiver</c> — or when it is fitted;
	/// and what choosing it also does, such as a compact pump barrel fitting the short tube.
	/// </summary>
	public OptionState Option(BuildPart part, int index)
	{
		if (!IsOpen || index < 0 || index >= OptionCount(part))
		{
			return new OptionState(string.Empty, false, false, string.Empty);
		}

		PrimaryBuild build = Kit.Build;
		string name = OptionName(part, index);
		bool fitted = Current(part) == index;
		if (fitted)
		{
			return new OptionState(name, false, true, "fitted");
		}

		PrimaryBuild with = With(build, part, index);
		BuildFault fault = PrimaryBuild.Check(with, _catalog.Parts);
		switch (fault)
		{
			case BuildFault.ShortTubeOnly:
				return new OptionState(name, false, false, "short tube only");
			case BuildFault.UnknownMagazine:
				return new OptionState(name, false, false, $"no {_catalog.Parts.MagazineNames[index]} for this receiver");
		}

		if (part == BuildPart.Barrel && build.Platform == Platform.Pump && index == PrimaryBuild.BarrelCompact
			&& build.Tube != PrimaryBuild.TubeShort)
		{
			return new OptionState(name, true, false, "short tube only: fits the short tube");
		}

		return new OptionState(name, fault == BuildFault.None, false, string.Empty);
	}

	/// <summary>
	/// Chooses an option. The build is trimmed to a valid one (a compact pump barrel takes the
	/// short tube), the rig's spares are converted to the new build's (LR-D12), and the footer
	/// says what changed with it.
	/// </summary>
	public EditorOutcome Choose(BuildPart part, int index)
	{
		if (!Option(part, index).Enabled)
		{
			return EditorOutcome.None;
		}

		Preview = null;
		return ChangeBuild(With(Kit.Build, part, index));
	}

	/// <summary>
	/// A whole build at once — the bench's build picker (§7.3) — trimmed to a valid one, the
	/// rig's spares converted as a part's change converts them (LR-D12).
	/// </summary>
	public EditorOutcome ChooseBuild(in PrimaryBuild build)
	{
		if (!IsOpen)
		{
			return EditorOutcome.None;
		}

		Preview = null;
		return ChangeBuild(build);
	}

	/// <summary>The pointer over an option: the read-outs preview the kit with it chosen.</summary>
	public EditorOutcome Hover(BuildPart part, int index)
	{
		if (!Option(part, index).Enabled)
		{
			return ClearHover();
		}

		LoadoutSelection preview = Kit;
		preview.Build = PrimaryBuild.Sanitize(With(Kit.Build, part, index), _catalog.Parts);
		preview.Rig = Rig.Convert(Kit.Rig, Kit.Build, preview.Build, out _);
		if (Preview is { } shown && shown == preview)
		{
			return EditorOutcome.None;
		}

		Preview = preview;
		return EditorOutcome.Edited;
	}

	public EditorOutcome ClearHover()
	{
		if (Preview == null)
		{
			return EditorOutcome.None;
		}

		Preview = null;
		return EditorOutcome.Edited;
	}

	/// <summary>The option index <paramref name="part"/> has in the build, or -1 for a part the platform does not use.</summary>
	public int Current(BuildPart part)
	{
		PrimaryBuild build = Kit.Build;
		Platform platform = build.Platform;
		return part switch
		{
			BuildPart.Platform => (int)platform,
			_ when OptionCount(part) == 0 => -1,
			BuildPart.Receiver => build.Receiver,
			BuildPart.Barrel => build.Barrel,
			BuildPart.Stock => build.Stock,
			BuildPart.Optic => build.Optic,
			BuildPart.Magazine => build.Magazine,
			BuildPart.Tube => build.Tube,
			BuildPart.FireMode => build.StartMode == FireMode.Semi ? 0 : 1,
			_ => -1,
		};
	}

	// ---- the rig (§7.2) ----------------------------------------------------------------

	/// <summary>
	/// Whether <paramref name="item"/> dragged over <paramref name="slot"/> may be dropped there,
	/// and which slots it fills (§7.2): a primary spare needs a primary; a drum targets its
	/// chest pair as one and refuses the cummerbund; a fifth grenade is refused. A full slot is
	/// a target: the drop swaps, its item returning to the tray.
	/// </summary>
	public SlotTarget Target(RigItem item, int slot)
	{
		if (!IsOpen || (uint)slot >= Rig.Slots || item == RigItem.Empty)
		{
			return SlotTarget.Refused(string.Empty, slot);
		}

		LoadoutSelection kit = Kit;
		if (item == RigItem.Primary && !kit.Build.HasPrimary)
		{
			return SlotTarget.Refused("no primary: no spares to carry", slot);
		}

		if (item == RigItem.Primary && kit.Build.HasDrum)
		{
			if (!Rig.IsChest(slot))
			{
				return SlotTarget.Refused("drums go in chest pairs", slot);
			}

			int first = slot & ~1;
			return new SlotTarget(true, string.Empty, first, first + 1);
		}

		if (item == RigItem.Grenade && kit.Rig[slot] != RigItem.Grenade
			&& kit.Rig.Count(RigItem.Grenade) >= Rig.MaxGrenades)
		{
			return SlotTarget.Refused($"{Rig.MaxGrenades} grenades at most", slot);
		}

		return new SlotTarget(true, string.Empty, slot, slot);
	}

	/// <summary>
	/// Drops <paramref name="item"/> from the tray on <paramref name="slot"/>. What was there
	/// returns to the tray — both items of a chest pair under a drum (D26), and the whole of a
	/// drum one of whose slots is dropped on — and the footer says so.
	/// </summary>
	public EditorOutcome Place(RigItem item, int slot)
	{
		Rig? placed = Placed(item, slot);
		if (placed is not { } rig || rig == Kit.Rig)
		{
			if (placed == null && IsOpen && (uint)slot < Rig.Slots && item != RigItem.Empty)
			{
				Message = $"{Rig.SlotName(slot)}: {Target(item, slot).Reason}";
				return EditorOutcome.Edited;
			}

			return EditorOutcome.None;
		}

		string displaced = Displaced(Kit.Rig, rig);
		return EditRig(rig, displaced.Length > 0 ? $"{displaced} returned to the tray" : null);
	}

	/// <summary>
	/// Drags the item in <paramref name="from"/> to <paramref name="to"/>: it leaves its slot,
	/// and what was in the target returns to the tray (§7.2). A drum moves pair to pair.
	/// </summary>
	public EditorOutcome Move(int from, int to)
	{
		if (!IsOpen || (uint)from >= Rig.Slots || (uint)to >= Rig.Slots || from == to)
		{
			return EditorOutcome.None;
		}

		RigItem item = Kit.Rig[from];
		if (item == RigItem.Empty)
		{
			return EditorOutcome.None;
		}

		bool drum = item == RigItem.Primary && Kit.Build.HasDrum;
		if (drum && (from & ~1) == (to & ~1))
		{
			return EditorOutcome.None;
		}

		Rig lifted = Emptied(Kit.Rig, from);
		Rig? placed = Placed(item, to, lifted);
		if (placed is not { } rig)
		{
			Message = $"{Rig.SlotName(to)}: {Target(item, to).Reason}";
			return EditorOutcome.Edited;
		}

		string displaced = Displaced(lifted, rig);
		return EditRig(rig, displaced.Length > 0 ? $"{displaced} returned to the tray" : null);
	}

	/// <summary>
	/// An item from the tray dragged over <paramref name="slot"/> (§7.2): the read-outs preview
	/// the kit it would leave — the footer's <c>load 17.7 → 18.2 kg</c>. A refused target
	/// previews nothing.
	/// </summary>
	public EditorOutcome HoverPlace(RigItem item, int slot) => ShowPreview(Placed(item, slot));

	/// <summary>The item in <paramref name="from"/> dragged over <paramref name="to"/>: its preview, as <see cref="HoverPlace"/>.</summary>
	public EditorOutcome HoverMove(int from, int to)
	{
		if (!IsOpen || (uint)from >= Rig.Slots || (uint)to >= Rig.Slots || Kit.Rig[from] == RigItem.Empty)
		{
			return ClearHover();
		}

		return ShowPreview(Placed(Kit.Rig[from], to, Emptied(Kit.Rig, from)));
	}

	private EditorOutcome ShowPreview(Rig? rig)
	{
		if (rig is not { } placed)
		{
			return ClearHover();
		}

		LoadoutSelection preview = Kit;
		preview.Rig = placed;
		preview = Sane(preview);
		if (Preview is { } shown && shown == preview)
		{
			return EditorOutcome.None;
		}

		Preview = preview;
		return EditorOutcome.Edited;
	}

	/// <summary>
	/// Whether the tray's card for <paramref name="item"/> can be dragged (§7.2), and why not:
	/// a primary's spares with no primary; a drum once two drums take both chest pairs; a
	/// grenade once four are on the rig.
	/// </summary>
	public bool TrayAvailable(RigItem item, out string reason)
	{
		LoadoutSelection kit = Kit;
		reason = string.Empty;
		switch (item)
		{
			case RigItem.Primary when !kit.Build.HasPrimary:
				reason = "no primary";
				return false;
			case RigItem.Primary when kit.Build.HasDrum && Rig.Counts(kit.Rig, kit.Build).Primary >= Rig.MaxDrums:
				reason = $"{Rig.MaxDrums} drums at most";
				return false;
			case RigItem.Grenade when kit.Rig.Count(RigItem.Grenade) >= Rig.MaxGrenades:
				reason = $"{Rig.MaxGrenades} grenades at most";
				return false;
			case RigItem.Empty:
				return false;
			default:
				return IsOpen;
		}
	}

	/// <summary>What an item is called on the tray and in the footer: <c>magazine</c>, <c>drum</c>, <c>shell carrier</c>, <c>pistol magazine</c>, <c>grenade</c>.</summary>
	public static string ItemNameOf(RigItem item, in PrimaryBuild build) => ItemName(item, build);

	/// <summary>Right-click or <c>Del</c>: the slot's item — a drum's both slots — returns to the tray.</summary>
	public EditorOutcome EmptySlot(int slot)
	{
		if (!IsOpen || (uint)slot >= Rig.Slots || Kit.Rig[slot] == RigItem.Empty)
		{
			return EditorOutcome.None;
		}

		return EditRig(Emptied(Kit.Rig, slot), null);
	}

	// ---- presets (LR-D24) --------------------------------------------------------------

	/// <summary>Loads preset <paramref name="index"/> into the kit being edited.</summary>
	public EditorOutcome UsePreset(int index)
	{
		if (!IsOpen || (uint)index >= PresetCount)
		{
			return EditorOutcome.None;
		}

		EditorOutcome outcome = Edit(_presets[index], _presetNames[index]);
		if (outcome != EditorOutcome.None || ActivePreset != index)
		{
			ActivePreset = index;
			PresetFocus = index;
			return EditorOutcome.Edited;
		}

		return EditorOutcome.None;
	}

	/// <summary>
	/// Stores the kit being edited as preset <paramref name="index"/> (Save as…), renamed to
	/// <paramref name="name"/> when one is given; it is then the header's preset.
	/// </summary>
	public EditorOutcome StorePreset(int index, string name = null)
	{
		if (!IsOpen || (uint)index >= PresetCount)
		{
			return EditorOutcome.None;
		}

		string clean = CleanPresetName(name);
		bool renamed = clean.Length > 0 && clean != _presetNames[index];
		if (_presets[index] == Kit && !renamed)
		{
			return EditorOutcome.None;
		}

		_presets[index] = Kit;
		if (renamed)
		{
			_presetNames[index] = clean;
		}

		ActivePreset = index;
		PresetFocus = index;
		Message = $"kept as {_presetNames[index]}";
		return EditorOutcome.PresetsChanged;
	}

	// ---- read-outs (§7.1) ----------------------------------------------------------------

	/// <summary>The kit being edited's read-outs.</summary>
	public KitReadout Readout => ReadoutOf(Kit);

	/// <summary>The kit as it opened, which each figure is compared against (D58).</summary>
	public KitReadout OpenedReadout => ReadoutOf(Opened);

	/// <summary>The read-outs of the hovered option, or of the kit when nothing is hovered.</summary>
	public KitReadout PreviewReadout => ReadoutOf(Preview ?? Kit);

	public PrimaryStats PrimaryStats => PrimaryBuild.Stats(Kit.Build, _catalog.Parts);

	/// <summary>Weight, speed, slide, stamina, ammunition and expected hits to kill for <paramref name="kit"/>.</summary>
	public KitReadout ReadoutOf(in LoadoutSelection kit)
	{
		PrimaryParts parts = _catalog.Parts;
		float kg = Loadout.WeightKg(kit, parts);
		float scale = Loadout.SpeedScale(kg, _catalog.ReferenceKg);
		Mobility mobility = Loadout.MobilityOf(kit, parts, _catalog.ReferenceEquipmentKg);
		float sprint = _catalog.SprintSpeed * scale * mobility.SprintFactor;
		ArmourSet armour = Loadout.ArmourOf(kit);
		float[] spread = _catalog.Spread;
		var hits = new double[_catalog.Rounds.Length];
		for (int i = 0; i < hits.Length; i++)
		{
			ReferenceRound round = _catalog.Rounds[i];
			hits[i] = BodyArmour.ExpectedHitsToKill(armour, spread, round.Damage, round.Penetration);
		}

		float covered = 0f;
		float total = 0f;
		for (int r = 0; r < Math.Min(spread.Length, HitRegions.Count); r++)
		{
			total += spread[r];
			if (armour[(HitRegion)r].Tier != BodyArmourTier.None)
			{
				covered += spread[r];
			}
		}

		bool slides = sprint > _catalog.SlideMinSpeed;
		return new KitReadout
		{
			WeightKg = kg,
			SpeedScale = scale,
			WalkSpeed = _catalog.WalkSpeed * scale,
			SprintSpeed = sprint,
			CanSlide = slides,
			SlideMeters = slides ? sprint * mobility.SlideBoost * _catalog.SlideSeconds * mobility.SlideLength : 0f,
			Mobility = mobility,
			SprintSeconds = Stamina.SprintTicks(Stamina.Full, mobility.StaminaDrain) / (float)SimConfig.TickRate,
			PrimaryLoaded = PrimaryBuild.Stats(kit.Build, parts).Capacity,
			PrimaryReserve = Loadout.PrimaryReserve(kit, parts),
			PistolReserve = Loadout.PistolReserve(kit),
			Grenades = Loadout.GrenadesOf(kit),
			Coverage = total > 0f ? covered / total : 0f,
			HitsToKill = hits,
		};
	}

	/// <summary><c>LOAD 14.2 kg   SPEED 100 %   walk 5.0 · sprint 8.8 m/s · slides · stamina 14.3 s</c>.</summary>
	public string LoadLine
	{
		get
		{
			KitReadout r = Readout;
			return $"LOAD {r.WeightKg:0.0} kg   SPEED {r.SpeedScale * 100f:0} %   walk {r.WalkSpeed:0.0} · sprint "
				+ $"{r.SprintSpeed:0.0} m/s · {(r.CanSlide ? "slides" : "too heavy to slide")} · stamina {r.SprintSeconds:0.0} s";
		}
	}

	/// <summary><c>AMMO 30 + 150 · pistol 12 + 24 · 3 grenades</c>.</summary>
	public string AmmoLine
	{
		get
		{
			KitReadout r = Readout;
			string grenades = $"{r.Grenades} grenade{(r.Grenades == 1 ? string.Empty : "s")}";
			string pistol = $"pistol {Loadout.PistolMagazineRounds} + {r.PistolReserve}";
			return Kit.Build.HasPrimary
				? $"AMMO {r.PrimaryLoaded} + {r.PrimaryReserve} · {pistol} · {grenades}"
				: $"AMMO no primary · {pistol} · {grenades}";
		}
	}

	/// <summary>The footer's status: the answer being waited for, else the last message.</summary>
	public string StatusLine => Awaiting ? "asking the locker…" : Message;

	/// <summary>What a refusal means to the person refused it.</summary>
	public static string Explain(KitRefusal refusal) => refusal switch
	{
		KitRefusal.Dead => "you are not on the field",
		KitRefusal.NotAtLocker => "too far from the locker",
		KitRefusal.Mounted => "get off the gun first",
		KitRefusal.Carrying => "put down what you are carrying first",
		KitRefusal.Invalid => "that kit breaks a loadout rule",
		KitRefusal.TooSoon => "one kit a quarter-second; take it again",
		KitRefusal.Seated => "get out of the vehicle first",
		_ => "the locker refused the kit",
	};

	// ---- internals ---------------------------------------------------------------------

	private EditorOutcome Confirm()
	{
		LastRefusal = KitRefusal.None;
		switch (Mode)
		{
			case EditorMode.SavedKit:
				Opened = Kit;
				Message = "saved";
				return EditorOutcome.Save;

			case EditorMode.NextSpawn:
				Close();
				return EditorOutcome.SetNextSpawn;

			default:
				Awaiting = true;
				Message = string.Empty;
				return EditorOutcome.AskLocker;
		}
	}

	private EditorOutcome ChangeBuild(PrimaryBuild build)
	{
		LoadoutSelection kit = Kit;
		build = PrimaryBuild.Sanitize(build, _catalog.Parts);
		if (build == kit.Build)
		{
			return EditorOutcome.None;
		}

		var notes = new System.Collections.Generic.List<string>(2);
		PrimaryBuild wanted = build;
		if (kit.Build.Platform == Platform.Pump && build.Platform == Platform.Pump && build.Tube != kit.Build.Tube
			&& build.Barrel == PrimaryBuild.BarrelCompact && kit.Build.Barrel != PrimaryBuild.BarrelCompact)
		{
			notes.Add("short tube fitted: a compact barrel takes only the short tube");
		}

		kit.Rig = Rig.Convert(kit.Rig, kit.Build, wanted, out int emptied);
		if (emptied > 0)
		{
			notes.Add(Removed(emptied, wanted));
		}

		kit.Build = wanted;
		return Edit(kit, notes.Count > 0 ? string.Join("; ", notes) : null);
	}

	private EditorOutcome EditRig(Rig rig, string message)
	{
		LoadoutSelection kit = Kit;
		kit.Rig = rig;
		return Edit(kit, message);
	}

	/// <summary>Takes <paramref name="kit"/> if the rules allow it as it is, else trims it; then says what changed.</summary>
	private EditorOutcome Edit(LoadoutSelection kit, string message)
	{
		kit = Sane(kit);
		if (kit == Kit)
		{
			return EditorOutcome.None;
		}

		Kit = kit;
		LastRefusal = KitRefusal.None;
		Message = message ?? string.Empty;
		Preview = null;
		return EditorOutcome.Edited;
	}

	private LoadoutSelection Sane(LoadoutSelection kit)
	{
		LoadoutSelection sane = Loadout.Sanitize(kit, _catalog.Parts);

		// The ids every kit carries are the catalog's, as the v1 fields are until #120.
		LoadoutSelection basis = _catalog.DefaultKit;
		sane.Melee = basis.Melee;
		sane.Sidearm = basis.Sidearm;
		return sane;
	}

	/// <summary>The rig with <paramref name="item"/> dropped on <paramref name="slot"/>, or null where it is refused.</summary>
	private Rig? Placed(RigItem item, int slot) => Placed(item, slot, Kit.Rig);

	private Rig? Placed(RigItem item, int slot, Rig rig)
	{
		if (!IsOpen || (uint)slot >= Rig.Slots || item == RigItem.Empty)
		{
			return null;
		}

		LoadoutSelection kit = Kit;
		if (item == RigItem.Primary && !kit.Build.HasPrimary)
		{
			return null;
		}

		if (item == RigItem.Primary && kit.Build.HasDrum)
		{
			if (!Rig.IsChest(slot))
			{
				return null;
			}

			int first = slot & ~1;
			rig = Emptied(rig, first);
			rig = Emptied(rig, first + 1);
			rig[first] = RigItem.Primary;
			rig[first + 1] = RigItem.Primary;
			return rig;
		}

		rig = Emptied(rig, slot);
		if (item == RigItem.Grenade && rig.Count(RigItem.Grenade) >= Rig.MaxGrenades)
		{
			return null;
		}

		rig[slot] = item;
		return rig;
	}

	/// <summary>The rig with <paramref name="slot"/> emptied, and with it the rest of a drum it holds part of.</summary>
	private Rig Emptied(Rig rig, int slot)
	{
		if (rig[slot] == RigItem.Primary && Kit.Build.HasDrum && Rig.IsChest(slot))
		{
			rig[Rig.PairOf(slot)] = RigItem.Empty;
		}

		rig[slot] = RigItem.Empty;
		return rig;
	}

	/// <summary>The default kit's chest: four magazines, or two drums; what was there returns to the tray.</summary>
	private Rig ChestFull(in LoadoutSelection kit)
	{
		Rig rig = kit.Rig;
		if (!kit.Build.HasPrimary)
		{
			return rig;
		}

		for (int slot = Rig.C1; slot <= Rig.C4; slot++)
		{
			rig[slot] = RigItem.Primary;
		}

		return rig;
	}

	private Rig Converted(Rig rig, out int emptied) =>
		Rig.Convert(rig, PrimaryBuild.Default, Kit.Build, out emptied);

	/// <summary>The items <paramref name="after"/> no longer has that <paramref name="before"/> had: <c>W3 grenade</c>, <c>C1–C2 drum</c>.</summary>
	private string Displaced(Rig before, Rig after)
	{
		var gone = new System.Collections.Generic.List<string>(2);
		bool drum = Kit.Build.HasDrum;
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			RigItem was = before[slot];
			if (was == RigItem.Empty || after[slot] == was)
			{
				continue;
			}

			if (drum && was == RigItem.Primary)
			{
				// A drum's pair is one item and goes as one: name it once, from its first slot.
				if ((slot & 1) == 0)
				{
					gone.Add($"{Rig.SlotName(slot)}–{Rig.SlotName(slot + 1)} drum");
				}

				continue;
			}

			gone.Add($"{Rig.SlotName(slot)} {ItemName(was, Kit.Build)}");
		}

		return string.Join(", ", gone);
	}

	private static string ItemName(RigItem item, in PrimaryBuild build) => item switch
	{
		RigItem.Primary => build.Platform == Platform.Pump ? "shell carrier" : build.HasDrum ? "drum" : "magazine",
		RigItem.Pistol => "pistol magazine",
		RigItem.Grenade => "grenade",
		_ => "nothing",
	};

	/// <summary>The footer's line for spares a build change removed: <c>2 magazines removed: drums go in chest pairs</c>.</summary>
	private static string Removed(int emptied, in PrimaryBuild build)
	{
		string items = $"{emptied} magazine{(emptied == 1 ? string.Empty : "s")} removed";
		return build.HasPrimary ? $"{items}: drums go in chest pairs" : $"{items}: no primary";
	}

	private string OptionName(BuildPart part, int index)
	{
		PrimaryParts parts = _catalog.Parts;
		Platform platform = Kit.Build.Platform;
		return part switch
		{
			BuildPart.Platform => ((Platform)index).ToString().ToLowerInvariant(),
			BuildPart.Receiver => parts.Receiver(platform, index)?.Label ?? string.Empty,
			BuildPart.Barrel => parts.Barrels(platform)[index].Name,
			BuildPart.Stock => parts.Stocks(platform)[index].Name,
			BuildPart.Optic => parts.Optics[index].Name,
			BuildPart.Magazine => $"{parts.MagazineNames[index]} {parts.Receiver(platform, Kit.Build.Receiver)?.Capacity(index)}",
			BuildPart.Tube => $"{parts.TubeNames[index]} {parts.Receiver(platform, Kit.Build.Receiver)?.Capacity(index)}",
			BuildPart.FireMode => index == 0 ? "semi" : "auto",
			_ => string.Empty,
		};
	}

	/// <summary>A click on a part of the drawn build, or on its chip: its picker opens, as <c>Q</c> / <c>E</c> reach it.</summary>
	public EditorOutcome FocusPart(BuildPart part)
	{
		if (!IsOpen || PartIndex(part) < 0 || part == FocusedPart)
		{
			return EditorOutcome.None;
		}

		FocusedPart = part;
		Preview = null;
		return EditorOutcome.Edited;
	}

	/// <summary>
	/// <paramref name="build"/> with <paramref name="part"/> set to option <paramref name="index"/>,
	/// before trimming: what an option's card shows the numbers of (a compact pump barrel
	/// takes the short tube with it).
	/// </summary>
	public static PrimaryBuild BuildWith(PrimaryBuild build, BuildPart part, int index) => With(build, part, index);

	/// <summary>The build with <paramref name="part"/> set to option <paramref name="index"/>; a platform change starts from its default build.</summary>
	private static PrimaryBuild With(PrimaryBuild build, BuildPart part, int index)
	{
		byte value = (byte)Math.Clamp(index, 0, byte.MaxValue);
		switch (part)
		{
			case BuildPart.Platform:
				return (Platform)index switch
				{
					Platform.Rifle => PrimaryBuild.Default,
					Platform.Pump => PrimaryBuild.DefaultPump,
					_ => PrimaryBuild.None,
				};
			case BuildPart.Receiver: build.Receiver = value; break;
			case BuildPart.Barrel: build.Barrel = value; break;
			case BuildPart.Stock: build.Stock = value; break;
			case BuildPart.Optic: build.Optic = value; break;
			case BuildPart.Magazine: build.Magazine = value; break;
			case BuildPart.Tube: build.Tube = value; break;
			case BuildPart.FireMode: build.StartMode = index == 0 ? FireMode.Semi : FireMode.Auto; break;
		}

		if (part == BuildPart.Barrel && build.Platform == Platform.Pump && value == PrimaryBuild.BarrelCompact)
		{
			build.Tube = PrimaryBuild.TubeShort;
		}

		return build;
	}

	/// <summary>The next enabled option of the focused part in <paramref name="direction"/>, or -1.</summary>
	private int StepOption(int direction)
	{
		int count = OptionCount(FocusedPart);
		for (int i = Current(FocusedPart) + direction; i >= 0 && i < count; i += direction)
		{
			if (Option(FocusedPart, i).Enabled)
			{
				return i;
			}
		}

		return -1;
	}

	private int PartIndex(BuildPart part)
	{
		ReadOnlySpan<BuildPart> parts = Parts;
		for (int i = 0; i < parts.Length; i++)
		{
			if (parts[i] == part)
			{
				return i;
			}
		}

		return -1;
	}
}
