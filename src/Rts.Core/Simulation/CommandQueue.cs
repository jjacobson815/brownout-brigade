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

    public void Enqueue(ISimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _pending.Add((command, _nextSequence++));
    }

    public void DrainInto(List<ISimCommand> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_pending.Count == 0)
        {
            return;
        }

        if (_pending.Count > 1)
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
