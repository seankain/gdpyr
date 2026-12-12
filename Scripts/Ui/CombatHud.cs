using System.Collections.Generic;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Sim;
using Gdpyr.Ui.Loadouts;
using Godot;

namespace Gdpyr.Ui;

/// <summary>
/// Health and armour, ammunition and the chest rig, tickets and the round clock, plus the hit
/// marker, the next spawn's kit on the death screen, and the loadout screen
/// (docs/LOADOUT_V2.md §7, §7.6: the armour doll, the rig strip, the ammunition corner, the
/// prompts).
///
/// Built in code rather than as a scene on purpose: it belongs to the process, not
/// to the character — a death does not rebuild the character node, but nothing
/// about this HUD should depend on that either — and a greybox HUD that costs a
/// scene file costs a merge conflict every time a milestone touches it.
/// </summary>
public partial class CombatHud : CanvasLayer
{
	private const float HitMarkerSeconds = 0.25f;

	private Label _status;
	private Label _ammo;
	private Label _round;
	private Label _notice;
	private Label _prompt;
	private Panel _hitMarker;
	private LoadoutScreen _screen;
	private KioskPanel _kiosk;
	private HudArmourPanel _armour;
	private HudAmmoPanel _ammoPanel;

	private float _hitMarkerAge = float.MaxValue;
	private bool _hitMarkerWasKill;

	public override void _Ready()
	{
		// The HUD keeps drawing while the pause menu is up; it is the only thing that
		// says why a paused player is dead.
		ProcessMode = ProcessModeEnum.Always;
		Layer = 2;

		var root = new Control
		{
			MouseFilter = Control.MouseFilterEnum.Ignore,
			AnchorRight = 1f,
			AnchorBottom = 1f,
		};
		AddChild(root);

		// Two lines over the armour doll: the load and the score.
		_status = NewLabel(root, HorizontalAlignment.Left, new Vector2(24f, -238f), anchorTop: 1f);
		_ammo = NewLabel(root, HorizontalAlignment.Right, new Vector2(-260f, -80f), anchorLeft: 1f, anchorTop: 1f);
		_round = NewLabel(root, HorizontalAlignment.Center, new Vector2(-160f, 16f), anchorLeft: 0.5f);
		// Wide enough for the death screen's line of the next spawn's kit (docs/LOADOUT.md §7.3).
		_notice = NewLabel(root, HorizontalAlignment.Center, new Vector2(-400f, 120f), anchorLeft: 0.5f);

		// Just under the reticle: what the key under the player's finger would do
		// with whatever they are standing next to (docs/IMPLEMENTATION_PLAN.md §M5).
		_prompt = NewLabel(root, HorizontalAlignment.Center, new Vector2(-260f, 48f), anchorLeft: 0.5f,
			anchorTop: 0.5f);
		// Two lines: the use key's, and at a locker what its resupply is doing.
		_prompt.Size = new Vector2(520f, 56f);

		_status.Size = new Vector2(240f, 48f);
		_ammo.Size = new Vector2(236f, 56f);
		// Three lines: the round, the drones and the vehicle kiosk (docs/GROUND_VEHICLES.md §8.5).
		_round.Size = new Vector2(320f, 72f);
		_notice.Size = new Vector2(800f, 72f);

		_hitMarker = new Panel
		{
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			AnchorLeft = 0.5f,
			AnchorTop = 0.5f,
			Position = new Vector2(-7f, -7f),
			Size = new Vector2(14f, 14f),
		};
		root.AddChild(_hitMarker);

		// The armour doll and the ammunition corner (docs/LOADOUT_V2.md §7.6), bottom left and
		// bottom right; the status label above the doll keeps the load and the score.
		_armour = new HudArmourPanel
		{
			Name = "ArmourDoll",
			AnchorTop = 1f,
			AnchorBottom = 1f,
			Position = new Vector2(20f, -188f),
		};
		root.AddChild(_armour);
		_ammoPanel = new HudAmmoPanel
		{
			Name = "AmmoCorner",
			AnchorLeft = 1f,
			AnchorRight = 1f,
			AnchorTop = 1f,
			AnchorBottom = 1f,
			Position = new Vector2(-350f, -172f),
		};
		root.AddChild(_ammoPanel);

		_kiosk = new KioskPanel { Name = "KioskPanel" };
		root.AddChild(_kiosk);

		// Last, so it draws over everything else the HUD has.
		_screen = new LoadoutScreen { Name = "LoadoutScreen" };
		root.AddChild(_screen);
	}

