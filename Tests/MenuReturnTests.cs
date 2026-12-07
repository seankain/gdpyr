using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gdpyr.Core;
using Gdpyr.Sim;
using Xunit;

namespace Gdpyr.Tests;

/// <summary>
/// Leaving a round for the main menu (docs/LAN.md §4.3), the half without a window: what the
/// menu is left to work from once the command line's own round is over
/// (<see cref="LaunchOptions.ForMenu"/>), and which autoloads hold a round and are built again
/// (<see cref="Autoloads"/>).
/// </summary>
public class MenuReturnTests
{
	public static IEnumerable<object[]> Launches() => new[]
	{
		new object[] { new[] { "--listen" } },
		new object[] { new[] { "--listen", "7778", "--record", "game.demo" } },
		new object[] { new[] { "--client", "10.0.0.2:7778", "--spectate" } },
		new object[] { new[] { "--practice", "--map", "hills" } },
		new object[] { new[] { "--playdemo", "game.demo" } },
		new object[] { new[] { "--spectate" } },
		new object[] { new[] { "--edit", "ridge" } },
		new object[] { new[] { "--listen", "--agent-api", "7900", "--agent-unbounded", "--agent-omniscient" } },
		new object[] { new[] { "--server", "--map-upload-token", "0123456789abcdef0123" } },
		new object[] { Array.Empty<string>() },
	};

	[Theory]
	[MemberData(nameof(Launches))]
	public void ForMenu_LeavesNothingOfWhatTheLaunchDid(string[] args)
	{
		LaunchOptions launched = LaunchOptions.Parse(args);
		Assert.Null(launched.Error);

		LaunchOptions menu = launched.ForMenu();

		Assert.Null(menu.Error);
		Assert.Equal(LaunchMode.Offline, menu.Mode);
		Assert.Equal(LaunchOptions.DefaultHost, menu.Host);
		Assert.Null(menu.PlayDemo);
		Assert.Null(menu.RecordDemo);
		Assert.False(menu.Spectate);
		Assert.False(menu.Practice);
		Assert.Null(menu.MapReference);
		Assert.Null(menu.MapUploadToken);
		Assert.False(menu.Edit);
		Assert.Null(menu.EditName);
		Assert.False(menu.HasAgentApi);
		Assert.Null(menu.AgentToken);
		Assert.Equal(LaunchOptions.AgentLoopbackHost, menu.AgentHost);
		Assert.False(menu.AgentUnbounded);
		Assert.False(menu.AgentOmniscient);
	}

	[Fact]
	public void ForMenu_KeepsEverySettingThatConfiguresARound()
	{
		LaunchOptions menu = LaunchOptions.Parse(new[]
		{
			"--listen", "7778", "--bots", "4:1", "--bot-ai", "legacy", "--bot-kits", "default",
			"--unit-autonomy", "off", "--unit-pacing", "on", "--name", "den", "--no-advertise", "--no-ai-debug",
		}).ForMenu();

		Assert.Equal(4, menu.GroundBots);
		Assert.Equal(1, menu.StrategistBots);
		Assert.Equal(BotAi.Legacy, menu.BotAi);
		Assert.Equal(BotKits.Default, menu.BotKits);
		Assert.Equal(MicroAutonomy.Off, menu.UnitAutonomy);
		Assert.Equal(UnitPacing.On, menu.UnitPacing);
		Assert.Equal("den", menu.ServerName);
		Assert.False(menu.Advertise);
		Assert.False(menu.AiDebug);
		Assert.Equal(7778, menu.Port);
	}

	[Fact]
	public void ForMenu_KeepsTheSettingsUnset_WhereTheLaunchLeftThemUnset()
	{
		LaunchOptions menu = LaunchOptions.Parse(new[] { "--listen" }).ForMenu();

		Assert.Null(menu.GroundBots);
		Assert.Null(menu.StrategistBots);
		Assert.Null(menu.BotAi);
		Assert.Null(menu.BotKits);
		Assert.Null(menu.UnitAutonomy);
		Assert.Null(menu.UnitPacing);
		Assert.Null(menu.ServerName);
		Assert.True(menu.Advertise);
		Assert.True(menu.AiDebug);
	}

	[Fact]
	public void ForMenu_KeepsTheBotsBeingRefused()
	{
		LaunchOptions menu = LaunchOptions.Parse(new[] { "--listen", "--no-bots" }).ForMenu();

		Assert.Equal(0, menu.GroundBots);
		Assert.Equal(0, menu.StrategistBots);
	}

