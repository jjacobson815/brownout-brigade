using Godot;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Runs the real command-line launch and fixed-tick adapter, two fresh processes compared by CI.</summary>
public partial class SeedSmoke : Node
{
    public override void _Ready() => CallDeferred(nameof(Run));

    private async void Run()
    {
        try
        {
            var choice = SkirmishLaunch.ParseArguments(OS.GetCmdlineUserArgs()) ??
                throw new ArgumentException("Explicit map and seed required");
            if (choice.Seed is null) throw new ArgumentException("Explicit seed required");
            GetTree().CurrentScene = null;
            SkirmishLaunch.ChangeScene(GetTree(), SkirmishLaunch.MenuScene);
            for (int i = 0; i < 120 && GetTree().CurrentScene is not SimDriver; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var sim = GetTree().CurrentScene as SimDriver ?? throw new InvalidOperationException("CLI did not enter match");
            if (sim.MatchChoice != choice || sim.MatchSeed != choice.Seed)
                throw new InvalidOperationException("CLI seed or choice not applied");
            if (OS.GetCmdlineUserArgs().Contains("--bb-d11-hints-off"))
            {
                sim.SetHintsEnabled(false);
                if (sim.HintsEnabled || sim.CurrentHint is not null || HintPreferences.Load()) throw new InvalidOperationException("Hints off did not persist");
            }
            else if (OS.GetCmdlineUserArgs().Contains("--bb-d11-hints-on"))
            {
                sim.SetHintsEnabled(true);
                if (!sim.HintsEnabled || !HintPreferences.Load()) throw new InvalidOperationException("Hints on did not persist");
            }
            sim.SetProcess(false);
            sim.SetMatchSpeed(MatchSpeed.Normal, remember: false);
            var world = (SimWorld)typeof(SimDriver).GetField("_world", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sim)!;
            for (int i = 0; i < 1100 && world.CurrentTick < 1000; i++)
                sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
            if (world.CurrentTick != 1000) throw new InvalidOperationException("Did not reach exactly 1,000 ticks");
            GD.Print($"BB-D09 SEED OK seed={sim.MatchSeed} tick={world.CurrentTick} hash={world.ComputeStateHash():X16}");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D09 SEED FAILED: {e}");
            GetTree().Quit(1);
        }
    }
}
