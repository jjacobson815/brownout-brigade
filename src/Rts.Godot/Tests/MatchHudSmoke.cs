using Godot;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Simulation;
using System.Reflection;
using System.Text.Json;

namespace Rts.GodotApp;

/// <summary>Actual HUD buttons and keyboard through Godot viewport input, with deterministic queue comparison.</summary>
public partial class MatchHudSmoke : Node
{
    private static string Settings => ProjectSettings.GlobalizePath("user://settings.cfg");
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static SimWorld World(SimDriver sim) =>
        (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
    private static T Find<T>(Node root, string name) where T : Node =>
        root.FindChild(name, true, false) as T ?? throw new InvalidOperationException("Missing " + name);
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task<SimDriver> Scene()
    {
        for (int i = 0; i < 120; i++)
        {
            if (GetTree().CurrentScene is SimDriver sim)
            {
                sim.SetProcess(false);
                sim.Audio.SetPaused(true);
                await Frames(3);
                return sim;
            }
            await Frames(1);
        }
        throw new InvalidOperationException("match scene did not open");
    }
    private async Task KeyPress(Key key)
    {
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = false }, true);
        await Frames(1);
    }
    private async Task ClickPoint(Vector2 p, bool shift = false)
    {
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p,
            ShiftPressed = shift }, true);
        await Frames(2);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, Pressed = true,
            ShiftPressed = shift, ButtonIndex = MouseButton.Left }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, Pressed = false,
            ShiftPressed = shift, ButtonIndex = MouseButton.Left }, true);
        await Frames(2);
    }
    private async Task Click(Button b)
    {
        Check(b.IsVisibleInTree() && !b.Disabled && GetViewport().GetVisibleRect().Encloses(b.GetGlobalRect().Grow(-.5f)),
            "actual button visible and reachable: " + b.Name);
        await ClickPoint(b.GetGlobalRect().GetCenter());
    }

    private async Task Capture(string tag, Vector2I size, UiTextSize mode)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D35_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        bool old = GetViewport().Disable3D;
        try
        {
            GetViewport().Disable3D = false;
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, "physical rendered " + tag);
            Check(image.SavePng(Path.Combine(dir, $"{tag}-{mode}-{size.X}x{size.Y}.png")) == Error.Ok, "captured " + tag);
        }
        finally { GetViewport().Disable3D = old; }
    }
    private static ISimCommand[] Take(SimDriver sim)
    {
        var commands = new List<ISimCommand>();
        World(sim).CommandQueue.DrainInto(commands);
        return commands.ToArray();
    }
    private static string[] Signatures(IEnumerable<ISimCommand> commands) => commands
        .Select(c => c.GetType().Name + ":" + JsonSerializer.Serialize(c, c.GetType())).ToArray();
    private static string ClockText(SimDriver sim)
    {
        int seconds = sim.CurrentSnapshot.CurrentTick / sim.Rules.Sim.TickRateHz;
        return $"{seconds / 60:D2}:{seconds % 60:D2}";
    }
    private static Rect2[] CardRects(SidebarUI sidebar)
    {
        var grid = (GridContainer)typeof(SidebarUI).GetField("_grid", Private)!.GetValue(sidebar)!;
        return grid.GetChildren().OfType<Control>().Select(x => x.GetGlobalRect()).ToArray();
    }

    private async Task RunSize(Vector2I size, UiTextSize mode)
    {
        TextSizePreferences.Save(mode);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene();
        var world = World(sim);
        var clock = Find<Label>(sim, "MatchClock");
        var clockPanel = Find<PanelContainer>(sim, "MatchClockPanel");
        var speedPanel = Find<PanelContainer>(sim, "MatchSpeedPanel");
        var menu = Find<Button>(sim, "HudMenuButton");
        var orders = Find<HBoxContainer>(sim, "UnitOrderButtons");
        var attack = Find<Button>(sim, "HudAttackMove");
        var stop = Find<Button>(sim, "HudStop");
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
        sim._Process(0);
        Check(clock.Text == ClockText(sim) && clock.Visible && !speedPanel.Visible && !orders.Visible,
            "clock visible at normal speed; no order buttons without selection");
        int from = world.CurrentTick;
        for (int i = 0; i < 20; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        Check(world.CurrentTick - from == 20 && clock.Text == ClockText(sim), "normal clock follows 20 actual simulation ticks per second");
        await Capture("clock-normal", size, mode);
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        int prior = world.CurrentTick;
        for (int i = 0; i < 10; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        Check(world.CurrentTick - prior == 20 && clock.Text == ClockText(sim), "double speed clock follows 20 ticks in half the real time");
        await Frames();
        Check(!clockPanel.GetGlobalRect().Intersects(speedPanel.GetGlobalRect()) &&
            !clockPanel.GetGlobalRect().Intersects(menu.GetGlobalRect()) &&
            GetViewport().GetVisibleRect().Encloses(clockPanel.GetGlobalRect().Grow(-.5f)),
            "clock fits beside speed and clear of menu");
        string frozenText = clock.Text;
        int frozenTick = world.CurrentTick;
        sim.OpenPauseMenu();
        sim.SetProcess(true);
        await Frames(20);
        Check(GetTree().Paused && world.CurrentTick == frozenTick && clock.Text == frozenText,
            "real pause freezes clock and simulation");
        await Capture("clock-paused", size, mode);
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        await Click(Find<Button>(pause, "Resume"));
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        await Frames(3);
        Check(!GetTree().Paused, "resume restores live HUD");

        // Use the same visible position and selected unit for both input paths.
        var selected = sim.CurrentSnapshot.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
        Rect2[] initialCards = CardRects(sidebar);
        sim.SetSelectedUnits([selected.Id]);
        sim._Process(0);
        await Frames(3);
        Check(orders.Visible && CardRects(sidebar).SequenceEqual(initialCards), "selection HUD appears without shifting card slots");
        Check(orders.GetGlobalRect().End.X < sidebar.GetGlobalRect().Position.X &&
              GetViewport().GetVisibleRect().Encloses(orders.GetGlobalRect().Grow(-.5f)) &&
              !attack.GetGlobalRect().Intersects(stop.GetGlobalRect()),
            "compact two-button order HUD fits playfield and leaves room for further controls");

        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        Vector2? point = null;
        for (int y = 14; y <= 23 && point is null; y++)
        for (int x = 13; x <= 23 && point is null; x++)
        {
            if (!world.Map.IsPassable(new Int2(x,y)) ||
                System.Math.Abs(x - selected.Pos.ToTile(sim.CurrentSnapshot.MilliPerTile).X) +
                System.Math.Abs(y - selected.Pos.ToTile(sim.CurrentSnapshot.MilliPerTile).Y) < 5) continue;
            var ground = new Vector3(x + .5f, 0, y + .5f);
            var screen = camera.UnprojectPosition(ground);
            if (screen.X > 180 && screen.X < sidebar.GetGlobalRect().Position.X - 90 &&
                screen.Y > 110 && screen.Y < GetViewport().GetVisibleRect().Size.Y - 90 &&
                !sim.TryPickEnemyUnderCursor(ground, out _)) point = screen;
        }
        Check(point.HasValue, "visible ground target not obscured by HUD");
        Check(Take(sim).Length == 0, "initial local command queue empty");
        ulong state = world.ComputeStateHash();
        async Task<ISimCommand[]> Attack(bool mouse, bool shift)
        {
            if (mouse) await Click(attack); else await KeyPress(Key.A);
            sim._Process(0);
            await Frames(2);
            Check(sim.CursorMode == CursorMode.AttackMove && attack.ButtonPressed && Take(sim).Length == 0,
                (mouse ? "mouse" : "key") + " A enters attack mode without a command");
            await ClickPoint(point!.Value, shift);
            sim._Process(0);
            await Frames();
            Check(sim.CursorMode == CursorMode.Select && !attack.ButtonPressed, "one ground click consumes attack mode");
            return Take(sim);
        }

        var keyNormal = await Attack(mouse: false, shift: false);
        var mouseNormal = await Attack(mouse: true, shift: false);
        Check(Signatures(keyNormal).SequenceEqual(Signatures(mouseNormal)) &&
            keyNormal.Length == 2 && keyNormal[0] is AttackMoveCommand && keyNormal[1] is AirStrikeCommand,
            "ordinary mouse A and key A produce identical actual orders");
        var keyShift = await Attack(mouse: false, shift: true);
        var mouseShift = await Attack(mouse: true, shift: true);
        Check(Signatures(keyShift).SequenceEqual(Signatures(mouseShift)) &&
            keyShift.Length == 1 && keyShift[0] is QueueAttackMoveCommand,
            "Shift-click queues exactly the same attack-move using button or key");

        // Stop clears mode and issues the same selected-unit command, including
        // if the user was preparing an attack-move.
        await KeyPress(Key.A);
        await KeyPress(Key.S);
        var keyStop = Take(sim);
        await Click(attack);
        await Click(stop);
        sim._Process(0);
        var mouseStop = Take(sim);
        Check(Signatures(keyStop).SequenceEqual(Signatures(mouseStop)) &&
            mouseStop.Length == 1 && mouseStop[0] is StopCommand && sim.CursorMode == CursorMode.Select,
            "mouse Stop is identical to key S and exits attack mode");
        var jet = sim.CurrentSnapshot.Units.First(u => u.OwnerId == 1 && u.Aircraft is not null);
        sim.SetSelectedUnits([jet.Id]);
        sim._Process(0);
        await Frames();
        var jetKeyQueued = await Attack(mouse: false, shift: true);
        var jetMouseQueued = await Attack(mouse: true, shift: true);
        Check(jetKeyQueued.Length == 0 && jetMouseQueued.Length == 0, "aircraft never gain Shift-queued orders from HUD");
        await KeyPress(Key.S);
        var jetKeyStop = Take(sim);
        await Click(stop);
        var jetMouseStop = Take(sim);
        Check(Signatures(jetKeyStop).SequenceEqual(Signatures(jetMouseStop)) &&
            jetMouseStop.Length == 1 && jetMouseStop[0] is StopCommand,
            "aircraft return-to-base uses identical mouse/keyboard Stop command");
        sim.SetSelectedUnits([selected.Id]);
        sim._Process(0);
        Check(world.ComputeStateHash() == state && sim.SelectedUnitIds.SequenceEqual(new[] { selected.Id }),
            "queue comparison did not change state or selection");

        // Execute a real mouse attack-move through the driver, not only a
        // fabricated command comparison. The chosen tank starts moving.
        await Click(attack);
        await ClickPoint(point!.Value);
        var posBefore = World(sim).Units.Single(u => u.Id == selected.Id).Pos;
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        for (int i = 0; i < 12; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        Check(World(sim).Units.Single(u => u.Id == selected.Id).Pos != posBefore,
            "actual mouse order advanced a moving unit");
        await Capture("orders-double", size, mode);
        await Click(stop);
        sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        Check(sim.CursorMode == CursorMode.Select, "real Stop issued after movement");
        sim.SetSelectedUnits([]);
        sim._Process(0);
        await Frames();
        Check(!orders.Visible, "order HUD disappears when selection clears");
        Check(CardRects(sidebar).SequenceEqual(initialCards), "order HUD never moved card slots");
        sim.QueueFree();
        await Frames(4);
    }

    private async Task RestoredClock()
    {
        // A real saved mission advances over a minute, then enters the normal
        // scene through Continue's validated-session handoff.
        TextSizePreferences.Save(UiTextSize.Large);
        var live = MatchSaveSession.Create(SkirmishLaunch.DataDirectory(), "switchyard", "easy", 101, "first_shift");
        for (int i = 0; i < 1200; i++) live.Step();
        string path = ProjectSettings.GlobalizePath("user://match.save");
        live.Save(path);
        var restored = MatchSaveSession.Restore(path, SkirmishLaunch.DataDirectory());
        SkirmishLaunch.SelectRestored(restored);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene();
        var clock = Find<Label>(sim, "MatchClock");
        Check(clock.Text == "01:00" && clock.Text == ClockText(sim), "restored clock starts at the saved minute, not zero");
        var clockPanel = Find<PanelContainer>(sim, "MatchClockPanel");
        var goal = Find<PanelContainer>(sim, "MissionGoalPanel");
        Check(!clockPanel.GetGlobalRect().Intersects(goal.GetGlobalRect()), "large mission HUD clock does not cover goal panel");
        Check(File.Exists(path), "reading the clock never touches saved match");
        sim.QueueFree();
        await Frames(4);
    }

    private async void Run()
    {
        try
        {
            if (System.Environment.GetEnvironmentVariable("BB_D35_ISOLATED_SETTINGS") != "1" || File.Exists(Settings))
                throw new InvalidOperationException("Use a fresh isolated user folder for HUD smoke.");
            GetTree().CurrentScene = null;
            ProcessMode = ProcessModeEnum.Always;
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
            {
                if (DisplayServer.GetName() == "headless") GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
                else GetWindow().Size = size;
                GetViewport().Disable3D = true;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>()) await RunSize(size, mode);
            }
            await RestoredClock();
            TextSizePreferences.Save(UiTextSize.Normal);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D35 MATCH HUD SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D35 MATCH HUD SMOKE FAILED: " + e);
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
