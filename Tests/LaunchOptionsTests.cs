using Gdpyr.Core;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

public class LaunchOptionsTests
{
	[Fact]
	public void NoArguments_IsOffline()
	{
		var options = LaunchOptions.Parse(System.Array.Empty<string>());

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Offline, options.Mode);
	}

	[Fact]
	public void NoArguments_OnADedicatedServerBuild_IsServerOnTheDefaultPort()
	{
		var options = LaunchOptions.Parse(System.Array.Empty<string>(), dedicatedServer: true);

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Server, options.Mode);
		Assert.Equal(LaunchOptions.DefaultPort, options.Port);
	}

	[Fact]
	public void Server_WithoutAPort_UsesTheDefault()
	{
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Server, options.Mode);
		Assert.Equal(7777, options.Port);
	}

	[Fact]
	public void Server_WithAPort_UsesIt()
	{
		var options = LaunchOptions.Parse(new[] { "--server", "7778" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Server, options.Mode);
		Assert.Equal(7778, options.Port);
	}

	[Fact]
	public void Listen_IsAServerWithALocalPlayer()
	{
		var options = LaunchOptions.Parse(new[] { "--listen" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Listen, options.Mode);
		Assert.True(options.IsServer);
		Assert.True(options.HasLocalPlayer);
	}

	[Fact]
	public void Server_HasNoLocalPlayer()
	{
		Assert.False(LaunchOptions.Parse(new[] { "--server" }).HasLocalPlayer);
	}

	[Theory]
	[InlineData("203.0.113.10:7777", "203.0.113.10", 7777)]
	[InlineData("203.0.113.10", "203.0.113.10", LaunchOptions.DefaultPort)]
	[InlineData("gdpyr.example.com:25565", "gdpyr.example.com", 25565)]
	[InlineData("[::1]:7777", "::1", 7777)]
	[InlineData("[fe80::1]", "fe80::1", LaunchOptions.DefaultPort)]
	[InlineData("::1", "::1", LaunchOptions.DefaultPort)]
	public void Client_ParsesAddresses(string address, string expectedHost, int expectedPort)
	{
		var options = LaunchOptions.Parse(new[] { "--client", address });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Client, options.Mode);
		Assert.Equal(expectedHost, options.Host);
		Assert.Equal(expectedPort, options.Port);
	}

	[Fact]
	public void Client_WithoutAnAddress_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--client" }).Error);
	}

	[Fact]
	public void Client_DoesNotSwallowTheNextFlagAsAnAddress()
	{
		var options = LaunchOptions.Parse(new[] { "--client", "--listen" });

		Assert.NotNull(options.Error);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("65536")]
	[InlineData("-1")]
	[InlineData("http")]
	public void Ports_OutsideTheValidRange_Fail(string port)
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", port }).Error);
	}

	[Fact]
	public void ConflictingModeFlags_Fail()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", "--client", "127.0.0.1" }).Error);
	}

	[Fact]
	public void UnrecognizedArguments_Fail()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--sever" }).Error);
	}

	[Fact]
	public void AFailedParse_DoesNotLookLikeAnOfflineLaunch()
	{
		// Bootstrap quits on Error; this guards against a future caller that only
		// inspects Mode and would otherwise silently start a server offline.
		var options = LaunchOptions.Parse(new[] { "--server", "nope" });

		Assert.NotNull(options.Error);
		Assert.NotSame(LaunchOptions.Offline, options);
	}

	[Fact]
	public void NullArguments_AreTreatedAsNone()
	{
		var options = LaunchOptions.Parse(null);

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Offline, options.Mode);
	}

	// ---- bots (docs/IMPLEMENTATION_PLAN.md §M3.5) --------------------------

	[Fact]
	public void NoBotFlag_LeavesTheNumbersToTheGameMode()
	{
		var options = LaunchOptions.Parse(new[] { "--listen" });

		Assert.Null(options.GroundBots);
		Assert.Null(options.StrategistBots);
	}

	[Fact]
	public void Bots_WithOneNumber_SetsOnlyTheGroundForce()
	{
		// `--bots 4` is "four on the ground"; how many strategists is still the game
		// mode's business, and silently zeroing it would be a surprise.
		var options = LaunchOptions.Parse(new[] { "--server", "--bots", "4" });

		Assert.Null(options.Error);
		Assert.Equal(4, options.GroundBots);
		Assert.Null(options.StrategistBots);
	}

	[Fact]
	public void Bots_WithBothNumbers_SetsBoth()
	{
		var options = LaunchOptions.Parse(new[] { "--listen", "--bots", "6:1" });

		Assert.Null(options.Error);
		Assert.Equal(6, options.GroundBots);
		Assert.Equal(1, options.StrategistBots);
	}

	[Fact]
	public void Bots_Zero_IsAChoiceAndNotAnAbsence()
	{
		var options = LaunchOptions.Parse(new[] { "--bots", "0:0" });

		Assert.Null(options.Error);
		Assert.Equal(0, options.GroundBots);
		Assert.Equal(0, options.StrategistBots);
	}

	[Fact]
	public void NoBots_TurnsBothSidesOff()
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--no-bots" });

		Assert.Null(options.Error);
		Assert.Equal(0, options.GroundBots);
		Assert.Equal(0, options.StrategistBots);
	}

	[Theory]
	[InlineData("--bots", "--no-bots")]
	[InlineData("--no-bots", "--bots")]
	public void ContradictoryBotFlags_Fail(string first, string second)
	{
		string[] args = first == "--bots"
			? new[] { first, "4", second }
			: new[] { first, second, "4" };

		Assert.NotNull(LaunchOptions.Parse(args).Error);
	}

	[Theory]
	[InlineData("-1")]
	[InlineData("99")]
	[InlineData("some")]
	[InlineData("4:")]
	[InlineData("4:1:1")]
	public void BotCounts_OutsideTheValidRange_Fail(string value)
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bots", value }).Error);
	}

	[Fact]
	public void Bots_WithoutACount_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bots" }).Error);
	}

	[Fact]
	public void Bots_DoesNotSwallowTheNextFlagAsACount()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bots", "--listen" }).Error);
	}

	// ---- what the bots decide with (docs/HTN_BOTS.md §4.2) -----------------

	[Fact]
	public void NoBotAiFlag_LeavesItToTheGameMode()
	{
		var options = LaunchOptions.Parse(new[] { "--listen" });

		Assert.Null(options.Error);
		Assert.Null(options.BotAi);
	}

	[Theory]
	[InlineData("legacy", BotAi.Legacy)]
	[InlineData("htn", BotAi.Htn)]
	[InlineData("HTN", BotAi.Htn)]
	public void BotAi_ParsesEitherChoice(string value, BotAi expected)
	{
		// Legacy is a choice too: named, it overrides a game mode that says htn.
		var options = LaunchOptions.Parse(new[] { "--server", "--bot-ai", value });

		Assert.Null(options.Error);
		Assert.Equal(expected, options.BotAi);
	}

	[Fact]
	public void BotAi_SitsBesideTheBotCounts()
	{
		var options = LaunchOptions.Parse(new[] { "--listen", "--bots", "6:1", "--bot-ai", "htn" });

		Assert.Null(options.Error);
		Assert.Equal(6, options.GroundBots);
		Assert.Equal(1, options.StrategistBots);
		Assert.Equal(BotAi.Htn, options.BotAi);
		Assert.Contains("bot ai htn", options.ToString());
	}

	[Theory]
	[InlineData("goap")]
	[InlineData("")]
	[InlineData("htn2")]
	public void BotAi_OtherThanLegacyOrHtn_Fails(string value)
	{
		Assert.Contains("is not legacy or htn", LaunchOptions.Parse(new[] { "--bot-ai", value }).Error);
	}

	[Fact]
	public void BotAi_WithoutAValue_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bot-ai" }).Error);
	}

	[Fact]
	public void BotAi_DoesNotSwallowTheNextFlagAsAValue()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bot-ai", "--listen" }).Error);
	}

	[Fact]
	public void BotAi_GivenTwice_Fails()
	{
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--bot-ai", "htn", "--bot-ai", "legacy" }).Error);
	}

	[Fact]
	public void TheDefaultBotAiIsHtnAndTheFlagThenTheGameModeOverrideIt()
	{
		// docs/HTN_BOTS.md §6, H6: the default flipped. Legacy is still one flag, or
		// one field of a game mode, away (D5).
		Assert.Equal(BotAi.Htn, BotAiNames.Default);
		Assert.Equal(BotAi.Htn, BotAiNames.Resolve(null, null));
		Assert.Equal(BotAi.Legacy, BotAiNames.Resolve(null, BotAi.Legacy));
		Assert.Equal(BotAi.Legacy, BotAiNames.Resolve(BotAi.Legacy, BotAi.Htn));
		Assert.Equal(BotAi.Htn, BotAiNames.Resolve(BotAi.Htn, BotAi.Legacy));

		// The numbers a game mode resource stores the choice as.
		Assert.Equal(0, (int)BotAi.Legacy);
		Assert.Equal(1, (int)BotAi.Htn);
	}

	[Fact]
	public void EveryBotAi_HasASpellingThatParsesBackToIt()
	{
		foreach (BotAi ai in System.Enum.GetValues<BotAi>())
		{
			Assert.True(BotAiNames.TryParse(BotAiNames.Name(ai), out BotAi parsed));
			Assert.Equal(ai, parsed);
		}

		Assert.Contains($"--bot-ai {BotAiNames.Legacy}|{BotAiNames.Htn}", LaunchOptions.Usage);
	}

	// ---- micro-autonomy (docs/TACTICS.md §5.9) ------------------------------

	[Fact]
	public void NoUnitAutonomyFlag_LeavesItToTheGameMode()
	{
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.Null(options.UnitAutonomy);
	}

	[Theory]
	[InlineData("on", MicroAutonomy.On)]
	[InlineData("off", MicroAutonomy.Off)]
	[InlineData("ON", MicroAutonomy.On)]
	public void UnitAutonomy_ParsesEitherChoice(string value, MicroAutonomy expected)
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--bot-ai", "htn", "--unit-autonomy", value });

		Assert.Null(options.Error);
		Assert.Equal(expected, options.UnitAutonomy);
		Assert.Equal(BotAi.Htn, options.BotAi);
		Assert.Contains($"unit autonomy {MicroAutonomyNames.Name(expected)}", options.ToString());
	}

	[Theory]
	[InlineData("yes")]
	[InlineData("1")]
	public void UnitAutonomy_OtherThanOnOrOff_Fails(string value)
	{
		Assert.Contains("is not on or off", LaunchOptions.Parse(new[] { "--unit-autonomy", value }).Error);
	}

	[Fact]
	public void UnitAutonomy_WithoutAValue_OrTwice_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--unit-autonomy" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--unit-autonomy", "--listen" }).Error);
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--unit-autonomy", "on", "--unit-autonomy", "off" }).Error);
	}

	[Fact]
	public void TheDefaultUnitAutonomyIsOn_AndTheFlagThenTheGameModeOverrideIt()
	{
		// On since docs/TACTICS.md T8 measured the tactics; off is a round as it was before.
		Assert.Equal(MicroAutonomy.On, MicroAutonomyNames.Default);
		Assert.Equal(MicroAutonomy.On, MicroAutonomyNames.Resolve(null, null));
		Assert.Equal(MicroAutonomy.Off, MicroAutonomyNames.Resolve(null, MicroAutonomy.Off));
		Assert.Equal(MicroAutonomy.On, MicroAutonomyNames.Resolve(null, MicroAutonomy.On));
		Assert.Equal(MicroAutonomy.Off, MicroAutonomyNames.Resolve(MicroAutonomy.Off, MicroAutonomy.On));
		Assert.Equal(MicroAutonomy.On, MicroAutonomyNames.Resolve(MicroAutonomy.On, MicroAutonomy.Off));

		// The numbers a game mode resource and the wire store it as.
		Assert.Equal(0, (int)MicroAutonomy.Off);
		Assert.Equal(1, (int)MicroAutonomy.On);
		Assert.True(MicroAutonomyNames.IsValid(1));
		Assert.False(MicroAutonomyNames.IsValid(2));
	}

	[Fact]
	public void EveryMicroAutonomy_HasASpellingThatParsesBackToIt()
	{
		foreach (MicroAutonomy mode in System.Enum.GetValues<MicroAutonomy>())
		{
			Assert.True(MicroAutonomyNames.TryParse(MicroAutonomyNames.Name(mode), out MicroAutonomy parsed));
			Assert.Equal(mode, parsed);
		}

		Assert.False(MicroAutonomyNames.TryParse(null, out _));
		Assert.Contains($"--unit-autonomy {MicroAutonomyNames.On}|{MicroAutonomyNames.Off}", LaunchOptions.Usage);
	}

	// ---- engagement pacing (docs/ENGAGEMENT.md §5) --------------------------

	[Fact]
	public void NoUnitPacingFlag_LeavesItToTheGameMode()
	{
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.Null(options.UnitPacing);
		Assert.DoesNotContain("unit pacing", options.ToString());
	}

	[Theory]
	[InlineData("on", UnitPacing.On)]
	[InlineData("off", UnitPacing.Off)]
	[InlineData("Off", UnitPacing.Off)]
	public void UnitPacing_ParsesEitherChoice(string value, UnitPacing expected)
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--bot-ai", "htn", "--unit-pacing", value });

		Assert.Null(options.Error);
		Assert.Equal(expected, options.UnitPacing);
		Assert.Equal(BotAi.Htn, options.BotAi);
		Assert.Contains($"unit pacing {UnitPacingNames.Name(expected)}", options.ToString());
	}

	[Theory]
	[InlineData("yes")]
	[InlineData("2")]
	public void UnitPacing_OtherThanOnOrOff_Fails(string value)
	{
		Assert.Contains("is not on or off", LaunchOptions.Parse(new[] { "--unit-pacing", value }).Error);
	}

	[Fact]
	public void UnitPacing_WithoutAValue_OrTwice_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--unit-pacing" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--unit-pacing", "--listen" }).Error);
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--unit-pacing", "on", "--unit-pacing", "off" }).Error);
	}

	[Fact]
	public void UnitPacing_IsIndependentOfUnitAutonomy()
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--unit-autonomy", "off", "--unit-pacing", "on" });

		Assert.Null(options.Error);
		Assert.Equal(MicroAutonomy.Off, options.UnitAutonomy);
		Assert.Equal(UnitPacing.On, options.UnitPacing);
	}

	[Fact]
	public void TheDefaultUnitPacingIsOff_AndTheFlagThenTheGameModeOverrideIt()
	{
		// Off: docs/ENGAGEMENT.md E8 measured on against it and kept off.
		Assert.Equal(UnitPacing.Off, UnitPacingNames.Default);
		Assert.Equal(UnitPacing.Off, UnitPacingNames.Resolve(null, null));
		Assert.Equal(UnitPacing.On, UnitPacingNames.Resolve(null, UnitPacing.On));
		Assert.Equal(UnitPacing.Off, UnitPacingNames.Resolve(null, UnitPacing.Off));
		Assert.Equal(UnitPacing.Off, UnitPacingNames.Resolve(UnitPacing.Off, UnitPacing.On));
		Assert.Equal(UnitPacing.On, UnitPacingNames.Resolve(UnitPacing.On, UnitPacing.Off));

		// The numbers a game mode resource stores it as.
		Assert.Equal(0, (int)UnitPacing.Off);
		Assert.Equal(1, (int)UnitPacing.On);
	}

	[Fact]
	public void EveryUnitPacing_HasASpellingThatParsesBackToIt()
	{
		foreach (UnitPacing pacing in System.Enum.GetValues<UnitPacing>())
		{
			Assert.True(UnitPacingNames.TryParse(UnitPacingNames.Name(pacing), out UnitPacing parsed));
			Assert.Equal(pacing, parsed);
		}

		Assert.False(UnitPacingNames.TryParse(null, out _));
		Assert.Contains($"--unit-pacing {UnitPacingNames.On}|{UnitPacingNames.Off}", LaunchOptions.Usage);
	}

	// ---- bot kits (docs/LOADOUT.md §8) --------------------------------------

	[Fact]
	public void NoBotKitsFlag_LeavesItToTheGameMode()
	{
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.Null(options.BotKits);
	}

	[Theory]
	[InlineData("default", BotKits.Default)]
	[InlineData("role", BotKits.Role)]
	[InlineData("Role", BotKits.Role)]
	public void BotKits_ParsesEitherChoice(string value, BotKits expected)
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--bot-ai", "htn", "--bot-kits", value });

		Assert.Null(options.Error);
		Assert.Equal(expected, options.BotKits);
		Assert.Equal(BotAi.Htn, options.BotAi);
		Assert.Contains($"bot kits {BotKitNames.Name(expected)}", options.ToString());
	}

	[Fact]
	public void BotKits_OtherThanDefaultOrRole_WithoutAValue_OrTwice_Fails()
	{
		Assert.Contains("is not default or role", LaunchOptions.Parse(new[] { "--bot-kits", "heavy" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bot-kits" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--bot-kits", "--listen" }).Error);
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--bot-kits", "role", "--bot-kits", "default" }).Error);
	}

	[Fact]
	public void TheDefaultBotKitsIsRole_AndTheFlagThenTheGameModeOverrideIt()
	{
		// Role since L7 measured it (docs/LOADOUT.md §10 L7); default is the kit every bot
		// carried before.
		Assert.Equal(BotKits.Role, BotKitNames.Fallback);
		Assert.Equal(BotKits.Role, BotKitNames.Resolve(null, null));
		Assert.Equal(BotKits.Default, BotKitNames.Resolve(null, BotKits.Default));
		Assert.Equal(BotKits.Role, BotKitNames.Resolve(null, BotKits.Role));
		Assert.Equal(BotKits.Default, BotKitNames.Resolve(BotKits.Default, BotKits.Role));
		Assert.Equal(BotKits.Role, BotKitNames.Resolve(BotKits.Role, BotKits.Default));

		// The numbers a game mode resource stores it as.
		Assert.Equal(0, (int)BotKits.Default);
		Assert.Equal(1, (int)BotKits.Role);

		foreach (BotKits kits in System.Enum.GetValues<BotKits>())
		{
			Assert.True(BotKitNames.TryParse(BotKitNames.Name(kits), out BotKits parsed));
			Assert.Equal(kits, parsed);
		}

		Assert.False(BotKitNames.TryParse(null, out _));
		Assert.Contains($"--bot-kits {BotKitNames.Default}|{BotKitNames.Role}", LaunchOptions.Usage);
	}

	// ---- the agent channel (docs/AGENT_API.md §4.1) ------------------------

	[Fact]
	public void AgentApi_IsOffUnlessItIsAskedFor()
	{
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.False(options.HasAgentApi);
		Assert.Null(options.AgentPort);
	}

	[Fact]
	public void AgentApi_WithABarePort_BindsLoopback()
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--agent-api", "7900" });

		Assert.Null(options.Error);
		Assert.True(options.HasAgentApi);
		Assert.Equal(7900, options.AgentPort);
		Assert.Equal(LaunchOptions.AgentLoopbackHost, options.AgentHost);
		Assert.Null(options.AgentToken);
	}

	[Fact]
	public void AgentApi_OnLoopbackByName_NeedsNoToken()
	{
		var options = LaunchOptions.Parse(new[] { "--listen", "--agent-api", "localhost:7900" });

		Assert.Null(options.Error);
		Assert.Equal("localhost", options.AgentHost);
		Assert.Equal(7900, options.AgentPort);
	}

	[Fact]
	public void AgentApi_OnAPublicAddressWithoutAToken_IsFatal()
	{
		// The socket can spawn players, issue orders and reset rounds, and the box in
		// docs/DEPLOYMENT.md has a public Elastic IP. Not a warning.
		var options = LaunchOptions.Parse(new[] { "--server", "--agent-api", "0.0.0.0:7900" });

		Assert.NotNull(options.Error);
		Assert.Contains("--agent-token", options.Error);
	}

	[Fact]
	public void AgentApi_OnAPublicAddressWithAToken_IsAllowed()
	{
		var options = LaunchOptions.Parse(new[]
		{
			"--server", "--agent-api", "10.0.0.4:7900", "--agent-token", "hunter2",
		});

		Assert.Null(options.Error);
		Assert.Equal("10.0.0.4", options.AgentHost);
		Assert.Equal("hunter2", options.AgentToken);
	}

	[Fact]
	public void AgentApi_NeedsAnAuthority_NotAClient()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--client", "host", "--agent-api", "7900" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--agent-api", "7900" }).Error);
	}

	[Theory]
	[InlineData("--agent-token", "secret")]
	[InlineData("--agent-unbounded", null)]
	[InlineData("--agent-omniscient", null)]
	public void AgentFlags_WithoutTheChannel_Fail(string flag, string value)
	{
		string[] args = value == null
			? new[] { "--server", flag }
			: new[] { "--server", flag, value };

		Assert.NotNull(LaunchOptions.Parse(args).Error);
	}

	[Fact]
	public void AgentApi_ResearchFlagsAreCarried()
	{
		var options = LaunchOptions.Parse(new[]
		{
			"--server", "--agent-api", "7900", "--agent-unbounded", "--agent-omniscient",
		});

		Assert.Null(options.Error);
		Assert.True(options.AgentUnbounded);
		Assert.True(options.AgentOmniscient);
		Assert.Contains("unbounded", options.ToString());
		Assert.Contains("omniscient", options.ToString());
	}

	[Theory]
	[InlineData("")]
	[InlineData("nope")]
	[InlineData("127.0.0.1")]
	[InlineData("127.0.0.1:0")]
	[InlineData("127.0.0.1:99999")]
	public void AgentApi_WithABadAddress_Fails(string value)
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", "--agent-api", value }).Error);
	}

	[Fact]
	public void AgentApi_GivenTwice_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[]
		{
			"--server", "--agent-api", "7900", "--agent-api", "7901",
		}).Error);
	}

	[Fact]
	public void AgentApi_WithoutAPort_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", "--agent-api" }).Error);
	}

	// ---- the server browser (docs/LAN.md §4) -------------------------------

	[Fact]
	public void NoName_MeansTheMachinesOwn()
	{
		// Resolved where the environment is, not here: a parse stays a pure function.
		var options = LaunchOptions.Parse(new[] { "--server" });

		Assert.Null(options.Error);
		Assert.Null(options.ServerName);
		Assert.True(options.Advertise);
	}

	[Fact]
	public void Name_IsTakenAsGiven()
	{
		var options = LaunchOptions.Parse(new[] { "--server", "--name", "the kitchen box" });

		Assert.Null(options.Error);
		Assert.Equal("the kitchen box", options.ServerName);
	}

	[Fact]
	public void Name_WithoutAName_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", "--name" }).Error);
		Assert.NotNull(LaunchOptions.Parse(new[] { "--name", "--no-bots" }).Error);
	}

	[Fact]
	public void Name_GivenTwice_Fails()
	{
		Assert.NotNull(LaunchOptions.Parse(new[] { "--server", "--name", "a", "--name", "b" }).Error);
	}

	[Fact]
	public void NoAdvertise_IsAcceptedWithoutAModeFlag()
	{
		// A process with no mode flag picks one in the main menu and may end up
		// hosting from there, so neither of these needs --server to make sense.
		var options = LaunchOptions.Parse(new[] { "--no-advertise", "--name", "quiet" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Offline, options.Mode);
		Assert.False(options.Advertise);
		Assert.Equal("quiet", options.ServerName);
	}

	[Theory]
	[InlineData("192.168.1.20", "192.168.1.20", 7777)]
	[InlineData("192.168.1.20:7778", "192.168.1.20", 7778)]
	[InlineData("  hostbox.local:7777  ", "hostbox.local", 7777)]
	[InlineData("[::1]:7779", "::1", 7779)]
	public void TypedAddresses_ParseTheSameWayTheFlagDoes(string text, string host, int port)
	{
		Assert.True(LaunchOptions.TryParseAddress(text, out string parsedHost, out int parsedPort, out _));
		Assert.Equal(host, parsedHost);
		Assert.Equal(port, parsedPort);
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("192.168.1.20:70000")]
	[InlineData("192.168.1.20:")]
	[InlineData("[::1")]
	public void TypedAddresses_ThatAreNotAddresses_ComeBackWithASentence(string text)
	{
		Assert.False(LaunchOptions.TryParseAddress(text, out _, out _, out string error));
		Assert.False(string.IsNullOrWhiteSpace(error));
	}

	[Theory]
	[InlineData("127.0.0.1", true)]
	[InlineData("127.1.2.3", true)]
	[InlineData("localhost", true)]
	[InlineData("::1", true)]
	[InlineData("0.0.0.0", false)]
	[InlineData("203.0.113.10", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void Loopback_IsRecognizedTextually_AndAnythingElseIsTreatedAsPublic(string host, bool loopback)
	{
		Assert.Equal(loopback, LaunchOptions.IsLoopback(host));
	}

	// ---- demos (docs/DEMOS.md §4.3) ----------------------------------------

	[Fact]
	public void Record_TakesANameAndWorksInAnyMode()
	{
		LaunchOptions options = LaunchOptions.Parse(new[] { "--server", "--record", "tuesday" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Server, options.Mode);

		// The extension is filled in exactly as the console fills it in: one set of
		// rules for what a demo is called (Sim/Demo/DemoFormat.TryParseName).
		Assert.Equal("tuesday.dem", options.RecordDemo);
		Assert.Contains("recording tuesday.dem", options.ToString());
	}

	[Fact]
	public void Record_KeepsAnExtensionItWasGiven()
	{
		LaunchOptions options = LaunchOptions.Parse(new[] { "--client", "10.0.0.2", "--record", "game.demo" });

		Assert.Null(options.Error);
		Assert.Equal("game.demo", options.RecordDemo);
	}

	[Theory]
	[InlineData("--record")]
	[InlineData("--playdemo")]
	public void ADemoFlag_NeedsAName(string flag)
	{
		Assert.Contains("needs a name", LaunchOptions.Parse(new[] { flag }).Error);
	}

	[Theory]
	[InlineData("--record")]
	[InlineData("--playdemo")]
	public void ADemoFlag_RefusesAPathRatherThanAName(string flag)
	{
		string error = LaunchOptions.Parse(new[] { flag, "../../etc/passwd" }).Error;

		Assert.Contains(flag, error);
		Assert.Contains("file name", error);
	}

	[Fact]
	public void ADemoFlag_GivenTwiceIsARefusal()
	{
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--record", "a", "--record", "b" }).Error);
		Assert.Contains("twice", LaunchOptions.Parse(new[] { "--playdemo", "a", "--playdemo", "b" }).Error);
	}

	[Fact]
	public void PlayDemo_IsOfflineAndSaysSo()
	{
		LaunchOptions options = LaunchOptions.Parse(new[] { "--playdemo", "game.demo" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Offline, options.Mode);
		Assert.Equal("game.demo", options.PlayDemo);
		Assert.Contains("playing game.demo", options.ToString());
	}

	[Theory]
	[InlineData("--server")]
	[InlineData("--listen")]
	public void PlayDemo_RefusesAModeFlagBesideIt(string mode)
	{
		string error = LaunchOptions.Parse(new[] { mode, "--playdemo", "game.demo" }).Error;

		Assert.Contains("watched, not played", error);
	}

	[Fact]
	public void PlayDemo_RefusesAClientFlagBesideIt() =>
		Assert.Contains("watched, not played",
			LaunchOptions.Parse(new[] { "--client", "10.0.0.2", "--playdemo", "game.demo" }).Error);

	[Fact]
	public void PlayDemo_AndRecordAreOpposites() =>
		Assert.Contains("opposites",
			LaunchOptions.Parse(new[] { "--playdemo", "a.dem", "--record", "b.dem" }).Error);

	[Fact]
	public void PlayDemo_IsRefusedOnADedicatedServerBuild()
	{
		// A dedicated-server export defaults to Server with no mode flag, so this is
		// the one place the refusal cannot be about a conflicting flag.
		string error = LaunchOptions.Parse(new[] { "--playdemo", "game.demo" }, dedicatedServer: true).Error;

		Assert.Contains("no window", error);
	}

	[Fact]
	public void ADedicatedServer_MayStillRecord()
	{
		LaunchOptions options = LaunchOptions.Parse(new[] { "--record", "box.dem" }, dedicatedServer: true);

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Server, options.Mode);
		Assert.Equal("box.dem", options.RecordDemo);
	}

	// ---- spectating and the AI debugger (docs/AI_DEBUG.md) -----------------

	[Theory]
	[InlineData("--client", "10.0.0.2")]
	[InlineData("--listen", null)]
	public void Spectate_GoesWithAnythingThatHasAPersonBehindIt(string mode, string value)
	{
		string[] args = value == null ? new[] { mode, "--spectate" } : new[] { mode, value, "--spectate" };
		LaunchOptions options = LaunchOptions.Parse(args);

		Assert.Null(options.Error);
		Assert.True(options.Spectate);
		Assert.Contains("spectating", options.ToString());
	}

	[Fact]
	public void Spectate_Offline_IsWatchingTheBots()
	{
		LaunchOptions options = LaunchOptions.Parse(new[] { "--spectate" });

		Assert.Null(options.Error);
		Assert.Equal(LaunchMode.Offline, options.Mode);
		Assert.True(options.Spectate);
	}

	[Fact]
	public void Spectate_IsRefusedWhereNobodyIsWatching()
	{
		Assert.Contains("--spectate", LaunchOptions.Parse(new[] { "--server", "--spectate" }).Error);
		Assert.Contains("--spectate", LaunchOptions.Parse(new[] { "--spectate" }, dedicatedServer: true).Error);
		Assert.Contains("--spectate", LaunchOptions.Parse(new[] { "--playdemo", "game.demo", "--spectate" }).Error);
	}

	[Fact]
	public void AiDebug_IsOnUnlessThisIsADedicatedServerBuild()
	{
		Assert.True(LaunchOptions.Parse(new[] { "--server" }).AiDebug);
		Assert.True(LaunchOptions.Parse(new[] { "--listen" }).AiDebug);
		Assert.True(LaunchOptions.Offline.AiDebug);

		LaunchOptions box = LaunchOptions.Parse(System.Array.Empty<string>(), dedicatedServer: true);
		Assert.False(box.AiDebug);
		Assert.Contains("no ai debug", box.ToString());
	}

	[Fact]
	public void AiDebug_FlagsOverrideTheDefault_EitherWay()
	{
		Assert.True(LaunchOptions.Parse(new[] { "--ai-debug" }, dedicatedServer: true).AiDebug);
		Assert.False(LaunchOptions.Parse(new[] { "--listen", "--no-ai-debug" }).AiDebug);
		Assert.True(LaunchOptions.Parse(new[] { "--ai-debug", "--ai-debug" }).AiDebug);
	}

	[Fact]
	public void AiDebug_BothWays_IsAContradiction()
	{
		Assert.Contains("--no-ai-debug", LaunchOptions.Parse(new[] { "--ai-debug", "--no-ai-debug" }).Error);
	}
}

