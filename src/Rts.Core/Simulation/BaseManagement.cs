using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.Core.Simulation;

/// <summary>
/// Sell, repair, rally point, and primary-producer handling for owned buildings.
/// </summary>
public static class BaseManagement
{
    /// <summary>
    /// Refunds part of the cost and marks the building destroyed; the end-of-tick sweep clears its footprint and power.
    /// </summary>
    public static void Sell(PlayerState owner, BuildingEntity building, RulesDatabase rules)
    {
        owner.Credits += (int)((long)building.Def.Cost * rules.Base.SellRefundPct / 100);
        building.Hp = 0;
        building.IsSold = true;
    }

    public static void ToggleRepair(BuildingEntity building)
    {
        building.IsRepairing = !building.IsRepairing && building.Hp < building.MaxHp;
        building.IsRepairPausedNoCredits = false;
        building.RepairHpRestored = 0;
        building.RepairCreditsSpent = 0;
    }

    public static void SetRallyPoint(BuildingEntity building, Int2 tile, GridMap map)
    {
        // New aircraft stay on their pad, so an airfield has no use for a rally point.
        if (building.Def.ProducesCategory is not null && !building.Def.IsAirfield && map.InBounds(tile))
        {
            building.RallyPoint = tile;
        }
    }

    public static void SetPrimary(BuildingEntity building, IReadOnlyList<BuildingEntity> buildings)
    {
        if (building.Def.ProducesCategory is not { } category)
        {
            return;
        }

        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.OwnerId == building.OwnerId && b.Def.ProducesCategory == category)
            {
                b.IsPrimary = b.Id == building.Id;
            }
        }
    }

    /// <summary>
    /// Heals one tick of HP on each repairing building, charging credits as HP is restored. Pauses while unaffordable.
    /// </summary>
    public static void StepRepairs(PlayerState owner, IReadOnlyList<BuildingEntity> buildings, RulesDatabase rules)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.IsDestroyed || b.OwnerId != owner.PlayerId || !b.IsRepairing)
            {
                continue;
            }

            int heal = IntMath.Min(rules.Base.RepairHpPerTick, b.MaxHp - b.Hp);

            // Charge against the running total so per-tick rounding never accumulates (ceiling, like production drip-spend).
            long restored = b.RepairHpRestored + heal;
            long denominator = 100L * b.MaxHp;
            long targetSpent = (b.Def.Cost * (long)rules.Base.RepairCostPct * restored + denominator - 1) / denominator;
            int charge = (int)(targetSpent - b.RepairCreditsSpent);

            if (charge > owner.Credits)
            {
                b.IsRepairPausedNoCredits = true;
                continue;
            }

            owner.Credits -= charge;
            b.RepairCreditsSpent += charge;
            b.RepairHpRestored += heal;
            b.IsRepairPausedNoCredits = false;
            b.Hp += heal;

            if (b.Hp >= b.MaxHp)
            {
                b.IsRepairing = false;
            }
        }
    }
}
