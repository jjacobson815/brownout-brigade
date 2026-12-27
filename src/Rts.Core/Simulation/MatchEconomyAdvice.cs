namespace Rts.Core.Simulation;

/// <summary>One fixed, readable suggestion from observed own economy only.</summary>
public static class MatchEconomyAdvice
{
    public const int HighCashThreshold = 3000;

    public static string? For(PlayerMatchStats stats, int tickRate)
    {
        if (stats.EconomySampleTicks <= 0 || tickRate <= 0) return null;
        // Prioritize a sustained power shortage; otherwise only flag idle
        // cash when it really exceeded the threshold for most observed ticks.
        if (stats.LowPowerTicks >= 30L * tickRate)
            return "You spent at least 30 seconds with too little power; build another Power Plant.";
        if (2L * stats.HighCashTicks > stats.EconomySampleTicks)
            return "You had over $3,000 unspent for most of the match; build a second Barracks or War Factory.";
        return null;
    }
}
