namespace Rts.Core.Progression;

/// <summary>
/// STUB: an entity that can be leveled through tiers. Implemented by both units and buildings.
/// </summary>
public interface ITierable
{
    int Id { get; }
    int OwnerId { get; }
    string DefId { get; }

    /// <summary>Current tier, starting at <see cref="TierSystem.BaseTier"/>.</summary>
    int Tier { get; }
}
