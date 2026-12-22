using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>Milestone 3 stress, convergence, dynamic re-routing, and determinism tests.</summary>
public sealed class FlowFieldAndSteeringTests
{
    [Fact]
    public void FiftyUnitMixedArmy_NavigatesTwoTileChokepoint_SettlesCleanlyWithZeroImpassableOrOverlap()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 2026, mapWidth: 64, mapHeight: 64);

        // Build a full vertical wall at x = 28 with a 2-tile chokepoint at y = 30..31
        for (int y = 0; y < 64; y++)
        {
            if (y is 30 or 31) continue;
            world.Map.SetTerrainBlocked(new Int2(28, y), true);
        }

        // Spawn 50 mixed units (light_tank, heavy_tank, infantry) on the west side
        var unitIds = new List<int>(50);
        string[] roster = ["light_tank", "heavy_tank", "infantry"];
        for (int i = 0; i < 50; i++)
        {
            int col = i % 10;
            int row = i / 10;
            var unit = world.SpawnUnitDirect(1, roster[i % roster.Length], new Int2(8 + col, 26 + row));
            unitIds.Add(unit.Id);
        }

        var goal = new Int2(46, 30);
        world.EnqueueCommand(new MoveUnitsCommand(1, unitIds, goal));

        // 1,200 ticks = 60 seconds sim time — plenty for 50 units to file through a 2-tile gap and settle
        world.Run(1200);

        int mpt = rules.Sim.MilliPerTile;

        // Every unit must be on a passable tile, past the chokepoint, settled, and reasonably close to goal
        Assert.All(world.Units, u =>
        {
            Int2 tile = u.Pos.ToTile(mpt);
            Assert.True(world.Map.IsPassable(tile), $"Unit {u.Id} ended on impassable tile {tile}.");
            Assert.True(tile.X > 28, $"Unit {u.Id} failed to clear chokepoint x=28 (at {tile}).");
            Assert.False(u.HasPath, $"Unit {u.Id} did not settle (still has path at {tile}, stuck={u.StuckTicks}).");
            Assert.True(tile.ChebyshevDistance(goal) <= 10, $"Unit {u.Id} settled too far from goal: {tile}.");
        });

        // Verify zero overlapping pairs
        for (int i = 0; i < world.Units.Count; i++)
        {
            var a = world.Units[i];
            for (int j = i + 1; j < world.Units.Count; j++)
            {
                var b = world.Units[j];
                int minDist = a.Def.RadiusMilli + b.Def.RadiusMilli;
                int dist = a.Pos.Distance(b.Pos);
                Assert.True(dist >= minDist - 2,
                    $"Units {a.Id} and {b.Id} overlap: dist={dist}, minDist={minDist}.");
            }
        }

        // Verify zero post-settle oscillation over the next 10 ticks
        var settledPositions = world.Units.Select(u => u.Pos).ToArray();
        world.Run(10);
        Assert.Equal(settledPositions, world.Units.Select(u => u.Pos).ToArray());
    }

    [Fact]
    public void HundredUnitArmy_ConvergesAroundDestinationWithoutImpassableClipping()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 100, mapWidth: 64, mapHeight: 64);

        var ids = new List<int>(100);
        for (int i = 0; i < 100; i++)
        {
            string defId = i % 3 == 0 ? "light_tank" : "infantry";
            var u = world.SpawnUnitDirect(1, defId, new Int2(6 + (i % 10), 6 + (i / 10)));
            ids.Add(u.Id);
        }

        // Place a building right in the middle of the direct path so flow field routes around it
        world.SpawnBuildingDirect(1, "conyard", new Int2(24, 24));

        var goal = new Int2(42, 42);
        world.EnqueueCommand(new MoveUnitsCommand(1, ids, goal));
        world.Run(1000);

        int mpt = rules.Sim.MilliPerTile;
        Assert.All(world.Units, u =>
        {
            Int2 tile = u.Pos.ToTile(mpt);
            Assert.True(world.Map.IsPassable(tile), $"Unit {u.Id} clipped into impassable tile {tile}.");
            Assert.False(u.HasPath, $"Unit {u.Id} failed to settle (at {tile}).");
            Assert.True(tile.ChebyshevDistance(goal) <= 12, $"Unit {u.Id} settled too far from goal: {tile}.");
        });

        // Single shared flow field should be built once for all 100 units
        Assert.Equal(1, world.GetPlayerMap(1).FlowFields.BuildCount);
    }

    [Fact]
    public void DynamicObstaclePlacedMidMarch_InvalidatesFlowFieldAndReroutesArmyCleanly()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 55, mapWidth: 48, mapHeight: 48);

        // Wall at x = 22 with TWO gaps: primary gap at y = 20..21 and secondary gap at y = 28..29
        for (int y = 0; y < 48; y++)
        {
            if (y is 20 or 21 or 28 or 29) continue;
            world.Map.SetTerrainBlocked(new Int2(22, y), true);
        }

        var ids = new List<int>(16);
        for (int i = 0; i < 16; i++)
        {
            ids.Add(world.SpawnUnitDirect(1, "light_tank", new Int2(8 + (i % 4), 19 + (i / 4))).Id);
        }

        var goal = new Int2(36, 20);
        world.EnqueueCommand(new MoveUnitsCommand(1, ids, goal));

        // March partway toward the primary gap
        world.Run(60);
        int buildsBefore = world.GetPlayerMap(1).FlowFields.BuildCount;
        int topoBefore = world.Map.TopologyVersion;

        // Plug the primary gap at (22, 20)..(23, 21) with a 2x2 Power Plant!
        world.SpawnBuildingDirect(1, "power_plant", new Int2(22, 20));
        Assert.True(world.Map.TopologyVersion > topoBefore);

        // Continue marching — army must automatically rebuild flow field and reroute through y = 28..29
        world.Run(800);
        Assert.True(world.GetPlayerMap(1).FlowFields.BuildCount > buildsBefore);

        int mpt = rules.Sim.MilliPerTile;
        Assert.All(world.Units, u =>
        {
            Int2 tile = u.Pos.ToTile(mpt);
            Assert.True(world.Map.IsPassable(tile), $"Unit {u.Id} clipped into impassable tile {tile}.");
            Assert.True(tile.X > 23, $"Unit {u.Id} did not reroute around plugged gap (at {tile}).");
            Assert.False(u.HasPath, $"Unit {u.Id} failed to settle after reroute (at {tile}).");
        });
    }

    [Fact]
    public void FiftyUnitChokepointBattle_MaintainsBitExactHashParityAcrossTwinRuns()
    {
        static SimWorld BuildWorld()
        {
            var rules = TestRules.Load();
            var world = new SimWorld(rules, seed: 777, mapWidth: 64, mapHeight: 64);

            for (int y = 0; y < 64; y++)
            {
                if (y is 30 or 31 or 32) continue;
                world.Map.SetTerrainBlocked(new Int2(30, y), true);
            }

            world.SpawnBuildingDirect(1, "conyard", new Int2(4, 4));
            world.SpawnBuildingDirect(2, "conyard", new Int2(54, 30));
            world.SpawnBuildingDirect(2, "power_plant", new Int2(50, 30));
            world.SpawnBuildingDirect(2, "gun_turret", new Int2(46, 29));
            world.SpawnBuildingDirect(2, "pillbox", new Int2(46, 33));

            for (int i = 0; i < 50; i++)
            {
                string defId = (i % 3) switch
                {
                    0 => "light_tank",
                    1 => "heavy_tank",
                    _ => "rocket_infantry"
                };
                world.SpawnUnitDirect(1, defId, new Int2(10 + (i % 10), 27 + (i / 10)));
            }

            return world;
        }

        var worldA = BuildWorld();
        var worldB = BuildWorld();

        int[] armyA = worldA.Units.Select(u => u.Id).ToArray();
        int[] armyB = worldB.Units.Select(u => u.Id).ToArray();

        worldA.EnqueueCommand(new AttackMoveCommand(1, armyA, new Int2(52, 31)));
        worldB.EnqueueCommand(new AttackMoveCommand(1, armyB, new Int2(52, 31)));

        for (int t = 0; t < 600; t++)
        {
            if (t == 120)
            {
                // Mid-march topology change in both runs
                worldA.SpawnBuildingDirect(2, "pillbox", new Int2(34, 31));
                worldB.SpawnBuildingDirect(2, "pillbox", new Int2(34, 31));
            }

            worldA.Step();
            worldB.Step();
            Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
        }
    }

    [Fact]
    public void WalledInUnits_TerminateCleanlyWithoutThrowingOrOscillating()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 33, mapWidth: 24, mapHeight: 24);

        // Seal a box around x = 4..8, y = 4..8
        for (int x = 3; x <= 9; x++)
        {
            world.Map.SetTerrainBlocked(new Int2(x, 3), true);
            world.Map.SetTerrainBlocked(new Int2(x, 9), true);
        }
        for (int y = 3; y <= 9; y++)
        {
            world.Map.SetTerrainBlocked(new Int2(3, y), true);
            world.Map.SetTerrainBlocked(new Int2(9, y), true);
        }

        var ids = new List<int>();
        for (int i = 0; i < 6; i++)
        {
            ids.Add(world.SpawnUnitDirect(1, "light_tank", new Int2(5 + (i % 3), 5 + (i / 3))).Id);
        }

        // Order them outside the sealed box
        world.EnqueueCommand(new MoveUnitsCommand(1, ids, new Int2(18, 18)));
        world.Run(10);

        Assert.All(world.Units, u =>
        {
            Assert.False(u.HasPath);
            Assert.True(world.Map.IsPassable(u.Pos.ToTile(rules.Sim.MilliPerTile)));
        });
    }
}
