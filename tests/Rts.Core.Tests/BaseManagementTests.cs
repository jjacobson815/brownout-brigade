using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class BaseManagementTests
{
    private static SimWorld WorldWithBase(out int conyardId)
    {
        var world = new SimWorld(TestRules.Load());
        conyardId = world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10)).Id;
        return world;
    }

    [Fact]
    public void Sell_RefundsPercentageOnce_ClearsFootprint_AndUpdatesPower()
    {
        var world = WorldWithBase(out _);
        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        var player = world.GetPlayer(1);
        int before = player.Credits;

        // A duplicate sell in the same tick must not refund twice.
        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        world.Step();

        Assert.Equal(before + 300, player.Credits);
        Assert.Null(world.GetBuilding(plant.Id));
        Assert.True(world.Map.IsFootprintClear(new Int2(14, 10), plant.Def.Footprint));
        Assert.Equal(0, player.PowerProduced);
    }

    [Fact]
    public void Sell_Prerequisite_RefundsDependentProduction()
    {
        var world = WorldWithBase(out _);
        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        var player = world.GetPlayer(1);
        int before = player.Credits;
        world.EnqueueCommand(new QueueBuildCommand(1, "refinery"));
        world.Run(20);
        Assert.True(player.Credits < before);

        world.Execute(new SellBuildingCommand(1, plant.Id));

        Assert.Null(player.BuildingQueue.Active);
        Assert.Equal(before + 300, player.Credits);
    }

    [Fact]
    public void BuildingCommands_RejectEnemyBuildings()
    {
        var world = WorldWithBase(out _);
        var enemy = world.SpawnBuildingDirect(2, "barracks", new Int2(40, 40));
        enemy.Damage(100);
        int before = world.GetPlayer(1).Credits;

        world.EnqueueCommand(new SellBuildingCommand(1, enemy.Id));
        world.EnqueueCommand(new RepairBuildingCommand(1, enemy.Id));
        world.EnqueueCommand(new SetRallyPointCommand(1, enemy.Id, new Int2(5, 5)));
        world.EnqueueCommand(new SetPrimaryBuildingCommand(1, enemy.Id));
        world.Step();

        Assert.NotNull(world.GetBuilding(enemy.Id));
        Assert.False(enemy.IsRepairing);
        Assert.Null(enemy.RallyPoint);
        Assert.False(enemy.IsPrimary);
        Assert.Equal(before, world.GetPlayer(1).Credits);
    }

    [Fact]
    public void Repair_RestoresFullHp_ForExactProportionalCost_ThenStops()
    {
        var world = WorldWithBase(out int conyardId);
        var conyard = world.GetBuilding(conyardId)!;
        conyard.Damage(501);
        var player = world.GetPlayer(1);
        int before = player.Credits;

        world.EnqueueCommand(new RepairBuildingCommand(1, conyardId));
        world.Run(250);
        Assert.Equal(conyard.MaxHp - 1, conyard.Hp);
        Assert.True(conyard.IsRepairing);
        world.Step();

        Assert.Equal(conyard.MaxHp, conyard.Hp);
        Assert.False(conyard.IsRepairing);
        // ceil(2500 cost * 30% * 501/1000 HP) = ceil(375.75)
        Assert.Equal(376, before - player.Credits);

        world.Run(10);
        Assert.Equal(376, before - player.Credits);
    }

    [Fact]
    public void Repair_TogglesOff_AndIgnoresUndamagedBuildings()
    {
        var world = WorldWithBase(out int conyardId);
        var conyard = world.GetBuilding(conyardId)!;

        world.Execute(new RepairBuildingCommand(1, conyardId));
        Assert.False(conyard.IsRepairing);

        conyard.Damage(500);
        world.Execute(new RepairBuildingCommand(1, conyardId));
        Assert.True(conyard.IsRepairing);
        world.Execute(new RepairBuildingCommand(1, conyardId));
        Assert.False(conyard.IsRepairing);

        int hp = conyard.Hp;
        world.Run(10);
        Assert.Equal(hp, conyard.Hp);
    }

    [Fact]
    public void Repair_PausesWithoutCredits_AndResumesWhenFunded()
    {
        var rules = TestRules.LoadWith("\"startingCredits\": 5000", "\"startingCredits\": 0");
        var world = new SimWorld(rules);
        var conyard = world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        var plant = world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        conyard.Damage(500);

        world.EnqueueCommand(new RepairBuildingCommand(1, conyard.Id));
        world.Run(10);
        Assert.Equal(500, conyard.Hp);
        Assert.True(conyard.IsRepairing);
        Assert.True(conyard.IsRepairPausedNoCredits);

        world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        world.Run(10);
        Assert.Equal(520, conyard.Hp);
        Assert.False(conyard.IsRepairPausedNoCredits);
    }

    [Fact]
    public void RallyPoint_SendsCompletedUnitsThere_OnSeparateTiles()
    {
        var world = WorldWithBase(out _);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(10, 15));
        var rally = new Int2(20, 20);

        world.EnqueueCommand(new SetRallyPointCommand(1, barracks.Id, rally));
        for (int i = 0; i < 3; i++) world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(500);

        Assert.Equal(3, world.Units.Count);
        Assert.Equal(3, world.Units.Select(u => u.Pos.ToTile(1000)).Distinct().Count());
        Assert.All(world.Units, u =>
        {
            Assert.False(u.HasPath);
            Assert.True(u.Pos.ToTile(1000).ChebyshevDistance(rally) <= 1);
        });
    }

    [Fact]
    public void RallyPoint_RejectsNonProducersAndOutOfBoundsTiles()
    {
        var world = WorldWithBase(out int conyardId);
        var barracks = world.SpawnBuildingDirect(1, "barracks", new Int2(10, 15));

        world.EnqueueCommand(new SetRallyPointCommand(1, conyardId, new Int2(20, 20)));
        world.EnqueueCommand(new SetRallyPointCommand(1, barracks.Id, new Int2(-1, 20)));
        world.Step();

        Assert.Null(world.GetBuilding(conyardId)!.RallyPoint);
        Assert.Null(barracks.RallyPoint);
    }

    [Fact]
    public void PrimaryBuilding_SpawnsUnits_AndFallsBackWhenLost()
    {
        var world = WorldWithBase(out _);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        var first = world.SpawnBuildingDirect(1, "barracks", new Int2(10, 15));
        var second = world.SpawnBuildingDirect(1, "barracks", new Int2(30, 30));

        world.EnqueueCommand(new SetPrimaryBuildingCommand(1, first.Id));
        world.EnqueueCommand(new SetPrimaryBuildingCommand(1, second.Id));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(50);
        Assert.False(first.IsPrimary);
        Assert.Equal(second.RallyTile, Assert.Single(world.Units).Pos.ToTile(1000));

        world.EnqueueCommand(new SellBuildingCommand(1, second.Id));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(50);
        Assert.Equal(first.RallyTile, world.Units[1].Pos.ToTile(1000));
    }
}
