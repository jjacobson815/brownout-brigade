using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.Core.Replay;

/// <summary>
/// Records tick-indexed <see cref="ISimCommand"/> streams and periodic state-hash checkpoints
/// from a live <see cref="SimWorld"/> without mutating simulation behavior.
/// </summary>
public sealed class ReplayRecorder
{
    private readonly ulong _seed;
    private readonly string _rulesHash;
    private readonly string _mapId;
    private readonly int _mapWidth;
    private readonly int _mapHeight;
    private readonly int[] _playerIds;
    private readonly int _checkpointIntervalTicks;

    private readonly SortedDictionary<int, List<ISimCommand>> _commandsByTick = new();
    private readonly SortedDictionary<int, ulong> _checkpointsByTick = new();
    private readonly List<ISimCommand> _scratchCommands = new(32);

    private int _maxTickRecorded;
    private bool _initialCheckpointRecorded;
    private int _formatVersion = ReplayData.CurrentFormatVersion;

    public int CheckpointIntervalTicks => _checkpointIntervalTicks;

    public ReplayRecorder(
        ulong seed,
        RulesDatabase rules,
        string mapId,
        int mapWidth,
        int mapHeight,
        IReadOnlyList<int> playerIds,
        int checkpointIntervalTicks = 60)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(playerIds);
        if (string.IsNullOrWhiteSpace(mapId))
        {
            throw new ArgumentException("Map ID cannot be empty.", nameof(mapId));
        }
        if (mapWidth <= 0 || mapHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(mapWidth), "Map dimensions must be positive.");
        }
        if (playerIds.Count == 0)
        {
            throw new ArgumentException("At least one player ID is required.", nameof(playerIds));
        }
        if (checkpointIntervalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(checkpointIntervalTicks), "Checkpoint interval cannot be negative.");
        }

        _seed = seed;
        _rulesHash = RulesHasher.ComputeHexHash(rules);
        _mapId = mapId.Trim();
        _mapWidth = mapWidth;
        _mapHeight = mapHeight;
        _playerIds = playerIds.ToArray();
        _checkpointIntervalTicks = checkpointIntervalTicks;
    }

    /// <summary>
    /// Creates a <see cref="ReplayRecorder"/> initialized from an existing <see cref="SimWorld"/>'s
    /// rules, dimensions, and players.
    /// </summary>
    public static ReplayRecorder ForWorld(SimWorld world, ulong seed, string mapId, int checkpointIntervalTicks = 60)
    {
        ArgumentNullException.ThrowIfNull(world);
        int[] playerIds = world.Players.Select(p => p.PlayerId).ToArray();
        return new ReplayRecorder(
            seed,
            world.Rules,
            mapId,
            world.Map.Width,
            world.Map.Height,
            playerIds,
            checkpointIntervalTicks);
    }

    /// <summary>
    /// Captures the pre-step state hash at the world's current tick (typically tick 0).
    /// </summary>
    public void RecordInitialCheckpoint(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        RecordCheckpoint(world.CurrentTick, world.ComputeStateHash());
        _initialCheckpointRecorded = true;
    }

    /// <summary>
    /// Captures all pending commands queued on <paramref name="world"/> for <see cref="SimWorld.CurrentTick"/>,
    /// preserves their exact execution order, steps the simulation by one tick, and records a checkpoint
    /// when aligned with <see cref="CheckpointIntervalTicks"/>.
    /// </summary>
    public void CaptureAndStep(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

        if (!_initialCheckpointRecorded && world.CurrentTick == 0)
        {
            RecordInitialCheckpoint(world);
        }

        int commandTick = world.CurrentTick;
        if (world.CommandQueue.KeepsArrivalOrder)
        {
            // The world is playing an older replay, so what is recorded from it needs that replay's command order too.
            _formatVersion = ReplayData.OldestFormatVersion;
        }
        if (world.CommandQueue.Count > 0)
        {
            _scratchCommands.Clear();
            world.CommandQueue.DrainInto(_scratchCommands);
            for (int i = 0; i < _scratchCommands.Count; i++)
            {
                ISimCommand cmd = _scratchCommands[i];
                RecordCommand(commandTick, cmd);
                world.CommandQueue.Enqueue(cmd);
            }
            _scratchCommands.Clear();
        }

        world.Step();

        int postTick = world.CurrentTick;
        if (postTick > _maxTickRecorded)
        {
            _maxTickRecorded = postTick;
        }

        if (_checkpointIntervalTicks > 0 && postTick % _checkpointIntervalTicks == 0)
        {
            RecordCheckpoint(postTick, world.ComputeStateHash());
        }
    }

    /// <summary>
    /// Directly records a command for a given simulation tick without draining a <see cref="SimWorld"/> queue.
    /// </summary>
    public void RecordCommand(int tick, ISimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "Tick cannot be negative.");
        }

        if (!_commandsByTick.TryGetValue(tick, out var list))
        {
            list = new List<ISimCommand>(4);
            _commandsByTick[tick] = list;
        }
        if (command is AcceptConcessionCommand)
            _formatVersion = ReplayData.ConcessionFormatVersion;
        list.Add(command);
    }

    /// <summary>
    /// Records or updates the state-hash checkpoint for <paramref name="tick"/>.
    /// </summary>
    public void RecordCheckpoint(int tick, ulong stateHash)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "Tick cannot be negative.");
        }
        _checkpointsByTick[tick] = stateHash;
        if (tick > _maxTickRecorded)
        {
            _maxTickRecorded = tick;
        }
    }

    /// <summary>
    /// Builds an immutable <see cref="ReplayData"/> snapshot of everything recorded so far.
    /// When <paramref name="finalWorld"/> is supplied, a final checkpoint at <see cref="SimWorld.CurrentTick"/>
    /// is ensured.
    /// </summary>
    public ReplayData Build(SimWorld? finalWorld = null)
    {
        int totalTicks = _maxTickRecorded;
        if (finalWorld is not null)
        {
            if (finalWorld.CurrentTick > totalTicks)
            {
                totalTicks = finalWorld.CurrentTick;
            }
            if (!_checkpointsByTick.ContainsKey(finalWorld.CurrentTick))
            {
                _checkpointsByTick[finalWorld.CurrentTick] = finalWorld.ComputeStateHash();
            }
        }

        var tickCommands = new List<ReplayTickCommands>(_commandsByTick.Count);
        foreach (var (tick, cmds) in _commandsByTick)
        {
            if (cmds.Count > 0)
            {
                tickCommands.Add(new ReplayTickCommands(tick, cmds.ToArray()));
            }
        }

        var checkpoints = new List<ReplayCheckpoint>(_checkpointsByTick.Count);
        foreach (var (tick, hash) in _checkpointsByTick)
        {
            checkpoints.Add(new ReplayCheckpoint(tick, hash));
        }

        return new ReplayData(
            _formatVersion,
            _seed,
            _rulesHash,
            _mapId,
            _mapWidth,
            _mapHeight,
            _playerIds.ToArray(),
            totalTicks,
            tickCommands.AsReadOnly(),
            checkpoints.AsReadOnly());
    }
}
