using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;

namespace Rts.Core.Tests;

internal enum MatchupOutcome
{
    NoContest = 0,
    WestWin = 1,
    EastWin = 2,
    Draw = 3
}

internal sealed record BoutResult(
    string WestUnitId,
    string EastUnitId,
    int WestStartCount,
    int EastStartCount,
    int WestSurvivors,
    int EastSurvivors,
    int WestRemainingHpPct,
    int EastRemainingHpPct,
    int Ticks,
    MatchupOutcome Outcome);

internal sealed record PairSummary(
    string UnitA,
    string UnitB,
    int CountA,
    int CountB,
    int CostA,
    int CostB,
    BoutResult Round1AAsWest,
    BoutResult Round2AAsEast,
    int WinsA,
    int WinsB,
    int Draws,
    int TotalSurvivorsA,
    int TotalSurvivorsB,
    int AvgHpPctA,
    int AvgHpPctB,
    int AvgTicks)
{
    public string CombinedVerdict
    {
        get
        {
            if (Round1AAsWest.Outcome == MatchupOutcome.NoContest && Round2AAsEast.Outcome == MatchupOutcome.NoContest)
            {
                return "NoContest";
            }
            if (WinsA > WinsB) return UnitA;
            if (WinsB > WinsA) return UnitB;
            if (AvgHpPctA > AvgHpPctB) return $"{UnitA} (HP)";
            if (AvgHpPctB > AvgHpPctA) return $"{UnitB} (HP)";
            return "Draw";
        }
    }
}

/// <summary>
/// Deterministic, integer-only equal-cost matchup referee for unit pairs on an open 64x64 field.
/// Every pair is fought twice with West/East sides swapped so start-side and entity-ID tie-breakers cancel out.
/// </summary>
internal static class MatchupReferee
{
    private const int MapSize = 64;
    private const int TargetBudget = 3600;
    private const int MinLcmBudget = 1800;
    private const int MaxUnitsPerSide = 16;
    private const int DefaultMaxTicks = 4000;

    /// <summary>
    /// Computes equal-cost unit counts using integer math only.
    /// Uses exact LCM(costA, costB) scaled up to at least 1800 credits when both sides fit within 16 units;
    /// otherwise rounds to the closest integer group size near 3600 credits.
    /// </summary>
    public static (int CountA, int CountB) ComputeGroupCounts(int costA, int costB)
    {
        if (costA <= 0) throw new ArgumentOutOfRangeException(nameof(costA));
        if (costB <= 0) throw new ArgumentOutOfRangeException(nameof(costB));

        long lcm = Lcm(costA, costB);
        if (lcm < MinLcmBudget)
        {
            long mult = (MinLcmBudget + lcm - 1) / lcm;
            long scaled = lcm * mult;
            if (scaled / costA <= MaxUnitsPerSide && scaled / costB <= MaxUnitsPerSide)
            {
                lcm = scaled;
            }
        }

        long lcmCountA = lcm / costA;
        long lcmCountB = lcm / costB;
        if (lcmCountA <= MaxUnitsPerSide && lcmCountB <= MaxUnitsPerSide)
        {
            return ((int)lcmCountA, (int)lcmCountB);
        }

        int fallbackA = System.Math.Clamp((TargetBudget + costA / 2) / costA, 1, MaxUnitsPerSide);
        int fallbackB = System.Math.Clamp((TargetBudget + costB / 2) / costB, 1, MaxUnitsPerSide);
        return (fallbackA, fallbackB);
    }

    public static bool CanUnitHarm(UnitDef attacker, UnitDef target)
    {
        if (attacker.Aircraft is not null)
        {
            if (target.Aircraft is not null || attacker.Bomb is null)
            {
                return false;
            }
            return attacker.Bomb.Warhead.ComputeDamage(attacker.Bomb.Damage, target.ArmorType) > 0;
        }

        TargetLayers targetLayer = target.Aircraft is not null ? TargetLayers.Air : TargetLayers.Ground;
        return attacker.CanHit(targetLayer, target.ArmorType);
    }

