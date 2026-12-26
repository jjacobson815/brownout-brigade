using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.Core.Replay;

/// <summary>
/// Records a checkpoint hash divergence detected during replay playback.
/// </summary>
public sealed record ReplayCheckpointMismatch(int Tick, ulong ExpectedHash, ulong ActualHash);

/// <summary>
/// Summary of a deterministic replay playback run. <paramref name="IsMatch"/> is true only when at least one recorded
/// checkpoint was compared and none differed; a run without checkpoints is unverified, not matching.
/// </summary>
public sealed record ReplayPlaybackResult(
    bool IsMatch,
    int TicksExecuted,
    ulong FinalHash,
    ReplayCheckpointMismatch? FirstMismatch,
    int CheckpointsVerified)
{
    public bool IsVerified => CheckpointsVerified > 0;
}

/// <summary>
/// Deterministically replays a recorded <see cref="ReplayData"/> command stream onto a <see cref="SimWorld"/>
/// and verifies rules-hash compatibility and checkpoint state hashes.
/// </summary>
public sealed class ReplayPlayer
{
    private readonly ReplayData _replay;
    private readonly Dictionary<int, IReadOnlyList<ISimCommand>> _commandsByTick;
    private readonly Dictionary<int, ulong> _checkpointsByTick;
    private readonly bool _verifyRulesHash;
    private SimWorld? _validatedWorld;
    private SimWorld? _startCheckedWorld;

    public ReplayData Replay => _replay;

