using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// Harvesters follow fixed paths. Meeting another of their owner's units head-on used to stop both for good,
/// and the owner's income with them.
/// </summary>
public sealed class HarvesterTrafficTests
{
    private const int LaneY = 12;

    /// <summary>A one-tile lane from the refinery's dock at (11, 12) east to an ore field.</summary>
    private static SimWorld CreateLaneWorld()
    {
        var world = new SimWorld(TestRules.Load(), seed: 5, mapWidth: 48, mapHeight: 48, 1, 2);
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        world.SpawnBuildingDirect(1, "refinery", new Int2(10, 10), spawnAttachedUnit: false);
        for (int x = 10; x <= 17; x++)
        {
            world.Map.SetTerrainBlocked(new Int2(x, LaneY - 1), true);
            world.Map.SetTerrainBlocked(new Int2(x, LaneY + 1), true);
        }
        for (int y = LaneY - 1; y <= LaneY + 1; y++)
        {
            for (int x = 19; x <= 22; x++)
            {
                world.Map.SetOre(new Int2(x, y), world.Map.MaxOrePerTile);
            }
        }
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
        }
    }

    [Fact]
    public void TwoHarvestersInANarrowLane_BothKeepDelivering()
    {
        var world = CreateLaneWorld();
        var a = world.SpawnUnitDirect(1, "harvester", new Int2(12, LaneY));
        var b = world.SpawnUnitDirect(1, "harvester", new Int2(18, LaneY));

        Run(world, 3_000);

        Assert.True(a.Harvester!.CompletedCycles >= 3, $"First harvester made {a.Harvester.CompletedCycles} deliveries.");
        Assert.True(b.Harvester!.CompletedCycles >= 3, $"Second harvester made {b.Harvester.CompletedCycles} deliveries.");
    }

    [Fact]
    public void FriendlyUnitParkedOnTheDock_DoesNotStopDeliveries()
    {
        var world = CreateLaneWorld();
        var harvester = world.SpawnUnitDirect(1, "harvester", new Int2(18, LaneY));
        world.SpawnUnitDirect(1, "heavy_tank", new Int2(11, LaneY));

        Run(world, 2_000);

        Assert.True(harvester.Harvester!.CompletedCycles >= 3, $"Harvester made {harvester.Harvester.CompletedCycles} deliveries.");
    }

    [Fact]
    public void FriendlyUnitWalkingTheOtherWay_DoesNotStopDeliveries()
    {
        var world = CreateLaneWorld();
        var harvester = world.SpawnUnitDirect(1, "harvester", new Int2(12, LaneY));
        var infantry = world.SpawnUnitDirect(1, "infantry", new Int2(19, LaneY));
        world.EnqueueCommand(new MoveUnitsCommand(1, [infantry.Id], new Int2(5, LaneY)));

        Run(world, 2_000);

        Assert.True(harvester.Harvester!.CompletedCycles >= 3, $"Harvester made {harvester.Harvester.CompletedCycles} deliveries.");
        Assert.True(infantry.Pos.ToTile(world.Rules.Sim.MilliPerTile).X < 11, "The infantry should have got past the harvester.");
    }
}
