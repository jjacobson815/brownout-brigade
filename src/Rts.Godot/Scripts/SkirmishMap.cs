using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.GodotApp;

/// <summary>The starting position. Player 2 has no AI: its units only defend themselves.</summary>
public static class SkirmishMap
{
    public static void Populate(SimWorld world)
    {
        // Player 1: a small base with a working airfield, two bombers and an escort, so everything can be tried at once.
        world.SpawnBuildingDirect(1, "conyard", new Int2(8, 8));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 8));
        world.SpawnBuildingDirect(1, "power_plant", new Int2(5, 11));
        world.SpawnBuildingDirect(1, "airfield", new Int2(8, 13));
        SpawnAll(world, 1, ("bomber", 8, 13), ("bomber", 8, 13));
        SpawnAll(world, 1, ("light_tank", 14, 15), ("light_tank", 16, 14), ("heavy_tank", 15, 17));

        for (int y = 8; y <= 11; y++)
        {
            for (int x = 15; x <= 18; x++)
            {
                world.Map.SetOre(new Int2(x, y), world.Rules.Ore.MaxAmountPerTile);
            }
        }

        // Player 2 outpost halfway across, without anti-air: a first target for tanks and bombers.
        world.SpawnBuildingDirect(2, "power_plant", new Int2(29, 29));
        world.SpawnBuildingDirect(2, "barracks", new Int2(32, 29));
        SpawnAll(world, 2, ("light_tank", 27, 27), ("light_tank", 30, 26), ("infantry", 28, 32), ("infantry", 31, 33));

        // Player 2 main base: worth bombing, and covered by flak and rockets.
        world.SpawnBuildingDirect(2, "conyard", new Int2(48, 48));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(45, 48));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(52, 48));
        world.SpawnBuildingDirect(2, "power_plant", new Int2(52, 51));
        world.SpawnBuildingDirect(2, "refinery", new Int2(48, 53));
        world.SpawnBuildingDirect(2, "war_factory", new Int2(43, 52));
        world.SpawnBuildingDirect(2, "flak_turret", new Int2(46, 45));
        world.SpawnBuildingDirect(2, "flak_turret", new Int2(51, 46));
        world.SpawnBuildingDirect(2, "gun_turret", new Int2(43, 46));
        SpawnAll(
            world, 2,
            ("heavy_tank", 41, 48), ("light_tank", 42, 45), ("light_tank", 47, 43),
            ("rocket_infantry", 44, 44), ("rocket_infantry", 49, 45), ("infantry", 42, 50));
    }

    private static void SpawnAll(SimWorld world, int playerId, params (string DefId, int X, int Y)[] units)
    {
        foreach (var (defId, x, y) in units)
        {
            world.SpawnUnitDirect(playerId, defId, new Int2(x, y));
        }
    }
}
