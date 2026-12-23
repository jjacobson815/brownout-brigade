using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Run the actual Godot scene and local input adapter without changing the Core test project.</summary>
public partial class MinimapControlGroupsSmoke : Node
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print($"PASS {label}");
    }

    public override void _Ready() => CallDeferred(nameof(Run));

    private async void Run()
    {
        try
        {
            var main = GD.Load<PackedScene>("res://Scenes/Main.tscn").Instantiate<SimDriver>();
            GetTree().Root.AddChild(main);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var snapshot = main.CurrentSnapshot;
            var camera = main.GetNode<OrthoCamera>("Camera3D");
            var selector = main.GetNode<BoxSelector>("BoxSelector");
            var map = main.FindChild("Minimap", recursive: true, owned: false) as Minimap
                ?? throw new InvalidOperationException("sidebar minimap missing");
            Check(map.Size.X > 0 && map.Size.Y > 0, "minimap has a visible sidebar layout");
            var own = snapshot.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId).ToArray();
            Check(own.Length >= 2, "actual starting selection fixture");
            Check(Minimap.VisibleUnits(snapshot).All(u => u.OwnerId == SimDriver.LocalPlayerId)
                && Minimap.VisibleBuildings(snapshot).All(b => b.OwnerId == SimDriver.LocalPlayerId), "actual initial player snapshot hides enemy base");

            // Actual Core fog filtering, with one visible and one distant enemy of each type.
            var world = new SimWorld(main.Rules, seed: 2026, mapWidth: 64, mapHeight: 64, 1, 2);
            world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
            world.SpawnUnitDirect(2, "light_tank", new Int2(11, 10));
            world.SpawnUnitDirect(2, "light_tank", new Int2(50, 50));
            world.SpawnBuildingDirect(2, "power_plant", new Int2(12, 10));
            world.SpawnBuildingDirect(2, "power_plant", new Int2(52, 52));
            SimSnapshot filtered = world.CreateSnapshotForPlayer(1);
            Check(Minimap.VisibleUnits(filtered).Count(u => u.OwnerId == 2) == 1, "visible enemy unit only");
            Check(Minimap.VisibleBuildings(filtered).Count(b => b.OwnerId == 2) == 1, "visible enemy building only");
            SimSnapshot omniscient = world.CreateSnapshot();
            Check(!Minimap.VisibleUnits(omniscient).Any() && !Minimap.VisibleBuildings(omniscient).Any(), "omniscient snapshot rejected");
            var remembered = filtered.Buildings.Select(b => b with { IsRemembered = true }).ToArray();
            Check(!Minimap.VisibleBuildings(filtered with { Buildings = remembered }).Any(), "remembered enemy buildings are not current blips");

            // Local group state tested against true snapshot records, including death and invalid ownership.
            var groups = new ControlGroups();
            int a = own[0].Id, b = own[1].Id;
            groups.Assign(0, new[] { a, b, -1 }, snapshot);
            Check(groups.Recall(0, snapshot, 100).Members.SequenceEqual(new[] { a, b }.Order()), "saved group contains only living own units");
            var centered = groups.Recall(0, snapshot, 300);
            Check(centered.Center == new MilliPos((own[0].Pos.X + own[1].Pos.X) / 2, (own[0].Pos.Y + own[1].Pos.Y) / 2), "quick repeat centers group");
            Check(groups.Recall(0, snapshot, 800).Center is null, "slow repeat does not center");
            groups.Assign(8, new[] { b }, snapshot);
            var removed = snapshot with { CurrentTick = snapshot.CurrentTick + 1, Units = snapshot.Units.Where(u => u.Id != b).ToArray() };
            Check(groups.Recall(0, removed, 900).Members.SequenceEqual(new[] { a }), "dead unit pruned from first group");
            Check(groups.Recall(8, removed, 950).Members.Length == 0, "dead unit pruned from every group");
            Check(groups.Recall(0, snapshot, 1000).Members.Length == 0, "match tick restart clears groups");

            // Actual scene handlers: Ctrl+1 saves, 1 selects, second 1 centers, minimap input does not submit commands.
            main.SetSelectedUnits(new[] { a, b });
            selector._UnhandledInput(new InputEventKey { Keycode = Key.Key1, Pressed = true, CtrlPressed = true });
            main.SetSelectedUnits([]);
            selector._UnhandledInput(new InputEventKey { Keycode = Key.Key1, Pressed = true });
            Check(main.SelectedUnitIds.Order().SequenceEqual(new[] { a, b }.Order()), "scene hotkeys save and recall");
            camera.FocusOnWorldPosition(new Vector3(40, 0, 40), setAsHome: false);
            Vector3 away = camera.GlobalPosition;
            selector._UnhandledInput(new InputEventKey { Keycode = Key.Key1, Pressed = true });
            Check(camera.GlobalPosition.DistanceTo(away) > 5f, "scene double recall moves camera");

            map.SetSnapshot(snapshot);
            Vector3 center = map.WorldPositionAt(map.Size * 0.5f) ?? throw new InvalidOperationException("map projection missing");
            Check(center.IsEqualApprox(new Vector3(snapshot.MapWidth / 2f, 0, snapshot.MapHeight / 2f)), "minimap center projection");
            int tick = main.CurrentSnapshot.CurrentTick;
            map._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = map.Size * 0.5f });
            var afterClick = camera.GlobalPosition;
            map._GuiInput(new InputEventMouseMotion { Position = map.Size * 0.8f, ButtonMask = MouseButtonMask.Left });
            Check(camera.GlobalPosition.DistanceTo(afterClick) > 5f, "minimap drag moves camera");
            map._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = map.Size * 0.8f });
            Check(main.CurrentSnapshot.CurrentTick == tick && main.SelectedUnitIds.Count == 2, "minimap input leaves simulation and selection untouched");

            // Capture the actual rendered scene only when a display is available; headless success is not screenshot evidence.
            string? screenshotDir = System.Environment.GetEnvironmentVariable("BB_D06_SCREENSHOTS");
            if (!string.IsNullOrWhiteSpace(screenshotDir) && DisplayServer.GetName() != "headless")
            {
                Directory.CreateDirectory(screenshotDir);
                foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
                {
                    GetWindow().Size = size;
                    camera.FocusOnWorldPosition(new Vector3(11.5f, 0, 12.5f), setAsHome: false);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    var image = GetViewport().GetTexture().GetImage();
                    string file = Path.Combine(screenshotDir, $"minimap-{size.X}x{size.Y}.png");
                    Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"rendered at {size.X}x{size.Y}");
                    Check(image.SavePng(file) == Error.Ok, $"saved actual rendered minimap screenshot {size.X}x{size.Y}");
                }
            }
            GD.Print("BB-D06 SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D06 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
