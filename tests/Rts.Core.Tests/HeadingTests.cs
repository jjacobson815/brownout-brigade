using Rts.Core.Math;
using Xunit;

namespace Rts.Core.Tests;

public sealed class HeadingTests
{
    private static readonly Heading East = new(Heading.Scale, 0);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(-3, 7)]
    [InlineData(64_000, -64_000)]
    [InlineData(-8_000_000, 5)]
    public void FromVector_HasUnitLength_ForShortAndLongVectors(long dx, long dy)
    {
        var heading = Heading.FromVector(dx, dy, Heading.South);
        int length = IntMath.ISqrt((long)heading.X * heading.X + (long)heading.Y * heading.Y);
        Assert.InRange(length, Heading.Scale - 3, Heading.Scale);
    }

    [Fact]
    public void FromVector_WithoutDirection_KeepsFallback() => Assert.Equal(East, Heading.FromVector(0, 0, East));

    [Fact]
    public void TurnToward_IsRateLimited_AndEndsExactlyOnTarget()
    {
        // 100 per 1000 is about 5.7 degrees, so a quarter turn takes 15 or 16 ticks.
        var heading = Heading.South;
        int ticks = 0;
        while (heading != East)
        {
            heading = heading.TurnToward(East, 100);
            Assert.InRange(++ticks, 1, 16);
        }
        Assert.InRange(ticks, 15, 16);
    }

    [Fact]
    public void TurnToward_DirectlyBehind_StillTurns()
    {
        var heading = Heading.South;
        for (int i = 0; i < 40; i++) heading = heading.TurnToward(new Heading(0, -Heading.Scale), 100);
        Assert.Equal(new Heading(0, -Heading.Scale), heading);
    }

    [Fact]
    public void AlongAndAcross_SplitAnOffset()
    {
        Assert.Equal(500, East.Along(500, 200));
        Assert.Equal(200, East.Across(500, 200));
        Assert.Equal(-500, East.Along(-500, 200));
    }
}
