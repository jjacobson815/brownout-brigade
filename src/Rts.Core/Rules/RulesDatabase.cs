using System.Text.Json;
using Rts.Core.Math;

namespace Rts.Core.Rules;

/// <summary>
/// Loads and strictly validates gameplay stats from data/rules.json.
/// </summary>
public sealed class RulesDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public SimConfig Sim { get; }
    public OreConfig Ore { get; }
    public IReadOnlyDictionary<string, BuildingDef> Buildings { get; }
    public IReadOnlyDictionary<string, UnitDef> Units { get; }
    public IReadOnlyList<string> BuildingIds { get; }
    public IReadOnlyList<string> UnitIds { get; }

    private RulesDatabase(
        SimConfig sim,
        OreConfig ore,
        Dictionary<string, BuildingDef> buildings,
        Dictionary<string, UnitDef> units)
    {
        Sim = sim;
        Ore = ore;
        Buildings = buildings;
        Units = units;
        BuildingIds = buildings.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        UnitIds = units.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }

    public static RulesDatabase LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new RulesValidationException("Rules file path cannot be empty.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Rules file not found at '{path}'.", path);
        }

        string json = File.ReadAllText(path);
        return LoadFromJson(json);
    }

    public static RulesDatabase LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new RulesValidationException("Rules JSON content cannot be empty.");
        }

        RootDto? root;
        try
        {
            root = JsonSerializer.Deserialize<RootDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new RulesValidationException($"Invalid JSON syntax in rules: {ex.Message}", ex);
        }

        if (root is null)
        {
            throw new RulesValidationException("Rules JSON deserialized to null.");
        }

        if (root.Sim is null)
        {
            throw new RulesValidationException("Missing required 'sim' section in rules.");
        }

        if (root.Ore is null)
        {
            throw new RulesValidationException("Missing required 'ore' section in rules.");
        }

        if (root.Buildings is null || root.Buildings.Count == 0)
        {
            throw new RulesValidationException("Missing or empty 'buildings' section in rules.");
        }

        if (root.Units is null || root.Units.Count == 0)
        {
            throw new RulesValidationException("Missing or empty 'units' section in rules.");
        }

        var sim = ValidateSim(root.Sim);
        var ore = ValidateOre(root.Ore);

        var buildings = new Dictionary<string, BuildingDef>(StringComparer.Ordinal);
        foreach (var (id, dto) in root.Buildings)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new RulesValidationException("Building ID cannot be empty.");
            }
            if (dto is null)
            {
                throw new RulesValidationException($"Building '{id}' definition cannot be null.");
            }
            buildings[id] = ValidateBuilding(id, dto);
        }

        var units = new Dictionary<string, UnitDef>(StringComparer.Ordinal);
        foreach (var (id, dto) in root.Units)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new RulesValidationException("Unit ID cannot be empty.");
            }
            if (dto is null)
            {
                throw new RulesValidationException($"Unit '{id}' definition cannot be null.");
            }
            units[id] = ValidateUnit(id, dto);
        }

        ValidateCrossReferences(buildings, units);

        return new RulesDatabase(sim, ore, buildings, units);
    }

    public BuildingDef GetBuilding(string id)
    {
        if (!Buildings.TryGetValue(id, out var def))
        {
            throw new KeyNotFoundException($"Unknown building definition '{id}'.");
        }
        return def;
    }

    public UnitDef GetUnit(string id)
    {
        if (!Units.TryGetValue(id, out var def))
        {
            throw new KeyNotFoundException($"Unknown unit definition '{id}'.");
        }
        return def;
    }

    public bool TryGetBuilding(string id, out BuildingDef? def) => Buildings.TryGetValue(id, out def);

    public bool TryGetUnit(string id, out UnitDef? def) => Units.TryGetValue(id, out def);

    private static SimConfig ValidateSim(SimDto dto)
    {
        if (dto.TickRateHz <= 0)
        {
            throw new RulesValidationException($"sim.tickRateHz must be positive (got {dto.TickRateHz}).");
        }
        if (dto.MilliPerTile <= 0)
        {
            throw new RulesValidationException($"sim.milliPerTile must be positive (got {dto.MilliPerTile}).");
        }
        if (dto.StartingCredits < 0)
        {
            throw new RulesValidationException($"sim.startingCredits cannot be negative (got {dto.StartingCredits}).");
        }
        if (dto.LowPowerBuildSpeedPct <= 0 || dto.LowPowerBuildSpeedPct > 100)
        {
            throw new RulesValidationException($"sim.lowPowerBuildSpeedPct must be in 1..100 (got {dto.LowPowerBuildSpeedPct}).");
        }
        if (dto.BuildRadiusTiles <= 0)
        {
            throw new RulesValidationException($"sim.buildRadiusTiles must be positive (got {dto.BuildRadiusTiles}).");
        }

        return new SimConfig(
            dto.TickRateHz,
            dto.MilliPerTile,
            dto.StartingCredits,
            dto.LowPowerBuildSpeedPct,
            dto.BuildRadiusTiles);
    }

    private static OreConfig ValidateOre(OreDto dto)
    {
        if (dto.MaxAmountPerTile <= 0)
        {
            throw new RulesValidationException($"ore.maxAmountPerTile must be positive (got {dto.MaxAmountPerTile}).");
        }
        if (dto.CreditsPerUnit < 0)
        {
            throw new RulesValidationException($"ore.creditsPerUnit cannot be negative (got {dto.CreditsPerUnit}).");
        }
        if (dto.HarvestRatePerTick <= 0)
        {
            throw new RulesValidationException($"ore.harvestRatePerTick must be positive (got {dto.HarvestRatePerTick}).");
        }

        return new OreConfig(
            dto.MaxAmountPerTile,
            dto.CreditsPerUnit,
            dto.HarvestRatePerTick);
    }

    private static BuildingDef ValidateBuilding(string id, BuildingDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.DisplayName))
        {
            throw new RulesValidationException($"Building '{id}' must specify a non-empty displayName.");
        }
        if (dto.Cost < 0)
        {
            throw new RulesValidationException($"Building '{id}' cost cannot be negative (got {dto.Cost}).");
        }
        if (dto.BuildTicks <= 0)
        {
            throw new RulesValidationException($"Building '{id}' buildTicks must be positive (got {dto.BuildTicks}).");
        }
        if (dto.MaxHp <= 0)
        {
            throw new RulesValidationException($"Building '{id}' maxHp must be positive (got {dto.MaxHp}).");
        }
        if (dto.Footprint is null || dto.Footprint.Length != 2 || dto.Footprint[0] <= 0 || dto.Footprint[1] <= 0)
        {
            throw new RulesValidationException($"Building '{id}' footprint must be a 2-element array of positive integers.");
        }

        Int2? dockOffset = ParseOptionalOffset(dto.DockOffset, $"Building '{id}' dockOffset");
        Int2? rallyOffset = ParseOptionalOffset(dto.RallyOffset, $"Building '{id}' rallyOffset");

        var prereqs = dto.Prerequisites ?? [];
        foreach (var p in prereqs)
        {
            if (string.IsNullOrWhiteSpace(p))
            {
                throw new RulesValidationException($"Building '{id}' contains an empty prerequisite ID.");
            }
        }

        return new BuildingDef(
            id,
            dto.DisplayName,
            dto.Cost,
            dto.BuildTicks,
            dto.MaxHp,
            new Int2(dto.Footprint[0], dto.Footprint[1]),
            dto.Power,
            dto.ProvidesBuildRadius,
            string.IsNullOrWhiteSpace(dto.SpawnsUnitOnPlace) ? null : dto.SpawnsUnitOnPlace,
            dockOffset,
            string.IsNullOrWhiteSpace(dto.ProducesCategory) ? null : dto.ProducesCategory,
            rallyOffset,
            prereqs.ToArray());
    }

    private static UnitDef ValidateUnit(string id, UnitDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.DisplayName))
        {
            throw new RulesValidationException($"Unit '{id}' must specify a non-empty displayName.");
        }
        if (string.IsNullOrWhiteSpace(dto.Category))
        {
            throw new RulesValidationException($"Unit '{id}' must specify a non-empty category.");
        }
        if (dto.Cost < 0)
        {
            throw new RulesValidationException($"Unit '{id}' cost cannot be negative (got {dto.Cost}).");
        }
        if (dto.BuildTicks <= 0)
        {
            throw new RulesValidationException($"Unit '{id}' buildTicks must be positive (got {dto.BuildTicks}).");
        }
        if (dto.MaxHp <= 0)
        {
            throw new RulesValidationException($"Unit '{id}' maxHp must be positive (got {dto.MaxHp}).");
        }
        if (dto.SpeedMilliPerTick < 0)
        {
            throw new RulesValidationException($"Unit '{id}' speedMilliPerTick cannot be negative (got {dto.SpeedMilliPerTick}).");
        }
        if (dto.RadiusMilli <= 0)
        {
            throw new RulesValidationException($"Unit '{id}' radiusMilli must be positive (got {dto.RadiusMilli}).");
        }
        if (dto.CarryCapacity < 0)
        {
            throw new RulesValidationException($"Unit '{id}' carryCapacity cannot be negative (got {dto.CarryCapacity}).");
        }
        if (dto.UnloadTicks < 0)
        {
            throw new RulesValidationException($"Unit '{id}' unloadTicks cannot be negative (got {dto.UnloadTicks}).");
        }
        if (dto.AttackRangeMilli < 0)
        {
            throw new RulesValidationException($"Unit '{id}' attackRangeMilli cannot be negative (got {dto.AttackRangeMilli}).");
        }
        if (dto.AttackDamage < 0)
        {
            throw new RulesValidationException($"Unit '{id}' attackDamage cannot be negative (got {dto.AttackDamage}).");
        }
        if (dto.ReloadTicks < 0)
        {
            throw new RulesValidationException($"Unit '{id}' reloadTicks cannot be negative (got {dto.ReloadTicks}).");
        }

        var prereqs = dto.Prerequisites ?? [];
        foreach (var p in prereqs)
        {
            if (string.IsNullOrWhiteSpace(p))
            {
                throw new RulesValidationException($"Unit '{id}' contains an empty prerequisite ID.");
            }
        }

        return new UnitDef(
            id,
            dto.DisplayName,
            dto.Category,
            dto.Cost,
            dto.BuildTicks,
            dto.MaxHp,
            dto.SpeedMilliPerTick,
            dto.RadiusMilli,
            dto.CarryCapacity,
            dto.UnloadTicks,
            dto.AttackRangeMilli,
            dto.AttackDamage,
            dto.ReloadTicks,
            prereqs.ToArray());
    }

    private static Int2? ParseOptionalOffset(int[]? values, string label)
    {
        if (values is null)
        {
            return null;
        }
        if (values.Length != 2)
        {
            throw new RulesValidationException($"{label} must be a 2-element integer array.");
        }
        return new Int2(values[0], values[1]);
    }

    private static void ValidateCrossReferences(
        Dictionary<string, BuildingDef> buildings,
        Dictionary<string, UnitDef> units)
    {
        foreach (var building in buildings.Values)
        {
            foreach (var prereq in building.Prerequisites)
            {
                if (!buildings.ContainsKey(prereq))
                {
                    throw new RulesValidationException(
                        $"Building '{building.Id}' references unknown prerequisite '{prereq}'.");
                }
            }

            if (building.SpawnsUnitOnPlace is not null && !units.ContainsKey(building.SpawnsUnitOnPlace))
            {
                throw new RulesValidationException(
                    $"Building '{building.Id}' spawnsUnitOnPlace references unknown unit '{building.SpawnsUnitOnPlace}'.");
            }
        }

        foreach (var unit in units.Values)
        {
            foreach (var prereq in unit.Prerequisites)
            {
                if (!buildings.ContainsKey(prereq))
                {
                    throw new RulesValidationException(
                        $"Unit '{unit.Id}' references unknown prerequisite '{prereq}'.");
                }
            }
        }
    }

    private sealed class RootDto
    {
        public SimDto? Sim { get; set; }
        public OreDto? Ore { get; set; }
        public Dictionary<string, BuildingDto?>? Buildings { get; set; }
        public Dictionary<string, UnitDto?>? Units { get; set; }
    }

    private sealed class SimDto
    {
        public int TickRateHz { get; set; }
        public int MilliPerTile { get; set; }
        public int StartingCredits { get; set; }
        public int LowPowerBuildSpeedPct { get; set; }
        public int BuildRadiusTiles { get; set; }
    }

    private sealed class OreDto
    {
        public int MaxAmountPerTile { get; set; }
        public int CreditsPerUnit { get; set; }
        public int HarvestRatePerTick { get; set; }
    }

    private sealed class BuildingDto
    {
        public string DisplayName { get; set; } = string.Empty;
        public int Cost { get; set; }
        public int BuildTicks { get; set; }
        public int MaxHp { get; set; }
        public int[]? Footprint { get; set; }
        public int Power { get; set; }
        public bool ProvidesBuildRadius { get; set; }
        public string? SpawnsUnitOnPlace { get; set; }
        public int[]? DockOffset { get; set; }
        public string? ProducesCategory { get; set; }
        public int[]? RallyOffset { get; set; }
        public string[]? Prerequisites { get; set; }
    }

    private sealed class UnitDto
    {
        public string DisplayName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public int Cost { get; set; }
        public int BuildTicks { get; set; }
        public int MaxHp { get; set; }
        public int SpeedMilliPerTick { get; set; }
        public int RadiusMilli { get; set; }
        public int CarryCapacity { get; set; }
        public int UnloadTicks { get; set; }
        public int AttackRangeMilli { get; set; }
        public int AttackDamage { get; set; }
        public int ReloadTicks { get; set; }
        public string[]? Prerequisites { get; set; }
    }
}
