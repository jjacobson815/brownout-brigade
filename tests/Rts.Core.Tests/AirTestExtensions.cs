using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;

namespace Rts.Core.Tests;

internal static class AirTestExtensions
{
    public static UnitEntity SpawnJet(this SimWorld world, int playerId = 1) =>
        world.SpawnUnitDirect(playerId, "bomber", new Int2(8, 8));

    /// <summary>Steps until a condition holds, failing if it never does.</summary>
    public static int RunUntil(this SimWorld world, Func<bool> condition, int maxTicks = 1200)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (condition()) return i;
            world.Step();
        }
        throw new InvalidOperationException($"Condition not met within {maxTicks} ticks.");
    }
}
