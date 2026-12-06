using System;
using System.Linq;
using Gdpyr.Sim;
using Gdpyr.Sim.AiDebug;
using Gdpyr.Sim.Htn;
using Godot;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// What the AI debugger says (docs/AI_DEBUG.md §4.1, §7): the console's target
/// grammar, the five-task colouring, a commander's squad table, and one inspected
/// agent described from what a frame carries.
/// </summary>
public class AiDebugTextTests
{
	// ---- the console's targets ---------------------------------------------

	[Theory]
	[InlineData("bot 3", AiEntityKind.Player, 0x4000_0002, 0)]
	[InlineData("bot3", AiEntityKind.Player, 0x4000_0002, 0)]
	[InlineData("BOT 16", AiEntityKind.Player, 0x4000_000F, 0)]
	[InlineData("peer 1234567", AiEntityKind.Player, 1234567, 0)]
	[InlineData("unit 42", AiEntityKind.Unit, 42, 0)]
	[InlineData("u42", AiEntityKind.Unit, 42, 0)]
	[InlineData("squad 2", AiEntityKind.Squad, AiTargets.FirstStrategist, 2)]
	[InlineData("squad 2 bot 7", AiEntityKind.Squad, 0x4000_0006, 2)]
	[InlineData("s2 b7", AiEntityKind.Squad, 0x4000_0006, 2)]
	[InlineData("drill 3", AiEntityKind.Drill, 3, 0)]
	[InlineData("d3", AiEntityKind.Drill, 3, 0)]
	public void Targets_Parse(string line, AiEntityKind kind, int id, int slot)
	{
		Assert.True(AiTargets.TryParse(line.Split(' '), out AiEntityRef target, out string error), error);

		Assert.Equal(kind, target.Kind);
		Assert.Equal(id, target.Id);
		Assert.Equal(slot, target.Slot);
	}

