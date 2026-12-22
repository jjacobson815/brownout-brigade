using Rts.Core.Math;

namespace Rts.Core.Vision;

/// <summary>
/// Frozen last-seen snapshot of an enemy building retained while its footprint is in explored fog.
/// Stored as a value type to keep per-tick vision updates zero-allocation.
/// </summary>
public readonly record struct RememberedBuilding(
    int Id,
    int OwnerId,
    string DefId,
    Int2 OriginTile,
    Int2 Footprint,
    int Hp,
    int MaxHp,
    bool ProvidesBuildRadius,
    bool IsProducer,
    bool IsArmed);
