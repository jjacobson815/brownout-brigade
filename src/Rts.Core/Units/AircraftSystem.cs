using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <summary>
/// Flies aircraft: pads, take-off, bombing runs, landing and rearming. Aircraft ignore ground paths and collisions, and
/// only ever react to what their owner can see.
/// </summary>
public static class AircraftSystem
{
    /// <summary>
    /// Sends jets to bomb one spot or target. Parked jets leave one after another so they arrive in line, and finish
    /// rearming first. A jet already in the air breaks off what it was doing, unless it is told the same thing again.
    /// </summary>
    public static void AssignStrike(IReadOnlyList<UnitEntity> jets, StrikeOrder strike)
    {
        // Jets already waiting to leave keep their place in line, however often the order changes.
        int nextDelay = 0;
        for (int i = 0; i < jets.Count; i++)
        {
            if (jets[i].Aircraft is { Phase: AircraftPhase.Parked, Strike: not null } waiting)
            {
                nextDelay = IntMath.Max(nextDelay, waiting.LaunchDelayTicks + jets[i].Def.Aircraft!.TakeoffIntervalTicks);
            }
        }

        for (int i = 0; i < jets.Count; i++)
        {
            var jet = jets[i];
            if (jet.Aircraft is not { } air || (air.Strike is { } current && current.IsSameOrderAs(strike)))
            {
                continue;
            }

            if (air.Phase == AircraftPhase.Parked && air.Strike is null)
            {
                air.LaunchDelayTicks = nextDelay;
                nextDelay += jet.Def.Aircraft!.TakeoffIntervalTicks;
            }
            else if (air.Phase == AircraftPhase.BombRun)
            {
                air.Phase = AircraftPhase.Inbound;
            }
            air.Strike = strike;
        }
    }

    /// <summary>Calls off a strike. Bombs that have not been released are kept, and the jet goes home.</summary>
    public static void CancelStrike(AircraftState air)
    {
        air.Strike = null;
        if (air.Phase == AircraftPhase.BombRun)
        {
            air.Phase = AircraftPhase.Returning;
        }
    }

    /// <summary>Puts a new jet on a pad at the given airfield. False when every pad is taken.</summary>
    public static bool TryPark(UnitEntity jet, BuildingEntity airfield, IReadOnlyList<UnitEntity> units, int milliPerTile)
    {
        var air = jet.Aircraft!;
        if (!TryReservePad(jet, air, airfield, units, milliPerTile))
        {
            return false;
        }
        air.Phase = AircraftPhase.Parked;
        air.AltitudeMilli = air.PrevAltitudeMilli = 0;
        air.SpeedMilli = 0;
        jet.Pos = jet.PrevPos = air.HomePos;
        return true;
    }

