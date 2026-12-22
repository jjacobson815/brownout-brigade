using Rts.Core.Math;

namespace Rts.Core.World;

/// <summary>
/// Cached integer Dijkstra integration field and discrete 8-way direction field for a single goal tile.
/// Obeys strict no-corner-cutting identical to <see cref="AStarPathfinder"/>.
/// </summary>
public sealed class FlowField
{
    public const int Unreachable = int.MaxValue;

    internal const int CardinalCost = 10;
    internal const int DiagonalCost = 14;

    internal static readonly (int Dx, int Dy, int Cost, bool IsDiagonal)[] Directions =
    [
        (0, -1, CardinalCost, false),
        (1, 0, CardinalCost, false),
        (0, 1, CardinalCost, false),
        (-1, 0, CardinalCost, false),
        (1, -1, DiagonalCost, true),
        (1, 1, DiagonalCost, true),
        (-1, 1, DiagonalCost, true),
        (-1, -1, DiagonalCost, true)
    ];

    internal readonly int[] Integration;
    internal readonly sbyte[] DirX;
    internal readonly sbyte[] DirY;

    public int Width { get; }
    public int Height { get; }
    public Int2 GoalTile { get; internal set; }
    public int TopologyVersion { get; internal set; }
    internal int LastUsedTick { get; set; }

    internal FlowField(int width, int height)
    {
        Width = width;
        Height = height;
        int cells = width * height;
        Integration = new int[cells];
        DirX = new sbyte[cells];
        DirY = new sbyte[cells];
    }

    public int GetIntegration(Int2 tile)
    {
        if (tile.X < 0 || tile.X >= Width || tile.Y < 0 || tile.Y >= Height)
        {
            return Unreachable;
        }
        return Integration[tile.Y * Width + tile.X];
    }

    public Int2 GetDirection(Int2 tile)
    {
        if (tile.X < 0 || tile.X >= Width || tile.Y < 0 || tile.Y >= Height)
        {
            return Int2.Zero;
        }
        int idx = tile.Y * Width + tile.X;
        return new Int2(DirX[idx], DirY[idx]);
    }

    /// <summary>
    /// Picks the best valid passable neighbor tile (strict no-corner-cutting) other than
    /// <paramref name="excludedNextTile"/>, used for deterministic anti-stuck sidesteps.
    /// </summary>
    public bool TryGetAlternateStep(Int2 tile, Int2 excludedNextTile, IPassabilityMap map, out Int2 nextTile)
    {
        nextTile = tile;
        if (!map.InBounds(tile))
        {
            return false;
        }

        int bestTotal = int.MaxValue;
        int bestNeighborCost = int.MaxValue;
        bool found = false;

        for (int d = 0; d < Directions.Length; d++)
        {
            var (dx, dy, stepCost, isDiagonal) = Directions[d];
            var candidate = new Int2(tile.X + dx, tile.Y + dy);
            if (candidate == excludedNextTile || !map.IsPassable(candidate))
            {
                continue;
            }

            if (isDiagonal &&
                (!map.IsPassable(new Int2(tile.X + dx, tile.Y)) ||
                 !map.IsPassable(new Int2(tile.X, tile.Y + dy))))
            {
                continue;
            }

            int neighborCost = Integration[candidate.Y * Width + candidate.X];
            if (neighborCost == Unreachable)
            {
                continue;
            }

            int total = neighborCost + stepCost;
            if (!found || total < bestTotal || (total == bestTotal && neighborCost < bestNeighborCost))
            {
                bestTotal = total;
                bestNeighborCost = neighborCost;
                nextTile = candidate;
                found = true;
            }
        }

        return found;
    }
}

/// <summary>
/// Topology-versioned bounded LRU cache of deterministic integer <see cref="FlowField"/>s.
/// Reuses field buffers across invalidations and evictions to avoid per-tick GC pressure.
/// </summary>
public sealed class FlowFieldCache
{
    public const int DefaultMaxEntries = 24;

