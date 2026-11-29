using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What the loadout screen (#126–#130) added to its model: a key for every armour chip and
/// quick fill (#127, #128), the Presets tab's keys, names and the header's preset (#130),
/// the rig's drag previews and the tray's greyed cards (#128).
/// </summary>
public class LoadoutEditorScreenTests
{
	private const RigItem E = RigItem.Empty;
	private const RigItem P = RigItem.Primary;
	private const RigItem M = RigItem.Pistol;
	private const RigItem G = RigItem.Grenade;

	private static readonly EditorCatalog Catalog = EditorCatalog.Plan();

	private static LoadoutEditor Opened(LoadoutSelection? kit = null, EditorMode mode = EditorMode.NextSpawn)
	{
		var editor = new LoadoutEditor(Catalog);
		editor.Open(mode, kit ?? Loadout.DefaultKit, 1);
		return editor;
	}

	// ---- keys ---------------------------------------------------------------------------------

	[Theory]
	[InlineData(Key.H, EditorAction.CycleHelmet)]
	[InlineData(Key.V, EditorAction.CycleVest)]
	[InlineData(Key.N, EditorAction.ToggleNeck)]
	[InlineData(Key.A, EditorAction.ToggleArms)]
	[InlineData(Key.G, EditorAction.ToggleGroin)]
	[InlineData(Key.T, EditorAction.ToggleLegs)]
	[InlineData(Key.R, EditorAction.DefaultRig)]
	[InlineData(Key.X, EditorAction.EmptyRig)]
	[InlineData(Key.F, EditorAction.FillChest)]
	public void TheKitTab_HasAKeyForEveryChipAndQuickFill(Key key, EditorAction action) =>
		Assert.Equal(action, Opened().ActionOf(key));

	[Theory]
	[InlineData(Key.Up, EditorAction.PresetPrevious)]
	[InlineData(Key.Down, EditorAction.PresetNext)]
	[InlineData(Key.Space, EditorAction.LoadPreset)]
	[InlineData(Key.S, EditorAction.StorePreset)]
	[InlineData(Key.F2, EditorAction.RenamePreset)]
	[InlineData(Key.Delete, EditorAction.DeletePreset)]
	[InlineData(Key.Enter, EditorAction.Confirm)]
	[InlineData(Key.H, EditorAction.None)]
	public void ThePresetsTab_HasItsOwnKeys(Key key, EditorAction action)
	{
		LoadoutEditor editor = Opened();
		editor.SelectTab(EditorTab.Presets);
		Assert.Equal(action, editor.ActionOf(key));
	}

	[Fact]
	public void TheArmourKeys_StepTheHelmetAndVest_AndToggleTheModules()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(BodyArmourTier.Light, editor.Kit.Helmet);
		editor.Apply(EditorAction.CycleHelmet);
		Assert.Equal(BodyArmourTier.Heavy, editor.Kit.Helmet);
		editor.Apply(EditorAction.CycleHelmet);
		Assert.Equal(BodyArmourTier.None, editor.Kit.Helmet);
		editor.Apply(EditorAction.CycleHelmet);
		Assert.Equal(BodyArmourTier.Light, editor.Kit.Helmet);

		BodyArmourTier[] vests = { BodyArmourTier.Light, BodyArmourTier.Medium, BodyArmourTier.Heavy, BodyArmourTier.None };
		foreach (BodyArmourTier vest in vests)
		{
			Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.CycleVest));
			Assert.Equal(vest, editor.Kit.Armour);
		}

		editor.Apply(EditorAction.ToggleNeck);
		editor.Apply(EditorAction.ToggleArms);
		editor.Apply(EditorAction.ToggleGroin);
		editor.Apply(EditorAction.ToggleLegs);
		Assert.Equal(ArmourModules.All, editor.Kit.Modules);
		editor.Apply(EditorAction.ToggleArms);
		Assert.Equal(ArmourModules.Neck | ArmourModules.Groin | ArmourModules.Legs, editor.Kit.Modules);
	}

	// ---- presets ------------------------------------------------------------------------------

	[Fact]
	public void ThePresets_HaveNames_AndTheHeaderKnowsWhichOneTheKitCameFrom()
	{
		LoadoutEditor editor = Opened();
		SavedLoadouts saved = LoadoutStore.Defaults();
		editor.LoadPresets(saved.Presets, saved.Names);
		Assert.Equal("Rifleman", editor.PresetNames[0]);
		Assert.Equal(-1, editor.ActivePreset);

		Assert.Equal(EditorOutcome.Edited, editor.UsePreset(2));
		Assert.Equal(2, editor.ActivePreset);
		Assert.Equal(saved.Presets[2], editor.Kit);
		Assert.False(editor.PresetEdited);
		Assert.Equal("Breacher", editor.Message);

		editor.Apply(EditorAction.CycleVest);
		Assert.True(editor.PresetEdited);

		// Opening on a preset's kit names it.
		editor.Close();
		editor.Open(EditorMode.SavedKit, saved.Presets[1]);
		Assert.Equal(1, editor.ActivePreset);
	}

	[Fact]
	public void SaveAs_KeepsTheKitUnderAName_AndRenameAndDeleteChangeOnlyTheRow()
	{
		LoadoutEditor editor = Opened();
		editor.Apply(EditorAction.CycleVest);
		Assert.Equal(EditorOutcome.PresetsChanged, editor.StorePreset(3, "  Light vest  "));
		Assert.Equal("Light vest", editor.PresetNames[3]);
		Assert.Equal(editor.Kit, editor.Presets[3]);
		Assert.Equal(3, editor.ActivePreset);
		Assert.Equal(3, editor.PresetFocus);
		Assert.Equal(EditorOutcome.None, editor.StorePreset(3, "Light vest"));

		Assert.Equal(EditorOutcome.PresetsChanged, editor.RenamePreset(3, "Scout"));
		Assert.Equal("Scout", editor.PresetNames[3]);
		Assert.Equal(EditorOutcome.PresetsChanged, editor.RenamePreset(3, "   "));
		Assert.Equal("Preset 4", editor.PresetNames[3]);

		Assert.Equal(EditorOutcome.PresetsChanged, editor.Apply(EditorAction.DeletePreset));
		Assert.Equal(Catalog.DefaultKit, editor.Presets[3]);
		Assert.Equal(-1, editor.ActivePreset);
		Assert.False(editor.IsEnabled(EditorAction.DeletePreset));
		Assert.Equal(EditorOutcome.RenamePreset, editor.Apply(EditorAction.RenamePreset));
	}

	[Fact]
	public void ThePresetFocus_RunsOverTheFourRows()
	{
		LoadoutEditor editor = Opened();
		editor.SelectTab(EditorTab.Presets);
		Assert.False(editor.IsEnabled(EditorAction.PresetPrevious));
		for (int i = 1; i < LoadoutEditor.PresetCount; i++)
		{
			Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PresetNext));
			Assert.Equal(i, editor.PresetFocus);
		}

		Assert.False(editor.IsEnabled(EditorAction.PresetNext));
		Assert.Equal(EditorOutcome.Edited, editor.FocusPreset(0));
		Assert.Equal(EditorOutcome.None, editor.FocusPreset(9));
	}

	// ---- the rig's drag previews and the tray -------------------------------------------------

	[Fact]
	public void DraggingOverASlot_PreviewsTheKitTheDropWouldLeave()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.HoverPlace(M, Rig.W1));
		Assert.Equal(M, editor.Preview.Value.Rig[Rig.W1]);
		Assert.True(editor.PreviewReadout.WeightKg < editor.Readout.WeightKg);
		Assert.Equal(EditorOutcome.None, editor.HoverPlace(M, Rig.W1));

		// A fifth grenade is refused, and refused previews nothing.
		LoadoutEditor full = Opened(new LoadoutSelection { Build = PrimaryBuild.Default, Rig = Rig.Of(P, P, P, P, G, G, G, G, E, E) });
		Assert.Equal(EditorOutcome.Edited, full.HoverPlace(M, Rig.W5));
		Assert.NotNull(full.Preview);
		Assert.Equal(EditorOutcome.Edited, full.HoverPlace(G, Rig.W5));
		Assert.Null(full.Preview);

		Assert.Equal(EditorOutcome.Edited, editor.HoverMove(Rig.W2, Rig.W1));
		Assert.Equal(G, editor.Preview.Value.Rig[Rig.W1]);
		Assert.Equal(E, editor.Preview.Value.Rig[Rig.W2]);
		Assert.Equal(EditorOutcome.Edited, editor.ClearHover());
		Assert.Null(editor.Preview);
	}

	[Fact]
	public void TheTraysCards_GreyOutAtFourGrenades_TwoDrums_AndNoPrimary()
	{
		LoadoutEditor editor = Opened(new LoadoutSelection
		{
			Build = PrimaryBuild.Default,
			Rig = Rig.Of(P, P, P, P, G, G, G, G, E, E),
		});
		Assert.False(editor.TrayAvailable(G, out string grenades));
		Assert.Equal("4 grenades at most", grenades);
		Assert.True(editor.TrayAvailable(M, out _));
		Assert.True(editor.TrayAvailable(P, out _));

		PrimaryBuild drum = PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
			PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);
		LoadoutEditor drums = Opened(new LoadoutSelection { Build = drum, Rig = Rig.Of(P, P, P, P) });
		Assert.False(drums.TrayAvailable(P, out string twoDrums));
		Assert.Equal("2 drums at most", twoDrums);
		drums.EmptySlot(Rig.C3);
		Assert.True(drums.TrayAvailable(P, out _));

		LoadoutEditor none = Opened(new LoadoutSelection { Build = PrimaryBuild.None, Rig = Rig.Of(M, G) });
		Assert.False(none.TrayAvailable(P, out string noPrimary));
		Assert.Equal("no primary", noPrimary);
	}

	[Fact]
	public void TheTraysNames_FollowTheBuild()
	{
		Assert.Equal("magazine", LoadoutEditor.ItemNameOf(P, PrimaryBuild.Default));
		Assert.Equal("shell carrier", LoadoutEditor.ItemNameOf(P, PrimaryBuild.DefaultPump));
		Assert.Equal("pistol magazine", LoadoutEditor.ItemNameOf(M, PrimaryBuild.Default));
		Assert.Equal("grenade", LoadoutEditor.ItemNameOf(G, PrimaryBuild.Default));
	}

	[Theory]
	[InlineData("Rifleman", "Rifleman")]
	[InlineData("  spaced  ", "spaced")]
	[InlineData("bell\u0007name", "bellname")]
	[InlineData("", "")]
	[InlineData(null, "")]
	public void PresetNames_AreCleaned(string name, string clean) =>
		Assert.Equal(clean, LoadoutEditor.CleanPresetName(name));
}
