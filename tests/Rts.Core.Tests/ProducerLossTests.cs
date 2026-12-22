using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// What happens to work in progress when the building it depends on is sold or destroyed.
/// </summary>
public sealed class ProducerLossTests
{
    private const int SellRefund = 1000; // 50% of a 2000-credit refinery or war factory.

    private static SimWorld WorldWithFactory(out BuildingEntity refinery, out BuildingEntity factory)
    {
        var world = new SimWorld(TestRules.Load());
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(17, 10));
        refinery = world.SpawnBuildingDirect(1, "refinery", new Int2(10, 15), spawnAttachedUnit: false);
        factory = world.SpawnBuildingDirect(1, "war_factory", new Int2(15, 15));
        return world;
    }

    private static void Queue(SimWorld world, params string[] defIds)
    {
        foreach (string id in defIds) world.EnqueueCommand(new QueueBuildCommand(1, id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LosingRefinery_DropsHarvestersOnly_AndStartsNextTank(bool sold)
    {
        var world = WorldWithFactory(out var refinery, out _);
        var player = world.GetPlayer(1);
        int before = player.Credits;
        Queue(world, "harvester", "light_tank", "harvester", "light_tank");
        world.Run(10);
        Assert.True(player.VehicleQueue.Active!.SpentCredits > 0);

        if (sold)
        {
            world.Execute(new SellBuildingCommand(1, refinery.Id));
        }
        else
        {
            // Killed during the combat phase, after production has already stepped.
            refinery.Damage(refinery.Hp - 1);
            var raider = world.SpawnUnitDirect(2, "light_tank", new Int2(8, 16));
            raider.PreAim(refinery.NearestPointMilli(raider.Pos, world.Rules.Sim.MilliPerTile));
            world.Step();
        }

        Assert.Null(world.GetBuilding(refinery.Id));
        Assert.Equal("light_tank", player.VehicleQueue.Active!.DefId);
        Assert.Equal(["light_tank"], player.VehicleQueue.QueuedDefIds);
        Assert.Equal(before + (sold ? SellRefund : 0), player.Credits + player.VehicleQueue.Active.SpentCredits);
    }

    [Fact]
    public void LosingRefinery_KeepsTankInProgress_AndDropsQueuedHarvester()
    {
        var world = WorldWithFactory(out var refinery, out _);
        var queue = world.GetPlayer(1).VehicleQueue;
        Queue(world, "light_tank", "harvester", "light_tank");
        world.Run(10);
        int progress = queue.Active!.Progress;

        world.Execute(new SellBuildingCommand(1, refinery.Id));

        Assert.Equal("light_tank", queue.Active!.DefId);
        Assert.True(queue.Active.Progress > progress);
        Assert.Equal(["light_tank"], queue.QueuedDefIds);
    }

    [Fact]
    public void SellingOnlyWarFactory_MidBuild_RefundsAndClearsQueue_FreesTilesAndPower()
    {
        var world = WorldWithFactory(out _, out var factory);
        var player = world.GetPlayer(1);
        int before = player.Credits;
        int consumed = player.PowerConsumed;
        Queue(world, "light_tank", "light_tank");
        world.Run(10);

        world.Execute(new SellBuildingCommand(1, factory.Id));

        Assert.Null(player.VehicleQueue.Active);
        Assert.Empty(player.VehicleQueue.QueuedDefIds);
        Assert.Equal(before + SellRefund, player.Credits);
        Assert.Equal(consumed + factory.Def.Power, player.PowerConsumed);
        Assert.True(world.Map.IsFootprintClear(factory.OriginTile, factory.Def.Footprint));
    }

    [Fact]
    public void SellingOneOfTwoWarFactories_MidBuild_FinishesAtTheOther()
    {
        var world = WorldWithFactory(out _, out var factory);
        var other = world.SpawnBuildingDirect(1, "war_factory", new Int2(20, 15));
        Queue(world, "light_tank");
        world.Run(10);

        world.Execute(new SellBuildingCommand(1, factory.Id));
        Assert.NotNull(world.GetPlayer(1).VehicleQueue.Active);

        for (int i = 0; i < 400 && world.Units.Count == 0; i++) world.Step();
        Assert.Equal(other.RallyTile, Assert.Single(world.Units).Pos.ToTile(1000));
    }

    [Fact]
    public void SellingRefineryMidUnload_SendsHarvesterToTheOtherOne_BeforePaying()
    {
        var world = WorldWithFactory(out var refinery, out _);
        var other = world.SpawnBuildingDirect(1, "refinery", new Int2(30, 30), spawnAttachedUnit: false);
        var harvester = StartUnloading(world, refinery);
        var player = world.GetPlayer(1);

        world.Execute(new SellBuildingCommand(1, refinery.Id));
        int afterSale = player.Credits;
        Assert.Equal(HarvesterFsmState.ReturningToRefinery, harvester.Harvester!.State);

        for (int i = 0; i < 2000 && player.Credits == afterSale; i++) world.Step();

        Assert.Equal(afterSale + 1000, player.Credits);
        Assert.Equal(0, harvester.Harvester.Cargo);
        Assert.Equal(other.DockTile, harvester.Pos.ToTile(1000));
    }

    [Fact]
    public void SellingOnlyRefineryMidUnload_KeepsCargo_UntilAnotherExists()
    {
        var world = WorldWithFactory(out var refinery, out _);
        var harvester = StartUnloading(world, refinery);
        var player = world.GetPlayer(1);

        world.Execute(new SellBuildingCommand(1, refinery.Id));
        int afterSale = player.Credits;
        world.Run(100);
        Assert.Equal(1000, harvester.Harvester!.Cargo);
        Assert.Equal(afterSale, player.Credits);

        world.SpawnBuildingDirect(1, "refinery", new Int2(20, 22), spawnAttachedUnit: false);
        world.Run(600);
        Assert.Equal(afterSale + 1000, player.Credits);
    }

    private static UnitEntity StartUnloading(SimWorld world, BuildingEntity refinery)
    {
        var harvester = world.SpawnUnitDirect(1, "harvester", refinery.DockTile);
        harvester.Harvester!.Cargo = 1000;
        world.Run(10);
        Assert.Equal(HarvesterFsmState.Unloading, harvester.Harvester.State);
        return harvester;
    }
}
