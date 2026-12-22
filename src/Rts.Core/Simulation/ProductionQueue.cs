using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.Core.Simulation;

public enum ProductionTab
{
    Buildings = 0,
    Vehicles = 1,
    Infantry = 2,
    Defenses = 3,
    Aircraft = 4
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

    /// <summary>True when an aircraft is finished but every pad is taken. It is delivered once one frees up.</summary>
    public bool IsWaitingForPad { get; internal set; }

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

    /// <summary>Items in progress or waiting their turn.</summary>
    public int Count => _queuedDefIds.Count + (Active is null ? 0 : 1);

    /// <summary>
    /// True for tabs that build structures: one item at a time, held READY until placed on the map.
    /// </summary>
    public bool IsStructureTab => Tab is ProductionTab.Buildings or ProductionTab.Defenses;

    public ProductionQueue(ProductionTab tab)
    {
        Tab = tab;
    }

    public bool TryEnqueue(string defId, int cost, int buildTicks)
    {
        if (IsStructureTab)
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
        if (!IsStructureTab)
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
        if (!IsStructureTab || Active is null || !Active.IsReady)
        {
            return;
        }

        Active = null;
        PromoteNext(rules);
    }

    /// <param name="tryDeliverUnit">Puts a finished unit on the map. False when it has to wait for room.</param>
    public void Step(
        PlayerState owner,
        RulesDatabase rules,
        IReadOnlyList<BuildingEntity> buildings,
        Func<int, string, BuildingEntity, bool> tryDeliverUnit)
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

        DropUnbuildable(owner, rules, buildings);
        if (Active is null) return;

        int basePct = owner.IsLowPower ? rules.Sim.LowPowerBuildSpeedPct : 100;
        int bonusPct = 0;
        if (!IsStructureTab &&
            rules.Sim.ExtraProducerSpeedBonusPct > 0 &&
            rules.Sim.MaxProducerSpeedBonusPct > 0)
        {
            int producerCount = CountProducerBuildings(owner.PlayerId, UnitCategoryForTab(Tab), buildings);
            if (producerCount > 1)
            {
                long rawBonus = (long)(producerCount - 1) * rules.Sim.ExtraProducerSpeedBonusPct;
                bonusPct = (int)System.Math.Min(rawBonus, rules.Sim.MaxProducerSpeedBonusPct);
            }
        }
        int step = (int)((long)basePct * (100 + bonusPct) / 100);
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

        if (IsStructureTab)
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

            Active.IsWaitingForPad = !tryDeliverUnit(owner.PlayerId, Active.DefId, producer);
            if (Active.IsWaitingForPad)
            {
                return;
            }
            Active = null;
            PromoteNext(rules);
        }
    }

    public void ValidateAfterLoss(PlayerState owner, RulesDatabase rules, IReadOnlyList<BuildingEntity> buildings) =>
        DropUnbuildable(owner, rules, buildings);

    /// <summary>
    /// Removes items whose producer or prerequisites are gone, refunding the active one, and moves on to the next item
    /// that can still be built. Queued items have not been paid for, so they need no refund.
    /// </summary>
    private void DropUnbuildable(PlayerState owner, RulesDatabase rules, IReadOnlyList<BuildingEntity> buildings)
    {
        for (int i = _queuedDefIds.Count - 1; i >= 0; i--)
        {
            if (!CanBuild(_queuedDefIds[i], owner.PlayerId, rules, buildings))
            {
                _queuedDefIds.RemoveAt(i);
            }
        }

        if (Active is not null && !CanBuild(Active.DefId, owner.PlayerId, rules, buildings))
        {
            owner.Credits += Active.SpentCredits;
            Active = null;
            PromoteNext(rules);
        }
    }

    private bool CanBuild(string defId, int playerId, RulesDatabase rules, IReadOnlyList<BuildingEntity> buildings) =>
        IsStructureTab
            ? rules.TryGetBuilding(defId, out var bDef) && bDef is not null &&
              HasBuildRadiusProvider(playerId, buildings) &&
              HasPrerequisites(playerId, bDef.Prerequisites, buildings)
            : rules.TryGetUnit(defId, out var uDef) && uDef is not null &&
              FindProducerBuilding(playerId, uDef.Category, buildings) is not null &&
              HasPrerequisites(playerId, uDef.Prerequisites, buildings);

    private void PromoteNext(RulesDatabase rules)
    {
        while (Active is null && _queuedDefIds.Count > 0)
        {
            string nextId = _queuedDefIds[0];
            _queuedDefIds.RemoveAt(0);
            if (IsStructureTab && rules.TryGetBuilding(nextId, out var bDef) && bDef is not null)
            {
                Active = new ActiveProductionItem(nextId, bDef.Cost, bDef.BuildTicks);
            }
            else if (!IsStructureTab && rules.TryGetUnit(nextId, out var uDef) && uDef is not null)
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
        UnitCategories.Aircraft => ProductionTab.Aircraft,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown unit category.")
    };

    /// <summary>
    /// The unit category produced by a unit production tab.
    /// </summary>
    public static string UnitCategoryForTab(ProductionTab tab) => tab switch
    {
        ProductionTab.Infantry => UnitCategories.Infantry,
        ProductionTab.Vehicles => UnitCategories.Vehicle,
        ProductionTab.Aircraft => UnitCategories.Aircraft,
        _ => throw new ArgumentOutOfRangeException(nameof(tab), tab, "Tab does not produce units.")
    };

    /// <summary>
    /// The queue that builds the given structure.
    /// </summary>
    public static ProductionTab TabForBuilding(BuildingDef def) => def.Category switch
    {
        BuildingCategories.Base => ProductionTab.Buildings,
        BuildingCategories.Defense => ProductionTab.Defenses,
        _ => throw new ArgumentOutOfRangeException(nameof(def), def.Category, "Unknown building category.")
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

    public static int CountProducerBuildings(int playerId, string category, IReadOnlyList<BuildingEntity> buildings)
    {
        int count = 0;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.OwnerId == playerId && b.Def.ProducesCategory == category)
            {
                count++;
            }
        }
        return count;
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
