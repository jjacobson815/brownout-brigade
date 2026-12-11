using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.Core.Simulation;

public enum ProductionTab
{
    Buildings = 0,
    Vehicles = 1,
    Infantry = 2
}

public sealed class ActiveProductionItem
{
    public string DefId { get; }
    public int Cost { get; }
    public int TargetProgress { get; }
    public int Progress { get; internal set; }
    public int SpentCredits { get; internal set; }
    public bool IsReady { get; internal set; }
    public bool IsPausedNoCredits { get; internal set; }

    public int ProgressPct => TargetProgress > 0 ? IntMath.Clamp((Progress * 100) / TargetProgress, 0, 100) : 100;

    public ActiveProductionItem(string defId, int cost, int buildTicks)
    {
        DefId = defId;
        Cost = cost;
        TargetProgress = IntMath.Max(1, buildTicks) * 100;
    }
}

/// <summary>
/// Per-tab C&C-style continuous drip-spend production queue.
/// </summary>
public sealed class ProductionQueue
{
    private readonly List<string> _queuedDefIds = new();

    public ProductionTab Tab { get; }
    public ActiveProductionItem? Active { get; private set; }
    public IReadOnlyList<string> QueuedDefIds => _queuedDefIds;

    public ProductionQueue(ProductionTab tab)
    {
        Tab = tab;
    }

    public bool TryEnqueue(string defId, int cost, int buildTicks)
    {
        if (Tab == ProductionTab.Buildings)
        {
            if (Active is not null)
            {
                return false;
            }
            Active = new ActiveProductionItem(defId, cost, buildTicks);
            return true;
        }

        if (Active is null)
        {
            Active = new ActiveProductionItem(defId, cost, buildTicks);
        }
        else
        {
            _queuedDefIds.Add(defId);
        }
        return true;
    }

    public bool TryCancel(string defId, PlayerState owner, RulesDatabase rules)
    {
        if (Tab != ProductionTab.Buildings)
        {
            for (int i = _queuedDefIds.Count - 1; i >= 0; i--)
            {
                if (_queuedDefIds[i] == defId)
                {
                    _queuedDefIds.RemoveAt(i);
                    return true;
                }
            }
        }

        if (Active is not null && Active.DefId == defId)
        {
            owner.Credits += Active.SpentCredits;
            Active = null;
            PromoteNext(rules);
            return true;
        }

        return false;
    }

    public void ConsumeReadyBuilding(RulesDatabase rules)
    {
        if (Tab != ProductionTab.Buildings || Active is null || !Active.IsReady)
        {
            return;
        }

        Active = null;
        PromoteNext(rules);
    }

    public void Step(
        PlayerState owner,
        RulesDatabase rules,
        IReadOnlyList<BuildingEntity> buildings,
        Action<int, string, BuildingEntity> onUnitCompleted)
    {
        if (Active is null)
        {
            PromoteNext(rules);
            if (Active is null) return;
        }

        if (Active.IsReady)
        {
            return;
        }

        if (Tab == ProductionTab.Buildings)
        {
            if (!rules.TryGetBuilding(Active.DefId, out var bDef) || bDef is null ||
                !HasBuildRadiusProvider(owner.PlayerId, buildings) ||
                !HasPrerequisites(owner.PlayerId, bDef.Prerequisites, buildings))
            {
                owner.Credits += Active.SpentCredits;
                Active = null;
                return;
            }
        }
        else
        {
            if (!rules.TryGetUnit(Active.DefId, out var uDef) || uDef is null ||
                FindProducerBuilding(owner.PlayerId, uDef.Category, buildings) is null ||
                !HasPrerequisites(owner.PlayerId, uDef.Prerequisites, buildings))
            {
                owner.Credits += Active.SpentCredits;
                Active = null;
                _queuedDefIds.Clear();
                return;
            }
        }

        int step = owner.IsLowPower ? rules.Sim.LowPowerBuildSpeedPct : 100;
        int nextProgress = IntMath.Min(Active.Progress + step, Active.TargetProgress);

        int targetSpent = Active.Cost > 0
            ? (int)(((long)Active.Cost * nextProgress + Active.TargetProgress - 1) / Active.TargetProgress)
            : 0;
        int deltaCost = IntMath.Max(0, targetSpent - Active.SpentCredits);

        if (deltaCost > 0)
        {
            if (owner.Credits <= 0)
            {
                Active.IsPausedNoCredits = true;
                return;
            }

            if (owner.Credits < deltaCost)
            {
                int partial = owner.Credits;
                owner.Credits = 0;
                Active.SpentCredits += partial;
                int achieved = (int)(((long)Active.SpentCredits * Active.TargetProgress) / Active.Cost);
                Active.Progress = IntMath.Clamp(achieved, Active.Progress, nextProgress);
                Active.IsPausedNoCredits = true;
                return;
            }

            owner.Credits -= deltaCost;
            Active.SpentCredits += deltaCost;
        }

        Active.IsPausedNoCredits = false;
        Active.Progress = nextProgress;

        if (Active.Progress < Active.TargetProgress)
        {
            return;
        }

        if (Tab == ProductionTab.Buildings)
        {
            Active.IsReady = true;
        }
        else
        {
            var uDef = rules.GetUnit(Active.DefId);
            var producer = FindProducerBuilding(owner.PlayerId, uDef.Category, buildings);
            if (producer is null)
            {
                owner.Credits += Active.SpentCredits;
                Active = null;
                _queuedDefIds.Clear();
                return;
            }

            string completedUnitId = Active.DefId;
            Active = null;
            onUnitCompleted(owner.PlayerId, completedUnitId, producer);
            PromoteNext(rules);
        }
    }

