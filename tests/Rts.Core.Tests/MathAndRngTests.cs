using Rts.Core.Math;
using Xunit;

namespace Rts.Core.Tests;

public sealed class MathAndRngTests
{
    [Fact]
    public void IntMath_ISqrt_ReturnsExactFloorSqrt()
    {
        Assert.Equal(0, IntMath.ISqrt(0));
        Assert.Equal(1, IntMath.ISqrt(1));
        Assert.Equal(1, IntMath.ISqrt(3));
        Assert.Equal(2, IntMath.ISqrt(4));
        Assert.Equal(3, IntMath.ISqrt(15));
        Assert.Equal(1000, IntMath.ISqrt(1_000_000));
        Assert.Equal(1000, IntMath.ISqrt(1_002_000));
    }

    [Fact]
    public void MilliPos_TileConversion_HandlesNegativeCoordinatesWithFloor()
    {
        var center = MilliPos.FromTileCenter(new Int2(3, 4), 1000);
        Assert.Equal(new MilliPos(3500, 4500), center);
        Assert.Equal(new Int2(3, 4), center.ToTile(1000));

        var negative = new MilliPos(-1, -1001);
        Assert.Equal(new Int2(-1, -2), negative.ToTile(1000));
    }

    [Fact]
    public void SimRng_SameSeed_ProducesIdenticalSequence()
    {
        var a = new SimRng(42);
        var b = new SimRng(42);

        for (int i = 0; i < 100; i++)
        {
            Assert.Equal(a.NextUInt64(), b.NextUInt64());
            Assert.Equal(a.NextInt(-50, 50), b.NextInt(-50, 50));
        }
    }
}
