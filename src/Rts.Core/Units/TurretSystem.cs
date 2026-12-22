using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Vision;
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
        List<AttackEventSnapshot> tickAttacks,
        SpatialHash? spatialHash = null,
        List<UnitEntity>? scratchNeighbors = null,
        VisibilityGrid? ownerVisibility = null)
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

            var target = IsOnline(turret, owner)
                ? FindNearestTarget(turret, units, milliPerTile, spatialHash, scratchNeighbors, ownerVisibility)
                : null;
            turret.TargetEntityId = target?.Id;

            if (target is null)
            {
                continue;
            }
            turret.AimHeading = Heading.Between(turret.CenterPos(milliPerTile), target.Pos, turret.AimHeading);

            if (turret.ReloadCooldownTicks > 0)
            {
                continue;
            }

            int damage = turret.Def.DamageAgainst(target.Def.ArmorType);
            target.Hp = IntMath.Max(0, target.Hp - damage);
            turret.ReloadCooldownTicks = turret.Def.ReloadTicks;
            tickAttacks.Add(new AttackEventSnapshot(
                turret.Id, turret.OwnerId, turret.CenterPos(milliPerTile), target.Pos, damage,
                target.OwnerId, turret.Def.Warhead!.Id, target.Aircraft?.AltitudeMilli ?? 0));
        }
    }

    private static UnitEntity? FindNearestTarget(
        BuildingEntity turret,
        IReadOnlyList<UnitEntity> units,
        int milliPerTile,
        SpatialHash? spatialHash,
        List<UnitEntity>? scratchNeighbors,
        VisibilityGrid? ownerVisibility)
    {
        IReadOnlyList<UnitEntity> candidates;
        if (spatialHash is not null && scratchNeighbors is not null)
        {
            int range = turret.Def.AttackRangeMilli;
            int minX = turret.OriginTile.X * milliPerTile - range;
            int minY = turret.OriginTile.Y * milliPerTile - range;
            int maxX = (turret.OriginTile.X + turret.Def.Footprint.X) * milliPerTile + range;
            int maxY = (turret.OriginTile.Y + turret.Def.Footprint.Y) * milliPerTile + range;
            spatialHash.QueryBounds(minX, minY, maxX, maxY, scratchNeighbors);
            candidates = scratchNeighbors;
        }
        else
        {
            candidates = units;
        }

        long rangeSq = (long)turret.Def.AttackRangeMilli * turret.Def.AttackRangeMilli;
        UnitEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == turret.OwnerId ||
                !turret.Def.CanHit(candidate.Layer, candidate.Def.ArmorType))
            {
                continue;
            }

            if (ownerVisibility is not null && !VisionSystem.IsUnitVisibleTo(turret.OwnerId, ownerVisibility, candidate, milliPerTile))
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
