using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Gdpyr.Sim;
using Gdpyr.Sim.Agent;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// The kit on the wire and in requests (docs/LOADOUT_V2.md §10, LR-D20, LR-D21, LR3 #120): the
/// widened kit requests' six bytes, the one validator's refusals, the old kit form mapped to a
/// v2 kit, the take-now refit (LR-D22), and the agent's v2 kit form (§9).
/// </summary>
public class LoadoutWireTests
{
	private static readonly PrimaryParts Parts = PrimaryParts.Plan;

	/// <summary>§4.4's juggernaut: .308 · standard · standard stock · medium · extended, six magazines, the heavy layer.</summary>
	private static LoadoutSelection Juggernaut => new()
	{
		Build = PrimaryBuild.Rifle(PrimaryBuild.Receiver308, PrimaryBuild.BarrelStandard, PrimaryBuild.StockStandard,
			PrimaryBuild.OpticMedium, PrimaryBuild.MagazineExtended, FireMode.Semi),
		Helmet = BodyArmourTier.Heavy,
		Armour = BodyArmourTier.Heavy,
		Modules = ArmourModules.All,
		Rig = Rig.Of(6, 2, 2),
	};

	/// <summary>No primary, an empty rig and the lightest armour a kit can wear: the light layer (docs/ARMOUR_LAYERS.md §2).</summary>
	private static LoadoutSelection Stripped =>
		ArmourLayers.Wear(new LoadoutSelection { Build = PrimaryBuild.None, Rig = Rig.Empty }, BodyArmourTier.Light);

	// ---- the kit requests' six bytes --------------------------------------------

	[Fact]
	public void AKitRequest_IsSixBytes_AndCarriesTheWholeKit()
	{
		Assert.Equal(6, KitCodec.SizeBytes);
		foreach (LoadoutSelection kit in new[]
		{
			Loadout.DefaultKit, Juggernaut, Stripped,
			new LoadoutSelection { Build = PrimaryBuild.Hesh, Helmet = BodyArmourTier.Light, Armour = BodyArmourTier.Medium, Rig = Rig.Of(3, 2, 2) },
			new LoadoutSelection
			{
				Build = PrimaryBuild.Rifle(0, 1, 2, 1, PrimaryBuild.MagazineDrum), Modules = ArmourModules.Neck,
				Helmet = BodyArmourTier.Light, Armour = BodyArmourTier.Medium, Rig = Rig.Of(2, 2, 2, drums: true),
			},
		})
		{
			byte[] payload = KitCodec.Encode(kit);
			Assert.Equal(KitCodec.SizeBytes, payload.Length);
			Assert.True(KitCodec.TryDecode(payload, out LoadoutSelection read));
			Assert.Equal(kit.Build, read.Build);
			Assert.Equal(kit.Helmet, read.Helmet);
			Assert.Equal(kit.Armour, read.Armour);
			Assert.Equal(kit.Modules, read.Modules);
			Assert.Equal(kit.Rig, read.Rig);
		}

		Assert.False(KitCodec.TryDecode(new byte[5], out _));
		Assert.Equal(0, KitCodec.Encode(Loadout.DefaultKit, new byte[5]));
	}

	[Fact]
	public void EveryValidBuild_TravelsInARequest()
	{
		foreach (PrimaryBuild build in SnapshotCodecTests.AllBuilds())
		{
			if (PrimaryBuild.IsValid(build, Parts))
			{
				Assert.True(KitCodec.TryDecode(KitCodec.Encode(new LoadoutSelection { Build = build }), out LoadoutSelection read));
				Assert.Equal(build, read.Build);
			}
		}
	}

