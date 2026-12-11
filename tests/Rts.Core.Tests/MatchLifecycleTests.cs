using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class MatchLifecycleTests
{
    [Fact]
    public void DestroyingLastBuilding_DefeatsPlayer_RemovesTheirUnits_AndEndsMatch()
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(30, 40));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(43, 40));
        var straggler = world.SpawnUnitDirect(2, "harvester", new Int2(10, 60));

        world.Run(50);
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        world.EnqueueCommand(new AttackTargetCommand(1, [tank.Id], plant.Id));
        for (int i = 0; i < 2000 && world.Match.Phase == MatchPhase.InProgress; i++) world.Step();

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
        Assert.Equal(world.CurrentTick - 1, world.Match.EndedAtTick);
        Assert.True(world.GetPlayer(2).IsDefeated);
        Assert.Null(world.GetUnit(straggler.Id));

        var snap = world.CreateSnapshot();
        Assert.Equal(1, snap.Match.WinnerPlayerId);
        Assert.True(snap.GetPlayer(2)!.IsDefeated);
        Assert.False(snap.GetPlayer(1)!.IsDefeated);
    }

    [Fact]
    public void AllBuildingsAndUnits_KeepsPlayerAliveWhileAnyUnitRemains()
    {
        var rules = TestRules.LoadWith(
            "\"defeatCondition\": \"all_buildings\"",
            "\"defeatCondition\": \"all_buildings_and_units\"");
        var world = new SimWorld(rules);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var plant = world.SpawnBuildingDirect(2, "power_plant", new Int2(40, 40));
        var unit = world.SpawnUnitDirect(2, "harvester", new Int2(50, 50));

        world.Execute(new SellBuildingCommand(2, plant.Id));
        Assert.False(world.GetPlayer(2).IsDefeated);
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        unit.Damage(unit.MaxHp);
        world.Step();
        Assert.True(world.GetPlayer(2).IsDefeated);
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void SimultaneousElimination_IsADraw_AndResultIsFinal()
    {
        var world = new SimWorld(TestRules.Load());
        var a = world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var b = world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));

        world.EnqueueCommand(new SellBuildingCommand(1, a.Id));
        world.EnqueueCommand(new SellBuildingCommand(2, b.Id));
        world.Run(5);

        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Null(world.Match.WinnerPlayerId);
        Assert.Equal(0, world.Match.EndedAtTick);
    }

    [Fact]
    public void ThreePlayers_MatchContinuesUntilOneRemains_AndDefeatedPlayersCannotAct()
    {
        var world = new SimWorld(TestRules.Load(), 1, 64, 64, 1, 2, 3);
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var second = world.SpawnBuildingDirect(2, "conyard", new Int2(40, 5));
        var third = world.SpawnBuildingDirect(3, "conyard", new Int2(40, 40));

        world.Execute(new SellBuildingCommand(2, second.Id));
        Assert.True(world.GetPlayer(2).IsDefeated);
        Assert.Equal(MatchPhase.InProgress, world.Match.Phase);

        // Give the defeated player something to command; the order must be ignored.
        var ghost = world.SpawnUnitDirect(2, "light_tank", new Int2(20, 50));
        world.Execute(new MoveUnitsCommand(2, [ghost.Id], new Int2(30, 50)));
        Assert.False(ghost.HasPath);

        world.Execute(new SellBuildingCommand(3, third.Id));
        Assert.Equal(1, world.Match.WinnerPlayerId);
    }

    [Fact]
    public void EmptyPlayerSlots_DoNotDecideTheMatch()
    {
        var empty = new SimWorld(TestRules.Load());
        empty.Run(10);
        Assert.Equal(MatchPhase.InProgress, empty.Match.Phase);

        var sandbox = new SimWorld(TestRules.Load());
        sandbox.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        sandbox.Run(10);
        Assert.Equal(MatchPhase.InProgress, sandbox.Match.Phase);
        Assert.False(sandbox.GetPlayer(2).IsDefeated);
    }
}