	/// <summary>The loadout screen (docs/LOADOUT_V2.md §7). For the checks.</summary>
	public LoadoutScreen Screen => _screen;

	/// <summary>
	/// The local player's own tap at a weapon locker (docs/LOADOUT_V2.md §7.5): the screen in
	/// take-now mode, on what they carry. Resolved from its predicted frames on a client, and by
	/// the authority's own use step on a listen host.
	/// </summary>
	public void OpenLocker(PlayerCombat combat) => OpenLoadout(combat, EditorMode.TakeNow);

	/// <summary>
	/// Opens the loadout screen in a game (§7.5): at a locker — or from any entry within its
	/// reach — in take-now mode on the kit carried; elsewhere, alive or dead, in next-spawn mode
	/// on the next spawn's kit. Nothing for a strategist, before a side is picked, after the
	/// round, or while the kiosk's panel is up.
	/// </summary>
	public void OpenLoadout(PlayerCombat combat, EditorMode? wanted = null)
	{
		CombatManager manager = CombatManager.Instance;
		if (_screen == null || _screen.IsOpen || combat?.Character == null || combat.Team != Team.GroundForce
			|| manager == null || manager.LocalAwaitingRole || manager.Match.Phase == RoundPhase.Ended
			|| _kiosk is { IsOpen: true })
		{
			return;
		}

		EmplacementManager lockers = EmplacementManager.Instance;
		bool inReach = combat.IsAlive && lockers != null
			&& LockerSupply.InReach(lockers.LockerDistance(combat.Character.SimPosition));
		EditorMode mode = wanted == EditorMode.TakeNow || (wanted == null && inReach) ? EditorMode.TakeNow : EditorMode.NextSpawn;
		_screen.Open(mode, mode == EditorMode.TakeNow ? combat.Loadout : combat.PendingLoadout, (byte)combat.Team,
			WeaponCatalog.EditorCatalogFor(combat.Character.AuthoredSpeed("PlayerWalkingState"),
				combat.Character.AuthoredSpeed("PlayerSprintingState"), combat.Character.AuthoredSlideSeconds()), inGame: true);
	}

	/// <summary>The locker's answer to the kit the screen asked for (§6.2).</summary>
	public void AnswerKit(KitRefusal refusal) => _screen?.Answer(refusal);

	/// <summary>
	/// The local player's own tap at the vehicle kiosk (docs/GROUND_VEHICLES.md §6.6), as
	/// for the locker: from its predicted frames on a client, from the authority's own use
	/// step on a listen host. Not while the loadout screen is up.
	/// </summary>
	public void OpenKiosk(PlayerCombat combat)
	{
		if (_screen is { IsOpen: false })
		{
			_kiosk?.Open(combat);
		}
	}

	/// <summary>The kiosk's answer; false when the kiosk's panel was not waiting for one.</summary>
	public bool AnswerKiosk(KioskRefusal refusal) => _kiosk != null && _kiosk.Answer(refusal);

	/// <summary>The kiosk's panel. For the checks.</summary>
	public KioskPanel Kiosk => _kiosk;

	/// <summary>
	/// The screen's two keys in play (§7.5): the <c>loadout</c> action (<c>L</c>, D49), alive or
	/// dead, and the death screen's <c>E</c>. A dead player's frames carry no buttons
	/// (InputFrame.LookOnly), so <c>E</c> means nothing else while they are down; once the
	/// screen is up the keys are its own.
	/// </summary>
	public override void _UnhandledInput(InputEvent @event)
	{
		if (_screen == null || _screen.IsOpen || _kiosk is { IsOpen: true } || InputFocus.TextEntry || GetTree().Paused
			|| @event.IsEcho())
		{
			return;
		}

		bool loadout = @event.IsActionPressed("loadout");
		bool use = !loadout && @event.IsActionPressed("use");
		if (!loadout && !use)
		{
			return;
		}

		CombatManager combat = CombatManager.Instance;
		if (combat?.Local is not { } local || combat.LocalAwaitingRole || combat.Match.Phase == RoundPhase.Ended
			|| (use && !local.IsDowned))
		{
			return;
		}

		OpenLoadout(local, local.IsDowned ? EditorMode.NextSpawn : null);
		GetViewport().SetInputAsHandled();
	}

	public override void _Process(double delta)
	{
		if (_hitMarkerAge >= HitMarkerSeconds)
		{
			return;
		}

		_hitMarkerAge += (float)delta;
		if (_hitMarkerAge >= HitMarkerSeconds)
		{
			_hitMarker.Visible = false;
		}
	}

