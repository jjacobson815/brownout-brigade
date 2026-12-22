using Rts.Core.Math;
using Rts.Core.World;

namespace Rts.Core.Vision;

/// <summary>
/// The ground as one player knows it: terrain, their own buildings, enemy buildings they have seen, and ore as last seen.
/// Orders and paths go by this rather than the real map, so that nothing a unit does gives away what is hidden in fog.
/// </summary>
public sealed class PlayerMap : IPassabilityMap
{
    private readonly GridMap _map;
    private readonly int[] _ore;
    private bool[] _blocked;
    private bool[] _previousBlocked;

    public int Width => _map.Width;
    public int Height => _map.Height;
    public int TopologyVersion { get; private set; }
    public FlowFieldCache FlowFields { get; } = new();

    /// <summary>Last-seen ore per tile in row-major order.</summary>
    public ReadOnlySpan<int> RawOre => _ore;

    public PlayerMap(GridMap map)
    {
        _map = map;
        _ore = new int[map.Width * map.Height];
        _blocked = new bool[_ore.Length];
        _previousBlocked = new bool[_ore.Length];
    }

    public bool IsPassable(Int2 tile) => this.InBounds(tile) && !_blocked[this.ToIndex(tile)];

    public int GetOre(Int2 tile) => this.InBounds(tile) ? _ore[this.ToIndex(tile)] : 0;

    /// <summary>
    /// Nearest tile with ore the player knows of, breaking ties deterministically by Y then X.
    /// </summary>
    public Int2? FindNearestOreTile(Int2 fromTile)
    {
        Int2? best = null;
        long bestDistSq = long.MaxValue;
        for (int i = 0; i < _ore.Length; i++)
        {
            if (_ore[i] <= 0 || _blocked[i])
            {
                continue;
            }

            Int2 candidate = this.FromIndex(i);
            long distSq = fromTile.DistanceSquared(candidate);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = candidate;
            }
        }
        return best;
    }

    /// <summary>Brings everything in line with what the player sees and remembers now.</summary>
    internal void Update(int playerId, VisibilityGrid grid, IReadOnlyList<BuildingEntity> buildings)
    {
        (_blocked, _previousBlocked) = (_previousBlocked, _blocked);
        _map.CopyTerrainBlockedTo(_blocked);
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.OwnerId == playerId && !b.IsDestroyed)
            {
                BlockFootprint(b.OriginTile, b.Def.Footprint);
            }
        }

        // Memory includes the enemy buildings in view.
        var remembered = grid.RememberedBuildings;
        for (int i = 0; i < remembered.Count; i++)
        {
            BlockFootprint(remembered[i].OriginTile, remembered[i].Footprint);
        }

        if (!_blocked.AsSpan().SequenceEqual(_previousBlocked))
        {
            TopologyVersion++;
        }

        var states = grid.RawStates;
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i] == (byte)VisibilityState.Visible)
            {
                _ore[i] = _map.GetOre(this.FromIndex(i));
            }
        }
    }

    internal void Clear() => Array.Clear(_ore);

    private void BlockFootprint(Int2 origin, Int2 footprint)
    {
        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                var tile = new Int2(origin.X + dx, origin.Y + dy);
                if (this.InBounds(tile))
                {
                    _blocked[this.ToIndex(tile)] = true;
                }
            }
        }
    }
}
