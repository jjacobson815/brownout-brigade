using System.Globalization;
using Rts.Core.Math;
using Rts.Core.Rules;

namespace Rts.Core.Replay;

/// <summary>
/// Computes a deterministic, cross-process FNV-1a 64-bit hash over every gameplay-affecting field
/// of a validated <see cref="RulesDatabase"/>. Used by lockstep replays to reject rules drift before playback.
/// </summary>
public static class RulesHasher
{
    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    /// <summary>
    /// Computes the deterministic 64-bit FNV-1a hash of <paramref name="rules"/>.
    /// </summary>
    public static ulong ComputeHash(RulesDatabase rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        ulong h = OffsetBasis;

        // SimConfig
        h = MixInt(h, rules.Sim.TickRateHz);
        h = MixInt(h, rules.Sim.MilliPerTile);
        h = MixInt(h, rules.Sim.StartingCredits);
        h = MixInt(h, rules.Sim.LowPowerBuildSpeedPct);
        h = MixInt(h, rules.Sim.BuildRadiusTiles);
        h = MixInt(h, rules.Sim.ExtraProducerSpeedBonusPct);
        h = MixInt(h, rules.Sim.MaxProducerSpeedBonusPct);

        // OreConfig
        h = MixInt(h, rules.Ore.MaxAmountPerTile);
        h = MixInt(h, rules.Ore.CreditsPerUnit);
        h = MixInt(h, rules.Ore.HarvestRatePerTick);

        // BaseConfig
        h = MixInt(h, rules.Base.SellRefundPct);
        h = MixInt(h, rules.Base.RepairCostPct);
        h = MixInt(h, rules.Base.RepairHpPerTick);

        // MatchConfig
        h = MixInt(h, (int)rules.Match.DefeatCondition);

        // ArmorTypes (canonical ordinal order)
        string[] sortedArmors = rules.ArmorTypes.OrderBy(a => a, StringComparer.Ordinal).ToArray();
        h = MixInt(h, sortedArmors.Length);
        for (int i = 0; i < sortedArmors.Length; i++)
        {
            h = MixString(h, sortedArmors[i]);
        }

        // Warheads (canonical ordinal key order)
        string[] sortedWarheadIds = rules.Warheads.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        h = MixInt(h, sortedWarheadIds.Length);
        for (int i = 0; i < sortedWarheadIds.Length; i++)
        {
            var wh = rules.Warheads[sortedWarheadIds[i]];
            h = MixWarhead(h, wh, sortedArmors);
        }

        // Buildings (RulesDatabase.BuildingIds is already canonically ordinal-sorted)
        h = MixInt(h, rules.BuildingIds.Count);
        for (int i = 0; i < rules.BuildingIds.Count; i++)
        {
            var b = rules.Buildings[rules.BuildingIds[i]];
            h = MixString(h, b.Id);
            h = MixString(h, b.DisplayName);
            h = MixInt(h, b.Cost);
            h = MixInt(h, b.BuildTicks);
            h = MixInt(h, b.MaxHp);
            h = MixInt2(h, b.Footprint);
            h = MixInt(h, b.Power);
            h = MixBool(h, b.ProvidesBuildRadius);
            h = MixNullableString(h, b.SpawnsUnitOnPlace);
            h = MixNullableInt2(h, b.DockOffset);
            h = MixNullableString(h, b.ProducesCategory);
            h = MixNullableInt2(h, b.RallyOffset);
            h = MixStringList(h, b.Prerequisites);
            h = MixString(h, b.ArmorType);
            h = MixInt(h, b.AttackRangeMilli);
            h = MixInt(h, b.AttackDamage);
            h = MixInt(h, b.ReloadTicks);
            h = MixNullableString(h, b.Warhead?.Id);
            h = MixBool(h, b.RequiresPower);
            h = MixString(h, b.Category);
            h = MixInt(h, b.SightRangeTiles);
            h = MixInt(h, (int)b.Targets);
            h = MixInt(h, b.Pads.Count);
            for (int p = 0; p < b.Pads.Count; p++)
            {
                h = MixMilliPos(h, b.Pads[p]);
            }
        }

        // Units (RulesDatabase.UnitIds is already canonically ordinal-sorted)
        h = MixInt(h, rules.UnitIds.Count);
        for (int i = 0; i < rules.UnitIds.Count; i++)
        {
            var u = rules.Units[rules.UnitIds[i]];
            h = MixString(h, u.Id);
            h = MixString(h, u.DisplayName);
            h = MixString(h, u.Category);
            h = MixInt(h, u.Cost);
            h = MixInt(h, u.BuildTicks);
            h = MixInt(h, u.MaxHp);
            h = MixInt(h, u.SpeedMilliPerTick);
            h = MixInt(h, u.RadiusMilli);
            h = MixInt(h, u.CarryCapacity);
            h = MixInt(h, u.UnloadTicks);
            h = MixInt(h, u.AttackRangeMilli);
            h = MixInt(h, u.AttackDamage);
            h = MixInt(h, u.ReloadTicks);
            h = MixStringList(h, u.Prerequisites);
            h = MixString(h, u.ArmorType);
            h = MixNullableString(h, u.Warhead?.Id);
            h = MixInt(h, u.SightRangeTiles);
            h = MixInt(h, (int)u.Targets);
            h = MixInt(h, u.TurretTurnRate);

            if (u.Aircraft is { } a)
            {
                h = MixInt(h, 1);
                h = MixInt(h, a.CruiseAltitudeMilli);
                h = MixInt(h, a.ClimbMilliPerTick);
                h = MixInt(h, a.AccelMilliPerTick);
                h = MixInt(h, a.TurnRate);
                h = MixInt(h, a.MaxAmmo);
                h = MixInt(h, a.RearmTicksPerBomb);
                h = MixInt(h, a.TakeoffIntervalTicks);
                h = MixInt(h, a.MaxHomelessTicks);
            }
            else
            {
                h = MixInt(h, 0);
            }

            if (u.Bomb is { } bomb)
            {
                h = MixInt(h, 1);
                h = MixInt(h, bomb.Damage);
                h = MixString(h, bomb.Warhead.Id);
                h = MixInt(h, bomb.BlastRadiusMilli);
                h = MixInt(h, bomb.EdgeDamagePct);
                h = MixInt(h, bomb.ReleaseIntervalTicks);
                h = MixInt(h, bomb.FallTicks);
                h = MixInt(h, bomb.ThrowMilli);
            }
            else
            {
                h = MixInt(h, 0);
            }
        }

        return h;
    }