	/// <summary>
	/// Called once per simulation tick by the combat manager.
	///
	/// <paramref name="awaitingRole"/> is the role menu being up
	/// (<see cref="RoleSelect"/>). It occupies the middle of the screen, which is
	/// where the loadout panel lives, and a player who has not picked a side has
	/// nothing to pick a kit for yet.
	/// </summary>
	public void Refresh(PlayerCombat combat, MatchState match, uint tick, bool awaitingRole)
	{
		if (combat == null)
		{
			// A spectator has no character by design (docs/AI_DEBUG.md §2): the round
			// clock is still worth a corner, and the rest of the screen is the debugger's.
			bool spectating = Net.PlayerManager.Instance is { IsSpectating: true };
			_status.Text = spectating ? "spectating  ·  F3 to play" : "no character";
			_ammo.Text = string.Empty;
			_notice.Text = string.Empty;
			_prompt.Text = string.Empty;
			ShowKit(null, mounted: false);
			_screen.Refresh(default);
			_kiosk.Refresh(default);
			if (spectating)
			{
				_round.Text = match.Phase == RoundPhase.Live
					? $"tickets {match.GroundTickets}   {Clock(match.SecondsRemaining(tick))}"
					: match.Phase.ToString().ToLowerInvariant();
			}

			return;
		}

		// A strategist's character is still in the roster — every peer has one — but
		// it is not on the field, and a health bar over an empty chair is noise. The
		// strategist's own HUD is StrategistHud (docs/IMPLEMENTATION_PLAN.md §M3).
		if (combat.Team == Team.Strategist)
		{
			// Only the round clock. Everything else about a strategist's game is on
			// StrategistHud, which occupies both of the corners this one uses.
			_status.Text = string.Empty;
			_ammo.Text = string.Empty;
			_round.Text = match.Phase == RoundPhase.Live
				? $"tickets {match.GroundTickets}   {Clock(match.SecondsRemaining(tick))}"
				: match.Phase.ToString().ToLowerInvariant();
			_notice.Text = string.Empty;
			_prompt.Text = string.Empty;
			ShowKit(null, mounted: false);
			_screen.Refresh(default);
			_kiosk.Refresh(default);
			return;
		}

		// A gunner's own weapons are not in their hands while they are behind a gun
		// (docs/IMPLEMENTATION_PLAN.md §M5), so the corner shows the gun's belt.
		EmplacementManager emplacements = EmplacementManager.Instance;
		Emplacement gun = null;
		bool mounted = emplacements != null && emplacements.TryMounted(combat.PeerId, out gun);

		// The armour doll and the ammunition corner say health, armour, rounds and grenades
		// (docs/LOADOUT_V2.md §7.6); the line above the doll keeps the load and the score.
		_status.Text = $"{LoadLine(combat.LoadKg, combat.LoadScale)}\nK {combat.Kills}  D {combat.Deaths}";
		_ammo.Text = mounted
			? $"{WeaponCatalog.NameOf(gun.WeaponDefinitionId)}\n{gun.Weapon.Ammo} / {gun.Stats.MagazineSize}"
			: string.Empty;
		ShowKit(combat, mounted);

		_round.Text = match.Phase switch
		{
			RoundPhase.Live => $"tickets {match.GroundTickets}   {Clock(match.SecondsRemaining(tick))}",
			RoundPhase.Ended => $"round over — {match.Outcome}",
			_ => "warmup",
		};

		// The drones the side's drone nodes have built, or the one being flown
		// (docs/CONTROL_POINTS.md §4.4).
		// TODO(control points 3, docs/CONTROL_POINTS.md §6): check on a display that the second
		// line fits the round label's 48 px. Never looked at.
		if (CombatManager.Instance is { } manager && combat.IsAlive)
		{
			int flying = manager.PilotedSlot(combat.PeerId);
			string drone = DroneHud.Line(manager.Drones.Ready, manager.Drones.HeldNodes, manager.Drones.Progress,
				flying >= 0, manager.DroneSecondsLeft(flying, tick));
			if (drone.Length > 0)
			{
				_round.Text += $"\n{drone}";
			}
		}

		// The kiosk's line (docs/GROUND_VEHICLES.md §8.5): 4x4 ready · helicopter 0:42.
		if (CrewVehicleManager.Instance is { } crew)
		{
			string kiosk = KioskHud.Line(crew.KioskLines);
			if (kiosk.Length > 0)
			{
				_round.Text += $"\n{kiosk}";
			}
		}

		bool dead = combat.IsDowned;
		bool roundOver = match.Phase == RoundPhase.Ended;
		_screen.Refresh(new EditorSituation(combat.IsAlive, combat.Team == Team.GroundForce, awaitingRole, roundOver,
			combat.Character != null && emplacements != null
				? emplacements.LockerDistance(combat.Character.SimPosition)
				: float.PositiveInfinity, (byte)combat.Team));

		CrewVehicleManager vehicles = CrewVehicleManager.Instance;
		_kiosk.Refresh(new KioskMenuSituation(combat.IsAlive, combat.Team == Team.GroundForce, awaitingRole, roundOver,
			vehicles != null && vehicles.IsSeated(combat.PeerId),
			combat.Character != null && vehicles != null
				? vehicles.KioskDistance(combat.Character.SimPosition)
				: float.PositiveInfinity));

		_notice.Text = !dead ? string.Empty
			: roundOver || awaitingRole ? "down — respawning"
			: $"down — respawning\n{NextSpawnLine(combat.PendingLoadout, editable: !_screen.IsOpen)}";

		// The screen takes the whole of it; what the prompt would say there is what the
		// screen is for.
		_prompt.Text = dead || awaitingRole || _screen.IsOpen || _kiosk.IsOpen ? string.Empty
			: JoinLines(JoinLines(JoinLines(emplacements?.PromptFor(combat, tick), ReloadLine(combat)),
				ResupplyLine(combat, emplacements, tick)), mounted ? string.Empty : CoverLine(combat));
	}

