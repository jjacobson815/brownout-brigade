using System.Text.Json;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.Core.World;

public readonly record struct MapRectangle(int X, int Y, int Width, int Height)
{
    public IEnumerable<Int2> Tiles()
    {
        for (int y = Y; y < Y + Height; y++)
            for (int x = X; x < X + Width; x++)
                yield return new Int2(x, y);
    }
}

public readonly record struct MapOre(MapRectangle Rectangle, int Amount);
public readonly record struct MapPlacement(bool IsBuilding, string Id, Int2 Tile);
public sealed record MapStart(int PlayerId, Int2 Conyard, int ConyardOrder, IReadOnlyList<MapPlacement> Placements);

public sealed class MapValidationException : Exception
{
    public MapValidationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Validated, deterministic map data used only during scenario setup.</summary>
public sealed class MapDefinition
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Int2[] Neighbors = [new(0,-1), new(1,0), new(0,1), new(-1,0)];

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<MapStart> Starts { get; }
    public IReadOnlyList<MapOre> Ore { get; }
    public IReadOnlyList<MapRectangle> Blocked { get; }
    public IReadOnlyList<MapRectangle> Opaque { get; }

    private MapDefinition(RootDto root, string source, RulesDatabase rules)
    {
        Id = RequireText(root.Id, source, "id");
        Name = RequireText(root.Name, Id, "name");
        Description = RequireText(root.Description, Id, "description");
        Width = root.Width;
        Height = root.Height;
        if (Width is < 32 or > 128) throw Error("width", "must be between 32 and 128");
        if (Height is < 32 or > 128) throw Error("height", "must be between 32 and 128");
        if (root.Starts is null || root.Starts.Length < 2) throw Error("starts", "at least two player starts required");

        var starts = new List<MapStart>();
        var ids = new HashSet<int>();
        for (int i = 0; i < root.Starts.Length; i++)
        {
            string field = $"starts[{i}]";
            var start = root.Starts[i] ?? throw Error(field, "cannot be null");
            if (start.PlayerId <= 0 || !ids.Add(start.PlayerId)) throw Error(field + ".playerId", "must be positive and unique");
            var conyard = ReadTile(start.Conyard, field + ".conyard");
            var placements = new List<MapPlacement>();
            foreach (var (value, index) in (start.Placements ?? []).Select((value, index) => (value, index)))
            {
                string pf = $"{field}.placements[{index}]";
                var dto = value ?? throw Error(pf, "cannot be null");
                bool building = dto.Kind switch
                {
                    "building" => true, "unit" => false,
                    _ => throw Error(pf + ".kind", "must be building or unit")
                };
                string id = RequireText(dto.Id, Id, pf + ".id");
                if (building && id == "conyard") throw Error(pf + ".id", "use the start's conyard field");
                placements.Add(new MapPlacement(building, id, ReadTile(dto.Tile, pf + ".tile")));
            }
            if (start.ConyardOrder < 0 || start.ConyardOrder > placements.Count)
                throw Error(field + ".conyardOrder", "must be an insertion index in placements");
            starts.Add(new MapStart(start.PlayerId, conyard, start.ConyardOrder, placements.AsReadOnly()));
        }
        Starts = starts.AsReadOnly();
        Blocked = ReadRectangles(root.Blocked, "blocked");
        Opaque = ReadRectangles(root.Opaque, "opaque");
        var ore = new List<MapOre>();
        foreach (var (value, index) in (root.Ore ?? []).Select((value, index) => (value, index)))
        {
            string field = $"ore[{index}]";
            var dto = value ?? throw Error(field, "cannot be null");
            if (dto.Amount is null || dto.Amount <= 0 || dto.Amount > rules.Ore.MaxAmountPerTile)
                throw Error(field + ".amount", $"must be 1 to {rules.Ore.MaxAmountPerTile}");
            ore.Add(new MapOre(ReadRectangle(dto, field), dto.Amount.Value));
        }
        Ore = ore.AsReadOnly();
        Validate(rules);
    }