    public void ValidateAfterLoss(PlayerState owner, RulesDatabase rules, IReadOnlyList<BuildingEntity> buildings)
    {
        if (Active is null) return;

        bool valid = Tab == ProductionTab.Buildings
            ? rules.TryGetBuilding(Active.DefId, out var bDef) && bDef is not null &&
              HasBuildRadiusProvider(owner.PlayerId, buildings) &&
              HasPrerequisites(owner.PlayerId, bDef.Prerequisites, buildings)
            : rules.TryGetUnit(Active.DefId, out var uDef) && uDef is not null &&
              FindProducerBuilding(owner.PlayerId, uDef.Category, buildings) is not null &&
              HasPrerequisites(owner.PlayerId, uDef.Prerequisites, buildings);

        if (!valid)
        {
            owner.Credits += Active.SpentCredits;
            Active = null;
            _queuedDefIds.Clear();
        }
    }

    private void PromoteNext(RulesDatabase rules)
    {
        while (Active is null && _queuedDefIds.Count > 0)
        {
            string nextId = _queuedDefIds[0];
            _queuedDefIds.RemoveAt(0);
            if (Tab == ProductionTab.Buildings && rules.TryGetBuilding(nextId, out var bDef) && bDef is not null)
            {
                Active = new ActiveProductionItem(nextId, bDef.Cost, bDef.BuildTicks);
            }
            else if (Tab != ProductionTab.Buildings && rules.TryGetUnit(nextId, out var uDef) && uDef is not null)
            {
                Active = new ActiveProductionItem(nextId, uDef.Cost, uDef.BuildTicks);
            }
        }
    }

    /// <summary>
    /// The queue that builds units of the given category.
    /// </summary>
    public static ProductionTab TabForUnitCategory(string category) => category switch
    {
        UnitCategories.Infantry => ProductionTab.Infantry,
        UnitCategories.Vehicle => ProductionTab.Vehicles,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown unit category.")
    };

    public static bool HasBuildRadiusProvider(int playerId, IReadOnlyList<BuildingEntity> buildings)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.OwnerId == playerId && b.Def.ProvidesBuildRadius)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The building that spawns completed units of a category: the primary one if designated, else the lowest ID.
    /// </summary>
    public static BuildingEntity? FindProducerBuilding(int playerId, string category, IReadOnlyList<BuildingEntity> buildings)
    {
        BuildingEntity? best = null;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.OwnerId == playerId && b.Def.ProducesCategory == category)
            {
                if (b.IsPrimary)
                {
                    return b;
                }
                if (best is null || b.Id < best.Id)
                {
                    best = b;
                }
            }
        }
        return best;
    }

    public static bool HasPrerequisites(int playerId, IReadOnlyList<string> prereqs, IReadOnlyList<BuildingEntity> buildings)
    {
        for (int p = 0; p < prereqs.Count; p++)
        {
            string needed = prereqs[p];
            bool found = false;
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (!b.IsDestroyed && b.OwnerId == playerId && b.DefId == needed)
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }
}