	/// <summary>
	/// What cover does for the player now (docs/THIRD_PERSON.md §4, §5): the key that takes a wall
	/// in reach of the look; against one, what aiming and firing do from it, or that it leaves no
	/// shot; nothing while popped out of it or sliding in.
	/// </summary>
	public static string CoverLine(PlayerCombat combat)
	{
		if (combat?.Character is not { } body || !combat.IsAlive || body.IsSeated)
		{
			return string.Empty;
		}

		if (!body.InCover)
		{
			return body.CoverInReach() ? "[C] take cover" : string.Empty;
		}

		CoverContact cover = body.Cover;
		if (body.IsPeeking || !cover.Attached)
		{
			return string.Empty;
		}

		return body.CoverFire == CoverFire.Blocked ? "high cover: no shot from here   [C] leave"
			: cover.IsLow ? "low cover   [RMB] rise   [LMB] blind fire   [G] throw   [C] leave"
			: "high cover   [RMB] lean out   [LMB] blind fire   [G] throw   [C] leave";
	}

	/// <summary>Shows the armour doll and the ammunition corner for <paramref name="combat"/>, or hides them.</summary>
	private void ShowKit(PlayerCombat combat, bool mounted)
	{
		_armour.Combat = combat;
		_armour.Visible = combat != null;
		_ammoPanel.Combat = combat;
		_ammoPanel.Visible = combat != null && !mounted;
		if (combat != null)
		{
			_armour.QueueRedraw();
			_ammoPanel.QueueRedraw();
		}
	}

	/// <summary>
	/// The death screen's line (docs/LOADOUT_V2.md §7.5): <c>next spawn: Rifleman · 17.7 kg · 87 %
	/// [E] edit</c> — the preset the kit is, or its build's name and its armour.
	/// </summary>
	public static string NextSpawnLine(in LoadoutSelection kit, bool editable) =>
		$"next spawn: {KitName(kit)} · {KitReadouts.Fixed(WeaponCatalog.WeightOf(kit), 1)} kg · "
		+ $"{KitReadouts.Percent(WeaponCatalog.SpeedScaleOf(kit))} %{(editable ? "   [E] edit" : string.Empty)}";

	/// <summary>What a kit is called: the preset it is, else its build's name and its armour layer.</summary>
	public static string KitName(in LoadoutSelection kit)
	{
		SavedLoadouts saved = LoadoutLibrary.Saved;
		LoadoutSelection sane = Loadout.Sanitize(kit, WeaponCatalog.Parts);
		for (int i = 0; i < saved.Presets.Length; i++)
		{
			if (Loadout.Sanitize(saved.Presets[i], WeaponCatalog.Parts) is var preset && preset.Build == sane.Build
				&& preset.Rig == sane.Rig && preset.Helmet == sane.Helmet && preset.Armour == sane.Armour
				&& preset.Modules == sane.Modules)
			{
				return saved.Names[i];
			}
		}

		return $"{KitReadouts.BuildName(sane.Build)} · {ArmourLayers.NameOf(ArmourLayers.LayerOf(sane))} armour";
	}

