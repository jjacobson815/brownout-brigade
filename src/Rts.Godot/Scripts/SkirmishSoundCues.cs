using Rts.Core.Simulation;
using Rts.Core.Vision;

namespace Rts.GodotApp;

public enum SkirmishSound
{
    Rifle, Rocket, Cannon, Flak, Bomb, BuildingDestroyed, BuildingPlaced,
    UnitReady, Order, LowPower, BaseAttack, Victory, Defeat
}

/// <summary>Local presentation only. Never inspect the omniscient world or use hidden attack metadata.</summary>
public static class SkirmishSoundCues
{
    public static void Observe(SimSnapshot previous, SimSnapshot current, int player, Action<SkirmishSound> emit)
    {
        if (previous.ViewerPlayerId != player || current.ViewerPlayerId != player ||
            current.Visibility is not { } visibility || current.CurrentTick <= previous.CurrentTick)
            return;

        bool baseHit = false;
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
            if (!loss.IsBuilding) continue;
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
            if (unit.OwnerId == player && !previous.Units.Any(u => u.OwnerId == player && u.Id == unit.Id))
                emit(SkirmishSound.UnitReady);

        var before = previous.GetPlayer(player);
        var after = current.GetPlayer(player);
        if (before is null || after is null) return;
        if (!before.IsLowPower && after.IsLowPower) emit(SkirmishSound.LowPower);
        // Defeat may be known before the match ends. Never play the result twice.
        if (!before.IsDefeated && after.IsDefeated) emit(SkirmishSound.Defeat);
        else if (previous.Match.Phase != MatchPhase.Ended && current.Match.Phase == MatchPhase.Ended &&
            !before.IsDefeated)
            emit(current.Match.WinnerPlayerId == player ? SkirmishSound.Victory : SkirmishSound.Defeat);
    }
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
        SkirmishSound.LowPower => 60,
        SkirmishSound.BaseAttack => 80,
        _ => 1
    };
    public bool CanPlay(SkirmishSound sound, int tick) => (long)tick - _last[(int)sound] >= Cooldown(sound);
    public void Record(SkirmishSound sound, int tick) => _last[(int)sound] = tick;
}
