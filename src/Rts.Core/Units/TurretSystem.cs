using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <summary>
/// Auto-fire for armed buildings. Turrets engage the nearest enemy unit they can damage; they do not fire on buildings.
/// </summary>
public static class TurretSystem
{
    /// <summary>
    /// False when the building needs power to fire and its owner is in low power.
    /// </summary>
    public static bool IsOnline(BuildingEntity building, PlayerState owner) =>
        !building.Def.RequiresPower || !owner.IsLowPower;

    public static void StepTurrets(
        PlayerState owner,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyList<UnitEntity> units,
        int milliPerTile,
        List<AttackEventSnapshot> tickAttacks)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            var turret = buildings[i];
            if (turret.IsDestroyed || turret.OwnerId != owner.PlayerId || !turret.Def.IsArmed)
            {
                continue;
            }

            if (turret.ReloadCooldownTicks > 0)
            {
                turret.ReloadCooldownTicks--;
            }

            var target = IsOnline(turret, owner) ? FindNearestTarget(turret, units, milliPerTile) : null;
            turret.TargetEntityId = target?.Id;

            if (target is null || turret.ReloadCooldownTicks > 0)
            {
                continue;
            }

            int damage = turret.Def.DamageAgainst(target.Def.ArmorType);
            target.Hp = IntMath.Max(0, target.Hp - damage);
            turret.ReloadCooldownTicks = turret.Def.ReloadTicks;
            tickAttacks.Add(new AttackEventSnapshot(
                turret.Id, turret.OwnerId, turret.CenterPos(milliPerTile), target.Pos, damage));
        }
    }

    private static UnitEntity? FindNearestTarget(BuildingEntity turret, IReadOnlyList<UnitEntity> units, int milliPerTile)
    {
        long rangeSq = (long)turret.Def.AttackRangeMilli * turret.Def.AttackRangeMilli;
        UnitEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < units.Count; i++)
        {
            var candidate = units[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == turret.OwnerId ||
                turret.Def.DamageAgainst(candidate.Def.ArmorType) == 0)
            {
                continue;
            }

            // Measured from the footprint edge, matching how units measure range to a building.
            long distSq = candidate.Pos.DistanceSquared(turret.NearestPointMilli(candidate.Pos, milliPerTile));
            if (distSq <= rangeSq &&
                (distSq < bestDistSq || (distSq == bestDistSq && best is not null && candidate.Id < best.Id)))
            {
                bestDistSq = distSq;
                best = candidate;
            }
        }

        return best;
    }
}
