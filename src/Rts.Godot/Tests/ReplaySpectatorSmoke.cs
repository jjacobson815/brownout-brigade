using Godot;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using System.Reflection;
using System.Text.Json;

namespace Rts.GodotApp;

/// <summary>Actual result screen and spectator scene transitions; no artificial world edits.</summary>
public partial class ReplaySpectatorSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static string Slot => ProjectSettings.GlobalizePath("user://match.save");
    private static string BestTime => ProjectSettings.GlobalizePath("user://best-match-times.json");
    private static byte[] BestBytes() => File.Exists(BestTime) ? File.ReadAllBytes(BestTime) : [];
    private static string Settings => ProjectSettings.GlobalizePath("user://settings.cfg");
    private static string Data => SkirmishLaunch.DataDirectory();
    private static SimWorld World(SimDriver sim) =>
        (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
    private static Button Button(Node root, string name) =>
        root.FindChild(name, true, false) as Button ?? throw new InvalidOperationException("Missing button " + name);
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

    private async Task<SimDriver> Scene(bool replay, SimDriver? previous = null)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (GetTree().CurrentScene is SimDriver sim && !ReferenceEquals(previous, sim) && sim.IsWatchingReplay == replay)
            {
                sim.SetProcess(false);
                sim.Audio.SetPaused(true);
                await Frames(2);
                return sim;
            }
            if (time.Elapsed.TotalSeconds > 30) throw new InvalidOperationException("Match/replay scene did not open");
            await Frames(1);
        }
    }

    private async Task Reveal(Button button)
    {
        for (Node? p = button.GetParent(); p is not null; p = p.GetParent())
            if (p is ScrollContainer scroll) scroll.EnsureControlVisible(button);
        button.GrabFocus();
        await Frames(3);
    }

    private async Task Click(Button button)
    {
        await Reveal(button);
        Check(button.IsVisibleInTree() && !button.Disabled, "actual accessible " + button.Name);
        Vector2 pnt = button.GetGlobalRect().GetCenter();
        Check(GetViewport().GetVisibleRect().HasPoint(pnt), "button center on screen");
        GetViewport().PushInput(new InputEventMouseMotion { Position = pnt, GlobalPosition = pnt }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = pnt, GlobalPosition = pnt,
            ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = pnt, GlobalPosition = pnt,
            ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames(1);
    }

    private async Task Capture(string tag, Vector2I size, UiTextSize mode)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D26_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        bool wasDisabled = GetViewport().Disable3D;
        try
        {
            GetViewport().Disable3D = false;
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, "actual rendered " + tag);
            Check(image.SavePng(Path.Combine(dir, $"{tag}-{mode}-{size.X}x{size.Y}.png")) == Error.Ok, "captured " + tag);
        }
        finally { GetViewport().Disable3D = wasDisabled; }
    }

    private static void Step(SimDriver sim, int count)
    {
        for (int i = 0; i < count; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
    }

    private static void SellOwn(SimDriver sim)
    {
        foreach (var building in World(sim).Buildings.Where(b => b.OwnerId == 1).ToArray())
            sim.SubmitCommand(new SellBuildingCommand(1, building.Id));
    }

    private async Task VerifyWatch(SimDriver original, Vector2I size, UiTextSize mode, bool capture, bool exitEarly)
    {
        var live = World(original);
        var finalHash = live.ComputeStateHash();
        int finalTick = live.CurrentTick;
        string result = JsonSerializer.Serialize(original.GetMatchResults());
        var settings = File.ReadAllBytes(Settings);
        var save = File.ReadAllBytes(Slot);
        var progress = MissionProgress.Load();
        var best = BestBytes();
        Check(live.Match.Phase == MatchPhase.Ended && finalTick > 100, "genuine completed recorded match");
        int finalPending = live.CommandQueue.Count;
        original.SubmitCommand(new QueueBuildCommand(1, "power_plant"));
        Check(live.CommandQueue.Count == finalPending && live.ComputeStateHash() == finalHash,
            "finished original refuses an order before replay preparation");
        await Frames(4);
        if (capture)
        {
            await Reveal(Button(original, "WatchReplay"));
            await Capture("result-watch", size, mode);
        }
        await Click(Button(original, "WatchReplay"));
        var sim = await Scene(replay: true, previous: original);
        Check(!IsInstanceValid(original), "original scene replaced by separate replay scene");
        Check(!ReferenceEquals(live, World(sim)) && sim.ReplayTotalTicks == finalTick,
            "new replay world begins from recorded session, not the live result");
        Check(sim.CurrentSnapshot.CurrentTick < 10, "replay starts from the beginning");
        Check(sim.CurrentSnapshot.Visibility!.States.All(s => s == VisibilityState.Visible) &&
            sim.CurrentSnapshot.Units.Count == World(sim).CreateSnapshot().Units.Count &&
            sim.CurrentSnapshot.Buildings.Count == World(sim).CreateSnapshot().Buildings.Count &&
            sim.CurrentSnapshot.OreTiles.Count == World(sim).CreateSnapshot().OreTiles.Count,
            "spectator actually sees all tiles, entities and ore");
        Check(!sim.GetNode<CanvasLayer>("Sidebar").Visible && !sim.GetNode<BoxSelector>("BoxSelector").IsProcessing() &&
            sim.GetNodeOrNull<PauseOverlay>("PauseOverlay") is null && sim.GetNodeOrNull<MatchOverlay>("MatchOverlay") is null,
            "playable sidebar, order input, save and live mission result are unavailable");
        if (capture) await Capture("replay", size, mode);

        var overlay = sim.GetNode<ReplayOverlay>("ReplayOverlay");
        var panel = (PanelContainer)overlay.FindChild("ReplayPanel", true, false)!;
        Check(panel.Size.X <= 241 && GetViewport().GetVisibleRect().Encloses(panel.GetGlobalRect().Grow(-.5f)),
            "replay sidebar stays inside fixed playfield boundary");
        foreach (var control in panel.FindChildren("*", "Control", true, false).OfType<Control>().Where(c => c.IsVisibleInTree()))
        {
            if (control is Label label && label.Text.Length > 0)
                Check(label.GetVisibleLineCount() >= label.GetLineCount() && label.Size.Y + .5f >= label.GetCombinedMinimumSize().Y,
                    "visible replay label fits " + label.Name);
            if (control is Button button)
                Check(panel.GetGlobalRect().Encloses(button.GetGlobalRect().Grow(-.5f)) &&
                    button.Size.X + .5f >= button.GetCombinedMinimumSize().X,
                    "replay control fits " + button.Name);
        }
        await Click(Button(overlay, "ReplayPause"));
        Check(sim.ReplayPaused, "real pause button pauses spectator");
        int tick = World(sim).CurrentTick;
        ulong before = World(sim).ComputeStateHash();
        int pending = World(sim).CommandQueue.Count;
        var minimap = (Minimap)overlay.FindChild("ReplayMinimap", true, false)!;
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        Vector3 cameraBefore = camera.GlobalPosition;
        Vector2 mapPoint = minimap.GetGlobalRect().Position + minimap.Size * .85f;
        GetViewport().PushInput(new InputEventMouseMotion { Position = mapPoint, GlobalPosition = mapPoint }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = mapPoint, GlobalPosition = mapPoint, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = mapPoint, GlobalPosition = mapPoint, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        Check(camera.GlobalPosition.DistanceTo(cameraBefore) > 5f &&
            World(sim).CurrentTick == tick && World(sim).CommandQueue.Count == pending,
            "actual minimap click moves spectator camera while paused without issuing an order");
        var yard = World(sim).Buildings.First(b => b.OwnerId == 1);
        sim.SubmitCommand(new SellBuildingCommand(1, yard.Id));
        sim.SubmitCommand(new QueueBuildCommand(1, "power_plant"));
        sim.BeginPlacementMode("power_plant");
        sim.SetSelectedUnits(World(sim).Units.Where(u => u.OwnerId == 1).Select(u => u.Id));
        var selector = sim.GetNode<BoxSelector>("BoxSelector");
        foreach (Key k in new[] { Key.Z, Key.A, Key.S, Key.F, Key.F1, Key.Key1 })
        {
            var evt = new InputEventKey { Keycode = k, Pressed = true };
            // Also exercise direct dispatch: disabled processors alone are not the authority boundary.
            selector._UnhandledInput(evt);
            GetViewport().PushInput(evt, true);
            GetViewport().PushInput(new InputEventKey { Keycode = k, Pressed = false }, true);
        }
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = new Vector2(300,300), Pressed = true }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = new Vector2(300,300), Pressed = false }, true);
        Step(sim, 10);
        Check(World(sim).CurrentTick == tick && World(sim).ComputeStateHash() == before &&
            World(sim).CommandQueue.Count == pending && sim.SelectedUnitIds.Count == 0 && sim.PlacingBuildingDefId is null,
            "paused replay and mouse/keyboard/direct orders cannot change world or selection");
        if (capture) await Capture("replay-paused", size, mode);

        if (exitEarly)
        {
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, true);
            await Frames(1);
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = false }, true);
            var returnedEarly = await Scene(replay: false, previous: sim);
            Check(returnedEarly.IsReturningResult && ReferenceEquals(live, World(returnedEarly)) &&
                  World(returnedEarly).ComputeStateHash() == finalHash && finalTick == World(returnedEarly).CurrentTick &&
                  JsonSerializer.Serialize(returnedEarly.GetMatchResults()) == result,
                "early exit returns the same frozen original result");
            Check(save.SequenceEqual(File.ReadAllBytes(Slot)) && settings.SequenceEqual(File.ReadAllBytes(Settings)),
                "early exit leaves save and settings byte identical");
            await Click(Button(returnedEarly, "WatchReplay"));
            sim = await Scene(replay: true, previous: returnedEarly);
            overlay = sim.GetNode<ReplayOverlay>("ReplayOverlay");
        }
        else
        {
            await Click(Button(overlay, "ReplayPause"));
            Check(!sim.ReplayPaused, "actual Resume button resumes replay");
        }
        sim.Audio.SetPaused(true);

        foreach (var speed in Enum.GetValues<MatchSpeed>())
        {
            await Click(Button(overlay, "ReplaySpeed" + speed));
            Check(sim.Speed == speed && Button(overlay, "ReplaySpeed" + speed).ButtonPressed,
                "actual replay speed control: " + speed);
            sim.SetReplayPaused(true);
            sim.SetReplayPaused(false);
            sim.Audio.SetPaused(true);
            int start = World(sim).CurrentTick;
            Step(sim, 12);
            int expected = (int)(12 * MatchSpeedPreferences.Multiplier(speed));
            int advanced = World(sim).CurrentTick - start;
            Check(System.Math.Abs(advanced - expected) <= 1, $"replay speed {speed}: {advanced} recorded ticks vs {expected}");
        }
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        int guard = finalTick + 10;
        while (!sim.ReplayFinished && !sim.ReplayFailed && guard-- > 0) Step(sim, 1);
        Check(sim.ReplayFinished && !sim.ReplayFailed && World(sim).CurrentTick == finalTick &&
            World(sim).ComputeStateHash() == finalHash && JsonSerializer.Serialize(sim.GetMatchResults()) == result,
            "actual replay final tick, hash and statistics equal original");
        Step(sim, 10);
        Check(World(sim).CurrentTick == finalTick && World(sim).ComputeStateHash() == finalHash,
            "finished spectator never advances beyond recorded result");
        Check(save.SequenceEqual(File.ReadAllBytes(Slot)) && settings.SequenceEqual(File.ReadAllBytes(Settings)) &&
            progress.SetEquals(MissionProgress.Load()) && best.SequenceEqual(BestBytes()) && live.ComputeStateHash() == finalHash,
            "playback leaves saved slot, settings, progress and original result untouched");
        await Frames(3);
        if (capture) await Capture("replay-finished", size, mode);
        // In the isolated winning fixture, simulate the local record being
        // removed during replay. Returning must not create a new record,
        // which a tie-only check would otherwise fail to detect.
        bool removedBest = live.Match.WinnerPlayerId == 1 && File.Exists(BestTime);
        if (removedBest)
        {
            File.Delete(BestTime);
            best = [];
        }
        await Click(Button(overlay, "ReplayBack"));
        var returned = await Scene(replay: false, previous: sim);
        Check(returned.IsReturningResult && ReferenceEquals(live, World(returned)) &&
            World(returned).CurrentTick == finalTick && World(returned).ComputeStateHash() == finalHash &&
            JsonSerializer.Serialize(returned.GetMatchResults()) == result,
            "back to results restores exact original session, not replay");
        Step(returned, 10);
        await Frames(3);
        Check(World(returned).CurrentTick == finalTick && World(returned).ComputeStateHash() == finalHash &&
            save.SequenceEqual(File.ReadAllBytes(Slot)) && settings.SequenceEqual(File.ReadAllBytes(Settings)) &&
            progress.SetEquals(MissionProgress.Load()) && best.SequenceEqual(BestBytes()), "returned result remains frozen and files untouched");
        if (removedBest)
            Check(!File.Exists(BestTime), "returned winning result never creates a missing best-time file");
        if (capture)
        {
            await Reveal(Button(returned, "WatchReplay"));
            await Capture("returned", size, mode);
        }
    }

    private async Task RoundTrip(Vector2I size, UiTextSize mode)
    {
        TextSizePreferences.Save(mode);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene(replay: false);
        var local = sim.CurrentSnapshot.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
        sim.SubmitCommand(new MoveUnitsCommand(1, [local.Id], new Int2(15, 18)));
        Step(sim, 180);
        SellOwn(sim);
        for (int i = 0; i < 120 && World(sim).Match.Phase != MatchPhase.Ended; i++) Step(sim, 1);
        await VerifyWatch(sim, size, mode, capture: true, exitEarly: size.X == 1280 && mode == UiTextSize.Normal);
    }

    private async Task MissionWin()
    {
        // Prepare legal recorded orders through the same session used in live
        // play, then win via the actual scene. Mission script orders are generated
        // naturally by the Barracks trigger, not inserted by the harness.
        var live = MatchSaveSession.Create(Data, "switchyard", "easy", 101, "first_shift");
        foreach (var (id, tile) in new[] { ("power_plant", new Int2(2, 5)), ("refinery", new Int2(9, 5)), ("barracks", new Int2(5, 9)) })
        {
            live.Submit(new QueueBuildCommand(1, id));
            bool placed = false;
            for (int i = 0; i < 400; i++)
            {
                live.Step();
                var tab = ProductionQueue.TabForBuilding(live.World.Rules.GetBuilding(id));
                if (live.World.GetPlayer(1).GetQueue(tab).Active is not { IsReady: true }) continue;
                live.Submit(new PlaceBuildingCommand(1, id, tile));
                live.Step();
                placed = true;
                break;
            }
            Check(placed, "real mission construction " + id);
        }
        for (int i = 0; i < 3; i++) live.Submit(new QueueBuildCommand(1, "infantry"));
        SkirmishLaunch.SelectRestored(live);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene(replay: false);
        for (int i = 0; i < 400 && World(sim).Match.Phase != MatchPhase.Ended; i++) Step(sim, 1);
        await Frames(3);
        Check(World(sim).Match.Phase == MatchPhase.Ended && World(sim).Match.WinnerPlayerId == 1 &&
              MissionProgress.IsCompleted("first_shift"), "real mission win recorded progress before watching");
        await VerifyWatch(sim, new Vector2I(1920,1080), UiTextSize.Normal, capture: false, exitEarly: false);
    }

    private async void Run()
    {
        try
        {
            if (System.Environment.GetEnvironmentVariable("BB_D26_ISOLATED_SETTINGS") != "1" || File.Exists(Slot))
                throw new InvalidOperationException("Use a fresh isolated user folder for replay smoke.");
            GetTree().CurrentScene = null;
            ProcessMode = ProcessModeEnum.Always;
            var untouched = MatchSaveSession.Create(Data, "iron_beltway", "normal", 501);
            untouched.Step();
            untouched.Save(Slot);
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
            {
                if (DisplayServer.GetName() == "headless") GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
                else GetWindow().Size = size;
                GetViewport().Disable3D = true;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>()) await RoundTrip(size, mode);
            }
            TextSizePreferences.Save(UiTextSize.Normal);
            await MissionWin();
            GetTree().CurrentScene!.QueueFree();
            await Frames(5);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D26 REPLAY SPECTATOR SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D26 REPLAY SPECTATOR SMOKE FAILED: " + e);
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
