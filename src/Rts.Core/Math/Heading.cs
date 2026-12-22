namespace Rts.Core.Math;

/// <summary>
/// Integer direction vector of length <see cref="Scale"/>. Turning at a limited rate needs no trigonometry: a turn rate is
/// how far the nose moves sideways per 1000 forward each tick, so 100 is about 5.7 degrees per tick.
/// </summary>
public readonly record struct Heading(int X, int Y)
{
    public const int Scale = 4096;
    private const int TurnRateScale = 1000;

    /// <summary>+Y, the way models face and the way units spawn.</summary>
    public static readonly Heading South = new(0, Scale);

    /// <summary>Normalizes a vector, or returns <paramref name="fallback"/> when it has no direction.</summary>
    public static Heading FromVector(long dx, long dy, Heading fallback)
    {
        if (dx == 0 && dy == 0)
        {
            return fallback;
        }

        // The integer square root is only accurate for long vectors, so stretch short ones first.
        if (IntMath.Abs(dx) < Scale * 16L && IntMath.Abs(dy) < Scale * 16L)
        {
            dx *= Scale;
            dy *= Scale;
        }

        int length = IntMath.ISqrt(dx * dx + dy * dy);
        return new Heading((int)(dx * Scale / length), (int)(dy * Scale / length));
    }

    public static Heading Between(MilliPos from, MilliPos to, Heading fallback) =>
        FromVector((long)to.X - from.X, (long)to.Y - from.Y, fallback);

    /// <summary>Distance along this heading to an offset; negative when it lies behind.</summary>
    public long Along(long dx, long dy) => (dx * X + dy * Y) / Scale;

    /// <summary>Sideways distance from this heading to an offset; positive when it lies clockwise on the map (Y down).</summary>
    public long Across(long dx, long dy) => (dy * X - dx * Y) / Scale;

    public Heading TurnToward(Heading desired, int turnRate)
    {
        long cross = (long)X * desired.Y - (long)Y * desired.X;
        long dot = (long)X * desired.X + (long)Y * desired.Y;
        if (dot > 0 && IntMath.Abs(cross) * TurnRateScale <= dot * turnRate)
        {
            return desired;
        }

        // Directly behind has no shorter side, so always turn the same way.
        return Turn(cross >= 0 ? turnRate : -turnRate);
    }

    /// <summary>Turns by a signed rate: positive is clockwise on the map (Y down).</summary>
    public Heading Turn(int signedTurnRate) => FromVector(
        (long)X * TurnRateScale - (long)Y * signedTurnRate,
        (long)Y * TurnRateScale + (long)X * signedTurnRate,
        this);

    public MilliPos Advance(MilliPos from, int distanceMilli) => new(
        from.X + (int)((long)X * distanceMilli / Scale),
        from.Y + (int)((long)Y * distanceMilli / Scale));

    /// <summary>Radius of the circle flown when turning as hard as possible at a given speed.</summary>
    public static int TurnRadiusMilli(int speedMilliPerTick, int turnRate) =>
        (int)((long)speedMilliPerTick * TurnRateScale / turnRate);
}
