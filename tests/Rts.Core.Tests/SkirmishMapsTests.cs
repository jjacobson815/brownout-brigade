using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// Validates the skirmish maps:
/// schema compliance, rotational symmetry, tick-0 ore visibility, path-length fairness within 5%,
/// and minimum 4-tile lane widths.
/// </summary>
public sealed class SkirmishMapsTests
{
    public static TheoryData<string, int, int, long> SkirmishMaps => new()
    {
        { "switchyard", 48, 48, 73_600L },
        { "spillway", 64, 64, 100_000L },
        { "gridiron_basin", 96, 96, 195_000L },
        { "rail_causeway", 48, 48, 60_800L },
        { "ring_road", 64, 64, 100_800L },
        { "three_locks", 64, 64, 92_800L },
        { "relay_corridor", 96, 96, 222_000L },
        { "twin_reservoirs", 96, 96, 212_000L },
        { "iron_beltway", 96, 96, 150_000L }
    };

    [Theory]
    [MemberData(nameof(SkirmishMaps))]
    public void SkirmishMap_LoadsAppliesAndMatchesExpectedDimensionsAndOre(string mapId, int width, int height, long expectedTotalOre)
    {
        var rules = TestRules.Load();
        string path = Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json");
        var map = MapDefinition.LoadFromFile(path, rules);

        Assert.Equal(mapId, map.Id);
        Assert.Equal(width, map.Width);
        Assert.Equal(height, map.Height);
        Assert.Equal(2, map.Starts.Count);

        var world = new SimWorld(rules, seed: 101, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);

        Assert.Equal(expectedTotalOre, world.Map.GetTotalOre());
        Assert.Equal(2, world.Buildings.Count);
        Assert.Contains(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        Assert.Contains(world.Buildings, b => b.OwnerId == 2 && b.DefId == "conyard");
    }

    [Theory]
    [MemberData(nameof(SkirmishMaps))]
    public void SkirmishMap_IsRotationallySymmetric_AndBothPlayersSeeFirstOreOnTickZero(string mapId, int width, int height, long _)
    {
        var rules = TestRules.Load();
        var map = MapDefinition.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json"), rules);
        var world = new SimWorld(rules, seed: 202, mapWidth: width, mapHeight: height, 1, 2);
        map.ApplyTo(world);

        // Exact 180-degree rotational symmetry for terrain and ore.
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var a = new Int2(x, y);
                var b = new Int2(width - 1 - x, height - 1 - y);
                Assert.Equal(world.Map.IsTerrainBlocked(a), world.Map.IsTerrainBlocked(b));
                Assert.Equal(world.Map.IsTerrainOpaque(a), world.Map.IsTerrainOpaque(b));
                Assert.Equal(world.Map.GetOre(a), world.Map.GetOre(b));
            }
        }

