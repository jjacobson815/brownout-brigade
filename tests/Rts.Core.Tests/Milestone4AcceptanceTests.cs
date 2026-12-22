using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class Milestone4AcceptanceTests
{
    [Fact]
    public void SkirmishReplay_ZeroHiddenLeakagePerTick_ForAllPlayers()
    {
        var rules = TestRules.Load();
        var world = BuildSkirmishWorld(rules, seed: 404);
        int milliPerTile = rules.Sim.MilliPerTile;

        for (int tick = 0; tick < 200; tick++)
        {
            world.Step();

            foreach (int viewerId in new[] { 1, 2 })
            {
                var snap = world.CreateSnapshotForPlayer(viewerId);
                Assert.Equal(viewerId, snap.ViewerPlayerId);
                Assert.NotNull(snap.Visibility);
                var vis = snap.Visibility!;

                // 1. Zero hidden enemy units leak.
                foreach (var u in snap.Units)
                {
                    if (u.OwnerId != viewerId)
                    {
                        Assert.Equal(VisibilityState.Visible, vis.GetState(u.Pos.ToTile(milliPerTile)));
                        Assert.Null(u.TargetEntityId);
                        Assert.Null(u.AttackMoveGoal);
                    }
                }

                // 2. Live enemy buildings have >=1 visible tile; remembered ghosts have 0 visible tiles & >=1 explored tile.
                foreach (var b in snap.Buildings)
                {
                    if (b.OwnerId == viewerId)
                    {
                        Assert.False(b.IsRemembered);
                        continue;
                    }

                    bool anyVisible = false;
                    bool anyExplored = false;
                    for (int dy = 0; dy < b.Footprint.Y; dy++)
                    {
                        for (int dx = 0; dx < b.Footprint.X; dx++)
                        {
                            var st = vis.GetState(new Int2(b.OriginTile.X + dx, b.OriginTile.Y + dy));
                            if (st == VisibilityState.Visible) anyVisible = true;
                            if (st != VisibilityState.Unexplored) anyExplored = true;
                        }
                    }

                    if (b.IsRemembered)
                    {
                        Assert.False(anyVisible);
                        Assert.True(anyExplored);
                    }
                    else
                    {
                        Assert.True(anyVisible);
                    }
                }

                // 3. No unexplored ore leaks.
                foreach (var ore in snap.OreTiles)
                {
                    Assert.NotEqual(VisibilityState.Unexplored, vis.GetState(ore.Tile));
                }

                // 4. No unseen fog-on-fog attacks leak.
                foreach (var atk in snap.RecentAttacks)
                {
                    bool allowed = atk.AttackerOwnerId == viewerId ||
                                   vis.GetState(atk.FromPos.ToTile(milliPerTile)) == VisibilityState.Visible ||
                                   vis.GetState(atk.ToPos.ToTile(milliPerTile)) == VisibilityState.Visible;
                    Assert.True(allowed);
                }

                // 5. Enemy PlayerSnapshot economy & queues are redacted.
                int enemyId = viewerId == 1 ? 2 : 1;
                var enemyPlayer = snap.GetPlayer(enemyId)!;
                Assert.Equal(0, enemyPlayer.Credits);
                Assert.Equal(0, enemyPlayer.PowerProduced);
                Assert.Equal(0, enemyPlayer.PowerConsumed);
                Assert.Null(enemyPlayer.BuildingQueue.ActiveDefId);
                Assert.Empty(enemyPlayer.AvailableBuildings);
                Assert.Empty(enemyPlayer.AvailableUnits);
            }
        }
    }

    [Fact]
    public void BuildingMemory_ReplacementInFog_UpdatesCleanlyOnRescout()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 505, mapWidth: 40, mapHeight: 40, 1, 2);

        world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(32, 32));
        var oldBarracks = world.SpawnBuildingDirect(2, "barracks", new Int2(20, 20)); // 2x2
        var scout = world.SpawnUnitDirect(1, "infantry", new Int2(16, 20)); // sees oldBarracks

        world.Step();
        Assert.Contains(world.CreateSnapshotForPlayer(1).Buildings, b => b.Id == oldBarracks.Id && !b.IsRemembered);

        // Move scout back into own base -> oldBarracks enters fog.
        scout.Pos = MilliPos.FromTileCenter(new Int2(2, 20), rules.Sim.MilliPerTile);
        world.Step();

        // In fog: sell oldBarracks and build a new power_plant on the exact same origin tile.
        world.EnqueueCommand(new SellBuildingCommand(2, oldBarracks.Id));
        world.Step();
        var newPower = world.SpawnBuildingDirect(2, "power_plant", new Int2(20, 20));
        world.Step();

        // While fogged, P1 still sees ONLY the remembered oldBarracks ghost, NOT newPower.
        var fogSnap = world.CreateSnapshotForPlayer(1);
        Assert.Contains(fogSnap.Buildings, b => b.Id == oldBarracks.Id && b.IsRemembered && b.DefId == "barracks");
        Assert.DoesNotContain(fogSnap.Buildings, b => b.Id == newPower.Id);

        // Re-scout -> oldBarracks ghost is evicted and newPower is discovered live.
        scout.Pos = MilliPos.FromTileCenter(new Int2(16, 20), rules.Sim.MilliPerTile);
        world.Step();

        var rescoutSnap = world.CreateSnapshotForPlayer(1);
        Assert.DoesNotContain(rescoutSnap.Buildings, b => b.Id == oldBarracks.Id);
        Assert.Contains(rescoutSnap.Buildings, b => b.Id == newPower.Id && !b.IsRemembered && b.DefId == "power_plant");
    }

    [Fact]
    public void Determinism_DualWorldsMatchEveryTick_AndHashDetectsExploredFogDivergence()
    {
        var rules = TestRules.Load();
        var w1 = BuildSkirmishWorld(rules, seed: 777);
        var w2 = BuildSkirmishWorld(rules, seed: 777);

        for (int tick = 1; tick <= 250; tick++)
        {
            w1.Step();
            w2.Step();
            if (tick % 25 == 0)
            {
                Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
            }
        }
        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());

        // Sensitivity check: two worlds with identical live entities, except world B previously explored extra tiles.
        var a = new SimWorld(rules, seed: 888, mapWidth: 32, mapHeight: 32, 1, 2);
        var b = new SimWorld(rules, seed: 888, mapWidth: 32, mapHeight: 32, 1, 2);

        a.SpawnUnitDirect(1, "infantry", new Int2(5, 5));
        var unitB = b.SpawnUnitDirect(1, "infantry", new Int2(5, 5));
        a.Step();
        b.Step();
        Assert.Equal(a.ComputeStateHash(), b.ComputeStateHash());

        // Temporarily scout (20, 20) in world B, then return unitB to exact same (5, 5) tile.
        var savedPos = unitB.Pos;
        unitB.Pos = MilliPos.FromTileCenter(new Int2(20, 20), rules.Sim.MilliPerTile);
        b.Step();
        unitB.Pos = savedPos;
        a.Step();
        a.Step();
        b.Step();

        // Even with identical entity positions/HP/ticks, Explored fog history differs -> hashes MUST differ.
        Assert.Equal(a.CurrentTick, b.CurrentTick);
        Assert.Equal(a.Units[0].Pos, b.Units[0].Pos);
        Assert.NotEqual(a.ComputeStateHash(), b.ComputeStateHash());
    }

    [Fact]
    public void VisionSystem_SteadyStateUpdateAll_IsZeroAllocation()
    {
        var rules = TestRules.Load();
        var map = new GridMap(64, 64);
        map.SetTerrainOpaque(new Int2(15, 10), true);
        map.SetTerrainOpaque(new Int2(15, 11), true);
        map.SetTerrainOpaque(new Int2(15, 12), true);

        var players = new List<PlayerState>
        {
            new(1, 5000),
            new(2, 5000)
        };
        var grids = new Dictionary<int, VisibilityGrid>
        {
            [1] = new(64, 64),
            [2] = new(64, 64)
        };

        var units = new List<UnitEntity>
        {
            new(1, 1, "light_tank", rules.GetUnit("light_tank"), MilliPos.FromTileCenter(new Int2(12, 10), rules.Sim.MilliPerTile)),
            new(2, 1, "infantry", rules.GetUnit("infantry"), MilliPos.FromTileCenter(new Int2(20, 20), rules.Sim.MilliPerTile)),
            new(3, 2, "heavy_tank", rules.GetUnit("heavy_tank"), MilliPos.FromTileCenter(new Int2(18, 10), rules.Sim.MilliPerTile))
        };
        var buildings = new List<BuildingEntity>
        {
            new(10, 1, "conyard", rules.GetBuilding("conyard"), new Int2(4, 4)),
            new(11, 2, "barracks", rules.GetBuilding("barracks"), new Int2(16, 10)),
            new(12, 2, "conyard", rules.GetBuilding("conyard"), new Int2(50, 50))
        };

        // Warm up once so List<RememberedBuilding> capacity is allocated.
        VisionSystem.UpdateAll(players, grids, units, buildings, map, rules.Sim.MilliPerTile);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            buildings[1].Hp = 600 - (i % 50); // Mutating visible enemy HP must still allocate 0 bytes!
            VisionSystem.UpdateAll(players, grids, units, buildings, map, rules.Sim.MilliPerTile);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, after - before);
    }

    private static SimWorld BuildSkirmishWorld(Rts.Core.Rules.RulesDatabase rules, ulong seed)
    {
        var world = new SimWorld(rules, seed: seed, mapWidth: 48, mapHeight: 48, 1, 2);

        // Add an opaque ridge in the center of the map with two passes around it.
        for (int y = 16; y <= 30; y++)
        {
            world.Map.SetTerrainOpaque(new Int2(24, y), true);
            world.Map.SetTerrainBlocked(new Int2(24, y), true);
        }

        world.Map.SetOre(new Int2(8, 12), 1000);
        world.Map.SetOre(new Int2(38, 36), 1000);

        world.SpawnBuildingDirect(1, "conyard", new Int2(3, 3));
        world.SpawnBuildingDirect(1, "barracks", new Int2(8, 3));
        world.SpawnBuildingDirect(2, "conyard", new Int2(42, 42));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(36, 42));

        var p1Tank1 = world.SpawnUnitDirect(1, "light_tank", new Int2(12, 12));
        var p1Tank2 = world.SpawnUnitDirect(1, "heavy_tank", new Int2(12, 14));
        var p1Reserve = world.SpawnUnitDirect(1, "infantry", new Int2(4, 10));

        var p2Tank1 = world.SpawnUnitDirect(2, "light_tank", new Int2(34, 34));
        var p2Tank2 = world.SpawnUnitDirect(2, "heavy_tank", new Int2(34, 32));
        var p2Reserve = world.SpawnUnitDirect(2, "rocket_infantry", new Int2(42, 36));

        world.EnqueueCommand(new AttackMoveCommand(1, [p1Tank1.Id, p1Tank2.Id], new Int2(36, 34)));
        world.EnqueueCommand(new AttackMoveCommand(2, [p2Tank1.Id, p2Tank2.Id], new Int2(12, 14)));
        world.EnqueueCommand(new MoveUnitsCommand(1, [p1Reserve.Id], new Int2(6, 16)));
        world.EnqueueCommand(new MoveUnitsCommand(2, [p2Reserve.Id], new Int2(40, 30)));
        world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
        world.EnqueueCommand(new QueueBuildCommand(2, "barracks"));

        return world;
    }
}
