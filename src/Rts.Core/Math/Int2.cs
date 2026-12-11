namespace Rts.Core.Math;

/// <summary>
/// Two-dimensional integer grid coordinate with deterministic Y-then-X ordering.
/// </summary>
public readonly record struct Int2(int X, int Y) : IComparable<Int2>
{
    public static readonly Int2 Zero = new(0, 0);

    public static Int2 operator +(Int2 a, Int2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Int2 operator -(Int2 a, Int2 b) => new(a.X - b.X, a.Y - b.Y);

    public static Int2 operator *(Int2 a, int scalar) => new(a.X * scalar, a.Y * scalar);

    public int ManhattanDistance(Int2 other) => IntMath.Abs(X - other.X) + IntMath.Abs(Y - other.Y);

    public int ChebyshevDistance(Int2 other) => IntMath.Max(IntMath.Abs(X - other.X), IntMath.Abs(Y - other.Y));

    public long DistanceSquared(Int2 other)
    {
        long dx = X - other.X;
        long dy = Y - other.Y;
        return dx * dx + dy * dy;
    }

    public int CompareTo(Int2 other)
    {
        int yCmp = Y.CompareTo(other.Y);
        return yCmp != 0 ? yCmp : X.CompareTo(other.X);
    }

    public override string ToString() => $"({X}, {Y})";
}