	/// <summary>
	/// A request is decoded as asked, never trimmed (LR-D21): any six bytes are some kit, and
	/// the validator either takes it or says which rule it breaks.
	/// </summary>
	[Fact]
	public void AnySixBytes_AreAKit_TheValidatorTakesOrRefusesWithItsReason()
	{
		var random = new Random(120);
		var payload = new byte[KitCodec.SizeBytes];
		int[] seen = new int[16];
		for (int i = 0; i < 50_000; i++)
		{
			random.NextBytes(payload);
			Assert.True(KitCodec.TryDecode(payload, out LoadoutSelection kit));
			KitRefusal fault = Loadout.Check(kit, Parts);
			Assert.Contains(fault, new[] { KitRefusal.None, KitRefusal.BadBuild, KitRefusal.RigFull, KitRefusal.Invalid });
			seen[(int)fault]++;

			// What is refused, sanitizing makes wearable; what is taken, sanitizing leaves as it is.
			LoadoutSelection sane = Loadout.Sanitize(kit, Parts);
			Assert.Equal(KitRefusal.None, Loadout.Check(sane, Parts));
			if (fault == KitRefusal.None)
			{
				Assert.Equal(kit.Build, sane.Build);
				Assert.Equal(kit.Rig, sane.Rig);
				Assert.Equal(kit.Helmet, sane.Helmet);
				Assert.Equal(kit.Armour, sane.Armour);
			}
		}

		Assert.True(seen[(int)KitRefusal.None] > 0 && seen[(int)KitRefusal.BadBuild] > 0
			&& seen[(int)KitRefusal.RigFull] > 0 && seen[(int)KitRefusal.Invalid] > 0);
	}

	// ---- the one validator (LR-D21, §5.2) ----------------------------------------

