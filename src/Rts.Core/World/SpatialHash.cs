using Rts.Core.Math;
using Rts.Core.Units;

namespace Rts.Core.World;

/// <summary>
/// Fixed-grid deterministic spatial index for units with zero per-tick heap allocations.
/// Stores live units in a flat intrusive linked list per grid cell.
/// </summary>
public sealed class SpatialHash
{
    private readonly int _cellSizeMilli;
    private readonly int _cols;
    private readonly int _rows;
    private readonly int[] _cellHead;
    private UnitEntity[] _entries;
    private int[] _next;
    private int _count;

    public int CellSizeTiles { get; }
    public int MaxRadiusMilli { get; private set; }
    public int Count => _count;

    public SpatialHash(int mapWidthTiles, int mapHeightTiles, int milliPerTile, int cellSizeTiles = 4)
    {
        if (mapWidthTiles <= 0) throw new ArgumentOutOfRangeException(nameof(mapWidthTiles));
        if (mapHeightTiles <= 0) throw new ArgumentOutOfRangeException(nameof(mapHeightTiles));
        if (milliPerTile <= 0) throw new ArgumentOutOfRangeException(nameof(milliPerTile));
        if (cellSizeTiles <= 0) throw new ArgumentOutOfRangeException(nameof(cellSizeTiles));

        CellSizeTiles = cellSizeTiles;
        _cellSizeMilli = cellSizeTiles * milliPerTile;
        _cols = (mapWidthTiles + cellSizeTiles - 1) / cellSizeTiles;
        _rows = (mapHeightTiles + cellSizeTiles - 1) / cellSizeTiles;
        _cellHead = new int[_cols * _rows];
        Array.Fill(_cellHead, -1);

        _entries = new UnitEntity[64];
        _next = new int[64];
    }

    /// <summary>
    /// Rebuilds the spatial grid from the authoritative unit list without allocating once capacity is warmed.
    /// </summary>
    public void Rebuild(IReadOnlyList<UnitEntity> units)
    {
        Array.Fill(_cellHead, -1);
        _count = 0;
        MaxRadiusMilli = 0;

        int needed = units.Count;
        if (needed == 0)
        {
            return;
        }

        if (_entries.Length < needed)
        {
            int nextCap = _entries.Length;
            while (nextCap < needed)
            {
                nextCap *= 2;
            }
            _entries = new UnitEntity[nextCap];
            _next = new int[nextCap];
        }

        // Insert in reverse order so per-cell linked lists preserve ascending unit-list order.
        for (int i = needed - 1; i >= 0; i--)
        {
            var unit = units[i];
            if (unit.IsDestroyed)
            {
                continue;
            }

            if (unit.Def.RadiusMilli > MaxRadiusMilli)
            {
                MaxRadiusMilli = unit.Def.RadiusMilli;
            }

            int cx = ClampCellX(unit.Pos.X);
            int cy = ClampCellY(unit.Pos.Y);
            int cellIdx = cy * _cols + cx;

            int slot = _count++;
            _entries[slot] = unit;
            _next[slot] = _cellHead[cellIdx];
            _cellHead[cellIdx] = slot;
        }
    }

    /// <summary>
    /// Finds all live units within exact Euclidean distance <paramref name="radiusMilli"/> of <paramref name="center"/>.
    /// </summary>
    public void QueryCircle(MilliPos center, int radiusMilli, List<UnitEntity> results, bool sortById = false)
    {
        results.Clear();
        if (_count == 0 || radiusMilli < 0)
        {
            return;
        }

        int minCx = ClampCellX(center.X - radiusMilli);
        int maxCx = ClampCellX(center.X + radiusMilli);
        int minCy = ClampCellY(center.Y - radiusMilli);
        int maxCy = ClampCellY(center.Y + radiusMilli);
        long radiusSq = (long)radiusMilli * radiusMilli;

        for (int cy = minCy; cy <= maxCy; cy++)
        {
            int rowOffset = cy * _cols;
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                for (int slot = _cellHead[rowOffset + cx]; slot != -1; slot = _next[slot])
                {
                    var unit = _entries[slot];
                    if (!unit.IsDestroyed && center.DistanceSquared(unit.Pos) <= radiusSq)
                    {
                        results.Add(unit);
                    }
                }
            }
        }

        if (sortById && results.Count > 1)
        {
            InsertionSortById(results);
        }
    }

    /// <summary>
    /// Finds all live units whose position lies inside the inclusive milli-tile bounding box.
    /// </summary>
    public void QueryBounds(
        int minXMilli,
        int minYMilli,
        int maxXMilli,
        int maxYMilli,
        List<UnitEntity> results,
        bool sortById = false)
    {
        results.Clear();
        if (_count == 0 || minXMilli > maxXMilli || minYMilli > maxYMilli)
        {
            return;
        }

        int minCx = ClampCellX(minXMilli);
        int maxCx = ClampCellX(maxXMilli);
        int minCy = ClampCellY(minYMilli);
        int maxCy = ClampCellY(maxYMilli);

        for (int cy = minCy; cy <= maxCy; cy++)
        {
            int rowOffset = cy * _cols;
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                for (int slot = _cellHead[rowOffset + cx]; slot != -1; slot = _next[slot])
                {
                    var unit = _entries[slot];
                    if (!unit.IsDestroyed &&
                        unit.Pos.X >= minXMilli && unit.Pos.X <= maxXMilli &&
                        unit.Pos.Y >= minYMilli && unit.Pos.Y <= maxYMilli)
                    {
                        results.Add(unit);
                    }
                }
            }
        }

        if (sortById && results.Count > 1)
        {
            InsertionSortById(results);
        }
    }

    private int ClampCellX(int milliX)
    {
        if (milliX <= 0) return 0;
        int c = milliX / _cellSizeMilli;
        return c >= _cols ? _cols - 1 : c;
    }

    private int ClampCellY(int milliY)
    {
        if (milliY <= 0) return 0;
        int c = milliY / _cellSizeMilli;
        return c >= _rows ? _rows - 1 : c;
    }

    private static void InsertionSortById(List<UnitEntity> list)
    {
        for (int i = 1; i < list.Count; i++)
        {
            var key = list[i];
            int keyId = key.Id;
            int j = i - 1;
            while (j >= 0 && list[j].Id > keyId)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }
}
