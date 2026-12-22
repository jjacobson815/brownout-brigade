using System.Text.Json;
using Rts.Core.Math;

namespace Rts.Core.Rules;

/// <summary>
/// Loads and strictly validates gameplay stats from data/rules.json.
/// </summary>
public sealed class RulesDatabase
{
    // Sanity limits that keep the integer math in range. Real stats are far below them.
    private const int MaxBuildTicks = 200_000;
    private const int MaxTurnRate = 100_000;
    private const int MaxMilli = 100_000;
    private const int MaxAircraftTurnRadiusMilli = 16_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public SimConfig Sim { get; }
    public OreConfig Ore { get; }
    public BaseConfig Base { get; }
    public MatchConfig Match { get; }
    public IReadOnlyList<string> ArmorTypes { get; }
    public IReadOnlyDictionary<string, WarheadDef> Warheads { get; }
    public IReadOnlyDictionary<string, BuildingDef> Buildings { get; }
    public IReadOnlyDictionary<string, UnitDef> Units { get; }
    public IReadOnlyList<string> BuildingIds { get; }
    public IReadOnlyList<string> UnitIds { get; }

    private RulesDatabase(
        SimConfig sim,
        OreConfig ore,
        BaseConfig baseConfig,
        MatchConfig match,
        string[] armorTypes,
        Dictionary<string, WarheadDef> warheads,
        Dictionary<string, BuildingDef> buildings,
        Dictionary<string, UnitDef> units)
    {
        Sim = sim;
        Ore = ore;
        Base = baseConfig;
        Match = match;
        ArmorTypes = armorTypes;
        Warheads = warheads;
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

        if (root.Base is null)
        {
            throw new RulesValidationException("Missing required 'base' section in rules.");
        }

        if (root.Match is null)
        {
            throw new RulesValidationException("Missing required 'match' section in rules.");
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
        var baseConfig = ValidateBase(root.Base);
        var match = ValidateMatch(root.Match);
        var armorTypes = ValidateArmorTypes(root.ArmorTypes);
        var warheads = ValidateWarheads(root.Warheads, armorTypes);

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
            buildings[id] = ValidateBuilding(id, dto, sim.MilliPerTile, armorTypes, warheads);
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
            units[id] = ValidateUnit(id, dto, armorTypes, warheads);
        }

        ValidateCrossReferences(buildings, units);

        return new RulesDatabase(sim, ore, baseConfig, match, armorTypes, warheads, buildings, units);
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
        if (dto.ExtraProducerSpeedBonusPct < 0 || dto.ExtraProducerSpeedBonusPct > 100)
        {
            throw new RulesValidationException(
                $"sim.extraProducerSpeedBonusPct must be in 0..100 (got {dto.ExtraProducerSpeedBonusPct}).");
        }
        if (dto.MaxProducerSpeedBonusPct < 0)
        {
            throw new RulesValidationException(
                $"sim.maxProducerSpeedBonusPct cannot be negative (got {dto.MaxProducerSpeedBonusPct}).");
        }

        return new SimConfig(
            dto.TickRateHz,
            dto.MilliPerTile,
            dto.StartingCredits,
            dto.LowPowerBuildSpeedPct,
            dto.BuildRadiusTiles,
            dto.ExtraProducerSpeedBonusPct,
            dto.MaxProducerSpeedBonusPct);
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

    private static BaseConfig ValidateBase(BaseDto dto)
    {
        if (dto.SellRefundPct < 0 || dto.SellRefundPct > 100)
        {
            throw new RulesValidationException($"base.sellRefundPct must be in 0..100 (got {dto.SellRefundPct}).");
        }
        if (dto.RepairCostPct < 0)
        {
            throw new RulesValidationException($"base.repairCostPct cannot be negative (got {dto.RepairCostPct}).");
        }
        if (dto.RepairHpPerTick <= 0)
        {
            throw new RulesValidationException($"base.repairHpPerTick must be positive (got {dto.RepairHpPerTick}).");
        }

        return new BaseConfig(dto.SellRefundPct, dto.RepairCostPct, dto.RepairHpPerTick);
    }

    private static MatchConfig ValidateMatch(MatchDto dto) => dto.DefeatCondition switch
    {
        "all_buildings" => new MatchConfig(DefeatCondition.AllBuildings),
        "all_buildings_and_units" => new MatchConfig(DefeatCondition.AllBuildingsAndUnits),
        _ => throw new RulesValidationException(
            $"match.defeatCondition must be 'all_buildings' or 'all_buildings_and_units' (got '{dto.DefeatCondition}').")
    };

    private static string[] ValidateArmorTypes(string[]? armorTypes)
    {
        if (armorTypes is null || armorTypes.Length == 0)
        {
            throw new RulesValidationException("Missing or empty 'armorTypes' section in rules.");
        }
        if (armorTypes.Any(string.IsNullOrWhiteSpace))
        {
            throw new RulesValidationException("armorTypes cannot contain an empty ID.");
        }
        if (armorTypes.Distinct(StringComparer.Ordinal).Count() != armorTypes.Length)
        {
            throw new RulesValidationException("armorTypes cannot contain duplicates.");
        }
        return armorTypes;
    }

    private static Dictionary<string, WarheadDef> ValidateWarheads(
        Dictionary<string, Dictionary<string, int>?>? dtos,
        string[] armorTypes)
    {
        if (dtos is null || dtos.Count == 0)
        {
            throw new RulesValidationException("Missing or empty 'warheads' section in rules.");
        }

        var warheads = new Dictionary<string, WarheadDef>(StringComparer.Ordinal);
        foreach (var (id, multipliers) in dtos)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new RulesValidationException("Warhead ID cannot be empty.");
            }
            if (multipliers is null)
            {
                throw new RulesValidationException($"Warhead '{id}' definition cannot be null.");
            }

            foreach (string armor in armorTypes)
            {
                if (!multipliers.ContainsKey(armor))
                {
                    throw new RulesValidationException($"Warhead '{id}' is missing a multiplier for armor type '{armor}'.");
                }
            }
            foreach (var (armor, pct) in multipliers)
            {
                if (!armorTypes.Contains(armor, StringComparer.Ordinal))
                {
                    throw new RulesValidationException($"Warhead '{id}' references unknown armor type '{armor}'.");
                }
                if (pct < 0)
                {
                    throw new RulesValidationException($"Warhead '{id}' multiplier for '{armor}' cannot be negative (got {pct}).");
                }
            }

            warheads[id] = new WarheadDef(id, multipliers);
        }
        return warheads;
    }

    private static string ValidateArmorType(string label, string? armorType, string[] armorTypes)
    {
        if (armorType is null || !armorTypes.Contains(armorType, StringComparer.Ordinal))
        {
            throw new RulesValidationException($"{label} armorType references unknown armor type '{armorType}'.");
        }
        return armorType;
    }

    /// <summary>
    /// Validates weapon stats shared by units and defensive buildings, and resolves the warhead (null when unarmed).
    /// </summary>
    private static WarheadDef? ValidateWeapon(
        string label,
        int attackRangeMilli,
        int attackDamage,
        int reloadTicks,
        string? warheadId,
        Dictionary<string, WarheadDef> warheads)
    {
        if (attackRangeMilli < 0)
        {
            throw new RulesValidationException($"{label} attackRangeMilli cannot be negative (got {attackRangeMilli}).");
        }
        if (attackDamage < 0)
        {
            throw new RulesValidationException($"{label} attackDamage cannot be negative (got {attackDamage}).");
        }
        if (reloadTicks < 0)
        {
            throw new RulesValidationException($"{label} reloadTicks cannot be negative (got {reloadTicks}).");
        }

        if (attackDamage == 0)
        {
            return warheadId is null
                ? null
                : throw new RulesValidationException($"{label} specifies a warhead but has no attackDamage.");
        }

        if (attackRangeMilli == 0)
        {
            throw new RulesValidationException($"{label} is armed, so attackRangeMilli must be positive.");
        }
        if (warheadId is null || !warheads.TryGetValue(warheadId, out var warhead))
        {
            throw new RulesValidationException($"{label} is armed but references unknown warhead '{warheadId}'.");
        }
        return warhead;
    }

    /// <summary>
    /// Parses what an armed unit or building can shoot at. Omitted means ground only.
    /// </summary>
    private static TargetLayers ValidateTargets(string label, string[]? targets, int attackDamage)
    {
        if (attackDamage == 0)
        {
            return targets is null
                ? TargetLayers.None
                : throw new RulesValidationException($"{label} specifies targets but has no attackDamage.");
        }
        if (targets is null)
        {
            return TargetLayers.Ground;
        }
        if (targets.Length == 0)
        {
            throw new RulesValidationException($"{label} targets cannot be empty.");
        }

        var layers = TargetLayers.None;
        foreach (string target in targets)
        {
            layers |= target switch
            {
                "ground" => TargetLayers.Ground,
                "air" => TargetLayers.Air,
                _ => throw new RulesValidationException($"{label} targets must be 'ground' or 'air' (got '{target}').")
            };
        }
        return layers;
    }

    private static MilliPos[] ValidatePads(string id, int[][]? pads, bool producesAircraft, Int2 footprint, int milliPerTile)
    {
        if (!producesAircraft)
        {
            return pads is null
                ? []
                : throw new RulesValidationException($"Building '{id}' has padsMilli but does not produce aircraft.");
        }
        if (pads is null || pads.Length == 0)
        {
            throw new RulesValidationException($"Building '{id}' produces aircraft, so it must list at least one pad in padsMilli.");
        }

        var parsed = new MilliPos[pads.Length];
        for (int i = 0; i < pads.Length; i++)
        {
            int[]? pad = pads[i];
            if (pad is null || pad.Length != 2 ||
                pad[0] < 0 || pad[0] >= footprint.X * milliPerTile ||
                pad[1] < 0 || pad[1] >= footprint.Y * milliPerTile)
            {
                throw new RulesValidationException($"Building '{id}' padsMilli[{i}] must be an [x, y] offset inside its footprint.");
            }
            parsed[i] = new MilliPos(pad[0], pad[1]);
        }
        return parsed;
    }

    private static AircraftDef? ValidateAircraft(string id, UnitDto dto)
    {
        bool isAircraft = dto.Category == UnitCategories.Aircraft;
        if (isAircraft != (dto.Aircraft is not null) || isAircraft != (dto.Bomb is not null))
        {
            throw new RulesValidationException(
                $"Unit '{id}' must have both an 'aircraft' and a 'bomb' section if its category is 'aircraft', and neither otherwise.");
        }
        if (dto.Aircraft is not { } a)
        {
            return null;
        }
        if (dto.AttackDamage > 0 || dto.CarryCapacity > 0 || dto.SpeedMilliPerTick <= 0)
        {
            throw new RulesValidationException(
                $"Unit '{id}' is an aircraft, so it needs a positive speedMilliPerTick and cannot have attackDamage or carryCapacity.");
        }

        RequireInRange($"Unit '{id}' aircraft.cruiseAltitudeMilli", a.CruiseAltitudeMilli, 1, MaxMilli);
        RequireInRange($"Unit '{id}' aircraft.climbMilliPerTick", a.ClimbMilliPerTick, 1, MaxMilli);
        RequireInRange($"Unit '{id}' aircraft.accelMilliPerTick", a.AccelMilliPerTick, 1, MaxMilli);
        RequireInRange($"Unit '{id}' aircraft.turnRate", a.TurnRate, 1, MaxTurnRate);
        if (Heading.TurnRadiusMilli(dto.SpeedMilliPerTick, a.TurnRate) > MaxAircraftTurnRadiusMilli)
        {
            throw new RulesValidationException(
                $"Unit '{id}' aircraft.turnRate {a.TurnRate} is too slow for speedMilliPerTick {dto.SpeedMilliPerTick}: " +
                $"it could not turn within {MaxAircraftTurnRadiusMilli} milli-tiles.");
        }
        RequirePositive($"Unit '{id}' aircraft.maxAmmo", a.MaxAmmo);
        RequirePositive($"Unit '{id}' aircraft.rearmTicksPerBomb", a.RearmTicksPerBomb);
        RequireNonNegative($"Unit '{id}' aircraft.takeoffIntervalTicks", a.TakeoffIntervalTicks);
        RequirePositive($"Unit '{id}' aircraft.maxHomelessTicks", a.MaxHomelessTicks);
        return new AircraftDef(
            a.CruiseAltitudeMilli,
            a.ClimbMilliPerTick,
            a.AccelMilliPerTick,
            a.TurnRate,
            a.MaxAmmo,
            a.RearmTicksPerBomb,
            a.TakeoffIntervalTicks,
            a.MaxHomelessTicks);
    }

    private static BombDef? ValidateBomb(string id, BombDto? b, Dictionary<string, WarheadDef> warheads)
    {
        if (b is null)
        {
            return null;
        }
        if (b.Warhead is null || !warheads.TryGetValue(b.Warhead, out var warhead))
        {
            throw new RulesValidationException($"Unit '{id}' bomb references unknown warhead '{b.Warhead}'.");
        }
        if (b.EdgeDamagePct < 0 || b.EdgeDamagePct > 100)
        {
            throw new RulesValidationException($"Unit '{id}' bomb.edgeDamagePct must be in 0..100 (got {b.EdgeDamagePct}).");
        }

        RequirePositive($"Unit '{id}' bomb.damage", b.Damage);
        RequirePositive($"Unit '{id}' bomb.blastRadiusMilli", b.BlastRadiusMilli);
        RequirePositive($"Unit '{id}' bomb.releaseIntervalTicks", b.ReleaseIntervalTicks);
        RequirePositive($"Unit '{id}' bomb.fallTicks", b.FallTicks);
        RequireNonNegative($"Unit '{id}' bomb.throwMilli", b.ThrowMilli);
        return new BombDef(
            b.Damage, warhead, b.BlastRadiusMilli, b.EdgeDamagePct, b.ReleaseIntervalTicks, b.FallTicks, b.ThrowMilli);
    }

    private static void RequireInRange(string label, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            throw new RulesValidationException($"{label} must be in {min}..{max} (got {value}).");
        }
    }

    private static void RequirePositive(string label, int value)
    {
        if (value <= 0)
        {
            throw new RulesValidationException($"{label} must be positive (got {value}).");
        }
    }

    private static void RequireNonNegative(string label, int value)
    {
        if (value < 0)
        {
            throw new RulesValidationException($"{label} cannot be negative (got {value}).");
        }
    }

    private static BuildingDef ValidateBuilding(
        string id,
        BuildingDto dto,
        int milliPerTile,
        string[] armorTypes,
        Dictionary<string, WarheadDef> warheads)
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
        if (dto.SightRangeTiles <= 0)
        {
            throw new RulesValidationException($"Building '{id}' sightRangeTiles must be positive (got {dto.SightRangeTiles}).");
        }
        if (dto.Footprint is null || dto.Footprint.Length != 2 || dto.Footprint[0] <= 0 || dto.Footprint[1] <= 0)
        {
            throw new RulesValidationException($"Building '{id}' footprint must be a 2-element array of positive integers.");
        }

        RequireInRange($"Building '{id}' buildTicks", dto.BuildTicks, 1, MaxBuildTicks);
        string armorType = ValidateArmorType($"Building '{id}'", dto.ArmorType, armorTypes);
        var warhead = ValidateWeapon(
            $"Building '{id}'", dto.AttackRangeMilli, dto.AttackDamage, dto.ReloadTicks, dto.Warhead, warheads);
        if (dto.RequiresPower && dto.AttackDamage == 0)
        {
            throw new RulesValidationException($"Building '{id}' sets requiresPower, which only applies to armed buildings.");
        }
        if (!string.IsNullOrWhiteSpace(dto.ProducesCategory) && !UnitCategories.IsKnown(dto.ProducesCategory))
        {
            throw new RulesValidationException($"Building '{id}' producesCategory '{dto.ProducesCategory}' is not a known unit category.");
        }
        string category = string.IsNullOrWhiteSpace(dto.Category) ? BuildingCategories.Base : dto.Category;
        if (!BuildingCategories.IsKnown(category))
        {
            throw new RulesValidationException($"Building '{id}' category '{category}' is not a known building category.");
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

        var footprint = new Int2(dto.Footprint[0], dto.Footprint[1]);
        bool producesAircraft = dto.ProducesCategory == UnitCategories.Aircraft;

        return new BuildingDef(
            id,
            dto.DisplayName,
            dto.Cost,
            dto.BuildTicks,
            dto.MaxHp,
            footprint,
            dto.Power,
            dto.ProvidesBuildRadius,
            string.IsNullOrWhiteSpace(dto.SpawnsUnitOnPlace) ? null : dto.SpawnsUnitOnPlace,
            dockOffset,
            string.IsNullOrWhiteSpace(dto.ProducesCategory) ? null : dto.ProducesCategory,
            rallyOffset,
            prereqs.ToArray(),
            armorType,
            dto.AttackRangeMilli,
            dto.AttackDamage,
            dto.ReloadTicks,
            warhead,
            dto.RequiresPower,
            category,
            dto.SightRangeTiles,
            ValidateTargets($"Building '{id}'", dto.Targets, dto.AttackDamage),
            ValidatePads(id, dto.PadsMilli, producesAircraft, footprint, milliPerTile));
    }

    private static UnitDef ValidateUnit(
        string id,
        UnitDto dto,
        string[] armorTypes,
        Dictionary<string, WarheadDef> warheads)
    {
        if (string.IsNullOrWhiteSpace(dto.DisplayName))
        {
            throw new RulesValidationException($"Unit '{id}' must specify a non-empty displayName.");
        }
        if (string.IsNullOrWhiteSpace(dto.Category))
        {
            throw new RulesValidationException($"Unit '{id}' must specify a non-empty category.");
        }
        if (!UnitCategories.IsKnown(dto.Category))
        {
            throw new RulesValidationException($"Unit '{id}' category '{dto.Category}' is not a known unit category.");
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
        if (dto.SightRangeTiles <= 0)
        {
            throw new RulesValidationException($"Unit '{id}' sightRangeTiles must be positive (got {dto.SightRangeTiles}).");
        }
        if (dto.CarryCapacity < 0)
        {
            throw new RulesValidationException($"Unit '{id}' carryCapacity cannot be negative (got {dto.CarryCapacity}).");
        }
        if (dto.UnloadTicks < 0)
        {
            throw new RulesValidationException($"Unit '{id}' unloadTicks cannot be negative (got {dto.UnloadTicks}).");
        }
        string armorType = ValidateArmorType($"Unit '{id}'", dto.ArmorType, armorTypes);
        var warhead = ValidateWeapon(
            $"Unit '{id}'", dto.AttackRangeMilli, dto.AttackDamage, dto.ReloadTicks, dto.Warhead, warheads);
        RequireInRange($"Unit '{id}' buildTicks", dto.BuildTicks, 1, MaxBuildTicks);
        RequireInRange($"Unit '{id}' speedMilliPerTick", dto.SpeedMilliPerTick, 0, MaxMilli);
        RequireInRange($"Unit '{id}' turretTurnRate", IntMath.Max(0, dto.TurretTurnRate), 0, MaxTurnRate);
        if (dto.TurretTurnRate < 0 || (dto.TurretTurnRate > 0 && dto.AttackDamage == 0))
        {
            throw new RulesValidationException($"Unit '{id}' turretTurnRate cannot be negative and only applies to armed units.");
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
            prereqs.ToArray(),
            armorType,
            warhead,
            dto.SightRangeTiles,
            ValidateTargets($"Unit '{id}'", dto.Targets, dto.AttackDamage),
            dto.TurretTurnRate,
            ValidateAircraft(id, dto),
            ValidateBomb(id, dto.Bomb, warheads));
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
        public BaseDto? Base { get; set; }
        public MatchDto? Match { get; set; }
        public string[]? ArmorTypes { get; set; }
        public Dictionary<string, Dictionary<string, int>?>? Warheads { get; set; }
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
        public int ExtraProducerSpeedBonusPct { get; set; }
        public int MaxProducerSpeedBonusPct { get; set; }
    }

    private sealed class OreDto
    {
        public int MaxAmountPerTile { get; set; }
        public int CreditsPerUnit { get; set; }
        public int HarvestRatePerTick { get; set; }
    }

    private sealed class BaseDto
    {
        public int SellRefundPct { get; set; }
        public int RepairCostPct { get; set; }
        public int RepairHpPerTick { get; set; }
    }

    private sealed class MatchDto
    {
        public string? DefeatCondition { get; set; }
    }

    private sealed class BuildingDto
    {
        public string DisplayName { get; set; } = string.Empty;
        public int Cost { get; set; }
        public int BuildTicks { get; set; }
        public int MaxHp { get; set; }
        public int[]? Footprint { get; set; }
        public int Power { get; set; }
        public int SightRangeTiles { get; set; }
        public bool ProvidesBuildRadius { get; set; }
        public string? SpawnsUnitOnPlace { get; set; }
        public int[]? DockOffset { get; set; }
        public string? ProducesCategory { get; set; }
        public int[]? RallyOffset { get; set; }
        public string? ArmorType { get; set; }
        public int AttackRangeMilli { get; set; }
        public int AttackDamage { get; set; }
        public int ReloadTicks { get; set; }
        public string? Warhead { get; set; }
        public bool RequiresPower { get; set; }
        public string[]? Targets { get; set; }
        public int[][]? PadsMilli { get; set; }
        public string? Category { get; set; }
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
        public int SightRangeTiles { get; set; }
        public string? ArmorType { get; set; }
        public string? Warhead { get; set; }
        public int CarryCapacity { get; set; }
        public int UnloadTicks { get; set; }
        public int AttackRangeMilli { get; set; }
        public int AttackDamage { get; set; }
        public int ReloadTicks { get; set; }
        public string[]? Targets { get; set; }
        public int TurretTurnRate { get; set; }
        public AircraftDto? Aircraft { get; set; }
        public BombDto? Bomb { get; set; }
        public string[]? Prerequisites { get; set; }
    }

    private sealed class AircraftDto
    {
        public int CruiseAltitudeMilli { get; set; }
        public int ClimbMilliPerTick { get; set; }
        public int AccelMilliPerTick { get; set; }
        public int TurnRate { get; set; }
        public int MaxAmmo { get; set; }
        public int RearmTicksPerBomb { get; set; }
        public int TakeoffIntervalTicks { get; set; }
        public int MaxHomelessTicks { get; set; }
    }

    private sealed class BombDto
    {
        public int Damage { get; set; }
        public string? Warhead { get; set; }
        public int BlastRadiusMilli { get; set; }
        public int EdgeDamagePct { get; set; }
        public int ReleaseIntervalTicks { get; set; }
        public int FallTicks { get; set; }
        public int ThrowMilli { get; set; }
    }
}
