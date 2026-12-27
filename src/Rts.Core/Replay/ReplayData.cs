using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.Core.Replay;

/// <summary>
/// Exception thrown when replay data is malformed, uses an unsupported format version,
/// or fails rules-hash or structural validation.
/// </summary>
public sealed class ReplayValidationException : Exception
{
    public ReplayValidationException(string message) : base(message) { }

    public ReplayValidationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Commands scheduled to execute on a specific simulation tick (in exact FIFO order).
/// </summary>
public sealed record ReplayTickCommands(int Tick, IReadOnlyList<ISimCommand> Commands);

/// <summary>
/// Deterministic state-hash checkpoint captured at a specific simulation tick.
/// </summary>
public sealed record ReplayCheckpoint(int Tick, ulong StateHash);

/// <summary>
/// Self-contained, deterministic lockstep replay payload with strict JSON serialization
/// covering all 16 <see cref="ISimCommand"/> types, map metadata, seed, rules hash, and state-hash checkpoints.
/// </summary>
public sealed record ReplayData(
    int FormatVersion,
    ulong Seed,
    string RulesHash,
    string MapId,
    int MapWidth,
    int MapHeight,
    IReadOnlyList<int> PlayerIds,
    int TotalTicks,
    IReadOnlyList<ReplayTickCommands> TickCommands,
    IReadOnlyList<ReplayCheckpoint> Checkpoints)
{
    /// <summary>
    /// Version 2 runs commands of the same tick in player order. Version 1 ran them in the order they were recorded,
    /// and its replays still play that way. Version 3 adds explicit queued ground commands.
    /// </summary>
    public const int CurrentFormatVersion = 3; // Default writer format for matches without surrender.
    public const int ConcessionFormatVersion = 4;

    /// <summary>Oldest version that can still be read and played.</summary>
    public const int OldestFormatVersion = 1;

    /// <summary>Whether commands of the same tick run in recorded order instead of player order.</summary>
    public bool KeepsArrivalOrder => FormatVersion < 2;

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Serializes this replay to deterministic JSON.
    /// </summary>
    public string ToJson(bool indented = false)
    {
        ValidateStructure(this);

        var dto = new ReplayRootDto
        {
            FormatVersion = FormatVersion,
            Seed = Seed.ToString(CultureInfo.InvariantCulture),
            RulesHash = RulesHash,
            MapId = MapId,
            MapWidth = MapWidth,
            MapHeight = MapHeight,
            PlayerIds = PlayerIds.ToArray(),
            TotalTicks = TotalTicks,
            TickCommands = TickCommands.Select(frame => new TickCommandsDto
            {
                Tick = frame.Tick,
                Commands = frame.Commands.Select(ToCommandDto).ToArray()
            }).ToArray(),
            Checkpoints = Checkpoints.Select(cp => new CheckpointDto
            {
                Tick = cp.Tick,
                StateHash = cp.StateHash.ToString("X16", CultureInfo.InvariantCulture)
            }).ToArray()
        };

        return JsonSerializer.Serialize(dto, indented ? IndentedJsonOptions : CompactJsonOptions);
    }

    /// <summary>
    /// Deserializes and strictly validates a <see cref="ReplayData"/> payload from JSON.
    /// </summary>
    public static ReplayData FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ReplayValidationException("Replay JSON content cannot be empty.");
        }

        ReplayRootDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ReplayRootDto>(json, ReadJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ReplayValidationException($"Invalid replay JSON syntax: {ex.Message}", ex);
        }

        if (dto is null)
        {
            throw new ReplayValidationException("Replay JSON deserialized to null.");
        }

        ValidateFormatVersion(dto.FormatVersion);

