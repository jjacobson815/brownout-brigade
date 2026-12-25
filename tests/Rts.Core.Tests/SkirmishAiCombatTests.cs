using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

/// <summary>
/// BB-D03 (NEON-6 Part C) verification tests for <see cref="SkirmishAiController"/>:
/// Easy/Normal/Brutal profiles, scouting, base defense pullback, bomber counter (flak),
/// Brutal damaged-tank retreat, full AI-vs-AI hash determinism, zero 3,000-tick stalls,
/// and Brutal/Normal vs. Easy win-rate harnesses (4-match CI default, 20-match full mode via BB_FULL_AI_BENCHMARK=1).
/// </summary>
public sealed class SkirmishAiCombatTests
{
    private const int MaxMatchTicks = 36_000;
    private const int MaxSilentTicksWhileAffordable = 3_000;

    private readonly ITestOutputHelper _output;

    public SkirmishAiCombatTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static SimWorld CreateSymmetricSkirmishWorld(ulong seed)
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: seed, mapWidth: 48, mapHeight: 48, 1, 2);

        // Exact 180-degree symmetric 48x48 layout (matches Switchyard proportions).
        world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));

        void AddOre(int x0, int y0, int w, int h, int amount)
        {
            for (int y = y0; y < y0 + h; y++)
            {
                for (int x = x0; x < x0 + w; x++)
                {
                    world.Map.SetOre(new Int2(x, y), amount);
                }
            }
        }

        // Home fields (7 tiles away, visible on tick 0), flank expansions, and central contested ore.
        AddOre(14, 5, 4, 4, 1000);
        AddOre(30, 39, 4, 4, 1000);
        AddOre(5, 34, 4, 4, 800);
        AddOre(39, 10, 4, 4, 800);
        AddOre(22, 22, 4, 4, 1000);

        return world;
    }

    private sealed record MatchResult(
        int? WinnerPlayerId,
        int EndedAtTick,
        int MaxSilentTicksP1,
        int MaxSilentTicksP2,
        ulong FinalHash);

    private static SimWorld CreateMapWorld(string mapId, ulong seed)
    {
        var rules = TestRules.Load();
        var map = MapDefinition.LoadFromFile(
            Path.Combine(AppContext.BaseDirectory, "data", "maps", $"{mapId}.json"), rules);
        var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        return world;
    }

    private static MatchResult RunAiMatch(AiProfile p1Profile, AiProfile p2Profile, ulong seed) =>
        RunAiMatch(CreateSymmetricSkirmishWorld(seed), p1Profile, p2Profile, seed);

    private static MatchResult RunAiMatch(SimWorld world, AiProfile p1Profile, AiProfile p2Profile, ulong seed)
    {
        var ai1 = new SkirmishAiController(1, world.Rules, p1Profile, seed ^ 0xA11CE001UL);
        var ai2 = new SkirmishAiController(2, world.Rules, p2Profile, seed ^ 0xB0B00002UL);

        int silentP1 = 0, maxSilentP1 = 0;
        int silentP2 = 0, maxSilentP2 = 0;
        var scratch = new List<ISimCommand>(32);

        for (int tick = 0; tick < MaxMatchTicks && world.Match.Phase == MatchPhase.InProgress; tick++)
        {
            ai1.Think(world);
            ai2.Think(world);

            bool p1Acted = false;
            bool p2Acted = false;
            scratch.Clear();
            world.CommandQueue.DrainInto(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                var cmd = scratch[i];
                if (cmd.PlayerId == 1) p1Acted = true;
                else if (cmd.PlayerId == 2) p2Acted = true;
                world.EnqueueCommand(cmd);
            }

            UpdateSilence(world, 1, p1Acted, ref silentP1, ref maxSilentP1);
            UpdateSilence(world, 2, p2Acted, ref silentP2, ref maxSilentP2);

            world.Step();
        }

        return new MatchResult(
            world.Match.WinnerPlayerId,
            world.Match.EndedAtTick ?? world.CurrentTick,
            maxSilentP1,
            maxSilentP2,
            world.ComputeStateHash());
    }

    private static void UpdateSilence(SimWorld world, int playerId, bool acted, ref int currentSilent, ref int maxSilent)
    {
        if (acted)
        {
            currentSilent = 0;
            return;
        }

        var player = world.GetPlayer(playerId);
        if (player.IsDefeated)
        {
            currentSilent = 0;
            return;
        }

        // Zero-allocation test-harness check: count silence only while the player can afford an unlocked idle item.
        if (CanAffordAnyIdleProduction(world, player))
        {
            currentSilent++;
            if (currentSilent > maxSilent)
            {
                maxSilent = currentSilent;
            }
        }
        else
        {
            currentSilent = 0;
        }
    }

    private static bool CanAffordAnyIdleProduction(SimWorld world, PlayerState player)
    {
        int playerId = player.PlayerId;
        var rules = world.Rules;
        var buildings = world.Buildings;
        var units = world.Units;

        for (int i = 0; i < rules.UnitIds.Count; i++)
        {
            var def = rules.GetUnit(rules.UnitIds[i]);
            if (player.Credits < def.Cost) continue;
            var tab = ProductionQueue.TabForUnitCategory(def.Category);
            if (player.GetQueue(tab).Active is not null) continue;
            if (ProductionQueue.FindProducerBuilding(playerId, def.Category, buildings) is null) continue;
            if (!ProductionQueue.HasPrerequisites(playerId, def.Prerequisites, buildings)) continue;
            if (def.Aircraft is not null &&
                AircraftSystem.CountAircraft(playerId, units) + player.AircraftQueue.Count >=
                AircraftSystem.CountPads(playerId, buildings))
            {
                continue;
            }
            return true;
        }

        if (ProductionQueue.HasBuildRadiusProvider(playerId, buildings))
        {
            for (int i = 0; i < rules.BuildingIds.Count; i++)
            {
                var def = rules.GetBuilding(rules.BuildingIds[i]);
                if (def.ProvidesBuildRadius || player.Credits < def.Cost) continue;
                var tab = ProductionQueue.TabForBuilding(def);
                if (player.GetQueue(tab).Active is not null) continue;
                if (!ProductionQueue.HasPrerequisites(playerId, def.Prerequisites, buildings)) continue;
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void AiDatabase_LoadsEasyNormalAndBrutalProfiles_WithExpectedOrdering()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var easy = db.GetProfile("easy");
        var normal = db.GetProfile("normal");
        var brutal = db.GetProfile("brutal");

        Assert.True(easy.DecisionIntervalTicks > normal.DecisionIntervalTicks);
        Assert.True(normal.DecisionIntervalTicks > brutal.DecisionIntervalTicks);

        // D78: early commitment was not a reliable proxy for difficulty.
        // Deliberate staging remains faster than Easy; the paired-start
        // benchmark below checks actual strength rather than attack timing alone.
        Assert.True(easy.FirstAttackMinTick > brutal.FirstAttackMinTick);
        Assert.True(brutal.FirstAttackMinTick > normal.FirstAttackMinTick);

        Assert.True(easy.FirstSquadSize < normal.FirstSquadSize);
        Assert.Equal(normal.FirstSquadSize, brutal.FirstSquadSize);

        Assert.False(easy.UsesBombers);
        Assert.True(normal.UsesBombers);
        Assert.True(brutal.UsesBombers);

        Assert.False(easy.RetreatsDamagedTanks);
        Assert.False(normal.RetreatsDamagedTanks);
        Assert.True(brutal.RetreatsDamagedTanks);
    }

    [Fact]
    public void AiVsAi_SameSeedProducesIdenticalStateHash_ForFullMatch()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var brutal = db.GetProfile("brutal");
        var easy = db.GetProfile("easy");

        var worldA = CreateSymmetricSkirmishWorld(seed: 9001);
        var worldB = CreateSymmetricSkirmishWorld(seed: 9001);
        var aiA1 = new SkirmishAiController(1, worldA.Rules, brutal, seed: 1111);
        var aiA2 = new SkirmishAiController(2, worldA.Rules, easy, seed: 2222);
        var aiB1 = new SkirmishAiController(1, worldB.Rules, brutal, seed: 1111);
        var aiB2 = new SkirmishAiController(2, worldB.Rules, easy, seed: 2222);

        for (int tick = 0; tick < MaxMatchTicks && worldA.Match.Phase == MatchPhase.InProgress; tick++)
        {
            aiA1.Think(worldA);
            aiA2.Think(worldA);
            aiB1.Think(worldB);
            aiB2.Think(worldB);

            worldA.Step();
            worldB.Step();

            if (tick % 250 == 0 || worldA.Match.Phase == MatchPhase.Ended)
            {
                Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
            }
        }

        Assert.Equal(worldA.Match.Phase, worldB.Match.Phase);
        Assert.Equal(worldA.Match.WinnerPlayerId, worldB.Match.WinnerPlayerId);
        Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
    }

    [Fact]
    public void NormalAi_ScoutsUnexploredMap_PullsSquadToDefendHitBuilding_AndBuildsFlakAfterSeeingBomber()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var normal = db.GetProfile("normal");
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: 404, mapWidth: 48, mapHeight: 48, 1, 2);

        // Give Player 1 an established core base + 3 idle tanks staged near home.
        var cy1 = world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 5));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(2, 8));
        world.SpawnBuildingDirect(1, "refinery", new Int2(9, 5));
        world.SpawnBuildingDirect(1, "barracks", new Int2(5, 9));
        world.SpawnBuildingDirect(1, "war_factory", new Int2(9, 9));
        for (int y = 5; y < 9; y++)
            for (int x = 14; x < 18; x++)
                world.Map.SetOre(new Int2(x, y), 1000);

        world.SpawnUnitDirect(1, "heavy_tank", new Int2(16, 16));
        world.SpawnUnitDirect(1, "heavy_tank", new Int2(17, 16));
        world.SpawnUnitDirect(1, "light_tank", new Int2(15, 16));

        // Passive enemy far away.
        world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));

        var ai = new SkirmishAiController(1, rules, normal, seed: 505);

        int initialExplored = CountExplored(world, 1);

        // Run 400 ticks: scout should explore new tiles, and NO flak_turret should be built while no bomber has been seen.
        for (int tick = 0; tick < 400; tick++)
        {
            ai.Think(world);
            world.Step();
        }

        Assert.True(CountExplored(world, 1) > initialExplored, "AI scout should reveal unexplored tiles.");
        Assert.DoesNotContain(world.Buildings, b => b.OwnerId == 1 && b.DefId == "flak_turret");

        // Now send a visible enemy tank near Player 1's base and damage ConYard: combat units should pull back to defend.
        var raider = world.SpawnUnitDirect(2, "light_tank", new Int2(8, 12));
        cy1.Damage(100);
        bool issuedDefenseAttackMove = false;
        var scratch = new List<ISimCommand>();
        for (int tick = 0; tick < 60; tick++)
        {
            ai.Think(world);
            scratch.Clear();
            world.CommandQueue.DrainInto(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] is AttackMoveCommand am && am.PlayerId == 1 &&
                    am.TargetTile.DistanceSquared(new Int2(8, 12)) <= 64)
                {
                    issuedDefenseAttackMove = true;
                }
                world.EnqueueCommand(scratch[i]);
            }
            world.Step();
        }
        Assert.True(issuedDefenseAttackMove || raider.IsDestroyed, "AI should pull its squad back to defend a hit base.");

        // Now fly an enemy bomber into Player 1's vision: AI should respond by building a flak_turret.
        world.SpawnBuildingDirect(2, "airfield", new Int2(34, 40));
        var bomber = world.SpawnUnitDirect(2, "bomber", new Int2(34, 40));
        world.EnqueueCommand(new AirStrikeCommand(2, [bomber.Id], new Int2(6, 6)));

        bool builtFlak = false;
        for (int tick = 0; tick < 1200; tick++)
        {
            ai.Think(world);
            world.Step();
            if (world.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "flak_turret"))
            {
                builtFlak = true;
                break;
            }
        }

        Assert.True(builtFlak, "AI must build a flak_turret after spotting an enemy bomber.");
    }

    [Fact]
    public void BrutalAi_RetreatsDamagedTank_WhileNormalDoesNot()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();

        bool SawRetreatMove(AiProfile profile)
        {
            var rules = TestRules.Load();
            var world = new SimWorld(rules, seed: 606, mapWidth: 48, mapHeight: 48, 1, 2);
            world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
            world.SpawnBuildingDirect(2, "conyard", new Int2(40, 40));
            var tank = world.SpawnUnitDirect(1, "heavy_tank", new Int2(28, 28));
            // Drop HP below 35% threshold (450 * 0.25 = 112 HP remaining).
            tank.Damage(340);

            var ai = new SkirmishAiController(1, rules, profile, seed: 707);
            var scratch = new List<ISimCommand>();
            for (int tick = 0; tick < 60; tick++)
            {
                ai.Think(world);
                scratch.Clear();
                world.CommandQueue.DrainInto(scratch);
                for (int i = 0; i < scratch.Count; i++)
                {
                    if (scratch[i] is MoveUnitsCommand mv && mv.PlayerId == 1 && mv.UnitIds.Contains(tank.Id) &&
                        mv.TargetTile.DistanceSquared(new Int2(6, 6)) < new Int2(28, 28).DistanceSquared(new Int2(6, 6)))
                    {
                        return true;
                    }
                    world.EnqueueCommand(scratch[i]);
                }
                world.Step();
            }
            return false;
        }

        Assert.True(SawRetreatMove(db.GetProfile("brutal")), "Brutal AI should pull back a badly damaged tank.");
        Assert.False(SawRetreatMove(db.GetProfile("normal")), "Normal AI should not retreat damaged tanks.");
    }

    [Fact]
    public void DifficultyWinRates_BrutalAndNormalBeatEasy_WithNoStalls()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var easy = db.GetProfile("easy");
        var normal = db.GetProfile("normal");
        var brutal = db.GetProfile("brutal");

        // Run 4-match CI harness by default (keeps CI < 3 min); set BB_FULL_AI_BENCHMARK=1 for full 20-match PR table.
        bool fullMode = string.Equals(Environment.GetEnvironmentVariable("BB_FULL_AI_BENCHMARK"), "1", StringComparison.Ordinal);
        ulong[] allSeeds = [101, 202, 303, 404, 505, 606, 707, 808, 909, 1010];
        ulong[] seeds = fullMode ? allSeeds : allSeeds[..2];

        int brutalWins = 0;
        int normalWins = 0;
        int totalMatchesPerPair = seeds.Length * 2;

        for (int i = 0; i < seeds.Length; i++)
        {
            ulong seed = seeds[i];

            var r1 = RunAiMatch(brutal, easy, seed);
            Assert.True(r1.MaxSilentTicksP1 < MaxSilentTicksWhileAffordable, $"Brutal stalled {r1.MaxSilentTicksP1}t on seed {seed} (P1).");
            Assert.True(r1.MaxSilentTicksP2 < MaxSilentTicksWhileAffordable, $"Easy stalled {r1.MaxSilentTicksP2}t on seed {seed} (P2).");
            if (r1.WinnerPlayerId == 1) brutalWins++;
            _output.WriteLine($"Brutal(P1) vs Easy(P2) seed={seed}: winner=P{r1.WinnerPlayerId?.ToString() ?? "Draw"} tick={r1.EndedAtTick}");

            var r2 = RunAiMatch(easy, brutal, seed);
            Assert.True(r2.MaxSilentTicksP1 < MaxSilentTicksWhileAffordable, $"Easy stalled {r2.MaxSilentTicksP1}t on seed {seed} (P1).");
            Assert.True(r2.MaxSilentTicksP2 < MaxSilentTicksWhileAffordable, $"Brutal stalled {r2.MaxSilentTicksP2}t on seed {seed} (P2).");
            if (r2.WinnerPlayerId == 2) brutalWins++;
            _output.WriteLine($"Easy(P1) vs Brutal(P2) seed={seed}: winner=P{r2.WinnerPlayerId?.ToString() ?? "Draw"} tick={r2.EndedAtTick}");

            var r3 = RunAiMatch(normal, easy, seed);
            Assert.True(r3.MaxSilentTicksP1 < MaxSilentTicksWhileAffordable, $"Normal stalled {r3.MaxSilentTicksP1}t on seed {seed} (P1).");
            Assert.True(r3.MaxSilentTicksP2 < MaxSilentTicksWhileAffordable, $"Easy stalled {r3.MaxSilentTicksP2}t on seed {seed} (P2).");
            if (r3.WinnerPlayerId == 1) normalWins++;
            _output.WriteLine($"Normal(P1) vs Easy(P2) seed={seed}: winner=P{r3.WinnerPlayerId?.ToString() ?? "Draw"} tick={r3.EndedAtTick}");

            var r4 = RunAiMatch(easy, normal, seed);
            Assert.True(r4.MaxSilentTicksP1 < MaxSilentTicksWhileAffordable, $"Easy stalled {r4.MaxSilentTicksP1}t on seed {seed} (P1).");
            Assert.True(r4.MaxSilentTicksP2 < MaxSilentTicksWhileAffordable, $"Normal stalled {r4.MaxSilentTicksP2}t on seed {seed} (P2).");
            if (r4.WinnerPlayerId == 2) normalWins++;
            _output.WriteLine($"Easy(P1) vs Normal(P2) seed={seed}: winner=P{r4.WinnerPlayerId?.ToString() ?? "Draw"} tick={r4.EndedAtTick}");
        }

        int minBrutalWins = fullMode ? 18 : 3;
        int minNormalWins = fullMode ? 14 : 3;

        _output.WriteLine($"SUMMARY ({(fullMode ? "FULL 20-match" : "CI 4-match")}): Brutal vs Easy = {brutalWins}/{totalMatchesPerPair} (need >= {minBrutalWins}); Normal vs Easy = {normalWins}/{totalMatchesPerPair} (need >= {minNormalWins}).");

        Assert.True(brutalWins >= minBrutalWins, $"Brutal won only {brutalWins}/{totalMatchesPerPair} against Easy (required >= {minBrutalWins}).");
        Assert.True(normalWins >= minNormalWins, $"Normal won only {normalWins}/{totalMatchesPerPair} against Easy (required >= {minNormalWins}).");
    }

    /// <summary>
    /// D78: exercise actual strength on both physical starts, not just an
    /// earlier attack or a larger squad. The full benchmark includes both
    /// independently held-out seeds; CI runs the first paired seed on each map.
    /// </summary>
    [Fact]
    public void DifficultyOrdering_OnShippedMaps_PairedStarts()
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var brutal = db.GetProfile("brutal");
        var normal = db.GetProfile("normal");
        var easy = db.GetProfile("easy");
        // The exact pre-D78 policy, as a historical control with identical
        // rules, map, seeds and starting resources. Never used by live games.
        var oldBrutal = brutal with
        {
            FirstAttackMinTick = 3600, FirstSquadSize = 10, SquadGrowthPerAttack = 4,
            DesiredRefineries = 3, DesiredBarracks = 2, DesiredWarFactories = 2,
            DesiredGunTurrets = 2, MaxBombers = 4, MaxArmyUnits = 48,
            HeavyTankWeight = 55, LightTankWeight = 15, RocketWeight = 20, InfantryWeight = 10
        };
        bool full = string.Equals(Environment.GetEnvironmentVariable("BB_FULL_DIFFICULTY_ORDER"), "1", StringComparison.Ordinal);
        ulong[] seeds = full ? [303, 404] : [303];
        string[] maps = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "maps"), "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path)).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.True(maps.Length >= 9, "Expected all shipped skirmish maps, not a handpicked subset.");
        var profiles = new[] { (Name: "brutal-normal", Strong: brutal, Weak: normal),
            (Name: "stock-brutal-normal", Strong: oldBrutal, Weak: normal),
            (Name: "normal-easy", Strong: normal, Weak: easy) };
        var jobs = (from map in maps from seed in seeds from swap in new[] { false, true }
                    from pair in profiles select (map, seed, swap, pair)).ToArray();
        var results = new (string Pair, string Map, ulong Seed, bool Swap, bool Ended, bool StrongWon, int Tick, int MaxSilent)[jobs.Length];
        Parallel.For(0, jobs.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var (map, seed, swap, pair) = jobs[i];
            var world = CreateMapWorld(map, seed);
            var match = RunAiMatch(world, swap ? pair.Weak : pair.Strong, swap ? pair.Strong : pair.Weak, seed);
            results[i] = (pair.Name, map, seed, swap, world.Match.Phase == MatchPhase.Ended,
                match.WinnerPlayerId == (swap ? 2 : 1), match.EndedAtTick, System.Math.Max(match.MaxSilentTicksP1, match.MaxSilentTicksP2));
        });
        foreach (var r in results)
        {
            _output.WriteLine($"{r.Pair} {r.Map} seed={r.Seed} swapped={r.Swap} finished={r.Ended} strongerWon={r.StrongWon} tick={r.Tick} silent={r.MaxSilent}");
            Assert.True(r.MaxSilent < MaxSilentTicksWhileAffordable, $"Affordable-action stall on {r.Pair}/{r.Map}/{r.Seed}.");
        }
        int Unfinished(string pair) => results.Count(r => r.Pair == pair && !r.Ended);
        foreach (string pair in new[] { "brutal-normal", "normal-easy" })
        {
            int finished = results.Count(r => r.Pair == pair && r.Ended);
            int wins = results.Count(r => r.Pair == pair && r.Ended && r.StrongWon);
            _output.WriteLine($"{pair}: stronger won {wins}/{finished} finished, {Unfinished(pair)} unfinished.");
            Assert.True(finished > 0 && wins * 100 >= finished * 65, $"{pair}: stronger won {wins}/{finished} finished.");
        }
        Assert.True(Unfinished("brutal-normal") <= Unfinished("stock-brutal-normal"),
            "Brutal's new decisions must not increase unfinished matches over the same historical starts and seeds.");
    }

    [Theory]
    [InlineData("gridiron_basin")]
    [InlineData("spillway")]
    [InlineData("switchyard")]
    public void BrutalBeatsEasy_FromBothStarts_OnShippedMap(string mapId)
    {
        var db = SkirmishAiBaseTests.LoadAiDb();
        var easy = db.GetProfile("easy");
        var brutal = db.GetProfile("brutal");

        var asPlayer1 = RunAiMatch(CreateMapWorld(mapId, 101), brutal, easy, seed: 101);
        var asPlayer2 = RunAiMatch(CreateMapWorld(mapId, 101), easy, brutal, seed: 101);
        _output.WriteLine($"{mapId}: Brutal as P1 -> P{asPlayer1.WinnerPlayerId} at {asPlayer1.EndedAtTick} silent {asPlayer1.MaxSilentTicksP1}/{asPlayer1.MaxSilentTicksP2}; as P2 -> P{asPlayer2.WinnerPlayerId} at {asPlayer2.EndedAtTick} silent {asPlayer2.MaxSilentTicksP1}/{asPlayer2.MaxSilentTicksP2}");

        Assert.Equal(1, asPlayer1.WinnerPlayerId);
        Assert.Equal(2, asPlayer2.WinnerPlayerId);
    }

    [Fact]
    public void DifferentSeeds_PlayDifferentMatches()
    {
        var normal = SkirmishAiBaseTests.LoadAiDb().GetProfile("normal");

        // The world seed stays the same, so only the AI seeds can make the matches differ.
        ulong PlayTo(ulong aiSeed)
        {
            var world = CreateSymmetricSkirmishWorld(seed: 1);
            var ai1 = new SkirmishAiController(1, world.Rules, normal, aiSeed);
            var ai2 = new SkirmishAiController(2, world.Rules, normal, aiSeed + 1);
            for (int tick = 0; tick < 7_500; tick++)
            {
                ai1.Think(world);
                ai2.Think(world);
                world.Step();
            }
            return world.ComputeStateHash();
        }

        ulong first = PlayTo(10);
        Assert.Equal(first, PlayTo(10));
        Assert.NotEqual(first, PlayTo(20));
    }

    private static int CountExplored(SimWorld world, int playerId)
    {
        var vis = world.GetVisibility(playerId).RawStates;
        int count = 0;
        for (int i = 0; i < vis.Length; i++)
        {
            if (vis[i] != (byte)VisibilityState.Unexplored)
            {
                count++;
            }
        }
        return count;
    }
}
