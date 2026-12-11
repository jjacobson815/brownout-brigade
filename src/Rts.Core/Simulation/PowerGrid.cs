using Rts.Core.World;

namespace Rts.Core.Simulation;

/// <summary>
/// Recalculates power production and consumption per player from active buildings.
/// </summary>
public static class PowerGrid
{
    public static void Recalculate(PlayerState player, IReadOnlyList<BuildingEntity> buildings)
    {
        int produced = 0;
        int consumed = 0;

        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.IsDestroyed || b.OwnerId != player.PlayerId)
            {
                continue;
            }

            if (b.Def.Power > 0)
            {
                produced += b.Def.Power;
            }
            else if (b.Def.Power < 0)
            {
                consumed += -b.Def.Power;
            }
        }

        player.PowerProduced = produced;
        player.PowerConsumed = consumed;
    }
}