    private readonly int _maxEntries;
    private readonly List<FlowField> _entries;
    private readonly Stack<FlowField> _pool;
    private readonly List<HeapEntry> _heap = new(256);
    private int[] _closedGen = Array.Empty<int>();
    private int _generation = 1;
    private int _cachedTopologyVersion = -1;
    private int _cachedWidth;
    private int _cachedHeight;

    private readonly record struct HeapEntry(int Index, int Dist, int Y, int X);

    public int CachedCount => _entries.Count;
    public int BuildCount { get; private set; }

    public FlowFieldCache(int maxEntries = DefaultMaxEntries)
    {
        if (maxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _maxEntries = maxEntries;
        _entries = new List<FlowField>(maxEntries);
        _pool = new Stack<FlowField>(maxEntries);
    }

    public FlowField GetOrBuild(IPassabilityMap map, Int2 goalTile, int currentTick)
    {
        if (map.Width != _cachedWidth || map.Height != _cachedHeight)
        {
            _entries.Clear();
            _pool.Clear();
            _cachedWidth = map.Width;
            _cachedHeight = map.Height;
            _cachedTopologyVersion = map.TopologyVersion;
        }
        else if (map.TopologyVersion != _cachedTopologyVersion)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                _pool.Push(_entries[i]);
            }
            _entries.Clear();
            _cachedTopologyVersion = map.TopologyVersion;
        }

        for (int i = 0; i < _entries.Count; i++)
        {
            var existing = _entries[i];
            if (existing.GoalTile == goalTile)
            {
                existing.LastUsedTick = currentTick;
                return existing;
            }
        }

        FlowField field;
        if (_pool.Count > 0)
        {
            field = _pool.Pop();
            _entries.Add(field);
        }
        else if (_entries.Count < _maxEntries)
        {
            field = new FlowField(map.Width, map.Height);
            _entries.Add(field);
        }
        else
        {
            int victimIdx = FindEvictionIndex();
            field = _entries[victimIdx];
        }

