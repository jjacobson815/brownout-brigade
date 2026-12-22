using Rts.Core.Math;
using Rts.Core.Progression;
using Rts.Core.Rules;

namespace Rts.Core.World;

/// <summary>
/// Authoritative simulation state for a placed building.
/// </summary>
public sealed class BuildingEntity : ITierable
{
    public int Id { get; }
    public int OwnerId { get; }
    public string DefId { get; }
    public BuildingDef Def { get; }
    public Int2 OriginTile { get; }
    public int Hp { get; internal set; }
    public int MaxHp => Def.MaxHp;
    public bool IsDestroyed => Hp <= 0;

    public int Tier { get; internal set; } = TierSystem.BaseTier;

    public bool IsRepairing { get; internal set; }
    public bool IsRepairPausedNoCredits { get; internal set; }
    internal int RepairHpRestored { get; set; }
    internal int RepairCreditsSpent { get; set; }

    /// <summary>Player-chosen destination for completed units. Null means they stay at <see cref="RallyTile"/>.</summary>
    public Int2? RallyPoint { get; internal set; }
    public bool IsPrimary { get; internal set; }

    public int ReloadCooldownTicks { get; internal set; }
    public int? TargetEntityId { get; internal set; }

    /// <summary>Where an armed building's weapon points. It stays put when there is nothing to shoot at.</summary>
    public Heading AimHeading { get; internal set; } = Heading.South;

    /// <summary>Set when the owner sold it, so its removal is not mistaken for destruction.</summary>
    internal bool IsSold { get; set; }

    public Int2 DockTile => Def.DockOffset is { } d ? OriginTile + d : OriginTile;

    /// <summary>Exit tile where completed units spawn.</summary>
    public Int2 RallyTile => Def.RallyOffset is { } r ? OriginTile + r : OriginTile;

    public BuildingEntity(int id, int ownerId, string defId, BuildingDef def, Int2 originTile)
    {
        Id = id;
        OwnerId = ownerId;
        DefId = defId;
        Def = def;
        OriginTile = originTile;
        Hp = def.MaxHp;
    }

    public MilliPos CenterPos(int milliPerTile)
    {
        return new MilliPos(
            OriginTile.X * milliPerTile + (Def.Footprint.X * milliPerTile) / 2,
            OriginTile.Y * milliPerTile + (Def.Footprint.Y * milliPerTile) / 2);
    }

    public MilliPos NearestPointMilli(MilliPos from, int milliPerTile)
    {
        int minX = OriginTile.X * milliPerTile;
        int maxX = (OriginTile.X + Def.Footprint.X) * milliPerTile;
        int minY = OriginTile.Y * milliPerTile;
        int maxY = (OriginTile.Y + Def.Footprint.Y) * milliPerTile;

        int cx = IntMath.Clamp(from.X, minX, maxX);
        int cy = IntMath.Clamp(from.Y, minY, maxY);
        return new MilliPos(cx, cy);
    }

    public long MinTileDistanceSquaredToFootprint(Int2 otherOrigin, Int2 otherFootprint)
    {
        int aMinX = OriginTile.X;
        int aMaxX = OriginTile.X + Def.Footprint.X - 1;
        int aMinY = OriginTile.Y;
        int aMaxY = OriginTile.Y + Def.Footprint.Y - 1;

        int bMinX = otherOrigin.X;
        int bMaxX = otherOrigin.X + otherFootprint.X - 1;
        int bMinY = otherOrigin.Y;
        int bMaxY = otherOrigin.Y + otherFootprint.Y - 1;

        long dx = 0;
        if (bMaxX < aMinX) dx = aMinX - bMaxX;
        else if (bMinX > aMaxX) dx = bMinX - aMaxX;

        long dy = 0;
        if (bMaxY < aMinY) dy = aMinY - bMaxY;
        else if (bMinY > aMaxY) dy = bMinY - aMaxY;

        return dx * dx + dy * dy;
    }
}
