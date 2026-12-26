using Godot;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Simulation;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;

namespace Rts.GodotApp;

/// <summary>Real menu/driver round trips; isolated user folder only. No manufactured world state.</summary>
public partial class MatchSaveMenuSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static string Slot => ProjectSettings.GlobalizePath("user://match.save");
    private static string Data => SkirmishLaunch.DataDirectory();
    private static SimWorld World(SimDriver sim) =>
        (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
    private static Button Button(Node root, string name) =>
        root.FindChild(name, true, false) as Button ?? throw new InvalidOperationException("Missing button " + name);
    private static Label Label(Node root, string name) =>
        root.FindChild(name, true, false) as Label ?? throw new InvalidOperationException("Missing label " + name);
    private static Control Dialog(Node root) =>
        root.FindChild("MatchSaveDialog", true, false) as Control ?? throw new InvalidOperationException("Missing save dialog");
    private static void Press(Node root, string name) => Button(root, name).EmitSignal(Godot.Button.SignalName.Pressed);
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task Wait(Func<bool> done, string label)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 30) throw new InvalidOperationException("Timed out: " + label);
            await Frames(1);
        }
    }
    private async Task<T> Scene<T>() where T : Node
    {
        await Wait(() => GetTree().CurrentScene is T, typeof(T).Name);
        return (T)GetTree().CurrentScene;
    }
    private async Task<StartScreen> Menu()
    {
        var menu = await Scene<StartScreen>();
        await Frames(3);
        if (File.Exists(Slot))
            await Wait(() => !Button(menu, "ContinueMatch").Disabled, "saved match inspection");
        return menu;
    }
    private async Task<SimDriver> Match()
    {
        var sim = await Scene<SimDriver>();
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
        await Frames(3);
        return sim;
    }
    private async Task Capture(string tag, Vector2I size, UiTextSize mode)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D25_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        bool disabled = GetViewport().Disable3D;
        try
        {
            GetViewport().Disable3D = false;
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, "actual image size " + tag);
            Check(image.SavePng(Path.Combine(dir, $"{tag}-{mode}-{size.X}x{size.Y}.png")) == Error.Ok, "saved image " + tag);
        }
        finally { GetViewport().Disable3D = disabled; }
    }
    private async Task Click(Button button)
    {
        button.GrabFocus();
        await Frames(3);
        Check(button.IsVisibleInTree() && !button.Disabled, "player can reach " + button.Name);
        var point = button.GetGlobalRect().GetCenter();
        Check(GetViewport().GetVisibleRect().HasPoint(point), "button center is on screen");
        GetViewport().PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
        await Frames();
        GetViewport().PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames(1);
    }
    private static void Step(SimDriver sim, int count)
    {
        for (int i = 0; i < count; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
    }
    private async Task RoundTrip(Vector2I size, UiTextSize mode)
    {
        TextSizePreferences.Save(mode);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 501));
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        var menu = await Menu();
        Check(!Button(menu, "ContinueMatch").Visible, "no saved file means no Continue");
        await Click(Button(menu, "StartMatch"));
        var sim = await Match();
        var world = World(sim);
        var own = sim.CurrentSnapshot.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
        sim.SubmitCommand(new MoveUnitsCommand(1, [own.Id], new Int2(15, 18)));
        sim.SubmitCommand(new QueueBuildCommand(1, "power_plant"));
        Step(sim, 120);
        // Exercise pending input at the exact paused tick boundary.
        sim.SubmitCommand(new QueueBuildCommand(1, "refinery"));
        sim.OpenPauseMenu();
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        ulong savedHash = world.ComputeStateHash();
        int savedTick = world.CurrentTick;
        Check(GetTree().Paused && Button(pause, "SaveAndQuit").Visible, "pause has Save and quit");
        await Capture("pause", size, mode);
        await Click(Button(pause, "SaveAndQuit"));
        menu = await Menu();
        Check(File.Exists(Slot) && !GetTree().Paused && !IsInstanceValid(sim), "real save and quit returned to menu");
        byte[] saved = File.ReadAllBytes(Slot);
        Check(Label(menu, "SavedMatchInfo").Text.Contains("Normal") &&
              Label(menu, "SavedMatchInfo").Text.Contains("elapsed"), "Continue identifies scenario, difficulty and elapsed time");
        Button(menu, "ContinueMatch").GrabFocus();
        await Frames(3);
        await Capture("continue", size, mode);

        var reference = MatchSaveSession.Restore(Slot, Data); // Independent test oracle, not the UI path.
        Check(reference.World.ComputeStateHash() == savedHash && reference.World.CurrentTick == savedTick,
            "actual live driver save restores exact boundary");

        await Click(Button(menu, "StartMatch"));
        sim = await Match();
        Check(saved.SequenceEqual(File.ReadAllBytes(Slot)), "new match leaves the saved slot unchanged");
        sim.OpenPauseMenu();
        pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        await Click(Button(pause, "SaveAndQuit"));
        Check(Dialog(pause).Visible && Button(pause, "SavePrimary").Text == "Replace saved match", "overwrite asks explicitly");
        await Capture("replace", size, mode);
        await Click(Button(pause, "SaveSecondary"));
        Check(GetTree().Paused && !Dialog(pause).Visible && saved.SequenceEqual(File.ReadAllBytes(Slot)),
            "cancel overwrite keeps both match and saved bytes");
        Press(pause, "ChangeMap");
        menu = await Menu();

        // Polling and handoff happen only in the menu's process loop. Freeze that
        // poll for the picture, not the worker, then cancel before accepting any result.
        menu.SetProcess(false);
        Press(menu, "ContinueMatch");
        Check(Dialog(menu).Visible && ((ProgressBar)menu.FindChild("RestoreProgress", true, false)!).Visible,
            "loading modal has progress and cancel");
        await Capture("loading", size, mode);
        Press(menu, "SaveSecondary");
        menu.SetProcess(true);
        await Wait(() => !Dialog(menu).Visible, "load cancellation");
        Check(ReferenceEquals(GetTree().CurrentScene, menu) && saved.SequenceEqual(File.ReadAllBytes(Slot)),
            "cancel returns to same menu without changing slot");
        await Click(Button(menu, "ContinueMatch"));
        sim = await Match();
        world = World(sim);
        while (reference.World.CurrentTick < world.CurrentTick) reference.Step();
        Check(world.ComputeStateHash() == reference.World.ComputeStateHash() && world.CurrentTick == reference.World.CurrentTick,
            "Continue hands over validated match at exact tick");
        Check(JsonSerializer.Serialize(sim.GetMatchResults()) ==
              JsonSerializer.Serialize(reference.Stats.GetReportForViewer(1)), "continued history and statistics are exact");
        Check(sim.MatchSeed == reference.Seed && sim.MatchChoice.MapId == reference.Map.Id, "continued original map and seed");
        Step(sim, 100);
        while (reference.World.CurrentTick < world.CurrentTick) reference.Step();
        Check(world.ComputeStateHash() == reference.World.ComputeStateHash(), "continued AI and pending commands stay exact after 100 ticks");
        await Capture("resumed", size, mode);

        // Save over the same slot only after confirmation, then play to a real loss.
        sim.OpenPauseMenu();
        pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        Press(pause, "SaveAndQuit");
        Press(pause, "SavePrimary");
        menu = await Menu();
        Check(!saved.SequenceEqual(File.ReadAllBytes(Slot)), "confirmed replacement writes the advanced match");
        Press(menu, "ContinueMatch");
        sim = await Match();
        foreach (var building in World(sim).Buildings.Where(b => b.OwnerId == 1).ToArray())
            sim.SubmitCommand(new SellBuildingCommand(1, building.Id));
        Step(sim, 2);
        Check(World(sim).Match.Phase == MatchPhase.Ended && World(sim).Match.WinnerPlayerId != 1,
            "continued match reaches actual defeat from legal orders");
        Check(!File.Exists(Slot), "completed continued match retires its exact slot");
        await Frames();
        Press(sim.GetNode<MatchOverlay>("MatchOverlay"), "ChangeMap");
        menu = await Menu();
        Check(!Button(menu, "ContinueMatch").Visible, "defeated save not offered again");
    }

    private async Task UnreadableAndFailedSave(Vector2I size, UiTextSize mode)
    {
        var menu = await Menu();
        File.WriteAllText(Slot, "broken fixture");
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        await Frames(3);
        menu = await Menu();
        Press(menu, "ContinueMatch");
        await Wait(() => Label(menu, "SaveMessage").Text.Contains("could not be read"), "damaged save refusal");
        Check(File.ReadAllText(Slot) == "broken fixture" && Dialog(menu).Visible, "damaged file remains unchanged");
        await Capture("damaged", size, mode);
        Press(menu, "SaveSecondary");
        Check(!Dialog(menu).Visible, "Back to menu works");
        var fixture = MatchSaveSession.Create(Data, "switchyard", "normal", 501);
        fixture.Step();
        fixture.Save(Slot);
        var bytes = JsonNode.Parse(File.ReadAllText(Slot))!.AsObject();
        var originalPayload = bytes["payload"]!.GetValue<string>();
        var payload = JsonNode.Parse(originalPayload)!.AsObject();
        payload["fingerprint"] = "OTHER_BUILD";
        string changed = payload.ToJsonString();
        bytes["payload"] = changed;
        bytes["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(changed)));
        File.WriteAllText(Slot, bytes.ToJsonString());
        byte[] otherBuild = File.ReadAllBytes(Slot);
        Press(menu, "ContinueMatch");
        await Wait(() => Label(menu, "SaveMessage").Text.Contains("earlier version"), "source revision refusal");
        Check(otherBuild.SequenceEqual(File.ReadAllBytes(Slot)), "incompatible fingerprint preserves exact file");
        Press(menu, "SaveSecondary");
        bytes["version"] = 0;
        File.WriteAllText(Slot, bytes.ToJsonString());
        byte[] old = File.ReadAllBytes(Slot);
        Press(menu, "ContinueMatch");
        await Wait(() => Label(menu, "SaveMessage").Text.Contains("earlier version"), "version refusal");
        Check(Button(menu, "SavePrimary").Text == "Start new match" && old.SequenceEqual(File.ReadAllBytes(Slot)),
            "old version refused without try anyway or deletion");
        await Capture("incompatible", size, mode);
        Press(menu, "SavePrimary");
        var sim = await Match();
        Check(old.SequenceEqual(File.ReadAllBytes(Slot)), "starting new from rejection preserves file");

        // An unwritable slot target simulated by an existing directory, only in this isolated test folder.
        File.Delete(Slot);
        Directory.CreateDirectory(Slot);
        sim.OpenPauseMenu();
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        int tick = World(sim).CurrentTick;
        Press(pause, "SaveAndQuit");
        Check(Dialog(pause).Visible && Label(pause, "SaveMessage").Text.Contains("Could not save"),
            "write failure reports the match is still open");
        await Capture("write-failed", size, mode);
        Press(pause, "SaveSecondary");
        Check(!GetTree().Paused && World(sim).CurrentTick == tick && IsInstanceValid(sim),
            "Keep playing resumes the same match without resetting");
        sim.Audio.SetPaused(true);
        Directory.Delete(Slot);
        Directory.CreateDirectory(Slot);
        sim.OpenPauseMenu();
        Press(pause, "SaveAndQuit");
        Check(Dialog(pause).Visible, "second write failure remains recoverable");
        Directory.Delete(Slot);
        Press(pause, "SavePrimary");
        await Menu();
        Check(File.Exists(Slot), "Try again saves after the write blocker is removed");
        File.Delete(Slot); // Only the isolated fixture.
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        await Frames(3);
        await Menu();
    }

    private async Task LongLoadResponsiveness()
    {
        // A real 20-minute saved mission, with no artificial sleeps inside Restore.
        var live = MatchSaveSession.Create(Data, "switchyard", "easy", 101, "first_shift");
        for (int i = 0; i < 24000; i++) live.Step();
        Check(live.World.Match.Phase == MatchPhase.InProgress, "long mission is still playable");
        live.Save(Slot);
        byte[] saved = File.ReadAllBytes(Slot);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        await Frames(3);
        var menu = await Menu();
        Press(menu, "ContinueMatch");
        var progress = (ProgressBar)menu.FindChild("RestoreProgress", true, false)!;
        int frames = 0;
        var time = System.Diagnostics.Stopwatch.StartNew();
        while (ReferenceEquals(GetTree().CurrentScene, menu) && progress.Value < 1 && time.Elapsed.TotalSeconds < 30)
        {
            frames++;
            await Frames(1);
        }
        Check(ReferenceEquals(GetTree().CurrentScene, menu) && progress.Value is >= 1 and < 100 && frames > 0,
            $"active menu drew {frames} frames before intermediate restore progress {progress.Value}%");
        GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = false }, true);
        await Wait(() => !Dialog(menu).Visible, "cancel long load by Escape");
        Check(ReferenceEquals(GetTree().CurrentScene, menu) && saved.SequenceEqual(File.ReadAllBytes(Slot)),
            "real keyboard cancellation keeps long saved match byte identical");
        File.Delete(Slot); // Only the isolated fixture.
    }

    private async Task OtherMatchPreservesSlot()
    {
        var first = MatchSaveSession.Create(Data, "switchyard", "normal", 501);
        first.Step();
        first.Save(Slot);
        byte[] original = File.ReadAllBytes(Slot);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        await Frames(3);
        var menu = await Menu();
        Press(menu, "StartMatch");
        var sim = await Match();
        foreach (var building in World(sim).Buildings.Where(b => b.OwnerId == 1).ToArray())
            sim.SubmitCommand(new SellBuildingCommand(1, building.Id));
        Step(sim, 2);
        Check(World(sim).Match.Phase == MatchPhase.Ended && original.SequenceEqual(File.ReadAllBytes(Slot)),
            "losing an unrelated fresh match preserves the saved slot");
        await Frames();
        Press(sim.GetNode<MatchOverlay>("MatchOverlay"), "ChangeMap");
        menu = await Menu();
        Press(menu, "ContinueMatch");
        sim = await Match();
        var different = MatchSaveSession.Create(Data, "switchyard", "easy", 502);
        different.Step();
        different.Save(Slot);
        byte[] newer = File.ReadAllBytes(Slot);
        foreach (var building in World(sim).Buildings.Where(b => b.OwnerId == 1).ToArray())
            sim.SubmitCommand(new SellBuildingCommand(1, building.Id));
        Step(sim, 2);
        Check(World(sim).Match.Phase == MatchPhase.Ended && newer.SequenceEqual(File.ReadAllBytes(Slot)),
            "completion never retires a different file replacing the restored slot");
        await Frames();
        Press(sim.GetNode<MatchOverlay>("MatchOverlay"), "ChangeMap");
        await Menu();
        File.Delete(Slot); // Only the isolated fixture.
    }

    private async Task MissionWin()
    {
        var live = MatchSaveSession.Create(Data, "switchyard", "easy", 101, "first_shift");
        foreach (var (id, tile) in new[] { ("power_plant", new Int2(2, 5)), ("refinery", new Int2(9, 5)), ("barracks", new Int2(5, 9)) })
        {
            live.Submit(new QueueBuildCommand(1, id));
            bool placed = false;
            for (int i = 0; i < 400; i++)
            {
                live.Step();
                var tab = ProductionQueue.TabForBuilding(live.World.Rules.GetBuilding(id));
                if (live.World.GetPlayer(1).GetQueue(tab).Active is not { IsReady: true }) continue;
                live.Submit(new PlaceBuildingCommand(1, id, tile));
                live.Step();
                placed = true;
                break;
            }
            Check(placed, "real mission construction " + id);
        }
        for (int i = 0; i < 3; i++) live.Submit(new QueueBuildCommand(1, "infantry"));
        live.Save(Slot);
        SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
        await Frames(3);
        var menu = await Menu();
        Check(Label(menu, "SavedMatchInfo").Text.Contains("First Shift"), "mission title appears in saved match info");
        Press(menu, "ContinueMatch");
        var sim = await Match();
        Check(sim.MatchChoice.MissionId == "first_shift" && sim.CurrentSnapshot.Mission is not null, "Continue starts the mission rather than skirmish");
        for (int i = 0; i < 400 && World(sim).Match.Phase != MatchPhase.Ended; i++) Step(sim, 1);
        Check(World(sim).Match.Phase == MatchPhase.Ended && World(sim).Match.WinnerPlayerId == 1,
            "saved mission reaches actual victory");
        Check(!File.Exists(Slot), "victorious saved mission is retired");
        await Frames();
        Press(sim.GetNode<MatchOverlay>("MatchOverlay"), "ChangeMap");
        menu = await Menu();
        Check(!Button(menu, "ContinueMatch").Visible, "won mission save not offered again");
    }

    private async void Run()
    {
        try
        {
            if (System.Environment.GetEnvironmentVariable("BB_D25_ISOLATED_SETTINGS") != "1" || File.Exists(Slot) || Directory.Exists(Slot))
                throw new InvalidOperationException("Use a fresh isolated user folder for the save smoke.");
            GetTree().CurrentScene = null;
            ProcessMode = ProcessModeEnum.Always;
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() == "headless") GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
                else GetWindow().Size = size;
                GetViewport().Disable3D = true;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>())
                {
                    await RoundTrip(size, mode);
                    await UnreadableAndFailedSave(size, mode);
                }
            }
            await LongLoadResponsiveness();
            await OtherMatchPreservesSlot();
            await MissionWin();
            TextSizePreferences.Save(UiTextSize.Normal);
            GetTree().CurrentScene!.QueueFree();
            await Frames(5);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D25 SAVE MENU SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D25 SAVE MENU SMOKE FAILED: " + e);
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
