using System.Text.Json;
using System.Text.Json.Nodes;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Xunit;

namespace Rts.Core.Tests;

public sealed class D73CostBalanceTests
{
    [Fact]
    public void LiveRulesUseFrozenCostBalance()
    {
        var rules = TestRules.Load();
        Assert.Equal(325, rules.GetUnit("infantry").Cost);
        Assert.Equal(600, rules.GetUnit("light_tank").Cost);
        Assert.Equal(900, rules.GetUnit("heavy_tank").Cost);
        Assert.Equal(300, rules.GetUnit("rocket_infantry").Cost);
    }

    public static IEnumerable<object[]> CounterCases()
    {
        var expected = new (string Winner, string Other)[]
        {
            ("light_tank", "infantry"),
            ("heavy_tank", "infantry"),
            ("heavy_tank", "light_tank"),
            ("infantry", "rocket_infantry"),
            ("rocket_infantry", "heavy_tank"),
            ("rocket_infantry", "light_tank")
        };
        foreach (ulong seed in new ulong[] { 42, 101, 202, 303, 404 })
            foreach (var (winner, other) in expected)
                yield return new object[] { winner, other, seed };
    }

    [Theory]
    [MemberData(nameof(CounterCases))]
    public void LivePriceCountersHoldInBothSwappedBouts(string winner, string other, ulong seed)
    {
        var result = MatchupReferee.RunSwappedPair(TestRules.Load(), winner, other, seed);
        int spendWinner = result.CountA * result.CostA;
        int spendOther = result.CountB * result.CostB;
        Assert.True(System.Math.Abs(spendWinner - spendOther) * 100 <= System.Math.Max(spendWinner, spendOther) * 12,
            $"Unequal budget: {spendWinner} vs {spendOther}");
        Assert.Equal(2, result.WinsA);
        Assert.Equal(0, result.WinsB);
        Assert.Equal(0, result.Draws);
    }

    [Fact]
    public void ReplaysWithPreviousPriceRulesAreRejectedByCurrentRules()
    {
        var current = TestRules.Load();
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "rules.json"));
        var previous = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        })!;
        previous["units"]!["infantry"]!["cost"] = 200;
        previous["units"]!["light_tank"]!["cost"] = 700;
        var previousRules = RulesDatabase.LoadFromJson(previous.ToJsonString());
        string previousHash = RulesHasher.ComputeHexHash(previousRules);
        Assert.NotEqual(previousHash, RulesHasher.ComputeHexHash(current));

        var replay = new ReplayData(
            ReplayData.CurrentFormatVersion, Seed: 42, RulesHash: previousHash,
            MapId: "switchyard", MapWidth: 48, MapHeight: 48, PlayerIds: [1, 2],
            TotalTicks: 10, TickCommands: [], Checkpoints: []);
        Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(replay, current));
    }
}
