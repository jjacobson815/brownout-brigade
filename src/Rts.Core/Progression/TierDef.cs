namespace Rts.Core.Progression;

/// <summary>
/// STUB: proposed data shape for one tier of a unit or building. Nothing creates these yet.
/// TODO(tiers): add a "tiers" list per entity in data/rules.json and validate it in RulesDatabase.
/// </summary>
/// <param name="Tier">Tier this entry describes.</param>
/// <param name="UpgradeCost">Credits to reach this tier from the previous one.</param>
/// <param name="UpgradeTicks">Simulation ticks the upgrade takes.</param>
/// <param name="MaxHpPct">Max HP as a percentage of the base definition.</param>
/// <param name="DamagePct">Attack damage as a percentage of the base definition.</param>
public sealed record TierDef(
    int Tier,
    int UpgradeCost,
    int UpgradeTicks,
    int MaxHpPct,
    int DamagePct);