    /// <summary>
    /// The airfield a new jet should appear at: the preferred one if it has room, else the lowest ID that does.
    /// </summary>
    public static BuildingEntity? FindAirfieldWithFreePad(
        int playerId,
        BuildingEntity? preferred,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyList<UnitEntity> units)
    {
        if (preferred is not null && IsUsableAirfield(preferred, playerId) && FindFreePad(preferred, units) >= 0)
        {
            return preferred;
        }

        BuildingEntity? best = null;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (IsUsableAirfield(b, playerId) && (best is null || b.Id < best.Id) && FindFreePad(b, units) >= 0)
            {
                best = b;
            }
        }
        return best;
    }

    public static int CountPads(int playerId, IReadOnlyList<BuildingEntity> buildings)
    {
        int count = 0;
        for (int i = 0; i < buildings.Count; i++)
        {
            if (IsUsableAirfield(buildings[i], playerId))
            {
                count += buildings[i].Def.Pads.Count;
            }
        }
        return count;
    }

    public static int CountAircraft(int playerId, IReadOnlyList<UnitEntity> units)
    {
        int count = 0;
        for (int i = 0; i < units.Count; i++)
        {
            if (!units[i].IsDestroyed && units[i].OwnerId == playerId && units[i].Aircraft is not null)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// True while a jet of the player is without a pad. New jets wait for it to get one first, as it cannot stay up forever.
    /// </summary>
    public static bool HasHomelessJet(int playerId, IReadOnlyList<UnitEntity> units, IReadOnlyList<BuildingEntity> buildings)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (!units[i].IsDestroyed && units[i].OwnerId == playerId && units[i].Aircraft is { } air &&
                !HasUsableHome(air, playerId, buildings))
            {
                return true;
            }
        }
        return false;
    }

    public static void Step(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        int milliPerTile,
        int currentTick,
        Func<int, int> allocateEntityId,
        List<BombEntity> bombs)
    {
        for (int i = 0; i < units.Count; i++)
        {
            var jet = units[i];
            if (jet.IsDestroyed || jet.Aircraft is not { } air)
            {
                continue;
            }

            UpdateHome(jet, air, buildings, units, milliPerTile);
            if (jet.IsDestroyed)
            {
                continue;
            }
            if (air.BombCooldownTicks > 0)
            {
                air.BombCooldownTicks--;
            }

            switch (air.Phase)
            {
                case AircraftPhase.Parked:
                    StepParked(jet, air);
                    break;
                case AircraftPhase.TakingOff:
                    StepTakeoff(jet, air);
                    break;
                case AircraftPhase.BombRun:
                    StepBombRun(jet, air, currentTick, allocateEntityId, bombs);
                    break;
                case AircraftPhase.Landing:
                    StepLanding(jet, air);
                    break;
                default:
                    StepCruise(jet, air, currentTick, allocateEntityId, bombs);
                    break;
            }
        }
    }

    /// <summary>
    /// Keeps a pad reserved. A jet whose airfield is gone takes the nearest free pad it can find, and crashes if it stays
    /// without one for too long.
    /// </summary>
    private static void UpdateHome(
        UnitEntity jet,
        AircraftState air,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyList<UnitEntity> units,
        int milliPerTile)
    {
        if (HasUsableHome(air, jet.OwnerId, buildings))
        {
            return;
        }
        air.HomeAirfieldId = null;

        BuildingEntity? nearest = null;
        long nearestDistSq = long.MaxValue;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!IsUsableAirfield(b, jet.OwnerId))
            {
                continue;
            }

            long distSq = jet.Pos.DistanceSquared(b.CenterPos(milliPerTile));
            if ((distSq < nearestDistSq || (distSq == nearestDistSq && b.Id < nearest!.Id)) && FindFreePad(b, units) >= 0)
            {
                nearest = b;
                nearestDistSq = distSq;
            }
        }

        if (nearest is not null && TryReservePad(jet, air, nearest, units, milliPerTile))
        {
            return;
        }

        air.HomelessTicks++;
        if (air.HomelessTicks > jet.Def.Aircraft!.MaxHomelessTicks)
        {
            jet.Hp = 0;
        }
    }

    /// <summary>
    /// Follows each strike's target, using only what the jet's owner can see once everything has moved. A unit that slips into
    /// fog is bombed where it was last seen; a target seen to be gone, or a jet that has taken off, ends the strike.
    /// </summary>
    /// <param name="destroyed">Everything that died this tick.</param>
    public static void TrackTargets(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<DestructionEventSnapshot> destroyed,
        IReadOnlyDictionary<int, VisibilityGrid> visibilityByPlayer,
        int milliPerTile)
    {
        for (int i = 0; i < units.Count; i++)
        {
            var jet = units[i];
            if (jet.Aircraft is not { Strike: { TargetId: { } targetId } strike } air || air.Phase == AircraftPhase.BombRun)
            {
                continue;
            }

            var ownerGrid = visibilityByPlayer[jet.OwnerId];
            if (strike.TargetIsBuilding)
            {
                // Memory covers buildings in view too, and drops one only once its spot has been seen empty.
                if (!ownerGrid.TryGetRememberedBuilding(targetId, out _))
                {
                    CancelStrike(air);
                }
                continue;
            }

            if (VisionSystem.TryLocateUnit(targetId, units, destroyed, out var pos, out bool isAirborne, out var target) &&
                VisionSystem.IsSpotVisible(ownerGrid, pos, isAirborne, milliPerTile))
            {
                if (target is null || isAirborne)
                {
                    CancelStrike(air);
                }
                else
                {
                    air.Strike = Follow(jet, air, strike, pos);
                }
            }
            else if (!strike.IsTargetLost)
            {
                air.Strike = strike with { Aim = strike.TargetPos, IsTargetLost = true };
            }
        }
    }

    /// <summary>
    /// Aims ahead of a moving target. One that keeps doubling back would throw a long lead off forever, so the lead shrinks
    /// away when the jet has been close for a while without getting lined up.
    /// </summary>
    private static StrikeOrder Follow(UnitEntity jet, AircraftState air, StrikeOrder strike, MilliPos targetPos)
    {
        const int maxApproachTicks = 40;
        const int patienceTicks = 200;

        int approachTicks = jet.Pos.Distance(targetPos) / jet.Def.SpeedMilliPerTick;
        int chaseTicks = strike.ChaseTicks;
        if (air.Phase == AircraftPhase.Inbound && approachTicks < maxApproachTicks && chaseTicks < patienceTicks)
        {
            chaseTicks++;
        }

        MilliPos aim = targetPos;
        if (!strike.IsTargetLost) // else just spotted again, so its movement is unknown
        {
            int leadTicks = (IntMath.Min(maxApproachTicks, approachTicks) + jet.Def.Bomb!.FallTicks) *
                            (patienceTicks - chaseTicks) / patienceTicks;
            MilliPos step = targetPos - strike.TargetPos;
            aim = new MilliPos(targetPos.X + step.X * leadTicks, targetPos.Y + step.Y * leadTicks);
        }
        return strike with { TargetPos = targetPos, Aim = aim, IsTargetLost = false, ChaseTicks = chaseTicks };
    }

    private static void StepParked(UnitEntity jet, AircraftState air)
    {
        var def = jet.Def.Aircraft!;
        if (air.HomeAirfieldId is null || jet.Pos != air.HomePos)
        {
            // The airfield is gone, so get off the ground even with nowhere to go yet.
            air.RearmTicks = 0;
            air.Phase = AircraftPhase.TakingOff;
            StepTakeoff(jet, air);
            return;
        }

        if (air.Ammo < def.MaxAmmo)
        {
            if (++air.RearmTicks >= def.RearmTicksPerBomb)
            {
                air.RearmTicks = 0;
                air.Ammo++;
            }
            return;
        }

        if (air.Strike is null)
        {
            return;
        }
        if (air.LaunchDelayTicks > 0)
        {
            air.LaunchDelayTicks--;
            return;
        }
        air.Phase = AircraftPhase.TakingOff;
        StepTakeoff(jet, air);
    }

    /// <summary>Lifts straight up, turning toward the destination, then accelerates away once clear of the pad.</summary>
    private static void StepTakeoff(UnitEntity jet, AircraftState air)
    {
        var def = jet.Def.Aircraft!;
        AircraftPhase next = ChooseCruisePhase(air);
        MilliPos destination = next == AircraftPhase.Inbound ? air.Strike!.Value.Aim : air.HomePos;

        if (next == AircraftPhase.Returning && IsWithinLandingRange(jet, air))
        {
            BeginLanding(jet, air);
            StepLanding(jet, air);
            return;
        }

        Climb(air, def.CruiseAltitudeMilli, def.ClimbMilliPerTick);
        bool isClear = air.AltitudeMilli * 2 >= def.CruiseAltitudeMilli;
        Fly(jet, air, Heading.Between(jet.Pos, destination, jet.Heading), isClear ? jet.Def.SpeedMilliPerTick : 0);

        if (air.AltitudeMilli == def.CruiseAltitudeMilli)
        {
            air.Phase = next;
        }
    }

    /// <summary>Normal flight: to a strike, home, or in circles when there is no home.</summary>
    private static void StepCruise(
        UnitEntity jet, AircraftState air, int currentTick, Func<int, int> allocateEntityId, List<BombEntity> bombs)
    {
        var def = jet.Def.Aircraft!;
        int speed = jet.Def.SpeedMilliPerTick;
        air.Phase = ChooseCruisePhase(air);
        Climb(air, def.CruiseAltitudeMilli, def.ClimbMilliPerTick);

        switch (air.Phase)
        {
            case AircraftPhase.Inbound:
                MilliPos aim = air.Strike!.Value.Aim;
                if (IsLinedUp(jet, air, aim))
                {
                    air.Phase = AircraftPhase.BombRun;
                    StepBombRun(jet, air, currentTick, allocateEntityId, bombs);
                    return;
                }
                Fly(jet, air, ChooseAttackHeading(jet, air, aim), speed);
                break;

            case AircraftPhase.Returning:
                if (IsWithinLandingRange(jet, air))
                {
                    BeginLanding(jet, air);
                    StepLanding(jet, air);
                    return;
                }
                Fly(jet, air, Heading.Between(jet.Pos, air.HomePos, jet.Heading), speed);
                break;

            default:
                // Circle at half the tightest turn, and head back if that drifts too far out.
                int holdRadius = 2 * Heading.TurnRadiusMilli(speed, def.TurnRate);
                Heading desired = jet.Pos.Distance(air.HomePos) > 2 * holdRadius
                    ? Heading.Between(jet.Pos, air.HomePos, jet.Heading)
                    : jet.Heading.Turn(def.TurnRate / 2);
                Fly(jet, air, desired, speed);
                break;
        }
    }

    private static AircraftPhase ChooseCruisePhase(AircraftState air) =>
        air.Strike is not null && air.Ammo > 0 ? AircraftPhase.Inbound
        : air.HomeAirfieldId is not null ? AircraftPhase.Returning
        : AircraftPhase.Holding;

    /// <summary>How far before the aim point the first bomb must go for the stick to be centred on it.</summary>
    private static int ReleaseDistance(UnitEntity jet, AircraftState air)
    {
        var bomb = jet.Def.Bomb!;
        return bomb.ThrowMilli + (air.Ammo - 1) * bomb.ReleaseIntervalTicks * air.SpeedMilli / 2;
    }

    private static bool IsLinedUp(UnitEntity jet, AircraftState air, MilliPos aim)
    {
        long dx = aim.X - jet.Pos.X;
        long dy = aim.Y - jet.Pos.Y;
        long along = jet.Heading.Along(dx, dy);
        int release = ReleaseDistance(jet, air);

        // The first bomb leaves after this tick's movement, so start on the tick that puts it closest to the ideal point.
        // Any later and the stick would overshoot.
        return along * 2 <= release * 2 + air.SpeedMilli * 3 &&
               along >= release - air.SpeedMilli &&
               IntMath.Abs(jet.Heading.Across(dx, dy)) <= jet.Def.Bomb!.BlastRadiusMilli / 2;
    }

    /// <summary>
    /// Steers onto the aim point with enough straight flight left to line up. When the point is too close to the side or
    /// behind for that, the jet flies on until it has the room to turn back.
    /// </summary>
    private static Heading ChooseAttackHeading(UnitEntity jet, AircraftState air, MilliPos aim)
    {
        long dx = aim.X - jet.Pos.X;
        long dy = aim.Y - jet.Pos.Y;
        long along = jet.Heading.Along(dx, dy);
        long across = IntMath.Abs(jet.Heading.Across(dx, dy));
        Heading direct = Heading.Between(jet.Pos, aim, jet.Heading);

        if (along > 0 && across * 4 <= along)
        {
            return direct;
        }

        // Steps are straight, so the centre of the turn lies half a step back. Starting a turn takes more room than carrying
        // on with one, or rounding could break it off halfway, again and again.
        int speed = jet.Def.SpeedMilliPerTick;
        long radius = Heading.TurnRadiusMilli(speed, jet.Def.Aircraft!.TurnRate);
        long straight = ReleaseDistance(jet, air) + (along > 0 ? 1L : 3L) * speed;
        long centreAlong = along + speed / 2;
        long fromTurnCentreSq = centreAlong * centreAlong + (radius - across) * (radius - across);
        return fromTurnCentreSq < radius * radius + straight * straight ? jet.Heading : direct;
    }

    private static void StepBombRun(
        UnitEntity jet, AircraftState air, int currentTick, Func<int, int> allocateEntityId, List<BombEntity> bombs)
    {
        var bomb = jet.Def.Bomb!;
        Fly(jet, air, jet.Heading, air.SpeedMilli);

        if (air.BombCooldownTicks > 0)
        {
            return;
        }

        bombs.Add(new BombEntity(
            allocateEntityId(jet.OwnerId), jet.OwnerId, bomb, jet.Pos, jet.Heading.Advance(jet.Pos, bomb.ThrowMilli),
            air.AltitudeMilli, currentTick));
        air.Ammo--;
        air.BombCooldownTicks = bomb.ReleaseIntervalTicks;
        if (air.Ammo == 0)
        {
            CancelStrike(air);
        }
    }

    /// <summary>
    /// Close enough to brake for the pad. One that lies beside or behind the jet counts from as far as a turn takes: it may be
    /// inside the turning circle, and the jet would then fly around it forever.
    /// </summary>
    private static bool IsWithinLandingRange(UnitEntity jet, AircraftState air)
    {
        const int margin = 800;

        long range = (long)air.SpeedMilli * air.SpeedMilli / (2 * BrakeMilliPerTick(jet)) + margin;
        MilliPos toPad = air.HomePos - jet.Pos;
        if (jet.Heading.Along(toPad.X, toPad.Y) <= air.SpeedMilli)
        {
            range = System.Math.Max(range, Heading.TurnRadiusMilli(air.SpeedMilli, jet.Def.Aircraft!.TurnRate) + air.SpeedMilli);
        }
        return jet.Pos.Distance(air.HomePos) <= range;
    }

    private static int BrakeMilliPerTick(UnitEntity jet) => jet.Def.Aircraft!.AccelMilliPerTick * 2;

    private static void BeginLanding(UnitEntity jet, AircraftState air)
    {
        air.Phase = AircraftPhase.Landing;
        air.HoverVelocity = jet.Heading.Advance(MilliPos.Zero, air.SpeedMilli);
        air.SpeedMilli = 0;
    }

    /// <summary>Slows to a hover over the pad, sinks onto it and turns to face out.</summary>
    private static void StepLanding(UnitEntity jet, AircraftState air)
    {
        const int descentRange = 1200;

        var def = jet.Def.Aircraft!;
        if (ChooseCruisePhase(air) != AircraftPhase.Returning || !IsPadInReach(jet, air))
        {
            // A new strike, or the airfield is gone. Keep only the drift that points forward.
            air.SpeedMilli = IntMath.Clamp(
                (int)jet.Heading.Along(air.HoverVelocity.X, air.HoverVelocity.Y), 0, jet.Def.SpeedMilliPerTick);
            air.HoverVelocity = MilliPos.Zero;
            air.Phase = AircraftPhase.TakingOff;
            StepTakeoff(jet, air);
            return;
        }

        int brake = BrakeMilliPerTick(jet);
        int distance = jet.Pos.Distance(air.HomePos);
        int safeSpeed = IntMath.ISqrt(2L * brake * distance) * 3 / 4;
        int speed = IntMath.Min(IntMath.Min(jet.Def.SpeedMilliPerTick, distance), safeSpeed);
        MilliPos wanted = speed <= brake && distance <= brake
            ? air.HomePos - jet.Pos
            : Heading.Between(jet.Pos, air.HomePos, jet.Heading).Advance(MilliPos.Zero, speed);
        air.HoverVelocity = new MilliPos(
            air.HoverVelocity.X + IntMath.Clamp(wanted.X - air.HoverVelocity.X, -brake, brake),
            air.HoverVelocity.Y + IntMath.Clamp(wanted.Y - air.HoverVelocity.Y, -brake, brake));
        jet.Pos += air.HoverVelocity;

        distance = jet.Pos.Distance(air.HomePos);
        if (distance <= descentRange)
        {
            jet.Heading = jet.Heading.TurnToward(Heading.South, def.TurnRate);
        }
        int glideAltitude = (int)((long)def.CruiseAltitudeMilli * IntMath.Min(distance, descentRange) / descentRange);
        Climb(air, glideAltitude, def.ClimbMilliPerTick);

        if (jet.Pos == air.HomePos && air.AltitudeMilli == 0)
        {
            jet.Heading = Heading.South;
            air.HoverVelocity = MilliPos.Zero;
            air.RearmTicks = 0;
            air.Phase = AircraftPhase.Parked;
        }
    }

    /// <summary>False when the reserved pad moved to another airfield while landing.</summary>
    private static bool IsPadInReach(UnitEntity jet, AircraftState air)
    {
        const int slack = 1600;

        int speed = jet.Def.SpeedMilliPerTick;
        long landingRange = System.Math.Max(
            (long)speed * speed / (2 * BrakeMilliPerTick(jet)), Heading.TurnRadiusMilli(speed, jet.Def.Aircraft!.TurnRate));
        return jet.Pos.Distance(air.HomePos) <= landingRange + slack;
    }

    private static void Fly(UnitEntity jet, AircraftState air, Heading desired, int targetSpeed)
    {
        var def = jet.Def.Aircraft!;
        jet.Heading = jet.Heading.TurnToward(desired, def.TurnRate);
        air.SpeedMilli += IntMath.Clamp(targetSpeed - air.SpeedMilli, -def.AccelMilliPerTick, def.AccelMilliPerTick);
        jet.Pos = jet.Heading.Advance(jet.Pos, air.SpeedMilli);
    }

    private static void Climb(AircraftState air, int targetAltitude, int rate) =>
        air.AltitudeMilli += IntMath.Clamp(targetAltitude - air.AltitudeMilli, -rate, rate);

    private static bool IsUsableAirfield(BuildingEntity building, int playerId) =>
        !building.IsDestroyed && building.OwnerId == playerId && building.Def.IsAirfield;

    private static bool HasUsableHome(AircraftState air, int playerId, IReadOnlyList<BuildingEntity> buildings)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildings[i].Id == air.HomeAirfieldId && IsUsableAirfield(buildings[i], playerId))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryReservePad(
        UnitEntity jet, AircraftState air, BuildingEntity airfield, IReadOnlyList<UnitEntity> units, int milliPerTile)
    {
        int pad = FindFreePad(airfield, units);
        if (pad < 0)
        {
            return false;
        }
        air.HomeAirfieldId = airfield.Id;
        air.PadIndex = pad;
        air.HomePos = MilliPos.FromTileOrigin(airfield.OriginTile, milliPerTile) + airfield.Def.Pads[pad];
        air.HomelessTicks = 0;
        return true;
    }

    /// <summary>Lowest pad that no living jet has reserved, or -1.</summary>
    private static int FindFreePad(BuildingEntity airfield, IReadOnlyList<UnitEntity> units)
    {
        for (int pad = 0; pad < airfield.Def.Pads.Count; pad++)
        {
            bool taken = false;
            for (int i = 0; i < units.Count && !taken; i++)
            {
                taken = !units[i].IsDestroyed &&
                        units[i].Aircraft is { } other &&
                        other.HomeAirfieldId == airfield.Id &&
                        other.PadIndex == pad;
            }
            if (!taken)
            {
                return pad;
            }
        }
        return -1;
    }
}
