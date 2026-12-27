using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class MatchEconomyStatsTests
{
    [Fact]
    public void SamplesEachCompletedTickExactlyOnceAndKeepsOpponentPrivate()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var recorder = new MatchStatsRecorder(world);
        Assert.Equal(0, recorder.GetReportForViewer(1).GetPlayer(1)!.AverageUnspentCash);
        var player = world.GetPlayer(1);
        foreach (int cash in new[] { 4000, 5000, 1000 })
        {
            player.Credits = cash;
            world.Step();
            recorder.RecordTick(world);
            recorder.RecordTick(world);
        }
        var stats = recorder.GetReportForViewer(1).GetPlayer(1)!;
        Assert.Equal(3333, stats.AverageUnspentCash);
        Assert.Equal(2, stats.HighCashTicks);
        Assert.Equal(3, stats.EconomySampleTicks);
        Assert.Equal(0, stats.LowPowerTicks);
        Assert.Null(recorder.GetReportForViewer(1).GetPlayer(2));
    }

    [Fact]
    public void UsesWideCashAccumulatorAndOnlySamplesActualShortages()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var recorder = new MatchStatsRecorder(world);
        var player = world.GetPlayer(1);
        var refinery = world.SpawnBuildingDirect(1, "refinery", new Int2(10, 5));
        int shortTicks = 0;
        for (int i = 0; i < 4; i++)
        {
            player.Credits = int.MaxValue - 100;
            if (i == 2) refinery.Damage(refinery.MaxHp);
            world.Step();
            if (player.IsLowPower) shortTicks++;
            recorder.RecordTick(world);
        }
        var stats = recorder.GetReportForViewer(1).GetPlayer(1)!;
        Assert.Equal(int.MaxValue - 100, stats.AverageUnspentCash);
        Assert.Equal(shortTicks, stats.LowPowerTicks);
        Assert.InRange(shortTicks, 1, 3);
    }

    [Theory]
    [InlineData(0, 0, 0, null)]
    [InlineData(1000, 500, 599, null)]
    [InlineData(1000, 501, 599, "You had over $3,000 unspent for most of the match; build a second Barracks or War Factory.")]
    [InlineData(1000, 800, 600, "You spent at least 30 seconds with too little power; build another Power Plant.")]
    public void AdviceUsesStrictThresholdsAndOnePriority(int samples, int high, int low, string? expected)
    {
        var stats = new PlayerMatchStats(1, 0, 0, 0, 0, 0, 0, 0, low, high, samples);
        Assert.Equal(expected, MatchEconomyAdvice.For(stats, 20));
    }

    [Fact]
    public void EconomyStopsAtTerminalTick()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var other = world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var recorder = new MatchStatsRecorder(world);
        world.Step();
        recorder.RecordTick(world);
        other.Damage(other.MaxHp);
        world.Step();
        recorder.RecordTick(world);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        var terminal = recorder.GetReportForViewer(1).GetPlayer(1)!;
        Assert.Equal(2, terminal.EconomySampleTicks);
        world.GetPlayer(1).Credits = 10;
        world.Step();
        recorder.RecordTick(world);
        Assert.Equal(terminal, recorder.GetReportForViewer(1).GetPlayer(1)!);
    }
}
