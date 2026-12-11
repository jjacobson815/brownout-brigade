namespace Rts.Core.Simulation;

/// <summary>
/// Mutable simulation state owned by a single player.
/// </summary>
public sealed class PlayerState
{
    public int PlayerId { get; }
    public int Credits { get; internal set; }
    public int PowerProduced { get; internal set; }
    public int PowerConsumed { get; internal set; }
    public ProductionQueue BuildingQueue { get; } = new(ProductionTab.Buildings);
    public ProductionQueue VehicleQueue { get; } = new(ProductionTab.Vehicles);

    public bool IsLowPower => PowerConsumed > PowerProduced;

    public PlayerState(int playerId, int startingCredits)
    {
        PlayerId = playerId;
        Credits = startingCredits;
    }

    public ProductionQueue GetQueue(ProductionTab tab) =>
        tab == ProductionTab.Buildings ? BuildingQueue : VehicleQueue;
}
