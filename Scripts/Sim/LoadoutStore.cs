using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Gdpyr.Sim.Agent;

namespace Gdpyr.Sim;

/// <summary>
/// The kits a player keeps between games (docs/LOADOUT_V2.md LR-D24, D59): the current kit,
/// which joining a side sends as the next spawn's, and four named presets.
/// </summary>
public sealed class SavedLoadouts
{
	public LoadoutSelection Current;
	public readonly LoadoutSelection[] Presets = new LoadoutSelection[LoadoutEditor.PresetCount];
	public readonly string[] Names = new string[LoadoutEditor.PresetCount];
}

/// <summary>
/// <c>user://loadouts.cfg</c> (#130), read and written as text so that <c>dotnet test</c>
/// answers for it: a Godot <c>ConfigFile</c> — sections, <c>key=value</c>, strings quoted —
/// whose kits are the agent API's v2 kit form (<see cref="AgentJson.WriteKitV2"/>,
/// docs/LOADOUT_V2.md §9), so a kit reads the same however it arrives and names its parts
/// rather than their bytes:
///
/// <code>
/// [loadouts]
/// version=1
/// current="{\"build\":{\"platform\":\"rifle\",…},\"armour\":{…},\"rig\":[…]}"
///
/// [preset_1]
/// name="Rifleman"
/// kit="{…}"
/// </code>
///
/// Reading never fails: a file that is not one, or of another version, is the defaults with
/// a note (the log line); a kit that does not read is the default kit with a note; a kit
/// that reads but no longer validates — a rule changed — is trimmed to one that does
/// (<see cref="Loadout.Sanitize(LoadoutSelection, PrimaryParts)"/>) and the note says what
/// changed (D61).
/// </summary>
public static class LoadoutStore
{
	public const string Path = "user://loadouts.cfg";

	/// <summary>The file's format. Another is read as the defaults, with a note.</summary>
	public const int Version = 1;

	private const string MainSection = "loadouts";

	/// <summary>The kits a new player starts with: the default kit, and four presets from §4.4's table and §8's role kits.</summary>
	public static SavedLoadouts Defaults()
	{
		var saved = new SavedLoadouts { Current = Loadout.DefaultKit };
		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			(saved.Names[i], saved.Presets[i]) = Seed(i);
		}

