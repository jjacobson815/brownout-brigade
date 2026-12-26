using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

public sealed class MatchSaveSessionTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "brownout-save-test-" + Guid.NewGuid().ToString("N"));
    private static string Data => MissionSystemTests.ResolveDataDirectory();
    private string Slot => Path.Combine(_directory, "match.save");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static string Stats(MatchStatsRecorder stats) => JsonSerializer.Serialize(stats.GetReportForViewer(1));
    private static void Verify(SimWorld world, MatchStatsRecorder stats, MatchSaveSession session)
    {
        Assert.Equal(world.CurrentTick, session.World.CurrentTick);
        Assert.Equal(world.ComputeStateHash(), session.World.ComputeStateHash());
        Assert.Equal(Stats(stats), Stats(session.Stats));
    }

    private static ISimCommand[] Input(SimWorld world)
    {
        // The same legal local-input attempt is submitted to independent live/control matches.
        if (world.CurrentTick == 0) return [new QueueBuildCommand(1, "refinery")];
        if (world.CurrentTick % 77 == 0)
        {
            var own = world.Units.FirstOrDefault(u => u.OwnerId == 1 && u.DefId == "light_tank");
            if (own is not null)
                return [new MoveUnitsCommand(1, [own.Id], new Int2(13 + (world.CurrentTick / 77 % 3), 18))];
        }
        if (world.CurrentTick % 131 == 0) return [new QueueBuildCommand(1, "light_tank")];
        return [];
    }

    private static ReplayData ReadReplay(string path)
    {
        var envelope = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        return ReplayData.FromJson(JsonNode.Parse(envelope["payload"]!.GetValue<string>())!["replayJson"]!.GetValue<string>());
    }

    private static void RewritePayload(string path, Action<JsonObject> change)
    {
        var envelope = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var payload = JsonNode.Parse(envelope["payload"]!.GetValue<string>())!.AsObject();
        change(payload);
        string json = payload.ToJsonString();
        envelope["payload"] = json;
        envelope["sha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        File.WriteAllText(path, envelope.ToJsonString());
    }

    private sealed class CaptureProgress(Action<MatchSaveSession.RestoreProgress> report) :
        IProgress<MatchSaveSession.RestoreProgress>
    {
        public void Report(MatchSaveSession.RestoreProgress value) => report(value);
    }

    [Fact]
    public void MenuInspectionProgressCancellationAndExactFileIdentity()
    {
        var live = MatchSaveSession.Create(Data, "iron_beltway", "normal", 501);
        for (int i = 0; i < 600; i++) live.Step();
        live.Save(Slot);
        byte[] original = File.ReadAllBytes(Slot);
        var info = MatchSaveSession.Inspect(Slot, Data);
        Assert.Equal(live.Map.Name, info.ScenarioName);
        Assert.Equal("normal", info.Difficulty);
        Assert.Equal(600, info.TotalTicks);
        Assert.Equal(live.World.Rules.Sim.TickRateHz, info.TickRateHz);
        var reports = new List<MatchSaveSession.RestoreProgress>();
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            MatchSaveSession.Restore(Slot, Data, cancellation.Token,
                new CaptureProgress(p => { reports.Add(p); if (p.CompletedTicks >= 256) cancellation.Cancel(); })));
        Assert.NotEmpty(reports);
        Assert.All(reports, p => Assert.Equal(600, p.TotalTicks));
        Assert.DoesNotContain(reports, p => p.CompletedTicks == p.TotalTicks);
        Assert.Equal(original, File.ReadAllBytes(Slot));

        reports.Clear();
        var restored = MatchSaveSession.Restore(Slot, Data, progress: new CaptureProgress(reports.Add));
        Assert.Equal(new MatchSaveSession.RestoreProgress(0, 600), reports[0]);
        Assert.Equal(new MatchSaveSession.RestoreProgress(600, 600), reports[^1]);
        Assert.True(reports.Select(p => p.CompletedTicks).SequenceEqual(reports.Select(p => p.CompletedTicks).Order()));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), restored.RestoredSaveDigest);
        Verify(live.World, live.Stats, restored);
        Assert.Equal(original, File.ReadAllBytes(Slot));
    }

    [Theory]
    [InlineData("iron_beltway", "normal", null, 501UL)]
    [InlineData("spillway", "normal", "blackout_watch", 95001UL)]
    public void FinishedMatchPlaybackMatchesEveryTickAndNeverWritesSavedSlot(
        string map, string difficulty, string? mission, ulong seed)
    {
        var live = MatchSaveSession.Create(Data, map, difficulty, seed, mission);
        Assert.Throws<ReplayValidationException>(() => live.WatchCompletedMatch());
        var hashes = new List<ulong> { live.World.ComputeStateHash() };
        void StepLive()
        {
            live.Step();
            hashes.Add(live.World.ComputeStateHash());
        }

        live.Submit(new QueueBuildCommand(1, "refinery"));
        for (int i = 0; i < 907; i++) StepLive();
        Assert.Equal(MatchPhase.InProgress, live.World.Match.Phase);
        live.Submit(new QueueBuildCommand(1, "power_plant"));
        live.Save(Slot);
        byte[] originalFile = File.ReadAllBytes(Slot);
        var before = live.World.ComputeStateHash();
        live = MatchSaveSession.Restore(Slot, Data);
        Assert.Equal(before, live.World.ComputeStateHash());
        for (int i = 0; i < 250; i++) StepLive();
        Assert.Equal(MatchPhase.InProgress, live.World.Match.Phase);
        foreach (var building in live.World.Buildings.Where(b => b.OwnerId == 1).ToArray())
            live.Submit(new SellBuildingCommand(1, building.Id));
        for (int i = 0; i < 120 && live.World.Match.Phase != MatchPhase.Ended; i++) StepLive();
        Assert.Equal(MatchPhase.Ended, live.World.Match.Phase);
        int finalTick = live.World.CurrentTick;
        var finalHash = live.World.ComputeStateHash();
        string finalStats = Stats(live.Stats);
        var playback = live.WatchCompletedMatch();
        Assert.Equal(0, playback.World.CurrentTick);
        Assert.Equal(finalTick, playback.TotalTicks);
        Assert.NotSame(live.World, playback.World);
        Assert.Equal(hashes[0], playback.World.ComputeStateHash());
        for (int tick = 1; tick <= finalTick; tick++)
        {
            Assert.True(playback.Step());
            Assert.Equal(hashes[tick], playback.World.ComputeStateHash());
            Assert.Equal(finalHash, live.World.ComputeStateHash());
        }
        Assert.True(playback.Finished);
        Assert.False(playback.Step());
        Assert.Equal(finalTick, playback.World.CurrentTick);
        Assert.Equal(finalHash, playback.World.ComputeStateHash());
        Assert.Equal(finalStats, Stats(playback.Stats));
        Assert.Equal(finalStats, Stats(live.Stats));
        Assert.Equal(originalFile, File.ReadAllBytes(Slot));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("easy")]
    [InlineData("normal")]
    [InlineData("brutal")]
    public void RestoreMatchesIndependentLiveOpponentStatsAndSecondSave(string difficulty)
    {
        const ulong seed = 501;
        var rules = RulesDatabase.LoadFromFile(Path.Combine(Data, "rules.json"));
        var map = MapDefinition.LoadFromFile(Path.Combine(Data, "maps", "iron_beltway.json"), rules);
        var ai = AiDatabase.LoadFromFile(Path.Combine(Data, "ai.json")).GetProfile(difficulty);
        var world = new SimWorld(rules, seed, map.Width, map.Height, 1, 2);
        map.ApplyTo(world);
        var opponent = new SkirmishAiController(2, rules, ai, seed + 1);
        var stats = new MatchStatsRecorder(world);
        var session = MatchSaveSession.Create(Data, map.Id, difficulty, seed);
        SimWorld? coldWorld = null;
        SkirmishAiController? coldOpponent = null;
        int firstColdDivergence = -1;
        void Advance(int target)
        {
            while (world.CurrentTick < target)
            {
                foreach (var command in Input(world))
                {
                    world.EnqueueCommand(command);
                    session.Submit(command);
                    coldWorld?.EnqueueCommand(command);
                }
                Assert.Equal(MatchPhase.InProgress, world.Match.Phase);
                opponent.Think(world);
                world.Step();
                stats.RecordTick(world);
                session.Step();
                Assert.Equal(world.ComputeStateHash(), session.World.ComputeStateHash());
                if (coldWorld is not null && firstColdDivergence < 0)
                {
                    coldOpponent!.Think(coldWorld);
                    coldWorld.Step();
                    if (coldWorld.ComputeStateHash() != world.ComputeStateHash())
                        firstColdDivergence = world.CurrentTick;
                }
            }
            Verify(world, stats, session);
        }

        Advance(907); // intentionally not a periodic checkpoint
        var pending = new QueueBuildCommand(1, "power_plant");
        world.EnqueueCommand(pending);
        session.Submit(pending);
        session.Save(Slot);
        Assert.Equal(907, session.World.CurrentTick);
        Assert.Equal(1, session.World.CommandQueue.Count);
        var original = File.ReadAllBytes(Slot);
        ReplayData first = ReadReplay(Slot);
        Assert.Contains(first.TickCommands.SelectMany(f => f.Commands), c => c.PlayerId == 2);
        Assert.Equal(pending, Assert.Single(first.TickCommands.Single(f => f.Tick == 907).Commands));
        var clock = Stopwatch.StartNew();
        session = MatchSaveSession.Restore(Slot, Data);
        clock.Stop();
        output.WriteLine($"BB-D25 RESTORE {difficulty} ticks={session.World.CurrentTick} elapsedMs={clock.Elapsed.TotalMilliseconds:F1} platform={System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        Verify(world, stats, session);
        Assert.Equal(1, session.World.CommandQueue.Count);
        Assert.Equal(original, File.ReadAllBytes(Slot));

        // A same-seed fresh controller on the right restored world is NOT a resumption.
        coldWorld = MatchSaveSession.Restore(Slot, Data).World;
        coldOpponent = new SkirmishAiController(2, rules, ai, seed + 1);
        Assert.Equal(world.ComputeStateHash(), coldWorld.ComputeStateHash());
        Advance(1179);
        output.WriteLine($"BB-D25 FRESH OPPONENT {difficulty} firstDivergence={firstColdDivergence}");
        Assert.True(firstColdDivergence > 907, "fresh opponent should diverge from uninterrupted control");
        coldWorld = null;
        session.Save(Slot);
        ReplayData second = ReadReplay(Slot);
        Assert.Equal(1179, second.TotalTicks);
        Assert.Equal(first.Checkpoints.Single(c => c.Tick == 907), second.Checkpoints.Single(c => c.Tick == 907));
        foreach (var frame in first.TickCommands.Where(f => f.Tick < 907))
            Assert.True(ReplayData.CommandsEqual(frame.Commands, second.TickCommands.Single(f => f.Tick == frame.Tick).Commands));
        Assert.Contains(second.TickCommands.Single(f => f.Tick == 907).Commands, c => Equals(c, pending));
        Assert.Single(second.TickCommands.Single(f => f.Tick == 907).Commands, c => Equals(c, pending));
        byte[] replaced = File.ReadAllBytes(Slot);
        Assert.NotEqual(original, replaced);
        clock.Restart();
        session = MatchSaveSession.Restore(Slot, Data);
        clock.Stop();
        output.WriteLine($"BB-D25 SECOND RESTORE {difficulty} ticks={session.World.CurrentTick} elapsedMs={clock.Elapsed.TotalMilliseconds:F1}");
        Verify(world, stats, session);
        Advance(1379);
        Assert.Single(Directory.GetFiles(_directory)); // no temporary copy left
    }

    [Fact]
    public void MissionTriggersGoalsAndStatsSurviveReplayWithoutAnOpponent()
    {
        var session = MatchSaveSession.Create(Data, "spillway", "normal", 95001, "blackout_watch");
        session.Submit(new QueueBuildCommand(1, "refinery"));
        for (int i = 0; i < 1301; i++) session.Step();
        Assert.Equal(MatchPhase.InProgress, session.World.Match.Phase);
        session.Save(Slot);
        Assert.Contains(ReadReplay(Slot).TickCommands.SelectMany(f => f.Commands), c => c is AttackMoveCommand { PlayerId: 2 });
        var restored = MatchSaveSession.Restore(Slot, Data);
        Assert.Equal("blackout_watch", restored.Mission!.Id);
        Verify(session.World, session.Stats, restored);
        Assert.Equal(JsonSerializer.Serialize(session.World.CreateSnapshotForPlayer(1).Mission),
            JsonSerializer.Serialize(restored.World.CreateSnapshotForPlayer(1).Mission));
        for (int i = 0; i < 200; i++)
        {
            session.Step();
            restored.Step();
            Assert.Equal(session.World.ComputeStateHash(), restored.World.ComputeStateHash());
        }
        Verify(session.World, session.Stats, restored);
    }

    [Fact]
    public void SaveAtMissionTriggerBoundaryRetainsGeneratedOpponentAndPendingLocalCommandsExactlyOnce()
    {
        var live = MatchSaveSession.Create(Data, "spillway", "normal", 95001, "blackout_watch");
        for (int i = 0; i < 1800 && !live.World.CommandQueue.SnapshotPending().Any(c => c.PlayerId == 2); i++)
            live.Step();
        Assert.Contains(live.World.CommandQueue.SnapshotPending(), c => c is AttackMoveCommand { PlayerId: 2 });
        live.Submit(new QueueBuildCommand(1, "refinery"));
        var expected = live.World.CommandQueue.SnapshotPending();
        live.Save(Slot);
        var restored = MatchSaveSession.Restore(Slot, Data);
        Assert.True(ReplayData.CommandsEqual(expected, restored.World.CommandQueue.SnapshotPending()));
        for (int i = 0; i < 200; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.World.ComputeStateHash(), restored.World.ComputeStateHash());
        }
        Verify(live.World, live.Stats, restored);
    }

    [Fact]
    public void CorruptionWrongVersionFingerprintCheckpointAndOpponentStreamAreRefusedWithoutWriting()
    {
        var session = MatchSaveSession.Create(Data, "proving_ground", "normal", 2026);
        for (int i = 0; i < 143; i++) session.Step();
        session.Save(Slot);
        var original = File.ReadAllBytes(Slot);
        void Refuses(string expected)
        {
            byte[] bytes = File.ReadAllBytes(Slot);
            var exception = Assert.Throws<ReplayValidationException>(() => MatchSaveSession.Restore(Slot, Data));
            Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
            Assert.Equal(bytes, File.ReadAllBytes(Slot));
            File.WriteAllBytes(Slot, original);
        }

        File.WriteAllText(Slot, "{");
        Refuses("damaged");
        var envelope = JsonNode.Parse(File.ReadAllText(Slot))!.AsObject();
        envelope["version"] = MatchSaveSession.CurrentVersion + 1;
        File.WriteAllText(Slot, envelope.ToJsonString());
        Refuses("incompatible version");
        envelope = JsonNode.Parse(File.ReadAllText(Slot))!.AsObject();
        envelope["sha256"] = new string('0', 64);
        File.WriteAllText(Slot, envelope.ToJsonString());
        Refuses("checksum");
        RewritePayload(Slot, p => p["fingerprint"] = new string('0', 64));
        Refuses("fingerprint");

        RewritePayload(Slot, p =>
        {
            var replay = JsonNode.Parse(p["replayJson"]!.GetValue<string>())!.AsObject();
            replay["checkpoints"]!.AsArray()[^1]!["stateHash"] = "0000000000000000";
            p["replayJson"] = replay.ToJsonString();
        });
        Refuses("diverged at tick 143");

        RewritePayload(Slot, p =>
        {
            var replay = JsonNode.Parse(p["replayJson"]!.GetValue<string>())!.AsObject();
            var frames = replay["tickCommands"]!.AsArray();
            int index = frames.ToList().FindIndex(f => f!["commands"]!.AsArray().Any(c => c!["playerId"]!.GetValue<int>() == 2));
            Assert.True(index >= 0);
            frames.RemoveAt(index);
            p["replayJson"] = replay.ToJsonString();
        });
        Refuses("opponent commands diverged");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => MatchSaveSession.Restore(Slot, Data, cancelled.Token));
        Assert.Equal(original, File.ReadAllBytes(Slot));
    }

    [Fact]
    public void ChangedActualScenarioDataAndForgedPendingOpponentAreRefused()
    {
        var session = MatchSaveSession.Create(Data, "proving_ground", "normal", 2026);
        session.Step();
        session.Save(Slot);
        byte[] original = File.ReadAllBytes(Slot);
        string copied = Path.Combine(_directory, "data");
        foreach (var source in Directory.EnumerateFiles(Data, "*.json", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copied, Path.GetRelativePath(Data, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        var mapPath = Path.Combine(copied, "maps", "proving_ground.json");
        var map = JsonNode.Parse(File.ReadAllText(mapPath))!.AsObject();
        map["name"] = "Changed map version";
        File.WriteAllText(mapPath, map.ToJsonString());
        Assert.Contains("fingerprint", Assert.Throws<ReplayValidationException>(() =>
            MatchSaveSession.Restore(Slot, copied)).Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(Slot));

        RewritePayload(Slot, p =>
        {
            var replay = ReplayData.FromJson(p["replayJson"]!.GetValue<string>());
            replay = replay with { TickCommands = replay.TickCommands.Append(new ReplayTickCommands(replay.TotalTicks,
                new ISimCommand[] { new QueueBuildCommand(2, "power_plant") })).ToArray() };
            p["replayJson"] = replay.ToJson();
        });
        byte[] forged = File.ReadAllBytes(Slot);
        Assert.Contains("pending commands diverged", Assert.Throws<ReplayValidationException>(() =>
            MatchSaveSession.Restore(Slot, Data)).Message, StringComparison.Ordinal);
        Assert.Equal(forged, File.ReadAllBytes(Slot));
    }

    [Theory]
    [InlineData("huge tick count")]
    [InlineData("zero ticks with history")]
    [InlineData("command after save")]
    [InlineData("checkpoint after save")]
    [InlineData("empty checkpoints")]
    [InlineData("foreign player")]
    [InlineData("missing coordinates")]
    [InlineData("padded seed")]
    [InlineData("wrong seed")]
    [InlineData("wrong map")]
    [InlineData("unknown definition")]
    [InlineData("overflowing coordinates")]
    public void SaveRefusesReplayValidationGapsEvenWithRecomputedChecksum(string mutation)
    {
        var session = MatchSaveSession.Create(Data, "proving_ground", "normal", 2026);
        session.Step();
        session.Submit(new MoveUnitsCommand(1, [], new Int2(0, 0)));
        session.Save(Slot);
        // Mutate the recorded stream at the pending boundary so an otherwise no-op
        // command cannot silently evade the actual-state checkpoint checks.
        RewritePayload(Slot, p =>
        {
            var replay = JsonNode.Parse(p["replayJson"]!.GetValue<string>())!.AsObject();
            var frames = replay["tickCommands"]!.AsArray();
            var checkpoints = replay["checkpoints"]!.AsArray();
            var pending = frames[^1]!["commands"]!.AsArray();
            var command = pending[0]!.AsObject();
            Assert.Equal("move_units", command["type"]!.GetValue<string>());
            switch (mutation)
            {
                case "huge tick count": replay["totalTicks"] = int.MaxValue; break;
                case "zero ticks with history": replay["totalTicks"] = 0; break;
                case "command after save": frames[^1]!["tick"] = 2; break;
                case "checkpoint after save": checkpoints.Add(new JsonObject { ["tick"] = 2, ["stateHash"] = "0000000000000000" }); break;
                case "empty checkpoints": checkpoints.Clear(); break;
                case "foreign player": command["playerId"] = 99; break;
                case "missing coordinates": command["tile"] = new JsonObject(); break;
                case "padded seed": replay["seed"] = " +2026 "; break;
                case "wrong seed": replay["seed"] = "2027"; break;
                case "wrong map": replay["mapId"] = "switchyard"; break;
                case "unknown definition": pending[0] = new JsonObject { ["type"] = "queue_build", ["playerId"] = 1, ["defId"] = "unknown_definition" }; break;
                case "overflowing coordinates": command["tile"] = new JsonObject { ["x"] = int.MaxValue, ["y"] = int.MinValue }; break;
                default: throw new ArgumentOutOfRangeException(nameof(mutation));
            }
            p["replayJson"] = replay.ToJsonString();
        });
        byte[] forged = File.ReadAllBytes(Slot);
        Assert.Throws<ReplayValidationException>(() => MatchSaveSession.Restore(Slot, Data));
        Assert.Equal(forged, File.ReadAllBytes(Slot));
    }

    [Fact]
    public void OrdinaryOffMapClicksRemainRecordableAndRestoreExactly()
    {
        var session = MatchSaveSession.Create(Data, "proving_ground", "normal", 2026);
        // The ground ray is not clipped to the map. Preserve ordinary off-map
        // attempts and their existing simulation semantics rather than dropping them.
        var own = session.World.Units.Where(u => u.OwnerId == 1).Select(u => u.Id).ToArray();
        Assert.NotEmpty(own);
        session.Submit(new MoveUnitsCommand(1, own, new Int2(-2, 3)));
        session.Step();
        session.Submit(new MoveUnitsCommand(1, own, new Int2(session.Map.Width + 2, 3)));
        session.Save(Slot);
        var restored = MatchSaveSession.Restore(Slot, Data);
        Verify(session.World, session.Stats, restored);
        Assert.True(ReplayData.CommandsEqual(session.World.CommandQueue.SnapshotPending(), restored.World.CommandQueue.SnapshotPending()));
        session.Step();
        restored.Step();
        Verify(session.World, session.Stats, restored);
    }

    [Fact]
    public void NewMatchAndRefusedSaveDoNotReplaceExistingSlot()
    {
        var first = MatchSaveSession.Create(Data, "proving_ground", "normal", 2026);
        for (int i = 0; i < 7; i++) first.Step();
        first.Save(Slot);
        byte[] original = File.ReadAllBytes(Slot);
        var another = MatchSaveSession.Create(Data, "switchyard", "easy", 87);
        Assert.Equal(original, File.ReadAllBytes(Slot));

        another.World.Step(); // an unsupported bypass must not replace a usable slot
        Assert.Throws<ReplayValidationException>(() => another.Save(Slot));
        Assert.Equal(original, File.ReadAllBytes(Slot));
        Assert.Single(Directory.GetFiles(_directory));
        var restored = MatchSaveSession.Restore(Slot, Data);
        Verify(first.World, first.Stats, restored);
    }
}
