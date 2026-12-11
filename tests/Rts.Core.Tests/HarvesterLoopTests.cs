using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class HarvesterLoopTests
{
    private static RulesDatabase LoadRules() =>
        RulesDatabase.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));

    [Fact]
    public void HarvesterLoop_3x3OrePatch_CompletesCyclesAndReturnsPartialLoadWhenDepleted()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 77, mapWidth: 64, mapHeight: 64);

        var player = world.GetPlayer(1);
        int startCredits = player.Credits;

        // Spawn Refinery (3x2) at (10, 10) -> dockOffset (1, 2) -> dock tile (11, 12).
        // Auto-spawns 1 Harvester at dock tile.
        var refinery = world.SpawnBuildingDirect(1, "refinery", new Int2(10, 10), spawnAttachedUnit: true);
        var harvester = Assert.Single(world.Units);
        Assert.NotNull(harvester.Harvester);

        // Create a 3x3 ore patch nearby with 300 ore per tile = 2,700 total ore.
        // Harvester capacity is 1,000, so it will complete 2 full cycles (2 x 1,000) + 1 partial cycle (700) = 2,700 credits.
        const int orePerTile = 300;
        long totalInitialOre = 0;
        for (int y = 10; y <= 12; y++)
        {
            for (int x = 15; x <= 17; x++)
            {
                world.Map.SetOre(new Int2(x, y), orePerTile);
                totalInitialOre += orePerTile;
            }
        }
        Assert.Equal(2700, totalInitialOre);

        for (int tick = 0; tick < 2000; tick++)
        {
            world.Step();
        }

        Assert.Equal(0, world.Map.GetTotalOre());
        Assert.True(harvester.Harvester!.CompletedCycles >= 3, $"Expected >= 3 cycles, got {harvester.Harvester.CompletedCycles}");
        Assert.Equal(startCredits + (int)(totalInitialOre * rules.Ore.CreditsPerUnit), player.Credits);
        Assert.Equal(0, harvester.Harvester.Cargo);
        Assert.Equal(HarvesterFsmState.Idle, harvester.Harvester.State);
        Assert.Equal(refinery.DockTile, harvester.Pos.ToTile(rules.Sim.MilliPerTile));
    }

    [Fact]
    public void HarvesterLoop_Rich3x3OrePatch_CreditsMatchExactDepletedOre()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 88, mapWidth: 64, mapHeight: 64);

        var player = world.GetPlayer(1);
        int startCredits = player.Credits;

        world.SpawnBuildingDirect(1, "refinery", new Int2(10, 10), spawnAttachedUnit: true);
        var harvester = Assert.Single(world.Units);

        // Full 1000 ore per tile = 9,000 total ore. Over 2000 ticks harvester completes >= 2 full cycles.
        for (int y = 10; y <= 12; y++)
        {
            for (int x = 14; x <= 16; x++)
            {
                world.Map.SetOre(new Int2(x, y), rules.Ore.MaxAmountPerTile);
            }
        }
        long initialOre = world.Map.GetTotalOre();

        for (int tick = 0; tick < 2000; tick++)
        {
            world.Step();
        }

        long depletedOre = initialOre - world.Map.GetTotalOre();
        int creditsGained = player.Credits - startCredits;
        int unaccountedCargoOrHarvested = harvester.Harvester!.Cargo;

        Assert.True(harvester.Harvester.CompletedCycles >= 2);
        Assert.Equal(depletedOre * rules.Ore.CreditsPerUnit, creditsGained + unaccountedCargoOrHarvested * rules.Ore.CreditsPerUnit);
    }
}
