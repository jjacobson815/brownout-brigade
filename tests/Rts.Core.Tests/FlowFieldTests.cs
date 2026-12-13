using Rts.Core.Math;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class FlowFieldTests
{
    [Fact]
    public void FlowField_DoesNotCutCornersAroundBuildingFootprint()
    {
        var map = new GridMap(16, 16);
        map.SetBuildingOccupancy(1, new Int2(5, 5), new Int2(2, 2));

        var cache = new FlowFieldCache();
        var field = cache.GetOrBuild(map, new Int2(5, 4), currentTick: 0);

        // From (4, 5) to (5, 4): (5, 5) is blocked, so a direct diagonal (1, -1) would cut the corner.
        // Direction MUST go North to (4, 4), then East to (5, 4).
        Int2 step1 = field.GetDirection(new Int2(4, 5));
        Assert.Equal(new Int2(0, -1), step1);
        Int2 mid = new Int2(4, 5) + step1;
        Assert.Equal(new Int2(4, 4), mid);

        Int2 step2 = field.GetDirection(mid);
        Assert.Equal(new Int2(1, 0), step2);
        Assert.Equal(new Int2(5, 4), mid + step2);
        Assert.Equal(Int2.Zero, field.GetDirection(new Int2(5, 4)));
    }

    [Fact]
    public void FlowField_NavigatesAroundWallAndThroughChokepoint()
    {
        var map = new GridMap(20, 20);
        // Vertical wall at x = 10 with a 2-tile chokepoint at y = 9..10
        for (int y = 0; y < 20; y++)
        {
            if (y is 9 or 10) continue;
            map.SetTerrainBlocked(new Int2(10, y), true);
        }

        var cache = new FlowFieldCache();
        var goal = new Int2(16, 16);
        var field = cache.GetOrBuild(map, goal, currentTick: 1);

        // Trace from (2, 2) by repeatedly following GetDirection; verify zero corner-cutting and goal reached
        var cur = new Int2(2, 2);
        int steps = 0;
        while (cur != goal && steps < 200)
        {
            Int2 dir = field.GetDirection(cur);
            Assert.NotEqual(Int2.Zero, dir);
            Int2 next = cur + dir;
            Assert.True(map.IsPassable(next));
            if (dir.X != 0 && dir.Y != 0)
            {
                Assert.True(map.IsPassable(new Int2(cur.X + dir.X, cur.Y)));
                Assert.True(map.IsPassable(new Int2(cur.X, cur.Y + dir.Y)));
            }
            Assert.True(field.GetIntegration(next) < field.GetIntegration(cur));
            cur = next;
            steps++;
        }

        Assert.Equal(goal, cur);
    }

    [Fact]
    public void FlowField_MarksUnreachableIslandAsUnreachable()
    {
        var map = new GridMap(12, 12);
        for (int y = 0; y < 12; y++)
        {
            map.SetTerrainBlocked(new Int2(6, y), true);
        }

        var cache = new FlowFieldCache();
        var field = cache.GetOrBuild(map, new Int2(9, 5), currentTick: 0);

        Assert.Equal(0, field.GetIntegration(new Int2(9, 5)));
        Assert.Equal(FlowField.Unreachable, field.GetIntegration(new Int2(2, 5)));
        Assert.Equal(Int2.Zero, field.GetDirection(new Int2(2, 5)));
    }

    [Fact]
    public void TopologyVersion_IncrementsOnPassabilityChange_AndInvalidatesCache()
    {
        var map = new GridMap(16, 16);
        int v0 = map.TopologyVersion;

        // No-op terrain clear does not bump version
        map.SetTerrainBlocked(new Int2(5, 5), false);
        Assert.Equal(v0, map.TopologyVersion);

        var cache = new FlowFieldCache(maxEntries: 4);
        var goal = new Int2(12, 5);
        var f1 = cache.GetOrBuild(map, goal, currentTick: 1);
        Assert.Equal(1, cache.BuildCount);

        // Repeated lookup hits cache
        var f1Again = cache.GetOrBuild(map, goal, currentTick: 2);
        Assert.Same(f1, f1Again);
        Assert.Equal(1, cache.BuildCount);

        // Placing a building bumps TopologyVersion and triggers rebuild
        map.SetBuildingOccupancy(7, new Int2(8, 4), new Int2(2, 3));
        Assert.True(map.TopologyVersion > v0);

        var f2 = cache.GetOrBuild(map, goal, currentTick: 3);
        Assert.Equal(2, cache.BuildCount);
        Assert.Equal(map.TopologyVersion, f2.TopologyVersion);
        Assert.Equal(FlowField.Unreachable, f2.GetIntegration(new Int2(8, 5)));

        // Clearing the building bumps TopologyVersion again and restores passability
        int v1 = map.TopologyVersion;
        map.ClearBuildingOccupancy(7, new Int2(8, 4), new Int2(2, 3));
        Assert.True(map.TopologyVersion > v1);

        var f3 = cache.GetOrBuild(map, goal, currentTick: 4);
        Assert.Equal(3, cache.BuildCount);
        Assert.NotEqual(FlowField.Unreachable, f3.GetIntegration(new Int2(8, 5)));
    }

    [Fact]
    public void FlowFieldCache_EvictsLeastRecentlyUsedDeterministically()
    {
        var map = new GridMap(16, 16);
        var cache = new FlowFieldCache(maxEntries: 2);

        cache.GetOrBuild(map, new Int2(2, 2), currentTick: 1);
        cache.GetOrBuild(map, new Int2(10, 10), currentTick: 2);
        Assert.Equal(2, cache.CachedCount);
        Assert.Equal(2, cache.BuildCount);

        // Refresh (2, 2) so (10, 10) becomes LRU
        cache.GetOrBuild(map, new Int2(2, 2), currentTick: 5);
        Assert.Equal(2, cache.BuildCount);

        // Requesting a 3rd goal evicts (10, 10), keeping (2, 2)
        cache.GetOrBuild(map, new Int2(14, 2), currentTick: 6);
        Assert.Equal(2, cache.CachedCount);
        Assert.Equal(3, cache.BuildCount);

        // (2, 2) is still cached (hit), (10, 10) must rebuild (miss)
        cache.GetOrBuild(map, new Int2(2, 2), currentTick: 7);
        Assert.Equal(3, cache.BuildCount);

        cache.GetOrBuild(map, new Int2(10, 10), currentTick: 8);
        Assert.Equal(4, cache.BuildCount);
    }
}
