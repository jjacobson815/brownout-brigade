using Godot;
using System.Reflection;
using Rts.Core.Missions;
using Rts.Core.Simulation;
using Rts.Core.Rules;

namespace Rts.GodotApp;

/// <summary>Real campaign worlds and actual results overlay, one deterministic loss per fail condition.</summary>
public partial class MissionLossSmoke : Node
{
    public override void _Ready() => CallDeferred(nameof(Run));

    private async Task Frames(int count = 2)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    // Fixed-fps smoke frames can run much faster than the real-time audio
    // mixer. After scene teardown the stopped voices still have native playback
    // references until the mixer has processed the stop. Let it drain in wall
    // time before opening another fixture or quitting; no game delay or change.
    internal static async Task DrainStoppedAudio(Node owner)
    {
        ulong until = Time.GetTicksMsec() + 200;
        do
        {
            await owner.ToSignal(owner.GetTree(), SceneTree.SignalName.ProcessFrame);
        } while (Time.GetTicksMsec() < until);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Test fixture only: force a real condition without changing Core's visibility or rules.
    private static void Destroy(object entity) => entity.GetType().GetProperty("Hp")!.SetValue(entity, 0);

    private static void TriggerLoss(SimWorld world, MissionGoalDefinition? goal)
    {
        var condition = goal?.Condition;
        switch (condition?.Kind)
        {
            case MissionConditionKind.BuildingDestroyed:
                int id = world.ActiveMission!.GetTaggedBuildingId(condition.BuildingTag!)!.Value;
                var building = world.GetBuilding(id)!;
                Destroy(building);
                break;
            case MissionConditionKind.UnitsLeft:
                var units = world.Units.Where(u => u.OwnerId == condition.PlayerId &&
                    (condition.DefId is null || u.DefId == condition.DefId)).ToArray();
                int remove = units.Length - (condition.MaxCount ?? 0);
                Check(remove > 0, "units-left fixture has enough units to lose");
                foreach (var unit in units.Take(remove)) Destroy(unit);
                break;
            case MissionConditionKind.LowPower:
                foreach (var plant in world.Buildings.Where(b => b.OwnerId == condition.PlayerId && b.DefId == "power_plant").ToArray())
                    Destroy(plant);
                break;
            case MissionConditionKind.BuildingsLeft:
            case null: // Mission 12 uses the standard all-buildings defeat rule.
                foreach (var b in world.Buildings.Where(b => b.OwnerId == 1).ToArray())
                    Destroy(b);
                break;
            default:
                throw new InvalidOperationException("Unexpected mission fail condition: " + condition.Kind);
        }
    }

    private async Task Capture(string name)
    {
        string? folder = System.Environment.GetEnvironmentVariable("BB_D95_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(folder) || DisplayServer.GetName() == "headless") return;
        Directory.CreateDirectory(folder);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        Check(image.GetWidth() == 1280 && image.GetHeight() == 720, "actual render 1280x720");
        Check(image.SavePng(Path.Combine(folder, name + ".png")) == Error.Ok, "screenshot saved");
    }

    private async void Run()
    {
        int passed = 0, failed = 0;
        try
        {
            if (DisplayServer.GetName() != "headless") GetWindow().Size = new Vector2I(1280, 720);
            string data = SkirmishLaunch.DataDirectory();
            var rules = RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
            var maps = SkirmishLaunch.LoadMaps(data, rules);
            var missions = SkirmishLaunch.LoadMissions(data, rules, maps);
            Check(missions.Length == 12, "all 12 missions present");
            var main = GD.Load<PackedScene>(SkirmishLaunch.MatchScene);
            foreach (var mission in missions)
            {
                var scenarios = mission.Goals.Where(g => g.Role == MissionGoalRole.Fail).Cast<MissionGoalDefinition?>().ToList();
                if (scenarios.Count == 0) scenarios.Add(null);
                foreach (var goal in scenarios)
                {
                    string name = mission.Id + "-" + (goal?.Id ?? "standard_defeat");
                    SimDriver? sim = null;
                    try
                    {
                        SkirmishLaunch.Select(new SkirmishChoice(mission.MapId, mission.Difficulty, 95001, mission.Id));
                        sim = main.Instantiate<SimDriver>();
                        GetTree().Root.AddChild(sim);
                        sim.SetProcess(false);
                        var world = (SimWorld)typeof(SimDriver).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sim)!;
                        TriggerLoss(world, goal);
                        for (int i = 0; i < 300 && sim.CurrentSnapshot.Match.Phase != MatchPhase.Ended; i++)
                            sim._Process(1.0 / rules.Sim.TickRateHz);
                        var snap = sim.CurrentSnapshot;
                        Check(snap.Match.Phase == MatchPhase.Ended && snap.Match.WinnerPlayerId == 2, "actual enemy win");
                        if (goal != null)
                            Check(snap.Mission!.Goals.Any(g => g.Id == goal.Id && g.Status == MissionGoalStatus.Failed), "target actual failed goal");
                        var overlay = sim.GetNode<MatchOverlay>("MatchOverlay");
                        overlay._Process(0);
                        await Frames(3);
                        Check(overlay.Visible, "actual result overlay visible");
                        var reason = overlay.FindChild("MissionLossReason", true, false) as Label;
                        var tip = overlay.FindChild("MissionLossTip", true, false) as Label;
                        var retry = overlay.FindChild("PlayAgain", true, false) as Button;
                        Check(reason is { Visible: true }, "loss reason present");
                        var failedGoals = snap.Mission!.Goals.Where(g => g.Role == MissionGoalRole.Fail && g.Status == MissionGoalStatus.Failed).ToArray();
                        foreach (var failedGoal in failedGoals)
                            Check(reason!.Text.Contains(failedGoal.Description, StringComparison.Ordinal), "actual failed goal described");
                        foreach (var pendingGoal in snap.Mission.Goals.Where(g => g.Role == MissionGoalRole.Fail && g.Status != MissionGoalStatus.Failed))
                            Check(!reason!.Text.Contains(pendingGoal.Description, StringComparison.Ordinal), "pending fail goal not blamed");
                        if (goal is null) Check(reason!.Text.Contains("All of your buildings were lost", StringComparison.Ordinal), "standard defeat reason");
                        Check(tip is { Visible: true } && tip.Text.Contains(mission.Hint, StringComparison.Ordinal), "mission's own hint");
                        Check(retry is { Visible: true, Text: "Retry mission" } && retry.HasFocus(), "Retry is first focused action");
                        var first = retry!.GetParent().GetChildren().OfType<Button>().First(b => b.Visible);
                        Check(first == retry, "Retry first visible button");
                        if (DisplayServer.GetName() != "headless")
                        {
                            var rect = GetViewport().GetVisibleRect();
                            Check(rect.Encloses(reason!.GetGlobalRect()) && rect.Encloses(tip!.GetGlobalRect()) && rect.Encloses(retry.GetGlobalRect()), "loss text and retry fit 1280x720");
                        }
                        await Capture(name);
                        GD.Print($"D95 PASS {name}: {reason!.Text.Replace('\n', ' ')}");
                        passed++;
                    }
                    catch (Exception e)
                    {
                        GD.PrintErr($"D95 FAIL {name}: {e.Message}");
                        failed++;
                    }
                    finally
                    {
                        if (sim != null)
                        {
                            GetTree().Root.RemoveChild(sim);
                            sim.QueueFree();
                            await Frames(2);
                            await DrainStoppedAudio(this);
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            GD.PrintErr($"D95 FATAL {e}");
            failed++;
        }
        GD.Print($"D95 mission loss smoke: {passed} passed, {failed} failed");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }
}
