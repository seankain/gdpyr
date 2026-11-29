using System;

namespace Gdpyr.Sim;

/// <summary>
/// What a ground bot carries besides the build its roster slot's role gives it
/// (docs/LOADOUT.md §8, L-D14; docs/LOADOUT_V2.md §8). Chosen by <c>--bot-kits</c>, else by
/// the game mode's <c>BotKits</c>. Only bots that plan with the HTN take a role's kit:
/// legacy is the training baseline and keeps the default.
/// </summary>
public enum BotKits : byte
{
	/// <summary>The default kit — its rig, standard helmet and no vest — with the role's build.</summary>
	Default = 0,

	/// <summary>A kit for the role (§8): a rifleman lightly armoured, a marksman light on its feet, anti-armour heavy.</summary>
	Role = 1,
}

/// <summary>
/// The three jobs a ground bot's roster slot gives it (docs/LOADOUT_V2.md §8), by the
/// primary each used to carry: the rifle's, the DMR's and the launcher's.
/// </summary>
public enum BotRole : byte
{
	/// <summary>The default build (LR-D4): today's rifle.</summary>
	Rifleman = 0,

	/// <summary>The marksman build (§4.1): the DMR's job, on the .308.</summary>
	Marksman = 1,

	/// <summary>The HESH pump (LR-D6): the launcher's job, the one bot in three that hurts armour.</summary>
	AntiArmour = 2,
}

/// <summary>The spellings <c>--bot-kits</c> and a scenario take, and the role kits themselves.</summary>
public static class BotKitNames
{
	public const string Default = "default";
	public const string Role = "role";

	/// <summary>
	/// What bots carry when neither <c>--bot-kits</c> nor the game mode says: the role
	/// kits, since L7's bot-only rounds in them lost the ground force's tickets at 7.9 a
	/// minute against the default kit's 8.0, inside the spread L0 measured, with every
	/// <c>htn_*</c> scenario passing in either (docs/LOADOUT.md §10 L7).
	/// </summary>
	public const BotKits Fallback = BotKits.Role;

	/// <summary><c>--bot-kits</c>, else the game mode's, else <see cref="Fallback"/>.</summary>
	public static BotKits Resolve(BotKits? option, BotKits? gameMode) => option ?? gameMode ?? Fallback;

	public static bool TryParse(string text, out BotKits kits)
	{
		switch (text?.Trim().ToLowerInvariant())
		{
			case Default:
				kits = BotKits.Default;
				return true;
			case Role:
				kits = BotKits.Role;
				return true;
			default:
				kits = BotKits.Default;
				return false;
		}
	}

	public static string Name(BotKits kits) => kits == BotKits.Role ? Role : Default;

	/// <summary>The roles' names, by <see cref="BotRole"/>: for a log line and the AI debugger.</summary>
	public static readonly string[] RoleNames = { "rifleman", "marksman", "anti-armour" };

	public static string Name(BotRole role) => (int)role < RoleNames.Length ? RoleNames[(int)role] : "rifleman";

	/// <summary>
	/// The role a roster slot holds, so six bots carry two of each: every third slot from
	/// the third anti-armour, and of the rest the even slots riflemen and the odd marksmen —
	/// where the rifle, the DMR and the launcher were handed out before builds.
	/// </summary>
	public static BotRole RoleOf(int rosterSlot) =>
		rosterSlot % 3 == 2 ? BotRole.AntiArmour
		: (rosterSlot & 1) == 0 ? BotRole.Rifleman
		: BotRole.Marksman;

	/// <summary>Each role's build (§8): the default build, the marksman build, the HESH pump.</summary>
	public static PrimaryBuild BuildOf(BotRole role) => role switch
	{
		BotRole.Marksman => PrimaryBuild.Marksman,
		BotRole.AntiArmour => PrimaryBuild.Hesh,
		_ => PrimaryBuild.Default,
	};

	/// <summary>
	/// Each role's kit besides its build (docs/LOADOUT_V2.md §8, D68 (a)): spare magazines or
	/// shell carriers, grenades and pistol magazines laid out as the default rig is
	/// (<see cref="Rig.Of(int, int, int, bool)"/>), and the armour.
	/// </summary>
	private static readonly (byte Spares, byte Grenades, byte Pistol, BodyArmourTier Helmet, BodyArmourTier Vest,
		ArmourModules Modules)[] RoleKits =
	{
		// Rifleman: 4 magazines, 2 grenades, 2 pistol magazines, standard helmet, light vest — 13.3 kg, 0.96.
		(4, 2, 2, BodyArmourTier.Light, BodyArmourTier.Light, ArmourModules.None),

		// Marksman: 5 magazines, 1 grenade, 2 pistol magazines, standard helmet, neck collar — 13.5 kg, 0.95.
		(5, 1, 2, BodyArmourTier.Light, BodyArmourTier.None, ArmourModules.Neck),

		// Anti-armour: 3 shell carriers, 2 grenades, 2 pistol magazines, standard helmet, medium vest — 20.3 kg, 0.82.
		(3, 2, 2, BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.None),
	};

	/// <summary>
	/// <paramref name="role"/>'s kit (§8): its build, its rig and its armour. The hammer's
	/// and the pistol's ids and the old form's fields are left at zero — they are the
	/// catalog's, and <c>WeaponCatalog.Sanitize</c> fills them in.
	/// </summary>
	public static LoadoutSelection RoleKit(BotRole role)
	{
		int index = (int)role < RoleKits.Length ? (int)role : 0;
		var spec = RoleKits[index];
		PrimaryBuild build = BuildOf((BotRole)index);
		return new LoadoutSelection
		{
			Build = build,
			Helmet = spec.Helmet,
			Armour = spec.Vest,
			Modules = spec.Modules,
			Rig = Rig.Of(spec.Spares, spec.Grenades, spec.Pistol, build.HasDrum),
		};
	}

	/// <summary>
	/// The kit a bot in <paramref name="role"/> spawns in under <paramref name="kits"/>: the
	/// role's kit under <see cref="BotKits.Role"/>; under <see cref="BotKits.Default"/>,
	/// <paramref name="defaultKit"/> — the default kit — with the role's build, its rig's
	/// spares converted to the build's where they sit (<see cref="Rig.Convert"/>), which is
	/// what a legacy bot carries (D70 (a)). Not yet sanitized: the catalog's ids are filled
	/// in by <c>WeaponCatalog.Sanitize</c>.
	/// </summary>
	public static LoadoutSelection KitFor(BotKits kits, BotRole role, in LoadoutSelection defaultKit)
	{
		if (kits == BotKits.Role)
		{
			return RoleKit(role);
		}

		PrimaryBuild build = BuildOf(role);
		LoadoutSelection kit = defaultKit;
		kit.Rig = Rig.Convert(defaultKit.Rig, defaultKit.Build, build, out _);
		kit.Build = build;
		return kit;
	}

	/// <summary>
	/// What a locker runner asks for (§8): the anti-armour role's kit under
	/// <paramref name="kits"/>, which <see cref="KitFor"/> gives any bot of that role.
	/// </summary>
	public static LoadoutSelection RunnerKit(BotKits kits, in LoadoutSelection defaultKit) =>
		KitFor(kits, BotRole.AntiArmour, defaultKit);
}
