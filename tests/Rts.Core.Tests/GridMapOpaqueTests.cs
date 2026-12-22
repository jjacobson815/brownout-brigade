using Rts.Core.Math;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public sealed class GridMapOpaqueTests
{
    [Fact]
    public void OpaqueTerrain_DefaultsFalse_TracksCountAndTopologyVersion()
    {
        var map = new GridMap(16, 16);
        var tile = new Int2(4, 5);

        Assert.False(map.HasOpaqueTerrain);
        Assert.Equal(0, map.OpaqueTileCount);
        Assert.False(map.IsTerrainOpaque(tile));
        Assert.False(map.IsTerrainOpaque(new Int2(-1, 0)));
        Assert.False(map.IsTerrainOpaque(new Int2(16, 0)));

        int v0 = map.TopologyVersion;
        map.SetTerrainOpaque(tile, true);
        Assert.True(map.HasOpaqueTerrain);
        Assert.Equal(1, map.OpaqueTileCount);
        Assert.True(map.IsTerrainOpaque(tile));
        Assert.True(map.IsPassable(tile)); // Opacity is orthogonal to passability.
        Assert.Equal(v0 + 1, map.TopologyVersion);

        // Setting identical value does not bump TopologyVersion or double-count.
        map.SetTerrainOpaque(tile, true);
        Assert.Equal(1, map.OpaqueTileCount);
        Assert.Equal(v0 + 1, map.TopologyVersion);

        // Clearing reverts count and bumps TopologyVersion.
        map.SetTerrainOpaque(tile, false);
        Assert.False(map.HasOpaqueTerrain);
        Assert.Equal(0, map.OpaqueTileCount);
        Assert.False(map.IsTerrainOpaque(tile));
        Assert.Equal(v0 + 2, map.TopologyVersion);
    }

    [Fact]
    public void SetTerrainOpaque_OutOfBounds_Throws()
    {
        var map = new GridMap(8, 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => map.SetTerrainOpaque(new Int2(8, 0), true));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.SetTerrainOpaque(new Int2(0, -1), true));
    }
}