    public static MapDefinition LoadFromFile(string path, RulesDatabase rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(path)) throw new MapValidationException("Map file 'path' cannot be empty.");
        if (!File.Exists(path)) throw new FileNotFoundException($"Map file not found: '{path}'.", path);
        return LoadFromJson(File.ReadAllText(path), rules, Path.GetFileName(path));
    }

    public static MapDefinition LoadFromJson(string json, RulesDatabase rules, string source = "inline")
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(json)) throw new MapValidationException($"Map '{source}' field 'root' cannot be empty.");
        RootDto root;
        try
        {
            root = JsonSerializer.Deserialize<RootDto>(json, JsonOptions)
                ?? throw new MapValidationException($"Map '{source}' root cannot be null.");
        }
        catch (JsonException ex)
        {
            throw new MapValidationException($"Map '{source}' invalid JSON field '{ex.Path}': {ex.Message}", ex);
        }
        return new MapDefinition(root, source, rules);
    }

    /// <summary>Apply once to a new, empty world. The placement array is ordered, including the conyard insertion index,
    /// so attached units, aircraft parking and entity IDs are deterministic.</summary>
    public void ApplyTo(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.Map.Width != Width || world.Map.Height != Height) throw Error("width/height", "world dimensions differ");
        if (!world.Players.Select(p => p.PlayerId).OrderBy(id => id).SequenceEqual(Starts.Select(s => s.PlayerId).OrderBy(id => id)))
            throw Error("starts.playerId", "world players differ");
        if (world.CurrentTick != 0 || world.Buildings.Count != 0 || world.Units.Count != 0 ||
            world.Map.TopologyVersion != 0 || world.Map.OreLayoutVersion != 0)
            throw Error("world", "must be a new empty world");
        Validate(world.Rules);
        foreach (var rect in Blocked)
            foreach (var tile in rect.Tiles()) world.Map.SetTerrainBlocked(tile, true);
        foreach (var rect in Opaque)
            foreach (var tile in rect.Tiles())
            {
                world.Map.SetTerrainBlocked(tile, true);
                world.Map.SetTerrainOpaque(tile, true);
            }
        foreach (var start in Starts)
        {
            foreach (var placement in OrderedPlacements(start))
            {
                if (placement.IsBuilding) world.SpawnBuildingDirect(start.PlayerId, placement.Id, placement.Tile);
                else world.SpawnUnitDirect(start.PlayerId, placement.Id, placement.Tile);
            }
        }
        foreach (var ore in Ore)
            foreach (var tile in ore.Rectangle.Tiles()) world.Map.SetOre(tile, ore.Amount);
    }

    private static IEnumerable<MapPlacement> OrderedPlacements(MapStart start)
    {
        for (int i = 0; i <= start.Placements.Count; i++)
        {
            if (i == start.ConyardOrder) yield return new MapPlacement(true, "conyard", start.Conyard);
            if (i < start.Placements.Count) yield return start.Placements[i];
        }
    }

    private void Validate(RulesDatabase rules)
    {
        var blocked = new bool[Width * Height];
        var occupied = new bool[blocked.Length];
        int Index(Int2 tile) => tile.Y * Width + tile.X;
        foreach (var rect in Blocked.Concat(Opaque))
            foreach (var tile in rect.Tiles()) blocked[Index(tile)] = true;
        var groundUnits = new List<(Int2 Tile, string Field)>();
        for (int i = 0; i < Starts.Count; i++)
        {
            var start = Starts[i];
            int order = 0;
            foreach (var placement in OrderedPlacements(start))
            {
                string field = order == start.ConyardOrder ? $"starts[{i}].conyard"
                    : $"starts[{i}].placements[{(order < start.ConyardOrder ? order : order - 1)}]";
                order++;
                if (placement.IsBuilding)
                {
                    if (!rules.TryGetBuilding(placement.Id, out var def) || def is null)
                        throw Error(field + ".id", $"unknown building '{placement.Id}'");
                    var rect = new MapRectangle(placement.Tile.X, placement.Tile.Y, def.Footprint.X, def.Footprint.Y);
                    CheckBounds(rect, field);
                    foreach (var tile in rect.Tiles())
                    {
                        int index = Index(tile);
                        if (blocked[index]) throw Error(field, $"building footprint on blocked tile {tile}");
                        if (occupied[index]) throw Error(field, $"overlapping buildings at {tile}");
                        occupied[index] = true;
                    }
                }
                else
                {
                    if (!rules.TryGetUnit(placement.Id, out var def) || def is null)
                        throw Error(field + ".id", $"unknown unit '{placement.Id}'");
                    if (def.Aircraft is null) groundUnits.Add((placement.Tile, field));
                }
            }
        }
        foreach (var (tile, field) in groundUnits)
            if (blocked[Index(tile)] || occupied[Index(tile)]) throw Error(field, $"ground unit on blocked or building tile {tile}");
        for (int i = 0; i < Ore.Count; i++)
        {
            var ore = Ore[i];
            if (ore.Amount > rules.Ore.MaxAmountPerTile) throw Error($"ore[{i}].amount", "exceeds world's ore limit");
            foreach (var tile in ore.Rectangle.Tiles())
            {
                if (blocked[Index(tile)] || occupied[Index(tile)])
                    throw Error($"ore[{i}]", $"ore on blocked or building tile {tile}");
            }
        }
        ValidateConnectivity(blocked, occupied, rules.GetBuilding("conyard").Footprint);
    }

    // Every diagonal path without corner cutting has a cardinal equivalent, so components can use four neighbors.
    private void ValidateConnectivity(bool[] blocked, bool[] occupied, Int2 footprint)
    {
        int Index(Int2 tile) => tile.Y * Width + tile.X;
        bool Passable(Int2 tile) => InBounds(tile) && !blocked[Index(tile)] && !occupied[Index(tile)];
        var components = new int[Width * Height];
        var queue = new Queue<Int2>();
        int component = 0;
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            var tile = new Int2(x,y);
            if (!Passable(tile) || components[Index(tile)] != 0) continue;
            components[Index(tile)] = ++component;
            queue.Enqueue(tile);
            while (queue.TryDequeue(out var current))
                foreach (var step in Neighbors)
                {
                    var next = current + step;
                    if (!Passable(next) || components[Index(next)] != 0) continue;
                    components[Index(next)] = component;
                    queue.Enqueue(next);
                }
        }

        HashSet<int>? common = null;
        foreach (var start in Starts)
        {
            var adjacent = new HashSet<int>();
            var rect = new MapRectangle(start.Conyard.X, start.Conyard.Y, footprint.X, footprint.Y);
            foreach (var tile in rect.Tiles())
                foreach (var step in Neighbors)
                {
                    var next = tile + step;
                    if (Passable(next)) adjacent.Add(components[Index(next)]);
                }
            if (common is null) common = adjacent;
            else common.IntersectWith(adjacent);
            if (common.Count == 0) throw Error("starts", $"player {start.PlayerId} cannot reach the other starts on the ground");
        }
    }

    private bool InBounds(Int2 tile) => tile.X >= 0 && tile.X < Width && tile.Y >= 0 && tile.Y < Height;

    private Int2 ReadTile(int[]? values, string field)
    {
        if (values is null || values.Length != 2) throw Error(field, "must be a two-integer tile array");
        var tile = new Int2(values[0], values[1]);
        if (!InBounds(tile)) throw Error(field, $"tile {tile} outside map bounds");
        return tile;
    }

    private IReadOnlyList<MapRectangle> ReadRectangles(RectangleDto?[]? values, string label)
    {
        var list = new List<MapRectangle>();
        foreach (var (value, index) in (values ?? []).Select((value, index) => (value, index)))
        {
            string field = $"{label}[{index}]";
            list.Add(ReadRectangle(value ?? throw Error(field, "cannot be null"), field));
        }
        return list.AsReadOnly();
    }

    private MapRectangle ReadRectangle(RectangleDto dto, string field)
    {
        if (dto.X is null || dto.Y is null || dto.Width is null || dto.Height is null)
            throw Error(field, "x, y, width and height are required");
        var rect = new MapRectangle(dto.X.Value, dto.Y.Value, dto.Width.Value, dto.Height.Value);
        CheckBounds(rect, field);
        return rect;
    }

    private void CheckBounds(MapRectangle rect, string field)
    {
        if (rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0 ||
            rect.Width > Width || rect.Height > Height || rect.X > Width - rect.Width || rect.Y > Height - rect.Height)
            throw Error(field, "rectangle outside map bounds or not positive");
    }

    private MapValidationException Error(string field, string message) => new($"Map '{Id}' field '{field}': {message}.");
    private static string RequireText(string? value, string id, string field) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new MapValidationException($"Map '{id}' field '{field}' cannot be empty.");

    private sealed class RootDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public StartDto?[]? Starts { get; set; }
        public OreDto?[]? Ore { get; set; }
        public RectangleDto?[]? Blocked { get; set; }
        public RectangleDto?[]? Opaque { get; set; }
    }
    private sealed class StartDto
    {
        public int PlayerId { get; set; }
        public int[]? Conyard { get; set; }
        public int ConyardOrder { get; set; }
        public PlacementDto?[]? Placements { get; set; }
    }
    private sealed class PlacementDto
    {
        public string? Kind { get; set; }
        public string? Id { get; set; }
        public int[]? Tile { get; set; }
    }
    private class RectangleDto
    {
        public int? X { get; set; }
        public int? Y { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
    }
    private sealed class OreDto : RectangleDto { public int? Amount { get; set; } }
}
