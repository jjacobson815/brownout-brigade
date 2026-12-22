using Rts.Core.Math;

namespace Rts.Core.World;

/// <summary>
/// Which tiles can be walked on: either the truth (<see cref="GridMap"/>) or what one player knows of it.
/// </summary>
public interface IPassabilityMap
{
    int Width { get; }
    int Height { get; }

    /// <summary>Changes whenever any tile's passability does, so cached flow fields know when they are out of date.</summary>
    int TopologyVersion { get; }

    bool IsPassable(Int2 tile);
}

public static class PassabilityMapExtensions
{
    public static bool InBounds(this IPassabilityMap map, Int2 tile) =>
        tile.X >= 0 && tile.X < map.Width && tile.Y >= 0 && tile.Y < map.Height;

    /// <summary>Nearest tile on the map. Aircraft can swing out past the edge while turning.</summary>
    public static Int2 ClampToBounds(this IPassabilityMap map, Int2 tile) =>
        new(IntMath.Clamp(tile.X, 0, map.Width - 1), IntMath.Clamp(tile.Y, 0, map.Height - 1));

    public static int ToIndex(this IPassabilityMap map, Int2 tile) => tile.Y * map.Width + tile.X;

    public static Int2 FromIndex(this IPassabilityMap map, int index) => new(index % map.Width, index / map.Width);

    /// <summary>
    /// Finds the nearest passable tile to target within maxRadius (deterministic Y then X tie-break).
    /// </summary>
    public static Int2? FindNearestPassableTile(this IPassabilityMap map, Int2 target, int maxRadius = 10)
    {
        if (map.IsPassable(target))
        {
            return target;
        }

        Int2? best = null;
        long bestDistSq = long.MaxValue;

        for (int r = 1; r <= maxRadius; r++)
        {
            int minY = IntMath.Max(0, target.Y - r);
            int maxY = IntMath.Min(map.Height - 1, target.Y + r);
            int minX = IntMath.Max(0, target.X - r);
            int maxX = IntMath.Min(map.Width - 1, target.X + r);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var candidate = new Int2(x, y);
                    if (!map.IsPassable(candidate)) continue;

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
