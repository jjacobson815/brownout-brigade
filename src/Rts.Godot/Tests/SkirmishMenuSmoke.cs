using Godot;
using Rts.Core.Math;
using System.Reflection;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Exercise actual menu and scene transitions, separately from deterministic Core tests.</summary>
public partial class SkirmishMenuSmoke : Node
{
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

    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 120; i++)
        {
            if (GetTree().CurrentScene is T scene) { await Frames(); return scene; }
            await Frames(1);
        }
        throw new InvalidOperationException($"Scene {typeof(T).Name} did not open.");
    }

    private async Task KeyPress(Key key)
    {
        Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = true });
        await Frames();
        Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = false });
        await Frames();
    }

    private async Task Click(Vector2 point)
    {
        GetViewport().PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames();
    }

    private async Task Capture(string name, Vector2I size)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D04_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(folder) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"rendered {size}");
        Check(image.SavePng(Path.Combine(folder, $"{name}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved");
    }

    private async void Run()
    {
        try
        {
            // Keep the test harness alive across genuine ChangeSceneToFile calls.
            GetTree().CurrentScene = null;
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                GetWindow().Size = size;
                var menu = await Scene<StartScreen>();
                var list = (ItemList)menu.FindChild("MapList", true, false)!;
                var difficulty = (OptionButton)menu.FindChild("Difficulty", true, false)!;
                var start = (Button)menu.FindChild("StartMatch", true, false)!;
                var preview = (MapPreview)menu.FindChild("MapPreview", true, false)!;
                Check(list.ItemCount == 4 && preview.Map is not null, "all four actual map files shown");
                Check(list.GetGlobalRect().End.X <= size.X && start.GetGlobalRect().End.Y <= size.Y, "menu controls fit viewport");
                await Capture("menu", size);
                // Actual keyboard selection and focus traversal.
                list.GrabFocus();
                int old = list.GetSelectedItems().Single();
                await KeyPress(old == 0 ? Key.Down : Key.Up);
                Check(list.GetSelectedItems().Single() != old, "arrow changes map");
                await KeyPress(Key.Tab);
                Check(difficulty.HasFocus(), "Tab reaches difficulty");
                int priorDifficulty = difficulty.Selected;
                await KeyPress(Key.Enter);
                await KeyPress(priorDifficulty == 2 ? Key.Up : Key.Down);
                await KeyPress(Key.Enter);
                Check(difficulty.Selected != priorDifficulty, "keyboard selects opponent difficulty");
                await KeyPress(Key.Tab);
                Check(start.HasFocus(), "Tab reaches Start");
                string expectedDifficulty = difficulty.GetItemText(difficulty.Selected).ToLowerInvariant();
                await KeyPress(Key.Enter);
                var first = await Scene<SimDriver>();
                Check(first.MatchChoice.MapId == SkirmishLaunch.Choice!.MapId && first.MatchChoice.Difficulty == expectedDifficulty, "keyboard starts selected map and difficulty");
                Check(first.CurrentSnapshot.MapWidth > 0 && first.CurrentSnapshot.Match.Phase == MatchPhase.InProgress, "new simulation running");
                var loaded = SkirmishLaunch.ResolveMap(SkirmishLaunch.LoadMaps(SkirmishLaunch.DataDirectory(), first.Rules), first.MatchChoice.MapId);
                Check(first.CurrentSnapshot.MapWidth == loaded.Width && first.CurrentSnapshot.MapHeight == loaded.Height, "map dimensions match data");
                Check(first.GetNode<MeshInstance3D>("Ground").Mesh is PlaneMesh p && p.Size == new Vector2(loaded.Width, loaded.Height), "ground dimensions match data");
                Check(first.GetNode<Node3D>("TerrainLayer").GetChildCount() > 0 || loaded.Blocked.Count + loaded.Opaque.Count == 0, "terrain geometry created");
                await Capture("match", size);

                // Change actual mutable state, then end the match through its real sell commands.
                first.BeginPlacementMode("power_plant");
                foreach (var b in first.CurrentSnapshot.Buildings.Where(b => b.OwnerId == SimDriver.LocalPlayerId).ToArray())
                    first.SubmitCommand(new SellBuildingCommand(SimDriver.LocalPlayerId, b.Id));
                var overlay = first.GetNode<MatchOverlay>("MatchOverlay");
                for (int i = 0; i < 120 && !overlay.Visible; i++) await Frames(1);
                Check(overlay.Visible, "actual match ended with replay controls");
                var replay = (Button)overlay.FindChild("PlayAgain", true, false)!;
                await Click(replay.GetGlobalRect().GetCenter());
                for (int i = 0; i < 120 && ReferenceEquals(GetTree().CurrentScene, first); i++) await Frames(1);
                var second = await Scene<SimDriver>();
                Check(!ReferenceEquals(first, second) && second.MatchChoice == SkirmishLaunch.Choice, "mouse replay creates a new scene");
                Check(second.CurrentSnapshot.CurrentTick < 10 && second.PlacingBuildingDefId is null && second.SelectedUnitIds.Count == 0, "new match clears tick, placement and selection");
                Check(second.CurrentSnapshot.Buildings.Any(b => b.OwnerId == SimDriver.LocalPlayerId && b.DefId == "conyard"), "new match restores original buildings");
                Check(!second.GetNode<MatchOverlay>("MatchOverlay").Visible, "new match has no old result");

                // Sell again, then take the other actual button back to the menu.
                foreach (var b in second.CurrentSnapshot.Buildings.Where(b => b.OwnerId == SimDriver.LocalPlayerId).ToArray())
                    second.SubmitCommand(new SellBuildingCommand(SimDriver.LocalPlayerId, b.Id));
                overlay = second.GetNode<MatchOverlay>("MatchOverlay");
                for (int i = 0; i < 120 && !overlay.Visible; i++) await Frames(1);
                Check(overlay.Visible, "second match ended independently");
                string secondMap = second.MatchChoice.MapId;
                var change = (Button)overlay.FindChild("ChangeMap", true, false)!;
                await Click(change.GetGlobalRect().GetCenter());
                menu = await Scene<StartScreen>();
                Check(Input.MouseMode == Input.MouseModeEnum.Visible, "map menu releases cursor");

                // Mouse changes map and initiates the game independently of keyboard path.
                list = (ItemList)menu.FindChild("MapList", true, false)!;
                old = list.GetSelectedItems().Single();
                int target = old == 0 ? 1 : 0;
                await Click(list.GetGlobalRect().Position + list.GetItemRect(target).GetCenter());
                Check(list.GetSelectedItems().Single() == target, "mouse changes map");
                start = (Button)menu.FindChild("StartMatch", true, false)!;
                await Click(start.GetGlobalRect().GetCenter());
                var third = await Scene<SimDriver>();
                Check(third.MatchChoice.MapId != secondMap, "mouse starts different map");
                SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
                await Scene<StartScreen>();
            }
            // Actual adapter selection on deliberately overlapping own units. No production testing hook:
            // the harness owns the disposable world and refreshes the same fog-filtered snapshot.
            SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal"));
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
            var fixture = await Scene<SimDriver>();
            fixture.SetProcess(false);
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var world = (SimWorld)typeof(SimDriver).GetField("_world", flags)!.GetValue(fixture)!;
            var a = world.SpawnUnitDirect(1, "harvester", new Int2(12, 12));
            var bUnit = world.SpawnUnitDirect(1, "infantry", new Int2(12, 12));
            typeof(SimDriver).GetField("_snapshot", flags)!.SetValue(fixture, world.CreateSnapshotForPlayer(1));
            var camera = fixture.GetNode<OrthoCamera>("Camera3D");
            camera.SetProcess(false);
            camera.FocusOnWorldPosition(new Vector3(12.5f, 0f, 12.5f));
            var screen = camera.UnprojectPosition(new Vector3(12.5f, 0f, 12.5f));
            var picked = fixture.GetPlayerUnitsInScreenRect(new Rect2(screen - new Vector2(30, 30), new Vector2(60, 60)), camera);
            Check(picked.Contains(a.Id) && picked.Contains(bUnit.Id), "overlapping friendly units both box-selectable");
            var click = fixture.ResolveClick(new Vector3(12.5f, 0f, 12.5f));
            Check(click.Action == ClickAction.SelectUnit && (click.EntityId == a.Id || click.EntityId == bUnit.Id), "single click picks one overlapping own unit");
            GD.Print("BB-D04 SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D04 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
