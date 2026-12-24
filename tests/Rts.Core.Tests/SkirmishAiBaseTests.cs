using System.Diagnostics;
using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

/// <summary>
/// BB-D02 verification tests for <see cref="AiDatabase"/> and <see cref="SkirmishAiController"/>:
/// base build order, low-power ceiling, mining economy, harvester replacement, repair toggle safety,
/// bit-exact determinism, strict fog-of-war anti-cheat, and Think() performance under 1 ms.
/// </summary>
public sealed class SkirmishAiBaseTests
{
    private readonly ITestOutputHelper _output;

    public SkirmishAiBaseTests(ITestOutputHelper output)
    {
        _output = output;
    }

    internal static string ResolveAiJsonPath()
    {
        string outputCopy = Path.Combine(AppContext.BaseDirectory, "data", "ai.json");
        if (File.Exists(outputCopy))
        {
            return outputCopy;
        }

        // Fallback when Rts.Core.Tests.csproj does not yet copy data/ai.json to test output.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data", "ai.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate data/ai.json from test output or repository root.", outputCopy);
    }

    internal static AiDatabase LoadAiDb() => AiDatabase.LoadFromFile(ResolveAiJsonPath());

    private static SimWorld CreateStandardBaseWorld(ulong seed)
    {
        var rules = TestRules.Load();
        var world = new SimWorld(rules, seed: seed, mapWidth: 64, mapHeight: 64, 1, 2);

        // Player 1: single Construction Yard at (10, 10) [footprint 10..12, 10..12], 5,000 credits, ore 7 tiles away.
        world.SpawnBuildingDirect(1, "conyard", new Int2(10, 10));
        for (int y = 10; y <= 14; y++)
        {
            for (int x = 19; x <= 23; x++)
            {
                world.Map.SetOre(new Int2(x, y), rules.Ore.MaxAmountPerTile);
            }
        }

        // Passive Player 2 far across the map so the match stays InProgress.
        world.SpawnBuildingDirect(2, "conyard", new Int2(54, 54));
        return world;
    }