        if (string.IsNullOrWhiteSpace(dto.Seed) ||
            !ulong.TryParse(dto.Seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
        {
            throw new ReplayValidationException($"Invalid or missing replay seed '{dto.Seed}'.");
        }

        if (string.IsNullOrWhiteSpace(dto.RulesHash))
        {
            throw new ReplayValidationException("Replay is missing required 'rulesHash'.");
        }

        if (string.IsNullOrWhiteSpace(dto.MapId))
        {
            throw new ReplayValidationException("Replay is missing required 'mapId'.");
        }

        if (dto.MapWidth <= 0 || dto.MapHeight <= 0)
        {
            throw new ReplayValidationException($"Invalid map dimensions {dto.MapWidth}x{dto.MapHeight}.");
        }

        if (dto.PlayerIds is null || dto.PlayerIds.Length == 0)
        {
            throw new ReplayValidationException("Replay must include at least one playerId.");
        }

        if (dto.TotalTicks < 0)
        {
            throw new ReplayValidationException($"Replay totalTicks cannot be negative ({dto.TotalTicks}).");
        }

        var tickCommands = new List<ReplayTickCommands>();
        if (dto.TickCommands is not null)
        {
            int lastTick = -1;
            for (int i = 0; i < dto.TickCommands.Length; i++)
            {
                var frame = dto.TickCommands[i]
                    ?? throw new ReplayValidationException($"tickCommands[{i}] cannot be null.");
                if (frame.Tick < 0)
                {
                    throw new ReplayValidationException($"tickCommands[{i}].tick cannot be negative ({frame.Tick}).");
                }
                if (frame.Tick <= lastTick)
                {
                    throw new ReplayValidationException(
                        $"tickCommands must be strictly increasing by tick (saw {frame.Tick} after {lastTick}).");
                }
                lastTick = frame.Tick;

                var cmds = new List<ISimCommand>();
                if (frame.Commands is not null)
                {
                    for (int c = 0; c < frame.Commands.Length; c++)
                    {
                        var cmdDto = frame.Commands[c]
                            ?? throw new ReplayValidationException($"tickCommands[{i}].commands[{c}] cannot be null.");
                        cmds.Add(FromCommandDto(cmdDto, $"tickCommands[{i}].commands[{c}]"));
                    }
                }
                tickCommands.Add(new ReplayTickCommands(frame.Tick, cmds.AsReadOnly()));
            }
        }

        var checkpoints = new List<ReplayCheckpoint>();
        if (dto.Checkpoints is not null)
        {
            int lastTick = -1;
            for (int i = 0; i < dto.Checkpoints.Length; i++)
            {
                var cp = dto.Checkpoints[i]
                    ?? throw new ReplayValidationException($"checkpoints[{i}] cannot be null.");
                if (cp.Tick < 0)
                {
                    throw new ReplayValidationException($"checkpoints[{i}].tick cannot be negative ({cp.Tick}).");
                }
                if (cp.Tick <= lastTick)
                {
                    throw new ReplayValidationException(
                        $"checkpoints must be strictly increasing by tick (saw {cp.Tick} after {lastTick}).");
                }
                lastTick = cp.Tick;

                if (string.IsNullOrWhiteSpace(cp.StateHash) ||
                    !ulong.TryParse(cp.StateHash, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hash))
                {
                    throw new ReplayValidationException(
                        $"checkpoints[{i}].stateHash '{cp.StateHash}' is not a valid 64-bit hex hash.");
                }
                checkpoints.Add(new ReplayCheckpoint(cp.Tick, hash));
            }
        }

        var replay = new ReplayData(
            dto.FormatVersion,
            seed,
            dto.RulesHash.Trim().ToUpperInvariant(),
            dto.MapId.Trim(),
            dto.MapWidth,
            dto.MapHeight,
            dto.PlayerIds.ToArray(),
            dto.TotalTicks,
            tickCommands.AsReadOnly(),
            checkpoints.AsReadOnly());

        ValidateStructure(replay);
        return replay;
    }

    public static ReplayData LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ReplayValidationException("Replay file path cannot be empty.");
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Replay file not found at '{path}'.", path);
        }
        return FromJson(File.ReadAllText(path));
    }

    public void SaveToFile(string path, bool indented = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ReplayValidationException("Replay file path cannot be empty.");
        }
        File.WriteAllText(path, ToJson(indented));
    }

    private static void ValidateFormatVersion(int version)
    {
        if (version is < OldestFormatVersion or > ConcessionFormatVersion)
        {
            throw new ReplayValidationException(
                $"Unsupported replay format version {version} (expected {OldestFormatVersion} to {ConcessionFormatVersion}).");
        }
    }

    private static void ValidateStructure(ReplayData replay)
    {
        ValidateFormatVersion(replay.FormatVersion);
        if (string.IsNullOrWhiteSpace(replay.RulesHash))
        {
            throw new ReplayValidationException("Replay rulesHash cannot be empty.");
        }
        if (string.IsNullOrWhiteSpace(replay.MapId))
        {
            throw new ReplayValidationException("Replay mapId cannot be empty.");
        }
        if (replay.MapWidth <= 0 || replay.MapHeight <= 0)
        {
            throw new ReplayValidationException($"Invalid map dimensions {replay.MapWidth}x{replay.MapHeight}.");
        }
        if (replay.PlayerIds is null || replay.PlayerIds.Count == 0)
        {
            throw new ReplayValidationException("Replay must include at least one playerId.");
        }
        if (replay.TotalTicks < 0)
        {
            throw new ReplayValidationException($"Replay totalTicks cannot be negative ({replay.TotalTicks}).");
        }
        ValidateQueuedCommandVersion(replay);
    }

    internal static void ValidateQueuedCommandVersion(ReplayData replay)
    {
        if (replay.FormatVersion < 3 &&
            replay.TickCommands.Any(frame => frame.Commands.Any(cmd => cmd is IQueuedGroundCommand)))
            throw new ReplayValidationException("Queued ground commands require replay format version 3.");
        bool hasConcession = replay.TickCommands.Any(frame => frame.Commands.Any(cmd => cmd is AcceptConcessionCommand));
        if (hasConcession != (replay.FormatVersion == ConcessionFormatVersion))
            throw new ReplayValidationException("Surrender commands require format 4, and format 4 requires a surrender command.");
        if (hasConcession && replay.TickCommands.SelectMany(frame => frame.Commands).OfType<AcceptConcessionCommand>()
            .Any(cmd => cmd.PlayerId == cmd.OpponentPlayerId || !replay.PlayerIds.Contains(cmd.PlayerId) ||
                !replay.PlayerIds.Contains(cmd.OpponentPlayerId)))
            throw new ReplayValidationException("Surrender command must name two distinct replay players.");
    }

    // Compare serialized command content, including list contents instead of array identity.
    internal static bool CommandsEqual(IReadOnlyList<ISimCommand> a, IReadOnlyList<ISimCommand> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(JsonSerializer.Serialize(ToCommandDto(a[i]), CompactJsonOptions),
                JsonSerializer.Serialize(ToCommandDto(b[i]), CompactJsonOptions), StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static CommandDto ToCommandDto(ISimCommand command) => command switch
    {
        AcceptConcessionCommand c => new CommandDto
        {
            Type = "accept_concession",
            PlayerId = c.PlayerId,
            OpponentPlayerId = c.OpponentPlayerId
        },
        QueueBuildCommand c => new CommandDto
        {
            Type = "queue_build",
            PlayerId = c.PlayerId,
            DefId = c.DefId
        },
        CancelBuildCommand c => new CommandDto
        {
            Type = "cancel_build",
            PlayerId = c.PlayerId,
            DefId = c.DefId
        },
        PlaceBuildingCommand c => new CommandDto
        {
            Type = "place_building",
            PlayerId = c.PlayerId,
            DefId = c.DefId,
            Tile = new TileDto { X = c.OriginTile.X, Y = c.OriginTile.Y }
        },
        MoveUnitsCommand c => new CommandDto
        {
            Type = "move_units",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        AttackTargetCommand c => new CommandDto
        {
            Type = "attack_target",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            TargetEntityId = c.TargetEntityId
        },
        AttackMoveCommand c => new CommandDto
        {
            Type = "attack_move",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        QueueMoveUnitsCommand c => new CommandDto
        {
            Type = "queue_move_units",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        QueueAttackMoveCommand c => new CommandDto
        {
            Type = "queue_attack_move",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        QueueAttackTargetCommand c => new CommandDto
        {
            Type = "queue_attack_target",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            TargetEntityId = c.TargetEntityId
        },
        AirStrikeCommand c => new CommandDto
        {
            Type = "air_strike",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray(),
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        StopCommand c => new CommandDto
        {
            Type = "stop",
            PlayerId = c.PlayerId,
            UnitIds = c.UnitIds.ToArray()
        },
        SellBuildingCommand c => new CommandDto
        {
            Type = "sell_building",
            PlayerId = c.PlayerId,
            BuildingId = c.BuildingId
        },
        RepairBuildingCommand c => new CommandDto
        {
            Type = "repair_building",
            PlayerId = c.PlayerId,
            BuildingId = c.BuildingId
        },
        SetRallyPointCommand c => new CommandDto
        {
            Type = "set_rally_point",
            PlayerId = c.PlayerId,
            BuildingId = c.BuildingId,
            Tile = new TileDto { X = c.TargetTile.X, Y = c.TargetTile.Y }
        },
        SetPrimaryBuildingCommand c => new CommandDto
        {
            Type = "set_primary_building",
            PlayerId = c.PlayerId,
            BuildingId = c.BuildingId
        },
        UpgradeTierCommand c => new CommandDto
        {
            Type = "upgrade_tier",
            PlayerId = c.PlayerId,
            EntityId = c.EntityId
        },
        _ => throw new ReplayValidationException($"Unsupported ISimCommand type '{command.GetType().FullName}'.")
    };

    private static ISimCommand FromCommandDto(CommandDto dto, string path)
    {
        if (string.IsNullOrWhiteSpace(dto.Type))
        {
            throw new ReplayValidationException($"{path}.type is required.");
        }
        if (dto.PlayerId is not int playerId)
        {
            throw new ReplayValidationException($"{path}.playerId is required.");
        }

        return dto.Type switch
        {
            "accept_concession" => new AcceptConcessionCommand(playerId, RequireInt(dto.OpponentPlayerId, path, "opponentPlayerId")),
            "queue_build" => new QueueBuildCommand(playerId, RequireString(dto.DefId, path, "defId")),
            "cancel_build" => new CancelBuildCommand(playerId, RequireString(dto.DefId, path, "defId")),
            "place_building" => new PlaceBuildingCommand(
                playerId,
                RequireString(dto.DefId, path, "defId"),
                RequireTile(dto.Tile, path, "tile")),
            "move_units" => new MoveUnitsCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireTile(dto.Tile, path, "tile")),
            "attack_target" => new AttackTargetCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireInt(dto.TargetEntityId, path, "targetEntityId")),
            "attack_move" => new AttackMoveCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireTile(dto.Tile, path, "tile")),
            "queue_move_units" => new QueueMoveUnitsCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireTile(dto.Tile, path, "tile")),
            "queue_attack_move" => new QueueAttackMoveCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireTile(dto.Tile, path, "tile")),
            "queue_attack_target" => new QueueAttackTargetCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireInt(dto.TargetEntityId, path, "targetEntityId")),
            "air_strike" => new AirStrikeCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds"),
                RequireTile(dto.Tile, path, "tile")),
            "stop" => new StopCommand(
                playerId,
                RequireIntList(dto.UnitIds, path, "unitIds")),
            "sell_building" => new SellBuildingCommand(
                playerId,
                RequireInt(dto.BuildingId, path, "buildingId")),
            "repair_building" => new RepairBuildingCommand(
                playerId,
                RequireInt(dto.BuildingId, path, "buildingId")),
            "set_rally_point" => new SetRallyPointCommand(
                playerId,
                RequireInt(dto.BuildingId, path, "buildingId"),
                RequireTile(dto.Tile, path, "tile")),
            "set_primary_building" => new SetPrimaryBuildingCommand(
                playerId,
                RequireInt(dto.BuildingId, path, "buildingId")),
            "upgrade_tier" => new UpgradeTierCommand(
                playerId,
                RequireInt(dto.EntityId, path, "entityId")),
            _ => throw new ReplayValidationException($"{path}.type '{dto.Type}' is not a recognized command type.")
        };
    }

    private static string RequireString(string? value, string path, string field) =>
        !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ReplayValidationException($"{path}.{field} is required.");

    private static int RequireInt(int? value, string path, string field) =>
        value ?? throw new ReplayValidationException($"{path}.{field} is required.");

    private static Int2 RequireTile(TileDto? tile, string path, string field) =>
        tile is not null
            ? new Int2(tile.X, tile.Y)
            : throw new ReplayValidationException($"{path}.{field} is required.");

    private static IReadOnlyList<int> RequireIntList(int[]? values, string path, string field) =>
        values is not null
            ? values.ToArray()
            : throw new ReplayValidationException($"{path}.{field} is required.");

    private sealed class ReplayRootDto
    {
        public int FormatVersion { get; set; }
        public string? Seed { get; set; }
        public string? RulesHash { get; set; }
        public string? MapId { get; set; }
        public int MapWidth { get; set; }
        public int MapHeight { get; set; }
        public int[]? PlayerIds { get; set; }
        public int TotalTicks { get; set; }
        public TickCommandsDto[]? TickCommands { get; set; }
        public CheckpointDto[]? Checkpoints { get; set; }
    }

    private sealed class TickCommandsDto
    {
        public int Tick { get; set; }
        public CommandDto[]? Commands { get; set; }
    }

    private sealed class CheckpointDto
    {
        public int Tick { get; set; }
        public string? StateHash { get; set; }
    }

    private sealed class TileDto
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    private sealed class CommandDto
    {
        public string? Type { get; set; }
        public int? PlayerId { get; set; }
        public string? DefId { get; set; }
        public int[]? UnitIds { get; set; }
        public int? TargetEntityId { get; set; }
        public int? BuildingId { get; set; }
        public int? EntityId { get; set; }
        public int? OpponentPlayerId { get; set; }
        public TileDto? Tile { get; set; }
    }
}
