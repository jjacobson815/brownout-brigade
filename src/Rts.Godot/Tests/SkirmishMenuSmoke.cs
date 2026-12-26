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

    private async Task Capture(string name, Vector2I size, string env = "BB_D04_SCREENSHOTS")
    {
        string? folder = System.Environment.GetEnvironmentVariable(env);
        if (string.IsNullOrWhiteSpace(folder) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"rendered {size}");
        Check(image.SavePng(Path.Combine(folder, $"{name}-{size.X}x{size.Y}.png")) == Error.Ok, "screenshot saved");
    }

    private static void VerifyTutorial(SimSnapshot snapshot)
    {
        var local = snapshot.Buildings.First(b => b.OwnerId == 1 && b.DefId == "conyard");
        // Fixtures are local-view records, not changes to an active match.
        var power = local with { DefId = "power_plant", Id = 901 };
        var refinery = local with { DefId = "refinery", Id = 902 };
        var barracks = local with { DefId = "barracks", Id = 903 };
        var enemy = local with { OwnerId = 2, Id = 904 };
        var soldier = new UnitSnapshot(905, 1, "infantry", default, default, 100, 100, null, 0, 0,
            null, null, default, default, null, null, 0, 0, null);
        var ordered = soldier with { AttackMoveGoal = new Int2(15, 15) };
        var view = snapshot with { Buildings = [local], Units = [] };
        var hints = new TutorialHints();
        string? Step(SimSnapshot v, bool enabled = true, params int[] selected) => hints.Observe(v, selected, 1, enabled);
        Check(Step(view)?.StartsWith("Build a Power Plant") == true, "D11 initial power hint");
        Check(Step(view with { Buildings = [local, power with { OwnerId = 2 }] })?.StartsWith("Build a Power Plant") == true, "D11 enemy power does not advance");
        view = view with { Buildings = [local, power] };
        Check(Step(view)?.StartsWith("Build an Ore Refinery") == true, "D11 refinery next");
        view = view with { Buildings = [local, power, refinery] };
        Check(Step(view)?.StartsWith("Build a Barracks") == true, "D11 prerequisite shown");
        view = view with { Buildings = [local, power, refinery, barracks] };
        Check(Step(view)?.StartsWith("Train soldiers") == true, "D11 training hint");
        view = view with { Units = [soldier] };
        Check(Step(view)?.StartsWith("Left-click or drag") == true, "D11 select units");
        Check(Step(view, true, soldier.Id)?.StartsWith("Press A") == true, "D11 attack-move with selected unit");
        Check(Step(view with { Units = [ordered] })?.StartsWith("Explore") == true, "D11 accepted attack-move next");
        Check(Step(view with { Buildings = [local, enemy with { IsRemembered = true }] })?.StartsWith("Explore") == true, "D11 remembered enemy does not advance");
        Check(Step(view with { ViewerPlayerId = null, Buildings = [local, enemy] }) is null, "D11 unfiltered snapshot rejected");
        Check(Step(view)?.StartsWith("Explore") == true, "D11 unfiltered snapshot did not latch discovery");
        Check(Step(view with { Buildings = [local, enemy] }) is null, "D11 visible enemy yard finishes hints");
        Check(Step(view) is null, "D11 finished hints do not return after losing sight");

        var strikeHints = new TutorialHints();
        Check(strikeHints.Observe(view with { Buildings = [], Units = [soldier] }, [], 1, true)?.StartsWith("Left-click or drag") == true, "No build hints without a Construction Yard");
        Check(strikeHints.BuildingCardHint is null, "D108 strike-force-only mission has no build card highlight");

        var early = new TutorialHints();
        Check(early.Observe(view with { Buildings = [local, refinery, enemy], Units = [ordered] }, [], 1, false) is null, "D11 off hides hints");
        Check(early.Observe(view with { Buildings = [local], Units = [] }, [], 1, true)?.StartsWith("Build a Power Plant") == true, "D11 off tracks skipped steps but still requires power");
        Check(early.Observe(view with { Buildings = [local, power], Units = [] }, [], 1, true) is null, "D11 early completed refinery/training/order/base skipped");
        var ended = view with { Match = new MatchSnapshot(MatchPhase.Ended, 1, 1) };
        Check(new TutorialHints().Observe(ended, [], 1, true) is null, "D11 no hint after match ends");
        Check(ControlsPage.Rows.Length == 37, "controls reference has all README rows");
        Check(ControlsPage.Rows.Any(r => r.Input == "L") && ControlsPage.Rows.Any(r => r.Input == "Space / Home"),
            "D14 alert and yard controls documented");
        Check(ControlsPage.Rows.Any(r => r.Input == "F") && ControlsPage.Rows.Any(r => r.Input == "I") &&
            ControlsPage.Rows.Any(r => r.Input.Contains("Double-click")) &&
            ControlsPage.Rows.Any(r => r.Input == "Shift+left-click / Shift+left-drag"), "D13 selection controls documented");
        Check(ControlsPage.Rows.Any(r => r.Input == "Shift+left-click ground or enemy" && r.Action.Contains("32 pending")) &&
            ControlsPage.Rows.Any(r => r.Input == "A, then Shift+left-click" && r.Action.Contains("jets do not queue")),
            "D19 queue controls and aircraft exclusion documented");
        Check(ControlsPage.Rows.Any(r => r.Input == "F1–F5" && r.Action.Contains("Aircraft")) &&
            ControlsPage.Rows.Any(r => r.Input == "Z X C V B N M ,") &&
            ControlsPage.Rows.Any(r => r.Input == "Shift + card key") && ControlsPage.Rows.Any(r => r.Input == "H"),
            "D30 five tab, card, batch and producer keys documented");
    }

    private async Task VerifyD108(SimDriver sim, Vector2I size)
    {
        var sidebar = (Control)sim.FindChild("SidebarPanel", true, false)!;
        var hint = (Label)sim.FindChild("TutorialHint", true, false)!;
        var card = sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(b => b.Text.StartsWith("Power Plant"));
        Check(hint.Text.Contains("click its card", StringComparison.OrdinalIgnoreCase), "D108 initial cue names the card click");
        var highlight = card.FindChild("TutorialHighlight", true, false) as Control;
        var powerFill = sidebar.FindChild("PowerFill", true, false) as ColorRect;
        var totals = sidebar.FindChild("PowerTotals", true, false) as Label;
        Check(highlight is { Visible: true }, "D108 actual power card highlighted");
        Check(powerFill is { Visible: false } && totals?.Text == "Gen 0\nUse 0", "D108 zero generated/used is neutral");
        Check(sidebar.GetGlobalRect().Encloses(hint.GetGlobalRect()) && sidebar.GetGlobalRect().Encloses(totals!.GetGlobalRect()), "D108 hint and totals fit");
        await Capture("d108-queue", size, "BB_D108_SCREENSHOTS");

        await Click(card.GetGlobalRect().GetCenter());
        // Waiting for 100 simulation ticks at 60 rendered frames per second
        // dominated software-rendered CI. Accelerate only the test wait;
        // SimDriver still consumes every real deterministic tick, including
        // opponent and queue updates. Restore normal timing before UI clicks.
        double originalTimeScale = Engine.TimeScale;
        try
        {
            Engine.TimeScale = 8.0;
            for (int n = 0; n < 600 && sim.CurrentSnapshot.GetPlayer(1)?.BuildingQueue.IsReady != true; n++) await Frames(1);
        }
        finally { Engine.TimeScale = originalTimeScale; }
        Check(sim.CurrentSnapshot.GetPlayer(1)!.BuildingQueue is { ActiveDefId: "power_plant", IsReady: true }, "D108 actual power queue ready");
        await Frames();
        Check(hint.Text.Contains("READY", StringComparison.Ordinal) && hint.Text.Contains("click its card", StringComparison.OrdinalIgnoreCase), "D108 ready cue specifies second card click");
        Check(highlight!.Visible && sim.PlacingBuildingDefId is null, "D108 READY is not yet placement mode");
        await Capture("d108-ready", size, "BB_D108_SCREENSHOTS");

        var yard = sim.CurrentSnapshot.Buildings.First(b => b.OwnerId == 1 && b.DefId == "conyard");
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        Vector2? target = null;
        for (int dy = -8; dy <= 8 && target is null; dy++)
        for (int dx = -8; dx <= 8 && target is null; dx++)
        {
            var tile = new Int2(yard.OriginTile.X + dx, yard.OriginTile.Y + dy);
            if (!sim.CanPlaceBuilding("power_plant", tile)) continue;
            var projected = camera.UnprojectPosition(new Vector3(tile.X + .5f, 0f, tile.Y + .5f));
            if (projected.X > 150 && projected.X < sidebar.GetGlobalRect().Position.X - 30 &&
                projected.Y > 80 && projected.Y < size.Y - 30) target = projected;
        }
        Check(target.HasValue, "D108 test has visible legal placement tile");
        await Click(target!.Value);
        Check(sim.CurrentSnapshot.GetPlayer(1)!.BuildingQueue.IsReady && sim.PlacingBuildingDefId is null, "D108 premature ground click cannot place");
        Check(hint.Text.Contains("click its card", StringComparison.OrdinalIgnoreCase), "D108 next step still explicit after premature click");
        await Click(card.GetGlobalRect().GetCenter());
        await Frames();
        Check(sim.PlacingBuildingDefId == "power_plant" && hint.Text.Contains("left-click", StringComparison.OrdinalIgnoreCase), "D108 READY card enters real placement and shows next instruction");
        await Capture("d108-place", size, "BB_D108_SCREENSHOTS");
        await Click(target.Value);
        for (int n = 0; n < 60 && !sim.CurrentSnapshot.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "power_plant"); n++) await Frames(1);
        Check(sim.CurrentSnapshot.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "power_plant"), "D108 actual legal power plant placed");
        await Frames();
        var player = sim.CurrentSnapshot.GetPlayer(1)!;
        Check(powerFill!.Visible && totals!.Text == $"Gen {player.PowerProduced}\nUse {player.PowerConsumed}", "D108 power label agrees with actual snapshot");
        Check(hint.Text.StartsWith("HINT") && hint.Text.Contains("Ore Refinery"), "D108 refinery cue after plant");
        var newPowerCard = sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
            .SingleOrDefault(b => b.Text.StartsWith("Power Plant"));
        Check(newPowerCard?.FindChild("TutorialHighlight", true, false) is not Control { Visible: true },
            "D108 old power card highlight cleared");
        await Capture("d108-placed", size, "BB_D108_SCREENSHOTS");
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
                string[] mapFiles = Directory.GetFiles(Path.Combine(SkirmishLaunch.DataDirectory(), "maps"), "*.json")
                    .Select(f => Path.GetFileNameWithoutExtension(f)!).ToArray();
                Check(list.ItemCount == mapFiles.Length && preview.Map is not null, $"all {mapFiles.Length} actual map files shown");
                foreach (string id in new[] { "switchyard", "spillway", "gridiron_basin", "proving_ground", "rail_causeway", "relay_corridor", "ring_road", "three_locks", "twin_reservoirs", "iron_beltway" })
                    Check(mapFiles.Contains(id), "map present: " + id);
                Check(list.GetGlobalRect().End.X <= size.X && start.GetGlobalRect().End.Y <= size.Y, "menu controls fit viewport");
                Check(((Button)menu.FindChild("Quit", true, false)!).GetGlobalRect().End.Y <= size.Y, "start Quit fits viewport");
                await Capture("menu", size);
                var startControls = (Button)menu.FindChild("Controls", true, false)!;
                await Click(startControls.GetGlobalRect().GetCenter());
                var startPage = (ControlsPage)menu.FindChild("ControlsPage", true, false)!;
                Check(startPage.Visible && !start.IsVisibleInTree(), "D11 start Controls opens, underlying panel hidden");
                await Capture("controls-start", size, "BB_D11_SCREENSHOTS");
                await KeyPress(Key.Pagedown);
                Check(((ScrollContainer)startPage.FindChild("ControlsScroll", true, false)!).ScrollVertical > 0,
                    "D11 keyboard scrolls Controls");
                await KeyPress(Key.Escape);
                Check(!startPage.Visible && startControls.HasFocus(), "D11 start Controls Escape restores focus");
                var startSettings = (Button)menu.FindChild("Settings", true, false)!;
                var settingsPage = (SettingsPage)menu.FindChild("SettingsPage", true, false)!;
                startSettings.GrabFocus();
                await KeyPress(Key.Enter);
                Check(settingsPage.Visible && !start.IsVisibleInTree(), "Settings opens from start by keyboard");
                var volume = (HSlider)settingsPage.FindChild("SoundVolume", true, false)!;
                var mute = (CheckButton)settingsPage.FindChild("MuteSound", true, false)!;
                var startHints = (CheckButton)settingsPage.FindChild("Hints", true, false)!;
                var reduced = (CheckButton)settingsPage.FindChild("ReducedEffects", true, false)!;
                var speed = (OptionButton)settingsPage.FindChild("MatchSpeed", true, false)!;
                var back = (Button)settingsPage.FindChild("SettingsBack", true, false)!;
                Check(volume.HasFocus() && speed.ItemCount == 4, "Settings focuses volume and offers four speeds");
                if (DisplayServer.GetName() != "headless")
                    Check(GetViewport().GetVisibleRect().Encloses(((Control)settingsPage.FindChild("SettingsPanel", true, false)!).GetGlobalRect()), "start Settings panel fits viewport");
                await Capture("settings-start", size, "BB_D24_SETTINGS_SCREENSHOTS");
                double priorVolume = volume.Value;
                bool priorMute = mute.ButtonPressed, priorHints = startHints.ButtonPressed, priorReduced = reduced.ButtonPressed;
                int priorSpeed = speed.Selected;
                using (var sentinel = new ConfigFile())
                {
                    sentinel.Load("user://settings.cfg");
                    sentinel.SetValue("settings_test", "preserve", "sentinel");
                    Check(sentinel.Save("user://settings.cfg") == Error.Ok, "Settings preservation fixture saved");
                }
                volume.Value = priorVolume == 35 ? 45 : 35;
                await Click(mute.GetGlobalRect().GetCenter());
                await Click(startHints.GetGlobalRect().GetCenter());
                await Click(reduced.GetGlobalRect().GetCenter());
                speed.GrabFocus();
                await KeyPress(Key.Enter);
                await KeyPress(priorSpeed == 3 ? Key.Up : Key.Down);
                await KeyPress(Key.Enter);
                Check(speed.Selected != priorSpeed, "keyboard changes game speed in Settings");
                await KeyPress(Key.Tab);
                var palette = (OptionButton)settingsPage.FindChild("TeamPalette", true, false)!;
                Check(palette.HasFocus() && palette.ItemCount == 3, "Tab reaches team palette in Settings");
                int priorPalette = palette.Selected;
                await KeyPress(Key.Enter);
                await KeyPress(priorPalette == 2 ? Key.Up : Key.Down);
                await KeyPress(Key.Enter);
                Check(palette.Selected != priorPalette && (int)TeamPalettePreferences.Load() == palette.Selected,
                    "keyboard selects and remembers team palette");
                await KeyPress(Key.Enter);
                await KeyPress(priorPalette == 2 ? Key.Down : Key.Up);
                await KeyPress(Key.Enter);
                Check(palette.Selected == priorPalette, "keyboard restores prior palette");
                var audioPref = SkirmishAudio.ReadSettings();
                Check(Mathf.IsEqualApprox(audioPref.Volume, (float)(volume.Value / 100)) && audioPref.Muted != priorMute &&
                    HintPreferences.Load() != priorHints && EffectsPreferences.Load() != priorReduced &&
                    (int)MatchSpeedPreferences.Load() == speed.Selected, "all five start Settings changes persisted");
                using (var saved = new ConfigFile())
                    Check(saved.Load("user://settings.cfg") == Error.Ok && saved.GetValue("settings_test", "preserve", "").AsString() == "sentinel", "unrelated setting preserved");
                await Click(back.GetGlobalRect().GetCenter());
                Check(!settingsPage.Visible && startSettings.HasFocus(), "Settings Back restores start focus");
                await KeyPress(Key.Enter);
                Check(volume.Value != priorVolume && mute.ButtonPressed != priorMute && startHints.ButtonPressed != priorHints &&
                    reduced.ButtonPressed != priorReduced && speed.Selected != priorSpeed, "reopened Settings reads new preferences");
                volume.Value = priorVolume;
                mute.ButtonPressed = priorMute;
                startHints.ButtonPressed = priorHints;
                reduced.ButtonPressed = priorReduced;
                speed.Select(priorSpeed);
                speed.EmitSignal(OptionButton.SignalName.ItemSelected, (long)priorSpeed);
                await KeyPress(Key.Escape);
                Check(!settingsPage.Visible && startSettings.HasFocus() && start.IsVisibleInTree(), "Settings Escape restores start screen and focus");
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
                VerifyTutorial(first.CurrentSnapshot);
                var tutorial = (Label)first.FindChild("TutorialHint", true, false)!;
                var minimap = (Control)first.FindChild("Minimap", true, false)!;
                var sidebar = (Control)first.FindChild("SidebarPanel", true, false)!;
                Check(tutorial.Visible && tutorial.Text.StartsWith("HINT"), "D11 default hint visible");
                Check(sidebar.GetGlobalRect().Encloses(tutorial.GetGlobalRect()) &&
                      !tutorial.GetGlobalRect().Intersects(minimap.GetGlobalRect()), "D11 hint contained in reserved sidebar layout");
                await Capture("hint-match", size, "BB_D11_SCREENSHOTS");
                await VerifyD108(first, size);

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
                var pauseSettings = (Button)pauseOverlay.FindChild("Settings", true, false)!;
                await Click(pauseSettings.GetGlobalRect().GetCenter());
                var pauseSettingsPage = (SettingsPage)pauseOverlay.FindChild("SettingsPage", true, false)!;
                Check(pauseSettingsPage.Visible && GetTree().Paused && !resume.IsVisibleInTree(), "Settings opens from pause without resuming");
                if (DisplayServer.GetName() != "headless")
                    Check(GetViewport().GetVisibleRect().Encloses(((Control)pauseSettingsPage.FindChild("SettingsPanel", true, false)!).GetGlobalRect()), "pause Settings panel fits viewport");
                await Capture("settings-pause", size, "BB_D24_SETTINGS_SCREENSHOTS");
                var hintToggle = (CheckButton)pauseOverlay.FindChild("Hints", true, false)!;
                await Click(hintToggle.GetGlobalRect().GetCenter());
                Check(!first.HintsEnabled && first.CurrentHint is null && !HintPreferences.Load(), "D11 pause toggle off and persisted");
                Check(first.HintBuildingCard is null, "D108 disabled hints clear target card");
                await Click(hintToggle.GetGlobalRect().GetCenter());
                Check(first.HintsEnabled && HintPreferences.Load(), "D11 pause toggle back on and persisted");
                await KeyPress(Key.Escape);
                Check(!pauseSettingsPage.Visible && GetTree().Paused && pauseSettings.HasFocus() &&
                    pausedWorld.CurrentTick == pausedTick && pausedWorld.ComputeStateHash() == pausedHash, "Settings Escape returns one step and keeps simulation frozen");
                var pauseControls = (Button)pauseOverlay.FindChild("Controls", true, false)!;
                await Click(pauseControls.GetGlobalRect().GetCenter());
                var pausePage = (ControlsPage)pauseOverlay.FindChild("ControlsPage", true, false)!;
                Check(pausePage.Visible && GetTree().Paused && !resume.IsVisibleInTree(), "D11 pause Controls opens without resuming");
                await Capture("controls-pause", size, "BB_D11_SCREENSHOTS");
                await KeyPress(Key.Escape);
                Check(GetTree().Paused && !pausePage.Visible && pauseControls.HasFocus(), "D11 Controls Escape returns to pause");
                resume.GrabFocus();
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
                await Frames(4);
                foreach (string name in new[] { "PlayAgain", "ChangeMap", "Quit" })
                {
                    var rect = ((Button)overlay.FindChild(name, true, false)!).GetGlobalRect();
                    Check(GetViewport().GetVisibleRect().Encloses(rect), $"{name} is on screen at {size}");
                }
                await Capture("results", size, "BB_RESULTS_SCREENSHOTS");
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
