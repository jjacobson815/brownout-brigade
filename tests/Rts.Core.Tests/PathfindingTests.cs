using Rts.Core.Math;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class PathfindingTests
{
    [Fact]
    public void TryFindPath_DoesNotCutCornersAroundOccupiedBuildingTiles()
    {
        var map = new GridMap(16, 16);
        // Place a 2x2 building at (5, 5)..(6, 6)
        map.SetBuildingOccupancy(1, new Int2(5, 5), new Int2(2, 2));

        var pathfinder = new AStarPathfinder();
        var waypoints = new List<Int2>();

        // Path from (4, 5) to (5, 4) would be a 1-step diagonal if corner-cutting were allowed,
        // because (5, 5) is blocked. With strict no-corner-cutting, it MUST go via (4, 4).
        bool found = pathfinder.TryFindPath(map, new Int2(4, 5), new Int2(5, 4), waypoints);

        Assert.True(found);
        Assert.Equal(2, waypoints.Count);
        Assert.Equal(new Int2(4, 4), waypoints[0]);
        Assert.Equal(new Int2(5, 4), waypoints[1]);
    }

    [Fact]
    public void TryFindPath_BlockedGoal_ReturnsFalseUnlessAdjacentAllowed()
    {
        var map = new GridMap(16, 16);
        map.SetBuildingOccupancy(1, new Int2(6, 6), new Int2(2, 2));

        var pathfinder = new AStarPathfinder();
        var waypoints = new List<Int2>();

        Assert.False(pathfinder.TryFindPath(map, new Int2(2, 6), new Int2(6, 6), waypoints));
        Assert.True(pathfinder.TryFindPath(map, new Int2(2, 6), new Int2(6, 6), waypoints, allowAdjacentToBlockedGoal: true));
        Assert.NotEmpty(waypoints);
        Assert.Equal(1, waypoints[^1].ChebyshevDistance(new Int2(6, 6)));
    }
}
