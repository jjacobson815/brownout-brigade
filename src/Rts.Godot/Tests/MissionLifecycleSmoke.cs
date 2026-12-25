using Godot;
using System.Reflection;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Repeated genuine menu/match transitions and the loss-test fixture lifecycle.</summary>
public partial class MissionLifecycleSmoke : Node
{
    private const int CycleCount = 20;

    public override void _Ready() => CallDeferred(nameof(Run));

    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private readonly record struct Counts(long Objects, long Resources, long Nodes, long Orphans);
    private static Counts Measure() => new(
        (long)Performance.GetMonitor(Performance.Monitor.ObjectCount),
        (long)Performance.GetMonitor(Performance.Monitor.ObjectResourceCount),
        (long)Performance.GetMonitor(Performance.Monitor.ObjectNodeCount),
        (long)Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount));

    private async Task<Counts> Settle()
    {
        // Diagnostic only: distinguish retained native objects from managed wrappers
        // waiting for collection. No forced GC in the actual game.
        await Frames(3);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Frames(4);
        return Measure();
    }

    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 120; i++)
        {
            if (GetTree().CurrentScene is T scene)
            {
                await Frames(3);
                return scene;
            }
            await Frames(1);
        }
        throw new InvalidOperationException($"Scene {typeof(T).Name} did not open.");
    }

    private static void Lose(SimDriver sim)
    {
        var world = (SimWorld)typeof(SimDriver).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sim)!;
        int target = world.ActiveMission!.GetTaggedBuildingId("player_hq")!.Value;
        var hq = world.GetBuilding(target)!;
        hq.GetType().GetProperty("Hp")!.SetValue(hq, 0);
        for (int i = 0; i < 300 && sim.CurrentSnapshot.Match.Phase != MatchPhase.Ended; i++)
            sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        Check(sim.CurrentSnapshot.Match.Phase == MatchPhase.Ended && sim.CurrentSnapshot.Match.WinnerPlayerId == 2,
            "real mission loss");
    }

    private async Task GameCycle(SkirmishChoice choice)
    {
        SkirmishLaunch.Select(choice);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
        var sim = await Scene<SimDriver>();
        sim.SetProcess(false);
        Lose(sim);
        var overlay = sim.GetNode<MatchOverlay>("MatchOverlay");
        overlay._Process(0);
        await Frames(3);
        Check(overlay.Visible, "actual loss overlay");
        ((Button)overlay.FindChild("ChangeMap", true, false)!).EmitSignal(Button.SignalName.Pressed);
        await Scene<StartScreen>();
    }

    private async Task FixtureCycle(PackedScene main, SkirmishChoice choice, bool capture)
    {
        SkirmishLaunch.Select(choice);
        var sim = main.Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        Lose(sim);
        var overlay = sim.GetNode<MatchOverlay>("MatchOverlay");
        overlay._Process(0);
        await Frames(3);
        Check(overlay.Visible, "actual fixture loss overlay");
        if (capture && DisplayServer.GetName() != "headless")
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() > 0, "rendered screenshot");
        }
        GetTree().Root.RemoveChild(sim);
        sim.QueueFree();
        await Frames(2);
        await MissionLossSmoke.DrainStoppedAudio(this);
    }

    private async void Run()
    {
        try
        {
            GetTree().CurrentScene = null;
            ProcessMode = ProcessModeEnum.Always;
            string data = SkirmishLaunch.DataDirectory();
            var rules = RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
            var maps = SkirmishLaunch.LoadMaps(data, rules);
            var mission = SkirmishLaunch.ResolveMission(SkirmishLaunch.LoadMissions(data, rules, maps), "first_shift");
            var choice = new SkirmishChoice(mission.MapId, mission.Difficulty, 101001, mission.Id);
            bool fixture = OS.GetCmdlineUserArgs().Contains("--fixture");
            bool capture = OS.GetCmdlineUserArgs().Contains("--capture");
            PackedScene? main = fixture ? GD.Load<PackedScene>(SkirmishLaunch.MatchScene) : null;
            if (!fixture)
            {
                SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
                await Scene<StartScreen>();
            }
            Counts initial = Measure();
            GD.Print($"D101 initial {initial}");
            for (int i = 1; i <= CycleCount; i++)
            {
                if (fixture) await FixtureCycle(main!, choice, capture);
                else await GameCycle(choice);
                Counts raw = Measure();
                Counts settled = await Settle();
                GD.Print($"D101 {(fixture ? "fixture" : "game")} cycle={i} raw={raw} settled={settled}");
                Check(settled.Nodes == initial.Nodes, "scene nodes returned to the starting count");
                Check(settled.Orphans == initial.Orphans, "no orphan node after closing mission");
            }
            GD.Print($"D101 20 cycles complete mode={(fixture ? "fixture" : "game")} capture={capture}");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"D101 {e}");
            GetTree().Quit(1);
        }
    }
}
