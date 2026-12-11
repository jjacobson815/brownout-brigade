namespace Rts.Core.Math;

/// <summary>
/// Continuous integer position in milli-tiles (1000 = 1.0 tile).
/// </summary>
public readonly record struct MilliPos(int X, int Y)
{
    public static readonly MilliPos Zero = new(0, 0);

    public static MilliPos FromTileCenter(Int2 tile, int milliPerTile)
    {
        int half = milliPerTile / 2;
        return new MilliPos(tile.X * milliPerTile + half, tile.Y * milliPerTile + half);
    }

    public static MilliPos FromTileOrigin(Int2 tile, int milliPerTile)
    {
        return new MilliPos(tile.X * milliPerTile, tile.Y * milliPerTile);
    }

    public Int2 ToTile(int milliPerTile)
    {
        return new Int2(IntMath.FloorDiv(X, milliPerTile), IntMath.FloorDiv(Y, milliPerTile));
    }

    public long DistanceSquared(MilliPos other)
    {
        long dx = X - other.X;
        long dy = Y - other.Y;
        return dx * dx + dy * dy;
    }

    public int Distance(MilliPos other)
    {
        return IntMath.ISqrt(DistanceSquared(other));
    }

    public static MilliPos operator +(MilliPos a, MilliPos b) => new(a.X + b.X, a.Y + b.Y);

    public static MilliPos operator -(MilliPos a, MilliPos b) => new(a.X - b.X, a.Y - b.Y);

    public override string ToString() => $"({X}, {Y})m";
}
