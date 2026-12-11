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
    int BuildRadiusTiles);

public sealed record OreConfig(
    int MaxAmountPerTile,
    int CreditsPerUnit,
    int HarvestRatePerTick);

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
    IReadOnlyList<string> Prerequisites);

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
    IReadOnlyList<string> Prerequisites);
