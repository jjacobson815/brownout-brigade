using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>Real legal-command controls, not direct entity/damage edits.</summary>
public sealed class CampaignAgencyTests
{
    private static (SimWorld World, MissionDefinition Mission) Create(string id, ulong seed)
    {
        var rules = TestRules.Load();
        string data = MissionSystemTests.ResolveDataDirectory();
        var maps = Directory.GetFiles(Path.Combine(data, "maps"), "*.json")
            .Select(file => MapDefinition.LoadFromFile(file, rules))
            .ToDictionary(map => map.Id, StringComparer.Ordinal);
        var missions = MissionCatalog.LoadFromDirectory(Path.Combine(data, "missions"), rules, maps);
        var mission = Assert.Single(missions, m => m.Id == id);
        var map = maps[mission.MapId];
        var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        world.AttachMission(mission);
        return (world, mission);
    }

    [Theory]
    [InlineData(62001UL)]
    [InlineData(62002UL)]
    [InlineData(62003UL)]
    [InlineData(62004UL)]
    [InlineData(62005UL)]
    public void ConvoyRun_NoOrdersLose(ulong seed)
    {
        var (world, _) = Create("convoy_run", seed);
        for (int t = 0; t < 26000 && world.Match.Phase == MatchPhase.InProgress; t++) world.Step();
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(2, world.Match.WinnerPlayerId);
        Assert.Contains(world.CreateSnapshotForPlayer(1).Mission!.Goals,
            goal => goal.Id == "keep_convoy_alive" && goal.Status == MissionGoalStatus.Failed);
    }

    [Theory]
    [InlineData(62001UL)]
    [InlineData(62002UL)]
    [InlineData(62003UL)]
    [InlineData(62004UL)]
    [InlineData(62005UL)]
    public void ConvoyRun_OneLegalEscortDecisionWins(ulong seed)
    {
        var (world, _) = Create("convoy_run", seed);
        // Five seconds of reaction time, then one legal attack-move order for the escorts.
        // Harvesters keep their natural mining/refinery path. No cheats, direct damage, or teleporting.
        for (int t = 0; t < 26000 && world.Match.Phase == MatchPhase.InProgress; t++)
        {
            if (t == 100)
            {
                var escorts = world.Units.Where(u => u.OwnerId == 1 && !u.IsDestroyed &&
                    u.Def.IsArmed && u.Aircraft is null && u.Harvester is null).Select(u => u.Id).ToArray();
                Assert.NotEmpty(escorts);
                world.EnqueueCommand(new AttackMoveCommand(1, escorts, new Int2(10, 10)));
            }
            world.Step();
        }
        Assert.Equal(MatchPhase.Ended, world.Match.Phase);
        Assert.Equal(1, world.Match.WinnerPlayerId);
        Assert.All(world.CreateSnapshotForPlayer(1).Mission!.Goals, g => Assert.Equal(MissionGoalStatus.Completed, g.Status));
        Assert.True(world.ActiveMission!.FiredTriggers.All(fired => fired));
        Assert.True(world.Units.Count(u => u.OwnerId == 1 && !u.IsDestroyed && u.DefId == "harvester") >= 2);
    }
    [Fact]
    public void CorridorBlackout_NormalWinsRoughlyThreeOfFiveOnFrozenSeeds()
    {
        const int horizon = 26000;
        var ai = AiDatabase.LoadFromFile(Path.Combine(MissionSystemTests.ResolveDataDirectory(), "ai.json"));
        int wins = 0;
        foreach (ulong seed in new ulong[] { 62001, 62002, 62003, 62004, 62005 })
        {
            var (world, mission) = Create("corridor_blackout", seed);
            var player = new SkirmishAiController(1, world.Rules, ai.GetProfile("normal"), seed + 10);
            // Match SimDriver's actual opponent seed and the mission's unchanged difficulty profile.
            var enemy = new SkirmishAiController(2, world.Rules, ai.GetProfile(mission.Difficulty), seed + 1);
            for (int t = 0; t < horizon && world.Match.Phase == MatchPhase.InProgress; t++)
            {
                player.Think(world);
                enemy.Think(world);
                world.Step();
            }
            if (world.Match.WinnerPlayerId == 1)
            {
                wins++;
                Assert.All(world.CreateSnapshotForPlayer(1).Mission!.Goals.Where(g => g.Role == MissionGoalRole.Win),
                    goal => Assert.Equal(MissionGoalStatus.Completed, goal.Status));
            }
        }
        // "About three" is 2–4 wins; this is a reproducible proxy, not a claim about humans.
        Assert.InRange(wins, 2, 4);
    }

}
