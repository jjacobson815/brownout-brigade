using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Regression smoke test for AG04 UX/control fixes.</summary>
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

    private async Task Capture(string name)
    {
        string? dir = System.Environment.GetEnvironmentVariable("AG04_FAULTS_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(dir) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(dir);
        await Frames(2);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var img = GetViewport().GetTexture().GetImage();
        img.SavePng(Path.Combine(dir, $"{name}.png"));
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            GetTree().CurrentScene = null;
            if (DisplayServer.GetName() != "headless")
            {
                GetWindow().Size = new Vector2I(1920, 1080);
                await Frames(3);
            }

            // 1. Settings page exposes FullScreenToggle on StartScreen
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

            // 2. Mission pause and victory labels reflect Campaign Mission context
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

            // 3. Alt-Tab clears middle-drag, Ctrl+A does not trigger AttackMove, Minimap projects camera view corners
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

            // Deterministic match check for seed 2026 on switchyard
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
            GD.Print("AG04_FAULTS_SMOKE_OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"AG04_FAULTS_SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
