using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using Xunit;

namespace Rts.Core.Tests;

public sealed class FogSnapshotTests
{
    [Fact]
    public void CreateSnapshotForPlayer_FiltersHiddenUnits_AndRedactsEnemyEconomyAndOrders()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 42, mapWidth: 40, mapHeight: 40, 1, 2);

        world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(30, 30));
        var p1Scout = world.SpawnUnitDirect(1, "light_tank", new Int2(10, 10)); // sight 7
        var p2Visible = world.SpawnUnitDirect(2, "infantry", new Int2(14, 10)); // dist 4 -> visible
        var p2Hidden = world.SpawnUnitDirect(2, "heavy_tank", new Int2(30, 25)); // far -> hidden

        // Give enemy player private production & unit orders that must not leak.
        world.EnqueueCommand(new QueueBuildCommand(2, "power_plant"));
        world.EnqueueCommand(new AttackMoveCommand(2, [p2Visible.Id], new Int2(5, 5)));
        world.Step();

        var snap = world.CreateSnapshotForPlayer(1);

        Assert.Equal(1, snap.ViewerPlayerId);
        Assert.NotNull(snap.Visibility);
        Assert.Equal(40, snap.Visibility!.Width);
        Assert.Equal(40, snap.Visibility.Height);

        // Zero hidden enemy units leak.
        Assert.Contains(snap.Units, u => u.Id == p1Scout.Id);
        Assert.Contains(snap.Units, u => u.Id == p2Visible.Id);
        Assert.DoesNotContain(snap.Units, u => u.Id == p2Hidden.Id);

        // Visible enemy unit orders are redacted.
        var visibleEnemyUnitSnap = Assert.Single(snap.Units, u => u.Id == p2Visible.Id);
        Assert.Null(visibleEnemyUnitSnap.TargetEntityId);
        Assert.Null(visibleEnemyUnitSnap.AttackMoveGoal);

        // Enemy PlayerSnapshot economy & queues are redacted, keeping PlayerId and IsDefeated.
        var p1Snap = snap.GetPlayer(1);
        var p2Snap = snap.GetPlayer(2);
        Assert.NotNull(p1Snap);
        Assert.NotNull(p2Snap);
        Assert.True(p1Snap!.Credits > 0);
        Assert.Equal(0, p2Snap!.Credits);
        Assert.Equal(0, p2Snap.PowerProduced);
        Assert.Equal(0, p2Snap.PowerConsumed);
        Assert.Null(p2Snap.BuildingQueue.ActiveDefId);
        Assert.Empty(p2Snap.AvailableBuildings);
        Assert.Empty(p2Snap.AvailableUnits);
        Assert.False(p2Snap.IsDefeated);
    }

    [Fact]
    public void CreateSnapshotForPlayer_ShowsLiveAndRememberedBuildings_AndEvictsOnRescout()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 7, mapWidth: 40, mapHeight: 40, 1, 2);

        world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(34, 34));
        var enemyPower = world.SpawnBuildingDirect(2, "power_plant", new Int2(20, 20)); // 2x2
        var scout = world.SpawnUnitDirect(1, "infantry", new Int2(16, 20)); // sight 6 -> sees power_plant

        // Tick 0 snapshot works even before Step().
        var snapLive = world.CreateSnapshotForPlayer(1);
        var seenLive = Assert.Single(snapLive.Buildings, b => b.Id == enemyPower.Id);
        Assert.False(seenLive.IsRemembered);
        Assert.Equal(enemyPower.MaxHp, seenLive.Hp);

        // Move scout away so enemyPower enters Explored fog, then sell it in fog.
        scout.Pos = MilliPos.FromTileCenter(new Int2(2, 20), rules.Sim.MilliPerTile);
        world.Step();
        world.EnqueueCommand(new SellBuildingCommand(2, enemyPower.Id));
        world.Step();

        Assert.Null(world.GetBuilding(enemyPower.Id)); // Gone in authoritative sim.

        var snapFog = world.CreateSnapshotForPlayer(1);
        var ghost = Assert.Single(snapFog.Buildings, b => b.Id == enemyPower.Id);
        Assert.True(ghost.IsRemembered);
        Assert.Equal(enemyPower.MaxHp, ghost.Hp);

        // Re-scout the tile where enemyPower used to stand -> ghost is evicted.
        scout.Pos = MilliPos.FromTileCenter(new Int2(16, 20), rules.Sim.MilliPerTile);
        world.Step();

        var snapRescout = world.CreateSnapshotForPlayer(1);
        Assert.DoesNotContain(snapRescout.Buildings, b => b.Id == enemyPower.Id);
    }

    [Fact]
    public void CreateSnapshotForPlayer_HidesUnexploredOre_AndUnseenAttacks()
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 9, mapWidth: 48, mapHeight: 48, 1, 2, 3);

        world.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
        world.SpawnBuildingDirect(3, "conyard", new Int2(40, 2));

        // Ore near P1 (visible) and far away (unexplored).
        world.Map.SetOre(new Int2(6, 6), 500);
        world.Map.SetOre(new Int2(30, 30), 800);

        // Hidden fight between P2 and P3 far outside P1's sight.
        var p2Tank = world.SpawnUnitDirect(2, "light_tank", new Int2(35, 20));
        var p3Tank = world.SpawnUnitDirect(3, "light_tank", new Int2(37, 20));
        p2Tank.PreAim(p3Tank.Pos);

        world.Step();

        var omniscient = world.CreateSnapshot();
        Assert.NotEmpty(omniscient.RecentAttacks);
        Assert.Equal(2, omniscient.OreTiles.Count);

        var p1Snap = world.CreateSnapshotForPlayer(1);
        Assert.Empty(p1Snap.RecentAttacks); // Off-screen fight never leaks to P1.
        var visibleOre = Assert.Single(p1Snap.OreTiles);
        Assert.Equal(new Int2(6, 6), visibleOre.Tile);
    }

    [Fact]
    public void ComputeStateHash_IncludesVisibilityAndRememberedBuildingsDeterministically()
    {
        var rules = TestRules.Load();
        var w1 = new SimWorld(rules, seed: 99, mapWidth: 32, mapHeight: 32, 1, 2);
        var w2 = new SimWorld(rules, seed: 99, mapWidth: 32, mapHeight: 32, 1, 2);

        foreach (var w in new[] { w1, w2 })
        {
            w.SpawnBuildingDirect(1, "conyard", new Int2(2, 2));
            w.SpawnBuildingDirect(2, "conyard", new Int2(25, 25));
            w.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
        }

        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());

        // Add an opaque tile to w2 only -> visibility & opaque terrain diverge -> hash MUST differ.
        w2.Map.SetTerrainOpaque(new Int2(12, 10), true);
        Assert.NotEqual(w1.ComputeStateHash(), w2.ComputeStateHash());

        // Matching opaque tile restores exact hash equality.
        w1.Map.SetTerrainOpaque(new Int2(12, 10), true);
        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
    }
}
