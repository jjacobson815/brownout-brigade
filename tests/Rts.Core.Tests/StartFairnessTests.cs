using System.Text.Json.Nodes;
using Rts.Core.AI;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

/// <summary>
/// Paired start-position acceptance benchmark. CI repeats a bounded 1,500-tick prefix for one seed on each shipped map;
/// BB_FULL_START_FAIRNESS=1 runs 105 pairs per map and enforces the 40–60% win-rate band.
/// Starting positions are swapped without rotating the map or changing AI seeds.
/// </summary>
public sealed class StartFairnessTests(ITestOutputHelper output)
{
    private const int MaxTicks = 36_000;
    private sealed record Result(int? Winner, bool Ended, ulong Hash, int Tick);

    [Theory]
    [InlineData("switchyard")]
    [InlineData("spillway")]
    [InlineData("gridiron_basin")]
    [InlineData("rail_causeway")]
    [InlineData("ring_road")]
    [InlineData("three_locks")]
    [InlineData("relay_corridor")]
    [InlineData("twin_reservoirs")]
    [InlineData("iron_beltway")]
    public void PairedStarts_AreDeterministic_AndFullBenchmarkIsFair(string mapId)
    {
        bool full = Environment.GetEnvironmentVariable("BB_FULL_START_FAIRNESS") == "1";
        int seeds = full ? 105 : 1;
        int tickLimit = full ? MaxTicks : 1_500;
        var normal = SkirmishAiBaseTests.LoadAiDb().GetProfile("normal");
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "maps", mapId + ".json"));
        var results = new Result[seeds * 2];

        Result Play(int index, bool swapped)
        {
            ulong seed = (ulong)(7919 * index);
            var rules = TestRules.Load();
            var mapJson = json;
            if (swapped)
            {
                var root = JsonNode.Parse(json)!;
                foreach (var start in root["starts"]!.AsArray())
                    start!["playerId"] = 3 - start["playerId"]!.GetValue<int>();
                mapJson = root.ToJsonString();
            }
            var map = MapDefinition.LoadFromJson(mapJson, rules, mapId);
            var world = new SimWorld(rules, seed, map.Width, map.Height, 1, 2);
            map.ApplyTo(world);
            var ai1 = new SkirmishAiController(1, rules, normal, seed ^ 0xA11CE001UL);
            var ai2 = new SkirmishAiController(2, rules, normal, seed ^ 0xB0B00002UL);
            for (int tick = 0; tick < tickLimit && world.Match.Phase == MatchPhase.InProgress; tick++)
            {
                ai1.Think(world);
                ai2.Think(world);
                world.Step();
            }
            return new Result(world.Match.WinnerPlayerId, world.Match.Phase == MatchPhase.Ended,
                world.ComputeStateHash(), world.CurrentTick);
        }

        Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = full ? 6 : 1 },
            i => results[i] = Play(i / 2 + 1, (i & 1) != 0));
        Assert.Equal(results[0], Play(1, false));

        int topLeft = 0, bottomRight = 0, draws = 0, unfinished = 0;
        for (int i = 0; i < results.Length; i++)
        {
            var result = results[i];
            if (!result.Ended) { unfinished++; continue; }
            if (!result.Winner.HasValue) draws++;
            else if (result.Winner.Value == ((i & 1) == 0 ? 1 : 2)) topLeft++;
            else bottomRight++;
        }
        int completed = results.Length - unfinished;
        output.WriteLine($"{mapId}: completed={completed}, top-left={topLeft}, bottom-right={bottomRight}, draws={draws}, unfinished={unfinished}");
        if (full)
        {
            Assert.True(completed >= 200, $"Only {completed} completed matches.");
            Assert.InRange(topLeft * 100, completed * 40, completed * 60);
            Assert.InRange(bottomRight * 100, completed * 40, completed * 60);
        }
        else Assert.All(results, result => Assert.True(result.Ended || result.Tick == tickLimit));
    }
}
