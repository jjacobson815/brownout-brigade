using Rts.Core.Rules;
using Rts.Core.Units;
using Rts.Core.World;

namespace Rts.Core.Simulation;

public enum MatchPhase
{
    InProgress = 0,
    Ended = 1
}

/// <summary>
/// Match outcome. Once <see cref="Phase"/> is Ended the result is final; a null winner then means nobody survived.
/// </summary>
public sealed class MatchState
{
    public MatchPhase Phase { get; internal set; } = MatchPhase.InProgress;
    public int? WinnerPlayerId { get; internal set; }
    public int? EndedAtTick { get; internal set; }
    public int? ConcededPlayerId { get; internal set; }
}

/// <summary>
/// Evaluates player elimination and the match winner at the end of each tick.
/// </summary>
public static class MatchSystem
{
    /// <summary>
    /// Marks newly defeated players (destroying their leftover units) and ends the match when at most one contender remains.
    /// Player slots that never owned anything are not contenders, so they can neither lose nor win.
    /// Returns true if any player was defeated this tick.
    /// </summary>
    public static bool Evaluate(
        MatchState match,
        IReadOnlyList<PlayerState> players,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyList<UnitEntity> units,
        DefeatCondition condition,
        int currentTick)
    {
        if (match.Phase == MatchPhase.Ended)
        {
            return false;
        }

        bool anyDefeated = false;
        int contenders = 0;
        int survivors = 0;
        int? lastSurvivorId = null;

        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (!player.HasOwnedBuilding && !player.HasOwnedUnit)
            {
                continue;
            }
            contenders++;

            if (!player.IsDefeated && MeetsDefeatCondition(player, buildings, units, condition))
            {
                player.IsDefeated = true;
                anyDefeated = true;
                DestroyRemainingUnits(player.PlayerId, units);
            }

            if (!player.IsDefeated)
            {
                survivors++;
                lastSurvivorId = player.PlayerId;
            }
        }

        // A lone contender (sandbox map) cannot win by default, but can still lose.
        bool decided = contenders >= 2 ? survivors <= 1 : contenders == 1 && survivors == 0;
        if (decided)
        {
            match.Phase = MatchPhase.Ended;
            match.WinnerPlayerId = lastSurvivorId;
            match.EndedAtTick = currentTick;
        }

        return anyDefeated;
    }

    private static bool MeetsDefeatCondition(
        PlayerState player,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyList<UnitEntity> units,
        DefeatCondition condition)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            if (!buildings[i].IsDestroyed && buildings[i].OwnerId == player.PlayerId)
            {
                return false;
            }
        }

        // A units-only scenario player has no base to lose, so they fall back to "lost everything".
        if (condition == DefeatCondition.AllBuildings && player.HasOwnedBuilding)
        {
            return true;
        }

        for (int i = 0; i < units.Count; i++)
        {
            if (!units[i].IsDestroyed && units[i].OwnerId == player.PlayerId)
            {
                return false;
            }
        }
        return true;
    }

    private static void DestroyRemainingUnits(int playerId, IReadOnlyList<UnitEntity> units)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].OwnerId == playerId)
            {
                units[i].Hp = 0;
            }
        }
    }
}
