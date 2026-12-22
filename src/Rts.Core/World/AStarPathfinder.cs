using Rts.Core.Math;

namespace Rts.Core.World;

/// <summary>
/// Deterministic 8-directional integer A* pathfinder with strict no-corner-cutting.
/// </summary>
public sealed class AStarPathfinder
{
    private const int CardinalCost = 10;
    private const int DiagonalCost = 14;

    private static readonly (int Dx, int Dy, int Cost, bool IsDiagonal)[] Directions =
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

    private int[] _gScore = Array.Empty<int>();
    private int[] _parent = Array.Empty<int>();
    private int[] _openGen = Array.Empty<int>();
    private int[] _closedGen = Array.Empty<int>();
    private int _generation = 1;
    private readonly List<HeapEntry> _heap = new(256);

    private readonly record struct HeapEntry(int Index, int F, int H, int Y, int X);

    public bool TryFindPath(
        IPassabilityMap map,
        Int2 start,
        Int2 goal,
        List<Int2> outputWaypoints,
        bool allowAdjacentToBlockedGoal = false)
    {
        outputWaypoints.Clear();

        if (!map.InBounds(start) || !map.InBounds(goal))
        {
            return false;
        }

        if (start == goal)
        {
            return map.IsPassable(start) || allowAdjacentToBlockedGoal;
        }

        if (!allowAdjacentToBlockedGoal && !map.IsPassable(goal))
        {
            return false;
        }

        if (allowAdjacentToBlockedGoal && start.ChebyshevDistance(goal) == 1 && map.IsPassable(start))
        {
            return true;
        }

        int totalCells = map.Width * map.Height;
        EnsureCapacity(totalCells);

        _generation++;
        if (_generation == int.MaxValue)
        {
            Array.Clear(_openGen);
            Array.Clear(_closedGen);
            _generation = 1;
        }

        int gen = _generation;
        _heap.Clear();

        int startIdx = map.ToIndex(start);
        int goalIdx = map.ToIndex(goal);

        _gScore[startIdx] = 0;
        _parent[startIdx] = -1;
        _openGen[startIdx] = gen;

        int startH = OctileHeuristic(start, goal);
        HeapPush(new HeapEntry(startIdx, startH, startH, start.Y, start.X));

        int reachedIdx = -1;

        while (_heap.Count > 0)
        {
            var current = HeapPop();
            int curIdx = current.Index;

            if (_closedGen[curIdx] == gen)
            {
                continue;
            }
            _closedGen[curIdx] = gen;

            var curTile = map.FromIndex(curIdx);
            if (curIdx == goalIdx || (allowAdjacentToBlockedGoal && curTile.ChebyshevDistance(goal) == 1))
            {
                reachedIdx = curIdx;
                break;
            }

            int curG = _gScore[curIdx];

            for (int d = 0; d < Directions.Length; d++)
            {
                var (dx, dy, stepCost, isDiagonal) = Directions[d];
                var nextTile = new Int2(curTile.X + dx, curTile.Y + dy);

                if (!map.IsPassable(nextTile))
                {
                    continue;
                }

                // Strict no corner-cutting: diagonal move requires both cardinal neighbors to be passable.
                if (isDiagonal)
                {
                    if (!map.IsPassable(new Int2(curTile.X + dx, curTile.Y)) ||
                        !map.IsPassable(new Int2(curTile.X, curTile.Y + dy)))
                    {
                        continue;
                    }
                }

                int nextIdx = map.ToIndex(nextTile);
                if (_closedGen[nextIdx] == gen)
                {
                    continue;
                }

                int tentativeG = curG + stepCost;
                if (_openGen[nextIdx] != gen || tentativeG < _gScore[nextIdx])
                {
                    _openGen[nextIdx] = gen;
                    _gScore[nextIdx] = tentativeG;
                    _parent[nextIdx] = curIdx;

                    int h = OctileHeuristic(nextTile, goal);
                    HeapPush(new HeapEntry(nextIdx, tentativeG + h, h, nextTile.Y, nextTile.X));
                }
            }
        }

        if (reachedIdx < 0)
        {
            return false;
        }

        int trace = reachedIdx;
        while (trace != -1 && trace != startIdx)
        {
            outputWaypoints.Add(map.FromIndex(trace));
            trace = _parent[trace];
        }
        outputWaypoints.Reverse();
        return true;
    }

    private static int OctileHeuristic(Int2 a, Int2 b)
    {
        int dx = IntMath.Abs(a.X - b.X);
        int dy = IntMath.Abs(a.Y - b.Y);
        int min = IntMath.Min(dx, dy);
        int max = IntMath.Max(dx, dy);
        return min * DiagonalCost + (max - min) * CardinalCost;
    }

    private void EnsureCapacity(int totalCells)
    {
        if (_gScore.Length >= totalCells) return;
        _gScore = new int[totalCells];
        _parent = new int[totalCells];
        _openGen = new int[totalCells];
        _closedGen = new int[totalCells];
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
        int c = a.F.CompareTo(b.F);
        if (c != 0) return c;
        c = a.H.CompareTo(b.H);
        if (c != 0) return c;
        c = a.Y.CompareTo(b.Y);
        if (c != 0) return c;
        return a.X.CompareTo(b.X);
    }
}
