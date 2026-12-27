using System.Security.Cryptography;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rts.Core.AI;
using Rts.Core.Missions;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;

namespace Rts.Core.Replay;

/// <summary>
/// A local single-player match and its save history. No renderer, menu, or wall-clock
/// behavior: the caller submits local commands and advances complete simulation ticks.
/// </summary>
public sealed class MatchSaveSession
{
    // Bump when the saved simulation/AI contract changes, even if the JSON layout does not.
    public const int CurrentVersion = 1;
    public const int MaxSaveBytes = 64 * 1024 * 1024;
    public const int MaxSaveTicks = 2_000_000;
    private const int CheckpointInterval = 60;
    private const int LocalPlayer = 1;
    private const int OpponentPlayer = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Envelope(int Version, string Payload, string Sha256);
    private sealed record Payload(string MapId, string Difficulty, string? MissionId, string Fingerprint, string ReplayJson);
    private sealed record Content(RulesDatabase Rules, MapDefinition Map, AiProfile Ai, MissionDefinition? Mission, string Fingerprint);

    private readonly Content _content;
    private readonly ReplayRecorder _recorder;
    private readonly SkirmishAiController? _opponent;
    private readonly string _fingerprint;
    private int _recordedTick;
    private bool _concessionDeclined;
    private bool _concessionQueued;
    private ISimCommand[] _generatedAtBoundary = [];
    public SimWorld World { get; }
    public MatchStatsRecorder Stats { get; }
    public MapDefinition Map { get; }
    public MissionDefinition? Mission { get; }
    public string Difficulty { get; }
    public ulong Seed { get; }
    // Identity of the exact file reconstructed by Restore, never a path or a game rule.
    public string? RestoredSaveDigest { get; private set; }

    public sealed record SaveInfo(string ScenarioName, string Difficulty, int TotalTicks, int TickRateHz);
    public readonly record struct RestoreProgress(int CompletedTicks, int TotalTicks);

    private MatchSaveSession(Content content, ulong seed)
    {
        _content = content;
        Map = content.Map;
        Mission = content.Mission;
        Difficulty = content.Ai.Id;
        Seed = seed;
        _fingerprint = content.Fingerprint;
        World = new SimWorld(content.Rules, seed, Map.Width, Map.Height, LocalPlayer, OpponentPlayer);
        Map.ApplyTo(World);
        if (Mission is not null) World.AttachMission(Mission);
        Stats = new MatchStatsRecorder(World);
        _opponent = Mission is null || Mission.EnemyAiEnabled
            ? new SkirmishAiController(OpponentPlayer, content.Rules, content.Ai, unchecked(seed + 1))
            : null;
        _recorder = ReplayRecorder.ForWorld(World, seed, Map.Id, CheckpointInterval);
        _recorder.RecordInitialCheckpoint(World);
        RecordBoundary();
    }

    public static MatchSaveSession Create(string dataDirectory, string mapId, string difficulty, ulong seed, string? missionId = null)
        => new(LoadContent(dataDirectory, mapId, difficulty, missionId), seed);

    public bool ConcessionOffered => !_concessionDeclined && !_concessionQueued && Mission is null &&
        World.CanAcceptConcession(LocalPlayer, OpponentPlayer);

    public void DecideConcession(bool accept)
    {
        if (!ConcessionOffered) return;
        if (accept) Submit(new AcceptConcessionCommand(LocalPlayer, OpponentPlayer));
        else _concessionDeclined = true;
    }

