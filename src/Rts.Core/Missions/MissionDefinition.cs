using System.Text.Json;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.Core.Missions;

public enum MissionConditionKind
{
    TimeReached = 0,
    BuildingBuilt = 1,
    UnitsLeft = 2,
    BuildingDestroyed = 3,
    UnitsInArea = 4,
    LowPower = 5,
    BuildingsLeft = 6
}

public enum MissionActionKind
{
    SpawnWave = 0,
    GrantCredits = 1
}

/// <summary>
/// Plain-data condition evaluated by the simulation using integer arithmetic only.
/// </summary>
public sealed record MissionCondition(
    MissionConditionKind Kind,
    int AtTick = 0,
    int PlayerId = 0,
    string? DefId = null,
    int Count = 0,
    int? MinCount = null,
    int? MaxCount = null,
    bool RequireAlive = false,
    bool ExcludeHarvesters = false,
    string? BuildingTag = null,
    Int2? AreaMin = null,
    Int2? AreaMax = null,
    int MinDurationTicks = 1);

public sealed record MissionGoalDefinition(
    string Id,
    string Description,
    MissionGoalRole Role,
    MissionCondition Condition,
    bool ShowProgress = true);

public sealed record MissionWaveUnit(string DefId, int Count);

public sealed record MissionTriggerAction(
    MissionActionKind Kind,
    int PlayerId,
    Int2? SpawnTile = null,
    Int2? AttackMoveTile = null,
    IReadOnlyList<MissionWaveUnit>? Units = null,
    int CreditsAmount = 0);

public sealed record MissionTriggerDefinition(
    string Id,
    MissionCondition Condition,
    IReadOnlyList<MissionTriggerAction> Actions);

public sealed record MissionPlacement(
    bool IsBuilding,
    int PlayerId,
    string DefId,
    Int2 Tile,
    string? Tag = null,
    bool SpawnAttachedUnit = true);

public sealed record MissionBuildingTagRule(
    int PlayerId,
    string DefId,
    string Tag,
    int OccurrenceIndex = 0);

public sealed class MissionValidationException : Exception
{
    public MissionValidationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Validated, immutable, integer-only mission definition loaded from a JSON file in data/missions.
/// </summary>
public sealed class MissionDefinition
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string Id { get; }
    public int Order { get; }
    public string Name { get; }
    public string Summary { get; }
    public string Briefing { get; }
    public string Hint { get; }
    public string MapId { get; }
    public string Difficulty { get; }
    public bool EnemyAiEnabled { get; }
    public bool UseStandardMatchEnd { get; }
    private readonly SortedSet<int> _players = [];

    /// <summary>Every player named anywhere in the mission, including in goals and delayed actions.</summary>
    public IReadOnlyCollection<int> PlayerIds => _players;

    public IReadOnlyList<int> ClearStartsForPlayers { get; }
    public IReadOnlyDictionary<int, int> StartingCredits { get; }
    public IReadOnlyList<MissionBuildingTagRule> TagExistingBuildings { get; }
    public IReadOnlyList<MissionPlacement> InitialPlacements { get; }
    public IReadOnlyList<MissionGoalDefinition> Goals { get; }
    public IReadOnlyList<MissionTriggerDefinition> Triggers { get; }

