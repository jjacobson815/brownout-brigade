using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// NEON-9 (Milestone 6) tests covering deterministic lockstep replay serialization (all 16 ISimCommand types),
/// rules-hash drift rejection, full AI-vs-AI bit-exact state-hash replay parity, and automated DesyncFinder
/// exact-tick pinpointing with structured StateDiff reporting.
/// </summary>
public sealed class ReplayTests
{
    [Fact]
    public void AllSixteenCommandTypes_RoundTripThroughJson_Losslessly()
    {
        var rules = TestRules.Load();
        string rulesHash = RulesHasher.ComputeHexHash(rules);

        ISimCommand[] allCommands =
        [
            new QueueBuildCommand(1, "power_plant"),
            new CancelBuildCommand(1, "power_plant"),
            new PlaceBuildingCommand(1, "power_plant", new Int2(12, 14)),
            new MoveUnitsCommand(1, [101, 102], new Int2(20, 22)),
            new AttackTargetCommand(1, [101], 2001),
            new AttackMoveCommand(1, [101, 103], new Int2(30, 31)),
            new AirStrikeCommand(1, [104], new Int2(40, 41)),
            new StopCommand(1, [101, 102, 103]),
            new SellBuildingCommand(1, 1001),
            new RepairBuildingCommand(1, 1002),
            new SetRallyPointCommand(1, 1003, new Int2(15, 16)),
            new SetPrimaryBuildingCommand(1, 1003),
            new UpgradeTierCommand(1, 1003),
            new QueueMoveUnitsCommand(1, [101, 102], new Int2(20, 22)),
            new QueueAttackMoveCommand(1, [101, 103], new Int2(30, 31)),
            new QueueAttackTargetCommand(1, [101], 2001)
        ];

        var original = new ReplayData(
            FormatVersion: ReplayData.CurrentFormatVersion,
            Seed: 987654321012345UL,
            RulesHash: rulesHash,
            MapId: "switchyard",
            MapWidth: 48,
            MapHeight: 48,
            PlayerIds: [1, 2],
            TotalTicks: 100,
            TickCommands:
            [
                new ReplayTickCommands(0, allCommands.Take(6).ToArray()),
                new ReplayTickCommands(25, allCommands.Skip(6).ToArray())
            ],
            Checkpoints:
            [
                new ReplayCheckpoint(0, 0x0123456789ABCDEFUL),
                new ReplayCheckpoint(100, 0xFEDCBA9876543210UL)
            ]);

        string json = original.ToJson(indented: true);
        ReplayData reloaded = ReplayData.FromJson(json);

        Assert.Equal(original.FormatVersion, reloaded.FormatVersion);
        Assert.Equal(original.Seed, reloaded.Seed);
        Assert.Equal(original.RulesHash, reloaded.RulesHash);
        Assert.Equal(original.MapId, reloaded.MapId);
        Assert.Equal(original.MapWidth, reloaded.MapWidth);
        Assert.Equal(original.MapHeight, reloaded.MapHeight);
        Assert.Equal(original.PlayerIds, reloaded.PlayerIds);
        Assert.Equal(original.TotalTicks, reloaded.TotalTicks);
        Assert.Equal(original.Checkpoints, reloaded.Checkpoints);

        ISimCommand[] reloadedFlat = reloaded.TickCommands.SelectMany(f => f.Commands).ToArray();
        Assert.Equal(allCommands.Length, reloadedFlat.Length);

        for (int i = 0; i < allCommands.Length; i++)
        {
            AssertCommandsEqual(allCommands[i], reloadedFlat[i]);
        }
    }

    [Fact]
    public void RulesHasher_IsDeterministic_AndDetectsStatModification()
    {
        var rulesA = TestRules.Load();
        var rulesB = TestRules.Load();
        var modified = TestRules.LoadWith("\"startingCredits\": 5000", "\"startingCredits\": 5001");

        Assert.Equal(RulesHasher.ComputeHash(rulesA), RulesHasher.ComputeHash(rulesB));
        Assert.Equal(RulesHasher.ComputeHexHash(rulesA), RulesHasher.ComputeHexHash(rulesB));
        Assert.NotEqual(RulesHasher.ComputeHash(rulesA), RulesHasher.ComputeHash(modified));
    }