    public ReplayPlayer(ReplayData replay, RulesDatabase rules, bool verifyRulesHash = true)
    {
        ArgumentNullException.ThrowIfNull(replay);
        ArgumentNullException.ThrowIfNull(rules);
        ReplayData.ValidateQueuedCommandVersion(replay);

        if (verifyRulesHash)
        {
            string actualRulesHash = RulesHasher.ComputeHexHash(rules);
            if (!string.Equals(actualRulesHash, replay.RulesHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new ReplayValidationException(
                    $"Rules hash mismatch: replay expects '{replay.RulesHash}', current rules produced '{actualRulesHash}'.");
            }
        }

        _replay = replay;
        _verifyRulesHash = verifyRulesHash;
        _commandsByTick = new Dictionary<int, IReadOnlyList<ISimCommand>>(replay.TickCommands.Count);
        for (int i = 0; i < replay.TickCommands.Count; i++)
        {
            var frame = replay.TickCommands[i];
            _commandsByTick[frame.Tick] = frame.Commands;
        }

        _checkpointsByTick = new Dictionary<int, ulong>(replay.Checkpoints.Count);
        for (int i = 0; i < replay.Checkpoints.Count; i++)
        {
            var cp = replay.Checkpoints[i];
            _checkpointsByTick[cp.Tick] = cp.StateHash;
        }
    }

    /// <summary>
    /// Throws unless <paramref name="world"/> can play this replay: same rules (unless rules checking is off), map size
    /// and players, and standing at tick 0 or at a recorded checkpoint. Playback calls this once for each world.
    /// </summary>
    public void ValidateWorld(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (ReferenceEquals(world, _validatedWorld))
        {
            return;
        }
        if (_verifyRulesHash)
        {
            string worldRulesHash = RulesHasher.ComputeHexHash(world.Rules);
            if (!string.Equals(worldRulesHash, _replay.RulesHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new ReplayValidationException(
                    $"Rules hash mismatch: replay expects '{_replay.RulesHash}', the world uses '{worldRulesHash}'.");
            }
        }
        if (world.Map.Width != _replay.MapWidth || world.Map.Height != _replay.MapHeight)
        {
            throw new ReplayValidationException(
                $"Map size mismatch: replay expects {_replay.MapWidth}x{_replay.MapHeight}, the world is {world.Map.Width}x{world.Map.Height}.");
        }
        if (!world.Players.Select(p => p.PlayerId).Order().SequenceEqual(_replay.PlayerIds.Order()))
        {
            throw new ReplayValidationException("Player mismatch: the world's players are not the replay's players.");
        }
        if (world.CurrentTick != 0 && !_checkpointsByTick.ContainsKey(world.CurrentTick))
        {
            throw new ReplayValidationException(
                $"The world starts at tick {world.CurrentTick}, where the replay has no checkpoint to confirm its state.");
        }
        _validatedWorld = world;
    }

    /// <summary>
    /// Enqueues all recorded commands for <see cref="SimWorld.CurrentTick"/> without stepping, and has the world run
    /// them in the order that the replay's format version used.
    /// </summary>
    public void EnqueueCommandsForCurrentTick(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        world.CommandQueue.KeepsArrivalOrder = _replay.KeepsArrivalOrder;
        if (_commandsByTick.TryGetValue(world.CurrentTick, out var commands))
        {
            for (int i = 0; i < commands.Count; i++)
            {
                world.EnqueueCommand(commands[i]);
            }
        }
    }

    /// <summary>
    /// Enqueues recorded commands for the current tick, advances <paramref name="world"/> by one tick,
    /// and verifies any checkpoint at the resulting tick. A world that differs from the checkpoint it starts at is
    /// reported and not stepped.
    /// </summary>
    public ReplayCheckpointMismatch? StepNext(SimWorld world)
    {
        ValidateWorld(world);
        if (!ReferenceEquals(world, _startCheckedWorld))
        {
            var startMismatch = VerifyCheckpointAtCurrentTick(world, out _);
            if (startMismatch is not null) return startMismatch;
            _startCheckedWorld = world;
        }
        EnqueueCommandsForCurrentTick(world);
        world.Step();
        return VerifyCheckpointAtCurrentTick(world, out _);
    }

    /// <summary>
    /// Replays from <paramref name="world"/>'s current tick through <see cref="ReplayData.TotalTicks"/>.
    /// </summary>
    public ReplayPlaybackResult PlayToEnd(SimWorld world, bool stopOnFirstMismatch = true) =>
        PlayToTick(world, _replay.TotalTicks, stopOnFirstMismatch);

    /// <summary>
    /// Replays from <paramref name="world"/>'s current tick up to <paramref name="targetTick"/>.
    /// </summary>
    public ReplayPlaybackResult PlayToTick(SimWorld world, int targetTick, bool stopOnFirstMismatch = true)
    {
        ValidateWorld(world);
        if (targetTick < world.CurrentTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetTick),
                $"Target tick {targetTick} is behind world tick {world.CurrentTick}.");
        }

        ReplayCheckpointMismatch? firstMismatch = null;
        int checkpointsVerified = 0;
        int startTick = world.CurrentTick;

        // Verify initial checkpoint at startTick if one exists (e.g., tick 0).
        var initialMismatch = VerifyCheckpointAtCurrentTick(world, out bool checkedInitial);
        if (checkedInitial)
        {
            checkpointsVerified++;
        }
        if (initialMismatch is not null)
        {
            firstMismatch = initialMismatch;
            if (stopOnFirstMismatch)
            {
                return new ReplayPlaybackResult(
                    IsMatch: false,
                    TicksExecuted: 0,
                    FinalHash: initialMismatch.ActualHash,
                    FirstMismatch: firstMismatch,
                    CheckpointsVerified: checkpointsVerified);
            }
        }

        _startCheckedWorld = world;
        while (world.CurrentTick < targetTick)
        {
            EnqueueCommandsForCurrentTick(world);
            world.Step();

            var mismatch = VerifyCheckpointAtCurrentTick(world, out bool checkedNow);
            if (checkedNow)
            {
                checkpointsVerified++;
            }
            if (mismatch is not null && firstMismatch is null)
            {
                firstMismatch = mismatch;
                if (stopOnFirstMismatch)
                {
                    return new ReplayPlaybackResult(
                        IsMatch: false,
                        TicksExecuted: world.CurrentTick - startTick,
                        FinalHash: mismatch.ActualHash,
                        FirstMismatch: firstMismatch,
                        CheckpointsVerified: checkpointsVerified);
                }
            }
        }

        ulong finalHash = world.ComputeStateHash();
        return new ReplayPlaybackResult(
            IsMatch: firstMismatch is null && checkpointsVerified > 0,
            TicksExecuted: world.CurrentTick - startTick,
            FinalHash: finalHash,
            FirstMismatch: firstMismatch,
            CheckpointsVerified: checkpointsVerified);
    }

    internal void ThrowIfStartDiffers(SimWorld world)
    {
        if (VerifyCheckpointAtCurrentTick(world, out _) is { } mismatch)
        {
            throw new ReplayValidationException(
                $"The world does not match the replay's checkpoint at tick {mismatch.Tick}.");
        }
    }

    private ReplayCheckpointMismatch? VerifyCheckpointAtCurrentTick(SimWorld world, out bool hadCheckpoint)
    {
        if (!_checkpointsByTick.TryGetValue(world.CurrentTick, out ulong expectedHash))
        {
            hadCheckpoint = false;
            return null;
        }

        hadCheckpoint = true;
        ulong actualHash = world.ComputeStateHash();
        return actualHash == expectedHash
            ? null
            : new ReplayCheckpointMismatch(world.CurrentTick, expectedHash, actualHash);
    }
}
