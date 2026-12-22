using Rts.Core.Math;
using Rts.Core.Rules;

namespace Rts.Core.Units;

/// <summary>
/// A bomb in the air. Its path is fixed at release, so it lands even if the jet that dropped it is shot down.
/// </summary>
public sealed class BombEntity
{
    public int Id { get; }
    public int OwnerId { get; }
    public BombDef Def { get; }
    public MilliPos ReleasePos { get; }
    public MilliPos ImpactPos { get; }
    public int ReleaseAltitudeMilli { get; }
    public int ReleasedAtTick { get; }
    public int ImpactTick => ReleasedAtTick + Def.FallTicks;

    public BombEntity(
        int id, int ownerId, BombDef def, MilliPos releasePos, MilliPos impactPos, int releaseAltitudeMilli, int releasedAtTick)
    {
        Id = id;
        OwnerId = ownerId;
        Def = def;
        ReleasePos = releasePos;
        ImpactPos = impactPos;
        ReleaseAltitudeMilli = releaseAltitudeMilli;
        ReleasedAtTick = releasedAtTick;
    }

    /// <summary>Position after falling for a number of ticks: steady forward, accelerating downward.</summary>
    public (MilliPos Pos, int AltitudeMilli) At(int fallenTicks)
    {
        long t = IntMath.Clamp(fallenTicks, 0, Def.FallTicks);
        long total = Def.FallTicks;
        var pos = new MilliPos(
            ReleasePos.X + (int)((ImpactPos.X - ReleasePos.X) * t / total),
            ReleasePos.Y + (int)((ImpactPos.Y - ReleasePos.Y) * t / total));
        return (pos, (int)(ReleaseAltitudeMilli * (total * total - t * t) / (total * total)));
    }
}
