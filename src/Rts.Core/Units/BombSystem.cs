using Rts.Core.Math;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <summary>A bomb going off, for effects. It says nothing about what was hit.</summary>
public sealed record ExplosionEventSnapshot(int OwnerId, MilliPos Pos, int BlastRadiusMilli);

/// <summary>
/// Detonates bombs that reach the ground. The blast hurts everything on the ground around it, including the dropper's own
/// forces and jets parked on their pads, but nothing in the air.
/// </summary>
public static class BombSystem
{
    public static void Step(
        List<BombEntity> bombs,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        int milliPerTile,
        int currentTick,
        List<ExplosionEventSnapshot> tickExplosions)
    {
        int remaining = 0;
        for (int i = 0; i < bombs.Count; i++)
        {
            var bomb = bombs[i];
            if (bomb.ImpactTick > currentTick)
            {
                bombs[remaining++] = bomb;
                continue;
            }

            Detonate(bomb, units, buildings, milliPerTile);
            tickExplosions.Add(new ExplosionEventSnapshot(bomb.OwnerId, bomb.ImpactPos, bomb.Def.BlastRadiusMilli));
        }
        bombs.RemoveRange(remaining, bombs.Count - remaining);
    }

    private static void Detonate(
        BombEntity bomb,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        int milliPerTile)
    {
        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.IsDestroyed || unit.IsAirborne)
            {
                continue;
            }
            int distance = IntMath.Max(0, unit.Pos.Distance(bomb.ImpactPos) - unit.Def.RadiusMilli);
            unit.Hp = IntMath.Max(0, unit.Hp - bomb.Def.DamageAt(distance, unit.Def.ArmorType));
        }

        for (int i = 0; i < buildings.Count; i++)
        {
            var building = buildings[i];
            if (building.IsDestroyed)
            {
                continue;
            }
            int distance = building.NearestPointMilli(bomb.ImpactPos, milliPerTile).Distance(bomb.ImpactPos);
            building.Hp = IntMath.Max(0, building.Hp - bomb.Def.DamageAt(distance, building.Def.ArmorType));
        }
    }
}
