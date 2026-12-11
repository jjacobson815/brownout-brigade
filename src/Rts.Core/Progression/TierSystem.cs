using Rts.Core.Simulation;

namespace Rts.Core.Progression;

/// <summary>
/// STUB: tier-leveling for units and structures. Every member is inert: upgrades are always rejected and stats are
/// returned unmodified, so calling these is safe but changes nothing.
/// Only <see cref="TryBeginUpgrade"/> is wired in (via <see cref="UpgradeTierCommand"/>). Expected call sites for the rest:
/// <list type="bullet">
/// <item><see cref="Step"/>: SimWorld.Step, after production and repairs.</item>
/// <item><see cref="OnEnemyDestroyed"/>: CombatSystem and TurretSystem, when a shot kills its target.</item>
/// <item><see cref="GetEffectiveMaxHp"/>: UnitEntity.MaxHp and BuildingEntity.MaxHp.</item>
/// <item><see cref="GetEffectiveDamage"/>: CombatSystem and TurretSystem, before the warhead multiplier.</item>
/// </list>
/// Any new tier state (experience, upgrade progress) must also be mixed into SimWorld.ComputeStateHash.
/// </summary>
public static class TierSystem
{
    public const int BaseTier = 1;

    /// <summary>TODO(tiers): check max tier, prerequisites, and credits. Always false for now.</summary>
    public static bool CanUpgrade(PlayerState owner, ITierable entity) => false;

    /// <summary>TODO(tiers): start a timed, drip-spend upgrade when CanUpgrade allows it. Always rejected for now.</summary>
    public static bool TryBeginUpgrade(PlayerState owner, ITierable entity) => false;

    /// <summary>TODO(tiers): advance upgrades in progress by one tick.</summary>
    public static void Step(PlayerState owner, ITierable entity)
    {
    }

    /// <summary>TODO(tiers): award experience for a kill and promote when a threshold is reached.</summary>
    public static void OnEnemyDestroyed(ITierable attacker, ITierable victim)
    {
    }

    /// <summary>TODO(tiers): scale by the entity's TierDef.MaxHpPct.</summary>
    public static int GetEffectiveMaxHp(ITierable entity, int baseMaxHp) => baseMaxHp;

    /// <summary>TODO(tiers): scale by the entity's TierDef.DamagePct.</summary>
    public static int GetEffectiveDamage(ITierable entity, int baseDamage) => baseDamage;
}
