using Rts.Core.Math;

namespace Rts.Core.Vision;

/// <summary>
/// Deterministic per-player 2D visibility grid and last-known enemy building memory.
/// Uses a flat row-major byte array matching <see cref="World.GridMap"/> indexing for zero-allocation tick updates.
/// </summary>
public sealed class VisibilityGrid
{
    private readonly byte[] _states;
    private readonly List<RememberedBuilding> _rememberedBuildings = new();

    public int Width { get; }
    public int Height { get; }

    /// <summary>Zero-allocation view of raw tile visibility bytes in row-major order.</summary>
    public ReadOnlySpan<byte> RawStates => _states;

    /// <summary>Last-known enemy buildings sorted deterministically by ascending building ID.</summary>
    public IReadOnlyList<RememberedBuilding> RememberedBuildings => _rememberedBuildings;

    public VisibilityGrid(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

        Width = width;
        Height = height;
        _states = new byte[width * height];
    }

    public bool InBounds(Int2 tile) =>
        tile.X >= 0 && tile.X < Width && tile.Y >= 0 && tile.Y < Height;

    public VisibilityState GetState(Int2 tile) =>
        InBounds(tile) ? (VisibilityState)_states[tile.Y * Width + tile.X] : VisibilityState.Unexplored;

    public VisibilityState GetState(int x, int y) =>
        x >= 0 && x < Width && y >= 0 && y < Height
            ? (VisibilityState)_states[y * Width + x]
            : VisibilityState.Unexplored;

    public bool IsVisible(Int2 tile) =>
        InBounds(tile) && _states[tile.Y * Width + tile.X] == (byte)VisibilityState.Visible;

    /// <summary>
    /// Like <see cref="IsVisible"/>, but judges a position past the map edge by the nearest tile on the map, so aircraft
    /// cannot hide out there.
    /// </summary>
    public bool IsAirspaceVisible(Int2 tile) =>
        IsVisible(new Int2(IntMath.Clamp(tile.X, 0, Width - 1), IntMath.Clamp(tile.Y, 0, Height - 1)));

    public bool IsExplored(Int2 tile) =>
        InBounds(tile) && _states[tile.Y * Width + tile.X] != (byte)VisibilityState.Unexplored;

    /// <summary>
    /// Returns true if at least one tile of the footprint is currently <see cref="VisibilityState.Visible"/>.
    /// </summary>
    public bool IsFootprintVisible(Int2 originTile, Int2 footprint)
    {
        int minX = IntMath.Max(0, originTile.X);
        int minY = IntMath.Max(0, originTile.Y);
        int maxX = IntMath.Min(Width - 1, originTile.X + footprint.X - 1);
        int maxY = IntMath.Min(Height - 1, originTile.Y + footprint.Y - 1);

        for (int y = minY; y <= maxY; y++)
        {
            int rowOffset = y * Width;
            for (int x = minX; x <= maxX; x++)
            {
                if (_states[rowOffset + x] == (byte)VisibilityState.Visible)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Returns true if every tile of the footprint is on the map and currently visible.</summary>
    public bool IsWholeFootprintVisible(Int2 originTile, Int2 footprint)
    {
        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                if (!IsVisible(new Int2(originTile.X + dx, originTile.Y + dy)))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Looks up a remembered enemy building by ID in O(log N) without allocations.
    /// </summary>
    public bool TryGetRememberedBuilding(int buildingId, out RememberedBuilding remembered)
    {
        int idx = BinarySearchRemembered(buildingId);
        if (idx >= 0)
        {
            remembered = _rememberedBuildings[idx];
            return true;
        }

        remembered = default;
        return false;
    }

    /// <summary>
    /// Creates an immutable defensive copy of all tile visibility states for snapshot export.
    /// </summary>
    public VisibilityState[] CopyStates()
    {
        var copy = new VisibilityState[_states.Length];
        for (int i = 0; i < _states.Length; i++)
        {
            copy[i] = (VisibilityState)_states[i];
        }
        return copy;
    }

    internal void Clear()
    {
        Array.Clear(_states);
        _rememberedBuildings.Clear();
    }

    internal void DemoteVisibleToExplored()
    {
        for (int i = 0; i < _states.Length; i++)
        {
            if (_states[i] == (byte)VisibilityState.Visible)
            {
                _states[i] = (byte)VisibilityState.Explored;
            }
        }
    }

    internal void MarkVisibleUnchecked(int x, int y)
    {
        _states[y * Width + x] = (byte)VisibilityState.Visible;
    }

    internal void UpsertRememberedBuilding(in RememberedBuilding entry)
    {
        int idx = BinarySearchRemembered(entry.Id);
        if (idx >= 0)
        {
            _rememberedBuildings[idx] = entry;
        }
        else
        {
            _rememberedBuildings.Insert(~idx, entry);
        }
    }

    internal void RemoveRememberedAt(int index)
    {
        _rememberedBuildings.RemoveAt(index);
    }

    private int BinarySearchRemembered(int buildingId)
    {
        int lo = 0;
        int hi = _rememberedBuildings.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int midId = _rememberedBuildings[mid].Id;
            if (midId == buildingId)
            {
                return mid;
            }
            if (midId < buildingId)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return ~lo;
    }
}
