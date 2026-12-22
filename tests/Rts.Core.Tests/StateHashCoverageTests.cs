using System.Reflection;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Xunit;

namespace Rts.Core.Tests;

public sealed class StateHashCoverageTests
{
    /// <summary>Only used to draw between ticks, or copied from hashed state every tick.</summary>
    private static readonly HashSet<string> ViewOnly = ["PrevPos", "PrevHeading", "PrevAimHeading", "PrevAltitudeMilli", "IsSold"];

    /// <summary>
    /// Changes every settable property of every kind of entity, one at a time. If this fails for something you just added, mix
    /// it into <see cref="SimWorld.ComputeStateHash"/>, or list it above if it cannot affect a later tick.
    /// </summary>
    [Fact]
    public void EveryMutableProperty_ChangesTheHash()
    {
        var world = new SimWorld(TestRules.Load());
        var turret = world.SpawnBuildingDirect(1, "gun_turret", new Int2(20, 20));
        world.SpawnBuildingDirect(1, "airfield", new Int2(30, 20));
        var tank = world.SpawnUnitDirect(1, "light_tank", new Int2(5, 5));
        var miner = world.SpawnUnitDirect(1, "harvester", new Int2(8, 5));
        var jet = world.SpawnJet();
        world.EnqueueCommand(new MoveUnitsCommand(1, [tank.Id], new Int2(20, 5)));
        world.EnqueueCommand(new AirStrikeCommand(1, [jet.Id], new Int2(20, 5)));
        world.Step();
        tank.HasLastFlowTickPos = true;

        object[] owners = [turret, tank, tank.Combat!, miner.Harvester!, jet.Aircraft!, world.GetPlayer(1)];
        var missed = new List<string>();
        int covered = 0;
        foreach (object owner in owners)
        {
            foreach (var property in owner.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!property.CanWrite || ViewOnly.Contains(property.Name))
                {
                    continue;
                }

                object? before = property.GetValue(owner);
                ulong hash = world.ComputeStateHash();
                property.SetValue(owner, Change(property.PropertyType, before));
                if (world.ComputeStateHash() == hash) missed.Add($"{owner.GetType().Name}.{property.Name}");
                property.SetValue(owner, before);
                Assert.Equal(hash, world.ComputeStateHash());
                covered++;
            }
        }

        Assert.Empty(missed);
        Assert.True(covered > 50, $"Only {covered} properties were checked.");
    }

    private static object Change(Type type, object? value)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Enum.ToObject(type, Convert.ToInt32(value) + 1);
        return value switch
        {
            int i => i + 1,
            bool b => !b,
            Int2 t => t + new Int2(1, 0),
            MilliPos p => new MilliPos(p.X + 1, p.Y),
            Heading h => new Heading(h.X + 1, h.Y),
            StrikeOrder s => s with { ChaseTicks = s.ChaseTicks + 1 },
            null when type == typeof(int) => 9,
            null when type == typeof(Int2) => new Int2(3, 4),
            null when type == typeof(MilliPos) => new MilliPos(3, 4),
            _ => throw new NotSupportedException($"Teach this test how to change a {type}.")
        };
    }

    [Fact]
    public void OrdersOnTheirWay_ChangeTheHashAtOnce()
    {
        ulong After(ISimCommand command, string unit = "light_tank")
        {
            var world = new SimWorld(TestRules.Load());
            world.SpawnUnitDirect(1, unit, new Int2(5, 20));
            world.Execute(command);
            return world.ComputeStateHash();
        }
        Assert.NotEqual(After(new MoveUnitsCommand(1, [1], new Int2(50, 20))), After(new MoveUnitsCommand(1, [1], new Int2(60, 20))));
    }

    [Fact]
    public void WhereOreAndWallsAre_ChangesTheHash()
    {
        ulong With(Action<SimWorld> setUp)
        {
            var world = new SimWorld(TestRules.Load());
            setUp(world);
            return world.ComputeStateHash();
        }
        Assert.NotEqual(With(w => w.Map.SetOre(new Int2(6, 20), 900)), With(w => w.Map.SetOre(new Int2(40, 20), 900)));
        Assert.NotEqual(With(w => w.Map.SetTerrainBlocked(new Int2(6, 20), true)), With(w => w.Map.SetTerrainBlocked(new Int2(40, 20), true)));
    }
}
