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
    public ProductionQueue InfantryQueue { get; } = new(ProductionTab.Infantry);
    public ProductionQueue DefenseQueue { get; } = new(ProductionTab.Defenses);
    public ProductionQueue AircraftQueue { get; } = new(ProductionTab.Aircraft);

    /// <summary>All production queues in the order they are stepped (and so draw on credits) each tick.</summary>
    public IReadOnlyList<ProductionQueue> Queues { get; }

    /// <summary>True once eliminated. Commands from a defeated player are ignored.</summary>
    public bool IsDefeated { get; internal set; }

    internal bool HasOwnedBuilding { get; set; }
    internal bool HasOwnedUnit { get; set; }

    /// <summary>How many entity IDs this player has used up.</summary>
    internal int EntitiesCreated { get; set; }

    public bool IsLowPower => PowerConsumed > PowerProduced;

    public PlayerState(int playerId, int startingCredits)
    {
        PlayerId = playerId;
        Credits = startingCredits;
        Queues = [BuildingQueue, VehicleQueue, InfantryQueue, DefenseQueue, AircraftQueue];
    }

    public ProductionQueue GetQueue(ProductionTab tab) => tab switch
    {
        ProductionTab.Buildings => BuildingQueue,
        ProductionTab.Vehicles => VehicleQueue,
        ProductionTab.Infantry => InfantryQueue,
        ProductionTab.Defenses => DefenseQueue,
        ProductionTab.Aircraft => AircraftQueue,
        _ => throw new ArgumentOutOfRangeException(nameof(tab), tab, "Unknown production tab.")
    };
}