        // Both players must immediately see their starting ore patch on tick 0 (within 6..10 tiles of ConYard).
        foreach (int playerId in new[] { 1, 2 })
        {
            var snap = world.CreateSnapshotForPlayer(playerId);
            Assert.NotEmpty(snap.OreTiles);

            var cy = Assert.Single(world.Buildings, b => b.OwnerId == playerId && b.DefId == "conyard");
            long minDistSq = long.MaxValue;
            foreach (var oreTile in snap.OreTiles)
            {
                long distSq = cy.MinTileDistanceSquaredToFootprint(oreTile.Tile, new Int2(1, 1));
                if (distSq < minDistSq) minDistSq = distSq;
            }

            // 6..10 tiles away (and visible within ConYard sight range 8).
            Assert.InRange(minDistSq, 36L, 64L);
        }
    }

    [Theory]
    [MemberData(nameof(SkirmishMaps))]
    public void SkirmishMap_BothStartsHaveFairPathLengthsToFirstOreAndCenter_WithinFivePercent(string mapId, int width, int height, long _)
    {
        var rules = TestRules.Load();
        var map = MapDefinition.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json"), rules);
        var world = new SimWorld(rules, seed: 303, mapWidth: width, mapHeight: height, 1, 2);
        map.ApplyTo(world);

        var p1Cy = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        var p2Cy = Assert.Single(world.Buildings, b => b.OwnerId == 2 && b.DefId == "conyard");

        int p1OreCost = MinPathCostToNearestKnownOre(world, 1, p1Cy);
        int p2OreCost = MinPathCostToNearestKnownOre(world, 2, p2Cy);
        Assert.True(p1OreCost > 0 && p2OreCost > 0);
        AssertWithinFivePercent(p1OreCost, p2OreCost, $"{mapId} first-ore path");

        // Symmetric 2x2 center square for even-dimension maps.
        Int2[] centerTiles =
        [
            new(width / 2 - 1, height / 2 - 1),
            new(width / 2, height / 2 - 1),
            new(width / 2 - 1, height / 2),
            new(width / 2, height / 2)
        ];
        // Ring Road's middle is a mesa nobody can enter: its contested ground is the two ore fields on the ring.
        if (centerTiles.All(tile => !world.Map.IsPassable(tile)))
        {
            Assert.Equal("ring_road", mapId);
            centerTiles = [new(31, 11), new(32, 52)];
        }
        int p1MidCost = MinPathCostToAnyTile(world, p1Cy, centerTiles);
        int p2MidCost = MinPathCostToAnyTile(world, p2Cy, centerTiles);
        Assert.True(p1MidCost > 0 && p2MidCost > 0);
        AssertWithinFivePercent(p1MidCost, p2MidCost, $"{mapId} center path");
    }

    [Theory]
    [MemberData(nameof(SkirmishMaps))]
    public void SkirmishMap_AllLanesBetweenObstaclesAndBordersAreAtLeastFourTilesWide(string mapId, int width, int height, long _)
    {
        var rules = TestRules.Load();
        var map = MapDefinition.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json"), rules);
        var obstacles = map.Blocked.Concat(map.Opaque).ToArray();

        for (int i = 0; i < obstacles.Length; i++)
        {
            var r = obstacles[i];
            CheckMinGap(r.X, mapId, "west border");
            CheckMinGap(r.Y, mapId, "north border");
            CheckMinGap(width - (r.X + r.Width), mapId, "east border");
            CheckMinGap(height - (r.Y + r.Height), mapId, "south border");

            for (int j = i + 1; j < obstacles.Length; j++)
            {
                var o = obstacles[j];
                int gx = IntMath.Max(0, IntMath.Max(o.X - (r.X + r.Width), r.X - (o.X + o.Width)));
                int gy = IntMath.Max(0, IntMath.Max(o.Y - (r.Y + r.Height), r.Y - (o.Y + o.Height)));
                int gap = IntMath.Max(gx, gy);
                CheckMinGap(gap, mapId, $"obstacles {i} & {j}");
            }
        }
    }

    private static void CheckMinGap(int gap, string mapId, string label)
    {
        Assert.True(gap == 0 || gap >= 4, $"Map '{mapId}' has a narrow gap ({gap} tiles) at {label}.");
    }

    private static void AssertWithinFivePercent(int a, int b, string label)
    {
        int diff = IntMath.Abs(a - b);
        int max = IntMath.Max(a, b);
        Assert.True((long)diff * 100 <= (long)max * 5, $"{label} unfair: P1={a}, P2={b} (diff {diff}).");
    }

    private static int MinPathCostToNearestKnownOre(SimWorld world, int playerId, BuildingEntity cy)
    {
        var snap = world.CreateSnapshotForPlayer(playerId);
        int best = int.MaxValue;
        foreach (var ore in snap.OreTiles)
        {
            int cost = MinPathCostToTile(world, cy, ore.Tile);
            if (cost > 0 && cost < best) best = cost;
        }
        return best == int.MaxValue ? -1 : best;
    }

    private static int MinPathCostToAnyTile(SimWorld world, BuildingEntity cy, IReadOnlyList<Int2> targets)
    {
        int best = int.MaxValue;
        for (int i = 0; i < targets.Count; i++)
        {
            int cost = MinPathCostToTile(world, cy, targets[i]);
            if (cost > 0 && cost < best) best = cost;
        }
        return best == int.MaxValue ? -1 : best;
    }

    private static int MinPathCostToTile(SimWorld world, BuildingEntity cy, Int2 target)
    {
        var pathfinder = new AStarPathfinder();
        var waypoints = new List<Int2>();
        int best = int.MaxValue;
        Int2[] neighbors = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];

        for (int dy = 0; dy < cy.Def.Footprint.Y; dy++)
        {
            for (int dx = 0; dx < cy.Def.Footprint.X; dx++)
            {
                var cell = new Int2(cy.OriginTile.X + dx, cy.OriginTile.Y + dy);
                foreach (var step in neighbors)
                {
                    var start = cell + step;
                    if (!world.Map.IsPassable(start)) continue;
                    if (!pathfinder.TryFindPath(world.Map, start, target, waypoints)) continue;

                    int cost = PathOctileCost(start, waypoints);
                    if (cost < best) best = cost;
                }
            }
        }

        return best == int.MaxValue ? -1 : best;
    }

    private static int PathOctileCost(Int2 start, IReadOnlyList<Int2> waypoints)
    {
        int cost = 0;
        var cur = start;
        for (int i = 0; i < waypoints.Count; i++)
        {
            var next = waypoints[i];
            bool diag = next.X != cur.X && next.Y != cur.Y;
            cost += diag ? 14 : 10;
            cur = next;
        }
        return cost;
    }
}
