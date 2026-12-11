namespace Rts.Core.Math;

/// <summary>
/// Pure integer math helpers for deterministic simulation without floating-point operations.
/// </summary>
public static class IntMath
{
    public static int Abs(int value) => value < 0 ? -value : value;

    public static long Abs(long value) => value < 0 ? -value : value;

    public static int Min(int a, int b) => a < b ? a : b;

    public static int Max(int a, int b) => a > b ? a : b;

    public static int Clamp(int value, int min, int max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    /// <summary>
    /// Exact floor division supporting negative numerators.
    /// </summary>
    public static int FloorDiv(int numerator, int denominator)
    {
        if (denominator <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(denominator), "Denominator must be positive.");
        }

        int q = numerator / denominator;
        int r = numerator % denominator;
        if (r != 0 && numerator < 0)
        {
            q--;
        }
        return q;
    }

    /// <summary>
    /// Returns floor(sqrt(value)) using deterministic integer Newton-Raphson.
    /// </summary>
    public static int ISqrt(long value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Cannot take integer square root of negative value.");
        }

        if (value == 0)
        {
            return 0;
        }

        if (value <= 3)
        {
            return 1;
        }

        long x = value;
        long y = (x + 1) >> 1;
        while (y < x)
        {
            x = y;
            y = (x + value / x) >> 1;
        }

        return (int)x;
    }
}
