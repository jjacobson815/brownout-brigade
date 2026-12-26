using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Regression smoke test for AG04 UX/control fixes and 1280x720 large-text fit.</summary>
public partial class Ag04FaultsSmoke : Node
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
        for (int i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<T> Scene<T>() where T : Node
    {
        for (int i = 0; i < 180; i++)
        {
            if (GetTree().CurrentScene is T s) { await Frames(3); return s; }
            await Frames(1);
        }
        throw new InvalidOperationException($"Scene {typeof(T).Name} did not open.");
    }

    private async Task SetWindowSize(Vector2I size)
    {
        if (DisplayServer.GetName() == "headless")
        {
            GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            GetWindow().Size = size;
        }
        else
        {
            GetWindow().Mode = Window.ModeEnum.Windowed;
            GetWindow().Size = size;
        }
        await Frames(4);
    }

    private async Task Capture(string name)
    {
        string? dir = System.Environment.GetEnvironmentVariable("AG04_FAULTS_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await Frames(2);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var img = GetViewport().GetTexture().GetImage();
        Check(img.SavePng(Path.Combine(dir, $"{name}.png")) == Error.Ok, $"screenshot saved: {name}");
    }

    private static IEnumerable<Node> Descendants(Node root)
    {
        yield return root;
        foreach (Node child in root.GetChildren())
            foreach (var d in Descendants(child)) yield return d;
    }

    private void CheckPanelFitsViewport(Control panel, string label)
    {
        Rect2 viewport = GetViewport().GetVisibleRect();
        Rect2 panelRect = panel.GetGlobalRect();
        Check(viewport.Encloses(panelRect.Grow(-0.5f)), $"{label} fits inside viewport {viewport.Size} (rect={panelRect})");
        foreach (Control c in Descendants(panel).OfType<Control>().Where(x => x.IsVisibleInTree()))
        {
            string? text = c switch { Label l => l.Text, Button b => b.Text, _ => null };
            if (string.IsNullOrWhiteSpace(text)) continue;
            Vector2 min = c.GetCombinedMinimumSize();
            Check(c.Size.X + 1 >= min.X && c.Size.Y + 1 >= min.Y, $"{label} {c.Name} fits minimum {c.Size}/{min}");
            Check(viewport.Encloses(c.GetGlobalRect().Grow(-0.5f)), $"{label} {c.Name} within viewport");
        }
    }

    private async void Run()
    {
        UiTextSize previousTextSize = TextSizePreferences.Load();
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            GetTree().CurrentScene = null;

            // 1. 1280x720 with Large (125%) text: SettingsPage (both Text size and Full screen) and HUD Menu button fit
            await SetWindowSize(new Vector2I(1280, 720));
            TextSizePreferences.Save(UiTextSize.Normal);
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
            var menu1280 = await Scene<StartScreen>();
            ((Button)menu1280.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
            var settings1280 = (SettingsPage)menu1280.FindChild("SettingsPage", true, false)!;
            await Frames(3);
            var textOption = (OptionButton)settings1280.FindChild("TextSize", true, false)!;
            var fsToggle1280 = settings1280.FindChild("FullScreenToggle", true, false) as CheckButton;
            Check(textOption is { Visible: true } && fsToggle1280 is { Visible: true }, "Settings exposes both Text size and Full screen rows");
            textOption.Select((int)UiTextSize.Large);
            textOption.EmitSignal(OptionButton.SignalName.ItemSelected, (long)UiTextSize.Large);
            await Frames(5);
            var settingsPanel1280 = (Control)settings1280.FindChild("SettingsPanel", true, false)!;
            CheckPanelFitsViewport(settingsPanel1280, "1280x720 large-text SettingsPanel");
            await Capture("settings-large-1280x720");
            settings1280.Close();
            await Frames(2);

            SkirmishLaunch.Select(new SkirmishChoice("switchyard", "easy", 2026, MissionId: "first_shift"));
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
            var sim1280 = await Scene<SimDriver>();
            sim1280.Audio.SetPaused(true);
            sim1280.SetProcess(false);
            sim1280.SetMatchSpeed(MatchSpeed.Double, remember: false);
            await Frames(4);
            var menuBtn1280 = (Button)sim1280.FindChild("HudMenuButton", true, false)!;
            var speedPanel1280 = (Control)sim1280.FindChild("MatchSpeedPanel", true, false)!;
            var sidebar1280 = sim1280.GetNode<Control>("Sidebar/SidebarPanel");
            Rect2 vp1280 = GetViewport().GetVisibleRect();
            Rect2 btnRect = menuBtn1280.GetGlobalRect();
            Vector2 btnMin = menuBtn1280.GetCombinedMinimumSize();
            Check(menuBtn1280.Visible, "1280x720 large-text HUD Menu button visible");
            Check(menuBtn1280.Size.X + 1 >= btnMin.X && menuBtn1280.Size.Y + 1 >= btnMin.Y,
                $"1280x720 large-text HudMenuButton fits minimum {menuBtn1280.Size}/{btnMin}");
            Check(vp1280.Encloses(btnRect.Grow(-0.5f)), $"1280x720 large-text HudMenuButton within viewport ({btnRect})");
            Check(btnRect.End.X < sidebar1280.GetGlobalRect().Position.X,
                $"1280x720 large-text HudMenuButton stays left of Sidebar ({btnRect.End.X} < {sidebar1280.GetGlobalRect().Position.X})");
            Check(!btnRect.Intersects(speedPanel1280.GetGlobalRect()),
                $"1280x720 large-text HudMenuButton clears MatchSpeedPanel ({btnRect} vs {speedPanel1280.GetGlobalRect()})");
            await Capture("hud-menu-large-1280x720");

            // Restore Normal text size for standard 1920x1080 checks
            TextSizePreferences.Save(UiTextSize.Normal);
            await SetWindowSize(new Vector2I(1920, 1080));

            // 2. Settings page exposes FullScreenToggle on StartScreen at 1920x1080
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
            var menu = await Scene<StartScreen>();
            ((Button)menu.FindChild("Settings", true, false)!).EmitSignal(Button.SignalName.Pressed);
            var settingsPage = (SettingsPage)menu.FindChild("SettingsPage", true, false)!;
            await Frames();
            var fsToggle = settingsPage.FindChild("FullScreenToggle", true, false) as CheckButton;
            Check(fsToggle is { Visible: true }, "Settings exposes Full Screen toggle on StartScreen");
            await Capture("after-settings-fullscreen");
            settingsPage.Close();
            await Frames();

            // 3. Mission pause labels reflect Campaign Mission context
            SkirmishLaunch.Select(new SkirmishChoice("switchyard", "easy", 2026, MissionId: "first_shift"));
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
            var msim = await Scene<SimDriver>();
            msim.Audio.SetPaused(true);
            msim.SetProcess(false);
            var hudMenuBtn = msim.FindChild("HudMenuButton", true, false) as Button;
            Check(hudMenuBtn is { Visible: true }, "Mouse-only HUD Menu button present in match");
            hudMenuBtn!.EmitSignal(Button.SignalName.Pressed);
            await Frames();
            var pause = msim.GetNode<PauseOverlay>("PauseOverlay");
            Check(pause.Visible && GetTree().Paused, "HUD Menu button opens Pause menu");
            var pauseTitle = pause.FindChildren("*", "Label", true, false).OfType<Label>().First().Text;
            var pauseChange = ((Button)pause.FindChild("ChangeMap", true, false)!).Text;
            Check(pauseTitle == "MISSION PAUSED", $"Mission pause title correct ({pauseTitle})");
            Check(pauseChange == "Mission select", $"Mission pause menu button correct ({pauseChange})");
            await Capture("after-mission-pause");
            ((Button)pause.FindChild("Resume", true, false)!).EmitSignal(Button.SignalName.Pressed);
            await Frames();
            Check(!GetTree().Paused && !pause.Visible, "Resume unpauses cleanly");

            // 4. Alt-Tab clears middle-drag, Ctrl+A blocked, Shift+A and Shift+S allowed, Minimap projects camera view corners
            SkirmishLaunch.Select(new SkirmishChoice("gridiron_basin", "normal", 2026));
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
            var gsim = await Scene<SimDriver>();
            gsim.Audio.SetPaused(true);
            var gcam = gsim.GetNode<OrthoCamera>("Camera3D");
            var gworld = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(gsim)!;
            var u1 = gworld.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));
            gsim._Process(1.0 / 20.0);
            gsim.SetSelectedUnits([u1.Id]);

            GetViewport().PushInput(new InputEventKey { Keycode = Key.A, Pressed = true, CtrlPressed = true }, true);
            await Frames();
            Check(gsim.CursorMode == CursorMode.Select, "Ctrl+A does not trigger AttackMove");

            GetViewport().PushInput(new InputEventKey { Keycode = Key.A, Pressed = true, ShiftPressed = true }, true);
            await Frames();
            Check(gsim.CursorMode == CursorMode.AttackMove, "Shift+A triggers AttackMove for queued attack-move");

            GetViewport().PushInput(new InputEventKey { Keycode = Key.S, Pressed = true, ShiftPressed = true }, true);
            await Frames();
            Check(gsim.CursorMode == CursorMode.Select, "Shift+S stops and clears AttackMove cursor mode");

            GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = true, Position = new Vector2(500, 300) }, true);
            await Frames();
            gcam._Notification((int)Node.NotificationWMWindowFocusOut);
            bool middleDragging = (bool)typeof(OrthoCamera).GetField("_isMiddleDragging", Private)!.GetValue(gcam)!;
            Check(!middleDragging, "Alt-Tab focus loss clears middle-drag state");

            var corners = new Vector3[4];
            Check(gcam.TryGetGroundViewCorners(corners), "Camera projects ground viewport corners for minimap");

            gcam.SetProcess(false);
            gcam.Size = 48f;
            typeof(OrthoCamera).GetField("_targetSize", Private)!.SetValue(gcam, 48f);
            gcam.FocusOnWorldPosition(new Vector3(36, 0, 44), setAsHome: false);
            gsim.GetNode<FogOverlay>("FogOverlay").Advance(gsim.CurrentSnapshot.Visibility!, 1f);
            await Frames(3);
            await Capture("after-gridiron-minimap-shroud");

            // 5. Deterministic match check for seed 2026 on switchyard
            SkirmishLaunch.Select(new SkirmishChoice("switchyard", "normal", 2026));
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MatchScene);
            var hsim = await Scene<SimDriver>();
            hsim.Audio.SetPaused(true);
            hsim.SetProcess(false);
            hsim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
            var hworld = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(hsim)!;
            for (int i = 0; i < 1050 && hworld.CurrentTick < 1000; i++)
                hsim._Process(1.0 / hsim.Rules.Sim.TickRateHz);
            GD.Print($"AG04_FAULTS_HASH seed=2026 tick={hworld.CurrentTick} hash={hworld.ComputeStateHash():X16}");
            Check(hworld.CurrentTick == 1000 && hworld.ComputeStateHash() == 0xE48F0E8110243367UL, "Seed 2026 tick 1000 hash matches master");

            var cur = GetTree().CurrentScene;
            GetTree().CurrentScene = null;
            cur?.QueueFree();
            await SmokeSceneCleanup.Finish(this);
            TextSizePreferences.Save(previousTextSize);
            GD.Print("AG04_FAULTS_SMOKE_OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            TextSizePreferences.Save(previousTextSize);
            GD.PushError($"AG04_FAULTS_SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
