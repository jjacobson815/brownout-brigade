using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Diagnostics;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Actual fixed-tick adapter at all speeds, real controls, separate real/simulation clocks, and busy-battle profile.</summary>
public partial class MatchSpeedSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print($"PASS {label}");
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static SimWorld World(SimDriver sim) => (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
    private async Task<SimDriver> CreateFixture(string map = "switchyard")
    {
        SkirmishLaunch.Select(new SkirmishChoice(map, "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames(2);
        return sim;
    }
    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 180; i++)
        {
            if (GetTree().CurrentScene is T scene) { await Frames(2); return scene; }
            await Frames(1);
        }
        throw new InvalidOperationException($"Missing scene {typeof(T).Name}");
    }
    private async Task KeyPress(Key key)
    {
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = true }, true);
        await Frames();
        GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = false }, true);
        await Frames();
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D23_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        // Keep real 3D for screenshots; the intervening input/layout checks only need UI.
        bool disabled = GetViewport().Disable3D;
        try
        {
            if (disabled)
            {
                GetViewport().Disable3D = false;
                await Frames(3);
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
            Check(image.SavePng(Path.Combine(folder, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, $"saved {tag}");
        }
        finally { GetViewport().Disable3D = disabled; }
    }
    private async Task<ulong> CheckSpeed(MatchSpeed speed)
    {
        var sim = await CreateFixture();
        GetViewport().Disable3D = true;
        sim.SetMatchSpeed(speed, remember: false);
        var panel = sim.GetNode<PanelContainer>("MatchSpeedOverlay/MatchSpeedPanel");
        Check(panel.Visible == (speed != MatchSpeed.Normal), $"{speed} badge state correct");
        var world = World(sim);
        int frames = 0;
        while (world.CurrentTick < 1000 && frames < 7000)
        {
            sim._Process(1.0 / 60);
            frames++;
        }
        Check(world.CurrentTick == 1000, $"{speed} exactly 1000 simulation ticks");
        double ideal = 3000 / MatchSpeedPreferences.Multiplier(speed);
        Check(System.Math.Abs(frames - ideal) <= 1, $"{speed} correct real-frame pacing ({frames} frames for 1000 ticks)");
        ulong hash = world.ComputeStateHash();
        GD.Print($"BB-D23 SPEED {speed} tick=1000 hash={hash:X16} frames={frames}");
        sim.QueueFree();
        await Frames(3);
        GetViewport().Disable3D = false;
        return hash;
    }
    private static void AlertClock(SimDriver sim)
    {
        var view = sim.CurrentSnapshot;
        var own = view.Buildings.First(b => b.OwnerId == 1);
        var first = view with { CurrentTick = view.CurrentTick + 1,
            Buildings = view.Buildings.Select(b => b.Id == own.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
        var tracker = new AttackAlertTracker(sim.Rules, 1);
        tracker.Observe(view, first, 100);
        tracker.UpdatePresentationTick(179);
        Check(tracker.CurrentText(900) is not null && tracker.Active(900).Count() == 1, "alert survives almost four real seconds even at high sim tick");
        tracker.UpdatePresentationTick(180);
        Check(tracker.CurrentText(900) is null && !tracker.Active(900).Any(), "alert expires at four real seconds");
        var next = first with { CurrentTick = 1000,
            Buildings = first.Buildings.Select(b => b.Id == own.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
        tracker.Observe(first, next, 299);
        Check(tracker.Last?.Tick == 100, "alert area coalesces nearly ten real seconds");
        var after = next with { CurrentTick = 1001,
            Buildings = next.Buildings.Select(b => b.Id == own.Id ? b with { Hp = b.Hp - 1 } : b).ToArray() };
        tracker.Observe(next, after, 300);
        Check(tracker.Last?.Tick == 300, "alert area can repeat after ten real seconds");
    }
    private async Task CheckClocks()
    {
        var sim = await CreateFixture("proving_ground");
        GetViewport().Disable3D = true;
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        AlertClock(sim);
        var view = sim.CurrentSnapshot;
        var own = view.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
        var tile = own.Pos.ToTile(view.MilliPerTile);
        var visuals = sim.GetNode<OrderVisuals>("OrderVisuals");
        var move = visuals.GetNode<MeshInstance3D>("MoveOrder");
        visuals.ObserveSubmission(new MoveUnitsCommand(1, [own.Id], tile), view);
        Check(move.Visible, "real move marker set");
        var effects = sim.GetNode<BattleEffects>("BattleEffects");
        var field = typeof(BattleEffects).GetField("_time", Private)!;
        float before = (float)field.GetValue(effects)!;
        sim._Process(.025);
        Check(Mathf.IsEqualApprox((float)field.GetValue(effects)! - before, .05f), "battle effects follow double match time");
        for (int i = 0; i < 45; i++) sim._Process(1.0 / 60);
        Check(move.Visible, "order mark remains visible after .775 real seconds at double");
        for (int i = 0; i < 12; i++) sim._Process(1.0 / 60);
        Check(!move.Visible, "order mark expires by one real second");
        Check(Engine.TimeScale == 1.0, "global engine time scale unchanged (camera/audio remain real time)");
        sim.QueueFree();
        await Frames(3);
        GetViewport().Disable3D = false;
    }

    private async Task CheckControls(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene<SimDriver>();
        GetViewport().Disable3D = true;
        sim.SetProcess(false);
        sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
        await KeyPress(Key.Bracketleft);
        Check(sim.Speed == MatchSpeed.Half, "left bracket selects slower speed");
        await KeyPress(Key.Bracketright);
        await KeyPress(Key.Bracketright);
        Check(sim.Speed == MatchSpeed.OneAndHalf, "right bracket increases speed");
        await Capture("speed-badge", size);
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        pause.Open();
        ((Button)pause.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Frames();
        var speed = (OptionButton)pause.FindChild("MatchSpeed", true, false)!;
        Check(speed.Selected == (int)MatchSpeed.OneAndHalf && speed.ItemCount == 4, "pause selector shows active speed and exactly four choices");
        speed.Select((int)MatchSpeed.Double);
        speed.EmitSignal(OptionButton.SignalName.ItemSelected, (long)MatchSpeed.Double);
        Check(sim.Speed == MatchSpeed.Double && MatchSpeedPreferences.Load() == MatchSpeed.Double, "pause speed change remembered");
        sim.SetProcess(true);
        int pausedTick = sim.CurrentSnapshot.CurrentTick;
        int pausedPresentation = sim.PresentationTick;
        await Frames(12);
        Check(sim.CurrentSnapshot.CurrentTick == pausedTick && sim.PresentationTick == pausedPresentation, "real pause freezes both clocks even at double speed");
        if (DisplayServer.GetName() != "headless")
        {
            Check(GetViewport().GetVisibleRect().Encloses(speed.GetGlobalRect()), "pause speed selector fits actual screen");
            Check(GetViewport().GetVisibleRect().Encloses(((Control)pause.FindChild("SettingsPanel", true, false)!).GetGlobalRect()), "Settings panel fits actual screen");
        }
        await Capture("pause-speed", size);
        ((SettingsPage)pause.FindChild("SettingsPage", true, false)!).Close();
        Check(GetTree().Paused && ((Button)pause.FindChild("Settings", true, false)!).HasFocus(), "closing Settings returns focus without resuming");
        ((Button)pause.FindChild("Resume", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Frames(12);
        Check(!GetTree().Paused && sim.CurrentSnapshot.CurrentTick > pausedTick, "resume advances simulation");
        sim.OpenPauseMenu();
        ((Button)pause.FindChild("Restart", true, false)!).EmitSignal(Button.SignalName.Pressed);
        for (int i = 0; i < 180 && ReferenceEquals(GetTree().CurrentScene, sim); i++) await Frames(1);
        var fresh = await Scene<SimDriver>();
        Check(!ReferenceEquals(sim, fresh) && !GetTree().Paused && fresh.Speed == MatchSpeed.Double,
              "actual restart keeps last chosen speed");
        fresh.SetMatchSpeed(MatchSpeed.Normal, remember: true);
        fresh.OpenPauseMenu();
        ((Button)fresh.GetNode<PauseOverlay>("PauseOverlay").FindChild("ChangeMap", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Scene<StartScreen>();
        Check(!GetTree().Paused && !IsInstanceValid(fresh), "change map frees match");
        GetViewport().Disable3D = false;
    }

    private async Task Profile(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        // This is a real renderer performance measurement, not a UI-only test.
        GetViewport().Disable3D = false;
        var sim = await CreateFixture("proving_ground");
        sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
        var world = World(sim);
        for (int side = 1; side <= 2; side++)
        {
            for (int i = 0; i < 36; i++)
            {
                var tile = new Int2((side == 1 ? 20 : 28) + i % 6, 19 + i / 6);
                if (world.Map.IsTerrainBlocked(tile)) continue;
                world.SpawnUnitDirect(side, "light_tank", tile);
            }
        }
        typeof(SimDriver).GetField("_snapshot", Private)!.SetValue(sim, world.CreateSnapshotForPlayer(1));
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.FocusOnWorldPosition(new Vector3(26, 0, 22), setAsHome:false);
        var own = world.Units.Where(u => u.OwnerId == 1 && u.Aircraft is null).Select(u => u.Id).ToArray();
        var enemy = world.Units.Where(u => u.OwnerId == 2 && u.Aircraft is null).Select(u => u.Id).ToArray();
        sim.SubmitCommand(new AttackMoveCommand(1, own, new Int2(30, 22)));
        world.EnqueueCommand(new AttackMoveCommand(2, enemy, new Int2(22, 22)));
        Check(own.Length + enemy.Length >= 50, "busy profile uses at least 50 real units");
        sim.SetProcess(true);
        // Software rendering is much slower than a player's GPU. Bound the actual
        // wall-clock sample while retaining the same busy battle and both resolutions.
        const int samples = 24;
        await Frames(6);
        GD.Print($"BB-D23 PROFILE warmup complete size={size.X}x{size.Y}");
        var times = new List<double>(samples);
        int start = world.CurrentTick; int observedAttacks = 0;
        for(int i=0;i<samples;i++)
        {
            long t = Stopwatch.GetTimestamp();
            await Frames(1);
            times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            observedAttacks += sim.CurrentSnapshot.RecentAttacks.Count;
            if ((i + 1) % 6 == 0)
                GD.Print($"BB-D23 PROFILE progress size={size.X}x{size.Y} frames={i+1}/{samples} ticks={world.CurrentTick-start}");
        }
        times.Sort();
        double median = (times[samples / 2 - 1] + times[samples / 2]) / 2;
        double p95 = times[(int)System.Math.Ceiling(.95 * samples) - 1];
        GD.Print($"BB-D23 PROFILE renderer={DisplayServer.GetName()} size={size.X}x{size.Y} speed=2x unitsStart={own.Length+enemy.Length} unitsEnd={world.Units.Count} ticks={world.CurrentTick-start} sampledAttackEvents={observedAttacks} frames={times.Count} medianMs={median:F2} p95Ms={p95:F2} maxMs={times[^1]:F2}");
        Check(world.CurrentTick > start && observedAttacks > 0, "busy profile actually advances combat");
        await Capture("busy-double", size);
        sim.SetProcess(false);
        sim.QueueFree();
        await Frames(3);
    }

    private async void Run()
    {
        string settings = ProjectSettings.GlobalizePath("user://settings.cfg");
        byte[]? original = File.Exists(settings) ? File.ReadAllBytes(settings) : null;
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            var tree = GetTree();
            tree.CurrentScene = null; // survive genuine restart and change-map.
            ulong? hash = null;
            foreach (var speed in Enum.GetValues<MatchSpeed>())
            {
                ulong result = await CheckSpeed(speed);
                hash ??= result;
                Check(hash == result, $"{speed} exact same hash at tick1000");
            }
            await CheckClocks();
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
                await CheckControls(size);
            var menu = tree.CurrentScene ?? throw new InvalidOperationException("Final menu missing");
            tree.CurrentScene = null;
            menu.QueueFree();
            await Frames();
            await Profile(new Vector2I(1280,720));
            await Profile(new Vector2I(1920,1080));
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D23 MATCH SPEED SMOKE OK");
            tree.Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D23 SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
        finally
        {
            if (original is null) { if (File.Exists(settings)) File.Delete(settings); }
            else File.WriteAllBytes(settings, original);
        }
    }
}