    public void Submit(ISimCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.PlayerId != LocalPlayer) throw new ArgumentException("Only local-player commands can be submitted.", nameof(command));
        if (command is AcceptConcessionCommand concession)
        {
            if (!ConcessionOffered || concession.OpponentPlayerId != OpponentPlayer)
                throw new ReplayValidationException("No eligible opponent surrender offer.");
            _concessionQueued = true;
        }
        World.EnqueueCommand(command);
    }

    public void Step()
    {
        RequireRecordedBoundary();
        if (World.Match.Phase != MatchPhase.Ended) _opponent?.Think(World);
        _recorder.CaptureAndStep(World);
        Stats.RecordTick(World);
        _concessionQueued = false;
        RecordBoundary();
    }

    private void RecordBoundary()
    {
        _recordedTick = World.CurrentTick;
        // Mission scripts can enqueue an order from within the previous Step. It is
        // already present before any local input or next-tick AI decision.
        _generatedAtBoundary = World.CommandQueue.Count == 0 ? [] : World.CommandQueue.SnapshotPending();
    }

    private void RequireRecordedBoundary()
    {
        if (World.CurrentTick != _recordedTick)
            throw new ReplayValidationException("The match was stepped outside its recording session.");
    }

    /// <summary>
    /// Saves exactly the completed tick boundary and any local commands waiting for the
    /// next tick. Does not step the match or erase an existing save before the replacement
    /// has been written and flushed. The caller chooses the single slot path.
    /// </summary>
    public void Save(string path)
    {
        RequireRecordedBoundary();
        if (World.Match.Phase != MatchPhase.InProgress)
            throw new ReplayValidationException("Only an in-progress match can be saved.");
        if (World.CurrentTick > MaxSaveTicks)
            throw new ReplayValidationException("The match exceeds the supported save length.");
        if (World.CommandQueue.KeepsArrivalOrder)
            throw new ReplayValidationException("A legacy replay cannot be saved as a live match.");

        ReplayData replay = _recorder.Build(World);
        var pending = World.CommandQueue.SnapshotPending();
        if (pending.Any(c => c.PlayerId is not (LocalPlayer or OpponentPlayer)) ||
            !ReplayData.CommandsEqual(_generatedAtBoundary.Where(c => c.PlayerId == OpponentPlayer).ToArray(),
                pending.Where(c => c.PlayerId == OpponentPlayer).ToArray()) ||
            !LocalPrefixMatches(_generatedAtBoundary, pending))
            throw new ReplayValidationException("Saved match has unexpected pending commands.");
        if (pending.Length > 0)
            replay = replay with
            {
                FormatVersion = pending.Any(c => c is AcceptConcessionCommand) ? ReplayData.ConcessionFormatVersion : replay.FormatVersion,
                TickCommands = replay.TickCommands.Append(new ReplayTickCommands(World.CurrentTick, pending)).ToArray()
            };

        ValidateCommandMetadata(replay, World.Rules);
        string payload = JsonSerializer.Serialize(new Payload(Map.Id, Difficulty, Mission?.Id, _fingerprint, replay.ToJson()), JsonOptions);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(CurrentVersion, payload, Hash(payload)), JsonOptions);
        if (bytes.Length > MaxSaveBytes) throw new ReplayValidationException("The saved match is too large.");

        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static (Payload Payload, ReplayData Replay, string Digest) ReadSave(string path)
    {
        Envelope envelope;
        Payload payload;
        ReplayData replay;
        string digest;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > MaxSaveBytes)
                throw new ReplayValidationException("Invalid saved match file length.");
            digest = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
            envelope = JsonSerializer.Deserialize<Envelope>(stream, JsonOptions)
                ?? throw new ReplayValidationException("Saved match envelope is missing.");
            if (envelope.Version != CurrentVersion)
                throw new ReplayValidationException("Saved match is from an incompatible version.");
            if (string.IsNullOrEmpty(envelope.Payload) || !string.Equals(Hash(envelope.Payload), envelope.Sha256, StringComparison.Ordinal))
                throw new ReplayValidationException("Saved match checksum is invalid.");
            payload = JsonSerializer.Deserialize<Payload>(envelope.Payload, JsonOptions)
                ?? throw new ReplayValidationException("Saved match payload is missing.");
            if (string.IsNullOrWhiteSpace(payload.MapId) || string.IsNullOrWhiteSpace(payload.Difficulty) ||
                string.IsNullOrWhiteSpace(payload.Fingerprint) || string.IsNullOrWhiteSpace(payload.ReplayJson))
                throw new ReplayValidationException("Saved match metadata is incomplete.");
            replay = ReplayData.FromJson(payload.ReplayJson);
            // Our save writer emits canonical replay JSON. Refuse lossy legacy
            // parsing (for example omitted tile coordinates or padded seeds),
            // without changing the general replay reader's compatibility.
            if (!string.Equals(payload.ReplayJson, replay.ToJson(), StringComparison.Ordinal))
                throw new ReplayValidationException("Saved match replay JSON is not canonical.");
        }
        catch (JsonException ex)
        {
            throw new ReplayValidationException("Saved match JSON is damaged.", ex);
        }

        return (payload, replay, digest);
    }

    private static Content ResolveSaveContent(string dataDirectory, Payload payload, ReplayData replay)
    {
        Content content;
        try { content = LoadContent(dataDirectory, payload.MapId, payload.Difficulty, payload.MissionId); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or
            IOException or MapValidationException or MissionValidationException or AiValidationException or RulesValidationException)
        {
            throw new ReplayValidationException("Saved match scenario is unavailable or incompatible.", ex);
        }

        if (!string.Equals(content.Fingerprint, payload.Fingerprint, StringComparison.Ordinal))
            throw new ReplayValidationException("Saved match rules, opponent, map, mission or game version fingerprint differs.");
        if (replay.FormatVersion is not (ReplayData.CurrentFormatVersion or ReplayData.ConcessionFormatVersion) || replay.TotalTicks > MaxSaveTicks ||
            replay.MapId != content.Map.Id || replay.MapWidth != content.Map.Width || replay.MapHeight != content.Map.Height ||
            !replay.PlayerIds.SequenceEqual(new[] { LocalPlayer, OpponentPlayer }) ||
            !string.Equals(replay.RulesHash, RulesHasher.ComputeHexHash(content.Rules), StringComparison.Ordinal))
            throw new ReplayValidationException("Saved match replay metadata is incompatible.");

        return content;
    }

    /// <summary>Inspect the saved scenario without advancing simulation or warming AI.</summary>
    public static SaveInfo Inspect(string path, string dataDirectory)
    {
        var (payload, replay, _) = ReadSave(path);
        var content = ResolveSaveContent(dataDirectory, payload, replay);
        return new SaveInfo(content.Mission?.Name ?? content.Map.Name, content.Ai.Id,
            replay.TotalTicks, content.Rules.Sim.TickRateHz);
    }

    /// <summary>
    /// Fully checks and reconstructs a save in isolation before returning it. No files
    /// are changed. Progress is delivered from the calling thread, with final completion
    /// reported only after validating checkpoints and pending commands.
    /// </summary>
    public static MatchSaveSession Restore(string path, string dataDirectory,
        CancellationToken cancellationToken = default, IProgress<RestoreProgress>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (payload, replay, digest) = ReadSave(path);
        cancellationToken.ThrowIfCancellationRequested();
        Content content = ResolveSaveContent(dataDirectory, payload, replay);

        var frames = replay.TickCommands.ToDictionary(f => f.Tick, f => f.Commands);
        var checkpoints = replay.Checkpoints.ToDictionary(c => c.Tick, c => c.StateHash);
        if (frames.Any(f => f.Key > replay.TotalTicks || f.Value.Count == 0 ||
                f.Value.Any(c => c.PlayerId is not (LocalPlayer or OpponentPlayer))) ||
            checkpoints.Keys.Any(t => t > replay.TotalTicks) ||
            !checkpoints.ContainsKey(0) || !checkpoints.ContainsKey(replay.TotalTicks))
            throw new ReplayValidationException("Saved match has invalid command or checkpoint boundaries.");
        for (int tick = 0; tick < replay.TotalTicks; tick += CheckpointInterval)
            if (!checkpoints.ContainsKey(tick))
                throw new ReplayValidationException($"Saved match is missing checkpoint {tick}.");
        ValidateCommandMetadata(replay, content.Rules);
        var pending = frames.TryGetValue(replay.TotalTicks, out var savedPending) ? savedPending : Array.Empty<ISimCommand>();

        var session = new MatchSaveSession(content, replay.Seed);
        var generated = new List<ISimCommand>(32);
        void VerifyCheckpoint()
        {
            if (!checkpoints.TryGetValue(session.World.CurrentTick, out ulong expected)) return;
            ulong actual = session.World.ComputeStateHash();
            if (actual != expected)
                throw new ReplayValidationException($"Saved match diverged at tick {session.World.CurrentTick}.");
            // Preserve extra checkpoints created by previous saves as well as periodic ones.
            session._recorder.RecordCheckpoint(session.World.CurrentTick, actual);
        }
        VerifyCheckpoint();
        progress?.Report(new RestoreProgress(0, replay.TotalTicks));
        while (session.World.CurrentTick < replay.TotalTicks)
        {
            int tick = session.World.CurrentTick;
            if ((tick & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (tick > 0) progress?.Report(new RestoreProgress(tick, replay.TotalTicks));
            }
            if (session.World.Match.Phase == MatchPhase.Ended)
                throw new ReplayValidationException("Saved match ended before the saved tick.");
            var expected = frames.TryGetValue(tick, out var commands) ? commands : Array.Empty<ISimCommand>();
            session.ReplayRecordedTick(expected, generated);
            VerifyCheckpoint();
        }
        if (session.World.Match.Phase != MatchPhase.InProgress)
            throw new ReplayValidationException("Saved match is no longer in progress.");
        session.QueueRecordedLocalSuffix(pending);
        if (!ReplayData.CommandsEqual(session.World.CommandQueue.SnapshotPending(), pending))
            throw new ReplayValidationException("Saved match pending commands diverged.");
        cancellationToken.ThrowIfCancellationRequested();
        session.RestoredSaveDigest = digest;
        progress?.Report(new RestoreProgress(replay.TotalTicks, replay.TotalTicks));
        return session;
    }

    // Shared reconstruction path for Continue and post-match viewing. Mission
    // commands already waiting at the tick boundary are NOT submitted twice.
    private void ReplayRecordedTick(IReadOnlyList<ISimCommand> expected, List<ISimCommand> generated)
    {
        RequireRecordedBoundary();
        if (World.Match.Phase == MatchPhase.Ended)
            throw new ReplayValidationException("Recorded match ended before the expected tick.");
        QueueRecordedLocalSuffix(expected);
        _opponent?.Think(World);
        generated.Clear();
        World.CommandQueue.DrainInto(generated);
        if (!ReplayData.CommandsEqual(generated, expected))
            throw new ReplayValidationException($"Recorded opponent commands diverged at tick {World.CurrentTick}.");
        foreach (var command in expected) World.EnqueueCommand(command);
        _recorder.CaptureAndStep(World);
        Stats.RecordTick(World);
        _concessionQueued = false;
        RecordBoundary();
    }

    /// <summary>
    /// Creates an isolated read-only playback of a completed recording. The
    /// original session is frozen and retained by the caller. No file is read
    /// or written, and no generic replay reader is involved.
    /// </summary>
    public ReplayPlayback WatchCompletedMatch()
    {
        RequireRecordedBoundary();
        if (World.Match.Phase != MatchPhase.Ended)
            throw new ReplayValidationException("Only a completed match can be watched.");
        if (World.CurrentTick > MaxSaveTicks)
            throw new ReplayValidationException("The match exceeds the supported replay length.");
        if (World.CommandQueue.KeepsArrivalOrder)
            throw new ReplayValidationException("Legacy arrival order is not supported for last-match playback.");
        // Build a detached snapshot and append its final checkpoint only to
        // that snapshot. Watching must not change the original recorder either.
        var replay = _recorder.Build();
        ulong finalHash = World.ComputeStateHash();
        if (replay.TotalTicks != World.CurrentTick)
            throw new ReplayValidationException("Recorded match final tick differs from the original.");
        if (!replay.Checkpoints.Any(c => c.Tick == replay.TotalTicks))
            replay = replay with
            {
                Checkpoints = replay.Checkpoints.Append(new ReplayCheckpoint(replay.TotalTicks, finalHash)).ToArray()
            };
        return new ReplayPlayback(new MatchSaveSession(_content, Seed), replay, finalHash);
    }

    public sealed class ReplayPlayback
    {
        private readonly MatchSaveSession _session;
        private readonly Dictionary<int, IReadOnlyList<ISimCommand>> _frames;
        private readonly Dictionary<int, ulong> _checkpoints;
        private readonly List<ISimCommand> _generated = new(32);
        private readonly ulong _finalHash;

        internal ReplayPlayback(MatchSaveSession session, ReplayData replay, ulong finalHash)
        {
            _session = session;
            _frames = replay.TickCommands.ToDictionary(f => f.Tick, f => f.Commands);
            _checkpoints = replay.Checkpoints.ToDictionary(c => c.Tick, c => c.StateHash);
            _finalHash = finalHash;
            TotalTicks = replay.TotalTicks;
            if (!_checkpoints.ContainsKey(0) || !_checkpoints.ContainsKey(TotalTicks))
                throw new ReplayValidationException("Recorded match has no initial or final checkpoint.");
            VerifyCheckpoint();
        }

        public SimWorld World => _session.World;
        public MatchStatsRecorder Stats => _session.Stats;
        public MapDefinition Map => _session.Map;
        public MissionDefinition? Mission => _session.Mission;
        public string Difficulty => _session.Difficulty;
        public ulong Seed => _session.Seed;
        public int TotalTicks { get; }
        public bool Finished => World.CurrentTick == TotalTicks;

        private void VerifyCheckpoint()
        {
            if (_checkpoints.TryGetValue(World.CurrentTick, out ulong expected) && World.ComputeStateHash() != expected)
                throw new ReplayValidationException($"Watched match diverged at tick {World.CurrentTick}.");
        }

        /// <returns>True if one original tick was played; false after the final tick.</returns>
        public bool Step()
        {
            if (Finished) return false;
            var expected = _frames.TryGetValue(World.CurrentTick, out var commands) ? commands : Array.Empty<ISimCommand>();
            _session.ReplayRecordedTick(expected, _generated);
            VerifyCheckpoint();
            if (Finished && (World.Match.Phase != MatchPhase.Ended || World.ComputeStateHash() != _finalHash))
                throw new ReplayValidationException("Watched match final state differs from the original.");
            return true;
        }
    }

    private static void ValidateCommandMetadata(ReplayData replay, RulesDatabase rules)
    {
        int milliPerTile = rules.Sim.MilliPerTile;
        bool IsRepresentable(int coordinate)
        {
            long origin = (long)coordinate * milliPerTile;
            return origin >= int.MinValue && origin + milliPerTile / 2 <= int.MaxValue;
        }

        foreach (var frame in replay.TickCommands)
        foreach (var command in frame.Commands)
        {
            var defId = command switch
            {
                QueueBuildCommand c => c.DefId,
                CancelBuildCommand c => c.DefId,
                PlaceBuildingCommand c => c.DefId,
                _ => null
            };
            if (defId is not null && (command is PlaceBuildingCommand
                ? !rules.TryGetBuilding(defId, out _)
                : !rules.TryGetBuilding(defId, out _) && !rules.TryGetUnit(defId, out _)))
                throw new ReplayValidationException("Saved match references an unknown definition.");

            Int2? tile = command switch
            {
                PlaceBuildingCommand c => c.OriginTile,
                MoveUnitsCommand c => c.TargetTile,
                AttackMoveCommand c => c.TargetTile,
                QueueMoveUnitsCommand c => c.TargetTile,
                QueueAttackMoveCommand c => c.TargetTile,
                AirStrikeCommand c => c.TargetTile,
                SetRallyPointCommand c => c.TargetTile,
                _ => null
            };
            // Normal ground clicks can fall outside the map and are processed
            // by the simulation. Reject only coordinates that cannot safely
            // represent a position in the simulation's integer units.
            if (tile is { } t && (!IsRepresentable(t.X) || !IsRepresentable(t.Y)))
                throw new ReplayValidationException("Saved match has unrepresentable tile coordinates.");
        }
    }

    private static bool LocalPrefixMatches(IReadOnlyList<ISimCommand> generated, IReadOnlyList<ISimCommand> expected)
    {
        if (generated.Count == 0) return true;
        var prefix = generated.Where(c => c.PlayerId == LocalPlayer).ToArray();
        if (prefix.Length == 0) return true;
        var saved = expected.Where(c => c.PlayerId == LocalPlayer).ToArray();
        return prefix.Length <= saved.Length && ReplayData.CommandsEqual(prefix, saved.Take(prefix.Length).ToArray());
    }

    private void QueueRecordedLocalSuffix(IReadOnlyList<ISimCommand> expected)
    {
        // Scripted mission orders are regenerated as a side effect of Step. Retain
        // their per-player prefix and enqueue only the remaining external input.
        if (!LocalPrefixMatches(_generatedAtBoundary, expected))
            throw new ReplayValidationException($"Saved match scripted local commands diverged at tick {World.CurrentTick}.");
        int alreadyQueued = _generatedAtBoundary.Count(c => c.PlayerId == LocalPlayer);
        foreach (var command in expected)
            if (command.PlayerId == LocalPlayer && alreadyQueued-- <= 0) Submit(command);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static Content LoadContent(string dataDirectory, string mapId, string difficulty, string? missionId)
    {
        // Identifiers are resolved from the validated catalog, never used as paths.
        string rulesJson = File.ReadAllText(Path.Combine(dataDirectory, "rules.json"));
        var rules = RulesDatabase.LoadFromJson(rulesJson);
        string aiJson = File.ReadAllText(Path.Combine(dataDirectory, "ai.json"));
        var ai = AiDatabase.LoadFromJson(aiJson).GetProfile(difficulty);
        var maps = Directory.GetFiles(Path.Combine(dataDirectory, "maps"), "*.json")
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p =>
            {
                string json = File.ReadAllText(p);
                return (Map: MapDefinition.LoadFromJson(json, rules, Path.GetFileName(p)), Json: json);
            }).ToArray();
        if (maps.Length == 0 || maps.Select(m => m.Map.Id).Distinct(StringComparer.Ordinal).Count() != maps.Length ||
            maps.Any(m => !m.Map.Starts.Select(s => s.PlayerId).Order().SequenceEqual(new[] { LocalPlayer, OpponentPlayer })))
            throw new ReplayValidationException("Invalid saved match map catalog.");
        var selected = maps.SingleOrDefault(m => m.Map.Id == mapId);
        if (selected.Map is null) throw new ReplayValidationException("Saved match map is unavailable.");
        MissionDefinition? mission = null;
        string missionJson = "";
        if (missionId is not null)
        {
            var all = Directory.GetFiles(Path.Combine(dataDirectory, "missions"), "*.json")
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p =>
                {
                    string json = File.ReadAllText(p);
                    return (Mission: MissionDefinition.LoadFromJson(json, rules), Json: json);
                }).ToArray();
            if (all.Select(m => m.Mission.Id).Distinct(StringComparer.Ordinal).Count() != all.Length)
                throw new ReplayValidationException("Invalid saved match mission catalog.");
            var chosen = all.SingleOrDefault(m => m.Mission.Id == missionId);
            if (chosen.Mission is null || chosen.Mission.MapId != mapId || chosen.Mission.Difficulty != difficulty)
                throw new ReplayValidationException("Saved mission map or difficulty differs from the mission catalog.");
            missionJson = chosen.Json;
            mission = MissionDefinition.LoadFromJson(missionJson, rules, selected.Map);
        }
        // Content-based, platform newline independent. The SDK's informational version
        // includes the source revision for repository builds. CurrentVersion also guards
        // compatibility in builds without revision metadata.
        string fingerprint = Hash(JsonSerializer.Serialize(new[] {
            CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            typeof(MatchSaveSession).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(MatchSaveSession).Assembly.GetName().Version!.ToString(),
            RulesHasher.ComputeHexHash(rules), Normalize(aiJson), Normalize(selected.Json), Normalize(missionJson)
        }));
        return new Content(rules, selected.Map, ai, mission, fingerprint);
    }
}