	[Theory]
	[InlineData("")]
	[InlineData("bot")]
	[InlineData("bot 0")]
	[InlineData("bot 17")]
	[InlineData("bot x")]
	[InlineData("tank 3")]
	[InlineData("unit 70000")]
	[InlineData("unit -1")]
	[InlineData("squad 2 unit 3")]
	[InlineData("bot 3 bot 4")]
	[InlineData("drill 300")]
	public void Targets_RefuseWhatTheyCannotMean(string line)
	{
		Assert.False(AiTargets.TryParse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries), out _, out string error));
		Assert.False(string.IsNullOrEmpty(error));
	}

	[Fact]
	public void ARefNamesItselfAsTheRosterDoes()
	{
		Assert.Equal("bot 3", AiEntityRef.Player(BotRoster.PeerIdFor(2)).ToString());
		Assert.Equal("peer 99", AiEntityRef.Player(99).ToString());
		Assert.Equal("unit 4", AiEntityRef.Unit(4).ToString());
		Assert.Equal("squad 1 of bot 7", AiEntityRef.Squad(BotRoster.PeerIdFor(6), 1).ToString());
		Assert.Equal(0, AiEntityRef.Player(5).Slot);
	}

	// ---- goals -------------------------------------------------------------

	[Fact]
	public void EveryGoalOfEveryDomain_BelongsToAFamily()
	{
		foreach (GroundGoal goal in Enum.GetValues<GroundGoal>().Where(g => g != GroundGoal.None))
		{
			Assert.NotEqual(AiTaskFamily.None, AiGoals.Family(HtnDomainKind.Ground, (byte)goal));
		}

		foreach (UnitGoal goal in Enum.GetValues<UnitGoal>().Where(g => g != UnitGoal.None))
		{
			Assert.NotEqual(AiTaskFamily.None, AiGoals.Family(HtnDomainKind.Unit, (byte)goal));
		}

		foreach (CommandGoal goal in Enum.GetValues<CommandGoal>().Where(g => g != CommandGoal.None))
		{
			Assert.NotEqual(AiTaskFamily.None, AiGoals.Family(HtnDomainKind.Squad, (byte)goal));
		}
	}

	[Fact]
	public void ARetreatIsARetreat_OnEveryLayer()
	{
		// §5.4's table, read down its Retreat row: one colour for all three.
		Assert.Equal(AiTaskFamily.Retreat, AiGoals.Family(HtnDomainKind.Ground, (byte)GroundGoal.FallBack));
		Assert.Equal(AiTaskFamily.Retreat, AiGoals.Family(HtnDomainKind.Unit, (byte)UnitGoal.Retreat));
		Assert.Equal(AiTaskFamily.Retreat, AiGoals.Family(HtnDomainKind.Squad, (byte)CommandGoal.FallBack));

		Assert.Equal("Defend Zone", AiGoals.Describe(AiTaskFamily.DefendZone));
		Assert.Equal("idle", AiGoals.Name(HtnDomainKind.Unit, 0));
		Assert.Equal("HoldPost", AiGoals.Name(HtnDomainKind.Unit, (byte)UnitGoal.HoldPost));
		// Every family a colour of its own, React's included (docs/TACTICS.md §5.1).
		Assert.Equal(Enum.GetValues<AiTaskFamily>().Length - 1,
			Enum.GetValues<AiTaskFamily>().Skip(1).Select(AiGoals.Color).Distinct().Count());
		Assert.Equal(AiTaskFamily.React, AiGoals.Family(HtnDomainKind.Unit, (byte)UnitGoal.TakeCoverFromFire));
		Assert.Equal(AiTaskFamily.React, AiGoals.Family(HtnDomainKind.Unit, (byte)UnitGoal.ReturnFire));
	}

	// ---- the commander ------------------------------------------------------

	[Fact]
	public void TheSquadTable_HasARowPerSquad_AndLinksWhenAsked()
	{
		var commander = new AiCommander { PeerId = BotRoster.PeerIdFor(6), ReconWanted = true, BuyTimeZone = 2 };
		commander.Squads.Add(Squad(0, CommandRole.Garrison, CommandTask.Defend, CommandGoal.Reinforce, members: 4));
		AiSquad assault = Squad(3, CommandRole.Assault, CommandTask.Attack, CommandGoal.Stage, members: 5);
		assault.Flags = AiSquadFlags.Ready | AiSquadFlags.Engaged;
		assault.Target = (byte)CommandTarget.Zone;
		assault.Zone = 4;
		assault.Phase = (byte)SquadPhase.Gathering;
		assault.Strength = 240f;
		assault.StrengthAtFormation = 480f;
		commander.Squads.Add(assault);

		string[] plain = SquadText.Table(commander, HtnTextStyle.Plain).Split('\n');

		Assert.Equal("bot 7's commander: 2 squads · wants recon · buying time at zone 2", plain[0]);
		Assert.Equal(4, plain.Length);
		Assert.StartsWith("0  garrison   4  Defend", plain[2]);
		Assert.Contains("Attack  zone 4    Stage     Gathering    50%  engaged", plain[3]);
		Assert.Equal("a", SquadText.RoleLetter(assault));

		string rich = SquadText.Table(commander, HtnTextStyle.Rich, link: true);
		Assert.Contains($"[url=squad:{commander.PeerId}:3]", rich);

		// One of several squads sent at the node together.
		assault.Flags |= AiSquadFlags.Combined;
		Assert.Equal("combined engaged", SquadText.Flags(assault));
	}

	// ---- an inspection --------------------------------------------------------

	[Fact]
	public void AnInspectedDrill_ReadsAsItsSquad_ThenItsPlan()
	{
		// docs/TACTICS.md §5.5: a board squad's drill, setting its base.
		var planning = new DrillPlanning(DrillTraits.Default);
		DrillContext c = planning.CreateContext();
		c.Tick = 600;
		c.Encode(new DrillSense { HasThreat = true, LeadMeters = 30f, HasGunner = true, HasElementB = true });
		planning.Tick(c);
		c.Tick = 660;

		var inspect = new AiInspect { Ref = AiEntityRef.Drill(2), Planning = true, Goal = (byte)c.Intent.Phase };
		HtnTracer.Capture(planning.Map, c, c.History, inspect.Trace);
		inspect.Add(AiValueKey.Elements, 7);
		inspect.Add(AiValueKey.Bounds, 0);
		inspect.Add(AiValueKey.GiveUps, 0);
		inspect.Add(AiValueKey.Moving, 0);

		var frame = new AiDebugFrame { Tick = 660, BotAi = BotAi.Htn, DrillSignature = HtnDomains.Drill.Signature };
		frame.Inspected.Add(inspect);

		string text = AiDebugText.Describe(inspect, frame, HtnTextStyle.Plain);
		string[] lines = text.Split('\n');
		Assert.Equal("drill 2 · squad drill · 7 taking part · 0 bounds", lines[0]);
		Assert.Equal("goal SetBase (Attack)", lines[1]);
		Assert.Contains("running SetBase 1.0s", text);
		Assert.Contains("Contact=Known", text);
		Assert.Contains(">> SetBase", text);
	}

	[Fact]
	public void AnInspectedBot_ReadsAsWhoItIs_ThenItsPlan()
	{
		var planning = new GroundPlanning(GroundPlanTraits.Default);
		GroundContext c = planning.CreateContext();
		c.Tick = 600;
		c.Sense(GroundFact.Role, (byte)GroundRole.Denier);
		c.HasZone = true;
		c.ZonePoint = new Vector3(10f, 0f, 10f);
		planning.Tick(c);
		c.Tick = 660;

		var inspect = new AiInspect { Ref = AiEntityRef.Player(BotRoster.PeerIdFor(0)), Planning = true, Goal = (byte)c.Intent.Goal };
		HtnTracer.Capture(planning.Map, c, c.History, inspect.Trace);
		inspect.Add(AiValueKey.Health, 80);
		inspect.Add(AiValueKey.Role, (int)GroundRole.Denier);
		inspect.Add(AiValueKey.Move, (int)c.Intent.Move);
		inspect.Add(AiValueKey.Target, OwnerId.ForUnit(5));

		var frame = new AiDebugFrame { Tick = 660, BotAi = BotAi.Htn, GroundSignature = HtnDomains.Ground.Signature };
		frame.Inspected.Add(inspect);

		string text = AiDebugText.Describe(inspect, frame, HtnTextStyle.Plain);
		string[] lines = text.Split('\n');

		Assert.Equal("bot 1 · ground bot · role Denier · health 80", lines[0]);
		Assert.Equal("goal TakeNode (Defend Zone) · move Run · shooting unit 5", lines[1]);
		Assert.Contains("running TakeNode 1.0s  then HoldNode", text);
		Assert.Contains("Role=Denier", text);
		Assert.Contains(">> TakeNode", text);
		Assert.Contains("planned TakeNode", text);
	}

	[Fact]
	public void AFrameFromAnotherBuild_SaysSoInsteadOfDrawingTheWrongTree()
	{
		var inspect = new AiInspect { Ref = AiEntityRef.Unit(3), Planning = true };
		inspect.Trace.Domain = HtnDomainKind.Unit;
		inspect.Trace.Current = 5;
		var frame = new AiDebugFrame { UnitSignature = HtnDomains.Unit.Signature + 1 };

		Assert.Null(AiDebugText.MapFor(inspect, frame, out string problem));
		Assert.Contains("signature mismatch", problem);
		Assert.Contains("signature mismatch", AiDebugText.Describe(inspect, frame, HtnTextStyle.Plain));
	}

	[Theory]
	[InlineData(1, 0, "a person: nothing plans for them")]
	[InlineData(0, 1, "a strategist's seat")]
	public void SomebodyWithNoPlan_IsSaidToHaveNone(int person, int team, string expected)
	{
		var inspect = new AiInspect { Ref = AiEntityRef.Player(77) };
		inspect.Add(AiValueKey.Person, person);
		inspect.Add(AiValueKey.Team, team);
		inspect.Add(AiValueKey.Health, 100);

		Assert.Contains(expected, AiDebugText.Header(inspect, new AiDebugFrame(), HtnTextStyle.Plain));
	}

	/// <summary>A ground player's kit values, as the publisher adds them (docs/LOADOUT_V2.md §8).</summary>
	private static void AddKit(AiInspect inspect, in LoadoutSelection kit, int magazine, int reserve, int pistol,
		int carried, in ArmourSet armour)
	{
		inspect.Add(AiValueKey.KitBuild, KitFlags.PackBuildWithPlatform(kit.Build));
		inspect.Add(AiValueKey.KitArmour, KitFlags.PackTiers(kit.Helmet, kit.Armour, kit.Modules));
		inspect.Add(AiValueKey.KitRig, (int)kit.Rig.Bits);
		inspect.Add(AiValueKey.Magazine, magazine);
		inspect.Add(AiValueKey.Reserve, reserve);
		inspect.Add(AiValueKey.PistolReserve, pistol);
		inspect.Add(AiValueKey.Grenades, carried);
		inspect.Add(AiValueKey.HelmetPoints, armour.Helmet.Points);
		inspect.Add(AiValueKey.VestPoints, armour.Vest.Points);
		inspect.Add(AiValueKey.ModulePoints, AiDebugText.PackModulePoints(armour));
	}

	[Fact]
	public void AnInspectedBot_SaysItsKitAndWhatIsLeftOfIt_OnALineOfItsOwn()
	{
		var bot = new AiInspect { Ref = AiEntityRef.Player(BotRoster.PeerIdFor(0)), Planning = true,
			Goal = (byte)GroundGoal.Rearm };
		bot.Add(AiValueKey.Health, 64);
		bot.Add(AiValueKey.Role, (int)GroundRole.Assault);
		bot.Add(AiValueKey.FailedRearms, 1);

		// The rifleman's role kit, dry, its light vest worn down to 12.
		LoadoutSelection kit = BotKitNames.RoleKit(BotRole.Rifleman);
		ArmourSet armour = Loadout.ArmourOf(kit);
		armour.Vest.Points = 12;
		AddKit(bot, kit, 0, 0, 24, 1, armour);

		string[] lines = AiDebugText.Header(bot, new AiDebugFrame(), HtnTextStyle.Plain).Split('\n');
		Assert.Equal("goal Rearm (Resupply) · 1 rearms given up", lines[1]);
		Assert.Equal("kit 5.56 mm / .223 · standard · telescoping stock · reflex · 30 · 4 mags · 2 grenades"
			+ " · 2 pistol mags · light armour · rounds 0 + 0 dry · pistol 24 · grenades 1"
			+ " · helmet 30 · vest 12", lines[2]);
	}

	[Fact]
	public void TheMarksmansKit_SaysItsBuildAndItsLayer()
	{
		var bot = new AiInspect { Ref = AiEntityRef.Player(BotRoster.PeerIdFor(1)) };
		bot.Add(AiValueKey.Team, (int)Team.GroundForce);
		LoadoutSelection kit = BotKitNames.RoleKit(BotRole.Marksman);
		AddKit(bot, kit, 10, 50, 24, 1, Loadout.ArmourOf(kit));

		Assert.Contains("kit .308 · marksman · standard stock · sniper · 10 · 5 mags · 1 grenade · 2 pistol mags"
			+ " · light armour · rounds 10 + 50 · pistol 24 · grenades 1 · helmet 30 · vest 35",
			AiDebugText.Header(bot, new AiDebugFrame(), HtnTextStyle.Plain));
	}

	/// <summary>
	/// A kit in one of the three layers says the layer (docs/ARMOUR_LAYERS.md §2); what is left
	/// of each piece is still said piece by piece, as a hit wears each down alone.
	/// </summary>
	[Theory]
	[InlineData(BodyArmourTier.Light, "light armour", "helmet 30 · vest 35")]
	[InlineData(BodyArmourTier.Medium, "medium armour", "helmet 30 · vest 60 · neck collar 20 · groin plate 20 · thigh guards 40")]
	[InlineData(BodyArmourTier.Heavy, "heavy armour",
		"helmet 60 · vest 100 · neck collar 20 · arm guards 30 · groin plate 20 · thigh guards 40")]
	public void AKitInALayer_SaysTheLayer(BodyArmourTier layer, string says, string left)
	{
		var bot = new AiInspect { Ref = AiEntityRef.Player(BotRoster.PeerIdFor(0)) };
		bot.Add(AiValueKey.Team, (int)Team.GroundForce);
		LoadoutSelection kit = ArmourLayers.Wear(BotKitNames.RoleKit(BotRole.Rifleman), layer);
		AddKit(bot, kit, 30, 120, 24, 2, Loadout.ArmourOf(kit));

		string header = AiDebugText.Header(bot, new AiDebugFrame(), HtnTextStyle.Plain);
		Assert.Contains($" · 2 pistol mags · {says} · rounds 30 + 120", header);
		Assert.Contains(left, header);
		Assert.DoesNotContain("light vest", header);
	}

	[Fact]
	public void APersonsKit_IsShownToo_AndNoPrimaryOrArmourSaysSo()
	{
		var person = new AiInspect { Ref = AiEntityRef.Player(77) };
		person.Add(AiValueKey.Person, 1);
		person.Add(AiValueKey.Team, (int)Team.GroundForce);
		person.Add(AiValueKey.Health, 100);
		var kit = new LoadoutSelection { Rig = Rig.Of(0, 3, 0) };
		AddKit(person, kit, 0, 0, 0, 3, default);

		string[] lines = AiDebugText.Header(person, new AiDebugFrame(), HtnTextStyle.Plain).Split('\n');
		Assert.Contains("a person", lines[0]);
		Assert.Equal("kit no primary · 3 grenades · 0 pistol mags · no helmet · no vest · pistol 0 · grenades 3",
			lines[1]);

		// A strategist has no kit, and nothing is said about one.
		var strategist = new AiInspect { Ref = AiEntityRef.Player(78) };
		strategist.Add(AiValueKey.Team, (int)Team.Strategist);
		Assert.DoesNotContain("kit", AiDebugText.Header(strategist, new AiDebugFrame(), HtnTextStyle.Plain));
	}

	[Fact]
	public void TheKitsValues_SurviveTheWire()
	{
		var inspect = new AiInspect { Ref = AiEntityRef.Player(BotRoster.PeerIdFor(2)) };
		inspect.Add(AiValueKey.Team, (int)Team.GroundForce);

		// The anti-armour kit with every module, each worn down: the packed points come back
		// a byte each.
		LoadoutSelection kit = BotKitNames.RoleKit(BotRole.AntiArmour);
		kit.Modules = ArmourModules.All;
		ArmourSet armour = Loadout.ArmourOf(kit);
		armour.Vest.Points = 60;
		armour.Neck.Points = 7;
		armour.Arms.Points = 30;
		armour.Groin.Points = 1;
		armour.Legs.Points = 40;
		AddKit(inspect, kit, 1, 4, 12, 2, armour);
		var frame = new AiDebugFrame { Tick = 9 };
		frame.Inspected.Add(inspect);

		Assert.True(AiDebugCodec.TryDecodeFrame(AiDebugCodec.EncodeFrame(frame), out AiDebugFrame back));
		string text = AiDebugText.Header(Assert.Single(back.Inspected), back, HtnTextStyle.Plain);

		Assert.Contains("kit 2-bore HESH · standard barrel · full · 2-round tube · 3 carriers · 2 grenades"
			+ " · 2 pistol mags · standard helmet · medium vest · neck collar · arm guards · groin plate · thigh guards"
			+ " · rounds 1 + 4 · pistol 12 · grenades 2 · helmet 30 · vest 60 · neck collar 7 · arm guards 30"
			+ " · groin plate 1 · thigh guards 40", text);
	}

	[Fact]
	public void APassenger_SaysWhatItIsRidingIn_AndAVehicle_WhoIsAboard()
	{
		// docs/VEHICLES.md §10.
		var rider = new AiInspect { Ref = AiEntityRef.Unit(8) };
		rider.Add(AiValueKey.Order, (int)OrderKind.Embark);
		rider.Add(AiValueKey.Health, 100);
		rider.Add(AiValueKey.RidingIn, 12);

		var truck = new AiInspect { Ref = AiEntityRef.Unit(12) };
		truck.Add(AiValueKey.Order, (int)OrderKind.None);
		truck.Add(AiValueKey.Health, 90);
		truck.Add(AiValueKey.Seats, 4);
		truck.Add(AiValueKey.Aboard, 3);

		var walker = new AiInspect { Ref = AiEntityRef.Unit(9) };
		walker.Add(AiValueKey.Order, (int)OrderKind.Embark);
		walker.Add(AiValueKey.Health, 100);

		Assert.Contains("riding in unit 12", AiDebugText.Header(rider, new AiDebugFrame(), HtnTextStyle.Plain));
		Assert.Contains("aboard 3/4", AiDebugText.Header(truck, new AiDebugFrame(), HtnTextStyle.Plain));
		string walking = AiDebugText.Header(walker, new AiDebugFrame(), HtnTextStyle.Plain);
		Assert.Contains("Embark order", walking);
		Assert.DoesNotContain("riding", walking);
		Assert.DoesNotContain("aboard", walking);
	}

	[Fact]
	public void AnAircraftOffTheGround_SaysHowHighItIs_AndOnTheGround_Nothing()
	{
		// docs/VEHICLES.md §10: Altitude is in centimetres.
		var flying = new AiInspect { Ref = AiEntityRef.Unit(20) };
		flying.Add(AiValueKey.Order, (int)OrderKind.Move);
		flying.Add(AiValueKey.Health, 100);
		flying.Add(AiValueKey.Seats, 8);
		flying.Add(AiValueKey.Aboard, 8);
		flying.Add(AiValueKey.Altitude, 1400);

		var landed = new AiInspect { Ref = AiEntityRef.Unit(20) };
		landed.Add(AiValueKey.Order, (int)OrderKind.None);
		landed.Add(AiValueKey.Health, 100);
		landed.Add(AiValueKey.Seats, 8);
		landed.Add(AiValueKey.Aboard, 0);
		landed.Add(AiValueKey.Altitude, 3);

		string up = AiDebugText.Header(flying, new AiDebugFrame(), HtnTextStyle.Plain);
		Assert.Contains("aboard 8/8", up);
		Assert.Contains("14.0 m up", up);
		Assert.DoesNotContain("m up", AiDebugText.Header(landed, new AiDebugFrame(), HtnTextStyle.Plain));
	}

	[Fact]
	public void AUnitHoldingAHitToken_SaysOnWhom_AndOneWithout_SaysNothing()
	{
		// docs/ENGAGEMENT.md §4.2: a field on the unit's row, not a domain condition. Appended.
		Assert.Equal(37, (int)AiValueKey.HitToken);
		int player = BotRoster.PeerIdFor(2);
		AiInspect Unit(bool holds)
		{
			var inspect = new AiInspect { Ref = AiEntityRef.Unit(7), Planning = true };
			inspect.Add(AiValueKey.Order, (int)OrderKind.Defend);
			inspect.Add(AiValueKey.Health, 100);
			inspect.Add(AiValueKey.Target, player);
			if (holds)
			{
				inspect.Add(AiValueKey.HitToken, player);
			}

			return inspect;
		}

		string holder = AiDebugText.Header(Unit(true), new AiDebugFrame(), HtnTextStyle.Plain);
		Assert.Contains("shooting bot 3 · hit token on bot 3", holder);
		Assert.DoesNotContain("hit token", AiDebugText.Header(Unit(false), new AiDebugFrame(), HtnTextStyle.Plain));
	}

	[Fact]
	public void TheVehicleKeys_AreAppended()
	{
		// Byte enums on the debug wire: appended, so a key never changes its meaning.
		Assert.Equal(19, (int)AiMarkerKey.Vehicle);
		Assert.Equal(17, (int)AiValueKey.RidingIn);
		Assert.Equal(18, (int)AiValueKey.Aboard);
		Assert.Equal(19, (int)AiValueKey.Seats);
		Assert.Equal(20, (int)AiValueKey.Altitude);
	}

	[Fact]
	public void TheDrillsKeys_AreAppended_AndItsSignatureIsVersionTwo()
	{
		// docs/TACTICS.md §5.5. The keys are appended as the vehicles' were; the frame's
		// header gained the drill domain's signature, which a version-1 reader would take
		// for the label count, so the version moved.
		Assert.Equal(20, (int)AiMarkerKey.Threat);
		Assert.Equal(21, (int)AiMarkerKey.DrillSpot);
		Assert.Equal(22, (int)AiMarkerKey.FireAt);
		Assert.Equal(23, (int)AiMarkerKey.Rush);
		Assert.Equal(21, (int)AiValueKey.DrillPhase);
		Assert.Equal(27, (int)AiValueKey.GiveUps);
		Assert.Equal(4, (int)AiEntityKind.Drill);
		Assert.Equal(4, (int)HtnDomainKind.Drill);
		Assert.Equal(2, AiDebugCodec.Version);
	}

	[Fact]
	public void Owners_AreNamedByWhatTheyAre()
	{
		Assert.Equal("nothing", AiDebugText.Owner(OwnerId.None));
		Assert.Equal("unit 9", AiDebugText.Owner(OwnerId.ForUnit(9)));
		Assert.Equal("structure 2", AiDebugText.Owner(OwnerId.ForStructure(2)));
		Assert.Equal("defence 1", AiDebugText.Owner(OwnerId.ForDefense(1)));
		Assert.Equal("bot 2", AiDebugText.Owner(BotRoster.PeerIdFor(1)));
	}

	private static AiSquad Squad(int slot, CommandRole role, CommandTask task, CommandGoal goal, int members)
	{
		var squad = new AiSquad
		{
			Slot = (byte)slot,
			Role = (byte)role,
			Task = (byte)task,
			Goal = (byte)goal,
			Phase = (byte)SquadPhase.Moving,
			Strength = 400f,
			StrengthAtFormation = 400f,
		};

		for (ushort m = 0; m < members; m++)
		{
			squad.Members.Add(m);
		}

		return squad;
	}
}