    [Fact]
    public void ReplayPlayer_RejectsMismatchedRulesHash()
    {
        var rules = TestRules.Load();
        var modifiedRules = TestRules.LoadWith("\"startingCredits\": 5000", "\"startingCredits\": 5001");

        var replay = new ReplayData(
            ReplayData.CurrentFormatVersion,
            Seed: 42,
            RulesHash: RulesHasher.ComputeHexHash(rules),
            MapId: "switchyard",
            MapWidth: 48,
            MapHeight: 48,
            PlayerIds: [1, 2],
            TotalTicks: 10,
            TickCommands: [],
            Checkpoints: []);

        Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(replay, modifiedRules));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"formatVersion\":99,\"seed\":\"1\",\"rulesHash\":\"ABCD\",\"mapId\":\"m\",\"mapWidth\":32,\"mapHeight\":32,\"playerIds\":[1],\"totalTicks\":1}")]
    [InlineData("{\"formatVersion\":1,\"seed\":\"1\",\"rulesHash\":\"ABCD\",\"mapId\":\"m\",\"mapWidth\":32,\"mapHeight\":32,\"playerIds\":[1],\"totalTicks\":5,\"tickCommands\":[{\"tick\":2,\"commands\":[{\"type\":\"not_a_cmd\",\"playerId\":1}]}]}")]
    [InlineData("{\"formatVersion\":1,\"seed\":\"1\",\"rulesHash\":\"ABCD\",\"mapId\":\"m\",\"mapWidth\":32,\"mapHeight\":32,\"playerIds\":[1],\"totalTicks\":5,\"tickCommands\":[{\"tick\":3,\"commands\":[]},{\"tick\":2,\"commands\":[]}]}")]
    public void ReplayData_FromJson_RejectsCorruptOrInvalidInputs(string badJson)
    {
        Assert.Throws<ReplayValidationException>(() => ReplayData.FromJson(badJson));
    }

    [Fact]
    public void FullAiVsAiMatch_ReplayMatchesOriginalBitExactStateHash()
    {
        const ulong seed = 777UL;
        const int matchTicks = 1_200;

        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        var aiDb = SkirmishAiBaseTests.LoadAiDb();
        var normal = aiDb.GetProfile("normal");

        // Record a live AI-vs-AI match.
        var liveWorld = CreateMapWorld(rules, map, seed);
        var ai1 = new SkirmishAiController(1, rules, normal, seed ^ 0xA101UL);
        var ai2 = new SkirmishAiController(2, rules, normal, seed ^ 0xA202UL);
        var recorder = ReplayRecorder.ForWorld(liveWorld, seed, map.Id, checkpointIntervalTicks: 100);

        for (int t = 0; t < matchTicks; t++)
        {
            ai1.Think(liveWorld);
            ai2.Think(liveWorld);
            recorder.CaptureAndStep(liveWorld);
        }

        ulong expectedFinalHash = liveWorld.ComputeStateHash();
        ReplayData replay = recorder.Build(liveWorld);
        Assert.NotEmpty(replay.TickCommands);
        Assert.Equal(matchTicks, replay.TotalTicks);

        // Round-trip through JSON and replay on a brand-new SimWorld without any AI controllers.
        ReplayData reloaded = ReplayData.FromJson(replay.ToJson());
        var replayWorld = CreateMapWorld(rules, map, reloaded.Seed);
        var player = new ReplayPlayer(reloaded, rules);
        ReplayPlaybackResult result = player.PlayToEnd(replayWorld);

        Assert.True(result.IsMatch, $"Replay diverged at tick {result.FirstMismatch?.Tick}.");
        Assert.Null(result.FirstMismatch);
        Assert.Equal(matchTicks, result.TicksExecuted);
        Assert.Equal(expectedFinalHash, result.FinalHash);
        Assert.True(result.CheckpointsVerified >= 12);
    }

    [Fact]
    public void DesyncFinder_ReturnsNoDesync_WhenRunsMatch()
    {
        const ulong seed = 314UL;
        const int ticks = 150;

        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, ticks);

        var result = DesyncFinder.Find(
            replay,
            rules,
            createReferenceWorld: () => CreateMapWorld(rules, map, seed),
            createCandidateWorld: () => CreateMapWorld(rules, map, seed));

        Assert.False(result.IsDesynced);
        Assert.Null(result.FirstDivergentTick);
        Assert.Null(result.Diff);
        Assert.Equal(result.ReferenceHash, result.CandidateHash);
    }

    [Fact]
    public void DesyncFinder_PinpointsInjectedCreditDesync_AtExactTick()
    {
        const ulong seed = 515UL;
        const int ticks = 200;
        const int injectTick = 73;

        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, ticks);

        var result = DesyncFinder.Find(
            replay,
            rules,
            createReferenceWorld: () => CreateMapWorld(rules, map, seed),
            createCandidateWorld: () => CreateMapWorld(rules, map, seed),
            afterCandidateStep: (world, postTick) =>
            {
                if (postTick == injectTick)
                {
                    world.GetPlayer(1).Credits += 1;
                }
            });

        Assert.True(result.IsDesynced);
        Assert.Equal(injectTick, result.FirstDivergentTick);
        Assert.NotNull(result.Diff);
        Assert.Equal(injectTick, result.Diff!.Tick);
        Assert.Contains(result.Diff.Entries, e => e.Category == "Player" && e.Key == "Player#1.Credits" && e.Kind == DiffKind.Changed);
    }

    [Fact]
    public void DesyncFinder_PinpointsInjectedUnitHpAndOreDesync_AtExactTick()
    {
        const ulong seed = 808UL;
        const int ticks = 120;
        const int injectTick = 42;

        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);

        SimWorld CreateWorldWithTank()
        {
            var w = CreateMapWorld(rules, map, seed);
            w.SpawnUnitDirect(1, "light_tank", new Int2(10, 10));
            return w;
        }

        var live = CreateWorldWithTank();
        var recorder = ReplayRecorder.ForWorld(live, seed, map.Id, checkpointIntervalTicks: 30);
        for (int t = 0; t < ticks; t++)
        {
            if (t == 5)
            {
                int tankId = live.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank").Id;
                live.EnqueueCommand(new MoveUnitsCommand(1, [tankId], new Int2(16, 16)));
            }
            recorder.CaptureAndStep(live);
        }
        ReplayData replay = recorder.Build(live);

        // Pick an existing ore tile on switchyard to mutate at injectTick.
        Int2 targetOreTile = live.CreateSnapshot().OreTiles[0].Tile;

        var result = DesyncFinder.Find(
            replay,
            rules,
            createReferenceWorld: CreateWorldWithTank,
            createCandidateWorld: CreateWorldWithTank,
            afterCandidateStep: (world, postTick) =>
            {
                if (postTick == injectTick)
                {
                    var tank = world.Units.First(u => u.OwnerId == 1 && u.DefId == "light_tank");
                    tank.Damage(5);
                    int currentOre = world.Map.GetOre(targetOreTile);
                    world.Map.SetOre(targetOreTile, System.Math.Max(0, currentOre - 10));
                }
            });

        Assert.True(result.IsDesynced);
        Assert.Equal(injectTick, result.FirstDivergentTick);
        Assert.NotNull(result.Diff);
        Assert.Contains(result.Diff!.Entries, e => e.Category == "Unit" && e.Key.EndsWith(".Hp", StringComparison.Ordinal));
        Assert.Contains(result.Diff.Entries, e => e.Category == "Ore" && e.Key == $"Ore({targetOreTile.X},{targetOreTile.Y})");
        Assert.Contains($"tick {injectTick}", result.Diff.FormatSummary(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 11)]
    [InlineData(3, 5)]
    [InlineData(40, 41)]
    public void DesyncFinder_ReportsADifferenceThatHealsAgain(int from, int until)
    {
        const ulong seed = 616UL;
        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, 60);
        void Disturb(SimWorld world, int postTick)
        {
            if (postTick == from) world.GetPlayer(1).Credits += 1;
            if (postTick == until) world.GetPlayer(1).Credits -= 1;
            if (postTick == 50) world.GetPlayer(1).Credits += 7;
        }

        foreach (var data in new[] { replay, replay with { Checkpoints = [] } })
        {
            var result = DesyncFinder.Find(
                data, rules, () => CreateMapWorld(rules, map, seed), () => CreateMapWorld(rules, map, seed), afterCandidateStep: Disturb);
            Assert.True(result.IsDesynced);
            Assert.Equal(from, result.FirstDivergentTick);
        }
    }

    [Fact]
    public void ReplayPlayer_RejectsAWorldThatDoesNotFitTheReplay()
    {
        const ulong seed = 99UL;
        var rules = TestRules.Load();
        var otherRules = TestRules.LoadWith("\"startingCredits\": 5000", "\"startingCredits\": 5001");
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, 20) with { Checkpoints = [] };

        var late = CreateMapWorld(rules, map, seed);
        late.Step();
        SimWorld[] wrong =
        [
            CreateMapWorld(otherRules, map, seed),
            new SimWorld(rules, seed, map.Width + 1, map.Height, 1, 2),
            new SimWorld(rules, seed, map.Width, map.Height, 1, 3),
            late,
        ];
        foreach (var world in wrong)
        {
            Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(replay, rules).PlayToEnd(world));
            Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(replay, rules).StepNext(world));
        }
    }

    [Fact]
    public void ReplayPlayer_WithoutCheckpoints_IsUnverifiedRatherThanMatching()
    {
        const ulong seed = 98UL;
        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, 20);

        var verified = new ReplayPlayer(replay, rules).PlayToEnd(CreateMapWorld(rules, map, seed));
        Assert.True(verified.IsMatch && verified.IsVerified);
        var bare = new ReplayPlayer(replay with { Checkpoints = [] }, rules).PlayToEnd(CreateMapWorld(rules, map, seed));
        Assert.False(bare.IsVerified);
        Assert.False(bare.IsMatch);
        Assert.Equal(20, bare.TicksExecuted);
    }

    [Fact]
    public void ReplayPlayer_StepNext_ReportsAWrongStartBeforeStepping()
    {
        const ulong seed = 97UL;
        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        ReplayData replay = RecordScriptedReplay(rules, map, seed, 20);
        Assert.Contains(replay.Checkpoints, c => c.Tick == 0);

        var wrong = CreateMapWorld(rules, map, seed);
        wrong.GetPlayer(1).Credits += 1;
        var player = new ReplayPlayer(replay, rules);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var mismatch = player.StepNext(wrong);
            Assert.NotNull(mismatch);
            Assert.Equal(0, mismatch!.Tick);
            Assert.Equal(0, wrong.CurrentTick);
        }

        var right = CreateMapWorld(rules, map, seed);
        while (right.CurrentTick < replay.TotalTicks) Assert.Null(player.StepNext(right));
    }

    [Fact]
    public void DesyncFinder_CountsTicksFromTheMatchStart_ForWorldsThatStartLater()
    {
        const ulong seed = 96UL;
        const int start = 25;
        const int total = 40;
        var rules = TestRules.Load();
        var map = LoadShippedMap("switchyard", rules);
        SimWorld Late(int tick)
        {
            var world = CreateMapWorld(rules, map, seed);
            while (world.CurrentTick < tick) world.Step();
            return world;
        }

        int lastTick = 0;
        var same = DesyncFinder.FindInWorlds(total, () => Late(start), () => Late(start), (world, _) => world.Step(), (world, _) =>
        {
            world.Step();
            lastTick = world.CurrentTick;
        });
        Assert.False(same.IsDesynced);
        Assert.Equal(total, lastTick);
        Assert.Equal(total - start + 1, same.TicksCompared);

        var differs = DesyncFinder.FindInWorlds(total, () => Late(start), () => Late(start), (world, _) => world.Step(), (world, _) =>
        {
            world.Step();
            if (world.CurrentTick == 30) world.GetPlayer(1).Credits += 1;
        });
        Assert.True(differs.IsDesynced);
        Assert.Equal(30, differs.FirstDivergentTick);

        void Compare(int referenceStart, int candidateStart, int lastTickToCompare) => DesyncFinder.FindInWorlds(
            lastTickToCompare, () => Late(referenceStart), () => Late(candidateStart), (w, _) => w.Step(), (w, _) => w.Step());
        Assert.Throws<ArgumentException>(() => Compare(start, start + 1, total));
        Assert.Throws<ArgumentOutOfRangeException>(() => Compare(start, start, start - 1));
    }

    private static MapDefinition LoadShippedMap(string mapId, RulesDatabase rules)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json");
        return MapDefinition.LoadFromFile(path, rules);
    }

    private static SimWorld CreateMapWorld(RulesDatabase rules, MapDefinition map, ulong seed)
    {
        var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        return world;
    }

    private static ReplayData RecordScriptedReplay(RulesDatabase rules, MapDefinition map, ulong seed, int ticks)
    {
        var world = CreateMapWorld(rules, map, seed);
        var recorder = ReplayRecorder.ForWorld(world, seed, map.Id, checkpointIntervalTicks: 40);
        for (int t = 0; t < ticks; t++)
        {
            if (t == 1)
            {
                world.EnqueueCommand(new QueueBuildCommand(1, "power_plant"));
                world.EnqueueCommand(new QueueBuildCommand(2, "power_plant"));
            }
            recorder.CaptureAndStep(world);
        }
        return recorder.Build(world);
    }

    private static void AssertCommandsEqual(ISimCommand expected, ISimCommand actual)
    {
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.PlayerId, actual.PlayerId);

        switch (expected)
        {
            case QueueBuildCommand e:
                Assert.Equal(e.DefId, ((QueueBuildCommand)actual).DefId);
                break;
            case CancelBuildCommand e:
                Assert.Equal(e.DefId, ((CancelBuildCommand)actual).DefId);
                break;
            case PlaceBuildingCommand e:
                var pb = (PlaceBuildingCommand)actual;
                Assert.Equal(e.DefId, pb.DefId);
                Assert.Equal(e.OriginTile, pb.OriginTile);
                break;
            case MoveUnitsCommand e:
                var mv = (MoveUnitsCommand)actual;
                Assert.Equal(e.UnitIds, mv.UnitIds);
                Assert.Equal(e.TargetTile, mv.TargetTile);
                break;
            case AttackTargetCommand e:
                var at = (AttackTargetCommand)actual;
                Assert.Equal(e.UnitIds, at.UnitIds);
                Assert.Equal(e.TargetEntityId, at.TargetEntityId);
                break;
            case AttackMoveCommand e:
                var am = (AttackMoveCommand)actual;
                Assert.Equal(e.UnitIds, am.UnitIds);
                Assert.Equal(e.TargetTile, am.TargetTile);
                break;
            case QueueMoveUnitsCommand e:
                var qm = (QueueMoveUnitsCommand)actual;
                Assert.Equal(e.UnitIds, qm.UnitIds);
                Assert.Equal(e.TargetTile, qm.TargetTile);
                break;
            case QueueAttackMoveCommand e:
                var qa = (QueueAttackMoveCommand)actual;
                Assert.Equal(e.UnitIds, qa.UnitIds);
                Assert.Equal(e.TargetTile, qa.TargetTile);
                break;
            case QueueAttackTargetCommand e:
                var qt = (QueueAttackTargetCommand)actual;
                Assert.Equal(e.UnitIds, qt.UnitIds);
                Assert.Equal(e.TargetEntityId, qt.TargetEntityId);
                break;
            case AirStrikeCommand e:
                var air = (AirStrikeCommand)actual;
                Assert.Equal(e.UnitIds, air.UnitIds);
                Assert.Equal(e.TargetTile, air.TargetTile);
                break;
            case StopCommand e:
                Assert.Equal(e.UnitIds, ((StopCommand)actual).UnitIds);
                break;
            case SellBuildingCommand e:
                Assert.Equal(e.BuildingId, ((SellBuildingCommand)actual).BuildingId);
                break;
            case RepairBuildingCommand e:
                Assert.Equal(e.BuildingId, ((RepairBuildingCommand)actual).BuildingId);
                break;
            case SetRallyPointCommand e:
                var sr = (SetRallyPointCommand)actual;
                Assert.Equal(e.BuildingId, sr.BuildingId);
                Assert.Equal(e.TargetTile, sr.TargetTile);
                break;
            case SetPrimaryBuildingCommand e:
                Assert.Equal(e.BuildingId, ((SetPrimaryBuildingCommand)actual).BuildingId);
                break;
            case UpgradeTierCommand e:
                Assert.Equal(e.EntityId, ((UpgradeTierCommand)actual).EntityId);
                break;
            default:
                Assert.Fail($"Unhandled command type {expected.GetType().Name}.");
                break;
        }
    }
}
