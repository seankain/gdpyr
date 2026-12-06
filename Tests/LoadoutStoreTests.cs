using System.Collections.Generic;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// <c>user://loadouts.cfg</c> (docs/LOADOUT_V2.md LR-D24, #130): the current kit and four named
/// presets round-trip; a missing, corrupt or older file reads as the defaults with a note and
/// never fails; a kit that reads but breaks a rule is trimmed and the note says what changed
/// (D61); names are cleaned.
/// </summary>
public class LoadoutStoreTests
{
	private static PrimaryParts Parts => PrimaryParts.Plan;

	private static SavedLoadouts Sample()
	{
		SavedLoadouts saved = LoadoutStore.Defaults();
		saved.Current = LoadoutStore.Seed(2).Kit;
		LoadoutSelection drums = Loadout.DefaultKit;
		drums.Build = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum, FireMode.Semi);
		drums.Rig = Rig.Of(2, 2, 2, drums: true);
		drums.Helmet = BodyArmourTier.Heavy;
		drums.Armour = BodyArmourTier.Heavy;
		drums.Modules = ArmourModules.All;
		saved.Presets[3] = drums;
		saved.Names[3] = "Drum \"gunner\" \\ two";
		return saved;
	}

	[Fact]
	public void TheDefaults_AreTheDefaultKit_AndFourNamedValidPresets()
	{
		SavedLoadouts saved = LoadoutStore.Defaults();
		Assert.Equal(Loadout.DefaultKit, saved.Current);
		Assert.Equal(new[] { "Rifleman", "Marksman", "Breacher", "Anti-armour" }, saved.Names);
		Assert.All(saved.Presets, kit => Assert.True(Loadout.IsValid(kit, Parts)));

		// §4.4's kits, each in an armour layer (docs/ARMOUR_LAYERS.md §5): the rifleman and the
		// anti-armour medium, the marksman light, the breacher heavy.
		Assert.Equal(new[] { BodyArmourTier.Medium, BodyArmourTier.Light, BodyArmourTier.Heavy, BodyArmourTier.Medium },
			System.Array.ConvertAll(saved.Presets, kit => ArmourLayers.LayerOf(kit)));
		Assert.Equal(20.10f, Loadout.WeightKg(saved.Presets[0], Parts), 3);
		Assert.Equal(15.94f, Loadout.WeightKg(saved.Presets[1], Parts), 3);
		Assert.Equal(26.416f, Loadout.WeightKg(saved.Presets[2], Parts), 3);
		Assert.Equal(24.15f, Loadout.WeightKg(saved.Presets[3], Parts), 3);
	}

	/// <summary>
	/// A kit is written with its armour layer's name (docs/ARMOUR_LAYERS.md §6), its pieces
	/// following from it.
	/// </summary>
	[Fact]
	public void AKitsArmour_IsWrittenAsItsLayersName()
	{
		Assert.Contains("\"armour\":\"light\"", LoadoutStore.KitText(Loadout.DefaultKit, Parts));
		Assert.Contains("\"armour\":\"medium\"", LoadoutStore.KitText(LoadoutStore.Seed(0).Kit, Parts));
		Assert.Contains("\"armour\":\"heavy\"", LoadoutStore.KitText(LoadoutStore.Seed(2).Kit, Parts));
	}

	/// <summary>
	/// A file written before the layers names the pieces (docs/ARMOUR_LAYERS.md §6): the kit is
	/// worn in the layer its vest names — the light layer for no vest — and the note says which
	/// pieces became which layer.
	/// </summary>
	[Theory]
	[InlineData("{\"helmet\":\"standard\",\"vest\":\"none\",\"modules\":[]}", BodyArmourTier.Light,
		"armour standard helmet → light")]
	[InlineData("{\"helmet\":\"standard\",\"vest\":\"medium\",\"modules\":[\"neck\",\"groin\"]}", BodyArmourTier.Medium,
		"armour standard helmet · medium vest · neck · groin → medium")]
	[InlineData("{\"helmet\":\"none\",\"vest\":\"heavy\",\"modules\":[]}", BodyArmourTier.Heavy,
		"armour heavy vest → heavy")]
	public void AKitWrittenAsPieces_IsWornAsItsVestsLayer_WithANote(string armour, BodyArmourTier layer, string says)
	{
		string text = LoadoutStore.KitText(Loadout.DefaultKit, Parts).Replace("\"armour\":\"light\"", $"\"armour\":{armour}");
		var notes = new List<string>();
		LoadoutSelection read = LoadoutStore.ReadKit(text, Parts, "the current kit", Loadout.DefaultKit, notes);

		Assert.Equal(ArmourLayers.Wear(Loadout.DefaultKit, layer), read);
		Assert.Single(notes);
		Assert.Contains("the current kit no longer fits the rules and was trimmed", notes[0]);
		Assert.Contains(says, notes[0]);
	}

	[Fact]
	public void AKitThatNamesALayer_ReadsAsIt_WithNoNote()
	{
		string text = LoadoutStore.KitText(Loadout.DefaultKit, Parts).Replace("\"armour\":\"light\"", "\"armour\":\"heavy\"");
		var notes = new List<string>();
		LoadoutSelection read = LoadoutStore.ReadKit(text, Parts, "the current kit", Loadout.DefaultKit, notes);

		Assert.Empty(notes);
		Assert.Equal(ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Heavy), read);
	}

	[Fact]
	public void AWrittenFile_ReadsBackAsWritten_WithNoNotes()
	{
		SavedLoadouts saved = Sample();
		string text = LoadoutStore.Write(saved, Parts);
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(text, Parts, notes);

		Assert.Empty(notes);
		Assert.Equal(saved.Current, read.Current);
		Assert.Equal(saved.Presets, read.Presets);
		Assert.Equal(saved.Names, read.Names);
	}

	[Fact]
	public void TheFile_IsAConfigFile_WithAVersionAndASectionAPreset()
	{
		string text = LoadoutStore.Write(Sample(), Parts);
		Dictionary<string, Dictionary<string, string>> sections = LoadoutStore.Parse(text);
		Assert.Equal("1", sections["loadouts"]["version"]);
		Assert.StartsWith("{\"build\":{\"platform\":\"pump\"", sections["loadouts"]["current"]);
		for (int i = 1; i <= LoadoutEditor.PresetCount; i++)
		{
			Assert.True(sections.ContainsKey($"preset_{i}"));
		}

		Assert.Equal("Drum \"gunner\" \\ two", sections["preset_4"]["name"]);
		Assert.Contains("name=\"Drum \\\"gunner\\\" \\\\ two\"", text);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   \n")]
	public void NoFile_IsTheDefaults_WithNothingToSay(string text)
	{
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(text, Parts, notes);
		Assert.Empty(notes);
		Assert.Equal(Loadout.DefaultKit, read.Current);
		Assert.Equal(LoadoutStore.Defaults().Presets, read.Presets);
	}

	[Theory]
	[InlineData("garbage that is not a config file")]
	[InlineData("[loadouts\nversion=1")]
	[InlineData("[loadouts]\nversion=1\ncurrent=\"{unterminated")]
	[InlineData("version=1\n")]
	[InlineData("[other]\nkey=1\n")]
	[InlineData("\u0000\u0001\u0002")]
	public void ACorruptFile_IsTheDefaults_WithANote(string text)
	{
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(text, Parts, notes);
		Assert.Single(notes);
		Assert.Equal(Loadout.DefaultKit, read.Current);
		Assert.Equal(LoadoutStore.Defaults().Names, read.Names);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("2")]
	[InlineData("one")]
	public void AnotherVersion_IsTheDefaults_WithANote(string version)
	{
		string text = LoadoutStore.Write(Sample(), Parts).Replace("version=1", $"version={version}");
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(text, Parts, notes);
		Assert.Single(notes);
		Assert.Contains($"version {version}", notes[0]);
		Assert.Equal(Loadout.DefaultKit, read.Current);
	}

	[Fact]
	public void AKitThatDoesNotRead_IsTheDefaultKit_WithANote_AndTheRestIsKept()
	{
		SavedLoadouts saved = Sample();
		string text = LoadoutStore.Write(saved, Parts);
		string current = LoadoutStore.Quote(LoadoutStore.KitText(saved.Current, Parts));
		text = text.Replace($"current={current}", "current=\"{\\\"build\\\":{\\\"receiver\\\":\\\"9mm\\\"}}\"");

		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(text, Parts, notes);
		Assert.Single(notes);
		Assert.Contains("the current kit does not read", notes[0]);
		Assert.Equal(Loadout.DefaultKit, read.Current);
		Assert.Equal(saved.Presets, read.Presets);
	}

	/// <summary>D61: a kit that breaks a rule — five grenades, a compact pump over the full tube — is trimmed and the note names what changed.</summary>
	[Fact]
	public void AKitThatNoLongerFits_IsTrimmed_AndTheNoteSaysWhatChanged()
	{
		const string fiveGrenades = "{\"build\":{\"platform\":\"pump\",\"receiver\":\"12ga\",\"barrel\":\"compact\","
			+ "\"stock\":\"full\",\"tube\":\"full\"},\"armour\":{\"helmet\":\"standard\",\"vest\":\"none\",\"modules\":[]},"
			+ "\"rig\":[\"grenade\",\"grenade\",\"grenade\",\"grenade\",\"grenade\",null,null,null,null,null]}";
		var notes = new List<string>();
		LoadoutSelection read = LoadoutStore.ReadKit(fiveGrenades, Parts, "preset 1", Loadout.DefaultKit, notes);

		Assert.True(Loadout.IsValid(read, Parts));
		Assert.Equal(PrimaryBuild.TubeShort, read.Build.Tube);
		Assert.Equal(Rig.MaxGrenades, read.Rig.Count(RigItem.Grenade));
		Assert.Single(notes);
		Assert.Contains("preset 1 no longer fits the rules and was trimmed", notes[0]);
		Assert.Contains("build", notes[0]);
		Assert.Contains("rig", notes[0]);
	}

	[Fact]
	public void Names_AreCleaned_AndAnEmptyOneIsTheSlotsDefault()
	{
		SavedLoadouts saved = Sample();
		saved.Names[0] = "  a name far longer than the header's picker has room for  ";
		saved.Names[1] = "\u0007\t\n";
		saved.Names[2] = "tabbed\tname";
		var notes = new List<string>();
		SavedLoadouts read = LoadoutStore.Read(LoadoutStore.Write(saved, Parts), Parts, notes);

		Assert.Empty(notes);
		Assert.Equal("a name far longer than t", read.Names[0]);
		Assert.Equal(LoadoutEditor.PresetNameLength, read.Names[0].Length);
		Assert.Equal("Preset 2", read.Names[1]);
		Assert.Equal("tabbedname", read.Names[2]);
	}

	[Fact]
	public void AHostileKit_IsWrittenAsTheKitTheRulesAllow()
	{
		LoadoutSelection hostile = Loadout.DefaultKit;
		hostile.Build.Optic = 200;
		hostile.Rig = new Rig(0xFFFFF);
		hostile.Modules = (ArmourModules)0xFF;
		var notes = new List<string>();
		LoadoutSelection read = LoadoutStore.ReadKit(LoadoutStore.KitText(hostile, Parts), Parts, "kit",
			Loadout.DefaultKit, notes);
		Assert.Empty(notes);
		Assert.Equal(Loadout.Sanitize(hostile, Parts), read);
	}
}