    public static BoutResult RunBout(
        RulesDatabase rules,
        string westUnitId,
        int westCount,
        string eastUnitId,
        int eastCount,
        ulong seed = 42,
        int maxTicks = DefaultMaxTicks)
    {
        UnitDef westDef = rules.GetUnit(westUnitId);
        UnitDef eastDef = rules.GetUnit(eastUnitId);

        if (!CanUnitHarm(westDef, eastDef) && !CanUnitHarm(eastDef, westDef))
        {
            return new BoutResult(
                westUnitId,
                eastUnitId,
                westCount,
                eastCount,
                westCount,
                eastCount,
                100,
                100,
                0,
                MatchupOutcome.NoContest);
        }

        var world = new SimWorld(rules, seed: seed, mapWidth: MapSize, mapHeight: MapSize);

        var westIds = SpawnForce(world, playerId: 1, westUnitId, westDef, westCount, isWest: true);
        var eastIds = SpawnForce(world, playerId: 2, eastUnitId, eastDef, eastCount, isWest: false);

        int westMaxTotalHp = westCount * westDef.MaxHp;
        int eastMaxTotalHp = eastCount * eastDef.MaxHp;

        // Ground units receive an initial AttackMove order.
        // If fighting aircraft, ground units hold midfield so they engage bombers without marching to far-edge airfields.
        if (westDef.Aircraft is null)
        {
            Int2 targetTile = eastDef.Aircraft is not null ? new Int2(32, 32) : new Int2(44, 32);
            world.EnqueueCommand(new AttackMoveCommand(1, westIds, targetTile));
        }
        if (eastDef.Aircraft is null)
        {
            Int2 targetTile = westDef.Aircraft is not null ? new Int2(32, 32) : new Int2(20, 32);
            world.EnqueueCommand(new AttackMoveCommand(2, eastIds, targetTile));
        }

        int ticksRun = 0;
        for (int t = 0; t < maxTicks; t++)
        {
            if (westDef.Aircraft is not null)
            {
                DispatchReadyBombers(world, playerId: 1, enemyPlayerId: 2, rules.Sim.MilliPerTile);
            }
            if (eastDef.Aircraft is not null)
            {
                DispatchReadyBombers(world, playerId: 2, enemyPlayerId: 1, rules.Sim.MilliPerTile);
            }

            world.Step();
            ticksRun = t + 1;

            int westAlive = CountAliveUnits(world, 1);
            int eastAlive = CountAliveUnits(world, 2);
            if (westAlive == 0 || eastAlive == 0)
            {
                break;
            }
        }

        int finalWestAlive = CountAliveUnits(world, 1);
        int finalEastAlive = CountAliveUnits(world, 2);
        int westHp = SumAliveUnitHp(world, 1);
        int eastHp = SumAliveUnitHp(world, 2);

        int westHpPct = westMaxTotalHp > 0 ? (int)((long)westHp * 100 / westMaxTotalHp) : 0;
        int eastHpPct = eastMaxTotalHp > 0 ? (int)((long)eastHp * 100 / eastMaxTotalHp) : 0;

        MatchupOutcome outcome;
        if (finalWestAlive > 0 && finalEastAlive == 0)
        {
            outcome = MatchupOutcome.WestWin;
        }
        else if (finalEastAlive > 0 && finalWestAlive == 0)
        {
            outcome = MatchupOutcome.EastWin;
        }
        else
        {
            outcome = MatchupOutcome.Draw;
        }

        return new BoutResult(
            westUnitId,
            eastUnitId,
            westCount,
            eastCount,
            finalWestAlive,
            finalEastAlive,
            westHpPct,
            eastHpPct,
            ticksRun,
            outcome);
    }

    public static PairSummary RunSwappedPair(
        RulesDatabase rules,
        string unitA,
        string unitB,
        ulong seed = 42,
        int maxTicks = DefaultMaxTicks)
    {
        UnitDef defA = rules.GetUnit(unitA);
        UnitDef defB = rules.GetUnit(unitB);
        (int countA, int countB) = ComputeGroupCounts(defA.Cost, defB.Cost);

        BoutResult round1 = RunBout(rules, unitA, countA, unitB, countB, seed, maxTicks);
        BoutResult round2 = RunBout(rules, unitB, countB, unitA, countA, seed, maxTicks);

        int winsA = 0;
        int winsB = 0;
        int draws = 0;

        switch (round1.Outcome)
        {
            case MatchupOutcome.WestWin: winsA++; break;
            case MatchupOutcome.EastWin: winsB++; break;
            default: draws++; break;
        }

        switch (round2.Outcome)
        {
            case MatchupOutcome.EastWin: winsA++; break;
            case MatchupOutcome.WestWin: winsB++; break;
            default: draws++; break;
        }

        int totalSurvivorsA = round1.WestSurvivors + round2.EastSurvivors;
        int totalSurvivorsB = round1.EastSurvivors + round2.WestSurvivors;
        int avgHpPctA = (round1.WestRemainingHpPct + round2.EastRemainingHpPct) / 2;
        int avgHpPctB = (round1.EastRemainingHpPct + round2.WestRemainingHpPct) / 2;
        int avgTicks = (round1.Ticks + round2.Ticks) / 2;

        return new PairSummary(
            unitA,
            unitB,
            countA,
            countB,
            defA.Cost,
            defB.Cost,
            round1,
            round2,
            winsA,
            winsB,
            draws,
            totalSurvivorsA,
            totalSurvivorsB,
            avgHpPctA,
            avgHpPctB,
            avgTicks);
    }

