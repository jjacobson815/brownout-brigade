using Rts.Core.Math;

namespace Rts.Core.Rules;

/// <summary>
/// Exception thrown when rules.json fails structural or semantic validation.
/// </summary>
public sealed class RulesValidationException : Exception
{
    public RulesValidationException(string message) : base(message) { }

    public RulesValidationException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed record SimConfig(
    int TickRateHz,
    int MilliPerTile,
    int StartingCredits,
    int LowPowerBuildSpeedPct,
    int BuildRadiusTiles,
    int ExtraProducerSpeedBonusPct = 0,
    int MaxProducerSpeedBonusPct = 0);

public sealed record OreConfig(
    int MaxAmountPerTile,
    int CreditsPerUnit,
    int HarvestRatePerTick);

/// <summary>Sell and repair economics.</summary>
public sealed record BaseConfig(
    int SellRefundPct,
    int RepairCostPct,
    int RepairHpPerTick);

/// <summary>What a player must lose to be eliminated from the match.</summary>
public enum DefeatCondition
{
    /// <summary>Losing the last building eliminates the player; leftover units are removed.</summary>
    AllBuildings = 0,

    /// <summary>The player is eliminated only once they own no buildings and no units.</summary>
    AllBuildingsAndUnits = 1
}

public sealed record MatchConfig(DefeatCondition DefeatCondition);

/// <summary>Known values for a unit's category (and a building's producesCategory).</summary>
public static class UnitCategories
{
    public const string Infantry = "infantry";
    public const string Vehicle = "vehicle";

    public static bool IsKnown(string category) => category is Infantry or Vehicle;
}

/// <summary>Known values for a building's category, which decides the production tab it is built from.</summary>
public static class BuildingCategories
{
    public const string Base = "base";
    public const string Defense = "defense";

    public static bool IsKnown(string category) => category is Base or Defense;
}

/// <summary>
/// A damage type: integer percentage multipliers keyed by armor type. Rules validation guarantees every armor type is present.
/// </summary>
public sealed record WarheadDef(string Id, IReadOnlyDictionary<string, int> MultiplierPctByArmor)
{
    /// <summary>
    /// Damage dealt to the given armor. A non-zero hit never rounds below 1; a 0% multiplier means immune.
    /// </summary>
    public int ComputeDamage(int baseDamage, string armorType)
    {
        int pct = MultiplierPctByArmor[armorType];
        if (baseDamage <= 0 || pct <= 0)
        {
            return 0;
        }
        return (int)System.Math.Clamp((long)baseDamage * pct / 100, 1, int.MaxValue);
    }
}

public sealed record BuildingDef(
    string Id,
    string DisplayName,
    int Cost,
    int BuildTicks,
    int MaxHp,
    Int2 Footprint,
    int Power,
    bool ProvidesBuildRadius,
    string? SpawnsUnitOnPlace,
    Int2? DockOffset,
    string? ProducesCategory,
    Int2? RallyOffset,
    IReadOnlyList<string> Prerequisites,
    string ArmorType,
    int AttackRangeMilli,
    int AttackDamage,
    int ReloadTicks,
    WarheadDef? Warhead,
    bool RequiresPower,
    string Category = BuildingCategories.Base,
    int SightRangeTiles = 6)
{
    public bool IsArmed => AttackDamage > 0;

    /// <summary>Damage one shot deals to the given armor (0 when unarmed or the target is immune).</summary>
    public int DamageAgainst(string armorType) => Warhead?.ComputeDamage(AttackDamage, armorType) ?? 0;
}

public sealed record UnitDef(
    string Id,
    string DisplayName,
    string Category,
    int Cost,
    int BuildTicks,
    int MaxHp,
    int SpeedMilliPerTick,
    int RadiusMilli,
    int CarryCapacity,
    int UnloadTicks,
    int AttackRangeMilli,
    int AttackDamage,
    int ReloadTicks,
    IReadOnlyList<string> Prerequisites,
    string ArmorType,
    WarheadDef? Warhead,
    int SightRangeTiles = 6)
{
    public bool IsArmed => AttackDamage > 0;

    /// <summary>Damage one shot deals to the given armor (0 when unarmed or the target is immune).</summary>
    public int DamageAgainst(string armorType) => Warhead?.ComputeDamage(AttackDamage, armorType) ?? 0;
}
