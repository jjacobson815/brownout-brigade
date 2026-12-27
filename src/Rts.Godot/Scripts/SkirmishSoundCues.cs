using Rts.Core.Simulation;
using Rts.Core.Vision;

namespace Rts.GodotApp;

public enum SkirmishSound
{
    Rifle, Rocket, Cannon, Flak, Bomb, BuildingDestroyed, BuildingPlaced,
    UnitReady, Order, LowPower, BaseAttack, Victory, Defeat,
    BuildingReady, NotEnoughCash, PowerRestored, MissionGoalChanged, MinerAttack
}

/// <summary>Local presentation only. Never inspect the omniscient world or use hidden attack metadata.</summary>
public static class SkirmishSoundCues
{
    public static void Observe(SimSnapshot previous, SimSnapshot current, int player, Action<SkirmishSound> emit)
    {
        if (previous.ViewerPlayerId != player || current.ViewerPlayerId != player ||
            previous.Visibility is null || current.Visibility is not { } visibility ||
            current.CurrentTick <= previous.CurrentTick)
            return;

        bool baseHit = false;
        bool minerHit = false;
        foreach (var attack in current.RecentAttacks)
        {
            // A hidden shooter can retain a warhead in a filtered hit event. Never
            // turn that into a weapon cue; only actual damage to our base is known.
            if (attack.IsFromHidden || attack.AttackerOwnerId == 0) continue;
            if (attack.AttackerOwnerId != player &&
                visibility.GetState(attack.FromPos.ToTile(current.MilliPerTile)) != VisibilityState.Visible) continue;
            emit(attack.WarheadId switch
            {
                "small_arms" => SkirmishSound.Rifle,
                "rocket" => SkirmishSound.Rocket,
                "flak" => SkirmishSound.Flak,
                _ => SkirmishSound.Cannon
            });
        }

        foreach (var explosion in current.RecentExplosions)
            if (explosion.OwnerId == player ||
                visibility.GetState(explosion.Pos.ToTile(current.MilliPerTile)) == VisibilityState.Visible)
                emit(SkirmishSound.Bomb);

        foreach (var loss in current.RecentDestructions)
        {
            if (!loss.IsBuilding)
            {
                // Only a known own miner can give this warning, including a
                // lethal hit. Never infer anything from the shooter's identity.
                if (loss.OwnerId == player && previous.Units.Any(u =>
                    u.OwnerId == player && u.Id == loss.EntityId && u.HarvesterState is not null))
                    minerHit = true;
                continue;
            }
            if (loss.OwnerId == player)
            {
                baseHit = true;
                emit(SkirmishSound.BuildingDestroyed);
            }
            // Conservatively require sight at the loss tile; memory is not sight.
            else if (visibility.GetState(loss.OriginTile) == VisibilityState.Visible)
                emit(SkirmishSound.BuildingDestroyed);
        }

        foreach (var building in current.Buildings)
        {
            if (building.OwnerId != player || building.IsRemembered) continue;
            var old = previous.Buildings.FirstOrDefault(b => b.OwnerId == player && b.Id == building.Id);
            if (old is null) emit(SkirmishSound.BuildingPlaced);
            else if (building.Hp < old.Hp) baseHit = true;
        }
        if (baseHit) emit(SkirmishSound.BaseAttack);

        foreach (var unit in current.Units)
        {
            if (unit.OwnerId != player) continue;
            var old = previous.Units.FirstOrDefault(u => u.OwnerId == player && u.Id == unit.Id);
            if (old is null) emit(SkirmishSound.UnitReady);
            else if (unit.HarvesterState is not null && old.HarvesterState is not null && unit.Hp < old.Hp)
                minerHit = true;
        }
        if (minerHit) emit(SkirmishSound.MinerAttack);

        var before = previous.GetPlayer(player);
        var after = current.GetPlayer(player);
        if (before is null || after is null) return;
        if (!before.IsLowPower && after.IsLowPower) emit(SkirmishSound.LowPower);
        else if (before.IsLowPower && !after.IsLowPower) emit(SkirmishSound.PowerRestored);

        if (NewReady(before.BuildingQueue, after.BuildingQueue) || NewReady(before.DefenseQueue, after.DefenseQueue))
            emit(SkirmishSound.BuildingReady);
        if (NewCashShortage(before.BuildingQueue, after.BuildingQueue) ||
            NewCashShortage(before.DefenseQueue, after.DefenseQueue) ||
            NewCashShortage(before.InfantryQueue, after.InfantryQueue) ||
            NewCashShortage(before.VehicleQueue, after.VehicleQueue) ||
            NewCashShortage(before.AircraftQueue, after.AircraftQueue))
            emit(SkirmishSound.NotEnoughCash);

        // Only goal-state transitions, not each tick of a countdown or
        // changing progress number. Both snapshots are viewer-filtered.
        if (previous.Mission is { } oldMission && current.Mission is { } mission &&
            oldMission.MissionId == mission.MissionId && mission.Goals.Any(g =>
                oldMission.Goals.Any(old => old.Id == g.Id && old.Status != g.Status)))
            emit(SkirmishSound.MissionGoalChanged);

        // Defeat may be known before the match ends. Never play the result twice.
        if (!before.IsDefeated && after.IsDefeated) emit(SkirmishSound.Defeat);
        else if (previous.Match.Phase != MatchPhase.Ended && current.Match.Phase == MatchPhase.Ended &&
            !before.IsDefeated)
            emit(current.Match.WinnerPlayerId == player ? SkirmishSound.Victory : SkirmishSound.Defeat);
    }

    private static bool NewReady(ProductionQueueSnapshot old, ProductionQueueSnapshot current) =>
        current.ActiveDefId is not null && current.IsReady && (!old.IsReady || old.ActiveDefId != current.ActiveDefId);

    private static bool NewCashShortage(ProductionQueueSnapshot old, ProductionQueueSnapshot current) =>
        current.ActiveDefId is not null && current.IsPausedNoCredits &&
        (!old.IsPausedNoCredits || old.ActiveDefId != current.ActiveDefId);
}

/// <summary>Tick-based per-cue repeat gate. Live playback supplies normal-rate presentation ticks, frozen while paused.</summary>
public sealed class SoundRepeatGate
{
    private readonly long[] _last = Enumerable.Repeat(long.MinValue / 2, Enum.GetValues<SkirmishSound>().Length).ToArray();

    public static int Cooldown(SkirmishSound sound) => sound switch
    {
        SkirmishSound.Rifle or SkirmishSound.Order => 4,
        SkirmishSound.Rocket or SkirmishSound.Cannon or SkirmishSound.Flak or SkirmishSound.BuildingPlaced => 6,
        SkirmishSound.UnitReady => 8,
        SkirmishSound.Bomb or SkirmishSound.BuildingDestroyed => 12,
        // Presentation ticks run at the unchanged 20 Hz rules rate.
        // G51 warnings: base 8 s, brownout 15 s, miner 10 s.
        SkirmishSound.BaseAttack => 160,
        SkirmishSound.LowPower => 300,
        SkirmishSound.MinerAttack => 200,
        SkirmishSound.BuildingReady or SkirmishSound.MissionGoalChanged => 40,
        SkirmishSound.NotEnoughCash => 30,
        SkirmishSound.PowerRestored => 100,
        _ => 1
    };
    public bool CanPlay(SkirmishSound sound, int tick) => (long)tick - _last[(int)sound] >= Cooldown(sound);
    public void Record(SkirmishSound sound, int tick) => _last[(int)sound] = tick;
}
