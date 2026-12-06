using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Gdpyr.Bots;
using Gdpyr.Core;
using Gdpyr.Fps;
using Gdpyr.Match;
using Gdpyr.Net;
using Gdpyr.Rts;
using Gdpyr.Sim;
using Gdpyr.Sim.AiDebug;
using Gdpyr.Sim.Htn;
using Gdpyr.Ui;
using Godot;

namespace Gdpyr.EngineChecks;

/// <summary>
/// A person's Take and Assault in the game (docs/SQUADS.md §6.2–§6.7, SQ6), run by
/// <c>scripts/squad-take-checks.sh</c> on a copy of the tree with this file added as an autoload;
/// not part of the game.
///
/// A listen host on <c>Test.tscn</c> at <c>--fixed-fps 60</c> with no bots takes the strategist
/// seat. Six riflemen are put 80 m apart, side to side, about 140 m from the far node. F selects
/// them, Y arms Take, and a right-click on the node gives it: the selection is not whole squads,
/// so it goes into squad 1 first. Then: every rifleman is under the Attack on the node, naming no
/// contact, in one board squad gathering at the staging point; the card's footer and the squad
/// bar's state say so; none goes on past the staging point while it gathers; the squad strikes
/// at 80 % within 12 m or at 30 s, and goes in; the node becomes the side's, and the Take holds
/// it. The AI debugger lists the squad under the host's peer with Stage, then Strike. Last, N,
/// Shift+right-click and a right-click give squad 1 an Assault with the staging point placed.
/// Every input is a key or mouse event through <c>Input.ParseInputEvent</c>.
///
/// One line per fact, <c>PASS</c> or <c>FAIL</c>; the process exits with the number that failed.
/// </summary>
public partial class SquadTakeChecks : Node
{
	private const int Second = SimConfig.TickRate;
	private const float FloorY = 0.5f;
	private const int Riflemen = 6;

	/// <summary>The far node on <c>Test.tscn</c> (<c>ResourceNode3</c>).</summary>
	private static readonly Vector3 NodeAt = new(-25f, FloorY, -100f);

	private IEnumerator<bool> _run;
	private int _failures;
	private int _facts;
	private bool _timedOut;

	public override void _Ready()
	{
		if (System.Environment.GetEnvironmentVariable("SQUAD_CHECK") != "listen")
		{
			SetPhysicsProcess(false);
			return;
		}

		ProcessMode = ProcessModeEnum.Always;
		_run = Listen();
		GD.Print("[checks] squad take check: listen");
	}

	public override void _PhysicsProcess(double delta)
	{
		bool more;
		try
		{
			more = _run.MoveNext();
		}
		catch (Exception e)
		{
			GD.PrintErr($"[checks] EXCEPTION {e}");
			_failures++;
			more = false;
		}

		if (!more)
		{
			GD.Print($"[checks] listen: {_facts - _failures} of {_facts} facts hold");
			SetPhysicsProcess(false);
			GetTree().Quit(_failures);
		}
	}

	// ---- plumbing ----------------------------------------------------------------------

	private void Fact(bool ok, string what)
	{
		_facts++;
		if (!ok)
		{
			_failures++;
		}

		GD.Print($"[checks] {(ok ? "PASS" : "FAIL")} listen: {what}");
	}

	private static void Measured(string what) => GD.Print($"[checks] measured listen: {what}");

	private static string F(float v, string format = "0.0") => v.ToString(format, CultureInfo.InvariantCulture);

	private static string V(Vector3 v) => $"({F(v.X)}, {F(v.Y)}, {F(v.Z)})";

	private static IEnumerable<bool> Wait(int ticks)
	{
		for (int i = 0; i < ticks; i++)
		{
			yield return true;
		}
	}

	private IEnumerable<bool> Until(Func<bool> condition, int maxTicks)
	{
		_timedOut = false;
		int n = 0;
		while (!condition())
		{
			if (n++ >= maxTicks)
			{
				_timedOut = true;
				yield break;
			}

			yield return true;
		}
	}

	private static void Move(Vector2 at) =>
		Input.ParseInputEvent(new InputEventMouseMotion { Position = at, GlobalPosition = at });

	private static void Button(MouseButton button, Vector2 at, bool pressed, bool shift = false) =>
		Input.ParseInputEvent(new InputEventMouseButton
		{
			ButtonIndex = button,
			Pressed = pressed,
			Position = at,
			GlobalPosition = at,
			Factor = 1f,
			ShiftPressed = shift,
			ButtonMask = pressed ? (button == MouseButton.Right ? MouseButtonMask.Right : MouseButtonMask.Left) : 0,
		});

