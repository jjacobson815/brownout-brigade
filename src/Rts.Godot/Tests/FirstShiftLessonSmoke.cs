using Godot;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Play the unchanged First Shift mission through its real simulation/commands and hint UI.</summary>
public partial class FirstShiftLessonSmoke : Node
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        GD.Print("PASS " + message);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 3)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static T Find<T>(Node node, string name) where T : Node =>
        node.FindChild(name, true, false) as T ?? throw new InvalidOperationException("Missing " + name);
    private void Step(SimDriver sim, int count = 1)
    {
        for (int i = 0; i < count; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
    }
    private async Task Click(Button button)
    {
        await Frames();
        var p = button.GetGlobalRect().GetCenter();
        Check(button.IsVisibleInTree() && GetViewport().GetVisibleRect().HasPoint(p), "actual button reachable " + button.Name);
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = p, GlobalPosition = p, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = p, GlobalPosition = p, Pressed = false }, true);
        await Frames(3);
    }
    private async Task Capture(string tag, Vector2I size, UiTextSize mode)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D36_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        GetViewport().Disable3D = false;
        try
        {
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, "physical capture " + tag);
            Check(image.SavePng(Path.Combine(dir, $"{tag}-{mode}-{size.X}x{size.Y}.png")) == Error.Ok, "captured " + tag);
        }
        finally { GetViewport().Disable3D = true; }
    }
    private async Task Cue(SimDriver sim, string expected, string? card, bool enabled)
    {
        sim._Process(0);
        await Frames();
        var lesson = Find<Label>(sim, "FirstShiftHint");
        var skip = Find<Button>(sim, "SkipHints");
        var sidebar = Find<Label>(sim, "TutorialHint");
        if (enabled)
        {
            Check(sim.CurrentHint?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true, "actual cue " + expected);
            Check(lesson.IsVisibleInTree() && lesson.Text.Contains(expected, StringComparison.OrdinalIgnoreCase) &&
                skip.IsVisibleInTree() && !sidebar.Visible, "one visible mission lesson, no duplicate sidebar hint");
            Check(sim.HintBuildingCard == card, "correct card highlight " + (card ?? "none"));
            var panel = Find<PanelContainer>(sim, "MissionGoalPanel");
            Check(panel.GetGlobalRect().Encloses(lesson.GetGlobalRect().Grow(-.5f)) &&
                  panel.GetGlobalRect().Encloses(skip.GetGlobalRect().Grow(-.5f)) &&
                  lesson.GetVisibleLineCount() >= lesson.GetLineCount(), "hint and skip fit goal panel");
        }
        else
        {
            Check(sim.CurrentHint is null && sim.HintBuildingCard is null && !lesson.IsVisibleInTree() &&
                  !skip.IsVisibleInTree() && !sidebar.Visible, "skip hides all lesson text and highlights");
        }
    }
    private async Task Build(SimDriver sim, string id, string display, Int2 tile, bool enabled,
        Vector2I size, UiTextSize mode, bool captureReady = false)
    {
        sim.SubmitCommand(new QueueBuildCommand(1, id));
        Step(sim);
        await Cue(sim, display + " queued", id, enabled);
        for (int i = 0; i < 400 && sim.CurrentSnapshot.GetPlayer(1)!.BuildingQueue is not { IsReady: true }; i++) Step(sim);
        Check(sim.CurrentSnapshot.GetPlayer(1)!.BuildingQueue.IsReady, "actual queue ready " + display);
        await Cue(sim, display + " READY", id, enabled);
        if (captureReady) await Capture("power-ready", size, mode);
        sim.BeginPlacementMode(id);
        await Cue(sim, "Place " + display, id, enabled);
        Check(sim.CanPlaceBuilding(id, tile), "legal placement " + display);
        sim.SubmitCommand(new PlaceBuildingCommand(1, id, tile));
        sim.CancelPlacementMode();
        Step(sim);
        Check(sim.CurrentSnapshot.Buildings.Any(b => b.OwnerId == 1 && b.DefId == id && b.OriginTile == tile),
            "actual placed " + display);
    }
    private async Task<ulong> Play(Vector2I size, UiTextSize mode, bool skip)
    {
        HintPreferences.Save(true);
        TextSizePreferences.Save(mode);
        SkirmishLaunch.Select(new SkirmishChoice("switchyard", "easy", 101, "first_shift"));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        try
        {
            await Frames(4);
            await Cue(sim, "Build a Power Plant", "power_plant", true);
            if (!skip) await Capture("first-hint", size, mode);
            if (skip)
            {
                await Click(Find<Button>(sim, "SkipHints"));
                Check(!sim.HintsEnabled && !HintPreferences.Load(), "actual Skip hints updates same persistent settings switch");
                await Cue(sim, "", null, false);
                await Capture("skipped", size, mode);
            }
            bool enabled = !skip;
            await Build(sim, "power_plant", "Power Plant", new Int2(2,5), enabled, size, mode, captureReady: enabled);
            Check(sim.CurrentSnapshot.Mission!.Goals.Any(g => g.Id == "build_power" && g.Status == MissionGoalStatus.Completed) &&
                  sim.CurrentSnapshot.CurrentTick < 180 * sim.Rules.Sim.TickRateHz, "first actual goal completed in under three match minutes");
            await Cue(sim, "Build an Ore Refinery", "refinery", enabled);
            if (enabled) await Capture("first-success", size, mode);
            await Build(sim, "refinery", "Ore Refinery", new Int2(9,5), enabled, size, mode);

            // Actual shortage: sell the first plant but leave the consuming refinery standing.
            var plant = sim.CurrentSnapshot.Buildings.Single(b => b.OwnerId == 1 && b.DefId == "power_plant");
            sim.SubmitCommand(new SellBuildingCommand(1, plant.Id));
            Step(sim);
            Check(sim.CurrentSnapshot.GetPlayer(1)!.IsLowPower, "real low power after plant sold");
            await Cue(sim, "Low power", "power_plant", enabled);
            if (enabled) await Capture("low-power", size, mode);
            await Build(sim, "power_plant", "Power Plant", new Int2(2,5), enabled, size, mode);
            Check(!sim.CurrentSnapshot.GetPlayer(1)!.IsLowPower, "actual replacement restores power");
            await Cue(sim, "Build a Barracks", "barracks", enabled);
            await Build(sim, "barracks", "Barracks", new Int2(5,9), enabled, size, mode);
            await Cue(sim, "Train 3 Rifle Infantry", null, enabled);
            if (enabled) await Capture("train-three", size, mode);
            sim.SubmitCommand(new QueueBuildCommand(1, "infantry"));
            for (int i = 0; i < 400 && !sim.CurrentSnapshot.Units.Any(u => u.OwnerId == 1 && u.DefId == "infantry"); i++) Step(sim);
            var rifle = sim.CurrentSnapshot.Units.First(u => u.OwnerId == 1 && u.DefId == "infantry");
            Check(sim.CurrentSnapshot.Mission!.Goals.Single(g => g.Id == "train_infantry").Status == MissionGoalStatus.Pending,
                "one infantry does not finish the three-infantry goal");
            sim.SetSelectedUnits([rifle.Id]);
            await Cue(sim, "Train 3 Rifle Infantry", null, enabled);
            Check(Find<Control>(sim, "SidebarPanel").FindChildren("*", "Label", true, false).OfType<Label>()
                .Any(l => l.Text.Contains("L-Click: Move/Attack")), "existing contextual control names left-click move and attack");
            sim.SubmitCommand(new MoveUnitsCommand(1, [rifle.Id], new Int2(8,12)));
            Step(sim, 20);
            Check(sim.CurrentSnapshot.Units.First(u => u.Id == rifle.Id).Pos != rifle.Pos,
                "real move order advances newly trained infantry");
            for (int i = 0; i < 2; i++) sim.SubmitCommand(new QueueBuildCommand(1, "infantry"));
            for (int i = 0; i < 600 && sim.CurrentSnapshot.Match.Phase != MatchPhase.Ended; i++) Step(sim);
            Check(sim.CurrentSnapshot.Match.Phase == MatchPhase.Ended && sim.CurrentSnapshot.Match.WinnerPlayerId == 1,
                "actual unchanged mission win, with hints or skipped");
            await Frames(3);
            Check(sim.CurrentHint is null && !Find<Label>(sim, "FirstShiftHint").IsVisibleInTree(), "no coaching after victory");
            if (skip)
            {
                Check(!HintPreferences.Load(), "skip remains persisted after mission");
                sim.SetHintsEnabled(true);
                Check(HintPreferences.Load(), "existing switch can restore hints");
            }
            return sim.CompletedSessionForReplay().World.ComputeStateHash();
        }
        finally { sim.QueueFree(); await Frames(5); }
    }
    private async void Run()
    {
        try
        {
            if (System.Environment.GetEnvironmentVariable("BB_D36_ISOLATED_SETTINGS") != "1")
                throw new InvalidOperationException("Use isolated user data.");
            ProcessMode = ProcessModeEnum.Always;
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                GetViewport().Disable3D = true;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>())
                {
                    ulong with = await Play(size, mode, skip: false);
                    ulong without = await Play(size, mode, skip: true);
                    Check(with == without, "hints and actual Skip produce identical final state hash");
                }
            }
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D36 FIRST SHIFT LESSON SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D36 FIRST SHIFT LESSON SMOKE FAILED: " + e);
            GetTree().Quit(1);
        }
    }
}
