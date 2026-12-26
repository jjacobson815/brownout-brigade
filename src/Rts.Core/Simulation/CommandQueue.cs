namespace Rts.Core.Simulation;

/// <summary>
/// Deterministic queue of simulation commands drained at the start of each SimWorld.Step().
/// Commands arriving in the same tick are ordered canonically by <see cref="ISimCommand.PlayerId"/> ascending,
/// preserving exact FIFO arrival order among commands from the same player so cross-player network arrival
/// order can never cause lockstep divergence.
/// </summary>
public sealed class CommandQueue
{
    private readonly List<(ISimCommand Command, long Sequence)> _pending = new();
    private long _nextSequence;

    public int Count => _pending.Count;

    /// <summary>
    /// Runs commands in plain arrival order across all players, as the game did before replay format 2.
    /// Only playback of older replays sets this; live matches must leave it off to stay in step.
    /// </summary>
    public bool KeepsArrivalOrder { get; set; }

    public void Enqueue(ISimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _pending.Add((command, _nextSequence++));
    }

    /// <summary>Returns a snapshot without draining or changing pending arrival order.</summary>
    internal ISimCommand[] SnapshotPending() => Count == 0 ? [] : KeepsArrivalOrder
        ? _pending.Select(x => x.Command).ToArray()
        : _pending.OrderBy(x => x.Command.PlayerId).ThenBy(x => x.Sequence).Select(x => x.Command).ToArray();

    public void DrainInto(List<ISimCommand> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_pending.Count == 0)
        {
            return;
        }

        if (_pending.Count > 1 && !KeepsArrivalOrder)
        {
            _pending.Sort(static (a, b) =>
            {
                int cmp = a.Command.PlayerId.CompareTo(b.Command.PlayerId);
                return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
            });
        }

        for (int i = 0; i < _pending.Count; i++)
        {
            destination.Add(_pending[i].Command);
        }

        _pending.Clear();
        _nextSequence = 0;
    }
}
