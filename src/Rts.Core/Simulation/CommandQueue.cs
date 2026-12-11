namespace Rts.Core.Simulation;

/// <summary>
/// Deterministic FIFO queue of simulation commands drained at the start of each SimWorld.Step().
/// </summary>
public sealed class CommandQueue
{
    private readonly Queue<ISimCommand> _pending = new();

    public int Count => _pending.Count;

    public void Enqueue(ISimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _pending.Enqueue(command);
    }

    public void DrainInto(List<ISimCommand> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        while (_pending.Count > 0)
        {
            destination.Add(_pending.Dequeue());
        }
    }
}