	private static IEnumerable<bool> Click(MouseButton button, Vector2 at, bool shift = false)
	{
		Move(at);
		foreach (bool _ in Wait(2)) yield return true;
		Button(button, at, true, shift);
		foreach (bool _ in Wait(2)) yield return true;
		Button(button, at, false, shift);
		foreach (bool _ in Wait(3)) yield return true;
	}

	private static IEnumerable<bool> Key(Key key)
	{
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });
		foreach (bool _ in Wait(2)) yield return true;
		Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false });
		foreach (bool _ in Wait(2)) yield return true;
	}

	private static T Private<T>(object target, string field) =>
		(T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

	private static float Xz(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

	// ---- the check ---------------------------------------------------------------------

	private IEnumerator<bool> Listen()
	{
		while (!Session.InGame || CombatManager.Instance?.Local?.Character == null)
		{
			yield return true;
		}

		if (DisplayServer.GetName() == "headless")
		{
			GetTree().Root.Size = new Vector2I(1280, 720);
		}

		foreach (bool _ in Wait(30)) yield return true;
		CombatManager combat = CombatManager.Instance;
		PlayerCombat local = combat.Local;
		if (local.Team != Team.Strategist)
		{
			combat.RequestTeam(Team.Strategist);
		}

		StrategistController controller = null;
		foreach (bool _ in Until(() => (controller = combat.GetNodeOrNull<StrategistController>(
			"StrategistController")) != null, 10 * Second)) yield return true;
		Fact(!_timedOut && local.Team == Team.Strategist, "the listen host's player is the strategist, with a controller");
		if (controller == null)
		{
			yield break;
		}

		UnitManager units = UnitManager.Instance;
		BotDirector bots = PlayerManager.Instance.Bots;
		int peer = NetworkManager.Instance?.LocalPeerId ?? 1;
		var hud = controller.GetNode<StrategistHud>("StrategistHud");
		var camera = controller.GetNode<Camera3D>("StrategistCamera");
		Minimap map = hud.Minimap;
		Vector2 screen = GetViewport().GetVisibleRect().Size;
		Move(screen * 0.5f);
		Fact(bots.Ai == BotAi.Htn && units.SquadCommands is { Plans: true } && units.SquadCommandsGather,
			$"under --bot-ai {BotAiNames.Name(bots.Ai)}, Take and Assault are planned");

		ResourceNode node = UnitManager.NodeCovering(NodeAt);
		Fact(node != null, $"a control point covers {V(NodeAt)} ({node?.Name}, {F(node?.CaptureRadiusMeters ?? 0f)} m)");
		if (node == null)
		{
			yield break;
		}

		// ---- six riflemen, 80 m apart side to side ----
		var ids = new ushort[Riflemen];
		for (int i = 0; i < Riflemen; i++)
		{
			ids[i] = units.ServerPlaceUnit(UnitCatalog.Infantry, new Vector3(-65f + (16f * i), FloorY, 40f),
				Team.Strategist, OrderKind.None);
		}

		Fact(Array.TrueForAll(ids, id => id != 0), $"six riflemen placed, 80 m from the first to the last ({string.Join(", ", ids)})");
		foreach (bool _ in Wait(Second)) yield return true;

		// ---- the camera over the node, looking down: a click on the map ----
		Rect2 rect = map.GetGlobalRect();
		Vector2 onMap = rect.Position + map.View.ToMap(new Vector2(node.GlobalPosition.X, node.GlobalPosition.Z), map.MapSize);
		foreach (bool _ in Click(MouseButton.Left, onMap)) yield return true;
		Move(screen * 0.5f);
		foreach (bool _ in Wait(10)) yield return true;
		Vector2 nodeOnScreen = camera.UnprojectPosition(node.GlobalPosition);
		Measured($"camera at {V(camera.GlobalPosition)}, the node on screen at ({F(nodeOnScreen.X)}, {F(nodeOnScreen.Y)})");

		// ---- F, Y, right-click on the node ----
		foreach (bool _ in Key(Godot.Key.F)) yield return true;
		var selected = Private<List<Unit>>(controller, "_selected");
		Fact(selected != null && selected.Count == Riflemen, $"F selects the six ({selected?.Count})");

		foreach (bool _ in Key(Godot.Key.Y)) yield return true;
		Fact(Private<SquadCommandKind>(controller, "_armedCommand") == SquadCommandKind.Take, "Y arms Take");
		foreach (bool _ in Wait(3)) yield return true;
		string hint = Private<Label>(hud, "_cardHint")?.Text;
		Fact(hint == StrategistCards.RightClick(SquadCommandKind.Take, false, true), $"the card's footer says what the next right-click does (\"{hint}\")");
		Button[] buttons = Private<Button[]>(hud, "_squadCommandButtons");
		Fact(buttons != null && buttons[0].ButtonPressed && !buttons[1].ButtonPressed, "the card's Take button is lit, and Assault's is not");

		uint commandTick = NetworkManager.Instance?.Tick ?? 0;
		foreach (bool _ in Click(MouseButton.Right, nodeOnScreen)) yield return true;
		foreach (bool _ in Wait(2)) yield return true;

		RosterSquad squad = units.Roster.At(0);
		Fact(squad.Members == Riflemen && squad.Owner == peer,
			$"the selection, not whole squads, went into squad 1 first ({squad.Members} members, owner {squad.Owner})");
		RosterCommand command = squad.Command;
		Fact(command.Kind == SquadCommandKind.Take && command.Phase == RosterPhase.Gathering,
			$"squad 1 is on a Take, gathering ({command.Kind}, {command.Phase})");
		Fact(Xz(command.Target, node.GlobalPosition) < 0.5f && command.TargetOwnerId == OwnerId.None,
			$"its target is the node's middle, naming no contact ({V(command.Target)})");
		Fact(command.HasStaging && !command.StagingChosen, $"its staging point is computed ({V(command.StagingPoint)})");
		float stagingToNode = Xz(command.StagingPoint, node.GlobalPosition);
		Measured($"staging {F(stagingToNode)} m from the node; the riflemen {F(Xz(new Vector3(-25f, 0f, 40f), command.StagingPoint))} m from it");
		Fact(Private<SquadCommandKind>(controller, "_armedCommand") == SquadCommandKind.None, "the right-click disarms Take");

		// The members' orders and their board squad.
		int onAttack = 0;
		int boardSquad = -2;
		bool oneBoardSquad = true;
		foreach (ushort id in ids)
		{
			Unit unit = units.Find(id);
			if (unit != null && unit.Order.Kind == OrderKind.Attack && unit.Order.TargetOwnerId == OwnerId.None
				&& unit.OrderIssuer == peer)
			{
				onAttack++;
			}

			int s = units.Squads.SquadOf(id);
			oneBoardSquad &= s >= 0 && (boardSquad == -2 || boardSquad == s);
			boardSquad = s;
		}

		Fact(onAttack == Riflemen, $"every rifleman is under the Attack on the node, naming no contact, as the host ({onAttack})");
		Fact(oneBoardSquad && units.Squads.At(boardSquad).Phase == SquadPhase.Gathering,
			$"in one board squad, gathering ({boardSquad}, {units.Squads.At(Math.Max(boardSquad, 0)).Phase})");

		Fact(units.TrySquad(0, out SquadView view) && StrategistCards.ShowsStaging(view) && StrategistCards.ShowsTarget(view),
			$"the squad bar's state marks the staging point and the target ({view.Kind}, {view.Phase})");

		// ---- the AI debugger: Stage ----
		var publisher = new AiDebugPublisher(bots);
		var watch = new AiWatch { Flags = AiWatchFlags.Commander };
		watch.Selected.Add(AiEntityRef.Squad(peer, 0));
		HtnDomainMap squadMap = bots.CommanderPlanning.Map;
		AiDebugFrame frame = publisher.Build(NetworkManager.Instance?.Tick ?? 0, watch);
		AiSquad row = frame.Commander(peer)?.Squad(0);
		Fact(row != null && (row.Flags & AiSquadFlags.Person) != 0 && row.Goal == (byte)CommandGoal.Stage,
			$"the AI debugger lists squad 1 under peer {peer}, on Stage ({(row == null ? "none" : AiGoals.Name(HtnDomainKind.Squad, row.Goal))})");
		string plan = row == null ? string.Empty : HtnText.Plan(squadMap, row.Trace, HtnTextStyle.Plain);
		Measured($"plan while gathering: {plan.Replace('\n', '|')}");
		Fact(frame.Inspected.Count == 1 && frame.Inspected[0].Planning && frame.Inspected[0].Trace.HasPlan,
			"inspecting it shows its plan");

		// ---- the gathering, until the strike ----
		float nearestToNode = float.MaxValue;
		int ticks = 0;
		foreach (bool _ in Until(() =>
		{
			ticks++;
			foreach (ushort id in ids)
			{
				if (units.Find(id) is { } unit)
				{
					nearestToNode = Mathf.Min(nearestToNode, Xz(unit.GlobalPosition, node.GlobalPosition));
				}
			}

			return units.Roster.At(0).Command.Phase != RosterPhase.Gathering;
		}, 45 * Second)) yield return true;

		RosterPhase struck = units.Roster.At(0).Command.Phase;
		int near = 0;
		foreach (ushort id in ids)
		{
			if (units.Find(id) is { } unit && Xz(unit.GlobalPosition, command.StagingPoint) <= CommanderTraits.Default.AssembleMeters)
			{
				near++;
			}
		}

		float seconds = ticks / (float)Second;
		Measured($"strike after {F(seconds)} s with {near} of {Riflemen} within 12 m of the staging point");
		Fact(!_timedOut && struck == RosterPhase.Striking, $"the squad strikes ({struck})");
		Fact(near >= 5 || ticks >= CommanderTraits.Default.StageMaxTicks - 12,
			$"at 80 % within 12 m, or at 30 s ({near} of 6 within 12 m, {F(seconds)} s)");
		Fact(nearestToNode >= stagingToNode - 15f,
			$"while it gathered, none went on past the staging point (nearest {F(nearestToNode)} m from the node, staging {F(stagingToNode)} m)");

		frame = publisher.Build(NetworkManager.Instance?.Tick ?? 0, watch);
		row = frame.Commander(peer)?.Squad(0);
		Fact(row != null && row.Goal == (byte)CommandGoal.Strike,
			$"the AI debugger shows Strike ({(row == null ? "none" : AiGoals.Name(HtnDomainKind.Squad, row.Goal))})");
		plan = row == null ? string.Empty : HtnText.Plan(squadMap, row.Trace, HtnTextStyle.Plain);
		Measured($"plan once struck: {plan.Replace('\n', '|')}");
		Fact(units.Squads.At(units.Squads.SquadOf(ids[0])).Phase != SquadPhase.Gathering,
			$"the board squad no longer gathers ({units.Squads.At(units.Squads.SquadOf(ids[0])).Phase})");

		// ---- they go in, and the Take holds the node ----
		int onPad = 0;
		foreach (bool _ in Until(() =>
		{
			onPad = 0;
			foreach (ushort id in ids)
			{
				if (units.Find(id) is { } unit && node.Covers(unit.GlobalPosition))
				{
					onPad++;
				}
			}

			return onPad >= 5;
		}, 60 * Second)) yield return true;
		Fact(!_timedOut, $"they go in together: {onPad} of 6 on the node's pad");

		foreach (bool _ in Until(() => units.Roster.At(0).Command.Phase == RosterPhase.Holding, 60 * Second)) yield return true;
		Fact(!_timedOut && node.Capture.Owner == NodeHolder.Strategist,
			$"the node is the side's, and the Take holds it ({units.Roster.At(0).Command.Phase}, owner {node.Capture.Owner})");
		Measured($"{((NetworkManager.Instance?.Tick ?? 0) - commandTick) / (float)Second:0.0} s from the command to holding");

		// ---- N, Shift+right-click, right-click: an Assault with its staging point placed ----
		Fact(Private<byte>(controller, "_selectedSquads") == SquadRoster.MaskOf(0), "the selection is squad 1, whole");
		Vector3 point = node.GlobalPosition + new Vector3(30f, 0f, 0f);
		Vector3 placed = node.GlobalPosition + new Vector3(30f, 0f, 40f);
		foreach (bool _ in Key(Godot.Key.N)) yield return true;
		Fact(Private<SquadCommandKind>(controller, "_armedCommand") == SquadCommandKind.Assault, "N arms Assault");
		foreach (bool _ in Click(MouseButton.Right, camera.UnprojectPosition(placed), shift: true)) yield return true;
		Fact(Private<bool>(controller, "_hasChosenStaging") && Private<SquadCommandKind>(controller, "_armedCommand") == SquadCommandKind.Assault,
			"Shift+right-click places the staging point and leaves Assault armed");
		foreach (bool _ in Click(MouseButton.Right, camera.UnprojectPosition(point))) yield return true;
		foreach (bool _ in Wait(2)) yield return true;

		command = units.Roster.At(0).Command;
		Fact(command.Kind == SquadCommandKind.Assault && command.Phase == RosterPhase.Gathering && command.StagingChosen,
			$"squad 1 is on an Assault, gathering at the placed staging point ({command.Kind}, {command.Phase}, chosen {command.StagingChosen})");
		Fact(Xz(command.StagingPoint, placed) < 3f && Xz(command.Target, point) < 3f,
			$"the staging point and the target are where they were clicked (staging {V(command.StagingPoint)} for {V(placed)}, target {V(command.Target)} for {V(point)})");
		Fact(units.RejectedOrders == 0, $"no order was rejected ({units.RejectedOrders})");
	}
}
