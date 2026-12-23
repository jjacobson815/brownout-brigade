using System.Text.Json.Nodes;
using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

public class MapDefinitionTests
{
    [Fact]
    public void ProvingGroundMatchesLegacySetupAndEveryTickFor200Steps()
    {
        var rules = TestRules.Load();
        var definition = MapDefinition.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "data", "maps", "proving_ground.json"), rules);
        Assert.Equal("proving_ground", definition.Id);
        var expected = new SimWorld(rules, seed: 2026, mapWidth: 64, mapHeight: 64, 1, 2);
        var actual = new SimWorld(rules, seed: 2026, mapWidth: definition.Width, mapHeight: definition.Height, 1, 2);
        PopulateLegacy(expected);
        definition.ApplyTo(actual);
        Assert.Equal(expected.ComputeStateHash(), actual.ComputeStateHash());
        for (int i = 0; i < 200; i++)
        {
            expected.Step();
            actual.Step();
            Assert.Equal(expected.ComputeStateHash(), actual.ComputeStateHash());
        }
    }

    private const string Valid = """
        {"id":"fixture","name":"Fixture","description":"Original test map","width":32,"height":32,
         "starts":[{"playerId":1,"conyard":[2,2],"placements":[]},
                   {"playerId":2,"conyard":[25,25],"placements":[]}],
         "ore":[{"x":10,"y":10,"width":2,"height":2,"amount":50}],
         "blocked":[],"opaque":[]}
        """;

    [Theory]
    [InlineData("width", "width")]
    [InlineData("height", "height")]
    [InlineData("tile", "conyard")]
    [InlineData("footprint", "conyard")]
    [InlineData("rectangle", "blocked")]
    [InlineData("overflow", "opaque")]
    [InlineData("overlap", "conyard")]
    [InlineData("blocked-building", "conyard")]
    [InlineData("ore-building", "ore")]
    [InlineData("ore-blocked", "ore")]
    [InlineData("ore-opaque", "ore")]
    [InlineData("ore-amount", "amount")]
    [InlineData("unknown-unit", "placements")]
    [InlineData("unknown-building", "placements")]
    [InlineData("unit-outside", "tile")]
    [InlineData("unit-blocked", "placements")]
    [InlineData("disconnected", "starts")]
    [InlineData("duplicate-player", "playerId")]
    [InlineData("invalid-order", "conyardOrder")]
    public void RejectsInvalidDefinitionWithMapAndField(string change, string field)
    {
        var root = JsonNode.Parse(Valid)!;
        var first = root["starts"]![0]!;
        switch (change)
        {
            case "width": root["width"] = 31; break;
            case "height": root["height"] = 129; break;
            case "tile": first["conyard"] = JsonNode.Parse("[-1,2]"); break;
            case "footprint": first["conyard"] = JsonNode.Parse("[31,31]"); break;
            case "rectangle": root["blocked"] = JsonNode.Parse("[{\"x\":31,\"y\":0,\"width\":2,\"height\":1}]"); break;
            case "overflow": root["opaque"] = JsonNode.Parse("[{\"x\":2147483647,\"y\":0,\"width\":2147483647,\"height\":1}]"); break;
            case "overlap": root["starts"]![1]!["conyard"] = JsonNode.Parse("[3,3]"); break;
            case "blocked-building": root["blocked"] = JsonNode.Parse("[{\"x\":2,\"y\":2,\"width\":1,\"height\":1}]"); break;
            case "ore-building": root["ore"]![0]!["x"] = 2; root["ore"]![0]!["y"] = 2; break;
            case "ore-blocked": root["blocked"] = JsonNode.Parse("[{\"x\":10,\"y\":10,\"width\":2,\"height\":2}]"); break;
            case "ore-opaque": root["opaque"] = JsonNode.Parse("[{\"x\":10,\"y\":10,\"width\":2,\"height\":2}]"); break;
            case "ore-amount": root["ore"]![0]!["amount"] = 1001; break;
            case "unknown-unit": first["placements"] = Placement("unit","missing",8,8); break;
            case "unknown-building": first["placements"] = Placement("building","missing",8,8); break;
            case "unit-outside": first["placements"] = Placement("unit","light_tank",32,8); break;
            case "unit-blocked": first["placements"] = Placement("unit","light_tank",2,2); break;
            case "disconnected": root["blocked"] = JsonNode.Parse("[{\"x\":16,\"y\":0,\"width\":1,\"height\":32}]"); break;
            case "duplicate-player": root["starts"]![1]!["playerId"] = 1; break;
            case "invalid-order": first["conyardOrder"] = 1; break;
            default: throw new ArgumentException(change);
        }
        var exception = Assert.Throws<MapValidationException>(() => MapDefinition.LoadFromJson(root.ToJsonString(), TestRules.Load()));
        Assert.Contains("fixture", exception.Message);
        Assert.Contains(field, exception.Message);
    }

    private static JsonNode Placement(string kind, string id, int x, int y) =>
        new JsonArray(new JsonObject { ["kind"] = kind, ["id"] = id, ["tile"] = new JsonArray(x, y) });

    [Fact]
    public void OpaqueBlocksSightAndMovementAndApplyDoesNotMutateExistingWorld()
    {
        var root = JsonNode.Parse(Valid)!;
        root["blocked"] = JsonNode.Parse("[{\"x\":12,\"y\":12,\"width\":1,\"height\":2}]");
        root["opaque"] = JsonNode.Parse("[{\"x\":14,\"y\":12,\"width\":1,\"height\":2}]");
        var rules = TestRules.Load();
        var map = MapDefinition.LoadFromJson(root.ToJsonString(), rules);
        var world = new SimWorld(rules, mapWidth: 32, mapHeight: 32);
        map.ApplyTo(world);
        Assert.True(world.Map.IsTerrainBlocked(new Int2(12,12)));
        Assert.False(world.Map.IsTerrainOpaque(new Int2(12,12)));
        Assert.True(world.Map.IsTerrainBlocked(new Int2(14,12)));
        Assert.True(world.Map.IsTerrainOpaque(new Int2(14,12)));
        Assert.Equal(50, world.Map.GetOre(new Int2(10,10)));
        var hash = world.ComputeStateHash();
        Assert.Throws<MapValidationException>(() => map.ApplyTo(world));
        Assert.Equal(hash, world.ComputeStateHash());
    }

    // Historical map captured independently from SkirmishMap.cs so its hash proof survives BB-D04's planned removal.
    private static void PopulateLegacy(SimWorld world)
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