    public static IReadOnlyList<PairSummary> RunAllPairs(
        RulesDatabase rules,
        ulong seed = 42,
        int maxTicks = DefaultMaxTicks)
    {
        var results = new List<PairSummary>();
        IReadOnlyList<string> unitIds = rules.UnitIds;
        for (int i = 0; i < unitIds.Count; i++)
        {
            for (int j = i; j < unitIds.Count; j++)
            {
                results.Add(RunSwappedPair(rules, unitIds[i], unitIds[j], seed, maxTicks));
            }
        }
        return results;
    }

    /// <summary>
    /// Loads a copy of data/rules.json in memory with the C5 tuning proposal applied.
    /// Does not touch data/rules.json on disk.
    /// </summary>
    public static RulesDatabase LoadC5TunedRules()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "data", "rules.json");
        string json = File.ReadAllText(path);

        var docOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        JsonNode root = JsonNode.Parse(json, documentOptions: docOptions)
            ?? throw new InvalidOperationException("Failed to parse data/rules.json.");

        // 1. Warhead tweaks from C5 proposal
        JsonObject warheads = RequireObject(root, "warheads");
        JsonObject smallArms = RequireObject(warheads, "small_arms");
        smallArms["light"] = 25;   // was 40
        smallArms["heavy"] = 10;   // was 20

        JsonObject bomb = RequireObject(warheads, "bomb");
        bomb["structure"] = 85;    // was 60

        // 2. Unit tweaks from C5 proposal
        JsonObject units = RequireObject(root, "units");
        JsonObject infantry = RequireObject(units, "infantry");
        infantry["cost"] = 250;    // was 200
        infantry["maxHp"] = 90;    // was 125

        JsonObject lightTank = RequireObject(units, "light_tank");
        lightTank["cost"] = 550;   // was 700

        JsonObject heavyTank = RequireObject(units, "heavy_tank");
        heavyTank["maxHp"] = 550;  // was 450

        JsonObject bomber = RequireObject(units, "bomber");
        bomber["maxHp"] = 300;     // was 240

        JsonObject harvester = RequireObject(units, "harvester");
        harvester["cost"] = 1000;  // was 1400

        // 3. Building tweak from C5 proposal (included for completeness even though bouts are unit-vs-unit)
        JsonObject buildings = RequireObject(root, "buildings");
        JsonObject gunTurret = RequireObject(buildings, "gun_turret");
        gunTurret["cost"] = 650;        // was 800
        gunTurret["reloadTicks"] = 28;  // was 35

        return RulesDatabase.LoadFromJson(root.ToJsonString());
    }

    public static string FormatTable(string title, IReadOnlyList<PairSummary> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== {title} ===");
        sb.AppendLine(
            $"{"Pair",-34} | {"Budget (A vs B)",-24} | {"R1 (A=W)",-10} | {"R2 (A=E)",-10} | {"Winner",-20} | {"Surv A/B",-8} | {"HP% A/B",-9} | {"Ticks",5}");
        sb.AppendLine(new string('-', 136));

        foreach (PairSummary r in results)
        {
            string pair = $"{r.UnitA} vs {r.UnitB}";
            string budget = $"{r.CountA}x{r.CostA}={r.CountA * r.CostA} vs {r.CountB}x{r.CostB}={r.CountB * r.CostB}";
            string r1 = FormatRoundOutcome(r.Round1AAsWest.Outcome, aIsWest: true);
            string r2 = FormatRoundOutcome(r.Round2AAsEast.Outcome, aIsWest: false);
            string surv = $"{r.TotalSurvivorsA}/{r.TotalSurvivorsB}";
            string hp = $"{r.AvgHpPctA}%/{r.AvgHpPctB}%";

            sb.AppendLine(
                $"{pair,-34} | {budget,-24} | {r1,-10} | {r2,-10} | {r.CombinedVerdict,-20} | {surv,-8} | {hp,-9} | {r.AvgTicks,5}");
        }

        return sb.ToString();
    }

    private static string FormatRoundOutcome(MatchupOutcome outcome, bool aIsWest) => outcome switch
    {
        MatchupOutcome.NoContest => "NoContest",
        MatchupOutcome.Draw => "Draw",
        MatchupOutcome.WestWin => aIsWest ? "A wins" : "B wins",
        MatchupOutcome.EastWin => aIsWest ? "B wins" : "A wins",
        _ => "Draw"
    };

    private static List<int> SpawnForce(
        SimWorld world,
        int playerId,
        string unitId,
        UnitDef def,
        int count,
        bool isWest)
    {
        var ids = new List<int>(count);

        if (def.Aircraft is not null)
        {
            // Airfield has 4 pads and footprint 5x3. Place airfields along the far edge.
            int padsPerAirfield = System.Math.Max(1, world.Rules.GetBuilding("airfield").Pads.Count);
            int airfieldsNeeded = (count + padsPerAirfield - 1) / padsPerAirfield;
            int airfieldX = isWest ? 2 : MapSize - 7;
            int startY = System.Math.Max(2, 32 - (airfieldsNeeded * 4) / 2);

            for (int a = 0; a < airfieldsNeeded; a++)
            {
                world.SpawnBuildingDirect(playerId, "airfield", new Int2(airfieldX, startY + a * 4));
            }

            Int2 fallbackTile = new Int2(airfieldX + 2, startY + 1);
            for (int i = 0; i < count; i++)
            {
                UnitEntity jet = world.SpawnUnitDirect(playerId, unitId, fallbackTile);
                ids.Add(jet.Id);
            }

            return ids;
        }

        // Ground force: neat vertical columns with 2-tile spacing so units never overlap on spawn.
        const int perColumn = 6;
        int baseX = isWest ? 20 : 44;
        int colStepX = isWest ? -2 : 2;

        for (int i = 0; i < count; i++)
        {
            int col = i / perColumn;
            int row = i % perColumn;
            int rowsInCol = System.Math.Min(perColumn, count - col * perColumn);
            int y = 32 - (rowsInCol - 1) + row * 2;
            int x = baseX + col * colStepX;

            UnitEntity unit = world.SpawnUnitDirect(playerId, unitId, new Int2(x, y));
            ids.Add(unit.Id);
        }

        return ids;
    }

    private static void DispatchReadyBombers(SimWorld world, int playerId, int enemyPlayerId, int milliPerTile)
    {
        var readyIds = new List<int>();
        for (int i = 0; i < world.Units.Count; i++)
        {
            UnitEntity u = world.Units[i];
            if (u.OwnerId == playerId &&
                !u.IsDestroyed &&
                u.Aircraft is not null &&
                u.Def.Aircraft is not null &&
                u.Aircraft.Phase == AircraftPhase.Parked &&
                u.Aircraft.Ammo == u.Def.Aircraft.MaxAmmo &&
                u.Aircraft.Strike is null)
            {
                readyIds.Add(u.Id);
            }
        }

        if (readyIds.Count == 0)
        {
            return;
        }

        long sumX = 0;
        long sumY = 0;
        int enemyCount = 0;
        for (int i = 0; i < world.Units.Count; i++)
        {
            UnitEntity u = world.Units[i];
            if (u.OwnerId == enemyPlayerId && !u.IsDestroyed && u.Aircraft is null)
            {
                sumX += u.Pos.X;
                sumY += u.Pos.Y;
                enemyCount++;
            }
        }

        if (enemyCount == 0)
        {
            return;
        }

        var centroid = new MilliPos((int)(sumX / enemyCount), (int)(sumY / enemyCount));
        Int2 targetTile = centroid.ToTile(milliPerTile);
        world.EnqueueCommand(new AirStrikeCommand(playerId, readyIds, targetTile));
    }

    private static int CountAliveUnits(SimWorld world, int playerId)
    {
        int count = 0;
        for (int i = 0; i < world.Units.Count; i++)
        {
            if (world.Units[i].OwnerId == playerId && !world.Units[i].IsDestroyed)
            {
                count++;
            }
        }
        return count;
    }

    private static int SumAliveUnitHp(SimWorld world, int playerId)
    {
        int total = 0;
        for (int i = 0; i < world.Units.Count; i++)
        {
            if (world.Units[i].OwnerId == playerId && !world.Units[i].IsDestroyed)
            {
                total += System.Math.Max(0, world.Units[i].Hp);
            }
        }
        return total;
    }

    private static JsonObject RequireObject(JsonNode parent, string key) =>
        parent[key]?.AsObject() ?? throw new InvalidOperationException($"Missing JSON object '{key}' in rules.json.");

    private static long Gcd(long a, long b)
    {
        while (b != 0)
        {
            long t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    private static long Lcm(long a, long b) => (a / Gcd(a, b)) * b;
}
