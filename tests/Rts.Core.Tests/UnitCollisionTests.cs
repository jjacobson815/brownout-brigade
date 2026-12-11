using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

public sealed class UnitCollisionTests
{
    private static RulesDatabase LoadRules() =>
        RulesDatabase.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));

    [Fact]
    public void UnitsSpawnedOnSameTile_SeparateToCombinedRadius()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 42);

        var a = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));
        var b = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));

        world.Step();

        int minDist = a.Def.RadiusMilli + b.Def.RadiusMilli;
        Assert.True(a.Pos.Distance(b.Pos) >= minDist - 1,
            $"Expected distance >= {minDist - 1}, got {a.Pos.Distance(b.Pos)}");
    }

    [Fact]
    public void SeparateMoveCommandsToSameTile_SettleWithoutOverlappingOrOscillating()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 42);

        var a = world.SpawnUnitDirect(1, "light_tank", new Int2(8, 12));
        var b = world.SpawnUnitDirect(1, "light_tank", new Int2(16, 12));
        var target = new Int2(12, 12);

        world.EnqueueCommand(new MoveUnitsCommand(1, [a.Id], target));
        world.EnqueueCommand(new MoveUnitsCommand(1, [b.Id], target));

        for (int t = 0; t < 120; t++)
        {
            world.Step();
        }

        int minDist = a.Def.RadiusMilli + b.Def.RadiusMilli;
        Assert.True(a.Pos.Distance(b.Pos) >= minDist - 1,
            $"Expected tanks to stay separated by >= {minDist - 1}, got {a.Pos.Distance(b.Pos)}");
        Assert.False(a.HasPath);
        Assert.False(b.HasPath);

        // Verify no oscillation on subsequent ticks.
        var posA = a.Pos;
        var posB = b.Pos;
        world.Step();
        Assert.Equal(posA, a.Pos);
        Assert.Equal(posB, b.Pos);
    }

    [Fact]
    public void CollisionResolution_DoesNotPushUnitIntoBuilding()
    {
        var rules = LoadRules();
        var world = new SimWorld(rules, seed: 42);

        // Place a 2x2 power plant at (10, 10)..(11, 11).
        world.SpawnBuildingDirect(1, "power_plant", new Int2(10, 10));

        // Spawn two tanks just to the right of the building at (12, 10).
        var a = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 10));
        var b = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 10));

        for (int t = 0; t < 5; t++)
        {
            world.Step();
        }

        int mpt = rules.Sim.MilliPerTile;
        Assert.True(world.Map.IsPassable(a.Pos.ToTile(mpt)));
        Assert.True(world.Map.IsPassable(b.Pos.ToTile(mpt)));
        Assert.True(a.Pos.Distance(b.Pos) >= a.Def.RadiusMilli + b.Def.RadiusMilli - 1);
    }
}
