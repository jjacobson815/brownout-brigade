using Rts.Core.Rules;
using Xunit;

namespace Rts.Core.Tests;

public sealed class RulesDatabaseTests
{
    private static string GetRulesPath() => Path.Combine(AppContext.BaseDirectory, "data", "rules.json");

    [Fact]
    public void LoadFromFile_ParsesWorkspaceRulesJsonCleanly()
    {
        var db = RulesDatabase.LoadFromFile(GetRulesPath());

        Assert.Equal(20, db.Sim.TickRateHz);
        Assert.Equal(1000, db.Sim.MilliPerTile);
        Assert.Equal(5000, db.Sim.StartingCredits);
        Assert.Equal(50, db.Sim.LowPowerBuildSpeedPct);
        Assert.Equal(6, db.Sim.BuildRadiusTiles);

        Assert.Equal(1000, db.Ore.MaxAmountPerTile);
        Assert.Equal(1, db.Ore.CreditsPerUnit);
        Assert.Equal(25, db.Ore.HarvestRatePerTick);

        var conyard = db.GetBuilding("conyard");
        Assert.True(conyard.ProvidesBuildRadius);
        Assert.Equal(new Rts.Core.Math.Int2(3, 3), conyard.Footprint);

        var refinery = db.GetBuilding("refinery");
        Assert.Equal(-50, refinery.Power);
        Assert.Equal("harvester", refinery.SpawnsUnitOnPlace);
        Assert.Equal(new Rts.Core.Math.Int2(1, 2), refinery.DockOffset);

        var tank = db.GetUnit("light_tank");
        Assert.Equal(600, tank.Cost);
        Assert.Equal(110, tank.SpeedMilliPerTick);
        Assert.Equal(380, tank.RadiusMilli);
        Assert.Equal(5000, tank.AttackRangeMilli);
        Assert.Equal(44, tank.AttackDamage);
        Assert.Equal(30, tank.ReloadTicks);
        Assert.Equal(7, tank.SightRangeTiles);

        foreach (var b in db.Buildings.Values)
        {
            Assert.True(b.SightRangeTiles > 0, $"Building '{b.Id}' should have positive sightRangeTiles.");
        }

        foreach (var u in db.Units.Values)
        {
            Assert.True(u.SightRangeTiles > 0, $"Unit '{u.Id}' should have positive sightRangeTiles.");
        }
    }

    [Fact]
    public void LoadFromFile_MissingFile_ThrowsFileNotFoundException()
    {
        Assert.Throws<FileNotFoundException>(() => RulesDatabase.LoadFromFile("nonexistent_rules_12345.json"));
    }

    [Fact]
    public void LoadFromJson_UnknownPrerequisite_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"prerequisites\": [\"conyard\"]", "\"prerequisites\": [\"ghost_building\"]");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("unknown prerequisite", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ghost_building", ex.Message);
    }

    [Fact]
    public void LoadFromJson_NegativeCost_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"cost\": 600", "\"cost\": -10");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("cost", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_ZeroFootprint_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"footprint\": [2, 2]", "\"footprint\": [0, 2]");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("footprint", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadFromJson_UnknownSpawnsUnit_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"spawnsUnitOnPlace\": \"harvester\"", "\"spawnsUnitOnPlace\": \"ufo\"");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("spawnsUnitOnPlace", ex.Message);
        Assert.Contains("ufo", ex.Message);
    }

    [Fact]
    public void LoadFromJson_MissingBuildingSightRange_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"sightRangeTiles\": 8,", "");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("sightRangeTiles", ex.Message);
    }

    [Fact]
    public void LoadFromJson_NonPositiveUnitSightRange_ThrowsDescriptiveException()
    {
        string json = File.ReadAllText(GetRulesPath())
            .Replace("\"sightRangeTiles\": 6,\n      \"attackRangeMilli\": 4000", "\"sightRangeTiles\": 0,\n      \"attackRangeMilli\": 4000")
            .Replace("\"sightRangeTiles\": 6,\r\n      \"attackRangeMilli\": 4000", "\"sightRangeTiles\": 0,\r\n      \"attackRangeMilli\": 4000");

        var ex = Assert.Throws<RulesValidationException>(() => RulesDatabase.LoadFromJson(json));
        Assert.Contains("sightRangeTiles", ex.Message);
    }
}