    private static void SealOpaqueChamber(SimWorld world, Int2 center)
    {
        // 5x5 ring of opaque+blocked walls around a 1-tile pocket so ground scouts cannot see or enter it.
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var tile = new Int2(center.X + dx, center.Y + dy);
                world.Map.SetTerrainBlocked(tile, true);
                world.Map.SetTerrainOpaque(tile, true);
            }
        }
    }

    private static string FormatCommand(ISimCommand cmd) => cmd switch
    {
        MoveUnitsCommand m => $"Move({m.PlayerId},[{string.Join(',', m.UnitIds)}],{m.TargetTile})",
        AttackMoveCommand am => $"AttackMove({am.PlayerId},[{string.Join(',', am.UnitIds)}],{am.TargetTile})",
        AttackTargetCommand at => $"AttackTarget({at.PlayerId},[{string.Join(',', at.UnitIds)}],{at.TargetEntityId})",
        AirStrikeCommand air => $"AirStrike({air.PlayerId},[{string.Join(',', air.UnitIds)}],{air.TargetTile})",
        StopCommand s => $"Stop({s.PlayerId},[{string.Join(',', s.UnitIds)}])",
        _ => cmd.ToString() ?? cmd.GetType().Name
    };

    [Fact]
    public void AiDatabase_LoadsNormalProfile_AndRejectsInvalidJson()
    {
        var db = LoadAiDb();
        var normal = db.GetProfile("normal");
        Assert.Equal("normal", normal.Id);
        Assert.True(normal.DecisionIntervalTicks > 0);
        Assert.True(normal.DesiredRefineries >= 2);

        string validJson = File.ReadAllText(ResolveAiJsonPath());
        Assert.Throws<AiValidationException>(() => AiDatabase.LoadFromJson(""));
        Assert.Throws<AiValidationException>(() => AiDatabase.LoadFromJson("{}"));
        Assert.Throws<AiValidationException>(() => AiDatabase.LoadFromJson(validJson.Replace("\"decisionIntervalTicks\": 20", "\"decisionIntervalTicks\": 0")));
        Assert.Throws<AiValidationException>(() => AiDatabase.LoadFromJson(validJson.Replace("\"desiredRefineries\": 2", "\"desiredRefineries\": 0")));
    }

    [Fact]
    public void NormalAi_BuildsCoreBaseByTick4000_AvoidsSustainedLowPower_MinesMoreThanStartByTick8000_AndThinkAveragesUnder1Ms()
    {
        var world = CreateStandardBaseWorld(seed: 1001);
        var profile = LoadAiDb().GetProfile("normal");
        var ai = new SkirmishAiController(1, world.Rules, profile, seed: 4242);

        long initialOre = world.Map.GetTotalOre();
        int startingCredits = world.GetPlayer(1).Credits;

        int consecutiveLowPower = 0;
        int maxConsecutiveLowPower = 0;
        bool coreBaseBuiltBy4000 = false;

        long thinkElapsedTicks = 0;
        for (int tick = 0; tick < 8000; tick++)
        {
            if (world.Match.Phase == MatchPhase.Ended)
            {
                break;
            }

            long t0 = Stopwatch.GetTimestamp();
            ai.Think(world);
            thinkElapsedTicks += Stopwatch.GetTimestamp() - t0;

            world.Step();

            var p1 = world.GetPlayer(1);
            if (p1.IsLowPower)
            {
                consecutiveLowPower++;
                if (consecutiveLowPower > maxConsecutiveLowPower)
                {
                    maxConsecutiveLowPower = consecutiveLowPower;
                }
            }
            else
            {
                consecutiveLowPower = 0;
            }

            if (!coreBaseBuiltBy4000 && tick <= 3999)
            {
                bool hasRefinery = world.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "refinery");
                bool hasBarracks = world.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "barracks");
                bool hasWarFactory = world.Buildings.Any(b => b.OwnerId == 1 && b.DefId == "war_factory");
                if (hasRefinery && hasBarracks && hasWarFactory)
                {
                    coreBaseBuiltBy4000 = true;
                }
            }
        }

        int ticksSimulated = IntMath.Max(1, world.CurrentTick);
        double totalThinkMs = thinkElapsedTicks * 1000.0 / Stopwatch.Frequency;
        double avgThinkMs = totalThinkMs / ticksSimulated;
        long oreMined = initialOre - world.Map.GetTotalOre();

        _output.WriteLine(
            $"BB-D02 {ticksSimulated}-tick run: Think total={totalThinkMs:F2}ms, avg={avgThinkMs:F5}ms/tick, " +
            $"maxLowPowerStreak={maxConsecutiveLowPower}t, oreMined={oreMined}, finalCredits={world.GetPlayer(1).Credits}");

        Assert.True(coreBaseBuiltBy4000, "AI must own refinery, barracks, and war_factory by tick 4,000.");
        Assert.True(maxConsecutiveLowPower <= 200, $"AI stayed in low power for {maxConsecutiveLowPower} consecutive ticks (> 200).");
        Assert.True(oreMined > startingCredits, $"Expected ore mined ({oreMined}) > starting credits ({startingCredits}) by tick 8,000.");
        Assert.True(avgThinkMs < 1.0, $"Expected Think average < 1.0 ms/tick (measured {avgThinkMs:F5} ms).");

        foreach (var b in world.Buildings.Where(b => b.OwnerId == 1))
        {
            if (b.Def.DockOffset is not null)
            {
                Assert.True(world.Map.IsPassable(b.DockTile), $"Refinery {b.Id} dock {b.DockTile} was blocked.");
            }
            if (b.Def.RallyOffset is not null)
            {
                Assert.True(world.Map.IsPassable(b.RallyTile), $"Producer {b.Id} exit {b.RallyTile} was blocked.");
            }
        }
    }

    [Fact]
    public void NormalAi_SameSeedProducesIdenticalStateHashOnEveryTick()
    {
        var profile = LoadAiDb().GetProfile("normal");
        var worldA = CreateStandardBaseWorld(seed: 2026);
        var worldB = CreateStandardBaseWorld(seed: 2026);
        var aiA = new SkirmishAiController(1, worldA.Rules, profile, seed: 777);
        var aiB = new SkirmishAiController(1, worldB.Rules, profile, seed: 777);

        for (int tick = 0; tick < 2000; tick++)
        {
            aiA.Think(worldA);
            aiB.Think(worldB);
            worldA.Step();
            worldB.Step();

            Assert.Equal(worldA.ComputeStateHash(), worldB.ComputeStateHash());
        }
    }

    [Fact]
    public void NormalAi_HiddenEnemyUnitsInDifferentLocations_ProduceIdenticalCommands()
    {
        var profile = LoadAiDb().GetProfile("normal");
        var pocketA = new Int2(58, 6);
        var pocketB = new Int2(6, 58);

        List<string> RunWithHiddenEnemies(Int2 hiddenUnitPos)
        {
            var world = CreateStandardBaseWorld(seed: 555);
            // Identical terrain in both runs; both pockets are opaque-sealed so scouts cannot see inside.
            SealOpaqueChamber(world, pocketA);
            SealOpaqueChamber(world, pocketB);
            world.SpawnUnitDirect(2, "heavy_tank", hiddenUnitPos);

            var ai = new SkirmishAiController(1, world.Rules, profile, seed: 999);
            var commandLog = new List<string>();
            var scratch = new List<ISimCommand>();

            for (int tick = 0; tick < 2500; tick++)
            {
                Assert.False(world.GetVisibility(1).IsVisible(hiddenUnitPos), "Hidden enemy unexpectedly became visible.");
                ai.Think(world);

                scratch.Clear();
                world.CommandQueue.DrainInto(scratch);
                for (int i = 0; i < scratch.Count; i++)
                {
                    commandLog.Add($"{tick}:{FormatCommand(scratch[i])}");
                    world.EnqueueCommand(scratch[i]);
                }

                world.Step();
            }

            return commandLog;
        }

        var logA = RunWithHiddenEnemies(pocketA);
        var logB = RunWithHiddenEnemies(pocketB);

        Assert.NotEmpty(logA);
        Assert.Equal(logA, logB);
    }

    [Fact]
    public void NormalAi_ReplacesLostHarvester_AndRepairsDamagedBuildingWithoutTogglingOff()
    {
        var world = CreateStandardBaseWorld(seed: 303);
        var profile = LoadAiDb().GetProfile("normal");
        var ai = new SkirmishAiController(1, world.Rules, profile, seed: 888);

        for (int tick = 0; tick < 2000; tick++)
        {
            ai.Think(world);
            world.Step();
        }

        Assert.Contains(world.Buildings, b => b.OwnerId == 1 && b.DefId == "war_factory");
        var harvestersBefore = world.Units.Where(u => u.OwnerId == 1 && u.DefId == "harvester").ToList();
        Assert.NotEmpty(harvestersBefore);

        foreach (var h in harvestersBefore)
        {
            h.Damage(h.Hp);
        }
        var conyard = Assert.Single(world.Buildings, b => b.OwnerId == 1 && b.DefId == "conyard");
        conyard.Damage(300);

        bool sawRepairActive = false;
        for (int tick = 0; tick < 1000; tick++)
        {
            ai.Think(world);
            world.Step();
            if (conyard.IsRepairing)
            {
                sawRepairActive = true;
            }
        }

        Assert.True(sawRepairActive || conyard.Hp == conyard.MaxHp, "AI should turn on repair for damaged buildings.");
        Assert.Equal(conyard.MaxHp, conyard.Hp);
        Assert.Contains(world.Units, u => u.OwnerId == 1 && u.DefId == "harvester");
    }
}