    /// <summary>
    /// Computes the deterministic 16-character uppercase hexadecimal representation of <see cref="ComputeHash"/>.
    /// </summary>
    public static string ComputeHexHash(RulesDatabase rules) =>
        ComputeHash(rules).ToString("X16", CultureInfo.InvariantCulture);

    private static ulong MixWarhead(ulong h, WarheadDef wh, string[] sortedArmors)
    {
        h = MixString(h, wh.Id);
        h = MixInt(h, sortedArmors.Length);
        for (int i = 0; i < sortedArmors.Length; i++)
        {
            string armor = sortedArmors[i];
            h = MixString(h, armor);
            h = MixInt(h, wh.MultiplierPctByArmor.TryGetValue(armor, out int pct) ? pct : 0);
        }
        return h;
    }

    private static ulong MixBool(ulong h, bool value) => MixInt(h, value ? 1 : 0);

    private static ulong MixInt(ulong h, int value)
    {
        uint u = unchecked((uint)value);
        for (int i = 0; i < 4; i++)
        {
            h ^= (byte)(u >> (i * 8));
            h *= Prime;
        }
        return h;
    }

    private static ulong MixString(ulong h, string value)
    {
        h = MixInt(h, value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            h = MixInt(h, value[i]);
        }
        return h;
    }

    private static ulong MixNullableString(ulong h, string? value)
    {
        if (value is null)
        {
            return MixInt(h, -1);
        }
        return MixString(h, value);
    }

    private static ulong MixStringList(ulong h, IReadOnlyList<string> values)
    {
        h = MixInt(h, values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            h = MixString(h, values[i]);
        }
        return h;
    }

    private static ulong MixInt2(ulong h, Int2 value) => MixInt(MixInt(h, value.X), value.Y);

    private static ulong MixNullableInt2(ulong h, Int2? value)
    {
        if (value is not { } v)
        {
            return MixInt(h, 0);
        }
        return MixInt2(MixInt(h, 1), v);
    }

    private static ulong MixMilliPos(ulong h, MilliPos value) => MixInt(MixInt(h, value.X), value.Y);
}
