using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Exercise the actual selection input adapter, against a disposable local-view world.</summary>
public partial class UnitSelectionSmoke : Node
{
    private int _failures;
    private bool _baseline;
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private void Check(bool condition, string label)
    {
        if (condition) GD.Print($"PASS {label}");
        else { _failures++; GD.Print($"FAIL {label}"); }
    }

    public override void _Ready() => CallDeferred(nameof(Run));

    private static void Click(BoxSelector selector, Vector2 point, bool shift = false, bool twice = false)
    {
        selector._UnhandledInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
            Pressed = true, ShiftPressed = shift, DoubleClick = twice });
        selector._UnhandledInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left,
            Pressed = false, ShiftPressed = shift });
    }

    private static void KeyPress(BoxSelector selector, Key key, bool ctrl = false, bool shift = false) =>
        selector._UnhandledInput(new InputEventKey { Keycode = key, Pressed = true, CtrlPressed = ctrl, ShiftPressed = shift });

    private static void Drag(BoxSelector selector, Vector2 from, Vector2 to, bool shift)
    {
        selector._UnhandledInput(new InputEventMouseButton { Position = from, ButtonIndex = MouseButton.Left,
            Pressed = true, ShiftPressed = shift });
        selector._UnhandledInput(new InputEventMouseButton { Position = to, ButtonIndex = MouseButton.Left,
            Pressed = false, ShiftPressed = shift });
    }

    private static Vector3 Position(UnitSnapshot unit, int milli) => new(unit.Pos.X / (float)milli, 0, unit.Pos.Y / (float)milli);
    private static bool Selected(SimDriver sim, params int[] expected) =>
        sim.SelectedUnitIds.Order().SequenceEqual(expected.Order());

    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Capture(SimDriver sim, string label, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D13_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(folder) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(folder);
        sim._Process(0);
        await Frames();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"{label} actual render {size}");
        Check(image.SavePng(Path.Combine(folder, $"{(_baseline ? "before" : "after")}-{label}-{size.X}x{size.Y}.png")) == Error.Ok,
            $"{label} screenshot saved");
    }

    private async void Run()
    {
        try
        {
            _baseline = OS.GetCmdlineUserArgs().Contains("--bb-d13-baseline");
            SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
            var sim = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
            GetTree().Root.AddChild(sim);
            sim.SetProcess(false);
            var camera = sim.GetNode<OrthoCamera>("Camera3D");
            camera.SetProcess(false);
            var selector = sim.GetNode<BoxSelector>("BoxSelector");
            selector.SetProcess(false);
            var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
            var snapshotField = typeof(SimDriver).GetField("_snapshot", Private)!;
            var far = world.SpawnUnitDirect(1, "light_tank", new Int2(40, 8));
            var miner1 = world.SpawnUnitDirect(1, "harvester", new Int2(11, 19));
            var miner2 = world.SpawnUnitDirect(1, "harvester", new Int2(13, 21));
            var busy = world.SpawnUnitDirect(1, "harvester", new Int2(17, 21));
            var moving = world.SpawnUnitDirect(1, "harvester", new Int2(20, 21));
            var enemy = world.SpawnUnitDirect(2, "light_tank", new Int2(56, 56));
            // The real snapshot filters the distant enemy. A synthetic read-only record gives the third miner
            // a moving state, without modifying simulation or production data.
            var view = world.CreateSnapshotForPlayer(1);
            view = view with { Units = view.Units.Select(u => u.Id == busy.Id
                ? u with { HarvesterState = HarvesterFsmState.MovingToOre } : u.Id == moving.Id
                ? u with { PrevPos = new MilliPos(u.Pos.X - 10, u.Pos.Y) } : u).ToArray() };
            snapshotField.SetValue(sim, view);
            var light = view.Units.Where(u => u.OwnerId == 1 && u.DefId == "light_tank" && u.Id != far.Id).OrderBy(u => u.Id).ToArray();
            var heavy = view.Units.Single(u => u.OwnerId == 1 && u.DefId == "heavy_tank");
            var fighters = view.Units.Where(u => u.OwnerId == 1 && u.HarvesterState is null).Select(u => u.Id).Order().ToArray();
            Check(light.Length == 2 && view.Units.All(u => u.Id != enemy.Id), "two same-type units and distant enemy absent from local snapshot");
            int tick = world.CurrentTick;
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                camera.FocusOnWorldPosition(new Vector3(14.5f, 0, 15.5f), setAsHome: false);
                await Frames();
                Vector2 P(UnitSnapshot u) => camera.UnprojectPosition(Position(u, view.MilliPerTile) + new Vector3(0, .3f, 0));
                Vector2 a = P(light[0]), b = P(light[1]), h = P(heavy);
                Check(a.X >= 0 && a.X < GetViewport().GetVisibleRect().Size.X - 240 && a.Y >= 0 &&
                    a.Y < GetViewport().GetVisibleRect().Size.Y, "first tank is actually in playfield");
                sim.SetSelectedUnits([]);
                Click(selector, a);
                Check(Selected(sim, light[0].Id), "plain click still selects one");
                Click(selector, a, twice: true);
                Check(_baseline ? Selected(sim, light[0].Id) : Selected(sim, light[0].Id, light[1].Id),
                    "double click selects same-type on-screen tanks, excludes distant tank");
                await Capture(sim, "double-click", size);

                sim.SetSelectedUnits([light[0].Id]);
                Click(selector, h, shift: true);
                Check(_baseline ? Selected(sim, heavy.Id) : Selected(sim, light[0].Id, heavy.Id), "shift click adds to mixed selection");
                await Capture(sim, "shift-click", size);
                if (!_baseline)
                {
                    Click(selector, h, shift: true);
                    Check(Selected(sim, light[0].Id), "shift click removes already selected unit");
                }
                sim.SetSelectedUnits([light[0].Id]);
                // Press/release around a different tank, keeping the first outside the box.
                Drag(selector, b - new Vector2(13, 13), b + new Vector2(13, 13), shift: true);
                Check(_baseline ? Selected(sim, light[1].Id) : Selected(sim, light[0].Id, light[1].Id), "shift drag adds only box members");
                await Capture(sim, "shift-drag", size);
                if (!_baseline)
                {
                    Drag(selector, b - new Vector2(13, 13), b + new Vector2(13, 13), shift: true);
                    Check(Selected(sim, light[0].Id, light[1].Id), "shift drag union never toggles members");
                    KeyPress(selector, Key.Key1, ctrl: true);
                    sim.SetSelectedUnits([heavy.Id]);
                    KeyPress(selector, Key.Key1);
                    Check(Selected(sim, light[0].Id, light[1].Id), "mixed gestures retain normal control group save/recall");
                }

                sim.SetSelectedUnits([miner1.Id]);
                KeyPress(selector, Key.F);
                Check(_baseline ? Selected(sim, miner1.Id) : Selected(sim, fighters), "F selects every living fighting unit and excludes miners");
                await Capture(sim, "fighters", size);

                sim.SetSelectedUnits([]);
                KeyPress(selector, Key.I);
                Check(_baseline ? Selected(sim) : Selected(sim, miner1.Id), "I selects and centers first idle ore miner");
                await Capture(sim, "idle-miner", size);
                if (!_baseline)
                {
                    var firstCamera = camera.GlobalPosition;
                    KeyPress(selector, Key.I);
                    Check(Selected(sim, miner2.Id) && firstCamera.DistanceTo(camera.GlobalPosition) > 0.1f,
                        "I cycles to second idle miner and moves the camera");
                    KeyPress(selector, Key.I);
                    Check(Selected(sim, miner1.Id), "idle miner cycling wraps and skips busy or moving miners");
                    // Finish at second so next resolution starts from first.
                    KeyPress(selector, Key.I);
                    KeyPress(selector, Key.F, shift: true);
                    Check(Selected(sim, miner2.Id), "modified F does not take over another gesture");
                    var dead = light[1] with { Hp = 0 };
                    snapshotField.SetValue(sim, view with { Units = view.Units.Select(u => u.Id == dead.Id ? dead : u).ToArray() });
                    sim.SetSelectedUnits([light[0].Id, dead.Id, enemy.Id, -1]);
                    Check(Selected(sim, light[0].Id), "dead, hidden enemy and nonexistent IDs rejected by selection");
                    KeyPress(selector, Key.Key1);
                    Check(Selected(sim, light[0].Id), "dead group member pruned on recall");
                    snapshotField.SetValue(sim, view with { Units = view.Units.Select(u => u.HarvesterState is not null
                        ? u with { HarvesterState = HarvesterFsmState.Harvesting } : u).ToArray() });
                    sim.SetSelectedUnits([heavy.Id]);
                    KeyPress(selector, Key.I);
                    Check(Selected(sim, heavy.Id), "no idle miner leaves current selection unchanged");
                    snapshotField.SetValue(sim, view);
                }
            }
            Check(world.CurrentTick == tick, "selection gestures did not advance simulation");
            sim.QueueFree();
            await Frames();
            await SmokeSceneCleanup.Finish(this);
            if (_failures != 0) throw new InvalidOperationException($"{_failures} selection checks failed");
            GD.Print($"BB-D13 {(_baseline ? "BASELINE" : "SELECTION")} SMOKE OK tick={tick}");
            GetTree().Quit(0);
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D13 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
