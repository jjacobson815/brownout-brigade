using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Truthful local-view production explanations; no new simulation authority.</summary>
internal static class SidebarCardInfo
{
    public static string Description(RulesDatabase rules, TechItemSnapshot item)
    {
        IReadOnlyList<(string Label, string Value)> stats;
        string note;
        string power;
        if (rules.TryGetBuilding(item.DefId, out var building) && building is not null)
        {
            stats = FieldGuideData.BuildBuildingStats(rules, building);
            note = FieldGuideData.GetBuildingNote(item.DefId);
            power = stats.Single(r => r.Label == "Power").Value.Replace("(consumes power)", "(uses power)", StringComparison.Ordinal);
        }
        else
        {
            var unit = rules.GetUnit(item.DefId);
            stats = FieldGuideData.BuildUnitStats(rules, unit);
            note = FieldGuideData.GetUnitNote(item.DefId);
            power = "0 (neutral)";
        }
        int end = note.IndexOf(". ", StringComparison.Ordinal);
        if (end >= 0) note = note[..(end + 1)];
        return $"{item.DisplayName}\n{stats.Single(r => r.Label == "Cost").Value} · {stats.Single(r => r.Label == "Build time").Value} to build\nPower: {power}\n{note}";
    }

    public static ProductionQueueSnapshot Queue(PlayerSnapshot player, ProductionTab tab) => tab switch
    {
        ProductionTab.Buildings => player.BuildingQueue,
        ProductionTab.Defenses => player.DefenseQueue,
        ProductionTab.Infantry => player.InfantryQueue,
        ProductionTab.Aircraft => player.AircraftQueue,
        _ => player.VehicleQueue
    };

    private static string Name(RulesDatabase rules, string id) =>
        rules.TryGetBuilding(id, out var building) && building is not null ? building.DisplayName : rules.GetUnit(id).DisplayName;

    public static string State(RulesDatabase rules, SimSnapshot view, PlayerSnapshot player, TechItemSnapshot item)
    {
        if (view.Match.Phase == MatchPhase.Ended || player.IsDefeated) return "Match ended";
        var queue = Queue(player, item.Tab);
        if (!item.IsUnlocked)
        {
            var buildings = view.Buildings.Where(b => b.OwnerId == player.PlayerId && b.Hp > 0 && !b.IsRemembered).ToArray();
            var owned = buildings.Select(b => b.DefId).ToHashSet();
            var missing = new List<string>();
            if (rules.TryGetBuilding(item.DefId, out var building) && building is not null)
            {
                if (!buildings.Any(b => b.ProvidesBuildRadius))
                    missing.Add(string.Join(" or ", rules.BuildingIds.Select(rules.GetBuilding)
                        .Where(b => b.ProvidesBuildRadius).Select(b => b.DisplayName)) + " (build radius)");
                foreach (string prior in building.Prerequisites)
                    if (!owned.Contains(prior) && !rules.GetBuilding(prior).ProvidesBuildRadius)
                        missing.Add(rules.GetBuilding(prior).DisplayName);
            }
            else
            {
                var unit = rules.GetUnit(item.DefId);
                if (!buildings.Any(b => rules.GetBuilding(b.DefId).ProducesCategory == unit.Category))
                {
                    var producers = rules.BuildingIds.Select(rules.GetBuilding)
                        .Where(b => b.ProducesCategory == unit.Category)
                        .Select(b => b.DisplayName).ToArray();
                    missing.Add(producers.Length == 0 ? "a production building" : string.Join(" or ", producers));
                }
                foreach (string prior in unit.Prerequisites)
                    if (!owned.Contains(prior) && !missing.Contains(rules.GetBuilding(prior).DisplayName))
                        missing.Add(rules.GetBuilding(prior).DisplayName);
            }
            return missing.Count > 0 ? "Needs " + string.Join(", ", missing) : "Unavailable (technology not unlocked)";
        }

        bool structure = item.Tab is ProductionTab.Buildings or ProductionTab.Defenses;
        bool active = queue.ActiveDefId == item.DefId;
        if (active && queue.IsReady && structure) return "Ready — select to place; right-click to cancel";
        if (active && queue.IsWaitingForPad) return "No free landing pad — completed unit is waiting";
        if (active && queue.IsPausedNoCredits) return "Not enough credits — production is paused";
        if (structure && queue.ActiveDefId is { } id)
            return active ? "Building in progress — right-click to cancel"
                : $"Queue busy — finish or cancel {Name(rules, id)} first";
        if (item.Tab == ProductionTab.Aircraft &&
            player.AircraftCount + queue.QueuedDefIds.Count + (queue.ActiveDefId is null ? 0 : 1) >= player.AircraftPads)
            return "No free landing pad — build another " + string.Join(" or ", rules.BuildingIds.Select(rules.GetBuilding)
                .Where(b => b.IsAirfield).Select(b => b.DisplayName));
        if (queue.IsPausedNoCredits && queue.ActiveDefId is { } pausedId && queue.QueuedDefIds.Contains(item.DefId))
            return $"Queued — waiting for {Name(rules, pausedId)} (not enough credits)";
        if (active || queue.QueuedDefIds.Contains(item.DefId)) return "Queued — select to add another; right-click to cancel";
        // Credits are spent incrementally, not a full-price gate on queuing.
        if (player.Credits == 0) return "Can queue — production needs credits as it builds";
        return player.IsLowPower ? "Available — low power slows production" : "Available — select to build";
    }
}
