using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class HarvesterReserveTests
{
    private static SimWorld Create(int harvesters)
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 71011, mapWidth: 64, mapHeight: 64, 1, 2);
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(8, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(11, 5));
        world.SpawnBuildingDirect(1, "refinery", new Int2(15, 10), spawnAttachedUnit: false);
        world.SpawnBuildingDirect(1, "refinery", new Int2(15, 16), spawnAttachedUnit: false);
        world.SpawnBuildingDirect(1, "barracks", new Int2(7, 13));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(7, 17));
        world.SpawnBuildingDirect(2, "conyard", new Int2(50, 50));
        for (int i = 0; i < harvesters; i++) world.SpawnUnitDirect(1, "harvester", new Int2(19, 13 + i));
        return world;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void ExactReplacementBudgetIsNotSpentOnRepairsOrOtherOrders(int startingHarvesters, bool alreadyRepairing)
    {
        var world = Create(startingHarvesters);
        var yard = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        yard.Damage(300);
        if (alreadyRepairing) world.EnqueueCommand(new RepairBuildingCommand(1, yard.Id));
        world.SetPlayerCredits(1, world.Rules.GetUnit("harvester").Cost);
        // No ore in this fixture, therefore no additional credits may mask the competition.
        // Process the existing repair toggle before the controller sees it, while preserving exact remaining budget.
        if (alreadyRepairing)
        {
            world.Step();
            world.SetPlayerCredits(1, world.Rules.GetUnit("harvester").Cost);
        }
        var ai = new SkirmishAiController(1, world.Rules, SkirmishAiBaseTests.LoadAiDb().GetProfile("normal"), 71012);
        for (int t = 0; t < 1000 && world.Units.Count(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester") <= startingHarvesters; t++)
        {
            ai.Think(world);
            world.Step();
        }
        Assert.True(world.Units.Count(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester") > startingHarvesters,
            $"Replacement stalled with credits={world.GetPlayer(1).Credits}, paid={world.GetPlayer(1).VehicleQueue.Active?.SpentCredits}");
    }

    [Fact]
    public void PartiallyPaidHarvesterKeepsItsProgressAndFinishesWithExactRemainingFunds()
    {
        var world = Create(0);
        var player = world.GetPlayer(1);
        var yard = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        yard.Damage(300);
        world.SetPlayerCredits(1, world.Rules.GetUnit("harvester").Cost);
        world.EnqueueCommand(new QueueBuildCommand(1, "harvester"));
        world.Run(40);
        var active = Assert.IsType<ActiveProductionItem>(player.VehicleQueue.Active);
        Assert.True(active.SpentCredits > 0);
        int paid = active.SpentCredits;
        Assert.Equal(active.Cost - paid, player.Credits);
        var ai = new SkirmishAiController(1, world.Rules, SkirmishAiBaseTests.LoadAiDb().GetProfile("normal"), 71012);
        for (int t = 0; t < 1000 && !world.Units.Any(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester"); t++)
        {
            ai.Think(world);
            world.Step();
            if (player.VehicleQueue.Active is { DefId: "harvester" } order) Assert.True(order.SpentCredits >= paid);
        }
        Assert.Contains(world.Units, u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester");
    }
    [Fact]
    public void RefundsCompetingPaidWorkBeforeStartingAnAffordableReplacement()
    {
        var world = Create(0);
        var player = world.GetPlayer(1);
        world.SetPlayerCredits(1, 5000);
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));
        world.EnqueueCommand(new QueueBuildCommand(1, "infantry"));
        world.Run(20);
        var paidBuilding = Assert.IsType<ActiveProductionItem>(player.BuildingQueue.Active).SpentCredits;
        var paidTank = Assert.IsType<ActiveProductionItem>(player.VehicleQueue.Active).SpentCredits;
        var paidInfantry = Assert.IsType<ActiveProductionItem>(player.InfantryQueue.Active).SpentCredits;
        int refund = paidBuilding + paidTank + paidInfantry;
        Assert.True(refund > 0);
        world.SetPlayerCredits(1, world.Rules.GetUnit("harvester").Cost - refund);
        var ai = new SkirmishAiController(1, world.Rules, SkirmishAiBaseTests.LoadAiDb().GetProfile("normal"), 71012);
        for (int t = 0; t < 1000 && !world.Units.Any(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester"); t++)
        {
            ai.Think(world);
            world.Step();
        }
        Assert.Contains(world.Units, u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester");
    }

    [Fact]
    public void FullyFundedOngoingRepairIsNotUnnecessarilyToggledOff()
    {
        var world = Create(0);
        var yard = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        yard.Damage(300);
        world.SetPlayerCredits(1, 5000);
        world.EnqueueCommand(new RepairBuildingCommand(1, yard.Id));
        world.Step();
        Assert.True(yard.IsRepairing);
        var ai = new SkirmishAiController(1, world.Rules, SkirmishAiBaseTests.LoadAiDb().GetProfile("normal"), 71012);
        for (int t = 0; t < 1000 && !world.Units.Any(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester"); t++)
        {
            ai.Think(world);
            world.Step();
            Assert.True(yard.IsRepairing || yard.Hp == yard.MaxHp);
        }
        Assert.Contains(world.Units, u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester");
        Assert.Equal(yard.MaxHp, yard.Hp);
    }

}
