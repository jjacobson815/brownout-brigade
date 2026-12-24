namespace Rts.Core.Missions;

public enum MissionGoalRole
{
    Win = 0,
    Fail = 1
}

public enum MissionGoalStatus
{
    Pending = 0,
    Completed = 1,
    Failed = 2
}

/// <summary>
/// Viewer-safe read-only snapshot of a single mission goal.
/// Progress numbers are only populated for public or viewer-owned metrics and never expose
/// hidden enemy counts, health, or coordinates.
/// </summary>
public sealed record MissionGoalSnapshot(
    string Id,
    string Description,
    MissionGoalRole Role,
    MissionGoalStatus Status,
    int? CurrentValue = null,
    int? TargetValue = null);

/// <summary>
/// Viewer-safe read-only snapshot of the active mission state for HUD and tests.
/// </summary>
public sealed record MissionSnapshot(
    string MissionId,
    string Name,
    string Summary,
    int CurrentTick,
    IReadOnlyList<MissionGoalSnapshot> Goals);
