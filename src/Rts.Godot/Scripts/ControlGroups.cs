using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>Local input state only. Group membership never enters the deterministic simulation.</summary>
internal sealed class ControlGroups
{
    private const ulong DoubleRecallMilliseconds = 350;
    private readonly HashSet<int>[] _groups = Enumerable.Range(0, 9).Select(_ => new HashSet<int>()).ToArray();
    private int _lastRecall = -1;
    private ulong _lastRecallAt;
    private SimSnapshot? _lastSnapshot;

    public void Prune(SimSnapshot snapshot)
    {
        if (ReferenceEquals(_lastSnapshot, snapshot)) return;
        // A restarted match must not inherit entity IDs from the previous match.
        if (_lastSnapshot is not null && snapshot.CurrentTick < _lastSnapshot.CurrentTick)
        {
            foreach (var group in _groups) group.Clear();
            _lastRecall = -1;
        }
        _lastSnapshot = snapshot;
        var alive = snapshot.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId && u.Hp > 0).Select(u => u.Id).ToHashSet();
        foreach (var group in _groups) group.IntersectWith(alive);
    }

    public void Assign(int group, IEnumerable<int> selected, SimSnapshot snapshot)
    {
        Prune(snapshot);
        var members = _groups[group];
        members.Clear();
        members.UnionWith(selected);
        members.IntersectWith(snapshot.Units.Where(u => u.OwnerId == SimDriver.LocalPlayerId && u.Hp > 0).Select(u => u.Id));
        _lastRecall = -1;
    }

    public (int[] Members, MilliPos? Center) Recall(int group, SimSnapshot snapshot, ulong now)
    {
        Prune(snapshot);
        var members = _groups[group];
        if (members.Count == 0)
        {
            _lastRecall = -1;
            return ([], null);
        }

        bool center = _lastRecall == group && now >= _lastRecallAt && now - _lastRecallAt <= DoubleRecallMilliseconds;
        _lastRecall = center ? -1 : group;
        _lastRecallAt = now;
        if (!center) return (members.Order().ToArray(), null);

        long x = 0, y = 0;
        int count = 0;
        foreach (var unit in snapshot.Units)
        {
            if (!members.Contains(unit.Id)) continue;
            x += unit.Pos.X;
            y += unit.Pos.Y;
            count++;
        }
        return (members.Order().ToArray(), count == 0 ? null : new MilliPos((int)(x / count), (int)(y / count)));
    }
}
