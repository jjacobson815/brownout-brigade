using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class VisionSystemTests
{
    [Fact]
    public void ExactIntegerCircle_UnitRevealsTilesWithinRadiusSquaredOnly()
    {
        var rules = TestRules.Load();
        var map = new GridMap(32, 32);
        var grid = new VisibilityGrid(32, 32);
        var unitDef = rules.GetUnit("infantry"); // sightRangeTiles = 6
        var origin = new Int2(16, 16);
        var unit = new UnitEntity(1, 1, "infantry", unitDef, MilliPos.FromTileCenter(origin, rules.Sim.MilliPerTile));

        VisionSystem.UpdatePlayer(1, grid, [unit], [], map, rules.Sim.MilliPerTile);

        int r = unitDef.SightRangeTiles;
        int rSq = r * r;
        for (int y = 0; y < map.Height; y++)
        {
            for (int x = 0; x < map.Width; x++)
            {
                int dx = x - origin.X;
                int dy = y - origin.Y;
                var expected = dx * dx + dy * dy <= rSq
                    ? VisibilityState.Visible
                    : VisibilityState.Unexplored;
                Assert.Equal(expected, grid.GetState(x, y));
            }
        }
    }

    [Fact]
    public void MultiTileBuilding_RevealsSymmetricallyAroundFootprint()
    {
        var rules = TestRules.Load();
        var map = new GridMap(32, 32);
        var grid = new VisibilityGrid(32, 32);
        var ppDef = rules.GetBuilding("power_plant"); // 2x2, sightRangeTiles = 5
        var origin = new Int2(14, 14);
        var building = new BuildingEntity(1, 1, "power_plant", ppDef, origin);

        VisionSystem.UpdatePlayer(1, grid, [], [building], map, rules.Sim.MilliPerTile);

        // Exact symmetric extremes from 2x2 footprint [14..15] x [14..15] at radius 5:
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(9, 14)));   // left edge
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(20, 15)));  // right edge
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(14, 9)));   // top edge
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(15, 20)));  // bottom edge

        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(8, 14)));
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(21, 15)));
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(14, 8)));
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(15, 21)));
    }

    [Fact]
    public void VisibilityTransitions_UnexploredToVisibleToExploredToVisible()
    {
        var rules = TestRules.Load();
        var map = new GridMap(32, 32);
        var grid = new VisibilityGrid(32, 32);
        var def = rules.GetUnit("infantry");
        var unit = new UnitEntity(1, 1, "infantry", def, MilliPos.FromTileCenter(new Int2(5, 5), rules.Sim.MilliPerTile));

        var probe = new Int2(5, 5);
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(probe));

        VisionSystem.UpdatePlayer(1, grid, [unit], [], map, rules.Sim.MilliPerTile);
        Assert.Equal(VisibilityState.Visible, grid.GetState(probe));

        // Move unit far away -> probe demotes to Explored (never back to Unexplored).
        unit.Pos = MilliPos.FromTileCenter(new Int2(25, 25), rules.Sim.MilliPerTile);
        VisionSystem.UpdatePlayer(1, grid, [unit], [], map, rules.Sim.MilliPerTile);
        Assert.Equal(VisibilityState.Explored, grid.GetState(probe));
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(25, 25)));

        // Return unit -> probe becomes Visible again.
        unit.Pos = MilliPos.FromTileCenter(new Int2(6, 5), rules.Sim.MilliPerTile);
        VisionSystem.UpdatePlayer(1, grid, [unit], [], map, rules.Sim.MilliPerTile);
        Assert.Equal(VisibilityState.Visible, grid.GetState(probe));
    }

    [Fact]
    public void OpaqueTerrain_BlocksTilesBehindWall_RevealsWallItself_AndIsSymmetric()
    {
        var rules = TestRules.Load();
        var map = new GridMap(24, 24);
        // Vertical opaque wall at x = 10, y = 4..16.
        for (int y = 4; y <= 16; y++)
        {
            map.SetTerrainOpaque(new Int2(10, y), true);
        }

        var grid = new VisibilityGrid(24, 24);
        var def = rules.GetUnit("light_tank"); // sightRangeTiles = 7
        var scout = new UnitEntity(1, 1, "light_tank", def, MilliPos.FromTileCenter(new Int2(8, 10), rules.Sim.MilliPerTile));

        VisionSystem.UpdatePlayer(1, grid, [scout], [], map, rules.Sim.MilliPerTile);

        // Wall tile itself is visible; tiles directly behind it remain unexplored.
        Assert.Equal(VisibilityState.Visible, grid.GetState(new Int2(10, 10)));
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(11, 10)));
        Assert.Equal(VisibilityState.Unexplored, grid.GetState(new Int2(13, 10)));

        // Verify strict LOS symmetry across arbitrary tile pairs on this map.
        for (int y0 = 6; y0 <= 14; y0 += 2)
        {
            for (int x0 = 6; x0 <= 14; x0 += 2)
            {
                var a = new Int2(x0, y0);
                for (int y1 = 6; y1 <= 14; y1 += 2)
                {
                    for (int x1 = 6; x1 <= 14; x1 += 2)
                    {
                        var b = new Int2(x1, y1);
                        Assert.Equal(
                            VisionSystem.HasLineOfSight(map, a, b),
                            VisionSystem.HasLineOfSight(map, b, a));
                    }
                }
            }
        }
    }

    [Fact]
    public void OpaqueTerrain_DiagonalWallSealsCornerPeeking()
    {
        var map = new GridMap(10, 10);
        map.SetTerrainOpaque(new Int2(5, 4), true);
        map.SetTerrainOpaque(new Int2(4, 5), true);

        Assert.False(VisionSystem.HasLineOfSight(map, new Int2(4, 4), new Int2(5, 5)));
        Assert.False(VisionSystem.HasLineOfSight(map, new Int2(5, 5), new Int2(4, 4)));
        Assert.False(VisionSystem.HasLineOfSight(map, new Int2(3, 3), new Int2(6, 6)));
    }

    [Fact]
    public void RememberedBuilding_FreezesInFogAndEvictsWhenRescoutedAfterDestruction()
    {
        var rules = TestRules.Load();
        var map = new GridMap(32, 32);
        var grid = new VisibilityGrid(32, 32);
        var scoutDef = rules.GetUnit("infantry"); // sight 6
        var barracksDef = rules.GetBuilding("barracks"); // 2x2, maxHp 600

        var scout = new UnitEntity(1, 1, "infantry", scoutDef, MilliPos.FromTileCenter(new Int2(10, 10), rules.Sim.MilliPerTile));
        var enemyBarracks = new BuildingEntity(2, 2, "barracks", barracksDef, new Int2(14, 10));
        enemyBarracks.Hp = 450;

        var buildings = new List<BuildingEntity> { enemyBarracks };

        // 1. Discover while visible.
        VisionSystem.UpdatePlayer(1, grid, [scout], buildings, map, rules.Sim.MilliPerTile);
        Assert.True(grid.TryGetRememberedBuilding(2, out var mem1));
        Assert.Equal(450, mem1.Hp);

        // 2. Move scout out of range -> building enters fog; damage & destroy it while unseen.
        scout.Pos = MilliPos.FromTileCenter(new Int2(2, 2), rules.Sim.MilliPerTile);
        VisionSystem.UpdatePlayer(1, grid, [scout], buildings, map, rules.Sim.MilliPerTile);

        enemyBarracks.Hp = 100;
        VisionSystem.UpdatePlayer(1, grid, [scout], buildings, map, rules.Sim.MilliPerTile);
        Assert.True(grid.TryGetRememberedBuilding(2, out var memFogDamaged));
        Assert.Equal(450, memFogDamaged.Hp); // Frozen; does NOT leak live HP drop!

        buildings.Clear(); // Destroyed in fog.
        VisionSystem.UpdatePlayer(1, grid, [scout], buildings, map, rules.Sim.MilliPerTile);
        Assert.True(grid.TryGetRememberedBuilding(2, out var memFogDestroyed));
        Assert.Equal(450, memFogDestroyed.Hp); // Ghost persists while fogged!

        // 3. Re-scout a single corner tile of the old 2x2 footprint -> ghost is evicted.
        scout.Pos = MilliPos.FromTileCenter(new Int2(9, 10), rules.Sim.MilliPerTile); // dist 5 to (14,10) <= 6
        VisionSystem.UpdatePlayer(1, grid, [scout], buildings, map, rules.Sim.MilliPerTile);
        Assert.False(grid.TryGetRememberedBuilding(2, out _));
        Assert.Empty(grid.RememberedBuildings);
    }
}
