using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Exercise the real click adapter and persistent selected-unit queue marks, without a substitute world model.</summary>
public partial class QueuedOrderSmoke : Node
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
        string? path = System.Environment.GetEnvironmentVariable("BB_D19_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(path)) return;
        Directory.CreateDirectory(path);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {tag} {size}");
        Check(image.SavePng(Path.Combine(path, $"{tag}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved: " + tag);
    }

    private static void Click(BoxSelector selector, Vector2 p, bool queue = false, MouseButton button = MouseButton.Left)
    {
        selector._UnhandledInput(new InputEventMouseButton { Position = p, ButtonIndex = button, Pressed = true, ShiftPressed = queue });
        selector._UnhandledInput(new InputEventMouseButton { Position = p, ButtonIndex = button, Pressed = false, ShiftPressed = queue });
    }
    private static void KeyPress(BoxSelector selector, Key key, bool shift = false) =>
        selector._UnhandledInput(new InputEventKey { Keycode = key, Pressed = true, ShiftPressed = shift });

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
        world.SpawnBuildingDirect(1, "conyard", new Int2(3,3));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50,50));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(10,14));
        var other = world.SpawnUnitDirect(1, "light_tank", new Int2(10,18));
        world.SpawnUnitDirect(1, "infantry", new Int2(22,9)); // observes target without helping select it
        var enemy = world.SpawnUnitDirect(2, "harvester", new Int2(22,14));
        var jet = world.SpawnUnitDirect(1, "bomber", new Int2(6,9));
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        camera.FocusOnWorldPosition(new Vector3(15, 0, 16), setAsHome: false);
        camera.Size = 36;
        var selector = sim.GetNode<BoxSelector>("BoxSelector");
        selector.SetProcess(false);
        var visuals = sim.GetNode<OrderVisuals>("OrderVisuals");
        var line = visuals.GetNode<MeshInstance3D>("QueuedOrderLine");

        UnitSnapshot Own(UnitEntity u) => sim.CurrentSnapshot.Units.Single(x => x.Id == u.Id);
        IReadOnlyList<QueuedGroundOrderSnapshot> Pending(UnitEntity u) => Own(u).QueuedOrders ?? [];
        Node3D[] Marks() => visuals.GetChildren().OfType<Node3D>()
            .Where(n => n.Name.ToString().StartsWith("QueuedOrder") && n is not MeshInstance3D && n.Visible).ToArray();
        string[] Labels() => Marks().Select(n => n.GetNode<Label3D>("Number").Text).ToArray();
        Vector2 P(Int2 t)
        {
            Vector2 p = camera.UnprojectPosition(new Vector3(t.X + .5f, 0, t.Y + .5f));
            Check(p.X >= 0 && p.X < GetViewport().GetVisibleRect().Size.X - 240 && p.Y >= 0 &&
                p.Y < GetViewport().GetVisibleRect().Size.Y, $"input tile {t} in playfield");
            return p;
        }
        async Task Present(bool step = false)
        {
            if (step) world.Step();
            snapshotField.SetValue(sim, world.CreateSnapshotForPlayer(1));
            ulong hash = world.ComputeStateHash();
            sim._Process(0);
            if (sim.CurrentSnapshot.Visibility is { } visibility)
                sim.GetNode<FogOverlay>("FogOverlay").Advance(visibility, 1f);
            await Frames();
            Check(world.ComputeStateHash() == hash, "presentation and selected marks leave Core hash unchanged");
        }

        await Present();
        Vector2 a = P(tank.Pos.ToTile(1000));
        Click(selector, a);
        Check(sim.SelectedUnitIds.SequenceEqual(new[] { tank.Id }), "actual plain click selects tank");
        var first = new Int2(7,25);
        var second = new Int2(19,25);
        var third = new Int2(22,14);
        var fourth = new Int2(15,20);
        Click(selector, P(first));
        await Present(step: true);
        Check(tank.PathGoalTile == first && Pending(tank).Count == 0, "ordinary click issues actual move");
        Click(selector, P(second), true);
        await Present(step: true);
        Check(Pending(tank).Count == 1 && Pending(tank)[0].Kind == GroundOrderKind.Move &&
            Pending(tank)[0].TargetTile == second && tank.PathGoalTile == first, "Shift-click queues move without replacing current march");
        KeyPress(selector, Key.A, shift: true);
        Click(selector, P(third), true);
        await Present(step: true);
        Check(Pending(tank).Count == 2 && Pending(tank)[1].Kind == GroundOrderKind.Attack &&
            Pending(tank)[1].TargetEntityId == enemy.Id && sim.CursorMode == CursorMode.Select, "A + Shift-click visible enemy queues actual attack");
        KeyPress(selector, Key.A);
        Click(selector, P(fourth), true);
        await Present(step: true);
        Check(Pending(tank).Count == 3 && Pending(tank)[2].Kind == GroundOrderKind.AttackMove &&
            Pending(tank)[2].TargetTile == fourth && sim.CursorMode == CursorMode.Select, "A then Shift-click ground queues actual attack-move");
        Check(tank.Pos != MilliPos.FromTileCenter(new Int2(10,14),1000), "actual march has progressed");
        Check(line.Visible && Marks().Length == 4 && Labels().SequenceEqual(new[] { "NOW", "1", "2", "3" }), "selected ground line shows active goal and all three numbered orders");
        await Capture("selected-line", size);

        // Add/remove an own unit with Shift is still selection, never an order.
        Click(selector, P(other.Pos.ToTile(1000)), true);
        Check(sim.SelectedUnitIds.Contains(other.Id) && sim.SelectedUnitIds.Contains(tank.Id) && world.CommandQueue.Count == 0, "Shift-click own unit still adds selection");
        Click(selector, P(other.Pos.ToTile(1000)), true);
        Check(sim.SelectedUnitIds.SequenceEqual(new[] { tank.Id }) && world.CommandQueue.Count == 0, "Shift-click own unit still toggles off");
        Click(selector, P(first), button: MouseButton.Right);
        await Present();
        Check(sim.SelectedUnitIds.Count == 0 && Marks().Length == 0 && !line.Visible && Pending(tank).Count == 3, "deselect hides whole line without modifying orders");
        Check(!visuals.GetNode<MeshInstance3D>("AttackMoveOrder").Visible, "queued click preview also hides on deselection");
        await Capture("deselected", size);
        Click(selector, P(other.Pos.ToTile(1000)));
        await Present();
        Check(sim.SelectedUnitIds.SequenceEqual(new[] { other.Id }) && Marks().Length == 0 && !line.Visible, "another selected unit cannot expose unselected queue");
        Click(selector, P(tank.Pos.ToTile(1000)));
        await Present();
        Check(Marks().Length == 4 && line.Visible, "reselect restores actual pending line");

        // Enemy walks away in the real simulation; locally hidden target marker disappears, the pending order remains.
        world.EnqueueCommand(new MoveUnitsCommand(2, [enemy.Id], new Int2(40,14)));
        for (int i = 0; i < 180 && world.CreateSnapshotForPlayer(1).Units.Any(u => u.Id == enemy.Id); i++) world.Step();
        await Present();
        Check(sim.CurrentSnapshot.Units.All(u => u.Id != enemy.Id), "enemy moved out of local vision");
        Check(Pending(tank).Any(o => o.Kind == GroundOrderKind.Attack && o.TargetEntityId == enemy.Id) &&
            !Labels().Any(n => n == "2") && Marks().Length <= 3, "hidden enemy retains queued intent but has no position marker");
        await Capture("hidden-target", size);

        // Ordinary move replaces, and stop clears any other queue.
        Click(selector, P(new Int2(12,24)));
        await Present(step: true);
        Check(Pending(tank).Count == 0 && Marks().Length == 0 && !line.Visible &&
            tank.PathGoalTile == new Int2(12,24), "ordinary move clears entire line and uses new goal");
        await Capture("replaced", size);
        Click(selector, P(second), true);
        await Present(step: true);
        Check(Pending(tank).Count == 1 && Marks().Length >= 1, "queue can be reused after replacement");
        KeyPress(selector, Key.S);
        await Present(step: true);
        Check(Pending(tank).Count == 0 && !tank.HasPath && Marks().Length == 0 && !line.Visible, "S stops and clears queued marks");

        // Mixed selection: shift attack-move affects ground, not aircraft. Aircraft-only shifted click does not launch.
        sim.SetSelectedUnits([tank.Id, jet.Id]);
        KeyPress(selector, Key.A);
        Click(selector, P(second), true);
        Check(world.CommandQueue.Count == 1, "mixed Shift attack-move sends one ground-only command");
        await Present(step: true);
        Check(tank.Combat!.AttackMoveGoal == second && jet.Aircraft!.Strike is null, "ground attack-moves, jet did not launch");
        sim.SetSelectedUnits([jet.Id]);
        KeyPress(selector, Key.A);
        Click(selector, P(fourth), true);
        Check(world.CommandQueue.Count == 0 && jet.Aircraft!.Strike is null, "aircraft-only Shift order does not strike");
        KeyPress(selector, Key.A);
        Click(selector, P(fourth));
        Check(world.CommandQueue.Count == 2, "ordinary A click preserves original move plus aircraft strike adapter");
        await Present(step: true);
        Check(jet.Aircraft!.Strike is not null, "ordinary aircraft strike still assigned");

        // Many repeated destinations share one numbered marker; never show a 33rd pending order.
        sim.SetSelectedUnits([tank.Id]);
        KeyPress(selector, Key.S);
        await Present(step: true);
        Click(selector, P(first));
        await Present(step: true);
        for (int i = 0; i < 33; i++) Click(selector, P(second), true);
        await Present(step: true);
        Check(Pending(tank).Count == UnitEntity.MaxPendingGroundOrders && Labels().Contains("1–32") &&
            Marks().Length == 2, "32 accepted repeated destinations coalesce to legible numbered line, 33rd ignored");
        await Capture("full-line", size);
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
            GD.Print("BB-D19 QUEUED ORDERS SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D19 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
