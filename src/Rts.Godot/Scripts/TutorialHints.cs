using Godot;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Presentation-only milestones; accepts only the local fog-filtered view.
/// Each completed milestone stays completed for this match, including steps done early.
/// Never derives locations from map definitions or an unfiltered world.</summary>
public sealed class TutorialHints
{
    private bool _power, _refinery, _infantry, _attackMove, _foundBase;
    public string? BuildingCardHint { get; private set; }

    public string? Observe(SimSnapshot snapshot, IReadOnlyCollection<int> selected, int localPlayerId, bool enabled,
        string? placementDefId = null)
    {
        BuildingCardHint = null;
        if (snapshot.ViewerPlayerId != localPlayerId || snapshot.GetPlayer(localPlayerId) is not { IsDefeated: false } player ||
            snapshot.Match.Phase == MatchPhase.Ended) return null;

        bool barracks = false, canBuild = false;
        foreach (var building in snapshot.Buildings)
        {
            if (building.Hp <= 0 || building.IsRemembered) continue;
            if (building.OwnerId == localPlayerId)
            {
                _power |= building.DefId == "power_plant";
                _refinery |= building.DefId == "refinery";
                barracks |= building.DefId == "barracks";
                canBuild |= building.DefId == "conyard";
            }
            else if (building.DefId == "conyard")
                _foundBase = true; // Only a currently visible construction yard in this player's snapshot.
        }

        bool selectedGroundCombat = false;
        foreach (var unit in snapshot.Units)
        {
            if (unit.OwnerId != localPlayerId || unit.Hp <= 0) continue;
            _infantry |= unit.DefId is "infantry" or "rocket_infantry";
            if (unit.HarvesterState is not null || unit.Aircraft is not null) continue;
            _attackMove |= unit.AttackMoveGoal.HasValue; // Actual accepted order, not a UI click.
            selectedGroundCombat |= selected.Contains(unit.Id);
        }

        // Keep tracking real local milestones while hidden, so re-enabling never restarts the tutorial.
        if (!enabled) return null;
        // Some missions give a strike force and no Construction Yard, so skip the steps the player cannot do.
        if (canBuild && !_power) return BuildHint("power_plant", player.BuildingQueue, placementDefId);
        if (canBuild && !_refinery) return BuildHint("refinery", player.BuildingQueue, placementDefId);
        if (!_infantry && (barracks || canBuild)) return barracks
            ? "Train soldiers in the Infantry tab."
            : BuildHint("barracks", player.BuildingQueue, placementDefId);
        if (!_attackMove) return selectedGroundCombat
            ? "Press A, then left-click ground to attack-move."
            : "Left-click or drag a box around your soldiers.";
        if (!_foundBase) return "Explore with your units to find the enemy base.";
        return null;
    }

    // Constant strings for the frame-driven hint refresh; no new per-tick
    // string formatting, no simulation changes, and only local queue state.
    private string BuildHint(string defId, ProductionQueueSnapshot queue, string? placementDefId)
    {
        BuildingCardHint = defId;
        bool active = queue.ActiveDefId == defId;
        bool queued = false;
        for (int i = 0; i < queue.QueuedDefIds.Count; i++)
            if (queue.QueuedDefIds[i] == defId) { queued = true; break; }
        int stage = active && queue.IsReady
            ? (placementDefId == defId ? 3 : 2)
            : (active || queued ? 1 : 0);
        return (defId, stage) switch
        {
            ("power_plant", 0) => "Build a Power Plant: click its card in Buildings to queue.",
            ("power_plant", 1) => "Power Plant queued: wait for READY, then click its card.",
            ("power_plant", 2) => "Power Plant READY: click its card, then left-click valid ground.",
            ("power_plant", _) => "Place Power Plant: left-click the green preview on ground.",
            ("refinery", 0) => "Build an Ore Refinery: click its card in Buildings to queue.",
            ("refinery", 1) => "Ore Refinery queued: wait for READY, then click its card.",
            ("refinery", 2) => "Ore Refinery READY: click its card, then left-click valid ground near ore.",
            ("refinery", _) => "Place Ore Refinery: left-click the green preview near ore.",
            ("barracks", 0) => "Build a Barracks: click its card in Buildings to queue.",
            ("barracks", 1) => "Barracks queued: wait for READY, then click its card.",
            ("barracks", 2) => "Barracks READY: click its card, then left-click valid ground.",
            _ => "Place Barracks: left-click the green preview on ground."
        };
    }
}

public static class HintPreferences
{
    private const string SettingsPath = "user://settings.cfg";

    public static bool Load()
    {
        var file = new ConfigFile();
        return file.Load(SettingsPath) != Error.Ok || file.GetValue("interface", "hints", true).AsBool();
    }

    public static void Save(bool enabled)
    {
        var file = new ConfigFile();
        file.Load(SettingsPath); // Retain audio and display settings.
        file.SetValue("interface", "hints", enabled);
        Error error = file.Save(SettingsPath);
        if (error != Error.Ok) GD.PushWarning($"Could not save hint settings: {error}");
    }
}
