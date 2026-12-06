using System;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Ui.Loadouts;

/// <summary>
/// The HUD's armour (docs/LOADOUT_V2.md §7.6, #131), replacing <c>vest 60</c>: a small figure
/// whose regions are drawn by what each piece has left (D62) — its class's colour at two thirds
/// or more, amber under, red under a third, outlined when spent, dark when uncovered — health
/// beside it, the stamina meter under the health (docs/ARMOUR_LAYERS.md §3) with the seconds of
/// sprint it holds at the kit's drain, and each piece's points. Drawn from the player record's
/// armour on a client, so it moves within a snapshot of a hit; the meter is the character's own,
/// predicted on the owning client as its movement is.
/// </summary>
public partial class HudArmourPanel : Control
{
	private static readonly HitRegion[] Order =
		{ HitRegion.Head, HitRegion.Neck, HitRegion.Torso, HitRegion.Groin, HitRegion.Arms, HitRegion.Legs };

	private static readonly string[] Names = { "helmet", "neck", "vest", "groin", "arms", "legs" };

	public PlayerCombat Combat { get; set; }

	public HudArmourPanel()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		CustomMinimumSize = new Vector2(268f, 166f);
		Size = CustomMinimumSize;
	}

	/// <summary>A region's fill on the doll (D62).</summary>
	public static Color FillOf(HitRegion region, in BodyArmourState piece) => KitReadouts.Gauge(region, piece) switch
	{
		ArmourGauge.Full => LoadoutStyle.TierColour(piece.Tier),
		ArmourGauge.Worn => LoadoutStyle.Accent,
		ArmourGauge.Low => LoadoutStyle.Bad,
		ArmourGauge.Spent => LoadoutStyle.Hex("262c28"),
		_ => LoadoutStyle.Hex("262c28"),
	};

	/// <summary>
	/// The stamina bar's colour (docs/ARMOUR_LAYERS.md §3.1): blue while a sprint can start on
	/// what is left, amber under a fifth, where one cannot, and red when the meter is empty.
	/// </summary>
	public static Color StaminaColour(in StaminaState stamina) =>
		Stamina.IsSpent(stamina) ? LoadoutStyle.Bad : Stamina.CanStart(stamina) ? LoadoutStyle.Info : LoadoutStyle.Accent;

	/// <summary>Seconds of sprint the meter holds at <paramref name="drainPerTick"/>: <c>6.2 s</c>.</summary>
	public static string StaminaText(in StaminaState stamina, int drainPerTick) =>
		$"{KitReadouts.Fixed(Stamina.SprintTicks(stamina.Amount, drainPerTick) / (float)SimConfig.TickRate, 1)} s";

	public override void _Draw()
	{
		PlayerCombat combat = Combat;
		if (combat == null)
		{
			return;
		}

		ArmourSet armour = combat.Armour;
		DrawStyleBox(LoadoutStyle.Box(new Color(LoadoutStyle.Bg, 0.72f), new Color(LoadoutStyle.Line, 0.8f), 1, 5), new Rect2(Vector2.Zero, Size));

		var pen = new Pen(this, new Rect2(6f, 8f, 70f, Size.Y - 16f), BuildDrawing.BodyView);
		BuildDrawing.Body(pen, BodyArmourTier.None, BodyArmourTier.None, ArmourModules.None, null,
			region => FillOf(region, armour[region]),
			region => KitReadouts.Gauge(region, armour[region]) == ArmourGauge.Spent ? LoadoutStyle.TierColour(armour[region].Tier) : null);

		Font mono = LoadoutStyle.Mono;
		Font sans = LoadoutStyle.Sans;
		float x = 86f;
		float right = Size.X - 10f;
		int health = Math.Clamp(combat.Health, 0, SimConfig.MaxHealth);
		DrawString(mono, new Vector2(x, 30f), health.ToString(System.Globalization.CultureInfo.InvariantCulture), HorizontalAlignment.Left, -1, 26, LoadoutStyle.Text);
		DrawString(sans, new Vector2(x + 48f, 30f), "HP", HorizontalAlignment.Left, -1, 11, LoadoutStyle.Muted);
		float barW = right - x;
		DrawRect(new Rect2(x, 38f, barW, 5f), LoadoutStyle.Panel3);
		DrawRect(new Rect2(x, 38f, barW * health / SimConfig.MaxHealth, 5f),
			health > SimConfig.MaxHealth / 3 ? LoadoutStyle.Text : LoadoutStyle.Bad);

		// The stamina meter, with a tick where a sprint can start again.
		if (combat.Character is { } character)
		{
			StaminaState stamina = character.Stamina;
			float meterX = x + 52f;
			float meterW = barW - 52f - 46f;
			DrawString(mono, new Vector2(x, 62f), "stamina", HorizontalAlignment.Left, -1, 11, LoadoutStyle.Text);
			DrawRect(new Rect2(meterX, 55f, meterW, 6f), LoadoutStyle.Panel3);
			DrawRect(new Rect2(meterX, 55f, meterW * stamina.Fraction, 6f), StaminaColour(stamina));
			float start = meterX + (meterW * Stamina.MinToStart / Stamina.Full);
			DrawLine(new Vector2(start, 53f), new Vector2(start, 63f), LoadoutStyle.Muted, 1f);
			DrawString(mono, new Vector2(right - 44f, 62f), StaminaText(stamina, character.Mobility.StaminaDrain),
				HorizontalAlignment.Left, -1, 11, LoadoutStyle.Text);
		}

		for (int i = 0; i < Order.Length; i++)
		{
			HitRegion region = Order[i];
			BodyArmourState piece = armour[region];
			bool worn = piece.Tier != BodyArmourTier.None;
			int max = BodyArmour.MaxPoints(region, piece.Tier);
			float y = 76f + (i * 15f);
			Color ink = worn ? LoadoutStyle.Text : LoadoutStyle.Faint;
			DrawString(mono, new Vector2(x, y + 4f), Names[i], HorizontalAlignment.Left, -1, 11, ink);
			float gaugeX = x + 52f;
			float gaugeW = barW - 52f - 46f;
			DrawRect(new Rect2(gaugeX, y - 2f, gaugeW, 4f), LoadoutStyle.Panel3);
			if (worn && max > 0)
			{
				DrawRect(new Rect2(gaugeX, y - 2f, gaugeW * Math.Clamp(piece.Points / (float)max, 0f, 1f), 4f), FillOf(region, piece) == LoadoutStyle.Hex("262c28")
					? LoadoutStyle.Faint
					: FillOf(region, piece));
			}

			DrawString(mono, new Vector2(right - 44f, y + 4f), worn ? $"{piece.Points}/{max}" : "—", HorizontalAlignment.Left, -1, 11, ink);
		}
	}
}

