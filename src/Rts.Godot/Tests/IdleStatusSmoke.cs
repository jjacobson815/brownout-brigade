using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>The real sidebar observes real idle miners and independent production queues. Credits are a fixture, not a mocked queue state.</summary>
public partial class IdleStatusSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 3)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task Capture(string tag, Vector2I size)
    {
        string? path = System.Environment.GetEnvironmentVariable("BB_D28_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(path)) return;
        Directory.CreateDirectory(path);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(path, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved: " + tag);
    }
    private async Task Click(Vector2 p)
    {
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames();
    }
    private static void KeyPress(BoxSelector selector, Key key) =>
        selector._UnhandledInput(new InputEventKey { Keycode = key, Pressed = true });

    private async Task RunSize(Vector2I size)
    {
        if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames();
        var world = new SimWorld(sim.Rules, seed: 2026, mapWidth: 64, mapHeight: 64, playerIds: [1, 2]);
        typeof(SimDriver).GetField("_world", Private)!.SetValue(sim, world);
        var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
        world.SpawnBuildingDirect(1, "conyard", new Int2(8,8));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50,50));
        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(5,8));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5,12));
        world.SpawnBuildingDirect(1, "barracks", new Int2(10,13));
        foreach (var t in new[] { new Int2(30,13), new Int2(32,13), new Int2(34,13), new Int2(36,13) })
            world.SpawnBuildingDirect(1, "gun_turret", t);
        world.SpawnBuildingDirect(1, "flak_turret", new Int2(30,16));
        var enemyMiner = world.SpawnUnitDirect(2, "harvester", new Int2(8,15));
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.Size = 24;
        camera.FocusOnWorldPosition(new Vector3(15,0,18), setAsHome: false);
        var selector = sim.GetNode<BoxSelector>("BoxSelector");
        selector.SetProcess(false);
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var idle = (Button)sidebar.FindChild("IdleMiners", true, false)!;
        Check(idle is not null, "actual idle miner button present");
        Button Tab(string name) => sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(b => b.Text.Split('\n')[0] == name);
        Button Card(string name) => sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(b => b.Text.StartsWith(name + "\n$", StringComparison.Ordinal));
        string State(string tab) => Tab(tab).Text.Split('\n')[1].Trim();
        Rect2[] Layout() => new[] { "Buildings", "Defenses", "Infantry", "Vehicles", "Aircraft" }
            .Select(t => Tab(t).GetGlobalRect()).Append(Card("Power Plant").GetGlobalRect()).ToArray();

        async Task Present(bool step = false)
        {
            if (step) world.Step();
            var snap = world.CreateSnapshotForPlayer(1);
            snapshotField.SetValue(sim, snap);
            ulong hash = world.ComputeStateHash();
            sim._Process(0);
            if (snap.Visibility is { } visibility)
                sim.GetNode<FogOverlay>("FogOverlay").Advance(visibility, 1f);
            await Frames();
            Check(hash == world.ComputeStateHash(), "sidebar reads only snapshot, no simulation mutation");
        }
        void IdleCount(int count, string name)
        {
            Check(sim.IdleMinerCount == count && idle!.IsVisibleInTree() == (count > 0), name + " exact count and visibility");
            if (count > 0) Check(idle!.Text == $"Miners\n{count} idle", name + " visible text count");
        }
        async Task ClickIdle(UnitEntity expected, string label)
        {
            int commands = world.CommandQueue.Count;
            Check(GetViewport().GetVisibleRect().Encloses(idle!.GetGlobalRect()) &&
                sidebar.GetGlobalRect().Encloses(idle.GetGlobalRect()), label + " button fits sidebar");
            await Click(idle.GetGlobalRect().GetCenter());
            Check(sim.SelectedUnitIds.SequenceEqual(new[] { expected.Id }) && world.CommandQueue.Count == commands,
                label + " real click selects expected unit without command");
            var focus = (Vector3)typeof(OrthoCamera).GetField("_focusPoint", Private)!.GetValue(camera)!;
            var pos = new Vector3(expected.Pos.X / 1000f, 0, expected.Pos.Y / 1000f);
            Check(focus.DistanceTo(pos) < .01f, label + " centers same miner");
        }

        await Present(step: true);
        Check(sim.CurrentSnapshot.Units.Any(u => u.Id == enemyMiner.Id), "visible enemy miner is not counted");
        IdleCount(0, "zero own idle miners");
        var baseline = Layout();
        Check(new[] { "Buildings", "Defenses", "Infantry", "Vehicles", "Aircraft" }.All(t => State(t) == ""), "all tabs neutral at idle queues");
        await Capture("zero", size);

        var a = world.SpawnUnitDirect(1, "harvester", new Int2(12,17));
        await Present(step: true);
        IdleCount(1, "one own idle miner");
        Check(Layout().SequenceEqual(baseline), "showing idle count does not move tabs or existing card");
        await Capture("one", size);
        var b = world.SpawnUnitDirect(1, "harvester", new Int2(15,20));
        var c = world.SpawnUnitDirect(1, "harvester", new Int2(22,24));
        await Present(step: true);
        IdleCount(3, "three own idle miners");
        Check(Layout().SequenceEqual(baseline), "three idle miners do not change click geometry");
        await ClickIdle(a, "first idle");
        KeyPress(selector, Key.I);
        Check(sim.SelectedUnitIds.SequenceEqual(new[] { b.Id }), "I shares the sidebar cycle and selects second");
        await ClickIdle(c, "third idle");
        KeyPress(selector, Key.I);
        Check(sim.SelectedUnitIds.SequenceEqual(new[] { a.Id }), "I wraps cycle to first");
        await Present();
        await Capture("three", size);

        world.EnqueueCommand(new MoveUnitsCommand(1, [b.Id], new Int2(18,22)));
        await Present(step: true);
        IdleCount(2, "moving miner excluded");
        world.EnqueueCommand(new StopCommand(1, [b.Id]));
        await Present(step: true);
        IdleCount(3, "stopped miner eligible again");
        var attacker = world.SpawnUnitDirect(2, "heavy_tank", new Int2(26,24));
        world.EnqueueCommand(new AttackTargetCommand(2, [attacker.Id], c.Id));
        bool death = false;
        for (int i = 0; i < 1200 && world.GetUnit(c.Id) is not null; i++)
        {
            world.Step();
            death |= world.LastTickDestructions.Any(d => !d.IsBuilding && d.EntityId == c.Id);
        }
        await Present();
        Check(death && world.GetUnit(c.Id) is null && c.Harvester!.State == HarvesterFsmState.Idle, "actual attack destroys idle miner");
        IdleCount(2, "destroyed idle miner removed from count");
        await ClickIdle(b, "cycle skips dead member");
        await Capture("after-death", size);

        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(1, "pillbox"));
        await Present(step: true);
        Check(State("Buildings") == "" && State("Defenses") == "", "in-progress structures not marked ready");
        for (int i = 0; i < 1000 && !(world.GetPlayer(1).BuildingQueue.Active?.IsReady == true &&
            world.GetPlayer(1).DefenseQueue.Active?.IsReady == true); i++) world.Step();
        await Present();
        Check(State("Buildings") == "READY" && State("Defenses") == "READY", "actual independent completed structure queues marked in their tabs");
        Check(State("Infantry") == "" && State("Vehicles") == "" && State("Aircraft") == "", "other production categories remain neutral");
        Check(Layout().SequenceEqual(baseline), "ready tab marks do not move tabs or card");
        // Seed insufficient credits in the fixture, then let the real simulation queue step establish paused status.
        typeof(PlayerState).GetProperty(nameof(PlayerState.Credits))!.SetValue(world.GetPlayer(1), 0);
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        await Present(step: true);
        Check(world.GetPlayer(1).InfantryQueue.Active?.IsPausedNoCredits == true && State("Infantry") == "NO $", "actual no-credit queue step marks correct tab");
        Check(State("Buildings") == "READY" && State("Defenses") == "READY", "credits stall leaves existing ready tabs indicated");
        Check(Layout().SequenceEqual(baseline), "credit status does not move tabs or card");
        await Capture("production-state", size);

        // The remaining plant keeps prerequisites unchanged; actual power changes must not move any tab or the same card.
        var warning = (Label)sidebar.FindChild("PowerWarning", true, false)!;
        Check(!warning.Visible, "two plants meet fixture power demand");
        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        await Present(step: true);
        Check(world.GetPlayer(1).IsLowPower && warning.Visible, "real sale triggers low power with second plant still owned");
        Check(Layout().SequenceEqual(baseline), "power shortfall leaves actual tab and same card hitboxes unchanged");
        await Capture("low-power-stable", size);
        // Cancel completed/paused work to prove tab state clears without moving controls.
        world.EnqueueCommand(new CancelBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new CancelBuildCommand(1, "pillbox"));
        world.EnqueueCommand(new CancelBuildCommand(1, "infantry"));
        await Present(step: true);
        Check(State("Buildings") == "" && State("Defenses") == "" && State("Infantry") == "", "canceled queues clear their tab marks");
        Check(Layout().SequenceEqual(baseline), "clearing marks preserves stable geometry");
        sim.QueueFree();
        await Frames(4);
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) }) await RunSize(size);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D28 IDLE STATUS SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D28 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
