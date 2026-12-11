using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class PowerAndProductionTests
{
    private static RulesDatabase LoadRules() =>
        RulesDatabase.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));

    [Fact]
    public void LowPower_HalvesBuildSpeed_AndPlacingPowerPlantRestoresFullSpeed()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 10);
        var player = world.GetPlayer(1);

        // ConYard (3x3 at 10,10) + Refinery (3x2 at 14,10) without Power Plant -> PowerProduced=0, PowerConsumed=50 -> IsLowPower=true.
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "refinery", new Int2(14, 10), spawnAttachedUnit: false);

        Assert.True(player.IsLowPower);
        Assert.Equal(0, player.PowerProduced);
        Assert.Equal(50, player.PowerConsumed);

        // Power Plant takes 100 ticks normally, so under 50% low power it must NOT be ready at tick 199 and MUST be ready at tick 200.
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        for (int i = 0; i < 199; i++)
        {
            world.Step();
        }
        Assert.NotNull(player.BuildingQueue.Active);
        Assert.False(player.BuildingQueue.Active!.IsReady);

        world.Step(); // tick 200
        Assert.True(player.BuildingQueue.Active.IsReady);

        // Place Power Plant -> +100 power (100 produced vs 50 consumed) -> full power restored.
        world.EnqueueCommand(new PlaceBuildingCommand(1, "power_plant", new Int2(10, 14)));
        world.Step();
        Assert.False(player.IsLowPower);
        Assert.Equal(100, player.PowerProduced);
        Assert.Equal(50, player.PowerConsumed);

        // Second Power Plant should complete in exactly 100 ticks.
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        for (int i = 0; i < 99; i++)
        {
            world.Step();
        }
        Assert.False(player.BuildingQueue.Active!.IsReady);

        world.Step();
        Assert.True(player.BuildingQueue.Active.IsReady);
    }

    [Fact]
    public void PlacementValidation_EnforcesBuildRadiusAndOccupancy()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 11);
        var player = world.GetPlayer(1);

        // ConYard at (10, 10), footprint 3x3 -> occupies x=10..12, y=10..12.
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));

        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        for (int i = 0; i < 100; i++) world.Step();
        Assert.True(player.BuildingQueue.Active!.IsReady);

        // Outside buildRadiusTiles (6): gap from x=12 to x=20 is 8 > 6 -> invalid.
        Assert.False(world.CanPlaceBuilding(1, "power_plant", new Int2(20, 10)));
        world.EnqueueCommand(new PlaceBuildingCommand(1, "power_plant", new Int2(20, 10)));
        world.Step();
        Assert.Single(world.Buildings);
        Assert.True(player.BuildingQueue.Active.IsReady);

        // Overlapping ConYard footprint -> invalid.
        Assert.False(world.CanPlaceBuilding(1, "power_plant", new Int2(11, 11)));

        // Inside buildRadiusTiles (gap = 2 <= 6) and clear -> valid!
        Assert.True(world.CanPlaceBuilding(1, "power_plant", new Int2(15, 10)));
        world.EnqueueCommand(new PlaceBuildingCommand(1, "power_plant", new Int2(15, 10)));
        world.Step();
        Assert.Equal(2, world.Buildings.Count);
        Assert.Null(player.BuildingQueue.Active);
    }

    [Fact]
    public void PlacingRefinery_AutoSpawnsHarvester_ThatGathersCredits()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 12);
        var player = world.GetPlayer(1);

        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(14, 10));

        for (int y = 10; y <= 12; y++)
        {
            for (int x = 20; x <= 22; x++)
            {
                world.Map.SetOre(new Int2(x, y), 1000);
            }
        }

        world.EnqueueCommand(new QueueBuildCommand(1, "refinery"));
        for (int i = 0; i < 180; i++) world.Step();
        Assert.True(player.BuildingQueue.Active!.IsReady);

        world.EnqueueCommand(new PlaceBuildingCommand(1, "refinery", new Int2(10, 14)));
        world.Step();

        Assert.Equal(3, world.Buildings.Count);
        var harvester = Assert.Single(world.Units);
        Assert.Equal("harvester", harvester.DefId);

        int creditsAfterPlacement = player.Credits;
        for (int i = 0; i < 600; i++) world.Step();

        Assert.True(player.Credits > creditsAfterPlacement);
        Assert.True(harvester.Harvester!.CompletedCycles >= 1);
    }

    [Fact]
    public void DripSpend_PausesAtZeroCredits_AndResumesWhenHarvesterUnloads()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 13);
        var player = world.GetPlayer(1);

        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));

        // Build Power Plant (600) + Refinery (2000) + War Factory (2000) = 4,600 spent -> 400 credits left.
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        for (int i = 0; i < 100; i++) world.Step();
        world.EnqueueCommand(new PlaceBuildingCommand(1, "power_plant", new Int2(14, 10)));
        world.Step();

        world.EnqueueCommand(new QueueBuildCommand(1, "refinery"));
        for (int i = 0; i < 180; i++) world.Step();
        world.EnqueueCommand(new PlaceBuildingCommand(1, "refinery", new Int2(10, 14)));
        world.Step();

        world.EnqueueCommand(new QueueBuildCommand(1, "war_factory"));
        for (int i = 0; i < 180; i++) world.Step();
        world.EnqueueCommand(new PlaceBuildingCommand(1, "war_factory", new Int2(14, 14)));
        world.Step();

        Assert.Equal(400, player.Credits);

        // Now add nearby ore patch so the Harvester gathers 1,000 credits, and queue a 700-credit Light Tank.
        for (int y = 14; y <= 16; y++)
        {
            for (int x = 19; x <= 21; x++)
            {
                world.Map.SetOre(new Int2(x, y), 1000);
            }
        }

        world.EnqueueCommand(new QueueBuildCommand(1, "light_tank"));

        bool observedPause = false;
        bool tankCompleted = false;

        for (int i = 0; i < 600; i++)
        {
            world.Step();
            if (player.VehicleQueue.Active is { IsPausedNoCredits: true })
            {
                observedPause = true;
            }
            if (world.Units.Any(u => u.DefId == "light_tank"))
            {
                tankCompleted = true;
                break;
            }
        }

        Assert.True(observedPause, "Expected production to pause when credits reached 0.");
        Assert.True(tankCompleted, "Expected production to resume and spawn Light Tank after Harvester unloaded.");
    }

    [Fact]
    public void CancelBuild_RefundsExactSpentCredits_AndPrerequisitesGateTech()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 14);
        var player = world.GetPlayer(1);

        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));

        // Cannot queue refinery before power_plant is built.
        world.EnqueueCommand(new QueueBuildCommand(1, "refinery"));
        world.Step();
        Assert.Null(player.BuildingQueue.Active);

        int initialCredits = player.Credits;
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        for (int i = 0; i < 50; i++) world.Step();

        Assert.NotNull(player.BuildingQueue.Active);
        Assert.True(player.Credits < initialCredits);

        world.EnqueueCommand(new CancelBuildCommand(1, "power_plant"));
        world.Step();

        Assert.Null(player.BuildingQueue.Active);
        Assert.Equal(initialCredits, player.Credits);
    }
}