		return saved;
	}

	/// <summary>
	/// The presets a new file starts with (D59): the rifleman of the Kit tab's mockup (#127:
	/// four magazines), and the marksman, breacher and anti-armour kits of §4.4's table, each
	/// in an armour layer (docs/ARMOUR_LAYERS.md §5): the rifleman and the anti-armour medium,
	/// the marksman light, the breacher heavy.
	/// </summary>
	public static (string Name, LoadoutSelection Kit) Seed(int index)
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		switch (index)
		{
			case 0:
				kit.Rig = Rig.Of(RigItem.Primary, RigItem.Primary, RigItem.Primary, RigItem.Primary, RigItem.Pistol,
					RigItem.Pistol, RigItem.Empty, RigItem.Grenade, RigItem.Grenade, RigItem.Empty);
				return ("Rifleman", ArmourLayers.Wear(kit, BodyArmourTier.Medium));
			case 1:
				kit.Build = PrimaryBuild.Marksman;
				kit.Rig = Rig.Of(5, 1, 2);
				return ("Marksman", ArmourLayers.Wear(kit, BodyArmourTier.Light));
			case 2:
				kit.Build = PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact,
					PrimaryBuild.StockPistolGrip, PrimaryBuild.TubeShort);
				kit.Rig = Rig.Of(4, 4, 2);
				return ("Breacher", ArmourLayers.Wear(kit, BodyArmourTier.Heavy));
			default:
				kit.Build = PrimaryBuild.Hesh;
				kit.Rig = Rig.Of(3, 2, 2);
				return ("Anti-armour", ArmourLayers.Wear(kit, BodyArmourTier.Medium));
		}
	}

	// ---- writing -------------------------------------------------------------------------

	/// <summary>The file's text for <paramref name="saved"/>.</summary>
	public static string Write(SavedLoadouts saved, PrimaryParts parts)
	{
		ArgumentNullException.ThrowIfNull(saved);
		ArgumentNullException.ThrowIfNull(parts);
		var text = new StringBuilder();
		text.Append("; gdpyr's saved kits (docs/LOADOUT_V2.md LR-D24). Written by the loadout screen.\n");
		text.Append('[').Append(MainSection).Append("]\n\n");
		text.Append("version=").Append(Version).Append('\n');
		text.Append("current=").Append(Quote(KitText(saved.Current, parts))).Append("\n\n");
		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			string name = LoadoutEditor.CleanPresetName(saved.Names[i]);
			text.Append("[preset_").Append(i + 1).Append("]\n\n");
			text.Append("name=").Append(Quote(name.Length > 0 ? name : LoadoutEditor.DefaultPresetName(i))).Append('\n');
			text.Append("kit=").Append(Quote(KitText(saved.Presets[i], parts))).Append("\n\n");
		}

		return text.ToString();
	}

	/// <summary>One kit as the file keeps it: the v2 kit form's JSON.</summary>
	public static string KitText(in LoadoutSelection kit, PrimaryParts parts)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			AgentJson.WriteKitV2(writer, Loadout.Sanitize(kit, parts), parts);
			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>A <c>ConfigFile</c> string: quoted, with its backslashes and quotes escaped.</summary>
	public static string Quote(string value)
	{
		var quoted = new StringBuilder((value?.Length ?? 0) + 2);
		quoted.Append('"');
		foreach (char c in value ?? string.Empty)
		{
			switch (c)
			{
				case '\\': quoted.Append("\\\\"); break;
				case '"': quoted.Append("\\\""); break;
				case '\n': quoted.Append("\\n"); break;
				case '\t': quoted.Append("\\t"); break;
				case '\r': break;
				default: quoted.Append(c); break;
			}
		}

		return quoted.Append('"').ToString();
	}

	// ---- reading -------------------------------------------------------------------------

	/// <summary>
	/// Reads the file's text. <paramref name="notes"/> gets a line for everything that was not
	/// read as written: the whole file, a kit, a name. Null or empty text — no file yet — is
	/// the defaults with no note.
	/// </summary>
	public static SavedLoadouts Read(string text, PrimaryParts parts, ICollection<string> notes, string file = Path)
	{
		ArgumentNullException.ThrowIfNull(parts);
		file ??= Path;
		SavedLoadouts saved = Defaults();
		if (string.IsNullOrWhiteSpace(text))
		{
			return saved;
		}

		Dictionary<string, Dictionary<string, string>> sections;
		try
		{
			sections = Parse(text);
		}
		catch (FormatException e)
		{
			notes?.Add($"{file} is not a kit file ({e.Message}): the default kit");
			return saved;
		}

		if (!sections.TryGetValue(MainSection, out Dictionary<string, string> main)
			|| !main.TryGetValue("version", out string versionText))
		{
			notes?.Add($"{file} has no [{MainSection}] version: the default kit");
			return saved;
		}

		if (!int.TryParse(versionText, System.Globalization.NumberStyles.Integer,
				System.Globalization.CultureInfo.InvariantCulture, out int version) || version != Version)
		{
			notes?.Add($"{file} is version {versionText}, this build reads {Version}: the default kit");
			return saved;
		}

		if (main.TryGetValue("current", out string current))
		{
			saved.Current = ReadKit(current, parts, "the current kit", Loadout.DefaultKit, notes);
		}

		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			if (!sections.TryGetValue($"preset_{i + 1}", out Dictionary<string, string> preset))
			{
				continue;
			}

			if (preset.TryGetValue("name", out string name))
			{
				string clean = LoadoutEditor.CleanPresetName(name);
				saved.Names[i] = clean.Length > 0 ? clean : LoadoutEditor.DefaultPresetName(i);
			}

			if (preset.TryGetValue("kit", out string kit))
			{
				saved.Presets[i] = ReadKit(kit, parts, $"preset {i + 1} ({saved.Names[i]})", Loadout.DefaultKit, notes);
			}
		}

		return saved;
	}

	/// <summary>
	/// One kit from its JSON: as written when it validates; trimmed, with a note of what
	/// changed, when it reads but breaks a rule (D61); <paramref name="fallback"/>, with a
	/// note, when it does not read.
	/// </summary>
	public static LoadoutSelection ReadKit(string json, PrimaryParts parts, string what, in LoadoutSelection fallback,
		ICollection<string> notes)
	{
		LoadoutSelection read;
		string error;
		try
		{
			using JsonDocument document = JsonDocument.Parse(json ?? string.Empty);
			if (!AgentJson.TryReadKitV2(document.RootElement, parts, out read, out error))
			{
				notes?.Add($"{what} does not read ({error}): the default kit");
				return fallback;
			}
		}
		catch (JsonException e)
		{
			notes?.Add($"{what} is not a kit ({e.Message}): the default kit");
			return fallback;
		}

		LoadoutSelection sane = Loadout.Sanitize(read, parts);
		string changed = Changes(read, sane, parts);
		if (changed.Length > 0)
		{
			notes?.Add($"{what} no longer fits the rules and was trimmed: {changed}");
		}

		return sane;
	}

	/// <summary>What trimming changed, part by part: <c>build .308 … → …; rig ▣▣… → …</c>; empty for nothing.</summary>
	public static string Changes(in LoadoutSelection before, in LoadoutSelection after, PrimaryParts parts)
	{
		var changes = new List<string>(4);
		if (before.Build != after.Build)
		{
			changes.Add($"build {Describe(before.Build, parts)} → {PrimaryBuild.Describe(after.Build, parts)}");
		}

		if (before.Rig != after.Rig)
		{
			changes.Add($"rig {before.Rig} → {after.Rig}");
		}

		// Armour written as pieces before the layers (docs/ARMOUR_LAYERS.md §6) is worn as the
		// layer its vest names, and the note says which pieces became which layer.
		if (before.Helmet != after.Helmet || before.Armour != after.Armour || before.Modules != after.Modules)
		{
			changes.Add($"armour {ArmourLayers.DescribePieces(before.Helmet, before.Armour, before.Modules)}"
				+ $" → {ArmourLayers.NameOf(after.Armour)}");
		}

		return string.Join("; ", changes);
	}

	private static string Describe(in PrimaryBuild build, PrimaryParts parts) =>
		PrimaryBuild.IsValid(build, parts) ? PrimaryBuild.Describe(build, parts) : build.ToString();

	/// <summary>
	/// The sections of a <c>ConfigFile</c>'s text, each a key's raw value with a string's quotes
	/// and escapes taken off. Comments (<c>;</c>, <c>#</c>) and blank lines are skipped; a
	/// line that is neither a section, a key nor a comment is a <see cref="FormatException"/>.
	/// </summary>
	public static Dictionary<string, Dictionary<string, string>> Parse(string text)
	{
		var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
		Dictionary<string, string> section = null;
		int number = 0;
		foreach (string raw in (text ?? string.Empty).Split('\n'))
		{
			number++;
			string line = raw.Trim();
			if (line.Length == 0 || line[0] == ';' || line[0] == '#')
			{
				continue;
			}

			if (line[0] == '[')
			{
				if (line[^1] != ']' || line.Length < 3)
				{
					throw new FormatException($"line {number}: a section is [name]");
				}

				string name = line[1..^1].Trim();
				if (!sections.TryGetValue(name, out section))
				{
					section = new Dictionary<string, string>(StringComparer.Ordinal);
					sections[name] = section;
				}

				continue;
			}

			int equals = line.IndexOf('=');
			if (equals <= 0 || section == null)
			{
				throw new FormatException($"line {number}: expected key=value inside a section");
			}

			section[line[..equals].Trim()] = Unquote(line[(equals + 1)..].Trim(), number);
		}

		return sections;
	}

	private static string Unquote(string value, int line)
	{
		if (value.Length == 0 || value[0] != '"')
		{
			return value;
		}

		var text = new StringBuilder(value.Length);
		for (int i = 1; i < value.Length; i++)
		{
			char c = value[i];
			if (c == '"')
			{
				if (i != value.Length - 1)
				{
					throw new FormatException($"line {line}: text after a string's closing quote");
				}

				return text.ToString();
			}

			if (c == '\\' && i + 1 < value.Length)
			{
				char next = value[++i];
				text.Append(next switch
				{
					'n' => '\n',
					't' => '\t',
					_ => next,
				});
				continue;
			}

			text.Append(c);
		}

		throw new FormatException($"line {line}: a string with no closing quote");
	}
}