    private MissionDefinition(RootDto root, string source, RulesDatabase rules, MapDefinition? map)
    {
        Id = RequireText(root.Id, source, "id");
        Order = root.Order;
        Name = RequireText(root.Name, Id, "name");
        Summary = RequireText(root.Summary, Id, "summary");
        Briefing = string.IsNullOrWhiteSpace(root.Briefing) ? Summary : root.Briefing.Trim();
        Hint = string.IsNullOrWhiteSpace(root.Hint) ? string.Empty : root.Hint.Trim();
        MapId = RequireText(root.MapId, Id, "mapId");
        Difficulty = string.IsNullOrWhiteSpace(root.Difficulty) ? "normal" : root.Difficulty.Trim();
        EnemyAiEnabled = root.EnemyAiEnabled;
        UseStandardMatchEnd = root.UseStandardMatchEnd;

        var clearPlayers = new List<int>();
        var clearSet = new HashSet<int>();
        foreach (int pid in root.ClearStartsForPlayers ?? [])
        {
            RequirePlayer(pid, "clearStartsForPlayers", map);
            if (clearSet.Add(pid)) clearPlayers.Add(pid);
        }
        ClearStartsForPlayers = clearPlayers.AsReadOnly();

        var credits = new Dictionary<int, int>();
        if (root.StartingCredits is not null)
        {
            foreach (var kv in root.StartingCredits)
            {
                if (!int.TryParse(kv.Key, out int pid))
                    throw Error($"startingCredits.{kv.Key}", "player ID key must be a positive integer");
                RequirePlayer(pid, $"startingCredits.{kv.Key}", map);
                if (kv.Value < 0)
                    throw Error($"startingCredits.{kv.Key}", "credits cannot be negative");
                credits[pid] = kv.Value;
            }
        }
        StartingCredits = credits;

        var knownTags = new HashSet<string>(StringComparer.Ordinal);

        var tagRules = new List<MissionBuildingTagRule>();
        if (root.TagExistingBuildings is not null)
        {
            for (int i = 0; i < root.TagExistingBuildings.Length; i++)
            {
                string f = $"tagExistingBuildings[{i}]";
                var dto = root.TagExistingBuildings[i] ?? throw Error(f, "cannot be null");
                RequirePlayer(dto.PlayerId, f + ".playerId", map);
                string defId = RequireText(dto.DefId, Id, f + ".defId");
                if (!rules.TryGetBuilding(defId, out _))
                    throw Error(f + ".defId", $"unknown building '{defId}'");
                string tag = RequireText(dto.Tag, Id, f + ".tag");
                if (!knownTags.Add(tag))
                    throw Error(f + ".tag", $"duplicate building tag '{tag}'");
                if (dto.OccurrenceIndex < 0)
                    throw Error(f + ".occurrenceIndex", "cannot be negative");
                tagRules.Add(new MissionBuildingTagRule(dto.PlayerId, defId, tag, dto.OccurrenceIndex));
            }
        }
        TagExistingBuildings = tagRules.AsReadOnly();

        var placements = new List<MissionPlacement>();
        if (root.InitialPlacements is not null)
        {
            for (int i = 0; i < root.InitialPlacements.Length; i++)
            {
                string f = $"initialPlacements[{i}]";
                var dto = root.InitialPlacements[i] ?? throw Error(f, "cannot be null");
                bool isBuilding = dto.Kind switch
                {
                    "building" => true,
                    "unit" => false,
                    _ => throw Error(f + ".kind", "must be 'building' or 'unit'")
                };
                RequirePlayer(dto.PlayerId, f + ".playerId", map);
                string defId = RequireText(dto.DefId, Id, f + ".defId");
                if (isBuilding)
                {
                    if (!rules.TryGetBuilding(defId, out _))
                        throw Error(f + ".defId", $"unknown building '{defId}'");
                }
                else
                {
                    if (!rules.TryGetUnit(defId, out _))
                        throw Error(f + ".defId", $"unknown unit '{defId}'");
                }

                Int2 tile = ReadTile(dto.Tile, f + ".tile", map);
                string? tag = string.IsNullOrWhiteSpace(dto.Tag) ? null : dto.Tag.Trim();
                if (tag is not null)
                {
                    if (!isBuilding) throw Error(f + ".tag", "tags are only supported on buildings");
                    if (!knownTags.Add(tag)) throw Error(f + ".tag", $"duplicate building tag '{tag}'");
                }

                placements.Add(new MissionPlacement(isBuilding, dto.PlayerId, defId, tile, tag, dto.SpawnAttachedUnit ?? true));
            }
        }
        InitialPlacements = placements.AsReadOnly();

        if (root.Goals is null || root.Goals.Length == 0)
            throw Error("goals", "at least one goal is required");

        var goals = new List<MissionGoalDefinition>(root.Goals.Length);
        var goalIds = new HashSet<string>(StringComparer.Ordinal);
        bool hasWinGoal = false;
        for (int i = 0; i < root.Goals.Length; i++)
        {
            string f = $"goals[{i}]";
            var dto = root.Goals[i] ?? throw Error(f, "cannot be null");
            string gid = RequireText(dto.Id, Id, f + ".id");
            if (!goalIds.Add(gid)) throw Error(f + ".id", $"duplicate goal id '{gid}'");
            string desc = RequireText(dto.Description, Id, f + ".description");
            MissionGoalRole role = dto.Role switch
            {
                "win" => MissionGoalRole.Win,
                "fail" => MissionGoalRole.Fail,
                _ => throw Error(f + ".role", "must be 'win' or 'fail'")
            };
            if (role == MissionGoalRole.Win) hasWinGoal = true;
            var cond = ReadCondition(dto.Condition ?? throw Error(f + ".condition", "is required"), f + ".condition", rules, knownTags, map);
            goals.Add(new MissionGoalDefinition(gid, desc, role, cond, dto.ShowProgress ?? true));
        }
        if (!hasWinGoal) throw Error("goals", "at least one 'win' goal is required");
        Goals = goals.AsReadOnly();

        var triggers = new List<MissionTriggerDefinition>();
        var triggerIds = new HashSet<string>(StringComparer.Ordinal);
        if (root.Triggers is not null)
        {
            for (int i = 0; i < root.Triggers.Length; i++)
            {
                string f = $"triggers[{i}]";
                var dto = root.Triggers[i] ?? throw Error(f, "cannot be null");
                string tid = RequireText(dto.Id, Id, f + ".id");
                if (!triggerIds.Add(tid)) throw Error(f + ".id", $"duplicate trigger id '{tid}'");
                var cond = ReadCondition(dto.Condition ?? throw Error(f + ".condition", "is required"), f + ".condition", rules, knownTags, map);
                if (dto.Actions is null || dto.Actions.Length == 0)
                    throw Error(f + ".actions", "at least one action is required");

                var actions = new List<MissionTriggerAction>(dto.Actions.Length);
                for (int a = 0; a < dto.Actions.Length; a++)
                {
                    string af = $"{f}.actions[{a}]";
                    var aDto = dto.Actions[a] ?? throw Error(af, "cannot be null");
                    actions.Add(ReadAction(aDto, af, rules, map));
                }
                triggers.Add(new MissionTriggerDefinition(tid, cond, actions.AsReadOnly()));
            }
        }
        Triggers = triggers.AsReadOnly();

        if (map is not null && !string.Equals(map.Id, MapId, StringComparison.Ordinal))
        {
            throw Error("mapId", $"mission references map '{MapId}' but was validated against '{map.Id}'");
        }
    }

