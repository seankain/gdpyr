using System;
using Gdpyr.Net;
using Godot;

namespace Gdpyr.Core;

/// <summary>
/// Leaves a round for the main menu (docs/LAN.md §4.3): the pause menu's "Quit to main menu".
///
/// A round is not a scene. The map is one, but what is played on it — the roster, the clock
/// and the prediction ledger, the round and the economy, the units, the guns and the crew
/// vehicles — is held by the autoloads, which outlast every scene change and were written for
/// a process that plays one round and exits. So none of it is reset field by field here. The
/// link is closed, the map unloaded, and each of the round's autoloads
/// (<see cref="Autoloads.Round"/>) replaced with a new node of the same class, in the same
/// place under the root, built in the order the engine built the first ones. The next round
/// starts from the state a new process starts from, which is the one state every manager was
/// written for, and a field added to a manager later cannot be missed by a reset.
///
/// What a round leaves outside those nodes is put back here by name: the command line's own
/// round (<see cref="Bootstrap.UseMenuOptions"/>), the map and the host panel's settings
/// (<see cref="Session.ResetForMenu"/>), and what the menu asked a round for
/// (<see cref="PlayerManager.ForgetPending"/>). The rest of the process's static state is
/// either cleared by the node that set it as that node leaves the tree — the input focus, the
/// agent channel's event bus, every <c>Instance</c> — or is a catalog read once from its files.
/// </summary>
public static class RoundExit
{
	/// <summary>True from a request until the menu has been asked for.</summary>
	public static bool Pending { get; private set; }

	/// <summary>
	/// Leaves the round for the main menu at the end of this frame: deferred, because it is
	/// asked for by a button inside a node it frees, from that button's own signal. False, with
	/// nothing done, when this process is not in a round or is missing one of the round's
	/// autoloads, without which it could not play the next one. A second request while one is
	/// pending is the same request.
	/// </summary>
	public static bool ToMenu(SceneTree tree)
	{
		if (Pending)
		{
			return true;
		}

		if (tree?.Root == null || !Session.InGame)
		{
			return false;
		}

		foreach (string name in Autoloads.Round)
		{
			if (tree.Root.GetNodeOrNull(name) == null)
			{
				GD.PushError($"[session] cannot leave for the menu: this process has no /root/{name} to build again");
				return false;
			}
		}

		Pending = true;
		Callable.From(() => Leave(tree)).CallDeferred();
		return true;
	}

	private static void Leave(SceneTree tree)
	{
		GD.Print($"[session] leaving the round on {Session.Map} for the main menu");

		// Nothing is simulated from here: every manager's tick is gated on the phase
		// (PlayerManager._PhysicsProcess). The pause menu that asked paused the tree.
		Session.EnterMenu();
		tree.Paused = false;

		// The link, while the roster it was built for is still here.
		NetworkManager.Instance?.CloseLink();

		// The map, before the managers: what it registered with them is let go of by the
		// managers it registered with.
		tree.UnloadCurrentScene();

		Window root = tree.Root;
		int count = Autoloads.Round.Count;
		var classes = new Type[count];
		var places = new int[count];

		// Last first, the reverse of the order they were built in, as at a process's exit:
		// each one leaves the tree with the ones built before it still there to be read.
		for (int i = count - 1; i >= 0; i--)
		{
			Node old = root.GetNode(Autoloads.Round[i]);
			classes[i] = old.GetType();
			places[i] = old.GetIndex();
			root.RemoveChild(old);
			old.QueueFree();
		}

		PlayerManager.ForgetPending();
		Bootstrap.UseMenuOptions();
		Session.ResetForMenu();

		// First first, as the engine built them: each one's _Ready finds the ones before it,
		// and NetworkManager's reads the options above, which open no port and dial nobody.
		// Put back where the first ones were among the root's children, so that the process
		// order between them, the console and the scene is the one a new process has.
		for (int i = 0; i < count; i++)
		{
			var fresh = (Node)Activator.CreateInstance(classes[i]);
			fresh.Name = Autoloads.Round[i];
			root.AddChild(fresh);
			root.MoveChild(fresh, places[i]);
		}

		Error error = tree.ChangeSceneToFile(Session.MenuScenePath);
		if (error != Error.Ok)
		{
			GD.PrintErr($"[session] could not load {Session.MenuScenePath}: {error}");
		}

		Pending = false;
		GD.Print("[session] the round's managers are new; loading the main menu");
	}
}
