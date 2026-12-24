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
            ProcessMode = ProcessModeEnum.Always; // Observe real frames while the match tree is paused.
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
            if (OS.GetCmdlineUserArgs().Contains("--bb-d09-quit-start"))
            {
                var quitMenu = await Scene<StartScreen>();
                var quit = (Button)quitMenu.FindChild("Quit", true, false)!;
                Check(quit.Visible && !quit.Disabled, "start Quit is available");
                GD.Print("BB-D09 START QUIT OK");
                await Click(quit.GetGlobalRect().GetCenter());
                await Frames(10);
                throw new InvalidOperationException("Start Quit did not exit.");
            }
            Check(SkirmishLaunch.ParseArguments(["--map", "switchyard", "--difficulty", "normal", "--seed", "18446744073709551615"])?.Seed == ulong.MaxValue, "64-bit explicit seed parsed");
            Check(SkirmishLaunch.ParseArguments(["--map", "switchyard", "--difficulty", "normal"])?.Seed is null, "seed optional");
            foreach (string[] args in new[] { new[] { "--seed", "0" }, new[] { "--map", "switchyard", "--difficulty", "normal", "--seed", "-1" }, new[] { "--map", "switchyard", "--difficulty", "normal", "--seed", "1", "--seed", "2" }, new[] { "--map", "switchyard", "--difficulty", "normal", "--seed" } })
            {
                bool rejected = false;
                try { SkirmishLaunch.ParseArguments(args); } catch (ArgumentException) { rejected = true; }
                Check(rejected, "invalid seed rejected: " + string.Join(" ", args));
            }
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
                Check(((Button)menu.FindChild("Quit", true, false)!).GetGlobalRect().End.Y <= size.Y, "start Quit fits viewport");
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

                var pauseOverlay = first.GetNode<PauseOverlay>("PauseOverlay");
                first.BeginPlacementMode("power_plant");
                await KeyPress(Key.Escape);
                Check(first.PlacingBuildingDefId is null && !pauseOverlay.Visible && !GetTree().Paused, "Escape cancels placement before pausing");
                first.SetCursorMode(CursorMode.Repair);
                await KeyPress(Key.Escape);
                Check(first.CursorMode == CursorMode.Select && !GetTree().Paused, "Escape cancels cursor tool before pausing");
                var dragPoint = new Vector2(size.X * .4f, size.Y * .5f);
                GetViewport().PushInput(new InputEventMouseButton { Position = dragPoint, GlobalPosition = dragPoint, ButtonIndex = MouseButton.Left, Pressed = true }, true);
                await Frames(2);
                GetViewport().PushInput(new InputEventMouseMotion { Position = dragPoint + new Vector2(40, 30), GlobalPosition = dragPoint + new Vector2(40, 30) }, true);
                await Frames(2);
                Check(first.IsBoxSelecting, "actual selection drag active");
                await KeyPress(Key.Escape);
                Check(!first.IsBoxSelecting && !GetTree().Paused, "Escape cancels selection drag before pausing");
                GetViewport().PushInput(new InputEventMouseButton { Position = dragPoint, GlobalPosition = dragPoint, ButtonIndex = MouseButton.Left, Pressed = false }, true);
                await Frames(2);
                await KeyPress(Key.Escape);
                Check(pauseOverlay.Visible && GetTree().Paused, "Escape opens actual pause and pauses tree");
                var resume = (Button)pauseOverlay.FindChild("Resume", true, false)!;
                Check(resume.HasFocus() && Input.MouseMode == Input.MouseModeEnum.Visible, "pause focuses Resume and frees mouse");
                var pausedWorld = (SimWorld)typeof(SimDriver).GetField("_world", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(first)!;
                ulong pausedHash = pausedWorld.ComputeStateHash();
                int pausedTick = pausedWorld.CurrentTick;
                await Frames(18);
                Check(pausedWorld.CurrentTick == pausedTick && pausedWorld.ComputeStateHash() == pausedHash, "simulation and opponent unchanged during pause");
                await Capture("pause", size);
                await KeyPress(Key.Enter);
                await Frames(8);
                Check(!GetTree().Paused && !pauseOverlay.Visible && pausedWorld.CurrentTick > pausedTick, "keyboard Resume advances simulation");
                await KeyPress(Key.Escape);
                Check(GetTree().Paused, "second Escape opens pause");
                await KeyPress(Key.Escape);
                Check(!GetTree().Paused, "Escape resumes without a button");
                await KeyPress(Key.Escape);
                ulong oldSeed = first.MatchSeed;
                string oldMap = first.MatchChoice.MapId;
                var restart = (Button)pauseOverlay.FindChild("Restart", true, false)!;
                await Click(restart.GetGlobalRect().GetCenter());
                for (int i = 0; i < 120 && ReferenceEquals(GetTree().CurrentScene, first); i++) await Frames(1);
                var restarted = await Scene<SimDriver>();
                Check(!ReferenceEquals(first, restarted) && !GetTree().Paused && restarted.CurrentSnapshot.CurrentTick < 10, "pause Restart constructs fresh unpaused world");
                Check(restarted.MatchSeed != oldSeed && restarted.MatchChoice.MapId == oldMap, "normal Restart gets a new seed on same map");
                first = restarted;

                // Change actual mutable state, then end the match through its real sell commands.
                first.BeginPlacementMode("power_plant");
                foreach (var b in first.CurrentSnapshot.Buildings.Where(b => b.OwnerId == SimDriver.LocalPlayerId).ToArray())
                    first.SubmitCommand(new SellBuildingCommand(SimDriver.LocalPlayerId, b.Id));
                var overlay = first.GetNode<MatchOverlay>("MatchOverlay");
                for (int i = 0; i < 120 && !overlay.Visible; i++) await Frames(1);
                Check(overlay.Visible, "actual match ended with replay controls");
                ulong endedSeed = first.MatchSeed;
                var replay = (Button)overlay.FindChild("PlayAgain", true, false)!;
                await Click(replay.GetGlobalRect().GetCenter());
                for (int i = 0; i < 120 && ReferenceEquals(GetTree().CurrentScene, first); i++) await Frames(1);
                var second = await Scene<SimDriver>();
                Check(!ReferenceEquals(first, second) && second.MatchChoice == SkirmishLaunch.Choice, "mouse replay creates a new scene");
                Check(second.CurrentSnapshot.CurrentTick < 10 && second.PlacingBuildingDefId is null && second.SelectedUnitIds.Count == 0, "new match clears tick, placement and selection");
                Check(second.CurrentSnapshot.Buildings.Any(b => b.OwnerId == SimDriver.LocalPlayerId && b.DefId == "conyard"), "new match restores original buildings");
                Check(!second.GetNode<MatchOverlay>("MatchOverlay").Visible, "new match has no old result");
                Check(second.MatchSeed != endedSeed, "play again chooses a new normal seed");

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
                await KeyPress(Key.Escape);
                var changeFromPause = (Button)third.GetNode<PauseOverlay>("PauseOverlay").FindChild("ChangeMap", true, false)!;
                Check(GetTree().Paused, "third match paused");
                await Click(changeFromPause.GetGlobalRect().GetCenter());
                await Scene<StartScreen>();
                Check(!GetTree().Paused, "pause Change map returns to unpaused menu");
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
            await KeyPress(Key.Escape);
            var pauseQuit = (Button)fixture.GetNode<PauseOverlay>("PauseOverlay").FindChild("Quit", true, false)!;
            Check(GetTree().Paused && pauseQuit.Visible, "pause Quit available while simulation stopped");
            GD.Print("BB-D04 SMOKE OK");
            GD.Print("BB-D09 PAUSE QUIT OK");
            await Click(pauseQuit.GetGlobalRect().GetCenter());
            await Frames(10);
            throw new InvalidOperationException("Pause Quit did not exit.");
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D04 SMOKE FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
