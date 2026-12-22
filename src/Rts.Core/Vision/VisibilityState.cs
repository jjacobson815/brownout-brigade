namespace Rts.Core.Vision;

/// <summary>
/// Classic 3-state Fog of War visibility per tile for a player.
/// </summary>
public enum VisibilityState : byte
{
    Unexplored = 0,
    Explored = 1,
    Visible = 2
}
