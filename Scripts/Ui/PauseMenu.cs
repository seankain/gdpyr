using Gdpyr.Core;
using Gdpyr.Match;
using Godot;

namespace Gdpyr.Ui;

// Behavior for PauseMenu.tscn. Shown when the player presses Escape:
// pauses the game, frees the mouse and offers Resume / Loadout / Quit to main menu /
// Quit to desktop.
public partial class PauseMenu : Control
{
	private Button _resumeButton;
	private Button _loadoutButton;
	private Button _mainMenuButton;
	private Button _quitButton;

	public override void _Ready()
	{
		// Keep processing input even while the SceneTree is paused so the
		// menu buttons and the Escape toggle keep working.
		ProcessMode = ProcessModeEnum.Always;

		_resumeButton = GetNode<Button>("Center/Buttons/ResumeButton");
		_mainMenuButton = GetNode<Button>("Center/Buttons/MainMenuButton");
		_quitButton = GetNode<Button>("Center/Buttons/QuitButton");

		// The loadout screen's row (docs/LOADOUT_V2.md §7.5, #126): it resumes the game and
		// opens the screen, which holds the player still without pausing anything (D50).
		_loadoutButton = new Button
		{
			Name = "LoadoutButton",
			Text = "Loadout   L",
			CustomMinimumSize = _resumeButton.CustomMinimumSize,
		};
		_resumeButton.GetParent().AddChild(_loadoutButton);
		_resumeButton.GetParent().MoveChild(_loadoutButton, _resumeButton.GetIndex() + 1);

		_resumeButton.Pressed += Resume;
		_loadoutButton.Pressed += OpenLoadout;
		_mainMenuButton.Pressed += QuitToMainMenu;
		_quitButton.Pressed += Quit;

		Hide();
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		// Escape closes the loadout screen, not the game (docs/LOADOUT_V2.md §7.5). The
		// screen takes it in _Input and marks it handled; this is for an Escape that arrives
		// while the screen is up by any other road.
		if (@event is InputEventKey eventKey && eventKey.Pressed && !eventKey.Echo
			&& eventKey.Keycode == Key.Escape && !InputFocus.Menu && !RoundExit.Pending)
		{
			Toggle();
			GetViewport().SetInputAsHandled();
		}
	}

	private void Toggle()
	{
		if (Visible)
		{
			Resume();
		}
		else
		{
			Pause();
		}
	}

	private void Pause()
	{
		GetTree().Paused = true;
		Input.MouseMode = Input.MouseModeEnum.Visible;
		_loadoutButton.Disabled = !(CombatManager.Instance?.CanOpenLoadout ?? false);
		Show();
		_resumeButton.GrabFocus();
	}

	private void Resume()
	{
		Hide();
		GetTree().Paused = false;
		Input.MouseMode = Input.MouseModeEnum.Captured;
	}

	private void OpenLoadout()
	{
		Resume();
		CombatManager.Instance?.OpenLoadoutScreen();
	}

	/// <summary>
	/// Leaves the round for the main menu rather than the process for the desktop
	/// (docs/LAN.md §4.3). A host's round ends with it, for everybody connected to it. The
	/// menu stays up and paused until the round is gone at the end of the frame, with its
	/// buttons off so that nothing else is asked of a round that is going.
	/// </summary>
	private void QuitToMainMenu()
	{
		if (!RoundExit.ToMenu(GetTree()))
		{
			return;
		}

		_resumeButton.Disabled = true;
		_loadoutButton.Disabled = true;
		_mainMenuButton.Disabled = true;
		_quitButton.Disabled = true;
	}

	private void Quit()
	{
		GetTree().Quit();
	}
}
