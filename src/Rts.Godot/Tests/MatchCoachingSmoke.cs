using Godot;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Simulation;
using System.Globalization;

namespace Rts.GodotApp;

/// <summary>Real result UI and isolated best-time file; no production-world edits.</summary>
public partial class MatchCoachingSmoke : Node
{
    private static string Data => SkirmishLaunch.DataDirectory();
    private static string BestPath => ProjectSettings.GlobalizePath("user://best-match-times.json");
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }

    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int count = 3)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static Label LabelAt(Node root, string name) =>
        root.FindChild(name, true, false) as Label ?? throw new InvalidOperationException("Missing " + name);

    private static Button ButtonAt(Node root, string name) =>
        root.FindChild(name, true, false) as Button ?? throw new InvalidOperationException("Missing " + name);

    private static string TimeText(int ticks, int rate) => $"{ticks / rate / 60:D2}:{ticks / rate % 60:D2}";

    private void FileCases()
    {
        string path = ProjectSettings.GlobalizePath("user://best-test.json");
        var normal = new SkirmishChoice("proving_ground", "normal");
        var brutal = normal with { Difficulty = "brutal" };
        var otherMap = normal with { MapId = "switchyard" };
        var mission = normal with { MissionId = "first_shift" };
        File.WriteAllText(path, "{damaged");
        byte[] corrupt = File.ReadAllBytes(path);
        Check(BestMatchTimes.Observe(normal, 500, false, path).Ticks is null &&
            corrupt.SequenceEqual(File.ReadAllBytes(path)), "damaged file ignored without rewriting on read");
        var first = BestMatchTimes.Observe(normal, 500, true, path);
        Check(first.Ticks == 500 && !first.NewBest, "first live win sets initial record");
        byte[] initial = File.ReadAllBytes(path);
        Check(BestMatchTimes.Observe(normal, 100, false, path).Ticks == 500 &&
            BestMatchTimes.Observe(normal, 500, true, path).Ticks == 500 &&
            BestMatchTimes.Observe(normal, 501, true, path).Ticks == 500 &&
            initial.SequenceEqual(File.ReadAllBytes(path)), "loss, view, equal and slower time do not write");
        var better = BestMatchTimes.Observe(normal, 499, true, path);
        Check(better.Ticks == 499 && better.NewBest, "strictly faster live win records and celebrates");
        Check(BestMatchTimes.Observe(brutal, 1, false, path).Ticks is null &&
              BestMatchTimes.Observe(otherMap, 1, false, path).Ticks is null &&
              BestMatchTimes.Observe(mission, 1, false, path).Ticks is null, "distinct map level and mission keys");
        BestMatchTimes.Observe(brutal, 800, true, path);
        BestMatchTimes.Observe(otherMap, 900, true, path);
        BestMatchTimes.Observe(mission, 300, true, path);
        Check(BestMatchTimes.Observe(normal, 1, false, path).Ticks == 499 &&
              BestMatchTimes.Observe(brutal, 1, false, path).Ticks == 800 &&
              BestMatchTimes.Observe(otherMap, 1, false, path).Ticks == 900 &&
              BestMatchTimes.Observe(mission, 1, false, path).Ticks == 300, "all records independently retained");
        File.WriteAllText(path, "{\"skirmish:proving_ground:normal\":-1}");
        Check(BestMatchTimes.Observe(normal, 1, false, path).Ticks is null, "invalid negative time ignored");
    }

    private static MatchSaveSession PreparedMission()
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
            Check(placed, "legal mission construction " + id);
        }
        for (int i = 0; i < 3; i++) live.Submit(new QueueBuildCommand(1, "infantry"));
        return live;
    }

    private async Task Capture(string tag, Vector2I size, UiTextSize mode)
    {
        string? dir = System.Environment.GetEnvironmentVariable("BB_D37_SCREENSHOTS");
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        GetViewport().Disable3D = false;
        try
        {
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, "physical " + tag);
            Check(image.SavePng(Path.Combine(dir, $"{tag}-{mode}-{size.X}x{size.Y}.png")) == Error.Ok, "captured " + tag);
        }
        finally { GetViewport().Disable3D = true; }
    }

    private async Task VerifyResult(Vector2I size, UiTextSize mode, bool win, bool missionLoss = false)
    {
        var choice = win ? new SkirmishChoice("switchyard", "easy", 101, "first_shift") : missionLoss
            ? new SkirmishChoice("switchyard", "normal", 2026, "grid_defense")
            : new SkirmishChoice("proving_ground", "normal", 2026);
        // Give every win fixture the same slower existing best. The observed
        // improvement is still earned by the actual match, not a fake result.
        if (File.Exists(BestPath)) File.Delete(BestPath);
        BestMatchTimes.Observe(choice, 99999, true);
        byte[] before = File.ReadAllBytes(BestPath);
        if (win) SkirmishLaunch.SelectRestored(PreparedMission());
        else SkirmishLaunch.Select(choice);
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        try
        {
            if (!win)
            {
                for (int i = 0; i < 40; i++) sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
                foreach (var b in sim.CurrentSnapshot.Buildings.Where(b => b.OwnerId == 1 &&
                    (!missionLoss || b.DefId is "conyard" or "power_plant")).ToArray())
                    sim.SubmitCommand(new SellBuildingCommand(1, b.Id));
            }
            for (int i = 0; i < 600 && sim.CurrentSnapshot.Match.Phase != MatchPhase.Ended; i++)
                sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
            await Frames(5);
            var snap = sim.CurrentSnapshot;
            Check(snap.Match.Phase == MatchPhase.Ended && (snap.Match.WinnerPlayerId == 1) == win, "genuine terminal outcome");
            var overlay = sim.GetNode<MatchOverlay>("MatchOverlay");
            var stats = sim.GetMatchResults().GetPlayer(1)!;
            var economy = LabelAt(overlay, "MatchEconomy");
            var advice = LabelAt(overlay, "MatchAdvice");
            var duration = LabelAt(overlay, "MatchDuration");
            int rate = sim.Rules.Sim.TickRateHz;
            Check(overlay.Visible && economy.Text.Contains(stats.AverageUnspentCash.ToString("N0", CultureInfo.InvariantCulture)) &&
                economy.Text.Contains(TimeText(stats.LowPowerTicks, rate)), "displayed economy equals live recorder");
            Check(advice.Visible == (MatchEconomyAdvice.For(stats, rate) is not null) &&
                advice.Text == (MatchEconomyAdvice.For(stats, rate) ?? ""), "exact one-line coaching rule");
            Check(duration.Text.Contains(win ? "New best time" : "Best ") &&
                (win ? !before.SequenceEqual(File.ReadAllBytes(BestPath)) :
                        before.SequenceEqual(File.ReadAllBytes(BestPath))), "only live winning result improves record");
            byte[] after = File.ReadAllBytes(BestPath);
            for (int i = 0; i < 5; i++) overlay._Process(0);
            Check(after.SequenceEqual(File.ReadAllBytes(BestPath)), "repeated result population does not rewrite record");
            var watch = ButtonAt(overlay, "WatchReplay");
            var primary = ButtonAt(overlay, win ? "NextMission" : "PlayAgain");
            var reason = LabelAt(overlay, "MissionLossReason");
            var tip = LabelAt(overlay, "MissionLossTip");
            if (missionLoss)
                Check(reason.Visible && tip.Visible && primary.Text == "Retry mission", "actual mission-loss reason, long hint and Retry retained");
            await Frames(4);
            // Fixed frame is identical in headless layout; actual pixels are
            // additionally asserted by the rendered CI invocation.
            {
                var frame = (ScrollContainer)overlay.FindChild("PageScrollFrame", true, false)!;
                var rect = frame.GetGlobalRect();
                GD.Print($"LAYOUT {size} {mode} win={win} missionLoss={missionLoss} frame={rect} primary={primary.GetGlobalRect()} bar={frame.GetVScrollBar().MaxValue}/{frame.GetVScrollBar().Page}");
                foreach (var control in new Control[] { duration, economy, watch, primary, advice, reason, tip }.Where(c => c.Visible))
                    Check(rect.Encloses(control.GetGlobalRect().Grow(-.5f)), "fits result without scrolling: " + control.Name);
                Check(frame.GetVScrollBar().MaxValue <= frame.GetVScrollBar().Page + 1,
                    "result contents fit scroll frame");
            }
            await Capture(win ? "coaching-win" : missionLoss ? "coaching-mission-loss" : "coaching-loss", size, mode);
        }
        finally
        {
            sim.QueueFree();
            await Frames(5);
        }
    }

    private const string ConcessionFixture = """
        {"id":"concession_fixture","name":"Concession fixture","description":"Isolated test map","width":96,"height":96,
        "starts":[{"playerId":1,"conyard":[4,4],"placements":[
        {"kind":"unit","id":"heavy_tank","tile":[19,20]},{"kind":"unit","id":"heavy_tank","tile":[19,21]},
        {"kind":"unit","id":"heavy_tank","tile":[19,22]},{"kind":"unit","id":"heavy_tank","tile":[19,23]},
        {"kind":"unit","id":"heavy_tank","tile":[18,20]},{"kind":"unit","id":"heavy_tank","tile":[18,21]}]},
        {"playerId":2,"conyard":[22,20],"placements":[{"kind":"building","id":"power_plant","tile":[89,89]}]}],
        "ore":[],"blocked":[],"opaque":[]}
        """;

    private async Task ClickOffer(Button button)
    {
        Check(button.IsVisibleInTree() && GetViewport().GetVisibleRect().Encloses(button.GetGlobalRect().Grow(-.5f)),
            "offer button reachable: " + button.Name);
        await ClickPoint(button.GetGlobalRect().GetCenter());
    }

    private async Task ClickPoint(Vector2 p)
    {
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p }, true);
        await Frames(2);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, Pressed = true,
            ButtonIndex = MouseButton.Left }, true);
        await Frames(1);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, Pressed = false,
            ButtonIndex = MouseButton.Left }, true);
        await Frames(2);
    }

    private async Task VerifyConcession(Vector2I size, UiTextSize mode, bool accept)
    {
        string dir = Path.Combine(Path.GetTempPath(), "bb-d32-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "maps"));
        SimDriver? sim = null;
        try
        {
            foreach (var file in new[] { "rules.json", "ai.json" })
                File.Copy(Path.Combine(Data,file), Path.Combine(dir,file));
            File.WriteAllText(Path.Combine(dir,"maps","concession_fixture.json"), ConcessionFixture);
            var session = MatchSaveSession.Create(dir, "concession_fixture", "easy", 606);
            session.Submit(new AttackMoveCommand(1, session.World.Units.Where(u=>u.OwnerId==1).Select(u=>u.Id).ToArray(), new Int2(21,20)));
            for(int i=0;i<2400 && !session.ConcessionOffered;i++) session.Step();
            Check(session.ConcessionOffered, "actual legal yard attack produced a surrender offer");
            SkirmishLaunch.SelectRestored(session);
            sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
            GetTree().Root.AddChild(sim);
            sim.SetProcess(false);
            sim.Audio.SetPaused(true);
            var offer = sim.GetNode<ConcessionOfferOverlay>("ConcessionOfferOverlay");
            offer.SetProcess(false);
            offer._Process(0);
            await Frames(5);
            Check(offer.Visible, "live offer visible");
            var yes = ButtonAt(offer, "AcceptConcession");
            var no = ButtonAt(offer, "DeclineConcession");
            var panel = (PanelContainer)offer.FindChild("ConcessionPanel", true, false)!;
            sim.SetMatchSpeed(MatchSpeed.Double, remember: false);
            await Frames(3);
            ulong before = session.World.ComputeStateHash();
            await ClickPoint(GetViewport().GetVisibleRect().GetCenter());
            Check(session.ConcessionOffered && session.World.Match.Phase == MatchPhase.InProgress,
                "midfield click cannot accept surrender");
            int pendingBefore = session.World.CommandQueue.Count;
            await ClickOffer(yes);
            Check(session.World.Match.Phase == MatchPhase.InProgress && session.ConcessionOffered &&
                session.World.CommandQueue.Count == pendingBefore,
                "midfield and first-second accept click cannot end the match");
            await ClickOffer(no);
            Check(session.ConcessionOffered, "first-second decline click cannot dismiss the offer");
            Check(yes.Disabled && no.Disabled && yes.FocusMode == Control.FocusModeEnum.None && no.FocusMode == Control.FocusModeEnum.None,
                "both buttons disabled initially and never take keyboard focus");
            var rect = panel.GetGlobalRect();
            var topHud = sim.GetNode<CanvasLayer>("MatchSpeedOverlay");
            foreach (string name in new[]{"MatchClockPanel","MatchSpeedPanel","HudMenuButton"})
            {
                var hud = (Control)topHud.FindChild(name,true,false)!;
                Check(rect.Position.Y >= hud.GetGlobalRect().End.Y && !rect.Intersects(hud.GetGlobalRect()),
                    "offer is clear underneath " + name);
            }
            Check(GetViewport().GetVisibleRect().Encloses(rect) && rect.End.Y < GetViewport().GetVisibleRect().GetCenter().Y,
                "offer is fully visible in the top half, clear of midfield");
            offer._Process(.99);
            await ClickOffer(yes);
            Check(session.ConcessionOffered && session.World.CommandQueue.Count == pendingBefore,
                "accept remains disabled at 990 ms");
            // A press begun before the guard expires must not become an
            // acceptance just because its release happens after enabling.
            var held = yes.GetGlobalRect().GetCenter();
            GetViewport().PushInput(new InputEventMouseButton { Position = held, GlobalPosition = held, Pressed = true,
                ButtonIndex = MouseButton.Left }, true);
            await Frames(1);
            offer._Process(.02);
            Check(!yes.Disabled && !no.Disabled, "both buttons available after one second");
            GetViewport().PushInput(new InputEventMouseButton { Position = held, GlobalPosition = held, Pressed = false,
                ButtonIndex = MouseButton.Left }, true);
            await Frames(2);
            Check(session.ConcessionOffered && session.World.CommandQueue.Count == pendingBefore,
                "press begun during the guard cannot accept on late release");
            if (accept) await Capture("concession-offer", size, mode);
            sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
            await ClickOffer(ButtonAt(offer, accept ? "AcceptConcession" : "DeclineConcession"));
            Check(!offer.Visible && session.World.ComputeStateHash() == before, "offer choice does not mutate completed tick");
            if (!accept)
            {
                Check(session.World.CommandQueue.Count == 0, "decline records nothing");
                session.Submit(new AttackMoveCommand(1, session.World.Units.Where(u=>u.OwnerId==1).Select(u=>u.Id).ToArray(), new Int2(88,88)));
                for(int i=0;i<6000 && session.World.Match.Phase != MatchPhase.Ended;i++) session.Step();
                Check(session.World.Match.WinnerPlayerId == 1 && session.World.Match.ConcededPlayerId is null,
                    "decline continues to the real last building without another offer");
                return;
            }
            sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
            await Frames(5);
            Check(sim.CurrentSnapshot.Match.WinnerPlayerId == 1 && sim.CurrentSnapshot.Match.ConcededPlayerId == 2,
                "accepted command produces actual victory in the next tick");
            var result = sim.GetNode<MatchOverlay>("MatchOverlay");
            var reason = LabelAt(result, "ConcessionReason");
            Check(result.Visible && reason.Visible && reason.Text == "The opponent surrendered.", "normal victory with one reason line");
            var frame = (ScrollContainer)result.FindChild("PageScrollFrame", true, false)!;
            Check(frame.GetGlobalRect().Encloses(reason.GetGlobalRect().Grow(-.5f)), "reason fits result");
            await Capture("concession-victory", size, mode);
            var playback = session.WatchCompletedMatch();
            while (playback.Step()) {}
            Check(playback.World.ComputeStateHash() == session.World.ComputeStateHash(), "watch reproduces accepted outcome");
        }
        finally
        {
            if (sim is not null) { sim.QueueFree(); await Frames(5); }
            Directory.Delete(dir, true);
        }
    }

    private async void Run()
    {
        try
        {
            if (System.Environment.GetEnvironmentVariable("BB_D37_ISOLATED_SETTINGS") != "1" || File.Exists(BestPath))
                throw new InvalidOperationException("Use fresh isolated user data.");
            ProcessMode = ProcessModeEnum.Always;
            FileCases();
            foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080) })
            {
                if (DisplayServer.GetName() != "headless") GetWindow().Size = size;
                GetViewport().Disable3D = true;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>())
                {
                    TextSizePreferences.Save(mode);
                    await VerifyResult(size, mode, win: false);
                    await VerifyResult(size, mode, win: true);
                    await VerifyResult(size, mode, win: false, missionLoss: true);
                    await VerifyConcession(size, mode, accept: true);
                    if (size.X == 1280 && mode == UiTextSize.Normal)
                        await VerifyConcession(size, mode, accept: false);
                }
            }
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D37 MATCH COACHING SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError("BB-D37 MATCH COACHING SMOKE FAILED: " + e);
            GetTree().Quit(1);
        }
    }
}
