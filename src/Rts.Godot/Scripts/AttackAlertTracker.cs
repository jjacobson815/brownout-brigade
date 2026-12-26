using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>An observation of damage to our own entity. It deliberately contains no attacker data.</summary>
public sealed record AttackAlert(MilliPos Position, string Text, int Tick);

/// <summary>Local view only. Live presentation advances on real unpaused time; direct tick-based observers retain their original clock.</summary>
public sealed class AttackAlertTracker(RulesDatabase rules, int player)
{
    private const int AreaTiles = 8;
    private readonly int _cooldownTicks = 10 * rules.Sim.TickRateHz;
    private readonly int _displayTicks = 4 * rules.Sim.TickRateHz;
    private readonly List<AttackAlert> _recent = [];
    private int _lastObservedTick = -1;
    private int _presentationTick;
    private bool _usePresentationClock;

    public AttackAlert? Last { get; private set; }
    public IEnumerable<AttackAlert> Active(int simulationTick)
    {
        int tick = ClockForDisplay(simulationTick);
        return _recent.Where(a => tick >= a.Tick && tick - a.Tick < _displayTicks);
    }
    public string? CurrentText(int simulationTick)
    {
        int tick = ClockForDisplay(simulationTick);
        return Last is { } alert && tick >= alert.Tick && tick - alert.Tick < _displayTicks ? alert.Text : null;
    }

    public void UpdatePresentationTick(int tick) => _presentationTick = tick;
    public int ClockForDisplay(int simulationTick) => _usePresentationClock ? _presentationTick : simulationTick;

    public void Observe(SimSnapshot previous, SimSnapshot current) => Observe(previous, current, null);

    public void Observe(SimSnapshot previous, SimSnapshot current, int? presentationTick)
    {
        // Never accept an omniscient, different-viewer, repeated or out-of-order observation.
        if (previous.ViewerPlayerId != player || current.ViewerPlayerId != player ||
            previous.Visibility is null || current.Visibility is null || current.CurrentTick <= previous.CurrentTick)
            return;
        if (current.CurrentTick < _lastObservedTick) return;
        if (current.CurrentTick == _lastObservedTick) return;
        _lastObservedTick = current.CurrentTick;
        _usePresentationClock = presentationTick.HasValue;
        if (presentationTick is { } supplied) _presentationTick = supplied;
        int clock = ClockForDisplay(current.CurrentTick);
        _recent.RemoveAll(a => clock - a.Tick >= _cooldownTicks);

        // HP and position are local-owner knowledge. Do not read RecentAttacks or an attacker's owner, type or position.
        foreach (var building in current.Buildings)
        {
            if (building.OwnerId != player || building.IsRemembered) continue;
            var old = previous.Buildings.FirstOrDefault(b => b.Id == building.Id && b.OwnerId == player && !b.IsRemembered);
            if (old is not null && building.Hp < old.Hp)
                Add(BuildingPosition(building, current.MilliPerTile), rules.GetBuilding(building.DefId).DisplayName, current, clock);
        }

        foreach (var unit in current.Units)
        {
            if (unit.OwnerId != player || unit.HarvesterState is null) continue;
            var old = previous.Units.FirstOrDefault(u => u.Id == unit.Id && u.OwnerId == player && u.HarvesterState is not null);
            if (old is not null && unit.Hp < old.Hp)
                Add(unit.Pos, rules.GetUnit(unit.DefId).DisplayName, current, clock);
        }

        // A lethal hit may remove the victim before the next snapshot; use only a known own victim.
        // Sold buildings have no destruction event.
        foreach (var loss in current.RecentDestructions)
        {
            if (loss.OwnerId != player) continue;
            if (loss.IsBuilding)
            {
                var old = previous.Buildings.FirstOrDefault(b => b.Id == loss.EntityId && b.OwnerId == player && !b.IsRemembered);
                if (old is not null)
                    Add(BuildingPosition(old, current.MilliPerTile), rules.GetBuilding(old.DefId).DisplayName, current, clock);
            }
            else
            {
                var old = previous.Units.FirstOrDefault(u => u.Id == loss.EntityId && u.OwnerId == player && u.HarvesterState is not null);
                if (old is not null)
                    Add(loss.Pos, rules.GetUnit(old.DefId).DisplayName, current, clock);
            }
        }
    }

    private static MilliPos BuildingPosition(BuildingSnapshot b, int milli) =>
        new((2 * b.OriginTile.X + b.Footprint.X) * milli / 2, (2 * b.OriginTile.Y + b.Footprint.Y) * milli / 2);

    private void Add(MilliPos position, string victim, SimSnapshot current, int clock)
    {
        long radius = (long)AreaTiles * current.MilliPerTile;
        foreach (var prior in _recent)
        {
            // Continuous square neighborhood avoids duplicate alerts straddling an arbitrary grid boundary.
            if (System.Math.Abs((long)position.X - prior.Position.X) <= radius &&
                System.Math.Abs((long)position.Y - prior.Position.Y) <= radius) return;
        }
        var alert = new AttackAlert(position, victim + " under attack", clock);
        _recent.Add(alert);
        Last = alert;
    }
}
