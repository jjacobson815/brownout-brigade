using System.Globalization;
using Rts.Core.Rules;

namespace Rts.GodotApp;

/// <summary>
/// Runtime field guide entries and number-free prose descriptions (derived from C7 Player's Handbook).
/// Every numeric stat is computed directly from <see cref="RulesDatabase"/> at run time so values can never go stale.
/// </summary>
public static class FieldGuideData
{
    // Number-free prose paragraphs (adapted from LANEC_C7_player_handbook.md).
    // All numeric values are displayed separately in the live stats grid above each note.
    private static readonly IReadOnlyDictionary<string, string> BuildingNotes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["conyard"] =
            "Your command core and the only structure that projects the build radius needed to place new buildings. If you lose your Construction Yard, you can no longer construct new structures or defenses.",
        ["power_plant"] =
            "Your base's electrical backbone, generating power on a compact footprint while requiring only a Construction Yard. Keep spare Power Plants tucked behind your base so a single raid cannot trigger a build-speed brownout or shut down powered turrets.",
        ["refinery"] =
            "Your primary economy building. Placing an Ore Refinery automatically spawns a free Ore Miner at its dock, which gathers nearby ore and unloads credits back at the refinery.",
        ["barracks"] =
            "Trains frontline Rifle Infantry and anti-armor Rocket Infantry. Set its rally point forward to stream soldiers toward chokepoints, and construct additional Barracks to stack faster infantry training speed.",
        ["war_factory"] =
            "Produces Ore Miners, Lancer Tanks, and Mauler Tanks once an Ore Refinery is standing. Like the Barracks, building extra War Factories stacks faster vehicle production speed.",
        ["airfield"] =
            "Builds, houses, and rearms Vulture Bombers on dedicated landing pads once an Ore Refinery is standing. You can own at most one bomber per available pad across all of your Airfields.",
        ["pillbox"] =
            "A cheap, reliable anti-infantry bunker that draws no power and keeps firing normally during a blackout. Its small-arms gun shreds exposed soldiers but deals reduced damage against armored vehicles.",
        ["gun_turret"] =
            "A heavy anti-armor cannon built to stop Lancer and Mauler Tanks, though it is less effective against infantry. It draws power and shuts down completely during a brownout.",
        ["flak_turret"] =
            "A dedicated anti-air battery that targets airborne Vulture Bombers exclusively and ignores ground forces. It draws power and shuts down completely during a brownout."
    };

    private static readonly IReadOnlyDictionary<string, string> UnitNotes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["harvester"] =
            "Your unarmed resource truck, trained at the War Factory or spawned free with every Ore Refinery. Protected by heavy armor, it rolls out to nearby ore fields, fills its hold, and returns to unload credits at your refinery.",
        ["infantry"] =
            "Cheap, fast-training frontline soldiers produced at the Barracks. Cost-for-cost, massed Rifle Infantry shred Rocket Infantry and can overwhelm isolated armor, though Pillboxes mow them down quickly.",
        ["rocket_infantry"] =
            "Dual-purpose anti-armor and anti-air specialists trained at the Barracks. Their rockets hit both ground vehicles and airborne bombers hard, but they fare poorly against enemy Rifle Infantry.",
        ["light_tank"] =
            "A nimble scout and flanker built at the War Factory. Use its speed to raid enemy Ore Miners and flank defenses, while avoiding head-on trades against Mauler Tanks or large infantry squads.",
        ["heavy_tank"] =
            "Your heavy main battle tank from the War Factory. Pair Mauler Tanks with Rifle Infantry screens to crush opposing armor and crack fortified bases.",
        ["bomber"] =
            "A high-speed strike jet built at the Airfield that sees over cliffs and walls. It drops explosive bombs that hit all ground targets in the blast radius—friend or foe—then returns to its pad to rearm. Keep Vultures clear of powered Flak Turrets and Rocket Infantry, and use them to snipe key Power Plants or armor clusters."
    };

    public static string GetBuildingNote(string id) =>
        BuildingNotes.TryGetValue(id, out string? note)
            ? note
            : "Standard base structure. All stats above are loaded live from the current match rules.";

    public static string GetUnitNote(string id) =>
        UnitNotes.TryGetValue(id, out string? note)
            ? note
            : "Standard field unit. All stats above are loaded live from the current match rules.";

    public static IReadOnlyList<(string Label, string Value)> BuildUnitStats(RulesDatabase rules, UnitDef unit)
    {
        int hz = System.Math.Max(1, rules.Sim.TickRateHz);
        int milli = System.Math.Max(1, rules.Sim.MilliPerTile);

        var rows = new List<(string, string)>
        {
            ("Category", FormatLabel(unit.Category)),
            ("Cost", $"{unit.Cost:N0} credits"),
            ("Build time", $"{FormatSec(unit.BuildTicks, hz)}"),
            ("Health & armor", $"{unit.MaxHp:N0} HP  ·  {FormatLabel(unit.ArmorType)}"),
            ("Move speed", $"{FormatPerSec(unit.SpeedMilliPerTick, hz, milli)} tiles/s"),
            ("Sight range", $"{unit.SightRangeTiles} tiles"),
            ("Prerequisites", FormatPrerequisites(rules, unit.Prerequisites))
        };

        if (unit.CarryCapacity > 0)
        {
            rows.Add(("Ore capacity", $"{unit.CarryCapacity:N0} ore ({unit.CarryCapacity * rules.Ore.CreditsPerUnit:N0} credits)"));
            rows.Add(("Harvest rate", $"{rules.Ore.HarvestRatePerTick} ore/tick ({rules.Ore.HarvestRatePerTick * hz:N0} ore/s)"));
            rows.Add(("Unload time", $"{FormatSec(unit.UnloadTicks, hz)}"));
        }

        if (unit.IsArmed && unit.Warhead is not null)
        {
            rows.Add(("Weapon", $"{unit.AttackDamage} base dmg  ·  {FormatLabel(unit.Warhead.Id)}"));
            rows.Add(("Fire rate", $"Every {FormatSec(unit.ReloadTicks, hz)}"));
            rows.Add(("Attack range", $"{FormatTiles(unit.AttackRangeMilli, milli)} tiles"));
            rows.Add(("Targets", FormatTargets(unit.Targets)));
        }

        if (unit.Aircraft is { } air)
        {
            rows.Add(("Payload", $"{air.MaxAmmo} bombs  ·  rearms {FormatSec(air.RearmTicksPerBomb, hz)}/bomb"));
            rows.Add(("Air endurance", $"Up to {FormatSec(air.MaxHomelessTicks, hz)} without an Airfield pad"));
        }

        if (unit.Bomb is { } bomb)
        {
            rows.Add(("Bomb damage", $"{bomb.Damage} base dmg  ·  {FormatLabel(bomb.Warhead.Id)}"));
            rows.Add(("Blast radius", $"{FormatTiles(bomb.BlastRadiusMilli, milli)} tiles ({bomb.EdgeDamagePct}% edge dmg, hits friend & foe)"));
            rows.Add(("Drop timing", $"{FormatSec(bomb.FallTicks, hz)} fall  ·  {FormatSec(bomb.ReleaseIntervalTicks, hz)} between bombs"));
        }

        return rows;
    }

    public static IReadOnlyList<(string Label, string Value)> BuildBuildingStats(RulesDatabase rules, BuildingDef building)
    {
        int hz = System.Math.Max(1, rules.Sim.TickRateHz);
        int milli = System.Math.Max(1, rules.Sim.MilliPerTile);

        string powerText = building.Power > 0
            ? $"+{building.Power} (produces power)"
            : building.Power < 0
                ? $"{building.Power} (consumes power)"
                : "0 (neutral)";

        var rows = new List<(string, string)>
        {
            ("Tab / role", FormatLabel(building.Category)),
            ("Cost", $"{building.Cost:N0} credits"),
            ("Build time", $"{FormatSec(building.BuildTicks, hz)}"),
            ("Health & armor", $"{building.MaxHp:N0} HP  ·  {FormatLabel(building.ArmorType)}"),
            ("Footprint", $"{building.Footprint.X} × {building.Footprint.Y} tiles"),
            ("Power", powerText),
            ("Sight range", $"{building.SightRangeTiles} tiles"),
            ("Prerequisites", FormatPrerequisites(rules, building.Prerequisites))
        };

        if (building.ProvidesBuildRadius)
        {
            rows.Add(("Build radius", $"{rules.Sim.BuildRadiusTiles} tiles"));
        }

        if (building.ProducesCategory is not null)
        {
            string bonus = rules.Sim.ExtraProducerSpeedBonusPct > 0
                ? $" (+{rules.Sim.ExtraProducerSpeedBonusPct}% per extra, max +{rules.Sim.MaxProducerSpeedBonusPct}%)"
                : "";
            rows.Add(("Produces", $"{FormatLabel(building.ProducesCategory)}{bonus}"));
        }

        if (building.SpawnsUnitOnPlace is { } spawnedId && rules.TryGetUnit(spawnedId, out UnitDef? spawned) && spawned is not null)
        {
            rows.Add(("Free unit", $"Spawns 1 {spawned.DisplayName} on placement"));
        }

        if (building.IsAirfield)
        {
            rows.Add(("Landing pads", $"{building.Pads.Count} pads"));
        }

        if (building.IsArmed && building.Warhead is not null)
        {
            rows.Add(("Weapon", $"{building.AttackDamage} base dmg  ·  {FormatLabel(building.Warhead.Id)}"));
            rows.Add(("Fire rate", $"Every {FormatSec(building.ReloadTicks, hz)}"));
            rows.Add(("Attack range", $"{FormatTiles(building.AttackRangeMilli, milli)} tiles"));
            rows.Add(("Targets", FormatTargets(building.Targets)));
            rows.Add(("Brownout behavior", building.RequiresPower ? "Shuts down in low power" : "Keeps firing in low power"));
        }

        rows.Add(("Sell / repair", $"{rules.Base.SellRefundPct}% sell refund  ·  {rules.Base.RepairCostPct}% full repair ({rules.Base.RepairHpPerTick * hz} HP/s)"));

        return rows;
    }

    public static IReadOnlyList<(string Armor, int Pct)> BuildWarheadMultipliers(RulesDatabase rules, WarheadDef warhead)
    {
        var list = new List<(string, int)>(rules.ArmorTypes.Count);
        foreach (string armor in rules.ArmorTypes)
        {
            int pct = warhead.MultiplierPctByArmor.TryGetValue(armor, out int val) ? val : 0;
            list.Add((FormatLabel(armor), pct));
        }
        return list;
    }

    private static string FormatPrerequisites(RulesDatabase rules, IReadOnlyList<string> prereqs)
    {
        if (prereqs.Count == 0) return "None";
        var names = new List<string>(prereqs.Count);
        foreach (string id in prereqs)
        {
            names.Add(rules.TryGetBuilding(id, out BuildingDef? b) && b is not null ? b.DisplayName : FormatLabel(id));
        }
        return string.Join(", ", names);
    }

    private static string FormatTargets(TargetLayers layers)
    {
        bool g = (layers & TargetLayers.Ground) != 0;
        bool a = (layers & TargetLayers.Air) != 0;
        if (g && a) return "Ground & Air";
        if (a) return "Air only";
        if (g) return "Ground only";
        return "None";
    }

    private static string FormatSec(int ticks, int hz) =>
        ((double)ticks / hz).ToString("0.##", CultureInfo.InvariantCulture) + " s";

    private static string FormatTiles(int milliTiles, int milliPerTile) =>
        ((double)milliTiles / milliPerTile).ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatPerSec(int milliPerTick, int hz, int milliPerTile) =>
        ((double)(milliPerTick * hz) / milliPerTile).ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatLabel(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;
        string[] parts = raw.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        }
        return string.Join(' ', parts);
    }
}
