using Rts.Core.Rules;
using Xunit;

namespace Rts.Core.Tests;

public sealed class AirRulesTests
{
    [Fact]
    public void Bomber_LoadsFlightAndBombStats()
    {
        var bomber = TestRules.Load().GetUnit("bomber");
        Assert.Equal(UnitCategories.Aircraft, bomber.Category);
        Assert.Equal(4, bomber.Aircraft!.MaxAmmo);
        Assert.Equal("bomb", bomber.Bomb!.Warhead.Id);
        Assert.Null(TestRules.Load().GetUnit("light_tank").Aircraft);
    }

    [Fact]
    public void Targets_DefaultToGround()
    {
        var rules = TestRules.Load();
        Assert.Equal(TargetLayers.Ground, rules.GetUnit("light_tank").Targets);
        Assert.Equal(TargetLayers.Ground | TargetLayers.Air, rules.GetUnit("rocket_infantry").Targets);
        Assert.Equal(TargetLayers.Air, rules.GetBuilding("flak_turret").Targets);
        Assert.Equal(TargetLayers.None, rules.GetUnit("harvester").Targets);
    }

    [Theory]
    [InlineData("\"maxAmmo\": 4", "\"maxAmmo\": 0")]
    [InlineData("\"turnRate\": 110", "\"turnRate\": 0")]
    [InlineData("\"blastRadiusMilli\": 1700", "\"blastRadiusMilli\": 0")]
    [InlineData("\"edgeDamagePct\": 35", "\"edgeDamagePct\": 101")]
    [InlineData("\"targets\": [\"air\"]", "\"targets\": [\"space\"]")]
    [InlineData("\"targets\": [\"air\"]", "\"targets\": []")]
    [InlineData("\"category\": \"aircraft\"", "\"category\": \"vehicle\"")]
    [InlineData("\"padsMilli\": [", "\"padsMilliTypo\": [")]
    [InlineData("\"turretTurnRate\": 200", "\"turretTurnRate\": -1")]
    [InlineData("\"turretTurnRate\": 200", "\"turretTurnRate\": 740000")]
    [InlineData("\"turnRate\": 110", "\"turnRate\": 740000")]
    [InlineData("\"turnRate\": 110", "\"turnRate\": 1")]
    [InlineData("\"accelMilliPerTick\": 15", "\"accelMilliPerTick\": 2147483647")]
    [InlineData("\"buildTicks\": 180", "\"buildTicks\": 2147483647")]
    public void BrokenAirRules_FailToLoad(string valid, string broken)
    {
        // A clean copy loads, so any exception comes from the edit.
        TestRules.LoadWith(valid, valid);
        Assert.ThrowsAny<Exception>(() => TestRules.LoadWith(valid, broken));
    }
}