/// <summary>
/// The HUD's ammunition corner (§7.6, #131): the weapon in the hands with its magazine and spare
/// rounds — for the primary, its fire mode (<c>B</c> switches it) and its optic, from the build;
/// the rig strip, the ten slots as they sit on the carrier with the spent ones hollow in the
/// order a reload and a throw take them; and the pistol's rounds and the grenades.
/// </summary>
public partial class HudAmmoPanel : Control
{
	public PlayerCombat Combat { get; set; }

	public HudAmmoPanel()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		CustomMinimumSize = new Vector2(330f, 150f);
		Size = CustomMinimumSize;
	}

	/// <summary>The rig strip's spent slots, a bit a slot (C1 lowest): for the checks.</summary>
	public static ushort SpentOf(PlayerCombat combat) =>
		combat == null ? (ushort)0 : KitReadouts.SpentSlots(combat.Loadout,
			combat.Weapons[SimConfig.LargeSlot].IsEmpty ? 0 : combat.Weapons[SimConfig.LargeSlot].Reserve,
			combat.Primary.Carry.PouchRounds, Math.Max((int)combat.Weapons[SimConfig.SidearmSlot].Reserve, 0), combat.Grenades.Count);

	/// <summary>What the corner calls the weapon in the hands: <c>5.56 · RIFLE</c>, <c>12 GA · PUMP</c>, <c>PISTOL · 9 MM</c>.</summary>
	public static string WeaponTitle(PlayerCombat combat)
	{
		if (combat.Slot == SimConfig.LargeSlot && combat.Loadout.Build.HasPrimary)
		{
			PrimaryBuild build = combat.Loadout.Build;
			string round = LoadoutFooter.PrimaryShortName(build, WeaponCatalog.Parts);
			round = round == "rifle" ? "5.56" : round;
			return $"{round.ToUpperInvariant()} · {(build.Platform == Platform.Pump ? "PUMP" : "RIFLE")}";
		}

		return combat.Slot == SimConfig.SidearmSlot ? "PISTOL · 9 MM" : WeaponCatalog.NameOf(combat.EquippedDefinitionId).ToUpperInvariant();
	}

	/// <summary>The chips beside the primary's name: its fire mode and its optic (or stock, on a pump).</summary>
	public static string[] ChipsOf(PlayerCombat combat)
	{
		if (combat.Slot != SimConfig.LargeSlot || !combat.Loadout.Build.HasPrimary)
		{
			return Array.Empty<string>();
		}

		PrimaryBuild build = combat.Loadout.Build;
		WeaponState primary = combat.Weapons[SimConfig.LargeSlot];
		FireMode mode = WeaponSim.ModeOf(primary, combat.Primary.Weapon);
		string sights = build.Platform == Platform.Rifle
			? WeaponCatalog.Parts.Optics[build.Optic].Name
			: WeaponCatalog.Parts.PumpStocks[build.Stock].Name;
		return new[] { mode.ToString().ToUpperInvariant(), sights.ToUpperInvariant() };
	}

	/// <summary>
	/// The stamina bar's colour (docs/ARMOUR_LAYERS.md §3.1): blue while a sprint can start on
	/// what is left, amber under a fifth, where one cannot, and red when the meter is empty.
	/// </summary>
	public static Color StaminaColour(in StaminaState stamina) =>
		Stamina.IsSpent(stamina) ? LoadoutStyle.Bad : Stamina.CanStart(stamina) ? LoadoutStyle.Info : LoadoutStyle.Accent;

	/// <summary>Seconds of sprint the meter holds at <paramref name="drainPerTick"/>: <c>6.2 s</c>.</summary>
	public static string StaminaText(in StaminaState stamina, int drainPerTick) =>
		$"{KitReadouts.Fixed(Stamina.SprintTicks(stamina.Amount, drainPerTick) / (float)SimConfig.TickRate, 1)} s";

	public override void _Draw()
	{
		PlayerCombat combat = Combat;
		if (combat == null)
		{
			return;
		}

		DrawStyleBox(LoadoutStyle.Box(new Color(LoadoutStyle.Bg, 0.72f), new Color(LoadoutStyle.Line, 0.8f), 1, 5), new Rect2(Vector2.Zero, Size));
		Font mono = LoadoutStyle.Mono;
		Font sans = LoadoutStyle.Sans;
		float right = Size.X - 12f;

		// The weapon in the hands.
		string title = WeaponTitle(combat);
		DrawString(mono, new Vector2(12f, 22f), title, HorizontalAlignment.Left, -1, 12, LoadoutStyle.Text);
		float chipX = 18f + mono.GetStringSize(title, HorizontalAlignment.Left, -1, 12).X;
		foreach (string chip in ChipsOf(combat))
		{
			float w = mono.GetStringSize(chip, HorizontalAlignment.Left, -1, 10).X + 10f;
			DrawStyleBox(LoadoutStyle.Box(Colors.Transparent, LoadoutStyle.Line2, 1, 3), new Rect2(chipX, 10f, w, 16f));
			DrawString(mono, new Vector2(chipX + 5f, 22f), chip, HorizontalAlignment.Left, -1, 10, LoadoutStyle.Text);
			chipX += w + 4f;
		}

		WeaponState state = combat.Equipped;
		WeaponStats stats = combat.EquippedStats;
		string ammo;
		string reserve;
		if (state.IsEmpty)
		{
			ammo = "—";
			reserve = string.Empty;
		}
		else if (stats.HasUnlimitedAmmo)
		{
			ammo = "--";
			reserve = string.Empty;
		}
		else
		{
			ammo = state.Ammo.ToString(System.Globalization.CultureInfo.InvariantCulture);
			reserve = state.HasUnlimitedReserve ? "/ ∞" : $"/ {state.Reserve}";
		}

		float reserveW = reserve.Length > 0 ? mono.GetStringSize(reserve, HorizontalAlignment.Left, -1, 14).X : 0f;
		DrawString(mono, new Vector2(right - reserveW, 44f), reserve, HorizontalAlignment.Left, -1, 14, LoadoutStyle.Muted);
		float ammoW = mono.GetStringSize(ammo, HorizontalAlignment.Left, -1, 32).X;
		DrawString(mono, new Vector2(right - reserveW - 6f - ammoW, 46f), ammo, HorizontalAlignment.Left, -1, 32,
			state.Ammo <= 0 && !state.IsEmpty && !stats.HasUnlimitedAmmo ? LoadoutStyle.Bad : LoadoutStyle.Text);
		if (state.IsReloading)
		{
			DrawString(sans, new Vector2(12f, 44f), "reloading", HorizontalAlignment.Left, -1, 11, LoadoutStyle.Accent);
		}

		// The rig strip: chest, then cummerbund, as they sit on the carrier.
		LoadoutSelection kit = combat.Loadout;
		ushort spent = SpentOf(combat);
		const float top = 56f, slotH = 50f;
		float chestW = 26f, beltW = 26f, gap = 4f;
		float x = 12f;
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			if (slot == Rig.W1)
			{
				x += 14f;
			}

			float w = Rig.IsChest(slot) ? chestW : beltW;
			var box = new Rect2(x, top, w, slotH);
			RigItem item = kit.Rig[slot];
			bool hollow = (spent & (1 << slot)) != 0;
			if (item == RigItem.Empty)
			{
				DrawDashedLine(box.Position, box.Position + new Vector2(w, 0f), LoadoutStyle.Line2, 1f, 3f);
				DrawDashedLine(box.Position + new Vector2(w, 0f), box.End, LoadoutStyle.Line2, 1f, 3f);
				DrawDashedLine(box.End, box.Position + new Vector2(0f, slotH), LoadoutStyle.Line2, 1f, 3f);
				DrawDashedLine(box.Position + new Vector2(0f, slotH), box.Position, LoadoutStyle.Line2, 1f, 3f);
			}
			else
			{
				DrawStyleBox(LoadoutStyle.Box(hollow ? Colors.Transparent : LoadoutStyle.Hex("2c352a"),
					hollow ? LoadoutStyle.Line2 : LoadoutStyle.Brass.Darkened(0.2f), 1, 3), box);
				var pen = new Pen(this, box.Grow(-2f), new Vector2(40f, 80f)) { Alpha = hollow ? 0.25f : 1f };
				BuildDrawing.Item(pen, BuildDrawing.LookOf(item, kit.Build), 0f, 0f, 40f, 80f);
			}

			x += w + gap;
		}

		DrawString(sans, new Vector2(12f + (2f * (chestW + gap)) - 14f, top + slotH + 12f), "CHEST", HorizontalAlignment.Left, -1, 9, LoadoutStyle.Muted);
		DrawString(sans, new Vector2(12f + (4f * (chestW + gap)) + 14f + (2f * (beltW + gap)), top + slotH + 12f), "CUMMERBUND",
			HorizontalAlignment.Left, -1, 9, LoadoutStyle.Muted);

		// The pistol and the grenades.
		WeaponState pistol = combat.Weapons[SimConfig.SidearmSlot];
		string pistolLine = pistol.IsEmpty ? "pistol —"
			: $"pistol {pistol.Ammo} + {(pistol.HasUnlimitedReserve ? "∞" : pistol.Reserve.ToString(System.Globalization.CultureInfo.InvariantCulture))}";
		DrawString(mono, new Vector2(12f, Size.Y - 10f), pistolLine, HorizontalAlignment.Left, -1, 12, LoadoutStyle.Text);
		string grenades = $"grenades {combat.Grenades.Count} of {Sim.Loadout.GrenadesOf(kit)}";
		float grenadesW = mono.GetStringSize(grenades, HorizontalAlignment.Left, -1, 12).X;
		DrawString(mono, new Vector2(right - grenadesW, Size.Y - 10f), grenades, HorizontalAlignment.Left, -1, 12, LoadoutStyle.Text);
	}
}
