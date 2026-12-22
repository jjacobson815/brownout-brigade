using Rts.Core.Math;
using Rts.Core.Rules;

namespace Rts.Core.World;

/// <summary>
/// Deterministic 2D tile grid tracking terrain passability, building footprints, and ore density.
/// </summary>
public sealed class GridMap
{
    private readonly bool[] _terrainBlocked;
    private readonly bool[] _terrainOpaque;
    private readonly int[] _buildingOccupancy;
    private readonly int[] _oreAmount;
    private int _opaqueTileCount;

    public int Width { get; }
    public int Height { get; }
    public int MaxOrePerTile { get; }
    public bool HasOpaqueTerrain => _opaqueTileCount > 0;
    public int OpaqueTileCount => _opaqueTileCount;
    public ReadOnlySpan<bool> TerrainOpaqueSpan => _terrainOpaque;

    /// <summary>
    /// Monotonically incremented whenever terrain or building passability changes, used to invalidate flow-field caches.
    /// </summary>
    public int TopologyVersion { get; private set; }

    public GridMap(int width = 64, int height = 64, int maxOrePerTile = 1000)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (maxOrePerTile <= 0) throw new ArgumentOutOfRangeException(nameof(maxOrePerTile));

        Width = width;
        Height = height;
        MaxOrePerTile = maxOrePerTile;
        int count = width * height;
        _terrainBlocked = new bool[count];
        _terrainOpaque = new bool[count];
        _buildingOccupancy = new int[count];
        _oreAmount = new int[count];
    }

    public bool InBounds(Int2 tile) =>
        tile.X >= 0 && tile.X < Width && tile.Y >= 0 && tile.Y < Height;

    /// <summary>Nearest tile on the map. Aircraft can swing out past the edge while turning.</summary>
    public Int2 ClampToBounds(Int2 tile) =>
        new(IntMath.Clamp(tile.X, 0, Width - 1), IntMath.Clamp(tile.Y, 0, Height - 1));

    public int ToIndex(Int2 tile) => tile.Y * Width + tile.X;

    public Int2 FromIndex(int index) => new(index % Width, index / Width);

    public bool IsTerrainBlocked(Int2 tile) => !InBounds(tile) || _terrainBlocked[ToIndex(tile)];

    public void SetTerrainBlocked(Int2 tile, bool blocked)
    {
        if (!InBounds(tile))
        {
            throw new ArgumentOutOfRangeException(nameof(tile), $"Tile {tile} is outside map bounds.");
        }
        int idx = ToIndex(tile);
        if (_terrainBlocked[idx] != blocked)
        {
            _terrainBlocked[idx] = blocked;
            TopologyVersion++;
        }
    }

    public bool IsTerrainOpaque(Int2 tile) => InBounds(tile) && _terrainOpaque[ToIndex(tile)];

    public void SetTerrainOpaque(Int2 tile, bool opaque)
    {
        if (!InBounds(tile))
        {
            throw new ArgumentOutOfRangeException(nameof(tile), $"Tile {tile} is outside map bounds.");
        }
        int idx = ToIndex(tile);
        if (_terrainOpaque[idx] != opaque)
        {
            _terrainOpaque[idx] = opaque;
            _opaqueTileCount += opaque ? 1 : -1;
            TopologyVersion++;
        }
    }

    public int GetBuildingIdAt(Int2 tile) => InBounds(tile) ? _buildingOccupancy[ToIndex(tile)] : 0;

    public bool IsPassable(Int2 tile)
    {
        if (!InBounds(tile)) return false;
        int idx = ToIndex(tile);
        return !_terrainBlocked[idx] && _buildingOccupancy[idx] == 0;
    }

    public bool IsFootprintClear(Int2 origin, Int2 footprint)
    {
        if (footprint.X <= 0 || footprint.Y <= 0) return false;

        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                if (!IsPassable(new Int2(origin.X + dx, origin.Y + dy)))
                {
                    return false;
                }
            }
        }
        return true;
    }

    public void SetBuildingOccupancy(int buildingId, Int2 origin, Int2 footprint)
    {
        bool changed = false;
        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                var tile = new Int2(origin.X + dx, origin.Y + dy);
                if (InBounds(tile))
                {
                    int idx = ToIndex(tile);
                    if (_buildingOccupancy[idx] != buildingId)
                    {
                        _buildingOccupancy[idx] = buildingId;
                        changed = true;
                    }
                    _oreAmount[idx] = 0;
                }
            }
        }

        if (changed)
        {
            TopologyVersion++;
        }
    }

    public void ClearBuildingOccupancy(int buildingId, Int2 origin, Int2 footprint)
    {
        bool changed = false;
        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                var tile = new Int2(origin.X + dx, origin.Y + dy);
                if (InBounds(tile))
                {
                    int idx = ToIndex(tile);
                    if (_buildingOccupancy[idx] == buildingId)
                    {
                        _buildingOccupancy[idx] = 0;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            TopologyVersion++;
        }
    }

    public int GetOre(Int2 tile) => InBounds(tile) ? _oreAmount[ToIndex(tile)] : 0;

    public void SetOre(Int2 tile, int amount)
    {
        if (!InBounds(tile))
        {
            throw new ArgumentOutOfRangeException(nameof(tile), $"Tile {tile} is outside map bounds.");
        }
        int idx = ToIndex(tile);
        if (_terrainBlocked[idx] || _buildingOccupancy[idx] != 0)
        {
            _oreAmount[idx] = 0;
            return;
        }
        _oreAmount[idx] = IntMath.Clamp(amount, 0, MaxOrePerTile);
    }

    public int ExtractOre(Int2 tile, int maxAmount)
    {
        if (!InBounds(tile) || maxAmount <= 0) return 0;
        int idx = ToIndex(tile);
        int available = _oreAmount[idx];
        if (available <= 0) return 0;

        int taken = IntMath.Min(available, maxAmount);
        _oreAmount[idx] = available - taken;
        return taken;
    }

    public bool HasAnyOre()
    {
        for (int i = 0; i < _oreAmount.Length; i++)
        {
            if (_oreAmount[i] > 0) return true;
        }
        return false;
    }

    public long GetTotalOre()
    {
        long total = 0;
        for (int i = 0; i < _oreAmount.Length; i++)
        {
            total += _oreAmount[i];
        }
        return total;
    }

    /// <summary>
    /// Finds the nearest passable tile containing ore, breaking ties deterministically by Y then X.
    /// </summary>
    public Int2? FindNearestOreTile(Int2 fromTile)
    {
        Int2? bestTile = null;
        long bestDistSq = long.MaxValue;

        for (int y = 0; y < Height; y++)
        {
            int rowOffset = y * Width;
            for (int x = 0; x < Width; x++)
            {
                int idx = rowOffset + x;
                if (_oreAmount[idx] <= 0 || _terrainBlocked[idx] || _buildingOccupancy[idx] != 0)
                {
                    continue;
                }

                var candidate = new Int2(x, y);
                long distSq = fromTile.DistanceSquared(candidate);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestTile = candidate;
                }
            }
        }

        return bestTile;
    }

    /// <summary>
    /// Finds the nearest passable tile to target within maxRadius (deterministic Y then X tie-break).
    /// </summary>
    public Int2? FindNearestPassableTile(Int2 target, int maxRadius = 10)
    {
        if (IsPassable(target))
        {
            return target;
        }

        Int2? best = null;
        long bestDistSq = long.MaxValue;

        for (int r = 1; r <= maxRadius; r++)
        {
            int minY = IntMath.Max(0, target.Y - r);
            int maxY = IntMath.Min(Height - 1, target.Y + r);
            int minX = IntMath.Max(0, target.X - r);
            int maxX = IntMath.Min(Width - 1, target.X + r);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var candidate = new Int2(x, y);
                    if (!IsPassable(candidate)) continue;

                    long distSq = target.DistanceSquared(candidate);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        best = candidate;
                    }
                }
            }

            if (best.HasValue)
            {
                return best;
            }
        }

        return null;
    }
}
