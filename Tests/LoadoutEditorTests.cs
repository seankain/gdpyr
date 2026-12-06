using System;
using Gdpyr.Sim;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The loadout screen's model (docs/LOADOUT_V2.md §7, LR-D1, LR-D12, LR-D23, #118): every
/// action's enabled state, each mode's primary action, the mode on entering and leaving
/// reach, death, side change and round end, the rig's drag targets, and a kit that is
/// valid after every edit.
/// </summary>
public class LoadoutEditorTests
{
	private const RigItem E = RigItem.Empty;
	private const RigItem P = RigItem.Primary;
	private const RigItem M = RigItem.Pistol;
	private const RigItem G = RigItem.Grenade;
	private const byte Team = 1;

	private static readonly EditorCatalog Catalog = EditorCatalog.Plan();
	private static PrimaryParts Parts => Catalog.Parts;

	private static readonly float InReach = SimConfig.LockerReachMeters * 0.5f;
	private const float Away = 30f;

	private static LoadoutEditor Opened(EditorMode mode = EditorMode.NextSpawn, LoadoutSelection? kit = null)
	{
		var editor = new LoadoutEditor(Catalog);
		editor.Open(mode, kit ?? Loadout.DefaultKit, Team);
		return editor;
	}

	private static EditorSituation Situation(bool alive = true, float locker = Away, bool groundForce = true,
		bool awaitingRole = false, bool roundEnded = false, byte team = Team) =>
		new(alive, groundForce, awaitingRole, roundEnded, locker, team);

	private static void AssertValid(LoadoutEditor editor)
	{
		LoadoutSelection kit = editor.Kit;
		Assert.True(PrimaryBuild.IsValid(kit.Build, Parts), kit.Build.ToString());
		Assert.True(Rig.Fits(kit.Rig, kit.Build), $"{kit.Rig} for {kit.Build}");
		Assert.True(Loadout.IsValid(kit, Parts));
	}

	// ---- opening and the modes' primary actions -----------------------------------------

	[Fact]
	public void ANewEditor_HoldsTheDefaultKit_AndIsClosed()
	{
		var editor = new LoadoutEditor(Catalog);
		Assert.False(editor.IsOpen);
		Assert.Equal(Loadout.DefaultKit, editor.Kit);
		Assert.False(editor.IsEnabled(EditorAction.Confirm));
		Assert.Equal(EditorOutcome.None, editor.Apply(EditorAction.Close));
	}

	[Fact]
	public void Opening_TrimsAKitTheRulesWouldNot_AndStartsOnTheKitTab()
	{
		LoadoutSelection hostile = Loadout.DefaultKit;
		hostile.Build.Optic = 99;
		hostile.Rig = Rig.Of(G, G, G, G, G, G);
		LoadoutEditor editor = Opened(kit: hostile);
		AssertValid(editor);
		Assert.Equal(EditorTab.Kit, editor.Tab);
		Assert.Equal(editor.Kit, editor.Opened);
		Assert.Equal(Rig.C1, editor.Focus);
	}

	[Fact]
	public void SavedKit_Saves_AndStaysOpen_WithTheSavedKitAsTheBaseline()
	{
		LoadoutEditor editor = Opened(EditorMode.SavedKit);
		Assert.Equal("Save", editor.ConfirmLabel);
		Assert.Equal(EditorOutcome.Edited, editor.ChooseArmour(BodyArmourTier.Medium));
		Assert.True(editor.IsEnabled(EditorAction.Revert));

		Assert.Equal(EditorOutcome.Save, editor.Apply(EditorAction.Confirm));
		Assert.True(editor.IsOpen);
		Assert.Equal(editor.Kit, editor.Opened);
		Assert.False(editor.IsEnabled(EditorAction.Revert));
	}

	[Fact]
	public void NextSpawn_SavesForTheNextSpawn_AndCloses()
	{
		LoadoutEditor editor = Opened(EditorMode.NextSpawn);
		Assert.Equal("Save for next spawn", editor.ConfirmLabel);
		Assert.Equal(EditorOutcome.SetNextSpawn, editor.Apply(EditorAction.Confirm));
		Assert.False(editor.IsOpen);
	}

	[Fact]
	public void TakeNow_AsksTheLocker_ThenClosesOnYes_OrSaysWhyOnNo()
	{
		LoadoutEditor editor = Opened(EditorMode.TakeNow);
		Assert.Equal("Take kit", editor.ConfirmLabel);
		Assert.Equal(EditorOutcome.AskLocker, editor.Apply(EditorAction.Confirm));
		Assert.True(editor.Awaiting);
		Assert.False(editor.IsEnabled(EditorAction.Confirm));
		Assert.Equal("asking the locker…", editor.StatusLine);

		Assert.Equal(EditorOutcome.Edited, editor.Answer(KitRefusal.TooSoon));
		Assert.True(editor.IsOpen);
		Assert.Equal(KitRefusal.TooSoon, editor.LastRefusal);
		Assert.Equal("refused (too_soon): one kit a quarter-second; take it again", editor.StatusLine);
		Assert.True(editor.IsEnabled(EditorAction.Confirm));

		Assert.Equal(EditorOutcome.AskLocker, editor.Apply(EditorAction.Confirm));
		Assert.Equal(EditorOutcome.Close, editor.Answer(KitRefusal.None));
		Assert.False(editor.IsOpen);

		// An answer nothing waits for does nothing.
		Assert.Equal(EditorOutcome.None, editor.Answer(KitRefusal.None));
	}

