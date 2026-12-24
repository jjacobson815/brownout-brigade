using System.Text.Json;

namespace Rts.Core.AI;

/// <summary>
/// Exception thrown when data/ai.json fails structural or semantic validation.
/// </summary>
public sealed class AiValidationException : Exception
{
    public AiValidationException(string message) : base(message) { }

    public AiValidationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Immutable, data-driven difficulty and behavior profile for <see cref="SkirmishAiController"/>.
/// Loaded and validated from data/ai.json. Uses strictly integer and boolean parameters,
/// with zero resource, damage, or vision bonuses.
/// </summary>
public sealed record AiProfile(
    string Id,
    int DecisionIntervalTicks,
    int FirstAttackMinTick,
    int FirstSquadSize,
    int SquadGrowthPerAttack,
    int DesiredRefineries,
    int HarvestersPerRefinery,
    int DesiredBarracks,
    int DesiredWarFactories,
    int DesiredPillboxes,
    int DesiredGunTurrets,
    int DesiredFlakWhenAirSpotted,
    bool UsesBombers,
    int MaxBombers,
    bool RetreatsDamagedTanks,
    int RetreatHpPct,
    int MaxArmyUnits,
    int HeavyTankWeight,
    int LightTankWeight,
    int RocketWeight,
    int InfantryWeight,
    int ScoutIntervalTicks,
    int PowerBufferMargin,
    int MinCreditsToRepair,
    int MinCreditsForDefenses,
    int MinCreditsForSecondRefinery,
    int PlacementSpacingTiles,
    int MaxPlacementRetriesBeforeRelaxSpacing);

/// <summary>
/// Loads and strictly validates computer opponent difficulty profiles from data/ai.json.
/// </summary>
public sealed class AiDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public IReadOnlyDictionary<string, AiProfile> Profiles { get; }
    public IReadOnlyList<string> ProfileIds { get; }

    private AiDatabase(Dictionary<string, AiProfile> profiles)
    {
        Profiles = profiles;
        ProfileIds = profiles.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }

    public static AiDatabase LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new AiValidationException("AI profile file path cannot be empty.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"AI profile file not found at '{path}'.", path);
        }