	[Theory]
	[InlineData(7778, "--listen", "7778")]
	[InlineData(7779, "--server", "7779")]
	[InlineData(LaunchOptions.DefaultPort, "--client", "10.0.0.2:7778")]
	[InlineData(LaunchOptions.DefaultPort, "--practice")]
	[InlineData(LaunchOptions.DefaultPort, "--listen")]
	public void ForMenu_KeepsTheHostsOwnPort_AndNotAClientsServers(int expected, params string[] args) =>
		Assert.Equal(expected, LaunchOptions.Parse(args).ForMenu().Port);

	[Theory]
	[InlineData()]
	[InlineData("--bots", "4:1", "--name", "den")]
	[InlineData("--no-advertise", "--bot-ai", "legacy", "--unit-pacing", "on")]
	public void ForMenu_OfALaunchThatDidNothing_IsThatLaunch(params string[] args)
	{
		LaunchOptions launched = LaunchOptions.Parse(args);

		Assert.Equal(launched.ToString(), launched.ForMenu().ToString());
	}

	[Theory]
	[MemberData(nameof(Launches))]
	public void ForMenu_OfALaunchWithNoRoundSettings_IsALaunchWithNoFlags_AndStaysOne(string[] args)
	{
		LaunchOptions menu = LaunchOptions.Parse(args).ForMenu();

		Assert.Equal(LaunchOptions.Offline.ToString(), menu.ToString());
		Assert.Equal(menu.ToString(), menu.ForMenu().ToString());
	}

	// ---- the autoloads ----------------------------------------------------------------

	[Fact]
	public void EveryAutoload_IsTheProcesssOrARounds_AndOnlyOne()
	{
		List<string> declared = DeclaredAutoloads().Select(a => a.Name).ToList();

		foreach (string name in declared)
		{
			Assert.True(Autoloads.Process.Contains(name) ^ Autoloads.Round.Contains(name),
				$"project.godot's autoload {name} has to be in exactly one of Autoloads.Process and Autoloads.Round");
		}

		foreach (string name in Autoloads.Process.Concat(Autoloads.Round))
		{
			Assert.Contains(name, declared);
		}

		Assert.Equal(declared.Count, Autoloads.Process.Count + Autoloads.Round.Count);
	}

	[Fact]
	public void TheRoundsAutoloads_AreListedInTheOrderTheEngineBuildsThem()
	{
		List<string> declared = DeclaredAutoloads().Select(a => a.Name).ToList();

		Assert.Equal(declared.Where(Autoloads.Round.Contains), Autoloads.Round);
	}

	[Fact]
	public void TheRoundsAutoloads_AreNodesBuiltFromCSharpScripts()
	{
		foreach ((string name, string path) in DeclaredAutoloads().Where(a => Autoloads.Round.Contains(a.Name)))
		{
			Assert.StartsWith("*res://", path);
			Assert.EndsWith(".cs", path);
			Assert.True(File.Exists(Repo(path.Substring("*res://".Length))), $"{name}: {path}");
		}
	}

	[Fact]
	public void Bootstrap_IsBuiltFirst()
	{
		Assert.Equal("Bootstrap", DeclaredAutoloads().First().Name);
	}

	/// <summary>project.godot's <c>[autoload]</c> section, in order: each name and what it was set to.</summary>
	private static List<(string Name, string Path)> DeclaredAutoloads()
	{
		var autoloads = new List<(string, string)>();
		bool inSection = false;
		foreach (string raw in File.ReadAllLines(Repo("project.godot")))
		{
			string line = raw.Trim();
			if (line.StartsWith('['))
			{
				inSection = line == "[autoload]";
				continue;
			}

			int equals = line.IndexOf('=');
			if (!inSection || equals <= 0)
			{
				continue;
			}

			autoloads.Add((line.Substring(0, equals), line.Substring(equals + 1).Trim('"')));
		}

		Assert.NotEmpty(autoloads);
		return autoloads;
	}

	private static string Repo(string relative)
	{
		for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
		{
			string candidate = Path.Combine(at.FullName, relative);
			if (File.Exists(candidate) && File.Exists(Path.Combine(at.FullName, "project.godot")))
			{
				return candidate;
			}
		}

		throw new FileNotFoundException(relative);
	}
}
