using Rts.Core.Math;
using Rts.Core.Progression;
using Rts.Core.Simulation;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// Pins the stub contract: tier calls are safe and inert. Replace these when tier-leveling is implemented.
/// </summary>
public sealed class TierStubTests
{
    [Fact]
    public void UpgradeTierCommand_IsSafelyRejected_ForUnitsBuildingsAndUnknownIds()
    {
        var world = new SimWorld(TestRules.Load());
        var building = world.SpawnBuildingDirect(1, "conyard", new Int2(5, 5));
        var unit = world.SpawnUnitDirect(1, "infantry", new Int2(12, 12));

        world.EnqueueCommand(new UpgradeTierCommand(1, building.Id));
        world.EnqueueCommand(new UpgradeTierCommand(1, unit.Id));
        world.EnqueueCommand(new UpgradeTierCommand(1, 9999));
        world.Step();

        Assert.Equal(TierSystem.BaseTier, building.Tier);
        Assert.Equal(TierSystem.BaseTier, unit.Tier);
        Assert.Equal(world.Rules.Sim.StartingCredits, world.GetPlayer(1).Credits);
        Assert.Equal(unit.MaxHp, TierSystem.GetEffectiveMaxHp(unit, unit.MaxHp));
        Assert.Equal(15, TierSystem.GetEffectiveDamage(unit, 15));
    }
}