	[Fact]
	public void RevertDefaultAndClose_AreEnabledOnlyWhenTheyWouldDoSomething()
	{
		LoadoutEditor editor = Opened();
		Assert.False(editor.IsEnabled(EditorAction.Revert));
		Assert.False(editor.IsEnabled(EditorAction.Default));
		Assert.True(editor.IsEnabled(EditorAction.Close));
		Assert.True(editor.IsEnabled(EditorAction.NextTab));

		editor.ChooseArmour(BodyArmourTier.Heavy);
		Assert.True(editor.IsEnabled(EditorAction.Revert));
		Assert.True(editor.IsEnabled(EditorAction.Default));
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.Revert));
		Assert.Equal(Loadout.DefaultKit, editor.Kit);

		Assert.Equal(EditorOutcome.Close, editor.Apply(EditorAction.Close));
		Assert.False(editor.IsOpen);
	}

	// ---- the mode on entering and leaving reach, death, side change, round end ----------

	[Fact]
	public void LeavingReach_InTakeNow_SwitchesToNextSpawn_AndKeepsTheEdits()
	{
		LoadoutEditor editor = Opened(EditorMode.TakeNow);
		editor.ChooseArmour(BodyArmourTier.Medium);
		LoadoutSelection edited = editor.Kit;
		Assert.Equal(EditorOutcome.None, editor.Refresh(Situation(locker: InReach)));

		Assert.Equal(EditorOutcome.Edited, editor.Refresh(Situation(locker: Away)));
		Assert.True(editor.IsOpen);
		Assert.Equal(EditorMode.NextSpawn, editor.Mode);
		Assert.Equal(edited, editor.Kit);
		Assert.Equal("Save for next spawn", editor.ConfirmLabel);
	}

	[Fact]
	public void LeavingReach_WhileAsking_DropsTheWait()
	{
		LoadoutEditor editor = Opened(EditorMode.TakeNow);
		editor.Apply(EditorAction.Confirm);
		editor.Refresh(Situation(locker: Away));
		Assert.False(editor.Awaiting);
		Assert.Equal(EditorOutcome.None, editor.Answer(KitRefusal.None));
		Assert.True(editor.IsOpen);
	}

	[Fact]
	public void EnteringReach_InNextSpawn_AliveSwitchesToTakeNow()
	{
		LoadoutEditor editor = Opened(EditorMode.NextSpawn);
		Assert.Equal(EditorOutcome.None, editor.Refresh(Situation(locker: Away)));
		Assert.Equal(EditorOutcome.Edited, editor.Refresh(Situation(locker: InReach)));
		Assert.Equal(EditorMode.TakeNow, editor.Mode);

		// Dead beside a locker is still the next spawn's kit.
		LoadoutEditor dead = Opened(EditorMode.NextSpawn);
		Assert.Equal(EditorOutcome.None, dead.Refresh(Situation(alive: false, locker: InReach)));
		Assert.Equal(EditorMode.NextSpawn, dead.Mode);
	}

	[Fact]
	public void Death_ClosesTakeNow_ButNotNextSpawn()
	{
		LoadoutEditor take = Opened(EditorMode.TakeNow);
		Assert.Equal(EditorOutcome.Close, take.Refresh(Situation(alive: false, locker: InReach)));
		Assert.False(take.IsOpen);

		LoadoutEditor next = Opened(EditorMode.NextSpawn);
		Assert.Equal(EditorOutcome.None, next.Refresh(Situation(alive: false)));
		Assert.True(next.IsOpen);
	}

	[Theory]
	[InlineData(EditorMode.NextSpawn)]
	[InlineData(EditorMode.TakeNow)]
	public void SideChangeRoundEndAndTheRoleMenu_Close(EditorMode mode)
	{
		LoadoutEditor side = Opened(mode);
		Assert.Equal(EditorOutcome.Close, side.Refresh(Situation(locker: InReach, team: 2)));
		Assert.False(side.IsOpen);

		LoadoutEditor round = Opened(mode);
		Assert.Equal(EditorOutcome.Close, round.Refresh(Situation(locker: InReach, roundEnded: true)));

		LoadoutEditor role = Opened(mode);
		Assert.Equal(EditorOutcome.Close, role.Refresh(Situation(locker: InReach, awaitingRole: true)));

		LoadoutEditor strategist = Opened(mode);
		Assert.Equal(EditorOutcome.Close, strategist.Refresh(Situation(locker: InReach, groundForce: false)));
	}

	[Fact]
	public void TheSavedKit_IsNeverMovedByPlay()
	{
		LoadoutEditor editor = Opened(EditorMode.SavedKit);
		Assert.Equal(EditorOutcome.None, editor.Refresh(Situation(alive: false, groundForce: false, roundEnded: true)));
		Assert.True(editor.IsOpen);
		Assert.Equal(EditorMode.SavedKit, editor.Mode);
	}

	// ---- tabs and keys ----------------------------------------------------------------

	[Fact]
	public void TheTabs_AreKitPrimaryAndPresets_InTurn()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.NextTab));
		Assert.Equal(EditorTab.Primary, editor.Tab);
		editor.Apply(EditorAction.NextTab);
		Assert.Equal(EditorTab.Presets, editor.Tab);
		editor.Apply(EditorAction.NextTab);
		Assert.Equal(EditorTab.Kit, editor.Tab);
		Assert.Equal(EditorOutcome.None, editor.SelectTab(EditorTab.Kit));
	}

	[Fact]
	public void TheKeys_AreTheTabs()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorAction.Confirm, editor.ActionOf(Key.Enter));
		Assert.Equal(EditorAction.Revert, editor.ActionOf(Key.Backspace));
		Assert.Equal(EditorAction.Default, editor.ActionOf(Key.D));
		Assert.Equal(EditorAction.Close, editor.ActionOf(Key.Escape));
		Assert.Equal(EditorAction.NextTab, editor.ActionOf(Key.Tab));

		// The rig's keys on the Kit tab (D55).
		Assert.Equal(EditorAction.FocusNext, editor.ActionOf(Key.Right));
		Assert.Equal(EditorAction.FocusPrevious, editor.ActionOf(Key.Left));
		Assert.Equal(EditorAction.PlacePrimary, editor.ActionOf(Key.Key1));
		Assert.Equal(EditorAction.PlacePistol, editor.ActionOf(Key.Key2));
		Assert.Equal(EditorAction.PlaceGrenade, editor.ActionOf(Key.Key3));
		Assert.Equal(EditorAction.EmptySlot, editor.ActionOf(Key.Delete));
		Assert.Equal(EditorAction.FillChest, editor.ActionOf(Key.F));
		Assert.Equal(EditorAction.None, editor.ActionOf(Key.Q));

		// The bench's on the Primary tab.
		editor.SelectTab(EditorTab.Primary);
		Assert.Equal(EditorAction.PreviousPart, editor.ActionOf(Key.Q));
		Assert.Equal(EditorAction.NextPart, editor.ActionOf(Key.E));
		Assert.Equal(EditorAction.NextOption, editor.ActionOf(Key.Right));
		Assert.Equal(EditorAction.None, editor.ActionOf(Key.Key1));
	}

	// ---- the rig: focus, keys, drag targets, swap, empty, quick fills --------------------

	[Fact]
	public void TheFocus_RunsC1ToC4_ThenW1ToW6()
	{
		LoadoutEditor editor = Opened();
		Assert.False(editor.IsEnabled(EditorAction.FocusPrevious));
		var seen = new int[Rig.Slots];
		for (int i = 0; i < Rig.Slots; i++)
		{
			seen[i] = editor.Focus;
			if (i < Rig.Slots - 1)
			{
				Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.FocusNext));
			}
		}

		Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, seen);
		Assert.Equal("W6", Rig.SlotName(editor.Focus));
		Assert.False(editor.IsEnabled(EditorAction.FocusNext));
		Assert.Equal(EditorOutcome.Edited, editor.FocusSlot(Rig.C3));
		Assert.Equal(Rig.C3, editor.Focus);
	}

	[Fact]
	public void OneTwoThree_PutAnItemInTheFocus_AndDeleteEmptiesIt()
	{
		LoadoutEditor editor = Opened(kit: Empty(Loadout.DefaultKit));
		editor.FocusSlot(Rig.W4);
		Assert.True(editor.IsEnabled(EditorAction.PlacePistol));
		Assert.False(editor.IsEnabled(EditorAction.EmptySlot));

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PlacePistol));
		Assert.Equal(RigItem.Pistol, editor.Kit.Rig[Rig.W4]);
		Assert.False(editor.IsEnabled(EditorAction.PlacePistol));

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PlaceGrenade));
		Assert.Equal(RigItem.Grenade, editor.Kit.Rig[Rig.W4]);
		Assert.Equal("W4 pistol magazine returned to the tray", editor.Message);

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PlacePrimary));
		Assert.Equal(RigItem.Primary, editor.Kit.Rig[Rig.W4]);

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.EmptySlot));
		Assert.Equal(RigItem.Empty, editor.Kit.Rig[Rig.W4]);
	}

	[Fact]
	public void AnySlot_IsATarget_ForAnyItem_WithARifle()
	{
		LoadoutEditor editor = Opened();
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			foreach (RigItem item in new[] { P, M })
			{
				SlotTarget target = editor.Target(item, slot);
				Assert.True(target.Ok, $"{item} on {Rig.SlotName(slot)}");
				Assert.Equal(slot, target.First);
				Assert.Equal(slot, target.Last);
				Assert.Empty(target.Reason);
			}
		}
	}

	[Fact]
	public void ADrum_TargetsItsChestPair_AndIsRefusedOnTheCummerbund()
	{
		LoadoutEditor editor = Opened(kit: WithBuild(Loadout.DefaultKit, DrumBuild()));
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			SlotTarget target = editor.Target(P, slot);
			if (Rig.IsChest(slot))
			{
				Assert.True(target.Ok);
				Assert.Equal(slot & ~1, target.First);
				Assert.Equal((slot & ~1) + 1, target.Last);
			}
			else
			{
				Assert.False(target.Ok);
				Assert.Equal("drums go in chest pairs", target.Reason);
			}

			// Other items still go anywhere.
			Assert.True(editor.Target(M, slot).Ok);
		}
	}

	[Fact]
	public void AFifthGrenade_IsRefused_ButAGrenadeOnAGrenadeIsNot()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Rig = Rig.Of(P, P, P, P, G, G, G, G, M, M);
		LoadoutEditor editor = Opened(kit: kit);
		for (int slot = 0; slot < Rig.Slots; slot++)
		{
			SlotTarget target = editor.Target(G, slot);
			if (editor.Kit.Rig[slot] == G)
			{
				Assert.True(target.Ok);
			}
			else
			{
				Assert.False(target.Ok);
				Assert.Equal("4 grenades at most", target.Reason);
			}
		}

		editor.FocusSlot(Rig.C1);
		Assert.False(editor.IsEnabled(EditorAction.PlaceGrenade));
		Assert.Equal(EditorOutcome.Edited, editor.Place(G, Rig.C1));
		Assert.Equal("C1: 4 grenades at most", editor.Message);
		Assert.Equal(RigItem.Primary, editor.Kit.Rig[Rig.C1]);
	}

	[Fact]
	public void NoPrimary_RefusesSpares()
	{
		LoadoutEditor editor = Opened(kit: WithBuild(Empty(Loadout.DefaultKit), PrimaryBuild.None));
		SlotTarget target = editor.Target(P, Rig.C1);
		Assert.False(target.Ok);
		Assert.Equal("no primary: no spares to carry", target.Reason);
		Assert.False(editor.IsEnabled(EditorAction.PlacePrimary));
		Assert.False(editor.IsEnabled(EditorAction.FillChest));
	}

	[Fact]
	public void ADrumDroppedOnAnOccupiedPair_SendsBothItemsToTheTray()
	{
		LoadoutSelection kit = WithBuild(Loadout.DefaultKit, DrumBuild());
		kit.Rig = Rig.Of(E, E, M, G);
		LoadoutEditor editor = Opened(kit: kit);
		Assert.Equal(EditorOutcome.Edited, editor.Place(P, Rig.C4));
		Assert.Equal(Rig.Of(E, E, P, P), editor.Kit.Rig);
		Assert.Equal("C3 pistol magazine, C4 grenade returned to the tray", editor.Message);
		AssertValid(editor);
	}

	[Fact]
	public void SomethingDroppedOnADrum_SendsTheWholeDrumToTheTray()
	{
		LoadoutSelection kit = WithBuild(Loadout.DefaultKit, DrumBuild());
		kit.Rig = Rig.Of(P, P, P, P);
		LoadoutEditor editor = Opened(kit: kit);
		Assert.Equal(EditorOutcome.Edited, editor.Place(G, Rig.C2));
		Assert.Equal(Rig.Of(E, G, P, P), editor.Kit.Rig);
		Assert.Equal("C1–C2 drum returned to the tray", editor.Message);
		AssertValid(editor);
	}

	[Fact]
	public void MovingAnItem_EmptiesItsSlot_AndTheDisplacedItemReturnsToTheTray()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.Move(Rig.W5, Rig.C1));
		Assert.Equal(Rig.Of(M, P, P, P, P, G, G, G, E, M), editor.Kit.Rig);
		Assert.Equal("C1 magazine returned to the tray", editor.Message);

		Assert.Equal(EditorOutcome.Edited, editor.Move(Rig.C2, Rig.W5));
		Assert.Equal(Rig.Of(M, E, P, P, P, G, G, G, P, M), editor.Kit.Rig);
		Assert.Equal(EditorOutcome.None, editor.Move(Rig.C2, Rig.W1));
	}

	[Fact]
	public void ADrum_MovesPairToPair()
	{
		LoadoutSelection kit = WithBuild(Loadout.DefaultKit, DrumBuild());
		kit.Rig = Rig.Of(P, P, E, E, M);
		LoadoutEditor editor = Opened(kit: kit);
		Assert.Equal(EditorOutcome.Edited, editor.Move(Rig.C2, Rig.C3));
		Assert.Equal(Rig.Of(E, E, P, P, M), editor.Kit.Rig);
		Assert.Equal(EditorOutcome.Edited, editor.Move(Rig.C3, Rig.W2));
		Assert.Equal("W2: drums go in chest pairs", editor.Message);
		Assert.Equal(Rig.Of(E, E, P, P, M), editor.Kit.Rig);
	}

	[Fact]
	public void TheQuickFills_AreAChestOfMagazinesTheDefaultRigAndAnEmptyOne()
	{
		LoadoutEditor editor = Opened(kit: Empty(Loadout.DefaultKit));
		Assert.False(editor.IsEnabled(EditorAction.EmptyRig));
		Assert.True(editor.IsEnabled(EditorAction.FillChest));
		Assert.True(editor.IsEnabled(EditorAction.DefaultRig));

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.FillChest));
		Assert.Equal(Rig.Of(P, P, P, P), editor.Kit.Rig);
		Assert.False(editor.IsEnabled(EditorAction.FillChest));

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.DefaultRig));
		Assert.Equal(Rig.Default, editor.Kit.Rig);
		Assert.False(editor.IsEnabled(EditorAction.DefaultRig));

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.EmptyRig));
		Assert.Equal(Rig.Empty, editor.Kit.Rig);
	}

	[Fact]
	public void TheDefaultRig_WithADrum_SaysWhatDidNotFit()
	{
		LoadoutEditor editor = Opened(kit: WithBuild(Empty(Loadout.DefaultKit), DrumBuild()));
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.DefaultRig));
		Assert.Equal(Rig.Of(P, P, P, P, E, G, G, G, M, M), editor.Kit.Rig);
		Assert.Equal("default rig; 1 magazine removed: drums go in chest pairs", editor.Message);
	}

	// ---- the bench: parts, the footer, the hover preview -----------------------------------

	[Fact]
	public void ChangingTo308Twenty_ConvertsTheRigInPlace_Silently()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Receiver, PrimaryBuild.Receiver308));
		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Magazine, PrimaryBuild.MagazineExtended));
		Assert.Equal(Rig.Default, editor.Kit.Rig);
		Assert.Equal(string.Empty, editor.Message);
		Assert.Equal(100, editor.Readout.PrimaryReserve);
	}

	[Fact]
	public void ChangingToADrum_PairsTheChest_AndTheFooterSaysHowManyWereRemoved()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Rig = Rig.Of(P, P, P, P, P, P, G, G, M, M);
		LoadoutEditor editor = Opened(kit: kit);
		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Magazine, PrimaryBuild.MagazineDrum));
		Assert.Equal(Rig.Of(P, P, P, P, E, E, G, G, M, M), editor.Kit.Rig);
		Assert.Equal("2 magazines removed: drums go in chest pairs", editor.Message);
		AssertValid(editor);
	}

	[Fact]
	public void ChangingToAPump_TurnsMagazinesIntoShellCarriers()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Platform, (int)Platform.Pump));
		Assert.Equal(PrimaryBuild.DefaultPump, editor.Kit.Build);
		Assert.Equal(Rig.Default, editor.Kit.Rig);
		Assert.Equal(30, editor.Readout.PrimaryReserve);
		Assert.Equal(0, editor.OptionCount(BuildPart.Optic));
		Assert.Equal(0, editor.OptionCount(BuildPart.Magazine));
		Assert.Equal(2, editor.OptionCount(BuildPart.Tube));
	}

	[Fact]
	public void NoPrimary_EmptiesTheSpares_AndSaysSo()
	{
		LoadoutEditor editor = Opened();
		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Platform, (int)Platform.None));
		Assert.Equal(Rig.Of(E, E, E, E, E, G, G, G, M, M), editor.Kit.Rig);
		Assert.Equal("5 magazines removed: no primary", editor.Message);
		Assert.Equal(BuildPart.Platform, editor.FocusedPart);
	}

	[Fact]
	public void AFullTube_UnderACompactBarrel_IsShownDisabledWithItsReason()
	{
		LoadoutSelection kit = WithBuild(Loadout.DefaultKit,
			PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact, PrimaryBuild.StockFull,
				PrimaryBuild.TubeShort));
		LoadoutEditor editor = Opened(kit: kit);
		OptionState full = editor.Option(BuildPart.Tube, PrimaryBuild.TubeFull);
		Assert.False(full.Enabled);
		Assert.Equal("short tube only", full.Note);
		Assert.Equal("full 8", full.Name);
		Assert.Equal(EditorOutcome.None, editor.Choose(BuildPart.Tube, PrimaryBuild.TubeFull));

		OptionState fitted = editor.Option(BuildPart.Tube, PrimaryBuild.TubeShort);
		Assert.True(fitted.Fitted);
		Assert.False(fitted.Enabled);
	}

	[Fact]
	public void PickingACompactPumpBarrel_FitsTheShortTube_AndSaysSo()
	{
		LoadoutEditor editor = Opened(kit: WithBuild(Loadout.DefaultKit, PrimaryBuild.DefaultPump));
		OptionState compact = editor.Option(BuildPart.Barrel, PrimaryBuild.BarrelCompact);
		Assert.True(compact.Enabled);
		Assert.Equal("short tube only: fits the short tube", compact.Note);

		Assert.Equal(EditorOutcome.Edited, editor.Choose(BuildPart.Barrel, PrimaryBuild.BarrelCompact));
		Assert.Equal(PrimaryBuild.TubeShort, editor.Kit.Build.Tube);
		Assert.Equal("short tube fitted: a compact barrel takes only the short tube", editor.Message);
		AssertValid(editor);
	}

	[Fact]
	public void AMagazineSizeTheReceiverLacks_IsShownDisabled()
	{
		var parts = new PrimaryParts
		{
			RifleReceivers = new[]
			{
				Parts.RifleReceivers[0],
				new ReceiverPart { Name = "bolt", Label = "bolt", TicksBetweenShots = 60, Capacities = new[] { 5, 10, 0 },
					MagazineWeightsKg = new[] { 0.3f, 0.5f, 0f }, YawPattern = new float[8] },
			},
			RifleBarrels = Parts.RifleBarrels,
			RifleStocks = Parts.RifleStocks,
			Optics = Parts.Optics,
			PumpReceivers = Parts.PumpReceivers,
			PumpBarrels = Parts.PumpBarrels,
			PumpStocks = Parts.PumpStocks,
		};
		var editor = new LoadoutEditor(EditorCatalog.Plan(parts));
		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Build.Receiver = 1;
		editor.Open(EditorMode.SavedKit, kit);
		OptionState drum = editor.Option(BuildPart.Magazine, PrimaryBuild.MagazineDrum);
		Assert.False(drum.Enabled);
		Assert.Equal("no drum for this receiver", drum.Note);
	}

	[Fact]
	public void QAndE_StepThroughTheParts_AndTheArrowsThroughTheirOptions()
	{
		LoadoutEditor editor = Opened();
		editor.SelectTab(EditorTab.Primary);
		Assert.Equal(BuildPart.Receiver, editor.FocusedPart);
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.NextPart));
		Assert.Equal(BuildPart.Barrel, editor.FocusedPart);

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.NextOption));
		Assert.Equal(PrimaryBuild.BarrelMarksman, editor.Kit.Build.Barrel);
		Assert.False(editor.IsEnabled(EditorAction.NextOption));
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PreviousOption));
		Assert.Equal(PrimaryBuild.BarrelStandard, editor.Kit.Build.Barrel);

		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PreviousPart));
		Assert.Equal(EditorOutcome.Edited, editor.Apply(EditorAction.PreviousPart));
		Assert.Equal(BuildPart.Platform, editor.FocusedPart);
		Assert.False(editor.IsEnabled(EditorAction.PreviousPart));
	}

	[Fact]
	public void HoveringAnOption_PreviewsItsReadouts_WithoutChangingTheKit()
	{
		LoadoutEditor editor = Opened(kit: WithBuild(Loadout.DefaultKit, PrimaryBuild.DefaultPump));
		LoadoutSelection before = editor.Kit;
		Assert.Equal(EditorOutcome.Edited, editor.Hover(BuildPart.Barrel, PrimaryBuild.BarrelLong));
		Assert.Equal(before, editor.Kit);
		Assert.NotNull(editor.Preview);
		Assert.Equal(PrimaryBuild.BarrelLong, editor.Preview.Value.Build.Barrel);

		// §7.4's "→ 216": the long barrel's muzzle velocity.
		Assert.Equal(216f, PrimaryBuild.Stats(editor.Preview.Value.Build, Parts).MuzzleVelocity, 2);
		Assert.True(editor.PreviewReadout.WeightKg > editor.Readout.WeightKg);

		Assert.Equal(EditorOutcome.Edited, editor.ClearHover());
		Assert.Null(editor.Preview);
		Assert.Equal(editor.Readout.WeightKg, editor.PreviewReadout.WeightKg);

		// A disabled option previews nothing.
		Assert.Equal(EditorOutcome.None, editor.Hover(BuildPart.Barrel, PrimaryBuild.BarrelStandard));
	}

	[Fact]
	public void TheStats_CompareAgainstTheKitAsItOpened()
	{
		LoadoutEditor editor = Opened();
		editor.Choose(BuildPart.Receiver, PrimaryBuild.Receiver50);
		Assert.Equal(14.2f, editor.OpenedReadout.WeightKg, 3);
		Assert.True(editor.Readout.WeightKg > editor.OpenedReadout.WeightKg);
	}

	// ---- armour and read-outs -------------------------------------------------------------

	[Fact]
	public void Armour_IsOneOfThreeLayers_EachWornWhole()
	{
		LoadoutEditor editor = Opened();
		Assert.False(editor.CanChooseArmour(BodyArmourTier.Light));
		Assert.False(editor.CanChooseArmour(BodyArmourTier.None));
		Assert.Equal(EditorOutcome.None, editor.ChooseArmour(BodyArmourTier.None));

		Assert.Equal(EditorOutcome.Edited, editor.ChooseArmour(BodyArmourTier.Medium));
		Assert.Equal((BodyArmourTier.Light, BodyArmourTier.Medium, ArmourModules.Neck | ArmourModules.Groin | ArmourModules.Legs),
			(editor.Kit.Helmet, editor.Kit.Armour, editor.Kit.Modules));
		Assert.Equal(EditorOutcome.Edited, editor.ChooseArmour(BodyArmourTier.Heavy));
		Assert.Equal((BodyArmourTier.Heavy, BodyArmourTier.Heavy, ArmourModules.All),
			(editor.Kit.Helmet, editor.Kit.Armour, editor.Kit.Modules));
		Assert.Equal(EditorOutcome.Edited, editor.ChooseArmour(BodyArmourTier.Light));
		Assert.Equal(Loadout.DefaultKit, editor.Kit);
	}

	[Fact]
	public void TheReadouts_AreTheRulesNumbers()
	{
		LoadoutEditor editor = Opened();
		KitReadout r = editor.Readout;
		Assert.Equal(14.2f, r.WeightKg, 3);
		Assert.Equal(1f, r.SpeedScale);
		Assert.Equal(5f, r.WalkSpeed);

		// The light layer's sprint, 1.10 of the authored 8 m/s, and its slide: a fifth faster
		// than the sprint for 1.4 times the authored 1.25 s (docs/ARMOUR_LAYERS.md §4).
		Assert.Equal(8.8f, r.SprintSpeed, 4);
		Assert.True(r.CanSlide);
		Assert.Equal(8.8f * 1.2f * 1.25f * 1.4f, r.SlideMeters, 3);
		Assert.Equal(Mobility.Of(BodyArmourTier.Light, Catalog.ReferenceEquipmentKg, Catalog.ReferenceEquipmentKg), r.Mobility);
		Assert.Equal(70, r.Mobility.StaminaDrain);
		Assert.Equal(858f / 60f, r.SprintSeconds, 4);
		Assert.Equal(30, r.PrimaryLoaded);
		Assert.Equal(150, r.PrimaryReserve);
		Assert.Equal(24, r.PistolReserve);
		Assert.Equal(3, r.Grenades);
		Assert.Equal(4, r.HitsToKill.Length);
		Assert.Equal(5.28, r.HitsToKill[0], 0.01);
		Assert.Equal(BodyArmour.ExpectedHitsToKill(Loadout.ArmourOf(editor.Kit), HitRegions.MeasuredSpread, 60f, 3f),
			r.HitsToKill[2]);

		// The helmet and the vest cover the head's 19.3 % of hits and the torso's 11.0 %.
		Assert.Equal(1335f / 4407f, r.Coverage, 4);
		Assert.Equal("LOAD 14.2 kg   SPEED 100 %   walk 5.0 · sprint 8.8 m/s · slides · stamina 14.3 s", editor.LoadLine);
		Assert.Equal("AMMO 30 + 150 · pistol 12 + 24 · 3 grenades", editor.AmmoLine);
	}

	[Fact]
	public void TheHeavyLayer_OnTheDefaultKit_CannotSlide()
	{
		// 28.2 kg leaves 0.72 of the speeds, and the heavy layer's sprint is 0.85 of that:
		// 8 × 0.72 × 0.85 = 4.9 m/s, under the slide's 6.
		LoadoutEditor editor = Opened();
		editor.ChooseArmour(BodyArmourTier.Heavy);
		Assert.Equal(28.2f, editor.Readout.WeightKg, 3);
		Assert.Equal(0.72f, editor.Readout.SpeedScale, 4);
		Assert.Equal(4.896f, editor.Readout.SprintSpeed, 3);
		Assert.False(editor.Readout.CanSlide);
		Assert.Equal(0f, editor.Readout.SlideMeters);
		Assert.Contains("too heavy to slide", editor.LoadLine);
		Assert.Equal(1f, editor.Readout.Coverage, 4);

		// 160 a tick: 375 ticks of sprint from full.
		Assert.Equal(160, editor.Readout.Mobility.StaminaDrain);
		Assert.Equal(6.25f, editor.Readout.SprintSeconds, 4);
	}

	[Fact]
	public void TheMediumLayer_OnTheDefaultKit_SlidesAsAuthored()
	{
		LoadoutEditor editor = Opened();
		editor.ChooseArmour(BodyArmourTier.Medium);
		Assert.Equal(21.0f, editor.Readout.WeightKg, 3);
		Assert.Equal(0.864f, editor.Readout.SpeedScale, 4);
		Assert.Equal(6.912f, editor.Readout.SprintSpeed, 3);
		Assert.True(editor.Readout.CanSlide);
		Assert.Equal(6.912f * 1.25f, editor.Readout.SlideMeters, 3);
		Assert.Equal(100, editor.Readout.Mobility.StaminaDrain);
		Assert.Equal(10f, editor.Readout.SprintSeconds, 4);
		Assert.Equal(3721f / 4407f, editor.Readout.Coverage, 4);
	}

	// ---- presets ------------------------------------------------------------------------

	[Fact]
	public void Presets_AreStoredAndUsed_AndEachIsValid()
	{
		LoadoutEditor editor = Opened(EditorMode.SavedKit);
		editor.ChooseArmour(BodyArmourTier.Medium);
		Assert.Equal(EditorOutcome.PresetsChanged, editor.StorePreset(2));
		Assert.Equal(editor.Kit, editor.Presets[2]);
		Assert.Equal(EditorOutcome.None, editor.StorePreset(2));

		editor.Apply(EditorAction.Default);
		Assert.Equal(EditorOutcome.Edited, editor.UsePreset(2));
		Assert.Equal(BodyArmourTier.Medium, editor.Kit.Armour);

		LoadoutSelection hostile = Loadout.DefaultKit;
		hostile.Rig = new Rig(0xFFFFF);
		editor.LoadPresets(new[] { hostile });
		Assert.True(Loadout.IsValid(editor.Presets[0], Parts));
		Assert.Equal(Catalog.DefaultKit, editor.Presets[3]);
	}

	// ---- every edit leaves a valid kit -----------------------------------------------------

	[Fact]
	public void EveryEdit_LeavesTheBuildValidAndTheRigFitting()
	{
		var random = new Random(118);
		EditorAction[] actions = (EditorAction[])Enum.GetValues(typeof(EditorAction));
		BuildPart[] parts = (BuildPart[])Enum.GetValues(typeof(BuildPart));
		RigItem[] items = { P, M, G };
		for (int run = 0; run < 40; run++)
		{
			LoadoutEditor editor = Opened((EditorMode)random.Next(3));
			for (int step = 0; step < 400 && editor.IsOpen; step++)
			{
				switch (random.Next(9))
				{
					case 0:
						EditorAction action = actions[random.Next(actions.Length)];
						if (action is EditorAction.Close or EditorAction.Confirm)
						{
							continue;
						}

						editor.Apply(action);
						break;
					case 1:
					case 2:
						editor.Choose(parts[random.Next(parts.Length)], random.Next(5));
						break;
					case 3:
						editor.Place(items[random.Next(items.Length)], random.Next(Rig.Slots));
						break;
					case 4:
						editor.Move(random.Next(Rig.Slots), random.Next(Rig.Slots));
						break;
					case 5:
						editor.EmptySlot(random.Next(Rig.Slots));
						break;
					case 6:
						editor.ChooseArmour((BodyArmourTier)random.Next(5));
						break;
					case 7:
						editor.HoverArmour((BodyArmourTier)random.Next(5));
						if (editor.Preview is { } worn)
						{
							Assert.True(Loadout.IsValid(worn, Parts));
						}

						break;
					default:
						editor.Hover(parts[random.Next(parts.Length)], random.Next(5));
						if (editor.Preview is { } preview)
						{
							Assert.True(Loadout.IsValid(preview, Parts));
						}

						break;
				}

				AssertValid(editor);
				Assert.InRange(editor.Focus, 0, Rig.Slots - 1);
				Assert.Contains(editor.FocusedPart, editor.Parts.ToArray());
			}
		}
	}

	private static PrimaryBuild DrumBuild() => PrimaryBuild.Rifle(PrimaryBuild.Receiver556, PrimaryBuild.BarrelStandard,
		PrimaryBuild.StockStandard, PrimaryBuild.OpticReflex, PrimaryBuild.MagazineDrum);

	private static LoadoutSelection WithBuild(LoadoutSelection kit, PrimaryBuild build)
	{
		kit.Rig = Rig.Convert(kit.Rig, kit.Build, build, out _);
		kit.Build = build;
		return kit;
	}

	private static LoadoutSelection Empty(LoadoutSelection kit)
	{
		kit.Rig = Rig.Empty;
		return kit;
	}
}