    public static MissionDefinition LoadFromFile(string path, RulesDatabase rules, MapDefinition? map = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(path)) throw new MissionValidationException("Mission file 'path' cannot be empty.");
        if (!File.Exists(path)) throw new FileNotFoundException($"Mission file not found: '{path}'.", path);
        return LoadFromJson(File.ReadAllText(path), rules, map, Path.GetFileName(path));
    }

    public static MissionDefinition LoadFromJson(string json, RulesDatabase rules, MapDefinition? map = null, string source = "inline")
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(json)) throw new MissionValidationException($"Mission '{source}' cannot be empty.");
        RootDto root;
        try
        {
            root = JsonSerializer.Deserialize<RootDto>(json, JsonOptions)
                ?? throw new MissionValidationException($"Mission '{source}' root cannot be null.");
        }
        catch (JsonException ex)
        {
            throw new MissionValidationException($"Mission '{source}' invalid JSON field '{ex.Path}': {ex.Message}", ex);
        }
        return new MissionDefinition(root, source, rules, map);
    }

    private MissionCondition ReadCondition(ConditionDto dto, string field, RulesDatabase rules, HashSet<string> knownTags, MapDefinition? map)
    {
        MissionConditionKind kind = dto.Type switch
        {
            "time_reached" => MissionConditionKind.TimeReached,
            "building_built" => MissionConditionKind.BuildingBuilt,
            "units_left" => MissionConditionKind.UnitsLeft,
            "building_destroyed" => MissionConditionKind.BuildingDestroyed,
            "units_in_area" => MissionConditionKind.UnitsInArea,
            "low_power" => MissionConditionKind.LowPower,
            "buildings_left" => MissionConditionKind.BuildingsLeft,
            _ => throw Error(field + ".type", "must be 'time_reached', 'building_built', 'units_left', 'building_destroyed', 'units_in_area', 'low_power', or 'buildings_left'")
        };

        switch (kind)
        {
            case MissionConditionKind.TimeReached:
                if (dto.AtTick is null || dto.AtTick < 0)
                    throw Error(field + ".atTick", "must be a non-negative integer");
                return new MissionCondition(kind, AtTick: dto.AtTick.Value);

            case MissionConditionKind.BuildingBuilt:
                int owner = RequirePlayer(dto.PlayerId ?? 0, field + ".playerId", map);
                string bDef = RequireText(dto.DefId, Id, field + ".defId");
                if (!rules.TryGetBuilding(bDef, out _))
                    throw Error(field + ".defId", $"unknown building '{bDef}'");
                int bCount = dto.Count ?? 1;
                if (bCount <= 0) throw Error(field + ".count", "must be positive");
                return new MissionCondition(kind, PlayerId: owner, DefId: bDef, Count: bCount, RequireAlive: dto.RequireAlive ?? false);

            case MissionConditionKind.UnitsLeft:
                int unitOwner = RequirePlayer(dto.PlayerId ?? 0, field + ".playerId", map);
                string? uDef = string.IsNullOrWhiteSpace(dto.DefId) ? null : dto.DefId.Trim();
                if (uDef is not null && !rules.TryGetUnit(uDef, out _))
                    throw Error(field + ".defId", $"unknown unit '{uDef}'");
                if (dto.MinCount is null && dto.MaxCount is null)
                    throw Error(field, "units_left requires 'minCount' and/or 'maxCount'");
                if (dto.MinCount is < 0) throw Error(field + ".minCount", "cannot be negative");
                if (dto.MaxCount is < 0) throw Error(field + ".maxCount", "cannot be negative");
                if (dto.MinCount is not null && dto.MaxCount is not null && dto.MinCount > dto.MaxCount)
                    throw Error(field, "minCount cannot exceed maxCount");
                return new MissionCondition(
                    kind,
                    PlayerId: unitOwner,
                    DefId: uDef,
                    MinCount: dto.MinCount,
                    MaxCount: dto.MaxCount,
                    ExcludeHarvesters: dto.ExcludeHarvesters ?? false);

            case MissionConditionKind.BuildingDestroyed:
                string tag = RequireText(dto.BuildingTag, Id, field + ".buildingTag");
                if (!knownTags.Contains(tag))
                    throw Error(field + ".buildingTag", $"unknown building tag '{tag}'");
                return new MissionCondition(kind, BuildingTag: tag);

            case MissionConditionKind.UnitsInArea:
                if (dto.PlayerId is null || dto.PlayerId <= 0)
                    throw Error(field + ".playerId", "must be positive");
                string? areaDef = string.IsNullOrWhiteSpace(dto.DefId) ? null : dto.DefId.Trim();
                if (areaDef is not null && !rules.TryGetUnit(areaDef, out _))
                    throw Error(field + ".defId", $"unknown unit '{areaDef}'");
                int areaCount = dto.Count ?? 1;
                if (areaCount <= 0) throw Error(field + ".count", "must be positive");
                Int2 areaMin = ReadTile(dto.AreaMin, field + ".areaMin", map);
                Int2 areaMax = ReadTile(dto.AreaMax, field + ".areaMax", map);
                if (areaMin.X > areaMax.X || areaMin.Y > areaMax.Y)
                    throw Error(field, $"areaMin {areaMin} cannot exceed areaMax {areaMax}");
                return new MissionCondition(
                    kind,
                    PlayerId: dto.PlayerId.Value,
                    DefId: areaDef,
                    Count: areaCount,
                    ExcludeHarvesters: dto.ExcludeHarvesters ?? false,
                    AreaMin: areaMin,
                    AreaMax: areaMax);

            case MissionConditionKind.LowPower:
                if (dto.PlayerId is null || dto.PlayerId <= 0)
                    throw Error(field + ".playerId", "must be positive");
                int minDur = dto.MinDurationTicks ?? 1;
                if (minDur <= 0) throw Error(field + ".minDurationTicks", "must be positive");
                return new MissionCondition(kind, PlayerId: dto.PlayerId.Value, MinDurationTicks: minDur);

            case MissionConditionKind.BuildingsLeft:
                if (dto.PlayerId is null || dto.PlayerId <= 0)
                    throw Error(field + ".playerId", "must be positive");
                string? blDef = string.IsNullOrWhiteSpace(dto.DefId) ? null : dto.DefId.Trim();
                if (blDef is not null && !rules.TryGetBuilding(blDef, out _))
                    throw Error(field + ".defId", $"unknown building '{blDef}'");
                if (dto.MinCount is null && dto.MaxCount is null)
                    throw Error(field, "buildings_left requires 'minCount' and/or 'maxCount'");
                if (dto.MinCount is < 0) throw Error(field + ".minCount", "cannot be negative");
                if (dto.MaxCount is < 0) throw Error(field + ".maxCount", "cannot be negative");
                if (dto.MinCount is not null && dto.MaxCount is not null && dto.MinCount > dto.MaxCount)
                    throw Error(field, "minCount cannot exceed maxCount");
                return new MissionCondition(
                    kind,
                    PlayerId: dto.PlayerId.Value,
                    DefId: blDef,
                    MinCount: dto.MinCount,
                    MaxCount: dto.MaxCount);

            default:
                throw Error(field + ".type", "unsupported condition type");
        }
    }

    private MissionTriggerAction ReadAction(ActionDto dto, string field, RulesDatabase rules, MapDefinition? map)
    {
        MissionActionKind kind = dto.Type switch
        {
            "spawn_wave" => MissionActionKind.SpawnWave,
            "grant_credits" => MissionActionKind.GrantCredits,
            _ => throw Error(field + ".type", "must be 'spawn_wave' or 'grant_credits'")
        };

        RequirePlayer(dto.PlayerId, field + ".playerId", map);

        if (kind == MissionActionKind.GrantCredits)
        {
            if (dto.Amount <= 0) throw Error(field + ".amount", "must be positive");
            return new MissionTriggerAction(kind, dto.PlayerId, CreditsAmount: dto.Amount);
        }

        Int2 spawnTile = ReadTile(dto.SpawnTile, field + ".spawnTile", map);
        Int2? attackMoveTile = dto.AttackMoveTile is not null ? ReadTile(dto.AttackMoveTile, field + ".attackMoveTile", map) : null;
        if (dto.Units is null || dto.Units.Length == 0)
            throw Error(field + ".units", "spawn_wave requires at least one unit entry");

        var waveUnits = new List<MissionWaveUnit>(dto.Units.Length);
        for (int i = 0; i < dto.Units.Length; i++)
        {
            string uf = $"{field}.units[{i}]";
            var uDto = dto.Units[i] ?? throw Error(uf, "cannot be null");
            string uDef = RequireText(uDto.DefId, Id, uf + ".defId");
            if (!rules.TryGetUnit(uDef, out _))
                throw Error(uf + ".defId", $"unknown unit '{uDef}'");
            if (uDto.Count <= 0) throw Error(uf + ".count", "must be positive");
            waveUnits.Add(new MissionWaveUnit(uDef, uDto.Count));
        }

        return new MissionTriggerAction(kind, dto.PlayerId, spawnTile, attackMoveTile, waveUnits.AsReadOnly());
    }

    /// <summary>Every player a mission names must have a start on its map, or the match would stop halfway.</summary>
    private int RequirePlayer(int playerId, string field, MapDefinition? map)
    {
        if (playerId <= 0) throw Error(field, "must be positive");
        if (map is not null && !map.Starts.Any(start => start.PlayerId == playerId))
            throw Error(field, $"player {playerId} has no start on map '{map.Id}'");
        _players.Add(playerId);
        return playerId;
    }

    private Int2 ReadTile(int[]? values, string field, MapDefinition? map)
    {
        if (values is null || values.Length != 2) throw Error(field, "must be a two-integer tile array");
        var tile = new Int2(values[0], values[1]);
        if (tile.X < 0 || tile.Y < 0) throw Error(field, $"tile {tile} cannot be negative");
        if (map is not null && (tile.X >= map.Width || tile.Y >= map.Height))
            throw Error(field, $"tile {tile} outside map bounds ({map.Width}x{map.Height})");
        return tile;
    }

    private MissionValidationException Error(string field, string message) =>
        new($"Mission '{Id}' field '{field}': {message}.");

    private static string RequireText(string? value, string id, string field) =>
        !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw new MissionValidationException($"Mission '{id}' field '{field}' cannot be empty.");

    private sealed class RootDto
    {
        public string? Id { get; set; }
        public int Order { get; set; }
        public string? Name { get; set; }
        public string? Summary { get; set; }
        public string? Briefing { get; set; }
        public string? Hint { get; set; }
        public string? MapId { get; set; }
        public string? Difficulty { get; set; }
        public bool EnemyAiEnabled { get; set; }
        public bool UseStandardMatchEnd { get; set; }
        public int[]? ClearStartsForPlayers { get; set; }
        public Dictionary<string, int>? StartingCredits { get; set; }
        public TagRuleDto?[]? TagExistingBuildings { get; set; }
        public PlacementDto?[]? InitialPlacements { get; set; }
        public GoalDto?[]? Goals { get; set; }
        public TriggerDto?[]? Triggers { get; set; }
    }

    private sealed class TagRuleDto
    {
        public int PlayerId { get; set; }
        public string? DefId { get; set; }
        public string? Tag { get; set; }
        public int OccurrenceIndex { get; set; }
    }

    private sealed class PlacementDto
    {
        public string? Kind { get; set; }
        public int PlayerId { get; set; }
        public string? DefId { get; set; }
        public int[]? Tile { get; set; }
        public string? Tag { get; set; }
        public bool? SpawnAttachedUnit { get; set; }
    }

    private sealed class GoalDto
    {
        public string? Id { get; set; }
        public string? Description { get; set; }
        public string? Role { get; set; }
        public ConditionDto? Condition { get; set; }
        public bool? ShowProgress { get; set; }
    }

    private sealed class TriggerDto
    {
        public string? Id { get; set; }
        public ConditionDto? Condition { get; set; }
        public ActionDto?[]? Actions { get; set; }
    }

    private sealed class ConditionDto
    {
        public string? Type { get; set; }
        public int? AtTick { get; set; }
        public int? PlayerId { get; set; }
        public string? DefId { get; set; }
        public int? Count { get; set; }
        public int? MinCount { get; set; }
        public int? MaxCount { get; set; }
        public bool? RequireAlive { get; set; }
        public bool? ExcludeHarvesters { get; set; }
        public string? BuildingTag { get; set; }
        public int[]? AreaMin { get; set; }
        public int[]? AreaMax { get; set; }
        public int? MinDurationTicks { get; set; }
    }

    private sealed class ActionDto
    {
        public string? Type { get; set; }
        public int PlayerId { get; set; }
        public int[]? SpawnTile { get; set; }
        public int[]? AttackMoveTile { get; set; }
        public WaveUnitDto?[]? Units { get; set; }
        public int Amount { get; set; }
    }

    private sealed class WaveUnitDto
    {
        public string? DefId { get; set; }
        public int Count { get; set; }
    }
}
