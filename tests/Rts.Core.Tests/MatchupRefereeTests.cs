using Rts.Core.Replay;
using Rts.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace Rts.Core.Tests;

public sealed class MatchupRefereeTests
{
    private readonly ITestOutputHelper _output;

    public MatchupRefereeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void GroupSizing_UsesIntegerEqualCostMath_AndRespectsCap()
    {
        // Exact LCM scaled up to >= 1800
        Assert.Equal((9, 6), MatchupReferee.ComputeGroupCounts(200, 300));
        // Exact LCM 1400 -> scaled x2 = 2800 (14 vs 4, within 16 cap)
        Assert.Equal((14, 4), MatchupReferee.ComputeGroupCounts(200, 700));
        // Exact LCM 6300 (9 vs 7, within 16 cap)
        Assert.Equal((9, 7), MatchupReferee.ComputeGroupCounts(700, 900));
        // Exact LCM 3600 (4 vs 3)
        Assert.Equal((4, 3), MatchupReferee.ComputeGroupCounts(900, 1200));
        // Self-mirror: 200 vs 200 -> 9 vs 9 (1800 credits)
        Assert.Equal((9, 9), MatchupReferee.ComputeGroupCounts(200, 200));
    }

    [Fact]
    public void CurrentRules_AllUnitPairs_SwappedEqualCost_PrintsTableAndIsDeterministic()
    {
        RulesDatabase stock = TestRules.Load();

        IReadOnlyList<PairSummary> run1 = MatchupReferee.RunAllPairs(stock, seed: 42);
        IReadOnlyList<PairSummary> run2 = MatchupReferee.RunAllPairs(stock, seed: 42);

        string table = MatchupReferee.FormatTable("CURRENT rules.json — Equal-Cost Swapped Unit Matchups", run1);
        _output.WriteLine(table);

        // 6 units -> 6 * 7 / 2 = 21 unordered pairs (42 swapped bouts).
        int expectedPairs = stock.UnitIds.Count * (stock.UnitIds.Count + 1) / 2;
        Assert.Equal(expectedPairs, run1.Count);
        Assert.Equal(run1.Count, run2.Count);

        for (int i = 0; i < run1.Count; i++)
        {
            // Exact determinism across runs with the same fixed seed.
            Assert.Equal(run1[i].Round1AAsWest, run2[i].Round1AAsWest);
            Assert.Equal(run1[i].Round2AAsEast, run2[i].Round2AAsEast);

            // Mirror matchups must be completely symmetric across both swapped bouts.
            if (run1[i].UnitA == run1[i].UnitB)
            {
                Assert.Equal(run1[i].Round1AAsWest.Outcome, run1[i].Round2AAsEast.Outcome);
                Assert.Equal(run1[i].Round1AAsWest.Ticks, run1[i].Round2AAsEast.Ticks);
                Assert.Equal(run1[i].Round1AAsWest.WestSurvivors, run1[i].Round2AAsEast.WestSurvivors);
                Assert.Equal(run1[i].Round1AAsWest.EastSurvivors, run1[i].Round2AAsEast.EastSurvivors);
            }
        }

        // Unarmed mirror (harvester vs harvester) and air-vs-air (bomber vs bomber) must be NoContest.
        PairSummary harvesterMirror = Assert.Single(run1, r => r.UnitA == "harvester" && r.UnitB == "harvester");
        Assert.Equal(MatchupOutcome.NoContest, harvesterMirror.Round1AAsWest.Outcome);

        PairSummary bomberMirror = Assert.Single(run1, r => r.UnitA == "bomber" && r.UnitB == "bomber");
        Assert.Equal(MatchupOutcome.NoContest, bomberMirror.Round1AAsWest.Outcome);
    }

    [Fact]
    public void C5TunedRules_AllUnitPairs_SwappedEqualCost_PrintsTableWithoutModifyingDiskRules()
    {
        RulesDatabase stockBefore = TestRules.Load();
        RulesDatabase tuned = MatchupReferee.LoadC5TunedRules();
        RulesDatabase stockAfter = TestRules.Load();

        // Confirm disk rules.json was untouched.
        Assert.Equal(RulesHasher.ComputeHexHash(stockBefore), RulesHasher.ComputeHexHash(stockAfter));
        Assert.Equal(325, stockAfter.GetUnit("infantry").Cost);
        Assert.Equal(600, stockAfter.GetUnit("light_tank").Cost);

        // Confirm C5 tuning values were loaded into the in-memory copy.
        Assert.Equal(250, tuned.GetUnit("infantry").Cost);
        Assert.Equal(90, tuned.GetUnit("infantry").MaxHp);
        Assert.Equal(550, tuned.GetUnit("light_tank").Cost);
        Assert.Equal(550, tuned.GetUnit("heavy_tank").MaxHp);
        Assert.Equal(300, tuned.GetUnit("bomber").MaxHp);
        Assert.Equal(1000, tuned.GetUnit("harvester").Cost);
        Assert.Equal(25, tuned.Warheads["small_arms"].MultiplierPctByArmor["light"]);
        Assert.Equal(10, tuned.Warheads["small_arms"].MultiplierPctByArmor["heavy"]);
        Assert.Equal(85, tuned.Warheads["bomb"].MultiplierPctByArmor["structure"]);

        IReadOnlyList<PairSummary> results = MatchupReferee.RunAllPairs(tuned, seed: 42);
        string table = MatchupReferee.FormatTable("C5 TUNED COPY (in-memory only) — Equal-Cost Swapped Unit Matchups", results);
        _output.WriteLine(table);

        int expectedPairs = tuned.UnitIds.Count * (tuned.UnitIds.Count + 1) / 2;
        Assert.Equal(expectedPairs, results.Count);

        foreach (PairSummary r in results)
        {
            if (r.UnitA == r.UnitB)
            {
                Assert.Equal(r.Round1AAsWest.Outcome, r.Round2AAsEast.Outcome);
                Assert.Equal(r.Round1AAsWest.Ticks, r.Round2AAsEast.Ticks);
            }
        }
    }
}