	[Fact]
	public void TheValidator_NamesTheRuleAKitBreaks()
	{
		Assert.Equal(KitRefusal.None, Loadout.Check(Loadout.DefaultKit, Parts));
		Assert.Equal(KitRefusal.None, Loadout.Check(Juggernaut, Parts));
		Assert.Equal(KitRefusal.None, Loadout.Check(Stripped, Parts));

		LoadoutSelection kit = Loadout.DefaultKit;
		kit.Build = new PrimaryBuild { Platform = (Platform)3 };
		Assert.Equal(KitRefusal.BadBuild, Loadout.Check(kit, Parts));
		kit.Build = PrimaryBuild.Pump(PrimaryBuild.Receiver12Gauge, PrimaryBuild.BarrelCompact, PrimaryBuild.StockFull,
			PrimaryBuild.TubeFull);
		Assert.Equal(KitRefusal.BadBuild, Loadout.Check(kit, Parts));
		kit.Build = PrimaryBuild.Rifle(0, 3, 0, 0, 0);
		Assert.Equal(KitRefusal.BadBuild, Loadout.Check(kit, Parts));

		// Five grenades (the plan's locker_kit_v2 refusal), a drum off the chest, a spare with no primary.
		kit = Loadout.DefaultKit;
		kit.Rig = Rig.Of(0, 4, 0);
		kit.Rig[Rig.W6] = RigItem.Grenade;
		Assert.Equal(5, kit.Rig.Count(RigItem.Grenade));
		Assert.Equal(KitRefusal.RigFull, Loadout.Check(kit, Parts));
		kit = Loadout.DefaultKit;
		kit.Build = PrimaryBuild.Rifle(0, 1, 1, 1, PrimaryBuild.MagazineDrum);
		Assert.Equal(KitRefusal.RigFull, Loadout.Check(kit, Parts));
		kit = Stripped;
		kit.Rig = Rig.Of(1, 0, 0);
		Assert.Equal(KitRefusal.RigFull, Loadout.Check(kit, Parts));

		// A medium helmet is no piece; a module bit no module has.
		kit = Loadout.DefaultKit;
		kit.Helmet = BodyArmourTier.Medium;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));
		kit = Loadout.DefaultKit;
		kit.Modules = (ArmourModules)0x10;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));

		// Armour that is no layer's (docs/ARMOUR_LAYERS.md §2): no vest; a light vest with a
		// collar; a medium vest without its thigh guards; a heavy vest under a standard helmet.
		kit = Loadout.DefaultKit;
		kit.Armour = BodyArmourTier.None;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));
		kit = Loadout.DefaultKit;
		kit.Modules = ArmourModules.Neck;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));
		kit = ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Medium);
		kit.Modules &= ~ArmourModules.Legs;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));
		kit = ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Heavy);
		kit.Helmet = BodyArmourTier.Light;
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(kit, Parts));

		// The build is checked first, then the rig, then the armour.
		kit = Loadout.DefaultKit;
		kit.Build = new PrimaryBuild { Platform = (Platform)3 };
		kit.Rig = Rig.Of(0, 4, 0);
		kit.Rig[Rig.W6] = RigItem.Grenade;
		kit.Helmet = BodyArmourTier.Medium;
		Assert.Equal(KitRefusal.BadBuild, Loadout.Check(kit, Parts));
	}

	// ---- the old kit form, worn as a v2 kit (§9) ---------------------------------

	/// <summary>
	/// The old default kit — no vest — is the new default kit (docs/ARMOUR_LAYERS.md §6): a kit
	/// with no vest wears the default layer, light.
	/// </summary>
	[Fact]
	public void TheOldDefaultKit_IsTheNewDefaultKit()
	{
		var old = new LoadoutSelection
		{
			Magazines = (byte)Loadout.DefaultMagazines, Grenades = (byte)Loadout.DefaultGrenades, Armour = BodyArmourTier.None,
		};
		LoadoutSelection kit = Loadout.FromV1(old, PrimaryBuild.Default);
		Assert.Equal(Loadout.DefaultKit, kit);
		Assert.Equal(BodyArmourTier.Light, kit.Helmet);
		Assert.Equal(BodyArmourTier.Light, kit.Armour);
		Assert.Equal(ArmourModules.None, kit.Modules);
		Assert.Equal(14.2, Loadout.WeightKg(kit, Parts), 0.005);
		Assert.Equal(1f, Loadout.SpeedScale(Loadout.WeightKg(kit, Parts), Loadout.ReferenceKg(Parts)));
	}

	[Theory]
	[InlineData(BodyArmourTier.None, BodyArmourTier.Light)]
	[InlineData(BodyArmourTier.Light, BodyArmourTier.Light)]
	[InlineData(BodyArmourTier.Medium, BodyArmourTier.Medium)]
	[InlineData(BodyArmourTier.Heavy, BodyArmourTier.Heavy)]
	public void TheOldFormsVest_IsWornAsItsLayer(BodyArmourTier vest, BodyArmourTier layer)
	{
		LoadoutSelection kit = Loadout.FromV1(new LoadoutSelection { Magazines = 5, Grenades = 3, Armour = vest },
			PrimaryBuild.Default);
		Assert.Equal(ArmourLayers.Wear(Loadout.DefaultKit, layer), kit);
		Assert.Equal(KitRefusal.None, Loadout.Check(kit, Parts));
	}

	[Fact]
	public void TheOldForm_IsWornWithItsVestsLayer_AndTheDefaultKitsPistolMagazines()
	{
		// weight_speed.json's three kits, as the old form spells them: no vest is the light layer.
		LoadoutSelection none = Loadout.FromV1(new LoadoutSelection(), PrimaryBuild.None);
		Assert.Equal(Rig.Of(0, 0, 2), none.Rig);
		Assert.Equal(6.9, Loadout.WeightKg(none, Parts), 0.005);
		Assert.Equal(24, Loadout.PistolReserve(none));
		Assert.Equal(BodyArmourTier.Light, ArmourLayers.LayerOf(none));

		// The heavy vest is the heavy layer: its helmet and every module besides.
		LoadoutSelection heaviest = Loadout.FromV1(new LoadoutSelection { Magazines = 9, Armour = BodyArmourTier.Heavy },
			PrimaryBuild.Hesh);
		Assert.Equal(9, Rig.Counts(heaviest.Rig, heaviest.Build).Primary);
		Assert.Equal(1, Rig.Counts(heaviest.Rig, heaviest.Build).Pistol);
		Assert.Equal(36.3, Loadout.WeightKg(heaviest, Parts), 0.005);
		Assert.Equal(18, Loadout.PrimaryReserve(heaviest, Parts));
		Assert.Equal(0.70f, Loadout.SpeedScale(Loadout.WeightKg(heaviest, Parts), Loadout.ReferenceKg(Parts)));
		Assert.Equal(ArmourLayers.ArmourOf(BodyArmourTier.Heavy).WeightKg, Loadout.ArmourOf(heaviest).WeightKg);

		// No primary carries no spares, whatever the old form said.
		Assert.Equal(0, Rig.Counts(Loadout.FromV1(new LoadoutSelection { Magazines = 5 }, PrimaryBuild.None).Rig,
			PrimaryBuild.None).Primary);
		Assert.Equal(KitRefusal.None, Loadout.Check(heaviest, Parts));
	}

	[Fact]
	public void TheMarksmanAndHeshBuilds_AreThePlans()
	{
		Assert.Equal(5.64, PrimaryBuild.Stats(PrimaryBuild.Marksman, Parts).WeightKg, 0.005);
		Assert.Equal(FireMode.Semi, PrimaryBuild.Marksman.StartMode);
		Assert.Equal(30, PrimaryBuild.Stats(PrimaryBuild.Marksman, Parts).Weapon.TicksBetweenShots);
		Assert.Equal(6.65, PrimaryBuild.Stats(PrimaryBuild.Hesh, Parts).WeightKg, 0.005);
		Assert.True(PrimaryBuild.Stats(PrimaryBuild.Hesh, Parts).Explosive);
		Assert.True(PrimaryBuild.IsValid(PrimaryBuild.Marksman, Parts));
		Assert.True(PrimaryBuild.IsValid(PrimaryBuild.Hesh, Parts));
	}

	[Fact]
	public void ARigOfCounts_IsLaidOutAsTheDefaultRigIs()
	{
		Assert.Equal(Rig.Default, Rig.Of(5, 3, 2));
		Assert.Equal(Rig.Empty, Rig.Of(0, 0, 0));
		Rig drums = Rig.Of(3, 1, 9, drums: true);
		Assert.Equal(RigItem.Primary, drums[Rig.C1]);
		Assert.Equal(RigItem.Primary, drums[Rig.C4]);
		Assert.Equal(RigItem.Grenade, drums[Rig.W1]);
		Assert.Equal(5, drums.Count(RigItem.Pistol));
		Assert.Equal(Rig.MaxGrenades, Rig.Of(0, 9, 0).Count(RigItem.Grenade));
		Assert.Equal(Rig.Slots, Rig.Of(20, 0, 0).Count(RigItem.Primary));
		Assert.Equal(Rig.Slots, Rig.Of(0, 0, 20).Count(RigItem.Pistol));
	}

	// ---- take-now refit (LR-D22) -------------------------------------------------

	[Fact]
	public void TakeNow_KeepsWhatDidNotChange_AndFillsWhatDid()
	{
		LoadoutSelection kit = Loadout.DefaultKit;
		PrimaryStats stats = PrimaryBuild.Stats(kit.Build, Parts);
		WeaponState spent = WeaponState.Ready(3, stats.Weapon, 60);
		spent.Ammo = 7;

		// The same build: the magazine and the reserve kept, the reserve cut to fewer spares.
		WeaponState kept = Loadout.RefitPrimary(spent, kit.Build, kit, 3, Parts);
		Assert.Equal(7, kept.Ammo);
		Assert.Equal(60, kept.Reserve);
		LoadoutSelection fewer = kit;
		fewer.Rig = Rig.Of(1, 3, 2);
		Assert.Equal(30, Loadout.RefitPrimary(spent, kit.Build, fewer, 3, Parts).Reserve);

		// A different barrel, the same receiver and magazine: kept.
		LoadoutSelection barrel = kit;
		barrel.Build.Barrel = PrimaryBuild.BarrelMarksman;
		Assert.Equal(7, Loadout.RefitPrimary(spent, kit.Build, barrel, 3, Parts).Ammo);

		// A different magazine: full.
		LoadoutSelection extended = kit;
		extended.Build.Magazine = PrimaryBuild.MagazineExtended;
		WeaponState full = Loadout.RefitPrimary(spent, kit.Build, extended, 3, Parts);
		Assert.Equal(60, full.Ammo);
		Assert.Equal(5 * 60, full.Reserve);

		// A different receiver: full; no primary: empty.
		LoadoutSelection marksman = kit;
		marksman.Build = PrimaryBuild.Marksman;
		Assert.Equal(10, Loadout.RefitPrimary(spent, kit.Build, marksman, 22, Parts).Ammo);
		Assert.True(Loadout.RefitPrimary(spent, kit.Build, Stripped, 255, Parts).IsEmpty);

		// The pistol keeps its magazine and loses what fewer pistol magazines no longer hold.
		WeaponState pistol = WeaponState.Ready(1, new WeaponStats(FireMode.Semi, 9, 12, 84, 0f), 24);
		pistol.Ammo = 3;
		LoadoutSelection onePistol = kit;
		onePistol.Rig = Rig.Of(5, 3, 1);
		WeaponState refitted = Loadout.RefitSidearm(pistol, onePistol);
		Assert.Equal(3, refitted.Ammo);
		Assert.Equal(12, refitted.Reserve);

		Assert.Equal(2, Loadout.RefitGrenadesV2(2, kit));
		Assert.Equal(3, Loadout.RefitGrenadesV2(4, kit));
	}

	[Fact]
	public void TakeNow_KeepsAPieceWornDown_AndPutsOnAChangedPieceFull()
	{
		LoadoutSelection was = Juggernaut;
		ArmourSet worn = Loadout.ArmourOf(was);
		worn.Vest.Points = 12;
		worn.Helmet.Points = 5;
		worn.Legs.Points = 0;

		LoadoutSelection now = was;
		now.Armour = BodyArmourTier.Medium;
		now.Modules = ArmourModules.All & ~ArmourModules.Arms;
		ArmourSet refit = Loadout.RefitArmour(worn, now);
		Assert.Equal(60, refit.Vest.Points);
		Assert.Equal(BodyArmourTier.Medium, refit.Vest.Tier);
		Assert.Equal(5, refit.Helmet.Points);
		Assert.Equal(0, refit.Legs.Points);
		Assert.Equal(BodyArmourTier.None, refit.Arms.Tier);
		Assert.Equal(20, refit.Neck.Points);
	}

	// ---- the agent's v2 kit form (§9) --------------------------------------------

	[Fact]
	public void ThePlansV2Kit_ReadsAsWritten()
	{
		const string json = "{\"build\":{\"platform\":\"rifle\",\"receiver\":\"308\",\"barrel\":\"marksman\","
			+ "\"stock\":\"standard\",\"optic\":\"sniper\",\"magazine\":\"standard\",\"mode\":\"semi\"},"
			+ "\"armour\":{\"helmet\":\"standard\",\"vest\":\"medium\",\"modules\":[\"neck\"]},"
			+ "\"rig\":[\"primary\",\"primary\",\"primary\",\"primary\",\"pistol\",\"pistol\",\"grenade\",null,null,null]}";
		using JsonDocument document = JsonDocument.Parse(json);
		Assert.True(AgentJson.IsKitV2(document.RootElement));
		Assert.True(AgentJson.TryReadKitV2(document.RootElement, Parts, out LoadoutSelection kit, out string error), error);
		Assert.Equal(PrimaryBuild.Marksman, kit.Build);
		Assert.Equal(BodyArmourTier.Light, kit.Helmet);
		Assert.Equal(BodyArmourTier.Medium, kit.Armour);
		Assert.Equal(ArmourModules.Neck, kit.Modules);
		Assert.Equal(4, kit.Rig.Count(RigItem.Primary));
		Assert.Equal(2, kit.Rig.Count(RigItem.Pistol));
		Assert.Equal(1, kit.Rig.Count(RigItem.Grenade));
		Assert.Equal(RigItem.Empty, kit.Rig[Rig.W4]);
	}

	[Fact]
	public void TheV2Form_TakesTheDefaultKitsParts_ForWhatItLeavesOut()
	{
		Assert.True(Read("{\"build\":{}}", out LoadoutSelection kit, out _));
		Assert.Equal(Loadout.DefaultKit, kit);
		Assert.True(Read("{\"build\":{\"platform\":\"pump\",\"receiver\":\"hesh\"}}", out kit, out _));
		Assert.Equal(PrimaryBuild.Hesh, kit.Build);
		Assert.True(Read("{\"build\":{\"platform\":\"pump\",\"stock\":\"pistol_grip\",\"barrel\":\"compact\",\"tube\":\"short\"}}",
			out kit, out _));
		Assert.Equal(PrimaryBuild.StockPistolGrip, kit.Build.Stock);
		Assert.True(Read("{\"build\":{\"platform\":\"none\"},\"rig\":[]}", out kit, out _));
		Assert.False(kit.Build.HasPrimary);
		Assert.Equal(Rig.Empty, kit.Rig);

		// The rule a kit breaks is the validator's to say, not the reader's.
		Assert.True(Read("{\"rig\":[\"grenade\",\"grenade\",\"grenade\",\"grenade\",\"grenade\"]}", out kit, out _));
		Assert.Equal(KitRefusal.RigFull, Loadout.Check(kit, Parts));
		Assert.True(Read("{\"build\":{\"platform\":\"pump\",\"barrel\":\"compact\",\"tube\":\"full\"}}", out kit, out _));
		Assert.Equal(KitRefusal.BadBuild, Loadout.Check(kit, Parts));
	}

	[Theory]
	[InlineData("{\"build\":{\"platform\":\"tank\"}}", "platform")]
	[InlineData("{\"build\":{\"receiver\":\"12ga\"}}", "receiver")]
	[InlineData("{\"build\":{\"platform\":\"pump\",\"optic\":\"sniper\"}}", "optic")]
	[InlineData("{\"build\":{\"platform\":\"none\",\"barrel\":\"compact\"}}", "barrel")]
	[InlineData("{\"build\":{\"mode\":\"burst\"}}", "mode")]
	[InlineData("{\"armour\":{\"helmet\":\"medium\"}}", "helmet")]
	[InlineData("{\"armour\":{\"modules\":[\"feet\"]}}", "modules")]
	[InlineData("{\"build\":{},\"armour\":\"none\"}", "armour")]
	[InlineData("{\"build\":{},\"armour\":\"plate\"}", "armour")]
	[InlineData("{\"build\":{},\"armour\":3}", "armour")]
	[InlineData("{\"rig\":[\"drum\"]}", "rig")]
	[InlineData("{\"rig\":[null,null,null,null,null,null,null,null,null,null,null]}", "rig")]
	[InlineData("{\"build\":{},\"primary\":\"rifle\"}", "primary")]
	public void TheV2Form_RefusesWhatIsNotAKit_SayingWhere(string json, string where)
	{
		Assert.False(Read(json, out _, out string error));
		Assert.Contains(where, error);
	}

	[Fact]
	public void TheOldForm_IsStillTheOldForm()
	{
		using JsonDocument old = JsonDocument.Parse("{\"primary\":\"rifle\",\"magazines\":5,\"grenades\":3,\"armour\":\"light\"}");
		Assert.False(AgentJson.IsKitV2(old.RootElement));
		using JsonDocument armour = JsonDocument.Parse("{\"armour\":{\"vest\":\"light\"}}");
		Assert.True(AgentJson.IsKitV2(armour.RootElement));
	}

	[Fact]
	public void AKitWrittenInTheV2Form_ReadsBackAsItself()
	{
		foreach (LoadoutSelection kit in new[]
		{
			Loadout.DefaultKit, Juggernaut, Stripped,
			ArmourLayers.Wear(new LoadoutSelection { Build = PrimaryBuild.Hesh, Rig = Rig.Of(3, 2, 2) }, BodyArmourTier.Medium),
			ArmourLayers.Wear(new LoadoutSelection { Build = PrimaryBuild.Pump(0, 0, 1, 0), Rig = Rig.Of(4, 4, 2) },
				BodyArmourTier.Heavy),
		})
		{
			using var stream = new MemoryStream();
			using (var writer = new Utf8JsonWriter(stream))
			{
				writer.WriteStartObject();
				AgentJson.WriteKitV2(writer, kit, Parts);
				writer.WriteEndObject();
			}

			Assert.True(Read(Encoding.UTF8.GetString(stream.ToArray()), out LoadoutSelection read, out string error), error);
			Assert.Equal(kit.Build, read.Build);
			Assert.Equal(kit.Helmet, read.Helmet);
			Assert.Equal(kit.Armour, read.Armour);
			Assert.Equal(kit.Modules, read.Modules);
			Assert.Equal(kit.Rig, read.Rig);
		}
	}

	/// <summary>
	/// The v2 form writes the armour as its layer's name, and reads the name back as the layer's
	/// pieces (docs/ARMOUR_LAYERS.md §6); the pieces object written before the layers still reads,
	/// as the pieces it names, for the validator to hold to a layer's.
	/// </summary>
	[Fact]
	public void TheV2Form_NamesTheArmourByItsLayer()
	{
		foreach (BodyArmourTier layer in ArmourLayers.All)
		{
			LoadoutSelection kit = ArmourLayers.Wear(Loadout.DefaultKit, layer);
			using var stream = new MemoryStream();
			using (var writer = new Utf8JsonWriter(stream))
			{
				writer.WriteStartObject();
				AgentJson.WriteKitV2(writer, kit, Parts);
				writer.WriteEndObject();
			}

			string json = Encoding.UTF8.GetString(stream.ToArray());
			Assert.Contains($"\"armour\":\"{ArmourLayers.NameOf(layer)}\"", json);
			Assert.True(Read($"{{\"armour\":\"{ArmourLayers.NameOf(layer).ToUpperInvariant()}\",\"build\":{{}}}}",
				out LoadoutSelection read, out string error), error);
			Assert.Equal(kit, read);
		}

		// The plan's pieces (a medium vest and a collar) read as written, and are no layer's.
		Assert.True(Read("{\"armour\":{\"helmet\":\"standard\",\"vest\":\"medium\",\"modules\":[\"neck\"]}}",
			out LoadoutSelection pieces, out _));
		Assert.Equal(KitRefusal.Invalid, Loadout.Check(pieces, Parts));
		Assert.Equal(ArmourLayers.Wear(Loadout.DefaultKit, BodyArmourTier.Medium), Loadout.Sanitize(pieces, Parts));
	}

	[Fact]
	public void TheJuggernaut_Is33Point8Kilograms_OnTheSpeedFloor()
	{
		Assert.Equal(33.8, Loadout.WeightKg(Juggernaut, Parts), 0.005);
		Assert.Equal(Loadout.MinSpeedScale, Loadout.SpeedScale(Loadout.WeightKg(Juggernaut, Parts), Loadout.ReferenceKg(Parts)));
		Assert.Equal(6.4, Loadout.WeightKg(Stripped, Parts), 0.005);
		Assert.Equal(Loadout.MaxSpeedScale, Loadout.SpeedScale(Loadout.WeightKg(Stripped, Parts), Loadout.ReferenceKg(Parts)));
	}

	private static bool Read(string json, out LoadoutSelection kit, out string error)
	{
		using JsonDocument document = JsonDocument.Parse(json);
		return AgentJson.TryReadKitV2(document.RootElement, Parts, out kit, out error);
	}
}
