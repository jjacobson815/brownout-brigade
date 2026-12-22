using Rts.Core.Math;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;

namespace Rts.Core.Vision;

/// <summary>
/// Deterministic integer Fog of War updater with optional opaque-terrain line-of-sight raycasting
/// and per-player last-known enemy building memory maintenance.
/// </summary>
public static class VisionSystem
{
    public static void UpdateAll(
        IReadOnlyList<PlayerState> players,
        IReadOnlyDictionary<int, VisibilityGrid> gridsByPlayer,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        int milliPerTile)
    {
        for (int i = 0; i < players.Count; i++)
        {
            int playerId = players[i].PlayerId;
            if (gridsByPlayer.TryGetValue(playerId, out var grid))
            {
                UpdatePlayer(playerId, grid, units, buildings, map, milliPerTile);
            }
        }
    }

    public static void UpdatePlayer(
        int playerId,
        VisibilityGrid grid,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        int milliPerTile)
    {
        grid.DemoteVisibleToExplored();

        bool checkLos = map.HasOpaqueTerrain;

        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.IsDestroyed || unit.OwnerId != playerId)
            {
                continue;
            }

            Int2 origin = unit.Pos.ToTile(milliPerTile);
            // Nothing on the ground blocks the view from the air.
            StampCircle(grid, map, origin, unit.Def.SightRangeTiles, checkLos && !unit.IsAirborne);
        }

        for (int i = 0; i < buildings.Count; i++)
        {
            var building = buildings[i];
            if (building.IsDestroyed || building.OwnerId != playerId)
            {
                continue;
            }

            StampFootprintCircle(grid, map, building.OriginTile, building.Def.Footprint, building.Def.SightRangeTiles, checkLos);
        }

        UpdateRememberedBuildings(playerId, grid, buildings);
    }

    public static bool IsUnitVisibleTo(int viewerPlayerId, VisibilityGrid viewerGrid, UnitEntity unit, int milliPerTile)
    {
        if (unit.IsDestroyed)
        {
            return false;
        }
        if (unit.OwnerId == viewerPlayerId)
        {
            return true;
        }
        return IsSpotVisible(viewerGrid, unit.Pos, unit.IsAirborne, milliPerTile);
    }

    public static bool IsSpotVisible(VisibilityGrid viewerGrid, MilliPos pos, bool isAirborne, int milliPerTile)
    {
        Int2 tile = pos.ToTile(milliPerTile);
        return isAirborne ? viewerGrid.IsAirspaceVisible(tile) : viewerGrid.IsVisible(tile);
    }

    /// <summary>
    /// Finds where a unit is, or where it was when it died this tick. False if it died earlier.
    /// </summary>
    /// <param name="unit">The unit if it is alive.</param>
    internal static bool TryLocateUnit(
        int unitId,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<DestructionEventSnapshot> destroyed,
        out MilliPos pos,
        out bool isAirborne,
        out UnitEntity? unit)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].Id == unitId)
            {
                unit = units[i];
                pos = unit.Pos;
                isAirborne = unit.IsAirborne;
                return true;
            }
        }

        unit = null;
        for (int i = 0; i < destroyed.Count; i++)
        {
            if (destroyed[i].EntityId == unitId)
            {
                pos = destroyed[i].Pos;
                isAirborne = destroyed[i].AltitudeMilli > 0;
                return true;
            }
        }
        pos = default;
        isAirborne = false;
        return false;
    }

    public static bool IsBuildingVisibleTo(int viewerPlayerId, VisibilityGrid viewerGrid, BuildingEntity building)
    {
        if (building.IsDestroyed)
        {
            return false;
        }
        if (building.OwnerId == viewerPlayerId)
        {
            return true;
        }
        return viewerGrid.IsFootprintVisible(building.OriginTile, building.Def.Footprint);
    }

    /// <summary>
    /// Exact, symmetric integer line-of-sight check between two tile centers.
    /// Strictly intermediate opaque tiles block LOS; diagonal corner crossings are blocked when both
    /// corner-adjacent tiles are opaque (preventing corner-peeking through diagonal walls).
    /// The target tile itself is always revealed even if it is opaque.
    /// </summary>
    public static bool HasLineOfSight(GridMap map, Int2 from, Int2 to)
    {
        if (from == to)
        {
            return true;
        }

        int dx = System.Math.Abs(to.X - from.X);
        int dy = System.Math.Abs(to.Y - from.Y);
        int sx = to.X > from.X ? 1 : -1;
        int sy = to.Y > from.Y ? 1 : -1;

        if (dx == 0)
        {
            for (int y = from.Y + sy; y != to.Y; y += sy)
            {
                if (map.IsTerrainOpaque(new Int2(from.X, y)))
                {
                    return false;
                }
            }
            return true;
        }

        if (dy == 0)
        {
            for (int x = from.X + sx; x != to.X; x += sx)
            {
                if (map.IsTerrainOpaque(new Int2(x, from.Y)))
                {
                    return false;
                }
            }
            return true;
        }

        // Scaled Amanatides-Woo integer grid traversal (scaled by 2 * dx * dy).
        // Crossing positions (2k+1)/(2*dx) and (2m+1)/(2*dy) are symmetric under t -> 1 - t.
        int xCur = from.X;
        int yCur = from.Y;
        int tDeltaX = 2 * dy;
        int tDeltaY = 2 * dx;
        int tMaxX = dy;
        int tMaxY = dx;

        while (xCur != to.X || yCur != to.Y)
        {
            if (tMaxX < tMaxY)
            {
                xCur += sx;
                tMaxX += tDeltaX;
            }
            else if (tMaxY < tMaxX)
            {
                yCur += sy;
                tMaxY += tDeltaY;
            }
            else
            {
                // Exact tile-corner crossing: seal diagonal walls when both adjacent corner tiles are opaque.
                if (map.IsTerrainOpaque(new Int2(xCur + sx, yCur)) &&
                    map.IsTerrainOpaque(new Int2(xCur, yCur + sy)))
                {
                    return false;
                }
                xCur += sx;
                yCur += sy;
                tMaxX += tDeltaX;
                tMaxY += tDeltaY;
            }

            if (xCur == to.X && yCur == to.Y)
            {
                return true;
            }

            if (map.IsTerrainOpaque(new Int2(xCur, yCur)))
            {
                return false;
            }
        }

        return true;
    }

    private static void StampCircle(VisibilityGrid grid, GridMap map, Int2 origin, int radius, bool checkLos)
    {
        if (radius <= 0)
        {
            return;
        }

        int minX = IntMath.Max(0, origin.X - radius);
        int maxX = IntMath.Min(grid.Width - 1, origin.X + radius);
        int minY = IntMath.Max(0, origin.Y - radius);
        int maxY = IntMath.Min(grid.Height - 1, origin.Y + radius);
        long radiusSq = (long)radius * radius;

        for (int y = minY; y <= maxY; y++)
        {
            long dy = y - origin.Y;
            long dySq = dy * dy;
            for (int x = minX; x <= maxX; x++)
            {
                long dx = x - origin.X;
                if (dx * dx + dySq > radiusSq)
                {
                    continue;
                }

                if (!checkLos || HasLineOfSight(map, origin, new Int2(x, y)))
                {
                    grid.MarkVisibleUnchecked(x, y);
                }
            }
        }
    }

    private static void StampFootprintCircle(
        VisibilityGrid grid,
        GridMap map,
        Int2 originTile,
        Int2 footprint,
        int radius,
        bool checkLos)
    {
        if (radius <= 0 || footprint.X <= 0 || footprint.Y <= 0)
        {
            return;
        }

        int fpMaxX = originTile.X + footprint.X - 1;
        int fpMaxY = originTile.Y + footprint.Y - 1;

        int minX = IntMath.Max(0, originTile.X - radius);
        int maxX = IntMath.Min(grid.Width - 1, fpMaxX + radius);
        int minY = IntMath.Max(0, originTile.Y - radius);
        int maxY = IntMath.Min(grid.Height - 1, fpMaxY + radius);
        long radiusSq = (long)radius * radius;

        for (int y = minY; y <= maxY; y++)
        {
            int cy = IntMath.Clamp(y, originTile.Y, fpMaxY);
            long dy = y - cy;
            long dySq = dy * dy;

            for (int x = minX; x <= maxX; x++)
            {
                int cx = IntMath.Clamp(x, originTile.X, fpMaxX);
                long dx = x - cx;
                if (dx * dx + dySq > radiusSq)
                {
                    continue;
                }

                if (!checkLos || HasLineOfSight(map, new Int2(cx, cy), new Int2(x, y)))
                {
                    grid.MarkVisibleUnchecked(x, y);
                }
            }
        }
    }

    private static void UpdateRememberedBuildings(
        int playerId,
        VisibilityGrid grid,
        IReadOnlyList<BuildingEntity> buildings)
    {
        // Step 1: Evict remembered ghosts whose footprint is now visible if the building no longer exists.
        var remembered = grid.RememberedBuildings;
        for (int i = remembered.Count - 1; i >= 0; i--)
        {
            var entry = remembered[i];
            if (!grid.IsFootprintVisible(entry.OriginTile, entry.Footprint))
            {
                continue;
            }

            if (!HasLiveEnemyBuilding(buildings, entry.Id, playerId))
            {
                grid.RemoveRememberedAt(i);
            }
        }

        // Step 2: Upsert all currently visible live enemy buildings.
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.IsDestroyed || b.OwnerId == playerId)
            {
                continue;
            }

            if (grid.IsFootprintVisible(b.OriginTile, b.Def.Footprint))
            {
                grid.UpsertRememberedBuilding(new RememberedBuilding(
                    b.Id,
                    b.OwnerId,
                    b.DefId,
                    b.OriginTile,
                    b.Def.Footprint,
                    b.Hp,
                    b.MaxHp,
                    b.Def.ProvidesBuildRadius,
                    b.Def.ProducesCategory is not null,
                    b.Def.IsArmed));
            }
        }
    }

    private static bool HasLiveEnemyBuilding(IReadOnlyList<BuildingEntity> buildings, int buildingId, int viewerPlayerId)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.Id == buildingId && b.OwnerId != viewerPlayerId)
            {
                return true;
            }
        }
        return false;
    }
}
