using Rts.Core.Simulation;

namespace Rts.Core.AI;

/// <summary>Derived integer-only witness, independent of input, RNG and enemy knowledge.
/// A refinery, unarmed miner, or cash cannot rebuild a lost yard or unit producer.</summary>
public sealed class ConcessionEligibility(int player, int tickRateHz)
{
    private readonly int _requiredTicks = checked(20 * tickRateHz);
    private int _firstTick = -1;
    private int _lastTick = -1;
    public bool Ready { get; private set; }

    public void Observe(SimWorld world)
    {
        if (!HasNoRecovery(world, player))
        {
            _firstTick = _lastTick = -1;
            Ready = false;
            return;
        }
        int tick = world.CurrentTick;
        if (_firstTick < 0 || tick < _lastTick || (long)tick > (long)_lastTick + 1)
            _firstTick = tick;
        _lastTick = tick;
        Ready = (long)tick - _firstTick >= _requiredTicks;
    }

    public static bool HasNoRecovery(SimWorld world, int player)
    {
        if (world.ActiveMission is not null || world.Match.Phase != MatchPhase.InProgress ||
            world.Players.Count != 2 || !world.TryGetPlayer(player, out var self) ||
            self is null || self.IsDefeated)
            return false;
        foreach (var queue in self.Queues)
            if (queue.Active is not null || queue.QueuedDefIds.Count != 0) return false;
        bool residual = false;
        foreach (var b in world.Buildings)
        {
            if (b.OwnerId != player || b.IsDestroyed) continue;
            residual = true;
            if (b.Def.ProvidesBuildRadius || b.Def.ProducesCategory is not null || b.Def.IsArmed)
                return false;
        }
        if (!residual) return false;
        foreach (var u in world.Units)
            if (u.OwnerId == player && !u.IsDestroyed && (u.Def.IsArmed || u.Def.Bomb is not null)) return false;
        foreach (var b in world.Bombs)
            if (b.OwnerId == player) return false;
        return true;
    }
}