        BuildInto(field, map, goalTile, currentTick);
        BuildCount++;
        return field;
    }

    private int FindEvictionIndex()
    {
        int bestIdx = 0;
        var best = _entries[0];
        for (int i = 1; i < _entries.Count; i++)
        {
            var cur = _entries[i];
            if (cur.LastUsedTick < best.LastUsedTick ||
                (cur.LastUsedTick == best.LastUsedTick &&
                 (cur.GoalTile.Y < best.GoalTile.Y ||
                  (cur.GoalTile.Y == best.GoalTile.Y && cur.GoalTile.X < best.GoalTile.X))))
            {
                bestIdx = i;
                best = cur;
            }
        }
        return bestIdx;
    }

    private void BuildInto(FlowField field, IPassabilityMap map, Int2 goalTile, int currentTick)
    {
        int width = map.Width;
        int height = map.Height;
        int totalCells = width * height;

        Array.Fill(field.Integration, FlowField.Unreachable);
        Array.Clear(field.DirX);
        Array.Clear(field.DirY);
        field.GoalTile = goalTile;
        field.TopologyVersion = map.TopologyVersion;
        field.LastUsedTick = currentTick;

        if (!map.InBounds(goalTile) || !map.IsPassable(goalTile))
        {
            return;
        }

        if (_closedGen.Length < totalCells)
        {
            _closedGen = new int[totalCells];
        }

        _generation++;
        if (_generation == int.MaxValue)
        {
            Array.Clear(_closedGen);
            _generation = 1;
        }

        int gen = _generation;
        _heap.Clear();

        int goalIdx = map.ToIndex(goalTile);
        field.Integration[goalIdx] = 0;
        HeapPush(new HeapEntry(goalIdx, 0, goalTile.Y, goalTile.X));

        var directions = FlowField.Directions;

        while (_heap.Count > 0)
        {
            var cur = HeapPop();
            int curIdx = cur.Index;
            if (_closedGen[curIdx] == gen)
            {
                continue;
            }
            _closedGen[curIdx] = gen;

            int curDist = cur.Dist;
            int cx = cur.X;
            int cy = cur.Y;

            for (int d = 0; d < directions.Length; d++)
            {
                var (dx, dy, stepCost, isDiagonal) = directions[d];
                int nx = cx + dx;
                int ny = cy + dy;
                var nextTile = new Int2(nx, ny);
                if (!map.IsPassable(nextTile))
                {
                    continue;
                }

                // Strict no-corner-cutting: diagonal transitions require both cardinal neighbors passable.
                if (isDiagonal &&
                    (!map.IsPassable(new Int2(cx + dx, cy)) ||
                     !map.IsPassable(new Int2(cx, cy + dy))))
                {
                    continue;
                }

                int nextIdx = ny * width + nx;
                if (_closedGen[nextIdx] == gen)
                {
                    continue;
                }

                int nextDist = curDist + stepCost;
                if (nextDist < field.Integration[nextIdx])
                {
                    field.Integration[nextIdx] = nextDist;
                    HeapPush(new HeapEntry(nextIdx, nextDist, ny, nx));
                }
            }
        }

        // Compute optimal acyclic direction per reachable tile (strict no-corner-cutting).
        for (int y = 0; y < height; y++)
        {
            int rowOffset = y * width;
            for (int x = 0; x < width; x++)
            {
                int idx = rowOffset + x;
                int curCost = field.Integration[idx];
                if (idx == goalIdx || curCost == FlowField.Unreachable)
                {
                    continue;
                }

                int bestTotal = int.MaxValue;
                int bestNeighborCost = int.MaxValue;
                sbyte bestDx = 0;
                sbyte bestDy = 0;

                for (int d = 0; d < directions.Length; d++)
                {
                    var (dx, dy, stepCost, isDiagonal) = directions[d];
                    int nx = x + dx;
                    int ny = y + dy;
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    int nextIdx = ny * width + nx;
                    int neighborCost = field.Integration[nextIdx];
                    if (neighborCost >= curCost)
                    {
                        continue;
                    }

                    if (isDiagonal &&
                        (!map.IsPassable(new Int2(x + dx, y)) ||
                         !map.IsPassable(new Int2(x, y + dy))))
                    {
                        continue;
                    }

                    // Prefer minimum total path cost (guaranteed optimal), breaking ties by lower
                    // neighbor cost so open ground flows diagonally instead of staircasing.
                    int total = neighborCost + stepCost;
                    if (total < bestTotal || (total == bestTotal && neighborCost < bestNeighborCost))
                    {
                        bestTotal = total;
                        bestNeighborCost = neighborCost;
                        bestDx = (sbyte)dx;
                        bestDy = (sbyte)dy;
                    }
                }

                field.DirX[idx] = bestDx;
                field.DirY[idx] = bestDy;
            }
        }
    }

    private void HeapPush(HeapEntry entry)
    {
        _heap.Add(entry);
        int i = _heap.Count - 1;
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (CompareEntries(_heap[i], _heap[p]) >= 0) break;
            (_heap[i], _heap[p]) = (_heap[p], _heap[i]);
            i = p;
        }
    }

    private HeapEntry HeapPop()
    {
        var root = _heap[0];
        int last = _heap.Count - 1;
        _heap[0] = _heap[last];
        _heap.RemoveAt(last);

        int i = 0;
        int count = _heap.Count;
        while (true)
        {
            int left = (i << 1) + 1;
            int right = left + 1;
            int smallest = i;

            if (left < count && CompareEntries(_heap[left], _heap[smallest]) < 0)
            {
                smallest = left;
            }
            if (right < count && CompareEntries(_heap[right], _heap[smallest]) < 0)
            {
                smallest = right;
            }
            if (smallest == i) break;

            (_heap[i], _heap[smallest]) = (_heap[smallest], _heap[i]);
            i = smallest;
        }

        return root;
    }

    private static int CompareEntries(HeapEntry a, HeapEntry b)
    {
        int c = a.Dist.CompareTo(b.Dist);
        if (c != 0) return c;
        c = a.Y.CompareTo(b.Y);
        if (c != 0) return c;
        return a.X.CompareTo(b.X);
    }
}
