using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class MatchStatsRecorderTests
{
    [Fact]
    public void RecorderOnVsOff_ProducesIdenticalStateHashOnEveryTick()
    {
        var rules = TestRules.Load();
        var normalProfile = SkirmishAiBaseTests.LoadAiDb().GetProfile("normal");
        const ulong seed = 424242UL;

        var worldOff = CreateSkirmishWorld(rules, seed);
        var worldOn = CreateSkirmishWorld(rules, seed);
        var recorder = new MatchStatsRecorder(worldOn);

        var aiOff1 = new SkirmishAiController(1, rules, normalProfile, seed: seed + 10);
        var aiOff2 = new SkirmishAiController(2, rules, normalProfile, seed: seed + 20);
        var aiOn1 = new SkirmishAiController(1, rules, normalProfile, seed: seed + 10);
        var aiOn2 = new SkirmishAiController(2, rules, normalProfile, seed: seed + 20);

        for (int tick = 0; tick < 600; tick++)
        {
            if (worldOff.Match.Phase != MatchPhase.Ended)
            {
                aiOff1.Think(worldOff);
                aiOff2.Think(worldOff);
            }
            worldOff.Step();

            if (worldOn.Match.Phase != MatchPhase.Ended)
            {
                aiOn1.Think(worldOn);
                aiOn2.Think(worldOn);
            }
            worldOn.Step();
            recorder.RecordTick(worldOn);

            Assert.Equal(worldOff.ComputeStateHash(), worldOn.ComputeStateHash());
        }

        Assert.Equal(worldOff.Match.Phase, worldOn.Match.Phase);
        Assert.Equal(worldOff.Match.WinnerPlayerId, worldOn.Match.WinnerPlayerId);
    }

    [Fact]
    public void HidesOpponentStatsAndBiggestFightUntilMatchEnds()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(36, 40));
        var enemyPlant = world.SpawnBuildingDirect(2, "power_plant", new Int2(43, 40));

        var recorder = new MatchStatsRecorder(world);

        // Mid-match: Player 1 viewer must NOT see Player 2 numbers or BiggestFight.
        world.Step();
        recorder.RecordTick(world);
        var midReport = recorder.GetReportForViewer(1);
        Assert.False(midReport.MatchEnded);
        Assert.Single(midReport.Players);
        Assert.Equal(1, midReport.Players[0].PlayerId);
        Assert.Null(midReport.GetPlayer(2));
        Assert.Null(midReport.BiggestFight);

        // Finish match by destroying Player 2's only building.
        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], enemyPlant.Id));
        for (int i = 0; i < 2000 && world.Match.Phase == MatchPhase.InProgress; i++)
        {
            world.Step();
            recorder.RecordTick(world);
        }

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        var finalReport = recorder.GetReportForViewer(1);
        Assert.True(finalReport.MatchEnded);
        Assert.Equal(2, finalReport.Players.Count);
        Assert.NotNull(finalReport.GetPlayer(1));
        Assert.NotNull(finalReport.GetPlayer(2));
        Assert.Equal(1, finalReport.GetPlayer(2)!.BuildingsLost);
        Assert.NotNull(finalReport.BiggestFight);
        Assert.Equal(1, finalReport.BiggestFight!.TotalLosses);
    }

    [Fact]
    public void CountsUnitsAndBuildingsBuiltAndLost_ExcludesSoldBuildings()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Yard = world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));

        var recorder = new MatchStatsRecorder(world);

        // Spawn new entities after recorder initialization -> counted as built.
        var p1Plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(10, 5));
        var p1SoldPlant = world.SpawnBuildingDirect(1, "power_plant", new Int2(13, 5));
        var p1Tank = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(45, 45));

        world.Step();
        recorder.RecordTick(world);

        // Sell one building -> must NOT increment BuildingsLost.
        world.EnqueueCommand(new SellBuildingCommand(1, p1SoldPlant.Id));
        world.Step();
        recorder.RecordTick(world);

        // Destroy one building and one unit per side.
        p1Plant.Damage(p1Plant.MaxHp);
        p1Tank.Damage(p1Tank.MaxHp);
        p2Tank.Damage(p2Tank.MaxHp);
        world.Step();
        recorder.RecordTick(world);

        Assert.Null(recorder.GetReportForViewer(1).GetPlayer(2));
        EndMatchByDestroying(world, recorder, p2Yard);

        var report = recorder.GetReportForViewer(1);
        var p1 = report.GetPlayer(1)!;
        var p2 = report.GetPlayer(2)!;

        Assert.Equal(2, p1.BuildingsBuilt);
        Assert.Equal(1, p1.BuildingsLost); // sold building excluded
        Assert.Equal(1, p1.UnitsBuilt);
        Assert.Equal(1, p1.UnitsLost);

        Assert.Equal(0, p2.BuildingsBuilt);
        Assert.Equal(1, p2.BuildingsLost); // the construction yard that ended the match
        Assert.Equal(1, p2.UnitsBuilt);
        Assert.Equal(1, p2.UnitsLost);
    }

    [Fact]
    public void CountsOreGatheredWhenHarvesterUnloads()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules);
        int startCredits = world.GetPlayer(1).Credits;
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "refinery", new Int2(10, 10));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        world.Map.SetOre(new Int2(14, 12), 500);
        world.Map.SetOre(new Int2(15, 12), 500);

        var recorder = new MatchStatsRecorder(world);

        for (int i = 0; i < 800; i++)
        {
            world.Step();
            recorder.RecordTick(world);
        }

        var p1 = recorder.GetReportForViewer(1).GetPlayer(1)!;
        Assert.True(p1.OreUnitsGathered > 0, "Expected harvester to gather and unload ore.");
        Assert.Equal(p1.OreUnitsGathered * rules.Ore.CreditsPerUnit, p1.OreCreditsGathered);
        Assert.Equal(world.GetPlayer(1).Credits - startCredits, p1.OreCreditsGathered);
    }

    [Fact]
    public void BiggestFight_PicksLargestClusterDeterministically()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Yard = world.SpawnBuildingDirect(2, "conyard", new Int2(55, 55));

        var recorder = new MatchStatsRecorder(world);

        // Small skirmish at (20, 20): 1 loss
        var smallA = world.SpawnUnitDirect(1, "light_tank", new Int2(20, 20));
        world.Step();
        recorder.RecordTick(world);
        smallA.Damage(smallA.MaxHp);
        world.Step();
        recorder.RecordTick(world);

        // Advance past FightWindowTicks so the next clash is a separate fight
        for (int i = 0; i < MatchStatsRecorder.FightWindowTicks + 10; i++)
        {
            world.Step();
            recorder.RecordTick(world);
        }

        // Big battle at (35, 35): 3 losses
        var big1 = world.SpawnUnitDirect(1, "light_tank", new Int2(35, 35));
        var big2 = world.SpawnUnitDirect(2, "light_tank", new Int2(36, 35));
        var big3 = world.SpawnUnitDirect(2, "light_tank", new Int2(35, 36));
        world.Step();
        recorder.RecordTick(world);

        big1.Damage(big1.MaxHp);
        big2.Damage(big2.MaxHp);
        big3.Damage(big3.MaxHp);
        world.Step();
        recorder.RecordTick(world);

        Assert.Null(recorder.GetReportForViewer(1).BiggestFight);
        EndMatchByDestroying(world, recorder, p2Yard);

        var fight = recorder.GetReportForViewer(1).BiggestFight;
        Assert.NotNull(fight);
        Assert.Equal(3, fight!.TotalLosses);
        Assert.Equal(1, fight.LossesByPlayer[1]);
        Assert.Equal(2, fight.LossesByPlayer[2]);
        // The place is the tile of the first loss recorded. All three fell on the same tick, side by side.
        Assert.InRange(fight.LocationTile.X, 35, 36);
        Assert.InRange(fight.LocationTile.Y, 35, 36);
    }

    [Fact]
    public void ReportFollowsTheRecordedTick_NotAnEndingTheRecorderHasNotSeen()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var p2Yard = world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var recorder = new MatchStatsRecorder(world);

        p2Yard.Damage(p2Yard.MaxHp);
        world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.False(recorder.GetReportForViewer(1).MatchEnded);
        Assert.Null(recorder.GetReportForViewer(1).GetPlayer(2));

        recorder.RecordTick(world);
        Assert.True(recorder.GetReportForViewer(1).MatchEnded);
        Assert.Equal(1, recorder.GetReportForViewer(1).GetPlayer(2)!.BuildingsLost);
    }

    [Fact]
    public void RefusesAnotherWorld_AndKeepsTheRunningMatchHidden()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        var recorder = new MatchStatsRecorder(world);
        world.SpawnUnitDirect(2, "light_tank", new Int2(45, 45));
        world.Step();
        recorder.RecordTick(world);

        var ended = new SimWorld(TestRules.Load());
        ended.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var lastBuilding = ended.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        ended.Step();
        lastBuilding.Damage(lastBuilding.MaxHp);
        ended.Step();
        Assert.Equal(MatchPhase.Ended, ended.Match.Phase);

        Assert.Throws<ArgumentException>(() => recorder.RecordTick(ended));
        var report = recorder.GetReportForViewer(1);
        Assert.False(report.MatchEnded);
        Assert.Null(report.GetPlayer(2));
        Assert.Equal(1, report.RecordedTick);
    }

    private static void EndMatchByDestroying(SimWorld world, MatchStatsRecorder recorder, BuildingEntity lastBuilding)
    {
        lastBuilding.Damage(lastBuilding.MaxHp);
        world.Step();
        recorder.RecordTick(world);
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
    }

    private static SimWorld CreateSkirmishWorld(RulesDatabase rules, ulong seed)
    {
        var world = new SimWorld(rules, seed: seed, mapWidth: 48, mapHeight: 48, 1, 2);
        world.SpawnBuildingDirect(1, "conyard", new Int2(4, 4));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        for (int x = 10; x <= 14; x++)
        {
            world.Map.SetOre(new Int2(x, 8), 800);
            world.Map.SetOre(new Int2(47 - x, 39), 800);
        }
        return world;
    }
}
