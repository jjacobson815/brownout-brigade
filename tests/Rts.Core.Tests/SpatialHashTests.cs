using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class SpatialHashTests
{
    [Fact]
    public void QueryCircle_MatchesBruteForceExactlyAcrossCellBoundaries()
    {
        var rules = TestRules.Load();
        var rng = new SimRng(12345);
        var world = new SimWorld(rules, seed: 12345, mapWidth: 64, mapHeight: 64);

        for (int i = 0; i < 100; i++)
        {
            int x = rng.NextInt(0, 64);
            int y = rng.NextInt(0, 64);
            world.SpawnUnitDirect(i % 2 + 1, "light_tank", new Int2(x, y));
        }

        // Destroy a few units to verify destroyed filtering
        world.Units[5].Damage(world.Units[5].Hp);
        world.Units[42].Damage(world.Units[42].Hp);

        var hash = new SpatialHash(64, 64, rules.Sim.MilliPerTile, cellSizeTiles: 4);
        hash.Rebuild(world.Units);
        Assert.Equal(98, hash.Count);

        var results = new List<UnitEntity>();
        int[] radii = [0, 500, 1500, 4000, 6500, 12000];
        MilliPos[] centers =
        [
            new(0, 0),
            new(3999, 4000),
            new(4000, 4000),
            new(32000, 32000),
            new(63999, 63999)
        ];

        foreach (var center in centers)
        {
            foreach (int radius in radii)
            {
                hash.QueryCircle(center, radius, results, sortById: true);
                long radiusSq = (long)radius * radius;
                var expected = world.Units
                    .Where(u => !u.IsDestroyed && center.DistanceSquared(u.Pos) <= radiusSq)
                    .OrderBy(u => u.Id)
                    .Select(u => u.Id)
                    .ToArray();

                Assert.Equal(expected, results.Select(u => u.Id).ToArray());
            }
        }
    }

    [Fact]
    public void QueryBounds_MatchesBruteForceExactly()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 77, mapWidth: 32, mapHeight: 32);
        var rng = new SimRng(77);

        for (int i = 0; i < 60; i++)
        {
            world.SpawnUnitDirect(1, "infantry", new Int2(rng.NextInt(0, 32), rng.NextInt(0, 32)));
        }

        var hash = new SpatialHash(32, 32, rules.Sim.MilliPerTile, cellSizeTiles: 4);
        hash.Rebuild(world.Units);

        var results = new List<UnitEntity>();
        hash.QueryBounds(3500, 7500, 16500, 20500, results, sortById: true);

        var expected = world.Units
            .Where(u => u.Pos.X >= 3500 && u.Pos.X <= 16500 && u.Pos.Y >= 7500 && u.Pos.Y <= 20500)
            .OrderBy(u => u.Id)
            .Select(u => u.Id)
            .ToArray();

        Assert.Equal(expected, results.Select(u => u.Id).ToArray());
    }

    [Fact]
    public void ResolveCollisions_WithSpatialHash_MatchesBruteForceExactly()
    {
        static MilliPos[] RunCluster(bool useSpatialHash)
        {
            var rules = TestRules.Load();
            var world = new SimWorld(rules, seed: 99, mapWidth: 32, mapHeight: 32);
            for (int i = 0; i < 20; i++)
            {
                // Pack 20 units into a tight 2x2 tile area across a 4-tile cell boundary (11..12)
                world.SpawnUnitDirect(1, i % 2 == 0 ? "light_tank" : "heavy_tank", new Int2(11 + (i % 2), 11 + ((i / 2) % 2)));
            }

            var hash = useSpatialHash ? new SpatialHash(32, 32, rules.Sim.MilliPerTile, cellSizeTiles: 4) : null;
            var scratch = useSpatialHash ? new List<UnitEntity>(32) : null;

            for (int t = 0; t < 10; t++)
            {
                UnitMover.ResolveCollisions(world.Units, world.Map, rules.Sim.MilliPerTile, hash, scratch);
            }

            return world.Units.Select(u => u.Pos).ToArray();
        }

        Assert.Equal(RunCluster(useSpatialHash: false), RunCluster(useSpatialHash: true));
    }

    [Fact]
    public void TurretAndCombatAcquisition_WorkAcrossSpatialCellBoundaries()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 12);
        world.SpawnBuildingDirect(1, "power_plant", new Int2(1, 1));
        // Place gun_turret at (7, 7) right next to cell boundary 8; enemy at (13, 7) is in the next cell, within 6.5 tile range
        var turret = world.SpawnBuildingDirect(1, "gun_turret", new Int2(7, 7));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(7, 12));
        var enemyForTurret = world.SpawnUnitDirect(2, "harvester", new Int2(13, 7));
        var enemyForTank = world.SpawnUnitDirect(2, "harvester", new Int2(12, 12));
        tank.PreAim(enemyForTank.Pos);

        world.Step();

        Assert.Equal(enemyForTurret.Id, turret.TargetEntityId);
        Assert.True(enemyForTurret.Hp < enemyForTurret.MaxHp);
        Assert.True(enemyForTank.Hp < enemyForTank.MaxHp);
    }
}