        return LoadFromJson(File.ReadAllText(path));
    }

    public static AiDatabase LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new AiValidationException("AI JSON content cannot be empty.");
        }

        RootDto? root;
        try
        {
            root = JsonSerializer.Deserialize<RootDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new AiValidationException($"Invalid JSON syntax in AI config: {ex.Message}", ex);
        }

        if (root?.Profiles is null || root.Profiles.Count == 0)
        {
            throw new AiValidationException("Missing or empty 'profiles' section in AI config.");
        }

        var profiles = new Dictionary<string, AiProfile>(StringComparer.Ordinal);
        foreach (var (rawId, dto) in root.Profiles)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                throw new AiValidationException("AI profile ID cannot be empty.");
            }

            if (dto is null)
            {
                throw new AiValidationException($"AI profile '{rawId}' cannot be null.");
            }

            string id = rawId.Trim();
            if (profiles.ContainsKey(id))
            {
                throw new AiValidationException($"Duplicate AI profile ID '{id}'.");
            }

            profiles[id] = ValidateProfile(id, dto);
        }

        return new AiDatabase(profiles);
    }

    public AiProfile GetProfile(string id)
    {
        if (!Profiles.TryGetValue(id, out var profile))
        {
            throw new KeyNotFoundException($"Unknown AI profile '{id}'.");
        }

        return profile;
    }

    public bool TryGetProfile(string id, out AiProfile? profile) => Profiles.TryGetValue(id, out profile);

    private static AiProfile ValidateProfile(string id, ProfileDto dto)
    {
        RequireRange(id, "decisionIntervalTicks", dto.DecisionIntervalTicks, 1, 1000);
        RequireRange(id, "firstAttackMinTick", dto.FirstAttackMinTick, 0, 100_000);
        RequireRange(id, "firstSquadSize", dto.FirstSquadSize, 1, 100);
        RequireRange(id, "squadGrowthPerAttack", dto.SquadGrowthPerAttack, 0, 50);
        RequireRange(id, "desiredRefineries", dto.DesiredRefineries, 1, 10);
        RequireRange(id, "harvestersPerRefinery", dto.HarvestersPerRefinery, 1, 4);
        RequireRange(id, "desiredBarracks", dto.DesiredBarracks, 0, 10);
        RequireRange(id, "desiredWarFactories", dto.DesiredWarFactories, 0, 10);
        RequireRange(id, "desiredPillboxes", dto.DesiredPillboxes, 0, 20);
        RequireRange(id, "desiredGunTurrets", dto.DesiredGunTurrets, 0, 20);
        RequireRange(id, "desiredFlakWhenAirSpotted", dto.DesiredFlakWhenAirSpotted, 0, 20);
        RequireRange(id, "maxBombers", dto.MaxBombers, 0, 16);
        RequireRange(id, "retreatHpPct", dto.RetreatHpPct, 0, 90);
        RequireRange(id, "maxArmyUnits", dto.MaxArmyUnits, 1, 200);
        RequireRange(id, "heavyTankWeight", dto.HeavyTankWeight, 0, 100);
        RequireRange(id, "lightTankWeight", dto.LightTankWeight, 0, 100);
        RequireRange(id, "rocketWeight", dto.RocketWeight, 0, 100);
        RequireRange(id, "infantryWeight", dto.InfantryWeight, 0, 100);
        RequireRange(id, "scoutIntervalTicks", dto.ScoutIntervalTicks, 20, 20_000);
        RequireRange(id, "powerBufferMargin", dto.PowerBufferMargin, 0, 500);
        RequireRange(id, "minCreditsToRepair", dto.MinCreditsToRepair, 0, 50_000);
        RequireRange(id, "minCreditsForDefenses", dto.MinCreditsForDefenses, 0, 50_000);
        RequireRange(id, "minCreditsForSecondRefinery", dto.MinCreditsForSecondRefinery, 0, 50_000);
        RequireRange(id, "placementSpacingTiles", dto.PlacementSpacingTiles, 0, 4);
        RequireRange(id, "maxPlacementRetriesBeforeRelaxSpacing", dto.MaxPlacementRetriesBeforeRelaxSpacing, 0, 20);

        if (dto.HeavyTankWeight + dto.LightTankWeight + dto.RocketWeight + dto.InfantryWeight <= 0)
        {
            throw new AiValidationException(
                $"AI profile '{id}' must have at least one positive army composition weight.");
        }

        if (dto.UsesBombers && dto.MaxBombers <= 0)
        {
            throw new AiValidationException(
                $"AI profile '{id}' enables usesBombers so maxBombers must be positive.");
        }

        if (dto.RetreatsDamagedTanks && dto.RetreatHpPct <= 0)
        {
            throw new AiValidationException(
                $"AI profile '{id}' enables retreatsDamagedTanks so retreatHpPct must be positive.");
        }

        return new AiProfile(
            id,
            dto.DecisionIntervalTicks,
            dto.FirstAttackMinTick,
            dto.FirstSquadSize,
            dto.SquadGrowthPerAttack,
            dto.DesiredRefineries,
            dto.HarvestersPerRefinery,
            dto.DesiredBarracks,
            dto.DesiredWarFactories,
            dto.DesiredPillboxes,
            dto.DesiredGunTurrets,
            dto.DesiredFlakWhenAirSpotted,
            dto.UsesBombers,
            dto.MaxBombers,
            dto.RetreatsDamagedTanks,
            dto.RetreatHpPct,
            dto.MaxArmyUnits,
            dto.HeavyTankWeight,
            dto.LightTankWeight,
            dto.RocketWeight,
            dto.InfantryWeight,
            dto.ScoutIntervalTicks,
            dto.PowerBufferMargin,
            dto.MinCreditsToRepair,
            dto.MinCreditsForDefenses,
            dto.MinCreditsForSecondRefinery,
            dto.PlacementSpacingTiles,
            dto.MaxPlacementRetriesBeforeRelaxSpacing);
    }

    private static void RequireRange(string profileId, string field, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            throw new AiValidationException(
                $"AI profile '{profileId}' field '{field}' must be in {min}..{max} (got {value}).");
        }
    }

    private sealed class RootDto
    {
        public Dictionary<string, ProfileDto?>? Profiles { get; set; }
    }

    private sealed class ProfileDto
    {
        public int DecisionIntervalTicks { get; set; }
        public int FirstAttackMinTick { get; set; }
        public int FirstSquadSize { get; set; }
        public int SquadGrowthPerAttack { get; set; }
        public int DesiredRefineries { get; set; }
        public int HarvestersPerRefinery { get; set; }
        public int DesiredBarracks { get; set; }
        public int DesiredWarFactories { get; set; }
        public int DesiredPillboxes { get; set; }
        public int DesiredGunTurrets { get; set; }
        public int DesiredFlakWhenAirSpotted { get; set; }
        public bool UsesBombers { get; set; }
        public int MaxBombers { get; set; }
        public bool RetreatsDamagedTanks { get; set; }
        public int RetreatHpPct { get; set; }
        public int MaxArmyUnits { get; set; }
        public int HeavyTankWeight { get; set; }
        public int LightTankWeight { get; set; }
        public int RocketWeight { get; set; }
        public int InfantryWeight { get; set; }
        public int ScoutIntervalTicks { get; set; }
        public int PowerBufferMargin { get; set; }
        public int MinCreditsToRepair { get; set; }
        public int MinCreditsForDefenses { get; set; }
        public int MinCreditsForSecondRefinery { get; set; }
        public int PlacementSpacingTiles { get; set; }
        public int MaxPlacementRetriesBeforeRelaxSpacing { get; set; }
    }
}
