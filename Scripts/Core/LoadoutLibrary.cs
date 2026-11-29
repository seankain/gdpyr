using System;
using System.Collections.Generic;
using Gdpyr.Sim;
using Godot;

namespace Gdpyr.Core;

/// <summary>
/// The kits this player keeps between games (docs/LOADOUT_V2.md LR-D24, #130): the current
/// kit and four named presets, in <c>user://loadouts.cfg</c>. Read once, the first time
/// anything asks, and written whenever the loadout screen saves; the format and every rule
/// for a file that does not read are <see cref="LoadoutStore"/>'s, which <c>dotnet test</c>
/// answers for.
///
/// Joining a side sends <see cref="Current"/> as the next spawn's kit (D60), so the first
/// spawn is the one built in the main menu — for a session the menu started
/// (<see cref="SendOnJoin"/>). A command line that named a mode is the harness's road, as it
/// is for the menu itself (<c>MainMenu</c>), and spawns the default kit it always has.
/// </summary>
public static class LoadoutLibrary
{
	/// <summary>Set to another file for the engine checks, so they never read a player's own kits.</summary>
	public const string PathVariable = "GDPYR_LOADOUTS";

	private static SavedLoadouts _saved;

	/// <summary>Where the kits are kept: <c>user://loadouts.cfg</c>, or <see cref="PathVariable"/>'s file.</summary>
	public static string Path
	{
		get
		{
			string overridden = System.Environment.GetEnvironmentVariable(PathVariable);
			return string.IsNullOrWhiteSpace(overridden) ? LoadoutStore.Path : overridden;
		}
	}

	/// <summary>Whether joining a side sends the current kit: set by the main menu when it is shown.</summary>
	public static bool SendOnJoin { get; set; }

	/// <summary>What reading the file had to say (D61: what a trimmed kit lost), for the screen to show once.</summary>
	public static IReadOnlyList<string> Notes => _notes;

	private static readonly List<string> _notes = new();

	public static SavedLoadouts Saved => _saved ??= Load();

	/// <summary>The current kit: what the main menu's screen saves and joining a side sends.</summary>
	public static LoadoutSelection Current => WeaponCatalog.Sanitize(Saved.Current);

	/// <summary>Reads the file again, dropping what was read before. Never throws: a file that does not read is the defaults.</summary>
	public static SavedLoadouts Load()
	{
		_notes.Clear();
		string text = null;
		string path = Path;
		try
		{
			if (FileAccess.FileExists(path))
			{
				text = FileAccess.GetFileAsString(path);
				if (text.Length == 0 && FileAccess.GetOpenError() != Error.Ok)
				{
					_notes.Add($"{path} could not be opened ({FileAccess.GetOpenError()}): the default kit");
				}
			}
		}
		catch (Exception e)
		{
			_notes.Add($"{path} could not be read ({e.Message}): the default kit");
			text = null;
		}

		_saved = LoadoutStore.Read(text, WeaponCatalog.Parts, _notes, path);
		foreach (string note in _notes)
		{
			GD.Print($"[loadout] {note}");
		}

		return _saved;
	}

	/// <summary>Keeps <paramref name="kit"/> as the current kit and writes the file.</summary>
	public static void SaveCurrent(in LoadoutSelection kit)
	{
		Saved.Current = Loadout.Sanitize(kit, WeaponCatalog.Parts);
		Write();
	}

	/// <summary>Keeps the presets and their names and writes the file.</summary>
	public static void SavePresets(ReadOnlySpan<LoadoutSelection> presets, ReadOnlySpan<string> names)
	{
		SavedLoadouts saved = Saved;
		for (int i = 0; i < LoadoutEditor.PresetCount; i++)
		{
			if (i < presets.Length)
			{
				saved.Presets[i] = Loadout.Sanitize(presets[i], WeaponCatalog.Parts);
			}

			if (i < names.Length)
			{
				saved.Names[i] = names[i];
			}
		}

		Write();
	}

	/// <summary>Writes the file; a failure is logged and the kits stay as they are in memory.</summary>
	public static bool Write()
	{
		string path = Path;
		try
		{
			using FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
			if (file == null)
			{
				GD.PrintErr($"[loadout] could not write {path}: {FileAccess.GetOpenError()}");
				return false;
			}

			file.StoreString(LoadoutStore.Write(Saved, WeaponCatalog.Parts));
			return true;
		}
		catch (Exception e)
		{
			GD.PrintErr($"[loadout] could not write {path}: {e.Message}");
			return false;
		}
	}
}