	/// <summary>
	/// The reload prompt (§7.6): which slot the spare comes from — <c>reloading · from the chest,
	/// C2</c>. Where it sits changes nothing but that (D13: no cummerbund penalty), so the
	/// prompt names the place and not a time.
	/// </summary>
	public static string ReloadLine(PlayerCombat combat)
	{
		if (combat == null || !combat.IsAlive || combat.Slot != SimConfig.LargeSlot || !combat.Loadout.Build.HasPrimary
			|| !combat.Weapons[SimConfig.LargeSlot].IsReloading)
		{
			return string.Empty;
		}

		ushort spent = HudAmmoPanel.SpentOf(combat);
		int slot = KitReadouts.NextReloadSlot(combat.Loadout.Rig, spent);
		string what = combat.Loadout.Build.Platform == Platform.Pump ? "loading shells" : "reloading";
		return slot < 0 ? what : $"{what} · from {KitReadouts.PlaceOf(slot)}, {Rig.SlotName(slot)}";
	}

	/// <summary>
	/// What a weapon locker's resupply is doing for a player in its reach (docs/LOADOUT.md
	/// §7.4, docs/LOADOUT_V2.md §5.3): the items it is filling, each with what is carried and
	/// what the kit holds — <c>resupplying — magazines 3/5 · grenades 2/3 · vest 40/60</c> —
	/// in the order it fills them (<see cref="LockerSupply.Filling"/>); or
	/// <c>resupply waits: under fire</c> inside the three seconds after a hit. Nothing out of
	/// reach, and nothing once the kit is full. A client's "hit" is its record's health or
	/// armour falling, a one-way trip late (<see cref="PlayerCombat.LastDamagedTick"/>).
	/// </summary>
	private static string ResupplyLine(PlayerCombat combat, EmplacementManager lockers, uint tick)
	{
		if (lockers == null || combat.Character == null || !combat.IsAlive
			|| !LockerSupply.InReach(lockers.LockerDistance(combat.Character.SimPosition)))
		{
			return string.Empty;
		}

		LoadoutSelection kit = combat.Loadout;
		CarryStats primary = combat.Primary.Carry;
		KitState carried = combat.Carried;
		if (!LockerSupply.NeedsAnything(carried, kit, primary))
		{
			return string.Empty;
		}

		if (LockerSupply.IsLockedOut(tick, combat.LastDamagedTick))
		{
			return "resupply waits: under fire";
		}

		return $"resupplying — {string.Join(" · ", LockerSupply.Filling(carried, kit, primary))}";
	}

	private static string JoinLines(string first, string second) =>
		string.IsNullOrEmpty(first) ? second ?? string.Empty
		: string.IsNullOrEmpty(second) ? first
		: $"{first}\n{second}";

	/// <summary>
	/// What the kit weighs and the share of their speed it leaves the player
	/// (docs/LOADOUT.md §7.4): <c>load 15.3 kg · 88 %</c>. The kit as taken, not as
	/// spent (L-D5), so it moves at a spawn or a locker and nowhere else.
	/// </summary>
	private static string LoadLine(float kg, float scale) => $"load {kg:0.0} kg · {scale * 100f:0} %";

	public void FlashHitMarker(bool killed)
	{
		_hitMarkerAge = 0f;
		_hitMarkerWasKill = killed;
		_hitMarker.Visible = true;
		_hitMarker.SelfModulate = killed ? Colors.Red : Colors.White;
	}

	/// <summary>True when the last hit marker was for a kill. Read by tests and the debug panel.</summary>
	public bool LastHitWasKill => _hitMarkerWasKill;

	private static string Clock(float seconds)
	{
		int whole = Mathf.Max(0, Mathf.RoundToInt(seconds));
		return $"{whole / 60:00}:{whole % 60:00}";
	}

	private static Label NewLabel(Control parent, HorizontalAlignment alignment, Vector2 position,
		float anchorLeft = 0f, float anchorTop = 0f)
	{
		var label = new Label
		{
			HorizontalAlignment = alignment,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			AnchorLeft = anchorLeft,
			AnchorTop = anchorTop,
			Position = position,
			Size = new Vector2(240f, 56f),
		};

		// Greybox legibility: the map is a bright grey box and the HUD has no panel
		// behind it.
		label.AddThemeColorOverride("font_outline_color", Colors.Black);
		label.AddThemeConstantOverride("outline_size", 4);
		parent.AddChild(label);
		return label;
	}
}
